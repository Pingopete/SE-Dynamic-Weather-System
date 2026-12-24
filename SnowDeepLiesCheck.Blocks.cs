using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRage.Game.Models;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The depth when something is set into the snow, taken away, lands and leaves (tools\snow3d-lies-check.ps1 -What blocks; docs-research/refactor/snow3d/BLOCKS.md): through the same steps as in the game, over
    // made-up ground, with made-up grids and with the game's own models.
    internal static partial class SnowDeepLiesCheck
    {
        private static Device _device;
        private static DeviceContext _c;
        private static SnowFrame _at;

        private static void Frames(int count)
        {
            for (int n = 0; n < count; n++) { _at.Number++; SnowDeepLies.Step(_device, _c, _at); }
        }

        private static SnowDeepPrintsCheck.MadeGrid Grid(Vector3 corner, double size, int x, int y, int z, bool mobile = false)
        {
            var world = MatrixD.CreateWorld(Vector3D.Zero, (Vector3D)_at.North, (Vector3D)_at.Up);     // (its X is the frame's east, its Y up, its Z south)
            world.Translation = _at.Out(corner);
            return new SnowDeepPrintsCheck.MadeGrid(world, size, new Vector3I(x, y, z)) { Mobile = mobile };
        }

        private static void Stand(params SnowDeepPrintsCheck.MadeGrid[] grids) => Stand(null, grids);

        // `shapes`: the same object as long as a grid has not been built on.
        private static void Stand(object[] shapes, params SnowDeepPrintsCheck.MadeGrid[] grids)
        {
            FallShadow.State state = SnowDeepPrintsCheck.StateOf(_at.Camera, grids);
            for (int way = 0; way < state.Goes.Length; way++) state.Goes[way] = -8f * _at.Up;
            for (int n = 0; shapes != null && n < grids.Length; n++) state.Grids[n].Occupied = (int[])shapes[n];
            FallShadow.Made = state;
            FallShadow.Send(_device, _c, state);
        }

        private static float[] Now() => Read(_device, _c, SnowDeepLies.View)[0];
        internal static float Of(float[] map, float x, float y) => map[(((int)Math.Floor(x / 0.25f) & 255) + ((int)Math.Floor(y / 0.25f) & 255) * 256) * 2];
        internal static float[] LiesAll(Device device, DeviceContext context) => Read(device, context, SnowDeepLies.View)[0];

        // How bare the painted snow is to be there (SnowDeepLies.BareView).
        private static float Bare(float x, float y)
        {
            using (var picture = SnowDeepLies.BareView.ResourceAs<Texture2D>())
            {
                Texture2DDescription form = picture.Description;
                form.Usage = ResourceUsage.Staging; form.BindFlags = BindFlags.None; form.CpuAccessFlags = CpuAccessFlags.Read;
                using (var read = new Texture2D(_device, form))
                {
                    _c.CopyResource(picture, read);
                    var one = new float[1];
                    SharpDX.DataBox box = _c.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    Marshal.Copy(box.DataPointer + ((int)Math.Floor(y / 0.25f) & 255) * box.RowPitch + ((int)Math.Floor(x / 0.25f) & 255) * 4, one, 0, 1);
                    _c.UnmapSubresource(read, 0);
                    return one[0];
                }
            }
        }

        private static string Cm(params float[] all) => string.Join(" ", all.Select(v => F(100 * v)));

        // The made-up ground's heights, in cells of 20 cm.
        internal static float[] GroundMap(Device device, DeviceContext context)
        {
            using (var picture = SnowDeepGround.View.ResourceAs<Texture2D>())
            {
                Texture2DDescription form = picture.Description;
                var back = new float[512 * 512];
                form.Usage = ResourceUsage.Staging; form.BindFlags = BindFlags.None; form.CpuAccessFlags = CpuAccessFlags.Read;
                using (var read = new Texture2D(device, form))
                {
                    context.CopyResource(picture, read);
                    SharpDX.DataBox box = context.MapSubresource(read, 2, MapMode.Read, MapFlags.None);
                    for (int y = 0; y < 512; y++) System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, back, y * 512, 512);
                    context.UnmapSubresource(read, 2);
                }

                return back;
            }
        }

        private static bool Equal(float[] one, float[] two, out float most)
        {
            most = 0f;
            for (int n = 0; n < one.Length; n += 2) most = Math.Max(most, Math.Abs(one[n] - two[n]));
            return most < 0.002f;
        }

        private static void Blocks(bool hardware)
        {
            WeatherState.Snow3DOwn = 0f;        // (every height here is held against what fell)
            _at = SnowDeepCheck.Frame(new Vector3(0f, 0f, 1.7f), 20f, 25f, 1920, 1080);
            using (_device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                _c = _device.ImmediateContext;
                SnowDeepLies.MadeUp = true;
                SnowDeepLies.Release();
                SnowDeepStubs.Fill(_device, _c, _at, "gdp");
                float low = (float)(_at.Origin - _at.Middle).Length() - 500f;
                var table = new GroundRecord.DeepTable { Frame = _at, FirstX = -20, FirstY = -20, FirstZ = 10, StepUp = 35f, LowRadius = low, Changed = 1, Lies = new Vector4[41 * 41 * 16] };
                for (int n = 0; n < table.Lies.Length; n++) table.Lies[n] = new Vector4(0.6f, 1f, 0.3f, 0.6f);
                SnowDeepLies.TestHand(table);
                Stand();
                // (The made-up ground is told to the shader by its own numbers.)
                Frames(40);
                Expect("the map is whole", SnowDeepLies.Ready);
                float[] bare = Now();
                float[] high = GroundMap(_device, _c);
                float High(float x, float y) => high[((int)Math.Floor(x / 0.2f) & 511) + ((int)Math.Floor(y / 0.2f) & 511) * 512];
                // As even a place as there is within reach.
                Vector2 even = Vector2.Zero; float least = 1e9f;
                for (float y = -18f; y <= 18f; y += 1f)
                    for (float x = -18f; x <= 18f; x += 1f)
                    {
                        float a = 1e9f, b = -1e9f;
                        for (float v = -4f; v <= 4f; v += 1f) for (float u = -4f; u <= 4f; u += 1f) { float h = High(x + u, y + v); a = Math.Min(a, h); b = Math.Max(b, h); }
                        if (b - a < least && Of(bare, x, y) > 0.4f) { least = b - a; even = new Vector2(x, y); }
                    }

                float px = even.X, py = even.Y, ground = High(px, py);
                _say("  the place: " + F(px) + " " + F(py) + ", uneven by " + F(100 * least) + " cm over 8 m; the snow there " + F(100 * Of(bare, px, py)) + " cm");

                // ---- a block set in: a slab of 2.5 m next to one that stands there already
                SnowDeepPrintsCheck.MadeGrid Base(bool more, bool roof = false)
                {
                    SnowDeepPrintsCheck.MadeGrid g = Grid(new Vector3(px - 1.25f, py + 1.25f, ground - 0.1f), 2.5, 6, 3, 6);
                    g.Box(new Vector3(12.5f, 0f, 12.5f), new Vector3(15f, 2.5f, 15f));
                    if (more) g.Box(Vector3.Zero, new Vector3(2.5f, 2.5f, 2.5f));
                    if (roof) g.Box(new Vector3(0f, 5f, 0f), new Vector3(15f, 5.625f, 15f));
                    return g;
                }

                var shape = new int[1];
                Stand(new object[] { shape }, Base(false)); Frames(24);
                float[] before = Now();
                Expect("a grid with a block far from here takes nothing here", Of(before, px, py) == Of(bare, px, py));
                var other = new int[1];
                Stand(new object[] { other }, Base(true));
                int steps = 0; float[] first = before;
                for (; steps < 12 && Equal(first, before, out _); steps++) { Frames(1); first = Now(); }
                Frames(24);
                float[] set = Now();
                Expect("a block set into the snow clears its place in one frame, all of it at once", Equal(first, set, out float apart) && steps <= 9, "after " + steps + " frames; what came later: " + F(100 * apart) + " cm");
                var line = new List<float>();
                for (float x = 0.125f; x < 3f; x += 0.25f) line.Add(Of(set, px + x, py));
                _say("    from its middle outwards, every 25 cm (its wall is at 1.25 m): " + Cm(line.ToArray()));
                float steepest = 0f;
                for (int n = 1; n < line.Count; n++) steepest = Math.Max(steepest, line[n] - line[n - 1]);
                Expect("bare under it, whole a metre off, and a slope between", line[0] + line[3] == 0f && line[line.Count - 1] > 0.95f * Of(bare, px + 2.875f, py) && steepest < 0.8f * Of(bare, px, py), "steepest " + F(Math.Atan(steepest / 0.25) * 180 / Math.PI, "0") + " degrees");

                Expect("the painted snow goes with it: none under the block, all of it where the snow stands", Bare(px, py) == 1f && Bare(px + 2.875f, py) == 0f && Bare(px + 9f, py) == 0f, F(Bare(px, py)) + ", at its foot " + F(Bare(px + 1.375f, py)) + ", 1.6 m off " + F(Bare(px + 2.875f, py)));

                // ---- taken away again: a hole that stays, fills with what falls, and is whole in the end
                Stand(new object[] { new int[1] }, Base(false)); Frames(24);
                float[] hole = Now();
                Expect("a block taken away leaves its place empty, the snow round it standing", Equal(hole, set, out apart), "other by " + F(100 * apart) + " cm at most");
                float gone = Bare(px, py);
                SnowDeepPrints.PutFilled(0.005); Frames(24);
                float part = Bare(px, py);
                SnowDeepPrints.PutFilled(0.005); Frames(24);
                Expect("the ground is bare in the hole, half hidden after 5 mm of new snow and hidden after 10", gone == 1f && Math.Abs(part - 0.5f) < 0.01f && Bare(px, py) < 0.001f, F(gone) + ", " + F(part) + ", " + F(Bare(px, py)));
                SnowDeepPrints.PutFilled(0.09); Frames(24);
                float[] some = Now();
                Expect("ten centimetres of new snow fill it by ten", Math.Abs(Of(some, px, py) - 0.10f) < 0.006f, Cm(Of(some, px, py)) + " cm in the middle");
                SnowDeepPrints.PutFilled(2.0); Frames(24);
                Expect("and in the end nothing is to be seen", Equal(Now(), bare, out apart) || Of(Now(), px, py) == Of(bare, px, py), F(100 * apart) + " cm");

                // ---- the carving takes the hole over
                Stand(new object[] { new int[1] }, Base(true)); Frames(24);
                int asked = 0; float whole = -1f; bool holeSeen = false;
                SnowDeepLies.EmptiedTo = (a, b) => { asked++; holeSeen = Of(Now(), px, py) == 0f; return true; };
                Stand(new object[] { new int[1] }, Base(false)); Frames(12);
                bool early = asked > 0;
                Frames(60); whole = Of(Now(), px, py);
                SnowDeepLies.EmptiedTo = null;
                float mine = Bare(px, py);
                SnowDeepPrints.PutFilled(0.003); Frames(3200);
                Expect("the ground is bare in a hole that is the carving's too, and snowed over there as well", mine == 1f && Math.Abs(Bare(px, py) - 0.7f) < 0.01f, F(mine) + ", after 3 mm more " + F(Bare(px, py)));
                Expect("carving is told of a hole once, half a second after, and has it alone from then on", asked == 1 && !early && holeSeen && whole == Of(bare, px, py), "asked " + asked + " times; the depth there again " + F(100 * whole) + " cm");

                // ---- and the carving itself, as the two are joined in the game (SnowDeep.Apply): it has the hole in the frame it is told, and the depth is whole again
                Frames(24); SnowDeepPrints.PutFilled(2.0); Frames(24);
                Stand(new object[] { new int[1] }, Base(true)); Frames(24);
                SnowDeepCarve.Reset(); SnowDeepCarve.TestReady = true;
                int told = 0, bareFor = 0;
                float fullest = 0f;
                SnowDeepLies.EmptiedTo = (a, b) => { bool has = SnowDeepCarve.Emptied(a, b); told += has ? 1 : 0; return has; };
                Stand(new object[] { new int[1] }, Base(false));
                Vector2[] looks = { new Vector2(px, py), new Vector2(px + 0.9f, py), new Vector2(px + 2.4f, py) };
                float[] carved = null;
                for (int n = 0; n < 72; n++)
                {
                    Frames(1);
                    SnowDeepCarve.Step(_device, _c, _at);
                    if (n < 24)
                        continue;
                    // (What is seen: the lower of the two. The place may not be full of snow in any frame.)
                    carved = SnowDeepCarve.View == null ? null : SnowDeepCarveMapCheck.Left(_device, looks);
                    float seen = Math.Min(Of(Now(), px, py), carved?[0] ?? 9f);
                    fullest = Math.Max(fullest, seen);
                    bareFor += seen < 0.02f ? 1 : 0;
                }

                SnowDeepLies.EmptiedTo = null;
                Expect("the hole goes over to the real carving and is there in every frame", told == 1 && fullest < 0.02f && bareFor == 48 && Of(Now(), px, py) == Of(bare, px, py) && carved != null && carved[1] < 0.1f && carved[2] > 0.5f && !Faults.SnowCarve.Stopped,
                    "told " + told + " times; " + (carved == null ? "no map; " : "") + "left in its middle " + F(100 * fullest) + " cm at most in 48 frames, 90 cm out " + F(100 * (carved?[1] ?? 0f)) + " cm, 2.4 m out " + ((carved?[2] ?? 9f) > 7f ? "nothing carved" : F(100 * carved[2]) + " cm") + "; the depth there again " + F(100 * Of(Now(), px, py)) + " cm");
                SnowDeepCarve.TestReady = false; SnowDeepCarve.Reset();

                // ---- held for placing, held for pasting, projected: those never get as far as the list of what stands here
                Expect("a block or a blueprint that is only held, and a projection, do not count as standing there", RainStops.Stands(true, false, false, false) && !RainStops.Stands(true, true, false, false) && !RainStops.Stands(true, false, true, false) && !RainStops.Stands(false, false, false, false) && !RainStops.Stands(true, false, false, true));
                Stand(); Frames(24); SnowDeepPrints.PutFilled(2.0); Frames(24);
                before = Now(); Frames(40);
                bool held = Equal(Now(), before, out _);
                Stand(new object[] { new int[1] }, Base(true)); Frames(24);
                Expect("while it is held nothing changes; pasted, its place is clear", held && Of(before, px, py) > 0.4f && Of(Now(), px, py) == 0f);

                // ---- a roof over it, and away
                Stand(new object[] { new int[1] }, Base(false, true));
                first = before = Now();
                for (steps = 0; steps < 12 && Equal(first, before, out _); steps++) { Frames(1); first = Now(); }
                Frames(24);
                float[] roofed = Now();
                Expect("a roof of 15 m put over it clears what is under it in one frame", Equal(first, roofed, out apart) && Of(roofed, px + 5f, py - 5f) == 0f && Of(roofed, px + 18f, py - 5f) > 0.3f, "after " + steps + " frames, later " + F(100 * apart) + " cm");
                Stand(new object[] { new int[1] }, Base(false)); Frames(24);
                Expect("the roof taken away: empty under where it was", Equal(Now(), roofed, out apart), F(100 * apart) + " cm");
                Stand(); Frames(24);
                Expect("and the rest of the grid gone as well: the same", Equal(Now(), roofed, out apart) || Of(Now(), px + 5f, py - 5f) == 0f);

                // ---- put up and taken away one after another, faster than anything is looked at
                SnowDeepPrints.PutFilled(2.0); Frames(24);
                Stand(new object[] { new int[1] }, Base(false)); Frames(24);
                for (int n = 0; n < 40; n++) { Stand(new object[] { new int[1] }, Base((n & 1) == 0)); Frames(1 + n % 5); }
                Stand(new object[] { new int[1] }, Base(false)); Frames(24);
                float after = Of(Now(), px, py);
                Stand(new object[] { new int[1] }, Base(true)); Frames(24);
                Expect("set and taken forty times in quick order: empty after it, and bare under the last", after == 0f && Of(Now(), px, py) == 0f);

                // ---- one grid becomes two and two one: the same blocks by other names
                before = Now();
                SnowDeepPrintsCheck.MadeGrid left = Base(false), right = Grid(new Vector3(px - 1.25f, py + 1.25f, ground - 0.1f), 2.5, 1, 1, 1);
                right.Box(Vector3.Zero, new Vector3(2.5f));
                Stand(left, right); Frames(1); float split = 0f; for (int n = 0; n < 30; n++) { Frames(1); Equal(Now(), before, out float m); split = Math.Max(split, m); }
                Expect("a grid split in two changes nothing of the snow", split < 0.002f, F(100 * split) + " cm at most, in any frame");
                Stand(new object[] { new int[1] }, Base(true)); float merged = 0f; for (int n = 0; n < 30; n++) { Frames(1); Equal(Now(), before, out float m); merged = Math.Max(merged, m); }
                Expect("and two put together as one", merged < 0.002f, F(100 * merged) + " cm at most, in any frame");

                // ---- a grid flies over, lands, stands, leaves
                Stand(); Frames(24); SnowDeepPrints.PutFilled(2.0); Frames(24);
                before = Now();
                SnowDeepPrintsCheck.MadeGrid Ship(float up) { SnowDeepPrintsCheck.MadeGrid g = Grid(new Vector3(px - 2.5f, py + 2.5f, ground + up), 0.5, 10, 4, 10, true); g.Box(Vector3.Zero, new Vector3(5f, 1f, 5f)); return g; }
                void Fly(float up, float speed, float stands) { Stand(new object[] { shape }, Ship(up)); FallShadow.Made.Grids[0].Velocity = speed * _at.East; FallShadow.Made.Grids[0].Stands = stands; FallShadow.Send(_device, _c, FallShadow.Made); }
                Fly(20f, 40f, 0f); Frames(24);
                Expect("one that flies over changes nothing", Equal(Now(), before, out apart), F(100 * apart) + " cm");
                Fly(0.4f, 0f, 0.05f); Frames(24);
                bool still = Of(Now(), px, py) > 0.95f * Of(before, px, py);
                Fly(0.4f, 0f, 0.5f); Frames(24); float half = Of(Now(), px, py);
                Fly(0.4f, 0f, 1f); Frames(24); float landed = Of(Now(), px, py);
                Expect("one that has landed: it goes from under it as it stands there (90 s)", still && half > 0.05f && half < Of(before, px, py) && landed == 0f, F(100 * half) + " cm half way, " + F(100 * landed) + " at the end");
                before = Now();
                Fly(3f, 6f, 0.9f); Frames(24);
                Expect("it has left: empty where it stood", Of(Now(), px, py) == 0f);
                Stand(); Frames(24);
                Expect("and stays so when it is out of sight", Of(Now(), px, py) == 0f && Equal(Now(), before, out apart), F(100 * apart) + " cm");

                // ---- the frame of measure laid anew goes on with the hole
                var next = SnowDeepCheck.Frame(new Vector3(0f, 0f, 1.7f), 20f, 25f, 1920, 1080);
                next.Number = _at.Number + 1; next.Laid = _at.Laid + 1; next.Planet = _at.Planet; next.Middle = _at.Middle; next.Origin = _at.Out(new Vector3(3.7f, -2.8f, 0f)); next.Up = _at.Up;
                next.East = _at.East * (float)Math.Cos(0.3) + _at.North * (float)Math.Sin(0.3); next.North = Vector3.Cross(next.Up, next.East); next.Eye = new Vector3(0f, 0f, 1.7f); next.Camera = next.Out(next.Eye);
                SnowFrame old = _at; _at = next;
                SnowDeepStubs.Fill(_device, _c, _at, "gdp");
                Stand(); Frames(1);
                Vector3 there = _at.In(old.Out(new Vector3(px, py, 0f))), beside = _at.In(old.Out(new Vector3(px + 5f, py, 0f)));
                Frames(24);
                Expect("and so does what is bare of the paint", Bare(there.X, there.Y) == 1f && Bare(beside.X, beside.Y) == 0f, F(Bare(there.X, there.Y)) + " and beside it " + F(Bare(beside.X, beside.Y)));
                Expect("a kilometre on, by other measures: the hole lies where it lay", Of(Now(), there.X, there.Y) == 0f && Of(Now(), beside.X, beside.Y) > 0.3f, Cm(Of(Now(), there.X, there.Y), Of(Now(), beside.X, beside.Y)) + " cm in it and beside it");
                _at = old; _at.Laid = next.Laid + 1; _at.Number = next.Number + 1;
                SnowDeepStubs.Fill(_device, _c, _at, "gdp");
                Frames(24);

                // ---- switched off and on ten times, with the base there: the same as if it had been on all the time, but for the holes
                Stand(new object[] { shape }, Base(true)); SnowDeepPrints.PutFilled(2.0); Frames(48);
                before = Now(); int longest = 0; float worst = 0f;
                for (int n = 0; n < 10; n++)
                {
                    SnowDeepLies.Release();
                    Expect2(SnowDeepLies.View == null && SnowDeepLies.StandsView == null);
                    SnowDeepLies.TestHand(table);
                    int took = 0;
                    for (; took < 60 && !SnowDeepLies.Ready; took++) Frames(1);
                    longest = Math.Max(longest, took);
                    Frames(24);
                    Equal(Now(), before, out float m); worst = Math.Max(worst, m);
                }

                Expect("switched off and on ten times: whole again each time and equal to the run in which it was on", worst < 0.002f && longest <= 32, "in " + longest + " frames at most; other by " + F(100 * worst, "0.00") + " cm; nothing of it left on the card while off");

                // ---- five thousand blocks pasted at once
                Stand(); Frames(24); SnowDeepPrints.PutFilled(2.0); Frames(24);
                SnowDeepPrintsCheck.MadeGrid paste = Grid(new Vector3(-25f, 25f, ground - 0.5f), 2.5, 20, 25, 20);
                for (int y = 0; y < 25; y += 2) paste.Box(new Vector3(0f, 2.5f * y, 0f), new Vector3(50f, 2.5f * y + 2.5f, 50f));
                Stand(new object[] { shape }, paste); before = first = Now();
                var watch = new Stopwatch(); double most = 0.0;
                for (steps = 0; steps < 12 && Equal(first, before, out _); steps++) { watch.Restart(); Frames(1); most = Math.Max(most, watch.Elapsed.TotalMilliseconds); first = Now(); }
                Frames(24);
                Expect("5200 blocks pasted: all of it in one frame", Equal(first, Now(), out apart) && Of(first, px, py) == 0f, "later " + F(100 * apart) + " cm; the frame took the processor " + F(most, "0.00") + " ms");
                SnowDeepPrintsCheck.MadeGrid less = Grid(new Vector3(-25f, 25f, ground - 0.5f), 2.5, 20, 25, 20);
                Array.Copy(paste.Cells, less.Cells, less.Cells.Length); less.Cells[0] = less.Cells[1] = 0UL;
                Stand(new object[] { new int[1] }, less); most = 0.0;
                for (int n = 0; n < 9; n++) { watch.Restart(); Frames(1); most = Math.Max(most, watch.Elapsed.TotalMilliseconds); }
                _say("    one block taken out of it: the frame that finds it takes the processor " + F(most, "0.00") + " ms (10 000 cells held against each other)");
                Stand(new object[] { new int[1] }, paste); watch.Restart(); for (int n = 0; n < 4000; n++) { _at.Number++; SnowDeepLies.Step(_device, _c, _at); }
                _say("    and a frame with nothing new " + F(watch.Elapsed.TotalMilliseconds / 4000, "0.0000") + " ms on the mean");
                if (hardware)
                    Costs(paste, less);

                Real(px + 0.0013f, py + 0.0017f, ground, bare);
                Expect("the card is well", _device.DeviceRemovedReason.Success);
                FallShadow.Made = null;
                FallShadow.Release();
                SnowDeepLies.Release();
                SnowDeepStubs.LetGo();
            }
        }

        private static void Expect2(bool holds) { if (!holds) Expect("nothing is kept on the card while it is off", false); }

        // On the card: the frame in which a base of 50 m comes or goes, and one in which one block does.
        private static void Costs(SnowDeepPrintsCheck.MadeGrid paste, SnowDeepPrintsCheck.MadeGrid less)
        {
            double Took(Action before)
            {
                var took = new List<double>();
                using (var from = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
                using (var to = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
                using (var clock = new Query(_device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                    for (int n = 0; n < 25; n++)
                    {
                        before();
                        double most = 0.0;
                        for (int k = 0; k < 9; k++)
                        {
                            _c.Begin(clock); _c.End(from);
                            Frames(1);
                            _c.End(to); _c.End(clock);
                            QueryDataTimestampDisjoint per; long a, b;
                            while (!_c.GetData(clock, out per)) { }
                            while (!_c.GetData(from, out a)) { }
                            while (!_c.GetData(to, out b)) { }
                            if (!per.Disjoint) most = Math.Max(most, (b - a) * 1000.0 / per.Frequency);
                        }

                        took.Add(most);
                    }
                took.Sort();
                return took[took.Count / 2];
            }

            bool on = false;
            double one = Took(() => { on = !on; Stand(new object[] { new int[1] }, on ? less : paste); });
            double all = Took(() => { on = !on; if (on) Stand(); else Stand(new object[] { new int[1] }, paste); });
            _say("    on the card, the one frame in which a block comes or goes " + F(one, "0.000") + " ms, in which 5200 do " + F(all, "0.000") + " ms");
        }

        // ---- the game's own models ----------------------------------------------------------------------------------------

        internal static readonly string[][] RealBlocks =
        {
            new[] { "a hand railing", @"Models\Cubes\Large\RailingStraight.mwm" }, new[] { "a half block", null }, new[] { "a catwalk", @"Models\Cubes\Large\GratedCatwalkStraight.mwm" }, new[] { "a hallway", @"Models\Cubes\Large\PassageStraight.mwm" },
        };

        // One of them, one cell to its bounds, as the rain's own shelter sees it.
        internal static SnowDeepPrintsCheck.MadeGrid RealGrid(MatrixD world, string file)
        {
            if (file == null)
            {
                BlockCover.Solid(RainStops.TestHalf(), out ulong a, out ulong b);
                return new SnowDeepPrintsCheck.MadeGrid(world, 2.5, new Vector3I(1)) { Cells = new[] { a, b } };
            }

            var model = new MyModel(file);
            model.LoadData();
            Vector3 size = model.BoundingBox.Size;
            var dims = new Vector3I(Math.Max(1, (int)Math.Round(size.X / 2.5f)), Math.Max(1, (int)Math.Round(size.Y / 2.5f)), Math.Max(1, (int)Math.Round(size.Z / 2.5f)));
            return new SnowDeepPrintsCheck.MadeGrid(world, 2.5, dims) { Cells = RainStops.TestShape(model, dims) };
        }

        private static void Real(float px, float py, float ground, float[] bare)
        {
            if (!SnowDeepPrintsCheck.GameFiles())
            {
                _say("  the game's own models: not looked at (no game found)");
                return;
            }

            // The same hallway in many places and turned: never anything within its walls. (Only a line that runs in the very plane between two of its parts, to a tenth of a millimetre, finds its way through: the shared shadow's own, and no two frames are ever so laid but by a check.)
            SnowDeepPrintsCheck.MadeGrid hall = RealGrid(MatrixD.Identity, RealBlocks[3][1]);
            float leaks = 0f; int where = -1;
            for (int n = 0; n < 24; n++)
            {
                float dx = 0.0013f + n % 6 * 0.0625f, dy = 0.0017f + n / 6 * 0.0625f, turn = n < 12 ? 0f : 0.13f * n;
                Vector3 east = _at.East * (float)Math.Cos(turn) + _at.North * (float)Math.Sin(turn);
                MatrixD world = MatrixD.CreateWorld(Vector3D.Zero, (Vector3D)Vector3.Cross(_at.Up, east), (Vector3D)_at.Up);
                world.Translation = _at.Out(new Vector3(px + dx, py + dy, ground - 0.05f)) - 1.25 * (world.Right + world.Backward);
                hall.World = world;
                Stand(); Frames(16); SnowDeepPrints.PutFilled(2.0); Frames(16);
                Stand(hall); Frames(16);
                float[] map = Now();
                for (float v = -1f; v <= 1f; v += 0.25f)
                    for (float u = -1f; u <= 1f; u += 0.25f)
                    {
                        float c = (float)Math.Cos(turn), s = (float)Math.Sin(turn), left = Of(map, px + dx + u * c - v * s, py + dy + u * s + v * c);
                        if (left > leaks) { leaks = left; where = n; }
                    }
            }

            Expect("a hallway in 24 places and ways: nothing within its walls", leaks == 0f, F(100 * leaks) + " cm at most (place " + where + ")");
            foreach (string[] one in RealBlocks)
            {
                Stand(); Frames(24); SnowDeepPrints.PutFilled(2.0); Frames(24);
                SnowDeepPrintsCheck.MadeGrid g;
                try { g = RealGrid(Grid(new Vector3(px - 1.25f, py + 1.25f, ground - 0.05f), 2.5, 1, 1, 1).World, one[1]); }
                catch (Exception x) { Expect(one[0] + " (" + (one[1] ?? "armour") + ") is read", false, x.Message); continue; }
                int solid = 0, some = 0;
                for (int part = 0; part < 64 * g.Cells.Length / 2; part++) { int level = BlockCover.Get(g.Cells, part / 64, part % 64); solid += level == 3 ? 1 : 0; some += level > 0 && level < 3 ? 1 : 0; }
                Stand(g); Frames(24);
                float[] map = Now();
                _say("  " + one[0] + " (" + (one[1] ?? "half of an armour cube, by its hull") + ", " + g.Dims + " cells; parts of it solid " + solid + ", in part " + some + "): cm left, each number half a metre, north up; it stands in the middle five by five");
                for (int z = 0; z < 4; z++)
                    _say("    straight down through it, how much gets by: " + string.Join(" ", Enumerable.Range(0, 4).Select(x => { float by = 1f; for (int y = 0; y < 4; y++) by *= 1f - BlockCover.Levels[BlockCover.Get(g.Cells, 0, x + 4 * y + 16 * z)]; return F(by, "0.00"); })));
                float inside = 0f, outside = 1f;
                for (float y = 2.25f; y > -2.5f; y -= 0.5f)
                {
                    var row = "    ";
                    for (float x = -2.25f; x < 2.5f; x += 0.5f)
                    {
                        float v = 0f, w = 0f;
                        for (int k = 0; k < 4; k++) { v += Of(map, px + x + ((k & 1) - 0.5f) * 0.25f, py + y + ((k >> 1) - 0.5f) * 0.25f) / 4f; w += Of(bare, px + x + ((k & 1) - 0.5f) * 0.25f, py + y + ((k >> 1) - 0.5f) * 0.25f) / 4f; }
                        row += F(100 * v, "0").PadLeft(4);
                        if (Math.Abs(x) < 1f && Math.Abs(y) < 1f) inside += v / w / 16f;
                        if (Math.Abs(x) > 2f || Math.Abs(y) > 2f) outside = Math.Min(outside, v / w);
                    }

                    _say(row);
                }

                if (one[0].Contains("hallway") || one[0].Contains("catwalk"))
                {
                    for (int y = 3; y >= 0; y--) _say("    parts, floor by floor: " + string.Join(" | ", Enumerable.Range(0, 4).Select(z => string.Join("", Enumerable.Range(0, 4).Select(x => BlockCover.Get(g.Cells, 0, x + 4 * y + 16 * z))))));
                    for (float y = 1.375f; y > -1.5f; y -= 0.25f) _say("    " + string.Join(" ", Enumerable.Range(0, 12).Select(k => F(100f * Of(map, px - 1.375f + 0.25f * k, py + y), "0").PadLeft(3))));
                }

                float want = one[0].Contains("railing") ? 1f : one[0].Contains("half") ? 0.5f : 0f;
                bool goes = one[0].Contains("catwalk") || Math.Abs(inside - want) < 0.2f;
                Expect(one[0] + ": of the snow within its bounds there is left", goes && outside > 0.98f, F(100 * inside, "0") + " %; a metre outside " + F(100 * outside, "0") + " %");
            }
        }
    }

    internal static partial class RainStops
    {
        internal static ulong TestHalf() => Hull(Corners(VRage.Game.MyCubeTopology.HalfBox, new MyBlockOrientation(Base6Directions.Direction.Forward, Base6Directions.Direction.Up)));

        internal static ulong[] TestShape(MyModel model, Vector3I dims)
        {
            var job = new PendingShape { Until = long.MaxValue };
            Matrix to = Matrix.CreateTranslation(-model.BoundingBox.Center * new Vector3(dims.X > 1 ? 1f : 0f, dims.Y > 1 ? 1f : 0f, dims.Z > 1 ? 1f : 0f) + 1.25f * (Vector3)(dims - 1));
            using (IEnumerator<bool> capture = Capture(job, model, to, Vector3I.Zero, dims, 2.5f)) while (capture.MoveNext()) { }
            return job.Work.GetAwaiter().GetResult().All;
        }
    }
}
