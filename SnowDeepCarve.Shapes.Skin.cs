using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using VRage;
using VRage.Game.Models;
using VRage.Import;
using VRageMath;
using VRageRender.Import;

namespace WeatherSurfaces
{
    // SHAPES, the undersides. Out of the triangles of all the models a thing is made of come those that can be seen from below, joined and thinned: what CARVING draws. Works on arrays the game made when it
    // read its models and never changes, beside the game (Task): no game object is asked here.
    internal static partial class SnowDeepCarve
    {
        /// <summary>The triangles of one of the game's models: its own arrays (taken on the game's thread, only read).</summary>
        internal sealed class SkinModel
        {
            private readonly MyModel _from;                 // (for how a dented tile hangs on its bones; read by the worker, never changed once loaded)
            private readonly MyCompressedVertexNormal[] _points;
            private readonly MyTriangleVertexIndices[] _corners;
            private readonly List<int> _runs = new List<int>();     // first and many, of the triangles that are solid
            public readonly bool Any;

            // What the worker makes of them, kept while its job lasts.
            internal Vector3[] Points;
            internal int[] Corners;
            internal Vector3 Low, High;
            private Vector4UByte[] _bones;
            private Vector4[] _weights;

            public SkinModel(MyModel from)
            {
                _from = from;
                _points = from.Vertices;
                _corners = from.Triangles;
                if (_points == null || _corners == null || from.GetTrianglesCount() == 0)
                    return;
                int all = Math.Min(from.GetTrianglesCount(), _corners.Length);
                foreach (VRageRender.Models.MyMesh mesh in from.GetMeshList())
                {
                    switch (mesh.Material?.DrawTechnique ?? MyMeshDrawTechnique.MESH)
                    {
                        // (Painted on other faces, or made of light: as RainStops.Capture.)
                        case MyMeshDrawTechnique.DECAL:
                        case MyMeshDrawTechnique.DECAL_NOPREMULT:
                        case MyMeshDrawTechnique.HOLO:
                        case MyMeshDrawTechnique.SHIELD:
                        case MyMeshDrawTechnique.SHIELD_LIT:
                        case MyMeshDrawTechnique.ATMOSPHERE:
                        case MyMeshDrawTechnique.CLOUD_LAYER:
                            continue;
                    }

                    int first = Math.Max(mesh.TriStart, 0), many = Math.Min(mesh.TriCount, all - first);
                    if (many <= 0)
                        continue;
                    _runs.Add(first);
                    _runs.Add(many);
                }

                Any = _runs.Count > 0;
            }

            /// <summary>(Made by hand: checks.)</summary>
            internal SkinModel(Vector3[] points, int[] corners)
            {
                Points = points;
                Corners = corners;
                Any = true;
                Bounds(points);
            }

            internal int Triangles => Corners.Length / 3;

            internal void Ready()
            {
                if (Volatile.Read(ref Points) != null)
                    return;
                var points = new Vector3[_points.Length];
                for (int n = 0; n < points.Length; n++)
                    points[n] = VF_Packer.UnpackPosition(ref _points[n].Position);
                int many = 0;
                for (int n = 1; n < _runs.Count; n += 2)
                    many += _runs[n];
                var corners = new int[many * 3];
                int at = 0;
                for (int n = 0; n < _runs.Count; n += 2)
                    for (int t = _runs[n]; t < _runs[n] + _runs[n + 1]; t++)
                    {
                        ref MyTriangleVertexIndices c = ref _corners[t];
                        corners[at++] = c.I0;
                        corners[at++] = c.I1;
                        corners[at++] = c.I2;
                    }

                // (The points last: a job that was called off may still be at the same model on another thread, and goes by them.)
                Corners = corners;
                Bounds(points);
                Volatile.Write(ref Points, points);
            }

            private void Bounds(Vector3[] points)
            {
                Vector3 low = new Vector3(1e9f), high = new Vector3(-1e9f);
                foreach (int c in Corners)
                {
                    low = Vector3.Min(low, points[c]);
                    high = Vector3.Max(high, points[c]);
                }

                Low = low;
                High = high;
            }

