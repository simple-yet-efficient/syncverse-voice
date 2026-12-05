using System;

namespace SyncVerse.Voice {
    /// <summary>Codec and packetisation settings. Every client in a room should use the same values.</summary>
    [Serializable]
    public sealed class VoiceSettings {
        /// <summary>Opus sample rate. 16 kHz (wideband) is plenty for speech and keeps encode cheap on WebGL.</summary>
        public int SampleRate = 16000;
        /// <summary>Opus frame length. 20 ms is the Opus sweet spot.</summary>
        public int FrameMs = 20;
        /// <summary>Frames per network packet. 2 × 20 ms = 25 packets/s per talker; 1 halves latency, doubles packet rate.</summary>
        public int FramesPerPacket = 2;
        /// <summary>Target bitrate in bits/s. 16000 is clear speech; 24000 for music-ish content.</summary>
        public int Bitrate = 16000;
        /// <summary>Encoder complexity 0..10. 5 is a good CPU/quality balance for managed Opus (and WebGL).</summary>
        public int Complexity = 5;
        /// <summary>Opus in-band FEC: lets the receiver rebuild a lost frame from the next one at a small bitrate cost.</summary>
        public bool InbandFec = true;
        public int ExpectedPacketLossPercent = 5;
        /// <summary>Frames the receiver buffers before it starts playing (latency vs smoothness). 3 × 20 ms = 60 ms.</summary>
        public int JitterPrebufferFrames = 3;
        /// <summary>When a speaker gets this far behind, skip ahead.</summary>
        public int JitterMaxFrames = 20;
        /// <summary>Packets older than this (by the shared server clock) are dropped as stale.</summary>
        public int StalePacketMs = 1000;

        public int FrameSamples => SampleRate * FrameMs / 1000;

        public byte CodecId => SampleRate == 48000 ? VoiceCodecId.Opus48kMono20ms : VoiceCodecId.Opus16kMono20ms;

        public void Validate () {
            if (SampleRate != 16000 && SampleRate != 48000) SampleRate = 16000;
            FrameMs = 20;
            if (FramesPerPacket < 1) FramesPerPacket = 1;
            if (FramesPerPacket > 4) FramesPerPacket = 4;
            if (Bitrate < 6000) Bitrate = 6000;
            if (Bitrate > 64000) Bitrate = 64000; // keeps a 20 ms frame under the 255-byte frame limit
            if (Complexity < 0) Complexity = 0;
            if (Complexity > 10) Complexity = 10;
            if (JitterPrebufferFrames < 1) JitterPrebufferFrames = 1;
            if (JitterMaxFrames < JitterPrebufferFrames + 2) JitterMaxFrames = JitterPrebufferFrames + 2;
        }
    }
}
