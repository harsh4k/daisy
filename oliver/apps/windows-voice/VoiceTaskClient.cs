using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Oliver.Voice
{
    internal sealed class VoiceTaskClient : IDisposable
    {
        private readonly HttpClient http;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 12 };

        public VoiceTaskClient(string origin, string credential)
        {
            Uri uri;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out uri) ||
                !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.Host == "127.0.0.1")) ||
                uri.Host.Length == 0 || uri.Port <= 0 || uri.AbsolutePath != "/" ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            {
                throw new ArgumentException("Use an HTTPS Oliver host origin or the local 127.0.0.1 development origin.");
            }
            var pieces = (credential ?? "").Trim().Split('.');
            Guid id;
            if (pieces.Length != 3 || !Guid.TryParseExact(pieces[0], "D", out id) ||
                !Guid.TryParseExact(pieces[1], "D", out id) ||
                !Regex.IsMatch(pieces[2], @"\A[0-9a-fA-F]{64}\z"))
            {
                throw new ArgumentException("Enter the full owner-client credential from your Oliver host.");
            }

            http = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
            })
            {
                BaseAddress = uri,
                Timeout = TimeSpan.FromSeconds(5),
                MaxResponseContentBufferSize = 65536,
            };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", string.Join(".", pieces));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        public Guid[] Executors(CancellationToken stopping)
        {
            var entries = Parse<string[]>(Send(HttpMethod.Get, "/v1/executors", null, stopping));
            if (entries == null || entries.Length > 50) throw UnexpectedReply();
            var ids = new Guid[entries.Length];
            for (var index = 0; index < ids.Length; index++)
            {
                if (!Guid.TryParseExact(entries[index], "D", out ids[index])) throw UnexpectedReply();
            }
            return ids;
        }

        public VoiceTask Submit(Guid requestId, Guid executorId, CancellationToken stopping)
        {
            var body = json.Serialize(new
            {
                request_id = requestId.ToString("D"),
                executor_id = executorId.ToString("D"),
                kind = "open_notepad",
            });
            return ReadTask(Send(HttpMethod.Post, "/v1/tasks", body, stopping));
        }

        public VoiceTask Status(Guid taskId, CancellationToken stopping)
        {
            var task = ReadTask(Send(HttpMethod.Get, "/v1/tasks/" + taskId, null, stopping));
            if (task.Id != taskId) throw UnexpectedReply();
            return task;
        }

        public VoiceTask SubmitClaude(Guid requestId, string prompt, CancellationToken stopping)
        {
            var body = json.Serialize(new { request_id = requestId, title = "Daisy voice request", prompt });
            return ReadRun(Send(HttpMethod.Post, "/v1/claude/runs", body, stopping));
        }

        public VoiceTask ClaudeStatus(Guid runId, CancellationToken stopping)
        {
            var run = ReadRun(Send(HttpMethod.Get, "/v1/claude/runs/" + runId, null, stopping));
            if (run.Id != runId) throw UnexpectedReply();
            return run;
        }

        private VoiceTask ReadRun(string reply)
        {
            var fields = Parse<Dictionary<string, object>>(reply);
            object id, state, output;
            Guid runId;
            if (fields == null || !fields.TryGetValue("run_id", out id) ||
                !Guid.TryParseExact(id as string, "D", out runId) ||
                !fields.TryGetValue("state", out state) || !(state is string))
            {
                throw UnexpectedReply();
            }
            fields.TryGetValue("output", out output);
            return new VoiceTask(runId, (string)state, output as string);
        }

        private VoiceTask ReadTask(string reply)
        {
            var fields = Parse<Dictionary<string, object>>(reply);
            object id, state, result;
            Guid taskId;
            if (fields == null || !fields.TryGetValue("task_id", out id) ||
                !Guid.TryParseExact(id as string, "D", out taskId) ||
                !fields.TryGetValue("state", out state) || !(state is string))
            {
                throw UnexpectedReply();
            }
            fields.TryGetValue("result", out result);
            return new VoiceTask(taskId, (string)state, result as string);
        }

        private T Parse<T>(string reply)
        {
            try { return json.Deserialize<T>(reply); }
            catch (ArgumentException) { throw UnexpectedReply(); }
            catch (InvalidOperationException) { throw UnexpectedReply(); }
        }

        private string Send(HttpMethod method, string path, string body, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            try
            {
                using (var request = new HttpRequestMessage(method, path))
                {
                    if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (var response = http.SendAsync(request, stopping).GetAwaiter().GetResult())
                    {
                        if (!response.IsSuccessStatusCode) throw StatusError((int)response.StatusCode, path);
                        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                }
            }
            catch (HttpRequestException)
            {
                throw new VoiceHostException("Could not reach the Oliver host.", true);
            }
            catch (OperationCanceledException)
            {
                stopping.ThrowIfCancellationRequested();
                throw new VoiceHostException("The Oliver host did not reply in time.", true);
            }
        }

        private static VoiceHostException StatusError(int status, string path)
        {
            switch (status)
            {
                case 400:
                case 409:
                case 413: return new VoiceHostException("The Oliver host rejected this request.", false);
                case 401:
                case 403: return new VoiceHostException("The Oliver host did not accept the owner-client credential.", false);
                case 422:
                    return new VoiceHostException(path.StartsWith("/v1/claude/", StringComparison.Ordinal)
                        ? "The Oliver host rejected this Claude prompt."
                        : "The Windows executor is no longer enrolled.", false);
                case 429: return new VoiceHostException("The Oliver host is busy. Try again in a moment.", false);
                default: return new VoiceHostException("The Oliver host returned HTTP " + status + ".", true);
            }
        }

        private static VoiceHostException UnexpectedReply()
        {
            return new VoiceHostException("The Oliver host returned an unexpected reply.", true);
        }

        public void Dispose() { http.Dispose(); }
    }

    internal sealed class VoiceTask
    {
        public readonly Guid Id;
        public readonly string State;
        public readonly string Result;

        public VoiceTask(Guid id, string state, string result)
        {
            Id = id;
            State = state;
            Result = result;
        }
    }

    internal sealed class VoiceHostException : Exception
    {
        public readonly bool Unconfirmed;

        public VoiceHostException(string message, bool unconfirmed) : base(message)
        {
            Unconfirmed = unconfirmed;
        }
    }
}
