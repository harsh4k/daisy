using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Oliver.Voice
{
    internal sealed class BrainToolProposal
    {
        public string Tool;
        public string Target;
    }

    internal sealed class BrainDecision
    {
        public readonly string SpokenReply;
        public readonly BrainToolProposal Proposal;
        public BrainDecision(string spokenReply, BrainToolProposal proposal = null)
        {
            SpokenReply = spokenReply;
            Proposal = proposal;
        }
    }

    internal interface IOliverBrain
    {
        BrainDecision Think(string userText, string activeApp, IList<string> openApps, CancellationToken stopping);
        void Reset();
    }

    internal sealed partial class LocalOllamaBrain : IOliverBrain, IDisposable
    {
        private const string DefaultOrigin = "http://127.0.0.1:11434";
        private const string DefaultModel = "gemma3:4b";
        private const int MaxHistoryTurns = 6;
        private const int TimeoutMilliseconds = 14000;
        private readonly HttpClient client;
        private readonly string endpoint;
        private readonly string model;
        private readonly bool disabled;
        private readonly List<Dictionary<string, string>> history = new List<Dictionary<string, string>>();
        private readonly object gate = new object();

        public LocalOllamaBrain()
            : this(Environment.GetEnvironmentVariable("OLIVER_OLLAMA_URL") ?? DefaultOrigin,
                   Environment.GetEnvironmentVariable("OLIVER_OLLAMA_MODEL") ?? DefaultModel,
                   string.Equals(Environment.GetEnvironmentVariable("OLIVER_DISABLE_LOCAL_LLM"), "1", StringComparison.Ordinal)) { }

        internal LocalOllamaBrain(string origin, string model, bool disabled = false, HttpClient httpClient = null)
        {
            this.disabled = disabled;
            this.model = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
            var baseUri = (origin ?? DefaultOrigin).TrimEnd('/');
            endpoint = baseUri + "/api/chat";
            client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMilliseconds(TimeoutMilliseconds) };
        }

        public void Reset()
        {
            lock (gate) history.Clear();
        }

        public BrainDecision Think(string userText, string activeApp, IList<string> openApps, CancellationToken stopping)
        {
            if (disabled || string.IsNullOrWhiteSpace(userText)) return null;
            stopping.ThrowIfCancellationRequested();
            long started = VoiceTelemetry.NowTicks();
            string outcome = "error";
            try
            {
                var messages = BuildMessages(userText.Trim(), activeApp, openApps);
                var json = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 6 };
                var payload = json.Serialize(new
                {
                    model = model,
                    messages = messages,
                    stream = false,
                    keep_alive = "45s",
                    options = new { num_predict = 120, temperature = 0.35 }
                });
                using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    request.Content = new StringContent(payload, new UTF8Encoding(false), "application/json");
                    using (var response = client.SendAsync(request, stopping).GetAwaiter().GetResult())
                    {
                        if (!response.IsSuccessStatusCode) return null;
                        var raw = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        var reply = ExtractContent(raw, json);
                        if (string.IsNullOrWhiteSpace(reply)) return null;
                        var decision = ParseDecision(reply, json);
                        outcome = decision == null ? "fallback" : decision.Proposal == null ? "qa" : "tool";
                        if (decision != null && decision.Proposal == null && !string.IsNullOrWhiteSpace(decision.SpokenReply))
                            RememberTurn(userText.Trim(), decision.SpokenReply);
                        return decision;
                    }
                }
            }
            catch (OperationCanceledException) { stopping.ThrowIfCancellationRequested(); return null; }
            catch (HttpRequestException) { return null; }
            catch (AggregateException error)
            {
                if (error.InnerException is OperationCanceledException && stopping.IsCancellationRequested) throw error.InnerException;
                return null;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (UriFormatException) { return null; }
            finally
            {
                VoiceTelemetry.RecordSpan("brain_ms", started);
                VoiceTelemetry.Mark("brain", outcome);
            }
        }

        private List<Dictionary<string, string>> BuildMessages(string userText, string activeApp, IList<string> openApps)
        {
            var context = new StringBuilder();
            context.Append("You are Oliver, a sharp, calm, Jarvis-style Windows desktop AI assistant. ");
            context.Append("Answer questions directly and conversationally in 1 to 3 concise spoken sentences. ");
            context.Append("Never use markdown, asterisks, bullet points, numbered lists, code fences, or emojis. ");
            context.Append("When the subject of a follow-up is unclear, ask which subject the user means. ");
            var safeActive = SafeAppLabel(activeApp);
            if (safeActive != null) context.Append("Active app: ").Append(safeActive).Append(". ");
            if (openApps != null && openApps.Count > 0)
            {
                var safeList = new List<string>();
                for (int i = 0; i < openApps.Count && safeList.Count < 8; i++)
                {
                    var item = SafeAppLabel(openApps[i]);
                    if (item != null && !safeList.Contains(item)) safeList.Add(item);
                }
                if (safeList.Count > 0) context.Append("Open apps: ").Append(string.Join(", ", safeList.ToArray())).Append(". ");
            }
            if (WantsWindowFocus(userText))
                context.Append("If asked to focus a named app, reply with a JSON object with tool switch_app and target equal to the app name spoken by the user.");
            else context.Append("This is a spoken conversation. Answer in plain text. You have no desktop tools in this turn.");
            var messages = new List<Dictionary<string, string>>
            {
                new Dictionary<string, string> { { "role", "system" }, { "content", context.ToString() } }
            };
            lock (gate)
            {
                foreach (var item in history) messages.Add(item);
            }
            messages.Add(new Dictionary<string, string> { { "role", "user" }, { "content", userText } });
            return messages;
        }

        private void RememberTurn(string user, string assistant)
        {
            lock (gate)
            {
                history.Add(new Dictionary<string, string> { { "role", "user" }, { "content", user } });
                history.Add(new Dictionary<string, string> { { "role", "assistant" }, { "content", assistant } });
                while (history.Count > MaxHistoryTurns * 2) history.RemoveRange(0, 2);
            }
        }

        private static string ExtractContent(string raw, JavaScriptSerializer json)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 65536) return null;
            var obj = json.Deserialize<Dictionary<string, object>>(raw);
            object messageObj, contentObj;
            if (obj == null || !obj.TryGetValue("message", out messageObj)) return null;
            var message = messageObj as Dictionary<string, object>;
            if (message == null || !message.TryGetValue("content", out contentObj)) return null;
            return contentObj as string;
        }

        internal static BrainDecision ParseDecision(string raw, JavaScriptSerializer json = null)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var trimmed = StripCodeFences(raw).Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) && trimmed.EndsWith("}", StringComparison.Ordinal))
            {
                var proposal = TryParseProposal(trimmed, json ?? new JavaScriptSerializer { MaxJsonLength = 8192, RecursionLimit = 4 });
                return proposal != null ? new BrainDecision(null, proposal) : null;
            }
            var spoken = CleanForSpeech(trimmed);
            return spoken.Length == 0 ? null : new BrainDecision(spoken);
        }

        private static BrainToolProposal TryParseProposal(string text, JavaScriptSerializer json)
        {
            Dictionary<string, object> data;
            try { data = json.Deserialize<Dictionary<string, object>>(text); }
            catch (Exception) { return null; }
            object toolObj;
            if (data == null || !data.TryGetValue("tool", out toolObj) || !(toolObj is string)) return null;
            var tool = ((string)toolObj).Trim().ToLowerInvariant();
            object target;
            if (tool != "switch_app" || !data.TryGetValue("target", out target) || !(target is string)) return null;
            var name = ((string)target).Trim();
            return name.Length > 0 && name.Length <= 80 ? new BrainToolProposal { Tool = tool, Target = name } : null;
        }

        internal static bool WantsWindowFocus(string text)
        {
            return Regex.IsMatch(text ?? "", @"\A(?:(?:yo|hey|please|okay)[ ,]+)*(?:(?:could|can|would) you )?(?:please )?(?:put|bring|focus|switch|show|pull up|take me to)\b",
                RegexOptions.IgnoreCase);
        }

        private static string SafeAppLabel(string label)
        {
            var clean = Regex.Replace(label ?? "", @"[^\p{L}\p{N} .+#&-]+", "").Trim();
            return clean.Length > 0 && clean.Length <= 40 ? clean : null;
        }

        private static string StripCodeFences(string text)
        {
            var cleaned = Regex.Replace(text ?? "", @"\A```(?:json)?\s*", "", RegexOptions.IgnoreCase);
            return Regex.Replace(cleaned, @"\s*```\z", "");
        }

        internal static string CleanForSpeech(string text)
        {
            var s = text ?? "";
            s = Regex.Replace(s, @"```[\s\S]*?```", " ");
            s = Regex.Replace(s, @"[`*_#~]+", "");
            s = Regex.Replace(s, @"(?m)^\s*[-•]\s+", "");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length <= 380) return s;
            var cut = s.LastIndexOfAny(new[] { '.', '!', '?' }, 379, 260);
            if (cut >= 0) return s.Substring(0, cut + 1);
            cut = s.LastIndexOf(' ', 379);
            return s.Substring(0, cut > 0 ? cut : 379) + ".";
        }

        public void Dispose() { client.Dispose(); }
    }
}
