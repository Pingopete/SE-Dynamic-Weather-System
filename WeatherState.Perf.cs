namespace WeatherSurfaces
{
    // The rows of the PERFORMANCE page (PerfPage.cs): which step each stands at. 0 is the picture and the cost of 22 December 2026,
    // and each step up gives up more. The work reads them through PerfPage.At or PerfPage.Value, never from here: a row whose
    // control is not there yet counts as 0, and a test can hold one down without touching what is set.
    internal static partial class WeatherState
    {
        /// <summary>How often far rain and what else falls in the air is worked out.</summary>
        public static int PerfRain;

        /// <summary>How finely the picture of it is drawn.</summary>
        public static int PerfRainFine;

        /// <summary>How finely the lines through it are stepped.</summary>
        public static int PerfRainDeep;

        /// <summary>How often haze and light shafts are worked out.</summary>
        public static int PerfAir;

        /// <summary>How many places across the picture they are worked out for.</summary>
        public static int PerfAirAcross;

        /// <summary>And in how many sheets one behind the other.</summary>
        public static int PerfAirDeep;

        /// <summary>How often the sky's light for the world is.</summary>
        public static int PerfSkyLight;

        /// <summary>How often the cloud is drawn.</summary>
        public static int PerfCloudRefresh;

        /// <summary>How coarsely the nearer cloud may be drawn.</summary>
        public static int PerfCloudCoarse;

        /// <summary>How often bounce light is brought up to date.</summary>
        public static int PerfBounce;

        /// <summary>How many pixels work out bounce and sky light for themselves.</summary>
        public static int PerfLightPixels;

        /// <summary>How many pixels of blocks work out wetness and rain shelter for themselves.</summary>
        public static int PerfWetPixels;

        /// <summary>How far off wetness is detailed.</summary>
        public static int PerfWetFar;

        /// <summary>How many grids have light and shelter of their own.</summary>
        public static int PerfGrids;

        /// <summary>How much less of the card the game may fill with its textures: 0 is the game's own value, untouched (GameTextures.cs). Not one of the rows above: the slider over them leaves it alone.</summary>
        public static int GameTextureMemory;

        /// <summary>How large the maps are that the drops on windows and visor are drawn into. (Not one of those the slider over the page moves.)</summary>
        public static int PerfDropMaps;

        /// <summary>The same for the two sets of windows' maps further out.</summary>
        public static int PerfDropFar;

        /// <summary>How many sets of those maps there are.</summary>
        public static int PerfDropSets;

        /// <summary>From how far off the drops on windows fade out.</summary>
        public static int PerfDropFade;

        /// <summary>Where "Quality against speed" stands: 0 is the top, where the rows are the owner's own.</summary>
        public static int PerfQuality;

        /// <summary>The owner's own steps while that slider is away from the top, for when it comes back (PerfPage.SetLevel).</summary>
        public static string PerfOwn = "";
    }
}
