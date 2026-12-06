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
    /// SYNCVERSE_VOICE_LIVEKIT define, LiveKitNativeBackend (an unsupported draft that has never run on a device).
    /// Rules every backend follows: connect with auto-subscribe off and subscribe only to remote microphone audio
    /// (never video, screen share or data); keep a participant muted unless it is a known player
    /// (<see cref="ProVoiceRules.TryParsePlayer"/>) that <see cref="SetPlayerParams"/> unmuted; release the
    /// microphone device while the mic is off where the platform allows it.
    /// </summary>
    public interface IProVoiceBackend : IDisposable {
        ProVoiceState State { get; }
        /// <summary>Last error text (empty if none).</summary>
        string Error { get; }
        /// <summary>
        /// LiveKit's reason for the last final disconnect (<c>DUPLICATE_IDENTITY</c>, <c>PARTICIPANT_REMOVED</c>,
        /// <c>ROOM_DELETED</c>, <c>SIGNAL_CLOSE</c> ...), empty if none. See <see cref="ProVoiceRules.IsFinalDisconnect"/>.
        /// </summary>
        string DisconnectReason { get; }
        /// <summary>Starts connecting with a token from the SyncVerse API. Replaces any previous connection.</summary>
        void Connect (ProVoiceToken token);
        void Disconnect ();
        /// <summary>Publishes (true) or mutes (false) the microphone. Muting releases the capture device where the platform allows it.</summary>
        void SetMicEnabled (bool on);
        MicrophoneState MicState { get; }
        void SetDeafen (bool on);
        /// <summary>Per-player playback. Players never configured here (and unknown participants) stay muted.</summary>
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
