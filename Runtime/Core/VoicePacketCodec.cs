using System;
using System.Collections.Generic;

namespace SyncVerse.Voice {
    /// <summary>
    /// Wire format of voice packets inside a view state payload (CONTRACT §2.12 "opaque payload").
    /// <code>
    /// payload  = u8 packetCount, packetCount × packet
    /// packet   = u8 version (1), u8 flags (bit0 EndOfSpeech), u8 codec, u16 firstSequence, u32 senderTimeMs,
    ///            u8 frameCount, frameCount × (u8 length, bytes)
    /// </code>
    /// Little-endian, written with <see cref="SyncVerseStream"/>. A packet of 2 frames at 16 kbps is about 92 bytes.
    /// </summary>
    public static class VoicePacketCodec {
        public const byte Version = 1;
        public const int MaxFrameBytes = 255;
        public const int MaxFramesPerPacket = 16;
        public const int MaxPacketsPerPayload = 32;
        /// <summary>Bytes of one packet before its frames.</summary>
        public const int PacketHeaderBytes = 10;

        const byte FlagEndOfSpeech = 1;

        public static void WritePacket (SyncVerseStream s, VoicePacket packet) {
            if (packet == null) throw new ArgumentNullException (nameof (packet));
            int count = packet.FrameCount;
            if (count > MaxFramesPerPacket) throw new ArgumentException ($"At most {MaxFramesPerPacket} frames per packet");
            s.Write (Version);
            s.Write ((byte) (packet.EndOfSpeech ? FlagEndOfSpeech : 0));
            s.Write (packet.Codec);
            s.Write (packet.FirstSequence);
            s.Write (packet.SenderTimeMs);
            s.Write ((byte) count);
            for (int i = 0; i < count; i++) {
                var frame = packet.Frames[i];
                int len = frame?.Length ?? 0;
                if (len == 0 || len > MaxFrameBytes) throw new ArgumentException ($"Frame {i} has {len} bytes (1..{MaxFrameBytes})");
                s.Write ((byte) len);
                s.WriteRaw (new ArraySegment<byte> (frame));
            }
        }

        /// <summary>Reads one packet. Throws on truncated data or an unknown version.</summary>
        public static VoicePacket ReadPacket (SyncVerseStream s) {
            byte version = s.ReadByte ();
            if (version != Version) throw new FormatException ($"Unknown voice packet version {version}");
            var packet = new VoicePacket ();
            byte flags = s.ReadByte ();
            packet.EndOfSpeech = (flags & FlagEndOfSpeech) != 0;
            packet.Codec = s.ReadByte ();
            packet.FirstSequence = s.ReadUInt16 ();
            packet.SenderTimeMs = s.ReadUInt32 ();
            int count = s.ReadByte ();
            if (count > MaxFramesPerPacket) throw new FormatException ($"Too many frames ({count})");
            var frames = new byte[count][];
            for (int i = 0; i < count; i++) {
                int len = s.ReadByte ();
                if (len == 0) throw new FormatException ("Empty voice frame");
                var seg = s.ReadRaw (len);
                var frame = new byte[len];
                Buffer.BlockCopy (seg.Array, seg.Offset, frame, 0, len);
                frames[i] = frame;
            }
            packet.Frames = frames;
            return packet;
        }

        /// <summary>Writes the view payload: a count then the packets. Writes nothing for an empty list.</summary>
        public static void WritePayload (SyncVerseStream s, IReadOnlyList<VoicePacket> packets) {
            int count = packets?.Count ?? 0;
            if (count == 0) return;
            if (count > MaxPacketsPerPayload) throw new ArgumentException ($"At most {MaxPacketsPerPayload} packets per payload");
            s.Write ((byte) count);
            for (int i = 0; i < count; i++) WritePacket (s, packets[i]);
        }

        /// <summary>Reads a view payload written by <see cref="WritePayload"/>; appends to <paramref name="into"/>.</summary>
        public static int ReadPayload (SyncVerseStream s, List<VoicePacket> into) {
            if (s.Remaining == 0) return 0;
            int count = s.ReadByte ();
            if (count > MaxPacketsPerPayload) throw new FormatException ($"Too many packets ({count})");
            for (int i = 0; i < count; i++) into.Add (ReadPacket (s));
            return count;
        }

        /// <summary>Encoded size of a packet in bytes (without the payload count byte).</summary>
        public static int SizeOf (VoicePacket packet) {
            int size = PacketHeaderBytes;
            for (int i = 0; i < packet.FrameCount; i++) size += 1 + packet.Frames[i].Length;
            return size;
        }
    }
}
