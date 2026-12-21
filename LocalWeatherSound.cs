using System;
using System.Diagnostics;
using System.Reflection;
using Sandbox.Game.World;
using DataStream = SharpDX.DataStream;
using SharpDX.Multimedia;
using SharpDX.XAudio2;
using VRageMath;

namespace WeatherSurfaces
{
    // Character exposure is shared by falling rain, snow and blowing powder.
    // RainSound handles the game's broader camera-based rain ambience.
    internal static class LocalWeatherSound
    {
        internal const int Rate = 48000;
        private static readonly Loop Snow = new Loop(false);
        private static readonly Loop Rain = new Loop(true);
        private static long _last, _next, _retry;
        private static float _fall, _powder, _rain, _air, _tone;
        private static bool _open, _rsp;
        public static string Status = "Local precipitation idle.";
        private static float _atPlayer = -1f;
        internal static float SnowAtPlayer => _atPlayer >= 0f ? _atPlayer : WeatherState.LocalSnow;

        internal static float[] Noise()
        {
            // Independent left/right samples. White noise has no phase to
            // match at the loop boundary. Remove DC per channel.
            var random = new Random(21777);
            var wave = new float[Rate * 2 * 2];
            for (int side = 0; side < 2; side++)
            {
                double sum = 0;
                for (int n = side; n < wave.Length; n += 2)
                    sum += wave[n] = (float)(random.NextDouble() * 2.0 - 1.0);
                float mean = (float)(sum * 2 / wave.Length);
                for (int n = side; n < wave.Length; n += 2)
                    wave[n] -= mean;
            }
            return wave;
        }

        internal static float Follow(float level, float target, float seconds) =>
            level + (target - level) * (1f - (float)Math.Exp(-seconds / (target > level ? 0.035f : 0.095f)));

        // Embedded in the byte-loaded logic image, so the recording travels
        // with a hot reload and never needs a path to the source recording.
        internal static DataStream Recording()
        {
            using (var file = typeof(LocalWeatherSound).Assembly.GetManifestResourceStream("RainLocal.wav"))
            using (var wave = new SoundStream(file ?? throw new InvalidOperationException("Missing local rain recording.")))
            {
                if (wave.Format.Encoding != WaveFormatEncoding.Pcm || wave.Format.SampleRate != Rate ||
                    wave.Format.Channels != 2 || wave.Format.BitsPerSample != 16)
                    throw new InvalidOperationException("Expected 48 kHz stereo PCM16 rain.");
                return wave.ToDataStream();
            }
        }

        // Independent looping voices on the game's effects bus. Keep the
        // buffer through brief lulls, changing only the gain and filter.
        private sealed class Loop
        {
            private readonly bool _rain;
            private DataStream _data;
            private SourceVoice _voice;
            private object _audio;
            private XAudio2 _engine;
            private FieldInfo _mixer;
            private long _retry;
            private float _quiet;
            internal float Level { get; private set; }

            internal Loop(bool rain) { _rain = rain; }

            private void Start(object audio)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                _audio = audio;
                _mixer = audio.GetType().GetField("m_audioEngine", flags);
                _engine = _mixer?.GetValue(audio) as XAudio2;
                var sends = audio.GetType().GetField("m_gameAudioVoiceDesc", flags)?.GetValue(audio) as VoiceSendDescriptor[];
                if (_engine == null || _engine.IsDisposed || sends == null)
                    throw new InvalidOperationException("Game effects bus unavailable.");

                if (_data == null)
                {
                    if (_rain)
                        _data = Recording();
                    else
                    {
                        var noise = Noise();
                        _data = new DataStream(noise.Length * sizeof(float), true, true);
                        _data.WriteRange(noise);
                    }
                }
                _data.Position = 0;
                var format = _rain ? new WaveFormat(Rate, 16, 2) : WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
                _voice = new SourceVoice(_engine, format, VoiceFlags.UseFilter);
                _voice.SetOutputVoices(sends);
                _voice.SetVolume(0f);
                _voice.SubmitSourceBuffer(new AudioBuffer
                {
                    Stream = _data, AudioBytes = (int)_data.Length, LoopCount = AudioBuffer.LoopInfinite
                }, null);
                _voice.Start();
            }

