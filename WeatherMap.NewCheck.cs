using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
            var made = new WeatherMap ();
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
        /// planet that has been left is kept. And a state of the old weather system is refused.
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
                Line(back != null, "the bytes are made into a new weather again" + (back == null ? " (" + why + ")" : string.Empty));
                if (back == null)
                    return said.ToString();
                Line(!ReferenceEquals(back._air, begun._air) && !ReferenceEquals(back._air.Warm, begun._air.Warm) && !ReferenceEquals(back._land, begun._land) && !ReferenceEquals(back._sky, begun._sky),
                    "it is a new object, sharing no field with the one it was copied from");
                Equal(middle, back.Pack(), "copied out again at once");

                // A state as the weather before 22 December 2026 left it, without the three fields that came then: out of a hot reload, and out of a save.
                var plainly = new MemoryStream();
                begun._air.StateIsOlder = true;
                byte[] older = begun.Pack();
                var shelved = new AirState();
                shelved.Take(begun._air);
                begun._air.StateIsOlder = false;
                shelved.Write(new BinaryWriter(plainly));
                plainly.Position = 0;
                AirState again = AirState.Read(new BinaryReader(plainly));
                WeatherMap over = Unpack(older, out why);
                bool brought = over != null && over._air.StateIsOlder;
                if (brought)
                {
                    over._air.Threads = QuickThreads;
                    for (int n = 0; n < 40; n++)
                        over.Step();
                }

                var on40 = new AirState();
                if (brought)
                    on40.Take(over._air);
                Line(brought && !over._air.StateIsOlder && !on40.Astray() && over._air.LowCount > 0, "a state of the weather before this one is taken up, brought over at its first step, and goes on" + (over == null ? " (" + why + ")" : string.Empty));
                Line(again.Older && again.Fits() && !again.Astray(), "and what a world saved of that one is known by its fields and fits");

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
                    + moved.ToString("0.000", CultureInfo.InvariantCulture) + " (cloud, rain, wind e, n, ground, dry, rising, ground humidity, snowing, snow, wet: " + byPart + "; the step: " + byPartMoved + ")");
                Equal(middle, back.Pack(), "and giving it out changed nothing of the state");

                // Four adjacent places on the throwaway map. The wettest at the ground is dry aloft,
                // and the two half-full places have different temperatures and water content.
                int mistAt = FN / 2;
                var basin = on._air;
                basin.Land.Height[mistAt] = basin.Floor[mistAt] = 0f;
                basin.Region[mistAt] = basin.Depth * 0.12f;
                basin.GroundE[mistAt] = basin.GroundN[mistAt] = 0f;
                basin.Ts[mistAt] = 2f;
                Line(basin.MistHumidity(mistAt, 0.90f) > 0.96f && basin.MistHumidity(mistAt, 0.6f) == 0.6f,
                    "a cold calm basin only adds mist in already humid air");
                basin.GroundE[mistAt] = 7f;
                Line(basin.MistHumidity(mistAt, 0.9f) == 0.9f, "strong wind prevents pooling");
                basin.GroundE[mistAt] = basin.Region[mistAt] = 0f;
                Line(basin.MistHumidity(mistAt, 0.9f) == 0.9f, "a cold plain does not gain valley mist");
                Line(AirModel.LiftDust(2f, 1f, 0.07f, 0.3f, 0f) == 0f &&
                    AirModel.LiftDust(9f, 1f, 0.07f, 0.3f, 0f) == 0.07f &&
                    AirModel.LiftDust(2f, 1f, 1f, 0.3f, 0f) == 0.5f &&
                    AirModel.LiftDust(2f, 1f, 1f, 0.3f, 1f) < 0.03f &&
                    AirModel.LiftDust(9f, 1f, 1f, 0.95f, 1f) == 0f &&
                    AirModel.LiftDust(9f, 1f, 0f, 0f, 0f) == 0f, "dust respects weak settings, shelter and saturated air");
                for (int k = 0; k < 4; k++)
                {
                    int i = mistAt + k;
                    on._air.Ts[i] = k == 2 ? -5f : 15f;
                    on._air.Damp[i] = AirModel.Full(on._air.Ts[i]) * (k == 0 ? 0f : k == 3 ? 1.1f : 0.5f) / on._air.Thins[i];
                    on._air.HighDampF[i] = k < 2 ? 1f : 0f;
                }
                on._toldClock = double.NaN;
                on.Fill(next, 0);
                int mistByte = FN * 4 + mistAt * 4 + 3;
                Line(next[mistByte] == 0 && next[mistByte + 4] == 128 && next[mistByte + 8] == 128 && next[mistByte + 12] == 255,
                    "the ground mist map follows local relative humidity from dry to saturated, independently of humidity aloft");
                bool poles = true;
                foreach (int row in new[] { 0, 1, FineH - 2, FineH - 1 })
                {
                    int start = FN * 4 + row * FineW * 4 + 3;
                    for (int x = 1; x < FineW; x++)
                        poles &= next[start + x * 4] == next[start];
                }
                Line(poles, "ground mist at each pole is independent of longitude on the half-size map");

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

                // The other form there is of it, the one for the world's file (AirState): whatever a state is made of has to be in that as well.
                WeatherMap filed = Unpack(middle, out _);
                var state = new AirState();
                state.Take(filed._air);
                var form = new MemoryStream();
                state.Write(new BinaryWriter(form));
                filed.Advance(5);
                form.Position = 0;
                filed._air.PutBack(AirState.Read(new BinaryReader(form)));
                filed._clock = filed._air.Clock;
                Equal(middle, filed.Pack(), "copied out in the form for the world's file, and put back over a later state, it is all there (" + (form.Length / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB)");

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

                // A state of the old weather system, which is no more, is refused with a reason, and not taken for the new one's.
                byte[] oldLayout;
                using (var stream = new MemoryStream())
                using (var w = new BinaryWriter(stream, Encoding.UTF8))
                {
                    w.Write(PackMagic);
                    w.Write(PackLayout);
                    Block(w, "planet", o => { o.Write(0L); o.Write(TestSeed); o.Write(60000f); o.Write("made up"); });
                    w.Flush();
                    oldLayout = stream.ToArray();
                }

                Line(Unpack(oldLayout, out why) == null && why.IndexOf("old weather", StringComparison.Ordinal) >= 0, "a state of the old weather system is refused (" + why + ")");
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
        /// The weather run on its own thread, as in the game: begun, stepped by the clock and told; what comes of an error in the model;
        /// and a planet left and come back to. (What the game's thread does in all of this is done here, on the thread that calls.)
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

            bool Told(WeatherMap model)
            {
                using (ConditionsView now = Conditions.Take())
                    return now.Weather && now.New.Seed == model._seed;
            }

            // Begun as Begin begins a planet's weather that the world has nothing of: on the made-up planet's ground, from a clear sky, by a quick start.
            WeatherMap Fresh(WeatherMap ground)
            {
                _generation++;
                var begun = new WeatherMap { _key = ground._key, _radius = ground._radius, _seed = TestSeed ^ NewMark, _name = "made up" };
                begun.Inherit(ground);
                begun.GroundKnown();
                _now = begun;
                Conditions.Clear();
                int generation = _generation;
                Task.Factory.StartNew(() => begun.Run(generation, begun._seed, false), TaskCreationOptions.LongRunning);
                return begun;
            }

            WeatherMap was = _now;
            float fault = Sky.TestFault, times = Sky.TestFaultTimes, held = Sky.TestFaultClock, speed = WeatherState.SkySpeed;
            CultureInfo c = CultureInfo.InvariantCulture;
            try
            {
                Faults.Clear(Faults.NewModel);
                var ground = new WeatherMap();
                ground.MakeUp();
                WeatherState.SkySpeed = 0f;
                long began = Stopwatch.GetTimestamp();
                WeatherMap fresh = Fresh(ground);
                bool there = Until(() => Told(fresh), 60.0);
                double took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                Line(there && took < 30.0, "begun, the weather is there after " + took.ToString("0.0", c) + " s, of which " + fresh._runInWhole + " quick steps on " + QuickThreads + " threads (with whatever else this PC is doing)");
                // (The weather keeps its own time by the computer's clock, at the time speed: WeatherMap.Pace.cs. Its ways are looked at closely by tools\pace-check.ps1.)
                WeatherState.SkySpeed = 120f;
                double from = fresh._clock;
                began = Stopwatch.GetTimestamp();
                bool went = Until(() => fresh._clock >= from + 3.0 * fresh._ordinary, 20.0);
                took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                Line(went && took > 0.5 && Until(() => fresh._air.Threads == 1, 5.0), "and steps by the clock, " + fresh._ordinary.ToString("0", c) + " s at a time, on one thread: three of them in " + took.ToString("0.0", c) + " s at time speed 120");
                WeatherState.SkySpeed = 0f;
                Line(Until(() => Conditions.Stands(0L, fresh._seed, Stopwatch.GetTimestamp(), out double shown, out double newest) && newest == fresh._clock && shown < newest, 5.0), "each step is told: the newest of the conditions are those of its clock, ahead of what is shown");
                // (The map for the drawing is handed over twice a second, and is only another one after a step.)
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

                // An error in the model.
                WeatherMap failing = Fresh(ground);
                Until(() => Told(failing), 60.0);
                Sky.TestFaultClock = 1000f;
                Sky.TestFaultTimes = 1f;
                Sky.TestFault = 13f;
                // (It stands still, and the game thread's watch begins it again: looked at closely by StopCheck, in tools\fault-check.ps1.)
                Line(Until(() => Faults.NewModel.Stopped && _died == _generation, 10.0) && ReferenceEquals(_now, failing), "an error in the model stops it (" + Faults.NewModel.Message + "), and no other weather takes its place");
                Sky.TestFault = 0f;
                Sky.TestFaultClock = 1004f;
                Watch();
                Line(ReferenceEquals(_now, failing) && Faults.NewModel.Stopped, "4 s on the model is still stopped");
                Sky.TestFaultClock = 1006f;
                Watch();
                WeatherMap here = _now;
                Line(!ReferenceEquals(here, failing) && Until(() => Told(here), 60.0) && !Faults.NewModel.Stopped, "6 s on the watch begins it again, afresh, and it is told");

                // The planet is left, and come back to, by way of what the world keeps of it. (Held meanwhile, so that the two can be laid
                // beside each other. This is for the threads: all the rest of the keeping is looked at by tools\store-check.ps1.)
                double then = here._clock;
                Until(() => here._clock >= then + 5.0 * here._ordinary, 20.0);
                WeatherState.SkySpeed = 0f;
                // (Until the step in hand is done and told: the new weather's takes longer than one pause.)
                Thread.Sleep(700);
                string stands = TestShown(), later = stands;
                Until(() =>
                {
                    stands = later;
                    Thread.Sleep(700);
                    return (later = TestShown()) == stands;
                }, 20.0);
                Condition[][] cells = TestShownCells();
                var kept = (SeenWeather)CopySeen(here._key, here._seed);
                var bytes = new MemoryStream();
                kept.Write(new BinaryWriter(bytes));
                _generation++;
                bytes.Position = 0;
                WeatherMap back = TakeUpSeen(new BinaryReader(bytes), SeenLayout, here._key, here._seed, here._radius);
                back._name = here._name;
                _now = back;
                Conditions.Clear();
                int again = _generation;
                began = Stopwatch.GetTimestamp();
                Task.Factory.StartNew(() => back.Run(again, back._seed, true), TaskCreationOptions.LongRunning);
                there = Until(() => Told(back), 30.0);
                took = (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                bool same = there && TestShown() == stands;
                if (!same)
                    said.Append("         what is apart: " + TestApart(cells) + "\n");
                Line(same, "a planet left and come back to is seen as it was, to the bit (" + (bytes.Length / 1048576.0).ToString("0.0", c) + " MB, " + kept.Steps.Length + " steps), after " + took.ToString("0.00", c) + " s");
                using (ConditionsView now = Conditions.Take())
                    Line(now.Weather, "(" + Conditions.Keeps() + ")");

                // A hot reload: the newest step is told again. The high sheet in it is still on its way to where the model has it, and goes on from there.
                Monitor.Enter(back.Stepping);
                Conditions told = Conditions.Blank();
                back.FillNew(told);
                for (int at = 0; at < FN; at++)
                    told.Cells[at].High = back._high.Ice[at].X;
                told.InOrder();     // (the poles are evened, as in every step given out)
                byte[] state = back.Pack();
                back.LeaveHigh();
                Monitor.Exit(back.Stepping);
                _generation++;
                ReloadRecord.Send();
                ReloadRecord.Arrive();
                WeatherMap next = Unpack(state, out string whyNot), bare = Unpack(state, out whyNot);
                next._name = back._name;
                next.TakeHighBack();
                _now = next;
                Conditions.Clear();
                int third = _generation;
                Task.Factory.StartNew(() => next.Run(third, next._seed, true), TaskCreationOptions.LongRunning);
                there = Until(() => Told(next), 30.0);
                double Way(Condition[] one) => Enumerable.Range(0, FN).Max(at => Math.Abs((double)one[at].High - told.Cells[at].High));
                var had = Conditions.Blank();
                bare.FillNew(had);
                had.InOrder();
                double gone = there ? Way(TestShownCells()[1]) : double.NaN, without = Way(had.Cells);
                Line(gone == 0.0 && without > 0.0, "after a hot reload the high cloud of the newest step is as it was told, to the bit (" + gone.ToString("0.0000", c) + " apart at the most; without what was handed on for it, it would be " + without.ToString("0.0000", c) + " off)");
            }
            finally
            {
                _generation++;
                Thread.Sleep(100);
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

        /// <summary>
        /// The quick form of the step (AirModel.Wide.cs, AirModel.WideGround.cs) beside the plain one (AirModel.Step.cs), for tools\wide-check.ps1: the same weather of the made-up planet, or of the ground that Sky.TestGround names,
        /// stepped with each and with one, two and four threads, and compared after each of the numbers of steps: the whole state, and all that is told of it.
        /// </summary>
        private static string WideCheck(int[] after)
        {
            var said = new StringBuilder();
            CultureInfo c = CultureInfo.InvariantCulture;
            Resolved.Fresh();
            if (!AirModel.Wide)
                return "  none   this processor does not do eight sums at a time\n";
            string[] names = { "one thread", "two threads", "four threads" };
            int[] threads = { 1, 2, 4 };
            WeatherMap plain = MadeUpNew();
            WeatherMap[] wide = Array.ConvertAll(threads, n => MadeUpNew());
            var wanted = new Condition[FN];
            var told = new Condition[FN];
            int gone = 0;
            foreach (int to in after)
            {
                double[] took = new double[2];
                void Go(WeatherMap map, int on, int form)
                {
                    long began = Stopwatch.GetTimestamp();
                    map._air.Threads = on;
                    map.AdvanceAs(to - gone);
                    took[form] += (Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency;
                }

                try
                {
                    AirModel.Plain = true;
                    Go(plain, 4, 0);
                    plain._air.Tell(wanted);
                }
                finally
                {
                    AirModel.Plain = false;
                }

                byte[] state = plain.Pack();
                for (int n = 0; n < threads.Length; n++)
                {
                    Go(wide[n], threads[n], 1);
                    wide[n]._air.Tell(told);
                    string unlike = Unlike(state, wide[n].Pack());
                    int cells = 0;
                    for (int at = 0; at < FN; at++)
                        cells += told[at].Equals(wanted[at]) ? 0 : 1;
                    bool same = unlike.Length == 0 && cells == 0;
                    said.Append(same ? "  ok     " : "  FAULT  ").Append(to).Append(" steps, day ").Append((plain._clock / 86400.0).ToString("0.00", c)).Append(", ").Append(names[n]).Append(same ? ": the same as the plain form, bit for bit" : ": NOT the same as the plain form in: " + unlike + " " + cells + " cells of what is told").Append('\n');
                }

                gone = to;
            }

            return said.ToString();
        }

        // Steps with the threads that are set: nine in ten quick ones, as a planet's first weather is made, and then ordinary ones.
        private void AdvanceAs(int steps)
        {
            int last = Math.Max(steps / 10, 1);
            _air.Pace(steps > last, 0f);
            for (int n = 0; n < steps; n++)
            {
                if (n == steps - last)
                    _air.Pace(false, 0f);
                Step();
            }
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
            return "  a planet's new weather takes " + (held / 1048576.0).ToString("0", c) + " MB of memory while it runs\n  what it costs, with whatever else this PC is doing: a step of the model " + Took(model._air.Advance) + " on one thread; then, once for all the steps since the last time, the conditions " + Took(() => model.FillNew(cells)) + " on " + QuickThreads + " threads, and the fields of today's kind "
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
