using System;

namespace SyncVerse.Voice {
    public enum JitterResult {
        /// <summary>Nothing to play (idle, prebuffering, or underrun). Output silence.</summary>
        Empty,
        /// <summary>The next frame is here.</summary>
        Frame,
        /// <summary>The next frame is missing but later ones arrived: run packet-loss concealment (or FEC from the next frame).</summary>
        Lost,
    }

    /// <summary>
    /// Reorders incoming frames by their u16 sequence number and hands them out one per playout tick. Starts playing
    /// once <see cref="Prebuffer"/> frames are queued (or a talk spurt ended early), reports gaps as <see cref="JitterResult.Lost"/>,
    /// drops late and duplicate frames, and jumps ahead when the sender is too far in front (burst after a stall).
    /// Single-threaded; allocation-free after construction. Pure C#, no engine calls.
    /// </summary>
    public sealed class JitterBuffer {
        const int Slots = 64;
        const int Mask = Slots - 1;

        struct Slot {
            public bool Has;
            public ushort Seq;
            public byte[] Data;
        }

        readonly Slot[] slots = new Slot[Slots];
        int buffered;
        bool playing;
        ushort next;
        bool endPending;
        ushort endSeq;

        /// <summary>Frames to collect before playback starts. 3 × 20 ms = 60 ms of jitter tolerance.</summary>
        public int Prebuffer { get; }
        /// <summary>When the newest frame is this far ahead of the playout point, skip ahead to cut latency.</summary>
        public int MaxLatencyFrames { get; }

        public bool IsPlaying => playing;
        public int Buffered => buffered;
        public ushort NextSequence => next;

        public int Received { get; private set; }
        public int Late { get; private set; }
        public int Duplicates { get; private set; }
        public int LostFrames { get; private set; }
        public int Underruns { get; private set; }
        public int Skipped { get; private set; }

        public JitterBuffer (int prebuffer = 3, int maxLatencyFrames = 25) {
            if (prebuffer < 1) prebuffer = 1;
            if (maxLatencyFrames < prebuffer + 1) maxLatencyFrames = prebuffer + 1;
            if (maxLatencyFrames > Slots / 2) maxLatencyFrames = Slots / 2;
            Prebuffer = Math.Min (prebuffer, maxLatencyFrames - 1);
            MaxLatencyFrames = maxLatencyFrames;
        }

        /// <summary>Signed distance a - b on the u16 ring.</summary>
        public static int SeqDiff (ushort a, ushort b) {
            return (short) unchecked ((ushort) (a - b));
        }

        public void Push (ushort seq, byte[] data, bool endOfSpeech = false) {
            if (data == null) return;
            if (playing) {
                int d = SeqDiff (seq, next);
                if (d < 0) { Late++; return; }
                if (d >= MaxLatencyFrames) {
                    // Too far ahead: keep the newest Prebuffer frames' worth of latency and drop the rest.
                    ushort newNext = unchecked ((ushort) (seq - (Prebuffer - 1)));
                    DropBefore (newNext);
                    Skipped += SeqDiff (newNext, next);
                    next = newNext;
                }
            } else if (buffered > 0) {
                ushort lowest = Lowest ();
                if (Math.Abs (SeqDiff (seq, lowest)) >= Slots / 2) Reset (); // a new spurt far from the stale one
            }

            ref var slot = ref slots[seq & Mask];
            if (slot.Has) {
                if (slot.Seq == seq) { Duplicates++; return; }
                buffered--; // stale occupant from 64 frames ago
            }
            slot.Has = true;
            slot.Seq = seq;
            slot.Data = data;
            buffered++;
            Received++;
            if (endOfSpeech) { endPending = true; endSeq = seq; }
        }

        /// <summary>Called once per frame duration by the playout clock.</summary>
        public JitterResult Pop (out byte[] data) {
            data = null;
            if (!playing) {
                if (buffered == 0) return JitterResult.Empty;
                if (buffered < Prebuffer && !endPending) return JitterResult.Empty;
                playing = true;
                next = Lowest ();
            }
            if (buffered == 0) {
                playing = false;
                Underruns++;
                return JitterResult.Empty;
            }
            ref var slot = ref slots[next & Mask];
            if (slot.Has && slot.Seq == next) {
                data = slot.Data;
                slot.Has = false;
                slot.Data = null;
                buffered--;
                bool last = endPending && next == endSeq;
                next = unchecked ((ushort) (next + 1));
                if (last) {
                    playing = false;
                    endPending = false;
                }
                return JitterResult.Frame;
            }
            // Gap. If the next available frame is far away, jump to it instead of concealing for ages.
            ushort lowest = Lowest ();
            if (SeqDiff (lowest, next) > Prebuffer) {
                Skipped += SeqDiff (lowest, next);
                next = lowest;
                return Pop (out data);
            }
            LostFrames++;
            next = unchecked ((ushort) (next + 1));
            return JitterResult.Lost;
        }

        /// <summary>The frame that will be played next, if it is already here (used for Opus in-band FEC after a loss).</summary>
        public bool TryPeek (ushort seq, out byte[] data) {
            ref var slot = ref slots[seq & Mask];
            if (slot.Has && slot.Seq == seq) { data = slot.Data; return true; }
            data = null;
            return false;
        }

        public void Reset () {
            for (int i = 0; i < Slots; i++) slots[i] = default;
            buffered = 0;
            playing = false;
            endPending = false;
        }

        ushort Lowest () {
            bool found = false;
            ushort best = 0;
            for (int i = 0; i < Slots; i++) {
                if (!slots[i].Has) continue;
                if (!found || SeqDiff (slots[i].Seq, best) < 0) { best = slots[i].Seq; found = true; }
            }
            return best;
        }

        void DropBefore (ushort seq) {
            for (int i = 0; i < Slots; i++) {
                if (slots[i].Has && SeqDiff (slots[i].Seq, seq) < 0) {
                    slots[i] = default;
                    buffered--;
                }
            }
        }
    }
}
