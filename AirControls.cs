namespace WeatherSurfaces
{
    // The owner's controls on their way into the model: from the settings' values as used (Resolved) to what the sums read (By).
    internal sealed partial class AirControls
    {
        // The lid on heaps is warm air over them. What the control does to it: how many K warmer than by itself that air lies, and how many times as high the ordinary heaps get under it. (It used to divide the lid's height by the
        // control: with no lid every heap grew to the top of the weather by itself, with nothing to break through, and so there was next to no lightning. A firmer lid gave more.)
        public float LidWarms => Lid < 1f ? 3f * (Lid - 1f) : 1.5f * (Lid - 1f);
        public float LidHigh => Lid < 1f ? 1f + 0.15f * (1f - Lid) : 1f / (1f + 0.25f * (Lid - 1f));

        // Thunderstorms: how much colder the air above is than by itself, K; and under a half, how much of the low air's worth over it is left, so that at 0 there are none.
        public float StormsColder => Instability - 1f;
        public float StormsWorth => Instability < 0.5f ? 2f * Instability : 1f;

        /// <summary>
        /// Takes the controls as the owner has them now. True if any of them is another than it was: the model has to be measured
        /// again then. `sameWeather`: the old weather or the new, whichever it is, goes on for now (WeatherMap.Turn.cs). Nothing of it is in the weather's saved state: the controls are the owner's and not the world's, so a
        /// weather put back goes on under whatever they stand at. On the thread that steps the weather.
        /// </summary>
        public bool Take(Resolved use, bool sameWeather = false)
        {
            bool other = false;
            void Set(ref float mine, float now)
            {
                other |= mine != now;
                mine = now;
            }

            Set(ref Moisture, use.ModelMoisture);
            Set(ref Rising, use.ModelRising);
            Set(ref Lid, use.ModelLid);
            Set(ref Instability, use.ModelInstability);
            Set(ref Wind, use.ModelWind);
            Set(ref Spin, use.ModelSpin);
            Set(ref LowsLikely, use.ModelLowsLikely);
            Set(ref LowsSize, use.ModelLowsSize);
            Set(ref LowsStrength, use.ModelLowsStrength);
            Set(ref High, use.ModelHigh);
            Set(ref Rain, use.ModelRain);
            Set(ref Heat, use.ModelHeat);
            Set(ref Dust, use.ModelDust);
            Set(ref Arms, use.ModelArms);
            Set(ref Breaks, use.ModelBreaks);
            if (New != use.ModelNew && !sameWeather)
            {
                New = use.ModelNew;
                other = true;
            }

            return other;
        }
    }
}
