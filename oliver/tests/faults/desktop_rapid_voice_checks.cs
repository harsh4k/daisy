using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace Oliver.Voice
{
    public static partial class DesktopConversationChecks
    {
        private static void CheckBackToBackActions()
        {
            CheckActionQueue(new[] { "Oliver, open Notepad", "Oliver, open Steam", "Oliver, open Brave" },
                "open Calculator|open Notepad|open Steam|open Brave");
            CheckActionQueue(new[] { "Oliver, actually, open Notepad" }, "actually, open Notepad");
            CheckActionQueue(new[] { "Oliver, stop listening" }, "");
            CheckCompletedEffectReportingAndNoRetry();
            CheckCaptureTimeEchoAndSpeechBacklog();
            CheckWakeAttemptsAcrossDroppedSilence();
            CheckNoiseFloorNotTrainedOnSpeech();
            CheckSelfEchoCompletesSentenceAndKeepsListening();
            CheckFallbackLoopCapPreventsSpam();
            CheckWakeNoLockoutAfterLoudBurst();
            CheckSlowSttOverlappingFourCommandsAndLifecycle();
        }

        private static void CheckActionQueue(string[] followUp, string expected)
        {
            var controls = new Frames(manual: false);
            var executed = new List<string>();
            var speechCount = 0;
            using (var listener = new BurstSpeech(followUp))
            {
                new DesktopChannel(controls, new Events(controls)).RunConversation(listener, true,
                    (request, stopping) => new VoiceReply("Working.", deferred =>
                    {
                        deferred.ThrowIfCancellationRequested();
                        executed.Add(request);
                        return null;
                    }, request + " already finished."), () => { }, (reply, stopping) =>
                    {
                        if (++speechCount > followUp.Length) return true;
                        listener.Speaking.Set();
                        if (!stopping.WaitHandle.WaitOne(1800))
                            throw new InvalidOperationException("The new input did not cut off speech.");
                        stopping.ThrowIfCancellationRequested();
                        return false;
                    }, () => "open Calculator");
            }
            if (string.Join("|", executed) != expected)
                throw new InvalidOperationException("Spoken interruption lost or repeated actions. Executed: " +
                    string.Join("|", executed));
        }

        private static void CheckCompletedEffectReportingAndNoRetry()
        {
            var controls = new Frames(manual: false);
            var executed = new List<string>();
            var spoken = new List<string>();
            using (var listener = new OutcomeInterruptSpeech(new[] { "Wait, stop.", "Stop listening." }))
            {
                new DesktopChannel(controls, new Events(controls)).RunConversation(listener, true,
                    (request, stopping) => new VoiceReply(null, deferred =>
                    {
                        executed.Add(request);
                        return "Calculator opened.";
                    }, "Calculator opened."), () => { }, (reply, stopping) =>
                    {
                        spoken.Add(reply);
                        if (reply == "Calculator opened.")
                        {
                            listener.OutcomeStarted.Set();
                            stopping.WaitHandle.WaitOne(1500);
                            stopping.ThrowIfCancellationRequested();
                        }
                        return true;
                    }, () => "open Calculator");
            }
            if (executed.Count != 1 || executed[0] != "open Calculator" ||
                !spoken.Contains("Stopped. Calculator opened."))
                throw new InvalidOperationException("Completed effect was repeated or not reported on late stop: " +
                    string.Join("|", spoken));
        }

        private static void CheckCaptureTimeEchoAndSpeechBacklog()
        {
            var backlog = new AudioBacklog();
            var random = new Random(4242);
            var render = new short[InputEndpoint.FrameSamples];
            var silentRender = new short[InputEndpoint.FrameSamples];
            for (int i = 0; i < render.Length; i++)
                render[i] = (short)(i % 8 == 0 ? random.Next(-8000, 8000) : render[i - 1]);
            var echoMic = Array.ConvertAll(render, s => (short)(s / 3));

            long ticks = Stopwatch.GetTimestamp();
            long step = Stopwatch.Frequency / 50;
            backlog.Publish(new short[InputEndpoint.FrameSamples], render, true, false, ticks);
            for (int f = 0; f < 5; f++)
                backlog.Publish(echoMic, silentRender, true, true, ticks += step);

            var userVoice = SineSamples(1400, 11);
            for (int f = 0; f < 14; f++)
                backlog.Publish(userVoice, silentRender, true, true, ticks += step);
            for (int f = 0; f < 18; f++)
                backlog.Publish(new short[InputEndpoint.FrameSamples], silentRender, true, false, ticks += step);
            for (int f = 0; f < 4; f++)
                backlog.Publish(new short[InputEndpoint.FrameSamples], render, true, false, ticks += step);

            using (var stream = new BacklogStream(backlog))
            {
                var command = new WakeAudio().ReadCommand(stream, CancellationToken.None, _ => true);
                if (command == null || command.Length < InputEndpoint.FrameSamples * 2 * 14)
                    throw new InvalidOperationException("Buffered command onset was lost or falsely suppressed by later playback.");
            }

            backlog.Clear();
            for (int f = 0; f < 25; f++)
                backlog.Publish(new short[InputEndpoint.FrameSamples], null, false, false, ticks += step);
            for (int f = 0; f < 30; f++)
                backlog.Publish(userVoice, null, false, true, ticks += step);
            for (int f = 0; f < 35; f++)
                backlog.Publish(new short[InputEndpoint.FrameSamples], null, false, false, ticks += step);
            if (backlog.QueuedFrames != AudioBacklog.MaxFrames || backlog.DroppedVoicedFrames != 0 ||
                backlog.QueuedBytes > 48000)
                throw new InvalidOperationException("Speech-aware backlog dropped voiced onset or exceeded memory cap.");
        }

        private static void CheckNoiseFloorNotTrainedOnSpeech()
        {
            var signal = new MicrophoneSignal();
            for (int i = 0; i < 6; i++) signal.Activity(120);
            for (int i = 0; i < 250; i++)
                if (signal.Activity(2500000) <= 0)
                    throw new InvalidOperationException("Sustained user speech stopped registering activity.");
            if (signal.Activity(600) <= 0)
                throw new InvalidOperationException("Noise estimate trained on loud speech and missed quiet follow-up speech.");
        }

        private static void CheckSelfEchoCompletesSentenceAndKeepsListening()
        {
            if (!WindowsListener.LooksLikePlayback("I didn't quite catch what you wanted", "I didn't quite catch what you wanted. Try asking me to switch apps.") ||
                !WindowsListener.LooksLikePlayback("try asking me switch apps", "I didn't quite catch what you wanted. Try asking me to switch apps.") ||
                WindowsListener.LooksLikePlayback("wait, stop", "Please wait, stop is not needed.") ||
                WindowsListener.LooksLikePlayback("open Brave", "I didn't quite catch what you wanted."))
                throw new InvalidOperationException("Playback echo matcher missed partial self-echo or blocked a real command.");

            // Simulate speaker leak arriving while TTS is active (HasLoopback=true, captureEcho=false):
            // TTS must finish uninterrupted, echo must be discarded without closing, and the real follow-up must execute.
            var executed = new List<string>();
            var completedFullSpeech = false;
            var feeder = new ScriptedMicFactory();
            feeder.EnqueueStream(BuildStream(
                Utterance(2, 900, 48, 20),  // Wake: "Oliver, open Calculator"
                Utterance(11, 1400, 14, 18), // Un-suppressed self-echo leak during TTS -> transcribed as echo
                Utterance(12, 1100, 12, 18), // Empty/unintelligible mumble -> must keep listening, not close
                Utterance(3, 1200, 12, 55), // Real follow-up: "open Notepad"
                Utterance(6, 1100, 12, 20)  // "stop listening"
            ));
            var model = new SlowTaggedSpeechModel(sttDelayMs: 60);
            var controls = new Frames(manual: false);
            var events = new Events(controls, conversations: 1);
            using (var listener = new WindowsListener(model, feeder.Create, localCommands: true, inlineWake: true))
            {
                new DesktopChannel(controls, events).RunConversation(listener, true,
                    (request, stopping) => new VoiceReply("Opening " + request + " right now.", deferred =>
                    {
                        executed.Add(request);
                        return null;
                    }), () => { }, (reply, stopping) =>
                    {
                        if (reply.StartsWith("Opening open Calculator", StringComparison.Ordinal))
                        {
                            if (stopping.WaitHandle.WaitOne(260))
                                throw new InvalidOperationException("Self-echo cut off Oliver mid-sentence.");
                            completedFullSpeech = true;
                        }
                        return true;
                    }, listener.TakeWakeTurn);
            }
            if (!completedFullSpeech || string.Join("|", executed) != "open Calculator|open Notepad")
                throw new InvalidOperationException("Self-echo or empty transcript closed session early. Executed: " +
                    string.Join("|", executed));
        }

        private static void CheckFallbackLoopCapPreventsSpam()
        {
            var controls = new Frames(manual: false);
            var spoken = new List<string>();
            using (var listener = new BurstSpeech(new[] { "garbled one", "garbled two", "garbled three" }))
            {
                new DesktopChannel(controls, new Events(controls)).RunConversation(listener, true,
                    (request, stopping) => new VoiceReply("I didn't catch that.", isFallback: true), () => { },
                    (reply, stopping) =>
                    {
                        spoken.Add(reply);
                        listener.Speaking.Set();
                        return true;
                    }, () => "garbled zero");
            }
            if (spoken.Count > 2)
                throw new InvalidOperationException("Consecutive fallbacks spammed instead of ending cleanly. Count: " + spoken.Count);
        }

        private static void CheckWakeNoLockoutAfterLoudBurst()
        {
            // Sustained loud shout past AddressFrames (260) must return the clip (not lock out in waitingForQuiet)
            // and must never raise noiseFloor enough to miss a normal/quiet wake right afterward.
            var frames = new List<short[]>();
            var quiet = new short[InputEndpoint.FrameSamples];
            for (int i = 0; i < 15; i++) frames.Add(quiet);
            var shout = SineSamples(6500, 12);
            for (int i = 0; i < 275; i++) frames.Add(shout);
            for (int i = 0; i < 20; i++) frames.Add(quiet);
            var follow = SineSamples(320, 14);
            for (int i = 0; i < 20; i++) frames.Add(follow);
            for (int i = 0; i < 40; i++) frames.Add(quiet);

            var stream = BuildStream(frames.ToArray());
            stream.StartFeed();
            using (stream)
            {
                var wake = new WakeAudio();
                var first = wake.ReadUtterance(stream, CancellationToken.None, addressed: true);
                if (first == null || first.Length < InputEndpoint.FrameSamples * 2 * 250)
                    throw new InvalidOperationException("Addressed wake discarded loud speech instead of returning it.");
                var second = wake.ReadUtterance(stream, CancellationToken.None, addressed: true);
                if (second == null || second.Length < InputEndpoint.FrameSamples * 2 * 15)
                    throw new InvalidOperationException("Wake detector locked out normal speech after loud burst.");
            }
        }

        private static void CheckSlowSttOverlappingFourCommandsAndLifecycle()
        {
            var executed = new List<string>();
            var feeder = new ScriptedMicFactory();
            var model = new SlowTaggedSpeechModel(sttDelayMs: 140);

            feeder.EnqueueStream(BuildStream(
                Utterance(1, 900, 12, 42),   // Negative speech -> rejected
                Utterance(2, 55, 48, 20),    // Quiet wake-addressed command 1: "Oliver, open Calculator"
                Utterance(3, 1200, 12, 18),  // Follow-up 2 overlapping slow STT: "open Notepad"
                Utterance(4, 1300, 12, 18),  // Follow-up 3 overlapping slow STT: "open Steam"
                Utterance(5, 5800, 12, 65),  // Louder 4th command: "Oliver, open Brave" (completes before stop)
                Utterance(6, 1100, 12, 20)   // Spoken stop after 4th command completes: "stop listening"
            ));
            feeder.EnqueueDisconnectOnce();
            feeder.EnqueueStream(BuildStream(
                Utterance(7, 900, 12, 42),   // Bare wake: "Oliver"
                Utterance(8, 950, 12, 18),   // Pause: "one second"
                Utterance(9, 1100, 12, 18),  // Command: "open Calculator" (interrupted before execution)
                Utterance(10, 1200, 12, 65), // Correction: "actually, open Notepad" (completes before stop)
                Utterance(6, 1100, 12, 20)   // End session: "stop listening"
            ));

            var controls = new Frames(manual: false);
            var events = new Events(controls, conversations: 2);
            using (var listener = new WindowsListener(model, feeder.Create, localCommands: true, inlineWake: true))
            {
                new DesktopChannel(controls, events).RunConversation(listener, true,
                    (request, stopping) => new VoiceReply("Working on " + request + ".", deferred =>
                    {
                        deferred.ThrowIfCancellationRequested();
                        executed.Add(request);
                        return null;
                    }), () => { }, (reply, stopping) =>
                    {
                        int wait = reply.StartsWith("Working on open Calculator", StringComparison.Ordinal) && executed.Count >= 4
                            ? 500 : 90;
                        stopping.WaitHandle.WaitOne(wait);
                        stopping.ThrowIfCancellationRequested();
                        return true;
                    }, listener.TakeWakeTurn);

                if (feeder.LastStream != null && feeder.LastStream.QueuedFrames != 0)
                    throw new InvalidOperationException("Stale audio remained queued after ending the conversation.");
            }

            var expected = "open Calculator|open Notepad|open Steam|open Brave|actually, open Notepad";
            if (string.Join("|", executed) != expected || feeder.Switches < 2)
                throw new InvalidOperationException("Slow-STT rapid sequence mismatch. Executed: " +
                    string.Join("|", executed) + " (switches: " + feeder.Switches + ").");
        }
    }
}
