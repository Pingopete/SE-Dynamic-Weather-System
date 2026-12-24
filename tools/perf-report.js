// Usage: node tools/perf-report.js test-....tsv.gz [candidate.tsv.gz]
// Reads the data file of `/ws test` (its rows are explained at the head of PerfTrace.cs), and recordings made before there was that test (.tsv).
// The test writes its own report in plain words beside the file; this is the long one, pass by pass, and the only one that holds two files against each other.
// Read locally. No game, graphics device or third-party packages needed.
"use strict";

const header = "elapsed_ms\tframe\tthread\tkind\tname\ta\tb\tc\td\te\tf";
const numeric = value => value !== "" && Number.isFinite(+value) ? +value : NaN;
const safe = value => value.replace(/[\x00-\x1f\x7f-\x9f]/g, " ");
const count = n => Number.isSafeInteger(n) && n >= 0;
const mapPass = "GPU    the maps of the new cloud";

// The parts of a frame on the card, first to last: each begins where the one before it ends, so together they are the
// whole frame. FrameSums.cs (FrameLedger) has the same list, and tools/frame-test-check.ps1 holds the two against each other.
const ledgerNames = ["setup, before the world is drawn", "older objects and terrain", "newer objects", "decals",
    "foliage and what is hidden", "resolve before lighting", "moon and cloud shadow on the ground", "game lighting",
    "between lighting and sky", "our sky", "end of the frame"];
const ledgerOf = new Map([["stage setup and wait for geometry", 0], ["stage legacy geometry and materials", 1],
    ["stage instanced geometry and materials", 2], ["stage depth and decals", 3], ["stage foliage and occlusion", 4],
    ["stage resolve before lighting", 5], ["window lighting start to shadow start", 6], ["window shadow start to shadow end", 6],
    ["stage game lighting", 7], ["stage remaining resolve", 8], ["stage after resolve to sky", 8],
    ["window sky start to sky end", 9], ["window sky end to next frame", 10]]);
// The parts of the frame on the card in which each trial does its work: its saving is read there. `whole`: judged by the whole frame all the same.
// A file of `/ws test` says so itself, in its rows "trial". This list is for the recordings made before, by the trial's name.
const cardParts = new Map([["surface effects on objects", [1, 2]], ["surface effects on terrain", [1, 4]], ["lighting: sun colour by place", [7]],
    ["lighting: sky light by place", [7]], ["lighting: bounce light read", [7]], ["lighting: all of ours", [7]], ["bounce light refresh", [0, 10]],
    ["cloud drawing", [9]], ["cloud maps refresh", [9]], ["air grid", [9]], ["rain in the air", [9]], ["falling rain and snow", [9]],
    ["glass drops", [0, 10]], ["everything of ours", [1, 2, 3, 4, 5, 6, 7, 8, 9]]]);
const wholeTrials = new Set(["everything of ours"]);
const ledgerPart = (kind, name) => ledgerOf.has(kind + " " + name) ? ledgerOf.get(kind + " " + name) : -1;
const mean = values => { const known = values.filter(x => !Number.isNaN(x)); return known.length ? known.reduce((a, b) => a + b, 0) / known.length : NaN; };
const middle = values => values.length ? summary(values.slice()).p50 : NaN;

// What holds a frame up, in words (FrameSums.Limits). `waits`: how long the drawing thread stood waiting for the card;
// `between`: how long it stood between two frames for anything else; `every`: how far apart the game's updates are.
function limitedBy(ms, draw, waits, between, every, cap, vsync, held) {
    if (Number.isNaN(ms) || Number.isNaN(draw) || Number.isNaN(waits)) return "not known: the waits were not measured";
    const least = Math.max(0.5, 0.05 * ms);
    if (waits >= least && waits >= between) return vsync > 0 ? "the card, or the screen's refresh (VSync is on)" : "the card";
    if (between >= least)
        return cap > 0 && ms < 1000 / cap * 1.05 ? "the game's frame cap of " + cap.toFixed(0)
            : held && Math.abs(ms - every) < 0.1 * ms ? "the game thread: frames wait for its updates" : "a wait between frames that is neither the card nor drawing";
    return "the drawing thread";
}

// What holds a frame to an even pace while the drawing thread waits and the card has nothing to do (FrameSums.Cap).
function capName(ms, waits, between, cap, vsync) {
    return vsync > 0 ? "the screen's refresh (VSync is on)" : cap > 0 && between >= waits && ms < 1000 / cap * 1.05 ? "the game's frame cap of " + cap.toFixed(0)
        : "a frame cap outside the game (the graphics driver's), at about " + fps(ms) + " FPS";
}
// The game's own pace: how far apart its updates are and how long one takes. An update as long as a quarter of a second, or that long after the
// one before it, is a pause or a stall and no part of it (FrameSums.PauseMs).
const isPause = u => u.every >= 250 || u.busy >= 250;
function gamePace(updates) {
    const paced = updates.filter(u => !isPause(u));
    return { pauses: updates.length - paced.length, gameEvery: mean(paced.filter(u => u.every > 0).map(u => u.every)), gameBusy: mean(paced.filter(u => u.busy >= 0).map(u => u.busy)) };
}
// How much longer the card stood idle with a part off, from what the parts of the frame saved (FrameSums.Idle).
const idleOf = parts => Math.max(-parts[0], 0) + Math.max(-parts[parts.length - 1], 0);

function limitLine(l) {
    let line = "Held up by " + l.limit + ".";
    if (Number.isNaN(l.draw)) return line;
    line += " The drawing thread draws for " + l.draw.toFixed(1) + " ms a frame and waits " + (l.limit.startsWith("a frame cap") ? "" : "for the card ") + "for " + l.waits.toFixed(1) + ".";
    if (l.limit.startsWith("the card") && l.draw > 0) line += " With a card that took no time it could reach about " + (1000 / (l.draw + Math.max(l.between, 0))).toFixed(0) + " FPS.";
    if (!Number.isNaN(l.gameBusy)) line += " The game thread takes " + l.gameBusy.toFixed(1) + " ms of each " + l.gameEvery.toFixed(1) + (l.pauses > 0 ? ", with " + l.pauses + (l.pauses === 1 ? " pause" : " pauses") + " left out." : ".");
    return line;
}

