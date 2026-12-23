using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The lights in the sky that have a way and a width of their own, for the light from all round (LightLattice.cs): the planets and moons that stand in it, each as a disc as wide as it is seen from here
    /// and as bright as the sun makes it, and the flashes of lightning. A great orange planet over a bare moon lights the ground from its side, in its own colour, whichever way one
    /// looks, and a roof keeps that light off like any other.
    ///
    /// How bright: a ball lit by the sun, dull all over, gives the share of light that its phase comes to (Lambert's ball, 2/3 of its albedo when it is full). Its colour goes by what kind of
    /// planet it is, as far as the stock ones are known by name; any other is a middling grey. (That is thought out, not measured: how the game itself colours them from afar has not been read.)
    /// </summary>
    internal static class LightDiscs
    {
        public const int Most = 8;

        private static readonly KeyValuePair<string, Vector3>[] Colours =
        {
            new KeyValuePair<string, Vector3>("earth", new Vector3(0.20f, 0.25f, 0.34f)),
            new KeyValuePair<string, Vector3>("mars", new Vector3(0.40f, 0.20f, 0.09f)),
            new KeyValuePair<string, Vector3>("pertam", new Vector3(0.40f, 0.22f, 0.10f)),
            new KeyValuePair<string, Vector3>("titan", new Vector3(0.36f, 0.25f, 0.11f)),
            new KeyValuePair<string, Vector3>("alien", new Vector3(0.26f, 0.20f, 0.26f)),
            new KeyValuePair<string, Vector3>("triton", new Vector3(0.46f, 0.50f, 0.56f)),
            new KeyValuePair<string, Vector3>("europa", new Vector3(0.56f, 0.58f, 0.60f)),
            new KeyValuePair<string, Vector3>("moon", new Vector3(0.14f, 0.14f, 0.14f)),
        };

        internal static Vector3 ColourOf(string kind)
        {
            foreach (KeyValuePair<string, Vector3> one in Colours)
                if (kind != null && kind.IndexOf(one.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return one.Value;
            return new Vector3(0.22f, 0.21f, 0.20f);
        }

        /// <summary>How much of the light of a full one a ball gives, dull all over, by the angle between the sun and the one who looks, as seen from the ball: 1 full, nought new.</summary>
        internal static double Phase(double angle) => (Math.Sin(angle) + (Math.PI - angle) * Math.Cos(angle)) / Math.PI;

        /// <summary>What a ball gives as a disc of one brightness: the sun on a surface square to it, over pi, times its colour, times 2/3 of its phase.</summary>
        internal static Vector3 Shines(Vector3 sunGives, Vector3 colour, Vector3D toSun, Vector3D toBall)
        {
            double angle = Math.Acos(MathHelper.Clamp(-Vector3D.Dot(Vector3D.Normalize(toSun), Vector3D.Normalize(toBall)), -1.0, 1.0));
            return sunGives * colour * (float)(2.0 / 3.0 * Phase(angle));
        }

        internal static void Fill(LightLattice.Told told, Vector3D camera, bool bare)
        {
            int count = 0;
            told.Around = Vector3.Zero;
            PlanetFrame frame = Planets.Now;
            PlanetFacts stands = frame.Bare ?? frame.Ground;
            foreach (PlanetFacts ball in Planets.AllNow)
            {
                // (Where there is air, the planets and moons in its sky come to a surface by the night's own light of the one record (WS_NightLight in
                // SurfaceSky.hlsli, with the moon's shadow), times how open the place is: not here as well.)
                if (!bare || count >= Most - 2 || ReferenceEquals(ball, stands))
                    continue;
                Vector3D to = ball.Centre - camera;
                double far = to.Length();
                if (far <= ball.Radius * 1.05)
                    continue;
                double half = Math.Asin(ball.Radius / far);
                // (Seen through a sky by day it is fainter than that sky, and is in it already as far as it is drawn: only what stands clear of the air counts whole.)
                if (half < 0.005)
                    continue;
                Vector3 light = Shines(WeatherState.SunGives, ColourOf(ball.Kind), (Vector3D)frame.Sun, to);
                // (In the planet's shadow? A moon behind its planet gets no sun. Left out: at most an hour in a day, and the disc is then new or full by half.)
                told.Discs[count * 2] = new Vector4((Vector3)(to / far), (float)Math.Cos(half));
                told.Discs[count * 2 + 1] = new Vector4(light, 0f);
                count++;
            }

            if (bare)
                told.Around = new Vector3(0.00002f, 0.00002f, 0.000025f) * Math.Max(WeatherState.SunGives.Y, 0.1f);      // (the stars)

            told.DiscCount = count;
            if (!bare && Lightning.Active)
            {
                Lightning.Fill(camera, out Vector4 at0, out Vector4 to0, out Vector4 hue0, out Vector4 at1, out Vector4 to1, out Vector4 hue1);
                // (With the planet in the way: BoltShadow.cs.)
                BoltShadow.Behind behind0 = BoltShadow.Here(camera, ref at0, to0), behind1 = BoltShadow.Here(camera, ref at1, to1);
                float bright = 0.5f * Math.Max(WeatherState.SunGives.X, Math.Max(WeatherState.SunGives.Y, WeatherState.SunGives.Z)) * 1.3f * Resolved.Now.WxCloudBright;
                SurfaceFlashes(ref at0, ref at1);
                AddFlash(told, at0, hue0, bright, behind0.Straight, behind0.Round);
                AddFlash(told, at1, hue1, bright, behind1.Straight, behind1.Round);
            }
        }

        // Scale copies for both the surface probe and the indoor lighting. The bolt and cloud keep their own brightness.
        internal static void SurfaceFlashes(ref Vector4 first, ref Vector4 second)
        {
            float gain = Resolved.Now.LightningGround;
            first.W *= gain;
            second.W *= gain;
        }

        // Same falloff and split as PSGather. Spread the directional part across a disc with a 25 degree half angle.
        internal static void AddFlash(LightLattice.Told told, Vector4 at, Vector4 hue, float bright, float straight = 1f, float round = 1f)
        {
            if (at.W <= 0f || straight <= 0f && round <= 0f)
                return;
            const float wide = 0.906f;
            var to = new Vector3(at.X, at.Y, at.Z);
            float far = Math.Max(to.Length(), 1f);
            Vector3 light = new Vector3(hue.X, hue.Y, hue.Z) * (at.W * bright / (1f + far * far / (2500f * 2500f)));
            int index = told.DiscCount++ * 2;
            told.Discs[index] = new Vector4(to / far, wide);
            told.Discs[index + 1] = new Vector4(light * (straight * 0.75f / (2f * (1f - wide))), 0f);
            told.Around += light * (round * 0.25f);
        }
    }
}
