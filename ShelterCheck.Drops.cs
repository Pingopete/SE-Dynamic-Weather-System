using System;
using System.Collections.Generic;
using System.IO;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        private const string DropsAgain = "if (open < 1.0 && level)";

        // What keeps the falling drops and their splashes off (FallProjectedDrops, RainDirections.hlsl) while the wind lays the rain over: on the deck of a ship nothing got to an open deck once the rain
        // leant more than it fell, nor to the air some metres over it (22 December 2026). Held against the plain truth, against the wet on the same deck, and against the shader without the lines that see to it.
        // Nothing may get into a room for it. WS_DROPS: a folder for pictures of the shares, seen from over the deck, without on the left and with on the right.
        private static void Drops(bool hardware)
        {
            Say("Drops and splashes over a deck in a gale (FallProjectedDrops):");
            string folder = Environment.GetEnvironmentVariable("WS_DROPS");
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            string question = LeftQuestion.Replace("0.0, 0.0);", "FallProjectedDrops(place.xyz + ShadowAsk[id.x * 2 + 1].xyz * 0.08, ShadowAsk[id.x * 2 + 1].xyz), 0.0);");
            string shader = ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define WS_FACE_TEST\n#define WS_SHELTER_TEST 16") + question;
            string bare = shader.Replace(DropsAgain, "if (open < -1.0)"), loose = shader.Replace(DropsAgain, "if (level) open = FallDepthOpen(e, cell, 2, FallTurned(e, normal) / fallSpeed[e].w);\nif (open < -1.0)");
            if (bare == shader)
                throw new InvalidOperationException("RainDirections.hlsl has no such line any more");
            const int wide = 128;
            var dims = new Vector3I(24, 8, 24);
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                foreach (string kind in new[] { "ship's deck", "ship's flat deck", "furnished ship's deck", "furnished deck", "ground over a foundation", "ship's wall", "wall" })
                {
                    bool ship = kind.Contains("ship"), furnished = kind.Contains("furnished"), wall = kind.EndsWith("wall"), ground = kind[0] == 'g', flat = kind.Contains("flat");
                    Vector3I size = flat ? new Vector3I(24, 1, 24) : dims;
                    Made g = New("deck", BlocksCamera + new Vector3D(0, -6, 0), new Vector3(0.35f, 0.012f, 0.008f), 2.5, size, Vector3.Zero);
                    g.Fill(Vector3I.Zero, new Vector3I(23, 0, 23));
                    if (wall)
                        g.Fill(new Vector3I(12, 1, 0), new Vector3I(12, 6, 23));
                    var rooms = new List<BoundingBoxI>();
                    if (furnished)
                    {
                        g.Fill(new Vector3I(2, 4, 2), new Vector3I(6, 4, 6));               // a canopy, three blocks clear
                        g.Fill(new Vector3I(17, 1, 9), new Vector3I(20, 5, 12));            // a tower five high
                        g.Fill(new Vector3I(4, 1, 19), new Vector3I(9, 1, 19));             // a wall a block high
                        foreach (var room in new[] { new BoundingBoxI(new Vector3I(9, 1, 3), new Vector3I(14, 2, 8)), new BoundingBoxI(new Vector3I(15, 1, 15), new Vector3I(22, 4, 22)), new BoundingBoxI(new Vector3I(3, 1, 10), new Vector3I(9, 2, 15)), new BoundingBoxI(new Vector3I(10, 1, 13), new Vector3I(14, 1, 18)) })
                        {
                            // (A cabin a block high, a hall three high, a cabin whose roof is of thin panels, and one whose lid lies in the cells it is over: shut on every side.)
                            for (int x = room.Min.X; x <= room.Max.X; x++)
                                for (int y = room.Min.Y; y <= room.Max.Y; y++)
                                    for (int z = room.Min.Z; z <= room.Max.Z; z++)
                                        if (x == room.Min.X || x == room.Max.X || z == room.Min.Z || z == room.Max.Z)
                                            g.Fill(new Vector3I(x, y, z), new Vector3I(x, y, z));
                                        else if (y == room.Max.Y)
                                            g.Fill(new Vector3I(x, y, z), new Vector3I(x, y, z), room.Min.X == 3 || room.Min.X == 10 ? TopLayer() : ulong.MaxValue);
                            rooms.Add(room);
                        }
                    }

                    var blocks = new FallShadow.Blocks { Cells = g.Cells, X = size.X, Y = size.Y, Z = size.Z };
                    var paths = new RainPaths(size);
                    while (!paths.Step(blocks, 0, long.MaxValue)) { }
                    Vector3 face = Vector3.Normalize((Vector3)(wall ? g.World.Left : g.World.Up));
                    // (How much of the open a splash or a drop may be kept from, and of the dry it may get to; and that without the lines it was all but gone over a ship's deck.)
                    bool good = true;
                    double worst = 0.0, before = 0.0, leaks = 0.0;
                    int shut = 0, notWet = 0;
                    // (On the surface as a splash asks it, and three heights over it as a drop does.)
                    foreach (float high in wall ? new[] { 0f } : new[] { 0f, 0.5f, 1.5f, 3f })
                    {
                        var ask = new Vector4[wide * wide * 2];
                        var inside = new bool[wide * wide];
                        for (int n = 0; n < wide * wide; n++)
                        {
                            // (In the deck's own metres: a cell's middle is at its number, and its top half a cell over that. The ground lies a hand's breadth over the blocks.)
                            double x = (n % wide + 0.5) / wide, y = (n / wide + 0.5) / wide;
                            var at = wall ? new Vector3D(-1.25, 1.25 + 15.0 * (1.0 - y), x * 60.0 - 31.25) : new Vector3D(x * 60.0 - 31.25, 1.25 + high + (ground ? 0.1 : 0.0), y * 60.0 - 31.25);
                            ask[2 * n] = new Vector4((Vector3)(Vector3D.Transform(at, g.World) - BlocksCamera), ground ? 1f : 0f);
                            ask[2 * n + 1] = new Vector4(face, 0f);
                            Vector3I cell = new Vector3I((int)(x * 24.0), 1 + (int)(high / 2.5f), (int)(y * 24.0));
                            foreach (BoundingBoxI room in rooms)
                                inside[n] |= cell.X > room.Min.X && cell.X < room.Max.X && cell.Z > room.Min.Z && cell.Z < room.Max.Z && (cell.Y < room.Max.Y || room.Max.Y == 1 && high < 1.6f && cell.Y == 1);
                        }

                        var line = new List<string>();
                        foreach (float much in new[] { 0f, 0.5f, 1f, 1.5f, 2.6f, 6f })
                        {
                            // of the open: said to be dry (0 as it is, 1 without, 2 by the step alone, 3 the wet); of the dry: said to be open; in the rooms: open; and open where the wet says dry
                            var openDry = new double[4];
                            var dryOpen = new double[4];
                            var roomWet = new int[4];
                            double open = 0.0, dry = 0.0;
                            int alone = 0;
                            for (int turn = 0; turn < 3; turn++)
                            {
                                double way = wall ? (turn - 1) * 0.6 : 0.3 + turn * 2.2;
                                Vector3 fall = Vector3.TransformNormal(new Vector3(much * 5f * (float)Math.Cos(way), 0f, much * 5f * (float)Math.Sin(way)), (MatrixD)g.World) + new Vector3(0f, -5f, 0f);
                                FallShadow.State state = StateOf(new[] { g }, blocks, BlocksCamera, fall);
                                state.Goes[FallShadow.Straight] = Vector3.Down * 8f;
                                state.Grids[0].Mobile = ship;
                                state.Grids[0].Occupied = OccupiedOf(g);
                                state.Grids[0].Paths = paths.Ready;
                                Vector4[][] says = { Put(device, state, ask, 1, out _, shader, project: true), Put(device, state, ask, 1, out _, bare, project: true), Put(device, state, ask, 1, out _, loose, project: true) };
                                for (int n = 0; n < wide * wide; n++)
                                {
                                    for (int k = 0; k < 4; k++)
                                        roomWet[k] += inside[n] && (k == 3 ? says[0][n].X : says[k][n].Z) >= 0.5f ? 1 : 0;
                                    if (n % 5 != 0 || inside[n])
                                        continue;
                                    var at = new Vector3D(ask[2 * n].X, ask[2 * n].Y, ask[2 * n].Z) + (Vector3D)face * 0.08;
                                    bool kept = KeptOff(new[] { g }, BlocksCamera, at, fall) > 0.5;
                                    if (kept) dry++; else open++;
                                    for (int k = 0; k < 4; k++)
                                    {
                                        bool lets = (k == 3 ? says[0][n].X : says[k][n].Z) >= 0.5f;
                                        if (kept) dryOpen[k] += lets ? 1 : 0; else openDry[k] += lets ? 0 : 1;
                                    }

                                    alone += high == 0f && says[0][n].Z >= 0.5f && says[0][n].X < 0.5f ? 1 : 0;
                                }

                                if (!string.IsNullOrEmpty(folder) && turn == 0)
                                {
                                    Vector4[] was = new Vector4[wide * wide], now = new Vector4[wide * wide];
                                    for (int n = 0; n < wide * wide; n++) { was[n].X = says[1][n].Z; now[n].X = says[0][n].Z; }
                                    Shares(Path.Combine(folder, kind.Replace("'", "").Replace(' ', '-') + "-" + N(high, "0.0") + "m-lean" + N(much, "0.0") + ".png"), was, now, wide);
                                }
                            }

                            if (much > 1f && high < 1f)
                            {
                                worst = Math.Max(worst, 100.0 * openDry[0] / Math.Max(open, 1.0));
                                before = Math.Max(before, 100.0 * openDry[1] / Math.Max(open, 1.0));
                                notWet += alone;
                            }

                            leaks = Math.Max(leaks, 100.0 * dryOpen[0] / Math.Max(dry, 1.0));
                            shut += roomWet[0];
                            Func<double[], double, string> four = (v, of) => N(100.0 * v[0] / Math.Max(of, 1.0), "0.0") + " (without " + N(100.0 * v[1] / Math.Max(of, 1.0), "0.0") + ", step alone " + N(100.0 * v[2] / Math.Max(of, 1.0), "0.0") + (high == 0f ? ", the wet " + N(100.0 * v[3] / Math.Max(of, 1.0), "0.0") : "") + ")";
                            if (Environment.GetEnvironmentVariable("WS_DROPS_ALL") != null)
                                Say("         " + kind + ", " + N(high, "0.0") + " m over it, leaning " + N(much, "0.0") + ": of the open % dry " + four(openDry, open) + (dry > 0 ? "; of the dry % open " + four(dryOpen, dry) : "")
                                + (furnished ? "; places in rooms open " + roomWet[0] + " (without " + roomWet[1] + ", step alone " + roomWet[2] + (high == 0f ? ", the wet " + roomWet[3] : "") + ")" : "") + (high == 0f ? "; open where the wet is dry " + alone : ""));
                        }
                    }

                    good = shut == 0 && (wall || !ship ? worst == before : furnished ? worst < 45.0 && leaks < 20.0 && before > 95.0 : worst == 0.0 && before > 95.0);
                    Judge(good, "a " + kind + ": past 45 degrees at the worst " + N(worst) + "% of what is open is without splashes or drops up to half a metre over it (without those lines " + N(before) + "%)"
                        + (furnished ? "; of what is dry " + N(leaks) + "% gets some; in shut rooms " + shut + " places" : "") + (ship && !wall ? "; " + notWet + " splashes where the wet has none" : ""));
                }
        }
    }
}