// The sums of the second part of a test, as FrameSums.cs does them in the game (the reasons are there). `frames`: those
// the test said something of, each with its hold, its time and its parts.
function frameTest(frames, holdCount, refused, updates, capNow, vsyncNow, told = new Map()) {
    const cardOf = name => told.has(name) ? told.get(name).card : cardParts.get(name), isWhole = name => told.has(name) ? told.get(name).whole : wholeTrials.has(name);
    const last = 150, fewest = 8, hitchTimes = 1.75, leastTold = 0.3;
    const trials = (holdCount - 1) / 4;
    if (!Number.isInteger(trials) || trials < 1) return null;
    const holds = Array.from({ length: holdCount }, () => ({ frames: [], ms: NaN, draw: NaN, parts: ledgerNames.map(() => NaN) }));
    const part = (list, k) => mean(list.map(f => f.parts[k]));
    // The card's time in some parts of the frame together.
    const on = (hold, card) => card && card.length ? card.reduce((sum, k) => sum + hold.parts[k], 0) : NaN;
    // The noise of a sum: what it comes to with a full hold in the middle, the largest but a twentieth.
    const nullOf = of => {
        const nulls = [];
        for (let n = 2; n + 2 < holds.length; n += 2) {
            const off = of(holds[n]) - (of(holds[n - 2]) + of(holds[n + 2])) / 2;
            if (!Number.isNaN(off)) nulls.push(Math.abs(off));
        }
        return nulls.length >= 4 ? summary(nulls).p95 : NaN;
    };
    // Two trials of the same thing (or one) as one figure and how far it can be trusted.
    const both = (trial, noise) => {
        const known = trial.filter(x => !Number.isNaN(x));
        if (Number.isNaN(noise) || !known.length) return [NaN, NaN];
        return known.length === 2 ? [(known[0] + known[1]) / 2, Math.max(noise / Math.SQRT2, Math.abs(known[0] - known[1]) / 2)] : [known[0], noise];
    };
    for (const f of frames)
        if (f.offset >= f.first && f.offset < f.length - last && f.ms > 0 && f.phase < holdCount) holds[f.phase].frames.push(f);
    const out = { trials, holds: 0, hitches: 0, longKept: 0, rows: [], names: [] };
    const fullMeans = [], full = [];
    for (const hold of holds) {
        if (!hold.frames.length) continue;
        out.holds++;
        const most = middle(hold.frames.map(f => f.ms)) * hitchTimes, before = hold.frames.length;
        // (A few hitches go. Long frames that come again and again are the picture's own cost and stay.)
        const over = hold.frames.filter(f => f.ms > most).length;
        if (over <= Math.max(2, Math.floor(before / 20))) hold.frames = hold.frames.filter(f => !(f.ms > most));
        else out.longKept += over;
        out.hitches += before - hold.frames.length;
        if (hold.frames.length >= fewest) {
            hold.ms = mean(hold.frames.map(f => f.ms));
            hold.draw = mean(hold.frames.map(f => f.draw));
            hold.parts = ledgerNames.map((_, k) => part(hold.frames, k));
        }
        if (hold.frames[0].mode !== 0) continue;
        if (!Number.isNaN(hold.ms)) fullMeans.push(hold.ms);
        full.push(...hold.frames);
    }
    out.fullFrames = full.length;
    out.fullMs = mean(fullMeans);
    out.noise = nullOf(h => h.ms);
    out.drawNoise = nullOf(h => h.draw);
    out.ledger = ledgerNames.map((_, k) => part(full, k));
    const waitsOf = f => f.present + f.stall;
    out.draw = mean(full.map(f => f.draw));
    out.waits = mean(full.map(waitsOf));
    out.between = mean(full.map(f => f.between));
    out.paced = mean(full.map(f => Number.isNaN(f.draw + waitsOf(f) + f.between) ? NaN : f.ms));
    out.waitShare = mean(full.map(f => Number.isNaN(waitsOf(f)) ? NaN : waitsOf(f) > 0.5 ? 1 : 0));
    const fullIds = new Map(frames.filter(f => f.mode === 0).map(f => [f.id, f]));
    const mine = updates.filter(u => fullIds.has(u.id));
    Object.assign(out, gamePace(mine));
    const held = mine.some(u => u.held > 0.5 && !isPause(u));
    out.limit = limitedBy(out.fullMs, out.draw, out.waits, out.between, out.gameEvery, capNow, vsyncNow, held);
    out.weatherRan = full.some(f => f.clock > 0);
    const ours = new Map();
    let carded = 0;
    for (const f of full) {
        if (!f.passes) continue;
        carded++;
        for (const [name, ms] of f.passes) ours.set(name, (ours.get(name) || 0) + ms);
    }
    out.ours = [...ours].map(([name, sum]) => [name, sum / carded]).sort((x, y) => y[1] - x[1] || (x[0] < y[0] ? -1 : 1));

    // Why a trial and the full holds round it cannot be set against each other, or null.
    function wrong(group) {
        if (group.some(h => Number.isNaN(h.ms))) return "too few frames";
        let one = null, speed = 0, speeds = 0, rainLow = Infinity, rainHigh = -Infinity, coverLow = Infinity, coverHigh = -Infinity;
        for (const hold of group) for (const f of hold.frames) {
            if (f.direction) {
                if (!one) one = f;
                if (Math.hypot(...f.direction.map((x, i) => x - one.direction[i])) > 0.0175) return "the view turned";
                if (f.size !== undefined && one.size !== undefined && f.size !== one.size) return "the picture's size changed";
            }
            if (f.speed >= 0) { speed += f.speed; speeds++; }
            if (!Number.isNaN(f.rain)) { rainLow = Math.min(rainLow, f.rain); rainHigh = Math.max(rainHigh, f.rain); }
            if (!Number.isNaN(f.cover)) { coverLow = Math.min(coverLow, f.cover); coverHigh = Math.max(coverHigh, f.cover); }
        }
        if (!one) return "the view is not known";
        if (speeds > 0 && speed / speeds > 0.5) return "the camera moved";
        return rainHigh - rainLow > 0.05 || coverHigh - coverLow > 0.05 ? "the weather changed" : null;
    }

    for (let mode = 1; mode <= trials; mode++) {
        const first = 2 * mode - 1, second = 4 * trials - first;
        const row = { mode, name: (holds[first].frames[0] || holds[second].frames[0] || frames.find(f => f.mode === mode) || {}).name || "trial " + mode,
            good: 0, onCard: false, saved: NaN, first: NaN, second: NaN, noise: NaN, ms: NaN, waits: NaN, card: NaN, cardNoise: NaN, frame: NaN, frameNoise: NaN,
            draw: NaN, drawNoise: NaN, why: null, parts: ledgerNames.map(() => NaN) };
        const mine = cardOf(row.name), frame = [NaN, NaN], card = [NaN, NaN], draw = [NaN, NaN];
        let ms = 0, waits = 0;
        const parts = ledgerNames.map(() => 0), partsOf = ledgerNames.map(() => 0);
        [first, second].forEach((at, go) => {
            const [before, off, after] = [holds[at - 1], holds[at], holds[at + 1]];
            const why = wrong([before, off, after]);
            if (why) { row.why = row.why || why; return; }
            frame[go] = (before.ms + after.ms) / 2 - off.ms;
            card[go] = (on(before, mine) + on(after, mine)) / 2 - on(off, mine);
            draw[go] = (before.draw + after.draw) / 2 - off.draw;
            row.good++;
            ms += off.ms;
            waits += mean(off.frames.map(waitsOf));
            for (let k = 0; k < parts.length; k++) {
                const less = (before.parts[k] + after.parts[k]) / 2 - off.parts[k];
                if (Number.isNaN(less)) continue;
                parts[k] += less;
                partsOf[k]++;
            }
        });
        for (let k = 0; k < parts.length; k++) if (partsOf[k]) row.parts[k] = parts[k] / partsOf[k];
        if (refused.has(mode)) { row.why = "it could not be switched off here"; row.good = 0; }
        if (row.good) {
            [row.frame, row.frameNoise] = both(frame, out.noise);
            [row.card, row.cardNoise] = both(card, nullOf(h => on(h, mine)));
            [row.draw, row.drawNoise] = both(draw, out.drawNoise);
            // By the card's time in its own parts, if the card answered for them in every trial that counts; else by the whole frame.
            row.onCard = !isWhole(row.name) && !Number.isNaN(row.card) && Number.isNaN(card[0]) === Number.isNaN(frame[0]) && Number.isNaN(card[1]) === Number.isNaN(frame[1]);
            row.saved = row.onCard ? row.card : row.frame;
            row.noise = row.onCard ? row.cardNoise : row.frameNoise;
        }
        if (!row.good || Number.isNaN(row.noise)) {
            row.says = "invalid";
            row.why = row.why || "too few holds to know the noise";
            row.onCard = false;
            row.saved = row.noise = row.card = row.cardNoise = row.frame = row.frameNoise = row.draw = row.drawNoise = NaN;
        } else {
            [row.first, row.second] = row.onCard ? card : frame;
            row.ms = ms / row.good;
            row.waits = waits / row.good;
            row.says = Math.abs(row.saved) <= row.noise ? "none" : row.saved > 0 ? "saves" : "slower";
        }
        out.rows.push(row);
    }

    // Is it really the card (FrameSums.Finish)? Where a cap that the game does not know of holds the frame, what the parts save only leaves the card idle for longer.
    let saved = 0, idle = 0;
    for (const row of out.rows) {
        const card = cardOf(row.name) || [];
        if (row.onCard && !card.includes(0) && !card.includes(10) && row.card > Math.max(row.cardNoise, leastTold)) { saved += row.card; idle += idleOf(row.parts); }
    }
    if (out.limit.startsWith("the card") && saved > 0 && idle > 0.5 * saved) out.limit = capName(out.fullMs, out.waits, out.between, capNow, vsyncNow);
    else if (out.limit.startsWith("the card")) for (const row of out.rows) if (isWhole(row.name)) uncap(row);
    return out;

    // A trial judged by the whole frame whose frame came up against a cap: the time the card stood idle is time saved (FrameSums.Uncap).
    function uncap(row) {
        if (row.says === "invalid" || row.onCard) return;
        const trial = [row.first, row.second];
        let stoodAll = 0, between = 0, counted = 0, capped = 0;
        [2 * row.mode - 1, 4 * trials - 2 * row.mode + 1].forEach((at, go) => {
            if (Number.isNaN(trial[go])) return;
            const [before, off, after] = [holds[at - 1], holds[at], holds[at + 1]];
            const stood = idleOf(off.parts.map((x, k) => (before.parts[k] + after.parts[k]) / 2 - x)), least = Math.max(0.5, 0.05 * off.ms);
            const other = mean(off.frames.map(f => f.between));
            counted++;
            between += Number.isNaN(other) ? 0 : other;
            if (!(stood >= least) || !(mean(off.frames.map(waitsOf)) + other >= least)) return;
            trial[go] += stood;
            stoodAll += stood;
            capped++;
        });
        if (!capped) return;
        [row.saved, row.noise] = both(trial, out.noise);
        [row.first, row.second] = trial;
        row.idle = stoodAll / counted;
        row.reach = row.ms - row.idle;
        row.heldBy = capName(row.ms, row.waits, between / counted, capNow, vsyncNow);
        row.says = Math.abs(row.saved) <= row.noise ? "none" : row.saved > 0 ? "saves" : "slower";
    }
}

