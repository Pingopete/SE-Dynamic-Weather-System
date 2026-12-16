using System;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    // The conditions (Conditions.cs) of the weather, for looking at outside the game. The model tells them itself (FillNew and
    // HandConditionsNew, in WeatherMap.New.cs).
    internal sealed partial class WeatherMap
    {
        private Resolved _handedUse;                // what the conditions last given out were worked out from

        /// <summary>For looking at outside the game: the conditions of the model as it stands are worked out and given out.</summary>
        internal static void ConditionsNow()
        {
            Conditions into = Conditions.Blank();
            _now.FillNew(into);
            Conditions.Publish(into);
        }

        /// <summary>And the same so many steps of the weather later. How many seconds of its time that is.</summary>
        internal static double Later(int steps)
        {
            double was = _now._clock;
            _now.Advance(steps);
            ConditionsNow();
            return _now._clock - was;
        }

        /// <summary>
        /// For the check outside the game: is the weather itself left alone? The weather as it stands is copied out and taken up
        /// twice, as across a hot reload. Both are run on for so many steps, one as it is, and the other giving out the conditions
        /// before every step, each time as it does the first time after a reload (when it makes the great wind for itself).
        /// Says what differs between the two at the end, bit for bit; empty if nothing does. `given` is called when the copy has given out its first (with 0), and again a step later (with 1).
        /// </summary>
        internal static string Untouched(int steps, Action<int> given)
        {
            WeatherMap was = _now;
            byte[] state = was.Pack();
            WeatherMap plain = Unpack(state, out _), giving = Unpack(state, out _);
            _checkSystems = 7;      // (as the made-up planet has them: see MakeUp)
            try
            {
                plain.Advance(steps);
                _now = giving;
                for (int n = 0; n < steps; n++)
                {
                    giving._handedUse = null;
                    giving.HandConditionsNew();
                    if (n < 2)
                        given(n);
                    giving.Advance(1);
                }

                string apart = Unlike(plain.Pack(), giving.Pack());
                byte[] one = new byte[FN * 12], other = new byte[FN * 12];
                plain.Fill(one, 0);
                giving.Fill(other, 0);
                return apart.Length > 0 ? apart : Same(one, other) ? string.Empty : "the map for the drawing";
            }
            finally
            {
                _checkSystems = -1;
                _now = was;
            }
        }
    }
}
