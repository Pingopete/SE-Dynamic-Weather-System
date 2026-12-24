# The test

`/ws test`, or RUN TEST on the PERFORMANCE page, starts the one test there is.
Opening any menu ends it, and so does `/ws test stop`. Nothing is chosen. It takes some
2 minutes and 20 seconds, and a line at the top of the screen says what is going on,
what to do and how long is left: stand still, but for one part of 15 seconds in
which you walk and look round as you like.

1. **Clean timing, 20 s.** Nothing is recorded but the time of each frame, into
   memory laid out beforehand: no card timers, no rows, no file, no log.
   **The speed comes from here and from nowhere else.**
2. **What each part costs, up to 72 s.** Parts of ours are left out in turn, and
   rows of the PERFORMANCE page held at their lowest, with a few card timers.
3. **Everything in detail, 15 s, standing still.** Every pass, job and state.
4. **The same for 15 s while you walk.**
5. **Clean timing again, 10 s:** has the session got slower meanwhile?
6. **How things stand**, without waiting: the card's memory and what was pushed
   out of it, a few timings that show it, stopped parts, settings and what changed
   in them since the last test, planet, weather, versions, hitches in the log.

At the end the chat gives one line: frames a second, the largest finding and
where the report is. In `%APPDATA%\SpaceEngineers\WeatherSurfaces\tests` are the
report in plain words (`test-<time>.txt`, the worst finding first) and
one packed data file (`test-<time>.tsv.gz`). The newest ten tests are kept;
only files that this test has written are ever let go. Recordings made
before there was this test stay in `perf`.

Leaving the world, dying, a menu, a shader reload, a hot reload, a lost device, a
part of the plugin stopping on an error and moving a row of the page end the test.
Everything is back on, and what there is is written. No setting is ever written,
and the weather's clock stays as it is: the report says loudly when it stands still
or runs fast. Prefer the speed you play at. Moving clouds make the figures of
part 2 a little wider, and that is told by their +/-.

The report says what the recording itself cost: parts 2 to 4 with everything on
against the clean parts. Where figures do not add up, it says which not to trust.
With no test running, all of this costs the read of one flag.

`node tools/perf-report.js <test-....tsv.gz>` prints the long report, pass by pass,
and with two files holds them against each other. It reads the old recordings
too. `tools/flash-report.py` reads the light of the picture.

To record something new in every test, add a line to `PerfRows.cs`: a row of
figures each frame or each second, or a sentence for the report. The table of what is in
the file stands at the head of `PerfTrace.cs`.

`tools/one-test-check.ps1` runs the whole test on a made-up clock with
made-up frames, ends it in every way there is, and counts that the clean parts
ask no card timer, write no row and make no memory. `tools/frame-test-check.ps1`
looks at the schedule and the sums against made-up tests with known
answers, and that the game still has the two methods the limit rows hook.
They cannot show what the card saves or how the picture looks while a part rests.

## What each part of ours costs

Part 2 leaves parts out for a little over a second each. No setting is touched and
no shader is changed or rebuilt. What falls, and the drops on glass, are looked at only while
something falls. (Until 23 December 2026 there was a separate frame test with finer parts.
The measurements below that name flights were made with it.)

| Left out | What rests |
| --- | --- |
| Surface effects | Wet, snow and dust on the ground, on blocks, characters and glass, with their rain shelter |
| Lighting: all of ours | The sun's colour and the sky's light worked out for each lit pixel, the bounce light read there, our sky light and mirrors. The game's own surrounding light is worked out in their place, so the figure is the difference |
| Bounce light refresh | Bringing the lattices up to date. The last ones are still read |
| Cloud drawing | Near cloud rays, the far cloud map and the rain in the air. Their last picture is still laid over the world |
| Cloud maps refresh | Redrawing the cloud maps. The last ones are still read and still move with the wind |
| Air grid | Working out haze and light shafts. The last grid is still read |
| Rain in the air | Far rain, dust and drifting snow. It is inside cloud drawing too |
| Falling rain and snow | Drops and flakes close by, drips from edges, and the copy of the screen they bend on every second frame |
| Glass drops | Moving the drops on glass and visor, their water maps, the effects on panes and the visor's own picture |
| Everything of ours | All of the above, the cloud shadow on the ground and laying our sky over the world |

The lighting trials work through numbers the lighting shader already
tests each frame: a share of zero for the sun by place, a slab radius of
zero for the sky by place, and unbound buffers and pictures for the
bounce light and our sky light. The parts that keep something from frame
to frame (lattices, cloud pictures, maps, air grid, water) skip their
work and keep what they have, so the picture comes back at once. The
full hold after such a part is half a second longer and its first 850 ms
are dropped.

With everything of ours off, these still run: the plugin's work on the
game thread and its workers, handing constants, room maps, the ground
record and rain shelter to the card, the branch in each shader that
chooses to do nothing, the moon's shadow at night and the recording
itself. The game's own air and clouds are not put back. An unmodified
game would cost a little more than that figure says.

