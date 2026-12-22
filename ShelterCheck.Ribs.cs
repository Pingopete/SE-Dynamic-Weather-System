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
        // The lines of RainDirections.hlsl that keep a face from standing in its own way, left out: what the maps of the fall said before there were any.
        private static string WithBars(string text)
        {
            string without = text.Replace("if (rises > 1e-4 ", "if (rises > 1e9 ");
            if (without == text)
                throw new InvalidOperationException("RainDirections.hlsl has no such line any more");
            return without;
        }

        // A flat top with nothing over it is in the rain from edge to edge, however far the wind lays the rain over. Where the rain leant more than it fell the floor stood in
        // its own way in the map of the fall: dry bars across it, a metre or two apart, that went along it as the wind changed and cut the puddles into ridges (22 December 2026).
        // (By the text that the game's own shaders have, FALL_BY_MAPS: the lines through the blocks are not in it, so nothing here can lean on them. Under, Rooms and Fleet the same.)
        // Every scene is asked twice, with the lines that see to it and without. WS_RIBS: a folder for pictures of the shares, seen from over the deck.
        private static void Ribs(bool hardware)
        {
            Say("Bars across a floor in a gale (RainDirections.hlsl):");
            string folder = Environment.GetEnvironmentVariable("WS_RIBS");
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            string shader = ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define FALL_BY_MAPS\n#define WS_SHELTER_TEST 16") + LeftQuestion, bare = WithBars(shader);
            const int wide = 256;
            var dims = new Vector3I(16, 8, 16);
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                foreach (string kind in new[] { "deck", "ship's deck", "ground over a foundation", "furnished deck", "furnished ship's deck", "wall", "wall under eaves", "ship's wall under eaves" })
                {
                    bool furnished = kind.StartsWith("furnished"), wall = kind.Contains("wall"), eaves = kind.Contains("eaves"), ship = kind.Contains("ship"), ground = kind[0] == 'g';
                    Made g = New("deck", BlocksCamera + new Vector3D(0, -6, 0), new Vector3(0.35f, 0.012f, 0.008f), 2.5, dims, Vector3.Zero);     // (set down by eye: most of a degree out of level)
                    g.Fill(Vector3I.Zero, new Vector3I(15, 0, 15));
                    if (furnished)
                    {
                        g.Fill(new Vector3I(2, 4, 2), new Vector3I(6, 4, 6));               // a canopy, three blocks clear
                        g.Fill(new Vector3I(9, 2, 3), new Vector3I(13, 2, 6));              // a low one, one block clear
                        g.Fill(new Vector3I(4, 1, 10), new Vector3I(4, 1, 13));             // a wall a block high
                        g.Fill(new Vector3I(10, 1, 11), new Vector3I(11, 2, 12));           // and a stack
                    }

                    if (wall)
                        g.Fill(new Vector3I(8, 1, 0), new Vector3I(8, 6, 15));
                    if (eaves)
                        g.Fill(new Vector3I(6, 6, 0), new Vector3I(8, 6, 15));
                    var blocks = new FallShadow.Blocks { Cells = g.Cells, X = dims.X, Y = dims.Y, Z = dims.Z };
                    var paths = new RainPaths(dims);
                    while (!paths.Step(blocks, 0, long.MaxValue)) { }

                    // (In the deck's own metres: a cell's middle is at its number, and its top half a cell over that. The ground lies a hand's breadth over the blocks.)
                    var ask = new Vector4[wide * wide * 2];
                    Vector3 face = Vector3.Normalize((Vector3)(wall ? g.World.Left : g.World.Up));
                    for (int n = 0; n < wide * wide; n++)
                    {
                        double x = (n % wide + 0.5) / wide, y = (n / wide + 0.5) / wide;
                        var at = wall ? new Vector3D(-1.25, 1.25 + 15.0 * (1.0 - y), x * 40.0 - 21.25) : new Vector3D(x * 40.0 - 21.25, 1.25 + (ground ? 0.1 : 0.0), y * 40.0 - 21.25);
                        ask[2 * n] = new Vector4((Vector3)(Vector3D.Transform(at, g.World) - BlocksCamera), ground ? 1f : 0f);
                        ask[2 * n + 1] = new Vector4(face, 0f);
                    }

                    // For all the winds: how much of what is truly open is said to be dry, and of what is truly dry to be open (0 with the lines, 1 without); and the worst wind.
                    var openDry = new double[2];
                    var dryOpen = new double[2];
                    var worst = new double[2];
                    double open = 0.0, dry = 0.0;
                    int calm = 0;
                    foreach (float much in new[] { 0f, 0.5f, 0.9f, 1.1f, 1.5f, 2f, 2.6f, 2.7f, 4f, 6f, 9f })
                    {
                        float along = eaves ? (much < 1f ? 0.995f : much < 2f ? 0.98f : 0.8f) : 0.28f, on = (float)Math.Sqrt(1f - along * along);
                        Vector3 fall = Vector3.TransformNormal(new Vector3(much * 5f * on, 0f, much * 5f * along), (MatrixD)g.World) + new Vector3(0f, -5f, 0f);
                        FallShadow.State state = StateOf(new[] { g }, blocks, BlocksCamera, fall);
                        state.Goes[FallShadow.Straight] = Vector3.Down * 8f;
                        state.Grids[0].Mobile = ship;
                        state.Grids[0].Occupied = OccupiedOf(g);
                        state.Grids[0].Paths = paths.Ready;
                        Vector4[] now = Put(device, state, ask, 1, out _, shader, project: true), was = Put(device, state, ask, 1, out _, bare, project: true);
                        double opens = 0.0, driesNow = 0.0, driesWas = 0.0;
                        for (int n = 0; n < now.Length; n++)
                        {
                            calm += much < 1f && now[n].X != was[n].X ? 1 : 0;
                            if (n % 7 != 0)
                                continue;

                            // The plain truth: up the way the rain came, begun a hand's breadth off the face.
                            bool kept = (furnished || wall) && KeptOff(new[] { g }, BlocksCamera, new Vector3D(ask[2 * n].X, ask[2 * n].Y, ask[2 * n].Z) + (Vector3D)face * 0.08, fall) > 0.5;
                            if (kept)
                            {
                                dry++;
                                dryOpen[0] += now[n].X < 0.5f ? 0 : 1;
                                dryOpen[1] += was[n].X < 0.5f ? 0 : 1;
                            }
                            else
                            {
                                opens++;
                                driesNow += now[n].X < 0.5f ? 1 : 0;
                                driesWas += was[n].X < 0.5f ? 1 : 0;
                            }
                        }

                        open += opens;
                        openDry[0] += driesNow;
                        openDry[1] += driesWas;
                        worst[0] = Math.Max(worst[0], 100.0 * driesNow / Math.Max(opens, 1.0));
                        worst[1] = Math.Max(worst[1], 100.0 * driesWas / Math.Max(opens, 1.0));
                        if (!string.IsNullOrEmpty(folder))
                            Shares(Path.Combine(folder, kind.Replace("'", "").Replace(' ', '-') + "-" + N(much, "0.0") + ".png"), was, now, wide);
                    }

                    for (int k = 0; k < 2; k++)
                    {
                        openDry[k] *= 100.0 / open;
                        dryOpen[k] *= 100.0 / Math.Max(dry, 1.0);
                    }

                    // (What is left is at the edges of the true shade, a part of a block wide on a building. A ship's map has a whole block to a texel: it errs dry round a roof and under the whole of it
                    // (FallNothingOver), and loses the shade
                    // close behind a wall one block high. Its walls are as they were.)
                    bool good = furnished || wall ? eaves && ship ? openDry[0] == openDry[1] && dryOpen[0] == dryOpen[1] : openDry[0] < (ship ? 27.0 : 4.0) && dryOpen[0] < (ship ? 20.0 : 6.0) : worst[0] == 0.0 && worst[1] > 50.0;
                    if (!wall)
                        good &= calm == 0;
                    Judge(good, "a " + kind + " in eleven winds: of what is open " + N(openDry[0]) + "% said to be dry, in the worst wind " + N(worst[0]) + "% (without: " + N(openDry[1]) + ", " + N(worst[1]) + ")"
                        + (dry > 0.0 ? "; of what is dry " + N(dryOpen[0]) + "% said to be open (without: " + N(dryOpen[1]) + ")" : "") + "; places changed while the rain falls more than it leans: " + calm);
                }
        }

        // The shares as greys, without the lines on the left and with them on the right.
        private static void Shares(string file, Vector4[] was, Vector4[] now, int wide)
        {
            using (var picture = new Bitmap(2 * wide + 8, wide))
            {
                for (int n = 0; n < now.Length; n++)
                {
                    int left = (int)(255f * MathHelper.Clamp(was[n].X, 0f, 1f)), right = (int)(255f * MathHelper.Clamp(now[n].X, 0f, 1f));
                    picture.SetPixel(n % wide, n / wide, System.Drawing.Color.FromArgb(left, left, left));
                    picture.SetPixel(n % wide + wide + 8, n / wide, System.Drawing.Color.FromArgb(right, right, right));
                }

                picture.Save(file, ImageFormat.Png);
            }
        }
    }
}
