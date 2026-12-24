using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The planet's map of far cloud, the part that runs on the processor (near-far-plan.md, the map builder's M0;
    /// near-far-1-map.md sections 2 and 5). It owns no graphics and knows nothing of the other parts of the new drawing:
    /// CloudDrawMap hands it a view of the frame and turns what it gives into the map's buffers.
    ///
    /// The ball round the planet (radius Rp = low ground + a fifth of the weather's depth) is a cube blown up to a ball with
    /// even angles. Each face is a tree of square leaves of 64 x 64 places that never move: a place is the same spot of the
    /// planet for ever. Lines that meet the ball too flat, pass its rim or look up from under it go to a second cube, one of
    /// directions fixed in the world, at one level. Each frame this class
    ///   1. walks down the trees to the leaves the window needs (each as fine as the screen asks, kept until 10 % past the
    ///      mark either way so that nothing flips to and fro), and the net three levels coarser over all the visible side;
    ///   2. says for each such leaf which photograph it is drawn with (its own, its four children's, or an ancestor's);
    ///   3. reckons how wrong each would be in pixels if it were left as it is, sorts them, and takes from the top as many
    ///      as the work it is given pays for (40 at the most): those are photographed this frame;
    ///   4. writes a record for each leaf in view and each photograph, worked out in doubles and handed over relative to
    ///      the camera, so that the card's single floats only ever hold small numbers.
    /// Nothing is chosen by chance and nothing by frame time: the list is sorted, equals by age and then by number.
    /// The geometry of a node of the trees is worked out once and kept (it never changes); what changes from frame to
    /// frame is only where the camera is, so a frame costs one walk down the trees and a few sums a leaf.
    ///
    /// Used from the render thread only.
    /// </summary>
    internal sealed class MapPlan
    {
        public const int Side = 64;                 // places across a leaf
        public const int Edge = 4;                  // places of edge round a leaf in its tile
        public const int Tile = 72;                 // Side + 2 Edge
        public const int TilesAcross = 64, TilesDown = 32, Tiles = TilesAcross * TilesDown;    // the store, 4,608 x 2,304
        public const int MostShots = 40;            // photographs a frame at the most (MapShots)
        public const int MostLeaves = 1400;
        public const int MostMade = 40000;          // new places of the trees made in one frame at the most: past it, or past MostWalkMs, the walk stops and draws with what it has
        public const double MostWalkMs = 30;        // (18 Dec: a walk ran away for 28 s, making nodes without end, and the game stood waiting on it)         // leaves in view at the most (MapLeaves)
        public const int PlacesInTile = Tile * Tile;    // 5,184 rays a photograph
        public const double Wanted = 0.35;          // a leaf less wrong than this many pixels is left alone
        public const double NetWanted = 8 * Wanted; // and a leaf of the net, three levels coarser
        public const double ComeIn = 0.12;          // seconds over which a new photograph is laid over the old one
        public const double RipeIn = 0.25;          // seconds over which a leaf that has just been photographed passes from the near rays to the map
        public const double MostSlide = 6;          // places a photograph's content may have slid before it no longer counts

        // The six faces of the cube: along (X), across (Y) and out of it (Z).
        private static readonly Vector3D[] FX = { new Vector3D(0, 1, 0), new Vector3D(0, 0, 1), new Vector3D(0, 0, 1), new Vector3D(1, 0, 0), new Vector3D(1, 0, 0), new Vector3D(0, 1, 0) };
        private static readonly Vector3D[] FY = { new Vector3D(0, 0, 1), new Vector3D(0, 1, 0), new Vector3D(1, 0, 0), new Vector3D(0, 0, 1), new Vector3D(0, 1, 0), new Vector3D(1, 0, 0) };
        private static readonly Vector3D[] FZ = { new Vector3D(1, 0, 0), new Vector3D(-1, 0, 0), new Vector3D(0, 1, 0), new Vector3D(0, -1, 0), new Vector3D(0, 0, 1), new Vector3D(0, 0, -1) };

        /// <summary>What the plan is told of the frame. Lengths in metres from the planet's middle, in doubles.</summary>
        public struct View
        {
            public Vector3D Camera;                 // the camera from the planet's middle
            public Vector3D Ahead, Right, Upward;   // the camera's axes in the world (unit)
            public Vector3D Sun;                    // towards the sun (unit)
            public double TanX, TanY;               // tangent of half the field of view across and down
            public int Width, Height;               // the window, pixels
            public double Low, Depth;               // the low ground's radius and the weather's depth, metres
            public double Time;                     // seconds of the drawing's own clock (Sky.TestPace offline): never the wall clock
            public double Rate;                     // weather seconds per second of drawing
            public double? WeatherTime;             // clock used to position the domes (offline geometry tests use Time)
            public bool Jumped;                     // camera cut or long interruption
            public Vector3D CameraWind;            // wind already subtracted from Moving
            public ConditionsView Air;              // borrowed only for the plan, never held by a tile
            public double Hidden;                   // share of the near rays' first rays that hid everything, three frames late
            public double Fine;                     // width of a place in pixels wanted; 0: the plan's own (1.4)
            public Func<Vector3D, double> Tops;     // how far the highest cloud over a place stands off the ball (m); null: a quarter of the depth
            public Func<Vector3D, double> S3;       // (checks) where the map begins along a line, instead of the plan's own cut; null: the plan's own
            public Vector3D Moving;                 // the camera's velocity less the wind of the weather in the middle of the view (m/s): Vrel
            public double Slide;                    // drawSlide: 1 = the change where a piece slides a pixel on the ball (0.25 to 4); 0 taken as 1
            public double Fixed;                    // drawFixed in metres (0: by itself)
            public float FlatFrom;                  // start of the whole-cell fade baked into each photograph, metres
            public int LitBy;                       // a number for the settings the light in cloud goes by, which is in each photograph too (CloudDraw.LitBy)
            public bool Cut;                        // the cut is in force (the near rays draw what is nearer than S3); false: the map draws all
        }

        /// <summary>
        /// One leaf in view as the card gets it (MapLeaves, t72; 160 bytes). The first part says which pixels are the leaf's
        /// (its face, level, x and y decide it, nothing else); the rest is of the photograph it is drawn with, which may be
        /// its own, a child's (then the record is the child) or an ancestor's.
        /// </summary>
        [StructLayout(LayoutKind.Sequential, Size = 160)]
        public struct MapLeaf
        {
            public Vector3 P0; public uint What;            // photograph's middle on the ball from the camera now (directions: the direction); face | level << 4 | 1 << 10 for directions (the leaf's)
            public float A0, B0, Scale, G;                  // photograph's: tangents of its middle, 64 x 2^L x 2/pi, width of a place (m; directions: radians)
            public uint X, Y; public float LayX, LayY;      // the leaf's x, y on its level; the photograph's lay (places)
            public Vector3 From; public float Weight;       // the camera now less the photograph's camera (m); weight (coming in, 0 to 1)
            public Vector3 Blown; public uint TileAt;       // wind since the photograph (m); its tile in the store, 0 .. 2,047
            public uint ShotLevel; public float Age; public uint Cut01, Cut23;  // photograph's level; its age (s); 1/S3 and 1/S1 at its four corners, halves (1000/m)
            public uint Cut45, Cut67; public float Ripe, Kind;                // ripe = 1 for a photograph of its own, a child's or an ancestor's, 0 for none; Kind: 0 own, 1 children, 2 ancestor
            public Vector3 LeafP0; public float LeafScale;  // the leaf's own middle from the camera now and its scale (for the net of quads)
            public float LeafA0, LeafB0, Rp, Fine;          // the leaf's own tangents; the ball's radius; width of a place wanted, pixels
            public Vector3 Wind; public float Spare2;       // the photograph's wind (m/s)
        }

        /// <summary>A photograph asked for this frame.</summary>
        public struct ShotAsk
        {
            public long Key;            // the leaf
            public int Slot;            // 0 .. 39, its place in MapShots
            public MapLeaf Record;      // the photograph's record, from the camera now (the same as a leaf in view of its own)
            public double Work;         // what it is reckoned to cost
            public double Wrong;        // how wrong the leaf was, pixels
        }

        // A node of a tree, worked out once (it never changes).
        private sealed class Node
        {
            public long Key;
            public Node Parent;
            public Node[] Kids;                 // made as they are first walked to
            public Shot Shot;                   // its own photograph in the store, if it has one
            public Vector3D N;                  // its middle's direction from the planet's middle
            public Vector3D C0, C1, C2, C3;     // its corners' directions
            public double Half;                 // the largest chord from its middle to a corner, on the unit ball
            public double A0, B0, Scale;        // tangents of its middle in the face's axes, 64 x 2^L x 2/pi
            public double PlaceAngle;           // (pi/2) / (64 x 2^L): a place, in radians of the face's angles
            public double Angle, CosAngle, SinAngle;    // the angle from its middle to its furthest corner
            public double RipeFrom = double.NaN;        // since when the map has had something ripe to draw this leaf with (the drawing's clock; NaN: it has not)
            public long RipeSeen;                       // the last frame it was in view
            public long Wanted;                         // the last frame it was put in the list
            public Node[] Round;                        // (directions) the eight leaves round it on its level, found when first asked for (RoundOf)
            public long DrawnFrame; public int DrawnAt; // (under full rate) the last frame it was drawn in, and its record then
            public long RoundFrame;                     // the frame RoundNearest was worked out in
            public double RoundNearest;                 // the nearest cloud that may stand in the leaves round it, 1/m (NearestRound)
            public long NearOnly;                       // (directions) the last frame the walk found all of its cloud nearer than the map begins: the near rays have it
        }

        // A photograph kept in the store.
        private sealed class Shot
        {
            public long Key;
            public Node Node;
            public int TileAt;
            public double Taken;                // when (the drawing's clock, for cross-fades)
            public double Weather;              // same instant on the weather clock, for displacement
            public float FlatFrom;
            public int LitBy;
            public Vector3D Ck;                 // the camera then, from the planet's middle
            public Vector3D Wind;               // its own wind, m/s
            public Vector3D Sun;                // the sun then
            public double WentX, WentY;         // how far the lattice has ridden with the wind, places
            public float LayX, LayY;
            public long Seen;                   // the last frame it was drawn
            public long Born;                   // the frame it was taken in
            public double G, WindSpeed;         // width of its places (m; directions: radians x the reach), its wind's speed
            public long SunFrame;               // the frame the sun's angle since was worked out for
            public double SunDegrees;
            public Shot Was;                    // the photograph it replaces, while the new one comes in
            public double Interval;             // the time since the photograph before it of the same leaf (s; 0: none)
            public Vector3D[] Ends = new Vector3D[8];   // S3 and S1 at its four corners as PLACES (from the planet's middle): they ride with the photograph
            // What the card found in it (Told, some frames after it was taken; directions only): how near the nearest cloud it holds stands and how far the furthest goes,
            // both as 1/m from its camera, by the map's own share of them. NaN: not said yet. 0 and 0: it holds no cloud. Until the card has told (Untold), a photograph
            // that replaces another goes by what that one held: it is of the same directions, a moment later.
            public double Nearest = double.NaN, Furthest;
            public bool Untold = true;
        }

        private readonly Dictionary<long, Node> _nodes = new Dictionary<long, Node>();
        private readonly Dictionary<long, Shot> _shots = new Dictionary<long, Shot>();
        private readonly Stack<int> _free = new Stack<int>();
        private HashSet<long> _split = new HashSet<long>(), _splitWas = new HashSet<long>();
        private readonly List<Want> _want = new List<Want>();
        private readonly List<Cand> _cands = new List<Cand>();
        private long[] _sortKeys = new long[4096];
        private long _frame;
        private bool _again;                            // the window is walked a second time, wider: what is in the list already is passed over
        private Vector3D _lastAhead;
        private double _lastTime = double.NaN;
        private double _weather, _sunTime = double.NaN, _liveUntil = double.NegativeInfinity;
        private Vector3D _sunStart;
        public bool Live { get; private set; }

        // This frame.
        private View _v;
        private double _rp, _top, _r, _over, _w, _fine, _tx, _ty, _wtx, _wty, _horizonAngle, _cosHorizon, _sinHorizon;
        private Vector3D _up;
        private int _dirLevel = -1, _netLevel;
        private double _nearOnlyUp;

        /// <summary>The leaves in view this frame, records ready for MapLeaves (Count of them).</summary>
        public readonly MapLeaf[] Leaves = new MapLeaf[MostLeaves];
        public int Count;
        /// <summary>The photographs asked for this frame (ShotCount of them).</summary>
        public readonly ShotAsk[] Shots = new ShotAsk[MostShots];
        public int ShotCount;
        /// <summary>Work the map asked for (every leaf over a third of a pixel wrong) and the work it took, in rays + looks / 55.</summary>
        public double Asked, Took;
        /// <summary>Share of the leaves in view that have no photograph or only one two levels up or more.</summary>
        public double Empty;
        /// <summary>The work of the photographs asked for that are clearly wrong (over twice Wanted, or for a leaf with nothing): what must not be kept waiting (CloudDraw.Govern).</summary>
        public double Urgent;

        /// <summary>How many times as long a photograph may stay before it is taken again ("Cloud refresh" of the PERFORMANCE page, PerfPage.CloudRefresh; 1: as ever). A leaf with no photograph of its own is asked for as ever.</summary>
        public double Longer = 1;
        /// <summary>Nodes walked this frame, the level of the directions and of the net (for the menu line and the checks).</summary>
        public int Walked, DirectionLevel, NetLevel, BallLeaves, DirectionLeaves, NetLeaves;
        public double Rp => _rp;
        // Record the times every frame. Only the slow-plan log and offline checks need the text.
        private long _walkTicks, _chooseTicks, _recordsTicks, _judgeTicks, _sortTicks, _takeTicks;
        private int _candidateCount;
        public string Phases => _frame == 0 ? "" : string.Format(CultureInfo.InvariantCulture,
            "walk {0:0.000}, choose {1:0.000}, records {2:0.000} ms",
            _walkTicks * 1000.0 / Stopwatch.Frequency, _chooseTicks * 1000.0 / Stopwatch.Frequency, _recordsTicks * 1000.0 / Stopwatch.Frequency) + ChooseSplit;

        private struct Want { public long Key; public Node Node; public bool Dirs, Net; public double Share, Dist, C; public Shot Own; public double Good; }
        private struct Cand { public long Key; public Node Node; public bool Dirs; public double Wrong, Order, Dist, Age; }

        public MapPlan()
        {
            for (int n = Tiles - 1; n >= 0; n--) _free.Push(n);
        }

        // ---------------------------------------------------------------- keys and geometry

        /// <summary>A leaf's key: kind (1 = directions), face, level and place on its level.</summary>
        public static long KeyOf(bool dirs, int face, int level, int x, int y) => (dirs ? 1L << 62 : 0) | (long)face << 58 | (long)level << 52 | (long)x << 26 | (long)y;
        private static bool DirsOf(long key) => (key >> 62 & 1) != 0;
        private static int FaceOf(long key) => (int)(key >> 58 & 15);
        private static int LevelOf(long key) => (int)(key >> 52 & 63);
        private static int XOf(long key) => (int)(key >> 26 & 0x3FFFFFF);
        private static int YOf(long key) => (int)(key & 0x3FFFFFF);
        private static long ParentOf(long key) => KeyOf(DirsOf(key), FaceOf(key), LevelOf(key) - 1, XOf(key) >> 1, YOf(key) >> 1);
        private static long ChildOf(long key, int k) => KeyOf(DirsOf(key), FaceOf(key), LevelOf(key) + 1, XOf(key) * 2 + (k & 1), YOf(key) * 2 + (k >> 1));

        /// <summary>The direction of a point of a face given in leaves of a level (x, y may be fractions).</summary>
        public static Vector3D Way(int f, int level, double x, double y)
        {
            double a = Math.Tan((x / (1 << level) * 2 - 1) * Math.PI / 4), b = Math.Tan((y / (1 << level) * 2 - 1) * Math.PI / 4);
            return Vector3D.Normalize(FX[f] * a + FY[f] * b + FZ[f]);
        }

        /// <summary>Which face and which leaf of a level a direction lies in (the same sum as the shaders' Mine, in doubles).</summary>
        public static void LeafOf(Vector3D n, int level, out int face, out int x, out int y)
        {
            double ax = Math.Abs(n.X), ay = Math.Abs(n.Y), az = Math.Abs(n.Z);
            face = ax >= ay && ax >= az ? (n.X >= 0 ? 0 : 1) : ay >= az ? (n.Y >= 0 ? 2 : 3) : (n.Z >= 0 ? 4 : 5);
            double z = Vector3D.Dot(n, FZ[face]), side = 1 << level;
            double a = Math.Atan(Vector3D.Dot(n, FX[face]) / z) * 4 / Math.PI, b = Math.Atan(Vector3D.Dot(n, FY[face]) / z) * 4 / Math.PI;
            x = Math.Min((int)(Math.Max(0, Math.Min(1, a * 0.5 + 0.5)) * side), (int)side - 1);
            y = Math.Min((int)(Math.Max(0, Math.Min(1, b * 0.5 + 0.5)) * side), (int)side - 1);
        }

        private int _madeNow; private bool _cut; private long _cutAt; public int Cuts;

        // Guard every root and every child BEFORE NodeOf/Kid. A full request list is a
        // normal end to the walk. Check elapsed time in batches even on all-cache hits
        // and on branches that never reach a usable leaf.
        private bool CanVisit()
        {
            if (_cut || _want.Count >= MostLeaves) return false;
            return (_madeNow < MostMade && (Walked & 31) != 0) || !Cut();
        }

        private bool Cut()
        {
            if (!_cut && (_madeNow >= MostMade || Stopwatch.GetTimestamp() >= _cutAt))
            {
                _cut = true; Cuts++;
                if (PerfTrace.On) PerfTrace.Put("cut", "created,visited,wanted", _madeNow, Walked, _want.Count);
            }
            return _cut;
        }

        private Node NodeOf(long key)
        {
            Node node;
            if (_nodes.TryGetValue(key, out node)) return node;
            _madeNow++;
            if (_madeNow == MostMade && PerfTrace.On)
                PerfTrace.Put("node_limit", "visited,wanted,cut,level", Walked, _want.Count, _cut ? 1 : 0, LevelOf(key));
            int f = FaceOf(key), level = LevelOf(key), x = XOf(key), y = YOf(key);
            node = new Node
            {
                Key = key,
                Shot = _shots.TryGetValue(key, out Shot kept) ? kept : null,
                N = Way(f, level, x + 0.5, y + 0.5),
                C0 = Way(f, level, x, y), C1 = Way(f, level, x + 1, y), C2 = Way(f, level, x, y + 1), C3 = Way(f, level, x + 1, y + 1),
                Scale = Side * (double)(1 << level) * 2 / Math.PI,
                PlaceAngle = Math.PI / 2 / (Side * (double)(1 << level)),
            };
            double z = Vector3D.Dot(node.N, FZ[f]);
            node.A0 = Vector3D.Dot(node.N, FX[f]) / z;
            node.B0 = Vector3D.Dot(node.N, FY[f]) / z;
            node.Half = Math.Max(Math.Max((node.C0 - node.N).Length(), (node.C1 - node.N).Length()), Math.Max((node.C2 - node.N).Length(), (node.C3 - node.N).Length()));
            node.Angle = 2 * Math.Asin(Math.Min(1, node.Half / 2));
            node.CosAngle = Math.Cos(node.Angle);
            node.SinAngle = Math.Sin(node.Angle);
            _nodes[key] = node;
            return node;
        }

        private Node Kid(Node n, int k)
        {
            if (n.Kids == null) n.Kids = new Node[4];
            Node kid = n.Kids[k];
            if (kid == null) { kid = n.Kids[k] = NodeOf(ChildOf(n.Key, k)); kid.Parent = n; }
            return kid;
        }

        // ---------------------------------------------------------------- the sums of 2.3 (doubles; the shaders do the same in floats)

        /// <summary>Place to point: q from p0 (both from the same origin), on a ball of radius r (1 for directions).</summary>
        public static Vector3D PointOf(int face, double a0, double b0, double scale, Vector3D p0, double r, double px, double py)
        {
            Vector3D X = FX[face], Y = FY[face], Z = FZ[face];
            double ta = Math.Tan((px - 32) / scale), tb = Math.Tan((py - 32) / scale);
            ta = ta * (1 + a0 * a0) / (1 - a0 * ta);
            tb = tb * (1 + b0 * b0) / (1 - b0 * tb);
            Vector3D D = X * ta + Y * tb, m = X * a0 + Y * b0 + Z;
            double lm2 = m.LengthSquared(), lm = Math.Sqrt(lm2), k = 2 * Vector3D.Dot(m, D) + D.LengthSquared(), ls = Math.Sqrt(lm2 + k);
            return p0 + (D / ls - m * (k / (lm * ls * (ls + lm)))) * r;
        }

        /// <summary>And back: the place of a point q.</summary>
        public static void PlaceOf(int face, double a0, double b0, double scale, Vector3D p0, double r, Vector3D q, out double px, out double py)
        {
            Vector3D X = FX[face], Y = FY[face], Z = FZ[face], e = (q - p0) / r;
            double ex = Vector3D.Dot(e, X), ey = Vector3D.Dot(e, Y), ez = Vector3D.Dot(e, Z), z0 = 1 / Math.Sqrt(1 + a0 * a0 + b0 * b0), x0 = a0 * z0, y0 = b0 * z0;
            px = 32 + scale * Math.Atan2(ex * z0 - x0 * ez, z0 * (z0 + ez) + x0 * (x0 + ex));
            py = 32 + scale * Math.Atan2(ey * z0 - y0 * ez, z0 * (z0 + ez) + y0 * (y0 + ey));
        }

        /// <summary>The same two sums in single floats, step for step as CloudDrawMap.hlsl does them (for the checks).</summary>
        public static Vector3 PointOfF(int face, float a0, float b0, float scale, Vector3 p0, float r, float px, float py)
        {
            Vector3 X = (Vector3)FX[face], Y = (Vector3)FY[face], Z = (Vector3)FZ[face];
            float ta = (float)Math.Tan((px - 32f) / scale), tb = (float)Math.Tan((py - 32f) / scale);
            ta = ta * (1f + a0 * a0) / (1f - a0 * ta);
            tb = tb * (1f + b0 * b0) / (1f - b0 * tb);
            Vector3 D = X * ta + Y * tb, m = X * a0 + Y * b0 + Z;
            float lm2 = Vector3.Dot(m, m), lm = (float)Math.Sqrt(lm2), k = 2f * Vector3.Dot(m, D) + Vector3.Dot(D, D), ls = (float)Math.Sqrt(lm2 + k);
            return p0 + (D / ls - m * (k / (lm * ls * (ls + lm)))) * r;
        }

        public static Vector2 PlaceOfF(int face, float a0, float b0, float scale, Vector3 p0, float r, Vector3 q)
        {
            Vector3 X = (Vector3)FX[face], Y = (Vector3)FY[face], Z = (Vector3)FZ[face], e = (q - p0) / r;
            float ex = Vector3.Dot(e, X), ey = Vector3.Dot(e, Y), ez = Vector3.Dot(e, Z), z0 = 1f / (float)Math.Sqrt(1f + a0 * a0 + b0 * b0), x0 = a0 * z0, y0 = b0 * z0;
            return new Vector2(32f + scale * (float)Math.Atan2(ex * z0 - x0 * ez, z0 * (z0 + ez) + x0 * (x0 + ex)),
                               32f + scale * (float)Math.Atan2(ey * z0 - y0 * ez, z0 * (z0 + ez) + y0 * (y0 + ey)));
        }

        // ---------------------------------------------------------------- who draws a piece: S1 and S3 (near-far-plan.md 2.2)

        /// <summary>
        /// Where along a line from the camera the map's share begins (S3) and where it is whole (S1), metres, in doubles: the
        /// plan's own copy of the contract's Ends (CloudDraw.hlsl / CloudDraw.Contract.cs), to be compared with it by
        /// cloud-draw-check. `camera` from the planet's middle, `d` unit, `rb` the ball, `w` the angle of a pixel, `moving` Vrel,
        /// `pace` T, `rate` the weather clock's, `slide` drawSlide, `fixedAt` drawFixed (m, 0: by itself).
        /// </summary>
        public static void Ends(Vector3D camera, Vector3D d, double rb, double w, Vector3D moving, double pace, double rate, double slide, double fixedAt, out double s3, out double s1)
        {
            if (fixedAt > 0) { s1 = fixedAt; s3 = fixedAt / 3; return; }
            Vector3D went = moving * pace;
            Vector3D cross = went - d * Vector3D.Dot(went, d);
            double side = Math.Sqrt(cross.LengthSquared() + 0.09 * went.LengthSquared());
            double h = camera.Length() - rb, q = h * (2 * rb + h), b = Vector3D.Dot(camera, d), o = 0, P = double.PositiveInfinity;
            if (h > 0 && b < 0 && b * b >= q)
            {
                double root = Math.Sqrt(b * b - q), sinE = root / rb;
                P = q / (root - b);
                double u = Math.Max(0, Math.Min(1, (sinE - 0.15) / 0.07));
                o = u * u * (3 - 2 * u);
            }
            double k = (2 - o) * (slide > 0 ? slide : 1), grow = 3 * pace * Math.Max(1, rate);
            double near = o > 0 ? side * o / P : 0;
            s1 = (side + grow) / (k * w + near);
            s3 = (side + grow) / (3 * k * w + near);
            if (o > 0) { s1 += (Math.Min(s1, P) - s1) * o; s3 += (Math.Min(s3, P) - s3) * o; }
        }

        private void EndsAt(Vector3D d, out double s3, out double s1)
        {
            if (!_v.Cut) { s3 = s1 = 0; return; }
            Ends(_v.Camera, d, _rp, _w, _v.Moving, Pace, _v.Rate, _v.Slide, _v.Fixed, out s3, out s1);
        }

        /// <summary>T (mapPace): the time between two photographs of a leaf in view, twice the middle age of what is drawn; 0.25 to 1 s, moving by four tenths a second up and one down at most; 0.5 at first.</summary>
        public double Pace = 0.5;
        private readonly List<double> _intervals = new List<double>();

        // ---------------------------------------------------------------- the frame

        /// <summary>
        /// Plans one frame: the leaves in view, their records, and the photographs to take within `work` (rays + looks / 55).
        /// </summary>
        public void Plan(in View v, double work)
        {
            long t0 = Stopwatch.GetTimestamp();
            Diag.Draw.At("MapPlan.Plan: walk");
            // Tile RGB already includes the sun. During a time jump, let the existing
            // adaptive rays cover the whole view until new tiles can agree again.
            // This spends no rays rebuilding an atlas that will be stale next frame.
            double weather = v.WeatherTime ?? v.Time;
            bool clockCut = !double.IsNaN(_lastTime) &&
                (weather < _weather || weather - _weather > Math.Max(1.0, 10.0 * (v.Time - _lastTime) + 0.25));
            _weather = weather;
            if (TimeChanging(v, clockCut))
            {
                if (_shots.Count > 0) ForgetShots(false);
                Live = true;
                _lastTime = v.Time;
                Followed = 0;
                Count = ShotCount = BallLeaves = DirectionLeaves = NetLeaves = Walked = 0;
                Asked = Took = Urgent = 0;
                Empty = 1;
                return;
            }
            if (Live)
            {
                _liveUntil = v.Time; // also starts the blend back from live rays
                _lastTime = double.NaN;
            }
            Live = false;
            double rp = v.Low + 0.2 * v.Depth;
            if (_nodes.Count > 300000) Forget();
            else if (_rp != rp && _shots.Count > 0) ForgetShots(true);
            _frame++;
            _madeNow = 0; _cut = false; _cutAt = t0 + (long)(Stopwatch.Frequency * MostWalkMs / 1000);
            _v = v;
            _rp = rp;
            _top = v.Low + v.Depth;
            _r = v.Camera.Length();
            _over = _r - _rp;
            _w = 2 * v.TanY / Math.Max(1, v.Height);
            _fine = v.Fine > 0 ? v.Fine : _fineAuto;
            _tx = v.TanX;
            _ty = v.TanY;
            // The window widened on the side the camera turns to by its turning in 0.2 s, at least 2 degrees all round.
            double dt = double.IsNaN(_lastTime) ? 0 : Math.Max(1e-3, v.Time - _lastTime), turn = 0;
            if (!double.IsNaN(_lastTime) && _lastAhead.LengthSquared() > 0.5) turn = Math.Acos(Math.Max(-1, Math.Min(1, Vector3D.Dot(_lastAhead, v.Ahead)))) / dt;
            double widen = Math.Max(2 * Math.PI / 180, Math.Min(0.5, turn * 0.2));
            _lastAhead = v.Ahead;
            _lastTime = v.Time;
            // Beyond this angle from the point under the camera no cloud can be seen over the rim.
            _horizonAngle = (_r > _rp ? Math.Acos(_rp / _r) : 0) + Math.Acos(Math.Min(1, _rp / _top));
            _cosHorizon = Math.Cos(_horizonAngle);
            _sinHorizon = Math.Sin(_horizonAngle);
            _up = _v.Camera / _r;

            var swap = _splitWas; _splitWas = _split; _split = swap;
            Walked = 0;
            int lowest = 99, ballVisits = 0, directionEnd = 0;
            // The directions: one level, the coarsest whose places are no wider than 0.8 of `fine`, so a pixel while there is time for it, and two where the camera flies faster than
            // the photographs can follow. (It was always the one for a pixel: looking along a deck or up from under one nearly all of the map is directions, a thousand leaves of them at
            // six a frame, and `fine` did nothing for them. The map never caught up, loose ends 105.) A tenth to and fro, so that it does not flip.
            double asked = Math.Log(Math.PI / 2 / Side / (_w * 0.8 * _fine), 2);
            int level = Math.Max(0, Math.Min(12, (int)Math.Ceiling(asked - 1e-9)));
            if (_dirLevel < 0 || Math.Abs(level - _dirLevel) > 1 || Math.Ceiling(asked - 0.14) > _dirLevel || Math.Ceiling(asked + 0.14) < _dirLevel) _dirLevel = level;
            DirectionLevel = _dirLevel;
            _nearOnlyUp = NearOnlyUp();
            // The list holds MostLeaves. A window widened for a quick turn can ask for more, and what was walked last was then left out, whether it stood in view or beside it: at 118 pictures
            // a second and sixty steps of the camera, half of what is in view was missing in every second picture of a turn. So the window with its two degrees is walked first, and what the turn
            // adds round it only then, as far as there is room.
            _split.Clear();
            _want.Clear();
            BallLeaves = DirectionLeaves = 0;
            const double Rim = 2 * Math.PI / 180;
            for (int go = 0; go < (widen > Rim ? 2 : 1); go++)
            {
                _again = go > 0;
                double by = go == 0 ? Rim : widen;
                _wtx = Math.Tan(Math.Min(1.5, Math.Atan(_tx) + by));
                _wty = Math.Tan(Math.Min(1.5, Math.Atan(_ty) + by));
                int walked = Walked, wanted = _want.Count;
                if (_over > 0)
                    for (int f = 0; f < 6 && CanVisit(); f++) Ball(NodeOf(KeyOf(false, f, 0, 0, 0)), ref lowest);
                ballVisits += Walked - walked;
                BallLeaves += _want.Count - wanted;
                wanted = _want.Count;
                for (int f = 0; f < 6 && CanVisit(); f++) Directions(NodeOf(KeyOf(true, f, 0, 0, 0)));
                DirectionLeaves += _want.Count - wanted;
            }

            directionEnd = Walked;
            // The net: three levels coarser than the coarsest wanted, over the whole visible side, also behind the camera.
            int before = _want.Count;
            // Without visible leaves the renderer skips the entire map pass.
            // Never reserve an atlas slot for pixels it will not write.
            if (before > 0 && _over > 0)
            {
                _netLevel = Math.Max(0, (lowest == 99 ? 3 : lowest) - 3);
                // A few metres over the shell the visible tiles can be tiny. Extending that
                // resolution behind the camera would spend the entire reserve on one patch.
                // A cap covers (1 - cos(angle))/2 of 6 * 4^level cube tiles on average.
                // Allow a third more for projection and rim overlap. CanVisit still enforces
                // the actual limit. Only background requests change, after both visible walks.
                int room = MostLeaves - before;
                while (_netLevel > 0 && 4.0 * (1.0 - _cosHorizon) * (1L << (2 * _netLevel)) > room)
                    _netLevel--;
                for (int f = 0; f < 6 && CanVisit(); f++) Net(NodeOf(KeyOf(false, f, 0, 0, 0)));
            }
            else _netLevel = Math.Max(0, _dirLevel - 3);
            int netEnd = Walked;
            int dirNet = Math.Max(0, _dirLevel - 3);
            for (int f = 0; before > 0 && f < 6 && CanVisit(); f++) NetDirections(NodeOf(KeyOf(true, f, 0, 0, 0)), dirNet);
            NetLevel = _netLevel;
            NetLeaves = _want.Count - before;

            long t1 = Stopwatch.GetTimestamp();
            Diag.Draw.At("MapPlan.Plan: choose");
            Choose(work);
            _v.Air = null;
            Steer(dt, work);
            long t2 = Stopwatch.GetTimestamp();
            Diag.Draw.At("MapPlan.Plan: records");
            Lay();
            if (Longer > 1) Besides();
            double back = 0;
            int counted = 0;
            for (int k = 0; k < Count; k++)
                if (Leaves[k].Weight > 0 || Leaves[k].Kind == 3) { back += 1 - Leaves[k].Ripe; counted++; }
            GivenBack = counted > 0 ? back / counted : 0;
            long t3 = Stopwatch.GetTimestamp();
            Diag.Draw.At("MapPlan.Plan", true);
            _walkTicks = t1 - t0;
            _chooseTicks = t2 - t1;
            _recordsTicks = t3 - t2;
            if (PerfTrace.On)
            {
                PerfTrace.Put("visits", "ball,directions,net,net_directions,over_m,lowest", ballVisits,
                    directionEnd - ballVisits, netEnd - directionEnd, Walked - netEnd, _over, lowest == 99 ? -1 : lowest);
                PerfTrace.Put("planner", "walk_ms,choose_ms,records_ms,created,visited,kept",
                    PerfTrace.Ms(t1 - t0), PerfTrace.Ms(t2 - t1), PerfTrace.Ms(t3 - t2), _madeNow, Walked, _nodes.Count);
                PerfTrace.Put("tiles", "ball,directions,net,shots,empty,cut", BallLeaves, DirectionLeaves, NetLeaves,
                    ShotCount, Empty, _cut ? 1 : 0);
                PerfTrace.Put("levels", "directions,net,detail,pace,stored,work", DirectionLevel, NetLevel, FineNow, Pace, Stored, work);
                PerfTrace.Put("map_asks", "candidates,told_of,asked_work,took_work,given_back,fine_most", _candidateCount, Known, Asked, Took, GivenBack, _fineMost);
            }
            SayIfLong(t0, t3);
        }

        // A plan over 50 ms (it is on the drawing thread, every frame): written to the log with how big the trees are, at most once a minute.
        // (On 17 December the freeze caught the drawing thread here, 15 levels down the net's walk.)
        private static long _saidLong;

        private void SayIfLong(long t0, long t3)
        {
            double ms = (t3 - t0) * 1000.0 / Stopwatch.Frequency;
            if (ms <= 50.0 || (_saidLong != 0 && t3 - _saidLong < 60 * Stopwatch.Frequency))
                return;
            _saidLong = t3;
            Plugin.Log(string.Format(CultureInfo.InvariantCulture, "Cloud map plan took {0:0.0} ms on the drawing thread: {1} nodes kept, {2} walked this frame, {3} leaves wanted (ball {4}, directions {5}, net {6}), {7} photographs kept, levels: directions {8}, net {9}. {10}",
                ms, _nodes.Count, Walked, _want.Count, BallLeaves, DirectionLeaves, NetLeaves, _shots.Count, DirectionLevel, NetLevel, Phases));
        }

        // T and `fine` follow what the photographs do, slowly: T by the middle age of the photographs of the leaves in view,
        // `fine` (when not given) the smallest between 0.35 and 2.8 (5.6 in flight too fast for the map: _fineMost) with which no more than 900 leaves are in view and the work
        // takes every photograph that is asked for within a third of a second. It begins at 2.8, so an empty store is filled in a few
        // tenths of a second and grows finer from there, and goes back towards it where the camera flies too fast for the work there is.
        private void Steer(double dt, double work)
        {
            if (dt <= 0) return;
            _intervals.Clear();
            for (int i = 0; i < _want.Count; i++)
            {
                // (By how old what is drawn is, and not by the time between the last two photographs of a leaf: those that are taken again and again for being near said a quarter of a second while
                // most of the picture was two seconds old, and the change came so near that old photographs were drawn where they had long slid.)
                Want w = _want[i];
                if (w.Net) continue;
                Node n = w.Node;
                for (int up = 0; up < 2 && n != null; up++, n = n.Parent)
                    if (n.Shot != null) { _intervals.Add(2 * (_v.Time - n.Shot.Taken)); break; }
            }
            double step = 0.1 * dt;
            if (_intervals.Count >= 8)
            {
                _intervals.Sort();
                // (Under full rate by what the age would be at full: the map begins where it always did, for its photographs bear the longer slide (CloudDrawMapLate.hlsl). Begun further off for their age, the near rays had twice the work over a field of heaps, and all that was saved was lost again.)
                double t = Math.Max(0.25, Math.Min(1.0, _intervals[_intervals.Count / 2] / Longer));
                Pace += Math.Max(-step, Math.Min(4 * step, t - Pace));
            }
            if (_v.Fine > 0) return;
            int leaves = BallLeaves + DirectionLeaves;
            double perSecond = work / dt, waits = perSecond > 0 ? _backlog / perSecond : 1e9;
            // (Under full rate everything waits so many times as long, and is meant to: the places are not made wider for it.)
            if (Longer > 1) waits /= Longer;
            double want = _fineAuto * Math.Sqrt(Math.Max(leaves / 900.0, Math.Min(waits / 0.33, 4)));
            // (Coarser than 2.8 only while leaves in view are given back to the near rays for want of photographs: see GivenBack.)
            bool givesBack = GivenBack > GiveBackMost && _v.Moving.LengthSquared() > FastFlight * FastFlight;
            if (givesBack) _fineMost = Math.Min(FineMost * FineFast, _fineMost + 2.0 * FineMost * dt);
            else if (waits < 0.5 || GivenBack < 0.25 * GiveBackMost) _fineMost = Math.Max(FineMost, _fineMost - 0.12 * FineMost * dt);
            want = Math.Max(0.35, Math.Min(_fineMost, want));
            // (And never finer while over a tenth of the leaves in view have nothing to be drawn with: a leaf with nothing counts a quarter of a photograph in what
            // waits, so a map that was mostly empty looked as if it had time to spare, and the leaves were made finer just when none of them could be filled: at 16 to
            // 94 km/s `fine` went from 0.66 to 0.53 with nine leaves in ten empty, flight of 21 December 2026.)
            if (Empty > EmptyMost) want = Math.Max(want, _fineAuto);
            // (The directions come in whole levels, each of four times the leaves: where the next would be over the mark that the sum above keeps to, `fine` stops short of asking
            // for it. Without this it went on to the next level whenever nothing was waiting, found 1,400 leaves there and came back, to and fro every second or two with all the
            // photographs of a level asked for each time. While the camera moved that was hidden: every leaf was always waiting (Gone). Only from the finest level that 2.8 itself
            // can hold: a coarser one is always left again, as before, however many leaves the next has.)
            if (_dirLevel >= Math.Ceiling(Math.Log(Math.PI / 2 / Side / (_w * 0.8 * 2.8), 2) + 0.14) && BallLeaves + 4 * DirectionLeaves > 900)
                want = Math.Max(want, Math.Min(2.8, 1.05 * Math.PI / 2 / Side / (_w * 0.8 * Math.Pow(2, _dirLevel + 0.14))));
            _fineAuto += Math.Max(-4 * step, Math.Min((givesBack ? 30 : 8) * step, want - _fineAuto));      // (three times as fast there: at 0.8 a second it took 3.5 s to come to 5.6)
        }

        private double _fineAuto = 2.8, _backlog, _purse;
        /// <summary>How coarse the leaves may be made for want of time, pixels a place; and how many times that again while the camera flies so fast that
        /// leaves in view are given back to the near rays (GivenBack over GiveBackMost). In fast flight from high up (9 km at 600 m/s, at 4K) a third of
        /// the leaves were drawn from photographs two or more levels coarser, which are not ripe, so leaf-shaped patches of the picture went over to the
        /// near rays and back, nine leaves a frame: the diamonds the owner saw on far cloud (18 December 2026). Half as fine there, the map keeps up.
        /// (From the copy night-far, 641ef70. FineFast 1: no coarser in fast flight, as it was.)</summary>
        public static double FineMost = 2.8, FineFast = 2.0;
        public const double GiveBackMost = 0.03, FastFlight = 50;      // (m/s: not for a map still filling after a start, which gives back everything)
        public static double EmptyMost = 0.1;                          // (over 1: leaves are made finer whatever is empty, as it was)
        private double _fineMost = FineMost;

        /// <summary>The share of the leaves in view (by how unripe they are) that the near rays draw in place of the map, the last frame.</summary>
        public double GivenBack;
        public double FineNow => _fine;

        private bool InWindow(Vector3D p, double radius, double tx, double ty)
        {
            double z = Vector3D.Dot(p, _v.Ahead), x = Math.Abs(Vector3D.Dot(p, _v.Right)), y = Math.Abs(Vector3D.Dot(p, _v.Upward));
            return z > -radius && x - z * tx < radius * Math.Sqrt(1 + tx * tx) && y - z * ty < radius * Math.Sqrt(1 + ty * ty);
        }

        private bool Sees(Vector3D p) => Vector3D.Dot(p, _v.Ahead) > 0 && InWindow(p, 0, _tx, _ty);

        private double ShareIn(Node n, double radius)
        {
            // Of five points of the leaf, how many lie inside the window itself (not the widened one).
            Vector3D c = _v.Camera;
            int k = (Sees(n.N * radius - c) ? 1 : 0) + (Sees(n.C0 * radius - c) ? 1 : 0) + (Sees(n.C1 * radius - c) ? 1 : 0) + (Sees(n.C2 * radius - c) ? 1 : 0) + (Sees(n.C3 * radius - c) ? 1 : 0);
            return k / 5.0;
        }

        private double Steepness(Vector3D dir)
        {
            Vector3D p = dir * _rp - _v.Camera;
            double l = p.Length();
            return l > 0 ? Math.Max(0, -Vector3D.Dot(p, dir) / l) : 1;
        }

        private void Ball(Node n, ref int lowest)
        {
            Walked++;
            long key = n.Key;
            int level = LevelOf(key);
            // Beyond the horizon (with its own round): cos(from) < cos(horizon + angle), no angle worked out.
            double cosFrom = Vector3D.Dot(n.N, _up);
            if (_horizonAngle + n.Angle < Math.PI && cosFrom < _cosHorizon * n.CosAngle - _sinHorizon * n.SinAngle) return;
            Vector3D p = n.N * _rp - _v.Camera;
            if (!InWindow(p, n.Half * _rp, _wtx, _wty)) return;
            double dist = p.Length(), near = Math.Max(dist - n.Half * _rp, Math.Max(_over, 1)), cMid = Steepness(n.N);
            // The steepest line into a leaf goes to its point nearest the one under the camera: that one itself if the leaf
            // holds it, else the point of its round that lies towards it (a leaf far bigger than the view must still be divided).
            double c;
            if (cosFrom >= n.CosAngle) c = 1;
            else
            {
                Vector3D toward = _up - n.N * cosFrom;
                double l = toward.Length();
                c = l > 1e-12 ? Math.Max(cMid, Steepness(n.N * n.CosAngle + toward * (n.SinAngle / l))) : cMid;
            }
            double g = Math.PI / 2 * _rp / (Side * (double)(1 << level));
            double wanted = _fine * _w * near / Math.Sqrt(Math.Max(cMid, 0.45));
            double mark = _splitWas.Contains(key) ? wanted / 1.1 : wanted * 1.1;
            if (level < 24 && g > mark && c > 0.15)
            {
                _split.Add(key);
                for (int k = 0; k < 4 && CanVisit(); k++) Ball(Kid(n, k), ref lowest);
                return;
            }
            if (c + 0.02 < 0.15) return;        // too flat all over: the directions have it
            if (_v.S3 != null || _v.Cut)
            {
                // All of it nearer than where the map begins at its middle's line: the near rays have it.
                Vector3D dir = p / dist;
                double s3, s1;
                if (_v.S3 != null) s3 = _v.S3(dir); else EndsAt(dir, out s3, out s1);
                if (Far(n) < s3) return;
            }
            if (_want.Count >= MostLeaves || Cut()) return;
            lowest = Math.Min(lowest, level);
            if (_again && n.Wanted == _frame) return;
            n.Wanted = _frame;
            _want.Add(new Want { Key = key, Node = n, Share = ShareIn(n, _rp), Dist = dist, C = c });
        }

        // How far the furthest cloud over a leaf can be from the camera: its corners at the weather's top.
        private double Far(Node n)
        {
            Vector3D c = _v.Camera;
            return Math.Max(Math.Max((n.C0 * _top - c).Length(), (n.C1 * _top - c).Length()), Math.Max((n.C2 * _top - c).Length(), (n.C3 * _top - c).Length()));
        }

        private void Net(Node n)
        {
            Walked++;
            long key = n.Key;
            int level = LevelOf(key);
            if (_horizonAngle + n.Angle < Math.PI && Vector3D.Dot(n.N, _up) < _cosHorizon * n.CosAngle - _sinHorizon * n.SinAngle) return;
            if (level < _netLevel) { for (int k = 0; k < 4 && CanVisit(); k++) Net(Kid(n, k)); return; }
            if (_want.Count >= MostLeaves || Cut()) return;
            Vector3D p = n.N * _rp - _v.Camera;
            _want.Add(new Want { Key = key, Node = n, Net = true, Share = ShareIn(n, _rp) * 0.5, Dist = p.Length(), C = Steepness(n.N) });
        }

        // How far off a line in a direction leaves the weather for good: at its top, or where it comes down to the low ground.
        private double WayOut(Vector3D d)
        {
            double b = Vector3D.Dot(_v.Camera, d), over = b * b - (_r * _r - _top * _top), low = b * b - (_r * _r - _v.Low * _v.Low);
            if (over <= 0) return 0;
            if (b < 0 && low > 0 && _r > _v.Low) return Math.Max(0, -b - Math.Sqrt(low));
            return Math.Max(0, -b + Math.Sqrt(over));
        }

        // How far a line in a direction runs before it is in the weather, and whether it is in it at all.
        private bool ThroughWeather(Vector3D d, out double enter)
        {
            double b = Vector3D.Dot(_v.Camera, d), q = _r * _r - _top * _top, under = b * b - q;
            enter = 0;
            if (_r <= _top) return true;
            if (under < 0 || b >= 0) return false;
            enter = -b - Math.Sqrt(under);
            return true;
        }

        // For an upward ray the planner sphere cannot be in front of the camera.
        // In Ends, o = 0 and side >= 0.3 * speed * pace. Thus no photograph
        // starts before this lower bound for S3. Find the slope at which the ray
        // is already outside the weather at S3 / 1.15 (the leaf test below).
        private double NearOnlyUp()
        {
            if (!_v.Cut || _w <= 0 || _r <= 0) return 1;
            double slide = _v.Slide > 0 ? _v.Slide : 1;
            double first = _v.Fixed > 0 ? _v.Fixed / 3 :
                Pace * (0.3 * _v.Moving.Length() + 3 * Math.Max(1, _v.Rate)) / (6 * slide * _w);
            double t = first / 1.15;
            if (!(t > 0)) return 1;
            return Math.Max(0, ((_top - _r) * (_top + _r) - t * t) / (2 * _r * t)) + 1e-8;
        }

        private void Directions(Node n)
        {
            Walked++;
            long key = n.Key;
            int level = LevelOf(key);
            if (!InWindow(n.N, n.Half, _wtx, _wty)) return;
            // Steeper than the belt all over: the ball has it (only when the camera is over the ball). Over the weather and
            // looking past it all over: nothing to draw. (The sines of the angle from straight down, plus and less the leaf's
            // own round, without an angle worked out.)
            double cd = -Vector3D.Dot(n.N, _up), sd = Math.Sqrt(Math.Max(0, 1 - cd * cd));
            double sinMost = cd * n.CosAngle - sd * n.SinAngle <= 0 ? 1 : sd * n.CosAngle + cd * n.SinAngle;
            double sinLeast = cd * n.CosAngle + sd * n.SinAngle >= 1 || sd * n.CosAngle - cd * n.SinAngle <= 0 ? 0 : (cd * n.SinAngle + sd * n.CosAngle <= 0 ? 1 : sd * n.CosAngle - cd * n.SinAngle);
            if (_over > 0 && sinMost * _r < _rp * Math.Sqrt(1 - 0.22 * 0.22)) return;
            if (_r > _top && Math.Min(1, sinLeast) * _r > _top) return;
            // The furthest corner bounds the chord to every direction on this cube tile.
            // Even the lowest dot product must be past the cutoff before pruning a subtree.
            if (level < _dirLevel && -cd - n.Half > _nearOnlyUp) return;
            if (level < _dirLevel) { for (int k = 0; k < 4 && CanVisit(); k++) Directions(Kid(n, k)); return; }
            if (_want.Count >= MostLeaves || Cut()) return;
            double enter;
            ThroughWeather(n.N, out enter);
            // Where every line of it is out of the weather before the map begins to draw, the near rays have all of it: no photograph. (To the side of a ship flying along a deck
            // that is most of the picture.)
            if (_v.Cut)
            {
                double s3, s1;
                EndsAt(n.N, out s3, out s1);
                if (1.15 * Math.Max(Math.Max(WayOut(n.N), Math.Max(WayOut(n.C0), WayOut(n.C1))), Math.Max(WayOut(n.C2), WayOut(n.C3))) < s3) { n.NearOnly = _frame; return; }
            }
            if (_again && n.Wanted == _frame) return;
            n.Wanted = _frame;
            _want.Add(new Want { Key = key, Node = n, Dirs = true, Share = ShareDirs(n), Dist = Math.Max(5000, enter + 0.5 * (_top - _rp) + DirsReach()), C = 0 });
        }

        private void NetDirections(Node n, int netLevel)
        {
            Walked++;
            long key = n.Key;
            int level = LevelOf(key);
            double cd = -Vector3D.Dot(n.N, _up), sd = Math.Sqrt(Math.Max(0, 1 - cd * cd));
            double sinMost = cd * n.CosAngle - sd * n.SinAngle <= 0 ? 1 : sd * n.CosAngle + cd * n.SinAngle;
            double sinLeast = cd * n.CosAngle + sd * n.SinAngle >= 1 || sd * n.CosAngle - cd * n.SinAngle <= 0 ? 0 : (cd * n.SinAngle + sd * n.CosAngle <= 0 ? 1 : sd * n.CosAngle - cd * n.SinAngle);
            if (_over > 0 && sinMost * _r < _rp * Math.Sqrt(1 - 0.22 * 0.22)) return;
            if (_r > _top && Math.Min(1, sinLeast) * _r > _top) return;
            if (level < netLevel) { for (int k = 0; k < 4 && CanVisit(); k++) NetDirections(Kid(n, k), netLevel); return; }
            if (_want.Count >= MostLeaves || Cut()) return;
            _want.Add(new Want { Key = key, Node = n, Dirs = true, Net = true, Share = ShareDirs(n) * 0.5, Dist = Math.Max(5000, DirsReach()), C = 0 });
        }

        // The distance a direction's cloud is reckoned at for its sliding: as far as the horizon of the ball, 5 km at least.
        private double DirsReach() => Math.Max(5000, Math.Sqrt(Math.Max(0, _r * _r - _rp * _rp)));

        private double ShareDirs(Node n)
        {
            int k = (Sees(n.N) ? 1 : 0) + (Sees(n.C0) ? 1 : 0) + (Sees(n.C1) ? 1 : 0) + (Sees(n.C2) ? 1 : 0) + (Sees(n.C3) ? 1 : 0);
            return k / 5.0;
        }

        // ---------------------------------------------------------------- which photograph, how wrong, which are taken

        private bool Counts(Shot s, Node n, bool dirs, double dist)
        {
            return Good(s, n, dirs, dist) > 0;
        }

        private double Good(Shot s, Node n, bool dirs, double dist)
        {
            if (s == null) return 0;
            double good;
            Judge(s, n, dirs, dist, out good);
            return good;
        }

        private double Tops(Vector3D dir) => _v.Tops != null ? _v.Tops(dir * _rp) : 0.25 * _v.Depth;

        /// <summary>
        /// How wrong a leaf is in pixels if it is left with this photograph (5.2), and how many places its content has slid
        /// since (the wind, and the parallax of its highest cloud; for directions the flow past what was laid ahead): past
        /// six it no longer counts, since beyond its edge it smears into streaks. `good`: 1 as long as it can be drawn with, 0 when it no longer counts; it goes from one to the other as the
        /// camera goes on, never at once, so that the near rays take the leaf over bit by bit and have found their squares there before they draw it alone.
        /// </summary>
        private double Judge(Shot s, Node n, bool dirs, double dist, out double good)
        {
            double slid;
            double age = _weather - s.Weather, t = Math.Max(dist, 1);
            // (Past cloud that the wind carries, a photograph of directions has gone by as much less as the cloud has gone with it.)
            Vector3D moved = _v.Camera - s.Ck - (dirs ? s.Wind * age : Vector3D.Zero);
            Vector3D line = dirs ? n.N : (n.N * _rp - _v.Camera) / t;
            double along = Vector3D.Dot(moved, line), across = Math.Sqrt(Math.Max(0, moved.LengthSquared() - along * along));
            // The highest cloud over the leaf, as far in front of the ball along the line as it stands: a flat line meets it
            // h / c before the ball (c the sine of the line's slope there), and that is what slides.
            double c = dirs ? 1 : Math.Max(0.15, -Vector3D.Dot(line, n.N));
            double h = Tops(n.N) / c, wind = s.WindSpeed * age;
            if (s.SunFrame != _frame)
            {
                s.SunFrame = _frame;
                double d = Vector3D.Dot(s.Sun, _v.Sun);
                s.SunDegrees = d > 0.9999999 ? 0 : Math.Acos(Math.Max(-1, d)) * 180 / Math.PI;
            }
            double wrong = (1.5 * age + 0.4 * h * across / t) / (_w * t) + 0.5 * s.SunDegrees;
            // A change of the flat-cloud slider needs new photographs even from a stationary camera in orbit.
            // Keep the old ones until their replacement is ready, with the usual budget and cross-fade.
            // The same where the light in cloud has been set otherwise: the near cloud has it at once.
            if (s.FlatFrom != _v.FlatFrom || s.LitBy != _v.LitBy) wrong = Math.Max(wrong, 8.0);
            if (dirs)
            {
                // A border reserved ahead buys no space in a reversal. Measure the
                // actual two signed lookup offsets in the tile's own coordinates.
                TileTravel(n, moved, t, out double x, out double y);
                double offset = Math.Max(Math.Abs(x - s.LayX), Math.Abs(y - s.LayY));
                slid = offset;
                // (Aside of the leaf's own lines: of its middle's, and of its corners' by as much as they stand off it.)
                wrong = Math.Max(wrong, Gone(s, n, t, x, y, across + n.Half * Math.Abs(along)));
            }
            else slid = (h * across / t + wind) / s.G;
            // Taken when the map began much nearer than it does now (the camera has sped up since): it holds cloud that goes by too fast to be shown from a photograph. Laid on all
            // the same, the top of a deck close by went to pieces in level slabs for a second after a start (16 December). The near rays have it until it is taken again.
            // (Under full rate cloud is followed through the photograph and those beside it, CloudDrawMapLate.hlsl: it may slide so many times as far before the near rays must have it.)
            good = Math.Max(0, Math.Min(1, ((Longer > 1 ? MostSlide * Longer : MostSlide) - slid) / (0.25 * MostSlide)));
            if (_v.Cut && good > 0)
            {
                double s3, s1, began = 0;
                EndsAt(dirs ? n.N : line, out s3, out s1);
                for (int i = 0; i < 8; i += 2) began += (s.Ends[i] - _v.Camera).Length();
                double nearer = began * 0.25 / Math.Max(s3, 1);
                good = Math.Min(good, Math.Max(0, Math.Min(1, (nearer - 0.8 * NearerThan) / (0.4 * NearerThan))));
                // (And it is taken again before it comes to that.)
                wrong = Math.Max(wrong, 8 * Math.Min(1, (1.6 * NearerThan - nearer) / (0.4 * NearerThan)));
            }
            return wrong;
        }


        private const int ToldLate = 6;     // frames: the near rays' counts are read four frames late (NearRays.Later), and a frame or two may be lost

        // Whether what a photograph holds is known: told by the card, or for the first frames taken over from the photograph it replaced.
        private bool Tells(Shot s) => !double.IsNaN(s.Nearest) && (!s.Untold || _frame - s.Born <= ToldLate);

        /// <summary>(Checks.) True: a photograph of directions is as wrong as the camera has gone since, whatever it holds: 8 x the places, as it was until 21 December 2026.</summary>
        public static bool TestGoneOld;

        /// <summary>
        /// How wrong a photograph of directions is for the way the camera has gone since it was taken, pixels. `x`, `y`: how far that is in places at the distance `t` its cloud is
        /// reckoned at (TileTravel); `aside`: the same way, metres, as far as it lies across the leaf's lines.
        ///
        /// Until 21 December 2026 this was 8 x the places gone, whatever the photograph held: a third of a pixel after 0.044 of a place, which at the home base is 0.4 m, so every
        /// step of a walk asked for all thousand leaves again and the map spent all it was given. But the drawing does not show a photograph where it was taken: it reads how far off
        /// the cloud at a pixel stands (its middle distance) and looks the photograph up where THAT cloud stood (PSFar, MapHere). Cloud at that one distance is then shown where it
        /// is. What is left wrong is what stands nearer or further than the distance the lookup went by: another body in front or behind on the same line, or the next place's
        /// across an outline. Seen from where the camera is now it stands `aside` x (1/its distance - 1/the lookup's) off its true direction, and both distances lie between the
        /// nearest and the furthest cloud in the photograph. So the photograph is at most
        ///     aside x (1/nearest - 1/furthest) / w   pixels
        /// wrong, and that is what the card tells of every photograph (Told): a deck seen from below, or a bank on the horizon, is all at nearly one distance and keeps for many
        /// metres; a tower's outline before far cloud is as wrong as it was reckoned before, and is asked for as before.
        /// The other thing that ends a photograph is its edge of four places: the lookup goes as far to the side as the NEAREST cloud slides, in this leaf or coming in from the
        /// leaves round it, which may be many times what `x` and `y` say (they go by the reckoned distance). It is asked for when that comes within a place and a half of the
        /// edge on the side the camera goes to (and when `x`, `y` themselves do, so that it is taken again before `good` falls).
        /// Never more than it was: a photograph the card has not told of yet, or with cloud close by, is asked for exactly as before.
        /// </summary>
        private double Gone(Shot s, Node n, double t, double x, double y, double aside)
        {
            double was = 8 * Math.Max(Math.Abs(x), Math.Abs(y));
            if (was <= Wanted || TestGoneOld) return was;
            // (The card tells four frames late. Until it has, the photograph is not asked for again for the way gone: a tenth of a second at the most, as while it comes in.)
            if (!Tells(s)) return double.IsNaN(s.Nearest) && _frame - s.Born <= ToldLate ? 0 : was;
            double left = aside * (s.Nearest - s.Furthest) / _w;
            if (left >= was) return was;
            // (How many times further the nearest cloud slides than the reckoned: never less than as reckoned.)
            double k = Math.Max(1, t * Math.Max(s.Nearest, NearestRound(s, n)));
            double ahead = Math.Max(Math.Abs(x) * k - s.LayX * Math.Sign(x), Math.Abs(y) * k - s.LayY * Math.Sign(y));
            // (Under full rate the photographs beside it stand in past its edge, and it is taken again only when its cloud has slid so much further.)
            double edge = 32 * Math.Max(0, Math.Min(1, (ahead - (Longer > 1 ? 2.5 + Edge * (Longer - 1) : 2.5)) / 1.5));
            return Math.Min(was, Math.Max(left, edge));
        }

        // The nearest cloud that may come into a leaf of directions from the eight round it, 1/m: what the card told of their photographs if they are drawn now, else as near as
        // the map begins at all (a little past S3, where its share of the cloud is still under a sixth: the photograph's own beginning, as far as its places are from the camera now).
        private double NearestRound(Shot s, Node n)
        {
            if (n.RoundFrame == _frame) return n.RoundNearest;
            double nearest = 0, begins = -1;
            foreach (Node other in RoundOf(n))
            {
                if (other == null) continue;
                Shot o = other.Shot;
                if (o != null && Tells(o) && o.Seen >= _frame - 1) { nearest = Math.Max(nearest, o.Nearest); continue; }
                if (other.NearOnly == _frame) continue;       // (nothing of the map's there: none of it can come in)
                if (begins < 0)
                {
                    begins = 0;
                    if (_v.Cut)
                    {
                        for (int i = 0; i < 8; i += 2) begins += (s.Ends[i] - _v.Camera).Length();
                        begins *= 0.25 * 1.25;
                    }
                }
                nearest = Math.Max(nearest, begins > 1 ? 1 / begins : 1);     // (no cut: cloud may stand at the camera)
            }
            n.RoundFrame = _frame;
            return n.RoundNearest = nearest;
        }

        // The eight leaves round a leaf of directions on its own level (over the cube's edges too: the direction a leaf further on would have, and the leaf that holds it).
        private Node[] RoundOf(Node n)
        {
            if (n.Round != null) return n.Round;
            int f = FaceOf(n.Key), level = LevelOf(n.Key), x = XOf(n.Key), y = YOf(n.Key), side = 1 << level, k = 0;
            var round = new Node[8];
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = x + dx, ny = y + dy, nf = f;
                    if (nx < 0 || ny < 0 || nx >= side || ny >= side) LeafOf(Way(f, level, nx + 0.5, ny + 0.5), level, out nf, out nx, out ny);
                    long key = KeyOf(DirsOf(n.Key), nf, level, nx, ny);
                    round[k++] = key == n.Key ? null : NodeOf(key);
                }
            return n.Round = round;
        }

        /// <summary>Under full rate (Longer): for each leaf that must be followed the eight drawn beside it, their numbers + 1 (0: none), by which the picture finds cloud that has slid over a leaf's border (CloudDrawMapLate.hlsl).</summary>
        public readonly uint[] Beside = new uint[MostLeaves * 8];
        private readonly Node[] _drawnLeaf = new Node[MostLeaves];
        private readonly Shot[] _drawnShot = new Shot[MostLeaves];

        // The next record's leaf, and the photograph it is drawn with.
        private void Drew(Node n, Shot s) { _drawnLeaf[Count] = n; _drawnShot[Count] = s; }

        /// <summary>Under full rate: how many of the leaves in view must be followed (they stand first in Leaves then), and the rest once more, which are drawn as at full rate.</summary>
        public int Followed;
        public readonly MapLeaf[] Quiet = new MapLeaf[MostLeaves];
        private readonly MapLeaf[] _inOrder = new MapLeaf[MostLeaves];
        private readonly int[] _besideAt = new int[MostLeaves * 8], _placeOf = new int[MostLeaves];

        private void Besides()
        {
            Followed = 0;
            for (int i = 0; i < Count; i++)
            {
                Node n = _drawnLeaf[i];
                if (Leaves[i].Ripe <= 0) continue;
                // (While a photograph comes in there are two records of a leaf: the one that weighs more.)
                if (n.DrawnFrame != _frame || Leaves[n.DrawnAt].Weight < Leaves[i].Weight) { n.DrawnFrame = _frame; n.DrawnAt = i; }
            }
            for (int i = 0; i < Count; i++)
            {
                // (First by the nearest there can be cloud in the map at all: standing still or walking, that settles nearly every leaf.)
                if (Leaves[i].Ripe <= 0 || !Slides(_drawnShot[i], false, 0, 0)) continue;
                Node[] round = RoundOf(_drawnLeaf[i]);
                double nearest = 0, furthest = double.MaxValue;
                bool told = DirsOf(_drawnLeaf[i].Key) && Limits(_drawnShot[i], ref nearest, ref furthest);
                for (int k = 0; k < 8; k++)
                {
                    Node o = round[k];
                    for (int up = 0; o != null && up < 3 && o.DrawnFrame != _frame; up++) o = o.Parent;
                    bool drawn = o != null && o.DrawnFrame == _frame;
                    _besideAt[8 * i + k] = drawn ? o.DrawnAt : -1;
                    if (drawn && told) told = Limits(_drawnShot[o.DrawnAt], ref nearest, ref furthest);
                }
                if (told && (nearest <= 0 || !Slides(_drawnShot[i], true, nearest, furthest))) continue;
                // (Halves, a little wide: the camera has gone since they were told. Less than nothing for the second: the picture finds the ends for itself. Never 0, which says: not followed.)
                Leaves[i].Spare2 = new Bits { U = told ? Halves((float)(1100 * nearest), Math.Max((float)(900 * furthest), 1e-4f)) : Halves(0f, -1f) }.F;
                Followed++;
            }

            if (Followed == 0) return;
            int first = 0, then = Followed;
            for (int i = 0; i < Count; i++)
            {
                int to = Leaves[i].Spare2 != 0 ? first++ : then++;
                _placeOf[i] = to;
                _inOrder[to] = Leaves[i];
            }
            for (int i = 0; i < Count; i++)
                if (_placeOf[i] < Followed)
                    for (int k = 0; k < 8; k++) Beside[8 * _placeOf[i] + k] = _besideAt[8 * i + k] < 0 ? 0 : (uint)_placeOf[_besideAt[8 * i + k]] + 1;
            Array.Copy(_inOrder, Leaves, Count);
            Array.Copy(_inOrder, Followed, Quiet, 0, Count - Followed);
        }

        // Whether the cloud of a photograph, or of those beside it, has slid so far that the picture must follow the line through them: by over a place and a half between the nearest of it and the furthest, or to
        // the tile's edge (it may begin three and a half places from the middle: LayAhead). (Following costs more a pixel than looking up once; standing still, on foot and over cloud far below nearly no leaf wants it.)
        private bool Slides(Shot s, bool told, double nearest, double furthest)
        {
            Node n = s.Node;
            bool dirs = DirsOf(s.Key);
            Vector3D moved = _v.Camera - s.Ck - s.Wind * (_weather - s.Weather);
            if (moved.LengthSquared() < 1e-4) return false;
            if (!dirs)
            {
                Vector3D to = n.N * _rp - _v.Camera;
                double t = Math.Max(to.Length(), 1), c = Math.Max(0.15, -Vector3D.Dot(to, n.N) / t);
                return (Tops(n.N) / c * moved.Length() / t + s.WindSpeed * (_weather - s.Weather)) / s.G > 2;
            }
            if (!told)
            {
                nearest = furthest = 0;
                if (_v.Cut) { for (int k = 0; k < 8; k += 2) nearest += (s.Ends[k] - _v.Camera).Length(); nearest = 4 / Math.Max(nearest, 4); }
                else return true;
            }
            TileTravel(n, moved, 1, out double x, out double y);
            if (Math.Max(Math.Abs(x), Math.Abs(y)) * (nearest - furthest) > 1.5) return true;
            double Off(double way, double lay) => Math.Max(Math.Abs(way * nearest - lay), Math.Abs(way * furthest - lay));
            return Math.Max(Off(x, s.LayX), Off(y, s.LayY)) > 3.75;
        }

        private bool Limits(Shot s, ref double nearest, ref double furthest)
        {
            if (s == null || !Tells(s) || s.Untold) return false;
            if (s.Nearest <= 0) return true;       // (nothing in it)
            nearest = Math.Max(nearest, s.Nearest);
            furthest = Math.Min(furthest, s.Furthest);
            return true;
        }

        // The photographs asked for in each of the last frames, by the number the drawing gives its frames: the card tells some frames late what it found in them.
        private struct Batch { public long Frame; public int Count; public Shot[] Shots; }
        private readonly Batch[] _asked = new Batch[8];
        private readonly Shot[] _taken = new Shot[MostShots];
        /// <summary>How many of the photographs of directions drawn in the last frame the card has told of, and how near the nearest cloud in them stands, 1/m (for the menu line and the checks).</summary>
        public int Known;
        public double KnownNearest;

        /// <summary>After Plan, once a frame: notes which photographs this frame asked for under the drawing's own number of the frame (`walked` false: the card was not given them).</summary>
        public void Kept(long frame, bool walked)
        {
            ref Batch a = ref _asked[(int)(frame & 7)];
            if (a.Shots == null) a.Shots = new Shot[MostShots];
            a.Frame = frame;
            a.Count = walked ? ShotCount : 0;
            Array.Copy(_taken, a.Shots, a.Count);
        }

        /// <summary>
        /// What the card found in the photographs of the frame numbered `frame` (CSNear, words 64 on of its counts; three to a photograph, by its slot): the greatest 1000/first
        /// distance of its places that hide anything (as a float's bits, 1/km), the greatest far end of them (2 x middle - first, metres, as a float's bits), and its tile + 1,
        /// by which a count that belongs to another frame's photograph is told apart and left out.
        /// </summary>
        public void Told(long frame, uint[] words)
        {
            ref Batch a = ref _asked[(int)(frame & 7)];
            if (a.Shots == null || a.Frame != frame) return;
            for (int i = 0; i < a.Count; i++)
            {
                Shot s = a.Shots[i];
                if (s == null || !DirsOf(s.Key) || words[3 * i + 2] != (uint)s.TileAt + 1) continue;
                float near = new Bits { U = words[3 * i] }.F, far = new Bits { U = words[3 * i + 1] }.F;
                if (!(near >= 0) || !(far >= 0) || float.IsInfinity(near) || float.IsInfinity(far)) continue;
                s.Nearest = near * 0.001;
                s.Furthest = far > 1 ? Math.Min(1.0 / far, s.Nearest) : 0;
                s.Untold = false;
            }
            a.Count = 0;
        }

        private void Choose(double work)
        {
            long q0 = Stopwatch.GetTimestamp();
            _cands.Clear();
            int empty = 0, drawn = 0, known = 0;
            double knownNearest = 0;
            Asked = 0;
            Urgent = 0;
            _backlog = 0;
            for (int i = 0; i < _want.Count; i++)
            {
                Want w = _want[i];
                double share = w.Share;
                if (share <= 0) share = 0.25;          // coming into view: in the widened window only (half of the half)
                Shot own = w.Node.Shot;
                double wrong;
                int up = 0;
                w.Own = own;
                double good = 0, judged = 0;
                if (own != null) judged = Judge(own, w.Node, w.Dirs, w.Dist, out good);
                if (own != null && w.Dirs && !w.Net && !own.Untold) { known++; knownNearest = Math.Max(knownNearest, own.Nearest); }
                w.Good = good;
                _want[i] = w;
                if (good > 0) wrong = judged;
                else
                {
                    wrong = 64;
                    Node k = w.Node;
                    while (k.Parent != null)
                    {
                        k = k.Parent; up++;
                        // (As wrong as its places are too wide, and as it is itself out of date: without the second, leaves drawn with a parent's photograph waited for ever in fast
                        // flight, behind the near ones that were taken again and again.)
                        double off;
                        if (k.Shot == null) continue;
                        double late = Judge(k.Shot, k, w.Dirs, w.Dist, out off);
                        if (off > 0) { wrong = 0.7 * (1 << up) + late; break; }
                    }
                    if (wrong >= 64) up = 99;
                }
                if (!w.Net) { drawn++; if (up >= 2) empty++; }
                // (The net's places are eight times as wide as a leaf's, and it is never laid as it is (Record: an ancestor more than a level coarser is not ripe): it is asked
                // for when it is as wrong by its own places as a leaf by its. It used to be asked for like a leaf and got only what the leaves left over, which was nothing
                // while the camera moved; now that the leaves leave much over (Gone), it would have taken four photographs a frame that nobody sees.)
                double wanted = good > 0 ? Wanted * Longer : Wanted;
                if (wrong <= (w.Net ? wanted * NetWanted / Wanted : wanted)) continue;
                // Replacing a tile again during the blend drops its older image
                // immediately. Finish the current fade while the tile is usable.
                if (good >= 1 && own.Was != null && _v.Time - own.Taken < ComeIn) continue;
                double age = own != null ? _v.Time - own.Taken : 1e9;
                // While a leaf has nothing within a level of its own (it is not ripe then, and the near rays draw it), its parent is asked for and not it: that covers four times as
                // much for the same rays, so the map is whole in a quarter of the time, and each leaf gets its own after that. (The net, which only stands in behind those, waits: an
                // ancestor further up is not drawn with any more. It used to take its turn with the others, and the map of a deck at speed was still mostly empty after 44 frames, loose ends 105.)
                if (up >= 2 && !w.Net && w.Node.Parent != null)
                {
                    Node p = w.Node.Parent;
                    Add(p.Key, p, w.Dirs, 64, share * 64, w.Dist, p.Shot != null ? _v.Time - p.Shot.Taken : 1e9);
                    _backlog += Cost(w.Dist) / 4;
                    Urgent += Cost(w.Dist) / 4;
                }
                else
                {
                    double order = share * Math.Min(wrong, 64) * (w.Net ? 0.002 : 1);
                    // (A photograph in view that is late, over one and a half times Wanted, does not wait behind those that are only just due for being less in view: by its
                    // wrongness alone up to three times Wanted. Where the work is short of what is asked for, as under the measured share (CloudDraw.Govern), all of them
                    // are then late alike, and none at the window's edge many times over: one stood 7.5 s there where the rest had 1.4.)
                    if (!w.Net && w.Share > 0 && wrong > 1.5 * wanted) order = Math.Max(order, Math.Min(wrong, 3 * wanted));
                    Add(w.Key, w.Node, w.Dirs, wrong, order, w.Dist, age);
                    if (!w.Net) { _backlog += Cost(w.Dist); if (wrong > 2 * wanted) Urgent += Cost(w.Dist); }
                }
            }
            Empty = drawn > 0 ? empty / (double)drawn : 0;
            Known = known;
            KnownNearest = knownNearest;
            long q1 = Stopwatch.GetTimestamp();
            // Sorted: by share x wrongness, then the older, then the lower key. No chance anywhere.
            // One plain number for each, sorted by the framework's own fast sort of numbers: the order (as a float's bits,
            // the largest first), then the age (in milliseconds, the oldest first), then the place in the walk.
            int nc = Math.Min(_cands.Count, 4096);
            if (_sortKeys.Length < nc) _sortKeys = new long[nc * 2];
            for (int i = 0; i < nc; i++)
            {
                Cand c = _cands[i];
                uint bits = new Bits { F = (float)Math.Max(0, c.Order) }.U;
                long young = (1 << 20) - 1 - (long)Math.Min((1 << 20) - 1, Math.Max(0, c.Age * 1000));
                _sortKeys[i] = (long)(0x7FFFFFFF - bits) << 32 | young << 12 | (long)i;
                Asked += Cost(c.Dist);
            }
            Array.Sort(_sortKeys, 0, nc);
            long q2 = Stopwatch.GetTimestamp();
            int most = _v.Hidden > 0.98 ? 1 : MostShots;
            ShotCount = 0;
            Took = 0;
            // What a frame leaves over is kept for the next, up to the dearest photograph: in a small window, or with little detail asked for, a frame's share is less than one
            // photograph, and none was ever taken.
            _purse = Math.Min(_purse + work, Math.Max(work, Cost(0)));
            work = _purse;
            for (int i = 0; i < nc; i++)
            {
                if (ShotCount >= most) break;
                Cand c = _cands[(int)(_sortKeys[i] & 4095)];
                double cost = Cost(c.Dist);
                if (Took + cost > work || Asks(c.Key)) continue;
                Took += cost;
                Take(c, cost);
            }
            _purse -= Took;
            long q3 = Stopwatch.GetTimestamp();
            _judgeTicks = q1 - q0;
            _sortTicks = q2 - q1;
            _takeTicks = q3 - q2;
            _candidateCount = nc;
        }
        public string ChooseSplit => _frame == 0 ? "" : string.Format(CultureInfo.InvariantCulture,
            " (judge {0:0.000}, sort {1:0.000}, take {2:0.000}; candidates {3})",
            _judgeTicks * 1000.0 / Stopwatch.Frequency, _sortTicks * 1000.0 / Stopwatch.Frequency, _takeTicks * 1000.0 / Stopwatch.Frequency, _candidateCount);

        // Whether a leaf is already asked for this frame (a parent asked for its children may be wanted itself as well).
        private bool Asks(long key)
        {
            for (int i = 0; i < ShotCount; i++) if (Shots[i].Key == key) return true;
            return false;
        }

        private void Add(long key, Node n, bool dirs, double wrong, double order, double dist, double age)
        {
            _cands.Add(new Cand { Key = key, Node = n, Dirs = dirs, Wrong = wrong, Order = order, Dist = dist, Age = age });
        }

        /// <summary>The work of a photograph whose cloud is about t metres off: 5,184 rays of r(t) reads, 6.5 reads a look.</summary>
        public static double Cost(double t)
        {
            double x = Math.Min(1, 10000 / Math.Max(t, 1)), r = Math.Sqrt(x);
            return PlacesInTile * (1 + 250 * r * Math.Sqrt(r) / 357.5);        // (x to the 0.75)
        }

        // A direction tile is indexed by a view ray, not a point on the planet.
        // Sample halfway through the weather along that ray. A grazing tile's
        // centre can miss altogether, in which case use its closest approach.
        private Vector3D CloudDirection(Vector3D ray, bool dirs)
        {
            if (!dirs) return ray;
            double distance = ThroughWeather(ray, out double enter)
                ? 0.5 * (enter + WayOut(ray)) : Math.Max(0, -Vector3D.Dot(_v.Camera, ray));
            Vector3D spot = _v.Camera + ray * distance;
            return spot.LengthSquared() > 1 ? Vector3D.Normalize(spot) : _up;
        }

        private void Take(Cand c, double cost)
        {
            int tile = NewTile();
            if (tile < 0) return;
            Shot old = c.Node.Shot;
            var s = new Shot { Key = c.Key, Node = c.Node, TileAt = tile, Taken = _v.Time, Ck = _v.Camera, Sun = _v.Sun, Seen = _frame, Born = _frame };
            s.FlatFrom = _v.FlatFrom;
            s.LitBy = _v.LitBy;
            s.Weather = _weather;
            if (_v.Air != null && _v.Air.Weather)
            {
                Vector3 way = (Vector3)CloudDirection(c.Node.N, c.Dirs);
                Condition air = _v.Air.At(way);
                s.Wind = Conditions.Along(way, air.WindE, air.WindN);
            }
            s.WindSpeed = s.Wind.Length();
            s.G = c.Dirs ? c.Node.PlaceAngle * c.Dist : Math.PI / 2 * _rp / (Side * (double)(1 << LevelOf(c.Key)));
            if (old != null && Counts(old, c.Node, c.Dirs, c.Dist))
            {
                // The lattice rides with the wind from photograph to photograph, so the same rays meet the same cloud again.
                Vector3D shift = old.Wind * (_weather - old.Weather);
                if (c.Dirs) shift -= _v.Camera - old.Ck;
                TileTravel(c.Node, shift, c.Dirs ? c.Dist : _rp, out double x, out double y);
                s.WentX = old.WentX + x;
                s.WentY = old.WentY + y;
                s.Was = old;
                if (old.Was != null) { Free(old.Was); old.Was = null; }
            }
            else if (old != null) { if (old.Was != null) { Free(old.Was); old.Was = null; } Free(old); }
            if (old != null) { s.Interval = _v.Time - old.Taken; s.Nearest = old.Nearest; s.Furthest = old.Furthest; }
            Corners(s, c.Node, c.Dirs);
            s.LayX = (float)(s.WentX - Math.Round(s.WentX));
            s.LayY = (float)(s.WentY - Math.Round(s.WentY));
            if (c.Dirs) LayAhead(s, c.Node, c.Dist);
            _shots[c.Key] = s;
            c.Node.Shot = s;
            var ask = new ShotAsk { Key = c.Key, Slot = ShotCount, Work = cost, Wrong = c.Wrong };
            Record(ref ask.Record, c.Key, c.Node, s, 1f, 0);
            _taken[ShotCount] = s;
            Shots[ShotCount++] = ask;
        }

        /// <summary>A photograph is drawn with as long as it begins no nearer than this share of where the map begins now: what it holds slides by two pixels and not one in its time.</summary>
        private const double NearerThan = 0.5;

        // S3 and S1 at a photograph's four corners, kept as places: the point S along the corner's line from the camera then.
        private void Corners(Shot s, Node n, bool dirs)
        {
            for (int k = 0; k < 4; k++)
            {
                Vector3D corner = k == 0 ? n.C0 : k == 1 ? n.C1 : k == 2 ? n.C2 : n.C3;
                Vector3D d = dirs ? corner : Vector3D.Normalize(corner * _rp - _v.Camera);
                double s3, s1;
                EndsAt(d, out s3, out s1);
                s.Ends[2 * k] = _v.Camera + d * s3;
                s.Ends[2 * k + 1] = _v.Camera + d * s1;
            }
        }

        // MapHere adds camera travel minus cloud drift when looking back into the
        // photograph. Centre its spare border on that lookup halfway to the next shot.
        private void LayAhead(Shot s, Node n, double dist)
        {
            Vector3D relative = _v.Moving;
            if (_v.Air != null) relative += _v.CameraWind - s.Wind * _v.Rate;
            TileTravel(n, relative * (0.5 * Pace * Longer), dist, out double x, out double y);
            s.LayX += (float)MathHelper.Clamp(Math.Round(x), 1 - Edge, Edge - 1);
            s.LayY += (float)MathHelper.Clamp(Math.Round(y), 1 - Edge, Edge - 1);
        }

        // Differential of MapPlaceOf at the tile centre. The cube's two angle
        // axes are not orthogonal away from face centres.
        private static void TileTravel(Node n, Vector3D shift, double distance, out double x, out double y)
        {
            int face = FaceOf(n.Key);
            double dz = Vector3D.Dot(shift, FZ[face]);
            double scale = n.Scale / (distance * Vector3D.Dot(n.N, FZ[face]));
            x = (Vector3D.Dot(shift, FX[face]) - n.A0 * dz) * scale / (1 + n.A0 * n.A0);
            y = (Vector3D.Dot(shift, FY[face]) - n.B0 * dz) * scale / (1 + n.B0 * n.B0);
        }

        private int NewTile()
        {
            if (_free.Count > 0) return _free.Pop();
            // The store is full: let go of the photograph drawn longest ago (never one drawn this frame).
            Shot worst = null;
            foreach (Shot s in _shots.Values)
                if (s.Seen < _frame && (worst == null || s.Seen < worst.Seen || s.Seen == worst.Seen && s.Key < worst.Key)) worst = s;
            if (worst == null) return -1;
            _shots.Remove(worst.Key);
            if (worst.Node.Shot == worst) worst.Node.Shot = null;
            if (worst.Was != null) { Free(worst.Was); worst.Was = null; }
            return worst.TileAt;
        }

        private void Free(Shot s) { _free.Push(s.TileAt); }

        // ---------------------------------------------------------------- the records

        private void Lay()
        {
            Count = 0;
            for (int i = 0; i < _want.Count && Count < MostLeaves; i++)
            {
                Want w = _want[i];
                int first = Count;
                try
                {
                if (w.Net) { if (w.Node.Shot != null) w.Node.Shot.Seen = _frame; continue; }     // the net is photographed and kept, not laid: it stands as an ancestor
                Shot own = w.Node.Shot;
                // (What was taken in this frame counts; what counted before is still the same photograph unless it was replaced.)
                if (own != null && (own == w.Own ? w.Good > 0 : own.Taken == _v.Time)) { Put(w.Key, w.Node, own, 0, own == w.Own ? w.Good : 1); continue; }
                // A photographed child already exists in this tree. A cache miss must
                // not allocate more nodes after the walk has used its frame budget.
                Node[] kids = w.Node.Kids;
                if (kids != null && LevelOf(w.Key) < 24)
                {
                    double all = 1;
                    for (int k = 0; k < 4 && all > 0; k++)
                    {
                        Node ch = kids[k];
                        all = ch == null ? 0 : Math.Min(all, Good(ch.Shot, ch, w.Dirs, w.Dist));
                    }
                    if (all > 0 && Count + 4 <= MostLeaves)
                    {
                        // Each remaining child needs one record before a fade can spend a second.
                        for (int k = 0; k < 4; k++) { Node ch = kids[k]; Put(ch.Key, ch, ch.Shot, 1, all, 3 - k); }
                        continue;
                    }
                }
                // The nearest ancestor that has one.
                Node a = w.Node;
                Shot got = null;
                double still = 0;
                while (a.Parent != null)
                {
                    a = a.Parent;
                    still = Good(a.Shot, a, w.Dirs, w.Dist);
                    if (still > 0) { got = a.Shot; break; }
                }
                if (got != null) { got.Seen = _frame; Drew(w.Node, got); Record(ref Leaves[Count++], w.Key, w.Node, got, 1f, 2, still); }
                else { Drew(w.Node, null); Record(ref Leaves[Count++], w.Key, w.Node, null, 1f, 3); }
                }
                finally { Ripen(w.Node, first); }
            }
        }

        // What a leaf is drawn with becomes ripe over a quarter of a second, not from one frame to the next (the near rays had it until then). One that comes into view with its
        // photograph in the store already is ripe at once. `first`: where its records begin.
        private void Ripen(Node n, int first)
        {
            if (Count <= first) return;
            bool ripe = true;
            for (int k = first; k < Count; k++) ripe &= Leaves[k].Ripe > 0;
            if (!ripe) n.RipeFrom = double.NaN;
            else if (double.IsNaN(n.RipeFrom)) n.RipeFrom = n.RipeSeen == _frame - 1 ? _v.Time : double.NegativeInfinity;
            n.RipeSeen = _frame;
            if (!ripe) { for (int k = first; k < Count; k++) Leaves[k].Ripe = 0; return; }
            double u = Math.Max(0.02, Math.Min(1, (_v.Time - Math.Max(n.RipeFrom, _liveUntil)) / RipeIn));
            if (u < 1) for (int k = first; k < Count; k++) Leaves[k].Ripe *= (float)u;
        }

        private void Put(long key, Node n, Shot s, int kind, double good, int reserve = 0)
        {
            s.Seen = _frame;
            double since = _v.Time - s.Taken;
            if (since < ComeIn && Count + 2 + reserve <= MostLeaves)
            {
                // When a coarse tile gives way to four children, keep sampling
                // that same parent during each child's first fade. It retains
                // ownership of its slot and may be evicted between frames.
                Shot prior = s.Was ?? (kind == 0 ? n.Parent?.Shot : null);
                if (prior != null)
                {
                    bool dirs = DirsOf(key);
                    double dist = dirs ? s.G / n.PlaceAngle : (n.N * _rp - _v.Camera).Length();
                    double usable = Good(prior, prior.Node, dirs, dist);
                    if (usable > 0)
                    {
                        float before = (float)((1 - since / ComeIn) * usable);
                        prior.Seen = _frame;
                        Drew(n, prior);
                        Record(ref Leaves[Count++], key, n, prior, before, prior == s.Was ? kind : 2, good);
                        Drew(n, s);
                        Record(ref Leaves[Count++], key, n, s, 1 - before, kind, good);
                        return;
                    }
                }
            }
            if (s.Was != null && since >= ComeIn) { Free(s.Was); s.Was = null; }
            Drew(n, s);
            Record(ref Leaves[Count++], key, n, s, 1f, kind, good);
        }

        // A record from the camera now. `s` null: a leaf with nothing yet (weight 0, ripe 0: the near rays draw it).
        private void Record(ref MapLeaf m, long key, Node leaf, Shot s, float weight, int kind, double good = 1)
        {
            bool dirs = DirsOf(key);
            int face = FaceOf(key), level = LevelOf(key);
            m.What = (uint)(face | level << 4 | (dirs ? 1 << 10 : 0));
            m.X = (uint)XOf(key);
            m.Y = (uint)YOf(key);
            m.LeafP0 = (Vector3)(dirs ? leaf.N : leaf.N * _rp - _v.Camera);
            m.LeafScale = (float)leaf.Scale;
            m.LeafA0 = (float)leaf.A0;
            m.LeafB0 = (float)leaf.B0;
            m.Rp = (float)_rp;
            m.Fine = (float)Math.Min(_fine, 1.4);      // (which smaller copy a place is read from goes by what the screen can show, not by how coarse the leaves are for want of time)
            m.Spare2 = 0;
            if (s == null)
            {
                m.P0 = m.From = m.Blown = m.Wind = Vector3.Zero;
                m.A0 = m.B0 = m.Scale = m.G = m.LayX = m.LayY = m.Age = 0;
                m.Weight = 0; m.Ripe = 0; m.Kind = 3; m.TileAt = 0xFFFFFFFF; m.ShotLevel = 0; m.Cut01 = m.Cut23 = m.Cut45 = m.Cut67 = 0;
                return;
            }
            Node pn = s.Node;
            int pl = LevelOf(s.Key);
            double age = _v.Time - s.Taken;
            m.P0 = (Vector3)(dirs ? pn.N : pn.N * _rp - _v.Camera);
            m.A0 = (float)pn.A0;
            m.B0 = (float)pn.B0;
            m.Scale = (float)pn.Scale;
            m.G = (float)(dirs ? pn.PlaceAngle : Math.PI / 2 * _rp / (Side * (double)(1 << pl)));
            m.LayX = s.LayX;
            m.LayY = s.LayY;
            m.From = (Vector3)(_v.Camera - s.Ck);
            m.Weight = weight;
            Vector3D blown = s.Wind * (_weather - s.Weather);
            m.Blown = (Vector3)blown;
            m.TileAt = (uint)s.TileAt;
            m.ShotLevel = (uint)pl;
            m.Age = (float)age;
            // The cut as places, seen from the camera now (the photograph's own wind carried along): 1000/S, as halves.
            if (_v.Cut)
            {
                float Inv(int i) { double l = (s.Ends[i] + blown - _v.Camera).Length(); return (float)(1000 / Math.Max(l, 1)); }
                m.Cut01 = Halves(Inv(0), Inv(1));
                m.Cut23 = Halves(Inv(2), Inv(3));
                m.Cut45 = Halves(Inv(4), Inv(5));
                m.Cut67 = Halves(Inv(6), Inv(7));
            }
            else m.Cut01 = m.Cut23 = m.Cut45 = m.Cut67 = 0;
            // (An ancestor more than one level coarser than the leaf is not ripe: its places stand four or more times wider apart than the
            // leaf wants, and laid over a deck it showed as a flat grey sheet with the near rays' cut in 16-pixel stairs above it (the gate,
            // 16 December: inside a deck's top at speed, before the map had filled). The near rays draw such a leaf until it has its own.)
            m.Ripe = kind == 2 && level - pl > 1 ? 0 : (float)good;
            m.Kind = kind;
            m.Wind = (Vector3)s.Wind;
        }

        private static uint Halves(float a, float b) => (uint)HalfOf(a) | (uint)HalfOf(b) << 16;

        /// <summary>A float as a half (round to nearest, no denormals kept), as HLSL's f32tof16 does it for these sizes.</summary>
        public static ushort HalfOf(float v)
        {
            uint bits = new Bits { F = v }.U;
            uint sign = bits >> 16 & 0x8000;
            int e = (int)(bits >> 23 & 255) - 127 + 15;
            uint m = bits & 0x7FFFFF;
            if (e <= 0) return (ushort)sign;
            if (e >= 31) return (ushort)(sign | 0x7BFF);
            uint h = sign | (uint)e << 10 | m >> 13;
            if ((m & 0x1FFF) > 0x1000 || (m & 0x1FFF) == 0x1000 && (h & 1) != 0) h++;
            return (ushort)h;
        }

        [StructLayout(LayoutKind.Explicit)] private struct Bits { [FieldOffset(0)] public float F; [FieldOffset(0)] public uint U; }

        // The first half-degree of error is already a quarter pixel in Judge.
        // Measure it across a fade, so small repeated sun steps count too.
        private bool TimeChanging(in View v, bool clockCut)
        {
            bool turned = !double.IsNaN(_sunTime) && (v.Sun - _sunStart).LengthSquared() > 0.000076154;
            if (turned || double.IsNaN(_sunTime) || v.Time - _sunTime >= RipeIn || v.Time < _sunTime)
            {
                _sunStart = v.Sun;
                _sunTime = v.Time;
            }
            if (v.Rate > 10 || turned || clockCut || (v.Jumped && _shots.Count > 0))
                _liveUntil = v.Time + RipeIn;
            return v.Time < _liveUntil;
        }

        // A step in CloudMaps.Slab can move the sphere. Ball photographs store distances from
        // that sphere, so PSFar cannot read them after it moves. Direction photographs use
        // distances from the camera. Keep those and the trees, whose geometry is on a unit sphere.
        private void ForgetShots(bool ballOnly)
        {
            // Before Choose, the sorting scratch space is free for all Tiles keys.
            int count = 0;
            foreach (Shot s in _shots.Values)
            {
                if (ballOnly && DirsOf(s.Key)) continue;
                _sortKeys[count++] = s.Key;
                s.Node.Shot = null;
                Free(s);
                if (s.Was != null) Free(s.Was);
            }
            for (int i = 0; i < count; i++) _shots.Remove(_sortKeys[i]);
        }

        /// <summary>Forgets every photograph (another planet, another depth of weather, a hot reload).</summary>
        public void Forget()
        {
            _shots.Clear();
            _nodes.Clear();
            _free.Clear();
            for (int n = Tiles - 1; n >= 0; n--) _free.Push(n);
            _split.Clear();
            _splitWas.Clear();
            _lastTime = double.NaN;
            _fineAuto = 2.8;
            _fineMost = FineMost;
            _dirLevel = -1;
            _sunTime = double.NaN;
            _liveUntil = double.NegativeInfinity;
            Live = false;
        }


        public int Stored => _shots.Count;

        // ---------------------------------------------------------------- the checks (tools/map-plan-check.ps1)

        /// <summary>
        /// The M0 proof, on the processor, one thread: (1) place to point and back in single floats against doubles within
        /// 0.0003 of a place on planets of 10, 60, 1,000 and 6,371 km, from 6, 35 and 200 km up; (2) the plan of a frame in
        /// 0.3 ms or less at 5, 9 and 34 km over the stock planet, flying at 300 m/s; (3) no leaf twice and every
        /// photograph's tile its own. Lines of text; the last one says PASSED or FAILED.
        /// </summary>
        public static string[] SelfCheck()
        {
            var said = new List<string>();
            int faults = 0;
            var ci = CultureInfo.InvariantCulture;
            void Must(bool holds, string what) { if (!holds) faults++; said.Add((holds ? "  ok     " : "  FAULT  ") + what); }

            // (1) The sums.
            var rnd = new Random(5);
            foreach (double R in new[] { 10000.0, 61140.0, 1004100.0, 6371000.0 })
                foreach (double over in new[] { 6000.0, 35000.0, 200000.0 })
                {
                    double g0 = Math.PI / 2 * R / 64;
                    int L = Math.Max(0, (int)Math.Ceiling(Math.Log(g0 / (1.4 * 0.000976 * over), 2)));
                    double worstThere = 0, worstBack = 0, worstLeaf = 0;
                    for (int n = 0; n < 3000; n++)
                    {
                        int f = rnd.Next(6), k = 1 << L, x = rnd.Next(k), y = rnd.Next(k);
                        Vector3D mid = Way(f, L, x + 0.5, y + 0.5);
                        double z = Vector3D.Dot(mid, FZ[f]), a0 = Vector3D.Dot(mid, FX[f]) / z, b0 = Vector3D.Dot(mid, FY[f]) / z, scale = 64.0 * k * 2 / Math.PI;
                        Vector3D cam = mid * (R + over) + new Vector3D(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1) * over;
                        Vector3D p0 = mid * R - cam;
                        double px = rnd.NextDouble() * 72 - 4, py = rnd.NextDouble() * 72 - 4;
                        Vector3D truth = Way(f, L, x + px / 64, y + py / 64) * R - cam;
                        double g = Math.PI / 2 * R / (64.0 * k);
                        Vector3 q = PointOfF(f, (float)a0, (float)b0, (float)scale, (Vector3)p0, (float)R, (float)px, (float)py);
                        worstThere = Math.Max(worstThere, ((Vector3D)q - truth).Length() / g);
                        Vector2 back = PlaceOfF(f, (float)a0, (float)b0, (float)scale, (Vector3)p0, (float)R, (Vector3)truth);
                        worstBack = Math.Max(worstBack, Math.Max(Math.Abs(back.X - px), Math.Abs(back.Y - py)));
                        // Doubles both ways must be exact.
                        double dx, dy;
                        PlaceOf(f, a0, b0, scale, p0, R, PointOf(f, a0, b0, scale, p0, R, px, py), out dx, out dy);
                        worstLeaf = Math.Max(worstLeaf, Math.Max(Math.Abs(dx - px), Math.Abs(dy - py)));
                    }
                    Must(worstBack <= 0.0003 && worstLeaf <= 1e-6, string.Format(ci, "planet {0,7:0} km, {1,5:0} km up, level {2,2}: point to place in floats off {3:0.00000} places, place to point off {4:0.00000}, doubles both ways {5:0.0e0}",
                        R / 1000, over / 1000, L, worstBack, worstThere, worstLeaf));
                }

            // (2) and (3) The plan, on the stock planet, flying level-ish at 300 m/s.
            foreach (bool cut in new[] { false, true })
            foreach (var h in new[] { 5000.0, 9000.0, 34000.0 })
                foreach (double down in new[] { -30.0, -60.0 })
                {
                    var plan = new MapPlan();
                    var v = StockView(h, down, 0, cut);
                    var times = new List<double>();
                    var watch = new Stopwatch();
                    int shots = 0, most = 0;
                    bool twice = false, shared = false;
                    for (int frame = 0; frame < 240; frame++)
                    {
                        v = StockView(h, down, frame / 120.0, cut);
                        watch.Restart();
                        plan.Plan(v, 30000);
                        watch.Stop();
                        if (frame >= 120) times.Add(watch.Elapsed.TotalMilliseconds);
                        shots += plan.ShotCount;
                        most = Math.Max(most, plan.Count);
                        var tiles = new HashSet<uint>();
                        for (int i = 0; i < plan.Count; i++)
                            if (plan.Leaves[i].Weight >= 1 && plan.Leaves[i].TileAt != 0xFFFFFFFF && plan.Leaves[i].Kind == 0 && !tiles.Add(plan.Leaves[i].TileAt)) shared = true;
                        var keys = new HashSet<long>();
                        for (int i = 0; i < plan.ShotCount; i++) if (!keys.Add(plan.Shots[i].Key)) twice = true;
                    }
                    times.Sort();
                    double median = times[times.Count / 2], worst = times[times.Count * 9 / 10];
                    Must(median <= 0.3, (cut ? "cut: " : "all: ") + string.Format(ci, "{0,5:0.0} km over the ball, {1:0} deg down, 300 m/s: plan {2:0.000} ms (median, nine in ten under {3:0.000}); leaves in view {4} (ball {5}, directions {6}, net {7}, level of directions {8}, of the net {9}), nodes {10}, photographs {11} in 2 s, stored {12}, empty {13:0.00}",
                        h / 1000, -down, median, worst, plan.Count, plan.BallLeaves, plan.DirectionLeaves, plan.NetLeaves, plan.DirectionLevel, plan.NetLevel, plan.Walked, shots, plan.Stored, plan.Empty) + string.Format(ci, ", fine {0:0.00}, T {1:0.00} s; last: ", plan.FineNow, plan.Pace) + plan.Phases);
                    Must(!twice && !shared, "  no leaf asked twice in a frame, no two leaves of their own on one tile");
                }

            // The five stalls on 19 December occurred just above the planner sphere.
            // Recreate their distances, pitch and detail at 4K on a fresh tree. This
            // exercises both a full ball pass and filling the last slots in the net.
            bool full = false, usedNet = false;
            foreach (var sample in new[] {
                new[] { 67.6974, -0.3588, 1.7566 }, new[] { 25.3321, 0.0364, 0.35 },
                new[] { 53.4102, 0.1824, 2.2834 }, new[] { 23.4155, -0.1555, 1.8471 },
                new[] { 7.0776, -0.0329, 2.4577 } })
            {
                var plan = new MapPlan();
                var v = StockView(sample[0], Math.Asin(sample[1]) * 180 / Math.PI, 0);
                v.Low = 59400; v.Depth = 3387.9061 * 5;
                v.Camera = Vector3D.Normalize(v.Camera) * (v.Low + 0.2 * v.Depth + sample[0]);
                v.Width = 3840; v.Height = 2160; v.TanX = v.TanY * v.Width / v.Height;
                v.Fine = sample[2];
                plan.Plan(v, 93000);
                int made = plan._madeNow, visited = plan.Walked, wanted = plan._want.Count;
                full |= plan.BallLeaves == MostLeaves;
                usedNet |= plan.NetLeaves > 0 && wanted == MostLeaves;
                bool bounded = made <= MostMade && visited >= made && visited <= 2 * MostMade && wanted <= MostLeaves &&
                    plan.Count > 0 && plan.Count <= MostLeaves;
                v.Time = 1.0 / 60;
                plan.Plan(v, 93000);
                Must(bounded && plan._madeNow <= MostMade && plan.Count > 0 && plan.Count <= MostLeaves,
                    string.Format(ci, "crossing {0:0.00} m, cold {1} visited, {2} made, {3} wanted, warm {4} visited, {5} made",
                        sample[0], visited, made, wanted, plan.Walked, plan._madeNow));
            }
            Must(full && usedNet, "crossings filled the list both before and during the net");
            // The owner's window, 3840 x 2160 at 70 degrees, the camera on the ground: the head turned by a degree and a half between two pictures of a hundred and eighteen a second. Every leaf in view that the
            // same view has when it stands must be there in the frame of the turn as well (the window is widened for a turn, and the list is no longer than MostLeaves).
            foreach (double pitch in new[] { 0.0, 20.0, 35.0, 50.0, 70.0 })
            {
                int standing = 0, lost = 0;
                double turning = 0, resting = 0;
                foreach (double heading in new[] { 0.0, 47.0, 111.0, 200.0 })
                {
                    View At(double turned, double time)
                    {
                        View w = StockView(5000, pitch, 0, true);
                        w.Camera = Vector3D.Normalize(w.Camera) * (w.Low + 200);
                        w.Width = 3840; w.Height = 2160; w.TanY = Math.Tan(35 * Math.PI / 180); w.TanX = w.TanY * 16 / 9;
                        w.Moving = Vector3D.Zero; w.Fine = 1.4; w.Time = time;
                        MatrixD about = MatrixD.CreateFromAxisAngle(Vector3D.Normalize(w.Camera), (heading + turned) * Math.PI / 180);
                        w.Ahead = Vector3D.TransformNormal(w.Ahead, about); w.Right = Vector3D.TransformNormal(w.Right, about); w.Upward = Vector3D.TransformNormal(w.Upward, about);
                        return w;
                    }

                    var plan = new MapPlan();
                    for (int n = 0; n < 30; n++) plan.Plan(At(0, n / 118.0), 93000);
                    plan.Plan(At(1.5, 30 / 118.0), 93000);
                    turning += plan._walkTicks * 1000.0 / Stopwatch.Frequency / 4;
                    var there = new HashSet<long>();
                    foreach (Want w in plan._want) if (!w.Net) there.Add(w.Key);
                    plan.Plan(At(1.5, 31 / 118.0), 93000);
                    resting += plan._walkTicks * 1000.0 / Stopwatch.Frequency / 4;
                    foreach (Want w in plan._want)
                        if (!w.Net && w.Share > 0) { standing++; if (!there.Contains(w.Key)) lost++; }
                }

                Must(lost == 0, string.Format(ci, "a quick turn of the head, looking {0:0} degrees up: {1} of {2} leaves in view are missing in the frame of the turn (the walk takes {3:0.00} ms there, {4:0.00} standing)", pitch, lost, standing, turning, resting));
            }

            // A narrow downward view used to select level 13 even for the unseen horizon.
            var nadir = new MapPlan();
            var nv = StockView(7, -90, 0, true);
            nv.Width = 3840; nv.Height = 2160; nv.TanX = nv.TanY * nv.Width / nv.Height;
            nv.Fine = 2.8;
            nadir.Plan(nv, 93000);
            Must(nadir.BallLeaves > 0 && nadir.NetLevel <= 5 && nadir._want.Count < MostLeaves &&
                nadir._want.Exists(w => w.Net && !w.Dirs) && nadir._want.Exists(w => w.Net && w.Dirs) && !nadir._cut,
                "4K straight down at 7 m keeps both background maps within the remaining slots");
            // A high-detail upward view at speed should not descend through tens of
            // thousands of directions just to reject every one at its last corner.
            var upwardPlan = new MapPlan();
            var upwardView = StockView(7, 90, 0, true);
            upwardView.Width = 3840; upwardView.Height = 2160;
            upwardView.TanX = upwardView.TanY * upwardView.Width / upwardView.Height;
            upwardView.Fine = 0.35;
            upwardPlan.Plan(upwardView, 93000);
            Must(!upwardPlan._cut && upwardPlan.DirectionLeaves == 0 && upwardPlan.Walked < MostMade,
                "near rays cover the upward 4K view before the direction tree reaches its limit");
            var limited = new MapPlan { _madeNow = MostMade, _cutAt = long.MaxValue };
            Must(!limited.CanVisit() && !limited.CanVisit() && limited.Cuts == 1, "node cap stops before the next child, counted once");
            var expired = new MapPlan { _cutAt = 0, Walked = 32 };
            Must(!expired.CanVisit() && expired.Cuts == 1, "deadline stops even a cached walk");

            Must(upwardPlan.Count != 0 || upwardPlan.ShotCount == 0, "no unwritten reserve tiles in a near-only view");

            foreach (double height in new[] { -900.0, 34000.0 })
            {
                var timePlan = new MapPlan();
                View v = StockView(height, height > 0 ? -90 : 1, 0, true);
                v.Fine = 2.8;
                v.Moving = Vector3D.Zero;
                v.WeatherTime = 100;
                timePlan.Plan(v, 200000);
                Must(timePlan.Stored > 0 && timePlan.Count > 0, "cached view before a jump at " + height);
                v.Time += 0.02;
                v.Sun = -v.Sun;
                timePlan.Plan(v, 200000);
                Must(timePlan.Live && timePlan.Stored == 0 && timePlan.Count == 0 && timePlan.ShotCount == 0,
                    "a sun jump leaves no previous lighting at " + height);
                v.Time += 0.1;
                timePlan.Plan(v, 200000);
                Must(timePlan.Live, "hold live rays through a short gap between sun steps");
                v.Time += 0.3;
                timePlan.Plan(v, 200000);
                Must(!timePlan.Live && timePlan.Stored > 0, "resume the cache after the sun settles");
                for (int i = 0; i < timePlan.Count; i++)
                    Must(timePlan.Leaves[i].Age == 0 && timePlan.Leaves[i].Ripe <= 0.021f, "fresh tiles fade in after the jump");
                v.Rate = 120;
                v.Time += 0.02;
                timePlan.Plan(v, 200000);
                Must(timePlan.Live && timePlan.Stored == 0 && timePlan.ShotCount == 0, "accelerated weather spends no atlas rays");
                v.Rate = 1;
                v.Time += 0.02;
                v.WeatherTime += 2.4;
                timePlan.Plan(v, 200000);
                Must(timePlan.Live, "last fast clock step after slowing down");
                v.Time += 0.3;
                v.WeatherTime += 0.3;
                timePlan.Plan(v, 200000);
                Must(!timePlan.Live && timePlan.Stored > 0, "normal weather rebuilds a fresh cache");
                v.Time += 0.02;
                v.WeatherTime += 5;
                timePlan.Plan(v, 200000);
                Must(timePlan.Live && timePlan.Stored == 0, "weather clock jump independent of reported speed");
            }

            var parked = new MapPlan { _weather = 12, _v = new View { Time = 10 }, _rp = 61140, _fine = 2, _w = 0.001 };
            Node edgeTile = parked.Kid(parked.NodeOf(KeyOf(true, 4, 4, 15, 0)), 1);
            var parkedShot = new Shot { Key = edgeTile.Key, Node = edgeTile, Weather = 12, Taken = 8, Wind = new Vector3D(12, 0, 0) };
            MapLeaf held = default;
            parked.Record(ref held, edgeTile.Key, edgeTile, parkedShot, 1, 0);
            Must(held.Blown == Vector3.Zero && held.Age == 2, "paused weather holds the cloud while the drawing clock advances");
            parked._weather += 0.5;
            parked.Record(ref held, edgeTile.Key, edgeTile, parkedShot, 1, 0);
            Must(held.Blown.X == 6, "only elapsed weather seconds carry the cloud");
            Vector3D shift = new Vector3D(0.5, -0.2, 0.1);
            TileTravel(edgeTile, shift, 10000, out double travelX, out double travelY);
            PlaceOf(4, edgeTile.A0, edgeTile.B0, edgeTile.Scale, edgeTile.N, 1, edgeTile.N + shift / 10000,
                out double edgeX, out double edgeY);
            Must(Math.Abs(travelX - (edgeX - 32)) < 0.0001 && Math.Abs(travelY - (edgeY - 32)) < 0.0001,
                "signed travel near a cube corner agrees with the shader lookup");
            Node coarse = edgeTile.Parent;
            coarse.Shot = new Shot { Key = coarse.Key, Node = coarse, Weather = 12.5, Taken = 9, TileAt = 4 };
            parkedShot.Taken = 10 - 0.5 * ComeIn;
            parkedShot.G = edgeTile.PlaceAngle * 10000;
            parked.Put(edgeTile.Key, edgeTile, parkedShot, 0, 1);
            Must(parked.Count == 2 && parked.Leaves[0].TileAt == 4 && Math.Abs(parked.Leaves[0].Weight - 0.5f) < 0.0001f
                && parked.Leaves[0].Weight + parked.Leaves[1].Weight == 1, "halfway through refinement the parent still contributes half");

            // A stationary camera in orbit sees both the planet and its rim. Move only the
            // slab ceiling by one stock step, then leave it still for another frame.
            var slab = new MapPlan();
            var above = StockView(34000, -90, 0, true);
            above.Fine = 2.8;
            above.Moving = Vector3D.Zero;
            for (int frame = 0; frame < 6; frame++)
            {
                above.Time = frame / 60.0;
                if (frame == 4) above.Depth *= 1.05;
                slab.Plan(above, 200000);
                if (frame < 3) continue;
                int oldBall = 0, oldDirs = 0;
                for (int i = 0; i < slab.Count; i++)
                {
                    if (slab.Leaves[i].Age <= 0) continue;
                    if ((slab.Leaves[i].What & 1024) == 0) oldBall++;
                    else oldDirs++;
                }
                Must(oldDirs > 0 && (frame == 4 ? oldBall == 0 : oldBall > 0),
                    "sphere " + slab.Rp.ToString("0", ci) + " m, earlier records: " + oldBall + " ball, " + oldDirs + " directions");
            }

            // A missing parent can be drawn from four children, all halfway through a fade.
            // Only the spare records may be spent on the children's older photographs.
            var crowded = new MapPlan { _w = 0.001, _v = new View { Time = ComeIn * 0.5 } };
            Node parent = crowded.NodeOf(KeyOf(true, 4, 5, 16, 16));
            for (int k = 0; k < 4; k++)
            {
                Node child = crowded.Kid(parent, k);
                var old = new Shot { Key = child.Key, Node = child, TileAt = k + 4, Taken = -1 };
                child.Shot = new Shot { Key = child.Key, Node = child, TileAt = k, Was = old, G = child.PlaceAngle * 10000 };
            }
            var blank = new Want { Node = new Node() };
            for (int room = 4; room <= 8; room++)
            {
                crowded._want.Clear();
                while (crowded._want.Count < MostLeaves - room) crowded._want.Add(blank);
                crowded._want.Add(new Want { Key = parent.Key, Node = parent, Dirs = true, Dist = 10000 });
                crowded.Lay();
                var weights = new float[4];
                for (int i = MostLeaves - room; i < crowded.Count; i++)
                    weights[crowded.Leaves[i].TileAt & 3] += crowded.Leaves[i].Weight;
                Must(crowded.Count == MostLeaves && Array.TrueForAll(weights, w => w == 1f),
                    "four children keep full coverage while fading with " + room + " records left");
            }

            // Reproject the outer ray of a 10 km cloud as MapHere does. The camera
            // travels 50 m relative to the cloud on each axis between photographs.
            foreach (int sign in new[] { -1, 1 })
            {
                var moving = new MapPlan { Pace = 0.75 };
                moving._v.Moving = new Vector3D(sign, -sign, 0) * (50.0 / moving.Pace);
                const int face = 4; // +Z, with tile axes +X and +Y
                Node tile = moving.NodeOf(KeyOf(true, face, 5, 16, 16));
                var photo = new Shot { Key = tile.Key };
                moving.LayAhead(photo, tile, 10000);
                double x = sign > 0 ? Side - 0.5 : 0.5;
                Vector3D ray = PointOf(face, tile.A0, tile.B0, tile.Scale, tile.N, 1, x, Side - x);
                Vector3D previous = Vector3D.Normalize(ray * 10000 + moving._v.Moving * moving.Pace);
                PlaceOf(face, tile.A0, tile.B0, tile.Scale, tile.N, 1, previous, out double px, out double py);
                px += Edge - photo.LayX;
                py += Edge - photo.LayY;
                Must(px >= 0.5 && px <= Tile - 0.5 && py >= 0.5 && py <= Tile - 0.5,
                    "directional tile keeps the reprojected corner inside its border, motion sign " + sign);
            }

            // No motion or elapsed time to make a fresh photograph stale. A change in fade alone should queue a
            // replacement without discarding the usable image while its successor waits for the normal work budget.
            var orbit = StockView(90000, -90, 0);
            orbit.FlatFrom = CloudMaps.FarFade((float)orbit.Low, 1f).X;
            var still = new MapPlan { _v = orbit, _rp = orbit.Low + 0.2 * orbit.Depth, _w = 2 * orbit.TanY / orbit.Height };
            var leaf = new Node { N = Vector3D.Normalize(orbit.Camera) };
            var shot = new Shot { Ck = orbit.Camera, Sun = orbit.Sun, G = 100, FlatFrom = orbit.FlatFrom };
            double fresh = still.Judge(shot, leaf, false, 90000, out _);
            still._v.FlatFrom = CloudMaps.FarFade((float)orbit.Low, 2f).X;
            double stale = still.Judge(shot, leaf, false, 90000, out double kept);
            Must(fresh <= Wanted && stale > Wanted && kept == 1.0, "changing the flat-cloud fade in orbit schedules a replacement and keeps the old image until then");

            // A camera 107 km up on a 60 km world looks through the former fade band at the limb.
            // Keep the last numeric position distinct and invalidate the cache in both directions.
            var numeric = CloudMaps.FarFade(60000f, 1.99f);
            var off = CloudMaps.FarFade(60000f, 2f);
            double limb = Math.Sqrt(167000.0 * 167000.0 - 60000.0 * 60000.0);
            Must(numeric.X < limb && limb < numeric.Y && off.X > limb && off.Y > off.X && !float.IsInfinity(off.Y),
                "maximum removes distance flattening at the limb while 1.99 still fades");
            shot.FlatFrom = off.X;
            still._v.FlatFrom = numeric.X;
            Must(still.Judge(shot, leaf, false, 90000, out _) > Wanted,
                "turning distance flattening back on refreshes old photographs");
            var paler = new MapPlan { _v = orbit, _rp = still._rp, _w = still._w };
            var asLit = new Shot { Ck = orbit.Camera, Sun = orbit.Sun, G = 100, FlatFrom = orbit.FlatFrom };
            paler._v.LitBy = 1;
            Must(still.Judge(shot, leaf, false, 90000, out _) > Wanted && paler.Judge(asLit, leaf, false, 90000, out double lit) > Wanted && lit == 1.0,
                "changing how cloud is lit schedules a replacement and keeps the old image until then");

            Must(Sky.WeatherPixelStep(1920, 1080) == 2 && Sky.WeatherPixelStep(2560, 1440) == 2 &&
                Sky.WeatherPixelStep(3840, 2160) == 3 && Sky.WeatherPixelStep(3841, 2161) == 3 &&
                Sky.WeatherPixelStep(2160, 3840) == 3, "at UHD use a steady grid for shadow and rain");
            FineCheck(Must);
            Must(!LightLattice.MayWait(false, false, 0, true) &&
                !LightLattice.MayWait(false, false, 1, false) &&
                !LightLattice.MayWait(false, true, 1, true) &&
                LightLattice.MayWait(true, false, 0, true) &&
                LightLattice.MayWait(false, false, 1, true), "new points, first edits and links must not wait");
            foreach (int budget in new[] { 1433, 14336, 24260, 57344 })
            {
                int owed = 0, total = 0;
                bool conserved = true;
                for (int i = 0; i < 256; i++)
                {
                    var load = (CloudMaps.Load)((i / 3) % 5);
                    int deferred = LightLattice.Reserve(budget, owed, load);
                    conserved &= deferred >= 0 && deferred <= budget / 2 && (owed == 0 || deferred == 0);
                    total += budget + owed - deferred;
                    owed = deferred;
                    conserved &= total + owed == (i + 1) * budget;
                }
                Must(LightLattice.Reserve(budget, 0, CloudMaps.Load.FineBeforeSecond) == budget / 4 &&
                    LightLattice.Reserve(budget, budget / 4, CloudMaps.Load.Second) == 0 &&
                    LightLattice.Reserve(budget, 0, CloudMaps.Load.Second) == budget / 2 &&
                    LightLattice.Reserve(budget, budget / 2, CloudMaps.Load.Fine) == 0,
                    "balance consecutive detailed maps without delaying any repayment");
                Must(conserved, "repay lighting budget on the next turn at " + budget + " points");
            }
            GoneCheck(Must, said);
            ShareCheck(Must);
            FastCheck(Must);

            said.Add(faults == 0 ? "MAP PLAN CHECK PASSED" : "MAP PLAN CHECK FAILED (" + faults + ")");
            return said.ToArray();
        }

        // ---------------------------------------------------------------- the checks of the innermost cloud map's turns (CloudMaps.CanReuseFine, CanSplitFine; 21 December 2026)

        // As they were until 21 December 2026, to say what has changed.
        private static bool OldReuseFine(int turn, bool same, double age, double rate, float moveSquared, float half, double preparation)
        {
            bool middle = turn == 4;
            float limit = (middle ? 0.5f : 1f) * half / 512;
            return (middle || (turn & 3) == 2) && same && age >= 0.0 && age <= 0.1 && (!middle || age - preparation <= 0.065) && rate >= 0.0 && rate <= 1.001 && moveSquared <= limit * limit;
        }

        private static bool OldSplitFine(int target, bool same, double dt, double rate, float travelSquared, float climb, float half)
        {
            float reach = half / 32f;
            return (target == 0 || target == 4 || target == 6) && same && dt >= 0 && dt <= 0.025 && rate >= 0 && rate <= 1.001 && travelSquared <= reach * reach && Math.Abs(climb) <= half / 512;
        }

        // (Checks.) The turns of CloudMaps.Run for the innermost square alone, sixty seconds at `fps` frames a second (a fifth uneven either way, by a fixed rule), the weather's
        // clock at `rate`, the camera going `speed` m/s level. `draws`: how often it is drawn in eight frames; `whole`: how many of those in one piece; `oldest`: the oldest it
        // was shown, weather's seconds; `thrown`: first halves drawn and thrown away.
        private static void FineTurns(bool old, double fps, double rate, double speed, out double draws, out double whole, out double oldest, out int thrown)
        {
            const float half = 3200f;
            int turn = 0, cooldown = 0, preparedTurn = -1, count = 0, wholes = 0, frames = 0;
            bool pending = false;
            double clock = 0, drawn = 0, published = 0, prepared = 0, place = 0, middle = 0, drawnPlace = 0, preparedPlace = 0;
            uint chance = 20261221;
            oldest = 0; thrown = 0;
            for (double time = 0; time < 60;)
            {
                chance = chance * 1664525u + 1013904223u;
                double passed = (1.0 + 0.2 * ((chance >> 8 & 0xFFFF) / 32768.0 - 1.0)) / fps, dt = passed * rate;
                time += passed; clock += dt; place += speed * passed; frames++;
                turn = (turn + 1) % 8;
                int next = (turn + 1) % 8;
                bool due = (turn & 1) == 0, prepare = false, finish;
                if (cooldown > 0) cooldown--;
                double age = clock - drawn;
                float moved = (float)((place - drawnPlace) * (place - drawnPlace));
                // (Place moves the square when the camera is a thirty-second of its half width from its middle.)
                bool held = Math.Abs(place - middle) <= half / 32;
                if (old)
                {
                    if (OldReuseFine(turn, true, age, rate, moved, half, published - drawn)) due = false;
                    if ((next & 1) == 0 && !OldReuseFine(next, true, age + dt, rate, moved, half, published - drawn))
                        prepare = cooldown == 0 && !OldReuseFine(next, true, age, rate, moved, half, published - drawn) && OldSplitFine(next, true, dt, rate, (float)(speed * passed * speed * passed), 0, half);
                    finish = due && pending && preparedTurn == turn && OldSplitFine(turn, true, dt, rate, (float)((place - preparedPlace) * (place - preparedPlace)), 0, half) && Math.Abs(place - middle) <= half / 32;
                }
                else
                {
                    bool waiting = pending && preparedTurn == turn;
                    if (!waiting && CloudMaps.CanReuseFine(turn, held, age, dt, 0, half)) due = false;
                    if ((next & 1) == 0 && !CloudMaps.CanReuseFine(next, held, age + dt, dt, 0, half))
                        prepare = cooldown == 0 && CloudMaps.CanSplitFine(next, true, dt, (float)(speed * passed * speed * passed), 0, half);
                    finish = due && pending && preparedTurn == turn && CloudMaps.CanSplitFine(turn, true, dt, (float)((place - preparedPlace) * (place - preparedPlace)), 0, half) && held;
                }
                if (pending && !finish) { cooldown = 8; thrown++; }
                pending = false;
                if (due)
                {
                    oldest = Math.Max(oldest, age);
                    if (finish) drawn = prepared;
                    else { drawn = clock; wholes++; if (!held) middle = place; }
                    drawnPlace = finish ? preparedPlace : place;
                    published = clock;
                    count++;
                }
                else if (prepare) { pending = true; preparedTurn = next; prepared = clock; preparedPlace = place; }
            }
            draws = count * 8.0 / frames;
            whole = wholes * 8.0 / frames;
        }

        private static void FineCheck(Action<bool, string> Must)
        {
            var ci = CultureInfo.InvariantCulture;
            // The rule itself.
            bool odd = true;
            for (int turn = 1; turn < 8; turn += 2) odd &= !CloudMaps.CanReuseFine(turn, true, 0.01, 0.01, 0f, 3200f);
            Must(odd && CloudMaps.CanReuseFine(0, true, 0.12, 0.02, 0f, 3200f) && !CloudMaps.CanReuseFine(0, true, 0.13, 0.02, 0f, 3200f)
                && CloudMaps.CanReuseFine(4, true, 0.17, 0.02, 0f, 3200f) && CloudMaps.CanReuseFine(6, true, 0.17, 0.02, 0f, 3200f) && CloudMaps.CanReuseFine(2, true, 0.17, 0.02, 0f, 3200f)
                && !CloudMaps.CanReuseFine(4, true, 0.18, 0.02, 0f, 3200f) && !CloudMaps.CanReuseFine(2, true, 0.18, 0.02, 0f, 3200f),
                "the innermost square keeps on its turn while it is no more than 0.175 s of the weather old, and on turn 0 only if it will still be so on turn 2");
            Must(!CloudMaps.CanReuseFine(6, false, 0.05, 0.02, 0f, 3200f) && !CloudMaps.CanReuseFine(6, true, -0.01, 0.02, 0f, 3200f) && !CloudMaps.CanReuseFine(6, true, 0.05, -0.02, 0f, 3200f)
                && !CloudMaps.CanReuseFine(6, true, double.NaN, 0.02, 0f, 3200f) && !CloudMaps.CanReuseFine(0, true, 0.05, 0.1, 0f, 3200f)
                && CloudMaps.CanReuseFine(6, true, 0.05, 0.02, 100f, 3200f) && !CloudMaps.CanReuseFine(6, true, 0.05, 0.02, -101f, 3200f) && !CloudMaps.CanReuseFine(6, true, 0.05, 0.02, 51f, 1600f),
                "changed inputs, a moved square, a clock gone back, a fast clock and a climb of over a thirty-second of its half width draw it again");
            Must(CloudMaps.CanSplitFine(0, true, 0.0125, 0f, 0f, 3200f) && CloudMaps.CanSplitFine(4, true, 0.1, 10000f, 100f, 3200f) && CloudMaps.CanSplitFine(6, true, 0.04, 625f, -2f, 3200f)
                && !CloudMaps.CanSplitFine(0, false, 0.0125, 0f, 0f, 3200f) && !CloudMaps.CanSplitFine(0, true, -0.01, 0f, 0f, 3200f) && !CloudMaps.CanSplitFine(0, true, 0.101, 0f, 0f, 3200f)
                && !CloudMaps.CanSplitFine(0, true, 0.0125, 10001f, 0f, 3200f) && !CloudMaps.CanSplitFine(0, true, 0.0125, 0f, -101f, 3200f)
                && !CloudMaps.CanSplitFine(2, true, 0.0125, 0f, 0f, 3200f) && !CloudMaps.CanSplitFine(1, true, 0.0125, 0f, 0f, 3200f),
                "half of it is drawn ahead only on light outer turns with matching inputs, bounded motion and a forward step of a tenth of a second at the most");

            // The turns at the frame rates of play, the weather at 1x.
            bool fewer = true, young = true, halves = true, kept = true;
            foreach (double fps in new[] { 120.0, 80, 60, 52, 40, 32, 25 })
            {
                FineTurns(true, fps, 1, 0, out double was, out double wholeWas, out double oldestWas, out int thrownWas);
                FineTurns(false, fps, 1, 0, out double now, out double whole, out double oldest, out int thrown);
                fewer &= now <= was + 0.01 && (fps > 61 || fps < 39 || now <= was - 0.4);
                young &= oldest <= CloudMaps.FineAge + 2.5 / fps;
                halves &= whole <= 0.1 * now + 0.02 && thrown == 0;
                Must(true, string.Format(ci, "{0:0} frames a second: drawn {1:0.00} times in eight frames (it was {2:0.00}), of those in one piece {3:0.00} ({4:0.00}), shown at most {5:0.000} s old ({6:0.000}), first halves thrown away in a minute {7} ({8})",
                    fps, now, was, whole, wholeWas, oldest, oldestWas, thrown, thrownWas));
            }
            Must(fewer, "from 40 to 60 frames a second the innermost square is drawn at least 0.4 times less in eight frames, and at no rate more often than before");
            Must(young && halves, "it is never shown over 0.175 s and two frames old, nearly always in two halves, and no half is thrown away");
            // In flight, and with the clock fast or stopped.
            FineTurns(true, 52, 1, 200, out double flownWas, out _, out _, out _);
            FineTurns(false, 52, 1, 200, out double flown, out _, out double flownOldest, out _);
            FineTurns(false, 52, 5, 0, out double fast, out _, out double fastOldest, out _);
            FineTurns(false, 52, 0, 0, out double stopped, out _, out _, out _);
            kept &= flown <= 1.5 && flownWas >= 3.5 && flownOldest <= CloudMaps.FineAge + 2.5 / 52 && fast >= 3.4 && fastOldest <= CloudMaps.FineAge + 2.5 * 5 / 52 && stopped <= 0.01;
            Must(kept, string.Format(ci, "at 200 m/s, 52 frames a second: drawn {0:0.00} times in eight frames (it was {1:0.00}), at most {2:0.000} s old; the clock at 5x: {3:0.00} times, at most {4:0.000} s of the weather old; stopped: {5:0.00}",
                flown, flownWas, flownOldest, fast, fastOldest, stopped));

        }

        // ---------------------------------------------------------------- the checks of the leaves in fast flight (21 December 2026; the flights of 641ef70, copy night-far)

        // (Checks.) Eight seconds of level flight at the owner's window with the cut in force and the map given today's whole share (it is lifted at such speeds). No card:
        // every photograph asked for counts as taken. Over the last four seconds: the share of the view given back to the near rays, the leaves that pass between the map
        // and the near rays a frame (ripe in one frame and not in the next, or the other way), the share of leaves with nothing, the widest and the narrowest `fine`; and
        // `finer`: how often `fine` went down in a frame in which over a tenth of the leaves in view were empty.
        private static void FlownFast(double height, double speed, double pitch, double fps, double work, double fast, double emptyMost, out double back, out double flips, out double empty, out double fineMost, out double fineLeast, out int finer)
        {
            double keptFast = FineFast, keptEmpty = EmptyMost;
            FineFast = fast; EmptyMost = emptyMost;
            try
            {
                var plan = new MapPlan();
                var ripe = new Dictionary<ulong, bool>();
                var now = new Dictionary<ulong, bool>();
                back = flips = empty = 0; fineMost = 0; fineLeast = 99; finer = 0;
                double was = 0, emptyWas = 0;
                int frames = (int)(8 * fps), half = frames / 2;
                for (int frame = 0; frame < frames; frame++)
                {
                    View v = StockView(height, pitch, frame / fps, true, speed);
                    v.Width = 3840; v.Height = 2160; v.TanX = v.TanY * v.Width / v.Height;
                    plan.Plan(v, work);
                    now.Clear();
                    for (int i = 0; i < plan.Count; i++)
                    {
                        ulong id = (ulong)plan.Leaves[i].What << 44 | (ulong)plan.Leaves[i].X << 22 | plan.Leaves[i].Y;
                        now[id] = (now.TryGetValue(id, out bool r) && r) || plan.Leaves[i].Ripe >= 0.5f;
                    }
                    if (frame >= half)
                    {
                        foreach (var leaf in now)
                            if (ripe.TryGetValue(leaf.Key, out bool before) && before != leaf.Value) flips += 1.0 / (frames - half);
                        back += plan.GivenBack / (frames - half);
                        empty += plan.Empty / (frames - half);
                        fineMost = Math.Max(fineMost, plan.FineNow); fineLeast = Math.Min(fineLeast, plan.FineNow);
                    }
                    // (`fine` of a frame was settled in the frame before, by what was empty then.)
                    if (frame > 1 && emptyWas > 0.1 && plan.FineNow < was - 1e-9) finer++;
                    was = plan.FineNow;
                    emptyWas = plan.Empty;
                    ripe.Clear();
                    foreach (var leaf in now) ripe[leaf.Key] = leaf.Value;
                }
            }
            finally { FineFast = keptFast; EmptyMost = keptEmpty; }
        }

        private static void FastCheck(Action<bool, string> Must)
        {
            var ci = CultureInfo.InvariantCulture;
            // (Height over the ball, speed, degrees up or down, frames a second, the map's work a frame: today's whole share at 60 frames a second, and half the lid's two
            // thirds at 45, as where the near rays have much to do. The last number: 1 where the leaves were at their coarsest and the map still did not keep up.)
            bool never = true, noWorse = true, better = true;
            foreach (var flight in new[] {
                new[] { 9000.0, 150, -30, 60, 133700, 0 }, new[] { 9000.0, 600, -30, 60, 133700, 0 }, new[] { 9000.0, 1500, -30, 45, 89000, 0 }, new[] { 9000.0, 3000, -30, 45, 89000, 0 },
                new[] { 34000.0, 3000, -30, 45, 89000, 0 }, new[] { 34000.0, 20000, -30, 45, 89000, 1 },
                new[] { -840.0, 100, 4, 60, 133700, 1 }, new[] { -840.0, 300, 4, 45, 89000, 1 }, new[] { 300.0, 300, -5, 45, 89000, 1 }, new[] { 2000.0, 600, -10, 45, 89000, 1 } })
            {
                FlownFast(flight[0], flight[1], flight[2], flight[3], flight[4], 1, 2, out double backWas, out double flipsWas, out double emptyWas, out double mostWas, out double leastWas, out int finerWas);
                FlownFast(flight[0], flight[1], flight[2], flight[3], flight[4], 2, 0.1, out double back, out double flips, out double empty, out double most, out double least, out int finer);
                never &= finer == 0;
                noWorse &= back <= backWas + 0.02;
                if (flight[5] > 0) better &= back <= 0.7 * backWas && flips <= flipsWas;
                else if (flight[1] <= 150) noWorse &= most <= 2.8 && Math.Abs(back - backWas) <= 0.002;
                Must(true, string.Format(ci, "{0:0.0} km over the ball at {1:0} m/s, 3840 x 2160: given back {2:0.000} (it was {3:0.000}), leaves passing over a frame {4:0.0} ({5:0.0}), empty {6:0.000} ({7:0.000}), fine {8:0.00} to {9:0.00} ({10:0.00} to {11:0.00}), made finer while empty {12} times ({13})",
                    flight[0] / 1000, flight[1], back, backWas, flips, flipsWas, empty, emptyWas, least, most, leastWas, mostWas, finer, finerWas));
            }
            Must(never, "the leaves are never made finer while over a tenth of those in view are empty");
            Must(better, "where the leaves were at their coarsest and the map did not keep up, under three quarters as much of the view is given back and fewer leaves pass over");
            Must(noWorse, "elsewhere no more is given back than before (within 0.02); at 150 m/s nothing changes");

            // After such a flight the leaves come back to what they were: 100 m/s under the ball for six seconds, then at rest.
            {
                var plan = new MapPlan();
                int flown = 0, rested = 0;
                double coarsest = 0;
                Vector3D stop = Vector3D.Zero;
                for (int frame = 0; frame < 1500; frame++)
                {
                    View v = StockView(-840, 4, Math.Min(frame, 360) / 60.0, true, 100);
                    v.Time = frame / 60.0;
                    v.Width = 3840; v.Height = 2160; v.TanX = v.TanY * v.Width / v.Height;
                    if (frame > 360) v.Moving = Vector3D.Zero;
                    plan.Plan(v, 133700);
                    if (frame == 360) flown = plan.DirectionLevel;
                    if (frame <= 360) coarsest = Math.Max(coarsest, plan.FineNow);
                    rested = plan.DirectionLevel;
                }
                Must(coarsest > 2.8 && rested == 5 && plan.FineNow <= 2.8 && plan.Empty == 0,
                    string.Format(ci, "100 m/s under the ball: fine to {0:0.00}, directions at level {1}; at rest again level {2}, fine {3:0.00}, no leaf empty", coarsest, flown, rested, plan.FineNow));
            }
        }

        // ---------------------------------------------------------------- the checks of the map's share (21 December 2026)

        private static void ShareCheck(Action<bool, string> Must)
        {
            var ci = CultureInfo.InvariantCulture;
            // The share itself: at the owner's 3840 x 2160 no more than at the window the lid was measured at, for the same view (the near rays' work goes by the pixels).
            double lidMeasured = DrawContract.Lid(1, 2740, 1434), lidOwner = DrawContract.Lid(1, 3840, 2160), by = 3840.0 * 2160 / (2740.0 * 1434);
            bool same = true, lifts = true, small = true;
            foreach (double near in new[] { 0.0, 25000.0, 60000.0, 120000.0 })
                foreach (bool filling in new[] { false, true })
                {
                    double measured = DrawContract.MapWork(lidMeasured, near, filling, 2740.0 * 1434, 0), owner = DrawContract.MapWork(lidOwner, near * by, filling, 3840.0 * 2160, 0);
                    double today = DrawContract.MapWork(lidOwner, near * by, filling, 3840.0 * 2160, 1);
                    same &= Math.Abs(owner - measured) <= 0.02 * measured;
                    lifts &= Math.Abs(today - by * measured) <= 0.02 * today && DrawContract.MapWork(lidOwner, near * by, filling, 3840.0 * 2160, 0.5) > owner;
                    // (A window no bigger than the measured one has what it had.)
                    small &= DrawContract.MapWork(lidMeasured, near, filling, 2740.0 * 1434, 0) == DrawContract.MapWork(lidMeasured, near, filling, 2740.0 * 1434, 1)
                        && DrawContract.MapWork(DrawContract.Lid(1, 1920, 1080), near, filling, 1920.0 * 1080, 0) == DrawContract.MapWork(DrawContract.Lid(1, 1920, 1080), near, filling, 1920.0 * 1080, 1);
                }
            Must(same, string.Format(ci, "the map's share at 3840 x 2160 is the measured window's while nothing presses: {0:0} work where it was {1:0}",
                DrawContract.MapWork(lidOwner, 25000 * by, false, 3840.0 * 2160, 0), DrawContract.MapWork(lidOwner, 25000 * by, false, 3840.0 * 2160, 1)));
            Must(lifts && small, "lifted it is today's share; at the measured window and under it nothing changes");
            Must(DrawContract.MapLift(0, 7, 8, 0.08) == 0 && DrawContract.MapLift(0.05, 0, 0, 0) == 1 && DrawContract.MapLift(0, 30, 0, 0) == 1 && DrawContract.MapLift(0, 0, 30, 0) == 1
                && DrawContract.MapLift(0, 0, 0, 0.31) == 1 && DrawContract.MapLift(0.01, 12, 12, 0.12) > 0 && DrawContract.MapLift(0.01, 12, 12, 0.12) < 0.25,
                "walking and looking round slowly with the map full leaves the share alone; empty leaves, a fast camera, a quick turn or clearly wrong photographs waiting lift it");

            // The plan with that share, at the owner's window under a deck, the weather's clock running (1x, as in play).
            double stood = GoneWalk(0, true, 700, false, false, 1, false, 0, out double e0, out _, out _, out _, out double oldStood);
            double stoodCapped = GoneWalk(0, true, 700, false, false, 1, true, 0, out double e1, out _, out _, out double liftStood, out double oldCapped);
            double walked = GoneWalk(5, true, 700, false, false, 1, false, 0, out double e2, out _, out _, out _, out double oldWalked);
            double walkedCapped = GoneWalk(5, true, 700, false, false, 1, true, 0, out double e3, out _, out _, out double liftWalked, out double oldWalkedCapped);
            double towers = GoneWalk(5, true, 700, false, true, 1, true, 0, out double e4, out _, out _, out double liftTowers, out _);
            double turned = GoneWalk(0, true, 700, false, false, 1, true, 40, out double e5, out _, out _, out double liftTurned, out _);
            Must(stoodCapped <= 11.0 && walkedCapped <= 0.75 * 23 && e1 <= e0 + 0.001 && e3 <= e2 + 0.001 && oldCapped <= 2.2 * Math.Max(oldStood, 1.0),
                string.Format(ci, "clock at 1x under a deck, 3840 x 2160: standing {0:0.0} photographs a frame (uncapped {1:0.0}), the oldest in view {2:0.00} s ({3:0.00}), lift {4:0.00}; walking 5 m/s {5:0.0} ({6:0.0}), oldest {7:0.00} s ({8:0.00}), lift {9:0.00}; no leaf empty",
                    stoodCapped, stood, oldCapped, oldStood, liftStood, walkedCapped, walked, oldWalkedCapped, oldWalked, liftWalked));
            Must(liftTowers > 0.9 && towers >= 0.9 * 23 && liftTurned > 0.99,
                string.Format(ci, "towers before far cloud everywhere while walking lift the share (lift {0:0.00}, {1:0.0} photographs a frame); so does a turn of 40 degrees a second (lift {2:0.00}, {3:0.0} a frame, empty {4:0.000})",
                    liftTowers, towers, liftTurned, turned, e5));
        }

        // ---------------------------------------------------------------- the checks of Gone (21 December 2026)

        /// <summary>
        /// (Checks.) The drawing's own lookup (PSFar and MapHere of CloudDrawMap.hlsl) done in doubles on a made-up sky, in the plane through the photograph's camera, the
        /// camera now and the leaf's middle. `depth`: how far off the cloud stands at each of a tile's 72 places, seen from the photograph's camera (m). The camera has gone
        /// `aside` metres across the leaf's middle line and `along` metres along it. For every quarter of a pixel of the leaf: the middle distance is read at the pixel's own
        /// place, the photograph is looked up where cloud at that distance on the pixel's line stood, and what it holds there is put on the screen at the pixel. Returns how
        /// far, in pixels of `w` radians, the worst of what is put stands from the direction it is truly in now. `bound`: what Gone says of it. `edge`: how many places past
        /// the tile's last whole place a lookup went (under nothing: none did).
        /// </summary>
        internal static double GoneModel(double[] depth, double placeAngle, double aside, double along, double w, out double bound, out double edge)
        {
            double Depth(double p)
            {
                p = Math.Max(0.5, Math.Min(Tile - 0.5, p)) - 0.5;
                int i = Math.Min((int)p, Tile - 2);
                return depth[i] + (depth[i + 1] - depth[i]) * (p - i);
            }
            double nearest = double.MaxValue, furthest = 0, worst = 0;
            foreach (double d in depth) { nearest = Math.Min(nearest, d); furthest = Math.Max(furthest, d); }
            // (As Judge gives it to Gone: across the middle's line, and across the corners' by as much as they stand off it.)
            bound = (Math.Abs(aside) + 0.5 * Tile * placeAngle * Math.Abs(along)) * (1 / nearest - 1 / furthest) / w;
            edge = double.NegativeInfinity;
            for (double p = Edge; p <= Edge + Side; p += 0.25 * w / placeAngle)
            {
                double pixel = (p - 0.5 * Tile) * placeAngle, s = Depth(p);
                double q = 0.5 * Tile + Math.Atan2(aside + s * Math.Sin(pixel), along + s * Math.Cos(pixel)) / placeAngle;
                edge = Math.Max(edge, Math.Max(0.5 - q, q - (Tile - 0.5)));
                double there = (Math.Max(0.5, Math.Min(Tile - 0.5, q)) - 0.5 * Tile) * placeAngle, d = Depth(q);
                double truly = Math.Atan2(d * Math.Sin(there) - aside, d * Math.Cos(there) - along);
                worst = Math.Max(worst, Math.Abs(truly - pixel) / w);
            }
            return worst;
        }

        private static void GoneCheck(Action<bool, string> Must, List<string> said)
        {
            var ci = CultureInfo.InvariantCulture;
            // The owner's window: 3840 x 2160, 70 degrees down; directions at level 5.
            double w = 2 * Math.Tan(35 * Math.PI / 180) / 2160, pa = Math.PI / 2 / (Side * 32.0);
            var rnd = new Random(21);
            // (1) What is left wrong after the drawing's own lookup is never more than Gone says, on skies of four kinds; and how much it is.
            var skies = new List<KeyValuePair<string, double[]>>();
            double[] Sky(Func<int, double> at) { var d = new double[Tile]; for (int i = 0; i < Tile; i++) d[i] = at(i); return d; }
            skies.Add(new KeyValuePair<string, double[]>("a deck 700 m up seen from below, 10 degrees up", Sky(i => 700 / Math.Sin(10 * Math.PI / 180 + (i + 0.5 - 0.5 * Tile) * pa))));
            skies.Add(new KeyValuePair<string, double[]>("the same deck 30 degrees up", Sky(i => 700 / Math.Sin(30 * Math.PI / 180 + (i + 0.5 - 0.5 * Tile) * pa))));
            skies.Add(new KeyValuePair<string, double[]>("a lumpy bank 9 km off", Sky(i => 9000 + 150 * Math.Sin(i * 0.9) + 80 * Math.Sin(i * 2.3 + 1))));
            skies.Add(new KeyValuePair<string, double[]>("a tower 1.5 km off before a bank at 12 km", Sky(i => i >= 26 && i < 44 ? 1500 + 3 * (i - 26) : 12000)));
            skies.Add(new KeyValuePair<string, double[]>("bodies at random, 1.2 to 30 km", null));
            bool within = true, deckKeeps = true, towerAsked = true;
            foreach (var sky in skies)
            {
                double worstShare = 0, atOld = 0, atNew = 0, metres = 0;
                for (int n = 0; n < (sky.Value == null ? 400 : 1); n++)
                {
                    double[] depth = sky.Value;
                    if (depth == null)
                    {
                        depth = new double[Tile];
                        double here = 1200 * Math.Pow(25, rnd.NextDouble());
                        for (int i = 0; i < Tile; i++) { if (rnd.Next(9) == 0) here = 1200 * Math.Pow(25, rnd.NextDouble()); depth[i] = here * (1 + 0.01 * rnd.NextDouble()); }
                    }
                    foreach (double gone in new[] { 0.1, 0.4, 1, 2.5, 6, 15, 40 })
                        foreach (double turn in new[] { 0.0, 0.5, 1.0, -0.7 })
                        {
                            double aside = gone * Math.Cos(turn * Math.PI / 2), along = gone * Math.Sin(turn * Math.PI / 2);
                            double left = GoneModel(depth, pa, aside, along, w, out double bound, out double edge);
                            // (Only while no lookup has left the tile: past that the photograph is asked for by its edge, below.)
                            if (edge > 0) continue;
                            if (left > bound * 1.02 + 0.004) within = false;
                            if (bound > 0.05) worstShare = Math.Max(worstShare, left / bound);
                        }
                    // How far the camera may go aside before Gone asks for it (a third of a pixel), and what is truly wrong then; and what was wrong when it was asked for before (0.044 of a place at 7.3 km: 0.25 m).
                    double near = double.MaxValue, far = 0;
                    foreach (double d in depth) { near = Math.Min(near, d); far = Math.Max(far, d); }
                    // (By what is left wrong, or by the nearest cloud's slide coming within a place and a half of the edge: whichever is first.)
                    metres = Math.Min(Wanted * w / (1 / near - 1 / far), (2.5 + 1.5 * Wanted / 32) * pa * near);
                    atNew = Math.Max(atNew, GoneModel(depth, pa, metres, 0, w, out _, out _));
                    atOld = Math.Max(atOld, GoneModel(depth, pa, Wanted / 8 * pa * 7280, 0, w, out _, out _));
                }
                said.Add(string.Format(ci, "         {0}: asked for after {1:0.00} m aside ({2:0.00} m before), {3:0.000} px truly wrong then ({4:0.000} before); at most {5:0.00} of what Gone says",
                    sky.Key, metres, Wanted / 8 * pa * 7280, atNew, atOld, worstShare));
                if (atNew > Wanted * 1.02) within = false;
                if (sky.Key.StartsWith("a deck") && metres < 1.0) deckKeeps = false;
                if (sky.Key.StartsWith("a tower") && metres > 0.45) towerAsked = false;
            }
            Must(within, "what the drawing's lookup leaves wrong is never more than Gone reckons, and under a third of a pixel when the photograph is asked for");
            Must(deckKeeps && towerAsked, "a deck from below keeps for over a metre of walking; a tower before far cloud is asked for as soon as before");

            // (2) The edge: while the nearest cloud has slid less than 3.5 places on, no lookup leaves the tile; Gone asks before that (from 2.5).
            {
                double[] deck = skies[1].Value;
                double nearest = double.MaxValue;
                foreach (double d in deck) nearest = Math.Min(nearest, d);
                GoneModel(deck, pa, 3.4 * pa * nearest, 0, w, out _, out double inside);
                GoneModel(deck, pa, 4.3 * pa * nearest, 0, w, out _, out double outside);
                Must(inside <= 0 && outside > 0, string.Format(ci, "the lookup stays in the tile while the nearest cloud has slid 3.4 places ({0:0.00}), and leaves it at 4.3 ({1:0.00})", inside, outside));
            }

            // (3) Judge itself, at the owner's window from under the ball: a photograph of a far bank is left alone after 0.45 m (it was asked for), one with a tower before far
            // cloud is asked for as before, one the card has not told of exactly as before, and all of them once the nearest cloud nears the edge.
            {
                View v = StockView(-840, 4, 0, true);
                v.Width = 3840; v.Height = 2160; v.TanX = v.TanY * v.Width / v.Height;
                v.Moving = Vector3D.Zero; v.Rate = 0; v.WeatherTime = 50;
                var plan = new MapPlan { _v = v, _rp = v.Low + 0.2 * v.Depth, _top = v.Low + v.Depth, _r = v.Camera.Length(), _w = 2 * v.TanY / v.Height, _weather = 50, _frame = 9 };
                LeafOf(Vector3D.Normalize(v.Ahead + v.Upward * 0.05), 5, out int face, out int lx, out int ly);
                Node leaf = plan.NodeOf(KeyOf(true, face, 5, lx, ly));
                const double dist = 7280;
                Shot Photo(double nearest, double furthest)
                {
                    var s = new Shot { Key = leaf.Key, Node = leaf, Ck = v.Camera, Sun = v.Sun, Weather = 50, G = leaf.PlaceAngle * dist, Nearest = nearest, Furthest = furthest, Untold = double.IsNaN(nearest) };
                    plan.Corners(s, leaf, true);
                    return s;
                }
                foreach (Node other in plan.RoundOf(leaf)) other.Shot = new Shot { Key = other.Key, Node = other, Nearest = 1 / 9000.0, Seen = 9, Untold = false };
                Vector3D aside = Vector3D.Normalize(Vector3D.Cross(leaf.N, v.Camera));
                double Wrong(Shot s, double metres, bool old)
                {
                    plan._v.Camera = v.Camera + aside * metres;
                    plan._frame++;      // (the leaves round it are asked again)
                    foreach (Node other in plan.RoundOf(leaf)) if (other.Shot != null) other.Shot.Seen = plan._frame;
                    TestGoneOld = old;
                    try { return plan.Judge(s, leaf, true, dist, out _); }
                    finally { TestGoneOld = false; plan._v.Camera = v.Camera; }
                }
                Shot bank = Photo(1 / 9000.0, 1 / 10500.0), tower = Photo(1 / 1500.0, 1 / 20000.0), untold = Photo(double.NaN, 0), none = Photo(0, 0);
                double bankNew = Wrong(bank, 0.45, false), bankOld = Wrong(bank, 0.45, true), towerNew = Wrong(tower, 0.45, false), towerOld = Wrong(tower, 0.45, true);
                Must(bankOld > Wanted && bankNew <= Wanted && Wrong(none, 0.45, false) <= Wanted,
                    string.Format(ci, "0.45 m aside: a far bank's photograph is left alone ({0:0.000} px wrong; it was asked for at {1:0.000})", bankNew, bankOld));
                Must(towerNew > Wanted && towerNew <= towerOld && Wrong(untold, 0.45, false) == Wrong(untold, 0.45, true) && Wrong(untold, 0.45, true) == bankOld,
                    string.Format(ci, "0.45 m aside: a tower before far cloud is still asked for ({0:0.000} px, {1:0.000} before), and a photograph not told of as before", towerNew, towerOld));
                // (The bank 9 km off slides 2.5 places after 17 m; what is 7.3 km off as reckoned after 14 m.)
                Must(Wrong(bank, 12, false) <= Wanted && Wrong(bank, 19, false) > 2 && Wrong(none, 12, false) <= Wanted && Wrong(none, 19, false) > 2,
                    string.Format(ci, "a far bank's photograph is asked for when its cloud nears the tile's edge: {0:0.000} px wrong after 12 m, {1:0.0} after 19 m", Wrong(bank, 12, false), Wrong(bank, 19, false)));
                // (Cloud 1.2 km off in a leaf beside it comes over the edge six times sooner.)
                plan.RoundOf(leaf)[3].Shot.Nearest = 1 / 1200.0;
                double beside = Wrong(bank, 4, false);
                plan.RoundOf(leaf)[3].Shot = null;
                Must(beside > 2 && Wrong(bank, 0.45, false) <= Wanted && Wrong(bank, 4, false) > Wanted,
                    string.Format(ci, "near cloud in the leaf beside it, or a leaf beside it with no photograph, ends it sooner ({0:0.0} px after 4 m)", beside));
            }

            // (4) The plan under a deck at the owner's window, the weather's clock stopped, walking: photographs a frame as it was and as it is.
            foreach (double deck in new[] { 700.0, 2500.0 })
                foreach (double speed in new[] { 2.0, 5.0 })
                    foreach (bool sideways in new[] { true, false })
                    {
                        if (deck > 700 && (speed < 5 || !sideways)) continue;
                        double before = GoneWalk(speed, sideways, deck, true, false, out double emptyBefore, out _, out double msBefore), after = GoneWalk(speed, sideways, deck, false, false, out double emptyAfter, out int told, out double msAfter);
                        double towers = GoneWalk(speed, sideways, deck, false, true, out _, out _);
                        Must(after <= 0.4 * before && emptyAfter <= emptyBefore + 0.001 && towers >= 0.9 * before && told > 300,
                            string.Format(ci, "walking {0:0} m/s {1} under a deck {8:0} m up, 3840 x 2160, clock stopped: {2:0.0} photographs a frame (it was {3:0.0}); with towers before far cloud everywhere {4:0.0}; empty {5:0.000} ({6:0.000}); {7} told of; the plan {9:0.00} ms a frame ({10:0.00})",
                                speed, sideways ? "sideways" : "ahead", after, before, towers, emptyAfter, emptyBefore, told, deck, msAfter, msBefore));
                    }
        }

        // (Checks.) Ten seconds of walking under a deck `deckUp` metres over the camera, the weather's clock stopped; the card's answers are made up here from the deck's own
        // distances (or, `towers`, a body 1.3 times as far as the map begins in every photograph, before cloud 30 km off) and told five frames late, as in the game.
        // Returns the photographs a frame over the last four seconds.
        private static double GoneWalk(double speed, bool sideways, double deckUp, bool old, bool towers, out double empty, out int told) => GoneWalk(speed, sideways, deckUp, old, towers, out empty, out told, out _);

        private static double GoneWalk(double speed, bool sideways, double deckUp, bool old, bool towers, out double empty, out int told, out double planMs) =>
            GoneWalk(speed, sideways, deckUp, old, towers, 0, false, 0, out empty, out told, out planMs, out _, out _);

        // (`rate`: the weather's clock runs at this many seconds a second. `capped`: the map is given what CloudDraw.Govern gives it at 3840 x 2160, the measured window's
        // share unless something lifts it; `turn`: the camera turns at this many degrees a second. `lifted`: the mean lift; `oldest`: the oldest photograph of its own that a
        // leaf in view was drawn with, seconds.)
        private static double GoneWalk(double speed, bool sideways, double deckUp, bool old, bool towers, double rate, bool capped, double turn, out double empty, out int told, out double planMs, out double lifted, out double oldest)
        {
            TestGoneOld = old;
            try
            {
                var plan = new MapPlan();
                View at = StockView(-840, 4, 0, true);
                Vector3D up = Vector3D.Normalize(at.Camera), east = Vector3D.Normalize(Vector3D.Cross(at.Ahead, up)), north = Vector3D.Cross(up, east);
                Vector3D way = sideways ? east : north, start = at.Camera;
                double deck = start.Length() + deckUp;
                var late = new Queue<KeyValuePair<long, uint[]>>();
                int shots = 0;
                long ticks = 0;
                empty = 0;
                lifted = oldest = 0;
                double lift = 1, full = 23 * Cost(7280) + 1, measured = full * Math.Min(1.0, DrawContract.LidPixels / (3840.0 * 2160.0));
                Vector3D ahead0 = at.Ahead, right0 = at.Right;
                for (int frame = 0; frame < 600; frame++)
                {
                    View v = at;
                    v.Width = 3840; v.Height = 2160; v.TanX = v.TanY * v.Width / v.Height;
                    v.Time = frame / 60.0; v.WeatherTime = 50 + rate * v.Time; v.Rate = rate;
                    if (turn != 0)
                    {
                        double a = turn * v.Time * Math.PI / 180;
                        v.Ahead = ahead0 * Math.Cos(a) + right0 * Math.Sin(a);
                        v.Right = right0 * Math.Cos(a) - ahead0 * Math.Sin(a);
                    }
                    v.Camera = start + way * (speed * v.Time);
                    v.Moving = way * speed;
                    if (late.Count > 4) { var answer = late.Dequeue(); plan.Told(answer.Key, answer.Value); }
                    // (What takes 23 photographs a frame: as many as were taken walking at the home base, 21 December 2026. Capped: as Govern does it.)
                    if (capped && frame > 0)
                        lift = Math.Max(DrawContract.MapLift(plan.Empty, speed, Math.Abs(turn), plan.Urgent / measured / 60.0), lift - 2.0 / 60.0);
                    plan.Plan(v, capped ? measured + (full - measured) * lift : full);
                    plan.Kept(frame, true);
                    var words = new uint[3 * MostShots];
                    for (int i = 0; i < plan.ShotCount; i++)
                    {
                        long key = plan.Shots[i].Key;
                        words[3 * i + 2] = plan.Shots[i].Record.TileAt + 1;
                        if (!DirsOf(key)) continue;
                        // Where the lines of the tile's corners (with its edge) and middle meet the deck from the camera; none where they go down.
                        double nearest = double.MaxValue, furthest = 0, r = v.Camera.Length();
                        Vector3D here = v.Camera / r;
                        for (int c = 0; c < 5; c++)
                        {
                            Vector3D d = Way(FaceOf(key), LevelOf(key), XOf(key) + (c == 4 ? 0.5 : (c & 1) * 1.125 - 0.0625), YOf(key) + (c == 4 ? 0.5 : (c >> 1) * 1.125 - 0.0625));
                            double b = Vector3D.Dot(here, d) * r, t = -b + Math.Sqrt(Math.Max(0, b * b - r * r + deck * deck));
                            if (b <= 0) { nearest = double.MaxValue; furthest = 0; break; }
                            nearest = Math.Min(nearest, t); furthest = Math.Max(furthest, t + 200);
                        }
                        Ends(v.Camera, Way(FaceOf(key), LevelOf(key), XOf(key) + 0.5, YOf(key) + 0.5), plan._rp, plan._w, v.Moving, plan.Pace, v.Rate, v.Slide, v.Fixed, out double s3, out double s1);
                        if (furthest <= s3) continue;       // (all of it nearer than the map begins: the photograph holds nothing)
                        nearest = Math.Max(nearest, 0.8 * s1);
                        if (towers) { nearest = 1.3 * s3; furthest = 30000; }
                        furthest = Math.Max(furthest, nearest);
                        words[3 * i] = new Bits { F = (float)(1000 / nearest) }.U;
                        words[3 * i + 1] = new Bits { F = (float)furthest }.U;
                    }
                    late.Enqueue(new KeyValuePair<long, uint[]>(frame, words));
                    if (frame >= 360)
                    {
                        shots += plan.ShotCount; empty = Math.Max(empty, plan.Empty); ticks += plan._walkTicks + plan._chooseTicks + plan._recordsTicks; lifted += lift / 240.0;
                        foreach (Want w in plan._want)
                            if (!w.Net && w.Share > 0 && w.Node.Shot != null) oldest = Math.Max(oldest, v.Time - w.Node.Shot.Taken);
                    }
                }
                told = plan.Known;
                planMs = ticks * 1000.0 / Stopwatch.Frequency / 240.0;
                return shots / 240.0;
            }
            finally { TestGoneOld = false; }
        }

        // The stock planet (low ground 60 km, weather 5,700 m deep), the owner's window, a camera at a height flying north at 300 m/s.
        private static View StockView(double height, double downDeg, double time, bool cut = false, double speed = 300)
        {
            double low = 60000, rp = low + 0.2 * 5700;
            Vector3D up = Vector3D.Normalize(new Vector3D(0.48, 0.31, 0.82)), east = Vector3D.Normalize(Vector3D.Cross(new Vector3D(0, 0, 1), up)), north = Vector3D.Cross(up, east);
            Vector3D at = up * (rp + height) + north * (speed * time);
            up = Vector3D.Normalize(at);
            north = Vector3D.Normalize(Vector3D.Cross(up, east));
            double a = downDeg * Math.PI / 180;
            Vector3D ahead = north * Math.Cos(a) + up * Math.Sin(a), upward = up * Math.Cos(a) - north * Math.Sin(a);
            double tanY = Math.Tan(35 * Math.PI / 180), tanX = tanY * 2740 / 1434.0;
            return new View
            {
                Camera = at, Ahead = ahead, Right = Vector3D.Cross(ahead, upward), Upward = upward, Sun = Vector3D.Normalize(new Vector3D(0.4, 0.7, 0.3)),
                TanX = tanX, TanY = tanY, Width = 2740, Height = 1434, Low = low, Depth = 5700, Time = time, Rate = 1, Moving = north * speed, Slide = 1, Cut = cut,
            };
        }
    }
}
