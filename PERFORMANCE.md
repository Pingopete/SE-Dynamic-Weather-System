# Recording a flight

Run `/ws perf start` once in the world. Fly normally. Add short labels with
`/ws perf mark horizon` or `/ws perf mark clouds`. Use `/ws perf status` to
check the file name and dropped event count. Hold the final view for a second,
then use `/ws perf stop`. That restores the previous timing setting. The original
`/ws perf on` still provides just the game log summaries. `/ws perf off` ends both.

Recordings stay in `%APPDATA%\SpaceEngineers\WeatherSurfaces\perf\flight-*.tsv`.
Each start creates a new file. Hot reload closes it and the next generation
starts with recording off. The last row says why the recording ended and how
many events were dropped. The writer flushes about five times per second and
stops around 256 MiB. Treat an absent end row as an interrupted capture.

If the sky flashes, hold the view at which it does and use `/ws perf flash`.
It records everything a normal recording does, and the light of the picture
by parts in every frame, for ten seconds, and stops by itself. The picture
does not change. If the parts are steady while the screen flashes, the cause
comes after the sky: the game's exposure, bloom or flare.

## Measuring material costs at a fixed view

After the built-in overlay has finished loading, face the base and run
`/ws perf materials`. Keep the same view and weather for 59 seconds. Use
a weather speed of 0× for a controlled comparison. No manual marks are
necessary. The test starts its own recording and refuses to replace one
already running. It temporarily bypasses rendering effects, then restores
the full image automatically. Use `/ws perf stop` to cancel. Normal
`/ws perf start` recordings keep the full image throughout.

Each bypass lasts 1.75 seconds, with a full-quality hold before and after.
The sequence repeats in reverse order. The last 1.25 seconds allow delayed
GPU answers to arrive. The simulation, shared water maps and saved settings
remain in use. The `material` event records the bypass name, phase number,
mode number and elapsed milliseconds in the phase on the source frame.
The `pass` events record GPU ms for individual command lists. Repeated
lists in one frame are summed. Depth includes shadow rendering. Probes
draw reflection views. Transparency includes glass and other game work.

`node tools/perf-report.js path-to-flight.tsv` prints both trials. The
comparison drops the first 350 and last 150 ms of each hold and frames
with missing timing events. Each column uses the average of the two
neighboring full-hold medians minus the bypass median, with at least
eight samples in each hold. A positive delta estimates the cost removed.
Look for repeatable differences larger than the typical absolute change
between consecutive full holds. Check for camera and weather warnings.

| Bypass | What the test skips |
| --- | --- |
| Opaque objects | The weather overlay on non-terrain opaque surfaces, including blocks and characters |
| Rain paths | Fine rain exposure rays and breakup on those surfaces |
| Rain paths and room maps | Also skips room shelter sampling on those surfaces |
| Wet finish | Darkening, gloss, surface drops and puddles on those surfaces |
| Snow and dust | The deposited layer on those surfaces |
| Terrain | Ground material changes including snow appearance |
| Glass | Weather applied to transparent panes |
| All overlays | Opaque objects, terrain and glass together |

The trials overlap. Compare the two rain-path rows to estimate the extra
room-map cost with fine rain exposure disabled. Bypassing a calculation
may change later shading. A bypass still runs the engine draw and uses the
same compiled shader, so the delta estimates marginal runtime cost. It
cannot measure all plugin overhead or reproduce an unmodified game. The
ordinary breakdown below the comparison mixes both kinds of frames.

## Checking cached rain paths

Each nearby grid builds six directional bounds from its local block mask
and shut doors. The two-byte entry per cell covers every starting point
in that cell. The shader checks the current wind, surface normal, transform
and receiving grid velocity before using a bound. Uncertain paths retain
the fine trace. Moving and docked grids follow the same rules. A door or
structural edit invalidates that grid's bounds when its block mask changes.
The original trace remains active while the replacement builds in slices
of about 0.25 ms per game update.

Run `tools/shelter-check.ps1 -Hardware -PreviousPaths <previous FallLeft.hlsl>`
to compare the previous shader with the cached one. Without a reference the
same shader runs with and without the cache. Each case checks 131,072
exposure and ownership answers. GPU timestamps cover 24 dispatches of the
listed sample size, excluding readback. The scattered stress cases time
8,192 requests each to avoid long dispatches. These are synthetic timings.

