using SyncVerse.Editor;
using UnityEditor;
using UnityEngine;

namespace SyncVerse.Voice.Editor {
    /// <summary>
    /// Registers the Voice page of the shared SyncVerse setup wizard (same steps as the SDK, with the Voice Demo sample
    /// and the Voice Diagnostics window) and the Window > SyncVerse > Voice Setup menu.
    /// </summary>
    [InitializeOnLoad]
    static class VoicePanels {
        internal const string ProfileId = "voice";

        internal static readonly SampleScenes.Spec Sample = new SampleScenes.Spec {
            PackageName = "com.syncverse.voice",
            SampleName = "Voice Demo",
            BootstrapType = "VoiceDemoBootstrap",
            SceneName = "SyncVerse Voice Demo",
            // The voice component sits on the bootstrap object, so Voice Diagnostics finds it before Play.
            Configure = go => go.AddComponent<SyncVerseVoice> (),
        };

        internal static readonly WizardProfile Profile = new WizardProfile {
            Id = ProfileId,
            WindowTitle = "Voice Setup",
            Heading = "Voice Setup",
            Subtitle = "Voice rides the room connection: set up the server, then talk",
            Sample = Sample,
            SampleName = "Voice Demo",
            SampleBlurb = "talk to the other players, with a mic meter and per-player mute.",
            DoneText = "Open the Voice Demo scene and press Play, then join from a second editor or a build. Window > SyncVerse > Voice Diagnostics shows your mic level and who is speaking.",
            DiagnosticsLabel = "Open Voice Diagnostics",
            DiagnosticsTooltip = "Microphone, input level, speakers and packets live in Play Mode.",
            OpenDiagnostics = VoiceDiagnosticsWindow.Open,
            DocsUrl = "https://github.com/simple-yet-efficient/syncverse-voice#readme",
            VersionOf = typeof (VoicePanels),
            Priority = 10,
            WantsFirstRun = () => SampleScenes.FindScene (Sample) == null,
        };

        static VoicePanels () {
            WizardProfile.Register (Profile);
        }

        [MenuItem ("Window/SyncVerse/Voice Setup", false, 2010)]
        internal static void OpenSetup () => SetupWizardWindow.Open (ProfileId);

        /// <summary>Adds a "SyncVerse Voice" object to the open scene (or selects the one already there).</summary>
        internal static void AddVoiceToScene () {
#if UNITY_2023_1_OR_NEWER
            var existing = Object.FindFirstObjectByType<SyncVerseVoice> (FindObjectsInactive.Include);
#else
            var existing = Object.FindObjectOfType<SyncVerseVoice> (true);
#endif
            if (existing != null) {
                Selection.activeObject = existing.gameObject;
                EditorGUIUtility.PingObject (existing.gameObject);
                return;
            }
            var go = new GameObject ("SyncVerse Voice");
            go.AddComponent<SyncVerseVoice> ();
            Undo.RegisterCreatedObjectUndo (go, "Add SyncVerse Voice");
            Selection.activeObject = go;
        }
    }
}
