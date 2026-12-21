using System;
using System.Collections.Generic;
using System.Threading;

namespace WeatherSurfaces
{
    /// <summary>
    /// What `/ws perf frame` leaves out, when, and for how long. The recording (PerfTrace.cs) owns the test: it says once a
    /// frame, before anything is drawn, what this frame goes without, and everything is back the moment the recording ends,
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
            internal readonly string Name, Says;
            internal readonly int Skip, CatchUpMs;

            internal Trial(string name, int skip, int catchUpMs, string says)
            {
                Name = name;
                Skip = skip;
                CatchUpMs = catchUpMs;
                Says = says;
            }
        }

        // (CatchUpMs: how much longer the full hold after it lasts, and how much more of that hold's start is thrown away. For the parts that keep
        // something from frame to frame and may do more for a moment when they go on.)
        private const int CatchUp = 500;
        internal static readonly Trial[] Trials =
        {
            new Trial("full", 0, 0, "Everything drawn."),
            new Trial("surface effects on objects", Objects, 0, "Wet, snow and dust on blocks and characters, with their rain shelter. The objects are still drawn."),
            new Trial("surface effects on terrain", Terrain, 0, "Wet, snow and dust on the ground. The ground is still drawn."),
            new Trial("lighting: sun colour by place", SunByPlace, 0, "The sun's colour worked out for each place. The sky light by place needs it and goes with it."),
            new Trial("lighting: sky light by place", LocalSky, 0, "The sky's light worked out for each place on terrain and plants. The one sky light for all is read in its place."),
            new Trial("lighting: bounce light read", LatticeRead, 0, "Reading the bounce light on every lit pixel."),
            new Trial("lighting: all of ours", SunByPlace | LocalSky | LatticeRead | SkyLight, 0, "The three above and our sky light and mirrors. The game's own surrounding light is worked out in their place, so what is saved is the difference."),
            new Trial("bounce light refresh", LatticeRun, CatchUp, "Bringing the bounce light up to date. The last one is still read."),
            new Trial("cloud drawing", Clouds, CatchUp, "Near cloud rays, the far cloud map and the rain in the air. The last picture of them is still laid over the world."),
            new Trial("cloud maps refresh", Maps, CatchUp, "Redrawing the cloud maps. The last ones are still read and still move with the wind."),
            new Trial("air grid", Air, 0, "Working out haze and light shafts. The last ones are still read."),
            new Trial("rain in the air", VolumeRain, 0, "Far rain, dust and drifting snow. It is part of cloud drawing too."),
            new Trial("falling rain and snow", Falls, 0, "Drops and flakes close by, drips from edges, and the copy of the picture they bend on every second frame (wet floors still mirror it on the others)."),
            new Trial("glass drops", Drops | Panes | VisorPicture, CatchUp, "Moving the drops on glass and visor (they stand still), their water maps, the effects on panes, and the visor's own picture."),
            new Trial("everything of ours", Everything, CatchUp, "All of the above at once, with the cloud shadow on the ground and laying our sky over the world."),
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

        internal static readonly Hold[] Holds = Plan();
        internal static readonly double DurationMs = Holds[Holds.Length - 1].Start + Holds[Holds.Length - 1].Length + DrainMs;

        // Full, then a trial, and so on to the last; then the same trials the other way round, each again with a full hold on either side.
        private static Hold[] Plan()
        {
            int trials = Trials.Length - 1;
            var holds = new List<Hold>();
            double at = 0.0;
            int before = 0;
            for (int n = 0; n <= 4 * trials; n++)
            {
                int mode = (n & 1) == 0 ? 0 : n < 2 * trials ? n / 2 + 1 : 2 * trials - n / 2;
                int more = Trials[before].CatchUpMs;
                var hold = new Hold { Start = at, Length = HoldMs + more, First = FirstMs + more, Mode = mode };
                holds.Add(hold);
                at += hold.Length;
                before = mode;
            }

            return holds.ToArray();
        }

        /// <summary>Which hold a moment lies in, or -1 past the last.</summary>
        internal static int At(double elapsedMs)
        {
            int low = 0, high = Holds.Length - 1;
            if (!(elapsedMs >= 0.0) || elapsedMs >= Holds[high].Start + Holds[high].Length)
                return -1;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (elapsedMs >= Holds[middle].Start)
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

        /// <summary>The overlay's own switch for this frame (MaterialTest.Names has the numbers).</summary>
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
            if (PerfTrace.On) PerfTrace.Put("frame_refused", part);
        }
    }
}
