using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The strongest planet or moon over the horizon as a light, worked out once a frame where the record of light is told of the frame (Sky.NightSet). The one
    /// place that says where it stands: the shadows it throws (MoonShadow.cs) go by this, and the shaders have the same numbers in the record's constants (recMoonAt, recMoonLit).
    /// </summary>
    internal static class MoonLight
    {
        /// <summary>The way to it from the camera, length 1, along the axes of the world.</summary>
        public static Vector3 Direction = Vector3.Up;

        /// <summary>Half its width in the sky, radians.</summary>
        public static float HalfWidth = 0.02f;

        /// <summary>Its light on a surface square to it, after the air on the way down here: the sun's, past the air, is 1.</summary>
        public static Vector3 Colour = Vector3.Zero;

        /// <summary>How far it is the main light now, 0 to 1: 0 by day and in bright dusk, and with none over the horizon.</summary>
        public static float Share = 0f;
    }

    /// <summary>
    /// The light of the night: the stars, faint and a little blue, which never goes out; and the planets and moons in the sky, each from where it stands, as strong as it
    /// is wide and its ground bright and its lit side turned this way, in its own colour.
    ///
    /// True moonlight is four hundred thousand times weaker than the sun's, and neither the game's eye nor a screen reaches down there. So how strong it is at night is a
    /// look, chosen: it goes with the root of what it would be, so that a small moon and a thin one still give some, and is as it would be by day, where
    /// only a planet that fills a good part of the sky can be seen to light anything.
    ///
    /// All of it goes the way the rest of the light goes: into the record's answers (RecAmbient, RecUnder: cloud, haze, rain, snow) and, on the game's own ground and ships,
    /// through the small picture of the sky's light (its eighth row) to WS_NightLight in the game's lighting.
    /// </summary>
    internal static unsafe partial class Sky
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NightNow { public Vector4 Star, At0, At1, At2, Lit0, Lit1, Lit2; }

        // What level ground gets from the stars, and from a planet that sends a hundredth of the sun's light: as shares of what a sheet square to the sun gets.
        internal const float StarLevel = 0.0012f, MoonLevel = 0.015f;

        /// <summary>For the pictures: a ball in the sky, so many degrees from its middle to its edge (0: none), so high and so far round from where the picture looks, and whether it is orange or grey.</summary>
        internal static float TestBall = 0f, TestBallUp = 35f, TestBallSide = 10f, TestBallOrange = 1f;

        private static Vector4 _testBall;

        /// <summary>Of what the record's constants hold, the night's part; and MoonLight, for whoever else needs it.</summary>
        private static NightNow NightSet(Resolved use, ref Constants data, RecCopy copy, float inAir)
        {
            var now = new NightNow();
            float star = StarLevel * use.StarBright * MathHelper.Lerp(0.35f, 1f, inAir), blue = use.StarBlue;
            var starHue = new Vector3(1f - 0.45f * blue, 1f - 0.1f * blue, 1f + 0.9f * blue);
            starHue /= Vector3.Dot(starHue, new Vector3(0.2126f, 0.7152f, 0.0722f));
            MoonLight.Share = 0f;
            MoonLight.Colour = Vector3.Zero;
            PlanetFrame frame = Planets.Now;
            float strongest = 0f, main = 0f;
            int count = 0, first = 0;
            if (frame.Sky != null && (BodiesWanted || TestBall > 0f) && !Faults.Holds(Faults.LightBodies))
            {
                // (Its own part: an error among the planets and moons stops only their light, and the stars' goes on.)
                try
                {
                    Faults.Trip(Faults.LightBodies);
                    var middle = new Vector3D(data.Planet.X, data.Planet.Y, data.Planet.Z);
                    var sun = new Vector3D(data.Sun.X, data.Sun.Y, data.Sun.Z);
                    Vector3D eye = frame.Sky.Centre - middle;
                    bool bare = frame.Bare != null;
                    Vector3D over = Vector3D.Normalize(bare ? eye - frame.Bare.Centre : -middle);
                    double sunUp = Vector3D.Dot(over, sun), high = bare ? RecTop : Math.Max(middle.Length() - data.TuneF.Y, 0.0) / data.TuneF.X;
                    foreach (KeyValuePair<double, PlanetFacts> one in BodiesHere(eye))
                    {
                        if (count == 3)
                            break;
                        PlanetFacts body = one.Value;
                        Vector3D to = (body.Centre - eye) / one.Key;
                        double sine = Math.Min(body.Radius / one.Key, 0.999), turned = Math.Acos(MathHelper.Clamp(-Vector3D.Dot(to, sun), -1.0, 1.0));
                        // (A ball that throws light back evenly, lit from so far round: all of it with the sun behind us, a third with half of it lit, none with the sun behind it.)
                        double phase = (Math.Sin(turned) + (Math.PI - turned) * Math.Cos(turned)) / Math.PI;
                        Vector3 sends = PlanetColour.FromSpace(body) * (float)(2.0 / 3.0 * sine * sine * Math.Max(phase, 0.0));
                        float all = Vector3.Dot(sends, new Vector3(0.2126f, 0.7152f, 0.0722f));
                        if (all < 1e-8f)
                            continue;
                        float night = MoonLevel * use.MoonBright * (float)Math.Sqrt(all / 0.01f);
                        float most = Math.Max(night, all * use.PlanetShine);
                        Vector3 lit = sends * (most / all);
                        (&now.At0)[count] = new Vector4((Vector3)to, (float)sine);
                        (&now.Lit0)[count] = new Vector4(lit, all * use.PlanetShine / most);
                        count++;

                        double up = Vector3D.Dot(to, over);
                        Vector4 through = bare ? Vector4.One : copy.Read(high, Math.Max(up, 0.0), 0);
                        Vector3 here = lit * new Vector3(through.X, through.Y, through.Z) * (float)Smoothly(0.5 + 0.5 * up / Math.Max(sine, 0.01));
                        float bright = Vector3.Dot(here, new Vector3(0.2126f, 0.7152f, 0.0722f));
                        main += bright;
                        if (bright <= strongest)
                            continue;
                        strongest = bright;
                        first = count - 1;
                        MoonLight.Direction = (Vector3)to;
                        MoonLight.HalfWidth = (float)Math.Asin(sine);
                        MoonLight.Colour = here;
                    }

                    // (The strongest goes first: the shaders take the moon's shadow (MoonShadow.cs, drawn towards MoonLight.Direction) for the first only.)
                    if (first > 0)
                    {
                        Vector4 at = (&now.At0)[first], lit = (&now.Lit0)[first];
                        (&now.At0)[first] = now.At0;
                        (&now.Lit0)[first] = now.Lit0;
                        now.At0 = at;
                        now.Lit0 = lit;
                    }

                    if (strongest > 0f)
                    {
                        double day;
                        if (bare)
                            day = Smoothly((sunUp + 0.03) / 0.06);
                        else
                        {
                            Vector3 level = RecRaised(copy.Read(high, sunUp, 2)), straight = RecRaised(copy.Read(high, sunUp, 0)) * (float)Math.Max(sunUp, 0.0);
                            day = Vector3.Dot(level + straight, new Vector3(0.2126f, 0.7152f, 0.0722f));
                        }

                        MoonLight.Share = (float)Smoothly((1.0 / (1.0 + day / (8.0 * strongest)) - 0.5) / 0.4);
                    }
                }
                catch (Exception ex)
                {
                    string then = Faults.Stop(Faults.LightBodies, ex);
                    Plugin.Log("The light of planets and moons in the sky stopped. " + then + " " + ex);
                    now = new NightNow();
                    count = 0;
                    main = 0f;
                    MoonLight.Share = 0f;
                    MoonLight.Colour = Vector3.Zero;
                }
            }

            // (Where a moon is up the stars' own light goes under in it, gradually.)
            star *= star / Math.Max(star + main, 1e-9f);
            now.Star = new Vector4(starHue * star, 1f + count);
            return now;
        }

        /// <summary>
        /// WS_NightLight of the game's lighting (SurfaceSky.hlsli), word for word, for the pictures and the checks outside the game: `row`: the eighth row of the small
        /// picture of the sky's light; `n`: the way a surface faces; `up`: straight up there (nought: on a body without air); `day`: how much light there is on level ground by day's sums.
        /// </summary>
        private static Vector3 NightOn(Vector4[] row, Vector3 n, Vector3 up, float day, float shadow = 1f)
        {
            bool bare = row[0].W >= 0f;
            if (bare)
                day = row[0].W;
            Vector3 sum = new Vector3(row[0].X, row[0].Y, row[0].Z) * (0.65f + 0.35f * (bare ? 0f : Vector3.Dot(n, up)));
            int count = Math.Min((int)(row[1].W + 0.5f), 3);
            for (int k = 0; k < count; k++)
            {
                Vector4 at = row[2 + k * 2], lit = row[3 + k * 2];
                Vector3 to = new Vector3(at.X, at.Y, at.Z), hue = new Vector3(lit.X, lit.Y, lit.Z);
                float c = Vector3.Dot(n, to), s = at.W, faces = c >= s ? c : c <= -s ? 0f : (c + s) * (c + s) / (4f * s);
                float there = bare ? 1f : (float)Smoothly(0.5 + 0.5 * Vector3.Dot(up, to) / Math.Max(s, 0.01f));
                float bright = Math.Max(Vector3.Dot(hue, new Vector3(0.2126f, 0.7152f, 0.0722f)), 1e-9f);
                sum += hue * (faces * there * Math.Max(lit.W, 1f / (1f + day / (8f * bright))) * (k == 0 ? shadow : 1f));
            }

            return sum * new Vector3(row[1].X, row[1].Y, row[1].Z);
        }
    }
}
