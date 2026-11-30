using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace Oliver.Voice
{
    internal enum DraftWrite { Saved, ExistingDraft, ChangedTarget, Unverified }

    internal sealed class VerifiedComposer
    {
        private static readonly string[] BrowserProcesses = { "brave", "chrome", "msedge", "firefox" };
        private readonly IntPtr window;
        private readonly uint process;
        private readonly string app;
        private readonly string recipient;
        private readonly string context;
        private readonly int[] identity;
        private readonly object valuePattern;

        private VerifiedComposer(IntPtr window, uint process, string app, string recipient, string context,
                                 int[] identity, object valuePattern)
        {
            this.window = window;
            this.process = process;
            this.app = app;
            this.recipient = recipient;
            this.context = context;
            this.identity = identity;
            this.valuePattern = valuePattern;
        }

        internal static VerifiedComposer Capture(string app, string recipient = null)
        {
            var front = GetForegroundWindow();
            var active = CaptureWindow(front, app, recipient);
            if (active != null) return active;

            VerifiedComposer found = null;
            var names = app == "claude" ? new[] { app }.Concat(BrowserProcesses) : new[] { app };
            foreach (var name in names)
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                    {
                        IntPtr window;
                        try { window = process.MainWindowHandle; }
                        catch (InvalidOperationException) { continue; }
                        if (window == front) continue;
                        var verified = CaptureWindow(window, app, recipient);
                        if (verified == null) continue;
                        if (found != null) return null;
                        found = verified;
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            return found;
        }

        private static VerifiedComposer CaptureWindow(IntPtr window, string app, string recipient)
        {
            try
            {
                uint pid;
                if (window == IntPtr.Zero || !IsWindowVisible(window) || GetWindowThreadProcessId(window, out pid) == 0)
                    return null;
                string name;
                using (var process = Process.GetProcessById((int)pid)) name = process.ProcessName;
                bool browser = app == "claude" && IsBrowser(name);
                if (!browser && !string.Equals(name, app, StringComparison.OrdinalIgnoreCase)) return null;
                var elementType = FocusedTextTarget.AutomationType("AutomationElement");
                var root = elementType.GetMethod("FromHandle").Invoke(null, new object[] { window });
                if (root == null) return null;
                VerifiedComposer found = null;
                foreach (var role in new[] { "Edit", "Document" })
                foreach (var element in Elements(root, elementType, role))
                {
                    var result = FromElement(window, pid, app, recipient, browser, element);
                    if (result == null) continue;
                    if (found != null) return null;
                    found = result;
                }
                return found;
            }
            catch (Exception error)
            {
                if (UiUnavailable(error)) return null;
                throw;
            }
        }

        private static VerifiedComposer FromElement(IntPtr window, uint pid, string app, string recipient,
                                                    bool browser, object element)
        {
            var current = FocusedTextTarget.Get(element, "Current");
            if (!(bool)FocusedTextTarget.Get(current, "IsEnabled") || (bool)FocusedTextTarget.Get(current, "IsOffscreen") ||
                (bool)FocusedTextTarget.Get(current, "IsPassword") || (int)FocusedTextTarget.Get(current, "ProcessId") != (int)pid)
                return null;
            var label = ((string)FocusedTextTarget.Get(current, "Name") ?? "").Trim();
            var automationId = (string)FocusedTextTarget.Get(current, "AutomationId") ?? "";
            var named = app == "discord" && DiscordDraftRequest.MatchesComposer(label, recipient);
            if (app == "discord" ? !named : !ComposerSafety.IsClaudeComposer(label, automationId)) return null;
            var route = browser ? DocumentAddress(element) : "";
            if (browser && !ComposerSafety.IsClaudePage(route)) return null;
            var value = FocusedTextTarget.Pattern(element, "ValuePattern");
            if (value == null || (bool)FocusedTextTarget.Get(FocusedTextTarget.Get(value, "Current"), "IsReadOnly")) return null;
            var identity = (int[])element.GetType().GetMethod("GetRuntimeId").Invoke(element, null);
            return identity == null ? null : new VerifiedComposer(window, pid, app, recipient,
                route + "\n" + label + "\n" + automationId, identity, value);
        }

        internal DraftWrite Write(string draft, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            var current = CaptureWindow(window, app, recipient);
            if (current == null || current.window != window || current.process != process || current.context != context ||
                !current.identity.SequenceEqual(identity)) return DraftWrite.ChangedTarget;
            try
            {
                var before = ReadValue(current.valuePattern);
                if (!string.IsNullOrWhiteSpace(before)) return DraftWrite.ExistingDraft;
                if (!ComposerSafety.CanWrite(before, draft)) return DraftWrite.Unverified;
                stopping.ThrowIfCancellationRequested();
                current.valuePattern.GetType().GetMethod("SetValue").Invoke(current.valuePattern, new object[] { draft });
                // Chromium publishes the edited value after the accessibility call has returned.
                var clock = Stopwatch.StartNew();
                do
                {
                    if (ComposerSafety.MatchesDraft(ReadValue(current.valuePattern), draft)) return DraftWrite.Saved;
                    if (stopping.WaitHandle.WaitOne(25)) stopping.ThrowIfCancellationRequested();
                } while (clock.ElapsedMilliseconds < 350);
                return DraftWrite.Unverified;
            }
            catch (Exception error)
            {
                if (UiUnavailable(error)) return DraftWrite.Unverified;
                throw;
            }
        }

        internal static IEnumerable Elements(object root, Type type, string role)
        {
            var key = type.GetField("ControlTypeProperty").GetValue(null);
            var control = FocusedTextTarget.AutomationType("ControlType").GetField(role).GetValue(null);
            var condition = Activator.CreateInstance(FocusedTextTarget.AutomationType("PropertyCondition"), key, control);
            var scope = Enum.Parse(FocusedTextTarget.AutomationType("TreeScope"), "Descendants");
            return (IEnumerable)type.GetMethod("FindAll").Invoke(root, new[] { scope, condition });
        }

        private static string DocumentAddress(object element)
        {
            var type = FocusedTextTarget.AutomationType("AutomationElement");
            var walker = FocusedTextTarget.AutomationType("TreeWalker").GetField("RawViewWalker").GetValue(null);
            var parent = walker.GetType().GetMethod("GetParent", new[] { type });
            var address = FocusedTextTarget.AutomationType("ValuePattern").GetField("ValueProperty").GetValue(null);
            var read = type.GetMethod("GetCurrentPropertyValue", new[] { address.GetType(), typeof(bool) });
            for (var depth = 0; depth < 20 && element != null; depth++)
            {
                var current = FocusedTextTarget.Get(element, "Current");
                var role = (string)FocusedTextTarget.Get(FocusedTextTarget.Get(current, "ControlType"), "ProgrammaticName");
                if (role == "ControlType.Document")
                {
                    var value = read.Invoke(element, new[] { address, true }) as string;
                    Uri document;
                    if (Uri.TryCreate(value, UriKind.Absolute, out document)) return value;
                }
                element = parent.Invoke(walker, new[] { element });
            }
            return null;
        }

        private static string ReadValue(object pattern)
        {
            return (string)FocusedTextTarget.Get(FocusedTextTarget.Get(pattern, "Current"), "Value");
        }

        private static bool IsBrowser(string name)
        {
            return Array.Exists(BrowserProcesses, browser =>
                browser.Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool UiUnavailable(Exception error)
        {
            return error is IOException || error is TargetInvocationException || error is InvalidOperationException ||
                error is ArgumentException || error is COMException;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);
    }
}