### How the figures are made

The holds last 1.2 seconds each: the full picture, a part off, the
full picture, the next part off, and so on, then the same parts in the
opposite order. The first 350 ms and last 150 ms of every hold are
dropped. A hold counts by the mean time of the frames left. Frames over 1.75
times the hold's median are left out as hitches while they are few (no more than
two, or one in twenty). Long frames that keep coming, every eighth for instance, are the
picture's own cost and stay in. A hold needs eight frames.

A part's saving is the mean of the full holds on either side of it less
its own hold. Each part has two such trials and the table gives both.
The same sum with a full hold in the middle, where nothing was left
out, measures the noise. One trial can be out by the largest of those
but a twentieth. The +/- of a part is that over the root of two, or half
of what its two trials differ by, whichever is more. **A saving no
larger than its +/- is given as "no clear difference".** On made-up
tests with nothing saved, 7 trials in 280 were called a difference.

That sum is done three times, and the table gives all three.

- **Saved** is the judged figure. For each part of ours it is the
  card's time in the parts of the frame where its work is done (By:
  card): the lighting trials in "game lighting", clouds, maps, air grid
  and rain in "our sky", surface effects in the two object parts (terrain
  in the older objects and foliage), bounce light refresh and glass drops
  in setup and the end of the frame. "Everything of ours" is judged by
  the whole frame's time (By: frame). A part whose card times are
  missing falls back to the whole frame.
- **Frame** is what the whole frame's time fell by. It is the
  cross-check.
- **Drawing** is how much less the drawing thread worked.

The reason is the noise. In three real one-minute recordings at a fixed
view (flights 195858, 071410 and 063926) the same null sum came to 0.7
to 1.6 ms for the whole frame. It came to 0.04 to 0.12 ms for game
lighting and about 0.1 ms for our sky (1.5 ms in one flight). The two
object parts together gave 0.15 to 1.1 ms, and setup with the end of
the frame 0.01 to 1.6 ms. Judged by the whole frame, the air grid, the
cloud maps, the shadow mask and every lighting part would mostly read
"no clear difference". Expect a +/- near 0.1 ms for lighting and sky
parts and a wider one for surface effects, bounce light refresh and
glass drops. Those figures are from recordings of the materials test,
15 null sums each. The frame test's own first runs in the game (21 and 22 December) gave 0.24
to 0.30 ms for most parts.

The "from:" line under a row names the parts of the frame that moved
most, wherever they are. If a part of ours shows there outside the
parts it is judged by, the list in `FrameTest.cs` is wrong for it.

A trial is not counted if the view turned by more than a degree, the
camera moved faster than half a metre a second on average, the rain or
cloud at the camera changed by more than 0.05, the picture changed size,
or the part said it could not rest. Only that trial is lost. The others
stand. With one trial left the row says so and its +/- is wider.

Read it with these limits in mind.

- The parts overlap. Never add savings up. "Everything of ours" is the
  measure of the whole.
- A frame held up by something other than the card does not get shorter
  when the card saves time. That is the frame cap, the drawing thread,
  the game thread, or VSync holding frames to the screen's refresh. The
  parts of ours are still measured, since they go by the card's own
  time. The chat then says that the frame cannot show them, and gives
  "everything of ours" by the card's time too. Read them as time on the
  card and not as frame rate. The Waits column shows how long the
  drawing thread still waited for the card with the part off.
- While the card holds the frame up, work taken off the drawing thread
  only makes it wait longer in Present. The Drawing column and one line
  in chat show it. It starts to count once the card's savings bring the
  frame down to what the drawing thread needs.
- "Lighting: all of ours" puts a cheaper path in place of what it
  leaves out. Its figure is the difference and not the full cost of the feature.
- Bounce light refresh and glass drops are judged in setup and the end
  of the frame. Those two parts also hold the card's idle time. If the
  card is not the limit their saving turns into idle time and reads as
  nothing.
- The frame time is the time between two frames starting on the drawing
  thread. The ledger is the card's own clock. The two agree when the
  card is what holds the frame up.
- The test needs our sky to be drawn. In space the view is not recorded
  and every trial reads "the view is not known".
- A running weather clock moves the clouds during the test. That widens the
  +/-. A clock that stands still hides what the moving weather costs, and the
  report says so loudly.

### A frame cap

A frame cap holds the frame to an even pace, whatever is left out. The
owner's graphics driver holds every game to 117 FPS, and the game does
not know of it: the drawing thread then stands in Present as if it
waited for the card, and the card stands idle at the end of the frame.
With everything of ours off, the frame at the base came down to 8.5 ms
and stood there.

- **Only "everything of ours" comes up against the cap.** The time the
  card stood idle is counted as saved (By: uncap). It is what the first
  and the last part of the frame grew by, since nothing we leave out can
  make them longer. The chat and the table name the cap, give the idle
  time and say what the card could draw without it. Flight 052911: the
  frame fell by 7.97 ms, the card stood idle for 1.6, so 9.60 saved.
