using System;
using System.Reflection;
using VRage.Audio;

namespace WeatherSurfaces
{
    /// <summary>
    /// Keeps the rain sounds from overloading the game's effects bus. Two things, both found on 21 Dec 2026 in
    /// the owner's game with Realistic Sound Plus (RSP) loaded (the trace is in the commit that added this file).
    ///
    /// 1. The low-pass on a voice. Every voice of the game's sound engine has a two-pole filter of the
    ///    state-variable kind, set by two figures: Frequency = 2 sin(pi cutoff / rate), at most 1, and OneOverQ,
    ///    at most 1.5. Those two limits together are the corner where the filter stops being a filter: at
    ///    Frequency 1 and OneOverQ 1.5 it has a pole on the unit circle at half the sample rate, so whatever the
    ///    recording holds up there is added up without end. RSP writes exactly that corner on a weather sound it
    ///    has muffled and then lets go ("wide open" with its Q of 0.1), and our rain loops are long, loud up there
    ///    and never stop: a tone too high to hear grows on the bus until RSP's own stages clip it (the distortion)
    ///    and then throw the whole bus away (the silence). So each sound of ours that RSP can reach is watched, and
    ///    a filter left at or near that corner is written again with the same cutoff and a OneOverQ that is safe.
    ///
    /// 2. How loud the rain voices are together. Each has its own setting and they add up on the bus. The gains
    ///    are brought under one ceiling, softly, by how loud each recording is (the level only one sample in ten
    ///    thousand passes), and no voice is turned up beyond full scale at its own loudest sample.
    /// </summary>
    internal static class SoundGuard
    {
        // ---------------------------------------------------------------- the filter

        /// <summary>The most the filter may raise what is at half the sample rate (as a factor; 2 is 6 dB).</summary>
        internal const float MostAtTop = 2f;

        /// <summary>
        /// What the engine's low-pass does to a signal at half the sample rate, as a factor: F*F / (4 - F*F - 2*F*oneOverQ),
        /// from its recurrence (low += F*band; high = in - low - oneOverQ*band; band += F*high). Infinite at the corner
        /// F = 1, oneOverQ = 1.5, where the divisor is nothing; beyond it the filter runs away.
        /// </summary>
        internal static float AtTop(float frequency, float oneOverQ)
        {
            float f = Math.Min(Math.Max(frequency, 0f), 1f);
            float under = 4f - f * f - 2f * f * oneOverQ;
            return under <= 1e-6f ? float.PositiveInfinity : f * f / under;
        }

        /// <summary>The OneOverQ to write for this Frequency: the one asked for, or as near it as leaves the filter raising the top by no more than MostAtTop.</summary>
        internal static float SafeOneOverQ(float frequency, float oneOverQ)
        {
            float f = Math.Min(Math.Max(frequency, 0f), 1f);
            if (f <= 1e-4f || !(oneOverQ > 0f))
                return Math.Max(oneOverQ, 0.0001f);
            float most = (4f - f * f * (1f + 1f / MostAtTop)) / (2f * f);
            return Math.Min(oneOverQ, most);
        }

        /// <summary>The engine's figure for a cutoff in hertz at a sample rate: 2 sin(pi cutoff / rate), at most 1 (a sixth of the rate).</summary>
        internal static float Frequency(float hertz, float rate) =>
            rate <= 0f ? 1f : (float)Math.Min(1.0, 2.0 * Math.Sin(Math.PI * Math.Min(Math.Max(hertz, 0f), rate / 6f) / rate));

        /// <summary>What is kept for one watched sound.</summary>
        internal struct Watch
        {
            public IMySourceVoice Voice;
            public bool Wrong;
            public int Skip;
        }

        private delegate bool LastWritten(IMySourceVoice voice, out string type, out float hertz, out float oneOverQ, out float rate, out double ago);

        private static LastWritten _written;
        private static PropertyInfo _native;
        private static Type _nativeOf;
        private static long _lookAgain, _saidAt;
        private static bool _said;      // what the log was last told: RSP found, or not

        /// <summary>How many times a filter has been set right since the plugin was loaded, and the last of them.</summary>
        internal static int SetRight { get; private set; }
        internal static string Last { get; private set; } = "";

        /// <summary>RSP's record of what it last wrote to a voice is being read.</summary>
        internal static bool Watching => _written != null;

