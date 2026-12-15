using System;
using System.Reflection;
using Sandbox.Game.World;
using VRage.Audio;
using VRage.Data.Audio;
using VRage.Utils;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The sound of the wind. The game only plays wind as part of one of its own weathers, and its
    /// weather is held off while ours runs; and the wind in its sounds of a place is one loop that
    /// never changes with the wind. So the wind is played here, from the game's own recordings, and
    /// turned up and down with the wind where the camera is. That wind is the gusty one (see Gusts),
    /// so it is heard to rise as a gust comes over and fall away after it, in step with the grass
    /// and the rain.
    ///
    /// Which recording is heard goes by where the camera is:
    ///
    ///   near the ground, in mild country:   wind in grass and leaves (the game's desert day), on low
    ///                                       ground; an open wind (its high ground), on high ground;
    ///   near the ground, where it freezes:  a light cold wind (its tundra), giving way to a hard one
    ///                                       (its pole) as the wind gets up;
    ///   well clear of the ground:           the rush of open air past the ears (its ship wind), which
    ///                                       has nothing in it of anything the wind blows through.
    ///                                       From 50 m over the ground, and wholly by 100 m.
    ///
    /// They are loops that run on quietly and are mixed, each by its share: there is never a cut
    /// from one to another. The recordings are not equally loud as recorded; each has a figure
    /// here that brings it to the same loudness as the rest, so that how loud the wind is goes by
    /// the wind and not by which recording is playing.
    ///
    /// While this plays, the game's own sound of the place is turned down if it is one of those
    /// wind loops (it would be the same recording twice, one of them deaf to the wind). Its
    /// forests and nights, which are birds and insects, are left alone.
    ///
    /// Not heard where there is no air. Called every update of the game. Works alongside Realistic
    /// Sound Plus, which treats these as it treats the game's own weather sounds.
    /// </summary>
    internal static class WindSound
    {
        private sealed class Layer
        {
            public readonly string Cue, Name;
            public readonly float Gain;     // what brings this recording to the same loudness as the others
            public IMySourceVoice Voice;
            public float Volume;
            public int Silent, Wait;

            public Layer(string cue, string name, float gain)
            {
                Cue = cue; Name = name; Gain = gain;
            }
        }

        // (The figures: what each recording measures as it stands, turned into what it must be multiplied by to match.)
        private static readonly Layer Low = new Layer("AmbDesertDay", "grass and leaves", 6.7f);
        private static readonly Layer High = new Layer("AmbHigh", "high ground", 2.7f);
        private static readonly Layer Mild = new Layer("AmbIcelandDay", "light cold wind", 11f);
        private static readonly Layer Hard = new Layer("AmbPoleDay", "hard cold wind", 5.2f);
        private static readonly Layer Aloft = new Layer("ArcShipWindSpeed", "open air", 7.4f);
        private static readonly Layer[] All = { Low, High, Mild, Hard, Aloft };

        private static float _gust, _going;
        private static Vector3D _wasAt;
        private static bool _wasAtSet;
        private static FieldInfo _gameVoice, _gameLevel, _gameFade, _gameAll;
        private static MethodInfo _gamePlace;
        private static object _place, _placeOf;
        private static bool _gameLooked, _hushed;

        /// <summary>What it is doing, for the status page.</summary>
        public static string Status = "Wind sound: not started.";

        /// <summary>
        /// How much of the wind is heard at so many metres a second, 0 to 1, before the volume that is set: less in thin air,
        /// and nothing where there is no air for weather.
        /// </summary>
        internal static float Heard(float speed)
        {
            float blows = MathHelper.Clamp((speed - 1f) / 19f, 0f, 1f);
            return (float)Math.Pow(blows, 0.9) * MathHelper.Clamp(WeatherState.WeatherAir * 2f, 0f, 1f);
        }

        public static void Update()
        {
            try
            {
                float loud = 0f, speed = 0f;
                float setting = MathHelper.Clamp(WeatherState.WindVolume, 0f, 2f);
                bool on = setting > 0.001f && WeatherMap.Running;      // (silent too while the model is stopped on an error)
                if (on)
                {
                    // The gust as the ear has it: the swell of a gust over a second or so, not every small patch of the
                    // pattern as the camera goes through it (Gusts.HereBroad leaves the smallest out: flying through
                    // those at speed the sound chopped like rotor blades).
                    //
                    // And not at all when the camera is itself going fast. The gusts are patches standing in the air, some
                    // tens of metres across: walking, one comes over in a few seconds, as a gust does. Flying through them at
                    // a hundred metres a second they go by several a second, and the loudness went up and down with each: a
                    // rapid chopping. That is not a gust any more (nothing hears a gust three times a second), so the faster
                    // the camera goes the less of the gusts is in the sound, and from about thirty metres a second it is the
                    // steady wind alone.
                    Vector3D at = ShelterFeed.CameraNow;
                    float going = _wasAtSet ? (float)Math.Min((at - _wasAt).Length() * 60.0, 2000.0) : 0f;
                    _wasAt = at;
                    _wasAtSet = true;
                    _going += (going - _going) * 0.1f;
                    float gusts = MathHelper.Clamp(1f - (_going - 8f) / 22f, 0f, 1f);
                    _gust += (Gusts.HereBroad * gusts - _gust) * 0.15f;
                    speed = WeatherState.WindSpeedSteady * Math.Max(0.1f, 1f + Gusts.Strength * _gust);

                    // Nothing in still air; all of it in a gale; and in between nearly in step with the wind. (With the
                    // sandstorm's roar for a recording it was kept to nothing under a fresh breeze and rose steeply after:
                    // these are winds, and a breeze is heard as a breeze.)
                    loud = setting * Heard(speed);
                }

                // Where the camera is, as shares.
                float aloft = MathHelper.Clamp((WeatherState.OverGround - 50f) / 50f, 0f, 1f);
                float cold = WeatherMap.HereValid ? MathHelper.Clamp((3f - WeatherMap.HereWarmth) / 5f, 0f, 1f) : 0f;       // (all of it from two degrees of frost, none from three above)
                float high = MathHelper.Clamp((WeatherState.GroundHigh - WeatherState.WindHighGround) / 1500f, 0f, 1f);
                float strong = MathHelper.Clamp((speed - 6f) / 8f, 0f, 1f);     // (the hard cold wind comes in from a fresh breeze and is all there is in a gale)
                float ground = 1f - aloft, mild = 1f - cold;

                // (Each by the square root of its share: two half-shares of unlike sounds are then as loud together as one whole.)
                Drive(Low, loud * (float)Math.Sqrt(ground * mild * (1f - high)));
                Drive(High, loud * (float)Math.Sqrt(ground * mild * high));
                Drive(Mild, loud * (float)Math.Sqrt(ground * cold * (1f - strong)));
                Drive(Hard, loud * (float)Math.Sqrt(ground * cold * strong));
                Drive(Aloft, loud * (float)Math.Sqrt(aloft));
                HushGame(on && Planets.AirHere);        // (where there is no air for our wind, the game's own is left to the game)

                // The words below are for the status page alone, so they are put together only while the menu is open.
                // (They were put together at every update: a dozen numbers turned to text and joined, read by nobody.)
                if (!WsMenu.IsOpen)
                    return;

                var said = new System.Text.StringBuilder();
                foreach (Layer one in All)
                {
                    if (one.Volume > 0.004f)
                        said.Append(said.Length > 0 ? ", " : "").Append(one.Name).Append(' ').Append((one.Volume * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture)).Append('%');
                }

                var c = System.Globalization.CultureInfo.InvariantCulture;
                Status = "Wind sound: " + (said.Length > 0 ? said.ToString() : "silent (no wind to speak of, no air, or turned off)")
                    + ". Wind " + WeatherState.WindSpeedNow.ToString("0.0", c) + " m/s here (" + WeatherState.WindSpeedSteady.ToString("0.0", c) + " steady, "
                    + (WeatherState.WindShareHere * 100f).ToString("0", c) + "% of the " + WeatherState.WindAloft.ToString("0.0", c) + " m/s up at the cloud). You are "
                    + WeatherState.OverGround.ToString("0", c) + " m over ground that is " + WeatherState.GroundHigh.ToString("0", c) + " m over the planet's low ground, at "
                    + (WeatherMap.HereValid ? WeatherMap.HereWarmth.ToString("0", c) : "?") + " degrees." + (_hushed ? " The game's own wind loop is turned down." : "");
            }
            catch (Exception ex)
            {
                Status = "Wind sound: " + ex.Message;
            }
        }

        // One recording, brought towards how loud it should be: started when it is first wanted, left running while it is, and
        // let go once it has faded right out.
        private static void Drive(Layer one, float wanted)
        {
            // (It follows within half a second or so: quick enough for a gust to be heard to come and go, slow enough to be one smooth swell.)
            one.Volume += (wanted - one.Volume) * 0.1f;
            if (one.Volume < 0.003f && wanted <= 0.0005f)
            {
                Stop(one);
                return;
            }

            // (A voice that says for a moment that it is not playing is not started again at once: only one that has been
            // silent for a second. Started again every time it said so, a sound that is read from disc as it plays could be
            // cut off and begun over and over.)
            one.Silent = one.Voice != null && !one.Voice.IsPlaying ? one.Silent + 1 : 0;
            if (one.Voice == null || one.Silent > 60)
            {
                one.Silent = 0;
                if (one.Voice != null)
                {
                    try { one.Voice.Stop(true); } catch { }
                    one.Voice = null;
                }

                if (one.Wait > 0)
                {
                    one.Wait--;
                    return;
                }

                one.Voice = MyAudio.Static?.PlaySound(new MyCueId(MyStringHash.GetOrCompute(one.Cue)), null, MySoundDimensions.D2);
                if (one.Voice == null)
                {
                    one.Wait = 300;     // not to be had just now: try again in a few seconds
                    return;
                }
            }

            // How loud is set as the sound's own level, not as its multiplier: the multiplier is what other plugins use to
            // put their own gain on a sound (Realistic Sound Plus writes it for every weather sound, to muffle it by the air
            // and by what you are inside). Set this way the two multiply, and its muffling is kept.
            one.Voice.SetVolume(Math.Max(one.Volume * one.Gain, 0.004f));
        }

        // The game's own sound of the place: turned right down while it is one of the wind loops and ours are playing, and put
        // back as the game had it otherwise.
        private static void HushGame(bool ours)
        {
            try
            {
                MySession session = MySession.Static;
                if (session == null)
                    return;

                // (The game keeps this part of itself to itself: it is found by name.)
                if (!_gameLooked)
                {
                    _gameLooked = true;
                    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                    Type kind = HarmonyLib.AccessTools.TypeByName("Sandbox.Game.SessionComponents.MySessionComponentPlanetAmbientSounds");
                    if (kind != null)
                    {
                        _gameVoice = kind.GetField("m_sound", hidden);
                        _gameLevel = kind.GetField("m_volumeOriginal", hidden);
                        _gameFade = kind.GetField("m_volumeModifier", hidden);
                        _gameAll = kind.GetField("VolumeModifierGlobal", hidden);
                        MethodInfo get = typeof(MySession).GetMethod("GetComponent", hidden, null, Type.EmptyTypes, null);
                        _gamePlace = get != null && get.IsGenericMethodDefinition ? get.MakeGenericMethod(kind) : null;
                    }

                    if (_gameVoice == null || _gameLevel == null || _gameFade == null || _gameAll == null || _gamePlace == null)
                        Plugin.Log("Wind sound: the game's own sound of the place was not found where it is expected; it is left playing under ours.");
                }

                if (_gameVoice == null || _gameLevel == null || _gameFade == null || _gameAll == null || _gamePlace == null)
                    return;

                if (!ReferenceEquals(_placeOf, session))
                {
                    _placeOf = session;
                    _place = _gamePlace.Invoke(session, null);
                    _hushed = false;
                }

                object place = _place;
                if (place == null)
                    return;

                var voice = _gameVoice.GetValue(place) as IMySourceVoice;
                if (voice == null || !voice.IsPlaying)
                {
                    _hushed = false;
                    return;
                }

                string cue = voice.CueEnum.ToString();
                bool wind = ours && (cue.Contains("AmbDesertDay") || cue.Contains("AmbHigh") || cue.Contains("AmbPoleDay") || cue.Contains("AmbIcelandDay"));
                if (wind || _hushed)
                {
                    // (Through the game's own figure for how loud this is, which it sets the sound by itself on every update:
                    // so there is one hand on it. Set here as well, there were two.)
                    _gameAll.SetValue(place, wind ? 0f : 1f);
                    _hushed = wind;
                }
            }
            catch
            {
            }
        }

        private static void Stop(Layer one)
        {
            try
            {
                if (one.Voice != null && one.Voice.IsPlaying)
                    one.Voice.Stop(true);
            }
            catch
            {
            }

            one.Voice = null;
            one.Volume = 0f;
        }

        public static void Stop()
        {
            foreach (Layer one in All)
                Stop(one);
            HushGame(false);
        }
    }
}
