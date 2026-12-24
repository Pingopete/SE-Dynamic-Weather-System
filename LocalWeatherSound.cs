using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using DataStream = SharpDX.DataStream;
using SharpDX.Multimedia;
using SharpDX.XAudio2;
using VRageMath;

namespace WeatherSurfaces
{
    // Character exposure is shared by falling rain, snow and blowing powder.
    // RainSound handles the game's broader camera-based rain ambience.
    //
    // Rain at the character's own place is one sound with two voices: the
    // recording of it landing on them, and the recording of it heard from
    // under cover (a sealed room, a roof, a sealed cockpit). Both go by how
    // hard it rains outside at that place, and change places in half a second.
    // The one from under cover is in two recordings, with the echo of a large room and without: LocalWeatherSound.Inside.cs.
    internal static partial class LocalWeatherSound
    {
        internal const int Rate = 48000;
        internal const float SwitchSeconds = 0.5f;
        private static readonly Loop Snow = new Loop("Snow hiss", null, true);
        private static readonly Loop Rain = new Loop("Local rain", "RainLocal.wav", true);
        private static long _last, _next, _retry;
        private static float _fall, _powder, _rain, _air, _tone, _level, _mix;
        private static int _place;
        private static bool _open, _rsp, _seat, _room;

        /// <summary>The character sits in a sealed cockpit and the camera is with them: the general rain round the camera is heard as from indoors (RainSound).</summary>
        internal static bool InSealedSeat { get; private set; }
        public static string Status = "Local precipitation idle.";
        private static float _atPlayer = -1f;
        internal static float SnowAtPlayer => _atPlayer >= 0f ? _atPlayer : WeatherState.LocalSnow;

        /// <summary>How many voices of our own are on the game's effects bus now: never more than one for each loop (snow, local rain, and of the interior rain the one that is chosen, two while it changes over).</summary>
        internal static int Voices { get; private set; }

        private static readonly float[] Sides = new float[2];      // for SetChannelVolumes, on the game's thread alone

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
        internal static DataStream Recording() => Embedded("RainLocal.wav");

        internal static DataStream InteriorRecording() => Embedded("RainInsideWet.wav");

        internal static DataStream InteriorDryRecording() => Embedded("RainInsideDry.wav");

        internal static DataStream InteriorDry2Recording() => Embedded("RainInsideDry2.wav");

        private static DataStream Embedded(string name)
        {
            using (var file = typeof(LocalWeatherSound).Assembly.GetManifestResourceStream(name))
            using (var wave = new SoundStream(file ?? throw new InvalidOperationException("Missing recording " + name + ".")))
            {
                if (wave.Format.Encoding != WaveFormatEncoding.Pcm || wave.Format.SampleRate != Rate ||
                    wave.Format.Channels != 2 || wave.Format.BitsPerSample != 16)
                    throw new InvalidOperationException("Expected 48 kHz stereo PCM16 rain.");
                return wave.ToDataStream();
            }
        }

        // Independent looping voices on the game's effects bus. Keep the
        // buffer through brief lulls, changing only the gain and filter.
        internal sealed class Loop
        {
            private readonly string _name, _recording;
            private readonly bool _airTone;
            private DataStream _data;
            private Task<DataStream> _reading;      // (a loop of a minute is eleven megabytes: read off the game's thread)
            private int _from;
            private SourceVoice _voice;
            private object _audio;
            private XAudio2 _engine;
            private FieldInfo _mixer;
            private long _retry;
            private float _quiet, _sideSet;
            private bool _oneSided;
            internal float Level { get; private set; }

            /// <summary>The share of the power to move to the right (above 0) or left (below), and what the low-pass's cutoff is multiplied by (RainSides). 0 and 1: as recorded.</summary>
            internal float Side, Tone = 1f;

            /// <summary>A low-pass on a voice that has none of its own (airTone), Hz; 0: none (RainNear).</summary>
            internal float Cutoff;
            private float _cutoffSet;

