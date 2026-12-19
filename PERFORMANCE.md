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
  **rays** reports lines, samples and lines at the sample limit for near and far.
  The first ray batch contains both. Edge noise and sky fill run inside the
  rays. Compare marked intervals at the same view to estimate their cost.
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
