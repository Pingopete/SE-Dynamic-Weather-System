using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Voxels;
using VRageMath;
using VRageRender.Voxels;
using BoundingBox = VRageMath.BoundingBox;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Matrix = VRageMath.Matrix;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// The check of the ground's heights under the snow (SnowBed.cs), without the game: tools\snow-bed-check.ps1.
    /// The ground is built by the game's own mesher from made-up voxels on a slope of a made-up planet, put into the game's own tables of meshes by the game's own code, and hung on the game's own classes
    /// of pieces; what finds, draws and tests it is the very code that runs in the game. Every height is then held against the triangles themselves, by a ray from above.
    /// </summary>
    internal static unsafe class SnowBedCheck
    {
        private static Action<string> _say;
        private static int _failed;

        private static void Must(bool ok, string what)
        {
            if (!ok) _failed++;
            _say((ok ? "  ok     " : "  WRONG  ") + what);
        }

        private sealed class Nobody : System.Runtime.Remoting.Proxies.RealProxy
        {
            internal Nobody(Type of) : base(of) { }

            public override System.Runtime.Remoting.Messaging.IMessage Invoke(System.Runtime.Remoting.Messaging.IMessage message)
            {
                var call = (System.Runtime.Remoting.Messaging.IMethodCallMessage)message;
                Type back = ((MethodInfo)call.MethodBase).ReturnType;
                object answer = back == typeof(void) ? null : back.IsInterface && !back.IsGenericType ? new Nobody(back).GetTransparentProxy() : back.IsValueType ? Activator.CreateInstance(back) : null;
                return new System.Runtime.Remoting.Messaging.ReturnMessage(answer, null, 0, call.LogicalCallContext, call);
            }
        }

        // ---- the made-up world ----------------------------------------------------------------------------------------------

        private const int CellSize = 32;
        private const double Radius = 60000.0;
        private static readonly Vector3D Corner = new Vector3D(1234567.25, -765432.5, 2345678.125);     // the planet's left bottom corner in the world
        private static Vector3D _up, _east, _north, _foot;        // in the planet's own voxels: where the camera stands, and which way is up there
        private static bool _dug;

        private static double Ground(double e, double n) => 3.0 * Math.Sin(e * 0.05) * Math.Cos(n * 0.043) + 0.6 * Math.Sin(e * 0.31 + 1.0) * Math.Sin(n * 0.27) + 0.15 * Math.Sin(e * 1.1) * Math.Sin(n * 0.9);

        // How deep in the ground a place is, metres: over nought is ground.
        private static double Deep(Vector3D voxel)
        {
            Vector3D p = voxel - _foot;
            double e = Vector3D.Dot(p, _east), n = Vector3D.Dot(p, _north), u = Vector3D.Dot(p, _up);
            double deep = (Ground(e, n) - u) * 0.9;
            double Ball(double be, double bn, double bu, double r) => r - Math.Sqrt((e - be) * (e - be) + (n - bn) * (n - bn) + (u - bu) * (u - bu));
            deep = Math.Min(deep, -Ball(-8.0, -6.0, Ground(-8.0, -6.0) - 5.5, 3.5));               // a cave, two metres under the ground
            deep = Math.Max(deep, Ball(9.0, 4.0, Ground(9.0, 4.0) + 4.0, 2.6));                     // a lump of rock over it, with sky under its edges
            if (_dug)
                deep = Math.Min(deep, -Ball(3.0, 2.0, Ground(3.0, 2.0), 1.8));                      // a hole dug by hand
            return deep;
        }

        private sealed class Made
        {
            public object Piece;
            public Vector3I Coord;
            public int Ring;
            public Vector3[] At;                // in the level frame of the check (the same as the squares')
            public int[] Order;
            public BoundingBox Box;
        }

        private static readonly List<Made> World = new List<Made>();
        private static Device _device;
        private static object _body, _parts, _planetActor;
        private static Type _pieceKind, _meshes, _actor;
        private static object _provider;
        private const BindingFlags AnyOne = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static MyVoxelRenderCellData Mesh(Vector3I coord, int ring)
        {
            Vector3I start = coord * CellSize, end = start + CellSize + 2;
            int side = CellSize + 3;
            var content = new byte[side * side * side];
            var material = new byte[content.Length];
            int full = 0;
            System.Threading.Tasks.Parallel.For(0, side, z =>
            {
                int at = z * side * side, solid = 0;
                for (int y = 0; y < side; y++)
                    for (int x = 0; x < side; x++, at++)
                    {
                        var voxel = new Vector3D(start.X + x, start.Y + y, start.Z + z) * (1 << ring);
                        content[at] = (byte)Math.Max(0, Math.Min(255, 127.5 + 127.5 * Deep(voxel) / (1 << ring)));
                        material[at] = (byte)(Vector3D.Dot(voxel - _foot, _east) > 5.0 ? 7 : 3);
                        solid += content[at] > 127 ? 1 : 0;
                    }
                System.Threading.Interlocked.Add(ref full, solid);
            });
            if (full == 0 || full == content.Length)
                return default;
            // (By name: the plugin itself has no use for the dll the mesher is in.)
            Type meshKind = AccessTools.TypeByName("VRage.Voxels.VrVoxelMesh"), mesherKind = AccessTools.TypeByName("VRage.Voxels.IsoMesher");
            using (var mesh = (IDisposable)Activator.CreateInstance(meshKind, start, end, ring))
            {
                var none = new byte[material.Length];
                for (int n = 0; n < none.Length; n++) none[n] = 255;
                object mesher = Activator.CreateInstance(mesherKind, mesh);
                fixed (byte* c = content)
                fixed (byte* m = material)
                fixed (byte* m0 = none)
                {
                    object boxedC = System.Reflection.Pointer.Box(c, typeof(byte*)), boxedM = System.Reflection.Pointer.Box(m, typeof(byte*));
                    mesherKind.GetMethod("Calculate").Invoke(mesher, new[] { side, boxedC, System.Reflection.Pointer.Box(m0, typeof(byte*)) });
                    mesherKind.GetMethod("CalculateMaterials").Invoke(mesher, new[] { side, boxedC, boxedM, -1 });
                }

                object[] ask = { mesh, null, _provider };
                typeof(MyRenderDataBuilder).GetMethod("Build").Invoke(MyRenderDataBuilder.Instance, ask);
                return (MyVoxelRenderCellData)ask[1];
            }
        }

        // The buffer as the game makes it: its own class, with the bytes in it.
        private static object BufferOf(IntPtr bytes, int size, int stride, int format)
        {
            Type kind = AccessTools.TypeByName("VRage.Render11.Resources.MyGenericBuffer");
            object one = FormatterServices.GetUninitializedObject(kind);
            var about = new BufferDescription(size, ResourceUsage.Default, BindFlags.VertexBuffer | BindFlags.IndexBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, stride);
            AccessTools.Field(kind, "m_buffer").SetValue(one, new Buffer(_device, bytes, about));
            PropertyInfo of = AccessTools.Property(kind, "Format");
            of.SetValue(one, Enum.ToObject(of.PropertyType, format));
            return one;
        }

        private static object New(Type kind) => FormatterServices.GetUninitializedObject(kind);

        // A piece as the clipmap makes one. Null: nothing but rock or air there.
        private static Made Piece(Vector3I coord, int ring, Made old = null)
        {
            MyVoxelRenderCellData data = Mesh(coord, ring);
            if (data.IndexCount == 0)
                return null;
            var made = old ?? new Made { Coord = coord, Ring = ring, Piece = New(_pieceKind) };
            var offset = new Vector3D(coord.X, coord.Y, coord.Z) * (CellSize << ring);
            object id = old == null ? _meshes.GetMethod("CreateVoxelCell", AnyOne).Invoke(null, new object[] { (Vector3I)offset, ring }) : AccessTools.Field(_pieceKind, "m_mesh").GetValue(made.Piece);
            // (Its corners and their order, before the game takes them.)
            var corners = (byte*)Bytes(data.Vertices);
            var order = (byte*)Bytes(data.Indices);
            object vb = BufferOf((IntPtr)corners, data.VertexCount * 16, 16, 0), ib = BufferOf((IntPtr)order, data.IndexCount * (data.ShortIndices ? 2 : 4), data.ShortIndices ? 2 : 4, data.ShortIndices ? 57 : 42);
            MatrixD matrix = MatrixD.CreateScale(1 << ring);
            matrix.Translation = Corner + offset;
            made.At = new Vector3[data.VertexCount];
            made.Box = BoundingBox.CreateInvalid();
            for (int n = 0; n < made.At.Length; n++)
            {
                Vector3D world = Vector3D.Transform((Vector3D)(*(Vector3*)(corners + n * 16)), matrix);
                made.At[n] = (Vector3)SnowBed.Frame.To(world);
                made.Box.Include(made.At[n]);
            }

            made.Order = new int[data.IndexCount];
            for (int n = 0; n < made.Order.Length; n++)
                made.Order[n] = data.ShortIndices ? ((ushort*)order)[n] : (int)((uint*)order)[n];
            BoundingBox box = data.CellBounds;
            object[] ask = { id, data, null };
            _meshes.GetMethod("UpdateVoxelCell", AnyOne).Invoke(null, ask);
            object[] found = { id, 0, null };
            Must2((bool)AccessTools.Method(_meshes, "TryGetLodMesh").Invoke(null, found), "the game's table has the mesh");
            int index = (int)AccessTools.Field(found[2].GetType(), "Index").GetValue(found[2]);
            var table = (Array)AccessTools.Field(_meshes, "LodMeshBuffers").GetValue(null);
            object three = table.GetValue(index);
            AccessTools.Field(three.GetType(), "VB0").SetValue(three, vb);
            AccessTools.Field(three.GetType(), "IB").SetValue(three, ib);
            table.SetValue(three, index);

            if (old == null)
            {
                object actor = New(_actor);
                AccessTools.Field(_pieceKind, "m_mesh").SetValue(made.Piece, id);
                AccessTools.Field(_pieceKind, "m_lod").SetValue(made.Piece, ring);
                AccessTools.Field(_pieceKind, "m_offset").SetValue(made.Piece, offset);
                AccessTools.Field(_pieceKind, "m_visible").SetValue(made.Piece, true);
                AccessTools.Property(typeof(VRage.Render.Scene.Components.MyActorComponent), "Owner").GetSetMethod(true).Invoke(made.Piece, new[] { actor });
                AccessTools.Property(_actor, "LastWorldMatrix").GetSetMethod(true).Invoke(actor, new object[] { matrix });
                _parts.GetType().GetMethod("Add").Invoke(_parts, new[] { made.Piece });
                World.Add(made);
            }

            object its = AccessTools.Property(typeof(VRage.Render.Scene.Components.MyActorComponent), "Owner").GetValue(made.Piece);
            AccessTools.Field(_actor, "m_localAabb").SetValue(its, (BoundingBox?)box);
            return made;
        }

        private static void Must2(bool ok, string what) { if (!ok) Must(false, what); }

        private static IntPtr Bytes(object native) => (IntPtr)native.GetType().GetProperty("Ptr").GetValue(native);

        private static void See(Made made, bool shown) => AccessTools.Field(_pieceKind, "m_visible").SetValue(made.Piece, shown);

        // ---- what is so, from the triangles themselves ----------------------------------------------------------------------

        private static float Truth(float x, float y, List<Made> among, out bool face, out float slope)
        {
            float best = float.NegativeInfinity;
            face = false;
            slope = 0f;
            foreach (Made made in among)
            {
                if (made.Box.Min.X > x || made.Box.Max.X < x || made.Box.Min.Y > y || made.Box.Max.Y < y)
                    continue;
                Vector3[] at = made.At;
                int[] order = made.Order;
                for (int n = 0; n < order.Length; n += 3)
                {
                    Vector3 a = at[order[n]], b = at[order[n + 1]], c = at[order[n + 2]];
                    double area = ((double)b.X - a.X) * ((double)c.Y - a.Y) - ((double)c.X - a.X) * ((double)b.Y - a.Y);
                    if (area == 0.0) continue;
                    double u = (((double)x - a.X) * ((double)c.Y - a.Y) - ((double)c.X - a.X) * ((double)y - a.Y)) / area, v = (((double)b.X - a.X) * ((double)y - a.Y) - ((double)x - a.X) * ((double)b.Y - a.Y)) / area;
                    if (u < 0.0 || v < 0.0 || u + v > 1.0) continue;
                    var high = (float)(a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z));
                    if (high <= best) continue;
                    best = high;
                    face = area > 0.0;
                    Vector3 normal = Vector3.Cross(b - a, c - a);
                    slope = (float)(Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y) / Math.Abs(normal.Z));
                }
            }

            return best;
        }

        private static float[] _heights;
        private static byte[] _marks;

        private static void Read()
        {
            _heights = new float[SnowBed.Levels * SnowBed.Side * SnowBed.Side];
            _marks = new byte[_heights.Length * 2];
            foreach (bool high in new[] { true, false })
                using (var from = (high ? SnowBed.High : SnowBed.Mark).ResourceAs<Texture2D>())
                {
                    Texture2DDescription kind = from.Description;
                    kind.Usage = ResourceUsage.Staging;
                    kind.BindFlags = BindFlags.None;
                    kind.CpuAccessFlags = CpuAccessFlags.Read;
                    using (var read = new Texture2D(_device, kind))
                    {
                        _device.ImmediateContext.CopyResource(from, read);
                        for (int l = 0; l < SnowBed.Levels; l++)
                        {
                            DataBox box = _device.ImmediateContext.MapSubresource(read, l, MapMode.Read, MapFlags.None);
                            for (int y = 0; y < SnowBed.Side; y++)
                                if (high) System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, _heights, (l * SnowBed.Side + y) * SnowBed.Side, SnowBed.Side);
                                else System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, _marks, (l * SnowBed.Side + y) * SnowBed.Side * 2, SnowBed.Side * 2);
                            _device.ImmediateContext.UnmapSubresource(read, l);
                        }
                    }
                }
        }

        private static int Texel(int level, int x, int y) => (level * SnowBed.Side + (y & SnowBed.Side - 1)) * SnowBed.Side + (x & SnowBed.Side - 1);

        // Cells picked by chance in every square, each held against a ray from above.
        private static void Hold(string when, int many = 1500)
        {
            Read();
            var chance = new Random(7);
            List<Made> among = World.Where(m => (bool)AccessTools.Field(_pieceKind, "m_visible").GetValue(m.Piece)).ToList();
            for (int l = 0; l < SnowBed.Levels; l++)
            {
                Vector4 square = SnowBed.Squares[l];
                var off = new List<double>();
                int unknown = 0, none = 0, falsely = 0, own = 0, ownWrong = 0;
                double between = 0.0, betweenWorst = 0.0;
                int betweens = 0;
                for (int n = 0; n < many; n++)
                {
                    int x = (int)square.X + chance.Next(SnowBed.Side), y = (int)square.Y + chance.Next(SnowBed.Side), t = Texel(l, x, y);
                    float px = (x + 0.5f) * square.Z, py = (y + 0.5f) * square.Z;
                    float truth = Truth(px, py, among, out bool face, out float slope);
                    bool known = _marks[t * 2] > 127;
                    if (float.IsInfinity(truth)) { none++; if (known) falsely++; continue; }
                    if (!known) { unknown++; continue; }
                    if (face) falsely++;
                    // (On a line between two triangles, or a cliff's edge, the card may take the one beside it: a hundredth of a cell to the side is allowed.)
                    off.Add(Math.Max(0.0, Math.Abs(_heights[t] - truth) - 0.01 * square.Z * slope));
                    bool snow = _marks[t * 2 + 1] > 127;
                    if (snow) own++;
                    if (snow != px > 5.0 && Math.Abs(px - 5.0) > 1.5 * (1 << 2)) ownWrong++;
                    if (n % 3 == 0)
                    {
                        // Between four cells, as the snow reads it.
                        float qx = px + square.Z * (float)chance.NextDouble(), qy = py + square.Z * (float)chance.NextDouble();
                        float fx = (qx - px) / square.Z, fy = (qy - py) / square.Z;
                        int[] four = { Texel(l, x, y), Texel(l, x + 1, y), Texel(l, x, y + 1), Texel(l, x + 1, y + 1) };
                        if (x + 1 >= square.X + SnowBed.Side || y + 1 >= square.Y + SnowBed.Side || four.Any(i => _marks[i * 2] <= 127)) continue;
                        float read = (_heights[four[0]] * (1 - fx) + _heights[four[1]] * fx) * (1 - fy) + (_heights[four[2]] * (1 - fx) + _heights[four[3]] * fx) * fy;
                        double miss = Math.Abs(read - Truth(qx, qy, among, out bool _, out float _));
                        between += miss;
                        betweens++;
                        betweenWorst = Math.Max(betweenWorst, miss);
                    }
                }

                off.Sort();
                double worst = off.Count == 0 ? 0.0 : off[off.Count - 1], mean = off.Count == 0 ? 0.0 : off.Average(), most = off.Count == 0 ? 0.0 : off[(int)(off.Count * 0.995)];
                Must(off.Count > many / 2 && most < 0.005 && falsely == 0 && ownWrong == 0, when + ", " + (square.Z * 100).ToString("0") + " cm cells: off by " + (mean * 1000).ToString("0.00") + " mm on average, 99.5 % within " + (most * 1000).ToString("0.0")
                    + " mm, worst " + (worst * 100).ToString("0.0") + " cm; between cells " + (betweens == 0 ? 0.0 : between / betweens * 1000).ToString("0.0") + " mm (worst " + (betweenWorst * 100).ToString("0.0") + " cm); not known "
                    + (100.0 * unknown / many).ToString("0.0") + " %, no ground there " + (100.0 * none / many).ToString("0.0") + " %, said known and is not " + falsely + "; own snow " + own + ", wrongly " + ownWrong);
            }
        }

        // ---- the time it takes ----------------------------------------------------------------------------------------------

        private static Query _apart, _from, _to;
        private static double _cpu, _gpu, _late;

        private static bool Frame(Vector3D camera)
        {
            DeviceContext c = _device.ImmediateContext;
            c.Begin(_apart);
            c.End(_from);
            long started = Stopwatch.GetTimestamp();
            bool ready = SnowBed.Update(_device, c, camera, Corner + _centre);
            _cpu = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            c.End(_to);
            c.End(_apart);
            QueryDataTimestampDisjoint apart;
            long from, to;
            while (!c.GetData(_apart, out apart)) System.Threading.Thread.Yield();
            while (!c.GetData(_from, out from)) { }
            while (!c.GetData(_to, out to)) { }
            _gpu = apart.Disjoint ? 0.0 : (to - from) * 1000.0 / apart.Frequency;
            return ready;
        }

        private static Vector3D _centre;
        private static SnowFrame _frame;

        internal static bool Run(string content, bool card, string folder, Action<string> say) => InWorld(content, card, folder, say, null);

        /// <summary>This world without its own trials, for another check (SnowDeepWholeCheck.cs), which is given the card, where the camera stands, the planet's middle and how high the ground is by the frame laid there.</summary>
        internal static bool InWorld(string content, bool card, string folder, Action<string> say, Func<Device, Vector3D, Vector3D, Func<double, double, double>, bool> then)
        {
            _say = say;
            _failed = 0;
            foreach (FieldInfo path in typeof(VRage.FileSystem.MyFileSystem).GetFields(AnyOne).Where(p => p.IsStatic && p.FieldType == typeof(string) && !p.IsLiteral && p.GetValue(null) == null))
                path.SetValue(null, folder);
            PropertyInfo log = typeof(VRage.Utils.MyLog).GetProperty("Default");
            if (log.GetValue(null, null) == null)
                log.GetSetMethod(true).Invoke(null, new[] { Activator.CreateInstance(typeof(VRage.Utils.MyLog), new object[] { false }) });
            PropertyInfo platform = AccessTools.Property(typeof(VRage.MyVRage), "Platform");
            if (platform.GetValue(null, null) == null)
                platform.GetSetMethod(true).Invoke(null, new[] { new Nobody(platform.PropertyType).GetTransparentProxy() });
            // (The game's own threads for its own work: its managers will not come up without.)
            if (ParallelTasks.Parallel.Scheduler == null)
                AccessTools.Field(typeof(ParallelTasks.Parallel), "scheduler").SetValue(null, new Nobody(typeof(ParallelTasks.IWorkScheduler)).GetTransparentProxy());
            using (_device = new Device(card ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None, FeatureLevel.Level_11_0))
            {
                say(card ? "On the graphics card." : "On the processor (WARP).");
                _apart = new Query(_device, new QueryDescription { Type = QueryType.TimestampDisjoint });
                _from = new Query(_device, new QueryDescription { Type = QueryType.Timestamp });
                _to = new Query(_device, new QueryDescription { Type = QueryType.Timestamp });
                Build();
                if (then == null)
                    Plays();
                else if (!then(_device, Corner + _foot, Corner + _centre, Ground))
                    _failed++;
                SnowBed.Rest();
                Must(SnowBed.High == null && SnowBed.PiecesNow == 0, "switched off, nothing is left of it");
            }

            say(_failed == 0 ? "All as it should be." : _failed + " wrong.");
            return _failed == 0;
        }

        private static void Build()
        {
            foreach (string dll in new[] { "VRage.NativeWrapper", "VRage.Render", "VRage.Render11" })
                Assembly.Load(dll);
            _pieceKind = AccessTools.TypeByName("VRageRender.MyVoxelCellComponent");
            _meshes = AccessTools.TypeByName("VRageRender.MyMeshes");
            _actor = AccessTools.TypeByName("VRage.Render.Scene.MyActor");
            _provider = Activator.CreateInstance(AccessTools.TypeByName("VRageRender.MyMeshes+MyVoxelRenderDataProcessorProvider"), true);
            _centre = new Vector3D(65536.0);
            _foot = _centre + Vector3D.Normalize(new Vector3D(0.35, 0.86, 0.21)) * Radius;
            _frame = new SnowFrame();
            SnowDeep.Lay(_frame, 1L, Corner + _centre, Corner + _foot);
            _up = _frame.Up;
            _east = _frame.East;
            _north = _frame.North;
            SnowBed.Lay(new SnowBed.LevelFrame { At = _frame.Origin, East = _east, North = _north, Up = _up });

            // The body of the planet: the game's own pool hands it out.
            Type kind = AccessTools.TypeByName("VRage.Render11.GeometryStage.Voxel.MyRenderVoxelActor");
            _body = AccessTools.Method(AccessTools.TypeByName("VRage.Render11.Scene.MyComponentFactory`1").MakeGenericType(kind), "Create").Invoke(null, null);
            AccessTools.Field(kind, "m_clipmap").SetValue(_body, new Nobody(typeof(IMyLodController)).GetTransparentProxy());
            AccessTools.Field(kind, "m_spherizeRadius").SetValue(_body, (float?)Radius);
            AccessTools.Field(kind, "m_spherizeCenter").SetValue(_body, Corner + _centre);
            AccessTools.Property(typeof(VRage.Render.Scene.Components.MyActorComponent), "Owner").GetSetMethod(true).Invoke(_body, new[] { _planetActor = New(_actor) });
            AccessTools.Property(_actor, "LastWorldMatrix").GetSetMethod(true).Invoke(_planetActor, new object[] { MatrixD.CreateTranslation(Corner) });
            _parts = AccessTools.Field(kind, "m_parts").GetValue(_body);

            // Two rings, as the game lays them: whole coarse cells round, fine ones within.
            var clock = Stopwatch.StartNew();
            Vector3I middle = Vector3I.Floor(_foot / (CellSize * 2));
            for (int x = -5; x <= 5; x++)
                for (int y = -5; y <= 5; y++)
                    for (int z = -5; z <= 5; z++)
                    {
                        Vector3I coarse = middle + new Vector3I(x, y, z);
                        if (Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) > 1)
                        {
                            Piece(coarse, 1);
                            continue;
                        }

                        for (int n = 0; n < 8; n++)
                            Piece(coarse * 2 + new Vector3I(n & 1, n >> 1 & 1, n >> 2), 0);
                    }
            _say("The game's mesher made " + World.Count + " pieces (" + World.Count(m => m.Ring == 0) + " fine, " + World.Sum(m => m.Order.Length / 3) + " triangles) in " + clock.ElapsedMilliseconds + " ms.");
        }

        private static Vector3D At(double e, double n) => Corner + _foot + _east * e + _north * n + _up * (Ground(e, n) + 1.8);

        private static void Plays()
        {
            SnowBed.Own(7, true);
            Vector3D camera = At(0.3, -0.2);
            for (int n = 0; n < 2000 && !(Frame(camera) && SnowBed.Whole); n++)
            {
                if (_cpu > 0.3) _say("  frame: " + _cpu.ToString("0.000") + " ms on the processor, " + _gpu.ToString("0.000") + " on the card, " + SnowBed.Waiting + " waiting, " + SnowBed.PiecesNow + " pieces");
                System.Threading.Thread.Sleep(5);
            }

            _say("  last: " + _cpu.ToString("0.000") + " ms on the processor, " + _gpu.ToString("0.000") + " on the card, " + SnowBed.PiecesNow + " pieces");
            Must(SnowBed.Whole, "the squares were drawn");
            if (!SnowBed.Whole) return;
            Hold("at rest");
            Overhang();
            Ask(camera, "at rest");

            // Nothing happens: nothing is drawn.
            long draws = SnowBed.Draws;
            Costs("standing still", 300, n => camera);
            Must(SnowBed.Draws == draws, "standing still, nothing is drawn");

            // A walk, and a drive at 30 m/s.
            Costs("walking", 400, n => At(0.3 + n * 0.03, -0.2 - n * 0.01));
            Hold("after a walk", 800);
            Costs("driving at 30 m/s", 200, n => At(12.0 - n * 0.33, -4.0 + n * 0.2));
            Vector3D there = At(12.0 - 199 * 0.33, -4.0 + 199 * 0.2);
            for (int n = 0; n < 50 && !Frame(there); n++) { }
            Hold("after a drive", 800);
            for (int n = 0; n < 50; n++) Frame(camera);

            // Dug: the pieces with the hole get new buffers.
            _dug = true;
            Vector3D hole = _foot + _east * 3.0 + _north * 2.0 + _up * Ground(3.0, 2.0);
            int touched = 0;
            foreach (Made made in World.Where(m => m.Ring == 0).ToList())
            {
                var low = new Vector3D(made.Coord.X, made.Coord.Y, made.Coord.Z) * CellSize;
                if (Vector3D.Clamp(hole, low - 3.0, low + CellSize + 3.0) != hole) continue;
                Piece(made.Coord, 0, made);
                touched++;
            }

            bool ready = Frame(camera);
            _say("  dug, " + touched + " pieces new: " + _cpu.ToString("0.000") + " ms on the processor, " + _gpu.ToString("0.000") + " on the card");
            Must(ready && SnowBed.Changed.Count >= touched, "the hole was seen in the same frame");
            Hold("dug", 800);

            // One ring goes over into the next: a coarse cell of eight fine ones.
            Made fine = World.First(m => m.Ring == 0 && m.Box.Min.X < 7f && m.Box.Max.X > 7f && m.Box.Min.Y < -5f && m.Box.Max.Y > -5f);
            Vector3I coarse = new Vector3I(fine.Coord.X >> 1, fine.Coord.Y >> 1, fine.Coord.Z >> 1);
            foreach (Made made in World.Where(m => m.Ring == 0 && m.Coord.X >> 1 == coarse.X && m.Coord.Y >> 1 == coarse.Y && m.Coord.Z >> 1 == coarse.Z))
                See(made, false);
            Piece(coarse, 1);
            ready = Frame(camera);
            _say("  another ring: " + _cpu.ToString("0.000") + " ms on the processor, " + _gpu.ToString("0.000") + " on the card");
            Must(ready, "it was seen in the same frame");
            Hold("another ring", 800);

            // Many pieces that are nowhere near, as on a real planet.
            for (int n = 0; n < 3000; n++)
            {
                object far = New(_pieceKind);
                AccessTools.Field(_pieceKind, "m_lod").SetValue(far, 1 + n % 5);
                AccessTools.Field(_pieceKind, "m_visible").SetValue(far, true);
                AccessTools.Field(_pieceKind, "m_offset").SetValue(far, _foot + _east * (700.0 + n));
                AccessTools.Field(_pieceKind, "m_mesh").SetValue(far, AccessTools.Field(_pieceKind, "m_mesh").GetValue(World[n % World.Count].Piece));
                object actor = New(_actor);
                AccessTools.Property(typeof(VRage.Render.Scene.Components.MyActorComponent), "Owner").GetSetMethod(true).Invoke(far, new[] { actor });
                MatrixD matrix = MatrixD.CreateTranslation(Corner + _foot + _east * (700.0 + n));
                AccessTools.Property(_actor, "LastWorldMatrix").GetSetMethod(true).Invoke(actor, new object[] { matrix });
                AccessTools.Field(_actor, "m_localAabb").SetValue(actor, (BoundingBox?)new BoundingBox(Vector3.Zero, new Vector3(32f)));
                _parts.GetType().GetMethod("Add").Invoke(_parts, new[] { far });
            }

            Costs("standing still, 3000 more pieces far away", 400, n => camera);

            // The frame of measure laid anew, some way off: all of it in one frame.
            for (int n = 0; n < 5; n++)
            {
                SnowDeep.Lay(_frame, 1L, Corner + _centre, At(10.0 * n, 7.0 * n));
                SnowBed.Lay(new SnowBed.LevelFrame { At = _frame.Origin, East = _frame.East, North = _frame.North, Up = _frame.Up });
                Frame(_frame.Origin);
                _say("  the frame laid anew, all drawn in one: " + _cpu.ToString("0.000") + " ms on the processor, " + _gpu.ToString("0.000") + " on the card, " + SnowBed.Corners / 3 + " triangles so far");
                Must(SnowBed.Whole, "whole at once");
            }

            // Off and on again.
            SnowBed.Rest();
            Must(SnowBed.High == null, "let go of");
            SnowBed.Lay(new SnowBed.LevelFrame { At = _frame.Origin, East = _frame.East, North = _frame.North, Up = _frame.Up });
            for (int n = 0; n < 2000 && !(Frame(camera) && SnowBed.Whole); n++)
            {
                if (_cpu > 0.1) _say("  frame: " + _cpu.ToString("0.000") + " ms on the processor, " + _gpu.ToString("0.000") + " on the card");
                System.Threading.Thread.Sleep(2);
            }

            _say("  on again, with all the code warm, as SharpDX is in the game: " + _cpu.ToString("0.000") + " ms on the processor, " + _gpu.ToString("0.000") + " on the card");
            Must(SnowBed.Whole, "and there again");
        }

        private static void Costs(string what, int frames, Func<int, Vector3D> where)
        {
            var cpu = new List<double>();
            var gpu = new List<double>();
            for (int n = 0; n < frames; n++)
            {
                Frame(where(n));
                cpu.Add(_cpu);
                gpu.Add(_gpu);
            }

            cpu.Sort();
            gpu.Sort();
            _say("  " + what + ": processor " + cpu.Average().ToString("0.0000") + " ms on average, 99 % within " + cpu[(int)(cpu.Count * 0.99)].ToString("0.000") + ", worst " + cpu[cpu.Count - 1].ToString("0.000")
                + "; card " + gpu.Average().ToString("0.0000") + " on average, 99 % within " + gpu[(int)(gpu.Count * 0.99)].ToString("0.000") + ", worst " + gpu[gpu.Count - 1].ToString("0.000"));
        }

        // The lump over the ground and the cave under it.
        private static void Overhang()
        {
            float High(double e, double n, out bool known)
            {
                Vector4 square = SnowBed.Squares[0];
                int t = Texel(0, (int)Math.Floor(e / square.Z), (int)Math.Floor(n / square.Z));
                known = _marks[t * 2] > 127;
                return _heights[t];
            }

            float lump = High(9.0, 4.0, out bool a), cave = High(-8.0, -6.0, out bool b);
            Must(a && Math.Abs(lump - (Ground(9.0, 4.0) + 6.6)) < 0.4, "over the lump of rock the squares have its top (" + (lump - Ground(9.0, 4.0)).ToString("0.00") + " m over the ground)");
            Must(b && Math.Abs(cave - Ground(-8.0, -6.0)) < 0.4, "over the cave they have the ground over it (" + (cave - Ground(-8.0, -6.0)).ToString("0.00") + " m)");
        }

        // ---- the test in the game, on a made-up picture of it ----------------------------------------------------------------

        private const string Scene = @"
