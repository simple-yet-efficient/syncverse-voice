namespace SyncVerse.Voice {
    public enum MicrophoneState {
        Stopped,
        /// <summary>Waiting for the OS / browser permission prompt.</summary>
        Requesting,
        Running,
        /// <summary>Permission denied, no device, or the device failed. See <see cref="IMicrophoneSource.Error"/>.</summary>
        Failed,
    }

    /// <summary>A source of mono float PCM. Polled from the main thread once per frame.</summary>
    public interface IMicrophoneSource {
        MicrophoneState State { get; }
        /// <summary>Capture rate in Hz, valid while <see cref="State"/> is Running.</summary>
        int SampleRate { get; }
        string Error { get; }
        /// <summary><paramref name="device"/> null or empty = default device.</summary>
        void Start (string device);
        void Stop ();
        /// <summary>Called every frame; advances permission prompts and device polling.</summary>
        void Update ();
        /// <summary>Copies captured samples since the last call; returns how many.</summary>
        int Read (float[] buffer, int offset, int max);
    }

    public static class MicrophoneSources {
        /// <summary>The right source for the running platform: the browser bridge on WebGL, UnityEngine.Microphone elsewhere.</summary>
        public static IMicrophoneSource CreateDefault () {
#if UNITY_WEBGL && !UNITY_EDITOR
            return new WebGLMicrophoneSource ();
#else
            return new UnityMicrophoneSource ();
#endif
        }
    }
}
