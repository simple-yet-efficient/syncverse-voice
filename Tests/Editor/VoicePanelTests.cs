using System.Collections.Generic;
using NUnit.Framework;
using SyncVerse.Editor;
using SyncVerse.Voice.Editor;

namespace SyncVerse.Voice.Tests {
    public class VoicePanelTests {
        static readonly string[] OneMic = { "USB Mic" };

        static VoiceSnapshot Live (int others = 0, int speaking = 0) {
            var speakers = new List<VoiceSpeakerInfo> ();
            for (int i = 0; i < others; i++) {
                speakers.Add (new VoiceSpeakerInfo { PlayerId = (ushort) (i + 2), NickName = "P" + i, Speaking = i < speaking });
            }
            return new VoiceSnapshot {
                IsPlaying = true, HasVoice = true, VoiceEnabled = true, Devices = OneMic, MicState = MicrophoneState.Running,
                MicSampleRate = 48000, InputLevelDb = -20f, VadThresholdDb = -40f, Mode = TransmitMode.VoiceActivity,
                IsTransmitting = true, InRoom = true, RoomName = "voice-demo", LocalPlayerId = 1, Speakers = speakers,
            };
        }

        [Test]
        public void EditModeWithoutVoiceOffersToAddIt () {
            var state = VoiceDiagnosticsModel.Select (new VoiceSnapshot { Devices = OneMic });
            Assert.AreEqual (PanelKind.Empty, state.Kind);
            Assert.AreEqual (PanelAction.AddComponent, state.Action);
            Assert.AreEqual ("Add Voice Chat", state.ActionLabel);
        }

        [Test]
        public void EditModeWithoutDevicesIsAnError_ExceptOnWebGL () {
            var s = new VoiceSnapshot { HasVoice = true, Devices = new string[0] };
            var state = VoiceDiagnosticsModel.Select (s);
            Assert.AreEqual (PanelKind.Error, state.Kind);
            StringAssert.Contains ("Plug in a microphone", state.Message);

            s.WebGLTarget = true;
            Assert.AreEqual (PanelAction.EnterPlayMode, VoiceDiagnosticsModel.Select (s).Action);
        }

        [Test]
        public void EditModeReadyOffersPlay () {
            var state = VoiceDiagnosticsModel.Select (new VoiceSnapshot { HasVoice = true, Devices = OneMic });
            Assert.AreEqual (PanelKind.Empty, state.Kind);
            Assert.AreEqual (PanelAction.EnterPlayMode, state.Action);
        }

        [Test]
        public void PlayModeStatesInOrder () {
            var s = Live ();
            s.HasVoice = false;
            Assert.AreEqual (PanelAction.OpenWizard, VoiceDiagnosticsModel.Select (s).Action);

            s = Live ();
            s.VoiceEnabled = false;
            Assert.AreEqual ("Voice is disabled", VoiceDiagnosticsModel.Select (s).Title);

            s = Live ();
            s.MicState = MicrophoneState.Failed;
            s.MicError = "Microphone.Start failed";
            var failed = VoiceDiagnosticsModel.Select (s);
            Assert.AreEqual (PanelKind.Error, failed.Kind);
            StringAssert.DoesNotContain ("Exception", failed.Message);

            s = Live ();
            s.MicState = MicrophoneState.Requesting;
            Assert.AreEqual (PanelKind.Waiting, VoiceDiagnosticsModel.Select (s).Kind);

            s = Live ();
            s.InRoom = false;
            Assert.AreEqual ("Waiting for a room", VoiceDiagnosticsModel.Select (s).Title);
        }

