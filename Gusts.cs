using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    // One moving wind field, in metres in the world's axes. The renderer takes
    // one step per frame. Camera motion only changes where we sample the field.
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
        internal static float Billow(Vector3 p) => 0.62f * Noise(p / 16f, 256) + 0.38f * Noise(p / 4f, 1024);

        internal static float Signal(Vector3 p) => LocalSignal(p, 0f);

        // At exposed crests, give the short gusts more weight. Same moving
        // features and same two noise evaluations, more frequent peaks.
        internal static float LocalSignal(Vector3 p, float gain)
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
