using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    // CARVING. The carved map: how much snow may lie at the most over each place that something has gone through, and what is heaped beside it (Shaders\Snow3dCarve.hlsl does it). Owner: that part.
    //
    // Each frame: the map goes on with the camera (tiles that leave are read back late and kept, those that come in are laid again: SnowDeepCarve.Kept.cs); it is brought over when the frame of measure is
    // laid anew; what has fallen fills it; then each of Moved(frame), as many as fit, and Done for each; those that do not fit come first in the next frame, and are carved
    // over all of the way they have gone by then. Things that touch each other are carved together, in one field: what several of them write is then
    // never lost. What has changed is told with SnowDeep.Touched(low, high, 0, TellTo): never 7, or the depth would make its map anew.
    internal static partial class SnowDeepCarve
    {
        internal const int Cells = 1024, Slices = 4, TileCells = 32, TellTo = 6;
        internal static float Cell(int slice) => 0.04f * (1 << slice);

        private const int Tiles = Cells / TileCells;
        private const float Walls = 0.24f, Bank = 0.55f;    // metres that a wall leans at the most, and that what is pushed away spreads (Snow3dCarve.hlsl: BANK)
        private const int FieldMost = 720;                  // cells of a field each way: larger things have wider cells, up to those of the coarsest slice
        private const int LotsMost = Cells * Cells / 64;    // lots of 8 by 8 cells in the picture of the fields, and in one slice
        private const int WorkMost = (1 + Slices) * LotsMost, LooksMost = 2048;     // (what one group alone can come to: a ship over the camera covers the fields and all four slices)
        private const int FillEach = 48;                    // tiles a frame

        // A tile of 32 by 32 cells of one slice. One that has nothing in it is nothing on the card everywhere: so nothing has to be cleared where nobody has been.
        private struct Tile
        {
            public bool Has, Changed;       // something is in it; something that has not been kept yet
            public Vector2I At;
            public float High;              // about how high the ground is there, frame metres
            public double Filled, When;     // how much had come down by then; when it was last changed
        }

        private static readonly Tile[][] Held = { new Tile[Tiles * Tiles], new Tile[Tiles * Tiles], new Tile[Tiles * Tiles], new Tile[Tiles * Tiles] };
        private static readonly Vector2I[] Window = new Vector2I[Slices];
        private static SnowFrame _by;               // the frame by whose measure the map lies
        private static double _clock;
        private static float _mostThen = -1f;

        private static Texture2D _map, _first, _second;
        private static UnorderedAccessView _mapInto, _firstInto, _secondInto, _wentInto;
        private static RenderTargetView _firstDrawn;
        private static ShaderResourceView _firstFrom, _secondFrom, _thingsFrom, _fieldsFrom, _workFrom, _bonesFrom;
        private static Buffer _things, _fields, _work, _bones, _went, _numbersNow, _tell, _one;
        private static ComputeShader _under, _across, _along, _into, _spread, _bank, _clear, _fill, _finer, _kept, _anew, _hole;
        private static VertexShader _skinVertex, _boneVertex;
        private static PixelShader _skinPixel, _edgePixel, _bonePixel;
        private static GeometryShader _edges;
        private static InputLayout _layout;
        private static BlendState _least;
        private static RasterizerState _whole;
        private static SamplerState _round, _clamped;

        [StructLayout(LayoutKind.Sequential)] private struct OneThing { public Vector4I At, First; public Vector4 Way, About, Box; }
        [StructLayout(LayoutKind.Sequential)] private struct OneField { public Vector4I At, First; public Vector4 How; public Vector4I To; }
        [StructLayout(LayoutKind.Sequential)] private struct OneBone { public Vector4 A, B, At; }
        [StructLayout(LayoutKind.Sequential)] private struct OneDrawn { public Matrix Now; public Vector4 At; }
        [StructLayout(LayoutKind.Sequential)] private struct Told { public Vector4I First0, First1, First2, First3, Was0, Was1, Was2, Was3; public Matrix Back; public Vector4I Work; }

        private static readonly OneThing[] ToThings = new OneThing[ThingsMost];
        private static readonly OneField[] ToFields = new OneField[ThingsMost];
        private static readonly Vector4I[] ToWork = new Vector4I[WorkMost];
        private static readonly OneBone[] ToBones = new OneBone[LooksMost];
        private static int _workMany;
        private static Told _told;
        private static bool _bound;

        // Things that are carved together, by rectangles that touch.
        private sealed class Group
        {
            public Vector2 Low, High;               // where they are and were, frame metres
            public float Deep;                      // the lowest of them
            public readonly List<int> Of = new List<int>();
            public int Waited;                      // frames that the one of them has waited that has waited longest
            public float U;                         // metres to a cell of its field
            public int To;                          // the slice it goes to first
            public Vector4I At;                     // its field
            public Vector2I First, Into;            // first cells: of the field, of the map
        }

        private static readonly List<Group> Groups = new List<Group>(), SpareGroups = new List<Group>();
        internal static int GroupsLast, WorkLast, ThingsLast, WaitLast, FilledLast;      // for the status and the checks
        internal static bool TestReady;                                                 // (a check has put maps of its own in the place of the ground and the depth)

        internal static Action<string> TestMark;                                        // (a check times the steps by it: called on the drawing thread when what is named has been handed to the card)

        private static bool GroundThere => TestReady || SnowDeepStubs.Squares_ || SnowDeepGround.Ready && SnowDeepLies.Ready;

        private static void Carve(Device device, DeviceContext context, SnowFrame frame)
        {
            _clock += frame.Seconds;
            Count(frame);
            bool brought = TakeBrought();
            if (brought && _map != null && _by != null)
                KeptAnew(_by, true);
            if (_map == null)
            {
                CarveSet given = System.Threading.Volatile.Read(ref _given);
                if ((given == null || given.Many == 0) && Holes.Count == 0 && (KeptMany == 0 || _mostThen < 0.004f))
                    return;
                Make(device, context);
            }

            _workMany = 0;
            _bound = false;
            FilledLast = GroupsLast = WorkLast = ThingsLast = WaitLast = 0;
            ReadBack(context, frame);
            // (Over a new frame of measure it can only be brought once the ground is known by it. Until then the sheet is drawn by the old one; what moves meanwhile has a longer way to go.)
            if (!GroundThere)
                return;
            if (_by == null || _by.Laid != frame.Laid)
                Anew(context, frame);
            _by = frame;
            Follow(context, frame);
            TestMark?.Invoke("follow");
            FillUp(context, frame);
            if (Holes.Count > 0)
                Hollow(context, frame);
            TestMark?.Invoke("fill");
            List<CarveBody> moved = Moved(frame);
            if (moved.Count > 0)
                Carved(context, frame, moved);
            KeepQuiet(context, frame);
            TestMark?.Invoke("keep");
            if (_bound)
            {
                SnowDeep.Unbind(context.ComputeShader);
                _bound = false;
            }

            WorkLast = _workMany;
        }

        // ---- holes where something stood ---------------------------------------------------------------------------------

        private struct Hole { public Vector2 Low, High; public ShaderResourceView Stands; }
        private static readonly List<Hole> Holes = new List<Hole>();
        private static readonly List<Vector4I> ToHollow = new List<Vector4I>();

        /// <summary>
        /// What covered the snow between these (frame metres) is gone, and there is a hole. `stands`: how much is left in it, as the depth remembers it (R32_UINT, laid out as SnowLiesAt; the cells whose top byte
        /// is 3: metres without the dial in the rest). True: it is carved in this very frame, with walls as a trail has them, and is the carved map's from the next one on: snow that falls and blows in fills it.
        /// False: not now (nothing is carved, or the ground is not known yet). Drawing thread, inside SnowDeep.Step, before the carving's own turn. It costs something in this one frame only.
        /// </summary>
        internal static bool Emptied(Vector2 low, Vector2 high) => Emptied(low, high, SnowDeepLies.StandsView);

        internal static bool Emptied(Vector2 low, Vector2 high, ShaderResourceView stands)
        {
            if (stands == null || !On && !TestReady && !SnowDeepStubs.Squares_ || !GroundThere)
                return false;
            Holes.Add(new Hole { Low = low - 0.3f, High = high + 0.3f, Stands = stands });
            return true;
        }

        private static void Hollow(DeviceContext context, SnowFrame frame)
        {
            foreach (Hole one in Holes)
            {
                ToHollow.Clear();
                for (int k = 0; k < Slices; k++)
                {
                    if (!Meets(k, one.Low, one.High))
                        continue;
                    float wide = Cell(k) * TileCells;
                    Vector2I low = Vector2I.Max(new Vector2I((int)Math.Floor(one.Low.X / wide), (int)Math.Floor(one.Low.Y / wide)), Window[k]), high = Vector2I.Min(new Vector2I((int)Math.Floor(one.High.X / wide), (int)Math.Floor(one.High.Y / wide)), Window[k] + new Vector2I(Tiles - 1, Tiles - 1));
                    for (int y = low.Y; y <= high.Y; y++)
                        for (int x = low.X; x <= high.X; x++)
                        {
                            var at = new Vector2I(x, y);
                            ref Tile tile = ref Slot(k, at);
                            if (!tile.Has)
                                tile = new Tile { Has = true, At = at, High = frame.Eye.Z, Filled = Filled };
                            tile.Changed = true;
                            tile.When = _clock;
                            ToHollow.Add(new Vector4I(x, y, k, Bits(frame.Depth)));
                        }
                }

                if (ToHollow.Count == 0)
                    continue;
                Ready(context, frame);
                context.ComputeShader.SetShaderResource(12, one.Stands);
                RunTiles(context, frame, _hole, ToHollow);
                context.ComputeShader.SetShaderResource(12, null);
                SnowDeep.Touched(one.Low, one.High, 0, TellTo);
            }

            Holes.Clear();
        }

        // How much snow has come: as the prints count it (SnowDeepPrints.Kept.cs, Fill), by which they grow shallower. What falls raises the snow round about by as much, so the trail has to rise by twice that.
        private static void Count(SnowFrame frame)
        {
            float most = SnowDeepLies.Most;
            if (_mostThen >= 0f && most > _mostThen)
                Filled += 2f * Math.Min(most - _mostThen, 0.004f * Math.Max(frame.Seconds, 0.001f));
            _mostThen = most;
            var numbers = new SnowNumbers();
            SnowDeepPrints.Fill(ref numbers, frame);
            Filled += 0.00008 * numbers.Wind.Z * numbers.Wind.Z * frame.Seconds;
        }

        // ---- the window on the world ---------------------------------------------------------------------------------

        private static Vector2I WindowAt(SnowFrame frame, int k) => new Vector2I((int)Math.Floor(frame.Eye.X / (Cell(k) * TileCells) + 0.5) - Tiles / 2, (int)Math.Floor(frame.Eye.Y / (Cell(k) * TileCells) + 0.5) - Tiles / 2);
        private static bool InWindow(int k, Vector2I tile) => tile.X >= Window[k].X && tile.Y >= Window[k].Y && tile.X < Window[k].X + Tiles && tile.Y < Window[k].Y + Tiles;
        private static ref Tile Slot(int k, Vector2I tile) => ref Held[k][(tile.X & (Tiles - 1)) + Tiles * (tile.Y & (Tiles - 1))];
        private static bool HasAt(int k, Vector2I tile) { ref Tile one = ref Slot(k, tile); return one.Has && one.At == tile; }

        private static readonly List<Vector4I> ToClear = new List<Vector4I>();
        private static readonly List<Vector4I>[] ToFiner = { new List<Vector4I>(), new List<Vector4I>(), new List<Vector4I>() };

        // The camera has gone on: what leaves is kept, what comes in is laid from what was kept, or from the coarser slice, or is cleared if something else was in its place.
        private static void Follow(DeviceContext context, SnowFrame frame)
        {
            bool went = false, wide_ = _keptWait;
            for (int k = 0; k < Slices; k++)
                if (WindowAt(frame, k) != Window[k])
                {
                    went = true;
                    wide_ |= k > 0;
                }

            if (!went && !_keptWait)
                return;
            ToClear.Clear();
            for (int k = Slices - 1; k >= 0; k--)
            {
                Vector2I was = Window[k], now = WindowAt(frame, k);
                if (k < 3)
                    ToFiner[k].Clear();
                if (was == now)
                    continue;
                Window[k] = now;
                for (int n = 0; n < Tiles * Tiles; n++)
                {
                    ref Tile one = ref Held[k][n];
                    if (!one.Has || InWindow(k, one.At))
                        continue;
                    if (k == 1 && one.Changed)
                        Keep(context, frame, ref one);
                    // (Whatever tile has its place now.)
                    int x = now.X + (n % Tiles - now.X & (Tiles - 1)), y = now.Y + (n / Tiles - now.Y & (Tiles - 1));
                    ToClear.Add(new Vector4I(x, y, k, 0));
                    one = default;
                }

                if (k == 3)
                    continue;
                for (int y = now.Y; y < now.Y + Tiles; y++)
                    for (int x = now.X; x < now.X + Tiles; x++)
                    {
                        if (x >= was.X && y >= was.Y && x < was.X + Tiles && y < was.Y + Tiles)
                        {
                            x = was.X + Tiles - 1;
                            continue;
                        }

                        var over = new Vector2I(x >> 1, y >> 1);
                        if (!HasAt(k + 1, over) && !(k == 0 && KeptComes(over)))
                            continue;
                        ToFiner[k].Add(new Vector4I(x, y, k, 0));
                    }
            }

            if (ToClear.Count > 0)
                RunTiles(context, frame, _clear, ToClear);
            // (Those that are kept, whole, before the finer ones are taken from the coarser. Where one is laid the coarser slice has nothing to say: it is the same, only wider.)
            // (The finest slice has none of its own: when only that has gone on there is nothing to look for.)
            if (wide_)
                LayKept(context, frame);
            for (int k = 2; k >= 0; k--)
            {
                List<Vector4I> tiles = ToFiner[k];
                int many = 0;
                for (int n = 0; n < tiles.Count; n++)
                {
                    var at = new Vector2I(tiles[n].X, tiles[n].Y);
                    if (k > 0 && HasAt(k, at) || !HasAt(k + 1, new Vector2I(at.X >> 1, at.Y >> 1)))
                        continue;
                    ref Tile from = ref Slot(k + 1, new Vector2I(at.X >> 1, at.Y >> 1));
                    Slot(k, at) = new Tile { Has = true, At = at, High = from.High, Filled = from.Filled, When = _clock };
                    tiles[many++] = tiles[n];
                }

                tiles.RemoveRange(many, tiles.Count - many);
                if (many > 0)
                    RunTiles(context, frame, _finer, tiles);
                tiles.Clear();
            }
        }

        // New snow and what the wind brings, a tile at a time once 4 mm are due.
        private static readonly List<Vector4I> ToFill = new List<Vector4I>();
        private static int _fillFrom;
        private static void FillUp(DeviceContext context, SnowFrame frame)
        {
            if (Filled < _fillNext)
                return;
            ToFill.Clear();
            bool more = false;
            for (int n = 0; n < Slices * Tiles * Tiles; n++)
            {
                int at = (_fillFrom + n) % (Slices * Tiles * Tiles), k = at / (Tiles * Tiles);
                ref Tile one = ref Held[k][at % (Tiles * Tiles)];
                if (!one.Has || Filled - one.Filled < 0.004)
                    continue;
                if (ToFill.Count >= FillEach)
                {
                    more = true;
                    _fillFrom = at;
                    break;
                }

                ToFill.Add(new Vector4I(one.At.X, one.At.Y, k, Bits((float)(Filled - one.Filled))));
                one.Filled = Filled;
                float wide = Cell(k) * TileCells;
                SnowDeep.Touched(new Vector2(one.At.X, one.At.Y) * wide, new Vector2(one.At.X + 1, one.At.Y + 1) * wide, k == 0 ? 0 : 3 + k, 3 + k);
            }

            if (!more)
                _fillNext = Filled + 0.0005;
            FilledLast = ToFill.Count;
            if (ToFill.Count > 0)
                RunTiles(context, frame, _fill, ToFill);
        }

        private static double _fillNext;

        private static int Bits(float v) => BitConverter.ToInt32(BitConverter.GetBytes(v), 0);

        // The frame of measure has been laid anew: every slice is worked over from where it lay, in this same frame.
        private static readonly List<Vector4I> ToAnew = new List<Vector4I>();
        private static void Anew(DeviceContext context, SnowFrame frame)
        {
            SnowFrame old = _by;
            if (old == null || old.Planet != frame.Planet)
            {
                // (Nothing yet, or another world: what was there is let go of; what is kept knows its own place.)
                ToClear.Clear();
                for (int k = 0; k < Slices; k++)
                {
                    Window[k] = WindowAt(frame, k);
                    for (int n = 0; n < Tiles * Tiles; n++)
                    {
                        ref Tile one = ref Held[k][n];
                        if (one.Has)
                            ToClear.Add(new Vector4I(Window[k].X + (n % Tiles - Window[k].X & (Tiles - 1)), Window[k].Y + (n / Tiles - Window[k].Y & (Tiles - 1)), k, 0));
                        one = default;
                    }
                }

                if (ToClear.Count > 0)
                    RunTiles(context, frame, _clear, ToClear);
                KeptAnew(frame, true);
                return;
            }

            var was = new Vector2I[Slices];
            var had = new List<Tile>[Slices];
            for (int k = 0; k < Slices; k++)
            {
                was[k] = Window[k];
                Window[k] = WindowAt(frame, k);
                had[k] = new List<Tile>();
                ToAnew.Clear();
                for (int n = 0; n < Tiles * Tiles; n++)
                    if (Held[k][n].Has)
                    {
                        had[k].Add(Held[k][n]);
                        // (What lay there is gone, whatever comes in its place.)
                        ToAnew.Add(new Vector4I(Window[k].X + (n % Tiles - Window[k].X & (Tiles - 1)), Window[k].Y + (n / Tiles - Window[k].Y & (Tiles - 1)), k, Bits(Held[k][n].High)));
                        Held[k][n] = default;
                    }

                if (had[k].Count == 0)
                    continue;
                float wide = Cell(k) * TileCells;
                foreach (Tile one in had[k])
                {
                    Vector2 low = new Vector2(1e9f), high = new Vector2(-1e9f);
                    float up = 0f;
                    for (int c = 0; c < 4; c++)
                    {
                        Vector3 at = frame.In(old.Out(new Vector3((one.At.X + (c & 1)) * wide, (one.At.Y + (c >> 1)) * wide, one.High)));
                        low = Vector2.Min(low, new Vector2(at.X, at.Y));
                        high = Vector2.Max(high, new Vector2(at.X, at.Y));
                        up += 0.25f * at.Z;
                    }

                    for (int y = (int)Math.Floor((low.Y - 0.1f) / wide); y <= (int)Math.Floor((high.Y + 0.1f) / wide); y++)
                        for (int x = (int)Math.Floor((low.X - 0.1f) / wide); x <= (int)Math.Floor((high.X + 0.1f) / wide); x++)
                        {
                            var at = new Vector2I(x, y);
                            if (!InWindow(k, at))
                                continue;
                            ref Tile to = ref Slot(k, at);
                            if (!to.Has)
                            {
                                to = new Tile { Has = true, At = at, High = up, Filled = one.Filled, When = one.When };
                                ToAnew.Add(new Vector4I(x, y, k, Bits(up)));
                            }

                            to.Changed |= one.Changed;
                        }
                }

                // (One that is both in the list twice is worked twice, the same.)
                context.ComputeShader.SetUnorderedAccessView(0, null);
                context.ComputeShader.SetShaderResource(11, null);
                context.CopySubresourceRegion(_map, k, null, _second, 0);
                _told.Was0 = Four(was[0], true); _told.Was1 = Four(was[1], true); _told.Was2 = Four(was[2], true); _told.Was3 = Four(was[3], true);
                Vector3 x_ = old.WayIn(frame.East), y_ = old.WayIn(frame.North), z_ = old.WayIn(frame.Up), o = old.In(frame.Origin);
                _told.Back = new Matrix(x_.X, x_.Y, x_.Z, 0f, y_.X, y_.Y, y_.Z, 0f, z_.X, z_.Y, z_.Z, 0f, o.X, o.Y, o.Z, 1f);
                _bound = false;
                RunTiles(context, frame, _anew, ToAnew);
            }

            KeptAnew(frame, false);
        }

        private static Vector4I Four(Vector2I v, bool there) => new Vector4I(v.X, v.Y, there ? 1 : 0, 0);

        // ---- things -------------------------------------------------------------------------------------------------

        private static readonly Vector2[] NowLow = new Vector2[ThingsMost], NowHigh = new Vector2[ThingsMost];

        private static void Carved(DeviceContext context, SnowFrame frame, List<CarveBody> moved)
        {
            // Those that touch go together. (Past what the banks and the walls of each reach.)
            foreach (Group old in Groups)
                SpareGroups.Add(old);
            Groups.Clear();
            const float margin = Walls + Bank + 0.05f;
            float reach = Cells * Cell(3) * 0.46f;
            for (int n = 0; n < moved.Count; n++)
            {
                CarveBody one = moved[n];
                Vector2 low = new Vector2(one.Low.X, one.Low.Y), high = new Vector2(one.High.X, one.High.Y), eye = new Vector2(frame.Eye.X, frame.Eye.Y);
                if (low.X > eye.X + reach || low.Y > eye.Y + reach || high.X < eye.X - reach || high.Y < eye.Y - reach)
                {
                    Done(one);
                    continue;
                }

                Group into = Spare();
                into.Low = low;
                into.High = high;
                into.Deep = one.Low.Z;
                into.Of.Add(n);
                into.Waited = one.Waited;
                for (int g = Groups.Count - 1; g >= 0; g--)
                {
                    Group by = Groups[g];
                    if (by.Low.X > into.High.X + 2f * margin || by.Low.Y > into.High.Y + 2f * margin || by.High.X < into.Low.X - 2f * margin || by.High.Y < into.Low.Y - 2f * margin)
                        continue;
                    into.Low = Vector2.Min(into.Low, by.Low);
                    into.High = Vector2.Max(into.High, by.High);
                    into.Deep = Math.Min(into.Deep, by.Deep);
                    into.Of.AddRange(by.Of);
                    into.Waited = Math.Max(into.Waited, by.Waited);
                    Groups.RemoveAt(g);
                    SpareGroups.Add(by);
                    g = Groups.Count;       // (it is larger now: once more against all)
                }

                Groups.Add(into);
            }

            if (Groups.Count == 0)
                return;
            // A place for each in the two pictures. The one that has waited longest first, then the one with the nearest thing; what has no room waits.
            Groups.Sort((a, b) => a.Waited != b.Waited ? b.Waited.CompareTo(a.Waited) : Least(a).CompareTo(Least(b)));
            var fields = new Shelf();
            var skins = new Shelf();
            int things = 0, bones = 0, laid = 0, work = 0;
            _drawnMany = 0;
            for (int g = 0; g < Groups.Count; g++)
            {
                Group one = Groups[g];
                Vector2 eye = new Vector2(frame.Eye.X, frame.Eye.Y);
                float off = (Vector2.Clamp(eye, one.Low, one.High) - eye).Length(), rim = Math.Max(2f * Walls, Walls + Bank), wide = Math.Max(one.High.X - one.Low.X, one.High.Y - one.Low.Y) + 2f * rim;
                int k = 0;
                while (k < Slices - 1 && !Meets(k, one.Low, one.High))
                    k++;
                float u = k == 0 && off > 14f ? 0.04f : 0.5f * Cell(k);
                // (No wider than a cell of the map: a field is laid over whole cells of it, and what goes into the map is reckoned in the field's own rectangle.)
                while (wide / u > FieldMost && u < 0.9f * Cell(Slices - 1))
                    u *= 2f;
                bool room;
                int lots, thingsWere = things, bonesWere = bones, drawnWere = _drawnMany;
                Shelf skinsWere = skins, fieldsWere = fields;
                Vector2I size, corner;
                // (With both pictures still empty it is no use to wait: once more, with cells twice as wide, up to those of the coarsest slice. One ship over another: each needs a place of its own in the first picture.)
                for (; ; u *= 2f)
                {
                    while (k < Slices - 1 && Cell(k) < u * 0.99f)
                        k++;
                    one.U = u;
                    one.To = k;
                    float t = Cell(k), step = t;
                    // (Its corner on whole cells of the map.)
                    one.Into = new Vector2I((int)Math.Floor((one.Low.X - rim) / step) - 1, (int)Math.Floor((one.Low.Y - rim) / step) - 1);
                    int per = Math.Max((int)Math.Round(t / u), 1);
                    size = new Vector2I(Along(one.High.X + rim, u, per, Window[k].X * TileCells, ref one.Into.X), Along(one.High.Y + rim, u, per, Window[k].Y * TileCells, ref one.Into.Y));
                    one.First = new Vector2I(one.Into.X * per, one.Into.Y * per);
                    lots = LotsOf(one, size);
                    room = one.Of.Count + things <= ThingsMost && work + lots <= WorkMost && fields.Take(size, out corner);
                    corner = room ? fields.Last : Vector2I.Zero;
                    if (room)
                        foreach (int n in one.Of)
                        {
                            CarveBody body = moved[n];
                            if (!Put(context, body, u, one.First, size, ref skins, ref things, ref bones))
                            {
                                room = false;
                                break;
                            }
                        }

                    if (room)
                        break;
                    skins = skinsWere; fields = fieldsWere; things = thingsWere; bones = bonesWere; _drawnMany = drawnWere;
                    if (laid > 0 || u > 0.9f * Cell(Slices - 1))
                        break;
                }

                if (!room)
                {
                    WaitLast += one.Of.Count;
                    foreach (int n in one.Of)
                        Waits(moved[n], laid == 0);
                    Groups.RemoveAt(g--);
                    SpareGroups.Add(one);
                    continue;
                }

                work += lots;
                one.At = new Vector4I(corner.X, corner.Y, size.X, size.Y);
                ToFields[laid++] = new OneField { At = one.At, First = new Vector4I(one.First.X, one.First.Y, thingsWere, things - thingsWere), How = new Vector4(u, (float)Math.Ceiling(Walls / u), 0f, 0f), To = new Vector4I(one.Into.X, one.Into.Y, k, 0) };
                foreach (int n in one.Of)
                    Done(moved[n]);
            }

            NoRoomNow();
            if (Groups.Count == 0)
                return;
            GroupsLast = Groups.Count;
            ThingsLast = things;
            _thingsMany = things;
            context.UpdateSubresource(ToThings, _things, 0, 0, 0, new ResourceRegion(0, 0, 0, things * 80, 1, 1));
            context.UpdateSubresource(ToFields, _fields, 0, 0, 0, new ResourceRegion(0, 0, 0, laid * 64, 1, 1));
            if (bones > 0)
                context.UpdateSubresource(ToBones, _bones, 0, 0, 0, new ResourceRegion(0, 0, 0, bones * 48, 1, 1));
            Drawn(context, bones);
            TestMark?.Invoke("undersides");

            // The lists of the work, by lots of eight by eight cells (there is room for them all: counted above, and what had none waits): over the fields; into the map, the first slice of each, the finer ones of the large, then the coarser.
            Ready(context, frame);
            int fieldsFrom = _workMany;
            for (int g = 0; g < Groups.Count; g++)
                for (int y = 0; y < Groups[g].At.W; y += 8)
                    for (int x = 0; x < Groups[g].At.Z; x += 8)
                        if (_workMany < WorkMost)
                            ToWork[_workMany++] = new Vector4I(g, x, y, 0);
            int fieldsMany = _workMany - fieldsFrom;
            var from = new int[Slices * 3 + 1];
            for (int pass = 0; pass < 3; pass++)
                for (int k = 0; k < Slices; k++)
                {
                    from[pass * Slices + k] = _workMany;
                    for (int g = 0; g < Groups.Count; g++)
                    {
                        Group one = Groups[g];
                        if (pass == PassOf(one, k))
                            Into(g, one, k, pass);
                    }
                }

            from[Slices * 3] = _workMany;
            context.UpdateSubresource(ToWork, _work, 0, 0, 0, new ResourceRegion(0, 0, 0, _workMany * 16, 1, 1));
            context.ClearUnorderedAccessView(_wentInto, new SharpDX.Mathematics.Interop.RawInt4(0, 0, 0, 0));
            ComputeShaderStage card = context.ComputeShader;
            card.SetUnorderedAccessView(3, _wentInto);
            Run(context, _under, fieldsFrom, fieldsMany, 0, 1);
            Run(context, _across, fieldsFrom, fieldsMany, 0, 2);
            Run(context, _along, fieldsFrom, fieldsMany, 0, 1);
            TestMark?.Invoke("sweep and walls");
            for (int k = 0; k < Slices; k++)
            {
                int many = from[k + 1] - from[k];
                if (many == 0)
                    continue;
                Run(context, _into, from[k], many, k, 2);
                Run(context, _spread, from[k], many, k, 1);
                Run(context, _bank, from[k], many, k, 0);
            }

            TestMark?.Invoke("into the map, banks");
            for (int k = Slices - 1; k >= 0; k--)
                Run(context, _into, from[Slices + k], from[Slices + k + 1] - from[Slices + k], k, 0);
            for (int k = 1; k < Slices; k++)
                Run(context, _into, from[2 * Slices + k], from[2 * Slices + k + 1] - from[2 * Slices + k], k, 0);
            TestMark?.Invoke("other slices");
            foreach (Group one in Groups)
                SnowDeep.Touched(one.Low - margin, one.High + margin, 0, TellTo);
            AskWent(context, frame, moved);
            TestMark?.Invoke("what went, asked");
        }

        // How many cells a field has one way, from the map's cell `into` to the place `end`, metres. Of what is wider than the map only as much as lies in its window (from the cell `window` on): there is no place for more.
        private static int Along(float end, float u, int per, int window, ref int into)
        {
            int last = (int)Math.Ceiling(end / u) + 2;
            if (last - into * per > Cells)
            {
                into = Math.Max(into, window);
                last = Math.Min(last, (window + Cells) * per);
            }

            return Math.Min(last - into * per + 7 & ~7, Cells);
        }

        private static int Least(Group one)
        {
            int least = int.MaxValue;
            foreach (int n in one.Of)
                least = Math.Min(least, n);
            return least;
        }

        private static Group Spare()
        {
            int last = SpareGroups.Count - 1;
            Group one = last >= 0 ? SpareGroups[last] : new Group();
            if (last >= 0)
                SpareGroups.RemoveAt(last);
            one.Of.Clear();
            return one;
        }

        private static bool Meets(int k, Vector2 low, Vector2 high)
        {
            float wide = Cell(k) * TileCells;
            return high.X > Window[k].X * wide && high.Y > Window[k].Y * wide && low.X < (Window[k].X + Tiles) * wide && low.Y < (Window[k].Y + Tiles) * wide;
        }

        // What a slice is to a group: 0 the one it goes to first, 1 a finer one, 2 a coarser one.
        private static int PassOf(Group one, int k) => k == one.To ? 0 : k < one.To ? 1 : 2;

        // The part of a slice that a group changes, cells of the world. False: none of it.
        private static bool PartOf(Group one, int k, int pass, out Vector2I low, out Vector2I high)
        {
            low = high = Vector2I.Zero;
            if (!Meets(k, one.Low, one.High))
                return false;
            float t = Cell(k), rim = Walls + Bank;
            // (The first one: as far as a field can be. Beyond it nothing is written.)
            low = pass == 0 ? one.Into : new Vector2I((int)Math.Floor((one.Low.X - rim) / t), (int)Math.Floor((one.Low.Y - rim) / t));
            high = new Vector2I((int)Math.Ceiling((one.High.X + rim) / t), (int)Math.Ceiling((one.High.Y + rim) / t));
            if (pass == 0)
                high = Vector2I.Min(high, low + Cells);
            else
            {
                // (In whole groups of the window, no more.)
                low = Vector2I.Max(low, new Vector2I(Window[k].X, Window[k].Y) * TileCells);
                high = Vector2I.Min(high, new Vector2I(Window[k].X + Tiles, Window[k].Y + Tiles) * TileCells);
            }

            return high.X > low.X && high.Y > low.Y;
        }

        // How many lots of work a group comes to: over its field, whose size that is, and into each slice.
        private static int LotsOf(Group one, Vector2I size)
        {
            int lots = (size.X + 7 >> 3) * (size.Y + 7 >> 3);
            for (int k = 0; k < Slices; k++)
                if (PartOf(one, k, PassOf(one, k), out Vector2I low, out Vector2I high))
                    lots += (high.X - low.X + 7 >> 3) * (high.Y - low.Y + 7 >> 3);
            return lots;
        }

        // Into the list, and its tiles are told that something is in them.
        private static void Into(int g, Group one, int k, int pass)
        {
            if (!PartOf(one, k, pass, out Vector2I low, out Vector2I high))
                return;
            for (int y = low.Y; y < high.Y; y += 8)
                for (int x = low.X; x < high.X; x += 8)
                    if (_workMany < WorkMost)
                        ToWork[_workMany++] = new Vector4I(g, x, y, pass);
            for (int y = low.Y >> 5; y <= high.Y - 1 >> 5; y++)
                for (int x = low.X >> 5; x <= high.X - 1 >> 5; x++)
                {
                    var at = new Vector2I(x, y);
                    if (!InWindow(k, at))
                        continue;
                    ref Tile tile = ref Slot(k, at);
                    if (!tile.Has)
                        tile = new Tile { Has = true, At = at, Filled = Filled };
                    tile.Changed = true;
                    tile.High = one.Deep;
                    tile.When = _clock;
                }
        }

        // Rows of rectangles from the top of a picture on.
        private struct Shelf
        {
            private int _x, _y, _tall;
            public Vector2I Last;
            public bool Take(Vector2I size, out Vector2I corner)
            {
                corner = Vector2I.Zero;
                if (size.X > Cells || size.Y > Cells)
                    return false;
                if (_x + size.X > Cells)
                {
                    _x = 0;
                    _y += _tall;
                    _tall = 0;
                }

                if (_y + size.Y > Cells)
                    return false;
                corner = Last = new Vector2I(_x, _y);
                _x += size.X;
                _tall = Math.Max(_tall, size.Y);
                return true;
            }
        }

        // ---- the undersides ------------------------------------------------------------------------------------------

        private struct Skins { public CarveSkin Skin; public OneDrawn How; public Vector4I At; }
        private static readonly Skins[] ToDraw = new Skins[ThingsMost];
        private static int _drawnMany, _thingsMany;
        private static readonly long[] Whose = new long[ThingsMost];
        private static readonly Vector2I[] WhereInto = new Vector2I[ThingsMost];

        // One thing: its place in the first picture, how it has gone, and what is to be drawn of it.
        private static bool Put(DeviceContext context, in CarveBody body, float u, Vector2I field, Vector2I fieldSize, ref Shelf skins, ref int things, ref int bones)
        {
            Vector3 low = new Vector3(1e9f), high = new Vector3(-1e9f), way = Vector3.Zero, middle;
            float turned = 0f;
            if (body.Skin != null)
            {
                for (int c = 0; c < 8; c++)
                {
                    Vector3 at = Vector3.Transform(new Vector3((c & 1) == 0 ? body.Skin.Low.X : body.Skin.High.X, (c & 2) == 0 ? body.Skin.Low.Y : body.Skin.High.Y, (c & 4) == 0 ? body.Skin.Low.Z : body.Skin.High.Z), body.Now);
                    low = Vector3.Min(low, at);
                    high = Vector3.Max(high, at);
                }

                middle = Vector3.Transform(0.5f * (body.Skin.Low + body.Skin.High), body.Now);
                way = Vector3.Transform(0.5f * (body.Skin.Low + body.Skin.High), body.Then) - middle;
                turned = Turned(body.Now, body.Then);
            }
            else
            {
                float most = 0f;
                for (int b = body.First; b < body.First + body.Many; b++)
                {
                    CarveBone now = BonesNow[b], then = BonesThen[b];
                    low = Vector3.Min(low, Vector3.Min(Vector3.Min(now.A, now.B), Vector3.Min(then.A, then.B)) - now.Radius);
                    high = Vector3.Max(high, Vector3.Max(Vector3.Max(now.A, now.B), Vector3.Max(then.A, then.B)) + now.Radius);
                    most = Math.Max(most, Math.Max((now.A - then.A).Length(), (now.B - then.B).Length()) / Math.Max(now.Radius, 0.02f));
                }

                middle = 0.5f * (low + high);
                if (most > 20f)
                    most = 20f;
                int steps = (int)Math.Ceiling(most / 0.7f);
                if (bones + body.Many * (steps + 1) > LooksMost)
                    return false;
            }

            var first = new Vector2I((int)Math.Floor(low.X / u) - 2, (int)Math.Floor(low.Y / u) - 2);
            var size = new Vector2I((int)Math.Floor(high.X / u) + 3 - first.X, (int)Math.Floor(high.Y / u) + 3 - first.Y);
            // (Longer than the picture: as much of it as its field holds, the rest is cut off.)
            if (size.X > Cells || size.Y > Cells)
            {
                Vector2I last = Vector2I.Min(first + size, field + fieldSize);
                first = Vector2I.Max(first, field);
                size = Vector2I.Max(last - first, Vector2I.One);
            }

            if (!skins.Take(size, out Vector2I corner))
                return false;
            var at_ = new Vector4(first.X - corner.X, first.Y - corner.Y, 1f / u, 0f);
            if (body.Skin != null)
                ToDraw[_drawnMany++] = new Skins { Skin = body.Skin, How = new OneDrawn { Now = body.Now, At = at_ }, At = new Vector4I(corner.X, corner.Y, size.X, size.Y) };
            else
                for (int b = body.First; b < body.First + body.Many; b++)
                {
                    // (Bones each go their own way: drawn as often as it takes for the round of one to meet the next.)
                    CarveBone now = BonesNow[b], then = BonesThen[b];
                    int steps = (int)Math.Ceiling(Math.Min(Math.Max((now.A - then.A).Length(), (now.B - then.B).Length()) / Math.Max(now.Radius, 0.02f), 20f) / 0.7f);
                    for (int s = 0; s <= steps; s++)
                    {
                        float k = steps == 0 ? 0f : s / (float)steps;
                        ToBones[bones++] = new OneBone { A = new Vector4(Vector3.Lerp(now.A, then.A, k), now.Radius), B = new Vector4(Vector3.Lerp(now.B, then.B, k), 0f), At = at_ };
                    }
                }

            Whose[things] = body.Whose;
            ToThings[things++] = new OneThing
            {
                At = new Vector4I(corner.X, corner.Y, size.X, size.Y), First = new Vector4I(first.X, first.Y, 0, 0), Way = new Vector4(way, turned), About = new Vector4(middle.X, middle.Y, body.Leaves, body.Wades ? 1f : 0f),
                Box = new Vector4(body.Low.X - 2f * u, body.Low.Y - 2f * u, body.High.X + 2f * u, body.High.Y + 2f * u),
            };
            return true;
        }

        // How far round the upright it has turned from Now to Then: by the axis of it that lies most level and has kept so. (A wheel's own axle, however fast it rolls.)
        internal static float Turned(in Matrix now, in Matrix then)
        {
            float best = 0.25f, angle = 0f;
            for (int k = 0; k < 3; k++)
            {
                Vector3 a = k == 0 ? new Vector3(now.M11, now.M12, now.M13) : k == 1 ? new Vector3(now.M21, now.M22, now.M23) : new Vector3(now.M31, now.M32, now.M33), b = k == 0 ? new Vector3(then.M11, then.M12, then.M13) : k == 1 ? new Vector3(then.M21, then.M22, then.M23) : new Vector3(then.M31, then.M32, then.M33);
                float level = Math.Min((float)Math.Sqrt(a.X * a.X + a.Y * a.Y), (float)Math.Sqrt(b.X * b.X + b.Y * b.Y)) - Math.Abs(a.Z - b.Z) + 0.1f * Math.Max(a.X * b.X + a.Y * b.Y, 0f);
                if (level <= best)
                    continue;
                best = level;
                angle = (float)Math.Atan2(a.X * b.Y - a.Y * b.X, a.X * b.X + a.Y * b.Y);
            }

            return Math.Abs(angle) < 0.0005f ? 0f : angle;
        }

        private static void Drawn(DeviceContext context, int bones)
        {
            ComputeShaderStage card = context.ComputeShader;
            card.SetShaderResource(10, null);
            card.SetUnorderedAccessView(1, null);
            context.OutputMerger.SetRenderTargets((DepthStencilView)null, _firstDrawn);
            context.ClearRenderTargetView(_firstDrawn, new SharpDX.Mathematics.Interop.RawColor4(1e6f, 0f, 0f, 0f));
            context.OutputMerger.SetBlendState(_least);
            context.Rasterizer.SetViewport(0, 0, Cells, Cells);
            context.Rasterizer.State = _whole;
            context.GeometryShader.Set(null);
            context.HullShader.Set(null);
            context.DomainShader.Set(null);
            InputAssemblerStage input = context.InputAssembler;
            if (_drawnMany > 0)
            {
                input.InputLayout = _layout;
                input.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.VertexShader.Set(_skinVertex);
                context.VertexShader.SetConstantBuffer(2, _one);
                for (int n = 0; n < _drawnMany; n++)
                {
                    ref Skins one = ref ToDraw[n];
                    context.UpdateSubresource(ref one.How, _one);
                    context.Rasterizer.SetScissorRectangle(one.At.X, one.At.Y, one.At.X + one.At.Z, one.At.Y + one.At.W);
                    input.SetVertexBuffers(0, new VertexBufferBinding(one.Skin.Vertices, 12, 0));
                    input.SetIndexBuffer(one.Skin.Indices, Format.R32_UInt, 0);
                    // (Once more as lines: a blade on edge, thinner than a cell, covers no middle of one.)
                    context.PixelShader.Set(_skinPixel);
                    context.DrawIndexed(one.Skin.Many, 0, 0);
                    context.GeometryShader.Set(_edges);
                    context.PixelShader.Set(_edgePixel);
                    context.DrawIndexed(one.Skin.Many, 0, 0);
                    context.GeometryShader.Set(null);
                    one.Skin = null;
                }

                input.SetVertexBuffers(0, new VertexBufferBinding());
                input.SetIndexBuffer(null, Format.R32_UInt, 0);
            }

            if (bones > 0)
            {
                input.InputLayout = null;
                input.PrimitiveTopology = PrimitiveTopology.TriangleStrip;
                context.Rasterizer.SetScissorRectangle(0, 0, Cells, Cells);
                context.VertexShader.Set(_boneVertex);
                context.VertexShader.SetShaderResource(7, _bonesFrom);
                context.PixelShader.Set(_bonePixel);
                context.DrawInstanced(4, bones, 0, 0);
                context.VertexShader.SetShaderResource(7, null);
            }

            context.OutputMerger.SetRenderTargets((DepthStencilView)null, (RenderTargetView)null);
            context.OutputMerger.SetBlendState(null);
            context.Rasterizer.State = null;
            context.VertexShader.Set(null);
            context.PixelShader.Set(null);
            _drawnMany = 0;
        }

        // ---- running ------------------------------------------------------------------------------------------------

        // Every map, this frame's numbers (those in b0 are the frame before's), and the lists.
        private static void Ready(DeviceContext context, SnowFrame frame)
        {
            if (_bound)
                return;
            _bound = true;
            SnowNumbers numbers = SnowDeep.Told(frame);
            if (SnowDeepStubs.Squares_)
                SnowDeepStubs.Drive(ref numbers);       // (outside the game)
            numbers.SparePrints = new Vector4(1f, Wading ? 1f : 0f, 0f, 0f);
            context.UpdateSubresource(ref numbers, _numbersNow);
            ComputeShaderStage card = context.ComputeShader;
            SnowDeep.Bind(card, _round, _clamped);
            card.SetShaderResource(13, null);
            card.SetShaderResource(6, null);
            card.SetConstantBuffer(0, _numbersNow);
            card.SetConstantBuffer(1, _tell);
            card.SetShaderResource(7, _thingsFrom);
            card.SetShaderResource(8, _fieldsFrom);
            card.SetShaderResource(9, _workFrom);
            card.SetUnorderedAccessView(0, _mapInto);
            _told.First0 = Four(Window[0], true); _told.First1 = Four(Window[1], true); _told.First2 = Four(Window[2], true); _told.First3 = Four(Window[3], true);
        }

        // `writes`: 0 only the map, 1 the second picture (and reads the first), 2 the first (and reads the second). The map is there for all.
        private static void Run(DeviceContext context, ComputeShader with, int from, int many, int slice, int writes)
        {
            if (many <= 0)
                return;
            ComputeShaderStage card = context.ComputeShader;
            card.SetShaderResource(10, null);
            card.SetShaderResource(11, null);
            card.SetUnorderedAccessView(1, writes == 2 ? _firstInto : null);
            card.SetUnorderedAccessView(2, writes == 1 ? _secondInto : null);
            card.SetShaderResource(10, writes == 2 ? null : _firstFrom);
            card.SetShaderResource(11, writes == 1 ? null : _secondFrom);
            _told.Work = new Vector4I(from, slice, 0, 0);
            context.UpdateSubresource(ref _told, _tell);
            card.Set(with);
            context.Dispatch(many, 1, 1);
        }

        private static void RunTiles(DeviceContext context, SnowFrame frame, ComputeShader with, List<Vector4I> tiles)
        {
            Ready(context, frame);
            _told.First0 = Four(Window[0], true); _told.First1 = Four(Window[1], true); _told.First2 = Four(Window[2], true); _told.First3 = Four(Window[3], true);
            for (int done = 0; done < tiles.Count;)
            {
                int many = Math.Min(tiles.Count - done, WorkMost);
                for (int n = 0; n < many; n++)
                    ToWork[n] = tiles[done + n];
                context.UpdateSubresource(ToWork, _work, 0, 0, 0, new ResourceRegion(0, 0, 0, many * 16, 1, 1));
                Run(context, with, 0, many, 0, 0);
                done += many;
            }
        }

        // ---- how much went --------------------------------------------------------------------------------------------

        // Read some frames late, never waited for.
        private sealed class Asked { public Buffer Back; public long Number; public int Many; public readonly long[] Whose = new long[ThingsMost]; public readonly Vector3D[] Corner = new Vector3D[ThingsMost]; public readonly float[] Cell = new float[ThingsMost]; public Vector3 East, North; }
        private static readonly Asked[] Asks = { new Asked(), new Asked(), new Asked() };
        private static readonly Dictionary<long, CarveShift> Sums = new Dictionary<long, CarveShift>();
        private static double _sumFrom;

        private static void AskWent(DeviceContext context, SnowFrame frame, List<CarveBody> moved)
        {
            foreach (Asked ask in Asks)
            {
                if (ask.Many > 0)
                    continue;
                if (ask.Back == null)
                    ask.Back = new Buffer(context.Device, new BufferDescription(ThingsMost * 16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0));
                context.CopyResource(_went, ask.Back);
                ask.Number = frame.Number;
                ask.Many = _thingsMany;
                ask.East = frame.East;
                ask.North = frame.North;
                for (int g = 0; g < Groups.Count; g++)
                    for (int n = ToFields[g].First.Z; n < ToFields[g].First.Z + ToFields[g].First.W; n++)
                    {
                        float t = Cell(Groups[g].To);
                        ask.Whose[n] = Whose[n];
                        ask.Cell[n] = t;
                        ask.Corner[n] = frame.Out(new Vector3((Groups[g].Into.X + 0.5f) * t, (Groups[g].Into.Y + 0.5f) * t, Groups[g].Deep));
                    }

                return;
            }
        }

        private static unsafe void ReadWent(DeviceContext context, SnowFrame frame)
        {
            foreach (Asked ask in Asks)
            {
                if (ask.Many == 0 || frame.Number < ask.Number + 3)
                    continue;
                SharpDX.DataBox box = context.MapSubresource(ask.Back, 0, MapMode.Read, MapFlags.DoNotWait);
                if (box.DataPointer == IntPtr.Zero)
                    continue;
                var from = (uint*)box.DataPointer;
                for (int n = 0; n < ask.Many; n++)
                {
                    uint many = from[4 * n];
                    if (many == 0)
                        continue;
                    Sums.TryGetValue(ask.Whose[n], out CarveShift sum);
                    float litres = many / 16f;
                    Vector3D at = ask.Corner[n] + (Vector3D)(ask.East * (from[4 * n + 1] / (float)many * ask.Cell[n]) + ask.North * (from[4 * n + 2] / (float)many * ask.Cell[n]));
                    sum.Whose = ask.Whose[n];
                    sum.At = sum.Litres > 0f ? Vector3D.Lerp(sum.At, at, litres / (sum.Litres + litres)) : at;
                    sum.Litres += litres;
                    Sums[ask.Whose[n]] = sum;
                }

                context.UnmapSubresource(ask.Back, 0);
                ask.Many = 0;
            }

            // (Four times a second a new list; an empty one once nothing goes any more.)
            if (_clock - _sumFrom < 0.25)
                return;
            float seconds = (float)Math.Min(_clock - _sumFrom, 1.0);
            _sumFrom = _clock;
            if (Sums.Count == 0 && Shifted.Length == 0)
                return;
            var list = new CarveShift[Sums.Count];
            int k = 0;
            foreach (CarveShift one in Sums.Values)
            {
                list[k] = one;
                list[k++].Seconds = seconds;
            }

            ShiftedNow(list);
            Sums.Clear();
        }

        // ---- made and let go of ----------------------------------------------------------------------------------------

        private static readonly string[] Names = { "CSUnder", "CSAcross", "CSAlong", "CSMap", "CSSpread", "CSBank", "CSClear", "CSFill", "CSFiner", "CSKept", "CSAnew", "CSHole" };

        private static void MapShaders(List<string[]> into)
        {
            string text = ShaderText.Get("Snow3dCarve.hlsl");
            foreach (string name in Names)
                into.Add(new[] { text, name, "cs_5_0" });
            into.Add(new[] { text, "VSSkin", "vs_5_0" });
            into.Add(new[] { text, "PSUnder", "ps_5_0" });
            into.Add(new[] { text, "GSEdges", "gs_5_0" });
            into.Add(new[] { text, "PSEdges", "ps_5_0" });
            into.Add(new[] { text, "VSBone", "vs_5_0" });
            into.Add(new[] { text, "PSBone", "ps_5_0" });
        }

        private static void Make(Device device, DeviceContext context)
        {
            string text = ShaderText.Get("Snow3dCarve.hlsl");
            var made = new ComputeShader[Names.Length];
            for (int n = 0; n < Names.Length; n++)
                using (ShaderBin.Built built = ShaderBin.Compile(text, Names[n], "cs_5_0"))
                    made[n] = new ComputeShader(device, built.Bytecode);
            _under = made[0]; _across = made[1]; _along = made[2]; _into = made[3]; _spread = made[4]; _bank = made[5]; _clear = made[6]; _fill = made[7]; _finer = made[8]; _kept = made[9]; _anew = made[10]; _hole = made[11];
            using (ShaderBin.Built built = ShaderBin.Compile(text, "VSSkin", "vs_5_0"))
            {
                _skinVertex = new VertexShader(device, built.Bytecode);
                _layout = new InputLayout(device, built.Bytecode, new[] { new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0) });
            }

            using (ShaderBin.Built built = ShaderBin.Compile(text, "VSBone", "vs_5_0"))
                _boneVertex = new VertexShader(device, built.Bytecode);
            using (ShaderBin.Built built = ShaderBin.Compile(text, "PSUnder", "ps_5_0"))
                _skinPixel = new PixelShader(device, built.Bytecode);
            using (ShaderBin.Built built = ShaderBin.Compile(text, "GSEdges", "gs_5_0"))
                _edges = new GeometryShader(device, built.Bytecode);
            using (ShaderBin.Built built = ShaderBin.Compile(text, "PSEdges", "ps_5_0"))
                _edgePixel = new PixelShader(device, built.Bytecode);
            using (ShaderBin.Built built = ShaderBin.Compile(text, "PSBone", "ps_5_0"))
                _bonePixel = new PixelShader(device, built.Bytecode);

            // (The map is written through a view of whole numbers, two halves in each, so that it can be read and written in place.)
            _map = GpuMemory.Made(new Texture2D(device, Flat(Slices, Format.R16G16_Typeless, false)), "SnowDeepCarve.map");
            _mapInto = new UnorderedAccessView(device, _map, new UnorderedAccessViewDescription { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Texture2DArray, Texture2DArray = { ArraySize = Slices } });
            context.ClearUnorderedAccessView(_mapInto, new SharpDX.Mathematics.Interop.RawInt4(0x4800, 0, 0, 0));       // (8 and 0: nothing has been there)
            _first = GpuMemory.Made(new Texture2D(device, Flat(1, Format.R32_Typeless, true)), "SnowDeepCarve.under");
            _firstDrawn = new RenderTargetView(device, _first, new RenderTargetViewDescription { Format = Format.R32_Float, Dimension = RenderTargetViewDimension.Texture2D });
            _firstInto = new UnorderedAccessView(device, _first, new UnorderedAccessViewDescription { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Texture2D });
            _firstFrom = new ShaderResourceView(device, _first, new ShaderResourceViewDescription { Format = Format.R32_UInt, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = { MipLevels = 1 } });
            _second = GpuMemory.Made(new Texture2D(device, Flat(1, Format.R16G16_Typeless, false)), "SnowDeepCarve.left");
            _secondInto = new UnorderedAccessView(device, _second, new UnorderedAccessViewDescription { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Texture2D });
            _secondFrom = new ShaderResourceView(device, _second, new ShaderResourceViewDescription { Format = Format.R16G16_UInt, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = { MipLevels = 1 } });

            Buffer List(int many, int bytes, bool written, string name) => GpuMemory.Made(new Buffer(device, new BufferDescription(many * bytes, ResourceUsage.Default, BindFlags.ShaderResource | (written ? BindFlags.UnorderedAccess : 0), CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, bytes)), "SnowDeepCarve." + name);
            Buffer Numbers(int bytes) => new Buffer(device, new BufferDescription(bytes, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            _things = List(ThingsMost, 80, false, "things");
            _fields = List(ThingsMost, 64, false, "fields");
            _work = List(WorkMost, 16, false, "work");
            _bones = List(LooksMost, 48, false, "bones");
            _went = List(ThingsMost, 16, true, "went");
            _thingsFrom = new ShaderResourceView(device, _things);
            _fieldsFrom = new ShaderResourceView(device, _fields);
            _workFrom = new ShaderResourceView(device, _work);
            _bonesFrom = new ShaderResourceView(device, _bones);
            _wentInto = new UnorderedAccessView(device, _went);
            _numbersNow = Numbers(Marshal.SizeOf(typeof(SnowNumbers)));
            _tell = Numbers(Marshal.SizeOf(typeof(Told)) + 15 & ~15);
            _one = Numbers(80);
            MakeKept(device);

            BlendStateDescription least = BlendStateDescription.Default();
            least.RenderTarget[0].IsBlendEnabled = true;
            least.RenderTarget[0].SourceBlend = least.RenderTarget[0].DestinationBlend = least.RenderTarget[0].SourceAlphaBlend = least.RenderTarget[0].DestinationAlphaBlend = BlendOption.One;
            least.RenderTarget[0].BlendOperation = least.RenderTarget[0].AlphaBlendOperation = BlendOperation.Minimum;
            _least = new BlendState(device, least);
            RasterizerStateDescription cuts = RasterizerStateDescription.Default();
            cuts.CullMode = CullMode.None;
            cuts.IsScissorEnabled = true;
            cuts.IsDepthClipEnabled = false;
            _whole = new RasterizerState(device, cuts);
            SamplerStateDescription how = SamplerStateDescription.Default();
            how.Filter = Filter.MinMagMipLinear;
            how.AddressU = how.AddressV = how.AddressW = TextureAddressMode.Wrap;
            _round = new SamplerState(device, how);
            how.AddressU = how.AddressV = how.AddressW = TextureAddressMode.Clamp;
            _clamped = new SamplerState(device, how);
            foreach (Tile[] slice in Held)
                Array.Clear(slice, 0, slice.Length);
            _by = null;
            View = new ShaderResourceView(device, _map, new ShaderResourceViewDescription { Format = Format.R16G16_Float, Dimension = ShaderResourceViewDimension.Texture2DArray, Texture2DArray = { MipLevels = 1, ArraySize = Slices } });
        }

        private static Texture2DDescription Flat(int slices, Format format, bool drawn) => new Texture2DDescription
        {
            Width = Cells, Height = Cells, ArraySize = slices, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess | (drawn ? BindFlags.RenderTarget : 0),
        };

        private static void ReleaseMap()
        {
            if (_map != null)
                foreach (IDisposable one in new IDisposable[] { View, _mapInto, _firstDrawn, _firstInto, _firstFrom, _secondInto, _secondFrom, _thingsFrom, _fieldsFrom, _workFrom, _bonesFrom, _wentInto, _map, _first, _second, _things, _fields, _work, _bones, _went,
                    _numbersNow, _tell, _one, _under, _across, _along, _into, _spread, _bank, _clear, _fill, _finer, _kept, _anew, _hole, _skinVertex, _boneVertex, _skinPixel, _bonePixel, _layout, _least, _whole, _edges, _edgePixel, _round, _clamped })
                    one?.Dispose();
            foreach (Asked ask in Asks)
            {
                ask.Back?.Dispose();
                ask.Back = null;
                ask.Many = 0;
            }

            _map = _first = _second = null;
            if (_mapInto != null)
                View = null;
            _mapInto = _firstInto = _secondInto = _wentInto = null;
            _by = null;
            foreach (Tile[] slice in Held)
                Array.Clear(slice, 0, slice.Length);
            ReleaseKept();
        }

        private static void ResetMap()
        {
            Filled = _fillNext = 0.0;
            Holes.Clear();
            _mostThen = -1f;
            Sums.Clear();
            ResetKept();
        }

        private static string MapStatus => _map == null ? "no map" : Some(0) + "/" + Some(1) + "/" + Some(2) + "/" + Some(3) + " tiles with trails, " + KeptStatus;

        private static int Some(int k)
        {
            int some = 0;
            foreach (Tile one in Held[k])
                some += one.Has ? 1 : 0;
            return some;
        }

        private static void TestMap(StringBuilder into) => into.AppendLine(string.Format(CultureInfo.InvariantCulture, "last carved: {0} things in {1} groups, {2} waiting; {3:0.000} m of snow has come into the trails since the start", ThingsLast, GroupsLast, WaitLast, Filled));
    }
}
