using System;
using System.Runtime.InteropServices;
using SharpDX.D3DCompiler;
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
    /// Rain drops near the camera, as things that exist from one frame to the next.
    ///
    /// Every drop is an object with a place, a size and a speed. Each frame the drops are moved by
    /// simple rules and then drawn into a "water map": a picture of how much water lies where.
    /// The map is not wiped between frames, only faded a little, so the water a drop left behind
    /// is still there the next frame. A trail is therefore the path the drop really took: it bends
    /// if the wind turned while the drop was running, and it thins and dries with age.
    ///
    /// Because drops are objects they can be any size, land on one another and join, and a big one
    /// running down takes up the small ones in its way and grows.
    ///
    /// The map has to be laid onto blocks somehow, and blocks share no common unwrapping. So there
    /// are three maps, one looking along each axis of the grid the camera is in, each covering a
    /// square of a few metres around the camera. A surface reads the map it faces most squarely.
    /// Surfaces further off, other grids and the ground use the simple fallback in the shader.
    ///
    /// A map holds three things per pixel:
    ///   red    the drops themselves, redrawn every frame; fades in a third of a second, so a drop
    ///          that has moved on or gone leaves no ghost
    ///   green  where a drop has been lately (it wiped the mist and the specks there); fades slowly
    ///   blue   the trail: a narrow line of water down the middle of a running drop's path, which
    ///          dries over a few seconds, sooner in a wind
    ///
    /// Drawing into the maps is done on a Direct3D context of the plugin's own; the finished list
    /// of commands is played on the game's context with "restore state afterwards", so nothing the
    /// game has set up is disturbed.
    /// </summary>
    internal static unsafe class DropSim
    {
        /// <summary>Pixel-shader slots for the water maps and their sampler. Must match Overlay.hlsli.</summary>
        public const int TextureSlot = 41;
        public const int SamplerSlot = 12;

        /// <summary>The maps repeat over this many metres; the part in use is a little smaller, so what scrolls into view has always been wiped first.</summary>
        public const float Period = 4.0f;
        public const float Reach = 1.75f;           // half the side of the square in use
        public const int Resolution = 2048;         // 2 mm a pixel
        public const float FullRadius = 0.008f;     // a drop this big is drawn at full height

        private const int MaxDrops = 6000;          // per map
        private const float MinRadius = 0.0012f;
        private const float MaxRadius = 0.009f;
        private const int HashSide = 256;           // buckets across one period, 12.5 mm each

        public struct Inputs
        {
            public long Grid;               // which grid the maps belong to; they start afresh when it changes
            public Vector3 Camera;          // camera, in that grid's own metres
            public Vector3 Up;              // "up" in the grid's frame
            public Vector3 Air;             // air past the grid, in its frame, m/s
            public float Seconds;           // time since the last step
            public float Level;             // how hard it is raining, 0 to 1
            public float Amount;            // the drop amount setting (1 = normal)
            public float Size;              // the drop size setting (1 = normal): how large drops are drawn
            public Vector3 Pane;            // which way the surface the camera looks at faces, in the grid's frame; zero if not known
            public float Slip;              // how easily drops slide (1 = normal); every speed is multiplied by it
        }

        private struct Drop
        {
            public float X, Y, R, VX, VY, Wander, Phase, Stride, Flat, Torn;
        }

        private sealed class Plane
        {
            public readonly Drop[] Drops = new Drop[MaxDrops];
            public int Count;
            public readonly int[] Next = new int[MaxDrops];
        }

        // One drop as the graphics card gets it: twelve numbers, drawn as one rectangle.
        [StructLayout(LayoutKind.Sequential)]
        private struct Instance
        {
            public float U, V, AX, AY;                  // middle (0 to 1 across the map), and the direction of travel
            public float Long, Wide, LocX, LocY;        // half-size of the rectangle along and across, in map and in drop units
            public float Height, BackRatio, Trail, Pad; // height at the middle; how drawn out its back is; how much trail it lays
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public float PX, PY, A, B, C, D;
        }

        private const int MaxFlat = 3 * (6 + 4 * 4 * 6);

        private static readonly Plane[] Planes = { new Plane(), new Plane(), new Plane() };
        private static readonly int[] Buckets = new int[HashSide * HashSide];
        private static readonly Instance[] Instances = new Instance[MaxDrops * 3];
        private static readonly Vertex[] Flat = new Vertex[MaxFlat];
        private static readonly int[] FirstFlat = new int[3], BandVertices = new int[3], FirstDrop = new int[3], DropInstances = new int[3];
        private static readonly float[] FadeDebt = new float[3];
        private static readonly Random Rng = new Random(12345);

        private static Device _device;
        private static DeviceContext _context;
        private static Texture2D _maps;
        private static RenderTargetView[] _targets;
        private static ShaderResourceView _view;
        private static SamplerState _sampler;
        private static Buffer _flatBuffer, _instanceBuffer;
        private static Buffer[] _shifts;
        private static VertexShader _vsFlat, _vsDrop;
        private static PixelShader _psDrop, _psFlat;
        private static InputLayout _flatLayout, _dropLayout;
        private static BlendState _blendMax, _blendFade, _blendOff;
        private static RasterizerState _raster;
        private static long _grid;
        private static bool _failed;

        /// <summary>The maps, for the shader. Null until the first step.</summary>
        public static ShaderResourceView View => _view;
        public static SamplerState Sampler => _sampler;

        /// <summary>Middle of the square in use, in the grid's metres.</summary>
        public static Vector3 Centre { get; private set; }

        public static int DropCount => Planes[0].Count + Planes[1].Count + Planes[2].Count;

        private const string ShaderSource = @"
cbuffer Shift : register(b0) { float4 shift; };

struct FlatIn  { float2 pos : POSITION; float4 val : TEXCOORD0; };
struct FlatOut { float4 pos : SV_Position; float4 val : TEXCOORD0; };

FlatOut VSFlat(FlatIn i)
{
    FlatOut o;
    o.pos = float4(i.pos.x * 2.0 - 1.0, 1.0 - i.pos.y * 2.0, 0.0, 1.0);
    o.val = i.val;
    return o;
}

// A flat value: what to take off everywhere each frame, or nothing at all (to wipe).
float4 PSFlat(FlatOut i) : SV_Target
{
    return i.val;
}

struct DropIn  { float4 a : TEXCOORD0; float4 b : TEXCOORD1; float4 c : TEXCOORD2; uint id : SV_VertexID; };
struct DropOut { float4 pos : SV_Position; float2 loc : TEXCOORD0; float3 par : TEXCOORD1; };

static const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };

