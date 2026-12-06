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
    /// <para>
    /// Lock (review N5): the first valid value seen in a room is kept for as long as this client stays in that room.
    /// Later changes of <c>sv.voice</c> (a hostile or buggy master client flipping it, or deleting it) are ignored and
    /// reported once (<see cref="TakeIgnoredChange"/>). So within one room the tier changes at most twice: preference →
    /// the room's first value, and Pro → Simple on a fallback, both caused by this client's own join, never by
    /// another player. A master client whose room value no longer matches its lock writes the locked value back, at
    /// most once per <see cref="RepublishInterval"/>.
    /// </para>
    /// </summary>
    public sealed class VoiceTierSelector {
        public const string RoomProperty = "sv.voice";

        /// <summary>Minimum seconds between two writes of <see cref="RoomProperty"/> by <see cref="PublishValue"/>.</summary>
        public float RepublishInterval = 10f;

        object fallbackRoom;
        object lockedRoom;
        VoiceTier lockedTier;
        bool ignoredReported;
        string ignoredValue;
        bool ignoredPending;
        float lastPublishAt = float.NegativeInfinity;

        /// <summary>The tier this client runs now.</summary>
        public VoiceTier Active { get; private set; } = VoiceTier.Simple;
        /// <summary>True while Pro failed in the current room and this client runs Simple instead.</summary>
        public bool FellBack => fallbackRoom != null;
        /// <summary>True once the current room had a valid <see cref="RoomProperty"/>; <see cref="LockedTier"/> is then fixed.</summary>
        public bool Locked => lockedRoom != null;
        /// <summary>The first valid tier seen in the current room (meaningful only while <see cref="Locked"/>).</summary>
        public VoiceTier LockedTier => lockedTier;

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

        /// <summary>The room's value when it has a valid one, else the preference (no lock; see <see cref="Update"/>).</summary>
        public static VoiceTier Resolve (VoiceTier preferred, string roomValue) {
            return TryParse (roomValue, out var tier) ? tier : preferred;
        }

        /// <summary>The master client writes its preference when the room has no valid value yet.</summary>
        public static bool ShouldPublish (bool isMasterClient, string roomValue) {
            return isMasterClient && !TryParse (roomValue, out _);
        }

        /// <summary>
        /// What the master client should write to <see cref="RoomProperty"/> now, or null for nothing: its preference
        /// when the room has no valid value and nothing is locked yet; the locked value when the room's value no
        /// longer matches the lock (a previous master changed or deleted it). Rate-limited by
        /// <see cref="RepublishInterval"/>, except for the very first write in a room.
        /// </summary>
        public string PublishValue (bool isMasterClient, object room, string roomValue, VoiceTier preferred, float now) {
            if (!isMasterClient || room == null) return null;
            bool locked = ReferenceEquals (lockedRoom, room);
            bool valid = TryParse (roomValue, out var current);
            if (!locked) {
                if (valid) return null;
                lastPublishAt = now;
                return ToProperty (preferred);
            }
            if (valid && current == lockedTier) return null;
            if (now - lastPublishAt < RepublishInterval) return null;
            lastPublishAt = now;
            return ToProperty (lockedTier);
        }

        /// <summary>
        /// Called every frame. <paramref name="room"/> identifies the room (null outside one); a fallback and the lock
        /// are forgotten as soon as the room changes. With <paramref name="followRoom"/> false the room's value is
        /// ignored and the preference is used.
        /// </summary>
        public VoiceTier Update (VoiceTier preferred, object room, string roomValue, bool followRoom = true) {
            if (fallbackRoom != null && !ReferenceEquals (fallbackRoom, room)) fallbackRoom = null;
            if (lockedRoom != null && !ReferenceEquals (lockedRoom, room)) {
                lockedRoom = null;
                ignoredReported = false;
                ignoredPending = false;
                ignoredValue = null;
                lastPublishAt = float.NegativeInfinity;
            }
            VoiceTier tier;
            if (!followRoom || room == null) {
                tier = preferred;
            } else if (lockedRoom != null) {
                tier = lockedTier;
                if ((!TryParse (roomValue, out var v) || v != lockedTier) && !ignoredReported) {
                    ignoredReported = true;
                    ignoredPending = true;
                    ignoredValue = roomValue;
                }
            } else if (TryParse (roomValue, out var first)) {
                lockedRoom = room;
                lockedTier = first;
                tier = first;
            } else {
                tier = preferred;
            }
            if (tier == VoiceTier.Pro && fallbackRoom != null) tier = VoiceTier.Simple;
            Active = tier;
            return tier;
        }

        /// <summary>
        /// True once per room, after <see cref="RoomProperty"/> changed away from the locked value (the change is
        /// ignored). <paramref name="value"/> is the ignored value (null or empty when it was deleted).
        /// </summary>
        public bool TakeIgnoredChange (out string value) {
            value = ignoredValue;
            if (!ignoredPending) return false;
            ignoredPending = false;
            return true;
        }

        /// <summary>Pro gave up in <paramref name="room"/>: run Simple there until the room changes.</summary>
        public void FallBack (object room) {
            fallbackRoom = room;
            Active = VoiceTier.Simple;
        }
    }

    /// <summary>
    /// At most one microphone track per remote participant (review N1): the first microphone-audio publication seen
    /// for an identity is the one subscribed; any further one from the same identity is left unsubscribed. When the
    /// chosen one is unpublished (or the participant leaves) the slot is free and the next publication may take it.
    /// Pure bookkeeping by identity and track sid, shared by the native backend and mirrored in the WebGL jslib.
    /// </summary>
    public sealed class ProVoiceTrackGate {
        readonly System.Collections.Generic.Dictionary<string, string> chosen = new System.Collections.Generic.Dictionary<string, string> ();

        /// <summary>Number of participants with a chosen track.</summary>
        public int Count => chosen.Count;

        /// <summary>
        /// A microphone publication <paramref name="trackSid"/> of <paramref name="identity"/> was seen. True when it
        /// is the participant's one track (it was free, or this is already the chosen sid); false for an extra one.
        /// </summary>
        public bool Offer (string identity, string trackSid) {
            if (identity == null || string.IsNullOrEmpty (trackSid)) return false;
            if (chosen.TryGetValue (identity, out var sid)) return sid == trackSid;
            chosen[identity] = trackSid;
            return true;
        }

        /// <summary>True when <paramref name="trackSid"/> is the chosen track of <paramref name="identity"/>.</summary>
        public bool IsChosen (string identity, string trackSid) {
            return identity != null && trackSid != null && chosen.TryGetValue (identity, out var sid) && sid == trackSid;
        }

        /// <summary>A publication went away. True when it was the chosen one: the slot is free again.</summary>
        public bool Release (string identity, string trackSid) {
            if (!IsChosen (identity, trackSid)) return false;
            chosen.Remove (identity);
            return true;
        }

        /// <summary>The participant left.</summary>
        public void Forget (string identity) {
            if (identity != null) chosen.Remove (identity);
        }

        public void Clear () { chosen.Clear (); }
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
