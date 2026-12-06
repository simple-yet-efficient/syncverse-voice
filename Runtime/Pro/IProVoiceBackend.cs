using System;
using System.Collections.Generic;
using UnityEngine;

namespace SyncVerse.Voice {
    /// <summary>Connection state of a <see cref="IProVoiceBackend"/>.</summary>
    public enum ProVoiceState {
        Idle,
        /// <summary>Loading the client library (WebGL: livekit-client from the CDN).</summary>
        Loading,
        Connecting,
        Connected,
        Failed,
        /// <summary>Was connected, then lost the connection.</summary>
        Disconnected,
    }

    /// <summary>
    /// A WebRTC voice client for <see cref="VoiceTier.Pro"/>. Unlike <see cref="IVoiceTransport"/> it owns the whole
    /// path: capture (with the platform's echo cancellation), sending, receiving and playback. SyncVerseVoice only feeds it
    /// a token, the transmit decision, per-player volume and positions, and reads who is speaking.
    /// Built in: <see cref="WebGLProVoiceBackend"/> (browser WebRTC) and, with the LiveKit Unity SDK installed and the
    /// SYNCVERSE_VOICE_LIVEKIT define, LiveKitNativeBackend.
    /// </summary>
    public interface IProVoiceBackend : IDisposable {
        ProVoiceState State { get; }
        /// <summary>Last error text (empty if none).</summary>
        string Error { get; }
        /// <summary>Starts connecting with a token from the SyncVerse API. Replaces any previous connection.</summary>
        void Connect (ProVoiceToken token);
        void Disconnect ();
        /// <summary>Publishes (true) or mutes (false) the microphone.</summary>
        void SetMicEnabled (bool on);
        MicrophoneState MicState { get; }
        void SetDeafen (bool on);
        void SetPlayerParams (ushort playerId, float volume, bool muted, float spatialBlend, float minDistance, float maxDistance);
        /// <summary>Where a player's voice plays from (Unity world space).</summary>
        void SetPlayerPosition (ushort playerId, Vector3 position);
        void SetListener (Vector3 position, Vector3 forward, Vector3 up);
        /// <summary>Fills <paramref name="into"/> with the remote players speaking now (by SyncVerse player id).</summary>
        void GetSpeaking (List<ushort> into);
        /// <summary>Called every frame.</summary>
        void Update ();
    }

    public static class ProVoiceBackends {
        /// <summary>The backend for this platform, or null when Pro voice is not available here.</summary>
        public static IProVoiceBackend CreateDefault () {
#if UNITY_WEBGL && !UNITY_EDITOR
            return new WebGLProVoiceBackend ();
#elif SYNCVERSE_VOICE_LIVEKIT
            return new LiveKitNativeBackend ();
#else
            return null;
#endif
        }
    }
}
