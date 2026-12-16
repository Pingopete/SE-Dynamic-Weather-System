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
    /// Rain drops near the camera: one system for every drop, whatever its size.
    ///
    /// A drop has a place and a size. There are no kinds of drop. It lands small, swells while it
    /// rains, and joins any drop it lands on. Its size decides the rest: gravity's pull grows with
    /// its volume, the wind's push with its face, its grip on the surface with its width. Once the
    /// pull and push beat the grip it lets go and runs, takes up every drop it touches, and leaves
    /// a trail. In enough wind it is smeared flat into a streak; in more, torn off altogether.
    ///
    /// Drops are drawn into "water maps": pictures of how much water lies where, which are faded
    /// a little each frame, never wiped. So the water a drop left behind is still there next frame,
    /// and a trail is the path the drop really took.
    ///
    /// Most drops are sitting still at any moment, and a sitting drop needs no work. It is drawn
    /// into the map and left there; only a fifteenth of them are looked at each frame, to let them
    /// swell or dry, to redraw them, and to see whether they should let go. Only the drops that
    /// are moving are stepped every frame. That is what makes tens of thousands of drops affordable.
    ///
    /// The map has to be laid onto blocks somehow, and blocks share no common unwrapping. So there
    /// are three maps, one looking along each axis of the grid the camera is in, each covering a
    /// square a couple of metres across around the camera. A surface reads the map it faces most
    /// squarely.
    ///
    /// A map holds four things per pixel:
    ///   red    drops that are moving, redrawn every frame; fades in a third of a second
    ///   green  where a drop has been lately (it wiped the mist and frost there); fades slowly
    ///   blue   the trail: a narrow line of water down the middle of a running drop's path
    ///   alpha  drops that are sitting; fades over twelve seconds unless redrawn, and is rubbed out
    ///          at once where a running drop passes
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
        public const float Period = 4.2f;
        public const float Reach = 1.85f;           // half the side of the square in use
        public const int Resolution = 3072;         // 1.4 mm a pixel on the nearest level; about 113 MB for each level's three maps
        public const float FullRadius = 0.008f;     // a drop this big is drawn at full height

        /// <summary>
        /// The maps come in nested sets ("levels"), each covering a larger square around the camera
        /// than the one before, at the same number of pixels. A level is the same simulation with
        /// every length multiplied by its scale: its square is that much wider and its drops that
        /// much larger, which is what its pixels can show at the distance it is seen from. Drops
        /// travel at the same real speed on every level. Must match WS_SIM_SCALES in Overlay.hlsli.
        /// </summary>
        public const int Levels = 3;
        public static readonly float[] Scales = { 1f, 2.85f, 8.11f };

        /// <summary>Half the side of the widest square: how far out there are drops at all (15 m).</summary>
        public static float FarReach => Reach * Scales[Levels - 1];

        private const int Maps = Levels * 3;

        private const int MaxSitting = 120000;      // per map
        private const int MaxMoving = 6000;
        private const float MinRadius = 0.0011f;
        private const float MaxRadius = 0.009f;
        private const int HashSide = 512;           // buckets across one period, 8 mm each
        private const int Slices = 15;              // a sitting drop is looked at once in this many frames

        /// <summary>
        /// In place of a grid's id when there is no grid within reach: the drops are worked out for the open ground
        /// (east, up and north for axes). Nothing reads those maps. They are kept going so that there is always a
        /// body of drops that has been out in the rain where the camera is; when a grid comes within reach its maps
        /// start with as many drops, of those sizes, as that held.
        /// </summary>
        public const long OnGround = -1;

        public struct Inputs
        {
            public bool Unseen;             // nothing reads the maps (see OnGround): only the nearest level is kept going, and stands for the rest
            public long Grid;               // which grid the maps belong to; they start afresh when it changes
            public Vector3 Camera;          // camera, in that grid's own metres
            public Vector3 Up;              // "up" in the grid's frame
            public Vector3 Air;             // air past the grid, in its frame, m/s
            public Vector3 Pane;            // which way the surface the camera looks at faces, in the grid's frame; zero if not known
            public float Seconds;           // time since the last step
            public float Level;             // how hard it is raining, 0 to 1
            public float Amount;            // the drop amount setting (1 = normal)
            public float Size;              // the drop size setting (1 = normal): how large drops are drawn
            public float Slip;              // how easily drops slide (1 = normal)
            public float Wander;            // how much a running drop's heading drifts (1 = normal)
            public float Vary;              // how uneven a running drop's speed is (1 = normal)
            public float Spread;            // how far apart the smallest and largest drops are (0 nearly alike, 2 very unlike)
            public float SmallGrip;         // how much harder small drops hold on than large ones (1 = normal, 0 = no harder)
            public Vector3 Fall;            // which way the rain is travelling past the grid, in its frame (wind and fall together); zero = land evenly everywhere
            public bool GlassOnly;          // drops are only drawn on glass: keep them only where the surface map shows glass
            public float Lee;               // the share of the rain that gets round as fine spray, to surfaces it does not fall on directly
            public float WipeSeconds;       // how long a path a drop has wiped stays clear of mist and frost; 0 = nine seconds
            public float Jag;               // how sharply a running drop's path kinks (1 = normal, 0 = smooth)
            public Scene.SurfaceMap[] Surfaces; // per level, which way the surfaces around the camera really face; null to assume they face along the grid's axes
        }

        // A drop that is moving.
        internal struct Drop
        {
            public float X, Y, R, VX, VY, Wander, Phase, Stride, Flat, Torn;
            public float Kink, KinkLeft;    // the sideways turn it is on now, and how far until the next
            public float Pace;      // its own share of the speed its size would give it
            public float Sway;      // how much its heading drifts, against the others
            public float Grip;      // how firmly it holds, against the others
        }

        internal sealed class Plane
        {
            // Sitting drops: a pool, with the free places kept on a stack.
            public readonly float[] X = new float[MaxSitting], Y = new float[MaxSitting], R = new float[MaxSitting], Grip = new float[MaxSitting];
            public readonly int[] Next = new int[MaxSitting];           // next in the same bucket, +1; 0 ends the chain
            public readonly int[] Free = new int[MaxSitting];
            public readonly int[] Buckets = new int[HashSide * HashSide];
            public int Used, FreeCount, Count, Cursor;
            public float Landing;       // rain that has arrived but not yet come to a whole drop
            public bool Placed;         // LastX and LastY hold where the square was last step
            public float LastX, LastY, Seeding;
            public float Tilt;          // how nearly level the surfaces this map stands for are: 0 upright, 1 level (see Set.ClearKeeping)

            // What is remembered of the water when the drops are thrown away (the camera has gone to another grid): how many
            // drops there were to the square metre, and the sizes of a handful of them. Not where they were or the trails they
            // had left: only how wet the surfaces were. The new square is given that many drops of those sizes at once.
            public float KeptDensity;
            public readonly float[] KeptR = new float[128];
            public int KeptCount;

            public readonly Drop[] Moving = new Drop[MaxMoving];
            public int MovingCount;

            public void Remember(float side)
            {
                KeptCount = 0;
                KeptDensity = side > 0f ? Count / (side * side) : 0f;
                for (int n = 0; n < 512 && KeptCount < KeptR.Length && Used > 0; n++)
                {
                    float r = R[Rng.Next(Used)];
                    if (r > 0f)
                        KeptR[KeptCount++] = r;
                }

                if (KeptCount == 0)
                    KeptDensity = 0f;
            }

            public void Clear()
            {
                Array.Clear(R, 0, R.Length);
                Array.Clear(Buckets, 0, Buckets.Length);
                Used = FreeCount = Count = Cursor = MovingCount = 0;
                Landing = 0f;
                Placed = false;
                Seeding = 0f;
            }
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

        private const int MaxFlat = Maps * (6 + 4 * 4 * 6);
        private const int MaxInstances = Maps * (MaxSitting / Slices + 4000 + MaxMoving);

        // (Made on first use and let go in Reset: a hot reload leaves the old copy of this class loaded for good, and with it whatever its
        // statics still hold, some 48 MB with the two sets' drops.)
        private static Instance[] _instances;
        private static Vertex[] _flat;
        private static Instance[] Instances => _instances ?? (_instances = new Instance[MaxInstances]);
        private static Vertex[] Flat => _flat ?? (_flat = new Vertex[MaxFlat]);
        private static readonly int[] FirstFlat = new int[Maps], BandVertices = new int[Maps];
        private static readonly int[] FirstSitting = new int[Maps], SittingDrawn = new int[Maps], FirstMoving = new int[Maps], MovingDrawn = new int[Maps];

        /// <summary>
        /// One independent body of water: its drops and the maps they are drawn into. There are two.
        /// The main one belongs to the grid the camera is in or beside. The visor's is a small one
        /// laid over a dome around the eye, for rain on a helmet visor in first person. Both are
        /// worked by the same rules and drawn with the same shaders; `_set` says which one a step
        /// is working on.
        /// </summary>
        internal sealed class Set
        {
            public readonly string Name;
            public readonly float Period, Reach;    // metres the maps repeat over; half the side of the square in use
            public readonly int Resolution, HashSide, Levels;
            public readonly int OnlyAxis;           // -1: a map for each axis; otherwise only that axis has one
            public readonly Plane[] Planes;
            public Texture2D Maps;
            public RenderTargetView[] Targets;
            public ShaderResourceView View;
            public long Grid;
            public int Frame;
            public float Hurry;     // seconds left of catching up after a start from nothing (see Step)
            public readonly float[] FadeDebt, Waited, StepSeconds, FadeSteps;
            public readonly bool[] Stepped;

            public int MapCount => Levels * 3;

            public Set(string name, float period, float reach, int resolution, int hashSide, int levels, int onlyAxis)
            {
                Name = name; Period = period; Reach = reach; Resolution = resolution; HashSide = hashSide; Levels = levels; OnlyAxis = onlyAxis;
                Planes = new Plane[levels * 3];
                for (int i = 0; i < Planes.Length; i++)
                    Planes[i] = onlyAxis < 0 || i % 3 == onlyAxis ? new Plane() : null;
                FadeDebt = new float[levels * 4];
                Waited = new float[levels];
                StepSeconds = new float[levels];
                FadeSteps = new float[levels * 4];
                Stepped = new bool[levels];
            }

            public int MovingCount
            {
                get
                {
                    int count = 0;
                    foreach (Plane plane in Planes)
                        count += plane != null ? plane.MovingCount : 0;
                    return count;
                }
            }

            public int DropCount
            {
                get
                {
                    int count = MovingCount;
                    foreach (Plane plane in Planes)
                        count += plane != null ? plane.Count : 0;
                    return count;
                }
            }

            public void Clear()
            {
                foreach (Plane plane in Planes)
                    plane?.Clear();
            }

            /// <summary>Clears the drops but remembers how wet things were, so the next square starts as wet.</summary>
            public void ClearKeeping(Vector3 up)
            {
                foreach (Plane plane in Planes)
                {
                    if (plane == null)
                        continue;
                    plane.Remember(2f * Reach);
                    plane.Clear();
                }

                // What was remembered goes to the map that will stand for surfaces of the same slant, not to the one with
                // the same number. A map of upright surfaces holds few drops, with trails, because the big ones run off; a
                // map of level ones holds many big ones, because nothing runs. The new frame's axes need not be the old
                // one's (a base whose "up" is another axis than the ground's, or a ship's): given by number, a window got
                // what a floor had held, and every drop on it let go at once.
                for (int level = 0; level < Levels; level++)
                {
                    Plane[] three = { Planes[level * 3], Planes[level * 3 + 1], Planes[level * 3 + 2] };
                    if (three[0] == null || three[1] == null || three[2] == null)
                        continue;

                    var tilts = new float[3];
                    var density = new float[3];
                    var counts = new int[3];
                    var sizes = new float[3][];
                    for (int axis = 0; axis < 3; axis++)
                    {
                        tilts[axis] = three[axis].Tilt;
                        density[axis] = three[axis].KeptDensity;
                        counts[axis] = three[axis].KeptCount;
                        sizes[axis] = (float[])three[axis].KeptR.Clone();
                    }

                    for (int axis = 0; axis < 3; axis++)
                    {
                        float tilt = Math.Abs(axis == 0 ? up.X : axis == 1 ? up.Y : up.Z);
                        int from = counts[axis] > 0 ? axis : -1;
                        for (int other = 0; other < 3; other++)
                        {
                            if (counts[other] > 0 && (from < 0 || Math.Abs(tilts[other] - tilt) < Math.Abs(tilts[from] - tilt) - 0.05f))
                                from = other;
                        }

                        three[axis].KeptDensity = from >= 0 ? density[from] : 0f;
                        three[axis].KeptCount = from >= 0 ? counts[from] : 0;
                        if (from >= 0)
                            Array.Copy(sizes[from], three[axis].KeptR, sizes[from].Length);
                    }

                    // A wider level with nothing remembered takes what the nearest level has for the same slant. Every level
                    // is the same simulation in its own lengths, with as many drops to its own square and of the same sizes
                    // in its own measure: and on the open ground only the nearest is kept going (Inputs.Unseen).
                    for (int axis = 0; axis < 3 && level > 0; axis++)
                    {
                        Plane first = Planes[axis];
                        if (three[axis].KeptCount > 0 || first == null || first.KeptCount <= 0)
                            continue;
                        three[axis].KeptDensity = first.KeptDensity;
                        three[axis].KeptCount = first.KeptCount;
                        Array.Copy(first.KeptR, three[axis].KeptR, first.KeptR.Length);
                    }
                }
            }
        }

        private static Set _main, _visor;
        public static Set Main => _main ?? (_main = new Set("grid", Period, Reach, Resolution, HashSide, Levels, -1));

        /// <summary>
        /// The visor: one map, looking along the view, 1.2 m across at 0.6 mm a pixel (the visor is a
        /// hand's width from the eye, so its drops are seen far larger than those on a window). Only
        /// the middle of it is in view at the usual scale; the rest is there for the scale setting.
        /// </summary>
        public static Set Visor => _visor ?? (_visor = new Set("visor", 1.2f, 0.52f, 2048, 64, 1, 2));

        private static Set _set;
        private static readonly Random Rng = new Random(12345);

        private static Device _device;
        private static DeviceContext _context;
        private static SamplerState _sampler;
        private static Buffer _flatBuffer, _instanceBuffer;
        private static Buffer[] _shifts;
        private static VertexShader _vsFlat, _vsDrop;
        private static PixelShader _psMoving, _psSitting, _psRub, _psFlat;
        private static InputLayout _flatLayout, _dropLayout;
        private static BlendState _blendMoving, _blendSitting, _blendRub, _blendFade, _blendOff;
        private static RasterizerState _raster;
        private static bool _failed;
        private static int _drawn;

        /// <summary>The main maps, for the shader. Null until the first step.</summary>
        public static ShaderResourceView View => _main?.View;
        public static SamplerState Sampler => _sampler;

        public static int DropCount => _main?.DropCount ?? 0;
        public static int MovingCount => _main?.MovingCount ?? 0;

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

// loc: x along the drop's travel, y across, its edge at 1. par: x = height at its middle,
// y = how much longer its back is than its front (1 = round), z = how much trail it lays.
float Shape(DropOut i)
{
    float2 d = i.loc;
    d.x = lerp(d.x, d.x / i.par.y, step(d.x, 0.0));
    d.y /= 1.0 - 0.45 * saturate(-d.x) * saturate(i.par.y - 1.0);
    return dot(d, d);
}

// A moving drop: itself (red), where it wipes (green), the trail it lays (blue). Only a drop that
// still stands up from the surface wipes; one smeared flat into a streak runs over the mist.
float4 PSMoving(DropOut i) : SV_Target
{
    float r = Shape(i);
    float narrow = i.loc.y / 0.42;
    return float4(saturate(1.0 - r) * i.par.x, step(r, 1.25) * saturate(i.par.x * 8.0), saturate(1.0 - narrow * narrow) * step(r, 1.0) * i.par.z, 0.0);
}

// A sitting drop (alpha).
float4 PSSitting(DropOut i) : SV_Target
{
    return float4(0.0, 0.0, 0.0, saturate(1.0 - dot(i.loc, i.loc)) * i.par.x);
}

// Where a moving drop that still stands up passes, the sitting water is rubbed out (alpha to 0).
float4 PSRub(DropOut i) : SV_Target
{
    clip(min(1.25 - Shape(i), i.par.x * 8.0 - 0.3));
    return float4(0.0, 0.0, 0.0, 0.0);
}";

        // What is the same for every drop on the map being stepped.
        /// <summary>Every shader this draws with: its text, its name in the text, and what kind it is.</summary>
        internal static void Shaders(System.Collections.Generic.List<string[]> into)
        {
            foreach (string one in new[] { "VSFlat:vs_5_0", "VSDrop:vs_5_0", "PSMoving:ps_5_0", "PSSitting:ps_5_0", "PSRub:ps_5_0", "PSFlat:ps_5_0" })
                into.Add(new[] { ShaderSource, one.Split(':')[0], one.Split(':')[1] });
        }

        private static float _falling;
        private static float _downX, _downY, _airX, _airY, _shearPerSize, _seconds, _level, _wander, _vary, _boil, _dry, _maxR = 0.0048f, _smallGrip = 1f, _jag = 1f, _rain = 1f;
        private static Vector3 _down3, _air3;
        private static int _axis, _surfaceN;
        private static float _gravityK, _windK, _shearK, _surfaceInv;
        private static Vector3[] _surface;
        private static float _hurry = 1f;
        private static byte[] _glass;       // the surface map's kinds for this map, when only glass is to hold drops; else null
        private static Vector2 _centre;
        private static Vector3 _fall3;      // unit; zero when rain lands evenly
        private static float _lee;
        private static float _pace = 1f;    // 1 / the level's scale: a drop's real speed, in the level's own lengths

        /// <summary>Moves the drops on by one frame and redraws the maps. Render thread.</summary>
        public static bool Step(Device device, ref Inputs input)
        {
            return Step(Main, device, ref input);
        }

        /// <summary>The same for either body of water: the grid's, or the visor's.</summary>
        public static bool Step(Set set, Device device, ref Inputs input)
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

                _set = set;
                bool fresh = _set.Maps == null;
                if (fresh)
                    CreateMaps(device);

                if (input.Grid != _set.Grid || fresh)
                {
                    _set.Grid = input.Grid;
                    if (ReferenceEquals(_set, Main))
                        Plugin.Log(input.Grid == OnGround ? "Rain drops: no grid within reach; kept going on the open ground, so the next glass to come near is as wet as it should be." : "Rain drops: now worked out for grid " + input.Grid + ".");
                    if (fresh)
                    {
                        _set.Clear();
                        _set.Hurry = ReferenceEquals(_set, Main) ? 3f : 0f;      // (not the visor: it has just been put on, and is dry)
                    }
                    else
                        _set.ClearKeeping(input.Up);
                    foreach (RenderTargetView target in _set.Targets)
                        _context.ClearRenderTargetView(target, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                }

                float seconds = MathHelper.Clamp(input.Seconds, 0f, 0.05f);
                float slip = input.Slip > 0f ? input.Slip : 1f;

                // Starting from nothing (the plugin has just been loaded, into rain that has been falling a while): for the first
                // three seconds rain lands and drops swell twenty times as fast, a minute's worth, so the glass is as wet as
                // glass out in that rain would be, almost at once. Drops run at their own pace throughout.
                _hurry = _set.Hurry > 0f ? 20f : 1f;
                _set.Hurry = Math.Max(_set.Hurry - seconds, 0f);

                // How big a drop can get. Drops grow by swelling and by taking up one another, so left
                // alone the running ones end up many times the size of the ones they run through. This
                // sets the ceiling, from 3 mm (all drops much alike) to 9 mm. How a drop behaves goes by
                // its size against this ceiling, so whatever the ceiling, the biggest drops are the ones
                // that run.
                _maxR = 0.003f + 0.003f * MathHelper.Clamp(input.Spread, 0f, 2f);
                float drawn = input.Size > 0f ? input.Size : 1f;

                // What to take off each of the four values this frame. The maps hold whole steps of
                // 1/255, so the amount is saved up until it comes to at least one step: otherwise at
                // a high frame rate nothing would ever fade.
                //
                // The nearest level is stepped every frame. The two wider ones take turns, each
                // stepped every other frame for the time of both: their drops cross a pixel far more
                // slowly, so nothing is seen of it, and it saves a third of the work.
                _set.Frame++;
                for (int level = 0; level < _set.Levels; level++)
                {
                    _set.Waited[level] = Math.Min(_set.Waited[level] + seconds, 0.1f);
                    _set.Stepped[level] = level == 0 || (!input.Unseen && (_set.Frame & 1) == (level & 1));
                    if (input.Unseen && level > 0)
                        _set.Waited[level] = 0f;        // (not kept going at all: see Inputs.Unseen)
                    if (!_set.Stepped[level])
                        continue;

                    float waited = _set.Waited[level];
                    _set.Waited[level] = 0f;
                    _set.StepSeconds[level] = waited;
                    _set.FadeSteps[level * 4] = Owed(level * 4, waited / 0.35f);
                    _set.FadeSteps[level * 4 + 1] = Owed(level * 4 + 1, waited / (input.WipeSeconds > 0f ? Math.Max(input.WipeSeconds, 0.5f) : 9f));
                    _set.FadeSteps[level * 4 + 2] = Owed(level * 4 + 2, waited / 4f);
                    _set.FadeSteps[level * 4 + 3] = Owed(level * 4 + 3, waited / 12f);
                }

                int flat = 0;
                _drawn = 0;
                for (int map = 0; map < _set.MapCount; map++)
                {
                    // Each level is worked in its own lengths: real metres divided by its scale. In
                    // those lengths every level is the same size and holds drops of the same sizes,
                    // so one set of rules serves them all.
                    int level = map / 3, axis = map % 3;
                    if (!_set.Stepped[level] || (_set.OnlyAxis >= 0 && axis != _set.OnlyAxis))
                        continue;

                    seconds = _set.StepSeconds[level];
                    float scale = Scales[level];
                    Plane plane = _set.Planes[map];
                    plane.Tilt = Math.Abs(axis == 0 ? input.Up.X : axis == 1 ? input.Up.Y : input.Up.Z);
                    _centre = Across(input.Camera, axis) / scale;
                    _pace = 1f / scale;

                    // A map stands for surfaces facing along its axis, so by default a drop on it gets
                    // the part of gravity and of the wind that lies in the map's plane. For the map the
                    // viewed pane reads, use the pane's real slant: the part of each along the glass.
                    Vector3 down = -input.Up, air = input.Air;
                    Vector3 pane = input.Pane;
                    // The same slight preference among the axes as the shader has, so that a pane at
                    // exactly 45 degrees (the commonest slant) reads one map, the one corrected here.
                    float px = Math.Abs(pane.X), py = Math.Abs(pane.Y) * 1.03f, pz = Math.Abs(pane.Z) * 1.06f;
                    int paneAxis = px >= py && px >= pz ? 0 : (py >= pz ? 1 : 2);
                    if (pane.LengthSquared() > 0.5f && paneAxis == axis)
                    {
                        down -= pane * Vector3.Dot(down, pane);
                        air -= pane * Vector3.Dot(air, pane);
                    }

                    Vector2 down2 = Across(down, axis), air2 = Across(air, axis);
                    float density = MathHelper.Clamp(WeatherState.WeatherDensity, 0f, 2f);
                    float gravity = WeatherState.GravityPace * MathHelper.Clamp(WeatherState.Gravity, 0f, 1.5f) * slip;
                    float wind = input.Air.Length() * WeatherState.WindPace * density * WeatherState.RainWindPush * slip;
                    _downX = down2.X * gravity;
                    _downY = down2.Y * gravity;
                    _airX = air2.X * wind;
                    _airY = air2.Y * wind;

                    // Shear: how hard the air crossing this surface pulls at a drop, against the surface
                    // tension holding the drop together. It grows with the square of the air's speed,
                    // with the air's density and with the drop's size. Everything a wind does to a drop
                    // follows from this one number, smoothly: there are no speed bands.
                    _shearPerSize = (air2.X * air2.X + air2.Y * air2.Y) * density / 400f;

                    // With a surface map, each drop is driven along the surface it is really on (see Drive).
                    _down3 = -input.Up;
                    _air3 = input.Air;
                    _axis = axis;
                    _gravityK = gravity;
                    _windK = wind;
                    _shearK = density / 400f;
                    Scene.SurfaceMap surface = input.Surfaces != null && level < input.Surfaces.Length ? input.Surfaces[level] : null;
                    _surface = surface != null && surface.Grid == input.Grid ? surface.Normals[axis] : null;
                    // Drops are kept over the whole square whether or not they are only to be SEEN on glass (that is the shader's
                    // business: with "drops on glass only" anything that is not glass does not read the map). They used to be
                    // thrown away here wherever the map of surfaces did not show glass, to save work. But a map of drops is flat: a
                    // drop at a place on it shows on whatever faces that way at that place, near or far. Kept everywhere, a window
                    // that comes into a square finds the drops already there, as glass that has been out in the rain should. Thrown
                    // away, every window came in bare and filled over a minute: walking up to one, the nearest square (two metres
                    // round the camera) had held no glass and so no drops, and the pane went bare from the camera outwards; and
                    // a kind of window the map of surfaces did not know for glass never got a drop at all.
                    _glass = null;
                    _surfaceN = surface != null ? surface.N : 1;
                    _surfaceInv = surface != null ? scale / surface.Cell : 1f;
                    _fall3 = input.Fall.LengthSquared() > 1e-6f ? Vector3.Normalize(input.Fall) : Vector3.Zero;
                    _lee = MathHelper.Clamp(input.Lee, 0f, 1f);
                    _smallGrip = input.SmallGrip;
                    _rain = MathHelper.Clamp(input.Amount, 0f, 20f);
                    _jag = input.Jag;
                    _seconds = seconds;
                    _level = input.Level;

                    // How much of the rain rate is landing. With the rate set by hand, that goes by how
                    // hard it is raining. With the rate on auto it is itself worked out from how hard
                    // it is raining, so it is not scaled by that a second time: only brought in
                    // from nothing over the first of the rain. (Scaled twice, rain of a fifth
                    // strength landed a twenty-fifth as many drops as the heaviest, and swelled them
                    // a twenty-fifth as fast: in an ordinary shower hardly a drop showed for minutes.)
                    _falling = WeatherState.RainDropAmountAuto ? Math.Min(input.Level * 6f, 1f) : input.Level;

                    // Drops dry out once the rain has all but stopped, not whenever it is less than the
                    // heaviest. (In proportion to the shortfall from full intensity, a moderate rain
                    // dried drops nearly as fast as it swelled them.)
                    _dry = 0.00025f * Math.Max(0f, 1f - input.Level * 5f);
                    _wander = input.Wander;
                    _vary = input.Vary;
                    // Water boils off only in near-vacuum: nothing above a quarter of an atmosphere,
                    // rising to a couple of seconds for a drop in none. (It was in proportion to any
                    // shortfall from a full atmosphere, which at altitude shrank every drop faster than
                    // rain could swell it, so none ever grew heavy enough to run.)
                    float thin = Math.Max(0f, 1f - WeatherState.WeatherAir / 0.25f);
                    _boil = 0.002f * thin * thin;

                    // Order matters for what is drawn: sitting drops first, then moving ones.
                    FirstSitting[map] = _drawn;
                    StepMoving(plane);
                    StepSitting(plane, drawn);
                    SeedEntered(plane, drawn);
                    Arrive(plane, input.Amount, drawn);
                    SittingDrawn[map] = _drawn - FirstSitting[map];

                    FirstMoving[map] = _drawn;
                    for (int i = 0; i < plane.MovingCount && _drawn < MaxInstances; i++)
                        Describe(ref plane.Moving[i], ref Instances[_drawn++], seconds, drawn);
                    MovingDrawn[map] = _drawn - FirstMoving[map];

                    FirstFlat[map] = flat;
                    Quad(ref flat, 0f, 0f, 1f, 1f, _set.FadeSteps[level * 4], _set.FadeSteps[level * 4 + 1], _set.FadeSteps[level * 4 + 2], _set.FadeSteps[level * 4 + 3]);

                    int bandStart = flat;
                    float edge = _set.Period * 0.5f;
                    Wipe(ref flat, _centre.X - edge, _centre.Y - edge, _centre.X - _set.Reach, _centre.Y + edge);
                    Wipe(ref flat, _centre.X + _set.Reach, _centre.Y - edge, _centre.X + edge, _centre.Y + edge);
                    Wipe(ref flat, _centre.X - _set.Reach, _centre.Y - edge, _centre.X + _set.Reach, _centre.Y - _set.Reach);
                    Wipe(ref flat, _centre.X - _set.Reach, _centre.Y + _set.Reach, _centre.X + _set.Reach, _centre.Y + edge);
                    BandVertices[map] = flat - bandStart;
                }

                Upload(_flatBuffer, Flat, flat * sizeof(Vertex));
                Upload(_instanceBuffer, Instances, _drawn * sizeof(Instance));

                GpuTime.Open(_context);
                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.Rasterizer.State = _raster;
                _context.Rasterizer.SetViewport(0, 0, _set.Resolution, _set.Resolution);

                for (int axis = 0; axis < _set.MapCount; axis++)
                {
                    if (!_set.Stepped[axis / 3] || (_set.OnlyAxis >= 0 && axis % 3 != _set.OnlyAxis))
                        continue;

                    _context.OutputMerger.SetRenderTargets(_set.Targets[axis]);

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

                    _context.InputAssembler.InputLayout = _dropLayout;
                    _context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_instanceBuffer, sizeof(Instance), 0));
                    _context.VertexShader.Set(_vsDrop);

                    // Moving drops rub out the sitting water under them; then the sitting drops looked
                    // at this frame are redrawn; then the moving drops themselves.
                    Draw(_psRub, _blendRub, FirstMoving[axis], MovingDrawn[axis]);
                    Draw(_psSitting, _blendSitting, FirstSitting[axis], SittingDrawn[axis]);
                    Draw(_psMoving, _blendMoving, FirstMoving[axis], MovingDrawn[axis]);
                }

                GpuTime.Close(_context, ReferenceEquals(_set, Main) ? "drops on glass and surfaces: their water maps" : "drops on the visor: their water map");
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

        private static void Draw(PixelShader shader, BlendState blend, int first, int count)
        {
            if (count <= 0)
                return;

            _context.PixelShader.Set(shader);
            _context.OutputMerger.SetBlendState(blend);
            for (int copy = 0; copy < 4; copy++)
            {
                _context.VertexShader.SetConstantBuffer(0, _shifts[copy]);
                _context.DrawInstanced(6, count, 0, first);
            }
        }

        /// <summary>The same, with the inputs spelled out. For running it outside the game.</summary>
        public static bool StepFor(Device device, long grid, Vector3 camera, Vector3 up, Vector3 air, float seconds, float level, float amount)
        {
            var input = new Inputs { Grid = grid, Unseen = grid == OnGround, Camera = camera, Up = up, Air = air, Seconds = seconds, Level = level, Amount = amount, Size = 1f, Slip = 1f, Wander = 1f, Vary = 1f, Spread = 0.6f, SmallGrip = 1f, Jag = 1f };
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            bool ok = Step(device, ref input);
            LastStepTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
            return ok;
        }

        /// <summary>How long the last StepFor took, in Stopwatch ticks.</summary>
        public static long LastStepTicks;

        /// <summary>The two coordinates a map looking along `axis` is laid out in. Must match the shader.</summary>
        private static Vector2 Across(Vector3 v, int axis)
        {
            return axis == 0 ? new Vector2(v.Y, v.Z) : axis == 1 ? new Vector2(v.X, v.Z) : new Vector2(v.X, v.Y);
        }

        private static float Owed(int channel, float amount)
        {
            _set.FadeDebt[channel] += amount;
            float steps = (float)Math.Floor(_set.FadeDebt[channel] * 255f);
            _set.FadeDebt[channel] -= steps / 255f;
            return steps / 255f;
        }

        // ---- the rules ---------------------------------------------------------------------------------------------

        private static float Smooth(float a, float b, float x)
        {
            float t = MathHelper.Clamp((x - a) / (b - a), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        // What a drop of radius `r` would do here if nothing held it: its velocity, and how flat the
        // air smears it (0 a bead, towards 1 a streak) and how far it is torn off (0 through the
        // whole range where drops are streaks, rising only in air fast enough to strip those too).
        // Gravity's pull grows with a drop's volume and its grip with its width, so speed down a
        // wall goes with the square of its size; the wind's push grows with its face, and levels off
        // at a top speed that rises as the drop flattens.
        private static void Drive(float x, float y, float r, out float wantX, out float wantY, out float flat, out float torn)
        {
            float size = r / _maxR;
            if (size > 1.2f)
                size = 1.2f;

            // By default a drop gets the part of gravity and wind lying in its map's plane. Where the
            // surface map knows which way the surface under the drop really faces, it gets the part
            // lying along that surface instead: down the slope of a slanted pane, and up it in a
            // head wind.
            float downX = _downX, downY = _downY, airX = _airX, airY = _airY, shearPerSize = _shearPerSize;
            if (_surface != null)
            {
                int cell = ((int)Math.Floor(x * _surfaceInv) & (_surfaceN - 1)) + ((int)Math.Floor(y * _surfaceInv) & (_surfaceN - 1)) * _surfaceN;
                Vector3 n = _surface[cell];
                if (n.X != 0f || n.Y != 0f || n.Z != 0f)
                {
                    Vector2 d2 = Across(_down3 - n * Vector3.Dot(_down3, n), _axis);
                    Vector2 a2 = Across(_air3 - n * Vector3.Dot(_air3, n), _axis);
                    downX = d2.X * _gravityK;
                    downY = d2.Y * _gravityK;
                    airX = a2.X * _windK;
                    airY = a2.Y * _windK;
                    shearPerSize = (a2.X * a2.X + a2.Y * a2.Y) * _shearK;
                }
            }

            float shear = shearPerSize * size;
            flat = shear * shear / (1f + shear * shear);
            torn = shear * shear / (shear * shear + 36f);

            float blownX = airX * size, blownY = airY * size;
            float top = WeatherState.MaxWindPace + 3.5f * flat;
            float ease = top / (float)Math.Sqrt(blownX * blownX + blownY * blownY + top * top);
            wantX = downX * size * size + blownX * ease;
            wantY = downY * size * size + blownY * ease;
        }

        // With drops drawn on glass only, a drop anywhere else is work for nothing: most of every
        // map is not glass. Is there glass at this spot, or in a cell beside it? (The cells beside
        // count so that drops at the very edge of a pane are kept.)
        private static bool OnGlass(float x, float y)
        {
            int cx = (int)Math.Floor(x * _surfaceInv), cy = (int)Math.Floor(y * _surfaceInv), mask = _surfaceN - 1;
            byte[] kinds = _glass;
            return kinds[(cx & mask) + (cy & mask) * _surfaceN] == 2
                || kinds[((cx + 1) & mask) + (cy & mask) * _surfaceN] == 2 || kinds[((cx - 1) & mask) + (cy & mask) * _surfaceN] == 2
                || kinds[(cx & mask) + ((cy + 1) & mask) * _surfaceN] == 2 || kinds[(cx & mask) + ((cy - 1) & mask) * _surfaceN] == 2;
        }

        // How much of the rain reaches the surface at this spot, 0 to 1, and how much of that is
        // rain falling straight onto it (the rest is spray).
        //
        // Rain falling onto a surface: in proportion to how squarely the surface faces the way the
        // rain is coming from. Full when square on, none when the rain runs parallel to it or it
        // faces away. Spray: a small share carried round by the air to every surface, most to one
        // side-on to the rain and least to one facing straight away. One rule for every surface;
        // there is no separate lee side.
        //
        // Where the surface map does not say which way the surface faces (plain armour, or no
        // surface at all), the better of the two ways it could face along this map's axis is taken.
        private static float Exposure(float x, float y, out float direct)
        {
            direct = 1f;
            if (_fall3.X == 0f && _fall3.Y == 0f && _fall3.Z == 0f)
                return 1f;

            float facing;
            Vector3 n = Vector3.Zero;
            if (_surface != null)
                n = _surface[((int)Math.Floor(x * _surfaceInv) & (_surfaceN - 1)) + ((int)Math.Floor(y * _surfaceInv) & (_surfaceN - 1)) * _surfaceN];

            if (n.X != 0f || n.Y != 0f || n.Z != 0f)
                facing = -Vector3.Dot(n, _fall3);
            else
                facing = Math.Abs(_axis == 0 ? _fall3.X : _axis == 1 ? _fall3.Y : _fall3.Z);

            direct = facing > 0f ? facing : 0f;
            float spray = _lee * (0.35f + 0.325f * (facing + 1f));
            float all = direct + spray * (1f - direct);
            if (all > 1f) all = 1f;
            direct = all > 1e-5f ? direct / all : 0f;
            return all;
        }

        // The speed below which a drop of this size stays put. `hold` is the drop's own grip
        // against the others, so that drops of one size do not all let go together.
        private static float GripSpeed(float r, float hold)
        {
            // A large drop lets go at 0.04 m/s. A smaller one holds harder, by an amount the "small
            // drop grip" setting scales: at 0 every drop lets go as easily as the largest.
            return (0.04f + 0.15f * _smallGrip * (1f - Math.Min(r / _maxR, 1f))) * hold;
        }

        // ---- moving drops: stepped every frame ---------------------------------------------------------------------

        private static void StepMoving(Plane plane)
        {
            Drop[] drops = plane.Moving;
            float seconds = _seconds;
            float rootSeconds = (float)Math.Sqrt(seconds);
            float ease = Math.Min(1f, seconds / 0.025f);     // quick enough that a kink stays a kink

            for (int i = plane.MovingCount - 1; i >= 0; i--)
            {
                ref Drop d = ref drops[i];
                Drive(d.X, d.Y, d.R, out float wantX, out float wantY, out d.Flat, out d.Torn);

                float wantSpeed = (float)Math.Sqrt(wantX * wantX + wantY * wantY);
                float grip = GripSpeed(d.R, d.Grip);
                float free = Smooth(grip * 0.8f, grip * 1.25f, wantSpeed) * d.Pace;
                wantX *= free;
                wantY *= free;
                wantSpeed *= free;

                // A heading of its own: it drifts to one side and back. Wind straightens it, but
                // never quite.
                d.Wander += ((float)Rng.NextDouble() - 0.5f) * 2f * rootSeconds * 1.8f - d.Wander * seconds * 0.9f;
                // And it kinks. A real drop does not sweep a smooth curve: it catches on the surface
                // every centimetre or so and goes off at a new angle, so its trail is a run of short
                // straight pieces. Each piece is a few millimetres to a couple of centimetres long.
                d.KinkLeft -= wantSpeed * seconds * _pace;
                if (d.KinkLeft <= 0f)
                {
                    d.Kink = ((float)Rng.NextDouble() - 0.5f) * 1.8f * _jag;
                    d.KinkLeft = 0.003f + 0.018f * (float)Rng.NextDouble();
                }

                float straighten = 1f - 0.7f * Smooth(0.35f, 0.9f, wantSpeed);
                float angle = (d.Wander * 0.4f * _wander * d.Sway + d.Kink) * straighten;
                float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                float turnedX = wantX * cos - wantY * sin;
                wantY = wantX * sin + wantY * cos;
                wantX = turnedX;

                // A speed of its own: it hangs, lets go, runs at up to three times its pace, and
                // catches again, on its own rhythm.
                d.Phase += wantSpeed * seconds * _pace / d.Stride;
                float f = d.Phase - (float)Math.Floor(d.Phase);
                float surge = Math.Max(0f, 1f + (3f * f * f - 1f) * Math.Min(_vary, 1.5f));
                wantX *= surge;
                wantY *= surge;

                d.VX += (wantX - d.VX) * ease;
                d.VY += (wantY - d.VY) * ease;
                d.X += d.VX * seconds * _pace;
                d.Y += d.VY * seconds * _pace;

                float speed = (float)Math.Sqrt(d.VX * d.VX + d.VY * d.VY);

                // It leaves water behind in its trail and shrinks; thin air boils it off; fast air
                // tears it off.
                d.R -= seconds * (speed * 0.0008f + _dry + _boil + 0.03f * d.Torn * d.Torn);

                // It takes up every sitting drop it touches.
                for (int guard = 0; guard < 4; guard++)
                {
                    int hit = Touching(plane, d.X, d.Y, d.R);
                    if (hit < 0)
                        break;

                    d.R = Math.Min(_maxR, Cbrt(Cube(d.R) + Cube(plane.R[hit])));
                    RemoveSitting(plane, hit);
                }

                bool gone = d.R < MinRadius || Math.Abs(d.X - _centre.X) > _set.Reach || Math.Abs(d.Y - _centre.Y) > _set.Reach
                    || (_glass != null && !OnGlass(d.X, d.Y));

                // Nothing moving it any more and it has come to rest: it is a sitting drop again.
                if (!gone && wantSpeed < 0.002f && speed < 0.004f)
                {
                    AddSitting(plane, d.X, d.Y, d.R, d.Grip);
                    gone = true;
                }

                if (gone)
                    drops[i] = drops[--plane.MovingCount];
            }
        }

        // ---- sitting drops: a fifteenth of them looked at each frame -----------------------------------------------

        private static void StepSitting(Plane plane, float drawn)
        {
            if (plane.Used == 0)
                return;

            int visit = plane.Used / Slices + 1;
            float since = _seconds * Slices;        // about how long since each of these was last looked at
            // It swells at a rate set against the size ceiling: at a rain rate of 1, about a minute of
            // the heaviest rain takes a newly landed drop to the size that lets go on a wall. This is
            // the rain that falls straight onto the drop, so it goes with the rain rate too.
            // (How much of that rain reaches this drop goes by the surface it is on: see Exposure.)
            float swell = since * 0.003f * _maxR * _falling * _rain * _hurry;
            float loss = since * (_dry + _boil);

            for (int n = 0; n < visit; n++)
            {
                int i = plane.Cursor;
                plane.Cursor = plane.Cursor + 1 >= plane.Used ? 0 : plane.Cursor + 1;

                float r = plane.R[i];
                if (r <= 0f)
                    continue;

                float x = plane.X[i], y = plane.Y[i];

                // It swells while it rains and dries when it does not.
                // And it loses a little to the air all the time, the more the smaller it is: in light
                // rain the smallest drops dwindle and go while the larger ones still grow.
                r = Math.Min(_maxR, r + swell * Exposure(x, y, out _) - loss - since * 0.000003f * (0.0015f / r));

                if (r < MinRadius || Math.Abs(x - _centre.X) > _set.Reach || Math.Abs(y - _centre.Y) > _set.Reach || (_glass != null && !OnGlass(x, y)))
                {
                    RemoveSitting(plane, i);
                    continue;
                }

                plane.R[i] = r;

                // Heavy enough, or blown hard enough, to break its grip: it lets go.
                Drive(x, y, r, out float wantX, out float wantY, out float flat, out float torn);
                float grip = GripSpeed(r, plane.Grip[i]);
                if (wantX * wantX + wantY * wantY > grip * grip && plane.MovingCount < MaxMoving)
                {
                    plane.Moving[plane.MovingCount++] = new Drop
                    {
                        X = x, Y = y, R = r, Flat = flat, Torn = torn,
                        Grip = plane.Grip[i],
                        Pace = 1f + ((float)Rng.NextDouble() - 0.5f) * 0.7f * Math.Min(_vary, 1.5f),
                        Sway = 0.4f + 1.2f * (float)Rng.NextDouble(),
                        Stride = 0.015f + 0.06f * (float)Rng.NextDouble(),
                        Phase = (float)Rng.NextDouble(),
                    };
                    RemoveSitting(plane, i);
                    continue;
                }

                Sit(x, y, r, drawn);
            }
        }

        // The square a map covers moves with the camera. The strip it newly takes in has just been
        // wiped and holds nothing, and left to the rain alone it took seconds to fill: walking up
        // to a row of windows, the leading edge of each level showed bare glass for a moment. But
        // that glass has been out in the same rain as the rest. So the strip is given drops at once,
        // as many to the square metre as the rest of the square holds, each the size of a drop
        // picked from those already there. They are ordinary drops from then on.
        private static void SeedEntered(Plane plane, float drawn)
        {
            float reach = _set.Reach, side = 2f * reach;
            if (!plane.Placed)
            {
                plane.Placed = true;
                plane.LastX = _centre.X;
                plane.LastY = _centre.Y;

                // A fresh square that follows one thrown away: as wet at once as that one was.
                if (plane.KeptDensity > 0f && plane.KeptCount > 0)
                {
                    int put = (int)Math.Min(plane.KeptDensity * side * side, MaxSitting * 0.8f);
                    for (int n = 0; n < put; n++)
                    {
                        float x = _centre.X + ((float)Rng.NextDouble() * 2f - 1f) * reach, y = _centre.Y + ((float)Rng.NextDouble() * 2f - 1f) * reach;
                        float r = plane.KeptR[Rng.Next(plane.KeptCount)];
                        if (Touching(plane, x, y, r) >= 0)
                            continue;
                        if (AddSitting(plane, x, y, r, 0.6f + 0.8f * (float)Rng.NextDouble()))
                            Sit(x, y, r, drawn);
                    }

                    plane.KeptDensity = 0f;
                    plane.KeptCount = 0;
                }

                return;
            }

            float dx = _centre.X - plane.LastX, dy = _centre.Y - plane.LastY;
            plane.LastX = _centre.X;
            plane.LastY = _centre.Y;

            // Two strips: one along the edge the square moved towards in x, the full height; one
            // along the edge it moved towards in y, across what the first does not cover.
            float ax = Math.Min(Math.Abs(dx), side), ay = Math.Min(Math.Abs(dy), side);
            float areaX = ax * side, areaY = (side - ax) * ay, area = areaX + areaY;
            if (area <= 0f || plane.Count < 50 || plane.Used <= 0)
                return;

            plane.Seeding += plane.Count / (side * side) * area;
            int seed = (int)plane.Seeding;
            plane.Seeding -= seed;
            seed = Math.Min(seed, 4000);

            for (int n = 0; n < seed; n++)
            {
                float x, y;
                if (Rng.NextDouble() * area < areaX)
                {
                    float into = (float)Rng.NextDouble() * ax;
                    x = dx > 0f ? _centre.X + reach - into : _centre.X - reach + into;
                    y = _centre.Y + ((float)Rng.NextDouble() * 2f - 1f) * reach;
                }
                else
                {
                    float into = (float)Rng.NextDouble() * ay;
                    y = dy > 0f ? _centre.Y + reach - into : _centre.Y - reach + into;
                    x = (dx > 0f ? _centre.X - reach : _centre.X - reach + ax) + (float)Rng.NextDouble() * (side - ax);
                }

                float r = 0f;
                for (int tries = 0; tries < 4 && r <= 0f; tries++)
                    r = plane.R[Rng.Next(plane.Used)];
                if (r <= 0f || Touching(plane, x, y, r) >= 0)
                    continue;

                if (AddSitting(plane, x, y, r, 0.6f + 0.8f * (float)Rng.NextDouble()))
                    Sit(x, y, r, drawn);
            }
        }

        // New rain. The number of drops follows how hard it is raining. One that lands on another
        // joins it.
        private static void Arrive(Plane plane, float amount, float drawn)
        {
            // Rain lands at a rate: so many drops a square metre a second, set by how hard it is
            // raining and by the rain rate setting. Nothing sets how many drops there are. That comes
            // out of the balance between rain landing and drops joining, running off and drying.
            // (It used to be a quota that was topped up, so rain stopped landing once the quota was
            // full and fell fastest where most had just been swept away.)
            float area = 4f * _set.Reach * _set.Reach;
            plane.Landing += 30f * area * _falling * _rain * _seconds * _hurry;
            int arrive = (int)plane.Landing;
            plane.Landing -= arrive;
            arrive = Math.Min(arrive, 6000);

            for (int n = 0; n < arrive; n++)
            {
                float x = _centre.X + ((float)Rng.NextDouble() * 2f - 1f) * _set.Reach;
                float y = _centre.Y + ((float)Rng.NextDouble() * 2f - 1f) * _set.Reach;

                // Less lands where the surface is turned from the rain; and what gets there as
                // spray lands as fine drops.
                if (_glass != null && !OnGlass(x, y))
                    continue;

                float reaches = Exposure(x, y, out float direct);
                if (reaches < 1f && Rng.NextDouble() >= reaches)
                    continue;

                float pick = (float)Rng.NextDouble();
                pick *= pick;
                float largest = Rng.NextDouble() < direct ? 0.42f : 0.2f;
                float r = 0.0012f + Math.Max(0f, largest * _maxR - 0.0012f) * pick * pick;

                int hit = Touching(plane, x, y, r);
                if (hit >= 0)
                {
                    r = Math.Min(_maxR, Cbrt(Cube(plane.R[hit]) + Cube(r)));
                    plane.R[hit] = r;
                    Sit(plane.X[hit], plane.Y[hit], r, drawn);
                }
                else if (AddSitting(plane, x, y, r, 0.6f + 0.8f * (float)Rng.NextDouble()))
                {
                    Sit(x, y, r, drawn);
                }
            }
        }

        private static bool AddSitting(Plane plane, float x, float y, float r, float grip)
        {
            int i;
            if (plane.FreeCount > 0)
                i = plane.Free[--plane.FreeCount];
            else if (plane.Used < MaxSitting)
                i = plane.Used++;
            else
                return false;

            plane.X[i] = x;
            plane.Y[i] = y;
            plane.R[i] = r;
            plane.Grip[i] = grip;

            int bucket = Bucket(x, y);
            plane.Next[i] = plane.Buckets[bucket];
            plane.Buckets[bucket] = i + 1;
            plane.Count++;
            return true;
        }

        private static void RemoveSitting(Plane plane, int i)
        {
            int bucket = Bucket(plane.X[i], plane.Y[i]);
            int at = plane.Buckets[bucket] - 1;
            if (at == i)
            {
                plane.Buckets[bucket] = plane.Next[i];
            }
            else
            {
                while (at >= 0)
                {
                    int next = plane.Next[at] - 1;
                    if (next == i)
                    {
                        plane.Next[at] = plane.Next[i];
                        break;
                    }

                    at = next;
                }
            }

            plane.R[i] = 0f;
            plane.Free[plane.FreeCount++] = i;
            plane.Count--;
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
            float scale = _set.HashSide / _set.Period;
            int bx = (int)Math.Floor(x * scale) & (_set.HashSide - 1);
            int by = (int)Math.Floor(y * scale) & (_set.HashSide - 1);
            return bx + by * _set.HashSide;
        }

        // The first sitting drop overlapping a circle.
        private static int Touching(Plane plane, float x, float y, float r)
        {
            float scale = _set.HashSide / _set.Period;
            int cx = (int)Math.Floor(x * scale), cy = (int)Math.Floor(y * scale);
            for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int bucket = ((cx + ox) & (_set.HashSide - 1)) + ((cy + oy) & (_set.HashSide - 1)) * _set.HashSide;
                for (int j = plane.Buckets[bucket] - 1; j >= 0; j = plane.Next[j] - 1)
                {
                    float dx = plane.X[j] - x, dy = plane.Y[j] - y, reach = (plane.R[j] + r) * 0.8f;
                    if (dx * dx + dy * dy < reach * reach)
                        return j;
                }
            }

            return -1;
        }

        // ---- drawing -----------------------------------------------------------------------------------------------

        // A sitting drop as a round stamp.
        private static void Sit(float x, float y, float r, float drawn)
        {
            if (_drawn >= MaxInstances - MaxMoving)
                return;

            ref Instance o = ref Instances[_drawn++];
            float u = x * (1f / _set.Period), v = y * (1f / _set.Period);
            o.U = u - (float)Math.Floor(u);
            o.V = v - (float)Math.Floor(v);
            o.AX = 1f;
            o.AY = 0f;
            o.Long = r * drawn * (1f / _set.Period);
            o.Wide = o.Long;
            o.LocX = 1f;
            o.LocY = 1f;
            o.Height = Math.Min(1f, r * (1f / FullRadius));
            o.BackRatio = 1f;
            o.Trail = 0f;
            o.Pad = 0f;
        }

        // A moving drop as a rectangle along its travel.
        private static void Describe(ref Drop d, ref Instance o, float seconds, float drawn)
        {
            float speed = (float)Math.Sqrt(d.VX * d.VX + d.VY * d.VY);
            float moving = Math.Min(1f, speed * 20f);

            // A running drop is a teardrop: longer the faster it goes, its back drawn out further
            // than its front. Flattened by the air it is also lower and longer, until only its
            // streak is left. The back reaches at least as far as the drop moves in a frame, so
            // the trail it lays has no gaps.
            float ax = 1f, ay = 0f;
            if (speed > 1e-4f)
            {
                ax = d.VX / speed;
                ay = d.VY / speed;
            }

            float flat = d.Flat;
            float front = d.R * drawn * (1f + moving * (0.3f + Math.Min(speed * 0.8f, 1.2f)) + 2f * flat);
            float back = Math.Max(front * (1f + 0.8f * moving), speed * seconds * _pace * 1.5f);

            float u = d.X * (1f / _set.Period), v = d.Y * (1f / _set.Period);
            o.U = u - (float)Math.Floor(u);
            o.V = v - (float)Math.Floor(v);
            o.AX = ax;
            o.AY = ay;
            o.Long = back * (1f / _set.Period);
            o.Wide = d.R * drawn * 1.15f * (1f / _set.Period);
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

        private static void Put(ref int used, float px, float py, float a, float b, float c, float d)
        {
            if (used >= MaxFlat)
                return;

            Flat[used].PX = px; Flat[used].PY = py; Flat[used].A = a; Flat[used].B = b; Flat[used].C = c; Flat[used].D = d;
            used++;
        }

        // An upright rectangle in map coordinates (0 to 1), carrying four flat values.
        private static void Quad(ref int used, float u0, float v0, float u1, float v1, float a, float b, float c, float d)
        {
            Put(ref used, u0, v0, a, b, c, d);
            Put(ref used, u1, v0, a, b, c, d);
            Put(ref used, u1, v1, a, b, c, d);
            Put(ref used, u0, v0, a, b, c, d);
            Put(ref used, u1, v1, a, b, c, d);
            Put(ref used, u0, v1, a, b, c, d);
        }

        // A rectangle given in metres, to be wiped. The map repeats, so it may come out as up to four pieces.
        private static void Wipe(ref int used, float x0, float y0, float x1, float y1)
        {
            float u0 = x0 / _set.Period, u1 = x1 / _set.Period, w0 = y0 / _set.Period, w1 = y1 / _set.Period;
            float baseU = (float)Math.Floor(u0), baseW = (float)Math.Floor(w0);
            u0 -= baseU; u1 -= baseU; w0 -= baseW; w1 -= baseW;

            for (int su = 0; su <= (u1 > 1f ? 1 : 0); su++)
            for (int sw = 0; sw <= (w1 > 1f ? 1 : 0); sw++)
                Quad(ref used, Math.Max(0f, u0 - su), Math.Max(0f, w0 - sw), Math.Min(1f, u1 - su), Math.Min(1f, w1 - sw), 0f, 0f, 0f, 0f);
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
            CreateRest(device);
        }

        // The maps of the body of water being stepped. Made when it is first used.
        private static void CreateMaps(Device device)
        {
            _set.Maps = new Texture2D(device, new Texture2DDescription
            {
                Width = _set.Resolution,
                Height = _set.Resolution,
                ArraySize = _set.MapCount,
                MipLevels = 1,
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });

            _set.Targets = new RenderTargetView[_set.MapCount];
            for (int i = 0; i < _set.MapCount; i++)
            {
                var slice = new RenderTargetViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = RenderTargetViewDimension.Texture2DArray };
                slice.Texture2DArray.MipSlice = 0;
                slice.Texture2DArray.FirstArraySlice = i;
                slice.Texture2DArray.ArraySize = 1;
                _set.Targets[i] = new RenderTargetView(device, _set.Maps, slice);
            }

            _set.View = new ShaderResourceView(device, _set.Maps);
            _set.Grid = 0;
            _set.Clear();
        }

        // What both bodies of water share: shaders, buffers, states.
        private static void CreateRest(Device device)
        {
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
                MaxInstances * sizeof(Instance), ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0));

            _shifts = new Buffer[4];
            for (int i = 0; i < 4; i++)
            {
                var shift = new Vector4(i & 1, i >> 1, 0, 0);
                _shifts[i] = Buffer.Create(device, BindFlags.ConstantBuffer, ref shift, 16, ResourceUsage.Immutable);
            }

            using (ShaderBin.Built vsFlat = ShaderBin.Compile(ShaderSource, "VSFlat", "vs_5_0"))
            using (ShaderBin.Built vsDrop = ShaderBin.Compile(ShaderSource, "VSDrop", "vs_5_0"))
            using (ShaderBin.Built moving = ShaderBin.Compile(ShaderSource, "PSMoving", "ps_5_0"))
            using (ShaderBin.Built sitting = ShaderBin.Compile(ShaderSource, "PSSitting", "ps_5_0"))
            using (ShaderBin.Built rub = ShaderBin.Compile(ShaderSource, "PSRub", "ps_5_0"))
            using (ShaderBin.Built flat = ShaderBin.Compile(ShaderSource, "PSFlat", "ps_5_0"))
            {
                _vsFlat = new VertexShader(device, vsFlat.Bytecode);
                _vsDrop = new VertexShader(device, vsDrop.Bytecode);
                _psMoving = new PixelShader(device, moving.Bytecode);
                _psSitting = new PixelShader(device, sitting.Bytecode);
                _psRub = new PixelShader(device, rub.Bytecode);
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

            const ColorWriteMaskFlags colour = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue;
            _blendMoving = Blend(device, true, BlendOperation.Maximum, colour);
            _blendSitting = Blend(device, true, BlendOperation.Maximum, ColorWriteMaskFlags.Alpha);
            _blendRub = Blend(device, false, BlendOperation.Add, ColorWriteMaskFlags.Alpha);
            _blendFade = Blend(device, true, BlendOperation.ReverseSubtract, ColorWriteMaskFlags.All);
            _blendOff = Blend(device, false, BlendOperation.Add, ColorWriteMaskFlags.All);

            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);
        }

        private static BlendState Blend(Device device, bool on, BlendOperation operation, ColorWriteMaskFlags writes)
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
                RenderTargetWriteMask = writes,
            };
            return new BlendState(device, description);
        }

        /// <summary>One map's contents, four bytes a pixel (moving drops, wiped, trail, sitting drops). For looking at it outside the game.</summary>
        public static byte[] ReadMap(int axis)
        {
            _set = Main;
            Texture2DDescription description = _set.Maps.Description;
            description.ArraySize = 1;
            description.Usage = ResourceUsage.Staging;
            description.BindFlags = BindFlags.None;
            description.CpuAccessFlags = CpuAccessFlags.Read;

            using (var copy = new Texture2D(_device, description))
            {
                DeviceContext immediate = _device.ImmediateContext;
                immediate.CopySubresourceRegion(_set.Maps, axis, null, copy, 0);
                SharpDX.DataBox box = immediate.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
                var result = new byte[_set.Resolution * _set.Resolution * 4];
                for (int y = 0; y < _set.Resolution; y++)
                    Marshal.Copy(box.DataPointer + y * box.RowPitch, result, y * _set.Resolution * 4, _set.Resolution * 4);

                immediate.UnmapSubresource(copy, 0);
                return result;
            }
        }

        public static void Release()
        {
            foreach (Set set in new[] { _main, _visor })
            {
                if (set == null)
                    continue;
                ShaderResourceView view = set.View;
                set.View = null;
                Dispose(ref view);
                if (set.Targets != null)
                {
                    for (int i = 0; i < set.Targets.Length; i++)
                        Dispose(ref set.Targets[i]);
                    set.Targets = null;
                }

                Dispose(ref set.Maps);
            }

            Dispose(ref _sampler);
            if (_set?.Targets != null)
            {
                for (int i = 0; i < _set.Targets.Length; i++)
                    Dispose(ref _set.Targets[i]);
                _set.Targets = null;
            }

            if (_shifts != null)
            {
                for (int i = 0; i < _shifts.Length; i++)
                    Dispose(ref _shifts[i]);
                _shifts = null;
            }

            if (_set != null)
                Dispose(ref _set.Maps);
            Dispose(ref _flatBuffer);
            Dispose(ref _instanceBuffer);
            Dispose(ref _vsFlat);
            Dispose(ref _vsDrop);
            Dispose(ref _psMoving);
            Dispose(ref _psSitting);
            Dispose(ref _psRub);
            Dispose(ref _psFlat);
            Dispose(ref _flatLayout);
            Dispose(ref _dropLayout);
            Dispose(ref _blendMoving);
            Dispose(ref _blendSitting);
            Dispose(ref _blendRub);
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
            _main = null;
            _visor = null;
            _set = null;
            _instances = null;
            _flat = null;
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
