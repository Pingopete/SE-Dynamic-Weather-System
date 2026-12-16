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
    }
}