- **The cap holds the full picture up too.** What the parts save on the
  card then turns up as idle time and the frame does not get shorter.
  Where over half of it does, the verdict is "a frame cap outside the
  game" and not the card. A plain recording has no trials to tell this
  by and still says the card.

An update of the game that takes a quarter of a second, or comes that
long after the one before it, is a pause or a stall. It is left out of
"the game thread takes X ms of each Y", and the line says how many were.

### The ledger

Eleven parts cover the frame on the card from its first command to the
next frame's first. Each begins where the one before ends: setup, older
objects and terrain, newer objects, decals, foliage and what is hidden,
resolve before lighting, moon and cloud shadow on the ground, game
lighting, between lighting and sky, our sky, end of the frame. Time the
card stands idle waiting for work is in the first or the last. "Not
measured" under the ledger is the frame time less their sum. It is near
zero when the card is the limit. `tools/perf-report.js` prints the
ledger for every recording, marked section by marked section.

## What holds a frame up

While a test runs, two rows a frame say where the time went
off the card.

- **limits** has the drawing thread's time at work (`draw_ms`), its wait
  in the game's Present (`present_ms`), its wait at the first list handed
  to the card (`stall_ms`), any other wait between two frames
  (`between_ms`), the game's frame cap and the VSync setting. The game
  times its own drawing thread. Our two clock reads round Present split
  the wait. They run only while recording.
- **game** has the time between two game updates, how long the last one
  took, the workers' time in it, and whether frames wait for updates.

The verdict uses means over the full picture. The card holds the frame
up when the wait for it (Present and stall) is at least 5% of the frame
and half a millisecond, and no smaller than the other waits. Otherwise a
wait between frames of that size is the frame cap if the frame time is
at the cap, or the game thread if frames wait for its updates and come
at its pace. Otherwise it is the drawing thread. (In a frame test the trials
can tell a cap outside the game from the card: see "A frame cap".) This is a
rule of thumb. A driver can also make the drawing thread wait inside an
ordinary call, and that time counts as drawing here. Check it against
the ledger: a card busy for the whole frame is the limit.

The limits row of a frame carries the Present of the frame before it,
while the frame's own interval covers its own Present. Over a hold the
means agree. One frame's row does not add up to that frame's interval.

The report makes a check under the verdict: drawing plus waiting for the
card plus other waits, against the time the frames took. They should
agree within 0.3 ms. If they do not, the table says so in capitals and
the verdict is not to be trusted. The same line gives the wait for the
card with everything of ours off. If the card is the limit and that
wait is still long, the game's own drawing fills the card. If "the
drawing thread" is the verdict while the ledger shows the card busy for
the whole frame, the driver is making the thread wait somewhere other
than Present, and the "FPS with a card that took no time" figure is
too low.

## What each row of the PERFORMANCE page saves

Part 2 of the test holds rows of the PERFORMANCE page at their lowest
step for a second, against the settings as they are, twice over. No
setting is written. There is not time for every row: those that
have waited longest since they were last measured go first, so a few
tests go through all of them. A row that is at its lowest already is left out.

What each row last saved stands at its right end in the menu. That is
kept in `perf\levels-last.txt`. A row that could not be counted keeps the
figure it had.

What the rows save by measurements outside the game, on an RTX 5080 at
3840 x 2160, 22 December 2026. Those marked (e) are estimates, from what
the part takes in the owner's own frame test of that night (15.8 ms).

| Row | Steps | ms saved at each step | What is lost |
| --- | --- | --- | --- |
| Bounce and sky light | a quarter | 0.13 to 0.50; over grass 0.36 to 0.50; nothing where too few pixels fit together, or where nearly all is sky | a trace of grain on fine bumps, and grass in shade a little softer, seen only enlarged |
| Bounce light updates | every 2nd, 4th, 8th | 0.20, 0.30, 0.35; in the game 0.28, 0.41, 0.48 (e) | the light follows a changing sky up to 8 frames late |
| Rain volume refresh | every 2nd, 3rd, 4th, 6th, 8th | 0.08, 0.14, 0.18, 0.19, 0.19 in heavy rain; 0.15 to 0.28 in heavy snow; 0.01 to 0.03 with a shower far off; nothing without | a slight unrest where rain meets the ground while you move |
| Rain volume detail | three quarters, half, three eighths | 0.05, 0.18, 0.20 in heavy rain; none, 0.03, 0.04 with a shower before you; while snow blows over the ground every step is as the first | small dark marks along the horizon and beside posts in rain, a shower's edge a little softer |
| Rain volume depth | fine, medium, coarse | none, 0.03, 0.10 in heavy rain or snow; 0.02 to 0.04 with a shower far off | sheets of a curtain far off a shade lighter or darker in places, seen only side by side |
| Air and haze | every 2nd, 3rd, 4th | 0.21, 0.27, 0.31 of 0.41 on average; the frame that works it out costs as much as ever | shafts beside moving ships come up to 0.05 s late |
| Haze depth | 96, 64, 48 sheets | 0.10, 0.20, 0.25 of 0.41 | haze a trace brighter, shafts near the camera a little softer: 1 to 2 steps of 255 |
| Haze detail | 240, 160, 120 across | 0.06, 0.09, 0.10 of 0.41; it is there for the memory | narrow shafts a little softer: 1 step of 255 |
| Sky light updates | half rate, a quarter, an eighth | 0.14, 0.21, 0.25 (e) | the light follows drifting cloud in small steps |
| Far cloud refresh | half rate | at 100 m/s over a field of heaps 0.8; among heaps 0.6; low under a storm 0.5; low under heaps 0.2; on foot 0.2; nothing standing still | edges of cloud a trace softer while you move, seen only enlarged. "Quality against speed" leaves this row at full |
| Grids with own light | 4, 3, 2 grids | 0.11, 0.19, 0.28; a third of that with bounce and sky light at a quarter | ships left out are lit as if in the open: rooms too bright |
| Cloud coarseness | coarse | 0.2 to 0.4 | small steps at the rims of cloud, most against a bright sky |

