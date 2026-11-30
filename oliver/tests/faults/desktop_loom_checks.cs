using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Oliver.Voice
{
    public static class DesktopLoomChecks
    {
        public static void Run()
        {
            CheckIntentRoutingAndFollowUps();
            CheckRegistrationAndSubprocessFaults();
        }

        private static void CheckIntentRoutingAndFollowUps()
        {
            string lastQuery = null;
            bool lastAutomations = false, lastMail = false;
            var bridge = new LoomVoiceStatus((query, automations, mail, stopping) =>
            {
                lastQuery = query;
                lastAutomations = automations;
                lastMail = mail;
                return "Mock Loom status.";
            });

            Expect(bridge, "Any emails from potential clients?", false, true, ref lastAutomations, ref lastMail);
            Expect(bridge, "Did I get client emails?", false, true, ref lastAutomations, ref lastMail);
            Expect(bridge, "Is Loom running?", true, false, ref lastAutomations, ref lastMail);
            Expect(bridge, "How is the mail desk doing?", true, false, ref lastAutomations, ref lastMail);
            Expect(bridge, "What automations are active?", true, false, ref lastAutomations, ref lastMail);
            Expect(bridge, "What failed?", true, false, ref lastAutomations, ref lastMail);
            Expect(bridge, "What is the latest progress?", true, false, ref lastAutomations, ref lastMail);
            Expect(bridge, "Check Loom progress and any client emails.", true, true, ref lastAutomations, ref lastMail);
            Expect(bridge, "Is anything queued?", true, false, ref lastAutomations, ref lastMail);

            bridge.Reset();
            if (bridge.Plan("Is anything queued?") != null || bridge.Plan("Open Notepad") != null)
                throw new InvalidOperationException("Loom follow-up state leaked across Reset or captured an app launch.");
            if (lastQuery == null) throw new InvalidOperationException("Loom query was not forwarded.");
        }

        private static void Expect(LoomVoiceStatus bridge, string text, bool wantAutomations, bool wantMail,
            ref bool gotAutomations, ref bool gotMail)
        {
            gotAutomations = false;
            gotMail = false;
            var reply = bridge.Plan(text);
            if (reply == null || reply.AfterSpeech == null)
                throw new InvalidOperationException("Loom question did not match: " + text);
            var spoken = reply.AfterSpeech(CancellationToken.None);
            if (spoken != "Mock Loom status." || gotAutomations != wantAutomations || gotMail != wantMail)
                throw new InvalidOperationException("Unexpected Loom routing for: " + text);
        }

        private static void CheckRegistrationAndSubprocessFaults()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "oliver-loom-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                // 1. Missing registration file.
                var missing = Path.Combine(tempRoot, "missing.json");
                var r1 = LoomVoiceStatus.ReadStatusFromConfig(missing, "Is Loom running?", true, false, 1500, CancellationToken.None);
                if (!r1.Contains("isn't connected"))
                    throw new InvalidOperationException("Missing config did not report disconnected state: " + r1);

                // 2. Malformed JSON.
                var malformed = Path.Combine(tempRoot, "malformed.json");
                File.WriteAllText(malformed, "{not-json", Encoding.UTF8);
                if (LoomVoiceStatus.ReadStatusFromConfig(malformed, "Is Loom running?", true, false, 1500, CancellationToken.None) !=
                    "I couldn't read Loom right now.")
                    throw new InvalidOperationException("Malformed config JSON was not rejected.");

                // 3. Script missing or outside a valid Loom checkout.
                var fakeLoom = Path.Combine(tempRoot, "fake-loom");
                Directory.CreateDirectory(Path.Combine(fakeLoom, "src"));
                var fakeScript = Path.Combine(fakeLoom, "src", "voice-readout.mjs");
                File.WriteAllText(fakeScript, "console.log('{}');", Encoding.UTF8);
                var nodeExe = FindNode();
                var untrustedCfg = Path.Combine(tempRoot, "untrusted.json");
                File.WriteAllText(untrustedCfg, "{\"Node\":\"" + Escape(nodeExe) + "\",\"Script\":\"" + Escape(fakeScript) + "\"}", Encoding.UTF8);
                if (!LoomVoiceStatus.ReadStatusFromConfig(untrustedCfg, "Is Loom running?", true, false, 1500, CancellationToken.None)
                    .Contains("couldn't find"))
                    throw new InvalidOperationException("Script outside valid Loom repo (no server.mjs/package.json) was accepted.");

                // Add required Loom markers to test subprocess malformed output, huge output, and timeout safely.
                File.WriteAllText(Path.Combine(fakeLoom, "package.json"), "{}", Encoding.UTF8);
                File.WriteAllText(Path.Combine(fakeLoom, "src", "server.mjs"), "// stub", Encoding.UTF8);

                // 4. Malformed stdout JSON from script.
                File.WriteAllText(fakeScript, "process.stdout.write('not-json\\n');", Encoding.UTF8);
                if (LoomVoiceStatus.ReadStatusFromConfig(untrustedCfg, "Is Loom running?", true, false, 2000, CancellationToken.None) !=
                    "I couldn't read Loom right now.")
                    throw new InvalidOperationException("Malformed readout response was accepted.");

                // 5. Huge stdout response (> 4096 bytes) rejected.
                File.WriteAllText(fakeScript, "process.stdout.write(JSON.stringify({v:1,text:'A'.repeat(5000)})+'\\n');", Encoding.UTF8);
                if (LoomVoiceStatus.ReadStatusFromConfig(untrustedCfg, "Is Loom running?", true, false, 2000, CancellationToken.None) !=
                    "I couldn't read Loom right now.")
                    throw new InvalidOperationException("Oversized readout response exceeded the 4 KB cap.");

                // 6. Subprocess hang / timeout killed cleanly.
                File.WriteAllText(fakeScript, "setTimeout(() => {}, 10000);", Encoding.UTF8);
                var watch = Stopwatch.StartNew();
                var timedOut = LoomVoiceStatus.ReadStatusFromConfig(untrustedCfg, "Is Loom running?", true, false, 350, CancellationToken.None);
                if (timedOut != "I couldn't read Loom right now." || watch.ElapsedMilliseconds > 2500)
                    throw new InvalidOperationException("Hung Loom readout was not bounded by timeout.");
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch (IOException) { }
            }
        }

        public static string ProbeLiveReadOnly()
        {
            var watch = Stopwatch.StartNew();
            var status = LoomVoiceStatus.ReadStatus("Is Loom running?", true, false, CancellationToken.None);
            var statusMs = watch.ElapsedMilliseconds;
            if (string.IsNullOrWhiteSpace(status) || status == "I couldn't read Loom right now." ||
                status.Contains("isn't connected") || status.Contains("couldn't find"))
                throw new InvalidOperationException("Live Loom automation status failed: " + status);

            watch.Restart();
            var mail = LoomVoiceStatus.ReadStatus("Did I get any client emails?", false, true, CancellationToken.None);
            var mailMs = watch.ElapsedMilliseconds;
            if (string.IsNullOrWhiteSpace(mail) || mail == "I couldn't read Loom right now.")
                throw new InvalidOperationException("Live Loom mail status failed.");

            // Log lengths and timing only; never log personal email subjects or sender names.
            return string.Format("PASS live read-only Loom probe (automation {0} chars in {1} ms; mail {2} chars in {3} ms).",
                status.Length, statusMs, mail.Length, mailMs);
        }

        private static string FindNode()
        {
            var standard = @"C:\Program Files\nodejs\node.exe";
            if (File.Exists(standard)) return standard;
            throw new InvalidOperationException("node.exe not found at expected path.");
        }

        private static string Escape(string value)
        {
            return value.Replace("\\", "\\\\");
        }
    }
}
