// CPU reference only. Run with node check-drift.js in this folder.
"use strict";
const assert = require("node:assert/strict");
const sat = x => Math.max(0, Math.min(1, x));
const step = (start, alpha, light, flash, length = 12) =>
    ({start, length, at: start + 0.5 * length, alpha, light, flash});

// One channel is sufficient: the same weight multiplies each RGB component.
function walk(steps, at, hides, sun, unit) {
    let through = 1, light = 0, flash = 0, reached = 0, counted = 0;
    for (const s of steps) {
        if (through < 0.02) break;
        let visible = through * s.alpha;
        if (hides > 0) visible *= 1 - hides * sat((s.start + s.length - at) / s.length);
        light += visible * s.light;
        flash += visible * s.flash;
        reached += visible * s.at;
        counted += visible;
        through *= 1 - s.alpha;
    }
    let alpha = 1 - sat((through - 0.02) / 0.98);
    let depth = counted > 0.001 ? Math.min(60000, reached / counted / unit) : 0;
    if (hides > 0) {
        const scale = 1 / Math.max(1 - through, 0.98);
        const rain = Math.min(counted * scale, alpha);
        alpha += (1 - alpha) * hides;
        const snow = alpha - rain;
        depth = (Math.min(60000 * rain, reached * scale / unit) + at / unit * snow) / alpha;
        light += snow * sun;
    }
    return [light, flash, alpha, depth];
}

// Separate front and back accumulators. Insert snow between them explicitly.
function reference(steps, at, hides, sun, unit) {
    const front = [0,0,0,0], back = [0,0,0,0];
    let through = 1;
    for (const s of steps) {
        if (through < 0.02) break;
        const f = sat((at - s.start) / s.length);
        const values = [s.light, s.flash, 1, s.at];
        for (let k = 0; k < 4; ++k) {
            const x = through * s.alpha * values[k];
            front[k] += x * f;
            back[k] += x * (1 - f);
        }
        through *= 1 - s.alpha;
    }
    const total = front[2] + back[2];
    const alpha = Math.min(1, total / 0.98);
    const k = total > 0 ? alpha / total : 0;
    const snow = hides * (1 - front[2] * k);
    const visible = front.map((x, i) => x + back[i] * (1 - hides));
    const both = visible[2] * k + snow;
    const moment = Math.min(60000 * visible[2] * k, visible[3] * k / unit) + at * snow / unit;
    return [visible[0] + snow * sun, visible[1], both,
            !hides && total <= 0.001 ? 0 : moment / both];
}

let count = 0, worst = 0;
function compare(...params) {
    const a = walk(...params), b = reference(...params);
    for (let i = 0; i < a.length; ++i) {
        const error = Math.abs(a[i] - b[i]) / Math.max(1, Math.abs(b[i]));
        assert(error < 1e-9, JSON.stringify({a,b,params}));
        worst = Math.max(worst, error);
    }
    assert(a[2] >= 0 && a[2] <= 1 && a[3] >= 0 && a[3] <= 60000.000001);
    ++count;
}

const near = step(0, 0.5, 0.9, 0.4), far = step(2000, 0.8, 2, 8);
for (const steps of [[], [near], [far], [near, far], [step(2000, 1, 0.5, 5)], [step(0, 1, 0.1, 2)]])
    for (const opacity of [0, 0.01, 0.8, 1])
        for (const dist of [3, 6, 12, 24, 300])
            compare(steps, dist, opacity, 1.2, 1);
assert.deepEqual(walk([far], 10, 1, 0.7, 1), [0.7, 0, 1, 10]);
assert.deepEqual(walk([near], 40, 1, 0.7, 1).slice(1, 3), [0.2, 1]);

let seed = 1831;
function random() {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return seed / 4294967296;
}
for (let i = 0; i < 10000; ++i) {
    const steps = [];
    for (let t = 0; t < 150000; t += 12 + t * 0.06) {
        if (random() > 0.02) continue;
        steps.push(step(t, random() ** 3, 5 * random(), random(), 12 + t * 0.06));
    }
    compare(steps, 3 + 560 * random(), i % 5 === 0 ? 0 : 0.003 + 0.997 * random(), random(), [1,2,32][i % 3]);
}

// A long opaque stretch in the last tenth of range must already be faint.
for (const limit of [20, 300, 384, 570]) {
    let last = 1;
    for (let i = 0; i <= 1000; ++i) {
        const dist = limit * i / 1000, part = sat(2 * dist / limit - 1);
        const fade = 1 - part * part * (3 - 2 * part);
        assert(fade <= last && fade >= 0);
        if (i <= 500) assert.equal(fade, 1);
        if (i >= 900) assert(fade <= 0.104001);
        last = fade;
    }
    assert.equal(last, 0);
}
console.log("PASS", {blendCases: count, maxRelativeError: worst, fadeCases: 4004});