const dash = (x, digits = 2) => Number.isNaN(x) || x === undefined ? "-" : x.toFixed(digits);
const signed = x => Number.isNaN(x) || x === undefined ? "-" : (x > 0 && +x.toFixed(2) !== 0 ? "+" : "") + (+x.toFixed(2) === 0 ? "0.00" : x.toFixed(2));
const fps = ms => ms > 0 ? (1000 / ms).toFixed(0) : "-";

function ledgerLines(ledger, whole, old) {
    const lines = [];
    let sum = 0, oldSum = 0;
    ledger.forEach((ms, k) => {
        if (!Number.isNaN(ms)) sum += ms;
        if (old && !Number.isNaN(old[k])) oldSum += old[k];
        lines.push(dash(ms).padStart(8) + (Number.isNaN(ms) || !(whole > 0) ? "      " : (100 * ms / whole).toFixed(0).padStart(5) + "%") +
            (old ? dash(old[k]).padStart(9) + signed(ms - old[k]).padStart(9) : "") + "  " + ledgerNames[k]);
    });
    lines.push(dash(sum).padStart(8) + "      " + (old ? dash(oldSum).padStart(9) + signed(sum - oldSum).padStart(9) : "") + "  together. Not measured: " + dash(whole - sum) + " ms.");
    return lines;
}

function frameTestLines(t, end) {
    const out = ["", "FRAME TEST (" + (end ? end.reason : "no end row") + ")",
        "Full picture: " + dash(t.fullMs) + " ms a frame, " + fps(t.fullMs) + " FPS, from " + t.fullFrames + " settled frames. " +
            t.holds + " of " + (4 * t.trials + 1) + " holds seen, " + t.hitches + " hitches left out.",
        limitLine(t)];
    if (!Number.isNaN(t.waitShare))
        out.push("The drawing thread waited for the card for over half a millisecond in " + (100 * t.waitShare).toFixed(0) + "% of frames. Other waits between frames: " + dash(t.between) + " ms.");
    if (!Number.isNaN(t.paced)) {
        const made = t.draw + t.waits + t.between, last = t.rows[t.rows.length - 1];
        out.push("Check of that: drawing " + dash(t.draw) + " + waiting for the card " + dash(t.waits) + " + other waits " + dash(t.between) + " = " + dash(made) +
            " ms, and the frames themselves took " + dash(t.paced) + (Math.abs(made - t.paced) <= 0.3 ? "." : ". THESE DO NOT AGREE: do not trust what is said above of what holds the frame up.") +
            (last && !Number.isNaN(last.waits) ? " With everything of ours off the drawing thread still waited " + dash(last.waits) + " ms for the card." : ""));
    }
    if (t.weatherRan) out.push("The weather clock was running during the test.");
    out.push("", "WHERE THE FRAME GOES on the card, first to last (mean ms, full picture)", ...ledgerLines(t.ledger, t.fullMs),
        "", "WHAT EACH PART OF OURS COSTS (ms saved with it off, in two trials)",
        "   Saved     +/-   Trial 1   Trial 2  By     Frame     +/-  Frame ms     Waits   Drawing     +/-  Left out");
    const order = t.rows.slice().sort((x, y) => (Number.isNaN(y.saved) ? -Infinity : y.saved) - (Number.isNaN(x.saved) ? -Infinity : x.saved) || x.mode - y.mode);
    for (const row of order) {
        let line = signed(row.saved).padStart(8) + dash(row.noise).padStart(8) + signed(row.first).padStart(10) + signed(row.second).padStart(10) +
            (row.says === "invalid" ? "  -    " : row.onCard ? "  card " : row.heldBy ? "  uncap" : "  frame") + signed(row.frame).padStart(8) + dash(row.frameNoise).padStart(8) +
            dash(row.ms).padStart(10) + dash(row.waits).padStart(10) + signed(row.draw).padStart(10) + dash(row.drawNoise).padStart(8) + "  " + row.name;
        if (row.says === "none") line += ": no clear difference";
        else if (row.says === "invalid") line += ": not counted, " + row.why;
        else if (row.says === "slower") line += ": slower with it off";
        if (row.says !== "invalid" && row.good < 2) line += " (one trial only, " + row.why + ")";
        out.push(line);
        const from = row.parts.map((ms, k) => [k, ms]).filter(([, ms]) => Math.abs(ms) >= 0.05).sort((x, y) => Math.abs(y[1]) - Math.abs(x[1])).slice(0, 3);
        if (from.length) out.push(" ".repeat(101) + "from: " + from.map(([k, ms]) => ledgerNames[k] + " " + signed(ms)).join(", "));
        if (row.heldBy) out.push(" ".repeat(101) + "The frame only came down to " + row.ms.toFixed(1) + " ms: " + row.heldBy + " held it there, with the card idle for " + row.idle.toFixed(1) +
            " ms, which is counted as saved. Without the cap the card could draw about " + fps(row.reach) + " FPS.");
    }
    out.push("Saved, by card: the card's time in the parts of the frame the part's work is done in, which is steady from hold to hold. By frame: the whole frame's time. By uncap: that, and the time the card stood idle because a frame cap held the frame up.",
        "Frame: what the whole frame's time fell by, as a cross-check. It sways far more from hold to hold, so a small part does not show in it.",
        "Drawing: how much less the drawing thread worked with the part off. While the card holds the frame up this cannot show in the frame's time: the thread only waits the longer.",
        "Waits: how long the drawing thread still waited for the card with the part off. Near nought, something else holds the frame up by then and the card gained more than is shown.",
        "Noise: the same sum with nothing left out comes to at most " + dash(t.noise) + " ms for the whole frame and " + dash(t.drawNoise) +
            " for the drawing thread, nineteen times in twenty; each part's +/- is from the same sum over its own parts of the frame. A saving within its +/- is no clear difference.");
    if (t.limit !== "the card" && !t.limit.startsWith("not known"))
        out.push("The frame is not held up by the card alone here, so time saved on the card does not shorten it: read the savings as time on the card, not as frame rate.");
    out.push("The parts overlap, so they do not add up.");
    if (t.ours.length) {
        out.push("", "OUR OWN PASSES ON THE CARD (mean ms a frame, full picture; inside the parts above)");
        for (const [name, ms] of t.ours) out.push(ms.toFixed(3).padStart(9) + "  " + name);
    }
    return out;
}

// Two frame tests, part by part: what each saved before and now. A change no larger than the two +/- together is not called one.
function frameTestChange(now, old) {
    const out = ["", "FRAME TESTS COMPARED (candidate less reference)",
        "Full picture: " + dash(old.fullMs) + " to " + dash(now.fullMs) + " ms a frame (" + signed(now.fullMs - old.fullMs) + "), " + fps(old.fullMs) + " to " + fps(now.fullMs) + " FPS.",
        "Reference: " + limitLine(old), "Candidate: " + limitLine(now),
        "", "WHERE THE FRAME GOES (mean ms, full picture)", "     Now          Reference   Change  Part", ...ledgerLines(now.ledger, now.fullMs, old.ledger),
        "", "WHAT EACH PART OF OURS COSTS", "Ref saved     +/- Now saved     +/-    Change  Left out"];
    for (const row of now.rows) {
        const ref = old.rows.find(r => r.name === row.name);
        if (!ref) { out.push(" ".repeat(18) + signed(row.saved).padStart(9) + dash(row.noise).padStart(8) + "         -  " + row.name + ": not in the reference"); continue; }
        const change = row.saved - ref.saved, both = Math.hypot(row.noise, ref.noise);
        out.push(signed(ref.saved).padStart(9) + dash(ref.noise).padStart(8) + signed(row.saved).padStart(10) + dash(row.noise).padStart(8) + signed(change).padStart(10) + "  " + row.name +
            (Number.isNaN(change) ? ": not counted in " + (row.says === "invalid" ? "the candidate (" + row.why + ")" : "the reference (" + ref.why + ")")
                : Math.abs(change) <= both ? ": no clear difference" : change < 0 ? ": costs less now" : ": costs more now"));
    }
    for (const ref of old.rows) if (!now.rows.some(r => r.name === ref.name)) out.push("No candidate trial for " + ref.name);
    return out;
}

