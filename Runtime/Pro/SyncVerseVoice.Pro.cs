using System;
using System.Collections.Generic;
using UnityEngine;

namespace SyncVerse.Voice {
    // Pro tier (WebRTC through the SyncVerse voice server). Simple stays in SyncVerseVoice.cs; this file only adds the
    // fields, the room-level tier choice, the token flow and the per-frame sync with an IProVoiceBackend.
    public sealed partial class SyncVerseVoice {
        [Header ("Tier")]
        [Tooltip ("Preferred tier. The room decides: the master client writes its Tier to the room property sv.voice when the room has none, and every client follows the first valid value it sees in the room (its own Tier only while the room has none); later changes are ignored. The component never changes this field; ActiveTier is the tier in use.")]
        public VoiceTier Tier = VoiceTier.Simple;
        [Tooltip ("If Pro gives up in a room (a non-retryable error, or retries with backoff exhausted), use Simple in that room. The next room starts from the room's tier again.")]
        public bool FallbackToSimple = true;
        [Tooltip ("As master client, write Tier to the room property sv.voice when the room has none (and write the room's locked tier back if a previous master changed it).")]
        public bool PublishRoomTier = true;
        [Tooltip ("Follow the room property sv.voice (locked to its first valid value per room). Off: always use Tier and ignore the room; use this when every build of your game ships the same Tier, so no player can choose the tier for the room.")]
        public bool FollowRoomTier = true;
        [Tooltip ("SyncVerse API base URL (Pro voice tokens).")]
        public string ApiUrl = VoiceTokenClient.DefaultApiUrl;
        [Tooltip ("App ID for Pro voice tokens. Empty = SyncVerseSettings' App ID.")]
        public string AppId = "";
        [Tooltip ("Seconds to wait for a voice grant from the room server before using the room ticket instead.")]
        public float GrantTimeoutSeconds = 3f;

        /// <summary>Replace before Start to use another Pro client. Default: browser WebRTC on WebGL, the LiveKit Unity SDK with SYNCVERSE_VOICE_LIVEKIT (unsupported draft), else none.</summary>
        public IProVoiceBackend ProBackend;
        /// <summary>Raised when the tier in use changes (the room's tier changed, or a Pro failure fell back to Simple in this room).</summary>
        public event Action<VoiceTier> OnTierChanged;
        /// <summary>Raised when Pro voice gives up or is stopped by the server (the reason, e.g. voice_disabled, invalid_grant, disconnected: DUPLICATE_IDENTITY).</summary>
        public event Action<ProVoiceError> OnProVoiceError;

        /// <summary>The tier running now: the room's tier (or <see cref="Tier"/> while the room has none), Simple after a Pro fallback in this room.</summary>
        public VoiceTier ActiveTier => activeTier;
        /// <summary>True while Pro gave up in the current room and Simple runs instead.</summary>
        public bool ProFellBack => tierSelector.FellBack;
        /// <summary>Pro connection phase (Idle in Simple).</summary>
        public ProVoiceController.Phase ProPhase => pro.State;
        /// <summary>Last Pro error, if any.</summary>
        public ProVoiceError ProError => pro.LastError;
        /// <summary>Media identity in the Pro room (after the first token): <c>p:&lt;playerId&gt;</c>.</summary>
        public string ProIdentity => pro.Token?.Identity;

        readonly ProVoiceController pro = new ProVoiceController ();
        readonly VoiceTierSelector tierSelector = new VoiceTierSelector ();
        readonly List<ushort> proSpeaking = new List<ushort> ();
        readonly HashSet<ushort> proSpeakingSet = new HashSet<ushort> ();
        readonly Dictionary<ushort, Transform> proTargets = new Dictionary<ushort, Transform> ();
        readonly HashSet<ushort> proConfigured = new HashSet<ushort> ();
        VoiceTier activeTier = VoiceTier.Simple;
        SyncVerseRoom proRoom;
        bool proBackendCreated;
        bool proRequestInFlight;
        bool proMicWanted;
        bool proMicErrorReported;
        bool proErrorReported;
        float proNextResolve;
        int proRequestEpoch;

        /// <summary>True while this frame runs the Pro path.</summary>
        bool UsingPro => activeTier == VoiceTier.Pro;

