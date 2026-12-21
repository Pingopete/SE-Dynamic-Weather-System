using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 16)]
        private struct Clock
        {
            public long Frequency;
            public int Disjoint;
        }

        // A wall-clock measurement includes driver scheduling and staging copies.
        // Only used by this offline comparison, never in the game.
        private static double TimePaths(Device device, DeviceContext context, int count, int rounds)
        {
            var stamps = new Query[rounds + 1];
            using (var span = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            try
            {
                for (int n = 0; n <= rounds; n++)
                    stamps[n] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
                context.Begin(span);
                context.End(stamps[0]);
                for (int n = 1; n <= rounds; n++)
                {
                    context.Dispatch(count / 64, 1, 1);
                    context.End(stamps[n]);
                }
                context.End(span);
                context.Flush();
                long limit = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency * 10;
                Clock clock;
                while (!context.GetData(span, AsynchronousFlags.DoNotFlush, out clock))
                {
                    if (System.Diagnostics.Stopwatch.GetTimestamp() >= limit)
                        return double.NaN;
                    System.Threading.Thread.Sleep(1);
                }
                if (clock.Disjoint != 0 || clock.Frequency <= 0)
                    return double.NaN;
                var durations = new long[rounds];
                long last = 0;
                for (int n = 0; n <= rounds; n++)
                {
                    if (!context.GetData(stamps[n], AsynchronousFlags.DoNotFlush, out long tick))
                        return double.NaN;
                    if (n > 0)
                        durations[n - 1] = tick - last;
                    last = tick;
                }
                Array.Sort(durations);
                return (durations[(rounds - 1) / 2] + durations[rounds / 2]) * 500.0 / clock.Frequency;
            }
            finally
            {
                foreach (var stamp in stamps)
                    stamp?.Dispose();
            }
        }

        // Optionally pass in a previous FallLeft.hlsl to compare the entire shader
        // (including the grid rejection). Otherwise compare with no cache available.
        private static void Paths(bool hardware, string previous)
        {
            CheckOctants();
            Say("Grid-local rain paths, compared with full walks:");
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, SharpDX.Direct3D11.DeviceCreationFlags.None))
            {
                CheckDirections(device);
                const int width = 512, rows = 256;
                var ask = new Vector4[width * rows * 2];
                var deck = New("base", BlocksCamera, Vector3.Zero, 2.5, new Vector3I(48, 20, 48), Vector3.Zero);
                deck.Fill(Vector3I.Zero, new Vector3I(47, 0, 47));
                deck.Fill(new Vector3I(1, 4, 1), new Vector3I(23, 4, 46));
                deck.Fill(new Vector3I(23, 1, 0), new Vector3I(23, 3, 12));
                deck.Fill(new Vector3I(29, 5, 20), new Vector3I(36, 5, 28), TopLayer(), 0.4f);
                var packed = new FallShadow.Blocks { Cells = deck.Cells, X = 48, Y = 20, Z = 48 };
                var state = StateOf(new[] { deck }, packed, BlocksCamera, BlocksFalls);
                for (int i = 0; i < ask.Length / 2; i++)
                {
                    // A group of 64 adjacent pixels covers an 8x8 tile.
                    int x = i % 8 + i / 64 % (width / 8) * 8, y = i / 8 % 8 + i / (width * 8) * 8;
                    ask[2 * i] = new Vector4((x + 0.5f) * 115f / width - 58f, 1.25f, (y + 0.5f) * 115f / rows - 58f, 0f);
                    ask[2 * i + 1] = new Vector4(Vector3.Up, 0f);
                }

                ComparePaths(device, state, ask, previous, hardware, "deck, open air, solid roof and grating");
                int bottom = 10 + 48 * (1 + 20 * 10);
                uint[] closed = state.Grids[0].Paths;
                Judge(((closed[bottom] >> 4) & 3) == 2 && ((closed[bottom + 31] >> 4) & 3) == 1, "the roof and clear deck both use cached answers");
                var opened = new FallShadow.Blocks { Cells = (ulong[])deck.Cells.Clone(), X = 48, Y = 20, Z = 48 };
                int hatch = 2 * (bottom + 48 * 3);
                opened.Cells[hatch] = opened.Cells[hatch + 1] = 0;
                state.Blocks = opened;
                state.Goes[FallShadow.Lasting] = new Vector3(0f, -8f, 0f);
                ComparePaths(device, state, ask, previous, hardware, "roof opened in vertical rain");
                Judge(((state.Grids[0].Paths[bottom] >> 4) & 3) == 0, "the opening forces a detailed trace");

                var grids = MadeGrids(out packed);
                state = StateOf(grids, packed, BlocksCamera, BlocksFalls);
                ComparePaths(device, state, ask, previous, hardware, "same view with six grids");
                var random = new Random(73099);
                for (int i = 0; i < ask.Length / 2; i++)
                {
                    var grid = grids[i % grids.Length];
                    var p = (Vector3D)grid.Min + new Vector3D(random.NextDouble() * grid.Dims.X, random.NextDouble() * grid.Dims.Y, random.NextDouble() * grid.Dims.Z) - 0.5;
                    int axis = i / grids.Length % 6;
                    var face = (axis % 3 == 0 ? Vector3.Right : axis % 3 == 1 ? Vector3.Up : Vector3.Forward) * (axis < 3 ? 1f : -1f);
                    ask[2 * i] = new Vector4((Vector3)(Vector3D.Transform(p * grid.Size, grid.World) - BlocksCamera), i % 7 == 0 ? 1f : 0f);
                    ask[2 * i + 1] = new Vector4((Vector3)Vector3D.TransformNormal(face, grid.World), 0f);
                }
                ComparePaths(device, state, ask, previous, hardware, "six grids, moving ships, thin panels and terrain", 8192);
                state.Grids[1].Stands = 0.4f;
                state.Grids[3].Stands = 0f;
                state.Goes[FallShadow.Lasting] = new Vector3(-10f, -4f, 1.3f);
                ComparePaths(device, state, ask, previous, hardware, "wind turned, moving and recently docked grids", 8192);
                CheckRainFaces(device);
            }
        }

        private static void CheckRainFaces(Device device)
        {
            // Sample the centre of the floor under two continuous roofs, then
            // remove the roof. Read the actual map too, so a disabled shortcut
            // cannot pass the check just by falling back to the reference.
            var floor = new Vector4[2 * 64 * 64];
            for (int i = 0; i < floor.Length / 2; i++)
            {
                floor[2*i] = new Vector4(((i%64 + 0.5f) / 64f - 0.5f) * 5, -1.25f,
                    ((i/64 + 0.5f) / 64f - 0.5f) * 5, 0);
                floor[2*i+1] = new Vector4(Vector3.Up, 0);
            }
            string shader = ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define WS_FACE_TEST\n#define WS_SHELTER_TEST 15") +
                LeftQuestion.Replace("0.0, 0.0);", "FallReadFace(0, place.xyz, ShadowAsk[id.x * 2 + 1].xyz), 0.0);");
            foreach (ulong roof in new[] { ulong.MaxValue, TopLayer(), 0UL })
            {
                var g = New("floor", BlocksCamera - Vector3D.Up * 2.5, Vector3.Zero, 2.5,
                    new Vector3I(8, 4, 8), Vector3.Zero);
                g.Fill(Vector3I.Zero, new Vector3I(7, 0, 7));
                g.Fill(new Vector3I(0, 3, 0), new Vector3I(7, 3, 7), roof);
                var packed = new FallShadow.Blocks { Cells = g.Cells, X = 8, Y = 4, Z = 8 };
                var state = StateOf(new[] { g }, packed, BlocksCamera, BlocksFalls);
                var paths = new RainPaths(g.Dims);
                paths.Step(packed, 0, long.MaxValue);
                state.Grids[0].Paths = paths.Ready;
                var map = Put(device, state, floor, 1, out _, shader, mapFaces:true);
                int invalid = 0, hits = 0;
                float expected = roof == 0 ? 1f : 0f;
                foreach (var pixel in map)
                {
                    if (pixel.Z >= 0f) hits++;
                    if (pixel.X != expected || pixel.Y != 1f || !(pixel.Z == -1f || pixel.Z == expected)) invalid++;
                }
                string name = roof == 0 ? "roof removed" : roof == ulong.MaxValue ? "solid roof" : "thin panel roof";
                Judge(invalid == 0 && hits > 3500, "surface map, " + name + ": " + hits + " mapped, " +
                    invalid + " incorrect out of " + map.Length + " floor samples");
            }
        }

        private static void CheckOctants()
        {
            // An enclosed cell in a packed grid with padding on all sides.
            var dim = new Vector3I(7, 5, 6);
            var packed = new FallShadow.Blocks { X = 11, Y = 6, Z = 6, Cells = new ulong[2 * 11 * 6 * 6] };
            int Index(int x, int y, int z) => 2 * (2 + x + 11 * (y + 6 * z));
            for (int z = 1; z <= 3; z++)
            for (int y = 1; y <= 3; y++)
            for (int x = 1; x <= 3; x++)
                if (x != 2 || y != 2 || z != 2)
                    packed.Cells[Index(x,y,z)] = packed.Cells[Index(x,y,z) + 1] = ulong.MaxValue;
            var room = new RainPaths(dim);
            room.Step(packed, 2, long.MaxValue);
            int mid = 2 + 7 * (2 + 5 * 2);
            Judge((room.Ready[mid] >> 16) == 0xaaaa, "enclosed air is sheltered in all eight octants");

            packed.Cells[Index(3,3,3)] = 1;
            packed.Cells[Index(3,3,3) + 1] = 0;
            var open = new RainPaths(dim);
            while (!open.Step(packed, 2, 0))
                if (open.Ready != null) throw new InvalidOperationException("Published an incomplete octant sweep");
            Judge((open.Ready[mid] >> 16) == 0xaaa8, "a diagonal partial block reopens only its own octant");
            bool exact = true;
            for (int z = 0; z < dim.Z; z++)
            for (int y = 0; y < dim.Y; y++)
            for (int x = 0; x < dim.X; x++)
            for (int oct = 0; oct < 8; oct++)
            {
                int dx = (oct & 1) == 0 ? 1 : -1, dy = (oct & 2) == 0 ? 1 : -1, dz = (oct & 4) == 0 ? 1 : -1;
                bool clear = true;
                for (int k = z; k >= 0 && k < dim.Z; k += dz)
                for (int j = y; j >= 0 && j < dim.Y; j += dy)
                for (int i = x; i >= 0 && i < dim.X; i += dx)
                    clear &= packed.Cells[Index(i,j,k)] == 0;
                exact &= clear == ((open.Ready[x + 7 * (y + 5 * z)] & (1u << (16 + 2 * oct))) != 0);
            }
            Judge(exact, "every cached open octant matches direct enumeration");
            var flat = new RainPaths(new Vector3I(1, 1, 1));
            flat.Step(packed, 2, long.MaxValue);
            Judge((flat.Ready[0] >> 16) == 0x5555, "one empty cell is open in all directions");
        }

        private static void ComparePaths(Device device, FallShadow.State state, Vector4[] ask, string previous, bool hardware, string title, int sample = 0)
        {
            int rounds = hardware ? 24 : 1;
            int timed = !hardware ? 0 : sample > 0 ? sample : ask.Length / 2;
            for (int n = 0; n < state.Count; n++)
                state.Grids[n].Paths = null;
            var full = Put(device, state, ask, rounds, out double before, previous == null ? LeftText : previous + "\n" + LeftQuestion, timed);
            for (int n = 0; n < state.Count; n++)
            {
                ref FallShadow.Grid grid = ref state.Grids[n];
                var paths = new RainPaths(grid.Dims);
                // Interrupt after one slice, just as in a busy game update.
                if (!paths.Step(state.Blocks, grid.AtX, 0))
                {
                    if (paths.Ready != null)
                        throw new InvalidOperationException("An incomplete cache reached the renderer");
                    paths.Step(state.Blocks, grid.AtX, long.MaxValue);
                }
                grid.Paths = paths.Ready;
            }
            var cached = Put(device, state, ask, rounds, out double after, LeftText, timed);
            int changed = 0;
            float worst = 0f;
            for (int i = 0; i < full.Length; i++)
            {
                float delta = Math.Abs(full[i].X - cached[i].X);
                worst = Math.Max(worst, delta);
                if (!(delta <= 1e-5f) || full[i].Y != cached[i].Y)
                    changed++;
            }
            Judge(changed == 0, title + ": " + changed + " of " + full.Length + " differ above 0.00001, max " + N(worst, "G4")
                + (hardware ? " (" + rounds + " dispatches of " + timed + ", median GPU ms " + N(before, "0.0000") + " -> " + N(after, "0.0000") + ")" : ""));
        }
    }
}
