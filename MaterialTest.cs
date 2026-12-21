namespace WeatherSurfaces
{
    internal static class MaterialTest
    {
        // The index is the uniform selector in Overlay.hlsli. Compare each
        // bypass against full frames on both sides, then reverse the order.
        internal static readonly string[] Names = {
            "full", "opaque objects", "rain paths", "rain paths and room maps",
            "wet finish", "snow and dust", "terrain", "glass", "all overlays"
        };
        internal const int HoldMs = 1750;
        // Leave time after the last full hold to drain delayed GPU timings.
        internal static readonly int DurationMs = (4 * (Names.Length - 1) + 1) * HoldMs + 1250;

        internal static int At(double elapsedMs, out int phase)
        {
            phase = (int)(elapsedMs / HoldMs);
            int count = Names.Length - 1;
            if (phase < 0 || phase >= 4 * count || (phase & 1) == 0) return 0;
            return phase < 2 * count ? phase / 2 + 1 : 2 * count - phase / 2;
        }
    }
}
