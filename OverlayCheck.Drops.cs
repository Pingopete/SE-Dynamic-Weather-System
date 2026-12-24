using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    // "Rain drop map size" of the PERFORMANCE page (PerfPage.DropMaps, DropSim.Size.cs), looked at without the game: overlay-check.ps1 -Only drop-sizes, with -Hardware on the card. (WS_DROP_SIZES=changes: going over from one size to another alone.)
    // The same drops at the same moment at every size of map: on a window from close by and from further off in heavy and in light rain, and on the visor. Pictures at 3840 x 2160 (or
    // the parts of them in which something is to be seen, a pixel for a pixel), and in numbers: how much of the glass is under water and how strongly it bends the view, by the shader's own
    // rule; what the maps take of the card's memory; its time for a step; what going over from one size to another costs, and that nothing blinks or is left behind.
    internal static unsafe partial class OverlayCheck
    {
        private const string DropSizes = "drop-sizes";
        private static Vector3? _rainEye;       // where the camera is while the drops are run; null: at the room's window

        // The built shaders are kept beside the pictures, so that the card is not held up by the compiler: run it once without -Hardware first. (How long they take to build is not asked here.)
        private static string _keepIn;

        private static string KeptAs(string stub, Built one)
        {
            if (_keepIn == null)
                return null;
            var all = new StringBuilder(stub).Append(ShaderText.Whole(one.Overlay ?? "")).Append(one.Entry).Append(one.Profile);
            foreach (SharpDX.Direct3D.ShaderMacro macro in one.Macros ?? new SharpDX.Direct3D.ShaderMacro[0])
                all.Append(' ').Append(macro.Name).Append('=').Append(macro.Definition);
            using (var sha = System.Security.Cryptography.SHA1.Create())
                return Path.Combine(_keepIn, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(all.ToString()))).Replace("-", "") + ".cso");
        }

        private static string N(double value, string form) => value.ToString(form, CultureInfo.InvariantCulture);

        private static string LookAtDropSizes(string settings, Overlay overlay, List<IDisposable> held, string folder, bool hardware)
        {
            var said = new StringBuilder();
            bool ok = true;
            Settings.Restore(settings);
            int was = WeatherState.PerfDropMaps, last = PerfPage.DropMaps.Last;
            var view = new View { Surfaces = new Target[6], Lens = 102f };        // (70 degrees up and down)
            for (int n = 0; n < 6; n++)
                view.Surfaces[n] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
            view.Depth = Keep(held, new Target(_device, Format.R32_Float));

            try
            {
                said.AppendLine("the drops are as large as " + N(WeatherState.DropSizeNow, "0.00") + " of their usual size, bend " + N(WeatherState.RainBend, "0.00") + ", " + Wide + " x " + Tall + ", " + Card());
                for (int step = 0; step <= last; step++)
                    said.AppendLine("  " + PerfPage.DropMaps.Names[step].PadRight(12) + " windows " + DropSim.SizeAt(DropSim.Resolution, step) + ", visor " + DropSim.VisorSizeAt(step) + ": " + N(DropSim.BytesAt(step) / 1048576.0, "0.0") + " MB");

                var shots = new[]
                {
                    new { Name = "window-half-a-metre", Eye = new Vector3(4.25f, 0.45f, -1.35f), At = new Vector3(3.75f, 0.42f, -1.2f), Falls = 1f },
                    new { Name = "window-half-a-metre-light-rain", Eye = new Vector3(4.25f, 0.45f, -1.35f), At = new Vector3(3.75f, 0.42f, -1.2f), Falls = 0.3f },
                    new { Name = "window-two-metres", Eye = new Vector3(5.75f, 0.6f, -1.6f), At = new Vector3(3.75f, 0.5f, -1.2f), Falls = 1f },
                    new { Name = "window-two-metres-light-rain", Eye = new Vector3(5.75f, 0.6f, -1.6f), At = new Vector3(3.75f, 0.5f, -1.2f), Falls = 0.3f },
                    new { Name = "window-six-metres", Eye = new Vector3(9.75f, 0.7f, -1.7f), At = new Vector3(3.75f, 0.6f, -1.2f), Falls = 1f },
                };
                // (WS_DROP_SIZES=changes: the going over alone, no pictures.)
                bool drawn = Environment.GetEnvironmentVariable("WS_DROP_SIZES") != "changes";
                foreach (var shot in shots)
                {
                    if (!drawn) break;
                    var test = new Case { Falls = shot.Falls, Wet = shot.Falls, LandWet = 0.5f };
                    SetWeather(test);
                    MakeRecord(test);
                    Look(view, shot.Eye, shot.At);
                    DrawScene(view);
                    _rainEye = shot.Eye;
                    var shown = new List<byte[]>();
                    var labels = new List<string>();
                    said.AppendLine().AppendLine(shot.Name + ", rain " + N(shot.Falls, "0.0") + ":");
                    int drops = -1;
                    double[] first = null;
                    for (int step = 0; step <= last; step++)
                        foreach (bool plain in step == 0 ? new[] { false } : new[] { false, true })
                        {
                            DropSim.Reset();
                            WeatherState.PerfDropMaps = step;
                            DropSim.TestPlain = plain;
                            if (!Rain(shot.Falls, 14f))
                                return said.AppendLine("The drop simulation failed: " + Faults.GlassDrops.Message).ToString();
                            if (drops < 0) drops = DropSim.DropCount;
                            ok &= drops == DropSim.DropCount;
                            byte[] picture = DrawOnly(overlay, test, view);
                            string label = PerfPage.DropMaps.Names[step] + (plain ? " (drawn as at full)" : "");
                            if (!plain)
                            {
                                shown.Add(picture);
                                labels.Add(label + ": " + DropSim.SizeAt(DropSim.Resolution, step) + " x " + DropSim.SizeAt(DropSim.Resolution, step));
                            }

                            int level = shot.Eye.X < 5.5f ? 0 : shot.Eye.X < 8f ? 1 : 2;
                            double[] water = Water(level * 3);
                            if (first == null) first = water;
                            said.Append("  " + label.PadRight(32) + DropSim.DropCount + " drops; under water, and the sum of its slopes, against full: ");
                            string[] kinds = { "all", "sitting", "running", "trails" };
                            for (int kind = 0; kind < 4; kind++)
                                said.Append(kinds[kind] + " " + N(water[kind * 2] / first[kind * 2] * 100, "0") + "% " + N(water[kind * 2 + 1] / first[kind * 2 + 1] * 100, "0") + "%  ");
                            said.AppendLine(step == 0 ? "(" + N(water[0] * 100, "0.0") + "% of the glass is under water)" : "");
                        }

                    DropSim.TestPlain = false;
                    if (folder != null)
                        Sheets(shown, labels, Path.Combine(folder, shot.Name), shot.Eye.X < 8f ? 0.78f : 0.5f, shot.Eye.X < 8f ? 0.36f : 0.5f);     // (close by: where trails run before the sky and the bright wall, not before the dark one)
                }

                if (drawn) VisorSizes(said, overlay, view, folder);
                if (!ok) said.AppendLine("NOT THE SAME DROPS AT EVERY SIZE");
                ok &= Changes(said);
                if (hardware)
                {
                    Times(said);
                    ok &= Held(said);
                }

                said.AppendLine(ok ? "DROP SIZES PASSED" : "DROP SIZES FAILED");
                return said.ToString();
            }
            finally
            {
                DropSim.TestPlain = false;
                WeatherState.PerfDropMaps = was;
                _rainEye = null;
            }
        }

        private static void Look(View view, Vector3 eye, Vector3 at)
        {
            view.Eye = eye;
            view.At = at;
            view.Camera = Vector3D.Transform((Vector3D)eye, _base);
            view.Ahead = (Vector3)Vector3D.Normalize(Vector3D.Transform((Vector3D)at, _base) - view.Camera);
            view.Right = Vector3.Normalize(Vector3.Cross(view.Ahead, Up));
            view.Above = Vector3.Cross(view.Right, view.Ahead);
            view.TanX = (float)Math.Tan(MathHelper.ToRadians(view.Lens) * 0.5);
            view.TanY = view.TanX * Tall / Wide;
        }

        // As Draw, but for the picture alone.
        private static byte[] DrawOnly(Overlay overlay, Case test, View view, bool visor = false)
        {
            Give(_frameBuffer, MakeFrameConstants(test, view));
            Give(_extraBuffer, MakeConstants(test, view));
            Over(test, view);
            for (int kind = 0; kind < 4; kind++)
            {
                if (kind == 3)
                {
                    Pass(_psLight, new[] { _lit }, At(6, _made[0].From), At(7, _made[1].From), At(8, _made[2].From));
                    _context.Draw(3, 0);
                }

                if (kind == 0 || kind == 3)
                    Pass(overlay.Parts[kind], kind == 3 ? _glass : _made);
                else
                    _context.PixelShader.Set(overlay.Parts[kind]);
                for (int n = 0; n < 6; n++)
                    _context.PixelShader.SetShaderResource(n, view.Surfaces[n].From);
                if (kind == 3)
                {
                    _context.PixelShader.SetShaderResource(18, _lit.From);
                    _context.PixelShader.SetShaderResource(21, view.Depth.From);
                }

                Reads(overlay, test);
                if (kind == 3 && visor)
                    continue;       // (no glass before the eye but the visor)
                _context.Draw(3, 0);
            }

            _context.ClearState();
            if (visor)
                Visor.DrawOver(_device, _lit.From);
            Pass(_psFinal, new[] { _shown }, At(9, _glass[0].From), At(18, _lit.From));
            _context.Draw(3, 0);
            _context.ClearState();
            return ReadShown();
        }

        // How much of a map's square is under water, and the sum of how steep that water is, by the overlay's own rule (WS_Rain): of everything, and of the sitting drops, the running
        // ones and the trails each by themselves. Asked at the same places whatever the size of the map.
        private static double[] Water(int slice, DropSim.Set of = null)
        {
            byte[] map = DropSim.ReadMapOf(slice, of);
            int side = (int)Math.Sqrt(map.Length / 4);
            float texel = (of ?? DropSim.Main).Sheets[slice / 3].Period / side;
            const int Rows = 1500;
            var sums = new double[Rows][];
            System.Threading.Tasks.Parallel.For(0, Rows, row =>
            {
                var sum = new double[8];
                var one = new float[3];
                float v = (row + 0.37f) / Rows * side;
                for (int n = 0; n < 6000; n++)
                {
                    float u = (n + 0.61f) / 6000 * side;
                    for (int channel = 0; channel < 4; channel++)
                        if (channel != 1)
                        {
                            float here = Read(map, side, u, v, channel);
                            int kind = channel == 3 ? 1 : channel == 0 ? 2 : 3;
                            float seen = channel == 2 ? Step(0.085f, 0.135f, here) : Step(0.02f, 0.07f, here);
                            if (seen <= 0f) continue;
                            float x = Read(map, side, u + 1f, v, channel) - here, y = Read(map, side, u, v + 1f, channel) - here;
                            sum[kind * 2] += seen;
                            sum[kind * 2 + 1] += seen * Math.Sqrt(x * x + y * y) / texel * 0.004;
                        }

                    float r = Read(map, side, u, v, 0), b = Read(map, side, u, v, 2), a = Read(map, side, u, v, 3), all = Math.Max(Step(0.02f, 0.07f, Math.Max(r, a)), Step(0.085f, 0.135f, b));
                    if (all <= 0f) continue;
                    float h = Math.Max(r, Math.Max(b, a));
                    float dx = Math.Max(Read(map, side, u + 1f, v, 0), Math.Max(Read(map, side, u + 1f, v, 2), Read(map, side, u + 1f, v, 3))) - h;
                    float dy = Math.Max(Read(map, side, u, v + 1f, 0), Math.Max(Read(map, side, u, v + 1f, 2), Read(map, side, u, v + 1f, 3))) - h;
                    sum[0] += all;
                    sum[1] += all * Math.Sqrt(dx * dx + dy * dy) / texel * 0.004;
                }

                sums[row] = sum;
            });
            var whole = new double[8];
            foreach (double[] sum in sums)
                for (int n = 0; n < 8; n++)
                    whole[n] += sum[n] / Rows / 6000;
            return whole;
        }

        private static float Step(float a, float b, float x)
        {
            float t = MathHelper.Clamp((x - a) / (b - a), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static float Read(byte[] map, int side, float u, float v, int channel)
        {
            u -= 0.5f;
            v -= 0.5f;
            int x = (int)Math.Floor(u), y = (int)Math.Floor(v);
            u -= x;
            v -= y;
            int x0 = (x + side) % side, x1 = (x + 1 + side) % side, y0 = (y + side) % side * side, y1 = (y + 1 + side) % side * side;
            return ((map[(x0 + y0) * 4 + channel] * (1f - u) + map[(x1 + y0) * 4 + channel] * u) * (1f - v) + (map[(x0 + y1) * 4 + channel] * (1f - u) + map[(x1 + y1) * 4 + channel] * u) * v) / 255f;
        }

        // ---- the visor ---------------------------------------------------------------------------------------------------------

        private static void VisorSizes(StringBuilder said, Overlay overlay, View view, string folder)
        {
            var test = new Case { Falls = 1f, Wet = 1f, LandWet = 0.9f };
            SetWeather(test);
            MakeRecord(test);
            Look(view, new Vector3(-12.6f, 1.9f, 10.2f), new Vector3(-1f, 0.2f, -2f));
            DrawScene(view);
            var shown = new List<byte[]>();
            var labels = new List<string>();
            double[] first = null;
            said.AppendLine().AppendLine("visor in rain:");
            int least = DropSim.VisorLast;
            DropSim.VisorLast = PerfPage.DropMaps.Last;     // (also those it is not given, to see why)
            for (int step = 0; step <= PerfPage.DropMaps.Last; step++)
            {
                DropSim.Reset();
                WeatherState.PerfDropMaps = step;
                var matrix = new Matrix(view.Right.X, view.Above.X, -view.Ahead.X, 0f, view.Right.Y, view.Above.Y, -view.Ahead.Y, 0f, view.Right.Z, view.Above.Z, -view.Ahead.Z, 0f, 0f, 0f, 0f, 1f);
                var lens = new Matrix(1f / view.TanX, 0f, 0f, 0f, 0f, 1f / view.TanY, 0f, 0f, 0f, 0f, -1f, -1f, 0f, 0f, 0f, 0f);
                DrawOnly(overlay, test, view, true);        // (puts the numbers in the feed; the visor has no water yet)
                Visor.RainFor(_device, matrix, lens, 25f, 1f, 0.8f);
                shown.Add(DrawOnly(overlay, test, view, true));
                labels.Add(PerfPage.DropMaps.Names[step] + (step > least ? " (not given)" : "") + ": " + DropSim.VisorSizeAt(step) + " x " + DropSim.VisorSizeAt(step));
                double[] water = Water(2, DropSim.Visor);
                if (first == null) first = water;
                said.AppendLine("  " + PerfPage.DropMaps.Names[step].PadRight(12) + DropSim.Visor.DropCount + " drops; under water " + N(water[0] / first[0] * 100, "0") + "%, its slopes " + N(water[1] / first[1] * 100, "0") + "% of what they are at full");
            }

            DropSim.VisorLast = least;
            if (folder != null)
                Sheets(shown, labels, Path.Combine(folder, "visor"), 0.5f, 0.5f);
        }

        // ---- going over from one size to another --------------------------------------------------------------------------------------

        private static bool Changes(StringBuilder said)
        {
            bool ok = true;
            SetWeather(new Case { Falls = 1f });
            _rainEye = new Vector3(4.25f, 0.45f, -1.35f);

            // The same rain once at full all along, and once with the maps taken down and up again on the way.
            var maps = new byte[2][];
            said.AppendLine().AppendLine("going over from one size to another (down to half; the rest is in -Only drop-rows), under water on the wall's nearest map and the sum of its slopes, against what they were before the change:");
            for (int run = 0; run < 2; run++)
            {
                DropSim.Reset();
                WeatherState.PerfDropMaps = 0;
                Rain(1f, 10f);
                if (run == 1)
                {
                    double[] start = Water(0);        // at full, before any change: what each size is judged against, not the size before it
                    foreach (int to in new[] { 1, 2, 3, 0 })
                    {
                        double[] before = Water(0);
                        int drops = DropSim.DropCount;
                        long bytes = GpuMemory.CountOwn(out _);
                        Texture2D old = DropSim.Main.Maps;
                        WeatherState.PerfDropMaps = to;
                        var watch = Stopwatch.StartNew();
                        DropSim.FitNow(DropSim.Main);
                        double took = watch.Elapsed.TotalMilliseconds;
                        double[] after = Water(0);
                        bool same = DropSim.DropCount == drops;        // (asked before it rains on: twelve steps bring new drops)
                        Rain(1f, 12.01f / 60f);
                        double[] soon = Water(0);
                        bool right = old.IsDisposed && same && DropSim.Main.Resolution == DropSim.SizeAt(DropSim.Resolution, to) && after[0] > before[0] * 0.7 && after[0] < before[0] * 1.4
                            && soon[2] > start[2] * (to == 0 ? 0.88 : 0.85) && soon[2] < start[2] * (to == 0 ? 1.12 : 1.45) && soon[3] > start[3] * (to == 0 ? 0.88 : 0.65) && soon[3] < start[3] * (to == 0 ? 1.12 : 1.15);
                        ok &= right;
                        said.AppendLine("  to " + PerfPage.DropMaps.Names[to].PadRight(12) + N(after[0] / before[0] * 100, "0") + "% " + N(after[1] / before[1] * 100, "0") + "% in the same frame; the sitting drops twelve steps later, against full at the start, " + N(soon[2] / start[2] * 100, "0") + "% " + N(soon[3] / start[3] * 100, "0") + "%; " + N(took, "0.0") + " ms of the drawing thread; ours on the card "
                            + N(bytes / 1048576.0, "0") + " MB before, " + N(GpuMemory.CountOwn(out _) / 1048576.0, "0") + " after" + (right ? "" : "  FAILED"));
                    }
                }

                else
                    for (int n = 0; n < 4; n++) Rain(1f, 12.01f / 60f);

                // (All that was in a map is gone in twelve seconds, the longest that anything takes to fade.)
                Rain(1f, 14f);
                maps[run] = DropSim.ReadMap(0);
            }

            int differ = 0;
            for (int n = 0; n < maps[0].Length; n++)
                differ += maps[0][n] != maps[1][n] ? 1 : 0;
            ok &= differ == 0;
            said.AppendLine("  fourteen seconds after it is back at full the map is " + (differ == 0 ? "the same, byte for byte, as one that never changed" : differ + " BYTES OFF one that never changed"));

            // The size of the drops dragged across with a rest of 10 frames at each step: laid out at each rest, told to the log once, when it has stood still for a second.
            float nearWas = WeatherState.RainDropNear;
            int toldWas = DropSim.SizesTold, laid = 0;
            float coarser = DropSim.Main.Sheets[0].Coarser;
            for (int n = 1; n <= 6; n++)
            {
                WeatherState.RainDropNear = nearWas * (1f + 0.1f * n);
                for (int k = 0; k < 10; k++) DropSim.Fit(_device);
                if (DropSim.Main.Sheets[0].Coarser != coarser) laid++;
                coarser = DropSim.Main.Sheets[0].Coarser;
            }

            int whileMoved = DropSim.SizesTold - toldWas;
            for (int k = 0; k < 12; k++) { System.Threading.Thread.Sleep(100); DropSim.Fit(_device); }
            int then = DropSim.SizesTold - toldWas;
            ok &= laid == 6 && whileMoved == 0 && then == 1;
            said.AppendLine("  the size of drops moved six times: laid out " + laid + " times, the log told " + whileMoved + " times meanwhile and " + then + " in all " + (laid == 6 && whileMoved == 0 && then == 1 ? "" : "WRONG"));
            WeatherState.RainDropNear = nearWas;
            for (int k = 0; k < 10; k++) DropSim.Fit(_device);

            // The slider dragged across: nothing until it has stood still; a map nobody looks at is let go of.
            var set = DropSim.Main;
            WeatherState.PerfDropMaps = 2;
            for (int n = 0; n < 5; n++) DropSim.Fit(_device);
            bool waited = set.Resolution == set.Full;
            for (int n = 0; n < 8; n++) DropSim.Fit(_device);
            bool went = set.Resolution == 2048;
            DropSim.RestMain(1f);
            WeatherState.PerfDropMaps = 0;
            for (int n = 0; n < 12; n++) DropSim.Fit(_device);
            bool gone = set.Maps == null;
            Rain(1f, 0.1f);
            bool back = set.Resolution == set.Full && set.Maps != null;
            ok &= waited && went && gone && back;
            said.AppendLine("  a slider on the move is waited for: " + waited + ", and then followed: " + went + "; maps at rest are only let go of: " + gone + ", and are made as set when it rains on: " + back);
            return ok;
        }

        // ---- the card's time ----------------------------------------------------------------------------------------------------

        private static double Clock(int times, Action work)
        {
            using (var whole = new Query(_device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var before = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var after = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
            {
                _context.Begin(whole);
                _context.End(before);
                for (int n = 0; n < times; n++) work();
                _context.End(after);
                _context.End(whole);
                _context.Flush();
                QueryDataTimestampDisjoint clock;
                long from, to;
                while (!_context.GetData(whole, AsynchronousFlags.None, out clock) || !_context.GetData(before, AsynchronousFlags.None, out from) || !_context.GetData(after, AsynchronousFlags.None, out to))
                    Thread.Sleep(0);
                return clock.Disjoint ? double.NaN : (to - from) * 1000.0 / clock.Frequency / times;
            }
        }

        private static void Times(StringBuilder said)
        {
            // (Three rounds, and the quickest of them for each size: the card speeds up while it works, and others may be at work on it.)
            int steps = PerfPage.DropMaps.Last + 1;
            var taken = new double[steps, 2];
            for (int round = 0; round < 3; round++)
                for (int step = 0; step < steps; step++)
                {
                    DropSim.Reset();
                    WeatherState.PerfDropMaps = step;
                    Rain(1f, 5f);
                    var goes = new List<double>();
                    for (int n = 0; n < 101; n++)
                        goes.Add(Clock(1, () => Rain(1f, 2.001f / 60f)) / 2);       // (two steps, as the wider levels take turns)
                    goes.Sort();
                    var over = new List<double>();
                    for (int n = 0; n < 7; n++)
                    {
                        WeatherState.PerfDropMaps = step == 0 ? 1 : 0;
                        DropSim.FitNow(DropSim.Main);
                        WeatherState.PerfDropMaps = step;
                        over.Add(Clock(1, () => DropSim.FitNow(DropSim.Main)));
                    }

                    over.Sort();
                    taken[step, 0] = round == 0 ? goes[50] : Math.Min(taken[step, 0], goes[50]);
                    taken[step, 1] = round == 0 ? over[3] : Math.Min(taken[step, 1], over[3]);
                }

            said.AppendLine().AppendLine("the card's time, ms (the middle of 101 goes, the quickest of three rounds):");
            for (int step = 0; step < steps; step++)
                said.AppendLine("  " + PerfPage.DropMaps.Names[step].PadRight(12) + "the drops' step a frame " + N(taken[step, 0], "0.000") + "; going over to it, once " + N(taken[step, 1], "0.00") + (step == 0 ? " (from five sixths)" : " (from full)"));
        }

        // ---- the card's memory, as Windows counts it for this process ----------------------------------------------------------------

        private static long OnTheCard()
        {
            Clock(1, () => { });        // (the card is done with all it was given)
            Thread.Sleep(700);
            using (var device = _device.QueryInterface<SharpDX.DXGI.Device>())
            using (Adapter adapter = device.Adapter)
            using (var card = adapter.QueryInterface<Adapter3>())
                return card.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local).CurrentUsage;
        }

        // The row moved a step at a time, down and up. What is counted as saved has to be what the card really has back: the driver keeps what is let go of until it is told (DropSim.GiveBack).
        private static bool Held(StringBuilder said)
        {
            DropSim.Reset();
            WeatherState.PerfDropMaps = 0;
            Rain(1f, 1f);
            for (int n = 0; n < 60; n++) DropSim.Fit(_device);
            using (var device = _device.QueryInterface<SharpDX.DXGI.Device3>()) device.Trim();
            long full = OnTheCard(), one = 4L * DropSim.Resolution * DropSim.Resolution * 9;
            bool ok = true;
            said.AppendLine().AppendLine("the card's memory by Windows' own count for this process, the windows' maps alone, MB less than at full (as counted from their sizes):");
            foreach (int to in new[] { 1, 2, 3, 4, 5, 6, 2, 0, 3, 0 })
            {
                WeatherState.PerfDropMaps = to;
                for (int n = 0; n < 60; n++)
                {
                    Rain(1f, 1.01f / 60f);
                    DropSim.Fit(_device);
                }

                long side = DropSim.SizeAt(DropSim.Resolution, to), meant = one - 4 * side * side * 9, real = full - OnTheCard();
                bool right = Math.Abs(real - meant) < 24L << 20;
                ok &= right;
                said.AppendLine("  " + PerfPage.DropMaps.Names[to].PadRight(12) + N(real / 1048576.0, "0") + " (" + N(meant / 1048576.0, "0") + ")" + (right ? "" : "  FAILED"));
            }

            return ok;
        }

        // ---- the sheets ---------------------------------------------------------------------------------------------------------

        // Two sheets, the steps two by two on each: a part of the picture about this middle, a pixel for a pixel, and the whole of it at half its size.
        private static void Sheets(List<byte[]> shown, List<string> labels, string path, float middleX, float middleY)
        {
            var pictures = new List<Bitmap>();
            foreach (byte[] one in shown)
            {
                var picture = new Bitmap(Wide, Tall, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                System.Drawing.Imaging.BitmapData into = picture.LockBits(new System.Drawing.Rectangle(0, 0, Wide, Tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, picture.PixelFormat);
                System.Runtime.InteropServices.Marshal.Copy(one, 0, into.Scan0, one.Length);
                picture.UnlockBits(into);
                pictures.Add(picture);
            }

            int cutWide = Math.Min(1280, Wide), cutTall = Math.Min(900, Tall);
            foreach (bool cut in new[] { true, false })
            {
                int wide = cut ? cutWide : Wide / 2, tall = cut ? cutTall : Tall / 2;
                using (var sheet = new Bitmap(wide * 2 + 6, (tall + 44) * ((shown.Count + 1) / 2), System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                using (Graphics graphics = Graphics.FromImage(sheet))
                using (var font = new Font("Segoe UI", 20f))
                {
                    graphics.Clear(System.Drawing.Color.FromArgb(24, 24, 24));
                    graphics.InterpolationMode = cut ? System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor : System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    for (int n = 0; n < shown.Count; n++)
                    {
                        int x = n % 2 * (wide + 6), y = n / 2 * (tall + 44);
                        graphics.DrawString(labels[n], font, Brushes.White, x + 8, y + 2);
                        var to = new System.Drawing.Rectangle(x, y + 44, wide, tall);
                        graphics.DrawImage(pictures[n], to, cut ? new System.Drawing.Rectangle(Math.Min((int)(Wide * middleX) - wide / 2, Wide - wide), Math.Max((int)(Tall * middleY) - tall / 2, 0), wide, tall) : new System.Drawing.Rectangle(0, 0, Wide, Tall), GraphicsUnit.Pixel);
                    }

                    sheet.Save(path + (cut ? "-1to1.png" : "-whole.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            foreach (Bitmap picture in pictures) picture.Dispose();
        }
    }
}
