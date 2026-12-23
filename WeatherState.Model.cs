namespace WeatherSurfaces
{
    // The controls of the new weather, as the owner has them set (menu: GLOBAL, under "New weather system"). Each multiplies one
    // thing the weather does by itself: 1 is what is real on the planet one is at, 0 is none of it, and more is more than is
    // real. They reach the model through Resolved and AirControls (AirControls.cs). What each of them does to the weather of the
    // stock planet has been measured, at 0 and at 2, and is checked by tools\controls-check.ps1.
    internal static partial class WeatherState
    {
        public static float ModelMoisture = 1f;         // how much water the air holds: cloud, rain and fog
        public static float ModelRising = 1f;           // how readily air goes up over warm ground: heaps of cloud, showers
        public static float ModelLid = 1f;              // how firmly the warm air over them holds the heaps down until the day is at its warmest
        public static float ModelInstability = 1f;      // how readily a heap grows on into a shower or a thunderstorm
        public static float ModelWind = 1f;             // the wind, at every height
        public static float ModelSpin = 1f;             // how fast the planet goes round, as the wind feels it
        public static float ModelLowsLikely = 1f;       // how many lows are born
        public static float ModelLowsSize = 1f;         // how wide they are
        public static float ModelLowsStrength = 1f;     // and how hard it blows in them
        public static float ModelHigh = 1f;             // the high sheets of ice cloud
        public static float ModelRain = 1f;             // how hard it rains and snows
        public static float ModelHeat = 1f;             // how much the sun warms the planet
        public static float ModelDust = 1f;             // how much dust the wind lifts
        public static bool ModelNew;                    // the new weather, or the one from before it
        // Of the new weather alone:
        public static float ModelArms = 1f;             // how far the cloud of a low is wound into arms with gaps between (AirModel.Arms.cs)
        public static float ModelBreaks = 1f;           // how far the cloud of a full sky is a thin floor with towers on it, and not one slab as high as the lid
    }
}
