using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Oliver.Voice
{
    internal enum BrowserNavigationResult { Verified, Unavailable, Unverified }

    internal static partial class BrowserSiteNavigation
    {
        public static BrowserNavigationResult Open(Uri target, string browser, Func<bool> openNewTab, CancellationToken stopping)
        {
            if (!WebsiteNavigation.IsTrustedStart(target) || !IsBrowser(browser))
                return BrowserNavigationResult.Unavailable;
            stopping.ThrowIfCancellationRequested();
            bool ambiguous;
            var window = FindSiteWindow(target, browser, out ambiguous);
            if (ambiguous) return BrowserNavigationResult.Unverified;
            if (window != IntPtr.Zero)
                return NavigateInWindow(window, target, browser, stopping)
                    ? BrowserNavigationResult.Verified : BrowserNavigationResult.Unverified;
            if (!openNewTab()) return BrowserNavigationResult.Unavailable;
            return MediaAccessibility.BrowserShowsWebsite(target, browser, stopping)
                ? BrowserNavigationResult.Verified : BrowserNavigationResult.Unverified;
        }

        private static IntPtr FindSiteWindow(Uri target, string browser, out bool ambiguous)
        {
            ambiguous = false;
            var foreground = GetForegroundWindow();
            if (MatchesWindowSite(foreground, target, browser)) return foreground;
            var match = IntPtr.Zero;
            foreach (var candidate in DesktopWindows.FindWindows(browser))
            {
                if (candidate == IntPtr.Zero || candidate == foreground || !MatchesWindowSite(candidate, target, browser))
                    continue;
                if (match != IntPtr.Zero) { ambiguous = true; return IntPtr.Zero; }
                match = candidate;
            }
            return match;
        }

        private static bool MatchesWindowSite(IntPtr window, Uri target, string browser)
        {
            return ReadWindow(window, browser, root => WebsiteNavigation.SharesSite(target, ActiveAddress(root)), false);
        }

        internal static bool NavigateInWindow(IntPtr window, Uri target, string browser, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            if (!WebsiteNavigation.IsTrustedStart(target)) return false;
            var tab = ReadWindow(window, browser, root =>
            {
                var observed = ActiveAddress(root);
                if (!WebsiteNavigation.SharesSite(target, observed)) return null;
                if (WebsiteNavigation.MatchesObservedPage(target, observed))
                {
                    if (GetForegroundWindow() != window) SetForegroundWindow(window);
                    return Array.Empty<int>();
                }
                var selected = SelectedTab(root);
                if (selected == null || !FillAddressBar(root, selected, target, window, stopping))
                    return null;
                return selected;
            }, null);
            if (tab == null) return false;
            if (tab.Length == 0) return true;

            var clock = Stopwatch.StartNew();
            do
            {
                stopping.ThrowIfCancellationRequested();
                if (ReadWindow(window, browser, root => StillSelected(root, tab) &&
                    WebsiteNavigation.MatchesObservedPage(target, ActiveAddress(root)), false))
                    return true;
                if (stopping.WaitHandle.WaitOne(150)) stopping.ThrowIfCancellationRequested();
            } while (clock.ElapsedMilliseconds < 3500);
            return false;
        }

        private static bool FillAddressBar(object root, int[] selected, Uri target, IntPtr window,
                                           CancellationToken stopping)
        {
            if (GetForegroundWindow() != window) SetForegroundWindow(window);
            if (Modified()) return false;
            var edit = MediaAccessibility.Nodes(root, "Edit").Cast<object>().FirstOrDefault(IsAddressBar);
            if (edit == null) return false;
            var pattern = FocusedTextTarget.Pattern(edit, "ValuePattern");
            if (pattern == null || (bool)FocusedTextTarget.Get(FocusedTextTarget.Get(pattern, "Current"), "IsReadOnly"))
                return false;
            stopping.ThrowIfCancellationRequested();
            edit.GetType().GetMethod("SetFocus").Invoke(edit, null);
            if (!CanSubmit(root, edit, selected)) return false;
            pattern.GetType().GetMethod("SetValue").Invoke(pattern, new object[] { target.AbsoluteUri });
            stopping.ThrowIfCancellationRequested();
            if (!CanSubmit(root, edit, selected) ||
                !string.Equals(FocusedTextTarget.Get(FocusedTextTarget.Get(pattern, "Current"), "Value") as string,
                    target.AbsoluteUri, StringComparison.Ordinal))
                return false;
            // Target the verified browser window, even if Windows keeps another app in front.
            const uint KeyDown = 0x0100, KeyUp = 0x0101;
            var enter = new IntPtr(0x0d);
            var press = PostMessage(window, KeyDown, enter, new IntPtr(0x001c0001));
            var release = PostMessage(window, KeyUp, enter, new IntPtr(unchecked((int)0xc01c0001)));
            return press && release;
        }

        private static bool CanSubmit(object root, object edit, int[] selected)
        {
            return !Modified() && (bool)FocusedTextTarget.Get(FocusedTextTarget.Get(edit, "Current"), "HasKeyboardFocus") &&
                StillSelected(root, selected);
        }

        private static bool IsAddressBar(object edit)
        {
            var current = FocusedTextTarget.Get(edit, "Current");
            var name = FocusedTextTarget.Get(current, "Name") as string;
            var type = FocusedTextTarget.Get(current, "ClassName") as string;
            return (type == "OmniboxViewViews" || type == "BraveOmniboxViewViews" ||
                type == "Textfield" && name == "Address and search bar") &&
                (bool)FocusedTextTarget.Get(current, "IsEnabled");
        }

        private static Uri ActiveAddress(object root)
        {
            foreach (var document in MediaAccessibility.Nodes(root, "Document"))
            {
                var current = FocusedTextTarget.Get(document, "Current");
                if (!(bool)FocusedTextTarget.Get(current, "IsOffscreen"))
                    return MediaAccessibility.PageAddress(document);
            }
            return null;
        }

        private static int[] SelectedTab(object root)
        {
            foreach (var strip in MediaAccessibility.Nodes(root, "Tab"))
            {
                var type = FocusedTextTarget.Get(FocusedTextTarget.Get(strip, "Current"), "ClassName") as string;
                if (type != "TabStrip" && type != "BrowserRootView" && type != "HorizontalTabStripRegionView" &&
                    type != "BraveTabContainer")
                    continue;
                foreach (var tab in MediaAccessibility.Nodes(strip, "TabItem"))
                {
                    var selection = FocusedTextTarget.Pattern(tab, "SelectionItemPattern");
                    if (selection != null && (bool)FocusedTextTarget.Get(FocusedTextTarget.Get(selection, "Current"), "IsSelected"))
                        return (int[])tab.GetType().GetMethod("GetRuntimeId").Invoke(tab, null);
                }
            }
            return null;
        }

        private static bool StillSelected(object root, int[] tab)
        {
            var selected = SelectedTab(root);
            return selected != null && selected.SequenceEqual(tab);
        }

        private static T ReadWindow<T>(IntPtr window, string browser, Func<object, T> inspect, T unavailable)
        {
            if (window == IntPtr.Zero || !IsBrowser(browser) || !IsWindowVisible(window)) return unavailable;
            try
            {
                uint pid;
                if (GetWindowThreadProcessId(window, out pid) == 0) return unavailable;
                var kind = new StringBuilder(40);
                if (GetClassName(window, kind, kind.Capacity) == 0 || kind.ToString() != "Chrome_WidgetWin_1")
                    return unavailable;
                using (var owner = Process.GetProcessById((int)pid))
                    if (!string.Equals(owner.ProcessName, browser, StringComparison.OrdinalIgnoreCase)) return unavailable;
                var element = FocusedTextTarget.AutomationType("AutomationElement");
                var root = element.GetMethod("FromHandle").Invoke(null, new object[] { window });
                return root == null ? unavailable : inspect(root);
            }
            catch (TargetInvocationException) { return unavailable; }
            catch (ArgumentException) { return unavailable; }
            catch (InvalidOperationException) { return unavailable; }
            catch (COMException) { return unavailable; }
            catch (TypeLoadException) { return unavailable; }
            catch (IOException) { return unavailable; }
        }

        private static bool IsBrowser(string process) { return process == "brave" || process == "chrome" || process == "msedge"; }
        private static bool Modified()
        {
            return GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0 ||
                   GetAsyncKeyState(0x5b) < 0 || GetAsyncKeyState(0x5c) < 0;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int capacity);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr key, IntPtr data);
    }
}
