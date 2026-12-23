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
    // The yard of Splashes.Test.cs with the gusts of the game going over it, for the drops they shake off wet edges (EdgeDrips.Gusts.cs).
    // tools\splash-check.ps1 -What airdrips+airtime
    internal static unsafe partial class Sky
    {
        public static float TestAirWind = 8f, TestAirGusts = 1.1f, TestAirFrames = 120f, TestAirEach = 0.0333333f, TestAirFrom = -1f, TestAirDark = 0.22f;     // the wind, m/s; how gusty it is; how many frames of how many seconds; from which moment on (under 0: a little before the hardest gust front of two minutes comes); and how dark what stands behind the rain is

        private static readonly Vector3 AirGoes = Vector3.Normalize(new Vector3(1f, 0f, 0.25f));       // the way of the wind in the yard
        private static Vector3D _airDrift;
        private static float _airHere;
        private static float[] _airMap;

        // The gusts at a moment: how far they have been carried, and what the falling drops do (RainDrops.Move). Gives how the rain falls in the yard.
        private static Vector3 AirBlows(YardMoment now, double clock, float pace, float seconds)
        {
            Vector3 wind = YardWorld(AirGoes) * TestAirWind;
            _airDrift = (Vector3D)wind * clock;
            _testData.Gusty = new Vector4(Gusts.Wrapped(_airDrift, Gusts.Wrap), TestAirGusts);
            _testData.HerePos = new Vector4(Gusts.Wrapped(now.Camera, Gusts.Wrap), 0f);
            _testData.DriftMore.X = now.Eye.Y - YardGround;
            _airHere = Gusts.Signal(Gusts.Wrapped(now.Camera - _airDrift, Gusts.Wrap));
            return (AirGoes * Gusts.Speed(TestAirWind, _airHere, TestAirGusts) + Vector3.Down * 8f) * pace;
        }

        // The card's map of the rain round the camera with the gusts' sheets in it, as PSRainMap draws it over level ground.
        private static void AirRain(DeviceContext context, Resolved use, YardMoment now, float hard)
        {
            const int side = 384;
            if (_airMap == null)
                _airMap = new float[side * side * 4];
            float reach = Math.Max(_testData.FallsAt.W, 100f) * 2.5f, sheets = TestAirGusts * use.PrecipRipple * 1.6f;
            Vector3D foot = now.Camera - (Vector3D)YardWorld(new Vector3(0f, now.Eye.Y - YardGround, 0f)) - _airDrift;
            System.Threading.Tasks.Parallel.For(0, side, y =>
            {
                for (int x = 0; x < side; x++)
                {
                    Vector3 at = _yardEast * (((x + 0.5f) / side * 2f - 1f) * reach) + _yardNorth * (((y + 0.5f) / side * 2f - 1f) * reach);
                    _airMap[(x + y * side) * 4] = hard * use.PrecipDensity * Math.Max(1f + sheets * Gusts.Signal(Gusts.Wrapped(foot + (Vector3D)at, Gusts.Wrap)), 0f);
                    _airMap[(x + y * side) * 4 + 2] = 2f;
                }
            });
            context.UpdateSubresource(_airMap, _rainMap, 0, side * 16);
            context.OutputMerger.SetRenderTargets(_rainMostTarget);
            context.Rasterizer.SetViewport(0, 0, 48, 48);
            context.PixelShader.Set(_rainMostShader);
            context.PixelShader.SetShaderResource(15, _rainMapView);
            context.Draw(3, 0);
            context.PixelShader.SetShaderResource(15, null);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        // How hard it blows, -1 to 1, at a place of the yard at a moment.
        private static float AirGust(Vector3 place, double clock) => Gusts.Signal(Gusts.Wrapped(YardAt + (Vector3D)YardWorld(place) - (Vector3D)(YardWorld(AirGoes) * TestAirWind) * clock, Gusts.Wrap));

        // The moment, some way before which a picture begins, when the wind comes on hardest over a place.
        private static double AirFront(Vector3 place, double before)
        {
            if (TestAirFrom >= 0f)
                return TestAirFrom;
            double best = 0.0, most = -1.0;
            for (double t = 10.0; t < 130.0; t += 0.25)
            {
                double comes = AirGust(place, t + 1.0) - AirGust(place, t - 1.0);
                if (comes > most) { most = comes; best = t; }
            }

            return best - before;
        }

        private static void AirWarm(Device device, DeviceContext context, Resolved use, YardMoment now, float pace, double from)
        {
            YardRain(device, context, use, 1f);
            RainDrops.Put(new Vector3D(1013.3, 407.1, 4.9), Vector3.Zero, Vector3.Zero);
            _yardWas = now.Camera;
            Vector3 falls = AirBlows(now, from, pace, 1f);
            RainDrops.Put(new Vector3D(1013.3, 407.1, 4.9), new Vector3(falls.X, falls.Z, falls.Y), Vector3.Zero);
        }

        private static EdgeDrips.Found AirEdges(YardMoment now, Vector3 falls)
        {
            _testState = YardState(now, falls);
            List<EdgeDrips.Edge> edges = EdgeDrips.Find(_testState, null, _yardUp, WeatherState.EdgeDrips);
            for (int n = 0; n < edges.Count; n++)
            {
                EdgeDrips.Edge edge = edges[n];
                edge.Sure = true;
                edges[n] = edge;
            }

            return EdgeDrips.Made(edges, _testState, YardWorld(falls));
        }

        private static int AirDrips(YardMoment now, Vector3 falls, Vector2 lens, float wet, float pace, float seconds)
        {
            EdgeDrips.Weather(wet, 0f, true, new Vector3(falls.X, falls.Z, falls.Y), seconds);
            EdgeDrips.Blow(_airDrift, YardWorld(AirGoes) * TestAirWind, pace, TestAirGusts);
            return EdgeDrips.Drop(_testState, _yardEast, _yardNorth, _yardUp, YardWorld(now.Right), YardWorld(now.Up), YardWorld(now.Ahead), lens);
        }

        // Forty seconds of it, without a picture: how hard it blows at the roof, and how many drops let go of the edges in sight in each fifth of a second.
        private static void AirTable(string view, YardMoment now, Vector2 lens, float pace, double start, float set)
        {
            var table = new StringBuilder("second,speed,own_today,own,shaken\r\n");
            const int each = 12, rows = 200;
            var many = new int[rows, 3];
            var speed = new float[rows];
            for (int way = 0; way < 2; way++)
            {
                WeatherState.DripsInGusts = way == 0 ? 0f : set;
                Vector3 falls = AirBlows(now, start, pace, 1f);
                EdgeDrips.Put(AirEdges(now, falls), 0.6f, new Vector3(falls.X, falls.Z, falls.Y), 1000.0);
                for (int n = -600; n < rows * each; n++)
                {
                    double t = start + n / 60.0;
                    falls = AirBlows(now, t, pace, 1f / 60f);
                    AirDrips(now, falls, lens, 0.6f, pace, 1f / 60f);
                    if (n < 0)
                        continue;
                    speed[n / each] = Gusts.Speed(TestAirWind, AirGust(new Vector3(-7.5f, 3f, 4f), t), TestAirGusts);
                    for (int k = 0; k < EdgeDrips.LivesNow; k++)
                    {
                        EdgeDrips.Live live = EdgeDrips.Lives[k];
                        if (live.Ago >= 0f && live.Ago < 1f / 60f)
                            many[n / each, (live.Own & 1) != 0 ? 2 : way]++;
                    }
                }
            }

            for (int n = 0; n < rows; n++)
                table.AppendFormat(CultureInfo.InvariantCulture, "{0:0.0},{1:0.00},{2},{3},{4}\r\n", n * each / 60f, speed[n], many[n, 0], many[n, 1], many[n, 2]);
            File.WriteAllText(Path.Combine(TestSplashOut, "drips-table-" + view + TestSplashTag + ".csv"), table.ToString());
        }

        // Moving pictures of the roof and the railing dripping as gusts go over, and a table of how many drops let go against how hard it blew.
        private static void AirDripping(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, float pace)
        {
            float was = WeatherState.DripsInGusts, set = Math.Max(was, 0.01f), splashes = WeatherState.Splashes;
            _yardRails = true;
            _yardBlocks = null;
            var views = new[]
            {
                new { Name = "roof", At = YardFrom(new Vector3(-9.5f, 1.75f, -5.5f), 14f, -7f), Hard = 0.45f },
                new { Name = "after-rain", At = YardFrom(new Vector3(-8.6f, 1.75f, -0.8f), 14f, 6f), Hard = 0f },
            };
            using (var into = new YardPicture(device, (int)TestSplashWide, (int)TestSplashWide * 9 / 16))
                foreach (var view in views)
                {
                    if (TestSplashOnly.Length > 0 && Array.IndexOf(TestSplashOnly.Split('+'), view.Name) < 0)
                        continue;
                    YardSee(context, into, view.At, want.Lens, false);
                    double start = AirFront(new Vector3(-7.5f, 3f, 4f), 1.5);

                        AirTable(view.Name, view.At, want.Lens, pace, start - 8.0, set);
                    foreach (int way in new[] { 0, 1 })
                    {
                        WeatherState.DripsInGusts = way == 0 ? 0f : set;
                        AirWarm(device, context, use, view.At, pace, start);
                        Vector3 falls = AirBlows(view.At, start - 8.0, pace, 1f);
                        EdgeDrips.Found found = AirEdges(view.At, falls);
                        EdgeDrips.Put(found, 0.6f, new Vector3(falls.X, falls.Z, falls.Y), 1000.0);
                        for (int n = 0; n < 480; n++)
                        {
                            falls = AirBlows(view.At, start - 8.0 + n / 60.0, pace, 1f / 60f);
                            AirDrips(view.At, falls, want.Lens, view.Hard > 0f ? 0.6f : 0.5f, pace, 1f / 60f);
                        }

                        float white = 0f;
                        WeatherState.Splashes = Math.Max(splashes, 0.5f);
                        if (!EdgeDrips.MadeFor(device))
                            EdgeDrips.Create(device, Text);
                        for (int n = -1; n < (int)TestAirFrames; n++)
                        {
                            falls = AirBlows(view.At, start + n * TestAirEach, pace, TestAirEach);
                            AirRain(context, use, view.At, n < 0 ? 1f : view.Hard);
                            if (n < 0)
                            {
                                for (int k = 0; k < 20; k++)
                                    YardFrame(device, context, into, view.At, want, falls, 1e-4f, false, false, null);
                                YardFrame(device, context, into, view.At, want, falls, 1f / 60f, false, false, null);
                                white = YardWhite(YardLanded(device, context, view.At, 1f, true));
                                WeatherState.Splashes = 0f;     // (they are another's work, and are not looked at here)
                                continue;
                            }

                            want.Drips = AirDrips(view.At, falls, want.Lens, view.Hard > 0f ? 0.6f : 0.5f, pace, TestAirEach) > 0;
                            _dripsCamera = Vector3.Zero;
                            YardPaint(context, into, white * TestAirDark, new Vector3(0.41f, 0.45f, 0.52f) * (white * TestAirDark));
                            YardFrame(device, context, into, view.At, want, falls, TestAirEach, true, true, null);
                            YardSave(YardRead(device, context, into), into.Wide, into.Tall, TestSplashShown > 0f ? TestSplashShown : 1f / Math.Max(white, 1e-6f), Path.Combine(TestSplashOut, "drips-" + view.Name + "-" + way + "-" + n.ToString("000") + TestSplashTag + ".png"));
                            if (n == 0)
                                YardSay("  {0} {1}: {2} places, {3} in sight, {4} drops, {5} shaken off", view.Name, way, found.Edges.Length, EdgeDrips.PointsNow, EdgeDrips.LivesNow, EdgeDrips.ShakenNow);
                        }
                    }
                }

            want.Drips = false;
            WeatherState.Splashes = splashes;
            WeatherState.DripsInGusts = was;
            _yardRails = false;
            _yardBlocks = null;
        }

        // What they cost: on the card everything that falls near by, with and without, one after the other many times over; on the processor the drips' own frame.
        private static void AirTimes(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, float pace)
        {
            float shaken = Math.Max(WeatherState.DripsInGusts, 0.01f);
            YardMoment now = YardFrom(new Vector3(-9.5f, 1.75f, -5.5f), 14f, -7f);
            using (var into = new YardPicture(device, 3840, 2160))
            {
                YardSee(context, into, now, want.Lens, false);
                AirWarm(device, context, use, now, pace, 0.0);
                YardPaint(context, into, 0.1f, new Vector3(0.1f));
                double clock = 0.0;
                Vector3 falls = AirBlows(now, clock, pace, 0f);
                AirRain(context, use, now, 1f);
                EdgeDrips.Put(AirEdges(now, falls), 1f, new Vector3(falls.X, falls.Z, falls.Y), 1000.0);
                if (!EdgeDrips.MadeFor(device))
                    EdgeDrips.Create(device, Text);
                int most = 0, mostShaken = 0;
                double mostAt = 0.0, clockAt = 1000.0;
                for (int n = 0; n < 3600; n++)
                {
                    falls = AirBlows(now, clock += 1.0 / 60.0, pace, 1f / 60f);
                    AirDrips(now, falls, want.Lens, 1f, pace, 1f / 60f);
                    if (EdgeDrips.ShakenNow > mostShaken) { most = EdgeDrips.LivesNow; mostShaken = EdgeDrips.ShakenNow; mostAt = clock; clockAt = 1000.0 + (n + 1) / 60.0; }
                }

                YardSay("  in a minute the most drops off edges at once are {0}, {1} of them shaken off, at {2:0.0} s", most, mostShaken, mostAt);
                Func<float, bool, Vector2> took = (drips, dripsToo) =>
                {
                    WeatherState.DripsInGusts = drips;
                    Resolved.Fresh();
                    // (The same moment for both: that with the most shaken off.)
                    EdgeDrips.Put(EdgeDrips.FoundNow, 1f, new Vector3(falls.X, falls.Z, falls.Y), clockAt - 9.0);
                    for (int n = 0; n < 540; n++)
                    {
                        AirBlows(now, mostAt - 9.0 + (n + 1) / 60.0, pace, 1f / 60f);
                        AirDrips(now, falls, want.Lens, 1f, pace, 1f / 60f);
                    }

                    RainDrops.Wanted one = want;
                    one.Drips = dripsToo && EdgeDrips.LivesNow > 0;
                    _dripsCamera = Vector3.Zero;
                    return YardTook(device, context, () => { }, () => YardFrame(device, context, into, now, one, falls, 0f, true, true, null));
                };
                var ways = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(shaken, 1f) };
                var least = new float[ways.Length];
                for (int go = 0; go < 4; go++)
                    for (int n = 0; n < ways.Length; n++)
                    {
                        float ms = took(ways[n].X, ways[n].Y > 0f).X;
                        least[n] = go == 0 ? ms : Math.Min(least[n], ms);
                    }

                YardSay("  3840 x 2160, the hardest rain: all that falls near by {0:0.000} ms, with drips {1:0.000}, and with those shaken off {2:0.000} ({3:+0.000;-0.000})", least[0], least[1], least[2], least[2] - least[1]);
                WeatherState.DripsInGusts = shaken;
                Resolved.Fresh();
            }

            _testState = YardState(now, AirBlows(now, 0.0, pace, 0f));
            EdgeDrips.Found all = EdgeDrips.FoundNow;
            foreach (int round in new[] { 0, 1 })
                foreach (float drips in new[] { 0f, shaken })
                {
                    WeatherState.DripsInGusts = drips;
                    EdgeDrips.Put(all, 1f, new Vector3(4f, 1f, -8f), 1000.0);
                    long ticks = 0, slowest = 0;
                    int asked = EdgeDrips.AirAsked, frames = 5400, points = 0;
                    for (int n = 0; n < frames; n++)
                    {
                        Vector3 falls = AirBlows(now, n / 90.0, pace, 1f / 90f);
                        long began = System.Diagnostics.Stopwatch.GetTimestamp();
                        AirDrips(now, falls, want.Lens, 1f, pace, 1f / 90f);
                        long one = System.Diagnostics.Stopwatch.GetTimestamp() - began;
                        ticks += one;
                        points = Math.Max(points, EdgeDrips.PointsNow);
                        slowest = n > 90 ? Math.Max(slowest, one) : 0;
                    }

                    double to = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    YardSay("  the drips on the processor, a minute at 90 frames a second, {0} places, {5} in sight, drips in gusts {1:0.0}: {2:0.0000} ms a frame, the slowest {3:0.000}; the pattern asked {4} times a second", all.Edges.Length, drips, ticks * to / frames, slowest * to, (EdgeDrips.AirAsked - asked) / 60, points);
                }

            WeatherState.DripsInGusts = shaken;
        }
    }
}