For a base comparison use the same resolution, stationary camera and frozen
weather as the original material run. Allow a few seconds after loading or
structural changes. Compare both rain-path deltas and the neighbouring full
frame times. Check windward walls, open doors and a ship moving off its pad.

## Checking the nearest cloud map

Hold a view for 20 seconds with `/ws perf mark steady`, then use
`/ws perf mark flight` and fly through it. At normal weather speed the
nearest map always refreshes at the start of an eight-frame cycle.
At the midpoint, reuse requires at most 65 ms of weather age and a
quarter texel of camera motion since the last draw. At turns two and
six the limits are 100 ms and half a texel. Changed inputs or accelerated
weather force a refresh on the next fine turn. Wind and shear still
move the map between draws.
The other levels keep their turns. Compare the mean map time and the
frame P95 together. A skipped draw saves work but does not shorten the
draws that remain.

In orbit, the rightmost **Off** position of **Flat far cloud from (x)**
disables distance flattening. Smaller values scale the fade by planet
radius. In Off mode, combined coverage from unresolved cells fades out
near the surface and at grazing angles. It remains visible looking down
from orbit. Background ice fades separately. Wait for the distant tiles
to update before comparing views.

At 3840 × 2160 the cloud sunlight mask uses 1280 × 720 samples. Near and
far clouds use a 640 × 360 buffer for rain shafts, dust and drift. Both
grids stay fixed while the display resolution stays the same. Check for
softer shadow transitions and rain at the horizon. Individual drops and
cloud edge reconstruction retain their original resolution.

## Comparing marked flights

Run the report locally with Node.js once a flight has stopped. Pass one
recording for a breakdown or two in reference and candidate order. The tool
reads the files twice and prints to the terminal. It does not upload a log.

```powershell
node tools/perf-report.js "$flight"
node tools/perf-report.js "$before" "$after"
node tools/check-perf-report.js
```

Use the same mark names in both flights. The report matches repeated names
by occurrence and skips the frame containing a mark. It associates delayed
GPU answers with their original frame. Within each section it gives the
median, nearest-rank 95th percentile, peak and sample count. The two-file
report adds differences in median and P95, calculated as candidate minus
reference. Negative time differences indicate faster samples. Check the
number of samples and the drawing settings before comparing.

- **GPU** shows the time for each pass on frames that reported it. Repeated
  spans of the same name in one frame are added together. A missing pass
  contributes no sample. An intermittent pass can be costly when it runs.
- **Part** breaks down GPU passes. The report omits generic `finish` rows
  because they include tails from different passes. Adding subpass times to
  parent timings counts work twice.
- **Window** measures the elapsed GPU time between frame, shadow and sky
  boundaries, including game work and waits. These intervals overlap the
  GPU pass totals. Use them to locate a slow stage before attributing a
  delay to a particular effect. Older recordings lack these measurements.
- **Map** breaks down the cloud-map pass by refreshed level. Level 0 is
  nearest. A combined update such as 0+2 is listed once. The percentages
  divide timed refresh work among these groups, excluding frames without
  a matching map timer. They are shares of map time only.
  **Mean map GPU time** averages the whole pass across measured frames,
  including the cost of reusing maps. A missing timer is never counted as
  zero. Compare this mean and the sample count at the same view and settings.
- The report lists the five most frequent gaps by affected frame. A missing
  timestamp can affect several measurements, so those counts can overlap.
- **Call** and **Update** count individual CPU events. They can overlap the
  render hooks or each other. **Plan** gives the three planner intervals.
  Timings within each category are ordered by total observed time.
- **Grid water** and **visor water** split each CPU droplet update into
  moving drops and collisions, stationary drops and releases, seeding,
  arrivals, and packing the final draw list. These times sit inside the
  simulation and instances call. Stationary drops are packed as they are
  visited. The separate GPU water map pass can overlap this CPU work.
  `drop_maps` counts requested maps, maps stepped on this update, new
  starts, all retained drops, the moving subset and submitted instances
  including wrap copies. `drop_cpu` records the five times in ms. For a
  turn test keep the camera position fixed and use `/ws perf mark away`
  and `/ws perf mark base` after settling into each direction.
