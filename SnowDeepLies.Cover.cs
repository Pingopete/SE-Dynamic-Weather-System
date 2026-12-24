using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // What stands over the snow, and what comes of it when that changes (docs-research/refactor/snow3d/BLOCKS.md):
    //
    //   something put up or come down   clears what lies under it at once, by its true shape, all of it in one frame
    //   something taken away or gone    leaves the place as it was under it, and that fills with new and blown snow only. For this the shader keeps for each cell how much stands there and how
    //                                   (SnowDeep.hlsli, SNOW_STANDS_*). Carving is told, and has the hole from then on (EmptiedTo)
    //
    // What has changed in a large base is found by holding the two pictures of its cells against each other, so that only what is under that block is looked at again.
    internal static partial class SnowDeepLies
    {
        private const float Settles = 0.5f;             // seconds that a place must have been open before carving is told (a grid that merges into another is gone for a moment), and that a grid is given to be looked at
        private const int HolesMost = 32;
        private const int CompareAtOnce = 40000;        // cells held against each other on the drawing thread; more than that on another

        /// <summary>How much stands in each cell, and how (R32_UINT, laid out as SnowLiesAt; SnowStandsHigh and SnowStandsHow in SnowDeep.hlsli), or null.</summary>
        internal static ShaderResourceView StandsView;

        /// <summary>
        /// Whoever carves: something that lay over the snow between these (frame metres) is gone. In StandsView the cells there that are SNOW_STANDS_HOLE say how much was left. True: it is carved in this very
        /// frame, and from the next on the depth has these places whole again, so that the hole is the carved map's alone. False: not now, ask again. Null: nobody carves, and the depth keeps the hole itself.
        /// Drawing thread, inside SnowDeep.Step, before the carving's own turn.
        /// </summary>
        internal static Func<Vector2, Vector2, bool> EmptiedTo;

        // How bare the painted snow is to be (Shaders\Snow3dLies.hlsl, SnowBareTo; Overlay.hlsli, WS_Bare): laid out as the others.
        internal const int BareSlot = 50;
        internal static ShaderResourceView BareView;
        private static ShaderResourceView _bareWasView;
        private static Texture2D _bare, _bareWas;
        private static UnorderedAccessView _bareInto;
        private static bool _covers;                               // something covers the snow near by or has done so since the maps were made

        /// <summary>For the painted snow on the ground, which is bare where this has the snow cleared: three rows into the plugin's numbers (ws_landAt2). Drawing thread, after Step. All nought with no 3D snow, or with nothing that has covered any.</summary>
        internal static unsafe void Paint(float* rows)
        {
            for (int n = 0; n < 12; n++)
                rows[n] = 0f;
            SnowFrame frame = SnowDeep.Now;
            if (BareView == null || !_covers || !_whole || frame == null || frame.Fade <= 0f)
                return;
            // (As far as the sheet stands at its full height: where that goes down the paint is all there is to be seen.)
            rows[0] = frame.Eye.X; rows[1] = frame.Eye.Y; rows[2] = 1f / Math.Min(SnowDeepDraw.Whole(frame), 110f); rows[3] = frame.Fade;
            rows[4] = frame.East.X; rows[5] = frame.East.Y; rows[6] = frame.East.Z;
            rows[8] = frame.North.X; rows[9] = frame.North.Y; rows[10] = frame.North.Z;
        }

        /// <summary>The picture for it, on whatever draws the ground.</summary>
        internal static void BindPaint(PixelShaderStage stage)
        {
            ShaderResourceView bare = BareView;
            if (bare != null && _covers)
                stage.SetShaderResource(BareSlot, bare);
        }

        private static Texture2D _stands, _stood;
        private static UnorderedAccessView _standsInto;
        private static ShaderResourceView _stoodView;
        private static Vector4 _was, _wasWays;                      // the frame of measure before, seen from this one (Snow3dLies.hlsl)
        private static readonly double[] FilledAt = new double[Slices * Pieces * Pieces];
        private static readonly bool[] Carved = new bool[Slices * Pieces * Pieces];     // its holes are the carved map's from now on

        // ---- holes ----------------------------------------------------------------------------------------------------

        private sealed class Hole
        {
            public Vector2 Low, High;                   // frame metres
            public Vector3D Corner, East, North;        // the same in the world: a corner and its two sides
            public double From, Told;                   // what had fallen when it began, and when its filling was last told
            public float Since;                         // seconds
            public bool Taken;                          // carved in the frame before
        }

        private static readonly List<Hole> Holes = new List<Hole>();

        private static void Emptied(SnowFrame frame, Vector2 low, Vector2 high)
        {
            // (Those that overlap are one; far too many: all in one.)
            for (int n = Holes.Count - 1; n >= 0; n--)
            {
                Hole had = Holes[n];
                if (Holes.Count < HolesMost && (had.Low.X > high.X || had.Low.Y > high.Y || had.High.X < low.X || had.High.Y < low.Y))
                    continue;
                low = Vector2.Min(low, had.Low);
                high = Vector2.Max(high, had.High);
                Holes.RemoveAt(n);
            }

            double filled = SnowDeepPrints.FilledNow;
            Holes.Add(new Hole { Low = low, High = high, From = filled, Told = filled, Corner = frame.Out(new Vector3(low, 0f)), East = (Vector3D)frame.East * (high.X - low.X), North = (Vector3D)frame.North * (high.Y - low.Y) });
        }

        // Once a frame while the map is whole: carving is told of holes; those the depth keeps are made again when some millimetres have come into them.
        private static void SeeHoles(SnowFrame frame)
        {
            double filled = SnowDeepPrints.FilledNow;
            for (int n = Holes.Count - 1; n >= 0; n--)
            {
                Hole one = Holes[n];
                one.Since += frame.Seconds;
                if (one.Taken)
                {
                    Mark(one.Low, one.High, Cover, true);
                    Holes.RemoveAt(n);
                    continue;
                }

                // (The carving reads what stands there later in this frame: made whole in this one already, it would find no hole any more.)
                if (one.Since > Settles && EmptiedTo != null && !Waits(one.Low, one.High) && EmptiedTo(one.Low, one.High))
                {
                    one.Taken = true;
                    continue;
                }

                if (filled - one.Told > 0.004)
                {
                    one.Told = filled;
                    Mark(one.Low, one.High, Other);
                }

                if (filled - one.From > 1.5)
                    Holes.RemoveAt(n);      // (no snow is deeper than that: it is full)
            }
        }

        // Whether a piece between these is still to be made.
        private static bool Waits(Vector2 low, Vector2 high)
        {
            for (int k = 0; k < Slices; k++)
            {
                float wide = SnowDeepStubs.LiesCell(k) * Piece;
                for (int at = k * Pieces * Pieces; at < (k + 1) * Pieces * Pieces; at++)
                {
                    if (State[at] < Cover || Held[at] == 0L)
                        continue;
                    float x = ((int)(Held[at] >> 32) - 0x40000000) * wide, y = (int)((uint)Held[at] - 0x40000000u) * wide;
                    if (x <= high.X && y <= high.Y && x + wide >= low.X && y + wide >= low.Y)
                        return true;
                }
            }

            return false;
        }

        // ---- which grids stand here -----------------------------------------------------------------------------------

        private sealed class Stood
        {
            public Vector2 Low, High;       // its shadow straight down, frame metres
            public int Laid;                // by which frame of measure
            public Vector3 At, Way, Upward; // where it stands and how it lies
            public MatrixD World;
            public object Shape;            // the same as long as nobody has built on it and no door has gone
            public ulong[] Cells;           // the picture of all cells there was then, where it begins in it, and how large that is
            public int AtX, X, Y, Level;    // Level: for how long it has stood, in eighths
            public Vector3I Min, Dims;
            public double Size;
            public bool Surveyed;           // its true shape is known (at first only which cells are taken)
            public long Seen;
            public Task<Box[]> Compared;    // with how it is now (Next)
            public Stood Next;
        }

        private struct Box { public bool There; public Vector3I Low, High; }

        private static readonly Dictionary<long, Stood> Grids = new Dictionary<long, Stood>();
        private static readonly Dictionary<long, float> Coming = new Dictionary<long, float>();     // grids that are still being looked at, since when (_ran)
        private static readonly List<long> Gone = new List<long>();
        private static float _ran;

        // What lies straight under some of a grid's cells.
        private static void Under(SnowFrame frame, Stood of, Vector3I from, Vector3I to, out Vector2 low, out Vector2 high)
        {
            low = new Vector2(1e6f);
            high = new Vector2(-1e6f);
            for (int c = 0; c < 8; c++)
            {
                Vector3 at = frame.In(Vector3D.Transform(new Vector3D((c & 1) != 0 ? to.X + 0.5 : from.X - 0.5, (c & 2) != 0 ? to.Y + 0.5 : from.Y - 0.5, (c & 4) != 0 ? to.Z + 0.5 : from.Z - 0.5) * of.Size, of.World));
                low = Vector2.Min(low, new Vector2(at.X, at.Y));
                high = Vector2.Max(high, new Vector2(at.X, at.Y));
            }

            // (The coarsest cells look so far to each side.)
            low -= 0.5f;
            high += 0.5f;
        }

        private static void Place(SnowFrame frame, Stood of)
        {
            of.Laid = frame.Laid;
            of.At = frame.In(of.World.Translation);
            of.Way = frame.WayIn((Vector3)of.World.Forward);
            of.Upward = frame.WayIn((Vector3)of.World.Up);
            Under(frame, of, of.Min, of.Min + of.Dims - 1, out of.Low, out of.High);
        }

        // Grids that have come down, taken off, turned, been built on: what is under them is asked again. (One that flies over throws no snow shadow, and is left out.)
        private static void SeeGrids(SnowFrame frame)
        {
            _ran += frame.Seconds * (_whole ? 8f : 1f);
            FallShadow.State state = FallShadow.Drawn;
            for (int n = 0; state?.Blocks != null && n < state.Count; n++)
            {
                ref FallShadow.Grid grid = ref state.Grids[n];
                bool had = Grids.TryGetValue(grid.Id, out Stood was), goes = grid.Velocity.LengthSquared() > 0.04f;
                if (grid.Stands <= 0.05f || !had && goes)
                    continue;
                if (!had && grid.Surveying)
                {
                    // (Its true shape is known within some hundredths of a second, or some seconds for a large base: so long all of its cells count as full, and the snow would go where it need not.)
                    if (!Coming.TryGetValue(grid.Id, out float since))
                        Coming[grid.Id] = since = _ran;
                    if (_ran - since < Settles)
                        continue;
                }

                Coming.Remove(grid.Id);
                var now = new Stood
                {
                    World = MatrixD.Invert(grid.WorldInv), Shape = (object)grid.Occupied ?? state.Blocks, Cells = state.Blocks.Cells, AtX = grid.AtX, X = state.Blocks.X, Y = state.Blocks.Y, Level = (int)(grid.Stands * 8f + 0.5f),
                    Min = grid.Min, Dims = grid.Dims, Size = grid.Size, Surveyed = !grid.Surveying, Seen = frame.Number,
                };
                Place(frame, now);
                if (!had)
                {
                    Mark(now.Low, now.High, Cover);
                    Grids[grid.Id] = now;
                    continue;
                }

                if (was.Laid != frame.Laid)
                    Place(frame, was);      // (the frame has been laid anew: the same place by other numbers, and everything is made by them in any case)
                // (One that is under way is gone from here once it has gone a foot. One that is only shaken stays.)
                float off = (was.At - now.At).LengthSquared(), turned = Math.Min(Vector3.Dot(was.Way, now.Way), Vector3.Dot(was.Upward, now.Upward));
                if (goes && (off > 0.09f || turned < 0.999f))
                    continue;
                was.Seen = frame.Number;
                if (!goes && (off > 0.01f || turned < 0.9999f))
                {
                    // It has gone from there, and come here.
                    Mark(was.Low, was.High, Cover);
                    Emptied(frame, was.Low, was.High);
                    Mark(now.Low, now.High, Cover);
                    Grids[grid.Id] = now;
                    continue;
                }

                if (was.Level != now.Level)
                {
                    Mark(was.Low, was.High, Other);     // (the snow goes from under one that has come down bit by bit)
                    was.Level = now.Level;
                }

                if (was.Compared == null && ReferenceEquals(was.Shape, now.Shape))
                {
                    // (The picture of all of them may be another, with this one in another place of it: the newest is held, and the old one let go of.)
                    was.Cells = now.Cells; was.AtX = now.AtX; was.X = now.X; was.Y = now.Y;
                    continue;
                }

                if (!was.Surveyed)
                {
                    Mark(was.Low, was.High, Known);
                    Mark(now.Low, now.High, Known);
                    Grids[grid.Id] = now;
                    continue;
                }

                if (was.Compared == null)
                {
                    was.Next = now;
                    was.Compared = (long)now.Dims.X * now.Dims.Y * now.Dims.Z <= CompareAtOnce ? Task.FromResult(Compare(was, now)) : Task.Run(() => Compare(was, now));
                }

                if (!was.Compared.IsCompleted)
                    continue;
                // (As it was when they were held against each other. If it has changed since, that is seen at the next look.)
                Stood to = was.Next;
                Place(frame, to);
                Box all = new Box { There = true, Low = Vector3I.Min(was.Min, to.Min), High = Vector3I.Max(was.Min + was.Dims, to.Min + to.Dims) - 1 };
                Box[] boxes = was.Compared.Status == TaskStatus.RanToCompletion ? was.Compared.Result : new[] { all, all };
                for (int k = 0; k < 2; k++)
                    if (boxes[k].There)
                    {
                        Under(frame, to, boxes[k].Low, boxes[k].High, out Vector2 low, out Vector2 high);
                        Mark(low, high, Cover);
                        if (k == 1)
                            Emptied(frame, low, high);
                    }

                to.Seen = frame.Number;
                Grids[grid.Id] = to;
            }

            Gone.Clear();
            foreach (KeyValuePair<long, Stood> one in Grids)
                if (one.Value.Seen != frame.Number)
                    Gone.Add(one.Key);
            foreach (long id in Gone)
            {
                Stood was = Grids[id];
                if (was.Laid != frame.Laid)
                    Place(frame, was);
                Mark(was.Low, was.High, Cover);
                Emptied(frame, was.Low, was.High);
                Grids.Remove(id);
            }

            if (Coming.Count > 64)
                Coming.Clear();
        }

        // Which of a grid's cells stop more than they did, and which stop less: a box of each, in its own cells. (Any thread: the pictures never change.)
        private static Box[] Compare(Stood was, Stood now)
        {
            var boxes = new Box[2];
            Vector3I low = Vector3I.Min(was.Min, now.Min), high = Vector3I.Max(was.Min + was.Dims, now.Min + now.Dims);
            for (int z = low.Z; z < high.Z; z++)
                for (int y = low.Y; y < high.Y; y++)
                {
                    bool rowWas = y >= was.Min.Y && z >= was.Min.Z && y < was.Min.Y + was.Dims.Y && z < was.Min.Z + was.Dims.Z, rowNow = y >= now.Min.Y && z >= now.Min.Z && y < now.Min.Y + now.Dims.Y && z < now.Min.Z + now.Dims.Z;
                    int a = was.AtX - was.Min.X + was.X * (y - was.Min.Y + was.Y * (z - was.Min.Z)), b = now.AtX - now.Min.X + now.X * (y - now.Min.Y + now.Y * (z - now.Min.Z));
                    for (int x = low.X; x < high.X && (rowWas || rowNow); x++)
                    {
                        bool inWas = rowWas && x >= was.Min.X && x < was.Min.X + was.Dims.X, inNow = rowNow && x >= now.Min.X && x < now.Min.X + now.Dims.X;
                        ulong w0 = inWas ? was.Cells[2 * (a + x)] : 0UL, w1 = inWas ? was.Cells[2 * (a + x) + 1] : 0UL, n0 = inNow ? now.Cells[2 * (b + x)] : 0UL, n1 = inNow ? now.Cells[2 * (b + x) + 1] : 0UL;
                        if (w0 == n0 && w1 == n1)
                            continue;
                        // (A part of a cell that stops more and one that stops less may be in one cell.)
                        if (More(w0, n0) || More(w1, n1))
                            Take(ref boxes[0], x, y, z);
                        if (More(n0, w0) || More(n1, w1))
                            Take(ref boxes[1], x, y, z);
                    }
                }

            return boxes;
        }

        // Whether any of the 32 parts in a word (two bits each) has a higher level in the second than in the first.
        private static bool More(ulong one, ulong two)
        {
            const ulong Low = 0x5555555555555555UL;
            ulong high1 = one >> 1 & Low, high2 = two >> 1 & Low;
            return (high2 & ~high1 | ~(high1 ^ high2) & two & ~one & Low) != 0UL;
        }

        private static void Take(ref Box box, int x, int y, int z)
        {
            var at = new Vector3I(x, y, z);
            box.Low = box.There ? Vector3I.Min(box.Low, at) : at;
            box.High = box.There ? Vector3I.Max(box.High, at) : at;
            box.There = true;
        }

        // ---- on the card ----------------------------------------------------------------------------------------------

        private static void MakeStands(Device device)
        {
            var form = new Texture2DDescription
            {
                Width = Cells, Height = Cells, ArraySize = Slices, MipLevels = 1, Format = Format.R32_UInt, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            };
            _stands = GpuMemory.Made(new Texture2D(device, form), "SnowDeepLies.stands");
            _standsInto = new UnorderedAccessView(device, _stands);
            StandsView = new ShaderResourceView(device, _stands);
            form.BindFlags = BindFlags.ShaderResource;
            _stood = GpuMemory.Made(new Texture2D(device, form), "SnowDeepLies.stood");
            _stoodView = new ShaderResourceView(device, _stood);
            form.Format = Format.R32_Float;
            _bareWas = GpuMemory.Made(new Texture2D(device, form), "SnowDeepLies.bareWas");
            _bareWasView = new ShaderResourceView(device, _bareWas);
            form.BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess;
            _bare = GpuMemory.Made(new Texture2D(device, form), "SnowDeepLies.bare");
            _bareInto = new UnorderedAccessView(device, _bare);
            BareView = new ShaderResourceView(device, _bare);
            _covers = false;
            Array.Clear(FilledAt, 0, FilledAt.Length);
            Array.Clear(Carved, 0, Carved.Length);
            Array.Clear(MadeIn, 0, MadeIn.Length);
            _was = Vector4.Zero;
        }

        // The frame has been laid anew after `had`: the holes go along, unless it is a jump. `whole`: the map was, by the frame before.
        private static void Carry(DeviceContext context, SnowFrame had, SnowFrame frame, bool goes, bool whole)
        {
            _was = Vector4.Zero;
            if (!goes || !whole)
            {
                Holes.Clear();
                if (!goes)
                    Grids.Clear();
                return;
            }

            context.CopyResource(_stands, _stood);
            context.CopyResource(_bare, _bareWas);
            Vector3 at = had.In(frame.Origin), east = had.WayIn(frame.East), north = had.WayIn(frame.North);
            _was = new Vector4(at.X, at.Y, 0f, 1f);
            _wasWays = new Vector4(east.X, east.Y, north.X, north.Y);
            foreach (Hole one in Holes)
            {
                one.Low = new Vector2(1e6f);
                one.High = new Vector2(-1e6f);
                for (int c = 0; c < 4; c++)
                {
                    Vector3 corner = frame.In(one.Corner + ((c & 1) != 0 ? one.East : Vector3D.Zero) + ((c & 2) != 0 ? one.North : Vector3D.Zero));
                    one.Low = Vector2.Min(one.Low, new Vector2(corner.X, corner.Y));
                    one.High = Vector2.Max(one.High, new Vector2(corner.X, corner.Y));
                }
            }
        }

        // The shader's rows that are of all this.
        private static void Tell()
        {
            FallShadow.State state = FallShadow.Drawn;
            int here = 0;
            for (int n = 0; state != null && n < state.Count; n++)
                here |= Grids.ContainsKey(state.Grids[n].Id) ? 1 << n : 0;
            Job[5] = new Vector4(here, 0f, 0f, 0f);
            _covers |= here != 0;
            Job[6] = _was;
            Job[7] = _wasWays;
        }

        private static void ReleaseStands()
        {
            foreach (IDisposable one in new IDisposable[] { StandsView, _standsInto, _stands, _stoodView, _stood, BareView, _bareInto, _bare, _bareWasView, _bareWas })
                one?.Dispose();
            StandsView = _stoodView = null;
            _standsInto = null;
            _stands = _stood = null;
            BareView = _bareWasView = null;
            _bareInto = null;
            _bare = _bareWas = null;
            _covers = false;
            Holes.Clear();
            Grids.Clear();
            Coming.Clear();
        }
    }
}