// The map repeats. A drop near an edge is drawn up to four times, each draw moving it one
// whole map towards the nearer edge along the axes `shift` names.
DropOut VSDrop(DropIn i)
{
    float2 c = corners[i.id];
    float2 axis = i.a.zw;
    float2 p = i.a.xy + shift.xy * lerp(float2(-1, -1), float2(1, 1), step(i.a.xy, float2(0.5, 0.5)));
    p += axis * (c.x * i.b.x) + float2(-axis.y, axis.x) * (c.y * i.b.y);

    DropOut o;
    o.pos = float4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
    o.loc = c * i.b.zw;
    o.par = i.c.xyz;
    return o;
}

// One drop. loc: x along its travel, y across, the drop's edge at 1. par: x = height at its
// middle, y = how much longer its back is than its front (1 = round), z = how much trail it lays.
float4 PSDrop(DropOut i) : SV_Target
{
    float2 d = i.loc;
    d.x = lerp(d.x, d.x / i.par.y, step(d.x, 0.0));
    float narrow = d.y / 0.42;
    d.y /= 1.0 - 0.45 * saturate(-d.x) * saturate(i.par.y - 1.0);
    float r = dot(d, d);
    float inside = step(r, 1.0);
    // Only a drop that still stands up from the surface sweeps the small drops and the mist out of
    // its way. One smeared flat into a streak runs over them and leaves them where they are.
    return float4(saturate(1.0 - r) * i.par.x, step(r, 1.25) * saturate(i.par.x * 8.0), saturate(1.0 - narrow * narrow) * inside * i.par.z, 0.0);
}";

        /// <summary>Moves the drops on by one frame and redraws the maps. Render thread.</summary>
        public static bool Step(Device device, ref Inputs input)
        {
            if (_failed || device == null)
                return false;

            try
            {
                if (_device == null || !ReferenceEquals(_device, device))
                {
                    Release();
                    Create(device);
                }

                if (input.Grid != _grid)
                {
                    _grid = input.Grid;
                    for (int i = 0; i < 3; i++)
                        Planes[i].Count = 0;
                    foreach (RenderTargetView target in _targets)
                        _context.ClearRenderTargetView(target, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                }

                float seconds = MathHelper.Clamp(input.Seconds, 0f, 0.05f);
                float airSpeed = input.Air.Length();
                Centre = input.Camera;

                // What to take off each of the three values this frame. The maps hold whole steps of
                // 1/255, so the amount is saved up until it comes to at least one step: otherwise at
                // a high frame rate nothing would ever fade.
                float redStep = Owed(0, seconds / 0.35f);
                float greenStep = Owed(1, seconds / 9f);
                float blueStep = Owed(2, seconds / 4f);

                int flat = 0, drops = 0;
                for (int axis = 0; axis < 3; axis++)
                {
                    Vector2 centre = Across(input.Camera, axis);

                    // A map stands for surfaces facing along its axis, so by default a drop on it gets
                    // the part of gravity and of the wind that lies in the map's plane. For the map the
                    // viewed pane reads, use the pane's real slant: the part of each along the glass.
                    Vector3 down = -input.Up, air = input.Air;
                    Vector3 pane = input.Pane;
                    float px = Math.Abs(pane.X), py = Math.Abs(pane.Y), pz = Math.Abs(pane.Z);
                    int paneAxis = px >= py && px >= pz ? 0 : (py >= pz ? 1 : 2);
                    if (pane.LengthSquared() > 0.5f && paneAxis == axis)
                    {
                        down -= pane * Vector3.Dot(down, pane);
                        air -= pane * Vector3.Dot(air, pane);
                    }

                    float slip = input.Slip > 0f ? input.Slip : 1f;
                    Simulate(Planes[axis], centre, Across(down, axis) * slip, Across(air, axis), airSpeed, seconds, input.Level, input.Amount, slip);

                    FirstFlat[axis] = flat;
                    Quad(ref flat, 0f, 0f, 1f, 1f, redStep, greenStep, blueStep);

                    int bandStart = flat;
                    float edge = Period * 0.5f;
                    Wipe(ref flat, centre.X - edge, centre.Y - edge, centre.X - Reach, centre.Y + edge);
                    Wipe(ref flat, centre.X + Reach, centre.Y - edge, centre.X + edge, centre.Y + edge);
                    Wipe(ref flat, centre.X - Reach, centre.Y - edge, centre.X + Reach, centre.Y - Reach);
                    Wipe(ref flat, centre.X - Reach, centre.Y + Reach, centre.X + Reach, centre.Y + edge);
                    BandVertices[axis] = flat - bandStart;

                    FirstDrop[axis] = drops;
                    Plane plane = Planes[axis];
                    for (int i = 0; i < plane.Count; i++)
                        Describe(ref plane.Drops[i], ref Instances[drops++], seconds, input.Size > 0f ? input.Size : 1f);
                    DropInstances[axis] = drops - FirstDrop[axis];
                }

                Upload(_flatBuffer, Flat, flat * sizeof(Vertex));
                Upload(_instanceBuffer, Instances, drops * sizeof(Instance));

                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.Rasterizer.State = _raster;
                _context.Rasterizer.SetViewport(0, 0, Resolution, Resolution);

                for (int axis = 0; axis < 3; axis++)
                {
                    _context.OutputMerger.SetRenderTargets(_targets[axis]);

                    _context.InputAssembler.InputLayout = _flatLayout;
                    _context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_flatBuffer, sizeof(Vertex), 0));
                    _context.VertexShader.Set(_vsFlat);
                    _context.PixelShader.Set(_psFlat);
                    _context.OutputMerger.SetBlendState(_blendFade);
                    _context.Draw(6, FirstFlat[axis]);

                    if (BandVertices[axis] > 0)
                    {
                        _context.OutputMerger.SetBlendState(_blendOff);
                        _context.Draw(BandVertices[axis], FirstFlat[axis] + 6);
                    }

                    if (DropInstances[axis] > 0)
                    {
                        _context.InputAssembler.InputLayout = _dropLayout;
                        _context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_instanceBuffer, sizeof(Instance), 0));
                        _context.VertexShader.Set(_vsDrop);
                        _context.PixelShader.Set(_psDrop);
                        _context.OutputMerger.SetBlendState(_blendMax);

                        for (int copy = 0; copy < 4; copy++)
                        {
                            _context.VertexShader.SetConstantBuffer(0, _shifts[copy]);
                            _context.DrawInstanced(6, DropInstances[axis], 0, FirstDrop[axis]);
                        }
                    }
                }

                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);

                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Rain drop simulation stopped: " + ex);
                Release();
                return false;
            }
        }

        /// <summary>The same, with the inputs spelled out. For running it outside the game.</summary>
        public static bool StepFor(Device device, long grid, Vector3 camera, Vector3 up, Vector3 air, float seconds, float level, float amount)
        {
            var input = new Inputs { Grid = grid, Camera = camera, Up = up, Air = air, Seconds = seconds, Level = level, Amount = amount };
            return Step(device, ref input);
        }

        /// <summary>The two coordinates a map looking along `axis` is laid out in. Must match the shader.</summary>
        private static Vector2 Across(Vector3 v, int axis)
        {
            return axis == 0 ? new Vector2(v.Y, v.Z) : axis == 1 ? new Vector2(v.X, v.Z) : new Vector2(v.X, v.Y);
        }

        private static float Owed(int channel, float amount)
        {
            FadeDebt[channel] += amount;
            float steps = (float)Math.Floor(FadeDebt[channel] * 255f);
            FadeDebt[channel] -= steps / 255f;
            return steps / 255f;
        }

        // ---- the drops ---------------------------------------------------------------------------------------------

        private static float Smooth(float a, float b, float x)
        {
            float t = MathHelper.Clamp((x - a) / (b - a), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static void Simulate(Plane plane, Vector2 centre, Vector2 down, Vector2 air, float airSpeed, float seconds, float level, float amount, float slip)
        {
            Drop[] drops = plane.Drops;
            float gravity = WeatherState.GravityPace * MathHelper.Clamp(WeatherState.Gravity, 0f, 1.5f);
            float wind = airSpeed * WeatherState.WindPace * MathHelper.Clamp(WeatherState.AirDensity, 0f, 2f) * WeatherState.RainWindPush;
            float rootSeconds = (float)Math.Sqrt(seconds);
            float ease = Math.Min(1f, seconds / 0.08f);
            float downX = down.X * gravity, downY = down.Y * gravity;
            float airX = air.X * wind * slip, airY = air.Y * wind * slip;
            // In thin air water boils off: a drop shrinks and is gone, in a couple of seconds in vacuum.
            float boil = seconds * 0.002f * (1f - WeatherState.AirPressure);
            float sitting = seconds * (0.00008f * level - 0.00025f * (1f - level)) - boil;

            // Shear: how hard the air crossing this surface pulls at a drop, against the surface
            // tension holding the drop together. It grows with the square of the air's speed, with
            // the air's density and with the drop's size. Everything about a drop in a wind follows
            // from this one number, smoothly: there are no speed bands.
            float shearPerSize = (air.X * air.X + air.Y * air.Y) * MathHelper.Clamp(WeatherState.AirDensity, 0f, 2f) / 400f;

            // How streaked a typical drop is here: more rain shows as streaks the harder it blows,
            // because every hit is smeared into one at once.
            float typical = shearPerSize * 0.4f;
            float streaked = typical * typical / (1f + typical * typical);

            for (int i = 0; i < plane.Count; i++)
            {
                ref Drop d = ref drops[i];

                // Size decides everything. Gravity's pull grows with a drop's volume and its grip with
                // its width, so speed down a wall goes with the square of its size; the wind's push
                // grows with its face. Below the grip speed it stays put.
                float size = d.R * (1f / FullRadius);
                if (size > 1.2f)
                    size = 1.2f;

                // 0 = a drop holding its shape, towards 1 = smeared flat into a streak.
                float shear = shearPerSize * size;
                float flat = shear * shear / (1f + shear * shear);
                d.Flat = flat;

                // The wind's push levels off at a top speed, and that top speed rises as the drop
                // flattens: a smear of water is driven along far faster than a bead.
                float blownX = airX * size, blownY = airY * size;
                float top = WeatherState.MaxWindPace + 3.5f * flat;
                float level2 = top / (float)Math.Sqrt(blownX * blownX + blownY * blownY + top * top);
                blownX *= level2;
                blownY *= level2;

                // And the air strips water from it: slowly at first, then faster than rain can
                // replace it, which is what leaves a pane clear at speed.
                // The same measure, much further out: 0 through the whole range where drops are
                // streaks, rising only when the air is fast enough to tear the streaks off too.
                float torn = shear * shear / (shear * shear + 36f);
                d.Torn = torn;
                d.R -= seconds * 0.03f * torn * torn;

                float wantX = downX * size * size + blownX, wantY = downY * size * size + blownY;
                float want2 = wantX * wantX + wantY * wantY;
                float grip = 0.04f + 0.15f * (1f - Math.Min(size, 1f));
                float gripLow = grip * 0.8f;

                if (want2 <= gripLow * gripLow)
                {
                    // Held. Most drops, most of the time.
                    if (d.VX != 0f || d.VY != 0f)
                    {
                        d.VX -= d.VX * ease;
                        d.VY -= d.VY * ease;
                        d.X += d.VX * seconds;
                        d.Y += d.VY * seconds;
                        if (d.VX * d.VX + d.VY * d.VY < 1e-6f)
                        {
                            d.VX = 0f;
                            d.VY = 0f;
                        }
                    }

                    // A sitting drop swells while it rains and dries when it does not.
                    d.R += sitting;
                    if (d.R > MaxRadius)
                        d.R = MaxRadius;
                    continue;
                }

                float wantSpeed = (float)Math.Sqrt(want2);
                float free = Smooth(gripLow, grip * 1.25f, wantSpeed);
                wantX *= free;
                wantY *= free;
                wantSpeed *= free;

                // A path of its own: the heading drifts to one side and back. Wind straightens it.
                d.Wander += ((float)Rng.NextDouble() - 0.5f) * 2f * rootSeconds * 1.8f - d.Wander * seconds * 0.9f;
                float angle = d.Wander * 0.4f * (1f - Smooth(0.35f, 0.9f, wantSpeed));
                float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                float turnedX = wantX * cos - wantY * sin;
                wantY = wantX * sin + wantY * cos;
                wantX = turnedX;

                // Big drops go in fits and starts: hang, let go, run, catch.
                if (size > 0.45f)
                {
                    d.Phase += wantSpeed * seconds / d.Stride;
                    float f = d.Phase - (float)Math.Floor(d.Phase);
                    wantX *= 3f * f * f;
                    wantY *= 3f * f * f;
                }

                d.VX += (wantX - d.VX) * ease;
                d.VY += (wantY - d.VY) * ease;
                d.X += d.VX * seconds;
                d.Y += d.VY * seconds;

                // A running drop leaves water behind and shrinks.
                d.R -= (float)Math.Sqrt(d.VX * d.VX + d.VY * d.VY) * seconds * 0.0008f + seconds * 0.00025f * (1f - level) + boil;
            }

            // Gone: dried up, or carried out of the square.
            for (int i = plane.Count - 1; i >= 0; i--)
            {
                ref Drop d = ref drops[i];
                if (d.R < MinRadius || Math.Abs(d.X - centre.X) > Reach || Math.Abs(d.Y - centre.Y) > Reach)
                    drops[i] = drops[--plane.Count];
            }

            // Who is near whom.
            Array.Clear(Buckets, 0, Buckets.Length);
            for (int i = 0; i < plane.Count; i++)
            {
                int bucket = Bucket(drops[i].X, drops[i].Y);
                plane.Next[i] = Buckets[bucket];
                Buckets[bucket] = i + 1;        // 0 means empty
            }

            // A moving drop takes up whatever it touches.
            bool taken = false;
            for (int i = 0; i < plane.Count; i++)
            {
                ref Drop d = ref drops[i];
                if (d.R > 0f && (d.VX != 0f || d.VY != 0f))
                    taken |= Absorb(plane, i);
            }

            if (taken)
            {
                for (int i = plane.Count - 1; i >= 0; i--)
                {
                    if (drops[i].R <= 0f)
                        drops[i] = drops[--plane.Count];
                }
            }

            // New rain. The number of drops follows how hard it is raining; one that lands on
            // another joins it. (After a drop was taken out above, the buckets may name the wrong
            // drop for the rest of this frame; a new drop then simply lands beside it.)
            float area = 4f * Reach * Reach;
            int target = (int)Math.Min(MaxDrops - 1, 420f * area * level * Math.Min(amount, 4f) * (1f + 0.6f * streaked));
            int arrive = (int)Math.Ceiling((target - plane.Count) * Math.Min(1f, seconds / 1.5f));
            for (int n = 0; n < arrive && plane.Count < MaxDrops; n++)
            {
                float pick = (float)Rng.NextDouble();
                var drop = new Drop
                {
                    X = centre.X + ((float)Rng.NextDouble() * 2f - 1f) * Reach,
                    Y = centre.Y + ((float)Rng.NextDouble() * 2f - 1f) * Reach,
                    R = 0.0015f + 0.0045f * pick * pick * pick,
                    Stride = 0.03f + 0.05f * (float)Rng.NextDouble(),
                    Phase = (float)Rng.NextDouble(),
                };

                // It lands already as flat as the air there makes it.
                float landShear = shearPerSize * drop.R * (1f / FullRadius);
                drop.Flat = landShear * landShear / (1f + landShear * landShear);
                drop.Torn = landShear * landShear / (landShear * landShear + 36f);

                int hit = taken ? -1 : Touching(plane, drop.X, drop.Y, drop.R, -1);
                if (hit >= 0)
                    drops[hit].R = Math.Min(MaxRadius, Cbrt(Cube(drops[hit].R) + Cube(drop.R)));
                else
                    drops[plane.Count++] = drop;
            }
        }

        private static float Cube(float x)
        {
            return x * x * x;
        }

        private static float Cbrt(float x)
        {
            return (float)Math.Pow(x, 1.0 / 3.0);
        }

        private static int Bucket(float x, float y)
        {
            const float scale = HashSide / Period;
            int bx = (int)Math.Floor(x * scale) & (HashSide - 1);
            int by = (int)Math.Floor(y * scale) & (HashSide - 1);
            return bx + by * HashSide;
        }

        // The first drop overlapping a circle, other than `self`. Only drops already in the buckets are found.
        private static int Touching(Plane plane, float x, float y, float r, int self)
        {
            const float scale = HashSide / Period;
            int cx = (int)Math.Floor(x * scale), cy = (int)Math.Floor(y * scale);
            for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int bucket = ((cx + ox) & (HashSide - 1)) + ((cy + oy) & (HashSide - 1)) * HashSide;
                for (int j = Buckets[bucket] - 1; j >= 0; j = plane.Next[j] - 1)
                {
                    if (j == self || j >= plane.Count)
                        continue;

                    ref Drop other = ref plane.Drops[j];
                    if (other.R <= 0f)
                        continue;

                    float dx = other.X - x, dy = other.Y - y, reach = (other.R + r) * 0.8f;
                    if (dx * dx + dy * dy < reach * reach)
                        return j;
                }
            }

            return -1;
        }

        private static bool Absorb(Plane plane, int i)
        {
            ref Drop d = ref plane.Drops[i];
            bool any = false;
            for (int guard = 0; guard < 4; guard++)
            {
                int j = Touching(plane, d.X, d.Y, d.R, i);
                if (j < 0)
                    break;

                ref Drop other = ref plane.Drops[j];
                d.R = Math.Min(MaxRadius, Cbrt(Cube(d.R) + Cube(other.R)));
                other.R = 0f;      // marked; taken out of the list after the pass
                any = true;
            }

            return any;
        }

        // ---- drawing -----------------------------------------------------------------------------------------------

        // A drop as a rectangle for the graphics card.
        private static void Describe(ref Drop d, ref Instance o, float seconds, float drawn)
        {
            float speed = (float)Math.Sqrt(d.VX * d.VX + d.VY * d.VY);
            float moving = Math.Min(1f, speed * 20f);

            // Along its travel and across it. A running drop is a teardrop: longer the faster it goes,
            // its back drawn out further than its front. The back also reaches at least as far as
            // the drop moves in a frame, so the trail it lays has no gaps.
            float ax = 1f, ay = 0f;
            if (speed > 1e-4f)
            {
                ax = d.VX / speed;
                ay = d.VY / speed;
            }

            // Flattened by the air it is also lower and longer, until only its streak is left.
            float flat = d.Flat;
            float front = d.R * drawn * (1f + moving * (0.3f + Math.Min(speed * 0.8f, 1.2f)) + 2f * flat);
            float back = Math.Max(front * (1f + 0.8f * moving), speed * seconds * 1.5f);

            float u = d.X * (1f / Period), v = d.Y * (1f / Period);
            o.U = u - (float)Math.Floor(u);
            o.V = v - (float)Math.Floor(v);
            o.AX = ax;
            o.AY = ay;
            o.Long = back * (1f / Period);
            o.Wide = d.R * drawn * 1.15f * (1f / Period);
            o.LocX = back / front;
            o.LocY = 1.15f;
            float full = Math.Min(1f, d.R * (1f / FullRadius));
            o.Height = full * (1f - flat);
            o.BackRatio = back / front;
            // What the head loses, the streak gains: a flattened drop lays a strong trail whatever
            // its size, so at speed the surface fills with streaks. Only air fast enough to tear
            // the streaks off as well thins them again.
            o.Trail = moving * (0.6f * full + (0.55f - 0.6f * full) * flat) * (1f - d.Torn);
            o.Pad = 0f;
        }

        private static void Put(ref int used, float px, float py, float a, float b, float c)
        {
            if (used >= MaxFlat)
                return;

            Flat[used].PX = px; Flat[used].PY = py; Flat[used].A = a; Flat[used].B = b; Flat[used].C = c; Flat[used].D = 0f;
            used++;
        }

        // An upright rectangle in map coordinates (0 to 1), carrying three flat values.
        private static void Quad(ref int used, float u0, float v0, float u1, float v1, float a, float b, float c)
        {
            Put(ref used, u0, v0, a, b, c);
            Put(ref used, u1, v0, a, b, c);
            Put(ref used, u1, v1, a, b, c);
            Put(ref used, u0, v0, a, b, c);
            Put(ref used, u1, v1, a, b, c);
            Put(ref used, u0, v1, a, b, c);
        }

        // A rectangle given in metres, to be wiped. The map repeats, so it may come out as up to four pieces.
        private static void Wipe(ref int used, float x0, float y0, float x1, float y1)
        {
            float u0 = x0 / Period, u1 = x1 / Period, w0 = y0 / Period, w1 = y1 / Period;
            float baseU = (float)Math.Floor(u0), baseW = (float)Math.Floor(w0);
            u0 -= baseU; u1 -= baseU; w0 -= baseW; w1 -= baseW;

            for (int su = 0; su <= (u1 > 1f ? 1 : 0); su++)
            for (int sw = 0; sw <= (w1 > 1f ? 1 : 0); sw++)
                Quad(ref used, Math.Max(0f, u0 - su), Math.Max(0f, w0 - sw), Math.Min(1f, u1 - su), Math.Min(1f, w1 - sw), 0f, 0f, 0f);
        }

        private static void Upload<T>(Buffer buffer, T[] data, int bytes) where T : struct
        {
            SharpDX.DataBox box = _context.MapSubresource(buffer, 0, MapMode.WriteDiscard, MapFlags.None);
            if (bytes > 0)
            {
                GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                try
                {
                    System.Buffer.MemoryCopy((void*)pin.AddrOfPinnedObject(), (void*)box.DataPointer, bytes, bytes);
                }
                finally
                {
                    pin.Free();
                }
            }

            _context.UnmapSubresource(buffer, 0);
        }

        // ---- Direct3D objects --------------------------------------------------------------------------------------

        private static void Create(Device device)
        {
            _device = device;
            _context = new DeviceContext(device);

            _maps = new Texture2D(device, new Texture2DDescription
            {
                Width = Resolution,
                Height = Resolution,
                ArraySize = 3,
                MipLevels = 1,
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });

            _targets = new RenderTargetView[3];
            for (int i = 0; i < 3; i++)
            {
                var slice = new RenderTargetViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = RenderTargetViewDimension.Texture2DArray };
                slice.Texture2DArray.MipSlice = 0;
                slice.Texture2DArray.FirstArraySlice = i;
                slice.Texture2DArray.ArraySize = 1;
                _targets[i] = new RenderTargetView(device, _maps, slice);
            }

            _view = new ShaderResourceView(device, _maps);
            _sampler = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Wrap,
                AddressV = TextureAddressMode.Wrap,
                AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });

            _flatBuffer = new Buffer(device, new BufferDescription(
                MaxFlat * sizeof(Vertex), ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0));
            _instanceBuffer = new Buffer(device, new BufferDescription(
                Instances.Length * sizeof(Instance), ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0));

            _shifts = new Buffer[4];
            for (int i = 0; i < 4; i++)
            {
                var shift = new Vector4(i & 1, i >> 1, 0, 0);
                _shifts[i] = Buffer.Create(device, BindFlags.ConstantBuffer, ref shift, 16, ResourceUsage.Immutable);
            }

            using (CompilationResult vsFlat = ShaderBytecode.Compile(ShaderSource, "VSFlat", "vs_5_0"))
            using (CompilationResult vsDrop = ShaderBytecode.Compile(ShaderSource, "VSDrop", "vs_5_0"))
            using (CompilationResult drop = ShaderBytecode.Compile(ShaderSource, "PSDrop", "ps_5_0"))
            using (CompilationResult flat = ShaderBytecode.Compile(ShaderSource, "PSFlat", "ps_5_0"))
            {
                _vsFlat = new VertexShader(device, vsFlat.Bytecode);
                _vsDrop = new VertexShader(device, vsDrop.Bytecode);
                _psDrop = new PixelShader(device, drop.Bytecode);
                _psFlat = new PixelShader(device, flat.Bytecode);
                _flatLayout = new InputLayout(device, vsFlat.Bytecode, new[]
                {
                    new InputElement("POSITION", 0, Format.R32G32_Float, 0, 0),
                    new InputElement("TEXCOORD", 0, Format.R32G32B32A32_Float, 8, 0),
                });
                _dropLayout = new InputLayout(device, vsDrop.Bytecode, new[]
                {
                    new InputElement("TEXCOORD", 0, Format.R32G32B32A32_Float, 0, 0, InputClassification.PerInstanceData, 1),
                    new InputElement("TEXCOORD", 1, Format.R32G32B32A32_Float, 16, 0, InputClassification.PerInstanceData, 1),
                    new InputElement("TEXCOORD", 2, Format.R32G32B32A32_Float, 32, 0, InputClassification.PerInstanceData, 1),
                });
            }

            _blendMax = Blend(device, true, BlendOperation.Maximum);
            _blendFade = Blend(device, true, BlendOperation.ReverseSubtract);
            _blendOff = Blend(device, false, BlendOperation.Add);

            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);

            foreach (RenderTargetView target in _targets)
                device.ImmediateContext.ClearRenderTargetView(target, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));

            _grid = 0;
            for (int i = 0; i < 3; i++)
                Planes[i].Count = 0;
        }

        private static BlendState Blend(Device device, bool on, BlendOperation operation)
        {
            BlendStateDescription description = BlendStateDescription.Default();
            description.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = on,
                SourceBlend = BlendOption.One,
                DestinationBlend = BlendOption.One,
                BlendOperation = operation,
                SourceAlphaBlend = BlendOption.One,
                DestinationAlphaBlend = BlendOption.One,
                AlphaBlendOperation = operation,
                RenderTargetWriteMask = ColorWriteMaskFlags.All,
            };
            return new BlendState(device, description);
        }

        /// <summary>One map's contents, four bytes a pixel (drops, wiped, trail, unused). For looking at it outside the game.</summary>
        public static byte[] ReadMap(int axis)
        {
            Texture2DDescription description = _maps.Description;
            description.ArraySize = 1;
            description.Usage = ResourceUsage.Staging;
            description.BindFlags = BindFlags.None;
            description.CpuAccessFlags = CpuAccessFlags.Read;

            using (var copy = new Texture2D(_device, description))
            {
                DeviceContext immediate = _device.ImmediateContext;
                immediate.CopySubresourceRegion(_maps, axis, null, copy, 0);
                SharpDX.DataBox box = immediate.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
                var result = new byte[Resolution * Resolution * 4];
                for (int y = 0; y < Resolution; y++)
                    Marshal.Copy(box.DataPointer + y * box.RowPitch, result, y * Resolution * 4, Resolution * 4);

                immediate.UnmapSubresource(copy, 0);
                return result;
            }
        }

        public static void Release()
        {
            ShaderResourceView view = _view;
            _view = null;

            Dispose(ref view);
            Dispose(ref _sampler);
            if (_targets != null)
            {
                for (int i = 0; i < _targets.Length; i++)
                    Dispose(ref _targets[i]);
                _targets = null;
            }

            if (_shifts != null)
            {
                for (int i = 0; i < _shifts.Length; i++)
                    Dispose(ref _shifts[i]);
                _shifts = null;
            }

            Dispose(ref _maps);
            Dispose(ref _flatBuffer);
            Dispose(ref _instanceBuffer);
            Dispose(ref _vsFlat);
            Dispose(ref _vsDrop);
            Dispose(ref _psDrop);
            Dispose(ref _psFlat);
            Dispose(ref _flatLayout);
            Dispose(ref _dropLayout);
            Dispose(ref _blendMax);
            Dispose(ref _blendFade);
            Dispose(ref _blendOff);
            Dispose(ref _raster);
            Dispose(ref _context);
            _device = null;
        }

        /// <summary>For a hot reload: let go of everything and allow a fresh start.</summary>
        public static void Reset()
        {
            Release();
            _failed = false;
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
