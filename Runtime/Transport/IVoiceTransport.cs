using System;

namespace SyncVerse.Voice {
    /// <summary>
    /// Moves voice packets between players. v0.1 ships <see cref="RoomRelayTransport"/> (packets ride the SyncVerse
    /// room relay as unreliable view state). The seam exists so a WebRTC transport (peer-to-peer or SFU, signalled
    /// over RPCs) can replace it for large rooms without touching capture, codec or playback.
    /// </summary>
    public interface IVoiceTransport : IDisposable {
        /// <summary>True when <see cref="Send"/> will reach other players.</summary>
        bool IsReady { get; }
        /// <summary>Hands one packet to the network. Must not block; may drop when not ready.</summary>
        void Send (VoicePacket packet);
        /// <summary>Raised on the main thread with the sender's player id.</summary>
        event Action<ushort, VoicePacket> PacketReceived;
        /// <summary>Called every frame by <see cref="SyncVerseVoice"/>.</summary>
        void Update (SyncVerseRoom room);
    }
}
