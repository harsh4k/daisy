using System;
using System.Threading;

namespace Oliver.Voice
{
    public interface IDesktopSpeech : IDisposable
    {
        void OpenMicrophone(bool automatic = true);
        void CloseInput();
        bool HeardWake(CancellationToken stopping);
        string ReadRequest(CancellationToken stopping);
    }

    internal sealed class VoiceMicrophone : IDisposable
    {
        private readonly Mutex mutex = new Mutex(false, @"Local\Oliver.WindowsVoice");

        public static VoiceMicrophone Acquire()
        {
            var lease = new VoiceMicrophone();
            try
            {
                if (lease.mutex.WaitOne(0)) return lease;
            }
            catch (AbandonedMutexException) { return lease; }
            lease.mutex.Dispose();
            throw new InvalidOperationException("Another Oliver voice session is already running.");
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
