using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;

namespace Oliver.Voice
{
    internal static class BraveDownloads
    {
        private const string Amount = @"(?<amount>\d+(?:[.,]\d+)?)\s*(?<unit>[KMGT]?I?B|bytes?)";
        private static readonly Regex Transfer = new Regex(
            @"(?:^|\s[-–]\s)" + Amount + @"(?:\s+of\s+" + Amount + @")?(?:[, ]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Site = new Regex(@"\A(?:brave|chrome)://downloads/?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static List<DownloadProgress> Read(CancellationToken stopping)
        {
            var observed = ReadOpenPage();
            if (observed != null) return observed;
            if (!VoiceMediaDesktop.BrowserHasWindow("brave")) return new List<DownloadProgress>();
            if (!VoiceMediaDesktop.OpenBraveDownloads()) throw new IOException("Brave's Downloads page could not open.");
            var clock = Stopwatch.StartNew();
            List<DownloadProgress> empty = null;
            while (clock.ElapsedMilliseconds < 3600)
            {
                stopping.ThrowIfCancellationRequested();
                observed = ReadOpenPage();
                if (observed != null && observed.Count > 0) return observed;
                if (observed != null)
                {
                    if (empty != null) return observed;
                    empty = observed;
                }
                if (stopping.WaitHandle.WaitOne(150)) stopping.ThrowIfCancellationRequested();
            }
            throw new IOException("Brave's Downloads page did not report its current state.");
        }

        internal static List<DownloadProgress> ReadOpenPage(int onlyPid = 0)
        {
            var processes = Process.GetProcessesByName("brave");
            try
            {
                foreach (var process in processes)
                {
                    if (onlyPid != 0 && process.Id != onlyPid) continue;
                    var window = process.MainWindowHandle;
                    if (window == IntPtr.Zero) continue;
                    var type = FocusedTextTarget.AutomationType("AutomationElement");
                    var root = type.GetMethod("FromHandle").Invoke(null, new object[] { window });
                    foreach (var document in Nodes(root, "Document"))
                    {
                        if (!Site.IsMatch(Value(document)))
                        {
                            if (Label(document) != "Downloads" || !Nodes(root, "Edit").Cast<object>().Any(IsDownloadsAddress))
                                continue;
                        }
                        if (Label(document) != "Downloads") continue;
                        return ReadRows(document);
                    }
                }
                return null;
            }
            catch (TargetInvocationException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static List<DownloadProgress> ReadRows(object document)
        {
            var result = new List<DownloadProgress>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in Nodes(document, "DataItem").Cast<object>().Take(100))
            {
                var fields = Nodes(row, "DataItem").Cast<object>().ToList();
                var title = fields.FirstOrDefault(field => Property(field, "AutomationId") == "title-area");
                if (title == null) continue;
                var name = Label(title);
                if (name.Length == 0 || name.Length > 255) continue;
                foreach (var field in fields)
                {
                    if (field == title) continue;
                    var item = ParseProgress(name, Label(field));
                    var key = item == null ? null : item.Name + "\0" + item.Current + "\0" + item.Total;
                    if (item != null && seen.Add(key)) result.Add(item);
                    if (result.Count == 3) return result;
                }
            }
            return result;
        }

        internal static DownloadProgress ParseProgress(string file, string value)
        {
            if (!value.Contains("/s") && !value.StartsWith("Paused", StringComparison.OrdinalIgnoreCase) &&
                !value.EndsWith(" left", StringComparison.OrdinalIgnoreCase)) return null;
            var paused = value.StartsWith("Paused", StringComparison.OrdinalIgnoreCase);
            var match = Transfer.Match(value);
            if (!match.Success) return paused ? new DownloadProgress(file, "paused", 0, 0) : null;
            var amounts = match.Groups["amount"].Captures;
            var units = match.Groups["unit"].Captures;
            return new DownloadProgress(file, paused ? "paused" : "downloading",
                ToBytes(amounts[0].Value, units[0].Value),
                amounts.Count > 1 ? ToBytes(amounts[1].Value, units[1].Value) : 0, binary: true);
        }

        private static long ToBytes(string amount, string unit)
        {
            double number;
            if (!double.TryParse(amount.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out number)) return 0;
            var power = "BKMGT".IndexOf(char.ToUpperInvariant(unit[0]));
            var scaled = Math.Max(0, number) * Math.Pow(1024, Math.Max(0, power));
            return scaled < long.MaxValue ? (long)scaled : 0;
        }

        private static bool IsDownloadsAddress(object item)
        {
            var id = Property(item, "AutomationId");
            return (id == "addressEditBox" || Label(item) == "Address and search bar") && Site.IsMatch(Value(item));
        }

        private static string Label(object item) { return Property(item, "Name"); }

        private static string Property(object item, string name)
        {
            var current = FocusedTextTarget.Get(item, "Current");
            return FocusedTextTarget.Get(current, name) as string ?? "";
        }

        private static string Value(object item)
        {
            var id = FocusedTextTarget.AutomationType("ValuePattern").GetField("ValueProperty").GetValue(null);
            var method = item.GetType().GetMethod("GetCurrentPropertyValue", new[] { id.GetType(), typeof(bool) });
            return method.Invoke(item, new[] { id, true }) as string ?? "";
        }

        private static IEnumerable Nodes(object root, string role)
        {
            if (root == null) return Array.Empty<object>();
            var element = FocusedTextTarget.AutomationType("AutomationElement");
            var property = element.GetField("ControlTypeProperty").GetValue(null);
            var control = FocusedTextTarget.AutomationType("ControlType").GetField(role).GetValue(null);
            var condition = Activator.CreateInstance(FocusedTextTarget.AutomationType("PropertyCondition"), property, control);
            var scope = Enum.Parse(FocusedTextTarget.AutomationType("TreeScope"), "Descendants");
            return (IEnumerable)element.GetMethod("FindAll").Invoke(root, new[] { scope, condition });
        }
    }
}

