using System;
using System.Runtime.InteropServices;

namespace SyncVerse.Voice {
    /// <summary>
    /// C# side of <c>Runtime/Plugins/WebGL/SyncVerseVoice.jslib</c>. Unity WebGL has neither
    /// <c>UnityEngine.Microphone</c> nor <c>OnAudioFilterRead</c>, so capture (getUserMedia + AudioWorklet) and
    /// playback (one AudioWorklet player + PannerNode per remote speaker) run in the browser; C# only moves PCM in and
    /// out of the wasm heap. Outside a WebGL player every call is a no-op so the code compiles everywhere.
    /// </summary>
    public static class WebGLVoiceBridge {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport ("__Internal")] static extern int SyncVerseVoice_MicStart (int echoCancellation, int noiseSuppression, int autoGainControl, string device);
        [DllImport ("__Internal")] static extern void SyncVerseVoice_MicStop ();
        [DllImport ("__Internal")] static extern int SyncVerseVoice_MicState ();
        [DllImport ("__Internal")] static extern int SyncVerseVoice_SampleRate ();
        [DllImport ("__Internal")] static extern int SyncVerseVoice_MicRead (float[] buffer, int offset, int max);
        [DllImport ("__Internal")] static extern void SyncVerseVoice_OutCreate (int id);
        [DllImport ("__Internal")] static extern void SyncVerseVoice_OutDestroy (int id);
        [DllImport ("__Internal")] static extern void SyncVerseVoice_OutPush (int id, float[] buffer, int offset, int count);
        [DllImport ("__Internal")] static extern int SyncVerseVoice_OutBuffered (int id);
        [DllImport ("__Internal")] static extern void SyncVerseVoice_OutSetParams (int id, float volume, float spatialBlend, float minDistance, float maxDistance);
        [DllImport ("__Internal")] static extern void SyncVerseVoice_OutSetPosition (int id, float x, float y, float z);
        [DllImport ("__Internal")] static extern void SyncVerseVoice_SetListener (float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz);
        public const bool IsAvailable = true;
#else
        static int SyncVerseVoice_MicStart (int echoCancellation, int noiseSuppression, int autoGainControl, string device) { return 0; }
        static void SyncVerseVoice_MicStop () { }
        static int SyncVerseVoice_MicState () { return 0; }
        static int SyncVerseVoice_SampleRate () { return 48000; }
        static int SyncVerseVoice_MicRead (float[] buffer, int offset, int max) { return 0; }
        static void SyncVerseVoice_OutCreate (int id) { }
        static void SyncVerseVoice_OutDestroy (int id) { }
        static void SyncVerseVoice_OutPush (int id, float[] buffer, int offset, int count) { }
        static int SyncVerseVoice_OutBuffered (int id) { return 0; }
        static void SyncVerseVoice_OutSetParams (int id, float volume, float spatialBlend, float minDistance, float maxDistance) { }
        static void SyncVerseVoice_OutSetPosition (int id, float x, float y, float z) { }
        static void SyncVerseVoice_SetListener (float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz) { }
        public const bool IsAvailable = false;
#endif

        /// <summary>0 stopped, 1 requesting permission, 2 running, 3 failed/denied.</summary>
        public static int MicState => SyncVerseVoice_MicState ();
        /// <summary>The browser AudioContext's rate (44100 or 48000 usually). Capture and playback both use it.</summary>
        public static int SampleRate => SyncVerseVoice_SampleRate ();

        /// <param name="device">A browser <c>MediaDeviceInfo.deviceId</c> (from <c>navigator.mediaDevices.enumerateDevices()</c>
        /// on the page); null or empty = the default input. A device that is gone falls back to the default.</param>
        public static bool MicStart (bool echoCancellation, bool noiseSuppression, bool autoGainControl, string device = null) {
            return SyncVerseVoice_MicStart (echoCancellation ? 1 : 0, noiseSuppression ? 1 : 0, autoGainControl ? 1 : 0, device ?? "") != 0;
        }

        public static void MicStop () { SyncVerseVoice_MicStop (); }

        public static int MicRead (float[] buffer, int offset, int max) {
            if (buffer == null || offset < 0 || max <= 0 || offset + max > buffer.Length) throw new ArgumentOutOfRangeException ();
            return SyncVerseVoice_MicRead (buffer, offset, max);
        }

        public static void OutCreate (int id) { SyncVerseVoice_OutCreate (id); }
        public static void OutDestroy (int id) { SyncVerseVoice_OutDestroy (id); }

        public static void OutPush (int id, float[] buffer, int offset, int count) {
            if (buffer == null || offset < 0 || count <= 0 || offset + count > buffer.Length) return;
            SyncVerseVoice_OutPush (id, buffer, offset, count);
        }

        /// <summary>Samples queued in the browser player for this speaker (approximate, refreshed by the worklet).</summary>
        public static int OutBuffered (int id) { return SyncVerseVoice_OutBuffered (id); }
        public static void OutSetParams (int id, float volume, float spatialBlend, float minDistance, float maxDistance) { SyncVerseVoice_OutSetParams (id, volume, spatialBlend, minDistance, maxDistance); }
        public static void OutSetPosition (int id, float x, float y, float z) { SyncVerseVoice_OutSetPosition (id, x, y, z); }
        public static void SetListener (float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz) { SyncVerseVoice_SetListener (px, py, pz, fx, fy, fz, ux, uy, uz); }
    }

    /// <summary>Browser microphone through <see cref="WebGLVoiceBridge"/>. Echo cancellation, noise suppression and AGC come from the browser.</summary>
    public sealed class WebGLMicrophoneSource : IMicrophoneSource {
        public bool EchoCancellation = true;
        public bool NoiseSuppression = true;
        public bool AutoGainControl = true;

        bool started;

        public MicrophoneState State {
            get {
                if (!started) return MicrophoneState.Stopped;
                switch (WebGLVoiceBridge.MicState) {
                    case 1: return MicrophoneState.Requesting;
                    case 2: return MicrophoneState.Running;
                    case 3: return MicrophoneState.Failed;
                }
                return MicrophoneState.Stopped;
            }
        }

        public int SampleRate => WebGLVoiceBridge.SampleRate;
        public string Error => State == MicrophoneState.Failed ? "Microphone permission denied or no device (see the browser console)" : null;

        public void Start (string device) {
            // `device` is a browser deviceId; the page lists them (enumerateDevices). Empty = the browser's default.
            started = WebGLVoiceBridge.MicStart (EchoCancellation, NoiseSuppression, AutoGainControl, device);
        }

        public void Stop () {
            if (started) WebGLVoiceBridge.MicStop ();
            started = false;
        }

        public void Update () { }

        public int Read (float[] buffer, int offset, int max) {
            if (!started) return 0;
            return WebGLVoiceBridge.MicRead (buffer, offset, max);
        }
    }
}