The section "Rain drops on glass" stands apart: its four rows are there for
the card's memory, the quality slider leaves them alone and
the test does not hold them. Windows have up to three sets of
maps, one round the other: to 1.85 m, to 5.3 m and to 15 m from the
camera, each with drops 2.85 times as large as the one inside it, three
maps to a set. The visor has a map of its own.

| Row | Steps |
| --- | --- |
| Rain drop map size | full (3072 pixels across), five sixths, two thirds, half, a third (1024), a quarter (768), a sixth (512) |
| Distant drop map size | as near, the same steps, an eighth (384); for the two outer sets, never finer than the row above |
| Sets of drop maps | 3, 2, 1 |
| Drops fade from | 10 m down to 1 m |

MB of the card's memory saved, by Windows' own count, after a move in play
(windows' maps alone, 324 MB with everything at full; at each step it came
out as counted from the sizes, to the megabyte). The visor's own map, 16 MB
at full and 1 at the least, comes on top:

| | five sixths | two thirds | half | a third | a quarter | a sixth | an eighth |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Rain drop map size | 99 | 180 | 243 | 288 | 304 | 315 | |
| Distant alone, near at full | 66 | 120 | 162 | 192 | 203 | 210 | 213 |
| Distant alone, near at half | | | 243 | 273 | 284 | 291 | 294 |

2 sets save 108 and 1 set 216; fading from 4 to 2 metres 108, from 1 metre
216; fading from 5 metres or further saves none with 3 sets. Below half
there is little left to save: a third gives 45 MB more, a sixth 27 more.

In heavy rain a step of all windows takes the processor 6.7 ms at full,
spread over its threads, and the frame waits 3.1 for it. No size of map
changes that, for the drops are worked out all the same. Fewer sets do: 2
sets 5.4 and 2.6, 1 set 5.4 and 2.0; fading from 4 to 2 metres about 5.4
and 2.35, from 1 metre 2.3 and 1.15. (With other programs busy: good to
half a millisecond.) The card's share a frame is 0.27 ms at full, 0.20,
0.16, 0.13 at half, and 0.10 at a third and below. (The quickest of three
rounds, with other jobs on the card; reading the maps in the picture is
not in it.)

Reading them in the picture, 3840 x 2160, alone on the card, two runs: with
panes filling the whole view the glass takes 0.93 ms at full and the same
at half, but 1.07 at a third and below, for the softer reading; with a row
of windows in part of it 0.50 and 0.57. So with glass all round, the steps
below half take the card a little MORE time than half does. They are there
for the memory. (Three sets of maps that can each be of another size cost
0.09 ms at the defaults as well, with panes filling the view: 0.84 before.)

The drops themselves stay the same ones at every size; what changes is how
they are drawn. Down to half each is drawn to suit coarser pixels. Below
that nearly every drop is smaller than a pixel, and no height helps: drawn
small it blinks as it slides, drawn large enough to be seen it covers many
times the glass it should. So there every drop is given a round of two
pixels at least, and only so many are drawn as leave about as much of the
glass under water: the larger ones first, and each from first to last or
not at all. In light rain that leaves 1.0 to 1.7 times the glass under water
that full has, in flight at 60 m/s 2.3 to 3.2 times, but lying so flat that
only a few wide streaks are seen of it. The overlay reads such a map more softly (nine pixels for
four), so that a drop is round and slides without a step. (The fits:
`tools/drop-size-fit.js`, `tools/drop-soft-fit.js`.) What is lost is
detail: a pixel of the near set is 4 mm at a third and 8 at a sixth, and
of the outer set 88 mm at an eighth, so at the lowest steps drops become
soft beads and smears. The visor stops at a quarter (512).

