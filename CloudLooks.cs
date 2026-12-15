using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the edges of cloud look like: five looks, each made of two sizes of noise and how hard, how fast, how drawn out
    /// and how thick it is. Which look a place has comes from the weather there (LooksAt in CloudShape.hlsl): an even sheet,
    /// a heap, the side of a tower, ice, or scraps of a cloud that is dying. Between two looks their amounts are blended, never their sizes.
    ///
    /// The numbers are for the stock planet. The first edge, and how hard, go with the root of the weather's depth; the second edge with the root too, but no larger than here.
    /// </summary>
    internal static class CloudLooks
    {
        public const int Looks = 5, Numbers = 12;
        public static readonly string[] Names = { "Even sheet", "Heaps", "Towers", "Ice", "Scraps" };
        public static readonly string[] Keys = { "Sheet", "Heap", "Tower", "Ice", "Scrap" };
        public static readonly string[] NumberKeys = { "OneSize", "OneStrength", "OneReach", "OneKind", "TwoSize", "TwoStrength", "TwoReach", "TwoKind", "Soft", "Rise", "Stretch", "Thick" };
        public static readonly float[] Least = { 100f, 0f, 0f, 0f, 30f, 0f, 0f, 0f, 2f, -5f, 1f, 0.05f }, Most = { 8000f, 4f, 3f, 3f, 2000f, 4f, 3f, 3f, 600f, 15f, 8f, 1f };

        // size (metres to a block of noise: its lumps are a fifth of that), strength, reach (in lumps), kind (0 rounded heads, 1 broad lobes, 2 soft swells, 3 streaks); the same for the second; metres from nothing to solid; m/s the noise goes up; drawn out along the wind so many times; opacity
        public static readonly float[][] Built =
        {
            new[] { 2600f, 1.1f, 0.35f, 2f, 700f, 1.0f, 0.30f, 2f, 90f, 0f, 1f, 1f },
            new[] { 1000f, 1.5f, 0.75f, 0f, 260f, 1.4f, 0.8f, 0f, 22f, 1.5f, 1f, 1f },
            new[] { 1900f, 1.6f, 0.9f, 1f, 520f, 1.5f, 0.9f, 0f, 16f, 4f, 1f, 1f },
            new[] { 2400f, 1.2f, 0.7f, 3f, 600f, 1.0f, 0.6f, 3f, 220f, 0f, 4f, 0.35f },
            new[] { 700f, 1.8f, 1.5f, 0f, 240f, 1.6f, 1.2f, 3f, 70f, -0.5f, 1f, 0.6f },
        };

        /// <summary>The numbers in use (the settings table reads and writes these: wxLook...).</summary>
        public static readonly float[][] Now = Copy(Built);

        private static float[][] Copy(float[][] of)
        {
            var copy = new float[of.Length][];
            for (int n = 0; n < of.Length; n++)
                copy[n] = (float[])of[n].Clone();
            return copy;
        }

        // The mean of each kind of noise, over its whole block: an edge moves the surface by as much as the noise is off this, so that edges neither add cloud nor take any away.
        private static readonly float[] Mean = { 0.375f, 0.384f, 0.358f, 0.413f };

        private static float Outward(Vector4 edge)
        {
            return Math.Min(Mean[MathHelper.Clamp((int)(edge.W + 0.5f), 0, 3)] * edge.Y, 1f) * edge.Z * 0.2f * edge.X;
        }

        /// <summary>The fifteen numbers the shaders want, from `at` on; gives how far an edge can stand out of the bare shape at the most, metres.</summary>
        public static float Put(Vector4[] into, int at, float depth)
        {
            float root = (float)Math.Sqrt(depth / CellRule.StockDepth), fine = Math.Min(root, 1f), most = 0f;
            for (int k = 0; k < Looks; k++)
            {
                float[] v = Now[k];
                into[at + k] = new Vector4(v[0] * root, v[1], v[2], v[3]);
                into[at + Looks + k] = new Vector4(v[4] * fine, v[5], v[6], v[7]);
                into[at + 2 * Looks + k] = new Vector4(Math.Max(v[8] * root, 1f), v[9], Math.Max(v[10], 1f), v[11]);
                if (k != 3)     // (ice is bitten inside its own sheet and never stands out of it)
                    most = Math.Max(most, Outward(into[at + k]) + Outward(into[at + Looks + k]));
            }

            return most;
        }
    }
}
