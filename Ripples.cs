using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The rings rain makes in puddles (Shaders\Ripples.hlsli, where how they are made is told): the four numbers a frame hands its shaders for them. How strong they are and
    /// which look they have is set (WeatherState.PuddleRipples, RippleLook); how many there are goes by how hard it rains, and piece by piece by how much of the rain gets there.
    /// </summary>
    internal static unsafe class Ripples
    {
        private const double Round = 1800.0;        // seconds: the clock begins again after so many (all rings are other ones then, once)
        private const float Follows = 3f;           // seconds from no rain to the heaviest

        private static long _last;
        private static double _clock;
        private static float _rain;

        /// <summary>For the check: how hard it rains, at once.</summary>
        internal static float TestRain { set { _rain = value; } }

        /// <summary>How much of the rain's breaking up of the water is left to the lighting to show, 0 to 1 (Mirror.cs): none while it is dry or the setting is off.</summary>
        internal static float Broken => WeatherState.PuddleRipples > 0.001f && _rain > 0.002f ? Math.Min(WeatherState.PuddleRipples, 1.5f) * (WeatherState.RippleLook == 2 ? 1.3f : WeatherState.RippleLook == 0 ? 0.8f : 1f) * (0.35f + 0.65f * _rain) : 0f;

        // How hard it rains where the camera is, 0 to 1, as the drops that are seen to fall have it (by hand with the test control "Rain round you").
        private static float Rains => MathHelper.Clamp(WeatherState.DropsAuto ? WeatherState.StormHere * WeatherState.WaterShare : WeatherState.DropsHand, 0f, 1f);

        /// <summary>Once a frame, with all else that the surfaces' shaders are handed (ShelterFeed.Fill).</summary>
        internal static void Fill(float* f)
        {
            long now = Stopwatch.GetTimestamp();
            float seconds = _last == 0 ? 0f : (float)Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1);
            _last = now;
            if (!WeatherState.Held)
                _clock = (_clock + seconds) % Round;
            float want = Rains;
            _rain += MathHelper.Clamp(want - _rain, -seconds / Follows, seconds / Follows);
            float strong = Resolved.Now.PuddleRipples;
            f[0] = _rain > 0.002f ? strong : 0f;
            f[1] = _rain;
            f[2] = (float)_clock;
            f[3] = Resolved.Now.RippleLook;
        }
    }
}
