using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    // For tools\store-check.ps1, which has no planet: the new weather of the made-up planet, in a made-up world. It is begun, run and
    // taken up again by the functions that do it in the game (Keep, GoThrough, Prepared, Round), but on the thread of whoever
    // asks, and by a clock that goes on only as the model works and rests. So the same thing happens every time, and at once. The
    // world's clock goes with that one, and the sun by the world's, as in the game.
    internal sealed partial class WeatherMap
    {
        private sealed class CheckClock : Timepiece
        {
            private readonly double _world = SunPath.Beside(0.0).World;     // (the check sets that as a world is loaded)
            private readonly long _began = Stopwatch.GetTimestamp();
            private long _at;

            public CheckClock()
            {
                _at = _began;
            }

            public override long Now => _at;

            public double World => _world + (_at - _began) / (double)Stopwatch.Frequency;

            public override SunClock Beside(WeatherMap weather, double present)
            {
                return new SunClock(SunPath.MadeUp, present, World, WeatherState.SkySpeed);
            }

            public override void Rest(int milliseconds)
            {
                _at += milliseconds * Stopwatch.Frequency / 1000;
            }

            public override void Stepped()
            {
                _at += Stopwatch.Frequency / 50;
            }
        }

        /// <summary>
        /// The planet is come to, as Begin comes to a real one: what the world has of its weather is taken up, or it begins. True if it
        /// was taken up. (`asked`: only whether it would be.)
        /// </summary>
        internal static bool TestCome(bool asked = false)
        {
            Resolved.Fresh();
            ulong seed = SeedNew(TestSeed);
            WeatherMap come = Keep(0L, seed, Planets.MadeUp().Sky.Radius, null);
            bool goesOn = come != null;
            if (asked)
                return goesOn;
            if (come == null)
            {
                come = new WeatherMap ();
                come.MakeUp();
                come._air = null;       // (its own thread makes the model in the game)
                come._seed = seed;
            }

            Setup();
            come._name = "Made up";
            come._time = new CheckClock();
            _now = come;
            Conditions.Clear();
            int generation = ++_generation;
            come.GoThrough(generation);
            come.Prepared(generation);
            return goesOn;
        }

        /// <summary>The weather in hand goes on, until its model has come to this moment of its clock.</summary>
        internal static void TestPassTo(double clock)
        {
            WeatherMap model = _now;
            while (model._clock < clock - 0.5)
                if (!model.Round(_generation) && !model.Turn(_generation))
                    model._time.Rest(8);
        }

        /// <summary>It goes on for so many seconds of the player's time.</summary>
        internal static void TestPass(double seconds)
        {
            WeatherMap model = _now;
            long end = model._time.Now + (long)(seconds * Stopwatch.Frequency);
            while (model._time.Now < end)
                if (!model.Round(_generation) && !model.Turn(_generation))
                    model._time.Rest(8);
        }

        /// <summary>What the world's clock stands at with the weather in hand, seconds.</summary>
        internal static double TestWorld => ((CheckClock)_now._time).World;

        internal static double TestModelClock => _now._clock;
        internal static double TestShownClock
        {
            get
            {
                using (ConditionsView view = TestView())
                    return view.Weather ? view.Clock : double.NaN;
            }
        }

        internal static float TestModelStep => _now._ordinary;
        internal static ulong TestModelSeed => _now._seed;

        /// <summary>The whole of the model's state between two steps, in a few words and a number that stands for every bit of it.</summary>
        internal static string TestState()
        {
            WeatherMap model = _now;
            lock (model.Stepping)
            {
                var state = new AirState();
                state.Take(model._air);
                using (var bytes = new MemoryStream())
                using (var to = new BinaryWriter(bytes))
                {
                    state.Write(to);
                    to.Flush();
                    return "day " + (model._clock / 86400.0).ToString("0.000", CultureInfo.InvariantCulture) + ", step " + model._air.Steps + ", " + model._air.LowCount + " lows, state " + Mark(bytes.ToArray());
                }
            }
        }

        /// <summary>Where the lows are, for telling one weather from another: the degrees north and east of each.</summary>
        internal static string TestLows()
        {
            return string.Join("  ", _now._air.Lows.Take(_now._air.LowCount).OrderByDescending(low => low.Want * low.Grown).Take(5).Select(low =>
                (MathHelper.ToDegrees((float)Math.Asin(low.At.Y))).ToString("0", CultureInfo.InvariantCulture) + "," + (MathHelper.ToDegrees((float)Math.Atan2(low.At.Z, low.At.X))).ToString("0", CultureInfo.InvariantCulture)));
        }

        private static ConditionsView TestView()
        {
            return Conditions.Take(_now._time.Now);
        }

        /// <summary>What is shown at this moment: the clock, the two steps it stands between, and a number that stands for every bit of both.</summary>
        internal static unsafe string TestShown()
        {
            string Of(Conditions step)
            {
                int cells = step.Cells.Length * sizeof(Condition), frost = step.Frost.Length * sizeof(float);
                var bytes = new byte[cells + frost];
                fixed (Condition* from = step.Cells)
                fixed (byte* to = bytes)
                    Buffer.MemoryCopy(from, to, bytes.Length, cells);
                Buffer.BlockCopy(step.Frost, 0, bytes, cells, frost);       // (the height of freezing over each cell, which stands beside them)
                return step.Clock.ToString("R", CultureInfo.InvariantCulture) + " " + Mark(bytes);
            }

            using (ConditionsView view = TestView())
                return !view.Weather ? "nothing" : "clock " + view.Clock.ToString("R", CultureInfo.InvariantCulture) + " between " + Of(view.Old) + " and " + Of(view.New);
        }

        /// <summary>The cells of the two steps that what is shown stands between, copied: for TestApart.</summary>
        internal static Condition[][] TestShownCells()
        {
            using (ConditionsView view = TestView())
                return view.Weather ? new[] { (Condition[])view.Old.Cells.Clone(), (Condition[])view.New.Cells.Clone() } : null;
        }

        /// <summary>Which numbers of what is shown are others than they were, in how many cells, and how far at the most and on the mean of those: so that a fault says where it lies.</summary>
        internal static unsafe string TestApart(Condition[][] were)
        {
            Condition[][] are = TestShownCells();
            if (were == null || are == null)
                return "there is nothing to lay beside each other";
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new List<string>();
            for (int step = 0; step < 2; step++)
                fixed (Condition* before = were[step], after = are[step])
                    for (int field = 0; field < Condition.Numbers; field++)
                    {
                        float* a = (float*)before + field, b = (float*)after + field;
                        int cells = 0;
                        double most = 0.0, all = 0.0;
                        for (int at = 0; at < FN; at++, a += Condition.Numbers, b += Condition.Numbers)
                        {
                            if (*(int*)a == *(int*)b)
                                continue;
                            double apart = Math.Abs((double)*a - *b);
                            cells++;
                            all += apart;
                            most = Math.Max(most, apart);
                        }

                        if (cells > 0)
                            said.Add((step == 0 ? "older" : "newer") + " step, " + ConditionField.All[field].Name + ": " + (100.0 * cells / FN).ToString("0.0", c) + "% of the cells, by up to " + most.ToString("0.0000", c) + ", " + (all / cells).ToString("0.0000", c) + " on their mean");
                    }

            return said.Count == 0 ? "every number is the same" : string.Join("; ", said);
        }

        /// <summary>The place where air rises hardest and gets highest, as it is shown now: there are storms round it.</summary>
        internal static Vector3 TestStormiest()
        {
            using (ConditionsView view = TestView())
            {
                int best = 0;
                float most = -1f;
                for (int at = 0; at < FN; at++)
                {
                    Condition here = view.New.Cells[at];
                    float storms = here.Rising * here.Unstable * here.Low;
                    if (storms > most && Math.Abs(at / FineW - FineH / 2) < FineH / 3)
                    {
                        most = storms;
                        best = at;
                    }
                }

                return Conditions.Way(best % FineW, best / FineW);
            }
        }

        /// <summary>
        /// The cells there are round a place at this moment, worked out as the drawing does it (CloudCells): how many, and a number that stands for every bit
        /// of them all; and in `lines` those that it rains out of hardest.
        /// </summary>
        internal static unsafe string TestCells(Vector3 way, out string[] lines)
        {
            using (ConditionsView view = TestView())
            {
                var field = new CellField();
                field.Make(view, view.Clock);
                var rule = new CellRule(view.LowGround, view.Depth, (uint)(view.Seed ^ (view.Seed >> 32)));
                var set = new CellSet();
                rule.Find(field, way, new[] { 15000f, 40000f, 60000f }, set);
                var all = new List<Cell>();
                for (int kind = 0; kind < 3; kind++)
                    all.AddRange(set.Cells[kind].Take(set.Count[kind]));
                Cell[] cells = all.ToArray();
                var bytes = new byte[cells.Length * sizeof(Cell)];
                fixed (Cell* from = cells)
                fixed (byte* to = bytes)
                    Buffer.MemoryCopy(from, to, bytes.Length, bytes.Length);
                CultureInfo c = CultureInfo.InvariantCulture;
                lines = cells.OrderByDescending(cell => cell.Rain).ThenByDescending(cell => cell.Strength).Take(6).Select(cell =>
                    new[] { "small", "medium", "large" }[cell.Kind] + " one no. " + cell.Patch + ", " + ((cell.Way - way).Length() * view.LowGround / 1000f).ToString("0.000", c) + " km off, " + (100f * cell.Age).ToString("0.00", c)
                    + "% of its life, " + cell.Radius.ToString("0.0", c) + " m to its edge, " + cell.Height.ToString("0.0", c) + " m high, rain " + cell.Rain.ToString("0.0000", c) + ", lightning " + cell.Charge.ToString("0.0000", c)).ToArray();
                return set.Count[0] + " small, " + set.Count[1] + " medium and " + set.Count[2] + " large cells, " + Mark(bytes);
            }
        }

        /// <summary>For the same check, on the game's thread while the model steps: how long a save holds that thread for the copy, ms. Under nought: there was nothing to copy yet.</summary>
        internal static double TestCopy()
        {
            long began = Stopwatch.GetTimestamp();
            object state = CopySeen(_now._key, _now._seed);
            double took = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
            return state is SeenWeather ? took : -1.0;
        }

        /// <summary>One number of the state that the next save would take is none.</summary>
        internal static void TestSpoilNew()
        {
            lock (_now._shelf)
                foreach (AirState state in _now._shelf)
                    state.Fields[0][FN / 3] = float.NaN;
        }


        /// <summary>It is run in, and can be seen.</summary>
        internal static bool TestIsSeen
        {
            get
            {
                using (ConditionsView view = Conditions.Take())
                    return view.Weather && view.Key == _now._key && view.Seed == _now._seed;
            }
        }


        internal static int TestStepsToGo => _now._runInNew;
        internal static int TestTurns => _now._turns;        // (times it was brought round to a moved control: WeatherMap.Turn.cs)
    }
}
