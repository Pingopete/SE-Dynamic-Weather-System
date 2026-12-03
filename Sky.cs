using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Matrix = VRageMath.Matrix;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;
using MathHelper = VRageMath.MathHelper;

namespace WeatherSurfaces
{
    /// <summary>
    /// Draws the weather model's map (WeatherMap.cs) as clouds with depth: a slab of air round the
    /// planet, from the cloud base up, in which the line of sight of each pixel is walked in steps.
    ///
    /// How much cloud there is at a spot comes from the map (cloud amount, rain, wind) and from a
    /// small block of lumpy noise that repeats through space: where the map has a little cloud only
    /// the strongest lumps show, as separate heaps; where it has a lot they join into a sheet; where
    /// it rains the cloud stands the full depth of the slab and is thicker. The noise is carried
    /// along by the map's wind.
    ///
    /// Each step that is in cloud looks towards the sun through the cloud to see how much light
    /// gets there, so cloud is bright on the sunward side and grey underneath and in its folds.
    ///
    /// With a field of the model chosen to look at instead of cloud, that field is drawn flat on
    /// the sphere of the cloud base, in false colour.
    ///
    /// Drawn over the finished picture of the world, before the game works out exposure, like the
    /// visor (and before it). It stops at the ground, and at anything solid nearer than itself.
    /// </summary>
    internal static unsafe class Sky
    {
        private const string ShaderSource = @"
cbuffer Sky : register(b0)
{
    float4 planet;      // xyz = the planet's middle from the camera, w = the radius of the cloud base
    float4 ground;      // x = the radius below which is ground, y = brightness, z = which field to show (0 = cloud), w = how dense
    float4 sun;         // xyz = towards the sun, w = how far through its round the drifting of the lumps is
    float4 lens;        // xy = tangent of half the field of view, z and w = the two numbers that turn depth into distance
    float4 right;       // the camera's axes in the world
    float4 up;
    float4 back;
    float4 more;        // x = depth of the slab in metres, y = steps, z = unused, w = metres the lumps are carried per m/s of wind
    float4 tuneA;       // x = size of the lumps in metres, y = size of the wisps, z = how much the wisps eat the edges, w = how much the lumps gather in groups
    float4 tuneB;       // x = cover for the cloud on the map, y = how tall fair-weather cloud is (share of the depth), z = how fast it rises with the weather, w = share of rounded billows in the lumps
    float4 tuneC;       // x = swirl, y = light on the underside
};

Texture2D<float4> Map : register(t0);
Texture2D<float> Depth : register(t1);
Texture3D<float4> Puff : register(t2);  // r = soft noise, g = rounded billows, b = fine wisps, a = more soft noise; repeats
SamplerState Round : register(s0);      // repeats round the planet, stops at the poles
SamplerState Exact : register(s1);
SamplerState Tile : register(s2);

struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VOut VS(uint id : SV_VertexID)
{
    VOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

// The nearer and the further place a line from the camera meets a sphere round the planet; x > y if it misses.
float2 Meets(float3 dir, float radius)
{
    float along = dot(planet.xyz, dir);
    float inside = along * along - dot(planet.xyz, planet.xyz) + radius * radius;
    if (inside < 0.0)
        return float2(1.0, -1.0);
    float root = sqrt(inside);
    return float2(along - root, along + root);
}

float2 MapPlace(float3 spot)
{
    return float2(atan2(spot.z, spot.x) / 6.2831853 + 0.5, 0.5 - asin(clamp(spot.y, -1.0, 1.0)) / 3.1415927);
}

// The lumps of cloud from the block of noise: soft noise and rounded billows, in the shares set.
float Lumps(float4 s)
{
    return saturate(((s.r * (1.0 - tuneB.w) + s.g * tuneB.w) * 1.15 - 0.5) * 1.9 + 0.5);
}

// How much cloud there is at a place (from the camera), 0 to 1. Also how far up the slab it is and how hard it rains there.
float Cloud(float3 p, bool wisps, out float h, out float rainy)
{
    float3 rel = p - planet.xyz;
    float r = length(rel);
    h = (r - planet.w) / more.x;
    rainy = 0.0;
    if (h <= 0.0 || h >= 1.0)
        return 0.0;

    float3 spot = rel / r;
    float4 cell = Map.SampleLevel(Round, MapPlace(spot), 0);
    rainy = cell.g;

    // A little cloud on the map is a shallow layer of separate heaps; a lot is a deep sheet; rain goes to the top.
    float tall = lerp(tuneB.y, 1.0, saturate((cell.r - 0.15) * tuneB.z + cell.g));
    float shape = saturate(h / 0.07) * saturate((tall - h) / (0.3 * tall));
    float cover = saturate(cell.r * tuneB.x) * shape;
    if (cover < 0.02)
        return 0.0;

    // The lumps, carried by the wind: two copies, each pulled further downwind and then started
    // again, taking turns so the restart never shows.
    float3 east = normalize(float3(-spot.z, 0.0, spot.x) + float3(1e-5, 0.0, 0.0));
    float3 north = cross(east, spot);
    float2 wind = (cell.ba - 0.5) * 80.0;
    float3 flow = (east * wind.x + north * wind.y) * (more.w / tuneA.x);
    float one = frac(sun.w), two = frac(sun.w + 0.5);
    float turn = 1.0 - abs(one * 2.0 - 1.0);
    float3 q = rel / tuneA.x;

    // Swirl: the place the lumps are read at is pushed about by more of the same noise, larger, which bends and curls them.
    if (tuneC.x > 0.001)
        q += (Puff.SampleLevel(Tile, q * 0.37 + float3(0.19, 0.57, 0.43), 0).rga - 0.5) * tuneC.x;

    float first = Lumps(Puff.SampleLevel(Tile, q - flow * (one - 0.5), 0));
    float second = Lumps(Puff.SampleLevel(Tile, q - flow * (two - 0.5) + float3(0.37, 0.11, 0.73), 0));
    float lumps = 0.5 + ((first - 0.5) * turn + (second - 0.5) * (1.0 - turn)) / sqrt(turn * turn + (1.0 - turn) * (1.0 - turn));

    // The same lumps much larger, so heaps gather into groups with clear air between, and do not sit evenly like a pattern.
    float groups = Lumps(Puff.SampleLevel(Tile, q * 0.23 - flow * 0.1 + float3(0.61, 0.29, 0.83), 0));
    lumps = 0.5 + (lumps * (1.0 - tuneA.w) + groups * tuneA.w - 0.5) * 1.25;

    float d = saturate((lumps - (1.0 - cover)) / max(cover, 0.08));
    if (wisps && d > 0.0)
    {
        float fine = Puff.SampleLevel(Tile, rel / tuneA.y, 0).b * 0.65 + Puff.SampleLevel(Tile, rel / (tuneA.y * 0.306), 0).b * 0.35;
        d = saturate(d - fine * tuneA.z * (1.0 - d));
    }

    return d;
}

float4 PS(VOut i) : SV_Target
{
    float3 inView = float3((i.uv.x * 2.0 - 1.0) * lens.x, (1.0 - i.uv.y * 2.0) * lens.y, -1.0);
    float stretch = length(inView);
    float3 dir = normalize(right.xyz * inView.x + up.xyz * inView.y + back.xyz * inView.z);

    float base = planet.w, top = planet.w + more.x;
    float2 above = Meets(dir, top), below = Meets(dir, base);

    // How far along this line there is something solid: the ground, or whatever the game drew.
    float solid = 1e9;
    float2 earth = Meets(dir, ground.x);
    if (earth.y >= earth.x && earth.x > 0.0)
        solid = earth.x;
    float depth = Depth.SampleLevel(Exact, i.uv, 0);
    if (depth > 0.0)
        solid = min(solid, abs(lens.w / (depth + lens.z)) * stretch);

    if (ground.z > 0.5)
    {
        // A field of the model, flat on the sphere of the cloud base, in false colour: blue low, green middle, red high.
        clip(below.y - max(below.x, 0.0));
        float far = below.x > 0.0 ? below.x : below.y;
        clip(far);
        if (solid < far * 0.995)
            discard;
        float3 spot = normalize(dir * far - planet.xyz);
        float v = Map.SampleLevel(Round, MapPlace(spot), 0).b;
        float lit = saturate(dot(spot, sun.xyz) * 1.4 + 0.2);
        float3 shade = saturate(float3(v * 2.0 - 0.8, 1.0 - abs(v * 2.0 - 1.0), 1.2 - v * 2.0));
        return float4(shade * ground.y * (0.25 + lit) * 0.8, 0.8);
    }

    // The stretch of this line that is inside the slab.
    float from, to;
    float height = length(planet.xyz);
    bool dips = below.y >= below.x && below.x > 0.0;    // goes down through the base
    if (height < base)
    {
        from = below.y;
        to = above.y;
    }
    else if (height < top)
    {
        from = 0.0;
        to = dips ? below.x : above.y;
    }
    else
    {
        clip(above.y - max(above.x, 0.0));
        from = above.x;
        to = dips ? below.x : above.y;
    }

    to = min(min(to, solid), from + 150000.0);
    clip(to - from - 1.0);

    // Walk it. Each pixel starts a different part of a step in, so the steps show as fine grain and not as bands.
    float steps = more.y;
    float stride = (to - from) / steps;
    float t = from + stride * frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));

