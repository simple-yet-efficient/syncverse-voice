# Voice demo

One script, one scene. Two copies of the game (two builds, or a build plus the editor) in the same room can talk.

## Scene

1. New empty scene. Keep the Main Camera (it has the AudioListener). Add a Plane at the origin as a floor.
2. Empty GameObject "Bootstrap" with `VoiceDemoBootstrap`.
   - `ServerUrl`: empty to use your `Resources/SyncVerseSettings` asset (SyncVerse > Cloud Setup, hosted test
     server), or `ws://localhost:9000` for a local syncverse-server.
   - `RoomName`: both copies must use the same name (default `voice-demo`).
   - `AvatarPrefab`: optional. A prefab in a `Resources` folder with `SyncVerseView` + `SyncTransform` and a visible
     mesh (a capsule). Set it and voice becomes 3D: walk with WASD / arrows and hear the other player pan and fade.
     Leave it empty and `SpatialBlend` is set to 0 (flat voice).
3. Optional: GameObject > SyncVerse > Voice Chat to tweak settings in the inspector. Without it the bootstrap adds a
   `SyncVerseVoice` with defaults.

## What to check

- The overlay shows `Mic: Running` and the level bar moves when you speak; `TRANSMITTING` appears while you talk and
  about 300 ms after.
- The other client's row shows `*` while you talk and its `rx` counter grows; `lost`, `late` and `underruns` stay
  near zero on a LAN.
- Volume slider and mute toggle act on that player only.
- With avatars: walk away and the voice gets quieter; walk to the side and it pans.
- WebGL: click once in the page before expecting audio; allow the microphone prompt.

Use headphones on desktop and mobile; there is no echo cancellation outside the browser.
