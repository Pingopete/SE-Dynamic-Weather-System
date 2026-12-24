// Run with node tools/check-perf-report.js. All data stay in memory.
"use strict";

const { analyse, format } = require("./perf-report.js");
function check(ok, reason) { if (!ok) throw Error(reason); }
const header = "elapsed_ms\tframe\tthread\tkind\tname\ta\tb\tc\td\te\tf";
const row = (id, kind, name, ...values) => [1, id, 2, kind, name, ...values, ...Array(6 - values.length).fill("")].join("\t");
const run = rows => analyse(async visit => rows.forEach(visit));

async function test() {
    const rows = [header, row(1, "start", "test"), row(1, "frame", "f", 20, 1, 1, 0, 0),
        row(2, "frame", "f", 900, 9, 7, 0, 0), row(2, "mark", "flight"), row(2, "gpu", "cloud", 900),
        row(3, "frame", "f", 15, 1.5, 1, 0, 0), row(4, "frame", "f", 45, 2, 8, 1, 1),
        row(4, "sky_history", "classic", 0, 1, 0, 1, 1, 40),
        row(3, "sky_history", "classic", 5, 1, 0, 0, 0, 0),
        row(4, "light_schedule", "light", 1, 14336, 0, 7168, 7168, 60000),
        row(4, "drop_maps", "grid", 9, 6, 1, 100, 20, 34),
        row(4, "drop_batch", "grid", 1.5, 1, 6, 9100),
        row(4, "drop_upload", "instances", 0.3, 0.1, 0.2, 1024, 2, 1),
        row(4, "drop_contacts", "grid", 0.01, 2, 128),
        row(4, "drop_start", "grid", 4, 2),
        row(4, "rain_shape", "shape", 4500, 12, 3),
        row(4, "rain_slice", "game_ms", 0.7),
        row(4, "dome_cache", "layers", 7, 5),
        row(4, "drop_cpu", "grid", 1, 2, 0.25, 0.3, 0.125),
        row(4, "map_schedule", "schedule", 0, 3, 1, 0.017, 8),
        row(4, "cpu", "rain", 2), row(4, "cpu", "rain", 3), row(4, "planner", "p", 1, 2, 3, 4, 51, 6),
        row(4, "node_limit", "n"), row(4, "cut", "c"), row(4, "maps", "m", 3, 101),
        row(4, "memory", "bytes", 2097152), row(4, "view", "v", 1900, 60000, 45, 3840, 2160),
        row(4, "direction", "d", 0, 1, 0, -0.5), row(5, "mark", "flight"), row(6, "frame", "f", 12, 1, 8, 1, 1),
        row(6, "missing", "GPU span not ready"), row(6, "missing", "GPU clock disjoint"),
        row(1, "gpu", "cloud", 7), row(3, "gpu", "cloud", 4), row(3, "gpu", "cloud", 1),
        row(3, "detail", "light", 3), row(3, "detail", "finish", 2), row(4, "gpu", "cloud", 9),
        row(3, "stage", "game lighting", 2), row(3, "window", "sky end to next frame", 12), row(3, "shadow", "mode", 1920, 1080, 0, 1),
        row(3, "ray_list", "list", 2, 300000, 0, 524288),
        row(4, "ray_list", "list", 2, 524390, 102, 524288),
        row(6, "end", "stop", 0)];
    const result = await run(rows);
    const [first, flight, last] = result.groups;
    const metric = key => flight.samples.get(key);
    check(result.groups.length === 3 && result.unpaired === 1 && flight.n === 2, "boundary frames");
    check(first.samples.get("GPU    cloud").p50 === 7 && last.occurrence === 2, "late answers and repeated labels");
    check(metric("Call   create classic history").max === 40 && metric("Count  near renderer fallbacks").n === 1 &&
        metric("Count  classic walks in field views").max === 0 && metric("Count  light budget deferred").max === 7168 &&
        metric("Count  abandoned first halves").n === 1, "history, lighting and split schedule");
    check(metric("Frame  interval").p50 === 30 && metric("Frame  interval").p95 === 45, "frame statistics");
    check(metric("GPU    cloud").sum === 14 && metric("GPU    cloud").p50 === 7, "parent sums");
    check(metric("Stage  game lighting").sum === 2, "separate GPU stages");
    check(metric("Window sky end to next frame").sum === 12 && flight.gpu.size === 2 &&
        format(result).includes("shadow 1920x1080, volume used 0, sharp requested 1"), "GPU windows stay separate from passes");
    check(metric("Part   light").sum === 3 && metric("Call   rain").n === 2, "detail and CPU calls");
    check(metric("Call   grid simulation wall time").max === 1.5 && metric("Call   glass instances buffer map").max === 0.3 &&
        metric("Call   grid estimated contacts within moving work").max === 0.64 &&
        metric("Count  grid starts: refill after motion").n === 1, "wall time, instance uploads, contact sampling and restart reason");
    check(metric("Count  reused dome layers").max === 2 && metric("Call   grid shape worker").max === 12 &&
        metric("Call   rain survey game thread per tick").max === 0.7, "dome bit count and survey timings");
    check(metric("Count  grid water: stepped maps").max === 6 && metric("Count  grid water: instances").max === 34 &&
        metric("Call   grid water: sitting and releases").max === 2 && metric("Call   grid water: packing and edge copies").max === 0.125, "water maps and phases");
    check(metric("Count  peak batch requests").max === 524390 && metric("Count  discarded ray requests").sum === 102, "per-batch limit");
    check(!first.samples.has("Count  discarded ray requests") && format(result).includes("102 ray requests discarded"), "unknown and overfull batches");
    check(metric("MiB    plugin GPU memory").max === 2 && flight.maps.size === 1, "memory and map refresh");
    check(flight.gcHitches === 1 && flight.gc[0] === 7 && flight.gcSamples === 1, "collection counts");
    check(metric("Count  nodes visited").max === 51 && flight.cuts.size === 1 && flight.limits.size === 1, "planner");
    check(last.missing.size === 1 && last.missingEvents === 2 && !last.samples.has("GPU    cloud"), "gaps stay unknown");

    const changed = rows.map(line => line.replace("gpu\tcloud\t9\t", "gpu\tcloud\t6\t").replace("3840\t2160", "2560\t1440"));
    const report = format(await run(changed), result);
    check(!report.includes("Part   finish") && report.includes("settings differ") && report.includes("-1.500    -3.000  GPU    cloud"), "comparison");
    check(report.includes("#4 | 45.00 ms | 1900 m | -30 deg pitch | GC | planner cut | 102 ray requests discarded | node limit"), "slow frame context");
    check(report.includes("largest CPU call 3.00 ms rain | largest GPU pass 6.00 ms cloud"), "slow frame timings");
    const interrupted = await run(rows.slice(0, -1).concat("truncated"));
    check(interrupted.bad === 1 && format(interrupted).includes("no end row"), "incomplete recording");
    const lost = await run(rows.slice(0, -1).concat(row(6, "end", "size limit", 32)));
    check(format(lost).includes("32 dropped"), "dropped events");
    const long = [header];
    for (let i = 1; i <= 100; i++) long.push(row(i, "frame", "f", i));
    const intervals = (await run(long)).groups[0].samples.get("Frame  interval");
    check(intervals.p50 === 50.5 && intervals.p95 === 95, "nearest-rank P95");
    const map = "the maps of the new cloud";
    const split = await run([header, row(1, "frame", "f", 22), row(2, "frame", "f", 23), row(3, "frame", "f", 24),
        row(1, "maps", "m", 1), row(2, "maps", "m", 5), row(3, "maps", "m", 1),
        row(3, "missing", "light"), row(3, "missing", "light"),
        row(2, "gpu", map, 1), row(1, "gpu", map, 3)]);
    const group = split.groups[0];
    check(group.samples.get("Map    refresh 0").n === 1 && group.samples.get("Map    refresh 0+2").sum === 1, "map mask");
    check(format(split).includes("0 = 75.0%, 0+2 = 25.0%") && format(split).includes("light (1)"), "time shares and gaps");
    const policy = "flat_scale,flat_off,reused_l0,age_weather_s";
    const reuse = await run([header, row(1, "frame", "f", 12), row(2, "frame", "f", 13), row(3, "frame", "f", 14),
        row(1, "maps", "m", 1), row(2, "maps", "m", 0), row(3, "maps", "m", 0),
        row(1, "map_policy", policy, 1, 0, 0, 0), row(2, "map_policy", policy, 2, 1, 1, 0.05),
        row(3, "map_policy", policy, 2, 1, 1, 0.1), row(3, "missing", map),
        row(2, "gpu", map, 0.25), row(1, "gpu", map, 3), row(1, "gpu", map, 1)]);
    const reused = reuse.groups[0], compared = format(reuse, split);
    check(compared.includes("Map refresh frames 1, map reuse frames 2") && compared.includes("0 = 100.0%"), "reuse excluded from refreshes");
    check(compared.includes("Mean map GPU time 2.125 ms across 2 measured frames") &&
        compared.includes("Mean map GPU time 2.000 ms across 2 measured frames"), "timed reuse included, missing timer excluded");
    check(compared.includes("Flat far cloud 1x, 2x (fade off), L0 rebuilds skipped 2") &&
        reused.samples.get("s      L0 weather age").p50 === 0.05 && !format(split).includes("L0 rebuilds skipped"), "optional map policy");
    const staged = await run([header, row(1, "frame", "f", 12), row(2, "frame", "f", 13),
        row(1, "map_policy", policy + ",split_half", 2, 1, 0, 0.08, 1),
        row(2, "map_policy", policy + ",split_half", 2, 1, 0, 0.01, 2)]);
    check(format(staged).includes("Split L0 preparations 1, publications 1") &&
        !format(reuse).includes("Split L0"), "split refresh timestamps and legacy rows");
    // A linear drift of 0.1 ms per hold cancels against the adjacent controls.
    // Pass answers arrive late. Two depth draws belong to the same frame.
    const series = [header, row(0, "start", "test")], late = [];
    let id = 0;
    for (let phase = 0; phase <= 32; phase++) {
        const mode = phase%2 ? Math.min((phase+1)/2,(33-phase)/2) : 0;
        for (let j = 0; j < 19; j++) {
            id++;
            const ms = j < 10 ? 900 : 30 + phase/10 - mode;
            series.push(row(id, "material", "omit "+mode, phase, mode, j < 10 ? 100 : 500),
                row(id, "frame", "f", ms), row(id, "view", "v", 0,0,0,3840,2160),
                row(id, "direction", "d", 0,1,0,0,0,0), row(id, "weather", "w", 0,0,0.4));
            late.push(row(id, "pass", "instance surfaces", ms-10), row(id, "pass", "instance depth", 1),
                row(id, "pass", "instance depth", 2));
            if (phase === 1 && j >= 17) late.push(row(id, "missing", "pass"));
        }
    }
    const comparedModes = await run([...series,...late,row(id+1,"end","materials complete",0)]);
    const modeReport = comparedModes.materials;
    check(comparedModes.groups[0].samples.get("Pass   instance depth").p50 === 3, "per-frame depth sum");
    check(modeReport.some(x=>/^omit 8 1\s+8\.000\s+8\.000\s+-\s+0\.000/.test(x)) &&
        modeReport.some(x=>/^omit 8 2\s+8\.000\s+8\.000/.test(x)), "paired controls, reversed order and transition exclusion");
    check(modeReport.some(x=>/^omit 1 1\s+-\s+-/.test(x)) && modeReport.some(x=>/^omit 1 2\s+1\.000/.test(x)),
        "gaps cannot become savings");
    check(!modeReport.some(x=>x.includes("Warning")), "steady controls");
    const shelterRows = series.map(line => line.replace("omit 1", "previous cache"));
    for (let n = 1; n <= id; n++) {
        const phase = Math.floor((n-1)/19), mode = phase%2 ? Math.min((phase+1)/2,(33-phase)/2) : 0;
        shelterRows.push(row(n,"rain_cache","data",6,63,0,-8,0,1),
            row(n,"stage","instanced geometry and materials",10-mode), row(n,"stage","legacy geometry and materials",2));
    }
    const shelter = (await run(shelterRows)).materials;
    const faces = series.map(line => line.replace(/omit (\d)/, (_, mode) => Number(mode) ? "surface map" : "pixel reference"));
    for (let n = 1; n <= id; n++) {
        const active = Math.floor((n-1)/19) % 2;
        faces.push(row(n, "rain_faces", "data", active, 0, 540, 37, 18, 48),
            row(n, "stage", "instanced geometry and materials", 10 - active),
            row(n, "stage", "legacy geometry and materials", 2));
        if (active) faces.push(row(n, "gpu", "block rain map", 0.25));
    }
    const mapped = (await run(faces)).materials;
    const projected = faces.filter(line => !line.includes("block rain map")).map(line =>
        line.replace("pixel reference","trace reference").replace("surface map","wind projection")
            .replace("rain_faces","rain_directions").replace("0\t540\t37\t18\t48","32\t2\t1\t0\t0"));
    const winds = (await run(projected)).materials;
    check(winds.some(s => s.includes("16 of 16 trials")) && winds.some(s => s.includes("reused on 144")) &&
        winds.some(s => s.includes("paired saving 4.500")), "cached projections count without a refresh");
    for (const replacement of ["32\t2\t1\t1\t0","32\t2\t1\t0\t1"]) {
        const incomplete = await run(projected.map(s => s.replace("32\t2\t1\t0\t0",replacement)));
        check(incomplete.materials.some(s => s.includes("Insufficient paired data")), "pending or untimed projection rejected");
    }
    check(mapped.some(s => s.includes("16 of 16 trials")) &&
        mapped.some(s => s.includes("geometry saving 1.000") && s.includes("cost 0.250")) &&
        mapped.some(s => s.includes("paired saving 4.500")), "surface map costs and paired savings");
    const unavailable = (await run(faces.filter(s => !s.includes("block rain map")))).materials;
    check(unavailable.some(s => s.includes("Insufficient paired data")) &&
        unavailable.some(s => s.includes("Warning")), "untimed maps cannot count as trial wins");
    check(shelter.filter(s=>s.includes("87.5%")).length === 2 &&
        !shelter.some(s=>s.includes("Warning")), "shelter geometry ratio, paired trials and grid readiness");
    const cold = (await run(shelterRows.map(line=>line.replace("data\t6\t63","data\t6\t31")))).materials;
    check(cold.some(s=>s.includes("Warning - cache readiness")), "cold caches reported");
    const movement = await run([...series,row(id, "direction", "d", 1,0,0,0,0,1)]);
    check(movement.materials.filter(x=>x.includes("Warning")).length === 2, "camera and weather warnings");
    let rejected = false;
    try { await run(["wrong file"]); } catch { rejected = true; }
    check(rejected, "header validation");
    const shot = [header, row(1,"start","test"), row(1,"rain_faces","active",1,0,920),
        row(1,"pixel_capture","size",10,10), row(1,"frame","f",25), row(2,"frame","f",26),
        row(1,"pixel_bins","legacy",14,30), row(1,"pixel_bins","legacy",39,10),
        row(1,"pixel_bins","instanced",14,10), row(1,"pixel_bins","instanced",24,30),
        row(1,"pixel_bins","instanced",4,10), row(1,"pixel_result","result",10,3,1,2),
        row(3,"end","pixels complete",0)];
    const pixels = format(await run(shot));
    check(pixels.includes("75.00% of near") && pixels.includes("25.00% of near") &&
        pixels.includes("20.00% of all known") && pixels.includes("10 reached nine") &&
        pixels.includes("covered 3 tagged legacy"), "pixel masks, reasons, pass and source frame attribution");
    for (const damaged of [shot.filter(s=>!s.includes("rain_faces")), shot.filter(s=>!s.includes("pixel_result")),
        shot.filter(s=>!s.includes("legacy")), [...shot,shot[6]], [...shot,row(1,"pixel_bins","legacy",63,4)]])
        check(format(await run(damaged)).includes("No valid masks"), "must reject incomplete or corrupt masks");

    // ---- what each part costs: made-up tests whose answer is known (tools/frame-test-flight.js) ----
    const make = require("./frame-test-flight.js");
    const { limitedBy, ledgerNames, ledgerPart, cardParts } = require("./perf-report.js");
    check(make.trialList.every(([name]) => cardParts.has(name)) && cardParts.size === make.trialList.length, "every trial has its parts of the frame");
    const plainRun = await run(make.frameTest("plain", 1)), plain = plainRun.frameTest, plainText = format(plainRun);
    check(plain && plain.trials === 14 && plain.holds === 57 && plainRun.bad === 0 && plain.hitches > 0, "the frame test is read whole, hitches left out");
    check(Math.abs(plain.fullMs - 20.1) < 0.15 && plain.limit === "the card" && Math.abs(plain.waits - 6) < 0.1 && Math.abs(plain.gameBusy - 6) < 0.1, "frame time and what holds it up");
    check(Math.abs(plain.ledger.reduce((a, b) => a + b, 0) - plain.fullMs) < 0.02 && Math.abs(plain.ledger[9] - 7.87) < 0.1, "the ledger adds up to the frame");
    check(plain.noise > 0.05 && plain.noise < 0.8, "noise from the full holds");
    for (const r of plain.rows) {
        const truth = make.truth[r.mode][0];
        check(r.name === make.trialList[r.mode - 1][0] && r.good === 2, "trials by name, both counted: " + r.name);
        check(Math.abs(r.saved - truth) < 0.45, "saving near the truth: " + r.name + " " + r.saved.toFixed(2) + " for " + truth);
        if (truth >= 0.5) check(r.says === "saves", "a real saving is said: " + r.name);
        if (Math.abs(truth) <= 0.05) check(r.says === "none", "nothing saved is no clear difference: " + r.name);
        if (truth <= -0.5) check(r.says === "slower", "slower with it off is said: " + r.name);
        check(r.says === "none" ? Math.abs(r.saved) <= r.noise : Math.abs(r.saved) > r.noise, "never a difference within its noise");
    }
    check(Math.abs(plain.rows[7].parts[9] - 4.3) < 0.3 && Math.abs(plain.rows[5].parts[7] - 1.6) < 0.3 && Math.abs(plain.rows[13].parts[7] - 1.4) < 0.3, "which part of the frame a saving comes out of");
    check(plainText.includes("FRAME TEST (frame complete)") && plainText.includes("bounce light refresh: no clear difference") &&
        plainText.includes("glass drops: slower with it off") && /from: our sky \+4\.[23]/.test(plainText), "the table in words");
    // Each part by the card's time where it works, everything by the whole frame; the drawing thread's work beside them.
    check(plain.rows.every(r => r.onCard === (r.mode !== 14) && Math.abs(r.frame - make.truth[r.mode][0]) < 0.45 && (!r.onCard || r.noise < r.frameNoise)), "judged on the card, the whole frame as the cross-check");
    check(Math.abs(plain.rows[12].draw - 1.3) < 0.15 && plain.rows[12].draw > plain.rows[12].drawNoise && Math.abs(plain.rows[7].draw) <= plain.rows[7].drawNoise, "less work for the drawing thread");
    check(/Check of that: drawing \d+\.\d\d \+ waiting for the card \d+\.\d\d \+ other waits \d+\.\d\d = \d+\.\d\d ms, and the frames themselves took \d+\.\d\d\. With/.test(plainText) &&
        !plainText.includes("DO NOT AGREE") && /  card +\S+ +\S+ +\S+ +\S+ +\S+ +\S+  cloud drawing/.test(plainText) && /  frame +\S+ +\S+ +\S+ +\S+ +\S+ +\S+  everything of ours/.test(plainText), "the waits checked against the frame, and what each part was judged by");
    const sway = (await run(make.frameTest("sway", 9))).frameTest;
    check(sway.noise > 0.8 && [2, 3, 4, 5, 9, 11].every(n => sway.rows[n].says === "saves" && sway.rows[n].noise < 0.3 && Math.abs(sway.rows[n].saved - make.truth[n + 1][0]) < 0.2) &&
        sway.rows.filter(r => r.onCard && Math.abs(r.frame) <= r.frameNoise).length >= 6, "small parts found on the card while the whole frame sways");
    const idleRun = await run(make.frameTest("idle", 10)), idle = idleRun.frameTest;
    check(idle.limit === "the game's frame cap of 60" && idle.rows[7].says === "saves" && Math.abs(idle.rows[7].saved - 4.3) < 0.2 && Math.abs(idle.rows[7].frame) <= idle.rows[7].frameNoise &&
        idle.rows[13].says === "none" && idle.rows[13].card > idle.rows[13].cardNoise && format(idleRun).includes("read the savings as time on the card, not as frame rate"), "at a frame cap the card's savings are said as that");
    let wrongly = 0, nothings = 0;
    for (let seed = 1; seed <= 20; seed++)
        for (const r of (await run(make.frameTest("nothing", seed))).frameTest.rows) { nothings++; if (r.says !== "none") wrongly++; }
    check(nothings === 280 && wrongly <= 14, "with nothing saved, at most one trial in twenty is called a difference (" + wrongly + " of " + nothings + ")");
    const turned = (await run(make.frameTest("turned", 2))).frameTest;
    check(turned.rows[2].good === 1 && turned.rows[2].why === "the view turned" && turned.rows[2].says !== "invalid" && Number.isNaN(turned.rows[2].first) &&
        turned.rows[3].says === "invalid" && turned.rows[3].why === "the view turned" && turned.rows[4].good === 2, "a turned view costs the trial it was in, and no other");
    const rained = (await run(make.frameTest("rain", 3))).frameTest;
    check(rained.rows[4].says === "invalid" && rained.rows[4].why === "the weather changed" && rained.rows[3].good === 2, "changed weather");
    const refusedRun = (await run(make.frameTest("refused", 4))).frameTest;
    check(refusedRun.rows[8].says === "invalid" && refusedRun.rows[8].why === "it could not be switched off here" && refusedRun.rows[7].says === "saves", "a part that could not rest");
    const earlyRun = await run(make.frameTest("early", 5)), early = earlyRun.frameTest;
    check(earlyRun.end.reason === "stop" && early.holds < 30 && early.rows[0].good === 1 && early.rows[0].says === "saves" && early.rows[13].says === "invalid" &&
        early.rows[13].why === "too few frames" && format(earlyRun).includes("(one trial only, too few frames)"), "stopped early: what was measured is said, the rest is not");
    const capped = (await run(make.frameTest("cap", 6))).frameTest;
    check(capped.limit === "the game's frame cap of 60" && capped.rows.every(r => r.says === "none"), "at the frame cap");
    check((await run(make.frameTest("busy", 7))).frameTest.limit === "the drawing thread", "held up by the drawing thread");
    check(limitedBy(20, 14, 6, 0.3, 16.7, 0, 1, false) === "the card, or the screen's refresh (VSync is on)" &&
        limitedBy(33.3, 10, 0.2, 23, 33.3, 0, 0, true) === "the game thread: frames wait for its updates" &&
        limitedBy(20, 10, 0.2, 9, 16.7, 0, 0, false) === "a wait between frames that is neither the card nor drawing" &&
        limitedBy(20, NaN, NaN, NaN, 16.7, 0, 0, false).startsWith("not known"), "what holds a frame up, the other cases");
    const cheaper = await run(make.frameTest("plain", 8, make.plan(), { 8: 2.3 }));
    const both = format(cheaper, plainRun);
    check(both.includes("FRAME TESTS COMPARED") && /cloud drawing: costs less now/.test(both) && /air grid: no clear difference/.test(both) &&
        !/costs more now/.test(both), "two frame tests held against each other");
    check(ledgerNames.length === 11 && ledgerPart("window", "lighting start to shadow start") === 6 && ledgerPart("stage", "remaining resolve") === 8 &&
        ledgerPart("window", "frame start to lighting start") === -1 && format(result).includes("  game lighting"), "the ledger's parts");
    const watched = format(await run([header, row(1, "start", "test"), row(9, "watch", "older objects and terrain", 2.6, 9, 20.1, 26.5, 1, 0),
        row(1, "frame", "f", 20), row(2, "frame", "f", 21), row(2, "end", "watch", 0)]));
    check(watched.includes("Saved by the watch: older objects and terrain got slower, 2.6 to 9.0 ms a frame (whole frame 20.1 to 26.5)"), "what the watch saved says why");
    console.log("PERFORMANCE REPORT CHECK PASSED");
}

test().catch(error => { console.error(error); process.exitCode = 1; });
