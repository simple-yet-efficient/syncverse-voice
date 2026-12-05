# Store listings (draft)

Drafts for the Unity Asset Store and OpenUPM. Not submitted. Screenshots, the store account and the final price are
Mohammed's call. Do not submit before the editor checks in docs/MOHAMMED-CHECKLIST.md pass: as of 2026-12-05 the
package compiles and its logic tests pass, but it has not run in the editor.

## Unity Asset Store

Title: SyncVerse Voice: spatial voice chat for multiplayer

Category: Tools / Network (secondary: Audio)

Price: free (drives SyncVerse Cloud sign-ups). Alternative: free with the SDK, paid "Pro" later for WebRTC transport.

Short description (store card, 160 chars max):
Spatial voice chat for SyncVerse rooms. Opus, push-to-talk or voice activation, per-player volume. Works in WebGL.

Long description:

Add voice chat to a SyncVerse multiplayer game with one component. Players hear each other from where their
characters stand, and the same code runs on Windows, macOS, Linux, Android, iOS and in the browser.

What you get:
- Opus voice at 16 kbps, encoded in pure C# (Concentus), so there are no native plugins to build per platform.
- Voice activation with an adaptive noise floor, or push-to-talk, or an open mic.
- A jitter buffer with packet-loss concealment and Opus forward error correction.
- 3D voice through a normal AudioSource (mixer groups, rolloff, spatial blend), or flat radio-style voice.
- Mute and volume per player, deafen, mute self, speaking events for nameplate icons.
- WebGL support through a small browser bridge with the browser's echo cancellation and noise suppression.
- No extra server and no NAT setup: voice uses the room connection your game already has, on SyncVerse Cloud or on
  your own open-source SyncVerse server.

Requirements: Unity 2021.3 or newer, the SyncVerse SDK (com.syncverse.unity 0.2.0, free, MIT).

Bandwidth: about 35 kbps per person talking, per listener, and nothing while silent.

Known limits: no echo cancellation on desktop and mobile (use headphones or push-to-talk); every player in the room
hears every talker (proximity channels are planned).

Keywords: voice chat, VoIP, Opus, push to talk, proximity chat, multiplayer, WebGL, networking, SyncVerse

Licence notes for the submission form: MIT; contains Concentus 1.1.7 (BSD 3-clause, Opus licence) as a managed DLL.

Screenshots to make (need the editor): the demo overlay with mic meter and player list; the inspector of
SyncVerseVoice; a scene with two avatars and speaking icons; the WebGL build in a browser tab.

## OpenUPM

Package name: com.syncverse.voice

Repository: https://github.com/simple-yet-efficient/syncverse-voice (must be public before submitting)

Submission file (`data/packages/com.syncverse.voice.yml` in openupm/openupm):

```yaml
name: com.syncverse.voice
displayName: SyncVerse Voice
description: Spatial voice chat for SyncVerse rooms. Opus (managed), VAD or push-to-talk, jitter buffer, WebGL bridge.
repoUrl: 'https://github.com/simple-yet-efficient/syncverse-voice'
parentRepoUrl: null
licenseSpdxId: MIT
licenseName: MIT License
topics:
  - audio
  - network
hunter: simple-yet-efficient
gitTagPrefix: 'v'
gitTagIgnore: ''
minVersion: '0.1.0'
```

Order: com.syncverse.unity has to be on OpenUPM first, so this package's dependency resolves from the registry.
