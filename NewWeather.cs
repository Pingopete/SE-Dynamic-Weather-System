namespace WeatherSurfaces
{
    /// <summary>
    /// The one switch of the new weather system, until the old one is taken out: the model, the cells, the cloud, rain, lightning,
    /// sound and what is left on the ground are all the new ones or all the old ones. The old weather is no net to fall into any
    /// more: a part of the new one that stops on an error stands still or draws nothing, says so in the menu, and is tried again
    /// (the model by WeatherMap.Watch, the cloud by Sky.CloudsRun).
    /// </summary>
    internal static class NewWeather
    {
        /// <summary>The owner has it switched on (or a check has).</summary>
        public static bool Wanted => Sky.TestNew > 0.5f || Sky.TestNew > -0.5f && WeatherState.NewWeather;

        public static bool On => Wanted;
    }
}