        /// <summary>Picks the tier for this frame from the room property (locked to its first valid value in this room), the preference and a fallback in this room.</summary>
        void UpdateTier (SyncVerseRoom current) {
            bool joined = current != null && current.IsJoined;
            string roomValue = null;
            if (joined) {
                current.Props.TryGetValue (VoiceTierSelector.RoomProperty, out roomValue);
                string write = PublishRoomTier ? tierSelector.PublishValue (current.IsMasterClient, current, roomValue, Tier, Time.unscaledTime) : null;
                if (write != null) {
                    roomValue = write;
                    current.SetCustomProperties (new StringDictionary { { VoiceTierSelector.RoomProperty, roomValue } });
                }
            }
            var tier = tierSelector.Update (Tier, joined ? current : null, roomValue, FollowRoomTier);
            if (tierSelector.TakeIgnoredChange (out var ignored)) {
                Debug.LogWarning ("[SyncVerse Voice] The room property " + VoiceTierSelector.RoomProperty + " changed to \"" + (ignored ?? "") + "\" after it was \""
                    + VoiceTierSelector.ToProperty (tierSelector.LockedTier) + "\"; ignored: the voice tier is fixed for as long as you stay in this room.");
            }
            if (tier != activeTier) SwitchTier (tier);
        }

        /// <summary>Runs Pro for this frame. Returns false when Simple should capture and send instead.</summary>
        bool UpdatePro (SyncVerseRoom current) {
            if (!UsingPro) return false;

            pro.FallbackToSimple = FallbackToSimple;
            if (!proBackendCreated) {
                proBackendCreated = true;
                ProBackend ??= ProVoiceBackends.CreateDefault ();
            }

            bool joined = current != null && current.IsJoined;
            if (!joined || current != proRoom) {
                if (proRoom != null || pro.State != ProVoiceController.Phase.Idle) ExitProRoom ();
                if (joined) EnterProRoom (current);
            }

            var backendState = ProBackend != null ? ProBackend.State : ProVoiceState.Idle;
            // Read the reason only after a drop: on WebGL every read crosses into JavaScript and allocates.
            string reason = ProBackend != null && (backendState == ProVoiceState.Disconnected || backendState == ProVoiceState.Failed) ? ProBackend.DisconnectReason : null;
            var before = pro.State;
            switch (pro.Next (backendState, Time.unscaledTime, reason)) {
                case ProVoiceController.Action.RequestToken:
                    RequestProToken ();
                    break;
                case ProVoiceController.Action.Connect:
                    ProBackend.Connect (pro.Token);
                    break;
                case ProVoiceController.Action.FallBack:
                    Debug.LogWarning ("[SyncVerse Voice] Pro voice failed (" + pro.LastError + "); using Simple in this room.");
                    OnProVoiceError?.Invoke (pro.LastError);
                    tierSelector.FallBack (proRoom ?? current);
                    SwitchTier (VoiceTier.Simple);
                    return false;
            }
            var after = pro.State;
            if (after != before && (before == ProVoiceController.Phase.Connecting || before == ProVoiceController.Phase.Connected)
                && (after == ProVoiceController.Phase.Waiting || after == ProVoiceController.Phase.Failed || after == ProVoiceController.Phase.Stopped)) {
                // Abandon a slow or dropped connection before retrying (or for good).
                ProBackend?.Disconnect ();
                proMicWanted = false;
                ClearProSpeaking ();
                if (after == ProVoiceController.Phase.Waiting && pro.LastError != null) {
                    Debug.Log ("[SyncVerse Voice] Pro voice: " + pro.LastError + "; retrying in " + Mathf.Max (0f, pro.RetryAt - Time.unscaledTime).ToString ("0.0") + " s");
                } else if (after == ProVoiceController.Phase.Waiting) {
                    Debug.Log ("[SyncVerse Voice] Pro voice disconnected (" + (string.IsNullOrEmpty (reason) ? "no reason" : reason) + "); reconnecting");
                }
            }
            if ((pro.State == ProVoiceController.Phase.Failed || pro.State == ProVoiceController.Phase.Stopped) && pro.LastError != null && !proErrorReported) {
                proErrorReported = true;
                Debug.LogWarning ("[SyncVerse Voice] Pro voice " + (pro.State == ProVoiceController.Phase.Stopped ? "stopped by the server: " : "failed: ") + pro.LastError);
                OnProVoiceError?.Invoke (pro.LastError);
            }

            if (ProBackend != null) {
                ProBackend.Update ();
                if (pro.State == ProVoiceController.Phase.Connected) SyncProFrame ();
            }
            return true;
        }

