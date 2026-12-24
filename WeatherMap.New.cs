using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using VRageMath;

namespace WeatherSurfaces
{
    // The new weather model (AirModel*.cs), given the life today's has.
    //
    // A WeatherMap is one planet's weather, with the model inside it. The model tells the conditions itself, all of them. The
    // fields of the older kind are still filled from it, by the rules of OldFields below, for what goes by them (the map handed
    // to the drawing, the menu's views) until each has a source of its own. If the model stops on an error, the weather stands
    // still as it was, is drawn as ever, and is begun again when its wait is over (Watch, BeginAgain; Faults.NewModel).
    internal sealed partial class WeatherMap
    {
        private AirModel _air;                      // its model: null until its stepping thread has made it
        private AirGround _land;                    // the ground as the model has it,
        private AirSun _sky;                        // and the sun
        private bool _fresh;                        // the model has just been put back from a kept state: what follows from that is still to be worked out (Ready)
        private volatile int _runInNew;             // quick steps still to go before its weather is to be seen,
        private int _runInWhole;                    // of so many
        private float _ordinary;                    // seconds in one of its ordinary steps
        private double _toldClock = double.NaN;     // the step that the conditions and the fields of today's kind were last filled from

        // The new weather has a chance of its own: the planet's number with this laid over it, and the world's (SeedNew). So the two
        // weathers of one planet are told apart by whoever draws lots for them, and one shown after the other is taken for what it
        // is: another weather, and not a later step of the same.
        private const ulong NewMark = 0x4E45575745415448UL;

        // The depth of the weather on the stock planet, metres, from the low ground to the top of the greatest storm. Other planets
        // have it times their factor (PlanetFactors.AirDepth), which has the owner's Weather depth in it. (The old cloud's own
        // "Cloud depth" is not asked: that one counts from the cloud base, and an old setting is not to mean something new.)
        internal const float NewDepth = 5700f;

        // How much of the way from the low ground up to where the game's air ends the tallest storms may reach. (The same as for today's: PlanetFactors.TopsUnder.)
        private const float TopsUnder = 0.95f;

        // The quick start: how many times over the air has time to go one radius of the planet (the model's crossing), and the
        // most steps it may take. On a large planet four crossings are more steps than there is time for: it begins from a
        // first state near what it will settle to, with lows of every age, and goes on settling as it runs. A hundred steps are
        // four crossings on the stock planet and on a small one, and a third of one on a planet of 1,000 km; more of them bring the
        // cover there no nearer to what it becomes, and only keep the player waiting (tools\weather-list.ps1 -First).
        private const float RunInCrossings = 4f;
        private const int RunInMost = 100;

        // Steps are made longer when the clock runs so fast that there would be more than this many of them a second.
        private const float PaceMost = 4.5f;

        // Seconds of the player's time over which a finer reading of the ground is taken up.
        private const float EasedOver = 60f;

        private static int QuickThreads => MathHelper.Clamp(Environment.ProcessorCount / 4, 1, 4);      // (never more than a quarter of what the processor has)

        // ---- beginning again (game thread) ---------------------------------------------------------------------

        // The new weather's stepping ended on an error and its wait is over (Watch): it is begun again on the same planet, from what
        // the world has of it (the first time how it was last seen; after that, afresh: Keep), or else from nothing.
        private static void BeginAgain()
        {
            WeatherMap was = _now;
            _generation++;  // (before it is let go: see Stop)
            LetGo();
            _died = -1;
            WeatherMap begun = Keep(was._key, was._seed, was._radius, null) ?? new WeatherMap { _key = was._key, _radius = was._radius, _seed = was._seed };
            begun._name = was._name;
            begun.Inherit(was);
            begun.GroundKnown();
            _now = begun;
            // (What is shown is the stopped weather's, under the same planet and seed: left standing, the one begun would take it for its
            // own and wait on a clock that is not its. It shows its own within the second or two of its quick start.)
            Conditions.Clear();
            int generation = _generation;
            Plugin.Log("Weather model: the weather of \"" + begun._name + "\" is begun again after its error.");
            OnItsOwn(() => begun.Run(generation, begun._seed, false));
        }

        // What the new weather's chance is begun from: the planet's own number, with the mark over it that tells it from today's, and
        // the number that stands for the world. (Worlds made from one template have the same planets in them, with the same
        // numbers. Without the world's own, every one of them would have the same weather, low for low.)
        private static ulong SeedNew(ulong planets)
        {
            return planets ^ NewMark ^ WorldStore.Seed;
        }

        // The first reading of the ground is there, and the rest is the survey's to read.
        private void GroundKnown()
        {
            _first = N;
            _detail = FN;
            _started = true;
        }

        // ---- the stepping, on its own thread ------------------------------------------------------------------------

