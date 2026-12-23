namespace WeatherSurfaces
{
    // The owner's controls on their way into the model: from the settings' values as used (Resolved) to what the sums read (By).
    internal sealed partial class AirControls
    {
        // The lid on heaps is warm air over them. What the control does to it: how many K warmer than by itself that air lies, and how many times as high the ordinary heaps get under it. (It used to divide the lid's height by the
        // control: with no lid every heap grew to the top of the weather by itself, with nothing to break through, and so there was next to no lightning. A firmer lid gave more.)
        public float LidWarms => Lid < 1f ? 3f * (Lid - 1f) : 1.5f * (Lid - 1f);
        public float LidHigh => Lid < 1f ? 1f + 0.15f * (1f - Lid) : 1f / (1f + 0.25f * (Lid - 1f));

        // Thunderstorms: how many of the cells that could become a storm do (Storms, CellRule.StormsOf), and, less, how much the low air is worth over the air above (StormsWorth). (It was the second alone, times the control: at a half
        // there were four fifths of the storms and at 3 twice as many, for that worth has a ceiling.)
        public float Storms => CellRule.StormsOf(Instability);
        public float StormsWorth => Instability < 1f ? Instability * (2f - Instability) : 1f + AirRules.StormsMore * (Instability - 1f);

        /// <summary>
        /// Takes the controls as the owner has them now. True if any of them is another than it was: the model has to be measured
        /// again then. Nothing of it is in the weather's saved state: the controls are the owner's and not the world's, so a
        /// weather put back goes on under whatever they stand at. On the thread that steps the weather.
        /// </summary>
        public bool Take(Resolved use)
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
            return other;
        }
    }
}
