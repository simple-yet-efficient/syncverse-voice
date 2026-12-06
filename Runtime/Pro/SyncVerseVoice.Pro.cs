using System;
using System.Collections.Generic;
using UnityEngine;

namespace SyncVerse.Voice {
    // Pro tier (WebRTC through the SyncVerse voice server). Simple stays in SyncVerseVoice.cs; this file only adds the
    // fields, the token flow and the per-frame sync with an IProVoiceBackend.
    public sealed partial class SyncVerseVoice {
        [Header ("Tier")]
        [Tooltip ("Simple: Opus over the room socket, no extra server. Pro: WebRTC through the SyncVerse voice server (the project must enable Voice Pro). Set it before joining a room: the first Pro token needs the fresh room ticket.")]
        public VoiceTier Tier = VoiceTier.Simple;
        [Tooltip ("If Pro is refused or cannot connect within 10 s, switch to Simple.")]
        public bool FallbackToSimple = true;
        [Tooltip ("SyncVerse API base URL (Pro voice tokens).")]
        public string ApiUrl = VoiceTokenClient.DefaultApiUrl;
        [Tooltip ("App ID for Pro voice tokens. Empty = SyncVerseSettings' App ID.")]
        public string AppId = "";

        /// <summary>Replace before Start to use another Pro client. Default: browser WebRTC on WebGL, the LiveKit Unity SDK with SYNCVERSE_VOICE_LIVEKIT, else none.</summary>
        public IProVoiceBackend ProBackend;
        /// <summary>Raised when the tier in use changes (for example a Pro failure fell back to Simple).</summary>
        public event Action<VoiceTier> OnTierChanged;
        /// <summary>Raised when Pro voice fails (the reason, e.g. voice_disabled, invalid_ticket, connect_timeout).</summary>
        public event Action<ProVoiceError> OnProVoiceError;

        /// <summary>Pro connection phase (Idle in Simple).</summary>
        public ProVoiceController.Phase ProPhase => pro.State;
        /// <summary>Last Pro error, if any.</summary>
        public ProVoiceError ProError => pro.LastError;
        /// <summary>Media identity in the Pro room (after the first token).</summary>
        public string ProIdentity => pro.Token?.Identity;

        readonly ProVoiceController pro = new ProVoiceController ();
        readonly List<ushort> proSpeaking = new List<ushort> ();
        readonly HashSet<ushort> proSpeakingSet = new HashSet<ushort> ();
        readonly Dictionary<ushort, Transform> proTargets = new Dictionary<ushort, Transform> ();
        VoiceTier activeTier = VoiceTier.Simple;
        SyncVerseRoom proRoom;
        bool proBackendCreated;
        bool proRequestInFlight;
        float proNextResolve;
        int proRequestEpoch;

        /// <summary>True while this frame runs the Pro path (Tier is Pro and it has not fallen back).</summary>
        bool UsingPro => activeTier == VoiceTier.Pro;

        /// <summary>Runs Pro for this frame. Returns false when Simple should run instead.</summary>
        bool UpdatePro (SyncVerseRoom current) {
            if (Tier != activeTier) SwitchTier (Tier);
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
            switch (pro.Next (backendState, Time.unscaledTime)) {
                case ProVoiceController.Action.RequestToken:
                    RequestProToken ();
                    break;
                case ProVoiceController.Action.Connect:
                    ProBackend.Connect (pro.Token);
                    break;
                case ProVoiceController.Action.FallBack:
                    Debug.LogWarning ("[SyncVerse Voice] Pro voice failed (" + pro.LastError + "); using Simple.");
                    OnProVoiceError?.Invoke (pro.LastError);
                    Tier = VoiceTier.Simple;
                    SwitchTier (VoiceTier.Simple);
                    return false;
            }
            if (pro.State == ProVoiceController.Phase.Failed && pro.LastError != null && !proErrorReported) {
                proErrorReported = true;
                Debug.LogWarning ("[SyncVerse Voice] Pro voice failed: " + pro.LastError);
                OnProVoiceError?.Invoke (pro.LastError);
            }

            if (ProBackend != null) {
                ProBackend.Update ();
                if (pro.State == ProVoiceController.Phase.Connected) SyncProFrame ();
            }
            return true;
        }

        bool proErrorReported;

        void EnterProRoom (SyncVerseRoom current) {
            proRoom = current;
            proErrorReported = false;
            if (ProBackend == null) {
                pro.Unavailable ("pro_unsupported", "No Pro voice backend on this platform (WebGL, or the LiveKit Unity SDK with SYNCVERSE_VOICE_LIVEKIT)");
                return;
            }
            if (string.IsNullOrEmpty (current.Info?.Ticket)) {
                pro.Unavailable ("no_ticket", "The room has no ticket (self-hosted server?): Pro voice needs SyncVerse Cloud");
                return;
            }
            pro.Begin ();
        }

        void ExitProRoom () {
            proRequestEpoch++;
            proRequestInFlight = false;
            pro.Reset ();
            ProBackend?.Disconnect ();
            ClearProSpeaking ();
            proTargets.Clear ();
            proRoom = null;
        }

        void SwitchTier (VoiceTier tier) {
            if (tier == activeTier) return;
            if (activeTier == VoiceTier.Pro) ExitProRoom ();
            else {
                // Leaving Simple: stop its capture and speakers; Pro has its own microphone path.
                StopMicrophone ();
                micStartRequested = false;
                ClearSpeakers ();
                room = null;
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
            var body = VoiceTokenClient.BuildBody (appId, proRoom.Info.Ticket, pro.UseSession ? pro.Token.Session : null, proRoom.LocalPlayer.Id);
            int epoch = ++proRequestEpoch;
            proRequestInFlight = true;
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
            if (want != IsTransmitting) b.SetMicEnabled (want);
            SetTransmitting (want);

            // Who plays from where: same avatar rules as Simple.
            bool resolve = Time.unscaledTime >= proNextResolve;
            if (resolve) proNextResolve = Time.unscaledTime + 1f;
            foreach (var player in proRoom.Players.Values) {
                if (player == null || player.Id == proRoom.LocalPlayer.Id) continue;
                if (resolve || !proTargets.TryGetValue (player.Id, out var t) || t == null) {
                    t = AvatarResolver != null ? AvatarResolver (player) : DefaultAvatar (player);
                    proTargets[player.Id] = t;
                    b.SetPlayerParams (player.Id, GetPlayerVolume (player.Id), muted.Contains (player.Id), SpatialBlend, MinDistance, MaxDistance);
                }
                if (t != null) b.SetPlayerPosition (player.Id, t.position + MouthOffset);
            }
            if (listener == null || !listener.isActiveAndEnabled) listener = FindListener ();
            if (listener != null) {
                var lt = listener.transform;
                b.SetListener (lt.position, lt.forward, lt.up);
            }

            b.GetSpeaking (proSpeaking);
            foreach (var id in proSpeaking) {
                if (proSpeakingSet.Add (id)) OnPlayerSpeakingChanged?.Invoke (id, true);
            }
            scratchIds.Clear ();
            foreach (var id in proSpeakingSet) if (!proSpeaking.Contains (id)) scratchIds.Add (id);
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
            if (UsingPro && ProBackend != null) {
                ProBackend.SetPlayerParams (playerId, GetPlayerVolume (playerId), muted.Contains (playerId), SpatialBlend, MinDistance, MaxDistance);
            }
        }

        void DisposePro () {
            ProBackend?.Dispose ();
            ProBackend = null;
        }
    }
}