        private void RunNew(int generation)
        {
            try
            {
                GoThrough(generation);
                if (Prepared(generation))
                    GoOnNew(generation);
            }
            catch (Exception ex)
            {
                // The weather stands still as it was last handed out, and is drawn as ever (Conditions.Shown never goes past the newest
                // step). It is begun again when its wait is over (Watch): the first time from how it was last seen, and after that from
                // a new beginning, for what stops it may be in the state it had (see CopySeen).
                if (generation == _generation)
                {
                    string then = Faults.Stop(Faults.NewModel, ex);
                    Status = "Weather model: " + Faults.Says(Faults.NewModel);
                    Plugin.Log("Weather model stopped; the weather stands still until it is begun again. " + then + " " + ex);
                    // (The very last: Watch, on the game's thread, is not to see it before the stop is noted, or it would begin again at once.)
                    _died = generation;
                }
                else
                {
                    Plugin.Log("Weather model: the stepping thread of a new weather already let go ended on an error: " + ex);
                }
            }
        }

        // The model is made, if it was not put together from what the world had kept (GoThrough), and its weather is run in. False if it has been let go meanwhile.
        private bool Prepared(int generation)
        {
            Faults.Trip(Faults.NewModel);
            if (_air == null)
            {
                GroundSurvey survey = AwaitSurvey(generation);
                if (generation != _generation)
                    return false;
                var land = new AirGround();
                if (survey != null)
                    land.Take(survey, _radius);
                else
                    land.Plain(High, Wet, _lowShare, _span, _radius);

                lock (Stepping)
                {
                    Found(land, new AirSun(), Resolved.Fresh());

                    // The weather's present, at the end of the run-in, is now by the world's clock (and the model is then as far ahead of
                    // it as it is to keep): so the sun has gone over all through it as it does, and stands where it stands when the weather is first seen.
                    _runInWhole = (int)Math.Min(Math.Ceiling(RunInCrossings * _air.Crossing / _air.Dt), RunInMost);
                    lock (Time)
                        _owed = _runInWhole * (double)_air.Dt - Ahead(Speed);
                    if (Beside(_clock + _owed, true))
                        _air.Measure();
                    _air.Begin(_seed, 0.0);
                    _runInNew = _runInWhole;
                }

                CultureInfo c = CultureInfo.InvariantCulture;
                Plugin.Log("Weather model: the new weather of \"" + _name + "\" begins: radius " + (_radius / 1000f).ToString("0.0", c) + " km, " + (_air.Depth / 1000f).ToString("0.0", c)
                    + " km deep, air " + _air.Air.ToString("0.00", c) + ", day " + _sky.Day.ToString("0", c) + " s; " + _runInWhole + " quick steps of " + _air.Dt.ToString("0", c) + " s first"
                    + (survey == null ? "; THE GROUND SURVEY IS NOT THERE, and plain ground is used" : string.Empty) + ".");
            }

            lock (Stepping)
                Ready();
            long began = Stopwatch.GetTimestamp();
            int ran = _runInNew;
            while (_runInNew > 0)
            {
                if (generation != _generation)
                    return false;
                Faults.Trip(Faults.NewModel);
                lock (Stepping)
                {
                    _air.Threads = QuickThreads;
                    Step();
                    _runInNew--;
                    lock (Time)
                        _owed -= _air.Dt;       // (its present stands still meanwhile)
                }

                _time.Stepped();

                if (_runInNew % 10 == 0)
                    Status = "New weather model: the weather of \"" + _name + "\" is building up (" + (100 - 100 * _runInNew / Math.Max(_runInWhole, 1)) + "%).";
            }

            lock (Stepping)
            {
                _air.Threads = 1;
                // (A weather put by in the middle of its run-in, and taken up before any time has gone by, has no quick steps to go and
                // no ordinary step yet. One of no length would be doubled for ever: see Paced, which is at it with the lock in its hand.)
                if (ran > 0 || !(_ordinary > 0f))
                {
                    _air.Pace(false, 0f);
                    _ordinary = _air.Dt;
                    Beside(_clock + _owed, true);       // (a second or two have gone by in the world meanwhile)
                }
            }

            if (ran > 0)
                Plugin.Log("Weather model: the new weather is there after " + ran + " quick steps in " + ((Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture)
                    + " s. A step is " + _ordinary.ToString("0", CultureInfo.InvariantCulture) + " s from here on.");
            Shows(generation);
            return generation == _generation;
        }

        private GroundSurvey Surveyed => _key == 0L ? GroundSurvey.Now : GroundSurvey.Of(_key);

        // The survey of this planet. (Its first reading is given out on the game's thread as soon as the low ground is known: in
        // the same update, or a few after.)
        private GroundSurvey AwaitSurvey(int generation)
        {
            for (int n = 0; n < 300 && generation == _generation; n++)
            {
                GroundSurvey survey = Surveyed;
                if (survey != null)
                    return survey;
                if (Faults.Ground.Stopped)
                    break;
                Thread.Sleep(10);
            }

            return null;
        }

        // So much of the weather's time has gone by with nobody there, and its present is so much later. The model is brought as far
        // ahead of that as it is to keep, in quick steps: as many of them at the most as the run-in of a planet met for the first time
        // has. What is more than that is passed over, and the clock put on by it. (Nothing at all, if it was left only a moment ago.)
        private void GoneBy(double away)
        {
            double present = _clock + _owed + away, wanted = present + Ahead(Speed);
            _runInWhole = _runInNew = 0;
            if (Inputs(Resolved.Fresh()))
                _air.Measure();
            if (wanted > _clock)
            {
                _air.Threads = QuickThreads;
                _air.Quick = true;
                _air.QuickStep = 0f;
                _air.Anew();
                _runInWhole = _runInNew = (int)Math.Min(Math.Ceiling((wanted - _clock) / _air.Dt), Math.Min(Math.Ceiling(RunInCrossings * _air.Crossing / _air.Dt), RunInMost));
                _clock = _air.Clock = Math.Max(_clock, wanted - _runInWhole * (double)_air.Dt);
            }

            lock (Time)
                _owed = present - _clock;
            Beside(present, true);
        }

        // ---- what the model is told --------------------------------------------------------------------------------

        // The model made for this planet, with everything it is to be told: Begin is still to be called.
        private void Found(AirGround land, AirSun sky, Resolved use)
        {
            _land = land;
            _sky = sky;
            _sky.Go(_key == 0L ? TestPath() : SunPath.Now);
            _air = new AirModel { Land = land, Sun = sky, Quick = true, Threads = QuickThreads };
            Inputs(use);
            _air.Measure();
        }

        // The planet and the owner's settings. True if any of it is another than it was.
        private bool Inputs(Resolved use)
        {
            bool turned = _air.By.Take(use);     // (the owner's controls)
            PlanetFacts facts = Planets.Now.Sky;
            if (facts == null || _key != 0L && facts.Key != _key)
                return turned;

            // (How much air there is, for the water it can hold and so for cloud, and how readily it lifts dust, are the planet record's
            // to say: PlanetFacts.AirAmount and DustAir. The game's own density is the stock planet's on nearly every planet, also where the sky is black.)
            float depth = NewDepth * use.Planet.AirDepth, air = facts.AirAmount, density = facts.DustAir, gravity = 9.81f * Math.Max(facts.SurfaceGravity, 0.01f), warmer = Warmer(facts.Level);
            if (_air.Depth == depth && _air.Air == air && _air.Density == density && _air.Gravity == gravity && _air.Warmer == warmer)
                return turned;
            _air.Depth = depth;
            _air.Air = air;
            _air.Density = density;
            _air.Gravity = gravity;
            _air.Warmer = warmer;
            return true;
        }

        // How much warmer than the stock planet one is whose definition gives this class of temperature, in degrees. (The game has
        // five classes, and the one sun for all.)
        private static float Warmer(string level)
        {
            switch (level)
            {
                case "ExtremeFreeze": return -45f;
                case "Freeze": return -20f;
                case "Hot": return 10f;
                case "ExtremeHot": return 25f;
                default: return 0f;
            }
        }

        // Before a step (holding Stepping): the ground goes a step further towards the newest reading of it, if it is on its way
        // to one (it is there after `steps` of them; 0: it waits for the next step); the sun's clock is looked at, and what the owner has set. `weatherNow` is
        // the weather's present, which is what is shown just now; NaN when no step is to follow. True if the model has been measured again.
        private bool Told(double weatherNow, int steps)
        {
            bool measure = steps > 0 && _land.Follow(Surveyed, steps);
            if (Inputs(Resolved.Fresh()))
                measure = _set = true;
            if (!double.IsNaN(weatherNow))
                measure |= Beside(weatherNow, false);
            if (measure)
            {
                Ready();
                _air.Measure();
            }

            return measure;
        }

        // The sun's clock laid beside the weather's, if they have come apart by more than a seven hundred and twentieth of a day
        // (half a degree of the sun's way) or one goes at another pace now; and never otherwise, since the pairing is part of the
        // state. True if the sun goes another way than it did.
        //
        // That is so at time speed 1 and under it. Over it the weather's sun goes round by the weather's own clock, once in as much of its time as the world's
        // day has seconds, on from where it stood. By the world's clock it would all but stand still there: at time speed 2,000, with a day of eight hours, for
        // two years of weather a turn. The one side of the planet was heated all that time and the other never, and rain and high cloud stayed
        // where they were. (All in the model that goes by the length of the day has always been measured in the weather's own time.)
        // The sun in the game's sky is the world's, always. When the speed is 1 again, the weather's goes back to that one: see GoesBack.
        private bool Beside(double weatherNow, bool anew)
        {
            SunClock now = _time.Beside(this, weatherNow);
            if (now == null)
                return false;
            bool other = _sky.Go(now.Path);
            // (A step made while the weather is held is one of the run-in, and has the sun go over as it will when the weather is let go.)
            double rate = now.Rate > 0.0 ? now.Rate : MathHelper.Clamp(WeatherState.SkySpeed, 0f, 5000f);
            if (rate > 1.0 && !TestWorldsSun)
            {
                if (anew || other)
                {
                    _sky.Weather = now.Weather;
                    _sky.World = now.World;
                    _sky.Rate = AirSun.Marked(1.0);
                }
                else
                {
                    _sky.Goes(1.0, _clock);
                }
            }
            else if (!anew && !other && GoesBack(now, rate))
            {
            }
            else if (anew || other || _sky.Rate != rate || Math.Abs(_sky.WorldAt(weatherNow) - now.World) > (_sky.Day > 0.0 ? _sky.Day : 7200.0) / 720.0)
            {
                _sky.Weather = now.Weather;
                _sky.World = now.World;
                _sky.Rate = rate;
            }

            if (other && _ordinary > 0f)
            {
                // (The day may be another, and an ordinary step with it.)
                _air.Pace(false, 0f);
                _air.Anew();
                _ordinary = _air.Dt;
            }

            return other;
        }

        // How it goes back to the world's sun: it runs so many times faster than that until it has come up to it, or nearly waits for it (it never goes backward), whichever takes less of the
        // weather's time. That is a twelfth of a day at the most. The ground and the air take a twentieth to a seventh of a day to follow the sun, so nothing in the weather jumps.
        private const double SunRuns = 11.0, SunWaits = 0.1;

        // Before a step at time speed 1 or under it: true while the weather's sun is on its way back to the world's, after a time speed over 1.
        private bool GoesBack(SunClock now, double rate)
        {
            double day = _sky.Day;
            if (!_sky.Own || !(day > 0.0) || TestWorldsSun)
                return false;

            // (Both suns as they stand at the model's own clock, which is ahead of what is shown: a step goes on from there.)
            double lead = Math.IEEERemainder(now.World + (rate > 0.0 ? (_clock - now.Weather) / rate : 0.0) - _sky.WorldAt(_clock), day);
            if (Math.Abs(lead) <= day / 720.0)
                return false;       // (it is there: the clocks are laid beside each other as ever)
            if (!(rate > 0.0))
                return true;

            double worlds = 1.0 / rate, ahead = lead >= 0.0 ? lead : lead + day, behind = day - ahead;
            double pace = ahead / SunRuns <= behind / (worlds - SunWaits) ? worlds + Math.Min(SunRuns, ahead / _air.Dt) : worlds - Math.Min(worlds - SunWaits, behind / _air.Dt);
            _sky.Goes(1.0 / pace, _clock);
            return true;
        }

        /// <summary>For the check: the weather's sun is the world's at every time speed, as it was up to 23 December 2026.</summary>
        internal static bool TestWorldsSun;

        // After a kept state has been put back: what follows from it is worked out again. (None of it is in the state, and none of
        // it changes the state.)
        private void Ready()
        {
            if (!_fresh)
                return;
            _fresh = false;
            Resolved use = Resolved.Fresh();
            _air.By.Take(use);   // (they are not in the state: what is told first would be told with every one of them at 1)
            _air.Measure();
            _air.FindOut();
        }

        // ---- one step ----------------------------------------------------------------------------------------------

        private void StepNew()
        {
            long began = Stopwatch.GetTimestamp();
            Ready();
            _air.Advance();
            StormsTake(_air);       // (WeatherMap.Storms.cs)
            _clock = _air.Clock;
            Sound();
            for (int at = 0; at < FN; at++)
                Rain[at] = AirModel.Sat(Falls(at));     // (what it leaves on the ground is the ground record's to say: GroundRecord.cs)
            Remember();     // (for the world's file: WeatherMap.KeepNew.cs)
            Ran();          // (for bringing it round to a moved control: WeatherMap.Turn.cs)
            _stepMilliseconds = _stepMilliseconds * 0.9 + (Stopwatch.GetTimestamp() - began) * 100.0 / Stopwatch.Frequency;
        }

        // A number that is none spreads over the whole planet in a few steps and never goes away again: that is an error like any
        // other. One row is looked at in a step, each in its turn.
        private void Sound()
        {
            for (int at = (int)(_air.Steps % FineH) * FineW, end = at + FineW; at < end; at++)
            {
                float all = _air.Warm[at] + _air.Damp[at] + _air.Chill[at] + _air.Heat[at] + _air.Mixed[at] + _air.Soil[at] + _air.CloudE[at] + _air.CloudN[at];
                if (float.IsNaN(all) || float.IsInfinity(all))
                    throw new InvalidDataException("the new weather has a number in it that is none (column " + at % FineW + ", row " + at / FineW + ", step " + _air.Steps + ")");
            }
        }

        // What falls at a cell, 0 to 1, as today's drawing and today's ground take rain: steady rain as it is, a third of drizzle,
        // and showers by how much of the ground they are over (a sixth of it is as much as that drawing can show).
        private float Falls(int at)
        {
            return Math.Max(Math.Max(_air.Steady[at], 0.35f * _air.Drizzle[at]), AirModel.Sat(6f * _air.Showers[at])) * _air.By.Rain;
        }

        // ---- what it tells ------------------------------------------------------------------------------------------

        // The conditions, from the new model's own fields: every number of every cell.
        private void FillNew(Conditions into)
        {
            Ready();
            TellNew(into, _air, _clock);
        }

        private float LowGroundNow => _key == 0L ? Planets.Now.LowGround : _lowGround;       // (a made-up planet's is in its made-up record)

        // (`only`: for the storms' own work, which asks for a few places: AirModel.Tell.)
        private void TellCells(Condition[] cells, AirModel air, int[] only)
        {
            PlanetFacts facts = Planets.Now.Sky;
            if (facts != null && (_key == 0L || facts.Key == _key))
                air.Ends = TopsUnder * (facts.Radius + facts.AirLimit - LowGroundNow);

            // (By a few threads at once, as today's are filled: this is wanted soon, and is the same for any number of them.)
            int threads = air.Threads;
            air.Threads = QuickThreads;
            air.Tell(cells, only);
            air.Threads = threads;
        }

        // (Also by a model that is not this weather's yet, at its own clock: WeatherMap.Turn.cs.)
        private void TellNew(Conditions into, AirModel air, double clock)
        {
            into.Key = _key;
            into.Seed = _seed;
            into.Clock = clock;
            into.Radius = _radius;
            into.LowGround = LowGroundNow;
            into.Depth = air.Depth;
            TellCells(into.Cells, air, null);

            // (Over a deep deck on high ground the high sheet would come out over the greatest height there is for cloud: there it is as deep as there is room for.)
            Condition[] cells = into.Cells;
            for (int at = 0; at < FN; at++)
                if (cells[at].HighBase + cells[at].HighDeep > cells[at].Top)
                    cells[at].HighDeep = Math.Max(cells[at].Top - cells[at].HighBase, 0f);
            Sky.LessOf(cells);        // (test pictures alone)

            // (And the height at which the ground freezes: the model knows how warm the ground is where it lies as high as the land round about.)
            float degree = Conditions.FreezeHeight(1f, Math.Max(air.Depth, 1f));
            for (int at = 0; at < FN; at++)
                into.Frost[at] = Math.Max(air.Region[at], 0f) + air.Ts[at] * degree;
            Conditions.Even(into.Frost);
            into.FrostKnown = true;
            Array.Copy(air.GroundE, into.GroundE, FN);
            Array.Copy(air.GroundN, into.GroundN, FN);
            into.GroundKnown = true;
        }

        // Only the visible high sheet has inertia. Keep this per planet and out of
        // AirModel, so heating, rainfall, saved state and the owner's look controls
        // all retain their own timing. Existing interpolation runs between updates.
        // (What it goes by is kept with the world all the same: WeatherMap.KeepHigh.cs.)
        internal static void AdvanceCirrus(Condition[] cells, Vector3[] history, double elapsed)
        {
            // At the ordinary rate a sustained change reaches 63% in two and a
            // half weather minutes. A fresh field starts at its actual coverage.
            float by = elapsed >= 0.0 && elapsed < 900.0 ? (float)(1.0 - Math.Exp(-elapsed / 150.0)) : 1f;
            for (int i = 0; i < cells.Length; i++)
            {
                ref Condition c = ref cells[i];
                var ice = new Vector3(c.High, c.HighBase, c.HighDeep);
                if (by < 1f)
                {
                    ice = Vector3.Lerp(history[i], ice, by);
                    c.High = ice.X;
                    c.HighBase = Math.Max(ice.Y, Math.Min(c.HighBase, c.Base + c.Deck));
                    c.HighDeep = Math.Max(0f, Math.Min(ice.Z, c.Top - c.HighBase));
                }
                history[i] = ice;
            }
        }

        // On the stepping thread, each time the map goes to the drawing: the conditions are given out if there has been a step
        // since they last were.
        private void HandConditionsNew()
        {
            if (_handedUse == null)
            {
                _toldClock = double.NaN;
                _fresh = true;      // (what has been found out is found out again, as it is after a hot reload: it changes nothing of the weather to come)
            }

            if (_toldClock == _clock)
                return;

            Conditions into = Conditions.Blank();
            // (Asked after the blank one was begun and not before: see HandConditions.)
            if (!ReferenceEquals(_now, this) || !_started)
                return;
            _handedUse = Resolved.Now;
            FillNew(into);
            EaseHigh(into.Cells, _set);
            OldFields(into.Cells);
            _toldClock = _clock;
            into.InOrder();
            GivenOut();         // (before they are, and not after: so whatever is seen of them has been noted, whenever a save comes)
            long now = _time.Now;
            bool there = Conditions.Stands(_key, _seed, now, out double shown, out _);
            if (!there && double.IsNaN(_shownFrom))
            {
                // (What was shown has been let go of since it was last looked at. It begins again at its present: as a step like any other it would be the first one there is, and nobody would tell its clock how to run.)
                lock (Time)
                    _shownFrom = _clock + _owed;
            }

            if (!double.IsNaN(_shownFrom))
            {
                Conditions.Begin(into, _shownFrom, _paceTold, now, _before);
                _before = null;
                _shownFrom = double.NaN;
            }
            else
                Conditions.Publish(into, now, _set && _clock - shown > 2.0 * Speed);      // (what the owner has just set is shown at once, if it would be more than two seconds before the clock that is shown comes to this step)

            _set = false;
        }

        // Whether the map in hand (Work) is another than the last one given out. The drawing slides from each map it is told of to the
        // next, over as long as there was between them (Sky.SlideMap). Told of the same one over and over it would hurry there in
        // half a second and stand still until the next step, which at a slow clock is a minute away. (While a field is being looked
        // at in place of the cloud it is told each time, so that another one shows at once.)
        private unsafe bool AnotherMap()
        {
            if (!_ready || WeatherState.SkyShow != 0)
                return true;
            fixed (byte* a = Work, b = Shared)
            {
                ulong* x = (ulong*)a, y = (ulong*)b;
                for (int n = 0, end = Work.Length / 8; n < end; n++)
                    if (x[n] != y[n])
                        return true;
            }

            return false;
        }

        // For whoever reads the fields of today's kind outside the game, where nothing is handed over.
        private void Filled()
        {
            if (_toldClock == _clock)
                return;
            Conditions into = Conditions.Blank();
            FillNew(into);
            OldFields(into.Cells);
            _toldClock = _clock;
        }

        /// <summary>
        /// The fields of today's model, filled from the new one, in the measures today's drawing takes them in. (The rules are the
        /// model's designer's: AirModel.TellOld, which writes them as the bytes of the map. Here they go into the fields that the
        /// map's bytes and all the other answers are made from.) What each is now:
        ///   cloud     how much low cloud there is, and more where it rains: the drawing multiplies it by its own setting, closes at 1, and rains from its layer only over 0.88
        ///   Rain      Falls, above (each step fills it as well, for what lands)
        ///   AirE, AirN   the wind at the height of the cloud
        ///   Updraft   how hard air rises under heaps of cloud, and far harder where they can grow into storms and some do
        ///   GroundHumidity   effective mist humidity, including cold air pooling in sheltered valleys
        ///   Rise      broad rising less sinking (only looked at)
        ///   Warm      how warm the ground is now: the sun's part of it is in it already
        ///   humid     so much that DryShare gives back how far up dry air puts the base of the cloud
        ///   High, Wet   the ground's height, and how much water it gives the air, wet from rain as it is now
        /// </summary>
        private void OldFields(Condition[] cells)
        {
            AirModel air = _air;
            float perDry = air.Depth > 0f ? NewDepth / (DryLift * air.Depth) : 0f, perSpan = 1f / Math.Max(_span, 1f);
            Parallel.For(0, FineH, y =>
            {
                for (int at = y * FineW, end = at + FineW; at < end; at++)
                {
                    float ts = air.Ts[at], rises = air.Rises[at];
                    Rain[at] = AirModel.Sat(Falls(at));
                    _cloud[at] = 0.42f * cells[at].Low + 0.58f * Math.Max(cells[at].Steady, 0.5f * cells[at].Drizzle);
                    AirE[at] = cells[at].WindE;
                    AirN[at] = cells[at].WindN;
                    Rise[at] = air.Lift[at] - air.Sinks[at];
                    Updraft[at] = 0.10f * Math.Min(rises, 1.5f) + 0.30f * Math.Min(rises * air.Breaks[at], 2.5f) * AirModel.Sat(40f * air.Showers[at]);
                    // Lift.a used to carry slope lift, which the drawing no longer reads. The cloud's Dry
                    // mixes in the upper air and would hide a humid valley under a dry layer.
                    GroundHumidity[at] = (byte)(255f * air.MistHumidity(at, air.Damp[at] * air.Thins[at] / AirModel.Full(ts)) + 0.5f);
                    Warm[at] = ts;
                    float dry = AirModel.Sat(air.Over[at] * perDry);
                    _humid[at] = (1f - dry) * MathHelper.Clamp(Saturation(ts), 0.05f, 1f);
                    High[at] = _lowShare + Math.Max(_land.Height[at], 0f) * perSpan;
                    Wet[at] = air.AirWater[at] + (1f - air.AirWater[at]) * 0.6f * air.Soil[at];
                }

                // AirDamp samples the half-size map. Each end row there represents one pole,
                // so both source rows need a single value all the way round.
                if (y < 2 || y >= FineH - 2)
                {
                    int first = y * FineW, sum = 0;
                    for (int x = 0; x < FineW; x++)
                        sum += GroundHumidity[first + x];
                    byte average = (byte)((sum + FineW / 2) / FineW);
                    for (int x = 0; x < FineW; x++)
                        GroundHumidity[first + x] = average;
                }
            });
        }

        // The wind where the camera is, for whatever goes by the model's wind near the ground. Today's model has one wind, up at the
        // cloud, and whoever feels it takes the share of it that is left so far above the ground (Sky.SurfaceShare). The new one knows
        // the wind on the ground as well: slower, and turned towards where the pressure is low. So what is given is such that the
        // share taken on the ground makes it the ground's own wind, and up at the cloud the cloud's, with an even passage between.
        private void WindNew(float fx, float fy, ref float east, ref float north)
        {
            float ground = Sky.SurfaceShare(0f), here = Sky.SurfaceShare(WeatherState.OverGround);
            float up = ground < 0.999f ? MathHelper.Clamp((here - ground) / (1f - ground), 0f, 1f) : 1f, whole = 1f / Math.Max(ground, 0.05f);
            float groundE = Between(_air.GroundE, FineW, FineH, fx, fy) * whole, groundN = Between(_air.GroundN, FineW, FineH, fx, fy) * whole;
            east = groundE + (east - groundE) * up;
            north = groundN + (north - groundN) * up;
        }

        // How damp the air is at the ground where the camera is: the water in it against what would fill it.
        private float DampNew(float fx, float fy)
        {
            return MathHelper.Clamp(Between(_air.Damp, FineW, FineH, fx, fy) * Between(_air.Thins, FineW, FineH, fx, fy) / Math.Max(AirModel.Full(HereGround), 0.05f), 0f, 1.2f);
        }

        private void StatusNew(float lat, float fx, float fy)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            float Here(float[] field) => Between(field, FineW, FineH, fx, fy);
            double cover = 0.0, wetting = 0.0, whole = 0.0;
            for (int y = 0; y < FineH; y++)
            {
                float area = FineCos[y];
                for (int at = y * FineW, end = at + FineW; at < end; at++)
                {
                    cover += _air.Cover[at] * area;
                    wetting += (_air.Steady[at] > 0.05f || _air.Drizzle[at] > 0.2f ? 1f : _air.Showers[at]) * area;
                }

                whole += area * FineW;
            }

            _atWork = Seen();
            float windE = Here(_air.GroundE), windN = Here(_air.GroundN);
            GroundSurvey survey = Surveyed;
            Status = "New weather model: \"" + _name + "\", day " + (_clock / 86400.0).ToString("0.00", c) + ", " + _air.LowCount + " lows, cloud over " + (100.0 * cover / whole).ToString("0", c)
                + "% of the planet, raining over " + (100.0 * wetting / whole).ToString("0", c) + "%."
                + "\nUnder you (latitude " + MathHelper.ToDegrees(lat).ToString("0", c) + "): cloud " + Here(_air.Cover).ToString("0.00", c) + ", high cloud " + Here(_air.HighCover).ToString("0.00", c)
                + ", steady rain " + Here(_air.Steady).ToString("0.00", c) + ", drizzle " + Here(_air.Drizzle).ToString("0.00", c) + ", showers over " + (100f * Here(_air.Showers)).ToString("0.0", c)
                + "% of the land here; the air " + (100f * DampNew(fx, fy)).ToString("0", c) + "% full of water, the ground " + HereGround.ToString("0", c) + " degrees, wind on it "
                + Math.Sqrt(windE * windE + windN * windN).ToString("0", c) + " m/s; rising " + Here(_air.Rises).ToString("0.00", c) + ", unstable " + Here(_air.Breaks).ToString("0.00", c) + "."
                + "\nGround: " + (survey == null ? "as it was last read" : survey.Stage == GroundSurvey.Reading.Coarse ? "first reading" : survey.Stage == GroundSurvey.Reading.Refining ? "read once over" : "read in full")
                + (_land.Moving ? ", being taken up" : string.Empty) + ". A step is " + _air.Dt.ToString("0", c) + " s of weather and takes " + _stepMilliseconds.ToString("0.0", c) + " ms, on a thread of its own.";
        }

