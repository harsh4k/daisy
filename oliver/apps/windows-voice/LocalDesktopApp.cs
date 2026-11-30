using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace Oliver.Voice
{
    internal enum AppLaunchResult
    {
        Foregrounded,
        OpenedInBackground,
        Failed
    }

    internal sealed class LocalDesktopApp
    {
        private const string AppsFolder = "shell:AppsFolder";
        private readonly string id;
        public readonly string Name;

        internal LocalDesktopApp(string name, string id)
        {
            Name = name;
            this.id = id;
        }

        public static LocalDesktopApp Find(string name)
        {
            var requested = AppSwitchVoice.CanonicalAlias(name);
            if (requested.Length == 0) return null;
            var requestedKey = NormalizeKey(requested);
            return InAppsFolder(folder =>
            {
                var items = Invoke(folder, "Items", BindingFlags.InvokeMethod);
                try
                {
                    var count = (int)Invoke(items, "Count", BindingFlags.GetProperty);
                    LocalDesktopApp exact = null, normalized = null;
                    bool ambiguousExact = false, ambiguousNormalized = false;
                    for (var index = 0; index < count; index++)
                    {
                        var item = Invoke(items, "Item", BindingFlags.InvokeMethod, index);
                        try
                        {
                            var label = Invoke(item, "Name", BindingFlags.GetProperty) as string;
                            if (string.IsNullOrWhiteSpace(label)) continue;
                            var appId = Invoke(item, "Path", BindingFlags.GetProperty) as string;
                            if (string.IsNullOrWhiteSpace(appId)) continue;
                            if (string.Equals(label, requested, StringComparison.OrdinalIgnoreCase))
                            {
                                if (exact != null && exact.id != appId) ambiguousExact = true;
                                else exact = new LocalDesktopApp(label, appId);
                                continue;
                            }
                            if (requestedKey.Length > 0 && NormalizeKey(label) == requestedKey)
                            {
                                if (normalized != null && normalized.id != appId) ambiguousNormalized = true;
                                else normalized = new LocalDesktopApp(label, appId);
                            }
                        }
                        finally { Release(item); }
                    }
                    if (exact != null) return ambiguousExact ? null : exact;
                    return ambiguousNormalized ? null : normalized;
                }
                finally { Release(items); }
            });
        }

        private static string NormalizeKey(string text)
        {
            return System.Text.RegularExpressions.Regex.Replace((text ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
        }

        public bool Launch(CancellationToken stopping = default(CancellationToken))
        {
            return LaunchDetailed(stopping) == AppLaunchResult.Foregrounded;
        }

        internal AppLaunchResult LaunchDetailed(CancellationToken stopping = default(CancellationToken))
        {
            stopping.ThrowIfCancellationRequested();
            var matcher = ProcessMatcher(Name);
            if (matcher != null)
            {
                var existing = DesktopWindows.FindMatchingWindows(matcher);
                if (existing.Count > 0)
                {
                    var front = DesktopWindows.ActiveWindow();
                    var preferred = front != null && existing.Contains(front.Handle) ? front.Handle : existing[0];
                    return DesktopWindows.TryActivate(preferred, stopping)
                        ? AppLaunchResult.Foregrounded : AppLaunchResult.OpenedInBackground;
                }
            }

            var opened = InAppsFolder(folder =>
            {
                var item = Invoke(folder, "ParseName", BindingFlags.InvokeMethod, id);
                if (item == null) return false;
                try
                {
                    if (!string.Equals(Invoke(item, "Name", BindingFlags.GetProperty) as string,
                        Name, StringComparison.OrdinalIgnoreCase)) return false;
                    Invoke(item, "InvokeVerb", BindingFlags.InvokeMethod, "open");
                    return true;
                }
                finally { Release(item); }
            });
            if (!opened) return AppLaunchResult.Failed;
            if (matcher == null) return AppLaunchResult.OpenedInBackground;

            bool windowFound;
            if (DesktopWindows.WaitForAppActivation(matcher, stopping, out windowFound))
                return AppLaunchResult.Foregrounded;
            return windowFound ? AppLaunchResult.OpenedInBackground : AppLaunchResult.Failed;
        }

        internal static Func<string, bool> ProcessMatcher(string appName)
        {
            switch ((appName ?? "").ToLowerInvariant())
            {
                case "brave": case "brave browser":
                    return p => string.Equals(p, "brave", StringComparison.OrdinalIgnoreCase);
                case "google chrome": case "chrome":
                    return p => string.Equals(p, "chrome", StringComparison.OrdinalIgnoreCase);
                case "microsoft edge": case "edge":
                    return p => string.Equals(p, "msedge", StringComparison.OrdinalIgnoreCase);
                case "notepad":
                    return p => string.Equals(p, "notepad", StringComparison.OrdinalIgnoreCase);
                case "discord": case "steam": case "spotify": case "claude":
                case "calculator": case "file explorer": case "visual studio code":
                case "whatsapp": case "windows terminal":
                    return DesktopWindowClose.Matches(appName);
                default:
                    return DesktopWindowClose.Matches(appName);
            }
        }

        private static T InAppsFolder<T>(Func<object, T> operation)
        {
            try { return WithAppsFolder(operation); }
            catch (COMException error) { throw AppsFolderError(error); }
            catch (TargetInvocationException error) { throw AppsFolderError(error); }
        }

        private static InvalidOperationException AppsFolderError(Exception error)
        {
            return new InvalidOperationException("Windows could not access the Start menu apps.", error);
        }

        private static T WithAppsFolder<T>(Func<object, T> operation)
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
            try
            {
                var folder = Invoke(shell, "NameSpace", BindingFlags.InvokeMethod, AppsFolder);
                if (folder == null) throw new InvalidOperationException("Windows could not read the Start menu apps.");
                try { return operation(folder); }
                finally { Release(folder); }
            }
            finally { Release(shell); }
        }

        private static object Invoke(object target, string member, BindingFlags access, params object[] arguments)
        {
            return target.GetType().InvokeMember(member, access, null, target, arguments);
        }

        private static void Release(object value)
        {
            if (value != null) Marshal.ReleaseComObject(value);
        }
    }
}
