using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using VRageMath;

namespace WeatherSurfaces
{
    // The new weather model (AirModel*.cs), given the life today's has.
    //
    // A WeatherMap is one planet's weather, and is either today's or the new: never both. The new one is the same kind of object
    // to everybody who asks (the front answers from the object in hand, whichever it is), with the new model inside it. The
    // new model tells the conditions itself, all of them. The fields of today's model are then filled from it as well, by the
    // rules of OldFields below, so that whatever goes by those (today's cloud, rain, sound, the wet and the snow on the
    // ground, the menu) goes on working under the new weather until it has been given its own new part.
    //
    // Which of the two runs is NewWeather.On, asked once an update on the game's thread (Update, in WeatherMap.cs). Switched
    // on: today's weather stops where it stands and is put aside, and the new begins. Switched off: today's goes on from where
    // it stood, and nothing of the new is kept. If the new model stops on an error, On says no as well, and today's weather
    // takes its place until the new one is tried again (Faults.NewModel).
    internal sealed partial class WeatherMap
    {
        private bool _new;                          // this is a planet's new weather
        private AirModel _air;                      // its model: null until its stepping thread has made it
        private AirGround _land;                    // the ground as the model has it,
        private AirSun _sky;                        // and the sun
        private bool _fresh;                        // the model has just been put back from a kept state: what follows from that is still to be worked out (Ready)
        private volatile int _runInNew;             // quick steps still to go before its weather is to be seen,
        private int _runInWhole;                    // of so many
        private float _ordinary;                    // seconds in one of its ordinary steps
        private double _toldClock = double.NaN;     // the step that the conditions and the fields of today's kind were last filled from
        private WeatherMap _aside;                  // today's weather, as it stood when the new was switched on

        // The new weather has a chance of its own: the planet's number with this laid over it. So the two weathers of one
        // planet are told apart by whoever draws lots for them, and one shown after the other is taken for what it is: another
        // weather, and not a later step of the same.
        private const ulong NewMark = 0x4E45575745415448UL;

        // The depth of the weather on the stock planet, metres, from the low ground to the top of the greatest storm. Other planets
        // have it times their factor (PlanetFactors.AirDepth), which has the owner's Weather depth in it. (The old cloud's own
        // "Cloud depth" is not asked: that one counts from the cloud base, and an old setting is not to mean something new.)
        private const float NewDepth = 5700f;

        // The quick start: how many times over the air has time to go one radius of the planet (the model's crossing), and the
        // most steps it may take. On a large planet four crossings are more steps than there is time for: it begins from a
        // first state near what it will settle to, with lows of every age, and goes on settling as it runs.
        private const float RunInCrossings = 4f;
        private const int RunInMost = 160;

        // Steps are made longer when the clock runs so fast that there would be more than this many of them a second.
        private const float PaceMost = 4.5f;

        // Seconds of the player's time over which a finer reading of the ground is taken up.
        private const float EasedOver = 20f;

        private static int QuickThreads => MathHelper.Clamp(Environment.ProcessorCount / 4, 1, 4);      // (never more than a quarter of what the processor has)

        // ---- which weather runs (game thread) ---------------------------------------------------------------------

        // The other weather from here on, on the same planet: the switch was thrown, or the new model stopped on an error, or it
        // is to be tried again.
        private static void Change(MyPlanet planet)
        {
            WeatherMap was = _now;
            if (was._new)
            {
                ForgetLeft();       // (nothing of the new weather is kept while it is off)
                WeatherMap aside = was._aside;
                was._aside = null;
                if (aside == null)
                {
                    Begin(planet);
                    return;
                }

                _generation++;
                _died = -1;
                Faults.Clear(Faults.ModelSteps);
                aside._handedUse = null;        // (its conditions are to be given out again, though its clock has not moved)
                _now = aside;
                Keep(aside._key, aside._seed, aside._radius, aside);        // (saved with the world again from here on)
                int old = _generation;
                Task.Factory.StartNew(() => aside.Run(old, aside._seed, true), TaskCreationOptions.LongRunning);
                Plugin.Log("Weather model: the old weather goes on from where it stood.");
                return;
            }

            if (!was._started)
            {
                // (It was still reading the ground: the reading is begun again for the new one.)
                Begin(planet);
                return;
            }

            LetGo();        // (what the world keeps of today's weather is how it stands now, until it goes on)
            _generation++;
            _died = -1;
            Faults.Clear(Faults.ModelSteps);
            var begun = new WeatherMap { _new = true, _key = was._key, _radius = was._radius, _name = was._name, _seed = was._seed ^ NewMark, _aside = was };
            begun.Inherit(was);
            begun.GroundKnown();
            _now = begun;
            int generation = _generation;
            Task.Factory.StartNew(() => begun.Run(generation, begun._seed, false), TaskCreationOptions.LongRunning);
        }

