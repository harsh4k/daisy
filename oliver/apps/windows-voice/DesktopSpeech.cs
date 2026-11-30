using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Speech.Recognition;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
namespace Oliver.Voice
{
    public sealed partial class WindowsListener : IConversationInterruption
    {
        private string wakeTurn;
        internal bool HeardUnclearInput { get; private set; }

        private bool? ConfirmWake(byte[] clip, CancellationToken stopping)
        {
            if (!inlineWake) return wakeVerifier.Confirms(clip, stopping);
            var local = wakeVerifier as LocalWakeVerifier;
            return local == null ? wakeVerifier.Addressed(clip, stopping, out wakeTurn)
                : local.Addressed(clip, stopping, out wakeTurn, () => NotifyChecking(true), Stopwatch.GetTimestamp() < recentSessionUntilTicks);
        }

        internal string TakeWakeTurn() { var text = wakeTurn; wakeTurn = null; return text; }

        internal bool ReadWake(Stream input, WakeAudio segmenter, CancellationToken stopping)
        {
            Action prepare = () =>
            {
                // Only a confirmed wake may surface the overlay during always-on capture.
                if (wakeVerifier != null) wakeVerifier.PrepareWhileListening(stopping);
            };
            var clip = segmenter.ReadUtterance(input, stopping, addressed: inlineWake, onSpeech: prepare,
                onFrame: OnAudioFrame);
            if (clip == null)
            {
                NotifyChecking(false);
                var endpoint = ActiveEndpoint;
                ReleaseMicrophone();
                throw new IOException("Windows microphone audio stopped" +
                    (string.IsNullOrEmpty(endpoint) ? "." : " on endpoint " + AutomaticMicrophone.ShortEndpoint(endpoint) + "."));
            }
            long wakeStarted = VoiceTelemetry.NowTicks();
            VoiceTelemetry.Mark("wake_decision", "candidate");
            var confirmed = ConfirmWake(clip, stopping);
            VoiceTelemetry.Mark("wake_decision", confirmed == null ? "error" : confirmed == false ? "rejected_address" :
                wakeTurn == null ? "wake" : "address");
            if (confirmed == true)
            {
                checkingActive = false;
                VoiceTelemetry.RecordSpan("wake_confirm_ms", wakeStarted);
                VoiceTelemetry.Mark("wake_detected", wakeTurn == null ? "bare" : "addressed");
                return true;
            }
            if (clip.Length > MaximumWakeWordBytes)
            {
                NotifyChecking(false);
                return false;
            }
            using (var word = new MemoryStream(clip, false))
            {
                try
                {
                    bool matched = HeardWindowsWake(stopping, word);
                    if (matched)
                    {
                        checkingActive = false;
                        VoiceTelemetry.RecordSpan("wake_confirm_ms", wakeStarted);
                        VoiceTelemetry.Mark("wake_detected", "windows_sapi");
                    }
                    else NotifyChecking(false);
                    return matched;
                }
                finally { recognizer.SetInputToNull(); }
            }
        }

        private bool HeardWindowsWake(CancellationToken stopping, Stream clip = null)
        {
            wake.Enabled = true;
            request.Enabled = false;
            long speechStart = -1;
            EventHandler<SpeechDetectedEventArgs> onSpeech = (sender, args) =>
                Interlocked.CompareExchange(ref speechStart, args.AudioPosition.Ticks, -1);
            recognizer.SpeechDetected += onSpeech;
            try
            {
                var result = Recognize(clip == null ? Timeout.Infinite : 1600, stopping, clip);
                var start = Interlocked.Read(ref speechStart);
                return result != null && result.Confidence >= WakeConfidence
                    && (string.Equals(result.Text, WakeWord, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(result.Text, WakePhrase, StringComparison.OrdinalIgnoreCase))
                    && result.Audio != null && start >= 0
                    && (result.Audio.AudioPosition - TimeSpan.FromTicks(start)).Duration() <= WakeStartTolerance;
            }
            finally { recognizer.SpeechDetected -= onSpeech; }
        }

        private RecognitionResult Recognize(int limitMilliseconds, CancellationToken stopping, Stream clip = null)
        {
            stopping.ThrowIfCancellationRequested();
            if (clip != null) UsePcmInput(clip);
            else if (microphone != null && !microphoneAttached)
            {
                UsePcmInput(microphone);
                microphoneAttached = true;
            }
            var finished = new TaskCompletionSource<RecognizeCompletedEventArgs>();
            EventHandler<RecognizeCompletedEventArgs> onFinished = (sender, args) => finished.TrySetResult(args);
            recognizer.RecognizeCompleted += onFinished;
            try
            {
                recognizer.RecognizeAsync(RecognizeMode.Single);
                try
                {
                    if (finished.Task.Wait(limitMilliseconds, stopping))
                    {
                        var completion = finished.Task.Result;
                        if (completion.Error != null)
                            throw new InvalidOperationException("Windows speech recognition failed.", completion.Error);
                        return completion.Cancelled ? null : completion.Result;
                    }
                    return null;
                }
                finally
                {
                    if (!finished.Task.IsCompleted)
                    {
                        recognizer.RecognizeAsyncCancel();
                        if (!finished.Task.Wait(TimeSpan.FromSeconds(2)))
                            throw new InvalidOperationException("Windows speech recognition did not stop. Restart Oliver voice.");
                    }
                }
            }
            finally { recognizer.RecognizeCompleted -= onFinished; }
        }

        internal string ReadDesktopCommand(Stream input, WakeAudio segmenter, CancellationToken stopping)
        {
            const int FinishCommandMilliseconds = 10000;
            HeardUnclearInput = false;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                deadline.CancelAfter(RequestLimitMilliseconds);
                bool retried = false;
                while (!deadline.IsCancellationRequested)
                {
                    int extended = 0;
                    Action onSpeech = () =>
                    {
                        if (wakeVerifier != null) wakeVerifier.PrepareWhileListening(stopping);
                        if (Interlocked.Exchange(ref extended, 1) == 0 && !deadline.IsCancellationRequested)
                        {
                            deadline.CancelAfter(FinishCommandMilliseconds);
                            NotifyListeningRefresh();
                        }
                    };
                    byte[] audio;
                    try { audio = segmenter.ReadCommand(input, deadline.Token, onSpeech: onSpeech, onFrame: OnAudioFrame); }
                    catch (OperationCanceledException)
                    {
                        stopping.ThrowIfCancellationRequested();
                        return null;
                    }
                    if (audio == null) return null;
                    NotifyTranscribing();
                    var heard = TranscribeCommand(audio, stopping);
                    if (!string.IsNullOrWhiteSpace(heard) && !IsRecentPlayback(heard)) return heard;
                    if (inlineWake && input is AutomaticMicrophone && string.IsNullOrWhiteSpace(heard))
                    {
                        HeardUnclearInput = true;
                        return null;
                    }
                    if (!retried && !deadline.IsCancellationRequested)
                    {
                        retried = true;
                        deadline.CancelAfter(RequestLimitMilliseconds);
                    }
                    if (!deadline.IsCancellationRequested) NotifyListeningRefresh();
                }
                return null;
            }
        }

