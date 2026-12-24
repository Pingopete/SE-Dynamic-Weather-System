using System;
using System.Collections.Generic;

namespace WeatherSurfaces
{
    /// <summary>
    /// How much there is to draw on each square of the cloud maps: the widths of the domes over it, added up in sixteen strips
    /// from west to east, for the lower and the upper half of its heights. The cells' worker works it out with the domes
    /// (CloudInterval.Weigh); how wide a rim they are drawn with is put in only when a square is begun. By it a square is cut
    /// into pieces that cost about the same. It says how the work is shared out over the frames, and nothing about the picture.
    /// </summary>
    internal sealed class MapLoads
    {
        internal const int Levels = 5, Halves = 2, Strips = 16;

        // For each square, half and strip: how many columns of cloud, their widths added up (metres), those squared (square metres), and the ground that the balls take with their own rims (square metres).
        internal readonly float[] Count = new float[Levels * Halves * Strips], Wide = new float[Levels * Halves * Strips], Wide2 = new float[Levels * Halves * Strips], Balls = new float[Levels * Halves * Strips];

        internal void Clear()
        {
            Array.Clear(Count, 0, Count.Length);
            Array.Clear(Wide, 0, Wide.Length);
            Array.Clear(Wide2, 0, Wide2.Length);
            Array.Clear(Balls, 0, Balls.Length);
        }

        internal void Copy(MapLoads from)
        {
            Array.Copy(from.Count, Count, Count.Length);
            Array.Copy(from.Wide, Wide, Wide.Length);
            Array.Copy(from.Wide2, Wide2, Wide2.Length);
            Array.Copy(from.Balls, Balls, Balls.Length);
        }

        /// <summary>The ground that is drawn over on each strip of a square, square metres, with a rim of `rim` metres round every column.</summary>
        internal void Ground(int level, int half, float rim, float halfWidth, float[] into)
        {
            int at = (level * Halves + half) * Strips;
            double count = 0, wide = 0;
            for (int n = 0; n < Strips; n++)
            {
                count += Count[at + n];
                wide += Wide[at + n];
            }

            // (What is drawn round a dome lies on its neighbours' strips too: each strip takes the mean of as many as a dome is wide. At the ends the strip there stands for what lies past it.)
            float strip = 2f * halfWidth / Strips;
            int reach = count > 0 ? (int)Math.Min(0.5 * (wide / count + 2f * rim) / strip + 0.5, Strips) : 0;
            for (int n = 0; n < Strips; n++)
            {
                double sum = 0;
                for (int k = n - reach; k <= n + reach; k++)
                {
                    int m = at + Math.Max(0, Math.Min(Strips - 1, k));
                    sum += Wide2[m] + 4.0 * rim * Wide[m] + 4.0 * rim * rim * Count[m] + Balls[m];
                }

                into[n] = (float)(sum / (2 * reach + 1));
            }
        }
    }

    /// <summary>
    /// When each square of the cloud maps is drawn again, and in what pieces (CloudMaps.Run does the drawing). One square at a
    /// time, all of it for one moment, off to the side; it is shown when the last piece is there. Which square is next goes by how
    /// old each has got on the weather's clock against how old it may get: a square with spots twice as wide twice as old, so that a
    /// cloud grows by the same small share of a spot in each. No frame is given more than Most, late or not: at a high time speed or
    /// with few frames a second the squares get older instead. (Until 23 December 2026 they took turns of eight frames, whole.)
    ///
    /// Nothing here draws or knows the device, so that a minute of it can be tried without either (CloudMapWork.Check.cs).
    /// </summary>
    internal sealed partial class MapWork
    {
        internal enum Kind { Rim, Lay, Near, Show }

        internal struct Step
        {
            public Kind Kind;
            public int Half;            // the lower heights or the upper
            public int Left, Right;     // which part of the square's width, texels
            public bool First;          // the first piece of its kind in this half: what it draws into is cleared
            public float Ms, Spots;     // what it should cost; millions of spots drawn over
        }

        internal const int Levels = MapLoads.Levels, Texels = 512;

        /// <summary>How old, on the weather's clock, the innermost square gets before it is begun again, seconds. In that time a dome grows a metre or two, against spots of 12.5 m.</summary>
        internal const double FineAge = 0.175;

        /// <summary>What one piece should cost at the most, and what all of them in a frame, milliseconds on the graphics card these were measured on (an RTX 5080). Late: when a square is half as old again as it may be, or has to be drawn anew.</summary>
        internal const float Piece = 0.5f, Least = 0.5f, Most = 1.0f, Late = 1.6f;

