using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed partial class LocalWakeVerifier
    {
        private void ScheduleIdleRelease()
        {
            sinceRequest.Restart();
            idleTimer.Change(IdleMilliseconds, Timeout.Infinite);
        }

        private bool EnsureProcess(CancellationToken stopping)
        {
            if (process != null && !process.HasExited) return true;
            CloseWorker();
            long bootStart = VoiceTelemetry.NowTicks();
            var launch = new ProcessStartInfo(python)
            {
                Arguments = "-B \"" + script + "\" \"" + model + "\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            if (VoiceDiagnostics.Enabled) launch.EnvironmentVariables["OLIVER_WORKER_METRICS"] = "1";
            process = Process.Start(launch);
            process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data == null || e.Data.Length > 48) return;
                var parts = e.Data.Split(' ');
                double value;
                if (parts.Length == 2 && (parts[0] == "no_speech_prob" || parts[0] == "avg_logprob") &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    VoiceDiagnostics.Number(parts[0], value);
            };
            process.BeginErrorReadLine();
            var ready = process.StandardOutput.ReadLineAsync();
            if (ready.Wait(5000, stopping) && ready.Result == "ready")
            {
                VoiceTelemetry.RecordSpan(detecting ? "vad_boot_ms" : "stt_model_boot_ms", bootStart);
                return true;
            }
            CloseWorker();
            return false;
        }

        private bool? Reset()
        {
            lock (gate) CloseWorker();
            return null;
        }

        private string ResetTranscript()
        {
            lock (gate) CloseWorker();
            return null;
        }

        private void ReleaseIdleWorker()
        {
            lock (gate)
            {
                if (disposed || process == null) return;
                var remaining = IdleMilliseconds - sinceRequest.ElapsedMilliseconds;
                if (remaining > 0) idleTimer.Change((int)remaining, Timeout.Infinite);
                else { CloseWorker(); VoiceTelemetry.Mark("worker_idle", detecting ? "vad" : "stt"); }
            }
        }

        private void CloseWorker()
        {
            if (process == null) return;
            try
            {
                // Closing stdin also shuts down Python when the venv launcher owns the process handle.
                try { process.StandardInput.Close(); }
                catch (IOException) { }
                if (!process.WaitForExit(300)) process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            finally { process.Dispose(); process = null; }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                idleTimer.Dispose();
                CloseWorker();
                if (detector != null) detector.Dispose();
            }
        }
    }
}
