using System;
using System.Collections.Generic;
using System.Globalization;

namespace WeatherSurfaces
{
    // Offline only: the pieces and their order without a graphics card (tools\map-plan-check.ps1 by itself; tools\falls-check.ps1 -Parts maps with the domes of a made-up sky).
    internal sealed partial class MapWork
    {
        private const float Bound = 2f;     // no frame may pay more than this for the maps, milliseconds

        /// <summary>Millions of spots that a square's domes are drawn over, all its heights, with one rim.</summary>
        internal static double Spots(MapLoads loads, int level, float half, float rim)
        {
            var strips = new float[MapLoads.Strips];
            float spot = 2f * half * (1 << level) / Texels;
            double sum = 0;
            for (int h = 0; h < (level < 2 ? 2 : 1); h++)
            {
                // (With a wide rim every dome reaches into the upper heights too: Cut.)
                loads.Ground(level, rim > 500f ? 0 : h, rim, half * (1 << level), strips);
                foreach (float one in strips)
                    sum += one;
            }

            return sum / (spot * spot) * 1e-6;
        }

        private sealed class Told
        {
            public double Mean, Most, Over, Spots, SpotsMost;
            public readonly double[] Oldest = new double[Levels];
            public readonly int[] Drawn = new int[Levels];
            public int Frames, Heavy, Missed, Idle;        // (Heavy: frames with domes enough to be announced to the light; of them not announced; and announced for nothing)
            public double MissedMost;
        }

        // A minute in frames of the given lengths. `old`: as it was: turns of eight frames, each square in one piece with its wide rim, the innermost in two halves where it could be, and not
        // again while it was no more than 0.175 s old; every square at once where it was over ten seconds old.
        private static Told Minute(MapLoads loads, float half, float outward, float stands, Func<int, double> frame, double rate, double speed, bool old, bool clockStands = false)
        {
            var told = new Told();
            var work = new MapWork();
            var drawnFor = new double[Levels];
            var middle = new double[Levels];
            var needs = new int[Levels];
            var off = new double[Levels];
            var wholes = new double[Levels];
            for (int k = 0; k < Levels; k++)
                wholes[k] = Spots(loads, k, half, CloudMaps.WideRim(half, k, outward));
            float Near(int k) => CloudMaps.NearRim(half, k, outward, stands, 1f);
            float Wide(int k) => CloudMaps.WideRim(half, k, outward);
            double clock = 0, place = 0, usual = 0, now = 0, prepared = 0, drawing = 0, drawingPlace = 0;
            int turn = 0;
            bool pending = false, announced = false;
            for (int n = 0; now < 60; n++)
            {
                double passed = frame(n), dt = clockStands ? 0 : passed * rate, ms = 0, spots = 0, domes = 0;
                now += passed;
                clock += dt;
                place += speed * passed;
                usual = usual > 0 ? usual + 0.25 * (dt - usual) : dt;
                if (old)
                {
                    void Draw(int k, double share, bool ends)
                    {
                        ms += wholes[k] * PerMillion[k] * share + (ends ? 0.3 : 0);
                        spots += wholes[k] * share;
                    }

                    turn = (turn + 1) % 8;
                    int due = (turn & 1) == 0 ? 0 : turn / 2 + 1, next = (turn + 1) % 8;
                    bool Keeps(int at, double age) => age + (at == 0 ? 2.5 : 0) * dt <= FineAge;
                    if (due == 0 && !pending && Keeps(turn, clock - drawnFor[0]))
                        due = -1;
                    for (int k = 0; k < Levels; k++)
                    {
                        if (k != due && Math.Abs(clock - drawnFor[k]) <= 10)
                            continue;
                        if (clockStands)
                        {
                            ms += 0.3;
                            continue;
                        }

                        Draw(k, k == 0 && pending ? 0.5 : 1, true);
                        drawnFor[k] = k == 0 && pending ? prepared : clock;
                        told.Drawn[k]++;
                    }

                    pending = false;
                    if (!clockStands && (next == 0 || next == 4 || next == 6) && due != 0 && dt <= 0.1 && !Keeps(next, clock + dt - drawnFor[0]))
                    {
                        Draw(0, 0.5, false);
                        pending = true;
                        prepared = clock;
                    }
                }
                else
                {
                    work.Frame();
                    double use = clockStands ? 0 : usual;
                    void Find()
                    {
                        for (int k = 0; k < Levels; k++)
                        {
                            double away = Math.Abs(place - middle[k]) / (half * (1 << k));
                            off[k] = clockStands && away <= 1.0 / 32 ? 0 : away;
                            needs[k] = 0;
                        }
                    }

                    Find();
                    int due = work.Next(clock, use, needs, off, out double pressing);
                    float allowance = work.Allowance(use, pressing);
                    for (;;)
                    {
                        if (!work.Busy)
                        {
                            if (due < 0)
                                break;
                            double ahead = work.Begin(due, clock, use, loads, half, Near(due), Wide(due), RimTexels(due), allowance);
                            drawing = clock + ahead;
                            drawingPlace = Math.Abs(place - middle[due]) / (half * (1 << due)) > 1.0 / 32 ? place : middle[due];
                        }

                        Step step = work.Steps[work.At];
                        if (ms > 0 && ms + step.Ms > allowance)
                            break;
                        ms += step.Ms;
                        spots += step.Spots;
                        domes += step.Kind == Kind.Show ? 0 : step.Ms;
                        int level = work.Level;
                        if (step.Kind == Kind.Show)
                        {
                            drawnFor[level] = drawing;
                            middle[level] = drawingPlace;
                            told.Drawn[level]++;
                        }

                        if (work.Done())
                        {
                            Find();
                            due = work.Next(clock, use, needs, off, out _);
                        }
                    }

                    bool heavy = domes >= CloudMaps.HeavyMs;
                    if (now > 10)
                    {
                        told.Heavy += heavy ? 1 : 0;
                        told.Missed += heavy && !announced ? 1 : 0;
                        told.Idle += announced && !heavy ? 1 : 0;
                        told.MissedMost = Math.Max(told.MissedMost, heavy && !announced ? ms : 0);
                    }

                    Find();
                    announced = work.Ahead(clock, use, needs, off, loads, half, Near, Wide) >= CloudMaps.HeavyMs;
                }

                // (A square gets to its age in the first seconds.)
                if (now > 10)
                {
                    for (int k = 0; k < Levels; k++)
                        told.Oldest[k] = Math.Max(told.Oldest[k], Math.Abs(clock - drawnFor[k]));
                    told.Most = Math.Max(told.Most, ms);
                    told.SpotsMost = Math.Max(told.SpotsMost, spots);
                    told.Mean += ms;
                    told.Spots += spots;
                    told.Over += ms > Bound ? 1 : 0;
                    told.Frames++;
                }
            }

            told.Mean /= told.Frames;
            told.Spots /= told.Frames;
            told.Over /= told.Frames;
            return told;
        }

