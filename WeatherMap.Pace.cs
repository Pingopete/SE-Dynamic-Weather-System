using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    // How the new weather keeps time.
    //
    // It has two clocks. One is the clock that is shown: the sky, the cells, the rain and the lightning go by it (Conditions). It
    // runs at the time speed the owner has set, by the computer's clock, and stands only while the weather is held. The other
    // is the model's, which goes on by a whole step at a time: a minute of the weather's time on the stock planet, and at time speed 1
    // that is a minute of the player's.
    //
    // The clock that is shown is the master, and the model keeps ahead of it: whenever it is no longer far enough ahead, it takes
    // another step. So the two steps on either side of what is shown are there before they are needed, however slow the
    // clock is. (It used to be the other way round: the model took a step when a whole one was owed to it, and what is shown could
    // never go past the newest step. At time speed 1, which is the owner's, the sky then stood still for the best part of a
    // minute after every load, every pause and every change of speed.)
    //
    // The weather's present, which the world's clock and so the sun are laid beside, is the clock that is shown. What is kept with the
    // state as "owed" is the time from the model's clock to that present: less than nothing, by as much as the model is ahead.
    // A weather taken up again begins to be shown at just the moment it was last seen at.
    //
    // Nothing can pile up: the model is never asked for more than to be so far ahead again, which is about half a second of
    // the player's time. If it cannot keep up with a very fast clock, the clock that is shown is told to run as fast as the steps come.
    internal sealed partial class WeatherMap
    {
        // How far ahead of the clock that is shown the model keeps: so many seconds of the weather's own time at least (the cells are
        // worked out ten seconds ahead: CloudCells.Begin), and of the player's time what the cells look ahead and a bit more.
        private const double AheadLeast = 12.0, AheadReal = 0.6;

        // So far ahead it may stay when the clock is slowed: two minutes of the weather's time on any planet, or two steps if those are longer.
        private const double AheadStays = 120.0;

        /// <summary>The computer's clock and the world's, and a rest from work, for the thread that steps. (The check of the pace puts made-up ones in their place: WeatherMap.PaceCheck.cs.)</summary>
        private class Timepiece
        {
            public virtual long Now => Stopwatch.GetTimestamp();

            /// <summary>The world's clock laid beside the weather's, whose present is this. Null: the weather's sun is not the world's (the made-up planet's is laid once: see AdvanceNew).</summary>
            public virtual SunClock Beside(WeatherMap weather, double present)
            {
                return weather._key == 0L ? null : SunPath.Beside(present);
            }

            public virtual void Rest(int milliseconds)
            {
                Thread.Sleep(milliseconds);
            }

            /// <summary>A step has been taken; the weather has been handed over. (Only the made-up one does anything with it.)</summary>
            public virtual void Stepped()
            {
            }

            public virtual void Handed()
            {
            }
        }

        private static readonly Timepiece Computers = new Timepiece();
        private Timepiece _time = Computers;

        private double _shownFrom = double.NaN;     // where the clock that is shown is to begin, at the next hand-over, which is the first
        private double _paceTold;           // how fast it has been told to run,
        private double _paceRan;            // the last of those that was not 0,
        private float _paceFor = -1f;       // and the time speed that stood then
        private double _paceMost;           // as fast as it may run until the next hand-over, not to come to the newest step before there is another
        private double _needs = 0.2;        // seconds of the player's time from the first of some steps to their being handed over, as it has been of late
        private long _worksSince;           // when the first step was begun that has not been handed over yet (0: there is none)
        private long _handTook;             // how long the last hand-over of something new took
        private long _handed, _looked;      // when the weather was last handed over, and when the ground and the settings were last looked at
        private bool _set;                  // the owner has set something that the weather goes by, and has not been shown it yet

        private long _fastSince;            // since when the time speed has been what it is, if it is over 1 (0: it is not),
        private double _fastFrom;           // and where the clock that is shown stood then

        private static float Speed => MathHelper.Clamp(WeatherState.SpeedNow, 0f, 5000f);

        // How far ahead the model is to be at this time speed, in seconds of the weather's.
        private double Ahead(float speed)
        {
            double ahead = speed * Math.Max(AheadReal, 2.5 * _needs);

            // (On a small planet the steps are short, and at a fast clock there are more of them in a second than hand-overs. What is known then
            // goes down by a fifth of a second of the player's before it is added to, and the cells want theirs all the same: CloudCells.Begin.)
            if (speed > 5f * _air.Dt)
                ahead = Math.Max(ahead, Math.Min(0.5 * speed, 400.0) + 0.3 * speed);
            return Math.Max(AheadLeast, ahead);
        }

        // The weather goes on by the clock, step by step.
        private void GoOnNew(int generation)
        {
            while (generation == _generation)
                if (!Round(generation) && !Turn(generation))
                {
                    Diag.Weather.At("resting");
                    _time.Rest(8);
                }
        }

        // The weather is there (run in, or taken up again): it is given out, and its clock begins to be shown at the present it has.
        private void Shows(int generation)
        {
            if (generation != _generation)
                return;
            double present;
            lock (Time)
                present = _clock + _owed;
            // (A state from before the model kept ahead has its present after its last step. The next step is there in a tenth of a second, but not at once.)
            _shownFrom = Math.Min(present, _clock - 2.0);
            _paceFor = Speed;
            _paceMost = (_clock - _shownFrom) / (1.5 * _needs);
            _paceTold = _paceRan = Math.Min(_paceFor, _paceMost);
            _toldClock = double.NaN;
            _handed = _time.Now;
            HandOver();
            _time.Handed();
            Owe(_time.Now);
        }

        // Once round: as many steps as the clock that is shown wants, and the hand-over if one is due. False if there was nothing to step.
        private bool Round(int generation)
        {
            Faults.Trip(Faults.NewModel);
            long second = Stopwatch.Frequency, now = _time.Now;
            if (!Conditions.Stands(_key, _seed, now, out _, out _))
            {
                // (What is shown is not this weather: whoever let go of it did so without letting go of the weather. It is given out again.)
                Shows(generation);
                return false;
            }

            float speed = Speed;
            Runs(speed, now, false);

            // (Steps for a fifth of a second to a hand-over. If that takes long itself, for twice as long as it does besides: or a hand-over of a quarter of a second left room for one step
            // between it and the next, and the weather went at 640 where 2,000 was set and the model could do as much.)
            int done = 0;
            long until = _handed + second / 5 + 2L * Math.Min(_handTook, second / 2);
            while (generation == _generation && speed > 0f && (done == 0 || now < until)
                && Conditions.Stands(_key, _seed, now, out double shown, out _) && _clock - shown < Ahead(speed))
            {
                if (_worksSince == 0L)
                    _worksSince = now;
                Diag.Weather.At("WeatherMap.Round: waiting for Stepping");
                lock (Stepping)
                {
                    Diag.Weather.At("WeatherMap.Step");
                    Paced(speed);
                    Told(shown, Eased(speed));
                    long traceStep = PerfTrace.On ? Perf.Now() : 0;
                    Step();
                    if (traceStep != 0) PerfTrace.Put("cpu", "worker: weather step", PerfTrace.Ms(Perf.Now() - traceStep));
                    _time.Stepped();
                    now = _time.Now;
                    Owe(now);
                }

                done++;
                speed = Speed;
                Runs(speed, now, false);
            }

            if (done == 0)
                Owe(now);

            // A step may be a minute away, or the weather held altogether. What the owner sets shows all the same: the step in hand
            // is told again by it. (And so does what is known of the ground, if the weather is held. If it runs, that waits for the next step: see Eased.)
            if (done == 0 && speed < LooksUnder * _air.Dt && now - _looked > second / 2)
            {
                _looked = now;
                lock (Stepping)
                {
                    if (Told(double.NaN, speed > 0f ? 0 : Eased(speed)))
                    {
                        _air.FindOut();
                        _toldClock = double.NaN;
                    }
                }
            }

            // To the drawing as today's goes: a few times a second while there is something new, and now and then when there is not.
            bool news = _toldClock != _clock;
            if (generation == _generation && (news && now - _handed >= second / 5 || now - _handed > second / 2))
            {
                _handed = now;
                Diag.Weather.At("WeatherMap.HandOver");
                long traceHand = PerfTrace.On ? Perf.Now() : 0;
                HandOver();
                if (traceHand != 0) PerfTrace.Put("cpu", "worker: handover", PerfTrace.Ms(Perf.Now() - traceHand));
                Diag.Weather.At("WeatherMap.HandOver", true);
                _time.Handed();
                now = _time.Now;
                if (news)
                    _handTook = now - _handed;
                if (_worksSince != 0L)
                {
                    _needs = Math.Max(_needs + 0.5 * ((now - _worksSince) / (double)second - _needs), 0.2);
                    _worksSince = 0L;
                }

                Runs(speed, now, news);
            }

            return done > 0;
        }

        // Where steps are further apart than two and a half seconds of the player's, the step in hand is looked at again twice a second in between.
        private const float LooksUnder = 0.4f;

        // A finer reading of the ground is taken up over a minute of the player's, by as many of the steps as there are in that: at time speed 1 by the next one alone.
        // What is shown glides from each step to the next through all the time between them, so nothing jumps, however much the ground has changed. (A look at the step
        // in hand would: it is told afresh there, which is not quite what the step itself had found, and at once.) While the weather is held there are no steps, and the looks do it.
        private int Eased(float speed)
        {
            return (int)MathHelper.Clamp(EasedOver * (speed > 0f ? speed / _air.Dt : 2f), 1f, 120f);
        }

        // How fast the clock that is shown is to run now. At the time speed, and at nothing at once when the weather is held, but for two things.
        private void Runs(float speed, long now, bool news)
        {
            if (!Conditions.Stands(_key, _seed, now, out double shown, out double newest))
                return;

            // It may not come to the newest step before there is another. So after each hand-over, or when the speed has changed, it is
            // found how fast it can go: by what there is ahead of it, and the time until there will be more and half of that
            // again. That is far over the time speed as a rule, and says nothing. Only when the steps cannot be made as fast as
            // they are wanted does it count, and then the clock goes just as fast as they come.
            if (speed != _paceFor || speed > 1f && _fastSince == 0L)
                Ran(speed, now, shown);
            if (news || speed != _paceFor)
                _paceMost = (newest - shown) / (1.5 * _needs);
            _paceFor = speed;
            double pace = Math.Min(speed, _paceMost);

            // A clock that was very fast has the model a long way ahead: at 2,000, twenty minutes. If it stopped running fast at
            // once it would be twenty minutes of the player's before the model took another step, with the sun and the settings
            // of today. So it runs down to a slower speed within a second or two, over as much of that way as is too much.
            double over = speed > 0f ? _clock - shown - Ahead(speed) - Math.Max(2.0 * _ordinary, AheadStays) : 0.0;
            if (over > 0.0)
                pace = Math.Max(pace, Math.Min(_paceRan, speed + 40.0 * Math.Sqrt(over)));

            if (pace == _paceTold)
                return;
            _paceTold = pace;
            if (pace > 0.0)
                _paceRan = pace;
            Conditions.Pace(_key, _seed, pace, now);
        }

        // The time speed has just been changed. The log has how far the weather has gone at one over 1, if that stood for a while.
        private void Ran(float speed, long now, double shown)
        {
            double lasted = _fastSince != 0L ? (now - _fastSince) / (double)Stopwatch.Frequency : 0.0;
            if (lasted >= 5.0 && _paceFor > 1f)
                Plugin.Log("Weather model: " + lasted.ToString("0", CultureInfo.InvariantCulture) + " s at time speed " + _paceFor.ToString("0.#", CultureInfo.InvariantCulture) + ": the weather went on by "
                    + ((shown - _fastFrom) / 86400.0).ToString("0.00", CultureInfo.InvariantCulture) + " days, " + ((shown - _fastFrom) / lasted).ToString("0", CultureInfo.InvariantCulture) + " times as fast as the player's time (a step of " + _air.Dt.ToString("0", CultureInfo.InvariantCulture)
                    + " s takes " + _stepMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms).");
            _fastSince = speed > 1f ? Math.Max(now, 1L) : 0L;
            _fastFrom = shown;
        }

        // What is kept as owed to the model's clock: the time from where it stands to the weather's present, which is the clock that is shown.
        private void Owe(long now)
        {
            if (!Conditions.Stands(_key, _seed, now, out double shown, out _))
                return;
            lock (Time)
                _owed = shown - _clock;
        }

        // The length of a step: the ordinary one, doubled as often as it takes for there to be no more than a few in a second. And when there are more than three of them in one, several threads are at it.
        private void Paced(float speed)
        {
            float want = _ordinary;
            while (speed > PaceMost * want && want < 600f)
                want *= 2f;
            if (want == _ordinary)
                _air.Pace(false, 0f);
            else
                _air.Pace(true, want);
            _air.Threads = speed > 3f * _air.Dt ? QuickThreads : 1;
        }
    }
}
