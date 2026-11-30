using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Oliver.Voice
{
    internal static partial class DesktopWindows
    {
        internal sealed class AppWindow
        {
            public readonly IntPtr Handle;
            public readonly string ProcessName;
            public readonly string DisplayName;
            public readonly string Title;

            public AppWindow(IntPtr handle, string processName, string displayName, string title)
            {
                Handle = handle;
                ProcessName = processName ?? "";
                DisplayName = displayName ?? "";
                Title = title ?? "";
            }
        }
        public static bool TryReuse(string processName)
        {
            if (string.Equals(ForegroundProcess(), processName, StringComparison.OrdinalIgnoreCase)) return true;
            return TryActivate(FindWindow(processName), CancellationToken.None);
        }

        internal static IntPtr FindWindow(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return IntPtr.Zero;
            var windows = FindMatchingWindows(name => string.Equals(name, processName, StringComparison.OrdinalIgnoreCase));
            return windows.Count == 0 ? IntPtr.Zero : windows[0];
        }

        internal static List<IntPtr> FindWindows(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return new List<IntPtr>();
            return FindMatchingWindows(name => string.Equals(name, processName, StringComparison.OrdinalIgnoreCase));
        }

        internal static List<IntPtr> FindMatchingWindows(Func<string, bool> matches)
        {
            var list = new List<IntPtr>();
            if (matches == null) return list;
            foreach (var candidate in WindowsForClose(matches))
            {
                if (GetWindowTextLength(candidate.Handle) > 0 && !list.Contains(candidate.Handle))
                    list.Add(candidate.Handle);
            }
            return list;
        }

        internal static bool TryActivate(IntPtr window, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            if (window == IntPtr.Zero || !IsWindowVisible(window) || IsCloaked(window)) return false;
            var previous = GetForegroundWindow();
            if (previous == window)
            {
                VoiceTelemetry.Mark("foreground", "already_active");
                return true;
            }
            if (IsIconic(window))
            {
                ShowWindowAsync(window, 9);
                var restoreWait = Stopwatch.StartNew();
                while (IsIconic(window) && restoreWait.ElapsedMilliseconds < 180)
                {
                    if (stopping.WaitHandle.WaitOne(20)) stopping.ThrowIfCancellationRequested();
                }
            }
            if (SetForegroundWindow(window) && IsForegroundSoon(window, stopping))
            {
                VoiceTelemetry.Mark("foreground", "verified");
                return true;
            }
            if (GetForegroundWindow() == window)
            {
                VoiceTelemetry.Mark("foreground", "verified");
                return true;
            }
            if (previous != IntPtr.Zero)
            {
                uint prevPid, targetPid;
                uint prevThread = GetWindowThreadProcessId(previous, out prevPid);
                uint curThread = GetCurrentThreadId();
                uint targetThread = GetWindowThreadProcessId(window, out targetPid);
                bool attachedPrev = prevThread != 0 && prevThread != curThread && AttachThreadInput(curThread, prevThread, true);
                bool attachedTarget = targetThread != 0 && targetThread != curThread && AttachThreadInput(curThread, targetThread, true);
                try
                {
                    BringWindowToTop(window);
                    SetForegroundWindow(window);
                }
                finally
                {
                    if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
                    if (attachedPrev) AttachThreadInput(curThread, prevThread, false);
                }
                if (IsForegroundSoon(window, stopping))
                {
                    VoiceTelemetry.Mark("foreground", "verified");
                    return true;
                }
            }
            if (GetForegroundWindow() == previous)
                FocusedTextTarget.WithForegroundActivationKey(previous, () => SetForegroundWindow(window));
            bool verified = IsForegroundSoon(window, stopping);
            VoiceTelemetry.Mark("foreground", verified ? "verified" : "denied");
            return verified;
        }

        internal static bool WaitForActivation(string processName, CancellationToken stopping)
        {
            bool windowFound;
            return WaitForAppActivation(name => string.Equals(name, processName, StringComparison.OrdinalIgnoreCase),
                stopping, out windowFound);
        }

        internal static bool WaitForAppActivation(Func<string, bool> matches, CancellationToken stopping, out bool windowFound)
        {
            windowFound = false;
            var deadline = Stopwatch.StartNew();
            do
            {
                stopping.ThrowIfCancellationRequested();
                var windows = FindMatchingWindows(matches);
                if (windows.Count > 0)
                {
                    windowFound = true;
                    return TryActivate(windows[0], stopping);
                }
                if (stopping.WaitHandle.WaitOne(60)) stopping.ThrowIfCancellationRequested();
            } while (deadline.ElapsedMilliseconds < 5000);
            return false;
        }

        private static bool IsForegroundSoon(IntPtr window, CancellationToken stopping)
        {
            var deadline = Stopwatch.StartNew();
            do
            {
                if (GetForegroundWindow() == window) return true;
                if (stopping.WaitHandle.WaitOne(20)) stopping.ThrowIfCancellationRequested();
            } while (deadline.ElapsedMilliseconds < 240);
            return false;
        }

        internal static List<AppWindow> SwitchableWindows()
        {
            var list = new List<AppWindow>();
            var seen = new HashSet<IntPtr>();
            foreach (var candidate in WindowsForClose(null))
            {
                if (!seen.Add(candidate.Handle)) continue;
                int length = GetWindowTextLength(candidate.Handle);
                if (length <= 0) continue;
                var buffer = new StringBuilder(Math.Min(length, 256) + 1);
                GetWindowText(candidate.Handle, buffer, buffer.Capacity);
                var title = buffer.ToString().Trim();
                if (title.Length == 0) continue;
                var process = ResolveWindowProcess(candidate);
                if (string.IsNullOrWhiteSpace(process)) continue;
                list.Add(new AppWindow(candidate.Handle, process, FriendlyAppName(process, title), title));
            }
            return list;
        }

        private static string ResolveWindowProcess(WindowToClose candidate)
        {
            if (candidate.HostedContent != IntPtr.Zero)
            {
                uint hostedPid;
                if (GetWindowThreadProcessId(candidate.HostedContent, out hostedPid) != 0)
                {
                    var hosted = ProcessName(hostedPid);
                    if (!string.IsNullOrWhiteSpace(hosted)) return hosted;
                }
            }
            var process = ProcessName(candidate.ProcessId);
            if (!string.Equals(process, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                return process;
            string found = null;
            EnumChildWindows(candidate.Handle, (child, ignored) =>
            {
                uint childPid;
                GetWindowThreadProcessId(child, out childPid);
                if (childPid == 0 || childPid == candidate.ProcessId) return true;
                var name = ProcessName(childPid);
                if (string.IsNullOrWhiteSpace(name)) return true;
                found = name;
                return false;
            }, IntPtr.Zero);
            return found ?? process;
        }

        internal static string FriendlyAppName(string process, string title = null)
        {
            if (string.IsNullOrWhiteSpace(process)) return null;
            switch (process.ToLowerInvariant())
            {
                case "brave": return "Brave";
                case "chrome": return "Google Chrome";
                case "code": return "Visual Studio Code";
                case "discord": return "Discord";
                case "steam": case "steamwebhelper": return "Steam";
                case "spotify": return "Spotify";
                case "notion": return "Notion";
                case "figma": return "Figma";
                case "claude": return "Claude";
                case "whatsapp": case "whatsapp.root": return "WhatsApp";
                case "msedge": return "Microsoft Edge";
                case "explorer": return "File Explorer";
                case "notepad": return "Notepad";
                case "calculatorapp": case "calculator": case "win32calc": return "Calculator";
                case "windowsterminal": return "Windows Terminal";
                case "systemsettings": return "Settings";
                case "obsidian": return "Obsidian";
                case "slack": return "Slack";
                case "zoom": return "Zoom";
                case "ms-teams": case "teams": return "Microsoft Teams";
                case "applicationframehost": return string.IsNullOrWhiteSpace(title) ? "App" : title;
                default:
                    return process.Length > 0 && char.IsLower(process[0])
                        ? char.ToUpperInvariant(process[0]) + process.Substring(1) : process;
            }
        }

        public static string ForegroundApp()
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return null;
            var active = ActiveWindow();
            string process = active != null ? ResolveWindowProcess(active) : ForegroundProcess();
            return FriendlyAppName(process);
        }

        internal static IntPtr ForegroundHandle() { return GetForegroundWindow(); }

        internal static string ForegroundProcess()
        {
            uint pid;
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            return ProcessName(pid);
        }

        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool enable);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr handle, int command);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr handle);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int capacity);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    }
}