function section(label, occurrence) {
    return {
        label, occurrence, n: 0, hitches: 0, gcHitches: 0, gcSamples: 0, gc: [0, 0, 0],
        gpu: new Set(), missing: new Set(), missingEvents: 0, gaps: new Map(), cuts: new Set(), limits: new Set(), maps: new Map(),
        reused: new Set(), flat: new Set(), reusedL0: new Set(), preparedL0: new Set(), completedL0: new Set(),
        samples: new Map(), config: new Set(), timings: new Map(), slowest: new Map()
    };
}

function sample(group, label, value) {
    if (!Number.isFinite(value)) return;
    let values = group.samples.get(label);
    if (!values) group.samples.set(label, values = []);
    values.push(value);
}

function summary(values) {
    values.sort((a, b) => a - b);
    const n = values.length, middle = n >> 1;
    return { n, sum: values.reduce((a, b) => a + b, 0),
        p50: n % 2 ? values[middle] : (values[middle - 1] + values[middle]) / 2,
        p95: values[Math.ceil(n * 0.95) - 1], max: values[n - 1] };
}

// Pass one indexes completed frames. Marks can arrive before or after the frame row.
// Exclude the boundary frame, since it may contain work from both sides of a mark.
async function analyse(read) {
    const frames = new Map(), marks = [], groups = [], seen = new Map();
    const material = new Map();
    const shots = new Map(), pixelErrors = new Set();
    const tests = new Map(), refused = new Set(), updates = [], told = new Map();
    let testHolds = 0, cap = NaN, vsync = 0;
    const result = { groups, end: null, bad: 0, start: false, unpaired: 0 };
    let lines = 0;
    await read(line => {
        if (!lines++) {
            if (line.replace(/^\uFEFF/, "") !== header) throw Error("Unexpected flight TSV header");
            return;
        }
        const row = line.split("\t"), id = numeric(row[1]), kind = row[3];
        if (row.length !== 11 || !count(id) || !kind) { result.bad++; return; }
        const a = numeric(row[5]);
        if (kind === "start") result.start = true;
        if (kind === "pixel_error") pixelErrors.add(safe(row[4]));
        if (kind === "pixel_capture") {
            if (shots.has(id)) shots.get(id).invalid = true;
            else shots.set(id, {size:[a,numeric(row[6])],bins:new Map()});
        }
        if (kind === "end" && count(a)) result.end = { reason: safe(row[4]), dropped: a };
        if (kind === "mark" || kind === "part") marks.push({ id, name: safe(row[4]) });      // (a part of `/ws test` is a section of its own)
        if (kind === "material" && count(a) && a <= 32) {
            const mode = numeric(row[6]), offset = numeric(row[7]);
            const expected = a % 2 === 0 ? 0 : a < 16 ? (a + 1) / 2 : (33 - a) / 2;
            if (mode !== expected || !Number.isFinite(offset) || material.has(id)) result.bad++;
            // Discard both sides of a transition and the final readback tail.
            else if (offset >= 350 && offset < 1600)
                material.set(id, { phase: a, mode, name: safe(row[4]), pass: new Map() });
        }
        if (kind === "trial") {
            const at = row[4].split("|"), card = numeric(at[2]);
            if (at.length >= 5 && count(card)) told.set(safe(at[0]), { card: ledgerNames.map((_, k) => k).filter(k => card & 1 << k), whole: numeric(row[6]) > 0 });
        }
        if (kind === "frame_test") {
            const [mode, offset, first, length, holds] = row.slice(6, 11).map(numeric);
            if (!count(a) || !count(mode) || !Number.isFinite(offset) || !(first >= 0) || !(length > 0) || !count(holds) || a >= holds ||
                (testHolds && holds !== testHolds) || tests.has(id)) result.bad++;
            else {
                tests.set(id, { id, phase: a, mode, name: safe(row[4]), offset, first, length, ms: NaN, draw: NaN, present: NaN, stall: NaN,
                    between: NaN, speed: NaN, clock: NaN, rain: NaN, cover: NaN, parts: ledgerNames.map(() => NaN) });
                testHolds = holds;
            }
        }
        if (kind === "watch") result.watch = { part: safe(row[4]), was: a, is: numeric(row[6]), frameWas: numeric(row[7]),
            frameIs: numeric(row[8]), turned: numeric(row[9]), moved: numeric(row[10]) };
        if (kind !== "frame") return;
        if (!(a > 0) || frames.has(id)) { result.bad++; return; }
        frames.set(id, { ms: a, hooks: numeric(row[6]), gc: row.slice(7, 10).map(numeric) });
    });
    if (!frames.size) throw Error("No complete frame intervals found");
    marks.sort((a, b) => a.id - b.id);
    function open(name) {
        const nth = (seen.get(name) || 0) + 1;
        seen.set(name, nth);
        const group = section(name, nth);
        groups.push(group);
        return group;
    }
    let group = open(null), m = 0, previousId = -2, previous;
    for (const id of [...frames.keys()].sort((a, b) => a - b)) {
        while (m < marks.length && marks[m].id < id) group = open(marks[m++].name);
        if (m < marks.length && marks[m].id === id) { frames.delete(id); continue; }
        const f = frames.get(id);
        if (material.has(id)) material.get(id).ms = f.ms;
        if (tests.has(id)) tests.get(id).ms = f.ms;
        group.n++;
        sample(group, "Frame  interval", f.ms);
        sample(group, "CPU    render hooks", f.hooks);
        const slow = f.ms >= 1000 / 30;
        if (slow) group.hitches++;
        let gc;
        if (previousId === id - 1 && previous.group === group &&
            f.gc.every((v, i) => count(v) && count(previous.gc[i]) && v >= previous.gc[i])) {
            group.gcSamples++;
            let changed = false;
            for (let k = 0; k < 3; k++) {
                const diff = f.gc[k] - previous.gc[k];
                group.gc[k] += diff;
                if (diff) changed = true;
            }
            gc = changed;
            if (slow && changed) group.gcHitches++;
        }
        const worst = group.slowest;
        if (worst.size < 3 || f.ms > Math.min(...Array.from(worst.values(), v => v.ms))) {
            worst.set(id, { id, ms: f.ms, hooks: f.hooks, gc });
            if (worst.size > 3) {
                let best;
                for (const frame of worst.values()) if (!best || frame.ms < best.ms) best = frame;
                worst.delete(best.id);
            }
        }
        previousId = id;
        previous = { group, gc: f.gc };
        frames.set(id, group);
    }
    // Pass two uses source frame IDs, never the order in which queries returned.
    // Keep CPU calls separate. Only like-named GPU spans are combined per frame.
    await read(line => {
        const row = line.split("\t");
        if (row.length !== 11) return;
        const id = numeric(row[1]), kind = row[3], g = frames.get(id);
        if (!g) {
            if (kind === "gpu" || kind === "detail" || kind === "window" || kind === "stage" || kind === "pass") result.unpaired++;
            return;
        }
        const a = numeric(row[5]), b = numeric(row[6]), c = numeric(row[7]);
        const test = material.get(id);
        const shot = shots.get(id);
        const trial = tests.get(id);
        if (trial) {
            const part = kind === "stage" || kind === "window" ? ledgerPart(kind, row[4]) : -1;
            if (part >= 0 && a >= 0) trial.parts[part] = (Number.isNaN(trial.parts[part]) ? 0 : trial.parts[part]) + a;
            if (kind === "limits") { trial.draw = a; trial.present = b; trial.stall = c; trial.between = numeric(row[8]); cap = numeric(row[9]); vsync = numeric(row[10]); }
            if (kind === "game") updates.push({ id, every: a, busy: b, held: numeric(row[8]) });
            if (kind === "gpu" && a >= 0 && trial.mode === 0) (trial.passes || (trial.passes = [])).push([safe(row[4]), a]);
            if (kind === "view") { trial.speed = c; trial.size = row[8] + "x" + row[9]; }
            if (kind === "direction") { trial.direction = [a, b, c]; trial.clock = numeric(row[10]); }
            if (kind === "weather") { trial.cover = a; trial.rain = c; }
            if (kind === "frame_refused" && trial.mode > 0) refused.add(trial.mode);
        }
        if (shot) {
            if (kind === "rain_faces" && a === 1 && count(b) && count(c) && c > 0) shot.map = b + "/" + c;
            if (kind === "pixel_result") {
                if (shot.result) shot.invalid = true;
                shot.result = [a,b,c,numeric(row[8])];
            }
            if (kind === "pixel_bins") {
                const key = row[4]+"/"+a, reason = a & 15;
                if (!["legacy","instanced"].includes(row[4]) || !count(a) || a >= 48 ||
                    !reason || reason > 14 || (a >= 16 && (reason < 4 || reason === 14)) ||
                    !count(b) || !b || shot.bins.has(key)) shot.invalid = true;
                else shot.bins.set(key,b);
            }
        }
        if (test) {
            if (kind === "missing") test.missing = true;
            if (kind === "rain_cache") test.cache = { count:a, mask:b, strength:numeric(row[10]) };
            if (kind === "rain_faces") test.faces = { active:a, grid:b, pages:c };
            if (kind === "rain_directions") test.projection = { active:a, layout:b, grids:c,
                mobile:numeric(row[8]), pending:numeric(row[9]), jobs:numeric(row[10]) };
            if (kind === "gpu" && row[4] === "rain projection" && a >= 0) test.build = a;
            if (kind === "gpu" && row[4] === "block rain map" && a >= 0) test.build = a;
            if (kind === "stage" && a >= 0 && (row[4] === "instanced geometry and materials" || row[4] === "legacy geometry and materials"))
                test.pass.set(row[4], a);
            if (kind === "pass" && a >= 0) test.pass.set(row[4], (test.pass.get(row[4]) || 0) + a);
            if (kind === "direction") { test.direction = [a,b,c]; test.speed = numeric(row[10]); }
            if (kind === "view") { test.motion = c; test.size = row[8] + "x" + row[9]; }
            if (kind === "weather") test.rain = c;
        }
        const spike = g.slowest.get(id);
        switch (kind) {
            case "gpu":
            case "stage":
            case "pass":
            case "window":
            case "detail": {
                if (!(a >= 0)) { result.bad++; g.missing.add(id); break; }
                const key = (kind === "gpu" ? "GPU    " : kind === "window" ? "Window " : kind === "stage" ? "Stage  " : kind === "pass" ? "Pass   " : "Part   ") + safe(row[4]);
                let spans = g.timings.get(key);
                if (!spans) g.timings.set(key, spans = new Map());
                spans.set(id, (spans.get(id) || 0) + a);
                if (kind === "gpu") g.gpu.add(id);
                break;
            }
            case "rain_directions":
                sample(g, "Count  rain: projected grids", a === 1 ? c : 0);
                sample(g, "Count  rain: pending or surveying", numeric(row[9]));
                sample(g, "Count  rain: maps rebuilt", numeric(row[10]));
                break;
            case "rain_shape":
                sample(g, "Call   grid shape worker", b);
                sample(g, "Count  shape capture slices", c);
                break;
            case "rain_slice":
                sample(g, "Call   rain survey game thread per tick", a);
                break;
            case "rain_survey":
                sample(g, "Call   rain survey total on game thread", c);
                break;
            case "dome_cache":
                sample(g, "Count  reused dome layers", (b >>> 0).toString(2).split("1").length - 1);
                break;
            case "drop_upload": {
                const who = numeric(row[10]) === 1 ? "glass" : "visor";
                const tag = "Call   " + who + " " + safe(row[4]) + " buffer ";
                sample(g, tag + "map", a);
                sample(g, tag + "copy", b);
                sample(g, tag + "unmap", c);
                break;
            }
            case "drop_start": {
                const reason = ["unknown", "new or back in range", "dried while hidden", "large move", "refill after motion"][a];
                sample(g, "Count  " + safe(row[4]) + " starts: " + reason, 1);
                break;
            }
            case "drop_contacts":
                if (b > 0 && c >= b)
                    sample(g, "Call   " + safe(row[4]) + " estimated contacts within moving work", a * c / b);
                break;
            case "drop_batch":
                sample(g, "Call   " + safe(row[4]) + " simulation wall time", a);
                sample(g, "Count  " + safe(row[4]) + " parallel batches", b);
                break;
            case "drop_view":
                sample(g, "Count  glass: maps in view", b);
                sample(g, "Count  glass: maps paused", c);
                sample(g, "Count  glass: maps resumed", numeric(row[8]));
                sample(g, "Count  glass: stale on return", numeric(row[9]));
                break;
            case "drop_maps":
            case "drop_cpu": {
                const counts = kind === "drop_maps";
                const fields = counts ? ["wanted maps", "stepped maps", "starts", "drops", "moving drops", "instances"]
                    : ["moving and contacts", "sitting and releases", "seeding", "arrivals", "packing and edge copies"];
                const prefix = (counts ? "Count  " : "Call   ") + safe(row[4]) + " water: ";
                fields.forEach((field, i) => sample(g, prefix + field, numeric(row[5 + i])));
                break;
            }
            case "limits":
                sample(g, "Limit  drawing thread at work", a);
                sample(g, "Limit  drawing thread waiting for the card", b + c);
                sample(g, "Limit  drawing thread waiting between frames", numeric(row[8]));
                g.cap = numeric(row[9]);
                g.vsync = numeric(row[10]);
                break;
            case "game":
                (g.updates || (g.updates = [])).push({ every: a, busy: b });
                if (a > 0) sample(g, "Game   update interval", a);
                if (b >= 0) sample(g, "Game   update at work", b);
                if (c >= 0) sample(g, "Game   workers", c);
                if (numeric(row[8]) > 0.5) g.held = true;
                break;
            case "cpu":
            case "update":
                if (a >= 0) {
                    sample(g, (kind === "cpu" ? "Call   " : "Update ") + safe(row[4]), a);
                    if (spike && kind === "cpu" && (!spike.call || a > spike.call.ms))
                        spike.call = { name: safe(row[4]), ms: a };
                } else result.bad++;
                break;
            case "planner":
                sample(g, "Plan   walk", a);
                sample(g, "Plan   choose", b);
                sample(g, "Plan   records", c);
                sample(g, "Count  nodes visited", numeric(row[9]));
                break;
            case "cut": g.cuts.add(id); break;
            case "node_limit": g.limits.add(id); break;
            case "missing": {
                g.missingEvents++;
                g.missing.add(id);
                // One unavailable timestamp can invalidate several adjacent spans.
                const name = safe(row[4]);
                if (!g.gaps.has(name)) g.gaps.set(name, new Set());
                g.gaps.get(name).add(id);
                break;
            }
            case "ray_list":
                sample(g, "Count  peak batch requests", b);
                sample(g, "Count  discarded ray requests", c);
                if (spike && c > 0) spike.discarded = (spike.discarded || 0) + c;
                break;
            case "sky_history": {
                const change = numeric(row[9]), ms = numeric(row[10]);
                if (![-1, 0, 1].includes(change) || !(ms >= 0)) { result.bad++; break; }
                if (change) sample(g, change > 0 ? "Call   create classic history" : "Call   release classic history", ms);
                if (a > 0) sample(g, "Count  classic walks in field views", numeric(row[8]));
                if (b && !c && a === 0) sample(g, "Count  near renderer fallbacks", 1);
                break;
            }
            case "light_schedule":
                sample(g, "Count  light budget", b);
                sample(g, "Count  light budget repaid", c);
                sample(g, "Count  light budget deferred", numeric(row[8]));
                sample(g, "Count  light work spent", numeric(row[9]));
                sample(g, "Count  light queries remaining", numeric(row[10]));
                break;
            case "map_schedule":
                if (c === 1) sample(g, "Count  abandoned first halves", 1);
                break;
            case "maps":
                if (count(a) && a > 0) {
                    g.maps.set(id, (g.maps.get(id) || 0) | a);
                    g.reused.delete(id);
                } else if (a === 0 && !g.maps.has(id)) g.reused.add(id);
                sample(g, "Count  domes", b);
                break;
            case "map_policy": {
                const age = numeric(row[8]), part = row[9] === "" ? 0 : numeric(row[9]);
                if (!(a >= 0.25 && a <= 2) || ![0, 1].includes(b) || ![0, 1].includes(c) || !(age >= 0) || ![0, 1, 2].includes(part)) {
                    result.bad++;
                    break;
                }
                g.flat.add(a + "x" + (b ? " (fade off)" : ""));
                if (c) g.reusedL0.add(id);
                if (part === 1) g.preparedL0.add(id);
                if (part === 2) g.completedL0.add(id);
                sample(g, "s      L0 weather age", age);
                break;
            }
            case "view":
                if (spike) spike.alt = a;
                sample(g, "Metres altitude", a);
                if (c >= 0) sample(g, "m/s    speed", c);
                g.config.add(safe(row[8] + "x" + row[9]));
                break;
            case "direction":
                if (spike) spike.up = numeric(row[8]);
                break;
            case "shadow":
                g.config.add("shadow " + a + "x" + b + ", volume used " + c + ", sharp requested " + numeric(row[8]));
                break;
            case "drawing":
                g.config.add("scale " + a + ", reach " + b + ", fixed km " + c +
                    ", split " + numeric(row[8]) + ", debug " + numeric(row[9]) + ", air width " + numeric(row[10]));
                break;
            case "settings":
                g.config.add("detail " + a + ", edges " + b + ", sky looks " + c +
                    ", fill " + numeric(row[8]) + ", lattice " + numeric(row[9]) + ", air sheets " + numeric(row[10]));
                break;
            case "memory":
                if (a >= 0) sample(g, "MiB    plugin GPU memory", a / 1048576);
                break;
            case "card_memory":
                // (Windows' own count: what the game draws with and has to fetch from the PC's memory, and how full the whole card is.)
                if (a >= 0) {
                    sample(g, "MiB    pushed out of the card", a / 1048576);
                    sample(g, "MiB    held by the whole card", numeric(row[8]) / 1048576);
                }
                break;
        }
    });
    result.groups = groups.filter(g => g.n);
    if (!result.groups.length) throw Error("All frames fall on mark boundaries");
    for (const g of result.groups) {
        // Where the frame goes: each part's mean over the frames the card answered for it.
        const parts = ledgerNames.map(() => new Map());
        for (const [name, byFrame] of g.timings) {
            const part = name.startsWith("Stage  ") ? ledgerPart("stage", name.slice(7)) : name.startsWith("Window ") ? ledgerPart("window", name.slice(7)) : -1;
            if (part >= 0) for (const [id, ms] of byFrame) parts[part].set(id, (parts[part].get(id) || 0) + ms);
        }
        g.ledger = parts.map(byFrame => mean([...byFrame.values()]));
        for (const [name, byFrame] of g.timings) {
            g.samples.set(name, Array.from(byFrame.values()));
            if (name === mapPass) {
                for (const [id, ms] of byFrame) {
                    const mask = g.maps.get(id);
                    if (!mask) continue;
                    // A timing spanning several levels belongs to the combination once.
                    const levels = [];
                    for (let bit = 0; bit < 32; bit++) if (mask & (1 << bit)) levels.push(bit);
                    sample(g, "Map    refresh " + levels.join("+"), ms);
                }
            }
            if (name.startsWith("GPU ")) for (const spike of g.slowest.values()) {
                const ms = byFrame.get(spike.id);
                if (ms !== undefined && (!spike.gpu || ms > spike.gpu.ms))
                    spike.gpu = { name: name.slice(7), ms };
            }
        }
        g.timings.clear();
        for (const [name, values] of g.samples) g.samples.set(name, summary(values));
        const of = name => g.samples.has(name) ? g.samples.get(name).sum / g.samples.get(name).n : NaN;
        g.pace = { draw: of("Limit  drawing thread at work"), waits: of("Limit  drawing thread waiting for the card"),
            between: of("Limit  drawing thread waiting between frames"), ...gamePace(g.updates || []) };
        g.frameMs = of("Frame  interval");
        g.pace.limit = limitedBy(g.frameMs, g.pace.draw, g.pace.waits, g.pace.between, g.pace.gameEvery, g.cap, g.vsync, !!g.held);
    }
    if (tests.size) result.frameTest = frameTest([...tests.values()], testHolds, refused, updates, cap, vsync, told);
    if (material.size) result.materials = compareMaterials([...material.values()]);
    if (shots.size || pixelErrors.size || result.end?.reason === "pixels complete")
        result.pixels = rainPixels(shots,pixelErrors);
    return result;
}

