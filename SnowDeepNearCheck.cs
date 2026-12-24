using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow outside the game (tools\snow3d-near-check.ps1): that a print's walls are as even as the heights they are made from. How far the flat pieces lie off the heights, before and after each place is put
    /// on them (Settle in Snow3dSheet.hlsl), with the eye as high as it is and with it taken for 4.5 m higher; that the drawing asks for it just where something is pressed or carved; and that the height of the eye
    /// comes from the ground's own map (SnowDeepGround.Eye.cs). Sums only, no pictures. Nothing in the game calls this.
    /// </summary>
    internal static class SnowDeepNearCheck
    {
        private static bool _right;
        private static Action<string> _say;

        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        private static string F(double v, string form = "0.0") => v.ToString(form, CultureInfo.InvariantCulture);

        internal static bool Run(bool hardware, Action<string> say)
        {
            _right = true;
            _say = say;
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                try
                {
                    Walls(device);
                    Eye(device);
                }
                finally
                {
                    SnowDeep.TestNumbers = null;
                    SnowDeepDraw.TestReady = false;
                    SnowDeepDraw.TestCrust = null;
                    SnowDeepDraw.Release();
                    SnowDeepStubs.LetGo();
                    SnowDeepGround.TestEyeRest();
                }

                say("  card    " + (device.DeviceRemovedReason.Success ? "well" : device.DeviceRemovedReason.ToString()));
            }

            return _right;
        }

        private static void Walls(Device device)
        {
            DeviceContext c = device.ImmediateContext;
            SnowFrame Frame(float over, long number)
            {
                SnowFrame one = SnowDeepCheck.Frame(new Vector3(0.9f, 1.2f, over), -28f, 48f, 1920, 1080);
                one.Number = number;
                one.Laid = 3;
                return one;
            }

            using (var crust = new Texture2D(device, new Texture2DDescription { Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
            using (var crustView = new ShaderResourceView(device, crust))
            using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Get("Snow3dNearTest.hlsl"), "CSNear", "cs_5_0"))
            using (var near = new ComputeShader(device, built.Bytecode))
            {
                const int places = 1 << 17;
                SnowDeepDraw.TestCrust = crustView;
                SnowDeepDraw.TestReady = true;
                SnowDeepStubs.Depth = 0.35f;
                SnowDeep.TestNumbers = n => { SnowDeepStubs.Drive(ref n); n.Have = Vector4.One; return n; };
                long number = 1;
                foreach (float wrong in new[] { 0f, 4.5f })
                {
                    SnowFrame frame = Frame(1.7f, number);
                    SnowDeepStubs.Fill(device, c, frame, "gldp");
                    SnowDeepLies.EyeHigh = 1.7f + wrong;
                    int frames = 0;
                    do SnowDeep.StepDrawing(device, c, Frame(1.7f, ++number));
                    while ((!SnowDeepDraw.Ready || SnowDeepDraw.LastMade > 0) && ++frames < 400);
                    Expect("the heights are made", SnowDeepDraw.Ready, frames + " frames, " + SnowDeepDraw.PatchCount + " patches, " + SnowDeepDraw.NearCount + " near prints");
                    float[] back = Said(device, near, places, new Vector4(0.2f, 2.36f, 0.45f, 0f));
                    var before = new List<double>();
                    var after = new List<double>();
                    double farthest = 0;
                    int moved = 0, finest = 99;
                    for (int n = 0; n < places; n++)
                    {
                        if (back[8 * n + 7] < 0.5f)
                            continue;
                        before.Add(back[8 * n]);
                        after.Add(back[8 * n + 1]);
                        if (back[8 * n + 2] != 0f) moved++;
                        farthest = Math.Max(farthest, Math.Abs(back[8 * n + 2]));
                        finest = Math.Min(finest, (int)back[8 * n + 3]);
                    }

                    string Spread(List<double> of) { of.Sort(); return F(1000 * of[of.Count / 200], "0.00") + " to " + F(1000 * of[of.Count - 1 - of.Count / 200], "0.00") + " mm in 99 of 100, worst " + F(1000 * Math.Max(-of[0], of[of.Count - 1]), "0.0"); }
                    if (before.Count < 5000)
                    {
                        Expect("places are found on the prints", false, before.Count.ToString());
                        continue;
                    }

                    string eye = wrong == 0f ? "the eye taken for as high as it is" : "the eye taken for " + F(wrong) + " m higher";
                    _say("          " + eye + ", pieces of " + (1 << finest) + " cm: they lie off the heights by " + Spread(before));
                    string said = Spread(after);
                    double share = after.Count(v => Math.Abs(v) > 0.002) / (double)after.Count;
                    Expect("  each place put on them", after[after.Count / 200] > -0.003 && after[after.Count - 1 - after.Count / 200] < 0.003 && share < 0.01, said + "; " + F(100 * share, "0.00") + " % off by more than 2 mm; " + F(100.0 * moved / before.Count) + " % had to be moved, " + F(100 * farthest) + " cm along the line of sight at the most, " + before.Count + " places");
                    if (wrong == 0f)
                        Expect("  with the eye's true height the pieces at one's feet are the finest", finest == 0);
                }

                SnowDeepLies.EyeHigh = 1.7f;
            }
        }

        // The places, out of the drawing's own list of patches and over its own heights.
        private static float[] Said(Device device, ComputeShader near, int places, Vector4 about)
        {
            DeviceContext c = device.ImmediateContext;
            using (var into = new Buffer(device, new BufferDescription(places * 32, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var write = new UnorderedAccessView(device, into))
            using (var read = new Buffer(device, new BufferDescription(places * 32, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, 16)))
            using (var numbers = new Buffer(device, new BufferDescription(32, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)))
            {
                c.UpdateSubresource(new[] { about, new Vector4(BitConverter.ToSingle(BitConverter.GetBytes(SnowDeepDraw.NearCount), 0), 0f, 0f, 0f) }, numbers);
                SnowDeepDraw.TestBind(c.ComputeShader);
                c.ComputeShader.SetConstantBuffer(2, numbers);
                c.ComputeShader.SetUnorderedAccessView(0, write);
                c.ComputeShader.Set(near);
                c.Dispatch(places / 64, 1, 1);
                SnowDeep.Unbind(c.ComputeShader);
                c.CopyResource(into, read);
                var back = new float[places * 8];
                Marshal.Copy(c.MapSubresource(read, 0, MapMode.Read, MapFlags.None).DataPointer, back, 0, back.Length);
                c.UnmapSubresource(read, 0);
                return back;
            }
        }

        // The height of the eye, over a map made here: a slope with one hole in it.
        private static void Eye(Device device)
        {
            DeviceContext c = device.ImmediateContext;
            const int side = SnowBed.Side;
            float Hill(double x, double y) => (float)(-30.0 + 0.8 * x + 0.3 * y);
            Vector4[] had = (Vector4[])SnowBed.Squares.Clone();
            SnowDeepStubs.LetGo();
            Texture2D Picture(Format format) => new Texture2D(device, new Texture2DDescription { Width = side, Height = side, ArraySize = SnowBed.Levels, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource });
            using (Texture2D high = Picture(Format.R32_Float), mark = Picture(Format.R8G8_UNorm))
            using (var highs = new ShaderResourceView(device, high))
            using (var marks = new ShaderResourceView(device, mark))
            {
                for (int l = 0; l < SnowBed.Levels; l++)
                {
                    float t = SnowBed.Finest * (1 << l);
                    SnowBed.Squares[l] = new Vector4(-side / 2, -side / 2, t, 1f);
                    var h = new float[side * side];
                    var m = new byte[side * side * 2];
                    for (int y = -side / 2; y < side / 2; y++)
                        for (int x = -side / 2; x < side / 2; x++)
                        {
                            int at = (x & side - 1) + side * (y & side - 1);
                            bool hole = Math.Abs((x + 0.5f) * t - 4f) < 0.3f && Math.Abs((y + 0.5f) * t) < 1f;
                            h[at] = hole ? 0f : Hill((x + 0.5) * t, (y + 0.5) * t);
                            m[2 * at] = (byte)(hole ? 0 : 255);
                        }

                    c.UpdateSubresource(h, high, l, side * 4);
                    c.UpdateSubresource(m, mark, l, side * 2);
                }

                try
                {
                    SnowDeepGround.View = highs;
                    SnowDeepGround.MarkView = marks;
                    SnowDeepLies.EyeHigh = 6.2f;
                    int laid = 5;
                    float most = 0f, first = SnowDeepGround.EyeOver;
                    int known = -1;
                    for (int n = 0; n < 240; n++)
                    {
                        // (Three metres in a second along the slope, over the hole and on; halfway the frame of measure is laid anew.)
                        float x = 0.05f * n - 2f, y = 0.4f, over = 1.7f;
                        SnowFrame frame = SnowDeepCheck.Frame(new Vector3(x, y, Hill(x, y) + over), 0f, 10f, 960, 540);
                        frame.Laid = n < 170 ? laid : laid + 1;
                        SnowDeepGround.TestEye(device, c, frame);
                        c.Flush();
                        System.Threading.Thread.Sleep(1);
                        float says = SnowDeepGround.EyeOver;
                        if (known < 0 && Math.Abs(says - 6.2f) > 0.01f) known = n;
                        if (known >= 0 && n > known + 40) most = Math.Max(most, Math.Abs(says - over));
                    }

                    Expect("before the map has answered it is the game's", first == 6.2f);
                    // (At 3 m/s up a slope of 39 degrees.)
                    Expect("then the height of the eye is that over the map, over a hole in it and when the frame is laid anew too", known >= 0 && known < 60 && most < 0.1f, "known after " + known + " frames; off by " + F(most, "0.00") + " m at the most going up a slope, for the 4.5 the game was off");
                    for (int n = 0; n < 90; n++)
                    {
                        SnowFrame frame = SnowDeepCheck.Frame(new Vector3(8f, 0.4f, Hill(8.0, 0.4) + 1.7f), 0f, 10f, 960, 540);
                        frame.Laid = laid + 1;
                        SnowDeepGround.TestEye(device, c, frame);
                        c.Flush();
                        System.Threading.Thread.Sleep(1);
                    }

                    Expect("and standing it is right", Math.Abs(SnowDeepGround.EyeOver - 1.7f) < 0.06f, F(SnowDeepGround.EyeOver, "0.000") + " m for 1.7");
                }
                finally
                {
                    SnowDeepGround.View = SnowDeepGround.MarkView = null;
                    Array.Copy(had, SnowBed.Squares, had.Length);
                }
            }
        }
    }
}
