// Run with node tools/check-overlay-snow.js. CPU checks only, no game or graphics device.
"use strict";

const f = Math.fround;
const sat = x => Math.min(1, Math.max(0, x));
const lerp = (a, b, t) => f(a + f(f(b - a) * t));
let seed = 0x5ce4e5;
function random() {
    seed = (Math.imul(1664525, seed) + 1013904223) >>> 0;
    return seed / 4294967296;
}

function check(ok, label, values) {
    if (!ok) throw Error(label + " " + JSON.stringify(values));
}

// Reference for WS_HighAt. 'along' is the projection on the radial axis.
function bisect(over, reach, along) {
    let low = 0, up = 1;
    for (let i = 0; i < 14; ++i) {
        const t = f(0.5 * (low + up)), moved = f(4 * over * t);
        const square = f(f(f(reach * reach) + f(2 * moved * along)) + f(moved * moved));
        const far = f(Math.sqrt(Math.max(0, square)));
        const lost = Math.min(f(0.8), Math.max(0, f(f(far - 30000) / 50000)));
        if (f((1 + 4 * t) * f(1 - lost)) < 1) low = t;
        else up = t;
    }
    return f(over * (1 + 2 * (low + up)));
}

let plateau = 0, transition = 0;
for (let i = 0; i < 30000; ++i) {
    const over = f((random() - 0.5) * 50000);
    const offset = [-1.01, 0, 0.01, 1, 10, random() * 2e6][i % 6];
    const reach = f(70001 + 4 * Math.abs(over) + offset);
    const along = f(reach * [-1, 1, random() * 2 - 1][Math.floor(i / 6) % 3]);
    if (f(reach - 4 * Math.abs(over)) <= 70001) {
        ++transition;
        continue;
    }
    const original = bisect(over, reach, along);
    const fast = f(over * (5 - 2 / 16384));
    check(original === fast, "Plateau", { over, reach, along, original, fast });
    ++plateau;
}
check(plateau && transition, "Plateau coverage", { plateau, transition });

// A value noise sample is always between 0 and 1. Probe both sides of every fade
// using arbitrary samples, including the scatter settings at their step thresholds.
const octaves = [[400, 1200], [150, 450], [0, 150], [0, 30], [0, 16], [0, 8]];
let layers = 0;
for (const edge of [0, 8, 16, 30, 120, 150, 400, 600, 1600, 100000]) {
    for (const offset of [-0.001, 0, 0.001]) {
        const dist = f(Math.max(0, edge + offset));
        for (let i = 0; i < 300; ++i) {
            for (const [start, span] of octaves) {
                const fade = sat(f(1 - f(f(dist - start) / span)));
                const sample = f(random());
                const original = lerp(0.5, sample, fade);
                const fast = fade > 0 ? lerp(0.5, sample, fade) : 0.5;
                check(fast === original, "Layer", { dist, start, span, fade });
            }
            const scatter = [0, f(0.001), random()][i % 3];
            const loose = [0, f(0.002), random()][Math.floor(i / 3) % 3];
            const active = Number(scatter >= f(0.001) && loose >= f(0.002));
            const fade = sat(f(1 - f(dist / 120)));
            const speck = f(random()), side = f(0.5 + random() * 0.5);
            const original = f(speck * f(side * fade) * active);
            const fast = fade * active > 0 ? f(speck * f(side * fade * active)) : 0;
            check(fast === original, "Speck", { dist, scatter, loose });
            ++layers;
        }
    }
}

// SnowDiffuse as applied to the indirect light, before any direct sun or lamps.
const seen = ([r, g, b]) => f(f(f(r * f(0.2126)) + f(g * f(0.7152))) + f(b * f(0.0722)));
let maxError = 0;
const samples = 18000;
for (let i = 0; i < samples; ++i) {
    const exposure = 10 ** (random() * 8 - 6);
    const rgb = [random(), random(), random()].map(c => f(c * exposure));
    const [r, g, b] = rgb, light = seen(rgb);
    const snow = [0, 1, f(random())][i % 3];
    const lying = [0, 1, f(random())][Math.floor(i / 3) % 3];
    const blue = sat(f(f(b - Math.max(r, g)) / Math.max(0.25 * b, 1e-6)));
    const share = f(f(blue * lerp(f(0.45), 0.75, lying)) * snow);
    const out = rgb.map(c => lerp(c, light, share));
    const error = Math.abs(seen(out) - light) / Math.max(light, 1e-9);
    maxError = Math.max(maxError, error);
    check(error < 5e-7 && share <= 0.75, "Luminance", { rgb, out, error, share });
    if (!snow || b <= Math.max(r, g))
        check(rgb.every((c, j) => c === out[j]), "Rain or warm light", { rgb, out });
    else
        check(out[2] <= b && out[2] >= Math.max(out[0], out[1]), "Blue tint", { rgb, out });
}
console.log("PASS", { plateau, transition, layers, samples, maxError });
