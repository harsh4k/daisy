using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Oliver.Voice
{
    internal sealed class LoomVoiceStatus
    {
        private static readonly Regex QuestionStart = Pattern(
            @"\A(?:(?:hey )?oliver[, :–—-]+)?(?:(?:can|could|would) you |please )*" +
            @"(?:check|read|look(?: at| up)?|tell me|show me|do i|did i|have i|any|what(?:\b|['’]s)|which\b|how(?:\b|['’]s)|is|are|did|has|have|give me)\b");
        private static readonly Regex AutomationWords = Pattern(
            @"\b(?:automations?|mail desk|daily brief|portfolio sync|cold mail|(?:client )?site checks|" +
            @"notion projects|project details|project review|reel (?:ideas|research|edit)|comment replies|saved ideas)\b");
        private static readonly Regex LoomWord = Pattern(@"\bloom\b");
        private static readonly Regex GeneralStatus = Pattern(
            @"\b(?:what failed|anything fail(?:ed)?|latest progress|automation status|status of [a-z0-9 -]{2,36} automation)\b");
        private static readonly Regex FollowUpStatus = Pattern(
            @"\A(?:what failed|what(?:'s| is) (?:the )?(?:latest )?progress|is anything queued|what(?:'s| is) active|" +
            @"how about (?:my )?(?:client )?(?:e[ -]?mails?|leads?|mail))[.!?]*\z");
        private static readonly Regex MailWords = Pattern(
            @"\b(?:e[ -]?mails?|gmail|potential clients?|client (?:e[ -]?mails?|messages?|inquiries|enquiries|leads?)|" +
            @"new leads?|(?:my|the) (?:mail(?!\s+desk\b)|inbox))\b");
        private const string Unavailable = "I couldn't read Loom right now.";
        private readonly Func<string, bool, bool, CancellationToken, string> reader;
        private bool activeTopic;

        public LoomVoiceStatus() : this(ReadStatus) { }

        internal LoomVoiceStatus(Func<string, bool, bool, CancellationToken, string> reader)
        {
            this.reader = reader ?? ReadStatus;
        }

        public void Reset() { activeTopic = false; }

        public VoiceReply Plan(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 500) return null;
            var trimmed = text.Trim();
            bool followUp = activeTopic && FollowUpStatus.IsMatch(trimmed);
            if (!followUp && !QuestionStart.IsMatch(trimmed))
            {
                activeTopic = false;
                return null;
            }
            bool mail = MailWords.IsMatch(trimmed);
            bool automations = AutomationWords.IsMatch(trimmed) || GeneralStatus.IsMatch(trimmed) ||
                (LoomWord.IsMatch(trimmed) && !mail) ||
                (LoomWord.IsMatch(trimmed) && Regex.IsMatch(trimmed, @"\b(?:status|progress|running|jobs?|failed)\b", RegexOptions.IgnoreCase)) ||
                (followUp && !mail);
            if (!mail && !automations)
            {
                activeTopic = false;
                return null;
            }
            activeTopic = true;
            return new VoiceReply(null, stopping => reader(trimmed, automations, mail, stopping));
        }

        internal static string DefaultConfigPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Oliver", "loom-readout.json");
        }

        internal static string ReadStatus(string text, bool automations, bool mail, CancellationToken stopping)
        {
            return ReadStatusFromConfig(DefaultConfigPath(), text, automations, mail, 7500, stopping);
        }

        internal static string ReadStatusFromConfig(string configPath, string text, bool automations, bool mail,
            int timeoutMilliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 500 || !(automations || mail)) return Unavailable;
            try
            {
                var file = new FileInfo(configPath);
                if (!file.Exists) return "Loom's local readout isn't connected to Oliver.";
                if (file.Length <= 0 || file.Length > 4096) return Unavailable;
                var json = new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 4 };
                var settings = json.Deserialize<LoomSettings>(File.ReadAllText(file.FullName, Encoding.UTF8));
                string nodePath, scriptPath;
                if (settings == null || !TryValidateNode(settings.Node, out nodePath) ||
                    !TryValidateLoomScript(settings.Script, out scriptPath))
                    return "I couldn't find the configured Loom readout on this laptop.";

                var start = new ProcessStartInfo(nodePath, "-- \"" + scriptPath + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(Path.GetDirectoryName(scriptPath)),
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                };
                start.EnvironmentVariables.Remove("NODE_OPTIONS");
                start.EnvironmentVariables.Remove("NODE_PATH");
                start.EnvironmentVariables.Remove("LOOM_PROFILE");
                start.EnvironmentVariables.Remove("NODE_USE_ENV_PROXY");
                using (var process = Process.Start(start))
                {
                    if (process == null) return Unavailable;
                    try
                    {
                        process.BeginErrorReadLine();
                        var payload = json.Serialize(new { v = 1, op = "status", text, automations, mail });
                        if (payload.Length > 1024) return Unavailable;
                        var bytes = new UTF8Encoding(false).GetBytes(payload + "\n");
                        process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                        process.StandardInput.BaseStream.Flush();
                        process.StandardInput.BaseStream.Close();

                        var buffer = new char[4097];
                        var readTask = process.StandardOutput.ReadBlockAsync(buffer, 0, buffer.Length);
                        if (!readTask.Wait(timeoutMilliseconds, stopping)) return Unavailable;
                        int count = readTask.Result;
                        if (count <= 0 || count >= buffer.Length) return Unavailable;
                        var line = new string(buffer, 0, count).Trim();
                        int newline = line.IndexOf('\n');
                        if (newline >= 0) line = line.Substring(0, newline).Trim();
                        var result = json.Deserialize<LoomAnswer>(line);
                        if (result == null || result.v != 1 || string.IsNullOrWhiteSpace(result.text)) return Unavailable;
                        return result.text.Trim();
                    }
                    finally
                    {
                        try { if (!process.HasExited && !process.WaitForExit(100)) process.Kill(); }
                        catch (InvalidOperationException) { }
                        catch (Win32Exception) { }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (IOException) { return Unavailable; }
            catch (UnauthorizedAccessException) { return Unavailable; }
            catch (Win32Exception) { return Unavailable; }
            catch (ArgumentException) { return Unavailable; }
            catch (InvalidOperationException) { return Unavailable; }
        }

        internal static bool TryValidateNode(string candidate, out string fullPath)
        {
            fullPath = null;
            if (!IsLocalAbsolutePath(candidate)) return false;
            var resolved = Path.GetFullPath(candidate);
            if (!string.Equals(Path.GetFileName(resolved), "node.exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(resolved) || IsReparsePoint(resolved))
                return false;
            fullPath = resolved;
            return true;
        }

        internal static bool TryValidateLoomScript(string candidate, out string fullPath)
        {
            fullPath = null;
            if (!IsLocalAbsolutePath(candidate)) return false;
            var resolved = Path.GetFullPath(candidate);
            if (!string.Equals(Path.GetFileName(resolved), "voice-readout.mjs", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(resolved) || IsReparsePoint(resolved))
                return false;
            var srcDir = Path.GetDirectoryName(resolved);
            var loomRoot = srcDir == null ? null : Path.GetDirectoryName(srcDir);
            if (srcDir == null || loomRoot == null ||
                !string.Equals(Path.GetFileName(srcDir), "src", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(srcDir, "server.mjs")) ||
                !File.Exists(Path.Combine(loomRoot, "package.json")))
                return false;
            fullPath = resolved;
            return true;
        }

        private static bool IsLocalAbsolutePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 4 || path.Length > 260) return false;
            if (!char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
            if (path.Contains("..")) return false;
            for (int i = 0; i < path.Length; i++)
                if (char.IsControl(path[i]) || path[i] == '"') return false;
            return path.IndexOfAny(Path.GetInvalidPathChars()) == -1;
        }

        private static bool IsReparsePoint(string path)
        {
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }

        private static Regex Pattern(string expression)
        {
            return new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private sealed class LoomSettings
        {
            public string Node { get; set; }
            public string Script { get; set; }
        }

        private sealed class LoomAnswer
        {
            public int v { get; set; }
            public string text { get; set; }
        }
    }
}
