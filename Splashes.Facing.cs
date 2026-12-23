using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // More of the yard of Splashes.Test.cs: how the splashes show by the angle their surface is seen at, and by the controls of brightness and opacity (tools\splash-check.ps1 -What angles+facing).
    internal static unsafe partial class Sky
    {
        private static bool _yardFacade;                // whether a long high wall stands across the deck, facing the rain
        private static bool _yardNight;                 // whether sun and sky give nothing: lamps alone

        private static BoundingBox[] _yardFacaded;
        private static BoundingBox[] YardFacaded => _yardFacaded ?? (_yardFacaded = Joined(YardBlocks, new[] { new BoundingBox(new Vector3(3.125f, 0f, -15f), new Vector3(3.75f, 6.25f, 15f)) }));

        private static void YardWith(bool facade)
        {
            if (_yardFacade == facade)
                return;
            _yardFacade = facade;
            _yardBlocks = null;
            _yardOccupied = null;
            _yardPaths = null;
            _yardNet = null;
        }

        // How much of a splash ought to be left, as the shader has it (SplashFacing).
        private static double YardLeft(Vector3 normal, Vector3 from, float fade)
        {
            double flat = Math.Min(Math.Abs(Vector3.Dot(normal, from)) / from.Length(), 1.0), level = Math.Pow(Math.Max(normal.Y, 0.0), 4.0), least = 0.04 + 0.46 * level;
            return fade > 0f ? Math.Pow(least + (1.0 - least) * Math.Pow(Math.Max(1.0 - Math.Pow(flat, 4.0), 1e-4), 4.0 - 2.5 * level), fade) : 1.0;
        }

        // The light of each splash that lies by itself, on black, with each control set, against its light with no fade and brightness and opacity 1; and from frame to frame, for nothing may come or go at a stroke.
        private static void YardAngles(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            float bright = WeatherState.SplashBright, opacity = WeatherState.SplashOpacity, facing = WeatherState.SplashFacing;
            var ship = new Vector3(-6f, 0f, 0f);        // (into the rain, so that it lands on the wall)
            var moves = new[]
            {
                new { Name = "walking along a wall at 4 m/s", From = new Vector3(-1.5f, 1.75f, -14f), Go = new Vector3(0f, 0f, 4f), Turned = 90f, Turns = 0f, Down = 5f, Nods = 0f, Ship = Vector3.Zero, Facade = true },
                new { Name = "walking up to a wall at 4 m/s", From = new Vector3(-6f, 1.75f, -8f), Go = new Vector3(4f, 0f, 0f), Turned = 70f, Turns = 0f, Down = 5f, Nods = 0f, Ship = Vector3.Zero, Facade = true },
                new { Name = "turning before a wall, 180 degrees a second", From = new Vector3(-1.5f, 1.75f, -8f), Go = Vector3.Zero, Turned = 20f, Turns = 180f, Down = 5f, Nods = 0f, Ship = Vector3.Zero, Facade = true },
                new { Name = "looking down at one's feet, 120 degrees a second", From = new Vector3(-7f, 1.75f, -9f), Go = Vector3.Zero, Turned = 0f, Turns = 0f, Down = 5f, Nods = 120f, Ship = Vector3.Zero, Facade = false },
                new { Name = "before the slope", From = new Vector3(3.5f, 1.9f, 4f), Go = new Vector3(1f, 1f, 0f), Turned = 90f, Turns = 0f, Down = 15f, Nods = 0f, Ship = Vector3.Zero, Facade = false },
                new { Name = "along a window from outside", From = new Vector3(1.6f, 1.7f, -7f), Go = new Vector3(0f, 0f, 4f), Turned = 90f, Turns = 0f, Down = 0f, Nods = 0f, Ship = Vector3.Zero, Facade = false },
                new { Name = "along a window from inside", From = new Vector3(5.4f, 1.7f, -6.8f), Go = new Vector3(0f, 0f, 3f), Turned = -90f, Turns = 0f, Down = 0f, Nods = 0f, Ship = Vector3.Zero, Facade = false },
                new { Name = "on a ship going at 6 m/s, before a wall", From = new Vector3(-1f, 1.75f, -8f), Go = Vector3.Zero, Turned = 80f, Turns = 0f, Down = 10f, Nods = 0f, Ship = ship, Facade = true },
            };
            try
            {
                using (var into = new YardPicture(device, 1920, 1080))
                {
                    RainDrops.Wanted few = want;
                    few.Many = Math.Min(want.Many, 0.35f);
                    foreach (var move in moves)
                    {
                        YardWith(move.Facade);
                        few.Many = Math.Min(want.Many, move.Name.Contains("window") ? 1f : 0.35f);
                        _yardNet = null;
                        var then = new Dictionary<long, double>();
                        var byAngle = new double[6, 3];
                        double worst = 0.0, sum = 0.0, step = 0.0, twice = 0.0, half = 0.0;
                        int looked = 0, steps = 0, off = 0;
                        for (int n = 0; n < (move.Name.Contains("window") ? 72 : 36); n++)
                        {
                            float t = n * dt;
                            YardMoment now = YardFrom(move.From + move.Go * t, move.Turned + move.Turns * t, move.Down + move.Nods * t);
                            if (move.Ship != Vector3.Zero)
                                now = new YardMoment { Eye = now.Eye + move.Ship * t, Ahead = now.Ahead, Right = now.Right, Up = now.Up, Went = move.Ship * t, Speed = move.Ship, Camera = now.Camera + (Vector3D)YardWorld(move.Ship * t) };
                            YardSee(context, into, now, want.Lens, false);
                            Func<float, float, float, float, float[]> drawn = (seconds, b, o, f) =>
                            {
                                WeatherState.SplashBright = b; WeatherState.SplashOpacity = o; WeatherState.SplashFacing = f;
                                context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f));
                                YardFrame(device, context, into, now, few, falls, seconds, false, true, null);
                                return YardRead(device, context, into);
                            };
                            float[] whole = drawn(dt, 1f, 1f, 0f);
                            if (n < 10)
                                continue;
                            // (No time goes by between these: the very same splashes.)
                            List<Landed> all = YardLanded(device, context, now, dt, true);
                            float[] faded = drawn(0f, 1f, 1f, 1f), brighter = drawn(0f, 2f, 1f, 0f), thinner = drawn(0f, 1f, 0.5f, 0f);
                            var seen = new List<Vector4>();
                            foreach (Landed one in all)
                            {
                                Vector3 from = one.At + (one.Rides ? now.Went : Vector3.Zero) - now.Eye;
                                float z = Vector3.Dot(from, now.Ahead);
                                seen.Add(z < 0.3f ? new Vector4(-1e6f, -1e6f, 1f, 0f) : new Vector4((0.5f + 0.5f * Vector3.Dot(from, now.Right) / z / want.Lens.X) * into.Wide, (0.5f - 0.5f * Vector3.Dot(from, now.Up) / z / want.Lens.Y) * into.Tall, z, 0f));
                            }

                            var here = new Dictionary<long, double>();
                            for (int k = 0; k < seen.Count; k++)
                            {
                                Vector4 one = seen[k];
                                float wide = 0.13f / one.Z / want.Lens.Y * 0.5f * into.Tall;
                                if (one.Z > 14f || one.X < wide || one.Y < wide || one.X > into.Wide - wide || one.Y > into.Tall - wide) continue;
                                bool alone = true;
                                for (int j = 0; j < seen.Count && alone; j++)
                                    alone = j == k || Math.Abs(seen[j].X - one.X) > 2.2f * wide || Math.Abs(seen[j].Y - one.Y) > 2.2f * wide;
                                if (!alone) continue;
                                double a = 0.0, b = 0.0, c = 0.0, d = 0.0, bShould = 0.0, dShould = 0.0;
                                Vector3 way = all[k].At + (all[k].Rides ? now.Went : Vector3.Zero) - now.Eye;
                                double leaves = YardLeft(all[k].Normal, way, 1f);
                                for (int y = (int)(one.Y - wide); y <= (int)(one.Y + wide); y++)
                                    for (int x = (int)(one.X - wide); x <= (int)(one.X + wide); x++)
                                        if (x >= 0 && y >= 0 && x < into.Wide && y < into.Tall)
                                        {
                                            int p = (x + y * into.Wide) * 3;
                                            a += whole[p]; b += faded[p]; c += brighter[p]; d += thinner[p];
                                            // (Pixel by pixel, for the shader leaves out every one that shows by less than 0.004.)
                                            double shows = whole[p] / Math.Max(all[k].Red, 1e-6f);
                                            bShould += shows * leaves >= 0.004 ? whole[p] * leaves : 0.0;
                                            dShould += shows * 0.5 >= 0.004 ? whole[p] * 0.5 : 0.0;
                                        }

                                // (Those of a mere few pixels, or nearly over, are nothing but the threshold under which a pixel is left out.)
                                if (a < 20.0 * all[k].Red * all[k].Shows) continue;
                                double left = b / a, should = bShould / a, wrong = Math.Abs(left - should);
                                looked++;
                                sum += wrong;
                                worst = Math.Max(worst, wrong);
                                off += wrong > 0.03 ? 1 : 0;
                                twice = Math.Max(twice, Math.Abs(c / a - 2.0));
                                half = Math.Max(half, Math.Abs(d - dShould) / a);
                                int which = Math.Min((int)(Math.Asin(Math.Min(Math.Abs(Vector3.Dot(all[k].Normal, way)) / way.Length(), 1f)) * 180.0 / Math.PI / 15.0), 5);
                                byAngle[which, 0]++;
                                byAngle[which, 1] += left;
                                here[all[k].Key] = left;
                                if (then.TryGetValue(all[k].Key, out double before))
                                {
                                    step = Math.Max(step, Math.Abs(before - left));
                                    steps++;
                                }
                            }

                            then = here;
                        }

                        var said = new System.Text.StringBuilder();
                        for (int k = 0; k < 6; k++)
                            if (byAngle[k, 0] > 0)
                                said.AppendFormat(CultureInfo.InvariantCulture, " {0}-{1}: {2:P0} ({3})", 90 - k * 15 - 15, 90 - k * 15, byAngle[k, 1] / byAngle[k, 0], byAngle[k, 0]);
                        YardJudge(looked > 40 && off <= looked / 50 && step < 0.1 && twice < 0.05 && half < 0.03, "{0}: {1} looked at; left of them by the degrees from straight on:{2}; off what it should be by {3:0.000} on the mean, {4:0.000} at the most, {5} by more than 0.03; from frame to frame {6:0.000} at the most ({7}); brightness 2 is off twice the light by {8:0.000} at the most, opacity 0.5 off half of it by {9:0.000}",
                            move.Name, looked, said, sum / Math.Max(looked, 1), worst, off, step, steps, twice, half);
                    }

                    // Opacity 0: nothing is run, and the picture is what it was, to the bit.
                    WeatherState.SplashBright = 1f; WeatherState.SplashFacing = 1f; WeatherState.SplashOpacity = 0f;
                    YardMoment stands = YardFrom(new Vector3(-7f, 1.75f, -9f), 90f, 10f);
                    YardSee(context, into, stands, want.Lens, false);
                    YardPaint(context, into, 0.1f, new Vector3(0.1f));
                    float[] first = YardRead(device, context, into);
                    int runs = _splashRuns, other = 0;
                    YardFrame(device, context, into, stands, few, falls, dt, false, true, null);
                    float[] second = YardRead(device, context, into);
                    for (int n = 0; n < first.Length; n++) other += first[n] != second[n] ? 1 : 0;
                    YardJudge(other == 0 && _splashRuns == runs, "Splash opacity at 0: nothing is run, {0} values of the picture differ", other);
                }
            }
            finally
            {
                WeatherState.SplashBright = bright; WeatherState.SplashOpacity = opacity; WeatherState.SplashFacing = facing;
                YardWith(false);
            }
        }

        public static string TestSplashOld = "";        // another text of Splashes.hlsl, whole

        // The very same splashes by another text of the shader and by this build's, with the controls so that nothing is changed (no fade, brightness and opacity 1): value by value of the picture.
        private static void YardSame(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            float bright = WeatherState.SplashBright, opacity = WeatherState.SplashOpacity, facing = WeatherState.SplashFacing;
            WeatherState.SplashBright = WeatherState.SplashOpacity = 1f;
            WeatherState.SplashFacing = 0f;
            var views = new[]
            {
                new { Name = "the deck and a wall", At = YardFrom(new Vector3(-7f, 1.9f, -9f), 90f, 6f), Facade = true, Lamp = false },
                new { Name = "the same by a lamp", At = YardFrom(new Vector3(-7f, 1.9f, -9f), 90f, 6f), Facade = true, Lamp = true },
                new { Name = "straight down", At = YardFrom(new Vector3(-7f, 1.75f, -9f), 90f, 85f), Facade = true, Lamp = false },
                new { Name = "a window from outside", At = YardFrom(new Vector3(1.4f, 1.7f, -5f), 90f, 0f), Facade = false, Lamp = false },
                new { Name = "a window from inside", At = YardFrom(new Vector3(5.4f, 1.7f, -5f), -90f, 0f), Facade = false, Lamp = false },
                new { Name = "the slope", At = YardFrom(new Vector3(3.5f, 1.9f, 4f), 90f, 12f), Facade = false, Lamp = false },
            };
            try
            {
                using (var into = new YardPicture(device, 1920, 1080))
                    foreach (var view in views)
                    {
                        YardWith(view.Facade);
                        _yardNet = null;
                        _yardLampAt = view.Lamp ? (Vector3?)new Vector3(-2.5f, 2.6f, -9f) : null;
                        YardSee(context, into, view.At, want.Lens, false);
                        for (int n = 0; n < 18; n++)
                            YardFrame(device, context, into, view.At, want, falls, 1f / 60f, false, false, null);
                        Func<float[]> drawn = () =>
                        {
                            YardPaint(context, into, 0.1f, new Vector3(0.1f));
                            YardFrame(device, context, into, view.At, want, falls, 0f, false, true, null);
                            return YardRead(device, context, into);
                        };
                        float[] now = drawn();
                        Splashes.DrawnBy(device, Text, TestSplashOld);
                        float[] then = drawn();
                        Splashes.DrawnBy(device, Text, null);
                        WeatherState.SplashFacing = 1f;
                        float[] faded = drawn();
                        WeatherState.SplashFacing = 0f;
                        YardPaint(context, into, 0.1f, new Vector3(0.1f));
                        float[] bare = YardRead(device, context, into);
                        int other = 0, painted = 0, fades = 0;
                        for (int n = 0; n < now.Length; n++)
                        {
                            other += now[n] != then[n] ? 1 : 0;
                            painted += now[n] != bare[n] ? 1 : 0;
                            fades += now[n] != faded[n] ? 1 : 0;
                        }

                        YardJudge(other == 0 && painted > 1000 && fades > 100, "{0}: {1} values of the picture hold splashes; by the other text of the shader {2} of them differ (with the fade at 1, {3})", view.Name, painted, other, fades);
                    }
            }
            finally
            {
                WeatherState.SplashBright = bright; WeatherState.SplashOpacity = opacity; WeatherState.SplashFacing = facing;
                _yardLampAt = null;
                YardWith(false);
            }
        }

        // The very same splashes, drawn at several settings: a deck with a wall behind it as the owner saw it on 22 December, one's own feet, a slope, windows, and a lamp at night.
        private static void YardFacing(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            var lens = new Vector2(1.245f, 0.7f);
            var lamp = new Vector3(-2.5f, 2.6f, -9f);
            var views = new[]
            {
                new { Name = "deck-and-wall", At = YardFrom(new Vector3(-7f, 1.9f, -9f), 90f, 6f), Facade = true, Lamp = (Vector3?)null, All = true },
                new { Name = "wall-close", At = YardFrom(new Vector3(-0.5f, 1.75f, -9f), 90f, 0f), Facade = true, Lamp = (Vector3?)null, All = false },
                new { Name = "feet-50-down", At = YardFrom(new Vector3(-7f, 1.75f, -9f), 90f, 50f), Facade = true, Lamp = (Vector3?)null, All = false },
                new { Name = "feet-straight-down", At = YardFrom(new Vector3(-7f, 1.75f, -9f), 90f, 85f), Facade = true, Lamp = (Vector3?)null, All = false },
                new { Name = "slope", At = YardFrom(new Vector3(3.5f, 1.9f, 4f), 90f, 12f), Facade = false, Lamp = (Vector3?)null, All = false },
                new { Name = "slope-straight-on", At = YardFrom(new Vector3(7f, 3.6f, 4.4f), 90f, 63f), Facade = false, Lamp = (Vector3?)null, All = false },
                new { Name = "window-outside", At = YardFrom(new Vector3(1.4f, 1.7f, -5f), 90f, 0f), Facade = false, Lamp = (Vector3?)null, All = false },
                new { Name = "window-inside", At = YardFrom(new Vector3(6.2f, 1.7f, -5f), -90f, 0f), Facade = false, Lamp = (Vector3?)null, All = false },
                new { Name = "window-roof", At = YardFrom(new Vector3(6.25f, 1.7f, -6.3f), 0f, -55f), Facade = false, Lamp = (Vector3?)null, All = false },
                new { Name = "lamp-at-night", At = YardFrom(new Vector3(-7f, 1.9f, -9f), 90f, 6f), Facade = true, Lamp = (Vector3?)lamp, All = true },
            };
            var sets = new List<Vector4>();         // brightness, opacity, fade, and 1 where every view has it
            foreach (float fade in new[] { 0f, 0.5f, 1f, 2f }) sets.Add(new Vector4(1f, 1f, fade, 1f));
            foreach (float b in new[] { 0.5f, 2f, 4f }) sets.Add(new Vector4(b, 1f, 1f, 0f));
            foreach (float o in new[] { 0.3f, 0.6f }) sets.Add(new Vector4(1f, o, 1f, 0f));
            string[] only = TestSplashOnly.Length > 0 ? TestSplashOnly.Split('+') : null;
            float bright = WeatherState.SplashBright, opacity = WeatherState.SplashOpacity, facing = WeatherState.SplashFacing;
            want.Lens = lens;
            int wide = (int)Math.Max(TestSplashWide, 640f);
            try
            {
                using (var into = new YardPicture(device, wide, wide * 9 / 16))
                    foreach (var view in views)
                    {
                        if (only != null && Array.IndexOf(only, view.Name) < 0)
                            continue;
                        YardWith(view.Facade);
                        _yardNet = null;
                        _yardLampAt = view.Lamp;
                        _yardNight = view.Lamp != null;
                        YardRain(device, context, use, 1f);
                        YardSee(context, into, view.At, lens, false);
                        for (int n = 0; n < 18; n++)
                            YardFrame(device, context, into, view.At, want, falls, dt, false, false, null);
                        List<Landed> landed = YardLanded(device, context, view.At, dt, true);
                        float white = YardWhite(landed), most = 0f;
                        foreach (Landed one in landed) most = Math.Max(most, one.Red);
                        YardSay("  {0}: {1} live; the light of the middle one {2:0.00000}, of the brightest {3:0.00000}", view.Name, landed.Count, white, most);
                        foreach (Vector4 set in sets)
                        {
                            if (!view.All && set.W < 0.5f)
                                continue;
                            WeatherState.SplashBright = set.X; WeatherState.SplashOpacity = set.Y; WeatherState.SplashFacing = set.Z;
                            YardPaint(context, into, white * (_yardNight ? 0.5f : 1f), _yardNight ? Vector3.Zero : new Vector3(0.55f, 0.6f, 0.68f) * white);
                            YardFrame(device, context, into, view.At, want, falls, 0f, true, true, null);
                            string name = string.Format(CultureInfo.InvariantCulture, "facing-{0}-b{1:0.0}-o{2:0.0}-f{3:0.0}{4}.png", view.Name, set.X, set.Y, set.Z, TestSplashTag);
                            YardSave(YardRead(device, context, into), into.Wide, into.Tall, TestSplashShown > 0f ? TestSplashShown : 1f / Math.Max(white, 1e-6f), Path.Combine(TestSplashOut, name));
                        }
                    }
            }
            finally
            {
                WeatherState.SplashBright = bright; WeatherState.SplashOpacity = opacity; WeatherState.SplashFacing = facing;
                _yardLampAt = null;
                _yardNight = false;
                YardWith(false);
            }
        }
    }
}