cbuffer B : register(b0) { float4x4 all; };
float4 VSScene(float3 p : POSITION) : SV_Position { return mul(all, float4(p, 1.0)); }";

        private static void Ask(Vector3D camera, string when)
        {
            const int wide = 1920, tall = 1080;
            DeviceContext c = _device.ImmediateContext;
            // The eye, turned some way that is not along the frame; the depth from far (0) to near.
            Vector3D ahead = Vector3D.Normalize(_east * 0.8 + _north * 0.5 - _up * 0.25);
            MatrixD eye = MatrixD.CreateLookAt(Vector3D.Zero, ahead, _up);
            Matrix view = eye;
            float open = 1f / (float)Math.Tan(0.6);
            var lens = new Matrix { M11 = open * tall / wide, M22 = open, M33 = 0f, M34 = -1f, M43 = 0.05f };
            using (var paper = new Texture2D(_device, new Texture2DDescription { Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R32_Typeless, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.DepthStencil | BindFlags.ShaderResource }))
            using (var into = new DepthStencilView(_device, paper, new DepthStencilViewDescription { Format = Format.D32_Float, Dimension = DepthStencilViewDimension.Texture2D }))
            using (var depth = new ShaderResourceView(_device, paper, new ShaderResourceViewDescription { Format = Format.R32_Float, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 } }))
            using (var normals = new Texture2D(_device, new Texture2DDescription { Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R10G10B10A2_UNorm, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource }))
            using (var normalsInto = new RenderTargetView(_device, normals))
            using (var faces = new ShaderResourceView(_device, normals))
            using (ShaderBin.Built vs = ShaderBin.Compile(Scene, "VSScene", "vs_5_0"))
            using (var shader = new VertexShader(_device, vs.Bytecode.Data))
            using (var layout = new InputLayout(_device, vs.Bytecode.Data, new[] { new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0) }))
            using (var near = new DepthStencilState(_device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.All, DepthComparison = Comparison.Greater }))
            using (var numbers = new Buffer(_device, 64, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0))
            using (var numbered = new Buffer(_device, System.Runtime.InteropServices.Marshal.SizeOf(typeof(SnowNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0))
            using (var solid = new RasterizerState(_device, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid, IsDepthClipEnabled = true }))
            {
                c.ClearRenderTargetView(normalsInto, new SharpDX.Mathematics.Interop.RawColor4(0.5f, 0.5f, 1f, 1f));
                c.ClearDepthStencilView(into, DepthStencilClearFlags.Depth, 0f, 0);
                Vector3D at = SnowBed.Frame.To(camera);
                var turn = new MatrixD(_east.X, _east.Y, _east.Z, 0, _north.X, _north.Y, _north.Z, 0, _up.X, _up.Y, _up.Z, 0, 0, 0, 0, 1);
                Matrix whole = (Matrix)(MatrixD.CreateTranslation(-at) * turn) * view * lens;
                c.UpdateSubresource(ref whole, numbers);
                c.OutputMerger.SetRenderTargets(into, (RenderTargetView)null);
                c.OutputMerger.SetDepthStencilState(near);
                c.Rasterizer.State = solid;
                c.Rasterizer.SetViewport(0, 0, wide, tall);
                c.VertexShader.Set(shader);
                c.VertexShader.SetConstantBuffer(0, numbers);
                c.PixelShader.Set(null);
                c.InputAssembler.InputLayout = layout;
                c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                foreach (Made made in World)
                {
                    Vector3[] corners = made.Order.Select(o => made.At[o]).ToArray();
                    using (Buffer them = Buffer.Create(_device, BindFlags.VertexBuffer, corners))
                    {
                        c.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(them, 12, 0));
                        c.Draw(corners.Length, 0);
                    }
                }

                c.ClearState();
                SnowBed.TestAnew();
                _frame.Camera = camera;
                _frame.Eye = _frame.In(camera);
                _frame.View = view;
                _frame.Projection = lens;
                _frame.Wide = wide;
                _frame.Tall = tall;
                SnowDeepGround.View = SnowBed.High;
                SnowDeepGround.MarkView = SnowBed.Mark;
                SnowNumbers all = SnowDeep.Told(_frame);
                c.UpdateSubresource(ref all, numbered);
                var clock = new List<double>();
                for (int n = 0; n < 60; n++)
                {
                    long from = Stopwatch.GetTimestamp();
                    SnowBed.Ask(c, depth, faces, _frame, numbered, true);
                    clock.Add((Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency);
                    c.Flush();
                    System.Threading.Thread.Sleep(4);
                }

                clock.Sort();
                _say("  The test in the game, " + when + " (asking takes the processor " + clock[clock.Count / 2].ToString("0.000") + " ms):");
                foreach (string line in SnowBed.Tell().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)) _say("    " + line);
                Must(SnowBed.Fits > 0.9, "it says that the squares fit the picture (" + (100.0 * SnowBed.Fits).ToString("0.0") + " % within 2 cm)");
            }
        }
    }
}
