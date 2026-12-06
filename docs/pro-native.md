# Voice Pro on native platforms

Voice Pro (`SyncVerseVoice.Tier = Pro`) sends voice over WebRTC through the SyncVerse voice server (a LiveKit SFU)
instead of the room socket. On WebGL the browser does everything (`SyncVerseVoicePro.jslib` + livekit-client). On
Windows, macOS, Linux, Android, iOS and in the editor, Pro needs a native WebRTC stack. This package ships
`LiveKitNativeBackend` for that.

> **Not supported.** `LiveKitNativeBackend` is a draft. It compiles against the LiveKit Unity SDK 2.1.1 source, but it
> has never run in the editor, in a standalone build or on a phone. Do not ship it and do not list native Pro as a
> supported platform. WebGL is the only supported Pro platform today. The steps below are how it gets tested.

Without the SDK, `Tier = Pro` on a native platform fails with `pro_unsupported`. If `FallbackToSimple` is on (the
default), the component switches to Simple and voice keeps working.

## Why the LiveKit Unity SDK and not com.unity.webrtc

| | LiveKit Unity SDK (`io.livekit.livekit-sdk`) | Unity WebRTC (`com.unity.webrtc`) |
|---|---|---|
| Talks to a LiveKit server | yes: signalling, reconnects, subscriptions, active speakers, participant attributes are built in | no: we would write the LiveKit signalling protocol (protobuf over WebSocket, offer/answer, trickle ICE, reconnect) ourselves |
| Echo cancellation / noise suppression / AGC on the mic | yes: `MicrophoneSource` with `AudioProcessingOptions` (WebRTC APM, and iOS VPIO when hardware is preferred) | partial: raw tracks; APM depends on the platform |
| Platforms | Windows, macOS, Linux, Android, iOS (native `livekit_ffi` per platform) | Windows, macOS, Linux, Android, iOS |
| Same server as the WebGL path | yes | only after we build the client protocol |
| Maintained by | LiveKit (matches the server we run) | Unity (has gone quiet for long periods) |
| Cost | the native plugins add roughly 10–20 MB per platform | similar |

The SDK is the only option that works with our LiveKit server without writing a signalling client. Its API is close
to livekit-client in the browser, so the native backend mirrors the jslib.

## What the backend does

- Connects with the token from `POST {ApiUrl}/voice/token`, like WebGL: `{appId, grant}` (or `{appId, ticket}` with
  SDK 0.2.x) first, then `{appId, session}`. No player id is sent.
- Audio only: `RoomOptions.AutoSubscribe = false`; on `TrackPublished` (and for tracks already there on connect) it
  subscribes only to publications with `TrackKind.KindAudio` and `TrackSource.SourceMicrophone`, and unsubscribes
  anything else that arrives.
- Microphone: `MicrophoneSource` (echo cancellation, noise suppression, AGC on) → `LocalAudioTrack` → published as
  `TrackSource.SourceMicrophone` at 32 kbps. Push-to-talk released and `MuteSelf` unpublish the track and stop the
  capture, so the device is released; talking again publishes a new track (expect a short delay on the first words).
- Each remote participant gets a hidden GameObject with an `AudioSource` fed by `AudioStream`, moved to the player's
  avatar every frame. Unity's own 3D audio and `AudioListener` do the panning, using the component's `SpatialBlend`,
  `MinDistance` and `MaxDistance`.
- Players are matched by media identity: `p:<n>` with the attribute `sv.player` equal to `n` (both set by the API from
  signed data). Any other participant is unknown and stays muted, as does a player who is not in the game room.
- Disconnects: `DisconnectedWithReason` reports the LiveKit reason. `DUPLICATE_IDENTITY`, `PARTICIPANT_REMOVED` and
  `ROOM_DELETED` stop Pro for good; other reasons reconnect with the session after a random delay.
- Speaking comes from LiveKit's `ActiveSpeakersChanged`.
- Asks for microphone permission with `Application.RequestUserAuthorization` before it starts the mic.

## Set it up in the editor (Mohammed)

Needs Unity 2022.3 or newer, because the LiveKit SDK needs it. Simple voice still works on 2021.3.

1. Package Manager > + > Add package from git URL:
   `https://github.com/livekit/client-sdk-unity.git#v2.1.1`
   (the SDK keeps its native libraries in Git LFS; if the import is missing `livekit_ffi` plugins, install
   [git-lfs](https://git-lfs.com) and add the package again).
2. Nothing else to configure: `SyncVerse.Voice.asmdef` already references the `LiveKit` assembly and defines
   `SYNCVERSE_VOICE_LIVEKIT` when `io.livekit.livekit-sdk` 2.1.0 or newer is installed (Version Defines). Check that
   Player Settings > Scripting Define Symbols does **not** need the define added by hand. If the console says
   `LiveKitNativeBackend` is missing, add `SYNCVERSE_VOICE_LIVEKIT` there and report it.
3. Without the SDK installed, check that the asmdef's reference to the missing `LiveKit` assembly causes no console
   error. If it does, report the message; the fix is to move the reference out and document the manual step.
4. On the `SyncVerseVoice` component set Tier = Pro, App ID = a project with Voice Pro enabled in the SyncVerse
   dashboard (or leave it empty to use the App ID in SyncVerseSettings). **Set the tier before joining a room**: the
   first token needs the room ticket, which expires after about 30 seconds.
5. Play in the editor and a standalone build in the same room. Expect `ProPhase` = Connected within a few seconds,
   `ProIdentity` set, both sides hear each other, the speaking marker moves, and walking away lowers the volume.
6. Turn off Wi-Fi on one side for 20 seconds, then on: Pro should reconnect with a new token through the session,
   after backoff with jitter. Only when retries are exhausted (about a minute) does it switch to Simple for this room
   (with `FallbackToSimple` on) and fire `OnTierChanged`; `Tier` keeps its value.
7. Android: Build And Run on a phone. Expect the microphone prompt, then the same as step 5. iOS: Microphone Usage
   Description must be set; the SDK's iOS plugin also needs "Prepare iOS for Recording" on.

Send back: the Unity version, the console output, which steps passed, and how it sounds (echo, delay).

## Known limits of the draft

- Unsupported: not run on any device. The API calls were checked against the SDK source (2.1.1) and compile with
  `Tools~/compile-check.sh` when the SDK source is mounted at `/livekit`, nothing more.
- `MicrophoneDevice` is the default device; pick another by setting it on the backend before Start.
- `SetListener` is a no-op: Unity's `AudioListener` handles the listener.
- If the LiveKit SDK changes its `Room` or `MicrophoneSource` API after 2.1.x, this file needs updating.
