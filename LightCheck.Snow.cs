using System;
using System.IO;
using System.Linq;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Light in lying snow in the hard place of LightCheck.Few.cs, with the lattices, indoors and out, at every step of the PERFORMANCE page's lighting row
    // (tools\light-check.ps1 -What few with WS_LIGHT_SNOW = "in our snow:in the planet's:sparkle"). The ground is snow, west of a line ours and east of it the planet's; everything level that is
    // built has ours on it, indoors too; and all walls are painted as white as snow, and are not to be taken for it.
    internal static partial class LightCheck
    {
        private static readonly float[] SnowAsked = Environment.GetEnvironmentVariable("WS_LIGHT_SNOW")?.Split(':').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        private static void SnowOn(Pictured into, int k, Vector3D at, Vector3D n, int kind)
        {
            uint white = Srgb(0.90) | Srgb(0.92) << 8 | Srgb(0.95) << 16;
            bool level = n.Y > 0.7, planets = at.X > Base.At(30, 0, 0).X;
            uint mark = kind == 0 ? planets ? 1u + 15u * 16u : 15u : kind == 1 && level ? 15u : 1u;
            into.Colour[k] = kind == 2 ? into.Colour[k] : white;
            into.More[k] = 0u | 76u << 8 | mark << 24;
            into.Normal[k] = into.Normal[k] & 0x3fffffff | (kind == 0 ? 3u << 30 : 0u);
        }

        private static void SnowSteps(Device device, Pictured p, string title, PixelShader lean, PixelShader fetches, Func<int, PixelShader, Buffer, bool, (Vector3[], double)> draw, string folder, string name)
        {
            string vanilla = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Vector3).Assembly.Location) ?? "", "..", "Content", "Shaders"));
            PixelShader[] with = new[] { LightFew.LightingText(vanilla, 3), LightFew.LightingText(vanilla, 2) }.Select(text =>
            {
                using (ShaderBin.Built built = ShaderBin.Compile(text, "__pixel_shader", "ps_5_0"))
                    return new PixelShader(device, built.Bytecode);
            }).ToArray();
            Buffer Numbers(float[] ask)
            {
                var numbers = new float[ShelterFeed.FloatCount];
                Array.Copy(ask, 0, numbers, ShelterFeed.SnowLightIndex, 3);
                numbers[ShelterFeed.SnowLightIndex + 3] = 1f;
                return Buffer.Create(device, numbers, new BufferDescription(numbers.Length * 4, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            }

            Buffer none = Numbers(new float[3]), asked = Numbers(SnowAsked);
            try
            {
                foreach (bool planet in new[] { false, true })
                {
                    int last = PerfPage.LightPixels.Last;
                    string how = title + (planet ? ", as over a planet" : "");
                    var full = new Vector3[2][];
                    double shown = 0.0;
                    foreach (int step in new[] { 0, last })
                    {
                        (Vector3[] plain, double plainMs) = draw(step, step == 0 ? lean : fetches, none, planet);
                        (Vector3[] idle, _) = draw(step, with[step == 0 ? 0 : 1], none, planet);
                        (Vector3[] snow, double snowMs) = draw(step, with[step == 0 ? 0 : 1], asked, planet);
                        int off = 0, walls = 0, broken = 0, lies = 0, moved = 0;
                        float offMost = 0f, wallMost = 0f, brighter = 0f;
                        if (shown == 0.0)
                            shown = 0.45 / Math.Max(Enumerable.Range(0, plain.Length / 97).Select(k => 97 * k).Where(k => p.Depth[k] > 0f).Average(k => Lum((Vector3D)plain[k])), 1e-6);
                        for (int k = 0; k < plain.Length; k++)
                        {
                            float By(Vector3 other) => (plain[k] - other).AbsMax() / Math.Max(plain[k].AbsMax(), 1e-6f);
                            if (idle[k] != plain[k])
                            {
                                off++;
                                offMost = Math.Max(offMost, By(idle[k]));
                            }

                            if (p.More[k] >> 24 <= 1u && snow[k] != plain[k])
                            {
                                walls++;
                                wallMost = Math.Max(wallMost, By(snow[k]));
                            }

                            // (How much snow there is in the picture and how much of it the snow light changes: a view with none of either proves nothing.)
                            lies += p.More[k] >> 24 > 1u ? 1 : 0;
                            moved += snow[k] != plain[k] ? 1 : 0;
                            broken += snow[k].IsValid() && snow[k].Min() >= 0f ? 0 : 1;
                            brighter = Math.Max(brighter, snow[k].AbsMax() / Math.Max(plain[k].AbsMax(), 1e-4f));
                        }

                        _say("   " + how + ", " + (step == 0 ? "every pixel" : "one in " + (int)PerfPage.LightPixels.Values[step]) + ": the shader with snow light asked for nothing differs in " + off + " pixels (by " + F(100.0 * offMost, "0.00") + "%); asked for "
                            + string.Join(":", SnowAsked.Select(v => F(v, "0.##"))) + ", " + walls + " pixels of white walls differ (by " + F(100.0 * wallMost, "0.00") + "%), " + broken + " out of range, at most " + F(brighter, "0.0") + " times as bright; " + F(100.0 * lies / plain.Length, "0.0") + "% of the picture is snow, " + F(100.0 * moved / plain.Length, "0.00") + "% changed"
                            + (plainMs > 0.0 ? "; " + F(plainMs, "0.000") + " ms without, " + F(snowMs, "0.000") + " with" : ""));
                        // (By a last rounding, as in OverlayCheck.Snow.cs.)
                        _failed |= broken > 0 || off > 2e-5 * plain.Length || walls > 2e-5 * plain.Length || offMost > 0.03f || wallMost > 0.03f;
                        for (int which = 0; which < 2; which++)
                        {
                            Vector3[] got = which == 0 ? plain : snow;
                            var bytes = new byte[3 * got.Length];
                            long over4 = 0, over16 = 0;
                            for (int k = 0; k < got.Length; k++)
                            {
                                double most = 0.0;
                                for (int j = 0; j < 3; j++)
                                {
                                    double v = Tone(got[k].GetDim(j) * shown);
                                    bytes[3 * k + j] = (byte)(v + 0.5);
                                    if (step != 0)
                                        most = Math.Max(most, Math.Abs(v - Tone(full[which][k].GetDim(j) * shown)));
                                }

                                over4 += most > 4.0 ? 1 : 0;
                                over16 += most > 16.0 ? 1 : 0;
                            }

                            if (step == 0)
                                full[which] = got;
                            else
                                _say("      " + (which == 0 ? "without" : "with") + " snow light, against every pixel for itself: by more than 4 steps of 255 " + F(100.0 * over4 / got.Length, "0.000") + "%, more than 16 " + F(100.0 * over16 / got.Length, "0.0000") + "%");
                            using (FileStream to = File.Create(Path.Combine(folder, name + (planet ? "-planet" : "") + "-" + step + (which == 0 ? "-off" : "-on") + ".ppm")))
                            {
                                byte[] head = System.Text.Encoding.ASCII.GetBytes("P6\n" + FewWide + " " + FewHigh + "\n255\n");
                                to.Write(head, 0, head.Length);
                                to.Write(bytes, 0, bytes.Length);
                            }
                        }
                    }
                }
            }
            finally
            {
                none.Dispose();
                asked.Dispose();
                foreach (PixelShader one in with)
                    one.Dispose();
            }
        }
    }
}
