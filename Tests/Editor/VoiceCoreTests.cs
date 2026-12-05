using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace SyncVerse.Voice.Tests {
    public class VoicePacketCodecTests {
        static VoicePacket Sample (ushort seq, int frames, bool end = false) {
            var list = new byte[frames][];
            for (int i = 0; i < frames; i++) {
                list[i] = new byte[10 + i];
                for (int b = 0; b < list[i].Length; b++) list[i][b] = (byte) (seq + i * 7 + b);
            }
            return new VoicePacket { FirstSequence = seq, SenderTimeMs = 123456789u, EndOfSpeech = end, Frames = list };
        }

        [Test]
        public void PacketRoundTrips () {
            var p = Sample (65534, 3, end: true);
            var w = new SyncVerseStream ();
            VoicePacketCodec.WritePacket (w, p);
            Assert.AreEqual (VoicePacketCodec.SizeOf (p), w.Position);
            var r = new SyncVerseStream (w.ToArraySegment ());
            var q = VoicePacketCodec.ReadPacket (r);
            Assert.AreEqual (0, r.Remaining);
            Assert.AreEqual (p.FirstSequence, q.FirstSequence);
            Assert.AreEqual (p.SenderTimeMs, q.SenderTimeMs);
            Assert.IsTrue (q.EndOfSpeech);
            Assert.AreEqual (VoiceCodecId.Opus16kMono20ms, q.Codec);
            Assert.AreEqual (3, q.FrameCount);
            for (int i = 0; i < 3; i++) CollectionAssert.AreEqual (p.Frames[i], q.Frames[i]);
        }

        [Test]
        public void HeaderLayoutIsStable () {
            var p = new VoicePacket { FirstSequence = 0x0201, SenderTimeMs = 0x06050403, EndOfSpeech = true, Frames = new[] { new byte[] { 0xAA, 0xBB } } };
            var w = new SyncVerseStream ();
            VoicePacketCodec.WritePacket (w, p);
            CollectionAssert.AreEqual (new byte[] { 1, 1, 1, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 1, 2, 0xAA, 0xBB }, w.ToArray ());
        }

        [Test]
        public void PayloadRoundTripsSeveralPackets () {
            var w = new SyncVerseStream ();
            VoicePacketCodec.WritePayload (w, new List<VoicePacket> { Sample (1, 2), Sample (3, 2, true) });
            var got = new List<VoicePacket> ();
            Assert.AreEqual (2, VoicePacketCodec.ReadPayload (new SyncVerseStream (w.ToArraySegment ()), got));
            Assert.AreEqual (3, got[1].FirstSequence);
            Assert.IsTrue (got[1].EndOfSpeech);
            Assert.IsFalse (got[0].EndOfSpeech);
        }

        [Test]
        public void EmptyPayloadWritesNothing () {
            var w = new SyncVerseStream ();
            VoicePacketCodec.WritePayload (w, new List<VoicePacket> ());
            Assert.AreEqual (0, w.Position);
            Assert.AreEqual (0, VoicePacketCodec.ReadPayload (new SyncVerseStream (w.ToArraySegment ()), new List<VoicePacket> ()));
        }

        [Test]
        public void TruncatedPacketThrows () {
            var w = new SyncVerseStream ();
            VoicePacketCodec.WritePacket (w, Sample (9, 2));
            var bytes = w.ToArray ();
            var cut = new ArraySegment<byte> (bytes, 0, bytes.Length - 3);
            Assert.That (() => VoicePacketCodec.ReadPacket (new SyncVerseStream (cut)), Throws.Exception);
        }

        [Test]
        public void UnknownVersionThrows () {
            var r = new SyncVerseStream (new ArraySegment<byte> (new byte[] { 9, 0, 1, 0, 0, 0, 0, 0, 0, 0 }));
            Assert.Throws<FormatException> (() => VoicePacketCodec.ReadPacket (r));
        }

        [Test]
        public void OversizedFrameIsRejectedOnWrite () {
            var p = new VoicePacket { Frames = new[] { new byte[256] } };
            Assert.Throws<ArgumentException> (() => VoicePacketCodec.WritePacket (new SyncVerseStream (), p));
        }
    }

    public class JitterBufferTests {
        static byte[] F (int n) { return new[] { (byte) n }; }

        static List<string> Drain (JitterBuffer jb, int ticks) {
            var log = new List<string> ();
            for (int i = 0; i < ticks; i++) {
                var r = jb.Pop (out var data);
                log.Add (r == JitterResult.Frame ? data[0].ToString () : r == JitterResult.Lost ? "L" : "-");
            }
            return log;
        }

        [Test]
        public void WaitsForPrebufferThenPlaysInOrder () {
            var jb = new JitterBuffer (prebuffer: 3);
            jb.Push (11, F (11));
            jb.Push (10, F (10));
            Assert.AreEqual (JitterResult.Empty, jb.Pop (out _));
            jb.Push (12, F (12));
            CollectionAssert.AreEqual (new[] { "10", "11", "12", "-" }, Drain (jb, 4));
            Assert.AreEqual (1, jb.Underruns);
        }

        [Test]
        public void ReordersOutOfOrderArrivals () {
            var jb = new JitterBuffer (prebuffer: 2);
            foreach (var s in new[] { 3, 1, 2, 5, 4 }) jb.Push ((ushort) s, F (s));
            CollectionAssert.AreEqual (new[] { "1", "2", "3", "4", "5" }, Drain (jb, 5));
        }

        [Test]
        public void GapIsReportedAsLost () {
            var jb = new JitterBuffer (prebuffer: 2);
            jb.Push (1, F (1));
            jb.Push (3, F (3));
            jb.Push (4, F (4));
            CollectionAssert.AreEqual (new[] { "1", "L", "3", "4" }, Drain (jb, 4));
            Assert.AreEqual (1, jb.LostFrames);
        }

        [Test]
        public void FecPeekSeesFrameAfterLoss () {
            var jb = new JitterBuffer (prebuffer: 2);
            jb.Push (1, F (1));
            jb.Push (3, F (3));
            jb.Pop (out _);
            Assert.AreEqual (JitterResult.Lost, jb.Pop (out _));
            Assert.IsTrue (jb.TryPeek (jb.NextSequence, out var next));
            Assert.AreEqual (3, next[0]);
        }

        [Test]
        public void LateAndDuplicateFramesAreDropped () {
            var jb = new JitterBuffer (prebuffer: 1);
            jb.Push (5, F (5));
            jb.Push (5, F (5));
            Assert.AreEqual (1, jb.Duplicates);
            jb.Pop (out _);
            jb.Push (4, F (4));
            Assert.AreEqual (1, jb.Late);
            Assert.AreEqual (0, jb.Buffered);
        }

        [Test]
        public void SequenceWrapsAround () {
            var jb = new JitterBuffer (prebuffer: 3);
            jb.Push (65534, F (1));
            jb.Push (65535, F (2));
            jb.Push (0, F (3));
            jb.Push (1, F (4));
            CollectionAssert.AreEqual (new[] { "1", "2", "3", "4" }, Drain (jb, 4));
        }

        [Test]
        public void EndOfSpeechStartsPlaybackEarlyAndGoesIdle () {
            var jb = new JitterBuffer (prebuffer: 3);
            jb.Push (7, F (7), endOfSpeech: true); // a one-frame spurt must not wait for the prebuffer
            CollectionAssert.AreEqual (new[] { "7", "-" }, Drain (jb, 2));
            Assert.IsFalse (jb.IsPlaying);
            Assert.AreEqual (0, jb.Underruns);
        }

        [Test]
        public void SkipsAheadWhenTooFarBehind () {
            var jb = new JitterBuffer (prebuffer: 2, maxLatencyFrames: 6);
            jb.Push (0, F (0));
            jb.Push (1, F (1));
            jb.Pop (out _); // playing, next = 1
            jb.Push (20, F (20)); // 19 frames ahead of the playout point
            Assert.Greater (jb.Skipped, 0);
            var log = Drain (jb, 3);
            CollectionAssert.Contains (log, "20");
            Assert.LessOrEqual (log.FindAll (x => x == "L").Count, 2);
        }

        [Test]
        public void LongGapJumpsInsteadOfConcealingForever () {
            var jb = new JitterBuffer (prebuffer: 2, maxLatencyFrames: 30);
            jb.Push (1, F (1));
            jb.Push (2, F (2));
            Drain (jb, 2);
            jb.Push (12, F (12));
            jb.Push (13, F (13));
            var log = Drain (jb, 3);
            CollectionAssert.AreEqual (new[] { "12", "13", "-" }, log);
        }

        [Test]
        public void SeqDiffHandlesWrap () {
            Assert.AreEqual (1, JitterBuffer.SeqDiff (0, 65535));
            Assert.AreEqual (-1, JitterBuffer.SeqDiff (65535, 0));
            Assert.AreEqual (5, JitterBuffer.SeqDiff (10, 5));
        }
    }

    public class VoiceActivityDetectorTests {
        static float[] Tone (int n, float amplitude) {
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = amplitude * (float) Math.Sin (2 * Math.PI * 440 * i / 16000.0);
            return a;
        }

        [Test]
        public void SilenceIsInactive () {
            var vad = new VoiceActivityDetector ();
            Assert.IsFalse (vad.Process (new float[320], 0, 320));
            Assert.AreEqual (-100f, vad.LevelDb);
        }

        [Test]
        public void SpeechLevelOpensAndHangoverHolds () {
            var vad = new VoiceActivityDetector { ThresholdDb = -40f, HangoverFrames = 3, Adaptive = false };
            Assert.IsTrue (vad.Process (Tone (320, 0.3f), 0, 320));
            var quiet = Tone (320, 0.0005f);
            Assert.IsTrue (vad.Process (quiet, 0, 320));
            Assert.IsTrue (vad.Process (quiet, 0, 320));
            Assert.IsTrue (vad.Process (quiet, 0, 320));
            Assert.IsFalse (vad.Process (quiet, 0, 320));
        }

        [Test]
        public void AttackNeedsConsecutiveLoudFrames () {
            var vad = new VoiceActivityDetector { AttackFrames = 2, Adaptive = false };
            var loud = Tone (320, 0.3f);
            Assert.IsFalse (vad.Process (loud, 0, 320));
            Assert.IsTrue (vad.Process (loud, 0, 320));
        }

        [Test]
        public void RmsOfFullScaleSineIsAboutMinus3Db () {
            Assert.AreEqual (-3.01f, VoiceActivityDetector.RmsDb (Tone (16000, 1f), 0, 16000), 0.05f);
        }

        [Test]
        public void AdaptiveThresholdIgnoresSteadyNoise () {
            var vad = new VoiceActivityDetector { ThresholdDb = -50f, HangoverFrames = 0, Adaptive = true, AdaptiveMarginDb = 12f };
            var noise = Tone (320, 0.01f); // about -43 dBFS, above the fixed threshold
            for (int i = 0; i < 2000; i++) vad.Process (noise, 0, 320);
            // The floor has learned the noise, so the same level no longer counts as speech...
            Assert.IsFalse (vad.Process (noise, 0, 320));
            // ...but a voice 20 dB above it does.
            Assert.IsTrue (vad.Process (Tone (320, 0.1f), 0, 320));
        }
    }

    public class PcmRingBufferTests {
        static float[] Seq (int from, int n) {
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = from + i;
            return a;
        }

        [Test]
        public void WriteThenReadAcrossTheWrap () {
            var ring = new PcmRingBuffer (8);
            ring.Write (Seq (0, 6), 0, 6);
            var dst = new float[8];
            Assert.AreEqual (4, ring.Read (dst, 0, 4));
            ring.Write (Seq (6, 5), 0, 5); // wraps
            Assert.AreEqual (7, ring.Count);
            Assert.AreEqual (7, ring.Read (dst, 0, 8));
            CollectionAssert.AreEqual (Seq (4, 7), new ArraySegment<float> (dst, 0, 7));
        }

        [Test]
        public void OverflowDropsOldest () {
            var ring = new PcmRingBuffer (4);
            ring.Write (Seq (0, 3), 0, 3);
            ring.Write (Seq (3, 3), 0, 3);
            Assert.AreEqual (4, ring.Count);
            Assert.AreEqual (2, ring.Overwritten);
            var dst = new float[4];
            ring.Read (dst, 0, 4);
            CollectionAssert.AreEqual (Seq (2, 4), dst);
        }

        [Test]
        public void HugeWriteKeepsNewest () {
            var ring = new PcmRingBuffer (4);
            ring.Write (Seq (0, 10), 0, 10);
            var dst = new float[4];
            Assert.AreEqual (4, ring.Read (dst, 0, 4));
            CollectionAssert.AreEqual (Seq (6, 4), dst);
        }

        [Test]
        public void ReadFromEmptyReturnsZero () {
            Assert.AreEqual (0, new PcmRingBuffer (4).Read (new float[4], 0, 4));
        }
    }

    public class LinearResamplerTests {
        [Test]
        public void PassthroughCopies () {
            var r = new LinearResampler (16000, 16000);
            var dst = new float[3];
            Assert.AreEqual (3, r.Process (new[] { 1f, 2f, 3f }, 0, 3, dst, 0));
            CollectionAssert.AreEqual (new[] { 1f, 2f, 3f }, dst);
        }

        [TestCase (48000, 16000)]
        [TestCase (16000, 48000)]
        [TestCase (44100, 16000)]
        [TestCase (16000, 44100)]
        public void ChunkedOutputLengthTracksTheRatio (int from, int to) {
            var r = new LinearResampler (from, to);
            var input = new float[from / 100]; // 10 ms chunks
            var output = new float[r.MaxOutput (input.Length)];
            int total = 0;
            for (int i = 0; i < 100; i++) total += r.Process (input, 0, input.Length, output, 0); // 1 s
            Assert.AreEqual (to, total, 2);
        }

        [Test]
        public void ConstantSignalStaysConstantAcrossChunks () {
            var r = new LinearResampler (16000, 48000);
            var input = new float[160];
            for (int i = 0; i < input.Length; i++) input[i] = 0.5f;
            var output = new float[r.MaxOutput (160)];
            for (int c = 0; c < 5; c++) {
                int n = r.Process (input, 0, 160, output, 0);
                for (int i = 0; i < n; i++) Assert.AreEqual (0.5f, output[i], 1e-6f);
            }
        }

        [Test]
        public void RampIsInterpolated () {
            var r = new LinearResampler (8000, 16000);
            var output = new float[16];
            int n = r.Process (new[] { 0f, 1f, 2f, 3f }, 0, 4, output, 0);
            Assert.AreEqual (7, n);
            for (int i = 0; i < n; i++) Assert.AreEqual (i * 0.5f, output[i], 1e-5f);
        }
    }

    public class OpusRoundTripTests {
        [Test]
        public void SpeechBandToneSurvivesEncodeDecode () {
            var settings = new VoiceSettings ();
            settings.Validate ();
            var factory = new ConcentusCodecFactory ();
            var enc = factory.CreateEncoder (settings);
            var dec = factory.CreateDecoder (settings, 48000);
            Assert.AreEqual (320, enc.FrameSamples);
            Assert.AreEqual (960, dec.FrameSamples);
            var frame = new float[320];
            var packet = new byte[255];
            var pcm = new float[960];
            double energy = 0;
            int maxLen = 0;
            for (int f = 0; f < 25; f++) {
                for (int i = 0; i < 320; i++) frame[i] = 0.3f * (float) Math.Sin (2 * Math.PI * 300 * (f * 320 + i) / 16000.0);
                int len = enc.Encode (frame, 0, packet, 0, packet.Length);
                Assert.Greater (len, 0);
                maxLen = Math.Max (maxLen, len);
                Assert.AreEqual (960, dec.Decode (packet, 0, len, pcm, 0));
                if (f >= 5) for (int i = 0; i < 960; i++) energy += pcm[i] * pcm[i];
            }
            double rms = Math.Sqrt (energy / (20 * 960));
            Assert.Greater (rms, 0.1, "decoded tone should keep most of its energy (input RMS 0.21)");
            Assert.Less (maxLen, 120, "16 kbps × 20 ms is ~40 bytes; VBR peaks stay far below the 255-byte frame limit");
        }

        [Test]
        public void ConcealmentProducesAFrame () {
            var settings = new VoiceSettings ();
            var dec = new ConcentusCodecFactory ().CreateDecoder (settings, 16000);
            var pcm = new float[320];
            Assert.AreEqual (320, dec.Decode (null, 0, 0, pcm, 0));
        }

        [Test]
        public void SettingsValidateClampsToSafeValues () {
            var s = new VoiceSettings { SampleRate = 22050, Bitrate = 500000, FramesPerPacket = 9, Complexity = 42 };
            s.Validate ();
            Assert.AreEqual (16000, s.SampleRate);
            Assert.AreEqual (64000, s.Bitrate);
            Assert.AreEqual (4, s.FramesPerPacket);
            Assert.AreEqual (10, s.Complexity);
        }
    }
}
