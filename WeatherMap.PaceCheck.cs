using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // The check of how the new weather keeps time (WeatherMap.Pace.cs), run outside the game (tools\pace-check.ps1). The weather, its model and
    // what it gives out are the real ones. The computer's clock is made up: a step of the model takes as long as is said here, so
    // minutes of play are gone through in seconds, and come out the same on any PC.
    internal sealed partial class WeatherMap
    {
        // A made-up clock, and an eye that looks at what is shown sixty times in each of its seconds, as the drawing does.
        private sealed class MadeUpTime : Timepiece
        {
            public struct Seen
            {
                public double At, Clock, Rate, Ahead, Owed;     // seconds: the player's, and what is shown at that moment; how far the newest step given out is ahead of it; and how much work the model is behind with
            }

            public struct Skied
            {
                public double At, Clock, Sun, Lead;     // the player's seconds; the weather's clock; where its sun is by then, in seconds of the world's day; and how far the world's is ahead of that
                public bool Own;
            }

            public double StepTakes = 0.030, HandTakes = 0.015;     // seconds of the player's, for a step of the model and for handing over
            public double World = 1000.0;       // the world's clock. It stands while the game is paused
            public bool Paused;
            public ulong Seed;
            public WeatherMap Weather;
            public readonly List<Seen> All = new List<Seen>();
            public readonly List<KeyValuePair<double, double>> Suns = new List<KeyValuePair<double, double>>();     // at each step under the world's sun: when, and how far the sun it was made under is from where the world's will be when what is shown comes to it
            public readonly List<Skied> Skies = new List<Skied>();      // and at each step of all: the weather's own sun (over time speed 1, and on its way back from there: tools\sun-check.ps1)
            public int Steps, Leaves;       // the steps so far, and after which of them the planet is left (0: never)
            public readonly List<long> Done = new List<long>();     // when each of them was done, by the real clock of the PC this runs on

            private long _ticks = Stopwatch.GetTimestamp(), _frame;
            private readonly long _began;

            public MadeUpTime()
            {
                _began = _frame = _ticks;
            }

            public override long Now => _ticks;

            public double Seconds => (_ticks - _began) / (double)Stopwatch.Frequency;

            public override SunClock Beside(WeatherMap weather, double present)
            {
                return new SunClock(TestPath(), present, World, Paused ? 0.0 : WeatherState.SkySpeed);
            }

            public override void Rest(int milliseconds)
            {
                Go(milliseconds / 1000.0);
            }

            public override void Stepped()
            {
                Done.Add(Stopwatch.GetTimestamp());
                if (++Steps == Leaves)
                    _generation++;
                if (Conditions.Stands(0L, Seed, _ticks, out double shown, out _))
                {
                    AirSun sky = Weather._sky;
                    double rate = WeatherState.SkySpeed, sun = sky.WorldAt(Weather._clock);
                    if (!sky.Own)
                        Suns.Add(new KeyValuePair<double, double>(Seconds, sky.WorldAt(shown) - World));
                    Skies.Add(new Skied { At = Seconds, Clock = Weather._clock, Sun = sun, Own = sky.Own, Lead = Math.IEEERemainder(World + (rate > 0.0 ? (Weather._clock - shown) / rate : 0.0) - sun, Math.Max(sky.Day, 1.0)) });
                }
                Go(StepTakes);
            }

            public override void Handed()
            {
                Go(HandTakes);
            }

            public void Go(double seconds)
            {
                long to = _ticks + (long)(seconds * Stopwatch.Frequency);
                for (; _frame <= to; _frame += Stopwatch.Frequency / 60)
                    Look();
                _ticks = to;
                World += Paused ? 0.0 : seconds;
            }

            private void Look()
            {
                using (ConditionsView now = Conditions.Take(_frame))
                {
                    if (!now.Weather || now.New.Seed != Seed || Weather == null)
                        return;
                    Conditions.Stands(now.Key, now.Seed, _frame, out _, out double newest);
                    float speed = WeatherState.SkySpeed;
                    All.Add(new Seen
                    {
                        At = (_frame - _began) / (double)Stopwatch.Frequency, Clock = now.Clock, Rate = now.Rate, Ahead = newest - now.Clock,
                        Owed = speed > 0f ? Math.Max(Weather.Ahead(speed) - (Weather._clock - now.Clock), 0.0) / Weather._air.Dt * StepTakes : 0.0
                    });
                }
            }
        }

        // A planet's new weather that has not begun, as the game has it when the first of the ground is there; on the made-up planet, or the ground that is asked for (Sky.TestGround).
        private static WeatherMap Unbegun(MadeUpTime time)
        {
            var ground = new WeatherMap();
            ground.MakeUp();
            if (!string.IsNullOrEmpty(Sky.TestGround))
                GroundSurvey.Open(Sky.TestGround, Planets.Now.Sky.Key);
            var made = new WeatherMap { _radius = ground._radius, _name = "made up", _seed = TestSeed ^ NewMark, _time = time };
            made.Inherit(ground);
            made.GroundKnown();
            time.Weather = made;
            time.Seed = made._seed;
            return made;
        }

        // So many seconds of the player's go by.
        private void Passes(double seconds)
        {
            var time = (MadeUpTime)_time;
            for (double end = time.Seconds + seconds; time.Seconds < end;)
                if (!Round(_generation) && !Turn(_generation))
                    time.Rest(8);
        }

        /// <summary>
        /// How fast the clock goes that the sky, the cells, the rain and the lightning go by, second by second, in every case in which it used to
        /// stand: after a load, a hot reload, switching on, a change of speed and a pause. `all`: every second is written out.
        /// </summary>
        public static string PaceCheck(bool all)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');

            // What was seen from a moment on, for so many seconds: the way the shown clock went in each of them.
            List<double> Rates(MadeUpTime time, double from, double seconds)
            {
                var rates = new List<double>();
                MadeUpTime.Seen[] seen = time.All.Where(one => one.At >= from && one.At <= from + seconds + 0.02).ToArray();
                for (int n = 60; n < seen.Length; n += 60)
                    rates.Add((seen[n].Clock - seen[n - 60].Clock) / (seen[n].At - seen[n - 60].At));
                return rates;
            }

            string Told(List<double> rates, string form)
            {
                int first = all ? rates.Count : Math.Min(rates.Count, 12);
                var text = new StringBuilder();
                for (int n = 0; n < first; n++)
                    text.Append(n == 0 ? string.Empty : " ").Append(rates[n].ToString(form, c));
                if (first < rates.Count)
                    text.Append(" ... (" + rates.Count + " seconds: least " + rates.Min().ToString(form, c) + ", most " + rates.Max().ToString(form, c) + ")");
                return text.ToString();
            }

            // A stretch of time looked at: the rate in every second of it within 2 % of what is wanted (`first`: in the first second within that share), at no moment standing, and never a jump.
            void Look(MadeUpTime time, double from, double seconds, double wanted, string what, double first = 0.02, int late = 0, bool keeps = true)
            {
                Line(Judged(time, from, seconds, wanted, first, late, keeps, out string seen), what + "; " + seen);
            }

            bool Judged(MadeUpTime time, double from, double seconds, double wanted, double first, int late, bool keeps, out string text)
            {
                List<double> rates = Rates(time, from, seconds);
                MadeUpTime.Seen[] seen = time.All.Where(one => one.At >= from && one.At <= from + seconds).ToArray();
                double least = seen.Skip(1).Select(one => one.Rate).DefaultIfEmpty(-1.0).Min(), jump = 0.0, owed = seen.Select(one => one.Owed).DefaultIfEmpty(0.0).Max();
                int blind = 0;
                for (int n = 1; n < seen.Length; n++)
                {
                    double gone = seen[n].Clock - seen[n - 1].Clock, dt = seen[n].At - seen[n - 1].At;
                    jump = Math.Max(jump, Math.Max(gone - Math.Max(Math.Max(seen[n].Rate, seen[n - 1].Rate), wanted) * dt, -gone));
                    // (What the cells ask for: CloudCells.Begin.)
                    if (keeps && seen[n].At > from + 1.0 && seen[n].Ahead < Math.Max(10.0, Math.Min(0.5 * seen[n].Rate, 400.0)) - 1e-6)
                        blind++;
                }

                double[] suns = time.Suns.Where(one => one.Key >= from && one.Key <= from + seconds).Select(one => Math.Abs(one.Value)).ToArray();
                double sun = suns.Length > 0 ? suns.Max() : 0.0;
                bool even = rates.Count >= (int)seconds - 1;
                for (int n = late; n < rates.Count; n++)
                    even &= Math.Abs(rates[n] - wanted) <= (n == 0 ? first : 0.02) * wanted;
                string form = wanted < 10.0 ? "0.000" : "0";
                text = "the clock that is shown goes, second by second, at "
                    + Told(rates, form) + ". At its slowest " + least.ToString(form, c) + ", greatest jump " + jump.ToString("0.0000", c) + " s; the weather is known " + seen.Min(one => one.Ahead).ToString("0", c) + " to "
                    + seen.Max(one => one.Ahead).ToString("0", c) + " s ahead of it" + (blind > 0 ? " (TOO LITTLE for the cells at " + blind + " looks)" : string.Empty) + "; at the most " + (1000.0 * owed).ToString("0", c)
                    + " ms of work waiting; the sun of its " + suns.Length + " steps under the world's " + sun.ToString("0.0", c) + " s at the most from it";
                return even && least > 0.0 && jump < 1e-3 * Math.Max(wanted, 1.0) && blind == 0 && (owed < 1.0 || !keeps) && sun < 11.0;
            }

            WeatherMap was = _now;
            float speed = WeatherState.SkySpeed, deep = WeatherState.WeatherDepth;
            try
            {
                Resolved.Fresh();
                string size = "on a planet of " + (Sky.TestRadius / 1000f).ToString("0", c) + " km, ";

                // The world is loaded.
                WeatherState.SkySpeed = 1f;
                Conditions.Clear();
                var time = new MadeUpTime();
                WeatherMap weather = Unbegun(time);
                _now = weather;
                bool there = weather.Prepared(_generation);
                double world = time.World, began = time.Seconds;
                double off = weather._sky.WorldAt(weather._clock + weather._owed) - world;
                Line(there && Math.Abs(off) < 0.05, size + "a weather met for the first time is there after " + weather._runInWhole + " quick steps; the world's clock, laid beside it, is " + off.ToString("0.000", c) + " s off");
                weather.Passes(150.0);
                Look(time, time.All[0].At, 148.0, 1.0, "loaded at time speed 1");       // (from the first moment at which there is weather to be seen)
                Line(true, "(a step of the weather is " + weather._ordinary.ToString("0", c) + " s here: " + (time.Steps - weather._runInWhole) + " of them in those 150 s)");

                // A hot reload: the weather as it stands, taken up by another object three seconds later.
                double shown = time.All[time.All.Count - 1].Clock;
                byte[] packed = weather.Pack();
                var next = new MadeUpTime { World = time.World + 3.0, Seed = weather._seed };
                weather = Unpack(packed, out string why);
                weather._time = next;
                next.Weather = weather;
                _now = weather;
                Conditions.Clear();
                weather.GoThrough(_generation);
                weather.Prepared(_generation);
                double back = next.All[0].Clock;
                weather.Passes(70.0);
                Look(next, 0.0, 68.0, 1.0, "after a hot reload at time speed 1");
                Line(Math.Abs(back - shown) < 0.05, "and what is shown goes on from where it was: " + (back - shown).ToString("0.000", c) + " s from it");
                time = next;

                // Begun afresh at time speed 1, where nothing was shown before.
                var third = new MadeUpTime { World = time.World };
                Conditions.Clear();
                WeatherMap on = Unbegun(third);
                _now = on;
                on.Prepared(_generation);
                on.Passes(20.0);
                Look(third, third.All[0].At, 18.0, 1.0, "begun at time speed 1, after " + on._runInWhole + " quick steps");

                // A planet left, and come back to: at once, after a while, and long after. (By way of what the world keeps of it: WeatherMap.KeepNew.cs.)
                _now = weather;
                Conditions.Clear();
                weather.Shows(_generation);
                SeenWeather left = weather.AsSeen();
                double before = weather._clock + weather._owed;
                foreach (double away in new[] { 0.0, 3000.0, 400000.0 })
                {
                    var after = new MadeUpTime { World = time.World + away };
                    WeatherMap again = Unbegun(after);
                    again._seen = left;
                    _now = again;
                    Conditions.Clear();
                    again.GoThrough(_generation);
                    again.Prepared(_generation);
                    again.Passes(20.0);
                    double seen = after.All[0].Clock, cover = 0.0;
                    for (int at = 0; at < FN; at++)
                        cover += again._air.Cover[at] * FineCos[at / FineW] / (FN * 0.6366);
                    Line(Math.Abs(seen - before - away) < 0.05 && cover > 0.02 && cover < 0.95, "left for " + away.ToString("#,0", c) + " s and come back to, it is " + (seen - before).ToString("#,0", c) + " s later there, after "
                        + again._runInWhole + " quick steps; cloud over " + (100.0 * cover).ToString("0", c) + "% of it");
                    Look(after, after.All[0].At, 18.0, 1.0, "and at time speed 1");
                }

                // One left in the middle of its first quick steps, and come back to at once. Nothing had been seen of it, so there is nothing of it to keep: it begins once more.
                {
                    var first = new MadeUpTime { World = time.World, Leaves = 30 };
                    WeatherMap begun = Unbegun(first);
                    _now = begun;
                    Conditions.Clear();
                    bool done = begun.Prepared(_generation);
                    SeenWeather kept = begun.AsSeen();
                    var after = new MadeUpTime { World = first.World };
                    WeatherMap again = Unbegun(after);
                    again._seen = kept;
                    _now = again;
                    again.GoThrough(_generation);
                    again.Prepared(_generation);
                    double beside = again._sky.WorldAt(again._clock + again._owed) - after.World;
                    again.Passes(20.0);
                    Line(!done && first.Steps == 30 && kept == null && again._runInWhole == begun._runInWhole && Math.Abs(beside) < 0.05 && again._ordinary > 0f, "left after 30 of its " + begun._runInWhole + " quick steps and come back to at once, it begins once more, with "
                        + again._runInWhole + "; the world's clock, laid beside it, is " + beside.ToString("0.000", c) + " s off");
                    Look(after, after.All[0].At, 18.0, 1.0, "and at time speed 1");
                }

                _now = weather;
                Conditions.Clear();
                weather.Shows(_generation);

                // Somebody lets go of what is shown, at the worst moment: after the model has looked whether it is there, and before it hands its step on.
                began = time.Seconds;
                weather._toldClock = double.NaN;
                Conditions.Clear();
                weather.HandOver();
                weather.Passes(20.0);
                Look(time, began + 0.02, 18.0, 1.0, "let go of by somebody else and given out again, at time speed 1");

                // Held, and let go.
                void Hold(double seconds)
                {
                    float had = WeatherState.SkySpeed;
                    double at = time.Seconds;
                    WeatherState.SkySpeed = 0f;
                    time.Paused = true;
                    weather.Passes(seconds);
                    List<double> still = Rates(time, at + 0.1, seconds - 1.0);
                    Line(still.Count > 5 && still.All(rate => rate == 0.0), "held for " + seconds.ToString("0", c) + " s at time speed " + had.ToString("0", c) + ", it stands: the most it goes in a second is " + still.Max().ToString("0.0", c) + " s");
                    WeatherState.SkySpeed = had;
                    time.Paused = false;
                }

                Hold(300.0);
                began = time.Seconds;
                weather.Passes(70.0);
                Look(time, began + 0.02, 68.0, 1.0, "held for 300 s and let go, at time speed 1");

                // What the owner sets while a step is a minute away, and while the weather is held.
                foreach (bool held in new[] { false, true })
                {
                    if (held)
                        WeatherState.SkySpeed = 0f;
                    WeatherState.WeatherDepth *= 1.1f;
                    weather.Passes(1.2);
                    using (ConditionsView now = Conditions.Take(time.Now))
                        Line(now.Old.Depth == weather._air.Depth && now.New.Depth == weather._air.Depth && weather._air.Depth == NewDepth * Resolved.Now.Planet.AirDepth, "what the owner sets is in what is shown within 1.2 s" + (held ? ", held" : " at time speed 1")
                            + " (the weather's depth now " + now.New.Depth.ToString("0", c) + " m)");
                }

                WeatherState.SkySpeed = 1f;
                WeatherState.WeatherDepth = deep;
                weather.Passes(5.0);

                // One of the controls that work on what the model carries from step to step, moved and put back at time speed 1: each time the weather is brought round
                // to it in quick steps between its own (WeatherMap.Turn.cs), and what is shown glides over to it. The clock that is shown goes on as before.
                foreach (float moist in new[] { 1.6f, 1f })
                {
                    int turns = weather._turns;
                    began = time.Seconds;
                    WeatherState.ModelMoisture = moist;
                    Resolved.Fresh();
                    weather.Passes(12.0);
                    Look(time, began + 0.02, 10.0, 1.0, "Moisture moved to " + moist.ToString("0.0", c) + " at time speed 1, and the weather brought round to it " + (weather._turns - turns) + " time" + (weather._turns - turns == 1 ? "" : "s"));
                    if (weather._turns != turns + 1)
                        Line(false, "(it was not brought round to it)");
                }

                // The check itself, checked: a clock that stands for half a second, and one that runs a thirtieth too fast, are seen.
                foreach (double wrong in new[] { 0.0, 1.0 + 1.0 / 30.0 })
                {
                    double at = time.Seconds;
                    weather.Passes(2.0);
                    Conditions.Pace(0L, weather._seed, wrong, time.Now);
                    weather.Passes(wrong == 0.0 ? 0.5 : 3.0);
                    Conditions.Pace(0L, weather._seed, 1.0, time.Now);
                    weather.Passes(6.0 - (time.Seconds - at));
                    Line(!Judged(time, at + 0.02, 5.0, 1.0, 0.02, 0, true, out _), "a clock that " + (wrong == 0.0 ? "stood for half a second" : "ran a thirtieth too fast for three") + " would be found out here");
                }

                // Faster, and slower. (On a small planet no step may be longer than some forty seconds. Where so many of them as are wanted cannot be taken in a second,
                // the clock that is shown must go as fast as they come, and as evenly.)
                void Turn(float to, double seconds, double wanted, string what, double first = 0.02, int late = 0)
                {
                    WeatherState.SkySpeed = to;
                    double at = time.Seconds;
                    weather.Passes(0.5 * seconds);
                    double half = time.Seconds, stood = weather._clock;
                    weather.Passes(0.5 * seconds + 1.5);
                    bool able = weather._air.Dt / time.StepTakes > 1.2 * to;
                    if (!able)
                    {
                        wanted = (weather._clock - stood) / (time.Seconds - half);
                        what += " (the longest step is " + weather._air.Dt.ToString("0", c) + " s here, and the model can do " + wanted.ToString("0", c) + ")";
                    }

                    Look(time, at + 0.02, seconds, wanted, what, first, late, able);
                }

                double soon = weather._ordinary < 60f ? 0.1 : 0.02;     // (At time speed 1 the weather is known for less of the time to come where the steps are short: a fast clock gets up speed there in its first second.)
                Turn(120f, 30.0, 120.0, "from 1 to 120", soon);
                Turn(1f, 70.0, 1.0, "from 120 to 1");
                Turn(120f, 5.0, 120.0, "and to 120 again", soon);
                Hold(300.0);
                Turn(120f, 20.0, 120.0, "held for 300 s and let go, at 120");
                Turn(480f, 20.0, 480.0, "from 120 to 480, where it has to get up speed in the first second", 0.1);
                Turn(2000f, 20.0, 2000.0, "from 480 to 2,000, the same", 0.1);
                Turn(1f, 70.0, 1.0, "from 2,000 to 1, where it runs down in the first two", 0.02, 2);

                // More than it can do: the clock that is shown goes as fast as the steps come, and evenly.
                WeatherState.SkySpeed = 120f;
                weather.Passes(3.0);
                time.StepTakes = 0.120;
                WeatherState.SkySpeed = 5000f;
                began = time.Seconds;
                double stood = weather._clock;
                weather.Passes(20.0);
                double half = time.Seconds;
                stood = weather._clock;
                weather.Passes(10.0);
                double can = (weather._clock - stood) / (time.Seconds - half);
                Look(time, began + 0.02, 18.0, can, "from 120 to 5,000, where a step takes 120 ms and the model can do " + can.ToString("0", c) + " (and the first second goes into getting ahead)", 0.02, 1, false);
                time.StepTakes = 0.030;
                WeatherState.SkySpeed = 120f;
                weather.Passes(10.0);

                // The PC does something else for five seconds: nothing is stepped, and nothing piles up.
                time.Go(5.0);
                int steps = time.Steps;
                began = time.Seconds;
                weather.Passes(20.0);
                Look(time, began + 0.5, 18.0, 120.0, "after five seconds in which the PC did something else, at 120");
                MadeUpTime.Seen[] round = time.All.Where(one => one.At > began - 6.0 && one.At < began + 1.0).ToArray();
                Line(round.Zip(round.Skip(1), (a, b) => b.Clock - a.Clock).All(gone => gone >= 0.0 && gone < 2.1), "(the shown clock stood at the newest step meanwhile, " + (round.Count(one => one.Rate == 0.0) / 60.0).ToString("0.0", c) + " s of them, and went on from there)");
            }
            finally
            {
                WeatherState.SkySpeed = speed;
                WeatherState.WeatherDepth = deep;
                WeatherState.ModelMoisture = 1f;
                _generation++;
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }

        /// <summary>The steps taken in a minute of the player's at each of some time speeds, and the work that waited at the most.</summary>
        public static string PaceMinutes()
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            WeatherMap was = _now;
            float speed = WeatherState.SkySpeed;
            try
            {
                Resolved.Fresh();
                WeatherState.SkySpeed = 1f;
                Conditions.Clear();
                var time = new MadeUpTime();
                WeatherMap weather = Unbegun(time);
                _now = weather;
                weather.Prepared(_generation);
                foreach (float at in new[] { 0f, 1f, 120f, 480f, 2000f })
                {
                    WeatherState.SkySpeed = at;
                    weather.Passes(5.0);
                    int steps = time.Steps;
                    double began = time.Seconds, from = weather._clock;
                    weather.Passes(60.0);
                    MadeUpTime.Seen[] seen = time.All.Where(one => one.At >= began).ToArray();
                    double owed = seen.Max(one => one.Owed), wanted = at * 60.0, went = seen[seen.Length - 1].Clock - seen[0].Clock;
                    int done = time.Steps - steps;
                    double step = done > 0 ? (weather._clock - from) / done : weather._ordinary;
                    bool able = weather._air.Dt / time.StepTakes > 1.2 * at;
                    if (!able)
                        wanted = weather._clock - from;     // (as fast as the steps come, and no faster)
                    bool holds = owed < 1.0 && Math.Abs(done * step - wanted) <= 2.0 * step && Math.Abs(went - wanted) <= 0.01 * wanted + 0.001;
                    said.Append(holds ? "  ok     " : "  FAULT  ").Append("a minute at time speed " + at.ToString("0", c) + ": " + done + " steps of " + step.ToString("0", c) + " s on " + weather._air.Threads + (weather._air.Threads > 1 ? " threads" : " thread")
                        + ", the clock that is shown went " + went.ToString("0.0", c) + " s, and at the most " + (1000.0 * owed).ToString("0", c) + " ms of work waited"
                        + (able ? string.Empty : " (no step may be longer here, and no more of them can be taken in a second: " + (went / 60.0).ToString("0", c) + " times is as fast as it goes)") + "\n");
                }
            }
            finally
            {
                WeatherState.SkySpeed = speed;
                _generation++;
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }
    }
}
