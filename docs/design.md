# SyncVerse Voice: design

Status: draft for v0.1. Written without a Unity editor; everything below the "needs editor" line in the README status
table is still unverified.

## Goal

Players in a SyncVerse room can talk to each other. It has to work on desktop, mobile and WebGL (Hot Potato is a WebGL
game), sound positional when the game has avatars, and not need anything beyond what a SyncVerse user already runs.

## Options considered

### (a) WebRTC, SyncVerse as signalling

Offers, answers and ICE candidates go through RPCs; audio goes peer to peer (mesh) or through an SFU.

- Quality: best. UDP, Opus with the browser's or libwebrtc's jitter buffer, echo cancellation, bandwidth estimation.
- Unity coverage: `com.unity.webrtc` covers Windows, macOS, Linux, iOS and Android, but not WebGL. WebGL would need
  its own jslib around `RTCPeerConnection`. Two implementations of the hardest part.
- NAT: needs STUN everywhere and TURN for the share of pairs that cannot connect directly (symmetric NAT, mobile
  carriers, corporate networks). TURN relays the full media stream, so its egress costs the same as relaying it
  ourselves, plus a coturn deployment and credentials.
- Mesh scaling: every talker uploads one stream per listener. In a 16-player room that is 15 × ~30 kbps = 450 kbps up
  per talker and 120 peer connections per room. Fine for 4 to 6 players, poor at 16, bad on mobile data.
- SFU (LiveKit, mediasoup): one uplink per client and server-side fan-out. Fixes mesh scaling but is a second
  server product with UDP port ranges, its own auth tokens, its own scaling and its own bill.

### (b) Opus frames over the SyncVerse room relay

The client encodes Opus and sends the frames on the room WebSocket it already has. The server relays them like any
other view state.

- Coverage: everywhere SyncVerse already runs, WebGL included. The browser cannot do raw UDP anyway, so WebGL
  SyncVerse is already WebSocket-only.
- NAT: none. Same socket, same auth, same ticket, same room membership.
- Server: no changes for v0.1. Unreliable view state already has the right semantics: the server skips receivers
  whose socket is backed up (`getBufferedAmount() > 0`) instead of queueing, so a slow listener loses packets rather
  than falling seconds behind.
- Cost: TCP. One lost segment stalls the socket for roughly an RTO (200 ms or more) and everything behind it arrives
  in a burst. The jitter buffer absorbs small jitter (60 ms prebuffer) and skips ahead after a stall instead of
  letting latency build. Over a clean connection this is fine; on lossy mobile links it will glitch more than WebRTC.
- Server egress grows with talkers × listeners (numbers below), and all of it goes through our nodes.

### Decision

v0.1 ships (b), behind an `IVoiceTransport` interface. Capture, VAD, codec, jitter buffer and playback do not know
how packets travel, so a WebRTC transport can be added later for large rooms or for games that need lower latency,
and could fall back to the relay when ICE fails. Reasons:

1. It works on WebGL on day one, which is where our own demo lives.
2. Zero new infrastructure and zero server changes: anyone on syncverse-server 0.x or the hosted cloud can use it.
3. Voice in games with 2 to 16 players is the common case; at that size relay egress is small (see below).
4. NAT traversal and TURN are the part of WebRTC that generates support tickets.

The open question for Mohammed is whether to plan the WebRTC/SFU transport now (for 32+ player rooms or competitive
games) or wait for demand.

## Bandwidth

Defaults: Opus 16 kHz mono, VOIP mode, 16 kbps VBR, 20 ms frames, 2 frames per packet, so 25 packets per second
per talker while they speak. Nothing is sent while the VAD is closed.

One packet on the wire, server to client:

| Part | Bytes |
|---|---|
| 2 Opus frames at 16 kbps (40 B average each) | 80 |
| frame length bytes | 2 |
| voice packet header (version, flags, codec, u16 seq, u32 time, frame count) | 10 |
| payload packet count | 1 |
| SyncVerse view header (u16 type, u16 owner, u32 viewId) | 8 |
| WebSocket header (server → client, unmasked, < 126 B) | 2 |
| TLS 1.3 record (5 header + 16 tag + 1 type) | 22 |
| TCP/IP (20 + 20 + 12 timestamp options) | 52 |
| total | about 177 |

