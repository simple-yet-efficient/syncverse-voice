// Runs Runtime/Plugins/WebGL/SyncVerseVoice.jslib in headless Chromium with a fake microphone, outside Unity.
// It shims the Emscripten pieces the jslib uses (mergeInto, autoAddDeps, HEAPF32) and drives the exported functions
// the way WebGLVoiceBridge.cs does: mic start, read PCM, create a speaker, push PCM, watch it drain, destroy.
// Runs twice: with AudioWorklet and with the ScriptProcessor fallback.
//
//   PLAYWRIGHT=/path/to/node_modules/playwright CHROME=/path/to/chrome node "Tools~/webgl-bridge-test.cjs"
//
// It cannot check what Unity's Emscripten build does to the file (that needs a WebGL build), nor how it sounds.
const fs = require("fs");
const path = require("path");
const { chromium } = require(process.env.PLAYWRIGHT || "playwright");

const lib = fs.readFileSync(path.join(__dirname, "..", "Runtime", "Plugins", "WebGL", "SyncVerseVoice.jslib"), "utf8");

function page(noWorklet) {
    return `<!doctype html><meta charset="utf-8"><script>
${noWorklet ? 'Object.defineProperty(BaseAudioContext.prototype, "audioWorklet", { get() { return undefined; } });' : ""}
var LibraryManager = { library: {} };
function mergeInto(target, obj) { Object.assign(target, obj); }
function autoAddDeps() {}
var HEAPF32 = new Float32Array(1 << 16);
</script><script>${lib}</script><script>
var L = LibraryManager.library;
var SVV = L.$SVV;
window.run = async function () {
    var sleep = function (ms) { return new Promise(function (r) { setTimeout(r, ms); }); };
    var out = { worklet: null };
    out.rate = L.SyncVerseVoice_SampleRate();
    out.started = L.SyncVerseVoice_MicStart(1, 1, 1);
    for (var i = 0; i < 50 && L.SyncVerseVoice_MicState() === 1; i++) await sleep(100);
    out.micState = L.SyncVerseVoice_MicState();
    out.worklet = await SVV.workletReady;
    // Drain like SyncVerseVoice.Capture does every frame, for 1.5 s (Chromium's fake microphone beeps once a second).
    var ptr = 4096 * 4, offset = 16, n = 0, peak = 0;
    for (var t = 0; t < 30; t++) {
        await sleep(50);
        var got = L.SyncVerseVoice_MicRead(ptr, offset, 8192);
        for (var k = 0; k < got; k++) peak = Math.max(peak, Math.abs(HEAPF32[(ptr >> 2) + offset + k]));
        n += got;
    }
    out.micRead = n; out.micPeak = peak;
    out.untouchedBefore = HEAPF32[(ptr >> 2) + offset - 1] === 0;
    L.SyncVerseVoice_MicStop();
    out.micStateAfterStop = L.SyncVerseVoice_MicState();

    // Stop while the permission request is pending: it must stay stopped. Then start, stop, start in one go (a UI
    // toggle): exactly one stream may stay attached and running, every other one must be released.
    var streams = [], gum = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices);
    navigator.mediaDevices.getUserMedia = function (c) { return gum(c).then(function (s) { streams.push(s); return s; }); };
    L.SyncVerseVoice_MicStart(1, 1, 1);
    L.SyncVerseVoice_MicStop();
    await sleep(600);
    out.stoppedDuringPrompt = L.SyncVerseVoice_MicState() === 0 && SVV.mic.stream === null;
    L.SyncVerseVoice_MicStart(1, 1, 1);
    L.SyncVerseVoice_MicStop();
    L.SyncVerseVoice_MicStart(1, 1, 1);
    for (var w = 0; w < 50 && L.SyncVerseVoice_MicState() === 1; w++) await sleep(100);
    await sleep(300);
    // Every stream but the attached one must be released (a leaked one keeps the browser's mic indicator on).
    out.restartRunning = L.SyncVerseVoice_MicState() === 2 && !!SVV.mic.stream && SVV.mic.stream.getTracks()[0].readyState === "live" &&
        streams.length === 3 && streams.every(function (s) { return s === SVV.mic.stream || s.getTracks().every(function (t) { return t.readyState === "ended"; }); });
    L.SyncVerseVoice_MicStop();

    for (var j = 0; j < 4800; j++) HEAPF32[j] = Math.sin(j / 10) * 0.2;
    L.SyncVerseVoice_OutCreate(7);
    L.SyncVerseVoice_OutSetParams(7, 0.8, 1, 1, 30);
    L.SyncVerseVoice_OutSetPosition(7, 1, 2, 3);
    L.SyncVerseVoice_SetListener(0, 0, 0, 0, 0, 1, 0, 1, 0);
    L.SyncVerseVoice_OutPush(7, 0, 0, 4800);
    out.bufferedAfterPush = L.SyncVerseVoice_OutBuffered(7);
    await sleep(400);
    out.bufferedLater = L.SyncVerseVoice_OutBuffered(7);
    L.SyncVerseVoice_OutDestroy(7);
    out.bufferedAfterDestroy = L.SyncVerseVoice_OutBuffered(7);
    out.ctxState = SVV.ctx.state;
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
    for (const noWorklet of [false, true]) {
        const ctx = await browser.newContext({ permissions: ["microphone"] });
        const p = await ctx.newPage();
        const errors = [];
        p.on("pageerror", (e) => errors.push(String(e)));
        await p.route("http://localhost/voice", (r) => r.fulfill({ contentType: "text/html", body: page(noWorklet) }));
        await p.goto("http://localhost/voice");
        const r = await p.evaluate(() => window.run());
        const label = noWorklet ? "ScriptProcessor fallback" : "AudioWorklet";
        const checks = [
            ["worklet path as expected", r.worklet === !noWorklet],
            ["mic running", r.micState === 2],
            ["mic delivered samples", r.micRead > 0],
            ["mic samples are not silence", r.micPeak > 0.01],
            ["MicRead honours the offset", r.untouchedBefore],
            ["mic stops", r.micStateAfterStop === 0],
            ["stop during the prompt stays stopped", r.stoppedDuringPrompt],
            ["stop + start runs once", r.restartRunning],
            ["push counts as buffered", r.bufferedAfterPush === 4800],
            ["player drains", r.bufferedLater < 4800],
            ["destroy forgets the speaker", r.bufferedAfterDestroy === 0],
            ["no page errors", errors.length === 0],
        ];
        console.log(`== ${label}: rate ${r.rate}, read ${r.micRead}, peak ${r.micPeak.toFixed(3)}, buffered ${r.bufferedAfterPush} -> ${r.bufferedLater}, ctx ${r.ctxState}`);
        for (const [name, ok] of checks) {
            console.log(`  ${ok ? "pass" : "FAIL"}  ${name}`);
            if (!ok) failed++;
        }
        if (errors.length) console.log(errors.join("\n"));
        await ctx.close();
    }
    await browser.close();
    console.log(failed ? `${failed} failed` : "WEBGL BRIDGE OK");
    process.exit(failed ? 1 : 0);
})();