        // The first reading of the ground is there, and the rest is the survey's to read.
        private void GroundKnown()
        {
            _first = N;
            _detail = FN;
            _runIn = 0;
            _started = true;
        }

        // ---- planets that have been left ---------------------------------------------------------------------------

        // The new weather of the last few planets that were left, as plain bytes: it is taken up again on coming back, and has
        // gone on meanwhile.
        private sealed class Left
        {
            public long Key;
            public ulong Seed;
            public float Radius, Span, LowShare, LowGround;
            public double World;                // what the world's clock stood at
            public volatile byte[] Packed;      // null until its stepping thread has put it by, as the last thing it does
            public volatile bool Lost;          // and it could not
        }

        private static readonly List<Left> Bank = new List<Left>();
        private const int BankMost = 3;
        private volatile Left _left;            // where this weather is to be put when its thread ends
        private Left _from;                     // where this weather is to be taken from as its thread begins

        // Game thread, when the planet in hand is let go for another or for none, and before _generation goes up.
        private static void PutBy()
        {
            WeatherMap model = _now;
            if (!model._new || !model._started || _planet == null && model._key != 0L || Faults.NewModel.Stopped)
                return;
            var left = new Left { Key = model._key, Seed = model._seed, Radius = model._radius, Span = model._span, LowShare = model._lowShare, LowGround = model._lowGround, World = SunPath.Beside(0.0).World };
            model._aside = null;
            model._left = left;
            lock (Bank)
            {
                Bank.RemoveAll(one => one.Key == left.Key);
                Bank.Add(left);
                if (Bank.Count > BankMost)
                    Bank.RemoveAt(0);
            }
        }

        private static void ForgetLeft()
        {
            lock (Bank)
                Bank.Clear();
        }

        // Game thread, as a planet's new weather begins: if it was put by when the planet was last left, it goes on from there.
        private bool TakeLeft()
        {
            lock (Bank)
            {
                _from = Bank.Find(one => one.Key == _key && one.Seed == _seed && one.Radius == _radius);
                if (_from == null)
                    return false;
                Bank.Remove(_from);
            }

            _span = _from.Span;
            _lowShare = _from.LowShare;
            _lowGround = _from.LowGround;
            GroundKnown();
            return true;
        }

        private static byte[] Press(byte[] state)
        {
            using (var small = new MemoryStream())
            {
                using (var z = new DeflateStream(small, CompressionLevel.Fastest, true))
                    z.Write(state, 0, state.Length);
                return small.ToArray();
            }
        }

        private static byte[] Unpress(byte[] small)
        {
            using (var z = new DeflateStream(new MemoryStream(small, false), CompressionMode.Decompress))
            using (var state = new MemoryStream(small.Length * 2))
            {
                z.CopyTo(state);
                return state.ToArray();
            }
        }

        // ---- the stepping, on its own thread ------------------------------------------------------------------------

        private void RunNew(int generation)
        {
            try
            {
                if (Prepared(generation))
                    GoOnNew(generation);
                PutByNow();
            }
            catch (Exception ex)
            {
                // The new weather stops, and the old takes its place at the next update (NewWeather.On says no now). It is tried
                // again when its wait is over, from a new beginning: what stopped it may be in the state it had.
                if (generation == _generation)
                {
                    string then = Faults.Stop(Faults.NewModel, ex);
                    Plugin.Log("New weather model stopped; the old weather takes its place. " + then + " " + ex);
                }
                else
                {
                    Plugin.Log("Weather model: the stepping thread of a new weather already let go ended on an error: " + ex);
                }

                Left left = _left;
                if (left != null)
                    left.Lost = true;
            }
        }

        // The planet has been left, if it has: its weather is put by.
        private void PutByNow()
        {
            Left left = _left;
            if (left == null)
                return;
            byte[] state;
            lock (Stepping)
                state = Pack();
            if (state == null)
                left.Lost = true;
            else
                left.Packed = Press(state);
        }