        void EnterProRoom (SyncVerseRoom current) {
            proRoom = current;
            proErrorReported = false;
            if (ProBackend == null) {
                pro.Unavailable ("pro_unsupported", "No Pro voice backend on this platform (WebGL; the native LiveKit backend is an unsupported draft)");
                return;
            }
#if !SYNCVERSE_VOICE_GRANT
            if (string.IsNullOrEmpty (current.Info?.Ticket)) {
                pro.Unavailable ("no_ticket", "The room has no ticket (self-hosted server?): Pro voice needs SyncVerse Cloud");
                return;
            }
#endif
            pro.Begin ();
        }

        void ExitProRoom () {
            proRequestEpoch++;
            proRequestInFlight = false;
            pro.Reset ();
            ProBackend?.Disconnect ();
            proMicWanted = false;
            proMicErrorReported = false;
            ClearProSpeaking ();
            proTargets.Clear ();
            proConfigured.Clear ();
            proRoom = null;
        }

        void SwitchTier (VoiceTier tier) {
            if (tier == activeTier) return;
            if (activeTier == VoiceTier.Pro) ExitProRoom ();
            else {
                // Simple → Pro: stop Simple's capture (Pro has its own microphone path). Simple's speakers stay: Pro
                // clients keep playing Simple packets from anyone in the room who runs Simple.
                StopMicrophone ();
                micStartRequested = false;
            }
            activeTier = tier;
            OnTierChanged?.Invoke (tier);
        }

        void RequestProToken () {
            if (proRequestInFlight || proRoom == null) return;
            var appId = !string.IsNullOrEmpty (AppId) ? AppId : SyncVerseSettings.Load ()?.AppId;
            if (string.IsNullOrEmpty (appId)) {
                pro.TokenFailed (new ProVoiceError { Code = "invalid_app_id", Message = "Set SyncVerseVoice.AppId or the App ID in SyncVerseSettings" }, Time.unscaledTime);
                return;
            }
            int epoch = ++proRequestEpoch;
            proRequestInFlight = true;
            if (pro.UseSession) {
                PostProToken (epoch, VoiceTokenClient.BuildBody (appId, session: pro.Token.Session));
                return;
            }
#if SYNCVERSE_VOICE_GRANT
            // A fresh node-signed grant for every new token without a session; the room ticket only when the server
            // issues none (older or self-hosted servers).
            proRoom.RequestVoiceGrant (grant => {
                if (epoch != proRequestEpoch) return;
                if (!string.IsNullOrEmpty (grant)) PostProToken (epoch, VoiceTokenClient.BuildBody (appId, grant: grant));
                else PostProTicket (epoch, appId);
            }, GrantTimeoutSeconds);
#else
            PostProTicket (epoch, appId);
#endif
        }

        void PostProTicket (int epoch, string appId) {
            var ticket = proRoom?.Info?.Ticket;
            if (string.IsNullOrEmpty (ticket)) {
                proRequestInFlight = false;
                pro.TokenFailed (new ProVoiceError { Code = "no_ticket", Message = "No voice grant and no room ticket (self-hosted server?): Pro voice needs SyncVerse Cloud" }, Time.unscaledTime);
                return;
            }
            PostProToken (epoch, VoiceTokenClient.BuildBody (appId, ticket: ticket));
        }

        void PostProToken (int epoch, string body) {
            VoiceTokenClient.Request (ApiUrl, body,
                token => {
                    if (epoch != proRequestEpoch) return;
                    proRequestInFlight = false;
                    pro.TokenReceived (token, Time.unscaledTime);
                },
                error => {
                    if (epoch != proRequestEpoch) return;
                    proRequestInFlight = false;
                    pro.TokenFailed (error, Time.unscaledTime);
                });
        }

