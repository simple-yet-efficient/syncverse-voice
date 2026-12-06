// SyncVerse Voice Pro: WebRTC voice for Unity WebGL through the browser's WebRTC and livekit-client.
// C# side: Runtime/Pro/WebGLProVoiceBridge.cs. Used only when SyncVerseVoice.Tier = Pro.
//
// - livekit-client is loaded on first use (not bundled), from a pinned jsdelivr URL with a Subresource Integrity hash.
//   A page that already defines window.LivekitClient (self-hosted copy) skips the download.
// - Audio only: connects with autoSubscribe off and subscribes only to remote microphone audio publications; video,
//   screen share and data are never subscribed (a client that publishes them is removed by the server anyway).
// - One microphone per participant: only the first microphone-audio publication of an identity is subscribed; extra
//   ones stay unsubscribed (and are unsubscribed if they got subscribed). When the chosen one is unpublished, the
//   participant's next microphone publication takes its place. Mirrors ProVoiceTrackGate in C#.
// - Microphone: livekit publishes it with the browser's echo cancellation, noise suppression and AGC. Muting stops the
//   capture track (stopMicTrackOnMute), so the browser releases the device and its recording indicator.
// - Playback: each remote audio track -> MediaStreamAudioSourceNode -> gain -> dry / HRTF PannerNode by spatial blend,
//   positions pushed from C#. Unity is left-handed (z forward), Web Audio right-handed: z is negated.
//   Chrome only feeds remote WebRTC audio into Web Audio while the stream is also attached to a media element, so
//   each track keeps a muted <audio> element.
// - Players: a participant is the SyncVerse player <n> only when its identity is "p:<n>" and its "sv.player" attribute
//   (set by the SyncVerse API from signed data) says the same <n>. Anyone else is unknown and stays muted, as does a
//   known player until C# configures it with SetPlayerParams (players who are not in the game room stay silent).
// - Disconnects: the LiveKit DisconnectReason name of a final disconnect is kept for C#
//   (SyncVerseVoicePro_DisconnectReason), which does not reconnect after DUPLICATE_IDENTITY, PARTICIPANT_REMOVED or
//   ROOM_DELETED.
// - Connect replaces any previous connection; an attempt that a newer Connect or a Disconnect superseded disconnects
//   itself as soon as it finishes, so two quick Connect calls never leave a second room connected.