        // ---- the state copied out, and put back ---------------------------------------------------------------------
        //
        // The same form as today's weather has (blocks with names, see Pack): its "planet", "clock" and "survey" are the same. A
        // state with a block "new" in it is the new weather's. Today's has none, and is read as it always was.

        // (2 since the weather of 22 December 2026. A state of number 1 has none of the three fields that came with it, and is brought over: AirModel.StateHas.)
        private const int NewLayout = 2;

        private KeyValuePair<string, float[]>[] KeptNew()
        {
            var all = new List<KeyValuePair<string, float[]>>(_air.State());
            float[][] fields = _land.Fields;
            for (int n = 0; n < fields.Length; n++)
                all.Add(new KeyValuePair<string, float[]>("land." + AirGround.Names[n], fields[n]));
            return all.ToArray();
        }

        // Null if there is nothing to keep yet.
        private byte[] PackNew()
        {
            if (_air == null || _air.Chance == 0UL)
                return null;

            double owed;
            lock (Time)
                owed = _owed;

            using (var stream = new MemoryStream(FN * 4 * 28))
            using (var w = new BinaryWriter(stream, Encoding.UTF8))
            {
                w.Write(PackMagic);
                w.Write(PackLayout);
                Block(w, "planet", b => { b.Write(_key); b.Write(_seed); b.Write(_radius); b.Write(_name ?? "?"); });
                Block(w, "clock", b => { b.Write(_clock); b.Write(owed); b.Write(_runInNew); b.Write(_air.Chance); });
                Block(w, "survey", b => { b.Write(_span); b.Write(_lowShare); b.Write(_lowGround); b.Write(_first); b.Write(_detail); });
                Block(w, "new", b =>
                {
                    b.Write(NewLayout);
                    b.Write(_runInWhole);
                    b.Write(_ordinary);
                    _air.Write(b);
                    _sky.Write(b);
                    _land.Write(b);
                });
                Block(w, "new.lows", b => _air.WriteLows(b));
                foreach (KeyValuePair<string, float[]> field in KeptNew())
                {
                    var bytes = new byte[field.Value.Length * 4];
                    System.Buffer.BlockCopy(field.Value, 0, bytes, 0, bytes.Length);
                    w.Write(field.Key);
                    w.Write(bytes.Length);
                    w.Write(bytes);
                }

                w.Flush();
                return stream.ToArray();
            }
        }

