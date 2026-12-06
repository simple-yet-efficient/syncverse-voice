using System;

namespace SyncVerse.Voice {
    /// <summary>
    /// Exponential backoff with full jitter for Pro token requests and reconnects: attempt <c>n</c> (from 0) waits a
    /// random time in <c>[0, min(MaxDelay, BaseDelay · 2^n))</c>, never less than the server's <c>Retry-After</c>.
    /// Defaults (1 s, 30 s, 6 attempts) give up after about a minute. Full jitter spreads a crowd of clients that all
    /// lost the voice server at the same moment (a restart) instead of having them retry in lockstep.
    /// </summary>
    public sealed class ProVoiceRetryPolicy {
        public float BaseDelay = 1f;
        public float MaxDelay = 30f;
        /// <summary>Retries of retryable errors before giving up (and, with FallbackToSimple, falling back).</summary>
        public int MaxAttempts = 6;

        /// <summary>Upper bound of the jitter window for attempt <paramref name="attempt"/> (from 0).</summary>
        public float Window (int attempt) {
            if (attempt < 0) attempt = 0;
            double w = BaseDelay * Math.Pow (2, Math.Min (attempt, 30));
            return (float) Math.Min (MaxDelay, w);
        }

        /// <summary>Delay before attempt <paramref name="attempt"/>; <paramref name="random01"/> is uniform in [0, 1).</summary>
        public float Delay (int attempt, double random01, float retryAfter = 0f) {
            if (random01 < 0) random01 = 0;
            if (random01 >= 1) random01 = 0.999999;
            float d = (float) (random01 * Window (attempt));
            return Math.Max (d, Math.Max (0f, retryAfter));
        }
    }

    /// <summary>
    /// Which tier a room uses. The room decides, through the room property <see cref="RoomProperty"/> ("pro" or
    /// "simple") that the master client sets from its own preference when it is missing; everyone follows it, and
    /// uses their own preference only while the room has none. A Pro failure falls back to Simple for the current
    /// room only. The preference (<see cref="SyncVerseVoice.Tier"/>) is an input here and is never written.
    /// </summary>
    public sealed class VoiceTierSelector {
        public const string RoomProperty = "sv.voice";

        object fallbackRoom;

        /// <summary>The tier this client runs now.</summary>
        public VoiceTier Active { get; private set; } = VoiceTier.Simple;
        /// <summary>True while Pro failed in the current room and this client runs Simple instead.</summary>
        public bool FellBack => fallbackRoom != null;

        public static bool TryParse (string value, out VoiceTier tier) {
            tier = VoiceTier.Simple;
            if (string.IsNullOrEmpty (value)) return false;
            if (string.Equals (value, "pro", StringComparison.OrdinalIgnoreCase)) { tier = VoiceTier.Pro; return true; }
            if (string.Equals (value, "simple", StringComparison.OrdinalIgnoreCase)) { tier = VoiceTier.Simple; return true; }
            return false;
        }

        public static string ToProperty (VoiceTier tier) {
            return tier == VoiceTier.Pro ? "pro" : "simple";
        }

        /// <summary>The room's value when it has a valid one, else the preference.</summary>
        public static VoiceTier Resolve (VoiceTier preferred, string roomValue) {
            return TryParse (roomValue, out var tier) ? tier : preferred;
        }

        /// <summary>The master client writes its preference when the room has no valid value yet.</summary>
        public static bool ShouldPublish (bool isMasterClient, string roomValue) {
            return isMasterClient && !TryParse (roomValue, out _);
        }

        /// <summary>
        /// Called every frame. <paramref name="room"/> identifies the room (null outside one); a fallback is forgotten
        /// as soon as the room changes.
        /// </summary>
        public VoiceTier Update (VoiceTier preferred, object room, string roomValue) {
            if (fallbackRoom != null && !ReferenceEquals (fallbackRoom, room)) fallbackRoom = null;
            var tier = Resolve (preferred, roomValue);
            if (tier == VoiceTier.Pro && fallbackRoom != null) tier = VoiceTier.Simple;
            Active = tier;
            return tier;
        }

        /// <summary>Pro gave up in <paramref name="room"/>: run Simple there until the room changes.</summary>
        public void FallBack (object room) {
            fallbackRoom = room;
            Active = VoiceTier.Simple;
        }
    }

    /// <summary>Small Pro rules shared by every backend, kept pure so they run in the tests.</summary>
    public static class ProVoiceRules {
        /// <summary>
        /// LiveKit disconnect reasons after which the client must not reconnect: another connection took this identity
        /// (the same player elsewhere), the server removed the participant, the room was deleted, or we left.
        /// </summary>
        public static bool IsFinalDisconnect (string reason) {
            switch (reason) {
                case "DUPLICATE_IDENTITY":
                case "PARTICIPANT_REMOVED":
                case "ROOM_DELETED":
                case "CLIENT_INITIATED":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The SyncVerse player behind a voice participant. Known only when the media identity is <c>p:&lt;n&gt;</c>
        /// (1..65535) and the <c>sv.player</c> attribute, set by the API from signed data, says the same number.
        /// Anything else is an unknown participant: every backend keeps it muted and never reports it as speaking.
        /// </summary>
        public static bool TryParsePlayer (string identity, string svPlayer, out ushort playerId) {
            playerId = 0;
            if (identity == null || identity.Length < 3 || identity.Length > 7 || identity[0] != 'p' || identity[1] != ':') return false;
            if (!TryParseId (identity, 2, out var fromIdentity)) return false;
            if (svPlayer == null || !TryParseId (svPlayer, 0, out var fromAttribute) || fromAttribute != fromIdentity) return false;
            playerId = fromIdentity;
            return true;
        }

        static bool TryParseId (string s, int start, out ushort id) {
            id = 0;
            int n = s.Length - start;
            if (n < 1 || n > 5 || (s[start] == '0')) return false;
            int v = 0;
            for (int i = start; i < s.Length; i++) {
                char c = s[i];
                if (c < '0' || c > '9') return false;
                v = v * 10 + (c - '0');
            }
            if (v < 1 || v > 65535) return false;
            id = (ushort) v;
            return true;
        }

        /// <summary>"Transmitting" in Pro: the player wants to talk and the microphone was granted and is live.</summary>
        public static bool IsTransmitting (bool wanted, MicrophoneState micState) {
            return wanted && micState == MicrophoneState.Running;
        }
    }
}
