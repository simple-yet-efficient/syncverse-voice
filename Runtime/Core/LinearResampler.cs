using System;

namespace SyncVerse.Voice {
    /// <summary>
    /// Streaming linear-interpolation resampler for mono PCM. Good enough for speech between the mic rate, the Opus
    /// rate and the output rate (no anti-alias filter: downsampling 48 → 16 kHz folds content above 8 kHz, which
    /// Opus wideband drops anyway). Keeps its phase across calls, so chunk boundaries are seamless. Pure C#.
    /// </summary>
    public sealed class LinearResampler {
        public int InputRate { get; }
        public int OutputRate { get; }
        readonly double step;
        double position; // read position relative to the first sample of the current input chunk; -1..0 refers to `last`
        float last;
        bool primed;

        public LinearResampler (int inputRate, int outputRate) {
            if (inputRate <= 0 || outputRate <= 0) throw new ArgumentOutOfRangeException ();
            InputRate = inputRate;
            OutputRate = outputRate;
            step = (double) inputRate / outputRate;
        }

        public bool IsPassthrough => InputRate == OutputRate;

        /// <summary>Upper bound of output samples for <paramref name="inputCount"/> input samples.</summary>
        public int MaxOutput (int inputCount) {
            return (int) Math.Ceiling (inputCount / step) + 2;
        }

        /// <summary>Resamples a chunk; returns the number of samples written to <paramref name="output"/>.</summary>
        public int Process (float[] input, int inOffset, int inCount, float[] output, int outOffset) {
            if (inCount <= 0) return 0;
            if (IsPassthrough) {
                Array.Copy (input, inOffset, output, outOffset, inCount);
                return inCount;
            }
            if (!primed) {
                last = input[inOffset];
                position = 0;
                primed = true;
            }
            int written = 0;
            // Interpolate between sample floor(position) and the next one; index -1 is the last sample of the previous chunk.
            while (position < inCount - 1 + 1e-9) {
                int i = (int) Math.Floor (position);
                double frac = position - i;
                float a = i < 0 ? last : input[inOffset + i];
                float b = input[inOffset + Math.Min (i + 1, inCount - 1)];
                output[outOffset + written++] = (float) (a + (b - a) * frac);
                position += step;
            }
            last = input[inOffset + inCount - 1];
            position -= inCount;
            return written;
        }

        public void Reset () {
            primed = false;
            position = 0;
        }
    }
}
