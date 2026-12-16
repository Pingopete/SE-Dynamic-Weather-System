namespace WeatherSurfaces
{
    /// <summary>
    /// The one switch of the new weather system: the model, the cells, the cloud, rain, lightning, sound and what is left on
    /// the ground are all the new ones or all the old ones. Asked by everybody through On, which also answers no where the new
    /// cloud or the new model has been stopped by a fault: then everything falls back to the old together, until the part is
    /// tried again.
    /// </summary>
    internal static class NewWeather
    {
        /// <summary>The owner has it switched on (or a check has).</summary>
        public static bool Wanted => Sky.TestNew > 0.5f || Sky.TestNew > -0.5f && WeatherState.NewWeather;

        // (Asked last, when everything else says it is to run: asking is what starts a stopped part again when its wait is over. See Faults.Holds.)
        public static bool On => Wanted && !Faults.Holds(Faults.NewClouds) && !Faults.Holds(Faults.NewModel);

        /// <summary>
        /// What the owner's Amount of rain (PrecipDensity) counts for under the new weather: up to 1 itself, past 1 its 0.4th power, so 10 is 2.5. The old weather's rain was faint in the air, and the slider
        /// goes to 10 for that. In the new one it rains as hard as the kind of rain it is, and ten times that made a cloudburst out of every drizzle, on the visor and on the ground, and under a steady
        /// rain nothing could be seen a hundred metres off. So one sees some four kilometres through steady rain and one through the middle of a thunderstorm's, and from outside both are as solid as they were.
        /// </summary>
        public static float Rains(float amount) => amount > 1f ? (float)System.Math.Pow(amount, 0.4) : amount;
    }
}