        [Test]
        public void LiveStateCountsPlayersAndSpeakers () {
            var state = VoiceDiagnosticsModel.Select (Live (3, 1));
            Assert.AreEqual (PanelKind.Live, state.Kind);
            Assert.AreEqual ("Voice on in \"voice-demo\"", state.Title);
            Assert.AreEqual ("3 other players, 1 speaking now.", state.Message);

            var alone = VoiceDiagnosticsModel.Select (Live ());
            StringAssert.Contains ("No one else", alone.Message);

            var muted = Live (1);
            muted.MuteSelf = true;
            Assert.AreEqual ("You are muted. 1 other player, nobody speaking now.", VoiceDiagnosticsModel.Select (muted).Message);
        }

        [Test]
        public void MicErrorsSuggestTheFix () {
            StringAssert.Contains ("Plug in", VoiceDiagnosticsModel.DescribeMicError ("No microphone found", new string[0], null));
            var missing = VoiceDiagnosticsModel.DescribeMicError ("Microphone 'Old' not found", new[] { "A", "B" }, "Old");
            StringAssert.Contains ("\"Old\" is not connected", missing);
            StringAssert.Contains ("(A)", missing);
            StringAssert.Contains ("denied", VoiceDiagnosticsModel.DescribeMicError ("NotAllowedError", OneMic, null));
            StringAssert.Contains ("could not start (Microphone.Start failed)", VoiceDiagnosticsModel.DescribeMicError ("Microphone.Start failed", OneMic, null));
        }

        [Test]
        public void MeterMapsDbfs () {
            Assert.AreEqual (0f, VoiceDiagnosticsModel.ToMeter (-80f));
            Assert.AreEqual (0f, VoiceDiagnosticsModel.ToMeter (float.NaN));
            Assert.AreEqual (0.5f, VoiceDiagnosticsModel.ToMeter (-30f), 1e-5f);
            Assert.AreEqual (1f, VoiceDiagnosticsModel.ToMeter (3f));
            Assert.AreEqual ("silence", VoiceDiagnosticsModel.FormatDb (float.NegativeInfinity));
            Assert.AreEqual ("-21 dBFS", VoiceDiagnosticsModel.FormatDb (-20.6f));
        }

        [Test]
        public void ModelRowsAndRatesWhileLive () {
            var model = new VoiceDiagnosticsModel ();
            var s = Live (2, 1);
            s.PacketsSent = 0;
            model.Update (s, 0.0);
            s.PacketsSent = 100;
            model.Update (s, 2.0);
            Assert.IsTrue (model.ShowMicrophone);
            Assert.AreEqual (50.0, model.SentPerSecond, 0.5);
            Assert.AreEqual (Severity.Good, model.LevelSeverity);
            Assert.AreEqual (2, model.Speakers.Count);
            var labels = new List<string> ();
            foreach (var r in model.Rows) labels.Add (r.Label);
            CollectionAssert.AreEqual (new[] { "Microphone", "Mic state", "Input level", "Transmit", "Sending", "Packets out", "Packets in", "Tier", "Room" }, labels);
            Assert.AreEqual ("Running  48 kHz", model.Rows[1].Value);
            Assert.AreEqual ("default (USB Mic)", model.Rows[0].Value);

            model.Sample ();
            Assert.AreEqual (1, model.LevelHistory.Count);

            s.IsPlaying = false;
            model.Update (s, 3.0);
            Assert.IsFalse (model.ShowMicrophone);
            Assert.AreEqual (0, model.Rows.Count);
            Assert.AreEqual (0, model.LevelHistory.Count);
        }

        [Test]
        public void SpeakerLabels () {
            var s = new VoiceSpeakerInfo { PlayerId = 3, NickName = "Talker7" };
            Assert.AreEqual ("#3  Talker7", VoiceDiagnosticsModel.SpeakerLabel (s));
            Assert.AreEqual ("No packets from this player yet.", VoiceDiagnosticsModel.SpeakerStats (s));
            s.HasSpeaker = true;
            s.Received = 10;
            StringAssert.Contains ("Received 10 frames, lost 0", VoiceDiagnosticsModel.SpeakerStats (s));
        }
    }
}
