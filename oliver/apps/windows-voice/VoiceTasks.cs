using System;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    public sealed class VoiceTasks : IDisposable
    {
        private static readonly Regex OpenNotepad = new Regex(
            @"\A(?:please )?open notepad(?: on my laptop)?[.!]?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly VoiceTaskClient client;
        private readonly Guid? requestedExecutor;
        private Guid executor;
        private Guid? unconfirmedRequest;

        public VoiceTasks(string origin, string credential, string executorId)
        {
            if (!string.IsNullOrWhiteSpace(executorId))
            {
                Guid id;
                if (!Guid.TryParseExact(executorId.Trim(), "D", out id))
                    throw new ArgumentException("Enter a Windows executor ID in UUID format.");
                requestedExecutor = id;
            }
            client = new VoiceTaskClient(origin, credential);
        }

        public void Connect(CancellationToken stopping)
        {
            var enrolled = client.Executors(stopping);
            if (requestedExecutor.HasValue && enrolled.Contains(requestedExecutor.Value))
            {
                executor = requestedExecutor.Value;
            }
            else if (requestedExecutor.HasValue || enrolled.Length == 0)
            {
                throw new InvalidOperationException("Pair a Windows executor for this owner or check the selected executor ID.");
            }
            else if (enrolled.Length > 1)
            {
                Console.WriteLine("Enrolled Windows executor IDs:");
                foreach (var id in enrolled) Console.WriteLine("  {0}", id);
                throw new InvalidOperationException("More than one Windows executor is enrolled. Restart with -ExecutorId <id>.");
            }
            else
            {
                executor = enrolled[0];
            }
            Console.WriteLine("Voice tasks ready for Windows executor {0}. You confirm each task with the keyboard.", executor);
        }

        public string Handle(string text, CancellationToken stopping)
        {
            return Handle(text, prompt => ConfirmAtKeyboard(prompt, stopping), stopping);
        }

        public string Handle(string text, Func<string, bool> confirm, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            if (executor == Guid.Empty) throw new InvalidOperationException("Connect Oliver voice to a Windows executor first.");
            if (!IsNotepad(text))
            {
                Console.WriteLine("The available voice command is “Open Notepad”.");
                return null;
            }

            var action = unconfirmedRequest.HasValue ? "Retry the previous Open Notepad request" : "Send Open Notepad";
            if (!confirm(string.Format("{0} to Windows executor {1}?", action, executor)))
            {
                Console.WriteLine("No request sent.");
                return null;
            }

            var requestId = unconfirmedRequest ?? Guid.NewGuid();
            VoiceTask task;
            try
            {
                task = client.Submit(requestId, executor, stopping);
                unconfirmedRequest = null;
            }
            catch (VoiceHostException error)
            {
                if (error.Unconfirmed) unconfirmedRequest = requestId;
                Console.WriteLine(error.Message);
                if (unconfirmedRequest.HasValue)
                {
                    Console.WriteLine("Submission unconfirmed. Say “Open Notepad” again to retry the same request.");
                    Console.WriteLine("Check recent tasks on your paired phone before starting a new request.");
                }
                return null;
            }

            Console.WriteLine("Task {0}", task.Id);
            var result = Track(task, stopping);
            Console.WriteLine(result);
            return result;
        }

        private static bool ConfirmAtKeyboard(string prompt, CancellationToken stopping)
        {
            while (Console.KeyAvailable) Console.ReadKey(true);
            Console.WriteLine("{0} Press Y to send or N to discard.", prompt);
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                stopping.ThrowIfCancellationRequested();
                if (Console.KeyAvailable)
                {
                    var key = Console.ReadKey(true).Key;
                    if (key == ConsoleKey.Y) return true;
                    if (key == ConsoleKey.N || key == ConsoleKey.Escape) return false;
                }
                stopping.WaitHandle.WaitOne(100);
            }
            return false;
        }

        private string Track(VoiceTask task, CancellationToken stopping)
        {
            using (var tracking = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                tracking.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    var result = ResultText(task);
                    while (result == null)
                    {
                        tracking.Token.WaitHandle.WaitOne(600);
                        tracking.Token.ThrowIfCancellationRequested();
                        task = client.Status(task.Id, tracking.Token);
                        result = ResultText(task);
                    }
                    return result;
                }
                catch (VoiceHostException error)
                {
                    Console.WriteLine(error.Message);
                }
                catch (OperationCanceledException)
                {
                    stopping.ThrowIfCancellationRequested();
                }
            }
            return task.State == "waiting_for_device"
                ? "Last seen waiting for Windows. Check recent tasks for updates."
                : "The task was accepted. Check recent tasks for updates.";
        }

        internal static bool IsNotepad(string text)
        {
            return OpenNotepad.IsMatch(Regex.Replace(text ?? "", @"\s+", " ").Trim());
        }

        internal static string ResultText(VoiceTask task)
        {
            switch (task.State)
            {
                case "succeeded":
                    if (task.Result == "opened") return "Notepad is open.";
                    if (task.Result == "already_open") return "Notepad was already open.";
                    return "The task finished. Check recent tasks for its result.";
                case "needs_input": return "Windows needs attention before the task can run.";
                case "cancelled": return "The task was cancelled.";
                case "expired": return "The task expired.";
                case "outcome_unknown": return "Windows could not verify the outcome.";
                case "waiting_for_device":
                case "leased":
                case "executing":
                case "cancel_requested": return null;
                default: return "Check recent tasks for this task’s latest status.";
            }
        }

        public void Dispose() { client.Dispose(); }
    }
}