            internal void Update(object audio, long now, float target, float dt, bool refresh)
            {
                if (now < _retry) return;
                try
                {
                    if (_voice != null && (_audio != audio || _engine.IsDisposed || _mixer.GetValue(audio) != _engine))
                        Stop();
                    Level = Follow(Level, target, dt);
                    _quiet = target > 0f ? 0f : _quiet + dt;
                    if (_voice == null)
                    {
                        if (Level <= 0.00001f) return;
                        Start(audio);
                        refresh = true;
                    }
                    if (refresh && _open)
                        _voice.SetFilterParameters(new FilterParameters
                        {
                            Type = FilterType.LowPassFilter, OneOverQ = 1.4142f,
                            Frequency = (float)(2 * Math.Sin(Math.PI * MathHelper.Clamp(_tone, 30f, 8000f) / Rate))
                        }, 0);
                    _voice.SetVolume(Level);
                    if (_quiet > 2f) ReleaseVoice();
                }
                catch (Exception ex)
                {
                    Stop();
                    _retry = now + 10 * Stopwatch.Frequency;
                    Plugin.Log((_rain ? "Local rain" : "Snow hiss") + " unavailable. " + ex.Message);
                }
            }

            private void ReleaseVoice()
            {
                if (_voice != null)
                {
                    try { if (!_engine.IsDisposed) _voice.DestroyVoice(); } catch { }
                    try { _voice.Dispose(); } catch { }
                    _voice = null;
                }
                _engine = null;
                _audio = null;
                Level = _quiet = 0f;
            }

            internal void Stop()
            {
                ReleaseVoice();
                _data?.Dispose();
                _data = null;
            }
        }

        // A raw source voice does not pass through RSP's cue hooks. Consult
        // its read-only listener sample and its pressure curves when present.
        // No compile/load dependency and no change to the main game mixer.
        private static class Listener
        {
            private static MethodInfo _read, _levelAt, _cutoffAt;
            private static FieldInfo _pressure, _muffling, _available;
            private static PropertyInfo _settings, _enabled, _environment, _clear;
            private static readonly object[] Sample = new object[1];
            private static long _lookAgain;

            private static void Find()
            {
                const string root = "RealisticSoundPlus.AudioEngineV2.";
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = assemblies.Length - 1; i >= 0; i--)
                {
                    var a = assemblies[i];
                    if (a.IsDynamic) continue;
                    var read = a.GetType(root + "V2PlayerEnvironmentTelemetry")?.GetMethod("TryGetLatest");
                    var sample = a.GetType(root + "V2PlayerEnvironmentSample");
                    var curves = a.GetType(root + "V2AirPressure");
                    var settings = a.GetType("RealisticSoundPlus.SettingsManager")?.GetProperty("Current");
                    if (read == null || sample == null || curves == null || settings == null) continue;
                    _levelAt = curves.GetMethod("Level");
                    _cutoffAt = curves.GetMethod("ToneCutoff");
                    _pressure = sample.GetField("LocalAtmosphere");
                    _available = sample.GetField("PlanetEnvironmentAvailable");
                    _muffling = sample.GetField("FinalMuffling");
                    _settings = settings;
                    _enabled = settings.PropertyType.GetProperty("PlayerFilterEnabled");
                    _environment = settings.PropertyType.GetProperty("PlayerFilterEnvironmentEnabled");
                    _clear = settings.PropertyType.GetProperty("Filter2Frequency");
                    if (_pressure != null && _levelAt != null && _cutoffAt != null)
                        _read = read;
                    return;
                }
            }

