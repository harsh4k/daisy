using System;
using System.Collections.Generic;
using System.Threading;

namespace Oliver.Voice
{
    public static class DesktopSystemChecks
    {
        public static void Run()
        {
            var system = new FakeSystem();
            long now = 0;
            var controls = new DesktopSystemControls(system, () => now);

            Expect(controls, "Could you lower the volume, please?", "Volume is 40 percent.");
            Expect(controls, "Turn the volume up by fifteen percent.", "Volume is 55 percent.");
            Expect(controls, "Set volume to half.", "Volume is 50 percent.");
            Expect(controls, "Mute the sound.", "Muting the volume.");
            Expect(controls, "Unmute the speakers.", "Volume is unmuted.");
            Expect(controls, "Make the screen brighter.", "Screen brightness is 95 percent.");
            Expect(controls, "Set the screen brightness to thirty five percent.", "Screen brightness is 35 percent.");
            Expect(controls, "Turn brightness down by 50%.", "Screen brightness is 0 percent.");
            Expect(controls, "Set volume to 101 percent.", "Choose a level from zero to one hundred percent.");
            system.BrightnessAvailable = false;
            Expect(controls, "Lower the brightness.", "Windows could not adjust this display's brightness.");
            Ignore(controls, "How do I restart this laptop?");
            Ignore(controls, "Restart Steam.");
            Ignore(controls, "Can you shut down my phone?");
            Ignore(controls, "Could you check the volume of mail this week?");

            Expect(controls, "Confirm shutdown.", "There is no matching power request to confirm.");
            Expect(controls, "Can you shut down my laptop?", "followed by shutdown");
            Expect(controls, "Confirm restart.", "There is no matching power request to confirm.");
            Expect(controls, "Confirm shutdown.", "There is no matching power request to confirm.");
            Expect(controls, "Restart the computer.", "followed by restart");
            Expect(controls, "Cancel the restart.", "Power request cancelled.");
            Expect(controls, "Confirm restart.", "There is no matching power request to confirm.");
            Expect(controls, "Turn off this computer.", "followed by shutdown");
            now += 16000;
            Expect(controls, "Confirm shutdown.", "There is no matching power request to confirm.");
            Expect(controls, "Restart Windows.", "followed by restart");
            Ignore(controls, "Open Brave.");
            Expect(controls, "Confirm restart.", "There is no matching power request to confirm.");
            Expect(controls, "Reboot my PC.", "followed by restart");
            controls.Reset();
            Expect(controls, "Confirm restart.", "There is no matching power request to confirm.");
            if (system.Power.Count != 0) throw new InvalidOperationException("A power request ran without confirmation.");

            Expect(controls, "Shut down my laptop.", "followed by shutdown");
            Expect(controls, "Restart instead.", "followed by restart");
            var plan = controls.Plan("Confirm restart.");
            if (system.Power.Count != 0 || plan == null || plan.AfterSpeech == null)
                throw new InvalidOperationException("Power execution was not deferred until after the acknowledgement.");
            plan.AfterSpeech(CancellationToken.None);
            plan.AfterSpeech(CancellationToken.None);
            Expect(controls, "Confirm restart.", "There is no matching power request to confirm.");
            Expect(controls, "Shut down.", "followed by shutdown");
            Expect(controls, "Confirm shutdown.", "Shutting down.");
            if (system.Power.Count != 2 || system.Power[0] != DesktopPowerAction.Restart ||
                system.Power[1] != DesktopPowerAction.Shutdown)
                throw new InvalidOperationException("Confirmed power action ran more than once or used the wrong operation.");
        }

        public static string Probe()
        {
            int? brightness = WindowsDesktopSystem.ReadBrightness();
            int? volume = WindowsDesktopSystem.ReadVolume();
            if (!brightness.HasValue || !volume.HasValue)
                throw new InvalidOperationException("Could not read both the current Windows display and the default output device.");
            return "PASS read-only Windows adapters report brightness " + brightness + " and volume " + volume + ".";
        }

        private static void Expect(DesktopSystemControls controls, string request, string expected)
        {
            var plan = controls.Plan(request);
            if (plan == null) throw new InvalidOperationException("System request did not resolve: " + request);
            var outcome = plan.AfterSpeech == null ? null : plan.AfterSpeech(CancellationToken.None);
            if (!(plan.Speech ?? "").Contains(expected) && !(outcome ?? "").Contains(expected))
                throw new InvalidOperationException("Unexpected system reply for " + request + ": " + plan.Speech + " " + outcome);
        }

        private static void Ignore(DesktopSystemControls controls, string request)
        {
            if (controls.Plan(request) != null)
                throw new InvalidOperationException("System request captured unrelated speech: " + request);
        }

        private sealed class FakeSystem : IDesktopSystem
        {
            public List<DesktopPowerAction> Power = new List<DesktopPowerAction>();
            public bool BrightnessAvailable = true;
            private int volume = 50, brightness = 85;

            public int? AdjustVolume(int level, bool relative, CancellationToken stopping)
            {
                return volume = WindowsDesktopSystem.Level(volume, level, relative);
            }

            public bool Mute(bool mute, CancellationToken stopping) { return true; }

            public int? AdjustBrightness(int level, bool relative, CancellationToken stopping)
            {
                if (!BrightnessAvailable) return null;
                return brightness = WindowsDesktopSystem.Level(brightness, level, relative);
            }

            public bool PowerOff(DesktopPowerAction action, CancellationToken stopping)
            {
                Power.Add(action);
                return true;
            }
        }
    }
}
