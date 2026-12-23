using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // More of the yard of Splashes.Test.cs: the splashes by the maps of the rain that the game has for its grids (the yard's other checks go along each line through the blocks),
    // a railing, a lamp by a window at night, and a camera that walks (tools\splash-check.ps1 -What maps+leaves+look).
    internal static unsafe partial class Sky
    {
        private static int _yardMaps;                   // 0: no maps; 1: a station's; 2: a ship's, which are a cell to a place
        private static bool _yardRails;                 // whether the railing stands on the deck
        private static Vector3? _yardLampAt;            // a lamp that shines all round, metres in the yard

        private static readonly BoundingBox[] YardRail = MadeRail();
        private static BoundingBox[] _yardRailed;       // (made when first asked for: which file's fields come first is not said)
        private static BoundingBox[] YardRailed => _yardRailed ?? (_yardRailed = Joined(YardBlocks, YardRail));

        private static BoundingBox[] MadeRail()
        {
            var all = new List<BoundingBox>();
            for (int n = 0; n <= 5; n++)
                all.Add(new BoundingBox(new Vector3(-6f + n * 1.25f - 0.03f, 0f, -9.03f), new Vector3(-6f + n * 1.25f + 0.03f, 1f, -8.97f)));
            foreach (float high in new[] { 0.5f, 1f })
                all.Add(new BoundingBox(new Vector3(-6f, high - 0.03f, -9.03f), new Vector3(0.25f, high + 0.03f, -8.97f)));
            return all.ToArray();
        }

        private static BoundingBox[] Joined(BoundingBox[] one, BoundingBox[] other)
        {
            var all = new List<BoundingBox>(one);
            all.AddRange(other);
            return all.ToArray();
        }

        private static bool RailIn(Vector3 middleOfPart)
        {
            var part = new BoundingBox(middleOfPart - new Vector3(0.3125f), middleOfPart + new Vector3(0.3125f));
            foreach (BoundingBox bar in YardRail)
                if (part.Intersects(bar))
                    return true;
            return false;
        }

        private static int[] _yardOccupied;

        private static int[] YardOccupied()
        {
            if (_yardOccupied != null)
                return _yardOccupied;
            var some = new List<int>();
            for (int n = 0; n < _yardBlocks.Cells.Length / 2; n++)
                if ((_yardBlocks.Cells[2 * n] | _yardBlocks.Cells[2 * n + 1]) != 0)
                    some.Add(n);
            return _yardOccupied = some.ToArray();
        }

        private static uint[] _yardPaths;

        private static uint[] YardPaths()
        {
            if (_yardPaths != null)
                return _yardPaths;
            var paths = new RainPaths(YardDims);
            while (!paths.Step(_yardBlocks, 0, long.MaxValue)) { }
            return _yardPaths = paths.Ready;
        }

        // The maps of the rain through the grids, as ShelterFeed.OnFrame has them drawn before anything of a frame.
        private static void YardDrawMaps(Device device)
        {
            if (_yardMaps <= 0 || _testState.Count == 0)
                return;
            RainDirections.Observe(_testState);
            RainDirections.Frame(device, RainDirections.Selector | 7);
            if (!RainDirections.Ready)
                throw new InvalidOperationException("the maps of the rain were not made");
        }

        private static void YardLamp(ref Constants data, YardMoment now)
        {
            if (_yardNight)
                data.SunGives = new Vector4(0f, 0f, 0f, data.SunGives.W);
            if (_yardLampAt == null)
                return;
            data.LampAt0 = new Vector4(YardWorld(_yardLampAt.Value + now.Went - now.Eye), 14f);
            data.LampHue0 = new Vector4(new Vector3(1f, 0.8f, 0.55f) * 2f, -1f);
            data.LampAim0 = new Vector4(0f, 1f, 0f, 0f);
            data.Falls4.Y = 1f;
        }

        // The same places as ever, by the maps: nothing on what is dry, and (a station's are drawn as finely as its blocks) as many as along the lines.
        private static void YardOnMaps(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            foreach (int kind in new[] { 1, 2 })
            {
                _yardMaps = kind;
                RainDirections.Release();
                YardSay(kind == 1 ? "  by the maps of a station" : "  by the maps of a ship, a cell to a place");
                YardPlaces(device, context, want, falls);
            }

            YardLeaning(device, context, want);
            _yardMaps = 0;
            RainDirections.Release();
        }

        // The rain laid over by the wind, seen from over the deck: how many land on each kind of surface by the maps of a station and of a ship, against how many do along the lines through the blocks,
        // which is what is true. (A ship's deck had none at all once the rain leant more than it fell.) With -Out it leaves a picture of where they landed: by the lines, a station's maps, a ship's.
        private static void YardLeaning(Device device, DeviceContext context, RainDrops.Wanted want)
        {
            const float dt = 1f / 60f;
            string[] kinds = { "open deck", "ground round it", "windward faces of walls" };
            YardMoment now = YardFrom(new Vector3(-7f, 9f, -9f), 25f, 42f);
            using (var into = new YardPicture(device, 960, 540))
                foreach (float lean in new[] { 0.5f, 1f, 1.5f, 2.6f, 6f })
                {
                    Vector3 falls = new Vector3(lean, -1f, 0.2f * lean) * 8f;
                    var many = new int[3, 3];
                    var dry = new int[3];
                    const int side = 320;
                    using (var picture = new System.Drawing.Bitmap(3 * side + 20, side))
                    {
                        for (int kind = 0; kind < 3; kind++)
                        {
                            _yardMaps = kind;
                            _yardGround = null;
                            _yardNet = null;
                            RainDirections.Release();
                            YardSee(context, into, now, want.Lens, false);
                            for (int n = 0; n < 240; n++)
                            {
                                YardFrame(device, context, into, now, want, falls, dt, false, false, null);
                                foreach (Landed one in YardLanded(device, context, now, dt))
                                {
                                    if (one.Pane)
                                        continue;
                                    int on = one.Normal.Y > 0.97f ? Math.Abs(one.At.Y) < 0.06f ? 0 : one.At.Y < -1f ? 1 : -1 : one.Normal.X < -0.97f ? 2 : -1;
                                    if (on >= 0)
                                        many[kind, on]++;
                                    dry[kind] += YardDry(one.At, one.Normal, falls) ? 1 : 0;
                                    int x = (int)((one.At.X + 20f) * 8f), y = (int)((20f - one.At.Z) * 8f);
                                    if (x >= 0 && x < side && y >= 0 && y < side)
                                        picture.SetPixel(x + kind * (side + 10), y, one.Normal.Y > 0.97f ? System.Drawing.Color.White : System.Drawing.Color.Orange);
                                }
                            }
                        }

                        picture.Save(System.IO.Path.Combine(TestSplashOut, "leaning-" + lean.ToString("0.0", CultureInfo.InvariantCulture) + TestSplashTag + ".png"));
                    }

                    var said = new StringBuilder();
                    for (int on = 0; on < 3; on++)
                        said.AppendFormat(CultureInfo.InvariantCulture, "; {0} {1}, {2} ({3:P0}), {4} ({5:P0})", kinds[on], many[0, on], many[1, on], many[1, on] / Math.Max(many[0, on], 1.0), many[2, on], many[2, on] / Math.Max(many[0, on], 1.0));
                    bool good = many[2, 0] > 0.5 * many[0, 0] && dry[1] <= dry[0] + 20;
                    for (int on = 0; on < 3; on++)
                        good &= Math.Abs(many[1, on] - many[0, on]) <= 5.0 * Math.Sqrt(2.0 * many[0, on]);
                    YardJudge(good, "leaning {0:0.0}, landed in 4 s by the lines, by a station's maps, by a ship's{1}; of all of them on dry places {2}, {3}, {4}", lean, said, dry[0], dry[1], dry[2]);
                }

            _yardGround = null;
        }

        // What lies in every slot of the stages that are used, the pictures drawn into, and how it is laid over: by the address of each.
        private static List<IntPtr> YardStages(DeviceContext context, bool vertex)
        {
            var all = new List<IntPtr>();
            Action<SharpDX.ComObject[]> note = things => { foreach (SharpDX.ComObject one in things) { all.Add(one == null ? IntPtr.Zero : one.NativePointer); one?.Dispose(); } };
            foreach (CommonShaderStage stage in vertex ? new CommonShaderStage[] { context.VertexShader } : new CommonShaderStage[] { context.PixelShader, context.ComputeShader })
            {
                note(stage.GetShaderResources(0, 128));
                note(stage.GetConstantBuffers(0, 14));
                note(stage.GetSamplers(0, 16));
            }

            if (!vertex)
            {
                note(context.ComputeShader.GetUnorderedAccessViews(0, 8));
                note(context.OutputMerger.GetRenderTargets(8));
            }

            return all;
        }

        // What is left behind on the stages with splashes and without them, how the depth picture is, and what an error in them does.
        private static void YardLeaves(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            YardMoment now = YardFrom(new Vector3(1.6f, 1.75f, -6.2f), 65f, 2f);
            float was = WeatherState.Splashes;
            using (var into = new YardPicture(device, 960, 540))
            {
                YardSee(context, into, now, want.Lens, false);
                Action<int> frames = many => { for (int n = 0; n < many; n++) YardFrame(device, context, into, now, want, falls, dt, true, true, null); };
                Func<double> bright = () =>
                {
                    context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f));
                    frames(1);
                    double sum = 0.0;
                    foreach (float v in YardRead(device, context, into)) sum += v;
                    return sum;
                };
                WeatherState.Splashes = 0f;
                frames(3);
                List<IntPtr> without = YardStages(context, false), withoutV = YardStages(context, true);
                double dropsAlone = bright();
                WeatherState.Splashes = 1f;
                frames(12);
                List<IntPtr> with = YardStages(context, false), withV = YardStages(context, true);
                int other = 0, otherV = 0;
                for (int n = 0; n < with.Count; n++) other += with[n] != without[n] ? 1 : 0;
                for (int n = 0; n < withV.Count; n++) otherV += withV[n] != withoutV[n] ? 1 : 0;
                YardJudge(other == 0 && otherV == 0, "what is left in {0} slots of the stages and the pictures drawn into, with splashes against without: {1} differ, {2} on the vertex stage", with.Count + withV.Count, other, otherV);

                double both = bright();
                // An error in them.
                TestFault = Faults.Splashes.Number;
                TestFaultTimes = 1f;
                frames(1);
                bool stopped = Faults.Splashes.Stopped, dropsGo = !Faults.Drops.Stopped;
                int before = _splashRuns;
                double after = bright();
                TestFault = TestFaultTimes = 0f;
                YardJudge(stopped && dropsGo && _splashRuns == before && both > dropsAlone * 1.02 && Math.Abs(after / dropsAlone - 1.0) < 0.5 * (both / dropsAlone - 1.0), "an error in them stops them alone: they {0}, the falling drops {1}; the light of all that falls {2:0} with them, {3:0} without, {4:0} after the error", stopped ? "stopped" : "WENT ON", dropsGo ? "go on" : "STOPPED", both, dropsAlone, after);
                Faults.Clear(Faults.Splashes);
                frames(12);
                YardJudge(!Faults.Splashes.Stopped && _splashRuns >= before + 12 && YardLanded(device, context, now, dt, true).Count > 100, "tried again they run: {0} live", YardLanded(device, context, now, dt, true).Count);

                // It stops raining, and begins again: those that were there are over.
                List<Landed> had = YardLanded(device, context, now, dt, true);
                YardFrame(device, context, into, now, want, falls, 0.5f, true, true, null);
                float clock = _yardClock(device, context);
                int old = 0;
                foreach (Landed one in had) old += clock - one.Born < Splashes.LifeIs * 1.3f ? 1 : 0;
                YardJudge(old == 0, "half a second without a picture: {0} of {1} from before it are still there", old, had.Count);
            }

            WeatherState.Splashes = was;
        }

        private static void YardLooks(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            _yardRails = true;
            _yardBlocks = null;
            _yardOccupied = null;
            var night = new Vector3(2.2f, 2.6f, -3f);
            var views = new[]
            {
                new { Name = "railing", At = YardFrom(new Vector3(-2.6f, 1.7f, -11.2f), -12f, 24f), Hard = 1f, Lamp = (Vector3?)null, Walk = Vector3.Zero, Frames = 1 },
                new { Name = "railing-close", At = YardFrom(new Vector3(-2.9f, 1.75f, -10.3f), 5f, 40f), Hard = 1f, Lamp = (Vector3?)null, Walk = Vector3.Zero, Frames = 8 },
                new { Name = "far", At = YardFrom(new Vector3(-14f, 9f, -28f), 25f, 16f), Hard = 1f, Lamp = (Vector3?)null, Walk = Vector3.Zero, Frames = 1 },
                new { Name = "very-light", At = YardFrom(new Vector3(-3f, 1.75f, -10f), 0f, 35f), Hard = 0.2f, Lamp = (Vector3?)null, Walk = Vector3.Zero, Frames = 1 },
                new { Name = "lamp-window-outside", At = YardFrom(new Vector3(1.6f, 1.75f, -6.2f), 65f, 2f), Hard = 1f, Lamp = (Vector3?)night, Walk = Vector3.Zero, Frames = 1 },
                new { Name = "lamp-window-inside", At = YardFrom(new Vector3(6.2f, 1.7f, -4.6f), -98f, -2f), Hard = 1f, Lamp = (Vector3?)night, Walk = Vector3.Zero, Frames = 1 },
                new { Name = "lamp-in-the-room", At = YardFrom(new Vector3(1.6f, 1.75f, -6.2f), 65f, 2f), Hard = 1f, Lamp = (Vector3?)new Vector3(6.2f, 2.6f, -5f), Walk = Vector3.Zero, Frames = 1 },
                new { Name = "walk", At = YardFrom(new Vector3(-6f, 1.75f, -12f), 20f, 25f), Hard = 1f, Lamp = (Vector3?)null, Walk = new Vector3(4f, 0f, 3f), Frames = 8 },
                new { Name = "walk-window", At = YardFrom(new Vector3(2.2f, 1.7f, -6f), 85f, 0f), Hard = 1f, Lamp = (Vector3?)null, Walk = new Vector3(0f, 0f, 3f), Frames = 8 },
            };
            string[] only = TestSplashOnly.Length > 0 ? TestSplashOnly.Split('+') : null;
            using (var into = new YardPicture(device, (int)Math.Max(TestSplashWide, 640f), (int)Math.Max(TestSplashWide, 640f) * 9 / 16))
                foreach (var view in views)
                {
                    if (only != null && Array.IndexOf(only, view.Name) < 0)
                        continue;
                    _yardLampAt = view.Lamp;
                    YardRain(device, context, use, view.Hard);
                    float white = 0f;
                    const int before = 18;
                    for (int n = 0; n < before + view.Frames; n++)
                    {
                        YardMoment now = view.At;
                        if (view.Walk != Vector3.Zero)
                        {
                            Vector3 went = view.Walk * (n * dt);
                            now = new YardMoment { Eye = now.Eye + went, Ahead = now.Ahead, Right = now.Right, Up = now.Up, Camera = now.Camera + (Vector3D)YardWorld(went) };
                        }

                        if (n == 0 || view.Walk != Vector3.Zero)
                            YardSee(context, into, now, want.Lens, false);
                        if (n < before)
                        {
                            YardFrame(device, context, into, now, want, falls, dt, false, false, null);
                            continue;
                        }

                        if (n == before)
                            white = YardWhite(YardLanded(device, context, now, dt, true));
                        YardPaint(context, into, white * (view.Lamp != null ? 0.15f : 1f), new Vector3(0.55f, 0.6f, 0.68f) * white * (view.Lamp != null ? 0.1f : 1f));
                        YardFrame(device, context, into, now, want, falls, dt, true, true, null);
                        string name = Path.Combine(TestSplashOut, "check-" + view.Name + (view.Frames > 1 ? "-" + (n - before) : "") + TestSplashTag + ".png");
                        YardSave(YardRead(device, context, into), into.Wide, into.Tall, TestSplashShown > 0f ? TestSplashShown : 1f / Math.Max(white, 1e-6f), name);
                        if (n == before)
                            YardSay("  {0}: the light of one {1:0.00000}, {2} live", view.Name, white, YardLanded(device, context, now, dt, true).Count);
                    }
                }

            _yardLampAt = null;
            _yardRails = false;
            _yardBlocks = null;
            _yardOccupied = null;
        }
    }
}
