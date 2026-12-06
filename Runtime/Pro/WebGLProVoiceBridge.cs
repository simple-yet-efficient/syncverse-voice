using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace SyncVerse.Voice {
    /// <summary>
    /// C# side of <c>Runtime/Plugins/WebGL/SyncVerseVoicePro.jslib</c> (browser WebRTC through livekit-client). Outside a
    /// WebGL player every call is a no-op so the code compiles everywhere.
    /// </summary>
    public static class WebGLProVoiceBridge {
        /// <summary>livekit-client build the jslib loads on first use (pinned, with its Subresource Integrity hash).</summary>
        public const string DefaultLibraryUrl = "https://cdn.jsdelivr.net/npm/livekit-client@2.24.1/dist/livekit-client.umd.js";
        public const string DefaultLibraryIntegrity = "sha384-GpoGEkJlx2sLomFuCCD/fOOaQojhrcwfW03ncXAYsWGWrC3G72awbt2c21WDrOvH";

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport ("__Internal")] static extern void SyncVerseVoicePro_SetLibrary (string url, string integrity);
        [DllImport ("__Internal")] static extern int SyncVerseVoicePro_Connect (string url, string token, int relayOnly);
        [DllImport ("__Internal")] static extern void SyncVerseVoicePro_Disconnect ();
        [DllImport ("__Internal")] static extern int SyncVerseVoicePro_State ();
        [DllImport ("__Internal")] static extern string SyncVerseVoicePro_Error ();
        [DllImport ("__Internal")] static extern string SyncVerseVoicePro_DisconnectReason ();
        [DllImport ("__Internal")] static extern void SyncVerseVoicePro_SetMicEnabled (int on);
        [DllImport ("__Internal")] static extern int SyncVerseVoicePro_MicState ();
        [DllImport ("__Internal")] static extern void SyncVerseVoicePro_SetDeafen (int on);
        [DllImport ("__Internal")] static extern void SyncVerseVoicePro_SetPlayerParams (int playerId, float volume, int muted, float spatialBlend, float minDistance, float maxDistance);
        [DllImport ("__Internal")] static extern void SyncVerseVoicePro_SetPlayerPosition (int playerId, float x, float y, float z);
        [DllImport ("__Internal")] static extern void SyncVerseVoicePro_SetListener (float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz);
        [DllImport ("__Internal")] static extern int SyncVerseVoicePro_Speaking (int[] buffer, int max);
        [DllImport ("__Internal")] static extern int SyncVerseVoicePro_RemoteCount ();
        public const bool IsAvailable = true;
#else
        static void SyncVerseVoicePro_SetLibrary (string url, string integrity) { }
        static int SyncVerseVoicePro_Connect (string url, string token, int relayOnly) { return 0; }
        static void SyncVerseVoicePro_Disconnect () { }
        static int SyncVerseVoicePro_State () { return 0; }
        static string SyncVerseVoicePro_Error () { return ""; }
        static string SyncVerseVoicePro_DisconnectReason () { return ""; }
        static void SyncVerseVoicePro_SetMicEnabled (int on) { }
        static int SyncVerseVoicePro_MicState () { return 0; }
        static void SyncVerseVoicePro_SetDeafen (int on) { }
        static void SyncVerseVoicePro_SetPlayerParams (int playerId, float volume, int muted, float spatialBlend, float minDistance, float maxDistance) { }
        static void SyncVerseVoicePro_SetPlayerPosition (int playerId, float x, float y, float z) { }
        static void SyncVerseVoicePro_SetListener (float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz) { }
        static int SyncVerseVoicePro_Speaking (int[] buffer, int max) { return 0; }
        static int SyncVerseVoicePro_RemoteCount () { return 0; }
        public const bool IsAvailable = false;
#endif

        /// <summary>Load livekit-client from elsewhere (a self-hosted copy). Empty integrity skips the SRI check.</summary>
        public static void SetLibrary (string url, string integrity) { SyncVerseVoicePro_SetLibrary (url ?? DefaultLibraryUrl, integrity ?? ""); }
        public static bool Connect (string url, string token, bool relayOnly) { return SyncVerseVoicePro_Connect (url, token, relayOnly ? 1 : 0) != 0; }
        public static void Disconnect () { SyncVerseVoicePro_Disconnect (); }
        /// <summary>0 idle, 1 loading, 2 connecting, 3 connected, 4 failed, 5 disconnected.</summary>
        public static int State => SyncVerseVoicePro_State ();
        public static string Error => SyncVerseVoicePro_Error () ?? "";
        /// <summary>LiveKit DisconnectReason name of the last final disconnect (e.g. DUPLICATE_IDENTITY), empty if none.</summary>
        public static string DisconnectReason => SyncVerseVoicePro_DisconnectReason () ?? "";
        public static void SetMicEnabled (bool on) { SyncVerseVoicePro_SetMicEnabled (on ? 1 : 0); }
        /// <summary>0 off, 1 requesting, 2 on, 3 failed.</summary>
        public static int MicState => SyncVerseVoicePro_MicState ();
        public static void SetDeafen (bool on) { SyncVerseVoicePro_SetDeafen (on ? 1 : 0); }
        public static void SetPlayerParams (ushort playerId, float volume, bool muted, float spatialBlend, float minDistance, float maxDistance) {
            SyncVerseVoicePro_SetPlayerParams (playerId, volume, muted ? 1 : 0, spatialBlend, minDistance, maxDistance);
        }
        public static void SetPlayerPosition (ushort playerId, float x, float y, float z) { SyncVerseVoicePro_SetPlayerPosition (playerId, x, y, z); }
        public static void SetListener (float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz) {
            SyncVerseVoicePro_SetListener (px, py, pz, fx, fy, fz, ux, uy, uz);
        }
        public static int Speaking (int[] buffer) { return buffer == null || buffer.Length == 0 ? 0 : SyncVerseVoicePro_Speaking (buffer, buffer.Length); }
        public static int RemoteCount => SyncVerseVoicePro_RemoteCount ();
    }

    /// <summary>Pro voice in Unity WebGL builds: everything (capture, AEC, WebRTC, playback) runs in the browser.</summary>
    public sealed class WebGLProVoiceBackend : IProVoiceBackend {
        /// <summary>Force TURN relay (testing strict networks).</summary>
        public bool RelayOnly;
        readonly int[] speakingBuffer = new int[64];

        public WebGLProVoiceBackend (string libraryUrl = null, string libraryIntegrity = null) {
            if (!string.IsNullOrEmpty (libraryUrl)) WebGLProVoiceBridge.SetLibrary (libraryUrl, libraryIntegrity);
        }

        public ProVoiceState State {
            get {
                switch (WebGLProVoiceBridge.State) {
                    case 1: return ProVoiceState.Loading;
                    case 2: return ProVoiceState.Connecting;
                    case 3: return ProVoiceState.Connected;
                    case 4: return ProVoiceState.Failed;
                    case 5: return ProVoiceState.Disconnected;
                    default: return ProVoiceState.Idle;
                }
            }
        }

        public string Error => WebGLProVoiceBridge.Error;
        public string DisconnectReason => WebGLProVoiceBridge.DisconnectReason;

        public MicrophoneState MicState {
            get {
                switch (WebGLProVoiceBridge.MicState) {
                    case 1: return MicrophoneState.Requesting;
                    case 2: return MicrophoneState.Running;
                    case 3: return MicrophoneState.Failed;
                    default: return MicrophoneState.Stopped;
                }
            }
        }

        public void Connect (ProVoiceToken token) {
            if (token == null) throw new ArgumentNullException (nameof (token));
            WebGLProVoiceBridge.Connect (token.Url, token.Token, RelayOnly);
        }

        public void Disconnect () { WebGLProVoiceBridge.Disconnect (); }
        public void SetMicEnabled (bool on) { WebGLProVoiceBridge.SetMicEnabled (on); }
        public void SetDeafen (bool on) { WebGLProVoiceBridge.SetDeafen (on); }

        public void SetPlayerParams (ushort playerId, float volume, bool muted, float spatialBlend, float minDistance, float maxDistance) {
            WebGLProVoiceBridge.SetPlayerParams (playerId, volume, muted, spatialBlend, minDistance, maxDistance);
        }

        public void SetPlayerPosition (ushort playerId, Vector3 p) { WebGLProVoiceBridge.SetPlayerPosition (playerId, p.x, p.y, p.z); }

        public void SetListener (Vector3 p, Vector3 f, Vector3 u) { WebGLProVoiceBridge.SetListener (p.x, p.y, p.z, f.x, f.y, f.z, u.x, u.y, u.z); }

        public void GetSpeaking (List<ushort> into) {
            into.Clear ();
            int n = WebGLProVoiceBridge.Speaking (speakingBuffer);
            for (int i = 0; i < n; i++) if (speakingBuffer[i] > 0 && speakingBuffer[i] < 65536) into.Add ((ushort) speakingBuffer[i]);
        }

        public void Update () { }

        public void Dispose () { WebGLProVoiceBridge.Disconnect (); }
    }
}
