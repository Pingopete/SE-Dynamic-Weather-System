using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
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
    internal static unsafe partial class DropSim
    {
        /// <summary>Pixel-shader slots for the water maps and their sampler. Must match Overlay.hlsli.</summary>
        public const int TextureSlot = 41;          // the nearest level's; the visor's own too, in its shader
        public const int MiddleSlot = 102, FarSlot = 103;
        public const int SamplerSlot = 12;

        /// <summary>The maps repeat over this many metres; the part in use is a little smaller, so what scrolls into view has always been wiped first.</summary>
        public const float Period = 4.2f;
        public const float Reach = 1.85f;           // half the side of the square in use
        public const int Resolution = 3072;         // 1.4 mm a pixel on the nearest level; about 113 MB for each level's three maps. (At full size: DropSim.Size.cs has the smaller ones. What there is now: Set.Resolution)
        public const float FullRadius = 0.008f;     // a drop this big is drawn at full height

        /// <summary>
        /// The maps come in nested sets ("levels"), each covering a larger square around the camera
        /// than the one before, at the same number of pixels. A level is the same simulation with
        /// every length multiplied by its scale: its square is that much wider and its drops that
        /// much larger, which is what its pixels can show at the distance it is seen from. Drops
        /// travel at the same real speed on every level. Must match WS_SIM_SCALES in Overlay.hlsli.
        /// (That is a level as it is by itself. Its drops can be set larger or smaller, and the last level's square is often narrower: Sheet.Coarser and Sheet.Square.)
        /// </summary>
        public const int Levels = 3;
        public static readonly float[] Scales = { 1f, 2.85f, 8.11f };

        /// <summary>Half the side of the widest square: how far out there are drops at all (15 m).</summary>
        public static float FarReach => Reach * Scales[Levels - 1];

        private const int Maps = Levels * 3;

        private const float HeavyShare = 0.01f;
        private const int MaxSitting = 120000;      // per map
        private const int MaxMoving = 6000;
        private const float MinRadius = 0.0011f;
        private const float MaxRadius = 0.009f;
        private const int HashSide = 512;           // buckets across one period, 8 mm each
        private const int Slices = 15;              // a sitting drop is looked at once in this many frames

        // A map that is short of drops is begun anew once the camera has come to rest: after so long without travel. One step without travel is
        // not rest: the game moves the camera at its updates, and a frame drawn between two of them finds it where it was. (That one step used to
        // count: in flight 193502 it began 77 to 80 maps anew in 113 s while the player was moving, some 6 ms and 6 to 7 MB to send each, and each
        // time the drops on the glass changed places.) A fifth of a second is a dozen updates on end, and less than the quarter second after which
        // a paused game is given no more steps (ShelterFeed.RunDrops), so glass that is short when the game is paused is still made good.
        private const float RestSeconds = 0.2f;

        public struct Inputs
        {
            public long Grid;               // which grid the maps belong to; they start afresh when it changes
            public Vector3 Camera;          // camera, in that grid's own metres
            public Vector3 Up;              // "up" in the grid's frame
            public Vector3 Air;             // air past the grid, in its frame, m/s
            public float Seconds;           // time since the last step
            public float Level;             // how hard it is raining, 0 to 1
            public float Amount;            // the drop amount setting (1 = normal)
            public float Burst;             // how much more than that lands at this moment, with a gust (GlassGusts.cs): 0 nothing, 1 twice as much, -1 none lands. What has built up goes by Amount alone.
            public float Size;              // the drop size setting (1 = normal): how large drops are drawn
            public float Slip;              // how easily drops slide (1 = normal)
            public float Wander;            // how much a running drop's heading drifts (1 = normal)
            public float Vary;              // how uneven a running drop's speed is (1 = normal)
            public float Spread;            // how far apart the smallest and largest drops are (0 nearly alike, 2 very unlike)
            public float SmallGrip;         // how much harder small drops hold on than large ones (1 = normal, 0 = no harder)
            public Vector3 Fall;            // which way the rain is travelling past the grid, in its frame (wind and fall together); zero = land evenly everywhere
            public float Lee;               // the share of the rain that gets round as fine spray, to surfaces it does not fall on directly
            public float WipeSeconds;       // how long a path a drop has wiped stays clear of mist and frost; 0 = nine seconds
            public float Jag;               // how sharply a running drop's path kinks (1 = normal, 0 = smooth)
            public Scene.SurfaceMap[] Surfaces; // per level, which way the surfaces around the camera really face; null to assume they face along the grid's axes

            // Rain lands alike over the whole of each map, as hard as on the face along its axis that meets it best, and whoever reads the map thins
            // it for a face that meets less (WS_RainShare in Overlay.hlsli). A place on a map stands for every pane that lies behind it, near and far,
            // facing this way and that: as long as the map had to say how much rain fell there, one pane's answer held for all of them.
            public bool Even;
            public bool[] Wanted;           // per map (level * 3 + axis), whether anything near reads it; null = all. What is not wanted is not worked out.
            public int Hidden;              // in reach but every pane using this map is outside the padded render view
            public PaneShadow Kept;         // what keeps the rain off the glass behind each place of the maps; null: nothing does
            public float Soaked;            // how much rain has fallen on what is out in it, as DropSim.Soaking adds it up: a map that begins anew begins as wet as that has made it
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

        // A contact lookup visits these four values together at a random
        // index. Keep them in a single 16-byte record, with grip separate.
        internal struct Bead
        {
            public float X, Y, R;
            public int Next; // next in the same bucket, +1. Zero ends the chain.
        }

        internal sealed class Plane
        {
            // Sitting drops: a pool, with the free places kept on a stack.
            public readonly Bead[] Sitting = new Bead[MaxSitting];
            public readonly float[] Grip = new float[MaxSitting];
            public readonly int[] Free = new int[MaxSitting];
            public readonly int[] Buckets = new int[HashSide * HashSide];
            public int Used, FreeCount, Count, Cursor;
            public float Landing;       // rain that has arrived but not yet come to a whole drop
            public float HiddenSeconds;
            public bool Placed;         // LastX and LastY hold where the square was last step
            public float LastX, LastY, Seeding, SeedingRuns;
            public float Dense, DenseRuns;      // drops sitting, and running, to a square metre (in its own lengths) where nothing keeps the rain off, as last known
            public readonly float[] Sizes = new float[128];     // and how large some of them were: for glass that comes into the square when there is nothing in it to go by
            public int SizesKnown;
            public bool Thin;           // it has gone faster than it could be filled, and is short of drops
            public float Rest;          // for so many seconds on end the square has stayed where it was (see RestSeconds)
            public float ShortX, ShortY;    // where the square was when it was found short
            public bool Renewed;        // since then it has gone further than it is wide: all it holds has been laid as on a map begun anew
            public float Filled;        // its square was made wider: so far out it holds drops, and what lies beyond is yet to be given some (SeedRound). 0: all of it does
            public readonly Drop[] Moving = new Drop[MaxMoving];
            public int MovingCount;

            public void Clear()
            {
                // Bucket heads and Used delimit live beads. AddSitting fully
                // initializes a reused slot before publishing it.
                Array.Clear(Buckets, 0, Buckets.Length);
                Retire();
            }

            // No bucket access while unplaced. The one map that starts each
            // frame clears its heads in Clear() immediately before seeding.
            public void Retire()
            {
                Used = FreeCount = Count = Cursor = MovingCount = 0;
                Landing = 0f;
                HiddenSeconds = Rest = Filled = 0f;
                Placed = Thin = Renewed = false;
                Seeding = SeedingRuns = Dense = DenseRuns = 0f;
                SizesKnown = 0;
            }
        }

        // One drop as the graphics card gets it: twelve numbers, drawn as one rectangle.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Instance
        {
            public float U, V, AX, AY;                  // middle (0 to 1 across the map), and the direction of travel
            public float Long, Wide, LocX, LocY;        // half-size of the rectangle along and across, in map and in drop units
            public float Height, BackRatio, Trail, Pad; // height at the middle; how drawn out its back is; how much trail it lays
        }

        // A sitting drop as the graphics card gets it: a round stamp is all it is, so four numbers say it all (Sit). A third of the bytes of an
        // Instance, and sitting drops are nearly all there is to send when a map begins: some 2 MB then, where it was 6 to 7.
        [StructLayout(LayoutKind.Sequential)]
        private struct Stamp
        {
            public float U, V, Long, Height;            // middle (0 to 1 across the map), half-size in map units, height at the middle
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
        private static Stamp[] _stampList;
        private static Vertex[] _flat;
        // Moving drops (and the paths laid behind them when a map begins) are listed in Instances, sitting drops in Stamps. First* and *Drawn count
        // in each list's own records. Together they never hold more than MaxInstances (_drawn counts both, _sat the stamps among them).
        private static Instance[] Instances => _instances ?? (_instances = new Instance[MaxInstances]);
        private static Stamp[] Stamps => _stampList ?? (_stampList = new Stamp[MaxInstances]);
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
            public readonly float Period, Reach;    // metres the nearest maps repeat over; half the side of the square in use
            public readonly int Full, HashSide, Levels;     // (Full: pixels across a map at full size)
            public readonly Sheet[] Sheets;         // each level's three maps, as they are now (DropSim.Size.cs)
            public readonly int OnlyAxis;           // -1: a map for each axis; otherwise only that axis has one
            public readonly Plane[] Planes;
            internal readonly MapStep[] Jobs;
            public readonly Faults.Part Fault;      // what stops when an error comes out of a step of it
            public long Grid;
            public int Frame;
            public float IdleSeconds;
            public readonly float[] FadeDebt, Waited, StepSeconds, FadeSteps;
            public readonly bool[] Stepped;     // per map: worked out at this step
            public readonly bool[] Wipe;        // per map: its picture is to be cleared before anything is drawn in it
            public readonly bool[] Anew;        // per map: at its next step all its sitting drops are drawn, not the fifteenth whose turn it is, over nothing (DropSim.Size.cs: its picture was made in another size)
            public int Sharpens;                // for so many steps yet some map may have that before it

            public int MapCount => Levels * 3;

            // The maps' places in their level's picture. The visor's water has a map along one axis alone, and its picture that one slice: the two others were made with it
            // (16 MB each) and never drawn into or read.
            public int SliceCount => OnlyAxis < 0 ? 3 : 1;
            public int SliceOf(int map) => OnlyAxis < 0 ? map % 3 : map % 3 == OnlyAxis ? 0 : -1;

            /// <summary>The nearest level's picture that there is; null: none is made.</summary>
            public Texture2D Maps => Nearest?.Maps;
            public ShaderResourceView View => Nearest?.View;
            public int Resolution => (Nearest ?? Sheets[0]).Resolution;

            public RenderTargetView TargetOf(int map) => Sheets[map / 3].Targets?[map % 3];

            private Sheet Nearest
            {
                get
                {
                    foreach (Sheet sheet in Sheets)
                        if (sheet.Maps != null) return sheet;
                    return null;
                }
            }

            /// <summary>A level is there: its drops are kept and moved.</summary>
            public bool Here(int level) => Planes[level * 3 + (OnlyAxis < 0 ? 0 : OnlyAxis)] != null;

            /// <summary>Its drops are to be there from now on, or no more. (What it takes on the card is seen to by whoever asks.)</summary>
            public void Put(int level, bool here)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    int map = level * 3 + axis;
                    if (OnlyAxis >= 0 && axis != OnlyAxis || here == (Planes[map] != null)) continue;
                    Planes[map] = here ? new Plane() : null;
                    Wipe[map] = here;
                    Anew[map] = Stepped[map] = false;
                }
            }

            public Set(string name, float period, float reach, int resolution, int hashSide, int levels, int onlyAxis, Faults.Part fault)
            {
                Fault = fault;
                Name = name; Period = period; Reach = reach; Full = resolution; HashSide = hashSide; Levels = levels; OnlyAxis = onlyAxis;
                Sheets = new Sheet[levels];
                for (int level = 0; level < levels; level++)
                    Sheets[level] = new Sheet(this, level);
                Planes = new Plane[levels * 3];
                Jobs = new MapStep[Planes.Length];
                for (int i = 0; i < Planes.Length; i++)
                    if (onlyAxis < 0 || i % 3 == onlyAxis)
                    {
                        Planes[i] = new Plane();
                        Jobs[i] = new MapStep(12345 + i * 1031 + (onlyAxis < 0 ? 0 : 98017));
                    }
                FadeDebt = new float[levels * 4];
                Waited = new float[levels];
                StepSeconds = new float[levels];
                FadeSteps = new float[levels * 4];
                Stepped = new bool[levels * 3];
                Wipe = new bool[levels * 3];
                Anew = new bool[levels * 3];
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
                for (int i = 0; i < Planes.Length; i++)
                {
                    Planes[i]?.Clear();
                    Wipe[i] = Planes[i] != null;
                }
            }

        }

        private static Set _main, _visor;
        public static Set Main => _main ?? (_main = new Set("grid", Period, Reach, Resolution, HashSide, Levels, -1, Faults.GlassDrops));

        /// <summary>
        /// The visor: one map, looking along the view, 1.2 m across at 0.6 mm a pixel (the visor is a
        /// hand's width from the eye, so its drops are seen far larger than those on a window). Only
        /// the middle of it is in view at the usual scale; the rest is there for the scale setting.
        /// </summary>
        public static Set Visor => _visor ?? (_visor = new Set("visor", 1.2f, 0.52f, VisorResolution, 64, 1, 2, Faults.VisorDrops));

        private static Set _set;

        private static Device _device;
        private static DeviceContext _context;
        private static SamplerState _sampler;
        // What is to be drawn goes up into the next buffer of one ring that every frame uses: stamps first, instances after them, in one piece
        // whenever both fit (nearly always: a map that begins sends some 2.3 MB). What does not fit goes up in pieces, each list in its own, a piece
        // filling at most one buffer. So no buffer is ever larger than an ordinary frame's, and none is used only now and then. (A maximum-size
        // buffer used only when a map began stalled the drawing thread for up to 56 ms in its copy: flight 193502, 12 times in 113 s. The 3,638
        // ordinary uploads of that flight never took over 4.1 ms.) A small visor frame keeps its own small buffers.
        // Ring: enough that the largest frames of both sets together (five pieces and three) never write one buffer twice.
        private const int StreamCount = 3, Ordinary = 49152, VisorCount = 16384, Ring = 8;
        private static readonly Buffer[] Flats = new Buffer[2 * StreamCount], Streams = new Buffer[Ring + StreamCount];
        private static int _glassSlot, _visorSlot, _ringSlot;

        // One list as it lies on the graphics card this frame: the buffers its pieces went into, how many records a piece holds, how long a
        // record is, and where in the first buffer it begins. Draw picks the piece a range lies in.
        private struct Sent
        {
            public Buffer[] Pieces;
            public int PieceSize, Stride, Offset;
        }

        private static Sent _sentStamps = new Sent { Pieces = new Buffer[(MaxInstances * sizeof(Stamp) + Ordinary * sizeof(Instance) - 1) / (Ordinary * sizeof(Instance))], Stride = sizeof(Stamp) };
        private static Sent _sentInstances = new Sent { Pieces = new Buffer[(MaxInstances + Ordinary - 1) / Ordinary], Stride = sizeof(Instance) };
        private static VertexShader _vsFlat, _vsDrop, _vsSit;
        private static PixelShader _psMoving, _psSitting, _psRub, _psFlat;
        private static InputLayout _flatLayout, _dropLayout, _sitLayout;
        private static BlendState _blendMoving, _blendSitting, _blendRub, _blendFade, _blendOff;
        private static RasterizerState _raster;
        private static int _drawn, _sat;

        /// <summary>The nearest of the main maps there are. Null until the first step.</summary>
        public static ShaderResourceView View => _main?.View;

        /// <summary>The three levels' maps, each where the shader looks for it (nothing where there is no such level).</summary>
        internal static void Bind(PixelShaderStage shader)
        {
            Set set = _main;
            shader.SetShaderResource(TextureSlot, set?.Sheets[0].View);
            shader.SetShaderResource(MiddleSlot, set?.Sheets[1].View);
            shader.SetShaderResource(FarSlot, set?.Sheets[2].View);
        }
        public static SamplerState Sampler => _sampler;

        public static int DropCount => _main?.DropCount ?? 0;
        public static int MovingCount => _main?.MovingCount ?? 0;

        private const string ShaderSource = @"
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

