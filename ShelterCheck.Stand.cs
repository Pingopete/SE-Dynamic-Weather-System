using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Whether the wet on walls, decks and slopes stands still while the rain does (WetField.cs), without the game: a house with ledges, posts and eaves on a deck, a slope and two ships,
    // drawn by the real overlay (ShelterCheck.Wet.cs) through a gusty minute, at four strengths of wind, as it was before and as it is; how much changes from one picture to the
    // next; how a change of the wind goes over; and that nothing gets in under a wide roof or into a shut room. tools\wet-check.ps1 -Only stand.
    internal static unsafe partial class ShelterCheck
    {
        private static bool _standing;                  // the scene is this one
        private static bool _huts;                      // with two huts of thin walls (ShelterCheck.Doubt.cs)
        private const float StandGusts = 0.9f;          // as strong as the owner's setting makes them in a good rain (1.556 of 0.58)
        private static readonly Vector3 StandWind = StandAlong(6f);

        // A way over the level so many degrees off the walls of the house: what draws the shade of a ledge out the longest.
        private static Vector3 StandAlong(float degrees)
        {
            double turn = 0.35 - degrees * Math.PI / 180.0;
            return new Vector3((float)Math.Cos(turn), 0f, -(float)Math.Sin(turn));
        }

        private static List<Made> StandGrids()
        {
            Made home = New("home", WetCamera + new Vector3D(0, -3.75 - WetDeck, 0), new Vector3(0.35f, 0f, 0f), 2.5, new Vector3I(44, 14, 44), Vector3.Zero);
            void Fill(int x0, int y0, int z0, int x1, int y1, int z1, bool thin = false) => home.Fill(new Vector3I(x0, y0, z0), new Vector3I(x1, y1, z1), thin ? TopLayer() : ulong.MaxValue);
            Fill(1, 0, 1, 42, 1, 42);
            // The house: walls round a room that is shut, a roof that stands out over them by a cell, posts and ledges on every side.
            Fill(12, 2, 10, 26, 8, 10); Fill(12, 2, 20, 26, 8, 20); Fill(12, 2, 10, 12, 8, 20); Fill(26, 2, 10, 26, 8, 20);
            Fill(11, 8, 9, 27, 8, 21, true);
            for (int x = 14; x < 26; x += 4)
            {
                Fill(x, 2, 9, x, 5, 9); Fill(x, 2, 21, x, 5, 21);
                Fill(x + 1, 5, 9, x + 2, 5, 9, true); Fill(x + 1, 4, 21, x + 2, 4, 21, true);
            }
            for (int z = 12; z < 20; z += 4)
            {
                Fill(11, 2, z, 11, 5, z); Fill(27, 2, z, 27, 5, z);
                Fill(11, 5, z + 1, 11, 5, z + 2, true); Fill(27, 4, z + 1, 27, 4, z + 2, true);
            }
            // A wide roof on four posts, with nothing round it; a low wall about a part of the deck; machinery.
            Fill(29, 7, 24, 41, 7, 40);
            Fill(29, 2, 24, 29, 6, 24); Fill(41, 2, 24, 41, 6, 24); Fill(29, 2, 40, 29, 6, 40); Fill(41, 2, 40, 41, 6, 40);
            Fill(3, 2, 26, 3, 2, 40); Fill(3, 2, 40, 18, 2, 40); Fill(8, 2, 30, 10, 3, 32); Fill(14, 2, 35, 14, 5, 35);
            if (_huts)
                StandHuts(home);
            Made slope = New("slope", WetCamera + new Vector3D(16, -4.4, 12), new Vector3(0.9f, 0.45f, 0f), 2.5, new Vector3I(9, 3, 9), Vector3.Zero);
            slope.Fill(new Vector3I(0, 1, 0), new Vector3I(8, 1, 8));
            slope.Fill(new Vector3I(4, 2, 4), new Vector3I(4, 2, 4));
            var made = new List<Made> { home, slope };
            for (int n = 0; n < 2; n++)
            {
                Made ship = New("ship " + n, WetCamera + new Vector3D(-20 + 9 * n, 0.4 - WetDeck, 16 + 6 * n), new Vector3(1.1f + n, 0.02f, 0.02f), 0.5, new Vector3I(24, 9, 36), Vector3.Zero);
                ship.Fill(new Vector3I(9, 1, 1), new Vector3I(15, 7, 34));
                ship.Fill(new Vector3I(1, 4, 12), new Vector3I(22, 4, 24), TopLayer());
                made.Add(ship);
            }
            return made;
        }

        // Where one looks from, by the house's own cells: two corners of the house, so all four of its walls; the open deck and the roof; the slope and the ships; the shut room; under the middle of the wide roof.
        private static readonly (string Name, Vector3D From, Vector3D To, bool Dry)[] StandViews =
        {
            ("walls one", new Vector3D(33, 5.5, 3), new Vector3D(20, 4.5, 14), false), ("walls two", new Vector3D(5, 5.5, 27), new Vector3D(18, 4.5, 16), false),
            ("deck", new Vector3D(23, 7, 31), new Vector3D(10, 2, 34), false), ("slope and ships", new Vector3D(28, 10, 43), new Vector3D(17, 2, 33), false),
            ("shut room", new Vector3D(14, 4, 12), new Vector3D(24, 3, 18), true), ("under a roof", new Vector3D(35, 4.5, 31), new Vector3D(35, 2, 31.4), true),
        };

        // How far two pictures are apart in how wet each pixel is said to be: by its gloss, which goes from 0.3 dry to its most. `sum`: over all pixels; `much`: how many hundredths of them by over a twentieth.
        private static void StandApart(byte[][] a, byte[][] b, int wide, int high, ref double sum, ref double most, ref double much)
        {
            long all = 0, over = 0;
            double differ = 0.0;
            for (int n = 0; n < wide * high; n++)
            {
                if (a[2][n * 4 + 3] == 0)
                    continue;
                all++;
                int by = Math.Abs(a[1][n * 4 + 3] - b[1][n * 4 + 3]);
                differ += by;
                over += by > 12 ? 1 : 0;
            }
            differ /= 255.0 * Math.Max(all, 1);
            sum += differ;
            most = Math.Max(most, differ);
            much += 100.0 * over / Math.Max(all, 1);
        }

        private static double StandGust(double t, double wind)
        {
            // (Half an hour in, so that the field is not at the start of its pattern.)
            return Gusts.Signal(Gusts.Wrapped(WetCamera - (Vector3D)StandWind * (wind * (t + 1800.0)), Gusts.Wrap));
        }

        private static void WetStand(Device device, WetScene scene, Action<WetSet> put, Action<PixelShader, PixelShader> draw, Func<byte[][]> read, PixelShader now, PixelShader nowLand, PixelShader then, PixelShader thenLand,
            string folder, int wide, int high, string only, Action<Vector3D> stand, Action<double, double> look)
        {
            var set = new WetSet { Name = "full" };
            Made home = scene.Grids[0];
            bool hasThen = then != null;
            then = then ?? now;
            thenLand = thenLand ?? nowLand;
            Vector3 up = Vector3.Up;
            FallShadow.State state = scene.State;
            void See(int n)
            {
                var view = StandViews[n];
                // (What is under the wide roof is looked at from right over it, as far downwind as the rain is carried in under five blocks of height.)
                Vector3 goes = state.Goes[FallShadow.Lasting];
                Vector3D in_ = view.Dry && view.Name != "shut room" ? new Vector3D(Math.Min(5.0 * Math.Sqrt(goes.X * goes.X + goes.Z * goes.Z) / -goes.Y, 5.0), 0, 0) : Vector3D.Zero;
                Vector3 from = OfCell(home, view.From + in_, WetCamera), to = OfCell(home, view.To + in_, WetCamera), way = Vector3.Normalize(to - from);
                stand(from);
                look(Math.Atan2(way.X, -way.Z) * 180.0 / Math.PI, Math.Asin(way.Y) * 180.0 / Math.PI);
                state.Camera = state.CameraThen = WetCamera + (Vector3D)from;
            }
            void Goes(Vector3 lasting)
            {
                state.Goes[FallShadow.Lasting] = lasting;
                foreach (int m in new[] { 2, 3 })
                    state.Grounds[m].Lean = new Vector2(lasting.X / -lasting.Y, -lasting.Z / -lasting.Y);
            }
            void Step(float seconds, float fallen)
            {
                // (By frames of a thirtieth of a second, as the game has them: only so many places are done in one.)
                FallShadow.Send(device, device.ImmediateContext, state);
                for (float left = seconds; left > 1e-4f; left -= 1f / 30f)
                    WetField.Step(device, state, state.Count, Math.Min(left, 1f / 30f), true, fallen);
            }
            byte[][] Shot(int view, bool old)
            {
                See(view);
                put(old ? new WetSet { Name = "old", Old = true } : set);
                draw(old ? then : now, old ? thenLand : nowLand);
                WetField.Off = false;
                return read();
            }
            void Apart(byte[][] a, byte[][] b, ref double sum, ref double most, ref double much, ref long pairs)
            {
                StandApart(a, b, wide, high, ref sum, ref most, ref much);
                pairs++;
            }

            if (only.StartsWith("standdoubt", StringComparison.Ordinal))
            {
                WetDoubt(device, scene, See, Goes, Step, Shot, folder, wide, high, only);
                return;
            }

            const float Every = 0.2f;
            const int Pictures = 300;
            var totals = new double[2];
            foreach (float wind in new[] { 0f, 5f, 12f, 25f })
            {
                if (only.Length > 5 && only.Substring(5) != N(wind))
                    continue;
                WeatherState.WindDirection = StandWind;
                WeatherState.WindSpeedSteady = WeatherState.WindSpeedNow = wind;
                Gusts.Strength = StandGusts;
                Vector3 steady = StandWind * wind - up * 8f;

                // What the mean of the gusty fall comes to, as it was: 45 seconds of the fall at the camera, itself eased over two thirds of one.
                var means = new Vector3[Pictures];
                Vector3 falls = steady, mean = steady;
                const float Tick = 0.05f;
                for (int n = (int)(-240f / Tick); n < Pictures * Every / Tick; n++)
                {
                    float speed = Gusts.Speed(wind, (float)StandGust(n * Tick, wind), StandGusts);
                    falls += (StandWind * speed - up * 8f - falls) * (Tick * 1.5f);
                    mean += (falls - mean) * (1f - (float)Math.Exp(-Tick / 45f));
                    if (n >= 0 && n % (int)Math.Round(Every / Tick) == 0)
                        means[n / (int)Math.Round(Every / Tick)] = mean;
                }
                double least = double.MaxValue, greatest = 0.0;
                foreach (Vector3 one in means)
                {
                    double lean = Math.Sqrt(one.X * one.X + one.Z * one.Z) / -one.Y;
                    least = Math.Min(least, lean);
                    greatest = Math.Max(greatest, lean);
                }

                WetField.Release();
                RainDirections.Release();
                Goes(steady);
                See(0);
                for (int n = 0; n < 1600; n++)
                    Step(0.25f, 600f);
                Say("wind " + N(wind) + " m/s: the mean of the gusty fall leans " + N(least, "0.000") + " to " + N(greatest, "0.000") + " across for one down over the minute; the field takes " + N(WetField.Bytes / 1048576.0, "0.0") + " MB for " + WetField.Count + " grids");

                for (int view = 0; view < StandViews.Length; view++)
                {
                    if (StandViews[view].Dry)
                    {
                        // Dry means dry: the same picture as with nothing fallen.
                        foreach (bool old in new[] { true, false })
                        {
                            byte[][] wet = Shot(view, old);
                            int worst = 0;
                            long count = 0, all = 0;
                            for (int n = 0; n < wide * high; n++)
                            {
                                if (wet[2][n * 4 + 3] == 0)
                                    continue;
                                all++;
                                int gloss = wet[1][n * 4 + 3] - 77;     // (0.3 of 255)
                                worst = Math.Max(worst, gloss);
                                count += gloss > 2 ? 1 : 0;
                            }
                            string said = "  " + StandViews[view].Name + (old ? ", before" : ", now") + ": " + N(100.0 * count / Math.Max(all, 1), "0.000") + "% of it shows any wet, the wettest " + N(worst / 178.0, "0.00");
                            if (old) Say(said); else Judge(count * 1000 <= all || wind > 5f && StandViews[view].Name != "shut room", said.Trim());
                            WetSave(folder, "stand-" + N(wind) + "-" + StandViews[view].Name.Replace(' ', '-') + (old ? "-before" : "-now"), wet, wide, high);
                        }
                        continue;
                    }

                    var results = new string[2];
                    var each = new double[2];
                    byte[][] beforeThen = null, beforeNow = null, firstThen = null, firstNow = null;
                    double[] sum = new double[2], most = new double[2], much = new double[2], drift = new double[2];
                    long[] pairs = new long[2];
                    bool films = !string.IsNullOrEmpty(folder) && (wind == 12f || wind == 5f && view == 0);
                    using (StandFilm film = films ? new StandFilm(Path.Combine(folder, "stand-" + N(wind) + "-" + StandViews[view].Name.Replace(' ', '-') + ".mp4"), wide, high) : null)
                        for (int n = 0; n < Pictures; n++)
                        {
                            Goes(means[n]);
                            byte[][] was = Shot(view, true);
                            Goes(steady);
                            Step(Every, 600f);
                            byte[][] its = Shot(view, false);
                            if (n > 0)
                            {
                                Apart(beforeThen, was, ref sum[0], ref most[0], ref much[0], ref pairs[0]);
                                Apart(beforeNow, its, ref sum[1], ref most[1], ref much[1], ref pairs[1]);
                            }
                            else
                            {
                                firstThen = was;
                                firstNow = its;
                            }
                            film?.Add(was, its);
                            if (n == 0 || n == Pictures / 2 || n == Pictures - 1)
                            {
                                WetSave(folder, "stand-" + N(wind) + "-" + StandViews[view].Name.Replace(' ', '-') + "-" + n / 5 + "s-before", was, wide, high);
                                WetSave(folder, "stand-" + N(wind) + "-" + StandViews[view].Name.Replace(' ', '-') + "-" + n / 5 + "s-now", its, wide, high);
                            }
                            beforeThen = was;
                            beforeNow = its;
                        }
                    double none = 0.0;
                    long one1 = 0;
                    var gone = new double[2];
                    Apart(firstThen, beforeThen, ref none, ref none, ref gone[0], ref one1);
                    Apart(firstNow, beforeNow, ref none, ref none, ref gone[1], ref one1);
                    for (int k = 0; k < 2; k++)
                        Say("  " + StandViews[view].Name.PadRight(16) + (k == 0 ? "before: " : "now:    ") + "from one picture to the next (a fifth of a second) " + N(1e5 * sum[k] / pairs[k], "0.00") + " hundred-thousandths of the gloss on average, " + N(1e5 * most[k], "0.00")
                            + " at the most; " + N(much[k] / pairs[k], "0.0000") + "% of the pixels by over a twentieth; from the first second to the last " + N(gone[k], "0.00") + "% of them");
                    totals[0] += sum[0] / pairs[0];
                    totals[1] += sum[1] / pairs[1];
                    Judge(sum[1] / pairs[1] < 3e-4 && gone[1] < 0.1, "wind " + N(wind) + ", " + StandViews[view].Name + ": it stands still");
                }
            }
            bool cost = only == "standcost";
            if (!cost)
                Say("all together, picture to picture: " + N(1e5 * totals[0], "0.00") + " before" + (hasThen ? " (the overlay given)" : " (this overlay without the field)") + ", " + N(1e5 * totals[1], "0.00") + " now");
            if (only.Length > 5 && !cost)
                return;

            // The wind goes round by a right angle, all at once, which it never does: how long the wet takes after it.
            Vector3 one_ = StandWind * 8f - up * 8f, other = Vector3.Cross(StandWind, up) * 8f - up * 8f;
            foreach (int view in cost ? new int[0] : new[] { 0, 2 })
            {
                WetField.Release();
                RainDirections.Release();
                Goes(other);
                See(view);
                for (int n = 0; n < 1600; n++) Step(0.25f, 600f);
                byte[][] last = Shot(view, false);
                WetField.Release();
                RainDirections.Release();
                Goes(one_);
                for (int n = 0; n < 1600; n++) Step(0.25f, 600f);
                byte[][] first = Shot(view, false);
                Goes(other);
                string said = "";
                byte[][] before = first;
                double worst = 0.0, none = 0.0, sum = 0.0;
                long pairs = 0;
                for (int n = 1; n <= 480; n++)
                {
                    Step(0.5f, 600f);
                    Step(0.5f, 600f);
                    byte[][] its = Shot(view, false);
                    Apart(before, its, ref sum, ref worst, ref none, ref pairs);
                    before = its;
                    if (n != 5 && n != 15 && n != 45 && n != 90 && n != 180 && n != 300 && n != 480)
                        continue;
                    double wets = 0.0, dries = 0.0, wetsAll = 0.0, driesAll = 0.0;
                    for (int k = 3; k < its[1].Length; k += 4)
                    {
                        int whole = last[1][k] - first[1][k], so = its[1][k] - first[1][k];
                        if (whole > 25) { wets += so; wetsAll += whole; }
                        if (whole < -25) { dries += so; driesAll += whole; }
                    }
                    said += (said.Length > 0 ? "; " : "") + n + " s: " + N(100.0 * wets / Math.Max(wetsAll, 1.0), "0") + "% and " + N(100.0 * dries / Math.Min(driesAll, -1.0), "0") + "%";
                    if (n == 45 || n == 180)
                        WetSave(folder, "round-" + StandViews[view].Name.Replace(' ', '-') + "-" + n + "s", its, wide, high);
                }
                WetSave(folder, "round-" + StandViews[view].Name.Replace(' ', '-') + "-first", first, wide, high);
                WetSave(folder, "round-" + StandViews[view].Name.Replace(' ', '-') + "-last", last, wide, high);
                Say("the wind gone round by a right angle at once, " + StandViews[view].Name + ": so far has what gets wet and what dries gone over after " + said + "; the most in one second " + N(100.0 * worst, "0.00") + "% of the gloss");
            }

            Goes(one_);
            if (cost)
                for (int n = 0; n < 200; n++) Step(0.25f, 600f);
            else
                StandBox(scene, home, Step, () => Shot(2, false), () => Shot(2, true), folder, wide, high);

            // What it costs the card: a round spread over a second, at 90 frames of it.
            using (var whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var before = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var after = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            {
                DeviceContext context = device.ImmediateContext;
                FallShadow.Send(device, context, state);
                var took = new List<double>();
                double most = 0.0;
                for (int go = 0; go < 360; go++)
                {
                    context.Begin(whole);
                    context.End(before);
                    long at = Stopwatch.GetTimestamp();
                    WetField.Step(device, state, state.Count, 1f / 90f, true, 600f);
                    most = Math.Max(most, (Stopwatch.GetTimestamp() - at) * 1000.0 / Stopwatch.Frequency);
                    context.End(after);
                    context.End(whole);
                    context.Flush();
                    QueryDataTimestampDisjoint clock;
                    long from, to;
                    while (!context.GetData(whole, AsynchronousFlags.None, out clock) || !context.GetData(before, AsynchronousFlags.None, out from) || !context.GetData(after, AsynchronousFlags.None, out to))
                        System.Threading.Thread.Sleep(0);
                    if (!clock.Disjoint)
                        took.Add((to - from) * 1000.0 / clock.Frequency);
                }
                double sum = 0.0;
                foreach (double one in took) sum += one;
                took.Sort();
                Say("keeping it: " + N(sum / took.Count, "0.0000") + " ms of the card a frame on average at 90 a second, the middle one " + N(took[took.Count / 2], "0.0000") + ", the longest " + N(took[took.Count - 1], "0.0000") + "; " + N(WetField.Bytes / 1048576.0, "0.0") + " MB");
            }
        }

        // A block put up past the grid's old box: the box grows, and all that is known of the grid lies elsewhere. And a grid that there is no room for.
        private static void StandBox(WetScene scene, Made home, Action<float, float> step, Func<byte[][]> shot, Func<byte[][]> old, string folder, int wide, int high)
        {
            FallShadow.State state = scene.State;
            FallShadow.Blocks packed = scene.Packed;
            FallShadow.Grid was = state.Grids[0];
            for (int n = 0; n < 1600; n++) step(0.25f, 600f);
            byte[][] before = shot(), whole;
            var larger = new Made { Name = home.Name, World = home.World, Size = home.Size, Min = home.Min - 1, Dims = home.Dims + 2, Goes = home.Goes, AtX = packed.X, Cells = new ulong[2 * (home.Dims.X + 2) * (home.Dims.Y + 2) * (home.Dims.Z + 2)] };
            for (int z = 0; z < home.Dims.Z; z++)
                for (int y = 0; y < home.Dims.Y; y++)
                    Array.Copy(home.Cells, 2 * home.Dims.X * (y + home.Dims.Y * z), larger.Cells, 2 * (1 + larger.Dims.X * (y + 1 + larger.Dims.Y * (z + 1))), 2 * home.Dims.X);
            var both = new FallShadow.Blocks { X = packed.X + larger.Dims.X, Y = Math.Max(packed.Y, larger.Dims.Y), Z = Math.Max(packed.Z, larger.Dims.Z) };
            both.Cells = new ulong[2 * both.X * both.Y * both.Z];
            for (int z = 0; z < packed.Z; z++)
                for (int y = 0; y < packed.Y; y++)
                    Array.Copy(packed.Cells, 2 * packed.X * (y + packed.Y * z), both.Cells, 2 * both.X * (y + both.Y * z), 2 * packed.X);
            for (int z = 0; z < larger.Dims.Z; z++)
                for (int y = 0; y < larger.Dims.Y; y++)
                    Array.Copy(larger.Cells, 2 * larger.Dims.X * (y + larger.Dims.Y * z), both.Cells, 2 * (larger.AtX + both.X * (y + both.Y * z)), 2 * larger.Dims.X);
            state.Blocks = both;
            state.Grids[0].Min = larger.Min;
            state.Grids[0].Dims = larger.Dims;
            state.Grids[0].AtX = larger.AtX;
            state.Grids[0].Occupied = OccupiedOf(larger);
            step(0.011f, 600f);
            double differ = 0.0, most = 0.0, much = 0.0;
            StandApart(before, whole = shot(), wide, high, ref differ, ref most, ref much);
            WetSave(folder, "box-before", before, wide, high);
            WetSave(folder, "box-next", whole, wide, high);
            Judge(much < 0.01, "a block put up past the old box: the same picture in the very next frame, but for " + N(much, "0.000") + "% of it, and " + N(1e5 * most, "0.00") + " hundred-thousandths of the gloss");
            state.Blocks = packed;
            state.Grids[0] = was;
            WetField.Release();
            int each = WetField.Each;
            WetField.Each = 1000;
            for (int n = 0; n < 8; n++) step(0.5f, 600f);
            much = most = 0.0;
            StandApart(old(), shot(), wide, high, ref differ, ref most, ref much);
            WetField.Each = each;
            Judge(WetField.Count == 0 && most == 0.0, "with no room for any of it the surfaces ask the maps, to the last bit as before");
            WetField.Release();
            for (int n = 0; n < 3; n++) step(1f / 90f, 0f);
            much = most = 0.0;
            StandApart(old(), shot(), wide, high, ref differ, ref most, ref much);
            Judge(WetField.Count > 0 && most == 0.0, "nor is anything shown of a grid that has just come");
            int took = 3;
            for (; took < 900 && StandSame(old(), shot()); took++) step(1f / 90f, 0f);
            Judge(took < 200, "it has its own after " + took + " frames, " + N(took / 90.0, "0.0") + " s");
            for (int n = 0; n < 1600; n++) step(0.25f, 600f);
        }

        private static bool StandSame(byte[][] a, byte[][] b)
        {
            for (int n = 0; n < a[1].Length; n++)
                if (a[1][n] != b[1][n])
                    return false;
            return true;
        }

        // Before and now, side by side, by ffmpeg if there is one on the path.
        private sealed class StandFilm : IDisposable
        {
            private readonly Process _runs;
            private readonly int _wide, _high;
            public StandFilm(string file, int wide, int high)
            {
                _wide = wide;
                _high = high;
                try
                {
                    _runs = Process.Start(new ProcessStartInfo("ffmpeg", "-y -loglevel error -f rawvideo -pix_fmt bgra -s " + 2 * wide + "x" + high + " -r 30 -i - -vf scale=1920:-2 -c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p \"" + file + "\"") { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true });
                }
                catch (Exception) { _runs = null; }
            }
            public void Add(byte[][] was, byte[][] its)
            {
                if (_runs == null)
                    return;
                byte[] a = WetShown(was, _wide, _high), b = WetShown(its, _wide, _high);
                Stream into = _runs.StandardInput.BaseStream;
                for (int y = 0; y < _high; y++)
                {
                    into.Write(a, y * _wide * 4, _wide * 4);
                    into.Write(b, y * _wide * 4, _wide * 4);
                }
            }
            public void Dispose()
            {
                if (_runs == null)
                    return;
                _runs.StandardInput.Close();
                _runs.WaitForExit(60000);
                _runs.Dispose();
            }
        }
    }
}