            /// <summary>recording: the embedded loop, or none for the made hiss. airTone: the low-pass of thin air (or of RSP's listener) is put on it while the character is out in the open.</summary>
            internal Loop(string name, string recording, bool airTone) { _name = name; _recording = recording; _airTone = airTone; }

            /// <summary>Whether the recording is there to be played; it is read beside the game, and this is asked again until it is.</summary>
            private bool Ready()
            {
                if (_data != null || _recording == null)
                    return true;
                if (_reading == null)
                {
                    string recording = _recording;
                    _reading = Task.Run(() => Embedded(recording));
                }
                if (!_reading.IsCompleted)
                    return false;
                Task<DataStream> done = _reading;
                _reading = null;
                _data = done.GetAwaiter().GetResult();      // (what went wrong in it is said here)
                return true;
            }

            /// <summary>Where it is in its recording just now, frames from the start; -1 where it does not play.</summary>
            internal int Place
            {
                get
                {
                    if (_voice == null || _data == null || _recording == null)
                        return -1;
                    try { return (int)((_from + (long)_voice.State.SamplesPlayed) % (_data.Length / 4)); }
                    catch { return -1; }
                }
            }

            /// <summary>Where it begins when it next gets a voice: at the place of the one it takes over from. -1: at its start.</summary>
            internal int Begins = -1;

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
                    var noise = Noise();
                    _data = new DataStream(noise.Length * sizeof(float), true, true);
                    _data.WriteRange(noise);
                }
                _data.Position = 0;
                var format = _recording != null ? new WaveFormat(Rate, 16, 2) : WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
                if (_voice != null)
                    throw new InvalidOperationException("This loop has a voice already.");
                _voice = new SourceVoice(_engine, format, VoiceFlags.UseFilter);
                _sideSet = _cutoffSet = 0f;
                Voices++;
                _voice.SetOutputVoices(sends);
                _voice.SetVolume(0f);
                int frames = (int)(_data.Length / format.BlockAlign);
                _from = _recording != null && Begins > 0 && Begins < frames ? Begins : 0;
                Begins = -1;
                _voice.SubmitSourceBuffer(new AudioBuffer
                {
                    Stream = _data, AudioBytes = (int)_data.Length, PlayBegin = _from, LoopBegin = 0, LoopLength = frames, LoopCount = AudioBuffer.LoopInfinite
                }, null);
                _voice.Start();
            }

            // direct: the level is already shaped (the two rain voices changing places), set it as given.
            // keep: the other voice of the pair is sounding, so this one stays where it is in its loop
            // though silent, and comes back in without starting again from its first sample.
            internal void Update(object audio, long now, float target, float dt, bool refresh, bool direct = false, bool keep = false)
            {
                if (now < _retry) return;
                try
                {
                    if (_voice != null && (_audio != audio || _engine.IsDisposed || _mixer.GetValue(audio) != _engine))
                        Stop();
                    Level = direct ? target : Follow(Level, target, dt);
                    _quiet = target > 0f || keep ? 0f : _quiet + dt;
                    if (_voice == null)
                    {
                        if (Level <= 0.00001f || !Ready()) return;
                        Start(audio);
                        refresh = true;
                    }
                    if (refresh && _open && _airTone)
                    {
                        // (Near the top of its range the engine's low-pass raises what is at half the sample rate, without
                        // end at the very corner: its Q is eased there by just enough. See SoundGuard.)
                        float frequency = SoundGuard.Frequency(MathHelper.Clamp(_tone, 30f, 8000f) * Tone, Rate);
                        _voice.SetFilterParameters(new FilterParameters
                        {
                            Type = FilterType.LowPassFilter, OneOverQ = SoundGuard.SafeOneOverQ(frequency, 1.4142f), Frequency = frequency
                        }, 0);
                    }
                    if (!_airTone && Cutoff != _cutoffSet && (Cutoff == 0f || Math.Abs(Cutoff - _cutoffSet) > 0.01f * _cutoffSet))
                    {
                        // (Wide open, as at 8000 Hz, it is what every voice begins with.)
                        float frequency = Cutoff > 0f ? SoundGuard.Frequency(Cutoff, Rate) : 1f;
                        _voice.SetFilterParameters(new FilterParameters
                        {
                            Type = FilterType.LowPassFilter, OneOverQ = InsideOneOverQ(frequency), Frequency = frequency
                        }, 0);
                        _cutoffSet = Cutoff;
                    }
                    _voice.SetVolume(Level);
                    if (Side != _sideSet && (Side == 0f || Math.Abs(Side - _sideSet) > 0.002f))
                        Balance();
                    if (_quiet > 2f) ReleaseVoice();
                }
                catch (Exception ex)
                {
                    Stop();
                    _retry = now + 10 * Stopwatch.Frequency;
                    Plugin.Log(_name + " unavailable. " + ex.Message);
                }
            }