            /// <summary>Where its points are, in the metres of what it is a part of; dented as the game's shader dents a tile (VertexTemplateBase.hlsli), if it is.</summary>
            internal void Placed(in SkinPiece piece, Vector3[] into)
            {
                Matrix at = piece.At;
                if (piece.Dents == 0)
                {
                    for (int n = 0; n < Points.Length; n++)
                        Vector3.Transform(ref Points[n], ref at, out into[n]);
                    return;
                }

                if (_weights == null)
                {
                    var bones = new Vector4UByte[Points.Length];
                    var weights = new Vector4[Points.Length];
                    for (int t = 0; t < _from.GetTrianglesCount(); t++)
                    {
                        MyTriangle_BoneIndicesWeigths? of = _from.GetBoneIndicesWeights(t);
                        if (of == null)
                            break;
                        ref MyTriangleVertexIndices c = ref _corners[t];
                        bones[c.I0] = of.Value.Vertex0.Indices; weights[c.I0] = of.Value.Vertex0.Weights;
                        bones[c.I1] = of.Value.Vertex1.Indices; weights[c.I1] = of.Value.Vertex1.Weights;
                        bones[c.I2] = of.Value.Vertex2.Indices; weights[c.I2] = of.Value.Vertex2.Weights;
                    }

                    _bones = bones;
                    _weights = weights;
                }

                MyCubeInstanceData dents = piece.Bones[0];
                for (int n = 0; n < Points.Length; n++)
                {
                    Vector3.Transform(ref Points[n], ref at, out into[n]);
                    if (_weights[n] != Vector4.Zero)
                        into[n] += dents.ComputeBoneOffset(ref _bones[n], ref _weights[n]);
                }
            }
        }

        /// <summary>One model of what a thing is made of, and where it sits in it.</summary>
        internal struct SkinPiece
        {
            public SkinModel Model;
            public Matrix At;                       // from the model's metres to the thing's
            public MyCubeInstanceData[] Bones;      // of a dented tile of armour (one), or null
            public float Dents;                     // how far any of its points may be out of place, metres; 0: whole
        }

        /// <summary>What is asked of the worker, and what comes of it.</summary>
        internal sealed class SkinJob
        {
            public List<SkinPiece> Pieces;
            public List<SkinPiece[]> Read;          // or these, one after the other, the last of them filled up to `Last` (a list that grows would be copied on the game's thread)
            public int Last;
            public Vector3 Down;                    // the way down in the thing's own axes that it is seen along; zero: from everywhere (what turns by itself)
            public float Cell = 0.03f;              // metres: how fine it is looked at
            public float Join = 0.02f;              // corners nearer than this become one
            public int Most = 60000;                // triangles there should be at the most: the corners are joined over more until it is so,
            public float JoinMost = 0.05f;          // but over no more than this
            public volatile bool Cancelled;

            public Vector3[] Points;
            public int[] Corners;
            public Vector3 Low, High;
            public int Of;                          // triangles there were
            public double Ms;
            public float Joined;                    // metres, in the end
        }

        // What the worker works in, kept from one underside to the next: each of a 120 m ship passed 96 MB through the runtime's hands otherwise, and the game stands still while that is cleared away. Let go of
        // once nothing has been made for a minute (Rest).
        internal sealed class Bench
        {
            public float[] Heights = new float[0], Most = new float[0], Keys = new float[0];
            public int[] Which = new int[0], Order = new int[0], Firsts = new int[0];
            public Vector3[] Seen = new Vector3[0], Placed = new Vector3[0], Lows = new Vector3[0], Highs = new Vector3[0];
            public bool[] Kept = new bool[0];
            public SkinPiece[] Pieces = new SkinPiece[0];
            public readonly List<Vector3> Points = new List<Vector3>();
            public readonly List<int> Corners = new List<int>();
            public readonly Dictionary<long, int> At = new Dictionary<long, int>();
            public readonly HashSet<(int, int, int)> Had = new HashSet<(int, int, int)>();

            /// <summary>One that holds so many at least: the same as long as it does. What was in it is no longer good.</summary>
            public static T[] Room<T>(ref T[] has, int many) => has.Length >= many ? has : has = new T[many + many / 4];
        }

        private const int Chunk = 512;                  // pieces handed over in one array
        private const int RestAfter = 3600;             // updates
        private static Bench _bench;                    // when nobody works with it
        private static readonly Stack<SkinPiece[]> Chunks = new Stack<SkinPiece[]>();
        private static readonly Dictionary<MyModel, SkinModel> Models = new Dictionary<MyModel, SkinModel>();   // read already (game thread)
        private static int _workedAt;

