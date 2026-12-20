# SyncVerse Voice

Voice chat for [SyncVerse](https://github.com/simple-yet-efficient/syncverse-unity) rooms in Unity. Players hear each
other from their avatars' positions. It runs on Windows, macOS, Linux, Android, iOS and WebGL, and it needs no extra
server: Opus packets travel over the room connection SyncVerse already has.

Version 0.2.1 is a draft. It compiles and its codec tests pass, but nobody has spoken into it yet. See the status
table.

## Install

Unity 2021.3 or newer. Add both packages to `Packages/manifest.json` (UPM cannot resolve git dependencies of git
packages, so the SDK line is needed even though this package declares it). The package works with the SDK 0.2.x;
0.3.0 or newer turns on voice grants for Pro (below):

```json
"com.syncverse.unity": "https://github.com/simple-yet-efficient/syncverse-unity.git#v0.3.0",
"com.syncverse.voice": "https://github.com/simple-yet-efficient/syncverse-voice.git"
```

## Use

1. GameObject > SyncVerse > Voice Chat adds a `SyncVerseVoice` to the scene. Keep one per scene.
2. Connect and join a room as usual with `SyncVerseMaster` / `SyncVerseRoom`.
3. Done. When you join, the component spawns your voice peer, opens the microphone and starts sending while you
   speak. Other players play from the first view they own (their avatar). Set `AvatarTag` if they own several.

```csharp
var voice = SyncVerseVoice.Instance;
voice.Mode = TransmitMode.PushToTalk;      // or VoiceActivity (default), OpenMic
voice.PushToTalkHeld = myTalkAction.IsPressed (); // Input System; the legacy V key works too
voice.SetPlayerVolume (player.Id, 0.5f);
voice.SetPlayerMuted (player.Id, true);
voice.OnPlayerSpeakingChanged += (id, speaking) => nameplates[id].ShowSpeaker (speaking);
voice.AvatarResolver = p => avatars[p.Id].head;  // optional: where each player's voice comes from
```

Useful fields: `MuteSelf`, `Deafen`, `VadThresholdDb`, `VadHangoverMs`, `SpatialBlend` (0 for flat radio-style voice),
`MinDistance`, `MaxDistance`, `OutputMixerGroup`, `InputLevelDb` (for a mic meter), `Settings` (bitrate, frames per
packet, jitter buffer).

Platform notes:

- WebGL: the browser asks for the microphone on first use and gives you its echo cancellation. Audio starts after the
  first click or key press (autoplay rules).
- Android: the `RECORD_AUDIO` prompt is shown when the microphone starts.
- iOS: set Microphone Usage Description and tick "Prepare iOS for Recording" in Player Settings.
- Desktop and mobile have no echo cancellation. Use headphones, or push-to-talk.
- Every player must run the same `VoiceSettings`.

SyncVerse > Voice > Validate Setup checks the prefab and scene. If the packaged prefab does not import in your Unity
version, SyncVerse > Voice > Create Voice Peer Prefab builds one in `Assets/Resources` and the transport uses it.

### Editor panels

- **Window > SyncVerse > Voice Setup**: the SyncVerse setup wizard (server, connection test) with the Voice Demo scene.
- **Window > SyncVerse > Voice Diagnostics**: microphone, input level against the voice activity threshold, mute and
  deafen, who is speaking (with a per-player mute) and packet rates, live in Play Mode. If the microphone is missing,
  unplugged or denied it says how to fix it.

## Tiers

| | Simple (default) | Pro |
|---|---|---|
| Transport | Opus packets over the room connection | WebRTC through the SyncVerse voice server (LiveKit) |
| Extra server | none | SyncVerse Cloud with Voice Pro enabled for the project |
| Echo cancellation | WebGL only (browser) | everywhere WebRTC runs (browser, LiveKit SDK APM) |
| Platforms | all | **WebGL only.** The native backend for players and the editor (LiveKit Unity SDK) is an unsupported draft that has never run on a device, see [docs/pro-native.md](docs/pro-native.md) |
| Media | voice packets only | microphone audio only: clients subscribe to one remote microphone track per participant (the first; extras are ignored) and nothing else, and the voice server removes any participant that publishes video, screen share or data |

```csharp
voice.Tier = VoiceTier.Pro;          // your preference; the room decides (below). Never changed by the component.
voice.FallbackToSimple = true;       // default: if Pro gives up in a room, use Simple in that room
voice.OnTierChanged += tier => Debug.Log ("voice tier " + tier + ", preferred " + voice.Tier);
voice.OnProVoiceError += e => Debug.Log ("Pro voice: " + e);   // e.g. voice_disabled, disconnected: DUPLICATE_IDENTITY
Debug.Log (voice.ActiveTier);        // the tier running now
```

**Tier rules.** The room decides, so everyone in a room uses the same path:

- The room property `sv.voice` is `"pro"` or `"simple"`. The master client writes its own `Tier` there when the room has
  none (on join, and when it becomes master; turn off `PublishRoomTier` to manage the property yourself). Every
  client follows the room's value, and uses its own `Tier` only while the room has none.
- The first valid value a client sees in a room is locked for as long as it stays in that room. Later changes (or
  deleting the property) are ignored with one warning, so a master client cannot flip everyone between Pro and
  Simple. A master whose room value differs from its lock writes the locked value back, at most every 10 s. The
  room's first value still comes from whoever created the room: if every build of your game ships the same `Tier`,
  turn off `FollowRoomTier` and the room property is ignored altogether.
- `Tier` is a preference and is never overwritten. `ActiveTier` (read-only) is what runs: the room's tier, or Simple
  after a Pro fallback in this room (`ProFellBack`).
- Pro clients also play Simple packets, so a player who had to fall back is still heard by everyone. (A Simple client
  does not hear Pro, which is why the room decides.)
- A fallback lasts for the current room only. The next room starts from its `sv.voice` (or `Tier`) again.

**Retries.** Retryable failures (`rate_limited`, `voice_unavailable`, `voice_ccu_full`, `voice_platform_full`, network
errors, proxy 5xx, connect failures and the 10 s connect timeout) are retried with exponential backoff and full
jitter: attempt *n* waits a random time in [0, min(30 s, 1 s × 2^n)), never less than the server's `Retry-After`, at
most 6 times (about a minute). Only then, or on a non-retryable error (`voice_disabled`, `not_in_room`, `room_gone`,
`voice_minutes_exhausted`, `origin_not_allowed`, ...), does Pro give up, and with `FallbackToSimple` switch to Simple
for this room. `invalid_grant` / `invalid_ticket` get one fresh grant first; `invalid_session` drops the session and
gets one fresh grant. A connection that drops reconnects with the voice session after a random 0 to 3 s, so a voice
server restart does not bring every client back at once. Pro stops for good, with no reconnect and no fallback, when
LiveKit ends the session with `DUPLICATE_IDENTITY` (the same player connected elsewhere), `PARTICIPANT_REMOVED`,
`ROOM_DELETED`, or when the API answers `voice_kicked`; `ProPhase` is then `Stopped`.

**Tokens.** In Pro the component skips its own capture, codec and jitter buffer and drives an `IProVoiceBackend`.
Tokens come from `POST {ApiUrl}/voice/token` (default `https://syncverse.online/api`; the legacy `https://syncverse.aqaddoura.com/api` is still served, no redirect). A new token without a
session is asked for with `{appId, grant}`, where the grant is a short-lived, single-use credential the room server
signs for the joined player (`SyncVerseRoom.RequestVoiceGrant`, SDK 0.3.0 or newer). With an older SDK (0.2.x), or when
the room server issues no grant within 3 s (`GrantTimeoutSeconds`), it sends `{appId, ticket}` with the room ticket,
which the API accepts only while the player who joined with it is still in the room. Renewals send
`{appId, session}`. No player id is sent: the API reads it from signed data, and the media identity is
`p:<playerId>`. The App ID is `SyncVerseVoice.AppId` or, if that is empty, the one in SyncVerseSettings. Push-to-talk,
`MuteSelf`, `Deafen`, per-player volume and mute, avatar positions and `OnPlayerSpeakingChanged` behave the same in
both tiers.

**Who is heard.** A voice participant plays only when its media identity is `p:<n>` and its `sv.player` attribute
(set by the API from signed data) is the same `n`, and only while player `n` is in your game room. Anyone else is
muted and never reported as speaking, on every backend. Per-player mutes therefore follow the media identity, which a
client cannot choose.

**Microphone.** `IsTransmitting` is true in Pro only when the microphone permission was granted and the track is
live; a denied permission raises `OnMicrophoneError`. Muting (push-to-talk released, `MuteSelf`) releases the device
on WebGL (livekit-client `stopMicTrackOnMute`), so the browser's recording indicator goes off.

On WebGL, livekit-client 2.24.1 is loaded on first use from
`https://cdn.jsdelivr.net/npm/livekit-client@2.24.1/dist/livekit-client.umd.js`, checked against the SRI hash
`sha384-GpoGEkJlx2sLomFuCCD/fOOaQojhrcwfW03ncXAYsWGWrC3G72awbt2c21WDrOvH`. To self-host it, call
`WebGLProVoiceBridge.SetLibrary (url, integrity)` or set `ProBackend = new WebGLProVoiceBackend (url, integrity)`
before Start. A page that already defines `window.LivekitClient` skips the download. The project's allowed origins
must include the page's origin.

## How it works

Microphone → 16 kHz → 20 ms frames → voice activity detection → Opus (Concentus, managed C#) → two frames per packet
→ the player's `VoicePeer` view, sent as unreliable view state at 25 packets per second → the server relays it (and
drops it for listeners whose connection is backed up) → jitter buffer → Opus decode with loss concealment → a spatial
`AudioSource` (or a Web Audio `PannerNode` on WebGL).

About 35 kbps per talker per listener on the wire, nothing while silent. [docs/design.md](docs/design.md) has the
architecture choice (room relay now, WebRTC later behind `IVoiceTransport`), bandwidth and cost numbers, and a server
proposal.

Extension points: `IVoiceTransport` (another network path), `IVoiceCodecFactory` (another Opus build),
`IMicrophoneSource` (custom capture). Projects that already ship Concentus add the `SYNCVERSE_VOICE_NO_CONCENTUS`
scripting define.

## Status

| | |
|---|---|
| Implemented | yes: capture, VAD/push-to-talk, Opus, relay transport, jitter buffer, spatial playback, WebGL bridge, editor menus, sample |
| Compiles | yes: Unity 6000.3.30f1 and 2021.3.41f1, WebGL / Standalone / Android / iOS players and the editor (licence-free check, below) |
| Tested (local server) | logic only: 158 EditMode tests outside the editor; the WebGL jslib in headless Chromium with a fake mic. No voice has gone through a server yet |
| Tested (hosted) | no |
| Needs PC | yes: two clients talking in the editor + a build, a WebGL build in two tabs, prefab import. See [docs/MOHAMMED-CHECKLIST.md](docs/MOHAMMED-CHECKLIST.md) |
| Pro tier | draft: token flow (grant / ticket / session), retries with backoff, room-level tier, WebGL backend written, compiled and tested outside Unity (below). The native backend is an unsupported draft. No Pro call has been made from Unity yet |

Per part:

| Part | Implemented | Compiles | Tested | Needs editor / device |
|---|---|---|---|---|
| Packet codec (`VoicePacketCodec`) | yes | yes | 7 EditMode tests | no |
| Jitter buffer | yes | yes | 10 tests | no |
| Voice activity detector | yes | yes | 5 tests | tune thresholds on real mics |
| PCM ring buffer, resampler | yes | yes | 4 + 7 tests | no |
| Opus via Concentus (encode, decode, PLC) | yes | yes | 3 tests (round trip, PLC, settings) | CPU check on mobile and WebGL |
| `SyncVerseVoice` capture, send, receive | yes | yes | no | yes: two clients in one room |
| `RoomRelayTransport` + `VoicePeer` | yes | yes | no | yes |
| `VoicePeer.prefab` (hand-written YAML) | yes | n/a | no | yes: does it import? |
| `VoiceSpeaker` (`OnAudioFilterRead` + spatial) | yes | yes | no | yes: listen test, 3D panning |
| Desktop microphone (`UnityMicrophoneSource`) | yes | yes | no | yes |
| Android / iOS permissions | yes | yes (Android, iOS player builds) | no | yes: device |
| WebGL jslib bridge | yes | C# side yes | `Tools~/webgl-bridge-test.cjs`: mic capture, read, playback, destroy in headless Chromium (AudioWorklet and ScriptProcessor paths) | yes: real WebGL build in Chrome, Firefox, Safari |
| Editor menus | yes | yes | no | yes |
| Sample (`Samples~/VoiceDemo`) | yes | yes | no | yes |
| Pro: token client, JSON, retry policy, tier selection, state machine, one-microphone gate | yes | yes | 122 EditMode tests (backoff bounds, non-retryable stops, final disconnect reasons, room tier and its lock, fallback per room, identity rules, transmit state, one microphone per participant) | no |
| Pro: `SyncVerseVoice` Pro path (`SyncVerseVoice.Pro.cs`) | yes | yes | no | yes: Pro join, room tier, fallback to Simple, Pro hearing Simple |
| Pro: WebGL jslib (`SyncVerseVoicePro.jslib`) | yes | C# side yes | `Tools~/webgl-pro-test.cjs`: real livekit-client loads with SRI, wrong hash refused, its enums match; stub room: autoSubscribe off, microphone-only subscriptions, one microphone per participant (first wins, takeover after unpublish), unknown participants muted, mic options and release on mute, panner, z flip, speaking, deafen, disconnect reason, two quick connects | yes: WebGL build in two tabs against Voice Pro |
| Pro: LiveKit native backend (`SYNCVERSE_VOICE_LIVEKIT`) | unsupported draft | yes, against the LiveKit Unity SDK 2.1.1 source | no, never run | yes: install the SDK, editor + build + phone ([docs/pro-native.md](docs/pro-native.md)) |

"Compiles" means `Tools~/compile-check.sh` with the GameCI images for Unity 6000.3.30f1 and 2021.3.41f1, for the
WebGL, Standalone, Android, iOS players and the editor. "Tested" means the EditMode tests ran outside the editor with
that script: 158 passed on the 6000.3 image, 2026-12-06 (0.2.1), against com.syncverse.unity 0.3.0 (voice grants) and 0.2.1 (ticket path) (the 2021.3 image has no NUnit, so there it only compiles).
With the LiveKit Unity SDK source mounted at `/livekit`, the script also compiles the native Pro backend.

## Development

Same conventions as syncverse-unity: namespace `SyncVerse.Voice`, C# 9, no `record`/`init`, a space before call
parentheses, a committed `.meta` for every file (`python3 "Tools~/gen-meta.py"` creates missing ones and keeps
existing GUIDs).

Compile check and tests without a Unity licence:

```bash
docker run --rm -v "$PWD:/pkg" -v "/path/to/syncverse-unity:/sdk" -w /pkg \
    unityci/editor:ubuntu-6000.3.30f1-webgl-4 bash "Tools~/compile-check.sh"
```

The 2021.3 image has no NUnit; mount one and pass `-e NUNIT=/path/nunit.framework.dll`, or it compiles and skips the
tests. In the editor, the tests are under Window > General > Test Runner > EditMode.

The browser bridge on its own, in headless Chromium with a fake microphone (needs Node and Playwright):

```bash
PLAYWRIGHT=/path/to/node_modules/playwright CHROME=/path/to/chrome node "Tools~/webgl-bridge-test.cjs"
```

It drives the jslib functions the way `WebGLVoiceBridge` does, with a stand-in for the wasm heap. It can't tell you
whether Unity's WebGL build links the file or how the voice sounds.

The Pro jslib the same way (`OFFLINE=1` skips the two checks that download livekit-client from jsdelivr):

```bash
PLAYWRIGHT=/path/to/node_modules/playwright CHROME=/path/to/chrome node "Tools~/webgl-pro-test.cjs"
```

## Docs and help

- [Voice: Simple vs Pro](https://syncverse.online/docs/voice)
- [Voice quickstart](https://syncverse.online/docs/voice-quickstart)
- [Text chat](https://syncverse.online/docs/chat)
- [Unity SDK guide](https://syncverse.online/docs/sdk-unity)
- [Choose your SDK](https://syncverse.online/docs/choose-sdk): every engine SDK side by side, with its status
- [Troubleshooting and FAQ](https://syncverse.online/docs/troubleshooting): connection refusals, tickets, CORS and allowed origins, WebGL frames, microphone permissions, iOS and Android
- [Report a bug](https://syncverse.online/docs/report-a-bug): where issues go and what to include
- Product page: [VoiceVerse](https://voiceverse.online); live demo: https://voice.syncverse.online

## License

MIT, see [LICENSE.md](LICENSE.md). The vendored Concentus DLL is under the Opus BSD 3-clause licence
(`Runtime/Plugins/Concentus/LICENSE.txt`).
