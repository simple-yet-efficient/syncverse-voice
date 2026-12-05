using System;

namespace SyncVerse.Voice {
    /// <summary>Encodes fixed-size mono frames (float PCM, -1..1) into packets of at most 255 bytes.</summary>
    public interface IVoiceEncoder : IDisposable {
        int SampleRate { get; }
        int FrameSamples { get; }
        /// <summary>Returns the encoded length, or a value &lt;= 0 on error.</summary>
        int Encode (float[] pcm, int offset, byte[] output, int outOffset, int maxBytes);
    }

    /// <summary>Decodes frames into mono float PCM at <see cref="SampleRate"/>.</summary>
    public interface IVoiceDecoder : IDisposable {
        int SampleRate { get; }
        int FrameSamples { get; }
        /// <summary>Decodes one frame. <paramref name="data"/> null means the frame was lost: conceal it.
        /// <paramref name="fec"/> decodes the redundancy of the frame <i>after</i> a loss. Returns samples written.</summary>
        int Decode (byte[] data, int offset, int length, float[] pcm, int pcmOffset, bool fec = false);
        void Reset ();
    }

    /// <summary>Creates codec instances. Replace <see cref="SyncVerseVoice.CodecFactory"/> to plug in another Opus build.</summary>
    public interface IVoiceCodecFactory {
        IVoiceEncoder CreateEncoder (VoiceSettings settings);
        /// <summary><paramref name="outputRate"/> must be a rate the codec supports (Opus: 8/12/16/24/48 kHz).</summary>
        IVoiceDecoder CreateDecoder (VoiceSettings settings, int outputRate);
    }
}
