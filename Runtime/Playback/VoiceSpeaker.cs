using System;
using UnityEngine;

namespace SyncVerse.Voice {
    /// <summary>
    /// Plays one remote player's voice: jitter buffer → Opus decode (with loss concealment and in-band FEC) →
    /// resample → output. Desktop/mobile: an <see cref="AudioSource"/> whose spatialisation applies (a looping clip of
    /// ones multiplied by the decoded PCM in <c>OnAudioFilterRead</c>, so Unity's 3D panning and rolloff still work).
    /// WebGL: the browser player of <c>SyncVerseVoice.jslib</c>, positioned by a PannerNode.
    /// Created and owned by <see cref="SyncVerseVoice"/>; follows the player's avatar.
    /// </summary>
    [AddComponentMenu ("")]
    public sealed class VoiceSpeaker : MonoBehaviour {
        public ushort PlayerId { get; private set; }
        /// <summary>The transform this speaker sits on (the player's avatar), or null.</summary>
        public Transform Target;
        public Vector3 Offset = new Vector3 (0f, 1.6f, 0f);
        public float Volume = 1f;
        public bool Muted;
        /// <summary>True while frames are being played (with a short tail).</summary>
        public bool IsSpeaking => speakingUntil > Time.unscaledTime;
        public JitterBuffer Jitter { get; private set; }

        VoiceSettings settings;
        IVoiceDecoder decoder;
        LinearResampler resampler;
        PcmRingBuffer output;
        float[] decoded;
        float[] resampled;
        float[] filterScratch = new float[4096];
        int outputRate;
        float speakingUntil;
        bool webgl;
        AudioSource source;

        internal void Init (ushort playerId, VoiceSettings voiceSettings, IVoiceCodecFactory codecs, AudioSettingsSnapshot audio) {
            PlayerId = playerId;
            settings = voiceSettings;
            Jitter = new JitterBuffer (settings.JitterPrebufferFrames, settings.JitterMaxFrames);
            webgl = WebGLVoiceBridge.IsAvailable;
            outputRate = webgl ? WebGLVoiceBridge.SampleRate : AudioSettings.outputSampleRate;
            int decodeRate = ConcentusCodecFactory.IsOpusRate (outputRate) ? outputRate : 48000;
            decoder = codecs.CreateDecoder (settings, decodeRate);
            resampler = new LinearResampler (decodeRate, outputRate);
            decoded = new float[decoder.FrameSamples];
            resampled = new float[resampler.MaxOutput (decoder.FrameSamples)];
            output = new PcmRingBuffer (outputRate); // 1 s cap
            if (webgl) {
                WebGLVoiceBridge.OutCreate (PlayerId);
            } else {
                source = gameObject.AddComponent<AudioSource> ();
                source.playOnAwake = false;
                source.loop = true;
                var ones = new float[outputRate];
                for (int i = 0; i < ones.Length; i++) ones[i] = 1f;
                var clip = AudioClip.Create ("SyncVerseVoice-" + playerId, outputRate, 1, outputRate, false);
                clip.SetData (ones, 0);
                source.clip = clip;
                source.Play ();
            }
            ApplyAudio (audio);
        }

        /// <summary>Spatial settings from the manager; call again after changing them.</summary>
        internal void ApplyAudio (AudioSettingsSnapshot audio) {
            if (webgl) {
                WebGLVoiceBridge.OutSetParams (PlayerId, Muted ? 0f : Volume, audio.SpatialBlend, audio.MinDistance, audio.MaxDistance);
                return;
            }
            if (source == null) return;
            source.spatialBlend = audio.SpatialBlend;
            source.minDistance = audio.MinDistance;
            source.maxDistance = audio.MaxDistance;
            source.rolloffMode = audio.Rolloff;
            source.dopplerLevel = 0f;
            source.volume = Muted ? 0f : Volume;
            if (audio.Mixer != null) source.outputAudioMixerGroup = audio.Mixer;
        }

        internal void Receive (VoicePacket packet) {
            if (Muted || packet.Codec != settings.CodecId) return;
            int n = packet.FrameCount;
            for (int i = 0; i < n; i++) {
                ushort seq = unchecked ((ushort) (packet.FirstSequence + i));
                Jitter.Push (seq, packet.Frames[i], packet.EndOfSpeech && i == n - 1);
            }
        }

        void Update () {
            if (decoder == null) return;
            // Keep about three frames (plus one Update's worth) ready ahead of the audio thread.
            int frameOut = outputRate * settings.FrameMs / 1000;
            int target = frameOut * 3 + (int) (outputRate * Mathf.Min (Time.unscaledDeltaTime, 0.1f));
            int guard = 0;
            while (Buffered () < target && guard++ < 10) {
                var result = Jitter.Pop (out var frame);
                int samples;
                if (result == JitterResult.Empty) break;
                if (result == JitterResult.Frame) {
                    samples = decoder.Decode (frame, 0, frame.Length, decoded, 0);
                } else if (settings.InbandFec && Jitter.TryPeek (Jitter.NextSequence, out var nextFrame)) {
                    samples = decoder.Decode (nextFrame, 0, nextFrame.Length, decoded, 0, true);
                } else {
                    samples = decoder.Decode (null, 0, 0, decoded, 0);
                }
                if (samples <= 0) continue;
                int m = resampler.Process (decoded, 0, samples, resampled, 0);
                if (webgl) WebGLVoiceBridge.OutPush (PlayerId, resampled, 0, m);
                else output.Write (resampled, 0, m);
                speakingUntil = Time.unscaledTime + 0.25f;
            }
        }

        int Buffered () {
            return webgl ? WebGLVoiceBridge.OutBuffered (PlayerId) : output.Count;
        }

        void LateUpdate () {
            if (Target != null) transform.position = Target.position + Target.rotation * Offset;
            if (webgl) {
                var p = transform.position;
                WebGLVoiceBridge.OutSetPosition (PlayerId, p.x, p.y, p.z);
            }
        }

        // Audio thread. `data` already holds the clip of ones after Unity's spatialisation; multiply by our PCM.
        void OnAudioFilterRead (float[] data, int channels) {
            if (output == null) {
                Array.Clear (data, 0, data.Length);
                return;
            }
            int frames = data.Length / channels;
            if (filterScratch.Length < frames) filterScratch = new float[frames];
            int got = output.Read (filterScratch, 0, frames);
            for (int i = 0; i < frames; i++) {
                float s = i < got ? filterScratch[i] : 0f;
                int b = i * channels;
                for (int c = 0; c < channels; c++) data[b + c] *= s;
            }
        }

        void OnDestroy () {
            if (webgl) WebGLVoiceBridge.OutDestroy (PlayerId);
            decoder?.Dispose ();
            if (source != null && source.clip != null) Destroy (source.clip);
        }
    }

    /// <summary>Spatial audio settings handed from <see cref="SyncVerseVoice"/> to its speakers.</summary>
    public struct AudioSettingsSnapshot {
        public float SpatialBlend;
        public float MinDistance;
        public float MaxDistance;
        public AudioRolloffMode Rolloff;
        public UnityEngine.Audio.AudioMixerGroup Mixer;
    }
}
