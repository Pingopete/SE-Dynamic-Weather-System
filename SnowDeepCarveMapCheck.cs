using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, carving, outside the game (tools\snow-carve-map-check.ps1): the carved map itself, by made-up things over the made-up ground. That a trail has no gaps at any speed, how steep its walls and how
    /// high its banks are, that nothing lies on what goes through it, that nothing is left by what does not reach the snow, that new snow fills it, that it is the same when one comes back and by a new
    /// frame of measure, and what it takes of the card. Nothing in the game calls this.
    /// </summary>
    internal static class SnowDeepCarveMapCheck
    {
        private static bool _right;
        private static Action<string> _say;
        private const int N = SnowDeepCarve.Cells;

        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        private static string F(double v, string form = "0.000") => v.ToString(form, CultureInfo.InvariantCulture);

        // A slice of the map read back: x and y of a cell of the world.
        private sealed class Seen
        {
            public uint[] Is;
            public int Slice;
            public float T => SnowDeepCarve.Cell(Slice);
            private uint Raw(double x, double y) => Is[((int)Math.Floor(x / T) & N - 1) + N * ((int)Math.Floor(y / T) & N - 1)];
            public float X(double x, double y) => Half(Raw(x, y) & 0xFFFF);
            public float Y(double x, double y) => Half(Raw(x, y) >> 16);
        }

        internal static float Half(uint v)
        {
            uint power = v >> 10 & 31u, rest = v & 1023u;
            return power == 0u ? rest * 5.9604645e-8f : (1024u + rest) * 5.9604645e-8f * (1u << (int)(power - 1u));
        }

        private static Seen Look(Device device, int slice)
        {
            var seen = new Seen { Slice = slice, Is = new uint[N * N] };
            using (SharpDX.Direct3D11.Resource map = SnowDeepCarve.View.Resource)
            using (var back = new Texture2D(device, new Texture2DDescription { Width = N, Height = N, ArraySize = 1, MipLevels = 1, Format = Format.R16G16_Typeless, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }))
            {
                DeviceContext c = device.ImmediateContext;
                c.CopySubresourceRegion(map, slice, null, back, 0);
                SharpDX.DataBox box = c.MapSubresource(back, 0, MapMode.Read, MapFlags.None);
                var row = new int[N];
                for (int y = 0; y < N; y++)
                {
                    Marshal.Copy(box.DataPointer + y * box.RowPitch, row, 0, N);
                    System.Buffer.BlockCopy(row, 0, seen.Is, y * N * 4, N * 4);
                }

                c.UnmapSubresource(back, 0);
            }

            return seen;
        }

        /// <summary>What the carving left at places of the finest slice, metres. (For the depth's check.)</summary>
        internal static float[] Left(Device device, params Vector2[] at)
        {
            Seen seen = Look(device, 0);
            var left = new float[at.Length];
            for (int n = 0; n < at.Length; n++) left[n] = seen.X(at[n].X, at[n].Y);
            return left;
        }

        private static long _number;
        private static SnowFrame Next(SnowFrame of, Vector3 eye, float seconds) => new SnowFrame
        {
            Number = ++_number, Laid = of.Laid, Planet = of.Planet, Middle = of.Middle, Origin = of.Origin, East = of.East, North = of.North, Up = of.Up, Eye = eye, Camera = of.Out(eye), Seconds = seconds, Runs = of.Runs + seconds,
            View = of.View, Projection = of.Projection, Sun = of.Sun, Wide = of.Wide, Tall = of.Tall, Fade = 1f, Depth = 1f, Prints = 1f, Drifts = 1f, Light = 1f, Far = 1f,
        };

        private static SnowFrame _frame;
        private static Vector3 _filled;
        private static Vector3 Over(float x, float y, float up = 1.7f) => new Vector3(x, y, SnowDeepCarveStubs.Ground(x, y) + up);

        // One frame with these things in it; the made-up maps are brought along as the camera goes.
        private static void Step(Device device, Vector3 eye, float seconds, CarveSet things)
        {
            _frame = Next(_frame, eye, seconds);
            if ((eye - _filled).Length() > 2f || SnowDeepLies.View == null)
            {
                SnowDeepStubs.Fill(device, device.ImmediateContext, _frame, "gl");
                _filled = eye;
            }

            if (things != null)
                SnowDeepCarve.Give(things);
            SnowDeepCarve.Step(device, device.ImmediateContext, _frame);
            if (Faults.SnowCarve.Stopped)
                throw new InvalidOperationException(Faults.Says(Faults.SnowCarve));
            // (Nobody presents here: or what is to be read back would never come.)
            using (var done = new Query(device, new QueryDescription { Type = QueryType.Event }))
            {
                device.ImmediateContext.End(done);
                while (!device.ImmediateContext.GetData(done, out SharpDX.Mathematics.Interop.RawBool yes) || !yes)
                    System.Threading.Thread.Yield();
            }
        }

        private static void Begin(Device device, float depth, Vector3 eye)
        {
            SnowDeepCarve.Reset();
            SnowDeepCarve.Wading = true;
            SnowDeepStubs.Depth = depth;
            _frame = SnowDeepCheck.Frame(eye, 0f, 25f, 1920, 1080);
            _filled = new Vector3(1e6f);
        }

        // As a picture of numbers for python: how high the snow stands over the ground, where `lies` lies.
        private static void Save(Device device, string folder, string name, int slice, float lies)
        {
            if (folder.Length == 0)
                return;
            Seen seen = Look(device, slice);
            var bytes = new byte[N * N * 4];
            for (int k = 0; k < N * N; k++)
                Array.Copy(BitConverter.GetBytes(Math.Min(Half(seen.Is[k] & 0xFFFF), lies + Half(seen.Is[k] >> 16))), 0, bytes, 4 * k, 4);
            File.WriteAllBytes(Path.Combine(folder, name + ".f32"), bytes);
        }

        private static CarveSet Only(CarveSet of, params long[] which)
        {
            int many = 0;
            for (int n = 0; n < of.Many; n++)
                if (Array.IndexOf(which, of.Things[n].Id) >= 0)
                    of.Things[many++] = of.Things[n];
            of.Many = many;
            return of;
        }

        internal static bool Run(bool hardware, string what, string folder, Action<string> say)
        {
            _right = true;
            _say = say;
            SnowDeepStubs.Squares_ = true;
            try
            {
                using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                {
                    if (what.Contains("map"))
                    {
                        Map(device, folder);
                        Hollow(device, folder);
                        Hulls(device);
                        Saves(device);
                        Rests(device);
                    }

                    if (what.Contains("saves"))
                        Saves(device);
                    if (what.Contains("rests"))
                        Rests(device);

                    if (what.Contains("hulls"))
                        Hulls(device);
                    if (what.Contains("time"))
                        Times(device);
                    if (what.Contains("steps"))
                        StepTimes(device);
                    if (what.Contains("turns"))
                        Turns(device, folder);
                    Expect("the card is well", device.DeviceRemovedReason.Success);
                    SnowDeepStubs.LetGo();
                    SnowDeepCarveStubs.LetGo();
                    SnowDeepCarve.Reset();
                }
            }
            finally
            {
                SnowDeepStubs.Squares_ = false;
            }

            return _right;
        }

        private static void Map(Device device, string folder)
        {
            const float lies = 0.6f, wx = 0.95f;
            foreach (float speed in new[] { 8f, 100f })
            {
                // 1. The rover, the blade and the walker, 60 updates a second. (At 100 m/s the rover goes back and forth past the middle.)
                Begin(device, lies, Over(0f, -1f));
                float end = speed > 50f ? 0.14f : 1.25f;
                for (int n = 0; n <= (int)(end * 60f); n++)
                    Step(device, Over(0f, -1f), 1f / 60f, SnowDeepCarveStubs.Things(device, _frame, n / 60f, speed));
                Seen fine = Look(device, 0);
                string at = F(speed, "0") + " m/s: ";
                float reached = -8f + speed * (float)Math.Floor(end * 60f) / 60f;
                float worst = 0f, least = 9f, belly = 0f;
                for (double y = -8.0; y < Math.Min(reached, 3.4f); y += 0.02)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        worst = Math.Max(worst, fine.X(8.0 + side * wx, y));
                        least = Math.Min(least, fine.X(8.0 + side * wx, y));
                        belly = Math.Max(belly, fine.X(8.0, y));
                    }

                Expect(at + "the ruts have no gap", worst < 0.09f && least > 0.01f, "left at the bottom " + F(least) + " to " + F(worst) + " m of " + F(lies));
                Expect(at + "nor what the belly smooths", belly < 0.52f, "at the most " + F(belly) + " m, the belly at " + F(SnowDeepCarveStubs.Clear));
                if (speed > 50f)
                {
                    Save(device, folder, "fast", 0, lies);
                    continue;
                }

                // 2. The walls: at how many metres beside the rut's own edge is it half as high, and as high as the snow.
                double half = 0.0, full = 0.0;
                int many = 0;
                for (double y = -7.0; y < reached - 3f; y += 0.11, many++)
                {
                    double x = 8.0 + wx + SnowDeepCarveStubs.WheelHalf;
                    double h = x, f = x;
                    while (fine.X(h, y) < 0.3f) h += 0.005;
                    f = h;
                    while (fine.X(f, y) < 0.58f && f < x + 0.5) f += 0.005;
                    half += h - x;
                    full += f - x;
                }

                double angle = Math.Atan2(lies, full / many) * 180.0 / Math.PI;
                Expect(at + "its walls lean", angle > 74.0 && angle < 87.0, F(angle, "0") + " degrees in snow of freshness 0.8; half way up " + F(half / many * 100.0, "0.0") + " cm beside the wheel, at the top " + F(full / many * 100.0, "0.0") + " cm");
                // 3. The banks.
                double Bank(double x0, double x1, double y0, double y1, out double most)
                {
                    double sum = 0.0;
                    most = 0.0;
                    for (double y = y0; y < y1; y += 0.04)
                        for (double x = x0; x < x1; x += 0.04)
                        {
                            sum += fine.Y(x, y) * 0.0016;
                            most = Math.Max(most, fine.Y(x, y));
                        }

                    return sum;
                }

                double sides = Bank(9.0, 10.5, -6.0, 0.0, out double high), went = 0.0;
                for (double y = -6.0; y < 0.0; y += 0.04)
                    for (double x = 8.0; x < 9.6; x += 0.04)
                        went += Math.Max(lies - fine.X(x, y), 0f) * 0.0016;
                Expect(at + "a bank lies beside it", high > 0.03 && high < 0.5, "to " + F(high) + " m, " + F(100.0 * sides / went, "0") + " % of what went");
                Save(device, folder, "slow", 0, lies);
                // 4. Nothing lies on what goes through it: the hull where it stands, against its own underside.
                double over = -9.0;
                for (double y = reached - 2.5; y < reached + 2.5; y += 0.04)
                    for (double x = 7.0; x < 9.0; x += 0.04)
                    {
                        // (It stands on the ground under its wheels.)
                        double u = Math.Abs(x - 8.0), front = 0.5 * (SnowDeepCarveStubs.Ground(8f - wx, reached + 1.7f) + SnowDeepCarveStubs.Ground(8f + wx, reached + 1.7f)), rear = 0.5 * (SnowDeepCarveStubs.Ground(8f - wx, reached - 1.7f) + SnowDeepCarveStubs.Ground(8f + wx, reached - 1.7f));
                        double under = SnowDeepCarveStubs.Clear + Math.Max(u - 0.7, 0.0) / 0.4 * 0.25 + rear + (front - rear) * (y - reached + 1.7) / 3.4;
                        over = Math.Max(over, SnowDeepCarveStubs.Ground((float)x, (float)y) + Math.Min(fine.X(x, y), lies + fine.Y(x, y)) - under);
                    }

                Expect(at + "nothing lies on the hull", over < 0.03, "at the most " + F(over) + " m over its underside");
                // 5. How much went, as told.
                for (int n = 0; n < 40; n++)
                    Step(device, Over(0f, -1f), 1f / 60f, SnowDeepCarveStubs.Things(device, _frame, (int)(end * 60f) / 60f + n / 60f, speed));
                float litres = 0f, seconds = 0f, rovers = 0f, blades = 0f;
                foreach (CarveShift one in SnowDeepCarve.Shifted)
                {
                    litres += one.Litres;
                    seconds = one.Seconds;
                    if (one.Whose == 1) rovers = one.Litres;
                    if (one.Whose == 6) blades = one.Litres;
                }

                Expect(at + "how much snow each pushes is told", rovers > 50f && blades > 50f, "rover " + F(rovers, "0") + " l, blade " + F(blades, "0") + " l, all " + F(litres, "0") + " l in " + F(seconds, "0.00") + " s");
            }

            // 6. The blade, for long.
            Begin(device, lies, Over(-8f, 3f));
            for (int n = 0; n <= 600; n++)
                Step(device, Over(-8f, 3f), 1f / 60f, Only(SnowDeepCarveStubs.Things(device, _frame, n / 60f), 6));
            Save(device, folder, "blade", 0, lies);
            Seen plough = Look(device, 0);
            float before = 0f, left = 0f, right = 0f;
            for (double d = -1.0; d < 1.0; d += 0.05)
                for (double x = -10.0; x < -6.0; x += 0.05)
                    before = Math.Max(before, plough.Y(x, 12.4 + d));
            for (double y = 0.0; y < 8.0; y += 0.05)
                for (double d = 0.0; d < 1.0; d += 0.05)
                {
                    left = Math.Max(left, plough.Y(-9.4 - d, y));
                    right = Math.Max(right, plough.Y(-6.6 + d, y));
                }

            Expect("a blade pushes a heap before it", before > 0.15f && left > 0.05f && right > 0.05f, "before it " + F(before) + " m, left " + F(left) + " m, right " + F(right) + " m");

            // 7. A walker in 10, 45 and 100 cm.
            foreach (float deep in new[] { 0.10f, 0.45f, 1.0f })
            {
                Begin(device, deep, Over(0f, 4f));
                for (int n = 0; n <= 400; n++)
                    Step(device, Over(0f, 4f), 1f / 60f, Only(SnowDeepCarveStubs.Things(device, _frame, n / 60f), 7));
                Save(device, folder, "walk" + F(100f * deep, "0"), 0, deep);
                Seen trail = Look(device, 0);
                float lowest = 9f, highest = 0f, wide = 0f;
                for (double y = 2.0; y < 8.0; y += 0.04)
                {
                    float across = 0f, row = 9f;
                    for (double x = -0.8; x < 0.8; x += 0.04)
                    {
                        float x_ = trail.X(x, y);
                        row = Math.Min(row, x_);
                        across += x_ < (deep > 0.6f ? 0.5f : 0.8f) * deep ? 0.04f : 0f;
                    }

                    lowest = Math.Min(lowest, row);
                    highest = Math.Max(highest, row);
                    wide += across / 150f;
                }

                if (deep < 0.3f)
                    Expect("in 10 cm the body carves nothing: the prints have it", lowest > deep, "lowest " + F(lowest));
                else
                    Expect("in " + F(100f * deep, "0") + " cm the body leaves " + (deep > 0.6f ? "a trench" : "a trail"), lowest < 0.6f * deep && highest < (deep > 0.6f ? 0.6f : 0.99f) * deep && wide > 0.1f, "its floor " + F(lowest) + " to " + F(highest) + " m, " + F(wide) + " m wide half way up");
            }

            // 8. What does not reach the snow leaves nothing.
            Begin(device, 0.2f, Over(0f, -1f));
            for (int n = 0; n <= 75; n++)
                Step(device, Over(0f, -1f), 1f / 60f, Only(SnowDeepCarveStubs.Things(device, _frame, n / 60f), 1));
            Seen none = Look(device, 0);
            float touched = 0f;
            for (int k = 0; k < N * N; k++)
                touched = Math.Max(touched, Math.Max(0.2f - Half(none.Is[k] & 0xFFFF), Half(none.Is[k] >> 16)));
            Expect("a belly 35 cm up leaves no mark in 20 cm of snow", touched <= 0.0f, F(touched) + " m");

            // 9. Away 70 m and back, and over a new frame of measure; then new snow.
            Begin(device, lies, Over(0f, -1f));
            for (int n = 0; n <= 75; n++)
                Step(device, Over(0f, -1f), 1f / 60f, SnowDeepCarveStubs.Things(device, _frame, n / 60f));
            Seen had = Look(device, 0), had1 = Look(device, 1);
            for (float s = 0f; s <= 400f; s += 1.7f)
                Step(device, Over(0f, -1f + Math.Min(s, 400f - s)), 1f / 60f, null);
            Step(device, Over(0f, -1f), 1f / 60f, null);
            (double, double) Off(Seen a, Seen b, float deep)
            {
                double most = 0.0, sum = 0.0;
                int some = 0;
                for (double y = -8.0; y < 1.0; y += 0.07)
                    for (double x = 6.3; x < 9.7; x += 0.07)
                    {
                        double d = Math.Min(a.X(x, y), deep + a.Y(x, y)) - Math.Min(b.X(x, y), deep + b.Y(x, y));
                        most = Math.Max(most, Math.Abs(d));
                        sum += Math.Abs(d);
                        some++;
                    }

                return (most, sum / some);
            }

            string kept = SnowDeepCarve.Status;
            (double most1, double mean1) = Off(had1, Look(device, 1), lies);
            (double most0, double mean0) = Off(had, Look(device, 0), lies);
            Expect("200 m away and back it is there again", SnowDeepCarve.LaidAgain > 0 && mean1 < 0.004 && mean0 < 0.03, "8 cm slice off by " + F(mean1, "0.0000") + " m on the whole, " + F(most1) + " at the most; 4 cm slice, taken from it, by " + F(mean0) + "; " + kept);
            Save(device, folder, "back", 0, lies);

            // At a stroke 25 m on and back: nothing of the one place is found in the other.
            Seen here0 = Look(device, 0);
            Step(device, Over(14f, 20f), 1f / 60f, null);
            Seen there0 = Look(device, 0), there1 = Look(device, 1);
            double strange = 0.0;
            for (double y = 9.0; y < 38.0; y += 0.07)
                for (double x = -4.0; x < 32.0; x += 0.07)
                    strange = Math.Max(strange, Math.Max(lies - there0.X(x, y), lies - there1.X(x, y)));
            Step(device, Over(0f, -1f), 1f / 60f, null);
            (double mostJump, double meanJump) = Off(here0, Look(device, 0), lies);
            Expect("at a stroke 25 m on, and back", strange <= 0.0 && meanJump < 0.03, "found there " + F(strange) + " m deep where nobody has been; back again off by " + F(meanJump) + " m on the whole, " + F(mostJump) + " at the most");

            // Saved with the world, everything let go of, and read again.
            Seen saves = Look(device, 1), saves0 = Look(device, 0);
            var state = SnowDeepCarve.CopyOut() as SnowDeepCarve.Saved;
            byte[] plain = Written(state);
            SnowDeepCarve.Reset();
            SnowDeepCarve.Wading = true;
            bool read;
            using (var from = new BinaryReader(new MemoryStream(plain, false)))
                read = SnowDeepCarve.Read(from);
            // (A save that comes before any snow has been drawn hands them on as they were.)
            bool same = Same(plain, Written(SnowDeepCarve.CopyOut() as SnowDeepCarve.Saved));
            Step(device, Over(0f, -1f), 1f / 60f, null);
            (double mostSaved, double meanSaved) = Off(saves, Look(device, 1), lies);
            (double _, double fineSaved) = Off(saves0, Look(device, 0), lies);
            Expect("saved with the world and read again", read && same && meanSaved < 0.004 && fineSaved < 0.03, "4 cm slice off by " + F(fineSaved, "0.0000") + ", 8 cm slice off by " + F(meanSaved, "0.0000") + " m on the whole, " + F(mostSaved) + " at the most; " + SnowDeepCarve.Status);
            SnowDeepCarve.Forget();
            SnowDeepCarve.Release();
            Expect("let go of, nothing is kept", SnowDeepCarve.KeptMany == 0 && ReferenceEquals(SnowDeepCarve.CopyOut(), WorldStore.Nothing));
            using (var from = new BinaryReader(new MemoryStream(plain, false)))
                SnowDeepCarve.Read(from);
            Step(device, Over(0f, -1f), 1f / 60f, null);
            // (As many as may be kept: these over and over.)
            var most_ = new SnowDeepCarve.Saved { Many = 16384, Tiles = new SnowDeepCarve.KeptTile[16384] };
            for (int n = 0; n < most_.Many; n++)
                most_.Tiles[n] = state.Tiles[n * 7 % state.Many];
            long before_ = System.Diagnostics.Stopwatch.GetTimestamp();
            byte[] all = Written(most_);
            long written = System.Diagnostics.Stopwatch.GetTimestamp();
            WorldFile.Section packed = WorldFile.Section.Of("trails", 1, plain).Packed(), allPacked = WorldFile.Section.Of("trails", 1, all).Packed();
            long done = System.Diagnostics.Stopwatch.GetTimestamp();
            _say("          the save: " + state.Many + " tiles " + F(packed.Bytes.Length / 1024.0 / state.Many) + " KB each packed; all 16384 (made of these again and again, so their packed size is flattered): " + F(all.Length / 1048576.0, "0.0") + " MB, packed " + F(allPacked.Bytes.Length / 1048576.0, "0.0") + " MB, on a worker "
                + F((written - before_) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, "0") + " ms to write and " + F((done - written) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, "0") + " to pack");

            Seen slice0 = Look(device, 0);
            SnowFrame was = _frame;
            var anew = Next(_frame, _frame.Eye, 1f / 60f);
            // (Laid 40 m on, and 0.3 degrees off upright on this planet; the made-up ground goes by the frame, so it is laid flat here and only its measure is changed.)
            SnowDeep.Lay(anew, _frame.Planet, _frame.Middle, _frame.Out(new Vector3(0f, 0f, 0f)));
            anew.Origin = _frame.Out(new Vector3(3.013f, -7.027f, 0f));
            anew.Eye = anew.In(_frame.Camera);
            _frame = anew;
            _filled = _frame.Eye;
            SnowDeepStubs.Fill(device, device.ImmediateContext, _frame, "gl");
            Step(device, _frame.Eye, 1f / 60f, null);
            Seen moved = Look(device, 0);
            double worstAnew = 0.0, meanAnew = 0.0;
            int places = 0;
            for (double y = -8.0; y < 1.0; y += 0.07)
                for (double x = 6.3; x < 9.7; x += 0.07)
                {
                    Vector3 to = _frame.In(was.Out(new Vector3((float)x, (float)y, 0f)));
                    double d = Math.Min(moved.X(to.X, to.Y), lies + moved.Y(to.X, to.Y)) - Math.Min(slice0.X(x, y), lies + slice0.Y(x, y));
                    worstAnew = Math.Max(worstAnew, Math.Abs(d));
                    meanAnew += Math.Abs(d);
                    places++;
                }

            Expect("over a new frame of measure, in the same frame", meanAnew / places < 0.03, "off by " + F(meanAnew / places) + " m on the whole, " + F(worstAnew) + " at the most (at walls; a cell is 4 cm)");
            Save(device, folder, "anew", 0, lies);

            for (int n = 0; n < 160; n++)
            {
                SnowDeepLies.Most += 0.00005f * (n < 100 ? 1f : 0f);
                Step(device, _frame.Eye, 1f / 60f, null);
            }

            Vector3 rut = _frame.In(was.Out(new Vector3(8.95f, -4f, 0f)));
            float deepWas = slice0.X(8.95, -4.0), deepIs = Look(device, 0).X(rut.X, rut.Y);
            Expect("half a centimetre of new snow raises it by a centimetre", deepIs - deepWas > 0.003f && deepIs - deepWas < 0.03f, "the rut from " + F(deepWas) + " to " + F(deepIs) + " m, " + F(SnowDeepCarve.Filled, "0.0000") + " m due");
            // (What still stands there would be carved again after each centimetre: it is taken away.)
            SnowDeepCarve.Give(SnowDeepCarve.Empty());
            for (int n = 0; n < 200; n++)
            {
                SnowDeepCarve.Filled += 0.006;
                Step(device, _frame.Eye, 1f / 60f, null);
            }

            Seen gone = Look(device, 0);
            float still = 0f, heaps = 0f;
            int where = 0;
            for (int k = 0; k < N * N; k++)
            {
                heaps = Math.Max(heaps, Half(gone.Is[k] >> 16));
                if (lies - Half(gone.Is[k] & 0xFFFF) <= still)
                    continue;
                still = lies - Half(gone.Is[k] & 0xFFFF);
                where = k;
            }

            Expect("in the end it is filled", still < 0.01f && heaps < 0.01f, F(still) + " m left of it (at cell " + where % N + ", " + where / N + "), banks " + F(heaps) + " m; " + SnowDeepCarve.Status);
        }

        private static byte[] Written(SnowDeepCarve.Saved state)
        {
            using (var into = new MemoryStream())
            using (var to = new BinaryWriter(into))
            {
                SnowDeepCarve.Write(state, to);
                to.Flush();
                return into.ToArray();
            }
        }

        private static bool Same(byte[] a, byte[] b)
        {
            bool same = a.Length == b.Length;
            for (int k = 0; same && k < a.Length; k++)
                same = a[k] == b[k];
            return same;
        }

        // What the depth would remember where a block 2.5 m wide, turned by some degrees, has been taken away: nothing left.
        private static ShaderResourceView HoleAt(Device device, float x, float y, float turned)
        {
            var cells = new int[256 * 256];
            for (int k = 0; k < 256 * 256; k++)
            {
                float px = ((k % 256 ^ 128) - 128 + 0.5f) * 0.25f - x, py = ((k / 256 ^ 128) - 128 + 0.5f) * 0.25f - y, c = (float)Math.Cos(turned), s = (float)Math.Sin(turned);
                bool in_ = Math.Abs(px * c + py * s) < 1.25f && Math.Abs(py * c - px * s) < 1.25f;
                cells[k] = in_ ? 3 << 24 : 1 << 24 | 2516582;     // (0.6 m of 4)
            }

            using (var picture = new Texture2D(device, new Texture2DDescription { Width = 256, Height = 256, ArraySize = 3, MipLevels = 1, Format = Format.R32_UInt, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
            {
                device.ImmediateContext.UpdateSubresource(cells, picture, 0, 1024);
                return new ShaderResourceView(device, picture);
            }
        }

        private static void Hollow(Device device, string folder)
        {
            const float lies = 0.6f;
            Begin(device, lies, Over(0f, 0f));
            Step(device, Over(0f, 0f), 1f / 60f, null);
            using (ShaderResourceView stands = HoleAt(device, 3f, 2f, 0.4f))
            {
                bool taken = SnowDeepCarve.Emptied(new Vector2(1f, 0f), new Vector2(5f, 4f), stands);
                Step(device, Over(0f, 0f), 1f / 60f, null);
                Seen seen = Look(device, 0);
                // Along its middle line and across: where it begins, how steep.
                double cos = Math.Cos(0.4), sin = Math.Sin(0.4), least = 9.0, most = 0.0, foot = 0.0;
                float floor_ = 0f;
                for (double v = -0.9; v < 0.9; v += 0.1)
                {
                    double Up(double u) => Math.Min(seen.X(3.0 + u * cos - v * sin, 2.0 + u * sin + v * cos), lies);
                    double a = 0.8;
                    while (Up(a) < 0.3 && a < 2.0) a += 0.01;
                    least = Math.Min(least, a);
                    most = Math.Max(most, a);
                    double b = a;
                    while (Up(b) < 0.58 && b < 2.0) b += 0.01;
                    while (Up(a) > 0.1 && a > 0.5) a -= 0.01;
                    foot += (b - a) / 18.0;
                    floor_ = Math.Max(floor_, seen.X(3.0 + 0.5 * v, 2.0 + 0.5 * v));
                }

                Expect("a block taken away leaves a hole", taken && floor_ < 0.02f && least > 1.1 && most < 1.5, "its floor " + F(floor_) + " m, its edge " + F(least) + " to " + F(most) + " m from its middle (the block's own: 1.25), the wall " + F(Math.Atan2(0.48, foot) * 180.0 / Math.PI, "0") + " degrees");
                Save(device, folder, "hole", 0, lies);
            }
        }

        // Ships: flat undersides 10 cm over the ground in 60 cm of snow, low over it and near the camera. Each is carved in one frame, whole, however large; more of them than there is room for in a few: they take
        // turns, and each is carved over the whole way it has gone meanwhile. Those that lie one over the other are one group, and go with wider cells if they must.
        private static void Hulls(Device device)
        {
            const float lies = 0.6f;
            var made = new List<IDisposable>();
            try
            {
                CarveSkin Flat(float wide, float along)
                {
                    var points = new[] { new Vector3(-wide / 2f, 0f, -along / 2f), new Vector3(wide / 2f, 0f, -along / 2f), new Vector3(wide / 2f, 0f, along / 2f), new Vector3(-wide / 2f, 0f, along / 2f) };
                    var skin = new CarveSkin { Many = 6, Low = points[0], High = points[2] + new Vector3(0f, 0.1f, 0f), Vertices = SharpDX.Direct3D11.Buffer.Create(device, BindFlags.VertexBuffer, points), Indices = SharpDX.Direct3D11.Buffer.Create(device, BindFlags.IndexBuffer, new[] { 0, 1, 2, 0, 2, 3 }) };
                    made.Add(skin.Vertices);
                    made.Add(skin.Indices);
                    return skin;
                }

                // `at`: their middles.
                void Ships(float wide, float along, float degrees, params Vector2[] at) => Go(0f, 0, degrees, at.Length - 1, at.Select(one => (wide, along, one)).ToArray());

                // All of them ahead at `speed` for so many frames, and then at rest until nobody waits any more. `turns`: how many frames each may wait at the most while they go.
                void Go(float speed, int goes, float degrees, int turns, params (float Wide, float Along, Vector2 At)[] ones)
                {
                    Vector3 eye = Over(0f, 0f);
                    Begin(device, lies, eye);
                    CarveSkin[] skins = ones.Select(one => Flat(one.Wide, one.Along)).ToArray();
                    double turned = degrees * Math.PI / 180.0;
                    Vector2 ahead = new Vector2((float)Math.Sin(turned), (float)Math.Cos(turned)), across = new Vector2(ahead.Y, -ahead.X);
                    int frames = 0, groups = 0, work = 0, waited = 0;
                    do
                    {
                        float gone = speed * Math.Min(frames, goes) / 60f;
                        CarveSet set = SnowDeepCarve.Empty();
                        for (int n = 0; n < ones.Length; n++)
                            set.Things[set.Many++] = new CarveThing { Id = 50 + n, Whose = 50 + n, Skin = skins[n], Leaves = 0.04f, At = MatrixD.CreateWorld(_frame.Out(new Vector3(ones[n].At.X + ahead.X * gone, ones[n].At.Y + ahead.Y * gone, SnowDeepCarveStubs.Ground(0f, 0f) + 0.1f)), _frame.East * ahead.X + _frame.North * ahead.Y, _frame.Up) };
                        Step(device, eye, 1f / 60f, set);
                        groups += SnowDeepCarve.GroupsLast;
                        work = Math.Max(work, SnowDeepCarve.WorkLast);
                        for (int n = 0; n < ones.Length; n++)
                            waited = Math.Max(waited, SnowDeepCarve.WaitedOf(50 + n));
                    }
                    while (++frames <= goes || SnowDeepCarve.WaitLast > 0 && frames < goes + 20);

                    float way = speed * goes / 60f;
                    string is_ = string.Join(" and ", ones.GroupBy(one => (one.Wide, one.Along)).Select(one => one.Count() + " of " + F(one.Key.Wide, "0") + " x " + F(one.Key.Along, "0") + " m")) + " at " + F(degrees, "0") + " degrees" + (goes > 0 ? ", at " + F(speed, "0") + " m/s for " + F(way, "0") + " m" : "");
                    // Every place of each slice: where the underside is in the snow it is carved as deep, and beside it nothing is. (The made-up ground is not level: in its hollows the flat underside is over the snow.
                    // Under the made-up roof 5 by 4 m wide at (-7, 9) there is no snow, and within 6 m of (-20, -20) the ground is not known (Snow3dStubs.hlsl): those are passed over. The coarsest slice reaches 160 m from the camera; places within a wall's and two cells' width of the edge are passed over.)
                    float hull = SnowDeepCarveStubs.Ground(0f, 0f) + 0.1f;
                    int within = 0, missed = 0, beside = 0, strange = 0;
                    for (int k = 0; k < SnowDeepCarve.Slices; k++)
                    {
                        Seen seen = Look(device, k);
                        float t = seen.T, half = t * (N / 2 - 36), rim = 0.3f + 2f * t;
                        for (float y = -half; y < half; y += 3.7f * t)
                            for (float x = -half; x < half; x += 3.7f * t)
                            {
                                float off = 1e9f;
                                foreach ((float wide, float along, Vector2 middle) in ones)
                                {
                                    Vector2 by = new Vector2(x, y) - middle - ahead * way / 2f;
                                    off = Math.Min(off, Math.Max(Math.Abs(Vector2.Dot(by, across)) - wide / 2f, Math.Abs(Vector2.Dot(by, ahead)) - (along + way) / 2f));
                                }

                                float left = hull - SnowDeepCarveStubs.Ground(x, y), has = seen.X(x, y);
                                if (off > rim)
                                {
                                    beside++;
                                    strange += has < lies - 0.02f ? 1 : 0;
                                }
                                else if (off < -rim && left < lies - 0.25f && Math.Max(Math.Abs(x + 7f) - 2.5f, Math.Abs(y - 9f) - 2f) > 0.3f + 2f * t && new Vector2(x + 20f, y + 20f).Length() > 6.6f + 2f * t)
                                {
                                    within++;
                                    missed += has > Math.Max(left, 0.04f) + 0.2f ? 1 : 0;
                                }
                            }
                    }

                    Expect("a ship's whole underside, " + is_, SnowDeepCarve.WaitLast == 0 && waited <= turns && within > 100 && missed == 0 && beside > 100 && strange == 0 && !Faults.SnowCarve.Stopped, missed + " of " + within + " places in it are not carved, " + strange + " of " + beside + " beside it are; " + work + " lots of work at the most, " + frames + " frames, " + groups + " groups, none waited longer than " + waited);
                }

                var middle_ = new[] { Vector2.Zero };
                Ships(20f, 10f, 0f, middle_);
                Ships(45f, 15f, 45f, middle_);
                Ships(60f, 60f, 0f, middle_);
                Ships(120f, 40f, 0f, middle_);
                Ships(240f, 30f, 0f, middle_);
                Ships(30f, 240f, 0f, middle_);
                Ships(400f, 30f, 0f, middle_);
                Ships(26f, 18f, 0f, new Vector2(0f, -11f), new Vector2(0f, 11f));
                Ships(50f, 50f, 0f, new Vector2(-30f, -30f), new Vector2(30f, -30f), new Vector2(-30f, 30f), new Vector2(30f, 30f), new Vector2(-90f, 0f), new Vector2(90f, 0f));
                // (Rovers side by side, 3 m between them: two do not go into one picture.)
                Go(15f, 60, 0f, 1, (11f, 11f, new Vector2(0f, -8f)), (11f, 11f, new Vector2(14f, -8f)));
                Go(15f, 60, 0f, 2, (11f, 11f, new Vector2(0f, -8f)), (11f, 11f, new Vector2(-14f, -8f)), (11f, 11f, new Vector2(14f, -8f)));
                Go(30f, 40, 30f, 2, (6f, 9f, new Vector2(0f, -8f)), (6f, 9f, new Vector2(-13f, -8f)), (6f, 9f, new Vector2(13f, -8f)));
                // (One over the other: with cells as fine as the ground's width asks for, the two undersides do not go into one picture, not even alone.)
                Go(0f, 0, 0f, 0, (100f, 100f, Vector2.Zero), (70f, 70f, Vector2.Zero));
                Go(15f, 30, 0f, 0, (100f, 100f, Vector2.Zero), (70f, 70f, Vector2.Zero));
                Go(0f, 0, 45f, 0, (20f, 100f, Vector2.Zero), (20f, 100f, new Vector2(15.6f, -15.6f)));

                // What finds no room even so: it is known for it, so that its ordinary prints are made, and it is in nobody's way.
                {
                    Vector3 eye = Over(0f, 0f);
                    Begin(device, lies, eye);
                    CarveSkin ship = Flat(170f, 170f), rover = Flat(11f, 11f);
                    int roverWaited = 0, shipsWaited = 0;       // (the rover: while there are two ships. The one that is left takes its turn like any other.)
                    void Look(int from, int many)
                    {
                        for (int n = from; n < from + many; n++)
                        {
                            CarveSet set = SnowDeepCarve.Empty();
                            void In(long id, CarveSkin skin, float x, float y) => set.Things[set.Many++] = new CarveThing { Id = id, Whose = id, Skin = skin, Leaves = 0.04f, At = MatrixD.CreateWorld(_frame.Out(new Vector3(x, y, SnowDeepCarveStubs.Ground(0f, 0f) + 0.1f)), _frame.North, _frame.Up) };
                            In(50, ship, -40f, -95f);
                            if (n < 30)
                                In(51, ship, 131f, -95f);
                            In(52, rover, -10f + 0.25f * n, 9f);
                            Step(device, eye, 1f / 60f, set);
                            if (n < 30)
                                roverWaited = Math.Max(roverWaited, SnowDeepCarve.WaitedOf(52));
                            shipsWaited = Math.Max(shipsWaited, SnowDeepCarve.WaitedOf(50));
                        }
                    }

                    Look(0, 30);
                    bool told = SnowDeepCarve.NoRoomFor(50) && SnowDeepCarve.NoRoomFor(51) && !SnowDeepCarve.NoRoomFor(52);
                    Look(30, 10);
                    Expect("what finds no room at all is known for it, and keeps nobody waiting", told && shipsWaited > 20 && roverWaited == 0 && !SnowDeepCarve.NoRoomFor(50) && SnowDeepCarve.WaitedOf(50) == 0, "two of 170 x 170 m beside a rover: the rover waited " + roverWaited + " frames at the most, the ships all " + shipsWaited + "; once the second has gone the first is carved");
                }
            }
            finally
            {
                foreach (IDisposable one in made)
                    one.Dispose();
            }
        }

        // What a trail loses when two rovers take turns: the finest slice under one of them, alone and beside the other, against the same way carved in steps four times as short.
        private static void Turns(Device device, string folder)
        {
            const float lies = 0.6f;
            foreach ((float speed, int frames, float wide, float round) in new[] { (5f, 90, 10.6f, 0f), (15f, 40, 10.6f, 0f), (30f, 24, 10.6f, 0f), (5f, 90, 10.6f, 45f), (15f, 40, 10.6f, 45f), (30f, 24, 10.6f, 180f), (30f, 24, 12f, 0f) })
            {
                CarveSkin hull = SnowDeepCarveStubs.Hull(device, wide, 10.6f), wheel = SnowDeepCarveStubs.Things(device, SnowDeepCheck.Frame(Over(0f, 0f), 0f, 25f, 1920, 1080), 0f).Things[1].Skin;
                // It goes from y = -7.37 on (the made-up ground has its corners at whole metres: steps of half a metre must not come down on them), straight or round a bend to the right; six wheels, each on the ground, the belly 35 cm over them.
                void Rover(CarveSet set, long id, float x0, float gone)
                {
                    double turned = round > 0f ? gone / round : 0.0;
                    var ahead = new Vector2((float)Math.Sin(turned), (float)Math.Cos(turned));
                    var at = new Vector2(x0 + (round > 0f ? round * (1f - ahead.Y) : 0f), -7.37f + (round > 0f ? round * ahead.X : gone));
                    float sum = 0f;
                    Vector3 way = _frame.East * ahead.X + _frame.North * ahead.Y, side = _frame.East * ahead.Y - _frame.North * ahead.X;
                    int first = set.Many++;
                    for (int k = 0; k < 6; k++)
                    {
                        Vector2 on = at + new Vector2(ahead.Y, -ahead.X) * ((k & 1) == 0 ? -1f : 1f) * (wide / 2f - 0.5f) + ahead * (k / 2 - 1) * 4f;
                        float high = SnowDeepCarveStubs.Ground(on.X, on.Y), rolled = gone / SnowDeepCarveStubs.WheelRadius;
                        sum += high / 6f;
                        // (Its axle lies along its own z.)
                        set.Things[set.Many++] = new CarveThing { Id = id + 1 + k, Whose = id, Skin = wheel, Leaves = 0.06f, At = MatrixD.CreateWorld(_frame.Out(new Vector3(on.X, on.Y, high + SnowDeepCarveStubs.WheelRadius)), side, way * (float)Math.Sin(rolled) + _frame.Up * (float)Math.Cos(rolled)) };
                    }

                    set.Things[first] = new CarveThing { Id = id, Whose = id, Skin = hull, Leaves = 0.04f, At = MatrixD.CreateWorld(_frame.Out(new Vector3(at.X, at.Y, sum + 0.35f)), way, _frame.Up) };
                }

                int waited = 0;
                float cells = 0f;
                float[] Drive(int steps, bool two)
                {
                    Vector3 eye = Over(4f, 0f);
                    Begin(device, lies, eye);
                    waited = 0;
                    for (int n = 0; n <= frames * steps || SnowDeepCarve.WaitLast > 0; n++)
                    {
                        float gone = speed / 60f / steps * Math.Min(n, frames * steps);
                        CarveSet set = SnowDeepCarve.Empty();
                        Rover(set, 100, 9f, gone);
                        if (two)
                            Rover(set, 200, 9f - wide - 3f, gone);
                        Step(device, eye, 1f / 60f / steps, set);
                        waited += SnowDeepCarve.WaitedOf(100) > 0 ? 1 : 0;
                    }

                    Seen seen = Look(device, 0);
                    cells = seen.T;
                    int across = (int)((wide + 4f) / seen.T), along = (int)(26f / seen.T);
                    var high = new float[across * along];
                    for (int y = 0; y < along; y++)
                        for (int x = 0; x < across; x++)
                        {
                            double px = 9f - wide / 2f - 1.2f + (x + 0.5) * seen.T, py = -14f + (y + 0.5) * seen.T;
                            high[x + across * y] = Math.Min(seen.X(px, py), lies + seen.Y(px, py));
                        }

                    return high;
                }

                float[] best = Drive(4, false), alone = Drive(1, false), turns = Drive(1, true);
                int turned_ = waited, wideCells = (int)((wide + 4f) / cells);
                // (Round a bend its box grows wider than 14.4 m, its cells are 4 cm then, and both go into one picture: fewer turns.)
                // How far off the heights are; and by how much the edge of what lies lower than half has moved: the ground between the two edges by the length of the edge.
                double shift = 0.0;
                string Against(float[] one)
                {
                    var off = new List<double>();
                    int other = 0, edge = 0;
                    for (int k = 0; k < best.Length; k++)
                    {
                        bool low = best[k] < 0.5f * lies;
                        if (best[k] < lies - 0.02f || one[k] < lies - 0.02f || best[k] > lies + 0.01f || one[k] > lies + 0.01f)
                            off.Add(Math.Abs(best[k] - one[k]));
                        other += low != one[k] < 0.5f * lies ? 1 : 0;
                        edge += k % wideCells + 1 < wideCells && low != best[k + 1] < 0.5f * lies ? 1 : 0;
                        edge += k + wideCells < best.Length && low != best[k + wideCells] < 0.5f * lies ? 1 : 0;
                    }

                    off.Sort();
                    shift = 100.0 * other * cells / Math.Max(edge, 1);
                    return "heights " + F(100.0 * off.Average(), "0.00") + " cm off on the average, " + F(100.0 * off[off.Count * 95 / 100], "0.0") + " in one place of twenty, edges " + F(shift, "0.00") + " cm";
                }

                string by = Against(alone), and = Against(turns);
                Expect("a rover " + F(wide, "0.0") + " m wide at " + F(speed, "0") + " m/s, " + (round > 0f ? "round a bend of " + F(round, "0") + " m" : "straight"), turned_ >= frames / 4 && shift < 2.0, "alone: " + by + "; in turns, " + F(speed / 30f, "0.00") + " m at a time (it waited in " + turned_ + " of " + frames + " frames): " + and);
                if (folder.Length > 0)
                    foreach ((string name, float[] of) in new[] { ("best", best), ("alone", alone), ("turns", turns) })
                    {
                        var bytes = new byte[of.Length * 4];
                        System.Buffer.BlockCopy(of, 0, bytes, 0, bytes.Length);
                        File.WriteAllBytes(Path.Combine(folder, "turns-" + F(speed, "0") + "-" + F(wide, "0") + "-" + F(round, "0") + "-" + name + "-" + wideCells + ".f32"), bytes);
                    }
            }
        }

        // Read from a save, and saved again before the drawing thread has had its turn: the worker still has that copy while the same ground is driven over again and again, and it stays as it was.
        private static void Saves(Device device)
        {
            void Drive()
            {
                for (int n = 0; n <= 75; n++)
                    Step(device, Over(0f, -1f), 1f / 60f, SnowDeepCarveStubs.Things(device, _frame, n / 60f));
                CarveSet stands = SnowDeepCarveStubs.Things(device, _frame, 1.25f);
                Step(device, Over(0f, -1f), 1f / 60f, stands);
                for (int n = 0; n < 200; n++)
                    Step(device, Over(0f, -1f), 1f / 60f, null);
            }

            Begin(device, 0.6f, Over(0f, -1f));
            Drive();
            byte[] was = Written(SnowDeepCarve.CopyOut() as SnowDeepCarve.Saved);
            SnowDeepCarve.Reset();
            SnowDeepCarve.Wading = true;
            using (var from = new BinaryReader(new MemoryStream(was, false)))
                SnowDeepCarve.Read(from);
            var held = SnowDeepCarve.CopyOut() as SnowDeepCarve.Saved;
            int first = SnowDeepCarve.KeptMany;
            for (int n = 0; n < 3; n++)
                Drive();
            byte[] now = Written(held);
            int other = 0;
            for (int k = 0; k < Math.Min(was.Length, now.Length); k++)
                other += was[k] != now[k] ? 1 : 0;
            Expect("a save of what was just read is not written over", was.Length == now.Length && other == 0 && first == 0 && held.Many > 20, held.Many + " tiles, " + other + " of " + was.Length + " bytes others after the ground has been driven over three times; " + SnowDeepCarve.Status);
        }

        // The dial of the prints at 0, and the carving held by a fault: let go of once, and not in each frame; and there again when it is wanted.
        private static void Rests(Device device)
        {
            string Frames(int many, float prints, out int times, out double ms)
            {
                int before = SnowDeepCarve.LetGoes;
                var took = new List<double>();
                for (int n = 0; n < many; n++)
                {
                    _frame = Next(_frame, Over(0f, -1f), 1f / 60f);
                    _frame.Prints = prints;
                    long a = System.Diagnostics.Stopwatch.GetTimestamp();
                    SnowDeepCarve.Step(device, device.ImmediateContext, _frame);
                    took.Add((System.Diagnostics.Stopwatch.GetTimestamp() - a) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }

                times = SnowDeepCarve.LetGoes - before;
                took.Sort();
                ms = took[many / 2];
                return "let go of " + times + " times in " + many + " frames, " + F(ms, "0.0000") + " ms a frame in the middle";
            }

            void Drive()
            {
                for (int n = 0; n < 40; n++)
                    Step(device, Over(0f, -1f), 1f / 60f, SnowDeepCarveStubs.Things(device, _frame, n / 60f));
            }

            Begin(device, 0.6f, Over(0f, -1f));
            Drive();
            SnowDeepCarve.KeepMany(_frame);
            string said = Frames(100, 0f, out int off, out _);
            Expect("with the prints at 0 it is let go of once", off == 1 && SnowDeepCarve.View == null, said + ", with " + SnowDeepCarve.KeptMany + " tiles kept");
            Drive();
            Expect("and carves again when they are back", SnowDeepCarve.View != null && SnowDeepCarve.ThingsLast > 0, SnowDeepCarve.Status);
            // (Three stops: it is not tried again by itself.)
            for (int n = 0; n < 3; n++)
            {
                Faults.SnowCarve.Stopped = false;
                Faults.Stop(Faults.SnowCarve, "a check");
            }

            said = Frames(100, 1f, out int held, out _);
            Expect("held by a fault it is let go of once", held == 1 && SnowDeepCarve.View == null, said);
            SnowDeepCarve.Forget();
            Expect("and forgotten while it rests, nothing is kept", SnowDeepCarve.KeptMany == 0, SnowDeepCarve.KeptMany + " tiles");
            Faults.Retry(Faults.SnowCarve);
            Drive();
            Expect("tried again it carves", SnowDeepCarve.View != null && SnowDeepCarve.ThingsLast > 0, SnowDeepCarve.Status);
            SnowDeepCarve.Reset();
        }

        // The rover and the walker of the stubs, and more rovers beside the first.
        private static CarveSet Rovers(Device device, float seconds, float speed, int rovers)
        {
            CarveSet set = SnowDeepCarveStubs.Things(device, _frame, seconds, speed);
            int many = set.Many;
            for (int r = 1; r < rovers; r++)
                for (int k = 0; k < many; k++)
                {
                    CarveThing one = set.Things[k];
                    if (one.Whose != 1)
                        continue;
                    one.Id += 100 * r;
                    one.Whose += 100 * r;
                    one.At.Translation += (Vector3D)(_frame.East * (r % 5 * 3.6f - 16f) + _frame.North * (r / 5 * 9f));
                    set.Things[set.Many++] = one;
                }

            return set;
        }

        // Each step of the carving by itself: the card's clock is read where SnowDeepCarve.TestMark is called. (The steps overlap a little on a card: their sum is near the whole, not the same.)
        private static void StepTimes(Device device)
        {
            DeviceContext c = device.ImmediateContext;
            int frames = int.TryParse(Environment.GetEnvironmentVariable("WS_CARVE_FRAMES"), out int told) ? told : 150;
            var clocks = new List<Query>();
            try
            {
                foreach (int rovers in new[] { 1, 10 })
                {
                    var took = new Dictionary<string, List<double>>();
                    var order = new List<string>();
                    Begin(device, 0.6f, Over(0f, 0f));
                    for (int n = 0; n < frames; n++)
                    {
                        SnowDeepCarve.Give(Rovers(device, n / 60f, 8f, rovers));
                        _frame = Next(_frame, Over(0f, 0f), 1f / 60f);
                        if (n == 0)
                            SnowDeepStubs.Fill(device, c, _frame, "gl");
                        var names = new List<string>();
                        void Mark(string name)
                        {
                            if (clocks.Count == names.Count)
                                clocks.Add(new Query(device, new QueryDescription { Type = QueryType.Timestamp }));
                            c.End(clocks[names.Count]);
                            names.Add(name);
                        }

                        QueryDataTimestampDisjoint at;
                        using (var rate = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                        {
                            c.Begin(rate);
                            Mark("");
                            SnowDeepCarve.TestMark = Mark;
                            SnowDeepCarve.Step(device, c, _frame);
                            SnowDeepCarve.TestMark = null;
                            c.End(rate);
                            while (!c.GetData(rate, out at))
                                System.Threading.Thread.Sleep(0);
                        }

                        var when = new long[names.Count];
                        for (int k = 0; k < names.Count; k++)
                            while (!c.GetData(clocks[k], out when[k]))
                                System.Threading.Thread.Sleep(0);
                        if (at.Disjoint || n < frames / 4)
                            continue;
                        names.Add("all");
                        for (int k = 1; k < names.Count; k++)
                        {
                            if (!took.TryGetValue(names[k], out List<double> of))
                            {
                                took[names[k]] = of = new List<double>();
                                order.Add(names[k]);
                            }

                            of.Add((k < when.Length ? when[k] - when[k - 1] : when[k - 1] - when[0]) * 1000.0 / at.Frequency);
                        }
                    }

                    foreach (List<double> of in took.Values)
                        of.Sort();
                    _say("  the steps with " + rovers + " rover" + (rovers > 1 ? "s" : "") + " and a walker, the card, ms in the middle (one of twenty over): " + string.Join("; ", order.Select(k => k + " " + F(took[k][took[k].Count / 2]) + " (" + F(took[k][took[k].Count * 95 / 100]) + ")")));
                    Expect("the steps are timed", order.Contains("into the map, banks") && !Faults.SnowCarve.Stopped, order.Count + " of them");
                }
            }
            finally
            {
                SnowDeepCarve.TestMark = null;
                foreach (Query one in clocks)
                    one.Dispose();
            }
        }

        private static void Times(Device device)
        {
            DeviceContext c = device.ImmediateContext;
            // A hole, once; and with all kept that may be.
            Begin(device, 0.6f, Over(0f, 0f));
            Step(device, Over(0f, 0f), 1f / 60f, SnowDeepCarveStubs.Things(device, _frame, 0f));
            using (ShaderResourceView stands = HoleAt(device, 3f, 2f, 0.4f))
            {
                var holes = new List<double>();
                for (int n = 0; n < 40; n++)
                {
                    SnowDeepCarve.Emptied(new Vector2(1f, 0f), new Vector2(5f, 4f), stands);
                    _frame = Next(_frame, Over(0f, 0f), 1f / 60f);
                    holes.Add(LightCheck.Timed(device, 1, () => SnowDeepCarve.Step(device, c, _frame), null));
                }

                holes.Sort();
                _say("  a hole of 2.5 m, in its one frame: the card " + F(holes[20]) + " ms");
            }

            Begin(device, 0.6f, Over(0f, 0f));
            Step(device, Over(0f, 0f), 1f / 60f, SnowDeepCarveStubs.Things(device, _frame, 0f));
            SnowDeepCarve.KeepMany(_frame);
            var walks = new List<double>();
            for (int n = 0; n < 300; n++)
            {
                CarveSet set = SnowDeepCarveStubs.Things(device, _frame, n / 60f);
                SnowDeepCarve.Give(set);
                _frame = Next(_frame, Over(0f, 0.3f * n), 1f / 60f);
                long a = System.Diagnostics.Stopwatch.GetTimestamp();
                SnowDeepCarve.Step(device, c, _frame);
                walks.Add((System.Diagnostics.Stopwatch.GetTimestamp() - a) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                LightCheck.Timed(device, 1, () => { }, null);
            }

            walks.Sort();
            _say("  the camera at 18 m/s with " + SnowDeepCarve.KeptMany + " tiles kept: the drawing thread " + F(walks[150]) + " ms, " + F(walks[285]) + " in one of twenty, " + F(walks[299]) + " at the most");
            CarveSkin hull = SnowDeepCarveStubs.Hull(device, 30f, 240f);
            foreach (string which in new[] { "nobody", "rover at 8 m/s and a walker", "rover at 100 m/s and a walker", "ten rovers and a walker", "a ship of 240 x 30 m, sliding at 8 m/s over the camera" })
            {
                Begin(device, 0.6f, Over(0f, 0f));
                float speed = which.Contains("100") ? 100f : 8f;
                int rovers = which.StartsWith("ten", StringComparison.Ordinal) ? 10 : 1;
                var each = new List<double>();
                var own = new List<double>();
                // (Each frame by itself; the median and the longest.)
                for (int n = 0; n < 150; n++)
                {
                    float s = n / 60f;
                    if (speed > 50f)
                        s = n % 18 / 60f;
                    if (which.StartsWith("a ship", StringComparison.Ordinal))
                    {
                        CarveSet ship = SnowDeepCarve.Empty();
                        SnowDeepCarveStubs.Lies(ship, _frame, hull, new Vector3(0f, 8f * s - 10f, SnowDeepCarveStubs.Ground(0f, 0f) + 0.1f));
                        SnowDeepCarve.Give(ship);
                    }
                    else
                        SnowDeepCarve.Give(Rovers(device, which == "nobody" && n > 20 ? 20f / 60f : s, speed, rovers));
                    _frame = Next(_frame, Over(0f, 0f), 1f / 60f);
                    if (n == 0)
                        SnowDeepStubs.Fill(device, c, _frame, "gl");
                    long began = System.Diagnostics.Stopwatch.GetTimestamp();
                    double took = 0.0;
                    double ms = LightCheck.Timed(device, 1, () =>
                    {
                        long a = System.Diagnostics.Stopwatch.GetTimestamp();
                        SnowDeepCarve.Step(device, c, _frame);
                        took = (System.Diagnostics.Stopwatch.GetTimestamp() - a) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    }, null);
                    if (n < 40)
                        continue;
                    each.Add(ms);
                    own.Add(took);
                }

                each.Sort();
                own.Sort();
                _say("  " + which + ": the card " + F(each[each.Count / 2]) + " ms a frame, " + F(each[each.Count * 95 / 100]) + " in one of twenty; the drawing thread " + F(own[own.Count / 2]) + ", " + F(own[own.Count * 95 / 100]) + "; " + SnowDeepCarve.ThingsLast + " things in " + SnowDeepCarve.GroupsLast
                    + " groups, " + SnowDeepCarve.WorkLast + " lots of 64 cells, " + SnowDeepCarve.WaitLast + " waiting" + (Faults.SnowCarve.Stopped ? "; STOPPED " + Faults.Says(Faults.SnowCarve) : ""));
            }
        }
    }
}
