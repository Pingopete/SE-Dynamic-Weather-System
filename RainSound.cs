using System;
using VRage.Audio;
using VRage.Data.Audio;
using VRage.Utils;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The sound of rain landing. The game has two rain loops of its own (WM_RainLight and
    /// WM_RainHeavy), which it only plays as part of its own weathers, and those are held off while
    /// ours runs. So they are played here, by how hard it is raining where the camera is (the
    /// same figure as drives the drops and the wetting): the light one comes in with the first
    /// rain, the heavy one is added as it gets harder, and both follow each shower as it comes
    /// over and passes. Quieter in a sealed room. Not heard where there is no air.
    ///
    /// Like the wind (WindSound.cs), how loud is set as each sound's own level and its multiplier
    /// is left alone, so that Realistic Sound Plus can put its muffling on top.
    /// </summary>
    internal static class RainSound
    {
        private sealed class Loop
        {
            public readonly string Cue;
            public IMySourceVoice Voice;
            public float Volume;
            public int Wait, Silent;
            private MyCueId _as;
            private SoundGuard.Watch _watch;

            public Loop(string cue)
            {
                Cue = cue;
            }

            /// <summary>The gain asked for on the voice as it stands (what went straight to SetVolume before the sound guard): nothing while it has no voice.</summary>
            public float Asked => Voice != null ? Math.Max(Volume, 0.004f) * 0.8f : 0f;

            /// <summary>Sets the gain the sound guard allows, and has the low-pass RSP may have left on the voice looked at.</summary>
            public void Set(float gain)
            {
                if (Voice == null)
                    return;
                Voice.SetVolume(gain);
                SoundGuard.Keep(Voice, Cue, ref _watch);
            }

            public void Follow(float wanted)
            {
                Volume += (wanted - Volume) * 0.04f;       // over half a second or so
                if (Volume < 0.003f && wanted <= 0f)
                {
                    Stop();
                    return;
                }

                // (The game hands its voices out again once a sound has ended: one that has since become some other
                // sound is no longer ours, and is neither set nor stopped from here.)
                if (Voice != null && Voice.IsPlaying && Voice.CueEnum.Hash != _as.Hash)
                    Voice = null;

                // Started once and left running; started again only after a second of silence.
                Silent = Voice != null && !Voice.IsPlaying ? Silent + 1 : 0;
                if (Voice == null || Silent > 60)
                {
                    Silent = 0;
                    Stop(false);
                    if (Wait > 0)
                    {
                        Wait--;
                        return;
                    }

                    Voice = MyAudio.Static?.PlaySound(new MyCueId(MyStringHash.GetOrCompute(Cue)), null, MySoundDimensions.D2);
                    if (Voice == null)
                    {
                        Wait = 300;
                        return;
                    }

                    _as = Voice.CueEnum;
                    Voice.SetVolume(0.004f * 0.8f);
                }
            }

            public void Stop(bool forget = true)
            {
                try
                {
                    if (Voice != null && Voice.IsPlaying && Voice.CueEnum.Hash == _as.Hash)
                        Voice.Stop(true);
                }
                catch
                {
                }

                Voice = null;
                if (forget)
                    Volume = 0f;
            }
        }

        private static readonly Loop Light = new Loop("WM_RainLight"), Heavy = new Loop("WM_RainHeavy");

        /// <summary>What it is doing, for the status page.</summary>
        public static string Status = "Rain sound: not started.";

        /// <summary>How hard it is raining for the ear, 0 to 1: nothing where the storm does not act (StormHere), which is wherever there is no air; near freezing, the rain's share of what falls.</summary>
        internal static float Heard => WeatherState.RainVolume > 0.001f
            ? MathHelper.Clamp(WeatherState.StormHere, 0f, 1f) * WeatherState.ShareWhere(LoopsFor) * (WeatherState.IndoorsHere || LocalWeatherSound.InSealedSeat ? RainNear.On ? MathHelper.Lerp(0.45f, 1f, RainNear.Lands) : 0.45f : 1f) : 0f;

        private static readonly Func<Material, bool> LoopsFor = m => m.RainLoops;

        /// <summary>How loud each of the two is, 0 to 1, for rain so hard whose drops are so large against the setting (WeatherState.DropKind).</summary>
        internal static void Loudness(float rain, float drops, out float light, out float heavy)
        {
            // The light rain's sound is all there by a quarter strength and eases back a
            // little as the heavy one takes over, which comes in from a quarter strength up.
            // (The fine drops of a drizzle hardly make a sound; the large ones of a shower drum sooner. With the old weather all drops are as set, and nothing changes here.)
            float fine = MathHelper.Clamp((0.85f - drops) / 0.4f, 0f, 1f);
            light = MathHelper.Clamp(rain / 0.25f, 0f, 1f) * (1f - 0.5f * MathHelper.Clamp((rain - 0.4f) / 0.6f, 0f, 1f)) * (1f - 0.6f * fine);
            heavy = MathHelper.Clamp((rain * Math.Max(drops, 1f) - 0.25f) / 0.55f, 0f, 1f);
        }

        public static void Update()
        {
            try
            {
                float setting = MathHelper.Clamp(WeatherState.RainVolume, 0f, 2f);
                Loudness(Heard, WeatherState.DropKind, out float light, out float heavy);
                float near = LocalWeatherSound.LoopsNear;       // (1 but with "Indoor rain by distance")
                Light.Follow(light * setting * near);
                Heavy.Follow(heavy * setting * near);

                // How loud the two are set is the sound guard's to allow: all the rain voices together under one ceiling.
                float lightGain = Light.Asked, heavyGain = Heavy.Asked;
                SoundGuard.Cues(ref lightGain, ref heavyGain);
                Light.Set(lightGain);
                Heavy.Set(heavyGain);
                // (For the status page alone: put together only while the menu is open, not at every update as it was.)
                if (!WsMenu.IsOpen)
                    return;

                Status = "Rain sound: light " + (Light.Volume * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                    + "%, heavy " + (Heavy.Volume * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%"
                    + (WeatherState.IndoorsHere ? " (indoors)." : LocalWeatherSound.InSealedSeat ? " (sealed cockpit)." : ".")
                    + "\n" + SoundGuard.Status;
            }
            catch (Exception ex)
            {
                Status = "Rain sound: " + ex.Message;
                Light.Wait = Heavy.Wait = 600;
            }
        }

        public static void Stop()
        {
            Light.Stop();
            Heavy.Stop();
            float none = 0f, nothing = 0f;
            SoundGuard.Cues(ref none, ref nothing);
        }
    }
}
