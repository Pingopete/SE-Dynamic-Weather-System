using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WeatherSurfaces
{
    // A control that is moved shows within seconds, at any time speed.
    //
    // Some of the controls work on what the model finds out from its state, and show as soon as the step in hand is told again
    // (Told, in WeatherMap.New.cs). The strongest of them do not: Moisture, Sun's heat, How many lows and Planet's spin work on the
    // state that the model carries from step to step (how much water the air holds, how warm it is, which lows there are), and the
    // weather comes round to them only as it goes on. Half of it is there after some 0.6 of a crossing (the time air takes to go one
    // radius of the planet), nearly all after 2.4. At Time speed 1 that is hours of the player's, and a control that does nothing
    // for hours is taken for broken.
    //
    // So the model keeps a copy of its state about once a crossing, the last five of them. When one of the controls has
    // been moved and then left alone for a moment, the copy from three crossings back or a little more is taken, the controls are
    // set as they stand now, and it is stepped up to the present in quick steps, as the run-in does: the weather as it would be
    // had the controls stood so all that time. It is stepped on the stepping thread, between the steps of the weather that is shown, so that one keeps its
    // pace meanwhile. The last few steps it takes are the same as those of the weather that is shown, at the same moments; when
    // it has come to the newest of them it takes that weather's place. Its clock, its sun and so the cells' places and ages are
    // the same, so the same clouds swell or shrink. What is shown glides over from the one to the other in about two seconds of
    // the player's, and whatever was worked out ahead of that is made anew (CloudCells, by WeatherTurned).
    //
    // A weather that is young (one just taken up from the world's save, or handed over by a hot reload) has no copy from so far
    // back: its oldest is taken for the weather three crossings back then, so that the controls have as long to work. On a large
    // planet three crossings are more quick steps than there is time for, as with the run-in: it goes back as far as a hundred of
    // them go. Moved again meanwhile, the run is dropped and begun again.
    // Nothing is done while the weather is run in, nor where the clock runs so fast that four crossings go by in some twenty
    // seconds: the weather comes round by itself as quickly there. What the world keeps of the weather afterwards is the new one.
    internal sealed partial class WeatherMap
    {
        private const int PastMost = 5;                 // copies of the state kept,
        private const float PastApart = 0.75f;          // so many crossings apart: the oldest is three to three and three quarters back
        private const int RanMost = 64;                 // steps remembered, how each was taken
        private const double StillFor = 0.7;            // seconds of the player's that the controls have to stand still before the weather is brought round to them
        private const double GlideFor = 2.0;            // seconds of the player's over which what is shown goes over to it

        private readonly List<AirState> _past = new List<AirState>();       // the oldest first
        private readonly List<StepTaken> _ran = new List<StepTaken>();      // the last steps of the weather, the oldest first
        private readonly float[] _controls = new float[15], _controlsNow = new float[15];
        private bool _controlsKnown;
        private long _movedAt;                          // when the controls were last seen to change, and the weather has not been brought round to them since (0: it has)
        private Turning _turning;                       // the run under way
        private Conditions _glideFrom, _glideTo, _glideBy;     // a glide given out: where it begins and ends, and the step of the new weather that its end was mixed from (see Settles),
        private double _glideFromAt, _glideToAt;                // and the clocks of the first two (once let go of, they are written over for other steps)
        private int _turns;                             // runs that have come to an end (for the checks)

        // A run that brings the weather round to the controls as they stand.
        private sealed class Turning
        {
            public AirModel Air;                        // the weather as it would be with them, on its way to the present
            public readonly float[] Controls = new float[15];
            public int Quick;                           // quick steps still to go,
            public double To;                           // to this moment: a step of the weather that is shown, at or before what was shown when it began
            public AirState From;                       // its state at that moment, for the world's save
            public readonly List<StepTaken> Taken = new List<StepTaken>();      // its steps from there, as the world's save notes them
            public readonly List<Conditions> Told = new List<Conditions>();     // and what they told, as far as it may still be shown
            public long Began;                          // by the computer's clock
            public double Back;                         // seconds of the weather's that it went back
            public int Steps;
        }

        // ---- as the weather goes on (the stepping thread) -----------------------------------------------------------

        // After each step: how it was taken, and now and then a copy of the state.
        private void Ran()
        {
            _ran.Add(new StepTaken { Clock = _clock, Quick = _air.Quick, QuickStep = _air.QuickStep, Weather = _sky.Weather, World = _sky.World, Rate = _sky.Rate });
            if (_ran.Count > RanMost)
                _ran.RemoveAt(0);

            // (Only just after the model has kept its carried fields afresh: the state is at its smallest then.)
            if (_air.SinceKept != 0 || _past.Count > 0 && _clock - _past[_past.Count - 1].Clock < 0.98 * PastApart * _air.Crossing)
                return;
            AirState copy = null;
            if (_past.Count >= PastMost)
            {
                copy = _past[0];
                _past.RemoveAt(0);
            }

            (copy ?? (copy = new AirState())).Take(_air);
            _past.Add(copy);
        }

        // Once round, when there is no step to take: the controls are looked at, and the run goes on by a step if there is one. False if there was nothing to do.
        private bool Turn(int generation)
        {
            if (_air == null || generation != _generation || _runInNew > 0)
                return false;
            long now = _time.Now;
            Settles(now);
            Controls(Resolved.Now, _controlsNow);
            if (!_controlsKnown || !Alike(_controlsNow, _controls))
            {
                // (The first look: what stands is what the weather has. After that, a move.)
                if (_controlsKnown)
                {
                    _movedAt = Math.Max(now, 1L);
                    if (_turning != null)
                        Plugin.Log("Weather model: a control was moved again; the weather is brought round to it from the beginning.");
                    _turning = null;
                }

                Array.Copy(_controlsNow, _controls, _controls.Length);
                _controlsKnown = true;
                return false;
            }

            if (_turning != null)
                return GoesRound(generation);
            if (_movedAt == 0L || now - _movedAt < (long)(StillFor * Stopwatch.Frequency) || !Begins(now))
                return false;
            _movedAt = 0L;
            return true;
        }

        private static void Controls(Resolved use, float[] into)
        {
            into[0] = use.ModelMoisture; into[1] = use.ModelRising; into[2] = use.ModelLid; into[3] = use.ModelInstability; into[4] = use.ModelWind; into[5] = use.ModelSpin; into[6] = use.ModelLowsLikely;
            into[7] = use.ModelLowsSize; into[8] = use.ModelLowsStrength; into[9] = use.ModelHigh; into[10] = use.ModelRain; into[11] = use.ModelHeat; into[12] = use.ModelDust;
            // (These two are only the shape its cloud is told in; the way round is the quickest to show them.)
            into[13] = use.ModelArms; into[14] = use.ModelBreaks;
        }

        private static bool Alike(float[] one, float[] other)
        {
            for (int n = 0; n < one.Length; n++)
                if (one[n] != other[n])
                    return false;
            return true;
        }

        // The run begins, if it can. True if it has. (False: it is tried again at the next look, until it can, or there is nothing to do.)
        private bool Begins(long now)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            if (Speed * 20f >= 4f * _air.Crossing)
            {
                _movedAt = 0L;      // (the weather comes round by itself as soon)
                return false;
            }

            // (Not while a finer reading of the ground is being taken up, nor before the weather has taken a step of its own at or before what is shown: after a hot reload that is the next one.)
            if (_land.Moving || !Conditions.Stands(_key, _seed, now, out double shown, out _))
                return false;
            // (A weather taken up from the world's save was put together from a copy of its state at a step, and has not taken that step itself: the save's own list has it.)
            int at = _ran.FindLastIndex(step => step.Clock <= shown);
            StepTaken last;
            if (at >= 0)
                last = _ran[at];
            else
                lock (_shelf)
                {
                    at = _taken.FindLastIndex(step => step.Clock <= shown);
                    if (at < 0)
                        return false;
                    last = _taken[at];
                }
            double to = last.Clock;
            if (_past.Count == 0)
            {
                // (Handed over by a hot reload, or taken up from the world's save, it has not taken a copy of its own yet: the state as it stands is one.)
                var copy = new AirState();
                copy.Take(_air);
                _past.Add(copy);
            }

            // From the newest step at or before what is shown, the steps are those of the weather that is shown.

            var air = new AirModel { Land = _land, Sun = new AirSun(), Threads = QuickThreads };
            air.Sun.Axis = _sky.Axis;
            air.Sun.Start = _sky.Start;
            air.Sun.Day = _sky.Day;
            air.Sun.Weather = _sky.Weather;
            air.Sun.World = _sky.World;
            air.Sun.Rate = _sky.Rate;
            if (_sky.Own)
            {
                // (While it goes back to the world's sun it runs, or waits: that is not to go on for the hours that the quick steps go over. To this step it comes as it stood there, a day in a day.)
                air.Sun.World = last.Rate > 0.0 ? last.World + (to - last.Weather) / last.Rate : last.World;
                air.Sun.Weather = to;
                air.Sun.Rate = AirSun.Marked(1.0);
            }

            air.Pace(true, 0f);
            air.Measure();

            // How far back: three crossings, in which nearly all of what a control does comes round (tools\controls-check.ps1 -Soon), but
            // never more than the run-in's quick steps, which on a large planet are a part of one. From the newest copy that is as far back.
            double want = Math.Min(3.0 * air.Crossing, RunInMost * (double)air.Dt);
            AirState from = _past.FindLast(one => one.Clock <= to - want + 1.0) ?? _past[0];
            double back = to - from.Clock, way = back;

            // A weather that is young, as one just taken up from the world's save, has no copy so far back; and on a large planet the newest one that is
            // may be further back than there is time for. Its oldest copy (or the one before what is wanted) is taken then for the weather as it was
            // that far back: so the controls have as long to work in it, and nothing is drawn from the weather's past that it has not had.
            if (back < want - 1.0 || back > RunInMost * (double)air.Dt + 1.0)
                way = want;

            air.TakeUp(from);
            air.Clock = to - way;
            air.Air = _air.Air;
            air.Depth = _air.Depth;
            air.Density = _air.Density;
            air.Gravity = _air.Gravity;
            air.Warmer = _air.Warmer;
            air.By.Take(Resolved.Fresh());

            // As many quick steps as it takes, each as long as the others, to come to that step to the second.
            air.Pace(true, 0f);
            air.Measure();
            int quick = Math.Max((int)Math.Ceiling(way / air.Dt - 1e-6), 1);
            air.Pace(true, (float)(way / quick));
            air.Measure();
            air.FindOut();

            var turning = new Turning { Air = air, Quick = quick, To = to, Began = Stopwatch.GetTimestamp(), Back = way };
            Array.Copy(_controls, turning.Controls, _controls.Length);
            _turning = turning;
            Plugin.Log("Weather model: a control was moved; the weather is brought round to it from " + (way / air.Crossing).ToString("0.0", c) + " crossings back (" + (way / 3600.0).ToString("0.0", c) + " hours of its time), in "
                + quick + " quick steps of " + air.Dt.ToString("0", c) + " s" + (way == back ? "." : ", from the copy of its state that is " + (back / air.Crossing).ToString("0.0", c) + " crossings back."));
            return true;
        }

        // A step of the run, or the end of it. (True: there was something to do.)
        private bool GoesRound(int generation)
        {
            Turning t = _turning;
            AirModel air = t.Air;
            if (t.Quick > 0)
            {
                air.Advance();
                StormsTake(air);
                t.Steps++;
                if (--t.Quick == 0)
                {
                    // (The steps' lengths were worked out to come to it; to the last bit, it is put there.)
                    air.Clock = t.To;
                    t.From = new AirState();
                    t.From.Take(air);
                    air.FindOut();
                    Tells(t, true);
                }

                _time.Stepped();
                return true;
            }

            int next = _ran.FindIndex(step => step.Clock > air.Clock);
            if (next < 0)
            {
                if (air.Clock == _clock && generation == _generation)
                    Over(t);
                else
                {
                    Plugin.Log("Weather model: the weather could not be brought round to the moved control (it was at " + air.Clock.ToString("0", CultureInfo.InvariantCulture) + " s and the weather shown at " + _clock.ToString("0", CultureInfo.InvariantCulture) + "). It comes round by itself.");
                    _turning = null;
                }

                return true;
            }

            // Just as the weather that is shown took it, under the same sun.
            StepTaken step = _ran[next];
            air.Sun.Weather = step.Weather;
            air.Sun.World = step.World;
            air.Sun.Rate = step.Rate;
            air.Pace(step.Quick, step.QuickStep);
            air.Advance();
            StormsTake(air);
            t.Steps++;
            if (Math.Abs(air.Clock - step.Clock) > 1e-3)
            {
                Plugin.Log("Weather model: the weather brought round to the moved control did not keep step with the one shown; it comes round by itself.");
                _turning = null;
                return true;
            }

            air.Clock = step.Clock;
            Tells(t, false);
            _time.Stepped();
            return true;
        }

        // What a step of the run tells, kept as far as it may be shown when the run is over. (`looked`: told from what FindOut found.)
        private void Tells(Turning t, bool looked)
        {
            AirModel air = t.Air;
            Conditions told = Conditions.Blank();
            TellNew(told, air, air.Clock);
            told.InOrder();
            t.Told.Add(told);
            t.Taken.Add(new StepTaken { Clock = air.Clock, Quick = air.Quick, QuickStep = air.QuickStep, Weather = air.Sun.Weather, World = air.Sun.World, Rate = air.Sun.Rate, Told = true, Looked = looked });

            // (What the clock that is shown has gone past is not needed: but the step it stands on is.)
            if (Conditions.Stands(_key, _seed, _time.Now, out double shown, out _))
                while (t.Told.Count > 1 && t.Told[1].Clock <= shown)
                {
                    double gone = t.Told[0].Clock;
                    t.Told.RemoveAt(0);
                    int n = t.Taken.FindIndex(one => one.Clock == gone);
                    if (n >= 0)
                    {
                        StepTaken one = t.Taken[n];
                        one.Told = false;
                        t.Taken[n] = one;
                    }
                }
        }

        // The run has come to the newest step: it takes the place of the weather that is shown, and what is shown glides over to it.
        private void Over(Turning t)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            lock (Stepping)
            {
                _turning = null;
                _glideFrom = _glideTo = _glideBy = null;
                Controls(Resolved.Now, _controlsNow);
                if (!Alike(_controlsNow, t.Controls))
                    return;         // (moved again in the last moment: begun again on the next look)
                _turns++;

                long now = _time.Now;
                var line = new List<Conditions>();
                double end = double.NaN;
                if (Conditions.Stands(_key, _seed, now, out double shown, out _))
                {
                    // From what is shown at this moment to what the new weather has a glide later, and on by its own steps from there.
                    double glide = GlideFor * Speed;
                    int first = Math.Max(t.Told.FindLastIndex(one => one.Clock <= shown), 0);
                    List<Conditions> told = t.Told.GetRange(first, t.Told.Count - first);
                    Conditions newest = told[told.Count - 1];
                    if (glide > 0.0 && newest.Clock > shown)
                        using (ConditionsView view = Conditions.Take(now))
                            if (view.Weather && view.Key == _key && view.Seed == _seed)
                                line.Add(Mix(view.Old, view.New, view.Share, shown));

                    if (line.Count == 0)
                    {
                        // (The weather is held, or nothing of it is there to glide from: it is shown at once.)
                        line.AddRange(told);
                    }
                    else
                    {
                        end = shown + glide;
                        int after = told.FindIndex(one => one.Clock > end);
                        if (after < 0)
                        {
                            // (The glide would reach past the newest step: it goes over to that one, a little sooner.)
                            end = newest.Clock;
                            line.Add(newest);
                        }
                        else
                        {
                            if (after > 0)
                            {
                                line.Add(Mix(told[after - 1], told[after], (float)((end - told[after - 1].Clock) / (told[after].Clock - told[after - 1].Clock)), end));
                                _glideFrom = line[0];
                                _glideTo = line[1];
                                _glideBy = told[after - 1];
                                _glideFromAt = line[0].Clock;
                                _glideToAt = line[1].Clock;
                            }
                            else
                                end = told[0].Clock;
                            line.AddRange(told.GetRange(after, told.Count - after));
                        }
                    }
                }

                // The weather that is shown is this one from now on.
                _air = t.Air;
                _cirrusTime = double.NaN; // A moved weather control has its own transition.
                _sky = t.Air.Sun;
                _air.Threads = 1;
                for (int at = 0; at < FN; at++)
                    Rain[at] = AirModel.Sat(Falls(at));
                _fresh = false;
                _set = false;

                // What the world's save goes by: the copy where the run's own steps began, and those steps.
                lock (_shelf)
                {
                    foreach (AirState one in _shelf)
                        if (!one.Asked)
                            _unused = one;
                    _shelf.Clear();
                    _shelf.Add(t.From);
                    _taken.Clear();
                    _taken.AddRange(t.Taken);
                    _highs.Clear();         // (the run's steps told the high sheet as the model has it)
                    _showsFirst = double.PositiveInfinity;
                }

                if (line.Count > 0)
                {
                    Conditions newest = line[line.Count - 1];
                    OldFields(newest.Cells);
                    WeatherTurned.Now(double.IsNaN(end) ? shown : end);
                    if (Conditions.Begin(newest, shown, _paceTold, now, line.GetRange(0, line.Count - 1)))
                        _toldClock = _clock;
                    else
                        _toldClock = double.NaN;
                }
                else
                {
                    _toldClock = double.NaN;        // (nothing was shown: it is given out at the next hand-over)
                }

                Plugin.Log("Weather model: the weather is brought round to the moved control, " + (t.Back / 3600.0).ToString("0.0", c) + " hours of its time in " + t.Steps + " steps in "
                    + ((Stopwatch.GetTimestamp() - t.Began) / (double)Stopwatch.Frequency).ToString("0.0", c) + " s; " + _air.LowCount + " lows. What is shown goes over to it" + (double.IsNaN(end) ? " at once." : " in " + GlideFor.ToString("0", c) + " s."));
            }
        }

        // Once the clock that is shown has come to the end of a glide, its two ends are put away for the step the end was mixed from, which goes
        // on to the next step as the end did. What is shown is the same but for the last bit; and it is now just what the world's save
        // gives back, which knows nothing of glides.
        private void Settles(long now)
        {
            if (_glideTo == null)
                return;
            if (!Conditions.Stands(_key, _seed, now, out double shown, out _))
                _glideFrom = _glideTo = _glideBy = null;
            else if (shown >= _glideToAt)
            {
                Conditions.Settle(_glideFrom, _glideFromAt, _glideTo, _glideToAt, _glideBy);
                _glideFrom = _glideTo = _glideBy = null;
            }
        }

        // Some way between two steps, as the clock that is shown has it there: each number of each cell. (The poles are even in both, and so in this.)
        private static unsafe Conditions Mix(Conditions one, Conditions other, float share, double clock)
        {
            Conditions mixed = Conditions.Blank();
            share = share < 0f ? 0f : share > 1f ? 1f : share;
            float keep = 1f - share;
            Condition[] a = one.Cells, b = other.Cells, into = mixed.Cells;
            Parallel.For(0, FineH, y =>
            {
                fixed (Condition* p = &a[y * FineW], q = &b[y * FineW], r = &into[y * FineW])
                {
                    float* x = (float*)p, z = (float*)q, w = (float*)r;
                    for (int n = 0, end = FineW * Condition.Numbers; n < end; n++)
                        w[n] = x[n] * keep + z[n] * share;
                }
            });

            mixed.Key = other.Key;
            mixed.Seed = other.Seed;
            mixed.Clock = clock;
            mixed.Radius = other.Radius;
            mixed.LowGround = other.LowGround;
            mixed.Depth = one.Depth * keep + other.Depth * share;
            mixed.Floor = Math.Min(one.Floor, other.Floor);
            mixed.Ceiling = Math.Max(one.Ceiling, other.Ceiling);
            mixed.MaxSheet = Math.Max(one.MaxSheet, other.MaxSheet);
            // (And the height at which the ground freezes: what lies on the ground goes by it, in a glide as well.)
            for (int at = 0; at < FN; at++)
            {
                mixed.Frost[at] = one.Frost[at] * keep + other.Frost[at] * share;
                mixed.GroundE[at] = one.GroundE[at] * keep + other.GroundE[at] * share;
                mixed.GroundN[at] = one.GroundN[at] * keep + other.GroundN[at] * share;
            }
            mixed.FrostKnown = one.FrostKnown && other.FrostKnown;
            mixed.GroundKnown = one.GroundKnown && other.GroundKnown;
            mixed.Broken = mixed.Held = 0;
            mixed.FirstBroken = string.Empty;
            mixed.Packed();
            return mixed;
        }
    }

    internal sealed partial class AirModel
    {
        /// <summary>
        /// A copy of the state taken earlier, put on this model, which goes on from it on the ground and under the sun it has been
        /// given (and not the copy's own): for bringing a weather round to a moved control (WeatherMap.Turn.cs). What it is told
        /// (how much air, its depth and so on) and what follows from it are still to be set: Measure, and FindOut.
        /// </summary>
        internal void TakeUp(AirState state)
        {
            _older = state.Older;
            float[][] to = Carries(state.Whole);
            for (int n = 0; n < to.Length; n++)
                Array.Copy(state.Fields[n], to[n], to[n].Length);
            using (var numbers = new BinaryReader(new MemoryStream(state.Numbers, false)))
            {
                Read(numbers);
                ReadLows(numbers);
            }

            if (!state.Whole)
                Keep();
        }
    }

    internal sealed unsafe partial class Conditions
    {
        /// <summary>
        /// The end of a glide (WeatherMap.Turn.cs): if `end` is still in the line of steps, with nothing before it but `begin` (each at the clock it was given out at), the two are put
        /// away for `by`, a step of the weather's own from before `end` that `end` was mixed from. Nothing is done otherwise.
        /// </summary>
        internal static void Settle(Conditions begin, double beginAt, Conditions end, double endAt, Conditions by)
        {
            lock (Gate)
            {
                // (Each as it was given out: one that has been let go of since may be in the line again as another step.)
                int at = Line.IndexOf(end);
                if (at < 0 || at > 1 || end.Clock != endAt || at == 1 && (!ReferenceEquals(Line[0], begin) || begin.Clock != beginAt) || Line.Count < at + 2 || by._era != _eras || !(by.Clock < Line[at + 1].Clock))
                    return;
                for (int n = 0; n <= at; n++)
                    LetGo(Line[n]);
                Line.RemoveRange(0, at + 1);
                by.Number = ++_numbers;
                by._holds = 1;
                Line.Insert(0, by);
            }
        }
    }

    /// <summary>
    /// When the weather was last brought round to a moved control, and where on the weather's clock what is shown has glided over
    /// to it: for whatever works out the cloud some way ahead (CloudCells), which makes that anew. Any thread.
    /// </summary>
    internal static class WeatherTurned
    {
        private static long _number;
        private static double _ends = double.NegativeInfinity;

        public static long Number => Interlocked.Read(ref _number);

        internal static void Now(double ends)
        {
            Volatile.Write(ref _ends, ends);
            Interlocked.Increment(ref _number);
        }

        /// <summary>Whether what is shown is still gliding over at this clock: then clouds change as fast as the control has them, and are not held to the pace of rising air (StormGrowth.Keeps).</summary>
        public static bool Glides(double clock, double rate)
        {
            double left = Volatile.Read(ref _ends) - clock;
            return left > 0.0 && left < 3.0 * Math.Max(rate, 1.0);      // (a glide lasts two seconds of the player's; farther off than that it is another planet's clock)
        }

        /// <summary>How long a stretch of the weather's time that begins at this clock may be (`length`, as a rule): it ends where the glide does, if that is a good part of it away.</summary>
        public static double Within(double clock, double length)
        {
            double left = Volatile.Read(ref _ends) - clock;
            return left > Math.Max(0.5, 0.1 * length) && left < length ? left : length;
        }
    }
}