            // The voice's own two channels, before it is sent out: whatever the speakers are, and with no word to them. A new
            // voice begins with both at 1, and nothing is set on it for as long as nothing leans.
            private void Balance()
            {
                if (_oneSided)
                    return;
                try
                {
                    RainSides.Gains(Side, out Sides[0], out Sides[1]);
                    _voice.SetChannelVolumes(2, Sides, 0);
                    _sideSet = Side;
                }
                catch (Exception ex)
                {
                    _oneSided = true;       // (the sound itself goes on)
                    Plugin.Log(_name + " cannot be heard by side. " + ex.Message);
                }
            }

            private void ReleaseVoice()
            {
                if (_voice != null)
                {
                    try { if (!_engine.IsDisposed) _voice.DestroyVoice(); } catch { }
                    try { _voice.Dispose(); } catch { }
                    _voice = null;
                    Voices--;
                }
                _engine = null;
                _audio = null;
                Level = _quiet = 0f;
            }

            internal void Stop()
            {
                ReleaseVoice();
                _reading?.ContinueWith(late => late.Result?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
                _reading = null;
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

            /// <summary>How much RSP says the walls round the listener muffle, by the last Read; and what it leaves of the level of our own voices for that.</summary>
            internal static float Dull { get; private set; }
            internal static float Leaves(float dull) => 1f - 0.7f * dull;

            internal static bool Read(long now, ref float level, ref float tone)
            {
                Dull = 0f;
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
                    Dull = dull;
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

        // A seat that keeps the weather off whoever sits in it. Two things are asked of the block's definition,
        // both the game's own: it can fly the ship (EnableShipControl: passenger seats, benches and the like are
        // left to the roof over them), and it is closed (IsPressurized: what the game's own weather goes by to stop
        // its rain round a pilot, MySectorWeatherComponent.m_insideClosedCockpit, and the suit to breathe the
        // cockpit's air).
        internal static bool SeatKeepsOut(bool fliesShip, bool pressurized) => fliesShip && pressurized;

        private static Vector3D Head(MyCharacter person) => person.PositionComp.WorldAABB.Center + (Vector3D)person.WorldMatrix.Up * 0.6;

        private static bool SealedSeat(MyCharacter person)
        {
            var seat = (person.Parent as MyCockpit)?.BlockDefinition;
            return seat != null && SeatKeepsOut(seat.EnableShipControl, seat.IsPressurized);
        }

        /// <summary>
        /// What the rain at the character's place is to them: 0 nothing to hear (none falls there, or there is no air
        /// to carry it), 1 it lands on them, 2 it falls there and they are out of it (a sealed room, a sealed cockpit,
        /// or something solid in its way). rate: how hard it rains outside at that place, whatever is overhead.
        /// </summary>
        internal static int Place(float rate, float air, bool sealedRoom, bool sealedSeat, bool openSky) =>
            rate <= 0.0001f || air <= 0.05f ? 0 : sealedRoom || sealedSeat || !openSky ? 2 : 1;

        private static void Measure(long now, MyCharacter person, Vector3D head, Vector3D feet, Vector3D camera)
        {
            bool nearby = Vector3D.DistanceSquared(head, camera) <= 4.0;
            _air = nearby ? WeatherState.WeatherAir : MathHelper.Clamp(Planets.Now.Sky?.Planet?.GetAirDensity(head) ?? 0f, 0f, 1f);
            _open = _rsp = _room = false;
            _place = 0;
            _fall = _powder = _rain = 0f;
            _seat = SealedSeat(person);
            InSealedSeat = _seat && nearby;
            if (_air <= 0.05f)
            {
                _even = 0f;
                return;
            }

            _room = nearby ? WeatherState.IndoorsHere : Scene.SealedAt(head);
            if (nearby)
            {
                // Snow is asked only for what lands. Rain is asked as it falls outside, roof or none:
                // under cover it is still heard.
                _fall = WeatherState.LocalSnow;
                _rain = WeatherState.RainOutside;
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
            if (_rain + _even + _fall + _powder <= 0.0001f)
                return;
            _open = !_room && !_seat && Visor.OpenAt(head);
            // (By the rain without its gusts too: in a hard lull it still rains on the roof.)
            _place = Place(Math.Max(_rain, _even), _air, _room, _seat, _open);
            RainNear.Measure(now, head, _place, _seat ? (person.Parent as MyCockpit)?.CubeGrid : null);
            _tone = 80f * (float)Math.Pow(100.0, _air);
            _rsp = Listener.Read(now, ref _air, ref _tone);
        }

        /// <summary>What the game's two rain loops (RainSound) are to be multiplied by for how near the open is, 1 in the open. RSP turns those down itself, by all it muffles.</summary>
        internal static float LoopsNear => RainNear.On ? RainNear.Rest(RainNear.Gain, 1f - Listener.Dull) : 1f;

        /// <summary>1/Q for the interior voice's low-pass: 1 wide open, where that is what the voice begins with, and soft (1.41) from some 5 kHz down.</summary>
        internal static float InsideOneOverQ(float frequency) =>
            SoundGuard.SafeOneOverQ(frequency, 1f + 0.4142f * MathHelper.Clamp((1f - frequency) * 3f, 0f, 1f));

        internal static float RainGain(float rate, float air, bool exposed) =>
            exposed ? 0.7f * MathHelper.Clamp(WeatherState.LocalRainVolume, 0f, 2f) * air * rate : 0f;

        /// <summary>The interior voice's gain under cover: the local rain's own, times the interior sound's own setting.</summary>
        internal static float InteriorGain(float rate, float air, bool covered) =>
            RainGain(rate, air, covered) * MathHelper.Clamp(WeatherState.InteriorRainVolume, 0f, 2f);

        /// <summary>
        /// One step of the two rain voices. level follows how loud the rain at the character's place is (place 1 or
        /// 2 alike; 0: it dies away). mix is whose turn it is, 0 the local voice and 1 the interior one: it crosses
        /// in SwitchSeconds either way, at equal power, with both voices sounding on the way. Nothing crosses while
        /// nothing is heard: rain that begins over a roof begins as the interior sound.
        /// </summary>
        internal static void RainMix(ref float level, ref float mix, float rate, float air, int place, float dt, out float local, out float interior) =>
            RainMixTo(ref level, ref mix, rate, air, place, 1f, dt, out local, out interior);

        /// <summary>The same; under: how far over to the interior voice it goes under cover, 1 all the way (RainNear: less of it in the mouth of an opening).</summary>
        internal static void RainMixTo(ref float level, ref float mix, float rate, float air, int place, float under, float dt, out float local, out float interior)
        {
            bool silent = level <= 0.00001f;
            level = Follow(level, RainGain(rate, air, place != 0), dt);
            if (level < 0.000001f) level = 0f;
            if (place != 0)
            {
                float to = place == 2 ? under : 0f, step = dt / SwitchSeconds;
                mix = silent ? to : mix + MathHelper.Clamp(to - mix, -step, step);
            }
            local = mix >= 1f ? 0f : level * (float)Math.Cos(mix * Math.PI / 2);
            interior = mix <= 0f ? 0f : level * MathHelper.Clamp(WeatherState.InteriorRainVolume, 0f, 2f) * (float)Math.Sin(mix * Math.PI / 2);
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
                float snow = MathHelper.Clamp(WeatherState.SnowVolume, 0f, 2f);
                bool listen = (snow > 0f || WeatherState.LocalRainVolume > 0f) && audio != null;
                if ((!listen && !WsMenu.IsOpen) || person == null || camera == null || Sandbox.MySandboxGame.IsPaused)
                {
                    Stop();
                    // The general rain (RainSound) goes by the seat whether or not the sounds here are turned up.
                    if (person != null && camera != null && !Sandbox.MySandboxGame.IsPaused)
                        InSealedSeat = SealedSeat(person) && Vector3D.DistanceSquared(Head(person), camera.Position) <= 4.0;
                    return;
                }
                float dt = _last == 0 ? 1f / 60f : Math.Min(0.1f, (float)(now - _last) / Stopwatch.Frequency);
                _last = now;
                bool measure = now >= _next;
                if (measure)
                {
                    _next = now + Stopwatch.Frequency / 12;
                    var feet = person.PositionComp.GetPosition();
                    Vector3D head = Head(person);
                    Measure(now, person, head, feet, camera.Position);
                    RainSides.Measure(now, head, _place != 0 && WeatherState.LocalRainVolume > 0f);
                }
                _atPlayer = WeatherState.FlakesAuto ? (_open ? _fall : 0f) : -1f;
                if (audio == null)
                {
                    Snow.Stop();
                    Rain.Stop();
                    StopInside();
                    return;
                }
                float hit = _open ? Math.Min(_fall + _powder * 0.6f, 1f) : 0f;
                Snow.Update(audio, now, 0.075f * snow * _air * hit, dt, measure);
                MatrixD view = camera.WorldMatrix;
                RainNear.Work(Head(person));
                RainNear.Step(dt, (Vector3)view.Right, (Vector3)view.Forward, WeatherState.RainSoundDirection);
                RainMixTo(ref _level, ref _mix, _rain, _air, _place, RainNear.Under, dt, out float local, out float interior);
                interior = InsideGain(Head(person), dt);
                if (RainNear.On)
                {
                    // (The local voice too: in the open that is 1, and on the way out of a small door it comes up with it, not at once.)
                    local *= RainNear.Gain;
                    interior *= RainNear.InPlaceOf(Listener.Leaves(Listener.Dull));
                }
                bool sounding = _level > 0f || _within > 0f;
                // (All the rain voices together under one ceiling: the sound guard allows what is set.)
                SoundGuard.Local(ref local, ref interior);
                // (And a little more of it from the side a sheet of it is on, by the way the camera looks.)
                RainSides.Step(dt, (Vector3)view.Right, (Vector3)view.Forward);
                Rain.Side = RainNear.Sides(RainSides.Shift(1f, SoundGuard.Together), SoundGuard.Together);
                Rain.Tone = RainSides.Tone;
                Rain.Update(audio, now, local, dt, measure, true, sounding);
                UpdateInside(audio, now, interior, dt, sounding);
                if (measure && WsMenu.IsOpen)
                    Status = $"Rain here {_rain:P0}: local {Rain.Level:F4}, interior {InsideLevel:F4} {_swell:+0.0;-0.0;0.0} dB with the gusts"
                        + (_place == 2 ? _seat ? " (sealed cockpit)" : _room ? " (sealed room)" : " (under cover)" : "")
                        + $", {Math.Abs(RainSides.Right):P0} to the {(RainSides.Right < 0f ? "left" : "right")}"
                        + RainNear.Status + $" | Snow hiss {_fall:P0}, drift {_powder:P0}, gain {Snow.Level:F4}" + (_rsp ? " (RSP)" : "");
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
            StopInside();
            RainSides.Stop();
            RainNear.Stop();
            float none = 0f, nothing = 0f;
            SoundGuard.Local(ref none, ref nothing);
            _atPlayer = -1f;
            _last = _next = 0;
            _level = _mix = 0f;
            _place = 0;
            _rsp = _open = _seat = _room = InSealedSeat = false;
            Status = "Local precipitation idle.";
        }
    }
}
