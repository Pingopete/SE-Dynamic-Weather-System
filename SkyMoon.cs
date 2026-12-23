using System;
using System.Collections.Generic;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // What cloud and hills leave of the light of a planet or a moon at night (Shaders\MoonCloud.hlsl), for the shadows it throws
    // (MoonShadow.cs). The same way as Shadow does it for the sun, with the moon in the sun's place, and without the light volume.
    internal static unsafe partial class Sky
    {
        // Two by turns: the one that is drawn and the last one, which three pixels in four are taken over from.
        private static readonly Texture2D[] MoonClouds = new Texture2D[2];
        private static readonly RenderTargetView[] MoonCloudTargets = new RenderTargetView[2];
        private static readonly ShaderResourceView[] MoonCloudViews = new ShaderResourceView[2];
        private static Buffer _moonCloudConstants;
        private static int _moonCloudNow, _moonCloudTurn;
        private static bool _moonCloudKept;         // the last one is there to go by
        private static bool _moonCloudHills;
        private static Vector3 _moonCloudWay, _moonCloudPlanet;
        private static double _moonCloudClock;
        private static long _moonCloudAt;
        private static MoonCloudWas _moonCloudWas;

        /// <summary>One pixel of the picture to so many of the game's each way. Must match the squares of MoonShadow.hlsl.</summary>
        internal const int MoonCloudStep = 4;

        /// <summary>For the checks: 1 = every pixel is worked out in every frame.</summary>
        internal static float TestMoonCloudWhole = 0f;

        private struct MoonCloudWas
        {
            public Vector4 Right, Up, Back, Went, Turn;
        }

        // Nothing is taken over from the last picture if since then the moon has turned by more than this (radians: a day of some three minutes at sixty frames a second), the weather's clock gone on by
        // so many seconds, the camera gone so many metres, or if it was drawn longer ago than this (seconds).
        // (The clock: squares of different ages lie side by side, and with Time speed turned up the edge of a cloud's shadow would stand in steps. So it is no more than a few metres of the wind's way.)
        private const double MoonCloudTurned = 0.0006, MoonCloudClocked = 0.07, MoonCloudGone = 1000.0, MoonCloudOld = 0.25;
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
        /// Works it out for the picture `depth` is of, a quarter as wide, and plays it into `game`. Null while there is no weather to ask (a moon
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

                int smallWide = (wide + MoonCloudStep - 1) / MoonCloudStep, smallTall = (tall + MoonCloudStep - 1) / MoonCloudStep;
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

            if (MoonClouds[0] == null || smallWide != _moonCloudWide || smallTall != _moonCloudTall)
            {
                MoonCloudPictures();
                for (int n = 0; n < 2; n++)
                    Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out MoonClouds[n], out MoonCloudTargets[n], out MoonCloudViews[n]);
                _moonCloudWide = smallWide;
                _moonCloudTall = smallTall;
            }

            if (_moonCloudConstants == null)
                _moonCloudConstants = GpuMemory.Made(new Buffer(device, sizeof(MoonCloudWas), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "Sky.moonCloudConstants");

            // Can the last picture be gone by, and from where was it seen?
            long at = System.Diagnostics.Stopwatch.GetTimestamp();
            var way = new Vector3(data.Sun.X, data.Sun.Y, data.Sun.Z);
            var planet = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z);
            double clock = Conditions.TryClock(at, out _, out double told) ? told : 0.0;
            Vector3 went = _moonCloudPlanet - planet;
            bool kept = _moonCloudKept && hills == _moonCloudHills && TestMoonCloudWhole < 0.5f
                && (at - _moonCloudAt) / (double)System.Diagnostics.Stopwatch.Frequency < MoonCloudOld
                && (way - _moonCloudWay).LengthSquared() < MoonCloudTurned * MoonCloudTurned
                && Math.Abs(clock - _moonCloudClock) < MoonCloudClocked && went.LengthSquared() < MoonCloudGone * MoonCloudGone;
            _moonCloudKept = false;         // (until this one is handed over)
            _moonCloudTurn = (_moonCloudTurn + 1) & 3;
            MoonCloudWas was = _moonCloudWas;
            was.Went = new Vector4(went, kept ? 1f : 0f);
            was.Turn = new Vector4((0x2130 >> (4 * _moonCloudTurn)) & 3, 15f, 0f, 0f);      // (with 7, a turning view had single pixels come of age between two turns of their square, and each stood out as a dot)
            int now = 1 - _moonCloudNow;

            MoonCloudDrawn(_shadeContext, game, depth, ref data, was, hills, _moonCloudShader, MoonCloudTargets[now], MoonCloudViews[1 - now], smallWide, smallTall);
            _moonCloudNow = now;
            _moonCloudWas = new MoonCloudWas
            {
                Right = new Vector4(data.Right.X, data.Right.Y, data.Right.Z, data.Lens.X), Up = new Vector4(data.Up.X, data.Up.Y, data.Up.Z, data.Lens.Y), Back = new Vector4(data.Back.X, data.Back.Y, data.Back.Z, 0f),
            };
            _moonCloudWay = way;
            _moonCloudPlanet = planet;
            _moonCloudClock = clock;
            _moonCloudHills = hills;
            _moonCloudAt = at;
            _moonCloudKept = true;
            return MoonCloudViews[now];
        }

        private static void MoonCloudDrawn(DeviceContext context, DeviceContext game, ShaderResourceView depth, ref Constants data, MoonCloudWas was, bool hills, PixelShader shader, RenderTargetView target, ShaderResourceView last, int smallWide, int smallTall)
        {
            // (The volume of light is the sun's, and is not bound here: without its measures the cloud itself is asked.)
            data.VolUp = data.VolEast = data.VolNorth = data.VolFill = Vector4.Zero;
            data.Shift = new Vector4(hills ? 1f : 0f, 0f, 1f / smallWide, 1f / smallTall);

            try
            {
                context.UpdateSubresource(ref data, _shadeConstants);
                context.UpdateSubresource(ref was, _moonCloudConstants);
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.InputAssembler.InputLayout = null;
                context.VertexShader.Set(_vs);
                context.Rasterizer.State = _raster;
                context.Rasterizer.SetViewport(0, 0, smallWide, smallTall);
                context.OutputMerger.SetDepthStencilState(_noDepth);
                context.OutputMerger.SetBlendState(null);
                context.OutputMerger.SetRenderTargets(target);
                PixelShaderStage stage = context.PixelShader;
                stage.SetConstantBuffer(0, _shadeConstants);
                stage.SetConstantBuffer(3, _moonCloudConstants);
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
                stage.SetShaderResource(120, last);
                CloudMaps.Bind(stage);      // (as the last frame's drawing left them)
                stage.Set(shader);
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
        }

        private static void MoonCloudPictures()
        {
            for (int n = 0; n < 2; n++)
            {
                Dispose(ref MoonCloudViews[n]);
                Dispose(ref MoonCloudTargets[n]);
                Dispose(ref MoonClouds[n]);
            }

            _moonCloudKept = false;
        }

        private static float[] _moonCloudFields;

        /// <summary>
        /// For the pictures outside the game: the same pass with the sun itself for the moon, as it is joined for the laying, held against the pass as it was first made (WS_MOON_CLOUD_WAS:
        /// tools\moon-cloud-was.hlsl): half as wide as the picture, and every pixel worked out in every frame. To be asked in every frame of a moving picture: what is taken over goes by the frame before.
        /// </summary>
        private static string MoonCloudBeside(Device device, DeviceContext context, ShaderResourceView depth, Constants data, int wide, int tall, bool last)
        {
            int smallWide = (wide + MoonCloudStep - 1) / MoonCloudStep, smallTall = (tall + MoonCloudStep - 1) / MoonCloudStep, wasWide = (wide + 1) / 2, wasTall = (tall + 1) / 2;
            Constants now = data;
            _moonCloudAt = System.Diagnostics.Stopwatch.GetTimestamp();     // (a picture outside the game takes its time: as if the last had been a frame ago)
            MoonCloudLaid(device, context, depth, ref now, true, smallWide, smallTall);
            float[] ours = MoonCloudNumbers(device, context, MoonClouds[_moonCloudNow], smallWide, smallTall);
            Texture2D was = null;
            RenderTargetView wasTarget = null;
            ShaderResourceView wasView = null;
            PixelShader wasShader = null;
            try
            {
                using (ShaderBin.Built built = ShaderBin.Compile(NewText + "\n" + System.IO.File.ReadAllText(Environment.GetEnvironmentVariable("WS_MOON_CLOUD_WAS")), "PSMoonCloud", "ps_5_0"))
                    wasShader = new PixelShader(device, built.Bytecode);
                Target(device, wasWide, wasTall, Format.R16G16B16A16_Float, out was, out wasTarget, out wasView);
                Constants then = data;
                Action first = () => MoonCloudDrawn(_shadeContext, context, depth, ref then, default(MoonCloudWas), true, wasShader, wasTarget, null, wasWide, wasTall);
                first();
                float[] theirs = MoonCloudNumbers(device, context, was, wasWide, wasTall);
                double apart = 0.0, most = 0.0, mean = 0.0, meanWas = 0.0;
                int count = 0, over = 0, carried = 0;
                var fields = new float[smallWide * smallTall * 2];
                for (int n = 0; n < fields.Length; n++)
                    fields[n] = -1f;
                for (int y = 0; y < smallTall; y++)
                {
                    for (int x = 0; x < smallWide; x++)
                    {
                        float mine = ours[(y * smallWide + x) * 4 + 2];
                        if (mine <= 0f)
                            continue;
                        double sum = 0.0, total = 0.0, old = 0.0, olds = 0.0;
                        for (int k = 0; k < 9; k++)
                        {
                            int bx = k % 3 - 1, by = k / 3 - 1, n = (MathHelper.Clamp(y + by, 0, smallTall - 1) * smallWide + MathHelper.Clamp(x + bx, 0, smallWide - 1)) * 4;
                            if (ours[n + 2] <= 0f)
                                continue;
                            double other = (ours[n + 2] - mine) / (0.0125 + 0.045 * mine), w = (bx == 0 ? 2 : 1) * (by == 0 ? 2 : 1) / (1.0 + other * other);
                            sum += ours[n] * ours[n + 1] * w;
                            total += w;
                        }

                        for (int k = 0; k < 4; k++)
                        {
                            int n = (Math.Min(y * 2 + (k >> 1), wasTall - 1) * wasWide + Math.Min(x * 2 + (k & 1), wasWide - 1)) * 4;
                            if (theirs[n + 2] <= 0f)
                                continue;
                            old += theirs[n] * theirs[n + 1];
                            olds++;
                        }

                        if (olds < 4)
                            continue;
                        count++;
                        carried += ours[(y * smallWide + x) * 4 + 3] > 0.5f ? 1 : 0;
                        double off = Math.Abs(sum / total - old / olds);
                        fields[(y * smallWide + x) * 2] = (float)(sum / total);
                        fields[(y * smallWide + x) * 2 + 1] = (float)(old / olds);
                        mean += sum / total;
                        meanWas += old / olds;
                        apart += off;
                        most = Math.Max(most, off);
                        over += off > 0.05 ? 1 : 0;
                    }
                }

                count = Math.Max(count, 1);
                string said = string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  cloud before the moon, over {0} squares of ground: {1:0.0000} let through, {2:0.0000} as it was; apart by {3:0.0000} on average, {4:0.000} at most, {5:0.00} % by more than 0.05; {6:0.0} % taken over from the last frame",
                    count, mean / count, meanWas / count, apart / count, most, 100.0 * over / count, 100.0 * carried / count);
                if (_moonCloudFields != null && _moonCloudFields.Length == fields.Length)
                {
                    // (How much each of the two changes from one frame to the next, by itself.)
                    var moved = new double[2];
                    var much = new int[2];
                    int both = 0;
                    for (int n = 0; n < fields.Length; n += 2)
                    {
                        if (fields[n] < 0f || _moonCloudFields[n] < 0f)
                            continue;
                        both++;
                        for (int k = 0; k < 2; k++)
                        {
                            float change = Math.Abs(fields[n + k] - _moonCloudFields[n + k]);
                            moved[k] += change;
                            much[k] += change > 0.1f ? 1 : 0;
                        }
                    }

                    both = Math.Max(both, 1);
                    said += string.Format(System.Globalization.CultureInfo.InvariantCulture, "; from the last frame it moved by {0:0.00000}, as it was by {1:0.00000}, and by more than 0.1 in {2:0.000} % and {3:0.000} %", moved[0] / both, moved[1] / both, 100.0 * much[0] / both, 100.0 * much[1] / both);
                }

                _moonCloudFields = last ? null : fields;
                string out_ = Environment.GetEnvironmentVariable("WS_MOON_CLOUD_OUT");
                if (last && !string.IsNullOrEmpty(out_))
                {
                    var bytes = new byte[fields.Length];
                    for (int n = 0; n < bytes.Length; n++)
                        bytes[n] = (byte)MathHelper.Clamp(fields[n] < 0f ? 0f : 20f + 235f * fields[n], 0f, 255f);
                    System.IO.File.WriteAllBytes(out_, bytes);
                }

                if (last && TestHardware > 0.5f)
                {
                    float whole = TestMoonCloudWhole;
                    said += "; card time " + MoonCheck.Time(device, context, () => MoonCloudLaid(device, context, depth, ref now, true, smallWide, smallTall));
                    TestMoonCloudWhole = 1f;
                    said += ", all of it " + MoonCheck.Time(device, context, () => MoonCloudLaid(device, context, depth, ref now, true, smallWide, smallTall)) + ", as it was " + MoonCheck.Time(device, context, first) + " for a picture of " + wide + " by " + tall;
                    TestMoonCloudWhole = whole;
                }

                return said;
            }
            finally
            {
                wasView?.Dispose();
                wasTarget?.Dispose();
                was?.Dispose();
                wasShader?.Dispose();
            }
        }

        private static float[] MoonCloudNumbers(Device device, DeviceContext context, Texture2D from, int wide, int tall)
        {
            Texture2DDescription d = from.Description;
            d.Usage = ResourceUsage.Staging;
            d.BindFlags = BindFlags.None;
            d.CpuAccessFlags = CpuAccessFlags.Read;
            var numbers = new float[wide * tall * 4];
            using (var back = new Texture2D(device, d))
            {
                context.CopyResource(from, back);
                SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < tall; y++)
                    for (int x = 0; x < wide * 4; x++)
                        numbers[y * wide * 4 + x] = FromHalf(((ushort*)((byte*)box.DataPointer + y * box.RowPitch))[x]);
                context.UnmapSubresource(back, 0);
            }

            return numbers;
        }

        private static void MoonCloudRelease()
        {
            MoonCloudPictures();
            Dispose(ref _moonCloudConstants);
            Dispose(ref _moonCloudShader);
            _moonCloudMaking = null;
        }
    }
}
