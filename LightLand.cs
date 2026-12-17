using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Engine.Utils;
using Sandbox.Engine.Voxels;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.WorldEnvironment;
using Sandbox.Game.World;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRage.Voxels;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The rock and the trees round the camera, for the light from all round (LightLattice.cs): a box of cells, 160 metres wide and 70 high, lying level where the camera is and standing still
    /// in the world, each cell of 2.5 metres with which of its 64 parts are solid. The rock is the game's own record of it, read as RainTops reads it (on a thread of the plugin's own, in
    /// pieces of sixteen metres), so a cave, an overhang and a dug pit are in it; the trees are the game's list of what it has planted, each as a crown that lets some light through. The
    /// box goes on with the camera ten metres at a time, and then only what has newly come into it is worked out.
    /// </summary>
    internal static class LightLand
    {
        public const double Size = 2.5;
        public const int Across = 64, High = 28, Go = 4;       // cells; and how many it goes on by
        private const int MostTrees = 400;

        /// <summary>One tree.</summary>
        internal struct Tree
        {
            public Vector3D Foot;
            public Vector3 Up;
            public float Tall, Half;        // metres
            public bool Pointed;
        }

        /// <summary>What a box is to be made of. The worker's own once it has begun.</summary>
        internal sealed class Plan
        {
            public long Frame;
            public MatrixD World, Inv;      // the box's axes: its own metres into the world, and back
            public Vector3I Min;
            public RainGround[] Grounds;
            public Tree[] Trees;
            public uint Colour;
            public bool Afresh;             // nothing of the last one may be kept
        }

        private sealed class Ground : RainGround
        {
            public readonly MyVoxelBase Voxel;
            private readonly VRage.Game.Voxels.IMyStorage _storage;
            private readonly MatrixD _placed;
            private MyStorageData _data;

            public Ground(MyVoxelBase voxel, VRage.Game.Voxels.IMyStorage storage)
            {
                Voxel = voxel;
                _storage = storage;
                _placed = voxel.PositionComp.WorldMatrixInvScaled;
                MatrixD into = _placed;
                into.Translation += (Vector3D)(voxel.Size / 2) + (Vector3D)voxel.StorageMin;
                Into = into;
                Low = voxel.StorageMin;
                Top = voxel.StorageMin + voxel.Size;
                voxel.RangeChanged += Dug;
            }

            public bool Is(MyVoxelBase voxel, VRage.Game.Voxels.IMyStorage storage) => ReferenceEquals(voxel, Voxel) && ReferenceEquals(storage, _storage) && voxel.PositionComp.WorldMatrixInvScaled == _placed;

            public void Let()
            {
                try { Voxel.RangeChanged -= Dug; } catch { }
            }

            private void Dug(MyVoxelBase voxel, Vector3I min, Vector3I max, MyStorageDataTypeFlags what)
            {
                if ((what & MyStorageDataTypeFlags.Content) != 0)
                    Changed.Enqueue(new BoundingBoxI(min, max));
            }

            public override bool Read(int lod, Vector3I first, byte[] into) => RainTops.ReadStored(_storage, ref _data, lod, first, into);
        }

        private static readonly List<MyVoxelBase> Near = new List<MyVoxelBase>();
        private static readonly List<MyEntity> Sectors = new List<MyEntity>();
        private static Ground[] _grounds = new Ground[0];
        private static object _session;
        private static Task _work;
        private static Plan _asked, _last;
        private static LightLattice.LandBox _made;
        private static long _frame, _madeAt, _treesSaid;
        private static Vector3D _anchor;
        private static Vector3 _up;
        private static MatrixD _world, _inv;
        private static int _tick;
        private static float _over;             // how high the camera is over the ground

        public static string Status = "The land's light: not looked at yet.";

        /// <summary>The newest box, and the place its fine points go round, for a camera that is now here; null: none.</summary>
        public static LightLattice.LandBox Hand(Vector3D camera)
        {
            LightLattice.LandBox made = Volatile.Read(ref _made);
            if (made != null)
                made.Focus = camera - (Vector3D)_up * Math.Max(_over - 12f, 0f);
            return made;
        }

        /// <summary>Each game update. An error in it stops the light by lattices alone (the drawing thread then lets go of it), and not the update it is called from.</summary>
        public static void Update()
        {
            try
            {
                Follow();
            }
            catch (Exception ex)
            {
                string then = Faults.Stop(Faults.Lattice, ex);
                try { Reset(); } catch { }
                Plugin.Log("Light by lattices stopped, at the rock and the trees: the light from all round is as it was before it. " + then + " " + ex);
            }
        }

        private static void Follow()
        {
            object session = MySession.Static;
            if (!ReferenceEquals(session, _session))
            {
                Reset();
                _session = session;
            }

            if (session == null || MySector.MainCamera == null || !LightLattice.Wanted || WeatherState.LatticeLand < 0.5f)
            {
                if (_grounds.Length > 0 || _made != null)
                    Reset();
                return;
            }

            if (_work != null && _work.IsFaulted)
            {
                Exception ex = _work.Exception?.GetBaseException() ?? new InvalidOperationException("unknown");
                _work = null;
                throw ex;
            }

            if (_tick++ % 6 != 0 || _work != null && !_work.IsCompleted)
                return;
            if (_asked != null)
            {
                _last = _asked;
                _asked = null;
            }

            Vector3D camera = MySector.MainCamera.Position;
            PlanetFacts body = Planets.Now.Ground;
            Vector3 up = body != null ? (Vector3)Vector3D.Normalize(camera - body.Centre) : Vector3.Up;
            _over = 0f;
            if (body?.Planet != null && !body.Planet.Closed)
                _over = (float)Vector3D.Dot(camera - body.Planet.GetClosestSurfacePointGlobal(ref camera), (Vector3D)up);
            if (_over > 150f)
            {
                Volatile.Write(ref _made, null);
                _last = null;
                Status = "The land's light: none, the ground is far below.";
                return;
            }

            // (New axes after a kilometre and a half, or on another body; all is begun anew then.)
            if (_frame == 0 || Vector3D.DistanceSquared(camera, _anchor) > 1500.0 * 1500.0 || Vector3.Dot(up, _up) < 0.999f)
            {
                _frame++;
                _anchor = camera;
                _up = up;
                _world = MatrixD.CreateWorld(camera, Vector3D.CalculatePerpendicularVector((Vector3D)up), (Vector3D)up);
                _inv = MatrixD.Invert(_world);
                _last = null;
            }

            Look(camera);
            Vector3D at = Vector3D.Transform(camera - (Vector3D)_up * Math.Max(_over - 12f, 0f), _inv) / Size;
            Vector3I want = new Vector3I(Corner(at.X, Across, _last?.Min.X), Corner(at.Y, High, _last?.Min.Y), Corner(at.Z, Across, _last?.Min.Z));
            bool dug = false;
            foreach (Ground ground in _grounds)
                dug |= !ground.Changed.IsEmpty;
            uint colour = Colour();
            bool same = _last != null && _last.Frame == _frame && Same(_last.Grounds, _grounds);
            bool again = !same || dug || _last.Colour != colour || Stopwatch.GetTimestamp() - _madeAt > 20 * Stopwatch.Frequency;
            if (!again && want == _last.Min)
                return;

            _asked = new Plan { Frame = _frame, World = _world, Inv = _inv, Min = want, Grounds = _grounds, Trees = Trees(body?.Planet, want), Colour = colour, Afresh = again };
            Plan plan = _asked;
            LightLattice.LandBox had = _made;
            _madeAt = Stopwatch.GetTimestamp();
            _work = Task.Factory.StartNew(() =>
            {
                ThreadPriority was = Thread.CurrentThread.Priority;
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                try
                {
                    var took = Stopwatch.StartNew();
                    Volatile.Write(ref _made, Maker.Make(plan, had));
                    Status = "The land's light: " + plan.Grounds.Length + " bodies of rock and " + plan.Trees.Length + " trees within reach, the last look at them took " + took.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms.";
                }
                finally
                {
                    Thread.CurrentThread.Priority = was;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        // Where the box is to begin along one line: in steps, and not moved before the camera is well past the middle of the one it has.
        private static int Corner(double at, int many, int? had)
        {
            double want = at + 0.5 - many / 2;
            return had.HasValue && Math.Abs(want - had.Value) < Go * 0.75 ? had.Value : (int)Math.Round(want / Go) * Go;
        }

        private static bool Same(RainGround[] one, RainGround[] two)
        {
            if (one.Length != two.Length)
                return false;
            for (int n = 0; n < one.Length; n++)
                if (!ReferenceEquals(one[n], two[n]))
                    return false;
            return true;
        }

        // What the ground throws back, as the lattices have it: earth and grass, and white as snow lies on it. (In few steps: each has all points ask again.)
        internal static Vector3 Gives()
        {
            float snow = Planets.Now.Bare != null ? 0f : (float)Math.Round(MathHelper.Clamp(GroundRecord.HereSnow * 1.5f, 0f, 1f) * 4f) / 4f;
            Vector3 bare = Planets.Now.Bare != null ? new Vector3(0.13f, 0.13f, 0.13f) : new Vector3(0.175f, 0.16f, 0.085f);
            return bare + (new Vector3(0.75f, 0.77f, 0.8f) - bare) * snow;
        }

        private static uint Colour()
        {
            Vector3 c = Gives();
            return (uint)(c.X * 255f + 0.5f) | (uint)(c.Y * 255f + 0.5f) << 8 | (uint)(c.Z * 255f + 0.5f) << 16 | 0xff000000u;
        }

        private static void Look(Vector3D camera)
        {
            var box = new BoundingBoxD(camera - 130.0, camera + 130.0);
            Near.Clear();
            MyGamePruningStructure.GetAllVoxelMapsInBox(ref box, Near);
            if (Near.Count > 64)
            {
                Near.Sort((one, two) => one.PositionComp.WorldAABB.DistanceSquared(camera).CompareTo(two.PositionComp.WorldAABB.DistanceSquared(camera)));
                Near.RemoveRange(64, Near.Count - 64);
            }

            var found = new List<Ground>();
            foreach (MyVoxelBase voxel in Near)
            {
                if (voxel == null || voxel.Closed || voxel.MarkedForClose || !ReferenceEquals(voxel.RootVoxel, voxel))
                    continue;
                VRage.Game.Voxels.IMyStorage storage = voxel.Storage;
                if (storage == null || storage.Closed)
                    continue;
                found.Add(Array.Find(_grounds, g => g.Is(voxel, storage) && !g.Gone) ?? new Ground(voxel, storage));
            }

            Near.Clear();
            found.Sort((one, two) => one.Voxel.EntityId.CompareTo(two.Voxel.EntityId));
            foreach (Ground ground in _grounds)
                if (!found.Contains(ground))
                    ground.Let();
            if (!Same(found.ToArray(), _grounds))
                _grounds = found.ToArray();
        }

        // The trees whose crowns may reach into the box. (Game thread: the list of what is planted is the game's, and changes as one is felled.)
        private static Tree[] Trees(MyPlanet planet, Vector3I min)
        {
            var trees = new List<Tree>();
            try
            {
                MyPlanetEnvironmentComponent planted = null;
                if (planet == null || !planet.Components.TryGet(out planted) || planted == null)
                    return trees.ToArray();
                Vector3D middle = Vector3D.Transform(((Vector3D)min - 0.5 + new Vector3D(Across, High, Across) * 0.5) * Size, _world);
                var box = new BoundingBoxD(middle - 100.0, middle + 100.0);
                Sectors.Clear();
                planted.GetSectorsInRange(ref box, Sectors);
                var kinds = new Dictionary<short, MyModel>();
                foreach (MyEntity one in Sectors)
                {
                    if (!(one is MyEnvironmentSector sector) || sector.IsClosed || sector.DataView?.Items == null)
                        continue;
                    var items = sector.DataView.Items;
                    for (int n = 0; n < items.Count && trees.Count < 4000; n++)
                    {
                        ItemInfo item = items[n];
                        if (item.ModelIndex < 0)
                            continue;
                        if (!kinds.TryGetValue(item.ModelIndex, out MyModel model))
                        {
                            string path = planted.GetModelForId(item.ModelIndex)?.Model;
                            bool tree = path != null && path.IndexOf("tree", StringComparison.OrdinalIgnoreCase) >= 0 && path.IndexOf("stump", StringComparison.OrdinalIgnoreCase) < 0;
                            kinds[item.ModelIndex] = model = tree ? MyModels.GetModelOnlyData(path) : null;
                        }

                        if (model == null)
                            continue;
                        Vector3D foot = sector.SectorCenter + item.Position;
                        if (box.Contains(foot) == ContainmentType.Disjoint)
                            continue;
                        Vector3 half = model.BoundingBox.HalfExtents;
                        string name = model.AssetName ?? string.Empty;
                        trees.Add(new Tree
                        {
                            Foot = foot, Up = Vector3.Transform(Vector3.Up, item.Rotation), Tall = model.BoundingBox.Max.Y, Half = Math.Min(half.X, half.Z),
                            Pointed = name.IndexOf("pine", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("spruce", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("snow", StringComparison.OrdinalIgnoreCase) >= 0,
                        });
                    }
                }

                if (trees.Count > MostTrees)
                {
                    trees.Sort((a, b) => Vector3D.DistanceSquared(a.Foot, middle).CompareTo(Vector3D.DistanceSquared(b.Foot, middle)));
                    trees.RemoveRange(MostTrees, trees.Count - MostTrees);
                }
            }
            catch (Exception ex)
            {
                // (Without its trees the land is still the land.)
                if (_treesSaid == 0)
                    Plugin.Log("The land's light: the trees could not be read, and throw no shade in the light from all round. " + ex);
                _treesSaid = 1;
                trees.Clear();
            }

            Sectors.Clear();
            return trees.ToArray();
        }

        /// <summary>Another world, the switch turned off, or the plugin unloaded: the events are let go of and the worker has ended when this returns. Game thread.</summary>
        public static void Reset()
        {
            try { _work?.Wait(3000); } catch { }
            _work = null;
            foreach (Ground ground in _grounds)
                ground.Let();
            _grounds = new Ground[0];
            _asked = _last = null;
            Volatile.Write(ref _made, null);
            _tick = 0;
            _frame++;
            _anchor = new Vector3D(double.MaxValue / 1e200);
            Status = "The land's light: not looked at.";
        }

        // ---- the worker's -------------------------------------------------------------------------------------------------

        /// <summary>Works out a box. One thread at a time. (Apart from the game: LightCheck tries it on ground of its own.)</summary>
        internal static class Maker
        {
            private static readonly byte[] ReadInto = new byte[RainGround.Piece.Count];
            private static readonly RainGround.Piece Nothing = new RainGround.Piece { Kind = RainGround.Piece.Nothing };

            public static LightLattice.LandBox Make(Plan plan, LightLattice.LandBox had)
            {
                var parts = new FallShadow.Blocks { X = Across, Y = High, Z = Across, Light = new ulong[2 * Across * High * Across], Bright = new uint[Across * High * Across] };
                foreach (RainGround ground in plan.Grounds)
                    Forget(ground);
                bool keeps = !plan.Afresh && had != null && had.Frame == plan.Frame;
                foreach (RainGround ground in plan.Grounds)
                    Rock(plan, ground, parts, keeps ? had : null);
                if (keeps)
                    Keep(plan, parts, had);
                foreach (Tree tree in plan.Trees)
                    Grow(plan, tree, parts);
                return new LightLattice.LandBox { Parts = parts, Frame = plan.Frame, WorldInv = plan.Inv, Size = Size, Min = plan.Min };
            }

            private static void Keep(Plan plan, FallShadow.Blocks parts, LightLattice.LandBox had)
            {
                Vector3I low = Vector3I.Max(plan.Min, had.Min), high = Vector3I.Min(plan.Min, had.Min) + new Vector3I(Across, High, Across);
                if (low.X >= high.X)
                    return;
                for (int z = low.Z; z < high.Z; z++)
                    for (int y = low.Y; y < high.Y; y++)
                    {
                        int to = low.X - plan.Min.X + Across * (y - plan.Min.Y + High * (z - plan.Min.Z)), from = low.X - had.Min.X + Across * (y - had.Min.Y + High * (z - had.Min.Z));
                        Array.Copy(had.Parts.Light, 2 * from, parts.Light, 2 * to, 2 * (high.X - low.X));
                        Array.Copy(had.Parts.Bright, from, parts.Bright, to, high.X - low.X);
                    }
            }

            private static bool Within(Vector3I cell, LightLattice.LandBox had)
            {
                Vector3I at = cell - had.Min;
                return at.X >= 0 && at.Y >= 0 && at.Z >= 0 && at.X < Across && at.Y < High && at.Z < Across;
            }

            private static void Rock(Plan plan, RainGround ground, FallShadow.Blocks parts, LightLattice.LandBox had)
            {
                MatrixD into = plan.World * ground.Into;       // from the box's metres to the ground's samples
                Vector3D ex = Vector3D.TransformNormal(new Vector3D(Size / 4.0, 0, 0), into), ey = Vector3D.TransformNormal(new Vector3D(0, Size / 4.0, 0), into), ez = Vector3D.TransformNormal(new Vector3D(0, 0, Size / 4.0), into);
                double reach = Size * 0.87 + 1.0;
                for (int z = 0; z < Across; z++)
                    for (int y = 0; y < High; y++)
                        for (int x = 0; x < Across; x++)
                        {
                            Vector3I cell = plan.Min + new Vector3I(x, y, z);
                            if (had != null && Within(cell, had))
                                continue;
                            Vector3D middle = Vector3D.Transform((Vector3D)cell * Size, into);
                            if (middle.X < ground.Low.X - reach || middle.Y < ground.Low.Y - reach || middle.Z < ground.Low.Z - reach || middle.X > ground.Top.X + reach || middle.Y > ground.Top.Y + reach || middle.Z > ground.Top.Z + reach)
                                continue;

                            // Nothing in any of the pieces it lies in, or all of them full: it need not be looked at part by part.
                            Vector3I a = Vector3I.Floor(middle - reach) >> 4, b = Vector3I.Floor(middle + reach) >> 4;
                            bool full = true, empty = true;
                            for (int pz = a.Z; pz <= b.Z; pz++)
                                for (int py = a.Y; py <= b.Y; py++)
                                    for (int px = a.X; px <= b.X; px++)
                                    {
                                        byte kind = At(ground, px, py, pz).Kind;
                                        full &= kind == RainGround.Piece.All;
                                        empty &= kind == RainGround.Piece.Nothing;
                                    }

                            if (empty)
                                continue;
                            int at = x + Across * (y + High * z);
                            ulong low = 0, high = 0;
                            if (full)
                                low = high = ulong.MaxValue;
                            else
                                for (int part = 0; part < 64; part++)
                                {
                                    Vector3D p = middle + ex * ((part & 3) - 1.5) + ey * ((part >> 2 & 3) - 1.5) + ez * ((part >> 4) - 1.5);
                                    if (Fill(ground, p) < 127f)
                                        continue;
                                    if (part < 32)
                                        low |= 3UL << part * 2;
                                    else
                                        high |= 3UL << (part - 32) * 2;
                                }

                            if ((low | high) == 0)
                                continue;
                            parts.Light[2 * at] |= low;
                            parts.Light[2 * at + 1] |= high;
                            parts.Bright[at] = plan.Colour;
                        }
            }

            private static float Fill(RainGround ground, Vector3D p)
            {
                int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y), z = (int)Math.Floor(p.Z);
                float u = (float)(p.X - x), v = (float)(p.Y - y), w = (float)(p.Z - z);
                float a = Mix(Mix(One(ground, x, y, z), One(ground, x + 1, y, z), u), Mix(One(ground, x, y + 1, z), One(ground, x + 1, y + 1, z), u), v);
                float b = Mix(Mix(One(ground, x, y, z + 1), One(ground, x + 1, y, z + 1), u), Mix(One(ground, x, y + 1, z + 1), One(ground, x + 1, y + 1, z + 1), u), v);
                return Mix(a, b, w);
            }

            private static float Mix(float a, float b, float t) => a + (b - a) * t;

            private static float One(RainGround ground, int x, int y, int z)
            {
                RainGround.Piece piece = At(ground, x >> 4, y >> 4, z >> 4);
                return piece.Kind == RainGround.Piece.Nothing ? 0f : piece.Kind == RainGround.Piece.All ? 255f : piece.Full[(x & 15) + ((y & 15) << 4) + ((z & 15) << 8)];
            }

            private static RainGround _lastOf;
            private static RainGround.Piece _lastPiece;
            private static Vector3I _lastAt;

            private static RainGround.Piece At(RainGround ground, int x, int y, int z)
            {
                if (ReferenceEquals(ground, _lastOf) && _lastAt.X == x && _lastAt.Y == y && _lastAt.Z == z)
                    return _lastPiece;
                long key = ((long)(x & 0xFFFFF) << 40) | ((long)(y & 0xFFFFF) << 20) | (uint)(z & 0xFFFFF);
                if (!ground.Known.TryGetValue(key, out RainGround.Piece piece))
                {
                    var first = new Vector3I(x, y, z) * RainGround.Piece.Wide;
                    if (first.X >= ground.Top.X || first.Y >= ground.Top.Y || first.Z >= ground.Top.Z || first.X + 15 < ground.Low.X || first.Y + 15 < ground.Low.Y || first.Z + 15 < ground.Low.Z)
                        piece = Nothing;
                    else if (!ground.Read(0, first, ReadInto))
                    {
                        ground.Gone = true;
                        piece = Nothing;
                    }
                    else
                    {
                        bool any = false, all = true;
                        foreach (byte one in ReadInto)
                        {
                            any |= one > 0;
                            all &= one == 255;
                        }

                        piece = new RainGround.Piece { Kind = !any ? RainGround.Piece.Nothing : all ? RainGround.Piece.All : RainGround.Piece.Some, Full = any && !all ? (byte[])ReadInto.Clone() : null };
                    }

                    ground.Known[key] = piece;
                }

                _lastOf = ground;
                _lastAt = new Vector3I(x, y, z);
                return _lastPiece = piece;
            }

            // What has been dug since it was read is not known any more; and when much has been gone through, all is read again as it comes.
            private static void Forget(RainGround ground)
            {
                _lastOf = null;
                if (ground.Known.Count > 8000)
                    ground.Known.Clear();
                while (ground.Changed.TryDequeue(out BoundingBoxI box))
                {
                    Vector3I min = (box.Min - 1) >> 4, max = (box.Max + 1) >> 4, across = max - min + 1;
                    if ((long)across.X * across.Y * across.Z > 4096)
                    {
                        ground.Known.Clear();
                        continue;
                    }

                    for (int z = min.Z; z <= max.Z; z++)
                        for (int y = min.Y; y <= max.Y; y++)
                            for (int x = min.X; x <= max.X; x++)
                                ground.Known.Remove(((long)(x & 0xFFFFF) << 40) | ((long)(y & 0xFFFFF) << 20) | (uint)(z & 0xFFFFF));
                }
            }

            // A crown: an egg on the upper two thirds of a broad tree, a cone nearly down to the foot for a pointed one. Each part of it lets 85 % through, so that the middle of a crown six metres across lets about a fifth.
            private static void Grow(Plan plan, Tree tree, FallShadow.Blocks parts)
            {
                Vector3D foot = (Vector3D.Transform(tree.Foot, plan.Inv) / Size - (Vector3D)plan.Min + 0.5) * 4.0, up = Vector3D.TransformNormal((Vector3D)tree.Up, plan.Inv);
                double tall = tree.Tall / Size * 4.0, half = tree.Half / Size * 4.0 * 0.8, begins = tree.Pointed ? 0.12 * tall : 0.35 * tall;
                if (tall < 4.0 || half < 1.0)
                    return;
                Vector3D middle = foot + up * (tall * 0.5);
                double reach = Math.Sqrt(tall * tall * 0.25 + half * half) + 1.0;
                Vector3I a = Vector3I.Max(Vector3I.Floor(middle - reach), Vector3I.Zero), b = Vector3I.Min(Vector3I.Floor(middle + reach), new Vector3I(Across, High, Across) * 4 - 1);
                const uint leaf = 0xff000000u | 14u | 24u << 8 | 8u << 16;
                for (int z = a.Z; z <= b.Z; z++)
                    for (int y = a.Y; y <= b.Y; y++)
                        for (int x = a.X; x <= b.X; x++)
                        {
                            Vector3D off = new Vector3D(x + 0.5, y + 0.5, z + 0.5) - foot;
                            double h = Vector3D.Dot(off, up);
                            if (h < begins || h > tall)
                                continue;
                            double r = (off - up * h).Length(), share = (h - begins) / (tall - begins), wide = tree.Pointed ? half * (1.0 - share) : half * 2.0 * Math.Sqrt(share * (1.0 - share));
                            if (r > wide)
                                continue;
                            int cell = (x >> 2) + Across * ((y >> 2) + High * (z >> 2)), part = (x & 3) + 4 * (y & 3) + 16 * (z & 3), word = 2 * cell + (part >> 5), shift = (part & 31) * 2;
                            if ((parts.Light[word] >> shift & 3) == 0)
                                parts.Light[word] |= 1UL << shift;
                            if (parts.Bright[cell] == 0)
                                parts.Bright[cell] = leaf;
                        }
            }
        }
    }
}
