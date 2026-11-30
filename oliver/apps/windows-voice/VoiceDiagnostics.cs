using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal static class VoiceDiagnostics
    {
        private static readonly object Gate = new object();
        internal static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Oliver");
        internal static bool Enabled;
        private static readonly Regex Events = new Regex(
            @"\A(?:ready|voice_(?:checking|checking_end|listening|thinking|speaking|ended)|wake_decision|wake_detected|wake_rearmed|vad|utterance_boundary|worker_idle|playback|mic_route|brain|route|ui_ack|speech_detected|reply_start|action_start|action_end|action_cancel_requested|foreground|error)\z");
        private static readonly Regex Outcomes = new Regex(
            @"\A(?:|addressed|command|max_addressed|max_command|capture_gap|speech|noise|error|other|wake|address|bare|windows_sapi|acoustic_phrase|vad|stt|qa|tool|fallback|detected_speech|candidate|rejected_address|mic_check|proposed_action|denied_action|allowed_action|effects_off|effects_on|checking|listening|thinking|speaking|ended|keyword|completed|cancelled|already_active|verified|denied)\z");
        private static readonly Regex Metrics = new Regex(
            @"\A(?:stt_(?:cold_ms|warm_ms|model_boot_ms)|vad_(?:ms|boot_ms)|rms_peak|noise_floor|brain_ms|no_speech_prob|avg_logprob|wake_confirm_ms|utterance_tail_ms|end_of_speech_to_reply_ms|action_ms|barge_in_stop_ms)\z");

        public static void Event(string name, string outcome = "")
        {
            if (!Enabled || !Events.IsMatch(name)) return;
            if (name == "mic_route")
            {
                if (!Regex.IsMatch(outcome, @"[0-9a-fA-F]{8}\}\z")) return;
                outcome = outcome.Substring(outcome.Length - 9, 8);
            }
            else if (!Outcomes.IsMatch(outcome)) return;
            Write(name, "\"" + outcome + "\"");
        }

        public static void Number(string name, double value)
        {
            if (Enabled && Metrics.IsMatch(name) && !double.IsNaN(value) && !double.IsInfinity(value))
                Write(name, value.ToString("0.####", CultureInfo.InvariantCulture));
        }

        private static void Write(string name, string value)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(DirectoryPath);
                    var path = Path.Combine(DirectoryPath, "voice-diag.jsonl");
                    if (File.Exists(path) && new FileInfo(path).Length >= 262144)
                    {
                        if (File.Exists(path + ".1")) File.Delete(path + ".1");
                        File.Move(path, path + ".1");
                    }
                    File.AppendAllText(path, "{\"utc\":\"" + DateTime.UtcNow.ToString("O") +
                        "\",\"stage\":\"" + name + "\",\"value\":" + value + "}\n", new UTF8Encoding(false));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
