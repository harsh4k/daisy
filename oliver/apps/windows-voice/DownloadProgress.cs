using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Oliver.Voice
{
    internal sealed class DownloadProgress
    {
        public readonly string Name;
        public readonly string Stage;
        public readonly long Current;
        public readonly long Total;
        private readonly double unit;

        public DownloadProgress(string name, string stage, long current, long total, bool binary = false)
        {
            var clean = Regex.Replace(name ?? "", @"[\p{Cc}\p{Cf}\s]+", " ").Trim();
            Name = clean.Length == 0 ? "An unnamed item" : clean.Length > 95 ? clean.Substring(0, 95) : clean;
            Stage = stage;
            Current = Math.Max(current, 0);
            Total = Math.Max(total, 0);
            unit = binary ? 1024 : 1000;
        }

        public string Describe(bool remaining = false)
        {
            if (Total > 0)
            {
                var percent = (int)Math.Floor(Math.Min(1, Current / (double)Total) * 100);
                var status = Name + " is " + Stage + ", " + percent + " percent. ";
                if (remaining) return status + Bytes(Math.Max(0, Total - Current)) + " left.";
                return status +
                    Bytes(Math.Min(Current, Total)) + " of " + Bytes(Total) + ".";
            }
            if (Current > 0) return Name + " is " + Stage + ", with " + Bytes(Current) + " reported so far.";
            return Name + " is " + Stage + ". A progress total isn't available yet.";
        }

        private string Bytes(long bytes)
        {
            if (bytes < unit) return bytes + " bytes";
            if (bytes < unit * unit) return Units(bytes / unit, "kilobytes");
            if (bytes < unit * unit * unit) return Units(bytes / (unit * unit), "megabytes");
            return Units(bytes / (unit * unit * unit), "gigabytes");
        }

        private static string Units(double value, string name)
        {
            return value.ToString("0.#", CultureInfo.InvariantCulture) + " " + name;
        }
    }

    [Flags]
    internal enum DownloadSources { None = 0, Brave = 1, Steam = 2, Both = 3 }

    internal sealed class VoiceDownloadStatus
    {
        private static readonly Regex Topic = Pattern(@"\b(?:downloads?|downloading|downloaded|updat(?:e|es|ing)|patch(?:es|ing))\b");
        private static readonly Regex Question = Pattern(@"\b(?:how (?:much|many|far|long)|what(?:'s| is| are)?|is (?:it|anything)|are there|check|show|tell me|status|progress|left|finished|remaining)\b");
        private static readonly Regex FollowUp = Pattern(@"\A(?:and )?(?:how (?:much (?:(?:is )?(?:left|done)|has it (?:got )?downloaded)|far (?:along is it|now))|is (?:it|that) (?:done|finished)|any progress|what about (?:steam|brave|the browser)|what(?:'s| is) left)\b");
        private static readonly Regex Remaining = Pattern(@"\b(?:left|remaining)\b");
        private DownloadSources last;

        public void Reset() { last = DownloadSources.None; }

        public static DownloadSources Requested(string text)
        {
            return Topic.IsMatch(text) && Question.IsMatch(text) ? Named(text, DownloadSources.Both) : DownloadSources.None;
        }

        public VoiceReply Plan(string text)
        {
            var source = Requested(text);
            if (last != DownloadSources.None && FollowUp.IsMatch(text))
                source = Named(text, last);
            if (source == DownloadSources.None) return null;
            last = source;
            bool remaining = Remaining.IsMatch(text);
            return new VoiceReply(null, stopping =>
            {
                var reports = new List<string>(2);
                if ((source & DownloadSources.Brave) != 0)
                    reports.Add(Read("Brave", () => BraveDownloads.Read(stopping), remaining));
                stopping.ThrowIfCancellationRequested();
                if ((source & DownloadSources.Steam) != 0) reports.Add(Read("Steam", SteamDownloads.Read, remaining));
                return string.Join(" ", reports);
            });
        }

        private static string Read(string name, Func<List<DownloadProgress>> source, bool remaining)
        {
            try
            {
                var rows = source();
                if (rows.Count == 0) return name + " reports no active downloads.";
                return name + ". " + string.Join(" ", rows.Take(2).Select(row => row.Describe(remaining))) +
                    (rows.Count > 2 ? " There are more downloads in " + name + "." : "");
            }
            catch (IOException) { return "I couldn't read " + name + "'s download status right now."; }
            catch (UnauthorizedAccessException) { return "I couldn't access " + name + "'s download status."; }
        }

        private static DownloadSources Named(string text, DownloadSources fallback)
        {
            var source = DownloadSources.None;
            if (Regex.IsMatch(text, @"\b(?:brave|browser)\b", RegexOptions.IgnoreCase)) source |= DownloadSources.Brave;
            if (Regex.IsMatch(text, @"\bsteam\b", RegexOptions.IgnoreCase)) source |= DownloadSources.Steam;
            return source == DownloadSources.None ? fallback : source;
        }

        private static Regex Pattern(string pattern)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}