177 B × 25/s = 4.4 KB/s, about 35 kbps per talker per listener. Client to server adds the 4-byte WebSocket mask.
Opus FEC is on with 5% expected loss, which costs roughly 1 to 2 kbps of the budget.

`MAX_PAYLOAD` (64 KiB) is irrelevant at ~100 B per frame. The hosted nodes run `MAX_FRAMES_PER_SEC=120` per socket:
voice uses 25, a moving avatar with a 30 Hz `SyncTransform` uses 30, pings 0.5. Setting `FramesPerPacket = 1`
(20 ms packets, lower latency) doubles voice to 50 and still fits, unless the player also owns many busy views.

### Worked examples (server egress; ingress is free on DigitalOcean)

- One 16-player room, 2 people talking at once: 2 talkers × 15 listeners × 35 kbps = 1.05 Mbps, about 0.47 GB per
  hour of conversation. Server packet rate: 2 × 25 × 15 = 750 sends/s.
- 1000 CCU in rooms of 8 (125 rooms), 1.5 concurrent talkers per room on average (VAD keeps silence off the wire):
  1.5 × 7 × 35 kbps = 368 kbps per room, 46 Mbps total, about 20.7 GB per hour. If that load ran 24/7 it would be
  about 15 TB a month. Sends: about 33,000 per second across the fleet, which uWebSockets handles on a fraction of
  one core (it relays copies of an already-received frame; no parsing beyond the header).
- Per CCU: about 20 MB of egress per CCU-hour of active voice. At DigitalOcean's overage price ($0.01/GB) that is
  $0.0002 per CCU-hour once the droplets' included transfer is used up. 15 TB/month with ~4 TB pooled allowance is
  roughly $110/month in overage.

Compare: a WebRTC mesh puts that upload on the players (450 kbps per talker in a 16-player room). An SFU carries the
same egress as our relay, on a separate bill.

### CCU billing

Voice does not change CCU: it rides the player's existing room socket. Nothing in today's plans meters bytes, so a
project could move a lot of audio on a free plan. See the proposal below.

## How the relay transport works

```
mic → IMicrophoneSource → resample to 16 kHz → 20 ms frames → VAD / push-to-talk → Opus encode
    → VoicePacket (2 frames) → RoomRelayTransport → local VoicePeer queue
    → SyncVerseView (Sync = Unreliable, 25 Hz) → server relay
    → remote VoicePeer.OnSerializeView → RoomRelayTransport.Deliver (stale filter)
    → SyncVerseVoice → VoiceSpeaker for that player → JitterBuffer → Opus decode (PLC / FEC) → resample → output
```

- Each player instantiates one `VoicePeer` prefab from `Resources/SyncVerseVoice/VoicePeer` when they join. It
  holds a `SyncVerseView` (Unreliable, SendRate 25) and `VoicePeer`, which is the view's only observable (view
  payloads have no per-component framing). `SyncVerseRoom.SendViewState` is internal in the SDK, so the observable
  path is the public way to send unreliable bytes. `SyncVerseView.SendState` returns early on an empty payload, so a
  silent player sends nothing.
- Cost: one buffered-log entry per player (the Instantiate), against `BUFFER_LOG_LIMIT` (1000).
- The server caches the last state frame of every view and replays it to late joiners. Voice drops packets that
  arrive before the local player has joined, and packets older than `StalePacketMs` (1 s) on the shared server clock.
- Speakers are not on the peer prefab. `SyncVerseVoice` creates a `VoiceSpeaker` per remote player when their first
  packet arrives and parents it to their avatar via `AvatarResolver` (default: the first view they own, optionally
  filtered by tag). This keeps playback independent of the transport.

### Wire format

Inside the view payload (CONTRACT §2.12, opaque to the server):

