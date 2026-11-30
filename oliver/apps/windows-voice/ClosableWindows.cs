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
        private const uint SystemCommand = 0x0112;
        private static readonly IntPtr CloseWindowCommand = new IntPtr(0xF060);
        private const uint OwnerWindow = 4;
        private const int DwmCloaked = 14;

        internal sealed class WindowToClose
        {
            public readonly IntPtr Handle;
            public readonly uint ProcessId;
            public readonly IntPtr HostedContent;
            public WindowToClose(IntPtr handle, uint processId, IntPtr hostedContent = default(IntPtr))
            {
                Handle = handle;
                ProcessId = processId;
                HostedContent = hostedContent;
            }
        }

        internal enum CloseResult { Closed, Pending, Rejected }

        internal static WindowToClose ActiveWindow()
        {
            return ClosableWindow(GetForegroundWindow(), null);
        }

        internal static List<WindowToClose> WindowsForClose(Func<string, bool> matches)
        {
            var windows = new List<WindowToClose>();
            EnumWindows((handle, ignored) =>
            {
                var candidate = ClosableWindow(handle, matches);
                if (candidate != null) windows.Add(candidate);
                return true;
            }, IntPtr.Zero);
            var hosted = new HashSet<IntPtr>();
            foreach (var candidate in windows)
                if (candidate.HostedContent != IntPtr.Zero) hosted.Add(candidate.HostedContent);
            windows.RemoveAll(candidate => hosted.Contains(candidate.Handle) || !IsSameWindow(candidate) ||
                !IsWindowVisible(candidate.Handle) || IsCloaked(candidate.Handle));
            return windows;
        }

        private static WindowToClose ClosableWindow(IntPtr window, Func<string, bool> matches)
        {
            if (window == IntPtr.Zero || !IsWindowVisible(window) || IsCloaked(window) ||
                GetWindow(window, OwnerWindow) != IntPtr.Zero)
                return null;
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            var process = ProcessName(pid);
            if (IsProtected(process, window)) return null;
            if (matches == null || matches(process)) return new WindowToClose(window, pid);
            if (!process.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return null;
            var hosted = IntPtr.Zero;
            EnumChildWindows(window, (child, ignored) =>
            {
                uint childPid;
                GetWindowThreadProcessId(child, out childPid);
                var name = ProcessName(childPid);
                if (childPid == pid || name == null || !matches(name)) return true;
                hosted = child;
                return false;
            }, IntPtr.Zero);
            return hosted != IntPtr.Zero ? new WindowToClose(window, pid, hosted) : null;
        }

        private static bool IsCloaked(IntPtr window)
        {
            int state;
            return DwmGetWindowAttribute(window, DwmCloaked, out state, sizeof(int)) == 0 && state != 0;
        }

        private static bool IsProtected(string name, IntPtr window)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "": case "daisy": case "oliver": case "shellexperiencehost":
                case "startmenuexperiencehost": case "searchhost": case "lockapp":
                case "textinputhost": case "systemsettingsbroker": case "credentialuibroker":
                case "winlogon": case "taskmgr":
                    return true;
                case "explorer":
                    var className = new StringBuilder(64);
                    GetClassName(window, className, className.Capacity);
                    return className.ToString() != "CabinetWClass" && className.ToString() != "ExploreWClass";
                default:
                    return false;
            }
        }

        private static string ProcessName(uint pid)
        {
            if (pid == 0) return null;
            try { using (var process = Process.GetProcessById((int)pid)) return process.ProcessName; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal static CloseResult RequestClose(WindowToClose target, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            if (!IsSameWindow(target) || !IsWindowVisible(target.Handle) || IsCloaked(target.Handle)) return CloseResult.Closed;
            if (IsProtected(ProcessName(target.ProcessId), target.Handle) ||
                !PostMessage(target.Handle, SystemCommand, CloseWindowCommand, IntPtr.Zero)) return CloseResult.Rejected;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 700)
            {
                if (!IsSameWindow(target) || !IsWindowVisible(target.Handle) || IsCloaked(target.Handle)) return CloseResult.Closed;
                if (stopping.WaitHandle.WaitOne(35)) stopping.ThrowIfCancellationRequested();
            }
            return CloseResult.Pending;
        }

        private static bool IsSameWindow(WindowToClose target)
        {
            uint owner;
            return GetWindowThreadProcessId(target.Handle, out owner) != 0 && owner == target.ProcessId;
        }

        private delegate bool EnumWindow(IntPtr window, IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindow callback, IntPtr state);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint relation);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int capacity);
        [DllImport("user32.dll", SetLastError = true, EntryPoint = "PostMessageW")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    }
}

