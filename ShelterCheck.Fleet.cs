using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        private static readonly string[] FleetWays = { "a ship, level", "a ship a little rolled and pitched", "a ship upside down", "a ship on its side", "a ship pitched 45 degrees, on its slopes", "a small ship", "two ships side by side", "a building" };

        // Ships put together by chance: shut cabins, cabins with a door open, hangars, corridors a block wide, rooms below the deck with and without a hatch, wings and canopies of whole blocks, thin panels, half blocks
        // and slopes. On every floor of them, in winds from anywhere, the wet and the falling drops against the plain truth, against the step alone and against neither: nothing that is shut in or stands under
        // something may be wetter than it was before there was a step (FallNothingOver, RainDirections.hlsl). WS_FLEET: how many of each kind instead of the few; WS_FLEET_LEAN: one lean alone; WS_FLEET_ALL: more is said.
        private static void Fleet(bool hardware)
        {
            Say("Ships put together by chance, in winds from anywhere:");
            if (!int.TryParse(Environment.GetEnvironmentVariable("WS_FLEET"), out int many) || many < 1)
                many = 3;
            bool aloud = Environment.GetEnvironmentVariable("WS_FLEET_ALL") != null;
            string question = LeftQuestion.Replace("0.0, 0.0);", "FallProjectedDrops(place.xyz + ShadowAsk[id.x * 2 + 1].xyz * 0.08, ShadowAsk[id.x * 2 + 1].xyz), 0.0);");
            string now = ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define FALL_BY_MAPS\n#define WS_SHELTER_TEST 16") + question;
            string[] shaders = { now, StepAlone(now), WithBars(now) };
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                for (int kind = 0; kind < FleetWays.Length; kind++)
                {
                    // By how it is asked (0 as it is, 1 the step alone, 2 without, 3 the drops as they are): wet in shut rooms; under something and truly dry; the same a block and more inside the shade;
                    // under something and truly open but dry; under the open sky, truly open but dry; truly dry under the open sky, a block inside, and wet.
                    var bad = new long[6, 4];
                    var of = new long[6];
                    long newly = 0, beside = 0;             // wet now, dry without, with something over it and truly dry
                    string worst = "";
                    long most = 0;
                    for (int seed = 0; seed < many; seed++)
                    {
                        var random = new Random(1000 * kind + seed);
                        float roll = kind == 1 ? (float)(random.NextDouble() - 0.5) * 0.4f : kind == 2 ? (float)Math.PI + 0.05f : kind == 3 ? (float)Math.PI * 0.5f - 0.04f : kind == 4 ? (float)Math.PI * 0.25f : 0.011f;
                        float pitch = kind == 1 ? (float)(random.NextDouble() - 0.5) * 0.25f : 0.007f;
                        double size = kind == 5 ? 0.5 : 2.5;
                        var dims = new Vector3I(24, 11, 24);
                        var grids = new Made[kind == 6 ? 2 : 1];
                        var shut = new List<Vector3I>[grids.Length];
                        for (int n = 0; n < grids.Length; n++)
                        {
                            grids[n] = New("ship", BlocksCamera + new Vector3D(0, -8, 0), new Vector3((float)random.NextDouble() * 6f, pitch, roll), size, dims, Vector3.Zero);
                            if (n == 1)
                            {
                                // (Side by side, and one of them some blocks higher or lower.)
                                grids[1].World = grids[0].World;
                                grids[1].World.Translation += grids[0].World.Right * 25.0 * size + grids[0].World.Up * (random.Next(7) - 3 + 0.3) * size;
                                grids[1].AtX = dims.X;
                            }

                            // (What is a floor for a ship that lies otherwise is one of its other sides: built level, then turned.)
                            shut[n] = Launch(grids[n], random, kind == 2 ? 2 : kind == 3 ? 3 : 0, kind == 4);
                        }

                        var packed = new FallShadow.Blocks { Cells = new ulong[2 * dims.X * grids.Length * dims.Y * dims.Z], X = dims.X * grids.Length, Y = dims.Y, Z = dims.Z };
                        foreach (Made one in grids)
                            for (int z = 0; z < dims.Z; z++)
                                for (int y = 0; y < dims.Y; y++)
                                    Array.Copy(one.Cells, 2 * dims.X * (y + dims.Y * z), packed.Cells, 2 * (one.AtX + packed.X * (y + dims.Y * z)), 2 * dims.X);
                        var known = new uint[grids.Length][];
                        for (int n = 0; n < grids.Length; n++)
                        {
                            var paths = new RainPaths(dims);
                            while (!paths.Step(packed, grids[n].AtX, long.MaxValue)) { }
                            known[n] = paths.Ready;
                        }

                        FleetFloors(grids, shut, kind == 4, random, out Vector4[] ask, out bool[] room);
                        int count = room.Length;
                        var roofed = new bool[count];
                        var over = new bool[count];
                        Parallel.For(0, count, n => roofed[n] = KeptOff(grids, BlocksCamera, FleetPlace(ask, n, size), Vector3.Down * 5f) > 0.5);
                        if (kind != 4)
                            Parallel.For(0, count, n => over[n] = KeptOff(grids, BlocksCamera, FleetPlace(ask, n, size), new Vector3(ask[2 * n + 1].X, ask[2 * n + 1].Y, ask[2 * n + 1].Z) * -5f) > 0.5);
                        else
                            over = roofed;
                        foreach (float much in Environment.GetEnvironmentVariable("WS_FLEET_LEAN") is string one_ ? new[] { float.Parse(one_, Plain) } : kind == 7 ? new[] { 0.3f, 0.8f, 1.1f, 1.5f, 2.6f, 4f, 6f } : new[] { 0.3f, 0.8f, 1.1f, 1.5f, 2.6f, 6f, 15f })
                        {
                            double way = random.NextDouble() * Math.PI * 2.0;
                            var fall = new Vector3(much * 5f * (float)Math.Cos(way), -5f, much * 5f * (float)Math.Sin(way));
                            FallShadow.State state = StateOf(grids, packed, BlocksCamera, fall);
                            state.Goes[FallShadow.Straight] = Vector3.Down * 8f;
                            for (int n = 0; n < grids.Length; n++)
                            {
                                state.Grids[n].Mobile = kind != 7;
                                state.Grids[n].Occupied = OccupiedOf(grids[n]);
                                state.Grids[n].Paths = known[n];
                            }

                            var says = new Vector4[3][];
                            for (int k = 0; k < 3; k++)
                                says[k] = Put(device, state, ask, 1, out _, shaders[k], project: true);
                            long here = 0;
                            Parallel.For(0, count, n =>
                            {
                                Vector3D at = FleetPlace(ask, n, size);
                                bool wets = says[0][n].X > 0.5f || says[0][n].Z > 0.5f && kind != 7, kept = KeptOff(grids, BlocksCamera, at, fall) > 0.5;
                                int which = room[n] ? 0 : kept ? roofed[n] ? 1 : 5 : roofed[n] ? 3 : 4;
                                bool deep = kept && !room[n];
                                Vector3D face = new Vector3D(ask[2 * n + 1].X, ask[2 * n + 1].Y, ask[2 * n + 1].Z), one = Vector3D.CalculatePerpendicularVector(face), two = Vector3D.Cross(face, one);
                                for (int k = 0; k < 8 && deep && (which == 5 || wets || says[1][n].X > 0.5f || says[2][n].X > 0.5f); k++)
                                    deep = KeptOff(grids, BlocksCamera, at + (one * Math.Cos(k * Math.PI / 4) + two * Math.Sin(k * Math.PI / 4)) * size, fall) > 0.5;
                                if (which == 5 && !deep)
                                    return;
                                for (int way_ = 0; way_ < 2; way_++, which = 2)
                                {
                                    if (way_ == 1 && !(which == 2 && deep && roofed[n]))
                                        break;
                                    Interlocked.Increment(ref of[which]);
                                    for (int k = 0; k < 4; k++)
                                    {
                                        bool wet = (k == 3 ? says[0][n].Z : says[k][n].X) > (which == 0 ? 0f : 0.5f);
                                        if (wet != (which == 3 || which == 4))
                                            Interlocked.Increment(ref bad[which, k]);
                                    }
                                }

                                if ((roofed[n] && kept || room[n]) && says[0][n].X > 0.5f && says[2][n].X <= 0.5f && !over[n] && !room[n])
                                    Interlocked.Increment(ref beside);
                                else if ((roofed[n] && kept || room[n]) && says[0][n].X > 0.5f && says[2][n].X <= 0.5f)
                                {
                                    Interlocked.Increment(ref newly);
                                    Interlocked.Increment(ref here);
                                }
                            });
                            if (here > most)
                            {
                                most = here;
                                worst = "; the worst " + here + ", ship " + seed + " leaning " + N(much);
                            }
                        }
                    }

                    Func<int, string> four = c => bad[c, 0] + " of " + of[c] + " (the step alone " + bad[c, 1] + ", without " + bad[c, 2] + ", drops " + bad[c, 3] + ")";
                    // (On its slopes, and on a building, whose map has a quarter of a block to a texel, a place in a thousand or a hundred at the very edge of a roof's shade.)
                    Judge(bad[0, 0] == 0 && bad[0, 3] == 0 && newly <= (kind == 4 ? of[1] / 1000 : kind == 7 ? of[1] / 100 : 0) && bad[2, 0] <= bad[2, 2] + of[2] / 100, FleetWays[kind] + ": in shut rooms wet " + four(0) + "; under something and truly dry, but wet " + four(1) + ", a block and more inside the shade " + four(2) + "; wet for the step alone " + newly + worst + " (and " + beside + " beside something that leans over them)");
                    if (aloud)
                        Say("         under something but truly open, and dry " + four(3) + "; under the sky and truly open, and dry " + four(4) + "; under the sky a block and more inside the shade, and wet " + four(5));
                }
        }

        // The same decks while the wind turns and gusts, frame by frame: how much of the floors goes from wet to dry or back in a frame, against how much truly does as the shade of the rooms goes round. (Bars that go along a deck are looked for in Ribs.)
        private static void FleetMoves(bool hardware)
        {
            Say("An open deck with rooms on it while the wind turns by half a degree a frame and gusts, 60 frames:");
            string now = ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define FALL_BY_MAPS\n#define WS_SHELTER_TEST 16") + LeftQuestion;
            string[] shaders = { now, StepAlone(now), WithBars(now) };
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                double calm = 0.0;          // (what there is of it under 45 degrees, where nothing was ever changed)
                foreach (float much in new[] { 0.8f, 1.2f, 1.8f, 3f, 5f })
                {
                    var turned = new long[4];         // (the last: the plain truth)
                    long asked = 0, shutWet = 0;
                    for (int seed = 0; seed < 3; seed++)
                    {
                        var random = new Random(500 + seed);
                        var dims = new Vector3I(24, 11, 24);
                        Made g = New("ship", BlocksCamera + new Vector3D(0, -8, 0), new Vector3(0.7f * seed, 0.007f, 0.011f), 2.5, dims, Vector3.Zero);
                        List<Vector3I> shut = Launch(g, random, 0, false);
                        var packed = new FallShadow.Blocks { Cells = g.Cells, X = dims.X, Y = dims.Y, Z = dims.Z };
                        var paths = new RainPaths(dims);
                        while (!paths.Step(packed, 0, long.MaxValue)) { }
                        FleetFloors(new[] { g }, new[] { shut }, false, random, out Vector4[] ask, out bool[] room);
                        var last = new Vector4[3][];
                        bool[] was = null;
                        for (int frame = 0; frame < 60; frame++)
                        {
                            double way = seed + frame * 0.0087, lean = much * (1.0 + 0.12 * Math.Sin(frame * 0.21));
                            FallShadow.State state = StateOf(new[] { g }, packed, BlocksCamera, new Vector3((float)(lean * 5.0 * Math.Cos(way)), -5f, (float)(lean * 5.0 * Math.Sin(way))));
                            state.Goes[FallShadow.Straight] = Vector3.Down * 8f;
                            state.Grids[0].Mobile = true;
                            state.Grids[0].Occupied = OccupiedOf(g);
                            state.Grids[0].Paths = paths.Ready;
                            for (int k = 0; k < 3; k++)
                            {
                                Vector4[] says = Put(device, state, ask, 1, out _, shaders[k], project: true);
                                for (int n = 0; n < room.Length; n++)
                                {
                                    shutWet += k == 0 && room[n] && says[n].X > 0f ? 1 : 0;
                                    turned[k] += last[k] != null && says[n].X > 0.5f != last[k][n].X > 0.5f ? 1 : 0;
                                }

                                asked += last[k] != null && k == 0 ? room.Length : 0;
                                last[k] = says;
                            }

                            var kept = new bool[room.Length];
                            Vector3 fall = state.Goes[FallShadow.Lasting];
                            Parallel.For(0, kept.Length, n => kept[n] = KeptOff(new[] { g }, BlocksCamera, FleetPlace(ask, n, 2.5), fall) > 0.5);
                            for (int n = 0; n < kept.Length && was != null; n++)
                                turned[3] += kept[n] != was[n] ? 1 : 0;
                            was = kept;
                        }
                    }

                    calm = much < 1f ? (double)turned[0] / asked : calm;
                    Func<int, string> share = k => N(100.0 * turned[k] / asked, "0.00") + "%";
                    Judge(shutWet == 0 && (much < 1f ? turned[0] == turned[2] : turned[0] <= turned[1] && turned[0] < 2.0 * calm * asked), "leaning about " + N(much) + ": " + share(0) + " of the floors go over in a frame (the step alone " + share(1) + ", without " + share(2) + ", in truth " + share(3) + "); in shut rooms " + shutWet + " wet");
                }
            }
        }

        private static Vector3D FleetPlace(Vector4[] ask, int n, double size) => new Vector3D(ask[2 * n].X, ask[2 * n].Y, ask[2 * n].Z) + new Vector3D(ask[2 * n + 1].X, ask[2 * n + 1].Y, ask[2 * n + 1].Z) * 0.032 * size;

        // Builds one: a hull with rooms below the deck, and things upon the deck. Gives the cells that are shut in on every side. `lies`: 2 its floors are its ceilings, 3 its floors are on its X side.
        // (Everything is laid out in a frame whose Y is up; At turns it into the grid's own.)
        private static List<Vector3I> Launch(Made g, Random random, int lies, bool slopes)
        {
            var shut = new List<Vector3I>();
            Vector3I d = lies == 3 ? new Vector3I(g.Dims.X, g.Dims.Y, g.Dims.Z) : g.Dims;
            int wide = lies == 3 ? d.Y : d.X, tall = lies == 3 ? d.X : d.Y;
            Func<int, int, int, Vector3I> at = (x, y, z) => lies == 2 ? new Vector3I(d.X - 1 - x, d.Y - 1 - y, z) : lies == 3 ? new Vector3I(y, d.Y - 1 - x, z) : new Vector3I(x, y, z);
            Func<Func<int, int, int, bool>, ulong> parts = has =>
            {
                ulong all = 0;
                for (int n = 0; n < 64; n++)
                {
                    int x = n & 3, y = n >> 2 & 3, z = n >> 4 & 3;
                    if (has(lies == 2 ? 3 - x : lies == 3 ? 3 - y : x, lies == 2 ? 3 - y : lies == 3 ? x : y, z))
                        all |= 1UL << n;
                }

                return all;
            };
            Action<int, int, int, ulong> put = (x, y, z, of) =>
            {
                if (x < 0 || y < 0 || z < 0 || x >= wide || y >= tall || z >= d.Z)
                    return;
                Vector3I c = at(x, y, z);
                g.Fill(c, c, of);
            };
            ulong[] lids =
            {
                ulong.MaxValue, parts((x, y, z) => y == 3), parts((x, y, z) => y == 0), parts((x, y, z) => y >= 2), parts((x, y, z) => x + y >= 3), parts((x, y, z) => z >= y), parts((x, y, z) => x + y + z >= 6),
            };
            int deck = random.Next(3) == 0 ? 0 : 3 + random.Next(2);
            for (int x = 0; x < wide; x++)
                for (int z = 0; z < d.Z; z++)
                    for (int y = 0; y <= deck; y++)
                        put(x, y, z, ulong.MaxValue);
            if (deck > 0)
                for (int n = 0; n < 3; n++)
                {
                    // Rooms below: shut, or open at the hull's side, or with a hatch.
                    int x0 = 1 + random.Next(Math.Max(wide - 9, 1)), z0 = 1 + 8 * n, open = random.Next(3), x1 = open == 1 ? wide - 1 : x0 + 3 + random.Next(4), z1 = z0 + 1 + random.Next(5), y1 = Math.Min(deck - 1, 1 + random.Next(3));
                    x1 = Math.Min(x1, open == 1 ? wide - 1 : wide - 2);
                    for (int x = x0; x <= x1; x++)
                        for (int z = z0; z <= z1; z++)
                            for (int y = 1; y <= y1; y++)
                            {
                                Clear(g, at(x, y, z));
                                if (open == 0)
                                    shut.Add(at(x, y, z));
                            }

                    if (open == 2)
                        for (int y = 1; y <= deck; y++)
                            Clear(g, at(x0 + 1, y, z0));
                }

            var taken = new bool[wide, d.Z];
            if (deck > 0)
                for (int x = 0; x < wide; x++)
                    for (int z = 0; z < d.Z; z++)
                    {
                        Vector3I c = at(x, deck, z);
                        taken[x, z] = g.Cells[2 * (c.X + d.X * (c.Y + d.Y * c.Z))] == 0;
                    }

            for (int n = 0; n < 9; n++)
            {
                // Rooms upon the deck: shut, with a door open, a hangar with a whole side open, a corridor.
                int what = random.Next(4), w = what == 3 ? 3 : 3 + random.Next(6), l = 3 + random.Next(what == 3 ? 10 : 7), h = 1 + random.Next(what == 2 ? 5 : 3), x0 = random.Next(Math.Max(wide - w, 1)), z0 = random.Next(d.Z - l);
                bool free = deck + 1 + h < tall && x0 + w <= wide;
                for (int x = x0; x < x0 + w && free; x++)
                    for (int z = z0; z < z0 + l; z++)
                        free &= !taken[x, z];
                if (!free)
                    continue;
                // (A lid that shuts: whole blocks, or a panel over the whole of each cell.)
                ulong lid = lids[random.Next(4)];
                int side = random.Next(4), door = 1 + random.Next(Math.Max((side < 2 ? l : w) - 2, 1));
                for (int x = x0; x < x0 + w; x++)
                    for (int z = z0; z < z0 + l; z++)
                    {
                        taken[x, z] = true;
                        bool rim = x == x0 || x == x0 + w - 1 || z == z0 || z == z0 + l - 1;
                        put(x, deck + 1 + h, z, rim ? ulong.MaxValue : lid);
                        bool onSide = side == 0 ? x == x0 : side == 1 ? x == x0 + w - 1 : side == 2 ? z == z0 : z == z0 + l - 1;
                        int along = side < 2 ? z - z0 : x - x0;
                        for (int y = deck + 1; y <= deck + h; y++)
                        {
                            if (rim && !(what == 2 && onSide) && !((what == 1 || what == 3) && onSide && along == door && y <= deck + 2))
                                put(x, y, z, ulong.MaxValue);
                            if (!rim && what == 0)
                                shut.Add(at(x, y, z));
                        }
                    }
            }

            for (int n = 0; n < 4; n++)
            {
                // Wings and canopies over whatever is there, of any kind of block, and here and there one block, half a block or a slope standing on the deck.
                int w = 1 + random.Next(9), l = 1 + random.Next(9), x0 = random.Next(Math.Max(wide - w, 1)), z0 = random.Next(d.Z - l), y = deck + 1 + random.Next(6);
                ulong of = lids[random.Next(lids.Length)];
                for (int x = x0; x < x0 + w; x++)
                    for (int z = z0; z < z0 + l; z++)
                        put(x, y, z, of);
                for (int k = 0; k < 3; k++)
                {
                    int x = random.Next(wide), z = random.Next(d.Z);
                    if (!taken[x, z])
                        put(x, deck + 1, z, k == 0 ? ulong.MaxValue : k == 1 ? lids[random.Next(lids.Length)] : parts((a, b, c) => b < 2));
                }
            }

            if (slopes)
                for (int n = 0; n < g.Cells.Length / 2; n++)
                {
                    // (Pitched by 45 degrees: every floor becomes a flight of slopes, whose faces are level then.)
                    int x = n % d.X, y = n / d.X % d.Y, z = n / d.X / d.Y;
                    if (y + 1 < d.Y && g.Cells[2 * n] == ulong.MaxValue && g.Cells[2 * (n + d.X)] == 0 && random.Next(4) != 0)
                        g.Fill(new Vector3I(x, y + 1, z), new Vector3I(x, y + 1, z), parts((a, b, c) => a + b < 3));
                }

            return shut;
        }

        // Places on every floor: the faces that look up with room over them.
        private static void FleetFloors(Made[] grids, List<Vector3I>[] shut, bool slopes, Random random, out Vector4[] ask, out bool[] room)
        {
            var asks = new List<Vector4>();
            var rooms = new List<bool>();
            for (int n = 0; n < grids.Length; n++)
            {
                Made g = grids[n];
                var inside = new HashSet<Vector3I>(shut[n]);
                Vector3D world = Vector3D.TransformNormal(Vector3D.Up, MatrixD.Transpose(g.World));
                Vector3I up = slopes ? Vector3I.Up : Vector3I.Round(world / world.AbsMax() * 0.6);
                int axis = up.X != 0 ? 0 : up.Y != 0 ? 1 : 2, a = (axis + 1) % 3, b = (axis + 2) % 3;
                Vector3D level = slopes ? new Vector3D(world.X, world.Y, 0) : (Vector3D)up;
                Vector3 face = Vector3.Normalize((Vector3)Vector3D.TransformNormal(Vector3D.Normalize(level), g.World));
                for (int c = 0; c < g.Cells.Length / 2; c++)
                {
                    var cell = new Vector3I(c % g.Dims.X, c / g.Dims.X % g.Dims.Y, c / g.Dims.X / g.Dims.Y);
                    for (int k = 0; k < 3; k++)
                    {
                        var p = new Vector3D(random.NextDouble(), random.NextDouble(), random.NextDouble());
                        if (slopes)
                        {
                            // (On the slope's own face, x + y = 1, or whichever way it was leant.)
                            p.Y = world.X >= 0 ? 1.0 - p.X : p.X;
                            if (g.Cells[2 * c] == 0 || g.Cells[2 * c] == ulong.MaxValue || g.Level((Vector3D)cell + p + Vector3D.Normalize(level) * 0.3, out _) != 0 || g.Level((Vector3D)cell + p - Vector3D.Normalize(level) * 0.2, out _) == 0)
                                continue;
                        }
                        else
                        {
                            // (The tops of whole blocks, and of half ones.)
                            double top = k == 2 ? 0.5 : 1.0;
                            p.SetDim(axis, up.AxisValue(axis) > 0 ? top : 1.0 - top);
                            if (g.Level((Vector3D)cell + p - (Vector3D)up * 0.05, out _) == 0 || g.Level((Vector3D)cell + p + (Vector3D)up * 0.05, out _) != 0)
                                continue;
                        }

                        asks.Add(new Vector4(OfCell(g, (Vector3D)cell + p, BlocksCamera), 0f));
                        asks.Add(new Vector4(face, 0f));
                        rooms.Add(inside.Contains(Vector3I.Floor((Vector3D)cell + p + (Vector3D)up * 0.05)));
                    }
                }
            }

            while (rooms.Count % 64 != 0)
            {
                asks.Add(asks[0]);
                asks.Add(asks[1]);
                rooms.Add(rooms[0]);
            }

            ask = asks.ToArray();
            room = rooms.ToArray();
        }

        private static int AxisValue(this Vector3I of, int axis) => axis == 0 ? of.X : axis == 1 ? of.Y : of.Z;
    }
}
