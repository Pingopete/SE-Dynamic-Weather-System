using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace WeatherSurfaces
{
    // The new weather kept with the world: what of it goes into the world's file, and how it is put together again from that.
    // (When, and under what name, is said in WeatherMap.Keep.cs, for both weathers.)
    //
    // What is to come back is what was seen. The cells, and the clouds on them, are worked out from the seed, from the clock that is
    // shown, and from the conditions of the two steps on either side of it (CloudCells.cs). When those come back to the last
    // bit, the same clouds stand in the same places, each as far on in its life as it was. But the conditions of one step are
    // thirteen million bytes; and they are told from what the step found while it was being taken, so they cannot be
    // made again from the state after it: only by taking the step again.
    //
    // So what is kept is the model's state as it stood a few steps before what is shown, and with it how each step since then was
    // taken. When the world is loaded those steps are taken again, on the thread that steps. The last of them have the conditions
    // they had the first time, and the clock that is shown is put between them where it stood. From there the weather goes on,
    // as it would have if it had never been away.
    //
    // The copies of the state are made by the thread that steps, as it goes: one or two milliseconds of its time, whenever the model
    // has just kept its carried fields afresh (every second step on the stock planet, every thirtieth or so on one of 1,000 km). A
    // save, on the game's own thread, only takes hold of one of those that are there. It waits for no step, and copies nothing.
    //
    // Steps are taken again with the settings and the ground that hold now. So when one of those has just become another, the
    // state is copied as it is first shown with it, and is put together from there: at a time speed of 1 the next copy could be an hour
    // away. (Only if the save falls into the very step in which a setting was moved on a fast clock, or into the minute in which
    // a finer reading of the ground is being taken up, is the sky nearly the same and not to the last bit.)
    internal sealed partial class WeatherMap
    {
        // (2 since the weather of 22 December 2026: an older build is not to read its low water in the old measure, and begins anew. What has number 1 is still taken up: AirState.Older.)
        private const int SeenLayout = 2;
        private const int ShelfMost = 3;            // copies of the state at hand at the most, of four million bytes each

        // If no more of the world's time than this has gone by since the weather was last seen, seconds, it goes on from just where it stood: that is a world that has
        // been loaded (the weather begins a few seconds after the world does). More has gone by only if the planet was left for another, or the new
        // weather switched off, while the world went on; and then the weather has gone on as well.
        private const double AwayLeast = 20.0;

        // One step that has been taken: what it takes to take it again just so.
        private struct StepTaken
        {
            public double Clock;                    // the weather's, after it
            public bool Quick;                      // how long it was (AirModel.Pace)
            public float QuickStep;
            public double Weather, World, Rate;     // the sun's clock beside the weather's (AirSun)
            public bool Told;                       // the conditions were given out after it,
            public bool Looked;                     // and they were told from what FindOut found, not from what the step itself did
            public bool Eased;                      // (in a save) the high sheet in them went on from the step before (WeatherMap.KeepHigh.cs)
            public bool Passed;                     // (in a save) they were given out and then left out of what is shown, because too many came at once: only the high sheet goes by them
        }

        // A planet's new weather as it was seen at one moment. Nothing writes to it once it is made.
        private sealed class SeenWeather
        {
            public long Key;
            public ulong Seed;
            public float Radius, Span, LowShare, LowGround, Ordinary;
            public double Shown, World;             // what the clock that is shown stood at, and the world's
            public AirState From;                   // the model's state some steps before that,
            public StepTaken[] Steps;               // and the steps from the one it was copied after to the newest that had been given out
            public HighTold High;                   // the high sheet as it was shown at the first of those that are given out again (null: as the model has it)

            public void Write(BinaryWriter to)
            {
                to.Write(Key); to.Write(Seed);
                to.Write(Radius); to.Write(Span); to.Write(LowShare); to.Write(LowGround); to.Write(Ordinary);
                to.Write(Shown); to.Write(World);
                to.Write(Steps.Length);
                foreach (StepTaken step in Steps)
                {
                    to.Write(step.Clock); to.Write(step.Quick); to.Write(step.QuickStep);
                    to.Write(step.Weather); to.Write(step.World); to.Write(step.Rate);
                    to.Write(step.Told); to.Write(step.Looked);
                }

                From.Write(to);
                WriteHighs(to, this);       // (last: a build from before it was kept does not look for it)
            }

            public static SeenWeather Read(BinaryReader from)
            {
                var seen = new SeenWeather
                {
                    Key = from.ReadInt64(), Seed = from.ReadUInt64(),
                    Radius = from.ReadSingle(), Span = from.ReadSingle(), LowShare = from.ReadSingle(), LowGround = from.ReadSingle(), Ordinary = from.ReadSingle(),
                    Shown = from.ReadDouble(), World = from.ReadDouble()
                };
                int count = from.ReadInt32();
                if (count < 0 || count > 10000)
                    throw new InvalidDataException("it has " + count + " steps");
                seen.Steps = new StepTaken[count];
                for (int n = 0; n < count; n++)
                    seen.Steps[n] = new StepTaken
                    {
                        Clock = from.ReadDouble(), Quick = from.ReadBoolean(), QuickStep = from.ReadSingle(),
                        Weather = from.ReadDouble(), World = from.ReadDouble(), Rate = from.ReadDouble(),
                        Told = from.ReadBoolean(), Looked = from.ReadBoolean()
                    };
                seen.From = AirState.Read(from);
                ReadHighs(from, seen);
                return seen;
            }

            public string Print()
            {
                return "day " + (Shown / 86400.0).ToString("0.000", CultureInfo.InvariantCulture) + ", from " + (Shown - From.Clock).ToString("0", CultureInfo.InvariantCulture) + " s before that";
            }
        }

        private SeenWeather _seen;                  // what this weather is to be put together from, before its first step
        private List<Conditions> _before;           // the conditions of the steps before the newest, when it has been: they are given out with that one

        // The copies of the state and the steps since the oldest of them. The thread that steps adds to them and lets go of
        // them, a save takes hold of one: each holds the list of copies for the few microseconds that takes.
        private readonly List<AirState> _shelf = new List<AirState>();
        private readonly List<StepTaken> _taken = new List<StepTaken>();
        private AirState _unused;                   // a copy that is needed no more, to be written over
        private double _showsFirst = double.PositiveInfinity;       // while nothing is shown yet: the clock of the first step that will be, where that is known

        // ---- as it goes (the thread that steps, holding Stepping) ---------------------------------------------------

        // After each step: how it was taken, and a copy of the state if the model has just kept its carried fields afresh (a state is then at its smallest: AirModel.Carries).
        private void Remember()
        {
            Note();
            if (_air.SinceKept == 0)
                Shelve(false);
        }

        private void Note()
        {
            lock (_shelf)
                _taken.Add(new StepTaken { Clock = _clock, Quick = _air.Quick, QuickStep = _air.QuickStep, Weather = _sky.Weather, World = _sky.World, Rate = _sky.Rate });
        }

        // `anew`: the copies there are were taken with other settings, or on another ground.
        private void Shelve(bool anew)
        {
            // (Whatever is shown later is later than what is shown now.)
            double old = _showsFirst;
            using (ConditionsView view = Conditions.Take(_time.Now))
                if (view.Weather && view.Key == _key && view.Seed == _seed)
                    old = view.Old.Clock;
            AirState state;
            lock (_shelf)
            {
                int serves = Serves(old);
                for (int n = 0; n < serves; n++)
                    if (!_shelf[n].Asked)
                        _unused = _shelf[n];
                if (serves > 0)
                {
                    _shelf.RemoveRange(0, serves);
                    double oldest = _shelf[0].Clock;
                    _taken.RemoveAll(step => step.Clock < oldest);
                }

                if (_shelf.Count >= ShelfMost && !anew)
                    return;         // (there are enough until what is shown has come further)
                state = _unused ?? new AirState();
                _unused = null;
            }

            state.Take(_air);
            lock (_shelf)
            {
                // (It takes the place of the one of the same step, or of the newest if there are too many: that one had not been needed yet.)
                int last = _shelf.Count - 1;
                if (last >= 0 && (_shelf[last].Clock == state.Clock || last + 1 >= ShelfMost))
                {
                    if (!_shelf[last].Asked)
                        _unused = _shelf[last];
                    _shelf.RemoveAt(last);
                }

                _shelf.Add(state);
            }
        }

        // Which of the copies is the newest from which the conditions of the step at this clock can be made again: one from before that
        // step, or its own where the conditions were not told by the step itself. -1: none. (Holding _shelf.)
        private int Serves(double old)
        {
            for (int n = _shelf.Count - 1; n >= 0; n--)
                if (_shelf[n].Clock < old || _shelf[n].Clock == old && _taken.Exists(step => step.Clock == old && step.Looked))
                    return n;
            return -1;
        }

        // The conditions as they are after the newest step are being given out: there is weather to be seen.
        private void GivenOut()
        {
            _showsFirst = double.PositiveInfinity;
            NoteTold();
            if (_set || !_land.Moving && Other(_land))
                Shelve(true);
        }

        // Whether the ground is another than the newest copy has.
        private bool Other(AirGround land)
        {
            lock (_shelf)
                return _shelf.Count > 0 && !land.Stands(_shelf[_shelf.Count - 1].Ground);
        }

        private void NoteTold()
        {
            lock (_shelf)
            {
                int last = _taken.Count - 1;
                if (last < 0 || _taken[last].Clock != _clock)
                    return;
                StepTaken step = _taken[last];
                step.Told = true;
                step.Looked = _air.Looked;
                _taken[last] = step;
            }
        }

        // ---- at a save, and when it is let go (the game's thread) -----------------------------------------------------

        // What the world is to keep of the weather in hand. Null: what it has already (nothing is to be seen of this one yet).
        private static object CopySeen(long key, ulong seed)
        {
            // (The second time that it stops on an error, the state it was given back after the first may be what stops it: it is not to follow the
            // world into every later visit. Once it runs again it is a new beginning, and is kept.)
            if (Faults.NewModel.Stopped && Faults.NewModel.Times > 1)
                return WorldStore.Nothing;

            WeatherMap model = _now;
            return model._key == key && model._seed == seed ? model.AsSeen() : null;
        }

        // The world's clock, seconds. (The made-up planet's weather has none beside it, and stands still with whoever asks.)
        private double WorldNow => _time.Beside(this, 0.0)?.World ?? 0.0;

        private SeenWeather AsSeen()
        {
            lock (_shelf)
            using (ConditionsView view = Conditions.Take(_time.Now))
            {
                int at = view.Weather && view.Key == _key && view.Seed == _seed ? Serves(view.Old.Clock) : -1;
                if (at < 0)
                    return null;
                AirState from = _shelf[at];
                from.Asked = true;

                double old = view.Old.Clock, next = view.New.Clock;
                int last = _taken.FindLastIndex(step => step.Told || step.Clock == next), first = _taken.FindIndex(step => step.Clock >= from.Clock);
                StepTaken[] steps = first < 0 || last < first ? new StepTaken[0] : _taken.GetRange(first, last - first + 1).ToArray();
                for (int n = 0; n < steps.Length; n++)
                    steps[n].Told = steps[n].Clock >= old && (steps[n].Told || steps[n].Clock == next);     // (what is past is not to be given out again)

                // (Nor is one that is to come and has been left out, as happens on a small planet when a fast clock is slowed: what is shown would stand between others than it did.
                // While what is shown goes over to a moved control it stands on no step, and this says nothing.)
                double[] clocks = Conditions.Clocks();
                if (Array.Exists(steps, step => step.Clock == old))
                    for (int n = 0; n < steps.Length; n++)
                        if (steps[n].Told && clocks.Length > 0 && steps[n].Clock < clocks[clocks.Length - 1] && steps[n].Clock != old && steps[n].Clock != next && Array.IndexOf(clocks, steps[n].Clock) < 0)
                        {
                            steps[n].Told = false;
                            steps[n].Passed = true;
                        }

                return new SeenWeather
                {
                    Key = _key, Seed = _seed, Radius = _radius, Span = _span, LowShare = _lowShare, LowGround = _lowGround, Ordinary = _ordinary,
                    Shown = view.Clock, World = WorldNow, From = from, Steps = steps, High = HighOf(steps)
                };
            }
        }

        // ---- taken up again -------------------------------------------------------------------------------------------

        // Game thread: what the world has kept is read, and looked over. The weather of it is put together on its own thread (GoThrough).
        private static WeatherMap TakeUpSeen(BinaryReader from, int version, long key, ulong seed, float radius)
        {
            if (version < 1 || version > SeenLayout)
                throw new InvalidDataException("it was written by another build (version " + version + ")");
            SeenWeather seen = SeenWeather.Read(from);
            if (seen.Key != key || seen.Seed != seed || !(Math.Abs(seen.Radius - radius) <= 1f))
                throw new InvalidDataException("it is the weather of another planet");
            if (!seen.From.Fits())
                throw new InvalidDataException("its fields are of another size than this build's");
            if (seen.From.Astray() || double.IsNaN(seen.Shown + seen.World) || double.IsInfinity(seen.Shown + seen.World))
                throw new InvalidDataException("there are numbers in it that are none");

            var kept = new WeatherMap { _key = key, _seed = seed, _radius = radius, _span = seen.Span, _lowShare = seen.LowShare, _lowGround = seen.LowGround, _clock = seen.From.Clock, _seen = seen };
            kept.GroundKnown();
            return kept;
        }

        // The weather's own thread, before anything else: if the world had kept it, it is put together again, and then stands as it was seen.
        private void GoThrough(int generation)
        {
            SeenWeather seen = _seen;
            if (seen == null)
            {
                // (After a hot reload it has the whole of its state already. A save may come before the next copy is due.)
                if (_air != null)
                    lock (Stepping)
                    {
                        Note();
                        Shelve(false);
                    }
                return;
            }

            long began = Stopwatch.GetTimestamp();
            double away = Math.Max(WorldNow - seen.World, 0.0) * Speed;
            bool goneOn = away > AwayLeast * Speed;
            lock (Stepping)
            {
                _land = new AirGround();
                _sky = new AirSun();
                var air = new AirModel { Land = _land, Sun = _sky, Threads = QuickThreads };
                air.PutBack(seen.From);
                _air = air;
                _ordinary = seen.Ordinary;
                _clock = air.Clock;
                lock (Time)
                    _owed = seen.Shown - _clock;
                _fresh = true;
                _seen = null;
                foreach (StepTaken step in seen.Steps)
                    if (step.Told && !goneOn)
                        _showsFirst = Math.Min(_showsFirst, step.Clock);
                lock (_shelf)
                {
                    _shelf.Add(seen.From);
                    if (seen.Steps.Length > 0 && seen.Steps[0].Clock == _clock)
                        _taken.Add(seen.Steps[0]);
                }

                if (goneOn)
                {
                    GoneBy(away);
                }
                else
                {
                    Inputs(Resolved.Fresh());
                    Ready();
                }
            }

            if (goneOn)
            {
                Plugin.Log("Weather model: the new weather of \"" + _name + "\" is taken up where it was left; " + away.ToString("0", CultureInfo.InvariantCulture) + " s of its time have gone by, made up for in " + _runInWhole + " quick steps.");
                return;
            }

            // The steps since, each just as it was taken, and the conditions that were there to be shown.
            TakeUpHigh(seen.High);
            var before = new List<Conditions>();
            int again = 0;
            bool alike = true;
            for (int n = 0; n < seen.Steps.Length && alike; n++)
            {
                if (generation != _generation)
                    return;
                StepTaken step = seen.Steps[n];
                lock (Stepping)
                {
                    if (step.Clock > _clock)
                    {
                        _sky.Weather = step.Weather;
                        _sky.World = step.World;
                        _sky.Rate = step.Rate;
                        _air.Pace(step.Quick, step.QuickStep);
                        Step();
                        again++;
                        lock (Time)
                            _owed = seen.Shown - _clock;
                        // (Their length goes by the settings and the planet. If those have been changed by hand in between, it goes on from as far as it has come.)
                        alike = Math.Abs(_clock - step.Clock) < 0.5;
                    }

                    if ((step.Told || step.Passed) && step.Looked && !_air.Looked)
                        _air.FindOut();
                    if ((step.Told || step.Passed) && alike && n < seen.Steps.Length - 1)
                    {
                        Conditions told = Conditions.Blank();
                        FillNew(told);
                        EaseHigh(told.Cells, !step.Eased);
                        told.InOrder();
                        if (step.Told)
                            before.Add(told);
                        NoteTold();
                    }
                }
            }

            // (The newest is given out as any first one is, when the weather is first shown: see Shows, and HandConditionsNew, which is told here that nothing is left to be found out.)
            lock (Stepping)
            {
                _before = before;
                if (seen.Steps.Length > 0 && !seen.Steps[seen.Steps.Length - 1].Eased)
                    _cirrusTime = double.NaN;
                _handedUse = Resolved.Now;
            }

            Plugin.Log("Weather model: the new weather of \"" + _name + "\" stands as it was seen last (day " + (seen.Shown / 86400.0).ToString("0.000", CultureInfo.InvariantCulture) + ", " + _air.LowCount + " lows), after "
                + again + " steps taken again in " + ((Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency).ToString("0", CultureInfo.InvariantCulture) + " ms.");
        }
    }
}
