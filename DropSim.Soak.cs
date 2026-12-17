using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Glass that has been out in the rain already when it is first worked out.
    /// </summary>
    internal static unsafe partial class DropSim
    {
        /// <summary>The height a map gives the largest drop there can be, 0 to 1, for a surface that thins the drops it is given (WS_Rain).</summary>
        public static float TallestDrop(float spread) => Math.Min(1f, (0.003f + 0.003f * MathHelper.Clamp(spread, 0f, 2f)) / FullRadius);

        private const float SoakedFull = 9000f;

        public static float Soaking(float soaked, float seconds, float level, float amount)
        {
            soaked += seconds * Falling(level) * MathHelper.Clamp(amount, 0f, 20f);
            float dries = Dries(level) + Boils;
            return Math.Min(soaked, SoakedFull) * (float)Math.Exp(-seconds * dries / 0.0006f);
        }

        public static float SoakedBy(float wet) => SoakedFull * MathHelper.Clamp(wet * 2f, 0f, 1f);

        private static void Soak(Plane plane, float soaked, float drawn)
        {
        }
    }
}