var SyncVerseVoiceProLib = {
    $SVVP: {
        libUrl: "https://cdn.jsdelivr.net/npm/livekit-client@2.24.1/dist/livekit-client.umd.js",
        libIntegrity: "sha384-GpoGEkJlx2sLomFuCCD/fOOaQojhrcwfW03ncXAYsWGWrC3G72awbt2c21WDrOvH",
        libPromise: null,
        ctx: null,
        room: null,
        gen: 0,            // bumped by every Connect / Disconnect; a stale connect attempt sees a different value
        disconnectReason: "",
        // 0 idle, 1 loading library, 2 connecting, 3 connected, 4 failed, 5 disconnected
        state: 0,
        error: "",
        // 0 off, 1 requesting, 2 on, 3 failed
        mic: 0,
        micWanted: false,
        deafen: false,
        outs: {},          // track sid -> { playerId, identity, el, source, gain, dry, wet, panner }
        params: {},        // playerId -> { volume, muted, blend, min, max }
        positions: {},     // playerId -> [x, y, z]
        speakingIds: {},   // identity -> true
        identityToPlayer: {},
        chosen: {},        // identity -> trackSid of the one microphone publication subscribed for that participant
        extraLogged: {},   // identity -> true once an extra microphone publication was refused (warned once)

        loadLibrary: function () {
            if (window.LivekitClient) return Promise.resolve(window.LivekitClient);
            if (SVVP.libPromise) return SVVP.libPromise;
            SVVP.libPromise = new Promise(function (resolve, reject) {
                var s = document.createElement("script");
                s.src = SVVP.libUrl;
                if (SVVP.libIntegrity) s.integrity = SVVP.libIntegrity;
                s.crossOrigin = "anonymous";
                s.async = true;
                s.onload = function () { window.LivekitClient ? resolve(window.LivekitClient) : reject(new Error("livekit-client did not load")); };
                s.onerror = function () { SVVP.libPromise = null; reject(new Error("could not load " + SVVP.libUrl + " (network or integrity check)")); };
                document.head.appendChild(s);
            });
            return SVVP.libPromise;
        },

        context: function () {
            if (SVVP.ctx) return SVVP.ctx;
            var AC = window.AudioContext || window.webkitAudioContext;
            if (!AC) return null;
            SVVP.ctx = new AC({ latencyHint: "interactive" });
            var resume = function () {
                if (SVVP.ctx && SVVP.ctx.state !== "running") SVVP.ctx.resume();
                if (SVVP.room && SVVP.room.startAudio) SVVP.room.startAudio().catch(function () {});
            };
            ["pointerdown", "keydown", "touchend", "mousedown"].forEach(function (ev) { document.addEventListener(ev, resume, true); });
            return SVVP.ctx;
        },

        // SyncVerse player id of a participant, or 0 for an unknown one (see the header). Mirrors
        // ProVoiceRules.TryParsePlayer in C#.
        playerOf: function (participant) {
            if (!participant) return 0;
            var m = /^p:([1-9][0-9]{0,4})$/.exec(participant.identity || "");
            if (!m) return 0;
            var n = parseInt(m[1], 10);
            var a = participant.attributes ? participant.attributes["sv.player"] : null;
            if (n < 1 || n > 65535 || typeof a !== "string" || a !== m[1]) return 0;
            return n;
        },

        // Not configured by C# (or unknown, id 0): muted.
        param: function (playerId) {
            return (playerId && SVVP.params[playerId]) || { volume: 0, muted: true, blend: 1, min: 1, max: 30 };
        },

        reasonName: function (LK, reason) {
            if (reason === undefined || reason === null) return "";
            if (typeof reason === "string") return reason;
            var e = LK && LK.DisconnectReason;
            if (e && typeof e[reason] === "string") return e[reason];
            var names = ["UNKNOWN_REASON", "CLIENT_INITIATED", "DUPLICATE_IDENTITY", "SERVER_SHUTDOWN", "PARTICIPANT_REMOVED",
                "ROOM_DELETED", "STATE_MISMATCH", "JOIN_FAILURE", "MIGRATION", "SIGNAL_CLOSE", "ROOM_CLOSED", "USER_UNAVAILABLE"];
            return names[reason] || ("REASON_" + reason);
        },

        isMicAudio: function (LK, pub) {
            if (!pub) return false;
            var T = LK && LK.Track;
            var audio = (T && T.Kind && T.Kind.Audio) || "audio";
            var mic = (T && T.Source && T.Source.Microphone) || "microphone";
            return pub.kind === audio && pub.source === mic;
        },

        // At most one microphone track per participant: true when pub is (or now becomes) the participant's chosen one.
        offer: function (participant, pub) {
            if (!participant || !pub || !pub.trackSid) return false;
            var id = participant.identity;
            if (Object.prototype.hasOwnProperty.call(SVVP.chosen, id)) return SVVP.chosen[id] === pub.trackSid;
            SVVP.chosen[id] = pub.trackSid;
            return true;
        },

        isChosen: function (participant, pub) {
            return !!participant && !!pub && !!pub.trackSid && Object.prototype.hasOwnProperty.call(SVVP.chosen, participant.identity)
                && SVVP.chosen[participant.identity] === pub.trackSid;
        },

        // autoSubscribe is off: subscribe to the participant's one remote microphone audio track, never to anything else.
        subscribe: function (LK, pub, participant) {
            if (!pub || typeof pub.setSubscribed !== "function") return;
            if (SVVP.isMicAudio(LK, pub) && SVVP.offer(participant, pub)) { if (!pub.isSubscribed) pub.setSubscribed(true); return; }
            if (SVVP.isMicAudio(LK, pub) && participant && !SVVP.extraLogged[participant.identity]) {
                SVVP.extraLogged[participant.identity] = true;
                console.warn("[SyncVerse Voice] " + participant.identity + " published more than one microphone track; only the first is played.");
            }
            if (pub.isSubscribed) pub.setSubscribed(false);
        },

        // The chosen microphone of a participant was unpublished: free the slot, let the next microphone take it.
        unpublished: function (LK, pub, participant) {
            if (!SVVP.isChosen(participant, pub)) return;
            delete SVVP.chosen[participant.identity];
            if (pub.track) SVVP.removeTrack(pub.track.sid || participant.identity);
            var pubs = participant.trackPublications || participant.audioTrackPublications;
            if (!pubs) return;
            var next = null;
            pubs.forEach(function (other) { if (!next && other !== pub && other.trackSid !== pub.trackSid && SVVP.isMicAudio(LK, other)) next = other; });
            if (!next) return;
            SVVP.subscribe(LK, next, participant);
            if (next.track && SVVP.isChosen(participant, next)) SVVP.addTrack(next.track, participant);
        },

        apply: function (o) {
            var p = SVVP.param(o.playerId);
            var b = Math.max(0, Math.min(1, p.blend));
            o.gain.gain.value = SVVP.deafen || p.muted || !o.playerId ? 0 : Math.max(0, p.volume);
            o.dry.gain.value = 1 - b;
            o.wet.gain.value = b;
            o.panner.refDistance = Math.max(0.01, p.min);
            o.panner.maxDistance = Math.max(o.panner.refDistance + 0.01, p.max);
            var pos = SVVP.positions[o.playerId];
            if (pos) {
                var pn = o.panner;
                if (pn.positionX) { pn.positionX.value = pos[0]; pn.positionY.value = pos[1]; pn.positionZ.value = -pos[2]; }
                else pn.setPosition(pos[0], pos[1], -pos[2]);
            }
        },

        addTrack: function (track, participant) {
            var ctx = SVVP.context();
            if (!ctx || !track || track.kind !== "audio" || !track.mediaStreamTrack) return;
            var sid = track.sid || participant.identity;
            SVVP.removeTrack(sid);
            var stream = new MediaStream([track.mediaStreamTrack]);
            var el = new Audio();
            el.muted = true;
            el.srcObject = stream;
            el.play().catch(function () {});
            var o = {
                playerId: SVVP.playerOf(participant),
                identity: participant.identity,
                el: el,
                source: ctx.createMediaStreamSource(stream),
                gain: ctx.createGain(),
                dry: ctx.createGain(),
                wet: ctx.createGain(),
                panner: ctx.createPanner(),
            };
            o.panner.panningModel = "HRTF";
            o.panner.distanceModel = "inverse";
            o.panner.rolloffFactor = 1;
            o.source.connect(o.gain);
            o.gain.connect(o.dry); o.dry.connect(ctx.destination);
            o.gain.connect(o.wet); o.wet.connect(o.panner); o.panner.connect(ctx.destination);
            SVVP.identityToPlayer[participant.identity] = o.playerId;
            SVVP.outs[sid] = o;
            SVVP.apply(o);
        },

        removeTrack: function (sid) {
            var o = SVVP.outs[sid];
            if (!o) return;
            delete SVVP.outs[sid];
            [o.source, o.gain, o.dry, o.wet, o.panner].forEach(function (n) { try { n.disconnect(); } catch (e) {} });
            try { o.el.srcObject = null; } catch (e) {}
        },

        clear: function () {
            Object.keys(SVVP.outs).forEach(SVVP.removeTrack);
            SVVP.speakingIds = {};
            SVVP.identityToPlayer = {};
            SVVP.chosen = {};
            SVVP.extraLogged = {};
            SVVP.mic = 0;
        },

        applyMic: function () {
            var room = SVVP.room;
            if (!room || SVVP.state !== 3) return;
            var want = SVVP.micWanted;
            SVVP.mic = want ? 1 : 0;
            room.localParticipant
                .setMicrophoneEnabled(want, { echoCancellation: true, noiseSuppression: true, autoGainControl: true })
                .then(function () { if (SVVP.micWanted === want) SVVP.mic = want ? 2 : 0; })
                .catch(function (e) { SVVP.mic = 3; SVVP.error = "microphone: " + (e && e.message ? e.message : e); });
        },

        str: function (s) {
            var len = lengthBytesUTF8(s) + 1;
            var ptr = _malloc(len);
            stringToUTF8(s, ptr, len);
            return ptr;
        },
    },

    SyncVerseVoicePro_SetLibrary: function (urlPtr, integrityPtr) {
        SVVP.libUrl = UTF8ToString(urlPtr);
        SVVP.libIntegrity = UTF8ToString(integrityPtr);
        SVVP.libPromise = null;
    },

    SyncVerseVoicePro_Connect: function (urlPtr, tokenPtr, relayOnly) {
        var url = UTF8ToString(urlPtr), token = UTF8ToString(tokenPtr);
        var gen = ++SVVP.gen;
        if (SVVP.room) { try { SVVP.room.disconnect(); } catch (e) {} SVVP.room = null; }
        SVVP.clear();
        SVVP.state = 1;
        SVVP.error = "";
        SVVP.disconnectReason = "";
        SVVP.context();
        SVVP.loadLibrary().then(function (LK) {
            if (gen !== SVVP.gen) return; // a newer Connect or a Disconnect came first
            SVVP.state = 2;
            var room = new LK.Room({
                adaptiveStream: false,
                dynacast: false,
                audioCaptureDefaults: { echoCancellation: true, noiseSuppression: true, autoGainControl: true },
                publishDefaults: { stopMicTrackOnMute: true },
            });
            SVVP.room = room;
            var E = LK.RoomEvent;
            if (E.TrackPublished) room.on(E.TrackPublished, function (pub, participant) { if (SVVP.room === room) SVVP.subscribe(LK, pub, participant); });
            if (E.TrackUnpublished) room.on(E.TrackUnpublished, function (pub, participant) { if (SVVP.room === room) SVVP.unpublished(LK, pub, participant); });
            room.on(E.TrackSubscribed, function (track, pub, participant) {
                if (SVVP.room !== room) return;
                if (!pub || !SVVP.isMicAudio(LK, pub) || !SVVP.isChosen(participant, pub)) {
                    if (pub && typeof pub.setSubscribed === "function") pub.setSubscribed(false);
                    return;
                }
                SVVP.addTrack(track, participant);
            });
            room.on(E.TrackUnsubscribed, function (track, pub, participant) { SVVP.removeTrack(track.sid || participant.identity); });
            room.on(E.ParticipantDisconnected, function (participant) {
                delete SVVP.chosen[participant.identity];
                delete SVVP.extraLogged[participant.identity];
                Object.keys(SVVP.outs).forEach(function (sid) { if (SVVP.outs[sid].identity === participant.identity) SVVP.removeTrack(sid); });
                delete SVVP.speakingIds[participant.identity];
            });
            if (E.ParticipantAttributesChanged) {
                room.on(E.ParticipantAttributesChanged, function (changed, participant) {
                    var id = SVVP.playerOf(participant);
                    SVVP.identityToPlayer[participant.identity] = id;
                    Object.keys(SVVP.outs).forEach(function (sid) {
                        var o = SVVP.outs[sid];
                        if (o.identity === participant.identity) { o.playerId = id; SVVP.apply(o); }
                    });
                });
            }
            room.on(E.ActiveSpeakersChanged, function (speakers) {
                var next = {};
                (speakers || []).forEach(function (p) { if (p && p.identity && p !== room.localParticipant) next[p.identity] = true; });
                SVVP.speakingIds = next;
            });
            room.on(E.Disconnected, function (reason) {
                if (SVVP.room !== room) return;
                SVVP.disconnectReason = SVVP.reasonName(LK, reason);
                SVVP.state = 5;
                SVVP.clear();
            });
            var opts = { autoSubscribe: false };
            if (relayOnly) opts.rtcConfig = { iceTransportPolicy: "relay" };
            return room.connect(url, token, opts).then(function () {
                if (SVVP.room !== room || gen !== SVVP.gen) {
                    // Superseded while connecting: never leave a second room connected.
                    try { room.disconnect(); } catch (e) {}
                    return;
                }
                SVVP.state = 3;
                room.remoteParticipants.forEach(function (p) {
                    SVVP.identityToPlayer[p.identity] = SVVP.playerOf(p);
                    var pubs = p.trackPublications || p.audioTrackPublications;
                    if (!pubs) return;
                    pubs.forEach(function (pub) {
                        SVVP.subscribe(LK, pub, p);
                        if (pub.track && SVVP.isMicAudio(LK, pub) && SVVP.isChosen(p, pub)) SVVP.addTrack(pub.track, p);
                    });
                });
                SVVP.applyMic();
            }, function (e) {
                if (SVVP.room === room) SVVP.room = null;
                try { room.disconnect(); } catch (x) {}
                throw e;
            });
        }).catch(function (e) {
            if (gen !== SVVP.gen) return; // superseded: the newer attempt owns the state
            SVVP.state = 4;
            SVVP.error = e && e.message ? e.message : String(e);
        });
        return 1;
    },

    SyncVerseVoicePro_Disconnect: function () {
        var room = SVVP.room;
        SVVP.gen++;
        SVVP.room = null;
        SVVP.state = 0;
        SVVP.micWanted = false;
        SVVP.clear();
        if (room) { try { room.disconnect(); } catch (e) {} }
    },

    SyncVerseVoicePro_State: function () { return SVVP.state; },

    SyncVerseVoicePro_Error: function () { return SVVP.str(SVVP.error || ""); },

    // LiveKit DisconnectReason name of the last final disconnect ("" if none or not disconnected yet).
    SyncVerseVoicePro_DisconnectReason: function () { return SVVP.str(SVVP.disconnectReason || ""); },

    SyncVerseVoicePro_SetMicEnabled: function (on) {
        SVVP.micWanted = !!on;
        SVVP.applyMic();
    },

    SyncVerseVoicePro_MicState: function () { return SVVP.mic; },

    SyncVerseVoicePro_SetDeafen: function (on) {
        SVVP.deafen = !!on;
        Object.keys(SVVP.outs).forEach(function (sid) { SVVP.apply(SVVP.outs[sid]); });
    },

    SyncVerseVoicePro_SetPlayerParams: function (playerId, volume, muted, spatialBlend, minDistance, maxDistance) {
        SVVP.params[playerId] = { volume: volume, muted: !!muted, blend: spatialBlend, min: minDistance, max: maxDistance };
        Object.keys(SVVP.outs).forEach(function (sid) { if (SVVP.outs[sid].playerId === playerId) SVVP.apply(SVVP.outs[sid]); });
    },

    SyncVerseVoicePro_SetPlayerPosition: function (playerId, x, y, z) {
        SVVP.positions[playerId] = [x, y, z];
        Object.keys(SVVP.outs).forEach(function (sid) {
            var o = SVVP.outs[sid];
            if (o.playerId !== playerId) return;
            var pn = o.panner;
            if (pn.positionX) { pn.positionX.value = x; pn.positionY.value = y; pn.positionZ.value = -z; }
            else pn.setPosition(x, y, -z);
        });
    },

    SyncVerseVoicePro_SetListener: function (px, py, pz, fx, fy, fz, ux, uy, uz) {
        if (!SVVP.ctx) return;
        var l = SVVP.ctx.listener;
        if (l.positionX) {
            l.positionX.value = px; l.positionY.value = py; l.positionZ.value = -pz;
            l.forwardX.value = fx; l.forwardY.value = fy; l.forwardZ.value = -fz;
            l.upX.value = ux; l.upY.value = uy; l.upZ.value = -uz;
        } else {
            l.setPosition(px, py, -pz);
            l.setOrientation(fx, fy, -fz, ux, uy, -uz);
        }
    },

    // Writes the SyncVerse player ids of remote participants speaking now (LiveKit active speakers) into an int[]
    // buffer. Returns how many it wrote. Unknown participants are skipped.
    SyncVerseVoicePro_Speaking: function (ptr, max) {
        var n = 0, base = ptr >> 2;
        Object.keys(SVVP.speakingIds).forEach(function (identity) {
            var id = SVVP.identityToPlayer[identity];
            if (id && n < max) HEAP32[base + n++] = id;
        });
        return n;
    },

    // Remote participants with an audio track (for stats overlays).
    SyncVerseVoicePro_RemoteCount: function () { return Object.keys(SVVP.outs).length; },
};

autoAddDeps(SyncVerseVoiceProLib, "$SVVP");
mergeInto(LibraryManager.library, SyncVerseVoiceProLib);