        private static SkinPiece[] ChunkOf()
        {
            lock (Chunks)
                return Chunks.Count > 0 ? Chunks.Pop() : new SkinPiece[Chunk];
        }

        // Game thread.
        private static void Rest(bool now = false)
        {
            if (!now && (_look - _workedAt < RestAfter || _working != null || Waiting.Count > 0 || _surveying != null) || _bench == null && Models.Count == 0)
                return;
            Volatile.Write(ref _bench, null);
            Models.Clear();
            lock (Chunks)
                Chunks.Clear();
        }

        /// <summary>A tile of armour as the game has it.</summary>
        internal static SkinPiece TileOf(SkinModel model, in MyCubeInstanceData tile)
        {
            var piece = new SkinPiece { Model = model, At = tile.LocalMatrix };
            if (tile.EnableSkinning)
            {
                piece.Bones = new[] { tile };
                for (int n = 0; n < 9; n++)
                    piece.Dents = Math.Max(piece.Dents, tile.GetDenormalizedBone(n).AbsMax());
            }

            return piece;
        }

        internal static SkinJob JobFor(List<SkinPiece> pieces, Vector3 down, float size, int most) => new SkinJob { Pieces = pieces, Down = down, Most = most, Cell = size > 1f ? 0.05f : 0.025f, Join = size > 1f ? 0.04f : 0.02f, JoinMost = size > 1f ? 0.21f : 0.07f };

        // Ways it is looked at from below: straight, and leaning, so that it holds until the thing stands on another of its sides (half the way to the next: 55 degrees at a corner).
        private static readonly float[] Lean = { 0f, 25f, 25f, 25f, 25f, 50f, 50f, 50f, 50f };

        internal static List<Vector3> Ways(Vector3 down)
        {
            var ways = new List<Vector3>();
            if (down == Vector3.Zero)
            {
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                            if (Math.Abs(x) + Math.Abs(y) + Math.Abs(z) != 0 && Math.Abs(x) + Math.Abs(y) + Math.Abs(z) != 2)
                                ways.Add(Vector3.Normalize(new Vector3(x, y, z)));
                return ways;
            }

            down.Normalize();
            Vector3 a = Vector3.CalculatePerpendicularVector(down), b = Vector3.Cross(down, a);
            for (int n = 0; n < Lean.Length; n++)
            {
                double tilt = MathHelper.ToRadians(Lean[n]), round = (n - 1) * Math.PI * 0.5 + (n >= 5 ? Math.PI * 0.25 : 0.0);
                ways.Add(down * (float)Math.Cos(tilt) + (a * (float)Math.Cos(round) + b * (float)Math.Sin(round)) * (float)Math.Sin(tilt));
            }

            return ways;
        }

        /// <summary>A picture of what is lowest over each cell, seen from below; which triangle that is.</summary>
        internal sealed class FromBelow
        {
            private const int Tile = 8;
            public readonly Vector3 X, Y, Up;
            public readonly float Cell, Left, Front;
            public readonly int Wide, Deep, Tiles;
            public readonly float[] High;
            public readonly int[] Which;
            private readonly float[] _most;             // the highest of a tile's cells: what begins over that is hidden there
            private readonly Bench _in;

            public FromBelow(Vector3 down, Vector3 low, Vector3 high, float cell, int cellsMost, Bench bench = null)
            {
                _in = bench ?? new Bench();
                Up = -down;
                X = Vector3.CalculatePerpendicularVector(Up);
                Y = Vector3.Cross(Up, X);
                Vector3 middle = (low + high) * 0.5f, half = (high - low) * 0.5f;
                float x = Vector3.Dot(middle, X), y = Vector3.Dot(middle, Y), rx = Vector3.Dot(half, Vector3.Abs(X)), ry = Vector3.Dot(half, Vector3.Abs(Y));
                Cell = Math.Max(cell, (float)Math.Sqrt(4.0 * rx * ry / cellsMost));
                Wide = (int)(2f * rx / Cell) + 3;
                Deep = (int)(2f * ry / Cell) + 3;
                Left = x - rx - Cell;
                Front = y - ry - Cell;
                int many = Wide * Deep;
                High = Bench.Room(ref _in.Heights, many);
                Which = Bench.Room(ref _in.Which, many);
                for (int n = 0; n < many; n++)
                {
                    High[n] = float.MaxValue;
                    Which[n] = -1;
                }

                Tiles = (Wide + Tile - 1) / Tile;
                int tiles = Tiles * ((Deep + Tile - 1) / Tile);
                _most = Bench.Room(ref _in.Most, tiles);
                for (int n = 0; n < tiles; n++)
                    _most[n] = float.MaxValue;
            }