        private static void Find(long now)
        {
            // (Looked for again now and then: RSP can be loaded later than we are, and is replaced whole on its own hot reload.)
            _lookAgain = now + 15 * System.Diagnostics.Stopwatch.Frequency;
            LastWritten found = null;
            try
            {
                var all = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = all.Length - 1; i >= 0 && found == null; i--)
                {
                    if (all[i].IsDynamic)
                        continue;
                    MethodInfo read = all[i].GetType("RealisticSoundPlus.AudioEngineV2.RspDynamicAudioFilters")
                        ?.GetMethod("TryGetLastWrittenFilter", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (read != null)
                        found = (LastWritten)Delegate.CreateDelegate(typeof(LastWritten), read, false);
                }
            }
            catch
            {
            }

            if ((found != null) != _said)
                Plugin.Log(found != null
                    ? "Sound guard: Realistic Sound Plus found; the low-pass it leaves on our rain and wind sounds is watched."
                    : "Sound guard: Realistic Sound Plus is not there (or keeps no record this build can read); nothing to watch.");
            _said = found != null;
            _written = found;
        }

        /// <summary>
        /// One sound of ours that plays through the game's own voices, where RSP writes its filters. Asked a few times a
        /// second: while what RSP last wrote on it is at or near the corner where the filter runs away, the same filter is
        /// written again with a OneOverQ that is safe. Nothing is ever read back from the sound engine (that call can
        /// hang the game: see RSP's own note at its TryGetLastWrittenFilter), and RSP's muffling is left as it set it.
        /// </summary>
        internal static void Keep(IMySourceVoice voice, string name, ref Watch watch)
        {
            if (voice == null)
            {
                watch = default(Watch);
                return;
            }

            if (!ReferenceEquals(watch.Voice, voice))
                watch = new Watch { Voice = voice };
            if (watch.Skip-- > 0)
                return;
            watch.Skip = 2;

            try
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (now >= _lookAgain)
                    Find(now);
                // (Only a voice that is playing: one that has stopped cannot run away, and a filter is not written to a
                // voice the engine is no longer working through.)
                if (_written == null || !voice.IsValid || !voice.IsPlaying)
                    return;
                if (!_written(voice, out string type, out float hertz, out float oneOverQ, out float rate, out double ago))
                {
                    watch.Wrong = false;
                    return;
                }

                float f = Frequency(hertz, rate);
                float safe = SafeOneOverQ(f, oneOverQ);
                if (safe >= oneOverQ)
                {
                    watch.Wrong = false;
                    return;
                }

                // (Written again at every look for as long as RSP's record is of a filter at the corner, not once: RSP may
                // write the same figures again at any moment, and nothing says when. The same figures twice cost nothing.)

                Type kind = voice.GetType();
                if (!ReferenceEquals(kind, _nativeOf))
                {
                    _nativeOf = kind;
                    _native = kind.GetProperty("Voice", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }

                var native = _native?.GetValue(voice, null) as SharpDX.XAudio2.SourceVoice;
                if (native == null || native.IsDisposed)
                    return;
                SharpDX.XAudio2.FilterType as_;
                if (!Enum.TryParse(type, out as_))
                    as_ = SharpDX.XAudio2.FilterType.LowPassFilter;
                native.SetFilterParameters(new SharpDX.XAudio2.FilterParameters { Type = as_, Frequency = f, OneOverQ = safe }, 0);
                if (watch.Wrong)
                    return;
                watch.Wrong = true;
                SetRight++;
                Last = name + ": " + hertz.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " Hz, 1/Q "
                    + oneOverQ.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " to "
                    + safe.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                if (now - _saidAt > 5 * System.Diagnostics.Stopwatch.Frequency)
                {
                    _saidAt = now;
                    Plugin.Log("Sound guard: Realistic Sound Plus left the low-pass of " + Last + " (set right; " + SetRight + " so far).");
                }
            }
            catch
            {
                // (Another build of RSP or of the game: nothing is watched, and it is looked for again later.)
                _written = null;
            }
        }

        // ---------------------------------------------------------------- how loud together

        // How loud each recording is, as a share of full scale: the level only one sample in ten thousand is over
        // (about five a second), and its one loudest sample. Measured from the files; tools/sound-guard-check.ps1
        // measures them again and fails if a recording has changed.
        internal const float LocalLevel = 0.248f, LocalPeak = 0.590f;           // Sounds/RainLocal.wav
        internal const float InteriorLevel = 0.109f, InteriorPeak = 0.135f;     // the most of Sounds/RainInsideWet.wav, RainInsideDry.wav and RainInsideDry2.wav
        internal const float LightLevel = 0.118f, LightPeak = 0.789f;           // the game's ARC/EVENT/Rain_Light.wav
        internal const float HeavyLevel = 0.353f, HeavyPeak = 0.944f;           // the game's ARC/EVENT/Rain_Heavy.wav

