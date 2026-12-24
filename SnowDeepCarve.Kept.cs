using System;
using System.Collections.Generic;
using System.Globalization;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    // CARVING. Trails outside the map: tiles of 32 by 32 cells of 8 cm, read back some frames late, two bytes a cell, kept by their place in the world, 32 MB at the most, and laid again when they come near.
    // A trail that has been left alone for two seconds is kept too, though it is still on the card: so nothing is lost when the maps are let go of.
    internal static partial class SnowDeepCarve
    {
        private const int KeptMost = 16384, ShotTiles = 32, LayEach = 64, QuietEach = 16;

        /// <summary>The axes that a tile was cut by.</summary>
        internal sealed class Axes
        {
            public Vector3D Origin;
            public Vector3 East, North, Up;
            public long Planet;
            public int Laid;
        }

        internal struct KeptTile
        {
            public ushort[] Cells;          // x: ten bits to 3 m, all of them set: nothing there; y: six bits, its square root to 1 m
            public Axes By;
            public Vector2I At;             // by those
            public float High;
            public double Filled;
            public Vector3 Middle;          // in the frame of measure there is now
            public int In;                  // the slices it is laid into, a bit each
            public bool Shared;             // a save being written has its cells too: they are not to be used again
        }

        private sealed class Shot
        {
            public Texture2D Back;
            public long Number;
            public int Many;
            public bool Open;               // still being filled, in this frame
            public Axes By;
            public readonly Tile[] Of = new Tile[ShotTiles];
        }

        private static KeptTile[] KeptAll = new KeptTile[256];     // the oldest first (in one piece: all are gone through whenever the camera has gone on)
        private static int _keptMany;
        private static readonly Stack<ushort[]> Loose = new Stack<ushort[]>();
        private static readonly Shot[] Taken = { new Shot(), new Shot(), new Shot(), new Shot(), new Shot(), new Shot() };
        private static Axes _axes;
        private static bool _keptWait;              // some that are near are not laid yet
        private static int _lost, _laidAgain;
        private static double _quietNext;
        private static Buffer _keptCells, _keptTiles;
        private static ShaderResourceView _keptCellsFrom, _keptTilesFrom;
        internal static int KeptMany => _keptMany;
        internal static int LaidAgain => _laidAgain;
        private static string KeptStatus => _keptMany.ToString(CultureInfo.InvariantCulture) + " kept (" + (_keptMany / 512.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB)" + (_lost > 0 ? ", " + _lost.ToString(CultureInfo.InvariantCulture) + " lost" : "");

        private static void Add(in KeptTile one)
        {
            if (_keptMany == KeptAll.Length)
                Array.Resize(ref KeptAll, 2 * _keptMany);
            KeptAll[_keptMany++] = one;
        }

        private static void LetGoOf(in KeptTile one)
        {
            if (!one.Shared)
                Loose.Push(one.Cells);
        }

        private static Axes AxesOf(SnowFrame frame)
        {
            if (_axes == null || _axes.Laid != frame.Laid)
                _axes = new Axes { Origin = frame.Origin, East = frame.East, North = frame.North, Up = frame.Up, Planet = frame.Planet, Laid = frame.Laid };
            return _axes;
        }

        private static float TileWide => Cell(1) * TileCells;

        // ---- off the card --------------------------------------------------------------------------------------------

        // One tile of the 8 cm slice into this frame's picture to be read. (Before anything else is written to its place.)
        private static void Keep(DeviceContext context, SnowFrame frame, ref Tile one)
        {
            Shot into = null;
            foreach (Shot shot in Taken)
                if (shot.Open && shot.Many < ShotTiles)
                    into = shot;
            if (into == null)
                foreach (Shot shot in Taken)
                    if (!shot.Open && shot.Many == 0)
                    {
                        into = shot;
                        into.Open = true;
                        into.Number = frame.Number;
                        into.By = AxesOf(_by);
                        break;
                    }

            if (into == null)
            {
                if (!InWindow(1, one.At))
                    _lost++;
                return;
            }

            if (into.Back == null)
                into.Back = GpuMemory.Made(new Texture2D(context.Device, new Texture2DDescription
                {
                    Width = 8 * TileCells, Height = ShotTiles / 8 * TileCells, ArraySize = 1, MipLevels = 1, Format = Format.R16G16_Typeless, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read,
                }), "SnowDeepCarve.back");
            int x = (one.At.X & (Tiles - 1)) * TileCells, y = (one.At.Y & (Tiles - 1)) * TileCells;
            context.CopySubresourceRegion(_map, 1, new ResourceRegion(x, y, 0, x + TileCells, y + TileCells, 1), into.Back, 0, into.Many % 8 * TileCells, into.Many / 8 * TileCells);
            one.Changed = false;
            into.Of[into.Many] = one;
            into.Of[into.Many++].When = _clock;
        }

        // Those that nobody has gone through for two seconds, some each time.
        private static void KeepQuiet(DeviceContext context, SnowFrame frame)
        {
            if (_clock >= _quietNext)
            {
                _quietNext = _clock + 0.2;
                int many = 0;
                for (int n = 0; n < Tiles * Tiles && many < QuietEach; n++)
                {
                    ref Tile one = ref Held[1][n];
                    if (!one.Has || !one.Changed || _clock - one.When < 2.0)
                        continue;
                    Keep(context, frame, ref one);
                    many++;
                }
            }

            foreach (Shot shot in Taken)
                shot.Open = false;
        }

        private static readonly HashSet<long> Replaced = new HashSet<long>();
        private static long Name(Vector2I at) => (long)at.X << 32 ^ (uint)at.Y;

        private static unsafe void ReadBack(DeviceContext context, SnowFrame frame)
        {
            ReadWent(context, frame);
            foreach (Shot shot in Taken)
            {
                if (shot.Many == 0 || shot.Open || frame.Number < shot.Number + 3)
                    continue;
                SharpDX.DataBox box = context.MapSubresource(shot.Back, 0, MapMode.Read, MapFlags.DoNotWait);
                if (box.DataPointer == IntPtr.Zero)
                    continue;
                bool here = _by != null && shot.By.Laid == _by.Laid;
                Replaced.Clear();
                Vector2I low = new Vector2I(int.MaxValue), high = new Vector2I(int.MinValue);
                int first = _keptMany;
                for (int n = 0; n < shot.Many; n++)
                {
                    Tile one = shot.Of[n];
                    ushort[] cells = Loose.Count > 0 ? Loose.Pop() : new ushort[TileCells * TileCells];
                    bool some = false;
                    for (int y = 0; y < TileCells; y++)
                    {
                        uint* row = (uint*)(box.DataPointer + (n / 8 * TileCells + y) * box.RowPitch) + n % 8 * TileCells;
                        for (int x = 0; x < TileCells; x++)
                        {
                            int packed = PackedLeft[row[x] & 0xFFFF] | PackedHeap[row[x] >> 16];
                            some |= packed != 1023;
                            cells[y * TileCells + x] = (ushort)packed;
                        }
                    }

                    if (here)
                    {
                        Replaced.Add(Name(one.At));
                        low = Vector2I.Min(low, one.At);
                        high = Vector2I.Max(high, one.At);
                    }

                    if (!some)
                    {
                        Loose.Push(cells);
                        // (Nothing in it: then it need not be thought of any more.)
                        if (here && HasAt(1, one.At) && !Slot(1, one.At).Changed && Slot(1, one.At).When <= one.When)
                            Slot(1, one.At).Has = false;
                        continue;
                    }

                    var middle = new Vector3((one.At.X + 0.5f) * TileWide, (one.At.Y + 0.5f) * TileWide, one.High);
                    var kept = new KeptTile { Cells = cells, By = shot.By, At = one.At, High = one.High, Filled = one.Filled, Middle = middle };
                    if (_by != null && !here)
                        kept.Middle = _by.In(Out(shot.By, middle));
                    // (It lies in every slice whose window has it: it was cut out of there.)
                    for (int k = 1; k < Slices; k++)
                        if (InWindow(k, TileOf(k, kept.Middle)))
                            kept.In |= 1 << k;
                    Add(kept);
                }

                context.UnmapSubresource(shot.Back, 0);
                shot.Many = 0;
                // What was kept of the same places before is out of date. (One cut by other axes lies over several: those beside it have to be kept by the new ones as well then.)
                int to = 0;
                for (int n = 0; n < _keptMany; n++)
                {
                    ref KeptTile one = ref KeptAll[n];
                    Vector2I at = n < first && one.Middle.X >= low.X * TileWide && one.Middle.X <= (high.X + 1) * TileWide ? TileOf(1, one.Middle) : low - 1;
                    if (n < first && Replaced.Contains(Name(at)))
                    {
                        if (one.By.Laid != shot.By.Laid)
                            for (int k = 0; k < 9; k++)
                            {
                                var by = new Vector2I(at.X + k % 3 - 1, at.Y + k / 3 - 1);
                                if (HasAt(1, by) && !Replaced.Contains(Name(by)))
                                    Slot(1, by).Changed = true;
                            }

                        LetGoOf(one);
                        continue;
                    }

                    if (to != n)
                        KeptAll[to] = one;
                    to++;
                }

                Array.Clear(KeptAll, to, _keptMany - to);
                _keptMany = to;
                int over = _keptMany - KeptMost;
                if (over > 0)
                {
                    for (int n = 0; n < over; n++)
                        LetGoOf(KeptAll[n]);
                    Array.Copy(KeptAll, over, KeptAll, 0, KeptMost);
                    Array.Clear(KeptAll, KeptMost, over);
                    _keptMany = KeptMost;
                }
            }
        }

        // (Every half there is, as it is kept: a table, or packing a picture would take half a millisecond.)
        private static ushort[] PackedLeft, PackedHeap;
        private static void MakePacked()
        {
            if (PackedHeap != null)
                return;
            var left = new ushort[65536];
            var heap = new ushort[65536];
            for (int v = 0; v < 65536; v++)
            {
                float is_ = Half((uint)v);
                left[v] = (ushort)(is_ > 3f ? 1023 : MathHelper.Clamp((int)(is_ * (1022f / 3f) + 0.5f), 0, 1022));
                heap[v] = (ushort)(MathHelper.Clamp((int)(Math.Sqrt(is_) * 63.0 + 0.5), 0, 63) << 10);
            }

            PackedLeft = left;
            PackedHeap = heap;
        }

        // (A half; what is less than nothing or no number counts as nothing.)
        private static float Half(uint v)
        {
            uint power = v >> 10 & 31u, rest = v & 1023u;
            return v >= 0x7C00u ? 0f : power == 0u ? rest * 5.9604645e-8f : (1024u + rest) * 5.9604645e-8f * (1u << (int)(power - 1u));
        }

        private static Vector2I TileOf(int k, Vector3 at) => new Vector2I((int)Math.Floor(at.X / (Cell(k) * TileCells)), (int)Math.Floor(at.Y / (Cell(k) * TileCells)));
        private static Vector3D Out(Axes by, Vector3 at) => by.Origin + (Vector3D)(by.East * at.X + by.North * at.Y + by.Up * at.Z);

        // ---- and on again --------------------------------------------------------------------------------------------

        private static void KeptAnew(SnowFrame frame, bool none)
        {
            for (int n = 0; n < _keptMany; n++)
            {
                ref KeptTile one = ref KeptAll[n];
                one.Middle = frame.In(Out(one.By, new Vector3((one.At.X + 0.5f) * TileWide, (one.At.Y + 0.5f) * TileWide, one.High)));
                if (none)
                    one.In = 0;
            }

            _keptWait = true;
        }

        // Whether something is kept that lies in this tile of the 8 cm slice.
        private static bool KeptComes(Vector2I tile) => _keptWait || KeptNear.Contains(Name(tile));
        private static readonly HashSet<long> KeptNear = new HashSet<long>();

        private struct ToLay { public Vector4 Across, Along, How; }
        private static readonly ToLay[] Lays = new ToLay[LayEach];
        private static readonly uint[] LayCells = new uint[LayEach * 512];

        private static unsafe void LayKept(DeviceContext context, SnowFrame frame)
        {
            _keptWait = false;
            KeptNear.Clear();
            int many = 0, work = 0;
            float reach = Cell(3) * TileCells * (Tiles / 2 + 1);
            for (int n = 0; n < _keptMany; n++)
            {
                ref KeptTile one = ref KeptAll[n];
                // (Most lie far from here.)
                if (one.In == 0 && (Math.Abs(one.Middle.X - frame.Eye.X) > reach || Math.Abs(one.Middle.Y - frame.Eye.Y) > reach))
                    continue;
                int now = 0;
                for (int k = 1; k < Slices; k++)
                    if (one.By.Planet == frame.Planet && Math.Abs(one.Middle.Z) < 2000f && InWindow(k, TileOf(k, one.Middle)))
                        now |= 1 << k;
                int comes = now & ~one.In;
                one.In &= now;
                if (comes == 0)
                    continue;
                if (many >= LayEach)
                {
                    _keptWait = true;
                    continue;
                }

                one.In |= comes;
                Axes by = one.By;
                // From this frame's metres to the tile's own cells.
                Vector3 east = frame.WayIn(by.East), north = frame.WayIn(by.North), origin = frame.In(by.Origin);
                float t = Cell(1);
                Lays[many] = new ToLay
                {
                    Across = new Vector4(east / t, -Vector3.Dot(origin, east) / t - one.At.X * TileCells), Along = new Vector4(north / t, -Vector3.Dot(origin, north) / t - one.At.Y * TileCells),
                    How = new Vector4((float)(Filled - one.Filled), one.Middle.Z, 0f, 0f),
                };
                fixed (ushort* from = one.Cells)
                fixed (uint* to = &LayCells[many * 512])
                    System.Buffer.MemoryCopy(from, to, 2048, 2048);
                float half = 0.5f * TileWide * (Math.Abs(east.X) + Math.Abs(east.Y)) + 0.1f;
                for (int k = 1; k < Slices; k++)
                {
                    if ((comes & 1 << k) == 0)
                        continue;
                    float cell = Cell(k);
                    bool finest = false;
                    int x0 = (int)Math.Floor((one.Middle.X - half) / cell), y0 = (int)Math.Floor((one.Middle.Y - half) / cell), x1 = (int)Math.Floor((one.Middle.X + half) / cell), y1 = (int)Math.Floor((one.Middle.Y + half) / cell);
                    for (int y = y0; y <= y1; y += 8)
                        for (int x = x0; x <= x1; x += 8)
                            ToWork[work++] = new Vector4I(x, y, many, k);
                    for (int y = y0 >> 5; y <= y1 >> 5; y++)
                        for (int x = x0 >> 5; x <= x1 >> 5; x++)
                        {
                            var at = new Vector2I(x, y);
                            if (!InWindow(k, at))
                                continue;
                            ref Tile tile = ref Slot(k, at);
                            if (!tile.Has)
                                tile = new Tile { Has = true, At = at, High = one.Middle.Z, Filled = Filled, When = _clock };
                            if (k > 1)
                                continue;
                            KeptNear.Add(Name(at));
                            // (Where the finest slice lies already it is given them too: after a load, and when more came at once than are laid in a frame.)
                            for (int c = 0; c < 4; c++)
                            {
                                var under = new Vector2I(2 * x + (c & 1), 2 * y + (c >> 1));
                                if (!InWindow(0, under))
                                    continue;
                                ToFiner[0].Add(new Vector4I(under.X, under.Y, 0, 0));
                                finest = true;
                            }
                        }

                    SnowDeep.Touched(new Vector2(one.Middle.X - half, one.Middle.Y - half), new Vector2(one.Middle.X + half, one.Middle.Y + half), finest ? 0 : 3 + k, 3 + k);
                }

                many++;
                _laidAgain++;
            }

            if (many == 0)
                return;
            Ready(context, frame);
            context.UpdateSubresource(LayCells, _keptCells, 0, 0, 0, new ResourceRegion(0, 0, 0, many * 2048, 1, 1));
            context.UpdateSubresource(Lays, _keptTiles, 0, 0, 0, new ResourceRegion(0, 0, 0, many * 48, 1, 1));
            context.UpdateSubresource(ToWork, _work, 0, 0, 0, new ResourceRegion(0, 0, 0, work * 16, 1, 1));
            context.ComputeShader.SetShaderResource(14, _keptCellsFrom);
            context.ComputeShader.SetShaderResource(15, _keptTilesFrom);
            Run(context, _kept, 0, work, 0, 0);
        }

        /// <summary>For the check: as many as may be kept, some kilometres of trails far off.</summary>
        internal static void KeepMany(SnowFrame frame)
        {
            var cells = new ushort[TileCells * TileCells];
            for (int n = _keptMany; n < KeptMost; n++)
            {
                var at = new Vector2I(200 + n % 128, 200 + n / 128);
                Add(new KeptTile { Cells = (ushort[])cells.Clone(), By = AxesOf(frame), At = at, Middle = new Vector3((at.X + 0.5f) * TileWide, (at.Y + 0.5f) * TileWide, 0f) });
            }
        }

        private static void MakeKept(Device device)
        {
            MakePacked();
            _keptCells = GpuMemory.Made(new Buffer(device, new BufferDescription(LayEach * 2048, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4)), "SnowDeepCarve.keptCells");
            _keptTiles = GpuMemory.Made(new Buffer(device, new BufferDescription(LayEach * 48, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 48)), "SnowDeepCarve.keptTiles");
            _keptCellsFrom = new ShaderResourceView(device, _keptCells);
            _keptTilesFrom = new ShaderResourceView(device, _keptTiles);
        }

        private static void ReleaseKept()
        {
            foreach (IDisposable one in new IDisposable[] { _keptCellsFrom, _keptTilesFrom, _keptCells, _keptTiles })
                one?.Dispose();
            _keptCellsFrom = _keptTilesFrom = null;
            _keptCells = _keptTiles = null;
            foreach (Shot shot in Taken)
            {
                shot.Back?.Dispose();
                shot.Back = null;
                shot.Many = 0;
                shot.Open = false;
            }

            for (int n = 0; n < _keptMany; n++)
                KeptAll[n].In = 0;
            _axes = null;
            _keptWait = _keptMany > 0;
        }

        private static void ResetKept()
        {
            KeptAll = new KeptTile[256];
            _keptMany = 0;
            Loose.Clear();
            KeptNear.Clear();
            _keptWait = false;
            _lost = _laidAgain = 0;
        }
    }
}
