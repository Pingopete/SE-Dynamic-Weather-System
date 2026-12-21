using System;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The light from all round, by lattices (LightLattice.cs): how much of a frame's asking may be work that could wait, by what the card is found to take over it.
    //
    // Points that know nothing yet, what lies between them, and lattices that are not ready are asked at the full count of points a frame, as ever (MayWait says which).
    // All else, the later goes that make an answer finer and the following of the sun, is given so many milliseconds of the card a frame (Told.WaitMs) and no more.
    // What a point costs differs tenfold from lattice to lattice, so each lattice has its own figure, learnt from the card's clock: the time of each frame's asking is
    // asked for with the work and read some frames later, never waited for, and shared out among the lattices that were asked in that frame.
    //
    // It is a forecast, not a chase: how many points are given does not change what one costs, so an answer that comes late moves the figure the same way as one that
    // comes at once, and nothing swings. With no answers (the clock refused, or none for some seconds) a point is taken to cost no less than Pace.Stock, and the allowance is
    // one count of points, the same every frame.
    internal static partial class LightLattice
    {
        internal static class Pace
        {
            /// <summary>What a point is taken to cost where nothing is known, ms: the middle of what the owner's card took in the recorded flights (80 to 310 ms for a million).</summary>
            public const float Stock = 2e-4f;
            public const float Least = 2e-5f, Most = 2e-2f;
            /// <summary>How far one answer moves a figure towards itself: up, and down. (Up sooner: a point taken for dearer than it is only makes the work slower.)</summary>
            public const float Up = 0.3f, Down = 0.15f;
            /// <summary>Frames of asking without an answer after which what was learnt is no longer taken to be under Stock.</summary>
            public const int Stale = 240;

            /// <summary>
            /// What a point of a lattice is taken to cost: its own figure; or, not yet heard of, twice its kind's or twice Stock (it is asked gingerly until the card has
            /// said something of it); without answers never under Stock.
            /// </summary>
            public static float Of(float own, float kind, bool answered)
            {
                if (!answered)
                    return Math.Max(own > 0f ? own : kind > 0f ? kind : Stock, Stock);
                return own > 0f ? own : 2f * (kind > 0f ? kind : Stock);
            }

            /// <summary>How many points of work that may wait go into `ms` of the card: never fewer than `least`, never more than `most`.</summary>
            public static int Points(float ms, float cost, int least, int most)
            {
                double fit = ms / Math.Max(cost, Least);
                return Math.Max(Math.Min(fit >= most ? most : (int)fit, most), Math.Min(least, most));
            }

            /// <summary>
            /// One frame's answer: `ms` for points[k] of each of `count` lattices, taken to cost costs[k] each. Every one of them is moved by the same share towards what
            /// explains the answer; frames with other lattices in them tell them apart. `heard`: two numbers for each lattice, how far out the last two answers
            /// it was in were. Of those and this one the middle one counts, so a single frame in which the card was kept waiting says nothing, and no answer counts
            /// for more than four times what was thought or less than a quarter.
            /// </summary>
            public static void Learn(float ms, int count, float[] points, float[] costs, float[] heard)
            {
                double thought = 0.0;
                for (int k = 0; k < count; k++)
                    thought += (double)points[k] * costs[k];
                if (thought <= 0.0 || !(ms >= 0f))
                    return;
                float out_ = (float)Math.Max(Math.Min(ms / thought, 4.0), 0.25);
                for (int k = 0; k < count; k++)
                {
                    float a = heard[2 * k], b = heard[2 * k + 1];
                    // (The first answer a lattice is in counts as it is: there is nothing to hold it against.)
                    float middle = a <= 0f ? out_ : b <= 0f ? Math.Min(a, out_) + (Math.Max(a, out_) - Math.Min(a, out_)) * 0.5f : Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), out_));
                    float by = 1f + (middle > 1f ? Up : Down) * (middle - 1f);
                    costs[k] = Math.Max(Math.Min(costs[k] * by, Most), Least);
                    // (Kept as how far out the figure is now that it has been moved: an answer says how far out it was when it came.)
                    heard[2 * k + 1] = a / by;
                    heard[2 * k] = out_ / by;
                }
            }
        }

        /// <summary>For the check: with this off the card's clock is not asked, as where it gives no answer.</summary>
        internal static bool Timers = true;

        /// <summary>For the check: the points asked in the last frame, as the count goes (each lot with its 64 over), and those of them that were work that could wait.</summary>
        internal static int LastSpent, LastWaited;
        internal static float LastAnswer => _answer;

        // What the card answers for a stretch: how many of its clock's ticks make a second, and whether the clock jumped. (Sixteen bytes: see GpuTime.Span.)
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 16)]
        private struct Span
        {
            public long Frequency;
            public int Disjoint;
            public int Spare;
        }

        // One frame's asking, timed: asked with the work, read when the card has answered.
        private sealed class Timed
        {
            public Query Whole, From, To;
            public bool Out;                            // asked, and not answered yet
            public int Age, Count;
            public readonly Field[] Who = new Field[Fields];
            public readonly float[] Points = new float[Fields];
        }

        private const int Clocks = 8;
        private static readonly Timed[] Clock = new Timed[Clocks];
        private static Timed _timing;                   // the one this frame's asking is timed with, or none
        private static bool _clockRefused;
        private static int _unanswered = Pace.Stale;    // frames of asking since the last answer
        private static readonly float[] KindCost = new float[4];        // what a point costs, by kind (KindOf): the land's fine and wide lattice, a grid's
        private static readonly float[] Spent = new float[Fields];      // points asked of each lattice this frame, as the count goes
        private static readonly float[] Costs = new float[Fields], Heards = new float[Fields * 2];
        private static float _answer = -1f;             // the last answer, ms (for the trace)

        private static bool Answered => _unanswered < Pace.Stale;

        private static int KindOf(int f) => (f / 2 == Land ? 0 : 2) + f % 2;

        // What a point of a kind of lattice is found to cost; of a kind not heard of yet, the mean of the kinds that are (how fast the card is, at least); else nought.
        private static float KindFigure(int kind)
        {
            if (KindCost[kind] > 0f)
                return KindCost[kind];
            float sum = 0f;
            int known = 0;
            foreach (float one in KindCost)
            {
                sum += one;
                known += one > 0f ? 1 : 0;
            }

            return known > 0 ? sum / known : 0f;
        }

        private static float CostOf(Field field, int f) => Pace.Of(field.Cost, KindFigure(KindOf(f)), Answered);

        // Before the frame's work: the answers that are in are learnt from, and a clock is taken for this frame if one is free.
        private static void TimeOpen(Device device)
        {
            _timing = null;
            Array.Clear(Spent, 0, Fields);
            if (!Timers || _clockRefused)
                return;
            try
            {
                DeviceContext immediate = device.ImmediateContext;
                for (int n = 0; n < Clocks; n++)
                {
                    Timed one = Clock[n] ?? (Clock[n] = new Timed
                    {
                        Whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }),
                        From = new Query(device, new QueryDescription { Type = QueryType.Timestamp }), To = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                    });
                    if (one.Out)
                    {
                        // (Never waited for. One the card does not answer in a second is given up.)
                        if (immediate.GetData(one.Whole, AsynchronousFlags.DoNotFlush, out Span whole))
                        {
                            one.Out = false;
                            if (immediate.GetData(one.From, AsynchronousFlags.DoNotFlush, out long from) && immediate.GetData(one.To, AsynchronousFlags.DoNotFlush, out long to)
                                && whole.Disjoint == 0 && whole.Frequency > 0 && to > from && to - from < whole.Frequency)
                                Heard((float)((to - from) * 1000.0 / whole.Frequency), one);
                        }
                        else if (++one.Age > 60)
                            one.Out = false;
                    }

                    if (!one.Out && _timing == null)
                        _timing = one;
                }
            }
            catch (Exception ex)
            {
                TimeRefused(ex);
            }
        }

        private static void TimeRefused(Exception ex)
        {
            _clockRefused = true;
            _timing = null;
            LetClocks();
            Plugin.Log("Light by lattices: the graphics card's clock is not to be had (" + ex.Message + "); work that can wait goes by a fixed count of points.");
        }

        // An answer: what the lattices asked in that frame are taken to cost is moved towards it, and their kinds' figures after them.
        private static void Heard(float ms, Timed one)
        {
            int count = 0;
            for (int k = 0; k < one.Count; k++)
            {
                Field field = one.Who[k];
                // (One that has been let go since has nothing to learn.)
                if (field.Points == null || field.Z < 0)
                    continue;
                one.Who[count] = field;
                one.Points[count] = one.Points[k];
                // (As it was taken to cost when it was asked: Pace.Of.)
                Costs[count] = Pace.Of(field.Cost, KindFigure(field.Kind), true);
                Heards[2 * count] = field.HeardA;
                Heards[2 * count++ + 1] = field.HeardB;
            }

            Pace.Learn(ms, count, one.Points, Costs, Heards);
            for (int k = 0; k < count; k++)
            {
                Field field = one.Who[k];
                field.Cost = Costs[k];
                field.HeardA = Heards[2 * k];
                field.HeardB = Heards[2 * k + 1];
                KindCost[field.Kind] = KindCost[field.Kind] > 0f ? KindCost[field.Kind] + 0.5f * (Costs[k] - KindCost[field.Kind]) : Costs[k];
            }

            Array.Clear(one.Who, 0, Fields);
            if (count > 0)
            {
                _unanswered = 0;
                _answer = ms;
            }
        }

        // Handed to the card with the frame's work: its time is asked for if anything was asked.
        private static void Hand(Device device, CommandList commands)
        {
            Timed one = _timing;
            _timing = null;
            float all = 0f;
            for (int f = 0; f < Fields; f++)
                all += Spent[f];
            if (all > 0f)
                _unanswered = Math.Min(_unanswered + 1, Pace.Stale);
            if (one == null || all <= 0f)
            {
                device.ImmediateContext.ExecuteCommandList(commands, true);
                return;
            }

            bool begun = false;
            try
            {
                device.ImmediateContext.Begin(one.Whole);
                begun = true;
            }
            catch (Exception ex)
            {
                TimeRefused(ex);
            }

            device.ImmediateContext.ExecuteCommandList(commands, true);
            if (!begun)
                return;
            try
            {
                device.ImmediateContext.End(one.Whole);
                one.Count = 0;
                for (int f = 0; f < Fields; f++)
                {
                    Field field = Now[f / 2]?.Of[f % 2];
                    if (field == null || Spent[f] <= 0f)
                        continue;
                    field.Kind = KindOf(f);
                    one.Who[one.Count] = field;
                    one.Points[one.Count++] = Spent[f];
                }

                one.Age = 0;
                one.Out = true;
            }
            catch (Exception ex)
            {
                TimeRefused(ex);
            }
        }

        private static void LetClocks()
        {
            for (int n = 0; n < Clocks; n++)
            {
                Timed one = Clock[n];
                Clock[n] = null;
                if (one == null)
                    continue;
                foreach (Query query in new[] { one.Whole, one.From, one.To })
                    try { query?.Dispose(); } catch { }
            }
        }
    }
}
