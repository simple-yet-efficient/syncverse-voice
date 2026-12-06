using System;
using System.Collections.Generic;
using UnityEngine;

namespace SyncVerse.Voice {
    /// <summary>
    /// Voice over the SyncVerse room relay. Every player instantiates one small networked prefab
    /// (<see cref="PrefabPath"/>, a <see cref="SyncVerseView"/> with Sync = Unreliable plus a <see cref="VoicePeer"/>).
    /// The local peer writes queued packets into its view state; the server relays them to everyone else and drops
    /// them for receivers whose socket is backed up, which is the behaviour voice wants over TCP.
    /// Costs one buffered-log entry per player (the Instantiate) and no server changes.
    /// </summary>
    public sealed class RoomRelayTransport : IVoiceTransport {
        /// <summary>Resources path of the peer prefab. The package ships <c>Resources/SyncVerseVoice/VoicePeer.prefab</c>.</summary>
        public string PrefabPath = "SyncVerseVoice/VoicePeer";
        /// <summary>Made by SyncVerse > Voice > Create Voice Peer Prefab; used when <see cref="PrefabPath"/> does not load.
        /// Every client must resolve the same path, so ship the same build to everyone.</summary>
        public const string FallbackPrefabPath = "SyncVerseVoicePeer";
        /// <summary>Packets older than this on the shared server clock are dropped (late-join replay of the last frame, stalls).</summary>
        public int StalePacketMs = 1000;
        /// <summary>Spawn the local voice peer (needed to send). False while the client runs Pro: it only receives.</summary>
        public bool SpawnLocalPeer = true;

        static readonly List<RoomRelayTransport> active = new List<RoomRelayTransport> ();

        SyncVerseRoom room;
        VoicePeer localPeer;
        bool spawnRequested;
        bool spawnFailed;

        public event Action<ushort, VoicePacket> PacketReceived;

        public RoomRelayTransport () {
            active.Add (this);
        }

        public bool IsReady => room != null && room.IsJoined && localPeer != null && localPeer.IsMine;

        public void Send (VoicePacket packet) {
            if (!IsReady) return;
            localPeer.Enqueue (packet);
        }

        public void Update (SyncVerseRoom current) {
            if (current != room) {
                // The SDK keeps views we owned in the scene after a disconnect (WasMine). Our peer is useless in any
                // other room, and a stale one would be counted as this player's view, so remove it here.
                if (localPeer != null && (room == null || !room.IsJoined)) UnityEngine.Object.Destroy (localPeer.gameObject);
                room = current;
                localPeer = null;
                spawnRequested = false;
                spawnFailed = false;
            }
            if (room == null || !room.IsJoined || spawnFailed) return;
            if (localPeer == null && !spawnRequested && SpawnLocalPeer) {
                spawnRequested = true;
                string path = PrefabPath;
                if (Resources.Load<GameObject> (path) == null && Resources.Load<GameObject> (FallbackPrefabPath) != null) path = FallbackPrefabPath;
                var go = room.Instantiate (path, Vector3.zero, Quaternion.identity);
                localPeer = go != null ? go.GetComponent<VoicePeer> () : null;
                if (localPeer == null) {
                    spawnFailed = true;
                    Debug.LogError ($"[SyncVerse Voice] Could not spawn '{PrefabPath}' from Resources (needs a SyncVerseView + VoicePeer). Use SyncVerse > Voice > Create Voice Peer Prefab.");
                }
            }
        }

        internal static void Deliver (VoicePeer peer, ushort senderId, List<VoicePacket> packets) {
            var r = peer.View != null ? peer.View.Room : null;
            if (r == null || !r.IsJoined) return; // late-join replay of the last state frame: stale by definition
            for (int t = 0; t < active.Count; t++) {
                var transport = active[t];
                if (transport.room != r) continue;
                for (int i = 0; i < packets.Count; i++) {
                    var p = packets[i];
                    if (p.SenderTimeMs != 0 && r.HasServerTime) {
                        int age = unchecked ((int) (r.ServerTimeMs - p.SenderTimeMs));
                        if (age > transport.StalePacketMs) continue;
                    }
                    transport.PacketReceived?.Invoke (senderId, p);
                }
            }
        }

        public void Dispose () {
            active.Remove (this);
            if (localPeer != null && room != null && room.IsJoined) room.Destroy (localPeer.gameObject);
            localPeer = null;
            room = null;
        }
    }
}
