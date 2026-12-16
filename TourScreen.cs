using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// A picture's light as the player sees it. The clouds are drawn into the game's picture while that is still plain light, in which a white surface square on to the sun reads 16; the game then
    /// sets its exposure by what is in view and brings the light down to what a screen can show. An offline picture was that light cut off at the top and written out as it is: a place under thick cloud
    /// came out black in it which the game shows as a middling grey, since its eye gets used to the dark. What is done here is what the game does, step by step (its shaders EyeAdaptation, UpdateHistogram and
    /// Tonemapping, with the settings of its Environment.sbc), for an eye that has had time to get used to the view. Left out is the glow round bright things, a fiftieth of them.
    /// </summary>
    internal static unsafe class TourScreen
    {
        private const int Bins = 64;
        private const float LeastLog = -6f, MostLog = 6f, From = 0.25f, Upto = 0.98f, LeastMean = 1f / 32f, MostMean = 32f, SkyCounts = 0.25f, White = 11.2f, Vibrance = 0.2f;

        private static float Curve(float x) => (x * (0.15f * x + 0.05f) + 0.004f) / (x * (0.15f * x + 0.5f) + 0.06f) - 0.02f / 0.3f;

        private static float Grey(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;

        private static float Encoded(float v) => v <= 0.0031308f ? v * 12.92f : (float)Math.Pow(v, 1.0 / 2.4) * 1.055f - 0.055f;

        /// <summary>
        /// From four floats a pixel to four bytes. `gives`: what a white surface square on to the sun reads in the picture; `depths`: for each pixel nought where the game has drawn nothing solid (the sky counts a quarter
        /// for the exposure). Gives the mean light the exposure went by, in the game's own measure: from 0.5 up every view comes out equally bright, under that darker and darker.
        /// </summary>
        public static float Show(byte* from, int pitch, int wide, int tall, float gives, float[] depths, byte* to)
        {
            float game = 16f / gives;
            var counts = new double[Bins];
            double all = 0.0;
            for (int y = 0; y < tall; y++)
            {
                float* line = (float*)(from + y * pitch);
                for (int x = 0; x < wide; x++)
                {
                    float u = Math.Abs((float)x / wide - 0.5f), v = Math.Abs((float)y / tall - 0.5f), middle = 1f - u * u - v * v;
                    float light = Math.Max(Grey(line[x * 4], line[x * 4 + 1], line[x * 4 + 2]) * game, 1e-6f);
                    int bin = (int)(MathHelper.Clamp(((float)Math.Log(light, 2.0) - LeastLog) / (MostLog - LeastLog), 0f, 1f) * (Bins - 1));
                    int weight = (int)((int)(middle * middle * 100f) * (depths != null && depths.Length > x + y * wide && depths[x + y * wide] > 0f ? 1f : SkyCounts));
                    counts[bin] += weight;
                    all += weight;
                }
            }

            // (The mean of what is between the darkest quarter and the brightest fiftieth.)
            double sum = 0.0, shares = 0.0, gone = 0.0;
            for (int n = 0; n < Bins; n++)
            {
                double share = counts[n] / Math.Max(all, 1.0), inside = Math.Max(Math.Min(gone + share, Upto) - Math.Max(gone, From), 0.0);
                sum += inside * Math.Pow(2.0, LeastLog + (MostLog - LeastLog) * n / (Bins - 1.0));
                shares += inside;
                gone += share;
            }

            float mean = MathHelper.Clamp((float)(sum / Math.Max(shares, 1e-4)), LeastMean, MostMean);
            float dim = 1.03f - 2f / (2f + (float)Math.Log10(mean + 1f)), key = MathHelper.Lerp(dim, 1f, MathHelper.Clamp(mean * 2f, 0f, 1f)), by = game * key / mean, top = 1f / Curve(White);
            for (int y = 0; y < tall; y++)
            {
                float* line = (float*)(from + y * pitch);
                byte* into = to + y * wide * 4;
                for (int x = 0; x < wide; x++, line += 4, into += 4)
                {
                    float r = Curve(Math.Max(line[0], 0f) * by) * top, g = Curve(Math.Max(line[1], 0f) * by) * top, b = Curve(Math.Max(line[2], 0f) * by) * top;
                    float grey = Grey(r, g, b), vivid = 1f + Vibrance * (1f - (Math.Max(Math.Max(r, g), b) - Math.Min(Math.Min(r, g), b)));
                    into[0] = Byte(grey + (r - grey) * vivid);
                    into[1] = Byte(grey + (g - grey) * vivid);
                    into[2] = Byte(grey + (b - grey) * vivid);
                    into[3] = 255;
                }
            }

            return mean;
        }

        private static byte Byte(float v) => (byte)(Encoded(MathHelper.Clamp(v, 0f, 1f)) * 255f + 0.5f);
    }
}
