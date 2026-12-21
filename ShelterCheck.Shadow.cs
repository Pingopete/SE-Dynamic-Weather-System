using System;
using System.Collections.Generic;
using System.Diagnostics;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The one shared shadow of what falls (FallShadow.cs), held against the plain truth: the same questions put to the shader, as the sky and the surfaces
    // put them, and to the processor. On made-up grids (places in the air, and places on their faces), and on a made-up country of hills, a cave and an arch.
    internal static unsafe partial class ShelterCheck
    {
        private static FallShadow.State StateOf(Made[] grids, FallShadow.Blocks blocks, Vector3D camera, Vector3 falls)
        {
            var state = new FallShadow.State { Camera = camera, CameraThen = camera, Blocks = grids.Length > 0 ? blocks : null, Count = grids.Length, Keeps = 1f };
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = falls;
            for (int n = 0; n < grids.Length; n++)
                state.Grids[n] = new FallShadow.Grid { Id = 100 + n, WorldInv = MatrixD.Invert(grids[n].World), Size = grids[n].Size, Min = grids[n].Min, Dims = grids[n].Dims, AtX = grids[n].AtX, Velocity = grids[n].Goes, Slowly = grids[n].Goes, Stands = 1f };
            return state;
        }

        private static readonly Vector3D BlocksCamera = new Vector3D(-765432.5, 120987.25, 34567.75);
        private static readonly Vector3 BlocksFalls = new Vector3(3.5f, -8f, 1.2f);       // (the rain of a fresh wind; up is the world's here)

        private static Made[] MadeGrids(out FallShadow.Blocks blocks)
        {
            Vector3D camera = BlocksCamera;

            // A hall with a roof of thin panels, open along one side.
            Made hall = New("hall", camera + new Vector3D(0, -2, 0), new Vector3(0.4f, 0f, 0f), 2.5, new Vector3I(16, 8, 16), Vector3.Zero);
            hall.Fill(new Vector3I(2, 0, 2), new Vector3I(13, 0, 13));
            hall.Fill(new Vector3I(2, 4, 2), new Vector3I(13, 4, 13), TopLayer());
            hall.Fill(new Vector3I(2, 1, 2), new Vector3I(2, 4, 13));
            hall.Fill(new Vector3I(2, 1, 2), new Vector3I(13, 4, 2));
            // A bridge sixty metres up.
            Made bridge = New("bridge", camera + new Vector3D(-20, 60, 10), new Vector3(1.1f, 0.1f, 0f), 2.5, new Vector3I(40, 3, 6), Vector3.Zero);
            bridge.Fill(new Vector3I(0, 1, 1), new Vector3I(39, 1, 4));
            // A small ship standing, with wings thinner than its cells.
            Made small = New("small ship", camera + new Vector3D(18, 3, -22), new Vector3(2.2f, 0.2f, 0.1f), 0.5, new Vector3I(40, 6, 24), Vector3.Zero);
            small.Fill(new Vector3I(17, 0, 2), new Vector3I(22, 5, 21));
            small.Fill(new Vector3I(0, 3, 8), new Vector3I(39, 3, 14), TopLayer());
            // And a large one going past overhead at a hundred metres a second.
            Made ship = New("ship under way", camera + new Vector3D(10, 22, 30), new Vector3(0.7f, 0f, 0.05f), 2.5, new Vector3I(12, 6, 30), new Vector3(60f, 2f, -80f));
            ship.Fill(new Vector3I(4, 1, 0), new Vector3I(7, 4, 29));
            ship.Fill(new Vector3I(0, 2, 10), new Vector3I(11, 2, 16));
            // A roof of grating 40% solid, and one of girders that cover a sixth, each in the top quarter of its cells, side by side over a yard.
            Made grating = New("grating roof", camera + new Vector3D(-12, 5, -18), new Vector3(0.2f, 0f, 0f), 2.5, new Vector3I(8, 2, 8), Vector3.Zero);
            grating.Fill(new Vector3I(0, 1, 0), new Vector3I(7, 1, 7), TopLayer(), 0.40f);
            Made girders = New("girder roof", camera + new Vector3D(14, 6, 16), new Vector3(-0.3f, 0f, 0f), 2.5, new Vector3I(8, 2, 8), Vector3.Zero);
            girders.Fill(new Vector3I(0, 1, 0), new Vector3I(7, 1, 7), TopLayer(), 1f / 6f);
            var made = new[] { hall, bridge, small, ship, grating, girders };

            int wide = 0, high = 1, deep = 1;
            foreach (Made one in made)
            {
                one.AtX = wide;
                wide += one.Dims.X;
                high = Math.Max(high, one.Dims.Y);
                deep = Math.Max(deep, one.Dims.Z);
            }

            blocks = new FallShadow.Blocks { Cells = new ulong[2 * wide * high * deep], X = wide, Y = high, Z = deep };
            foreach (Made one in made)
                for (int z = 0; z < one.Dims.Z; z++)
                    for (int y = 0; y < one.Dims.Y; y++)
                        Array.Copy(one.Cells, 2 * one.Dims.X * (y + one.Dims.Y * z), blocks.Cells, 2 * (one.AtX + wide * (y + high * z)), 2 * one.Dims.X);
            return made;
        }

        private static void Blocks(bool hardware)
        {
            Say("The blocks over a drop (FallShadow), as the shader finds them and as the processor does, against the plain truth:");
            Vector3D camera = BlocksCamera;
            Vector3 falls = BlocksFalls;
            Made[] made = MadeGrids(out FallShadow.Blocks blocks);
            var random = new Random(11);
            var places = new Vector4[2 * 65536];
            int count = places.Length / 2;
            for (int n = 0; n < count; n++)
                places[2 * n] = new Vector4((float)(random.NextDouble() * 100.0 - 50.0), (float)(random.NextDouble() * 60.0 - 8.0), (float)(random.NextDouble() * 100.0 - 50.0), 0f);

            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                // Each by itself, and then all of them at once. (There is room for six grids at most.)
                for (int pass = 0; pass <= made.Length; pass++)
                {
                    Made[] now = pass < made.Length ? new[] { made[pass] } : made;
                    FallShadow.State state = StateOf(now, blocks, camera, falls);
                    Vector4[] says = Put(device, state, places, 1, out _);
                    FallShadow.Asker ask = FallShadow.Ask(state, MatrixD.CreateTranslation(camera), FallShadow.Falling);

                    int dry = 0, wrong = 0, far = 0, under = 0, apart = 0;
                    double kept = 0.0, said = 0.0;
                    string first = null;
                    for (int n = 0; n < count; n++)
                    {
                        var at = new Vector3(places[2 * n].X, places[2 * n].Y, places[2 * n].Z);
                        var place = (Vector3D)at;
                        double truth = KeptOff(now, camera, place, falls), shader = 1.0 - says[n].X;
                        if (Math.Abs(1.0 - ask.Reaches(at) - shader) > 0.02)
                            apart++;
                        dry += truth > 0.99 ? 1 : 0;
                        if (truth > 0.01 && truth < 0.99)
                        {
                            under++;
                            kept += truth;
                            said += shader;
                        }

                        if (Math.Abs(truth - shader) < 0.02)
                            continue;
                        wrong++;

                        // (At the very edge of a part the steps of the plain way can go past a corner of it: is it otherwise a hand's breadth to one side?)
                        bool edge = false;
                        for (int k = 0; k < 6 && !edge; k++)
                            edge = Math.Abs(KeptOff(now, camera, place + new Vector3D(k == 0 ? 0.05 : k == 1 ? -0.05 : 0, k == 2 ? 0.05 : k == 3 ? -0.05 : 0, k == 4 ? 0.05 : k == 5 ? -0.05 : 0), falls) - truth) > 0.02;
                        if (!edge)
                        {
                            far++;
                            first = first ?? "at " + place + " " + N(truth) + " against " + N(shader);
                        }
                    }

                    string name = pass < made.Length ? made[pass].Name : "all " + made.Length + " together";
                    Judge(wrong < count / 200 && far == 0 && dry + under > 50, name + ": of " + count + " drops " + N(100.0 * dry / count, "0.0") + "% are kept off wholly, " + N(100.0 * under / count, "0.0") + "% in part, "
                        + N(100.0 * wrong / count, "0.000") + "% said otherwise, " + far + " of them not at an edge" + (first != null ? " (" + first + ")" : ""));
                    if (under > 50)
                        Say("         under open work there " + N(100.0 * (1.0 - kept / under), "0") + "% of the rain gets by (the shader: " + N(100.0 * (1.0 - said / under), "0") + "%)");
                    if (apart > count / 5000)
                        Judge(false, name + ": the processor says otherwise than the shader of " + apart + " of them");
                }

                Faces(device, made, blocks);

                // What a question costs: all of them, a good many drops, over and over.
                FallShadow.State whole = StateOf(made, blocks, camera, falls);
                int rounds = hardware ? 4000 : 60;
                Put(device, StateOf(new Made[0], blocks, camera, falls), places, rounds, out double none);
                Put(device, whole, places, rounds, out double took);
                Say("         a question of a drop with " + made.Length + " grids near: " + N((took - none) * 1e6 / rounds / count, "0.00") + " ns on " + (hardware ? "the graphics card" : "the processor standing in for the card")
                    + ", so " + N((took - none) / rounds * 100000.0 / count, "0.0000") + " ms for 100,000 drops (" + N(took, "0.0") + " ms for " + rounds + " rounds of " + count + ", " + N(none, "0.0") + " ms with no grid near)");
                FallShadow.Asker all = FallShadow.Ask(whole, MatrixD.CreateTranslation(camera), FallShadow.Falling);
                double least = double.MaxValue, sum = 0.0;
                for (int go = 0; go < 5; go++)
                {
                    long began = Stopwatch.GetTimestamp();
                    for (int n = 0; n < count; n++)
                        sum += all.Reaches(new Vector3(places[2 * n].X, places[2 * n].Y, places[2 * n].Z));
                    least = Math.Min(least, (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency);
                }

                long ready = Stopwatch.GetTimestamp();
                for (int n = 0; n < 1000; n++)
                    sum += FallShadow.Ask(whole, MatrixD.CreateTranslation(camera), FallShadow.Falling).Any ? 1 : 0;
                double prepare = (Stopwatch.GetTimestamp() - ready) * 1000.0 / Stopwatch.Frequency;
                Judge(least / count * 1e6 < 5000.0 && sum > 0.0, "the processor answers a question with " + made.Length + " grids near in " + N(least / count * 1e6, "0") + " ns, so 1,000 of them in " + N(least / count * 1000.0, "0.00")
                    + " ms, and gets ready to ask in " + N(prepare, "0.0") + " thousandths of a millisecond");
            }
        }

        // Places on faces: of every made-up grid, on the sides of its solid parts that have an open one before them; the face anywhere within its part, as the face of a model is.
        private static void Faces(Device device, Made[] made, FallShadow.Blocks blocks)
        {
            Vector3D camera = BlocksCamera;
            Vector3 falls = BlocksFalls;
            var random = new Random(5);
            var places = new List<Vector4>();
            var of = new List<int>();
            var starts = new List<Vector3D>();
            while (of.Count < 16384)
            {
                int which = random.Next(made.Length);
                Made one = made[which];
                int x = random.Next(one.Dims.X * 4), y = random.Next(one.Dims.Y * 4), z = random.Next(one.Dims.Z * 4), side = random.Next(6);
                var middle = new Vector3D(x + 0.5, y + 0.5, z + 0.5) / 4.0;
                if (one.Level(middle, out _) == 0)
                    continue;
                var way = new Vector3D(side == 0 ? 1 : side == 1 ? -1 : 0, side == 2 ? 1 : side == 3 ? -1 : 0, side == 4 ? 1 : side == 5 ? -1 : 0);
                if (one.Level(middle + way * 0.25, out _) != 0)
                    continue;
                var along = new Vector3D(way.X != 0 ? 0 : random.NextDouble() - 0.5, way.Y != 0 ? 0 : random.NextDouble() - 0.5, way.Z != 0 ? 0 : random.NextDouble() - 0.5) * 0.24;
                Vector3D cell = middle + along + way * (random.NextDouble() * 0.25 - 0.125);        // (on the face of its part or sunk in it)
                Vector3D world = Vector3D.Transform((cell - 0.5 + (Vector3D)one.Min) * one.Size, one.World) - camera, normal = Vector3D.TransformNormal(way, one.World);
                // (Some of these grids stand in one another, which those of a world do not: no place that is inside a solid part of another one, or right before it.)
                bool within = false;
                for (int other = 0; other < made.Length * 4 && !within; other++)
                    within = other / 4 != which && made[other / 4].Level(Vector3D.Transform(camera + world + normal * (other % 4 * 0.25), MatrixD.Invert(made[other / 4].World)) / made[other / 4].Size + 0.5 - (Vector3D)made[other / 4].Min, out _) != 0;
                if (within)
                    continue;
                places.Add(new Vector4((Vector3)world, 0f));
                places.Add(new Vector4((Vector3)normal, 0f));
                of.Add(which);
                starts.Add(Vector3D.Transform((middle + along + way * 0.16 - 0.5 + (Vector3D)one.Min) * one.Size, one.World) - camera);     // (just outside the part the face is in: the plain way begins there)
            }

            FallShadow.State state = StateOf(made, blocks, camera, falls);
            Vector4[] says = Put(device, state, places.ToArray(), 1, out _);
            int wrong = 0, far = 0, apart = 0, open = 0, turned = 0, own = 0, softer = 0, quite = 0;
            string first = null;
            for (int n = 0; n < of.Count; n++)
            {
                Made one = made[of[n]];
                var at = new Vector3(places[2 * n].X, places[2 * n].Y, places[2 * n].Z);
                var normal = new Vector3(places[2 * n + 1].X, places[2 * n + 1].Y, places[2 * n + 1].Z);
                double facing = MathHelper.Clamp(-10.0 * Vector3D.Dot((Vector3D)normal, (Vector3D)Vector3.Normalize(falls - one.Goes)), 0.0, 1.0);
                double truth = facing <= 0.0 ? 0.0 : (1.0 - KeptOff(made, camera, starts[n], falls)) * facing;
                turned += facing <= 0.0 ? 1 : 0;
                open += truth > 0.5 ? 1 : 0;
                softer += Math.Abs(says[n].Z - says[n].Y) > 0.02 ? 1 : 0;
                quite += Math.Abs(says[n].Z - says[n].Y) > 0.6 ? 1 : 0;

                // In the grid's own metres, with the grid said to be where it was a hundredth of a second ago: its own blocks answer the same (others near by a ship at a hundred metres a second can not).
                MatrixD then = one.World;
                then.Translation -= (Vector3D)one.Goes * 0.01;
                FallShadow.Asker its = n < 4096 ? FallShadow.Ask(StateOf(new[] { one }, blocks, camera, falls), then, FallShadow.Falling, 100) : null;
                if (its != null)
                {
                    MatrixD inverse = MatrixD.Invert(one.World);
                    float alone = its.Reaches((Vector3)Vector3D.Transform(camera + (Vector3D)at, inverse), (Vector3)Vector3D.TransformNormal((Vector3D)normal, inverse));
                    double should = facing <= 0.0 ? 0.0 : (1.0 - KeptOff(new[] { one }, camera, starts[n], falls)) * facing;
                    own += Math.Abs(alone - should) > 0.05 ? 1 : 0;
                }

                if (Math.Abs(FallShadow.Ask(state, MatrixD.CreateTranslation(camera), FallShadow.Falling).Reaches(at, normal) - says[n].Y) > 0.02)
                    apart++;
                if (Math.Abs(truth - says[n].Y) < 0.05)
                    continue;
                wrong++;
                bool edge = false;
                double reach = one.Size * 0.12;
                for (int k = 0; k < 6 && !edge; k++)
                    edge = Math.Abs(1.0 - KeptOff(made, camera, starts[n] + new Vector3D(k == 0 ? reach : k == 1 ? -reach : 0, k == 2 ? reach : k == 3 ? -reach : 0, k == 4 ? reach : k == 5 ? -reach : 0), falls) - (facing > 0.0 ? truth / facing : 0.0)) > 0.02;
                if (edge)
                    continue;
                far++;
                first = first ?? one.Name + " at " + at + " out " + normal + ": " + N(truth) + " against " + N(says[n].Y);
            }

            Judge(wrong < of.Count / 20 && far < of.Count / 1000, "places on faces: of " + of.Count + " " + N(100.0 * open / of.Count, "0") + "% get the rain, " + N(100.0 * turned / of.Count, "0") + "% are turned away from it; " + N(100.0 * wrong / of.Count, "0.00")
                + "% said otherwise, " + far + " of them not at an edge" + (first != null ? " (" + first + ")" : ""));
            Judge(softer > 50 && quite < of.Count / 100, "asked with a soft edge " + N(100.0 * softer / of.Count, "0.0") + "% of them get another share, and " + N(100.0 * quite / of.Count, "0.00") + "% quite another");
            Judge(apart <= of.Count / 1000, "and the processor says the same as the shader of all but " + apart);
            Judge(own <= 4096 / 20, "asked in a grid's own metres, with the grid a hundredth of a second further on than it is said to be, all but " + own + " of 4096 are right (at edges)");
        }

        // How the ways of falling are kept, and that nothing handed over means that everything reaches everywhere.
        private static void Ways()
        {
            Say("The ways of falling:");
            bool known = false;
            var gust = new Vector3(9f, 0f, -8f);
            Vector3 mean = FallShadow.Eased(Vector3.Zero, new Vector3(3f, 0f, -8f), 0f, false, ref known);
            bool waits = !known && mean.X == 3f;
            mean = FallShadow.Eased(mean, new Vector3(3f, 1f, -8f), 0.016f, true, ref known);
            bool begins = known && mean.Y == 1f;
            for (int n = 0; n < 120; n++)
                mean = FallShadow.Eased(mean, gust, 1f / 60f, true, ref known);
            float afterGust = mean.X;
            for (int n = 0; n < 100; n++)
                mean = FallShadow.Eased(mean, Vector3.Zero, 1f, false, ref known);
            Judge(waits && begins && afterGust < 3.4f && mean.X == afterGust, "the slow mean begins as the fall does, goes " + N((afterGust - 3f) / 6f * 100f, "0") + "% of the way over in a gust of two seconds, and stands still when nothing falls");
            FallShadow.Asker none = FallShadow.Ask(new FallShadow.State(), MatrixD.Identity, FallShadow.Lasting);
            Judge(!none.Any && none.Reaches(Vector3.Zero) == 1f, "with nothing known everything reaches everywhere");
        }

        // The test controls of the drops (Auto, Rain round you, Drops in the air) against every weather there is.
        private static void ByHand()
        {
            Say("The drops set by hand, whatever the weather does:");
            int type = WeatherState.Type;
            float intensity = WeatherState.Intensity, pressure = WeatherState.AirPressure;
            try
            {
                WeatherState.Up = Vector3.Up;
                WeatherState.East = Vector3.Right;
                WeatherState.North = Vector3.Forward;
                WeatherState.WindDirection = Vector3.Right;
                WeatherState.WindSpeedNow = 4f;
                WeatherState.AirPressure = 1f;
                float full = WeatherState.RainStreaks, fast = 0f;
                var wrong = new List<string>();
                int asked = 0;
                foreach (Material falls in Materials.All)
                    foreach (float around in new[] { 0f, 1f })
                    {
                        WeatherState.Type = falls.Number;
                        WeatherState.Intensity = around;
                        string at = falls.Key + (around > 0f ? " falling hard" : ", none falling") + ": ";
                        foreach (Vector2 set in new[] { new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, 1f), new Vector2(1f, 2f), new Vector2(1f, 0f) })
                        {
                            WeatherState.DropsAuto = false;
                            WeatherState.DropsHand = set.X;
                            WeatherState.DropsAmount = set.Y;
                            Resolved.Fresh();
                            WeatherState.GroundFlow = WeatherState.FlowOf(falls);
                            float[] got = Sky.FallsWith(around);
                            float should = full * set.X * set.Y;
                            fast = fast == 0f ? got[4] : fast;
                            asked++;
                            if (Math.Abs(got[0] - should) > 0.01f * full || got[2] != 0f || got[3] != (should > 0f ? 1f : 0f) || should > 0f && (got[1] != 0f || Math.Abs(got[4] - fast) > 0.05f))
                                wrong.Add(at + "set to " + N(set.X) + " x " + N(set.Y) + " it comes to " + N(got[0] / full) + " of the heaviest, " + N(got[1]) + " of it snow, at " + N(got[4]) + " m/s" + (got[2] != 0f ? ", and goes by the weather" : "") + (got[3] != 0f ? "" : ", and nothing is found out about what keeps it off"));
                        }

                        // (And back to the weather.)
                        WeatherState.DropsAuto = true;
                        WeatherState.DropsHand = WeatherState.DropsAmount = 1f;
                        Resolved.Fresh();
                        float[] back = Sky.FallsWith(around);
                        asked++;
                        bool any = around > 0f && falls.SeenFalling;
                        if (back[0] > 0.01f != any || any && back[2] != 1f || any && Math.Abs(back[1] - falls.Flakes) > 0.01f)
                            wrong.Add(at + "back on Auto " + N(back[0]) + " falls, " + N(back[1]) + " of it snow");
                    }

                Judge(wrong.Count == 0 && fast > 3f, "of " + asked + " settings under rain, snow and dust, falling hard or not at all, " + (asked - wrong.Count) + " give what was set (rain, at " + N(fast) + " m/s), and Auto what the weather has"
                    + (wrong.Count > 0 ? "; wrong: " + string.Join("; ", wrong) : ""));
            }
            finally
            {
                WeatherState.Type = type;
                WeatherState.Intensity = intensity;
                WeatherState.AirPressure = pressure;
                WeatherState.DropsAuto = true;
                WeatherState.DropsHand = WeatherState.DropsAmount = 1f;
                Resolved.Fresh();
                Sky.FallsWith(0f);
            }
        }

        // ---- a country, by the fine map and the coarse one ------------------------------------------------------------

        private static double Hills(double e, double n, double u)
        {
            double solid = 4.0 * Math.Sin(e * 0.03) * Math.Cos(n * 0.025) - u;
            solid = Math.Max(solid, Ball(e, n, u, -130, 60, -20, 75));                                           // a hill fifty-five metres high, with
            solid = Math.Min(solid, -Ball(e, n, u, -130, 60, 5, 34));                                            // a great cave in it
            solid = Math.Max(solid, Box(e, n, u, 60, 140, -40, 40, 25, 40));                                     // an arch of rock twenty-five metres up,
            solid = Math.Max(solid, Box(e, n, u, 60, 75, -40, -25, -8, 40));                                     // on two pillars
            solid = Math.Max(solid, Box(e, n, u, 125, 140, 25, 40, -8, 40));
            return solid;
        }

        private static void Country(bool hardware)
        {
            Say("A whole country of ground (a hill with a great cave, an arch of rock), by the fine map and the coarse one:");
            var random = new Random(3);
            var middle = new Vector3D(-402134.5, 61200.25, 190877.75);
            Vector3 up = Vector3.Normalize(new Vector3(0.3f, 0.8f, -0.2f)), east = Vector3.Normalize(Vector3.Cross(up, new Vector3(0.3f, 0.2f, 0.9f))), north = Vector3.Cross(up, east);
            MatrixD into = MatrixD.Invert(MatrixD.CreateFromYawPitchRoll(0.7, 0.2, 1.1));
            into.Translation = new Vector3D(2048) - Vector3D.TransformNormal(middle, into);
            var planet = new MadeUp(Hills, into, Vector3I.Zero, new Vector3I(4096), middle, east, north, up);
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                foreach (Vector2 lean in new[] { new Vector2(0.35f, 0.1f), new Vector2(3.8f, -1.0f) })
                {
                    var camera = middle + (Vector3D)up * 8.0;
                    var state = new FallShadow.State { Camera = camera, CameraThen = camera };
                    var maker = new RainTopsMaker();
                    string cost = "";
                    for (int m = 0; m < 2; m++)
                    {
                        RainTopsMaker.Scale scale = m == 0 ? RainTopsMaker.Fine : RainTopsMaker.Coarse;
                        var high = new float[RainTops.Side * RainTops.Side];
                        Vector3D at = camera - (Vector3D)east * 5.0;
                        int firstX = (int)Math.Floor(5.0 / scale.Place) - RainTops.Side / 2, firstY = -RainTops.Side / 2, goes = 0, reads = planet.Reads;
                        while (!maker.Make(scale, new RainGround[] { planet }, at, east, north, up, lean, firstX, firstY, 0f, 0.005, high) && goes++ < 5000) { }
                        long began = Stopwatch.GetTimestamp();
                        maker.Make(scale, new RainGround[] { planet }, at, east, north, up, lean, firstX, firstY, 0f, 0.005, high);
                        cost += (m == 0 ? "the fine map " : ", the coarse one ") + (planet.Reads - reads) + " pieces read in " + (goes + 1) + " goes, made again in " + N((Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency, "0.0") + " ms";
                        state.Grounds[m] = new FallShadow.Ground { High = high, Place = scale.Place, At = at, East = east, North = north, Up = up, Lean = lean, FirstX = firstX, FirstY = firstY };
                    }

                    Vector3 falls = (east * lean.X + north * lean.Y - up) * 8f;
                    for (int way = 0; way < FallShadow.Ways; way++)
                        state.Goes[way] = falls;

                    // Places in the air out to two hundred metres, and on the ground itself.
                    const int count = 32768;
                    var places = new Vector4[2 * count];
                    var on = new bool[count];
                    for (int n = 0; n < count;)
                    {
                        double e = random.NextDouble() * 400.0 - 200.0, o = random.NextDouble() * 400.0 - 200.0, u = random.NextDouble() * 70.0 - 10.0;
                        if (Math.Abs(e + lean.X * (u - 8.0)) > 230.0 || Math.Abs(o + lean.Y * (u - 8.0)) > 230.0 || Hills(e, o, u) > -0.1)
                            continue;
                        var normal = Vector3.Zero;
                        if ((n & 1) == 1)
                        {
                            // (Down to what is under it, and the way out there.)
                            while (Hills(e, o, u) < 0.0 && u > -20.0)
                                u -= 0.05;
                            const double d = 0.2;
                            var slope = new Vector3D(Hills(e + d, o, u) - Hills(e - d, o, u), Hills(e, o + d, u) - Hills(e, o - d, u), Hills(e, o, u + d) - Hills(e, o, u - d));
                            slope = -Vector3D.Normalize(slope);
                            normal = east * (float)slope.X + north * (float)slope.Y + up * (float)slope.Z;
                            on[n] = true;
                        }

                        places[2 * n] = new Vector4(east * (float)e + north * (float)o + up * (float)(u - 8.0), 0f);
                        places[2 * n + 1] = new Vector4(normal, 0f);
                        n++;
                    }

                    Vector4[] says = Put(device, state, places, 1, out _);
                    FallShadow.Asker ask = FallShadow.Ask(state, MatrixD.CreateTranslation(camera), FallShadow.Falling);
                    var asked = new int[4];
                    var dry = new int[4];
                    var wrong = new int[4];
                    var bad = new int[4];
                    int apart = 0;
                    string first = null;
                    for (int n = 0; n < count; n++)
                    {
                        var at = new Vector3(places[2 * n].X, places[2 * n].Y, places[2 * n].Z);
                        var normal = new Vector3(places[2 * n + 1].X, places[2 * n + 1].Y, places[2 * n + 1].Z);
                        double e = Vector3.Dot(at, east), o = Vector3.Dot(at, north), u = Vector3.Dot(at, up) + 8.0;
                        bool near = Math.Abs(e + lean.X * (u - 8.0)) < 62.0 && Math.Abs(o + lean.Y * (u - 8.0)) < 62.0;
                        int kind = (on[n] ? 2 : 0) + (near ? 0 : 1);
                        float shader = on[n] ? says[n].Y : says[n].X;
                        bool face = !on[n] || Vector3.Dot(normal, falls) < -0.12f * falls.Length();       // (a slope turned from the rain, or all but along it, is not asked after: no flat place is true of it)
                        if (!face)
                            continue;
                        apart += Math.Abs((on[n] ? ask.Reaches(at, normal) : ask.Reaches(at)) - shader) > 0.02f ? 1 : 0;
                        bool kept = Under(e, o, u, lean, on[n] ? normal : Vector3.Zero, east, north, up);
                        asked[kind]++;
                        dry[kind] += kept ? 1 : 0;
                        if (shader < 0.5f == kept)
                            continue;
                        wrong[kind]++;

                        // (At the edge of a dry place? By how fine the map is, and how much lower than it found it the top is taken to be.)
                        double reach = near ? 1.5 : 6.5;
                        bool edge = false;
                        for (int k = 0; k < 27 && !edge; k++)
                            edge = Under(e + (k % 3 - 1) * reach, o + (k / 3 % 3 - 1) * reach, u + (k / 9 - 1) * reach, lean, Vector3.Zero, east, north, up) != kept;
                        if (!edge)
                        {
                            bad[kind]++;
                            first = first ?? (on[n] ? "on the ground " : "") + "at " + N(e) + " east, " + N(o) + " north, " + N(u) + " up: " + (kept ? "dry" : "rain") + " is true";
                        }
                    }

                    string form = "";
                    for (int kind = 0; kind < 4; kind++)
                        form += (kind == 0 ? "" : "; ") + (kind < 2 ? "in the air " : "on the ground ") + ((kind & 1) == 0 ? "near by " : "further off ") + asked[kind] + " asked, " + N(100.0 * dry[kind] / Math.Max(asked[kind], 1), "0") + "% dry, "
                            + N(100.0 * wrong[kind] / Math.Max(asked[kind], 1), "0.0") + "% taken for the other kind, " + bad[kind] + " not at an edge";
                    Judge(bad[0] + bad[2] == 0 && bad[1] + bad[3] < count / 5000 && wrong[0] < asked[0] / 25 && wrong[1] < asked[1] / 8 && wrong[2] < asked[2] / 20 && wrong[3] < asked[3] / 8 && dry[1] > 100,
                        "rain leaning " + N(lean.X) + " east: " + form + (first != null ? " (" + first + ")" : ""));
                    Judge(apart <= count / 5000, "the processor says the same as the shader of all but " + apart);
                    Say("         (" + cost + ")");
                }
            }
        }

        // Whether solid ground stands up the way the rain came. For a place on the ground, from a little way off it.
        private static bool Under(double e, double n, double u, Vector2 lean, Vector3 normal, Vector3 east, Vector3 north, Vector3 up)
        {
            e += Vector3.Dot(normal, east) * 0.6;
            n += Vector3.Dot(normal, north) * 0.6;
            u += Vector3.Dot(normal, up) * 0.6;
            for (double over = 0.0; u + over < 60.0; over += 0.25)
            {
                if (Hills(e - lean.X * over, n - lean.Y * over, u + over) > 0.0)
                    return true;
            }

            return false;
        }

        // ---- asking the shader ----------------------------------------------------------------------------------------

        private const string Question = @"
