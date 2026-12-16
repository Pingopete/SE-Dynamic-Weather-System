using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Dust in the air: what the wind lifts off loose, dry ground. How much there is at each place is the weather model's to say
    /// (Condition.Dust: the survey's loose ground, less where it is wet, frozen or under snow, by the cube of the wind near the
    /// ground over what it takes to lift it, which is less in thin air: PlanetFacts.DustAir). This is what follows from that:
    /// the haze of a dust storm and the sheets streaming along the ground, drawn by the sky (Shaders/DustAir.hlsl, in the rain's
    /// own picture); and the dust that comes onto things where the camera is (Scene.WeatherHere), to build up on them, blow off
    /// them again in the wind and be washed off by rain. What lies on the ground is the ground record's (GroundRecord).
    ///
    /// With the setting "Dust in the air" at 0, or no dust anywhere in the weather, nothing of it is drawn or worked out, and the
    /// sky is as it was without it.
    /// </summary>
    internal static class DustAir
    {
        /// <summary>How high the haze stands on the stock planet, metres (thinned to a third): a dust storm's air is churned up to a few hundred metres; its wall may go higher.</summary>
        public const float HazeHighStock = 400f;

        /// <summary>Less dust than this anywhere is none: nothing is drawn.</summary>
        private const float Least = 0.002f;

        /// <summary>How much dust there is in the air where the camera is, 0 to 1, as drawn (the setting on it), less the higher the camera is over the ground. Any thread.</summary>
        public static float Here => _here;
        private static volatile float _here;

        /// <summary>The most dust in the air anywhere on the planet, 0 to 1, as the weather has it now (before the setting). Any thread.</summary>
        public static float Most => _most;
        private static volatile float _most;

        // The two steps of the weather the most was found in, and their clocks (the objects are used again for later steps).
        private static readonly object Gate = new object();
        private static Conditions _seenOld, _seenNew;
        private static double _seenOldClock = double.NaN, _seenNewClock = double.NaN;
        private static float _mostOld, _mostNew;

        /// <summary>Game thread, once an update: how much dust is in the air at the camera (`camera` in the world, `overGround` metres).</summary>
        internal static void Update(Vector3D camera, float overGround, float seconds)
        {
            float now = 0f;
            try
            {
                PlanetFacts planet = Planets.Now.Sky;
                Resolved use = Resolved.Now;
                if (planet != null && Planets.AirHere && use.DustInAir > 0f && !WeatherState.IndoorsHere && NewWeather.On)       // (the dust in the air is the new weather's)
                {
                    using (ConditionsView view = Conditions.Take())
                    {
                        Look(view);
                        if (view.Weather && _most > Least)
                        {
                            Vector3D off = camera - planet.Centre;
                            float dust = view.At((Vector3)off).Dust;
                            float high = HazeHigh(use) * Tall(dust);
                            now = MathHelper.Clamp(dust * use.DustInAir * (float)Math.Exp(-1.1f * Math.Max(overGround, 0f) / high), 0f, 1f);
                        }
                    }
                }
            }
            catch
            {
                now = 0f;
            }

            if (float.IsNaN(now))
                now = 0f;
            _here += (now - _here) * Math.Min(1f, Math.Max(seconds, 0f) * 2f);
        }

        /// <summary>How high the haze stands on this planet, metres: the stock planet's, by the depth of its weather and the setting.</summary>
        /// <summary>How much higher than HazeHigh dust so thick (0 to 1) stands: a thin haze lies low, a storm stands as a wall a kilometre or two high. The same as DustTall in DustAir.hlsl.</summary>
        internal static float Tall(float dust) => 0.5f + 1.5f * MathHelper.Clamp(dust, 0f, 1f);

        internal static float HazeHigh(Resolved use) => HazeHighStock * Math.Max(use.Planet.AirDepth, 0.05f) * Math.Max(use.DustHazeHigh, 0.05f);

        /// <summary>
        /// Render thread: the sky's two constants for dust. Both all 0 when nothing is to be drawn (the setting at 0, or no dust in
        /// the weather anywhere), which keeps the sky's shader from working any of it out.
        /// </summary>
        internal static void Pack(Resolved use, ref Vector4 dusty, ref Vector4 dusty2, ref Vector4 dusty3)
        {
            dusty = Vector4.Zero;
            dusty2 = Vector4.Zero;
            dusty3 = Vector4.Zero;
            if (use.DustInAir <= 0f || !NewWeather.On)
                return;
            float low;
            try
            {
                using (ConditionsView view = Conditions.Take())
                {
                    Look(view);
                    low = view.LowGround;
                }
            }
            catch
            {
                return;
            }

            if (!(_most > Least) || !(low > 0f))
                return;
            Vector3 colour = Materials.Dust.AirColour * Math.Max(use.DustBright, 0f);
            dusty = new Vector4(use.DustInAir, Math.Max(use.DustSheetDeep, 0.5f), HazeHigh(use), MathHelper.Clamp(use.DustSheetFar, 20f, 570f));
            dusty2 = new Vector4(colour, Sky.TestDust > 1.5f ? -2f : Sky.TestDust > 0.5f ? -1f : Math.Max(use.DustSheets, 0f));
            dusty3 = new Vector4(low, 0f, 0f, 0f);
        }

        // The most dust in either step of a view, found once for each step.
        private static void Look(ConditionsView view)
        {
            if (!view.Weather)
            {
                _most = 0f;
                return;
            }

            lock (Gate)
            {
                if (!ReferenceEquals(view.Old, _seenOld) || view.Old.Clock != _seenOldClock)
                {
                    _mostOld = MostIn(view.Old);
                    _seenOld = view.Old;
                    _seenOldClock = view.Old.Clock;
                }

                if (!ReferenceEquals(view.New, _seenNew) || view.New.Clock != _seenNewClock)
                {
                    _mostNew = MostIn(view.New);
                    _seenNew = view.New;
                    _seenNewClock = view.New.Clock;
                }

                _most = Math.Max(_mostOld, _mostNew);
            }
        }

        private static float MostIn(Conditions step)
        {
            Condition[] cells = step.Cells;
            if (cells == null)
                return 0f;
            float most = 0f;
            for (int i = 0; i < cells.Length; i++)
                if (cells[i].Dust > most)
                    most = cells[i].Dust;
            return float.IsNaN(most) ? 0f : Math.Min(most, 1f);
        }

        /// <summary>
        /// What dust comes onto things where the camera is (Scene.WeatherHere), given what is set by hand for it (`hand`, which is
        /// there only while dust is the material picked): the more of the two. It comes with the wind, falling half a metre a second,
        /// and a cover of it is blown off again in the time the wind near the ground takes (as on the ground: GroundRecord.BlownOff).
        /// </summary>
        internal static Coming OnThings(Coming hand)
        {
            float here = _here;
            if (!(here > hand.Strength))
                return hand;
            hand.Strength = here;
            if (WeatherState.FadeAuto)
                hand.Fade = BlownOff(WeatherState.WindSpeedSteady);
            return hand;
        }

        /// <summary>The player's seconds for a cover of dust to go when no more comes: two hours in still air, and by the cube of the wind, a few minutes in a gale.</summary>
        internal static float BlownOff(float wind)
        {
            float w = Math.Max(wind, 0f) / 5f;
            return 7200f / (1f + w * w * w);
        }

        /// <summary>For the status page.</summary>
        internal static string Says()
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            Resolved use = Resolved.Now;
            if (use.DustInAir <= 0f)
                return "Dust in the air: off.";
            return "Dust in the air: " + _here.ToString("0.00", c) + " here; the most anywhere on the planet " + _most.ToString("0.00", c)
                + (_most > Least ? "" : " (none to be drawn)") + "; the haze stands " + HazeHigh(use).ToString("0", c) + " m.";
        }

        /// <summary>On unload: nothing is held but numbers, and the steps of the weather are let go.</summary>
        internal static void Reset()
        {
            lock (Gate)
            {
                _seenOld = _seenNew = null;
                _seenOldClock = _seenNewClock = double.NaN;
                _mostOld = _mostNew = 0f;
            }

            _most = 0f;
            _here = 0f;
        }
    }
}
