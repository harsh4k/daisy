using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Oliver.Voice
{
    public static class DesktopVoice
    {
        public static void ValidateConnection(string origin, string token, string executor)
        {
            using (new DesktopActions(origin, token, executor)) { }
        }

        public static void Run(string origin, string token, string executor, bool wake, string checkout,
            bool voiceConversation = false)
        {
            var channel = new DesktopChannel(Console.In, Console.Out);
            VoiceDiagnostics.Enabled = voiceConversation;
            try
            {
                using (var microphone = VoiceMicrophone.Acquire())
                using (var listener = new WindowsListener(checkout, localCommands: true, inlineWake: voiceConversation))
                using (var actions = new DesktopActions(origin, token, executor))
                {
                    if (voiceConversation)
                    {
                        using (var brain = new LocalOllamaBrain())
                        {
                            var conversation = new VoiceConversation(actions, brain: brain);
                            brain.PrepareSession(channel.Stopping);
                            channel.RunConversation(listener, wake, conversation.Reply, conversation.Reset,
                                (text, stopping) => VoiceReadout.Speak(text, stopping, timeoutMilliseconds: 70000, softer: true),
                                listener.TakeWakeTurn, brain.PrepareSession);
                        }
                    }
                    else channel.Run(listener, wake, actions.Execute, WindowsListener.PlayCue, localApps: true);
                }
            }
            catch (InvalidOperationException error) { channel.Emit("error", "Oliver voice could not continue. " + error.Message); }
            catch (ArgumentException) { channel.Emit("error", "Check the Oliver desktop connection settings and reconnect."); }
        }
    }

    internal sealed partial class DesktopChannel
    {
        private const int MaxFrame = 16384;
        private readonly TextReader input;
        private readonly TextWriter output;
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly ManualResetEventSlim manual = new ManualResetEventSlim();
        private readonly BlockingCollection<Review> reviews = new BlockingCollection<Review>(1);
        private readonly object gate = new object();
        private readonly object emitGate = new object();
        private string phase = "idle";
        private Guid session;
        private CancellationTokenSource listening;
        internal CancellationToken Stopping { get { return stop.Token; } }

        public DesktopChannel(TextReader input, TextWriter output) { this.input = input; this.output = output; }

        private sealed class Review { public string Text; public bool Confirmed; }

        public void Emit(string type, string text = "", string action = "")
        {
            if (text.Length > 2200)
                text = text.Substring(0, char.IsHighSurrogate(text[2199]) ? 2199 : 2200) + "…";
            var json = new JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 4 };
            string sessionId;
            lock (gate) sessionId = session == Guid.Empty ? "" : session.ToString("N");
            var line = json.Serialize(new { v = 1, type, text, action, session = sessionId });
            lock (emitGate) { output.WriteLine(line); output.Flush(); }
            VoiceDiagnostics.Event(type);
        }

        internal void EmitActivity(string type, string text = "")
        {
            var json = new JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 4 };
            var line = json.Serialize(new { v = 1, type, text = text ?? "", action = "", session = "" });
            lock (emitGate) { output.WriteLine(line); output.Flush(); }
            if (type != "voice_levels") VoiceDiagnostics.Event(type);
        }

        public void Run(IDesktopSpeech listener, bool wake, Func<DesktopDraft, string, Guid, CancellationToken, string> execute,
            Action cue, bool localApps = false)
        {
            Task.Factory.StartNew(ReadControls, CancellationToken.None, TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    lock (gate) { phase = "idle"; session = Guid.Empty; }
                    Emit("ready");
                    var heardWake = AwaitStart(listener, wake);
                    if (heardWake && cue != null) cue();
                    lock (gate) { session = Guid.NewGuid(); }
                    var text = Capture(listener, automatic: heardWake);
                    if (text == null) continue;
                    DesktopDraft draft;
                    try { draft = DesktopDraft.Parse(text, localApps); }
                    catch (InvalidOperationException)
                    {
                        Emit("result", "Windows could not read the Start menu apps. Try again.");
                        continue;
                    }
                    if (draft == null)
                    {
                        var heard = text.Length <= 240 ? text : text.Substring(0, 239) + "…";
                        Emit("result", "I heard “" + heard + "”. Try “Open Notepad” or say “Open” followed by an app name from Start.");
                        continue;
                    }
                    lock (gate) { phase = "review"; }
                    Emit("draft", draft.Text, draft.Action);
                    Review answer;
                    var reviewed = reviews.TryTake(out answer, 60000, stop.Token);
                    lock (gate)
                    {
                        phase = "submitted";
                        Review stale;
                        reviews.TryTake(out stale);
                    }
                    if (!reviewed || !answer.Confirmed)
                    {
                        Emit("cancelled", "Request discarded.");
                        continue;
                    }
                    Emit("running", "", draft.Action);
                    try
                    {
                        Emit("result", execute(draft, draft.TakesPrompt ? answer.Text : draft.Text, session, stop.Token));
                    }
                    catch (System.ComponentModel.Win32Exception) { Emit("result", "Windows could not open the browser."); }
                }
            }
            catch (OperationCanceledException)
            {
                if (!stop.IsCancellationRequested) throw;
            }
            finally { stop.Cancel(); }
        }

        private bool AwaitStart(IDesktopSpeech listener, bool wake)
        {
            while (true)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (manual.IsSet)
                {
                    manual.Reset();
                    return false;
                }
                if (!wake)
                {
                    manual.Wait(stop.Token);
                    continue;
                }
                using (var active = SetListening("wake"))
                {
                    try
                    {
                        if (manual.IsSet) continue;
                        listener.OpenMicrophone();
                        while (!manual.IsSet)
                            if (listener.HeardWake(active.Token)) return true;
                    }
                    catch (OperationCanceledException)
                    {
                        if (!manual.IsSet) throw;
                    }
                    catch (IOException)
                    {
                        active.Token.WaitHandle.WaitOne(250);
                    }
                    finally
                    {
                        listener.CloseInput();
                        ClearListening();
                    }
                }
            }
        }

        private string Capture(IDesktopSpeech listener, bool automatic)
        {
            using (var active = SetListening("capture"))
            {
                try
                {
                    listener.OpenMicrophone(automatic);
                    Emit("listening");
                    var text = listener.ReadRequest(active.Token);
                    if (active.IsCancellationRequested) active.Token.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        Emit("cancelled", "No command heard. Try again.");
                        return null;
                    }
                    return text;
                }
                catch (OperationCanceledException)
                {
                    if (stop.IsCancellationRequested) throw;
                    Emit("cancelled", "Listening stopped.");
                    return null;
                }
                finally
                {
                    var buffered = listener as IBufferedDesktopSpeech;
                    if (buffered != null && stop.IsCancellationRequested) buffered.DiscardBufferedInput();
                    listener.CloseInput();
                    ClearListening();
                }
            }
        }

        private CancellationTokenSource SetListening(string name)
        {
            lock (gate)
            {
                phase = name;
                listening = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                return listening;
            }
        }

        private void ClearListening()
        {
            lock (gate) { phase = "between"; listening = null; }
        }

        private void ReadControls()
        {
            var json = new JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 4 };
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var line = ReadFrame();
                    if (line == null) break;
                    Dictionary<string, object> fields;
                    try { fields = json.Deserialize<Dictionary<string, object>>(line); }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    object version, kind, id, text;
                    if (fields == null || !fields.TryGetValue("v", out version) || !Equals(version, 1) ||
                        !fields.TryGetValue("type", out kind) || !(kind is string)) continue;
                    if ((string)kind == "shutdown") break;
                    lock (gate)
                    {
                        if ((string)kind == "listen" && (phase == "idle" || phase == "wake"))
                        {
                            manual.Set();
                            if (listening != null) listening.Cancel();
                            continue;
                        }
                        if (!fields.TryGetValue("session", out id) || !Equals(id, session.ToString("N")))
                            continue;
                        if ((string)kind == "cancel" && (phase == "capture" || phase == "conversation"))
                        {
                            listening.Cancel();
                            continue;
                        }
                        if (phase != "review" || ((string)kind != "confirm" && (string)kind != "cancel")) continue;
                        fields.TryGetValue("text", out text);
                        if (text != null && (!(text is string) || ((string)text).Length > 3000)) continue;
                        if (reviews.TryAdd(new Review { Text = text as string, Confirmed = (string)kind == "confirm" }))
                            phase = "submitted";
                    }
                }
            }
            catch (IOException) { }
            finally { stop.Cancel(); }
        }

        private string ReadFrame()
        {
            var line = new StringBuilder();
            int code;
            while ((code = input.Read()) != -1 && code != '\n')
            {
                if (line.Length >= MaxFrame) return null;
                line.Append((char)code);
            }
            if (code == -1) return null;
            var text = line.ToString();
            return Encoding.UTF8.GetByteCount(text) > MaxFrame ? null : text;
        }
    }
}