        void SyncProFrame () {
            var b = ProBackend;
            b.SetDeafen (Deafen);
            bool want = !MuteSelf && (AutoStartMicrophone || micStartRequested) && WantsProMic ();
            if (want != proMicWanted) {
                proMicWanted = want;
                b.SetMicEnabled (want);
            }
            var micState = b.MicState;
            if (want && micState == MicrophoneState.Failed) {
                if (!proMicErrorReported) {
                    proMicErrorReported = true;
                    var error = string.IsNullOrEmpty (b.Error) ? "microphone unavailable or permission denied" : b.Error;
                    Debug.LogWarning ("[SyncVerse Voice] Microphone: " + error);
                    OnMicrophoneError?.Invoke (error);
                }
            } else if (micState == MicrophoneState.Running) proMicErrorReported = false;
            // Transmitting only when the mic was actually granted and is live (not while asking, not when denied).
            SetTransmitting (ProVoiceRules.IsTransmitting (want, micState));

            // Who plays from where: same avatar rules as Simple. Players not in the game room stay muted.
            bool resolve = Time.unscaledTime >= proNextResolve;
            if (resolve) proNextResolve = Time.unscaledTime + 1f;
            foreach (var player in proRoom.Players.Values) {
                if (player == null || player.Id == proRoom.LocalPlayer.Id) continue;
                if (resolve || !proTargets.TryGetValue (player.Id, out var t) || t == null) {
                    t = AvatarResolver != null ? AvatarResolver (player) : DefaultAvatar (player);
                    proTargets[player.Id] = t;
                    b.SetPlayerParams (player.Id, GetPlayerVolume (player.Id), muted.Contains (player.Id), SpatialBlend, MinDistance, MaxDistance);
                    proConfigured.Add (player.Id);
                }
                if (t != null) b.SetPlayerPosition (player.Id, t.position + MouthOffset);
            }
            if (resolve && proConfigured.Count > 0) {
                // Left the game room: mute their voice too (the API also removes them from the voice room).
                scratchIds.Clear ();
                foreach (var id in proConfigured) if (!proRoom.Players.ContainsKey (id)) scratchIds.Add (id);
                foreach (var id in scratchIds) {
                    b.SetPlayerParams (id, 0f, true, SpatialBlend, MinDistance, MaxDistance);
                    proConfigured.Remove (id);
                    proTargets.Remove (id);
                }
            }
            if (listener == null || !listener.isActiveAndEnabled) listener = FindListener ();
            if (listener != null) {
                var lt = listener.transform;
                b.SetListener (lt.position, lt.forward, lt.up);
            }

            b.GetSpeaking (proSpeaking);
            foreach (var id in proSpeaking) {
                if (proRoom.Players.ContainsKey (id) && proSpeakingSet.Add (id)) OnPlayerSpeakingChanged?.Invoke (id, true);
            }
            scratchIds.Clear ();
            foreach (var id in proSpeakingSet) if (!proSpeaking.Contains (id) || !proRoom.Players.ContainsKey (id)) scratchIds.Add (id);
            foreach (var id in scratchIds) {
                proSpeakingSet.Remove (id);
                OnPlayerSpeakingChanged?.Invoke (id, false);
            }
        }

        bool WantsProMic () {
            // The browser / WebRTC stack does its own speech gating (Opus DTX), so VoiceActivity is an open mic here.
            return Mode != TransmitMode.PushToTalk || WantsToTransmit (false);
        }

        void ClearProSpeaking () {
            scratchIds.Clear ();
            scratchIds.AddRange (proSpeakingSet);
            proSpeakingSet.Clear ();
            foreach (var id in scratchIds) OnPlayerSpeakingChanged?.Invoke (id, false);
            SetTransmitting (false);
        }

        void ApplyProPlayer (ushort playerId) {
            if (UsingPro && ProBackend != null && proRoom != null && proRoom.Players.ContainsKey (playerId)) {
                ProBackend.SetPlayerParams (playerId, GetPlayerVolume (playerId), muted.Contains (playerId), SpatialBlend, MinDistance, MaxDistance);
                proConfigured.Add (playerId);
            }
        }

        void DisposePro () {
            ProBackend?.Dispose ();
            ProBackend = null;
        }
    }
}