        private static WeatherMap UnpackNew(Dictionary<string, byte[]> blocks)
        {
            var model = new WeatherMap { _land = new AirGround(), _sky = new AirSun() };
            model._air = new AirModel { Land = model._land, Sun = model._sky };
            using (BinaryReader b = Open(blocks, "planet"))
            {
                model._key = b.ReadInt64();
                model._seed = b.ReadUInt64();
                model._radius = b.ReadSingle();
                model._name = b.ReadString();
            }

            using (BinaryReader b = Open(blocks, "clock"))
            {
                model._clock = b.ReadDouble();
                model._owed = b.ReadDouble();
                model._runInNew = b.ReadInt32();
            }

            using (BinaryReader b = Open(blocks, "survey"))
            {
                model._span = b.ReadSingle();
                model._lowShare = b.ReadSingle();
                model._lowGround = b.ReadSingle();
            }

            using (BinaryReader b = Open(blocks, "new"))
            {
                int layout = b.ReadInt32();
                if (layout < 1 || layout > NewLayout)
                    throw new InvalidDataException("the new weather's layout in it is number " + layout + " and this build's is number " + NewLayout);
                model._runInWhole = b.ReadInt32();
                model._ordinary = b.ReadSingle();
                model._air.Read(b);
                model._sky.Read(b);
                model._land.Read(b);
            }

            using (BinaryReader b = Open(blocks, "new.lows"))
                model._air.ReadLows(b);
            model._air.StateHas(blocks.ContainsKey);
            foreach (KeyValuePair<string, float[]> field in model.KeptNew())
            {
                if (!blocks.TryGetValue(field.Key, out byte[] bytes) || bytes.Length != field.Value.Length * 4)
                    throw new InvalidDataException("it has no \"" + field.Key + "\" of this build's size");
                System.Buffer.BlockCopy(bytes, 0, field.Value, 0, bytes.Length);
            }

            if (model._air.Chance == 0UL)
                throw new InvalidDataException("it was taken before the weather had begun");
            model._land.PutBack();
            model._fresh = true;
            model.GroundKnown();
            return model;
        }

