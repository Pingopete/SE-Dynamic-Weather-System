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
    // One local, non-positional voice on the same effects bus as thunder.
    // The noise stays continuous across gusts. Only its gain and filter move.
    internal static class SnowSound
    {
        internal const int Rate = 48000;
        private static float[] _noise;
        private static DataStream _data;
        private static SourceVoice _voice;
        private static object _audio;
        private static XAudio2 _engine;
        private static FieldInfo _mixer;
        private static long _last, _next, _retry;
        private static float _level, _quiet, _fall, _powder, _air, _tone;
        private static bool _open, _rsp;
        public static string Status = "Snow hiss idle.";
        // Also feed the AUTO readout with the character's measurement in third person.
        private static float _atPlayer = -1f;
        internal static float AtPlayer => _atPlayer >= 0f ? _atPlayer : WeatherState.LocalSnow;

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

        private static void Start(object audio)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            _audio = audio;
            _mixer = audio.GetType().GetField("m_audioEngine", flags);
            _engine = _mixer?.GetValue(audio) as XAudio2;
            var sends = audio.GetType().GetField("m_gameAudioVoiceDesc", flags)?.GetValue(audio) as VoiceSendDescriptor[];
            if (_engine == null || _engine.IsDisposed || sends == null)
                throw new InvalidOperationException("Game effects bus unavailable.");
            if (_noise == null)
                _noise = Noise();
            _data = new DataStream(_noise.Length * sizeof(float), true, true);
            _data.WriteRange(_noise);
            _data.Position = 0;
            _voice = new SourceVoice(_engine, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2), VoiceFlags.UseFilter);
            _voice.SetOutputVoices(sends);
            _voice.SetVolume(0f);
            _voice.SubmitSourceBuffer(new AudioBuffer
            {
                Stream = _data, AudioBytes = (int)_data.Length, LoopCount = AudioBuffer.LoopInfinite
            }, null);
            _voice.Start();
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
            _open = false;
            _fall = _powder = 0f;
            if (_air <= 0.05f) return;

            if (!WeatherState.FlakesAuto)
                _fall = MathHelper.Clamp(WeatherState.FlakesHand, 0f, 1f);
            else
            {
                _fall = nearby ? WeatherState.LocalSnow : Sky.FallingSnowAt(head);
                _powder = Sky.PowderAtFeet(feet);
            }
            if (_fall + _powder <= 0.0001f || (nearby ? WeatherState.IndoorsHere : Scene.SealedAt(head)))
                return;
            _open = Visor.OpenAt(head);
            _tone = 80f * (float)Math.Pow(100.0, _air);
            _rsp = Listener.Read(now, ref _air, ref _tone);
        }

        public static void Update()
        {
            long now = Stopwatch.GetTimestamp();
            if (now < _retry) return;
            try
            {
                var person = MySession.Static?.LocalCharacter;
                var camera = MySector.MainCamera;
                var audio = VRage.Audio.MyAudio.Static;
                float setting = MathHelper.Clamp(WeatherState.SnowVolume, 0f, 2f);
                bool listen = setting > 0f && audio != null;
                if ((!listen && !WsMenu.IsOpen) || person == null || camera == null || Sandbox.MySandboxGame.IsPaused)
                {
                    Stop();
                    return;
                }
                if (_voice != null && (!listen || _audio != audio || _engine.IsDisposed || _mixer.GetValue(audio) != _engine))
                    Stop();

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
                if (!listen) return;
                float hit = _open ? Math.Min(_fall + _powder * 0.6f, 1f) : 0f;
                _level = Follow(_level, 0.075f * setting * _air * hit, dt);
                _quiet = hit > 0f ? 0f : _quiet + dt;
                if (_voice == null && _level > 0.00001f) Start(audio);
                if (_voice != null)
                {
                    if (measure && _open)
                        _voice.SetFilterParameters(new FilterParameters
                        {
                            Type = FilterType.LowPassFilter, OneOverQ = 1.4142f,
                            Frequency = (float)(2 * Math.Sin(Math.PI * MathHelper.Clamp(_tone, 30f, 8000f) / Rate))
                        }, 0);
                    _voice.SetVolume(_level);
                    if (_quiet > 2f) Stop();
                }
                if (measure && WsMenu.IsOpen)
                    Status = $"Snow hiss | falling {_fall:P0}, drift {_powder:P0}, gain {_level:F4}" + (_rsp ? " (RSP)" : "");
            }
            catch (Exception ex)
            {
                Stop();
                _retry = now + 10 * Stopwatch.Frequency;
                Status = "Snow hiss unavailable. " + ex.Message;
                Plugin.Log(Status);
            }
        }

        public static void Stop()
        {
            if (_voice != null)
            {
                try { if (!_engine.IsDisposed) _voice.DestroyVoice(); } catch { }
                try { _voice.Dispose(); } catch { }
                _voice = null;
            }
            _data?.Dispose();
            _data = null;
            _engine = null;
            _audio = null;
            _atPlayer = -1f;
            _last = _next = 0;
            _level = _quiet = 0f;
            _rsp = false;
            Status = "Snow hiss idle.";
        }
    }
}
