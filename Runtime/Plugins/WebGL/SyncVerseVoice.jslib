// SyncVerse Voice: browser bridge for Unity WebGL (C# side: Runtime/Capture/WebGLVoiceBridge.cs).
//
// Capture: getUserMedia (echo cancellation, noise suppression, AGC from the browser) -> AudioWorklet (fallback
// ScriptProcessor) -> a JS ring buffer that C# drains every frame with SyncVerseVoice_MicRead.
// Playback: per remote speaker an AudioWorklet player (fallback ScriptProcessor) fed with PCM chunks from C#, then a
// gain node and an HRTF PannerNode mixed by spatial blend. Unity coordinates are left-handed (z forward), Web Audio
// is right-handed, so z is negated for every position and direction.
// One AudioContext at the browser's default rate for both directions (Firefox refuses a mic source on a context
// whose rate differs from the device). It is resumed on the first user gesture (autoplay policy).

var SyncVerseVoiceLib = {
    $SVV: {
        ctx: null,
        rate: 0,
        workletReady: null,
        mic: { state: 0, gen: 0, stream: null, source: null, node: null, ring: null, read: 0, count: 0 },
        outs: {},
        captureCode:
            "class SvvCapture extends AudioWorkletProcessor {" +
            "  constructor() { super(); this.buf = new Float32Array(1024); this.n = 0; }" +
            "  process(inputs) {" +
            "    var input = inputs[0];" +
            "    if (input && input[0]) {" +
            "      var ch = input[0];" +
            "      for (var i = 0; i < ch.length; i++) {" +
            "        this.buf[this.n++] = ch[i];" +
            "        if (this.n === this.buf.length) { this.port.postMessage(this.buf); this.buf = new Float32Array(1024); this.n = 0; }" +
            "      }" +
            "    }" +
            "    return true;" +
            "  }" +
            "}" +
            "registerProcessor('svv-capture', SvvCapture);" +
            "class SvvPlayer extends AudioWorkletProcessor {" +
            "  constructor() { super(); this.q = []; this.off = 0; this.count = 0; this.tick = 0;" +
            "    var self = this; this.port.onmessage = function (e) { self.q.push(e.data); self.count += e.data.length; }; }" +
            "  process(inputs, outputs) {" +
            "    var out = outputs[0][0];" +
            "    for (var i = 0; i < out.length; i++) {" +
            "      if (this.q.length === 0) { out[i] = 0; continue; }" +
            "      var head = this.q[0]; out[i] = head[this.off++]; this.count--;" +
            "      if (this.off >= head.length) { this.q.shift(); this.off = 0; }" +
            "    }" +
            "    for (var c = 1; c < outputs[0].length; c++) outputs[0][c].set(out);" +
            "    if (++this.tick % 4 === 0) this.port.postMessage(this.count);" +
            "    return true;" +
            "  }" +
            "}" +
            "registerProcessor('svv-player', SvvPlayer);",

        context: function () {
            if (SVV.ctx) return SVV.ctx;
            var AC = window.AudioContext || window.webkitAudioContext;
            if (!AC) return null;
            SVV.ctx = new AC({ latencyHint: "interactive" });
            SVV.rate = SVV.ctx.sampleRate;
            var resume = function () { if (SVV.ctx && SVV.ctx.state !== "running") SVV.ctx.resume(); };
            ["pointerdown", "keydown", "touchend", "mousedown"].forEach(function (ev) { document.addEventListener(ev, resume, true); });
            if (SVV.ctx.audioWorklet && window.Blob && window.URL) {
                var url = URL.createObjectURL(new Blob([SVV.captureCode], { type: "application/javascript" }));
                SVV.workletReady = SVV.ctx.audioWorklet.addModule(url).then(function () { return true; }, function (e) {
                    console.warn("[SyncVerse Voice] AudioWorklet unavailable, using ScriptProcessor", e);
                    return false;
                });
            } else {
                SVV.workletReady = Promise.resolve(false);
            }
            return SVV.ctx;
        },

        micPush: function (data) {
            var m = SVV.mic;
            if (!m.ring) return;
            var cap = m.ring.length;
            for (var i = 0; i < data.length; i++) {
                m.ring[(m.read + m.count) % cap] = data[i];
                if (m.count < cap) m.count++; else m.read = (m.read + 1) % cap; // full: drop the oldest
            }
        },

        out: function (id) { return SVV.outs[id]; },
    },

    // device: a MediaDeviceInfo.deviceId (pointer to a UTF-8 string, 0 or "" = the browser's default input). A device
    // that is gone (unplugged, or an id saved in another browser) falls back to the default instead of failing.
    SyncVerseVoice_MicStart: function (echo, noise, agc, device) {
        var ctx = SVV.context();
        if (!ctx || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { SVV.mic.state = 3; return 0; }
        var m = SVV.mic;
        if (m.state === 1 || m.state === 2) return 1;
        m.state = 1;
        var gen = ++m.gen; // a stop or a newer start makes this request stale (a quick device switch is stop + start)
        m.ring = new Float32Array(ctx.sampleRate); // 1 s
        m.read = 0; m.count = 0;
        var id = device ? UTF8ToString(device) : "";
        var ask = function (deviceId) {
            var audio = { echoCancellation: !!echo, noiseSuppression: !!noise, autoGainControl: !!agc, channelCount: 1 };
            if (deviceId) audio.deviceId = { exact: deviceId };
            return navigator.mediaDevices.getUserMedia({ audio: audio, video: false });
        };
        ask(id).catch(function (e) {
            if (!id || gen !== m.gen || !e || (e.name !== "OverconstrainedError" && e.name !== "NotFoundError")) throw e;
            console.warn("[SyncVerse Voice] microphone '" + id + "' not found, using the default input");
            return ask("");
        }).then(function (stream) {
            return SVV.workletReady.then(function (worklet) {
                if (gen !== m.gen) { stream.getTracks().forEach(function (t) { t.stop(); }); return; } // stopped or restarted meanwhile
                m.stream = stream;
                m.source = ctx.createMediaStreamSource(stream);
                if (worklet) {
                    m.node = new AudioWorkletNode(ctx, "svv-capture", { numberOfInputs: 1, numberOfOutputs: 0 });
                    m.node.port.onmessage = function (e) { SVV.micPush(e.data); };
                    m.source.connect(m.node);
                } else {
                    m.node = ctx.createScriptProcessor(1024, 1, 1);
                    m.node.onaudioprocess = function (e) { SVV.micPush(e.inputBuffer.getChannelData(0)); };
                    m.source.connect(m.node);
                    m.node.connect(ctx.destination); // ScriptProcessor only runs when connected; it outputs silence
                }
                m.state = 2;
            });
        }).catch(function (e) {
            if (gen !== m.gen) return;
            console.warn("[SyncVerse Voice] microphone unavailable", e);
            m.state = 3;
        });
        return 1;
    },

    SyncVerseVoice_MicStop: function () {
        var m = SVV.mic;
        if (m.source) { try { m.source.disconnect(); } catch (e) {} }
        if (m.node) { try { m.node.disconnect(); } catch (e) {} if (m.node.port) m.node.port.onmessage = null; }
        if (m.stream) m.stream.getTracks().forEach(function (t) { t.stop(); });
        m.source = null; m.node = null; m.stream = null; m.count = 0; m.read = 0;
        m.state = 0;
        m.gen++;
    },

    SyncVerseVoice_MicState: function () { return SVV.mic.state; },

    SyncVerseVoice_SampleRate: function () {
        var ctx = SVV.context();
        return ctx ? ctx.sampleRate : 48000;
    },

    SyncVerseVoice_MicRead: function (ptr, offset, max) {
        var m = SVV.mic;
        if (!m.ring || m.count === 0) return 0;
        var n = Math.min(max, m.count);
        var base = (ptr >> 2) + offset;
        var cap = m.ring.length;
        for (var i = 0; i < n; i++) HEAPF32[base + i] = m.ring[(m.read + i) % cap];
        m.read = (m.read + n) % cap;
        m.count -= n;
        return n;
    },

    SyncVerseVoice_OutCreate: function (id) {
        var ctx = SVV.context();
        if (!ctx || SVV.outs[id]) return;
        var o = { node: null, queue: [], buffered: 0, gain: ctx.createGain(), dry: ctx.createGain(), wet: ctx.createGain(), panner: ctx.createPanner(), pending: [] };
        o.panner.panningModel = "HRTF";
        o.panner.distanceModel = "inverse";
        o.panner.refDistance = 1;
        o.panner.maxDistance = 50;
        o.panner.rolloffFactor = 1;
        o.gain.connect(o.dry); o.dry.connect(ctx.destination);
        o.gain.connect(o.wet); o.wet.connect(o.panner); o.panner.connect(ctx.destination);
        o.dry.gain.value = 0; o.wet.gain.value = 1;
        SVV.outs[id] = o;
        SVV.workletReady.then(function (worklet) {
            if (SVV.outs[id] !== o) return; // destroyed meanwhile
            if (worklet) {
                o.node = new AudioWorkletNode(ctx, "svv-player", { numberOfInputs: 0, numberOfOutputs: 1, outputChannelCount: [1] });
                o.node.port.onmessage = function (e) { o.buffered = e.data; };
                o.pending.forEach(function (chunk) { o.node.port.postMessage(chunk); });
            } else {
                o.node = ctx.createScriptProcessor(1024, 1, 1);
                o.queue = o.pending.slice(); o.off = 0;
                o.node.onaudioprocess = function (e) {
                    var out = e.outputBuffer.getChannelData(0);
                    for (var i = 0; i < out.length; i++) {
                        if (o.queue.length === 0) { out[i] = 0; continue; }
                        var head = o.queue[0]; out[i] = head[o.off++]; o.buffered--;
                        if (o.off >= head.length) { o.queue.shift(); o.off = 0; }
                    }
                };
            }
            o.pending = null;
            o.node.connect(o.gain);
        });
    },

    SyncVerseVoice_OutDestroy: function (id) {
        var o = SVV.out(id);
        if (!o) return;
        delete SVV.outs[id];
        [o.node, o.gain, o.dry, o.wet, o.panner].forEach(function (n) { if (n) { try { n.disconnect(); } catch (e) {} } });
        if (o.node && o.node.port) o.node.port.onmessage = null;
    },

    SyncVerseVoice_OutPush: function (id, ptr, offset, count) {
        var o = SVV.out(id);
        if (!o) return;
        var base = (ptr >> 2) + offset;
        var chunk = new Float32Array(HEAPF32.subarray(base, base + count)); // copy: the heap may move
        o.buffered += count; // optimistic; the worklet reports the real figure a few ms later
        if (o.pending) o.pending.push(chunk);
        else if (o.node && o.node.port) o.node.port.postMessage(chunk, [chunk.buffer]);
        else o.queue.push(chunk);
    },

    SyncVerseVoice_OutBuffered: function (id) {
        var o = SVV.out(id);
        return o ? Math.max(0, o.buffered | 0) : 0;
    },

    SyncVerseVoice_OutSetParams: function (id, volume, spatialBlend, minDistance, maxDistance) {
        var o = SVV.out(id);
        if (!o) return;
        var b = Math.max(0, Math.min(1, spatialBlend));
        o.gain.gain.value = Math.max(0, volume);
        o.dry.gain.value = 1 - b;
        o.wet.gain.value = b;
        o.panner.refDistance = Math.max(0.01, minDistance);
        o.panner.maxDistance = Math.max(o.panner.refDistance + 0.01, maxDistance);
    },

    SyncVerseVoice_OutSetPosition: function (id, x, y, z) {
        var o = SVV.out(id);
        if (!o) return;
        var p = o.panner;
        if (p.positionX) { p.positionX.value = x; p.positionY.value = y; p.positionZ.value = -z; }
        else p.setPosition(x, y, -z);
    },

    SyncVerseVoice_SetListener: function (px, py, pz, fx, fy, fz, ux, uy, uz) {
        if (!SVV.ctx) return;
        var l = SVV.ctx.listener;
        if (l.positionX) {
            l.positionX.value = px; l.positionY.value = py; l.positionZ.value = -pz;
            l.forwardX.value = fx; l.forwardY.value = fy; l.forwardZ.value = -fz;
            l.upX.value = ux; l.upY.value = uy; l.upZ.value = -uz;
        } else {
            l.setPosition(px, py, -pz);
            l.setOrientation(fx, fy, -fz, ux, uy, -uz);
        }
    },
};

autoAddDeps(SyncVerseVoiceLib, "$SVV");
mergeInto(LibraryManager.library, SyncVerseVoiceLib);
