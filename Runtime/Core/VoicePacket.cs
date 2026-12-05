using System;

namespace SyncVerse.Voice {
    /// <summary>
    /// One network packet of voice: a run of consecutive Opus frames from one speaker. Frames are numbered by
    /// <see cref="FirstSequence"/> (u16, wraps), so receivers can reorder, detect loss and run concealment.
    /// </summary>
    public sealed class VoicePacket {
        /// <summary>Set on the last packet of a talk spurt; the receiver drains its jitter buffer and goes idle.</summary>
        public bool EndOfSpeech;
        /// <summary>Codec configuration id (<see cref="VoiceCodecId"/>). Receivers drop packets they cannot decode.</summary>
        public byte Codec = VoiceCodecId.Opus16kMono20ms;
        /// <summary>Sequence number of <c>Frames[0]</c>; frame i has <c>FirstSequence + i</c>.</summary>
        public ushort FirstSequence;
        /// <summary>Sender's <see cref="SyncVerseRoom.ServerTimeMs"/> when the packet was built, or 0 when unknown.</summary>
        public uint SenderTimeMs;
        /// <summary>Encoded frames, each 1..255 bytes.</summary>
        public byte[][] Frames = Array.Empty<byte[]> ();

        public int FrameCount => Frames?.Length ?? 0;

        public override string ToString () {
            return $"VoicePacket seq {FirstSequence} x{FrameCount}{(EndOfSpeech ? " end" : "")} t={SenderTimeMs}";
        }
    }

    /// <summary>Codec configuration ids carried in every packet. Values are wire contract.</summary>
    public static class VoiceCodecId {
        /// <summary>Opus, 16 kHz mono, 20 ms frames (320 samples). The only configuration in v0.1.</summary>
        public const byte Opus16kMono20ms = 1;
        /// <summary>Opus, 48 kHz mono, 20 ms frames (960 samples). Reserved.</summary>
        public const byte Opus48kMono20ms = 2;

        public static bool TryGetFormat (byte id, out int sampleRate, out int frameMs) {
            switch (id) {
                case Opus16kMono20ms: sampleRate = 16000; frameMs = 20; return true;
                case Opus48kMono20ms: sampleRate = 48000; frameMs = 20; return true;
            }
            sampleRate = 0;
            frameMs = 0;
            return false;
        }
    }
}
