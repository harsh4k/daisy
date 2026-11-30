using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Oliver.Voice
{
    internal static class SteamDownloads
    {
        private const long UpdateRunning = 256, UpdatePaused = 512, UpdateStarted = 1024, Validating = 131072;
        private const long Preallocating = 524288, Downloading = 1048576, Staging = 2097152, Committing = 4194304;
        private static readonly Regex Token = new Regex("//[^\\r\\n]*|[{}]|\"(?:\\\\.|[^\"\\\\])*\"",
            RegexOptions.CultureInvariant);

        public static List<DownloadProgress> Read()
        {
            var result = new List<DownloadProgress>();
            var processes = Process.GetProcessesByName("steam");
            try { if (processes.Length == 0) return result; }
            finally { foreach (var process in processes) process.Dispose(); }
            string root;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                root = key == null ? null : key.GetValue("SteamPath") as string;
            if (!LocalPath(root)) return result;
            foreach (var library in Libraries(root).Take(12))
            {
                var directory = Path.Combine(library, "steamapps");
                if (!Directory.Exists(directory)) continue;
                foreach (var file in Directory.EnumerateFiles(directory, "appmanifest_*.acf").Take(512))
                {
                    try
                    {
                        var item = ReadManifest(ReadSmall(file));
                        if (item != null) result.Add(item);
                    }
                    catch (FileNotFoundException) { /* Steam completed a replace during the read. */ }
                    if (result.Count == 8) break;
                }
                if (result.Count == 8) break;
            }
            return result.OrderBy(item => item.Stage == "paused" || item.Stage == "queued").ToList();
        }

        internal static DownloadProgress ReadManifest(string manifest)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Pairs(manifest))
                if (entry.Item1 == 1) values[entry.Item2] = entry.Item3;
            var flags = Number(values, "StateFlags");
            string name;
            if (flags == 0 || !values.TryGetValue("name", out name)) return null;
            var downloaded = Number(values, "BytesDownloaded");
            var total = Number(values, "BytesToDownload");
            if ((flags & UpdatePaused) != 0) return new DownloadProgress(name, "paused", downloaded, total);
            if ((flags & Validating) != 0) return new DownloadProgress(name, "verifying", 0, 0);
            if ((flags & (Staging | Committing)) != 0)
                return new DownloadProgress(name, "patching", Number(values, "BytesStaged"), Number(values, "BytesToStage"));
            if ((flags & Downloading) != 0 || (flags & UpdateRunning) != 0 && downloaded < total)
                return new DownloadProgress(name, "downloading", downloaded, total);
            if ((flags & Preallocating) != 0) return new DownloadProgress(name, "allocating disk space", 0, 0);
            if ((flags & UpdateStarted) != 0 && downloaded < total)
                return new DownloadProgress(name, "queued", downloaded, total);
            return null;
        }

        private static IEnumerable<string> Libraries(string root)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(root) };
            yield return root;
            var path = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(path)) yield break;
            foreach (var entry in Pairs(ReadSmall(path)))
                if (entry.Item1 == 2 && entry.Item2 == "path" && LocalPath(entry.Item3) &&
                    seen.Add(Path.GetFullPath(entry.Item3))) yield return entry.Item3;
        }

        private static IEnumerable<Tuple<int, string, string>> Pairs(string text)
        {
            int depth = 0;
            string key = null;
            foreach (Match token in Token.Matches(text))
            {
                var value = token.Value;
                if (value.StartsWith("//", StringComparison.Ordinal)) continue;
                if (value == "{" || value == "}")
                {
                    depth += value == "{" ? 1 : -1;
                    key = null;
                    continue;
                }
                value = value.Substring(1, value.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
                if (key == null) key = value;
                else
                {
                    yield return Tuple.Create(depth, key, value);
                    key = null;
                }
            }
        }

        private static long Number(Dictionary<string, string> values, string key)
        {
            string text;
            long value;
            return values.TryGetValue(key, out text) && long.TryParse(text, out value) ? value : 0;
        }

        private static bool LocalPath(string path)
        {
            return path != null && path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' &&
                (path[2] == '\\' || path[2] == '/') && path.IndexOfAny(Path.GetInvalidPathChars()) == -1;
        }

        private static string ReadSmall(string path)
        {
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(file))
            {
                if (file.Length >= 262144) throw new IOException("Steam's status file exceeded the read limit.");
                var buffer = new char[Math.Max(4096, (int)file.Length + 1024)];
                int read = reader.ReadBlock(buffer, 0, buffer.Length);
                if (read == buffer.Length) throw new IOException("Steam's status file exceeded the read limit.");
                return new string(buffer, 0, read);
            }
        }
    }
}

