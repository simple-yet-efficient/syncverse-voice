# Changelog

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
