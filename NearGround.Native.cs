using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using VRage.Game.Voxels;
using VRage.Voxels;
using VRageMath;

namespace WeatherSurfaces
{
    internal static partial class NearGround
    {
        // Only the game thread owns High. W moves with the surveyed height
        // (0 unchecked, -1 other or ambiguous, 1 exposed snow). A single worker
        // sees a short batch of storage coordinates, never the live survey.
        private static class Native
        {
            private const int Batch = 32;
            private const MyStorageDataTypeFlags Both = MyStorageDataTypeFlags.Content | MyStorageDataTypeFlags.Material;
            private static readonly Vector3I[] Points = new Vector3I[Batch];
            private static readonly int[] Cells = new int[Batch];
            private static readonly byte[] Found = new byte[Batch];
            private static readonly sbyte[] Kinds = new sbyte[256];
            private static MyStorageData _data;
            private static MyPlanet _body;
            private static Task<int> _job;
            private static int _x, _y, _left, _next, _generation, _sent;
            private static float _reach, _altitude;
            private static IMyStorage _storage;
            private static int _requested;
            private static readonly Func<int> Survey = Read;
            public static int Snowy;
            private static readonly object Edits = new object();
            private static BoundingBoxI _edited = BoundingBoxI.CreateInvalid();
            private static volatile bool _dirty;
            private static bool _failed;

            public static void Reset()
            {
                if (_body != null) _body.RangeChanged -= Dug;
                _body = null;
                lock (Edits)
                {
                    _dirty = false;
                    _edited = BoundingBoxI.CreateInvalid();
                }
                _generation++;
                _left = _next = Snowy = 0;
                _failed = false;
                Array.Clear(Kinds, 0, Kinds.Length);
            }

            private static void Dug(MyVoxelBase body, Vector3I low, Vector3I high, MyStorageDataTypeFlags what)
            {
                if ((what & Both) == 0) return;
                lock (Edits)
                {
                    _edited.Include(low - 2);
                    _edited.Include(high + 2);
                    _dirty = true;
                }
            }

            private static Vector3I Point(int n, Vector3D middle, ref MatrixD into)
            {
                Vector3D p = middle + Vector3D.Normalize(Place(n) - middle) * (_level + High[n].X);
                return Vector3I.Round(Vector3D.Transform(p, into));
            }

            public static void Invalidate(int n)
            {
                if (High[n].W > 0f) Snowy--;
                if (High[n].Y > 0f) _loose--;
                High[n].W = High[n].Y = 0f;
            }

