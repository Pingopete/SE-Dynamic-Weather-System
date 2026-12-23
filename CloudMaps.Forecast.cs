using System;
using System.Collections.Generic;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;

namespace WeatherSurfaces
{
    // What the maps say of the frame to come (CloudMaps.TakeLoad), which the light from all round gives way to: only work that will be done.
    internal static unsafe partial class CloudMaps
    {
        // Whether the domes of a square would have to be drawn if its turn came with the next frame. Not while the dome cache holds them as they would then be drawn: that is
        // while the weather's clock stands and the square stays where it lies. The test is the one Draw makes when the turn comes, on the square as Place would then have it.
        // (A turn with its domes kept costs a fifth of a millisecond, and nothing need make room for it.)
        private static bool DomesDue(int level, Vector3 foot, float half, ConditionsView view, float since, Vector2 fade, double before)
        {
            Square wanted = Squares[level];
            if (!wanted.Good || _clock != before)
                return true;
            Place(ref wanted, foot, half * (1 << level), view, false);
            wanted.Drawn = _clock;
            wanted.Top = Math.Max((_shown.Tops[level] + _shown.TopsGrow[level] * since) * 1.04f + _outward + 40f * Big, 0.12f * view.Depth);
            return !DomesDrawn[level].Matches(wanted, view, half, since, fade);
        }

