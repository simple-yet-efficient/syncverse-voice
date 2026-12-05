using System;

namespace SyncVerse.Voice {
    /// <summary>
    /// Fixed-size float FIFO. When full, the oldest samples are overwritten (latency stays bounded). Every method
    /// takes a lock, so one thread may write (main) while another reads (audio thread). Pure C#.
    /// </summary>
    public sealed class PcmRingBuffer {
        readonly float[] buffer;
        readonly object gate = new object ();
        int read;
        int count;

        public PcmRingBuffer (int capacity) {
            if (capacity <= 0) throw new ArgumentOutOfRangeException (nameof (capacity));
            buffer = new float[capacity];
        }

        public int Capacity => buffer.Length;
        public int Count { get { lock (gate) return count; } }
        /// <summary>Samples lost to overflow since construction.</summary>
        public long Overwritten { get; private set; }

        public void Write (float[] src, int offset, int length) {
            if (length <= 0) return;
            lock (gate) {
                if (length >= buffer.Length) {
                    // Keep only the newest Capacity samples.
                    Overwritten += count + length - buffer.Length;
                    Array.Copy (src, offset + length - buffer.Length, buffer, 0, buffer.Length);
                    read = 0;
                    count = buffer.Length;
                    return;
                }
                int overflow = count + length - buffer.Length;
                if (overflow > 0) {
                    read = (read + overflow) % buffer.Length;
                    count -= overflow;
                    Overwritten += overflow;
                }
                int write = (read + count) % buffer.Length;
                int first = Math.Min (length, buffer.Length - write);
                Array.Copy (src, offset, buffer, write, first);
                if (first < length) Array.Copy (src, offset + first, buffer, 0, length - first);
                count += length;
            }
        }

        /// <summary>Copies up to <paramref name="length"/> samples out; returns how many.</summary>
        public int Read (float[] dst, int offset, int length) {
            lock (gate) {
                int n = Math.Min (length, count);
                int first = Math.Min (n, buffer.Length - read);
                Array.Copy (buffer, read, dst, offset, first);
                if (first < n) Array.Copy (buffer, 0, dst, offset + first, n - first);
                read = (read + n) % buffer.Length;
                count -= n;
                return n;
            }
        }

        public void Clear () {
            lock (gate) {
                read = 0;
                count = 0;
            }
        }
    }
}
