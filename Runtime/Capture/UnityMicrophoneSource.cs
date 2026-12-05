#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace SyncVerse.Voice {
    /// <summary>
    /// Captures with <see cref="Microphone"/> into a looping 1 s clip and reads the new part every frame.
    /// Handles the Android RECORD_AUDIO and iOS microphone permission prompts. No echo cancellation: recommend
    /// headphones on desktop and mobile (the browser path gets the browser's AEC).
    /// </summary>
    public sealed class UnityMicrophoneSource : IMicrophoneSource {
        const int ClipSeconds = 1;

        AudioClip clip;
        string device;
        int readPos;
        const int Chunk = 160;
        float[] scratch = new float[Chunk];
        bool wantStart;

        public MicrophoneState State { get; private set; } = MicrophoneState.Stopped;
        public int SampleRate { get; private set; }
        public string Error { get; private set; }
        /// <summary>Requested capture rate; the device may give another, the pipeline resamples.</summary>
        public int PreferredRate = 16000;

        public void Start (string deviceName) {
            device = string.IsNullOrEmpty (deviceName) ? null : deviceName;
            Error = null;
            wantStart = true;
            State = MicrophoneState.Requesting;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission (Permission.Microphone)) Permission.RequestUserPermission (Permission.Microphone);
#elif UNITY_IOS && !UNITY_EDITOR
            if (!Application.HasUserAuthorization (UserAuthorization.Microphone)) Application.RequestUserAuthorization (UserAuthorization.Microphone);
#endif
        }

        public void Stop () {
            wantStart = false;
            if (clip != null) Microphone.End (device);
            clip = null;
            State = MicrophoneState.Stopped;
        }

        bool HasPermission () {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission (Permission.Microphone);
#elif UNITY_IOS && !UNITY_EDITOR
            return Application.HasUserAuthorization (UserAuthorization.Microphone);
#else
            return true;
#endif
        }

        public void Update () {
            if (!wantStart || clip != null) return;
            if (!HasPermission ()) return; // still prompting; the user may also have denied it (we keep waiting)
            if (Microphone.devices.Length == 0) {
                Fail ("No microphone found");
                return;
            }
            if (device != null && Array.IndexOf (Microphone.devices, device) < 0) {
                Fail ($"Microphone '{device}' not found");
                return;
            }
            Microphone.GetDeviceCaps (device, out int minFreq, out int maxFreq);
            int rate = PreferredRate;
            if (minFreq != 0 || maxFreq != 0) rate = Mathf.Clamp (rate, minFreq, maxFreq); // 0/0 = any rate
            clip = Microphone.Start (device, true, ClipSeconds, rate);
            if (clip == null) {
                Fail ("Microphone.Start failed");
                return;
            }
            SampleRate = clip.frequency;
            readPos = 0;
            State = MicrophoneState.Running;
        }

        void Fail (string message) {
            wantStart = false;
            Error = message;
            State = MicrophoneState.Failed;
        }

        public int Read (float[] buffer, int offset, int max) {
            if (clip == null || State != MicrophoneState.Running) return 0;
            int pos = Microphone.GetPosition (device);
            if (pos < 0) return 0;
            int length = clip.samples;
            int ch = Math.Max (1, clip.channels);
            if (scratch.Length != Chunk * ch) scratch = new float[Chunk * ch];
            int available = pos - readPos;
            if (available < 0) available += length;
            int written = 0;
            // Fixed-size chunks keep GetData allocation-free (it fills the whole array and wraps around the loop).
            while (available >= Chunk && written + Chunk <= max) {
                clip.GetData (scratch, readPos);
                if (ch == 1) {
                    Array.Copy (scratch, 0, buffer, offset + written, Chunk);
                } else {
                    for (int i = 0; i < Chunk; i++) {
                        float sum = 0;
                        for (int c = 0; c < ch; c++) sum += scratch[i * ch + c];
                        buffer[offset + written + i] = sum / ch;
                    }
                }
                written += Chunk;
                available -= Chunk;
                readPos = (readPos + Chunk) % length;
            }
            return written;
        }
    }
}
#endif