            internal static bool Read(long now, ref float level, ref float tone)
            {
                if (now < _lookAgain) return false;
                try
                {
                    if (_read == null)
                    {
                        _lookAgain = now + 10 * Stopwatch.Frequency;
                        Find();
                        if (_read == null) return false;
                        _lookAgain = 0;
                    }
                    if (!(bool)_read.Invoke(null, Sample)) return false;
                    object settings = _settings.GetValue(null);
                    if (settings == null || _enabled?.GetValue(settings) is false ||
                        _environment?.GetValue(settings) is false || _available?.GetValue(Sample[0]) is false)
                        return false;
                    float p = MathHelper.Clamp((float)_pressure.GetValue(Sample[0]), 0f, 1f);
                    float dull = MathHelper.Clamp((float)(_muffling?.GetValue(Sample[0]) ?? 0f), 0f, 1f);
                    float clear = (float)(_clear?.GetValue(settings) ?? 8000f);
                    float scale = (float)_levelAt.Invoke(null, new[] { (object)p, settings });
                    float hz = (float)_cutoffAt.Invoke(null, new[] { (object)p, clear, settings });
                    if (!(scale >= 0f && scale <= 1f && hz > 0f && hz < Rate && dull >= 0f)) return false;
                    level = scale * (1f - 0.7f * dull);
                    tone = hz * (1f - 0.8f * dull);
                    return true;
                }
                catch
                {
                    _read = null;
                    _lookAgain = now + 30 * Stopwatch.Frequency;
                    return false;
                }
            }
        }

        private static void Measure(long now, Vector3D head, Vector3D feet, Vector3D camera)
        {
            bool nearby = Vector3D.DistanceSquared(head, camera) <= 4.0;
            _air = nearby ? WeatherState.WeatherAir : MathHelper.Clamp(Planets.Now.Sky?.Planet?.GetAirDensity(head) ?? 0f, 0f, 1f);
            _open = _rsp = false;
            _fall = _powder = _rain = 0f;
            if (_air <= 0.05f) return;

            if (nearby)
            {
                _fall = WeatherState.LocalSnow;
                _rain = WeatherState.LocalRain;
            }
            else
                Sky.FallingAt(head, out _rain, out _fall);

            if (!WeatherState.FlakesAuto)
            {
                _fall = MathHelper.Clamp(WeatherState.FlakesHand, 0f, 1f);
                _rain = 0f;
            }
            else
            {
                _powder = Sky.PowderAtFeet(feet);
                if (!WeatherState.DropsAuto)
                {
                    _rain = MathHelper.Clamp(WeatherState.DropsHand, 0f, 1f);
                    _fall = 0f;
                }
            }
            if (_rain + _fall + _powder <= 0.0001f || (nearby ? WeatherState.IndoorsHere : Scene.SealedAt(head)))
                return;
            _open = Visor.OpenAt(head);
            _tone = 80f * (float)Math.Pow(100.0, _air);
            _rsp = Listener.Read(now, ref _air, ref _tone);
        }

        internal static float RainGain(float rate, float air, bool exposed) =>
            exposed ? 0.7f * MathHelper.Clamp(WeatherState.LocalRainVolume, 0f, 2f) * air * rate : 0f;

        public static void Update()
        {
            long now = Stopwatch.GetTimestamp();
            if (now < _retry) return;
            try
            {
                var person = MySession.Static?.LocalCharacter;
                var camera = MySector.MainCamera;
                var audio = VRage.Audio.MyAudio.Static;
                float snow = MathHelper.Clamp(WeatherState.SnowVolume, 0f, 2f);
                bool listen = (snow > 0f || WeatherState.LocalRainVolume > 0f) && audio != null;
                if ((!listen && !WsMenu.IsOpen) || person == null || camera == null || Sandbox.MySandboxGame.IsPaused)
                {
                    Stop();
                    return;
                }
                float dt = _last == 0 ? 1f / 60f : Math.Min(0.1f, (float)(now - _last) / Stopwatch.Frequency);
                _last = now;
                bool measure = now >= _next;
                if (measure)
                {
                    _next = now + Stopwatch.Frequency / 12;
                    var feet = person.PositionComp.GetPosition();
                    Measure(now, person.PositionComp.WorldAABB.Center + (VRageMath.Vector3D)person.WorldMatrix.Up * 0.6, feet, camera.Position);
                }
                _atPlayer = WeatherState.FlakesAuto ? (_open ? _fall : 0f) : -1f;
                if (audio == null)
                {
                    Snow.Stop();
                    Rain.Stop();
                    return;
                }
                float hit = _open ? Math.Min(_fall + _powder * 0.6f, 1f) : 0f;
                Snow.Update(audio, now, 0.075f * snow * _air * hit, dt, measure);
                Rain.Update(audio, now, RainGain(_rain, _air, _open), dt, measure);
                if (measure && WsMenu.IsOpen)
                    Status = $"Local rain {(_open ? _rain : 0f):P0}, gain {Rain.Level:F4} | Snow hiss {_fall:P0}, drift {_powder:P0}, gain {Snow.Level:F4}" + (_rsp ? " (RSP)" : "");
            }
            catch (Exception ex)
            {
                Stop();
                _retry = now + 10 * Stopwatch.Frequency;
                Status = "Local precipitation unavailable. " + ex.Message;
                Plugin.Log(Status);
            }
        }

        public static void Stop()
        {
            Snow.Stop();
            Rain.Stop();
            _atPlayer = -1f;
            _last = _next = 0;
            _rsp = _open = false;
            Status = "Local precipitation idle.";
        }
    }
}
