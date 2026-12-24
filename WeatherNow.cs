using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Sandbox.Game.World;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the new weather is doing now, in a few plain lines, for the menu under its switch: the weather where the camera is
    /// (WeatherWords), the lows and the nearest of them, the sun's day, and how the weather's own time goes by.
    ///
    /// It looks and never touches. Everything it goes by was given out whole by the thread that steps the weather.
    /// </summary>
    internal static class WeatherNow
    {
        /// <summary>How many lines there are at the most, and how many letters a line has at the most. (The menu leaves room for so many.)</summary>
        public const int Lines = 9, Wide = 118;

        private static CultureInfo Plain => CultureInfo.InvariantCulture;

        private static string _text = string.Empty;
        private static long _at;
        private static bool _failed;

        /// <summary>The lines, worked out again every half second and no oftener. Game thread.</summary>
        public static string Text()
        {
            long ticks = Stopwatch.GetTimestamp();
            if (_text.Length > 0 && ticks - _at < Stopwatch.Frequency / 2)
                return _text;
            _at = ticks;
            try
            {
                _text = Now();
            }
            catch (Exception ex)
            {
                // (It is a few lines of text. The menu goes on without them, and the log has why, once.)
                if (!_failed)
                    Plugin.Log("What the weather is doing, for the menu: " + ex);
                _failed = true;
                _text = "What the weather is doing could not be told (see the game log).";
            }

            return _text;
        }

        private static string Now()
        {
            // (Looked at, and not asked through Faults.Holds: asking is what starts a stopped part again.)
            foreach (Faults.Part part in new[] { Faults.NewModel, Faults.NewClouds })
                if (part.Stopped)
                    return Whole(new List<string> { part.Name + ": " + Faults.Says(part) });

            var said = new List<string> { WeatherWords.Line().Replace('\n', ' ') };
            PlanetFrame frame = Planets.Now;
            // (On a moon without air, or in open space, that line has said that there is no weather, and why. The planet near by has some, but its lows and its time of day are not this place's.)
            if (MySector.MainCamera == null || WeatherWords.WhyNone(frame) != null || !WeatherMap.Running)
                return Whole(said);

            WeatherMap.AtWork work = WeatherMap.Working(frame.Sky.Key);
            if (work == null)
            {
                // (It is being built up: the model's own line says how far it is.)
                said.Add(WeatherMap.Status);
                return Whole(said);
            }

            Vector3D off = MySector.MainCamera.Position - frame.Sky.Centre;
            SunClock clock = SunPath.Beside(0.0);
            said.AddRange(Say(work, (Vector3)(off / Math.Max(off.Length(), 1.0)), MySector.MainCamera.ForwardVector, clock.Path, clock.World, clock.Rate));
            return Whole(said);
        }

        // Each thing said begins on a line of its own, and there are never more lines than there is room for.
        internal static string Whole(List<string> said)
        {
            var lines = new List<string>();
            foreach (string one in said)
                lines.AddRange(WeatherWords.Wrapped(one, Wide).Split('\n'));
            if (lines.Count > Lines)
                lines.RemoveRange(Lines, lines.Count - Lines);
            return string.Join("\n", lines);
        }

        /// <summary>
        /// The lows, the sun and the weather's time, as somebody at this place has them. `way`: out from the planet's middle;
        /// `facing`: the way he looks; `world`: the world's clock, seconds; `rate`: how many times as fast as that the weather's
        /// goes. Any thread.
        /// </summary>
        public static IEnumerable<string> Say(WeatherMap.AtWork work, Vector3 way, Vector3 facing, SunPath sun, double world, double rate)
        {
            yield return Lows(work, way, facing, sun);
            yield return Sun(way, sun, world) + " " + Time(work, rate);
        }

        // (A low is born as hardly anything, and what is left of one drifts on for a while. Near by is only told of one that can be felt.)
        private const float Felt = 5f;

        private static string Lows(WeatherMap.AtWork work, Vector3 way, Vector3 facing, SunPath sun)
        {
            if (work.Lows.Length == 0)
                return "Lows (great storms): none on the planet now.";
            int nearest = -1, blowing = 0;
            for (int n = 0; n < work.Lows.Length; n++)
            {
                if (work.Lows[n].Wind < Felt)
                    continue;
                blowing++;
                if (nearest < 0 || Vector3.Dot(work.Lows[n].At, way) > Vector3.Dot(work.Lows[nearest].At, way))
                    nearest = n;
            }

            string text = "Lows (great storms): " + work.Lows.Length.ToString(Plain) + " on the planet now, " + (blowing > 0 ? blowing.ToString(Plain) : "none") + " of them blowing " + Felt.ToString("0", Plain) + " m/s or more. ";
            if (blowing == 0)
                return text.TrimEnd();

            WeatherMap.LowSeen low = work.Lows[nearest];
            var compass = new WeatherCompass(way, sun);
            float far = (float)Math.Acos(MathHelper.Clamp(Vector3.Dot(low.At, compass.Up), -1f, 1f)) * work.Radius;
            if (far < 0.5f * low.Reach)
            {
                text += "The middle of one of those is over you";
            }
            else
            {
                Vector3 along = Vector3.Normalize(low.At - compass.Up * Vector3.Dot(low.At, compass.Up));
                string side = compass.Side(along, facing);
                text += "The nearest of those is " + Kilometres(far) + " to the " + compass.Name(along) + (side.Length > 0 ? " (" + side + ")" : string.Empty);
            }

            return text + "; it blows at up to " + low.Wind.ToString("0", Plain) + " m/s, " + Kilometres(low.Reach) + " from its middle, and is " + (low.Grows ? "still growing." : "past its worst.");
        }

        private static string Kilometres(float metres)
        {
            return (metres / 1000f).ToString(metres < 10000f ? "0.0" : "#,0", Plain) + " km";
        }

        // The time of day by the sun, as on a clock where it is highest at twelve, and when it rises or sets next: in the player's own minutes, which the world's clock goes by.
        private static string Sun(Vector3 way, SunPath sun, double world)
        {
            double High(double at) => Vector3D.Dot(sun.At(at), way);
            bool up = High(world) > 0.0;
            if (!sun.Moves)
                return "The sun stands still over this world: here it is always " + (up ? "day." : "night.");

            Vector3D now = sun.At(world), axis = sun.Axis, sunOut = now - axis * Vector3D.Dot(now, axis), wayOut = (Vector3D)way - axis * Vector3D.Dot(way, axis);
            string day = "The sun goes round in " + (sun.DaySeconds / 60.0).ToString("0.#", Plain) + " min. ";
            if (sunOut.LengthSquared() < 1e-6 || wayOut.LengthSquared() < 1e-6)
                return day + (up ? "It does not set here." : "It does not rise here.");
            // (How far it has gone round since it was highest over this place.)
            double past = Math.Atan2(Vector3D.Dot(axis, Vector3D.Cross(wayOut, sunOut)), Vector3D.Dot(wayOut, sunOut)) / (2.0 * Math.PI);
            int minutes = (int)Math.Floor((0.5 + past) * 1440.0) % 1440;
            string clock = "By the sun it is " + (minutes / 60).ToString("00", Plain) + ":" + (minutes % 60).ToString("00", Plain) + " here, and it ";

            const int Parts = 480;
            for (int n = 1; n <= Parts; n++)
                if (High(world + sun.DaySeconds * n / Parts) > 0.0 != up)
                {
                    double left = sun.DaySeconds * (n - 0.5) / Parts / 60.0;
                    return day + clock + (up ? "sets in " : "rises in ") + (left < 1.5 ? "a minute." : left.ToString("0", Plain) + " min.");
                }

            return day + clock + (up ? "does not set." : "does not rise.");
        }

        // The weather comes round to a control that was moved by itself, and that takes time. Measured (tools\controls-check.ps1 -Soon): half of what
        // it does is there after some 0.6 of the time air takes to go one radius of the planet, nine tenths after this many of them. Unless the clock
        // runs so fast that four of them go by in some twenty seconds, it is brought round to it a few seconds after it is let go of (WeatherMap.Turn.cs).
        private const float ComesRound = 2.4f;

        private static string Time(WeatherMap.AtWork work, double rate)
        {
            string step = ": a step of it is " + work.Step.ToString("0", Plain) + " s and takes " + work.Takes.ToString("0", Plain) + " ms. ";
            if (!(rate > 0.0))
                return "The weather's time is held (Time speed 0)" + step + "What you move below shows a few seconds after you let go of it.";
            // (As fast as it does go, where the PC cannot work it out as fast as it is set.)
            string most = string.Empty;
            if (work.Pace > 1f && work.Pace < 0.9 * rate)
            {
                most = " (this PC cannot work it out " + rate.ToString("#,0", Plain) + " times as fast)";
                rate = work.Pace;
            }

            double shows = ComesRound * work.Crossing / rate;
            return "The weather's time goes " + (Math.Abs(rate - 1.0) < 0.05 ? "as fast as yours" : (rate < 10.0 ? rate.ToString("0.#", Plain) : rate.ToString("#,0", Plain)) + " times as fast as yours") + most + step
                + "What you move below shows " + (rate * 20.0 < 4.0 * work.Crossing ? "a few seconds after you let go of it." : "in full after about " + Long(shows) + ".");
        }

        // So many seconds, as one says them.
        private static string Long(double seconds)
        {
            return seconds < 90.0 ? "a minute" : seconds < 5400.0 ? (seconds / 60.0).ToString("0", Plain) + " min" : seconds < 129600.0 ? (seconds / 3600.0).ToString("0", Plain) + " h" : (seconds / 86400.0).ToString("0", Plain) + " days";
        }
    }
}