    // Cloud throws light mostly onwards: it is brightest looked at towards the sun.
    float towards = dot(dir, sun.xyz);
    float onward = 0.64 / pow(max(1.36 - 1.2 * towards, 0.05), 1.5);
    float phase = 0.7 + 0.3 * min(onward / 0.4, 6.0);

    float through = 1.0;        // how much of what is behind still shows
    float3 light = 0.0;
    [loop] for (int k = 0; k < 128; k++)
    {
        if (k >= steps || through < 0.02)
            break;

        float3 p = dir * t;
        float h, rainy;
        float d = Cloud(p, true, h, rainy);
        if (d > 0.002)
        {
            // How much cloud is between here and the sun.
            float between = 0.0, reach = more.x * 0.08;
            float3 q = p;
            [loop] for (int j = 0; j < 4; j++)
            {
                q += sun.xyz * reach;
                float h2, r2;
                between += Cloud(q, false, h2, r2) * reach * (1.0 + 1.2 * r2);
                reach *= 1.7;
            }

            float thickness = 0.008 * ground.w * (1.0 + 1.2 * rainy);
            between *= 0.008 * ground.w;

            // Light that has bounced about inside the cloud gets further in than light straight from the sun.
            float sunlight = max(max(exp(-between), 0.7 * exp(-0.25 * between)), 0.22 * exp(-0.05 * between));

            float3 spot = normalize(p - planet.xyz);
            float noon = dot(spot, sun.xyz);
            float day = smoothstep(-0.12, 0.1, noon);
            float3 sunColour = lerp(float3(1.0, 0.5, 0.25), float3(1.0, 1.0, 1.0), smoothstep(0.0, 0.3, noon));
            // Light from the sky all round, and off the ground below: this is what the underside of an overcast is lit by.
            float3 skyLight = float3(0.62, 0.68, 0.8) * (0.34 + 0.4 * h) * lerp(0.03, 1.0, day) * (1.0 - 0.4 * rainy);
            float3 shade = (sunColour * sunlight * phase * day + skyLight * tuneC.y) * ground.y;

            float stops = 1.0 - exp(-d * thickness * stride);
            light += through * stops * shade;
            through *= 1.0 - stops;
        }

        t += stride;
    }

