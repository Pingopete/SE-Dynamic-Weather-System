using System;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The seed, clock and local air determine the cells of rising air and their target dimensions.
    /// Live intervals also carry the geometry of large storms forward (StormGrowth).
    /// </summary>
    internal sealed unsafe partial class CellRule
    {
        // The three sizes of patch: small, medium, large. Shares of the weather's depth, and seconds at the stock planet's depth.
        private static readonly float[] SpacingShare = { 0.16f, 0.45f, 1.1f }, LifeStock = { 900f, 1800f, 3600f };
        private static readonly float[] Middling = { 0.5f, 0.85f, 0.95f }, Uneven = { 0.95f, 0.6f, 0.6f };
        internal static readonly float[] Tallest = { 1.7f, 2.2f, 2.4f };     // how many times as high as half its widest a cell can get
        public const float StockDepth = 5700f;

        // The weakest rising air that cells are sized by. Where the air hardly rises at all there is cloud too, low flat heaps and sheets of them: with no rising air
        // to size them by they came out so small that half of the cloud asked for was not there (asked 0.43 of the sky, drawn 0.23).
        internal const float Still = 0.35f;

        public readonly float Radius, Depth;                // the low ground's radius and the weather's depth, metres
        public readonly float[] Spacing = new float[3], Life = new float[3];
        private readonly int[] _patches = new int[3];       // how many of each there are round the planet
        private readonly float[] _rides = new float[3];     // seconds: how far from the middle of its life a cell's way is reckoned at the most (Rides)
        private readonly uint _seed;
        private readonly float _rowApart;                   // metres between rows
        private readonly Vector3[] _frames, _across;        // where the wind is asked for the rows, and the way across it there
        private readonly Boxes _frameBoxes = new Boxes();

        private const double Golden = 0.6180339887498949;

        public CellRule(float radius, float depth, uint seed, float sizeBy = 1f, float lifeBy = 1f)
        {
            Radius = radius;
            Depth = depth;
            _seed = seed;
            for (int k = 0; k < 3; k++)
            {
                Spacing[k] = SpacingShare[k] * depth * sizeBy;
                Life[k] = LifeStock[k] * (float)Math.Sqrt(depth / StockDepth) * lifeBy;
                _rides[k] = AirRules.CellRides * LifeStock[k] * (float)Math.Sqrt(depth / StockDepth);
                _patches[k] = (int)Math.Min(4.0 * Math.PI * radius * (double)radius / ((double)Spacing[k] * Spacing[k]), 1.9e9);
            }

            _rowApart = 0.55f * depth * sizeBy;
            double frame = 10.0 * _rowApart;
            int frames = (int)MathHelper.Clamp((float)(4.0 * Math.PI * radius * (double)radius / (frame * frame)), 12f, 60000f);
            _frames = new Vector3[frames];
            _across = new Vector3[frames];
            var places = new Cell[frames];
            for (int n = 0; n < frames; n++)
                places[n].Way = _frames[n] = Lattice(n, frames);
            _frameBoxes.Fill(places, frames, radius, 15f * _rowApart);
        }

        /// <summary>How many times as hard as the weather has it rain and snow come out of a cell: the owner's "Rain and snow" (WeatherState.ModelRain).</summary>
        public float Rains { get; private set; } = 1f;

        /// <summary>How far the cloud of a full sky is broken up into lumps, steps and turrets on its floor: the owner's "Broken tops" (WeatherState.ModelBreaks). 0: flat lumps on one slab.</summary>
        public float Breaks { get; private set; } = 1f;

        /// <summary>The same rule, and so the same cells, with other rain, or broken up otherwise. It is a new one: what was made by this one goes on by this one.</summary>
        public CellRule Raining(float rains, float breaks)
        {
            var other = (CellRule)MemberwiseClone();
            other.Rains = rains;
            other.Breaks = breaks;
            return other;
        }

        public int Patches(int kind) => _patches[kind];

        // Place n of so many spread evenly over a sphere, with no poles and no seam: each is a golden turn further round than the last and a little lower.
        private static Vector3 Lattice(int n, int of)
        {
            double y = 1.0 - (2.0 * n + 1.0) / of, turn = n * Golden;
            turn -= Math.Floor(turn);
            double flat = Math.Sqrt(Math.Max(1.0 - y * y, 0.0)), lon = turn * 2.0 * Math.PI - Math.PI;
            return new Vector3((float)(flat * Math.Cos(lon)), (float)y, (float)(flat * Math.Sin(lon)));
        }

        private static uint Mix(uint h)
        {
            h ^= h >> 16;
            h *= 0x7feb352du;
            h ^= h >> 15;
            h *= 0x846ca68bu;
            return h ^ (h >> 16);
        }

        // Number n of the numbers that go with a draw, even from 0 up to 1.
        private static float Unit(uint draw, uint n)
        {
            return Mix(draw + n * 0x9E3779B9u) * (1f / 4294967296f);
        }

        // The same, bell shaped about 0, one wide, held within 2.2.
        private static float Bell(uint draw, uint n)
        {
            double one = 1.0 - Unit(draw, n), two = Unit(draw, n + 101u);
            return MathHelper.Clamp((float)(Math.Sqrt(-2.0 * Math.Log(Math.Max(one, 1e-12))) * Math.Cos(2.0 * Math.PI * two)), -2.2f, 2.2f);
        }

        // A number that a patch shares with the patches round it, bell shaped about 0 and about one wide: a smooth blend between the corners of a net one and a half times as wide as the next larger size of patch, and of a finer
        // one in it. It stays the same for the whole of a cell's life, and is another after a few lives.
        private float Shared(ref Cell cell)
        {
            // (The coarse part is the same one for small patches and for medium ones: small heaps stand round the larger.)
            Vector3 way = Lattice(cell.Patch, _patches[cell.Kind]) * Radius;
            double when = cell.Born / (3.0 * Life[1]);
            return (0.75f * Blend(way / (1.5f * Spacing[2]), when, 11u) + 0.66f * Blend(way / (1.5f * Spacing[1]), when * 2.0, 12u)) * 6.2f;
        }

        // The blend of even draws from -0.5 to 0.5 at the sixteen corners round a place and a time.
        private float Blend(Vector3 at, double when, uint net)
        {
            double x0 = Math.Floor(at.X), y0 = Math.Floor(at.Y), z0 = Math.Floor(at.Z), w0 = Math.Floor(when);
            float x = Ease(0f, 1f, (float)(at.X - x0)), y = Ease(0f, 1f, (float)(at.Y - y0)), z = Ease(0f, 1f, (float)(at.Z - z0)), w = Ease(0f, 1f, (float)(when - w0)), sum = 0f;
            uint first = Mix(_seed ^ (net * 0x9E3779B9u));
            for (int n = 0; n < 16; n++)
            {
                uint corner = Mix(Mix(Mix(first + (uint)((int)x0 + (n & 1)) * 0x8DA6B343u) + (uint)((int)y0 + ((n >> 1) & 1)) * 0xD8163841u) + (uint)((int)z0 + ((n >> 2) & 1)) * 0xCB1AB31Fu + (uint)(int)((long)w0 + (n >> 3)) * 0x165667B1u);
                sum += (Unit(corner, 1u) - 0.5f) * ((n & 1) != 0 ? x : 1f - x) * ((n & 2) != 0 ? y : 1f - y) * ((n & 4) != 0 ? z : 1f - z) * ((n & 8) != 0 ? w : 1f - w);
            }

            return sum;
        }

        private static float Sat(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        internal static float Ease(float from, float to, float v)
        {
            float t = Sat((v - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        private static float Mixed(float a, float b, float t) => a + (b - a) * t;

        // How high over the base a cell of a strength gets: up to the lid at strength 1, and through it by what is left over and by how unstable the air above is.
        private static float Climb(float strength, float lid, float room, float unstable)
        {
            float over = Math.Max(strength - 1f, 0f);
            float below = strength < 1f ? (1f - (float)Math.Exp(-1.3f * strength)) / 0.7275f : 1f + 0.08f * (1f - (float)Math.Exp(-2f * over));
            return lid * below + Math.Max(room - lid, 0f) * (1f - (float)Math.Exp(-1.6f * over * unstable));
        }

        // A height held under a limit, smoothly.
        private static float Held(float height, float most)
        {
            float part = height / most;
            part *= part;
            return height / (float)Math.Sqrt(Math.Sqrt(1f + part * part));
        }

        // Half a cell's natural width for its height: low heaps are wider than they are high, towers higher than they are wide.
        private float Wide(float height)
        {
            return 0.5f * height * Mixed(1.9f, 0.75f, Sat(height / (0.7f * Depth)));
        }

        // How many times as high as half its width a cell may stand, by how high its own air has climbed (a share of the weather depth): a low heap 0.8 times as high as it is wide, a full tower 1.5 times. By its own
        // climb no cell comes near it (Wide). But a small heap in or beside a deep sheet is raised to the sheet's height, and one that is only half there keeps its height and loses its width: thin pillars were left
        // of both, 1,000 m high and 200 m wide, wherever the sheet round them had gone, most of all about high ground in the north and south, where the lid stands highest.
        internal static float Slimmest(float climb) => Mixed(1.6f, 3f, Ease(0.3f, 0.7f, climb));

        // How a cell grows and goes: its height, its width, and how much it counts in a sheet, by its age.
        // (It widens first and then climbs; when no more air comes up it sinks together faster than it narrows, so that it ends flat and not as a spike.)
        private static float GrowsTo(float age) => Ease(-0.05f, 0.42f, age) * (1f - 0.8f * Ease(0.62f, 1f, age));
        private static float WidensTo(float age) => (float)Math.Sqrt(Ease(0f, 0.3f, age)) * (1f - Ease(0.78f, 1f, age));
        // (The same two for a tower with an anvil. It too sinks before it narrows: the other way round it was a chimney for some minutes, with its anvil lying beside its top.)
        private static float StandsTo(float age) => Ease(-0.05f, 0.42f, age) * (1f - 0.8f * Ease(0.86f, 1f, age));
        private static float StaysWide(float age) => (float)Math.Sqrt(Ease(0f, 0.3f, age)) * (1f - Ease(0.9f, 1f, age));
        private static float Ends(float age) => Ease(0f, 0.14f, age) * (1f - Ease(0.86f, 1f, age));

        /// <summary>How far the air is such that what has got through the lid goes on rising by itself, 0 to 1: without it there is no lightning, however hard a cell was thrown up. (CellOdds goes by the same.)</summary>
        internal static float GoesOn(float unstable) => Sat((unstable - 0.1f) / 0.2f);

        /// <summary>
        /// How high a cell's own air must have climbed over its base before rain falls out of it, as a share of the weather depth, by how dry the air round the cloud is (Condition.Dry).
        /// In moist air the drops grow fast enough in a heap of a sixth of the depth: the short, sharp shower out of a fair-sized heap. In dry air they need twice that, and much of what does form
        /// is eaten on its way out. Its rain then comes to full over RainsOver more. The one rule for it: the cells (Shape), the count (CellOdds in WeatherKinds.cs) and the model's own share of showers (AirModel.Step.cs, AirModel.Wide.cs) all ask here.
        /// </summary>
        internal static float RainsFrom(float dry) => Mixed(0.15f, 0.30f, Sat((dry - 0.35f) * 4f));

        /// <summary>Over how much more height (a share of the weather depth) a cell's rain comes from nothing to full.</summary>
        internal const float RainsOver = 0.34f;

        /// <summary>How high the even sheet stands over the base where the sky is full: a floor for what stands on it (AirModel.Broken says how deep). (PSFloor in CloudMaps.hlsl has the same.)</summary>
        public static float SheetTop(ref Condition at, float depth) => Math.Max(at.Deck, 0.017f * depth);

        /// <summary>How high the cloud of a full sky stands over its base, towers and all: ordinary heaps get as high as the lid. What falls forms all the way down from there. (RainSetsOut in CloudRain.hlsl has the same.)</summary>
        public static float BodyTop(ref Condition at, float depth) => Math.Max(SheetTop(ref at, depth), 0.86f * (at.Lid - at.Base));

        // Where the air that is at a place now will be so many seconds later (or was, if it is under nought), by the wind as it stands.
        private Vector3 Carried(CellField air, Vector3 way, float seconds, int kind)
        {
            int steps = kind == 0 ? 2 : 3;
            float dt = seconds / steps / Radius;
            for (int n = 0; n < steps; n++)
            {
                Vector3 half = Vector3.Normalize(way + air.Transport(way, kind) * (0.5f * dt));
                way = Vector3.Normalize(way + air.Transport(half, kind) * dt);
            }

            return way;
        }

        internal static readonly int Threads = MathHelper.Clamp(Environment.ProcessorCount / 4, 1, 4);
        [ThreadStatic] private static int[] _near;

        /// <summary>Every cell within reach of a place at the moment of `air`. `reach`: metres along the ground, for each size of patch.</summary>
        public void Find(CellField air, Vector3 foot, float[] reach, CellSet into)
            => FindForInterval(air, foot, reach, into, null, null);

        /// <summary>
        /// The large cells of the whole planet for what they do to the air under them (AirModel.StormsTook) and nothing else: no anvils, which only hang in the sky; and one that has neither rain nor cold air under it yet
        /// (its first three tenths) is left as Put has it, since of such a one its neighbours ask only where it is.
        /// </summary>
        public void FindStorms(CellField air, CellSet into, float[] reach)
        {
            FindForInterval(air, Vector3.Up, reach, into, null, null);
        }

        // The age at which a large cell first has rain (Shape: Rain from 0.3 on, Pool from 0.32).
        internal const float RainsAt = 0.3f;

        internal void FindForInterval(CellField air, Vector3 foot, float[] reach, CellSet into, CloudInterval previous, CellSet start, bool loose = false)
        {
            double clock = air.Clock;
            into.Clock = clock;
            into.Foot = foot;
            for (int n = 0; n < _frames.Length; n++)
            {
                Vector3 across = Vector3.Cross(_frames[n], air.Wind(_frames[n]));
                float length = across.Length();
                _across[n] = length > 1e-3f ? across / length : Vector3.Zero;
            }

            for (int kind = 2; kind >= 0; kind--)
            {
                int count = Within(kind, foot, reach[kind], into), k = kind;
                Cell[] cells = into.Cells[kind];
                Parallel.For(0, Threads, part =>
                {
                    for (int n = (int)((long)count * part / Threads); n < (int)((long)count * (part + 1) / Threads); n++)
                        Put(air, clock, ref cells[n]);
                });
                StormGrowth.Rides(this, air, into, previous, start, kind);
                into.Of(kind).Fill(cells, count, Radius, Spacing[kind] * (kind == 1 ? 1.5f : 1.25f));
                into.Asks?.Invoke(cells, count);
                // (The large ones are done first: the rest ask how strong the large ones near them are.)
                Parallel.For(0, Threads, part =>
                {
                    // Boxes.Near fills the first entries and returns exactly how many to read.
                    int[] near = _near ?? (_near = new int[512]);
                    for (int n = (int)((long)count * part / Threads); n < (int)((long)count * (part + 1) / Threads); n++)
                    {
                        if (into.Asks != null && cells[n].Age <= RainsAt)
                            continue;
                        Shape(air, into, ref cells[n], k == 2, foot, near);
                        if (k == 2 && into.Asks == null)
                            Anvils(air, into, ref cells[n], near);
                    }
                });
                // Smaller cells and the sky queries must see the same large storms.
                if (kind == 2)
                    StormGrowth.Continue(this, into, previous, start, loose);
                else if (!loose)
                    StormGrowth.Keeps(this, into, previous, start, kind);
                if (into.Asks != null)
                    return;         // (the storms' work wants the large ones alone)
            }
        }

        // Which patches of a size there are within reach: the same ones, in the same order, for the same place and reach.
        private int Within(int kind, Vector3 foot, float reach, CellSet into)
        {
            into.Count[kind] = 0;
            into.Reach[kind] = reach;
            int of = _patches[kind], count = 0;
            double lat = Math.Asin(MathHelper.Clamp(foot.Y, -1f, 1f)), a = reach / Radius;
            double top = lat + a >= Math.PI / 2 ? 1.0 : Math.Sin(lat + a), bottom = lat - a <= -Math.PI / 2 ? -1.0 : Math.Sin(lat - a);
            int first = Math.Max((int)Math.Floor((1.0 - top) * 0.5 * of - 0.5), 0), last = Math.Min((int)Math.Ceiling((1.0 - bottom) * 0.5 * of - 0.5), of - 1);
            float near = (float)Math.Cos(Math.Min(reach / Radius, Math.PI));
            double footLon = Math.Atan2(foot.Z, foot.X) / (2.0 * Math.PI) + 0.5;
            // (How far round from the place a patch can be, in turns, for sixty-four slices of the band: most are passed over by this alone.)
            const int slices = 64;
            for (int slice = 0; slice < slices; slice++)
            {
                int from = first + (int)((last - first + 1L) * slice / slices), to = first + (int)((last - first + 1L) * (slice + 1) / slices) - 1;
                if (from > to)
                    continue;
                double halfTurn = HalfTurn(foot, near, 1.0 - (2.0 * from + 1.0) / of, 1.0 - (2.0 * to + 1.0) / of);
                for (int n = from; n <= to; n++)
                {
                    double turn = n * Golden;
                    turn -= Math.Floor(turn);
                    double off = Math.Abs(turn - footLon);
                    if (Math.Min(off, 1.0 - off) > halfTurn)
                        continue;
                    Vector3 way = Lattice(n, of);
                    if (Vector3.Dot(way, foot) < near)
                        continue;
                    if (count == into.Cells[kind].Length)
                        Array.Resize(ref into.Cells[kind], into.Cells[kind].Length * 2);
                    into.Cells[kind][count++] = new Cell { Patch = n, Kind = kind, Way = way };
                }
            }

            return into.Count[kind] = count;
        }

        private static double HalfTurn(Vector3 foot, double near, double yOne, double yTwo)
        {
            double flat = Math.Sqrt(Math.Max(1.0 - foot.Y * (double)foot.Y, 0.0)), most = 0.0;
            for (int n = 0; n <= 2; n++)
            {
                double y = yOne + (yTwo - yOne) * n * 0.5, r = Math.Sqrt(Math.Max(1.0 - y * y, 0.0));
                if (r * flat < 1e-6)
                    return 0.5;
                double c = (near - y * foot.Y) / (r * flat);
                if (c <= -1.0)
                    return 0.5;
                if (c < 1.0)
                    most = Math.Max(most, Math.Acos(c) / (2.0 * Math.PI));
            }

            return most * 1.1 + 0.002;
        }

        // The patch's cell of this time: which round of the patch it is, how old it is, and where it has got to. (cell.Way comes in as the patch's own place.)
        private void Put(CellField air, double clock, ref Cell cell)
        {
            int kind = cell.Kind;
            uint key = Mix(Mix(_seed + (uint)kind * 0x9E3779B9u) ^ (uint)cell.Patch);
            double period = Life[kind] * (0.75 + 0.5 * Unit(key, 2u)), phase = Unit(key, 1u), cycle = clock / period + phase;
            cell.Round = (long)Math.Floor(cycle);
            cell.Age = (float)(cycle - cell.Round);
            cell.Born = (cell.Round - phase) * period;
            cell.Ends = cell.Born + period;
            cell.Draw = Mix(key ^ (uint)cell.Round * 0x85EBCA6Bu);
            cell.Way = PlaceOf(air, kind, cell.Way, cell.Draw, period, cell.Age);
            cell.Power = (1f - Ends(cell.Age)) * 0.5f * Spacing[2] * Spacing[2];
        }

        // Where the cell of a draw is at an age: its own spot in the patch (`way`, the patch's place), the wind carrying it from there. (An age over 1: where its tower would be had it gone on; its anvil is left there.)
        private Vector3 PlaceOf(CellField air, int kind, Vector3 way, uint draw, double period, float age)
        {
            float spacing = Spacing[kind];
            Vector3 east = Conditions.East(way), north = Vector3.Cross(east, way);
            way = Vector3.Normalize(way + (east * (Unit(draw, 3u) - 0.5f) + north * (Unit(draw, 4u) - 0.5f)) * (0.9f * spacing / Radius));
            if (kind > 0)
            {
                // Toward better ground: up the slope of rising air, by at most half the patch.
                air.Pull(way, out float pullE, out float pullN);
                float pull = (float)Math.Sqrt(pullE * pullE + pullN * pullN) * spacing;
                if (pull > 1e-4f)
                    way = Vector3.Normalize(way + (east * pullE + north * pullN) * (0.45f * spacing * spacing / Radius / (1f + pull)));
            }

            return Carried(air, way, Rides((age - 0.5f) * (float)period, kind), kind);
        }

        // A cell's whole way is worked out anew from the wind of the moment, so what the wind changes by moves a cell by as much as it is seconds from the middle of its life. With clouds that live
        // three times as long they slid 30 to 50 m/s off the wind that should have carried them. So those seconds are bounded, softly, by what they come to with the ordinary life: a cloud that lives
        // long goes with the wind through the middle of its life, slower toward its beginning and its end, and slides little more than one that lives the ordinary time.
        private float Rides(float seconds, int kind)
        {
            float part = seconds / _rides[kind];
            return seconds / (float)Math.Sqrt(1f + part * part);
        }

        // How far a place is from the nearest rim between two large patches' own ground, metres, and how much the strong large cells near it hold it down.
        private void Neighbours(CellSet set, Vector3 way, bool isLarge, int[] near, out float rim, out float held, out float lifted)
        {
            int got = set.Large.Near(way, near);
            Cell[] large = set.Cells[2];
            float best = float.MaxValue;
            int nearest = -1;
            held = lifted = 0f;
            for (int n = 0; n < got; n++)
            {
                ref Cell one = ref large[near[n]];
                float far = (one.Way - way).LengthSquared() * Radius * Radius, pd = far + one.Power;
                if (pd < best)
                {
                    best = pd;
                    nearest = near[n];
                }

                if (!isLarge && one.Strength > 1f && one.Radius > 0f)
                {
                    float off = (float)Math.Sqrt(far) / one.Radius;
                    held = Math.Max(held, Sat((one.Strength - 1f) / 0.8f) * Ease(0.6f, 1f, off) * (1f - Ease(1.7f, 2.6f, off)));
                }

                if (!isLarge && one.Pool > 0.01f)
                {
                    // Over the cold air that a storm has left nothing rises; where that air pushes out under the warm, it lifts it.
                    float off = (float)Math.Sqrt(far) / one.PoolRadius;
                    held = Math.Max(held, one.Pool * (1f - Ease(0.75f, 1f, off)));
                    lifted = Math.Max(lifted, one.Pool * Ease(0.8f, 1f, off) * (1f - Ease(1.1f, 1.4f, off)));
                }
            }

            rim = Spacing[2];
            if (nearest < 0)
                return;
            for (int n = 0; n < got; n++)
            {
                if (near[n] == nearest)
                    continue;
                ref Cell one = ref large[near[n]];
                float apart = (one.Way - large[nearest].Way).Length() * Radius;
                if (apart < 1f)
                    continue;
                float pd = (one.Way - way).LengthSquared() * Radius * Radius + one.Power;
                rim = Math.Min(rim, (pd - best) / (2f * apart));
            }
        }

        // Where a place is between two rows, 0 in the clear lane to 1 on the line: waves across the wind, each from the wind at one of a few widely spaced places, mixed by nearness. Where two meet that do not agree a row ends or forks, as real ones do.
        private float Row(Vector3 way, int[] near)
        {
            float reach = 15f * _rowApart / Radius, one = 0f, two = 0f, k = MathHelper.TwoPi / _rowApart * Radius;
            int got = _frameBoxes.Near(way, near);
            for (int i = 0; i < got; i++)
            {
                int n = near[i];
                Vector3 off = way - _frames[n];
                float far = off.LengthSquared() / (reach * reach);
                if (far >= 1f)
                    continue;
                float weight = (1f - far) * (1f - far), turn = k * Vector3.Dot(off, _across[n]) + Unit(_seed, 700u + (uint)n) * MathHelper.TwoPi;
                one += weight * (float)Math.Cos(turn);
                two += weight * (float)Math.Sin(turn);
            }

            float length = (float)Math.Sqrt(one * one + two * two);
            return length > 1e-4f ? 0.5f + 0.5f * one / length : 1f;
        }

        // How the sky is shared out among the three sizes by what each comes to of itself here: the ground its cells cover against the ground of their patches, summed; and the medium ones' part.
        private float Natural(ref Condition at, float lid, float room, out float medium)
        {
            float sum = medium = 0f;
            for (int k = 0; k < 3; k++)
            {
                float wide = Math.Min(Wide(Held(Climb(Math.Max(at.Rising, Still) * Middling[k], lid, room, at.Unstable), Tallest[k] * 0.45f * Spacing[k])), 0.45f * Spacing[k]) / Spacing[k], part = 3.1416f * 0.42f * wide * wide;
                sum += part;
                if (k == 1)
                    medium = part;
            }

            return sum;
        }

        /// <summary>For cloud too small or too far to be drawn cell by cell: how much of the sky each size of cell fills here (shares that come to -ln(1 - Low)), and how high over the base its cells stand as a rule, metres.</summary>
        public void Even(ref Condition at, int kind, out float thick, out float high)
        {
            float lid = Math.Max(at.Lid - at.Base, 0.02f * Depth), room = Math.Max(at.Top - at.Base, lid), all = Natural(ref at, lid, room, out _);
            high = Held(Climb(Math.Max(at.Rising, Still) * Middling[kind], lid, room, at.Unstable), Tallest[kind] * 0.45f * Spacing[kind]);
            float wide = Math.Min(Wide(high), 0.45f * Spacing[kind]) / Spacing[kind];
            thick = 3.1416f * 0.42f * wide * wide / Math.Max(all, 0.01f) * -(float)Math.Log(1f - Math.Min(Sat(at.Low), 0.985f));
            high *= 0.75f;      // (taken over a cell's life and the roundness of its top)
        }

        // Works out how strong a cell is, how high and how wide, from the conditions where it is now.
        private void Shape(CellField air, CellSet set, ref Cell cell, bool isLarge, Vector3 foot, int[] near)
        {
            int kind = cell.Kind;
            air.At(cell.Way, out Condition at, out _, out _);
            float lid = Math.Max(at.Lid - at.Base, 0.02f * Depth), room = Math.Max(at.Top - at.Base, lid);
            float rising = Math.Max(at.Rising, Still), low = Sat(at.Low);
            cell.Base = at.Base;
            cell.Freeze = at.Freeze;
            if (low <= 0.002f)
                return;

            Neighbours(set, cell.Way, isLarge, near, out float rim, out float held, out float lifted);
            cell.Rim = rim;
            float closed = Sat(-at.Open), open = Sat(at.Open), rows = Sat(at.Rows), apart = Spacing[2];

            // How much ground the cells have to cover here. Where they keep to rims or to rows there is less room for them, and they stand closer in it.
            float share = Mixed(1f, 0.7f, open) * Mixed(1f, 0.5f, rows);
            float wanted = -(float)Math.Log(1f - Math.Min(low / share, 0.985f)), natural = Natural(ref at, lid, room, out float naturalMedium);

            // First more of the patches have a cell (active), then the cells get wider (swollen), then they run together (filled).
            // (Heaps stand in groups with clear ground between, the largest in the middle and small ones round about, and not one beside the other at even distances: so how much of its ground a patch is asked to fill, how strong its cell is,
            // and which of them have one first, go partly by a number that it shares with its neighbours. Over the whole sky it comes to what it was; and the fuller the sky the less there is of it.)
            float shared = isLarge ? 0f : Shared(ref cell), grouped = 0.95f * (1f - Ease(0.45f, 0.9f, low)) * (1f - rows);
            float asked = wanted / Math.Max(natural, 0.01f), filled = Ease(1.35f, 2.6f, (float)Math.Sqrt(Math.Max(asked / Math.Max(1f - (float)Math.Exp(-1.6f * asked), 0.05f), 1f)));
            // (Heaps that only stand close to each other in a group stay heaps: into one sheet they run where the whole sky is as full.)
            asked *= isLarge ? 1f : (float)Math.Exp(grouped * shared - 0.2f * grouped * grouped);
            float active = 1f - (float)Math.Exp(-1.6f * asked), wider = (float)Math.Sqrt(Math.Max(asked / Math.Max(active, 0.05f), 1f)), swollen = Math.Min(wider, 1.35f), closing = Ease(0.93f, 0.995f, low);
            filled *= 1f - rows * (1f - closing);       // (rows stay rows: they close only where the whole sky does)
            cell.Filled = filled;

            float rank = Unit(cell.Draw, 5u), keep = Ease(rank - 0.12f, rank + 0.12f, active * 1.24f - 0.12f);
            keep *= 1f - open * Ease(0.13f * apart, 0.27f * apart, rim);
            if (rows > 0.01f)
                keep *= Mixed(1f, Ease(0.3f, 0.7f, Row(cell.Way, near)), rows);
            if (!isLarge)
                keep *= 1f - 0.8f * held;
            keep = Sat(keep);

            float strength = rising * Middling[kind] * (float)Math.Exp(Uneven[kind] * (isLarge ? Bell(cell.Draw, 6u) : 0.5f * shared + 0.87f * Bell(cell.Draw, 6u))) * (1f + 0.5f * lifted);
            strength *= Mixed(0.5f, 1f, keep);
            cell.Strength = strength * Ends(cell.Age);
            // (No cell gets much higher than its patch lets it be wide: a narrow stream of rising air is mixed away into the air round it before it gets far.)
            float widest = 0.45f * Spacing[kind], height = Held(Climb(strength, lid, room, at.Unstable), Tallest[kind] * widest);
            float radius = Math.Min(Wide(height), widest) * swollen, spread = radius;
            float own = height;         // (how high its own air gets it, before a sheet it stands in raises it)
            if (isLarge)
            {
                // The cold air that comes down with a storm's rain and runs out over the ground all round it: it begins a little before the rain is at its hardest, spreads for as long as the storm
                // lasts, and goes where the storm goes. So a place in the storm's way has the gust first, then the rain, then still cold air. (It used to be laid where the patch's last storm had
                // stood, kilometres behind it in any wind, and met the next one's rain by chance.)
                cell.Pool = Ease(0.35f, 0.6f, own / Depth) * Ease(0.32f, 0.45f, cell.Age) * (1f - Ease(0.93f, 1f, cell.Age)) * keep;
                cell.PoolRadius = (0.25f + 0.45f * (float)Math.Sqrt(Sat((cell.Age - 0.32f) / 0.6f))) * apart;
            }

            // A sheet. The medium cells carry it: each has a flat body that spreads until it runs together with its neighbours', as high as the lid (or as the deck of layered cloud, where that is what there is). The cells themselves stand out of it only as its lumps and swells, no higher over it than they are wide.
            float even = Unit(cell.Draw, 7u), firm = filled * (1f - 0.75f * Sat(at.Unstable * Math.Max(rising - 0.6f, 0f)));
            float body = filled * SheetTop(ref at, Depth);
            // (Broken up, a few of them stand high out of it and most of them low, and where the sheet is not closed yet no two bodies are as high: so it has steps, and its sides are no wall. Not fog, nor the thinnest of sheets.)
            float breaks = Math.Min(Breaks, 1f) * Ease(0.04f, 0.09f, body / Depth), slab = filled * BodyTop(ref at, Depth), flat = Math.Min(0.14f * slab, 0.7f * radius) * (0.2f + 1.2f * even) * (1f - 0.75f * at.Layered);
            float stood = Math.Max(height, slab + filled * flat);
            height = Math.Max(height, body + filled * Mixed(Math.Min(0.14f * body, 0.7f * radius) * (0.2f + 1.2f * even) * (1f - 0.75f * at.Layered), Math.Min(0.34f * body, 0.9f * radius) * (0.1f + 1.7f * even * even) * (1f - 0.35f * at.Layered), breaks));
            body *= Mixed(0.88f + 0.24f * even, Mixed(0.35f + 0.8f * even, 0.88f + 0.24f * even, closing), breaks);
            slab *= 0.88f + 0.24f * even;
            if (kind == 0)
                radius = Math.Max(radius, closed * filled * Spacing[0]);
            if (kind == 1)
            {
                float rest = (asked / Math.Max(active, 0.05f) - swollen * swollen) * natural / Math.Max(naturalMedium, 0.005f) + swollen * swollen;
                spread = Math.Max(Math.Min(radius / swollen * (float)Math.Sqrt(Math.Max(rest, 1f)), 1.45f * Spacing[1]), filled * Spacing[1] * 1.4f * Sat(wanted / 3.4f));
            }

            // Where the sky is quite full there are no bodies: one even sheet closes it, with the cells as its swells (PSFloor), and only what stands well out of it is drawn.
            spread *= 1f - closing;

            // Closed cells: none reaches over the rim of the large patch it stands in, which leaves a clear line along it.
            if (closed > 0.01f)
            {
                float most = Math.Max(rim + apart * Mixed(-0.05f, 0.1f, Sat((low - 0.6f) / 0.4f)) + (1f - closed) * (1f - closed) * 2f * apart, 0f);
                radius = Math.Min(radius, most);
                spread = Math.Min(spread, most);
            }

            float grows = Mixed(GrowsTo(cell.Age), (float)Math.Sqrt(Ends(cell.Age)), filled), widens = Mixed(WidensTo(cell.Age), Ends(cell.Age), filled);
            float there = 1f - Ease(0.6f, 1f, (cell.Way - foot).Length() * Radius / set.Reach[kind]);
            // (A tower that has spread out into an anvil stands up to it until late, and then sinks together: it sank under its anvil from three fifths of its life on, which was left hanging in the clear sky
            // over it. Its rain and its lightning go by `grows`, below, as before.)
            float stands = grows, capped = isLarge ? Sat(4f * Capped(own * Mixed(0.4f, 1f, keep), own, lid, room)) : 0f;      // (all the way under a faint anvil too)
            if (capped > 0f)
            {
                stands = Mixed(grows, Mixed(StandsTo(cell.Age), (float)Math.Sqrt(Ends(cell.Age)), filled), capped);
                widens = Mixed(widens, Mixed(StaysWide(cell.Age), Ends(cell.Age), filled), capped);
            }

            cell.Height = height * stands * Mixed(0.4f, 1f, keep);
            cell.Body = body * grows;
            float shown = widens * (float)Math.Sqrt(keep) * there;
            // (What would not show over the sheet is left out.)
            cell.Radius = radius * shown * Mixed(1f, Ease(Mixed(0.02f, 0.2f - 0.12f * breaks, closing), Mixed(0.06f, 0.45f - 0.2f * breaks, closing), (height - body) / Math.Max(body, 1f)), filled * filled);
            // (And what would not have shown over one slab as high as the lid does not rain either: its rain is the deck's own, which the conditions tell. So the towers that the floor lets out bring no weather of their own.)
            float rained = radius * shown * Mixed(1f, Ease(Mixed(0.02f, 0.2f, closing), Mixed(0.06f, 0.45f, closing), (stood - slab) / Math.Max(slab, 1f)), filled * filled);
            cell.Spread = spread * shown;
            cell.Height = Math.Min(cell.Height, cell.Radius * Slimmest(own / Depth));
            cell.Even = (2f * even - 1f) * Ends(cell.Age);
            cell.Vigour = Sat(strength * 0.5f * (1f - Ease(0.55f, 0.9f, cell.Age))) * (1f - 0.7f * firm);
            cell.Ragged = Sat(Ease(0.6f, 0.95f, cell.Age) * (1f - filled) + 0.3f * at.Dry * (1f - filled));
            // A shower and its lightning go by how high the cell's own air has climbed by now, and not by the height that a deck gives whatever stands in it: what falls out of a deck is
            // its steady rain, and it has no lightning. Lightning wants more: ice high up in it, so a top well over the freezing level; a real climb through the lid; and cloud warm enough low down
            // for drops to form and be carried up into the frost, so none out of cloud that is frozen from its base. (It went by the height over freezing alone: grey rain flashed more
            // than summer storms did, and cold low sheets four times as often as the tropics.) And air that goes on rising of itself once it is through the lid: the one heap in a thousand
            // that is thrown through it on a fair day, where the air above is as good as settled, has none.
            float up = own * grows * Mixed(0.4f, 1f, keep);
            float rainsFrom = RainsFrom(at.Dry);
            cell.Rain = Ease(rainsFrom, rainsFrom + RainsOver, up / Depth) * Ease(0.3f, 0.42f, cell.Age) * (1f - Ease(0.8f, 0.97f, cell.Age)) * Sat(rained / (0.1f * Depth));
            cell.Charge = Sat((at.Base + up - Math.Max(at.Base, at.Freeze)) / (0.35f * Depth) - 0.2f) * Sat((up - 1.1f * lid) / (0.25f * Depth)) * Sat(1f + (at.Freeze - at.Base) / (0.3f * Depth)) * GoesOn(at.Unstable) * Flashes(cell.Age);
            cell.Charge *= cell.Charge;
            // (A large cell's anvil, and the one its patch's last cell left, go by the greatest height the tower gets to in its life: CellRule.Anvil.cs, after this.)
            cell.Lean = CloudLean(Conditions.Along(cell.Way, at.ShearE, at.ShearN), strength, own / Depth);
            cell.Rain = Math.Min(cell.Rain * Rains, 1f);
        }

        // Shear is measured across the whole weather layer. A cloud feels only what lies between its own
        // base and top, so a shallow puff leans a quarter as far as a deep tower. (By the whole of it nine
        // heaps in ten leaned as far as they could already in the ordinary wind.) Preserve gentle lean
        // exactly, then roll off the excess along the wind: 12 degrees at the most for a heap, 24 for a tower.
        // Use the mature climb so growth, anvil placement and precipitation share one axis.
        internal static Vector3 CloudLean(Vector3 shear, float strength, float climb)
        {
            Vector3 lean = shear * (0.35f / 12f * Mixed(0.25f, 1f, Ease(0f, 0.8f, climb)) / (float)Math.Sqrt(Math.Max(strength, 0.7f)));
            float limit = Mixed(0.22f, 0.45f, Ease(0.08f, 0.75f, climb));
            float start = 0.6f * limit;
            float slope2 = lean.LengthSquared();
            if (slope2 <= start * start) return lean;

            float slope = (float)Math.Sqrt(slope2);
            float excess = slope - start;
            float tilted = start + excess * (limit - start) / (excess + limit - start);
            return lean * (tilted / slope);
        }

        // ---- from cells to domes ------------------------------------------------------------------------------------

        public const int DomesMost = 640;

        // How a cell is put together: columns that stand on the base (the first is the middle one, then a ring against it, then a ring of small low ones outside), and on their upper halves
        // balls of cloud, where one bubble of rising air after another has come up and rolled out, and on those still smaller ones; and for a medium cell its part of a sheet.
        private static readonly int[] Ring = { 3, 4, 5 }, Outer = { 0, 4, 6 }, Second = { 9, 30, 44 }, Third = { 0, 40, 60 }, Sheet = { 0, 10, 0 }, Near = { 60, 282, 464 }, Sides = { 60, 162, 288 };     // (Sides: how many of the near ones lie on the columns; the rest lie on the second lot of balls.)

        private const float LobeSlim = 5f;     // how many times as high as half its width a lobe of a sheet may stand

        /// <summary>How many domes a cell of a kind is made of at the most.</summary>
        public static int DomesOf(int kind) => 1 + Ring[kind] + Outer[kind] + Second[kind] + Third[kind] + Sheet[kind] + Near[kind];

        // One column, or one ball, about the cell's own middle: metres east and north, its half width, the height of its top, and for a ball the height of its middle.
        private struct Piece
        {
            public float X, Y, Wide, High;
        }

        // The anvil joins this same column, including its off-centre origin.
        private Piece MainColumn(ref Cell cell, float tall, float first)
        {
            float high = 0.93f * tall;
            return new Piece
            {
                X = 0.1f * cell.Radius * (float)Math.Cos(first),
                Y = 0.1f * cell.Radius * (float)Math.Sin(first),
                Wide = 0.56f * cell.Radius,
                High = FilledHeight(ref cell, tall, high)
            };
        }

        private float FilledHeight(ref Cell cell, float tall, float high)
            => Mixed(high, Math.Max(high, Math.Min(cell.Body * 0.96f + 0.6f * (tall - cell.Body), tall)), cell.Filled);      // (never over the cell's own top, which its width may hold under the sheet's: Slimmest)

        /// <summary>The domes of a cell at one moment, always in the same order, so that two moments can be joined. `least`: no column narrower than this is made and `leastBall`: no ball (its Radius is left 0), since it could not be seen.</summary>
        public int Domes(ref Cell cell, float least, float leastBall, Dome[] into)
        {
            int kind = cell.Kind, count = DomesOf(kind), columns = 1 + Ring[kind] + Outer[kind], seconds = columns + Second[kind], thirds = seconds + Third[kind], sheets = thirds + Sheet[kind];
            Vector3 east = Conditions.East(cell.Way), north = Vector3.Cross(east, cell.Way);
            float tall = Math.Max(cell.Height, 1f), radius = cell.Radius, per = 1f / Radius, first = Unit(cell.Draw, 19u) * 6.283f;
            float slim = Sat(tall / (1.5f * Math.Max(radius, 1f)) - 0.45f), grown = Ease(0.45f, 0.85f, tall / Depth);
            Piece* made = stackalloc Piece[seconds];
            // (Far off no ball would be wide enough to be drawn: then none is worked out.)
            bool balls = 0.34f * radius > Math.Max(leastBall, 5f), lesser = 0.18f * radius > Math.Max(leastBall, 5f), close = 0.2f * radius > Math.Max(2.5f * leastBall, 5f);
            // (How far the small bumps that are only seen from near have come out: none of them at the distance where they begin, so that they are never there all at once.)
            float nearer = close ? Ease(1f, 1.7f, 0.2f * radius / Math.Max(2.5f * leastBall, 1e-3f)) : 0f;
            if (!close)
                count = sheets;
            for (int n = 0; n < count; n++)
            {
                ref Dome dome = ref into[n];
                dome = default(Dome);
                if (n >= columns && n < seconds && !balls || n >= seconds && n < thirds && !lesser || n >= thirds && n < sheets && cell.Spread < 9f || n >= sheets && !close)
                    continue;
                uint own = (uint)n;
                float a = Unit(cell.Draw, 30u + own), b = Unit(cell.Draw, 160u + own), c = Unit(cell.Draw, 290u + own), d = Unit(cell.Draw, 420u + own);
                float x, y, wide, high, reach = 0f, waist = 0f;
                if (n < columns)
                {
                    if (n == 0)
                    {
                        Piece main = MainColumn(ref cell, tall, first);
                        x = main.X; y = main.Y; wide = main.Wide; high = main.High;
                        waist = kind == 0 ? 0f : 0.1f * slim;
                    }
                    else
                    {
                        bool ring = n <= Ring[kind];
                        float turn = first + (ring ? (n - 1 + 0.8f * a) / Ring[kind] : (n - 1 - Ring[kind] + 0.8f * a) / Outer[kind] + 0.07f) * 6.283f;
                        float off = (ring ? 0.46f + 0.12f * c : 0.7f + 0.12f * c) * radius;
                        x = off * (float)Math.Cos(turn); y = off * (float)Math.Sin(turn);
                        wide = (ring ? 0.36f + 0.14f * b : 0.22f + 0.1f * b) * radius;
                        high = (ring ? 0.46f + 0.36f * d + grown * (0.24f - 0.14f * d) : 0.22f + 0.28f * d + 0.12f * grown) * tall;     // (a great storm is a column: its turrets get nearly as high as it does)
                        if (kind == 2)      // (The turrets of a large cell come up and sink each in its own time.)
                            high *= 0.8f + 0.2f * (float)Math.Sin((cell.Age * (2.2f + 1.6f * a) + c) * 6.283f);

                        if (kind > 0)
                            waist = (0.07f + 0.11f * b) * Sat(high / Math.Max(wide, 1f) - 0.6f);

                        // (None is a flat brim: each is at least nearly as high as it is wide, as long as that is not the whole cell.)
                        high = Math.Max(high, Math.Min(0.95f * wide, 0.7f * tall));
                        high = Math.Min(FilledHeight(ref cell, tall, high), Math.Max(high, 4f * wide));     // (nor a pole: a sheet raises it to twice as high as wide and no further)
                    }
                    made[n] = new Piece { X = x, Y = y, Wide = wide, High = high };
                    if (wide < Math.Max(n == 0 ? 0f : least, 5f))
                        continue;
                    if (n > 0)
                        wide *= Ease(least, 1.5f * least, wide);
                }
                else if (n < thirds)
                {
                    // A bubble: it comes up at the crown, grows as it mixes with the air round it, is left behind down the side as the crown goes on up, and sinks back in. Then the next, elsewhere.
                    bool second = n < seconds;
                    float turns = (kind == 0 ? 1.6f : kind == 1 ? 3f : 5f) * (second ? 1f : 1.7f), at = cell.Age * turns + c, went = (float)Math.Floor(at), p = at - went;
                    uint draw = Mix(cell.Draw + own * 0x9E3779B9u + (uint)(int)went * 0x632BE59Bu);
                    float e = Unit(draw, 1u), f = Unit(draw, 2u), g = Unit(draw, 3u), size = Ease(-0.05f, 0.2f, p) * (1f - Ease(0.75f, 1.02f, p));
                    if (second)
                    {
                        // On which column: the middle one for half of them, or one of the ring. And how far up it: 1 the top of its crown.
                        int on = n % 3 == 0 ? 0 : 1 + (n - n / 3) % (kind == 0 ? Ring[0] : Ring[kind] + Outer[kind] / 2);
                        Piece under = made[on];
                        float round = Math.Min(under.Wide, under.High), side = Math.Max(0.7f * under.High - round, 0f), along = (1f - 0.6f * p - 0.3f * e) * (side + 1.35f * round), over = Math.Max(along - side, 0f) / round;
                        float turn = on == 0 ? (n * 0.618034f + f * 0.4f) * 6.283f : (float)Math.Atan2(under.Y, under.X) + (f - 0.5f) * 3.6f;
                        wide = (0.4f + 0.2f * g) * round * (0.7f + 0.3f * p) * size;
                        float far = under.Wide * (over > 0f ? (float)Math.Cos(over) : 1f) - 0.35f * wide * (float)Math.Cos(over);
                        x = under.X + far * (float)Math.Cos(turn); y = under.Y + far * (float)Math.Sin(turn);
                        high = (over > 0f ? under.High - round + round * (float)Math.Sin(over) : under.High - round - side + along) - 0.35f * wide * (float)Math.Sin(over) + wide;
                        made[n] = new Piece { X = x, Y = y, Wide = wide, High = high };
                    }
                    else
                    {
                        // On a ball of the second kind, on its outer and upper side.
                        Piece under = made[columns + (n - seconds) % Second[kind]];
                        float turn = (float)Math.Atan2(under.Y, under.X) + (f - 0.5f) * 3.4f, over = -0.25f + 1.6f * e;
                        wide = (0.36f + 0.16f * g) * under.Wide * size;
                        float far = under.Wide - 0.25f * wide;
                        x = under.X + far * (float)Math.Cos(over) * (float)Math.Cos(turn); y = under.Y + far * (float)Math.Cos(over) * (float)Math.Sin(turn);
                        high = under.High - under.Wide + far * (float)Math.Sin(over) + wide;
                    }

                    if (wide < Math.Max(leastBall, 5f))
                        continue;
                    wide *= Ease(leastBall, 1.5f * leastBall, wide);
                    dome.Ball = 1f;
                    reach = 0.9f * wide;
                }
                else if (n >= sheets)
                {
                    // Seen from near: the lumps on the lumps, and those down the sides, where what came up first is left. They are there only where the eye is close enough to want them, and come in by their size.
                    int k = n - sheets;
                    if (k >= Sides[kind])
                    {
                        // On a ball of the second kind: laid out evenly over the part of it that looks up and out of the cell. They grow, move and go with their ball.
                        k -= Sides[kind];
                        Piece ball = made[columns + k % Second[kind]];
                        int step = k / Second[kind], steps = (Near[kind] - Sides[kind]) / Second[kind];
                        float round1 = step * 0.618034f + Unit(cell.Draw, 660u + (uint)(k % Second[kind])), rise = -0.3f + 1.2f * (step + 0.5f) / steps, level = (float)Math.Sqrt(1f - rise * rise);
                        round1 = (float)Math.Atan2(ball.Y, ball.X) + (round1 - (float)Math.Floor(round1) - 0.5f) * 4.2f;
                        wide = (0.36f + 0.2f * a) * ball.Wide * nearer;
                        if (wide < 5f)
                            continue;
                        float out1 = ball.Wide - 0.4f * wide;
                        x = ball.X + out1 * level * (float)Math.Cos(round1); y = ball.Y + out1 * level * (float)Math.Sin(round1);
                        high = ball.High - ball.Wide + out1 * rise + wide;
                    }
                    else
                    {
                    float turns = (kind == 0 ? 1.6f : kind == 1 ? 3f : 5f) * 1.4f, at = cell.Age * turns + c, went = (float)Math.Floor(at), p = at - went;
                    uint draw = Mix(cell.Draw + own * 0x9E3779B9u + (uint)(int)went * 0x632BE59Bu);
                    float e = Unit(draw, 1u), f = Unit(draw, 2u), g = Unit(draw, 3u), size = Ease(-0.05f, 0.3f, p) * (1f - Ease(0.65f, 1.02f, p));
                    // Laid out evenly over the column, each a golden turn further round than the last and a little higher: so few of them cover it. On the side that looks out of the cell; on the middle column all round.
                    int of = 1 + Ring[kind] + Outer[kind], on = k % of, nth = k / of, each = Sides[kind] / of;
                    Piece under = made[on];
                    float round = Math.Min(under.Wide, under.High), side = Math.Max(under.High - round, 0f), turnOwn = nth * 0.618034f + Unit(cell.Draw, 620u + (uint)on);
                    turnOwn -= (float)Math.Floor(turnOwn);
                    float along = Math.Max((nth + 0.5f + 0.7f * (e - 0.5f)) / each * (side + 1.45f * round), 0.12f * under.High), over = Math.Max(along - side, 0f) / Math.Max(round, 1f), up = side > 0f && along < side ? along : side + round * (float)Math.Sin(over);
                    float share = up / Math.Max(under.High, 1f), below = 1f - Sat(up / Math.Min(0.4f * under.High, 0.9f * under.Wide));
                    float wall = under.Wide * (float)Math.Sqrt(1f - 0.3f * below * below) * (1f - 0.3f * share * share) * (along > side ? (float)Math.Cos(over) : 1f);
                    float turn = on == 0 ? turnOwn * 6.283f : (float)Math.Atan2(under.Y, under.X) + (turnOwn - 0.5f) * 4.4f + 0.3f * (f - 0.5f);
                    wide = (0.3f + 0.24f * g) * round * size * nearer;
                    if (wide < 5f)
                        continue;
                    float far = Math.Max(wall - 0.45f * wide * (float)Math.Cos(over), 0f);
                    x = under.X + far * (float)Math.Cos(turn); y = under.Y + far * (float)Math.Sin(turn);
                    high = up - 0.45f * wide * (float)Math.Sin(over) + wide;
                    }

                    dome.Ball = 1f;
                    reach = 0.9f * wide;
                }
                else
                {
                    // One round piece in the middle and nine lobes round it, some further out than others, so that its outline is not a circle.
                    int k = n - thirds;
                    float turn = first + (k + 0.8f * a) * 0.69813f, off = k == 0 ? 0f : (0.5f + 0.16f * b) * cell.Spread;
                    x = off * (float)Math.Cos(turn); y = off * (float)Math.Sin(turn);
                    wide = (k == 0 ? 0.62f : 0.22f + 0.16f * c) * cell.Spread * cell.Filled;
                    // (A cell that begins or ends in a sheet, or where the sheet closes over it, loses its spread long before its height: its lobes were left as needles, 1,800 m high and 80 m wide, wherever the
                    // sheet round them had an edge, and so thin that the cloud's maps drew them as torn fins.)
                    high = Math.Min(cell.Body * (0.9f + 0.14f * d), LobeSlim * wide);
                    if (wide < Math.Max(least, 5f))
                        continue;
                    wide *= Ease(least, 1.5f * least, wide);
                }

                dome.At = Vector3.Normalize(cell.Way + (east * x + north * y) * per);
                dome.Radius = wide;
                dome.Height = high;
                dome.Leans = cell.Lean;
                dome.Waist = waist;
                dome.Turn = a * 6.283f;
                dome.Vigour = cell.Vigour;
                dome.Ragged = cell.Ragged;
                dome.Rain = n < columns ? cell.Rain : 0f;
                dome.Reach = reach;
            }

            return count;
        }
    }
}
