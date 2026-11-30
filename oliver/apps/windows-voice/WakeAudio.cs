using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Oliver.Voice
{
    internal sealed class WakeAudio
    {
        private const int FrameBytes = InputEndpoint.FrameSamples * 2;
        private const int LeadingFrames = 10;
        private const int LiveLeadingFrames = 20;
        private const int TrailingFrames = 32;
        private const int AddressTrailingFrames = 16;
        private const int AddressNamePauseFrames = 40;
        private const int AddressContinuationFrames = 45;
        private const int CommandTrailingFrames = 15;
        private const int MaximumFrames = 180;
        private const int AddressFrames = 260;
        private const int CommandFrames = 360;
        private const double MinimumSpeechRms = 20;
        private const double MaxNoiseFloor = 350;
        private const double NoiseRatio = 1.9;
        private const double TargetSpeechRms = 1650;
        private const double LoudSpeechRms = 5200;
        private const double MaximumGain = 32;
        private readonly Queue<byte[]> leading = new Queue<byte[]>(LeadingFrames);
        private double noiseFloor = 28;
        private bool waitingForQuiet;
        private int quietFrames;
        private int measuredFrames;
        private double peak;
        private readonly LiveSpeechFrames live;
        private CapturedFrame pendingFrame;

        private sealed class CapturedFrame
        {
            internal byte[] Audio;
            internal bool Echo, Speech;
            internal long Timestamp;
        }

        public WakeAudio(LocalWakeVerifier model = null)
        {
            if (model != null) live = new LiveSpeechFrames(model);
        }

        public void Reset()
        {
            leading.Clear();
            pendingFrame = null;
            if (live != null) live.Reset();
            waitingForQuiet = false;
            quietFrames = 0;
            if (noiseFloor > 60) noiseFloor = 60;
        }

        public byte[] ReadUtterance(Stream microphone, CancellationToken stopping, bool addressed = false,
            Action onSpeech = null, Action<byte[], bool> onFrame = null)
        {
            int maxFrames = addressed ? AddressFrames : MaximumFrames;
            var audio = ReadCandidate(microphone, stopping, MinimumSpeechRms, NoiseRatio, maxFrames,
                onSpeech: onSpeech, addressed: addressed, onFrame: onFrame);
            if (audio == null) return null;
            if (!addressed && SpeechLevel(audio) > 300)
            {
                // Keep the original boundaries for normal-volume speech.
                using (var clip = new MemoryStream(audio, false))
                {
                    var normal = new WakeAudio().ReadCandidate(clip, stopping, 150, 2.8, maxFrames);
                    if (normal != null) audio = normal;
                }
            }
            return NormalizeSpeech(audio);
        }

        public byte[] ReadCommand(Stream microphone, CancellationToken stopping,
            Func<byte[], bool> isEcho = null, Action onSpeech = null, Action<byte[], bool> onFrame = null)
        {
            var audio = ReadCandidate(microphone, stopping, MinimumSpeechRms, NoiseRatio, CommandFrames,
                CommandTrailingFrames, isEcho, onSpeech, minVoicedFrames: 7, onFrame: onFrame);
            return audio == null ? null : NormalizeSpeech(audio, maxGain: 12);
        }

        private byte[] ReadCandidate(Stream microphone, CancellationToken stopping, double minimumRms, double noiseRatio,
            int maximumFrames = MaximumFrames, int trailingFrames = TrailingFrames,
            Func<byte[], bool> isEcho = null, Action onSpeech = null, bool addressed = false, int minVoicedFrames = 5,
            Action<byte[], bool> onFrame = null)
        {
            var frame = new byte[FrameBytes];
            var captured = microphone as ICapturedFrameSource;
            var automatic = microphone as AutomaticMicrophone;
            int voicedFrames = 0;
            int preRollFrames = 0;
            long previousCaptureTicks = 0;
            using (var audio = new MemoryStream())
            {
                while (true)
                {
                    stopping.ThrowIfCancellationRequested();
                    bool captureEcho = false;
                    long captureTicks = 0;
                    bool neuralSpeech = false;
                    var pending = pendingFrame;
                    pendingFrame = null;
                    if (pending != null)
                    {
                        frame = pending.Audio;
                        captureEcho = pending.Echo;
                        captureTicks = pending.Timestamp;
                        neuralSpeech = pending.Speech;
                    }
                    int read = pending != null ? frame.Length : live != null && captured != null
                        ? live.Read(captured, frame, stopping, out captureEcho, out captureTicks, out neuralSpeech)
                        : captured != null
                        ? captured.ReadCapturedFrame(frame, out captureEcho, out captureTicks)
                        : ReadExactFrame(microphone, frame);
                    if (read != frame.Length) return null;
                    int captureGapFrames = audio.Length / FrameBytes - preRollFrames - quietFrames >= AddressContinuationFrames
                        ? AddressTrailingFrames : AddressNamePauseFrames;
                    if (addressed && voicedFrames >= minVoicedFrames && previousCaptureTicks > 0 &&
                        captureTicks > previousCaptureTicks &&
                        VoiceTelemetry.ElapsedMilliseconds(previousCaptureTicks, captureTicks) >=
                            (captureGapFrames - Math.Min(captureGapFrames - 1, quietFrames) + 1) * 20)
                    {
                        // The backlog may shed quiet frames while decoding. Use elapsed capture time
                        // to split attempts, and keep the first frame of the next utterance.
                        pendingFrame = new CapturedFrame
                        {
                            Audio = frame, Echo = captureEcho, Speech = neuralSpeech, Timestamp = captureTicks,
                        };
                        VoiceTelemetry.Mark("utterance_boundary", "capture_gap");
                        return audio.ToArray();
                    }
                    previousCaptureTicks = captureTicks;
                    double level = Level(frame);
                    if (captured != null)
                    {
                        peak = Math.Max(peak, level);
                        if (++measuredFrames >= 250)
                        {
                            VoiceDiagnostics.Number("rms_peak", peak);
                            VoiceDiagnostics.Number("noise_floor", noiseFloor);
                            measuredFrames = 0;
                            peak = 0;
                        }
                    }
                    bool echo = captured != null && captured.HasLoopback ? captureEcho : isEcho != null && isEcho(frame);
                    if (echo) Array.Clear(frame, 0, frame.Length);
                    if (onFrame != null) onFrame(frame, echo);
                    // Once an addressed turn begins, retain the softer words after the wake name.
                    double threshold = addressed && audio.Length > 0
                        ? Math.Max(11, noiseFloor * 1.35) : Math.Max(minimumRms, noiseFloor * noiseRatio);
                    bool speaking = !echo && (live != null && captured != null ? neuralSpeech : level >= threshold);
                    if (speaking && automatic != null) automatic.HoldCurrentRoute();
                    quietFrames = speaking ? 0 : quietFrames + 1;
                    if (waitingForQuiet)
                    {
                        if (quietFrames >= Math.Min(trailingFrames, 15)) waitingForQuiet = false;
                        continue;
                    }
                    if (audio.Length == 0)
                    {
                        if (!speaking)
                        {
                            if (!echo) noiseFloor = Math.Min(MaxNoiseFloor, noiseFloor * .96 + level * .04);
                            int preRoll = live != null ? LiveLeadingFrames : LeadingFrames;
                            if (leading.Count >= preRoll) leading.Dequeue();
                            leading.Enqueue((byte[])frame.Clone());
                            continue;
                        }
                        preRollFrames = leading.Count;
                        foreach (var previous in leading) audio.Write(previous, 0, previous.Length);
                        leading.Clear();
                    }
                    audio.Write(frame, 0, frame.Length);
                    if (speaking && ++voicedFrames == 4 && onSpeech != null)
                    {
                        VoiceTelemetry.Mark("speech_detected", "detected_speech");
                        onSpeech();
                    }
                    // Give the short name a longer pause allowance than a full sentence.
                    var speechSpan = audio.Length / FrameBytes - preRollFrames - quietFrames;
                    int endSilence = trailingFrames;
                    if (addressed) endSilence = speechSpan >= AddressContinuationFrames
                        ? AddressTrailingFrames : AddressNamePauseFrames;
                    if (quietFrames >= endSilence)
                    {
                        if (voicedFrames >= minVoicedFrames)
                        {
                            VoiceTelemetry.RecordMilliseconds("utterance_tail_ms", endSilence * 20.0);
                            VoiceTelemetry.Mark("utterance_boundary", addressed ? "addressed" : "command");
                            return audio.ToArray();
                        }
                        audio.SetLength(0);
                        audio.Position = 0;
                        voicedFrames = 0;
                    }
                    else if (audio.Length >= maximumFrames * FrameBytes)
                    {
                        if (maximumFrames == CommandFrames || addressed)
                        {
                            VoiceTelemetry.Mark("utterance_boundary", addressed ? "max_addressed" : "max_command");
                            return audio.ToArray();
                        }
                        // Discard the rest of this non-addressed utterance so embedded speech cannot wake Oliver.
                        waitingForQuiet = true;
                        audio.SetLength(0);
                        audio.Position = 0;
                        voicedFrames = 0;
                    }
                }
            }
        }

        private static int ReadExactFrame(Stream microphone, byte[] frame)
        {
            int offset = 0;
            while (offset < frame.Length)
            {
                int count = microphone.Read(frame, offset, frame.Length - offset);
                if (count <= 0) return offset;
                offset += count;
            }
            return offset;
        }

        private static double SpeechLevel(byte[] audio)
        {
            double loudest = 0, next = 0;
            for (int offset = 0; offset < audio.Length; offset += FrameBytes)
            {
                var level = Level(audio, offset);
                if (level >= loudest) { next = loudest; loudest = level; }
                else next = Math.Max(next, level);
            }
            // A single click shouldn't set the gain for the whole utterance.
            return next;
        }

        private static byte[] NormalizeSpeech(byte[] audio, double maxGain = MaximumGain)
        {
            double level = SpeechLevel(audio);
            if (level == 0) return audio;
            double gain = 1;
            if (level < TargetSpeechRms) gain = Math.Min(maxGain, TargetSpeechRms / level);
            if (level > LoudSpeechRms) gain = LoudSpeechRms / level;
            long sum = 0;
            for (int index = 0; index < audio.Length; index += 2) sum += BitConverter.ToInt16(audio, index);
            int bias = (int)(sum / (audio.Length / 2));
            if (gain == 1 && bias == 0) return audio;
            for (int index = 0; index < audio.Length; index += 2)
            {
                var centered = BitConverter.ToInt16(audio, index) - bias;
                short sample = (short)Math.Max(-27000, Math.Min(27000, centered * gain));
                audio[index] = (byte)(sample & 255);
                audio[index + 1] = (byte)(sample >> 8);
            }
            return audio;
        }

        private static double Level(byte[] frame, int offset = 0)
        {
            long squares = 0;
            double sum = 0;
            for (int index = offset; index < offset + FrameBytes; index += 2)
            {
                int sample = BitConverter.ToInt16(frame, index);
                sum += sample;
                squares += sample * sample;
            }
            var mean = sum / InputEndpoint.FrameSamples;
            return Math.Sqrt(Math.Max(0, (double)squares / InputEndpoint.FrameSamples - mean * mean));
        }
    }
}
