using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where the showers of the whole planet stand: a map as fine as the conditions', of how hard it rains out of the cells over each
    /// piece of country. The cells are the same as are drawn, by the same rule from the same seed, clock and conditions, but all the
    /// way round the planet and whatever the camera looks at: so what lies on the ground (GroundRecord) does not go by where the
    /// camera is. Whoever asks for the rain at a place too far off to be drawn is told by it too (CloudAsk).
    ///
    /// One worker at a time, and no oftener than once a second of the player's. A finished map is given out whole and never changed
    /// afterwards. Each is of a round moment of the weather's clock, every thirtieth second, and not of the moment when there was
    /// time to make it. Nothing of it is saved: a world loaded again has the same showers.
    /// </summary>
    internal static class CloudShowers
    {
        public const int Wide = Conditions.Wide, Tall = Conditions.Tall;
        private const double Step = 30.0;           // seconds of the weather's clock from one map to the next

        // How wide a cell's shower is against the cell (measured against the showers as they are drawn, over the same country).
        private const float Wet = 0.95f;

        // The most cells of one size that are worked out. (Only with cells set very small on a very large planet would there be more, and then the spots of the map are many clouds wide: the large ones alone say where it showers.)
        private const int CellsMost = 1200000;

        /// <summary>One finished map. Nothing in it is changed after it has been given out.</summary>
        internal sealed class Map
        {
            public readonly float[] Rain = new float[Wide * Tall];      // 0 to 1: how hard, on the average over that piece of country
            public long Key;
            public ulong Seed;
            public double Clock;                    // the moment it is of
            public float Low, Depth, Size, Life, Rains, Breaks, Storms;      // (Rains, Breaks, Storms: the owner's "Rain and snow" and "Broken tops" and what "Thunderstorms" comes to, which the cells go by: CellRule)
            public int Showers;                     // how many cells rain

            internal bool SamePlace(ConditionsView view) => Key == view.Key && Seed == view.Seed && Low == view.LowGround;
        }

        private static readonly object Gate = new object();     // held for a moment, where a map is given out or everything is let go
        private static readonly object Making = new object();   // held by whoever is making one: what it works with is below
        private static CellRule _rule;
        private static Map _ruleFor;                // (its Seed, Low, Depth, Size and Life: what the rule was made of)
        private static CellField _field;
        private static CellSet _set;

        private static Map _now;
        private static Task _work;
        private static long _began;                 // Stopwatch ticks, when the last one was begun
        private static int _generation;             // a map begun under another number is not given out: what it was for has been let go

        /// <summary>For the checks: a map that is wanted and not there is made on the spot by whoever asks.</summary>
        internal static bool AtOnce;

        /// <summary>For the menu and the checks: how long the last one took, seconds (with the waiting it did, on two threads or more).</summary>
        public static double TookMs;

        /// <summary>The newest map, or null.</summary>
        public static Map Now => Volatile.Read(ref _now);

        private static double Moment(double clock) => Math.Floor(clock / Step) * Step;

        /// <summary>Game thread, every update: sees to it that there is a map of about now while the weather runs, and none otherwise.</summary>
        public static void Update()
        {
            if (_work != null && !_work.IsCompleted)
                return;
            double since = (Stopwatch.GetTimestamp() - _began) / (double)Stopwatch.Frequency;
            if (since < 1.0)
                return;
            using (ConditionsView view = Conditions.Take())
            {
                if (!view.Weather)
                {
                    // (No air here, or no model yet.)
                    if (_now != null)
                        Clear();
                    return;
                }

                Map now = _now;
                if (now != null && now.SamePlace(view) && now.Depth == view.Depth && now.Rains == Resolved.Now.ModelRain && now.Breaks == Resolved.Now.ModelBreaks && now.Storms == CellRule.StormsOf(Resolved.Now.ModelInstability) && now.Clock == Moment(view.Clock) || since < (view.LowGround > 250000f ? 2.0 : 1.0))
                    return;
            }

            if (Faults.Holds(Faults.Showers))
                return;
            _began = Stopwatch.GetTimestamp();
            int generation = _generation;
            _work = Task.Factory.StartNew(() =>
            {
                try
                {
                    Faults.Trip(Faults.Showers);
                    using (ConditionsView view = Conditions.Take())
                        if (view.Weather)
                            Give(Make(view), generation);
                }
                catch (Exception ex)
                {
                    if (Volatile.Read(ref _generation) == generation)
                        Plugin.Log("The map of the planet's showers stopped. " + Faults.Stop(Faults.Showers, ex) + " " + ex);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private static void Give(Map made, int generation)
        {
            lock (Gate)
                if (_generation == generation)
                    Volatile.Write(ref _now, made);
        }

        /// <summary>The map for whoever goes over the whole planet: of the planet of a view of the conditions and of about its moment. Null: there is none (yet). Any thread but the one that draws.</summary>
        public static Map For(ConditionsView view)
        {
            Map now = Now;
            bool good = now != null && now.SamePlace(view);
            if (AtOnce && view.Weather && (!good || now.Clock != Moment(view.Clock)))
            {
                int generation = _generation;
                Give(now = Make(view), generation);
                good = true;
            }

            return good ? now : null;
        }

        /// <summary>How hard it rains out of the cells round a place, 0 to 1, on the average over some hundreds of metres. 0 while there is no map. Any thread.</summary>
        public static float At(ConditionsView view, Vector3 way)
        {
            Map now = Now;
            return now == null || !now.SamePlace(view) ? 0f : On(now, way);
        }

        /// <summary>The same of one map: between the middles of its four nearest spots.</summary>
        internal static float On(Map now, Vector3 way)
        {
            double lon = Math.Atan2(way.Z, way.X) / (2.0 * Math.PI) + 0.5, lat = 0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI;
            float x = (float)(lon * Wide - 0.5), y = (float)(lat * Tall - 0.5);
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float fx = x - x0, fy = y - y0;
            int a = (x0 + Wide) & (Wide - 1), b = (x0 + 1) & (Wide - 1), up = Math.Max(y0, 0) * Wide, down = Math.Min(y0 + 1, Tall - 1) * Wide;
            float[] rain = now.Rain;
            return (rain[up + a] * (1f - fx) + rain[up + b] * fx) * (1f - fy) + (rain[down + a] * (1f - fx) + rain[down + b] * fx) * fy;
        }

        /// <summary>Works one out: on the worker, or for a check on its own thread.</summary>
        internal static Map Make(ConditionsView view)
        {
            lock (Making)
            {
                long began = Stopwatch.GetTimestamp();
                Resolved use = Resolved.Now;
                var made = new Map
                {
                    Key = view.Key, Seed = view.Seed, Clock = Moment(view.Clock), Low = view.LowGround, Depth = view.Depth,
                    // (As CloudCells.Step has them.)
                    Size = MathHelper.Clamp(use.WxCellSize, 0.25f, 4f), Life = MathHelper.Clamp(use.WxCellLife, 0.1f, 10f), Rains = use.ModelRain, Breaks = use.ModelBreaks, Storms = CellRule.StormsOf(use.ModelInstability),
                };
                // (Taken to hand once: Clear can let go of them while this is at work.)
                Map was = _ruleFor;
                CellRule rule = _rule;
                if (rule == null || was == null || was.Seed != made.Seed || was.Low != made.Low || was.Depth != made.Depth || was.Size != made.Size || was.Life != made.Life)
                {
                    _rule = rule = new CellRule(made.Low, made.Depth, (uint)(made.Seed ^ (made.Seed >> 32)), made.Size, made.Life);
                    _ruleFor = made;
                }

                if (rule.Rains != made.Rains || rule.Breaks != made.Breaks)
                    _rule = rule = rule.Raining(made.Rains, made.Breaks);
                if (rule.Storms != made.Storms)
                    _rule = rule = rule.Storming(made.Storms);
                CellField field = _field ?? new CellField();
                CellSet set = _set ?? new CellSet();
                _field = field;
                _set = set;

                // (The conditions of that round moment, from the same two steps of the model. This view is only looked through: the caller's holds the steps.)
                double from = view.Old.Clock, to = view.New.Clock;
                float share = to > from ? (float)MathHelper.Clamp((made.Clock - from) / (to - from), 0.0, 1.0) : 0f;
                field.Make(new ConditionsView(view.Old, view.New, share, made.Clock, view.Rate), made.Clock);

                // (All the way round: cells are drawn narrower from six tenths of the reach on, and the far side is two radii off. None of the small ones: they never rain.)
                float all = 4f * rule.Radius;
                rule.Find(field, Vector3.Up, new[] { 1f, rule.Patches(1) > CellsMost ? 1f : all, all }, set);
                for (int kind = 1; kind < 3; kind++)
                    for (int n = 0; n < set.Count[kind]; n++)
                        Lay(ref set.Cells[kind][n], rule.Radius, made);
                TookMs = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                return made;
            }
        }

        /// <summary>For the checks: the cells that rain, as the last map was made of them.</summary>
        internal static List<Cell> RainingNow()
        {
            var all = new List<Cell>();
            lock (Making)
                for (int kind = 1; kind < 3 && _set != null; kind++)
                    for (int n = 0; n < _set.Count[kind]; n++)
                        if (_set.Cells[kind][n].Rain > 0.01f)
                            all.Add(_set.Cells[kind][n]);
            return all;
        }

        // One cell's shower laid on the map: a round patch as large as the ground it rains on, each spot by how much of it lies in that, and in all no more water than falls.
        private static void Lay(ref Cell one, float radius, Map into)
        {
            if (one.Rain <= 0.01f || one.Radius < 1f)
                return;
            into.Showers++;
            // (It rains out of its base, as wide as that is: CloudFalls.)
            float far = Wet * one.Radius;
            Vector3 way = one.Way;
            float tall = MathHelper.Pi * radius / Tall, reach = far + 0.5f * tall, water = MathHelper.Pi * far * far;
            double lat = Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)), lon = Math.Atan2(way.Z, way.X);
            float row = (float)((0.5 - lat / Math.PI) * Tall - 0.5), column = (float)((lon / (2.0 * Math.PI) + 0.5) * Wide - 0.5);
            int first = Math.Max((int)Math.Ceiling(row - reach / tall), 0), last = Math.Min((int)Math.Floor(row + reach / tall), Tall - 1);
            float total = 0f;
            for (int pass = 0; pass < 2; pass++)
            {
                // (First how much ground its spots come to; then the rain, less where they come to more than it has.)
                float by = pass == 0 ? 0f : one.Rain * Math.Min(1f, water / total);
                for (int y = first; y <= last; y++)
                {
                    double latY = (0.5 - (y + 0.5) / Tall) * Math.PI;
                    float flat = (float)Math.Cos(latY), up = (float)Math.Sin(latY), wide = 2f * MathHelper.Pi * radius * flat / Wide, area = wide * tall;
                    // (How many columns to either side: all of them round a pole.)
                    int along = reach > 1.5f * radius * flat ? Wide / 2 : Math.Min((int)(1.2f * reach / wide) + 1, Wide / 2), middle = (int)Math.Round(column);
                    for (int n = -along; n < along + (along < Wide / 2 ? 1 : 0); n++)
                    {
                        int x = (middle + n + 2 * Wide) & (Wide - 1);
                        double lonX = ((x + 0.5) / Wide - 0.5) * 2.0 * Math.PI;
                        var spot = new Vector3(flat * (float)Math.Cos(lonX), up, flat * (float)Math.Sin(lonX));
                        float share = Math.Min((far - (spot - way).Length() * radius) / tall + 0.5f, 1f);
                        if (share <= 0f)
                            continue;
                        if (pass == 0)
                            total += share * area;
                        else
                            into.Rain[x + y * Wide] = Math.Min(into.Rain[x + y * Wide] + by * share, 1f);
                    }
                }

                if (total > 0f)
                    continue;
                // (A shower much smaller than a spot, between the middles of four: all of it on the nearest.)
                int nearY = MathHelper.Clamp((int)Math.Round(row), 0, Tall - 1), nearX = ((int)Math.Round(column) + Wide) & (Wide - 1);
                float ground = 2f * MathHelper.Pi * radius * (float)Math.Cos((0.5 - (nearY + 0.5) / Tall) * Math.PI) / Wide * tall;
                into.Rain[nearX + nearY * Wide] = Math.Min(into.Rain[nearX + nearY * Wide] + one.Rain * Math.Min(water / Math.Max(ground, 1f), 1f), 1f);
                return;
            }
        }

        /// <summary>Lets go of everything: the new weather is off, the planet has no weather, or the plugin is being unloaded. (A worker that is at it ends by itself within a fraction of a second, and what it made is not given out.)</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                _generation++;
                _now = null;
            }

            // (What a worker that is still at it holds, it goes on with; the next one makes its own.)
            _rule = null;
            _ruleFor = null;
            _field = null;
            _set = null;
        }
    }
}