With 2 sets the middle one is left out and the outer one, its drops made
0.6 times as large to stand in for it, begins where the near one ends; so
drops are seen as far off as with 3. With 1 there is only the middle one,
finer in the same way, and drops end at 5.3 m.

The other way, leaving out the outermost, was drawn as well: glass past 5
metres then stands bare in heavy rain, which is seen at once along a row
of windows, and it saves the same memory. That much is what the fade row
is for.

A set wholly beyond the end of the fade is let go of. A set that comes in
is made and filled before anything of it is seen, then grows out from the
one inside it within 0.6 s; one that goes shrinks away first. Between two
others it begins a fifth of its scale further out than the inner one ends:
the overlay blends two sets at a place, not three, and without that there
was a dry ring at 1.85 m for a tenth of a second.

Going over to another size costs about a millisecond once on the drawing
thread (4 the first time) and 0.3 to 1.5 on the card, one set a frame. The
sitting drops are then drawn afresh, a map a step, so that what is seen
after a quarter of a second is the new size and no leftovers of the old;
trails take four seconds. The driver keeps the old maps for itself until
it is told to give them back, which is done once, half a second after a
move: one frame may be held up by it. Until then the card holds both.
Measured by Windows' own count, what is said to be saved is saved.
(`tools/overlay-check.ps1 -Only drop-sizes` and `-Only drop-rows`)

"Quality against speed" goes by the last column, the least visible first:
what is only refreshed less often comes first ("high", "good"), soft light
for a quarter of the pixels from "medium" on, most rows at or near their
lowest at "low", cloud coarseness and grids with own light at their
lowest only at "fastest". Far cloud refresh stays at full at every step: until
23 December 2026 it cut far clouds off in steps by day. That is mended, so half
rate can be set by hand; the quarter, still cut in straight lines close
overhead, is no longer offered (a setting saved there counts as half). The savings do not
quite add up: where fewer pixels read the light, fewer grids in it save less.

At full quality the same picture has become cheaper as well. All pixels now
ask for the soft light by a quicker way, the same to the last bit: 0.38 to
0.90 ms less (`tools/light-check.ps1 -What few,lean -Hardware`). That is why
"half" is no step of that row any more: it saved 0.01 to 0.3 ms.

Haze and light shafts as well: the same picture (at most a step of 255 off)
now takes 0.41 to 0.45 ms where it took 1.57 to 1.61, and 70 MB of the card's
memory where it took 112 (75 for 160 by Windows' figure), with a thunderstorm
near 98 for 169. It is worked out by one go of the card for each line of sight
in place of a draw for each of 128 sheets. The saving is there at every step,
so the rows for haze have less left to save than they had.

Before the haze and the rain (below) became cheaper, the owner's view at the
base in heavy rain came to about 15.0 ms at "full" (from 15.8), 14.4 at "high",
13.2 at "good", 12.4 at "medium", 12.0 at "low" and 11.6 at "fastest". These are
sums of the table and not a measurement of a frame: `/ws test` there is
the judge.

The two together, measured in one build against the one before them (night-coming
46d955d), in turn, the card alone, 3840 x 2160, 23 December 2026, everything at
full. The quickest of the frames, ms, and in brackets the middle one:

| View | Haze before | Haze now | Rain before | Rain now | Saved together |
| --- | --- | --- | --- | --- | --- |
| Heavy rain under the deck | 1.68 (1.73) | 0.43 (0.44) | 1.60 (1.65) | 0.51 (0.54) | 2.3 (2.4) |
| Under a storm at sunset, a flash lit | 1.67 (1.72) | 0.45 (0.60) | 1.65 (2.42) | 0.32 (0.95) | 2.5 (2.6) |
| No rain (scattered cloud) | 1.63 | 0.43 | 0.16 | 0.12 | 1.2 |

In a run in which nothing is waited for between the parts, as in the game, the
rain went from 2.09 to 0.53. All of our sky under the deck takes about 6.7 ms
there now, and took about 9.3. The time without rain was taken partly beside
other work on the card. So "full" at the base should come to about 12.6 ms. The
lower steps gain less than that, since the rows for haze and rain have less left
to save (sums, not yet measured in the game).

### What the rain volumes cost, and why less than before

Far rain, snow curtains and dust in the air took 1.37 ms at 3840 x 2160
under a heavy rain deck. By leaving out one part at a time: the light on
the rain about 0.73 (the shadow maps 0.22, hills 0.18, sky light 0.14,
cloud shadow 0.09), the sheets that gusts make 0.14, roofs and ground
overhead 0.13, dust and drifting snow 0.04. All of it was worked out at
every step of every line. What changes over hundreds of metres now stands
in a coarse grid before the camera (`Shaders/CloudDrawRain.hlsl`, 107 x 60
columns of 68), new in every frame, in 0.04 ms; the walk reads between its
places. The quickest of twenty, old and new in the same run, RTX 5080:

| View | Before | Now, full | All three rows at their lowest |
| --- | --- | --- | --- |
| Heavy rain under the deck | 1.37 | 0.38 | 0.15 |
| Heavy snow | 1.29 | 0.46 | 0.16 |
| Heavy rain at night | 1.19 | 0.38 | 0.15 |
| Before a rain front | 0.32 | 0.14 | 0.09 |
| A shower 9 km off | 0.39 | 0.13 | 0.07 |
| Under the deck at 600 m | 0.44 | 0.11 | 0.08 |

Over ten moving pictures at 3840 x 2160 the new one is within two levels of
256 of the old, before a front within eight (0.11 on the mean). Measured a
second time, in other views: 1.55 to 0.38 and 0.16 in heavy rain, 1.49 to 0.38
and 0.16 in heavy snow, 1.26 to 0.37 and 0.13 at night. In fair weather and
from high up the grid costs 0.02 to 0.03 more than there was before.

The lower steps keep pictures on the card. At 3840 x 2160, counted from the
code: bounce and sky light at a quarter 27, wetness 66,
rain volumes 11, so about 105 MB with all of them down. (Air and haze keeps
nothing more, since 22 December 2026: it was 177.) They are let go
within half a minute of going back to full quality, but for the rain's 11.
The rain's coarse grid (10.5 MB) and the gusts' noise (4) are there at full too,
the grid from the first rain on.
At full quality it is 3.5 MB more than before. Where the card's memory is
already full that can cost more than the row saves: look at the frame time
for a minute after moving a row, not only at once.

The test's report says how the page stood. Compare only tests with the same.

## What was pushed out of the card

When the graphics card is over-full, Windows moves something into the
PC's own memory, also a texture that every frame needs, and drawing with
it then takes about ten times as long. DXGI does not say so. `CardGauge.cs`
asks Windows' own count for this process once a second (0.002 ms, on the
memory thread):

