using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    // The checks of the new weather that need to see inside it, run outside the game (tools\state-check.ps1 -New).
    internal sealed partial class WeatherMap
    {
        private static WeatherMap MadeUpNew()
        {
            var made = new WeatherMap { _new = true };
            made.MakeUp();
            made._air.Threads = QuickThreads;       // (the result is the same for any number of them, which is checked below)
            return made;
        }

        // Steps as the game takes them, with the survey followed before each.
        private void Followed(int steps, int over)
        {
            for (int n = 0; n < steps; n++)
            {
                Told(double.NaN, over);
                Step();
            }
        }

        /// <summary>
        /// The same as StateCheck, for the new weather: it is run `first` steps, copied out, made again as a new object and run `then` steps
        /// more, and has to come out the same, bit for bit, as without the break; then with one thing spoiled each time, which has to show.
        /// Besides: with another number of threads; part of the way to a finer reading of the ground; in the middle of a quick start; pressed as a
        /// planet that has been left is kept. And a state of today's weather is still read, and is told from the new one's.
        /// </summary>
        private static string StateCheckNew(int first, int then)
        {
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            void Equal(byte[] wanted, byte[] got, string what)
            {
                string unlike = Unlike(wanted, got);
                Line(unlike.Length == 0, what + (unlike.Length == 0 ? ": the same, bit for bit" : ": NOT the same in: " + unlike));
            }

            WeatherMap was = _now;
            Resolved.Fresh();
            try
            {
                var watch = Stopwatch.StartNew();
                WeatherMap straight = MadeUpNew();
                straight.Advance(first + then);
                byte[] wanted = straight.Pack();
                said.Append("  the new weather, " + (first + then) + " steps without a break: " + straight.Print() + " (" + wanted.Length + " bytes; "
                    + (watch.Elapsed.TotalMilliseconds / Math.Max(first + then, 1)).ToString("0.0", CultureInfo.InvariantCulture) + " ms a step, on " + QuickThreads + " threads)\n");

                WeatherMap begun = MadeUpNew();
                begun.Advance(first);
                byte[] middle = begun.Pack();
                said.Append("  " + first + " steps, then copied out: " + begun.Print() + ", " + begun._air.SinceKept + " steps after the carried fields were last kept (they are every " + begun._air.Hold + ")\n");

                WeatherMap back = Unpack(middle, out string why);
                Line(back != null && back._new, "the bytes are made into a new weather again" + (back == null ? " (" + why + ")" : string.Empty));
                if (back == null)
                    return said.ToString();
                Line(!ReferenceEquals(back._air, begun._air) && !ReferenceEquals(back._air.Warm, begun._air.Warm) && !ReferenceEquals(back._land, begun._land) && !ReferenceEquals(back._sky, begun._sky),
                    "it is a new object, sharing no field with the one it was copied from");
                Equal(middle, back.Pack(), "copied out again at once");

                // (What was found at the last step is not kept, and is found out again from the state, as it stands at the end of the step and not
                // in the middle of it. So the map given out before the next step is not quite the last one: how far off it is, against what a step moves it.)
                byte[] before = new byte[FN * 12], after = new byte[FN * 12], next = new byte[FN * 12];
                begun.Fill(before, 0);
                back.Fill(after, 0);
                WeatherMap on = Unpack(middle, out _);
                on._air.Threads = QuickThreads;
                on.Step();
                on.Fill(next, 0);
                double found = Off(before, after, out string byPart), moved = Off(before, next, out string byPartMoved);
                Line(found < 1.2 * moved, "the map given out before the next step is the last one to " + found.ToString("0.000", CultureInfo.InvariantCulture) + " of 255 on the mean, and the next step moves it by "
                    + moved.ToString("0.000", CultureInfo.InvariantCulture) + " (cloud, rain, wind e, n, ground, dry, rising, climb, snowing, snow, wet: " + byPart + "; the step: " + byPartMoved + ")");
                Equal(middle, back.Pack(), "and giving it out changed nothing of the state");

                Array.Clear(begun._air.Warm, 0, FN);
                Array.Clear(begun._air.WarmKept, 0, FN);
                Array.Clear(begun._land.Water, 0, FN);
                begun._air.LowCount = 0;
                back._air.Threads = QuickThreads;
                back.Advance(then);
                Equal(wanted, back.Pack(), "put back and run " + then + " steps more (" + back.Print() + ")");
                var wantedMap = new byte[FN * 12];
                var gotMap = new byte[FN * 12];
                straight.Fill(wantedMap, 0);
                back.Fill(gotMap, 0);
                Line(Same(wantedMap, gotMap), "the map as today's drawing would be given it is the same, byte for byte");

                WeatherMap alone = Unpack(middle, out _);
                alone._air.Threads = 1;
                alone.Advance(Math.Min(then, 40));
                WeatherMap many = Unpack(middle, out _);
                many._air.Threads = 4;
                many.Advance(Math.Min(then, 40));
                Equal(alone.Pack(), many.Pack(), "one thread and four, " + Math.Min(then, 40) + " steps");

                Beside(middle, Math.Min(then, 40), Line, Equal);
                said.Append(Parts(Unpack(middle, out _)));

                WeatherMap pressed = Unpack(Unpress(Press(middle)), out _);
                Equal(middle, pressed.Pack(), "pressed and drawn out again, as the weather of a planet that was left is (" + (Press(middle).Length / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB)");

                // The check itself, checked.
                var spoils = new[]
                {
                    new KeyValuePair<string, Action<WeatherMap>>("the chance one draw further on", m => m._air.Chance = m._air.Chance * 6364136223846793005UL + 1UL),
                    new KeyValuePair<string, Action<WeatherMap>>("the clock one step late", m => m._air.Clock -= m._ordinary),
                    new KeyValuePair<string, Action<WeatherMap>>("one low left out", m => { if (m._air.LowCount > 0) m._air.LowCount--; }),
                    new KeyValuePair<string, Action<WeatherMap>>("the ground's heat forgotten", m => Array.Clear(m._air.Heat, 0, FN)),
                    new KeyValuePair<string, Action<WeatherMap>>("the water in the air over one cell changed", m => m._air.DampKept[FN / 2 + FineW / 3] += 0.25f),
                    new KeyValuePair<string, Action<WeatherMap>>("what has been put in since the last keeping forgotten", m => { Array.Clear(m._air.WarmSince, 0, FN); Array.Clear(m._air.DampSince, 0, FN); }),
                    new KeyValuePair<string, Action<WeatherMap>>("the high air's water forgotten", m => Array.Clear(m._air.HighDamp, 0, m._air.HighDamp.Length)),
                    new KeyValuePair<string, Action<WeatherMap>>("the steps since the last keeping miscounted", m => m._air.SinceKept++),
                    new KeyValuePair<string, Action<WeatherMap>>("the ground of one cell drier", m => m._land.Water[FN / 2 + FineW / 3] *= 0.5f),
                    new KeyValuePair<string, Action<WeatherMap>>("the sun's clock ten minutes off", m => m._sky.World += 600.0),
                    new KeyValuePair<string, Action<WeatherMap>>("the lying snow forgotten", m => Array.Clear(m.LaidSnow, 0, FN)),
                };

                foreach (KeyValuePair<string, Action<WeatherMap>> spoil in spoils)
                {
                    WeatherMap spoiled = Unpack(middle, out _);
                    spoiled._air.Threads = QuickThreads;
                    spoil.Value(spoiled);
                    spoiled.Advance(then);
                    string apart = Unlike(wanted, spoiled.Pack());
                    Line(apart.Length > 0, "put back with " + spoil.Key + ", it does not come out the same" + (apart.Length > 0 ? " (" + apart.Split(',').Length + " blocks differ)" : " (IT DOES: the check cannot see this)"));
                }

                // Part of the way to a finer reading of the ground.
                string eased = EasedCheck(middle, Line, Equal);
                if (eased.Length > 0)
                    said.Append(eased);

                // In the middle of a quick start, with its longer steps.
                WeatherMap quick = MadeUpNew();
                quick._air.Pace(true, 0f);
                quick._runInNew = 60;
                for (; quick._runInNew > 23; quick._runInNew--)
                    quick.Step();
                WeatherMap quickBack = Unpack(quick.Pack(), out _);
                Line(quickBack._runInNew == 23 && quickBack._air.Quick, "copied out in the middle of a quick start, it knows how much of that is left");
                quickBack._air.Threads = QuickThreads;
                foreach (WeatherMap one in new[] { quick, quickBack })
                {
                    for (; one._runInNew > 0; one._runInNew--)
                        one.Step();
                    one._air.Pace(false, 0f);
                    one.Advance(10);
                }

                Equal(quick.Pack(), quickBack.Pack(), "and goes through the rest of it, and on");

                // Left for a while, as a planet is: a short while is gone through in quick steps, and of a long one only the last. (The model is then as far past the moment as it is to keep ahead of it, or up to a quick step more.)
                foreach (double away in new[] { 3000.0, 400000.0 })
                {
                    WeatherMap gone = Unpack(middle, out _);
                    double stood = gone._clock + gone._owed, cover = 0.0;
                    gone.GoneBy(away);
                    int quickly = gone._runInNew;
                    for (; gone._runInNew > 0; gone._runInNew--)
                        gone.Step();
                    double off = gone._clock - stood - away;
                    for (int at = 0; at < FN; at++)
                        cover += gone._air.Cover[at] * FineCos[at / FineW] / (FN * 0.6366);
                    gone._air.Pace(false, 0f);
                    Line(off >= gone.Ahead(Speed) - 0.01 && off < gone.Ahead(Speed) + 600.0 && quickly <= RunInMost && cover > 0.02 && cover < 0.95 && gone.Print().Length > 0, "come back to after " + away.ToString("#,0", CultureInfo.InvariantCulture) + " s of its time, it has gone on: "
                        + quickly + " quick steps, the clock " + off.ToString("0", CultureInfo.InvariantCulture) + " s past the moment, cloud over " + (100.0 * cover).ToString("0", CultureInfo.InvariantCulture) + "% of it");
                }

                // The two weathers' states beside each other: each is read for what it is, and neither is taken for the other.
                WeatherMap today = new WeatherMap();
                today.MakeUp();
                today.Advance(5);
                byte[] old = today.Pack();
                WeatherMap oldBack = Unpack(old, out _);
                Line(oldBack != null && !oldBack._new && Unlike(old, oldBack.Pack()).Length == 0, "a state of today's weather is still read, as today's weather");
                byte[] other = (byte[])middle.Clone();
                other[4] ^= 0x40;
                Line(Unpack(other, out why) == null, "bytes of another layout are refused (" + why + ")");
                var cut = new byte[middle.Length / 2];
                Array.Copy(middle, cut, cut.Length);
                Line(Unpack(cut, out why) == null, "bytes cut short are refused (" + why + ")");
            }
            finally
            {
                _checkSystems = -1;
                _now = was;
            }

            return said.ToString();
        }

        /// <summary>
        /// The switch thrown while the weather runs on its own thread, as in the game: to the new weather, back, and what comes of an error in the
        /// new model; and a planet left and come back to. (What the game's thread does in all of this is done here, on the thread that calls.)
        /// </summary>
        public static string SwitchCheck()
        {
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            bool Until(Func<bool> there, double seconds)
            {
                for (long end = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency); Stopwatch.GetTimestamp() < end; Thread.Sleep(3))
                    if (there())
                        return true;
                return there();
            }

            byte[] Of(WeatherMap model)
            {
                lock (model.Stepping)
                    return model.Pack();
            }

            void Give(WeatherMap model, double seconds)
            {
                lock (Time)
                    model._owed += seconds;
            }

            bool Told(WeatherMap model)
            {
                using (ConditionsView now = Conditions.Take())
                    return now.Weather && now.New.Seed == model._seed;
            }

            WeatherMap was = _now;
            float testNew = Sky.TestNew, fault = Sky.TestFault, times = Sky.TestFaultTimes, held = Sky.TestFaultClock, speed = WeatherState.SkySpeed;
            CultureInfo c = CultureInfo.InvariantCulture;
            try
            {
                Faults.Clear(Faults.NewModel);
                Sky.TestNew = -1f;
                var today = new WeatherMap();
                today.MakeUp();
                today.Advance(20);
                _now = today;
                Conditions.Clear();
                int mine = ++_generation;
                Task.Factory.StartNew(() => today.Run(mine, today._seed, true), TaskCreationOptions.LongRunning);
                Give(today, 5 * StepSeconds + 1);
                Line(Until(() => today._clock >= 25 * StepSeconds, 20.0) && Until(() => Told(today), 5.0), "today's weather runs on its own thread, and is told");

                // On.
                Sky.TestNew = 1f;
                long began = Stopwatch.GetTimestamp();
                Change(null);
                WeatherMap fresh = _now;
                byte[] stood = Of(today);
                bool there = Until(() => Told(fresh), 60.0);
                double took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                Line(there && fresh._new && took < 12.0, "switched on, the new weather is there after " + took.ToString("0.0", c) + " s, of which " + fresh._runInWhole + " quick steps on " + QuickThreads + " threads (with whatever else this PC is doing)");
                // (The new weather keeps its own time by the computer's clock, at the time speed: WeatherMap.Pace.cs. Its ways are looked at closely by tools\pace-check.ps1.)
                WeatherState.SkySpeed = 120f;
                double from = fresh._clock;
                began = Stopwatch.GetTimestamp();
                Give(today, 3 * StepSeconds);
                bool went = Until(() => fresh._clock >= from + 3.0 * fresh._ordinary, 20.0);
                took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                Line(went && took > 0.5 && Until(() => fresh._air.Threads == 1, 5.0), "and steps by the clock, " + fresh._ordinary.ToString("0", c) + " s at a time, on one thread: three of them in " + took.ToString("0.0", c) + " s at time speed 120");
                WeatherState.SkySpeed = 0f;
                Line(Until(() => Conditions.Stands(0L, fresh._seed, Stopwatch.GetTimestamp(), out double shown, out double newest) && newest == fresh._clock && shown < newest, 5.0), "each step is told: the newest of the conditions are those of its clock, ahead of what is shown");
                // (The map for today's drawing is handed over twice a second, and is only another one after a step.)
                int Maps()
                {
                    lock (Sync)
                        return _sharedVersion;
                }

                Thread.Sleep(800);
                int first = Maps();
                Thread.Sleep(1400);
                int between = Maps() - first;
                from = fresh._clock;
                WeatherState.SkySpeed = 120f;
                Until(() => fresh._clock > from, 20.0);
                WeatherState.SkySpeed = 0f;
                Thread.Sleep(1400);
                int after = Maps() - first - between, steps = (int)Math.Round((fresh._clock - from) / fresh._ordinary);
                Line(between == 0 && steps > 0 && after == steps, "the drawing is told of another map at each step and not in between (" + between + " in 1.4 s held, and then " + after + " with " + steps + (steps == 1 ? " step)" : " steps)"));
                WeatherState.SkySpeed = 120f;
                Line(Same(stood, Of(today)) || Unlike(stood, Of(today)) == "clock", "today's weather does not step meanwhile, though it is given time");
                lock (Time)
                    today._owed = 0.0;
                stood = Of(today);

                // Off.
                var weak = new WeakReference(fresh._air);
                Sky.TestNew = -1f;
                Change(null);
                Line(ReferenceEquals(_now, today) && Unlike(stood, Of(today)).Length == 0 && Until(() => Told(today), 5.0), "switched off, today's weather goes on from where it stood, and is told again");
                fresh = null;
                bool gone = Until(() => { GC.Collect(); GC.WaitForPendingFinalizers(); return !weak.IsAlive; }, 10.0);
                Line(gone && Bank.Count == 0, "and nothing of the new weather is held in memory");
                double at = today._clock;
                Give(today, 2 * StepSeconds + 1);
                Line(Until(() => today._clock >= at + 2 * StepSeconds, 20.0), "and it steps again");

                // An error in the new model.
                Sky.TestNew = 1f;
                Change(null);
                WeatherMap failing = _now;
                Until(() => Told(failing), 60.0);
                Sky.TestFaultClock = 1000f;
                Sky.TestFaultTimes = 1f;
                Sky.TestFault = 13f;
                Line(Until(() => Faults.NewModel.Stopped, 10.0) && !NewWeather.On && NewWeather.Wanted, "an error in the new model stops it (" + Faults.NewModel.Message + "), and the switch, still on, says no");
                Sky.TestFault = 0f;
                Change(null);
                Line(ReferenceEquals(_now, today) && Until(() => Told(today), 5.0), "today's weather takes its place from where it stood");
                Sky.TestFaultClock = 1004f;
                Line(!NewWeather.On, "4 s on the new model is still stopped");
                Sky.TestFaultClock = 1006f;
                Line(NewWeather.On, "6 s on it is to be tried again");
                Change(null);
                WeatherMap here = _now;
                Line(here._new && !ReferenceEquals(here, failing) && Until(() => Told(here), 60.0) && !Faults.NewModel.Stopped, "and begins afresh, and is told");

                // The planet is left, and come back to. (Held meanwhile, so that the two can be laid beside each other.)
                double then = here._clock;
                Until(() => here._clock >= then + 5.0 * here._ordinary, 20.0);
                WeatherState.SkySpeed = 0f;
                Thread.Sleep(200);
                Conditions.Stands(0L, here._seed, Stopwatch.GetTimestamp(), out double stands, out _);
                PutBy();
                _generation++;
                var back = new WeatherMap { _new = true, _key = here._key, _radius = here._radius, _name = here._name, _seed = here._seed };
                back.Inherit(here);
                bool kept = back.TakeLeft();
                _now = back;
                Conditions.Clear();
                int again = _generation;
                began = Stopwatch.GetTimestamp();
                Task.Factory.StartNew(() => back.Run(again, back._seed, false), TaskCreationOptions.LongRunning);
                there = Until(() => Told(back), 30.0);
                took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                bool equal = there && back._clock == here._clock && back._air.LowCount == here._air.LowCount;
                for (int i = 0; i < FN && equal; i++)
                    equal = back._air.Warm[i] == here._air.Warm[i] && back._air.Damp[i] == here._air.Damp[i] && back.LaidSnow[i] == here.LaidSnow[i] && back._land.Height[i] == here._land.Height[i];
                Line(kept && equal, "a planet left and come back to has the weather it had, and it is told after " + took.ToString("0.00", c) + " s");
                Conditions.Stands(0L, back._seed, Stopwatch.GetTimestamp(), out double standsNow, out _);
                Line(Math.Abs(standsNow - stands) < 1e-6, "and what is shown of it is the moment at which it was left, to " + Math.Abs(standsNow - stands).ToString("0.000000", c) + " s");
                using (ConditionsView now = Conditions.Take())
                    Line(now.Weather, "(" + Conditions.Keeps() + ")");
            }
            finally
            {
                _generation++;
                Thread.Sleep(100);
                ForgetLeft();
                Sky.TestNew = testNew;
                Sky.TestFault = fault;
                Sky.TestFaultTimes = times;
                Sky.TestFaultClock = held;
                WeatherState.SkySpeed = speed;
                Faults.Clear(Faults.NewModel);
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }

        // How far two maps are from each other, on the mean of all their bytes and for each of the twelve to a cell.
        private static double Off(byte[] one, byte[] other, out string each)
        {
            double all = 0.0;
            var parts = new double[12];
            for (int n = 0; n < FN * 12; n++)
                parts[n / (FN * 4) * 4 + n % 4] += Math.Abs(one[n] - other[n]);
            var said = new StringBuilder();
            for (int k = 0; k < 11; k++)
            {
                all += parts[k];
                said.Append(k > 0 ? " " : string.Empty).Append((parts[k] / FN).ToString("0.00", CultureInfo.InvariantCulture));
            }

            each = said.ToString();
            return all / (FN * 11.0);
        }

        // A finer reading of the ground comes in while the weather runs: it is taken up over so many steps, a weather put back half way goes
        // through the rest as the other does, it ends on the reading itself, and nothing jumps on the way.
        private static string EasedCheck(byte[] middle, Action<bool, string> line, Action<byte[], byte[], string> equal)
        {
            const int Over = 40;
            WeatherMap one = Unpack(middle, out _);
            one._air.Threads = QuickThreads;
            one.Step();
            // (The survey in hand is the made-up planet's. A reading with other ground on a good part of it is laid in its place: everything that was dry is wetter, and the hills are higher.)
            GroundSurvey first = GroundSurvey.Now;
            float usual = one.Moved(2);
            GroundSurvey finer = GroundSurvey.Altered(first, 0.15f, 1.3f);
            try
            {
                one.Followed(15, Over);
                byte[] half = one.Pack();
                WeatherMap other = Unpack(half, out _);
                other._air.Threads = QuickThreads;
                float most = 0f;
                for (int n = 0; n < 15; n++)
                    most = Math.Max(most, one.Moved(1, Over));
                other.Followed(15, Over);
                equal(one.Pack(), other.Pack(), "copied out part of the way to a finer reading of the ground, and put back");
                one.Followed(Over, Over);
                bool there = !one._land.Moving;
                for (int i = 0; i < FN && there; i++)
                    there = one._land.Height[i] == finer.Height[i] && one._land.Water[i] == finer.Water[i];
                line(there, "the finer reading is taken up whole at the end of it, to the bit");
                line(most < 3f * usual + 0.01f, "and nothing jumps on the way: the most the cloud of a step moves, as a mean over the planet, is " + most.ToString("0.0000", CultureInfo.InvariantCulture)
                    + " while it is taken up and " + usual.ToString("0.0000", CultureInfo.InvariantCulture) + " without (taken up in one step it would be " + Unpack(half, out _).Moved(1, 1).ToString("0.0000", CultureInfo.InvariantCulture) + ")");
            }
            finally
            {
                GroundSurvey.Altered(first, 0f, 1f);
            }

            return string.Empty;
        }

        // The slow sums of a step, eight at a time (AirModel.Wide.cs) and one at a time as they are written to be read: the same numbers?
        private static void Beside(byte[] middle, int steps, Action<bool, string> line, Action<byte[], byte[], string> equal)
        {
            if (!AirModel.Wide)
            {
                line(true, "this processor, or the system under it, does not do eight sums at a time: there is only the plain form here");
                return;
            }

            WeatherMap wide = Unpack(middle, out _), plain = Unpack(middle, out _);
            wide._air.Threads = plain._air.Threads = QuickThreads;
            var told = new Condition[FN];
            var wanted = new Condition[FN];
            wide.Advance(steps);
            wide._air.Tell(told);
            try
            {
                AirModel.Plain = true;
                plain.Advance(steps);
                plain._air.Tell(wanted);
            }
            finally
            {
                AirModel.Plain = false;
            }

            equal(plain.Pack(), wide.Pack(), "the slow sums done eight at a time and one at a time, " + steps + " steps");
            int unlike = 0;
            for (int at = 0; at < FN; at++)
                unlike += told[at].Equals(wanted[at]) ? 0 : 1;
            line(unlike == 0, "and what they tell" + (unlike == 0 ? ": the same, bit for bit" : ": NOT the same in " + unlike + " cells"));
        }

        // What a step costs on one thread, and what is done after it.
        private static string Parts(WeatherMap model)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            model._air.Threads = 1;
            model.Advance(2);
            Conditions cells = Conditions.Blank();
            string Took(Action what)
            {
                var all = new List<double>();
                for (int n = 0; n < 12; n++)
                {
                    long began = Stopwatch.GetTimestamp();
                    what();
                    all.Add((Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency);
                }

                all.Sort();
                return all[all.Count / 2].ToString("0.0", c) + " ms (at best " + all[0].ToString("0.0", c) + ")";
            }

            // (The object and its model, its ground and its fields of today's kind; the conditions that are given out and the survey are not in it.)
            long held = GC.GetTotalMemory(true);
            WeatherMap another = Unpack(model.Pack(), out _);
            another._air.Threads = 1;
            another.Advance(2);
            held = GC.GetTotalMemory(true) - held;
            GC.KeepAlive(another);
            return "  a planet's new weather takes " + (held / 1048576.0).ToString("0", c) + " MB of memory while it runs\n  what it costs, with whatever else this PC is doing: a step of the model " + Took(model._air.Advance) + " on one thread, and what falls and lies " + Took(() => model.Lies(1f))
                + "; then, once for all the steps since the last time, the conditions " + Took(() => model.FillNew(cells)) + " on " + QuickThreads + " threads, and the fields of today's kind "
                + Took(() => model.OldFields(cells.Cells)) + " on as many as there are\n";
        }

        // How far the cloud moves in a step: the greatest of the mean changes over the planet, in so many steps.
        private float Moved(int steps, int over = 0)
        {
            float most = 0f;
            for (int n = 0; n < steps; n++)
            {
                Ready();
                var was = (float[])_air.Cover.Clone();
                if (over > 0)
                    Told(double.NaN, over);
                Step();
                double sum = 0.0, whole = 0.0;
                for (int at = 0; at < FN; at++)
                {
                    float area = FineCos[at / FineW];
                    sum += Math.Abs(_air.Cover[at] - was[at]) * area;
                    whole += area;
                }

                most = Math.Max(most, (float)(sum / whole));
            }

            return most;
        }
    }
}
