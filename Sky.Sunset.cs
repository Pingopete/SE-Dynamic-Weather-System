using System;
using System.Globalization;
using System.IO;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        // Sky.Picture only. Bit 1 changes the weather rate, bit 2 lowers the sun.
        // TestExcursion is a round trip (one-way metres) on a great circle. The
        // receiver stays at TestRelief above the original foot, even off screen.
        public static float TestSunset = 0f, TestSunEnd = -2f, TestExcursion = 0f;

        private sealed class SunsetProbe : IDisposable
        {
            private readonly Vector3 _foot, _axis, _horizon;
            private readonly float _low;
            private readonly int _shots;
            private readonly StreamWriter _rows;
            private readonly Buffer _site;
            private readonly PixelShader _shade, _surface;
            private int _shot, _started, _published;
            private Vector3 _building, _shown;
            private double _dt, _arc;
            private float _angle, _rate;
            public double Clock { get; private set; } = TestSceneClock;

            // Use the same cloud lookup and the four offsets in PSShade. A
            // single world location has no screen footprint, so use 1 metre.
            private const string Site = @"
cbuffer FixedReceiver : register(b9) { float4 summit; };
";
            private const string Shadow = Site + @"
float4 PSFixedShadow(float4 pixel : SV_Position) : SV_Target
{
    float3 p = planet.xyz + summit.xyz * summit.w;
    float mapped;
    float distant = ShadeFar(p, 1.0, mapped);
    float local = Passes(ShadeAt(p, 10, true, (floor(pixel.x) + 0.5) * 0.25));
    return float4(mapped, local, distant, lerp(local, distant, mapped));
}";
            private const string Surface = Site + @"
float4 PSFixedLight(float4 pixel : SV_Position) : SV_Target
{
    float3 rel = summit.xyz * summit.w;
    float3 p = wsWorldCentre.xyz + rel;
    if (pixel.x < 1.0)
        return float4(WS_Cover(summit.xyz, summit.w), wsWeather.w);
    float3 up, sky, groundLight;
    float day;
    bool valid = WS_LocalSky(p, true, up, sky, groundLight, day);
    float3 direct = WS_SurfaceSun(p, 0.0, true) * max(dot(summit.xyz, wsWorldSun.xyz), 0.0);
    const float3 y = float3(0.2126, 0.7152, 0.0722);
    return float4(dot(sky, y), dot(direct, y), dot(WS_LocalFlash(p, summit.xyz), y), valid ? 1.0 : 0.0);
}";

            public SunsetProbe(Device device, string path, Vector3 foot, Vector3 right, float low, int shots)
            {
                if (TestExcursion > 0f && (TestFlight > 0f || TestMove != 0f || TestSide != 0f || TestPan != 0f))
                    throw new ArgumentException("Use one camera path per sunset sequence.");
                _shots = shots;
                _low = low;
                _foot = foot;
                _axis = Vector3.Normalize(Vector3.Cross(foot, right));
                float aside = MathHelper.ToRadians(TestSunAside);
                _horizon = right * (float)Math.Sin(aside) + Vector3.Cross(foot, right) * (float)Math.Cos(aside);
                try
                {
                    using (var built = ShaderBin.Compile(NewText + Shadow, "PSFixedShadow", "ps_5_0"))
                        _shade = new PixelShader(device, built.Bytecode);
                    using (var built = ShaderBin.Compile(ShaderText.Get("WorldSun.hlsli") + ShaderText.Get("SurfaceSun.hlsli") + Surface, "PSFixedLight", "ps_5_0"))
                        _surface = new PixelShader(device, built.Bytecode);
                    _site = new Buffer(device, 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
                    var site = new Vector4(foot, low + TestRelief);
                    device.ImmediateContext.UpdateSubresource(ref site, _site);
                    _rows = new StreamWriter(path + ".sun.csv") { AutoFlush = true };
                    _rows.WriteLine("shot,mode,rate,dt,clock,drawn,sunDeg,arcM,volumeRho,volumeAge,volumeError,mapMask,map0Age,map1Age,map2Age,map3Age,farWeight,nearPass,farPass,pass,skyPass,scatter,beam,localEV,eyeEV,flash0,flash1,skyY,sunY,totalY");
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public float Step(int shot, double seconds, ref Vector3 sun)
            {
                _shot = shot;
                _dt = seconds;
                double part = (double)shot / _shots;
                _rate = ((int)TestSunset & 1) == 0 ? 0f : part >= 0.125 && part < 0.5 ? 120f : part >= 0.625 && part < 0.75 ? 0f : 1f;
                // Integrate only the interval arriving at this frame. Neither
                // warm-up nor a speed change can rescale elapsed weather time.
                if (shot > 0)
                    Clock += seconds * _rate;
                double sweep = ((int)TestSunset & 2) == 0 ? 0.0 : Math.Max(0.0, Math.Min(1.0, (part - 0.125) / 0.625));
                _angle = MathHelper.Lerp(TestSunUp, TestSunEnd, (float)sweep);
                float angle = MathHelper.ToRadians(_angle);
                sun = Vector3.Normalize(_foot * (float)Math.Sin(angle) + _horizon * (float)Math.Cos(angle));
                _arc = TestExcursion * Math.Max(0.0, 1.0 - Math.Abs(2.0 * shot / (_shots - 1) - 1.0));
                return _rate;
            }

            public void Move(float height, ref Vector3 gone, ref Vector3 forward, ref Vector3 right, ref Vector3 up)
            {
                float angle = (float)(_arc / _low);
                gone = (TurnedAbout(_foot, _axis, angle) - _foot) * (_low + height);
                forward = TurnedAbout(forward, _axis, angle);
                right = TurnedAbout(right, _axis, angle);
                up = TurnedAbout(up, _axis, angle);
            }

            public void BeginVolume(Vector3 sun) { _started = _shot; _building = sun; }
            public void ShowVolume() { _published = _started; _shown = _building; }

            public void Measure(Device device, DeviceContext context, int wide, int tall)
            {
                var data = _testData;
                if (!_volGood || !CloudMaps.Ready || LightCopy == null || _recData.On.W < 0.5f)
                    throw new InvalidOperationException("Sunset check needs the light record, cloud maps, light volume and PSLets.");
                var sun = new Vector3(data.Sun.X, data.Sun.Y, data.Sun.Z);
                var ps = context.PixelShader;
                context.UpdateSubresource(ref data, _constants);
                context.OutputMerger.SetBlendState(null);
                context.VertexShader.Set(_vs);
                ps.SetConstantBuffer(0, _constants);
                ps.SetConstantBuffer(9, _site);
                ps.SetShaderResource(2, _puffView);
                ps.SetShaderResource(10, _blueView);
                ps.SetShaderResource(28, VolView[_volNow]);
                CloudMaps.Bind(ps);
                CloudShade.BindForSun(context, data.Sun);
                float[] shade = Drawn(device, context, _shade, 4, 1, null);
                CloudShade.Unbind(ps);
                for (int c = 0; c < 4; c++)
                    shade[c] = 0.25f * (shade[c] + shade[4 + c] + shade[8 + c] + shade[12 + c]);

                // A unit white source, with no terrain flattening. Record linear
                // irradiance before the game's material, tone and exposure passes.
                // NewPack moves planet.w down to the weather floor. The surface
                // lookup needs the original low radius and adds SlabLow itself.
                var centre = data.Planet;
                centre.W = _low;
                SetSurfaceLight(device, context, centre, new Vector4(sun, data.TuneF.X), Vector4.One, 0f);
                float[] surface = Drawn(device, context, _surface, 2, 1, null);
                ps.SetConstantBuffer(9, null);
                ps.SetConstantBuffer(13, null);
                ps.SetShaderResource(120, null);
                ps.SetShaderResource(121, null);
                ps.SetSampler(13, null);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                if (surface[3] < 0.5f || surface[7] < 0.5f)
                    throw new InvalidOperationException("Missing receiver lighting.");

                double error = 360.0 / Math.PI * Math.Asin(Math.Min(1.0, 0.5 * (sun - _shown).Length()));
                double along = Math.Atan2(Vector3.Cross(_foot, _volUp).Length(), Vector3.Dot(_foot, _volUp)) * (_low + CloudMaps.SlabLow);
                double rho = _volSpread > 0f ? Math.Log(1.0 + along / _volBend) * _volSpread
                    : along / (along + _volBend) * (1.0 + _volBend / _volRange);
                int mask = 0;
                var age = new int[CloudShade.Maps];
                for (int k = 0; k < age.Length; k++)
                {
                    age[k] = CloudShade.PictureAge(k, out bool usable);
                    if (usable) mask |= 1 << k;
                }
                float local = LightCopy.Read(TestRelief / data.TuneF.X, Vector3.Dot(_foot, sun), 2).W * _recData.On.Y;
                float beam = surface[5] * shade[3];
                double[] values = { _shot, TestSunset, _rate, _dt, Clock, CloudMaps.DrawnClock, _angle, _arc, rho, _shot - _published,
                    error, mask, age[0], age[1], age[2], age[3], shade[0], shade[1], shade[2], shade[3], surface[0], surface[1], surface[2],
                    local, _recData.On.Z, data.FlashAt0.W, data.FlashAt1.W, surface[4], beam, surface[4] + beam + surface[6] };
                _rows.WriteLine(string.Join(",", Array.ConvertAll(values, x => x.ToString("R", CultureInfo.InvariantCulture))));
            }

            public void Dispose()
            {
                _rows?.Dispose();
                _site?.Dispose();
                _shade?.Dispose();
                _surface?.Dispose();
            }
        }
    }
}
