using System;
using VRageMath;

namespace WeatherSurfaces
{
    // The rain heard from under cover. Two recordings of the same minute, one with the echo of a large room in it and one
    // without; only the one that is chosen is played, and the other takes over at the same place of the recording
    // (tools/make-rain-loops.py cut both alike).
    //
    // How loud: it goes by how hard it rains here on the mean of some seconds, and swells and sinks on that with the gusts
    // at the character: a little with the two larger sizes, mostly with the smallest, the pockets of ten metres that go by
    // in a few seconds (Gusts.cs). The rain's own rate has all of these in it as well, but far more of them than a roof
    // lets one hear, and none at all where the hardest rain is at its limit.
    internal static partial class LocalWeatherSound
    {
        private const string WetLoop = "RainInsideWet.wav", DryLoop = "RainInsideDry.wav";
        private static readonly Loop InsideWet = new Loop("Interior rain, room", WetLoop, false), InsideDry = new Loop("Interior rain, dry", DryLoop, false);

        internal const float EvenSeconds = 5f;          // the mean of the rain that the sound goes by
        internal const float SwellSeconds = 0.8f;       // and how gently a gust is met
        internal const float SmallDb = 2.6f, LargeDb = 1.2f, MostDb = 4.5f;

        private static float _even, _within, _swell, _wet = -1f;

        private static float InsideLevel => InsideWet.Level + InsideDry.Level;

        /// <summary>The next of the rain without its gusts. Rain that has only begun to be asked about is taken as it is.</summary>
        internal static float Evened(float even, float rain, float dt)
        {
            if (even <= 0f)
                return rain;
            even += (rain - even) * (1f - (float)Math.Exp(-dt / EvenSeconds));
            return rain <= 0f && even < 0.0005f ? 0f : even;
        }

        /// <summary>What the gusts at a place make of the sound, decibels. `strength`: how strong they are (Gusts.Strength); `share`: how strong the smallest are; `set`: the slider.</summary>
        internal static float Swells(Vector3D place, float strength, float share, float set)
        {
            if (strength <= 0f || set <= 0f)
                return 0f;
            float large = Gusts.Mixed(place, 0f), small = share > 0f ? (Gusts.Mixed(place, 1f) - large) / 0.475f : 0f;
            return MathHelper.Clamp(set * Math.Min(strength, 1f) * (SmallDb * small + LargeDb * large), -MostDb * Math.Max(set, 1f), MostDb);
        }

        // The gain of the interior voice for this frame.
        private static float InsideGain(Vector3D head, float dt)
        {
            _even = Evened(_even, _rain, dt);
            _within = Follow(_within, RainGain(_even, _air, _place != 0), dt);
            if (_within < 0.000001f)
                _within = 0f;
            float swells = _mix > 0f ? Swells(head, Gusts.Strength, Gusts.SmallShare, MathHelper.Clamp(WeatherState.InteriorRainGusts, 0f, 3f)) : 0f;
            _swell += (swells - _swell) * (1f - (float)Math.Exp(-dt / SwellSeconds));
            return _mix <= 0f ? 0f : _within * (float)Math.Pow(10.0, _swell / 20f) * MathHelper.Clamp(WeatherState.InteriorRainVolume, 0f, 2f) * (float)Math.Sin(_mix * Math.PI / 2);
        }

        private static void UpdateInside(object audio, long now, float gain, float dt, bool sounding)
        {
            // (The two are nearly the same wave: they change over with their gains adding up to one, not at equal power.)
            float to = WeatherState.InteriorRainRoom ? 1f : 0f;
            bool wet = InsideWet.Place >= 0, dry = InsideDry.Place >= 0;
            if (_wet < 0f || !wet && !dry)
                _wet = to;
            else if (to > 0f ? wet : dry)       // (not before the other one is read and plays)
                _wet += MathHelper.Clamp(to - _wet, -dt / SwitchSeconds, dt / SwitchSeconds);
            InsideWet.Side = InsideDry.Side = RainSides.Shift(RainSides.Under, SoundGuard.Together);
            Turn(InsideWet, InsideDry, audio, now, gain, _wet, to > 0f, dt, sounding);
            Turn(InsideDry, InsideWet, audio, now, gain, 1f - _wet, to <= 0f, dt, sounding);
        }

        private static void Turn(Loop one, Loop other, object audio, long now, float gain, float share, bool chosen, float dt, bool sounding)
        {
            if (!chosen && share <= 0f)
            {
                one.Stop();     // (and its eleven megabytes with it)
                return;
            }

            if (one.Place < 0)
                one.Begins = other.Place;
            // (One that is chosen and has yet to come in is given a breath of a gain, so that it gets its voice.)
            one.Update(audio, now, chosen && gain > 0f ? Math.Max(gain * share, 0.00002f) : gain * share, dt, false, true, sounding && chosen);
        }

        private static void StopInside()
        {
            InsideWet.Stop();
            InsideDry.Stop();
            _even = _within = _swell = 0f;
            _wet = -1f;
        }
    }
}