// Count only complete, matched snapshots. Timers are independent of these
// counts, and deferred results can arrive after several newer frames.
function rainPixels(shots, errors) {
    const labels = ["", "No wetness query", "Exposure skipped", "No grid / inactive fall", "Beyond 150 m",
        "Other grid", "Outside grid", "Normal or facing", "Recessed / off plane", "No page", "Cell seam",
        "Invalid tap", "Wet/dry edge", "Large exposure jump", "Map hit"];
    const tally = { legacy: Array(64).fill(0), instanced: Array(64).fill(0) };
    let used = 0, overlap = 0, area = 0;
    const layouts = new Set();
    for (const s of shots.values()) {
        if (!s.size || !s.result || !s.map || s.invalid) continue;
        const [w,h] = s.size, [empty,covered,left,right] = s.result;
        if (![w,h,empty,covered,left,right].every(count) || !w || !h || !left || !right) continue;
        let total = empty, instances = 0;
        for (const [key,n] of s.bins) {
            total += n;
            if (key.startsWith("instanced")) instances += n;
        }
        if (total !== w*h || covered > instances || total === empty) continue;
        used++;
        overlap += covered;
        area += w*h;
        layouts.add(s.map + "/" + w + "x" + h);
        for (const [key,n] of s.bins) {
            const [pass,code] = key.split("/");
            tally[pass][code] += n;
        }
    }
    const lines = ["Rain map pixel diagnostic. " + used + " of " + shots.size + " snapshots usable. Ignore FPS during capture."];
    if (errors.size) lines.push("Warning - " + [...errors].join(", "));
    if (!used) return [...lines, "No valid masks. Check for a loaded shader, a stationary grid and active rain. No hit rate available."];
    if (used < shots.size || used < 12) lines.push("Warning - partial capture. Only complete, matched snapshots counted.");
    if (layouts.size !== 1) lines.push("Warning - grid, page count or resolution changed between snapshots.");
    const pct = (n,d) => d ? (100*n/d).toFixed(2) + "%" : "n/a";
    lines.push("Mean pixels per snapshot. Instanced draws covered " + Math.round(overlap/used) + " tagged legacy pixels, excluded from legacy.");
    for (const [pass,bins] of Object.entries(tally)) {
        const byReason = labels.map((_,i) => bins[i]+bins[i+16]+bins[i+32]);
        const sum = a => a.reduce((n,v) => n+v,0);
        const mapped = byReason[14], near = sum(byReason.slice(5)), known = near + byReason[4];
        const walking = sum(bins.slice(16)), extra = sum(bins.slice(32));
        lines.push(pass + "    " + Math.round(sum(byReason)/used) + " tagged (" + pct(sum(byReason),area) + " of view), " +
            Math.round(known/used) + " known receivers, " + Math.round(near/used) + " near");
        lines.push("  Hit rate " + pct(mapped,near) + " of near lookups, " + pct(mapped,known) + " of all known receivers");
        lines.push("  " + Math.round(walking/used) + " pixels traced at least one ray, " + Math.round(extra/used) + " reached nine");
        if (!known) lines.push("  No known receivers. Check pass coverage before drawing conclusions.");
        lines.push("  Reason                       pixels   % near   traced     nine");
        for (let i=1; i<labels.length; i++) {
            if (!byReason[i]) continue;
            const avg = n => String(Math.round(n/used)).padStart(9);
            lines.push("  " + labels[i].padEnd(26) + avg(byReason[i]) + (i>=5 ? pct(byReason[i],near) : "-").padStart(9)
                + avg(bins[i+16]+bins[i+32]) + avg(bins[i+32]));
        }
    }
    lines.push("Near includes other grids and rejected lookups. Counts describe tagged surfaces after depth tests, not GPU time.");
    return lines;
}

