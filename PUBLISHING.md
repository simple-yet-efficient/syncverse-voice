# Publishing com.syncverse.voice

Who: Ahmed makes the repo public and publishes the draft release, which creates tag `v0.2.1`. Mohammed runs the editor checks, uploads to the Asset Store and submits it to OpenUPM.

The release artifacts are on the **draft** GitHub release `v0.2.1` (Releases page, visible to org members). A draft creates no tag until it is published; its target is pinned to the commit the artifacts were built from, not `main`, so publishing it tags exactly that commit. (The earlier draft `v0.1.0` was retargeted and rebuilt as `v0.2.1`: 0.1.0 and 0.2.0 were never published.)

| Store | Artifact | Built by |
|---|---|---|
| OpenUPM | none to upload: OpenUPM builds tag `v0.2.1` from the public repo (the same files as `com.syncverse.voice-0.2.1.tgz`, attached for reference) | `npm pack` |
| Unity Asset Store | `SyncVerse-Voice-0.2.1.unitypackage`, with `SyncVerse-Voice-0.2.1.contents.tsv` and `SHA256SUMS` | `release-automation/tools/make-unitypackage.py --samples` |
| Git URL (works today for org members) | `https://github.com/simple-yet-efficient/syncverse-voice.git#v0.2.1` once the tag exists, next to the SDK's git URL | nothing |

The `.unitypackage` holds:

- `Packages/com.syncverse.voice/` (this package, embedded);
- `Packages/com.syncverse.unity/` (the SyncVerse SDK 0.3.0, tag `v0.3.0`, bundled so Voice Pro gets voice grants: it is not on Unity's registry, so a dependency alone would not resolve for Asset Store buyers; an embedded package also satisfies this package's `"com.syncverse.unity": "0.2.0"` dependency);
- `Assets/Samples/SyncVerse Voice/0.2.1/Voice Demo/`: the `Samples~` sample, copied where Package Manager's "Import" button would put it, because the Asset Store uploader and importer skip folders ending in `~`.

`LISTING.md`, `PUBLISHING.md`, `CLAUDE.md`, `docs/MOHAMMED-CHECKLIST.md` and `Tools~/` are left out of both the `.unitypackage` and the OpenUPM tarball (`.npmignore`).

## Needed first

- [ ] Mohammed's editor run in `docs/MOHAMMED-CHECKLIST.md` (two clients, plus the device mic tests). Do not submit before it passes.
- [ ] `com.syncverse.unity` on OpenUPM first (see syncverse-unity `PUBLISHING.md`), or OpenUPM installs of this package cannot resolve the dependency.
- [ ] Repo public (OpenUPM clones it anonymously).
- [ ] Tag `v0.2.1`: publish the draft release (`gh api -X PATCH repos/simple-yet-efficient/syncverse-voice/releases/<id> -F draft=false`; id from `gh api repos/simple-yet-efficient/syncverse-voice/releases --jq '.[] | select(.tag_name=="v0.2.1") | .id'`).
- [ ] Asset Store: a new package draft in the Publisher Portal (https://assetstore.unity.com/publishers/23076), category Tools / Network (secondary: Audio), price per `LISTING.md`; screenshots and key images (`LISTING.md`).

## Asset Store upload

1. `gh release download v0.2.1 -R simple-yet-efficient/syncverse-voice -p 'SyncVerse-Voice-*' -p SHA256SUMS && sha256sum -c SHA256SUMS`
2. Open a Unity 2021.3+ project with *Asset Store Publishing Tools* (`com.unity.asset-store-tools`).
3. **Tools > Asset Store > Uploader**, sign in, pick the draft, **Pre-exported .unitypackage**, select `SyncVerse-Voice-0.2.1.unitypackage`, **Upload**.
4. Publisher Portal: copy from `LISTING.md`, add the images, release notes = the `0.2.1` CHANGELOG section, **Submit**.

## OpenUPM

1. After the repo is public, the tag exists and `com.syncverse.unity` is on OpenUPM: https://openupm.com/packages/add/ with repo `simple-yet-efficient/syncverse-voice`, or a PR to `openupm/openupm` with the YAML in `LISTING.md`.
2. OpenUPM builds every new `v*` tag on its own. Users: `openupm add com.syncverse.voice`.

## Rebuilding the artifacts

```bash
git clone git@github.com:simple-yet-efficient/release-automation.git
mkdir -p host/Packages
git -C syncverse-voice archive HEAD | tar -x -C host/Packages --one-top-level=com.syncverse.voice
git -C syncverse-unity archive v0.3.0 | tar -x -C host/Packages --one-top-level=com.syncverse.unity
python3 release-automation/tools/make-unitypackage.py --root host --include Packages/com.syncverse.voice \
  --include Packages/com.syncverse.unity --samples --exclude '*/PUBLISHING.md' --exclude '*/LISTING.md' \
  --exclude '*/docs/MOHAMMED-CHECKLIST.md' --name SyncVerse-Voice --out dist/SyncVerse-Voice-0.2.1.unitypackage
(cd syncverse-voice && npm pack --pack-destination ../dist)
```

Verification done for 0.2.1, rebuilt 2026-12-06 from the merge commit of syncverse-voice#9 (`2c09881`, default `ApiUrl` on syncverse.online; the draft's target is that commit) with the SDK at `v0.3.0`; the compile check passed again (158 EditMode tests) (no Unity licence on our side): structure check of the package (every entry has a `.meta` with a matching GUID, no duplicate GUIDs or paths, bytes identical to git), then `Tools~/compile-check.sh` run inside `unityci/editor:ubuntu-6000.3.30f1-webgl-4` against the files unpacked from the `.unitypackage` alone (package, bundled SDK and the sample under `Assets/Samples`), which compiles every assembly for WebGL, Standalone and the editor and runs the EditMode tests. A real editor import is step 1 of Mohammed's checklist.
