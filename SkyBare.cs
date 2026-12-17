using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What of a planet's sky reaches a moon or a planet without air close to it (Planets.Now.Bare).
    ///
    /// Its cloud and its air go on being drawn where they are: far off, round the planet, in that body's black sky. What must
    /// not come across is what the sky does to the ground below it, for there is no sky over this ground: the light the sky
    /// sends down on everything, what it does to the colour of sunlight, and, if the body stands so close that it is in the
    /// planet's cloud or haze, the cloud and the haze themselves.
    /// </summary>
    internal static unsafe partial class Sky
    {
        // ---- the light of the sky --------------------------------------------------------------------------------------

        // How much of the light of the planet's sky there is round the camera: all of it (1) in the planet's air and in space
        // over it, none (0) at a body without air. It comes and goes over two seconds, and while it does the game's own even
        // light takes its place.
        //
        // (That light is the sky's as it is seen from the planet's own ground, wherever the camera is: see DrawHeld. So on a moon
        // the shadows of every rock and ship were filled with the blue of a day on the planet far below.)
        private static float _skyReaches = 1f;

        private static void NoteBare(float seconds)
        {
            // (And from far off as much as the planet's sky is still ours to draw: FarPlanets.Ours.)
            float want = Planets.Now.Bare == null ? FarPlanets.Ours : 0f, most = seconds / 2f;
            _skyReaches += MathHelper.Clamp(want - _skyReaches, -most, most);
        }

        // ---- sunlight high over the air --------------------------------------------------------------------------------

        // How wide the world is, in depths of its air, for sunlight that reaches a place so many depths of air up. (RatioOut in
        // the shader is the same.)
        //
        // Near the ground the world is taken to be as wide as the Earth whatever size it is (WorldRatio): that gives the edge of
        // night its colours. But it also puts whatever is far out in space into the planet's shadow a few degrees past the edge
        // of night, as if the planet were as large as that: on the game's Moon the sun was out for four tenths of each turn
        // round the planet, where the planet really hides it for one tenth. So from three depths of air up to where the air is
        // gone it goes over to the planet's own size. A place further out loses the sun only where the planet stands in front
        // of it, and has it reddened only where it comes through the planet's air.
        private static double RatioOut(double ratio, double own, double up)
        {
            double t = Math.Min(Math.Max((up - 3.0) / (AirGone - 3.0), 0.0), 1.0);
            return ratio + (own - ratio) * (t * t * (3.0 - 2.0 * t));
        }

        private const double AirGone = 4.6;     // so many depths up the air has thinned to a hundredth, and is counted as gone

        // ---- a body in the planet's own cloud --------------------------------------------------------------------------

        // How far from the planet's middle its sky is to be seen at all: over the tallest cloud there can be, over where the
        // game ends its air, and out to where the air and the haze that are drawn have thinned to a hundredth.
        private static double SkyEnds(Resolved use, PlanetFrame frame)
        {
            PlanetFacts sky = frame.Sky;
            double cloud = use.WeatherDepthHere + Math.Max(sky.MaxRadius - frame.LowGround, 0f);
            double air = AirGone * Math.Max(use.AirDepth, use.AirMist > 0.01f ? use.AirMistHeight : 0f);
            return Math.Max(frame.LowGround + Math.Max(cloud, air), sky.Radius + sky.AirLimit);
        }

        /// <summary>
        /// Whether the body without air that the camera is at stands in the planet's own sky, some of its ground lower than the
        /// planet's cloud and haze reach. None of the game's own worlds has one: its Moon stands 178 km from the middle of the
        /// planet below, with ninety kilometres of empty space between its ground and that planet's air. Where there is one,
        /// that sky is not far off but all round the body, and none of it is drawn for as long as the camera is at it: a body
        /// without air has no cloud and no haze.
        /// </summary>
        internal static bool InPlanetsSky(PlanetFrame frame)
        {
            PlanetFacts bare = frame.Bare, sky = frame.Sky;
            return bare != null && sky != null && Vector3D.Distance(bare.Centre, sky.Centre) - bare.MaxRadius < SkyEnds(Resolved.Now, frame);
        }

        // ---- asked outside the game (NoAirCheck.cs) --------------------------------------------------------------------

        /// <summary>How much of the light of the planet's sky is left round the camera so many seconds after all of it was there.</summary>
        internal static float LightAfter(float seconds)
        {
            _skyReaches = 1f;
            for (float gone = 0f; gone < seconds; gone += 1f / 60f)
                NoteBare(1f / 60f);
            return _skyReaches;
        }

        /// <summary>
        /// What is made of the place the camera is at when the graphics card has just answered that it pours there, in the
        /// thickest of cloud, with snow streaming over the ground: how many drops or flakes fall at the camera and within reach
        /// of it, how thick a cloud it is in, and how much snow is blown about it.
        /// </summary>
        internal static float[] Tried()
        {
            _hereTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            _hereAround = _hereCloud = _driftHere = 1f;
            NoteFalls(1f / 60f);
            return new[] { WeatherState.RainStreaksNow, WeatherState.RainStreaksAround, CloudHere, DriftHere };
        }

        /// <summary>
        /// What falls round the camera after twenty seconds with so much rain within reach of it (as the card would say): how many, how much of it is
        /// snow, whether each goes by the rain where it is, whether anything near keeps it off has to be found out, and how fast it comes down.
        /// </summary>
        internal static float[] FallsWith(float around)
        {
            for (int n = 0; n < 1200; n++)
            {
                _hereTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _hereAround = around;
                NoteFalls(1f / 60f);
            }

            return new[] { _falls.W, _flakes, _falls.Z, FallsNear ? 1f : 0f, -RainDrops.Flow.Z };
        }
    }
}