// Delayed timestamps have already been joined by source frame. Use the two
// adjacent control holds, not a time-weighted average biased toward faster modes.
function compareMaterials(rows) {
    const holds = Array.from({length:33}, () => []);
    const output = ["Material comparison in ms. Each row is full minus bypass. Positive means the bypass was faster.",
        "Columns overlap. Each pair of trials runs in opposite order. Dashes mean insufficient samples."];
    const valid = rows.filter(f => f.ms && !f.missing);
    for (const f of valid) holds[f.phase].push(f);
    const axis = valid.find(f => f.direction)?.direction;
    const rain = valid.map(f => f.rain).filter(Number.isFinite);
    if (!axis || valid.some(f => !f.direction?.every(Number.isFinite) || Math.hypot(...f.direction.map((x,i) => x-axis[i])) > 0.0175 ||
            !(f.motion >= 0 && f.motion < 0.5) || !f.size || f.size !== valid[0].size))
        output.push("Warning - camera movement, resolution change or missing view data. Repeat with a fixed camera.");
    if (valid.some(f => f.speed !== 0) || rain.length !== valid.length || Math.max(...rain)-Math.min(...rain) > 0.01)
        output.push("Warning - weather may have changed. Check rain and the weather clock.");
    const projected = rows.some(f => f.name === "wind projection" || f.name === "trace reference");
    if (projected || rows.some(f => f.name === "surface map" || f.name === "pixel reference")) {
        output.splice(0, 2, projected ?
            "Wind projection comparison in ms. Positive savings favour the projection. Frame time includes map generation." :
            "Block wetness comparison in ms. Positive savings favour surface maps. Frame time includes map generation.");
        const usable = f => projected ?
            f.projection?.grids > 0 && Number.isFinite(f.projection.layout) && f.projection.pending === 0 &&
                f.projection.active === (f.mode ? 1 : 0) && count(f.projection.jobs) &&
                (!f.projection.jobs || Number.isFinite(f.build)) :
            f.faces?.pages > 0 && f.faces.active === (f.mode ? 1 : 0) && (!f.mode || Number.isFinite(f.build));
        const trials = valid.filter(f => f.mode);
        const active = trials.filter(usable);
        output.push("Map active and timed on " + active.length + " of " + trials.length + " settled trial frames.");
        if (projected && active.length) {
            const cold = active.filter(f => f.projection.jobs);
            output.push("Depth map reused on " + (active.length-cold.length) + " trial frames, rebuilt on " + cold.length +
                ". Peak mobile grid count " + Math.max(...active.map(f => f.projection.mobile)) + ".");
            if (cold.length) output.push("Median GPU cost on refresh frames " + summary(cold.map(f=>f.build)).p50.toFixed(3) + " ms.");
        }
        if (!active.length || active.length !== trials.length)
            output.push("Warning - inactive or untimed trials excluded. Check nearby stationary grids and shader readiness.");
        const med = values => values.length ? summary(values).p50 : NaN;
        const phases = holds.map(hold => {
            const complete = hold.filter(usable);
            const layouts = new Set(complete.map(f => projected ? f.projection.layout + "/" + f.projection.grids + "/" +
                f.projection.mobile : f.faces.grid + "/" + f.faces.pages));
            if (complete.length < 8 || layouts.size !== 1) return null;
            const geometry = complete.map(f => f.pass.get("instanced geometry and materials") +
                f.pass.get("legacy geometry and materials")).filter(Number.isFinite);
            return { layout:[...layouts][0], frame:med(complete.map(f => f.ms)),
                geometry:geometry.length >= 8 ? med(geometry) : NaN,
                build:med(complete.map(f => f.build ?? 0)) };
        });
        const pairs = [];
        for (let i = 1; i < 32; i += 2) {
            const [a,b,c] = phases.slice(i-1,i+2);
            if (!a || !b || !c || a.layout !== b.layout || b.layout !== c.layout) continue;
            const frame = (a.frame + c.frame) / 2;
            pairs.push([frame,b.frame,frame-b.frame,(a.geometry+c.geometry)/2-b.geometry,b.build]);
        }
        output.push(pairs.length + " of 16 trials with matching " + (projected ? "grid layouts" : "grid slots and page counts") +
            " in adjacent reference holds.");
        if (!pairs.length) return output.concat("Insufficient paired data.");
        const field = n => Number.isFinite(n) ? n.toFixed(3) : "-";
        const m = k => field(med(pairs.map(p => p[k]).filter(Number.isFinite)));
        output.push("Median frame    pixel " + m(0) + (projected ? "    projection " : "    surface ") + m(1) + "    paired saving " + m(2),
            "Median geometry saving " + m(3) + "    map generation cost " + m(4),
            projected ? "Frames with pending repairs or missing projection timings are excluded." :
            "Map readiness counts builds. Unsupported surfaces still use pixel traces.");
        return output;
    }
    const shelter = rows.some(f => f.cache || f.name === "previous cache");
    if (shelter) {
        output[0] = "Rain shelter comparison in ms. Full minus trial. Negative values for previous cache or uncached mean the new cache helped.";
        const ready = valid.filter(f => f.cache && f.cache.count > 0 && f.cache.strength > 0 &&
            f.cache.mask === (1 << f.cache.count) - 1).length;
        output.push("All tracked grids cached with shelter active on " + ready + " of " + valid.length + " settled frames.");
        if (ready < valid.length || !ready) output.push("Warning - cache readiness or active shelter could not be confirmed throughout.");
        for (const f of valid) {
            const geometry = f.pass.get("instanced geometry and materials") + f.pass.get("legacy geometry and materials");
            if (Number.isFinite(geometry)) f.pass.set("geometry", geometry);
        }
    }
    const columns = ["frame", "instance surfaces", "legacy surfaces", "instance depth", "legacy depth", "transparency"];
    if (shelter) columns.push("geometry");
    const medians = holds.map(hold => columns.map(key => {
        const sample = hold.map(f => key === "frame" ? f.ms : f.pass.get(key)).filter(Number.isFinite);
        return sample.length >= 8 ? summary(sample).p50 : NaN;
    }));
    const field = x => (Number.isFinite(x) ? x.toFixed(3) : "-").padStart(10);
    const line = (name, values) => name.padEnd(31) + values.map(field).join("");
    output.push("Included " + valid.length + " settled frames. Excluded " + (rows.length-valid.length) + " with gaps.",
        "Bypass / trial".padEnd(31) + ["Frame","Instances","Legacy","I. depth","L. depth","Transp."].concat(shelter ? ["Geometry"] : []).map(x=>x.padStart(10)).join(""));
    const full = medians.filter((_,i) => i%2 === 0);
    output.push(line("Full (median of full holds)", columns.map((_,k) => {
        const values = full.map(m => m[k]).filter(Number.isFinite);
        return values.length ? summary(values).p50 : NaN;
    })));
    output.push(line("Typical full-to-full change", columns.map((_,k) => {
        const changes = full.slice(1).map((m,i) => Math.abs(m[k] - full[i][k])).filter(Number.isFinite);
        return changes.length ? summary(changes).p50 : NaN;
    })));
    const delta = i => medians[i].map((x,k) => (medians[i-1][k] + medians[i+1][k]) / 2 - x);
    for (let mode = 1; mode <= 8; mode++) {
        const first = 2*mode-1, second = 32-first;
        const name = (holds[first][0] || holds[second][0])?.name || "mode " + mode;
        output.push(line(name+" 1", delta(first)), line(name+" 2", delta(second)));
    }
    if (shelter) {
        // The broad geometry stage includes the game and our material shader.
        // Take the difference before dividing. Avoid extrapolating over missing trials.
        for (const [index, phase] of [13, 19].entries()) {
            const rain = delta(phase).at(-1), all = delta(phase + (index ? -2 : 2)).at(-1);
            if (rain > 0 && all > 0)
                output.push("Round " + (index+1) + " rain paths " + rain.toFixed(3) + " ms / all weather materials " +
                    all.toFixed(3) + " ms = " + (100*rain/all).toFixed(1) + "% of recoverable geometry time.");
        }
    }
    output.push("Instances and Legacy time visible surfaces. Depth includes shadow draws. Transp. includes glass.",
        "The ordinary breakdown below includes both full and bypass frames. Avoid adding nested timings.");
    return output;
}

