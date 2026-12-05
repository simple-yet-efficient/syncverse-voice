using System.Collections.Generic;
using UnityEngine;

namespace SyncVerse.Voice {
    /// <summary>
    /// The networked half of <see cref="RoomRelayTransport"/>: one per player, on a prefab with a
    /// <see cref="SyncVerseView"/> (Sync = Unreliable, SendRate 25). Keep it the only <see cref="ISyncVerseObservable"/>
    /// on that GameObject: view payloads have no per-component framing. When nothing is queued it writes nothing and
    /// the view sends nothing.
    /// </summary>
    [RequireComponent (typeof (SyncVerseView))]
    [AddComponentMenu ("SyncVerse/Voice/Voice Peer")]
    public sealed class VoicePeer : MonoBehaviour, ISyncVerseObservable {
        /// <summary>Queue bound: about 0.6 s of speech at 2 frames per packet. Older packets are dropped first.</summary>
        const int MaxQueued = 16;

        readonly List<VoicePacket> outgoing = new List<VoicePacket> ();
        readonly List<VoicePacket> incoming = new List<VoicePacket> ();

        public SyncVerseView View { get; private set; }
        public bool IsMine => View != null && View.IsMine;

        void Awake () {
            View = GetComponent<SyncVerseView> ();
        }

        internal void Enqueue (VoicePacket packet) {
            if (outgoing.Count >= MaxQueued) outgoing.RemoveAt (0);
            outgoing.Add (packet);
        }

        public void OnSerializeView (SyncVerseStream stream, SyncVerseMessageInfo info) {
            if (stream.IsWriting) {
                if (outgoing.Count == 0) return;
                int n = Mathf.Min (outgoing.Count, VoicePacketCodec.MaxPacketsPerPayload);
                if (n == outgoing.Count) {
                    VoicePacketCodec.WritePayload (stream, outgoing);
                    outgoing.Clear ();
                } else {
                    VoicePacketCodec.WritePayload (stream, outgoing.GetRange (0, n));
                    outgoing.RemoveRange (0, n);
                }
                return;
            }
            incoming.Clear ();
            VoicePacketCodec.ReadPayload (stream, incoming);
            if (incoming.Count == 0) return;
            ushort sender = info.Sender != null ? info.Sender.Id : View.OwnerId;
            RoomRelayTransport.Deliver (this, sender, incoming);
        }
    }
}
