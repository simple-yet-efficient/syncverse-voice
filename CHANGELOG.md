# Changelog

## 0.2.2: editor panels

Runtime API and voice packets unchanged. **Requires `com.syncverse.unity` 0.5.1** (its editor kit), so release and
install the SDK 0.5.1 first.

- Runtime effect of the new floor: the asmdef version define `SYNCVERSE_VOICE_GRANT` (SDK 0.3.0+) is now always set, so
  Voice Pro token requests always ask the room server for a voice grant and post `{appId, grant}`, falling back to
  `{appId, ticket}` only when no grant arrives within `GrantTimeoutSeconds`. Projects that stayed on SDK 0.2.x must
  upgrade the SDK.
- Declare the `com.unity.modules.androidjni` dependency. `UnityMicrophoneSource` uses `UnityEngine.Android.Permission`
  for the RECORD_AUDIO prompt, so Android builds failed with CS0103 in projects that don't enable that built-in module.
- **Voice Setup** (Window > SyncVerse > Voice Setup): the SyncVerse setup wizard with the Voice Demo sample; opens by
  itself once per project while the Voice Demo scene is missing.
- **Voice Diagnostics** (Window > SyncVerse > Voice Diagnostics): microphone device and state, input level meter with
  the voice activity threshold, mute and deafen toggles, who is speaking with a per-player mute, packets in/out per
  second, tier. Before Play it lists the recording devices. Empty and error states say what to do (no microphone,
  device not connected, permission denied, no voice in the scene).
- Voice Demo sample: finds or creates the room "voice-demo", so a second editor or build joins the first.
- EditMode tests for the diagnostics view-model and the empty/error state selection.

## 0.2.1: Voice Pro re-review fixes (N1, N5)

Patch: no breaking change, still depends on `com.syncverse.unity` 0.2.0 (voice grants switch on with 0.3.0 through the
asmdef version define, as in 0.2.0). Pro is still a draft and WebGL-only.

- One microphone per participant (N1): the WebGL backend and the native draft subscribe to at most one microphone
  audio track per remote participant. The first one seen wins; further microphone publications from the same
  participant stay unsubscribed (one that got subscribed anyway is unsubscribed and never played) and a warning is
  logged once per participant. When the chosen track is unpublished, the participant's next microphone publication
  takes its place; leaving or disconnecting clears the choice. New pure helper `ProVoiceTrackGate` (shared rule,
  mirrored in `SyncVerseVoicePro.jslib`). The server-side limit (remove a participant with more than one track) is
  the cloud's half of N1.
- Room tier lock (N5): the first valid `sv.voice` value a client sees in a room is kept for as long as it stays in that
  room. Later changes, including deleting the property, are ignored and logged once, so a hostile or buggy master
  client can no longer flip the room between Pro and Simple (which made every client leave and re-mint). Within one
  room the tier now changes at most twice, both times because of this client's own join: preference → the room's
  first value, and Pro → Simple on a fallback. A master client whose room value no longer matches its lock writes the
  locked value back, at most once every 10 s (`VoiceTierSelector.RepublishInterval`). New
  `SyncVerseVoice.FollowRoomTier` (default on): off ignores `sv.voice` and always uses `Tier`, for games where every
  build ships the same tier so no player chooses it. `VoiceTierSelector`: `Locked`, `LockedTier`,
  `PublishValue (...)`, `TakeIgnoredChange (out value)`, `Update (..., followRoom)`.
- Residual: the room's first value still comes from whoever creates the room. Taking the tier from the voice token
  endpoint (a project setting) would close that; it needs a cloud change and is not part of this release.
- Tests: 158 EditMode tests outside the editor (148 before): the gate, the lock, a master flipping the value 200
  times (no switch), the rate-limited write-back. `Tools~/webgl-pro-test.cjs` adds seven checks (three microphones
  from one participant, the takeover after unpublish, participants present at connect).
- Default `ApiUrl` (`VoiceTokenClient.DefaultApiUrl`) is now `https://syncverse.online/api` (was
  `https://syncverse.aqaddoura.com/api`, which is still served with no redirect, so shipped builds keep working).

## 0.2.0: Voice Pro hardening

Fixes from the Voice Pro security review (2026-12-06). Pro is still a draft and WebGL-only.

- Audio only (H1): the WebGL backend and the native draft connect with auto-subscribe off and subscribe only to remote
  microphone audio publications; video, screen share and data are never subscribed, and a non-audio track that gets
  subscribed anyway is dropped.
- Who is heard (M1): a participant is a player only when its media identity is `p:<n>` and its `sv.player` attribute
  says the same `n`; unknown participants are muted and never reported as speaking on every backend (WebGL used to
  play them, native silenced them). Players not in the game room stay muted, and are muted again when they leave.
  `ProVoiceRules.TryParsePlayer`.
- Credentials (M1/H3): token requests no longer send `playerId`. With com.syncverse.unity 0.3.0 or newer (asmdef
  version define `SYNCVERSE_VOICE_GRANT`) the component asks the room server for a voice grant
  (`SyncVerseRoom.RequestVoiceGrant`) and posts `{appId, grant}`; otherwise, or when no grant arrives within
  `GrantTimeoutSeconds` (3 s), `{appId, ticket}`. Renewals still post `{appId, session}`. The package still builds
  against SDK 0.2.x. `VoiceTokenClient.BuildBody (appId, ticket, session, grant)`; the old overload with a player id is
  obsolete and ignores it. `ProVoiceToken.PlayerId`.
- Room-level tier (H6): new room property `sv.voice` ("pro" / "simple"), written by the master client from its `Tier`
  when missing (`PublishRoomTier`); every client follows it. `Tier` is a preference and is never overwritten; the tier
  in use is the read-only `ActiveTier` (`ProFellBack` after a fallback). Pro clients also play Simple packets. A
  fallback lasts for the current room only. `VoiceTierSelector`.
- Retries (H6/M7): retryable errors use exponential backoff with full jitter (1 s base, 30 s cap, 6 attempts, at least
  `Retry-After`, `ProVoiceRetryPolicy`) before any fallback; connect failures and timeouts are retried too, and proxy
  5xx errors count as retryable. `invalid_grant` / `invalid_ticket` get one fresh grant, `invalid_session` drops the
  session for one fresh grant. A dropped connection re-mints after a random 0 to 3 s (`ReconnectSpread`). The
  `RetryDelay` field is gone.
- Disconnect reasons (M7): the WebGL backend passes LiveKit's disconnect reason to C#
  (`IProVoiceBackend.DisconnectReason`, new member). `DUPLICATE_IDENTITY`, `PARTICIPANT_REMOVED`, `ROOM_DELETED` and the
  API's `voice_kicked` stop Pro for good (`ProPhase` `Stopped`): no reconnect and no fallback.
- Microphone: `IsTransmitting` is true in Pro only when the mic was granted and is live (it was true after a denied
  permission); a Pro mic failure raises `OnMicrophoneError`. The WebGL backend publishes with `stopMicTrackOnMute`, so
  muting releases the device; the native draft unpublishes and stops capture while muted. `StartMicrophone` no longer
  opens Unity's microphone while Pro runs.
- WebGL: two quick `Connect` calls (or a `Disconnect` during a connect) no longer leave a second room connected.
- Native backend: documented as an unsupported draft that has never run on a device.
- Tests: 148 EditMode tests outside the editor (68 before); `Tools~/webgl-pro-test.cjs` covers the new jslib behaviour.
  `compile-check.sh` sets `SYNCVERSE_VOICE_GRANT` from the mounted SDK's version.

## Voice Pro (draft)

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
