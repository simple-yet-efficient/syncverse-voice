using System.Collections.Generic;
using SyncVerse.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace SyncVerse.Voice.Editor {
    /// <summary>
    /// Window > SyncVerse > Voice Diagnostics: the microphone (device, state, live level against the voice activity
    /// threshold), mute and deafen, who is speaking with a per-player mute, and packet rates. Copies SyncVerseVoice state
    /// into a <see cref="VoiceSnapshot"/> eight times a second; <see cref="VoiceDiagnosticsModel"/> decides what to show.
    /// </summary>
    public sealed class VoiceDiagnosticsWindow : EditorWindow {
        const long RefreshMs = 125;

        readonly VoiceDiagnosticsModel model = new VoiceDiagnosticsModel ();
        double lastSample;
        bool builtForDark;
        IVisualElementScheduledItem ticker;
        bool sceneDirty = true;
        bool sceneHasVoice;

        VisualElement bannerHost, micCard, devicesCard, devicesList, speakersCard, speakersList, statsCard;
        PanelStyle.Meter levelMeter;
        Label levelLabel, noSpeakers;
        PanelStyle.Bars levelBars, sentBars, receivedBars;
        Toggle muteToggle, deafenToggle;
        readonly List<PanelStyle.StatRow> statRows = new List<PanelStyle.StatRow> ();
        readonly List<SpeakerRow> speakerRows = new List<SpeakerRow> ();
        readonly History sentHistory = new History (VoiceDiagnosticsModel.HistoryLength);
        readonly History receivedHistory = new History (VoiceDiagnosticsModel.HistoryLength);
        double lastRateSample;
        PanelKind shownKind = (PanelKind) (-1);
        string shownTitle, shownMessage, shownDevices;

        [MenuItem ("Window/SyncVerse/Voice Diagnostics", false, 2011)]
        public static void Open () {
            var w = GetWindow<VoiceDiagnosticsWindow> ();
            w.titleContent = PanelStyle.TitleContent ("Voice Diagnostics");
            w.minSize = new Vector2 (380, 380);
            w.Show ();
        }

        void OnEnable () {
            titleContent = PanelStyle.TitleContent ("Voice Diagnostics");
            EditorApplication.hierarchyChanged += MarkSceneDirty;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        void OnDisable () {
            EditorApplication.hierarchyChanged -= MarkSceneDirty;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        }

        void MarkSceneDirty () => sceneDirty = true;

        void OnPlayModeChanged (PlayModeStateChange change) {
            sceneDirty = true;
            sentHistory.Clear ();
            receivedHistory.Clear ();
            Tick ();
        }

        public void CreateGUI () {
            builtForDark = PanelStyle.IsDark;
            shownKind = (PanelKind) (-1);
            shownDevices = null;
            statRows.Clear ();
            speakerRows.Clear ();
            var scroll = PanelStyle.Root (rootVisualElement, "Voice Diagnostics", "Microphone, speakers and packets", SetupWizardWindow.PackageVersion (typeof (VoiceDiagnosticsWindow)));
            var p = PanelStyle.Colors;

            bannerHost = new VisualElement ();
            scroll.Add (bannerHost);

            // Microphone: level meter with the voice activity threshold, mute / deafen.
            micCard = PanelStyle.Card ();
            micCard.Add (PanelStyle.SectionTitle ("MICROPHONE"));
            var levelRow = PanelStyle.HRow ();
            levelRow.tooltip = "Live input level. The white tick is the voice activity threshold: above it your voice is sent.";
            levelMeter = new PanelStyle.Meter (12);
            levelRow.Add (levelMeter);
            levelLabel = PanelStyle.Text ("-", 11, true);
            levelLabel.style.width = 78;
            levelLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            levelRow.Add (levelLabel);
            micCard.Add (levelRow);
            var toggles = PanelStyle.HRow ();
            toggles.style.marginTop = PanelStyle.S2;
            muteToggle = new Toggle ("Mute myself") { tooltip = "SyncVerseVoice.MuteSelf: stop sending your voice. Others stay audible." };
            muteToggle.RegisterValueChangedCallback (e => { var v = SyncVerseVoice.Instance; if (v != null) v.MuteSelf = e.newValue; });
            StyleToggle (muteToggle);
            toggles.Add (muteToggle);
            deafenToggle = new Toggle ("Deafen") { tooltip = "SyncVerseVoice.Deafen: silence every other player locally." };
            deafenToggle.RegisterValueChangedCallback (e => { var v = SyncVerseVoice.Instance; if (v != null) v.Deafen = e.newValue; });
            StyleToggle (deafenToggle);
            toggles.Add (deafenToggle);
            micCard.Add (toggles);
            var charts = PanelStyle.HRow ();
            charts.style.marginTop = PanelStyle.S2;
            charts.style.alignItems = Align.FlexStart;
            levelBars = new PanelStyle.Bars ("Level, 15 s", p.Accent, VoiceDiagnosticsModel.HistoryLength, 100, "Input level over the last 15 seconds (0 = -60 dBFS, full = 0 dBFS).");
            sentBars = new PanelStyle.Bars ("Packets out /s", p.Good, VoiceDiagnosticsModel.HistoryLength, 10, "Voice packets sent per second, one bar per second.");
            receivedBars = new PanelStyle.Bars ("Packets in /s", p.Warning, VoiceDiagnosticsModel.HistoryLength, 10, "Voice packets received per second, one bar per second.");
            receivedBars.style.marginRight = 0;
            charts.Add (levelBars);
            charts.Add (sentBars);
            charts.Add (receivedBars);
            micCard.Add (charts);
            scroll.Add (micCard);

            // Devices (Edit Mode): what Unity can record from.
            devicesCard = PanelStyle.Card ();
            devicesCard.Add (PanelStyle.SectionTitle ("RECORDING DEVICES"));
            devicesList = new VisualElement ();
            devicesCard.Add (devicesList);
            scroll.Add (devicesCard);

            // Speakers: one row per remote player.
            speakersCard = PanelStyle.Card ();
            speakersCard.Add (PanelStyle.SectionTitle ("PLAYERS"));
            noSpeakers = PanelStyle.MutedText ("No other players in the room yet. Join from a second editor or a build to talk.");
            speakersCard.Add (noSpeakers);
            speakersList = new VisualElement ();
            speakersCard.Add (speakersList);
            scroll.Add (speakersCard);

            statsCard = PanelStyle.Card ();
            statsCard.Add (PanelStyle.SectionTitle ("VOICE"));
            scroll.Add (statsCard);

            var foot = PanelStyle.HRow ();
            foot.style.marginTop = PanelStyle.S1;
            foot.Add (PanelStyle.SecondaryButton ("Voice Setup", VoicePanels.OpenSetup, "Server connection and the Voice Demo scene."));
            foot.Add (PanelStyle.SecondaryButton ("Room Diagnostics", DiagnosticsWindow.Open, "Connection, ping and traffic of the room voice rides on."));
            scroll.Add (foot);

            // CreateGUI runs again on a skin change; the root keeps its scheduler, so start the refresh only once.
            if (ticker == null) ticker = rootVisualElement.schedule.Execute (Tick).Every (RefreshMs);
            Tick ();
        }

        static void StyleToggle (Toggle t) {
            t.style.marginRight = PanelStyle.S4;
            t.labelElement.style.minWidth = 0;
            t.labelElement.style.marginRight = PanelStyle.S1;
        }

        void Tick () {
            if (bannerHost == null) return;
            if (builtForDark != PanelStyle.IsDark) {
                CreateGUI ();
                return;
            }
            double now = EditorApplication.timeSinceStartup;
            var snap = Snapshot ();
            model.Update (snap, now);
            if (now - lastSample >= 0.25) {
                lastSample = now;
                model.Sample ();
            }
            if (now - lastRateSample >= 1.0) {
                lastRateSample = now;
                if (model.ShowMicrophone) {
                    sentHistory.Push ((float) model.SentPerSecond);
                    receivedHistory.Push ((float) model.ReceivedPerSecond);
                }
            }
            Draw (snap);
        }

        /// <summary>A SyncVerseVoice in the open scenes, active or not; searched again only after the hierarchy changes.</summary>
        bool SceneHasVoice () {
            if (sceneDirty) {
                sceneDirty = false;
#if UNITY_2023_1_OR_NEWER
                sceneHasVoice = Object.FindFirstObjectByType<SyncVerseVoice> (FindObjectsInactive.Include) != null;
#else
                sceneHasVoice = Object.FindObjectOfType<SyncVerseVoice> (true) != null;
#endif
            }
            return sceneHasVoice;
        }

        VoiceSnapshot Snapshot () {
            var s = new VoiceSnapshot {
                IsPlaying = EditorApplication.isPlaying,
                Devices = Devices (),
                VadThresholdDb = -40f,
                WebGLTarget = EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL,
            };
            if (!s.IsPlaying) {
                s.HasVoice = SceneHasVoice ();
                return s;
            }

            var voice = SyncVerseVoice.Instance;
            if (voice == null) {
                // Instance is set in Awake, so a voice on an inactive GameObject (or one disabled since) shows up only in a scene search.
                s.HasVoice = SceneHasVoice ();
                s.VoiceEnabled = false;
                return s;
            }
            sceneDirty = true;
            s.HasVoice = true;
            s.VoiceEnabled = voice.isActiveAndEnabled;
            s.SelectedDevice = voice.MicrophoneDevice;
            s.MicState = voice.MicrophoneState;
            s.MicError = voice.Microphone?.Error;
            s.MicSampleRate = voice.Microphone != null && voice.MicrophoneState == MicrophoneState.Running ? voice.Microphone.SampleRate : 0;
            s.InputLevelDb = voice.InputLevelDb;
            s.VadThresholdDb = voice.VadThresholdDb;
            s.Mode = voice.Mode;
            s.IsTransmitting = voice.IsTransmitting;
            s.MuteSelf = voice.MuteSelf;
            s.Deafen = voice.Deafen;
            s.PacketsSent = voice.PacketsSent;
            s.PacketsReceived = voice.PacketsReceived;
            s.ActiveTier = voice.ActiveTier;
            s.ProFellBack = voice.ProFellBack;

            var room = SyncVerseRoom.Current;
            if (room != null && room.IsJoined) {
                s.InRoom = true;
                s.RoomName = room.Info?.Name;
                s.LocalPlayerId = room.LocalPlayer != null ? room.LocalPlayer.Id : 0;
                s.Speakers = new List<VoiceSpeakerInfo> ();
                foreach (var player in room.Players.Values) {
                    if (player.IsLocal) continue;
                    var info = new VoiceSpeakerInfo {
                        PlayerId = player.Id,
                        NickName = player.NickName,
                        Speaking = voice.IsPlayerSpeaking (player.Id),
                        Muted = voice.IsPlayerMuted (player.Id),
                        Volume = voice.GetPlayerVolume (player.Id),
                    };
                    if (voice.Speakers.TryGetValue (player.Id, out var sp) && sp != null && sp.Jitter != null) {
                        info.HasSpeaker = true;
                        info.Received = sp.Jitter.Received;
                        info.Lost = sp.Jitter.LostFrames;
                        info.Late = sp.Jitter.Late;
                        info.Underruns = sp.Jitter.Underruns;
                    }
                    s.Speakers.Add (info);
                }
                s.Speakers.Sort ((a, b) => a.PlayerId.CompareTo (b.PlayerId));
            }
            return s;
        }

        /// <summary>Microphone.devices, read at most every 2 s (and on focus) so the panel does not poll the OS each tick.</summary>
        string[] Devices () {
            double now = EditorApplication.timeSinceStartup;
            if (devices == null || now - devicesAt > DevicesRefreshSeconds) {
                devicesAt = now;
                try {
                    devices = UnityEngine.Microphone.devices;
                } catch (System.Exception) {
                    devices = new string[0];
                }
            }
            return devices;
        }

        const double DevicesRefreshSeconds = 2;
        string[] devices;
        double devicesAt;

        void OnFocus () => devices = null;

        void Draw (VoiceSnapshot snap) {
            var p = PanelStyle.Colors;
            var state = model.State;
            if (state.Kind != shownKind || state.Title != shownTitle || state.Message != shownMessage) {
                shownKind = state.Kind;
                shownTitle = state.Title;
                shownMessage = state.Message;
                bannerHost.Clear ();
                bannerHost.Add (PanelStyle.StateBanner (state, () => Run (state.Action)));
            }

            // Edit Mode: the device list, so a missing microphone shows before Play.
            bool showDevices = !snap.IsPlaying && snap.HasVoice;
            devicesCard.style.display = showDevices ? DisplayStyle.Flex : DisplayStyle.None;
            if (showDevices) {
                string key = snap.Devices != null ? string.Join ("\n", snap.Devices) : string.Empty;
                if (key != shownDevices) {
                    shownDevices = key;
                    devicesList.Clear ();
                    if (snap.Devices == null || snap.Devices.Length == 0) {
                        devicesList.Add (PanelStyle.MutedText (snap.WebGLTarget ? "WebGL: the browser asks for the microphone when the page starts it." : "None found."));
                    }
                    for (int i = 0; snap.Devices != null && i < snap.Devices.Length; i++) {
                        var row = PanelStyle.HRow ();
                        row.style.minHeight = 18;
                        var dot = PanelStyle.Dot (i == 0 ? p.Good : p.Muted, 7);
                        dot.style.marginRight = 6;
                        row.Add (dot);
                        row.Add (PanelStyle.Text (snap.Devices[i] + (i == 0 ? "   (default)" : string.Empty), 12));
                        row.tooltip = "Set SyncVerseVoice.MicrophoneDevice to this name to use it; leave it empty for the default.";
                        devicesList.Add (row);
                    }
                }
            }

            bool live = model.ShowMicrophone;
            micCard.style.display = live ? DisplayStyle.Flex : DisplayStyle.None;
            statsCard.style.display = live ? DisplayStyle.Flex : DisplayStyle.None;
            speakersCard.style.display = live && snap.InRoom ? DisplayStyle.Flex : DisplayStyle.None;
            if (!live) return;

            levelMeter.Set (model.Level01, model.LevelSeverity == Severity.Good ? p.Good : p.Accent);
            bool vad = snap.Mode == TransmitMode.VoiceActivity;
            levelMeter.SetMarker (vad ? model.Threshold01 : -1, PanelStyle.IsDark ? Color.white : Color.black);
            levelLabel.text = snap.MicState == MicrophoneState.Running ? VoiceDiagnosticsModel.FormatDb (snap.InputLevelDb) : snap.MicState.ToString ();
            levelLabel.style.color = model.LevelSeverity == Severity.Good ? p.Good : StyleKeyword.Null;
            if (muteToggle.value != snap.MuteSelf) muteToggle.SetValueWithoutNotify (snap.MuteSelf);
            if (deafenToggle.value != snap.Deafen) deafenToggle.SetValueWithoutNotify (snap.Deafen);
            levelBars.Set (model.LevelHistory, snap.MicState == MicrophoneState.Running ? VoiceDiagnosticsModel.FormatDb (snap.InputLevelDb) : "-");
            sentBars.Set (sentHistory, DiagnosticsModel.FormatRate (model.SentPerSecond));
            receivedBars.Set (receivedHistory, DiagnosticsModel.FormatRate (model.ReceivedPerSecond));

            while (statRows.Count < model.Rows.Count) {
                var row = new PanelStyle.StatRow ();
                statRows.Add (row);
                statsCard.Add (row);
            }
            for (int i = 0; i < statRows.Count; i++) {
                bool used = i < model.Rows.Count;
                statRows[i].style.display = used ? DisplayStyle.Flex : DisplayStyle.None;
                if (used) statRows[i].Set (model.Rows[i]);
            }

            var speakers = model.Speakers;
            noSpeakers.style.display = speakers.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            while (speakerRows.Count < speakers.Count) {
                var row = new SpeakerRow ();
                speakerRows.Add (row);
                speakersList.Add (row);
            }
            for (int i = 0; i < speakerRows.Count; i++) {
                bool used = i < speakers.Count;
                speakerRows[i].style.display = used ? DisplayStyle.Flex : DisplayStyle.None;
                if (used) speakerRows[i].Set (speakers[i]);
            }
        }

        static void Run (PanelAction action) {
            switch (action) {
                case PanelAction.OpenWizard:
                    VoicePanels.OpenSetup ();
                    break;
                case PanelAction.EnterPlayMode:
                    EditorApplication.isPlaying = true;
                    break;
                case PanelAction.AddComponent:
                    VoicePanels.AddVoiceToScene ();
                    break;
                case PanelAction.OpenSampleScene:
                    SampleScenes.Open (SampleScenes.FindScene (VoicePanels.Sample));
                    break;
            }
        }

        /// <summary>A remote player: speaking light, name, receive stats in the tooltip and a mute toggle.</summary>
        sealed class SpeakerRow : VisualElement {
            readonly VisualElement dot;
            readonly Label nameLabel;
            readonly Label pill;
            readonly Toggle mute;
            ushort playerId;

            public SpeakerRow () {
                style.flexDirection = FlexDirection.Row;
                style.alignItems = Align.Center;
                style.minHeight = 22;
                dot = PanelStyle.Dot (PanelStyle.Colors.Muted, 9);
                dot.style.marginRight = PanelStyle.S2;
                Add (dot);
                nameLabel = PanelStyle.Text (string.Empty, 12);
                nameLabel.style.flexGrow = 1;
                nameLabel.style.flexShrink = 1;
                Add (nameLabel);
                pill = PanelStyle.Pill ("SPEAKING", PanelStyle.Colors.Good);
                pill.style.marginRight = PanelStyle.S2;
                Add (pill);
                mute = new Toggle ("Mute") { tooltip = "Mute this player for you only (SyncVerseVoice.SetPlayerMuted)." };
                mute.labelElement.style.minWidth = 0;
                mute.labelElement.style.marginRight = PanelStyle.S1;
                mute.RegisterValueChangedCallback (e => {
                    var v = SyncVerseVoice.Instance;
                    if (v != null) v.SetPlayerMuted (playerId, e.newValue);
                });
                Add (mute);
            }

            public void Set (VoiceSpeakerInfo info) {
                var p = PanelStyle.Colors;
                playerId = info.PlayerId;
                nameLabel.text = VoiceDiagnosticsModel.SpeakerLabel (info);
                tooltip = VoiceDiagnosticsModel.SpeakerStats (info);
                dot.style.backgroundColor = info.Muted ? p.Bad : info.Speaking ? p.Good : p.Muted;
                pill.style.display = info.Speaking && !info.Muted ? DisplayStyle.Flex : DisplayStyle.None;
                if (mute.value != info.Muted) mute.SetValueWithoutNotify (info.Muted);
            }
        }
    }
}
