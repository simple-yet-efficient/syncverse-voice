using System;
using System.Collections.Generic;
using UnityEngine;

namespace SyncVerse.Voice {
    public enum TransmitMode {
        /// <summary>Send while the voice activity detector hears speech.</summary>
        VoiceActivity,
        /// <summary>Send while <see cref="SyncVerseVoice.PushToTalkHeld"/> (or the legacy key) is down.</summary>
        PushToTalk,
        /// <summary>Always send while unmuted (testing, or with your own gating).</summary>
        OpenMic,
    }

    /// <summary>
    /// Drop-in voice chat for a SyncVerse room. Put one on a GameObject in your scene; it follows
    /// <see cref="SyncVerseRoom.Current"/>, captures the microphone, encodes Opus, sends through
    /// <see cref="Transport"/> and plays every other player through a spatial <see cref="VoiceSpeaker"/> that
    /// follows their avatar. When the room's tier is Pro (<see cref="ActiveTier"/>) it captures and sends through
    /// WebRTC and the SyncVerse voice server instead, and still plays Simple packets from anyone in the room who runs
    /// Simple (Runtime/Pro/SyncVerseVoice.Pro.cs).
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu ("SyncVerse/Voice/SyncVerse Voice")]
    public sealed partial class SyncVerseVoice : MonoBehaviour {
        public static SyncVerseVoice Instance { get; private set; }

        [Header ("Transmit")]
        public TransmitMode Mode = TransmitMode.VoiceActivity;
#if ENABLE_LEGACY_INPUT_MANAGER
        [Tooltip ("Push-to-talk key (legacy Input Manager). With the Input System, set PushToTalkHeld from your own action.")]
        public KeyCode PushToTalkKey = KeyCode.V;
#endif
        /// <summary>Set from your input code for push-to-talk (ORed with the legacy key).</summary>
        [NonSerialized] public bool PushToTalkHeld;
        public bool MuteSelf;
        /// <summary>Silences every remote player locally.</summary>
        public bool Deafen;
        [Tooltip ("Speech threshold in dBFS for VoiceActivity mode.")]
        [Range (-70f, -10f)] public float VadThresholdDb = -40f;
        [Tooltip ("How long to keep sending after speech stops, in ms.")]
        [Range (0, 1000)] public int VadHangoverMs = 300;

        [Header ("Microphone")]
        public bool AutoStartMicrophone = true;
        [Tooltip ("Empty = default device. On WebGL a browser deviceId (enumerateDevices); change it at runtime with SetMicrophoneDevice.")]
        public string MicrophoneDevice = "";

        [Header ("Playback")]
        [Range (0f, 1f)] public float SpatialBlend = 1f;
        public float MinDistance = 1f;
        public float MaxDistance = 30f;
        public AudioRolloffMode Rolloff = AudioRolloffMode.Logarithmic;
        public UnityEngine.Audio.AudioMixerGroup OutputMixerGroup;
        [Tooltip ("Only views with this tag count as a player's avatar (empty = any view the player owns).")]
        public string AvatarTag = "";
        public Vector3 MouthOffset = new Vector3 (0f, 1.6f, 0f);

        [Header ("Codec")]
        public VoiceSettings Settings = new VoiceSettings ();

        /// <summary>Maps a player to the transform their voice plays from. Default: their first owned view (see <see cref="AvatarTag"/>).</summary>
        public Func<Player, Transform> AvatarResolver;
        /// <summary>Replace before Start to use another transport (for example WebRTC).</summary>
        public IVoiceTransport Transport;
        /// <summary>Replace before Start to use another Opus build.</summary>
        public IVoiceCodecFactory CodecFactory = new ConcentusCodecFactory ();
        /// <summary>Replace before Start to capture from elsewhere (a file, a test tone).</summary>
        public IMicrophoneSource Microphone;

        /// <summary>Raised when local transmission starts or stops.</summary>
        public event Action<bool> OnTransmitChanged;
        /// <summary>(playerId, speaking) when a remote player starts or stops being heard.</summary>
        public event Action<ushort, bool> OnPlayerSpeakingChanged;
        public event Action<string> OnMicrophoneError;

        public bool IsTransmitting { get; private set; }
        /// <summary>Microphone level of the last frame, dBFS. Use it for a mic meter.</summary>
        public float InputLevelDb => vad.LevelDb;
        public MicrophoneState MicrophoneState => Microphone?.State ?? MicrophoneState.Stopped;
        public IReadOnlyDictionary<ushort, VoiceSpeaker> Speakers => speakers;
        /// <summary>Packets sent since start (for stats overlays).</summary>
        public int PacketsSent { get; private set; }
        public int PacketsReceived { get; private set; }

        readonly VoiceActivityDetector vad = new VoiceActivityDetector ();
        readonly Dictionary<ushort, VoiceSpeaker> speakers = new Dictionary<ushort, VoiceSpeaker> ();
        readonly Dictionary<ushort, float> volumes = new Dictionary<ushort, float> ();
        readonly HashSet<ushort> muted = new HashSet<ushort> ();
        readonly Dictionary<ushort, bool> speaking = new Dictionary<ushort, bool> ();
        readonly List<ushort> scratchIds = new List<ushort> ();

        IVoiceEncoder encoder;
        LinearResampler captureResampler;
        PcmRingBuffer captureRing;
        float[] micBuffer = new float[4096];
        float[] resampledBuffer = new float[4096];
        float[] frame;
        byte[] encodeBuffer = new byte[VoicePacketCodec.MaxFrameBytes];
        readonly List<byte[]> pendingFrames = new List<byte[]> ();
        ushort pendingFirstSeq;
        ushort nextSeq;
        bool micStartRequested;
        bool micErrorReported;
        SyncVerseRoom room;
        float nextResolve;
        AudioListener listener;

        void Awake () {
            if (Instance != null && Instance != this) {
                Debug.LogWarning ("[SyncVerse Voice] A second SyncVerseVoice was disabled; keep one per scene.");
                enabled = false;
                return;
            }
            Instance = this;
        }

        void Start () {
            Settings.Validate ();
            if (Transport == null) Transport = new RoomRelayTransport { StalePacketMs = Settings.StalePacketMs };
            Transport.PacketReceived += HandlePacket;
            Microphone ??= MicrophoneSources.CreateDefault ();
            encoder = CodecFactory.CreateEncoder (Settings);
            frame = new float[encoder.FrameSamples];
            captureRing = new PcmRingBuffer (Settings.SampleRate); // 1 s
        }

        void OnDestroy () {
            if (Instance == this) Instance = null;
            DisposePro ();
            Microphone?.Stop ();
            if (Transport != null) {
                Transport.PacketReceived -= HandlePacket;
                Transport.Dispose ();
            }
            encoder?.Dispose ();
            foreach (var s in speakers.Values) if (s != null) Destroy (s.gameObject);
            speakers.Clear ();
        }

        // ---- public API ------------------------------------------------------------

        public void StartMicrophone () {
            micStartRequested = true;
            micErrorReported = false;
            if (UsingPro) return; // Pro captures through its backend (see SyncProFrame)
            Microphone?.Start (MicrophoneDevice);
        }

        /// <summary>
        /// Picks the capture device: a name from <c>UnityEngine.Microphone.devices</c>, or on WebGL a browser
        /// <c>MediaDeviceInfo.deviceId</c>; null or empty = the default. If the microphone is on it restarts on the new
        /// device at once (mute and push-to-talk are kept). Relay voice only: Voice Pro keeps its own input.
        /// </summary>
        public void SetMicrophoneDevice (string device) {
            device ??= "";
            if (device == MicrophoneDevice) return;
            MicrophoneDevice = device;
            if (!micStartRequested || UsingPro) return;
            StopMicrophone ();
            StartMicrophone ();
        }

        public void StopMicrophone () {
            micStartRequested = false;
            Microphone?.Stop ();
            captureResampler = null;
            captureRing?.Clear ();
            vad.Reset (); // the level meter reads silence instead of the last frame
            EndTransmission ();
        }

        public void SetPlayerVolume (ushort playerId, float volume) {
            volumes[playerId] = Mathf.Clamp (volume, 0f, 2f);
            if (speakers.TryGetValue (playerId, out var s) && s != null) { s.Volume = volumes[playerId]; s.ApplyAudio (Snapshot ()); }
            ApplyProPlayer (playerId);
        }

        public float GetPlayerVolume (ushort playerId) {
            return volumes.TryGetValue (playerId, out var v) ? v : 1f;
        }

        public void SetPlayerMuted (ushort playerId, bool mute) {
            if (mute) muted.Add (playerId); else muted.Remove (playerId);
            if (speakers.TryGetValue (playerId, out var s) && s != null) {
                s.Muted = mute;
                if (mute) s.Jitter.Reset ();
                s.ApplyAudio (Snapshot ());
            }
            ApplyProPlayer (playerId);
        }

        public bool IsPlayerMuted (ushort playerId) {
            return muted.Contains (playerId);
        }

        public bool IsPlayerSpeaking (ushort playerId) {
            if (UsingPro && proSpeakingSet.Contains (playerId)) return true;
            return speakers.TryGetValue (playerId, out var s) && s != null && s.IsSpeaking;
        }

        /// <summary>Re-applies spatial settings to every speaker after you changed them at runtime.</summary>
        public void ApplyPlaybackSettings () {
            var snap = Snapshot ();
            foreach (var s in speakers.Values) if (s != null) s.ApplyAudio (snap);
        }

        // ---- loop ------------------------------------------------------------------

        void Update () {
            var current = SyncVerseRoom.Current;
            UpdateTier (current);
            bool pro = UpdatePro (current);
            if (current != room) {
                room = current;
                ClearSpeakers ();
                EndTransmission ();
            }
            // Receiving Simple runs in both tiers, so a player who had to fall back to Simple is still heard. Only a
            // Simple client captures, sends, and spawns its voice peer.
            if (Transport is RoomRelayTransport relay) relay.SpawnLocalPeer = !pro;
            Transport.Update (room);
            if (!pro) Capture ();
            MaintainSpeakers ();
            UpdateListener ();
        }

        void Capture () {
            if (Microphone == null) return;
            if (AutoStartMicrophone && !micStartRequested) StartMicrophone ();
            Microphone.Update ();
            if (Microphone.State == MicrophoneState.Failed) {
                if (!micErrorReported) {
                    micErrorReported = true;
                    Debug.LogWarning ("[SyncVerse Voice] Microphone: " + Microphone.Error);
                    OnMicrophoneError?.Invoke (Microphone.Error);
                }
                return;
            }
            if (Microphone.State != MicrophoneState.Running) return;
            if (captureResampler == null || captureResampler.InputRate != Microphone.SampleRate) {
                captureResampler = new LinearResampler (Microphone.SampleRate, Settings.SampleRate);
            }
            int guard = 0;
            int n;
            while ((n = Microphone.Read (micBuffer, 0, micBuffer.Length)) > 0 && guard++ < 8) {
                int need = captureResampler.MaxOutput (n);
                if (resampledBuffer.Length < need) resampledBuffer = new float[need];
                int m = captureResampler.Process (micBuffer, 0, n, resampledBuffer, 0);
                captureRing.Write (resampledBuffer, 0, m);
            }
            vad.ThresholdDb = VadThresholdDb;
            vad.HangoverFrames = Mathf.Max (0, VadHangoverMs / Settings.FrameMs);
            while (captureRing.Count >= frame.Length) {
                captureRing.Read (frame, 0, frame.Length);
                bool voice = vad.Process (frame, 0, frame.Length);
                bool want = !MuteSelf && Transport.IsReady && WantsToTransmit (voice);
                if (want || IsTransmitting) EncodeFrame (end: !want);
                SetTransmitting (want);
            }
        }

        bool WantsToTransmit (bool voice) {
            switch (Mode) {
                case TransmitMode.OpenMic: return true;
                case TransmitMode.PushToTalk:
                    bool held = PushToTalkHeld;
#if ENABLE_LEGACY_INPUT_MANAGER
                    held |= PushToTalkKey != KeyCode.None && Input.GetKey (PushToTalkKey);
#endif
                    return held;
                default: return voice;
            }
        }

        void EncodeFrame (bool end) {
            int len = encoder.Encode (frame, 0, encodeBuffer, 0, encodeBuffer.Length);
            if (len <= 0) return;
            var data = new byte[len];
            Buffer.BlockCopy (encodeBuffer, 0, data, 0, len);
            if (pendingFrames.Count == 0) pendingFirstSeq = nextSeq;
            pendingFrames.Add (data);
            nextSeq = unchecked ((ushort) (nextSeq + 1));
            if (end || pendingFrames.Count >= Settings.FramesPerPacket) Flush (end);
        }

        void Flush (bool end) {
            if (pendingFrames.Count == 0) return;
            var packet = new VoicePacket {
                EndOfSpeech = end,
                Codec = Settings.CodecId,
                FirstSequence = pendingFirstSeq,
                SenderTimeMs = room != null && room.HasServerTime ? Math.Max (1u, room.ServerTimeMs) : 0u,
                Frames = pendingFrames.ToArray (),
            };
            pendingFrames.Clear ();
            Transport.Send (packet);
            PacketsSent++;
        }

        void EndTransmission () {
            pendingFrames.Clear ();
            SetTransmitting (false);
        }

        void SetTransmitting (bool value) {
            if (IsTransmitting == value) return;
            IsTransmitting = value;
            OnTransmitChanged?.Invoke (value);
        }

        // ---- receiving -------------------------------------------------------------

        void HandlePacket (ushort senderId, VoicePacket packet) {
            if (room == null || !room.IsJoined || senderId == room.LocalPlayer.Id) return;
            if (!room.Players.ContainsKey (senderId)) return;
            PacketsReceived++;
            if (Deafen || muted.Contains (senderId)) return;
            if (!speakers.TryGetValue (senderId, out var speaker) || speaker == null) speaker = CreateSpeaker (senderId);
            speaker.Receive (packet);
        }

        VoiceSpeaker CreateSpeaker (ushort playerId) {
            var go = new GameObject ("Voice #" + playerId);
            go.transform.SetParent (transform, false);
            var speaker = go.AddComponent<VoiceSpeaker> ();
            speaker.Offset = MouthOffset;
            speaker.Volume = GetPlayerVolume (playerId);
            speaker.Muted = muted.Contains (playerId);
            speaker.Init (playerId, Settings, CodecFactory, Snapshot ());
            speakers[playerId] = speaker;
            ResolveTarget (speaker);
            return speaker;
        }

        void MaintainSpeakers () {
            bool resolve = Time.unscaledTime >= nextResolve;
            if (resolve) nextResolve = Time.unscaledTime + 1f;
            scratchIds.Clear ();
            foreach (var pair in speakers) {
                var s = pair.Value;
                if (s == null || room == null || !room.Players.ContainsKey (pair.Key)) { scratchIds.Add (pair.Key); continue; }
                if (resolve && s.Target == null) ResolveTarget (s);
                bool now = s.IsSpeaking;
                speaking.TryGetValue (pair.Key, out var before);
                if (now != before) {
                    speaking[pair.Key] = now;
                    OnPlayerSpeakingChanged?.Invoke (pair.Key, now);
                }
            }
            for (int i = 0; i < scratchIds.Count; i++) {
                var id = scratchIds[i];
                if (speakers.TryGetValue (id, out var s) && s != null) Destroy (s.gameObject);
                speakers.Remove (id);
                if (speaking.TryGetValue (id, out var was) && was) OnPlayerSpeakingChanged?.Invoke (id, false);
                speaking.Remove (id);
            }
        }

        void ClearSpeakers () {
            foreach (var s in speakers.Values) if (s != null) Destroy (s.gameObject);
            speakers.Clear ();
            // Leaving a room mid-sentence: tell listeners those players stopped, or their indicators stay lit.
            scratchIds.Clear ();
            foreach (var pair in speaking) if (pair.Value) scratchIds.Add (pair.Key);
            speaking.Clear ();
            for (int i = 0; i < scratchIds.Count; i++) OnPlayerSpeakingChanged?.Invoke (scratchIds[i], false);
        }

        void ResolveTarget (VoiceSpeaker speaker) {
            if (room == null || !room.Players.TryGetValue (speaker.PlayerId, out var player)) return;
            speaker.Target = AvatarResolver != null ? AvatarResolver (player) : DefaultAvatar (player);
        }

        Transform DefaultAvatar (Player player) {
            Transform fallback = null;
            foreach (var view in room.Views.Values) {
                if (view == null || view.OwnerId != player.Id || view.IsSceneView) continue;
                if (view.GetComponent<VoicePeer> () != null) continue;
                if (string.IsNullOrEmpty (AvatarTag)) return view.transform;
                if (view.CompareTag (AvatarTag)) return view.transform;
                if (fallback == null) fallback = view.transform;
            }
            return string.IsNullOrEmpty (AvatarTag) ? fallback : null;
        }

        void UpdateListener () {
            if (!WebGLVoiceBridge.IsAvailable) return;
            if (listener == null || !listener.isActiveAndEnabled) listener = FindListener ();
            if (listener == null) return;
            var t = listener.transform;
            Vector3 p = t.position, f = t.forward, u = t.up;
            WebGLVoiceBridge.SetListener (p.x, p.y, p.z, f.x, f.y, f.z, u.x, u.y, u.z);
        }

        static AudioListener FindListener () {
#if UNITY_2023_1_OR_NEWER
            return FindFirstObjectByType<AudioListener> ();
#else
            return FindObjectOfType<AudioListener> ();
#endif
        }

        AudioSettingsSnapshot Snapshot () {
            return new AudioSettingsSnapshot {
                SpatialBlend = SpatialBlend,
                MinDistance = MinDistance,
                MaxDistance = MaxDistance,
                Rolloff = Rolloff,
                Mixer = OutputMixerGroup,
            };
        }
    }
}
