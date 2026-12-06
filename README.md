# SyncVerse Voice

Voice chat for [SyncVerse](https://github.com/simple-yet-efficient/syncverse-unity) rooms in Unity. Players hear each
other from their avatars' positions. It runs on Windows, macOS, Linux, Android, iOS and WebGL, and it needs no extra
server: Opus packets travel over the room connection SyncVerse already has.

Version 0.1.0 is a draft. It compiles and its codec tests pass, but nobody has spoken into it yet. See the status
table.

## Install

Unity 2021.3 or newer. Add both packages to `Packages/manifest.json` (UPM cannot resolve git dependencies of git
packages, so the SDK line is needed even though this package declares it):

```json
"com.syncverse.unity": "https://github.com/simple-yet-efficient/syncverse-unity.git#v0.2.0",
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
| Tested (local server) | logic only: 36 EditMode tests outside the editor; the WebGL jslib in headless Chromium with a fake mic. No voice has gone through a server yet |
| Tested (hosted) | no |
| Needs PC | yes: two clients talking in the editor + a build, a WebGL build in two tabs, prefab import. See [docs/MOHAMMED-CHECKLIST.md](docs/MOHAMMED-CHECKLIST.md) |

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

"Compiles" means `Tools~/compile-check.sh` with the GameCI images for Unity 6000.3.30f1 and 2021.3.41f1, for the
WebGL, Standalone, Android, iOS players and the editor. "Tested" means the EditMode tests ran outside the editor with
that script: 36 passed (on the 6000.3 image; the 2021.3 image has no NUnit, so there it only compiles). Last run
2026-12-05.

## Deploying

The simple option needs no server. For the professional LiveKit/WebRTC option see [docs/DEPLOY.md](docs/DEPLOY.md).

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

## License

MIT, see [LICENSE.md](LICENSE.md). The vendored Concentus DLL is under the Opus BSD 3-clause licence
(`Runtime/Plugins/Concentus/LICENSE.txt`).
