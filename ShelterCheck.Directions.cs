using System;
using System.Collections.Generic;
using System.Diagnostics;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        private static void CheckDirections(Device device)
        {
            var edits = new RainEdits();
            long f = Stopwatch.Frequency;
            for (int i = 0; i < 500; ++i)
                edits.Mark(Vector3I.Zero, new Vector3I(i % 5, 0, 0), true, i * f / 100);
            bool due = !edits.Ready(5 * f - 1) && edits.Ready(5 * f);
            RainEdits.Batch first = edits.Take();
            edits.Mark(new Vector3I(8, 0, 0), new Vector3I(8, 0, 0), true, 6 * f);
            edits.Cover(first, Vector3I.Zero, out bool guard, out Vector3 low, out Vector3 high);
            Judge(due && first.Cells.Count == 5 && !edits.Ready(10 * f) && edits.Ready(11 * f) &&
                guard && low.X == 0 && high.X == 9 && edits.Take().Cells.Count == 1 && !edits.Any,
                "500 edit notifications coalesce, no deadline starvation, additions covered during repair");
            edits.Topology(12 * f);
            edits.Topology(16 * f);
            edits.Mark(Vector3I.Zero, Vector3I.Zero, false, 16 * f);
            Judge(!edits.Ready(16 * f) && edits.Ready(17 * f) && edits.Take().Topology,
                "split or merge storms share the first deadline");

            var before = new ulong[2 * 3 * 4 * 5];
            var after = new ulong[2 * 6 * 3 * 6];
            for (int i = 0; i < before.Length; ++i) before[i] = (ulong)i + 1;
            var from = new Vector3I(-1, -2, 0);
            var to = new Vector3I(-3, -1, 1);
            var size = new Vector3I(3, 4, 5);
            var dims = new Vector3I(6, 3, 6);
            RainStops.CopyRegion(before, after, 2, from, size, to, dims);
            bool correct = true;
            for (int i = 0; i < after.Length; ++i)
            {
                int n = i / 2;
                int old = RainStops.Index(to + new Vector3I(n % 6, n / 6 % 3, n / 18), from, size);
                if (after[i] != (old < 0 ? 0UL : before[2 * old + i % 2])) correct = false;
            }
            Judge(correct, "grid growth and shrink preserve overlapping cells including negative coordinates");

            string shader = ShaderText.Get("RainDirections.hlsl") +
                ShaderText.Get("FallLeft.hlsl", "#define WS_FACE_TEST\n#define WS_SHELTER_TEST 16") +
                LeftQuestion.Replace("0.0, 0.0);", "FallProjectedDrops(place.xyz + float3(0,0.1,0), float3(0,1,0)), 0.0);");
            var samples = new Vector4[2 * 4096];
            for (int i = 0; i < 4096; ++i)
            {
                samples[2*i] = new Vector4(((i%64 + 0.5f) / 64f - 0.5f) * 5, -1.25f,
                    ((i/64 + 0.5f) / 64f - 0.5f) * 5, 0);
                samples[2*i+1] = new Vector4(Vector3.Up, 0);
            }
            foreach (string test in new[] { "solid", "thin", "open", "mobile grate", "moved ship", "survey", "new roof", "oblique", "porous", "stacked" })
            {
                bool mobile = test == "mobile grate" || test == "moved ship";
                bool empty = test == "open" || test == "new roof";
                Vector3D origin = BlocksCamera - Vector3D.Up * 2.5;
                if (test == "moved ship") origin.X += 40;
                var g = New("test", origin, Vector3.Zero, 2.5, new Vector3I(8,4,8), Vector3.Zero);
                g.Fill(Vector3I.Zero, new Vector3I(7, 0, 7));
                if (test == "porous" || test == "stacked")
                {
                    if (test == "stacked") g.Fill(new Vector3I(0, 2, 0), new Vector3I(7, 2, 7));
                    for (int i = 0; i < 256; ++i)
                        if (i / 8 % 4 == 3)
                            for (int part = 0; part < 64; ++part)
                                if ((part / 4) % 4 == 3) BlockCover.Put(g.Cells, i, part, 1);
                }
                else if (!empty && !mobile && test != "survey")
                    g.Fill(new Vector3I(0, 3, 0), new Vector3I(7, 3, 7), test == "thin" ? TopLayer() : ulong.MaxValue);
                var packed = new FallShadow.Blocks { Cells = g.Cells, X = 8, Y = 4, Z = 8 };
                var state = StateOf(new[] {g}, packed, BlocksCamera, test == "oblique" ? BlocksFalls : new Vector3(0,-8,0));
                ref FallShadow.Grid grid = ref state.Grids[0];
                grid.Mobile = mobile;
                grid.Surveying = test == "survey";
                grid.Guard = test == "new roof";
                grid.CoverMin = new Vector3(0, 3, 0);
                grid.CoverMax = new Vector3(8, 4, 8);
                var cells = new List<int>();
                for (int i = 0; i < 256; ++i)
                    if (i / 8 % 4 == 0 || (i / 8 % 4 == 3 && !empty) || (test == "stacked" && i / 8 % 4 == 2)) cells.Add(i);
                grid.Occupied = cells.ToArray();
                var map = Put(device, state, samples, 1, out _, shader, project:true);
                int invalid = 0;
                float expected = test == "open" || test == "moved ship" ? 1 : test == "porous" ? 0.75f : 0;
                foreach (var pixel in map)
                    if (!(Math.Abs(pixel.X - expected) < 0.001f && Math.Abs(pixel.Z - expected) < 0.001f)) invalid++;
                Judge(invalid == 0, "rain projection " + test + ", " + invalid + " wrong of 4096 surface and drop pairs");
                if (test == "mobile grate")
                {
                    // Put releases all shadow resources after readback. Start
                    // a fresh sequence here and keep the maps across frames.
                    FallShadow.Send(device, device.ImmediateContext, state);
                    int initial = RainDirections.Bake(device, state, 1);
                    grid.WorldInv = MatrixD.CreateTranslation(7, 0, 0) * grid.WorldInv;
                    FallShadow.Send(device, device.ImmediateContext, state);
                    int move = RainDirections.Bake(device, state, 1);
                    grid.Velocity = new Vector3(3,0,0);
                    FallShadow.Send(device, device.ImmediateContext, state);
                    int velocity = RainDirections.Bake(device, state, 1);
                    state.Goes[FallShadow.Lasting] = new Vector3(1,-8,1);
                    FallShadow.Send(device, device.ImmediateContext, state);
                    int wind = RainDirections.Bake(device, state, 1);
                    Judge(initial == 2 && move == 0 && velocity == 1 && wind == 1,
                        "map updates at startup, translation, velocity and wind were " + initial + ", " + move + ", " + velocity + ", " + wind);
                    RainDirections.Observe(state);
                    Judge(RainDirections.Frame(device, PerfTrace.MaterialMode()) == 16 && RainDirections.Ready,
                        "normal play prepares the projection without an active test");
                    Judge(RainDirections.Frame(device, 23) == (7 | RainDirections.Safe) && !RainDirections.Ready,
                        "a missing snapshot drops the projection bit and says that no lines are to be traced in its place");
                    RainDirections.Observe(state);
                    Judge(RainDirections.Frame(device, 23) == 23 && RainDirections.Ready,
                        "a new snapshot restores projection during the glass comparison");
                    RainDirections.Observe(state);
                    Judge(RainDirections.Frame(device, 0) == 0 && !RainDirections.Ready,
                        "an explicit reference period still uses original shelter");
                }
            }
            FallShadow.Release();
        }
    }
}