        // Offline only (tools\falls-check.ps1 -Parts forecast). A heavy frame is announced when, and only when, the domes of one of the two fine squares are drawn in it:
        // with the weather's clock standing (every dome kept), with it running, and after the camera has jumped while it stands.
        internal static string CheckForecast(Device device, DeviceContext context, Vector3 foot, SamplerState[] samplers)
        {
            Release();
            float low = Planets.Now.LowGround;
            double clock = Sky.TestSceneClock;
            Vector3 east = Conditions.East(foot);
            var depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            using (var noDepth = new DepthStencilState(device, depth))
            {
                var stamps = new DomeStamp[Levels];
                // One frame. Says which squares had their domes drawn in it (a bit each), and what was announced for the frame after it.
                uint Frame(float offset, double time, double rate, bool all, out Load said, out int turn)
                {
                    Conditions.HoldClock(clock + time, rate);
                    context.OutputMerger.SetDepthStencilState(noDepth);
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    for (int i = 0; i < samplers.Length; ++i)
                        context.PixelShader.SetSampler(i, samplers[i]);
                    Array.Copy(DomesDrawn, stamps, Levels);
                    if (!Run(device, context, Vector3.Normalize(foot + east * (offset / low)), low + 100, null, 1f, 0.02f, Sky.PuffBlock(), all))
                        throw new Exception("Maps not ready");
                    if (context.TypeInfo == DeviceContextType.Deferred)
                        using (CommandList commands = context.FinishCommandList(false))
                            device.ImmediateContext.ExecuteCommandList(commands, true);
                    said = TakeLoad();
                    turn = _turn;
                    uint drawn = 0u;
                    for (int level = 0; level < Levels; level++)
                        if (!DomesDrawn[level].Equals(stamps[level]))
                            drawn |= 1u << level;
                    return drawn;
                }

                var lines = new List<string>();
                int faults = 0;
                // `frames` frames, the clock going on by `step` seconds in each: every heavy frame announced, and none announced that is not.
                void Stretch(string what, float offset, double from, double step, int frames, bool none)
                {
                    Load said = Load.Normal;
                    int heavy = 0, missed = 0, idle = 0, drawn = 0;
                    string trail = "";
                    for (int n = 0; n < frames; n++)
                    {
                        Load before = said;
                        uint draws = Frame(offset, from + step * n, step > 0.0 ? 1.0 : 0.0, false, out said, out int turn);
                        bool fine = (draws & 3u) != 0u, told = before != Load.Normal;
                        // (The first frame of a stretch was announced before the stretch began.)
                        if (n > 0)
                        {
                            heavy += told ? 1 : 0;
                            missed += fine && !told ? 1 : 0;
                            idle += told && !fine ? 1 : 0;
                            drawn += fine ? 1 : 0;
                        }

                        trail += " " + turn + (fine ? "D" : "-") + (said == Load.Normal ? "" : "!");
                    }

                    bool good = missed == 0 && idle == 0 && (none ? heavy == 0 && drawn == 0 : drawn >= frames / 8);
                    faults += good ? 0 : 1;
                    lines.Add((good ? "  ok     " : "  FAULT  ") + what + ": of " + (frames - 1) + " frames " + drawn + " drew domes of a fine square, " + heavy + " were announced as heavy; "
                        + idle + " announced with no such domes drawn, " + missed + " drawn unannounced");
                    lines.Add("         (turn, D: fine domes drawn in it, !: the next frame announced as heavy)" + trail);
                }

                Frame(0f, 0.5, 0.0, true, out _, out _);
                int domes = _shown.DomeCount;
                Stretch("the weather's clock standing, the camera too (" + domes + " domes)", 0f, 0.5, 0.0, 25, true);
                Stretch("the clock running, 12.5 ms a frame", 0f, 0.5125, 0.0125, 25, false);
                Frame(0f, 0.9, 0.0, true, out _, out _);
                Stretch("the clock standing again", 0f, 0.9, 0.0, 17, true);
                Frame(1000f, 0.9, 0.0, false, out _, out _);
                Stretch("the clock standing, after the camera has jumped a kilometre", 1000f, 0.9, 0.0, 9, false);
                Stretch("and standing there", 1000f, 0.9, 0.0, 17, true);
                // (The innermost square is drawn again by its weather's age, on whichever even turn it has come to: at 30 ms a frame on turns 6, 4 and 0 by turns, at 50 ms
                // on 4 and 0, each with its first half a frame ahead; and over 0.1 s a frame on every even turn, in one piece.)
                Frame(1000f, 1.0, 0.0, true, out _, out _);
                Stretch("the clock running, 30 ms a frame", 1000f, 1.03, 0.03, 33, false);
                Frame(1000f, 2.1, 0.0, true, out _, out _);
                Stretch("the clock running, 50 ms a frame", 1000f, 2.15, 0.05, 25, false);
                Frame(1000f, 3.5, 0.0, true, out _, out _);
                Stretch("the clock running, 110 ms a frame", 1000f, 3.61, 0.11, 17, false);
                // (The frame test's rest of the maps, FrameTest.Maps: nothing is drawn, so nothing is announced; and they are drawn and announced again after it.)
                Frame(1000f, 5.5, 0.0, true, out _, out _);
                FrameTest.Set(FrameTest.Maps);
                try
                {
                    Stretch("the clock running, 30 ms a frame, the maps resting for the frame test", 1000f, 5.53, 0.03, 25, true);
                }
                finally
                {
                    FrameTest.Clear();
                }

                Stretch("and after the rest", 1000f, 6.28, 0.03, 25, false);
                if (faults != 0)
                    lines.Add("  FAULT  the frame to come is not announced as it turns out");
                return string.Join("\n", lines);
            }
        }
    }

    internal static unsafe partial class Sky
    {
        // Offline only. tools\falls-check.ps1 -Parts forecast
        internal static string CheckForecast(Vector3 foot)
        {
            using (var device = new Device(Sky.TestHardware > 0.5f ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            using (var context = new DeviceContext(device))
            using (var round = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Clamp))
            using (var exact = Sampler(device, Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
            using (var tile = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Wrap))
            using (var smooth = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
            {
                try
                {
                    return CloudMaps.CheckForecast(device, context, foot, new[] { round, exact, tile, smooth });
                }
                finally
                {
                    CloudMaps.Release();
                    ConditionsCard.Release();
                    CloudCells.Clear();
                }
            }
        }
    }
}