        // ---- outside the game -----------------------------------------------------------------------------------------

        // The made-up planet's sun for the checks: the owner's worlds' own, or another day (Sky.TestDay), or a path that goes round another line than the planet's poles (Sky.TestTilted).
        private static SunPath TestPath()
        {
            if (Sky.TestTilted)
            {
                // (The game's stock direction, which a world made from an empty one keeps, and the line the game makes of it. It leans 45 degrees: see SunPath.)
                Vector3D from = Vector3D.Normalize(new Vector3D(0.339467, 0.709795, -0.617213));
                return new SunPath(Vector3D.Cross(Vector3D.Cross(from, Vector3D.Up), from), from, Sky.TestDay);
            }

            return Sky.TestDay == 7200f ? SunPath.MadeUp : new SunPath(Vector3D.Up, Vector3D.Backward, Sky.TestDay);
        }

        // The end of MakeUp, for the new weather: its model on the made-up planet (or on a real one's ground, read from a file:
        // Sky.TestGround), at its beginning.
        private void MakeUpNew()
        {
            if (!string.IsNullOrEmpty(Sky.TestGround))
                GroundSurvey.Open(Sky.TestGround, Planets.Now.Sky.Key);
            var land = new AirGround();
            land.Take(GroundSurvey.Now, _radius);
            _seed = TestSeed ^ NewMark;
            _runInNew = 0;
            Found(land, new AirSun(), Resolved.Fresh());
            _air.Pace(false, 0f);
            _ordinary = _air.Dt;
            _air.Begin(_seed, 0.0);
            _clock = 0.0;
            _toldClock = double.NaN;
            _fresh = false;
        }

