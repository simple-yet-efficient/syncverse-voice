#if SYNCVERSE_VOICE_LIVEKIT
namespace SyncVerse.Voice {
    // Usings inside the namespace so LiveKit's Room / RoomOptions win over SyncVerse.RoomOptions.
    using System;
    using System.Collections.Generic;
    using LiveKit;
    using LiveKit.Proto;
    using UnityEngine;
    using RoomOptions = LiveKit.RoomOptions;

    /// <summary>
    /// Pro voice on native players and in the editor through the LiveKit Unity SDK (io.livekit.livekit-sdk 2.1.x).
    /// Compiled only with the SYNCVERSE_VOICE_LIVEKIT define (see docs/pro-native.md).
    /// UNSUPPORTED DRAFT: it compiles against the SDK source but has never run on a device or in the editor. Do not
    /// ship it; WebGL is the only supported Pro platform.
    /// Same rules as the WebGL backend: auto-subscribe off and only remote microphone audio subscribed, at most one
    /// microphone track per participant (<see cref="ProVoiceTrackGate"/>: the first wins, extras stay unsubscribed, the
    /// next one takes over when the chosen one is unpublished); a participant
    /// plays only when it is a known player (identity <c>p:&lt;n&gt;</c> matching <c>sv.player</c>) that
    /// <see cref="SetPlayerParams"/> configured; the microphone is unpublished and the device released while muted.
    /// Capture: <see cref="MicrophoneSource"/> with WebRTC AEC/NS/AGC. Playback: one <see cref="AudioStream"/> per remote
    /// participant into a 3D <see cref="AudioSource"/> placed at the player's avatar, so Unity's own spatializer and
    /// AudioListener do the panning.
    /// </summary>
    public sealed class LiveKitNativeBackend : IProVoiceBackend {
        /// <summary>Participant attribute the SyncVerse token server sets to the player's id.</summary>
        public const string PlayerAttribute = "sv.player";

        /// <summary>Microphone device (null = default).</summary>
        public string MicrophoneDevice;

        sealed class Remote {
            public ushort PlayerId;
            public string Identity;
            public GameObject Object;
            public AudioSource Source;
            public AudioStream Stream;
            public string TrackSid;
        }

        sealed class PlayerParams {
            public float Volume = 1f, SpatialBlend = 1f, Min = 1f, Max = 30f;
            /// <summary>Muted until SetPlayerParams says otherwise (players not in the game room stay silent).</summary>
            public bool Muted = true;
            public Vector3 Position;
            public bool HasPosition;
        }

        Room room;
        ConnectInstruction connecting;
        PublishTrackInstruction publishing;
        LocalAudioTrack publishingTrack;
        MicrophoneSource mic;
        LocalAudioTrack micTrack;
        GameObject root;
        GameObject micObject;
        bool wantMic, micPublished, deafen;
        MicrophoneState micState = MicrophoneState.Stopped;
        AsyncOperation micPermission;

        readonly Dictionary<string, Remote> remotes = new Dictionary<string, Remote> ();
        readonly Dictionary<ushort, PlayerParams> players = new Dictionary<ushort, PlayerParams> ();
        readonly HashSet<ushort> speaking = new HashSet<ushort> ();
        readonly ProVoiceTrackGate gate = new ProVoiceTrackGate ();
        readonly HashSet<string> extraLogged = new HashSet<string> ();

        public ProVoiceState State { get; private set; } = ProVoiceState.Idle;
        public string Error { get; private set; } = "";
        public string DisconnectReason { get; private set; } = "";
        public MicrophoneState MicState => micState;

        public void Connect (ProVoiceToken token) {
            if (token == null) throw new ArgumentNullException (nameof (token));
            Disconnect ();
            if (root == null) {
                root = new GameObject ("SyncVerse Voice Pro");
                root.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad (root);
            }
            room = new Room ();
            room.TrackPublished += OnTrackPublished;
            room.TrackUnpublished += OnTrackUnpublished;
            room.TrackSubscribed += OnTrackSubscribed;
            room.TrackUnsubscribed += OnTrackUnsubscribed;
            room.ParticipantDisconnected += OnParticipantDisconnected;
            room.ParticipantAttributesChanged += OnAttributesChanged;
            room.ActiveSpeakersChanged += OnActiveSpeakersChanged;
            room.DisconnectedWithReason += OnDisconnected;
            Error = "";
            DisconnectReason = "";
            State = ProVoiceState.Connecting;
            connecting = room.Connect (token.Url, token.Token, new RoomOptions { AutoSubscribe = false, Dynacast = false, AdaptiveStream = false });
        }