- Recordings have a `card_memory` row beside each `memory` row: bytes
  pushed out, our bytes on the card, our bytes in the PC's memory, what the
  whole card holds, its size, and what the game may fill with textures. -1
  where it could not be read. `perf-report.js` sums the first and the
  fourth.
- The test's report says it, and warns when over 100 MB was out.
- The log has a line when over 100 MB is out for three seconds and one
  when it is over, never more than one a minute.
- The PERFORMANCE page says it now.

"Pushed out" is what lies in the PC's memory, less what was put there on
purpose, of what is being drawn with: a thing that lies idle is in neither
figure. A card is full before nothing is left: here Windows began to push
at 13.9 to 14.4 of 16.0 thousand MB (measured), so room is reckoned to
seven eighths of the card, or to the most it was seen to hold.

The test also times the ground, reads at random places of the ground arrays and
some thirty other large textures: about 0.02 ms on the card, over 0.10 in the PC's
memory. It lowers nothing and moves nothing. (Until 23 December 2026 there was a separate
memory test that made the ground arrays anew.)

**Game texture memory** on the PERFORMANCE page lowers what the game may
fill with single textures by 1 or 2 GB, live and both ways (GameTextures.cs).
It is no part of "Quality against speed" nor of the test: it saves
nothing by itself and is there to keep the card from over-filling.

## Wetness on blocks, step by step

`tools/wet-check.ps1` draws a made-up base and five ships as the game
draws blocks, with the real overlay and the real maps of the fall. Without
`-Time` it holds every step of "Wetness and rain shelter" against full
quality, standing still and on the move. With `-Time -Hardware` it gives
the card's time for each step and for each part left out, and with
`-Only light` the bounce light read by the number of grids with light of
their own. It costs 1.34 ms at full quality and 0.89 at the lowest step
(0.97 while walking and turning), of which 0.25 is the drawing itself
(22 December 2026, 3840 x 2160). About 0.15 of the 1.34 is the step along
the floor that keeps ribs and shut rooms dry in a gale; kept wetness spares
most of that too. `WS_WET_GALE=2.6` in the environment has the check blow
such a gale, and "the shelter changes" turns the rain to come from another
side between two frames: after the row's own number of frames nothing of the
old may be left. About half of what the lowest step saves
is on blocks that other blocks are drawn over afterwards; where the game
draws few of those it saves nearer 0.16. In the one frame after a jump it
costs 0.09 more than full quality.

What has landed on the blocks is summed since 23 December (`WetField.cs`):
a byte to a quarter of a block of air for each grid near by, by fifteen
ways of the fall one after another, 45 s to wet and 135 s to dry. The
surfaces read eight places of it and not the maps. At the owner's settings,
alone on the card and in turns with 2adbff8: 0.80 ms a drawing, 1.31
before. Keeping it takes 0.027 ms a frame (0.06 at the most) for four grids
while it rains, and nothing when it does not. It holds at most 24 MB, and
2 MB of maps: 9 MB for a base of 44 x 14 x 44 blocks and three small grids,
26 for the six grids of the timing. A grid there is no room for, or that has
only just come, asks the maps as before, at the old price. The figures of
the steps above are older; with the sum, every second frame saves nothing
any more (0.83 to 0.86 against 0.81 to 0.83), every fourth about 0.08.
So the row was taken off the page, and it always stands at full.
`-Only stand` draws a gusty minute at 0, 5, 12 and 25 m/s before and now
(`stand12` one of them, `standcost` only the price of keeping it).
A grid over some 128 000 cells of box has it by half blocks, one over a
million none: a place as wide as a block let the rain in through a wall a
quarter of a block thick. `-Only standdoubt` has two huts of such walls, the
same minute in a wind that wanders, and grids that change places in the list.

