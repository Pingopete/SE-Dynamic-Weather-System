using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        // The cheap light of lightning on cloud, for flashes a long way off and for those near by that have none of the two full lights (Lightning.Far.cs; Shaders/CloudDrawFlashFar.hlsl): each is two triangles
        // over the part of the picture that its light can reach, added to the finished sky. Nothing of it runs, and nothing is looked up, in a frame without such a flash.
        private static string _farFlashText;
        // (By the text that lays the sky over the world, with its part for wide cells of the rain: how much of a flash the rain before it lets by is read off the same picture, FarFlashRain.)
        private static string FarFlashText => _farFlashText ?? (_farFlashText = DrawText(1) + "\n" + ShaderText.Get("CloudDrawFlashFar.hlsl"));
        private static string FarFlashRects => ShaderText.Get("CloudDrawFlashFarList.hlsl");

        private static void FarFlashShaders(System.Collections.Generic.List<string[]> into)
        {
            into.Add(new[] { FarFlashRects, "VSFarFlash", "vs_5_0" });
            into.Add(new[] { FarFlashText, "PSFarFlash", "ps_5_0" });
            into.Add(new[] { FarFlashText, "PSFarBolt", "ps_5_0" });
        }

        /// <summary>The planet whose storms there are: its middle, and how far its low ground is from that. False: none, or not known yet.</summary>
        internal static bool StormPlanet(out Vector3D centre, out float low) => RainPlanet(out centre, out low) && low > 1f;
        internal static Vector3D StormCentre => Planets.Now.Sky != null ? Planets.Now.Sky.Centre : Vector3D.Zero;

        // Why it stopped, if it did.
        private static string _farFlashFault = "";

        /// <summary>For the checks: how many flashes there were in the last picture, and how many channels; how many pixels they were drawn over.</summary>
        internal static int FarFlashesDrawn, FarBoltsDrawn;
        internal static double FarFlashPixels;
        /// <summary>For the checks: these flashes and no others.</summary>
        internal static Lightning.FarLight[] TestFarLights;

        private static partial class CloudDraw
        {
            private static FarFlashes _far;
            private static bool _farFailed;

            /// <summary>
            /// Between Lay (on) and Lay (off), with the sky laid over the world: the distant flashes lit just now (CloudDrawFar.cs). They are added to the finished picture, so none is ever in what is kept: not in the
            /// map's photographs, the light volume, the air or the light on the world.
            /// </summary>
            internal static void Distant(Device device, DeviceContext c, Vector3D camera, int width, int height)
            {
                Lightning.FarDrawn = !_farFailed;
                if (_farFailed)
                    return;
                try
                {
                    if (_far == null)
                        _far = new FarFlashes(device);
                    if (_far.Draw(c, camera, ref _laid, width, height, on => _nearRays.Mean(c, _numbers, _mapOn ? _map.FarLight : null, _mapOn ? _map.FarDistance : null, on)))
                        GpuTime.Detail(c, "distant lightning");
                }
                catch (Exception ex)
                {
                    // (The sky is whole without it.)
                    _farFailed = true;
                    _farFlashFault = ex.Message;
                    c.VertexShader.Set(_vs);
                    c.OutputMerger.SetBlendState(_blend);
                    Plugin.Log("Distant lightning stopped: " + ex.Message);
                }
            }

            private static void DistantRelease()
            {
                Dispose(ref _far);
                _farFailed = false;
            }
        }

        private sealed class FarFlashes : IDisposable
        {
            private const int Slot = 9;                                     // (b9: the borders' numbers take it up after this, their own way)
            private const double Reach = 6500.0;                            // FarFlashReach
            // No more of them at once than are over two fifths of the picture together: that is some thirty from two radii, a dozen from one and a half, and a few in a ship among the storms, where the two full lights
            // are too. The rest wait until one is over: each lasts a few tenths of a second. One so near that it alone is over more than that is drawn only while neither of the full lights is lit, and besides
            // the others. (It took all there was, and in a storm the lightning along the horizon went out each time.)
            private const double PicturesMost = 0.4;
            private const int BoltsMost = 2;

            [StructLayout(LayoutKind.Sequential)]
            private struct Numbers
            {
                public fixed float Of[5 * 4 * Lightning.FarMost + 4];
            }

            private readonly VertexShader _rects;
            private readonly PixelShader _light, _bolt;
            private readonly Buffer _numbers;
            private readonly BlendState _adds;
            private readonly Lightning.FarLight[] _lit = new Lightning.FarLight[Lightning.FarMost];
            private Numbers _n;

            public FarFlashes(Device device)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(FarFlashRects, "VSFarFlash", "vs_5_0"))
                    _rects = new VertexShader(device, built.Bytecode);
                using (ShaderBin.Built built = ShaderBin.Compile(FarFlashText, "PSFarFlash", "ps_5_0"))
                    _light = new PixelShader(device, built.Bytecode);
                using (ShaderBin.Built built = ShaderBin.Compile(FarFlashText, "PSFarBolt", "ps_5_0"))
                    _bolt = new PixelShader(device, built.Bytecode);
                _numbers = new Buffer(device, sizeof(Numbers), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
                BlendStateDescription adds = BlendStateDescription.Default();
                adds.RenderTarget[0] = new RenderTargetBlendDescription
                {
                    IsBlendEnabled = true,
                    SourceBlend = BlendOption.One, DestinationBlend = BlendOption.One, BlendOperation = BlendOperation.Add,
                    SourceAlphaBlend = BlendOption.Zero, DestinationAlphaBlend = BlendOption.One, AlphaBlendOperation = BlendOperation.Add,
                    RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue,
                };
                _adds = new BlendState(device, adds);
            }

            // What part of the picture, 0 to 1 across or down, a ball takes up: `aside`, `ahead`: where its middle is; `tan`: half the width of the picture at one metre.
            private static void Span(double aside, double ahead, double wide, double tan, out double from, out double to)
            {
                double off = Math.Sqrt(aside * aside + ahead * ahead);
                from = 0.0;
                to = 1.0;
                if (off <= wide * 1.02)
                    return;
                double middle = Math.Atan2(aside, ahead), half = Math.Asin(wide / off), least = middle - half, most = middle + half;
                if (least >= 1.55 || most <= -1.55)
                {
                    to = 0.0;
                    return;
                }

                from = least <= -1.55 ? 0.0 : Math.Min(Math.Max(Math.Tan(least) / tan * 0.5 + 0.5, 0.0), 1.0);
                to = most >= 1.55 ? 1.0 : Math.Min(Math.Max(Math.Tan(most) / tan * 0.5 + 0.5, 0.0), 1.0);
            }

            private static bool Rect(Vector3 at, double wide, ref Constants data, int width, int height, out Vector4 rect)
            {
                double ahead = -Vector3.Dot(at, Three(data.Back));
                Span(Vector3.Dot(at, Three(data.Right)), ahead, wide, data.Lens.X, out double left, out double right);
                Span(-Vector3.Dot(at, Three(data.Up)), ahead, wide, data.Lens.Y, out double top, out double bottom);
                rect = new Vector4((float)left, (float)top, (float)right, (float)bottom);
                return ahead > -wide && (right - left) * width >= 0.5 && (bottom - top) * height >= 0.5;
            }

            private static Vector3 Three(Vector4 v) => new Vector3(v.X, v.Y, v.Z);

            // Where a place is seen, let down with the far ground: AsDrawn (Sky.cs).
            private static Vector3 Drawn(Vector3 p, ref Constants data)
            {
                float down = data.FarOff.Z;
                if (down <= 0f)
                    return p;
                return p - Vector3.Normalize(p - Three(data.Planet)) * (down * MathHelper.Clamp((p.Length() - 30000f) / 50000f, 0f, 0.8f));
            }

            /// <summary>
            /// After the sky has been laid over the world, with all that laying reads still lent to the pixel stage and the lay's constants in the buffer: the flashes lit just now, added to it.
            /// `shape`: puts the mean light of the cloud round about where the shader finds it (FlashBox.Mean).
            /// </summary>
            public bool Draw(DeviceContext c, Vector3D camera, ref Constants data, int width, int height, Action<bool> shape)
            {
                FarFlashesDrawn = FarBoltsDrawn = 0;
                FarFlashPixels = 0.0;
                int lit = TestFarLights != null ? TestFarLights.Length : Lightning.FarFill(camera, _lit);
                if (lit == 0)
                    return false;
                Lightning.FarLight[] from = TestFarLights ?? _lit;
                float small = Lightning.FarSmall;
                int count = 0, bolts = 0;
                double pictures = 0.0, near = data.FlashAt0.W + data.FlashAt1.W;
                fixed (float* of = _n.Of)
                {
                    Vector4* to = (Vector4*)of;
                    to[5 * Lightning.FarMost] = new Vector4(small, 0f, 0f, 0f);
                    for (int n = 0; n < lit && count < Lightning.FarMost; n++)
                    {
                        Vector3 at = Drawn(Three(from[n].At), ref data), end = Drawn(Three(from[n].To), ref data);
                        bool channel = from[n].To.W >= 0f;
                        double along = channel ? (end - at).Length() : 0.0;
                        if (!Rect(channel ? (at + end) * 0.5f : at, Reach * small + 0.5 * along, ref data, width, height, out Vector4 rect))
                            continue;
                        double part = (rect.Z - rect.X) * (double)(rect.W - rect.Y);
                        if (part > PicturesMost ? near > 0.0 : pictures + part > PicturesMost)
                            continue;
                        if (part > PicturesMost)
                            near = part;
                        else
                            pictures += part;
                        // Its channel, if that is long enough on the picture: from thirty pixels, whole from eighty, and no more than a few at once: each costs as much as five flashes' light. (It is drawn a pixel wide however far off it is, and further off it is the fainter for that.)
                        double off = Math.Max(at.Length(), 1.0), pixels = along / off * height / (2.0 * data.Lens.Y), shown = Math.Min(Math.Max((pixels - 30.0) / 50.0, 0.0), 1.0) * Math.Min(1.0, 30000.0 / off);
                        if (bolts == BoltsMost)
                            shown = 0.0;
                        to[count] = from[n].At;
                        to[Lightning.FarMost + count] = from[n].To;
                        to[2 * Lightning.FarMost + count] = from[n].Hue;
                        to[3 * Lightning.FarMost + count] = new Vector4(from[n].Body.X, from[n].Body.Y, from[n].Body.Z, channel ? (float)shown : 0f);
                        to[4 * Lightning.FarMost + count] = rect;
                        bolts += channel && shown > 0.0 ? 1 : 0;
                        count++;
                    }

                    if (count == 0)
                        return false;
                    c.UpdateSubresource(ref _n, _numbers);
                    shape(true);
                    c.OutputMerger.SetBlendState(_adds);
                    c.VertexShader.Set(_rects);
                    c.VertexShader.SetConstantBuffer(Slot, _numbers);
                    c.PixelShader.SetConstantBuffer(Slot, _numbers);
                    c.PixelShader.Set(_light);
                    c.DrawInstanced(6, count, 0, 0);
                    if (bolts > 0)
                    {
                        // (The channel's own part of the picture, much smaller.)
                        int kept = 0;
                        for (int n = 0; n < count; n++)
                        {
                            Vector4 body = to[3 * Lightning.FarMost + n];
                            if (body.W <= 0f)
                                continue;
                            Vector3 at = Drawn(Three(to[n]), ref data), end = Drawn(Three(to[Lightning.FarMost + n]), ref data);
                            // (Round both its ends, as wide as it and its branches wander.)
                            double wanders = 0.4 * (end - at).Length();
                            if (!Rect(at, wanders, ref data, width, height, out Vector4 a) & !Rect(end, wanders, ref data, width, height, out Vector4 b))
                                continue;
                            var rect = new Vector4(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.Z, b.Z), Math.Max(a.W, b.W));
                            to[kept] = to[n];
                            to[Lightning.FarMost + kept] = to[Lightning.FarMost + n];
                            to[2 * Lightning.FarMost + kept] = to[2 * Lightning.FarMost + n];
                            to[3 * Lightning.FarMost + kept] = body;
                            to[4 * Lightning.FarMost + kept++] = rect;
                        }

                        if (kept > 0)
                        {
                            c.UpdateSubresource(ref _n, _numbers);
                            c.PixelShader.Set(_bolt);
                            c.DrawInstanced(6, kept, 0, 0);
                        }

                        FarBoltsDrawn = kept;
                    }
                }

                shape(false);
                c.PixelShader.SetConstantBuffer(Slot, null);
                c.VertexShader.SetConstantBuffer(Slot, null);
                c.VertexShader.Set(_vs);
                c.OutputMerger.SetBlendState(_blend);
                FarFlashesDrawn = count;
                FarFlashPixels = (pictures + (data.FlashAt0.W + data.FlashAt1.W > 0f ? 0.0 : near)) * width * height;
                return true;
            }

            public void Dispose()
            {
                _rects?.Dispose();
                _light?.Dispose();
                _bolt?.Dispose();
                _numbers?.Dispose();
                _adds?.Dispose();
            }
        }
    }
}
