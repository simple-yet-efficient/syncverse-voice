using System.IO;
using UnityEditor;
using UnityEngine;

namespace SyncVerse.Voice.Editor {
    static class VoiceMenu {
        const string CustomPrefabFolder = "Assets/Resources";
        const string CustomPrefabName = "SyncVerseVoicePeer";

        [MenuItem ("GameObject/SyncVerse/Voice Chat", false, 10)]
        static void CreateVoiceObject (MenuCommand command) {
            if (Object.FindObjectOfType<SyncVerseVoice> () != null) {
                EditorUtility.DisplayDialog ("SyncVerse Voice", "This scene already has a SyncVerseVoice.", "OK");
                return;
            }
            var go = new GameObject ("SyncVerse Voice");
            go.AddComponent<SyncVerseVoice> ();
            GameObjectUtility.SetParentAndAlign (go, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo (go, "Create SyncVerse Voice");
            Selection.activeObject = go;
        }

        /// <summary>
        /// Rebuilds the networked peer prefab in Assets/Resources, for projects where the packaged
        /// Resources/SyncVerseVoice/VoicePeer.prefab does not import (it is hand-written YAML).
        /// RoomRelayTransport falls back to Resources/SyncVerseVoicePeer when the packaged prefab is missing.
        /// </summary>
        [MenuItem ("SyncVerse/Voice/Create Voice Peer Prefab")]
        static void CreatePeerPrefab () {
            Directory.CreateDirectory (CustomPrefabFolder);
            var path = $"{CustomPrefabFolder}/{CustomPrefabName}.prefab";
            var go = new GameObject (CustomPrefabName);
            try {
                var view = go.AddComponent<SyncVerseView> ();
                view.Sync = SyncVerseView.Synchronization.Unreliable;
                view.SendRate = 25;
                view.OwnershipTransfer = OwnershipMode.Fixed;
                go.AddComponent<VoicePeer> ();
                PrefabUtility.SaveAsPrefabAsset (go, path);
            } finally {
                Object.DestroyImmediate (go);
            }
            AssetDatabase.Refresh ();
            EditorGUIUtility.PingObject (AssetDatabase.LoadAssetAtPath<GameObject> (path));
            Debug.Log ($"[SyncVerse Voice] Created {path}. It is used when the packaged VoicePeer prefab cannot be loaded.");
        }

        [MenuItem ("SyncVerse/Voice/Validate Setup")]
        static void Validate () {
            var report = new System.Text.StringBuilder ();
            var prefab = Resources.Load<GameObject> ("SyncVerseVoice/VoicePeer");
            report.AppendLine (prefab == null ? "MISSING Resources/SyncVerseVoice/VoicePeer prefab" : "ok   VoicePeer prefab");
            if (prefab != null) {
                var view = prefab.GetComponent<SyncVerseView> ();
                report.AppendLine (view == null ? "MISSING SyncVerseView on the prefab" : $"ok   SyncVerseView (Sync {view.Sync}, {view.SendRate}/s)");
                report.AppendLine (prefab.GetComponent<VoicePeer> () == null ? "MISSING VoicePeer on the prefab" : "ok   VoicePeer");
                if (prefab.GetComponents<ISyncVerseObservable> ().Length != 1) report.AppendLine ("WARN the prefab must have exactly one ISyncVerseObservable");
            }
#if UNITY_IOS
            if (string.IsNullOrEmpty (PlayerSettings.iOS.microphoneUsageDescription)) report.AppendLine ("WARN iOS: set Microphone Usage Description in Player Settings");
#endif
            report.AppendLine (Object.FindObjectOfType<SyncVerseVoice> () == null ? "info no SyncVerseVoice in the open scene" : "ok   SyncVerseVoice in scene");
            EditorUtility.DisplayDialog ("SyncVerse Voice", report.ToString (), "OK");
        }
    }
}
