using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Collections;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the blocks of ships and buildings keep the falling drops off: for each grid near the camera, a picture of which
    /// parts of it are solid, as it stands now. The shader goes from a drop up the way it came through those pictures
    /// (RainStopped in Sky.cs), and if it meets a block the drop is not there.
    ///
    /// (That used to be asked of the maps the surface effects go by, Scene.cs. They say something else: how much of the wet
    /// and the snow that lies on a grid each cell has a share in, which changes over minutes, as a room dries out. A roof just
    /// built, or a door just opened, counted for the rain only when that had crept past the half. And they hold a whole cell
    /// for solid: 2.5 metres, so rain was seen falling under a ceiling of thin panels, from the panel down to the cell below.)
    ///
    /// Each cell is cut in four each way here, 0.6 m for large blocks: sloped armour by its own shape, other blocks by the
    /// faces of their models. Blocks that rain falls through or past (railings, trusses, catwalks) are left out by the same
    /// list as the surface effects have, and doors that stand open.
    ///
    /// The game says when a block is put up, taken down, built further or ground down; the grid's picture is then made again,
    /// a thousandth of a second at a time. Where the grids are is taken each frame at the moment the camera is sent to the
    /// renderer, and the rain is taken as each of them meets it: a ship under way has its dry place behind it.
    ///
    /// Two threads: the game's does all of the looking at blocks, the drawing one sends a finished picture to the card.
    /// </summary>
    internal static class RainStops
    {
        public const int Most = 6;                      // grids at a time (the shader has room for as many)
        public const int Parts = 4;                     // parts to a cell, each way: 64 to a cell, one bit each
        private const double Reach = 150.0;             // metres: grids further off than that are not looked at
        private const int MostWide = 2048;
        private const long MostCells = 4L << 20;        // in the picture of all of them together: 32 megabytes
        private const long MostCellsEach = 2L << 20;
        private static readonly long Slice = Stopwatch.Frequency / 1000;        // a thousandth of a second an update
        private static readonly long Rest = Stopwatch.Frequency / 5;            // between one picture of a grid and the next, while it goes on changing
        private static readonly long Anyway = Stopwatch.Frequency * 60;         // made again after so long, though nothing was said to have changed

        // One grid. The game's thread's own, but for what is copied out under the lock.
        private sealed class One
        {
            public MyCubeGrid Grid;
            public ulong[] Cells;                       // x fastest, then y; null until it has been looked at for the first time. Without its doors.
            public Vector3I Min, Dims;
            public int AtX = -1;                        // where it starts in the picture of all of them, -1: not in it
            public long Made;
            public volatile bool Changed = true;
            public bool Hooked;
            public readonly List<Door> Doors = new List<Door>();
            public readonly Action<MySlimBlock> OnBlock;
            public readonly Action<MyCubeGrid, MyCubeGrid> OnGrids;

            public One()
            {
                OnBlock = block => Changed = true;
                OnGrids = (one, other) => Changed = true;
            }
        }

        private struct Door
        {
            public Sandbox.ModAPI.IMyDoor What;
            public Vector3I Min, Max;
            public bool Shut;
        }

        // All their pictures side by side. Never changed once handed over.
        private sealed class Packed
        {
            public ulong[] Cells;
            public int X, Y, Z;
        }

        // What the drawing thread needs of a grid.
        private struct Handed
        {
            public MyCubeGrid Grid;
            public MatrixD WorldInv;
            public double Size;
            public Vector3I Min, Dims;
            public int AtX;
            public Vector3 Velocity;
        }

        private static readonly object Gate = new object();
        private static readonly Handed[] Out = new Handed[Most];
        private static int _out;
        private static Packed _packed;
        private static Vector3D _cameraThen;

        private static readonly List<One> Grids = new List<One>();
        private static readonly List<MyEntity> Near = new List<MyEntity>();
        private static readonly List<KeyValuePair<double, MyCubeGrid>> Order = new List<KeyValuePair<double, MyCubeGrid>>();
        private static int _tick, _idle;
        private static object _session;
        private static bool _repack;

        /// <summary>For the menu and the log.</summary>
        public static string Status = "Blocks over the rain: not looked at yet.";

        // ---- the game's thread ----------------------------------------------------------------------------------

        /// <summary>Each game update. Looks at blocks only while something falls within reach of the camera (Sky.FallsNear), whether or not it falls on the camera itself.</summary>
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

                if (session == null || MySector.MainCamera == null || !Sky.FallsNear || !WeatherState.ShelterEnabled)
                {
                    if (Grids.Count > 0 && (++_idle > 600 || !WeatherState.ShelterEnabled))
                        Let();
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
                Step(camera, now);
                if (_tick % 5 == 0)
                    LookAtDoors();
                if (_repack)
                    Pack();
                HandOut(camera);
            }
            catch (Exception ex)
            {
                string then = Faults.Stop(Faults.RainStops, ex);
                Plugin.Log("Looking at the blocks over the rain stopped. " + then + " " + ex);
                Let();
            }
        }

        private static void Find(Vector3D camera)
        {
            Near.Clear();
            Order.Clear();
            var sphere = new BoundingSphereD(camera, Reach);
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, Near);
            foreach (MyEntity entity in Near)
            {
                if (!(entity is MyCubeGrid grid) || grid.Physics == null || grid.MarkedForClose || grid.Closed)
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
                    Drop(n);
            }

            foreach (KeyValuePair<double, MyCubeGrid> one in Order)
            {
                if (Grids.Exists(g => ReferenceEquals(g.Grid, one.Value)))
                    continue;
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
            grid.OnBlockAdded += one.OnBlock;
            grid.OnBlockRemoved += one.OnBlock;
            grid.OnBlockIntegrityChanged += one.OnBlock;
            grid.OnGridSplit += one.OnGrids;
            grid.OnGridMerge += one.OnGrids;
        }

        private static void Drop(int n)
        {
            One one = Grids[n];
            Grids.RemoveAt(n);
            if (one.AtX >= 0)
                _repack = true;
            if (ReferenceEquals(_making, one))
                _making = null;
            if (!one.Hooked)
                return;

            one.Hooked = false;
            MyCubeGrid grid = one.Grid;
            try { grid.OnBlockAdded -= one.OnBlock; } catch { }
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
        private static Vector3I _min, _dims;
        private static int _block;
        private static double _tookMs;

        private static void Step(Vector3D camera, long now)
        {
            long began = Stopwatch.GetTimestamp();
            if (_making == null)
            {
                // One not looked at yet before any other, in their order; then the one that has waited longest among those that changed.
                One next = null;
                foreach (One one in Grids)
                {
                    if (one.Cells == null)
                    {
                        next = one;
                        break;
                    }

                    long since = now - one.Made;
                    if ((one.Changed && since > Rest || since > Anyway || Off(one, camera)) && (next == null || one.Made < next.Made))
                        next = one;
                }

                if (next == null)
                    return;

                next.Changed = false;
                _making = next;
                _tookMs = 0.0;
                Box(next.Grid, camera, out _min, out _dims);
                _cells = _spare != null && _spare.Length == _dims.X * _dims.Y * _dims.Z ? _spare : new ulong[_dims.X * _dims.Y * _dims.Z];
                if (ReferenceEquals(_cells, _spare))
                    Array.Clear(_cells, 0, _cells.Length);
                _spare = null;
                _block = 0;
                Doors.Clear();
                Blocks.Clear();
                Blocks.AddRange(next.Grid.GetBlocks());
            }

            while (_block < Blocks.Count)
            {
                MySlimBlock block = Blocks[_block++];
                try
                {
                    Add(block);
                }
                catch
                {
                    // (A block that has gone since the list was made: its going has marked the grid as changed, and it is looked at again.)
                }

                if ((_block & 7) == 0 && Stopwatch.GetTimestamp() - began > Slice)
                {
                    _tookMs += (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                    return;
                }
            }

            One done = _making;
            _making = null;
            Blocks.Clear();
            done.Made = now;
            bool same = done.Cells != null && done.Min == _min && done.Dims == _dims && Same(done.Cells, _cells) && Same(done.Doors, Doors);
            _spare = same ? _cells : done.Cells;
            if (!same)
            {
                done.Cells = _cells;
                done.Min = _min;
                done.Dims = _dims;
                done.Doors.Clear();
                done.Doors.AddRange(Doors);
                _repack = true;
            }

            _cells = null;
            _tookMs += (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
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

        private static void Add(MySlimBlock block)
        {
            if (!Scene.KeepsWeatherOff(block))
                return;

            Vector3I min = block.Min, max = block.Max;
            if (block.FatBlock is Sandbox.ModAPI.IMyDoor door)
            {
                // (Doors are kept apart, and put in as the picture is packed, so that one that opens does not have the whole grid looked at again.)
                Doors.Add(new Door { What = door, Min = min, Max = max, Shut = door.OpenRatio < 0.5f });
                return;
            }

            ulong[] shape = Shape(block);
            if (shape == null)
                return;
            int n = 0;
            for (int z = min.Z; z <= max.Z; z++)
                for (int y = min.Y; y <= max.Y; y++)
                    for (int x = min.X; x <= max.X; x++, n++)
                    {
                        int lx = x - _min.X, ly = y - _min.Y, lz = z - _min.Z;
                        if (lx >= 0 && ly >= 0 && lz >= 0 && lx < _dims.X && ly < _dims.Y && lz < _dims.Z)
                            _cells[lx + _dims.X * (ly + _dims.Y * lz)] |= shape[n];
                    }
        }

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

            Packed packed = null;
            if (wide > 0)
            {
                packed = new Packed { Cells = new ulong[wide * high * deep], X = wide, Y = high, Z = deep };
                foreach (One one in Grids)
                {
                    if (one.AtX < 0)
                        continue;
                    for (int z = 0; z < one.Dims.Z; z++)
                        for (int y = 0; y < one.Dims.Y; y++)
                            Array.Copy(one.Cells, one.Dims.X * (y + one.Dims.Y * z), packed.Cells, one.AtX + wide * (y + high * z), one.Dims.X);
                    foreach (Door door in one.Doors)
                    {
                        if (!door.Shut)
                            continue;
                        Vector3I a = Vector3I.Max(door.Min - one.Min, Vector3I.Zero), b = Vector3I.Min(door.Max - one.Min, one.Dims - 1);
                        for (int z = a.Z; z <= b.Z; z++)
                            for (int y = a.Y; y <= b.Y; y++)
                                for (int x = a.X; x <= b.X; x++)
                                    packed.Cells[one.AtX + x + wide * (y + high * z)] = ulong.MaxValue;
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
            _out = 0;
            foreach (One one in Grids)
            {
                if (one.AtX < 0 || _out >= Most)
                    continue;
                Out[_out++] = new Handed
                {
                    Grid = one.Grid, WorldInv = one.Grid.PositionComp.WorldMatrixNormalizedInv, Size = one.Grid.GridSize,
                    Min = one.Min, Dims = one.Dims, AtX = one.AtX, Velocity = one.Grid.Physics?.LinearVelocity ?? Vector3.Zero,
                };
            }
        }

        private static void HandOut(Vector3D camera)
        {
            lock (Gate)
            {
                if (_cameraThen == Vector3D.Zero || !Scene.CameraHooked)
                    Place(camera);
                for (int n = 0; n < _out; n++)
                    Out[n].Velocity = Out[n].Grid.Physics?.LinearVelocity ?? Vector3.Zero;
            }
        }

        private static void Place(Vector3D camera)
        {
            _cameraThen = camera;
            for (int n = 0; n < _out; n++)
            {
                MyCubeGrid grid = Out[n].Grid;
                if (grid != null && !grid.Closed && grid.PositionComp != null)
                    Out[n].WorldInv = grid.PositionComp.WorldMatrixNormalizedInv;
            }
        }

        /// <summary>From Scene's hook, at the moment the camera is sent to the renderer: where each grid is then, so that the two belong together (see Scene.CameraSent).</summary>
        public static void CameraSent(Vector3D camera)
        {
            lock (Gate)
                Place(camera);
        }

        private static void Let()
        {
            for (int n = Grids.Count - 1; n >= 0; n--)
                Drop(n);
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

        // The cells of a block, from its own lowest one on, x fastest: the same for every block of the kind that is turned the same way. Null: it keeps nothing off.
        private static ulong[] Shape(MySlimBlock block)
        {
            MyCubeBlockDefinition definition = block.BlockDefinition;
            bool armour = definition.CubeDefinition != null && block.FatBlock == null;

            // Not built up yet: while it is in its first stages a block is shown as a bare frame of girders, armour or not, and rain falls
            // through it. In its last stage (from two thirds on, for most) it is shown nearly whole, and goes by the faces of what is shown.
            // (Armour that is shown as armour, with no model of its own, is past all its stages: the game shows it so only then.)
            MyCubeBlockDefinition.BuildProgressModel[] stages = definition.BuildProgressModels;
            if (!armour && stages != null && stages.Length > 1 && block.BuildLevelRatio < stages[stages.Length - 2].BuildRatioUpperBound)
                return null;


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
                return shape;

            Vector3I dims = block.Max - block.Min + 1;
            int cells = dims.X * dims.Y * dims.Z;
            if (armour && cells == 1 && definition.CubeDefinition.CubeTopology != MyCubeTopology.Box)
                shape = new[] { Hull(Corners(definition.CubeDefinition.CubeTopology, block.Orientation)) };
            else if (!armour && model != null && model.GetTrianglesCount() > 0)
                shape = Faces(model, (Matrix)block.FatBlock.PositionComp.LocalMatrixRef, block.Min, dims, block.CubeGrid.GridSize);
            else
            {
                shape = new ulong[cells];
                for (int n = 0; n < cells; n++)
                    shape[n] = ulong.MaxValue;
            }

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

        // Which parts of a block's cells its model has faces in. (Only its faces: rain cannot get into it but through one of them.)
        private static ulong[] Faces(VRage.Game.Models.MyModel model, Matrix toGrid, Vector3I min, Vector3I dims, float size)
        {
            var parts = new float[dims.X * dims.Y * dims.Z * 64];
            Vector3 low = (Vector3)min - 0.5f;
            int count = model.GetTrianglesCount();
            for (int t = 0; t < count; t++)
            {
                VRage.Game.Models.MyTriangleVertexIndices at = model.GetTriangle(t);
                Cover(parts, dims, (Vector3.Transform(model.GetVertex(at.I0), toGrid) / size - low) * Parts, (Vector3.Transform(model.GetVertex(at.I1), toGrid) / size - low) * Parts,
                    (Vector3.Transform(model.GetVertex(at.I2), toGrid) / size - low) * Parts);
            }

            var shape = new ulong[dims.X * dims.Y * dims.Z];
            for (int n = 0; n < parts.Length; n++)
            {
                // (A fifth of a part's width: a rail or a wire through it does not keep the rain off what is under it.)
                if (parts[n] >= 0.2f)
                    shape[n >> 6] |= 1UL << (n & 63);
            }

            return shape;
        }

        /// <summary>Adds a face to how much of one there is in each part: gone over in pieces smaller than a part. The corners are in parts from the block's lowest corner.</summary>
        internal static void Cover(float[] parts, Vector3I dims, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 out_ = Vector3.Cross(b - a, c - a);
            float area = 0.5f * out_.Length();
            if (area < 1e-5f)
                return;

            // (A hair inwards: a panel that lies on the side of its cell is in that cell, not in the next.)
            out_ *= 0.02f / (2f * area);
            int cut = (int)Math.Ceiling(Math.Sqrt(Math.Max((b - a).LengthSquared(), Math.Max((c - b).LengthSquared(), (a - c).LengthSquared()))) / 0.6);
            cut = cut < 1 ? 1 : cut > 64 ? 64 : cut;
            Vector3 u = (b - a) / cut, v = (c - a) / cut;
            float each = area / (cut * cut);
            Vector3I most = dims * Parts - 1;
            for (int j = 0; j < cut; j++)
                for (int i = 0; i < 2 * (cut - j) - 1; i++)
                {
                    // (Pointing the one way and the other, in turn.)
                    float third = (i & 1) == 0 ? 1f / 3f : 2f / 3f;
                    Vector3 p = a + u * ((i >> 1) + third) + v * (j + third) - out_;
                    var at = new Vector3I((int)MathHelper.Clamp(p.X, 0f, most.X), (int)MathHelper.Clamp(p.Y, 0f, most.Y), (int)MathHelper.Clamp(p.Z, 0f, most.Z));
                    int cell = (at.X >> 2) + dims.X * ((at.Y >> 2) + dims.Y * (at.Z >> 2));
                    parts[cell * 64 + (at.X & 3) + ((at.Y & 3) << 2) + ((at.Z & 3) << 4)] += each;
                }
        }

        // ---- the drawing thread ---------------------------------------------------------------------------------

        private static Texture3D _texture;
        private static ShaderResourceView _view;
        private static Packed _sent;
        private static readonly Handed[] Mine = new Handed[Most];

        /// <summary>For the shader: the rows that turn a place from the camera into a cell, three to a grid; its box, and where it starts in the picture; and the way up the rain, in its cells.</summary>
        public static readonly Vector4[] Rows = new Vector4[Most * 3], Boxes = new Vector4[Most], Ways = new Vector4[Most];

        /// <summary>How many grids there are in those.</summary>
        public static int Count;

        /// <summary>The picture of which parts of their cells are solid (Texture3D&lt;uint2&gt;: 64 to a cell, x fastest, then y). Null: there is none.</summary>
        public static ShaderResourceView View => _view;

        /// <summary>Once a frame, before any drop is asked about. `falls`: how the drops go through the world, metres a second, as they are drawn.</summary>
        public static unsafe void HandOver(Device device, DeviceContext context, Vector3 falls)
        {
            int count;
            Packed packed;
            Vector3D camera;
            lock (Gate)
            {
                count = _out;
                packed = _packed;
                camera = _cameraThen;
                Array.Copy(Out, Mine, Most);
                for (int n = 0; n < Most; n++)
                    Mine[n].Grid = null;        // (not asked for here, and this list would hold on to the grids of a world that has been left, or for good to those of a copy that is replaced)
            }

            Count = 0;
            if (packed == null || count == 0)
                return;

            if (!ReferenceEquals(packed, _sent) || _texture == null)
            {
                Texture3DDescription is_ = _texture?.Description ?? default;
                if (_texture == null || is_.Width != packed.X || is_.Height != packed.Y || is_.Depth != packed.Z)
                {
                    Release();
                    _texture = new Texture3D(device, new Texture3DDescription
                    {
                        Width = packed.X, Height = packed.Y, Depth = packed.Z, MipLevels = 1, Format = Format.R32G32_UInt,
                        Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                    });
                    _view = new ShaderResourceView(device, _texture);
                }

                fixed (ulong* cells = packed.Cells)
                    context.UpdateSubresource(new SharpDX.DataBox((IntPtr)cells, packed.X * 8, packed.X * packed.Y * 8), _texture, 0);
                _sent = packed;
            }

            for (int n = 0; n < count; n++)
                Lay(n, Mine[n].WorldInv, Mine[n].Size, Mine[n].Min, Mine[n].Dims, Mine[n].AtX, camera, falls - Mine[n].Velocity);
            Count = count;
        }

        /// <summary>The numbers of one grid for the shader. `meets`: how the rain goes past it, metres a second.</summary>
        internal static void Lay(int n, in MatrixD worldInv, double size, Vector3I min, Vector3I dims, int atX, Vector3D camera, Vector3 meets)
        {
            // (A cell with index i has its middle at i times the cell's size in the grid's own measure, and so goes from half before to half past.)
            Vector3D here = Vector3D.Transform(camera, worldInv) / size + 0.5 - (Vector3D)min;
            Rows[n * 3] = new Vector4((float)(worldInv.M11 / size), (float)(worldInv.M21 / size), (float)(worldInv.M31 / size), (float)here.X);
            Rows[n * 3 + 1] = new Vector4((float)(worldInv.M12 / size), (float)(worldInv.M22 / size), (float)(worldInv.M32 / size), (float)here.Y);
            Rows[n * 3 + 2] = new Vector4((float)(worldInv.M13 / size), (float)(worldInv.M23 / size), (float)(worldInv.M33 / size), (float)here.Z);
            Boxes[n] = new Vector4(dims.X, dims.Y, dims.Z, atX);

            // Up the way it comes, a cell at a time along whichever of the grid's sides it goes fastest by.
            var up = new Vector3(-Row(Rows[n * 3], meets), -Row(Rows[n * 3 + 1], meets), -Row(Rows[n * 3 + 2], meets));
            float most = up.AbsMax();
            Ways[n] = most < 1e-6f ? Vector4.Zero : new Vector4(up / most, 0f);
        }

        private static float Row(Vector4 row, Vector3 way)
        {
            return row.X * way.X + row.Y * way.Y + row.Z * way.Z;
        }

        /// <summary>With the other pictures of the sky (Sky.Release).</summary>
        public static void Release()
        {
            _sent = null;
            ShaderResourceView view = _view;
            Texture3D texture = _texture;
            _view = null;
            _texture = null;
            try { view?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
        }
    }
}