            /// <summary>The cells a box may cover, and how low it comes; false: all of them have something lower already.</summary>
            private bool Shows(Vector3 low, Vector3 high, out int x0, out int y0, out int x1, out int y1)
            {
                Vector3 middle = (low + high) * 0.5f, half = (high - low) * 0.5f;
                float x = Vector3.Dot(middle, X), y = Vector3.Dot(middle, Y), rx = Vector3.Dot(half, Vector3.Abs(X)), ry = Vector3.Dot(half, Vector3.Abs(Y)), least = Vector3.Dot(middle, Up) - Vector3.Dot(half, Vector3.Abs(Up));
                x0 = Math.Max((int)((x - rx - Left) / Cell), 0) / Tile;
                y0 = Math.Max((int)((y - ry - Front) / Cell), 0) / Tile;
                x1 = Math.Min((int)((x + rx - Left) / Cell), Wide - 1) / Tile;
                y1 = Math.Min((int)((y + ry - Front) / Cell), Deep - 1) / Tile;
                for (int ty = y0; ty <= y1; ty++)
                    for (int tx = x0; tx <= x1; tx++)
                        if (_most[tx + ty * Tiles] > least)
                            return true;
                return false;
            }

            /// <summary>Lays these triangles in, numbered from `first` on. `low`, `high`: their bounds, in the thing's own metres.</summary>
            public void Add(Vector3[] points, int pointsMany, int[] corners, int cornersMany, int first, Vector3 low, Vector3 high, bool whole = false)
            {
                if (!Shows(low, high, out int x0, out int y0, out int x1, out int y1) && !whole)
                    return;
                Vector3[] _seen = Bench.Room(ref _in.Seen, pointsMany);
                float per = 1f / Cell;
                for (int n = 0; n < pointsMany; n++)
                {
                    Vector3 p = points[n];
                    // (In cells, their middles at whole numbers.)
                    _seen[n] = new Vector3((Vector3.Dot(p, X) - Left) * per - 0.5f, (Vector3.Dot(p, Y) - Front) * per - 0.5f, Vector3.Dot(p, Up));
                }

                for (int t = 0; t < cornersMany; t += 3)
                    Lay(ref _seen[corners[t]], ref _seen[corners[t + 1]], ref _seen[corners[t + 2]], first + t / 3);
                if (whole)
                    return;         // (nothing is to be hidden by it: checks)
                for (int ty = y0; ty <= y1; ty++)
                    for (int tx = x0; tx <= x1; tx++)
                    {
                        float most = float.MinValue;
                        for (int y = ty * Tile; y < Math.Min(ty * Tile + Tile, Deep); y++)
                            for (int x = tx * Tile; x < Math.Min(tx * Tile + Tile, Wide); x++)
                                most = Math.Max(most, High[x + y * Wide]);
                        _most[tx + ty * Tiles] = most;
                    }
            }