StructuredBuffer<float4> ShadowAsk : register(t70);
RWStructuredBuffer<float4> ShadowSays : register(u0);
[numthreads(64, 1, 1)]
void CSShadowCheck(uint3 id : SV_DispatchThreadID)
{
    float3 place = ShadowAsk[id.x * 2].xyz, normal = ShadowAsk[id.x * 2 + 1].xyz;
    float4 says = float4(FallReaches(place, FALL_NOW), 0.0, 0.0, 0.0);
    [branch] if (dot(normal, normal) > 0.5)
        says.yz = float2(FallReachesOn(place, normal, FALL_LASTING), FallReachesSoft(place, normal, FALL_LASTING, 0.15));
    ShadowSays[id.x] = says;
}
";

        // Puts the questions (a place and a way out for each, nought for a place in the air) to the shader's text as the sky has it, with a state handed over as the game's would be.
        // `ms`: how long that took, from the first being asked to the last being done.
        private static Vector4[] Put(Device device, FallShadow.State state, Vector4[] places, int rounds, out double ms, string question = Question, int timedPaths = 0, bool mapFaces = false, bool project = false)
        {
            DeviceContext context = device.ImmediateContext;
            string text = Sky.NewText + question;
            string failed = ShaderBin.CompileEach(new[] { new[] { text, "CSShadowCheck", "cs_5_0" } });
            if (failed != null)
                throw new InvalidOperationException(failed);
            int count = places.Length / 2;

            // (The state has maps of the ground for the first way alone here: what is asked of surfaces goes by the second.)
            for (int m = 0; m < 2; m++)
                state.Grounds[FallShadow.Lasting * 2 + m] = state.Grounds[FallShadow.Lasting * 2 + m] ?? state.Grounds[m];
            FallShadow.Release();
            FallShadow.Send(device, context, state);
            if (FallShadow.GridsNow != (state.Blocks == null ? 0 : state.Count) || FallShadow.GroundNow != (state.Grounds[0] != null))
                throw new InvalidOperationException("the shadow was not handed over");
            ComputeShader shader;
            using (ShaderBin.Built code = ShaderBin.Compile(text, "CSShadowCheck", "cs_5_0"))
            {
                using (var read = new ShaderReflection(code.Bytecode))
                {
                    // The numbers are where the shader looks for them.
                    ConstantBuffer constants = read.GetConstantBuffer("FallShadow");
                    foreach (KeyValuePair<string, int> place in FallShadow.Places)
                    {
                        int at = constants.GetVariable(place.Key).Description.StartOffset / 4;
                        if (at != place.Value)
                            throw new InvalidOperationException(place.Key + " is put at " + place.Value + ", and the shader looks for it at " + at);
                    }
                }

                shader = new ComputeShader(device, code.Bytecode);
            }

            Buffer ask, says, back;
            fixed (Vector4* from = places)
                ask = new Buffer(device, (IntPtr)from, new BufferDescription(places.Length * 16, ResourceUsage.Immutable, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
            says = new Buffer(device, new BufferDescription(count * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
            back = new Buffer(device, new BufferDescription(count * 16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0));
            using (var askView = new ShaderResourceView(device, ask))
            using (var saysView = new UnorderedAccessView(device, says))
            {
                if (mapFaces)
                {
                    RainFaces.Observe(state);
                    RainFaces.Prepare(device);
                    RainFaces.Bake(context);
                    RainFaces.Bind(context.ComputeShader);
                }
                if (project)
                {
                    RainDirections.Bake(device, state, state.Count);
                    if (RainDirections.Bake(device, state, state.Count) != 0)
                        throw new InvalidOperationException("Reprojected unchanged grid");
                    RainDirections.BindMaps(context.ComputeShader);
                    RainDirections.BindSeen(context.ComputeShader);
                }
                context.ComputeShader.Set(shader);
                FallShadow.Bind(context.ComputeShader);
                context.ComputeShader.SetShaderResource(70, askView);
                context.ComputeShader.SetUnorderedAccessView(0, saysView);

                // (Once before the clock is started: the first use of anything is the dearest.)
                context.Dispatch(count / 64, 1, 1);
                context.CopyResource(says, back);
                context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                context.UnmapSubresource(back, 0);
                // The warm-up above writes the full result, even if only a subset
                // of the same requests is repeated for the timing sample.
                double gpu = timedPaths > 0 ? TimePaths(device, context, timedPaths, rounds) : 0;
                long began = Stopwatch.GetTimestamp();
                if (timedPaths == 0)
                    for (int n = 0; n < rounds; n++)
                        context.Dispatch(count / 64, 1, 1);
                context.CopyResource(says, back);
                SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                ms = timedPaths > 0 ? gpu : (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                var said = new Vector4[count];
                fixed (Vector4* to = said)
                    System.Buffer.MemoryCopy((void*)box.DataPointer, to, count * 16, count * 16);
                context.UnmapSubresource(back, 0);
                context.ComputeShader.SetUnorderedAccessView(0, null);
                context.ComputeShader.SetShaderResource(70, null);
                FallShadow.Unbind(context.ComputeShader);
                if (project)
                {
                    RainDirections.Unbind(context.ComputeShader);
                    context.ComputeShader.SetConstantBuffer(RainDirections.SeenSlot, null);
                }
                if (mapFaces)
                {
                    RainFaces.Release();
                    RainFaces.Bind(context.ComputeShader);
                }
                context.ComputeShader.Set(null);
                shader.Dispose();
                ask.Dispose();
                says.Dispose();
                back.Dispose();
                FallShadow.Release();
                return said;
            }
        }
    }
}
