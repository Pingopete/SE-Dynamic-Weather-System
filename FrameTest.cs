using System;
using System.Collections.Generic;
using System.Threading;

namespace WeatherSurfaces
{
    /// <summary>
    /// The second part of the test in the game (OneTest.cs): what is left out, when, and for how long. The test says once a
    /// frame, before anything is drawn, what this frame goes without, and everything is back the moment the test ends,
    /// whatever ended it. No setting is touched and no shader is changed: each part asks Skips where it hands its work over,
    /// keeps what it made last, and the shaders see the same numbers as when that part is off.
    /// </summary>
    internal static class FrameTest
    {
        // One bit for each piece of work that can be left out by itself.
        internal const int Objects = 1, Terrain = 2, Panes = 4, SunByPlace = 8, LocalSky = 16, LatticeRead = 32, SkyLight = 64, LatticeRun = 128,
            Clouds = 256, Maps = 512, Air = 1024, VolumeRain = 2048, Falls = 4096, Drops = 8192, Picture = 16384, SunMask = 32768, VisorPicture = 65536;
        internal const int Everything = 2 * VisorPicture - 1;

        internal sealed class Trial
        {
            internal readonly string Name, Says, Key;       // (Key: the row of the PERFORMANCE page a trial is about, held at its lowest; null for a part of ours that is left out)
            internal readonly int Skip, CatchUpMs, Card, Held;      // (Held: what PerfPage.Hold is told for as long as the trial lasts; 0: nothing)
            internal readonly bool Whole;
            internal bool Mode0 => Skip == 0 && Held == 0;      // the picture as it is, which the others are held against

            internal Trial(string name, int skip, int catchUpMs, int card, string says, bool whole = false, int held = 0, string key = null)
            {
                Held = held;
                Key = key;
                Name = name;
                Skip = skip;
                CatchUpMs = catchUpMs;
                Card = card;
                Says = says;
                Whole = whole;
            }
        }

        // Card: the parts of the frame on the card (FrameLedger.Names, a bit each) in which the trial's work is done. Its saving is read there, where one
        // hold differs from the next by a tenth of a millisecond and not by one, as the whole frame does. tools/perf-report.js has the same list.
        // (Whole: judged by the whole frame all the same; its parts are the cross-check. What is done once a frame before the world is drawn falls in the
        // first part or, begun before the frame is counted, in the last of the frame before: both are named for it.)
        internal const int Setup = 1 << 0, Older = 1 << 1, Newer = 1 << 2, Foliage = 1 << 4, Shadow = 1 << 6, Lighting = 1 << 7, OurSky = 1 << 9, End = 1 << 10;
        internal const int Worked = (1 << 10) - 2;      // all but the first and the last, where the card's idle time is

        // (CatchUpMs: how much longer the full hold after it lasts, and how much more of that hold's start is thrown away. For the parts that keep
        // something from frame to frame and may do more for a moment when they go on.)
        internal const int CatchUp = 500;
        internal static readonly Trial[] Trials =
        {
            new Trial("full", 0, 0, 0, "Everything drawn."),
            new Trial("surface effects", Objects | Terrain | Panes, 0, Older | Newer | Foliage, "Wet, snow and dust on the ground, on blocks, characters and glass, with their rain shelter. The things themselves are still drawn."),
            new Trial("lighting: all of ours", SunByPlace | LocalSky | LatticeRead | SkyLight, 0, Lighting, "The sun's colour and the sky's light worked out for each place, the bounce light read on every lit pixel, our sky light and mirrors. The game's own surrounding light is worked out in their place, so what is saved is the difference."),
            new Trial("bounce light refresh", LatticeRun, CatchUp, Setup | End, "Bringing the bounce light up to date. The last one is still read."),
            new Trial("cloud drawing", Clouds, CatchUp, OurSky, "Near cloud rays, the far cloud map and the rain in the air. The last picture of them is still laid over the world."),
            new Trial("cloud maps refresh", Maps, CatchUp, OurSky, "Redrawing the cloud maps. The last ones are still read and still move with the wind."),
            new Trial("air grid", Air, 0, OurSky, "Working out haze and light shafts. The last ones are still read."),
            new Trial("rain in the air", VolumeRain, 0, OurSky, "Far rain, dust and drifting snow. It is part of cloud drawing too."),
            new Trial("falling rain and snow", Falls, 0, OurSky, "Drops and flakes close by, drips from edges, and the copy of the picture they bend on every second frame (wet floors still mirror it on the others)."),
            new Trial("glass drops", Drops | Panes | VisorPicture, CatchUp, Setup | End, "Moving the drops on glass and visor (they stand still), their water maps, the effects on panes, and the visor's own picture. Much of it is the drawing thread's work: see the Drawing column."),
            new Trial("everything of ours", Everything, CatchUp, Worked, "All of the above at once, with the cloud shadow on the ground and laying our sky over the world.", true),
        };

        /// <summary>What goes on running while "everything of ours" is off. Said under the table.</summary>
        internal const string StillRuns = "Still running with everything of ours off: the plugin's work on the game thread and its workers, handing constants, room maps, the ground record and the rain shelter to the card, "
            + "the choice inside the shaders to do nothing, the moon's shadow at night, and the recording itself. The game's own air and clouds are not put back, so an unmodified game costs a little more than that figure.";

