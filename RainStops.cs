using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Collections;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the blocks of ships and buildings keep the falling drops off: for each grid near the camera, a picture of which
    /// parts of it are solid, as it stands now. Whoever asks what the rain reaches goes from a place up the way it came
    /// through those pictures, and if it meets a block the rain is not there (FallShadow.cs, which hands them to the card).
    ///
    /// (That used to be asked of the maps the surface effects go by, Scene.cs. They say something else: how much of the wet
    /// and the snow that lies on a grid each cell has a share in, which changes over minutes, as a room dries out. A roof just
    /// built, or a door just opened, counted for the rain only when that had crept past the half. And they hold a whole cell
    /// for solid: 2.5 metres, so rain was seen falling under a ceiling of thin panels, from the panel down to the cell below.)
    ///
    /// Each cell is cut in four each way here, 0.6 m for large blocks: sloped armour by its own shape, other blocks by the
    /// faces of their models, and each part has one of four levels: open, a quarter, three fifths or all of the rain stopped
    /// (BlockCover.cs): a girder or a rail stops what it covers of its part, a grating as much as its mask is solid. The
    /// shader takes the rain that gets by all the parts on its way, and each drop goes by a number of its own, so a grating
    /// that lets three fifths by lets every drop by with that chance, evenly, not in stripes. Doors that stand open count for nothing.
    ///
    /// The game says when a block is put up, taken down, built further or ground down; the grid's picture is then made again,
    /// a thousandth of a second at a time. Where the grids are is taken each frame at the moment the camera is sent to the
    /// renderer, and the rain is taken as each of them meets it: a ship under way has its dry place behind it.
    ///
    /// Two threads: the game's does all of the looking at blocks, the drawing one takes a finished picture (Hand).
    /// </summary>
    internal static partial class RainStops
    {
        public const int Most = 6;                      // grids at a time (the shader has room for as many)
        public const int Parts = 4;                     // parts to a cell, each way: 64 to a cell, one bit each
        private const double Reach = 150.0;             // metres: grids further off than that are not looked at
        private const int MostWide = 2048;
        private const long MostCells = 2L << 20;        // in the picture of all of them together: 32 megabytes (16 bytes a cell)
        private const long MostCellsEach = 1L << 20;
        private static readonly long Slice = Stopwatch.Frequency / 1000;        // a thousandth of a second an update
        private static readonly long Rest = Stopwatch.Frequency / 5;            // between one picture of a grid and the next, while it goes on changing
        private static readonly long Anyway = Stopwatch.Frequency * 60;         // retry an incomplete survey

        // One grid. The game's thread's own, but for what is copied out under the lock.
        private sealed class One
        {
            public MyCubeGrid Grid;
            public ulong[] Cells;                       // two words a cell (BlockCover.Put), x fastest, then y; null until it has been looked at for the first time. Without its doors.
            public byte[] Footprint;                    // full occupied cells, even if the model is a grate or frame
            public int[] Occupied;
            public bool Surveying, Cropped;
            public readonly RainEdits Edits = new RainEdits();
            public RainEdits.Batch Applying;
            public Vector3I Min, Dims;
            public int AtX = -1;                        // where it starts in the picture of all of them, -1: not in it
            public ulong[] Light;                       // the same as light sees them (panes let most of it through), and the colour of each cell; null: nobody goes by it
            public uint[] Bright;
            public RainPaths Paths, PathsThen;
            public long Made;
            public volatile bool Changed = true;
            public bool Hooked, Incomplete;
            public readonly List<Door> Doors = new List<Door>();
            public readonly Action<MySlimBlock> OnBlock, OnAdded;
            public readonly Action<MyCubeGrid, MyCubeGrid> OnGrids;

            public One()
            {
                OnBlock = block => Mark(block, false);
                OnAdded = block => Mark(block, true);
                OnGrids = (one, other) => Edits.Topology(Stopwatch.GetTimestamp());
            }

            // (What was last known of a ship's cells is gone by until the new is ready, some tenths of a second after a door has gone: without any, its decks would go dry in a gale
            // for so long, every time (FallNothingOver, RainDirections.hlsl). A building's floors do not go by it, and have none.)
            public uint[] PathsNow => Paths?.Ready ?? (Grid.IsStatic ? null : PathsThen?.Ready);

            public void DoorsWent()
            {
                PathsThen = Paths?.Ready != null ? Paths : PathsThen;
                Paths = null;
            }

            private void Mark(MySlimBlock block, bool added)
            {
                if (block == null)
                {
                    Changed = true;
                    return;
                }
                try { Edits.Mark(block.Min, block.Max, added, Stopwatch.GetTimestamp()); }
                catch { Changed = true; }
            }
        }

        private struct Door
        {
            public Sandbox.ModAPI.IMyDoor What;
            public Vector3I Min, Max;
            public bool Shut;
        }

        // What the drawing thread needs of a grid.
        private struct Handed
        {
            public One Source;
            public MyCubeGrid Grid;
            public FallShadow.Grid Is;
            public double Rank;
        }

        private static readonly object Gate = new object();
        private static readonly Handed[] Out = new Handed[Most];
        private static int _out;
        private static FallShadow.Blocks _packed;      // all their pictures side by side
        private static Vector3D _cameraThen;

        private static readonly List<One> Grids = new List<One>();
        // Keep a small number of surveyed bases just outside the active set.
        // They keep their edit subscriptions, but consume no atlas space or per-frame walks.
        private static readonly List<One> Parked = new List<One>();
        private const int ParkedCells = 512 * 1024;
        private static readonly List<MyEntity> Near = new List<MyEntity>();
        private static readonly List<KeyValuePair<double, MyCubeGrid>> Order = new List<KeyValuePair<double, MyCubeGrid>>();
        private static int _tick, _idle;
        private static object _session;
        private static bool _repack;

        /// <summary>For the menu and the log.</summary>
        public static string Status = "Blocks over the rain: not looked at yet.";

        // ---- the game's thread ----------------------------------------------------------------------------------

        /// <summary>Each game update. Looks at blocks only while something falls within reach of the camera, whether or not it falls on the camera itself, or while somebody goes by the shadow all the same (FallShadow.Wanted).</summary>
        public static void Update()
        {
            try
            {
                object session = MySession.Static;
                if (!ReferenceEquals(session, _session))
                {
                    if (_session != null)
                        Faults.Clear(Faults.RainStops);       // (the world it stopped in has been left)
                    Reset();
                    _session = session;
                }

                if (session == null || MySector.MainCamera == null || !FallShadow.WantedAtAll || !WeatherState.ShelterEnabled)
                {
                    if (!WeatherState.ShelterEnabled && (Grids.Count > 0 || Parked.Count > 0))
                        Let();
                    else if (Grids.Count > 0 && ++_idle > 600)
                        Let(true);
                    else if (Parked.Count > 0)
                        TrimParked();
                    return;
                }

                _idle = 0;
                if (Faults.Holds(Faults.RainStops))
                    return;
                Faults.Trip(Faults.RainStops);

                Vector3D camera = MySector.MainCamera.Position;
                long now = Stopwatch.GetTimestamp();
                for (int n = Grids.Count - 1; n >= 0; n--)
                {
                    if (Grids[n].Grid.Closed || Grids[n].Grid.MarkedForClose)
                        Drop(n);
                }

                if (_tick++ % 30 == 0)
                    Find(camera);
                long surveyStart = PerfTrace.On ? Stopwatch.GetTimestamp() : 0;
                Step(camera, now);
                if (surveyStart != 0)
                    PerfTrace.Put("rain_slice", "game_ms", PerfTrace.Ms(Stopwatch.GetTimestamp() - surveyStart));
                if (_tick % 5 == 0 || _repack)
                    LookAtDoors();
                if (_repack)
                    Pack();
                PreparePaths();
                HandOut(camera);
                if (Grids.Count == 0)
                    Status = "Blocks over the rain: none within " + Reach + " m.";
            }
            catch (Exception ex)
            {
                string then = Faults.Stop(Faults.RainStops, ex);
                Plugin.Log("Looking at the blocks over the rain stopped. " + then + " " + ex);
                Let();
            }
        }

        /// <summary>Whether a grid is really there. A block held for placing, a blueprint held for pasting and what a projector shows are grids too, and keep nothing off, clear no snow and leave no print.</summary>
        internal static bool Stands(MyCubeGrid grid) => Stands(grid.Physics != null, grid.IsPreview, grid.Projector != null, grid.MarkedForClose || grid.Closed);
        internal static bool Stands(bool solid, bool preview, bool projected, bool gone) => solid && !preview && !projected && !gone;

        private static void Find(Vector3D camera)
        {
            TrimParked();
            Near.Clear();
            Order.Clear();
            var sphere = new BoundingSphereD(camera, Reach);
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, Near);
            foreach (MyEntity entity in Near)
            {
                if (!(entity is MyCubeGrid grid) || !Stands(grid))
                    continue;

                // Those that take up most of what is over and about the camera: the one it is in, then by how large each is for how far off. (A ship
                // hanging over the camera keeps more rain off than the cart beside it. One that is being gone by already is kept to while it is nearly as good
                // as another: two that were much the same would take each other's place with every step, and each would be looked at from the start again.)
                BoundingBox box = grid.PositionComp.LocalAABB;
                double away = box.Distance((Vector3)Vector3D.Transform(camera, grid.PositionComp.WorldMatrixNormalizedInv));
                bool had = Grids.Exists(g => ReferenceEquals(g.Grid, grid));
                Order.Add(new KeyValuePair<double, MyCubeGrid>(away <= 0.0 ? -box.Size.Length() * (had ? 1.3 : 1.0) : away / Math.Max(box.Size.Length(), 1f) * (had ? 0.7 : 1.0), grid));
            }

            Near.Clear();
            Order.Sort((one, two) => one.Key.CompareTo(two.Key));
            if (Order.Count > Most)
                Order.RemoveRange(Most, Order.Count - Most);

            for (int n = Grids.Count - 1; n >= 0; n--)
            {
                MyCubeGrid grid = Grids[n].Grid;
                if (!Order.Exists(o => ReferenceEquals(o.Value, grid)))
                    Drop(n, true);
            }

            foreach (KeyValuePair<double, MyCubeGrid> one in Order)
            {
                if (Grids.Exists(g => ReferenceEquals(g.Grid, one.Value)))
                    continue;
                int known = Parked.FindIndex(g => ReferenceEquals(g.Grid, one.Value));
                if (known >= 0)
                {
                    One ready = Parked[known];
                    Parked.RemoveAt(known);
                    if (!ready.Changed && !Off(ready, camera))
                    {
                        Grids.Add(ready);
                        _repack = true; // also check door states before publishing
                        continue;
                    }
                    Unhook(ready);
                }
                var added = new One { Grid = one.Value };
                Grids.Add(added);
                Hook(added);
            }

            // (The nearest and largest first: what does not fit in the picture is what matters least.)
            Grids.Sort((one, two) => Place(one).CompareTo(Place(two)));
            Order.Clear();
        }

        private static int Place(One one)
        {
            for (int n = 0; n < Order.Count; n++)
            {
                if (ReferenceEquals(Order[n].Value, one.Grid))
                    return n;
            }

            return int.MaxValue;
        }

        private static void Hook(One one)
        {
            one.Hooked = true;      // (first: whichever are given are taken back, should one of them fail)
            MyCubeGrid grid = one.Grid;
            grid.OnBlockAdded += one.OnAdded;
            grid.OnBlockRemoved += one.OnBlock;
            grid.OnBlockIntegrityChanged += one.OnBlock;
            grid.OnGridSplit += one.OnGrids;
            grid.OnGridMerge += one.OnGrids;
        }

        private static void TrimParked()
        {
            int cells = 0;
            for (int n = Parked.Count - 1; n >= 0; n--)
            {
                One one = Parked[n];
                if (!one.Changed && !one.Grid.Closed && !one.Grid.MarkedForClose && one.Grid.IsStatic
                    && Parked.Count - n <= Most && cells + one.Cells.Length / 2 <= ParkedCells)
                {
                    cells += one.Cells.Length / 2;
                    continue;
                }
                Parked.RemoveAt(n);
                Unhook(one);
            }
        }

        private static void Drop(int n, bool retain = false)
        {
            One one = Grids[n];
            Grids.RemoveAt(n);
            if (one.AtX >= 0)
                _repack = true;
            if (ReferenceEquals(_making, one))
            {
                CancelShape();
                _making = null;
                _changedCells?.Dispose();
                _changedCells = null;
                Touched.Clear();
                Blocks.Clear();
                Doors.Clear();
                _footprint = null;
                one.Changed = true;
            }
            if (retain && one.Cells != null && !one.Changed && one.Hooked && !one.Grid.Closed
                && !one.Grid.MarkedForClose && one.Grid.IsStatic && one.Cells.Length / 2 <= ParkedCells)
            {
                one.AtX = -1;
                Parked.Add(one);
                TrimParked();
                return;
            }
            Unhook(one);
        }

        private static void Unhook(One one)
        {
            if (!one.Hooked)
                return;

            one.Hooked = false;
            MyCubeGrid grid = one.Grid;
            try { grid.OnBlockAdded -= one.OnAdded; } catch { }
            try { grid.OnBlockRemoved -= one.OnBlock; } catch { }
            try { grid.OnBlockIntegrityChanged -= one.OnBlock; } catch { }
            try { grid.OnGridSplit -= one.OnGrids; } catch { }
            try { grid.OnGridMerge -= one.OnGrids; } catch { }
        }

        // The grid being looked at, and how far that has got.
        private static One _making;
        private static readonly List<MySlimBlock> Blocks = new List<MySlimBlock>();
        private static readonly List<Door> Doors = new List<Door>();
        private static ulong[] _cells, _spare;      // (the spare: of the last picture that was no different or has been replaced, to work the next one out in. What is handed over is a copy.)
        private static ulong[] _light;
        private static uint[] _bright;
        private static byte[] _footprint;
        private static bool _repairing;
        private static IEnumerator<Vector3I> _changedCells;
        private static readonly HashSet<MySlimBlock> Touched = new HashSet<MySlimBlock>();
        private static Vector3I _min, _dims;
        private static int _block;
        private static double _tookMs;

        private static void Step(Vector3D camera, long now)
        {
            long began = Stopwatch.GetTimestamp();
            // A slow model on one grid must not hold up the first roof on another.
            // Publish at most one waiting footprint per update, independently of the
            // detailed survey's scratch arrays and enumerator.
            if (_making != null)
            {
                foreach (One waiting in Grids)
                {
                    if (waiting.Cells != null) continue;
                    Box(waiting.Grid, camera, out Vector3I min, out Vector3I dims);
                    PublishCoarse(waiting, min, dims, waiting.Grid.GetBlocks());
                    if (Stopwatch.GetTimestamp() - began >= Slice) return;
                    break;
                }
            }
            if (_making == null)
            {
                // One not looked at yet before any other, in their order; then the one that has waited longest among those that changed.
                One next = null;
                foreach (One one in Grids)
                {
                    if (one.Cells == null || one.Surveying)
                    {
                        next = one;
                        break;
                    }

                    long since = now - one.Made;
                    if ((one.Changed && since > Rest || one.Edits.Ready(now) ||
                         since > Anyway && one.Incomplete ||
                         (one.Light != null) != LightLattice.Wanted || Off(one, camera)) && (next == null || one.Made < next.Made))
                        next = one;
                }

                if (next == null)
                    return;

                bool repair = next.Cells != null && !next.Surveying && !next.Changed && !next.Incomplete &&
                    (next.Light != null) == LightLattice.Wanted && !Off(next, camera) && next.Edits.Ready(now);
                next.Changed = false;
                next.Applying = next.Edits.Take();
                repair = repair && next.Applying != null && !next.Applying.Topology;
                next.Incomplete = false;
                _making = next;
                _tookMs = 0.0;
                Box(next.Grid, camera, out _min, out _dims);
                // Cropped windows can acquire cells without a block event.
                if (repair && (_min != next.Min || _dims != next.Dims) &&
                    (_min != next.Grid.Min || _min + _dims - 1 != next.Grid.Max || next.Cropped))
                    repair = false;
                _repairing = repair;
                _cells = _spare != null && _spare.Length == 2 * _dims.X * _dims.Y * _dims.Z ? _spare : new ulong[2 * _dims.X * _dims.Y * _dims.Z];
                if (ReferenceEquals(_cells, _spare))
                    Array.Clear(_cells, 0, _cells.Length);
                _spare = null;
                _light = LightLattice.Wanted ? new ulong[_cells.Length] : null;
                _bright = _light != null ? new uint[_cells.Length / 2] : null;
                _footprint = new byte[_cells.Length / 2];
                _block = 0;
                Doors.Clear();
                Blocks.Clear();
                Touched.Clear();
                _changedCells = null;
                if (repair)
                {
                    CopyRegion(next.Cells, _cells, 2, next.Min, next.Dims, _min, _dims);
                    CopyRegion(next.Footprint, _footprint, 1, next.Min, next.Dims, _min, _dims);
                    if (_light != null)
                    {
                        CopyRegion(next.Light, _light, 2, next.Min, next.Dims, _min, _dims);
                        CopyRegion(next.Bright, _bright, 1, next.Min, next.Dims, _min, _dims);
                    }
                    foreach (Door d in next.Doors)
                        if (!next.Applying.Cells.Contains(d.Min)) Doors.Add(d);
                    _changedCells = next.Applying.Cells.GetEnumerator();
                }
                else
                {
                    Blocks.AddRange(next.Grid.GetBlocks());
                    if (next.Cells == null)
                        PublishCoarse(next, _min, _dims, Blocks);
                }
            }

            if (_changedCells != null)
            {
                int n = 0;
                while (_changedCells.MoveNext())
                {
                    Vector3I pos = _changedCells.Current;
                    int at = Index(pos, _min, _dims);
                    if (at >= 0)
                    {
                        _cells[2 * at] = _cells[2 * at + 1] = 0;
                        _footprint[at] = 0;
                        if (_light != null)
                        {
                            _light[2 * at] = _light[2 * at + 1] = 0;
                            _bright[at] = 0;
                        }
                        try
                        {
                            MySlimBlock current = _making.Grid.GetCubeBlock(pos);
                            if (current != null && Touched.Add(current)) Blocks.Add(current);
                        }
                        catch
                        {
                            _making.Incomplete = true;
                            _cells[2 * at] = _cells[2 * at + 1] = ulong.MaxValue;
                            _footprint[at] = 1;
                        }
                    }
                    if ((++n & 15) == 0 && Stopwatch.GetTimestamp() - began > Slice)
                    {
                        _tookMs += PerfTrace.Ms(Stopwatch.GetTimestamp() - began);
                        return;
                    }
                }
                _changedCells.Dispose();
                _changedCells = null;
                Touched.Clear();
            }

            while (_block < Blocks.Count)
            {
                if (Stopwatch.GetTimestamp() - began >= Slice) break;
                MySlimBlock block = Blocks[_block];
                try
                {
                    if (!Add(block, began + Slice)) break;
                }
                catch
                {
                    // (A block that has gone since the list was made: its going has marked the grid as changed, and it is looked at again.)
                    _making.Incomplete = true; // Also retry unreadable blocks without polling a broken model every 0.2 s.
                    if (block != null)
                    {
                        // A disappearing or unreadable model must not punch
                        // through an otherwise solid roof while it is pending.
                        try { MarkFootprint(_footprint, block.Min, block.Max, _cells); }
                        catch { _making.Changed = true; }
                    }
                }

                CancelShape();
                _block++;
            }
            if (_block < Blocks.Count)
            {
                _tookMs += PerfTrace.Ms(Stopwatch.GetTimestamp() - began);
                return;
            }

            One done = _making;
            _making = null;
            Blocks.Clear();
            done.Made = now;
            done.Cropped = _min != done.Grid.Min || _min + _dims - 1 != done.Grid.Max;
            bool sameCover = done.Cells != null && !done.Surveying && done.Min == _min && done.Dims == _dims &&
                Same(done.Cells, _cells) && Same(done.Doors, Doors) && SameFootprint(done.Footprint, _footprint);
            done.Surveying = false;
            if (!sameCover)
                done.Paths = done.PathsThen = null;
            bool same = sameCover && (done.Light == null) == (_light == null) && (_light == null || Same(done.Light, _light) && Same(done.Bright, _bright));
            _spare = same ? _cells : done.Cells;
            if (!same)
            {
                done.Cells = _cells;
                done.Footprint = _footprint;
                if (!sameCover) done.Occupied = null;
                done.Light = _light;
                done.Bright = _bright;
                done.Min = _min;
                done.Dims = _dims;
                done.Doors.Clear();
                done.Doors.AddRange(Doors);
                _repack = true;
            }

            _cells = _light = null;
            _footprint = null;
            _bright = null;
            _tookMs += (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
            if (PerfTrace.On)
                PerfTrace.Put("rain_survey", "local,cells,ms,changed", done.Applying == null || !_repairing ? 0 : 1,
                    done.Applying?.Cells.Count ?? 0, _tookMs, sameCover ? 0 : 1);
            done.Applying = null;
        }

        internal static int Index(Vector3I pos, Vector3I min, Vector3I size)
        {
            Vector3I a = pos - min;
            if ((uint)a.X >= (uint)size.X || (uint)a.Y >= (uint)size.Y || (uint)a.Z >= (uint)size.Z) return -1;
            return a.X + size.X * (a.Y + size.Y * a.Z);
        }

        // Growing or shrinking a grid moves the array origin. Reuse the entire
        // overlap without visiting its blocks or extracting their shapes again.
        internal static void CopyRegion(Array source, Array target, int stride, Vector3I from, Vector3I size, Vector3I to, Vector3I dims)
        {
            if (from == to && size == dims)
            {
                Array.Copy(source, target, source.Length);
                return;
            }
            Vector3I lo = Vector3I.Max(from, to), end = Vector3I.Min(from + size, to + dims);
            if (lo.X >= end.X) return;
            for (int z = lo.Z; z < end.Z; z++)
                for (int y = lo.Y; y < end.Y; y++)
                {
                    var first = new Vector3I(lo.X, y, z);
                    Array.Copy(source, stride * Index(first, from, size), target, stride * Index(first, to, dims), stride * (end.X - lo.X));
                }
        }

        private static bool SameFootprint(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static void MarkFootprint(byte[] data, Vector3I min, Vector3I max, ulong[] solid = null) =>
            MarkFootprint(data, min, max, solid, _min, _dims);

        private static void MarkFootprint(byte[] data, Vector3I min, Vector3I max, ulong[] solid, Vector3I origin, Vector3I dims)
        {
            Vector3I a = Vector3I.Max(min - origin, Vector3I.Zero);
            Vector3I b = Vector3I.Min(max - origin, dims - 1);
            for (int z = a.Z; z <= b.Z; z++)
                for (int y = a.Y; y <= b.Y; y++)
                    for (int x = a.X; x <= b.X; x++)
                    {
                        int i = x + dims.X * (y + dims.Y * z);
                        data[i] = 1;
                        if (solid != null) solid[2 * i] = solid[2 * i + 1] = ulong.MaxValue;
                    }
        }

        private static void PublishCoarse(One one, Vector3I origin, Vector3I dims, IEnumerable<MySlimBlock> blocks)
        {
            // No model lookup is needed for this mask.
            one.Min = origin;
            one.Dims = dims;
            one.Surveying = true;
            one.Footprint = new byte[dims.X * dims.Y * dims.Z];
            one.Cells = new ulong[2 * one.Footprint.Length];
            foreach (MySlimBlock block in blocks)
            {
                try { MarkFootprint(one.Footprint, block.Min, block.Max, one.Cells, origin, dims); }
                catch { one.Incomplete = true; }
            }
            _repack = true;
        }

        private static int[] Occupied(One one)
        {
            // Only the packed list is handed to rendering. Never mutate a
            // published list even if the next edit fills the same address.
            var list = new List<int>();
            for (int i = 0; i < one.Footprint.Length; ++i)
                if (one.Footprint[i] != 0) list.Add(i);
            foreach (Door door in one.Doors)
            {
                if (!door.Shut) continue;
                for (int z = door.Min.Z; z <= door.Max.Z; z++)
                    for (int y = door.Min.Y; y <= door.Max.Y; y++)
                        for (int x = door.Min.X; x <= door.Max.X; x++)
                        {
                            int at = Index(new Vector3I(x, y, z), one.Min, one.Dims);
                            if (at >= 0) list.Add(at);
                        }
            }
            return list.ToArray();
        }

        private static bool Same(uint[] one, uint[] two)
        {
            for (int n = 0; n < one.Length; n++)
            {
                if (one[n] != two[n])
                    return false;
            }

            return true;
        }

        private static bool Same(ulong[] one, ulong[] two)
        {
            for (int n = 0; n < one.Length; n++)
            {
                if (one[n] != two[n])
                    return false;
            }

            return true;
        }

        private static bool Same(List<Door> one, List<Door> two)
        {
            if (one.Count != two.Count)
                return false;
            for (int n = 0; n < one.Count; n++)
            {
                if (!ReferenceEquals(one[n].What, two[n].What) || one[n].Shut != two[n].Shut)
                    return false;
            }

            return true;
        }

        // The cells looked at: all of the grid, or for a very large one as much round the camera as there is room for.
        private static void Box(MyCubeGrid grid, Vector3D camera, out Vector3I min, out Vector3I dims)
        {
            Vector3I low = grid.Min, high = grid.Max;
            min = low;
            dims = high - low + 1;
            Vector3I middle = grid.WorldToGridInteger(camera);
            for (int half = 256; (long)dims.X * dims.Y * dims.Z > MostCellsEach && half > 16; half -= 8)
            {
                Vector3I a = Vector3I.Clamp(middle - half, low, high), b = Vector3I.Clamp(middle + half, low, high);
                min = a;
                dims = b - a + 1;
            }
        }

        // Whether a very large grid's box is to be laid round the camera anew.
        private static bool Off(One one, Vector3D camera)
        {
            Vector3I whole = one.Grid.Max - one.Grid.Min + 1;
            if ((long)whole.X * whole.Y * whole.Z <= MostCellsEach)
                return false;
            Box(one.Grid, camera, out Vector3I min, out Vector3I dims);
            return (min - one.Min).AbsMax() > 16 || (min + dims - one.Min - one.Dims).AbsMax() > 16;
        }

        private static bool Add(MySlimBlock block, long until)
        {
            // (Every block is measured, open work too: what it covers of each part is what it keeps off. The surface effects' list of
            // open blocks, Scene.KeepsWeatherOff, said all or nothing by name: a catwalk kept nothing off and a girder everything.)
            Vector3I min = block.Min, max = block.Max;
            if (block.FatBlock is Sandbox.ModAPI.IMyDoor door)
            {
                // (Doors are kept apart, and put in as the picture is packed, so that one that opens does not have the whole grid looked at again.)
                Doors.Add(new Door { What = door, Min = min, Max = max, Shut = door.OpenRatio < 0.5f });
                return true;
            }

            MarkFootprint(_footprint, min, max);
            ulong[] shape = Shape(block, until, out ulong[] light);
            if (shape == null)
                return _pendingShape == null;
            uint colour = _light != null ? ColourOf(block) : 0;
            int n = 0;
            for (int z = min.Z; z <= max.Z; z++)
                for (int y = min.Y; y <= max.Y; y++)
                    for (int x = min.X; x <= max.X; x++, n++)
                    {
                        int lx = x - _min.X, ly = y - _min.Y, lz = z - _min.Z;
                        if (lx >= 0 && ly >= 0 && lz >= 0 && lx < _dims.X && ly < _dims.Y && lz < _dims.Z)
                        {
                            int at = lx + _dims.X * (ly + _dims.Y * lz);
                            for (int part = 0; part < 64; part++)
                            {
                                int level = BlockCover.Get(shape, n, part);
                                if (level > 0)
                                    BlockCover.Put(_cells, at, part, level);
                                if (level > 0 && _light != null)
                                    BlockCover.Put(_light, at, part, BlockCover.Get(light, n, part));
                            }
                        }
                    }
            return true;
        }

        // What share of light a block's paint throws back, as the cell's colour in the picture. (Armour is its paint; other blocks are part paint, part bare grey metal.)
        private static uint ColourOf(MySlimBlock block)
        {
            Vector3 paint = VRage.Game.MyColorPickerConstants.HSVOffsetToHSV(block.ColorMaskHSV).HSVtoColor().ToVector3();
            paint = new Vector3(Straight(paint.X), Straight(paint.Y), Straight(paint.Z)) * 0.75f;
            if (block.FatBlock != null)
                paint = (paint + new Vector3(0.22f)) * 0.5f;
            paint = Vector3.Clamp(paint, new Vector3(0.03f), new Vector3(0.8f));
            return (uint)(paint.X * 255f + 0.5f) | (uint)(paint.Y * 255f + 0.5f) << 8 | (uint)(paint.Z * 255f + 0.5f) << 16 | 0xff000000u;
        }

        private static float Straight(float v) => (float)Math.Pow(Math.Max(v, 0f), 2.2);

        private static void LookAtDoors()
        {
            foreach (One one in Grids)
            {
                for (int n = 0; n < one.Doors.Count; n++)
                {
                    Door door = one.Doors[n];
                    bool shut;
                    try
                    {
                        shut = door.What.OpenRatio < 0.5f;
                    }
                    catch
                    {
                        // (A door that has just gone: the grid is looked at again in any case.)
                        one.Changed = true;
                        continue;
                    }

                    if (shut == door.Shut)
                        continue;
                    door.Shut = shut;
                    one.Doors[n] = door;
                    one.Occupied = null;
                    one.DoorsWent();
                    _repack = true;
                }
            }
        }

        private static void Pack()
        {
            _repack = false;
            int wide = 0, high = 1, deep = 1;
            foreach (One one in Grids)
            {
                one.AtX = -1;
                if (one.Cells == null)
                    continue;
                int x = wide + one.Dims.X, y = Math.Max(high, one.Dims.Y), z = Math.Max(deep, one.Dims.Z);
                if (x > MostWide || (long)x * y * z > MostCells)
                    continue;
                one.AtX = wide;
                wide = x;
                high = y;
                deep = z;
            }

            FallShadow.Blocks packed = null;
            if (wide > 0)
            {
                packed = new FallShadow.Blocks { Cells = new ulong[2 * wide * high * deep], X = wide, Y = high, Z = deep };
                if (LightLattice.Wanted)
                {
                    packed.Light = new ulong[packed.Cells.Length];
                    packed.Bright = new uint[wide * high * deep];
                }

                foreach (One one in Grids)
                {
                    if (one.AtX < 0)
                        continue;
                    for (int z = 0; z < one.Dims.Z; z++)
                        for (int y = 0; y < one.Dims.Y; y++)
                        {
                            Array.Copy(one.Cells, 2 * one.Dims.X * (y + one.Dims.Y * z), packed.Cells, 2 * (one.AtX + wide * (y + high * z)), 2 * one.Dims.X);
                            if (packed.Light == null)
                                continue;
                            Array.Copy(one.Light ?? one.Cells, 2 * one.Dims.X * (y + one.Dims.Y * z), packed.Light, 2 * (one.AtX + wide * (y + high * z)), 2 * one.Dims.X);
                            if (one.Bright != null)
                                Array.Copy(one.Bright, one.Dims.X * (y + one.Dims.Y * z), packed.Bright, one.AtX + wide * (y + high * z), one.Dims.X);
                        }

                    foreach (Door door in one.Doors)
                    {
                        if (!door.Shut)
                            continue;
                        Vector3I a = Vector3I.Max(door.Min - one.Min, Vector3I.Zero), b = Vector3I.Min(door.Max - one.Min, one.Dims - 1);
                        for (int z = a.Z; z <= b.Z; z++)
                            for (int y = a.Y; y <= b.Y; y++)
                                for (int x = a.X; x <= b.X; x++)
                                {
                                    packed.Cells[2 * (one.AtX + x + wide * (y + high * z))] = ulong.MaxValue;
                                    packed.Cells[2 * (one.AtX + x + wide * (y + high * z)) + 1] = ulong.MaxValue;
                                    if (packed.Light != null)
                                    {
                                        packed.Light[2 * (one.AtX + x + wide * (y + high * z))] = packed.Light[2 * (one.AtX + x + wide * (y + high * z)) + 1] = ulong.MaxValue;
                                        packed.Bright[one.AtX + x + wide * (y + high * z)] = 0xff383838u;
                                    }
                                }
                    }
                }
            }

            lock (Gate)
            {
                _packed = packed;
                Fill();
            }

            Status = "Blocks over the rain: " + Grids.Count + " grids, " + wide + "x" + high + "x" + deep + " cells, the last one looked at in "
                + _tookMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms.";
        }

        // (Under the lock: the list of grids as the picture has them.)
        private static void Fill()
        {
            Array.Clear(Out, 0, _out);
            _out = 0;
            foreach (One one in Grids)
            {
                if (one.AtX < 0 || _out >= Most)
                    continue;
                Out[_out++] = new Handed
                {
                    Source = one,
                    Grid = one.Grid,
                    Is = new FallShadow.Grid
                    {
                        Paths = one.PathsNow,
                        Id = one.Grid.EntityId, WorldInv = one.Grid.PositionComp.WorldMatrixNormalizedInv, Size = one.Grid.GridSize,
                        Min = one.Min, Dims = one.Dims, AtX = one.AtX, Velocity = one.Grid.Physics?.LinearVelocity ?? Vector3.Zero,
                    },
                };
            }
        }

        // Reuse work on unchanged neighbours even when another grid edits or a door
        // moves. Fill clears every published reference when the layout changes.
        private static void PreparePaths()
        {
            long until = Stopwatch.GetTimestamp() + Slice / 4;
            foreach (One one in Grids)
            {
                if (one.AtX < 0 || one.Paths?.Ready != null)
                    continue;

                one.Paths = one.Paths ?? new RainPaths(one.Dims);
                if (!one.Paths.Step(_packed, one.AtX, until))
                    break;

                one.PathsThen = null;
                // Find can reorder Grids without changing the packed layout.
                lock (Gate)
                {
                    for (int n = 0; n < _out; n++)
                        if (ReferenceEquals(Out[n].Grid, one.Grid))
                            Out[n].Is.Paths = one.Paths.Ready;
                }
                if (Stopwatch.GetTimestamp() >= until)
                    break;
            }
        }

        private static void HandOut(Vector3D camera)
        {
            foreach (One one in Grids)
                if (one.AtX >= 0 && one.Occupied == null)
                    one.Occupied = Occupied(one);
            lock (Gate)
            {
                if (_cameraThen == Vector3D.Zero || !Scene.CameraHooked)
                    Place(camera);
                for (int n = 0; n < _out; n++)
                {
                    ref FallShadow.Grid g = ref Out[n].Is;
                    One one = Out[n].Source;
                    g.Velocity = one.Grid.Physics?.LinearVelocity ?? Vector3.Zero;
                    g.Occupied = one.Occupied;
                    g.Mobile = !one.Grid.IsStatic;
                    g.Surveying = one.Surveying;
                    one.Edits.Cover(one.Applying, one.Min, out g.Guard, out g.CoverMin, out g.CoverMax);
                }

                Rank(camera);
            }
        }

        // Which of them have light of their own, when that is to be fewer than there are (PerfPage.Grids): the one the player is seated in, then those the camera is in, the largest first
        // (so the base that he stands in), then by how large each is for how far off, as Find picks them. One that has it is kept to while it is nearly as good as another.
        // What keeps the rain off stays with all of them, on their surfaces and in the air: it costs next to nothing there, and no rain is to come through a roof.
        private static void Rank(Vector3D camera)
        {
            int most = (int)(PerfPage.Value(PerfPage.Grids) + 0.5f);
            for (int n = 0; n < _out && most < _out; n++)
            {
                MyCubeGrid grid = Out[n].Grid;
                Out[n].Rank = double.MaxValue;
                if (grid == null || grid.Closed || grid.PositionComp == null)
                    continue;
                BoundingBox box = grid.PositionComp.LocalAABB;
                Out[n].Rank = Ranked(ReferenceEquals(grid, Scene.Own), box.Distance((Vector3)Vector3D.Transform(camera, grid.PositionComp.WorldMatrixNormalizedInv)), box.Size.Length(), !Out[n].Is.Beyond);
            }

            for (int n = 0; n < _out; n++)
            {
                int before = 0;
                for (int k = 0; k < _out && most < _out; k++)
                    before += Out[k].Rank < Out[n].Rank || Out[k].Rank == Out[n].Rank && k < n ? 1 : 0;
                Out[n].Is.Beyond = before >= most;
            }
        }

        /// <summary>The less, the sooner a grid has light of its own. `off`: how far the camera is from its box, `size`: how large that is, metres; `had`: it has it already.</summary>
        internal static double Ranked(bool own, double off, double size, bool had)
        {
            return own ? double.MinValue : off <= 0.0 ? -size * (had ? 1.3 : 1.0) : off / Math.Max(size, 1.0) * (had ? 0.7 : 1.0);
        }

        private static void Place(Vector3D camera)
        {
            _cameraThen = camera;
            for (int n = 0; n < _out; n++)
            {
                MyCubeGrid grid = Out[n].Grid;
                if (grid != null && !grid.Closed && grid.PositionComp != null)
                    Out[n].Is.WorldInv = grid.PositionComp.WorldMatrixNormalizedInv;
            }
        }

        /// <summary>From Scene's hook, at the moment the camera is sent to the renderer: where each grid is then, so that the two belong together (see Scene.CameraSent).</summary>
        public static void CameraSent(Vector3D camera)
        {
            lock (Gate)
                Place(camera);
        }

        private static void Let(bool retain = false)
        {
            for (int n = Grids.Count - 1; n >= 0; n--)
                Drop(n, retain);
            if (!retain)
            {
                foreach (One one in Parked)
                    Unhook(one);
                Parked.Clear();
            }
            _making = null;
            _cells = _spare = null;
            Blocks.Clear();
            Doors.Clear();
            _tick = _idle = 0;
            _repack = false;
            lock (Gate)
            {
                _packed = null;
                _out = 0;
                Array.Clear(Out, 0, Out.Length);
                _cameraThen = Vector3D.Zero;
            }

            Status = "Blocks over the rain: not looked at, nothing is falling near by.";
        }

        /// <summary>Another world, or the plugin unloaded or loaded anew: nothing of the game's is left calling into this copy. Game thread.</summary>
        public static void Reset()
        {
            Let();
            Shapes.Clear();
            Lights.Clear();
            Masks.Clear();
            Unread.Clear();
            _session = null;
        }

        // ---- which parts of its cells a block fills -------------------------------------------------------------

        private struct ShapeKey : IEquatable<ShapeKey>
        {
            public MyCubeBlockDefinition What;
            public MyBlockOrientation Turned;
            public object Model;

            public bool Equals(ShapeKey o) => ReferenceEquals(What, o.What) && Turned == o.Turned && ReferenceEquals(Model, o.Model);
            public override bool Equals(object o) => o is ShapeKey other && Equals(other);
            public override int GetHashCode() => (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(What) * 397 ^ Turned.GetHashCode()) * 397 ^ System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Model);
        }

        private static readonly Dictionary<ShapeKey, ulong[]> Shapes = new Dictionary<ShapeKey, ulong[]>();
        private static readonly Dictionary<ShapeKey, ulong[]> Lights = new Dictionary<ShapeKey, ulong[]>();     // of those that have panes: the same as light sees them

        // The cells of a block, two words each (BlockCover.Put), from its own lowest one on, x fastest: the same for every block of the kind that is turned the same way. Null: it keeps nothing off.
        // `light`: as light sees it, where a part that only a pane stands in lets most of it through.
        private static ulong[] Shape(MySlimBlock block, long until, out ulong[] light)
        {
            light = null;
            MyCubeBlockDefinition definition = block.BlockDefinition;
            bool armour = definition.CubeDefinition != null && block.FatBlock == null;

            // Not built up yet: while it is in its first stages a block is shown as a bare frame of girders, armour or not, and rain falls
            // through it. In its last stage (from two thirds on, for most) it is shown nearly whole, and goes by the faces of what is shown.
            // (Armour that is shown as armour, with no model of its own, is past all its stages: the game shows it so only then.)
            MyCubeBlockDefinition.BuildProgressModel[] stages = definition.BuildProgressModels;
            if (!armour && stages != null && stages.Length > 1 && block.BuildLevelRatio < stages[stages.Length - 2].BuildRatioUpperBound)
            {
                CancelShape();
                return null;
            }

            VRage.Game.Models.MyModel model = block.FatBlock?.Model;
            // (Kept by the way its model is turned, which is not always the block's: the game turns some stages of building at random, block by
            // block (SquarePlateConstruction_2 and _3 of light and heavy armour), and every armour cube has the same orientation of its own.
            // Kept by the block's, one cube's stage stood for all of them, open side and all.)
            MyBlockOrientation turned = block.Orientation;
            if (model != null)
            {
                Matrix local = block.FatBlock.PositionComp.LocalMatrixRef;
                turned = new MyBlockOrientation(Base6Directions.GetForward(ref local), Base6Directions.GetUp(ref local));
            }

            var key = new ShapeKey { What = definition, Turned = turned, Model = model };
            if (Shapes.TryGetValue(key, out ulong[] shape))
            {
                if (!Lights.TryGetValue(key, out light))
                    light = shape;
                return shape;
            }

            ulong[] panes = null;

            Vector3I dims = block.Max - block.Min + 1;
            int cells = dims.X * dims.Y * dims.Z;
            if (armour && cells == 1 && definition.CubeDefinition.CubeTopology != MyCubeTopology.Box)
            {
                BlockCover.Solid(Hull(Corners(definition.CubeDefinition.CubeTopology, block.Orientation)), out ulong low, out ulong high);
                shape = new[] { low, high };
            }
            else if (!armour && model != null && model.GetTrianglesCount() > 0)
            {
                if (_pendingShape == null || !_pendingShape.Key.Equals(key))
                {
                    CancelShape();
                    _pendingShape = new PendingShape { Key = key };
                    _pendingShape.Capture = Capture(_pendingShape, model, (Matrix)block.FatBlock.PositionComp.LocalMatrixRef,
                        block.Min, dims, block.CubeGrid.GridSize);
                }
                PendingShape job = _pendingShape;
                job.Until = until;
                if (job.Work == null && job.Capture.MoveNext()) return null;
                if (!job.Work.IsCompleted) return null;
                FaceBatch batch = job.Work.GetAwaiter().GetResult();
                shape = batch.All;
                panes = batch.Light;
                if (PerfTrace.On)
                    PerfTrace.Put("rain_shape", "triangles,worker_ms,capture_slices", batch.Faces.Length, batch.Ms, job.Slices);
            }
            else
            {
                shape = new ulong[cells * 2];
                for (int n = 0; n < shape.Length; n++)
                    shape[n] = ulong.MaxValue;
            }

            if (panes != null)
                Lights[key] = panes;
            light = panes ?? shape;
            return Shapes[key] = shape;
        }

        private delegate ListReader<Vector3> CornersOf(MyCubeTopology topology, MyBlockOrientation orientation);

        private static CornersOf _corners;

        // The corners of a shape of armour, -1 to 1 across its cell, as the game has them for its physics. (Its class is not open to others: found by name once. Without it, the cell counts as full.)
        internal static ListReader<Vector3> Corners(MyCubeTopology topology, MyBlockOrientation turned)
        {
            if (_corners == null)
                _corners = (CornersOf)Delegate.CreateDelegate(typeof(CornersOf), AccessTools.Method(typeof(MySlimBlock).Assembly.GetType("Sandbox.Game.Entities.Cube.MyBlockVerticesCache"), "GetBlockVertices"));
            return _corners(topology, turned);
        }

        /// <summary>Which of the 64 parts of a cell have their middle within the solid that has these corners (-1 to 1 across the cell).</summary>
        internal static ulong Hull(ListReader<Vector3> corners)
        {
            // Every three corners that have all the others to one side of them make a face of it.
            var faces = new List<Vector4>();
            for (int a = 0; a < corners.Count; a++)
                for (int b = a + 1; b < corners.Count; b++)
                    for (int c = b + 1; c < corners.Count; c++)
                    {
                        Vector3 out_ = Vector3.Cross(corners[b] - corners[a], corners[c] - corners[a]);
                        if (out_.LengthSquared() < 1e-6f)
                            continue;
                        out_.Normalize();
                        float far = Vector3.Dot(out_, corners[a]);
                        bool over = false, under = false;
                        for (int d = 0; d < corners.Count; d++)
                        {
                            float off = Vector3.Dot(out_, corners[d]) - far;
                            over |= off > 1e-3f;
                            under |= off < -1e-3f;
                        }

                        if (!over)
                            faces.Add(new Vector4(out_, far));
                        if (!under)
                            faces.Add(new Vector4(-out_, -far));
                    }

            if (faces.Count == 0)
                return ulong.MaxValue;
            ulong filled = 0;
            for (int n = 0; n < 64; n++)
            {
                var middle = new Vector3(((n & 3) + 0.5f) * 0.5f - 1f, ((n >> 2 & 3) + 0.5f) * 0.5f - 1f, ((n >> 4) + 0.5f) * 0.5f - 1f);
                bool inside = true;
                foreach (Vector4 face in faces)
                    inside &= face.X * middle.X + face.Y * middle.Y + face.Z * middle.Z <= face.W + 0.02f;
                if (inside)
                    filled |= 1UL << n;
            }

            return filled;
        }

        // What a block's model covers of each part of its cells (BlockCover). A face of a material that is cut out by a mask (grating, lattice,
        // mesh: the game's alpha-masked kinds, and the cut-out kind its blocks are mostly made of) covers as much as its mask is solid where it lies;
        // decals laid over other faces, holograms and the like cover nothing. A mask that cannot be read counts as solid, as everything used to.
        // Only the game thread touches a model. The worker owns a detached copy
        // of its triangles and read-only masks. No task waits on a game or render lock.
        private sealed class PendingShape
        {
            public ShapeKey Key;
            public IEnumerator<bool> Capture;
            public long Until;
            public int Slices = 1;
            public Task<FaceBatch> Work;
            public FaceBatch Batch;
        }

        private static PendingShape _pendingShape;
        private static void CancelShape()
        {
            PendingShape job = _pendingShape;
            if (job == null) return;
            _pendingShape = null;
            job.Capture.Dispose();
            if (job.Batch != null) job.Batch.Cancelled = true;
        }

        internal struct Face
        {
            internal Vector3 A, B, C;
            internal Vector2 U, V, W;
            internal BlockCover.Mask Mask;
            internal bool Glass, Skip;
        }

        internal sealed class FaceBatch
        {
            internal Vector3I Dims;
            internal Face[] Faces;
            internal bool HasGlass;
            internal volatile bool Cancelled;
            internal double Ms;
            internal ulong[] All, Light;

            internal FaceBatch Measure()
            {
                long start = Stopwatch.GetTimestamp();
                var measure = new BlockCover.Measure(Dims);
                var without = HasGlass ? new BlockCover.Measure(Dims) : null;
                for (int t = 0; t < Faces.Length; t++)
                {
                    if (Cancelled) return this;
                    ref Face f = ref Faces[t];
                    if (f.Skip) continue;
                    measure.Add(f.A, f.B, f.C, f.Mask, f.U, f.V, f.W);
                    if (without != null && !f.Glass)
                        without.Add(f.A, f.B, f.C, f.Mask, f.U, f.V, f.W);
                }
                ulong[] all = measure.Cells();
                if (without != null)
                {
                    // (A part with nothing but a pane in it lets most of the Light by; one with a frame in it as well is what the frame makes of it.)
                    Light = without.Cells();
                    for (int n = 0; n < all.Length / 2; n++)
                        for (int part = 0; part < 64; part++)
                            if (BlockCover.Get(all, n, part) > 0 && BlockCover.Get(Light, n, part) == 0)
                                BlockCover.Put(Light, n, part, 1);
                }

                All = all;
                Ms = PerfTrace.Ms(Stopwatch.GetTimestamp() - start);
                return this;
            }
        }

        private static IEnumerator<bool> Capture(PendingShape job, VRage.Game.Models.MyModel model, Matrix toGrid, Vector3I min, Vector3I dims, float size)
        {
            int count = model.GetTrianglesCount();
            bool[] pane = null;
            var masks = new BlockCover.Mask[count];
            var skip = new bool[count];
            bool masked = false;
            foreach (VRageRender.Models.MyMesh mesh in model.GetMeshList())
            {
                if (Stopwatch.GetTimestamp() >= job.Until) { job.Slices++; yield return true; }
                VRageRender.Import.MyMeshDrawTechnique kind = mesh.Material?.DrawTechnique ?? VRageRender.Import.MyMeshDrawTechnique.MESH;
                BlockCover.Mask mask = null;
                bool none = false, glass = kind == VRageRender.Import.MyMeshDrawTechnique.GLASS;
                if (glass && pane == null)
                    pane = new bool[count];
                switch (kind)
                {
                    case VRageRender.Import.MyMeshDrawTechnique.ALPHA_MASKED:
                    case VRageRender.Import.MyMeshDrawTechnique.ALPHA_MASKED_SINGLE_SIDED:
                    case VRageRender.Import.MyMeshDrawTechnique.DECAL_CUTOUT:
                    case VRageRender.Import.MyMeshDrawTechnique.FOLIAGE:
                    case VRageRender.Import.MyMeshDrawTechnique.MESH_INSTANCED_GENERIC_MASKED:
                        string path = null;
                        mesh.Material?.Textures?.TryGetValue("AlphamaskTexture", out path);
                        mask = MaskOf(path, model.AssetName);
                        masked |= mask != null;
                        break;
                    case VRageRender.Import.MyMeshDrawTechnique.DECAL:
                    case VRageRender.Import.MyMeshDrawTechnique.DECAL_NOPREMULT:
                    case VRageRender.Import.MyMeshDrawTechnique.HOLO:
                    case VRageRender.Import.MyMeshDrawTechnique.SHIELD:
                    case VRageRender.Import.MyMeshDrawTechnique.SHIELD_LIT:
                    case VRageRender.Import.MyMeshDrawTechnique.ATMOSPHERE:
                    case VRageRender.Import.MyMeshDrawTechnique.CLOUD_LAYER:
                        none = true;
                        break;
                }

                for (int t = mesh.TriStart; t < mesh.TriStart + mesh.TriCount && t < count; t++)
                {
                    masks[t] = mask;
                    skip[t] = none;
                    if (glass)
                        pane[t] = true;
                }
            }

            VRageMath.PackedVector.HalfVector2[] uvs = null;
            if (masked && model.LoadTexCoordData())
                uvs = model.TexCoords;
            var batch = new FaceBatch { Faces = new Face[count], Dims = dims, HasGlass = pane != null };
            Vector3 low = (Vector3)min - 0.5f;
            for (int t = 0; t < count; t++)
            {
                if ((t & 127) == 0 && Stopwatch.GetTimestamp() >= job.Until) { job.Slices++; yield return true; }
                if (skip[t]) { batch.Faces[t].Skip = true; continue; }
                VRage.Game.Models.MyTriangleVertexIndices at = model.GetTriangle(t);
                Vector3 a = (Vector3.Transform(model.GetVertex(at.I0), toGrid) / size - low) * Parts, b = (Vector3.Transform(model.GetVertex(at.I1), toGrid) / size - low) * Parts,
                    c = (Vector3.Transform(model.GetVertex(at.I2), toGrid) / size - low) * Parts;
                BlockCover.Mask mask = masks[t];
                Face f = new Face { A = a, B = b, C = c, Glass = pane != null && pane[t] };
                if (mask != null && uvs != null && at.I0 < uvs.Length && at.I1 < uvs.Length && at.I2 < uvs.Length)
                {
                    f.Mask = mask;
                    f.U = uvs[at.I0].ToVector2();
                    f.V = uvs[at.I1].ToVector2();
                    f.W = uvs[at.I2].ToVector2();
                }
                batch.Faces[t] = f;
            }
            job.Batch = batch;
            job.Work = Task.Run(batch.Measure);
        }

        // The masks read so far, by the path the material gives; and those that could not be (null), so that each is tried once.
        private static readonly Dictionary<string, BlockCover.Mask> Masks = new Dictionary<string, BlockCover.Mask>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Unread = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A mask by the path its material gives: from the game's content, or for a mod's model from the mod's own folder (the path is from its top).
        private static BlockCover.Mask MaskOf(string path, string model)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            if (Masks.TryGetValue(path, out BlockCover.Mask mask))
                return mask;
            if (Unread.Contains(path))
                return null;
            try
            {
                var tries = new List<string>();
                if (System.IO.Path.IsPathRooted(path))
                    tries.Add(path);
                else
                {
                    for (string folder = System.IO.Path.GetDirectoryName(model ?? string.Empty); !string.IsNullOrEmpty(folder) && System.IO.Path.IsPathRooted(folder); folder = System.IO.Path.GetDirectoryName(folder))
                        tries.Add(System.IO.Path.Combine(folder, path));
                    tries.Add(System.IO.Path.Combine(VRage.FileSystem.MyFileSystem.ContentPath, path));
                }

                foreach (string one in tries)
                {
                    if (!VRage.FileSystem.MyFileSystem.FileExists(one))
                        continue;
                    using (System.IO.Stream stream = VRage.FileSystem.MyFileSystem.OpenRead(one))
                        mask = BlockCover.ReadMask(stream);
                    break;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log("Blocks over the rain: the mask " + path + " could not be read, its faces count as solid. " + ex.Message);
                mask = null;
            }

            if (mask == null)
                Unread.Add(path);
            else
                Masks[path] = mask;
            return mask;
        }

        // ---- the drawing thread ---------------------------------------------------------------------------------

        /// <summary>Puts what is known of the grids near by, where they stood as the camera was sent, into the shadow of what falls (FallShadow.OnFrame). No grid itself goes with
        /// it: it would be held on to past the world it is of, or by a copy of the plugin that is being replaced.</summary>
        public static void Hand(FallShadow.State into)
        {
            lock (Gate)
            {
                if (_packed == null || _out == 0)
                    return;
                into.Blocks = _packed;
                into.Count = _out;
                into.CameraThen = _cameraThen;
                for (int n = 0; n < _out; n++)
                    into.Grids[n] = Out[n].Is;
            }
        }
    }
}
