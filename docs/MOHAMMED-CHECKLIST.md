# SyncVerse Voice: editor checklist

Done without a Unity licence: the package compiles for WebGL, Standalone, Android, iOS and the editor on Unity
6000.3.30f1 and 2021.3.41f1; the 36 logic tests pass (packet codec, jitter buffer, VAD, ring buffer, resampler, Opus
round trip); and the browser bridge (`SyncVerseVoice.jslib`) runs in headless Chromium with a fake microphone, both
the AudioWorklet path and the ScriptProcessor fallback. Nobody has spoken into it yet. This list is what's left, in
order. About two hours; you need a headset with a microphone, ideally two machines or two headsets.

Opus is Concentus, a managed C# port, shipped as `Runtime/Plugins/Concentus/Concentus.dll`. There is no native
plugin to build for any platform.

## 1. Install

- Unity Hub with **Unity 6000.3.30f1**, modules: WebGL Build Support, Windows Build Support (IL2CPP). Android Build
  Support only if you will test a phone (section 6).
- Git on PATH.
- A SyncVerse Cloud App ID: sign in at https://syncverse.aqaddoura.com/login?plan=free, create a project, copy its
  App ID. (Or a local server: clone `simple-yet-efficient/syncverse-server`, `npm install && npm run build &&
  PORT=9000 npm start`.)
- Headphones. Desktop builds have no echo cancellation; with speakers the two clients feed back.

## 2. Project

```bash
mkdir syncverse-test && cd syncverse-test
git clone git@github.com:simple-yet-efficient/syncverse-unity.git && (cd syncverse-unity && git checkout v0.2.0)
git clone git@github.com:simple-yet-efficient/syncverse-voice.git
```

1. Unity Hub > New project > Universal 3D, Unity 6000.3.30f1, name `VoiceTest`, inside `syncverse-test`.
2. Close Unity. In `VoiceTest/Packages/manifest.json` add:

   ```json
   "com.syncverse.unity": "file:../../syncverse-unity",
   "com.syncverse.voice": "file:../../syncverse-voice",
   "com.unity.test-framework": "1.4.5"
   ```

3. Open the project. **Expect:** no red Console errors.
4. Edit > Project Settings > Player > Other Settings > Active Input Handling = **Both** (the demo moves with the
   legacy Input Manager; restart when asked).
5. SyncVerse > Cloud Setup: paste the App ID (this writes `Assets/Resources/SyncVerseSettings`).
6. SyncVerse > Voice > Validate Setup. **Expect:** it finds `SyncVerseVoice/VoicePeer` in Resources. The prefab is
   hand-written YAML, so this is the first real import test. If it reports a problem, run SyncVerse > Voice > Create
   Voice Peer Prefab, note that the packaged one failed, and continue.
7. Window > General > Test Runner > EditMode > Run All. **Expect:** 36 passed.
8. Package Manager > In Project > SyncVerse Voice > Samples > Voice Demo > Import.

## 3. Demo scene

1. New scene (Basic). Add a Plane at 0,0,0.
2. Make an avatar prefab: GameObject > 3D Object > Capsule, add `SyncVerseView` and `SyncTransform`, drag it into
   `Assets/Resources/` as `Avatar.prefab`, delete it from the scene.
3. Empty GameObject `Bootstrap` with `VoiceDemoBootstrap`: `ServerUrl` empty (uses the App ID from step 2.5),
   `RoomName` = `voice-demo`, `AvatarPrefab` = `Avatar`.
4. Save as `Assets/VoiceDemo.unity`; add it to Build Profiles > Scene List.

## 4. Two players: editor + Windows build

Multiplayer Play Mode virtual players share one microphone and one audio output, so use a build for the second
player. Build Profiles > Windows > Build to `Builds/Win`, run it, then press Play in the editor.

| # | Do | Expect |
|---|---|---|
| 1 | Look at the overlay in both | `Mic: Running`, the level bar moves when you speak |
| 2 | Speak into A | A shows `TRANSMITTING` while you talk and ~300 ms after; B hears you, B's row for A shows `*`, `rx` grows |
| 3 | Speak into B | A hears B |
| 4 | Stay quiet 10 s | nothing transmits; `Packets sent` stops growing |
| 5 | Toolbar: Push to talk, hold V (the on-screen button works too, less reliably) | sends only while held |
| 6 | B: move A's volume slider down, then tick mute | A gets quieter, then silent, in B only |
| 7 | "Mute myself" in A | B hears nothing from A |
| 8 | Walk A's capsule away (WASD) and to the side | B hears A quieter and panned |
| 9 | Talk for 2 minutes | no growing delay; `lost`/`late`/`underruns` near zero on the same LAN |
| 10 | Close the build | A's speaker for B disappears; no errors in the editor |
| 11 | Check latency | clap near the mic: the delay you hear in the other client is under ~300 ms |