function format(current, before) {
    const out = [];
    function notes(run, title) {
        out.push(title + "  " + (run.end ? run.end.reason + ", " + run.end.dropped + " dropped" : "no end row, incomplete capture")
            + ", " + run.bad + " invalid rows, " + run.unpaired + " spans outside selected frames");
        if (!run.start || !run.end || run.end.dropped || run.bad) out.push("Warning - incomplete data. Treat comparisons as provisional.");
    }
    if (before) notes(before, "Reference");
    notes(current, before ? "Candidate" : "Flight");
    for (const run of [before, current]) if (run?.watch) {
        const w = run.watch;
        out.push((run === before ? "Reference: " : "") + "Saved by the watch: " + w.part + " got slower, " + dash(w.was, 1) + " to " + dash(w.is, 1) + " ms a frame (whole frame " +
            dash(w.frameWas, 1) + " to " + dash(w.frameIs, 1) + ")." + (Number.isNaN(w.turned) ? " The view is not known." : " The view turned " + w.turned.toFixed(0) + " degrees and moved " + dash(w.moved, 0) + " m."),
            "The 20 seconds before it was said and the 10 after are here. It was said some 3 seconds after it began: look for the step there.");
    }
    if (before?.frameTest) out.push("Reference test", ...frameTestLines(before.frameTest, before.end));
    if (current.frameTest) out.push(...frameTestLines(current.frameTest, current.end));
    if (before?.frameTest && current.frameTest) out.push(...frameTestChange(current.frameTest, before.frameTest));
    if (before?.frameTest || current.frameTest) out.push("", "ALL FRAMES OF THE RECORDING, with parts off and on alike");
    if (before?.materials) out.push("Reference test", ...before.materials);
    if (current.materials) out.push(...current.materials);
    if (before?.pixels) out.push("Reference test", ...before.pixels);
    if (current.pixels) out.push(...current.pixels);
    out.push("Times in ms. Parts are inside GPU passes. CPU calls may overlap. Missing rows stay unknown.",
             "GPU samples count frames reporting each pass. Call and update samples count individual events.");
    out.push("Windows and stages include GPU work and waits. Stages subdivide windows. Both overlap plugin passes.");
    const title = g => g.label === null ? "Unmarked" : g.label + (g.occurrence > 1 ? " #" + g.occurrence : "");
    const same = (a, b) => a.label === b.label && a.occurrence === b.occurrence;
    const classes = ["Frame", "Limit", "Game", "Window", "Stage", "Pass", "GPU", "Map", "Part", "CPU", "Call", "Update", "Plan", "Count", "Metres", "m/s", "MiB", "s"];
    const order = key => classes.indexOf(key.split(" ")[0]);
    const field = x => " " + x.toFixed(3).padStart(9);
    function describe(g, prefix) {
        out.push(prefix + g.n + " frames, " + g.gpu.size + " with GPU data, " + g.missing.size + " with timing gaps (" + g.missingEvents + " missing events)",
            "  " + g.hitches + " frames at least 33.33 ms, " + g.gcHitches + " coinciding with GC. Gen 0/1/2 changes "
                + g.gc.join("/") + " across " + g.gcSamples + " consecutive pairs",
            "  Map refresh frames " + g.maps.size + ", map reuse frames " + g.reused.size +
                ", planner cut frames " + g.cuts.size + ", node limit frames " + g.limits.size);
        const map = g.samples.get(mapPass);
        if (map) out.push("  Mean map GPU time " + (map.sum / map.n).toFixed(3) + " ms across " + map.n + " measured frames including reuse");
        if (g.flat.size) out.push("  Flat far cloud " + [...g.flat].slice(0, 6).join(", ") + (g.flat.size > 6 ? ", ..." : "") +
            ", L0 rebuilds skipped " + g.reusedL0.size);
        if (g.preparedL0.size || g.completedL0.size) out.push("  Split L0 preparations " + g.preparedL0.size +
            ", publications " + g.completedL0.size);
        if (g.config.size) out.push("  " + [...g.config].slice(0, 6).join(" | ") + (g.config.size > 6 ? " | additional settings" : ""));
        const gaps = [...g.gaps].sort((a, b) => b[1].size - a[1].size).slice(0, 5);
        if (gaps.length) out.push("  Most frequent gaps by affected frame  " + gaps.map(([key, ids]) => key + " (" + ids.size + ")").join(", "));
    }
    for (const g of current.groups) {
        const old = before && before.groups.find(ref => same(g, ref));
        out.push("", "[" + title(g) + "]");
        if (old) describe(old, "Reference  ");
        else if (before) out.push("No matching reference section.");
        describe(g, before ? "Candidate  " : "");
        if (old && (old.config.size !== g.config.size || [...g.config].some(k => !old.config.has(k)) ||
            (old.flat.size && g.flat.size && (old.flat.size !== g.flat.size || [...g.flat].some(k => !old.flat.has(k))))))
            out.push("Warning - resolution or recorded drawing settings differ.");
        if (g.ledger.some(x => !Number.isNaN(x))) {
            out.push("Where the frame goes on the card, first to last (mean ms" + (old ? "; reference; change" : "") + "). Time the card stands idle is in the first or the last.",
                ...ledgerLines(g.ledger, g.frameMs, old ? old.ledger : null));
            if (!Number.isNaN(g.pace.draw)) out.push((old ? "Candidate: " : "") + limitLine(g.pace));
            if (old && !Number.isNaN(old.pace.draw)) out.push("Reference: " + limitLine(old.pace));
        }
        out.push(" Samples    Median       P95      Peak" + (old ? "   Ref N    dMedian      dP95" : "") + "  Measurement");
        const sorted = [...g.samples].sort(([a, x], [b, y]) => order(a) - order(b) || y.sum - x.sum);
        for (const [name, s] of sorted) {
            if (name === "Part   finish") continue; // Tails from unrelated parents cannot be ranked as one pass.
            const ref = old && old.samples.get(name);
            let row = String(s.n).padStart(8) + field(s.p50) + field(s.p95) + field(s.max);
            if (old) row += ref ? " " + String(ref.n).padStart(7) + field(s.p50 - ref.p50) + field(s.p95 - ref.p95)
                               : "       -         -         -";
            out.push(row + "  " + name);
        }
        const refresh = [...g.samples].filter(([key]) => key.startsWith("Map    refresh "));
        const observed = refresh.reduce((sum, [, s]) => sum + s.sum, 0);
        if (observed > 0) out.push("Share of timed map refreshes by level (0 is nearest)",
            "  " + refresh.sort((a, b) => b[1].sum - a[1].sum)
                .map(([key, s]) => key.slice(15) + " = " + (s.sum * 100 / observed).toFixed(1) + "%").join(", "));
        const losses = g.samples.get("Count  discarded ray requests");
        if (losses) out.push("Discarded ray requests across " + losses.n + " readings  " + losses.sum);
        out.push("Longest intervals with available readings on the same frame");
        for (const f of [...g.slowest.values()].sort((a, b) => b.ms - a.ms)) {
            const at = ["  #" + f.id, f.ms.toFixed(2) + " ms"];
            if (Number.isFinite(f.alt)) at.push(Math.round(f.alt) + " m");
            if (Number.isFinite(f.up)) at.push(Math.round(Math.asin(Math.max(-1, Math.min(1, f.up))) * 180 / Math.PI) + " deg pitch");
            if (f.gc) at.push("GC");
            if (g.cuts.has(f.id)) at.push("planner cut");
            if (f.discarded) at.push(f.discarded + " ray requests discarded");
            if (g.limits.has(f.id)) at.push("node limit");
            if (g.missing.has(f.id)) at.push("timing gap");
            if (Number.isFinite(f.hooks)) at.push("render hooks " + f.hooks.toFixed(2) + " ms");
            if (f.call) at.push("largest CPU call " + f.call.ms.toFixed(2) + " ms " + f.call.name);
            if (f.gpu) at.push("largest GPU pass " + f.gpu.ms.toFixed(2) + " ms " + f.gpu.name);
            out.push(at.join(" | "));
        }
        if (old) for (const name of old.samples.keys()) {
            if (name !== "Part   finish" && !g.samples.has(name)) out.push("No candidate samples for " + name);
        }
    }
    if (before) for (const old of before.groups) {
        if (!current.groups.some(g => same(g, old))) out.push("No candidate section for " + title(old));
    }
    return out.join("\n");
}

