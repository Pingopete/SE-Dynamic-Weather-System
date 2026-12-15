using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The wind close to the camera is not one steady flow. It comes in gusts: patches of faster
    /// and slower air some tens of metres across, carried along by the wind itself, so that a gust
    /// is seen coming, passes over and goes on downwind. This is that pattern: one function of
    /// place and time that everything near the camera reads, so that the grass, the water running
    /// on surfaces and the falling rain all answer to the same gust at the same moment.
    ///
    /// The pattern is smooth noise fixed in the air; the air is moved by the wind (Drift is how far
    /// it has gone). How strong the gusts are against the steady wind (Strength) goes by the
    /// weather: slight in settled air, strong under rain, where falling rain drags air down with it
    /// and it spreads out along the ground.
    ///
    /// The grass shader and the sky shader work out the same noise for themselves (Random.hlsli as
    /// patched by ShaderOverride, and Sky.cs): the three must be kept alike.
    /// </summary>
    internal static class Gusts
    {
        /// <summary>How far the air has been carried, metres, never wrapped.</summary>
        private static Vector3D _drift;
        private static long _last;

        /// <summary>How strong the gusts are: the wind goes between 1 - this and 1 + this times its steady speed.</summary>
        public static float Strength;

        /// <summary>How gusty the weather here makes it, before the setting: 0.1 on a calm settled day, up to 1 under heavy rain.</summary>
        public static float Natural;

        /// <summary>The gust at the camera just now, -1 (a lull) to 1 (a gust).</summary>
        public static float Here;

        /// <summary>The same without its smallest patches: the swell of the gust, which is what is heard. -1 to 1.</summary>
        public static float HereBroad;

        /// <summary>Carries the air on by the steady wind (m/s), and works out the gust at the camera.</summary>
        public static void Update(Vector3 wind, Vector3D camera)
        {
            long now = Stopwatch.GetTimestamp();
            float dt = _last == 0 ? 0f : Math.Min((now - _last) / (float)Stopwatch.Frequency, 0.1f);
            _last = now;
            if (WeatherState.Held)
                dt = 0f;        // (the game is paused and the weather held: the gusts stand where they are)
            if (wind.X == wind.X && wind.Y == wind.Y && wind.Z == wind.Z)
                _drift += (Vector3D)(wind * dt);

            // How gusty it is comes of the weather here, and the setting only scales it:
            //   a little always (air over ground is never quite steady), the least on a calm settled day;
            //   more where the air is rising (warm ground sending up bubbles of air stirs the wind near it);
            //   more where air is being drawn towards rising air or blown out from under rain;
            //   most under rain itself, where the air the rain drags down strikes the ground.
            // With the new weather the last two are told apart: it is the rain here, and the edge of a storm's cold air where that is
            // going over, which comes before the rain and is the hardest gust of all.
            Natural = 0.1f;
            Sky.HereNew here = Sky.NewHere;
            if (!Planets.AirHere)
            {
                Natural = 0f;           // no air, no gusts
            }
            else if (here != null)
            {
                Natural = MathHelper.Clamp(0.1f
                    + 0.25f * MathHelper.Clamp(here.Rising, 0f, 1f)
                    + 0.5f * MathHelper.Clamp(WeatherState.RainHere * 3f, 0f, 1f)
                    + 0.6f * here.Outflow, 0f, 1f);
            }
            else if (WeatherState.SkyModel && WeatherMap.HereValid)
            {
                Natural = MathHelper.Clamp(0.1f
                    + 0.25f * MathHelper.Clamp(WeatherMap.HereRising, 0f, 1f)
                    + 0.3f * MathHelper.Clamp(WeatherMap.HereDrawn / 8f, 0f, 1f)
                    + 0.5f * MathHelper.Clamp(Math.Max(WeatherMap.HereRain, WeatherState.RainHere) * 3f, 0f, 1f), 0f, 1f);
            }
            else
            {
                Natural = 0.35f;        // no weather model to say: a middling gustiness
            }

            Strength = MathHelper.Clamp(WeatherState.Gustiness, 0f, 2f) * Natural;
            Vector3 at = Wrapped(camera, Wrap) - DriftWrapped(Wrap);
            Here = Near(at) * 2f - 1f;
            HereBroad = (0.5f * Noise(at / 128f, 8) + 0.35f * Noise(at / 32f, 32)) / 0.85f * 2f - 1f;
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

        /// <summary>The pattern repeats over this many metres.</summary>
        public const double Wrap = 1024.0;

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

        /// <summary>
        /// The pattern near the ground, 0 to 1: gusts some 128 m across, with patches of 32 m on them and ripples of 8 m on
        /// those. Repeats every 1024 m. (It was patches of 32 m and 8 m only, repeating every 256 m. In a fresh wind those
        /// went by in a second or less, too quick for a gust to be felt as one, and the whole pattern came round again
        /// every eight seconds or so.)
        /// </summary>
        public static float Near(Vector3 p)
        {
            return 0.5f * Noise(p / 128f, 8) + 0.35f * Noise(p / 32f, 32) + 0.15f * Noise(p / 8f, 128);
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

        private static float Hash(int x, int y, int z, int period)
        {
            unchecked
            {
                uint ux = (uint)(((x % period) + period) % period), uy = (uint)(((y % period) + period) % period), uz = (uint)(((z % period) + period) % period);
                uint h = ux * 374761393u + uy * 668265263u + uz * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
            }
        }
    }
}
