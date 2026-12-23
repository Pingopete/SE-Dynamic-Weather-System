using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Looking at the conditions and trying them outside the game (tools\conditions-check.ps1): that they are read rightly
    /// everywhere and at every moment, that they can be read while they are given out, that the graphics card reads what the
    /// processor reads, and that the values belong together; with how long each thing takes, and a picture of every field.
    /// Nothing here runs in the game.
    /// </summary>
    internal static unsafe class ConditionsCheck
    {
        private static List<string> _said;
        private static CultureInfo Plain => CultureInfo.InvariantCulture;

        private static void Say(string line) { _said.Add(line); }

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.###") { return value.ToString(form, Plain); }

        private static double Ms(long began) { return (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency; }

        /// <summary>
        /// The whole check, on a thread of its own with a deep stack. `scene` 0: today's model after so many steps; 1 to 14: a
        /// made-up scene. Pictures go to `folder` (none if empty), one sheet of all the fields, and one picture to a field as well if `each`.
        /// </summary>
        public static string Run(int scene, int steps, string folder, string tag, bool each)
        {
            _said = new List<string>();
            var thread = new Thread(() =>
            {
                try
                {
                    Shape();
                    Reading();
                    PolarWindAndLean();
                    Time();
                    Crowd();
                    Content(scene, steps, folder, tag ?? string.Empty, each);
                    Card();
                    Conditions.Clear();
                }
                catch (Exception ex)
                {
                    Judge(false, "the check itself stopped: " + ex);
                }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            return string.Join("\n", _said);
        }

        // ---- the numbers of a Condition, and their names ------------------------------------------------------------

        private static void Shape()
        {
            Say("The object:");
            bool same = sizeof(Condition) == Condition.Numbers * 4 && ConditionField.All.Length == Condition.Numbers;
            string wrong = string.Empty;
            for (int n = 0; n < ConditionField.All.Length && same; n++)
            {
                if ((int)Marshal.OffsetOf(typeof(Condition), ConditionField.All[n].Name) != n * 4)
                    wrong = ConditionField.All[n].Name;
            }

            Judge(same && wrong.Length == 0 && ConditionField.All[Condition.FirstWind].Name == "WindE", Condition.Numbers + " numbers, " + sizeof(Condition) + " bytes, each where its name is in the list"
                + (wrong.Length > 0 ? " EXCEPT " + wrong : string.Empty) + "; a map of them is " + N(sizeof(Condition) * (double)Conditions.Count / 1e6, "0.0") + " MB");
        }

        private static float Number(Condition c, int n) { return ((float*)&c)[n]; }

        private static Vector3 RandomWay(Random dice)
        {
            double up = dice.NextDouble() * 2.0 - 1.0, round = dice.NextDouble() * Math.PI * 2.0, flat = Math.Sqrt(1.0 - up * up);
            return new Vector3((float)(flat * Math.Cos(round)), (float)up, (float)(flat * Math.Sin(round)));
        }

        // Directions for trying a reading at: all over, and close about the poles and the date line.
        private static Vector3[] Ways(int count, int seed)
        {
            var dice = new Random(seed);
            var ways = new Vector3[count];
            for (int n = 0; n < count; n++)
            {
                Vector3 way = RandomWay(dice);
                if (n % 8 == 0)
                    way = Vector3.Normalize(new Vector3(way.X * 0.02f, Math.Sign(way.Y), way.Z * 0.02f));
                else if (n % 8 == 1)
                    way = Vector3.Normalize(new Vector3(-1f, way.Y * 2f, way.Z * 0.01f));
                ways[n] = way;
            }

            ways[0] = Vector3.Up;
            ways[1] = Vector3.Down;
            ways[2] = -Vector3.Right;
            return ways;
        }

        // ---- is what is read what was written -----------------------------------------------------------------------

        private static void PolarWindAndLean()
        {
            // Project a fixed wind onto each local frame. It must survive
            // interpolation across both poles without cancellation.
            var e = new float[Globe.CN];
            var n = new float[Globe.CN];
            var east = new float[Globe.N];
            var north = new float[Globe.N];
            Vector3 wind = new Vector3(12f, 0f, 16f);
            for (int i = 0; i < e.Length; i++)
            {
                Globe.Axes(Globe.CWay(i % Globe.CW, i / Globe.CW), out Vector3 x, out Vector3 y);
                e[i] = Vector3.Dot(wind, x);
                n[i] = Vector3.Dot(wind, y);
            }
            Globe.Spread(e, east, windComponent: true);
            Globe.Spread(n, north, windComponent: true);
            float worst = 0f;
            for (int row = 0; row < 6; row++)
                for (int pole = 0; pole < 2; pole++)
                    for (int x = 0; x < Globe.W; x++)
                    {
                        int y = pole == 0 ? row : Globe.H - 1 - row, i = y * Globe.W + x;
                        Vector3 way = Globe.Way(x, y);
                        Vector3 expected = wind - way * Vector3.Dot(way, wind);
                        worst = Math.Max(worst, (Conditions.Along(way, east[i], north[i]) - expected).Length());
                    }
            Judge(worst < 0.03f, "upper wind across the two poles, worst error " + N(worst) + " m/s");

            bool bounded = true;
            float under = 0f;
            foreach (float climb in new[] { 0.05f, 0.4f, 1f })
            {
                // (In a gentle wind it leans by so much of the shear as lies between its own base and top: a quarter for the lowest, all of it for a full tower, and as many times as far as the shear is stronger.)
                float previous = 0f, share = CellRule.CloudLean(wind * 0.025f, 1f, climb).Length() / (wind.Length() * 0.025f * 0.35f / 12f);
                bounded &= share > under && share >= 0.249f && share < 1.001f && (climb < 1f || share > 0.999f);
                under = share;
                for (int i = 0; i <= 600; i++)
                {
                    Vector3 shear = wind * (i / 40f);
                    Vector3 lean = CellRule.CloudLean(shear, 1f, climb);
                    float slope = lean.Length();
                    bounded &= slope >= previous && slope <= (climb < 0.08f ? 0.22f : 0.45f)
                        && Vector3.Dot(lean, shear) >= 0f && Vector3.Cross(lean, shear).Length() < 0.0001f;
                    if (i <= 9) bounded &= (lean - shear * (share * 0.35f / 12f)).Length() < 1e-5f;
                    previous = slope;
                }
            }
            Judge(bounded, "calm through extreme shear preserves direction and ordinary tilt, with less lean for shallow clouds");
        }

        private static void Reading()
        {
            Say("Reading between the cells:");
            Conditions.Clear();

            // A field and a wind that are known everywhere: the field a smooth one over the whole planet, the wind that of a planet's
            // turning about a slant axis (which over a pole is as much a wind as anywhere). And a height that climbs evenly from row to row.
            Func<Vector3, float> field = way => 0.5f + 0.3f * way.X * way.Y + 0.15f * way.Z;
            Vector3 axis = Vector3.Normalize(new Vector3(0.6f, 0.5f, -0.3f));
            Func<Vector3, Vector3> wind = way => Vector3.Cross(axis, way) * 20f;
            Conditions made = Conditions.Blank();
            made.Radius = made.LowGround = 60000f;
            made.Depth = 9000f;
            Parallel.For(0, Conditions.Tall, y =>
            {
                for (int x = 0; x < Conditions.Wide; x++)
                {
                    Vector3 way = Conditions.Way(x, y), blows = wind(way);
                    var c = new Condition { Base = 1000f + 40f * y, Lid = 13000f, Low = field(way), WindE = Vector3.Dot(blows, Conditions.East(way)), WindN = Vector3.Dot(blows, Conditions.North(way)) };
                    c.ShearE = c.WindE;
                    c.ShearN = c.WindN;
                    made.Cells[x + y * Conditions.Wide] = c;
                }
            });
            Conditions.Publish(made);

            Vector3[] ways = Ways(40000, 1);
            double fieldWorst = 0.0, windWorst = 0.0, lidWorst = 0.0, fieldPole = 0.0, windPole = 0.0;
            foreach (Vector3 way in ways)
            {
                Condition c = Conditions.At(way * 73000f);
                double fieldOff = Math.Abs(c.Low - field(way)), windOff = (Conditions.Along(way, c.WindE, c.WindN) - wind(way)).Length();
                lidWorst = Math.Max(lidWorst, Math.Abs(c.Lid - 13000f));
                // (Within two cells of a pole the rows are made one value all round, so there a field is half a cell out of place at the most.)
                if (Math.Abs(way.Y) < Math.Cos(2.5 * Math.PI / Conditions.Tall))
                {
                    fieldWorst = Math.Max(fieldWorst, fieldOff);
                    windWorst = Math.Max(windWorst, windOff);
                }
                else
                {
                    fieldPole = Math.Max(fieldPole, fieldOff);
                    windPole = Math.Max(windPole, windOff);
                }
            }

            // (Half a cell out of place shows as up to 0.002 in the field and 0.12 m/s in the wind.)
            Judge(fieldWorst < 2e-4 && fieldPole < 0.002, "a smooth field comes back as it was written at " + ways.Length + " places: at worst " + N(fieldWorst, "0.000000") + " out (of 1), and " + N(fieldPole, "0.00000") + " within two cells of a pole (half a cell there is 0.002)");
            Judge(windWorst < 0.01 && windPole < 0.12, "a wind of 20 m/s comes back as it was written: at worst " + N(windWorst, "0.0000") + " m/s out, and " + N(windPole, "0.000") + " within two cells of a pole (half a cell there is 0.12)");
            Judge(lidWorst < 0.01, "what is the same everywhere is read the same everywhere: at worst " + N(lidWorst, "0.00000") + " m out of 13,000");

            double bend = 0.0;
            using (ConditionsView now = Conditions.Take())
            {
                for (int n = 0; n < 4000; n++)
                {
                    double row = 60.0 + n * 0.0317, lat = (0.5 - (row + 0.5) / Conditions.Tall) * Math.PI;
                    Condition c = now.At(new Vector3((float)Math.Cos(lat), (float)Math.Sin(lat), 0.3f * (float)Math.Cos(lat)) * 1f);
                    // (That direction is not on the row's own latitude: find the row it is on.)
                    double up = Math.Atan2(Math.Sin(lat), Math.Cos(lat) * Math.Sqrt(1.09)), at = (0.5 - up / Math.PI) * Conditions.Tall - 0.5;
                    bend = Math.Max(bend, Math.Abs(c.Base - (1000.0 + 40.0 * at)));
                }
            }

            Judge(bend < 0.05, "a height that climbs evenly is read as an even slope, with no steps in it: at worst " + N(bend, "0.0000") + " m off the line, at 40 m a cell");
            Edges("the made-up field");
        }

        // How much a path's readings change from one look to the next, at worst, as a share of how far that number goes over the whole map.
        private static double Most(ConditionsView now, Func<double, Vector3> path, int looks, double[] spans, out string which)
        {
            which = string.Empty;
            double most = 0.0;
            Condition before = now.At(path(0.0));
            Vector3 was = Vector3.Normalize(path(0.0));
            for (int k = 1; k <= looks; k++)
            {
                Vector3 way = Vector3.Normalize(path(k / (double)looks));
                Condition here = now.At(way);
                for (int n = 0; n < Condition.Numbers; n++)
                {
                    if (spans[n] <= 0.0)
                        continue;
                    double change;
                    if (n >= Condition.FirstWind && n < Condition.WindsEnd)
                    {
                        // (A wind is compared as a wind: east is another way on the other side of a pole.)
                        if ((n - Condition.FirstWind) % 2 != 0)
                            continue;
                        change = (Conditions.Along(way, Number(here, n), Number(here, n + 1)) - Conditions.Along(was, Number(before, n), Number(before, n + 1))).Length() / spans[n];
                    }
                    else
                    {
                        change = Math.Abs(Number(here, n) - Number(before, n)) / spans[n];
                    }

                    if (change > most)
                    {
                        most = change;
                        which = ConditionField.All[n].Name;
                    }
                }

                before = here;
                was = way;
            }

            return most;
        }

        private static double[] Spans(Conditions step)
        {
            var spans = new double[Condition.Numbers];
            for (int n = 0; n < Condition.Numbers; n++)
            {
                float least = float.MaxValue, most = float.MinValue;
                foreach (Condition c in step.Cells)
                {
                    float v = Number(c, n);
                    least = Math.Min(least, v);
                    most = Math.Max(most, v);
                }

                // (What differs by no more than rounding is the same everywhere.)
                spans[n] = most - least > 1e-5f * Math.Max(Math.Abs(most), Math.Abs(least)) ? most - least : 0.0;
            }

            return spans;
        }

        // No jumps. A reading that runs on evenly changes a twentieth as much from look to look when there are twenty times the
        // looks along the same path; one that jumps somewhere changes by the jump however many there are.
        private static void Edges(string what)
        {
            using (ConditionsView now = Conditions.Take())
            {
                double[] spans = Spans(now.New);
                double cell = Math.PI / Conditions.Tall;
                var paths = new List<KeyValuePair<string, Func<double, Vector3>>>();
                foreach (int pole in new[] { 1, -1 })
                {
                    for (int k = 0; k < 12; k++)
                    {
                        double round = k * Math.PI / 12.0 + 0.013, aside = (k % 3) * 0.3 * cell;
                        paths.Add(new KeyValuePair<string, Func<double, Vector3>>(pole > 0 ? "the north pole" : "the south pole", t =>
                        {
                            double off = (t - 0.5) * 8.0 * cell, x = Math.Cos(round) * off - Math.Sin(round) * aside, z = Math.Sin(round) * off + Math.Cos(round) * aside;
                            return new Vector3((float)x, pole * (float)Math.Sqrt(1.0 - x * x - z * z), (float)z);
                        }));
                    }
                }

                for (int k = 0; k < 12; k++)
                {
                    double lat = (k - 5.5) / 6.0 * 1.5;
                    paths.Add(new KeyValuePair<string, Func<double, Vector3>>("the date line", t =>
                    {
                        double lon = Math.PI + (t - 0.5) * 8.0 * cell;
                        return new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
                    }));
                }

                var dice = new Random(5);
                for (int k = 0; k < 24; k++)
                {
                    Vector3 from = RandomWay(dice), side = Vector3.Normalize(Vector3.Cross(from, RandomWay(dice)));
                    paths.Add(new KeyValuePair<string, Func<double, Vector3>>("the edges of cells", t =>
                    {
                        double off = (t - 0.5) * 8.0 * cell;
                        return from * (float)Math.Cos(off) + side * (float)Math.Sin(off);
                    }));
                }

                foreach (string place in paths.Select(p => p.Key).Distinct())
                {
                    double coarse = 0.0, fine = 0.0;
                    string name = string.Empty;
                    foreach (KeyValuePair<string, Func<double, Vector3>> path in paths.Where(p => p.Key == place))
                    {
                        coarse = Math.Max(coarse, Most(now, path.Value, 80, spans, out _));
                        double here = Most(now, path.Value, 1600, spans, out string which);
                        if (here > fine)
                        {
                            fine = here;
                            name = which;
                        }
                    }

                    // (What is left when there is no jump: the twentieth, and the rounding of the direction itself.)
                    Judge(fine <= coarse * 0.08 + 2e-4, what + " has no jump across " + place + ": at worst " + N(coarse * 100.0, "0.000") + "% of a field's range from look to look at 10 looks a cell, "
                        + N(fine * 100.0, "0.0000") + "% at 200 (" + name + ")");
                }

                // Whatever way a pole is come to, it has the same weather.
                double spread = 0.0;
                foreach (int pole in new[] { 1, -1 })
                {
                    Condition first = default;
                    Vector3 firstWind = default;
                    for (int k = 0; k < 720; k++)
                    {
                        double round = k * Math.PI / 360.0;
                        var way = new Vector3((float)(Math.Cos(round) * 1e-5), pole, (float)(Math.Sin(round) * 1e-5));
                        Condition c = now.At(way);
                        Vector3 wind = Conditions.Along(way, c.WindE, c.WindN);
                        if (k == 0)
                        {
                            first = c;
                            firstWind = wind;
                        }

                        for (int n = 0; n < Condition.FirstWind; n++)
                        {
                            if (spans[n] > 0.0)
                                spread = Math.Max(spread, Math.Abs(Number(c, n) - Number(first, n)) / spans[n]);
                        }

                        if (spans[Condition.FirstWind] > 0.0)
                            spread = Math.Max(spread, (wind - firstWind).Length() / spans[Condition.FirstWind]);
                    }
                }

                Judge(spread < 1e-3, what + " is the same at a pole from every side: at worst " + N(spread * 100.0, "0.0000") + "% of a field's range apart");
            }
        }

        // ---- in time ------------------------------------------------------------------------------------------------

        // An object with one number everywhere. (Not put in order: the checks in time and of the readers want it as it is written.)
        private static Conditions Stamped(float value, double clock, long key = 7)
        {
            Conditions one = Conditions.Blank();
            one.Key = key;
            one.Seed = 1;
            one.Clock = clock;
            one.Radius = one.LowGround = 60000f;
            one.Depth = 9000f;
            fixed (Condition* cells = one.Cells)
            {
                float* numbers = (float*)cells;
                for (int n = 0, all = Conditions.Count * Condition.Numbers; n < all; n++)
                    numbers[n] = value;
            }

            return one;
        }

        private static void Time()
        {
            Say("From one step to the next:");
            Conditions.Clear();
            double second = Stopwatch.Frequency;
            long start = 1000L * Stopwatch.Frequency;

            // When steps arrive, seconds: evenly; unevenly; after a long wait; a burst; quickly. Two minutes of the planet's time each.
            var arrive = new List<double>();
            double at = 0.0;
            var dice = new Random(3);
            for (int n = 0; n < 12; n++) { arrive.Add(at); at += 2.0; }
            double evenEnds = at - 2.0;
            for (int n = 0; n < 12; n++) { arrive.Add(at); at += 2.0 * (0.75 + 0.5 * dice.NextDouble()); }
            at += 12.0;
            for (int n = 0; n < 10; n++) { arrive.Add(at); at += 0.002; }
            at += 2.0;
            for (int n = 0; n < 20; n++) { arrive.Add(at); at += 0.25; }
            double ends = at + 3.0;

            Func<double, float> value = clock => 1000f + 400f * (float)Math.Sin(clock * 0.011);        // (changes by up to 491 a step)
            int next = 0, came = 0, stood = 0, evenLooks = 0;
            double lastClock = double.NaN, lastValue = 0.0, backwards = 0.0, jump = 0.0, ahead = double.MinValue, behind = 0.0, uneven = 0.0, lastRate = 0.0, dt = 1.0 / 120.0;
            Vector3 way = Vector3.Normalize(new Vector3(1f, 0.4f, 0.2f));
            for (double t = 0.0; t < ends; t += dt)
            {
                int here = came;
                while (next < arrive.Count && arrive[next] <= t)
                {
                    Conditions.Publish(Stamped(value(120.0 * next), 120.0 * next), start + (long)(arrive[next] * second));
                    next++;
                    came++;
                }

                using (ConditionsView now = Conditions.Take(start + (long)(t * second)))
                {
                    double shown = now.At(way).Base, newest = 120.0 * (came - 1);
                    ahead = Math.Max(ahead, now.Clock - newest);
                    if (!double.IsNaN(lastClock))
                    {
                        double moved = now.Clock - lastClock;
                        backwards = Math.Min(backwards, moved);
                        // (What is shown may move by what lies between the two moments of the clock and no more: two steps are at most 491 apart.)
                        jump = Math.Max(jump, Math.Abs(shown - lastValue) - Math.Abs(moved) / 120.0 * 491.0);
                        // (And the clock by its pace, the greater of the two if it has just changed. If it has changed more than once since the last look, there is no telling.)
                        // (The computer's own clock goes in tenths of a millionth of a second, which counts when the weather's is run fast.)
                        if (came - here <= 1)
                            uneven = Math.Max(uneven, moved - Math.Max(now.Rate, lastRate) * (dt + 3e-7));
                        if (t > 4.0 && t < evenEnds)
                        {
                            evenLooks++;
                            behind = Math.Max(behind, newest - now.Clock);
                            if (moved <= 0.0)
                                stood++;
                        }
                    }

                    lastClock = now.Clock;
                    lastValue = shown;
                    lastRate = now.Rate;
                }
            }

            Judge(backwards >= 0.0 && ahead <= 1e-6, "the clock that is shown never goes back and is never ahead of the model, through " + came + " steps that came evenly, unevenly, late, in a burst and quickly");
            Judge(jump < 0.01 && uneven < 1e-3, "nothing that is read jumps when a step arrives: the most over what the clock's own pace allows is " + N(Math.Max(jump, 0.0), "0.0000") + " of steps up to 491 apart, and the clock itself runs at most " + N(Math.Max(uneven, 0.0), "0.0000") + " s over its pace");
            Judge(stood == 0 && behind < 120.0 * 1.45, "with steps coming evenly it never stands still (" + evenLooks + " looks) and is at most " + N(behind / 120.0, "0.00") + " steps behind");
            Judge(Math.Abs(lastClock - 120.0 * (came - 1)) < 1e-6, "and when no more come it rests at the last");

            // The same moment worked out again takes the other's place.
            long end = start + (long)(ends * second);
            string keeps = Conditions.Keeps();
            Conditions.Publish(Stamped(77f, 120.0 * (came - 1)), end);
            using (ConditionsView now = Conditions.Take(end))
                Judge(Math.Abs(now.At(way).Base - 77f) < 0.001 && Conditions.Keeps().Split(',')[0] == keeps.Split(',')[0], "a step worked out again with other settings takes the place of the one before it (" + Conditions.Keeps() + ")");

            // Another planet's weather begins at once, and has nothing of the last one's.
            Conditions.Publish(Stamped(5f, 120.0, 8), end + (long)(0.1 * second));
            using (ConditionsView now = Conditions.Take(end + (long)(0.11 * second)))
                Judge(now.Key == 8 && now.Clock == 120.0 && Math.Abs(now.At(way).Base - 5f) < 1e-4, "another planet's weather begins at once, with nothing of the last one's in it");

            // None at all.
            Conditions late = Stamped(9f, 240.0, 8);
            Conditions.Clear();
            bool given = Conditions.Publish(late, end + (long)(0.2 * second));
            using (ConditionsView now = Conditions.Take())
            {
                Condition none = Conditions.At(way);
                Judge(!given && !now.Weather && !now.At(way).Equals(default(Condition)) && now.At(way).Dry == 1f && none.Low == 0f && none.Dry == 1f && !Conditions.None.Weather,
                    "with the weather stopped there is none, and it says so; one still being made for the weather that has gone is not taken");
            }

            Leaving();
        }

        // The planet is left, or another is reached, between the look at the weather that begins the cells and their being made (the game, 16 December: the cloud stopped with an error).
        private static void Leaving()
        {
            string wrong = null;
            bool none = false, other = false, again = false;
            try
            {
                CloudCells.Clear();
                Conditions.Publish(Stamped(5f, 120.0, 8), Stopwatch.GetTimestamp());
                using (ConditionsView here = Conditions.Take())
                {
                    Conditions.Clear();
                    none = here.Weather && CloudCells.Step(here, Vector3.Up, 500f, 3200f, 5, true) == null;
                    Conditions.Publish(Stamped(5f, 120.0, 9), Stopwatch.GetTimestamp());
                    other = CloudCells.Step(here, Vector3.Up, 500f, 3200f, 5, true) == null;
                }

                using (ConditionsView there = Conditions.Take())
                    again = there.Key == 9 && CloudCells.Step(there, Vector3.Up, 500f, 3200f, 5, true) != null;
            }
            catch (Exception ex)
            {
                wrong = ex.ToString();
            }

            CloudCells.Clear();
            Conditions.Clear();
            Judge(wrong == null && none && other && again, "a planet left or changed while its cells are being made: none are made, no error, and the next planet's come at once" + (wrong == null ? "" : ": " + wrong));
        }

        // ---- many readers while it is given out ---------------------------------------------------------------------

        private static void Crowd()
        {
            Say("Read by many while it is given out:");
            Conditions.Clear();
            Conditions.Publish(Stamped(1f, 0.0), Stopwatch.GetTimestamp());
            long reads = 0, torn = 0, changed = 0, holds = 0;
            int given = 0;
            bool over = false;
            string first = null;
            var threads = new List<Thread>();
            for (int n = 0; n < 12; n++)
            {
                int which = n;
                var thread = new Thread(() =>
                {
                    var dice = new Random(which);
                    long mine = 0;
                    while (!Volatile.Read(ref over))
                    {
                        if (which % 3 == 0)
                        {
                            // Held for a while, across steps: what is held must not be written over.
                            using (ConditionsView now = Conditions.Take())
                            {
                                int a = dice.Next(Conditions.Count), b = dice.Next(Conditions.Count);
                                float was = now.Old.Cells[a].Lid, then = now.New.Cells[b].Dust;
                                long number = now.Old.Number;
                                Vector3 way = RandomWay(dice);
                                Condition one = now.At(way);
                                Thread.Sleep(dice.Next(12));
                                Condition two = now.At(way);
                                if (now.Old.Cells[a].Lid != was || now.New.Cells[b].Dust != then || now.Old.Number != number || !one.Equals(two))
                                    Interlocked.Increment(ref changed);
                                Interlocked.Increment(ref holds);
                            }

                            continue;
                        }

                        // Every number of an object is the same, so every number read is too, whatever two objects it is between.
                        Condition c = Conditions.At(RandomWay(dice));
                        float least = float.MaxValue, most = float.MinValue;
                        for (int k = 0; k < Condition.Numbers; k++)
                        {
                            float v = Number(c, k);
                            least = Math.Min(least, v);
                            most = Math.Max(most, v);
                        }

                        if (!(most - least <= 1e-4f * most) || least < 0.99f)
                        {
                            Interlocked.Increment(ref torn);
                            Interlocked.CompareExchange(ref first, least + " to " + most, null);
                        }

                        mine++;
                    }

                    Interlocked.Add(ref reads, mine);
                });
                thread.IsBackground = true;
                thread.Start();
                threads.Add(thread);
            }

            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 2500)
            {
                given++;
                Conditions.Publish(Stamped(1f + given % 997, 120.0 * given), Stopwatch.GetTimestamp());
                if (given % 5 == 0)
                    Thread.Sleep(3);
            }

            Volatile.Write(ref over, true);
            foreach (Thread thread in threads)
                thread.Join();
            Judge(torn == 0 && reads > 1000, reads + " readings by 8 threads while " + given + " steps were given out in 2.5 s: " + torn + " of them mixed up" + (first != null ? " (the first from " + first + ")" : string.Empty));
            Judge(changed == 0 && holds > 50, holds + " views held for up to 12 ms by 4 more threads: " + changed + " changed while they were held");
            Judge(Conditions.Keeps().EndsWith(" 0 steps held by somebody", StringComparison.Ordinal), "and all were given back: " + Conditions.Keeps());

            // How long a reading takes.
            Vector3[] ways = Ways(50000, 9);
            float sum = 0f;
            Conditions.Publish(Stamped(3f, 1e9), Stopwatch.GetTimestamp());
            using (ConditionsView now = Conditions.Take(Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000))
            {
                for (int go = 0; go < 2; go++)
                {
                    long began = Stopwatch.GetTimestamp();
                    foreach (Vector3 way in ways)
                        sum += now.At(way).Low;
                    if (go == 1)
                        Say("  a reading at one place, between two steps, takes " + N(Ms(began) * 1e3 / ways.Length, "0.00") + " microseconds, so 8,000 of them " + N(Ms(began) * 8000.0 / ways.Length, "0.0") + " ms on one thread" + (sum == 0f ? "." : string.Empty));
                }
            }

            Conditions.Clear();
        }

        // ---- what is in it ------------------------------------------------------------------------------------------

        private static Vector3 _middle, _right;
        private static Conditions _step;

        private static void Content(int scene, int steps, string folder, string tag, bool each)
        {
            float low = Planets.MadeUp().LowGround, depth = Resolved.Fresh().WeatherDepthHere;
            // (The same spot the pictures of the storm are of: see Sky.Picture.)
            double lat = (0.5 - (Conditions.Tall * 2 / 5 + 0.5) / Conditions.Tall) * Math.PI, lon = (Conditions.Wide / 3 + 0.5) / Conditions.Wide * 2.0 * Math.PI - Math.PI;
            _middle = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
            _right = Vector3.Cross(Conditions.North(_middle), _middle);

            string name = scene == 0 ? "the model after as much time as " + steps + " steps of 120 s" : "the scene \"" + ConditionScenes.Names[scene] + "\"";
            Say("What is in it: " + name + (scene == 0 ? string.Empty : ", for weather " + N(depth, "#,0") + " m deep") + ":");
            var fills = new List<double>();
            var orders = new List<double>();
            var packs = new List<double>();
            int packed = 0;
            if (scene == 0)
                WeatherMap.SelfCheck(steps, out _);
            for (int go = 0; go < 12; go++)
            {
                long began = Stopwatch.GetTimestamp();
                if (scene == 0)
                {
                    WeatherMap.ConditionsNow();
                }
                else
                {
                    Conditions made = ConditionScenes.Make(scene, _middle, _right, low, depth);
                    Conditions.Publish(made);
                }

                if (go >= 2)
                    fills.Add(Ms(began));
                using (ConditionsView now = Conditions.Take())
                {
                    _step = now.New;
                    packed += _step.IsPacked ? 1 : 0;
                    began = Stopwatch.GetTimestamp();
                    _step.Packed();
                    if (go >= 2)
                        packs.Add(Ms(began));
                }
            }

            Say("  one fill, worked out, put in order and given out, takes " + N(Middling(fills), "0.0") + " ms (from " + N(fills.Min(), "0.0") + " to " + N(fills.Max(), "0.0") + ", 10 goes), and " + N(Middling(packs), "0.0")
                + " ms more to make it ready for the graphics card");
            Judge(packed == 0 && ConditionsCard.SentCount == 0 && ConditionsCard.MixCount == 0, "which is not done, and nothing is sent to the card, until somebody asks");
            if (scene == 0)
            {
                // (As the drawing and the rest of the plugin have to be able to count on: to look at the weather is not to touch it.)
                const int More = 60;
                Condition[] first;
                using (ConditionsView now = Conditions.Take())
                    first = (Condition[])now.New.Cells.Clone();
                int unlike = 0;
                double off = 0.0, moved = 0.0;
                string apart = WeatherMap.Untouched(More, n =>
                {
                    using (ConditionsView now = Conditions.Take())
                    {
                        if (n == 0)
                            for (int at = 0; at < Conditions.Count; at++)
                                unlike += now.New.Cells[at].Equals(first[at]) ? 0 : 1;
                        double so = Off(first, now.New.Cells);
                        if (n == 0)
                            off = so;
                        else
                            moved = so;
                    }
                });
                // (The model tells what it found in the middle of its last step, where the rain was made. That is not in the state, and after a reload
                // it is found again from the end of that step: not the same to the bit, but less far off than the next step takes it anyway.)
                Judge(off <= moved, "the same weather taken up as after a hot reload gives out the same conditions to " + N(off * 100.0, "0.000") + "% of their ranges on the mean, and the next step moves them by " + N(moved * 100.0, "0.000") + "%");
                Judge(apart.Length == 0, "and giving them out changes nothing of the weather to come: " + More + " steps with it and without it come out the same, bit for bit" + (apart.Length > 0 ? ": NOT " + apart : string.Empty));
                Conditions.Clear();
                WeatherMap.ConditionsNow();
            }

            using (ConditionsView now = Conditions.Take())
            {
                Conditions step = now.New;
                Judge(step.Broken == 0, "every one of " + N(Conditions.Count * (double)Condition.Numbers, "#,0") + " numbers was a number" + (step.Broken > 0 ? ": NOT " + step.Broken + " of them, the first " + step.FirstBroken : string.Empty));
                Judge(step.Held == 0, step.Held == 0 ? "and inside what it can be" : step.Held + " numbers were outside what they can be");
                Ranges(step);
                Together(step, scene == 0);
                Edges(scene == 0 ? "the weather" : "the scene");

                if (!string.IsNullOrEmpty(folder))
                {
                    string said = Pictures(now, folder, tag, scene, name, each);
                    Say(said);
                }
            }
        }

        // How far two steps' conditions are from each other: the mean over all numbers of all cells, each as a share of what that number ranges over in the first.
        private static double Off(Condition[] one, Condition[] other)
        {
            double all = 0.0;
            for (int k = 0; k < Condition.Numbers; k++)
            {
                float least = float.MaxValue, most = float.MinValue;
                double sum = 0.0;
                for (int at = 0; at < one.Length; at++)
                {
                    float v = Number(one[at], k);
                    least = Math.Min(least, v);
                    most = Math.Max(most, v);
                    sum += Math.Abs(v - Number(other[at], k));
                }

                all += most > least ? sum / one.Length / (most - least) : 0.0;
            }

            return all / Condition.Numbers;
        }

        private static double Middling(List<double> of)
        {
            List<double> sorted = of.OrderBy(v => v).ToList();
            return sorted.Count == 0 ? 0.0 : sorted[sorted.Count / 2];
        }

        private static void Ranges(Conditions step)
        {
            Say("  " + "".PadRight(10) + "least".PadLeft(10) + "1 in 10".PadLeft(10) + "middle".PadLeft(10) + "9 in 10".PadLeft(10) + "most".PadLeft(10) + "average".PadLeft(10));
            // (By area: each row counts for as much as it covers.)
            for (int n = 0; n < Condition.Numbers; n++)
            {
                var values = new KeyValuePair<float, float>[Conditions.Count];
                double sum = 0.0, weight = 0.0;
                for (int at = 0; at < values.Length; at++)
                {
                    float area = (float)Math.Cos((0.5 - (at / Conditions.Wide + 0.5) / Conditions.Tall) * Math.PI), value = Number(step.Cells[at], n);
                    values[at] = new KeyValuePair<float, float>(value, area);
                    sum += value * area;
                    weight += area;
                }

                Array.Sort(values, (a, b) => a.Key.CompareTo(b.Key));
                var parts = new float[3];
                double gone = 0.0;
                int part = 0;
                foreach (KeyValuePair<float, float> one in values)
                {
                    gone += one.Value;
                    while (part < 3 && gone >= weight * (part == 0 ? 0.1 : part == 1 ? 0.5 : 0.9))
                        parts[part++] = one.Key;
                }

                string form = ConditionField.All[n].Metres ? "#,0" : "0.00";
                Say("  " + ConditionField.All[n].Name.PadRight(10) + N(values[0].Key, form).PadLeft(10) + N(parts[0], form).PadLeft(10) + N(parts[1], form).PadLeft(10) + N(parts[2], form).PadLeft(10)
                    + N(values[values.Length - 1].Key, form).PadLeft(10) + N(sum / weight, form).PadLeft(10));
            }
        }

        // Do the numbers of a place belong together? Each rule is of a kind that a sky that breaks it would look wrong, or could not be.
        // (`smooth`: the new weather's fields, in which nothing begins at an edge: a rain deck is at its fullest and deepest in the middle of the rain and thins out
        // towards its rim, so what is asked of it goes with how hard it rains. And its ground is not flat: up on a mountain the height of freezing is far over
        // the low ground, and yet it snows there, because the ground is up there with it.)
        private static void Together(Conditions step, bool smooth)
        {
            float depth = step.Depth;
            // (And a light rain, up to a fifth of the heaviest, may fall from deep heaps as well: they grow together into a layer where it rains harder.)
            float Wants(Condition c) => smooth ? MathHelper.Clamp((c.Steady - 0.2f) / 0.4f, 0f, 1f) : 1f;
            // (Snow is what falls at the ground, and in the new weather a mountain can stand high in the cloud, over its base.)
            float[] ground = smooth ? WeatherMap.TourAir?.Land.Height : null;
            float high = 0f;
            var rules = new[]
            {
                Rule("the lid is not under the base, nor over the highest top", c => c.Lid >= c.Base && c.Top >= c.Lid),
                Rule("where cells can pass the lid there is room for them over it", c => c.Unstable < 0.05f || c.Top - c.Lid > 0.1f * depth),
                Rule("the high sheet is over the low cloud and under the highest top", c => c.High < 0.05f || c.HighBase >= c.Base + (c.Layered > 0.3f && c.Low > 0.05f ? c.Deck : 0f) && c.HighBase + c.HighDeep <= c.Top * 1.02f),
                Rule("steady rain falls from a deep layer that fills the sky", c => c.Steady < 0.05f || smooth && c.Low > 0.02f && c.Steady <= 0.2f || c.Low >= (smooth ? 0.6f : 0.8f) * Wants(c) && c.Layered >= 0.5f * Wants(c) && c.Deck >= 0.15f * depth * Wants(c)),
                // (In the new weather a sheet that is quite full counts as up to 0.45 dry when the air far above it is: it drizzles under such air as well, and best so.)
                Rule("drizzle falls from a full sheet in damp air", c => c.Drizzle < 0.05f || c.Low >= 0.8f && c.Dry <= (smooth ? 0.451f : 0.4f)),
                Rule("a sky that is full has damp air under it", c => c.Low < 0.9f || c.Dry <= 0.6f),
                Rule("rows have a wind to line up along", c => c.Rows < 0.3f || c.WindE * c.WindE + c.WindN * c.WindN >= 25f),
                Rule("snow falls only where the air is cold enough", c => c.Snow < 0.5f || c.Air < 30f && (c.Freeze < 0.5f * depth || smooth && c.Freeze < Math.Max(c.Base, high) + 0.1f * depth)),
            };
            // Past 60 degrees the cells of a row are averaged (Conditions.Finish), and what is true of each of several kinds of weather
            // need not be true of their average: the edge of a rain deck and the clear sky beside it, in one cell. Those rows are counted
            // apart, and a few cells in a hundred of them are let pass; elsewhere a few in ten thousand.
            var broken = new int[rules.Length, 2];
            var where = new string[rules.Length, 2];
            int averaged = 0;
            for (int at = 0; at < Conditions.Count; at++)
            {
                int polar = Math.Abs((at / Conditions.Wide + 0.5) / Conditions.Tall - 0.5) > 1.0 / 3.0 ? 1 : 0;
                averaged += polar;
                high = ground != null ? ground[at] : 0f;
                for (int n = 0; n < rules.Length; n++)
                {
                    if (rules[n].Value(step.Cells[at]))
                        continue;
                    if (broken[n, polar]++ == 0)
                        where[n, polar] = "column " + at % Conditions.Wide + " row " + at / Conditions.Wide + ": " + Tell(step.Cells[at]);
                }
            }

            for (int n = 0; n < rules.Length; n++)
            {
                string but = string.Empty;
                for (int polar = 0; polar < 2; polar++)
                {
                    if (broken[n, polar] > 0)
                        but += (but.Length > 0 ? "; and " : ": ") + "not in " + broken[n, polar] + " of the " + (polar == 1 ? averaged : Conditions.Count - averaged) + (polar == 1 ? " cells past 60 degrees, where neighbours are averaged" : " cells short of 60 degrees") + ", the first at " + where[n, polar];
                }

                Judge(broken[n, 0] <= (Conditions.Count - averaged) / 4000 && broken[n, 1] <= averaged / 25, rules[n].Key + but);
            }
        }

        private static KeyValuePair<string, Func<Condition, bool>> Rule(string says, Func<Condition, bool> holds)
        {
            return new KeyValuePair<string, Func<Condition, bool>>(says, holds);
        }

        private static string Tell(Condition c)
        {
            return string.Join(" ", Enumerable.Range(0, Condition.Numbers).Select(n => ConditionField.All[n].Name + "=" + N(Number(c, n), ConditionField.All[n].Metres ? "0" : "0.00")));
        }

        // ---- on the graphics card -----------------------------------------------------------------------------------

        private static void Card()
        {
            bool hardware = Sky.TestHardware > 0.5f;
            Say("On the graphics card (" + (hardware ? "the card itself" : "the processor standing in for one") + "):");
            string text = ShaderText.Get("Conditions.hlsl", "#define CONDITIONS_CHECK 1");
            var wanted = new List<string[]> { new[] { text, "VSCheck", "vs_5_0" }, new[] { text, "PSCheck", "ps_5_0" } };
            ConditionsCard.Shaders(wanted);
            string failed = ShaderBin.CompileEach(wanted);
            Judge(failed == null, "the shaders that make the maps and read them are built" + (failed != null ? ": NO, " + failed : string.Empty));
            if (failed != null)
                return;

            // Two steps to stand between: what was looked at above, and the same turned a little round the planet and moved on.
            Conditions one = Conditions.Blank(), two = Conditions.Blank();
            using (ConditionsView now = Conditions.Take())
            {
                Conditions from = now.New;
                foreach (Conditions into in new[] { one, two })
                {
                    into.Key = 99; into.Seed = from.Seed; into.Radius = from.Radius; into.LowGround = from.LowGround; into.Depth = from.Depth;
                    into.Clock = into == one ? 0.0 : 120.0;
                    for (int at = 0; at < Conditions.Count; at++)
                        into.Cells[at] = from.Cells[into == one ? at : at / Conditions.Wide * Conditions.Wide + (at + 9) % Conditions.Wide];
                    into.Finish();
                }
            }

            long start = 5000L * Stopwatch.Frequency;
            Conditions.Publish(one, start);
            Conditions.Publish(two, start + Stopwatch.Frequency);
            double[] spans = Spans(one), tops = new double[Condition.Numbers];
            for (int n = 0; n < Condition.Numbers; n++)
                tops[n] = one.Cells.Max(c => Math.Abs(Number(c, n)));

            const int Asked = 4096;
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                DeviceContext context = device.ImmediateContext;
                ConditionsCard.Release();
                Judge(!ConditionsCard.Ready, "nothing is on the card before it is first asked for");
                using (ShaderBin.Built vs = ShaderBin.Compile(text, "VSCheck", "vs_5_0"))
                using (ShaderBin.Built ps = ShaderBin.Compile(text, "PSCheck", "ps_5_0"))
                using (var corners = new VertexShader(device, vs.Bytecode))
                using (var reads = new PixelShader(device, ps.Bytecode))
                using (var ask = new Texture2D(device, Flat(Asked, 1, ResourceUsage.Default, BindFlags.ShaderResource)))
                using (var askView = new ShaderResourceView(device, ask))
                using (var answer = new Texture2D(device, Flat(Asked, 6, ResourceUsage.Default, BindFlags.RenderTarget)))
                using (var answerTarget = new RenderTargetView(device, answer))
                using (var copy = new Texture2D(device, Flat(Asked, 6, ResourceUsage.Staging, BindFlags.None)))
                {
                    Vector3[] ways = Ways(Asked, 21);
                    Func<ConditionsView, float, float[]> look = (now, smaller) =>
                    {
                        var rows = new Vector4[Asked];
                        for (int n = 0; n < Asked; n++)
                            rows[n] = new Vector4(ways[n], smaller);
                        context.UpdateSubresource(rows, ask, 0, Asked * 16);
                        ConditionsCard.Run(device, context, now);
                        context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        context.VertexShader.Set(corners);
                        context.PixelShader.Set(reads);
                        context.PixelShader.SetShaderResource(0, askView);
                        ConditionsCard.Bind(context.PixelShader);
                        context.Rasterizer.SetViewport(0, 0, Asked, 6);
                        context.OutputMerger.SetRenderTargets(answerTarget);
                        context.Draw(3, 0);
                        context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                        ConditionsCard.Unbind(context.PixelShader);
                        context.CopyResource(answer, copy);
                        var got = new float[Asked * 6 * 4];
                        SharpDX.DataBox box = context.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        for (int row = 0; row < 6; row++)
                            Marshal.Copy(box.DataPointer + row * box.RowPitch, got, row * Asked * 4, Asked * 4);
                        context.UnmapSubresource(copy, 0);
                        return got;
                    };

                    foreach (double along in new[] { 0.0, 0.43, 1.0 })
                    {
                        // (The clock takes 1.2 s over this step, as it arrived a second after the one before.)
                        using (ConditionsView now = Conditions.Take(start + Stopwatch.Frequency + (long)(along * 1.2 * Stopwatch.Frequency)))
                        {
                            float[] got = look(now, 0f);
                            double worst = 0.0;
                            string which = string.Empty;
                            for (int n = 0; n < Asked; n++)
                            {
                                Condition here = now.At(ways[n]);
                                for (int k = 0; k < Conditions.Maps * 4; k++)
                                {
                                    float value = got[k / 4 * Asked * 4 + n * 4 + k % 4], right = Number(here, k);
                                    // (What the card's half-sized numbers and the 256 steps of its blending between two cells can be out by.)
                                    double off = Math.Max(Math.Abs(value - right) - tops[k] / 1024.0, 0.0) / Math.Max(spans[k], 1e-3);
                                    if (float.IsNaN(value))
                                        off = 1e9;
                                    if (off > worst)
                                    {
                                        worst = off;
                                        which = ConditionField.All[k].Name + " is " + N(value) + " on the card and " + N(right) + " here, at " + ways[n];
                                    }
                                }
                            }

                            Judge(worst < 0.01, (now.Share > 0f ? "at " + N(now.Share * 100.0, "0") + "% of the way from one step to the next" : along < 0.5 ? "at the first of two steps" : "at the second of them") + " the card reads what the processor reads, at " + Asked + " places: at worst " + N(worst * 100.0, "0.000")
                                + "% of a field's range out" + (worst >= 0.01 ? " (" + which + ")" : string.Empty));
                        }
                    }

                    // The smaller copies: between the least and the most there is, and the same at a pole from every side.
                    using (ConditionsView now = Conditions.Take(start + 3L * Stopwatch.Frequency))
                    {
                        Vector3[] kept = ways;
                        ways = new Vector3[Asked];
                        for (int n = 0; n < Asked; n++)
                        {
                            double round = n * Math.PI * 2.0 / Asked;
                            ways[n] = n < Asked / 2 ? kept[n] : new Vector3((float)(Math.Cos(round) * 1e-5), n < Asked * 3 / 4 ? 1f : -1f, (float)(Math.Sin(round) * 1e-5));
                        }

                        double outside = 0.0, apart = 0.0;
                        foreach (float smaller in new[] { 1f, 2.6f, 4f, 5f })
                        {
                            float[] got = look(now, smaller);
                            for (int k = 0; k < Condition.FirstWind; k++)
                            {
                                if (spans[k] <= 0.0)
                                    continue;
                                float least = two.Cells.Min(c => Number(c, k)), most = two.Cells.Max(c => Number(c, k));
                                for (int n = 0; n < Asked; n++)
                                {
                                    double value = got[k / 4 * Asked * 4 + n * 4 + k % 4], room = tops[k] / 1024.0 + 0.002 * spans[k];
                                    outside = Math.Max(outside, Math.Max(least - room - value, value - most - room) / spans[k]);
                                    if (double.IsNaN(value))
                                        outside = 1e9;
                                    if (n >= Asked / 2)
                                    {
                                        double pole = got[k / 4 * Asked * 4 + (n < Asked * 3 / 4 ? Asked / 2 : Asked * 3 / 4) * 4 + k % 4];
                                        apart = Math.Max(apart, (Math.Abs(value - pole) - tops[k] / 1024.0) / spans[k]);
                                    }
                                }
                            }
                        }

                        Judge(outside <= 0.0 && apart < 0.005, "the smaller copies stay within what the full map has, and are the same at a pole from every side (" + N(Math.Max(apart, 0.0) * 100.0, "0.000") + "% apart)");
                        ways = kept;
                    }

                    // How long sending and mixing take.
                    using (var query = new Query(device, new QueryDescription { Type = QueryType.Event }))
                    {
                        Action wait = () =>
                        {
                            context.End(query);
                            context.Flush();
                            while (!context.GetData(query, out SharpDX.Mathematics.Interop.RawBool done) || !done)
                                Thread.SpinWait(50);
                        };

                        var sends = new List<double>();
                        double clock = 240.0;
                        for (int go = 0; go < 6; go++)
                        {
                            Conditions more = Conditions.Blank();
                            Array.Copy(two.Cells, more.Cells, Conditions.Count);
                            more.Key = 99; more.Seed = two.Seed; more.Radius = two.Radius; more.LowGround = two.LowGround; more.Depth = two.Depth;
                            more.Clock = clock += 120.0;
                            more.Packed();
                            long came = start + (long)((10.0 + go) * Stopwatch.Frequency);
                            Conditions.Publish(more, came);
                            using (ConditionsView now = Conditions.Take(came + Stopwatch.Frequency / 100))
                                ConditionsCard.Run(device, context, now);
                            wait();
                            sends.Add(ConditionsCard.SentMs);
                        }

                        const int Goes = 400;
                        wait();
                        long began = Stopwatch.GetTimestamp();
                        double thread = 0.0;
                        int mixed = ConditionsCard.MixCount;
                        for (int go = 0; go < Goes; go++)
                        {
                            using (ConditionsView now = Conditions.Take(start + (long)((15.0 + (go % 2 == 0 ? 0.2 : 0.7)) * Stopwatch.Frequency)))
                                ConditionsCard.Run(device, context, now);
                            thread += ConditionsCard.MixMs;
                        }

                        wait();
                        Say("  one step sent to the card takes " + N(Middling(sends), "0.00") + " ms of the thread that draws, once a step; mixing two of them and making the smaller copies "
                            + N(Ms(began) / Goes, "0.000") + " ms from beginning to end (" + N(thread / Goes, "0.000") + " ms of the thread), " + (ConditionsCard.MixCount - mixed) + " times over");
                        Judge(ConditionsCard.MixCount - mixed == Goes, "it is mixed again when the moment has moved on");
                        int before = ConditionsCard.MixCount;
                        using (ConditionsView now = Conditions.Take(start + 100L * Stopwatch.Frequency))
                        {
                            ConditionsCard.Run(device, context, now);
                            ConditionsCard.Run(device, context, now);
                            ConditionsCard.Run(device, context, now);
                        }

                        Judge(ConditionsCard.MixCount - before <= 1, "and not when it has not");
                    }

                    Conditions.Clear();
                    using (ConditionsView now = Conditions.Take())
                        Judge(!ConditionsCard.Run(device, context, now) && !ConditionsCard.Ready, "with no weather there is nothing to read, and it says so");
                    ConditionsCard.Release();
                }
            }
        }

        private static Texture2DDescription Flat(int wide, int tall, ResourceUsage usage, BindFlags bind)
        {
            return new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), Usage = usage, BindFlags = bind,
                CpuAccessFlags = usage == ResourceUsage.Staging ? CpuAccessFlags.Read : CpuAccessFlags.None,
            };
        }

        // ---- pictures of the fields ---------------------------------------------------------------------------------

        private const int PicWide = 512, PicTall = 256, Margin = 10, Words = 40, Across = 4;

        // The whole planet, as the map has it; and for a scene the country round its middle as well, as the picture sees it: to the right is to the
        // right, up is away from the camera. (A cross marks the middle, and two dots below it where the views of the storm stand, 9 and 13 km short of it.)
        private static string Pictures(ConditionsView now, string folder, string tag, int scene, string title, bool each)
        {
            System.IO.Directory.CreateDirectory(folder);
            var written = new List<string>();
            ConditionViews.View[] views = ConditionViews.All.Skip(ConditionViews.First).ToArray();
            foreach (bool near in scene == 0 ? new[] { false } : new[] { false, true })
            {
                const float NearWide = 80000f;
                Vector3 away = Vector3.Cross(_middle, _right);
                var values = new Condition[PicWide * PicTall];
                Parallel.For(0, PicTall, y =>
                {
                    for (int x = 0; x < PicWide; x++)
                    {
                        Vector3 way;
                        if (near)
                        {
                            float right = ((x + 0.5f) / PicWide - 0.5f) * NearWide / now.LowGround, up = (0.5f - (y + 0.5f) / PicTall) * NearWide * PicTall / PicWide / now.LowGround;
                            way = Vector3.Normalize(_middle + _right * right + away * up);
                        }
                        else
                        {
                            way = Conditions.Way(x * Conditions.Wide / PicWide, y * Conditions.Tall / PicTall);
                        }

                        values[x + y * PicWide] = now.At(way);
                    }
                });

                string where = near ? "the 80 km round the middle of the scene, as the camera sees it" : "the whole planet, north at the top";
                string path = System.IO.Path.Combine(folder, "conditions" + tag + (near ? "-near" : "-map") + ".png");
                int down = (views.Length + Across - 1) / Across;
                using (var sheet = new Bitmap(Margin + Across * (PicWide + Margin), 44 + down * (PicTall + Words + Margin), PixelFormat.Format24bppRgb))
                using (System.Drawing.Graphics draw = System.Drawing.Graphics.FromImage(sheet))
                using (var large = new Font("Segoe UI", 18f, GraphicsUnit.Pixel))
                using (var small = new Font("Segoe UI", 14f, GraphicsUnit.Pixel))
                {
                    draw.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    draw.Clear(System.Drawing.Color.FromArgb(24, 24, 26));
                    draw.DrawString("The conditions of " + title + ": " + where, large, Brushes.White, Margin, 10f);
                    for (int n = 0; n < views.Length; n++)
                    {
                        using (Bitmap one = Field(views[n], values, now.Depth, near))
                        {
                            int left = Margin + n % Across * (PicWide + Margin), top = 44 + n / Across * (PicTall + Words + Margin);
                            draw.DrawImageUnscaled(one, left, top + Words);
                            draw.DrawString(views[n].Name, small, Brushes.White, left, top);
                            string legend = ConditionViews.Legend(views[n], now.Depth);
                            draw.DrawString(legend.Substring(legend.IndexOf(": blue", StringComparison.Ordinal) + 2), small, Brushes.LightGray, left, top + 18);
                            if (!each)
                                continue;
                            using (var single = new Bitmap(PicWide, PicTall + Words, PixelFormat.Format24bppRgb))
                            using (System.Drawing.Graphics put = System.Drawing.Graphics.FromImage(single))
                            {
                                put.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                                put.Clear(System.Drawing.Color.FromArgb(24, 24, 26));
                                put.DrawImageUnscaled(one, 0, Words);
                                put.DrawString(views[n].Name + " (" + title + ")", small, Brushes.White, 2f, 1f);
                                put.DrawString(legend.Substring(legend.IndexOf(": blue", StringComparison.Ordinal) + 2), small, Brushes.LightGray, 2f, 19f);
                                single.Save(path.Substring(0, path.Length - 4) + "-" + (n + ConditionViews.First).ToString("00", Plain) + ".png", ImageFormat.Png);
                            }
                        }
                    }

                    sheet.Save(path, ImageFormat.Png);
                    written.Add(path);
                }
            }

            return "  pictures: " + string.Join(", ", written) + (each ? " and one to a field beside them" : string.Empty);
        }

        private static Bitmap Field(ConditionViews.View view, Condition[] values, float depth, bool near)
        {
            var picture = new Bitmap(PicWide, PicTall, PixelFormat.Format24bppRgb);
            BitmapData data = picture.LockBits(new System.Drawing.Rectangle(0, 0, PicWide, PicTall), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            for (int y = 0; y < PicTall; y++)
            {
                byte* row = (byte*)data.Scan0 + y * data.Stride;
                for (int x = 0; x < PicWide; x++)
                {
                    // (The same colours as the drawing's: PSDraw in Sky.cs.)
                    float v = ConditionViews.Place(view, view.Read(values[x + y * PicWide]), depth);
                    float red = MathHelper.Clamp(v * 2f - 0.8f, 0f, 1f), green = MathHelper.Clamp(1f - Math.Abs(v * 2f - 1f), 0f, 1f), blue = MathHelper.Clamp(1.2f - v * 2f, 0f, 1f);
                    bool mark = near && (x == PicWide / 2 && Math.Abs(y - PicTall / 2) < 5 || y == PicTall / 2 && Math.Abs(x - PicWide / 2) < 5 || Math.Abs(x - PicWide / 2) < 2 && (Math.Abs(y - PicTall / 2 - 58) < 2 || Math.Abs(y - PicTall / 2 - 83) < 2));
                    row[x * 3] = mark ? (byte)255 : (byte)(blue * 255f);
                    row[x * 3 + 1] = mark ? (byte)255 : (byte)(green * 255f);
                    row[x * 3 + 2] = mark ? (byte)255 : (byte)(red * 255f);
                }
            }

            picture.UnlockBits(data);
            return picture;
        }
    }
}