Everything a shader could ever need at once decides how many pixels the
card works on together, whether that part is ever run or not. The old rain
lines were passed by and still made the overlay a third dearer. Look at the
registers `wet-check` prints when the overlay grows.

## Puddles: edge, wet margin, wind and the rings of rain

Four sliders on the Surface page, all at 1 as built in since 23 December
2026, and none of them on the Performance page: "Puddle edge roughness",
"Puddle wet margin", "Wind ripples" and "Puddle ripples" (the rings). 0 is the
look of before, and costs what that did. What water takes in the overlay at
3840 x 2160 with the whole picture ground or deck, alone on the card:

| What is on | ms |
| --- | --- |
| As before | 0.074 |
| Edge | 0.10 |
| Edge and margin | 0.11 |
| Edge, margin and wind | 0.12 (0.13 on nothing but water) |

The rings take 0.11 to 0.13 more in middling to heavy rain with puddles over
half the view, looked at flat (0.14 to 0.16 over two thirds of it, seen more
from above): 0.06 to 0.10 is the rings themselves, 0.04 to 0.06 the lighting,
which draws the mirrored picture out far off (up to eight readings), and 0.011
the small copy of the picture it reads for that (RingMirror.cs, some 4 MB, made
only while it rains and such water is in view). From the big picture it was
0.18 to 0.23, and grainy on bright windows at night. Nothing when it is dry.
In WS_ShownSpread leave the number of readings one the card works out: with a
fixed one the whole lighting got 0.07 dearer, dry ground too. Each figure is from its own branch; the four
together have not been timed.

## Moonlight, step by step

At night two of the timed parts belong to the moon: "shadows by moonlight"
and "cloud and hills before the moon". Nothing of a shadow is ever older
than the frame, so doors, rotors and ships throw it where they are. What is
spared is looking at every pixel: one look goes into each square of four by
four, and only where neighbouring squares differ, at the edges, are pixels
worked out, half of them, eight joined to one. Only the shadow of cloud and
far hills is carried on for some frames, moved with the camera. It is worked
out whole again after a jump, a pause, a change of the clock, and in every
frame when Time speed is so high that the weather's clock goes on by more
than 0.07 s in one.

`tools/moon-check.ps1 -What "move:<folder>;card"` holds it against the first
way (`tools/moon-shadow-was.hlsl`), frame by frame, at a made-up base with
moving doors, a rotor, a man and a ship; `save=0,12` writes pictures of those
frames. Times count only when it has the card alone. `Sky.TestMoonCloud=1`
with `Sky.TestShadow=1` does the same for the cloud in storm-check's pictures
(`WS_MOON_CLOUD_WAS`: the path of `tools/moon-cloud-was.hlsl`).

"Moon shadow sharpness" (Lighting page, 0 to 2, built in at 1) sets how much
is done for the edges. At 1 and over the shaders are the same; over 1 they
draw for a narrower moon. Under 1 the looks into the squares are spread and
joined into a smooth picture of their own, a quarter instead of half of the
pixels are worked out, and those count for less and less. At 0.35 and under
none is worked out by itself. Milliseconds at 3840 × 2160, alone on the card:

| | 0 | 0.25 | 0.5 | 0.75 | 1 | 1.5 | 2 |
|---|---|---|---|---|---|---|---|
| Base, standing | 0.149 | 0.147 | 0.203 | 0.209 | 0.250 | 0.246 | 0.244 |
| Hangar | 0.156 | 0.155 | 0.201 | 0.209 | 0.270 | 0.259 | 0.247 |
| Grass | 0.191 | 0.190 | 0.264 | 0.272 | 0.295 | 0.294 | 0.293 |
| From sun to moon | 0.261 | 0.259 | 0.375 | 0.380 | 0.482 | 0.475 | 0.474 |

`move:<folder>;card;sharp=0,0.5,1,2` goes through such values by turns in
place of the comparison: the time of each, and with `judge` what changes in
motion; `save=0,12` writes pictures, `film` every frame at half size. (Through
`card.ps1` a moon-check with `move:` shares the card even without
`WS_CARD_SHARE`; for times give `card.ps1` a script that starts it.)

At 0, small faces with small shadows on them, a few squares wide, shimmer
faintly while the camera moves: places whose light goes up and straight down
again are 0.14 % of the picture walking past the base, against 0.04 % at 1
and 0.08 % with every pixel worked out by itself. At 0.8 it is 0.05 %.
Twice as many looks (0.03 to 0.05 ms more) did not mend it.

