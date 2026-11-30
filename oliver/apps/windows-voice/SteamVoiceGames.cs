using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Oliver.Voice
{
    internal sealed class SteamVoiceGames
    {
        private const long StateFullyInstalled = 4;
        private const uint SteamworksRedistId = 228980;
        private static readonly Regex ManifestFile = new Regex(@"\Aappmanifest_(?<id>\d{1,10})\.acf\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex VdfToken = new Regex("//[^\\r\\n]*|[{}]|\"(?:\\\\.|[^\"\\\\])*\"",
            RegexOptions.CultureInvariant);
        private static readonly Regex OpenSteam = new Regex(
            @"\A(?:(?:hey )?oliver[, ]+)?(?:(?:can|could|would) you )?(?:please )?" +
            @"(?:open|launch|start|bring up|pull up|switch to) (?:my )?steam(?: library| app)?(?:,? for me)?(?:,? please)?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PlayOnSteam = new Regex(
            @"\A(?:(?:hey )?oliver[, ]+)?(?:(?:can|could|would) you )?(?:please )?" +
            @"(?:play|launch|start|open) (?<game>[\p{L}\p{N}][\p{L}\p{N} :&'’.-]{0,75}?) (?:on|in|through|from) steam(?:,? please)?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UnrelatedCommand = new Regex(
            @"\A(?:open|close|quit|exit|switch|go to|mute|unmute|set|turn|increase|raise|lower|decrease|reduce|" +
            @"make|shut ?down|restart|reboot|confirm|cancel|check|did i|do i|any|what|how|is|write|draft|type)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PlayPrefix = new Regex(
            @"\A(?:(?:please )?(?:play|launch|start|let['’]s play) )?(?<game>.+?)(?:,? please)?[.!?]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly string[] NumberWords = {
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"
        };

        private readonly Func<IList<Game>> readGames;
        private readonly Func<bool> openSteam;
        private readonly Func<uint, bool> launchGame;
        private bool awaitingGame;

        internal sealed class Game
        {
            public readonly uint Id;
            public readonly string Name, InstallDir;
            public Game(uint id, string name, string installDir) { Id = id; Name = name; InstallDir = installDir; }
        }

        public SteamVoiceGames() : this(ReadInstalledFromDisk, OpenSteamWindow, LaunchSteamGameUri) { }

        internal SteamVoiceGames(Func<IList<Game>> readGames, Func<bool> openSteam, Func<uint, bool> launchGame)
        {
            this.readGames = readGames ?? ReadInstalledFromDisk;
            this.openSteam = openSteam ?? OpenSteamWindow;
            this.launchGame = launchGame ?? LaunchSteamGameUri;
        }

        public void Reset() { awaitingGame = false; }

        public VoiceReply Plan(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 240) return null;
            var trimmed = Regex.Replace(text, @"\s+", " ").Trim();
            if (OpenSteam.IsMatch(trimmed))
            {
                awaitingGame = true;
                return new VoiceReply("Opening Steam.", stopping =>
                {
                    stopping.ThrowIfCancellationRequested();
                    if (openSteam()) return "Steam is open. Which installed game would you like to play?";
                    awaitingGame = false;
                    return "I couldn't bring Steam to the front.";
                }, "Steam opened.");
            }
            var direct = PlayOnSteam.Match(trimmed);
            if (direct.Success) return ResolveGame(direct.Groups["game"].Value);
            if (!awaitingGame) return null;
            if (UnrelatedCommand.IsMatch(trimmed)) { awaitingGame = false; return null; }
            var candidate = PlayPrefix.Match(trimmed);
            return candidate.Success ? ResolveGame(candidate.Groups["game"].Value) : null;
        }

        private VoiceReply ResolveGame(string spokenTitle)
        {
            var query = NormalizeTitle(spokenTitle);
            if (query.Length == 0) return null;
            var installed = readGames() ?? Array.Empty<Game>();
            if (installed.Count == 0)
            {
                awaitingGame = false;
                return new VoiceReply("I couldn't find any installed Steam games on this laptop.");
            }

            var exact = installed.Where(g => g != null && g.Id > 0 && NormalizeTitle(g.Name) == query).ToList();
            var matches = exact.Count > 0 ? exact : installed.Where(g => g != null && g.Id > 0 &&
                (" " + NormalizeTitle(g.Name) + " ").Contains(" " + query + " ")).ToList();

            if (matches.Count == 0)
            {
                awaitingGame = true;
                return new VoiceReply("I couldn't find that game installed in Steam. Which installed game would you like to play?");
            }
            if (matches.Count > 1)
            {
                awaitingGame = true;
                var names = matches.Take(4).Select(g => g.Name).ToArray();
                var list = names.Length == 2
                    ? names[0] + " or " + names[1]
                    : string.Join(", ", names, 0, names.Length - 1) + ", or " + names[names.Length - 1];
                return new VoiceReply("Which game would you like: " + list + "?");
            }

            awaitingGame = false;
            var chosen = matches[0];
            return new VoiceReply("Starting " + chosen.Name + ".", stopping =>
            {
                stopping.ThrowIfCancellationRequested();
                var current = readGames() ?? Array.Empty<Game>();
                if (!current.Any(g => g != null && g.Id == chosen.Id))
                    return chosen.Name + " is no longer installed in Steam.";
                return launchGame(chosen.Id) ? null : "Steam couldn't start " + chosen.Name + ".";
            }, "Started " + chosen.Name + ".");
        }

        internal static Game ReadInstalledGame(string manifest, string fileName)
        {
            if (string.IsNullOrWhiteSpace(manifest) || string.IsNullOrWhiteSpace(fileName) || manifest.Length > 262144)
                return null;
            var fileMatch = ManifestFile.Match(Path.GetFileName(fileName));
            uint expectedId;
            if (!fileMatch.Success || !uint.TryParse(fileMatch.Groups["id"].Value, out expectedId) || expectedId == 0)
                return null;

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int depth = 0;
            string pendingKey = null;
            string rootSection = null;
            foreach (Match token in VdfToken.Matches(manifest))
            {
                var raw = token.Value;
                if (raw.StartsWith("//", StringComparison.Ordinal)) continue;
                if (raw == "{")
                {
                    if (depth == 0 && pendingKey != null) rootSection = pendingKey;
                    depth++;
                    pendingKey = null;
                    continue;
                }
                if (raw == "}")
                {
                    depth--;
                    if (depth < 0) return null;
                    pendingKey = null;
                    continue;
                }
                var unescaped = raw.Substring(1, raw.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
                if (pendingKey == null) pendingKey = unescaped;
                else
                {
                    if (depth == 1 && string.Equals(rootSection, "AppState", StringComparison.OrdinalIgnoreCase))
                        values[pendingKey] = unescaped;
                    pendingKey = null;
                }
            }
            if (depth != 0 || pendingKey != null) return null;

            string idText, name, flagsText, installDir;
            uint id;
            long flags;
            if (!values.TryGetValue("appid", out idText) || !uint.TryParse(idText, out id) || id != expectedId ||
                id == SteamworksRedistId ||
                !values.TryGetValue("name", out name) || string.IsNullOrWhiteSpace(name) || name.Length > 160 ||
                !values.TryGetValue("StateFlags", out flagsText) || !long.TryParse(flagsText, out flags) ||
                (flags & StateFullyInstalled) == 0 ||
                !values.TryGetValue("installdir", out installDir) || !IsSafeSingleFolder(installDir))
                return null;

            return new Game(id, name.Trim(), installDir.Trim());
        }

        private static bool IsSafeSingleFolder(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var trimmed = name.Trim();
            if (trimmed == "." || trimmed == ".." || trimmed.Contains("..") || trimmed.Length > 160) return false;
            if (trimmed.IndexOf('\\') >= 0 || trimmed.IndexOf('/') >= 0 || trimmed.IndexOf(':') >= 0) return false;
            for (int i = 0; i < trimmed.Length; i++)
                if (char.IsControl(trimmed[i])) return false;
            return trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) == -1;
        }

        private static string NormalizeTitle(string title)
        {
            var words = Regex.Replace((title ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ")
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                int index = Array.IndexOf(NumberWords, words[i]);
                if (index >= 0) words[i] = index.ToString();
            }
            return string.Join(" ", words);
        }

        private static IList<Game> ReadInstalledFromDisk()
        {
            var games = new Dictionary<uint, Game>();
            string root;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                root = key == null ? null : key.GetValue("SteamPath") as string;
            if (!IsLocalRoot(root)) return Array.Empty<Game>();

            foreach (var library in ReadLibraries(root).Take(12))
            {
                var steamApps = Path.Combine(library, "steamapps");
                var common = Path.Combine(steamApps, "common");
                if (!Directory.Exists(steamApps) || !Directory.Exists(common)) continue;
                var commonFull = Path.GetFullPath(common).TrimEnd('\\') + "\\";
                foreach (var file in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf").Take(512))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Length <= 0 || info.Length >= 262144) continue;
                        var game = ReadInstalledGame(File.ReadAllText(file), info.Name);
                        if (game == null || games.ContainsKey(game.Id)) continue;
                        var dirFull = Path.GetFullPath(Path.Combine(commonFull, game.InstallDir));
                        if (!dirFull.StartsWith(commonFull, StringComparison.OrdinalIgnoreCase) ||
                            !Directory.Exists(dirFull)) continue;
                        games[game.Id] = game;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            return games.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static IEnumerable<string> ReadLibraries(string root)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(root) };
            yield return Path.GetFullPath(root);
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) yield break;
            string text;
            try
            {
                var info = new FileInfo(vdf);
                if (info.Length <= 0 || info.Length >= 262144) yield break;
                text = File.ReadAllText(vdf);
            }
            catch (IOException) { yield break; }
            int depth = 0;
            string key = null;
            foreach (Match token in VdfToken.Matches(text))
            {
                var v = token.Value;
                if (v.StartsWith("//", StringComparison.Ordinal)) continue;
                if (v == "{" || v == "}") { depth += v == "{" ? 1 : -1; key = null; continue; }
                v = v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
                if (key == null) key = v;
                else
                {
                    if (depth == 2 && string.Equals(key, "path", StringComparison.OrdinalIgnoreCase) &&
                        IsLocalRoot(v) && seen.Add(Path.GetFullPath(v)))
                        yield return Path.GetFullPath(v);
                    key = null;
                }
            }
        }

        private static bool IsLocalRoot(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && path.Length >= 3 && char.IsLetter(path[0]) &&
                path[1] == ':' && (path[2] == '\\' || path[2] == '/') && !path.Contains("..") &&
                path.IndexOfAny(Path.GetInvalidPathChars()) == -1 && Directory.Exists(path);
        }

        private static bool OpenSteamWindow()
        {
            if (DesktopWindows.TryReuse("steam")) return true;
            var app = LocalDesktopApp.Find("Steam");
            return app != null && app.Launch();
        }

        private static bool LaunchSteamGameUri(uint appId)
        {
            if (appId == 0) return false;
            using (var key = Registry.ClassesRoot.OpenSubKey("steam"))
                if (key == null || key.GetValue("URL Protocol") == null) return false;
            using (Process.Start(new ProcessStartInfo("steam://rungameid/" + appId) { UseShellExecute = true })) { }
            return true;
        }
    }
}
