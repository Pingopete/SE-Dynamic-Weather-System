using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow outside the game (tools\snow3d-mend-check.ps1): that no fault in the ground's map can stand up out of the snow. Single cells that are not known, and single wild heights, are put at random places
    /// of every square of a hillside 30 m under the frame's own nought; then the finished heights are made by the drawing's own shader and held against those of the unharmed ground.
    /// (Seen in the game on 23 December 2026: four spikes, metres high, in a square of 0.64 m.) With `was`, the text of Snow3dSheet.hlsl as it was before, it must find them. Nothing in the game calls this.
    /// </summary>
    internal static class SnowDeepMendCheck
    {
        private const int Side = SnowBed.Side, Levels = SnowBed.Levels, Top = SnowDeepStubs.TopCells;
        private static bool _right;
        private static Action<string> _say;

        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        private static string F(double v, string form = "0.000") => v.ToString(form, CultureInfo.InvariantCulture);

        // A hillside of flat pieces a metre wide, as the game's is.
        private static float Hill(double x, double y)
        {
            double Corner(double cx, double cy) => -30.0 + 0.30 * cx + 0.21 * cy + 0.12 * Math.Sin(cx * 1.3 + 0.4) * Math.Cos(cy * 1.1);
            double i = Math.Floor(x), j = Math.Floor(y), u = x - i, v = y - j, a = Corner(i, j), b = Corner(i + 1, j), c = Corner(i, j + 1), d = Corner(i + 1, j + 1);
            return (float)(u + v < 1.0 ? a + (b - a) * u + (c - a) * v : d + (c - d) * (1.0 - u) + (b - d) * (1.0 - v));
        }

        private sealed class Ground
        {
            public readonly float[][] High = new float[Levels][];
            public readonly byte[][] Mark = new byte[Levels][];
            public readonly Vector4[] Squares = new Vector4[Levels];

            public Ground()
            {
                for (int l = 0; l < Levels; l++)
                {
                    float t = SnowBed.Finest * (1 << l);
                    Squares[l] = new Vector4(-Side / 2, -Side / 2, t, 1f);
                    High[l] = new float[Side * Side];
                    Mark[l] = new byte[Side * Side * 2];
                    for (int y = -Side / 2; y < Side / 2; y++)
                        for (int x = -Side / 2; x < Side / 2; x++)
                            Put(l, x, y, Hill((x + 0.5) * t, (y + 0.5) * t), true);
                }
            }

            public static int At(int x, int y) => (x & Side - 1) + Side * (y & Side - 1);
            public void Put(int l, int x, int y, float high, bool known)
            {
                High[l][At(x, y)] = high;
                Mark[l][2 * At(x, y)] = (byte)(known ? 255 : 0);
            }

            public Texture2D Picture(Device device, bool high)
            {
                var picture = new Texture2D(device, new Texture2DDescription
                {
                    Width = Side, Height = Side, ArraySize = Levels, MipLevels = 1, Format = high ? Format.R32_Float : Format.R8G8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                });
                for (int l = 0; l < Levels; l++)
                    if (high) device.ImmediateContext.UpdateSubresource(High[l], picture, l, Side * 4);
                    else device.ImmediateContext.UpdateSubresource(Mark[l], picture, l, Side * 2);
                return picture;
            }
        }

        // Where the harm is, metres in the frame.
        private static List<Vector3> Harm(Ground ground, Random chance, int each, Func<int, float, float> high, bool known)
        {
            var at = new List<Vector3>();
            for (int l = 0; l < Levels; l++)
                for (int n = 0; n < each; n++)
                {
                    // (Of the finest square some near the eye, where the finest heights are.)
                    int within = l == 0 && n % 2 == 0 ? 40 : Side / 2 - 30, x = chance.Next(-within, within), y = chance.Next(-within, within);
                    float t = ground.Squares[l].Z;
                    // (Each by itself: two side by side are no lone cell.)
                    if (at.Exists(one => one.Z == l && Math.Abs(one.X / t - x - 0.5f) < 4f && Math.Abs(one.Y / t - y - 0.5f) < 4f))
                    {
                        n--;
                        continue;
                    }

                    float was = ground.High[l][Ground.At(x, y)];
                    ground.Put(l, x, y, high(n, was), known);
                    at.Add(new Vector3((x + 0.5f) * t, (y + 0.5f) * t, l));
                }

            return at;
        }

        private static float[][] Heights(Device device, Texture2D high, Texture2D mark, SnowFrame frame, SnowNumbers told, string text)
        {
            using (var highs = new ShaderResourceView(device, high))
            using (var marks = new ShaderResourceView(device, mark))
            {
                SnowDeepGround.View = highs;
                SnowDeepGround.MarkView = marks;
                try { return SnowDeepCheck.Tops(device, device.ImmediateContext, frame, told, text); }
                finally { SnowDeepGround.View = SnowDeepGround.MarkView = null; }
            }
        }

        // How far any height stands over what it is on the unharmed ground; and how many are lower by more than 5 cm.
        private static double Over(float[][] now, float[][] clean, SnowFrame frame, out string where, out int lower, out int spikes)
        {
            double most = -1e9;
            where = "";
            lower = spikes = 0;
            for (int k = 0; k < SnowDeepStubs.TopSlices; k++)
            {
                float t = SnowDeepStubs.Finest * (1 << k);
                int x0 = (int)Math.Floor(frame.Eye.X / t) - Top / 2, y0 = (int)Math.Floor(frame.Eye.Y / t) - Top / 2, last = Math.Min(Top / 2 - 2, (int)(150f / t));
                for (int y = Top / 2 - last; y < Top / 2 + last; y++)
                    for (int x = Top / 2 - last; x < Top / 2 + last; x++)
                    {
                        int at = (x0 + x & Top - 1) + Top * (y0 + y & Top - 1);
                        double by = float.IsNaN(now[k][at]) ? 1e9 : now[k][at] - clean[k][at];
                        if (by < -0.05) lower++;
                        if (by <= 0.05 || by <= most && spikes == 0) { most = Math.Max(most, by); continue; }
                        // (One top: higher than all beside it.)
                        double Beside(int dx, int dy) => now[k][(x0 + x + dx & Top - 1) + Top * (y0 + y + dy & Top - 1)] - clean[k][(x0 + x + dx & Top - 1) + Top * (y0 + y + dy & Top - 1)];
                        if (by >= Beside(-1, 0) && by > Beside(1, 0) && by >= Beside(0, -1) && by > Beside(0, 1)) spikes++;
                        if (by > most) { most = by; where = "slice " + k + " at (" + F((x0 + x + 0.5) * t, "0.00") + ", " + F((y0 + y + 0.5) * t, "0.00") + ")"; }
                    }
            }

            return most;
        }

        internal static bool Run(bool hardware, string was, Action<string> say)
        {
            _right = true;
            _say = say;
            string text = string.IsNullOrEmpty(was) ? ShaderText.Get("Snow3dSheet.hlsl") : ShaderText.Whole(File.ReadAllText(was));
            say(string.IsNullOrEmpty(was) ? "The heights as they are made now" : "The heights as they were made before: " + was);
            SnowFrame frame = SnowDeepCheck.Frame(new Vector3(0f, 0f, Hill(0, 0) + 1.7f), 20f, 25f, 1920, 1080);
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                SnowDeepStubs.Fill(device, device.ImmediateContext, frame, "l");
                var clean = new Ground();
                SnowNumbers told = SnowDeep.Told(frame);
                told.Have = new Vector4(1f, 1f, 0f, 0f);
                told.Ends = new Vector4(70f, 110f, 32f, 2.4f);
                told.Ground0 = clean.Squares[0]; told.Ground1 = clean.Squares[1]; told.Ground2 = clean.Squares[2]; told.Ground3 = clean.Squares[3]; told.Ground4 = clean.Squares[4];
                float[][] Made(Ground ground, bool mended)
                {
                    using (Texture2D high = ground.Picture(device, true))
                    using (Texture2D mark = ground.Picture(device, false))
                    {
                        if (mended)
                            Mend(device, ground, high, mark);
                        return Heights(device, high, mark, frame, told, text);
                    }
                }

                float[][] even = Made(clean, false);
                float middle = even[0][0] - Hill(0.0025, 0.0025);
                Expect("on the unharmed hillside snow lies", middle > 0.05f && middle < 0.4f, F(middle) + " m at the eye");

                // 1. One cell that is not known.
                var one = new Ground();
                float t0 = one.Squares[0].Z;
                one.Put(0, 20, 12, 0f, false);
                double most = Over(Made(one, false), even, frame, out string where, out int _, out int spikes);
                Expect("one cell not known, at (" + F(20.5 * t0, "0.00") + ", " + F(12.5 * t0, "0.00") + "): nothing stands up", most < 0.05, "at the most " + F(most) + " m over the unharmed" + (spikes > 0 ? ", " + spikes + " tops in all squares of heights, the highest in " + where : ""));

                // 2. Many, in every square; with the holes themselves, as the map would be without its mending.
                var many = new Ground();
                Harm(many, new Random(11), 60, (n, high) => 0f, false);
                most = Over(Made(many, false), even, frame, out where, out int lower, out spikes);
                Expect("300 cells not known, unmended: nothing stands up", most < 0.05, "at the most " + F(most) + " m" + (spikes > 0 ? ", " + spikes + " tops, " + where : "") + "; " + lower + " heights lower than 5 cm under the unharmed");

                // 3. Wild heights that say they are known, unmended: what stands beside them may not follow. (On the wild cell itself the ground is wild.)
                foreach (float by in new[] { 6f, 300f, -40f })
                {
                    var wild = new Ground();
                    List<Vector3> at = Harm(wild, new Random(12), 40, (n, high) => high + by, true);
                    float[][] now = Made(wild, false);
                    most = Beside(now, even, at, wild, out where);
                    Expect("200 heights wrong by " + F(by, "0") + " m, unmended: beside them the snow stands no further than it may", most < 0.45, "at the most " + F(most) + " m " + where);
                }

                // 4. The map mended, as it is after each drawing into it.
                if (string.IsNullOrEmpty(was))
                {
                    foreach (float by in new[] { float.NaN, 6f, 300f, -40f })
                    {
                        var harmed = new Ground();
                        Harm(harmed, new Random(13), 60, (n, high) => float.IsNaN(by) ? 0f : high + by, !float.IsNaN(by));
                        for (int y = 0; y < 4; y++)
                            for (int x = 0; x < 4; x++)
                                harmed.Put(0, 100 + x, 100 + y, 0f, false);
                        using (Texture2D high = harmed.Picture(device, true))
                        using (Texture2D mark = harmed.Picture(device, false))
                        {
                            Mend(device, harmed, high, mark);
                            float worst = 0f;
                            int still = 0, hole = 0;
                            for (int l = 0; l < Levels; l++)
                            {
                                float[] highs = Read<float>(device, high, l, 1);
                                byte[] marks = Read<byte>(device, mark, l, 2);
                                for (int n = 0; n < Side * Side; n++)
                                {
                                    int x = (n & Side - 1) + (n % Side < Side / 2 ? 0 : -Side), y = n / Side + (n / Side < Side / 2 ? 0 : -Side);
                                    bool inHole = l == 0 && x >= 100 && x < 104 && y >= 100 && y < 104;
                                    if (marks[2 * n] < 128) { if (inHole) hole++; else still++; continue; }
                                    worst = Math.Max(worst, Math.Abs(highs[n] - clean.High[l][n]) / harmed.Squares[l].Z);
                                }
                            }

                            string what = float.IsNaN(by) ? "cells not known" : "heights wrong by " + F(by, "0") + " m";
                            Expect("300 " + what + ", mended: every height is right again, and a hole of 4 by 4 stays a hole", still == 0 && hole == 16 && worst < 0.6f, "worst " + F(worst) + " of a cell's width; " + still + " still not known, " + hole + " of 16 of the hole");
                            most = Over(Heights(device, high, mark, frame, told, text), even, frame, out where, out lower, out spikes);
                            Expect("  and nothing stands up out of the snow", most < 0.05, "at the most " + F(most) + " m, " + lower + " heights more than 5 cm lower (at the hole)");
                        }
                    }
                }

                say("  card    " + (device.DeviceRemovedReason.Success ? "well" : device.DeviceRemovedReason.ToString()));
                SnowDeepStubs.LetGo();
            }

            return _right;
        }

        // The highest that snow stands over the unharmed, but not on a harmed cell or within two cells of one.
        private static double Beside(float[][] now, float[][] clean, List<Vector3> harm, Ground ground, out string where)
        {
            double most = -1e9;
            where = "";
            for (int k = 0; k < SnowDeepStubs.TopSlices; k++)
            {
                float t = SnowDeepStubs.Finest * (1 << k);
                int last = Math.Min(Top / 2 - 2, (int)(150f / t));
                for (int y = -last; y < last; y++)
                    for (int x = -last; x < last; x++)
                    {
                        int at = (x & Top - 1) + Top * (y & Top - 1);
                        double by = now[k][at] - clean[k][at];
                        if (by <= most || by <= 0.0) continue;
                        double px = (x + 0.5) * t, py = (y + 0.5) * t;
                        bool on = false;
                        foreach (Vector3 one in harm)
                        {
                            float cell = 2f * ground.Squares[(int)one.Z].Z;
                            on |= Math.Abs(px - one.X) < cell && Math.Abs(py - one.Y) < cell;
                        }

                        if (on) continue;
                        most = by;
                        where = "in slice " + k + " at (" + F(px, "0.00") + ", " + F(py, "0.00") + ")";
                    }
            }

            return Math.Max(most, 0.0);
        }

        // (As SnowBed.Sheet does it, but on the immediate context and for the whole of every square.)
        private static void Mend(Device device, Ground ground, Texture2D high, Texture2D mark)
        {
            string text = ShaderText.Get("Snow3dGround.hlsl");
            DeviceContext c = device.ImmediateContext;
            using (ShaderBin.Built all = ShaderBin.Compile(text, "VSAll", "vs_5_0"))
            using (ShaderBin.Built mend = ShaderBin.Compile(text, "PSMend", "ps_5_0"))
            using (var mender = new SnowBed.Mender(device, all.Bytecode.Data, mend.Bytecode.Data))
            using (var numbers = new Buffer(device, new BufferDescription(48, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)))
                for (int l = 0; l < Levels; l++)
                {
                    RenderTargetViewDescription Slice(Format format) => new RenderTargetViewDescription { Format = format, Dimension = RenderTargetViewDimension.Texture2DArray, Texture2DArray = new RenderTargetViewDescription.Texture2DArrayResource { FirstArraySlice = l, ArraySize = 1 } };
                    using (var highInto = new RenderTargetView(device, high, Slice(Format.R32_Float)))
                    using (var markInto = new RenderTargetView(device, mark, Slice(Format.R8G8_UNorm)))
                    {
                        c.ClearState();
                        c.UpdateSubresource(new[] { new Vector4(0f, 0f, ground.Squares[l].Z, Side), Vector4.Zero, Vector4.Zero }, numbers);
                        c.OutputMerger.SetRenderTargets((DepthStencilView)null, highInto, markInto);
                        c.Rasterizer.SetViewport(0, 0, Side, Side);
                        mender.Run(c, high, mark, l, numbers);
                        c.ClearState();
                    }
                }
        }

        private static T[] Read<T>(Device device, Texture2D from, int level, int each) where T : struct
        {
            Texture2DDescription form = from.Description;
            form.ArraySize = 1;
            form.Usage = ResourceUsage.Staging;
            form.BindFlags = BindFlags.None;
            form.CpuAccessFlags = CpuAccessFlags.Read;
            var into = new T[Side * Side * each];
            using (var read = new Texture2D(device, form))
            {
                device.ImmediateContext.CopySubresourceRegion(from, level, null, read, 0);
                SharpDX.DataBox box = device.ImmediateContext.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < Side; y++)
                    SharpDX.Utilities.Read(box.DataPointer + y * box.RowPitch, into, y * Side * each, Side * each);
                device.ImmediateContext.UnmapSubresource(read, 0);
            }

            return into;
        }
    }
}
