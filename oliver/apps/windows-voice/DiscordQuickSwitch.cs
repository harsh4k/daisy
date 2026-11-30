using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class DiscordQuickSwitch
    {
        private readonly IntPtr window;
        private readonly uint pid;
        private readonly object scope;
        private readonly int[] scopeId;
        private readonly object value;

        private DiscordQuickSwitch(IntPtr window, uint pid, object scope, int[] scopeId, object value)
        { this.window = window; this.pid = pid; this.scope = scope; this.scopeId = scopeId; this.value = value; }

        internal static bool TryOpen(string recipient, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            try
            {
                var picker = Capture();
                if (picker == null)
                {
                    if (!FocusedTextTarget.OpenDiscordQuickSwitcher()) return false;
                    picker = BoundDesktopDrafts.Wait(Capture, 1200, stopping);
                }
                if (picker == null) return false;
                var current = picker.ReadQuery();
                var query = "@" + recipient;
                if (current == null || (current != "" && current != "@" && current != query)) return false;
                stopping.ThrowIfCancellationRequested();
                if (current != query)
                    picker.value.GetType().GetMethod("SetValue").Invoke(picker.value, new object[] { query });
                var choice = BoundDesktopDrafts.Wait(() => picker.FindResult(recipient, query), 1600, stopping);
                if (choice == null || !picker.SameScope(query)) return false;
                stopping.ThrowIfCancellationRequested();
                choice.GetType().GetMethod("Invoke").Invoke(choice, null);
                return true;
            }
            catch (Exception error)
            {
                if (VerifiedComposer.UiUnavailable(error)) return false;
                throw;
            }
        }

        private static DiscordQuickSwitch Capture()
        {
            var window = GetForegroundWindow();
            uint pid;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0 ||
                !string.Equals(DesktopWindows.ForegroundProcess(), "discord", StringComparison.OrdinalIgnoreCase)) return null;
            var type = FocusedTextTarget.AutomationType("AutomationElement");
            var input = type.GetProperty("FocusedElement").GetValue(null, null);
            if (input == null) return null;
            var current = FocusedTextTarget.Get(input, "Current");
            if ((int)FocusedTextTarget.Get(current, "ProcessId") != (int)pid ||
                !(bool)FocusedTextTarget.Get(current, "HasKeyboardFocus") || (bool)FocusedTextTarget.Get(current, "IsPassword") ||
                Role(current) != "ControlType.Edit" || !PickerLabel(Text(current, "Name"))) return null;
            var value = FocusedTextTarget.Pattern(input, "ValuePattern");
            if (value == null || (bool)FocusedTextTarget.Get(FocusedTextTarget.Get(value, "Current"), "IsReadOnly")) return null;
            var walker = FocusedTextTarget.AutomationType("TreeWalker").GetField("RawViewWalker").GetValue(null);
            var parent = walker.GetType().GetMethod("GetParent", new[] { type });
            var scope = parent.Invoke(walker, new[] { input });
            for (var depth = 0; depth < 10 && scope != null; depth++)
            {
                var node = FocusedTextTarget.Get(scope, "Current");
                if ((int)FocusedTextTarget.Get(node, "ProcessId") != (int)pid) return null;
                if (PickerLabel(Text(node, "Name")) && Role(node) != "ControlType.Edit")
                {
                    var scopeId = (int[])type.GetMethod("GetRuntimeId").Invoke(scope, null);
                    return scopeId == null ? null : new DiscordQuickSwitch(window, pid, scope, scopeId, value);
                }
                scope = parent.Invoke(walker, new[] { scope });
            }
            return null;
        }

        private bool SameScope(string query)
        {
            var current = Capture();
            return current != null && current.window == window && current.pid == pid &&
                current.scopeId.SequenceEqual(scopeId) && current.ReadQuery() == query;
        }

        private object FindResult(string recipient, string query)
        {
            if (!SameScope(query)) return null;
            object found = null;
            var type = FocusedTextTarget.AutomationType("AutomationElement");
            foreach (var role in new[] { "ListItem", "Button", "Hyperlink" })
            foreach (var node in VerifiedComposer.Elements(scope, type, role))
            {
                var current = FocusedTextTarget.Get(node, "Current");
                if ((int)FocusedTextTarget.Get(current, "ProcessId") != (int)pid ||
                    (bool)FocusedTextTarget.Get(current, "IsOffscreen") || !(bool)FocusedTextTarget.Get(current, "IsEnabled") ||
                    !DiscordDraftRequest.MatchesSuggestion(Text(current, "Name"), recipient)) continue;
                var invoke = FocusedTextTarget.Pattern(node, "InvokePattern");
                if (invoke == null) continue;
                if (found != null) return null;
                found = invoke;
            }
            return found;
        }

        private string ReadQuery() { return Text(FocusedTextTarget.Get(value, "Current"), "Value"); }

        private static bool PickerLabel(string name)
        {
            return string.Equals(name, "Quick Switcher", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Where would you like to go?", StringComparison.OrdinalIgnoreCase);
        }

        private static string Role(object current)
        {
            return Text(FocusedTextTarget.Get(current, "ControlType"), "ProgrammaticName");
        }

        private static string Text(object value, string property) { return FocusedTextTarget.Get(value, property) as string; }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);
    }
}
