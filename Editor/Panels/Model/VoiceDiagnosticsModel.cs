using System;
using System.Collections.Generic;
using SyncVerse.Editor;

namespace SyncVerse.Voice.Editor {
    /// <summary>One remote player as the voice panel shows it.</summary>
    internal struct VoiceSpeakerInfo {
        public ushort PlayerId;
        public string NickName;
        public bool HasSpeaker;
        public bool Speaking;
        public bool Muted;
        public float Volume;
        public int Received;
        public int Lost;
        public int Late;
        public int Underruns;
    }

    /// <summary>A copy of the live voice state taken once per refresh (pure data, so the model is testable without Play Mode).</summary>
    internal struct VoiceSnapshot {
        public bool IsPlaying;
        /// <summary>A SyncVerseVoice exists (in Play Mode: <c>SyncVerseVoice.Instance</c>; in Edit Mode: in the open scene).</summary>
        public bool HasVoice;
        public bool VoiceEnabled;

        public string[] Devices;
        /// <summary>SyncVerseVoice.MicrophoneDevice; empty means the default device.</summary>
        public string SelectedDevice;
        public MicrophoneState MicState;
        public string MicError;
        public int MicSampleRate;
        public float InputLevelDb;
        public float VadThresholdDb;
        public TransmitMode Mode;
        public bool IsTransmitting;
        public bool MuteSelf;
        public bool Deafen;
        public long PacketsSent;
        public long PacketsReceived;
        public VoiceTier ActiveTier;
        public bool ProFellBack;
        public bool WebGLTarget;

        public bool InRoom;
        public string RoomName;
        public int LocalPlayerId;
        public List<VoiceSpeakerInfo> Speakers;
    }

    /// <summary>
    /// The Voice Diagnostics panel's view-model: feed it a snapshot per refresh, read <see cref="State"/>, <see cref="Rows"/>,
    /// the level meter and the speaker list. Pure C#; the window copies SyncVerseVoice state in and draws what comes out.
    /// </summary>
    internal sealed class VoiceDiagnosticsModel {
        public const int HistoryLength = 60;
        /// <summary>The meter shows -60 dBFS (empty) to 0 dBFS (full).</summary>
        public const float MeterFloorDb = -60f;

        readonly RateMeter sent = new RateMeter ();
        readonly RateMeter received = new RateMeter ();
        bool wasPlaying;

        public PanelState State { get; private set; }
        public List<DiagnosticsRow> Rows { get; } = new List<DiagnosticsRow> ();
        public List<VoiceSpeakerInfo> Speakers { get; } = new List<VoiceSpeakerInfo> ();
        public History LevelHistory { get; } = new History (HistoryLength);
        public double SentPerSecond => sent.Rate;
        public double ReceivedPerSecond => received.Rate;
        /// <summary>Whether the mic section (meter, mute, deafen) has live values to show.</summary>
        public bool ShowMicrophone { get; private set; }
        public float Level01 { get; private set; }
        public float Threshold01 { get; private set; }
        public Severity LevelSeverity { get; private set; }

        public void Update (VoiceSnapshot s, double now) {
            State = Select (s);
            Rows.Clear ();
            Speakers.Clear ();
            if (s.IsPlaying != wasPlaying) {
                wasPlaying = s.IsPlaying;
                sent.Reset ();
                received.Reset ();
                LevelHistory.Clear ();
            }
            ShowMicrophone = s.IsPlaying && s.HasVoice;
            if (!ShowMicrophone) {
                Level01 = 0;
                Threshold01 = ToMeter (s.VadThresholdDb);
                LevelSeverity = Severity.Neutral;
                return;
            }

            sent.Add (now, s.PacketsSent);
            received.Add (now, s.PacketsReceived);
            bool running = s.MicState == MicrophoneState.Running;
            Level01 = running ? ToMeter (s.InputLevelDb) : 0;
            Threshold01 = ToMeter (s.VadThresholdDb);
            LevelSeverity = !running || s.MuteSelf ? Severity.Neutral : s.IsTransmitting ? Severity.Good : Severity.Neutral;

            Add ("Microphone", DeviceLabel (s), "The capture device. Set SyncVerseVoice.MicrophoneDevice to pick another one (empty = system default)."
                + (s.Devices != null && s.Devices.Length > 0 ? "\nDevices: " + string.Join (", ", s.Devices) : string.Empty), Severity.Neutral);
            Add ("Mic state", MicStateLabel (s), "Stopped → Requesting (permission prompt) → Running. Failed shows the reason in the banner.", MicSeverity (s.MicState));
            Add ("Input level", running ? FormatDb (s.InputLevelDb) : "-", "Loudness of the last captured frame in dBFS. Speech is usually -35 to -15 dBFS.", Severity.Neutral);
            Add ("Transmit", TransmitLabel (s), "Voice activity sends while the level is above the threshold; push-to-talk while the key is held; open mic always.", Severity.Neutral);
            Add ("Sending", s.MuteSelf ? "muted" : s.IsTransmitting ? "yes" : "no", "Whether your voice is being sent right now.",
                s.MuteSelf ? Severity.Warning : s.IsTransmitting ? Severity.Good : Severity.Neutral);
            Add ("Packets out", DiagnosticsModel.FormatRate (sent.Rate) + " /s", "Voice packets sent per second (50 /s while talking with 20 ms frames). Total: " + s.PacketsSent + ".", Severity.Neutral);
            Add ("Packets in", DiagnosticsModel.FormatRate (received.Rate) + " /s", "Voice packets received per second from all players. Total: " + s.PacketsReceived + ".", Severity.Neutral);
            Add ("Tier", TierLabel (s), "Simple relays Opus through the room server. Pro uses the SyncVerse Cloud media server when the app has it.",
                s.ProFellBack ? Severity.Warning : Severity.Neutral);
            if (s.InRoom) {
                Add ("Room", (string.IsNullOrEmpty (s.RoomName) ? "-" : s.RoomName) + "   you are #" + s.LocalPlayerId, "Voice rides the current SyncVerse room connection.", Severity.Neutral);
            }
            if (s.Speakers != null) Speakers.AddRange (s.Speakers);
        }

