using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>3D snow, the depth outside the game (tools\snow3d-lies-check.ps1): the rule for one place, days of the real weather over a planet's ground, the map on the card. Nothing in the game calls this.</summary>
    internal static partial class SnowDeepLiesCheck
    {
        private static bool _right;
        private static Action<string> _say;

        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        private static string F(double v, string form = "0.0") => v.ToString(form, CultureInfo.InvariantCulture);

        internal static bool Run(string part, string more, bool hardware, Action<string> say)
        {
            _right = true;
            _say = say;
            foreach (string one in part.Split(','))
            {
                if (one == "rule") Rule();
                if (one == "card") Card(hardware);
                if (one == "own") Own(hardware);
                if (one == "blocks") Blocks(hardware);
                if (one == "days") WeatherMap.SnowDays(more, say, Expect);
            }

            return _right;
        }

        // ---- one place -------------------------------------------------------------------------------------------------

        private static float _water, _pack, _cover;

        private static void Under(float falls, float warmth, double hours, bool rain = false)
        {
            var by = new GroundRecord.Paces { Player = 4f, Planet = 4f, BuildRain = 20f, BuildSnow = 20f, BuildDust = 60f, WashesSnow = 2f, WashesDust = 1f, LeavesWet = 10f };
            float wet = 0f, dust = 0f, share = rain ? 0f : Land.Cold(warmth);
            for (int n = 0; n < hours * 900.0; n++)
            {
                var here = new GroundRecord.Weather { Rain = falls * (1f - share), Snow = falls * share, Warmth = warmth, Dries = 900f, Blows = 7200f };
                GroundRecord.Step(ref wet, ref _cover, ref dust, here, by);
                float had = _water, fades = (falls >= 0.01f ? 0f : by.Planet / Land.SnowLasts(warmth)) + here.Rain * by.Player / by.BuildRain * by.WashesSnow;
                float laid = GroundRecord.Deepen(ref _water, _cover, here.Snow * Land.Stays(warmth), here.Rain, warmth, fades, by.Planet / 86400f, 1f);
                _pack = _water <= 0f ? 0f : GroundRecord.Settled(_pack, had, laid, warmth, here.Rain >= 0.01f, by.Planet / 86400f);
            }
        }

        private static float Depth => _pack > 0f ? 100f * GroundRecord.Seen(_water / _pack, _cover) : 0f;

        private static void Rule()
        {
            void Bare() { _water = _pack = _cover = 0f; }
            string Now() => F(Depth) + " cm (" + F(_water) + " mm of water, " + F(_pack, "0") + " kg to a cubic metre, cover " + F(_cover, "0.00") + ")";
            Bare(); Under(0.05f, -6f, 24); float light = Depth; _say("  a day of light snow (a twentieth) at -6: " + Now());
            Bare(); Under(0.2f, -6f, 24); float day = Depth; _say("  a day of ordinary snow (a fifth) at -6: " + Now());
            Under(0f, -6f, 48); float settled = Depth; _say("  and two days later: " + Now());
            Bare(); Under(0.2f, -0.8f, 24); float mild = Depth; _say("  the same day at -0.8: " + Now());
            Bare(); Under(0.6f, -6f, 6); _say("  six hours of the hardest steady snow at -6: " + Now());
            Expect("a day of snow comes to 10 to 30 cm, less when it is mild, and sinks as it lies", day > 10f && day < 30f && mild < 0.8f * day && settled < 0.9f * day && light > 2f);
            Bare();
            for (int n = 0; n < 21; n++) { Under(0.2f, -12f, 16); Under(0f, -12f, 8); }
            float weeks = Depth; _say("  three weeks with snow for two thirds of the time at -12: " + Now());
            Expect("weeks of it on a cold mountain come to about a metre and no more", weeks > 60f && weeks < 130f);
            Bare(); Under(0.2f, -6f, 24); float was = Depth, last = Depth, step = 0f; double gone = 0.0;
            for (; gone < 60.0 && Depth > 0f; gone += 0.5) { Under(0f, 3f, 0.5); step = Math.Max(step, last - Depth); last = Depth; if (gone % 2.0 == 0.0) _say("    3 degrees over freezing, after " + F(gone + 0.5) + " h: " + Now()); }
            Expect("three degrees of warmth take it away within a day or so and not at a stroke", gone < 30.0 && gone > 3.0 && step < 0.35f * was, F(gone) + " h, at most " + F(step) + " cm in half an hour of " + F(was));
            Under(0.2f, -6f, 1); _say("  and an hour of new snow after it: " + Now());
            Expect("new snow after a thaw begins at the bottom again", Depth < 2.5f);
            Bare(); Under(0.2f, -6f, 24); Under(0.2f, 4f, 0.1, true); _say("  six minutes of rain on a day's snow: " + Now());
        }

        // ---- the map ----------------------------------------------------------------------------------------------------

        private static float FromHalf(ushort h)
        {
            int e = h >> 10 & 31, m = h & 1023;
            float v = e == 0 ? m / 16777216f : e == 31 ? float.NaN : (float)Math.Pow(2.0, e - 15) * (1f + m / 1024f);
            return (h & 0x8000) != 0 ? -v : v;
        }

        private static float[][] Read(Device device, DeviceContext c, ShaderResourceView view)
        {
            using (var picture = view.ResourceAs<Texture2D>())
            {
                Texture2DDescription form = picture.Description;
                form.Usage = ResourceUsage.Staging;
                form.BindFlags = BindFlags.None;
                form.CpuAccessFlags = CpuAccessFlags.Read;
                int n = form.Width;
                using (var read = new Texture2D(device, form))
                {
                    c.CopyResource(picture, read);
                    var back = new float[form.ArraySize][];
                    for (int k = 0; k < back.Length; k++)
                    {
                        back[k] = new float[n * n * 2];
                        SharpDX.DataBox box = c.MapSubresource(read, k, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        var row = new short[n * 2];
                        for (int y = 0; y < n; y++)
                        {
                            Marshal.Copy(box.DataPointer + y * box.RowPitch, row, 0, n * 2);
                            for (int x = 0; x < n * 2; x++)
                                back[k][y * n * 2 + x] = FromHalf((ushort)row[x]);
                        }

                        c.UnmapSubresource(read, k);
                    }

                    return back;
                }
            }
        }

        private static void Card(bool hardware)
        {
            WeatherState.Snow3DOwn = 0f;        // (every height here is held against what fell; the planet's own snow: Own)
            SnowFrame frame = SnowDeepCheck.Frame(new Vector3(0f, 0f, 1.7f), 20f, 25f, 1920, 1080);
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                DeviceContext c = device.ImmediateContext;
                SnowDeepLies.MadeUp = true;
                SnowDeepStubs.Fill(device, c, frame, "gdp");
                float low = (float)(frame.Origin - frame.Middle).Length() - 500f;      // (the origin lies 500 m over the low ground)
                var table = new GroundRecord.DeepTable { Frame = frame, FirstX = -20, FirstY = -20, FirstZ = 10, StepUp = 35f, LowRadius = low, Changed = 1, Lies = new Vector4[41 * 41 * 16] };
                void Lay(float depth) { for (int n = 0; n < table.Lies.Length; n++) table.Lies[n] = new Vector4(depth, 1f, 0.8f, depth); }
                Lay(0.3f);
                SnowDeepLies.TestHand(table);
                int frames = 0;
                // (The made-up ground's own rows go with it.)
                for (; frames < 60 && !SnowDeepLies.Ready || SnowDeepLies.View == null; frames++) { frame.Number++; SnowDeepLies.Step(device, c, frame); }
                Expect("the map is whole", SnowDeepLies.Ready, "after " + frames + " frames");
                float[][] lies = Read(device, c, SnowDeepLies.View);
                for (int k = 0; k < 3; k++)
                {
                    float t = SnowDeepStubs.LiesCell(k), least = 1e9f, most = 0f; double mean = 0.0; int some = 0, bare = 0, bad = 0;
                    const int n = SnowDeepStubs.LiesCells;
                    for (int y = -90; y < 90; y++)
                        for (int x = -90; x < 90; x++)
                        {
                            float px = (x + 0.5f) * t, py = (y + 0.5f) * t, v = lies[k][((x & (n - 1)) + (y & (n - 1)) * n) * 2];
                            if (float.IsNaN(v)) bad++;
                            if (Math.Abs(px) > 180f || Math.Abs(py) > 180f || (px + 20f) * (px + 20f) + (py + 20f) * (py + 20f) < 100f)
                                continue;
                            if (v <= 0f) { bare++; continue; }
                            some++; mean += v; least = Math.Min(least, v); most = Math.Max(most, v);
                        }

                    Expect("slice " + k, bad == 0 && some > 0 && mean / some > 0.2 && mean / some < 0.33 && most < 0.42f, "30 cm in the record are " + F(100 * mean / Math.Max(some, 1)) + " on the mean, " + F(100 * least) + " to " + F(100 * most) + "; bare for the slope " + bare + " of " + (some + bare));
                }

                int At(float x, float y) => (((int)Math.Floor(x / 0.25f) & 255) + ((int)Math.Floor(y / 0.25f) & 255) * 256) * 2;
                Expect("none where the ground is not known", lies[0][At(-20f, -20f)] == 0f);
                float before = lies[0][At(3f, 1f)];

                // A table with a third more: told of and made in so many frames; one with nothing new: not a thing.
                var second = new GroundRecord.DeepTable { Frame = frame, FirstX = -20, FirstY = -20, FirstZ = 10, StepUp = 35f, LowRadius = low, Changed = 2, Lies = new Vector4[41 * 41 * 16] };
                table = second; Lay(0.4f);
                SnowDeepLies.TestHand(second);
                for (frames = 0; frames < 40; frames++) { frame.Number++; SnowDeepLies.Step(device, c, frame); }
                lies = Read(device, c, SnowDeepLies.View);
                Expect("a deeper snow is taken up", Math.Abs(lies[0][At(3f, 1f)] / before - 4f / 3f) < 0.02f, F(100 * before) + " -> " + F(100 * lies[0][At(3f, 1f)]) + " cm");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (frames = 0; frames < 2000; frames++) { frame.Number++; SnowDeepLies.Step(device, c, frame); }
                _say("  on the processor, a frame with nothing new (one in four makes 4 pieces): " + F(watch.Elapsed.TotalMilliseconds / frames, "0.0000") + " ms");
                if (hardware)
                    Time(device, c, frame);

                // The camera goes along: what comes into reach is there at once, the same as if it had always been.
                frame.Eye = new Vector3(37.3f, -12.1f, 1.7f); frame.Number++;
                frame.Camera = frame.Out(frame.Eye);
                SnowDeepStubs.Fill(device, c, frame, "gdp");
                for (frames = 0; frames < 30; frames++) { frame.Number++; SnowDeepLies.Step(device, c, frame); }
                float[][] moved = Read(device, c, SnowDeepLies.View);
                Expect("the camera moves on and the snow stays where it was", Math.Abs(moved[0][At(20f, 1f)] - lies[0][At(20f, 1f)]) < 1e-3f && moved[0][At(60f, -10f)] > 0.15f || moved[0][At(60f, -10f)] == lies[1][((60 & 255) + (-10 & 255) * 256) * 2]);
                // A roof over a place, four metres up; one that has only just come down; and off again.
                float[] Roofed(float stands)
                {
                    ShelterCheck.SnowRoof(device, c, frame, new Vector3(50f, 0f, 6f), stands);
                    SnowDeepLies.TestAll();
                    for (int n = 0; n < 40; n++) { frame.Number++; SnowDeepLies.Step(device, c, frame); }
                    float[] now = Read(device, c, SnowDeepLies.View)[0];
                    return new[] { now[At(50f, 0f)], now[At(58f, 0f)], now[At(50f, 8.5f)], now[At(42f, 0f)], now[At(63f, 0f)], now[At(50f, 13f)] };
                }

                float[] young = Roofed(0f), under = Roofed(1f);      // (in this order: what has been under a roof stays empty)
                Expect("none under a roof, all of it three metres outside", under[0] + under[1] + under[2] + under[3] == 0f && under[4] > 0.2f && under[5] > 0.2f, string.Join(" ", under.Select(v => F(100 * v))) + " cm");
                Expect("a grid that is only passing takes none away", young.All(v => v > 0.2f), string.Join(" ", young.Select(v => F(100 * v))) + " cm");
                // The frame of measure laid anew, a little aside and turned: the whole map in that frame, the snow where it was, by the table of the frame before.
                FallShadow.Made = null; FallShadow.Release();
                var third = new GroundRecord.DeepTable { Frame = frame, FirstX = -20, FirstY = -20, FirstZ = 10, StepUp = 35f, LowRadius = low, Changed = 3, Lies = new Vector4[41 * 41 * 16] };
                for (int n = 0; n < third.Lies.Length; n++) { float deep = 0.1f + 0.012f * (n / 16 % 41) + 0.004f * (n / 16 / 41); third.Lies[n] = new Vector4(deep, 1f, 0.8f, deep); }
                SnowDeepLies.TestHand(third);
                for (int n = 0; n < 40; n++) { frame.Number++; SnowDeepLies.Step(device, c, frame); }
                lies = Read(device, c, SnowDeepLies.View);
                SnowFrame next = SnowDeepCheck.Frame(new Vector3(0f, 0f, 1.7f), 20f, 25f, 1920, 1080);
                float turned = 0.3f;
                next.Number = frame.Number + 1; next.Laid = frame.Laid + 1; next.Planet = frame.Planet; next.Middle = frame.Middle;
                next.Origin = frame.Out(new Vector3(39.7f, -13.8f, 0f));
                next.Up = frame.Up; next.East = frame.East * (float)Math.Cos(turned) + frame.North * (float)Math.Sin(turned); next.North = Vector3.Cross(next.Up, next.East);
                next.Eye = new Vector3(0f, 0f, 1.7f); next.Camera = next.Out(next.Eye);
                SnowDeepStubs.Fill(device, c, next, "gdp");
                SnowDeepLies.Step(device, c, next);
                Expect("the frame laid anew: the map is whole in that frame", SnowDeepLies.Ready);
                float[][] after = Read(device, c, SnowDeepLies.View);
                var off = new List<float>();
                for (float y = -30f; y < 5f; y += 0.7f)
                    for (float x = 22f; x < 54f; x += 0.7f)
                    {
                        Vector3 there = next.In(frame.Out(new Vector3((float)(Math.Floor(x * 4f) + 0.5) / 4f, (float)(Math.Floor(y * 4f) + 0.5) / 4f, 0f)));
                        float was = lies[0][At(x, y)], now = after[0][At(there.X, there.Y)];
                        if (was > 0.05f && now > 0.05f)
                            off.Add(Math.Abs(now - was) / was);
                    }

                off.Sort();
                Expect("and the snow lies where it lay", off.Count > 30 && off[off.Count / 2] < 0.015f && off[off.Count * 9 / 10] < 0.05f, off.Count + " places: " + F(100f * off[off.Count / 2]) + " % other in the middle, one in ten over " + F(100f * off[off.Count * 9 / 10]) + " % (cells of 25 cm, turned)");
                if (hardware)
                    Anew(device, c, next);
                Expect("the card is well", device.DeviceRemovedReason.Success);
                SnowDeepLies.Release();
                SnowDeepStubs.LetGo();
            }
        }

        // The layer on the planet's own snow, which the made-up ground has north of a dead straight line: how deep, how what falls adds to it, and what its border is like.
        private static void Own(bool hardware)
        {
            const float Line = 30f;
            SnowFrame frame = SnowDeepCheck.Frame(new Vector3(0f, Line, 1.7f), 20f, 25f, 1920, 1080);
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                DeviceContext c = device.ImmediateContext;
                SnowDeepLies.MadeUp = true;
                SnowDeepLies.Release();
                SnowDeepStubs.Fill(device, c, frame, "gdp");
                float low = (float)(frame.Origin - frame.Middle).Length() - 500f;
                int told = 0;
                float[][] Lie(float own, float fallen, float cover)
                {
                    WeatherState.Snow3DOwn = own;
                    var table = new GroundRecord.DeepTable { Frame = frame, FirstX = -20, FirstY = -20, FirstZ = 10, StepUp = 35f, LowRadius = low, Changed = ++told, Lies = new Vector4[41 * 41 * 16] };
                    for (int n = 0; n < table.Lies.Length; n++) table.Lies[n] = new Vector4(fallen, cover, 0.9f, fallen);
                    SnowDeepLies.TestHand(table);
                    for (int n = 0; n < 40; n++) { frame.Number++; SnowDeepLies.Step(device, c, frame); }
                    return Read(device, c, SnowDeepLies.View);
                }

                float Of(float[][] map, int k, float x, float y, int what = 0)
                {
                    float t = SnowDeepStubs.LiesCell(k);
                    return map[k][(((int)Math.Floor(x / t) & 255) + ((int)Math.Floor(y / t) & 255) * 256) * 2 + what];
                }

                float[][] none = Lie(0f, 0f, 0f), thin = Lie(6f, 0f, 0f), bare = Lie(25f, 0f, 0f), fell = Lie(25f, 0.1f, 1f), alone = Lie(0f, 0.1f, 1f), deep = Lie(60f, 0f, 0f);
                Expect("the map is whole", SnowDeepLies.Ready);
                double most = 0.0, sum = 0.0, thinSum = 0.0, thinOut = 0.0, farOut = 0.0, adds = 0.0, within = 0.0, old = 0.0; int many = 0, places = 0;
                for (float y = Line - 24f; y < Line + 24f; y += 0.25f)
                    for (float x = -26f; x < 26f; x += 0.25f)
                    {
                        most = Math.Max(most, Of(none, 0, x, y));
                        if (y < Line - 0.5f) thinOut = Math.Max(thinOut, Of(thin, 0, x, y));
                        if (y < Line - 5f) farOut = Math.Max(farOut, Of(bare, 0, x, y));
                        // (Only where the ground is even enough: there what fell lies whole.)
                        if (Of(alone, 0, x, y) < 0.05f) continue;
                        places++;
                        adds = Math.Max(adds, Math.Abs(Of(fell, 0, x, y) - Of(bare, 0, x, y) - Of(alone, 0, x, y)));
                        if (y < Line + 5f) continue;
                        many++; sum += Of(bare, 0, x, y); thinSum += Of(thin, 0, x, y); old += Of(bare, 0, x, y, 1); within += Of(fell, 0, x, y, 1);
                    }

                Expect("at 0 there is none", most == 0.0);
                Expect("at 6 with nothing fallen it is as it was", Math.Abs(thinSum / many - 0.06) < 0.012 && thinOut == 0.0, F(100 * thinSum / many) + " cm on the mean");
                Expect("at 25 it is 25, and none well outside", many > 1000 && Math.Abs(sum / many - 0.25) < 0.05 && farOut == 0.0, F(100 * sum / many) + " cm on the mean of " + many + " places, " + F(100 * farOut) + " five metres outside");
                Expect("what falls adds to it everywhere", adds < 0.002, F(100 * adds, "0.00") + " cm off at the most, of " + places + " places");
                Expect("old snow under, new on top", Math.Abs(old / many - 0.3) < 0.01 && Math.Abs(within / many - 0.9) < 0.01, "freshness " + F(old / many, "0.00") + ", with 10 cm of new " + F(within / many, "0.00"));
                Expect("deeper by the slider", Of(deep, 0, 3f, Line + 12f) > 2.2f * Of(bare, 0, 3f, Line + 12f));
                foreach (KeyValuePair<string, float[][]> one in new[] { new KeyValuePair<string, float[][]>("25 cm", bare), new KeyValuePair<string, float[][]>("60 cm", deep) })
                {
                    float whole = one.Key == "25 cm" ? 0.25f : 0.6f;
                    var foot = new List<float>(); var way = new List<float>(); var steep = new List<double>();
                    for (float x = -26f; x < 26f; x += 0.25f)
                    {
                        float a = float.NaN, b = float.NaN;
                        for (float y = Line - 6f; y < Line + 8f; y += 0.25f)
                        {
                            float v = Of(one.Value, 0, x, y);
                            if (float.IsNaN(a) && v > 0.1f * whole) a = y;
                            if (float.IsNaN(b) && v > 0.75f * whole) b = y;
                            if (Of(alone, 0, x, y) < 0.08f) continue;
                            steep.Add(Math.Atan(Math.Sqrt(Math.Pow(Of(one.Value, 0, x + 0.25f, y) - v, 2) + Math.Pow(Of(one.Value, 0, x, y + 0.25f) - v, 2)) / 0.25) * 180.0 / Math.PI);
                        }

                        if (float.IsNaN(a) || float.IsNaN(b)) continue;
                        foot.Add(a - Line); way.Add(b - a);
                    }

                    way.Sort(); foot.Sort(); steep.Sort();
                    Expect("its border, " + one.Key, steep[steep.Count - 1] < 45.0 && steep[steep.Count * 999 / 1000] < 40.0 && foot[foot.Count - 1] - foot[0] > 1.2f && way[way.Count * 9 / 10] > 1.6f * way[way.Count / 10],
                        "steepest " + F(steep[steep.Count - 1]) + " degrees, one in a thousand over " + F(steep[steep.Count * 999 / 1000]) + "; begins " + F(foot[0]) + " to " + F(foot[foot.Count - 1]) + " m from the straight line; rises over "
                        + F(way[way.Count / 10]) + " to " + F(way[way.Count * 9 / 10]) + " m (one in ten less, one in ten more)");
                }

                // The coarser cells have the same border: no jump where the one goes over into the other.
                double off = 0.0; int looked = 0;
                for (float y = Line - 6f; y < Line + 8f; y += 1f)
                    for (float x = -26f; x < 26f; x += 1f)
                    {
                        float mean = 0f;
                        for (int n = 0; n < 16; n++) mean += Of(bare, 0, x + 0.25f * (n & 3), y + 0.25f * (n >> 2)) / 16f;
                        off += Math.Abs(mean - Of(bare, 1, x, y)); looked++;
                    }

                Expect("the next coarser cells say the same", off / looked < 0.012, F(100 * off / looked, "0.00") + " cm off on the mean");
                if (hardware)
                    foreach (float own in new[] { 0f, 6f, 25f })
                    {
                        Lie(own, 0.1f, 1f);
                        _say("  with " + F(own, "0") + " cm on the planet's own snow (up to 6: what it took before):");
                        Time(device, c, frame);
                        Anew(device, c, frame);
                    }

                Expect("the card is well", device.DeviceRemovedReason.Success);
                SnowDeepLies.Release();
                SnowDeepStubs.LetGo();
            }
        }

        // The same for a frame in which it is laid anew: all of the map.
        private static void Anew(Device device, DeviceContext c, SnowFrame frame)
        {
            var took = new List<double>();
            var watch = new System.Diagnostics.Stopwatch();
            using (var from = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var to = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var clock = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                for (int n = 0; n < 60; n++)
                {
                    SnowFrame next = SnowDeepCheck.Frame(frame.Eye, 20f, 25f, 1920, 1080);
                    next.Number = frame.Number + 1; next.Laid = frame.Laid + 1; next.Planet = frame.Planet; next.Middle = frame.Middle; next.Origin = frame.Origin; next.East = frame.East; next.North = frame.North; next.Up = frame.Up; next.Camera = frame.Camera;
                    frame = next;
                    c.Begin(clock); c.End(from);
                    watch.Start();
                    SnowDeepLies.Step(device, c, frame);
                    watch.Stop();
                    c.End(to); c.End(clock);
                    QueryDataTimestampDisjoint per; long a, b;
                    while (!c.GetData(clock, out per)) { }
                    while (!c.GetData(from, out a)) { }
                    while (!c.GetData(to, out b)) { }
                    if (!per.Disjoint) took.Add((b - a) * 1000.0 / per.Frequency);
                }

            took.Sort();
            _say("  the frame laid anew, all 768 pieces: on the card " + F(took[took.Count / 2], "0.000") + " ms in the middle, worst " + F(took[took.Count - 1], "0.000") + "; on the processor " + F(watch.Elapsed.TotalMilliseconds / 60, "0.000") + " ms");
        }

        // What the card takes for a frame of 32 pieces, all of them asked for again and again.
        private static void Time(Device device, DeviceContext c, SnowFrame frame)
        {
            var took = new List<double>();
            using (var from = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var to = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var clock = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                for (int n = 0; n < 200; n++)
                {
                    SnowDeepLies.TestAll();
                    c.Begin(clock); c.End(from);
                    frame.Number = 1 + n * 8 + 1;
                    SnowDeepLies.Step(device, c, frame);
                    c.End(to); c.End(clock);
                    QueryDataTimestampDisjoint per; long a, b;
                    while (!c.GetData(clock, out per)) { }
                    while (!c.GetData(from, out a)) { }
                    while (!c.GetData(to, out b)) { }
                    if (!per.Disjoint) took.Add((b - a) * 1000.0 / per.Frequency);
                }
            took.Sort();
            _say("  on the card, 32 pieces in one frame (the most): " + F(took[took.Count / 2], "0.0000") + " ms in the middle, worst " + F(took[took.Count - 1], "0.000") + " ms, no grids near");
        }
    }

    internal static partial class SnowDeepLies
    {
        internal static void TestNow(SnowFrame frame) => typeof(SnowDeep).GetField("_now", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, frame);
        internal static void TestHand(GroundRecord.DeepTable table) => _table = table;
        internal static void TestAll() => MarkAll(Other);
    }

    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// The weather for some days over a planet's real ground (Sky.TestGround), the ground record after it with its depth, bare or as it is usual at the beginning; and what comes to lie where.
        /// `asked`: days (of 24 h), into (a folder for the tables), bare (1: begun with no snow at all), off (1: the 3D snow off), every (hours between the looks), seed.
        /// </summary>
        internal static void SnowDays(string asked, Action<string> say, Action<string, bool, string> expect)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            string F(double v, string form = "0.0") => v.ToString(form, c);
            var plan = new Planned(asked);
            double days = plan.Number("days", 4f);
            Resolved.Fresh();
            WeatherMap map = MadeUpNew();
            _now = map;
            AirModel air = map._air;
            air.Threads = (int)plan.Number("threads", 4f);
            air.Begin((ulong)plan.Number("seed", 5f), 0.0);
            air.Pace(true, 0f);
            for (int n = (int)Math.Ceiling(plan.Number("runin", 8f) * air.Crossing / air.Dt); n > 0; n--) map.Followed(1, 1);
            air.Pace(false, 0f);
            for (int n = (int)Math.Ceiling(3600.0 / air.Dt); n > 0; n--) map.Followed(1, 1);
            Conditions.Clear();
            map.ConditionsNowFor();
            PlanetFrame planets = Planets.Now;
            GroundRecord.Reset();
            bool hidden = plan.Number("hidden", 0f) > 0f;
            var store = new GroundRecord.Store { Key = planets.Sky.Key, Radius = planets.Sky.Radius };
            GroundSurvey survey = GroundSurvey.Of(store.Key);
            if (survey == null) { expect("the planet's ground is there", false, ""); return; }

            const int Cells = GroundRecord.Cells;
            var looks = new List<float[][]>();       // every so many hours: depth at the cell's own height, at its peaks (cm), warmth, cover
            var fell = new double[Cells];
            var hours = new List<double>();
            double gone = 0.0, spent = 0.0, passes = 0.0, worst = 0.0, whole = 0.0;
            int count = 0, deepSteps = 0;
            Vector3 camera = Conditions.Way(200, 40);
            bool bare = plan.Number("bare", 0f) > 0f;
            float every = plan.Number("every", 6f);
            double next = 0.0;
            for (int n = 0; gone <= days * 86400.0; n++)
            {
                double more = 0.0;
                if (n > 0) { map.Followed(1, 1); more = air.Dt; Conditions.Clear(); map.ConditionsNowFor(); }
                gone += more;
                PlanetFrame frame = Planets.Now;
                var ask = new GroundRecord.Ask { Store = store, Player = store.Player + Math.Min(more, 10.0), Planet = store.Planet + more, Camera = camera, Far = store.Radius + 600.0, LowRadius = frame.LowGround, MinRadius = Math.Min(frame.Sky.MinRadius, frame.LowGround), MaxRadius = frame.Sky.MaxRadius, Near = GroundRecord.NearMost };
                GroundRecord.Settle(ask);
                ask.Deep = plan.Number("off", 0f) <= 0f; ask.Shown = !hidden;
                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                GroundRecord.DeepTook = 0.0;
                GroundRecord.PassNow(ask);
                whole += (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                passes++;
                if (GroundRecord.DeepTook > 0.0) { spent += GroundRecord.DeepTook; worst = Math.Max(worst, GroundRecord.DeepTook); deepSteps++; }
                if (n == 0 && bare)
                {
                    foreach (float[] field in new[] { store.Snow, store.Wet, store.LooseSnow, store.Deep?.Water, store.Deep?.High, store.Deep?.Pack }) if (field != null) Array.Clear(field, 0, field.Length);
                    for (int at = 0; at < Cells; at++) store.Foot[at] = store.Line[at] = GroundRecord.Nowhere;
                    store.Squares = new GroundRecord.Square[0];
                }

                count++;
                if (gone < next) continue;
                next += every * 3600.0;
                hours.Add(gone / 3600.0);
                looks.Add(GroundRecord.TestDepths(store, survey));
            }

            say("  " + F(gone / 86400.0) + " days of weather, " + count + " steps of " + F(air.Dt, "0") + " s; a pass of the whole record " + F(whole / passes, "0.00") + " ms, of it the depth when it is moved on " + F(spent / Math.Max(deepSteps, 1), "0.00") + " ms (worst " + F(worst, "0.0") + ", in " + deepSteps + " of " + count + " passes)");
            // The table round the camera, as in the game every fourth pass.
            PlanetFrame there = Planets.Now;
            var measure = new SnowFrame { Depth = 1f };
            SnowDeep.Lay(measure, store.Key, Vector3D.Zero, (Vector3D)camera * (there.LowGround + 300.0));
            double table = 0.0, tables = 0.0;
            for (int n = 0; n < 33; n++)
            {
                SnowDeepLies.TestNow(measure);
                SnowDeepLies.TableTook = 0.0;
                var ask = new GroundRecord.Ask { Store = store, Player = store.Player + 0.5, Planet = store.Planet + 0.5, Camera = camera, Far = there.LowGround + 300.0, LowRadius = there.LowGround, MinRadius = Math.Min(there.Sky.MinRadius, there.LowGround), MaxRadius = there.Sky.MaxRadius, Near = GroundRecord.NearMost };
                GroundRecord.Settle(ask);
                ask.Deep = plan.Number("off", 0f) <= 0f; ask.Shown = !hidden;
                GroundRecord.PassNow(ask);
                if (n > 0 && SnowDeepLies.TableTook > 0.0) { table += SnowDeepLies.TableTook; tables++; }
            }

            SnowDeepLies.TestNow(null);
            table /= Math.Max(tables, 1.0);
            say("  the table round the camera " + F(table, "0.00") + " ms (" + tables + " in 32 passes), the look round it in every pass " + F(SnowDeepLies.PassTook, "0.000") + " ms with it");
            double aFrame = (spent / Math.Max(deepSteps, 1) / 8.0 + SnowDeepLies.PassTook) * 2.0 / 90.0;
            expect("in the game, a pass twice a second and the depth every eighth: under 0.05 ms a frame at 90 pictures a second, off the game's thread", aFrame < 0.05, F(aFrame, "0.0000") + " ms");

            // How deep by how cold it is, over all the land.
            float[][] last = looks[looks.Count - 1];
            string[] classes = { "under -20", "-20 to -10", "-10 to -5", "-5 to 0", "0 to 5", "over 5" };
            float[] limits = { -20f, -10f, -5f, 0f, 5f, 1e9f };
            var warm = new float[Cells];
            for (int at = 0; at < Cells; at++) { foreach (float[][] one in looks) warm[at] += one[2][at] / looks.Count; }
            for (int k = 0; k < limits.Length; k++)
            {
                var deep = new List<float>(); int cells = 0;
                for (int at = 0; at < Cells; at++) if (warm[at] < limits[k] && (k == 0 || warm[at] >= limits[k - 1])) { cells++; deep.Add(last[0][at]); }
                deep.Sort();
                if (cells > 0) say("  ground " + classes[k] + " degrees on the mean, " + cells + " cells: with snow of a shape " + F(100.0 * deep.Count(v => v > 0.5f) / cells, "0") + " %, middle " + F(deep[cells / 2]) + " cm, 1 in 10 over " + F(deep[(int)(cells * 0.9)]) + ", 1 in 100 over " + F(deep[(int)(cells * 0.99)]) + ", most " + F(deep[cells - 1]));
            }

            // What the weather has done to its surface (GroundRecord.Worked.cs), where snow lies or the ground is the planet's own snow.
            if (store.Deep != null)
            {
                using ConditionsView view = Conditions.Take();
                bool[] own = GroundRecord.TestOwnSnow(survey);
                foreach (bool ofItself in new[] { false, true })
                {
                    var worked = new List<float>(); var blows = new List<float>(); var thaws = new List<float>();
                    for (int at = 0; at < Cells; at++)
                    {
                        if (ofItself ? own == null || !own[at] : !(store.Deep.Water[at] > 1f)) continue;
                        worked.Add((float)Math.Sqrt(store.Deep.WorkE[at] * store.Deep.WorkE[at] + store.Deep.WorkN[at] * store.Deep.WorkN[at]));
                        thaws.Add(store.Deep.Thaw[at]);
                        Condition blown = view.New.Cells[at];
                        blows.Add((float)Math.Sqrt(blown.WindE * blown.WindE + blown.WindN * blown.WindN) * Sky.SurfaceShare(0f));
                    }

                    if (worked.Count == 0) { say("  no " + (ofItself ? "ground that is the planet's own snow" : "snow on record")); continue; }
                    string Parts(List<float> of, string form) { of.Sort(); return string.Join(" / ", new[] { 0.1, 0.25, 0.5, 0.75, 0.9, 0.99 }.Select(part => F(of[(int)(part * (of.Count - 1))], form))); }
                    say("  " + (ofItself ? "the planet's own snow, " : "snow on record, ") + worked.Count + " cells, 10 / 25 / 50 / 75 / 90 / 99 in 100 of them under: worked by the wind " + Parts(worked, "0.00") + "; thawed " + Parts(thaws, "0.00") + "; the wind near the ground at the end " + Parts(blows, "0.0") + " m/s");
                }
            }

            // The places: where most came down in a day, the deepest mountain, the one a thaw took most from, an ordinary one at the edge of the frost.
            int day = Math.Min((int)Math.Round(24.0 / every), looks.Count - 1);
            int Best(Func<int, float> of) { int best = 0; float most = float.MinValue; for (int at = GroundRecord.Wide * 6; at < Cells - GroundRecord.Wide * 6; at++) { float v = of(at); if (v > most) { most = v; best = at; } } return best; }
            var places = new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>("most new snow in one day", Best(at => { float most = 0f; for (int n = day; n < looks.Count; n++) most = Math.Max(most, looks[n][0][at] - looks[n - day][0][at]); return most; })),
                new KeyValuePair<string, int>("the deepest at its peaks", Best(at => last[1][at])),
                new KeyValuePair<string, int>("lost most in a day", Best(at => { float most = 0f; for (int n = day; n < looks.Count; n++) if (looks[n][2][at] > 0f) most = Math.Max(most, looks[n - day][0][at] - looks[n][0][at]); return most; })),
                new KeyValuePair<string, int>("the coldest", Best(at => -warm[at])),
                new KeyValuePair<string, int>("came and went", Best(at => { float up = 0f, down = 0f, most = 0f; foreach (float[][] one in looks) { most = Math.Max(most, one[0][at]); up = most; down = Math.Max(down, most - one[0][at]); } return Math.Min(up - looks[0][0][at], down); })),
            };
            foreach (KeyValuePair<string, int> one in places)
            {
                int at = one.Value;
                double lat = 90.0 - (at / GroundRecord.Wide + 0.5) * 180.0 / GroundRecord.Tall;
                var line = new StringBuilder("  " + one.Key + " (latitude " + F(lat, "0") + ", " + F(survey.Height[at], "0") + " m, peaks " + F(survey.Height[at] + survey.Relief[at], "0") + " m): ");
                int skip = Math.Max(1, looks.Count / 16);
                for (int n = 0; n < looks.Count; n += skip) line.Append(F(hours[n], "0")).Append("h ").Append(F(looks[n][0][at])).Append('/').Append(F(looks[n][1][at])).Append(" cm ").Append(F(looks[n][2][at], "0")).Append(" C; ");
                say(line.ToString());
            }

            // The new snow of a day where it snowed for most of it.
            string into = plan.Word("into");
            if (into.Length > 0)
                using (var file = File.CreateText(Path.Combine(into, "snow-days.csv")))
                {
                    file.WriteLine("place,hour,ground_cm,peaks_cm,degrees,cover");
                    foreach (KeyValuePair<string, int> one in places)
                        for (int n = 0; n < looks.Count; n++)
                            file.WriteLine(one.Key + "," + F(hours[n], "0.0") + "," + F(looks[n][0][one.Value], "0.00") + "," + F(looks[n][1][one.Value], "0.00") + "," + F(looks[n][2][one.Value], "0.00") + "," + F(looks[n][3][one.Value], "0.000"));
                }

            byte[] kept = GroundRecord.Pack(store, store.Player, store.Planet);
            double Packed() { var took = new List<double>(); for (int n = 0; n < 9; n++) { long began = System.Diagnostics.Stopwatch.GetTimestamp(); GroundRecord.Pack(store, store.Player, store.Planet); took.Add((System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency); } took.Sort(); return took[4]; }
            double packs = Packed();
            GroundRecord.Store again = GroundRecord.Unpack(kept, store.Player, store.Planet, out string why);
            byte[] twice = again != null ? GroundRecord.Pack(again, again.Player, again.Planet) : null;
            using (var sums = System.Security.Cryptography.SHA256.Create())
                say("  the whole record with the depth: " + BitConverter.ToString(sums.ComputeHash(kept), 0, 8) + (hidden ? " (the 3D snow switched off all the time)" : " (the 3D snow switched on all the time)"));
            store.Deep = null;
            foreach (GroundRecord.Square one in store.Squares) one.Deep = null;
            byte[] without = GroundRecord.Pack(store, store.Player, store.Planet);
            expect("saved and taken up again it is the same to the last bit", twice != null && kept.SequenceEqual(twice), why ?? "");
            say("  written out when the world is saved, on the game's thread: " + F(packs, "0.0") + " ms with the depth, " + F(Packed(), "0.0") + " without");
            say("  in the world's file, pressed: " + F(Pressed(kept) / 1024.0, "0") + " KB with the depth, " + F(Pressed(without) / 1024.0, "0") + " without");
            using (var sums = System.Security.Cryptography.SHA256.Create())
                say("  the cover, which the paint goes by, and all else but the depth: " + BitConverter.ToString(sums.ComputeHash(without), 0, 8) + " (the same with off=1, the 3D snow off)");
            GroundRecord.Store old = GroundRecord.Unpack(without, 0.0, 0.0, out _);
            expect("a world kept without a depth is taken up", old != null && old.Deep == null, "");
            GroundRecord.Reset();
        }

        private static long Pressed(byte[] of)
        {
            using (var to = new MemoryStream())
            {
                using (var press = new System.IO.Compression.DeflateStream(to, System.IO.Compression.CompressionLevel.Fastest, true)) press.Write(of, 0, of.Length);
                return to.Length;
            }
        }

        private void ConditionsNowFor() => ConditionsNow();
    }

    internal static partial class GroundRecord
    {
        // Of each of the planet's cells: centimetres to be seen at its own height and at its peaks, degrees, cover.
        internal static float[][] TestDepths(Store store, GroundSurvey survey)
        {
            var told = new[] { new float[Cells], new float[Cells], new float[Cells], new float[Cells] };
            Looks looks = _looks;
            for (int at = 0; at < Cells && store.Deep != null; at++)
            {
                float edge = Edge * looks.Degree, peaks = PeaksOf(looks.Height[at], survey.Relief[at], looks.Degree);
                told[0][at] = 100f * Seen(DepthAt(store.Deep.Water[at], store.Deep.High[at], store.Deep.Pack[at], store.Line[at], looks.Height[at], peaks, looks.Height[at]), SnowAt(store.Snow[at], store.Foot[at], store.Line[at], looks.Height[at], edge));
                told[1][at] = 100f * Seen(DepthAt(store.Deep.Water[at], store.Deep.High[at], store.Deep.Pack[at], store.Line[at], looks.Height[at], peaks, peaks), SnowAt(store.Snow[at], store.Foot[at], store.Line[at], peaks, edge));
                told[2][at] = looks.Warmth[at];
                told[3][at] = store.Snow[at];
            }

            return told;
        }
    }
}

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        /// <summary>A roof of twenty metres by twenty over a place of the 3D snow's frame, for its check: handed to the card as the shared shadow. `stands`: for how long it has stood there, 0 to 1.</summary>
        internal static void SnowRoof(Device device, DeviceContext context, SnowFrame frame, Vector3 at, float stands)
        {
            var world = MatrixD.CreateWorld(frame.Out(at), (Vector3D)frame.North, (Vector3D)frame.Up);
            var dims = new Vector3I(8, 2, 8);
            var roof = new Made { Name = "roof", World = world, Size = 2.5, Min = new Vector3I(-4, 0, -4), Dims = dims, Cells = new ulong[2 * dims.X * dims.Y * dims.Z] };
            roof.Fill(new Vector3I(0, 1, 0), new Vector3I(7, 1, 7));
            var blocks = new FallShadow.Blocks { Cells = roof.Cells, X = dims.X, Y = dims.Y, Z = dims.Z };
            FallShadow.State state = StateOf(new[] { roof }, blocks, frame.Camera, -frame.Up * 8f);
            state.Grids[0].Stands = stands;
            FallShadow.Made = state;
            FallShadow.Send(device, context, state);
        }
    }
}
