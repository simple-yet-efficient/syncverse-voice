# Deploying voice next to SyncVerse

Two options, both live on the SyncVerse test host (`syncverse.aqaddoura.com`):

| | Simple | Professional |
|---|---|---|
| For | small, light games and rooms | larger rooms, better quality, recording, hostile networks |
| How | this package: Opus packets over the room connection | LiveKit (WebRTC SFU) + TURN |
| Infrastructure | none beyond SyncVerse | one systemd service + nginx `/voice` + 4 ports |

## Simple option

Nothing to deploy. Add the package, put a `SyncVerseVoice` in the scene, join a room (see the README). Voice rides the
room socket, so it counts against the project's connection and bandwidth limits.

## Professional option (LiveKit)

The files and the idempotent installer live in `syncverse-cloud`, `deploy/voice/` (private repo; copy of the steps):

1. Host serves SyncVerse behind nginx with a certbot certificate for `<domain>`.
2. As root: `DOMAIN=<domain> NGINX_SITE=/etc/nginx/sites-enabled/<domain> ./install.sh`. It installs a sha256-verified
   LiveKit release, generates API credentials into `/etc/livekit/livekit.yaml` (0640 root:livekit), adds
   `location /voice/` to the site, a certbot renewal hook for the TURN certificate, ufw rules and the service.
3. Open at the provider firewall too: 3478/udp, 5349/tcp, 7881/tcp, 7882/udp (443 is already open).
4. Verify from another machine: `ORIGIN=https://<domain> node deploy/voice/check.mjs` (signaling, tokenless join
   rejected, STUN, TURN/TLS, ICE/TCP; add `LIVEKIT_API_KEY`/`LIVEKIT_API_SECRET` to also call the server API).
5. Restart safety: `Restart=always`, unit enabled at boot; killing the process brings it back in about 3 s.

Clients connect to `wss://<domain>/voice` with a token your backend mints (LiveKit server SDK, `roomJoin` grant, room
name = SyncVerse room id). The API secret stays on your backend.

Current deployment: single node, 1 vCPU shared with the rest of the test host. Move it to its own VM before real load.
Not yet exercised: a full browser/Unity session through LiveKit; the Unity side of the professional option is not built.