        internal const int HoldMs = 1200, FirstMs = 350, LastMs = 150, DrainMs = 1250;

        internal struct Hold
        {
            public double Start, Length, First;
            public int Mode;
        }

        /// <summary>From the first hold to the last: parts of ours left out in turn, and rows of the PERFORMANCE page held at their lowest.</summary>
        internal sealed class Course
        {
            internal readonly Trial[] Trials;
            internal readonly Hold[] Holds;
            internal readonly double DurationMs;

            internal Course(Trial[] trials)
            {
                Trials = trials;
                Holds = Plan(trials);
                DurationMs = Holds[Holds.Length - 1].Start + Holds[Holds.Length - 1].Length + DrainMs;
            }

            /// <summary>Which hold a moment lies in, or -1 past the last.</summary>
            internal int At(double elapsedMs) => Find(Holds, elapsedMs);
        }

        internal static readonly Course Frame = new Course(Trials);     // (all of ours and no row of the page: what the checks and an old recording are held against)

        /// <summary>No test has a longer course than this: it is to end within two and a half minutes, and the picture changes all the while.</summary>
        internal const double MostMs = 72000;

        /// <summary>
        /// The course for the test as things stand: the parts of ours that have work to do (what falls, and the drops on glass, only while something falls),
        /// as many of `rows` as there is time for, and last everything of ours together. The first of `rows` go first.
        /// </summary>
        internal static Course For(List<Trial> rows, bool falling, bool drops, double most = MostMs)
        {
            var take = new List<Trial>();
            foreach (Trial trial in Trials)
                if (!trial.Whole && (falling || (trial.Skip & (VolumeRain | Falls)) == 0 || (trial.Skip & Clouds) != 0) && (drops || (trial.Skip & Drops) == 0))
                    take.Add(trial);
            Trial last = Trials[Trials.Length - 1];
            double left = most - DrainMs - HoldMs - Of(last);
            foreach (Trial trial in take) left -= trial.Mode0 ? 0.0 : Of(trial);
            foreach (Trial row in rows)
                if (Of(row) <= left)
                {
                    left -= Of(row);
                    take.Add(row);
                }
            take.Add(last);
            return new Course(take.ToArray());
        }

        // How long a trial makes the course: two holds of it, the full hold after each, and what the picture needs to settle in all four.
        private static double Of(Trial trial) => 4 * HoldMs + 2 * trial.CatchUpMs;

        // Full, then a trial, and so on to the last; then the same trials the other way round, each again with a full hold on either side.
        private static Hold[] Plan(Trial[] list)
        {
            int trials = list.Length - 1;
            var holds = new List<Hold>();
            double at = 0.0;
            int before = 0;
            for (int n = 0; n <= 4 * trials; n++)
            {
                int mode = (n & 1) == 0 ? 0 : n < 2 * trials ? n / 2 + 1 : 2 * trials - n / 2;
                int more = list[before].CatchUpMs;
                var hold = new Hold { Start = at, Length = HoldMs + more, First = FirstMs + more, Mode = mode };
                holds.Add(hold);
                at += hold.Length;
                before = mode;
            }

            return holds.ToArray();
        }

        private static int Find(Hold[] holds, double elapsedMs)
        {
            int low = 0, high = holds.Length - 1;
            if (!(elapsedMs >= 0.0) || elapsedMs >= holds[high].Start + holds[high].Length)
                return -1;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (elapsedMs >= holds[middle].Start)
                    low = middle;
                else
                    high = middle - 1;
            }

            return low;
        }

        // ---- what this frame goes without ---------------------------------------------------------------------------------

        private static int _skip;

        /// <summary>Whether this frame goes without a part. One read of a number, on whichever thread; nought in every ordinary frame.</summary>
        internal static bool Skips(int part) => (Volatile.Read(ref _skip) & part) != 0;

        internal static void Set(int skip) => Volatile.Write(ref _skip, skip);
        internal static void Clear() => Volatile.Write(ref _skip, 0);

        /// <summary>What the overlay's own switch leaves out, by its number (Overlay.hlsli).</summary>
        internal static readonly string[] MaterialNames = { "full", "opaque objects", "rain paths", "rain paths and room maps", "wet finish", "snow and dust", "terrain", "glass", "all overlays" };

        /// <summary>The overlay's own switch for this frame (MaterialNames has the numbers).</summary>
        internal static int Material
        {
            get
            {
                int skip = Volatile.Read(ref _skip);
                return (skip & (Objects | Terrain | Panes)) == (Objects | Terrain | Panes) ? 8 : (skip & Objects) != 0 ? 1 : (skip & Terrain) != 0 ? 6 : (skip & Panes) != 0 ? 7 : 0;
            }
        }

        /// <summary>A part that is asked to rest but has nothing of its last frame to go on showing says so, and draws. The trial is then marked and not counted.</summary>
        internal static void Refused(string part)
        {
            PerfTrace.Put("frame_refused", part);
        }
    }
}