        /// <summary>Pushes the mic level into the history; call about four times a second.</summary>
        public void Sample () {
            if (!ShowMicrophone) return;
            LevelHistory.Push (Level01 * 100f);
        }

        public static PanelState Select (VoiceSnapshot s) {
            if (!s.IsPlaying) {
                if (!s.HasVoice) {
                    return Make (PanelKind.Empty, "No voice in this scene",
                        "Add a SyncVerseVoice (GameObject > SyncVerse > Voice Chat), or open the Voice Demo scene from the setup wizard.",
                        PanelAction.AddComponent, "Add Voice Chat");
                }
                if (!s.WebGLTarget && (s.Devices == null || s.Devices.Length == 0)) {
                    return Make (PanelKind.Error, "No microphone found",
                        "Unity sees no recording device. Plug in a microphone or headset (on macOS allow Unity in System Settings > Privacy & Security > Microphone), then reopen this window.",
                        PanelAction.None, null);
                }
                return Make (PanelKind.Empty, "Ready", "Press Play to see the microphone level, who is speaking and the packet rates.", PanelAction.EnterPlayMode, "Enter Play Mode");
            }
            if (!s.HasVoice) {
                return Make (PanelKind.Empty, "Playing, but no voice",
                    "No SyncVerseVoice is running in this scene. Stop Play, then add one (GameObject > SyncVerse > Voice Chat) or open the Voice Demo scene.",
                    PanelAction.OpenWizard, "Open voice setup");
            }
            if (!s.VoiceEnabled) {
                return Make (PanelKind.Empty, "Voice is disabled", "The SyncVerseVoice component (or its GameObject) is disabled. Enable it in the Inspector; keep one per scene.",
                    PanelAction.None, null);
            }
            if (s.MicState == MicrophoneState.Failed) {
                return Make (PanelKind.Error, "The microphone failed", DescribeMicError (s.MicError, s.Devices, s.SelectedDevice), PanelAction.None, null);
            }
            if (s.MicState == MicrophoneState.Requesting) {
                return Make (PanelKind.Waiting, "Waiting for microphone permission", "Allow microphone access in the prompt (browser or OS). Voice starts once it is granted.", PanelAction.None, null);
            }
            if (!s.InRoom) {
                return Make (PanelKind.Waiting, "Waiting for a room",
                    "Voice starts sending once this player joins a SyncVerse room. Window > SyncVerse > Diagnostics shows the connection.",
                    PanelAction.None, null);
            }
            int talking = 0;
            if (s.Speakers != null) foreach (var sp in s.Speakers) if (sp.Speaking) talking++;
            int others = s.Speakers != null ? s.Speakers.Count : 0;
            string who = others == 0 ? "No one else is in the room yet. Join with a second editor or a build to talk."
                : others + (others == 1 ? " other player" : " other players") + (talking > 0 ? ", " + talking + " speaking now." : ", nobody speaking now.");
            string me = s.MuteSelf ? "You are muted. " : s.Deafen ? "You are deafened. " : string.Empty;
            return Make (PanelKind.Live, "Voice on in " + (string.IsNullOrEmpty (s.RoomName) ? "the room" : "\"" + s.RoomName + "\""), me + who, PanelAction.None, null);
        }

