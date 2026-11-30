using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Oliver.Voice
{
    public static partial class AutomaticMicChecks
    {
        public static int LiveCapture()
        {
            var enumerator = (IAudioDeviceEnumerator)new AudioDeviceEnumerator();
            IAudioDeviceCollection devices = null;
            try
            {
                enumerator.EnumAudioEndpoints(1, 1, out devices);
                uint count;
                devices.GetCount(out count);
                for (uint index = 0; index < count; index++)
                {
                    IAudioDevice device = null;
                    try
                    {
                        devices.Item(index, out device);
                        using (var endpoint = new InputEndpoint(device))
                            Console.WriteLine("Capture input {0}: speech mode {1}, Windows noise suppression {2}.",
                                index + 1, endpoint.SpeechMode, endpoint.NoiseSuppression);
                    }
                    catch (COMException)
                    {
                        Console.WriteLine("Capture input {0}: unavailable.", index + 1);
                    }
                    finally { if (device != null) Marshal.ReleaseComObject(device); }
                }
            }
            finally
            {
                if (devices != null) Marshal.ReleaseComObject(devices);
                Marshal.ReleaseComObject(enumerator);
            }
            using (var input = new AutomaticMicrophone())
            {
                if (input.ActiveInputs == 0) throw new InvalidOperationException("Windows exposed no usable capture inputs.");
                var frame = new byte[640];
                int received = 0;
                int peak = 0;
                while (received < 640 * 60)
                {
                    int count = input.Read(frame, 0, frame.Length);
                    if (count == 0) throw new InvalidOperationException("Live microphone stream ended.");
                    for (int i = 0; i + 1 < count; i += 2)
                        peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(frame, i)));
                    received += count;
                }
                if (peak == 0) throw new InvalidOperationException("The active microphone inputs returned only silence.");
                return input.ActiveInputs;
            }
        }

        public static void LiveRecognitionCancellation()
        {
            using (var listener = new WindowsListener())
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    listener.OpenMicrophone(automatic: attempt == 0);
                    using (var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(400)))
                    {
                        try
                        {
                            if (attempt == 0) listener.HeardWake(stopping.Token);
                            else listener.ReadRequest(stopping.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            if (!stopping.IsCancellationRequested) throw;
                        }
                        finally { listener.CloseInput(); }
                    }
                }
            }
        }

        public static void LiveCaptureKeepsBacklog()
        {
            using (var input = new AutomaticMicrophone())
            {
                if (input.ActiveInputs == 0) throw new InvalidOperationException("No input for the buffer test.");
                Thread.Sleep(800);
                var sample = new byte[InputEndpoint.FrameSamples * 2 * 32];
                var timer = Stopwatch.StartNew();
                if (input.Read(sample, 0, sample.Length) != sample.Length || timer.ElapsedMilliseconds > 250)
                    throw new InvalidOperationException("The receiver threw away new input during an 800 ms decoding pause.");
            }
        }
    }
}