        private static Func<int, double> Uneven(double shorter, double longer)
        {
            return n => (n * 2654435761L % 8) < 3 ? longer : shorter;
        }

        internal static void Minutes(Action<bool, string> Must, MapLoads loads, float half, float outward, float stands)
        {
            var ci = CultureInfo.InvariantCulture;
            string Says(Told t) => string.Format(ci, "{0:0.00} ms a frame, most {1:0.00}, over 2 ms in {2:0.0} % of frames ({3:0.0} million spots a frame, most {4:0}); drawn for a moment at most {5:0.00} {6:0.00} {7:0.00} {8:0.0} {9:0.0} s off",
                t.Mean, t.Most, 100 * t.Over, t.Spots, t.SpotsMost, t.Oldest[0], t.Oldest[1], t.Oldest[2], t.Oldest[3], t.Oldest[4]);
            foreach (var one in new[]
            {
                new { Name = "90 frames a second", Frame = (Func<int, double>)(n => 1 / 90.0), Rate = 1.0, Speed = 0.0 },
                new { Name = "120 frames a second", Frame = (Func<int, double>)(n => 1 / 120.0), Rate = 1.0, Speed = 0.0 },
                new { Name = "60 frames a second", Frame = (Func<int, double>)(n => 1 / 60.0), Rate = 1.0, Speed = 0.0 },
                new { Name = "30 frames a second", Frame = (Func<int, double>)(n => 1 / 30.0), Rate = 1.0, Speed = 0.0 },
                new { Name = "80 frames a second, a tenth longer or shorter", Frame = (Func<int, double>)(n => (1 + 0.1 * ((n * 2654435761L % 2001) / 1000.0 - 1)) / 80), Rate = 1.0, Speed = 0.0 },
                new { Name = "uneven frames of 11 and 30 ms", Frame = Uneven(0.011, 0.030), Rate = 1.0, Speed = 0.0 },
                new { Name = "90 frames a second, flying at 300 m/s", Frame = (Func<int, double>)(n => 1 / 90.0), Rate = 1.0, Speed = 300.0 },
                new { Name = "90 frames a second, time speed 10", Frame = (Func<int, double>)(n => 1 / 90.0), Rate = 10.0, Speed = 0.0 },
                new { Name = "90 frames a second, time speed 2000", Frame = (Func<int, double>)(n => 1 / 90.0), Rate = 2000.0, Speed = 0.0 },
            })
            {
                Told was = Minute(loads, half, outward, stands, one.Frame, one.Rate, one.Speed, true), now = Minute(loads, half, outward, stands, one.Frame, one.Rate, one.Speed, false);
                Must(true, one.Name + ", before: " + Says(was));
                // (Whether a square is begun in the next frame or the one after goes by how long that frame turns out, which nobody knows: some come unannounced. The light then leaves a little less for later, and that is all: the frame's own work is bounded as ever.)
                Must(now.MissedMost <= Bound, one.Name + ", " + now.Heavy + " of " + now.Frames + " frames have domes to be announced: " + now.Missed + " came unannounced (at most " + now.MissedMost.ToString("0.00", ci) + " ms), " + now.Idle + " were announced for nothing");
                bool aged = true;
                // (At play's own speed no square is shown for a moment further off than half its age, with the frames that its pieces take and those that another square is before it.)
                if (one.Rate <= 1)
                    for (int k = 0; k < Levels; k++)
                        aged &= now.Oldest[k] <= 0.75 * Age(k) + 8 * one.Frame(0);
                Must(now.Most <= Bound && now.Over == 0 && (one.Rate > 1 || now.Mean <= (one.Frame(0) > 0.03 ? 1.4 : 1.0)) && aged, one.Name + ", now:    " + Says(now));
                if (one.Rate == 1 && one.Speed == 0)
                    Must(was.Most > 2 * Bound || outward < 300, "(and the bound tells the two apart: the old turns break it)");
            }

            Told rest = Minute(loads, half, outward, stands, n => 1 / 90.0, 0, 0, false, true);
            Must(rest.Most <= Bound && rest.Mean < 0.1, "with the weather's clock standing, the camera too: " + Says(rest));
        }