```
payload = u8 packetCount, packetCount × packet
packet  = u8 version (1), u8 flags (bit0 end of speech), u8 codec (1 = Opus 16 kHz mono 20 ms),
          u16 firstSequence, u32 senderTimeMs, u8 frameCount, frameCount × (u8 length, bytes)
```

Little-endian. Frame sequence numbers are per sender and wrap at 65536. `senderTimeMs` is the sender's
`SyncVerseRoom.ServerTimeMs`, 0 when unknown. `VoicePacketCodecTests.HeaderLayoutIsStable` pins the bytes.

### Jitter buffer

64 slots indexed by sequence. Starts playing when 3 frames are queued (60 ms) or when an end-of-speech frame
arrives. A missing frame with later frames present is `Lost`: the speaker decodes the next frame's in-band FEC if it
is already here, else runs Opus packet-loss concealment. Gaps longer than the prebuffer jump instead of concealing.
If the newest frame is more than `JitterMaxFrames` ahead of the playout point (burst after a TCP stall), it skips
ahead to keep latency bounded. Playout is paced by the audio device: the main thread tops the output ring up to about
three frames plus one `Update` interval.

### Platforms

| Platform | Capture | Playback | Echo cancellation |
|---|---|---|---|
| Windows / macOS / Linux | `UnityEngine.Microphone`, looping 1 s clip, read in 160-sample chunks | `AudioSource` with a looping clip of 1.0 samples, multiplied by decoded PCM in `OnAudioFilterRead`, so Unity's 3D panning and rolloff apply | none (use headphones) |
| Android | same, after the `RECORD_AUDIO` prompt | same | none from Unity; device AEC varies |
| iOS | same, after `RequestUserAuthorization (Microphone)` | same | none; needs "Prepare iOS for Recording" and a microphone usage string |
| WebGL | `SyncVerseVoice.jslib`: getUserMedia (echoCancellation, noiseSuppression, autoGainControl) → AudioWorklet (ScriptProcessor fallback) → JS ring → `MicRead` into the wasm heap | per speaker an AudioWorklet player → gain → HRTF `PannerNode` (z negated for Web Audio's right-handed axes); the listener follows the `AudioListener` | the browser's |

WebGL has neither `Microphone` nor `OnAudioFilterRead`, which is why capture and playback live in JavaScript. Opus
stays in C# (Concentus is pure managed code, so it compiles to wasm with IL2CPP). One AudioContext at the browser's
default rate serves both directions, because Firefox refuses a microphone source on a context whose rate differs from
the device; C# resamples both ways. The context resumes on the first click or key press (autoplay policy).

Possible later optimisation on WebGL: WebCodecs `AudioEncoder` / `AudioDecoder` with Opus (Chrome, Edge, Firefox;
Safari support is newer) would move encoding off the wasm main thread. Not needed at one encoder and a handful of
16 kHz decoders.

### Codec: Concentus

Concentus 1.1.7, a C# port of libopus, vendored as `Runtime/Plugins/Concentus/Concentus.dll` (netstandard1.0, no
dependencies). Its licence is the Opus BSD 3-clause licence, not MIT. 1.1.7 is used instead of 2.x because 2.x
depends on `System.Memory` and `System.Numerics.Vectors` NuGet assemblies, which clash with what many Unity projects
already ship. A project that already has Concentus defines `SYNCVERSE_VOICE_NO_CONCENTUS` and the vendored DLL is
excluded (plugin define constraint). `IVoiceCodecFactory` allows a native libopus build later for CPU-bound mobile.

## Known limits of v0.1

- No acoustic echo cancellation outside the browser.
- Every client must use the same `VoiceSettings` (codec id is checked; frame size and rate are fixed per codec id).
- Allocates a small `byte[]` per encoded frame and a `VoicePacket` per packet; pool them if profiling shows GC.
- Voice reaches every player in the room. Proximity or team channels need either client-side filtering (bandwidth
  still spent) or the server proposal below.
- `OnAudioFilterRead` ordering with spatialisation is assumed to work with the "clip of ones" trick; this needs a
  listen test in the editor.

## Voice Pro (WebRTC through LiveKit)

