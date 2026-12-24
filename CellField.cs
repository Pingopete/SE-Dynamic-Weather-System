using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>One dome of cloud as the graphics card gets it: where it is and how big at the beginning of an interval, and how fast both change. 80 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Dome
    {
        public Vector3 At; public float Radius;             // direction from the planet's middle; metres
        public Vector3 Moves; public float RadiusGrows;     // change of At a second (planet's time); metres a second
        public Vector3 Leans; public float Height;          // metres sideways for each metre up; metres over the cloud base
        public float HeightGrows, Ball, Waist, Turn;        // metres a second; 1 a ball of cloud that stands on others (its Height is that of its top), 0 a column with a round top that stands on the cloud base; how much a column is pinched in and out up its side; a number of its own
        public float Vigour, Ragged, Rain, Reach;           // 0 to 1 each; Reach: how far outside it a ball still counts, metres (0: as far as the map keeps). Of a column, which is counted as far as the map keeps, how fast its rain changes, a second (CloudInterval.Join)
    }

    /// <summary>One swell of the even sheet, or one anvil, as the graphics card gets it. 96 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Swell
    {
        public Vector3 At; public float Radius;
        public Vector3 Moves; public float RadiusGrows;
        public Vector3 Along; public float Core;           // of an anvil: the way the wind up there blows it, from the tower, one long; half the tower's own width, metres
        public float More, MoreGrows, Top, Stretch;         // a swell (Stretch 1): how much thicker (1) or thinner (-1) the sheet is; an anvil: how much there is of it. Top: an anvil's, metres over the low ground; under a cell that rains (Stretch 0): how much lower the cloud base hangs there, metres. Stretch: an anvil: so many times as long along the shear as across
        public float TopGrows, CoreGrows, Old, OldGrows;    // an anvil (0 for the rest): metres a second its top rises; metres a second the tower under it widens; 0 to 1 how far it has gone thin and ragged, and how fast that changes
        public Vector3 AlongGrows; public float StretchGrows;   // change per weather second, zero for ordinary swells
    }

    /// <summary>One cell of rising air at one moment: what rain, lightning, sound, gusts and the ground go by.</summary>
    internal struct Cell
    {
        public int Patch; public int Kind; public long Round;
        public uint Draw;
        public Vector3 Way;             // where it is: a direction from the planet's middle
        public double Born, Ends;       // the weather's clock when it began and when its time is up
        public float Age;               // 0 born, 1 gone
        public float Strength;          // 1 = just reaches the lid (with its age in it)
        public float Radius, Height;    // metres; the height is over the cloud base
        public float Spread, Body;      // metres: how wide and how high its part of the sheet is, where cloud has run together into one (only medium cells carry it)
        public float Filled;            // 0 a heap of its own, 1 part of a closed sheet
        public float Even;              // -1 to 1: how much thicker or thinner than the rest the sheet is here
        public float Vigour, Ragged;
        public float Rain, Charge;      // 0 to 1: how hard a shower comes out of its middle; how much lightning it makes
        public float Anvil;             // 0 to 1: how much of it has spread out under the top of the weather (OwnAnvil.Amount)
        public AnvilShape OwnAnvil;     // large ones: the anvil of this cell, and the one that the patch's last cell left behind and that outlives it a while (CellRule.Anvil.cs)
        public AnvilShape LeftAnvil;
        public float Rim;               // metres to the nearest rim between two large patches
        public float Power;             // organisers: square metres added to its distance squared while it comes and goes
        public float Pool, PoolRadius;  // large ones: the cold air that comes down with its rain and runs out over the ground round it: how much, 0 to 1, and how far it has got, metres
        public Vector3 Lean;            // metres sideways for each metre up
        public Vector3 Drift;          // direction per weather second at a change of lifetime
        public float Base, Freeze;      // metres over the low ground: the cloud base here, and freezing
    }

    /// <summary>
    /// The conditions of one moment as the cells read them: the two steps that the moment lies between, mixed once for the
    /// whole planet, and what only the cells need worked out from them (which way rising air gets stronger; the wind as a
    /// way in the world). Made by the cells' worker for each moment it works out, and read by it alone.
    /// </summary>
    internal sealed unsafe partial class CellField
    {
        private const int W = Conditions.Wide, H = Conditions.Tall, Extra = 5, Each = Condition.Numbers + Extra;
        private const int RisingAt = 8;         // (Condition.Rising is its ninth number)
        private float[] _all;
        private int _stormScale;
        private float[] _mediumWind, _largeWind;
        public double Clock;
        public float LowGround, Depth;      // metres

        /// <summary>Takes the conditions of a view, for a moment of the weather's clock (the view's own as a rule; a little later where the weather stands still).</summary>
        public void Make(ConditionsView view, double clock)
        {
            if (_all == null)
                _all = new float[W * H * Each];
            Clock = clock;
            LowGround = view.LowGround;
            Depth = view.Depth;
            Condition[] old = view.Old.Cells, next = view.New.Cells;
            float share = ReferenceEquals(view.Old, view.New) ? 0f : view.Share, keep = 1f - share, radius = view.LowGround;
            Parallel.For(0, H, y =>
            {
                fixed (Condition* a = &old[y * W], b = &next[y * W])
                fixed (float* into = &_all[y * W * Each])
                {
                    for (int x = 0; x < W; x++)
                    {
                        float* p = (float*)(a + x), q = (float*)(b + x), r = into + x * Each;
                        for (int n = 0; n < Condition.Numbers; n++)
                            r[n] = p[n] * keep + q[n] * share;
                    }
                }
            });

            // Rising air attracts a whole storm. A one-texel derivative lets
            // sub-kilometre fluctuations move a multi-kilometre tower in seconds.
            // Keep the same four reads, separated on the scale of the weather.
            float north = (float)(Math.PI * radius / H);
            int span = Math.Max(1, Math.Min(H / 8, (int)Math.Round(0.75f * Depth / north)));
            SizeWinds(north, out int medium);

            // One worker owns a complete band. Reduce the rows while hot, in a
            // fixed order independent of the camera's reach and thread scheduling.
            Parallel.For(0, H / _stormScale, band =>
            {
                int first = band * _stormScale;
                for (int y = first; y < first + _stormScale; y++)
                    MakeRow(y, span, north);
                LargeWinds(_all, Each, medium, band);
            });
        }

        // The winds of a band averaged for the medium cells and for the large ones, off a wind that stands last in records of so many numbers.
        private void LargeWinds(float[] from, int stride, int medium, int band)
        {
            int first = band * _stormScale;
            if (medium > 1)
                AverageWind(from, W, stride, medium, first, _stormScale, _mediumWind);
            if (_stormScale > 1)
            {
                AverageWind(medium > 1 ? _mediumWind : from, W / medium, medium > 1 ? 3 : stride, 2, first / medium, 2, _largeWind);
                EvenStormRow(_largeWind, W / _stormScale, H / _stormScale, band);
            }
        }

        private void SizeWinds(float north, out int medium)
        {
            // Each time we reconstruct a trajectory, today's wind carries it all the way
            // from midlife. A local gust can thus get applied to half an hour of travel.
            // Advect larger cells with winds averaged over the weather depth. Keep
            // the point wind for small cells, local readings and the direction of rows.
            // The pitch is about one weather depth for large cells, half for medium.
            _stormScale = 1;
            while (_stormScale < H / 16 && 1.5f * _stormScale * north < Depth)
                _stormScale *= 2;
            medium = Math.Max(_stormScale / 2, 1);
            if (medium > 1)
                EnsureWind(ref _mediumWind, medium);
            if (_stormScale > 1)
                EnsureWind(ref _largeWind, _stormScale);
        }

        // A storm replays up to half a lifetime through this one wind field.
        // Where meridians converge, one narrow gust can steer the whole path.
        // The quadratic sampler already reaches 1.5 columns each way. Widen
        // that support to at least one north-south pitch on compressed rows.
        // As in Conditions.Even, give each polar row one wind all the way round.
        private static void EvenStormRow(float[] wind, int width, int height, int y)
        {
            double pitch = Math.Sin((y + 0.5) * Math.PI / height);
            float radius = (float)(1.0 / pitch - 1.5);
            if (radius <= 0f)
                return;

            // Each worker owns its band. Slide over the original world
            // components and give the outermost pair its fractional weight.
            bool pole = y == 0 || y == height - 1;
            int reach = (int)radius, mask = width - 1;
            float part = radius - reach;
            float* row = stackalloc float[width];
            for (int c = 0; c < 3; c++)
            {
                int first = y * width * 3 + c;
                double sum = 0.0;
                for (int n = pole ? 0 : -reach; n <= (pole ? width - 1 : reach); n++)
                    sum += wind[first + 3 * (n & mask)];
                for (int x = 0; x < width; x++)
                {
                    if (pole)
                        row[x] = (float)(sum / width);
                    else
                    {
                        double right = wind[first + 3 * ((x + reach + 1) & mask)];
                        double left = wind[first + 3 * ((x - reach - 1) & mask)];
                        row[x] = (float)((sum + part * (left + right)) / (2.0 * radius + 1.0));
                        sum += right - wind[first + 3 * ((x - reach) & mask)];
                    }
                }
                for (int x = 0; x < width; x++)
                    wind[first + 3 * x] = row[x];
            }
        }

        private void MakeRow(int y, int span, float north)
        {
            double lat = (0.5 - (y + 0.5) / H) * Math.PI;
            float east = (float)(2.0 * Math.PI * LowGround / W * Math.Max(Math.Cos(lat), 0.02));
            // Meridians converge at high latitudes. Measure the rising-air
            // gradient over roughly the same distance in both directions,
            // or tiny east-west changes can move a whole storm.
            int across = Math.Max(1, Math.Min(W / 8, (int)Math.Round(span * north / east)));
            int up = Math.Max(y - span, 0), down = Math.Min(y + span, H - 1);
            fixed (float* v = _all)
            {
                for (int x = 0; x < W; x++)
                {
                    float* r = v + (x + y * W) * Each;
                    // The cell is already sized as still air below this floor.
                    // Do not amplify its pull as the local rise falls further.
                    float here = Math.Max(r[RisingAt], CellRule.Still) + 0.3f;
                    Vector3 way = Conditions.Way(x, y), wind = Conditions.Along(way, r[Condition.FirstWind], r[Condition.FirstWind + 1]);
                    int left = (x + W - across) & (W - 1), right = (x + across) & (W - 1);
                    r[Condition.Numbers] = (v[(right + y * W) * Each + RisingAt] - v[(left + y * W) * Each + RisingAt]) / (2f * across * east) / here;
                    r[Condition.Numbers + 1] = (v[(x + up * W) * Each + RisingAt] - v[(x + down * W) * Each + RisingAt]) / (Math.Max(down - up, 1) * north) / here;
                    r[Condition.Numbers + 2] = wind.X;
                    r[Condition.Numbers + 3] = wind.Y;
                    r[Condition.Numbers + 4] = wind.Z;
                }
            }
        }

        private static void EnsureWind(ref float[] into, int by)
        {
            int length = W * H / (by * by) * 3;
            if (into == null || into.Length != length)
                into = new float[length];
        }

        // Each source record ends in a world-space wind vector. Local east and
        // north would point in different directions within a block near a pole.
        private static void AverageWind(float[] from, int width, int stride, int by, int first, int rows, float[] into)
        {
            float share = 1f / (by * by);
            fixed (float* data = from)
            {
                int n = first / by * (width / by) * 3;
                for (int y = first; y < first + rows; y += by)
                    for (int x = 0; x < width; x += by)
                    {
                        float a = 0f, b = 0f, c = 0f;
                        for (int j = 0; j < by; j++)
                        {
                            float* p = data + ((y + j) * width + x + 1) * stride - 3;
                            for (int i = 0; i < by; i++, p += stride)
                            {
                                a += p[0];
                                b += p[1];
                                c += p[2];
                            }
                        }
                        into[n++] = a * share;
                        into[n++] = b * share;
                        into[n++] = c * share;
                    }
            }
        }

        /// <summary>The conditions at a place, by the same curve as Conditions.At. `pullEast`, `pullNorth`: how fast rising air gets stronger that way, a metre, against how strong it is.</summary>
        public void At(Vector3 way, out Condition here, out float pullEast, out float pullNorth)
        {
            Conditions.Spot at = Conditions.Find(way);
            if (_storms)
            {
                here = SomeAt(ref at);
                pullEast = pullNorth = 0f;
                return;
            }

            float* sum = stackalloc float[Each];
            for (int n = 0; n < Each; n++)
                sum[n] = 0f;
            fixed (float* v = _all)
            {
                for (int j = 0; j < 3; j++)
                {
                    int row = j == 0 ? at.Y0 : j == 1 ? at.Y1 : at.Y2;
                    float down = j == 0 ? at.B0 : j == 1 ? at.B1 : at.B2, a = down * at.A0, b = down * at.A1, c = down * at.A2;
                    float* p = v + (row + at.X0) * Each, q = v + (row + at.X1) * Each, r = v + (row + at.X2) * Each;
                    for (int n = 0; n < Condition.Numbers + 2; n++)
                        sum[n] += p[n] * a + q[n] * b + r[n] * c;
                }
            }

            here = *(Condition*)sum;
            pullEast = sum[Condition.Numbers];
            pullNorth = sum[Condition.Numbers + 1];
        }

        /// <summary>The wind at cloud height at a place, as a way in the world, m/s.</summary>
        public Vector3 Wind(Vector3 way) => Transport(way, 0);

        public Vector3 Transport(Vector3 way, int kind)
        {
            int scale = kind == 2 ? _stormScale : kind == 1 ? _stormScale / 2 : 1;
            bool local = scale <= 1;
            Conditions.Spot at = local ? Conditions.Find(way) : Conditions.Find(way, W / scale, H / scale);
            int stride = local && !_storms ? Each : 3;
            float x = 0f, y = 0f, z = 0f;
            fixed (float* data = local ? _storms ? _airs : _all : kind == 1 ? _mediumWind : _largeWind)
            {
                float* v = data + stride - 3;
                for (int j = 0; j < 3; j++)
                {
                    int row = j == 0 ? at.Y0 : j == 1 ? at.Y1 : at.Y2;
                    float down = j == 0 ? at.B0 : j == 1 ? at.B1 : at.B2, a = down * at.A0, b = down * at.A1, c = down * at.A2;
                    float* p = v + (row + at.X0) * stride, q = v + (row + at.X1) * stride, r = v + (row + at.X2) * stride;
                    x += p[0] * a + q[0] * b + r[0] * c;
                    y += p[1] * a + q[1] * b + r[1] * c;
                    z += p[2] * a + q[2] * b + r[2] * c;
                }
            }

            return new Vector3(x, y, z);
        }
    }

    /// <summary>Finds what is near a place among many, quickly: places put into the boxes of a coarse grid.</summary>
    internal sealed class Boxes
    {
        private int[] _head = new int[4096], _next = new int[4096];
        private int _mask = 4095, _count;
        private float _per;

        public void Fill(Cell[] cells, int count, float radius, float box)
        {
            int size = 1024;
            while (size < count * 2)
                size *= 2;
            if (_head.Length != size)
                _head = new int[size];
            _mask = size - 1;
            _count = count;
            for (int n = 0; n < size; n++)
                _head[n] = -1;
            if (_next.Length < count)
                _next = new int[count + count / 2 + 64];
            _per = radius / box;
            for (int n = 0; n < count; n++)
            {
                Vector3 p = cells[n].Way * _per;
                int at = Hash((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));
                _next[n] = _head[at];
                _head[at] = n;
            }
        }

        // A new lifetime starts elsewhere, potentially many boxes away.
        // Give just those arrivals a second entry in the existing lookup.
        // The cell index is shared so the caller can deduplicate as usual.
        public void AddArrivals(Cell[] before, Cell[] after, int count)
        {
            for (int n = 0; n < count; n++)
            {
                if (before[n].Round == after[n].Round) continue;
                if (_next.Length < 2 * _count) Array.Resize(ref _next, 2 * _count);
                Vector3 p = after[n].Way * _per;
                int at = Hash((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));
                _next[n + _count] = _head[at];
                _head[at] = n + _count;
            }
        }

        private int Hash(int x, int y, int z)
        {
            return (int)(((uint)x * 73856093u) ^ ((uint)y * 19349663u) ^ ((uint)z * 83492791u)) & _mask;
        }

        /// <summary>The numbers of everything in the boxes round a place, out to one box's width from it at the least. Gives how many. (Two boxes can share a slot, so a number can come twice and things from further off can come too: the caller measures.)</summary>
        public int Near(Vector3 way, int[] into)
        {
            Vector3 p = way * _per;
            int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y), z = (int)Math.Floor(p.Z), got = 0;
            for (int k = -1; k <= 1; k++)
                for (int j = -1; j <= 1; j++)
                    for (int i = -1; i <= 1; i++)
                        for (int n = _head[Hash(x + i, y + j, z + k)]; n >= 0 && got < into.Length; n = _next[n])
                            into[got++] = n < _count ? n : n - _count;
            return got;
        }
    }

    /// <summary>All the cells there are within reach of a place at one moment. Two of them made about the same place have the same patches in the same order.</summary>
    internal sealed class CellSet
    {
        public double Clock;
        public Action<Cell[], int> Asks;        // only the storms' work on the air wants it: told where the large cells stand, before what they are like is worked out (CellRule.FindStorms)
        public Vector3 Foot;
        public readonly Cell[][] Cells;

        public CellSet() : this(false)
        {
        }

        /// <summary>`small`: made for the large cells alone. (Each grows as it has to.)</summary>
        public CellSet(bool small)
        {
            Cells = small ? new[] { new Cell[8], new Cell[8], new Cell[2048] } : new[] { new Cell[16384], new Cell[8192], new Cell[2048] };
        }

        public readonly int[] Count = new int[3];
        public readonly float[] Reach = new float[3];
        public readonly Boxes Large = new Boxes(), Medium = new Boxes(), Small = new Boxes();       // to find the ones of each size near a place by: boxes a spacing and a quarter wide, the medium ones' a spacing and a half (the body of a sheet reaches so far)

        public Boxes Of(int kind) => kind == 2 ? Large : kind == 1 ? Medium : Small;
    }
}