- The three longest intervals in each section include the largest measured
  GPU pass and CPU call when available, plus the camera height, pitch and
  planner limits. A positive pitch looks up. GC flags come from changes
  in collection counts between consecutive frames. Events on the same frame
  are leads for investigation. An individual event may have started earlier.

The built-in synthetic check exercises delayed queries, duplicate marks,
partial captures, missing samples, per-frame sums and comparisons. Real
recordings can contain private mark names. Keep them out of the repository.

## Reading a file

Use tab separation and decimal points. Group events by frame. The elapsed time
is when the result was collected. GPU timestamps arrive about six frames late
and ray totals normally arrive four draws late. The recording never forces a
GPU flush. Exclude partial frames at either end. Missing results are unknown.
The numeric columns a through f follow the names listed in each row, or a
single duration in milliseconds for a named timing.

- **frame** reports the interval between render starts, plugin render hook time
  and cumulative process collection counts. A collection near a spike is a clue.
  It does not identify who made the allocations.
- **cpu** and **update** timings may overlap across threads or nest in other
  timings. Worker and update events use the current render frame at completion.
- **gpu** is the existing per-pass plugin measurement. **detail** partitions
  that time. Never add the two together. A finish row covers the remaining
  interval until the parent ends. **missing** identifies gaps. Engine work and
  changes inside shared shaders cannot be separately timed here.
- **maps** includes a bit mask of refreshed levels and the current input counts.
  A zero mask counts as a reuse frame. Only positive masks count as refreshes.
- **shadow** gives the mask width and height, volume use, sharp shadow
  request, eye altitude in metres and whether flat far clouds are off.
- **map_policy**, when present, records the saved flat cloud scale, whether
  the distance fade is disabled, whether the nearest map skipped its scheduled
  rebuild, and the age of its weather in seconds. The optional fifth value
  `split_half` is 1 for preparation, 2 for publication and 0 otherwise.
  Split refresh requires the `WS_SPLIT_FINE` build symbol. The default build
  uses the original schedule and allocates no scratch layers for the split.
  With a stationary eye and stable weather, turn seven can draw the first
  half of the nearest domes into a 30 MiB scratch texture. Turn zero
  finishes the other half or falls back to a whole refresh if inputs changed.
  Map age counts from preparation. Only publication sets bit zero of
  `level_mask` for a split. Count both frames when comparing GPU cost.
  Use `tools/dome-compare.ps1 -Before <old> -After <new> -SplitAcrossFrames`
  to compare the two scissored halves against a whole draw on WARP.
- **rays** reports lines, samples and lines at the sample limit for near and far.
  The first ray batch contains both. Edge noise and sky fill run inside the
  rays. Compare marked intervals at the same view to estimate their cost.
- **ray_list** reports the number of nonempty batches, the largest requested
  list, total discarded requests and capacity per batch. These share the
  delayed source frame used by **rays**. Two batches can together exceed
  capacity with no loss. A ray hitting its sample limit is a different event.
  Older recordings omit these counters. Inspect discarded requests while
  looking directly up and again a fraction of a degree off vertical.
- **near_grid** reports, for each frame, what the near rays' sample grid follows:
  `ride_m` is the distance of the cloud it rides with (the median first cloud of
  the widest rays, read a few frames late), `corner_x` and `corner_y` where its
  first corner stands in pixels (0 to 16), `tolerance` how many display steps a
  square may differ by before it is cut, `ease` the work governor's factor on
  that (1 when there is room) and `moved_m` the camera's step since the last
  frame. While the camera stands the corner stands still, and while it moves or
  turns slowly the corner should creep. A corner that leaps between frames, or
  `ride_m` near 1 while in cloud, mist or fog, means the grid is riding with the
  wrong thing. `tolerance` above the Detail setting's (24 at Detail 1) means the
  governor is coarsening the near cloud.
- **ray_faults** shares the delayed source frame of **rays**. `began_inside`
  counts near rays that were started part way along their line and found
  themselves inside cloud there (they bring back the dark inside in place of the
  lit face) and `inside_m` their mean depth. `game_shaded` counts near rays whose cloud lost
  its sunlight to the game's own shadow maps. Looking up from open ground at
  cloud overhead it should be 0: nothing solid stands between that cloud and the
  sun. `not_numbers` counts near rays whose answer was not a finite number; the
  final lay shows the game's untouched picture wherever one reaches.
  To investigate flashing cloud, record 20 seconds of each: looking straight up
  with the mouse still, the same while turning slowly, looking at the sun through
  near cloud or rain, and the same views with Time speed 0.
