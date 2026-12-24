using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // What the haze of splashes has to hold to, put to the test in the country of Spray.Test.cs (tools\spray-check.ps1).
    internal static unsafe partial class Sky
    {
        private static StringBuilder _spraySays;

        private static void SpraySay(string form, params object[] of)
        {
            string line = string.Format(CultureInfo.InvariantCulture, form, of);
            _spraySays.AppendLine(line);
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(TestSprayOut, "said.txt"), DateTime.Now.ToString("HH:mm:ss ") + line + "\r\n"); } catch { }
        }

        private static void SprayJudge(bool good, string form, params object[] of) => SpraySay((good ? "  ok     " : "  FAULT  ") + form, of);

        // A picture to look at the haze in, without the sky.
        private sealed class SprayStage : IDisposable
        {
            public readonly int Wide, Tall;
            public readonly float[] Depths;
            public readonly Texture2D Depth, Picture, Other;
            public readonly ShaderResourceView DepthView;
            public readonly RenderTargetView Target;
            public Constants Data;
            public RainDrops.Wanted Want;

            public SprayStage(Device device, int wide, int tall, RainDrops.Wanted want)
            {
                Wide = wide; Tall = tall;
                Want = want;
                Want.Wide = wide; Want.Tall = tall;
                Depths = new float[wide * tall];
                var d = new Texture2DDescription { Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource };
                Depth = new Texture2D(device, d);
                DepthView = new ShaderResourceView(device, Depth);
                d.Format = Format.R11G11B10_Float;
                d.BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource;
                Picture = new Texture2D(device, d);
                Target = new RenderTargetView(device, Picture);
                Other = new Texture2D(device, d);
            }

            public void Dispose() { Other.Dispose(); Target.Dispose(); Picture.Dispose(); DepthView.Dispose(); Depth.Dispose(); }
        }

        // The camera put at a place of the country (SprayViews, from 1), `went` metres east, up and north of it and `turned` degrees round.
        private static void SprayStand(Device device, DeviceContext context, SprayStage stage, int view, Vector3 went = default, float turned = 0f)
        {
            TestSpray = view;
            Vector3 forward = TurnedAbout(SprayAhead(_sprayNorth, _sprayUp), _sprayUp, MathHelper.ToRadians(turned)), right = Vector3.Normalize(Vector3.Cross(forward, _sprayUp)), up = Vector3.Cross(right, forward);
            SpraySee(device, context, stage.Depths, stage.Wide, stage.Tall, stage.Want.Lens.X, stage.Want.Lens.Y, right, up, forward, SprayWorld(went), _sprayEast, _sprayUp, _sprayNorth);
            fixed (float* from = stage.Depths)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, stage.Wide * 4, 0), stage.Depth, 0);
            stage.Data = _testData;
            stage.Data.Right = new Vector4(right, _testData.Right.W);
            stage.Data.Up = new Vector4(up, _testData.Up.W);
            stage.Data.Back = new Vector4(-forward, _testData.Back.W);
            stage.Data.DriftMore.X = _sprayEyeNow.Y;
            stage.Data.AirCells.Y = 0f;         // (the air and the light were made for the picture's own camera)
            stage.Data.VolNorth.W = 0f;
            stage.Data.HerePos = new Vector4(Gusts.Wrapped((Vector3D)(SprayWorld(went) + SprayGustAt(_sprayEast, _sprayNorth)), Gusts.Wrap), 0f);
            SprayLamps(ref stage.Data);
            SprayKeeps(device, context, 0.35f);
        }

        // One go of it, over a grey picture. `hard`: how hard it rains everywhere, 0 to 1; under 0: by the picture's own map of the rain round the camera, with its gusts.
        private static void SprayGo(Device device, DeviceContext context, Resolved use, SprayStage stage, float hard, bool clear = true)
        {
            Constants data = stage.Data;
            data.Falls.Z = hard >= 1f ? 0f : 1f;
            data.Falls.W = stage.Want.Many;
            if (hard >= 0f)
                data.Gusty.W = 0f;
            context.UpdateSubresource(ref data, _constants);
            if (hard < 1f)
            {
                float shower = TestShower, wide = TestShowerWide;
                if (hard >= 0f) { TestShower = 1f; TestShowerWide = 1e6f; _testShowerRain = hard / Math.Max(use.PrecipDensity, 0.01f) * Math.Max(data.Tall.Y, 0.01f); }
                TestRainMap(device, context, use);
                TestShower = shower; TestShowerWide = wide; _testShowerRain = 1f;
            }

            if (clear)
                context.ClearRenderTargetView(stage.Target, new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.02f, 0.02f, 1f));
            SprayRun(device, context, stage.Target, stage.Want, data, stage.DepthView, _spraySeen.LiesView, null, null, _testState);
            if (Faults.Spray.Stopped && TestFault == 0f && _spraySays != null && TestSprayOut.Length > 0 && !_spraySaidStopped)
            {
                _spraySaidStopped = true;
                SprayJudge(false, "it stopped: {0}", Faults.Spray.Message);
            }
        }

        private static bool _spraySaidStopped;

        private static byte[] SprayBytes(Device device, DeviceContext context, Texture2D picture)
        {
            Texture2DDescription d = picture.Description;
            d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            int row = d.Width * (d.Format == Format.R32G32B32A32_Float ? 16 : 4);
            var all = new byte[row * d.Height];
            using (var read = new Texture2D(device, d))
            {
                context.CopyResource(picture, read);
                SharpDX.DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < d.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, all, y * row, row);
                context.UnmapSubresource(read, 0);
            }

            return all;
        }

        private static Vector3 SprayPlace(SprayStage stage, int x, int y)       // (where what is seen at a place of the small pictures is, in the country's metres)
        {
            int px = x * 4 + 2, py = y * 4 + 2, n = px + py * stage.Wide;
            Vector3 r = SprayOwn(new Vector3(stage.Data.Right.X, stage.Data.Right.Y, stage.Data.Right.Z)), u = SprayOwn(new Vector3(stage.Data.Up.X, stage.Data.Up.Y, stage.Data.Up.Z)), f = -SprayOwn(new Vector3(stage.Data.Back.X, stage.Data.Back.Y, stage.Data.Back.Z));
            Vector3 way = r * (((px + 0.5f) / stage.Wide * 2f - 1f) * stage.Want.Lens.X) + u * ((1f - (py + 0.5f) / stage.Tall * 2f) * stage.Want.Lens.Y) + f;
            return stage.Depths[n] > 0f ? _sprayEyeNow + way / stage.Depths[n] : new Vector3(float.NaN);
        }

        private static SprayKind SprayKindAt(SprayStage stage, int x, int y) => (SprayKind)_spraySeen.Kinds[x * 4 + 2 + (y * 4 + 2) * stage.Wide];

        private static void SprayChecks(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want)
        {
            _spraySays = new StringBuilder();
            float had = TestSpray, amount = WeatherState.SplashHaze, tall1 = WeatherState.SplashHazeHeight, bright1 = WeatherState.SplashHazeBright, rain1 = WeatherState.SplashHazeRain, gusts1 = WeatherState.SplashHazeGusts, waves1 = WeatherState.SplashGusts;
            Constants data = _testData;
            WeatherState.SplashHaze = WeatherState.SplashHazeHeight = WeatherState.SplashHazeBright = WeatherState.SplashHazeRain = WeatherState.SplashHazeGusts = 1f;
            try
            {
                foreach (string what in TestSprayWhat.Split('+'))
                {
                    SpraySay("== {0}", what);
                    if (what.StartsWith("time"))
                    {
                        SprayTimes(device, context, use, want, what.Length > 4 ? what[4] - '0' : 0);
                        continue;
                    }

                    using (var stage = new SprayStage(device, 1920, 1080, want))
                        switch (what)
                        {
                            case "off": SprayOff(device, context, use, stage); break;
                            case "far": SprayFarOff(device, context, use, stage); break;
                            case "dry": SprayDry(device, context, use, stage); break;
                            case "rain": SprayRains(device, context, use, stage); break;
                            case "edges": SprayEdges(device, context, use, stage); break;
                            case "still": SprayStill(device, context, use, stage); break;
                            case "ship": SprayShip(device, context, use, stage); break;
                            case "same": SpraySame(device, context, use, stage); break;
                            case "field": SprayField(device, context, use, stage); break;
                            case "leaves": SprayLeaves(device, context, use, stage); break;
                        }
                }
            }
            catch (Exception ex)
            {
                SprayJudge(false, "the check itself stopped: {0}", ex);
            }
            finally
            {
                TestSpray = had;
                WeatherState.SplashHaze = amount;
                WeatherState.SplashHazeHeight = tall1;
                WeatherState.SplashHazeBright = bright1; WeatherState.SplashHazeRain = rain1; WeatherState.SplashHazeGusts = gusts1; WeatherState.SplashGusts = waves1;
                _spraySails = false;
                _sprayStood = new Vector3(float.NaN);
                _testData = data;
                context.UpdateSubresource(ref _testData, _constants);
                TestSpraySaid += _spraySays.ToString();
            }
        }

        // For comparing two builds, or two sets of controls: a number for the picture of the haze alone, over grey, from each place, to the last bit. (A whole picture of the sky has a few dozen pixels a step off from run to run by itself.)
        private static void SpraySame(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            for (int view = 1; view <= 8; view++)
                foreach (float hard in new[] { 1f, 0.6f, -1f })
                {
                    SprayStand(device, context, stage, view);
                    SprayGo(device, context, use, stage, hard);
                    ulong sum = 14695981039346656037UL;
                    byte[] seen = SprayBytes(device, context, stage.Picture);
                    long haze = 0;
                    for (int n = 0; n < seen.Length; n++)
                    {
                        sum = unchecked((sum ^ seen[n]) * 1099511628211UL);
                        haze += seen[n];
                    }
                    SpraySay("  picture \"{0}\", rain {1}: {2:X16} ({3})", SprayViews[view - 1].Name, hard < 0f ? "by the map" : hard.ToString(CultureInfo.InvariantCulture), sum, haze);
                }
        }

        // Over a field of high grass: it is a smooth veil over the ground, with no streak up from each blade, and there is as much of it seen along a line whichever way the camera is turned, whether the ground it lies on is in
        // the picture or not. (Rain as hard everywhere, so without gusts: what differs from place to place is not the weather.)
        private static void SprayField(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            float grass = TestSprayGrass, down = TestSprayDown;
            TestSprayGrass = 2.5f;
            _sprayStood = new Vector3(float.NaN);
            try
            {
                foreach (float high in new[] { 1f, 4f })
                {
                    WeatherState.SplashHazeHeight = high;
                    float[] first = null;
                    Constants firstData = default;
                    foreach (float turned in new[] { 0f, 24f, 54f, -20f, -36f, -66f })      // (over the view's own 6 degrees down: 6, 30 and 60 down, 14, 30 and 60 up)
                    {
                        TestSprayDown = turned;
                        SprayStand(device, context, stage, 7);
                        SprayGo(device, context, use, stage, 1f);
                        float[] hides = (float[])Spray.Told(device, context, out _, out int wide, out int tall, out _).Clone();
                        var jumps = new List<float>();
                        double all = 0.0;
                        for (int y = 0; y < tall; y++)
                            for (int x = 1; x < wide - 1; x++)
                            {
                                bool near = false;
                                for (int k = -1; k <= 1; k++)
                                {
                                    SprayKind kind = SprayKindAt(stage, x + k, y);
                                    float ahead = stage.Depths[(x + k) * 4 + 2 + (y * 4 + 2) * stage.Wide];
                                    near |= kind != SprayKind.Ground && kind != SprayKind.Grass && kind != SprayKind.Sky || ahead > 0.125f;
                                }
                                if (near)
                                    continue;       // (trees, and what stands within eight metres)
                                int n = x + y * wide;
                                jumps.Add(Math.Abs(hides[n] - 0.5f * (hides[n - 1] + hides[n + 1])));
                                all += hides[n];
                            }
                        jumps.Sort();
                        float worst = jumps.Count > 0 ? jumps[jumps.Count - 1 - jumps.Count / 1000] : 0f, mean = 0f;
                        foreach (float one in jumps) mean += one;
                        mean /= Math.Max(jumps.Count, 1);
                        SprayJudge(worst < 0.02f && mean < 0.004f, "height {0}, looking {1:0} degrees down: from column to column it is off the mean of its neighbours by {2:0.0000} on the mean, and by less than {3:0.000} at 999 in 1000 of {4} places (it hides {5:0.000} on the mean)", high, 6f + turned, mean, worst, jumps.Count, all / Math.Max(jumps.Count, 1));

                        // The same lines as in the first picture.
                        if (first == null)
                        {
                            first = hides;
                            firstData = stage.Data;
                            continue;
                        }

                        double was = 0.0, now = 0.0;
                        var differ = new List<float>();
                        for (int y = 0; y < tall; y += 2)
                            for (int x = 0; x < wide; x += 2)
                            {
                                Vector4 r = stage.Data.Right, u = stage.Data.Up, f = -stage.Data.Back;
                                Vector3 way = new Vector3(r.X, r.Y, r.Z) * (((x * 4 + 2.5f) / stage.Wide * 2f - 1f) * stage.Want.Lens.X) + new Vector3(u.X, u.Y, u.Z) * ((1f - (y * 4 + 2.5f) / stage.Tall * 2f) * stage.Want.Lens.Y) + new Vector3(f.X, f.Y, f.Z);
                                float z = -Vector3.Dot(way, new Vector3(firstData.Back.X, firstData.Back.Y, firstData.Back.Z));
                                if (z <= 0.05f)
                                    continue;
                                float sx = Vector3.Dot(way, new Vector3(firstData.Right.X, firstData.Right.Y, firstData.Right.Z)) / z / stage.Want.Lens.X, sy = Vector3.Dot(way, new Vector3(firstData.Up.X, firstData.Up.Y, firstData.Up.Z)) / z / stage.Want.Lens.Y;
                                float px = ((sx * 0.5f + 0.5f) * stage.Wide - 2.5f) / 4f, py = ((0.5f - 0.5f * sy) * stage.Tall - 2.5f) / 4f;
                                int ix = (int)Math.Floor(px), iy = (int)Math.Floor(py);
                                if (ix < 0 || iy < 0 || ix >= wide - 1 || iy >= tall - 1)
                                    continue;
                                float ahead = stage.Depths[x * 4 + 2 + (y * 4 + 2) * stage.Wide];
                                SprayKind kind = SprayKindAt(stage, x, y);
                                if (kind != SprayKind.Ground && kind != SprayKind.Grass && kind != SprayKind.Sky || ahead > 0.125f)
                                    continue;
                                px -= ix; py -= iy;
                                float then = MathHelper.Lerp(MathHelper.Lerp(first[ix + iy * wide], first[ix + 1 + iy * wide], px), MathHelper.Lerp(first[ix + (iy + 1) * wide], first[ix + 1 + (iy + 1) * wide], px), py);
                                differ.Add(Math.Abs(then - hides[x + y * wide]));
                                was += then; now += hides[x + y * wide];
                            }
                        differ.Sort();
                        if (differ.Count < 2000)
                            SpraySay("         (it shares {0} places with the first picture)", differ.Count);
                        else
                            SprayJudge(differ[differ.Count * 99 / 100] < 0.03f && Math.Abs(now - was) < 0.02 * Math.Max(was, 1.0), "         and of {0} lines that are in the first picture as well it hides {1:0.000} on the mean, there {2:0.000}; 99 in 100 differ by less than {3:0.000}", differ.Count, now / differ.Count, was / differ.Count, differ[differ.Count * 99 / 100]);
                    }
                }
            }
            finally
            {
                TestSprayGrass = grass;
                TestSprayDown = down;
                WeatherState.SplashHazeHeight = 1f;
                _sprayStood = new Vector3(float.NaN);
            }
        }

        // At nought, without rain and in snow nothing is run and not one value of the picture is another.
        private static void SprayOff(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            SprayStand(device, context, stage, 1);
            var chance = new Random(3);
            var noise = new uint[stage.Wide * stage.Tall];
            for (int n = 0; n < noise.Length; n++)
                noise[n] = (uint)chance.Next() & 0x77B9FBBFu;
            Func<byte[]> go = () =>
            {
                fixed (uint* from = noise)
                    context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, stage.Wide * 4, 0), stage.Picture, 0);
                SprayGo(device, context, use, stage, 1f, false);
                return SprayBytes(device, context, stage.Picture);
            };
            Func<byte[], byte[], int> differ = (a, b) => { int many = 0; for (int n = 0; n < a.Length; n++) many += a[n] != b[n] ? 1 : 0; return many; };
            WeatherState.SplashHaze = 0f;
            byte[] was;
            fixed (uint* from = noise)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, stage.Wide * 4, 0), stage.Picture, 0);
            was = SprayBytes(device, context, stage.Picture);
            int runs = _sprayRuns, off = differ(was, go());
            SprayJudge(off == 0 && _sprayRuns == runs, "Splash haze at 0: run {0} times, {1} bytes of the picture are others", _sprayRuns - runs, off);
            WeatherState.SplashHaze = 1f;
            float many = stage.Want.Many, flakes = stage.Want.Flakes;
            stage.Want.Many = 0f;
            off = differ(was, go());
            SprayJudge(off == 0 && _sprayRuns == runs, "no rain: run {0} times, {1} bytes are others", _sprayRuns - runs, off);
            stage.Want.Many = many;
            stage.Want.Flakes = 1f;
            off = differ(was, go());
            SprayJudge(off == 0 && _sprayRuns == runs, "snow: run {0} times, {1} bytes are others", _sprayRuns - runs, off);
            stage.Want.Flakes = flakes;
            off = differ(was, go());
            SprayJudge(off > 100000 && _sprayRuns == runs + 1, "at 1 in rain: run {0} times, {1} bytes are others", _sprayRuns - runs, off);
        }

        // None at the feet, and from there on it stands for just what is not drawn as splashes.
        private static void SprayFarOff(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            SprayStand(device, context, stage, 1);
            SprayGo(device, context, use, stage, 1f);
            float[] hides = Spray.Told(device, context, out float[] deep, out int wide, out int tall, out int tiles);
            Vector4 reach = Splashes.Reached(stage.Want);
            var line = new StringBuilder();
            float worst = 0f, feet = 0f, most = 0f, before = -1f;
            bool grows = true;
            foreach (float at in new[] { 3f, 4.8f, 6f, 8f, 10f, 13f, 16f, 20f, 25f })
            {
                float sum = 0f, hid = 0f, off = 0f;
                int some = 0;
                for (int y = 0; y < tall; y++)
                    for (int x = 0; x < wide; x++)
                    {
                        if (SprayKindAt(stage, x, y) != SprayKind.Deck || _spraySeen.Normals[x * 4 + 2 + (y * 4 + 2) * stage.Wide].Y < 0.9f)
                            continue;
                        Vector3 p = SprayPlace(stage, x, y);
                        float away = (p - _sprayEyeNow).Length();
                        if (Math.Abs(away - at) > 0.04f * at || Math.Abs(p.X) > 2.4f + (at < 14f ? 1f : 0f))
                            continue;
                        some++; sum += deep[x + y * wide]; hid += hides[x + y * wide]; off += away;
                    }
                if (some == 0)
                    continue;
                off /= some;
                float full = Math.Min(reach.X / off, 1f), close = Math.Min(reach.Z / off, 1f), drawn = Math.Min(Math.Max(full * full, reach.Y * close * close * close * close), 1f) * MathHelper.Clamp((reach.W - off) / (0.45f * reach.W), 0f, 1f);
                float share = sum / some / SprayDeepest;
                worst = Math.Max(worst, Math.Abs(share - (1f - drawn)));
                if (at < 4.9f) feet = Math.Max(feet, hid / some);
                most = Math.Max(most, hid / some);
                grows &= hid / some >= before - 0.004f;
                before = hid / some;
                line.AppendFormat(CultureInfo.InvariantCulture, "; {0:0.0} m: {1:0.00} (of the drops {2:0.00} are drawn), hides {3:0.000}", off, share, drawn, hid / some);
            }

            SprayJudge(worst < 0.05f, "along the deck, how much of the layer there is, and what the splashes leave to it{0}", line);
            SprayJudge(feet <= 0f && grows && most > 0.05f, "nothing at the feet ({0:0.000} hidden within 5 m), more and more of it from there ({1:0.000} at the most)", feet, most);

            // From above.
            SprayStand(device, context, stage, 4);
            SprayGo(device, context, use, stage, 1f);
            hides = Spray.Told(device, context, out deep, out wide, out tall, out tiles);
            var level = new List<float>();
            for (int y = 0; y < tall; y++)
                for (int x = 0; x < wide; x++)
                    if (SprayKindAt(stage, x, y) == SprayKind.Deck && deep[x + y * wide] > 0f) level.Add(hides[x + y * wide]);
            level.Sort();
            SprayJudge(level.Count > 1000 && level[level.Count / 2] < 0.035f, "from sixteen metres above, looking 47 degrees down, the open deck is hidden by {0:0.000} on the middle, {1:0.000} at the most", level[level.Count / 2], level[level.Count - 1]);
        }

        // Over the open field between 40 and 120 metres off: how much the depth of the layer differs from place to place, as a share of its mean, the mean, and what share of the ground has next to none.
        private static double SpraySpread(SprayStage stage, float[] deep, int wide, int tall, out double mean, out double clear)
        {
            double sum = 0.0, squares = 0.0;
            int points = 0, none = 0;
            for (int y = 0; y < tall; y++)
                for (int x = 0; x < wide; x++)
                {
                    float away = (SprayPlace(stage, x, y) - _sprayEyeNow).Length();
                    if (SprayKindAt(stage, x, y) != SprayKind.Ground || !(away > 40f && away < 120f))
                        continue;
                    sum += deep[x + y * wide]; squares += deep[x + y * wide] * (double)deep[x + y * wide]; points++;
                    none += deep[x + y * wide] < 0.1f * SprayDeepest ? 1 : 0;
                }

            mean = sum / Math.Max(points, 1);
            clear = (double)none / Math.Max(points, 1);
            return Math.Sqrt(Math.Max(squares / Math.Max(points, 1) - mean * mean, 0.0)) / Math.Max(mean, 1e-9);
        }

        private const float SprayDeepest = 0.0135f;     // (Spray.Deep)

        // None in the hangar, none on what faces down or sideways; and as much on the deck outside as ever.
        private static void SprayDry(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            foreach (int maps in new[] { 1, 0 })
            {
                _sprayDirections = maps;
                RainDirections.Release();
                foreach (int view in new[] { 5, 1, 2 })
                {
                    _sprayStood = new Vector3(float.NaN);
                    SprayStand(device, context, stage, view, view == 1 ? new Vector3(0f, 0f, 10f) : Vector3.Zero, view == 1 ? -55f : 0f);
                    SprayGo(device, context, use, stage, 1f);
                    float[] hides = Spray.Told(device, context, out float[] deep, out int wide, out int tall, out _);
                    int within = 0, wet = 0, sides = 0, wetSides = 0, open = 0, wetOpen = 0, under = 0, wetUnder = 0;
                    Vector3 missLow = new Vector3(999f), missHigh = new Vector3(-999f), missMean = Vector3.Zero;
                    for (int y = 0; y < tall; y++)
                        for (int x = 0; x < wide; x++)
                        {
                            Vector3 p = SprayPlace(stage, x, y), n = _spraySeen.Normals[x * 4 + 2 + (y * 4 + 2) * stage.Wide];
                            SprayKind kind = SprayKindAt(stage, x, y);
                            if (float.IsNaN(p.X) || (p - _sprayEyeNow).Length() < 9f || kind >= SprayKind.Grass)
                                continue;
                            bool has = deep[x + y * wide] > 0.0005f;
                            if (n.Y < 0.2f && kind != SprayKind.Ground) { sides++; if (has) wetSides++; continue; }
                            if (kind == SprayKind.Deck && p.X > -19f && p.X < -9.4f && p.Z > 0.9f && p.Z < 11.6f) { within++; if (has) wet++; }
                            else if (kind == SprayKind.Ground && Math.Abs(p.X - ShipX) < 2.5f && Math.Abs(p.Z - ShipZ) < 3.5f) { under++; if (has) wetUnder++; }
                            else if (kind == SprayKind.Deck && p.X > -5f && p.X < 6.5f && Math.Abs(p.Z) < 14f && !(p.X > 0f && p.Z > 5.5f && p.Z < 9f) && !(p.X < -2f && p.Z > -8f && p.Z < -4.5f) && !(p.X > 4.8f && Math.Abs(p.Z - 3.4f) < 1f)) { open++; if (has) wetOpen++; else { missLow = Vector3.Min(missLow, p); missHigh = Vector3.Max(missHigh, p); missMean += p; } }
                        }

                    // (A place in sixteen pixels right at the foot of a wall or by an edge can have the one's distance and the other's slope.)
                    SprayJudge(wet <= within / 500 && wetSides <= sides / 60 && wetUnder <= under / 20 && wetOpen >= open * 0.97, "{8}, from the place \"{9}\": in the hangar {0} of {1} places have some, on walls {2} of {3}, on the ground under the ship {4} of {5}; on the open deck {6} of {7}",
                        wet, within, wetSides, sides, wetUnder, under, wetOpen, open, maps > 0 ? "by the maps of the rain" : "along the lines through the blocks", SprayViews[view - 1].Name);
                    if (wetOpen < open * 0.97)
                        SpraySay("         none at {0:0.0} {1:0.0} to {2:0.0} {3:0.0}, on the mean {4:0.0} {5:0.0} (metres east and north)", missLow.X, missLow.Z, missHigh.X, missHigh.Z, missMean.X / Math.Max(open - wetOpen, 1), missMean.Z / Math.Max(open - wetOpen, 1));
                }
            }

            _sprayDirections = 1;
            _sprayStood = new Vector3(float.NaN);
        }

        // With how hard it rains, its five controls, wet snow, and the gusts.
        private static void SprayRains(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            SprayStand(device, context, stage, 2);
            Func<float, Vector2> mean = hard =>
            {
                SprayGo(device, context, use, stage, hard);
                float[] hides = Spray.Told(device, context, out float[] deep, out int wide, out int tall, out _);
                double sum = 0.0, all = 0.0;
                int many = 0;
                for (int y = 0; y < tall; y++)
                    for (int x = 0; x < wide; x++)
                        if (SprayKindAt(stage, x, y) == SprayKind.Ground) { sum += deep[x + y * wide]; all += hides[x + y * wide]; many++; }
                return new Vector2((float)(sum / Math.Max(many, 1)), (float)(all / Math.Max(many, 1)));
            };
            float waves = WeatherState.SplashGusts;
            Vector2 one = mean(1f), half = mean(0.6f), light = mean(0.25f);
            SprayJudge(half.X < 0.55f * one.X && half.X > 0.05f * one.X && light.X < 0.06f * one.X, "it rains 0.6 and 0.25 times as hard: {0:0.00} and {1:0.000} times as much of it", half.X / one.X, light.X / one.X);
            WeatherState.SplashHaze = 2f;
            Vector2 two = mean(1f);
            WeatherState.SplashHaze = 0.5f;
            Vector2 less = mean(1f);
            WeatherState.SplashHaze = 1f;
            SprayJudge(Math.Abs(two.X / one.X - 2f) < 0.06f && Math.Abs(less.X / one.X - 0.5f) < 0.03f && two.Y > one.Y * 1.4f, "Splash haze at 2 and 0.5: {0:0.00} and {1:0.00} times as much, and it hides {2:0.00} and {3:0.00} times as much", two.X / one.X, less.X / one.X, two.Y / one.Y, less.Y / one.Y);
            // "Splash haze needs rain": the same in the hardest rain, more or less of it in lighter rain, none without. And as much by hand, where the rain is one figure for everywhere.
            var needs = new List<Vector4>();
            foreach (float way in new[] { 0.25f, 0.6f, 1f, 2f, 3f })
            {
                WeatherState.SplashHazeRain = way;
                needs.Add(new Vector4(mean(1f).X, mean(0.6f).X, mean(0.25f).X, mean(0.05f).X) / one.X);
            }
            bool falls = true;
            for (int n = 0; n < needs.Count; n++)
                falls &= Math.Abs(needs[n].X - 1f) < 0.01f && needs[n].W == 0f && (n == 0 || needs[n].Y < needs[n - 1].Y && needs[n].Z <= needs[n - 1].Z);
            SprayJudge(falls && needs[0].Z > 0.25f && needs[4].Y < 0.05f, "Splash haze needs rain at 0.25, 0.6, 1, 2 and 3: in the hardest rain {0:0.00} to {1:0.00} times as much; at 0.6 of it {2}; at 0.25 of it {3}; in a trace of it none",
                needs[0].X, needs[4].X, string.Join(", ", needs.ConvertAll(v => v.Y.ToString("0.00", CultureInfo.InvariantCulture))), string.Join(", ", needs.ConvertAll(v => v.Z.ToString("0.000", CultureInfo.InvariantCulture))));
            WeatherState.SplashHazeRain = 0.25f;
            float byHand = Spray.Many(0.3f, 0f, true), byHandNone = Spray.Many(0f, 0f, true);
            WeatherState.SplashHazeRain = 3f;
            SprayJudge(byHand > 0.6f && byHand < 1f && byHandNone == 0f && Spray.Many(0.3f, 0f, true) < 0.05f && Spray.Many(1f, 0f, true) == 1f, "and with 0.3 of the rain by hand {0:0.00} and {1:0.000} times as much at 0.25 and 3", byHand, Spray.Many(0.3f, 0f, true));
            WeatherState.SplashHazeRain = 1f;

            // "Splash haze brightness": it hides as much, and is the lighter or darker.
            Func<float, Vector2> lit = way =>
            {
                WeatherState.SplashHazeBright = way;
                float hid = mean(1f).Y;
                byte[] seen = SprayBytes(device, context, stage.Picture);
                double sum = 0.0;
                for (int n = 0; n < stage.Wide * stage.Tall; n++)
                    if ((SprayKind)_spraySeen.Kinds[n] == SprayKind.Ground) { uint v = BitConverter.ToUInt32(seen, n * 4); int e = (int)(v >> 6 & 31), m = (int)(v & 63); sum += e == 0 ? m / 64.0 / 16384.0 : (1.0 + m / 64.0) * Math.Pow(2, e - 15); }
                return new Vector2(hid, (float)sum);
            };
            Vector2 lit1 = lit(1f), dull = lit(0.3f), pale = lit(2f);
            WeatherState.SplashHazeBright = 1f;
            SprayJudge(dull.X == lit1.X && pale.X == lit1.X && dull.Y < lit1.Y && pale.Y > lit1.Y, "Splash haze brightness at 0.3 and 2: it hides {0:0.000} and {1:0.000} times as much; the ground seen through it is {2:0.00} and {3:0.00} times as light", dull.X / lit1.X, pale.X / lit1.X, dull.Y / lit1.Y, pale.Y / lit1.Y);

            stage.Want.Flakes = 0.5f;
            Vector2 wet = mean(1f);
            stage.Want.Flakes = 0f;
            SprayJudge(wet.X > 0.12f * one.X && wet.X < 0.28f * one.X, "half of it snow: {0:0.00} times as much", wet.X / one.X);

            // How high it stands: over the ship's shadowed legs and the trunks behind it is seen how fast it thins upwards.
            Func<float> high = () =>
            {
                SprayGo(device, context, use, stage, 1f);
                float[] hides = Spray.Told(device, context, out _, out int wide, out int tall, out _);
                double low = 0.0, above = 0.0;
                int a = 0, b = 0;
                for (int y = 0; y < tall; y++)
                    for (int x = 0; x < wide; x++)
                    {
                        Vector3 p = SprayPlace(stage, x, y);
                        if (SprayKindAt(stage, x, y) != SprayKind.Man || p.Z < 40f)
                            continue;
                        float over = p.Y - SprayGround(p.X, p.Z);
                        if (over > 0.05f && over < 0.2f) { low += hides[x + y * wide]; a++; }
                        else if (over > 0.42f && over < 0.62f) { above += hides[x + y * wide]; b++; }
                    }
                return (float)(above / Math.Max(b, 1) / Math.Max(low / Math.Max(a, 1), 1e-6));
            };
            float at1 = high();
            WeatherState.SplashHazeHeight = 2f;
            float at2 = high();
            WeatherState.SplashHazeHeight = 0.5f;
            float atHalf = high();
            WeatherState.SplashHazeHeight = 1f;
            SprayJudge(at1 > 0.03f && at1 < 0.4f && at2 > at1 * 1.6f && atHalf < at1 * 0.5f, "before the people's legs at half a metre there is {0:0.00} of what there is at their feet; with the height at 2 {1:0.00}, at 0.5 {2:0.00}", at1, at2, atHalf);

            // The gusts: as the sheets of rain have them.
            SprayStand(device, context, stage, 7, new Vector3(0f, 9f, 0f));
            WeatherState.SplashHaze = 1f;
            SprayGo(device, context, use, stage, -1f);
            Spray.Told(device, context, out float[] deepWith, out int w, out int t, out _);
            deepWith = (float[])deepWith.Clone();
            WeatherState.SplashGusts = 0f;
            SprayGo(device, context, use, stage, -1f);
            Spray.Told(device, context, out float[] deepNo, out _, out _, out _);
            int others = 0;
            for (int n = 0; n < deepNo.Length; n++)
                others += deepNo[n] != deepWith[n] ? 1 : 0;
            WeatherState.SplashGusts = waves;
            SprayJudge(others == 0, "with Splash gust waves at 0 it is the same: {0} places are others", others);

            // "Splash haze in gusts": at a dozen places of the field of gusts, for one view may lie in one great gust, and in rain hard enough not to be cut short.
            float hardly = TestSprayRain;
            TestSprayRain = 1.6f;
            var blown = new Vector3[3];
            const int places = 12;
            for (int place = 0; place < places; place++)
            {
                SprayStand(device, context, stage, 7, new Vector3(0f, 9f, 0f));
                stage.Data.HerePos = new Vector4(Gusts.Wrapped((Vector3D)(SprayWorld(new Vector3(place * 371f, 0f, place * 533f))), Gusts.Wrap), 0f);
                for (int n = 0; n < 3; n++)
                {
                    WeatherState.SplashHazeGusts = n == 2 ? 3f : n;
                    SprayGo(device, context, use, stage, -1f);
                    Spray.Told(device, context, out float[] deepNow, out _, out _, out _);
                    double differs = SpraySpread(stage, deepNow, w, t, out double level, out double clear);
                    blown[n] += new Vector3((float)differs, (float)level, (float)clear) / places;
                }
            }

            TestSprayRain = hardly;
            WeatherState.SplashHazeGusts = 1f;
            SprayJudge(blown[0].X < 0.75f * blown[1].X && blown[2].X > 1.25f * blown[1].X && blown[2].Z > blown[1].Z && Math.Abs(blown[0].Y / blown[1].Y - 1f) < 0.3f,
                "Splash haze in gusts at 0, 1 and 3, at a dozen places: it differs by {0:0.00}, {1:0.00} and {2:0.00} of its mean from place to place, the mean is {3:0.00}, 1 and {4:0.00}; {5:0.00}, {6:0.00} and {7:0.00} of the ground is clear",
                blown[0].X, blown[1].X, blown[2].X, blown[0].Y / blown[1].Y, blown[2].Y / blown[1].Y, blown[0].Z, blown[1].Z, blown[2].Z);
            SprayStand(device, context, stage, 7, new Vector3(0f, 9f, 0f));
            double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
            int points = 0;
            for (int y = 0; y < t; y++)
                for (int x = 0; x < w; x++)
                {
                    Vector3 p = SprayPlace(stage, x, y);
                    float away = (p - _sprayEyeNow).Length();
                    if (SprayKindAt(stage, x, y) != SprayKind.Ground || away < 40f || away > 120f || deepWith[x + y * w] <= 0f)
                        continue;
                    Vector3 here = SprayWorld(p - _sprayEyeNow);
                    float up = p.Y - _sprayEyeNow.Y, foot = _sprayEyeNow.Y;
                    var gusty = new Vector3(stage.Data.Gusty.X, stage.Data.Gusty.Y, stage.Data.Gusty.Z);
                    Vector3 q = here - _sprayUp * up - _sprayUp * foot + new Vector3(stage.Data.HerePos.X, stage.Data.HerePos.Y, stage.Data.HerePos.Z);
                    double g = Gusts.Signal(Gusts.Wrapped((Vector3D)(q - gusty), Gusts.Wrap)), d = deepWith[x + y * w];
                    sx += g; sy += d; sxx += g * g; syy += d * d; sxy += g * d; points++;
                }

            double goes = (points * sxy - sx * sy) / Math.Sqrt(Math.Max((points * sxx - sx * sx) * (points * syy - sy * sy), 1e-20)), mean1 = sy / Math.Max(points, 1), spread = Math.Sqrt(Math.Max(syy / Math.Max(points, 1) - mean1 * mean1, 0.0)) / Math.Max(mean1, 1e-9);
            SprayJudge(points > 500 && goes > 0.65 && spread > 0.25, "over a field with gusts it goes with the gust of the place: correlation {0:0.00} over {1} places, and differs by {2:0.00} of its mean from one to the next", goes, points, spread);
        }

        // Nothing of the haze behind a thing on the thing itself, no haze in the air before an edge or a railing, and no dark rim round them.
        private static void SprayEdges(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            foreach (int view in new[] { 2, 1, 8 })
            {
                SprayStand(device, context, stage, view);
                SprayGo(device, context, use, stage, 1f);
                float[] hides = Spray.Told(device, context, out _, out int wide, out int tall, out _);
                byte[] seen = SprayBytes(device, context, stage.Picture);
                Func<int, int, float> light = (x, y) => { uint v = BitConverter.ToUInt32(seen, (x + y * stage.Wide) * 4); int e = (int)(v >> 6 & 31), m = (int)(v & 63); return e == 0 ? m / 64f / 16384f : (1f + m / 64f) * (float)Math.Pow(2, e - 15); };
                // The picture is grey all over, 0.02: what is lighter is haze. On people over a metre and a half up and the high parts of things there is to be none, though the ground behind them is hazy.
                int high = 0, lit = 0;
                float most = 0f, ground = 0f;
                int grounds = 0;
                for (int y = 0; y < stage.Tall; y++)
                    for (int x = 0; x < stage.Wide; x++)
                    {
                        int n = x + y * stage.Wide;
                        var kind = (SprayKind)_spraySeen.Kinds[n];
                        float l = light(x, y) - 0.02f;
                        if (kind == SprayKind.Ground && 1f / stage.Depths[n] > 35f) { ground += l; grounds++; }
                        if (kind != SprayKind.Man)
                            continue;
                        Vector3 r = SprayOwn(new Vector3(stage.Data.Right.X, stage.Data.Right.Y, stage.Data.Right.Z)), u = SprayOwn(new Vector3(stage.Data.Up.X, stage.Data.Up.Y, stage.Data.Up.Z)), f = -SprayOwn(new Vector3(stage.Data.Back.X, stage.Data.Back.Y, stage.Data.Back.Z));
                        Vector3 p = _sprayEyeNow + (r * (((x + 0.5f) / stage.Wide * 2f - 1f) * stage.Want.Lens.X) + u * ((1f - (y + 0.5f) / stage.Tall * 2f) * stage.Want.Lens.Y) + f) / stage.Depths[n];
                        float over = p.Y - (Math.Abs(p.X) < 20f && Math.Abs(p.Z) < 15f ? DeckTop : SprayGround(p.X, p.Z));
                        if (over < 1.25f || _spraySeen.Normals[n].Y > 0.3f)
                            continue;
                        high++; lit += l > 0.004f ? 1 : 0; most = Math.Max(most, l);
                    }

                if (high > 0)
                    SprayJudge(lit <= high / 50, "from \"{0}\": of the {1} pixels of people above their belts {2} have haze on them ({3:0.0000} at the most; the ground beyond 35 m has {4:0.0000})", SprayViews[view - 1].Name, high, lit, most, ground / Math.Max(grounds, 1));

                // And beside things: no ground pixel next to an upright one much darker or lighter than the ground some pixels on.
                int looked = 0, rims = 0;
                for (int y = 20; y < stage.Tall - 20; y++)
                    for (int x = 20; x < stage.Wide - 20; x++)
                    {
                        int n = x + y * stage.Wide;
                        if ((SprayKind)_spraySeen.Kinds[n] != SprayKind.Ground || stage.Depths[n] <= 0f)
                            continue;
                        bool beside = false;
                        foreach (int dx in new[] { -1, 1 })
                            beside |= stage.Depths[n + dx] > stage.Depths[n] * 1.35f && _spraySeen.Normals[n + dx].Y < 0.2f;
                        if (!beside)
                            continue;
                        int on = stage.Depths[n + 9] < stage.Depths[n] * 1.05f && (SprayKind)_spraySeen.Kinds[n + 9] == SprayKind.Ground ? n + 9 : stage.Depths[n - 9] < stage.Depths[n] * 1.05f && (SprayKind)_spraySeen.Kinds[n - 9] == SprayKind.Ground ? n - 9 : -1;
                        if (on < 0 || Math.Abs(stage.Depths[on] / stage.Depths[n] - 1f) > 0.05f)
                            continue;
                        looked++;
                        float a = light(x, y) - 0.02f, b = light(on % stage.Wide, y) - 0.02f;
                        rims += Math.Abs(a - b) > 0.3f * Math.Max(a, b) + 0.004f ? 1 : 0;
                    }

                SprayJudge(looked < 50 || rims <= looked / 15, "from \"{0}\": of {1} pixels of ground right beside an upright thing {2} are much lighter or darker than the ground nine pixels on", SprayViews[view - 1].Name, looked, rims);
            }
        }

        // The camera goes by a few centimetres a frame: nothing jumps. What a place of the ground has on one frame against the mean of the frames before and after it.
        private static void SprayStill(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            foreach (int view in new[] { 2, 3 })
            {
                const int frames = 9;
                var all = new float[frames][];
                int wide = 0, tall = 0;
                byte[][] kinds = new byte[frames][];
                for (int n = 0; n < frames; n++)
                {
                    SprayStand(device, context, stage, view, new Vector3(0.004f, 0.0015f, 0.02f) * n);
                    SprayGo(device, context, use, stage, 1f);
                    all[n] = (float[])Spray.Told(device, context, out _, out wide, out tall, out _).Clone();
                    kinds[n] = (byte[])_spraySeen.Kinds.Clone();
                }

                double jumps = 0.0, level = 0.0;
                int many = 0, large = 0;
                for (int y = 1; y < tall - 1; y++)
                    for (int x = 1; x < wide - 1; x++)
                    {
                        int at = x + y * wide, px = x * 4 + 2 + (y * 4 + 2) * stage.Wide;
                        for (int n = 1; n < frames - 1; n++)
                        {
                            if (kinds[n - 1][px] != kinds[n][px] || kinds[n + 1][px] != kinds[n][px] || all[n][at] <= 0.02f)
                                continue;
                            float jump = Math.Abs(all[n][at] - 0.5f * (all[n - 1][at] + all[n + 1][at]));
                            jumps += jump; level += all[n][at]; many++;
                            large += jump > 0.05f ? 1 : 0;
                        }
                    }

                SprayJudge(many > 1000 && jumps / many < 0.012 && large < many / 25, "from \"{0}\", walking a metre and a fifth a second: a place that hides {1:0.000} jumps by {2:0.0000} from one frame to the next, {3:0.00} % of them by more than a twentieth", SprayViews[view - 1].Name, level / Math.Max(many, 1), jumps / Math.Max(many, 1), 100.0 * large / Math.Max(many, 1));
            }
        }

        // A deck in the air: she has her own haze, and carries it; at speed it is gone.
        private static void SprayShip(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            _spraySails = true;
            _sprayDirections = 0;
            RainDirections.Release();
            try
            {
                var had = new List<float>();
                foreach (float speed in new[] { 0f, 5f, 15f, 40f })
                    foreach (float gone in new[] { 0f, 6.3f })
                    {
                        _spraySail = new Vector3(gone, 0f, 0f);
                        _spraySpeed = new Vector3(speed, 0f, 0f);
                        _sprayKeepsDue = true;
                        SprayStand(device, context, stage, 2, new Vector3(0f, 9f, -4f));
                        SprayGo(device, context, use, stage, 1f);
                        float[] hides = Spray.Told(device, context, out float[] deep, out int wide, out int tall, out _);
                        double sum = 0.0;
                        int many = 0;
                        for (int y = 0; y < tall; y++)
                            for (int x = 0; x < wide; x++)
                                if (SprayKindAt(stage, x, y) == SprayKind.Hull)
                                {
                                    Vector3 p = SprayPlace(stage, x, y);
                                    if (Math.Abs(p.Y - 7.25f) < 0.03f && p.Z > 28f) { sum += deep[x + y * wide]; many++; }
                                }
                        had.Add((float)(sum / Math.Max(many, 1)) / SprayDeepest);
                        if (many < 500) SprayJudge(false, "the deck aloft is not in view: {0} places", many);
                    }

                SprayJudge(had[0] > 0.5f && Math.Abs(had[1] - had[0]) < 0.12f && had[2] > 0.85f * had[0] && Math.Abs(had[3] - had[2]) < 0.12f && had[4] > 0.3f * had[0] && had[4] < 0.8f * had[0] && had[6] < 0.001f, "on a deck aloft, at rest and 6 m on: {0:0.00}, {1:0.00} of the most there can be; at 5 m/s {2:0.00}, {3:0.00}; at 15 m/s {4:0.00}; at 40 m/s {6:0.00}", had[0], had[1], had[2], had[3], had[4], had[5], had[6]);
            }
            finally
            {
                _spraySails = false;
                _sprayDirections = 1;
                _sprayKeepsDue = true;
                _sprayStood = new Vector3(float.NaN);
            }
        }

        // What it leaves behind on the stages, what an error in it does, and how much memory it takes.
        private static void SprayLeaves(Device device, DeviceContext context, Resolved use, SprayStage stage)
        {
            SprayStand(device, context, stage, 1);
            Action<float> go = many => { WeatherState.SplashHaze = many; SprayGo(device, context, use, stage, 1f); context.OutputMerger.SetRenderTargets(stage.Target); context.OutputMerger.SetBlendState(null); };
            go(1f);
            go(0f);
            List<IntPtr> without = YardStages(context, false), withoutV = YardStages(context, true);
            go(1f);
            List<IntPtr> with = YardStages(context, false), withV = YardStages(context, true);
            int other = 0;
            for (int n = 0; n < with.Count; n++) other += with[n] != without[n] && without[n] != IntPtr.Zero ? 1 : 0;
            int left = 0;
            for (int n = 0; n < with.Count; n++) left += with[n] != without[n] && with[n] != IntPtr.Zero ? 1 : 0;
            for (int n = 0; n < withV.Count; n++) left += withV[n] != withoutV[n] ? 1 : 0;
            SprayJudge(left == 0 && other <= 24, "it leaves {0} things of its own on the stages, and takes {1} off", left, other);

            _spraySaidStopped = true;       // (it is meant to)
            TestFault = Faults.Spray.Number;
            TestFaultTimes = 1f;
            go(1f);
            bool stopped = Faults.Spray.Stopped, others = Faults.Splashes.Stopped || Faults.Drops.Stopped;
            TestFault = TestFaultTimes = 0f;
            int runs = _sprayRuns;
            go(1f);
            SprayJudge(stopped && !others && _sprayRuns == runs, "an error in it stops it alone: it {0}, the splashes and drops {1}", stopped ? "stopped" : "WENT ON", others ? "STOPPED" : "go on");
            Faults.Clear(Faults.Spray);
            go(1f);
            _spraySaidStopped = false;
            SprayJudge(!Faults.Spray.Stopped && _sprayRuns == runs + 1, "tried again it runs");

            using (var large = new SprayStage(device, 3840, 2160, stage.Want))
            {
                SprayStand(device, context, large, 1);
                SprayGo(device, context, use, large, 1f);
                SprayJudge(Spray.Holds() < 5000000, "at 3840 x 2160 it holds {0:0.00} million bytes on the card", Spray.Holds() / 1e6);
            }

            Spray.TrimIdle(false, 1);
            Spray.TrimIdle(false, 1 + 11 * System.Diagnostics.Stopwatch.Frequency);
            SprayJudge(Spray.Holds() == 0, "ten seconds after the rain has stopped it holds {0}", Spray.Holds());
        }

        // How long the card takes over something, by its own clock (x), and the processor to ask for it (y), milliseconds: the middle one of 320 goes, 32 of them asked for at a time. (Asked for one by one, with a wait for each,
        // the card was idle nine tenths of the time and let its clocks fall to a quarter and its memory's to a fortieth, and all took many times as long. In the game it has no such rest.)
        private static Vector2 SprayTook(Device device, DeviceContext context, Action before, Action what)
        {
            const int many = 32, rounds = 14, unused = 4;
            var card = new List<double>();
            var hands = new List<double>();
            var begins = new Query[many];
            var ends = new Query[many];
            for (int n = 0; n < many; n++)
            {
                begins[n] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
                ends[n] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
            }

            using (var whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                for (int round = 0; round < rounds; round++)
                {
                    context.Begin(whole);
                    for (int n = 0; n < many; n++)
                    {
                        before();
                        context.End(begins[n]);
                        long at = System.Diagnostics.Stopwatch.GetTimestamp();
                        what();
                        if (round >= unused)
                            hands.Add((System.Diagnostics.Stopwatch.GetTimestamp() - at) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                        context.End(ends[n]);
                    }

                    context.End(whole);
                    QueryDataTimestampDisjoint clock;
                    while (!context.GetData(whole, out clock)) { }
                    if (!clock.Disjoint && round >= unused)
                        for (int n = 0; n < many; n++)
                            if (context.GetData(begins[n], out long one) && context.GetData(ends[n], out long two))
                                card.Add((two - one) * 1000.0 / clock.Frequency);
                }

            for (int n = 0; n < many; n++)
            {
                begins[n].Dispose();
                ends[n].Dispose();
            }

            card.Sort();
            hands.Sort();
            return new Vector2(card.Count > 0 ? (float)card[card.Count / 2] : -1f, (float)hands[hands.Count / 2]);
        }

        // What it costs: with and without it, in turns, at the owner's size, with all that is on the card between them the same.
        private static void SprayTimes(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, int half)
        {
            foreach (int wide in new[] { 3840 })
                using (var stage = new SprayStage(device, wide, wide * 9 / 16, want))
                    foreach (int view in half == 1 ? new[] { 1, 2, 3 } : half == 2 ? new[] { 4, 5, 6 } : half > 2 ? new[] { half - 2 } : new[] { 1, 2, 3, 4, 5, 6 })
                    {
                        SprayStand(device, context, stage, view);
                        WeatherState.SplashHaze = 1f;
                        SprayGo(device, context, use, stage, -1f);
                        Constants data = stage.Data;
                        data.Falls.Z = 1f;
                        context.UpdateSubresource(ref data, _constants);
                        Spray.Told(device, context, out _, out int w, out int t, out int tiles);
                        var with = new List<double>();
                        var without = new List<double>();
                        var hands = new List<double>();
                        // (The card kept awake by ten rounds of the haze and copies of the picture before each: with little to do it lets its clock fall within seconds, and all takes many times as long. Then a grain of the haze's own work, which waits for those to end: else the haze's first step does, and the wait counts as its time.)
                        Action<int> hazed = stop =>
                        {
                            Spray.TestStop = stop;
                            SprayRun(device, context, stage.Target, stage.Want, data, stage.DepthView, _spraySeen.LiesView, null, null, _testState);
                        };
                        Action copies = () =>
                        {
                            for (int n = 0; n < 10; n++)
                                hazed(3);
                            for (int n = 0; n < 12; n++)
                                context.CopyResource(stage.Picture, stage.Other);
                        };
                        int stops = 0;
                        Action before = () =>
                        {
                            float was = WeatherState.SplashHaze;
                            WeatherState.SplashHaze = 1f;
                            copies();
                            context.ClearRenderTargetView(stage.Target, new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.02f, 0.02f, 1f));
                            hazed(-1);
                            WeatherState.SplashHaze = was;
                            Spray.TestStop = stops;
                        };
                        for (int turn = 0; turn < 6; turn++)
                        {
                            foreach (float many in new[] { 0f, 1f })
                            {
                                WeatherState.SplashHaze = many;
                                Vector2 took = SprayTook(device, context, before, () => hazed(0));
                                (many > 0f ? with : without).Add(took.X);
                                if (many > 0f) hands.Add(took.Y);
                            }
                        }

                        with.Sort(); without.Sort(); hands.Sort();
                        double costs = with[3] - without[3];
                        SpraySay("  {0} x {1}, \"{2}\": {3:0.0000} ms on the card ({4:0.0000} to {5:0.0000} over six turns of 320), {6:0.0000} on the processor; drawn on {7:0} % of the picture", stage.Wide, stage.Tall, SprayViews[view - 1].Name, costs, with[0] - without[3], with[5] - without[3], hands[3], 100.0 * tiles * 64 / (w * t));
                        if (wide == 3840)
                        {
                            // (Its parts: what is laid over the picture stays what it was, as nothing is drawn after a part that is left off.)
                            var parts = new double[3];
                            for (int part = 1; part <= 3; part++)
                            {
                                stops = part;
                                double least = double.MaxValue;
                                for (int turn = 0; turn < 3; turn++)
                                    least = Math.Min(least, SprayTook(device, context, before, () => hazed(stops)).X - without[3]);
                                parts[part - 1] = least;
                            }
                            Spray.TestStop = stops = 0;
                            SpraySay("         (the work done before each to keep the card awake took {0:0.000} ms; and with the haze off {1:0.0000})", SprayTook(device, context, () => hazed(-1), () => { copies(); hazed(-1); }).X, without[3]);
                            Spray.TestStop = 0;
                            SpraySay("         of which: what lies where {0:0.0000}, which places are worked on {1:0.0000}, how much is seen and its light {2:0.0000}, which tiles, and laying it over the picture {3:0.0000}", parts[0], parts[1] - parts[0], parts[2] - parts[1], costs - parts[2]);
                        }
                        if (wide == 3840)
                            SprayJudge(costs <= 0.10, "within the 0.10 ms it was given");
                    }

            WeatherState.SplashHaze = 1f;
        }
    }
}
