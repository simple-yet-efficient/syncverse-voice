using System;

namespace SyncVerse.Voice {
    /// <summary>
    /// Energy-based voice activity detection with attack and hangover. Optionally adaptive: the threshold rises to
    /// <see cref="AdaptiveMarginDb"/> above a slowly tracked noise floor, so a noisy room does not hold the mic open.
    /// Pure C#, no engine calls.
    /// </summary>
    public sealed class VoiceActivityDetector {
        /// <summary>Speech threshold in dBFS (RMS). -40 suits a headset; -30 for laptop mics in noisy rooms.</summary>
        public float ThresholdDb = -40f;
        /// <summary>Consecutive loud frames needed to open (1 = immediate).</summary>
        public int AttackFrames = 1;
        /// <summary>Quiet frames to keep transmitting after speech (15 × 20 ms = 300 ms), so word endings are not clipped.</summary>
        public int HangoverFrames = 15;
        public bool Adaptive = true;
        public float AdaptiveMarginDb = 12f;

        /// <summary>RMS level of the last frame in dBFS (-100 for silence).</summary>
        public float LevelDb { get; private set; } = -100f;
        /// <summary>Estimated background noise in dBFS.</summary>
        public float NoiseFloorDb { get; private set; } = -60f;
        public bool IsActive { get; private set; }

        int loud;
        int quiet;

        public float EffectiveThresholdDb => Adaptive ? Math.Max (ThresholdDb, NoiseFloorDb + AdaptiveMarginDb) : ThresholdDb;

        public static float RmsDb (float[] samples, int offset, int count) {
            if (count <= 0) return -100f;
            double sum = 0;
            for (int i = 0; i < count; i++) {
                float v = samples[offset + i];
                sum += v * v;
            }
            double rms = Math.Sqrt (sum / count);
            if (rms < 1e-5) return -100f;
            return (float) (20.0 * Math.Log10 (rms));
        }

        /// <summary>Feeds one frame; returns whether it should be transmitted.</summary>
        public bool Process (float[] samples, int offset, int count) {
            float db = RmsDb (samples, offset, count);
            LevelDb = db;
            // Noise floor: falls fast; rises about 1 dB/s (at 50 frames/s) while quiet and 0.25 dB/s while "speaking",
            // so a steady noise that holds the gate open is learned within ~20 s and then stops counting as speech.
            if (db < NoiseFloorDb) NoiseFloorDb = NoiseFloorDb * 0.7f + db * 0.3f;
            else NoiseFloorDb += Math.Min (IsActive ? 0.005f : 0.02f, db - NoiseFloorDb);
            if (NoiseFloorDb < -90f) NoiseFloorDb = -90f;

            if (db >= EffectiveThresholdDb) {
                loud++;
                quiet = 0;
                if (loud >= Math.Max (1, AttackFrames)) IsActive = true;
            } else {
                loud = 0;
                if (IsActive && ++quiet > HangoverFrames) IsActive = false;
            }
            return IsActive;
        }

        public void Reset () {
            loud = 0;
            quiet = 0;
            IsActive = false;
            LevelDb = -100f;
        }
    }
}
