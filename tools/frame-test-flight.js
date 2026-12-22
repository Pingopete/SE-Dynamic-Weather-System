// Made-up recordings of `/ws perf frame` and of a slow state for `/ws perf watch`, with the answer known beforehand.
// For tools/check-perf-report.js (in memory) and tools/frame-test-check.ps1 (as files, read by the game's own sums too).
// Usage: node tools/frame-test-flight.js test|watch <case> <seed> <out.tsv> [schedule.json]
// No game, no graphics device, nothing but Node.js.
"use strict";

const header = "elapsed_ms\tframe\tthread\tkind\tname\ta\tb\tc\td\te\tf";

// The trials as FrameTest.cs has them: the name and how much longer the full hold after it lasts. The check holds this
// list against the build's own.
const trialList = [["surface effects on objects", 0], ["surface effects on terrain", 0], ["lighting: sun colour by place", 0],
    ["lighting: sky light by place", 0], ["lighting: bounce light read", 0], ["lighting: all of ours", 0], ["bounce light refresh", 500],
    ["cloud drawing", 500], ["cloud maps refresh", 500], ["air grid", 0], ["rain in the air", 0], ["falling rain and snow", 0],
    ["glass drops", 500], ["everything of ours", 500]];

// Full, then a trial, and so on to the last; then the same trials the other way round, a full hold on either side of each.
function plan(list = trialList, holdMs = 1200, firstMs = 350) {
    const trials = list.length, holds = [];
    let at = 0, before = 0;
    for (let n = 0; n <= 4 * trials; n++) {
        const mode = n % 2 === 0 ? 0 : n < 2 * trials ? (n >> 1) + 1 : 2 * trials - (n >> 1);
        const more = before ? list[before - 1][1] : 0;
        holds.push({ start: at, length: holdMs + more, first: firstMs + more, mode, name: mode ? list[mode - 1][0] : "full" });
        at += holdMs + more;
        before = mode;
    }
    return holds;
}

