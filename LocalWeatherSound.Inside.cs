using System;
using VRageMath;

namespace WeatherSurfaces
{
    // The rain heard from under cover, from one of three recordings (WeatherState.InteriorRainSound): one with the echo of a
    // large room in it, the same minute without (tools/make-rain-loops.py cut both alike), and a second dry one
    // (tools/make-rain-loop-of-takes.py). Only the one that is chosen is played; when another is chosen it takes over at the
    // same place of the loop.
    //
    // How loud: it goes by how hard it rains here on the mean of some seconds, and swells and sinks on that with the gusts
    // at the character: a little with the two larger sizes, mostly with the smallest, the pockets of ten metres that go by
    // in a few seconds (Gusts.cs). The rain's own rate has all of these in it as well, but far more of them than a roof
    // lets one hear, and none at all where the hardest rain is at its limit.
    internal static partial class LocalWeatherSound
    {
        internal static readonly string[] InsideNames = { "Wet (room echo)", "Dry", "Dry 2" };
        private static readonly Loop[] Insides =
        {
            new Loop("Interior rain, room", "RainInsideWet.wav", false), new Loop("Interior rain, dry", "RainInsideDry.wav", false), new Loop("Interior rain, dry 2", "RainInsideDry2.wav", false)
        };
        private const int OtherTake = 2;                // from here on the wave is another one, not the same with or without echo

        internal const float EvenSeconds = 5f;          // the mean of the rain that the sound goes by
        internal const float SwellSeconds = 0.8f;       // and how gently a gust is met
        internal const float SmallDb = 2.6f, LargeDb = 1.2f, MostDb = 4.5f;

        private static float _even, _within, _swell;
        private static readonly float[] Shares = new float[3];     // how far each of them is in, one in all

        private static float InsideLevel
        {
            get
            {
                float level = 0f;
                foreach (Loop one in Insides)
                    level += one.Level;
                return level;
            }
        }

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
            int to = Math.Min(Math.Max(WeatherState.InteriorRainSound, 0), Insides.Length - 1), plays = -1;
            bool other = to >= OtherTake;
            for (int i = 0; i < Insides.Length; i++)
            {
                if (Insides[i].Place >= 0 && (plays < 0 || Shares[i] > Shares[plays]))
                    plays = i;
                other |= i >= OtherTake && Shares[i] > 0f;
            }

            if (plays < 0)
            {
                Array.Clear(Shares, 0, Shares.Length);
                Shares[to] = 1f;
            }
            else if (Insides[to].Place >= 0)        // (not before the one that is chosen is read and plays)
            {
                Shared(Shares, to, dt / SwitchSeconds);
            }

            float side = RainNear.Sides(RainSides.Shift(RainSides.Under, SoundGuard.Together), SoundGuard.Together);
            for (int i = 0; i < Insides.Length; i++)
            {
                Loop one = Insides[i];
                if (i != to && Shares[i] <= 0f)
                {
                    one.Stop();     // (and its eleven megabytes with it)
                    continue;
                }

                // (The first two are nearly the same wave: they change over with their gains adding up to one. With another recording it is at equal power.)
                float loud = gain * (other ? (float)Math.Sqrt(Shares[i]) : Shares[i]);
                if (one.Place < 0 && plays >= 0)
                    one.Begins = Insides[plays].Place;
                one.Side = side;
                one.Cutoff = RainNear.Cutoff;
                // (One that is chosen and has yet to come in is given a breath of a gain, so that it gets its voice.)
                one.Update(audio, now, i == to && gain > 0f ? Math.Max(loud, 0.00002f) : loud, dt, false, true, sounding && i == to);
            }
        }

        /// <summary>A step on the way over to the one that is chosen: it comes in by so much, and the others go out by as much together.</summary>
        internal static void Shared(float[] shares, int to, float step)
        {
            float left = 1f - shares[to], next = Math.Max(left - step, 0f);
            for (int i = 0; i < shares.Length; i++)
                shares[i] = i == to ? 1f - next : left > 0f ? shares[i] * next / left : 0f;
        }

        private static void StopInside()
        {
            foreach (Loop one in Insides)
                one.Stop();
            _even = _within = _swell = 0f;
            Array.Clear(Shares, 0, Shares.Length);
        }
    }
}
