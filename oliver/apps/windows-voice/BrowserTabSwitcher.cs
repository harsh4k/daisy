using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal enum BrowserTabResult
    {
        Selected,
        SelectedBackground,
        NoWindow,
        MultipleWindows,
        Ambiguous,
        Missing,
        Unverified
    }

    internal static partial class BrowserSiteNavigation
    {
        internal sealed class TabEntry
        {
            public IntPtr Window;
            public object Element;
            public int[] RuntimeId;
            public string Title;
            public bool Selected;
        }

        internal static BrowserTabResult SwitchTab(string browser, BrowserTabVoice.Request request,
            CancellationToken stopping, out string observedTitle)
        {
            return SwitchTabsInWindows(DesktopWindows.FindWindows(browser), browser, request, stopping, out observedTitle);
        }

        internal static BrowserTabResult SwitchTabsInWindows(IList<IntPtr> windows, string browser,
            BrowserTabVoice.Request request, CancellationToken stopping, out string observedTitle)
        {
            observedTitle = null;
            stopping.ThrowIfCancellationRequested();
            if (!IsBrowser(browser) || request == null) return BrowserTabResult.Unverified;
            if (windows == null || windows.Count == 0) return BrowserTabResult.NoWindow;
            var foreground = GetForegroundWindow();
            bool browserIsFront = windows.Contains(foreground);

            if (!string.IsNullOrWhiteSpace(request.Title))
                return SwitchNamedTab(windows, foreground, browserIsFront, browser, request.Title, stopping, out observedTitle);

            if (windows.Count > 1 && !browserIsFront)
                return BrowserTabResult.MultipleWindows;

            var targetWindow = browserIsFront ? foreground : windows[0];
            return SwitchPositionTab(targetWindow, browser, request, stopping, out observedTitle);
        }

        internal static BrowserTabResult SwitchTab(IntPtr window, string browser, BrowserTabVoice.Request request,
            CancellationToken stopping)
        {
            string title;
            if (window == IntPtr.Zero) return BrowserTabResult.NoWindow;
            if (!string.IsNullOrWhiteSpace(request.Title))
                return SwitchNamedTab(new List<IntPtr> { window }, window, true, browser, request.Title, stopping, out title);
            return SwitchPositionTab(window, browser, request, stopping, out title);
        }

        private static BrowserTabResult SwitchPositionTab(IntPtr window, string browser, BrowserTabVoice.Request request,
            CancellationToken stopping, out string observedTitle)
        {
            observedTitle = null;
            var tabs = ReadTabs(window, browser);
            if (tabs == null || tabs.Count == 0) return BrowserTabResult.Unverified;

            int index;
            if (request.Number != 0)
            {
                index = request.Number < 0 ? tabs.Count - 1 : request.Number - 1;
                if (index < 0 || index >= tabs.Count) return BrowserTabResult.Missing;
            }
            else
            {
                int current = tabs.FindIndex(t => t.Selected);
                if (current < 0) return BrowserTabResult.Unverified;
                index = (current + request.Relative + tabs.Count) % tabs.Count;
            }

            return ActivateAndVerifyTab(window, browser, tabs[index], stopping, out observedTitle);
        }

        private static BrowserTabResult SwitchNamedTab(IList<IntPtr> windows, IntPtr foreground, bool browserIsFront,
            string browser, string requestedTitle, CancellationToken stopping, out string observedTitle)
        {
            observedTitle = null;
            var matches = new List<TabEntry>();
            foreach (var window in windows)
            {
                var tabs = ReadTabs(window, browser);
                if (tabs == null) continue;
                foreach (var tab in tabs)
                    if (MatchesTabTitle(tab.Title, requestedTitle)) matches.Add(tab);
            }
            if (matches.Count == 0) return BrowserTabResult.Missing;
            if (matches.Count > 1)
            {
                // Even if one window is in front, duplicate matching tab titles are ambiguous.
                return BrowserTabResult.Ambiguous;
            }
            var chosen = matches[0];
            return ActivateAndVerifyTab(chosen.Window, browser, chosen, stopping, out observedTitle);
        }

        private static BrowserTabResult ActivateAndVerifyTab(IntPtr window, string browser, TabEntry target,
            CancellationToken stopping, out string observedTitle)
        {
            observedTitle = null;
            stopping.ThrowIfCancellationRequested();
            bool foregrounded = DesktopWindows.TryActivate(window, stopping);
            if (!target.Selected && !SelectTabElement(target.Element)) return BrowserTabResult.Unverified;

            var clock = Stopwatch.StartNew();
            do
            {
                stopping.ThrowIfCancellationRequested();
                if (StillSelected(window, browser, target.RuntimeId, out observedTitle))
                {
                    if (string.IsNullOrWhiteSpace(observedTitle)) observedTitle = CleanTabLabel(target.Title);
                    if (!foregrounded) foregrounded = DesktopWindows.TryActivate(window, stopping);
                    return GetForegroundWindow() == window ? BrowserTabResult.Selected : BrowserTabResult.SelectedBackground;
                }
                if (stopping.WaitHandle.WaitOne(50)) stopping.ThrowIfCancellationRequested();
            } while (clock.ElapsedMilliseconds < 1200);
            return BrowserTabResult.Unverified;
        }

        private static bool StillSelected(IntPtr window, string browser, int[] runtimeId, out string title)
        {
            string foundTitle = null;
            bool ok = ReadWindow(window, browser, root =>
            {
                var current = SelectedTab(root);
                if (current == null || !current.SequenceEqual(runtimeId)) return false;
                var tabs = ExtractTabs(window, root);
                var selected = tabs.FirstOrDefault(t => t.Selected);
                if (selected != null) foundTitle = CleanTabLabel(selected.Title);
                return true;
            }, false);
            title = foundTitle;
            return ok;
        }

        private static bool SelectTabElement(object element)
        {
            try
            {
                var selection = FocusedTextTarget.Pattern(element, "SelectionItemPattern");
                if (selection != null)
                {
                    selection.GetType().GetMethod("Select").Invoke(selection, null);
                    return true;
                }
                var invoke = FocusedTextTarget.Pattern(element, "InvokePattern");
                if (invoke != null)
                {
                    invoke.GetType().GetMethod("Invoke").Invoke(invoke, null);
                    return true;
                }
                return false;
            }
            catch (Exception) { return false; }
        }

        private static List<TabEntry> ReadTabs(IntPtr window, string browser)
        {
            return ReadWindow(window, browser, root => ExtractTabs(window, root), null);
        }

        private static List<TabEntry> ExtractTabs(IntPtr window, object root)
        {
            var result = new List<TabEntry>();
            foreach (var strip in MediaAccessibility.Nodes(root, "Tab"))
            {
                var type = FocusedTextTarget.Get(FocusedTextTarget.Get(strip, "Current"), "ClassName") as string;
                if (type != "TabStrip" && type != "BrowserRootView" && type != "HorizontalTabStripRegionView" &&
                    type != "BraveTabContainer")
                    continue;
                foreach (var tab in MediaAccessibility.Nodes(strip, "TabItem"))
                {
                    var current = FocusedTextTarget.Get(tab, "Current");
                    var runtimeId = (int[])tab.GetType().GetMethod("GetRuntimeId").Invoke(tab, null);
                    if (runtimeId == null || runtimeId.Length == 0) continue;
                    var selection = FocusedTextTarget.Pattern(tab, "SelectionItemPattern");
                    bool isSelected = selection != null &&
                        (bool)FocusedTextTarget.Get(FocusedTextTarget.Get(selection, "Current"), "IsSelected");
                    var name = FocusedTextTarget.Get(current, "Name") as string ?? "";
                    if (result.Any(existing => existing.RuntimeId.SequenceEqual(runtimeId))) continue;
                    result.Add(new TabEntry
                    {
                        Window = window,
                        Element = tab,
                        RuntimeId = runtimeId,
                        Title = name,
                        Selected = isSelected,
                    });
                }
                if (result.Count > 0) break;
            }
            return result;
        }

        internal static bool MatchesTabTitle(string observedTitle, string query)
        {
            var cleanObserved = NormalizeWords(CleanTabLabel(observedTitle));
            var cleanQuery = NormalizeWords(query);
            return cleanQuery.Length >= 3 && cleanObserved.Contains(cleanQuery);
        }

        internal static string CleanTabLabel(string raw)
        {
            var clean = Regex.Replace(raw ?? "",
                @"\s*(?:-\s*(?:Audio playing|Muted))?\s*(?:-\s*(?:High )?Memory usage\b.*)?\s*(?:-\s*(?:Brave|Google Chrome|Microsoft​? Edge))?\s*\z",
                "", RegexOptions.IgnoreCase).Trim();
            return clean.Length <= 65 ? clean : clean.Substring(0, 64).Trim() + "…";
        }

        private static string NormalizeWords(string text)
        {
            var words = Regex.Replace((text ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
            return words.Length == 0 ? "" : " " + words + " ";
        }
    }
}
