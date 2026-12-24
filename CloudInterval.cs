using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The cloud from one moment of the weather's clock to another a little later, as the graphics card draws it: for each
    /// dome where it is and how big at the first moment, and how fast both change. So the picture moves on smoothly from
    /// frame to frame while the cells are worked out only now and then, and a new one of these can take the place of the
    /// last at any moment without a step: both follow the same rule.
    /// </summary>
    internal sealed class CloudInterval
    {
        // Published cells are immutable. Ground workers, the camera and lightning
        // can read together. Recycling an old buffer still waits for every reader.
        private readonly ReaderWriterLockSlim _gate = new ReaderWriterLockSlim();

        internal readonly struct Access : IDisposable
        {
            private readonly ReaderWriterLockSlim _lock;
            private readonly bool _write;

            internal Access(ReaderWriterLockSlim gate, bool write)
            {
                _lock = gate;
                _write = write;
                if (write) gate.EnterWriteLock();
                else gate.EnterReadLock();
            }

            public void Dispose()
            {
                if (_write) _lock.ExitWriteLock();
                else _lock?.ExitReadLock();
            }
        }

        internal Access Read() => new Access(_gate, false);
        internal Access Write() => new Access(_gate, true);

        // Collect in original cell order during the existing worker pass.
        // The game thread still interpolates at its own clock for every query.
        internal const float MinimumCharge = 0.03f;
        internal readonly List<int>[] Charged = { null, new List<int>(), new List<int>() };

        public long Number;                     // the greater, the later it was made
        public CellRule Rule;
        public double From, To;                 // the weather's clock
        public Vector3 Foot;
        public float Above, Half;               // how high the camera was over the cloud base when this was made; half the innermost square of the maps that Tops is for, metres
        public int Levels;
        public Dome[] Domes = new Dome[65536];
        public Swell[] Swells = new Swell[8192], Anvils = new Swell[256];
        public int DomeCount, SwellCount, AnvilCount;
        public readonly float[] Tops = new float[8], TopsGrow = new float[8];      // for each square of the maps: the greatest height over the base that anything in it gets to, metres, and how fast that changes
        public readonly CellSet A = new CellSet(), B = new CellSet();       // the cells themselves at both moments, in the same order

        // Each parallel part has its own two work arrays. All parts finish before the next kind starts.
        private readonly Dome[][] _fromDomes = new Dome[CellRule.Threads][], _toDomes = new Dome[CellRule.Threads][];
        private readonly Dome[][] _parts = new Dome[CellRule.Threads][];
        private readonly int[] _made = new int[CellRule.Threads];

        /// <summary>`above`: how high the camera is over the cloud base, metres (a dome is left out by how small it looks from there). `from` and `to` are of one planet.</summary>
        public void Make(CellRule rule, CellField from, CellField to, Vector3 foot, float[] reach, float above)
        {
            MakeFollowing(rule, from, to, foot, reach, above, null);
        }

        // `loose`: a control has just been moved, and the clouds are to come round to it as fast as the weather does.
        internal void MakeFollowing(CellRule rule, CellField from, CellField to, Vector3 foot, float[] reach, float above, CloudInterval previous, bool loose = false)
        {
            if (previous != null && (previous.Rule != rule || previous.To <= previous.From ||
                from.Clock < previous.From || from.Clock > previous.To + 0.25 * (previous.To - previous.From)))
                previous = null;
            Rule = rule;
            rule.FindForInterval(from, foot, reach, A, previous, null, loose);
            rule.FindForInterval(to, foot, reach, B, null, A, loose);
            From = from.Clock;
            To = to.Clock;
            Foot = foot;
            Above = above;
            Half = 0f;
            DomeCount = SwellCount = AnvilCount = 0;
            for (int kind = 2; kind >= 0; kind--)
            {
                int count = Math.Min(A.Count[kind], B.Count[kind]), k = kind, parts = CellRule.Threads;
                A.Of(kind).AddArrivals(A.Cells[kind], B.Cells[kind], count);
                Parallel.For(0, parts, part =>
                {
                    _made[part] = 0;
                    Join(rule, from, to, k, (int)((long)count * part / parts), (int)((long)count * (part + 1) / parts), above, part);
                });
                for (int part = 0; part < parts; part++)
                {
                    if (DomeCount + _made[part] > Domes.Length)
                        Array.Resize(ref Domes, Math.Max(Domes.Length * 2, DomeCount + _made[part]));
                    if (_made[part] > 0)
                        Array.Copy(_parts[part], 0, Domes, DomeCount, _made[part]);
                    DomeCount += _made[part];
                }

                if (kind > 0)
                {
                    List<int> candidates = Charged[kind];
                    candidates.Clear();
                    for (int n = 0; n < count; n++)
                    {
                        Lay(rule, from, ref A.Cells[kind][n], ref B.Cells[kind][n]);
                        if (Math.Max(A.Cells[kind][n].Charge, B.Cells[kind][n].Charge) >= MinimumCharge)
                            candidates.Add(n);
                    }
                }
            }
        }

        /// <summary>How much the domes come to on each square of the maps, in the middle of the interval: what the drawing of the maps is shared out by (MapWork).</summary>
        internal readonly MapLoads Loads = new MapLoads();

        internal void Weigh(CellRule rule, float half)
        {
            Loads.Clear();
            Vector3 east = Conditions.East(Foot), north = Vector3.Cross(east, Foot);
            float middle = 0.5f * (float)(To - From), radius = rule.Radius;
            int levels = MapLoads.Levels, strips = MapLoads.Strips;
            var tops = new float[levels];
            // (Twice: the slices of a square go up to the highest of its domes, and which half of them a dome is in goes by that.)
            for (int pass = 0; pass < 2; pass++)
                for (int n = 0; n < DomeCount; n++)
                {
                    ref Dome one = ref Domes[n];
                    float r = one.Radius + one.RadiusGrows * middle, height = one.Height + one.HeightGrows * middle;
                    if (r < 3f || height < 5f)
                        continue;
                    Vector3 way = one.At + one.Moves * middle;
                    float x = Vector3.Dot(way, east) * radius, y = Vector3.Dot(way, north) * radius, out1 = Math.Max(Math.Abs(x), Math.Abs(y));
                    bool ball = one.Ball > 0.5f;
                    if (Vector3.Dot(way, Foot) < 0.02f)
                        continue;
                    for (int level = levels - 1; level >= 0; level--)
                    {
                        float wide = half * (1 << level), spot = 2f * wide / MapWork.Texels;
                        if (out1 >= wide)
                            break;
                        if (pass == 0)
                        {
                            tops[level] = Math.Max(tops[level], height);
                            continue;
                        }

                        // (What the spots cannot hold is not drawn: VSDomes.)
                        if (r < spot)
                            continue;
                        int strip = Math.Min(strips - 1, (int)((x / wide + 1f) * 0.5f * strips));
                        float split = 0.38f * tops[level], reach = Math.Min((ball ? one.Reach : 0f) + 3f * spot, 1500f), up = ball ? 0f : height + 0.6f * Math.Min(height, r) + 500f;
                        for (int h = 0; h < 2; h++)
                        {
                            if (ball ? h == 0 ? height - r - split > 1.3f * r + reach : height - r - split < -1.3f * r - reach : h == 1 && split > up)
                                continue;
                            int at = (level * MapLoads.Halves + h) * strips + strip;
                            if (ball)
                            {
                                Loads.Balls[at] += 4f * (r + reach) * (r + reach);
                                continue;
                            }

                            float across = 2f * r * (1f + one.Waist) + one.Leans.Length() * height;
                            Loads.Count[at] += 1f;
                            Loads.Wide[at] += across;
                            Loads.Wide2[at] += across * across;
                        }
                    }
                }
        }

        /// <summary>Works out Tops: how high the slices of each square have to reach. `half`: half the width of the innermost square, metres.</summary>
        public void Reaches(CellRule rule, float half, int levels)
        {
            float seconds = (float)Math.Max(To - From, 1e-3);
            Half = half;
            Levels = levels;
            for (int level = 0; level < levels; level++)
            {
                float at = Highest(rule, A, half * (1 << level)), then = Highest(rule, B, half * (1 << level));
                Tops[level] = at;
                TopsGrow[level] = (then - at) / seconds;
            }
        }

        /// <summary>Lets go of what it holds, for when the new weather is turned off.</summary>
        public void Empty()
        {
            Charged[1].Clear();
            Charged[2].Clear();
            Domes = new Dome[0];
            DomeCount = SwellCount = AnvilCount = 0;
            for (int n = 0; n < _parts.Length; n++)
                _parts[n] = null;
            for (int kind = 0; kind < 3; kind++)
            {
                A.Cells[kind] = new Cell[16];
                B.Cells[kind] = new Cell[16];
                A.Count[kind] = B.Count[kind] = 0;
            }
        }

        /// <summary>Which way a cell goes, m/s of the weather's time in the world. `one`: the cell as At gives it.</summary>
        public Vector3 Moves(int kind, int n, in Cell one) => A.Cells[kind][n].Round == B.Cells[kind][n].Round
            ? (B.Cells[kind][n].Way - A.Cells[kind][n].Way) * (Rule.Radius / (float)Math.Max(To - From, 1e-3)) : one.Drift * Rule.Radius;

        /// <summary>A cell as it is at a moment within the interval: between what it is at the two ends of it, or the one of the two whose time it is.</summary>
        public Cell At(int kind, int n, double clock)
        {
            Cell a = A.Cells[kind][n], b = B.Cells[kind][n];
            float share = (float)MathHelper.Clamp((clock - From) / Math.Max(To - From, 1e-3), 0.0, 1.25);
            if (a.Round != b.Round)
            {
                bool old = clock < a.Ends;
                Cell one = old ? a : b;
                float elapsed = (float)(MathHelper.Clamp(clock, From, To + 0.25 * (To - From)) - (old ? From : To));
                one.Way = Vector3.Normalize(one.Way + one.Drift * elapsed);
                float there = old ? Math.Max(0f, 1f - elapsed / (float)Math.Max(a.Ends - From, 0.05))
                    : MathHelper.Clamp(1f + elapsed / (float)Math.Max(To - b.Born, 0.05), 0f, 1f);
                one.Radius *= there;
                one.Rain *= there;
                one.Charge *= there;
                one.Even *= there;
                return one;
            }

            a.Way = Vector3.Normalize(a.Way + (b.Way - a.Way) * share);
            a.Age += (b.Age - a.Age) * share;
            a.Strength += (b.Strength - a.Strength) * share;
            a.Radius = Math.Max(a.Radius + (b.Radius - a.Radius) * share, 0f);
            a.Height = Math.Max(a.Height + (b.Height - a.Height) * share, 0f);
            a.Spread += (b.Spread - a.Spread) * share;
            a.Body += (b.Body - a.Body) * share;
            a.Even += (b.Even - a.Even) * share;
            a.Vigour += (b.Vigour - a.Vigour) * share;
            a.Ragged += (b.Ragged - a.Ragged) * share;
            a.Filled += (b.Filled - a.Filled) * share;
            a.Lean += (b.Lean - a.Lean) * share;
            a.Rain = MathHelper.Clamp(a.Rain + (b.Rain - a.Rain) * share, 0f, 1f);
            a.Charge = MathHelper.Clamp(a.Charge + (b.Charge - a.Charge) * share, 0f, 1f);
            a.Pool += (b.Pool - a.Pool) * share;
            a.PoolRadius += (b.PoolRadius - a.PoolRadius) * share;
            return a;
        }

        // (A cell begins to count well before it comes into the square, little by little, so that the slices move smoothly.)
        private float Highest(CellRule rule, CellSet set, float half)
        {
            float most = 0f, per = rule.Radius / half;
            for (int kind = 0; kind < 3; kind++)
            {
                Cell[] cells = set.Cells[kind];
                for (int n = 0; n < set.Count[kind]; n++)
                {
                    float high = Math.Max(cells[n].Height, cells[n].Body * 1.05f);
                    if (high <= most || cells[n].Radius < 9f && cells[n].Spread < 9f)
                        continue;
                    float off = ((cells[n].Way - Foot).Length() * rule.Radius - cells[n].Radius) / half;
                    most = Math.Max(most, high * (1f - CellRule.Ease(1.6f, 2.2f, off)));
                }
            }

            return most;
        }

        // A swell for each medium and large cell, whether or not there is cloud of its own in it; and the anvils.
        private void Lay(CellRule rule, CellField air, ref Cell a, ref Cell b)
        {
            float seconds = (float)Math.Max(To - From, 1e-3), wide = 1.25f * rule.Spacing[a.Kind];
            bool same = a.Round == b.Round;
            if (SwellCount + 3 > Swells.Length)
                Array.Resize(ref Swells, Swells.Length * 2);
            Vector3 moves = same ? (b.Way - a.Way) / seconds : a.Drift;
            Swells[SwellCount++] = new Swell { At = a.Way, Moves = moves, Radius = wide, More = a.Even, MoreGrows = ((same ? b.Even : 0f) - a.Even) / seconds, Stretch = 1f };
            if (!same)
                Swells[SwellCount++] = new Swell { At = b.Way - b.Drift * seconds, Moves = b.Drift, Radius = wide, More = 0f, MoreGrows = b.Even / seconds, Stretch = 1f };

            // Where it rains the base hangs lower: the air under it is cold and damp.
            if (a.Rain > 0.02f)
                Swells[SwellCount++] = new Swell { At = a.Way, Moves = moves, Radius = 1.3f * a.Radius, RadiusGrows = same ? 1.3f * (b.Radius - a.Radius) / seconds : -1.3f * a.Radius / seconds, Top = 0.035f * rule.Depth * a.Rain, Stretch = 0f };

            if (a.Kind != 2)
                return;

            // Only the current tower can supply a shoulder. A remnant can
            // still have a nonzero Core from the previous interval's pacing.
            AnvilShape ownA = rule.DrawAnvil(ref a), ownB = rule.DrawAnvil(ref b);
            AnvilShape leftA = a.LeftAnvil, leftB = b.LeftAnvil;
            leftA.Core = leftB.Core = 0f;
            // At a round boundary the old cap becomes the new cell's remnant.
            if (same)
            {
                Hang(rule, air, ref ownA, ref ownB, seconds);
                Hang(rule, air, ref leftA, ref leftB, seconds);
            }
            else
            {
                AnvilShape none = default(AnvilShape);
                Hang(rule, air, ref ownA, ref leftB, seconds);
                Hang(rule, air, ref leftA, ref none, seconds);
                Hang(rule, air, ref none, ref ownB, seconds);
            }
        }

        // One anvil from what it is at the beginning of the interval to what it is at its end. One that is not there at one end takes its place there from the other, the wind carrying it.
        private void Hang(CellRule rule, CellField air, ref AnvilShape x, ref AnvilShape y, float seconds)
        {
            if (x.Amount <= 1e-3f && y.Amount <= 1e-3f)
                return;
            // (Its place and size are known at an end where there is none of it yet or no more, if it is in reach there: CellRule.Anvil.)
            bool atX = x.Radius > 0f, atY = y.Radius > 0f;
            if (!atX && !atY)
                return;
            if (AnvilCount == Anvils.Length)
                Array.Resize(ref Anvils, Anvils.Length * 2);
            ref AnvilShape one = ref atX ? ref x : ref y;
            bool both = atX && atY;
            Vector3 moves = both ? (y.Way - x.Way) / seconds : air.Transport(one.Way, 2) / rule.Radius;
            Anvils[AnvilCount++] = new Swell
            {
                At = atX ? x.Way : Vector3.Normalize(y.Way - moves * seconds), Moves = moves, Along = one.Along, Stretch = one.Stretch,
                AlongGrows = both ? (y.Along - x.Along) / seconds : Vector3.Zero,
                StretchGrows = both ? (y.Stretch - x.Stretch) / seconds : 0f,
                Radius = one.Radius, RadiusGrows = both ? (y.Radius - x.Radius) / seconds : 0f,
                More = x.Amount, MoreGrows = (y.Amount - x.Amount) / seconds,
                Top = one.Top, TopGrows = both ? (y.Top - x.Top) / seconds : 0f,
                Core = x.Core, CoreGrows = (y.Core - x.Core) / seconds,
                Old = one.Old, OldGrows = both ? (y.Old - x.Old) / seconds : 0f,
            };
        }

        private void Join(CellRule rule, CellField air, CellField later, int kind, int first, int end, float above, int part)
        {
            if (first == end)
                return;
            ref Dome[] into = ref _parts[part];
            ref int made = ref _made[part];
            // Domes resets every entry up to the count it returns. Ignore the rest, as between cells.
            Dome[] a = _fromDomes[part] ?? (_fromDomes[part] = new Dome[CellRule.DomesMost]);
            Dome[] b = _toDomes[part] ?? (_toDomes[part] = new Dome[CellRule.DomesMost]);
            float seconds = (float)Math.Max(To - From, 1e-3);
            int per = CellRule.DomesOf(kind);
            if (into == null)
                into = new Dome[16384];
            for (int i = first; i < end; i++)
            {
                ref Cell one = ref A.Cells[kind][i];
                ref Cell two = ref B.Cells[kind][i];
                if (one.Round != two.Round)
                {
                    one.Drift = air.Transport(one.Way, kind) / rule.Radius;
                    two.Drift = later.Transport(two.Way, kind) / rule.Radius;
                }
                if (one.Radius < 9f && two.Radius < 9f && one.Spread < 9f && two.Spread < 9f)
                    continue;
                // (A dome under about three points of the screen across is left out, fading as it gets there.)
                float least = 0.0018f * (float)Math.Sqrt((one.Way - Foot).LengthSquared() * rule.Radius * rule.Radius + above * above);
                if (made + 2 * per > into.Length)
                    Array.Resize(ref into, into.Length * 2);
                // (A ball is drawn only where the maps' spots are no wider than its half: they are a two hundredth of the distance wide at the least.)
                // (The small bumps that are only seen from near come last: where there are none of them, what the arrays hold there is another cell's.)
                float nextLeast = one.Round == two.Round ? least : 0.0018f * (float)Math.Sqrt((two.Way - Foot).LengthSquared() * rule.Radius * rule.Radius + above * above);
                int manyA = rule.Domes(ref one, least, 2.4f * least, a), manyB = rule.Domes(ref two, nextLeast, 2.4f * nextLeast, b), many = Math.Max(manyA, manyB);
                if (one.Round == two.Round)
                {
                    for (int n = 0; n < many; n++)
                    {
                        bool atA = n < manyA && a[n].Radius > 0f, atB = n < manyB && b[n].Radius > 0f;
                        if (!atA && !atB)
                            continue;
                        // (One that is too small at one of the two moments takes its place and height there from the other.)
                        Dome d = atA ? a[n] : b[n];
                        Vector3 at = atA ? a[n].At : b[n].At - (two.Way - one.Way), then = atB ? b[n].At : a[n].At + (two.Way - one.Way);
                        float high = atA ? a[n].Height : b[n].Height, highThen = atB ? b[n].Height : high;
                        d.At = at;
                        d.Moves = (then - at) / seconds;
                        d.Radius = atA ? a[n].Radius : 0f;
                        d.RadiusGrows = ((atB ? b[n].Radius : 0f) - d.Radius) / seconds;
                        d.Height = high;
                        d.HeightGrows = (highThen - high) / seconds;
                        if (d.Ball < 0.5f)
                            d.Reach = ((atB ? b[n].Rain : d.Rain) - d.Rain) / seconds;
                        into[made++] = d;
                    }

                    continue;
                }

                // One cell's time is up within the interval and the patch's next begins: each is a straight line, which the clamp at nothing in the vertex shader cuts off at that moment.
                float left = (float)Math.Max(one.Ends - From, 0.05), lived = (float)Math.Max(To - two.Born, 0.05);
                for (int n = 0; n < many; n++)
                {
                    if (n < manyA && a[n].Radius > 0f)
                    {
                        Dome d = a[n];
                        d.Moves = one.Drift;
                        d.RadiusGrows = -d.Radius / left;
                        if (d.Ball < 0.5f)
                            d.Reach = -d.Rain / left;
                        into[made++] = d;
                    }

                    if (n < manyB && b[n].Radius > 0f)
                    {
                        Dome d = b[n];
                        d.At -= two.Drift * seconds;
                        d.Moves = two.Drift;
                        d.RadiusGrows = d.Radius / lived;
                        d.Radius -= d.RadiusGrows * seconds;
                        if (d.Ball < 0.5f)
                        {
                            d.Reach = d.Rain / lived;
                            d.Rain -= d.Reach * seconds;
                        }
                        into[made++] = d;
                    }
                }
            }
        }
    }
}
