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
    /// Compiled only with the SYNCVERSE_VOICE_LIVEKIT define (see docs/pro-native.md). DRAFT: written against the SDK
    /// source, not yet run on a device.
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
            public bool Muted;
            public Vector3 Position;
            public bool HasPosition;
        }

        Room room;
        ConnectInstruction connecting;
        PublishTrackInstruction publishing;
        MicrophoneSource mic;
        LocalAudioTrack micTrack;
        GameObject root;
        bool wantMic, micPublished, micMuted, deafen;
        MicrophoneState micState = MicrophoneState.Stopped;
        AsyncOperation micPermission;

        readonly Dictionary<string, Remote> remotes = new Dictionary<string, Remote> ();
        readonly Dictionary<ushort, PlayerParams> players = new Dictionary<ushort, PlayerParams> ();
        readonly HashSet<ushort> speaking = new HashSet<ushort> ();

        public ProVoiceState State { get; private set; } = ProVoiceState.Idle;
        public string Error { get; private set; } = "";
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
            room.TrackSubscribed += OnTrackSubscribed;
            room.TrackUnsubscribed += OnTrackUnsubscribed;
            room.ParticipantDisconnected += OnParticipantDisconnected;
            room.ParticipantAttributesChanged += OnAttributesChanged;
            room.ActiveSpeakersChanged += OnActiveSpeakersChanged;
            room.Disconnected += OnDisconnected;
            Error = "";
            State = ProVoiceState.Connecting;
            connecting = room.Connect (token.Url, token.Token, new RoomOptions { AutoSubscribe = true, Dynacast = false, AdaptiveStream = false });
        }

        public void Disconnect () {
            connecting = null;
            publishing = null;
            StopMic ();
            foreach (var r in remotes.Values) DestroyRemote (r);
            remotes.Clear ();
            speaking.Clear ();
            if (room != null) {
                room.TrackSubscribed -= OnTrackSubscribed;
                room.TrackUnsubscribed -= OnTrackUnsubscribed;
                room.ParticipantDisconnected -= OnParticipantDisconnected;
                room.ParticipantAttributesChanged -= OnAttributesChanged;
                room.ActiveSpeakersChanged -= OnActiveSpeakersChanged;
                room.Disconnected -= OnDisconnected;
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
                    // Tracks published before we joined arrive as TrackSubscribed too; nothing else to replay.
                }
            }
            if (publishing != null && publishing.IsDone) {
                if (publishing.IsError) {
                    Debug.LogWarning ("[SyncVerse Voice] LiveKit: publishing the microphone failed");
                    micState = MicrophoneState.Failed;
                    StopMic ();
                } else micPublished = true;
                publishing = null;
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
            if (micTrack != null && micPublished) {
                // SetMute is a default interface method on ILocalTrack.
                if (micMuted != !wantMic) ((ILocalTrack) micTrack).SetMute (micMuted = !wantMic);
                micState = wantMic ? MicrophoneState.Running : MicrophoneState.Stopped;
            }
        }

        void StartMic () {
            try {
                var processing = AudioProcessingOptions.Default;
                mic = new MicrophoneSource (MicrophoneDevice, root, processing);
                mic.Start ();
                micTrack = LocalAudioTrack.CreateAudioTrack ("microphone", mic, room);
                var options = new TrackPublishOptions {
                    AudioEncoding = new AudioEncoding { MaxBitrate = 32000 },
                    Source = TrackSource.SourceMicrophone,
                };
                publishing = room.LocalParticipant.PublishTrack (micTrack, options);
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
            micMuted = false;
            if (mic != null) {
                try { mic.Stop (); mic.Dispose (); } catch (Exception) { }
                mic = null;
            }
            if (micState != MicrophoneState.Failed) micState = MicrophoneState.Stopped;
        }

        // --- remote audio ---

        static bool TryPlayerId (Participant p, out ushort id) {
            id = 0;
            return p != null && p.Attributes != null && p.Attributes.TryGetValue (PlayerAttribute, out var s) && ushort.TryParse (s, out id) && id != 0;
        }

        void OnTrackSubscribed (IRemoteTrack track, RemoteTrackPublication publication, RemoteParticipant participant) {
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
            if (remotes.TryGetValue (participant.Identity, out var r)) {
                DestroyRemote (r);
                remotes.Remove (participant.Identity);
            }
        }

        void OnAttributesChanged (Participant participant) {
            if (remotes.TryGetValue (participant.Identity, out var r) && TryPlayerId (participant, out var id) && id != r.PlayerId) {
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

        void OnDisconnected (Room r) {
            if (State == ProVoiceState.Connected) State = ProVoiceState.Disconnected;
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