- **shadow_maps** reports the game's six sun shadow maps in each frame.
  `good_by_game` is the game's own mark (bit 4 is the map from 900 m, bit 5
  the one from 4.9 km), `good` the mark handed on after RestingMaps.cs,
  `age_4` and `age_5` the frames since those two were drawn, `drawn_again`
  how often a resting map was asked for again. A mark by the game that drops
  on frames 3 and 7 or 5 of `turn_of_8` while the ages go on growing is the
  fault that makes the sky flash: `good` must stay steady meanwhile.
- **shadow_use** gives the pixels that use each of the six maps, as the game
  counts them. The game leaves out a map with fewer than ten.
- **flash** and **flash_whole** exist only in `/ws perf flash` recordings: the
  light of the finished sky picture, before exposure and bloom, for each of
  16 x 9 parts, by rows from the top left, times 1000, in the frame it was
  drawn. `tools/flash-report.py <recording>` names the parts that go back and
  forth and the recorded values that do so in the same frames.
- **planner**, **visits**, **tiles** and **levels** describe tree traversal and
  far map scheduling. **node_limit** reports creation of the last node in the
  budget. A full tile list ends traversal without a timeout. **cut** reports the first successful cutoff check. Compare those
  counters with the totals at the end of the walk.
- **view**, **direction**, **weather**, **settings** and **drawing** describe
  the camera and active render options. Altitude is relative to the planet's
  lowest ground. **memory** reuses the latest memory report. Age is in ms
  and -1 means the card reading was unavailable.

For a repeatable comparison, keep resolution, view and weather as steady as
possible. Give each interval 10–20 seconds and change only one control at a
time. Compare median and 95th percentile frame and pass times, plus refresh
frequency for intermittent passes. Omit launch and menu transitions. Recording
itself adds cost. Compare with a separate ordinary timing run if needed.

The offline check in `tools/perf-trace-check.ps1` uses software Direct3D.
It checks frame alignment and timing sums. It cannot predict hardware cost.

## Idle memory and settings checks

Rain and snow particle storage is allocated only when the renderer searches for
particles. Edge drips alone need only the shared lighting resources. After ten
seconds without rain or snow being requested, their buffers (about 60 MiB) are
released. Shared lighting is released once edge drips have also been absent for
ten seconds. Shaders and the field's motion remain ready. A shower returning
after that interval allocates fresh storage; a shorter gap keeps it. Drawing
rules, particle limits and shaders are unchanged. Driver memory readings may
lag resource disposal.

The once-a-second settings check compares saved values before formatting any
text. Changed values still use the same file format and synchronous atomic save;
this does not remove the cost of writing a genuinely changed setting. Failed
writes remain eligible for retry.

`python tools/perf-maintenance-check.py` needs Python 3 and the .NET 8 SDK
(`--dotnet <path>` selects another SDK executable). It compiles the actual settings
source against fixture definitions, checks save/restore and failed-write retry,
and measures allocations for unchanged checks. It compiles the rain lifetime
methods with disposable stand-ins to check the grace period and cleanup. It also
parses the C# sources. It does not build the plugin against the game, use Direct3D,
or establish visual equivalence or FPS gains. On Windows, build the plugin and
run `tools/settings-check.ps1 -RefDll <previous build>`, then use the existing
falling-drops and GPU-memory checks and a dry/rain/drips/dry in-game transition.

## Offline comparisons

Run each build in its own Windows PowerShell process. Use the same local
settings snapshot, camera, scene and resolution. Keep hardware runs short,
one at a time with the game closed. On the development machine, use the
project's card window and picture wrapper for hardware tests.

For a flight through thunderstorms at dusk, pass the following overrides to
the picture harness for place 5 with 5 weather steps. Use separate tags
such as `-before` and `-after`, with the same output folder.

```text
Sky.TestTrue=1,Sky.TestWide=2736,Sky.TestScene=10,Sky.TestWarm=8,Sky.TestFlicker=12,Sky.TestKeep=1,Sky.TestParts=1,Sky.TestMove=36,Sky.TestPan=0.3,Sky.TestDusk=1,Sky.TestHeight=1900
```