async function loadFile(path) {
    const fs = require("node:fs"), readline = require("node:readline");
    const start = fs.statSync(path);
    const data = await analyse(async visit => {
        const file = fs.createReadStream(path), packed = path.endsWith(".gz");
        const stream = packed ? file.pipe(require("node:zlib").createGunzip()) : file;
        if (packed) file.on("error", error => stream.destroy(error));
        stream.setEncoding("utf8");
        const input = readline.createInterface({ input: stream, crlfDelay: Infinity });
        try { for await (const line of input) visit(line); }
        finally { input.close(); stream.destroy(); }
    });
    const finish = fs.statSync(path);
    if (start.size !== finish.size || start.mtimeMs !== finish.mtimeMs)
        throw Error("Recording changed while reading. Finish the capture and try again.");
    return data;
}

async function main(args) {
    if (args.length < 1 || args.length > 2)
        throw Error("Usage - node tools/perf-report.js test-....tsv.gz [candidate.tsv.gz]");
    const first = await loadFile(args[0]);
    console.log(args.length === 1 ? format(first) : format(await loadFile(args[1]), first));
}

module.exports = { analyse, format, ledgerNames, ledgerPart, limitedBy, cardParts, wholeTrials };
if (require.main === module) main(process.argv.slice(2)).catch(error => {
    console.error(error.message);
    process.exitCode = 1;
});
