using System;
using Concentus.Enums;
using Concentus.Structs;

namespace SyncVerse.Voice {
    /// <summary>
    /// Opus through Concentus 1.1.7 (pure managed C#, BSD-3-Clause, vendored in Runtime/Plugins/Concentus). Works on
    /// every platform Unity's scripting backend runs on, WebGL included, because nothing is native.
    /// If your project already ships Concentus, add the scripting define <c>SYNCVERSE_VOICE_NO_CONCENTUS</c> to
    /// disable the vendored DLL and keep yours (same 1.1.x API).
    /// </summary>
    public sealed class ConcentusCodecFactory : IVoiceCodecFactory {
        public IVoiceEncoder CreateEncoder (VoiceSettings settings) {
            return new ConcentusEncoder (settings);
        }

        public IVoiceDecoder CreateDecoder (VoiceSettings settings, int outputRate) {
            return new ConcentusDecoder (outputRate, settings.FrameMs);
        }

        public static bool IsOpusRate (int rate) {
            return rate == 8000 || rate == 12000 || rate == 16000 || rate == 24000 || rate == 48000;
        }
    }

    public sealed class ConcentusEncoder : IVoiceEncoder {
        readonly OpusEncoder encoder;

        public int SampleRate { get; }
        public int FrameSamples { get; }

        public ConcentusEncoder (VoiceSettings settings) {
            SampleRate = settings.SampleRate;
            if (!ConcentusCodecFactory.IsOpusRate (SampleRate)) throw new ArgumentException ($"Opus does not support {SampleRate} Hz");
            FrameSamples = SampleRate * settings.FrameMs / 1000;
            encoder = OpusEncoder.Create (SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            encoder.Bitrate = settings.Bitrate;
            encoder.Complexity = settings.Complexity;
            encoder.UseVBR = true;
            encoder.UseDTX = false; // we already stop sending in silence (VAD); DTX would make frames irregular.
            encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
            encoder.UseInbandFEC = settings.InbandFec;
            encoder.PacketLossPercent = settings.ExpectedPacketLossPercent;
        }

        public int Encode (float[] pcm, int offset, byte[] output, int outOffset, int maxBytes) {
            try {
                return encoder.Encode (pcm, offset, FrameSamples, output, outOffset, maxBytes);
            } catch (Exception) {
                return -1;
            }
        }

        public void Dispose () { }
    }

    public sealed class ConcentusDecoder : IVoiceDecoder {
        readonly OpusDecoder decoder;

        public int SampleRate { get; }
        public int FrameSamples { get; }

        public ConcentusDecoder (int sampleRate, int frameMs) {
            if (!ConcentusCodecFactory.IsOpusRate (sampleRate)) throw new ArgumentException ($"Opus does not decode to {sampleRate} Hz");
            SampleRate = sampleRate;
            FrameSamples = sampleRate * frameMs / 1000;
            decoder = OpusDecoder.Create (sampleRate, 1);
        }

        public int Decode (byte[] data, int offset, int length, float[] pcm, int pcmOffset, bool fec = false) {
            try {
                if (data == null || length == 0) return decoder.Decode (null, 0, 0, pcm, pcmOffset, FrameSamples, false);
                return decoder.Decode (data, offset, length, pcm, pcmOffset, FrameSamples, fec);
            } catch (Exception) {
                // Corrupt frame: conceal instead.
                Array.Clear (pcm, pcmOffset, FrameSamples);
                return FrameSamples;
            }
        }

        public void Reset () {
            decoder.ResetState ();
        }

        public void Dispose () { }
    }
}
