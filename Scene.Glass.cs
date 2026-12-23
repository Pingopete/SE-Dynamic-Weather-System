using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRageMath;
using VRageRender.Import;
using VRageRender.Models;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where the glass is: on every grid near the camera, for the drops on windows (ShelterFeed.RunDrops and DropSim.cs), which are worked out
    /// only where there is glass to see them on. Glass is told by what it is drawn with, never by a block's name, so that windows of mods
    /// and doors with a pane in them count as well.
    /// </summary>
    internal static partial class Scene
    {
        /// <summary>One block's glass, or one of its moving parts': a ball round it, and the ways its panes face. In the metres of the grid it is on.</summary>
        internal struct GlassItem
        {
            public PaneWater Water;     // the same physical glass, even across surveys and changes of the camera grid
            public Vector3 Centre;
            public float Radius;
            public Vector3[] Faces;     // unit; one of each pair of opposite ways is enough
            public GlassPlace[] Places; // places spread over its panes, in the frame of the model (all blocks of a kind share them)
            public GlassFace[] Outer;   // the faces of its panes that something can land on, likewise; null: not known
            public Matrix At;           // and where that model stands on the grid
        }

        /// <summary>A place on a pane: what is asked whether the rain reaches it (PaneShadow.cs).</summary>
        internal struct GlassPlace
        {
            public Vector3 At, Normal;  // (the normal is out of one of its two faces, whichever)
        }

        /// <summary>A triangle of a pane that has no other glass before it, on the one side or on the other: where rain lands on the pane and is seen to (Splashes.Panes.cs).</summary>
        internal struct GlassFace
        {
            public Vector3 A, B, C, Normal;     // (the normal: one of its two ways out)
            public float Area;
            public bool Along, Against;         // open on the side the normal is on; and on the other
        }

        /// <summary>All the glass of one grid. Made whole by the game's thread and never changed afterwards.</summary>
        internal sealed class GlassList
        {
            public long Grid;
            public GlassItem[] Items;
            public bool Unknown;        // it could not be read: there may be glass anywhere
        }

        // What one model has of glass, in the model's own frame. Read once and kept.
        private sealed class ModelGlass
        {
            public Vector3 Centre;
            public float Radius;
            public Vector3[] Faces;
            public ModelTriangle[] Triangles;       // the glass alone
            public GlassPlace[] Places;
            public GlassFace[] Outer;
        }

        private static readonly Dictionary<MyModel, ModelGlass> GlassOfModels = new Dictionary<MyModel, ModelGlass>();
        // Weak keys keep the small coverage record alive while the real window exists.
        // A replacement block at the same coordinates starts with its own record.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MyEntity, PaneWater> PaneWaterByPart
            = new System.Runtime.CompilerServices.ConditionalWeakTable<MyEntity, PaneWater>();

        // A model's glass, or null if it has none.
        private static ModelGlass GlassOf(MyModel model)
        {
            if (model == null)
                return null;
            if (GlassOfModels.TryGetValue(model, out ModelGlass known))
                return known;

            ModelGlass glass = null;
            List<MyMesh> meshes = model.GetMeshList();
            if (meshes != null)
            {
                var triangles = new List<ModelTriangle>();
                int all = model.GetTrianglesCount();
                foreach (MyMesh mesh in meshes)
                {
                    if (mesh.Material == null || mesh.Material.DrawTechnique != MyMeshDrawTechnique.GLASS)
                        continue;

                    for (int t = mesh.TriStart; t < mesh.TriStart + mesh.TriCount && t < all; t++)
                    {
                        MyTriangleVertexIndices corners = model.GetTriangle(t);
                        triangles.Add(TriangleOf(model.GetVertex(corners.I0), model.GetVertex(corners.I1), model.GetVertex(corners.I2), true));
                    }
                }

                glass = GlassFrom(triangles);
            }

            GlassOfModels[model] = glass;
            return glass;
        }

        internal static ModelTriangle TriangleOf(Vector3 a, Vector3 b, Vector3 c, bool glass)
        {
            return new ModelTriangle
            {
                A = a, B = b, C = c, Glass = glass,
                Size = (float)Math.Sqrt(Math.Max((b - a).LengthSquared(), Math.Max((c - b).LengthSquared(), (a - c).LengthSquared()))),
            };
        }

        // The ball round some panes and the ways they face.
        private static ModelGlass GlassFrom(List<ModelTriangle> triangles)
        {
            if (triangles.Count == 0)
                return null;

            BoundingBox box = BoundingBox.CreateInvalid();
            var faces = new List<Vector3>();
            foreach (ModelTriangle triangle in triangles)
            {
                box.Include(triangle.A);
                box.Include(triangle.B);
                box.Include(triangle.C);
                Vector3 normal = Vector3.Cross(triangle.B - triangle.A, triangle.C - triangle.A);
                float length = normal.Length();
                if (length < 1e-7f)
                    continue;

                normal /= length;
                bool had = false;
                foreach (Vector3 face in faces)
                    had |= Math.Abs(Vector3.Dot(face, normal)) > 0.985f;        // (ten degrees: which of three maps a pane reads is told well enough)
                if (!had && faces.Count < 32)
                    faces.Add(normal);
            }

            return new ModelGlass { Centre = box.Center, Radius = box.HalfExtents.Length(), Faces = faces.ToArray(), Triangles = triangles.ToArray(), Places = PlacesOn(triangles), Outer = OuterOf(triangles) };
        }

        // A pane is a flat box, and some are two or three behind one another: what comes to it from one side lands on the first face there, not on those behind.
        private const float PaneThick = 0.3f;       // metres: glass no further before a face than this is of the same pane
        private const int OuterMost = 4000;         // (a model with more triangles of glass than this is not gone through. The most any block of the game has is 1730)

        internal static GlassFace[] OuterOf(List<ModelTriangle> triangles)
        {
            if (triangles.Count > OuterMost)
                return null;
            var all = new GlassFace[triangles.Count];
            for (int n = 0; n < all.Length; n++)
            {
                ModelTriangle t = triangles[n];
                Vector3 normal = Vector3.Cross(t.B - t.A, t.C - t.A);
                float twice = normal.Length();
                all[n] = new GlassFace { A = t.A, B = t.B, C = t.C, Area = twice * 0.5f, Normal = twice > 1e-7f ? normal / twice : Vector3.Zero, Along = true, Against = true };
            }

            var outer = new List<GlassFace>();
            for (int n = 0; n < all.Length; n++)
            {
                GlassFace face = all[n];
                if (face.Area < 1e-4f)
                    continue;
                Vector3 middle = (face.A + face.B + face.C) / 3f;
                for (int m = 0; m < all.Length && (face.Along || face.Against); m++)
                {
                    float far = triangles[m].Size + PaneThick;
                    if (m == n || Vector3.DistanceSquared(all[m].A, middle) > far * far)
                        continue;
                    float faces = Vector3.Dot(all[m].Normal, face.Normal);
                    if (Math.Abs(faces) < 0.8f)
                        continue;
                    float over = Vector3.Dot(all[m].A - middle, all[m].Normal) / faces;       // (how far along the normal the plane of the other is)
                    if (Math.Abs(over) > PaneThick)
                        continue;
                    bool same = Math.Abs(over) < 1e-3f;       // (the same place drawn twice, once for each side: the first of the two counts)
                    if (same ? m > n : over > 0f ? !face.Along : !face.Against)
                        continue;
                    if (!Crosses(triangles[m], middle, face.Normal))
                        continue;
                    if (same || over > 0f)
                        face.Along = false;
                    if (same || over < 0f)
                        face.Against = false;
                }

                if (face.Along || face.Against)
                    outer.Add(face);
            }

            return outer.ToArray();
        }

        private const float PlacesApart = 0.35f;

        /// <summary>Places spread over some panes, some 0.35 m from one another: both faces of a pane, and all that faces nearly the same way in so small a piece of it, are one place.</summary>
        internal static GlassPlace[] PlacesOn(List<ModelTriangle> triangles)
        {
            var found = new Dictionary<Vector4I, Vector4[]>();      // by which piece, and which axis it faces most: the places in it by their share of the glass, and the ways they face
            foreach (ModelTriangle t in triangles)
            {
                Vector3 normal = Vector3.Cross(t.B - t.A, t.C - t.A);
                float area = normal.Length() * 0.5f;
                if (area < 1e-8f)
                    continue;

                normal /= area * 2f;
                int axis = AxisOf(normal), cuts = Math.Min((int)(t.Size / (PlacesApart * 0.7f)) + 1, 60);
                if (normal.GetDim(axis) < 0f)
                    normal = -normal;
                float share = area / (cuts * cuts);
                Vector3 u = (t.B - t.A) / cuts, v = (t.C - t.A) / cuts;
                for (int i = 0; i < cuts; i++)
                for (int j = 0; j < 2 * (cuts - i) - 1; j++)
                {
                    // (The middles of the small triangles it is cut into: the upright ones, and between them those on their heads.)
                    float across = (j >> 1) + ((j & 1) == 0 ? 1f / 3f : 2f / 3f), along = i + ((j & 1) == 0 ? 1f / 3f : 2f / 3f);
                    Vector3 at = t.A + u * along + v * across;
                    var key = new Vector4I((int)Math.Floor(at.X / PlacesApart + 0.5f), (int)Math.Floor(at.Y / PlacesApart + 0.5f), (int)Math.Floor(at.Z / PlacesApart + 0.5f), axis);
                    if (!found.TryGetValue(key, out Vector4[] sum))
                        found[key] = sum = new Vector4[2];
                    sum[0] += new Vector4(at * share, share);
                    sum[1] += new Vector4(normal * share, 0f);
                }
            }

            // (The rims of a pane are glass too, and nobody looks at those.)
            var places = new List<GlassPlace>(found.Count);
            foreach (bool all in new[] { false, true })
            {
                foreach (Vector4[] sum in found.Values)
                    if (all || sum[0].W > 0.012f)
                        places.Add(new GlassPlace { At = new Vector3(sum[0].X, sum[0].Y, sum[0].Z) / sum[0].W, Normal = Vector3.Normalize(new Vector3(sum[1].X, sum[1].Y, sum[1].Z)) });
                if (places.Count > 0)
                    break;
            }

            return places.ToArray();
        }

        /// <summary>Which axis a face looks along most, with the slight preference that the shader picks the map of drops with: 0 X, 1 Y, 2 Z.</summary>
        internal static int AxisOf(Vector3 normal)
        {
            float x = Math.Abs(normal.X), y = Math.Abs(normal.Y) * 1.03f, z = Math.Abs(normal.Z) * 1.06f;
            return x >= y && x >= z ? 0 : y >= z ? 1 : 2;
        }

        // ---- the lists, one for each grid that is followed ----------------------------------------------------------

        // A list being made, half a millisecond at a time.
        private static TrackedGrid _glassFor;
        private static int _glassNext;
        private static readonly List<MyCubeBlock> GlassBlocks = new List<MyCubeBlock>();
        private static readonly List<GlassItem> GlassFound = new List<GlassItem>();
        private static GlassList[] _glass = new GlassList[0];

        /// <summary>What the menu says of it.</summary>
        public static string GlassStatus = "";

        // Stationary glass is surveyed on edits and door movement. Keep the timed
        // recovery for moving grids, failed reads and missing change notifications.
        private static void UpdateGlass(long now)
        {
            if (_glassFor != null && (_glassFor.Grid == null || _glassFor.Grid.Closed || !Tracked.Contains(_glassFor)))
                _glassFor = null;

            if (_glassFor == null)
            {
                foreach (TrackedGrid tracked in Tracked)
                {
                    if (tracked.Grid == null || tracked.Grid.Closed)
                        continue;
                    long since = now - tracked.GlassMade;
                    if (tracked.Glass == null || tracked.GlassChanged && since > Stopwatch.Frequency / 2 ||
                        since > SafetyDelay && (!tracked.WatchesBlocks || !tracked.Grid.IsStatic || tracked.Glass.Unknown))
                    {
                        _glassFor = tracked;
                        break;
                    }
                }

                if (_glassFor == null)
                {
                    HandGlass(false);
                    return;
                }

                _glassFor.GlassChanged = false;
                _glassNext = 0;
                GlassFound.Clear();
                GlassBlocks.Clear();
                foreach (MyCubeBlock fat in _glassFor.Grid.GetFatBlocks())
                    GlassBlocks.Add(fat);
            }

            TrackedGrid on = _glassFor;
            GlassList made = null;
            try
            {
                long started = Stopwatch.GetTimestamp();
                MatrixD toGrid = on.Grid.PositionComp.WorldMatrixNormalizedInv;
                for (; _glassNext < GlassBlocks.Count; _glassNext++)
                {
                    if ((_glassNext & 31) == 31 && Stopwatch.GetTimestamp() - started > Stopwatch.Frequency / 2000)
                        return;

                    MyCubeBlock fat = GlassBlocks[_glassNext];
                    if (fat != null && !fat.Closed)
                        AddGlass(fat, ref toGrid, 0);
                }

                made = new GlassList { Grid = on.Grid.EntityId, Items = GlassFound.ToArray() };
            }
            catch (Exception ex)
            {
                // (It is then taken to have glass everywhere: too much is worked out, and nothing goes missing.)
                if (on.Glass == null || !on.Glass.Unknown)
                    Plugin.Log("Glass on " + on.Grid.DisplayName + " could not be read (" + ex.Message + "): drops are worked out all round the camera there.");
                made = new GlassList { Grid = on.Grid.EntityId, Items = new GlassItem[0], Unknown = true };
            }

            _glassFor = null;
            GlassBlocks.Clear();
            on.Glass = made;
            on.GlassMade = now;
            HandGlass(true);
        }

        // Hands the lists of the grids followed now to the drawing thread, if they are other than the last ones.
        private static void HandGlass(bool anew)
        {
            int count = 0;
            bool same = !anew;
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Glass == null)
                    continue;
                same &= count < _glass.Length && ReferenceEquals(_glass[count], tracked.Glass);
                count++;
            }

            if (same && count == _glass.Length)
                return;

            var lists = new GlassList[count];
            int at = 0, panes = 0;
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Glass == null)
                    continue;
                lists[at++] = tracked.Glass;
                panes += tracked.Glass.Items.Length;
            }

            _glass = lists;
            GlassStatus = "Glass near by: " + panes.ToString(CultureInfo.InvariantCulture) + " blocks and doors with glass on " + count.ToString(CultureInfo.InvariantCulture) + (count == 1 ? " grid." : " grids.");
            lock (Sync)
                Shared.Glass = lists;
        }

        private static void AddGlass(MyEntity entity, ref MatrixD toGrid, int deep)
        {
            ModelGlass glass = GlassOf(entity.Model);
            if (glass != null)
            {
                Matrix at = PlaceIn(entity, ref toGrid);
                var faces = new Vector3[glass.Faces.Length];
                for (int i = 0; i < faces.Length; i++)
                    faces[i] = Vector3.TransformNormal(glass.Faces[i], at);
                GlassFound.Add(new GlassItem { Water = PaneWaterByPart.GetOrCreateValue(entity), Centre = Vector3.Transform(glass.Centre, at), Radius = glass.Radius, Faces = faces, Places = glass.Places, Outer = glass.Outer, At = at });
            }

            // (A door's panes are in its moving parts, models of their own hung in the door's.)
            if (deep < 3 && entity.Subparts != null)
                foreach (KeyValuePair<string, MyEntitySubpart> part in entity.Subparts)
                    if (part.Value != null && !part.Value.Closed)
                        AddGlass(part.Value, ref toGrid, deep + 1);
        }

        private static Matrix PlaceIn(MyEntity entity, ref MatrixD toGrid)
        {
            return (Matrix)(entity.PositionComp.WorldMatrixRef * toGrid);
        }

        // ---- drawing thread: which maps of drops there is glass for ---------------------------------------------------

        private static GlassList[] _warmLists;
        private static readonly MatrixD[] GlassToSim = new MatrixD[MaxEntries];

        // Test a whole model sphere against the four sides of the current render
        // view in the drop grid's axes. Include a warm border for head turns and
        // the motion of doors and ships between game and render updates.
        internal readonly struct GlassView
        {
            private readonly Vector3 _ahead, _right, _up;
            private readonly float _x, _y, _side, _top;

            internal GlassView(Matrix view, Matrix lens, MatrixD worldInv)
            {
                this = default;
                // Missing, non-perspective or unsupported matrices keep every map.
                if (!(lens.M11 > 0.0001f && lens.M22 > 0.0001f && Math.Abs(lens.M34 + 1f) < 0.001f &&
                    Math.Abs(lens.M44) < 0.001f && Math.Abs(lens.M12) + Math.Abs(lens.M21) < 0.001f))
                    return;
                Matrix grid = (Matrix)worldInv;
                _ahead = Vector3.TransformNormal(new Vector3(-view.M13, -view.M23, -view.M33), grid);
                _right = Vector3.TransformNormal(new Vector3(view.M11, view.M21, view.M31), grid);
                _up = Vector3.TransformNormal(new Vector3(view.M12, view.M22, view.M32), grid);
                if (!(Math.Abs(_ahead.LengthSquared() - 1f) < 0.01f &&
                    Math.Abs(_right.LengthSquared() - 1f) < 0.01f && Math.Abs(_up.LengthSquared() - 1f) < 0.01f))
                    return;
                _x = (1f + Math.Abs(lens.M31)) / lens.M11 + 0.20f;
                _y = (1f + Math.Abs(lens.M32)) / lens.M22 + 0.20f;
                _side = (float)Math.Sqrt(1f + _x * _x);
                _top = (float)Math.Sqrt(1f + _y * _y);
            }

            internal bool Sees(Vector3 offset, float radius)
            {
                if (_side == 0f) return true;
                float depth = Vector3.Dot(_ahead, offset);
                radius += 0.4f;
                return !(depth < -radius ||
                    Math.Abs(Vector3.Dot(_right, offset)) > depth * _x + radius * _side ||
                    Math.Abs(Vector3.Dot(_up, offset)) > depth * _y + radius * _top);
            }
        }

        /// <summary>
        /// Which of the maps of drops anything near the camera reads: one of them covers so far round the camera and lies along one axis of
        /// the grid the maps belong to, and counts if there is a pane in it that faces along that axis. Say which were wanted at the last frame
        /// and the same array is written over: a map is taken up a little before its first pane is in it and left off a little after its last one
        /// is out, so that standing at the edge does not take it up and leave it off by turns. True if any is wanted.
        /// </summary>
        internal static bool GlassNear(Frame frame, int sim, Vector3 eye, bool[] wanted, in GlassView view, out int hidden)
        {
            GlassList[] lists = frame.Glass;
            int visible = 0;
            _within = false;
            for (int map = 0; map < wanted.Length; map++)
                Want[map] = false;

            if (lists != null && sim >= 0 && sim < frame.Count)
            {
                for (int l = 0; l < lists.Length; l++)
                {
                    GlassList list = lists[l];
                    if (list.Unknown)
                    {
                        visible = (1 << wanted.Length) - 1;
                        for (int map = 0; map < wanted.Length; map++)
                            Want[map] = true;
                        break;
                    }

                    bool own = list.Grid == frame.Entries[sim].Id;
                    Matrix toSim = Matrix.Identity;
                    if (!own)
                    {
                        int entry = -1;
                        for (int i = 0; i < frame.Count; i++)
                            if (frame.Entries[i].Id == list.Grid)
                                entry = i;
                        if (entry < 0)
                            continue;
                        toSim = (Matrix)(MatrixD.Invert(frame.Entries[entry].WorldInv) * frame.Entries[sim].WorldInv);
                    }

                    visible |= GlassIn(list.Items, own, ref toSim, eye, wanted, Want, view);
                }
            }

            // (With fewer sets of maps, or with drops seen less far off, glass may be near that reads none. It is glass in the rain all the same: its mist and grain go by nothing else.)
            bool any = lists != null && sim >= 0 && sim < frame.Count && _within;
            hidden = 0;
            for (int map = 0; map < wanted.Length; map++)
            {
                any |= wanted[map] = Want[map];
                if (wanted[map] && (visible & (1 << map)) == 0)
                    hidden |= 1 << map;
            }
            return any;
        }

        private static readonly bool[] Want = new bool[9];
        private static bool _within;        // there is glass that the furthest of three sets of maps would be there for

        /// <summary>The sum of it, for one grid's glass: marks in `want` the maps it is in; `had` are the ones wanted until now.</summary>
        internal static int GlassIn(GlassItem[] items, bool own, ref Matrix toSim, Vector3 eye, bool[] had, bool[] want, in GlassView view = default)
        {
            int visible = 0;
            float most = DropSim.FarReach * 1.4f;
            for (int i = 0; i < items.Length; i++)
            {
                Vector3 centre = own ? items[i].Centre : Vector3.Transform(items[i].Centre, toSim);
                float far = Math.Max(Math.Abs(centre.X - eye.X), Math.Max(Math.Abs(centre.Y - eye.Y), Math.Abs(centre.Z - eye.Z)));
                float radius = items[i].Radius;
                // Rain cuts off by distance even at the corners of the outer cube.
                // Keep the full warm-up margin and the whole model sphere. Inner
                // transitions still use the largest coordinate, as in the shader.
                if (far - radius > most || (centre - eye).LengthSquared() > (most + radius) * (most + radius))
                    continue;

                // The range hysteresis can keep a previously used map in
                // memory, but a sphere beyond the last rendered drop (15 m)
                // cannot demand a simulation step.
                float limit = DropSim.EndsAt + radius; // (as far as it is set; at most WS_RAIN_RANGE, 15 m. The square itself reaches 15.0035 m)
                _within |= far - radius < DropSim.FarReach * 1.15f;
                bool seen = (centre - eye).LengthSquared() <= limit * limit && view.Sees(centre - eye, radius);
                foreach (Vector3 face in items[i].Faces)
                {
                    Vector3 n = own ? face : Vector3.TransformNormal(face, toSim);
                    float x = Math.Abs(n.X), y = Math.Abs(n.Y) * 1.03f, z = Math.Abs(n.Z) * 1.06f;      // (as the shader picks the map)
                    float top = Math.Max(x, Math.Max(y, z)) * 0.9f;        // (a pane near the middle between two ways counts for both: curved glass is told by a few of its faces)
                    for (int level = 0; level < DropSim.Levels; level++)
                    {
                        if (!DropSim.Here(level))
                            continue;
                        float reach = DropSim.HalfSide(level);
                        // The shader goes over from one set to the next over the last fifth of the inner one, and reads the outer one from there on only.
                        float from = DropSim.ReadFrom(level);
                        for (int axis = 0; axis < 3; axis++)
                        {
                            if ((axis == 0 ? x : axis == 1 ? y : z) < top)
                                continue;
                            int map = level * 3 + axis;
                            if (want[map] && (!seen || (visible & (1 << map)) != 0))
                                continue;
                            bool on = had[map];
                            if (far - radius < reach * (on ? 1.4f : 1.15f) && far + radius > from * (on ? 0.7f : 0.85f))
                            {
                                want[map] = true;
                                if (seen) visible |= 1 << map;
                            }
                        }
                    }
                }
            }
            return visible;
        }

        // ---- glass the weather is behind --------------------------------------------------------------------------------

        /// <summary>How much of the side of a cell of the grid must be glass one sees through, for a block to count as a pane.</summary>
        internal const float PaneShare = 0.04f;

        /// <summary>Whether a block is a window or a cockpit by its name.</summary>
        internal static bool NamedPane(string name)
        {
            return name.IndexOf("Window", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Cockpit", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Canopy", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static readonly List<ModelTriangle> PaneSolid = new List<ModelTriangle>(), PaneGlass = new List<ModelTriangle>();

        // Whether a block can be looked through: whether a good part of its glass has nothing of the block's own behind it or before it. What the rain
        // does on the far side is then seen from this one. (A lamp's cover, or a cabinet's door, has the rest of the block behind it.)
        private static bool SeenThrough(MySlimBlock block)
        {
            MyCubeBlock fat = block.FatBlock;
            if (fat == null || fat.Model == null || !HasGlass(fat, 0))
                return false;

            PaneSolid.Clear();
            PaneGlass.Clear();
            MatrixD toBlock = fat.PositionComp.WorldMatrixNormalizedInv;
            Gather(fat, ref toBlock, 0);
            float size = block.CubeGrid.GridSize;
            float enough = PaneShare * size * size;
            bool seen = ClearGlass(PaneGlass, PaneSolid, enough) > enough;
            PaneSolid.Clear();
            PaneGlass.Clear();
            return seen;
        }

        private static bool HasGlass(MyEntity entity, int deep)
        {
            if (GlassOf(entity.Model) != null)
                return true;
            if (deep < 3 && entity.Subparts != null)
                foreach (KeyValuePair<string, MyEntitySubpart> part in entity.Subparts)
                    if (part.Value != null && HasGlass(part.Value, deep + 1))
                        return true;
            return false;
        }

        private static void Gather(MyEntity entity, ref MatrixD toBlock, int deep)
        {
            MyModel model = entity.Model;
            if (model != null)
            {
                Matrix at = PlaceIn(entity, ref toBlock);
                foreach (ModelTriangle triangle in TrianglesOf(model))
                    (triangle.Glass ? PaneGlass : PaneSolid).Add(TriangleOf(Vector3.Transform(triangle.A, at), Vector3.Transform(triangle.B, at), Vector3.Transform(triangle.C, at), triangle.Glass));
            }

            if (deep < 3 && entity.Subparts != null)
                foreach (KeyValuePair<string, MyEntitySubpart> part in entity.Subparts)
                    if (part.Value != null)
                        Gather(part.Value, ref toBlock, deep + 1);
        }

        /// <summary>How many square metres of this glass can be seen through, with that round it. (Both faces of a pane count half. It stops looking once it has more than `enough`.)</summary>
        internal static float ClearGlass(List<ModelTriangle> glass, List<ModelTriangle> solid, float enough = float.MaxValue)
        {
            if (glass.Count == 0)
                return 0f;

            float all = 0f;
            foreach (ModelTriangle triangle in glass)
                all += Vector3.Cross(triangle.B - triangle.A, triangle.C - triangle.A).Length() * 0.5f;
            if (all <= 0f || enough < float.MaxValue && all * 0.5f <= enough)
                return 0f;

            // Thirty-two places spread evenly over the glass by its area, and from each a line both ways.
            const int places = 32;
            float step = all / places, next = step * 0.5f, passed = 0f;
            int clear = 0, tried = 0;
            foreach (ModelTriangle triangle in glass)
            {
                Vector3 normal = Vector3.Cross(triangle.B - triangle.A, triangle.C - triangle.A);
                float area = normal.Length() * 0.5f;
                if (area <= 1e-8f)
                    continue;

                normal /= area * 2f;
                for (; next < passed + area; next += step)
                {
                    float u = (float)Math.Sqrt((next - passed) / area), v = 0.37f;     // (a place inside the triangle that differs with how far along it is)
                    Vector3 place = triangle.A * (1f - u) + triangle.B * (u * (1f - v)) + triangle.C * (u * v);
                    bool blocked = false;
                    foreach (ModelTriangle other in solid)
                        if (Crosses(other, place, normal)) { blocked = true; break; }
                    if (!blocked && all * 0.5f * ++clear / places > enough)
                        return all * 0.5f * clear / places;
                    tried++;
                    if (enough < float.MaxValue && all * 0.5f * (clear + places - tried) / places <= enough)
                        return 0f;      // (with all that is left it would not be enough)
                }

                passed += area;
            }

            return all * 0.5f * clear / places;
        }

        // Whether the line through a place, both ways without end, goes through a triangle.
        private static bool Crosses(ModelTriangle t, Vector3 from, Vector3 way)
        {
            Vector3 e1 = t.B - t.A, e2 = t.C - t.A, p = Vector3.Cross(way, e2);
            float det = Vector3.Dot(e1, p);
            if (Math.Abs(det) < 1e-9f)
                return false;
            float inv = 1f / det;
            Vector3 s = from - t.A;
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f)
                return false;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(way, q) * inv;
            return v >= 0f && u + v <= 1f;
        }
    }
}
