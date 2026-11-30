using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Oliver.Voice
{
    internal interface IConversationInterruption
    {
        string CaptureInterruption(string speaking, Action onSpeech, Action cutOff, CancellationToken stopping);
    }

    internal static class VoiceTurn
    {
        private const int FollowUpMilliseconds = 9000;
        private const int FinishSpeechMilliseconds = 10000;

        public static bool Run(IConversationInterruption listener, string speaking, Func<CancellationToken, bool> reply,
            CancellationToken stopping, out string next, Action onListening = null,
            int followUpMilliseconds = FollowUpMilliseconds,
            Func<CancellationToken, CancellationToken, bool> afterReply = null, Func<string, bool> replaces = null)
        {
            bool interrupted;
            return RunCore(listener, speaking, reply, stopping, out next, out interrupted, onListening,
                followUpMilliseconds, afterReply, replaces);
        }

        internal static bool RunCore(IConversationInterruption listener, string speaking, Func<CancellationToken, bool> reply,
            CancellationToken stopping, out string next, out bool wasInterrupted, Action onListening = null,
            int followUpMilliseconds = FollowUpMilliseconds,
            Func<CancellationToken, CancellationToken, bool> afterReply = null, Func<string, bool> replaces = null)
        {
            next = null;
            wasInterrupted = false;
            if (listener == null) return reply(stopping) && (afterReply == null || afterReply(stopping, stopping));

            using (var operation = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            using (var action = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            using (var capture = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                var state = new object();
                bool finished = false, interrupted = false, speechStarted = false;
                long cutTicks = 0;
                var incoming = Task.Factory.StartNew(() =>
                {
                    try
                    {
                        var heard = listener.CaptureInterruption(speaking, () =>
                        {
                            lock (state)
                            {
                                if (!finished || interrupted || capture.IsCancellationRequested ||
                                    stopping.IsCancellationRequested) return;
                                if (speechStarted) return;
                                speechStarted = true;
                                capture.CancelAfter(FinishSpeechMilliseconds);
                                if (onListening != null) onListening();
                            }
                        }, () =>
                        {
                            lock (state)
                            {
                                if (finished) return;
                                if (!interrupted) cutTicks = VoiceTelemetry.NowTicks();
                                interrupted = true;
                                operation.Cancel();
                                capture.CancelAfter(FinishSpeechMilliseconds);
                            }
                        }, capture.Token);
                        if (heard != null && replaces != null && replaces(heard))
                        {
                            VoiceTelemetry.Mark("action_cancel_requested");
                            action.Cancel();
                        }
                        return heard;
                    }
                    catch (OperationCanceledException) { if (!capture.IsCancellationRequested) throw; }
                    catch (IOException) { /* The current reply can finish if the input disconnects. */ }
                    catch (InvalidOperationException) { /* The next turn can reopen the input. */ }
                    return null;
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                bool completed = false;
                try
                {
                    try { completed = reply(operation.Token); }
                    catch (OperationCanceledException) { if (!operation.IsCancellationRequested) throw; }
                    finally
                    {
                        long cut = Interlocked.Read(ref cutTicks);
                        if (cut > 0 && operation.IsCancellationRequested)
                            VoiceTelemetry.RecordSpan("barge_in_stop_ms", cut);
                    }

                    if (afterReply != null && (completed || operation.IsCancellationRequested))
                    {
                        // The cutoff stops only audio. Finish the captured phrase before deciding whether to cancel the action.
                        if (operation.IsCancellationRequested) incoming.GetAwaiter().GetResult();
                        if (!action.IsCancellationRequested)
                        {
                            try { completed = afterReply(action.Token, operation.Token); }
                            catch (OperationCanceledException)
                            {
                                if (!action.IsCancellationRequested && !operation.IsCancellationRequested) throw;
                            }
                        }
                    }
                }
                finally
                {
                    lock (state)
                    {
                        finished = true;
                        wasInterrupted = interrupted;
                        if (!interrupted)
                        {
                            if (completed && onListening != null && !stopping.IsCancellationRequested && !incoming.IsCompleted)
                            {
                                capture.CancelAfter(speechStarted ? FinishSpeechMilliseconds : followUpMilliseconds);
                                onListening();
                            }
                            else capture.Cancel();
                        }
                    }
                    next = incoming.GetAwaiter().GetResult();
                }
                stopping.ThrowIfCancellationRequested();
                return completed || (interrupted && next == null);
            }
        }
    }
}
