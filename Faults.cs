using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>
    /// The parts of the plugin that can stop on an error, and whether each has.
    ///
    /// A part that threw used to switch its own setting off, and the settings file was then written: one error turned a
    /// feature off for good, across restarts, and the owner could not tell his own choice from a fault. Now the setting
    /// is never touched. The part is marked stopped here, with what went wrong, and what runs is the setting AND not
    /// stopped. A stopped part is tried again by itself after five seconds, and if it stops again, after thirty more;
    /// after a third stop it stays stopped until it is told to try again (the Retry button on the SETTINGS page,
    /// /ws retry, switching its setting, or a hot reload).
    ///
    /// Nothing here is saved. It is plain static state with no threads, hooks or resources of its own. A hot reload
    /// tries every stopped part again at once, with the new build; what each had stopped on, and how many times,
    /// goes across with the rest of the hand-over (Leave and Arrive, below), so a part that stops again straight
    /// away is counted as stopping once more and not as stopping for the first time.
    /// </summary>
    internal static class Faults
    {
        /// <summary>One part that can stop.</summary>
        internal sealed class Part
        {
            public readonly int Number;         // which part a test fault is aimed at (Sky.TestFault)
            public readonly string Name;        // as the menu and the log call it
            public readonly string Without;     // what the owner gets while it is stopped

            public volatile bool Stopped;
            public string Message;              // what went wrong the last time
            public int Times;                   // how many times it has stopped, since it last ran well or was told to try again
            internal double At;                 // when it stopped, seconds on this registry's clock
            internal double RetryAt;            // when it tries again by itself; infinity = only when told to

            internal Part(int number, string name, string without)
            {
                Number = number;
                Name = name;
                Without = without;
            }
        }

        public static readonly Part LightVolume = new Part(1, "Light volume", "every place works out its own cloud shadow");
        public static readonly Part AirGrid = new Part(2, "Air grid", "the air is walked on every line");
        public static readonly Part Clouds = new Part(3, "Cloud drawing", "no cloud, rain or air of ours is drawn");
        public static readonly Part SunShadow = new Part(4, "Cloud shadow in the game's sunlight", "shadow is laid over the finished picture");
        public static readonly Part Model = new Part(5, "Weather model", "there is no weather from the model");
        // (6 was the old weather's stepping, which is no more: the number is not to be given to another part.)
        public static readonly Part Ground = new Part(11, "Ground survey", "what the ground of the planet is like is not known");
        public static readonly Part WorldKeeping = new Part(21, "Weather kept with the world", "saves go by without the weather's newest state");

        public static readonly Part NewClouds = new Part(12, "The weather's cloud", "no cloud is drawn");
        public static readonly Part NewModel = new Part(13, "The weather's steps", "the weather stands still");
        public static readonly Part GroundRecord = new Part(14, "Ground record", "what lies on the ground stays as it was");
        public static readonly Part Showers = new Part(15, "Showers round the planet", "showers leave nothing on the ground, and far ones are not known of");
        public static readonly Part RainStops = new Part(17, "Blocks over the rain", "drops are seen falling through roofs");
        public static readonly Part RainTops = new Part(16, "Ground over the rain", "drops are seen falling in caves and under overhangs");
        public static readonly Part Shadow = new Part(31, "What keeps the rain off", "rain goes through roofs and into caves");
        public static readonly Part Drops = new Part(18, "Falling drops", "no rain or snow is seen falling close by");
        public static readonly Part EdgeDrips = new Part(35, "Drips from edges", "no water drips from the edges of roofs and rocks");
        public static readonly Part Splashes = new Part(37, "Rain splashes", "rain lands without a splash");
        public static readonly Part Spray = new Part(38, "Splash haze", "hard rain throws up no haze along the ground");
        public static readonly Part NearRays = new Part(22, "Rays of the cloud where they are needed", "the cloud is drawn with an even, coarse spacing of rays");
        public static readonly Part CloudMap = new Part(23, "The planet's map of far cloud", "near rays draw the far cloud too");
        public static readonly Part FarPlanets = new Part(25, "Far planets", "other planets are seen without air and cloud, and ours goes out at once at six radii");
        public static readonly Part Lattice = new Part(36, "Light from all round, by lattices", "the light from all round is as it was before it: alike indoors and out, but for what Sky light indoors says");
        public static readonly Part LightRecord = new Part(41, "One record of light", "the light of sun and sky goes by the sums as they were");
        public static readonly Part LightUnder = new Part(42, "Grey light under cloud", "air and rain under cloud are lit as they were, by a clear sky's light made less");
        public static readonly Part LightBodies = new Part(43, "Light of planets and moons in the sky", "a planet in the sky lights nothing but what the game lets it");
        public static readonly Part MoonShadow = new Part(51, "Shadows by moonlight", "moonlight goes through everything; the game's shadow maps are the sun's again");
        public static readonly Part Snow3D = new Part(61, "3D snow", "snow on the ground is painted only");
        public static readonly Part SnowPrints = new Part(62, "Prints and drifts in 3D snow", "3D snow lies even, without prints and drifts");
        public static readonly Part SnowCarve = new Part(63, "Trails in 3D snow", "wheels and landing gear press plain prints, and nothing else leaves a trail");
        public static readonly Part Borders = new Part(33, "View of where things end", "the view is not drawn");

        public static readonly Part GlassDrops = new Part(26, "Drops on glass", "no drops are seen on windows");
        public static readonly Part GlassShadow = new Part(34, "Rain shadow on windows", "windows under any roof are dry, as if the rain always fell straight down");
        public static readonly Part VisorDrops = new Part(27, "Drops on the visor", "no drops are seen on the visor");
        public static readonly Part VisorGlass = new Part(29, "Visor", "no visor is seen");
        public static readonly Part OverPicture = new Part(28, "What is laid over the finished picture", "no visor, and no cloud or rain of ours, is drawn");

        public static readonly Part[] All = { LightVolume, AirGrid, Clouds, SunShadow, MoonShadow, Model, Ground, GroundRecord, Showers, RainTops, RainStops, Shadow, Drops, EdgeDrips, Splashes, Spray, WorldKeeping, NewClouds, NewModel, NearRays, CloudMap, FarPlanets, LightRecord, LightUnder, LightBodies, GlassDrops, GlassShadow, VisorDrops, VisorGlass, OverPicture, Lattice, Snow3D, SnowPrints, SnowCarve, Borders };

        // The waits before a part is tried again by itself: after its first stop and after its second.
        private const double FirstWait = 5.0, SecondWait = 30.0;

        // A part that ran this long since it was last started again is taken to have been running well: its next stop
        // counts as a first one.
        private const double RanWell = 120.0;

        private static readonly object Gate = new object();

        // Seconds, from a clock that only goes forwards. (The checks outside the game hold it in their own hands, through
        // Sky.TestFaultClock: they need not wait out the thirty seconds, and a slow picture cannot run a wait out by itself.)
        private static double Now => Sky.TestFaultClock > 0f ? Sky.TestFaultClock : Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        /// <summary>
        /// Called by a part where it catches its own error: marks it stopped. Says when it will be tried again, for the log.
        /// </summary>
        public static string Stop(Part part, Exception error)
        {
            return Stop(part, error == null ? "unknown error" : error.Message);
        }

        public static string Stop(Part part, string message)
        {
            lock (Gate)
            {
                double now = Now;

                // (Told twice of the one stop, by two threads: it is one stop.)
                if (part.Stopped)
                    return "It is already stopped.";

                // (While a part runs, RetryAt is when it was last started again: see Holds.)
                if (part.Times > 0 && !part.Stopped && now - part.RetryAt > RanWell)
                    part.Times = 0;

                part.Times++;
                part.Message = string.IsNullOrEmpty(message) ? "unknown error" : message.Replace("\r", string.Empty).Replace("\n", " ");
                part.At = now;
                part.RetryAt = part.Times == 1 ? now + FirstWait : part.Times == 2 ? now + SecondWait : double.PositiveInfinity;
                part.Stopped = true;
                return double.IsPositiveInfinity(part.RetryAt)
                    ? "It has stopped " + part.Times + " times and stays stopped until it is told to try again (SETTINGS page, or /ws retry)."
                    : "It will be tried again in " + (part.RetryAt - now).ToString("0", CultureInfo.InvariantCulture) + " s.";
            }
        }

        /// <summary>
        /// Called by a part as it is about to run: true while it is to stay stopped. When its wait is over this starts it
        /// again (answers false, once, and the part runs). Costs one read of a flag while nothing is wrong.
        /// </summary>
        public static bool Holds(Part part)
        {
            if (!part.Stopped)
                return false;

            lock (Gate)
            {
                if (!part.Stopped)
                    return false;
                if (Now < part.RetryAt)
                    return true;

                // (RetryAt is kept as the time it was started again: Stop reads it to tell how long the part then ran.)
                part.RetryAt = Now;
                part.Stopped = false;
            }

            Plugin.Log(part.Name + ": trying again after stopping (" + part.Message + ").");
            return false;
        }

        /// <summary>The owner asks for a stopped part to be tried again now. Its count of stops begins again.</summary>
        public static void Retry(Part part)
        {
            if (!part.Stopped && part.Times == 0)
                return;

            lock (Gate)
            {
                part.Stopped = false;
                part.Times = 0;
                part.RetryAt = 0.0;
            }
        }

        /// <summary>Every stopped part is tried again now. Says what was done, for the menu and the chat.</summary>
        public static string RetryAll()
        {
            int stopped = 0;
            foreach (Part part in All)
            {
                if (part.Stopped)
                    stopped++;
                Retry(part);
            }

            return stopped == 0 ? "Nothing is stopped." : stopped == 1 ? "Trying the stopped part again." : "Trying the " + stopped + " stopped parts again.";
        }

        // ---- across a hot reload ------------------------------------------------------------------------------------

        /// <summary>
        /// On unload, before anything is let go (letting go clears these): leaves for the next copy of the plugin which
        /// parts have stopped, how many times, and on what. A row to a part: its number, whether it is stopped now,
        /// its count of stops, and the message.
        /// </summary>
        public static void Leave()
        {
            var rows = new List<object[]>();
            lock (Gate)
            {
                foreach (Part part in All)
                {
                    if (part.Times > 0)
                        rows.Add(new object[] { part.Number, part.Stopped, part.Times, part.Message ?? string.Empty });
                }
            }

            if (rows.Count > 0)
                ReloadRecord.Leave("faults", rows.ToArray());
        }

        /// <summary>
        /// On load: takes up what the copy before left. Every part runs again from now (the new build is what a hot
        /// reload is for), but its count of stops and its message are as they were, so the waits go on from where
        /// they had got to if it stops again, and begin again once it has run well for a while (see Stop).
        /// </summary>
        public static void Arrive()
        {
            if (!(ReloadRecord.Take("faults", true) is object[][] rows))
                return;

            foreach (object[] row in rows)
            {
                if (row == null || row.Length != 4 || !(row[0] is int number) || !(row[1] is bool stopped) || !(row[2] is int times) || !(row[3] is string message))
                    continue;

                foreach (Part part in All)
                {
                    if (part.Number != number || times <= 0)
                        continue;

                    lock (Gate)
                    {
                        part.Stopped = false;
                        part.Times = times;
                        part.Message = message;
                        part.RetryAt = Now;     // (kept as the time it was started again: see Holds)
                    }

                    Plugin.Log(part.Name + ": before the hot reload it had stopped " + times + (times == 1 ? " time" : " times") + " (" + message + ")"
                        + (stopped ? " and was stopped. It is tried again now." : "."));
                }
            }
        }

        /// <summary>Forgets that a part ever stopped (its owner has let everything go and starts afresh).</summary>
        public static void Clear(Part part)
        {
            Retry(part);
        }

        /// <summary>True while any part is stopped.</summary>
        public static bool Any
        {
            get
            {
                foreach (Part part in All)
                    if (part.Stopped)
                        return true;
                return false;
            }
        }

        /// <summary>How many parts are stopped.</summary>
        public static int Count
        {
            get
            {
                int count = 0;
                foreach (Part part in All)
                    if (part.Stopped)
                        count++;
                return count;
            }
        }

        /// <summary>For a part's own status line while it is stopped: what went wrong and when it is tried again.</summary>
        public static string Says(Part part)
        {
            lock (Gate)
            {
                if (!part.Stopped)
                    return "running";

                double left = part.RetryAt - Now;
                return "STOPPED (" + part.Message + "); " + part.Without + ". "
                    + (double.IsPositiveInfinity(left) ? "Stopped " + part.Times + " times: press Retry on the SETTINGS page, or /ws retry."
                        : "Trying again in " + Math.Max(left, 0.0).ToString("0", CultureInfo.InvariantCulture) + " s.");
            }
        }

        /// <summary>The same in a few words, for the one line a part has beside its switch in the menu.</summary>
        public static string Brief(Part part)
        {
            lock (Gate)
            {
                if (!part.Stopped)
                    return "running";

                string message = part.Message ?? string.Empty;
                if (message.Length > 70)
                    message = message.Substring(0, 67) + "...";
                double left = part.RetryAt - Now;
                return "STOPPED (" + message + "). " + (double.IsPositiveInfinity(left) ? "Retry is on the SETTINGS page."
                    : "Trying again in " + Math.Max(left, 0.0).ToString("0", CultureInfo.InvariantCulture) + " s.");
            }
        }

        /// <summary>A line for each stopped part, for the status text; empty when nothing is stopped.</summary>
        public static string Status()
        {
            if (!Any)
                return string.Empty;

            var sb = new StringBuilder();
            foreach (Part part in All)
                if (part.Stopped)
                    sb.Append(part.Name).Append(": ").AppendLine(Says(part));
            return sb.ToString();
        }

        /// <summary>
        /// For the checks outside the game: throws inside the part Sky.TestFault names, as many times as Sky.TestFaultTimes
        /// says. Each part calls this from inside its own guarded work, so the error takes the same road as a real one.
        /// </summary>
        public static void Trip(Part part)
        {
            if (Sky.TestFault == 0f || (int)(Sky.TestFault + 0.5f) != part.Number || Sky.TestFaultTimes < 0.5f)
                return;

            Sky.TestFaultTimes -= 1f;
            throw new InvalidOperationException("a fault made for the test");
        }

        // ---- the test and debug switches ---------------------------------------------------------------------------

        /// <summary>
        /// The test and debug switches that are on now, by the names the menu gives them. Each of them makes the picture
        /// wrong on purpose, and some are kept from one run to the next, so the menu's heading and the status text say
        /// so while any is on.
        /// </summary>
        public static List<string> TestSwitchesOn()
        {
            // (Sky drawn before glass and flames sits with these in the menu but is not one of them: either way of it is
            // a way to play, and the owner plays with it off.)
            var on = new List<string>();
            if (WeatherState.SkyLightTest > 0.5f)
                on.Add("Sky light fault test (SETTINGS)");
            if (WeatherState.GroundView != 0)
                on.Add("Ground fault view (SETTINGS)");
            if (WeatherState.FarShadowNoVolume > 0.5f)
                on.Add("Far shadow test: no light volume (/ws farshadow)");
            if (WeatherState.FarShiftOff > 0.5f)
                on.Add("Far shadow test: far-ground shift off (/ws farshadow)");
            if (WeatherState.SkyShow != 0)
                on.Add("Show is not Cloud (GLOBAL)");
            if (WeatherState.DebugView)
                on.Add("Sealed-room view (/ws debug)");
            return on;
        }

        /// <summary>The heading's warning: empty when no test or debug switch is on and nothing is stopped.</summary>
        public static string Heading()
        {
            int stopped = Count;
            List<string> on = TestSwitchesOn();
            if (stopped == 0 && on.Count == 0)
                return string.Empty;

            // (One thing at a time, the worse first: there is room for a few words. The status text on the SETTINGS page lists everything.)
            if (stopped > 0)
                return stopped == 1 ? "A PART HAS STOPPED (see Settings)" : stopped + " PARTS HAVE STOPPED (see Settings)";
            return on.Count == 1 ? "A TEST SWITCH IS ON (see Settings)" : on.Count + " TEST SWITCHES ARE ON (see Settings)";
        }
    }
}