        // So much of the planet's time as `steps` of today's model are (and four crossings at least), most of it in quick steps, and
        // the last twenty ordinary ones. At the end of it the sun stands over the side of the planet that the pictures have their light on.
        private void AdvanceNew(int steps)
        {
            if (steps <= 0)
                return;
            _air.Threads = QuickThreads;
            int last = Math.Min(20, steps);
            double time = Math.Max(steps * (double)StepSeconds, RunInCrossings * _air.Crossing) - last * (double)_ordinary;
            _air.Pace(true, 0f);
            int quick = (int)Math.Max(Math.Round(time / _air.Dt), 0.0);
            if (_sky.Day > 0.0)
            {
                _sky.Weather = _clock + quick * (double)_air.Dt + last * (double)_ordinary;
                _sky.World = (Math.Atan2(_sun.X, _sun.Z) / (2.0 * Math.PI) + 1.0) * _sky.Day;
                _sky.Rate = 1.0;
            }

            for (int n = 0; n < quick; n++)
                StepNew();
            _air.Pace(false, 0f);
            for (int n = 0; n < last; n++)
                StepNew();
            Filled();
        }
    }

    // What the checks of the new model set outside the game. (Here and not in Sky.cs, since it is the model's and not the drawing's.)
    internal static unsafe partial class Sky
    {
        /// <summary>For the checks: the length of the made-up planet's day, seconds (0: its sun stands still), and how much air it has against the stock planet. For the new model only.</summary>
        public static float TestDay = 7200f, TestAir = 1f;

        /// <summary>For the checks: the made-up planet's sun goes round a line well away from the poles of its map.</summary>
        public static bool TestTilted;

        /// <summary>For the checks: a file with a real planet's ground in it (tools\survey-list.ps1 -Save), for the new model to run on in place of the made-up planet's. Its heights go with the radius.</summary>
        public static string TestGround = "";
    }
}
