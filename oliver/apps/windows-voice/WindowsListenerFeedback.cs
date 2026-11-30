using System;
using System.Diagnostics;
using System.Threading;

namespace Oliver.Voice
{
    internal interface IBufferedDesktopSpeech
    {
        void DiscardBufferedInput();
        void SetActiveSpeech(string text);
        void SetSpeechCallbacks(Action onTranscribing, Action onListening);
        void SetLiveFeedbackCallbacks(Action<string> onLevels, Action<bool> onChecking);
    }

    public sealed partial class WindowsListener : IBufferedDesktopSpeech
    {
        private volatile string activeSpeech = "";
        private volatile string recentSpeech = "";
        private long recentSpeechUntilTicks;
        private long recentSessionUntilTicks;
        private Action onTranscribing;
        private Action onListeningRefresh;
        private Action<string> onLevels;
        private Action<bool> onChecking;
        private readonly MicBandMeter bandMeter = new MicBandMeter();
        private volatile bool checkingActive;
        private volatile bool conversationActive;

        internal void MarkWakeRearmed()
        {
            recentSessionUntilTicks = Stopwatch.GetTimestamp() + 15 * Stopwatch.Frequency;
            VoiceTelemetry.Mark("wake_rearmed");
        }

        public string ActiveEndpoint
        {
            get
            {
                var auto = microphone as AutomaticMicrophone;
                return auto == null ? "" : auto.SelectedEndpoint;
            }
        }

        public void SetActiveSpeech(string text)
        {
            var value = text ?? "";
            activeSpeech = value;
            if (value.Length > 0)
            {
                recentSpeech = value;
                Interlocked.Exchange(ref recentSpeechUntilTicks, 0);
            }
            else if (recentSpeech.Length > 0)
            {
                long hold = (long)(2500 * (Stopwatch.Frequency / 1000.0));
                Interlocked.Exchange(ref recentSpeechUntilTicks, Stopwatch.GetTimestamp() + hold);
            }
        }

        public void SetSpeechCallbacks(Action onTranscribingCallback, Action onListeningCallback)
        {
            onTranscribing = onTranscribingCallback;
            onListeningRefresh = onListeningCallback;
            conversationActive = onTranscribingCallback != null || onListeningCallback != null;
            if (!conversationActive) EmitZeroLevels();
        }

        public void SetLiveFeedbackCallbacks(Action<string> onLevelsCallback, Action<bool> onCheckingCallback)
        {
            onLevels = onLevelsCallback;
            onChecking = onCheckingCallback;
            if (onLevelsCallback == null) bandMeter.Reset();
        }

        internal void OnAudioFrame(byte[] frame, bool muted)
        {
            var sink = onLevels;
            if (sink == null) return;
            bool shouldEmit = (checkingActive || conversationActive) && string.IsNullOrEmpty(activeSpeech);
            var levels = bandMeter.Measure(frame, shouldEmit, muted || !string.IsNullOrEmpty(activeSpeech));
            if (levels != null) sink(levels);
        }

        internal void NotifyChecking(bool active)
        {
            if (checkingActive == active) return;
            checkingActive = active;
            var sink = onChecking;
            if (sink != null) sink(active);
            if (!active) EmitZeroLevels();
        }

        private void EmitZeroLevels()
        {
            var sink = onLevels;
            if (sink == null) return;
            var zero = bandMeter.Measure(null, true, true);
            if (zero != null) sink(zero);
        }

        public void DiscardBufferedInput()
        {
            var captured = microphone as ICapturedFrameSource;
            if (captured != null) captured.DiscardBacklog();
            if (wakeAudio != null) wakeAudio.Reset();
            recentSpeech = "";
            Interlocked.Exchange(ref recentSpeechUntilTicks, 0);
        }
    }
}
