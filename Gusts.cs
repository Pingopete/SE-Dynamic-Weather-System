using System;
using System.Diagnostics;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    // One moving wind field, in metres in the world's axes. The renderer takes
    // one step per frame. Camera motion only changes where we sample the field.
    // It has three sizes, 128 m, 32 m and pockets of about 10 m, and there is no
    // other wind near the ground: whatever the wind moves asks here for its place.
    internal static class Gusts
    {
        public const double Wrap = 4096.0;
        private static readonly object Gate = new object();
        private static Vector3D _drift;
        private static double _clock, _elapsed;
        private static long _planet;
        private static bool _modelClock;
        private static long _last;

        /// <summary>How strong the gusts are: the wind goes between 1 - this and 1 + this times its steady speed.</summary>
        public static float Strength;

        /// <summary>How gusty the weather here makes it, before the setting: 0.1 on a calm settled day, up to 1 under heavy rain.</summary>
        public static float Natural;

        /// <summary>The gust at the camera just now, -1 (a lull) to 1 (a gust).</summary>
        public static float Here;

        // The smallest gusts, which ride on the other two sizes: Shaders/GustsSmall.hlsli. A new one each frame, so that whoever asks on another thread has all of it from one moment.
        private sealed class Pockets
        {
            public Vector3D Air;            // where the camera is in the moving air, metres (not brought into the repeat)
            public Vector3 From;            // where it is in the pockets' noise, metres, brought into 4096
            public Vector3 Along, Up;       // which way the wind blows, level; and up
            public float Ride;              // how much they add: 0 none
        }

        private static readonly Pockets None = new Pockets();
        private static Pockets _pockets = None;
        private static Vector3D _pocketsAt, _pocketsCamera;
        private const float RideEach = 0.475f;

        /// <summary>Whether there are any of the smallest gusts.</summary>
        internal static bool SmallOn => Volatile.Read(ref _pockets).Ride > 0f;

        /// <summary>How strong they are: 1 as usual (the slider at 1), 1.5 at the most.</summary>
        internal static float SmallShare => Volatile.Read(ref _pockets).Ride / RideEach;

        /// <summary>For the shaders: gustSmall, gustAlong and gustUp.</summary>
        internal static Vector4 SmallHere { get { Pockets p = Volatile.Read(ref _pockets); return new Vector4(p.From, p.Ride); } }
        internal static Vector4 SmallAlong => new Vector4(Volatile.Read(ref _pockets).Along, 0f);
        internal static Vector4 SmallUp => new Vector4(Volatile.Read(ref _pockets).Up, 0f);

        // From twice as much as usual on by half as much: what they add has to be taken off the larger gusts, or the wind and the rain would be stronger on the mean.
        private static float RideOf(float set)
        {
            set = MathHelper.Clamp(set, 0f, 2f);
            return RideEach * (set <= 1f ? set : 0.5f + 0.5f * set);
        }

        // A way from the camera as the pockets' noise has it: the same at every height, drawn out along the wind.
        private static Vector3D Laid(Vector3D way, Vector3 along, Vector3 up)
        {
            double ahead = Vector3D.Dot(way, along);
            return way - (Vector3D)up * Vector3D.Dot(way, up) + ((Vector3D)up * 0.4 - (Vector3D)along * 0.55) * ahead;
        }

        // Called within the gate. `gone`: how far the air has gone since the last, metres.
        private static void Carry(Vector3 wind, Vector3 up, Vector3D gone, double seconds, Vector3D camera, float set)
        {
            Vector3 level = wind - up * Vector3.Dot(wind, up);
            float speed = level.Length();
            Vector3 along = speed > 0.01f ? level / speed : Vector3.Zero;
            // (The camera's own step and the air's, laid out; and besides, the noise is gone through from below to above: that is what changes each pocket as it goes, all of it in some six seconds in a fresh wind.)
            Vector3D step = camera - _pocketsCamera;
            if (step.LengthSquared() < 1e8)
                _pocketsAt += Laid(step - gone, along, up) + (Vector3D)up * ((0.15 * speed + 0.1) * seconds);
            _pocketsCamera = camera;
            _pocketsAt = new Vector3D(Folded(_pocketsAt.X), Folded(_pocketsAt.Y), Folded(_pocketsAt.Z));
            Volatile.Write(ref _pockets, new Pockets { Air = camera - _drift, From = (Vector3)_pocketsAt, Along = along, Up = up, Ride = RideOf(set) });
        }

        // How much of a small gust the grass has bent to before it is past: it takes a third of a second to lie over, and a pocket and the lull after it (26 m) go by in three seconds in a fresh wind, in one in a gale.
        internal static float Bends(float wind)
        {
            float quick = 6.2831853f / 26f * wind * 0.35f;
            return 1f / (float)Math.Sqrt(1f + quick * quick);
        }

        private static double Folded(double value) => value - Math.Floor(value / Wrap) * Wrap;

        /// <summary>For the checks: the smallest gusts as they are for a camera there, with the pattern carried so far (Put) by a steady wind that has blown for so long. 0: none. `goes`: false where the camera is taken through the air instead.</summary>
        internal static void PutSmall(Vector3D camera, Vector3 wind, Vector3 up, double seconds, float set, bool goes = true)
        {
            lock (Gate)
            {
                if (set <= 0f)
                {
                    Volatile.Write(ref _pockets, None);
                    return;
                }

                Vector3 along = Vector3.Normalize(wind - up * Vector3.Dot(wind, up));
                _pocketsAt = Laid(camera, along, up);
                _pocketsCamera = camera;
                Carry(wind, up, goes ? (Vector3D)wind * seconds : Vector3D.Zero, seconds, camera, set);
            }
        }

        // The pockets' noise at a place of the moving air, brought into the repeat.
        private static float Pocket(Pockets on, Vector3 p)
        {
            double x = p.X - on.Air.X, y = p.Y - on.Air.Y, z = p.Z - on.Air.Z;
            var way = new Vector3D(x - Math.Round(x / Wrap) * Wrap, y - Math.Round(y / Wrap) * Wrap, z - Math.Round(z / Wrap) * Wrap);
            return Noise((Vector3)(on.From + Laid(way, on.Along, on.Up)) / 8f, 512);
        }

        // WsGustRide in GustsSmall.hlsli.
        private static float Ride(float signal, float pocket, float ride)
        {
            float small = MathHelper.Clamp((pocket - 0.5f) * 3.2f, -1f, 1f);
            return MathHelper.Clamp((1f - 0.93f * ride * ride * ride) * signal + ride * (1f + signal) * small + 0.017f * ride, -1f, 1f);
        }

        public static void Update(Vector3 wind, Vector3D camera)
        {
            long now = Stopwatch.GetTimestamp();
            bool model = Conditions.TryClock(now, out long planet, out double clock);
            double seconds = 0.0;
            if (model && _modelClock && planet == _planet)
                seconds = Math.Max(0.0, clock - _clock);
            else if (!model && !_modelClock && _last != 0)
                seconds = (now - _last) / (double)Stopwatch.Frequency * WeatherState.SpeedNow;
            _last = now;
            _modelClock = model;
            _clock = clock;
            _planet = planet;
            Natural = Forcing(Planets.AirHere, Sky.NewHere);
            lock (Gate)
            {
                if (seconds > 0.0 && seconds < double.PositiveInfinity && wind.LengthSquared() < float.PositiveInfinity && !WeatherState.Held)
                {
                    _drift += (Vector3D)wind * seconds;
                    _elapsed += seconds;
                }
                else
                    seconds = 0.0;
                Carry(wind, WeatherState.Up, (Vector3D)wind * seconds, seconds, camera, WeatherState.SmallGusts);
                Strength = MathHelper.Clamp(WeatherState.Gustiness, 0f, 2f) * Natural;
            }
            Here = Strength > 0f ? LocalSignal(Wrapped(camera - _drift, Wrap), WeatherState.WindGain) : 0f;
        }

        // The physical rain rate precedes the visual curtain, density and
        // gust controls. A darker rain sheet cannot strengthen its own wind.
        internal static float Forcing(bool air, Sky.HereNew here)
        {
            if (!air)
                return 0f;
            if (here == null && !(WeatherState.SkyModel && WeatherMap.HereValid))
                return 0.35f;

            float rising = here?.Rising ?? WeatherMap.HereRising;
            float rain = here?.GroundRain ?? WeatherMap.HereRain;
            return MathHelper.Clamp(0.1f + 0.25f * MathHelper.Clamp(rising, 0f, 1f)
                + 0.5f * MathHelper.Clamp(rain * 3f, 0f, 1f) + 0.6f * (here?.Outflow ?? 0f), 0f, 1f);
        }

        /// <summary>For the checks: the pattern has been carried so far, and the gusts are so strong.</summary>
        internal static void Put(Vector3D drift, float strength)
        {
            lock (Gate)
            {
                _drift = drift;
                Strength = strength;
            }
        }

        /// <summary>The whole field as it is at one moment, for what has to know later how it blew then (a drop that a gust has shaken off an edge): how far the air had gone is not enough, the smallest gusts change as they go.</summary>
        internal struct Moment
        {
            internal Vector3D Gone;
            internal float Strength;
            internal object Small;
        }

        internal static Moment Now()
        {
            lock (Gate)
                return new Moment { Gone = _drift, Strength = Strength, Small = Volatile.Read(ref _pockets) };
        }

        internal static float Then(in Moment moment, Vector3D place)
        {
            Vector3 p = Wrapped(place - moment.Gone, Wrap);
            var on = moment.Small as Pockets;
            return on != null && on.Ride > 0f ? Ride(SignalWithout(p), Pocket(on, p), on.Ride) : SignalWithout(p);
        }

        // Rain also samples this on the game thread. Copy the three doubles together.
        public static float At(Vector3D place)
        {
            Vector3D drift;
            lock (Gate)
                drift = _drift;
            return Signal(Wrapped(place - drift, Wrap));
        }

        // The ground worker follows the same displacement as grass and billows,
        // including pauses and wind changes between successive ground updates.
        internal static Vector3D Travel(out double seconds, out float strength)
        {
            lock (Gate)
            {
                strength = Strength;
                seconds = _elapsed;
                return _drift;
            }
        }

        public static float Speed(float steady, float signal) => Speed(steady, signal, Strength);
        internal static float Speed(float steady, float signal, float strength) => steady * Math.Max(0.1f, 1f + strength * signal);

        // Match WsGustSignal in Gusts.hlsli. Only the material uses the
        // smaller 16 m and 4 m billows. They never add force to the wind.
        // (With the smallest gusts on, those take the place of the 16 m ones: DriftBillow in the sky's text.)
        internal static float Billow(Vector3 p)
        {
            Pockets on = Volatile.Read(ref _pockets);
            float share = MathHelper.Clamp(on.Ride / RideEach, 0f, 1f), large = share < 1f ? Noise(p / 16f, 256) : 0f;
            if (share > 0f)
                large = MathHelper.Lerp(large, Pocket(on, p), share) - 0.08f * share;
            return 0.62f * large + 0.38f * Noise(p / 4f, 1024);
        }

        /// <summary>For the checks: with so much of the smallest size (`fine` in WsGustAll), and the billows as they were without any.</summary>
        internal static float Mixed(Vector3D place, float fine)
        {
            Vector3 p = Wrapped(place - Travel(out _, out _), Wrap);
            return MathHelper.Lerp(SignalWithout(p), Signal(p), fine);
        }

        internal static float BillowWithout(Vector3 p) => 0.62f * Noise(p / 16f, 256) + 0.38f * Noise(p / 4f, 1024);

        internal static float Signal(Vector3 p) => LocalSignal(p, 0f);

        // At exposed crests, give the short gusts more weight. Same moving
        // features and same two noise evaluations, more frequent peaks.
        internal static float LocalSignal(Vector3 p, float gain)
        {
            float signal = SignalWithout(p, gain);
            Pockets on = Volatile.Read(ref _pockets);
            return on.Ride > 0f ? Ride(signal, Pocket(on, p), on.Ride) : signal;
        }

        // The two larger sizes alone.
        internal static float SignalWithout(Vector3 p, float gain = 0f)
        {
            float broad = Noise(p / 128f, Broad), fine = Noise(p / 32f, Fine);
            float field = 0.6f * broad + 0.4f * fine + 0.8f * Math.Max(gain, 0f) * (fine - broad);
            return MathHelper.Clamp((field - 0.5f) * 3f, -1f, 1f);
        }

        /// <summary>How far the air has gone, each part brought into 0 to `wrap` metres (the noise repeats over that).</summary>
        public static Vector3 DriftWrapped(double wrap)
        {
            return Wrapped(_drift, wrap);
        }

        public static Vector3 Wrapped(Vector3D value, double wrap)
        {
            return new Vector3(
                (float)(value.X - Math.Floor(value.X / wrap) * wrap),
                (float)(value.Y - Math.Floor(value.Y / wrap) * wrap),
                (float)(value.Z - Math.Floor(value.Z / wrap) * wrap));
        }

        /// <summary>
        /// What the grass shader is to take off a blade's place (which it has from the camera, with the camera's own place
        /// brought into `cameraWrap` metres added on) to get where that blade is in the gusty air: so far has the air gone,
        /// less the camera's place, plus the camera's place as the shader has it. Brought into the pattern's own repeat.
        /// </summary>
        public static Vector3 DriftFor(Vector3D camera, double cameraWrap)
        {
            Vector3 wrapped = Wrapped(camera, cameraWrap);
            return Wrapped(_drift - camera + (Vector3D)wrapped, Wrap);
        }

        public static float Noise(Vector3 p, int period)
        {
            int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y), z = (int)Math.Floor(p.Z);
            float fx = p.X - x, fy = p.Y - y, fz = p.Z - z;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            fz = fz * fz * (3f - 2f * fz);
            float a = MathHelper.Lerp(Hash(x, y, z, period), Hash(x + 1, y, z, period), fx);
            float b = MathHelper.Lerp(Hash(x, y + 1, z, period), Hash(x + 1, y + 1, z, period), fx);
            float c = MathHelper.Lerp(Hash(x, y, z + 1, period), Hash(x + 1, y, z + 1, period), fx);
            float d = MathHelper.Lerp(Hash(x, y + 1, z + 1, period), Hash(x + 1, y + 1, z + 1, period), fx);
            return MathHelper.Lerp(MathHelper.Lerp(a, b, fy), MathHelper.Lerp(c, d, fy), fz);
        }

        /// <summary>How many places the two noises of the signal have before they repeat.</summary>
        internal const int Broad = 32, Fine = 128;

        /// <summary>Every throw of the dice of one of them, as the card is given it (CloudDrawNear.cs, Dice): x quickest, then y. Hash is this over 65,535.</summary>
        internal static ushort[] Throws(int period)
        {
            var all = new ushort[period * period * period];
            for (int n = 0; n < all.Length; n++)
                all[n] = (ushort)(Hash(n % period, n / period % period, n / period / period, period) * 65535f + 0.5f);
            return all;
        }

        private static float Hash(int x, int y, int z, int period)
        {
            unchecked
            {
                // All four noise periods are powers of two.
                uint mask = (uint)period - 1;
                uint ux = (uint)x & mask, uy = (uint)y & mask, uz = (uint)z & mask;
                uint h = ux * 374761393u + uy * 668265263u + uz * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
            }
        }
    }
}
