using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The same scene as in ShelterCheck.Stand.cs, but nothing in it is as steady as there: the wind wanders as the weather's own does and as it does for one who walks about, the grids change places in
    // the list, a ship hangs over the deck for a moment, and there is room for coarser places only, over huts with thin walls. tools\wet-check.ps1 -Only standdoubt.
    internal static unsafe partial class ShelterCheck
    {
        // Two huts of walls and a roof a quarter of a block thick, the walls of the one at the outer side of their cells and of the other at the inner side.
        private static readonly Vector3I[] Huts = { new Vector3I(30, 2, 3), new Vector3I(30, 2, 13) };
        private const int HutSide = 7, HutHigh = 4;

        private static ulong WallLayer(int axis, int part)
        {
            ulong made = 0;
            for (int n = 0; n < 64; n++)
                made |= (n >> 2 * axis & 3) == part ? 1UL << n : 0;
            return made;
        }

        private static void StandHuts(Made home)
        {
            for (int h = 0; h < Huts.Length; h++)
                for (int x = 0; x < HutSide; x++)
                    for (int y = 0; y < HutHigh; y++)
                        for (int z = 0; z < HutSide; z++)
                        {
                            int near = h == 0 ? 0 : 3, last = HutSide - 1;
                            ulong parts = (x == 0 ? WallLayer(0, near) : 0) | (x == last ? WallLayer(0, 3 - near) : 0) | (z == 0 ? WallLayer(2, near) : 0) | (z == last ? WallLayer(2, 3 - near) : 0) | (y == HutHigh - 1 ? TopLayer() : 0);
                            if (parts != 0)
                                home.Fill(Huts[h] + new Vector3I(x, y, z), Huts[h] + new Vector3I(x, y, z), parts);
                        }
        }

        private static byte[] DoubtRead(Device device, Buffer from)
        {
            var desc = from.Description;
            desc.Usage = ResourceUsage.Staging;
            desc.BindFlags = BindFlags.None;
            desc.OptionFlags = ResourceOptionFlags.None;
            desc.CpuAccessFlags = CpuAccessFlags.Read;
            using (var back = new Buffer(device, desc))
            {
                device.ImmediateContext.CopyResource(from, back);
                SharpDX.DataBox box = device.ImmediateContext.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var made = new byte[desc.SizeInBytes];
                Marshal.Copy(box.DataPointer, made, 0, made.Length);
                device.ImmediateContext.UnmapSubresource(back, 0);
                return made;
            }
        }

        // What a surface at a place of the first grid, facing so, would read (FallKeptHere, the same sum).
        private static double DoubtHere(byte[] kept, Vector3I dims, int parts, int at, Vector3D cell, Vector3D n)
        {
            int row = (dims.X + 2) * parts + 3 & ~3, layer = row * (dims.Y + 2) * parts;
            cell += n * 0.03125;
            double sum = 0.0, weight = 0.0;
            for (int go = 0; go < 3 && weight < 0.05; go++)
            {
                Vector3D p = Vector3D.Clamp((cell + 1.0) * parts - 0.5, Vector3D.Zero, ((Vector3D)dims + 2.0) * parts - 1.001), low = Vector3D.Floor(p), part = p - low;
                sum = weight = 0.0;
                for (int k = 0; k < 8; k++)
                {
                    byte one = kept[at + (int)low.X + (k & 1) + ((int)low.Y + (k >> 1 & 1)) * row + ((int)low.Z + (k >> 2)) * layer];
                    double by = ((k & 1) == 0 ? 1 - part.X : part.X) * ((k & 2) == 0 ? 1 - part.Y : part.Y) * ((k & 4) == 0 ? 1 - part.Z : part.Z);
                    if (one == 0)
                        continue;
                    weight += by;
                    sum += by * one;
                }
                cell += n * 0.1875;
            }
            return weight < 0.05 ? 0.0 : MathHelper.Clamp((sum / weight - 1.0) / 254.0, 0.0, 1.0);
        }

        // The wettest place on the inside of each hut (walls, the roof's underside, the floor), and the driest on the top of its roof.
        private static string DoubtHuts(byte[] kept, Vector3I dims, int parts, int at, out double wettest)
        {
            wettest = 0.0;
            string said = "";
            for (int h = 0; h < Huts.Length; h++)
            {
                double inset = h == 0 ? 0.25 : 1.0, wall = 0.0, roof = 0.0, floor = 0.0, top = 1.0;
                Vector3D from = (Vector3D)Huts[h];
                for (double a = inset + 0.02; a < HutSide - inset; a += 0.11)
                {
                    for (double y = 0.02; y < HutHigh - 0.25; y += 0.11)
                    {
                        wall = Math.Max(wall, DoubtHere(kept, dims, parts, at, from + new Vector3D(inset, y, a), Vector3D.UnitX));
                        wall = Math.Max(wall, DoubtHere(kept, dims, parts, at, from + new Vector3D(HutSide - inset, y, a), -Vector3D.UnitX));
                        wall = Math.Max(wall, DoubtHere(kept, dims, parts, at, from + new Vector3D(a, y, inset), Vector3D.UnitZ));
                        wall = Math.Max(wall, DoubtHere(kept, dims, parts, at, from + new Vector3D(a, y, HutSide - inset), -Vector3D.UnitZ));
                    }
                    for (double b = inset + 0.02; b < HutSide - inset; b += 0.11)
                    {
                        roof = Math.Max(roof, DoubtHere(kept, dims, parts, at, from + new Vector3D(a, HutHigh - 0.25, b), -Vector3D.UnitY));
                        floor = Math.Max(floor, DoubtHere(kept, dims, parts, at, from + new Vector3D(a, 0, b), Vector3D.UnitY));
                        top = Math.Min(top, DoubtHere(kept, dims, parts, at, from + new Vector3D(a, HutHigh, b), Vector3D.UnitY));
                    }
                }
                wettest = Math.Max(wettest, Math.Max(wall, Math.Max(roof, floor)));
                said += (h == 0 ? "" : "; ") + "thin walls at the " + (h == 0 ? "outer" : "inner") + " side of their cells: walls " + N(wall, "0.00") + ", under the roof " + N(roof, "0.00") + ", floor " + N(floor, "0.00") + ", on the roof at the least " + N(top, "0.00");
            }
            return said;
        }

        private static void WetDoubt(Device device, WetScene scene, Action<int> see, Action<Vector3> goes, Action<float, float> step, Func<int, bool, byte[][]> shot, string folder, int wide, int high, string only)
        {
            FallShadow.State state = scene.State;
            Vector3 up = Vector3.Up;
            string what = only.Length > 10 ? only.Substring(10) : "";
            const float Every = 0.2f, Tick = 0.05f;
            const int Pictures = 300;

            Vector3 Wind(double t, float wind, bool wanders)
            {
                // (By a fifth faster and slower in three quarters of a minute, as the ground under one who walks over hills has it, and four degrees to each side in some minutes, as weather goes round.)
                double turn = wanders ? 4.0 * Math.Sin(t * 2.0 * Math.PI / 300.0) : 0.0, by = wanders ? 1.0 + 0.2 * Math.Sin(t * 2.0 * Math.PI / 45.0) : 1.0;
                return StandAlong((float)(6.0 + turn)) * (float)(wind * by);
            }

            if (what == "" || what == "wander")
                foreach (float wind in new[] { 5f, 12f })
                {
                    Gusts.Strength = StandGusts;
                    // Four means: the old one of the gusty fall, and the new one of the wind without gusts, each in a wind that stands and in one that wanders.
                    var means = new Vector3[3][];
                    for (int k = 0; k < 3; k++)
                    {
                        means[k] = new Vector3[Pictures];
                        bool gusty = k < 2, wanders = k > 0;
                        Vector3 falls = Wind(-600, wind, wanders) - up * 8f, mean = falls;
                        for (int n = (int)(-600f / Tick); n < Pictures * Every / Tick; n++)
                        {
                            Vector3 blows = Wind(n * Tick, wind, wanders);
                            float speed = blows.Length();
                            Vector3 now = gusty ? blows * (Gusts.Speed(speed, (float)StandGust(n * Tick, wind), StandGusts) / speed) - up * 8f : blows - up * 8f;
                            falls = gusty ? falls + (now - falls) * (Tick * 1.5f) : now;
                            mean += (falls - mean) * (1f - (float)Math.Exp(-Tick / (gusty ? 45f : 90f)));
                            if (n >= 0 && n % (int)Math.Round(Every / Tick) == 0)
                                means[k][n / (int)Math.Round(Every / Tick)] = mean;
                        }
                    }
                    foreach (int view in new[] { 0, 1, 2, 3 })
                    {
                        string name = StandViews[view].Name;
                        for (int k = 0; k < 5; k++)
                        {
                            // 0: the sum, given the old gusty mean; 1: the sum, that in a wandering wind; 2: the sum with the new mean, in a wandering wind; 3: the old overlay, its own gusty mean, in a wandering wind;
                            // 4: that one with the new mean, which is what a grid has that there is no room for.
                            Vector3[] by = means[k == 3 ? 1 : k == 4 ? 2 : k];
                            bool old = k >= 3;
                            goes(by[0]);
                            see(view);
                            if (!old)
                            {
                                WetField.Release();
                                RainDirections.Release();
                                for (int n = 0; n < 1600; n++) step(0.25f, 600f);
                            }
                            double sum = 0.0, most = 0.0, much = 0.0, none = 0.0, gone = 0.0;
                            byte[][] first = null, before = null;
                            bool films = !string.IsNullOrEmpty(folder) && k == 2 && wind == 12f && (view == 0 || view == 2);
                            using (StandFilm film = films ? new StandFilm(Path.Combine(folder, "wander-12-" + name.Replace(' ', '-') + ".mp4"), wide, high) : null)
                                for (int n = 0; n < Pictures; n++)
                                {
                                    byte[][] was = null;
                                    if (film != null)
                                    {
                                        goes(means[1][n]);
                                        was = shot(view, true);
                                    }
                                    goes(by[n]);
                                    if (!old) step(Every, 600f);
                                    byte[][] its = shot(view, old);
                                    film?.Add(was, its);
                                    if (n > 0) StandApart(before, its, wide, high, ref sum, ref most, ref much);
                                    first = first ?? its;
                                    before = its;
                                }
                            StandApart(first, before, wide, high, ref none, ref none, ref gone);
                            Say("wind " + N(wind) + ", " + name.PadRight(16) + new[] { "the sum, by the old gusty mean:            ", "the sum, by that in a wandering wind:      ", "the sum, by the mean without gusts, so too:", "the overlay given, in a wandering wind:    ", "the overlay given, by the mean without gusts:" }[k]
                                + " picture to picture " + N(1e5 * sum / (Pictures - 1), "0.00") + " on average, " + N(1e5 * most, "0.00") + " at the most, " + N(much / (Pictures - 1), "0.0000") + "% by over a twentieth; first second to last " + N(gone, "0.00") + "%");
                        }
                    }
                }

            if (what == "" || what == "list")
            {
                // The grids change places in the list twice a second (RainStops.Find may do so), and later a ship hangs over the deck for three seconds.
                Vector3 steady = Wind(0, 12f, false) - up * 8f;
                goes(steady);
                foreach (int view in new[] { 0, 2 })
                {
                    WetField.Release();
                    RainDirections.Release();
                    see(view);
                    for (int n = 0; n < 1600; n++) step(0.25f, 600f);
                    byte[][] first = shot(view, false);
                    double sum = 0.0, most = 0.0, much = 0.0;
                    for (int n = 0; n < 240; n++)
                    {
                        if (n % 2 == 1)
                        {
                            FallShadow.Grid keep = state.Grids[2];
                            state.Grids[2] = state.Grids[3];
                            state.Grids[3] = keep;
                        }
                        step(0.25f, 600f);
                        if (n % 8 == 7)
                            StandApart(first, shot(view, false), wide, high, ref sum, ref most, ref much);
                    }
                    Judge(1e5 * most < 5.0, "two ships that change places in the list twice a second, " + StandViews[view].Name + ": at the most " + N(1e5 * most, "0.00") + " hundred-thousandths of the gloss off");

                    // (And every seventh frame, so that no round is ever done in one go.)
                    most = 0.0;
                    for (int n = 0; n < 600; n++)
                    {
                        FallShadow.Grid keep = state.Grids[2];
                        state.Grids[2] = state.Grids[3];
                        state.Grids[3] = keep;
                        step(7f / 30f, 600f);
                    }
                    goes(Wind(0, 12f, false) - up * 8f);
                    StandApart(first, shot(view, false), wide, high, ref sum, ref most, ref much);
                    Judge(1e5 * most < 5.0, "and every seventh frame: " + N(1e5 * most, "0.00"));

                    FallShadow.Grid ship = state.Grids[2];
                    MatrixD over = MatrixD.Invert(ship.WorldInv);
                    over.Translation = Vector3D.Transform((new Vector3D(16, 8, 33) - 0.5 + (Vector3D)scene.Grids[0].Min) * 2.5, scene.Grids[0].World);
                    ship.WorldInv = MatrixD.Invert(over);
                    FallShadow.Grid stood = state.Grids[2];
                    state.Grids[2] = ship;
                    most = 0.0;
                    for (int n = 0; n < 6; n++) step(0.5f, 600f);
                    double least = 0.0;
                    StandApart(first, shot(view, false), wide, high, ref sum, ref least, ref much);
                    state.Grids[2] = stood;
                    for (int n = 0; n < 40; n++)
                    {
                        step(0.5f, 600f);
                        StandApart(first, shot(view, false), wide, high, ref sum, ref most, ref much);
                    }
                    Say("a ship over the deck for three seconds, " + StandViews[view].Name + ": " + N(1e5 * least, "0.0") + " hundred-thousandths then, " + N(1e5 * most, "0.0") + " at the most in the 20 s after it");
                }
            }

            if (what == "" || what == "coarse")
            {
                Vector3I dims = scene.Grids[0].Dims;
                int whole = WetField.Each;
                foreach (float wind in new[] { 0f, 5f, 12f, -5f, -12f })      // (less than nought: from the other side)
                    foreach (int parts in new[] { 4, 2, 1 })
                    {
                        long Needs(int p) => 2L * ((dims.X + 2) * p + 3 & ~3) * ((dims.Y + 2) * p) * ((dims.Z + 2) * p);
                        WetField.Each = parts == 4 ? whole : (int)Needs(parts) + 16;
                        goes(Wind(0, wind, false) - up * 8f);
                        WetField.Release();
                        RainDirections.Release();
                        see(0);
                        for (int n = 0; n < 1600; n++) step(0.25f, 600f);
                        if (parts == 1)
                        {
                            Judge(WetField.PartsOf(state.Grids[0].Id) == 0, "wind " + N(wind) + ", with room for one place to a block and no more there is none of it, and the surfaces ask the maps");
                            continue;
                        }
                        string said = DoubtHuts(DoubtRead(device, WetField.Kept), dims, WetField.PartsOf(state.Grids[0].Id), WetField.AtOf(state.Grids[0].Id), out double wettest);
                        Judge(wettest < 0.02, "wind " + N(wind) + ", " + WetField.PartsOf(state.Grids[0].Id) + " places to a block: " + said);
                        foreach (int view in new[] { 4, 5 })
                        {
                            byte[][] its = shot(view, false);
                            int worst = 0;
                            for (int n = 0; n < wide * high; n++)
                                if (its[2][n * 4 + 3] != 0)
                                    worst = Math.Max(worst, its[1][n * 4 + 3] - 77);
                            Say("    " + StandViews[view].Name + ": the wettest " + N(worst / 178.0, "0.00"));
                        }
                        foreach (int view in new[] { 0, 2 })
                            WetSave(folder, "coarse-" + parts + "-" + N(wind) + "-" + StandViews[view].Name.Replace(' ', '-'), shot(view, false), wide, high);
                    }
                WetField.Each = whole;
            }
        }
    }
}