DropOut VSDrop(DropIn i)
{
    float2 c = corners[i.id];
    float2 axis = i.a.zw;
    float2 p = i.a.xy + axis * (c.x * i.b.x) + float2(-axis.y, axis.x) * (c.y * i.b.y);

    DropOut o;
    o.pos = float4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
    o.loc = c * i.b.zw;
    o.par = i.c.xyz;
    return o;
}

// A sitting drop, from its four numbers: middle, half-size, height. The same corners, to the last bit, as VSDrop makes of a drop that looks along
// (1, 0), is as wide as it is long and has its edge at 1: every product there is by one or by nothing.
struct SitIn { float4 a : TEXCOORD0; uint id : SV_VertexID; };

DropOut VSSit(SitIn i)
{
    float2 c = corners[i.id];
    float2 p = i.a.xy + c * i.a.z;

    DropOut o;
    o.pos = float4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
    o.loc = c;
    o.par = float3(i.a.w, 1.0, 0.0);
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
// A height below nothing is a lane a drop has gone along before anybody looked: wiped, but with no water on it but the trail.
float4 PSMoving(DropOut i) : SV_Target
{
    float r = Shape(i);
    float narrow = i.loc.y / 0.42;
    return float4(saturate(1.0 - r) * max(i.par.x, 0.0), step(r, 1.25) * saturate(abs(i.par.x) * 8.0), saturate(1.0 - narrow * narrow) * step(r, 1.0) * i.par.z, 0.0);
}

// A sitting drop (alpha).
float4 PSSitting(DropOut i) : SV_Target
{
    return float4(0.0, 0.0, 0.0, saturate(1.0 - dot(i.loc, i.loc)) * i.par.x);
}

// Where a moving drop that still stands up passes, the sitting water is rubbed out (alpha to 0).
float4 PSRub(DropOut i) : SV_Target
{
    clip(min(1.25 - Shape(i), abs(i.par.x) * 8.0 - 0.3));
    return float4(0.0, 0.0, 0.0, 0.0);
}";

        // What is the same for every drop on the map being stepped.
        /// <summary>Every shader this draws with: its text, its name in the text, and what kind it is.</summary>
        internal static void Shaders(System.Collections.Generic.List<string[]> into)
        {
            foreach (string one in new[] { "VSFlat:vs_5_0", "VSDrop:vs_5_0", "VSSit:vs_5_0", "PSMoving:ps_5_0", "PSSitting:ps_5_0", "PSRub:ps_5_0", "PSFlat:ps_5_0" })
                into.Add(new[] { ShaderSource, one.Split(':')[0], one.Split(':')[1] });
            foreach (string one in new[] { "VSDropSmall:vs_5_0", "PSMovingSmall:ps_5_0", "PSRubSmall:ps_5_0" })
                into.Add(new[] { ShaderSource + SmallSource, one.Split(':')[0], one.Split(':')[1] });
            foreach (string one in new[] { "VSAll:vs_5_0", "PSCarry:ps_5_0" })
                into.Add(new[] { CarrySource, one.Split(':')[0], one.Split(':')[1] });
        }

        private static float _falling, _wander, _vary, _boil, _dry, _maxR = 0.0048f, _smallGrip = 1f, _jag = 1f, _rain = 1f, _lands = 1f;
        private static Vector3 _fall3;
        private static float _lee, _soaked;
        private static bool _even;
        /// <summary>The same for either body of water: the grid's, or the visor's.</summary>
        public static bool Step(Set set, Device device, ref Inputs input)
        {
            if (device == null || Faults.Holds(set.Fault))
                return false;

            try
            {
                if (_device == null || !ReferenceEquals(_device, device))
                {
                    Release();
                    Create(device);
                }

                _set = set;
                set.IdleSeconds = 0f;
                if (set.Maps == null)
                    CreateMaps(device);

                foreach (Sheet sheet in set.Sheets)
                    if (sheet.Maps != null) sheet.Steps++;
                Faults.Trip(set.Fault);
                long step = PerfTrace.On ? Perf.Now() : 0;
                Move(set, ref input);
                PerfTrace.Leg(ref step, ReferenceEquals(set, _main) ? "windows: drop simulation and instances" : "visor: drop simulation and instances");
                Render(device);
                return true;
            }
            catch (Exception ex)
            {
                // (Both bodies of water let go of what they hold on the graphics card, which is shared; the other one makes its own again at
                // its next step, and its maps begin as wet as the rain has made things.)
                Release();
                Plugin.Log(set.Fault.Name + " stopped: " + ex + " " + Faults.Stop(set.Fault, ex));
                return false;
            }
        }

        /// <summary>Moves the drops of one body of water on and lists what is to be drawn. No graphics card is needed for this part (tools\window-check.ps1 runs it alone).</summary>
        internal static void Move(Set set, ref Inputs input)
        {
            _set = set;
            if (input.Grid != set.Grid)
            {
                if (ReferenceEquals(set, _main))
                    Plugin.Log("Rain drops: now worked out for grid " + input.Grid + ".");
                set.Grid = input.Grid;
                set.Clear();
            }

            float seconds = MathHelper.Clamp(input.Seconds, 0f, 0.05f);
            Common(ref input);
            float drawn = input.Size > 0f ? input.Size : 1f;

            // What to take off each of the four values this frame. The maps hold whole steps of
            // 1/255, so the amount is saved up until it comes to at least one step: otherwise at
            // a high frame rate nothing would ever fade.
            //
            // The nearest level is stepped every frame. The two wider ones take turns, each
            // stepped every other frame for the time of both: their drops cross a pixel far more
            // slowly, so nothing is seen of it, and it saves a third of the work.
            set.Frame++;
            int nearest = 0;
            while (nearest < set.Levels - 1 && !set.Here(nearest)) nearest++;
            for (int level = 0; level < set.Levels; level++)
            {
                set.Waited[level] = Math.Min(set.Waited[level] + seconds, 0.1f);
                bool turn = level == nearest || (set.Frame & 1) == (level & 1);
                float waited = turn ? set.Waited[level] : 0f;
                set.StepSeconds[level] = waited;
                for (int axis = 0; axis < 3; axis++)
                    set.Stepped[level * 3 + axis] = turn && set.Planes[level * 3 + axis] != null;
                if (!turn)
                    continue;

                set.Waited[level] = 0f;
                set.FadeSteps[level * 4] = Owed(level * 4, waited / 0.35f);
                set.FadeSteps[level * 4 + 1] = Owed(level * 4 + 1, waited / (input.WipeSeconds > 0f ? Math.Max(input.WipeSeconds, 0.5f) : 9f));
                set.FadeSteps[level * 4 + 2] = Owed(level * 4 + 2, waited / 4f);
                set.FadeSteps[level * 4 + 3] = Owed(level * 4 + 3, waited / 12f);
            }

            int flat = 0, begun = 0, work = 0;
            bool anew = false;
            if (set.Sharpens > 0) set.Sharpens--;
            bool trace = PerfTrace.On;
            int wanted = 0, stepped = 0, starts = 0, paused = 0, resumed = 0, stale = 0;
            long moving = 0, sitting = 0, seeding = 0, arrivals = 0, packing = 0;
            _drawn = _sat = 0;
            for (int map = 0; map < set.MapCount; map++)
            {
                Plane plane = set.Planes[map];
                if (plane == null)
                    continue;

                // Nothing near that reads it: it is not worked out, and left clean, so that nothing old is ever seen in it.
                if (input.Wanted != null && !input.Wanted[map])
                {
                    set.Stepped[map] = false;
                    if (plane.Placed)
                    {
                        plane.Retire();
                        set.Wipe[map] = true;
                    }

                    continue;
                }

                // Each level is worked in its own lengths: real metres divided by its scale. In
                // those lengths every level is the same size and holds drops of the same sizes,
                // so one set of rules serves them all.
                int level = map / 3, axis = map % 3;
                Sheet sheet = set.Sheets[level];
                Vector2 centre = Across(input.Camera, axis) / sheet.Scale;

                // How long the square has stayed where it was. (Measured from where it was last worked out. So while nothing looks at it the time counts only
                // if the camera has not left that place: then a short map is begun anew the moment it is looked at again. If the camera went on a little
                // while it was hidden and then stopped, the count begins when it is looked at again, and it is begun anew a fifth of a second later.)
                float wentX = Math.Abs(centre.X - plane.LastX), wentY = Math.Abs(centre.Y - plane.LastY);
                plane.Rest = plane.Placed && Math.Max(wentX, wentY) < 0.01f * sheet.Reach ? plane.Rest + seconds : 0f;

                // Leave both the detailed state and its texture in place. The
                // compact pane history still tracks exposure in PaneShadow.
                wanted++;
                if ((input.Hidden & (1 << map)) != 0)
                {
                    set.Stepped[map] = false;
                    plane.HiddenSeconds += seconds;
                    paused++;
                    continue;
                }

                // It begins anew when something near comes to read it, and when the camera has gone further than the square is wide at one go (into a
                // seat, to another camera, out of the ship in third person): there it is given all the drops that the rain has put on things by now.
                // (And when it has come to rest after going faster than the strip it newly takes in could be filled: see SeedEntered. That one can
                // wait its turn as it is, with the drops it has: only one map is begun at a step, and the others used to stand empty until theirs.)
                // (And one that has gone further than it is wide since it was found short holds nothing from before: every strip of it has been
                // filled as a map begun anew is. It is short no longer, and there is nothing to begin anew.)
                bool expired = plane.HiddenSeconds >= PaneShadow.Dries;
                bool rested = plane.Thin && plane.Rest >= RestSeconds;
                if (rested && plane.Renewed)
                    rested = plane.Thin = plane.Renewed = false;
                bool begins = !plane.Placed || expired || wentX > sheet.Reach || wentY > sheet.Reach || rested && begun == 0;
                if (plane.HiddenSeconds > 0f)
                {
                    if (!begins) resumed++;
                    else if (plane.Placed) stale++;
                    plane.HiddenSeconds = 0f;
                }
                if (!set.Stepped[map] && !begins)
                    continue;

                // One a step, as each is some milliseconds of work. The nearest go first, and the rest are there within a few frames.
                if (begins && begun++ >= 1)
                {
                    set.Stepped[map] = false;
                    if (plane.Placed)
                    {
                        plane.Retire();
                        set.Wipe[map] = true;
                    }

                    continue;
                }

                float elapsed = set.Stepped[map] ? set.StepSeconds[level] : 0f;
                set.Stepped[map] = true;
                if (begins)
                {
                    set.Wipe[map] = true;
                    starts++;
                    if (trace)
                        PerfTrace.Put("drop_start", set.Name, !plane.Placed ? 1 : expired ? 2 :
                            wentX > sheet.Reach || wentY > sheet.Reach ? 3 : 4, map, plane.Rest);
                }
                // (One a step here too, and none in a step in which a map begins: that has as much to list, and the same room to list it in.)
                bool all = set.Anew[map] && !begins && !anew && begun == 0;
                if (all || begins) set.Anew[map] = false;
                anew |= all;
                MapStep job = set.Jobs[map];
                job.Prepare(plane, map, ref input, begins, all, elapsed, drawn, trace);
                Steps[stepped++] = job;
                if (!begins) work += plane.MovingCount + plane.Used / Slices;
            }

            // Parallel.For participates on the calling thread. Keep small jobs,
            // paused maps and visor-only steps off the task scheduler.
            long batch = trace ? Perf.Now() : 0;
            bool parallel = stepped > 1 && work >= 4000 && MapOptions.MaxDegreeOfParallelism > 1;
            if (parallel) Parallel.For(0, stepped, MapOptions, RunStep);
            else for (int i = 0; i < stepped; i++) Steps[i].Run();
            long stamp = trace ? Perf.Now() : 0;
            if (trace) PerfTrace.Put("drop_batch", set.Name, PerfTrace.Ms(stamp - batch), parallel ? 1 : 0, stepped, work);

            long contactTicks = 0;
            int contactSamples = 0, movingSteps = 0;
            // Preserve the original priority and draw order even at the instance limit.
            for (int i = 0; i < stepped; i++)
            {
                MapStep job = Steps[i];
                int map = job.Map, level = map / 3;
                Sheet sheet = set.Sheets[level];
                Vector2 centre = Across(input.Camera, map % 3) / sheet.Scale;
                job.Pack();
                moving += job.Moving;
                contactTicks += job.ContactTicks;
                contactSamples += job.ContactSamples;
                movingSteps += job.MovingSteps;
                sitting += job.Sitting;
                seeding += job.Seeding;
                arrivals += job.Arrivals;

                FirstFlat[map] = flat;
                Quad(ref flat, 0f, 0f, 1f, 1f, set.FadeSteps[level * 4], set.FadeSteps[level * 4 + 1], set.FadeSteps[level * 4 + 2], job.All ? 1f : set.FadeSteps[level * 4 + 3]);

                int bandStart = flat;
                float edge = sheet.Period * 0.5f, reach = sheet.Reach;
                Wipe(ref flat, sheet.Period, centre.X - edge, centre.Y - edge, centre.X - reach, centre.Y + edge);
                Wipe(ref flat, sheet.Period, centre.X + reach, centre.Y - edge, centre.X + edge, centre.Y + edge);
                Wipe(ref flat, sheet.Period, centre.X - reach, centre.Y - edge, centre.X + reach, centre.Y - reach);
                Wipe(ref flat, sheet.Period, centre.X - reach, centre.Y + reach, centre.X + reach, centre.Y + edge);
                BandVertices[map] = flat - bandStart;
                if (trace) Charge(ref stamp, ref packing);
            }

            // Per-stage times sum worker durations. drop_batch measures the wall interval.
            if (trace)
            {
                PerfTrace.Put("drop_maps", set.Name, wanted, stepped, starts, set.DropCount, set.MovingCount, _drawn);
                if (set == _main) PerfTrace.Put("drop_view", set.Name, wanted, wanted - paused, paused, resumed, stale, input.Hidden);
                // The estimate is part of summed moving work. Never add it to wall time.
                if (contactSamples != 0)
                    PerfTrace.Put("drop_contacts", set.Name, PerfTrace.Ms(contactTicks), contactSamples, movingSteps);
                PerfTrace.Put("drop_cpu", set.Name, PerfTrace.Ms(moving), PerfTrace.Ms(sitting), PerfTrace.Ms(seeding), PerfTrace.Ms(arrivals), PerfTrace.Ms(packing));
            }

            _flatUsed = flat;
        }

        private static void Charge(ref long stamp, ref long total)
        {
            long now = Perf.Now();
            total += now - stamp;
            stamp = now;
        }

        private static int _flatUsed;

        // What the rules go by that is the same for every map of a step.
        private static void Common(ref Inputs input)
        {
            // How big a drop can get. Drops grow by swelling and by taking up one another, so left
            // alone the running ones end up many times the size of the ones they run through. This
            // sets the ceiling, from 3 mm (all drops much alike) to 9 mm. How a drop behaves goes by
            // its size against this ceiling, so whatever the ceiling, the biggest drops are the ones
            // that run.
            _maxR = CeilingOf(input.Spread);
            _fall3 = input.Fall.LengthSquared() > 1e-6f ? Vector3.Normalize(input.Fall) : Vector3.Zero;
            _lee = MathHelper.Clamp(input.Lee, 0f, 1f);
            _even = input.Even;
            _soaked = input.Soaked;
            _smallGrip = input.SmallGrip;
            _rain = MathHelper.Clamp(input.Amount, 0f, 20f);
            _lands = _rain * (1f + input.Burst);
            _jag = input.Jag;
            _wander = input.Wander;
            _vary = input.Vary;

            // How much of the rain rate is landing. With the rate set by hand, that goes by how
            // hard it is raining. With the rate on auto it is itself worked out from how hard
            // it is raining, so it is not scaled by that a second time: only brought in
            // from nothing over the first of the rain. (Scaled twice, rain of a fifth
            // strength landed a twenty-fifth as many drops as the heaviest, and swelled them
            // a twenty-fifth as fast: in an ordinary shower hardly a drop showed for minutes.)
            _falling = Falling(input.Level);

            // Drops dry out once the rain has all but stopped, not whenever it is less than the
            // heaviest. (In proportion to the shortfall from full intensity, a moderate rain
            // dried drops nearly as fast as it swelled them.)
            _dry = Dries(input.Level);

            // Water boils off only in near-vacuum: nothing above a quarter of an atmosphere,
            // rising to a couple of seconds for a drop in none. (It was in proportion to any
            // shortfall from a full atmosphere, which at altitude shrank every drop faster than
            // rain could swell it, so none ever grew heavy enough to run.)
            _boil = Boils;
        }

        private static float CeilingOf(float spread) => 0.003f + 0.003f * MathHelper.Clamp(spread, 0f, 2f);

        private static float Falling(float level) => WeatherState.RainDropAmountAuto ? Math.Min(level * 6f, 1f) : level;

        private static float Dries(float level) => 0.00025f * Math.Max(0f, 1f - level * 5f);

        private static float Boils
        {
            get
            {
                float thin = Math.Max(0f, 1f - WeatherState.WeatherAir / 0.25f);
                return 0.002f * thin * thin;
            }
        }

        private static void Render(Device device)
        {
            Set set = _set;
            bool any = false;
            for (int map = 0; map < set.MapCount; map++)
            {
                if (set.Wipe[map] && set.TargetOf(map) != null)
                {
                    _context.ClearRenderTargetView(set.TargetOf(map), new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                    any = true;
                }

                any |= set.Stepped[map];
            }

            if (!any)
                return;

            bool grid = ReferenceEquals(set, _main);
            long step = PerfTrace.On ? Perf.Now() : 0;
            int slot = grid ? _glassSlot : StreamCount + _visorSlot;
            if (grid) _glassSlot = (_glassSlot + 1) % StreamCount;
            else _visorSlot = (_visorSlot + 1) % StreamCount;
            Buffer flat = Flats[slot];
            fixed (Vertex* vertices = Flat)
                Upload(flat, vertices, _flatUsed * sizeof(Vertex), null, 0, "flat", slot);
            int sat = _sat, moved = _drawn - _sat, room = Ordinary * sizeof(Instance);
            int satBytes = sat * sizeof(Stamp), movedBytes = moved * sizeof(Instance);
            bool small = !grid && satBytes + movedBytes <= VisorCount * sizeof(Instance);
            fixed (Stamp* stamps = Stamps)
            fixed (Instance* instances = Instances)
            {
                if (small || satBytes + movedBytes <= room)
                {
                    // One buffer for both: the stamps, and after them the instances.
                    int ring = small ? slot : NextInRing();
                    Buffer both = small ? Streams[Ring + slot - StreamCount] : Streams[ring];
                    _sentStamps.Pieces[0] = _sentInstances.Pieces[0] = both;
                    _sentStamps.PieceSize = _sentInstances.PieceSize = int.MaxValue;
                    _sentStamps.Offset = 0;
                    _sentInstances.Offset = satBytes;
                    Upload(both, stamps, satBytes, instances, movedBytes, "instances", ring);
                }
                else
                {
                    _sentStamps.PieceSize = room / sizeof(Stamp);
                    _sentInstances.PieceSize = Ordinary;
                    _sentStamps.Offset = _sentInstances.Offset = 0;
                    for (int first = 0, piece = 0; first < sat; first += _sentStamps.PieceSize, piece++)
                    {
                        int ring = NextInRing();
                        _sentStamps.Pieces[piece] = Streams[ring];
                        Upload(Streams[ring], stamps + first, Math.Min(_sentStamps.PieceSize, sat - first) * sizeof(Stamp), null, 0, "instances", ring);
                    }

                    for (int first = 0, piece = 0; first < moved; first += Ordinary, piece++)
                    {
                        int ring = NextInRing();
                        _sentInstances.Pieces[piece] = Streams[ring];
                        Upload(Streams[ring], instances + first, Math.Min(Ordinary, moved - first) * sizeof(Instance), null, 0, "instances", ring);
                    }
                }
            }
            PerfTrace.Leg(ref step, grid ? "windows: buffers" : "visor: water buffers");

            GpuTime.Open(_context);
            _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            _context.Rasterizer.State = _raster;

            for (int map = 0; map < set.MapCount; map++)
            {
                bool wiped = set.Wipe[map];
                set.Wipe[map] = false;
                if (!set.Stepped[map] || set.TargetOf(map) == null)
                    continue;

                Sheet sheet = set.Sheets[map / 3];
                VertexShader vsDrop = sheet.Shaped == null ? _vsDrop : _vsDropSmall;
                PixelShader psRub = sheet.Shaped == null ? _psRub : _psRubSmall, psMoving = sheet.Shaped == null ? _psMoving : _psMovingSmall;
                _context.Rasterizer.SetViewport(0, 0, sheet.Resolution, sheet.Resolution);
                _context.OutputMerger.SetRenderTargets(set.TargetOf(map));

                if (!wiped)
                {
                    _context.InputAssembler.InputLayout = _flatLayout;
                    _context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(flat, sizeof(Vertex), 0));
                    _context.VertexShader.Set(_vsFlat);
                    _context.PixelShader.Set(_psFlat);
                    _context.OutputMerger.SetBlendState(_blendFade);
                    _context.Draw(6, FirstFlat[map]);

                    if (BandVertices[map] > 0)
                    {
                        _context.OutputMerger.SetBlendState(_blendOff);
                        _context.Draw(BandVertices[map], FirstFlat[map] + 6);
                    }
                }

                // Moving drops rub out the sitting water under them; then the sitting drops looked
                // at this frame are redrawn; then the moving drops themselves.
                Draw(ref _sentInstances, _dropLayout, vsDrop, psRub, _blendRub, FirstMoving[map], MovingDrawn[map]);
                Draw(ref _sentStamps, _sitLayout, _vsSit, _psSitting, _blendSitting, FirstSitting[map], SittingDrawn[map]);
                Draw(ref _sentInstances, _dropLayout, vsDrop, psMoving, _blendMoving, FirstMoving[map], MovingDrawn[map]);
            }

            GpuTime.Close(_context, ReferenceEquals(set, _main) ? "drops on glass and surfaces: their water maps" : "drops on the visor: their water map");
            using (CommandList commands = _context.FinishCommandList(false))
            {
                PerfTrace.Leg(ref step, grid ? "windows: record water maps" : "visor: record water map");
                device.ImmediateContext.ExecuteCommandList(commands, true);
                PerfTrace.Leg(ref step, grid ? "windows: submit water maps" : "visor: submit water map");
            }
        }

        private static int NextInRing()
        {
            int ring = _ringSlot;
            _ringSlot = (_ringSlot + 1) % Ring;
            return ring;
        }

        private static void Draw(ref Sent sent, InputLayout layout, VertexShader vertex, PixelShader shader, BlendState blend, int first, int count)
        {
            if (count <= 0)
                return;

            _context.InputAssembler.InputLayout = layout;
            _context.VertexShader.Set(vertex);
            _context.PixelShader.Set(shader);
            _context.OutputMerger.SetBlendState(blend);
            // A range across the end of a piece is drawn as two, one after the other with the same state: the same order of drops, the same picture.
            while (count > 0)
            {
                int piece = first / sent.PieceSize, at = first - piece * sent.PieceSize, take = Math.Min(count, sent.PieceSize - at);
                _context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(sent.Pieces[piece], sent.Stride, piece == 0 ? sent.Offset : 0));
                _context.DrawInstanced(6, take, 0, at);
                first += take;
                count -= take;
            }
        }

        // The map repeats, so a drop that reaches over an edge of it must be drawn at the far edge as well: those few are listed again there. (Every
        // drop used to be drawn four times over, three of them to land outside the picture.)
        private static void OverEdges(int first)
        {
            Instance[] list = Instances;
            for (int i = first, end = _drawn - _sat; i < end; i++)
            {
                float reach = list[i].Long + list[i].Wide, u = list[i].U, v = list[i].V;
                float du = u < reach ? 1f : u > 1f - reach ? -1f : 0f, dv = v < reach ? 1f : v > 1f - reach ? -1f : 0f;
                if (du == 0f && dv == 0f)
                    continue;

                for (int copy = 1; copy < 4 && _drawn < MaxInstances; copy++)
                {
                    float addU = (copy & 1) != 0 ? du : 0f, addV = (copy & 2) != 0 ? dv : 0f;
                    if ((copy & 1) != 0 && du == 0f || (copy & 2) != 0 && dv == 0f)
                        continue;
                    ref Instance o = ref list[_drawn++ - _sat];
                    o = list[i];
                    o.U += addU;
                    o.V += addV;
                }
            }
        }

        // The same for the sitting drops. (As wide as long: what was Long + Wide.)
        private static void StampsOverEdges(int first)
        {
            Stamp[] list = Stamps;
            for (int i = first, end = _sat; i < end; i++)
            {
                float reach = list[i].Long + list[i].Long, u = list[i].U, v = list[i].V;
                float du = u < reach ? 1f : u > 1f - reach ? -1f : 0f, dv = v < reach ? 1f : v > 1f - reach ? -1f : 0f;
                if (du == 0f && dv == 0f)
                    continue;

                for (int copy = 1; copy < 4 && _drawn < MaxInstances; copy++)
                {
                    float addU = (copy & 1) != 0 ? du : 0f, addV = (copy & 2) != 0 ? dv : 0f;
                    if ((copy & 1) != 0 && du == 0f || (copy & 2) != 0 && dv == 0f)
                        continue;
                    _drawn++;
                    ref Stamp o = ref list[_sat++];
                    o = list[i];
                    o.U += addU;
                    o.V += addV;
                }
            }
        }

        /// <summary>The same, with the inputs spelled out. For running it outside the game.</summary>
        public static bool StepFor(Device device, long grid, Vector3 camera, Vector3 up, Vector3 air, float seconds, float level, float amount)
        {
            var input = new Inputs { Grid = grid, Camera = camera, Up = up, Air = air, Seconds = seconds, Level = level, Amount = amount, Size = 1f, Slip = 1f, Wander = 1f, Vary = 1f, Spread = 0.6f, SmallGrip = 1f, Jag = 1f, Even = true, Soaked = SoakedFor };
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            bool ok = Step(Main, device, ref input);
            LastStepTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
            return ok;
        }

        /// <summary>How much rain has fallen already, for StepFor (see Inputs.Soaked).</summary>
        public static float SoakedFor;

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

        internal static string Sizes(Plane plane)
        {
            double water = 0, under = 0;
            int big = 0;
            for (int i = 0; i < plane.Used; i++)
            {
                float r = plane.Sitting[i].R;
                if (r <= 0f) continue;
                water += r * r * r;
                under += Math.PI * r * r;
                if (r > 0.002f) big++;
            }

            MapStep of = _set.Jobs[Array.IndexOf(_set.Planes, plane)];
            float reach = _set.Sheets[of.Map / 3].Reach;
            double area = 4.0 * reach * reach;
            return plane.Count + " sitting, " + big + " of them over 2 mm, " + plane.MovingCount + " moving; " + (water * 2.094 / area * 1e6).ToString("0.0") + " g/m2, " + (under / area * 100).ToString("0.0") + " % covered, one of " + (of.ReleaseRadius * 2000f).ToString("0.0") + " mm lets go (the largest there is: " + (_maxR * 2000f).ToString("0.0") + ")";
        }

        // Each map has one writer. All camera, exposure and surface inputs are
        // captured by the render thread before dispatch. No D3D calls on workers.
        private static readonly ParallelOptions MapOptions = new ParallelOptions {
            MaxDegreeOfParallelism = Math.Min(3, Math.Max(1, Environment.ProcessorCount / 3)),
            TaskScheduler = TaskScheduler.Default
        };
        private static readonly MapStep[] Steps = new MapStep[Maps];
        private static readonly Action<int> RunStep = i => Steps[i].Run();

        internal sealed partial class MapStep
        {
            internal int Map;
            internal float ReleaseRadius => LetsGo(_centre.X, _centre.Y, 1f);
            private readonly Random Rng;
            private Plane _plane;
            private Sheet _sheet;   // the level's maps it is drawn into, and with them its own lengths
            private bool _begin, _trace;
            internal bool All;      // every sitting drop is listed at this step (Set.Anew)
            private float _drawSize;
            private Stamp[] _stamps;
            private int _stampCount;
            internal long Moving, Sitting, Seeding, Arrivals, ContactTicks;
            internal int ContactSamples, MovingSteps;
            private int _samplePhase;

            // At most one map begins, or lists all it has, in Move. Its much larger scratch buffers
            // are shared across frames and never accessed by ongoing maps.
            private static Stamp[] _cold;
            internal MapStep(int seed)
            {
                Rng = new Random(seed);
                _next ^= unchecked((uint)seed * 2654435761u);
            }

            internal void Prepare(Plane plane, int map, ref Inputs input, bool begins, bool all, float seconds, float drawn, bool trace)
            {
                Map = map;
                _sheet = _set.Sheets[map / 3];
                All = all;
                if ((begins || all) && _cold == null) _cold = new Stamp[MaxSitting];
                OnMap(ref input, map / 3, map % 3);
                _plane = plane;
                _begin = begins;
                _seconds = seconds;
                _drawSize = drawn;
                _trace = trace;
                Moving = Sitting = Seeding = Arrivals = ContactTicks = 0;
                ContactSamples = MovingSteps = 0;
                _stampCount = _goneCount = 0;
            }

            internal void Run()
            {
                Plane plane = _plane;
                long stamp = _trace ? Perf.Now() : 0;
                if (_begin)
                {
                    plane.Clear();
                    plane.Placed = true;
                    plane.LastX = _centre.X;
                    plane.LastY = _centre.Y;
                    Soak(plane, _soaked, _drawSize);
                    if (_trace) Charge(ref stamp, ref Seeding);
                }
                else
                {
                    StepMoving(plane);
                    if (_trace) Charge(ref stamp, ref Moving);
                    StepSitting(plane, _drawSize);
                    if (_trace) Charge(ref stamp, ref Sitting);
                    SeedEntered(plane, _drawSize);
                    if (_trace) Charge(ref stamp, ref Seeding);
                    Arrive(plane, _drawSize);
                    if (_trace) Charge(ref stamp, ref Arrivals);
                    if (All)
                    {
                        if (plane.Filled > 0f) SeedRound(plane);
                        // (What this step has listed so far is among them.)
                        _stampCount = 0;
                        Bead[] beads = plane.Sitting;
                        for (int i = 0; i < plane.Used; i++)
                            if (beads[i].R > 0f && Math.Abs(beads[i].X - _centre.X) <= _sheet.Reach && Math.Abs(beads[i].Y - _centre.Y) <= _sheet.Reach)
                                Sit(beads[i].X, beads[i].Y, beads[i].R, _drawSize, plane.Grip[i]);
                    }
                }
            }

            internal void Pack()
            {
                int map = Map;
                FirstSitting[map] = _sat;
                int take = Math.Min(_stampCount, MaxInstances - MaxMoving - _drawn);
                if (take > 0)
                {
                    Array.Copy(_begin || All ? _cold : _stamps, 0, Stamps, _sat, take);
                    _sat += take;
                    _drawn += take;
                }
                StampsOverEdges(FirstSitting[map]);
                SittingDrawn[map] = _sat - FirstSitting[map];
                FirstMoving[map] = _drawn - _sat;
                Instance[] instances = Instances;
                for (int i = 0; i < _plane.MovingCount && _drawn < MaxInstances; i++)
                    Describe(ref _plane.Moving[i], ref instances[_drawn++ - _sat], _seconds, _drawSize);
                if (_begin)
                    for (int i = 0; i < _laidCount && _drawn < MaxInstances; i++)
                        instances[_drawn++ - _sat] = _laid[i];
                Shaped shaped = _sheet.Shaped;
                if (shaped != null)
                    for (int i = FirstMoving[map]; i < _drawn - _sat; i++)
                        shaped.Run(ref instances[i]);
                for (int i = 0; i < _goneCount && _drawn < MaxInstances; i++)
                    instances[_drawn++ - _sat] = _gone[i];
                OverEdges(FirstMoving[map]);
                MovingDrawn[map] = _drawn - _sat - FirstMoving[map];
                _surface = null;
                _shade = _shadeLate = _soakMask = null;
            }

            internal static void ReleaseScratch()
            {
                _cold = null;
                _laid = null;
                _passed = null;
            }
            private float _downX, _downY, _airX, _airY, _shearPerSize, _seconds;
            private Vector3 _down3, _air3;
            private int _axis, _surfaceN;
            private float _gravityK, _windK, _shearK, _surfaceInv;
            private float _axialShear;
            private Vector3[] _surface;
            private Vector2 _centre;
            private float[] _shade, _shadeLate;      // with _even: what of that gets past whatever stands over the glass, place by place, now and lately (PaneShadow.cs); null: all of it
            private float _shadeK, _shadeOpen;
            private float[] _soakMask;
            private int _movingLimit;
            private float _evenAll, _evenDirect;     // with _even: what Exposure answers everywhere on this map
            private float _pace = 1f;    // 1 / the level's scale: a drop's real speed, in the level's own lengths
            // Where the drops are of another size than the level's own (Sheet.Coarser) they still run at the same speed over the glass, which is another for their size: so rain comes faster or slower by as much. Else
            // more or fewer of them would be running at a time.
            private float _fewer = 1f;

            // And what is the same for every drop on one map.
            private void OnMap(ref Inputs input, int level, int axis)
            {
                float scale = _sheet.Scale;
                _centre = Across(input.Camera, axis) / scale;
                int map = level * 3 + axis;
                bool kept = input.Even && input.Kept != null && input.Kept.Now(map) != null;
                _shade = kept ? input.Kept.Now(map) : null;
                _shadeLate = kept ? input.Kept.Late(map) : null;
                _shadeOpen = kept ? input.Kept.Open(map) : 1f;
                _soakMask = kept ? input.Kept.SoakMask(map) : null;
                // Do not concentrate the whole square's runoff budget on one pane.
                // Existing drops finish their paths when the footprint shrinks.
                _movingLimit = kept ? Math.Max(1, (int)(MaxMoving * input.Kept.RunoffShare(map))) : MaxMoving;
                _shadeK = scale / PaneShadow.Cell;
                _pace = 1f / scale;
                _fewer = 1f / _sheet.Coarser;
                _axis = axis;

                // A map stands for surfaces facing along its axis, so where nothing better is known a drop on it gets
                // the part of gravity and of the wind that lies in the map's plane.
                Vector2 down2 = Across(-input.Up, axis), air2 = Across(input.Air, axis);
                float density = MathHelper.Clamp(WeatherState.WeatherDensity, 0f, 2f);
                float slip = input.Slip > 0f ? input.Slip : 1f;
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
                _gravityK = gravity;
                _windK = wind;
                _shearK = density / 400f;
                // A known pane uses a different rounding order from the fallback.
                _axialShear = (air2.X * air2.X + air2.Y * air2.Y) * _shearK;
                Scene.SurfaceMap surface = input.Surfaces != null && level < input.Surfaces.Length ? input.Surfaces[level] : null;
                _surface = surface != null && surface.Grid == input.Grid ? surface.Normals[axis] : null;
                _surfaceN = surface != null ? surface.N : 1;
                _surfaceInv = surface != null ? scale / surface.Cell : 1f;

                // The local surface map cannot tell us where to skip drops. A pane far behind
                // this one can read the same spot. Only PaneShadow sees the full set of panes.
                if (_even)
                    _evenAll = Meets(_fall3.X == 0f && _fall3.Y == 0f && _fall3.Z == 0f ? 1f : Math.Abs(axis == 0 ? _fall3.X : axis == 1 ? _fall3.Y : _fall3.Z), out _evenDirect);
            }

            // Plays what Move has listed into the maps.
            // What a drop of radius `r` would do here if nothing held it: its velocity, and how flat the
            // air smears it (0 a bead, towards 1 a streak) and how far it is torn off (0 through the
            // whole range where drops are streaks, rising only in air fast enough to strip those too).
            // Gravity's pull grows with a drop's volume and its grip with its width, so speed down a
            // wall goes with the square of its size; the wind's push grows with its face, and levels off
            // at a top speed that rises as the drop flattens.
            private void Drive(float x, float y, float r, out float wantX, out float wantY, out float flat, out float torn)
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
                    Vector3 n = NormalAt(x, y);
                    // On an axis-aligned pane projecting onto the face only changes
                    // the component that Across discards. Keep sloped panes exact.
                    if (_axis == 0 ? n.Y != 0f || n.Z != 0f : _axis == 1 ? n.X != 0f || n.Z != 0f : n.X != 0f || n.Y != 0f)
                    {
                        Vector2 d2 = Across(_down3 - n * Vector3.Dot(_down3, n), _axis);
                        Vector2 a2 = Across(_air3 - n * Vector3.Dot(_air3, n), _axis);
                        downX = d2.X * _gravityK;
                        downY = d2.Y * _gravityK;
                        airX = a2.X * _windK;
                        airY = a2.Y * _windK;
                        shearPerSize = (a2.X * a2.X + a2.Y * a2.Y) * _shearK;
                    }
                    else if (n.X != 0f || n.Y != 0f || n.Z != 0f)
                        shearPerSize = _axialShear;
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
            private float Exposure(float x, float y, out float direct)
            {
                if (_even)
                {
                    direct = _evenDirect;
                    return _shade == null ? _evenAll : _evenAll * Shade(_shade, x, y);
                }

                direct = 1f;
                if (_fall3.X == 0f && _fall3.Y == 0f && _fall3.Z == 0f)
                    return 1f;

                float facing;
                Vector3 n = Vector3.Zero;
                if (_surface != null)
                    n = NormalAt(x, y);

                if (n.X != 0f || n.Y != 0f || n.Z != 0f)
                    facing = -Vector3.Dot(n, _fall3);
                else
                    facing = Math.Abs(_axis == 0 ? _fall3.X : _axis == 1 ? _fall3.Y : _fall3.Z);

                return Meets(facing, out direct);
            }

            // How much of it gets past what stands over the glass there, 0 to 1: between the middles of the four cells of the net round about.
            private float Shade(float[] shade, float x, float y)
            {
                const int last = PaneShadow.Side - 1;
                float ax = x * _shadeK - 0.5f, ay = y * _shadeK - 0.5f;
                int ix = FloorCell(ax), iy = FloorCell(ay);
                ax -= ix;
                ay -= iy;
                int x0 = ix & last, x1 = (ix + 1) & last, y0 = (iy & last) * PaneShadow.Side, y1 = ((iy + 1) & last) * PaneShadow.Side;
                return (shade[x0 + y0] * (1f - ax) + shade[x1 + y0] * ax) * (1f - ay) + (shade[x0 + y1] * (1f - ax) + shade[x1 + y1] * ax) * ay;
            }

            // How much a drop loses to the air in a second where so much of the rain gets to it: out of the rain it dries as it does when the rain is over.
            private float DriesAt(float shade) => shade >= 0.2f ? _dry : Math.Max(_dry, 0.00025f * (1f - shade * 5f));

            // The same for a face that meets the fall at this angle (1 square on, 0 side on, -1 turned away). The shader has the same sum (WS_Meets in Overlay.hlsli): keep the two alike.
            private float Meets(float facing, out float direct)
            {
                direct = facing > 0f ? facing : 0f;
                float spray = _lee * (0.35f + 0.325f * (facing + 1f));
                float all = direct + spray * (1f - direct);
                if (all > 1f) all = 1f;
                direct = all > 1e-5f ? direct / all : 0f;
                return all;
            }

            // The speed below which a drop of this size stays put. `hold` is the drop's own grip
            // against the others, so that drops of one size do not all let go together.
            private float GripSpeed(float r, float hold)
            {
                // A large drop lets go at 0.04 m/s. A smaller one holds harder, by an amount the "small
                // drop grip" setting scales: at 0 every drop lets go as easily as the largest.
                return (0.04f + 0.15f * _smallGrip * (1f - Math.Min(r / _maxR, 1f))) * hold;
            }

            // ---- moving drops: stepped every frame ---------------------------------------------------------------------

            private void StepMoving(Plane plane)
            {
                Drop[] drops = plane.Moving;
                float seconds = _seconds;
                float rootSeconds = (float)Math.Sqrt(seconds);
                float ease = Math.Min(1f, seconds / 0.025f);     // quick enough that a kink stays a kink

                MovingSteps = plane.MovingCount;
                int sampleAt = _trace ? ((_samplePhase++ + Map * 17) & 63) : -1;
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
                    d.R -= seconds * (speed * 0.0008f + (_shade == null ? _dry : DriesAt(Shade(_shade, d.X, d.Y))) + _boil + 0.03f * d.Torn * d.Torn);

                    // Rotate through one in 64 moving drops when recording.
                    long contactStart = (i & 63) == sampleAt ? Perf.Now() : 0;
                    // It takes up every sitting drop it touches.
                    for (int guard = 0; guard < 4; guard++)
                    {
                        int hit = Touching(plane, d.X, d.Y, d.R, true);
                        if (hit < 0)
                            break;

                        d.R = Math.Min(_maxR, Cbrt(Cube(d.R) + Cube(plane.Sitting[hit].R)));
                        if (_sheet.Shaped != null) Gone(ref plane.Sitting[hit], plane.Grip[hit]);
                        FreeSitting(plane, hit);
                    }
                    if (contactStart != 0)
                    {
                        ContactTicks += Perf.Now() - contactStart;
                        ContactSamples++;
                    }

                    bool gone = d.R < MinRadius || Math.Abs(d.X - _centre.X) > _sheet.Reach || Math.Abs(d.Y - _centre.Y) > _sheet.Reach;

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

            private void StepSitting(Plane plane, float drawn)
            {
                if (plane.Used == 0)
                    return;

                int visit = plane.Used / Slices + 1;
                float since = _seconds * Slices;        // about how long since each of these was last looked at
                // It swells at a rate set against the size ceiling: at a rain rate of 1, about a minute of
                // the heaviest rain takes a newly landed drop to the size that lets go on a wall. This is
                // the rain that falls straight onto the drop, so it goes with the rain rate too.
                // (How much of that rain reaches this drop goes by the surface it is on: see Exposure.)
                float swell = since * 0.003f * _maxR * _falling * _lands * _fewer;
                float loss = since * (_dry + _boil);
                bool shaded = _shade != null && _shadeOpen < 0.9999f;

                for (int n = 0; n < visit; n++)
                {
                    int i = plane.Cursor;
                    plane.Cursor = plane.Cursor + 1 >= plane.Used ? 0 : plane.Cursor + 1;

                    float r = plane.Sitting[i].R;
                    if (r <= 0f)
                        continue;

                    float x = plane.Sitting[i].X, y = plane.Sitting[i].Y;

                    // It swells while it rains and dries when it does not.
                    // And it loses a little to the air all the time, the more the smaller it is: in light
                    // rain the smallest drops dwindle and go while the larger ones still grow.
                    // (And where something keeps the rain off, it does not swell and dries.)
                    float gets = Exposure(x, y, out _);
                    if (shaded)
                        loss = since * (DriesAt(gets / Math.Max(_evenAll, 1e-3f)) + _boil);
                    r = Math.Min(_maxR, r + swell * gets - loss - since * 0.000003f * (0.0015f / r));

                    if (r < MinRadius || Math.Abs(x - _centre.X) > _sheet.Reach || Math.Abs(y - _centre.Y) > _sheet.Reach)
                    {
                        RemoveSitting(plane, i);
                        continue;
                    }

                    plane.Sitting[i].R = r;
                    // Drive has no side effects. At capacity this drop can only stay put.
                    if (plane.MovingCount >= _movingLimit)
                    {
                        Sit(x, y, r, drawn, plane.Grip[i]);
                        continue;
                    }

                    // Heavy enough, or blown hard enough, to break its grip: it lets go.
                    Drive(x, y, r, out float wantX, out float wantY, out float flat, out float torn);
                    float grip = GripSpeed(r, plane.Grip[i]);
                    if (wantX * wantX + wantY * wantY > grip * grip)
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
                        if (_sheet.Shaped != null) Gone(ref plane.Sitting[i], plane.Grip[i]);
                        RemoveSitting(plane, i);
                        continue;
                    }

                    Sit(x, y, r, drawn, plane.Grip[i]);
                }
            }

            // The square a map covers moves with the camera. The strip it newly takes in has just been
            // wiped and holds nothing, and left to the rain alone it took seconds to fill: walking up
            // to a row of windows, the leading edge of each level showed bare glass for a moment. But
            // that glass has been out in the same rain as the rest. So the strip is given drops at once,
            // as many to the square metre as the rest of the square holds, each the size of a drop
            // picked from those already there. They are ordinary drops from then on.
            //
            // A strip that wants more than MostSeeded marks the map as short (Thin): it has gone too fast for what is left of it to say what the
            // new glass should hold, and it is begun anew once the camera is at rest (RestSeconds). It used to be begun anew within a few frames,
            // by the first drawn frame that found the camera where it was. So that glass in view is no barer until the rest than it was then, a
            // map that is short is filled, strip by strip, as one begun anew is: with as many drops as that much rain leaves (Reckon, the sums
            // of Soak), up to MostFilled a step; and the drops it has left behind give up their places at once (ClearLeft), not when their turn
            // comes round. Once it has gone further than it is wide in this way, with no strip cut short, all it holds is new, and it need not
            // be begun anew at all (Plane.Renewed). A map that is not short is filled as it always was.
            private const int MostSeeded = 4000, MostFilled = 24000;

            private void SeedEntered(Plane plane, float drawn)
            {
                float reach = _sheet.Reach, side = 2f * reach;
                float dx = _centre.X - plane.LastX, dy = _centre.Y - plane.LastY;
                plane.LastX = _centre.X;
                plane.LastY = _centre.Y;

                // Two strips: one along the edge the square moved towards in x, the full height; one
                // along the edge it moved towards in y, across what the first does not cover.
                float ax = Math.Min(Math.Abs(dx), side), ay = Math.Min(Math.Abs(dy), side);
                float areaX = ax * side, areaY = (side - ax) * ay, area = areaX + areaY;
                // (As many as where nothing keeps the rain off, and then each only with the chance that the rain has had there: the rest of the square may lie
                // under a roof and hold hardly any, and the glass that comes into it be out in the rain, or the other way about.)
                bool renewing = plane.Thin && _even;
                if (renewing)
                {
                    if (Math.Abs(_centre.X - plane.ShortX) >= side || Math.Abs(_centre.Y - plane.ShortY) >= side)
                        plane.Renewed = true;
                    ClearLeft(plane, dx, dy);
                    if (area > 0f)
                        Reckon(plane, true);
                }
                else if (_shade == null)
                {
                    plane.Dense = plane.Count / (side * side);
                    plane.DenseRuns = plane.MovingCount / (side * side);
                }
                else if (_shadeOpen > 0.3f && plane.Count > 200)
                {
                    plane.Dense = plane.Count / (side * side * _shadeOpen);
                    plane.DenseRuns = plane.MovingCount / (side * side * _shadeOpen);
                    for (int n = 0; n < 2; n++)
                    {
                        float one = plane.Sitting[Rng.Next(plane.Used)].R;
                        if (one > 0f)
                            plane.Sizes[plane.SizesKnown < plane.Sizes.Length ? plane.SizesKnown++ : Rng.Next(plane.Sizes.Length)] = one;
                    }
                }

                if (area <= 0f)
                    return;

                // (With nearly all of the square under a roof there is nothing to count: it is reckoned, now and then.)
                if (!renewing && _shade != null && _shadeOpen <= 0.3f && (plane.Dense <= 0f || (_set.Frame & 63) < 2))
                    Reckon(plane);
                if (plane.Dense <= 0f)
                    return;

                plane.Seeding += plane.Dense * area;
                int seed = (int)plane.Seeding;
                plane.Seeding -= seed;
                if (!renewing && seed > MostSeeded)
                {
                    seed = MostSeeded;
                    plane.Thin = true;
                    if (_even)
                    {
                        // Short from this step on, and this strip is the first to be filled so.
                        renewing = true;
                        plane.ShortX = _centre.X - dx;
                        plane.ShortY = _centre.Y - dy;
                        plane.Renewed = false;
                        ClearLeft(plane, dx, dy);
                        Reckon(plane, true);
                        seed = (int)(plane.Dense * area);
                        plane.Seeding = 0f;
                    }
                }

                if (renewing && seed > MostFilled)
                {
                    // (Not all that this strip wants: from here the map is short as if it had just been found so.)
                    seed = MostFilled;
                    plane.ShortX = _centre.X;
                    plane.ShortY = _centre.Y;
                    plane.Renewed = false;
                }

                for (int n = 0; n < seed; n++)
                {
                    // (No room left: a map that holds all it can. The rest would be turned away one by one.)
                    if (renewing && plane.FreeCount == 0 && plane.Used >= MaxSitting)
                        break;

                    InStrip(ax, ay, areaX, area, dx, dy, out float x, out float y);
                    if (_shadeLate != null && Rng.NextDouble() >= Shade(_shadeLate, x, y))
                        continue;

                    // (A map that is short takes the sizes that Reckon has for it, and its drops are not kept off one another: as Soak lays them.)
                    float r = 0f;
                    if (renewing)
                        r = plane.Sizes[Rng.Next(plane.SizesKnown)];
                    else
                    {
                        for (int tries = 0; tries < 4 && r <= 0f && (_shade == null || plane.Count > 200); tries++)
                            r = plane.Sitting[Rng.Next(plane.Used)].R;
                        if (r <= 0f && _shade != null && plane.SizesKnown > 0)
                            r = plane.Sizes[Rng.Next(plane.SizesKnown)];
                    }

                    if (r <= 0f || !renewing && Touching(plane, x, y, r) >= 0)
                        continue;

                    float grip = 0.6f + 0.8f * (float)Rng.NextDouble();
                    if (AddSitting(plane, x, y, r, grip))
                        Sit(x, y, r, drawn, grip);
                }

                // And its share of running ones. (With sitting drops alone nothing cleared the new glass until some of its own had let go: walking along a
                // row of windows one saw half as many drops again as standing before them, and hardly a drip.)
                plane.SeedingRuns += plane.DenseRuns * area;
                int runs = Math.Min((int)plane.SeedingRuns, 400);
                plane.SeedingRuns -= (int)plane.SeedingRuns;
                for (int n = 0, had = plane.MovingCount; n < runs && had > 0 && plane.MovingCount < _movingLimit; n++)
                {
                    Drop d = plane.Moving[Rng.Next(had)];
                    InStrip(ax, ay, areaX, area, dx, dy, out d.X, out d.Y);
                    if (_shadeLate != null && Rng.NextDouble() >= Shade(_shadeLate, d.X, d.Y))
                        continue;
                    d.Phase = (float)Rng.NextDouble();
                    d.KinkLeft = 0f;
                    plane.Moving[plane.MovingCount++] = d;
                }
            }

            // The drops the square has left behind as it moved on by (dx, dy), let go at once: every one in the columns and rows of buckets that
            // its trailing edges have crossed which now lies outside it. (StepSitting lets them go as it comes to them, within Slices steps; a
            // map that holds all it can has no room for the new glass's drops until then.)
            private void ClearLeft(Plane plane, float dx, float dy)
            {
                if (plane.Count == 0)
                    return;

                float reach = _sheet.Reach, scale = _sheet.HashScale;
                int side = _sheet.HashSide, mask = side - 1;
                if (dx != 0f)
                {
                    float edge = dx > 0f ? _centre.X - reach : _centre.X + reach;
                    int from = FloorCell(Math.Min(edge, edge - dx) * scale), to = FloorCell(Math.Max(edge, edge - dx) * scale);
                    if (to - from >= side) { from = 0; to = mask; }
                    for (int column = from; column <= to; column++)
                        for (int row = 0, bucket = column & mask; row < side; row++, bucket += side)
                            if (plane.Buckets[bucket] != 0) ClearBucket(plane, bucket);
                }

                if (dy != 0f)
                {
                    float edge = dy > 0f ? _centre.Y - reach : _centre.Y + reach;
                    int from = FloorCell(Math.Min(edge, edge - dy) * scale), to = FloorCell(Math.Max(edge, edge - dy) * scale);
                    if (to - from >= side) { from = 0; to = mask; }
                    for (int row = from; row <= to; row++)
                        for (int column = 0, bucket = (row & mask) * side; column < side; column++, bucket++)
                            if (plane.Buckets[bucket] != 0) ClearBucket(plane, bucket);
                }
            }

            // (A bucket serves every place one period apart, so each drop in it is asked where it really is.)
            private void ClearBucket(Plane plane, int bucket)
            {
                float reach = _sheet.Reach;
                Bead[] beads = plane.Sitting;
                int head = plane.Buckets[bucket], previous = 0;
                while (head != 0)
                {
                    int next = beads[head - 1].Next;
                    if (Math.Abs(beads[head - 1].X - _centre.X) > reach || Math.Abs(beads[head - 1].Y - _centre.Y) > reach)
                    {
                        if (previous == 0) plane.Buckets[bucket] = next;
                        else beads[previous - 1].Next = next;
                        FreeSitting(plane, head - 1);
                    }
                    else
                        previous = head;

                    head = next;
                }
            }

            // Somewhere in the strips a map has newly taken in.
            private void InStrip(float ax, float ay, float areaX, float area, float dx, float dy, out float x, out float y)
            {
                float reach = _sheet.Reach, side = 2f * reach;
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
            }

            // New rain. The number of drops follows how hard it is raining. One that lands on another
            // joins it.

            private void Arrive(Plane plane, float drawn)
            {
                // Rain lands at a rate: so many drops a square metre a second, set by how hard it is
                // raining and by the rain rate setting. Nothing sets how many drops there are. That comes
                // out of the balance between rain landing and drops joining, running off and drying.
                // (It used to be a quota that was topped up, so rain stopped landing once the quota was
                // full and fell fastest where most had just been swept away.)
                float area = 4f * _sheet.Reach * _sheet.Reach;
                plane.Landing += 30f * area * _falling * _lands * _seconds * _fewer;
                int arrive = (int)plane.Landing;
                plane.Landing -= arrive;
                arrive = Math.Min(arrive, 6000);

                for (int n = 0; n < arrive; n++)
                {
                    float x = _centre.X + ((float)Rng.NextDouble() * 2f - 1f) * _sheet.Reach;
                    float y = _centre.Y + ((float)Rng.NextDouble() * 2f - 1f) * _sheet.Reach;

                    // Less lands where the surface is turned from the rain; and what gets there as
                    // spray lands as fine drops.
                    float reaches = Exposure(x, y, out float direct);
                    if (reaches < 1f && Rng.NextDouble() >= reaches)
                        continue;

                    float pick = (float)Rng.NextDouble();
                    pick *= pick;
                    float largest = Rng.NextDouble() < direct ? 0.42f : 0.2f;
                    float r = 0.0012f + Math.Max(0f, largest * _maxR - 0.0012f) * pick * pick;

                    // Now and then one comes that is heavy enough to run at once, or very nearly. (Without those a pane stood in the rain with not one drip on it until
                    // the first of the fine ones had grown to that size: three quarters of a minute beside the heaviest rain, and three minutes in an ordinary
                    // shower, and then they all went at once. A drip that starts early takes up what is in its way and draws the first streaks.)
                    if (_even && Rng.NextDouble() < HeavyShare)
                        r = _maxR * (0.5f + 0.25f * (float)Rng.NextDouble());

                    int hit = Touching(plane, x, y, r);
                    if (hit >= 0)
                    {
                        r = Math.Min(_maxR, Cbrt(Cube(plane.Sitting[hit].R) + Cube(r)));
                        plane.Sitting[hit].R = r;
                        Sit(plane.Sitting[hit].X, plane.Sitting[hit].Y, r, drawn, plane.Grip[hit]);
                    }
                    else
                    {
                        float grip = 0.6f + 0.8f * (float)Rng.NextDouble();
                        if (AddSitting(plane, x, y, r, grip))
                            Sit(x, y, r, drawn, grip);
                    }
                }
            }

            private bool AddSitting(Plane plane, float x, float y, float r, float grip)
            {
                int i;
                if (plane.FreeCount > 0)
                    i = plane.Free[--plane.FreeCount];
                else if (plane.Used < MaxSitting)
                    i = plane.Used++;
                else
                    return false;

                plane.Sitting[i].X = x;
                plane.Sitting[i].Y = y;
                plane.Sitting[i].R = r;
                plane.Grip[i] = grip;

                int bucket = Bucket(x, y);
                plane.Sitting[i].Next = plane.Buckets[bucket];
                plane.Buckets[bucket] = i + 1;
                plane.Count++;
                return true;
            }

            private void RemoveSitting(Plane plane, int i)
            {
                int bucket = Bucket(plane.Sitting[i].X, plane.Sitting[i].Y);
                int at = plane.Buckets[bucket] - 1;
                if (at == i)
                {
                    plane.Buckets[bucket] = plane.Sitting[i].Next;
                }
                else
                {
                    while (at >= 0)
                    {
                        int next = plane.Sitting[at].Next - 1;
                        if (next == i)
                        {
                            plane.Sitting[at].Next = plane.Sitting[i].Next;
                            break;
                        }

                        at = next;
                    }
                }

                FreeSitting(plane, i);
            }

            private static void FreeSitting(Plane plane, int i)
            {
                plane.Sitting[i].R = 0f;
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

            // Coordinates are in the grid's local frame. Keep floor semantics on the
            // negative side of the wrap without round-tripping through a double.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static int FloorCell(float value)
            {
                int cell = (int)value;
                return value < cell ? cell - 1 : cell;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private Vector3 NormalAt(float x, float y)
            {
                int mask = _surfaceN - 1;
                return _surface[(FloorCell(x * _surfaceInv) & mask) + (FloorCell(y * _surfaceInv) & mask) * _surfaceN];
            }

            private int Bucket(float x, float y)
            {
                float scale = _sheet.HashScale;
                int bx = FloorCell(x * scale) & (_sheet.HashSide - 1);
                int by = FloorCell(y * scale) & (_sheet.HashSide - 1);
                return bx + by * _sheet.HashSide;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static int Contact(Bead[] beads, int head, float x, float y, float r, int[] buckets, int bucket, bool take)
            {
                int previous = 0;
                while (head != 0)
                {
                    ref Bead bead = ref beads[head - 1];
                    float dx = bead.X - x, dy = bead.Y - y, reach = (bead.R + r) * 0.8f;
                    if (dx * dx + dy * dy < reach * reach)
                    {
                        // Moving water consumes this bead. Unlink at the point of
                        // contact instead of hashing and searching the chain again.
                        if (take)
                        {
                            if (previous == 0) buckets[bucket] = bead.Next;
                            else beads[previous - 1].Next = bead.Next;
                        }
                        return head - 1;
                    }
                    previous = head;
                    head = bead.Next;
                }
                return -1;
            }

            // The first sitting drop overlapping a circle.
            private int Touching(Plane plane, float x, float y, float r, bool take = false)
            {
                if (plane.Count == 0) return -1;
                int side = _sheet.HashSide, mask = side - 1;
                float scale = _sheet.HashScale;
                int cx = FloorCell(x * scale), cy = FloorCell(y * scale);
                // Preserve first-hit order, including across a wrap. Most buckets are empty.
                int left = (cx - 1) & mask, mid = cx & mask, right = (cx + 1) & mask;
                int[] buckets = plane.Buckets;
                Bead[] beads = plane.Sitting;
                for (int oy = -1; oy <= 1; oy++)
                {
                    int row = ((cy + oy) & mask) * side;
                    int a = buckets[row + left], b = buckets[row + mid], c = buckets[row + right];
                    if ((a | b | c) == 0) continue;
                    int hit;
                    if (a != 0 && (hit = Contact(beads, a, x, y, r, buckets, row + left, take)) >= 0) return hit;
                    if (b != 0 && (hit = Contact(beads, b, x, y, r, buckets, row + mid, take)) >= 0) return hit;
                    if (c != 0 && (hit = Contact(beads, c, x, y, r, buckets, row + right, take)) >= 0) return hit;
                }
                return -1;
            }

            /// <summary>What is on a map now, in a line, for the check: drops sitting and moving, their sizes, the water to the square metre and the share of the glass under drops.</summary>
            // A sitting drop as a round stamp.
            private void Sit(float x, float y, float r, float drawn, float grip)
            {
                Shaped shaped = _sheet.Shaped;
                if (shaped != null && !shaped.Shows(r * drawn * _sheet.InversePeriod, grip))
                    return;
                if (!_begin && !All)
                {
                    if (_stamps == null) _stamps = new Stamp[MaxSitting / Slices + 4096];
                    if (_stampCount == _stamps.Length) Array.Resize(ref _stamps, _stampCount * 2);
                }
                ref Stamp o = ref (_begin || All ? _cold : _stamps)[_stampCount++];
                float u = x * _sheet.InversePeriod, v = y * _sheet.InversePeriod;
                o.U = u - FloorCell(u);
                o.V = v - FloorCell(v);
                o.Long = r * drawn * _sheet.InversePeriod;
                o.Height = Math.Min(1f, r * (1f / FullRadius));
                shaped?.Sit(ref o.Long, ref o.Height);
            }

            // A moving drop as a rectangle along its travel.
            private void Describe(ref Drop d, ref Instance o, float seconds, float drawn)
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

                float u = d.X * _sheet.InversePeriod, v = d.Y * _sheet.InversePeriod;
                o.U = u - FloorCell(u);
                o.V = v - FloorCell(v);
                o.AX = ax;
                o.AY = ay;
                o.Long = back * _sheet.InversePeriod;
                o.Wide = d.R * drawn * 1.15f * _sheet.InversePeriod;
                o.LocX = back / front;
                o.LocY = 1.15f;

                float full = Math.Min(1f, d.R * (1f / FullRadius));
                o.Height = full * (1f - flat);
                o.BackRatio = o.LocX;

                // What the head loses, the streak gains: a flattened drop lays a strong trail whatever
                // its size, so at speed the surface fills with streaks. Only air fast enough to tear
                // the streaks off as well thins them again.
                o.Trail = moving * (0.6f * full + (0.55f - 0.6f * full) * flat) * (1f - d.Torn);
                o.Pad = _sheet.Shaped != null ? d.Grip : 0f;      // (it goes by that whether it is drawn: Shaped.Run, which puts there what the shader wants)
            }
        }

        // ---- drawing -----------------------------------------------------------------------------------------------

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
        private static void Wipe(ref int used, float period, float x0, float y0, float x1, float y1)
        {
            float u0 = x0 / period, u1 = x1 / period, w0 = y0 / period, w1 = y1 / period;
            float baseU = (float)Math.Floor(u0), baseW = (float)Math.Floor(w0);
            u0 -= baseU; u1 -= baseU; w0 -= baseW; w1 -= baseW;

            for (int su = 0; su <= (u1 > 1f ? 1 : 0); su++)
            for (int sw = 0; sw <= (w1 > 1f ? 1 : 0); sw++)
                Quad(ref used, Math.Max(0f, u0 - su), Math.Max(0f, w0 - sw), Math.Min(1f, u1 - su), Math.Min(1f, w1 - sw), 0f, 0f, 0f, 0f);
        }

        // One buffer, filled anew with one run of bytes, or with two, the second straight after the first.
        private static void Upload(Buffer buffer, void* first, int firstBytes, void* second, int secondBytes, string kind, int slot)
        {
            int bytes = firstBytes + secondBytes;
            if (bytes == 0) return;
            bool trace = PerfTrace.On;
            long begin = trace ? Perf.Now() : 0, mapped = 0, copied = 0;
            SharpDX.DataBox box = _context.MapSubresource(buffer, 0, MapMode.WriteDiscard, MapFlags.None);
            try
            {
                if (trace) mapped = Perf.Now();
                if (firstBytes > 0) System.Buffer.MemoryCopy(first, (void*)box.DataPointer, firstBytes, firstBytes);
                if (secondBytes > 0) System.Buffer.MemoryCopy(second, (byte*)box.DataPointer + firstBytes, secondBytes, secondBytes);
                if (trace) copied = Perf.Now();
            }
            finally { _context.UnmapSubresource(buffer, 0); }
            if (trace)
                PerfTrace.Put("drop_upload", kind, PerfTrace.Ms(mapped - begin), PerfTrace.Ms(copied - mapped),
                    PerfTrace.Ms(Perf.Now() - copied), bytes, slot, _set == _main ? 1 : 0);
        }

        // ---- Direct3D objects --------------------------------------------------------------------------------------

        private static void Create(Device device)
        {
            _device = device;
            _context = new DeviceContext(device);
            CreateRest(device);
        }

        // The maps of the body of water being stepped. Made when it is first used, those of every level that is asked for.
        private static void CreateMaps(Device device)
        {
            Asked(_set, out Plan plan);
            for (int level = 0; level < _set.Levels; level++)
            {
                Sheet sheet = _set.Sheets[level];
                _set.Put(level, plan.Use[level]);
                sheet.Shown = plan.Use[level] ? 1f : 0f;
                if (plan.Use[level])
                    MakeMaps(device, _set, sheet, plan.Size[level], plan.Coarser[level], plan.Square[level]);
            }

            if (ReferenceEquals(_set, _main))
                ShowAtOnce();
            _set.Grid = 0;
            _set.Clear();
        }

        // (The level has the new ones only once all of them are there: if one cannot be made, it still has those it had.)
        private static void MakeMaps(Device device, Set set, Sheet sheet, int size, float coarser, float square)
        {
            Texture2D maps = null;
            ShaderResourceView view = null;
            var targets = new RenderTargetView[3];
            try
            {
                maps = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = size,
                    Height = size,
                    ArraySize = set.SliceCount,
                    MipLevels = 1,
                    Format = Format.R8G8B8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                }), "DropSim.set.Maps");

                for (int i = 0; i < 3; i++)
                {
                    int place = set.SliceOf(i);
                    if (place < 0)
                        continue;       // (no such map: nothing is ever drawn in it)
                    var slice = new RenderTargetViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = RenderTargetViewDimension.Texture2DArray };
                    slice.Texture2DArray.MipSlice = 0;
                    slice.Texture2DArray.FirstArraySlice = place;
                    slice.Texture2DArray.ArraySize = 1;
                    targets[i] = new RenderTargetView(device, maps, slice);
                }

                // (Said in full: of a picture with one slice Direct3D would by itself make a view that is no array, and the shaders read an array.)
                var see = new ShaderResourceViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = ShaderResourceViewDimension.Texture2DArray };
                see.Texture2DArray.MipLevels = 1;
                see.Texture2DArray.ArraySize = set.SliceCount;
                view = new ShaderResourceView(device, maps, see);
            }
            catch
            {
                for (int i = 0; i < targets.Length; i++)
                    Dispose(ref targets[i]);
                Dispose(ref maps);
                throw;
            }

            sheet.Maps = maps;
            sheet.Targets = targets;
            sheet.View = view;
            sheet.Lay(size, coarser, square);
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

            for (int i = 0; i < Flats.Length; i++)
                Flats[i] = GpuMemory.Made(new Buffer(device, new BufferDescription(
                    MaxFlat * sizeof(Vertex), ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0)), "DropSim.flatBuffer");
            for (int i = 0; i < Streams.Length; i++)
            {
                int count = i < Ring ? Ordinary : VisorCount;
                Streams[i] = GpuMemory.Made(new Buffer(device, new BufferDescription(
                    count * sizeof(Instance), ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0)), "DropSim.stream");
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
                using (ShaderBin.Built vsSit = ShaderBin.Compile(ShaderSource, "VSSit", "vs_5_0"))
                {
                    _vsSit = new VertexShader(device, vsSit.Bytecode);
                    _sitLayout = new InputLayout(device, vsSit.Bytecode, new[]
                    {
                        new InputElement("TEXCOORD", 0, Format.R32G32B32A32_Float, 0, 0, InputClassification.PerInstanceData, 1),
                    });
                }
                _psMoving = new PixelShader(device, moving.Bytecode);
                _psSitting = new PixelShader(device, sitting.Bytecode);
                _psRub = new PixelShader(device, rub.Bytecode);
                _psFlat = new PixelShader(device, flat.Bytecode);
                _vsDropSmall = Shader(ShaderSource + SmallSource, "VSDropSmall", "vs_5_0", code => new VertexShader(device, code));
                _psMovingSmall = Shader(ShaderSource + SmallSource, "PSMovingSmall", "ps_5_0", code => new PixelShader(device, code));
                _psRubSmall = Shader(ShaderSource + SmallSource, "PSRubSmall", "ps_5_0", code => new PixelShader(device, code));
                _vsAll = Shader(CarrySource, "VSAll", "vs_5_0", code => new VertexShader(device, code));
                _psCarry = Shader(CarrySource, "PSCarry", "ps_5_0", code => new PixelShader(device, code));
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

        private static T Shader<T>(string text, string entry, string profile, Func<ShaderBytecode, T> make)
        {
            using (ShaderBin.Built built = ShaderBin.Compile(text, entry, profile))
                return make(built.Bytecode);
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
        public static byte[] ReadMap(int axis) => ReadMapOf(axis, null);

        internal static byte[] ReadMapOf(int axis, Set of)
        {
            _set = of ?? Main;
            Sheet sheet = _set.Sheets[axis / 3];
            int side = sheet.Resolution;
            Texture2DDescription description = sheet.Maps.Description;
            description.ArraySize = 1;
            description.Usage = ResourceUsage.Staging;
            description.BindFlags = BindFlags.None;
            description.CpuAccessFlags = CpuAccessFlags.Read;

            using (var copy = new Texture2D(_device, description))
            {
                DeviceContext immediate = _device.ImmediateContext;
                immediate.CopySubresourceRegion(sheet.Maps, _set.SliceOf(axis), null, copy, 0);
                SharpDX.DataBox box = immediate.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
                var result = new byte[side * side * 4];
                for (int y = 0; y < side; y++)
                    Marshal.Copy(box.DataPointer + y * box.RowPitch, result, y * side * 4, side * 4);

                immediate.UnmapSubresource(copy, 0);
                return result;
            }
        }

        // Render thread only, before geometry is recorded. Call only once the existing
        // simulation has stopped displaying this set. Keep the other set, the weather's
        // accumulated wetness, and the shared drawing state intact. Pauses do not count.
        internal static void RestMain(float seconds) => RestMaps(_main, seconds);
        internal static void RestVisor(float seconds) => RestMaps(_visor, seconds);

        private static void RestMaps(Set set, float seconds)
        {
            if (set?.Maps == null || seconds <= 0f) return;
            set.IdleSeconds += seconds;
            if (set.IdleSeconds < 120f) return;

            long size = 0;
            foreach (Sheet sheet in set.Sheets)
                size += sheet.Bytes;
            ReleaseMaps(set);
            if (PerfTrace.On) PerfTrace.Put("water_freed", set.Name, size);
        }

        private static void ReleaseMaps(Set set)
        {
            if (set == null) return;
            set.IdleSeconds = 0;
            foreach (Sheet sheet in set.Sheets)
                sheet.Release();
        }

        public static void Release()
        {
            ReleaseMaps(_main);
            ReleaseMaps(_visor);
            if (_set != _main && _set != _visor) ReleaseMaps(_set);
            Dispose(ref _sampler);
            for (int i = 0; i < Flats.Length; i++)
                Dispose(ref Flats[i]);
            for (int i = 0; i < Streams.Length; i++)
                Dispose(ref Streams[i]);
            Array.Clear(_sentStamps.Pieces, 0, _sentStamps.Pieces.Length);
            Array.Clear(_sentInstances.Pieces, 0, _sentInstances.Pieces.Length);
            Dispose(ref _vsFlat);
            Dispose(ref _vsDrop);
            Dispose(ref _vsSit);
            Dispose(ref _sitLayout);
            Dispose(ref _psMoving);
            Dispose(ref _psSitting);
            Dispose(ref _psRub);
            Dispose(ref _psFlat);
            Dispose(ref _vsAll);
            Dispose(ref _psCarry);
            Dispose(ref _vsDropSmall);
            Dispose(ref _psMovingSmall);
            Dispose(ref _psRubSmall);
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
            _main = null;
            _visor = null;
            _set = null;
            _planned = false;
            _keyAsked = -1;
            _begins = _ends = 0f;
            _instances = null;
            _stampList = null;
            Array.Clear(Steps, 0, Steps.Length);
            MapStep.ReleaseScratch();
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
