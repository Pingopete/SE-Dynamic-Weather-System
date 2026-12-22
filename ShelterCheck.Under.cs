using System;
using System.Collections.Generic;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        // What keeps a face from standing in its own way (RainDirections.hlsl) must not let the rain in under a roof. A hall with a wide roof, open along one side, with a wall
        // through its middle and a leaning face against it, set down a little out of level: its inner walls are all but in line with calm rain, so the least step along the map is a long way up them.
        // Counted are only places a metre and more inside the true shade, on every side.
        private static void Under(bool hardware)
        {
            Say("Under a wide roof, with those lines and without:");
            string shader = ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define WS_FACE_TEST\n#define WS_SHELTER_TEST 16") + LeftQuestion, bare = WithBars(shader);
            const int wide = 128;
            var dims = new Vector3I(16, 8, 16);
            var faces = new[] { "floor", "west side of a wall", "east side of a wall", "north side of a wall", "south side of a wall", "a face leaning 45 degrees" };
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                foreach (bool ship in new[] { false, true })
                    for (int f = 0; f < (ship ? 2 : faces.Length); f++)
                    {
                        long deep = 0, wetNow = 0, wetWas = 0, open = 0, dryNow = 0, dryWas = 0;
                        double worst = 0.0;
                        string where = "none";
                        foreach (float out_ in new[] { 0.0002f, 0.002f, 0.012f, 0.04f })
                        {
                            Made g = New("hall", BlocksCamera + new Vector3D(0, -6, 0), new Vector3(0.35f, out_, out_ * 0.7f), 2.5, dims, Vector3.Zero);
                            g.Fill(Vector3I.Zero, new Vector3I(15, 0, 15));
                            if (out_ == 0.0002f || out_ == 0.012f)
                                g.Fill(new Vector3I(1, 6, 1), new Vector3I(14, 6, 14), TopLayer());        // (every other roof is of thin panels)
                            else
                                g.Fill(new Vector3I(1, 6, 1), new Vector3I(14, 6, 14));
                            if (f == 1 || f == 2)
                                g.Fill(new Vector3I(8, 1, 1), new Vector3I(8, 5, 14));
                            if (f == 3 || f == 4)
                                g.Fill(new Vector3I(1, 1, 8), new Vector3I(14, 5, 8));
                            var blocks = new FallShadow.Blocks { Cells = g.Cells, X = dims.X, Y = dims.Y, Z = dims.Z };
                            var paths = new RainPaths(dims);
                            while (!paths.Step(blocks, 0, long.MaxValue)) { }
                            Vector3D normal = f == 0 ? Vector3D.Up : f == 1 ? Vector3D.Left : f == 2 ? Vector3D.Right : f == 3 ? Vector3D.Forward : f == 4 ? Vector3D.Backward : Vector3D.Normalize(new Vector3D(-1, 1, 0));
                            Vector3 face = Vector3.Normalize((Vector3)Vector3D.TransformNormal(normal, g.World));
                            var ask = new Vector4[wide * wide * 2];
                            for (int n = 0; n < wide * wide; n++)
                            {
                                double x = (n % wide + 0.5) / wide, y = (n / wide + 0.5) / wide, up = 1.3 + 12.4 * y, along = 40.0 * x - 21.25;
                                Vector3D at = f == 0 ? new Vector3D(along, 1.25, 40.0 * y - 21.25) : f == 1 ? new Vector3D(-1.25, up, along) : f == 2 ? new Vector3D(1.25, up, along) : f == 3 ? new Vector3D(along, up, -1.25) : f == 4 ? new Vector3D(along, up, 1.25)
                                    : new Vector3D(up - 6.0, up, along);
                                ask[2 * n] = new Vector4((Vector3)(Vector3D.Transform(at, g.World) - BlocksCamera), 0f);
                                ask[2 * n + 1] = new Vector4(face, 0f);
                            }

                            foreach (float much in new[] { 0f, 0.05f, 0.2f, 0.6f, 1.3f, 2.6f, 5f })
                                for (int turn = 0; turn < (much == 0f ? 1 : 5); turn++)
                                {
                                    double way = turn * Math.PI * 0.4 + 0.3;
                                    Vector3 fall = new Vector3(much * 5f * (float)Math.Cos(way), -5f, much * 5f * (float)Math.Sin(way));
                                    FallShadow.State state = StateOf(new[] { g }, blocks, BlocksCamera, fall);
                                    state.Goes[FallShadow.Straight] = Vector3.Down * 8f;
                                    state.Grids[0].Mobile = ship;
                                    state.Grids[0].Occupied = OccupiedOf(g);
                                    state.Grids[0].Paths = paths.Ready;
                                    Vector4[] now = Put(device, state, ask, 1, out _, shader, project: true), was = Put(device, state, ask, 1, out _, bare, project: true);
                                    long here = 0, bad = 0;
                                    for (int n = 0; n < now.Length; n++)
                                    {
                                        // (One place in twenty-seven is held against the truth.)
                                        if (n % 27 != 0)
                                            continue;
                                        var at = new Vector3D(ask[2 * n].X, ask[2 * n].Y, ask[2 * n].Z) + (Vector3D)face * 0.08;
                                        bool kept = KeptOff(new[] { g }, BlocksCamera, at, fall) > 0.5;
                                        if (!kept)
                                        {
                                            if (n % 27 == 0)
                                            {
                                                open++;
                                                dryNow += now[n].X < 0.5f ? 1 : 0;
                                                dryWas += was[n].X < 0.5f ? 1 : 0;
                                            }
                                            continue;
                                        }

                                        Vector3D one = Vector3D.CalculatePerpendicularVector((Vector3D)face), two = Vector3D.Cross((Vector3D)face, one);
                                        for (int k = 0; k < 8 && kept; k++)
                                            kept = KeptOff(new[] { g }, BlocksCamera, at + one * Math.Cos(k * Math.PI / 4) + two * Math.Sin(k * Math.PI / 4), fall) > 0.5;
                                        if (!kept)
                                            continue;
                                        if (n % 27 == 0)
                                        {
                                            here++;
                                            wetNow += now[n].X > 0.5f ? 1 : 0;
                                            wetWas += was[n].X > 0.5f ? 1 : 0;
                                            bad += now[n].X > 0.5f ? 1 : 0;
                                        }
                                    }

                                    deep += here;
                                    if (here > 0 && 100.0 * bad / here > worst)
                                    {
                                        worst = 100.0 * bad / here;
                                        where = N(much) + " along, turned " + turn + ", " + N(out_, "0.####") + " out of level";
                                    }
                                }
                        }

                        Judge(wetNow <= wetWas + deep / 1000, faces[f] + (ship ? " of a ship: " : ": ") + "of " + deep + " places well under the roof " + wetNow + " get rain (without " + wetWas + "), the worst " + N(worst) + "% at " + where
                            + "; of " + open + " in the open " + N(100.0 * dryNow / Math.Max(open, 1)) + "% said to be dry (without " + N(100.0 * dryWas / Math.Max(open, 1)) + ")");
                    }
        }
    }
}