        // The model is made, or taken up from where it was put by, and its weather is run in. False if it has been let go meanwhile.
        private bool Prepared(int generation)
        {
            Faults.Trip(Faults.NewModel);
            if (_from != null)
                TakeUpLeft(generation);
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

                    // The run-in ends now, by the world's clock: so the sun has gone over all through it as it does, and stands
                    // where it stands when the weather is first seen.
                    _runInWhole = (int)Math.Min(Math.Ceiling(RunInCrossings * _air.Crossing / _air.Dt), RunInMost);
                    if (Beside(_runInWhole * (double)_air.Dt, true))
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
                }

                if (_runInNew % 10 == 0)
                    Status = "New weather model: the weather of \"" + _name + "\" is building up (" + (100 - 100 * _runInNew / Math.Max(_runInWhole, 1)) + "%).";
            }

            lock (Stepping)
            {
                _air.Threads = 1;
                if (ran > 0)
                {
                    _air.Pace(false, 0f);
                    _ordinary = _air.Dt;
                }
            }

            if (ran > 0)
                Plugin.Log("Weather model: the new weather is there after " + ran + " quick steps in " + ((Stopwatch.GetTimestamp() - began) / (double)Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture)
                    + " s. A step is " + _ordinary.ToString("0", CultureInfo.InvariantCulture) + " s from here on.");
            return true;
        }

        // The weather goes on by the clock, step by step.
        private void GoOnNew(int generation)
        {
            long handed = 0, looked = 0;
            while (generation == _generation)
            {
                Faults.Trip(Faults.NewModel);
                int done = 0;
                float speed = MathHelper.Clamp(WeatherState.SpeedNow, 0f, 5000f);
                for (; done < 4 && generation == _generation; done++)
                {
                    lock (Stepping)
                    {
                        Paced(speed);
                        float step = _air.Dt;
                        double weatherNow;
                        lock (Time)
                        {
                            if (_owed < step)
                                break;
                            weatherNow = _clock + _owed;
                            _owed -= step;
                        }

                        Told(weatherNow, (int)MathHelper.Clamp(EasedOver * speed / step, 1f, 60f));
                        if (_air.Dt != step)
                        {
                            // (The sun goes another way than it did, and a step with it: the clock gets what this one takes.)
                            lock (Time)
                                _owed += step - _air.Dt;
                        }

                        Step();
                    }
                }

                long now = Stopwatch.GetTimestamp();

                // A step may be a minute away, or the weather held altogether. What is known of the ground, and what the owner
                // sets, shows all the same: the step in hand is told again by it.
                if (done == 0 && speed < 0.4f * _air.Dt && now - looked > Stopwatch.Frequency / 2)
                {
                    looked = now;
                    lock (Stepping)
                    {
                        if (Told(double.NaN, (int)(EasedOver * 2f)))
                        {
                            _air.FindOut();
                            _toldClock = double.NaN;
                        }
                    }
                }

                // To the drawing as today's goes: a few times a second while the weather is moving, and now and then when it is not.
                if (generation == _generation && ((done > 0 && now - handed > Stopwatch.Frequency / 5) || now - handed > Stopwatch.Frequency / 2))
                {
                    HandOver();
                    handed = now;
                }

                if (done == 0)
                    Thread.Sleep(8);
            }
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

        // The weather that was put by when the planet was left, and the time since made up for.
        private void TakeUpLeft(int generation)
        {
            Left from = _from;
            _from = null;
            for (int n = 0; n < 500 && from.Packed == null && !from.Lost && generation == _generation; n++)
                Thread.Sleep(10);       // (it was left a moment ago, and is still being put by)
            string why = "it could not be put by";
            WeatherMap kept = from.Packed == null ? null : Unpack(Unpress(from.Packed), out why);
            if (kept == null || !kept._new)
            {
                Plugin.Log("Weather model: the weather \"" + _name + "\" had when it was left is not taken up (" + why + "). It begins afresh.");
                return;
            }

            double away = Math.Max(SunPath.Beside(0.0).World - from.World, 0.0) * MathHelper.Clamp(WeatherState.SpeedNow, 0f, 5000f);
            lock (Stepping)
            {
                Adopt(kept);
                GoneBy(away);
                Beside(_clock + _runInWhole * (double)_air.Dt, true);
            }

            Plugin.Log("Weather model: the new weather of \"" + _name + "\" is taken up where it was left; " + away.ToString("0", CultureInfo.InvariantCulture) + " s of its time have gone by, made up for in " + _runInWhole + " quick steps.");
        }

        // The weather of another object, which is let go, becomes this one's.
        private void Adopt(WeatherMap kept)
        {
            _air = kept._air;
            _land = kept._land;
            _sky = kept._sky;
            _ordinary = kept._ordinary;
            _clock = kept._clock;
            _fresh = true;
            Array.Copy(kept.LaidSnow, LaidSnow, FN);
            Array.Copy(kept.LaidWet, LaidWet, FN);
            Array.Copy(kept.LaidE, LaidE, FN);
            Array.Copy(kept.LaidN, LaidN, FN);
            Array.Copy(kept.Heat, Heat, FN);
        }

        // So much of the weather's time has gone by with nobody there. The last of it is run through in quick steps, as many as the
        // run-in of a planet met for the first time has. What is more than that is passed over, and the clock put on by it.
        private void GoneBy(double away)
        {
            _air.Threads = QuickThreads;
            Inputs(Resolved.Fresh());
            _air.Quick = true;
            _air.QuickStep = 0f;
            _air.Anew();
            _runInWhole = (int)Math.Min(Math.Ceiling(away / _air.Dt), Math.Min(Math.Ceiling(RunInCrossings * _air.Crossing / _air.Dt), RunInMost));
            _air.Clock = Math.Max(_air.Clock, _air.Clock + away - _runInWhole * (double)_air.Dt);
            _clock = _air.Clock;
            _runInNew = _runInWhole;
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
            for (int i = 0; i < FN; i++)
                Heat[i] = HeatMiddle;       // (see OldFields)
        }

        // The planet and the owner's settings. True if any of it is another than it was.
        private bool Inputs(Resolved use)
        {
            PlanetFacts facts = Planets.Now.Sky;
            if (facts == null || _key != 0L && facts.Key != _key)
                return false;

            // (How much air there is, for the water it can hold and so for cloud, and how readily it lifts dust, are the planet record's
            // to say: PlanetFacts.AirAmount and DustAir. The game's own density is the stock planet's on nearly every planet, also where the sky is black.)
            float depth = NewDepth * use.Planet.AirDepth, air = facts.AirAmount, density = facts.DustAir, gravity = 9.81f * Math.Max(facts.SurfaceGravity, 0.01f), warmer = Warmer(facts.Level);
            if (_air.Depth == depth && _air.Air == air && _air.Density == density && _air.Gravity == gravity && _air.Warmer == warmer)
                return false;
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
        // to one (it is there after `steps` of them); the sun's clock is looked at, and what the owner has set. `weatherNow` is
        // where the weather's clock will stand when all the time it has been given is stepped; NaN when no step is to follow.
        // True if the model has been measured again.
        private bool Told(double weatherNow, int steps)
        {
            bool measure = _land.Follow(Surveyed, steps);
            measure |= Inputs(Resolved.Fresh());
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
        private bool Beside(double weatherNow, bool anew)
        {
            if (_key == 0L)
                return false;       // (the made-up planet's sun is laid once: see AdvanceNew)
            SunClock now = SunPath.Beside(weatherNow);
            bool other = _sky.Go(now.Path);
            if (anew || other || _sky.Rate != now.Rate || Math.Abs(_sky.WorldAt(weatherNow) - now.World) > (_sky.Day > 0.0 ? _sky.Day : 7200.0) / 720.0)
            {
                _sky.Weather = now.Weather;
                _sky.World = now.World;
                _sky.Rate = now.Rate;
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

        // The length of a step: the ordinary one, doubled as often as it takes for there to be no more than a few in a second.
        private void Paced(float speed)
        {
            float want = _ordinary;
            while (speed > PaceMost * want && want < 600f)
                want *= 2f;
            if (want == _ordinary)
                _air.Pace(false, 0f);
            else
                _air.Pace(true, want);
        }

        // After a kept state has been put back: what follows from it is worked out again. (None of it is in the state, and none of
        // it changes the state.)
        private void Ready()
        {
            if (!_fresh)
                return;
            _fresh = false;
            _air.Measure();
            _air.FindOut();
        }

        // ---- one step ----------------------------------------------------------------------------------------------

        private void StepNew()
        {
            long began = Stopwatch.GetTimestamp();
            Resolved use = Resolved.Fresh();
            Ready();
            _air.Advance();
            _clock = _air.Clock;
            Sound();
            Lies(use.PrecipDensity);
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

        // And it lands: by the same rule and at the same paces as under today's model (Step, in WeatherMap.cs), with the new rain
        // and the new warmth of the ground.
        private void Lies(float amount)
        {
            float dt = _air.Dt, laidSeconds = dt / Math.Max(WeatherState.SpeedNow, _runInNew > 0 ? 1f : 0.05f);
            float laidBuild = Math.Max(WeatherState.BuildNow, 1f), laidFade = Math.Max(WeatherState.DryingNow, 1f);
            Action<int> row = y =>
            {
                for (int at = y * FineW, end = at + FineW; at < end; at++)
                {
                    Rain[at] = AirModel.Sat(Falls(at));
                    float falls = MathHelper.Clamp(Rain[at] * amount, 0f, 1f), lay = LaidSnow[at], wet = LaidWet[at];
                    if (falls <= 0f && lay <= 0f && wet <= 0f)
                        continue;       // (nothing falls and nothing lies: most of the planet)

                    float warmNow = _air.Ts[at], snows = falls * Land.Cold(warmNow), rains = falls - snows;
                    if (rains > 0f || wet > 0f)
                        LaidWet[at] = Land.Lands(wet, rains, laidSeconds, laidBuild, laidFade);
                    if (snows <= 0f && lay <= 0f)
                        continue;
                    float lies = Land.Lands(lay, snows, laidSeconds, laidBuild, Land.SnowLasts(warmNow) * laidSeconds / dt, true);       // (snow goes by the planet's clock: this step is dt of it)
                    if (lies > lay)
                    {
                        float share = (lies - lay) / Math.Max(lies, 0.001f);
                        LaidE[at] += (_air.CloudE[at] - LaidE[at]) * share;
                        LaidN[at] += (_air.CloudN[at] - LaidN[at]) * share;
                    }

                    LaidSnow[at] = lies;
                }
            };

            if (_air.Threads > 1)
                Parallel.For(0, FineH, new ParallelOptions { MaxDegreeOfParallelism = _air.Threads }, row);
            else
                for (int y = 0; y < FineH; y++)
                    row(y);
        }

        // ---- what it tells ------------------------------------------------------------------------------------------

        // The conditions, from the new model's own fields: every number of every cell.
        private void FillNew(Conditions into)
        {
            Ready();
            into.Key = _key;
            into.Seed = _seed;
            into.Clock = _clock;
            into.Radius = _radius;
            into.LowGround = _key == 0L ? Planets.Now.LowGround : _lowGround;       // (a made-up planet's is in its made-up record)
            into.Depth = _air.Depth;

            // (By a few threads at once, as today's are filled: this is wanted soon, and is the same for any number of them.)
            int threads = _air.Threads;
            _air.Threads = QuickThreads;
            _air.Tell(into.Cells);
            _air.Threads = threads;

            // (Over a deep deck on high ground the high sheet would come out over the greatest height there is for cloud: there it is as deep as there is room for.)
            Condition[] cells = into.Cells;
            for (int at = 0; at < FN; at++)
                if (cells[at].HighBase + cells[at].HighDeep > cells[at].Top)
                    cells[at].HighDeep = Math.Max(cells[at].Top - cells[at].HighBase, 0f);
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
            OldFields(into.Cells);
            _toldClock = _clock;
            Conditions.Publish(into);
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
        ///   Climb     the part of it that is wind climbing the land
        ///   Rise      broad rising less sinking (only looked at)
        ///   Warm, Heat   how warm the ground is now, all in the one: the sun's part of it is in it already, and Heat stands at the measure that adds nothing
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
                    Climb[at] = 0.8f * AirModel.Sat((air.CloudE[at] * air.RiseE[at] + air.CloudN[at] * air.RiseN[at]) / 1.5f);
                    Warm[at] = ts;
                    float dry = AirModel.Sat((cells[at].Base - Math.Max(air.Region[at], 0f)) * perDry);
                    _humid[at] = (1f - dry) * MathHelper.Clamp(Saturation(ts), 0.05f, 1f);
                    High[at] = _lowShare + Math.Max(_land.Height[at], 0f) * perSpan;
                    Wet[at] = air.AirWater[at] + (1f - air.AirWater[at]) * 0.6f * air.Soil[at];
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
            return MathHelper.Clamp(Between(_air.Damp, FineW, FineH, fx, fy) / Math.Max(AirModel.Full(HereWarmth), 0.05f), 0f, 1.2f);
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

            float windE = Here(_air.GroundE), windN = Here(_air.GroundN);
            GroundSurvey survey = Surveyed;
            Status = "New weather model: \"" + _name + "\", day " + (_clock / 86400.0).ToString("0.00", c) + ", " + _air.LowCount + " lows, cloud over " + (100.0 * cover / whole).ToString("0", c)
                + "% of the planet, raining over " + (100.0 * wetting / whole).ToString("0", c) + "%."
                + "\nUnder you (latitude " + MathHelper.ToDegrees(lat).ToString("0", c) + "): cloud " + Here(_air.Cover).ToString("0.00", c) + ", high cloud " + Here(_air.HighCover).ToString("0.00", c)
                + ", steady rain " + Here(_air.Steady).ToString("0.00", c) + ", drizzle " + Here(_air.Drizzle).ToString("0.00", c) + ", showers over " + (100f * Here(_air.Showers)).ToString("0.0", c)
                + "% of the land here; the air " + (100f * DampNew(fx, fy)).ToString("0", c) + "% full of water, the ground " + HereWarmth.ToString("0", c) + " degrees, wind on it "
                + Math.Sqrt(windE * windE + windN * windN).ToString("0", c) + " m/s; rising " + Here(_air.Rises).ToString("0.00", c) + ", unstable " + Here(_air.Breaks).ToString("0.00", c) + "."
                + "\nGround: " + (survey == null ? "as it was last read" : survey.Stage == GroundSurvey.Reading.Coarse ? "first reading" : survey.Stage == GroundSurvey.Reading.Refining ? "read once over" : "read in full")
                + (_land.Moving ? ", being taken up" : string.Empty) + ". A step is " + _air.Dt.ToString("0", c) + " s of weather and takes " + _stepMilliseconds.ToString("0.0", c) + " ms, on a thread of its own.";
        }

        // ---- the state copied out, and put back ---------------------------------------------------------------------
        //
        // The same form as today's weather has (blocks with names, see Pack): its "planet", "clock" and "survey" are the same, and
        // what lies on the ground is under the same names. A state with a block "new" in it is the new weather's. Today's has none,
        // and is read as it always was.

        private const int NewLayout = 1;

        private KeyValuePair<string, float[]>[] KeptNew()
        {
            var all = new List<KeyValuePair<string, float[]>>(_air.State())
            {
                new KeyValuePair<string, float[]>("laid.snow", LaidSnow), new KeyValuePair<string, float[]>("laid.wet", LaidWet),
                new KeyValuePair<string, float[]>("laid.east", LaidE), new KeyValuePair<string, float[]>("laid.north", LaidN),
            };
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
            var model = new WeatherMap { _new = true, _land = new AirGround(), _sky = new AirSun() };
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
                if (layout != NewLayout)
                    throw new InvalidDataException("the new weather's layout in it is number " + layout + " and this build's is number " + NewLayout);
                model._runInWhole = b.ReadInt32();
                model._ordinary = b.ReadSingle();
                model._air.Read(b);
                model._sky.Read(b);
                model._land.Read(b);
            }

            using (BinaryReader b = Open(blocks, "new.lows"))
                model._air.ReadLows(b);
            foreach (KeyValuePair<string, float[]> field in model.KeptNew())
            {
                if (!blocks.TryGetValue(field.Key, out byte[] bytes) || bytes.Length != field.Value.Length * 4)
                    throw new InvalidDataException("it has no \"" + field.Key + "\" of this build's size");
                System.Buffer.BlockCopy(bytes, 0, field.Value, 0, bytes.Length);
            }

            if (model._air.Chance == 0UL)
                throw new InvalidDataException("it was taken before the weather had begun");
            model._land.PutBack();
            for (int i = 0; i < FN; i++)
                model.Heat[i] = HeatMiddle;
            model._fresh = true;
            model.GroundKnown();
            return model;
        }

        // ---- outside the game -----------------------------------------------------------------------------------------

        // The made-up planet's sun for the checks: the owner's worlds' own, or another day (Sky.TestDay).
        private static SunPath TestPath()
        {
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

        /// <summary>For the checks: a file with a real planet's ground in it (tools\survey-list.ps1 -Save), for the new model to run on in place of the made-up planet's. Its heights go with the radius.</summary>
        public static string TestGround = "";
    }
}
