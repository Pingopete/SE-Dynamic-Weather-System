using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using SharpDX;
using SharpDX.Direct3D11;
using VRageMath;
using BoundingBox = VRageMath.BoundingBox;
using Buffer = SharpDX.Direct3D11.Buffer;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    // The game's own pieces of ground. Read in VRage.Render11 (each only read, on the drawing thread, on which the game changes them):
    //   MyRenderVoxelActor          one for each body of voxels; m_parts its pieces, all rings. A planet is one with a radius to be rounded to (Spherize); a boulder is a body of its own, and left out.
    //   MyVoxelCellComponent        a piece: m_visible is what is to be seen of it from now on (one that is still fading out by dots says no), m_lod its ring.
    //   MyMeshes.LodMeshBuffers     its corners (16 bytes: place as three whole floats, three materials and which of them) and their order. Each time a piece is built anew it gets new buffers,
    //                               so the buffer itself tells that something has changed.
    //   The actor's LastWorldMatrix the matrix it is drawn with.
    internal static unsafe partial class SnowBed
    {
        private const int CoarsestRing = 5;

        /// <summary>From where to where, metres in the level frame.</summary>
        internal struct Box
        {
            public float X0, Y0, X1, Y1;
        }

        private sealed class Piece
        {
            public object Vertices;                     // the game's own buffer: what tells one state of the piece from the next
            public Buffer Corners, Order;
            public int Count, Row, Seen;
            public bool Wide;
            public Box Box;
            public Vector4 East, North, Up;             // from its own corners to the level frame
        }

        internal struct Found
        {
            public object Vertices, Indices;
            public Buffer Corners, Order;
            public int Count, Kind;
            public MatrixD World;
            public BoundingBox Local;
        }

        internal delegate void Reader(object piece, ref Found found);

        // The game's classes, by compiled readers.
        internal static class Game
        {
            internal static Func<IEnumerable> Bodies;
            internal static Func<object, bool> Planet, Gone;        // it is one to stand on; it has been let go of
            internal static Func<object, Vector3D> Middle, Offset;       // the planet's middle in the world; where a piece begins in the planet's own voxels
            internal static Func<object, MatrixD> Stands;                // the planet's matrix
            internal static Func<object, object> Parts;
            internal static Func<object, int> Many;
            internal static Action<object, object> Copy;
            internal static Func<object, bool> Shown;
            internal static Func<object, int> Ring;
            internal static Func<object, object> Vertices;          // the buffer of its corners, only to tell it from another
            internal static Reader Read;
            internal static Type PieceKind;

            internal static void Find()
            {
                if (Read != null)
                    return;
                Type body = Kind("VRage.Render11.GeometryStage.Voxel.MyRenderVoxelActor"), piece = PieceKind = Kind("VRageRender.MyVoxelCellComponent"), meshes = Kind("VRageRender.MyMeshes");
                MethodInfo all = AccessTools.Method(Kind("VRage.Render11.Scene.MyComponentFactory`1").MakeGenericType(body), "GetAll");
                Bodies = Expression.Lambda<Func<IEnumerable>>(Expression.Convert(Expression.Call(all), typeof(IEnumerable))).Compile();

                ParameterExpression o = Expression.Parameter(typeof(object), "o"), to = Expression.Parameter(typeof(object), "to");
                Expression one = Expression.Convert(o, body);
                Planet = Expression.Lambda<Func<object, bool>>(Expression.Property(one, Asked(body, "Spherize")), o).Compile();
                Gone = Expression.Lambda<Func<object, bool>>(Expression.OrElse(Expression.Equal(Expression.Property(one, Asked(body, "Clipmap")), Expression.Constant(null)), Expression.Equal(Expression.Property(one, Asked(body, "Owner")), Expression.Constant(null))), o).Compile();
                Middle = Expression.Lambda<Func<object, Vector3D>>(Expression.Property(one, Asked(body, "SpherizeCenter")), o).Compile();
                FieldInfo parts = Held(body, "m_parts");
                Parts = Expression.Lambda<Func<object, object>>(Expression.Convert(Expression.Field(one, parts), typeof(object)), o).Compile();
                Many = Expression.Lambda<Func<object, int>>(Expression.Property(Expression.Convert(o, parts.FieldType), "Count"), o).Compile();
                Copy = Expression.Lambda<Action<object, object>>(Expression.Call(Expression.Convert(o, parts.FieldType), parts.FieldType.GetMethod("CopyTo", new[] { piece.MakeArrayType() }), Expression.Convert(to, piece.MakeArrayType())), o, to).Compile();

                Stands = Expression.Lambda<Func<object, MatrixD>>(Expression.Property(Expression.Convert(Expression.Property(one, Asked(body, "Owner")), Kind("VRage.Render.Scene.MyActor")), "LastWorldMatrix"), o).Compile();

                one = Expression.Convert(o, piece);
                Offset = Expression.Lambda<Func<object, Vector3D>>(Expression.Field(one, Held(piece, "m_offset")), o).Compile();
                Shown = Expression.Lambda<Func<object, bool>>(Expression.Field(one, Held(piece, "m_visible")), o).Compile();
                Ring = Expression.Lambda<Func<object, int>>(Expression.Field(one, Held(piece, "m_lod")), o).Compile();

                // The mesh of a piece, its buffers, and the matrix it is drawn with.
                ParameterExpression f = Expression.Parameter(typeof(Found).MakeByRefType(), "f");
                MethodInfo mesh = AccessTools.Method(meshes, "TryGetLodMesh");
                Type id = mesh.GetParameters()[2].ParameterType.GetElementType();
                ParameterExpression which = Expression.Variable(id), owner = Expression.Variable(Asked(piece, "Owner").PropertyType), buffers = Expression.Variable(Held(meshes, "LodMeshBuffers").FieldType.GetElementType());
                Expression index = Expression.Field(which, Held(id, "Index"));
                Expression corners = Expression.Field(buffers, Held(buffers.Type, "VB0")), order = Expression.Field(buffers, Held(buffers.Type, "IB"));
                Type buffer = Kind("VRage.Render11.Resources.IBuffer"), actor = Kind("VRage.Render.Scene.MyActor");
                Expression infos = Expression.Property(Expression.Field(null, Held(meshes, "LodMeshInfos")), "Data");
                Expression its = Expression.Convert(owner, actor);
                Vertices = Expression.Lambda<Func<object, object>>(Expression.Block(new[] { which }, Expression.Condition(Expression.Call(mesh, Expression.Field(one, Held(piece, "m_mesh")), Expression.Constant(0), which),
                    Expression.Convert(Expression.Field(Expression.ArrayIndex(Expression.Field(null, Held(meshes, "LodMeshBuffers")), index), Held(buffers.Type, "VB0")), typeof(object)), Expression.Constant(null))), o).Compile();
                Reader read = Expression.Lambda<Reader>(Expression.Block(new[] { which, owner, buffers },
                    Expression.Assign(Expression.Field(f, "Corners"), Expression.Constant(null, typeof(Buffer))),
                    Expression.Assign(Expression.Field(f, "Order"), Expression.Constant(null, typeof(Buffer))),
                    Expression.Assign(owner, Expression.Property(one, Asked(piece, "Owner"))),
                    Expression.IfThen(Expression.AndAlso(Expression.NotEqual(owner, Expression.Constant(null)), Expression.AndAlso(Expression.Property(its, "HasLocalAabb"), Expression.Call(mesh, Expression.Field(one, Held(piece, "m_mesh")), Expression.Constant(0), which))),
                        Expression.Block(
                            Expression.Assign(buffers, Expression.ArrayIndex(Expression.Field(null, Held(meshes, "LodMeshBuffers")), index)),
                            Expression.Assign(Expression.Field(f, "Vertices"), Expression.Convert(corners, typeof(object))),
                            Expression.Assign(Expression.Field(f, "Indices"), Expression.Convert(order, typeof(object))),
                            Expression.IfThen(Expression.AndAlso(Expression.NotEqual(corners, Expression.Constant(null)), Expression.NotEqual(order, Expression.Constant(null))), Expression.Block(
                                Expression.Assign(Expression.Field(f, "Corners"), Expression.Property(Expression.Convert(corners, buffer), "Buffer")),
                                Expression.Assign(Expression.Field(f, "Order"), Expression.Property(Expression.Convert(order, buffer), "Buffer")),
                                Expression.Assign(Expression.Field(f, "Kind"), Expression.Convert(Expression.Property(order, "Format"), typeof(int))),
                                Expression.Assign(Expression.Field(f, "Count"), Expression.Field(Expression.ArrayIndex(infos, index), "IndicesNum")),
                                Expression.Assign(Expression.Field(f, "World"), Expression.Property(its, "LastWorldMatrix")),
                                Expression.Assign(Expression.Field(f, "Local"), Expression.Property(its, "LocalAabb"))))))), o, f).Compile();
                foreach (Delegate ready in new Delegate[] { Bodies, Planet, Gone, Middle, Offset, Stands, Parts, Many, Copy, Shown, Ring, Vertices, read })
                    System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(ready);
                Read = read;
            }

            private static Type Kind(string name) => AccessTools.TypeByName(name) ?? throw new MissingMemberException("the game has no " + name);
            private static FieldInfo Held(Type kind, string name) => AccessTools.Field(kind, name) ?? throw new MissingMemberException(kind.Name + " has no " + name);
            private static PropertyInfo Asked(Type kind, string name) => AccessTools.Property(kind, name) ?? throw new MissingMemberException(kind.Name + " has no " + name);
        }

        private static readonly Dictionary<object, Piece> Kept = new Dictionary<object, Piece>();
        private static readonly List<object> Away = new List<object>();
        private static readonly Stack<Piece> Spare = new Stack<Piece>();
        private static object _body;
        private static object[] _parts;
        private static int _look, _passes, _sweep;
        private static bool _rowsDue;
        private static float[] _rowsText = new float[0];

        /// <summary>Which of the game's voxel materials are snow, a bit each (SnowBed.Own).</summary>
        private static readonly uint[] OwnSnow = new uint[8];
        internal static void Own(byte material, bool snow)
        {
            uint bit = 1u << (material & 31);
            OwnSnow[material >> 5] = snow ? OwnSnow[material >> 5] | bit : OwnSnow[material >> 5] & ~bit;
        }

        // The planet's body: the one with its middle where the planet's is. Looked for again now and then, as it may have been let go of and used for another.
        private static object Body(Vector3D centre)
        {
            if (_body != null && (++_look & 31) != 0 && !Game.Gone(_body))
                return _body;
            object best = null;
            double nearest = 1000.0;
            foreach (object one in Game.Bodies())
            {
                if (Game.Gone(one) || !Game.Planet(one))
                    continue;
                double far = Vector3D.Distance(Game.Middle(one), centre);
                if (far >= nearest)
                    continue;
                nearest = far;
                best = one;
            }

            if (!ReferenceEquals(best, _body) && _body != null)
                Empty();
            return _body = best;
        }

        // Which pieces lie in the squares now, and what is another than it was. False: there is no planet's body there.
        private static bool Gather(Vector3D camera, Vector3D centre)
        {
            object body = Body(centre);
            Trouble = body == null ? "the game has no body of ground for this planet" : null;
            if (body == null)
                return false;

            // Those that are in the squares are looked at in every frame; the whole lot of them only now and then, and at once when one of these has changed or gone (another then has its place).
            bool all = (++_sweep & 7) == 0 || Kept.Count == 0;
            if (!all)
                foreach (KeyValuePair<object, Piece> one in Kept)
                    if (!Game.Shown(one.Key) || !ReferenceEquals(Game.Vertices(one.Key), one.Value.Vertices))
                    {
                        all = true;
                        break;
                    }
            if (!all)
                return true;

            object parts = Game.Parts(body);
            int many = Game.Many(parts);
            if (_parts == null || _parts.Length < many)
                _parts = (object[])Array.CreateInstance(Game.PieceKind, many + many / 4 + 64);
            Game.Copy(parts, _parts);

            _passes++;
            var found = default(Found);
            Vector3D at = Frame.To(camera);
            double reach = Finest * (1 << Levels - 1) * (Side / 2 + Step);
            // (The camera in the planet's own voxels: most pieces are nowhere near, and one look tells.)
            MatrixD stands = Game.Stands(body);
            Vector3D here = Vector3D.TransformNormal(camera - stands.Translation, MatrixD.Transpose(stands));
            for (int n = 0; n < many; n++)
            {
                object piece = _parts[n];
                if (!Game.Shown(piece))
                    continue;
                int ring = Game.Ring(piece);
                if (ring > CoarsestRing)
                    continue;
                double half = 17.0 * (1 << ring), far = 1.42 * reach + 1.8 * half + 60.0;
                Vector3D off = Game.Offset(piece);
                double ox = off.X + half - here.X, oy = off.Y + half - here.Y, oz = off.Z + half - here.Z;
                if (ox * ox + oy * oy + oz * oz > far * far)
                    continue;
                Game.Read(piece, ref found);
                bool had = Kept.TryGetValue(piece, out Piece kept);
                if (found.Corners == null || found.Order == null)
                {
                    // (Its buffers are on their way, or it is empty. What has been drawn of it stays until they come.)
                    if (had)
                    {
                        kept.Seen = _passes;
                        kept.Vertices = found.Vertices;
                        kept.Corners = kept.Order = null;
                    }
                    continue;
                }

                if (had && kept.Corners != null && ReferenceEquals(kept.Vertices, found.Vertices))
                {
                    if (Near(kept.Box, at, reach + 40.0))
                        kept.Seen = _passes;
                    continue;
                }

                Box box = Lies(ref found, out Vector4 east, out Vector4 north, out Vector4 up);
                if (!Near(box, at, reach))
                    continue;
                if (had)
                    Due(kept.Box);
                else
                    Kept[piece] = kept = Spare.Count > 0 ? Spare.Pop() : new Piece();
                kept.Vertices = found.Vertices;
                kept.Corners = found.Corners;
                kept.Order = found.Order;
                kept.Count = found.Count;
                kept.Wide = found.Kind == (int)SharpDX.DXGI.Format.R32_UInt;
                kept.Box = box;
                kept.East = east;
                kept.North = north;
                kept.Up = up;
                kept.Seen = _passes;
                kept.Row = -1;
                _rowsDue = true;
                Due(box);
            }

            foreach (KeyValuePair<object, Piece> one in Kept)
                if (one.Value.Seen != _passes)
                    Away.Add(one.Key);
            foreach (object piece in Away)
            {
                Piece kept = Kept[piece];
                Due(kept.Box);
                Kept.Remove(piece);
                kept.Vertices = null;
                kept.Corners = kept.Order = null;
                Spare.Push(kept);
            }

            Away.Clear();
            Array.Clear(_parts, 0, many);
            return true;
        }

        private static bool Near(Box box, Vector3D at, double reach)
        {
            return box.X0 < at.X + reach && box.X1 > at.X - reach && box.Y0 < at.Y + reach && box.Y1 > at.Y - reach;
        }

        // Where a piece lies in the level frame, and the rows that take its corners there.
        private static Box Lies(ref Found found, out Vector4 east, out Vector4 north, out Vector4 up)
        {
            MatrixD m = found.World;
            LevelFrame frame = Frame;
            Vector3D x = new Vector3D(m.M11, m.M12, m.M13), y = new Vector3D(m.M21, m.M22, m.M23), z = new Vector3D(m.M31, m.M32, m.M33), t = m.Translation - frame.At;
            Vector4 Row(Vector3D axis) => new Vector4((float)Vector3D.Dot(x, axis), (float)Vector3D.Dot(y, axis), (float)Vector3D.Dot(z, axis), (float)Vector3D.Dot(t, axis));
            east = Row(frame.East);
            north = Row(frame.North);
            up = Row(frame.Up);
            Vector3 low = found.Local.Min, high = found.Local.Max;
            void Span(Vector4 row, out float from, out float to)
            {
                float mid = row.W + 0.5f * (row.X * (low.X + high.X) + row.Y * (low.Y + high.Y) + row.Z * (low.Z + high.Z));
                float half = 0.5f * (Math.Abs(row.X * (high.X - low.X)) + Math.Abs(row.Y * (high.Y - low.Y)) + Math.Abs(row.Z * (high.Z - low.Z)));
                from = mid - half;
                to = mid + half;
            }

            Box box;
            Span(east, out box.X0, out box.X1);
            Span(north, out box.Y0, out box.Y1);
            return box;
        }

        // Every piece's rows, side by side, one instance each.
        private static void SendRows(DeviceContext c)
        {
            if (!_rowsDue && _rows != null)
                return;
            int many = Kept.Count;
            if (_rows == null || many > _rowsFit)
            {
                Utilities.Dispose(ref _rows);
                _rowsFit = Math.Max(many + many / 2, 128);
                _rows = GpuMemory.Made(new Buffer(_device, _rowsFit * 48, ResourceUsage.Default, BindFlags.VertexBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "SnowBed.rows");
                _rowsText = new float[_rowsFit * 12];
            }

            int row = 0;
            foreach (Piece piece in Kept.Values)
            {
                piece.Row = row;
                int n = 12 * row++;
                Put(n, piece.East);
                Put(n + 4, piece.North);
                Put(n + 8, piece.Up);
            }

            if (many > 0)
                fixed (float* text = _rowsText)
                    c.UpdateSubresource(new DataBox((IntPtr)text, 0, 0), _rows, 0, new ResourceRegion(0, 0, 0, many * 48, 1, 1));
            _rowsDue = false;
        }

        private static void Put(int n, Vector4 row)
        {
            _rowsText[n] = row.X;
            _rowsText[n + 1] = row.Y;
            _rowsText[n + 2] = row.Z;
            _rowsText[n + 3] = row.W;
        }

        private static void RestPieces()
        {
            Kept.Clear();
            Spare.Clear();
            _body = null;
            Trouble = null;
            _parts = null;
            _rowsDue = false;
            _rowsText = new float[0];
        }
    }
}