        /// <summary>The pieces by themselves, for squares as full as the owner's and for empty ones.</summary>
        internal static void Check(Action<bool, string> Must)
        {
            foreach (float full in new[] { 1f, 0f, 6f })
            {
                var loads = new MapLoads();
                for (int level = 0; level < Levels; level++)
                    for (int n = 0; n < MapLoads.Halves * MapLoads.Strips; n++)
                    {
                        // (Domes 700 m wide, one to so much ground, twice as many on one side as on the other.)
                        float side = 2f * 3200f * (1 << level), count = full * (1f + n % MapLoads.Strips / 15f) * side * side / 16f / 150000f / (1 << level);
                        int at = level * MapLoads.Halves * MapLoads.Strips + n;
                        loads.Count[at] = count;
                        loads.Wide[at] = count * 700f;
                        loads.Wide2[at] = count * 560000f;
                    }

                bool even = true, whole = true;
                int most = 0;
                var steps = new List<Step>();
                var work = new MapWork();
                foreach (float outward in new[] { 0f, 200f, 1249f })
                    for (int level = 0; level < Levels; level++)
                    {
                        float near = CloudMaps.NearRim(3200f, level, outward, Math.Min(outward, 121f), 1f), wide = CloudMaps.WideRim(3200f, level, outward);
                        work.Cut(steps, level, loads, 3200f, near, wide, RimTexels(level));
                        most = Math.Max(most, steps.Count);
                        int to = 0, half = 0;
                        Kind kind = Kind.Show;
                        foreach (Step step in steps)
                        {
                            even &= step.Ms <= Piece * 1.1f || step.Right - step.Left <= 8;
                            if (step.Kind == Kind.Show)
                                continue;
                            if (step.First)
                                whole &= step.Left == 0 && (to == 0 || to == Texels);
                            else
                                whole &= step.Left == to && step.Kind == kind && step.Half == half;
                            whole &= step.Right > step.Left && (step.Kind != Kind.Rim || step.Left * RimTexels(level) % Texels == 0);
                            to = step.Right;
                            kind = step.Kind;
                            half = step.Half;
                        }

                        whole &= to == Texels && steps[steps.Count - 1].Kind == Kind.Show;
                    }

                Must(whole, "every square is covered once by its pieces, from side to side, and shown last (" + full + " times the owner's sky, at most " + most + " pieces)");
                Must(even, "no piece costs more than it may");
                if (full == 1f)
                    Minutes(Must, loads, 3200f, 1249f, 121f);
            }
        }
    }
}
