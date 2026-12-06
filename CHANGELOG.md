# Changelog

## Unreleased: Voice Pro (draft)

- `SyncVerseVoice.Tier` (`VoiceTier.Simple` default, `VoiceTier.Pro`), `FallbackToSimple` (default true), `ApiUrl`,
  `AppId`, `OnTierChanged`, `OnProVoiceError`, `ProPhase`, `ProError`, `ProIdentity`. In Pro the component bypasses
  capture, codec and jitter buffer and drives an `IProVoiceBackend`.
- `VoiceTokenClient`: `POST {ApiUrl}/voice/token` with `{appId, ticket, playerId}` (ticket from
  `SyncVerseRoom.Current.Info.Ticket`), then `{appId, session}`. No SDK change was needed.
- `ProVoiceController`: the token / connect / retry / fallback state machine. A refusal or no connection within 10 s
  falls back to Simple when `FallbackToSimple` is on.
- WebGL backend: `SyncVerseVoicePro.jslib` loads livekit-client 2.24.1 from jsdelivr with an SRI hash (overridable),
  publishes the mic with AEC/NS/AGC, routes each remote track through an HRTF PannerNode, maps players by the
  `sv.player` attribute and reports active speakers. C# bridge `WebGLProVoiceBridge` (no-op outside WebGL).
- Native backend draft `LiveKitNativeBackend` for the LiveKit Unity SDK 2.1.x, compiled only with
  `SYNCVERSE_VOICE_LIVEKIT` (set automatically by the asmdef's version define). See docs/pro-native.md.
- 32 new EditMode tests (token JSON, error codes, request bodies, state machine); `Tools~/webgl-pro-test.cjs`;
  `compile-check.sh` syntax-checks every jslib and optionally compiles the LiveKit backend.

## 0.1.0 (unreleased)

First draft. Compiles against com.syncverse.unity 0.2.0 on Unity 2021.3 and 6000.3 (WebGL, Standalone, Android, iOS,
editor) and passes its 36 EditMode tests outside the editor (re-checked 2026-12-05). The WebGL jslib also runs in
headless Chromium with a fake microphone (`Tools~/webgl-bridge-test.cjs`). Not yet run inside the editor or on a
device; see docs/MOHAMMED-CHECKLIST.md.

- `SyncVerseVoice` drop-in: microphone capture, voice activity detection or push-to-talk, Opus encode, send, and one
  spatial `VoiceSpeaker` per remote player that follows their avatar.
- `RoomRelayTransport`: voice packets as unreliable view state of a per-player `VoicePeer` prefab. No server changes.
- `IVoiceTransport`, `IVoiceCodecFactory` and `IMicrophoneSource` seams for WebRTC, another Opus build, or custom capture.
- Concentus 1.1.7 (managed Opus) vendored; opt out with the `SYNCVERSE_VOICE_NO_CONCENTUS` define.
- WebGL bridge (`SyncVerseVoice.jslib`): getUserMedia with the browser's echo cancellation, AudioWorklet capture and
  playback, HRTF PannerNode per speaker.
- Editor: GameObject > SyncVerse > Voice Chat, SyncVerse > Voice > Create Voice Peer Prefab, Validate Setup.
- Licence-free compile check and test run: `Tools~/compile-check.sh`.
- Browser bridge test without Unity: `Tools~/webgl-bridge-test.cjs` (Playwright + Chromium).

Fixes found while adding voice to the Hot Potato demo:

- `RoomRelayTransport` destroys this player's `VoicePeer` when the room goes away. The SDK keeps views you owned in
  the scene after a disconnect, so every leave and rejoin left one more peer object behind.
- Leaving a room now raises `OnPlayerSpeakingChanged (id, false)` for anyone who was speaking, so speaking
  indicators don't stay lit.
- `StopMicrophone` resets the level, so `InputLevelDb` reads silence instead of the last frame before the stop.
- The bridge test also covers stopping during the permission prompt and a quick stop + start.