Pro replaces the relay path with WebRTC through the SyncVerse voice server (a LiveKit SFU). It is a draft and runs on
WebGL only; the native backend (`LiveKitNativeBackend`, LiveKit Unity SDK) is an **unsupported draft that has never
run on a device**.

- **Credentials.** A new token without a session takes a node-signed voice grant: the client sends
  `VoiceGrantRequest` (0x0A) on the room socket after joining, the node answers `VoiceGrantResponse` (0x13) with
  `vg1.<claims>.<signature>` (30 s, single use, binds project, room, node and the player id the node assigned), and the
  client posts `{appId, grant}` to `POST {api}/voice/token`. SDK 0.2.x clients and servers without grants use
  `{appId, ticket}`, which the API accepts only while the player who joined with that ticket is still in the room.
  Renewals post `{appId, session}`. Clients never send a player id: the API sets the media identity `p:<playerId>`
  and the attribute `sv.player` from signed data.
- **Microphone only.** Clients connect with auto-subscribe off and subscribe only to remote publications whose kind is
  audio and source is the microphone. The server removes any participant that publishes another kind of track within
  about a second. Muting releases the device where the platform allows it (WebGL: `stopMicTrackOnMute`).
- **Who is heard.** Only participants whose identity is `p:<n>` with a matching `sv.player`, and only while player
  `n` is in the game room. Everyone else is muted on every backend, and per-player mutes follow that identity.
- **Tier.** The room decides (property `sv.voice`, written by the master client from its `Tier` when missing). Pro
  clients also play Simple packets, so a client that fell back is still heard. A fallback lasts for one room. `Tier`
  is never overwritten; `ActiveTier` is what runs.
- **Retries.** Exponential backoff with full jitter (base 1 s, cap 30 s, 6 attempts, at least `Retry-After`) for
  retryable errors before any fallback. Dropped connections re-mint with the session after a random 0 to 3 s, so a
  voice server restart does not cause a stampede on the token endpoint. `DUPLICATE_IDENTITY`, `PARTICIPANT_REMOVED`,
  `ROOM_DELETED` and `voice_kicked` end Pro for that room with no reconnect and no fallback.

The decisions live in pure classes so they run in the EditMode tests without the engine: `ProVoiceController` (token,
connect, retry, stop, fallback), `ProVoiceRetryPolicy`, `VoiceTierSelector` and `ProVoiceRules`.

## Proposal: server and cloud (not implemented)

### A `VoiceFrame` room message

A dedicated message instead of view state:

```
0x38 VoiceFrame   C→S→C   header (u16 type, u16 ownerId) + u8 targetKind (0 room, 1 group, 2 players)
                          [u8 group | u8 n + n × u16 playerId] + opaque voice payload
```

- Relayed with Unreliable semantics (skip backpressured receivers), never cached in the last-state cache, never
  buffered. Removes the per-player prefab, its buffered-log entry and the late-join stale frame.
- Server-side targeting: voice groups (team channels) set through player props, or an explicit player list, so
  proximity chat does not cost bandwidth to players out of range. Clients would compute proximity and send a target
  list; the server only fans out.
- Separate rate limit (e.g. 60/s) so `MAX_FRAMES_PER_SEC` stays a game-traffic limit.
- Byte counter per project on the node, reported with the CCU heartbeat, for metering.

This is a protocol change (new type id, CONTRACT update, vectors, `PROTOCOL_VERSION` stays 2 since it is additive and
old clients never send it).

### Billing

- Today: voice is free riding on CCU. Fine for the free test plan (20 CCU, one or two rooms: at most ~1 Mbps).
- Proposal: meter relayed voice bytes per project. Options: a voice add-on priced per GB of voice egress (cost is
  about $0.01/GB, so even $0.05/GB leaves margin), or per voice-minute (a talker-minute heard by N listeners). Per GB
  is simpler to explain and to compute from the node counter.
- Free plan: cap voice at, say, 1 GB a month or 8 talkers per room, and return `RateLimited` beyond it.
- Large rooms (32+): steer them to a future WebRTC/SFU transport, where the egress is on a media server we can price
  separately.