        string IConversationInterruption.CaptureInterruption(string speaking, Action onSpeech, Action cutOff,
            CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            OpenMicrophone();
            try { return ReadInterruption(speaking, onSpeech, cutOff, stopping); }
            finally { CloseInput(); }
        }

        private string ReadInterruption(string speaking, Action onSpeech, Action cutOff, CancellationToken stopping)
        {
            var captured = microphone as ICapturedFrameSource;
            bool capturedHasLoopback = captured != null && captured.HasLoopback;
            using (var echo = new PlaybackEcho(attach: !capturedHasLoopback))
            {
                while (!stopping.IsCancellationRequested)
                {
                    if (capturedHasLoopback || microphone is AutomaticMicrophone)
                    {
                        if (capturedHasLoopback && microphone is AutomaticMicrophone && wakeVerifier != null)
                        {
                            string interrupt = ListenForAddressedStop(stopping);
                            if (interrupt != null) { cutOff(); return interrupt; }
                        }
                        if (!WaitForPlaybackQuiet(stopping)) return null;
                    }
                    var audio = wakeAudio.ReadCommand(microphone, stopping, echo.IsEcho, () =>
                    {
                        if (wakeVerifier != null) wakeVerifier.PrepareWhileListening(stopping);
                        if (string.IsNullOrEmpty(activeSpeech)) onSpeech();
                    }, onFrame: OnAudioFrame);
                    if (audio == null) return null;
                    if ((capturedHasLoopback || microphone is AutomaticMicrophone) && !string.IsNullOrEmpty(activeSpeech))
                    {
                        DiscardBufferedInput();
                        continue;
                    }
                    bool wasListening = string.IsNullOrEmpty(activeSpeech);
                    if (wasListening) NotifyTranscribing();
                    var heard = TranscribeCommand(audio, stopping);
                    var latestSpoken = activeSpeech;
                    if (!string.IsNullOrWhiteSpace(heard) &&
                        !LooksLikePlayback(heard, speaking) &&
                        !LooksLikePlayback(heard, latestSpoken) &&
                        !IsRecentPlayback(heard))
                    {
                        cutOff();
                        return heard;
                    }
                    if (wasListening && string.IsNullOrEmpty(activeSpeech) && !stopping.IsCancellationRequested)
                        NotifyListeningRefresh();
                }
                return null;
            }
        }

        private string TranscribeCommand(byte[] audio, CancellationToken stopping)
        {
            var transcript = wakeVerifier == null ? null : wakeVerifier.Transcribe(audio, stopping);
            if (transcript != null) return transcript;
            using (var clip = new MemoryStream(audio, false))
            {
                try { return RecognizeRequest(stopping, clip, 1000); }
                finally { recognizer.SetInputToNull(); }
            }
        }

        private string RecognizeRequest(CancellationToken stopping, Stream clip = null, int limit = RequestLimitMilliseconds)
        {
            request.Enabled = true;
            wake.Enabled = false;
            var result = Recognize(limit, stopping, clip);
            var text = result == null ? null : result.Text.Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
    }
}