        /// <summary>A failed microphone in plain words, with the fix.</summary>
        public static string DescribeMicError (string error, string[] devices, string selected) {
            int count = devices != null ? devices.Length : 0;
            string e = error ?? string.Empty;
            if (count == 0 || e.IndexOf ("No microphone", StringComparison.OrdinalIgnoreCase) >= 0) {
                return "No microphone found. Plug in a microphone or headset and restart Play Mode.";
            }
            if (!string.IsNullOrEmpty (selected) && Array.IndexOf (devices, selected) < 0) {
                return "The device \"" + selected + "\" is not connected. Clear Microphone Device on SyncVerseVoice to use the default ("
                    + devices[0] + "), or set one of: " + string.Join (", ", devices) + ".";
            }
            if (e.IndexOf ("denied", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf ("permission", StringComparison.OrdinalIgnoreCase) >= 0
                || e.IndexOf ("NotAllowed", StringComparison.OrdinalIgnoreCase) >= 0) {
                return "Microphone access was denied. Allow it in the browser or OS privacy settings (macOS: System Settings > Privacy & Security > Microphone), then restart Play Mode.";
            }
            return "The microphone could not start" + (string.IsNullOrEmpty (e) ? "." : " (" + e + ").")
                + " Close other apps that use it or pick another device in SyncVerseVoice.MicrophoneDevice, then restart Play Mode.";
        }

        /// <summary>dBFS to a 0..1 meter position (<see cref="MeterFloorDb"/> .. 0).</summary>
        public static float ToMeter (float db) {
            if (float.IsNaN (db) || db <= MeterFloorDb) return 0f;
            if (db >= 0f) return 1f;
            return (db - MeterFloorDb) / -MeterFloorDb;
        }

        public static string FormatDb (float db) {
            if (float.IsNaN (db) || float.IsInfinity (db) || db < -120f) return "silence";
            return Math.Round (db).ToString ("0", System.Globalization.CultureInfo.InvariantCulture) + " dBFS";
        }

        static string DeviceLabel (VoiceSnapshot s) {
            if (s.WebGLTarget && (s.Devices == null || s.Devices.Length == 0)) return "browser default";
            if (!string.IsNullOrEmpty (s.SelectedDevice)) return s.SelectedDevice;
            return s.Devices != null && s.Devices.Length > 0 ? "default (" + s.Devices[0] + ")" : "none found";
        }

        static string MicStateLabel (VoiceSnapshot s) {
            if (s.MicState == MicrophoneState.Running && s.MicSampleRate > 0) return "Running  " + (s.MicSampleRate / 1000f).ToString ("0.#", System.Globalization.CultureInfo.InvariantCulture) + " kHz";
            return s.MicState.ToString ();
        }

        static Severity MicSeverity (MicrophoneState state) {
            switch (state) {
                case MicrophoneState.Running: return Severity.Good;
                case MicrophoneState.Failed: return Severity.Bad;
                case MicrophoneState.Requesting: return Severity.Warning;
                default: return Severity.Neutral;
            }
        }

        static string TransmitLabel (VoiceSnapshot s) {
            switch (s.Mode) {
                case TransmitMode.VoiceActivity: return "Voice activity, above " + Math.Round (s.VadThresholdDb).ToString ("0", System.Globalization.CultureInfo.InvariantCulture) + " dBFS";
                case TransmitMode.PushToTalk: return "Push-to-talk";
                default: return "Open mic";
            }
        }

        static string TierLabel (VoiceSnapshot s) {
            if (s.ProFellBack) return s.ActiveTier + " (Pro unavailable, fell back)";
            return s.ActiveTier.ToString ();
        }

        void Add (string label, string value, string tooltip, Severity severity) {
            Rows.Add (new DiagnosticsRow { Label = label, Value = value, Tooltip = tooltip, Severity = severity });
        }

        static PanelState Make (PanelKind kind, string title, string message, PanelAction action, string actionLabel) {
            return new PanelState { Kind = kind, Title = title, Message = message, Action = action, ActionLabel = actionLabel ?? string.Empty };
        }

        /// <summary>"#3 Talker123" for a speaker row.</summary>
        public static string SpeakerLabel (VoiceSpeakerInfo s) {
            return "#" + s.PlayerId + (string.IsNullOrEmpty (s.NickName) ? string.Empty : "  " + s.NickName);
        }

        /// <summary>Receive stats for a speaker row's tooltip.</summary>
        public static string SpeakerStats (VoiceSpeakerInfo s) {
            if (!s.HasSpeaker) return "No packets from this player yet.";
            return "Received " + s.Received + " frames, lost " + s.Lost + ", late " + s.Late + ", underruns " + s.Underruns + ". Near zero lost and late is a healthy link.";
        }
    }
}