function random(seed) {
    let a = seed >>> 0;
    const next = () => {
        a = (a + 0x6D2B79F5) >>> 0;
        let t = a;
        t = Math.imul(t ^ (t >>> 15), t | 1);
        t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
        return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
    return { next, bell: () => Math.sqrt(-2 * Math.log(1 - next())) * Math.cos(2 * Math.PI * next()) };
}

const number = x => Number.isFinite(x) ? String(+x.toFixed(4)) : "";
const line = (ms, id, kind, name, ...values) => [number(ms), id, 1, kind, name, ...values.map(number), ...Array(6 - values.length).fill("")].join("\t");

// How a frame of the full picture is shared out among the parts of the ledger (the home base in heavy rain, flight 195858),
// and the rows that say so. Part 6 and the last two are windows, the rest stages.
const share = [0.76, 2.63, 2.77, 0.05, 0.32, 0.93, 0.46, 3.74, 0.12, 7.87, 0.45];
const rowOf = [["stage", "setup and wait for geometry"], ["stage", "legacy geometry and materials"], ["stage", "instanced geometry and materials"],
    ["stage", "depth and decals"], ["stage", "foliage and occlusion"], ["stage", "resolve before lighting"], ["window", "shadow start to shadow end"],
    ["stage", "game lighting"], ["stage", "after resolve to sky"], ["window", "sky start to sky end"], ["window", "sky end to next frame"]];

// What each trial saves and which part of the frame it comes out of: the truth the sums are held against.
// (The last comes out of three parts: 6.8 of our sky, 1.4 of the lighting, 0.8 of the newer objects.)
const truth = [null, [1.5, 2], [0.6, 1], [0.25, 7], [0.5, 7], [0.9, 7], [1.6, 7], [0, 9], [4.3, 9], [1.4, 9], [1.1, 9], [0, 9], [0.8, 9], [-0.5, 10], [9.0, 9]];
const everything = [[9, 6.8], [7, 1.4], [2, 0.8]];
// What each trial takes off the drawing thread's own work, by its number (glass drops: 1.3 ms, as "draw: window drops" in flight 195858).
const drawTruth = { 13: 1.3, 14: 1.3 };

/**
 * A frame test. `kind`: "plain" as it should go; "nothing" no part saves anything; "turned" the view turns in the first trial of
 * mode 3 and in both of mode 4; "rain" the rain changes round both trials of mode 5; "refused" mode 9 says it could not rest;
 * "early" stopped by hand two fifths of the way through; "cap" held to the game's frame cap; "busy" held up by the drawing thread;
 * "sway" the frame's time sways by some 0.7 ms from hold to hold, all of it in the older objects (as real recordings do);
 * "driver" the graphics driver holds every frame to 13 ms, which only the last trial comes up against: the drawing thread stands in Present and the card is idle at the
 * end; "driver all" the same at 22 ms, which holds the full picture too; "pause" the game stood still for seven minutes between two updates;
 * "idle" held to the frame cap with the card busy for 12 ms of each frame, the parts saving on the card what they do in "plain".
 * `other`: what a trial saves in place of the truth above, by its number (another build, for two tests held against each other), or [what it saves, which part of
 * the frame it comes out of]. `row`: the kind of row that says which hold a frame is in ("levels_test" for `/ws perf levels`).
 */
function frameTest(kind, seed, holds = plan(), other = {}, row = "frame_test") {
    const rnd = random(seed), rows = [header], late = [];
    const total = holds[holds.length - 1].start + holds[holds.length - 1].length;
    const stop = kind === "early" ? 0.4 * total : total + 1250;
    const trials = (holds.length - 1) / 4, sum = share.reduce((a, b) => a + b, 0);
    const capped = kind === "cap" || kind === "idle";
    const base = capped ? 1000 / 60 : 20.1, driver = kind === "driver" ? 13 : kind === "driver all" ? 22 : 0;
    let t = 0, id = 1000, phase = 0, game = 0, swayed = -1, sway = 0, stood = 0;
    rows.push(line(0, id, "start", "made up", 1));
    while (t < stop) {
        id++;
        while (phase < holds.length - 1 && t >= holds[phase].start + holds[phase].length) phase++;
        const inside = t < total, hold = holds[phase], mode = inside ? hold.mode : 0;
        const [saves, from] = kind === "nothing" || kind === "cap" || !mode ? [0, 0] : other[mode] !== undefined ? Array.isArray(other[mode]) ? other[mode] : [other[mode], truth[mode][1]] : truth[mode] || [0, 0];
        if (kind === "sway" && swayed !== phase) { swayed = phase; sway = 0.7 * rnd.bell(); }
        // A frame's time: what the picture costs, a slow swell, the frame's own chance, and now and then a hitch.
        const swell = 0.15 * Math.sin(2 * Math.PI * t / 9000);
        const cost = base - saves + swell + sway;
        let ms = capped ? base + 0.02 * rnd.bell() : cost + 0.6 * rnd.bell();
        if (driver) ms = Math.max(ms, driver + 0.3 * rnd.bell());
        const hitch = rnd.next() < 0.004;
        if (hitch) ms *= 3;
        if (inside) rows.push(line(t, id, row, hold.name, phase, mode, t - hold.start, hold.first, hold.length, holds.length));
        if (kind === "refused" && mode === 9 && t - hold.start > 400 && t - hold.start < 420) rows.push(line(t, id, "frame_refused", "cloud maps refresh"));
        const first = phase < 2 * trials;
        const turned = kind === "turned" && ((mode === 3 && first) || mode === 4) ? 0.09 : 0;
        const rain = kind === "rain" && mode === 5 ? 0.9 : 0.8;
        rows.push(line(t, id, "view", "altitude_m,radius_m,speed_m_s,width,height,cloud_here", 12, 60000, 0.02, 3840, 2160, 0.4),
            line(t, id, "direction", "x,y,z,up_dot,sun_dot,weather_speed", Math.cos(turned), Math.sin(turned), 0, 0.1, 0.3, 0),
            line(t, id, "weather", "cover,low,rain,damp,warmth,ground", 0.95, 0.5, rain, 0.9, 0.4, 0.2));
        for (; game < t + ms; game += 1000 / 60)
            if (game >= t) rows.push(line(game, id, "game", "interval_ms,busy_ms,workers_ms,frames_wait_for_it", kind === "pause" && !stood && t > total / 2 && mode === 0 ? stood = 442179 : 1000 / 60 + 0.1 * rnd.bell(), 6 + 0.3 * rnd.bell(), 2, 0));
        // The parts of the frame on the card: the full picture's shares, the trial's saving out of its own part, the rest spread evenly.
        // (Held to the cap with the card not the limit, the card works for 12 ms of the frame and stands idle for the rest, which is in the last part.)
        const parts = share.map(x => kind === "idle" ? x * 12 / sum : x * (driver ? base + swell : ms + saves - sway) / sum);
        if (mode === truth.length - 1 && saves === truth[mode][0]) for (const [k, x] of everything) parts[k] -= x;
        else parts[from] -= saves;
        parts[1] += sway;
        if (driver) parts[10] += Math.max(ms - parts.reduce((a, b) => a + b, 0), 0);
        if (kind === "idle") {
            parts.forEach((x, k) => { parts[k] = Math.max(x, 0.02); });      // (our sky is not 6.8 ms of 12)
            parts[10] += ms - parts.reduce((a, b) => a + b, 0);
        }
        // (Held by the driver, the drawing thread works for 8 ms and stands in Present for the rest.)
        // The drawing thread works for 13.8 ms, less what the trial takes off it, and waits for the card for what is left of the frame.
        const between = capped ? 5 : 0.3, less = kind === "nothing" || kind === "cap" || !mode ? 0 : drawTruth[mode] || 0;
        const waits = kind === "busy" || capped ? 0.1 : Math.max(ms - between - ((driver ? 8 : 13.8) - less + 0.1 * rnd.bell()), 0.3);
        late.push({ due: id + 6, id, parts, ours: [["the new drawing of the cloud: near rays and the planet's map", mode === 8 || mode === 14 ? 0 : 4.3], ["the air grid: the air in view, worked out once", mode === 10 || mode === 14 ? 0 : 1.1]] });
        t += ms;
        rows.push(line(t, id, "limits", "draw_ms,present_ms,stall_ms,between_ms,cap_fps,vsync", ms - waits - between, Math.max(waits - 0.2, 0), Math.min(waits, 0.2), between, capped ? 60 : driver ? 120 : 0, 0),
            line(t, id, "frame", "interval_ms,render_hooks_ms,gen0,gen1,gen2", ms, 1.2, 5, 1, 0));
        while (late.length && late[0].due <= id) {
            const old = late.shift();
            old.parts.forEach((x, k) => rows.push(line(t, old.id, rowOf[k][0], rowOf[k][1], x)));
            for (const [name, x] of old.ours) rows.push(line(t, old.id, "gpu", name, x));
        }
    }
    rows.push(line(t, id, "end", kind === "early" ? "stop" : "frame complete", 0));
    return rows;
}

/**
 * A minute and a half of play for the watch. `kind`: "steady"; "state" older objects go from 2.6 to 9 ms at 40 s and stay so (flight
 * 193502); "short" the same for a second and a half; "hitches" one frame in eight takes 9 ms from 40 s; "half" every other frame does;
 * "small" a step of one and a half times; "cheap" a step of four times that is under 2 ms; "turned" the state, with the view turned
 * through 40 degrees as it begins; "two" the state, and our sky up from 7.9 to 16 ms with it; "busy" the drawing thread's own work from 5 to 14 ms;
 * "back" the state, as the view turns back to where it pointed from 2 to 8 s, when the part was cheap; "seen" no state at all: the part takes 9 ms
 * whenever the view points that way, from 2 to 8 s and again from 40 s on; "waiting" the drawing thread's own work goes from 5 to 27 ms, so that the
 * card stands idle at the end of the frame; "end" the card's own work at the end of the frame goes up by 7 ms, and the drawing thread waits for it.
 */
function watch(kind, seed) {
    const rnd = random(seed), rows = [header], late = [];
    let t = 0, id = 5000;
    rows.push(line(0, id, "start", "made up", 1));
    while (t < 90000) {
        id++;
        const on = t >= 40000 && (kind !== "short" || t < 41500);
        const parts = share.map(x => x * (1 + 0.05 * rnd.bell()));
        let draw = 5 + 0.3 * rnd.bell();
        // Turned the other way from 2 to 8 s, and again from 39 s on.
        const away = (kind === "back" || kind === "seen") ? Math.min(Math.max(Math.min((t - 2000) / 500, (8500 - t) / 500), (t - 39000) / 1500, 0), 1) : 0;
        if (kind === "seen" && away > 0.5) parts[1] = 9 + 0.4 * rnd.bell();
        if (on) {
            if (kind === "state" || kind === "short" || kind === "turned" || kind === "two" || kind === "back") parts[1] = 9 + 0.4 * rnd.bell();
            if (kind === "waiting") draw = 27 + 0.5 * rnd.bell();
            if (kind === "end") parts[10] += 7 + 0.3 * rnd.bell();
            if (kind === "two") parts[9] = 16 + 0.5 * rnd.bell();
            if (kind === "hitches" && id % 8 === 0) parts[1] = 9;
            if (kind === "half" && id % 2 === 0) parts[1] = 9;
            if (kind === "small") parts[1] *= 1.5;
            if (kind === "cheap") parts[3] *= 4;
            if (kind === "busy") draw = 14 + 0.5 * rnd.bell();
        }
        const ms = Math.max(parts.reduce((a, b) => a + b, 0), draw + 0.5);
        parts[10] += ms - parts.reduce((a, b) => a + b, 0);
        const angle = (kind === "turned" ? Math.min(Math.max((t - 39000) / 1500, 0), 1) * 40 : away * 60) * Math.PI / 180;
        rows.push(line(t, id, "view", "altitude_m,radius_m,speed_m_s,width,height,cloud_here", 12, 60000, (kind === "turned" || kind === "back" || kind === "seen") && t > 39000 && t < 40500 ? 4 : 0.02, 3840, 2160, 0.4),
            line(t, id, "direction", "x,y,z,up_dot,sun_dot,weather_speed", Math.cos(angle), Math.sin(angle), 0, 0.1, 0.3, 1),
            line(t, id, "weather", "cover,low,rain,damp,warmth,ground", 0.95, 0.5, 0.8, 0.9, 0.4, 0.2));
        late.push({ due: id + 6, id, parts });
        t += ms;
        rows.push(line(t, id, "limits", "draw_ms,present_ms,stall_ms,between_ms,cap_fps,vsync", draw, ms - draw - 0.3, 0, 0.3, 0, 0),
            line(t, id, "frame", "interval_ms,render_hooks_ms,gen0,gen1,gen2", ms, 1.2, 5, 1, 0));
        while (late.length && late[0].due <= id) {
            const old = late.shift();
            old.parts.forEach((x, k) => rows.push(line(t, old.id, rowOf[k][0], rowOf[k][1], x)));
        }
    }
    rows.push(line(t, id, "end", "stop", 0));
    return rows;
}

module.exports = { plan, frameTest, watch, truth, drawTruth, trialList, share };
if (require.main === module) {
    const [what, kind, seed, out, schedule] = process.argv.slice(2);
    const fs = require("node:fs");
    if (what === "plan") console.log(JSON.stringify(plan()));
    else {
        const holds = schedule ? JSON.parse(fs.readFileSync(schedule, "utf8").replace(/^\uFEFF/, "")) : plan();
        fs.writeFileSync(out, (what === "watch" ? watch(kind, +seed) : frameTest(kind, +seed, holds)).join("\r\n") + "\r\n");
    }
}
