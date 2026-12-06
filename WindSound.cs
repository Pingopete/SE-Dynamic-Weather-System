using System;
using VRage.Audio;
using VRage.Data.Audio;
using VRage.Utils;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The sound of the wind. The game only plays wind as part of one of its own weathers (the
    /// ambient sound of a weather effect: WM_Sandstorm and the like), and its weather is held off
    /// while ours runs. So the wind is played here: one of the game's own wind loops, kept going
    /// quietly all the time and turned up and down with the wind where the camera is. That wind
    /// is the gusty one (WeatherState.WindSpeedNow, see Gusts), so it is heard to rise as a gust
    /// comes over and fall away after it, in step with the grass and the rain.
    ///
    /// Not heard where there is no air. Called every update of the game.
    ///
    /// Works alongside Realistic Sound Plus, which treats it as it treats the game's own weather
    /// sounds (see where the level is set, below).
    /// </summary>
    internal static class WindSound
    {
        private const string Cue = "WM_Sandstorm";
        private static IMySourceVoice _voice;
        private static float _volume;
        private static float _gust;
        private static int _wait, _silent;

        /// <summary>What it is doing, for the status page.</summary>
        public static string Status = "Wind sound: not started.";

        public static void Update()
        {
            try
            {
                float wanted = 0f;
                float setting = MathHelper.Clamp(WeatherState.WindVolume, 0f, 2f);
                if (setting > 0.001f && WeatherState.SkyModel)
                {
                    // The gust as the ear has it: the swell of a gust over a second or so, not every
                    // small patch of the pattern as the camera goes through it. (The pattern has
                    // patches down to 8 m. Flying through those at speed the wind here went up and
                    // down many times a second, and the sound with it: a chopping, like rotor blades.)
                    //
                    // That is done by leaving the smallest patches out of what is listened to (Gusts.HereBroad), not by
                    // slowing the whole thing down. It used to follow the gust at the camera over about a second, and the
                    // loudness followed that over half a second more: so the sound rose a second and a half after the grass
                    // bent and the wind read high, and a gust that was over in a second was hardly heard at all. Now it is
                    // within a quarter of a second of them.
                    _gust += (Gusts.HereBroad - _gust) * 0.15f;
                    float speed = WeatherState.WindSpeedSteady * Math.Max(0.1f, 1f + Gusts.Strength * _gust);

                    // Nothing under a light breeze; all of it in a gale. Louder than in proportion as it rises, as wind is.
                    float blows = MathHelper.Clamp((speed - 1.5f) / 24f, 0f, 1f);
                    wanted = setting * (float)Math.Pow(blows, 1.4) * MathHelper.Clamp(WeatherState.AirPressure * 2f, 0f, 1f);
                }

                // (It follows that within half a second or so: quick enough for a gust to be heard to come and go, slow enough to be one smooth swell.)
                _volume += (wanted - _volume) * 0.1f;
                if (_volume < 0.003f && wanted <= 0f)
                {
                    Stop();
                    Status = "Wind sound: silent (no wind to speak of, no air, or turned off).";
                    return;
                }

                // Started once and left running. (A voice that says for a moment that it is not playing
                // is not started again at once: only one that has been silent for a second. Started
                // again every time it said so, a sound that is read from disc as it plays could be
                // cut off and begun over and over.)
                _silent = _voice != null && !_voice.IsPlaying ? _silent + 1 : 0;
                if (_voice == null || _silent > 60)
                {
                    _silent = 0;
                    if (_voice != null)
                    {
                        try { _voice.Stop(true); } catch { }
                        _voice = null;
                    }

                    if (_wait > 0)
                    {
                        _wait--;
                        return;
                    }

                    _voice = MyAudio.Static?.PlaySound(new MyCueId(MyStringHash.GetOrCompute(Cue)), null, MySoundDimensions.D2);
                    if (_voice == null)
                    {
                        _wait = 300;        // not to be had just now: try again in a few seconds
                        Status = "Wind sound: the game would not play \"" + Cue + "\".";
                        return;
                    }
                }

                // How loud is set as the sound's own level, not as its multiplier. The multiplier is
                // what other plugins use to put their own gain on a sound (Realistic Sound Plus
                // writes it for every weather sound, to muffle it by the air and by what you
                // are inside). Written from here as well, the two took turns: one value one
                // frame and the other the next, heard as a chopping. Set this way the two
                // multiply, and its muffling is kept.
                _voice.SetVolume(Math.Max(_volume, 0.004f) * 0.8f);
                Status = "Wind sound: playing at " + (_volume * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "% for a wind of "
                    + WeatherState.WindSpeedNow.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m/s.";
            }
            catch (Exception ex)
            {
                Status = "Wind sound: " + ex.Message;
                _wait = 600;
            }
        }

        public static void Stop()
        {
            try
            {
                if (_voice != null && _voice.IsPlaying)
                    _voice.Stop(true);
            }
            catch
            {
            }

            _voice = null;
            _volume = 0f;
        }
    }
}
