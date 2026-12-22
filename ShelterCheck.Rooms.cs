using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        // The line of RainDirections.hlsl that asks whether anything stands over a ship's floor before the step along the level counts, left out: the step alone, as it was from the
        // ridges' end (dc41279) until this.
        private static string StepAlone(string text)
        {
            string without = text.Replace("[branch] if (!fine && any(then < tops && at.z >= tops))", "if (then > 1e9)");
            if (without == text)
                throw new InvalidOperationException("RainDirections.hlsl has no such line any more");
            return without;
        }

        // The wet on the floors of a ship under way or parked in a gale: a cabin shut on every side that the game does not know as sealed, a hangar with its mouth to the wind, across it and away
        // from it, the deck under a wing, and the open deck. The step along the level that keeps the open deck from standing in its own way must not rain into any of the others.
        // WS_ROOMS: a folder for pictures of the shares seen from above: without the step, with the step alone, and as it is; the walls dark red, what lies under a roof with a green edge.
        private static void Rooms(bool hardware)
        {
            Say("Floors in and under a ship in a gale (FallNothingOver):");
            string folder = Environment.GetEnvironmentVariable("WS_ROOMS");
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            string now = ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define WS_FACE_TEST\n#define WS_SHELTER_TEST 16") + LeftQuestion;
            string[] shaders = { now, StepAlone(now), WithBars(now) };
            const int cell = 16;
            var dims = new Vector3I(40, 9, 24);
            int wide = dims.X * cell, high = dims.Z * cell;
            Made g = New("ship", BlocksCamera + new Vector3D(0, -6, 0), new Vector3(0.35f, 0.012f, 0.008f), 2.5, dims, Vector3.Zero);
            g.Fill(Vector3I.Zero, new Vector3I(39, 0, 23));
            g.Fill(new Vector3I(3, 1, 3), new Vector3I(9, 3, 9));                   // the cabin, two blocks high inside
            g.Fill(new Vector3I(14, 1, 3), new Vector3I(23, 4, 11));                // the hangar, three high, open to the west
            for (int n = 0; n < 2; n++)
                for (int z = 4; z <= (n == 0 ? 8 : 10); z++)
                    for (int x = n == 0 ? 4 : 14; x <= (n == 0 ? 8 : 22); x++)
                        for (int y = 1; y <= (n == 0 ? 2 : 3); y++)
                            Clear(g, new Vector3I(x, y, z));
            g.Fill(new Vector3I(29, 1, 10), new Vector3I(33, 6, 13));               // a tower, and the wing that goes out from it three blocks over the deck
            g.Fill(new Vector3I(27, 4, 3), new Vector3I(36, 4, 9), TopLayer());

            var blocks = new FallShadow.Blocks { Cells = g.Cells, X = dims.X, Y = dims.Y, Z = dims.Z };
            var paths = new RainPaths(dims);
            while (!paths.Step(blocks, 0, long.MaxValue)) { }
            var ask = new Vector4[wide * high * 2];
            var area = new int[wide * high];            // 0 open deck, 1 the cabin, 2 the hangar, 3 under the wing, -1 a wall or the tower
            Vector3 face = Vector3.Normalize((Vector3)g.World.Up);
            for (int n = 0; n < area.Length; n++)
            {
                double x = (n % wide + 0.5) / cell, z = (n / wide + 0.5) / cell;
                int cx = (int)x, cz = (int)z;
                ask[2 * n] = new Vector4((Vector3)(OfCell(g, new Vector3D(x, 1.0, z), BlocksCamera)), 0f);
                ask[2 * n + 1] = new Vector4(face, 0f);
                bool roof = false;
                for (int y = 2; y < dims.Y; y++)
                    roof |= g.Cells[2 * (cx + dims.X * (y + dims.Y * cz))] != 0;
                area[n] = g.Cells[2 * (cx + dims.X * (1 + dims.Y * cz))] != 0 ? -1 : !roof ? 0 : cx < 10 ? 1 : cx < 24 ? 2 : 3;
            }

            string[] names = { "the open deck", "a shut cabin", "a hangar", "under a wing" };
            var says = new Vector4[3][];
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                foreach (float much in new[] { 0f, 0.5f, 1f, 1.5f, 2.6f, 6f })
                {
                    // By area, and as it is (0), by the step alone (1), without (2): of the places well inside the true shade how many get rain, of the open ones how many are dry, and how many are not as without the step.
                    var wet = new int[4, 3];
                    var dry = new int[4, 3];
                    var other = new int[4, 3];
                    int[] deep = new int[4], open = new int[4];
                    for (int turn = 0; turn < 4; turn++)
                    {
                        // (Turn 0: into the hangar's mouth; 2: from behind it.)
                        double way = turn * Math.PI * 0.5 + 0.2;
                        Vector3 fall = Vector3.TransformNormal(new Vector3(much * 5f * (float)Math.Cos(way), 0f, much * 5f * (float)Math.Sin(way)), (MatrixD)g.World) + new Vector3(0f, -5f, 0f);
                        FallShadow.State state = StateOf(new[] { g }, blocks, BlocksCamera, fall);
                        state.Goes[FallShadow.Straight] = Vector3.Down * 8f;
                        state.Grids[0].Mobile = true;
                        state.Grids[0].Occupied = OccupiedOf(g);
                        state.Grids[0].Paths = paths.Ready;
                        for (int k = 0; k < 3; k++)
                            says[k] = Put(device, state, ask, 1, out _, shaders[k], project: true);
                        for (int n = 0; n < area.Length; n++)
                        {
                            int a = area[n];
                            if (a < 0)
                                continue;
                            for (int k = 0; k < 3; k++)
                                other[a, k] += says[k][n].X != says[2][n].X ? 1 : 0;
                            if (a == 1)
                            {
                                deep[1]++;      // (nothing gets into this one, wherever in it)
                                for (int k = 0; k < 3; k++)
                                    wet[1, k] += says[k][n].X > 0f ? 1 : 0;
                                continue;
                            }

                            if (n % 11 != 0)
                                continue;
                            var at = new Vector3D(ask[2 * n].X, ask[2 * n].Y, ask[2 * n].Z) + (Vector3D)face * 0.08;
                            bool kept = KeptOff(new[] { g }, BlocksCamera, at, fall) > 0.5;
                            if (!kept)
                            {
                                open[a]++;
                                for (int k = 0; k < 3; k++)
                                    dry[a, k] += says[k][n].X < 0.5f ? 1 : 0;
                                continue;
                            }

                            for (int k = 0; k < 8 && kept; k++)
                                kept = KeptOff(new[] { g }, BlocksCamera, at + g.World.Right * Math.Cos(k * Math.PI / 4) + g.World.Backward * Math.Sin(k * Math.PI / 4), fall) > 0.5;
                            if (!kept)
                                continue;
                            deep[a]++;
                            for (int k = 0; k < 3; k++)
                                wet[a, k] += says[k][n].X > 0.5f ? 1 : 0;
                        }

                        if (!string.IsNullOrEmpty(folder))
                            Plan(Path.Combine(folder, "ship-lean" + N(much, "0.0") + "-" + new[] { "into-the-mouth", "across", "from-behind", "across-back" }[turn] + ".png"), says, area, wide, high);
                    }

                    Judge(wet[1, 0] == 0, "leaning " + N(much, "0.0") + ", " + names[1] + ": " + wet[1, 0] + " of " + deep[1] + " places on its floor get rain (the step alone " + wet[1, 1] + ")");
                    Judge(other[2, 0] == 0, "leaning " + N(much, "0.0") + ", " + names[2] + ": " + other[2, 0] + " places of its floor are not as they were before there was a step (the step alone " + other[2, 1] + "); well inside the shade "
                        + wet[2, 0] + " of " + deep[2] + " get rain (the step alone " + wet[2, 1] + ", none " + wet[2, 2] + ")");
                    Judge(wet[3, 0] <= wet[3, 2], "leaning " + N(much, "0.0") + ", " + names[3] + ": well inside the shade " + wet[3, 0] + " of " + deep[3] + " get rain (the step alone " + wet[3, 1] + ", none " + wet[3, 2] + "); of " + open[3]
                        + " open places " + dry[3, 0] + " are dry (" + dry[3, 1] + ", " + dry[3, 2] + ")");
                    Judge(100.0 * dry[0, 0] <= 12.0 * open[0] && wet[0, 0] <= wet[0, 1], "leaning " + N(much, "0.0") + ", " + names[0] + ": of " + open[0] + " open places " + N(100.0 * dry[0, 0] / open[0], "0.0") + "% are dry (the step alone "
                        + N(100.0 * dry[0, 1] / open[0], "0.0") + ", none " + N(100.0 * dry[0, 2] / open[0], "0.0") + "); well inside the shade " + wet[0, 0] + " of " + deep[0] + " get rain (" + wet[0, 1] + ", " + wet[0, 2] + ")");
                }
        }

        private static void Clear(Made g, Vector3I at)
        {
            int n = 2 * (at.X + g.Dims.X * (at.Y + g.Dims.Y * at.Z));
            g.Cells[n] = g.Cells[n + 1] = 0;
        }

        private static void Plan(string file, Vector4[][] says, int[] area, int wide, int high)
        {
            using (var picture = new Bitmap(wide, 3 * high + 16))
            {
                for (int k = 0; k < 3; k++)
                    for (int n = 0; n < area.Length; n++)
                    {
                        int grey = (int)(255f * MathHelper.Clamp(says[2 - k][n].X, 0f, 1f)), x = n % wide, y = n / wide;
                        bool edge = area[n] > 0 && (x == 0 || y == 0 || x == wide - 1 || y == high - 1 || area[n - 1] != area[n] || area[n + 1] != area[n] || area[n - wide] != area[n] || area[n + wide] != area[n]);
                        picture.SetPixel(x, y + k * (high + 8), area[n] < 0 ? System.Drawing.Color.FromArgb(110, 30, 30) : edge ? System.Drawing.Color.FromArgb(0, 170, 60) : System.Drawing.Color.FromArgb(grey, grey, grey));
                    }

                picture.Save(file, ImageFormat.Png);
            }
        }
    }
}