        public void Disconnect () {
            connecting = null;
            publishing = null;
            publishingTrack = null;
            StopMic ();
            foreach (var r in remotes.Values) DestroyRemote (r);
            remotes.Clear ();
            speaking.Clear ();
            gate.Clear ();
            extraLogged.Clear ();
            if (room != null) {
                room.TrackPublished -= OnTrackPublished;
                room.TrackUnpublished -= OnTrackUnpublished;
                room.TrackSubscribed -= OnTrackSubscribed;
                room.TrackUnsubscribed -= OnTrackUnsubscribed;
                room.ParticipantDisconnected -= OnParticipantDisconnected;
                room.ParticipantAttributesChanged -= OnAttributesChanged;
                room.ActiveSpeakersChanged -= OnActiveSpeakersChanged;
                room.DisconnectedWithReason -= OnDisconnected;
                try { room.Disconnect (); } catch (Exception e) { Debug.LogWarning ("[SyncVerse Voice] LiveKit disconnect: " + e.Message); }
                room = null;
            }
            if (State != ProVoiceState.Failed) State = ProVoiceState.Idle;
        }

        public void SetMicEnabled (bool on) { wantMic = on; }

        public void SetDeafen (bool on) {
            deafen = on;
            foreach (var r in remotes.Values) Apply (r);
        }

        public void SetPlayerParams (ushort playerId, float volume, bool muted, float spatialBlend, float minDistance, float maxDistance) {
            var p = Params (playerId);
            p.Volume = volume; p.Muted = muted; p.SpatialBlend = spatialBlend; p.Min = minDistance; p.Max = maxDistance;
            foreach (var r in remotes.Values) if (r.PlayerId == playerId) Apply (r);
        }

        public void SetPlayerPosition (ushort playerId, Vector3 position) {
            var p = Params (playerId);
            p.Position = position;
            p.HasPosition = true;
        }

        // Unity's AudioListener does the listener side natively.
        public void SetListener (Vector3 position, Vector3 forward, Vector3 up) { }

        public void GetSpeaking (List<ushort> into) {
            into.Clear ();
            into.AddRange (speaking);
        }

        public void Update () {
            if (connecting != null && connecting.IsDone) {
                bool failed = connecting.IsError;
                connecting = null;
                if (failed) {
                    State = ProVoiceState.Failed;
                    Error = "LiveKit connect failed";
                } else {
                    State = ProVoiceState.Connected;
                    // Auto-subscribe is off: subscribe to the microphones already published.
                    foreach (var participant in room.RemoteParticipants.Values) {
                        foreach (var publication in participant.Tracks.Values) Subscribe (publication, participant);
                    }
                }
            }
            if (publishing != null && publishing.IsDone) {
                var track = publishingTrack;
                bool failed = publishing.IsError;
                publishing = null;
                publishingTrack = null;
                if (track != micTrack) {
                    // Muted (or reconnected) while publishing: take the stale track down again.
                    if (!failed && room != null) { try { room.LocalParticipant.UnpublishTrack (track, true); } catch (Exception) { } }
                } else if (failed) {
                    Debug.LogWarning ("[SyncVerse Voice] LiveKit: publishing the microphone failed");
                    micState = MicrophoneState.Failed;
                    StopMic ();
                } else micPublished = true;
            }
            UpdateMic ();
            foreach (var r in remotes.Values) {
                if (r.Object != null && players.TryGetValue (r.PlayerId, out var p) && p.HasPosition) r.Object.transform.position = p.Position;
            }
        }

        public void Dispose () {
            Disconnect ();
            if (root != null) UnityEngine.Object.Destroy (root);
            root = null;
        }

        // --- microphone ---

        void UpdateMic () {
            if (State != ProVoiceState.Connected || room == null) return;
            if (!wantMic) {
                // Muted: unpublish and release the device (no recording indicator, no capture while silent).
                if (micTrack != null || mic != null) StopMic ();
                if (micState == MicrophoneState.Failed) micState = MicrophoneState.Stopped; // asking again later is allowed
                micPermission = null;
                return;
            }
            if (wantMic && micTrack == null && micState != MicrophoneState.Failed) {
                if (!Application.HasUserAuthorization (UserAuthorization.Microphone)) {
                    if (micPermission == null) {
                        micState = MicrophoneState.Requesting;
                        micPermission = Application.RequestUserAuthorization (UserAuthorization.Microphone);
                    } else if (micPermission.isDone) {
                        micPermission = null;
                        if (!Application.HasUserAuthorization (UserAuthorization.Microphone)) micState = MicrophoneState.Failed;
                    }
                    return;
                }
                StartMic ();
            }
            if (micTrack != null && micPublished) micState = MicrophoneState.Running;
        }

