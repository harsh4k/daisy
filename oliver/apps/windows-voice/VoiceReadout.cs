using System;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;

namespace Oliver.Voice
{
    public static class VoiceReadout
    {
        public static bool Speak(string text, CancellationToken stopping, Stream waveOutput = null,
            int timeoutMilliseconds = 12000, bool softer = false)
        {
            stopping.ThrowIfCancellationRequested();
            try
            {
                using (var speaker = new SpeechSynthesizer())
                {
                    if (softer) ConfigureDesktopVoice(speaker);
                    if (waveOutput == null) speaker.SetOutputToDefaultAudioDevice();
                    else speaker.SetOutputToWaveStream(waveOutput);

                    var completed = new TaskCompletionSource<SpeakCompletedEventArgs>();
                    EventHandler<SpeakCompletedEventArgs> onCompleted = (sender, args) => completed.TrySetResult(args);
                    speaker.SpeakCompleted += onCompleted;
                    try
                    {
                        stopping.ThrowIfCancellationRequested();
                        speaker.SpeakAsync(text);
                        if (!completed.Task.Wait(timeoutMilliseconds, stopping)) return false;
                        var result = completed.Task.Result;
                        return !result.Cancelled && result.Error == null;
                    }
                    finally
                    {
                        speaker.SpeakCompleted -= onCompleted;
                        if (!completed.Task.IsCompleted) speaker.SpeakAsyncCancelAll();
                    }
                }
            }
            catch (Exception)
            {
                stopping.ThrowIfCancellationRequested();
                return false;
            }
        }

        private static void ConfigureDesktopVoice(SpeechSynthesizer speaker)
        {
            var preferred = Environment.GetEnvironmentVariable("OLIVER_DESKTOP_VOICE");
            var voices = speaker.GetInstalledVoices().Where(voice => voice.Enabled)
                .Select(voice => voice.VoiceInfo).ToArray();
            var selected = voices.FirstOrDefault(voice => string.Equals(voice.Name, preferred, StringComparison.OrdinalIgnoreCase))
                ?? voices.FirstOrDefault(voice => voice.Name == "Microsoft David Desktop")
                ?? voices.FirstOrDefault(voice => voice.Culture.TwoLetterISOLanguageName == "en")
                ?? voices.FirstOrDefault();
            if (selected != null) speaker.SelectVoice(selected.Name);
            speaker.Rate = -1;
            speaker.Volume = 60;
        }
    }
}
