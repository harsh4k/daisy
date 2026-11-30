using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Oliver.Voice
{
    internal static class WindowsDisplayBrightness
    {
        // This optional Windows component loads only when a display command needs it.
        private const string WmiAssembly = ", System.Management, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";
        private static readonly Type Searcher = WmiType("ManagementObjectSearcher");
        private static readonly Type ManagementObject = WmiType("ManagementObject");
        private static readonly Type ManagementBaseObject = WmiType("ManagementBaseObject");

        private sealed class Display
        {
            public readonly string Name;
            public readonly int Level;
            public readonly byte[] SupportedLevels;

            public Display(object row)
            {
                Name = (string)Property(row, "InstanceName");
                Level = Convert.ToInt32(Property(row, "CurrentBrightness"));
                SupportedLevels = (byte[])Property(row, "Level");
            }
        }

        public static int? Read()
        {
            try
            {
                var display = ReadDisplay();
                return display == null ? (int?)null : display.Level;
            }
            catch (TargetInvocationException) { return null; }
        }

        public static int? Adjust(int level, bool relative, CancellationToken stopping)
        {
            try
            {
                var display = ReadDisplay();
                if (display == null || display.SupportedLevels == null || display.SupportedLevels.Length == 0) return null;
                var target = WindowsDesktopSystem.Level(display.Level, level, relative);
                var nearest = display.SupportedLevels.OrderBy(value => Math.Abs(value - target)).First();
                stopping.ThrowIfCancellationRequested();
                if (!Set(display.Name, nearest, stopping)) return null;
                display = ReadDisplay(display.Name);
                return display != null && display.Level == nearest ? display.Level : (int?)null;
            }
            catch (TargetInvocationException) { return null; }
        }

        private static Display ReadDisplay(string name = null)
        {
            Display result = null;
            Visit("SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE", row =>
            {
                var display = new Display(row);
                if (name != null && !string.Equals(name, display.Name, StringComparison.OrdinalIgnoreCase)) return false;
                if (result != null) { result = null; return true; }
                result = display;
                return false;
            });
            return result;
        }

        private static bool Set(string name, byte value, CancellationToken stopping)
        {
            return Visit("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE", row =>
            {
                if (!string.Equals(name, Property(row, "InstanceName") as string, StringComparison.OrdinalIgnoreCase)) return false;
                stopping.ThrowIfCancellationRequested();
                const string method = "WmiSetBrightness";
                using (var input = (IDisposable)ManagementObject.GetMethod("GetMethodParameters").Invoke(row, new object[] { method }))
                {
                    var set = ManagementBaseObject.GetMethod("SetPropertyValue");
                    set.Invoke(input, new object[] { "Timeout", 0u });
                    set.Invoke(input, new object[] { "Brightness", value });
                    var invoke = ManagementObject.GetMethod("InvokeMethod", new[]
                        { typeof(string), ManagementBaseObject, WmiType("InvokeMethodOptions") });
                    using (var output = (IDisposable)invoke.Invoke(row, new object[] { method, input, null }))
                    {
                        var status = Property(output, "ReturnValue");
                        return status != null && Convert.ToUInt32(status) == 0;
                    }
                }
            });
        }

        private static bool Visit(string query, Func<IDisposable, bool> select)
        {
            if (Searcher == null || ManagementObject == null || ManagementBaseObject == null) return false;
            using (var search = (IDisposable)Activator.CreateInstance(Searcher, @"root\wmi", query))
            using (var rows = (IDisposable)Searcher.GetMethod("Get", Type.EmptyTypes).Invoke(search, null))
            {
                foreach (IDisposable row in (IEnumerable)rows)
                    using (row) if (select(row)) return true;
            }
            return false;
        }

        private static object Property(object row, string name)
        {
            return ManagementBaseObject.GetMethod("GetPropertyValue").Invoke(row, new object[] { name });
        }

        private static Type WmiType(string name) { return Type.GetType("System.Management." + name + WmiAssembly); }
    }
}
