using System;
using System.Collections.Generic;
using System.Reflection;
using SharpDX;
using SharpDX.Multimedia;
using SharpDX.XAudio2;

namespace WeatherSurfaces
{
    /// <summary>
    /// Plays sound the plugin has made itself (ThunderSynth) through the game's own sound engine.
    ///
    /// The game plays sounds from its files and has no way to be handed one made on the spot. But
    /// underneath it is an ordinary mixer, and a new voice can be added to it: that is done here,
    /// and the voice is fed into the same place all the game's own effects go. So what is played is
    /// as loud as the game's sound setting makes it and is silent when the game is muted, like any
    /// other effect. It is not placed in the world by the game: where it comes from is already in
    /// the sound, worked out for each ear.
    ///
    /// The mixer and the place to feed are private to the game and are found by name. If they are
    /// not there (another version of the game), nothing is played and the caller is told, so it can
    /// fall back on the game's own thunder.
    /// </summary>
    internal static class ThunderVoice
    {
        private sealed class Playing
        {
            public SourceVoice Voice;
            public DataStream Data;
            public long Until;
        }

        private static readonly List<Playing> Live = new List<Playing>();
        private static bool _failed;

        /// <summary>Why nothing can be played, if so: for the status page.</summary>
        public static string Problem = "";

        /// <summary>How many are sounding now.</summary>
        public static int Count => Live.Count;

        /// <summary>Starts it. `samples`: left and right by turns, at ThunderSynth.Rate. False if it could not be played.</summary>
        public static bool Play(float[] samples, float volume)
        {
            if (_failed || samples == null || samples.Length < 2)
                return false;

            try
            {
                Tidy();
                if (Live.Count >= 8)
                    return true;        // (enough rolling already: this one is let go, not sounded some other way on top of them)

                object audio = VRage.Audio.MyAudio.Static;
                if (audio == null)
                    return false;

                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                Type kind = audio.GetType();
                var engine = kind.GetField("m_audioEngine", hidden)?.GetValue(audio) as XAudio2;
                var sends = kind.GetField("m_gameAudioVoiceDesc", hidden)?.GetValue(audio) as VoiceSendDescriptor[];
                if (engine == null || sends == null)
                {
                    _failed = true;
                    Problem = "the game's sound mixer was not found where it is expected";
                    Plugin.Log("Thunder: " + Problem + "; the game's own thunder is used instead.");
                    return false;
                }

                var one = new Playing();
                one.Data = new DataStream(samples.Length * sizeof(float), true, true);
                one.Data.WriteRange(samples);
                one.Data.Position = 0;
                one.Voice = new SourceVoice(engine, WaveFormat.CreateIeeeFloatWaveFormat(ThunderSynth.Rate, 2), VoiceFlags.None);
                one.Voice.SetOutputVoices(sends);
                one.Voice.SetVolume(Math.Max(0f, Math.Min(volume, 2f)));
                one.Voice.SubmitSourceBuffer(new AudioBuffer { Stream = one.Data, AudioBytes = samples.Length * sizeof(float), Flags = BufferFlags.EndOfStream }, null);
                one.Voice.Start();
                one.Until = System.Diagnostics.Stopwatch.GetTimestamp() + (long)((samples.Length / 2.0 / ThunderSynth.Rate + 1.0) * System.Diagnostics.Stopwatch.Frequency);
                Live.Add(one);
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Problem = ex.GetType().Name + ": " + ex.Message;
                Plugin.Log("Thunder: could not be played through the game's mixer (" + Problem + "); the game's own thunder is used instead.");
                return false;
            }
        }

        /// <summary>Lets go of the ones that have finished. Game thread, now and then.</summary>
        public static void Tidy()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                if (now < Live[i].Until)
                    continue;
                Drop(Live[i]);
                Live.RemoveAt(i);
            }
        }

        public static void Stop()
        {
            foreach (Playing one in Live)
                Drop(one);
            Live.Clear();
        }

        private static void Drop(Playing one)
        {
            try
            {
                one.Voice.Stop();
                one.Voice.FlushSourceBuffers();
                one.Voice.DestroyVoice();
                one.Voice.Dispose();
            }
            catch
            {
            }

            try
            {
                one.Data.Dispose();
            }
            catch
            {
            }
        }
    }
}