        // What a million spots cost in each square, milliseconds. Worked out: the owner's recordings of 21 and 23 December (the innermost 2.2 ms with a rim of 131.6 m and 34 with 1249, the next 1.9 and 19.6, then 1.2 and
        // 4.6, 0.8 and 1.8, 0.35 and 0.96) over the area sum of Ground for a made-up sky of heaps like theirs (falls-check -Parts maps); the dearer of the two in each.
        internal static readonly float[] PerMillion = { 0.55f, 0.38f, 0.4f, 0.34f, 0.27f };
        // The corners of ninety thousand domes, for each piece (guessed); laying the wide rim down in one half; and bringing a finished square over with its sheets and its blocks (measured: 0.3, with the copy guessed at 0.1).
        internal const float Corners = 0.05f, LayMs = 0.08f, ShowMs = 0.4f;

        /// <summary>Checks alone: how many times as dear everything is taken to be, so that a sky with few domes is cut into as many pieces as a full one.</summary>
        internal static float TestDear = 1f;

        internal static double Age(int level) => FineAge * (1 << level);

        // ---- the squares ----

        private struct Of
        {
            public double Begun;        // the weather's clock when its last drawing was begun
            public int Since, Every;    // frames since then, and between the two before
            public float Ms;            // what it cost, all its pieces
        }

        private readonly Of[] _of = new Of[Levels];
        private readonly float[] _strips = new float[MapLoads.Strips];

        /// <summary>The square that is being drawn, or -1; its pieces and the next of them.</summary>
        internal int Level = -1, At;
        internal readonly List<Step> Steps = new List<Step>();
        private readonly List<Step> _peek = new List<Step>();
        internal int Dropped, Shown;

        internal bool Busy => Level >= 0;

        /// <summary>Lets go of what is half drawn.</summary>
        internal void Drop()
        {
            if (Level >= 0)
                Dropped++;
            Level = -1;
            At = 0;
            Steps.Clear();
        }

        internal void Reset()
        {
            Drop();
            Array.Clear(_of, 0, Levels);
            Dropped = Shown = 0;
        }

        /// <summary>A square has been drawn in one go for this moment.</summary>
        internal void Whole(int level, double clock)
        {
            _of[level].Begun = clock;
            _of[level].Since = 0;
        }

        internal void Frame()
        {
            for (int k = 0; k < Levels; k++)
                if (_of[k].Since < 1 << 20)
                    _of[k].Since++;
        }

        /// <summary>
        /// How pressing a square is: 1 and over, it is due. `needs`: 0 nothing but its age, 1 it would come out a little otherwise now though the clock stands (then it goes by the player's time),
        /// 2 it is wrong as it is. `off`: how far the camera is from its middle, as a share of its half width.
        /// </summary>
        internal double Pressing(int level, double clock, double dt, int needs, double off)
        {
            double due = dt > 0 ? (clock - _of[level].Begun) / Age(level) : 0;
            if (needs == 1)
                due = Math.Max(due, _of[level].Since * 0.0125 / Age(level));
            else if (needs == 2)
                due = Math.Max(due, 2 + 0.01 * _of[level].Since);
            // (Its place moves on by a thirty-second of its half width at the least: CloudMaps.Place.)
            if (off > 1.0 / 32)
                due = Math.Max(due, off * 16);
            return due;
        }

        /// <summary>The square that is due and the most pressing, or -1.</summary>
        internal int Next(double clock, double dt, int[] needs, double[] off, out double pressing)
        {
            int best = -1;
            pressing = 0;
            double most = 0;
            for (int k = 0; k < Levels; k++)
                pressing = Math.Max(pressing, Pressing(k, clock, dt, needs[k], off[k]));
            // (With the clock so fast that all of them are many times too old, the wide ones no longer wait sixteen times as long as the innermost but only four times: a cloud's whole life can pass in a second there.)
            double even = Math.Max(0, Math.Min(1, (Math.Log(Math.Max(pressing, 1), 2) - 3) / 3)) * 0.5;
            for (int k = 0; k < Levels; k++)
            {
                double one = Pressing(k, clock, dt, needs[k], off[k]);
                if (one >= 1 && one * Math.Pow(2, even * k) > most)
                {
                    most = one * Math.Pow(2, even * k);
                    best = k;
                }
            }

            return best;
        }

        /// <summary>What may be spent this frame, milliseconds: as much as keeps the squares as young as they should be, spread evenly.</summary>
        internal float Allowance(double dt, double pressing)
        {
            if (pressing > 1.5)
                return Late;
            double needed = 0;
            for (int k = 0; k < Levels; k++)
                needed += _of[k].Ms * Math.Min(dt / Age(k), 1);
            // (With few frames a second there is less time to share them out over, and a frame bears a little more.)
            return (float)Math.Max(Least, Math.Min(Most * Math.Max(1, Math.Min(dt / 0.02, 1.5)), 1.3 * needed));
        }

