using System;
using System.Globalization;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game.ObjectBuilders;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The way the sun goes over this world, by the game's own rule, and what follows from it for a planet: where its
    /// poles and its equator are, how long its day is, how much sun a place gets, and how the planet spins against
    /// its sun.
    ///
    /// The game's rule (read from its own code: MySectorWeatherComponent, MySunProperties). No planet turns. The sun
    /// goes round, about one line for the whole world, at an even pace. The world keeps the way to the sun as it stood
    /// when the world's clock was at nought (BaseSunDirection in the save), and each update turns it about the line by
    /// the world's clock over the length of the day: once round a day, right-handed about the line. The line is the
    /// world's up with the part of it along the sun's first direction taken out, so the two are at right angles and
    /// the sun goes round a great circle. There are no seasons. With the rotation switched off in the world's
    /// settings, or a day of no length, the sun stands still where it was saved.
    ///
    /// What that means for the maps. The worlds made from the game's planet starts keep (0, 0, 1) as the first
    /// direction, so the line is the world's own up and down, and the poles and the equator of the maps (and of the
    /// model before this, which took latitude about the world's Y) are the sun's as well. A world made from an empty
    /// one keeps the game's stock direction (0.34, 0.71, -0.62): there the line leans 45 degrees and the two do not
    /// agree. So whoever wants to know how far a place is from the sun asks here, and not the row of the map.
    ///
    /// Which way round. Seen with the line's upper end as north, the sun goes over from east to west on the model's
    /// maps, as it does on the Earth's. (The model's maps are the mirror image of a printed one: their east is to the
    /// left of north seen from above. The turning of the sun is mirrored with them, so the sums as they stand in the
    /// books hold in the model's own east and north. See Turning.)
    ///
    /// One of these is never changed once made, so it can be read on any thread. It belongs to the world and not to a
    /// planet: every planet in a world has the same day.
    /// </summary>
    internal sealed class SunPath
    {
        /// <summary>The line the sun goes round, as a direction in the world: its upper end, which is taken as north.</summary>
        public readonly Vector3D Axis;

        /// <summary>The way to the sun when the world's clock is at nought.</summary>
        public readonly Vector3D Start;

        /// <summary>One turn of the sun in seconds of the world's clock, or 0 if the sun stands still.</summary>
        public readonly double DaySeconds;

        /// <summary>
        /// How far north of the equator the sun stays, in radians (south is below 0). The worlds the game makes have
        /// 0; a world whose save was written by hand may not.
        /// </summary>
        public readonly double Declination;

        private readonly double _sin, _cos;             // of the declination
        private readonly Vector3D _across;              // a quarter turn on from the part of Start that goes round

        public SunPath(Vector3D axis, Vector3D start, double daySeconds)
        {
            Axis = axis.LengthSquared() > 1e-12 ? Vector3D.Normalize(axis) : Vector3D.Up;
            Start = start.LengthSquared() > 1e-12 ? Vector3D.Normalize(start) : Vector3D.Backward;
            DaySeconds = daySeconds > 0.0 && !double.IsInfinity(daySeconds) ? daySeconds : 0.0;
            _sin = MathHelper.Clamp(Vector3D.Dot(Start, Axis), -1.0, 1.0);
            _cos = Math.Sqrt(Math.Max(1.0 - _sin * _sin, 0.0));
            Declination = Math.Asin(_sin);
            _across = Vector3D.Cross(Axis, Start);
        }

        /// <summary>The sun goes round. False: it stands still, and half the planet has no day at all.</summary>
        public bool Moves => DaySeconds > 0.0;

        /// <summary>How far the sun goes round in a second of the world's clock, in radians: 0 if it stands still.</summary>
        public double TurnRate => Moves ? 2.0 * Math.PI / DaySeconds : 0.0;

        /// <summary>The way to the sun when the world's clock stands at so many seconds.</summary>
        public Vector3D At(double worldSeconds)
        {
            if (!Moves)
                return Start;

            // (Whole days are taken off first: a long-played world is at some hundreds of turns.)
            double turns = worldSeconds / DaySeconds;
            double angle = (turns - Math.Floor(turns)) * 2.0 * Math.PI;
            double along = _sin * (1.0 - Math.Cos(angle));
            return Vector3D.Normalize(Start * Math.Cos(angle) + _across * Math.Sin(angle) + Axis * along);
        }

        /// <summary>How far north of the sun's equator a place is, in radians, for the way to it from the planet's middle.</summary>
        public double Latitude(Vector3D way)
        {
            return Math.Asin(MathHelper.Clamp(Vector3D.Dot(way, Axis), -1.0, 1.0));
        }

        /// <summary>
        /// How far a place is from the sun's path, in radians: 0 where the sun passes straight overhead, a quarter of a
        /// turn at the poles. Under a sun that stands still it is how far the place is from the spot straight under
        /// it, up to half a turn on the far side. It is what latitude stands for in a climate.
        /// </summary>
        public double SunLatitude(Vector3D way)
        {
            if (!Moves)
                return Math.Acos(MathHelper.Clamp(Vector3D.Dot(way, Start), -1.0, 1.0));
            return Math.Abs(Latitude(way) - Declination);
        }

        /// <summary>
        /// How much sun a place gets on the average over a whole day, with a clear sky: 1 would be the sun straight
        /// overhead all day and all night. On the equator it is 1/pi (0.318), at the poles 0. Under a sun that stands
        /// still it is how high the sun stands there, always, and 0 on the far side.
        /// </summary>
        public double MeanSun(Vector3D way)
        {
            if (!Moves)
                return Math.Max(Vector3D.Dot(way, Start), 0.0);

            // The sun's height over a place through the day is a + b x cos(hour angle): the day's sum of the part of
            // that above the horizon, over a whole turn.
            double north = MathHelper.Clamp(Vector3D.Dot(way, Axis), -1.0, 1.0);
            double a = north * _sin, b = Math.Sqrt(Math.Max(1.0 - north * north, 0.0)) * _cos;
            if (a >= b)
                return a;       // (it never sets)
            if (a <= -b)
                return 0.0;     // (it never rises)
            double sets = Math.Acos(-a / b);
            return (a * sets + b * Math.Sin(sets)) / Math.PI;
        }

        // The stock planet's spin, which others are measured by: 60 km of radius and a day of two hours, which takes the
        // ground at its equator round at 52 m/s.
        private const double StockSpeed = 2.0 * Math.PI * 60000.0 / 7200.0;

        /// <summary>How fast the ground of a planet goes round against its sun at the equator, in m/s: 0 if the sun stands still.</summary>
        public float EquatorSpeed(float radius)
        {
            return (float)(TurnRate * radius);
        }

        /// <summary>
        /// How hard a planet of this radius spins, as weather feels it: the speed of its ground at the equator, as a
        /// multiple of the stock planet's (60 km, a day of two hours). 1 there, 0 where the sun stands still, 4 on a
        /// planet of 240 km with the same day, or on the stock planet with a day of half an hour.
        /// </summary>
        public float Spin(float radius)
        {
            return (float)(TurnRate * radius / StockSpeed);
        }

        /// <summary>
        /// How the spin turns what moves over the ground at a place, per second of the world's clock: the f of the
        /// books (twice the rate of turning times the sine of the latitude), above 0 in the north. In the model's own
        /// east and north: east gains f x north each second, and north loses f x east. 0 at the equator, and
        /// everywhere if the sun stands still.
        ///
        /// So the wind that a slope of pressure (PE to the east, PN to the north) and a drag r settle to between them is
        ///     east = -(r PE + f PN) / (r r + f f),   north = -(r PN - f PE) / (r r + f f)
        /// and round a low in the north the air goes northward on its east side. (Take care with cross products here:
        /// in the world, east x north is down and not up. The lows of the model before this were turned by the cross
        /// product of their middle and the place, which sends the air southward on the east side in the north: the
        /// other way from this, and from that model's own belts.)
        /// </summary>
        public double Turning(Vector3D way)
        {
            return 2.0 * TurnRate * MathHelper.Clamp(Vector3D.Dot(way, Axis), -1.0, 1.0);
        }

        /// <summary>How far the sun's poles are from the poles of the maps, in degrees: 0 in worlds made from the game's planet starts.</summary>
        public double Lean => Math.Acos(MathHelper.Clamp(Math.Abs(Axis.Y), 0.0, 1.0)) * 180.0 / Math.PI;

        /// <summary>For the menu's status and /ws planet, for a planet of this radius.</summary>
        public string Says(float radius)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            if (!Moves)
                return "the sun stands still, so there is no day and no spin";
            string text = "day " + (DaySeconds / 60.0).ToString("0.#", c) + " min, the sun goes round";
            if (Lean > 1.0)
                text += " about a line " + Lean.ToString("0", c) + " degrees off the map's poles";
            if (Math.Abs(Declination) > 0.02)
                text += " and stays " + (Math.Abs(Declination) * 180.0 / Math.PI).ToString("0", c) + (Declination > 0.0 ? " degrees north" : " degrees south") + " of the equator";
            if (radius > 0f)
                text += ", spin " + Spin(radius).ToString("0.00", c) + " (stock planet 1; the equator goes round at " + EquatorSpeed(radius).ToString("0", c) + " m/s)";
            return text;
        }

        // ---- the world's own ---------------------------------------------------------------------------------------

        // The path in hand, and the world's clock at the last update: given out together and whole.
        private sealed class Moment
        {
            public SunPath Path;
            public double World;        // seconds of the world's clock
            public double Rate;         // planet seconds of the weather's clock to one of those
        }

        /// <summary>The path of the made-up planet outside the game: the one the owner's planet worlds have, with their day of two hours.</summary>
        public static readonly SunPath MadeUp = new SunPath(Vector3D.Up, Vector3D.Backward, 7200.0);

        private static volatile Moment _moment = new Moment { Path = MadeUp, World = 0.0, Rate = 120.0 };
        private static object _world;           // the session the path in hand was read in
        private static bool _seen;              // the path in hand is taken from where the sun was seen, and not from the world's own record
        private static string _said;

        /// <summary>The path of the sun over this world, as of the last update. Never null. Any thread.</summary>
        public static SunPath Now => _moment.Path;

        // How far the sun may be from where the path has it before the path is worked out again. (The game's sums are in
        // single precision and one update behind its clock: some thousandths of a degree.)
        private const double Near = 0.002;

        /// <summary>
        /// Game thread, each update in a world: reads how the sun goes, if anything about it has changed, and takes
        /// the time. Gives the path.
        /// </summary>
        public static SunPath Update()
        {
            MySession session = MySession.Static;
            double world = session.ElapsedGameTime.TotalSeconds;
            Vector3D sun = MySector.DirectionToSunNormalized;
            Vector3D axis = MySector.SunProperties.SunRotationAxis;

            // The length of the day is asked of the part of the game that turns the sun, not of the world's settings: a
            // world's script can change it as it runs, and the settings are read only as the world loads.
            var keeper = session.GetComponent<MySectorWeatherComponent>();
            bool turns = session.Settings != null && session.Settings.EnableSunRotation && keeper != null && keeper.RotationInterval > 0f;
            double day = turns ? keeper.RotationInterval : 0.0;

            SunPath path = ReferenceEquals(_world, session) ? _moment.Path : null;
            if (path == null || path.DaySeconds != day || Vector3D.DistanceSquared(path.Axis, Vector3D.Normalize(axis)) > 1e-10 || Vector3D.DistanceSquared(path.At(world), sun) > Near * Near)
            {
                path = turns ? new SunPath(axis, FirstDirection(keeper, axis, sun, world, day), day) : new SunPath(axis, sun, 0.0);
                _world = session;
                string says = path.Says(0f) + (_seen ? " (taken from where the sun is seen: it is not where the world's own record puts it)" : "");
                if (says != _said)
                    Plugin.Log("The sun's path: " + says + ". North is (" + Text(path.Axis) + "), and at the world's clock nought the sun stood at (" + Text(path.Start) + ").");
                _said = says;
            }

            _moment = new Moment { Path = path, World = world, Rate = MathHelper.Clamp(WeatherState.SpeedNow, 0f, 5000f) };
            return path;
        }

        // Where the sun stood when the world's clock was at nought. The world keeps it, and gives it out with what it
        // saves. If that does not lead to the sun as it stands now (a mod that moves the sun by a rule of its own),
        // the sun as it stands now is turned back instead.
        private static Vector3D FirstDirection(MySectorWeatherComponent keeper, Vector3D axis, Vector3D sun, double world, double day)
        {
            try
            {
                if (keeper.GetObjectBuilder() is MyObjectBuilder_SectorWeatherComponent kept)
                {
                    Vector3D first = (Vector3)kept.BaseSunDirection;
                    if (first.LengthSquared() > 0.5 && Vector3D.DistanceSquared(new SunPath(axis, first, day).At(world), sun) < Near * Near)
                    {
                        _seen = false;
                        return first;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_seen)
                    Plugin.Log("The sun's path: the world's own record of it could not be read: " + ex.Message);
            }

            _seen = true;
            return new SunPath(axis, sun, day).At(-world);
        }

        private static string Text(Vector3D v)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            return v.X.ToString("0.000", c) + ", " + v.Y.ToString("0.000", c) + ", " + v.Z.ToString("0.000", c);
        }

        /// <summary>
        /// The weather's clock laid beside the world's as they stand now, for the thread that steps the weather: see
        /// SunClock. `weatherNow` is where the weather's clock will stand when all the time it has been given is stepped.
        /// </summary>
        public static SunClock Beside(double weatherNow)
        {
            Moment moment = _moment;
            return new SunClock(moment.Path, weatherNow, moment.World, moment.Rate);
        }

        /// <summary>On unload, or with no world: lets go of the world.</summary>
        public static void Reset()
        {
            _world = null;
            _said = null;
            _seen = false;
            _moment = new Moment { Path = MadeUp, World = 0.0, Rate = 120.0 };
        }
    }

    /// <summary>
    /// The weather's clock laid beside the world's, so that the sun can be asked for by the time of the weather.
    ///
    /// (At time speed 1 and under it. Over it the weather has a sun of its own: WeatherMap.Beside.)
    ///
    /// The sun runs on the world's clock. The weather runs on its own, which goes faster by the time speed setting and
    /// stands still while the weather is held, and its steps are taken a little after the time they stand for (or, as a
    /// planet's weather is begun, a day of them at once). So a step that asked where the sun is now would get the same
    /// sun as the steps before it. Here the two clocks are known at one and the same moment, and the rate between them, and
    /// a step is given the sun as it stood at the step's own time.
    ///
    /// Made afresh for each step, and never changed: any thread.
    /// </summary>
    internal sealed class SunClock
    {
        public readonly SunPath Path;
        public readonly double Weather, World;      // what the two clocks stand at, at one and the same moment (seconds)
        public readonly double Rate;                // planet seconds of the weather's clock to one second of the world's (0: the weather is held)

        public SunClock(SunPath path, double weather, double world, double rate)
        {
            Path = path;
            Weather = weather;
            World = world;
            Rate = rate > 0.0 ? rate : 0.0;
        }

        /// <summary>What the world's clock stood at (or will stand at) when the weather's stands at this.</summary>
        public double WorldAt(double weatherSeconds)
        {
            return Rate > 0.0 ? World + (weatherSeconds - Weather) / Rate : World;
        }

        /// <summary>The way to the sun at a time of the weather's own clock.</summary>
        public Vector3D At(double weatherSeconds)
        {
            return Path.At(WorldAt(weatherSeconds));
        }

        /// <summary>How long one day is on the weather's clock, in planet seconds: 0 if the sun stands still or the weather is held.</summary>
        public double Day => Path.DaySeconds * Rate;
    }
}
