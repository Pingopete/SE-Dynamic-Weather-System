using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // The gusts in what lands on glass (GlassGusts.cs): tools\window-check.ps1, and by itself with -What gusts, or gusts:<file> for a table of one minute and the times.
    internal static partial class WindowCheck
    {
        // The rain at the camera as the game's thread has it, ten times a second, from the drawn rain to the drops that land (WeatherState.UpdateFromGame, UpdateDropAmount, ShelterFeed.RunDrops).
        internal sealed class Gusty
        {
            public float Rain, Steady, Ripples;     // of the heaviest, with no gust in it; the wind, m/s; how strong the sheets are
            public Vector3D At;
            public float Intensity, Amount, Level, Seen, Wind, Extra;
            public Vector3 Way = new Vector3(-0.6f, 0f, 0.8f), Ship, Air, Fall;       // which way it blows; how fast the glass goes; and the air and the rain past it, as the drops have them
            public float Small;                     // how strong the smallest gusts are (0: as before there were any)
            private int _tick;
            private double _clock;
            private GlassGusts.Sum _sum;

            private readonly Vector3 _up;

            public Gusty(float rain, float steady, float gusty, Vector3? way = null, Vector3? up = null)
            {
                Way = way ?? Way;
                _up = up ?? Vector3.Up;
                Rain = Intensity = Level = rain;
                Steady = steady;
                Gusts.Strength = gusty;
                Ripples = gusty * 0.514f;       // (the owner's Rain gust sheets)
                Amount = WeatherState.AutoDropAmount(rain);
                At = new Vector3D(100.0, 40.0, 300.0);
                GlassGusts.Reset();
                WeatherState.WindDirection = Way;
                WeatherState.WindSpeedSteady = steady;
                Fall = Way * steady - _up * 8f;
                WeatherState.RainDropAmountAuto = true;
            }

            // The wind carries the pattern past the camera: here the camera goes the other way through it.
            public void Step(float seconds, float speed)
            {
                At -= (Vector3D)Way * (speed * seconds);
                if (Small > 0f)
                    Gusts.PutSmall(At, Way * speed, _up, _clock += seconds, Small, false);
                float sheet = Math.Max(1f + Ripples * 1.6f * Gusts.At(At), 0f);
                Seen = Math.Min(Rain * sheet, 1f);
                if (_tick++ % 6 == 0)
                {
                    Intensity += (Seen - Intensity) * 0.12f;
                    Amount += MathHelper.Clamp(WeatherState.AutoDropAmount(Intensity) - Amount, -0.25f, 0.25f);
                    Wind = Gusts.Speed(Steady, Gusts.At(At));
                }

                Level += MathHelper.Clamp(Intensity - Level, -seconds / 3f, seconds / 3f);
                Vector3 past = Way * Wind - Ship;
                Air += (past * WeatherState.AirScale - Air) * Math.Min(1f, seconds / 0.25f);
                Fall += (past - _up * 8f - Fall) * Math.Min(1f, seconds / 1.5f);
                GlassGusts.Step(At, seconds, Intensity, Ripples, Vector3.Zero, Gusts.Speed(1f, Ripples > 0f ? Gusts.At(At) : 0f));
                Extra = GlassGusts.More(ref _sum, past - _up * 8f, GlassGusts.Gust, seconds, Intensity);
            }
        }

        private static double Like(List<double> a, List<double> b, int late)
        {
            double ma = 0, mb = 0, ab = 0, aa = 0, bb = 0;
            int n = a.Count - late;
            for (int i = 0; i < n; i++) { ma += a[i]; mb += b[i + late]; }
            ma /= n; mb /= n;
            for (int i = 0; i < n; i++) { double x = a[i] - ma, y = b[i + late] - mb; ab += x * y; aa += x * x; bb += y * y; }
            return ab / Math.Sqrt(Math.Max(aa * bb, 1e-20));
        }

        private static double Swing(List<double> a)
        {
            double mean = 0, sum = 0;
            foreach (double x in a) mean += x / a.Count;
            foreach (double x in a) sum += (x - mean) * (x - mean) / a.Count;
            return Math.Sqrt(sum) / mean;
        }

        // How far behind `a` `b` runs, in steps, by where the two are most alike; and how alike.
        private static int Behind(List<double> a, List<double> b, out double like)
        {
            int best = 0;
            like = -1.0;
            for (int late = 0; late <= 240; late += 3)
            {
                double now = Like(a, b, late);
                if (now > like) { like = now; best = late; }
            }

            return best;
        }

        private static void GustBursts(string table)
        {
            float had = WeatherState.GlassBursts, gusty = Gusts.Strength;
            try
            {
                Say("Gusts in what lands on glass (GlassGusts.cs), against the rain as it is drawn at the camera and as the splashes have it:");
                WeatherState.GlassBursts = 1f;
                foreach (float[] way in new[] { new[] { 0.15f, 4f, 0.7f, 4f }, new[] { 0.3f, 6f, 1f, 6f }, new[] { 0.6f, 9f, 1.2f, 9f }, new[] { 1f, 12f, 1.4f, 12f }, new[] { 0.3f, 6f, 1f, 100f } })
                {
                    var rain = new Gusty(way[0], way[1], way[2]);
                    if (way[3] > 50f) rain.Ship = rain.Way * -way[3];
                    List<double> seen = new List<double>(), was = new List<double>(), now = new List<double>();
                    double wasAll = 0, nowAll = 0, most = 0, jump = 0, before = -1;
                    for (int i = 0; i < 60 * 1200; i++)
                    {
                        rain.Step(1f / 60f, way[3]);
                        if (i < 600) continue;
                        double lands = rain.Amount * (1f + rain.Extra);
                        seen.Add(Math.Max(1f + rain.Ripples * 1.6f * Gusts.At(rain.At), 0f));
                        was.Add(rain.Amount);
                        now.Add(lands);
                        wasAll += rain.Amount;
                        nowAll += lands;
                        most = Math.Max(most, 1f + rain.Extra);
                        if (before >= 0) jump = Math.Max(jump, Math.Abs(rain.Extra - before));
                        before = rain.Extra;
                    }

                    int lateWas = Behind(seen, was, out double likeWas), lateNow = Behind(seen, now, out double likeNow);
                    double mean = nowAll / wasAll, spread = Swing(now), spreadWas = Swing(was);
                    string line = "rain " + N(way[0]) + ", wind " + N(way[1]) + " m/s, met at " + N(way[3]) + " m/s: in twenty minutes " + N(mean * 100, "0.0") + "% of what landed before; goes up and down by " + N(spread * 100, "0")
                        + "% (before " + N(spreadWas * 100, "0") + "%, the drawn rain " + N(Swing(seen) * 100, "0") + "%), " + N(lateNow / 60.0, "0.00") + " s behind the drawn rain (before " + N(lateWas / 60.0, "0.00") + " s) and " + N(likeNow, "0.00") + " like it (before " + N(likeWas, "0.00") + "), at most " + N(most, "0.0") + " times the slow rain, "
                        + N(jump * 100, "0.0") + "% in one step";
                    bool fast = way[3] > 50f;
                    Judge(Math.Abs(mean - 1.0) < 0.05 && jump < 0.2 && (fast ? spread < 0.5 : spread > spreadWas && lateNow <= 18 && lateNow < lateWas && likeNow > (way[0] < 0.9f ? 0.9 : 0.8)), line);
                }

                // Nothing without gusts, with the slider at nothing, or in the dry.
                var calm = new Gusty(0.6f, 9f, 0f);
                bool none = true;
                for (int i = 0; i < 600; i++) { calm.Step(1f / 60f, 9f); none &= calm.Extra == 0f && GlassGusts.Pushes(GlassGusts.Gust, Vector3.Zero) == Vector3.Zero; }
                WeatherState.GlassBursts = 0f;
                calm = new Gusty(0.6f, 9f, 1.2f);
                for (int i = 0; i < 600; i++) { calm.Step(1f / 60f, 9f); none &= calm.Extra == 0f && GlassGusts.Pushes(GlassGusts.Gust, Vector3.Zero) == Vector3.Zero; }
                WeatherState.GlassBursts = 1f;
                Judge(none, "no gusts, or the slider at 0: nothing at all is added or taken");
                calm = new Gusty(0.6f, 9f, 1.2f);
                for (int i = 0; i < 600; i++) calm.Step(1f / 60f, 9f);
                for (int i = 0; i < 7200; i++) GlassGusts.Step(calm.At, 1f / 60f, 0.6f, 0f, Vector3.Zero, 1f);
                var sum = new GlassGusts.Sum();
                Judge(GlassGusts.More(ref sum, calm.Fall, GlassGusts.Gust, 1f / 60f, 0.6f) == 0f && GlassGusts.Pushes(GlassGusts.Gust, Vector3.Zero) == Vector3.Zero, "two minutes after the gusts are over it is nothing to the bit again");

                DropSim.Inputs input = Owner(1f, Onto(8f));
                DropSim.Main.Clear();
                input.Burst = 1.5f;
                Rain(ref input, 0.5f);
                int with = Wall.Count;
                DropSim.Main.Clear();
                input.Burst = 0f;
                Rain(ref input, 0.5f);
                int without = Wall.Count;
                Judge(with > without * 2, "half a second of a hard gust on a dry pane: " + with + " drops (without it " + without + ")");

                // The same under an overhang, on the house of the rain shadow: the wall in the open has more, the dry part of it none.
                var eye = new Vector3(12f, 5f, 24f);
                var fall = new Vector3(-6f, -8f, 0f);
                List<PaneShadow.Panes> windows = Windows();
                FallShadow.State house = House(fall, Vector3.Zero, 1f);
                var dry = new float[2];
                var open = new float[2];
                for (int run = 0; run < 2; run++)
                {
                    var net = new PaneShadow();
                    net.Follow(5, windows, eye);
                    Goes(net, house, 0f);
                    DropSim.Main.Clear();
                    input = Owner(1f, fall);
                    input.Camera = eye;
                    input.Wanted = WideWall;
                    input.Kept = net;
                    input.Burst = 1.5f * run;
                    for (int i = 0; i < 180; i++)
                    {
                        Goes(net, house, 1f / 60f);
                        DropSim.Move(DropSim.Main, ref input);
                    }

                    Part(DropSim.Main.Planes[3], 6f, 9.5f, 20f, 23f, DropSim.Scales[1], out dry[run], out _);
                    Part(DropSim.Main.Planes[3], 6f, 9.5f, 25.5f, 28.5f, DropSim.Scales[1], out open[run], out _);
                }

                Judge(dry[1] < open[1] * 0.02f && open[1] > open[0] * 1.6f, "three seconds of it beside an overhang: " + N(open[1], "0") + " drops to a square metre in the open (without it " + N(open[0], "0") + "), under the overhang " + N(dry[1], "0") + " (" + N(dry[0], "0") + ")");
                DropSim.Main.Clear();

                GustEdges();
                if (table != null)
                    GustTable(table);
            }
            finally
            {
                WeatherState.GlassBursts = had;
                Gusts.Strength = gusty;
                GlassGusts.Reset();
                DropSim.Main.Clear();
            }
        }

        // One minute beside a window, and how long the steps of the drops take: as it was, and with the gusts.
        private static void GustTable(string file)
        {
            foreach (float[] way in new[] { new[] { 0.35f, 6f, 1f }, new[] { 0.6f, 9f, 1.2f }, new[] { 1f, 12f, 1.4f } })
            {
                var text = new StringBuilder("seconds,sheet,wind,drawn,amount,burst,landedWas,landedNow,runningWas,runningNow,blownWas,blownNow,sinksNow,sittingWas,sittingNow,msWas,msNow\n");
                var each = new List<string[]>();
                // (Other programs run beside this. The same minute is run five times, as before and with the gusts by turns, and of each step the quickest counts.)
                const int Rounds = 5, First = 600, Steps = 60 * 70;
                var took = new[] { new double[Steps], new double[Steps] };
                var ends = new string[2];
                for (int round = 0; round < Rounds * 2; round++)
                {
                    int run = round & 1;
                    each = new List<string[]>();
                    WeatherState.GlassBursts = run;
                    var rain = new Gusty(way[0], way[1], way[2]);
                    DropSim.Main.Clear();
                    DropSim.Inputs input = Owner(way[0], rain.Fall);
                    input.Wanted = new[] { true, true, true, true, false, true, false, false, false };
                    input.Soaked = 2000f;
                    var watch = new Stopwatch();
                    for (int i = 0; i < Steps; i++)
                    {
                        rain.Step(1f / 60f, way[1]);
                        input.Air = rain.Air + GlassGusts.Pushes(GlassGusts.Gust, rain.Air);
                        input.Fall = rain.Fall;
                        input.Level = rain.Level;
                        input.Amount = rain.Amount;
                        input.Burst = rain.Extra;
                        watch.Restart();
                        DropSim.Move(DropSim.Main, ref input);
                        double ms = watch.Elapsed.TotalMilliseconds;
                        took[run][i] = round < 2 ? ms : Math.Min(took[run][i], ms);
                        if (i < First || i % 6 != 0) continue;
                        double across = 0, down = 0;
                        for (int n = 0; n < Wall.MovingCount; n++) { down -= Wall.Moving[n].VX; across += Wall.Moving[n].VY; }
                        int many = Math.Max(Wall.MovingCount, 1);
                        each.Add(new[] { N((i - First) / 60.0, "0.00"), N(GlassGusts.Sheet, "0.000"), N(rain.Wind, "0.00"), N(rain.Seen, "0.000"), N(rain.Amount, "0.000"), N(rain.Extra, "0.000"),
                            N(30f * rain.Amount * (1f + rain.Extra) * Math.Min(rain.Level * 6f, 1f) * Meet(rain.Fall), "0.0"), Wall.MovingCount.ToString(Plain), N(across / many, "0.0000"), N(down / many, "0.0000"), Wall.Count.ToString(Plain) });
                    }

                    if (run == 0) _wasRows = each.ToArray();
                    ends[run] = Wall.Count + " drops sit on the near wall, " + Wall.MovingCount + " run";
                }

                // In the gusts by themselves: the steps in which more lands than before.
                double inWas = 0, inNow = 0;
                int gusts = 0;
                for (int i = 0; i < each.Count; i++)
                {
                    if (double.Parse(each[i][5], Plain) < 0.1) continue;
                    inWas += Near6(took[0], First + i * 6);
                    inNow += Near6(took[1], First + i * 6);
                    gusts++;
                }

                Say("  rain " + N(way[0]) + ": in the gusts alone (" + N(gusts / 10.0, "0") + " s of the minute) a step takes " + N(inNow / Math.Max(gusts, 1), "0.000") + " ms, before " + N(inWas / Math.Max(gusts, 1), "0.000"));
                for (int run = 0; run < 2; run++)
                {
                    var goes = new List<double>();
                    for (int i = First; i < Steps; i++) goes.Add(took[run][i]);
                    double mean = 0;
                    foreach (double ms in goes) mean += ms / goes.Count;
                    goes.Sort();
                    Say("  rain " + N(way[0]) + ", wind " + N(way[1]) + ", five maps, " + (run == 0 ? "as before " : "with gusts") + ": a step of the drops " + N(mean, "0.000") + " ms in the mean, the middle " + N(goes[goes.Count / 2], "0.000") + ", one in a hundred over "
                        + N(goes[goes.Count * 99 / 100], "0.000") + ", one in a thousand over " + N(goes[goes.Count * 999 / 1000], "0.000") + ", the longest " + N(goes[goes.Count - 1], "0.000") + "; at the end " + ends[run]);
                }

                for (int i = 0; i < each.Count; i++)
                {
                    string[] was = _wasRows[i], now = each[i];
                    text.AppendLine(string.Join(",", now[0], now[1], now[2], now[3], now[4], now[5], was[6], now[6], was[7], now[7], was[8], now[8], now[9], was[10], now[10], N(Near6(took[0], First + i * 6), "0.000"), N(Near6(took[1], First + i * 6), "0.000")));
                }

                File.WriteAllText(file + "-" + N(way[0]) + ".csv", text.ToString());
            }

            // And the reckoning itself.
            WeatherState.GlassBursts = 1f;
            var one = new Gusty(0.6f, 9f, 1.2f);
            Vector3D at = one.At;
            float sum = 0f;
            var landed = new GlassGusts.Sum();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 200000; i++) { at.X += 0.01; GlassGusts.Step(at, 1e-3f, 0.6f, 0.6f, Vector3.Zero, Gusts.Speed(1f, Gusts.At(at))); sum += GlassGusts.More(ref landed, one.Fall, GlassGusts.Gust, 1e-3f, 0.6f) + GlassGusts.Pushes(GlassGusts.Gust, Vector3.Zero).X; }
            Say("  the gust itself, asked once a frame: " + N(clock.Elapsed.TotalMilliseconds / 200000 * 1000, "0.00") + " thousandths of a millisecond" + (sum == 1f ? " " : ""));
        }

        private static string[][] _wasRows;

        private static double Near6(double[] took, int at)
        {
            double sum = 0;
            int end = Math.Min(at + 6, took.Length);
            for (int i = at; i < end; i++) sum += took[i];
            return sum / (end - at);
        }

        // The share of it that a wall looking along X gets (MapStep.Meets).
        private static float Meet(Vector3 fall)
        {
            float facing = Math.Abs(fall.X) / fall.Length(), spray = 0.1856f * (0.35f + 0.325f * (facing + 1f));
            return Math.Min(1f, facing + spray * (1f - facing));
        }
    }
}
