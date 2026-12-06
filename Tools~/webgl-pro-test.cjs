// Runs Runtime/Plugins/WebGL/SyncVerseVoicePro.jslib in headless Chromium, outside Unity. It shims the Emscripten
// pieces the jslib uses (mergeInto, autoAddDeps, HEAP32, _malloc, UTF8ToString, stringToUTF8, lengthBytesUTF8) and
// checks three things:
//   1. the pinned livekit-client loads from jsdelivr with its SRI hash, and a connect to a dead URL ends in Failed;
//   2. a wrong SRI hash is refused (Failed, error names the integrity check);
//   3. with a stub LivekitClient (no network): connect with autoSubscribe off, subscriptions to microphone audio only,
//      at most one microphone track per participant (first wins, extras refused, the next takes over on unpublish),
//      mic publish options and stopMicTrackOnMute, a remote track routed through a panner with Unity -> Web Audio z
//      flip, player mapping by identity "p:<n>" + "sv.player", unknown and unconfigured participants muted, speaking
//      ids, deafen, the disconnect reason, two quick Connect calls leaving one room, disconnect.
//
//   PLAYWRIGHT=/path/to/node_modules/playwright CHROME=/path/to/chrome node "Tools~/webgl-pro-test.cjs"
//   OFFLINE=1 skips 1 and 2 (they need jsdelivr).
//
// It cannot check what Unity's Emscripten build does to the file (that needs a WebGL build), nor a real LiveKit room.
const fs = require("fs");
const path = require("path");
const { chromium } = require(process.env.PLAYWRIGHT || "playwright");

const lib = fs.readFileSync(path.join(__dirname, "..", "Runtime", "Plugins", "WebGL", "SyncVerseVoicePro.jslib"), "utf8");

const shim = `
var LibraryManager = { library: {} };
function mergeInto(target, obj) { Object.assign(target, obj); }
function autoAddDeps() {}
var HEAPU8 = new Uint8Array(1 << 20), HEAP32 = new Int32Array(HEAPU8.buffer);
var heapTop = 1024;
function _malloc(n) { var p = heapTop; heapTop += (n + 7) & ~7; return p; }
function lengthBytesUTF8(s) { return new TextEncoder().encode(s).length; }
function stringToUTF8(s, ptr, max) { var b = new TextEncoder().encode(s).subarray(0, max - 1); HEAPU8.set(b, ptr); HEAPU8[ptr + b.length] = 0; }
function UTF8ToString(ptr) { var e = ptr; while (HEAPU8[e]) e++; return new TextDecoder().decode(HEAPU8.subarray(ptr, e)); }
function cstr(s) { var n = lengthBytesUTF8(s) + 1, p = _malloc(n); stringToUTF8(s, p, n); return p; }
var sleep = function (ms) { return new Promise(function (r) { setTimeout(r, ms); }); };
`;

// Minimal stand-in for the parts of livekit-client the jslib touches.
const stub = `
window.stubLog = { micCalls: [], connect: null, rooms: [], connectDelay: 0 };
(function () {
    var E = { TrackPublished: "tp", TrackUnpublished: "tup", TrackSubscribed: "ts", TrackUnsubscribed: "tu", ParticipantDisconnected: "pd", ParticipantAttributesChanged: "pa",
              ActiveSpeakersChanged: "as", Disconnected: "d" };
    function Room(opts) { this.opts = opts; this.handlers = {}; this.remoteParticipants = new Map();
        this.localParticipant = { identity: "me", setMicrophoneEnabled: function (on, o) { stubLog.micCalls.push([on, o]); return Promise.resolve(); } };
        stubLog.rooms.push(this);
        window.stubRoom = this; }
    Room.prototype.on = function (ev, fn) { (this.handlers[ev] = this.handlers[ev] || []).push(fn); return this; };
    Room.prototype.emit = function (ev) { var a = [].slice.call(arguments, 1); (this.handlers[ev] || []).forEach(function (f) { f.apply(null, a); }); };
    Room.prototype.connect = function (url, token, opts) {
        stubLog.connect = { url: url, token: token, opts: opts };
        var self = this;
        (stubLog.pre || []).forEach(function (p) { self.remoteParticipants.set(p.identity, p); });
        var d = stubLog.connectDelay;
        return d ? new Promise(function (r) { setTimeout(r, d); }) : Promise.resolve();
    };
    Room.prototype.disconnect = function () { this.disconnected = true; };
    var nextSid = 1;
    window.stubPub = function (kind, source) {
        return { kind: kind, source: source, trackSid: "PUB_" + (nextSid++), isSubscribed: false, setSubscribed: function (on) { this.isSubscribed = on; } };
    };
    window.LivekitClient = { Room: Room, RoomEvent: E, Track: { Kind: { Audio: "audio", Video: "video" }, Source: { Microphone: "microphone", Camera: "camera" } },
                             DisconnectReason: { 0: "UNKNOWN_REASON", 2: "DUPLICATE_IDENTITY", 9: "SIGNAL_CLOSE", DUPLICATE_IDENTITY: 2, SIGNAL_CLOSE: 9 } };
})();
`;