Compare the numbered PNGs from the two runs. With the output in
`docs-storm`, run this in the project folder.

```powershell
.\tools\compare-cloud-frames.ps1 -Before docs-storm\storm-before -After docs-storm\storm-after -Frames 12
```

Repeat the baseline first to check reproducibility. Look at any differing
frames and compare the same pass across runs. The first measured image is
excluded from the GPU timings, leaving 11 samples. A short run is a check
for regressions. Confirm any speedup in real play at the target resolution.

For a CPU-only test, run this for each build with its logic DLL path.

```powershell
powershell -NoProfile -File tools\cloud-interval-check.ps1 -PluginDll "$dll" -Measure
```

The test compares active dome, swell and anvil records from reused and
fresh intervals. Compare the printed hashes across builds too. It measures
managed bytes allocated per storm interval over 20 runs after warmup,
including worker threads. Retained scratch space and GPU memory are separate.

## Checking the cloud and lighting changes

Start with a separate build with deployment disabled. Use the compiled DLL
from `5a16235` as the reference. Keep both DLLs and all images outside the
installed plugin. Use a fresh PowerShell process for each check.

- Run `tools/state-check.ps1 -New` for the weather state, including the four
  humidity cases and the polar rows. Use the simulated weather for mist checks.
  A scripted storm does not reproduce the model's ground humidity.
- Run `tools/menu-check.ps1` without a reference DLL for the layout in both
  cloud modes and the order of the near and far rain controls.
- Run `tools/check.ps1` against the matching game shaders. A successful
  fallback that leaves out the surface sunlight override fails this check.
- In PowerShell 7, run
  `./tools/dome-compare.ps1 -Before $previous -After $candidate -PixelOnly`
  with the two DLL paths. The expected result is identical dome map pixels
  and unchanged raster coverage. This checks the work skipped within the
  pixel shader. It cannot measure how much time the card saves.
- Run `node tools/check-overlay-snow.js` to check terrain height, fading
  and snow luminance before texture storage.

### Snow comparisons

Use the candidate DLL for both pictures. With `tools/storm-check.ps1`,
pass `-Places 5 -Steps 5 -Live -SettingsFile $snapshot` using a private
copy of the settings. Give each run a different `-Tag`. For the first run
use these overrides with `-Set`.

```text
Sky.TestTrue=1,Sky.TestScene=17,Sky.TestAway=9000,Sky.TestHeight=3,Sky.TestPitch=6,Sky.TestSnow=1,Sky.TestLying=1,Sky.TestRain=0.5,Sky.TestDropsTrue=1,Sky.TestBlown=18,Sky.TestSunUp=26,Sky.TestSnowDiffuse=0,Sky.TestFlicker=3,Sky.TestWarm=5,Sky.TestKeep=1
```

Repeat with only `Sky.TestSnowDiffuse=1` changed. Repeat the pair with
`Sky.TestScene=18` and `Sky.TestRain=0` for dry blowing snow. Compare the same
frame number in each pair. Check shaded flakes, distant curtains and drifting
snow against the ground. Sunlit flakes and nearby lamps should retain their
colour. These short runs are for visual inspection.

### In-game checks

- Fly toward the same snowy ridge at sunset with a dry slope, wet ground
  and white painted blocks in view. Cross the 30–70 km terrain adjustment
  and the former 1.5–4.5 km transition in both directions. Watch for flashes,
  dark bands and colour changes on wet reflections. Repeat with the sun up.
  Check a lamp beside a white hull as well. The brightness control still
  estimates snow from pale surface colour.
- Compare `Flat far cloud from (x)` at 0.5, 1 and 2 on two planet sizes.
  At 1 the fade spans about 0.84–1.9 planet radii from the camera. Leave
  `Far map reach` unchanged and let cached tiles refresh between trials.
- Record level flight, a straight-up view, a downward view near cloud base
  and a fast climb through the horizon. Repeat in clear sky and overcast.
  Use separate performance marks. Check the planner during turns and rapid
  altitude changes as well as frame times. Inspect the horizon for gaps,
  rings and late tiles before accepting any reduction in background work.