        /// <summary>The rain voices together are left alone up to Knee and never pass Ceiling (levels as above, full scale 1).</summary>
        internal const float Knee = 0.7f, Ceiling = 0.9f;

        /// <summary>The summed level let through for one asked for: itself up to the knee, then bending over smoothly to the ceiling, which it never reaches.</summary>
        internal static float Soft(float total) =>
            total <= Knee ? Math.Max(total, 0f) : Knee + (Ceiling - Knee) * (1f - (float)Math.Exp(-(total - Knee) / (Ceiling - Knee)));

        private static float Real(float gain) => gain > 0f ? gain : 0f;      // (not a number, or below nothing: nothing)

        /// <summary>
        /// The gains to set on the four rain voices for the gains asked for (what goes to SetVolume). First none is
        /// let above full scale at its own loudest sample; then, if together they come over the knee, all four are
        /// turned down by the same factor. Returns what they come to together.
        /// </summary>
        internal static float Limit(ref float local, ref float interior, ref float light, ref float heavy)
        {
            // (A gain that is not a number is nothing: left in, it would make the sum no number and so all four gains.)
            local = Math.Min(Real(local), 1f / LocalPeak);
            interior = Math.Min(Real(interior), 1f / InteriorPeak);
            light = Math.Min(Real(light), 1f / LightPeak);
            heavy = Math.Min(Real(heavy), 1f / HeavyPeak);
            float total = local * LocalLevel + interior * InteriorLevel + light * LightLevel + heavy * HeavyLevel;
            if (total <= Knee)
                return total;
            float allowed = Soft(total), by = allowed / total;
            local *= by;
            interior *= by;
            light *= by;
            heavy *= by;
            return allowed;
        }

        // What each side last asked for. The two are worked out in turn at every update (RainSound, then
        // LocalWeatherSound), each against the other's last figures, which move slowly.
        private static float _local, _interior, _light, _heavy;

        /// <summary>What the rain voices came to together at the last update, what was asked, and by how much they are turned down (1: not at all).</summary>
        internal static float Together { get; private set; }
        internal static float Asked { get; private set; }
        internal static float Held => Asked > Knee && Asked > 0f ? Together / Asked : 1f;

        private static void Note(float local, float interior, float light, float heavy)
        {
            Asked = Math.Min(Real(local), 1f / LocalPeak) * LocalLevel + Math.Min(Real(interior), 1f / InteriorPeak) * InteriorLevel
                + Math.Min(Real(light), 1f / LightPeak) * LightLevel + Math.Min(Real(heavy), 1f / HeavyPeak) * HeavyLevel;
        }

        /// <summary>The two general rain loops (RainSound): the gains asked for come back as the gains to set.</summary>
        internal static void Cues(ref float light, ref float heavy)
        {
            _light = Real(light);
            _heavy = Real(heavy);
            Note(_local, _interior, _light, _heavy);
            float local = _local, interior = _interior;
            Together = Limit(ref local, ref interior, ref light, ref heavy);
        }

        /// <summary>The two voices of the rain at the character's own place (LocalWeatherSound): the same.</summary>
        internal static void Local(ref float local, ref float interior)
        {
            _local = Real(local);
            _interior = Real(interior);
            Note(_local, _interior, _light, _heavy);
            float light = _light, heavy = _heavy;
            Together = Limit(ref local, ref interior, ref light, ref heavy);
        }

        /// <summary>For the status page: put together only when it is asked for.</summary>
        internal static string Status
        {
            get
            {
                var c = System.Globalization.CultureInfo.InvariantCulture;
                return "Sound guard: rain voices together " + Together.ToString("0.00", c) + " of " + Ceiling.ToString("0.00", c)
                    + (Held < 0.999f ? " (asked " + Asked.ToString("0.00", c) + ", turned down to " + (Held * 100f).ToString("0", c) + "%)" : " (not turned down)")
                    + "; voices of our own " + LocalWeatherSound.Voices + ", thunder " + ThunderVoice.Count
                    + "; RSP filter watch " + (Watching ? "on, set right " + SetRight + (SetRight > 0 ? " (last " + Last + ")" : "") : "off (RSP not found)") + ".";
            }
        }
    }
}