## Checking cached rain paths

The game's shaders have no fine trace any more (`FALL_BY_MAPS` in
`Shaders/FallLeft.hlsl`), and the four tests that compared it
with the maps are gone. What follows is about the checks, which still have it.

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
weather each time. Allow a few seconds after loading or
structural changes. Compare both rain-path deltas and the neighbouring full
frame times. Check windward walls, open doors and a ship moving off its pad.

## Checking the nearest cloud map

Run `/ws test` and walk or fly in part 4. At normal weather speed the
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

## Comparing two tests

Run the report locally with Node.js once a test has ended. Pass one
recording for a breakdown or two in reference and candidate order. The tool
reads the files twice and prints to the terminal. It does not upload a log.

```powershell
node tools/perf-report.js "$flight"
node tools/perf-report.js "$before" "$after"
node tools/check-perf-report.js
```

Each part of the test is a section (in old recordings each mark). The report
skips the frame on which a part begins. It associates delayed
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
  including wrap copies. `drop_cpu` records the five times in ms. 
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
  the distance fade is disabled, whether the nearest map was left as it is in
  this frame, and how many seconds of the weather lie between now and the
  moment it was drawn for. The optional fifth value `split_half` is 2 when it
  was brought over, 1 when pieces of it were drawn and 0 otherwise.
  Since 23 December 2026 one map at a time is drawn again, in pieces over
  several frames and off to the side, and brought over whole
  (`CloudMapWork.cs`, `CloudMaps.Jobs.cs`). The nearest is begun again when it
  has got 0.175 s old on the weather's clock (`MapWork.FineAge`), each wider
  one at twice the age of the one inside it. Only the frame that brings a map
  over sets its bit in `level_mask`; the frames before it carry the work.
- **weather_shown** has the weather as this frame shows it at the camera
  (`AsShown.cs`): how far the moment it shows is behind the one at which the
  frame was begun, in milliseconds (never over 40, and under nothing where it
  is ahead of it), the steady wind and its heading, how strong the gusts are,
  the edge of a storm's cold air and the rain. All of it is to change by
  little from frame to frame.
- **map_pieces** has the pieces left of the map in work, what this frame's
  domes should have cost by the plan and what it was allowed, whether the
  weather's clock stands, and how wide the rims of the nearest map's domes
  are: the wide one, drawn coarsely, and the narrow one. With the clock
  standing no domes are drawn at all: never compare such a recording's cloud
  maps with one in which the weather runs.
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
- **flash** and **flash_whole** are in part 3 and 4 of a test: the
  light of the finished sky picture, before exposure and bloom, for each of
  16 x 9 parts, by rows from the top left, times 1000, in the frame it was
  drawn. `tools/flash-report.py <recording>` names the parts that go back and
  forth and the recorded values that do so in the same frames.
- **planner**, **visits**, **tiles** and **levels** describe tree traversal and
  far map scheduling. **node_limit** reports creation of the last node in the
  budget. A full tile list ends traversal without a timeout. **cut** reports the first successful cutoff check. Compare those
  counters with the totals at the end of the walk.
- **frame_test** is on every frame of part 2: the part left out
  by name, the hold's number, the part's number (0 is the full picture),
  milliseconds into the hold, how much of its start is dropped, its
  length and the number of holds. **frame_refused** names a part that
  was asked to rest and could not.
- **limits** and **game** are described under "What holds a frame up".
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

## Rain splashes

Splashes are found once, when they are born, and only drawn after that. A
compute pass looks at up to 8192 random pixels a frame and keeps those where a
drop would land; windows are chosen on the processor from the glass that the
drops on glass already follow. The card holds at most 16384 (half a megabyte),
released with the drops' own storage. Measured on an RTX 5080 at 3840 x 2160 in
the hardest rain with the owner's settings: about 0.04 ms, and under 0.02 ms on
the processor. Nothing runs without rain, in snow, or with "Splashes" at 0.
`tools/splash-check.ps1` counts, places, times and draws them.

None land on grass, bushes or trees. The game's picture of surface normals
already carries this plugin's mark for what grows (made for the local sky
light), so each place is asked once, at birth: no pass, no texture and no game
shader is added. Bare ground between tufts still gets splashes, except chinks
narrower than four pixels. On the card at 3840 x 2160, in turns against the
build before, two turns each: a yard of blocks 0.049 ms (was 0.044), looking
down at a deck 0.052 (was 0.048), a meadow 0.033 (0.041 with the mark withheld).
So up to about 0.005 ms more over blocks, less over grass. Without that picture
(edge smoothing by samples, or the plugin's surface shaders not active) they land on plants as before.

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
  Check the planner during turns and rapid
  altitude changes as well as frame times. Inspect the horizon for gaps,
  rings and late tiles before accepting any reduction in background work.
