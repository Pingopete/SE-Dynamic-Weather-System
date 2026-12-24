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
        // Told by the pieces themselves (MapWork.Ahead): what the next frame would spend if it were as long as this one.

        // Offline only (tools\falls-check.ps1 -Parts forecast). A heavy frame is announced when, and only when, it draws HeavyMs of domes or more by the plan:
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
                // One frame. Says what its domes should have cost, and what was announced for the frame after it.
                float Frame(float offset, double time, double rate, bool all, out Load said)
                {
                    Conditions.HoldClock(clock + time, rate);
                    context.OutputMerger.SetDepthStencilState(noDepth);
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    for (int i = 0; i < samplers.Length; ++i)
                        context.PixelShader.SetSampler(i, samplers[i]);
                    if (!Run(device, context, Vector3.Normalize(foot + east * (offset / low)), low + 100, null, 1f, 0.02f, Sky.PuffBlock(), all))
                        throw new Exception("Maps not ready");
                    if (context.TypeInfo == DeviceContextType.Deferred)
                        using (CommandList commands = context.FinishCommandList(false))
                            device.ImmediateContext.ExecuteCommandList(commands, true);
                    said = TakeLoad();
                    return _spent;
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
                        // (Should the forecast be wrong: how far the square that is oldest for its age is past it, by the moment that this frame has and by the one that was foreseen for it. All but nothing: it is rounding.)
                        double nearest = 0.0, foreseen = 0.0;
                        for (int k = 0; k < Levels && step > 0.0; k++)
                        {
                            double due = _work.Pressing(k, clock + (from + step * n), step, 0, 0.0);
                            if (due > nearest)
                            {
                                nearest = due;
                                foreseen = _work.Pressing(k, _clock + _usual, step, 0, 0.0);
                            }
                        }
                        float spent = Frame(offset, from + step * n, step > 0.0 ? 1.0 : 0.0, false, out said);
                        bool fine = spent >= HeavyMs, told = before != Load.Normal;
                        // (The first frame of a stretch was announced before the stretch began; and it takes some frames until their length is known.)
                        if (n > 15)
                        {
                            heavy += told ? 1 : 0;
                            missed += fine && !told ? 1 : 0;
                            if (fine != told)
                                lines.Add("         frame " + n + ": the oldest square is due by " + (nearest - 1.0).ToString("0.0e0", System.Globalization.CultureInfo.InvariantCulture) + " of its age, foreseen " + (foreseen - 1.0).ToString("0.0e0", System.Globalization.CultureInfo.InvariantCulture));
                            idle += told && !fine ? 1 : 0;
                            drawn += fine ? 1 : 0;
                        }

                        trail += " " + (fine ? "D" : "-") + (said == Load.Normal ? "" : "!");
                    }

                    bool good = missed == 0 && idle == 0 && (none ? heavy == 0 && drawn == 0 : drawn >= 1);
                    faults += good ? 0 : 1;
                    lines.Add((good ? "  ok     " : "  FAULT  ") + what + ": of " + (frames - 16) + " frames " + drawn + " drew many domes, " + heavy + " were announced as heavy; "
                        + idle + " announced with none drawn, " + missed + " drawn unannounced");
                    lines.Add("         (D: many domes drawn in it, !: the next frame announced as heavy)" + trail);
                }

                Frame(0f, 0.5, 0.0, true, out _);
                int domes = _shown.DomeCount;
                Stretch("the weather's clock standing, the camera too (" + domes + " domes)", 0f, 0.5, 0.0, 40, true);
                // (Not 12.5: fourteen of those are the innermost square's age to the last bit, and whether it is due in that frame or the next then goes by how a sum of times is rounded: 2e-11 of its age over in the frame, foreseen 7e-11 under.)
                Stretch("the clock running, 12.7 ms a frame", 0f, 0.5127, 0.0127, 60, false);
                Frame(0f, 1.9, 0.0, true, out _);
                Stretch("the clock standing again", 0f, 1.9, 0.0, 40, true);
                Frame(0f, 2.0, 0.0, true, out _);
                Stretch("the clock running, 30 ms a frame", 0f, 2.03, 0.03, 40, false);
                Frame(0f, 3.5, 0.0, true, out _);
                Stretch("the clock running, 110 ms a frame", 0f, 3.61, 0.11, 32, false);
                // (The frame test's rest of the maps, FrameTest.Maps: nothing is drawn, so nothing is announced; and they are drawn and announced again after it.)
                Frame(0f, 7.5, 0.0, true, out _);
                FrameTest.Set(FrameTest.Maps);
                try
                {
                    Stretch("the clock running, 30 ms a frame, the maps resting for the frame test", 0f, 7.53, 0.03, 32, true);
                }
                finally
                {
                    FrameTest.Clear();
                }

                Stretch("and after the rest", 0f, 8.49, 0.03, 40, false);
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