    // From inside the air, far cloud fades into the haze.
    float inAir = saturate(1.0 - (height - top) / 15000.0);
    float clear = exp(-from / 70000.0 * inAir);
    return float4(light * clear, (1.0 - through) * clear);
}";

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public Vector4 Planet, Ground, Sun, Lens, Right, Up, Back, More, TuneA, TuneB, TuneC;
        }

        private const int PuffSide = 64;

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static PixelShader _ps;
        private static Buffer _constants;
        private static BlendState _blend;
        private static RasterizerState _raster;
        private static DepthStencilState _noDepth;
        private static SamplerState _round, _exact, _tile;
        private static Texture2D _map;
        private static ShaderResourceView _mapView;
        private static Texture3D _puff;
        private static ShaderResourceView _puffView;
        private static Task<byte[]> _puffMaking;
        private static readonly byte[] Cells = new byte[WeatherMap.W * WeatherMap.H * 4];
        private static int _version = -1, _uploaded = -2;
        private static bool _failed;
        private static long _lastTicks;
        private static double _drift;      // rounds of the drifting of the lumps

        /// <summary>For the menu: whether the clouds are being drawn, and if not, what is in the way.</summary>
        public static string Status = "Clouds: not drawn yet.";

        /// <summary>Render thread, once a frame, when the picture of the world is finished.</summary>
        public static void Draw(Device device, RenderTargetView target, int width, int height, Matrix view, Matrix projection)
        {
            if (_failed || device == null || target == null || !WeatherState.SkyModel)
                return;

            try
            {
                if (!WeatherMap.Read(Cells, ref _version, out Vector3D centre, out float groundRadius, out float topRadius, out Vector3 sun))
                {
                    Status = "Clouds: waiting for the weather model.";
                    return;
                }

                ShaderResourceView depth = ShelterFeed.SceneDepth();
                if (depth == null || Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f)
                {
                    Status = "Clouds: not drawn, the game's depth picture is not to hand.";
                    return;
                }

                // The block of noise takes a moment to work out: done once, off to the side, and nothing is drawn until it is ready.
                if (_puffMaking == null)
                    _puffMaking = Task.Run(() => MakePuff(PuffSide));
                if (!_puffMaking.IsCompleted)
                {
                    Status = "Clouds: working out the noise.";
                    return;
                }

                if (!ReferenceEquals(device, _device))
                {
                    Release();
                    Create(device, _puffMaking.Result);
                }

                // The camera's axes in the world are the rows of the view turned back (it only turns).
                Vector3D camera = ShelterFeed.CameraNow;
                float cloudRadius = topRadius + MathHelper.Clamp(WeatherState.SkyHeight, 200f, 30000f);

                // One round of the drift takes about 25 seconds at the usual time speed, and goes with it.
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                double passed = _lastTicks == 0 ? 0.0 : Math.Min((now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency, 0.1);
                _lastTicks = now;
                _drift = (_drift + passed * MathHelper.Clamp(WeatherState.SkySpeed, 0f, 600f) / 120.0 / 25.0) % 64.0;

                var data = new Constants
                {
                    Planet = new Vector4((Vector3)(centre - camera), cloudRadius),
                    Ground = new Vector4(groundRadius, MathHelper.Clamp(WeatherState.SkyBright, 0f, 50f), WeatherState.SkyShow, MathHelper.Clamp(WeatherState.SkyOpacity, 0.02f, 4f)),
                    Sun = new Vector4(sun, (float)_drift),
                    Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), projection.M33, projection.M43),
                    Right = new Vector4(view.M11, view.M21, view.M31, 0f),
                    Up = new Vector4(view.M12, view.M22, view.M32, 0f),
                    Back = new Vector4(view.M13, view.M23, view.M33, 0f),
                    More = new Vector4(MathHelper.Clamp(WeatherState.SkyDepth, 300f, 12000f), MathHelper.Clamp(WeatherState.SkySteps, 8f, 128f), 0f, MathHelper.Clamp(WeatherState.CloudDrift, 0f, 1f) * topRadius / 35f),
                    TuneA = new Vector4(MathHelper.Clamp(WeatherState.CloudLump, 500f, 60000f), MathHelper.Clamp(WeatherState.CloudWisp, 100f, 20000f), MathHelper.Clamp(WeatherState.CloudErode, 0f, 1f), MathHelper.Clamp(WeatherState.CloudGroups, 0f, 0.9f)),
                    TuneB = new Vector4(MathHelper.Clamp(WeatherState.CloudCover, 0.1f, 10f), MathHelper.Clamp(WeatherState.CloudShallow, 0.05f, 1f), MathHelper.Clamp(WeatherState.CloudRise, 0f, 10f), MathHelper.Clamp(WeatherState.CloudBillow, 0f, 1f)),
                    TuneC = new Vector4(MathHelper.Clamp(WeatherState.CloudSwirl, 0f, 3f), MathHelper.Clamp(WeatherState.CloudUnderlight, 0f, 4f), 0f, 0f),
                };

                _context.UpdateSubresource(ref data, _constants);
                if (_uploaded != _version)
                {
                    _context.UpdateSubresource(Cells, _map, 0, WeatherMap.W * 4);
                    _uploaded = _version;
                }

                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.InputAssembler.InputLayout = null;
                _context.VertexShader.Set(_vs);
                _context.PixelShader.Set(_ps);
                _context.PixelShader.SetConstantBuffer(0, _constants);
                _context.PixelShader.SetShaderResource(0, _mapView);
                _context.PixelShader.SetShaderResource(1, depth);
                _context.PixelShader.SetShaderResource(2, _puffView);
                _context.PixelShader.SetSampler(0, _round);
                _context.PixelShader.SetSampler(1, _exact);
                _context.PixelShader.SetSampler(2, _tile);
                _context.Rasterizer.State = _raster;
                _context.Rasterizer.SetViewport(0, 0, width, height);
                _context.OutputMerger.SetDepthStencilState(_noDepth);
                _context.OutputMerger.SetBlendState(_blend);
                _context.OutputMerger.SetRenderTargets(target);
                _context.Draw(3, 0);

                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);

                Status = "Clouds: drawn, base at " + ((cloudRadius - topRadius) / 1000f).ToString("0.0") + " km over the low ground, you are "
                    + (((float)(camera - centre).Length() - cloudRadius) / 1000f).ToString("0.0") + " km above the base.";
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Cloud drawing stopped: " + ex);
                Status = "Clouds: stopped (" + ex.Message + ").";
                Release();
            }
        }

        /// <summary>For running outside the game (tools\sim-check.ps1): do the shaders build, and is the noise sound?</summary>
        public static string SelfCheck()
        {
            try
            {
                using (ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PS", "ps_5_0"))
                {
                }

                var watch = System.Diagnostics.Stopwatch.StartNew();
                byte[] puff = MakePuff(PuffSide);
                watch.Stop();
                double lumps = 0, wisps = 0;
                int low = 255, high = 0;
                for (int n = 0; n < puff.Length; n += 4)
                {
                    lumps += puff[n];
                    wisps += puff[n + 2];
                    low = Math.Min(low, puff[n]);
                    high = Math.Max(high, puff[n]);
                }

                int count = puff.Length / 4;
                return "ok: shaders build; noise made in " + watch.ElapsedMilliseconds + " ms, soft noise mean " + (lumps / count / 255.0).ToString("0.00")
                    + " (from " + (low / 255.0).ToString("0.00") + " to " + (high / 255.0).ToString("0.00") + "), wisps mean " + (wisps / count / 255.0).ToString("0.00");
            }
            catch (Exception ex)
            {
                return "FAILED: " + ex.Message;
            }
        }

        /// <summary>
        /// For looking at outside the game (tools\sim-check.ps1 -Clouds): draws the clouds of a map
        /// (two bytes a cell: cloud, rain) with the computer's own software drawing, from one of a few
        /// set places, and saves the picture. 0 from orbit, 1 from the ground, 2 from just above the tops,
        /// 3 from the ground under the thickest cloud.
        /// </summary>
        public static string Picture(byte[] cloudAndRain, string path, int place)
        {
            const int wide = 640, tall = 360;
            try
            {
                using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
                {
                    Release();
                    Create(device, MakePuff(PuffSide));
                    int thickest = 0;
                    for (int n = 0; n < WeatherMap.W * WeatherMap.H; n++)
                    {
                        Cells[n * 4] = cloudAndRain[n * 2];
                        Cells[n * 4 + 1] = cloudAndRain[n * 2 + 1];
                        Cells[n * 4 + 2] = 160;     // a steady wind to the east
                        Cells[n * 4 + 3] = 128;
                        if (cloudAndRain[n * 2] > cloudAndRain[thickest * 2])
                            thickest = n;
                    }

                    DeviceContext context = device.ImmediateContext;
                    context.UpdateSubresource(Cells, _map, 0, WeatherMap.W * 4);

                    // Where the camera is: over (or under) a spot on the planet, looking along its east.
                    int cell = place == 3 ? thickest : (WeatherMap.W / 3 + (WeatherMap.H * 2 / 5) * WeatherMap.W);
                    float lat = (0.5f - (cell / WeatherMap.W + 0.5f) / WeatherMap.H) * MathHelper.Pi, lon = ((cell % WeatherMap.W + 0.5f) / WeatherMap.W) * MathHelper.TwoPi - MathHelper.Pi;
                    var out_ = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon)));
                    Vector3 east = Vector3.Normalize(new Vector3(-out_.Z, 0f, out_.X)), north = Vector3.Cross(east, out_);
                    const float low = 60000f, baseHeight = 2000f, depthOfCloud = 3500f;
                    float height = place == 0 ? 90000f : place == 2 ? baseHeight + depthOfCloud + 1200f : 150f;
                    float pitch = MathHelper.ToRadians(place == 0 ? -90f : place == 2 ? -12f : place == 3 ? 35f : 18f);
                    Vector3 forward = Vector3.Normalize(east * (float)Math.Cos(pitch) + out_ * (float)Math.Sin(pitch));
                    Vector3 right = Vector3.Normalize(Vector3.Cross(forward, place == 0 ? north : out_));
                    Vector3 up = Vector3.Cross(right, forward);
                    Vector3 sun = Vector3.Normalize(out_ * 0.75f + east * 0.5f + north * 0.45f);

                    var data = new Constants
                    {
                        Planet = new Vector4(-out_ * (low + height), low + baseHeight),
                        Ground = new Vector4(low - 300f, 0.8f, 0f, 1f),
                        Sun = new Vector4(sun, 0.3f),
                        Lens = new Vector4(0.9f * wide / tall * 0.75f, 0.675f, 0f, 1f),
                        Right = new Vector4(right, 0f),
                        Up = new Vector4(up, 0f),
                        Back = new Vector4(-forward, 0f),
                        More = new Vector4(depthOfCloud, 48f, 0f, WeatherState.CloudDrift * low / 35f),
                        TuneA = new Vector4(WeatherState.CloudLump, WeatherState.CloudWisp, WeatherState.CloudErode, WeatherState.CloudGroups),
                        TuneB = new Vector4(WeatherState.CloudCover, WeatherState.CloudShallow, WeatherState.CloudRise, WeatherState.CloudBillow),
                        TuneC = new Vector4(WeatherState.CloudSwirl, WeatherState.CloudUnderlight, 0f, 0f),
                    };
                    context.UpdateSubresource(ref data, _constants);

                    var colour = new Texture2DDescription
                    {
                        Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
                    };
                    var nothing = new Texture2DDescription
                    {
                        Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                    };
                    Texture2DDescription copy = colour;
                    copy.Usage = ResourceUsage.Staging;
                    copy.BindFlags = BindFlags.None;
                    copy.CpuAccessFlags = CpuAccessFlags.Read;

                    using (var picture = new Texture2D(device, colour))
                    using (var target = new RenderTargetView(device, picture))
                    using (var empty = new Texture2D(device, nothing))
                    using (var emptyView = new ShaderResourceView(device, empty))
                    using (var read = new Texture2D(device, copy))
                    {
                        context.UpdateSubresource(new[] { 0f }, empty);

                        // Something to see the cloud against: black space from orbit, a blue sky otherwise.
                        context.ClearRenderTargetView(target, place == 0 ? new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.03f, 0.05f, 1f) : new SharpDX.Mathematics.Interop.RawColor4(0.16f, 0.32f, 0.62f, 1f));
                        context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        context.VertexShader.Set(_vs);
                        context.PixelShader.Set(_ps);
                        context.PixelShader.SetConstantBuffer(0, _constants);
                        context.PixelShader.SetShaderResource(0, _mapView);
                        context.PixelShader.SetShaderResource(1, emptyView);
                        context.PixelShader.SetShaderResource(2, _puffView);
                        context.PixelShader.SetSampler(0, _round);
                        context.PixelShader.SetSampler(1, _exact);
                        context.PixelShader.SetSampler(2, _tile);
                        context.Rasterizer.State = _raster;
                        context.Rasterizer.SetViewport(0, 0, wide, tall);
                        context.OutputMerger.SetDepthStencilState(_noDepth);
                        context.OutputMerger.SetBlendState(_blend);
                        context.OutputMerger.SetRenderTargets(target);
                        context.Draw(3, 0);
                        context.CopyResource(picture, read);

                        DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        using (var bitmap = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            System.Drawing.Imaging.BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
                            for (int y = 0; y < tall; y++)
                            {
                                byte* from = (byte*)box.DataPointer + y * box.RowPitch, to = (byte*)bits.Scan0 + y * bits.Stride;
                                for (int x = 0; x < wide; x++)
                                {
                                    to[x * 4] = from[x * 4 + 2];
                                    to[x * 4 + 1] = from[x * 4 + 1];
                                    to[x * 4 + 2] = from[x * 4];
                                    to[x * 4 + 3] = 255;
                                }
                            }

                            bitmap.UnlockBits(bits);
                            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                        }

                        context.UnmapSubresource(read, 0);
                    }

                    Release();
                }

                return "ok: " + path;
            }
            catch (Exception ex)
            {
                Release();
                return "FAILED: " + ex;
            }
        }

        // ---- the block of noise -------------------------------------------------------------------------------------

        // Four bytes a cell: soft noise (the kind known as Perlin or value noise: smooth rises and
        // falls), rounded billows (the kind known as Worley or cell noise: the cauliflower look of
        // heaped cloud), wisps (smaller cells, turned inside out, for eating the edges), and a second
        // soft noise. All repeat exactly. How they are mixed is set in the menu and done when drawing.
        private static byte[] MakePuff(int side)
        {
            var data = new byte[side * side * side * 4];
            Parallel.For(0, side, z =>
            {
                float fz = (z + 0.5f) / side;
                for (int y = 0; y < side; y++)
                {
                    float fy = (y + 0.5f) / side;
                    for (int x = 0; x < side; x++)
                    {
                        float fx = (x + 0.5f) / side;
                        float soft = Soft(fx, fy, fz, 4, 0) * 0.5f + Soft(fx, fy, fz, 8, 0) * 0.3f + Soft(fx, fy, fz, 16, 0) * 0.2f;
                        float other = Soft(fx, fy, fz, 4, 77) * 0.5f + Soft(fx, fy, fz, 8, 77) * 0.3f + Soft(fx, fy, fz, 16, 77) * 0.2f;
                        float round = Rounds(fx, fy, fz, 4, 11) * 0.65f + Rounds(fx, fy, fz, 9, 23) * 0.35f;
                        float wisps = 1f - (Rounds(fx, fy, fz, 6, 37) * 0.6f + Rounds(fx, fy, fz, 13, 51) * 0.4f);
                        int at = (x + (y + z * side) * side) * 4;
                        data[at] = (byte)(MathHelper.Clamp(soft, 0f, 1f) * 255f);
                        data[at + 1] = (byte)(MathHelper.Clamp(round, 0f, 1f) * 255f);
                        data[at + 2] = (byte)(MathHelper.Clamp(wisps, 0f, 1f) * 255f);
                        data[at + 3] = (byte)(MathHelper.Clamp(other, 0f, 1f) * 255f);
                    }
                }
            });

            return data;
        }

        private static float Hash(int x, int y, int z, int seed)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 1440662683 + seed * 362437);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777215f;
        }

        private static int Wrap(int v, int period)
        {
            return ((v % period) + period) % period;
        }

        // Smooth noise that repeats after `period` cells. 0 to 1.
        private static float Soft(float fx, float fy, float fz, int period, int seed)
        {
            float x = fx * period, y = fy * period, z = fz * period;
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            float tx = x - ix, ty = y - iy, tz = z - iz;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            tz = tz * tz * (3f - 2f * tz);
            int x0 = Wrap(ix, period), x1 = Wrap(ix + 1, period), y0 = Wrap(iy, period), y1 = Wrap(iy + 1, period), z0 = Wrap(iz, period), z1 = Wrap(iz + 1, period);
            int s = period + seed;
            float a = MathHelper.Lerp(MathHelper.Lerp(Hash(x0, y0, z0, s), Hash(x1, y0, z0, s), tx), MathHelper.Lerp(Hash(x0, y1, z0, s), Hash(x1, y1, z0, s), tx), ty);
            float b = MathHelper.Lerp(MathHelper.Lerp(Hash(x0, y0, z1, s), Hash(x1, y0, z1, s), tx), MathHelper.Lerp(Hash(x0, y1, z1, s), Hash(x1, y1, z1, s), tx), ty);
            return MathHelper.Lerp(a, b, tz);
        }

        // Rounded cells: 1 at a cell's own point, falling away to 0 between points. Repeats after `period` cells.
        private static float Rounds(float fx, float fy, float fz, int period, int seed)
        {
            float x = fx * period, y = fy * period, z = fz * period;
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            float nearest = 9f;
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int cx = ix + dx, cy = iy + dy, cz = iz + dz;
                int wx = Wrap(cx, period), wy = Wrap(cy, period), wz = Wrap(cz, period);
                float px = cx + Hash(wx, wy, wz, seed), py = cy + Hash(wx, wy, wz, seed + 1), pz = cz + Hash(wx, wy, wz, seed + 2);
                float ex = px - x, ey = py - y, ez = pz - z;
                nearest = Math.Min(nearest, ex * ex + ey * ey + ez * ez);
            }

            return MathHelper.Clamp(1f - (float)Math.Sqrt(nearest), 0f, 1f);
        }

        // ---- the graphics card's side ---------------------------------------------------------------------------------

        private static void Create(Device device, byte[] puff)
        {
            _device = device;
            _context = new DeviceContext(device);
            using (CompilationResult vs = ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0"))
            using (CompilationResult ps = ShaderBytecode.Compile(ShaderSource, "PS", "ps_5_0"))
            {
                _vs = new VertexShader(device, vs.Bytecode);
                _ps = new PixelShader(device, ps.Bytecode);
            }

            _constants = new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));

            // What is drawn is the cloud's own light, already cut down by how much of it there is; what is behind is cut by the rest.
            BlendStateDescription blend = BlendStateDescription.Default();
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.One,
                DestinationBlend = BlendOption.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.Zero,
                DestinationAlphaBlend = BlendOption.One,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue,
            };
            _blend = new BlendState(device, blend);

            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);

            DepthStencilStateDescription depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            _noDepth = new DepthStencilState(device, depth);

            _round = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Wrap,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });
            _exact = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipPoint,
                AddressU = TextureAddressMode.Clamp,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });
            _tile = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Wrap,
                AddressV = TextureAddressMode.Wrap,
                AddressW = TextureAddressMode.Wrap,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });

            _map = new Texture2D(device, new Texture2DDescription
            {
                Width = WeatherMap.W,
                Height = WeatherMap.H,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });
            _mapView = new ShaderResourceView(device, _map);
            _uploaded = -2;

            fixed (byte* start = puff)
            {
                _puff = new Texture3D(device, new Texture3DDescription
                {
                    Width = PuffSide,
                    Height = PuffSide,
                    Depth = PuffSide,
                    MipLevels = 1,
                    Format = Format.R8G8B8A8_UNorm,
                    Usage = ResourceUsage.Immutable,
                    BindFlags = BindFlags.ShaderResource,
                }, new[] { new DataBox((IntPtr)start, PuffSide * 4, PuffSide * PuffSide * 4) });
            }

            _puffView = new ShaderResourceView(device, _puff);
        }

        private static void Release()
        {
            Dispose(ref _puffView);
            Dispose(ref _puff);
            Dispose(ref _mapView);
            Dispose(ref _map);
            Dispose(ref _tile);
            Dispose(ref _round);
            Dispose(ref _exact);
            Dispose(ref _noDepth);
            Dispose(ref _raster);
            Dispose(ref _blend);
            Dispose(ref _constants);
            Dispose(ref _ps);
            Dispose(ref _vs);
            Dispose(ref _context);
            _device = null;
        }

        public static void Reset()
        {
            Release();
            _failed = false;
            _version = -1;
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
