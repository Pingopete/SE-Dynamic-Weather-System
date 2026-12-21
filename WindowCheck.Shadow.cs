using System;
using System.Collections.Generic;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    // The rain shadow on windows (PaneShadow.cs): a made-up house with a wall of windows, half of it under an overhang, in rain from every side; the same shadow as in the
    // game (FallShadow.Ask), the same net and the same drops, without the game and without a graphics card.
    internal static partial class WindowCheck
    {
        private const double Block = 2.5;
        private const float WallAt = 8.75f;                             // where the panes are, metres along X; they look along it
        private static readonly Vector3I HouseDims = new Vector3I(12, 8, 24);

        // The house: a room behind twenty panes side by side and four high, its roof going on two blocks (5 m) past them over the first ten. `over`: how much the roof past the panes stops; nought: none there.
        private static FallShadow.State House(Vector3 fall, Vector3 speed, float over)
        {
            Vector3I dims = HouseDims;
            var blocks = new FallShadow.Blocks { Cells = new ulong[2 * dims.X * dims.Y * dims.Z], X = dims.X, Y = dims.Y, Z = dims.Z };
            for (int z = 0; z < dims.Z; z++)
                for (int y = 0; y < dims.Y; y++)
                    for (int x = 0; x < dims.X; x++)
                    {
                        bool room = z < 20 && y <= 5 && x <= 3, shell = room && (y == 0 || y == 5 || x == 0 || z == 0 || z == 19), roof = y == 5 && z < 10 && (x == 4 || x == 5);
                        for (int part = 0; part < 64; part++)
                        {
                            int level = shell || room && x == 3 && (part & 3) == 3 ? 3 : 0;       // (a pane takes up the outermost quarter of its cell)
                            if (roof && over > 0f && (part >> 2 & 3) == 0)
                                level = over >= 1f ? 3 : BlockCover.Level(over, (x + dims.X * (y + dims.Y * z)) * 64 + part);
                            if (level > 0)
                                BlockCover.Put(blocks.Cells, x + dims.X * (y + dims.Y * z), part, level);
                        }
                    }

            var state = new FallShadow.State { Blocks = blocks, Count = 1 };
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = fall;
            state.Grids[0] = new FallShadow.Grid { Id = 5, WorldInv = MatrixD.Identity, Size = Block, Dims = dims, Velocity = speed };
            return state;
        }

        private static List<PaneShadow.Panes> Windows()
        {
            var pane = new List<Scene.ModelTriangle>();
            foreach (float at in new[] { 0f, -0.05f })
                Quad(pane, new Vector3(at, 0f, 0f), Vector3.Up * 1.25f * (at < 0f ? -1f : 1f), Vector3.Backward * 1.25f, true);
            Scene.GlassPlace[] places = Scene.PlacesOn(pane);
            var items = new List<Scene.GlassItem>();
            for (int z = 0; z < 20; z++)
                for (int y = 1; y < 5; y++)
                {
                    var middle = new Vector3(WallAt, (float)(y * Block), (float)(z * Block));
                    items.Add(new Scene.GlassItem { Water = new PaneWater(), Centre = middle, Radius = 1.8f, Faces = new[] { Vector3.Right }, Places = places, At = Matrix.CreateTranslation(middle) });
                }

            return new List<PaneShadow.Panes> { new PaneShadow.Panes { Grid = 5, Items = items.ToArray(), Own = true } };
        }

        private static readonly bool[] WideWall = { true, false, false, true, false, false, true, false, false };

        private static void Goes(PaneShadow net, FallShadow.State state, float seconds, bool[] wanted = null)
        {
            FallShadow.Asker now = FallShadow.Ask(state, MatrixD.Identity, FallShadow.Falling, 5), lasting = FallShadow.Ask(state, MatrixD.Identity, FallShadow.Lasting, 5);
            for (int i = 0; i < Math.Max((int)(seconds * 60f + 0.5f), 1); i++)
                net.Step(now, lasting, seconds > 0f ? 1f / 60f : 0f, 0.3f, wanted ?? WideWall);
        }

        // The share that is shown, at a place on the wall: (of the fall, of fall and spray).
        private static Vector2 Shown(PaneShadow net, float y, float z)
        {
            uint texel = net.TexelAt(new Vector3(WallAt - 0.02f, y, z), Vector3.Right);
            return new Vector2((texel & 255) / 255f, (texel >> 8 & 255) / 255f);
        }

        // The height of the edge on one upright line of the wall: how much of it is wet, from the sill (1.25 m) up to the roof (11.25 m).
        private static float Wet(PaneShadow net, float z)
        {
            float wet = 0f;
            for (float y = 1.5f; y < 11.25f; y += 0.5f)
                wet += 0.5f * Shown(net, y, z).Y;
            return wet;
        }

        private static void Shadows()
        {
            Say("The rain shadow on a wall of windows, 10 m high, half of it under an overhang that goes 5 m out:");
            List<PaneShadow.Panes> windows = Windows();
            Say("      a window of 2.5 m square asks at " + windows[0].Items[0].Places.Length + " places, in so many cells of half a metre: " + CellsOf(windows[0].Items[0]));
            var eye = new Vector3(12f, 5f, 24f);        // before the middle of it, where the overhang ends

            // Straight down, and blown onto the glass: the dry place reaches down from the overhang by its depth over the slant of the rain.
            foreach (float[] way in new[] { new[] { 0f, 0f }, new[] { 3f, 0f }, new[] { 6f, 0f }, new[] { 12f, 0f }, new[] { 0f, 12f } })
            {
                var net = new PaneShadow();
                net.Follow(5, windows, eye);
                FallShadow.State state = House(new Vector3(-way[0], -8f, 0f), new Vector3(way[1], 0f, 0f), 1f);
                Goes(net, state, 6f);
                float onto = way[0] + way[1], dry = onto > 0f ? Math.Min(5f * 8f / onto, 10f) : 10f, under = Wet(net, 18f), open = Wet(net, 32f);
                Judge(open > 9.5f && Math.Abs(under - (10f - dry)) < 0.7f, (way[1] > 0f ? "the house going at 12 m/s through still rain" : "wind onto it " + N(way[0]) + " m/s") + ": wet below " + N(under + 1.25, "0.0") + " m under the overhang (by its slant: " + N(11.25 - dry, "0.0") + "), in the open all of " + N(open, "0.0") + " m");
            }

            // From the side: the edge slants along the wall.
            {
                var net = new PaneShadow();
                net.Follow(5, windows, eye);
                Goes(net, House(new Vector3(-2f, -8f, -8f), Vector3.Zero, 1f), 6f);
                float high = EdgeAlong(net, 10f), low = EdgeAlong(net, 4f);
                Judge(high - low > 3f && high - low < 9f, "wind along the wall: the dry place begins at " + N(high, "0.0") + " m along it at 10 m up and at " + N(low, "0.0") + " at 4 m: it slants with the rain");
            }

            // The room itself is dry whatever blows, as are panes on its far side; and glass in the lee in the open keeps its spray.
            {
                var net = new PaneShadow();
                net.Follow(5, windows, eye);
                Goes(net, House(new Vector3(9f, -8f, 0f), Vector3.Zero, 0f), 3f);
                Vector2 lee = Shown(net, 5f, 25f);
                Judge(lee.X < 0.05f && lee.Y > 0.95f, "rain from behind the house: on the panes in its lee " + N(lee.X) + " of the fall and " + N(lee.Y) + " of the spray (the window does not stand in its own way, and the house does)");
                net = new PaneShadow();
                net.Follow(5, windows, eye);
                Goes(net, House(new Vector3(0f, -8f, 0f), Vector3.Zero, 0f), 3f);
                Judge(Shown(net, 10.5f, 25f).Y > 0.95f && Shown(net, 2f, 25f).Y > 0.95f, "no overhang, rain straight down: all of it, from " + N(Shown(net, 2f, 25f).Y) + " at the sill to " + N(Shown(net, 10.5f, 25f).Y) + " right under the edge of the roof");
            }

            // Open work over it.
            foreach (float cover in new[] { 0.25f, 0.6f })
            {
                var net = new PaneShadow();
                net.Follow(5, windows, eye);
                Goes(net, House(new Vector3(-0.8f, -8f, 0f), Vector3.Zero, cover), 12f);
                float sum = 0f;
                for (float z = 12f; z < 20f; z += 0.5f)
                    for (float y = 3f; y < 10f; y += 0.5f)
                        sum += Shown(net, y, z).Y / (16f * 14f);
                Judge(Math.Abs(sum - (1f - cover)) < 0.13f, "under open work that stops " + N(cover) + " of the rain: " + N(sum) + " of it gets to the glass");
            }

            // The blocks come to be known a moment late, and are gone for a moment.
            {
                var net = new PaneShadow();
                net.Follow(5, windows, eye);
                var none = new FallShadow.State();
                FallShadow.State state = House(new Vector3(0f, -8f, 0f), Vector3.Zero, 1f);
                Goes(net, none, 0.5f);
                uint before = net.TexelAt(new Vector3(WallAt - 0.02f, 5f, 20f), Vector3.Right);
                bool early = net.Anew;
                Goes(net, state, 0f);
                bool anew = net.Anew;
                float under = Shown(net, 5f, 20f).Y, open = Shown(net, 5f, 30f).Y;
                net.Anew = false;
                Goes(net, state, 1f);
                Goes(net, none, 2f);
                bool stays = (net.TexelAt(new Vector3(WallAt - 0.02f, 5f, 20f), Vector3.Right) >> 16 & 255u) == 255u;
                Goes(net, state, 0.5f);
                bool again = net.Anew;
                Goes(net, none, 5f);
                bool gone = net.TexelAt(new Vector3(WallAt - 0.02f, 5f, 20f), Vector3.Right) == 0u;
                Judge(before == 0u && !early && anew && under < 0.05f && open > 0.95f && stays && !again && gone, "the blocks known half a second late: nothing said till then, and then at once " + N(under) + " under the roof and " + N(open) + " beside it, the drops laid again" + (anew ? "" : " (NOT)") + "; the blocks gone for two seconds: " + (stays && !again ? "it stays" : "it does NOT stay") + "; for good: " + (gone ? "nothing is said any more" : "it goes on"));
            }

            ReturnsToGlass(eye);
            EmptyGlassSpace();
            OnTheDrops(windows, eye);
            Dries(windows);
            Walks(windows);
            Costs(windows, eye);
            Stops();
        }

        private static int CellsOf(Scene.GlassItem item)
        {
            var cells = new HashSet<Vector3I>();
            foreach (Scene.GlassPlace place in item.Places)
            {
                Vector3 at = Vector3.Transform(place.At, item.At) / PaneShadow.Cell;
                cells.Add(new Vector3I((int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z)));
            }

            return cells.Count;
        }

        private static float EdgeAlong(PaneShadow net, float y)
        {
            float dry = 0f;
            for (float z = 10f; z < 38f; z += 0.5f)
                dry += 0.5f * (1f - Shown(net, y, z).Y);
            return 10f + dry;
        }

        private static void Part(DropSim.Plane plane, float y0, float y1, float z0, float z1, float scale, out float many, out float water)
        {
            many = water = 0f;
            for (int i = 0; i < plane.Used; i++)
            {
                float r = plane.Sitting[i].R, y = plane.Sitting[i].X * scale, z = plane.Sitting[i].Y * scale;
                if (r <= 0f || y < y0 || y >= y1 || z < z0 || z >= z1)
                    continue;
                many++;
                water += r * r * r * 1e9f;
            }

            float area = (y1 - y0) * (z1 - z0);
            many /= area;
            water /= area;
        }

        private static void ReturnsToGlass(Vector3 eye)
        {
            var glass = Windows();
            var net = new PaneShadow();
            var rain = new Vector3(0, -8, 0);
            var open = House(rain, Vector3.Zero, 0f);
            var shut = House(rain, Vector3.Zero, 1f);
            var paths = new RainPaths(HouseDims);
            while (!paths.Step(shut.Blocks, 0, long.MaxValue)) { }
            var reference = FallShadow.Ask(shut, MatrixD.Identity, FallShadow.Falling, 5);
            shut.Grids[0].Paths = paths.Ready;
            var cached = FallShadow.Ask(shut, MatrixD.Identity, FallShadow.Falling, 5);
            int differences = 0;
            for (int i = 0; i < 8192; i++)
            {
                var p = new Vector3(WallAt, 1.5f + (i % 70) * 0.13f, 0.01f + (i % 300) * 0.15f);
                var way = new Vector3(i % 23 - 11, -8, i % 9 - 4);
                if (reference.ReachesBy(p, Vector3.Right, way, false) != cached.ReachesBy(p, Vector3.Right, way, false))
                    differences++;
            }
            Judge(differences == 0, "window exposure in 8192 winds and positions matches uncached checks, differences " + differences);
            net.Follow(5, glass, eye, true);
            Goes(net, open, 1f);
            net.Follow(5, glass, eye + Vector3.Right * 70f, true);
            Goes(net, shut, 3f);
            net.Follow(5, glass, eye, true);
            Goes(net, shut, 0f);
            float left = Shown(net, 5f, 15f).Y;
            int column = 10 + 30 * PaneShadow.Side;
            Judge(left > 0.68f && left < 0.9f && net.Late(6)[column] > 0.68f && net.Now(6)[column] == 0f,
                "return under a solid roof keeps " + N(left) + " of the old water but admits no new drops");
            DropSim.Main.Clear();
            DropSim.Inputs input = Owner(1f, rain);
            input.Camera = eye;
            input.Wanted = WideWall;
            input.Kept = net;
            input.Soaked = 900f;
            for (int i = 0; i < 4; i++)
                DropSim.Move(DropSim.Main, ref input);
            Part(DropSim.Main.Planes[6], 4f, 6f, 14f, 16f, DropSim.Scales[2], out float carried, out _);
            Judge(carried > 0, "wet pane back inside the hangar is seeded with physical drops, per square metre " + N(carried));
            DropSim.Main.Clear();
            net.Follow(5, Windows(), eye, true);
            Goes(net, shut, 0f);
            Judge(Shown(net, 5f, 15f).Y == 0f, "replacement glass at the same location does not inherit old water");
            net.Follow(5, glass, eye + Vector3.Right * 70f);
            Goes(net, shut, 75f);
            net.Follow(5, glass, eye);
            Goes(net, shut, 0f);
            Judge(Shown(net, 5f, 15f).Y == 0f && Shown(net, 5f, 32f).Y > 0.95f,
                "long absences recover local exposure, dry below the roof and wet outside");
        }

        private static void EmptyGlassSpace()
        {
            // One pane straddling the 32 m wrap. Compare masks including its
            // filtering ring, then simulate a sustained storm on the far map.
            var pane = Windows()[0].Items[53];
            var glass = new List<PaneShadow.Panes> { new PaneShadow.Panes { Grid = 5, Own = true, Items = new[] { pane } } };
            Vector3 eye = pane.Centre + Vector3.Right * 8f, fall = new Vector3(-6f, -8f, 2f);
            var state = House(fall, Vector3.Zero, 0f);
            var wanted = new bool[9];
            wanted[6] = true;
            var nets = new[] { new PaneShadow(), new PaneShadow() };
            var times = new double[2];
            var counts = new int[2];
            var density = new float[2];
            var coverage = new float[2];
            const int storms = 8;
            for (int pass = 0; pass < nets.Length; pass++)
            {
                PaneShadow net = nets[pass];
                net.Follow(5, glass, eye, pass == 1);
                Goes(net, state, 0f);
                DropSim.Inputs input = Owner(1f, fall);
                input.Camera = eye;
                input.Wanted = wanted;
                input.Kept = net;
                input.Soaked = 900f;
                // A single run can sweep much of this small pane. Sample a
                // number of independent initial distributions and their runoff.
                var watch = new Stopwatch();
                for (int storm = 0; storm < storms; storm++)
                {
                    DropSim.Main.Clear();
                    for (int i = 0; i < 120; i++)
                        DropSim.Move(DropSim.Main, ref input);
                    for (int sample = 0; sample < 12; sample++)
                    {
                        watch.Start();
                        for (int i = 0; i < 30; i++)
                            DropSim.Move(DropSim.Main, ref input);
                        watch.Stop();
                        Part(DropSim.Main.Planes[6], 4f, 6f, 31.5f, 33.5f, DropSim.Scales[2], out float beads, out float water);
                        density[pass] += beads / (12 * storms);
                        coverage[pass] += water / (12 * storms);
                    }
                    counts[pass] += DropSim.DropCount;
                }
                times[pass] = watch.Elapsed.TotalMilliseconds / (360 * storms);
                counts[pass] /= storms;
            }
            DropSim.Main.Clear();
            int changed = 0;
            for (int i = 0; i < PaneShadow.Side * PaneShadow.Side; i++)
            {
                bool near = Math.Abs(i % 64 - 10) <= 4 && (i / 64 <= 5 || i / 64 >= 61);
                for (int map = 0; map <= 6; map += 3)
                    if ((near || map == 0) && (nets[0].Now(map)[i] != nets[1].Now(map)[i] || nets[0].Late(map)[i] != nets[1].Late(map)[i]))
                        changed++;
            }
            Judge(changed == 0 && nets[1].Open(6) < 0.15f && nets[0].Open(6) > 0.9f, "glass and interpolation ring across the map seam, plus the whole close map, changed samples " + changed);
            Judge(counts[1] < counts[0] / 3 && density[0] > 0 && Math.Abs(density[1] / density[0] - 1f) < 0.2f && Math.Abs(coverage[1] / coverage[0] - 1f) < 0.2f,
                "isolated window, far map, full / glass only: " + counts[0] + " / " + counts[1] + " drops, " + N(density[0]) + " / " + N(density[1]) + " per square metre on glass, relative water " + N(coverage[1] / coverage[0]) + ", " + N(times[0], "0.000") + " / " + N(times[1], "0.000") + " ms per step");
            nets[1].Follow(5, glass, eye, false);
            Goes(nets[1], state, 0f);
            Judge(nets[1].Open(6) > 0.9f, "leaving glass-only mode restores the whole square");
        }

        // The same house, the drops themselves: on the second set of maps, which covers five metres each way.
        private static void OnTheDrops(List<PaneShadow.Panes> windows, Vector3 eye)
        {
            Say("The drops on it (wind onto the glass 6 m/s: dry above 4.6 m under the overhang), to a square metre:");
            float scale = DropSim.Scales[1];
            var fall = new Vector3(-6f, -8f, 0f);
            FallShadow.State state = House(fall, Vector3.Zero, 1f);
            foreach (bool found in new[] { false, true })
            {
                var net = new PaneShadow();
                net.Follow(5, windows, eye);
                Goes(net, state, 0f);
                DropSim.Main.Clear();
                DropSim.Inputs input = Owner(1f, fall);
                input.Camera = eye;
                input.Wanted = WideWall;
                input.Kept = net;
                input.Soaked = found ? 900f : 0f;
                DropSim.Plane wall = DropSim.Main.Planes[3];
                for (int i = 0; i < (found ? 4 : 60 * 40); i++)
                {
                    Goes(net, state, 1f / 60f);
                    DropSim.Move(DropSim.Main, ref input);
                }

                Part(wall, 6f, 9.5f, 20f, 23f, scale, out float dry, out _);
                Part(wall, 1f, 3.8f, 20f, 23f, scale, out float below, out _);
                Part(wall, 6f, 9.5f, 25.5f, 28.5f, scale, out float open, out _);
                Judge(open > 100f && dry < open * 0.04f && below > open * 0.6f && below < open * 1.5f, (found ? "a wall one comes up to after a minute of rain, at the first steps" : "forty seconds of rain run through") + ": " + N(dry, "0") + " in the dry place, " + N(below, "0") + " under its edge, " + N(open, "0") + " beside the overhang");
            }

            foreach (float cover in new[] { 0.6f })
            {
                // (Under open work fewer land; those there are have longer to grow, so there are not fewer in proportion.)
                var straight = new Vector3(-1f, -8f, 0f);
                FallShadow.State work = House(straight, Vector3.Zero, cover);
                var net = new PaneShadow();
                net.Follow(5, windows, eye);
                Goes(net, work, 0f);
                DropSim.Main.Clear();
                DropSim.Inputs input = Owner(1f, straight);
                input.Camera = eye;
                input.Wanted = WideWall;
                input.Kept = net;
                for (int i = 0; i < 60 * 10; i++)
                {
                    Goes(net, work, 1f / 60f);
                    DropSim.Move(DropSim.Main, ref input);
                }

                Part(DropSim.Main.Planes[3], 1f, 9f, 20f, 23f, scale, out float under, out _);
                Part(DropSim.Main.Planes[3], 1f, 9f, 25.5f, 28.5f, scale, out float open, out _);
                Judge(under > open * 0.15f && under < open * 0.7f, "ten seconds of rain under open work that stops " + N(cover) + ": " + N(under, "0") + ", beside it " + N(open, "0"));
            }
        }

        // For looking at: every drop on the wall after so many seconds, in four kinds of wind, as lines of "which, along, up, radius" in metres.
        private static void Lists(string path)
        {
            var eye = new Vector3(12f, 5f, 24f);
            List<PaneShadow.Panes> windows = Windows();
            using (var to = new System.IO.StreamWriter(path))
                for (int which = 0; which < 4; which++)
                {
                    Vector3 fall = new[] { new Vector3(0f, -8f, 0f), new Vector3(-6f, -8f, 0f), new Vector3(-12f, -8f, 0f), new Vector3(-3f, -8f, -8f) }[which];
                    FallShadow.State state = House(fall, Vector3.Zero, 1f);
                    var net = new PaneShadow();
                    net.Follow(5, windows, eye);
                    DropSim.Main.Clear();
                    DropSim.Inputs input = Owner(1f, fall);
                    input.Camera = eye;
                    input.Wanted = WideWall;
                    input.Kept = net;
                    input.Soaked = 900f;
                    for (int i = 0; i < 60 * 8; i++)
                    {
                        Goes(net, state, 1f / 60f);
                        DropSim.Move(DropSim.Main, ref input);
                    }

                    DropSim.Plane wall = DropSim.Main.Planes[3];
                    float scale = DropSim.Scales[1];
                    for (int i = 0; i < wall.Used; i++)
                        if (wall.Sitting[i].R > 0f)
                            to.WriteLine(which + " " + N(wall.Sitting[i].Y * scale, "0.0000") + " " + N(wall.Sitting[i].X * scale, "0.0000") + " " + N(wall.Sitting[i].R * scale, "0.00000"));
                    for (int i = 0; i < wall.MovingCount; i++)
                        to.WriteLine(which + " " + N(wall.Moving[i].Y * scale, "0.0000") + " " + N(wall.Moving[i].X * scale, "0.0000") + " " + N(wall.Moving[i].R * scale, "0.00000"));
                }

            Say("  ok     the drops are in " + path);
        }

        // The wind turns, and what was wet comes to lie in the dry place: it dries, and is not wiped.
        private static void Dries(List<PaneShadow.Panes> windows)
        {
            var eye = new Vector3(10f, 5f, 15f);
            var fall = new Vector3(-14f, -8f, 0f);
            FallShadow.State wet = House(fall, Vector3.Zero, 1f), dry = House(new Vector3(0f, -8f, 0f), Vector3.Zero, 1f);
            var net = new PaneShadow();
            net.Follow(5, windows, eye);
            Goes(net, wet, 0f);
            DropSim.Main.Clear();
            DropSim.Inputs input = Owner(1f, fall);
            input.Camera = eye;
            input.Wanted = WideWall;
            input.Kept = net;
            input.Soaked = 900f;
            for (int i = 0; i < 120; i++)
            {
                Goes(net, wet, 1f / 60f);
                DropSim.Move(DropSim.Main, ref input);
            }

            DropSim.Plane wall = DropSim.Main.Planes[0];
            int had = wall.Count;
            float share = Shown(net, 5f, 15f).Y;
            input.Fall = new Vector3(0f, -8f, 0f);
            string said = had + " drops, share shown " + N(share);
            float most = 0f;
            int before = had, after2 = 0, after30 = 0;
            for (int i = 1; i <= 60 * 30; i++)
            {
                Goes(net, dry, 1f / 60f);
                DropSim.Move(DropSim.Main, ref input);
                if (i % 6 == 0)
                {
                    most = Math.Max(most, (before - wall.Count) / (float)had);
                    before = wall.Count;
                }

                if (i == 120) after2 = wall.Count;
                if (i == 120 || i == 480 || i == 1800)
                    said += "; after " + i / 60 + " s " + wall.Count + ", " + N(Shown(net, 5f, 15f).Y);
                if (i == 1800) after30 = wall.Count;
            }

            Judge(after2 > had * 0.25f && after30 < had * 0.02f && most < 0.15f, "the wind drops and a wet pane comes to be dry: " + said + " (the most that went in a tenth of a second: " + N(most * 100f, "0.0") + " %)");

            // And with nothing in the way, the same when the rain is over.
            DropSim.Main.Clear();
            input.Kept = null;
            input.Fall = fall;
            for (int i = 0; i < 120; i++)
                DropSim.Move(DropSim.Main, ref input);
            int full = wall.Count;
            input.Level = 0f;
            for (int i = 0; i < 120; i++)
                DropSim.Move(DropSim.Main, ref input);
            int two = wall.Count;
            for (int i = 0; i < 360; i++)
                DropSim.Move(DropSim.Main, ref input);
            Say("      for comparing, the rain over in the open: " + full + " drops, after 2 s " + two + ", after 8 s " + wall.Count);
        }

        // Along the windows, out from under the overhang into the rain: the glass that comes into the near square is as wet as it should be.
        private static void Walks(List<PaneShadow.Panes> windows)
        {
            var fall = new Vector3(0f, -8f, 0f);
            FallShadow.State state = House(fall, Vector3.Zero, 1f);
            var eye = new Vector3(10f, 5f, 12f);
            var net = new PaneShadow();
            net.Follow(5, windows, eye);
            Goes(net, state, 0f);
            DropSim.Main.Clear();
            DropSim.Inputs input = Owner(1f, fall);
            input.Wanted = WideWall;
            input.Kept = net;
            input.Soaked = 900f;
            input.Camera = eye;
            for (int i = 0; i < 60; i++)
            {
                Goes(net, state, 1f / 60f);
                DropSim.Move(DropSim.Main, ref input);
            }

            DropSim.Plane wall = DropSim.Main.Planes[0];
            int under = wall.Count;
            int least = int.MaxValue;
            for (int i = 0; i < 60 * 12; i++)
            {
                input.Camera += new Vector3(0f, 0f, 1.5f / 60f);
                net.Follow(5, windows, input.Camera);
                Goes(net, state, 1f / 60f);
                DropSim.Move(DropSim.Main, ref input);
                if (input.Camera.Z > 24.5f && input.Camera.Z < 25.5f)
                {
                    Part(wall, 3.5f, 6.5f, 25f, input.Camera.Z + 1.7f, 1f, out float new_, out _);
                    least = Math.Min(least, (int)new_);
                }
            }

            int open = wall.Count;
            Judge(under < 100 && open > 4000 && least > open / 13.7f * 0.4f, "walking out from under the overhang: " + under + " drops on the near map under it, " + open + " in the open; on the glass that just came into it at the least " + least + " to a square metre, in the open " + N(open / 13.7f, "0"));
        }

        private static void Costs(List<PaneShadow.Panes> windows, Vector3 eye)
        {
            FallShadow.State state = House(new Vector3(-6f, -8f, 2f), Vector3.Zero, 1f);
            // (Six grids about, the house itself and five more like it round the yard.)
            for (int n = 1; n < 6; n++)
            {
                state.Grids[n] = state.Grids[0];
                state.Grids[n].Id = 100 + n;
                state.Grids[n].WorldInv = MatrixD.Invert(MatrixD.CreateTranslation(n * 40.0, 0.0, 0.0));
            }

            state.Count = 6;
            var net = new PaneShadow();
            var watch = Stopwatch.StartNew();
            net.Follow(5, windows, eye);
            double follow = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            Goes(net, state, 0f);
            double first = watch.Elapsed.TotalMilliseconds;
            Goes(net, state, 2f);
            watch.Restart();
            Goes(net, state, 10f);
            double step = watch.Elapsed.TotalMilliseconds / 600;

            // (And the drops where nothing is kept off, so that there are as many with it as without.)
            var clear = new PaneShadow();
            clear.Follow(5, windows, eye);
            Goes(clear, House(new Vector3(-6f, -8f, 2f), Vector3.Zero, 0f), 0f);
            var bounded = new PaneShadow();
            bounded.Follow(5, windows, eye, true);
            Goes(bounded, state, 0f);
            Goes(bounded, state, 12f);
            double[] drops = new double[4];
            int[] counts = new int[4];
            float[] wet = new float[4], dry = new float[4];
            for (int turn = 0; turn < 4; turn++)
            {
                DropSim.Main.Clear();
                DropSim.Inputs input = Owner(1f, new Vector3(-6f, -8f, 2f));
                input.Camera = eye;
                input.Wanted = WideWall;
                input.Kept = turn == 1 ? net : turn == 2 ? clear : turn == 3 ? bounded : null;
                input.Soaked = 900f;
                for (int i = 0; i < 120; i++)
                    DropSim.Move(DropSim.Main, ref input);
                watch.Restart();
                for (int i = 0; i < 600; i++)
                    DropSim.Move(DropSim.Main, ref input);
                drops[turn] = watch.Elapsed.TotalMilliseconds / 600;
                counts[turn] = DropSim.DropCount;
                Part(DropSim.Main.Planes[6], 3f, 10f, 31f, 37f, DropSim.Scales[2], out wet[turn], out _);
                Part(DropSim.Main.Planes[6], 7f, 10f, 11f, 17f, DropSim.Scales[2], out dry[turn], out _);
            }

            Judge(wet[1] > 0f && Math.Abs(wet[3] / wet[1] - 1f) < 0.2f && dry[3] < 0.05f * wet[3],
                "80 panes under a partial roof, three maps, full / glass only: " + counts[1] + " / " + counts[3] + " drops, " + N(drops[1], "0.000") + " / " + N(drops[3], "0.000") + " ms per step, per square metre outside " + N(wet[1]) + " / " + N(wet[3]) + ", sheltered " + N(dry[1]) + " / " + N(dry[3]));

            Judge(step < 0.3 && first < 12.0, "cost, 80 windows and six grids: " + net.Count + " cells of glass; the net " + N(step, "0.000") + " ms a step, found " + N(follow, "0.0") + " ms and first asked " + N(first, "0.0") + " ms once; the drops of three maps " + N(drops[1], "0.00") + " ms a step under the overhang, " + N(drops[2], "0.00") + " with nothing kept off, " + N(drops[0], "0.00") + " without it");
            DropSim.Main.Clear();
        }

        // An error in it stops it alone.
        private static void Stops()
        {
            var frame = new Scene.Frame { Glass = new Scene.GlassList[0] };
            float was = Sky.TestFault;
            Sky.TestFault = Faults.GlassShadow.Number;
            Sky.TestFaultTimes = 1f;
            PaneShadow got = PaneShadow.For(null, frame, 0, Vector3.Zero, 0.01f, 0.3f, WideWall);
            Sky.TestFault = was;
            Judge(got == null && Faults.GlassShadow.Stopped && Faults.Count == 1, "an error in it: " + Faults.Brief(Faults.GlassShadow) + " Nothing else stopped, and the drops go on without it");
            Faults.Retry(Faults.GlassShadow);
        }
    }
}
