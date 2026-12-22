using System;
using System.Collections.Generic;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // What cloud and hills leave of the light of a planet or a moon at night (Shaders\MoonCloud.hlsl), for the shadows it throws
    // (MoonShadow.cs). The same way as Shadow does it for the sun, with the moon in the sun's place, and without the light volume.
    internal static unsafe partial class Sky
    {
        private static Texture2D _moonCloud;
        private static RenderTargetView _moonCloudTarget;
        private static ShaderResourceView _moonCloudView;
        private static PixelShader _moonCloudShader;
        private static System.Threading.Tasks.Task _moonCloudMaking;
        private static int _moonCloudWide, _moonCloudTall;

        private static string MoonCloudText => NewText + "\n" + ShaderText.Get("MoonCloud.hlsl");

        internal static void MoonShaders(List<string[]> into)
        {
            into.Add(new[] { MoonCloudText, "PSMoonCloud", "ps_5_0" });
            MoonShadow.Shaders(into);
            FlashGrid.Shaders(into);
        }

        /// <summary>
        /// Works it out for the picture `depth` is of, half as wide, and plays it into `game`. Null while there is no weather to ask (a moon
        /// without air, the cloud drawing stopped or not yet set up): the shadow then goes without cloud and far hills. `hills`: ask about them.
        /// </summary>
        internal static ShaderResourceView MoonCloud(Device device, DeviceContext game, ShaderResourceView depth, Vector3 moon, Matrix view, Matrix projection, int wide, int tall, bool hills)
        {
            if (Faults.Clouds.Stopped || !WeatherState.SkyModel || WeatherState.SkyShow != 0 || InPlanetsSky(Planets.Now) || FarPlanets.Ours <= 0f)
                return null;

            lock (Gate)
            {
                if (!ReferenceEquals(device, _device) || _puffView == null || _shadeContext == null)
                    return null;
                int version = -1;
                if (!WeatherMap.Read(null, ref version, out Vector3D centre, out float groundRadius, out float lowRadius, out Vector3 sun))
                    return null;
                if (_moonCloudMaking == null)
                {
                    _moonCloudMaking = System.Threading.Tasks.Task.Run(() =>
                    {
                        string failed = ShaderBin.CompileEach(new List<string[]> { new[] { MoonCloudText, "PSMoonCloud", "ps_5_0" } });
                        if (failed != null)
                            throw new InvalidOperationException(failed);
                    });
                }

                if (!_moonCloudMaking.IsCompleted)
                    return null;
                if (_moonCloudMaking.IsFaulted)
                {
                    string failed = _moonCloudMaking.Exception?.GetBaseException().Message;
                    _moonCloudMaking = null;
                    throw new InvalidOperationException("the shader for cloud before the moon would not build: " + failed);
                }

                int smallWide = (wide + 1) / 2, smallTall = (tall + 1) / 2;
                Vector3D camera = ShelterFeed.CameraNow;
                Frame frame = GameFrame(centre, camera, groundRadius, lowRadius, moon, view, projection);
                frame.ShadowOnly = true;
                Constants data = Pack(Resolved.Fresh(), ref frame, null);
                Surroundings(ref data, camera);
                NewPack(Resolved.Now, ref data, false);
                return MoonCloudLaid(device, game, depth, ref data, hills, smallWide, smallTall);
            }
        }

        private static ShaderResourceView MoonCloudLaid(Device device, DeviceContext game, ShaderResourceView depth, ref Constants data, bool hills, int smallWide, int smallTall)
        {
            if (_moonCloudShader == null)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(MoonCloudText, "PSMoonCloud", "ps_5_0"))
                    _moonCloudShader = new PixelShader(device, built.Bytecode);
            }

            if (_moonCloud == null || smallWide != _moonCloudWide || smallTall != _moonCloudTall)
            {
                Dispose(ref _moonCloudView);
                Dispose(ref _moonCloudTarget);
                Dispose(ref _moonCloud);
                Target(device, smallWide, smallTall, Format.R8G8B8A8_UNorm, out _moonCloud, out _moonCloudTarget, out _moonCloudView);
                _moonCloudWide = smallWide;
                _moonCloudTall = smallTall;
            }

            // (The volume of light is the sun's, and is not bound here: without its measures the cloud itself is asked.)
            data.VolUp = data.VolEast = data.VolNorth = data.VolFill = Vector4.Zero;
            data.Shift = new Vector4(hills ? 1f : 0f, 0f, 1f / smallWide, 1f / smallTall);

            DeviceContext context = _shadeContext;
            try
            {
                context.UpdateSubresource(ref data, _shadeConstants);
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.InputAssembler.InputLayout = null;
                context.VertexShader.Set(_vs);
                context.Rasterizer.State = _raster;
                context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                context.OutputMerger.SetDepthStencilState(_noDepth);
                context.OutputMerger.SetBlendState(null);
                context.OutputMerger.SetRenderTargets(_moonCloudTarget);
                PixelShaderStage stage = context.PixelShader;
                stage.SetConstantBuffer(0, _shadeConstants);
                stage.SetSampler(0, _round);
                stage.SetSampler(1, _exact);
                stage.SetSampler(2, _tile);
                stage.SetSampler(3, _smooth);
                stage.SetShaderResource(0, _mapView);
                stage.SetShaderResource(1, depth);
                stage.SetShaderResource(2, _puffView);
                stage.SetShaderResource(9, _liftView);
                stage.SetShaderResource(10, _blueView);
                stage.SetShaderResource(26, _keptView);
                stage.SetShaderResource(27, _nearView);
                CloudMaps.Bind(stage);      // (as the last frame's drawing left them)
                stage.Set(_moonCloudShader);
                context.Draw(3, 0);
                context.ClearState();
                using (CommandList commands = context.FinishCommandList(false))
                {
                    GpuTime.Open(game);
                    game.ExecuteCommandList(commands, true);
                    GpuTime.Close(game, "cloud and hills before the moon");
                }
            }
            catch
            {
                // (Whatever was already recorded is thrown away: this context is the sun's cloud shadow's too.)
                try
                {
                    context.ClearState();
                    using (context.FinishCommandList(false)) { }
                }
                catch { }

                throw;
            }

            return _moonCloudView;
        }

        /// <summary>
        /// For the pictures outside the game: the same pass with the sun itself for the moon, held against the sun's own cloud shadow (`shade`, what PSShade
        /// laid in the small picture, each pixel 1 less what gets through and 1 where there is ground). They go by different numbers of looks along
        /// the way, so they are near one another and not the same.
        /// </summary>
        private static string MoonCloudBeside(Device device, DeviceContext context, ShaderResourceView depth, Constants data, float[] shade, int smallWide, int smallTall)
        {
            Constants timed = data;
            MoonCloudLaid(device, context, depth, ref data, true, smallWide, smallTall);
            Texture2DDescription d = _moonCloud.Description;
            d.Usage = ResourceUsage.Staging;
            d.BindFlags = BindFlags.None;
            d.CpuAccessFlags = CpuAccessFlags.Read;
            using (var back = new Texture2D(device, d))
            {
                context.CopyResource(_moonCloud, back);
                SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                double apart = 0.0, suns = 0.0, moons = 0.0, hill = 0.0;
                int count = 0, ground = 0;
                // (Blocks of two by two, as the laying joins them.)
                for (int y = 0; y + 1 < smallTall; y += 2)
                {
                    for (int x = 0; x + 1 < smallWide; x += 2)
                    {
                        double a = 0.0, b = 0.0, h = 0.0;
                        int have = 0, wanted = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            int px = x + (k & 1), py = y + (k >> 1);
                            byte* pixel = (byte*)box.DataPointer + py * box.RowPitch + px * 4;
                            if (shade[(py * smallWide + px) * 2 + 1] > 0.5f)
                            {
                                wanted++;
                                a += 1.0 - shade[(py * smallWide + px) * 2];
                            }

                            if (pixel[2] > 127)
                            {
                                have++;
                                b += pixel[0] / 255.0;
                                h += pixel[1] / 255.0;
                            }
                        }

                        ground += wanted != have ? 1 : 0;
                        if (wanted < 4 || have < 4)
                            continue;
                        count++;
                        suns += a / 4;
                        moons += b / 4;
                        hill += h / 4;
                        apart += Math.Abs(a - b) / 4;
                    }
                }

                context.UnmapSubresource(back, 0);
                count = Math.Max(count, 1);
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "\n  cloud before the moon, with the sun for the moon, over {0} blocks of ground: it lets {1:0.000} through where the sun's own pass lets {2:0.000}, {3:0.0000} apart on average; hills let {4:0.000} by; {5} blocks where the two do not agree what is ground",
                    count, moons / count, suns / count, apart / count, hill / count, ground)
                    + (TestHardware > 0.5f ? "; card time " + MoonCheck.Time(device, context, () => MoonCloudLaid(device, context, depth, ref timed, true, smallWide, smallTall)) + " for " + smallWide + " by " + smallTall : "");
            }
        }

        // The numbers of a picture that holds two halves a pixel.
        private static float[] ReadPairs(Device device, DeviceContext context, Texture2D from, int wide, int tall)
        {
            float[] packed = ReadNumbers(device, context, from, wide, tall);
            var pairs = new float[packed.Length * 2];
            fixed (float* numbers = packed)
            {
                for (int n = 0; n < packed.Length; n++)
                {
                    Vector2 both = new VRageMath.PackedVector.HalfVector2 { PackedValue = ((uint*)numbers)[n] }.ToVector2();
                    pairs[n * 2] = both.X;
                    pairs[n * 2 + 1] = both.Y;
                }
            }

            return pairs;
        }

        private static void MoonCloudRelease()
        {
            Dispose(ref _moonCloudView);
            Dispose(ref _moonCloudTarget);
            Dispose(ref _moonCloud);
            Dispose(ref _moonCloudShader);
            _moonCloudMaking = null;
        }
    }
}