            private void Lay(ref Vector3 a, ref Vector3 b, ref Vector3 c, int which)
            {
                int y0 = (int)Math.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 1e-3f), y1 = (int)Math.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) + 1e-3f);
                if (y0 > y1)
                    return;
                int x0 = (int)Math.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 1e-3f), x1 = (int)Math.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) + 1e-3f);
                if (x0 > x1)
                    return;
                float abx = b.X - a.X, aby = b.Y - a.Y, acx = c.X - a.X, acy = c.Y - a.Y, area = abx * acy - acx * aby;
                if (Math.Abs(area) < 1e-6f)
                    return;
                float per = 1f / area;
                x0 = Math.Max(x0, 0); y0 = Math.Max(y0, 0); x1 = Math.Min(x1, Wide - 1); y1 = Math.Min(y1, Deep - 1);
                // How far to the second and the third corner, and how that goes on with each cell.
                float vx = acy * per, vy = -acx * per, wx = -aby * per, wy = abx * per, hv = b.Z - a.Z, hw = c.Z - a.Z;
                for (int y = y0; y <= y1; y++)
                {
                    float v = (x0 - a.X) * vx + (y - a.Y) * vy, w = (x0 - a.X) * wx + (y - a.Y) * wy;
                    int at = x0 + y * Wide;
                    for (int x = x0; x <= x1; x++, at++, v += vx, w += wx)
                    {
                        if (v < -1e-4f || w < -1e-4f || v + w > 1.0002f)
                            continue;
                        float high = a.Z + v * hv + w * hw;
                        // (Of two that lie in each other the first stays: half a millimetre.)
                        if (high < High[at] - 0.0005f)
                        {
                            High[at] = high;
                            Which[at] = which;
                        }
                    }
                }
            }
        }

        private const float InSnow = 3f;        // metres over the lowest that are joined finely

        internal const int CellsLooked = 1500000;

        /// <summary>The worker's work, whole.</summary>
        internal static void Make(SkinJob job)
        {
            Bench bench = Interlocked.Exchange(ref _bench, null) ?? new Bench();
            try
            {
                Make(job, bench);
            }
            finally
            {
                Array.Clear(bench.Pieces, 0, bench.Pieces.Length);      // (they name models)
                Volatile.Write(ref _bench, bench);
            }
        }

        private static void Make(SkinJob job, Bench bench)
        {
            long started = Stopwatch.GetTimestamp();
            int many = job.Pieces?.Count ?? (job.Read.Count - 1) * Chunk + job.Last, most = 0;
            SkinPiece[] pieces = Bench.Room(ref bench.Pieces, many);
            job.Pieces?.CopyTo(pieces);
            for (int n = 0; job.Read != null && n < job.Read.Count; n++)
            {
                Array.Copy(job.Read[n], 0, pieces, n * Chunk, n + 1 < job.Read.Count ? Chunk : job.Last);
                lock (Chunks)
                    Chunks.Push(job.Read[n]);
            }

            job.Read = null;
            Vector3[] lows = Bench.Room(ref bench.Lows, many), highs = Bench.Room(ref bench.Highs, many);
            int[] firsts = Bench.Room(ref bench.Firsts, many + 1);
            firsts[0] = 0;
            Vector3 low = new Vector3(1e9f), high = new Vector3(-1e9f);
            for (int n = 0; n < many; n++)
            {
                SkinPiece piece = pieces[n];
                piece.Model.Ready();
                most = Math.Max(most, piece.Model.Points.Length);
                firsts[n + 1] = firsts[n] + piece.Model.Triangles;
                Vector3 middle = (piece.Model.Low + piece.Model.High) * 0.5f, half = (piece.Model.High - piece.Model.Low) * 0.5f;
                middle = Vector3.Transform(middle, piece.At);
                half = Vector3.Abs(piece.At.Right) * half.X + Vector3.Abs(piece.At.Up) * half.Y + Vector3.Abs(piece.At.Backward) * half.Z + piece.Dents;
                lows[n] = middle - half;
                highs[n] = middle + half;
                low = Vector3.Min(low, lows[n]);
                high = Vector3.Max(high, highs[n]);
            }

            job.Of = firsts[many];
            bool[] kept = Bench.Room(ref bench.Kept, job.Of);
            Array.Clear(kept, 0, job.Of);
            Vector3[] placed = Bench.Room(ref bench.Placed, most);
            int[] order = Bench.Room(ref bench.Order, many);
            float[] keys = Bench.Room(ref bench.Keys, many);
            job.Pieces = null;
            foreach (Vector3 down in Ways(job.Down))
            {
                if (job.Cancelled)
                    return;
                var picture = new FromBelow(down, low, high, job.Cell, CellsLooked, bench);
                int[] which = picture.Which;
                // The lowest first: what is over them is then seen to be hidden without a look at its triangles.
                for (int n = 0; n < many; n++)
                {
                    order[n] = n;
                    keys[n] = Vector3.Dot((lows[n] + highs[n]) * 0.5f, picture.Up) - Vector3.Dot((highs[n] - lows[n]) * 0.5f, Vector3.Abs(picture.Up));
                }

                Array.Sort(keys, order, 0, many);
                for (int o = 0; o < many; o++)
                {
                    int n = order[o];
                    SkinPiece piece = pieces[n];
                    piece.Model.Placed(piece, placed);
                    picture.Add(placed, piece.Model.Points.Length, piece.Model.Corners, piece.Model.Corners.Length, firsts[n], lows[n], highs[n]);
                }

                int cells = picture.Wide * picture.Deep;
                for (int n = 0; n < cells; n++)
                    if (which[n] >= 0)
                        kept[which[n]] = true;
            }

            // Joined: corners that fall together are one, triangles that have shrunk to nothing are gone. Finely where it can stand in snow (the lowest metres for one of the ways it may lean), the rest over more
            // when it has too many.
            float join = job.Join;
            Vector3[] ways = Ways(job.Down).ToArray();
            var floors = new float[ways.Length];
            for (int w = 0; w < ways.Length; w++)
                floors[w] = float.MaxValue;
            for (int n = 0; n < many; n++)
                for (int w = 0; w < ways.Length; w++)
                    floors[w] = Math.Min(floors[w], -Vector3.Dot((lows[n] + highs[n]) * 0.5f, ways[w]) - Vector3.Dot((highs[n] - lows[n]) * 0.5f, Vector3.Abs(ways[w])) + InSnow);
            for (int tries = 0; ; tries++)
            {
                if (job.Cancelled)
                    return;
                Join(job, bench, many, firsts, kept, placed, join, low, ways, floors);
                job.Joined = join;
                if (bench.Corners.Count <= job.Most * 3 || join * 1.5f > job.JoinMost)
                    break;
                join *= 1.5f;
            }

            job.Points = bench.Points.ToArray();
            job.Corners = bench.Corners.ToArray();
            job.Low = new Vector3(1e9f);
            job.High = new Vector3(-1e9f);
            foreach (Vector3 p in job.Points)
            {
                job.Low = Vector3.Min(job.Low, p);
                job.High = Vector3.Max(job.High, p);
            }

            job.Ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        }

        private static void Join(SkinJob job, Bench bench, int many, int[] firsts, bool[] kept, Vector3[] placed, float join, Vector3 low, Vector3[] ways, float[] floors)
        {
            List<Vector3> points = bench.Points;
            List<int> corners = bench.Corners;
            Dictionary<long, int> at = bench.At;
            HashSet<(int, int, int)> had = bench.Had;
            points.Clear();
            corners.Clear();
            at.Clear();
            had.Clear();
            float per = 1f / join, perFine = 1f / Math.Min(join, job.Join * 1.5f);
            bool alike = per == perFine;
            for (int n = 0; n < many; n++)
            {
                SkinPiece piece = bench.Pieces[n];
                bool ready = false;
                int[] from = piece.Model.Corners;
                for (int t = 0; t < piece.Model.Triangles; t++)
                {
                    if (!kept[firsts[n] + t])
                        continue;
                    if (!ready)
                        piece.Model.Placed(piece, placed);
                    ready = true;
                    int a = One(placed[from[3 * t]]), b = One(placed[from[3 * t + 1]]), c = One(placed[from[3 * t + 2]]);
                    if (a == b || b == c || c == a)
                        continue;
                    // (Either way round is the same here.)
                    int first = Math.Min(a, Math.Min(b, c)), last = Math.Max(a, Math.Max(b, c));
                    if (!had.Add((first, a + b + c - first - last, last)))
                        continue;
                    corners.Add(a);
                    corners.Add(b);
                    corners.Add(c);
                }
            }

            int One(Vector3 p)
            {
                bool fine = alike;
                for (int w = 0; w < ways.Length && !fine; w++)
                    fine = -Vector3.Dot(p, ways[w]) < floors[w];
                Vector3 q = (p - low) * (fine ? perFine : per);
                long key = (long)(q.X + 1.5f) | (long)(q.Y + 1.5f) << 21 | (long)(q.Z + 1.5f) << 42 | (fine ? 0L : 1L << 63);
                if (!at.TryGetValue(key, out int which))
                {
                    at.Add(key, which = points.Count);
                    points.Add(p);
                }

                return which;
            }
        }

        // One at a time, and never in the way of the game.
        private static void MakeAside(SkinJob job)
        {
            ThreadPriority was = Thread.CurrentThread.Priority;
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                Make(job);
            }
            finally
            {
                Thread.CurrentThread.Priority = was;
            }
        }
    }
}
