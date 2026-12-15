using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>A pressure system as the count sees it.</summary>
    internal struct CountedLow
    {
        public object Id;           // the same for the same one from step to step
        public Vector3 At;          // the way to its middle from the planet's
        public float Radius;        // metres from its middle to its strongest wind
        public float Strength;      // m/s: its strongest wind just now, over nought for a low and under it for a high
    }

    /// <summary>
    /// A weather model as the count runs it (ClimateCheck.cs, tools\climate-check.ps1): outside the game, a step at a time, as
    /// fast as it goes. Whatever is counted is read from the conditions it tells, so any model that fills those can be put in
    /// here: today's is below, and the new one brings its own (see ClimateCheck.Begin, which asks for it by name).
    /// </summary>
    internal interface ICountedWeather
    {
        string Name { get; }

        /// <summary>The weather's own clock, seconds of the planet's time, and how many of them a step is.</summary>
        double Clock { get; }
        double StepSeconds { get; }

        /// <summary>How deep its weather is, metres: what it tells as Conditions.Depth.</summary>
        float Depth { get; }

        /// <summary>How many steps it is run on before its weather is taken for settled.</summary>
        int RunIn { get; }

        /// <summary>One step on, with the sun where it stands at that step.</summary>
        void Step();

        /// <summary>The conditions as they are after the last step: every number of every cell, and Key, Seed, Clock, Radius, LowGround and Depth. They are not given out.</summary>
        void Tell(Conditions into);

        /// <summary>The pressure systems there are now.</summary>
        void Lows(List<CountedLow> into);
    }

    /// <summary>The planet that the weather is counted on: what the model is told of it, whoever made it up.</summary>
    internal sealed class CountedPlanet
    {
        public string Says = "?";           // what it is, in words,
        public string Called = "?";         // and in as few as will do, for the head of a picture
        public PlanetFacts Facts;
        public SunPath Sun;
        public float LowGround;             // metres from its middle to its low ground
        public double Speed = 1.0;          // seconds of the weather's clock to one of the world's (the time speed setting)
        public ulong Seed;                  // what its chance is begun from
        public string Surface = "mixed";    // what the made-up ground is like: "mixed", "desert" or "ice"
        public GroundSurvey Ground;         // the ground: a real planet's, read from a file, or the made-up one
        public bool Real;                   // it is a real planet's
    }

    // Today's model, run for the count.
    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// Today's model on a planet of the count's, with its weather at its beginning, as the game begins it: a clear sky, and
        /// the pressure systems as many as the setting says. (The game then runs it on by RunIn steps before it is shown, and
        /// so does the count.)
        /// </summary>
        internal static ICountedWeather Counted(CountedPlanet planet)
        {
            _generation++;
            _planet = null;
            var model = new WeatherMap();
            if (!planet.Real)
            {
                // (The made-up planet of the checks, at the size that Sky.TestRadius and TestMountains say. Its relief and the lie of its
                // wet and dry country are the same at every size.)
                model.MakeUp();
                if (planet.Surface != "mixed")
                    model.Resurface(planet);
            }
            else
            {
                model.CountedGround(planet);
            }

            // (MakeUp keeps seven systems whatever the setting says, for pictures that are always the same. Here it is the setting that is to be counted.)
            _checkSystems = -1;
            model.Seed(planet.Seed);
            planet.Ground = GroundSurvey.Now;
            Planets.GivenOut(planet.Facts, planet.Sun, planet.LowGround);
            Resolved.Fresh();
            _now = model;
            return new CountedToday(model, planet);
        }

        // The made-up planet with one kind of ground all over: sand, or ice. The wetness and the shift of the warmth are those the model gives such ground (Named).
        private void Resurface(CountedPlanet planet)
        {
            Named(planet.Surface == "ice" ? "Ice" : "Sand", out float wet, out float shift);
            for (int at = 0; at < FN; at++)
            {
                Wet[at] = wet;
                Warm[at] += shift;
                _humid[at] = Saturation(Warm[at]) * (0.35f + 0.5f * wet);
            }

            // (The survey tells ice and snow by how cold the ground is, and an ice planet's is cold everywhere. Only the survey is told so: today's model
            // knows no other cold than its own, from the latitude and the height.)
            float[] told = Warm;
            if (planet.Surface == "ice")
                told = Array.ConvertAll(Warm, warm => Math.Min(warm - 30f, -5f));
            GroundSurvey.MakeUp(planet.Facts, Wet, High, told);
        }

        // A real planet's ground from a survey that was saved (GroundSurvey.Open): what the model would have read of it in the game, spot by spot (Spot and ReadDetail).
        private void CountedGround(CountedPlanet planet)
        {
            GroundSurvey ground = planet.Ground;
            _key = planet.Facts.Key;
            _name = ground.Name;
            _radius = planet.Facts.Radius;
            _span = planet.Facts.Span;
            _lowGround = planet.LowGround;
            _lowShare = (planet.LowGround - planet.Facts.MinRadius) / _span;
            Setup();
            for (int y = 0; y < FineH; y++)
            {
                for (int x = 0; x < FineW; x++)
                {
                    int at = x + y * FineW;
                    Named(ground.Surfaces[ground.What[at]].Name, out float wet, out float shift);
                    float height = MathHelper.Clamp((ground.Height[at] + planet.LowGround - planet.Facts.MinRadius) / _span, 0f, 1f);
                    High[at] = height;
                    Wet[at] = wet;
                    Warm[at] = -15f + 45f * FineCos[y] - 28f * height + shift;
                }
            }

            var spare = new float[FN];
            Smooth(Wet, FineW, FineH, 0.5f, spare);
            Smooth(Warm, FineW, FineH, 0.5f, spare);
            for (int at = 0; at < FN; at++)
            {
                _humid[at] = Saturation(Warm[at]) * (0.35f + 0.5f * Wet[at]);
                _cloud[at] = 0f;
            }

            _started = true;
            _runIn = 0;
            _first = N;
            _detail = FN;
        }

        private sealed class CountedToday : ICountedWeather
        {
            private readonly WeatherMap _model;
            private readonly SunClock _clock;

            public CountedToday(WeatherMap model, CountedPlanet planet)
            {
                _model = model;
                _clock = model._sunClock = new SunClock(planet.Sun, 0.0, 0.0, planet.Speed);
            }

            public string Name => "today's model";
            public double Clock => _model._clock;
            public double StepSeconds => WeatherMap.StepSeconds;
            public float Depth => Resolved.Now.SkyDepth;
            public int RunIn => WeatherMap.RunIn;

            public void Step()
            {
                // (In the game the sun goes round while the model steps. Here it is put where it stands at the step about to be taken.)
                lock (Sync)
                    _sun = (Vector3)_clock.At(_model._clock + WeatherMap.StepSeconds);
                _model.Step();
            }

            public void Tell(Conditions into)
            {
                _model.FillToday(into, Resolved.Now);
            }

            public void Lows(List<CountedLow> into)
            {
                into.Clear();
                foreach (Swirl swirl in _model.Swirls)
                {
                    // (Its wind is strongest at about half of what is called its radius: see FindWind.)
                    float grown = (float)Math.Sin(Math.PI * swirl.Age / swirl.Life);
                    into.Add(new CountedLow { Id = swirl, At = swirl.At, Radius = 0.55f * swirl.Radius, Strength = swirl.Strength * grown });
                }
            }
        }
    }
}
