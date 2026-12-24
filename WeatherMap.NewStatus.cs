using System;
using VRageMath;

namespace WeatherSurfaces
{
    // What the new weather tells the menu of itself, besides what the conditions say of each place: where its lows are and how
    // strong, and what a step of it takes. (WeatherNow.cs makes the menu's lines of it.)
    internal sealed partial class WeatherMap
    {
        /// <summary>A low as it was when the map was last handed over.</summary>
        internal struct LowSeen
        {
            public Vector3 At;          // out from the planet's middle
            public float Reach;         // metres along the ground from its middle to its strongest wind
            public float Wind;          // how hard it blows there, m/s
            public bool Grows;          // it is as strong as it has ever been
        }

        /// <summary>The new weather at work, as the thread that steps it last saw it. Made whole and never changed afterwards.</summary>
        internal sealed class AtWork
        {
            public long Key;            // the planet
            public float Radius;        // metres, of its low ground
            public float Crossing;      // seconds of the weather's time that air takes to go one radius: the weather comes round to a change over a few of them
            public float Step;          // seconds of the weather's time that a step is
            public float Takes;         // milliseconds that it takes
            public float Pace;          // how fast the clock that is shown has been told to run: the time speed, or less if the steps do not come as fast
            public LowSeen[] Lows;
        }

        private static volatile AtWork _atWork;

        /// <summary>What the new weather of this planet was last seen doing; null if it has told nothing yet. Any thread.</summary>
        internal static AtWork Working(long key)
        {
            AtWork work = _atWork;
            return work != null && work.Key == key ? work : null;
        }

        // On the stepping thread, with the line for the menu.
        private AtWork Seen()
        {
            var lows = new LowSeen[_air.LowCount];
            for (int n = 0; n < lows.Length; n++)
            {
                Low low = _air.Lows[n];
                float strong = low.Want * AirModel.Ease(0f, 1f, low.Grown);
                lows[n] = new LowSeen
                {
                    At = low.At, Reach = low.Size * Math.Max(_air.By.LowsSize, 0.1f) * _air.R, Wind = strong * _air.By.LowsStrength * _air.By.Wind, Grows = strong >= 0.995f * low.Best,
                };
            }

            return new AtWork { Key = _key, Radius = _air.R, Crossing = _air.Crossing, Step = _air.Dt, Takes = (float)_stepMilliseconds, Pace = (float)_paceTold, Lows = lows };
        }
    }
}
