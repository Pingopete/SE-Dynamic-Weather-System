namespace WeatherSurfaces
{
    // The owner's controls on their way into the model: from the settings' values as used (Resolved) to what the sums read (By).
    internal sealed partial class AirControls
    {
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
