namespace WeatherSurfaces
{
    // The settings of dust in the air: how much of what the wind lifts off loose, dry ground is drawn and lands on things, and how
    // it looks (DustAir.cs, Shaders/DustAir.hlsl). Their rows on the DUST tab come from the material table (MaterialRows.cs).
    // Each is a scale on what the weather gives: 1 as worked out for this planet, 0 none.
    internal static partial class WeatherState
    {
        /// <summary>How much of the dust the weather lifts is drawn in the air and lands on things: 1 as the weather gives it, 0 none (and nothing of it is drawn or worked out).</summary>
        public static float DustInAir = 1f;

        /// <summary>How high the haze of a dust storm stands, as a scale on what the planet's weather gives (some 400 m on the stock planet).</summary>
        public static float DustHazeHigh = 1f;

        /// <summary>How thick the sheets of dust streaming along the ground near you are, as a scale: 0 none.</summary>
        public static float DustSheets = 1f;

        /// <summary>How deep the sheets of dust along the ground are in a middling gust, metres.</summary>
        public static float DustSheetDeep = 6f;

        /// <summary>How far from you the sheets are drawn, metres. They lie on the real ground, which is known only so far round the camera.</summary>
        public static float DustSheetFar = 300f;

        /// <summary>A scale on how bright dust in the air is: 1 lit as it is.</summary>
        public static float DustBright = 1f;
    }
}