## 5. WebGL

Build Profiles > Web > Build And Run (Unity serves it on localhost, which counts as a secure origin for the
microphone). Open the same URL in a second tab, or on a second machine over https.

| # | Do | Expect |
|---|---|---|
| 1 | Load the page | the browser asks for the microphone; allow it |
| 2 | Click once in the page | audio starts (autoplay rule) |
| 3 | Speak in tab A with headphones | tab B plays it; tab A's `TRANSMITTING` toggles |
| 4 | Deny the mic in a new tab | overlay shows the mic as failed; the page keeps running and still plays others |
| 5 | Repeat 1–3 in Firefox and, if you have a Mac, Safari | same |
| 6 | F12 console | no errors from `SyncVerseVoice` |

## 6. Optional: Android

Build Profiles > Android, Build And Run on a phone. Expect the microphone permission prompt on first join, then
checks 4.2 and 4.3 with the editor. Note CPU use if the phone gets warm (Concentus is managed code).

## 7. Store screenshots (1920×1080, PNG)

1. Two windows side by side, both overlays visible, one `TRANSMITTING`, the other showing the `*` speaking marker.
2. Game view from above with two capsules apart and the overlay, to show spatial voice.
3. The `SyncVerseVoice` inspector (transmit mode, VAD, playback, codec settings).
4. WebGL in a browser with the microphone permission prompt.
5. Optional: a phone and a PC in the same room.

Asset Store key images (Publisher Portal): icon 160×160, card 420×280, cover 1950×1300, social 1200×630. A
30-second video with sound (two people talking, one walking away) sells this package better than stills.

## 7b. Voice Pro (needs a SyncVerse Cloud project with Voice Pro enabled)

| # | Do | Expect |
|---|---|---|
| 1 | WebGL build, `SyncVerseVoice.Tier = Pro`, App ID of a Voice Pro project; open two tabs, join the same room | the first tab (master) sets room property `sv.voice = pro`; `ProPhase` Connected in both, both hear each other, F12 shows livekit-client loaded from jsdelivr with no SRI error and a `POST /voice/token` body with `grant` (SDK 0.3.0) and no `playerId` |
| 2 | Walk one avatar away | volume drops and pans |
| 3 | Disable Voice Pro for the project in the dashboard, rejoin | `OnProVoiceError` voice_disabled, `OnTierChanged` Simple, Simple voice works, `voice.Tier` still Pro, `ActiveTier` Simple |
| 4 | Third tab with `Tier = Simple` joins the Pro room | it follows the room: `ActiveTier` Pro |
| 5 | Block `syncverse.aqaddoura.com/api/voice` in one tab's DevTools (request blocking), join | console shows retries with growing, jittered delays; after about a minute that tab falls back to Simple and the Pro tabs still hear it |
| 6 | Deny the microphone in one tab | `IsTransmitting` stays false, `OnMicrophoneError` fires |
| 7 | Same logged-in user in two tabs of the same room (same player) | no endless kick loop: the replaced tab stops Pro (`ProPhase` Stopped, `disconnected: DUPLICATE_IDENTITY`) |
| 8 | Mute push-to-talk | the browser's microphone indicator goes off while not talking |
| 9 | Native: [pro-native.md](pro-native.md) (unsupported draft) | editor + build talk over Pro, or a list of what fails |

## 8. Send back to Ahmed

- The tables from sections 4 and 5 with pass/fail per line, Unity version, browsers used.
- Whether the packaged `VoicePeer.prefab` imported (step 2.6).
- Console errors or warnings as text (`%LOCALAPPDATA%\Unity\Editor\Editor.log`) and browser console errors.
- How it sounds: choppy, robotic, delayed, echo? Values you changed for VAD threshold or jitter buffer that worked
  better.
- The screenshots and the short video from section 7.
- Fixes, if any, as a pushed branch on `syncverse-voice`.
- Decisions: Asset Store price (draft says free), publishing under the SyE publisher account, when repos go public.

Simple needs no secrets. Pro needs only the App ID of a project with Voice Pro enabled (public, not a secret).
