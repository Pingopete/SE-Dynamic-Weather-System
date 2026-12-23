using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    // The new model (AirModel*.cs), run for the count (ClimateCheck.cs) as the plugin runs it (WeatherMap.New.cs).
    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// The new model on a planet of the count's, with its weather at its beginning. It goes by its long steps, those it takes in
        /// the game while it runs in and where the clock goes fast: many days are to be gone through. (`ordinary`: by the short ones
        /// that it takes in the game at other times, for seeing whether the two give the same weather. They nearly do: on EarthLike
        /// the short ones gave more thunder in temperate land, and all else within a few hours of a hundred.)
        /// </summary>
        internal static ICountedWeather CountedNew(CountedPlanet planet, bool ordinary)
        {
            // The ground is made, or read, as in the game: the model goes by the survey of that ground.
            WeatherMap model = CountedGround(planet);
            model._seed = planet.Seed ^ NewMark;

            var land = new AirGround();
            land.Take(planet.Ground, planet.Facts.Radius);
            var sun = new AirSun();
            model.Found(land, sun, Resolved.Fresh());
            // (Found gives it the world's sun, or the checks'. Here it is the count's, with its clock beginning at nought beside the weather's.)
            sun.Go(planet.Sun);
            sun.Weather = sun.World = 0.0;
            sun.Rate = planet.Speed;
            if (ordinary)
                model._air.Pace(false, 0f);
            model._air.Measure();
            model._air.Begin(model._seed, 0.0);
            model._clock = 0.0;
            model._fresh = false;
            model._toldClock = double.NaN;
            return new CountedAir(model);
        }

        /// <summary>The model itself under a weather that is counted, for a count of what is in it and not in what it tells (ClimateMarks.cs).</summary>
        internal static AirModel ModelOf(ICountedWeather counted) => ((CountedAir)counted)._model._air;

        private sealed class CountedAir : ICountedWeather
        {
            internal readonly WeatherMap _model;

            public CountedAir(WeatherMap model)
            {
                _model = model;
            }

            public string Name => "the new model" + (_model._air.Quick ? string.Empty : ", by its short steps,");
            public double Clock => _model._clock;
            public double StepSeconds => _model._air.Dt;
            public float Depth => _model._air.Depth;

            /// <summary>(In the game it is shown after four crossings at the most. Here six, so that what is counted is what it settles to.)</summary>
            public int RunIn => (int)Math.Ceiling(6f * _model._air.Crossing / _model._air.Dt);

            public void Step()
            {
                _model._air.Advance();
                _model.StormsTake(_model._air);
                _model._clock = _model._air.Clock;
            }

            public void Tell(Conditions into)
            {
                _model.FillNew(into);
            }

            public void Lows(List<CountedLow> into)
            {
                into.Clear();
                AirModel air = _model._air;
                for (int n = 0; n < air.LowCount; n++)
                {
                    // (Where it was born tells one from another: a low has no number.)
                    Low low = air.Lows[n];
                    into.Add(new CountedLow { Id = low.Born, At = low.At, Radius = low.Size * Math.Max(air.By.LowsSize, 0.1f) * air.R, Strength = low.Want * low.Grown * air.By.LowsStrength });
                }
            }
        }
    }
}
