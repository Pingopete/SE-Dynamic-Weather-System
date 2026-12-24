using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using HarmonyLib;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow outside the game (tools\snow3d-check.ps1): that what the parts share holds together. The numbers land where the shader reads them; a place goes to the screen and back; the finished heights over
    /// made-up maps (SnowDeepStubs.cs) are the ground and the snow on it, with prints, and nothing where the ground is not known. Nothing in the game calls this.
    /// Each part has a check of its own beside this one, in a file of its own.
    /// </summary>
    internal static class SnowDeepCheck
    {
        private static bool _right;
        private static Action<string> _say;

        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        private static string F(double v, string form = "0.0000") => v.ToString(form, CultureInfo.InvariantCulture);

        /// <summary>A frame to work with outside the game: a camera 1.7 m over (0, 0), looking `turn` degrees east of north and `down` degrees down.</summary>
        internal static SnowFrame Frame(Vector3 eye, float turn, float down, int wide, int tall, float lens = 70f)
        {
            var frame = new SnowFrame
            {
                Number = 1, Seconds = 1f / 60f, Wide = wide, Tall = tall, Fade = 1f, Depth = 1f, Prints = 1f, Drifts = 1f, Light = 1f, Far = 1f,
            };
            // (Somewhere on a planet of 60 km, neither at its pole nor where an axis of the world is straight up.)
            Vector3D middle = new Vector3D(1000.0, -2000.0, 3000.0), at = middle + Vector3D.Normalize(new Vector3D(0.5, 0.6, -0.4)) * 60000.0;
            SnowDeep.Lay(frame, 1, middle, at);
            frame.Eye = eye;
            frame.Camera = frame.Out(eye);
            double a = turn * Math.PI / 180.0, d = down * Math.PI / 180.0;
            Vector3 way = new Vector3((float)(Math.Sin(a) * Math.Cos(d)), (float)(Math.Cos(a) * Math.Cos(d)), (float)-Math.Sin(d));
            Vector3 ahead = frame.East * way.X + frame.North * way.Y + frame.Up * way.Z;
            frame.View = Matrix.CreateLookAt(Vector3.Zero, ahead, frame.Up);
            // The game's: nearest is 1, and 0 without end.
            float t = 1f / (float)Math.Tan(lens * Math.PI / 360.0);
            frame.Projection = new Matrix(t * tall / wide, 0f, 0f, 0f, 0f, t, 0f, 0f, 0f, 0f, 0f, -1f, 0f, 0f, 0.05f, 0f);
            frame.Sun = Vector3.Normalize(frame.East * 0.6f + frame.North * 0.3f + frame.Up * 0.35f);
            return frame;
        }

        internal static bool Run(bool hardware, Action<string> say)
        {
            _right = true;
            _say = say;
            // 1. The game's own members and the hook, by name (the game's classes are loaded, nothing of them runs).
            System.Reflection.Assembly.Load("VRage.Render11");
            var harmony = new Harmony("ws.snow3d.check");
            SnowDeep.Apply(harmony);
            int hooks = 0;
            foreach (System.Reflection.MethodBase one in harmony.GetPatchedMethods())
            {
                hooks++;
                say("  hook    " + one.DeclaringType?.FullName + "." + one.Name);
            }

            Expect("the game's pictures of surfaces, its depth and the place to draw in are found", hooks == 1);
            harmony.UnpatchAll("ws.snow3d.check");

            // 2. The numbers.
            string sheet = ShaderText.Get("Snow3dSheet.hlsl");
            using (ShaderBin.Built built = ShaderBin.Compile(sheet, "CSSnowTop", "cs_5_0"))
            using (var reader = new SharpDX.D3DCompiler.ShaderReflection(built.Bytecode))
            using (SharpDX.D3DCompiler.ConstantBuffer numbers = reader.GetConstantBuffer("Snow3d"))
            {
                var names = new[] { "Clip", "Back", "Eye", "Right", "Above", "Ahead", "East", "North", "Up", "Screen", "Have", "Dials", "Fade", "Sun", "SunLight", "Look", "Ends", "Wind", "Ground0", "SpareGround" };
                string wrong = "";
                foreach (string name in names)
                {
                    string there = name == "SpareGround" ? "s_spare" : name == "Ground0" ? "s_ground" : "s_" + char.ToLowerInvariant(name[0]) + name.Substring(1);
                    int at = numbers.GetVariable(there).Description.StartOffset, here = (int)Marshal.OffsetOf(typeof(SnowNumbers), name);
                    if (at != here)
                        wrong += " " + name + " " + here + " / " + at;
                }

                Expect("the numbers lie where the shaders read them", wrong.Length == 0 && numbers.Description.Size == Marshal.SizeOf(typeof(SnowNumbers)), numbers.Description.Size + " bytes" + wrong);
            }

            SnowFrame frame = Frame(new Vector3(0f, 0f, 1.7f), 20f, 25f, 1920, 1080);
            SnowNumbers told = SnowDeep.Told(frame);
            var place = new Vector3(1.3f, 4.2f, -0.1f);
            Vector4 clip = Vector4.Transform(new Vector4(place - frame.Eye, 1f), told.Clip), back = Vector4.Transform(clip / clip.W, told.Back);
            Vector3 again = new Vector3(back.X, back.Y, back.Z) / back.W + frame.Eye;
            // (The game's own way: from the world, by its view and its projection.)
            Vector3 world = (Vector3)(frame.Out(place) - frame.Camera);
            Vector4 games = Vector4.Transform(Vector4.Transform(new Vector4(world, 1f), frame.View), frame.Projection);
            Expect("a place goes to the screen as the game's do, and back", (again - place).Length() < 2e-3f && (clip / clip.W - games / games.W).Length() < 1e-4f, "off by " + F((again - place).Length()) + " m");
            Expect("it lies ahead, above the middle of the view or under it as it should", clip.W > 0f && Math.Abs(clip.X / clip.W) < 1f && Math.Abs(clip.Y / clip.W) < 1f);

            // 3. The finished heights over made-up maps.
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                DeviceContext c = device.ImmediateContext;
                SnowDeepStubs.Fill(device, c, frame, "gldp");
                told = SnowDeep.Told(frame);
                SnowDeepStubs.Drive(ref told);
                told.Ends = new Vector4(70f, 110f, 32f, 2.4f);
                Expect("every map is said to be there", told.Have == Vector4.One);
                float[][] with = Tops(device, c, frame, told, sheet);
                told.Have = new Vector4(1f, 1f, 0f, 0f);
                float[][] even = Tops(device, c, frame, told, sheet);
                told.Have = new Vector4(1f, 0f, 0f, 0f);
                float[][] bare = Tops(device, c, frame, told, sheet);
                told.Have = Vector4.Zero;
                float[][] none = Tops(device, c, frame, told, sheet);
                Expect("without a ground nothing stands anywhere", Array.TrueForAll(none[2], v => v < -0.1f));
                const int n = SnowDeepStubs.TopCells;
                for (int slice = 0; slice < 8; slice += 3)
                {
                    double most = -1e9, least = 1e9, mean = 0.0;
                    int some = 0, unknown = 0, wrong = 0;
                    for (int k = 0; k < n * n; k++)
                    {
                        if (float.IsNaN(with[slice][k]) || float.IsNaN(even[slice][k]))
                            wrong++;
                        if (Unknown(frame, slice, k))
                        {
                            unknown++;
                            continue;
                        }

                        double lies = even[slice][k] - bare[slice][k] - 0.03;       // (bare it dips 3 cm under the ground)
                        most = Math.Max(most, lies);
                        least = Math.Min(least, lies);
                        mean += lies;
                        some++;
                    }

                    Expect("slice " + slice + " of the heights", wrong == 0 && some > 0 && most > 0.12 && most < 0.6 && least > -0.1,
                        "snow of " + F(SnowDeepStubs.Depth, "0.00") + " m stands " + F(least, "0.000") + " to " + F(most, "0.000") + " m over the ground, mean " + F(mean / Math.Max(some, 1), "0.000") + "; " + unknown + " places not known, " + wrong + " not numbers");
                }

                // (The third step of the track is at (0.33, 2.36).)
                float t1 = SnowDeepStubs.Finest * 2f;
                int Cell(double x, double y) => ((int)Math.Floor(x / t1) & (n - 1)) + n * ((int)Math.Floor(y / t1) & (n - 1));
                double foot = even[1][Cell(0.35 - 0.02 * 1.36 * 1.36 - 0.13, 2.36)] - with[1][Cell(0.35 - 0.02 * 1.36 * 1.36 - 0.13, 2.36)];
                Expect("a foot has pressed it", foot > 0.05 && foot < 0.2, F(foot, "0.000") + " m deep");
                Well(device);
                SnowDeepStubs.LetGo();
            }

            return _right;
        }

        // Whether a texel of the heights lies where the made-up ground is not known, or nearly.
        private static bool Unknown(SnowFrame frame, int slice, int texel)
        {
            const int n = SnowDeepStubs.TopCells;
            float t = SnowDeepStubs.Finest * (1 << slice);
            int x0 = (int)Math.Floor(frame.Eye.X / t) - n / 2, y0 = (int)Math.Floor(frame.Eye.Y / t) - n / 2, x = x0 + ((texel % n - x0) & (n - 1)), y = y0 + ((texel / n - y0) & (n - 1));
            double px = (x + 0.5) * t, py = (y + 0.5) * t;
            return Math.Sqrt((px + 20.0) * (px + 20.0) + (py + 20.0) * (py + 20.0)) < 9.0 || Math.Max(Math.Abs(px), Math.Abs(py)) > 180.0;
        }

        private static void Well(Device device)
        {
            _say("  card    " + (device.DeviceRemovedReason.Success ? "well" : device.DeviceRemovedReason.ToString()));
        }

        // The heights by the drawing's own shader, all slices, read back.
        internal static float[][] Tops(Device device, DeviceContext c, SnowFrame frame, SnowNumbers told, string text)
        {
            const int n = SnowDeepStubs.TopCells, slices = SnowDeepStubs.TopSlices;
            var form = new Texture2DDescription { Width = n, Height = n, ArraySize = slices, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess };
            SamplerStateDescription round = SamplerStateDescription.Default();
            round.Filter = Filter.MinMagMipLinear;
            round.AddressU = round.AddressV = round.AddressW = TextureAddressMode.Wrap;
            using (ShaderBin.Built built = ShaderBin.Compile(text, "CSSnowTop", "cs_5_0"))
            using (var shader = new ComputeShader(device, built.Bytecode))
            using (var picture = new Texture2D(device, form))
            using (var into = new UnorderedAccessView(device, picture))
            using (var wraps = new SamplerState(device, round))
            using (var numbers = Buffer.Create(device, BindFlags.ConstantBuffer, ref told))
            using (var part = new Buffer(device, new BufferDescription(32, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)))
            {
                c.ClearState();
                SnowDeep.Bind(c.ComputeShader, wraps, wraps);
                c.ComputeShader.SetConstantBuffer(0, numbers);
                c.ComputeShader.SetConstantBuffer(1, part);
                c.ComputeShader.Set(shader);
                c.ComputeShader.SetUnorderedAccessView(0, into);
                for (int k = 0; k < slices; k++)
                {
                    float t = SnowDeepStubs.Finest * (1 << k);
                    var at = new[] { (int)Math.Floor(frame.Eye.X / t) - n / 2, (int)Math.Floor(frame.Eye.Y / t) - n / 2, k, 0, n, n, 0, 0 };
                    c.UpdateSubresource(at, part);
                    c.Dispatch(n / 8, n / 8, 1);
                }

                SnowDeep.Unbind(c.ComputeShader);
                form.Usage = ResourceUsage.Staging;
                form.BindFlags = BindFlags.None;
                form.CpuAccessFlags = CpuAccessFlags.Read;
                using (var read = new Texture2D(device, form))
                {
                    c.CopyResource(picture, read);
                    var back = new float[slices][];
                    for (int k = 0; k < slices; k++)
                    {
                        back[k] = new float[n * n];
                        SharpDX.DataBox box = c.MapSubresource(read, k, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        for (int y = 0; y < n; y++)
                            Marshal.Copy(box.DataPointer + y * box.RowPitch, back[k], y * n, n);
                        c.UnmapSubresource(read, k);
                    }

                    return back;
                }
            }
        }
    }
}