        /// <summary>Begins a square. Gives how far ahead of the clock it should be drawn for, the weather's seconds: to the middle of the time it will be shown.</summary>
        internal double Begin(int level, double clock, double dt, MapLoads loads, float half, float near, float wide, int rimTexels, float allowance)
        {
            Drop0();
            Level = level;
            Cut(Steps, level, loads, half, near, wide, rimTexels);
            ref Of one = ref _of[level];
            one.Ms = 0f;
            foreach (Step step in Steps)
                one.Ms += step.Ms;
            one.Every = one.Since;
            one.Begun = clock;
            one.Since = 0;
            double drawing = Math.Ceiling(one.Ms / Math.Max(allowance, 0.1f)) * dt;
            return dt > 0 ? drawing + 0.5 * Math.Max(Age(level), Math.Min(one.Every, 240) * dt) : 0.0;
        }

        private void Drop0()
        {
            Level = -1;
            At = 0;
            Steps.Clear();
        }

        /// <summary>The piece just drawn is done. True: it was the last.</summary>
        internal bool Done()
        {
            if (++At < Steps.Count)
                return false;
            Drop0();
            Shown++;
            return true;
        }

        /// <summary>What the next frame should spend on domes, milliseconds, if it is as long as this one.</summary>
        internal float Ahead(double clock, double dt, int[] needs, double[] off, MapLoads loads, float half, Func<int, float> near, Func<int, float> wide)
        {
            int due = Next(clock + dt, dt, needs, off, out double pressing), at = At;
            float allowance = Allowance(dt, pressing), spent = 0f, domes = 0f;
            List<Step> steps = Steps;
            bool other = Level < 0;
            for (;;)
            {
                if (other)
                {
                    if (due < 0)
                        return domes;
                    Cut(_peek, due, loads, half, near(due), wide(due), RimTexels(due));
                    steps = _peek;
                    at = 0;
                }

                for (; at < steps.Count; at++)
                {
                    if (spent > 0f && spent + steps[at].Ms > allowance)
                        return domes;
                    spent += steps[at].Ms;
                    if (steps[at].Kind != Kind.Show)
                        domes += steps[at].Ms;
                }

                // (Where there is room left after a square's last piece, the next is begun in the same frame. Not a third.)
                if (other)
                    return domes;
                other = true;
            }
        }

        /// <summary>How many spots a side the coarse drawing of the wide rim has.</summary>
        internal static int RimTexels(int level) => level < 2 ? 128 : 256;

        // (`half`: of the innermost square.) The pieces of a square: for each half of its heights the wide rim, coarse, if there is one; that laid down; and the domes with their narrow rim over it. Then the whole brought over.
        internal void Cut(List<Step> into, int level, MapLoads loads, float half, float near, float wide, int rimTexels)
        {
            into.Clear();
            half *= 1 << level;
            bool rim = near < wide;
            int halves = level < 2 ? 2 : 1;
            for (int h = 0; h < halves; h++)
            {
                if (rim)
                {
                    // (No dome is so low that its wide rim does not reach into the upper heights.)
                    loads.Ground(level, 0, wide, half, _strips);
                    Strips(into, Kind.Rim, h, level, half, rimTexels);
                    into.Add(new Step { Kind = Kind.Lay, Half = h, Right = Texels, First = true, Ms = LayMs });
                }

                loads.Ground(level, h, near, half, _strips);
                Strips(into, Kind.Near, h, level, half, Texels);
            }

            into.Add(new Step { Kind = Kind.Show, Ms = ShowMs });
        }

        private void Strips(List<Step> into, Kind kind, int h, int level, float half, int texels)
        {
            const int wide = Texels / MapLoads.Strips;
            float spot = 2f * half / texels, per = 1e-6f * TestDear / (spot * spot);
            int least = Texels / texels * 2;        // (no piece narrower than two spots of what it is drawn into)
            float spots = 0f;
            int left = 0;
            bool first = true;
            for (int n = 0; n < MapLoads.Strips; n++)
            {
                float here = _strips[n] * per;
                // (A strip that is too much by itself is cut up evenly.)
                int parts = Math.Max(1, Math.Min(wide / least, (int)Math.Ceiling(here * PerMillion[level] / (Piece - Corners))));
                for (int p = 0; p < parts; p++)
                {
                    float one = here / parts;
                    if (spots > 0f && (spots + one) * PerMillion[level] + Corners > Piece)
                    {
                        int to = (n * wide + p * wide / parts) / least * least;
                        if (to > left)
                        {
                            into.Add(new Step { Kind = kind, Half = h, Left = left, Right = to, First = first, Ms = Corners + spots * PerMillion[level], Spots = spots });
                            left = to;
                            first = false;
                            spots = 0f;
                        }
                    }

                    spots += one;
                }
            }

            into.Add(new Step { Kind = kind, Half = h, Left = left, Right = Texels, First = first, Ms = Corners + spots * PerMillion[level], Spots = spots });
        }
    }
}