        void StartMic () {
            try {
                var processing = AudioProcessingOptions.Default;
                // A fresh object per capture: MicrophoneSource.Stop removes its components in a coroutine, which must
                // not hit the next capture's.
                micObject = new GameObject ("Microphone");
                micObject.transform.SetParent (root.transform, false);
                mic = new MicrophoneSource (MicrophoneDevice, micObject, processing);
                mic.Start ();
                micTrack = LocalAudioTrack.CreateAudioTrack ("microphone", mic, room);
                var options = new TrackPublishOptions {
                    AudioEncoding = new AudioEncoding { MaxBitrate = 32000 },
                    Source = TrackSource.SourceMicrophone,
                };
                publishing = room.LocalParticipant.PublishTrack (micTrack, options);
                publishingTrack = micTrack;
                micState = MicrophoneState.Requesting;
            } catch (Exception e) {
                Debug.LogWarning ("[SyncVerse Voice] LiveKit microphone: " + e.Message);
                micState = MicrophoneState.Failed;
                StopMic ();
            }
        }

        void StopMic () {
            if (micTrack != null && room != null && micPublished) {
                try { room.LocalParticipant.UnpublishTrack (micTrack, true); } catch (Exception) { }
            }
            micTrack = null;
            micPublished = false;
            if (mic != null) {
                try { mic.Stop (); mic.Dispose (); } catch (Exception) { }
                mic = null;
            }
            if (micObject != null) {
                UnityEngine.Object.Destroy (micObject, 1f); // after the Stop coroutine has run
                micObject = null;
            }
            if (micState != MicrophoneState.Failed) micState = MicrophoneState.Stopped;
        }

        // --- remote audio ---

        /// <summary>Known players only (see <see cref="ProVoiceRules.TryParsePlayer"/>); 0 = unknown, kept muted.</summary>
        static bool TryPlayerId (Participant p, out ushort id) {
            id = 0;
            if (p == null) return false;
            string attribute = null;
            if (p.Attributes != null) p.Attributes.TryGetValue (PlayerAttribute, out attribute);
            return ProVoiceRules.TryParsePlayer (p.Identity, attribute, out id);
        }

        static bool IsMicAudio (TrackPublication publication) {
            return publication != null && publication.Kind == TrackKind.KindAudio && publication.Source == TrackSource.SourceMicrophone;
        }

        /// <summary>
        /// Auto-subscribe is off: microphone audio only, never video, screen share or data, and only the participant's
        /// one chosen microphone track (<see cref="gate"/>); an extra one is unsubscribed.
        /// </summary>
        void Subscribe (TrackPublication publication, Participant participant) {
            if (!(publication is RemoteTrackPublication remote) || !IsMicAudio (remote) || participant == null) return;
            if (gate.Offer (participant.Identity, remote.Sid)) {
                try { remote.SetSubscribed (true); } catch (Exception e) { Debug.LogWarning ("[SyncVerse Voice] LiveKit subscribe: " + e.Message); }
            } else {
                if (extraLogged.Add (participant.Identity)) Debug.LogWarning ("[SyncVerse Voice] " + participant.Identity + " published more than one microphone track; only the first is played.");
                if (remote.Subscribed) { try { remote.SetSubscribed (false); } catch (Exception) { } }
            }
        }

        void OnTrackPublished (RemoteTrackPublication publication, RemoteParticipant participant) {
            Subscribe (publication, participant);
        }

        void OnTrackUnpublished (RemoteTrackPublication publication, RemoteParticipant participant) {
            if (publication == null || participant == null || !gate.Release (participant.Identity, publication.Sid)) return;
            // The chosen microphone went away: another microphone publication of the same participant may take its place.
            foreach (var other in participant.Tracks.Values) {
                if (other == null || other.Sid == publication.Sid || !IsMicAudio (other)) continue;
                Subscribe (other, participant);
                if (gate.IsChosen (participant.Identity, other.Sid)) break;
            }
        }

