using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal sealed class FocusedTextTarget
    {
        private const string Namespace = "System.Windows.Automation.";
        private static readonly Regex ExcludedProcess = new Regex(
            @"\A(?:cmd|powershell|pwsh|windowsterminal|conhost|wezterm|alacritty|mintty|credentialuibroker|keepass.*|bitwarden|1password)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ExcludedField = new Regex(
            @"address|search|password|passcode|security code|terminal|command line",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static Assembly automation;
        private readonly IntPtr window;
        private readonly int[] focus;
        private readonly string chatApp;
        private readonly IntPtr nativeEdit;

        private FocusedTextTarget(IntPtr window, int[] focus, string chatApp, IntPtr nativeEdit)
        {
            this.window = window;
            this.focus = focus;
            this.chatApp = chatApp;
            this.nativeEdit = nativeEdit;
        }

        public static FocusedTextTarget Capture(string chatApp, bool focusComposer = false)
        {
            try
            {
                var window = GetForegroundWindow();
                if (window == IntPtr.Zero) return null;
                uint pid;
                GetWindowThreadProcessId(window, out pid);
                using (var process = Process.GetProcessById((int)pid))
                {
                    if (ExcludedProcess.IsMatch(process.ProcessName)) return null;
                    if (chatApp != null && !string.Equals(process.ProcessName, chatApp, StringComparison.OrdinalIgnoreCase))
                        return null;
                }
                var elementType = AutomationType("AutomationElement");
                var element = elementType.GetProperty("FocusedElement").GetValue(null, null);
                if (chatApp != null && focusComposer && !IsComposer(element, chatApp))
                {
                    var composer = FindComposer(elementType, window, chatApp);
                    if (composer != null)
                    {
                        composer.GetType().GetMethod("SetFocus").Invoke(composer, null);
                        element = elementType.GetProperty("FocusedElement").GetValue(null, null);
                    }
                }
                if (element == null) return null;
                var current = Get(element, "Current");
                if (!(bool)Get(current, "IsEnabled") || !(bool)Get(current, "HasKeyboardFocus")
                    || (bool)Get(current, "IsPassword") || (int)Get(current, "ProcessId") != (int)pid)
                    return null;
                var name = (string)Get(current, "Name") ?? "";
                var id = (string)Get(current, "AutomationId") ?? "";
                if (ExcludedField.IsMatch(name) || ExcludedField.IsMatch(id)) return null;
                var role = (string)Get(Get(current, "ControlType"), "ProgrammaticName");
                if (role != "ControlType.Edit" && role != "ControlType.Document") return null;
                var value = Pattern(element, "ValuePattern");
                if (value != null && (bool)Get(Get(value, "Current"), "IsReadOnly")) return null;
                if (value == null)
                {
                    var text = Pattern(element, "TextPattern");
                    if (text == null) return null;
                    var attribute = AutomationType("TextPattern").GetField("IsReadOnlyAttribute").GetValue(null);
                    var range = Get(text, "DocumentRange");
                    var readOnly = range.GetType().GetMethod("GetAttributeValue").Invoke(range, new[] { attribute });
                    if (!Equals(readOnly, false)) return null;
                }
                if (chatApp != null && !IsComposer(element, chatApp)) return null;
                var runtimeId = (int[])element.GetType().GetMethod("GetRuntimeId").Invoke(element, null);
                var className = (string)Get(current, "ClassName") ?? "";
                var nativeEdit = Regex.IsMatch(className, @"\A(?:edit|richedit\w*|windowsforms\d+\.edit\..*)\z",
                    RegexOptions.IgnoreCase) ? new IntPtr((int)Get(current, "NativeWindowHandle")) : IntPtr.Zero;
                return runtimeId == null ? null : new FocusedTextTarget(window, runtimeId, chatApp, nativeEdit);
            }
            catch (IOException) { return null; }
            catch (TargetInvocationException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private static bool IsComposer(object element, string app)
        {
            if (element == null) return false;
            var current = Get(element, "Current");
            var label = ((string)Get(current, "Name") ?? "").Trim();
            var id = ((string)Get(current, "AutomationId") ?? "").Trim();
            if (app.Equals("discord", StringComparison.OrdinalIgnoreCase))
                return Regex.IsMatch(label, @"\A(?:message [#@].+|message|send a message)\z", RegexOptions.IgnoreCase)
                    || string.Equals(id, "channel-text-area", StringComparison.OrdinalIgnoreCase);
            return Regex.IsMatch(label, @"\A(?:type a message|write a message|message|compose message)\z",
                RegexOptions.IgnoreCase) || Regex.IsMatch(id, @"messageinput|composebox|messagecomposer",
                RegexOptions.IgnoreCase);
        }

        private static object FindComposer(Type elementType, IntPtr hwnd, string app)
        {
            var root = elementType.GetMethod("FromHandle").Invoke(null, new object[] { hwnd });
            if (root == null) return null;
            var controlType = elementType.GetField("ControlTypeProperty").GetValue(null);
            var scope = Enum.Parse(AutomationType("TreeScope"), "Descendants");
            object found = null;
            foreach (var role in new[] { "Edit", "Document" })
            {
                var type = AutomationType("ControlType").GetField(role).GetValue(null);
                var condition = Activator.CreateInstance(AutomationType("PropertyCondition"), controlType, type);
                var matches = (System.Collections.IEnumerable)root.GetType().GetMethod("FindAll")
                    .Invoke(root, new[] { scope, condition });
                foreach (var candidate in matches)
                {
                    if (!IsComposer(candidate, app)) continue;
                    if (found != null) return null;
                    found = candidate;
                }
            }
            return found;
        }

        public bool Insert(string text)
        {
            var current = Capture(chatApp);
            if (current == null || current.window != window || !current.focus.SequenceEqual(focus)) return false;
            if (nativeEdit != IntPtr.Zero && nativeEdit == current.nativeEdit)
                return TryReplaceSelection(nativeEdit, text);
            var keys = new Input[text.Length * 2];
            for (int i = 0; i < text.Length; i++)
            {
                keys[2 * i] = Keystroke(text[i], 4);
                keys[2 * i + 1] = Keystroke(text[i], 6);
            }
            return GetForegroundWindow() == window && SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) == keys.Length;
        }

        internal static bool TryReplaceSelection(IntPtr edit, string text)
        {
            UIntPtr result;
            return SendMessageTimeout(edit, 0x00C2, new IntPtr(1), text, 2, 800, out result) != IntPtr.Zero;
        }

        internal static Type AutomationType(string name)
        {
            if (automation == null)
                automation = Assembly.LoadFrom(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "WPF", "UIAutomationClient.dll"));
            return automation.GetType(Namespace + name) ??
                Type.GetType(Namespace + name + ", UIAutomationTypes, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35", true);
        }

        internal static object Pattern(object element, string name)
        {
            var id = AutomationType(name).GetField("Pattern").GetValue(null);
            var parameters = new[] { id, null };
            return (bool)element.GetType().GetMethod("TryGetCurrentPattern").Invoke(element, parameters)
                ? parameters[1] : null;
        }

        internal static object Get(object value, string property)
        {
            return value.GetType().GetProperty(property).GetValue(value, null);
        }

        private static Input Keystroke(char value, uint flags)
        {
            return new Input { type = 1, data = new InputData { key = new Key { scan = value, flags = flags } } };
        }

        internal static bool OpenBraveDownloads()
        {
            return OpenShortcut("brave", 0x4A);
        }

        internal static bool OpenDiscordQuickSwitcher()
        {
            return OpenShortcut("discord", 0x4B);
        }

        internal static void WithForegroundActivationKey(IntPtr previous, Action activate)
        {
            const ushort Alt = 0x12;
            if (GetForegroundWindow() != previous ||
                GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(Alt) < 0 ||
                GetAsyncKeyState(0x5b) < 0 || GetAsyncKeyState(0x5c) < 0) return;
            var size = Marshal.SizeOf(typeof(Input));
            if (SendInput(1, new[] { VirtualKey(Alt, 0) }, size) == 0) return;
            try { if (GetForegroundWindow() == previous) activate(); }
            finally { SendInput(1, new[] { VirtualKey(Alt, 2) }, size); }
        }

        private static bool OpenShortcut(string app, ushort shortcut)
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero || !string.Equals(DesktopWindows.ForegroundProcess(), app,
                StringComparison.OrdinalIgnoreCase) || (GetAsyncKeyState(0x10) & 0x8000) != 0 ||
                (GetAsyncKeyState(0x11) & 0x8000) != 0 || (GetAsyncKeyState(0x12) & 0x8000) != 0)
                return false;
            var controlDown = VirtualKey(0x11, 0);
            var controlUp = VirtualKey(0x11, 2);
            var releaseKey = VirtualKey(shortcut, 2);
            if (GetForegroundWindow() != window) return false;
            var inputs = new[] { controlDown, VirtualKey(shortcut, 0), releaseKey, controlUp };
            int size = Marshal.SizeOf(typeof(Input));
            var sent = SendInput((uint)inputs.Length, inputs, size);
            if (sent > 0 && sent < inputs.Length) SendInput(2, new[] { releaseKey, controlUp }, size);
            return sent == inputs.Length;
        }

        private static Input VirtualKey(ushort key, uint flags)
        {
            return new Input { type = 1, data = new InputData { key = new Key { virtualKey = key, flags = flags } } };
        }

        internal static bool SendMediaKey(MediaOperation operation)
        {
            ushort key;
            switch (operation)
            {
                case MediaOperation.Next: key = 0xB0; break;
                case MediaOperation.Previous: key = 0xB1; break;
                case MediaOperation.Toggle: key = 0xB3; break;
                default: return false;
            }
            var down = new Input { type = 1, data = new InputData { key = new Key { virtualKey = key, flags = 1 } } };
            var up = down;
            up.data.key.flags = 3;
            var size = Marshal.SizeOf(typeof(Input));
            var accepted = SendInput(2, new[] { down, up }, size);
            if (accepted == 1) SendInput(1, new[] { up }, size);
            return accepted == 2;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr handle, uint message, IntPtr canUndo, string text,
            uint flags, uint timeout, out UIntPtr result);

        [StructLayout(LayoutKind.Sequential)] private struct Input { public uint type; public InputData data; }
        [StructLayout(LayoutKind.Explicit)] private struct InputData
        {
            [FieldOffset(0)] public Key key;
            [FieldOffset(0)] public Mouse mouse;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Key
        {
            public ushort virtualKey, scan;
            public uint flags, time;
            public UIntPtr extra;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Mouse
        {
            public int x, y;
            public uint data, flags, time;
            public UIntPtr extra;
        }
    }
}
