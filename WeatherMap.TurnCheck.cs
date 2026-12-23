using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // The check that a moved control shows within seconds at time speed 1 (WeatherMap.Turn.cs), run outside the game by
    // tools\controls-check.ps1 (its fourth part). The weather and its stepping are the real ones; the computer's clock is the
    // made-up one of the pace check, on which a step of the model takes 30 ms (in the game 100 quick steps took 2.1 to 2.4 s).
    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// For each of the controls that work on the carried state (or those of `only`): a weather run in at time speed 1, the control
        /// moved to `to` and let go of, at time speed `pace`; how much of what is shown has changed, second by second, and when two thirds of it had; whether
        /// the same cells stand round a stormy place before and after, each where it was; and how the clock that is shown went meanwhile.
        /// </summary>
        public static string ControlsAtOnce(string only, float to, float pace)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            WeatherMap was = _now;
            float speed = WeatherState.SkySpeed;
            try
            {
                // (Any other of the thirteen may be named as well: what it changes is counted as the cloud's.)
                // (And once more, Moisture in a weather that has just been taken up from the world's save: it has no copy of its state from far back.)
                foreach (string named in only.Length > 0 ? only.Split(',') : new[] { "Moisture", "Heat", "LowsLikely", "Spin", "Moisture young" })
                {
                    string control = named.Split(' ')[0];
                    bool young = named.EndsWith(" young", StringComparison.Ordinal);
                    TurnBack();
                    WeatherState.SkySpeed = pace;
                    Resolved.Fresh();
                    Conditions.Clear();
                    var time = new MadeUpTime();
                    WeatherMap weather = Unbegun(time);
                    _now = weather;
                    weather.Prepared(_generation);
                    weather.Passes(20.0);
                    if (young)
                    {
                        // (As the world's save has it, and taken up again at once.)
                        SeenWeather left = weather.AsSeen();
                        var next = new MadeUpTime { World = time.World };
                        weather = Unbegun(next);
                        weather._seen = left;
                        _now = weather;
                        Conditions.Clear();
                        weather.GoThrough(_generation);
                        weather.Prepared(_generation);
                        time = next;
                        weather.Passes(20.0);
                    }

                    Vector3 place = TestStormiest();
                    float[] before = Shown(weather, control);
                    List<Cell> cellsBefore = CellsRound(weather, place, out double clockBefore);
                    long turned = WeatherTurned.Number;
                    int turns = weather._turns;

                    // Let go of at this moment.
                    double let = time.Seconds;
                    Turn(control, to);
                    Resolved.Fresh();
                    var seen = new List<KeyValuePair<double, double>>();
                    double over = double.NaN;
                    while (time.Seconds < let + 25.0)
                    {
                        weather.Passes(0.1);
                        seen.Add(new KeyValuePair<double, double>(time.Seconds - let, Apart(before, Shown(weather, control), control)));
                        if (double.IsNaN(over) && WeatherTurned.Number != turned)
                            over = time.Seconds - let;
                    }

                    double whole = seen[seen.Count - 1].Value, first = seen.Where(one => one.Key <= 0.6).Select(one => one.Value).DefaultIfEmpty(0.0).Last();
                    double twoThirds = seen.Where(one => one.Value >= 2.0 / 3.0 * whole).Select(one => one.Key).DefaultIfEmpty(double.NaN).First();
                    var steps = new StringBuilder();
                    foreach (double at in new[] { 0.5, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 8.0, 10.0, 15.0, 25.0 })
                    {
                        double share = seen.Where(one => one.Key <= at + 1e-6).Select(one => one.Value).DefaultIfEmpty(0.0).Last() / Math.Max(whole, 1e-12);
                        steps.Append(" " + at.ToString("0.#", c) + " s " + (100.0 * share).ToString("0", c) + "%,");
                    }

                    Line(weather._turns == turns + 1 && twoThirds < 5.0, control + (young ? ", in a weather just taken up from the world's save," : "") + " to " + to.ToString("0.#", c) + " at time speed " + pace.ToString("0", c) + ": two thirds of the change shown " + twoThirds.ToString("0.0", c) + " s after it was let go of (the weather was brought round to it at "
                        + over.ToString("0.0", c) + " s). Of the change after 25 s," + steps.ToString().TrimEnd(',') + ". It is " + whole.ToString("0.000", c) + " " + Unit(control) + ", and what the step in hand showed by itself in the first 0.6 s was "
                        + (100.0 * first / Math.Max(whole, 1e-12)).ToString("0", c) + "% of it");

                    // The same cells, each where it was.
                    List<Cell> cellsAfter = CellsRound(weather, place, out double clockAfter);
                    int alive = 0, found = 0;
                    var moved = new List<float>();
                    foreach (Cell one in cellsBefore)
                    {
                        if (one.Ends <= clockAfter)
                            continue;
                        alive++;
                        int at = cellsAfter.FindIndex(other => other.Kind == one.Kind && other.Patch == one.Patch && other.Born == one.Born);
                        if (at < 0)
                            continue;
                        found++;
                        moved.Add((cellsAfter[at].Way - one.Way).Length() * weather._radius);
                    }

                    moved.Sort();
                    float middle = moved.Count > 0 ? moved[moved.Count / 2] : float.NaN, most = moved.Count > 0 ? moved[moved.Count - 1] : float.NaN;
                    Line(alive > 20 && found >= 0.95 * alive, "   the same cells round a stormy place: " + found + " of the " + alive + " that were there and still live " + (clockAfter - clockBefore).ToString("0", c) + " s later are there, born when they were, as far on in their lives");
                    // (Not a check: a cell stands where the wind of the moment has carried it over its life so far (CellRule.Carried), so where the new weather's wind is another, it stands elsewhere.)
                    said.Append("         they moved " + middle.ToString("0", c) + " m in the middle and " + Most(moved, 0.9f).ToString("0", c) + " m or less nine in ten, " + most.ToString("0", c) + " m at the most: with the wind for that time, and by as much as the new weather's wind is another times how long each has lived\n");

                    // The clock that is shown, second by second.
                    MadeUpTime.Seen[] looks = time.All.Where(one => one.At >= time.Seconds - 26.0).ToArray();
                    var rates = new List<double>();
                    double jump = 0.0;
                    for (int n = 60; n < looks.Length; n += 60)
                        rates.Add((looks[n].Clock - looks[n - 60].Clock) / (looks[n].At - looks[n - 60].At));
                    for (int n = 1; n < looks.Length; n++)
                        jump = Math.Max(jump, Math.Abs(looks[n].Clock - looks[n - 1].Clock - pace * (looks[n].At - looks[n - 1].At)));
                    Line(rates.Count > 20 && rates.All(rate => Math.Abs(rate - pace) <= 0.02 * pace) && jump < 1e-3 * pace, "   the clock that is shown went at " + rates.Min().ToString("0.000", c) + " to " + rates.Max().ToString("0.000", c) + " s a second all through, greatest jump "
                        + jump.ToString("0.0000", c) + " s");
                    TurnBack();
                }
            }
            finally
            {
                TurnBack();
                WeatherState.SkySpeed = speed;
                _generation++;
                _checkSystems = -1;
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }

        /// <summary>
        /// "New weather" switched on and off in a running weather, at a time speed: which of the two is shown goes over once, and with it the model; between two looks a tenth of a second apart nothing jumps; no number is none; a copy of the
        /// state is of the weather that is on; and switched there and back again within a moment, the weather is the one it was.
        /// </summary>
        public static string WeatherSwitched(float pace)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            WeatherMap was = _now;
            float speed = WeatherState.SkySpeed;
            bool stood = WeatherState.ModelNew;
            string Named(bool one) => one ? "the new weather" : "the old one";
            try
            {
                foreach (bool begins in new[] { false, true })
                {
                    TurnBack();
                    WeatherState.SkySpeed = pace;
                    WeatherState.ModelNew = begins;
                    Resolved.Fresh();
                    Conditions.Clear();
                    var time = new MadeUpTime();
                    WeatherMap weather = Unbegun(time);
                    _now = weather;
                    weather.Prepared(_generation);
                    weather.Passes(20.0);
                    Line(weather._air.By.New == begins && ShowsNew == begins, "begun with " + Named(begins) + " at time speed " + pace.ToString("0", c));

                    float[] before = Shown(weather, "Cloud"), last = before;
                    double let = time.Seconds, over = double.NaN, jump = 0.0, jumpAt = 0.0;
                    int changes = 0;
                    bool none = false;
                    WeatherState.ModelNew = !begins;
                    Resolved.Fresh();
                    while (time.Seconds < let + 40.0)
                    {
                        bool shows = ShowsNew;
                        weather.Passes(0.1);
                        float[] now = Shown(weather, "Cloud");
                        double moved = Apart(last, now, "Cloud");
                        none |= double.IsNaN(moved) || double.IsInfinity(moved);
                        if (moved > jump)
                        {
                            jump = moved;
                            jumpAt = time.Seconds - let;
                        }

                        last = now;
                        if (ShowsNew == shows)
                            continue;
                        changes++;
                        over = time.Seconds - let;
                    }

                    double whole = Apart(before, last, "Cloud");
                    Line(changes == 1 && ShowsNew != begins && weather._air.By.New != begins, "switched to " + Named(!begins) + ": it went over " + changes + " times, " + over.ToString("0.0", c) + " s after the switch");
                    Line(!none && jump < 0.35 * Math.Max(whole, 0.02), "   the cloud is another by " + whole.ToString("0.000", c) + " of the sky at a place on the mean after 40 s; the most in a tenth of a second is " + jump.ToString("0.000", c) + ", " + jumpAt.ToString("0.0", c) + " s after the switch");

                    byte[] state = weather.Pack();
                    WeatherMap back = Unpack(state, out string why);
                    Line(back != null && back._air.StateIsNew != begins && Unlike(state, back.Pack()).Length == 0, "   a copy of its state is one of " + Named(!begins) + (back == null ? " (" + why + ")" : string.Empty));

                    // There and back before the weather was brought round.
                    WeatherState.ModelNew = begins;
                    Resolved.Fresh();
                    weather.Passes(0.4);
                    WeatherState.ModelNew = !begins;
                    Resolved.Fresh();
                    weather.Passes(20.0);
                    Line(ShowsNew != begins && weather._air.By.New != begins, "   switched back and forth within 0.4 s it is " + Named(!begins) + " still");
                }
            }
            finally
            {
                TurnBack();
                WeatherState.ModelNew = stood;
                WeatherState.SkySpeed = speed;
                Resolved.Fresh();
                _generation++;
                _checkSystems = -1;
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }

        private static float Most(List<float> sorted, float share)
        {
            return sorted.Count > 0 ? sorted[Math.Min((int)(share * sorted.Count), sorted.Count - 1)] : float.NaN;
        }

        private static string Unit(string control)
        {
            return control != "Heat" && control != "LowsLikely" && control != "Spin" ? "of the sky's cover, the mean over the planet of how much it changed" : control == "Heat" ? "degrees, the mean change of the air" : control == "LowsLikely" ? "of the pressure, the mean change" : "m/s, the mean change of the wind at cloud height";
        }

        // What is shown now of what the control does most: warmth, pressure, the wind (east and north one after the other), or else cloud.
        private static float[] Shown(WeatherMap weather, string control)
        {
            using (ConditionsView view = Conditions.Take(weather._time.Now))
            {
                bool wind = control == "Spin";
                var into = new float[wind ? 2 * FN : FN];
                float keep = ReferenceEquals(view.Old, view.New) ? 1f : 1f - view.Share, share = 1f - keep;
                for (int at = 0; at < FN; at++)
                {
                    Condition a = view.Old.Cells[at], b = view.New.Cells[at];
                    switch (control)
                    {
                        default: into[at] = a.Low * keep + b.Low * share; break;
                        case "Heat": into[at] = a.Air * keep + b.Air * share; break;
                        case "LowsLikely": into[at] = a.Press * keep + b.Press * share; break;
                        case "Spin":
                            into[at] = a.WindE * keep + b.WindE * share;
                            into[FN + at] = a.WindN * keep + b.WindN * share;
                            break;
                    }
                }

                return into;
            }
        }

        // How far apart two of those are: the mean over the planet, by area.
        private static double Apart(float[] one, float[] other, string control)
        {
            double sum = 0.0, whole = 0.0;
            for (int at = 0; at < FN; at++)
            {
                double d = control == "Spin" ? Math.Sqrt(Math.Pow(one[at] - other[at], 2) + Math.Pow(one[FN + at] - other[FN + at], 2)) : Math.Abs(one[at] - other[at]);
                sum += d * FineCos[at / FineW];
                whole += FineCos[at / FineW];
            }

            return sum / whole;
        }

        // The cells round a place at this moment, as the drawing has them (as TestCells finds them).
        private static List<Cell> CellsRound(WeatherMap weather, Vector3 way, out double clock)
        {
            using (ConditionsView view = Conditions.Take(weather._time.Now))
            {
                var field = new CellField();
                field.Make(view, view.Clock);
                var rule = new CellRule(view.LowGround, view.Depth, (uint)(view.Seed ^ (view.Seed >> 32)));
                var set = new CellSet();
                rule.Find(field, way, new[] { 15000f, 40000f, 60000f }, set);
                var all = new List<Cell>();
                for (int kind = 0; kind < 3; kind++)
                    all.AddRange(set.Cells[kind].Take(set.Count[kind]));
                clock = view.Clock;
                return all;
            }
        }
    }
}
