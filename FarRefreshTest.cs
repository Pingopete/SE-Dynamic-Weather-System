using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        // What "Far cloud refresh" saves (offline; the row acts by what the map has kept, so its steps cannot be timed on one frame over and over: TestPerfTurns).
        //   TestRefreshTurns  so many rounds, before the first picture; in each of them every step of the row is flown in its turn over the same way, from the same place, with the map filled anew.
        //   TestRefreshSpeed  how fast, metres a second, straight ahead over the ground.  TestRefreshFrames  how many frames of each flight are timed (the map fills for 120 frames standing, and four seconds of the flight go before them, untimed).
        public static float TestRefreshTurns = 0f, TestRefreshSpeed = 100f, TestRefreshFrames = 90f;

        private static void TestRefreshTimed(Device device, DeviceContext context, DrawFrame from, Constants data, float weatherRate)
        {
            const double Pace = 1.0 / 60.0;
            int steps = PerfPage.CloudRefresh.Values.Length, frames = Math.Max((int)TestRefreshFrames, 10), was = WeatherState.PerfCloudRefresh;
            var ms = new List<double>[steps];
            var map = new double[steps];
            var near = new double[steps];
            var cpu = new double[steps];
            var wide = new double[steps];
            for (int n = 0; n < steps; n++) ms[n] = new List<double>();
            Vector3D up = Vector3D.Normalize(from.CameraFromMiddle), ahead = Vector3D.Normalize(from.Ahead - up * Vector3D.Dot(from.Ahead, up));
            Vector3D each = ahead * (TestRefreshSpeed * Pace);
            Constants kept = _testData;
            var said = new StringBuilder("\n  far cloud refresh, flown at " + TestRefreshSpeed.ToString(CultureInfo.InvariantCulture) + " m/s, " + frames + " frames timed of each flight");
            CloudDraw.Timing = true;
            try
            {
                using (var whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                using (var first = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
                using (var last = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
                using (var one0 = TestRefreshAwake(device))
                using (var two0 = TestRefreshAwake(device))
                    for (int turn = -1; turn < (int)TestRefreshTurns; turn++)      // (the first round is not counted: the card, still cool, was up to 5 % quicker in it)
                        for (int go = 0; go < steps; go++)
                        {
                            int n = (go + turn + steps) % steps;
                            WeatherState.PerfCloudRefresh = n;
                            CloudDraw.TestForget();
                            double sum = 0.0;
                            int counted = 0;
                            for (int f = -120; f < 240 + frames; f++)
                            {
                                Vector3D gone = each * Math.Max(f, 0);
                                DrawFrame one = from;
                                one.CameraFromMiddle = from.CameraFromMiddle + gone;
                                one.Seconds = Pace;
                                one.Jumped = f == -120;
                                one.Moved = f > 0 ? (Vector3)(-each) : Vector3.Zero;
                                one.WasBack = -from.Ahead;
                                CloudDraw.Moves(ref one, (Vector3D)one.Moved, Pace, weatherRate);
                                one.Jumped = f == -120;
                                Constants own = data;
                                own.Planet = new Vector4((Vector3)(new Vector3D(data.Planet.X, data.Planet.Y, data.Planet.Z) - gone), data.Planet.W);
                                context.UpdateSubresource(ref own, _constants);
                                context.Begin(whole);
                                context.End(first);
                                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                                CloudDraw.Frame(ref one, ref own);
                                long done = System.Diagnostics.Stopwatch.GetTimestamp();
                                context.End(last);
                                context.End(whole);
                                // (Between the frames the card is given something to do, untimed: with nothing it lets its clock down, and the same frame then took twice as long at times.)
                                for (int again = 0; again < 24; again++) context.CopyResource(again % 2 == 0 ? one0 : two0, again % 2 == 0 ? two0 : one0);
                                QueryDataTimestampDisjoint span;
                                while (!context.GetData(whole, AsynchronousFlags.None, out span)) device.DeviceRemovedReason.CheckError();
                                long a, b;
                                while (!context.GetData(first, AsynchronousFlags.None, out a)) device.DeviceRemovedReason.CheckError();
                                while (!context.GetData(last, AsynchronousFlags.None, out b)) device.DeviceRemovedReason.CheckError();
                                if (turn < 0 || f < 240 || span.Disjoint) continue;
                                sum += (b - a) * 1000.0 / span.Frequency;
                                map[n] += TestSawMap;
                                near[n] += TestSawNear;
                                cpu[n] += (done - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                                wide[n] += CloudDraw.TestFine;
                                counted++;
                            }

                            if (turn >= 0) ms[n].Add(sum / Math.Max(counted, 1));
                        }
            }
            finally
            {
                CloudDraw.Timing = false;
                WeatherState.PerfCloudRefresh = was;
                _testData = kept;
                context.UpdateSubresource(ref _testData, _constants);
            }

            // (Of the processor's time the plan is the part that differs.)
            double turns = TestRefreshTurns * frames;
            for (int n = 0; n < steps; n++)
            {
                said.AppendFormat(CultureInfo.InvariantCulture, "\n    {0}: ", PerfPage.CloudRefresh.Names[n]);
                foreach (double one in ms[n]) said.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000} ", one);
                ms[n].Sort();
                said.AppendFormat(CultureInfo.InvariantCulture, "ms a frame; the least {0:0.000}, the middle one {1:0.000}; work near {2:0} far {3:0}; processor {4:0.000} ms, a place {5:0.00} pixels", ms[n][0], ms[n][ms[n].Count / 2], near[n] / turns, map[n] / turns, cpu[n] / turns, wide[n] / turns);
            }

            _refreshSaid = said.ToString();
        }

        private static string _refreshSaid = "";

        private static Texture2D TestRefreshAwake(Device device) => new Texture2D(device, new Texture2DDescription
        {
            Width = 3840, Height = 2160, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
        });
    }
}