            public static bool Update(MyPlanet planet, Vector3D middle, Vector3D camera, bool changed)
            {
                if (_failed) return false;
                if (_body == null)
                {
                    _body = planet;
                    planet.RangeChanged += Dug;
                    changed = true;
                }
                float reach = Math.Min(Side * Cell * 0.5f, Resolved.Now.SnowDriftFar + 2f * Cell);
                float altitude = (float)((camera - middle).Length() - _level);
                if (changed || _reach != reach || Math.Abs(altitude - _altitude) >= Cell)
                {
                    _left = High.Length;
                    _reach = reach;
                    _altitude = altitude;
                }
                if (!_dirty && _job == null && _left == 0 && !Ridges.On) return false;

                bool cleared = false;
                MatrixD into = planet.PositionComp.WorldMatrixInvScaled;
                into.Translation += (Vector3D)(planet.Size / 2) + (Vector3D)planet.StorageMin;
                if (_dirty)
                {
                    BoundingBoxI box;
                    lock (Edits)
                    {
                        box = _edited;
                        _edited = BoundingBoxI.CreateInvalid();
                        _dirty = false;
                    }
                    Ridges.Edited(box, ref into);
                    Vector3I centre = Vector3I.Round(Vector3D.Transform(camera, into));
                    int border = (int)(2 * Side * Cell);
                    if (box.Intersects(new BoundingBoxI(centre - border, centre + border)))
                    {
                        // No in-flight result can restore an edited patch.
                        _generation++;
                        _left = High.Length;
                        for (int n = 0; n < High.Length; n++)
                        {
                            if (High[n].W == 0f || box.Contains(Point(n, middle, ref into)) == ContainmentType.Disjoint) continue;
                            Invalidate(n);
                            cleared = true;
                        }
                        if (cleared) _remaining = High.Length;
                    }
                }
                if (_job != null)
                {
                    if (!_job.IsCompleted) return cleared;
                    Task<int> done = _job;
                    _job = null;
                    _storage = null;
                    if (done.IsFaulted)
                    {
                        Plugin.Log("Native snow survey stopped. " + done.Exception.GetBaseException().Message);
                        _failed = _sent == _generation;
                        return cleared;
                    }
                    if (_generation == _sent)
                    {
                        for (int i = 0; i < done.Result; i++)
                        {
                            byte id = Found[i];
                            if (Kinds[id] == 0)
                            {
                                var material = id == 255 ? null : MyDefinitionManager.Static.GetVoxelMaterialDefinition(id);
                                Kinds[id] = (sbyte)(IsSnow(material?.Id.SubtypeName) ? 1 : -1);
                            }
                            if (Cells[i] < 0)
                            {
                                Ridges.Verified(~Cells[i], Points[i], Kinds[id], ref into);
                                continue;
                            }
                            int x = Cells[i] % Side + _x - _cx, y = Cells[i] / Side + _y - _cy;
                            if ((uint)x >= Side || (uint)y >= Side) continue;
                            int n = x + y * Side;
                            if (High[n].W != 0f || Point(n, middle, ref into) != Points[i]) continue;
                            High[n].W = Kinds[id];
                            if (Kinds[id] > 0) { Snowy++; _remaining = High.Length; }
                        }
                        if (done.Result < _requested && Cells[done.Result] >= 0) _left = High.Length;
                    }
                }

                int count = 0;
                for (int k = 0; k < 4 * Side && _left > 0 && count < Batch; k++, _left--)
                {
                    int n = _next;
                    _next = (n + 1) % High.Length;
                    if (High[n].W != 0f || High[n].X < Unknown * 0.5f) continue;
                    float x = (n % Side - Side / 2 + 0.5f) * Cell, y = (n / Side - Side / 2 + 0.5f) * Cell;
                    float z = High[n].X - altitude;
                    if (x * x + y * y + z * z > reach * reach) continue;
                    Cells[count] = n;
                    Points[count++] = Point(n, middle, ref into);
                }
                if (Ridges.On)
                    count = Ridges.Append(Cells, Points, count, ref into);
                if (count > 0)
                {
                    _x = _cx; _y = _cy;
                    _sent = _generation;
                    _requested = count;
                    _storage = planet.Storage;
                    _job = Task.Run(Survey);
                }
                return cleared;
            }

            private static int Read()
            {
                IMyStorage storage = _storage;
                int count = _requested;
                _storage = null;
                if (storage == null || storage.Closed) return 0;
                if (_data == null)
                {
                    _data = new MyStorageData(Both);
                    _data.Resize(new Vector3I(3));
                }
                using (StoragePin pin = storage.Pin())
                {
                    if (!pin.Valid || storage.Closed) return 0;
                    long stop = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
                    for (int i = 0; i < count; i++)
                    {
                        if (i > 0 && Stopwatch.GetTimestamp() >= stop) return i;
                        Vector3I p = Points[i];
                        Found[i] = 255;
                        Vector3I end = storage.Size - p;
                        if (p.X < 1 || p.Y < 1 || p.Z < 1 || end.X <= 1 || end.Y <= 1 || end.Z <= 1) continue;
                        storage.ReadRange(_data, Both, 0, p - 1, p + 1);
                        Vector3I up = p - storage.Size / 2;
                        int x = Math.Abs(up.X), y = Math.Abs(up.Y), z = Math.Abs(up.Z);
                        int step = x >= y && x >= z ? Math.Sign(up.X) : y >= z ? 3 * Math.Sign(up.Y) : 9 * Math.Sign(up.Z);
                        Found[i] = Surface(_data[MyStorageDataTypeEnum.Content], _data[MyStorageDataTypeEnum.Material], step);
                    }
                }
                return count;
            }
        }

        // Accept an actual solid/air boundary at the surveyed height. Reject a
        // dug-out patch, buried layer, or mixed material edge conservatively.
        internal static byte Surface(byte[] content, byte[] material, int step)
        {
            // 3x3x3 at LOD zero. A snowy lip beside a hole is not a source
            // at its centre. Require a solid to air crossing along local up.
            if (content[13 - step] < 128 || content[13 + step] >= 128) return 255;
            byte id = material[content[13] >= 128 ? 13 : 13 - step];
            for (int i = 0; i < 27; i++)
                if (content[i] >= 128 && material[i] != id) return 255;
            return id;
        }

        internal static bool IsSnow(string name) => name == "Snow" || name == "AlienSnow";
    }
}
