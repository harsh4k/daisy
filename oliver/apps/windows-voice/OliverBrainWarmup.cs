using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Oliver.Voice
{
    internal sealed partial class LocalOllamaBrain
    {
        private int warming;

        internal void PrepareSession(CancellationToken stopping)
        {
            if (disabled || endpoint != DefaultOrigin + "/api/chat" ||
                Interlocked.CompareExchange(ref warming, 1, 0) != 0) return;
            Task.Run(async () =>
            {
                try
                {
                    var json = new JavaScriptSerializer();
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping))
                    {
                        deadline.CancelAfter(900);
                        var queue = await ReadStatus("http://127.0.0.1:4173/api/snapshot", json, deadline.Token);
                        var queued = queue["queuedRuns"] as ICollection;
                        if (queue["activeRun"] != null || queued == null || queued.Count > 0) return;
                        var status = await ReadStatus(DefaultOrigin + "/api/ps", json, deadline.Token);
                        var models = status["models"] as ICollection;
                        if (models == null || models.Count != 0) return;
                    }
                    var payload = json.Serialize(new { model = model, stream = false, keep_alive = "45s" });
                    using (var body = new StringContent(payload, Encoding.UTF8, "application/json"))
                    using (var response = await client.PostAsync(DefaultOrigin + "/api/generate", body, stopping))
                        response.EnsureSuccessStatusCode();
                }
                catch (OperationCanceledException) { }
                catch (Exception) { VoiceTelemetry.Mark("brain", "fallback"); }
                finally { Volatile.Write(ref warming, 0); }
            });
        }

        private async Task<Dictionary<string, object>> ReadStatus(string url, JavaScriptSerializer json,
            CancellationToken stopping)
        {
            using (var response = await client.GetAsync(url, stopping))
            {
                response.EnsureSuccessStatusCode();
                return json.Deserialize<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
            }
        }
    }
}
