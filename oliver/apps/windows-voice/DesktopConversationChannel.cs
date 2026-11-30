using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Oliver.Voice
{
    internal sealed partial class DesktopChannel
    {
        private static readonly Regex SpokenAddress = new Regex(
            @"\A(?:(?:hey|hi|hello|okay|ok|yo|alright|uh|um)[,\s]+oliver[,\s:.!?–—-]+(?=\S)|(?:oliver(?=$|[,\s:.!?–—-])[,\s:.!?–—-]*)+(?:wake up(?=$|[,\s:.!?–—-])[,\s:.!?–—-]*(?:and\s+)?)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ActionCancel = new Regex(
            @"\A(?:(?:wait|hold on|actually)[, .!]+\s*(?:stop|cancel|never mind)|(?:stop|cancel) that|never mind)(?:[, ]+oliver)?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public void RunConversation(IDesktopSpeech listener, bool wake, Func<string, CancellationToken, VoiceReply> reply,
            Action reset, Func<string, CancellationToken, bool> speak, Func<string> wakeRequest = null,
            Action<CancellationToken> sessionStarted = null)
        {
            Task.Factory.StartNew(ReadControls, CancellationToken.None, TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            var liveFeedback = listener as IBufferedDesktopSpeech;
            if (liveFeedback != null)
                liveFeedback.SetLiveFeedbackCallbacks(levels => EmitActivity("voice_levels", levels),
                    active => EmitActivity(active ? "voice_checking" : "voice_checking_end"));
            reset();
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    lock (gate) { phase = "idle"; session = Guid.Empty; }
                    Emit("ready");
                    var heardWake = AwaitStart(listener, wake);
                    lock (gate) { session = Guid.NewGuid(); }
                    var first = heardWake && wakeRequest != null ? wakeRequest() : null;
                    reset();
                    using (var active = SetListening("conversation"))
                    {
                        try
                        {
                            if (sessionStarted != null) sessionStarted(active.Token);
                            Converse(listener, reply, speak, first, heardWake, active.Token);
                        }
                        catch (System.IO.IOException) { VoiceTelemetry.Mark("vad", "error"); }
                        catch (OperationCanceledException)
                        {
                            DiscardBacklog(listener);
                            if (!active.IsCancellationRequested) throw;
                        }
                        finally
                        {
                            active.Cancel();
                            DiscardBacklog(listener);
                            ClearListening();
                            reset();
                        }
                    }
                    if (!stop.IsCancellationRequested)
                    {
                        var windows = listener as WindowsListener;
                        if (windows != null && wake) windows.MarkWakeRearmed();
                        Emit("voice_ended");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (!stop.IsCancellationRequested) throw;
            }
            finally
            {
                if (liveFeedback != null) liveFeedback.SetLiveFeedbackCallbacks(null, null);
                stop.Cancel();
            }
        }

        private void Converse(IDesktopSpeech listener, Func<string, CancellationToken, VoiceReply> reply,
            Func<string, CancellationToken, bool> speak, string text, bool automatic, CancellationToken stopping)
        {
            var buffered = listener as IBufferedDesktopSpeech;
            if (buffered != null)
                buffered.SetSpeechCallbacks(() => Emit("voice_thinking"), () => Emit("voice_listening"));
            try
            {
                if (text != null) Emit("voice_listening");
                bool prevInterrupted = false, prevEffectFinished = false;
                string prevEffectSummary = null;
                int consecutiveFallbacks = 0;
                while (true)
                {
                    stopping.ThrowIfCancellationRequested();
                    bool unclear = false;
                    if (text == null)
                    {
                        try
                        {
                            listener.OpenMicrophone(automatic: automatic);
                            Emit("voice_listening");
                            text = listener.ReadRequest(stopping);
                            var receiver = listener as WindowsListener;
                            unclear = text == null && receiver != null && receiver.HeardUnclearInput;
                        }
                        finally { listener.CloseInput(); }
                    }
                    long turnReceivedTicks = VoiceTelemetry.NowTicks();
                    stopping.ThrowIfCancellationRequested();
                    if (!unclear && string.IsNullOrWhiteSpace(text)) return;
                    text = WithoutAddress(text);
                    if (!unclear && (text.Length == 0 || VoiceConversation.IsPause(text)))
                    {
                        text = null;
                        continue;
                    }
                    bool cancelOnly = ActionCancel.IsMatch(text);
                    var done = !cancelOnly && VoiceConversation.IsStop(text);
                    Emit("voice_thinking");
                    VoiceReply answer;
                    if (unclear)
                    {
                        answer = new VoiceReply("I heard you, but couldn't make out the words. Try again.", isFallback: true);
                    }
                    else if (cancelOnly)
                    {
                        var cancelledText = prevInterrupted && prevEffectFinished && !string.IsNullOrWhiteSpace(prevEffectSummary)
                            ? "Stopped. " + prevEffectSummary : "Stopped.";
                        answer = new VoiceReply(cancelledText);
                    }
                    else if (done)
                    {
                        var stopText = prevInterrupted && prevEffectFinished && !string.IsNullOrWhiteSpace(prevEffectSummary)
                            ? prevEffectSummary + " Okay." : "Okay.";
                        answer = new VoiceReply(stopText);
                    }
                    else
                    {
                        answer = reply(text, stopping);
                        if (prevInterrupted && prevEffectFinished && VoiceConversation.IsCorrection(text) &&
                            !string.IsNullOrWhiteSpace(prevEffectSummary))
                        {
                            var prefix = prevEffectSummary.Trim();
                            answer = new VoiceReply(
                                string.IsNullOrWhiteSpace(answer.Speech) ? prefix : prefix + " " + answer.Speech,
                                answer.AfterSpeech, answer.CompletedSummary);
                        }
                    }
                    stopping.ThrowIfCancellationRequested();
                    var continuous = done ? null : listener as IConversationInterruption;
                    int executedOnce = 0;
                    bool effectFinished = false;
                    string effectSummary = null;
                    Func<CancellationToken, CancellationToken, bool> afterReply = answer.AfterSpeech == null ? null :
                        (Func<CancellationToken, CancellationToken, bool>)((action, readout) =>
                            CompleteAction(answer, speak, buffered, ref executedOnce, out effectFinished, out effectSummary,
                                action, readout));

                    bool wasInterrupted;
                    string next;
                    bool recordedReplyStart = false;
                    if (answer.IsFallback) consecutiveFallbacks++;
                    else consecutiveFallbacks = 0;
                    bool stopAfterFallback = consecutiveFallbacks >= 2;
                    if (stopAfterFallback) continuous = null;
                    if (buffered != null && !string.IsNullOrWhiteSpace(answer.Speech))
                        buffered.SetActiveSpeech(answer.Speech);
                    bool completed;
                    try
                    {
                        completed = VoiceTurn.RunCore(continuous, answer.Speech, token =>
                        {
                            if (!recordedReplyStart)
                            {
                                recordedReplyStart = true;
                                VoiceTelemetry.RecordSpan("end_of_speech_to_reply_ms", turnReceivedTicks);
                                VoiceTelemetry.Mark("reply_start");
                            }
                            return Respond(answer.Speech, speak, buffered, token);
                        }, stopping, out next, out wasInterrupted, () => Emit("voice_listening"),
                            afterReply: afterReply, replaces: ReplacesPending);
                    }
                    finally
                    {
                        if (buffered != null) buffered.SetActiveSpeech("");
                    }

                    prevInterrupted = wasInterrupted;
                    prevEffectFinished = effectFinished;
                    prevEffectSummary = effectSummary;

                    if (!completed && next == null)
                    {
                        VoiceTelemetry.Mark("playback", "error");
                        return;
                    }
                    if (done || stopAfterFallback || (continuous != null && next == null)) return;
                    text = next;
                    if (text != null && !completed) Emit("voice_listening");
                }
            }
            finally
            {
                if (buffered != null) buffered.SetSpeechCallbacks(null, null);
            }
        }

        internal static string WithoutAddress(string text)
        {
            return SpokenAddress.Replace((text ?? "").Trim(), "", 1).Trim();
        }

        internal static bool ReplacesPending(string heard)
        {
            var text = WithoutAddress(heard);
            return ActionCancel.IsMatch(text) || VoiceConversation.IsStop(text) ||
                VoiceConversation.IsPause(text) || VoiceConversation.IsCorrection(text);
        }

        private static void DiscardBacklog(IDesktopSpeech listener)
        {
            var buffered = listener as IBufferedDesktopSpeech;
            if (buffered != null)
            {
                buffered.SetActiveSpeech("");
                buffered.DiscardBufferedInput();
            }
        }

        private bool CompleteAction(VoiceReply answer, Func<string, CancellationToken, bool> speak,
            IBufferedDesktopSpeech buffered, ref int executedOnce, out bool effectFinished, out string effectSummary,
            CancellationToken action, CancellationToken readout)
        {
            effectFinished = false;
            effectSummary = null;
            action.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref executedOnce, 1) != 0) return true;
            Emit("voice_thinking");
            long actionStart = VoiceTelemetry.NowTicks();
            VoiceTelemetry.Mark("action_start");
            string outcome;
            try
            {
                outcome = answer.AfterSpeech(action);
                effectFinished = true;
                effectSummary = !string.IsNullOrWhiteSpace(outcome) ? outcome : answer.CompletedSummary;
                VoiceTelemetry.RecordSpan("action_ms", actionStart);
                VoiceTelemetry.Mark("action_end", "completed");
            }
            catch (OperationCanceledException)
            {
                VoiceTelemetry.Mark("action_end", "cancelled");
                throw;
            }
            catch (InvalidOperationException)
            {
                VoiceTelemetry.RecordSpan("action_ms", actionStart);
                VoiceTelemetry.Mark("action_end", "error");
                outcome = "Windows couldn't complete that.";
            }
            catch (System.ComponentModel.Win32Exception)
            {
                VoiceTelemetry.RecordSpan("action_ms", actionStart);
                VoiceTelemetry.Mark("action_end", "error");
                outcome = "Windows couldn't complete that.";
            }
            return readout.IsCancellationRequested || Respond(outcome, speak, buffered, readout);
        }

        private bool Respond(string text, Func<string, CancellationToken, bool> speak,
            IBufferedDesktopSpeech buffered, CancellationToken stopping)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (buffered != null) buffered.SetActiveSpeech(text);
            Emit("voice_speaking");
            try { return speak(text, stopping); }
            finally { if (buffered != null) buffered.SetActiveSpeech(""); }
        }
    }
}