        void OnTrackSubscribed (IRemoteTrack track, RemoteTrackPublication publication, RemoteParticipant participant) {
            if (!IsMicAudio (publication) || participant == null || !gate.IsChosen (participant.Identity, publication.Sid)) {
                try { publication?.SetSubscribed (false); } catch (Exception) { }
                return;
            }
            if (!(track is RemoteAudioTrack audio) || root == null) return;
            if (remotes.TryGetValue (participant.Identity, out var old)) DestroyRemote (old);
            TryPlayerId (participant, out var playerId);
            var go = new GameObject ("Voice " + participant.Identity);
            go.transform.SetParent (root.transform, false);
            var source = go.AddComponent<AudioSource> ();
            source.playOnAwake = false;
            source.rolloffMode = AudioRolloffMode.Linear;
            var r = new Remote { PlayerId = playerId, Identity = participant.Identity, Object = go, Source = source, TrackSid = audio.Sid };
            try {
                r.Stream = new AudioStream (audio, source);
            } catch (Exception e) {
                Debug.LogWarning ("[SyncVerse Voice] LiveKit audio stream: " + e.Message);
            }
            remotes[participant.Identity] = r;
            Apply (r);
        }

        void OnTrackUnsubscribed (IRemoteTrack track, RemoteTrackPublication publication, RemoteParticipant participant) {
            if (remotes.TryGetValue (participant.Identity, out var r) && (track == null || r.TrackSid == track.Sid)) {
                DestroyRemote (r);
                remotes.Remove (participant.Identity);
            }
        }

        void OnParticipantDisconnected (Participant participant) {
            gate.Forget (participant.Identity);
            extraLogged.Remove (participant.Identity);
            if (remotes.TryGetValue (participant.Identity, out var r)) {
                DestroyRemote (r);
                remotes.Remove (participant.Identity);
            }
        }

        void OnAttributesChanged (Participant participant) {
            if (!remotes.TryGetValue (participant.Identity, out var r)) return;
            TryPlayerId (participant, out var id); // 0 when it no longer checks out: muted
            if (id != r.PlayerId) {
                r.PlayerId = id;
                Apply (r);
            }
        }

        void OnActiveSpeakersChanged (List<Participant> speakers) {
            speaking.Clear ();
            if (speakers == null) return;
            foreach (var p in speakers) {
                if (p is RemoteParticipant && TryPlayerId (p, out var id)) speaking.Add (id);
            }
        }

        void OnDisconnected (Room r, LiveKit.Proto.DisconnectReason reason) {
            DisconnectReason = ReasonName (reason);
            if (State == ProVoiceState.Connected) State = ProVoiceState.Disconnected;
        }

        /// <summary>The protocol name (DUPLICATE_IDENTITY ...), as the WebGL backend reports it.</summary>
        static string ReasonName (LiveKit.Proto.DisconnectReason reason) {
            switch (reason) {
                case LiveKit.Proto.DisconnectReason.ClientInitiated: return "CLIENT_INITIATED";
                case LiveKit.Proto.DisconnectReason.DuplicateIdentity: return "DUPLICATE_IDENTITY";
                case LiveKit.Proto.DisconnectReason.ServerShutdown: return "SERVER_SHUTDOWN";
                case LiveKit.Proto.DisconnectReason.ParticipantRemoved: return "PARTICIPANT_REMOVED";
                case LiveKit.Proto.DisconnectReason.RoomDeleted: return "ROOM_DELETED";
                case LiveKit.Proto.DisconnectReason.StateMismatch: return "STATE_MISMATCH";
                case LiveKit.Proto.DisconnectReason.JoinFailure: return "JOIN_FAILURE";
                case LiveKit.Proto.DisconnectReason.SignalClose: return "SIGNAL_CLOSE";
                case LiveKit.Proto.DisconnectReason.RoomClosed: return "ROOM_CLOSED";
                default: return "UNKNOWN_REASON";
            }
        }

        void Apply (Remote r) {
            if (r.Source == null) return;
            players.TryGetValue (r.PlayerId, out var p);
            p ??= new PlayerParams ();
            r.Source.volume = deafen || p.Muted || r.PlayerId == 0 ? 0f : Mathf.Clamp (p.Volume, 0f, 2f);
            r.Source.spatialBlend = p.SpatialBlend;
            r.Source.minDistance = p.Min;
            r.Source.maxDistance = p.Max;
        }

        PlayerParams Params (ushort id) {
            if (!players.TryGetValue (id, out var p)) players[id] = p = new PlayerParams ();
            return p;
        }

        static void DestroyRemote (Remote r) {
            try { r.Stream?.Dispose (); } catch (Exception) { }
            if (r.Object != null) UnityEngine.Object.Destroy (r.Object);
        }
    }
}
#endif
