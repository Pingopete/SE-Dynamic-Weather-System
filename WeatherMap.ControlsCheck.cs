using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    // The checks of the new weather's controls, run outside the game (tools\controls-check.ps1). Each control is set where the
    // menu sets it, in WeatherState, and comes into the model by the game's own way: the settings' values as used, what the
    // model is told before a step, and the step.
    internal sealed partial class WeatherMap
    {
        /// <summary>The thirteen, by the names their settings' fields have without "Model".</summary>
        private static readonly string[] ControlNames = { "Moisture", "Rising", "Lid", "Instability", "Wind", "Spin", "LowsLikely", "LowsSize", "LowsStrength", "High", "Rain", "Heat", "Dust" };

        private static void Turn(string control, float to)
        {
            typeof(WeatherState).GetField("Model" + control, BindingFlags.Public | BindingFlags.Static).SetValue(null, to);
        }

        private static void TurnBack()
        {
            foreach (string control in ControlNames)
                Turn(control, 1f);
        }

        // What is counted of a run, in this order. The first twelve are the ones the design counted them by, in its way.
        public static readonly string[] ControlsCounted = { "clear%", "cloud", "high", "wind", "gale%", "shower%", "thunder%", "steady%", "drizzle%", "fog%", "degrees", "lows", "most m/s", "falls", "dust%" };

        /// <summary>
        /// One run: the planet from its beginning (seed 5) with one control at a value ("" for none), so many of its ordinary
        /// steps, the first `skip` of them not counted, and every twelfth of the others looked at. The numbers of ControlsCounted.
        /// </summary>
        public static float[] ControlsRun(string control, float at, int steps, int skip)
        {
            WeatherMap was = _now;
            try
            {
                TurnBack();
                if (control.Length > 0)
                    Turn(control, at);
                Resolved.Fresh();
                WeatherMap map = MadeUpNew();
                map._air.Begin(5UL, 0.0);
                var sum = new double[ControlsCounted.Length];
                int times = 0;
                var told = new Condition[FN];
                for (int n = 0; n < steps; n++)
                {
                    map.Followed(1, 1);
                    if (n < skip || n % 12 > 0)
                        continue;
                    times++;
                    map._air.Tell(told);
                    map.Count(told, sum, times);
                }

                var means = new float[sum.Length];
                for (int n = 0; n < sum.Length; n++)
                    means[n] = (float)(sum[n] / Math.Max(times, 1));
                return means;
            }
            finally
            {
                TurnBack();
                _checkSystems = -1;
                _now = was;
            }
        }

        private void Count(Condition[] told, double[] sum, int times)
        {
            double whole = 0.0, most = 0.0;
            var now = new double[sum.Length];
            for (int at = 0; at < FN; at++)
            {
                double area = FineCos[at / FineW], blows = Math.Sqrt(_air.GroundE[at] * _air.GroundE[at] + _air.GroundN[at] * _air.GroundN[at]);
                whole += area;
                most = Math.Max(most, blows);
                now[0] += _air.Cover[at] < 0.08f ? 100.0 * area : 0.0;
                now[1] += _air.Cover[at] * area;
                now[2] += told[at].High * area;
                now[3] += blows * area;
                now[4] += blows > 14.0 ? 100.0 * area : 0.0;
                now[5] += 100.0 * _air.Showers[at] * area;
                now[6] += 100.0 * _air.Thunder[at] * area;
                now[7] += _air.Steady[at] > 0.1f ? 100.0 * area : 0.0;
                now[8] += _air.Drizzle[at] > 0.2f ? 100.0 * area : 0.0;
                now[9] += _air.Fog[at] > 0.5f ? 100.0 * area : 0.0;
                now[10] += _air.Ts[at] * area;
                now[13] += Falls(at) * area;            // (how hard it falls, as today's drawing and the ground are given it)
                now[14] += told[at].Dust > 0.02f ? 100.0 * told[at].Dust * area : 0.0;
            }

            for (int n = 0; n < sum.Length; n++)
                if (n != 11 && n != 12)
                    sum[n] += now[n] / whole;
            sum[11] += _air.LowCount;
            sum[12] = Math.Max(sum[12], most * times);
        }

        /// <summary>
        /// A control moved and put back. At once, with no step between: the weather goes on the same, bit for bit. And moved for
        /// `moved` steps (to nothing, and to the most the menu has) and put back: `after` steps later the planet has as much cloud,
        /// within two hundredths of the sky, as the weather beside it that was never touched. One that has not is looked at again half
        /// as long after that, and has to have it then: what a great heat has soaked dries slowly, and is cloudier until it has.
        /// (`only`: these controls for a while, by their names with commas between; all of them if it is empty. At once it is always
        /// all. `over`: so many weathers are followed at a time once their controls are back at 1.)
        /// </summary>
        public static string ControlsTrace(int first, int moved, int after, string only, int over)
        {
            string[] asked = only.Length == 0 ? ControlNames : Array.FindAll(ControlNames, name => Array.IndexOf(only.Split(','), name) >= 0);
            var said = new StringBuilder();
            CultureInfo c = CultureInfo.InvariantCulture;
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            WeatherMap was = _now;
            try
            {
                TurnBack();
                Resolved.Fresh();
                WeatherMap begun = MadeUpNew();
                begun.Followed(first, 1);
                byte[] middle = begun.Pack();

                // At once. (Each control is moved, told, and put back and told again.)
                WeatherMap still = Again(middle), fiddled = Again(middle);
                still.Ready();
                still.Followed(40, 1);
                fiddled.Ready();
                bool noticed = true;
                foreach (string control in ControlNames)
                    foreach (float to in new[] { 0f, 3f })
                    {
                        Turn(control, to);
                        noticed &= fiddled.Told(double.NaN, 1) && !fiddled.Told(double.NaN, 1);
                        fiddled._air.FindOut();
                        Turn(control, 1f);
                        noticed &= fiddled.Told(double.NaN, 1);
                        fiddled._air.FindOut();
                    }

                fiddled.Followed(40, 1);
                string unlike = Unlike(still.Pack(), fiddled.Pack());
                Line(noticed, "the model is measured again when a control has moved, and only then");
                Line(unlike.Length == 0, "every control moved to 0 and to 3 and put back with no step between, then 40 steps: " + (unlike.Length == 0 ? "the same, bit for bit" : "NOT the same in: " + unlike));

                // For a while. The settings are one for all of them, so the controls are moved for one weather after another; with all of
                // them back at 1 the weathers can go on side by side. (As much cloud as there is is taken over a third of the time after,
                // and then over half of it, since it goes up and down with the sun and the lows.)
                const int Every = 10;
                var names = new List<string> { string.Empty };
                var states = new List<byte[]>();
                WeatherMap untouched = Again(middle);
                untouched.Followed(moved, 1);
                states.Add(untouched.Pack());
                foreach (string control in asked)
                    foreach (float to in new[] { 0f, 3f })
                    {
                        WeatherMap map = Again(middle);
                        Turn(control, to);
                        map.Followed(moved, 1);
                        names.Add(control + " at " + to.ToString("0", c) + " for " + moved + " steps (cloud over " + map.MeanCover().ToString("0.00", c) + " at the end of them)");
                        Turn(control, 1f);
                        states.Add(map.Pack());
                    }

                Resolved.Fresh();
                int half = after / 2;
                var then = new double[states.Count];
                var later = new double[states.Count];
                Parallel.For(0, states.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(over, 1) }, n =>
                {
                    WeatherMap map = Again(states[n]);
                    map._air.Threads = 1;               // (it comes out the same on any number of them: tools\state-check.ps1 -New)
                    int counted = 0, countedLater = 0;
                    for (int step = 1; step <= after + half; step++)
                    {
                        map.Followed(1, 1);
                        if (step % Every > 0 || step <= after * 2 / 3)
                            continue;
                        if (step <= after)
                        {
                            then[n] += map.MeanCover();
                            counted++;
                        }
                        else
                        {
                            later[n] += map.MeanCover();
                            countedLater++;
                        }
                    }

                    then[n] /= counted;
                    later[n] /= countedLater;
                });

                said.Append("  never touched: cloud over " + then[0].ToString("0.000", c) + " of the sky, the mean of the last third of " + after + " steps, and over " + later[0].ToString("0.000", c) + " in the " + half + " after them\n");
                double worst = 0.0, worstLater = 0.0;
                for (int n = 1; n < names.Count; n++)
                {
                    double off = Math.Abs(then[n] - then[0]), offLater = Math.Abs(later[n] - later[0]);
                    worst = Math.Max(worst, off);
                    worstLater = Math.Max(worstLater, offLater);
                    Line(off < 0.02 || offLater < 0.02, names[n] + ", put back: cloud over " + then[n].ToString("0.000", c) + ", " + off.ToString("0.000", c) + " from the weather never touched"
                        + (off < 0.02 ? string.Empty : "; in the " + half + " steps after that " + later[n].ToString("0.000", c) + ", " + offLater.ToString("0.000", c) + " from it"));
                }

                said.Append("  the furthest from it: " + worst.ToString("0.000", c) + ", and " + worstLater.ToString("0.000", c) + " in the " + half + " steps after that\n");
            }
            finally
            {
                TurnBack();
                _checkSystems = -1;
                _now = was;
            }

            return said.ToString();
        }

        private static WeatherMap Again(byte[] state)
        {
            WeatherMap map = Unpack(state, out _);
            map._air.Threads = QuickThreads;
            return map;
        }

        private double MeanCover()
        {
            double sum = 0.0, whole = 0.0;
            for (int at = 0; at < FN; at++)
            {
                sum += _air.Cover[at] * FineCos[at / FineW];
                whole += FineCos[at / FineW];
            }

            return sum / whole;
        }

        /// <summary>
        /// With the controls off 1: the slow sums eight at a time and one at a time give the same; a weather copied out and put
        /// back goes on the same, and what it tells before its first step is told by the controls as they stand; and with every
        /// control at nothing, at the most, and at random, the weather stays sound: no number that is none, none out of its range.
        /// </summary>
        public static string ControlsSound(int steps)
        {
            var said = new StringBuilder();
            CultureInfo c = CultureInfo.InvariantCulture;
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            void Equal(byte[] wanted, byte[] got, string what)
            {
                string unlike = Unlike(wanted, got);
                Line(unlike.Length == 0, what + (unlike.Length == 0 ? ": the same, bit for bit" : ": NOT the same in: " + unlike));
            }

            WeatherMap was = _now;
            var chance = new Random(20261215);
            try
            {
                var sets = new List<KeyValuePair<string, float[]>>();
                void Add(string name, Func<int, float> of)
                {
                    var set = new float[ControlNames.Length];
                    for (int n = 0; n < set.Length; n++)
                        set[n] = of(n);
                    sets.Add(new KeyValuePair<string, float[]>(name, set));
                }

                Add("all at 0", n => 0f);
                Add("all at 3", n => 3f);
                Add("all at 2", n => 2f);
                Add("all at a half", n => 0.5f);
                Add("dry and hot", n => ControlNames[n] == "Moisture" ? 0.3f : ControlNames[n] == "Heat" ? 2.5f : 1f);
                Add("wet and cold", n => ControlNames[n] == "Moisture" ? 3f : ControlNames[n] == "Heat" ? 0.4f : 1f);
                for (int k = 1; k <= 6; k++)
                    Add("at random " + k, n => (float)Math.Round(3.0 * chance.NextDouble(), 2));

                int compared = 0;
                foreach (KeyValuePair<string, float[]> set in sets)
                {
                    for (int n = 0; n < ControlNames.Length; n++)
                        Turn(ControlNames[n], set.Value[n]);
                    Resolved.Fresh();
                    WeatherMap map = MadeUpNew();
                    string broken = null;
                    var told = new Condition[FN];
                    try
                    {
                        for (int n = 0; n < steps && broken == null; n++)
                        {
                            map.Followed(1, 1);
                            if (n % 25 == 24 || n == steps - 1)
                            {
                                map._air.Tell(told);
                                broken = OutOfRange(told);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        broken = ex.Message;
                    }

                    var sum = new double[ControlsCounted.Length];
                    if (broken == null)
                        map.Count(told, sum, 1);
                    Line(broken == null, set.Key + " (" + string.Join(" ", Array.ConvertAll(set.Value, v => v.ToString("0.##", c))) + "), " + steps + " steps: "
                        + (broken ?? "sound; clear " + sum[0].ToString("0", c) + "%, cloud " + sum[1].ToString("0.00", c) + ", wind " + sum[3].ToString("0.0", c) + " m/s and " + sum[12].ToString("0", c) + " at the most, " + sum[10].ToString("0", c) + " degrees, " + map._air.LowCount + " lows"));
                    if (broken != null || compared >= 5)
                        continue;

                    compared++;
                    byte[] middle = map.Pack();
                    Beside(middle, 12, Line, Equal);
                    WeatherMap on = Again(middle), back = Again(middle);
                    Condition[] first = new Condition[FN], plain = new Condition[FN], next = new Condition[FN];
                    map._air.Tell(told);
                    on.Ready();
                    on._air.Tell(first);
                    // (What the last step found is not in the state and is found again, so it is not told to the bit: but about as near as the
                    // next step moves it. And if it were told by controls at 1, it would be told otherwise: that is what is looked for.
                    // Where there is next to nothing to be told of, three ten-thousandths of the four things added together are near enough: no map can show it.)
                    TurnBack();
                    WeatherMap ones = Again(middle);
                    ones.Ready();
                    ones._air.Tell(plain);
                    for (int n = 0; n < ControlNames.Length; n++)
                        Turn(ControlNames[n], set.Value[n]);
                    map.Followed(1, 1);
                    map._air.Tell(next);
                    double off = Apart(told, first), moves = Apart(told, next), otherwise = Apart(told, plain), all = Apart(told, new Condition[FN]);
                    float high = set.Value[Array.IndexOf(ControlNames, "High")], rain = set.Value[Array.IndexOf(ControlNames, "Rain")];
                    bool shows = all > 0.005 && (Math.Abs(high - 1f) > 0.2f || Math.Abs(rain - 1f) > 0.2f);        // (there is rain or high cloud to be told of, and one of the two that go into the telling is off 1)
                    Line(off <= Math.Max(1.5 * moves, 3e-4) && (!shows || off < 0.5 * otherwise), "put back, it tells at once by the controls as they stand: " + off.ToString("0.00000", c) + " from what it told before, where the next step moves it by " + moves.ToString("0.00000", c) + " and controls at 1 would by " + otherwise.ToString("0.00000", c));
                    map.Followed(19, 1);
                    back.Followed(20, 1);
                    Equal(map.Pack(), back.Pack(), "copied out, put back and gone on with, 20 steps");
                }
            }
            finally
            {
                TurnBack();
                _checkSystems = -1;
                _now = was;
            }

            return said.ToString();
        }

        // How far what is told of rain, high cloud and dust lies apart between two tellings, the mean over the cells: what the controls themselves multiply as it is told.
        private static double Apart(Condition[] one, Condition[] other)
        {
            double sum = 0.0;
            for (int at = 0; at < FN; at++)
                sum += Math.Abs(one[at].Steady - other[at].Steady) + Math.Abs(one[at].Drizzle - other[at].Drizzle) + Math.Abs(one[at].High - other[at].High) + Math.Abs(one[at].Dust - other[at].Dust);
            return sum / FN;
        }

        // What is out of its range in what a weather tells, in words; null if nothing is.
        private static unsafe string OutOfRange(Condition[] told)
        {
            fixed (Condition* cells = told)
                for (int at = 0; at < told.Length; at++)
                {
                    float* numbers = (float*)(cells + at);
                    for (int n = 0; n < Condition.Numbers; n++)
                        if (!(numbers[n] >= ConditionField.All[n].Least - 1e-3f && numbers[n] <= ConditionField.All[n].Most + 1e-3f))
                            return ConditionField.All[n].Name + " is " + numbers[n].ToString(CultureInfo.InvariantCulture) + " at cell " + at + " (its range is " + ConditionField.All[n].Least + " to " + ConditionField.All[n].Most + ")";
                }

            return null;
        }

        /// <summary>
        /// The single clouds, where the planet has the most showers: with another "Rain and snow" they are the same clouds at the
        /// same places, and each rains so many times as hard.
        /// </summary>
        public static string ControlsCells(int steps)
        {
            var said = new StringBuilder();
            CultureInfo c = CultureInfo.InvariantCulture;
            WeatherMap was = _now;
            try
            {
                TurnBack();
                Resolved.Fresh();
                WeatherMap map = MadeUpNew();
                map.Followed(steps, 1);
                Conditions told = Conditions.Blank();
                map.FillNew(told);
                told.Finish();
                var view = new ConditionsView(told, told, 0f, map._clock, 120.0);      // (never given out, so nothing is given back)
                var air = new CellField();
                air.Make(view, view.Clock);
                int wettest = 0;
                for (int at = 1; at < FN; at++)
                    if (map._air.Showers[at] > map._air.Showers[wettest])
                        wettest = at;
                Vector3 foot = Conditions.Way(wettest % FineW, wettest / FineW);
                float[] reach = { 8000f, 20000f, 40000f };
                var rule = new CellRule(view.LowGround, view.Depth, 20261215u);
                var plain = new CellSet();
                rule.Find(air, foot, reach, plain);
                foreach (float rains in new[] { 1f, 0f, 0.5f, 2f })
                {
                    var set = new CellSet();
                    rule.Raining(rains, 1f).Find(air, foot, reach, set);
                    int cells = 0, raining = 0, other = 0, wrong = 0;
                    double falls = 0.0;
                    for (int kind = 0; kind < 3; kind++)
                    {
                        other += set.Count[kind] == plain.Count[kind] ? 0 : 1;
                        for (int n = 0; n < Math.Min(set.Count[kind], plain.Count[kind]); n++)
                        {
                            Cell a = plain.Cells[kind][n], b = set.Cells[kind][n];
                            cells++;
                            raining += b.Rain > 0.01f ? 1 : 0;
                            falls += b.Rain;
                            other += a.Way == b.Way && a.Radius == b.Radius && a.Height == b.Height && a.Spread == b.Spread && a.Body == b.Body && a.Age == b.Age && a.Strength == b.Strength && a.Charge == b.Charge && a.Base == b.Base ? 0 : 1;
                            wrong += b.Rain == Math.Min(a.Rain * rains, 1f) ? 0 : 1;
                        }
                    }

                    bool holds = other == 0 && wrong == 0 && (rains > 0f ? raining > 0 : raining == 0);
                    said.Append(holds ? "  ok     " : "  FAULT  ").Append("the single clouds with rain at " + rains.ToString("0.#", c) + ": " + cells + " of them, " + raining + " raining, " + falls.ToString("0.0", c) + " in all; " + other + " are other clouds, " + wrong + " rain otherwise than so many times as hard\n");
                }
            }
            finally
            {
                TurnBack();
                _checkSystems = -1;
                _now = was;
            }

            return said.ToString();
        }

        /// <summary>
        /// What is left of a control that stood at `to` for `moved` steps and was put back, every so many steps after that: the planet's
        /// means beside those of the same weather never touched, and of one that was only nudged (a wind a twentieth stronger for
        /// five steps), which says how far two weathers differ by chance.
        /// </summary>
        public static string ControlsLeft(string control, float to, int first, int moved, int after, int every)
        {
            WeatherMap was = _now;
            try
            {
                TurnBack();
                Resolved.Fresh();
                WeatherMap begun = MadeUpNew();
                begun.Followed(first, 1);
                byte[] middle = begun.Pack();
                CultureInfo c = CultureInfo.InvariantCulture;

                List<double[]> Goes(string name, float at, int steps)
                {
                    WeatherMap map = Again(middle);
                    if (name.Length > 0)
                        Turn(name, at);
                    map.Followed(steps, 1);
                    TurnBack();
                    map.Followed(moved - steps, 1);
                    var all = new List<double[]>();
                    var sum = new double[7];
                    for (int n = 1; n <= after; n++)
                    {
                        map.Followed(1, 1);
                        double whole = 0.0;
                        var now = new double[7];
                        for (int i = 0; i < FN; i++)
                        {
                            double area = FineCos[i / FineW];
                            whole += area;
                            now[0] += map._air.Cover[i] * area;
                            now[1] += map._air.Warm[i] * area;
                            now[2] += map._air.Damp[i] * area;
                            now[3] += map._air.Soil[i] * area;
                            now[4] += map._air.HighDampF[i] * area;
                            now[5] += map._air.HighWarmF[i] * area;
                        }

                        for (int k = 0; k < 6; k++)
                            sum[k] += now[k] / whole / every;
                        sum[6] += (double)map._air.LowCount / every;
                        if (n % every > 0)
                            continue;
                        all.Add(sum);
                        sum = new double[7];
                    }

                    return all;
                }

                List<double[]> never = Goes(string.Empty, 1f, moved), nudged = Goes("Wind", 1.05f, 5), back = Goes(control, to, moved);
                var said = new StringBuilder(control + " at " + to.ToString("0.#", c) + " for " + moved + " steps and put back. Means of " + every + " steps: never touched / nudged / put back\n");
                said.Append("  after     cloud                  air, C                 water, g/kg            wet ground             damp higher up         warm higher up         lows\n");
                for (int n = 0; n < never.Count; n++)
                {
                    said.Append("  " + ((n + 1) * every).ToString(c).PadLeft(5) + "  ");
                    for (int k = 0; k < 7; k++)
                    {
                        string f = k == 0 || k == 3 || k == 4 ? "0.000" : "0.00";
                        said.Append("  " + (never[n][k].ToString(f, c) + " " + nudged[n][k].ToString(f, c) + " " + back[n][k].ToString(f, c)).PadRight(21));
                    }

                    said.Append('\n');
                }

                return said.ToString();
            }
            finally
            {
                TurnBack();
                _checkSystems = -1;
                _now = was;
            }
        }

        /// <summary>How soon a control shows: from a weather that has settled, one control moved, how much of the sky has cloud and how warm it is after each so many steps. For the menu's words.</summary>
        public static string ControlsSoon(string control, float to, int steps, int every)
        {
            WeatherMap was = _now;
            try
            {
                TurnBack();
                Resolved.Fresh();
                WeatherMap map = MadeUpNew();
                map.Followed(300, 1);
                var said = new StringBuilder(control + " to " + to.ToString("0.#", CultureInfo.InvariantCulture) + ", every " + every + " steps, cloud / rain / wind / degrees:");
                var told = new Condition[FN];
                Turn(control, to);
                for (int n = 0; n <= steps; n++)
                {
                    if (n % every == 0)
                    {
                        map._air.Tell(told);
                        var sum = new double[ControlsCounted.Length];
                        map.Count(told, sum, 1);
                        said.Append("  " + sum[1].ToString("0.00", CultureInfo.InvariantCulture) + "/" + sum[7].ToString("0.0", CultureInfo.InvariantCulture) + "/" + sum[3].ToString("0.0", CultureInfo.InvariantCulture) + "/" + sum[10].ToString("0", CultureInfo.InvariantCulture));
                    }

                    map.Followed(1, 1);
                }

                return said.ToString();
            }
            finally
            {
                TurnBack();
                _checkSystems = -1;
                _now = was;
            }
        }

        /// <summary>The lines the menu has under the switch, as they would be at some places of a planet whose weather has gone on for so many steps.</summary>
        public static string ControlsWords(int steps)
        {
            WeatherMap was = _now;
            try
            {
                TurnBack();
                Resolved.Fresh();
                WeatherMap map = MadeUpNew();
                map.Followed(steps, 1);
                AtWork work = map.Seen();
                Conditions told = Conditions.Blank();
                map.FillNew(told);
                told.Finish();
                var view = new ConditionsView(told, told, 0f, map._clock, 120.0);      // (never given out, so nothing is given back)
                var said = new StringBuilder();
                foreach (Vector3 place in new[] { new Vector3(0f, 0.2f, 1f), new Vector3(0.7f, 0.6f, -0.3f), new Vector3(-1f, -0.5f, 0.2f), new Vector3(0.2f, 0.9f, 0.5f), new Vector3(0.9f, 0.1f, 0.4f), new Vector3(-0.3f, 0.75f, -0.6f) })
                {
                    Vector3 way = Vector3.Normalize(place), facing = Vector3.Normalize(Vector3.Cross(way, Vector3.Up) + 0.4f * way);
                    var lines = new List<string> { "Here: " + WeatherWords.Say(view, way, GroundSurvey.Now == null ? 0f : GroundSurvey.Now.At(way).Height, GroundSurvey.Now, TestPath(), facing, 2) };
                    lines.AddRange(WeatherNow.Say(work, way, facing, TestPath(), map._sky.WorldAt(map._clock), 120.0));
                    said.Append(WeatherNow.Whole(lines)).Append("\n\n");
                }

                return said.ToString();
            }
            finally
            {
                TurnBack();
                _checkSystems = -1;
                _now = was;
            }
        }
    }
}
