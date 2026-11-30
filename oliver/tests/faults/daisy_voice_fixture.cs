using System;
using System.Threading;

namespace Oliver.Voice
{
    public static class DaisyVoiceFixture
    {
        public static void Run(string origin, string token, string input, bool wake, bool localApps)
        {
            using (var speech = new ScriptedSpeech(input))
            using (var actions = new DesktopActions(origin, token, "", () => { }))
                new DesktopChannel(Console.In, Console.Out).Run(speech, wake, actions.Execute, null, localApps);
        }

        private sealed class ScriptedSpeech : IDesktopSpeech
        {
            private readonly string text;
            private bool woke;

            public ScriptedSpeech(string input) { text = input; }
            public void OpenMicrophone(bool automatic = true) { }
            public void CloseInput() { }
            public void Dispose() { }

            public bool HeardWake(CancellationToken stopping)
            {
                if (!woke)
                {
                    woke = true;
                    return true;
                }
                stopping.WaitHandle.WaitOne();
                stopping.ThrowIfCancellationRequested();
                return false;
            }

            public string ReadRequest(CancellationToken stopping)
            {
                if (stopping.WaitHandle.WaitOne(280)) stopping.ThrowIfCancellationRequested();
                return text;
            }
        }
    }
}
