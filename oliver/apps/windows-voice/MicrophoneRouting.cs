using System;

namespace Oliver.Voice
{
    internal sealed class MicrophoneSignal
    {
        private const double MinimumEnergy = 18 * 18;
        private double background;
        private int samples;

        public double Activity(double energy)
        {
            if (samples < 6)
            {
                if (samples >= 2 && energy >= Math.Max(MinimumEnergy * 4, background * 8))
                    return energy / Math.Max(MinimumEnergy, background);
                background += (energy - background) / ++samples;
                return 0;
            }

            bool voice = energy >= Math.Max(MinimumEnergy, background * 3);
            // Never train the background noise estimate upward on the user's speech.
            if (!voice) background += (energy - background) * (energy < background ? .1 : .02);
            return voice ? energy / Math.Max(MinimumEnergy, background) : 0;
        }
    }

    internal sealed class MicrophoneRouting
    {
        private const int HoldFrames = 14;
        private const int DefaultHoldFrames = 150;
        private int hold;
        private int defaultHold;

        public string PreferDefaultSpeech(string selected, string windowsDefault, double activity,
            double signalEnergy, string fallback)
        {
            // A connected jack can have a very low noise floor even with no headset.
            // Require an absolute signal as well as activity above that endpoint's own baseline.
            if (windowsDefault != null && activity > 0 && signalEnergy >= 80 * 80)
            {
                defaultHold = DefaultHoldFrames;
                return windowsDefault;
            }
            if (windowsDefault != null && string.Equals(selected, windowsDefault, StringComparison.OrdinalIgnoreCase)
                && defaultHold > 0)
            {
                defaultHold--;
                return windowsDefault;
            }
            defaultHold = 0;
            return fallback;
        }

        public string Select(string current, double currentActivity, string best, double bestActivity,
            string preferred, double preferredActivity)
        {
            if (current != null && currentActivity >= 0)
            {
                if (currentActivity > 0)
                {
                    hold = HoldFrames;
                    return current;
                }
                if (hold > 0)
                {
                    --hold;
                    return current;
                }
            }

            bool preferredHasSpeech = preferredActivity > 0;
            hold = preferredHasSpeech || bestActivity > 0 ? HoldFrames : 0;
            return preferredHasSpeech ? preferred : bestActivity > 0 ? best : preferred ?? best;
        }
    }
}