function page(withStub) {
    return `<!doctype html><meta charset="utf-8"><script>${shim}${withStub ? stub : ""}</script><script>${lib}</script><script>
var L = LibraryManager.library;
var SVVP = L.$SVVP;
window.exportsOk = ["SetLibrary", "Connect", "Disconnect", "State", "Error", "DisconnectReason", "SetMicEnabled", "MicState", "SetDeafen",
    "SetPlayerParams", "SetPlayerPosition", "SetListener", "Speaking", "RemoteCount"].every(function (n) { return typeof L["SyncVerseVoicePro_" + n] === "function"; });
async function waitState(not, ms) { for (var i = 0; i < ms / 50 && not.indexOf(L.SyncVerseVoicePro_State()) >= 0; i++) await sleep(50); return L.SyncVerseVoicePro_State(); }

window.realLibrary = async function () {
    var out = { url: SVVP.libUrl, integrity: SVVP.libIntegrity };
    L.SyncVerseVoicePro_Connect(cstr("ws://127.0.0.1:9"), cstr("not-a-token"), 0);
    out.stateLoading = L.SyncVerseVoicePro_State();
    var s = document.querySelector("script[src*='livekit-client']");
    out.scriptIntegrity = s && s.integrity; out.scriptCors = s && s.crossOrigin;
    out.final = await waitState([1, 2], 20000);
    out.loaded = !!window.LivekitClient && typeof window.LivekitClient.Room === "function";
    out.version = window.LivekitClient && window.LivekitClient.version;
    var LK = window.LivekitClient || {};
    out.reasonNames = !!LK.DisconnectReason && LK.DisconnectReason[2] === "DUPLICATE_IDENTITY" && LK.DisconnectReason[4] === "PARTICIPANT_REMOVED" && LK.DisconnectReason[5] === "ROOM_DELETED";
    out.trackEnums = !!LK.Track && LK.Track.Kind.Audio === "audio" && LK.Track.Source.Microphone === "microphone";
    out.trackPublishedEvent = !!LK.RoomEvent && LK.RoomEvent.TrackPublished === "trackPublished" && LK.RoomEvent.TrackUnpublished === "trackUnpublished";
    out.error = UTF8ToString(L.SyncVerseVoicePro_Error());
    L.SyncVerseVoicePro_Disconnect();
    return out;
};

window.badIntegrity = async function () {
    L.SyncVerseVoicePro_SetLibrary(cstr(SVVP.libUrl), cstr("sha384-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
    L.SyncVerseVoicePro_Connect(cstr("ws://127.0.0.1:9"), cstr("x"), 0);
    var final = await waitState([1, 2], 20000);
    return { final: final, loaded: !!window.LivekitClient, error: UTF8ToString(L.SyncVerseVoicePro_Error()) };
};

window.stubFlow = async function () {
    var out = {};
    L.SyncVerseVoicePro_Connect(cstr("wss://voice.example"), cstr("tok"), 1);
    out.connected = await waitState([1, 2], 2000);
    out.relay = stubLog.connect && stubLog.connect.opts.rtcConfig && stubLog.connect.opts.rtcConfig.iceTransportPolicy;
    out.token = stubLog.connect && stubLog.connect.token;
    out.autoSubscribe = stubLog.connect && stubLog.connect.opts.autoSubscribe;
    out.stopMicOnMute = !!(stubRoom.opts.publishDefaults && stubRoom.opts.publishDefaults.stopMicTrackOnMute);
    L.SyncVerseVoicePro_SetMicEnabled(1);
    await sleep(50);
    var mc = stubLog.micCalls[stubLog.micCalls.length - 1];
    out.micPublished = !!mc && mc[0] === true && mc[1].echoCancellation && mc[1].noiseSuppression && mc[1].autoGainControl;
    out.micState = L.SyncVerseVoicePro_MicState();

    // A remote participant with an oscillator as its audio track.
    var ctx = SVVP.ctx, osc = ctx.createOscillator(), dest = ctx.createMediaStreamDestination();
    osc.connect(dest); osc.start();
    var bob = { identity: "p:7", attributes: { "sv.player": "7" } };
    var track = { kind: "audio", sid: "TR_1", mediaStreamTrack: dest.stream.getAudioTracks()[0] };

    // Subscriptions: microphone audio yes, a camera (even one labelled as audio kind elsewhere) no.
    var micPub = stubPub("audio", "microphone"), camPub = stubPub("video", "camera"), fakeMic = stubPub("video", "microphone");
    stubRoom.emit("tp", micPub, bob);
    stubRoom.emit("tp", camPub, bob);
    stubRoom.emit("tp", fakeMic, bob);
    out.subscribedMic = micPub.isSubscribed;
    out.subscribedCamera = camPub.isSubscribed || fakeMic.isSubscribed;
    var sneaky = stubPub("video", "camera"); sneaky.isSubscribed = true;
    stubRoom.emit("ts", { kind: "video", sid: "TR_V" }, sneaky, bob);
    out.videoDropped = !sneaky.isSubscribed && !SVVP.outs["TR_V"];

    // Known but not configured by C# yet: muted.
    stubRoom.emit("ts", track, micPub, bob);
    out.unconfiguredGain = SVVP.outs["TR_1"] && SVVP.outs["TR_1"].gain.gain.value;
    L.SyncVerseVoicePro_SetPlayerParams(7, 0.5, 0, 1, 2, 40);
    L.SyncVerseVoicePro_SetPlayerPosition(7, 1, 2, 3);
    var o = SVVP.outs["TR_1"];

    // Unknown participants: legacy identity, missing or mismatched sv.player. All muted even with params for "their" id.
    var osc2 = ctx.createOscillator(), dest2 = ctx.createMediaStreamDestination(); osc2.connect(dest2); osc2.start();
    var unknowns = [{ identity: "g:abc", attributes: { "sv.player": "8" } }, { identity: "p:8", attributes: {} }, { identity: "p:8", attributes: { "sv.player": "9" } }];
    L.SyncVerseVoicePro_SetPlayerParams(8, 1, 0, 1, 2, 40);
    L.SyncVerseVoicePro_SetPlayerParams(9, 1, 0, 1, 2, 40);
    out.unknownGains = unknowns.map(function (u, i) {
        var up = stubPub("audio", "microphone");
        stubRoom.emit("tp", up, u);
        stubRoom.emit("ts", { kind: "audio", sid: "TR_U" + i, mediaStreamTrack: dest2.stream.getAudioTracks()[0] }, up, u);
        var x = SVVP.outs["TR_U" + i];
        var r = x ? x.gain.gain.value + "/" + x.playerId : "none";
        SVVP.removeTrack("TR_U" + i);
        delete SVVP.chosen[u.identity]; // two of them share the identity "p:8"
        return r;
    });
    stubRoom.emit("as", unknowns);
    var p0 = _malloc(64 * 4);
    out.unknownSpeaking = L.SyncVerseVoicePro_Speaking(p0, 64);
    unknowns.forEach(function (u, i) { SVVP.removeTrack("TR_U" + i); });
    out.remoteCount = L.SyncVerseVoicePro_RemoteCount();
    out.routed = !!o && o.playerId === 7;
    out.pannerPos = o && [o.panner.positionX.value, o.panner.positionY.value, o.panner.positionZ.value];
    out.gain = o && o.gain.gain.value;
    out.wet = o && o.wet.gain.value;
    out.ref = o && o.panner.refDistance;
    L.SyncVerseVoicePro_SetListener(0, 0, 0, 0, 0, 1, 0, 1, 0);
    out.listenerFwdZ = ctx.listener.forwardZ ? ctx.listener.forwardZ.value : null;

    stubRoom.emit("as", [bob, stubRoom.localParticipant]);
    var ptr = _malloc(64 * 4);
    var n = L.SyncVerseVoicePro_Speaking(ptr, 64);
    out.speaking = Array.from(HEAP32.subarray(ptr >> 2, (ptr >> 2) + n));

    L.SyncVerseVoicePro_SetDeafen(1);
    out.deafGain = o.gain.gain.value;
    L.SyncVerseVoicePro_SetDeafen(0);

    // An attribute that no longer matches the identity makes the participant unknown: muted.
    bob.attributes["sv.player"] = "9";
    stubRoom.emit("pa", { "sv.player": "9" }, bob);
    out.mismatchMuted = SVVP.outs["TR_1"].playerId === 0 && SVVP.outs["TR_1"].gain.gain.value === 0;
    bob.attributes["sv.player"] = "7";
    stubRoom.emit("pa", { "sv.player": "7" }, bob);
    out.restored = SVVP.outs["TR_1"].playerId === 7 && Math.abs(SVVP.outs["TR_1"].gain.gain.value - 0.5) < 1e-6;

    // One microphone per participant (review N1): carol publishes three microphone tracks.
    var carol = { identity: "p:5", attributes: { "sv.player": "5" }, trackPublications: new Map() };
    var cm = [stubPub("audio", "microphone"), stubPub("audio", "microphone"), stubPub("audio", "microphone")];
    cm[2].isSubscribed = true; // e.g. subscribed by an older client before the rule
    var ctr = cm.map(function (p, i) { var o3 = ctx.createOscillator(), d3 = ctx.createMediaStreamDestination(); o3.connect(d3); o3.start();
        return { kind: "audio", sid: "TR_C" + i, mediaStreamTrack: d3.stream.getAudioTracks()[0] }; });
    cm.forEach(function (p) { carol.trackPublications.set(p.trackSid, p); stubRoom.emit("tp", p, carol); });
    out.oneMicSubscribed = [cm[0].isSubscribed, cm[1].isSubscribed, cm[2].isSubscribed];
    cm.forEach(function (p, i) { stubRoom.emit("ts", ctr[i], p, carol); });
    out.oneMicRouted = [!!SVVP.outs["TR_C0"], !!SVVP.outs["TR_C1"], !!SVVP.outs["TR_C2"]];
    out.oneMicExtrasDropped = !cm[1].isSubscribed && !cm[2].isSubscribed;
    out.oneMicCount = L.SyncVerseVoicePro_RemoteCount(); // bob + carol
    // The chosen one is unpublished: the next microphone takes its place, the third stays off.
    carol.trackPublications.delete(cm[0].trackSid);
    cm[0].track = ctr[0];
    stubRoom.emit("tu", ctr[0], cm[0], carol);
    stubRoom.emit("tup", cm[0], carol);
    out.takeover = [cm[1].isSubscribed, cm[2].isSubscribed, SVVP.chosen["p:5"] === cm[1].trackSid, !SVVP.outs["TR_C0"]];
    stubRoom.emit("ts", ctr[1], cm[1], carol);
    out.takeoverRouted = !!SVVP.outs["TR_C1"] && !SVVP.outs["TR_C2"] && L.SyncVerseVoicePro_RemoteCount() === 2;
    // Unpublishing an extra (not chosen) changes nothing.
    carol.trackPublications.delete(cm[2].trackSid);
    stubRoom.emit("tup", cm[2], carol);
    out.extraUnpublishNoop = SVVP.chosen["p:5"] === cm[1].trackSid && !!SVVP.outs["TR_C1"];
    stubRoom.emit("pd", carol);
    out.carolForgotten = !Object.prototype.hasOwnProperty.call(SVVP.chosen, "p:5") && !SVVP.outs["TR_C1"];

    stubRoom.emit("pd", bob);
    out.afterLeave = L.SyncVerseVoicePro_RemoteCount();

    stubRoom.emit("d", 2);
    out.disconnectedState = L.SyncVerseVoicePro_State();
    out.reason = UTF8ToString(L.SyncVerseVoicePro_DisconnectReason());
    L.SyncVerseVoicePro_Disconnect();
    out.idle = L.SyncVerseVoicePro_State();

    // Participants already in the room at connect: only the first microphone of each is subscribed.
    var dave = { identity: "p:6", attributes: { "sv.player": "6" }, trackPublications: new Map() };
    var dm = [stubPub("audio", "microphone"), stubPub("audio", "microphone")];
    dm.forEach(function (p) { dave.trackPublications.set(p.trackSid, p); });
    stubLog.pre = [dave];
    L.SyncVerseVoicePro_Connect(cstr("wss://voice.example"), cstr("tok2"), 0);
    await waitState([1, 2], 2000);
    stubLog.pre = null;
    out.snapshotOneMic = dm[0].isSubscribed && !dm[1].isSubscribed;
    L.SyncVerseVoicePro_Disconnect();
    out.chosenClearedOnDisconnect = Object.keys(SVVP.chosen).length === 0;

    // Reason by number without the library's enum (fallback table).
    L.SyncVerseVoicePro_Connect(cstr("wss://voice.example"), cstr("tok3"), 0);
    await waitState([1, 2], 2000);
    stubRoom.emit("d", 5);
    out.reasonFallback = UTF8ToString(L.SyncVerseVoicePro_DisconnectReason());
    L.SyncVerseVoicePro_Disconnect();

    // Two quick Connect calls while the first is still connecting: exactly one room stays connected.
    stubLog.rooms = [];
    stubLog.connectDelay = 200;
    L.SyncVerseVoicePro_Connect(cstr("wss://voice.example"), cstr("first"), 0);
    await sleep(20);
    L.SyncVerseVoicePro_Connect(cstr("wss://voice.example"), cstr("second"), 0);
    out.raceState = await waitState([1, 2], 3000);
    await sleep(300);
    out.raceRooms = stubLog.rooms.length;
    out.raceLive = stubLog.rooms.filter(function (r) { return !r.disconnected; }).length;
    out.raceCurrentIsLast = SVVP.room === stubLog.rooms[stubLog.rooms.length - 1];
    // Connect then Disconnect before it completes: nothing stays connected.
    L.SyncVerseVoicePro_Connect(cstr("wss://voice.example"), cstr("third"), 0);
    await sleep(20);
    L.SyncVerseVoicePro_Disconnect();
    await sleep(300);
    out.afterCancelLive = stubLog.rooms.filter(function (r) { return !r.disconnected; }).length;
    out.afterCancelState = L.SyncVerseVoicePro_State();
    stubLog.connectDelay = 0;
    return out;
};
</script>`;
}

(async () => {
    const browser = await chromium.launch({
        executablePath: process.env.CHROME || undefined,
        args: ["--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream", "--autoplay-policy=no-user-gesture-required"],
    });
    let failed = 0;
    const report = (label, checks, extra) => {
        console.log(`== ${label}${extra ? ": " + extra : ""}`);
        for (const [name, ok] of checks) {
            console.log(`  ${ok ? "pass" : "FAIL"}  ${name}`);
            if (!ok) failed++;
        }
    };
    const open = async (withStub) => {
        const ctx = await browser.newContext({ permissions: ["microphone"] });
        const p = await ctx.newPage();
        const errors = [];
        p.on("pageerror", (e) => errors.push(String(e)));
        await p.route("http://localhost/pro", (r) => r.fulfill({ contentType: "text/html", body: page(withStub) }));
        await p.goto("http://localhost/pro");
        return { ctx, p, errors };
    };

    if (!process.env.OFFLINE) {
        let { ctx, p, errors } = await open(false);
        const r = await p.evaluate(() => window.realLibrary());
        report("livekit-client from jsdelivr", [
            ["exports present", await p.evaluate(() => window.exportsOk)],
            ["pinned 2.24.1 URL", r.url.includes("livekit-client@2.24.1")],
            ["script tag carries the SRI hash", r.scriptIntegrity === r.integrity && /^sha384-/.test(r.integrity)],
            ["script tag is CORS (needed for SRI)", r.scriptCors === "anonymous"],
            ["state went to loading", r.stateLoading === 1],
            ["library loaded and defines Room", r.loaded],
            ["DisconnectReason names as the jslib expects", r.reasonNames],
            ["Track.Kind / Track.Source / TrackPublished as the jslib expects", r.trackEnums && r.trackPublishedEvent],
            ["dead URL ends in Failed", r.final === 4 && r.error.length > 0],
            ["no page errors", errors.length === 0],
        ], `version ${r.version}, error "${r.error}"`);
        await ctx.close();

        ({ ctx, p, errors } = await open(false));
        const b = await p.evaluate(() => window.badIntegrity());
        report("wrong SRI hash", [
            ["refused", b.final === 4 && !b.loaded],
            ["error names the integrity check", /integrity/.test(b.error)],
        ], `error "${b.error}"`);
        await ctx.close();
    }

    const { ctx, p, errors } = await open(true);
    const s = await p.evaluate(() => window.stubFlow());
    report("stub livekit-client", [
        ["exports present", await p.evaluate(() => window.exportsOk)],
        ["connects", s.connected === 3],
        ["passes the token", s.token === "tok"],
        ["relay-only sets iceTransportPolicy", s.relay === "relay"],
        ["autoSubscribe off", s.autoSubscribe === false],
        ["mic released on mute (stopMicTrackOnMute)", s.stopMicOnMute],
        ["subscribes to microphone audio", s.subscribedMic],
        ["never subscribes to video, even labelled microphone", !s.subscribedCamera],
        ["a video track that got subscribed is dropped", s.videoDropped],
        ["known player muted until configured", s.unconfiguredGain === 0],
        ["unknown participants muted", JSON.stringify(s.unknownGains) === JSON.stringify(["0/0", "0/0", "0/0"])],
        ["unknown participants never speaking", s.unknownSpeaking === 0],
        ["mic published with AEC/NS/AGC", s.micPublished],
        ["mic state on", s.micState === 2],
        ["remote track routed to player 7", s.routed && s.remoteCount === 1],
        ["panner at (1, 2, -3) (z flipped)", JSON.stringify(s.pannerPos) === "[1,2,-3]"],
        ["volume and blend applied", Math.abs(s.gain - 0.5) < 1e-6 && s.wet === 1 && s.ref === 2],
        ["listener forward z flipped", s.listenerFwdZ === -1],
        ["speaking lists player 7 only", JSON.stringify(s.speaking) === "[7]"],
        ["deafen silences", s.deafGain === 0],
        ["sv.player not matching the identity mutes", s.mismatchMuted],
        ["matching again restores", s.restored],
        ["one mic per participant: only the first of three subscribed", JSON.stringify(s.oneMicSubscribed) === "[true,false,false]"],
        ["one mic per participant: extras never routed, a pre-subscribed extra is unsubscribed", JSON.stringify(s.oneMicRouted) === "[true,false,false]" && s.oneMicExtrasDropped && s.oneMicCount === 2],
        ["chosen mic unpublished: the next one takes over, the third stays off", JSON.stringify(s.takeover) === "[true,false,true,true]" && s.takeoverRouted],
        ["unpublishing an extra changes nothing", s.extraUnpublishNoop],
        ["participant leaving frees the slot", s.carolForgotten],
        ["participants present at connect: one mic each", s.snapshotOneMic],
        ["Disconnect clears the choices", s.chosenClearedOnDisconnect],
        ["participant leaving removes the track", s.afterLeave === 0],
        ["room disconnect -> Disconnected", s.disconnectedState === 5],
        ["disconnect reason passed (DUPLICATE_IDENTITY)", s.reason === "DUPLICATE_IDENTITY"],
        ["disconnect reason by number (ROOM_DELETED)", s.reasonFallback === "ROOM_DELETED"],
        ["two quick connects: one room connected", s.raceState === 3 && s.raceRooms === 2 && s.raceLive === 1 && s.raceCurrentIsLast],
        ["disconnect during connect: nothing left connected", s.afterCancelLive === 0 && s.afterCancelState === 0],
        ["Disconnect -> Idle", s.idle === 0],
        ["no page errors", errors.length === 0],
    ]);
    if (errors.length) console.log(errors.join("\n"));
    await ctx.close();

    await browser.close();
    console.log(failed ? `${failed} failed` : "WEBGL PRO OK");
    process.exit(failed ? 1 : 0);
})();
