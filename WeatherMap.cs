using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// A simple model of a planet's weather, on a map of the whole planet.
    ///
    /// There are two maps, one inside the other. The wind is worked out on a coarse one, 128 cells
    /// round the equator by 64 from pole to pole (about 3 km a cell on a planet of 60 km radius):
    /// set bands by latitude (easterly near the equator, westerly in the middle latitudes) stirred
    /// by a few slow pressure systems that drift and turn the air round them. Wind is smooth, and
    /// nothing is lost by working it out that coarsely.
    ///
    /// The water is worked out on a fine one, four times finer each way (about 750 m a cell). Each
    /// cell knows three fixed things about the ground under it, read from the planet itself: how wet
    /// it is (grass and ice give water to the air, sand gives almost none), how high it is, and how
    /// warm it would be. On top of that, three things change with time:
    ///   humidity  water in the air: rises off wet warm ground, carried by the wind
    ///   cloud     forms where humid air is lifted, carried by the wind, thins where air sinks or is dry
    ///   rain      falls out of thick cloud
    ///
    /// Air is lifted in three ways: into a low and along the bands where the great winds meet (from
    /// the coarse map); over warm wet ground, in patches that come and go; and up the windward
    /// side of high ground, by the wind there blowing against the real slope under it. Down the lee
    /// side it sinks, and cloud clears.
    ///
    /// Nothing places a cloud or a gap in the cloud. Where there is cloud, and what shape it has at
    /// every size from a hillside to a weather system, is what comes of humid air being carried over
    /// real ground by a wind that differs from place to place. The only things placed are the
    /// pressure systems, and they are only wind.
    ///
    /// It is not an accurate model of an atmosphere and is not meant to be. It is meant to give
    /// weather that differs by place, moves, and never repeats, cheaply enough to run for a whole
    /// planet all the time. The stepping is done on a thread of its own; the game's thread only reads
    /// the ground (a little each update) and says how much time has passed.
    ///
    /// One object of this class is the whole of one planet's weather: its fields, its pressure systems, its
    /// clock, where its chance has got to, and how far its run-in and its reading of the ground have gone.
    /// Nothing the weather to come depends on is kept anywhere else. So the object can be copied out into
    /// plain bytes and put back (Pack and Unpack: across a hot reload now, with the world's save later), and
    /// the weather then goes on exactly as it would have. A planet begun again gets a new object, and a
    /// stepping thread that has been let go holds only its own. The static members are the front the rest of
    /// the plugin asks. They answer from the object in hand, and keep what belongs to no planet: the map as
    /// last given to the drawing, what the weather is doing where the camera is, and the line for the menu.
    /// </summary>
    internal sealed partial class WeatherMap
    {
        public const int W = 128, H = 64;
        private const int N = W * H;

        /// <summary>The size of the fine map, which is also the map the drawing gets.</summary>
        public const int FineW = 512, FineH = 256;
        private const int FN = FineW * FineH;

        private const float StepSeconds = 120f;     // one step of the model, in the planet's own time
        private const int RunIn = 700;              // steps run at once when a planet's weather is begun

        // ---- the coarse map: the wind and the great risings and sinkings of the air -------------------------------

        private readonly float[] WindE = new float[N], WindN = new float[N], Lift = new float[N];
        // How far inside a low each place is (above nought, to about one and a half at the middle of a deep one), or a high
        // (below nought): on the coarse map, and brought to each fine cell. See FindWind and Step.
        private readonly float[] Deep = new float[N], Low = new float[FN];
        private readonly float[] FirstWet = new float[N], FirstHigh = new float[N], FirstWarm = new float[N];
        private static readonly Vector3[] Dir = new Vector3[N], East = new Vector3[N], North = new Vector3[N];
        private static readonly float[] CosLat = new float[H], Lat = new float[H];
        private readonly float[] Clump = new float[W];
        private readonly float[] WanderNorth = new float[W], WanderSouth = new float[W];
        private readonly float[] SpareCoarse = new float[N];

        // ---- the fine map: the ground, and the water in the air -----------------------------------------------------

        private readonly float[] Wet = new float[FN], High = new float[FN], Warm = new float[FN];
        private static readonly float[] FineCos = new float[FineH];
        private float[] _humid = new float[FN], _cloud = new float[FN];
        private float[] _spare = new float[FN];
        private readonly float[] Rain = new float[FN], AirE = new float[FN], AirN = new float[FN], Rise = new float[FN];
        private readonly float[] Climb = new float[FN];      // the part of the rising that is wind climbing a slope, 0 to 1.2 (sinking down a lee slope is 0)
        private readonly float[] Updraft = new float[FN];    // all the rising there is at each place: the great risings, the wind climbing slopes, and warm ground setting off its own
        private readonly float[] Looked = new float[FN];

        // How much the sun has heated the ground at each place: 0 after a long night, about 1 under
        // a clear noon sun that has been there a while, a little more on dry ground. It follows the
        // sun slowly (a couple of hours of the planet's time), so ground goes on being warm after
        // the sun has passed over and takes a while to warm in the morning; cloud overhead keeps
        // most of the sun off it.
        private readonly float[] Heat = new float[FN];

        // What lies on the ground, the whole planet over, whether anyone is there to see it or not: how
        // wet it is and how much snow is on it (each 0 to 1), and the wind the snow came down in (m/s
        // east and north, as the model has the wind: the average over the snow that lies, so where the
        // heaviest of it fell from counts for most). From that wind anything standing on the ground can
        // be given its snow on the side it was driven against, long after the storm has gone and without
        // anything having been kept for the thing itself. Four numbers to each cell of the fine map,
        // kept up in the model's own step: so a storm on the far side of the planet leaves its track of
        // snow, the track melts in its own time, and whoever comes there later finds what is left of it.
        private readonly float[] LaidSnow = new float[FN], LaidWet = new float[FN], LaidE = new float[FN], LaidN = new float[FN];
        public static float HereSnow, HereWetGround, HereSnowFrom;     // where the camera is: snow lying, wet ground (0 to 1), and the bearing the snow came from, degrees from north
        private static readonly float[] FineSin = new float[FineH], FineCosLon = new float[FineW], FineSinLon = new float[FineW];
        private const float HeatMiddle = 0.3f;

        // How far the sun's heating has put the ground from its usual warmth, as a share of the
        // most, for a given setting of how much the heating counts. Up to 1 the setting counts by
        // day and by night alike. Past 1 it counts for more by day only: the day's heating is
        // multiplied, and the night is left as cold as it is at 1 and no colder. (Multiplied at
        // night as well, a high setting did not only stir up the day side: it stilled the night
        // side below what it is with no heating at all, and the cloud there thinned to a film.)
        private static float Swing(float heated, float daily)
        {
            float off = heated - HeatMiddle;
            return off >= 0f ? off * daily : off * Math.Min(daily, 1f);
        }      // about what the heating comes to taken over a whole day and night

        private sealed class Swirl
        {
            public Vector3 At;              // where it is: a direction from the planet's middle
            public float Radius;            // metres along the ground to its strongest wind
            public float Strength;          // m/s at that radius; above 0 a low (air turns in and rises), below 0 a high
            public float Age, Life;         // seconds of the planet's time
        }

        private readonly List<Swirl> Swirls = new List<Swirl>();

        // The model's own source of chance, and not the framework's: it is begun from a number that
        // stands for the planet, so the same planet is given the same pressure systems each time its
        // weather is begun afresh, and its whole state is this one number, which can be kept. (The
        // framework's, begun from the time of day, gave different systems every session, and the
        // pictures made outside the game came out different every run.)
        private ulong _chance = TestSeed;
        private ulong _seed = TestSeed;                    // what this planet begins it from
        private const ulong TestSeed = 0x57530C10D5EEDUL;   // for the made-up planet of SelfCheck: any number, so long as it stays the same
        private static int _checkSystems = -1;             // while SelfCheck runs: how many pressure systems it keeps going, whatever the setting says

        // Begins the chance again from a number. (Stirred first, so that two numbers close together
        // do not begin alike, and so it never stands at nought, which it could not leave.)
        private void Seed(ulong seed)
        {
            seed += 0x9E3779B97F4A7C15UL;
            seed = (seed ^ (seed >> 30)) * 0xBF58476D1CE4E5B9UL;
            seed = (seed ^ (seed >> 27)) * 0x94D049BB133111EBUL;
            seed ^= seed >> 31;
            _chance = seed == 0 ? TestSeed : seed;
        }

        // The next number, evenly spread from 0 up to but not reaching 1.
        private double Chance()
        {
            ulong x = _chance;
            x ^= x >> 12;
            x ^= x << 25;
            x ^= x >> 27;
            _chance = x;
            return ((x * 2685821657736338717UL) >> 11) * (1.0 / 9007199254740992.0);
        }

        // The number that stands for a planet: made of its name in the world, the seed the game made
        // it from and its size, by a fixed sum of our own. (Not the framework's hash of a string,
        // which is not promised to come out the same from one run of the game to the next.)
        private static ulong Identity(MyPlanet planet)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in planet.StorageName ?? "")
                hash = (hash ^ c) * 1099511628211UL;
            hash = (hash ^ (uint)planet.GetInitArguments.Seed) * 1099511628211UL;
            hash = (hash ^ (uint)BitConverter.ToInt32(BitConverter.GetBytes(planet.AverageRadius), 0)) * 1099511628211UL;
            return hash;
        }

        private static MyPlanet _planet;

        // The object in hand: the weather of the planet the camera is at, or of the last there was one for (it is
        // kept until another is begun, as its fields always were). Never null.
        private static volatile WeatherMap _now = new WeatherMap();

        private long _key;                          // the game's number for the planet this is the weather of (0 for a made-up one)
        private float _radius = 60000f;
        private float _span = 7000f;                // metres between the lowest and the highest ground
        private float _lowShare;                    // how far up from the lowest ground to the highest the low ground is, 0 to 1
        private float _lowGround = 60000f;          // the radius of the low ground: what cloud height is measured from
        private int _first;                         // cells of the coarse first reading of the ground done
        private int _detail;                        // cells of the fine reading done
        private volatile bool _started;             // the first reading is done: the weather can run
        private volatile int _runIn = RunIn;
        private double _owed;                       // planet time not yet stepped
        private static long _lastTicks;
        private double _clock;                      // planet time since the model started, seconds
        private volatile SunClock _sunClock;        // the world's clock beside this one, for the step in hand: _sunClock.At(_clock) is the sun as it stood at that step (SunPath.cs). For the model to come; today's goes by _sun.
        private readonly Dictionary<string, int> Ground = new Dictionary<string, int>();

        // Held round every step, so that whoever copies the state out (Pack) gets it as it stands between two steps
        // and never part of the way through one.
        private readonly object Stepping = new object();
        private static volatile int _generation;    // goes up whenever the model is begun again or stopped: the stepping thread of an older one then ends
        private static volatile int _died = -1;     // the generation whose stepping thread ended on an error, until it is started again (see Watch)
        private static readonly object Time = new object();
        private static double _stepMilliseconds;

        // ---- handed to the drawing side ---------------------------------------------------------------------------

        private static readonly object Sync = new object();
        private static readonly byte[] Shared = new byte[FN * 12];
        private readonly byte[] Work = new byte[FN * 12];

        /// <summary>What a full byte of rising stands for (see Read).</summary>
        public const float UpdraftSpan = 2f;

        /// <summary>The most high ground raises a cloud base, in metres: what a full byte of the fifth lot of bytes stands for.</summary>
        public static float GroundLift => _now.LiftSpan;

        private float LiftSpan => _span * (1f - _lowShare);

        /// <summary>
        /// How far the planet's average radius is above the low ground, in metres: less than nothing where it is under it, as
        /// it is on most planets. (Far terrain is drawn pulled towards the average radius: see Sky.cs.) It used to be held at
        /// nothing there, and the cloud was not let down with the ground. Nothing until the low ground has been measured, and
        /// for a planet made up outside the game, whose average is its low ground.
        /// </summary>
        public static float AverageUp
        {
            get
            {
                PlanetFrame frame = Planets.Now;
                return frame.Sky != null && frame.GroundKnown ? frame.Sky.Radius - frame.LowGround : 0f;
            }
        }

        // How much dry air raises the base at the most: in air with no water in it at all. Rising air
        // cools about a degree in 125 m more than its dew point does, and bone dry air is some twenty
        // degrees off: 2500 m. In between it goes by how humid the air is, cell by cell, with no step
        // or limit short of that. (It is here as the measure a full byte of it stands for.)
        public const float DryLift = 2500f;
        private static int _sharedVersion;
        private static Vector3D _centre;
        private static float _groundRadius, _topRadius;
        private static Vector3 _sun = Vector3.Up;
        private static Vector3 _cameraWay = Vector3.Up;
        private string _name = "?";
        private static bool _ready;

        /// <summary>For the menu.</summary>
        public static string Status = "Weather model: off.";

        /// <summary>
        /// What the model has where the camera is, for the surface effects: whether there is anything
        /// to go by, rain from 0 to 1, how much cloud, and the wind in the world, m/s.
        ///
        /// On a moon or planet without air there is nothing to go by (Planets.Now.Bare): the model goes on with the weather of
        /// the planet close by, whose cloud is seen from there, but what it has for the ground of that planet straight under
        /// the camera is not the weather of the moon.
        /// </summary>
        public static bool HereValid { get => _underKnown && Planets.Now.Bare == null; set => _underKnown = value; }

        /// <summary>
        /// Whether the model has anything for the planet's own ground under the camera, from however far off and from whatever
        /// body it is looked at: for what is drawn on that ground (Land), and for nothing that happens where the camera is.
        /// </summary>
        public static bool UnderKnown => _underKnown;
        private static volatile bool _underKnown;
        public static float HereRain;
        public static float HereCloud;
        public static Vector3 HereWind;
        public static float HereWarmth = 10f;       // how warm the ground is where the camera is, degrees
        public static float HereDamp = 0.5f;        // how damp the air is where the camera is: what it holds against what it could (0 dry, 1 full)
        public static float HereRising;     // how hard the air is rising where the camera is (0 = not at all, 1 = hard)
        public static float HereDrawn;      // how much of the wind here is air drawn towards rising air and blown out from under rain, m/s

        /// <summary>
        /// Render thread: the planet the map is of, and the map itself if it has changed since
        /// `version`. Four bytes a cell: cloud, rain, and either the wind (east, north) or the field chosen to look at.
        /// After all of those, four more bytes a cell: how far the cloud base is raised there by high ground (a share of GroundLift) and by dry air (a share of DryLift), how hard the air is rising there (a share of UpdraftSpan; sinking air is 0), and how much of that is wind climbing a slope (1 = as hard as it is counted).
        /// </summary>
        public static bool Read(byte[] into, ref int version, out Vector3D centre, out float groundRadius, out float topRadius, out Vector3 sun)
        {
            lock (Sync)
            {
                centre = _centre;
                groundRadius = _groundRadius;
                topRadius = _topRadius;
                sun = _sun;
                if (!_ready)
                    return false;

                if (version != _sharedVersion)
                {
                    if (into != null)
                        System.Buffer.BlockCopy(Shared, 0, into, 0, Shared.Length);
                    version = _sharedVersion;
                }

                return true;
            }
        }

        /// <summary>
        /// True while the model is both asked for and not stopped on an error. The setting alone no longer says so: an
        /// error leaves the setting on, as the owner has it (see Faults), so whatever is to fall silent with the model
        /// asks this.
        /// </summary>
        public static bool Running => WeatherState.SkyModel && !Faults.Model.Stopped;

        /// <summary>
        /// True while the model is running and has given out a map of its own. Between a stop or a new beginning and its
        /// first map, the map the drawing last copied is an older model's.
        /// </summary>
        public static bool Live
        {
            get
            {
                if (!Running)
                    return false;
                lock (Sync)
                    return _ready;
            }
        }

        // ---- every game update ------------------------------------------------------------------------------------

        private static bool _inWorld;       // there was a world at the last update (game thread)

        public static void Update()
        {
            try
            {
                // The world has been left: what stopped in it is forgotten, the model's own parts and the drawing's, so
                // that a part stopped for good there is not found still stopped in the next world. (This comes before
                // the test below, which would otherwise return first. It is done on leaving and not for as long as
                // there is no world: the checks outside the game stop parts with no world at all.)
                bool inWorld = MySession.Static != null;
                if (_inWorld && !inWorld)
                {
                    Faults.Clear(Faults.Model);
                    Faults.Clear(Faults.ModelSteps);
                    Faults.Clear(Faults.NewModel);
                    ForgetLeft();
                    Sky.ClearFaults();
                }
                _inWorld = inWorld;

                // Stopped on an error, and not yet due to be tried again (see Faults): the setting stays on, as the owner
                // has it, and the line in the menu says what went wrong. (Asked only while the setting is on: asking is
                // what starts a stopped part again.)
                if (WeatherState.SkyModel)
                {
                    if (Faults.Holds(Faults.Model))
                    {
                        Status = "Weather model: " + Faults.Says(Faults.Model);
                        return;
                    }

                    Faults.Trip(Faults.Model);
                }

                if (!WeatherState.SkyModel || MySession.Static == null || MySector.MainCamera == null)
                {
                    ForgetLeft();
                    Stop("Weather model: off.");
                    return;
                }

                Vector3D camera = MySector.MainCamera.Position;

                // Which planet: the sky planet of this update's record (Planets.cs). That is a planet with air, and it
                // is held on to out to six times its radius from its middle, far past where the game itself goes on
                // answering with a planet, so backing away from it does not throw the weather away and start it again
                // on return.
                PlanetFacts sky = Planets.Now.Sky;
                MyPlanet planet = sky?.Planet;
                if (planet == null || planet.Closed)
                {
                    PutBy();
                    Stop("Weather model: no planet with air near by.");
                    return;
                }

                // (And which weather: today's or the new one, by the one switch. See WeatherMap.New.cs.)
                if (!ReferenceEquals(planet, _planet))
                    Begin(planet);
                else if (_now._new != NewWeather.On)
                    Change(planet);

                WeatherMap model = _now;
                Vector3D middle = sky.Centre;
                lock (Sync)
                {
                    _centre = middle;
                    _groundRadius = sky.MinRadius;      // nothing of the planet is below this
                    _topRadius = model._lowGround;
                    _sun = MySector.DirectionToSunNormalized;
                    _cameraWay = (Vector3)Vector3D.Normalize(camera - middle);
                }

                // (And the ground close round the camera, in detail: for what lies on it. It is this planet's ground, so not from a
                // moon or a planet without air, where the ground close by is another's and nothing blows over it.)
                if (Planets.Now.Bare == null)
                    NearGround.Update(planet, middle, camera);

                // (And what the ground of the whole planet is like, for the model to come: Survey.cs. Its turn at the detail is after this model's own.)
                GroundSurvey.Update(planet, model._started && model._detail >= FN);

                if (!model._started)
                {
                    model.ReadFirst(planet);
                    Status = "Weather model: reading the ground of \"" + model._name + "\", " + (100 * model._first / N) + "%.";
                    return;
                }

                // (Its stepping thread, if that has ended on an error, is started again when its wait is over.)
                Watch();

                // The ground in detail: a millisecond's worth each update, until it is all read.
                if (model._detail < FN)
                    model.ReadDetail(planet);

                // Planet time runs faster than the player's, by the speed set in the menu. The stepping thread takes it from here.
                long now = Stopwatch.GetTimestamp();
                double real = _lastTicks == 0 ? 0.0 : Math.Min((now - _lastTicks) / (double)Stopwatch.Frequency, 0.1);
                _lastTicks = now;
                lock (Time)
                    model._owed = Math.Min(model._owed + real * MathHelper.Clamp(WeatherState.SpeedNow, 0f, 5000f), StepSeconds * 12);     // what it cannot keep up with is not saved up
            }
            catch (Exception ex)
            {
                // The setting is left as the owner has it. The model is let go, marked stopped, and begun again from the
                // start when its wait is over (see Faults).
                Stop("Weather model: stopped (" + ex.Message + ").");
                string then = Faults.Stop(Faults.Model, ex);
                Status = "Weather model: " + Faults.Says(Faults.Model);
                Plugin.Log("Weather model stopped. " + then + " " + ex);
            }
        }

        // Game thread, each update while the weather runs: if the stepping thread has ended on an error, it is started
        // again once its wait is over. It goes on from the fields as they stand, with the chance where it had got to.
        private static void Watch()
        {
            int generation = _generation;
            if (_died != generation)
                return;

            if (Faults.Holds(Faults.ModelSteps))
            {
                Status = "Weather model: its stepping has " + Faults.Says(Faults.ModelSteps);
                return;
            }

            _died = -1;
            WeatherMap model = _now;
            ulong seed = model._seed;
            Task.Factory.StartNew(() => model.Run(generation, seed, true), TaskCreationOptions.LongRunning);
        }

        // (For tools\hotreload-check.ps1, which has no world: the made-up planet's weather it asked to have handed on. See TestHold.)
        private static WeatherMap _testHeld;

        /// <summary>
        /// On unload: ends the stepping thread, and leaves the weather as it stands for the next copy of the plugin
        /// (ReloadRecord), which takes it up again in Begin if it is on the same planet. So a hot reload no longer
        /// begins the weather again from a clear sky and a day's run-in.
        /// </summary>
        public static void Shutdown()
        {
            WeatherMap model = _testHeld ?? _now;
            bool running = model._started || _testHeld != null;
            _testHeld = null;
            Stop("Weather model: off.");
            if (!running)
                return;

            // The stepping thread has been told to end, and ends when the step it has in hand is done. The state is
            // copied out between two steps (a step takes a few milliseconds). If the thread cannot be got out of its
            // step in half a second, nothing is left, and the next copy begins the weather afresh as it used to.
            bool held = false;
            try
            {
                Monitor.TryEnter(model.Stepping, 500, ref held);
                byte[] state = held ? model.Pack() : null;
                if (state != null)
                    ReloadRecord.Leave("model", state);
                else if (held)
                    Plugin.Log("Weather model: the new weather had not begun yet; there is nothing to hand on.");
                else
                    Plugin.Log("Weather model: its step did not end in half a second; the weather is not handed on.");
            }
            catch (Exception ex)
            {
                Plugin.Log("Weather model: the weather could not be handed on: " + ex);
            }
            finally
            {
                if (held)
                    Monitor.Exit(model.Stepping);
            }
        }

        private static void Stop(string status)
        {
            LetGo();
            WeatherMap model = _now;
            if (_planet != null || model._started)
                _generation++;
            // (A stepping thread that had stopped belonged to the model now let go: there is nothing left of it to retry.)
            Faults.Clear(Faults.ModelSteps);
            Status = status;
            HereValid = false;
            _planet = null;
            model._started = false;
            model._aside = null;
            Conditions.Clear();     // (after _started, never before: see HandConditions)
            _lastTicks = 0;
            lock (Sync)
                _ready = false;
        }

        private static void Begin(MyPlanet planet)
        {
            PutBy();        // (the new weather of a planet left for this one: WeatherMap.New.cs)
            _generation++;
            _died = -1;
            _planet = planet;
            bool on = NewWeather.On;
            ulong seed = on ? Identity(planet) ^ NewMark : Identity(planet);

            // After a hot reload: the weather this planet had in the copy of the plugin before, if that left it (see
            // Shutdown). It is taken up as it stood, on a stepping thread that goes on with the chance where it had
            // got to, and whatever of the ground was still to be read in detail is read from where that had got to.
            // Or else what the world has of it, from an earlier visit or from before another planet was gone to (WeatherMap.Keep.cs).
            // (The new weather comes through a hot reload and is kept for the planets left last, but not with the world yet.)
            WeatherMap kept = TakeBack(planet.EntityId, seed, planet.AverageRadius);
            if (on)
                LetGo();
            else
                kept = Keep(planet.EntityId, seed, planet.AverageRadius, kept);
            if (kept != null)
            {
                kept._name = planet.StorageName;
                Setup();
                _now = kept;
                Conditions.Clear();
                Planets.Surveyed(planet.EntityId, kept._lowShare, kept._lowGround);
                // (Said before its thread is started: the line has a number in it that is worked out from the whole state.)
                Plugin.Log("Weather model: the weather of \"" + kept._name + "\" is taken up where it was left (" + kept.Print() + ").");
                int generation = _generation;
                Task.Factory.StartNew(() => kept.Run(generation, seed, true), TaskCreationOptions.LongRunning);
                return;
            }

            // (Coming straight from another planet's model, without passing through Stop: a stepping thread that had
            // stopped belonged to that model, and the thread started for this one is not to be shown as stopped.)
            Faults.Clear(Faults.ModelSteps);
            var begun = new WeatherMap { _key = planet.EntityId, _radius = planet.AverageRadius, _name = planet.StorageName, _seed = seed, _new = on };
            begun.Inherit(_now);
            Setup();
            bool left = on && begun.TakeLeft();
            _now = begun;
            Conditions.Clear();
            if (left)
            {
                Planets.SurveyedBefore(planet.EntityId, begun._lowShare, begun._lowGround);
                int generation = _generation;
                Task.Factory.StartNew(() => begun.Run(generation, seed, false), TaskCreationOptions.LongRunning);
            }
        }

        // What a model begun again has always found still standing from the one before, until its own reading of the
        // ground writes over it: the measure of the low ground (which the drawing goes on asking for meanwhile) and
        // the ground itself as last read (which is what the warmth of a place is answered from meanwhile).
        private void Inherit(WeatherMap before)
        {
            _span = before._span;
            _lowShare = before._lowShare;
            _lowGround = before._lowGround;
            Array.Copy(before.Wet, Wet, FN);
            Array.Copy(before.High, High, FN);
            Array.Copy(before.Warm, Warm, FN);
        }

        // What belongs to no planet is begun again, and the tables of the map's own shape are filled in. (The fields,
        // the pressure systems, the clock and the readings of the ground begin with the new object, at nothing.)
        private static void Setup()
        {
            for (int y = 0; y < FineH; y++)
                FineSin[y] = (float)Math.Sin((0.5 - (y + 0.5) / FineH) * Math.PI);
            for (int x = 0; x < FineW; x++)
            {
                double lon = (x + 0.5) / FineW * Math.PI * 2.0 - Math.PI;
                FineCosLon[x] = (float)Math.Cos(lon);
                FineSinLon[x] = (float)Math.Sin(lon);
            }
            _lastTicks = 0;
            HereValid = false;
            lock (Sync)
                _ready = false;

            for (int j = 0; j < H; j++)
            {
                Lat[j] = (0.5f - (j + 0.5f) / H) * MathHelper.Pi;
                CosLat[j] = (float)Math.Cos(Lat[j]);
                float sinLat = (float)Math.Sin(Lat[j]);
                for (int i = 0; i < W; i++)
                {
                    float lon = ((i + 0.5f) / W) * MathHelper.TwoPi - MathHelper.Pi;
                    float cosLon = (float)Math.Cos(lon), sinLon = (float)Math.Sin(lon);
                    int at = i + j * W;
                    Dir[at] = new Vector3(CosLat[j] * cosLon, sinLat, CosLat[j] * sinLon);
                    East[at] = new Vector3(-sinLon, 0f, cosLon);
                    North[at] = new Vector3(-sinLat * cosLon, CosLat[j], -sinLat * sinLon);
                }
            }

            for (int y = 0; y < FineH; y++)
                FineCos[y] = (float)Math.Cos((0.5 - (y + 0.5) / FineH) * Math.PI);
        }

        /// <summary>
        /// For looking at outside the game (tools\sim-check.ps1 -Sky): runs the model on a made-up
        /// planet (wet middle latitudes, a dry belt, a few mountain ranges, cold poles) for a number
        /// of steps, and hands back its map at the coarse size, two bytes a cell: cloud and rain.
        /// </summary>
        public static byte[] SelfCheck(int steps, out string summary)
        {
            _generation++;
            _planet = null;
            // (Whoever asked for this has just set the settings: their values as used are worked out now.)
            Resolved.Fresh();
            // (An object of its own, which becomes the one in hand: the pictures drawn afterwards ask the front for its map.)
            var made = new WeatherMap { _new = NewWeather.On };
            made.MakeUp();
            _now = made;
            return made.Check(steps, out summary);
        }

        // The made-up planet of the checks outside the game, with its weather at its beginning: a clear sky, no
        // pressure systems yet, and the chance begun from the test's own number.
        private void MakeUp()
        {
            // (The made-up planet is the size the pictures of it are drawn at: 60 km unless a check sets Sky.TestRadius.
            // The weather is stepped on a planet of that size, as the game steps it on a real one, so a picture of
            // another size shows what the model makes there today and not the 60 km planet's weather stretched over it.
            // Its size and its relief are the made-up record's (Planets.MadeUp), which is given out here as the game's update
            // gives out a real planet's.)
            PlanetFacts made = Planets.MadeUp().Sky;
            _radius = made.Radius;
            _span = made.Span;
            Setup();

            // Its own count of pressure systems and its own beginning for the chance, so that it comes
            // out the same every run whatever the settings are. (The count used to be written into the
            // setting itself, and stayed there: whatever read the setting afterwards got 7, not what
            // the owner had chosen.)
            _checkSystems = 7;
            Seed(TestSeed);
            _sun = Vector3.Normalize(new Vector3(-0.5f, 0.3f, -0.8f));
            for (int y = 0; y < FineH; y++)
            {
                float lat = Math.Abs(90f - (y + 0.5f) * 180f / FineH);
                for (int x = 0; x < FineW; x++)
                {
                    int at = x + y * FineW;
                    float i = x * (float)W / FineW, j = y * (float)H / FineH;
                    float lumps = Patch(i * 0.09f, j * 0.09f);
                    float dryBelt = MathHelper.Clamp(1f - Math.Abs(lat - 24f) / 12f, 0f, 1f);
                    Wet[at] = MathHelper.Clamp(0.25f + 0.6f * lumps - 0.7f * dryBelt, 0.05f, 0.85f);

                    // Ranges of hills with ridges and valleys in them, so there are slopes at the fine size as well as the coarse.
                    float range = MathHelper.Clamp((Patch(i * 0.16f + 9f, j * 0.16f) - 0.5f) * 2.4f, 0f, 1f);
                    High[at] = MathHelper.Clamp(range * (0.55f + 0.45f * Patch(i * 0.9f + 3f, j * 0.9f + 5f)), 0f, 1f);
                    Warm[at] = -15f + 45f * FineCos[y] - 28f * High[at];
                    _humid[at] = Saturation(Warm[at]) * (0.35f + 0.5f * Wet[at]);
                    _cloud[at] = 0f;
                }
            }

            // (Its ground as a real planet's would be surveyed, made from these and changing none of them, and its sun's clock.)
            GroundSurvey.MakeUp(made, Wet, High, Warm);
            _sunClock = new SunClock(SunPath.MadeUp, 0.0, 0.0, 120.0);

            _started = true;
            _runIn = 0;
            // (Its ground is all there from the start: nothing of it is still to be read.)
            _first = N;
            _detail = FN;
            if (_new)
                MakeUpNew();
        }

        // The made-up planet's weather run on for a number of steps, and what came of it: the map at the coarse size
        // for a picture, and a line of figures.
        private byte[] Check(int steps, out string summary)
        {
            // How far the wind and the lift move from one step to the next, at worst: a jump here is a fault.
            float windJump = 0f, liftJump = 0f;
            var lastE = new float[N]; var lastN = new float[N]; var lastLift = new float[N];
            var watch = Stopwatch.StartNew();
            try
            {
                if (_new)
                    AdvanceNew(steps);
                for (int n = 0; n < steps && !_new; n++)
                {
                    Step();
                    if (n > 0)
                    {
                        for (int at = 0; at < N; at++)
                        {
                            windJump = Math.Max(windJump, Math.Abs(WindE[at] - lastE[at]) + Math.Abs(WindN[at] - lastN[at]));
                            liftJump = Math.Max(liftJump, Math.Abs(Lift[at] - lastLift[at]));
                        }
                    }

                    Array.Copy(WindE, lastE, N); Array.Copy(WindN, lastN, N); Array.Copy(Lift, lastLift, N);
                }
            }
            finally
            {
                // (Whatever happens, the setting counts again afterwards.)
                _checkSystems = -1;
            }

            watch.Stop();
            _started = false;

            // Down to the coarse size for the picture: each coarse cell is the middle of its sixteen fine ones, near enough.
            var picture = new byte[N * 2];
            float cover = 0f, raining = 0f, thickest = 0f, snowy = 0f, wetted = 0f, snowWarmest = -100f, snowWind = 0f;
            float frozen = 0f, frozenFalls = 0f, frozenCloud = 0f, mild = 0f, mildFalls = 0f, mildCloud = 0f;
            float frozenDrawn = 0f, mildDrawn = 0f, frozenTowers = 0f, mildTowers = 0f;
            float frozenLands = 0f, frozenFell = 0f, mildLands = 0f, mildFell = 0f, frozenDry = 0f, mildDry = 0f;
            float coverSet = Resolved.Now.CloudCover;     // (the cover the drawing is given, as it is set)
            float dailySet = Resolved.Now.DailyHeating;
            for (int at = 0; at < FN; at++)
            {
                // (How often it is falling, and how much cloud there is, on frozen ground against the rest.)
                if (Warm[at] + 14f * Swing(Heat[at], dailySet) < 0f)
                {
                    frozen += 1f;
                    frozenFalls += Rain[at] > 0.05f ? 1f : 0f;
                    frozenCloud += MathHelper.Clamp(_cloud[at], 0f, 1f);
                    frozenDrawn += Rain[at] * (1f - 0.7f * MathHelper.Clamp(Updraft[at], 0f, 1f)) * MathHelper.Clamp((_cloud[at] * coverSet - 0.88f) * 8f, 0f, 1f) > 0.05f ? 1f : 0f;
                    frozenTowers += Updraft[at] > 0.5f && _cloud[at] * coverSet > 0.02f ? 1f : 0f;
                    if (Rain[at] > 0.05f)
                    {
                        // (As the drawing has it: how dry the air is, and how much of what falls is left 1500 m under the cloud.)
                        float dry = DryShare(at);
                        frozenFell += 1f;
                        frozenDry += dry;
                        frozenLands += (float)Math.Exp(-1500f * MathHelper.Clamp((dry - 0.35f) / 0.65f, 0f, 1f) / 400f);
                    }
                }
                else
                {
                    mild += 1f;
                    mildFalls += Rain[at] > 0.05f ? 1f : 0f;
                    mildCloud += MathHelper.Clamp(_cloud[at], 0f, 1f);
                    mildDrawn += Rain[at] * (1f - 0.7f * MathHelper.Clamp(Updraft[at], 0f, 1f)) * MathHelper.Clamp((_cloud[at] * coverSet - 0.88f) * 8f, 0f, 1f) > 0.05f ? 1f : 0f;
                    mildTowers += Updraft[at] > 0.5f && _cloud[at] * coverSet > 0.02f ? 1f : 0f;
                    if (Rain[at] > 0.05f)
                    {
                        float dry = DryShare(at);
                        mildFell += 1f;
                        mildDry += dry;
                        mildLands += (float)Math.Exp(-1500f * MathHelper.Clamp((dry - 0.35f) / 0.65f, 0f, 1f) / 400f);
                    }
                }

                wetted += LaidWet[at] > 0.05f ? 1f : 0f;
                if (LaidSnow[at] > 0.05f)
                {
                    snowy += 1f;
                    snowWarmest = Math.Max(snowWarmest, Warm[at]);
                    snowWind += (float)Math.Sqrt(LaidE[at] * LaidE[at] + LaidN[at] * LaidN[at]);
                }

                cover += MathHelper.Clamp(_cloud[at], 0f, 1f);
                raining += Rain[at] > 0.05f ? 1f : 0f;
                thickest = Math.Max(thickest, _cloud[at]);
            }

            for (int j = 0; j < H; j++)
            for (int i = 0; i < W; i++)
            {
                float sumCloud = 0f, sumRain = 0f;
                for (int v = 0; v < 4; v++)
                for (int u = 0; u < 4; u++)
                {
                    int at = i * 4 + u + (j * 4 + v) * FineW;
                    sumCloud += MathHelper.Clamp(_cloud[at], 0f, 1f);
                    sumRain += Rain[at];
                }

                picture[(i + j * W) * 2] = (byte)(sumCloud / 16f * 255f);
                picture[(i + j * W) * 2 + 1] = (byte)(sumRain / 16f * 255f);
            }

            summary = (_new ? "THE NEW WEATHER: as long as " : string.Empty) + steps + " steps (" + (_clock / 86400.0).ToString("0.0", CultureInfo.InvariantCulture) + " days), " + (_new ? _air.LowCount : Swirls.Count)
                + (_new ? " lows, mean cloud " : " pressure systems, mean cloud ") + (cover / FN).ToString("0.00", CultureInfo.InvariantCulture) + ", thickest "
                + thickest.ToString("0.00", CultureInfo.InvariantCulture) + ", raining in " + (100f * raining / FN).ToString("0", CultureInfo.InvariantCulture) + "% of cells; biggest change in one step: wind "
                + windJump.ToString("0.0", CultureInfo.InvariantCulture) + " m/s, lift " + liftJump.ToString("0.00", CultureInfo.InvariantCulture)
                + "; frozen ground is " + (100f * frozen / FN).ToString("0", CultureInfo.InvariantCulture) + "% of the planet, with something falling on "
                + (100f * frozenFalls / Math.Max(frozen, 1f)).ToString("0.0", CultureInfo.InvariantCulture) + "% of it and mean cloud " + (frozenCloud / Math.Max(frozen, 1f)).ToString("0.00", CultureInfo.InvariantCulture)
                + " (the rest: " + (100f * mildFalls / Math.Max(mild, 1f)).ToString("0.0", CultureInfo.InvariantCulture) + "% and " + (mildCloud / Math.Max(mild, 1f)).ToString("0.00", CultureInfo.InvariantCulture) + ")"
                + "; DRAWN falling from layer cloud on " + (100f * frozenDrawn / Math.Max(frozen, 1f)).ToString("0.0", CultureInfo.InvariantCulture) + "% of frozen ground and "
                + (100f * mildDrawn / Math.Max(mild, 1f)).ToString("0.0", CultureInfo.InvariantCulture) + "% of the rest; air rising hard enough for towers over "
                + (100f * frozenTowers / Math.Max(frozen, 1f)).ToString("0.0", CultureInfo.InvariantCulture) + "% of frozen ground and " + (100f * mildTowers / Math.Max(mild, 1f)).ToString("0.0", CultureInfo.InvariantCulture) + "% of the rest"
                + "; where it falls the air is this dry (0 damp, 1 dry): frozen ground " + (frozenDry / Math.Max(frozenFell, 1f)).ToString("0.00", CultureInfo.InvariantCulture) + ", the rest "
                + (mildDry / Math.Max(mildFell, 1f)).ToString("0.00", CultureInfo.InvariantCulture) + "; so of what leaves the cloud, the share left 1500 m below it: frozen ground "
                + (100f * frozenLands / Math.Max(frozenFell, 1f)).ToString("0", CultureInfo.InvariantCulture) + "%, the rest " + (100f * mildLands / Math.Max(mildFell, 1f)).ToString("0", CultureInfo.InvariantCulture) + "%"
                + "; snow lying on " + (100f * snowy / FN).ToString("0.0", CultureInfo.InvariantCulture) + "% of the ground (the warmest of it usually at "
                + snowWarmest.ToString("0", CultureInfo.InvariantCulture) + " degrees; it came in winds of " + (snowWind / Math.Max(snowy, 1f)).ToString("0.0", CultureInfo.InvariantCulture)
                + " m/s on average), wet ground on " + (100f * wetted / FN).ToString("0.0", CultureInfo.InvariantCulture) + "%"
                + "; a step takes " + (watch.Elapsed.TotalMilliseconds / Math.Max(steps, 1)).ToString("0.0", CultureInfo.InvariantCulture) + " ms";
            return picture;
        }

        // ---- the ground -------------------------------------------------------------------------------------------

        // What the ground is at one spot: how high (0 at the planet's lowest, 1 at its highest), how wet, and how it shifts the warmth.
        private static void Spot(MyPlanet planet, Vector3 way, float low, float span, Vector3 middle, out float height, out float wet, out float shift, out string name)
        {
            Vector3 outward = way * planet.AverageRadius;
            Vector3D surface = planet.GetClosestSurfacePointLocal(ref outward);
            height = MathHelper.Clamp(((float)surface.Length() - low) / span, 0f, 1f);

            name = "?";
            try
            {
                // The game measures the surface from the planet's middle, but asks for a spot to name the
                // material of measured from the corner of the planet's block of voxels. And it is asked in
                // the way that works everything out afresh: its usual way goes through a small store of
                // recent answers that its own terrain building is using at the same time.
                Vector3 spot = (Vector3)surface + middle;
                MyVoxelMaterialDefinition material = null;
                if (planet.Provider != null && planet.Provider.Material != null)
                {
                    planet.Provider.Material.GetMaterialForPositionDebug(ref spot, out var found);
                    material = found.Material;
                }

                if (material != null)
                    name = material.Id.SubtypeName;    // its own name: the game's "type" of a material only tells rock from ice
            }
            catch
            {
            }

            Named(name, out wet, out shift);
        }

        // How much water ground of this name gives the air, and how it shifts the warmth. (Apart from the reading of a spot, so that the count of the weather can ask it for a planet read from a file: ClimateToday.cs.)
        private static void Named(string name, out float wet, out float shift)
        {
            string kind = name.ToLowerInvariant();
            wet = 0.3f;
            shift = 0f;
            if (kind.Contains("sand") || kind.Contains("desert")) { wet = 0.06f; shift = 6f; }
            else if (kind.Contains("dry") || kind.Contains("bare") || kind.Contains("old")) { wet = 0.35f; shift = 3f; }
            else if (kind.Contains("grass") || kind.Contains("wood") || kind.Contains("moss")) { wet = 0.8f; }
            else if (kind.Contains("soil") || kind.Contains("mud")) { wet = 0.55f; }
            else if (kind.Contains("ice")) { wet = 0.7f; shift = -6f; }
            else if (kind.Contains("snow")) { wet = 0.45f; shift = -10f; }
            else if (kind.Contains("rock") || kind.Contains("stone")) { wet = 0.2f; }
        }

        // The first reading: one spot to each coarse cell, a slice each update. It takes a second or two, and the weather starts from it.
        private void ReadFirst(MyPlanet planet)
        {
            float low = planet.MinimumRadius, span = Math.Max(planet.MaximumRadius - planet.MinimumRadius, 1f);
            Vector3 middle = planet.SizeInMetresHalf;
            for (int n = 0; n < 96 && _first < N; n++, _first++)
            {
                int at = _first, j = at / W;
                Spot(planet, Dir[at], low, span, middle, out float height, out float wet, out float shift, out string name);
                Ground.TryGetValue(name, out int seen);
                Ground[name] = seen + 1;
                FirstWet[at] = wet;
                FirstHigh[at] = height;

                // Warm at the equator, cold at the poles, colder with height. Degrees, roughly.
                FirstWarm[at] = -15f + 45f * CosLat[j] - 28f * height + shift;
            }

            if (_first < N)
                return;

            _span = span;

            // Cloud height is measured from the low ground, not the average: the average is pulled up by
            // the mountains and sits a kilometre or two over the plains, where most of the planet is.
            // The level that one cell in ten is below.
            var sorted = (float[])FirstHigh.Clone();
            Array.Sort(sorted);
            _lowShare = sorted[N / 10];
            _lowGround = low + span * sorted[N / 10];
            // (Told to the record of which planet this is, so the sky's own sums of the rain go by the same low ground.)
            Planets.Surveyed(planet.EntityId, _lowShare, _lowGround);

            // One cell is one reading, and one odd reading is not a climate: smoothed a little.
            Smooth(FirstWet, W, H, 0.5f, SpareCoarse);
            Smooth(FirstWet, W, H, 0.5f, SpareCoarse);
            Smooth(FirstHigh, W, H, 0.35f, SpareCoarse);
            Smooth(FirstWarm, W, H, 0.35f, SpareCoarse);
            EvenPoles(FirstWet, W, H, CosLat, SpareCoarse);
            EvenPoles(FirstHigh, W, H, CosLat, SpareCoarse);
            EvenPoles(FirstWarm, W, H, CosLat, SpareCoarse);

            // The fine map starts as the coarse reading spread out, and is overwritten spot by spot as the ground is read in detail.
            for (int y = 0; y < FineH; y++)
            {
                float gy = (y + 0.5f) / FineH * H - 0.5f;
                for (int x = 0; x < FineW; x++)
                {
                    float gx = (x + 0.5f) / FineW * W - 0.5f;
                    int at = x + y * FineW;
                    Wet[at] = Between(FirstWet, W, H, gx, gy);
                    High[at] = Between(FirstHigh, W, H, gx, gy);
                    Warm[at] = Between(FirstWarm, W, H, gx, gy);
                    _humid[at] = Saturation(Warm[at]) * (0.35f + 0.5f * Wet[at]);
                    _cloud[at] = 0f;
                }
            }

            var text = new StringBuilder("Weather model: ground of \"" + _name + "\" first read at " + N + " spots (radius "
                + (planet.AverageRadius / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " km; the low ground is at "
                + (_lowGround / 1000f).ToString("0.00", CultureInfo.InvariantCulture) + " km from the middle). Found:");
            foreach (KeyValuePair<string, int> pair in Ground)
                text.Append(' ').Append(pair.Key).Append(' ').Append(100 * pair.Value / N).Append("%;");
            if (!_new)
                text.Append(" Now reading it in detail at " + FN + " spots, a little each update.");
            Plugin.Log(text.ToString());

            // The weather can begin: its stepping goes on a thread of its own from here.
            if (_new)
                GroundKnown();
            _started = true;
            int generation = _generation;
            ulong seed = _seed;
            Task.Factory.StartNew(() => Run(generation, seed, false), TaskCreationOptions.LongRunning);
        }

        // The ground in detail: one spot to each fine cell, as many each update as fit in about a
        // millisecond. They are taken scattered over the whole planet, not row by row, so everywhere
        // sharpens together. The weather goes on running all the while, on what has been read so far.
        private void ReadDetail(MyPlanet planet)
        {
            float low = planet.MinimumRadius, span = Math.Max(planet.MaximumRadius - planet.MinimumRadius, 1f);
            Vector3 middle = planet.SizeInMetresHalf;
            long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
            while (_detail < FN)
            {
                int at = (int)(((long)_detail * 7919L) % FN);      // every cell once, in a scattered order
                int x = at % FineW, y = at / FineW;
                double lat = (0.5 - (y + 0.5) / FineH) * Math.PI, lon = (x + 0.5) / FineW * Math.PI * 2.0 - Math.PI;
                float cosLat = (float)Math.Cos(lat);
                var way = new Vector3(cosLat * (float)Math.Cos(lon), (float)Math.Sin(lat), cosLat * (float)Math.Sin(lon));
                Spot(planet, way, low, span, middle, out float height, out float wet, out float shift, out _);
                High[at] = height;
                Wet[at] = wet;
                Warm[at] = -15f + 45f * cosLat - 28f * height + shift;
                _detail++;
                if ((_detail & 15) == 0 && Stopwatch.GetTimestamp() > until)
                    break;
            }

            if (_detail >= FN)
            {
                // One spot is one reading: a single rock in a meadow is not a patch of dry ground. How wet
                // and how warm are evened out a little between neighbours. How high is left exactly as read:
                // the slopes are what the wind is set against.
                var spare = new float[FN];
                Smooth(Wet, FineW, FineH, 0.5f, spare);
                Smooth(Warm, FineW, FineH, 0.5f, spare);
                Plugin.Log("Weather model: the ground of \"" + _name + "\" is read in detail.");
            }
        }

        private static void Smooth(float[] field, int wide, int tall, float amount, float[] spare)
        {
            for (int j = 0; j < tall; j++)
            {
                int up = Math.Max(j - 1, 0) * wide, down = Math.Min(j + 1, tall - 1) * wide, row = j * wide;
                for (int i = 0; i < wide; i++)
                {
                    int left = (i + wide - 1) % wide, right = (i + 1) % wide;
                    float around = (field[row + left] + field[row + right] + field[up + i] + field[down + i]) * 0.25f;
                    spare[row + i] = field[row + i] + (around - field[row + i]) * amount;
                }
            }

            Array.Copy(spare, field, wide * tall);
        }

        // Towards the poles the cells of a row get narrow: at the last row, a few metres against the
        // best part of a kilometre at the equator. Left alone, each of those slivers goes its own way
        // and the map shows as spokes round the pole. So each row near a pole is averaged along
        // itself, over as many cells as make up the width of one cell at the equator: the model then
        // has the same fineness everywhere on the ground.
        private static void EvenPoles(float[] field, int wide, int tall, float[] cos, float[] spare)
        {
            for (int j = 0; j < tall; j++)
            {
                int reach = Math.Min((int)(0.5f / Math.Max(cos[j], 0.002f)), wide / 2 - 1);
                if (reach < 1)
                    continue;

                int row = j * wide;
                float sum = 0f;
                for (int i = -reach; i <= reach; i++)
                    sum += field[row + (i + wide) % wide];

                float share = 1f / (2 * reach + 1);
                for (int i = 0; i < wide; i++)
                {
                    spare[row + i] = sum * share;
                    sum += field[row + (i + reach + 1) % wide] - field[row + (i - reach + wide) % wide];
                }

                Array.Copy(spare, row, field, row, wide);
            }
        }

        // How much water the air can hold at this warmth, in the model's own units (about 1 at 15 degrees).
        private static float Saturation(float warm)
        {
            return MathHelper.Clamp(0.25f + 0.025f * (warm + 15f), 0.12f, 1.4f);
        }

        // ---- the stepping, on its own thread ----------------------------------------------------------------------

        // `again`: this thread takes over from one that ended on an error, and goes on with the chance where that had got to.
        private void Run(int generation, ulong seed, bool again)
        {
            if (_new)
            {
                RunNew(generation);
                return;
            }

            try
            {
                // The chance is begun here, on the thread that uses it and not where the planet was
                // taken up: the thread of the planet before may still have been in the middle of a
                // step then, and would have drawn from it.
                if (generation == _generation && !again)
                    Seed(seed);

                long handed = 0;
                while (generation == _generation)
                {
                    Faults.Trip(Faults.ModelSteps);
                    int done = 0;
                    if (_runIn > 0)
                    {
                        // Just begun: the model starts from a clear sky, and at a low time speed would take a
                        // long while to make any weather. So it is run on as fast as it will go, for about a
                        // day of its own time, before it settles to the speed set.
                        for (; done < 8 && _runIn > 0 && generation == _generation; done++, _runIn--)
                        {
                            // (The run-in ends now, by the world's clock as it stands when it begins: so the sun goes round evenly all through it, however long it takes.)
                            if (_sunClock == null)
                                _sunClock = SunPath.Beside(_clock + _runIn * (double)StepSeconds);
                            lock (Stepping)
                                Step();
                        }
                    }
                    else
                    {
                        for (; done < 8 && generation == _generation; done++)
                        {
                            lock (Time)
                            {
                                if (_owed < StepSeconds)
                                    break;
                                _sunClock = SunPath.Beside(_clock + _owed);
                                _owed -= StepSeconds;
                            }

                            lock (Stepping)
                                Step();
                        }
                    }

                    // The map goes to the drawing a few times a second while the weather is moving, and now and then when it is not
                    // (the place of the camera and the field being looked at may have changed).
                    long now = Stopwatch.GetTimestamp();
                    if (generation == _generation && ((done > 0 && now - handed > Stopwatch.Frequency / 5) || now - handed > Stopwatch.Frequency / 2))
                    {
                        HandOver();
                        handed = now;
                    }

                    if (done == 0)
                        Thread.Sleep(8);
                }
            }
            catch (Exception ex)
            {
                // The thread ends here. That used to show only as a line in the menu, with the weather standing still for
                // the rest of the session. Now it is marked stopped where the owner sees it, and the game thread starts
                // another when the wait is over (Watch). An older model's thread ending is nobody's concern.
                if (generation == _generation)
                {
                    string then = Faults.Stop(Faults.ModelSteps, ex);
                    Status = "Weather model: its stepping has " + Faults.Says(Faults.ModelSteps);
                    Plugin.Log("Weather model: its stepping thread stopped. " + then + " " + ex);
                    _died = generation;
                }
                else
                {
                    Plugin.Log("Weather model: the stepping thread of a model already let go ended on an error: " + ex);
                }
            }
        }

        // ---- one step of the model --------------------------------------------------------------------------------

        private void Step()
        {
            if (_new)
            {
                StepNew();
                return;
            }

            long began = Stopwatch.GetTimestamp();
            float dt = StepSeconds;
            _clock += dt;
            float radius = _radius, span = _span;
            float turn = (float)(_clock / 3600.0);

            MoveSwirls(dt, radius);
            FindWind(radius);

            // The wind and the rising of the air at each fine cell: the coarse map's, and the rising and
            // sinking that comes of that wind blowing over the slope of the ground right here. A wind
            // of 10 m/s up a slope of one in ten lifts the air at 1 m/s, which is a great deal.
            float cellNorth = MathHelper.Pi * radius / FineH;
            Parallel.For(0, FineH, y =>
            {
                float gy = (y + 0.5f) / FineH * H - 0.5f;
                float cellEast = MathHelper.TwoPi * radius * Math.Max(FineCos[y], 0.02f) / FineW;
                int row = y * FineW, up = Math.Max(y - 1, 0) * FineW, down = Math.Min(y + 1, FineH - 1) * FineW;
                for (int x = 0; x < FineW; x++)
                {
                    float gx = (x + 0.5f) / FineW * W - 0.5f;
                    int at = row + x;
                    float east = Between(WindE, W, H, gx, gy), north = Between(WindN, W, H, gx, gy);
                    float slopeEast = (High[row + (x + 1) % FineW] - High[row + (x + FineW - 1) % FineW]) * span / (2f * cellEast);
                    float slopeNorth = (High[up + x] - High[down + x]) * span / (2f * cellNorth);     // rows run from north to south
                    float climbing = east * slopeEast + north * slopeNorth;                           // m/s upwards
                    AirE[at] = east;
                    AirN[at] = north;
                    float forced = MathHelper.Clamp(climbing / 3.4f, -1f, 1.2f);
                    Climb[at] = Math.Max(forced, 0f);
                    Rise[at] = Between(Lift, W, H, gx, gy) + forced;
                    Low[at] = Between(Deep, W, H, gx, gy);
                }
            });

            // Water rises off wet ground into air that can take more: towards what this ground can keep
            // the air at, nearly full over grass, far from it over sand.
            Parallel.For(0, FineH, y =>
            {
                for (int at = y * FineW, end = at + FineW; at < end; at++)
                {
                    // And the air drawn in to a low brings its water with it from all round, and there is more and more of it
                    // towards the middle: inside a low the air is on its way to being full whatever the ground under it is
                    // like, and gets there several times sooner. That is what lets a low bring a long grey spell to dry
                    // country that makes little cloud of its own. Under a high the sinking air dries out instead.
                    float low = Low[at];
                    float room = Saturation(Warm[at]) * MathHelper.Clamp(0.45f + 0.55f * Wet[at] + 0.5f * low, 0.2f, 1.05f) - _humid[at];
                    if (room > 0f)
                        _humid[at] += room * dt / 3000f * (1f + 2f * Math.Max(low, 0f));
                    else if (low < 0f)
                        _humid[at] += room * Math.Min(1f, dt / 6000f * -low);
                }
            });

            // The wind carries the humidity and the cloud along.
            Carry(ref _humid, dt, radius);
            Carry(ref _cloud, dt, radius);

            float[] humidity = _humid, clouds = _cloud;
            Vector3 sun;
            lock (Sync)
                sun = _sun;
            // (The settings' values as used, worked out afresh as each step begins: this is the model's own thread, and its
            // step uses one set of them from beginning to end whatever the menu does meanwhile.)
            Resolved use = Resolved.Fresh();
            float daily = use.DailyHeating;

            // (For what lands on the ground: the time this step stands for as the player has it, since how fast
            // surfaces cover over and clear is set in the player's seconds. And the one scale on all the rain there is.)
            float laidSeconds = dt / Math.Max(WeatherState.SpeedNow, _runIn > 0 ? 1f : 0.05f);
            float laidBuild = Math.Max(WeatherState.BuildNow, 1f), laidFade = Math.Max(WeatherState.DryingNow, 1f);
            float laidAmount = use.PrecipDensity;
            Parallel.For(0, FineH, y =>
            {
                float gy = (y + 0.5f) / FineH * H;
                float sunEast = sun.X * FineCos[y], sunUpHere = sun.Y * FineSin[y], sunSouth = sun.Z * FineCos[y];
                for (int x = 0; x < FineW; x++)
                {
                    int at = x + y * FineW;
                    float gx = (x + 0.5f) / FineW * W;
                    float lift = Rise[at];

                    // The sun heats the ground: more the higher it stands, more on dry ground than
                    // wet (which spends the heat on drying out), and much less under cloud. The
                    // ground follows it slowly, and cools when it has gone.
                    float sunUp = Math.Max(sunEast * FineCosLon[x] + sunUpHere + sunSouth * FineSinLon[x], 0f);
                    float gets = sunUp * (1f - 0.7f * Math.Min(clouds[at], 1f)) * (1.3f - 0.6f * Wet[at]);
                    float heated = Heat[at] + (gets - Heat[at]) * Math.Min(1f, dt / 7200f);
                    Heat[at] = heated;

                    // How much warmer or colder than its usual that leaves the ground, as a share of
                    // the most (-0.3 at the end of the night to about 1), and in degrees (14 at the most).
                    float eager = Swing(heated, daily);
                    float warmNow = Warm[at] + 14f * eager;

                    // Warm ground sets off lift of its own, in patches that come and go. Ground the
                    // sun has heated sets off far more of them, over more of its area, and ground
                    // that has cooled through the night hardly any: so the rising builds through
                    // the day where the sun is on the land, and dies down after dark. Just where a
                    // patch starts on even ground is still chance, as it is in the air itself.
                    // (Two sizes of it, the smaller turned to lie across the larger, so the patches are
                    // rounded and uneven and do not line up with the rows and columns of the map.)
                    float px = gx * 0.27f + turn * 0.7f, py = gy * 0.27f - turn * 0.4f;
                    float chance = Patch(px, py) * 0.62f + Patch((px * 0.8f - py * 0.6f) * 2.7f + 13.7f, (px * 0.6f + py * 0.8f) * 2.7f + 4.1f) * 0.38f;
                    //
                    // And the air in a low is unsettled: it is already on its way up, and damp, and a patch of rising air
                    // that would have come to nothing outside it goes on up. So inside a low more of these patches start,
                    // the deeper in the more, and they have the low's gathered damp to feed on and not only what the ground
                    // gives: showers and thunderstorms break out in a low over country that seldom has them. Under a high
                    // the sinking air holds them down, and fewer start.
                    float low = Low[at];
                    float unsettled = 0.12f * MathHelper.Clamp(low, 0f, 1.5f) - 0.1f * MathHelper.Clamp(-low, 0f, 1f);
                    float patch = Math.Max(chance - (0.58f - 0.3f * eager - unsettled), 0f) * 3.2f;
                    lift += patch * 0.9f * MathHelper.Clamp((warmNow + 5f) / 30f, 0f, 1f) * (0.2f + 0.8f * Math.Min(Wet[at] + 0.5f * Math.Max(low, 0f), 1f));

                    Updraft[at] = lift;

                    // Lifted air cools and can hold less: what it can no longer hold becomes cloud.
                    float holds = Saturation(Warm[at]) * (1f - 0.6f * MathHelper.Clamp(lift, 0f, 1.2f));
                    float humid = humidity[at], cloud = clouds[at];
                    if (humid > holds)
                    {
                        float forms = (humid - holds) * Math.Min(1f, dt / 300f);
                        cloud += forms;
                        humid -= forms;
                    }

                    // Cloud thins on its own, faster in sinking or dry air.
                    float dries = 0.35f + Math.Max(-lift, 0f) * 3f + MathHelper.Clamp(1f - humid / Math.Max(holds, 0.05f), 0f, 1f);
                    cloud -= cloud * Math.Min(1f, dries * dt / 3600f);

                    // Rain comes of cloud, never the other way about. Cloud that has grown thick sheds
                    // water, which takes the cloud with it. How much of that reaches the ground as rain
                    // goes by how deep the cloud is, and the cloud is deep where the air is rising: a
                    // thick flat sheet gives little, the same cloud heaped up by rising air gives a lot.
                    float sheds = Math.Max(cloud - 0.36f, 0f);
                    cloud -= sheds * Math.Min(1f, dt / 1800f);
                    Rain[at] = MathHelper.Clamp(sheds * 2.4f * (0.3f + 0.7f * MathHelper.Clamp(lift * 1.5f, 0f, 1f)), 0f, 1f);

                    // And what falls lands: as snow on freezing ground, as wet on warmer (the same rule, and the same
                    // paces, as the ground near the camera is kept by: Land.cs). The snow remembers the wind it came in.
                    float falls = MathHelper.Clamp(Rain[at] * laidAmount, 0f, 1f);
                    float snows = falls * Land.Cold(warmNow), rains = falls - snows;
                    LaidWet[at] = Land.Lands(LaidWet[at], rains, laidSeconds, laidBuild, laidFade);

                    float lay = LaidSnow[at];
                    float lies = Land.Lands(lay, snows, laidSeconds, laidBuild, Land.SnowLasts(warmNow) * laidSeconds / dt, true);       // (snow goes by the planet's clock: this step is dt of it)
                    if (lies > lay)
                    {
                        float share = (lies - lay) / Math.Max(lies, 0.001f);
                        LaidE[at] += (AirE[at] - LaidE[at]) * share;
                        LaidN[at] += (AirN[at] - LaidN[at]) * share;
                    }

                    LaidSnow[at] = lies;

                    humidity[at] = MathHelper.Clamp(humid, 0f, 2f);
                    clouds[at] = MathHelper.Clamp(cloud, 0f, 1.5f);
                }
            });

            EvenPoles(_humid, FineW, FineH, FineCos, _spare);
            EvenPoles(_cloud, FineW, FineH, FineCos, _spare);
            _stepMilliseconds = _stepMilliseconds * 0.9 + (Stopwatch.GetTimestamp() - began) * 100.0 / Stopwatch.Frequency;
        }

        // Smooth lumps, 0 to 1.
        private static float Patch(float x, float y)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            float a = Hash(ix, iy), b = Hash(ix + 1, iy), c = Hash(ix, iy + 1), d = Hash(ix + 1, iy + 1);
            return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
        }

        private static float Hash(int x, int y)
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
        }

        // The pressure systems: born now and then where they belong, carried by the band of wind they
        // sit in, drifting towards the pole, growing and fading over their lives.
        private void MoveSwirls(float dt, float radius)
        {
            for (int n = Swirls.Count - 1; n >= 0; n--)
            {
                Swirl swirl = Swirls[n];
                swirl.Age += dt;
                if (swirl.Age >= swirl.Life)
                {
                    Swirls.RemoveAt(n);
                    continue;
                }

                float lat = (float)Math.Asin(MathHelper.Clamp(swirl.At.Y, -1f, 1f));

                // Towards the pole for a low, a little towards the equator for a high; by the size of the
                // planet, so a system crosses some twenty degrees in its life whatever the planet. It
                // stops short of the pole and of the equator: a system never changes hemisphere.
                float degrees = Math.Abs(MathHelper.ToDegrees(lat));
                float drift = radius * 4e-6f * (swirl.Strength > 0f ? MathHelper.Clamp((72f - degrees) / 10f, 0f, 1f) : -0.3f * MathHelper.Clamp((degrees - 12f) / 10f, 0f, 1f));
                float east = Band(lat) * 0.6f, north = lat >= 0f ? drift : -drift;
                var eastWay = Vector3.Normalize(new Vector3(-swirl.At.Z, 0f, swirl.At.X) + new Vector3(1e-5f, 0f, 0f));
                Vector3 northWay = Vector3.Cross(eastWay, swirl.At);
                swirl.At = Vector3.Normalize(swirl.At + (eastWay * east + northWay * north) * (dt / radius));
            }

            int wanted = _checkSystems >= 0 ? _checkSystems : MathHelper.Clamp((int)(Resolved.Now.SkySystems + 0.5f), 0, 10);
            if (Swirls.Count < wanted && Chance() < 0.25)
            {
                // What kind, where, how big and how strong. Not all alike, and not evenly spread between a least and a most
                // either: most systems are middling, a good many are slight, and now and then one is big or fierce. Size
                // and strength each go about their usual value on a bell curve of their own, taken as so many times the
                // usual (so half and double are as likely as each other).
                //
                //   in the middle latitudes: lows and (three in ten) highs, a fifth of the planet's radius to their strongest
                //     wind as a rule, from under a tenth to nearly a half; 14 m/s as a rule, 5 to 34;
                //   near the equator: lows only. Most are slight: a patch of gathered, rising air drifting west with the
                //     trade winds, that hardly turns at all so close to the equator but still brings its sheet of cloud and
                //     its rain. One in a long while is a real storm. From two degrees of the equator to twenty-four.
                //
                // A big system lasts longer than a small one.
                bool tropical = Chance() < 0.3;
                bool high = !tropical && Chance() < 0.3;
                float lat = MathHelper.ToRadians(tropical ? 2f + 22f * (float)Chance() : 32f + 34f * (float)Chance()) * (Chance() < 0.5 ? 1f : -1f);
                float lon = (float)(Chance() * MathHelper.TwoPi);
                float sized = MathHelper.Clamp(0.2f * (float)Math.Exp(0.42 * Bell()), 0.08f, 0.48f);
                float strong = tropical
                    ? MathHelper.Clamp(11f * (float)Math.Exp(0.55 * Bell()), 5f, 40f)
                    : MathHelper.Clamp(14f * (float)Math.Exp(0.4 * Bell()), 5f, 34f);
                Swirls.Add(new Swirl
                {
                    At = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon))),
                    Radius = radius * sized,
                    Strength = (high ? -1f : 1f) * strong,
                    Life = 3600f * MathHelper.Clamp(20f * (float)Math.Pow(sized / 0.2f, 0.8) * (0.75f + 0.5f * (float)Chance()), 8f, 60f),
                });
            }
        }

        // A number on a bell curve about nought, of spread one (four evenly spread numbers added up come very near it).
        private double Bell()
        {
            return (Chance() + Chance() + Chance() + Chance() - 2.0) * 1.7320508;
        }

        // The set wind by latitude, m/s towards the east: easterly near the equator, westerly in the
        // middle latitudes, easterly again and weak near the poles.
        private static float Band(float lat)
        {
            return -13f * (float)Math.Cos(3f * lat) * (float)Math.Pow(Math.Max(Math.Cos(lat), 0.0), 0.4);
        }

        // The wind and the great risings and sinkings of the air, on the coarse map.
        private void FindWind(float radius)
        {
            // How strong the rising at the equator is at each place round it: four or five clumps, drifting
            // west with the easterlies and changing as they go. (Read off a ring, so it joins up all the way round.)
            float days = (float)(_clock / 86400.0);
            for (int i = 0; i < W; i++)
            {
                double angle = i * (Math.PI * 2.0 / W) + days * 0.5;
                float x = (float)Math.Cos(angle), y = (float)Math.Sin(angle);
                float clump = Patch(x * 1.6f + 7.3f, y * 1.6f + 3.1f + days * 0.2f) * 0.6f + Patch(x * 3.4f + 21.7f, y * 3.4f + 9.2f - days * 0.3f) * 0.4f;
                Clump[i] = MathHelper.Clamp((clump - 0.42f) * 3.2f, -0.25f, 1.5f);

                // The belts below do not sit on exact lines of latitude on a real planet: they snake
                // towards the pole in one place and the equator in another, in three or four long waves
                // round the planet that shift slowly, each hemisphere on its own. Radians, about six degrees either way.
                double ring = i * (Math.PI * 2.0 / W);
                float rx = (float)Math.Cos(ring) * 1.1f, ry = (float)Math.Sin(ring) * 1.1f;
                WanderNorth[i] = (Patch(rx + 31.4f, ry + 12.9f + days * 0.15f) - 0.5f) * 0.4f;
                WanderSouth[i] = (Patch(rx + 57.2f, ry + 40.3f - days * 0.15f) - 0.5f) * 0.4f;
            }

            for (int j = 0; j < H; j++)
            {
                // How much of the wander there is here: none at the equator or the poles, most half way between.
                float sway = (float)Math.Sin(2f * Math.Abs(Lat[j]));

                // The air's own rising and sinking by latitude: up in clumps at the equator, where the
                // two sets of easterlies meet; down around 27 degrees, where deserts are; up a little
                // around 58, where the westerlies meet the polar air; gently down everywhere else.
                for (int i = 0; i < W; i++)
                {
                    int at = i + j * W;
                    float lat = Lat[j] + (Lat[j] >= 0f ? WanderNorth[i] : WanderSouth[i]) * sway;
                    float band = Band(lat);
                    float across = 1.8f * (float)Math.Sin(6f * lat);     // a slow drift towards and away from the poles
                    float degrees = Math.Abs(MathHelper.ToDegrees(lat));
                    float equator = 0.55f * (float)Math.Exp(-degrees * degrees / 60f);
                    float turnOver = -0.12f
                        - 0.4f * (float)Math.Exp(-(degrees - 27f) * (degrees - 27f) / 70f)
                        + 0.25f * (float)Math.Exp(-(degrees - 58f) * (degrees - 58f) / 80f);
                    float east = band, north = across, lift = turnOver + equator * Clump[i], deep = 0f;
                    Vector3 here = Dir[at];

                    foreach (Swirl swirl in Swirls)
                    {
                        float cos = Vector3.Dot(here, swirl.At);
                        float away = (float)Math.Acos(MathHelper.Clamp(cos, -1f, 1f)) * radius;
                        float rel = away / swirl.Radius;
                        if (rel > 4f)
                            continue;

                        float grown = (float)Math.Sin(Math.PI * swirl.Age / swirl.Life);

                        // Dies away to nothing by the edge of its reach, so no cell sees it switch on or off.
                        //
                        // And it turns fastest at its middle. The wind rises quickly from nothing at the very centre to its
                        // strongest a little over half way out to the system's own radius, and falls off slowly from there:
                        // so the time the air takes to go once round is shortest near the middle and longer and longer
                        // further out, as it is in a real low, and what is carried round is wound into a spiral, the inner
                        // turns overtaking the outer. (It used to build up slowly from the middle and be strongest at the
                        // radius or beyond: the middle of a low turned slowest of all, and the whole of it went round nearly
                        // as one piece, like a wheel.)
                        float edge = MathHelper.Clamp(4f - rel, 0f, 1f);
                        float speed = swirl.Strength * grown * 1.1f * (1f - (float)Math.Exp(-rel / 0.28f)) * (float)Math.Exp(-Math.Max(rel - 0.5f, 0f) * 0.45f)
                            * edge * edge * (3f - 2f * edge);

                        // Round the middle: the way round depends on the hemisphere. And a little inwards for a low.
                        Vector3 round = Vector3.Cross(swirl.At, here);
                        float length = round.Length();
                        if (length < 1e-5f)
                            continue;

                        // The turning fades to nothing at the equator, as it does on a real planet, so
                        // nothing flips over as a system nears it.
                        float spin = MathHelper.Clamp(swirl.At.Y / 0.12f, -1f, 1f);
                        round *= spin / length;
                        Vector3 inward = (swirl.At - here * cos) / length;
                        Vector3 wind = round * speed + inward * (speed * 0.3f);
                        east += Vector3.Dot(wind, East[at]);
                        north += Vector3.Dot(wind, North[at]);

                        // Air turning in to a low rises; air leaving a high sinks. In a low it rises in
                        // two arms that wind out from the middle, not evenly all round.
                        float arms = 1f;
                        if (swirl.Strength > 0f)
                        {
                            // Measured from east of the middle: systems stop short of the poles, so east is always there.
                            Vector3 one = Vector3.Normalize(new Vector3(-swirl.At.Z, 0f, swirl.At.X) + new Vector3(1e-5f, 0f, 0f));
                            Vector3 two = Vector3.Cross(swirl.At, one);
                            float angle = (float)Math.Atan2(Vector3.Dot(here, two), Vector3.Dot(here, one));
                            arms = 0.45f + 0.75f * MathHelper.Clamp(rel / 0.8f, 0f, 1f) * Math.Max((float)Math.Cos(2f * angle + 3.2f * spin * rel), 0f) + 0.6f * (float)Math.Exp(-rel * rel * 6f);
                        }

                        lift += swirl.Strength / 22f * grown * (float)Math.Exp(-rel * rel * 0.6f) * arms;

                        // And the whole of a low, not its arms only. Air is drawn in towards a low from all round, and what
                        // comes in has to go up: slowly, over the whole breadth of it, far more gently than in its arms. That
                        // slow wide rising is what lays a sheet of cloud over a region for a day or two as a low goes by,
                        // with its rain bands inside it. (There was only the arms and the middle. Round them the low did
                        // nothing but turn the wind: whatever cloud was there already was wound into a spiral, and no more
                        // was made.) A high is the other way about: air sinking over the whole of it, and clear.
                        // Deeper for a stronger system, widest at about one and a half times the radius of its strongest wind.
                        float broad = Math.Min(Math.Abs(swirl.Strength) / 18f, 1.6f) * grown * (float)Math.Exp(-rel * rel * 0.35f) * edge;
                        if (swirl.Strength > 0f)
                        {
                            deep += broad;
                            lift += 0.3f * broad;
                        }
                        else
                            deep -= 0.6f * broad;
                    }

                    WindE[at] = east;
                    WindN[at] = north;
                    Lift[at] = lift;
                    Deep[at] = deep;
                }
            }
        }

        // Carries a fine field along with the wind: each cell takes the value from where its air
        // came from. That place falls between cells, and what is there is read off a smooth curve
        // through the sixteen cells round it, which keeps narrow streaks and sharp edges far better
        // than a straight blend of the nearest four (which blurs a little at every step, and after a
        // few hundred steps has blurred everything fine away). The curve is held between the least and
        // the most of the nearest four, so it cannot make water that was not there.
        private void Carry(ref float[] field, float dt, float radius)
        {
            float[] from = field, into = _spare;
            float cellNorth = MathHelper.Pi * radius / FineH;
            Parallel.For(0, FineH, y =>
            {
                float cellEast = MathHelper.TwoPi * radius * Math.Max(FineCos[y], 0.08f) / FineW;
                for (int x = 0; x < FineW; x++)
                {
                    int at = x + y * FineW;
                    float sx = x - AirE[at] * dt / cellEast;
                    float sy = MathHelper.Clamp(y + AirN[at] * dt / cellNorth, 0f, FineH - 1.001f);      // rows run from north to south
                    int x1 = (int)Math.Floor(sx), y1 = (int)sy;
                    float fx = sx - x1, fy = sy - y1;
                    float wx0 = ((-0.5f * fx + 1f) * fx - 0.5f) * fx, wx1 = (1.5f * fx - 2.5f) * fx * fx + 1f, wx2 = ((-1.5f * fx + 2f) * fx + 0.5f) * fx, wx3 = (0.5f * fx - 0.5f) * fx * fx;
                    float wy0 = ((-0.5f * fy + 1f) * fy - 0.5f) * fy, wy1 = (1.5f * fy - 2.5f) * fy * fy + 1f, wy2 = ((-1.5f * fy + 2f) * fy + 0.5f) * fy, wy3 = (0.5f * fy - 0.5f) * fy * fy;
                    int xa = ((x1 - 1) % FineW + FineW) % FineW, xb = (xa + 1) % FineW, xc = (xa + 2) % FineW, xd = (xa + 3) % FineW;
                    int ra = Math.Max(y1 - 1, 0) * FineW, rb = y1 * FineW, rc = Math.Min(y1 + 1, FineH - 1) * FineW, rd = Math.Min(y1 + 2, FineH - 1) * FineW;
                    float a = from[ra + xa] * wx0 + from[ra + xb] * wx1 + from[ra + xc] * wx2 + from[ra + xd] * wx3;
                    float b = from[rb + xa] * wx0 + from[rb + xb] * wx1 + from[rb + xc] * wx2 + from[rb + xd] * wx3;
                    float c = from[rc + xa] * wx0 + from[rc + xb] * wx1 + from[rc + xc] * wx2 + from[rc + xd] * wx3;
                    float d = from[rd + xa] * wx0 + from[rd + xb] * wx1 + from[rd + xc] * wx2 + from[rd + xd] * wx3;
                    float value = a * wy0 + b * wy1 + c * wy2 + d * wy3;
                    float p = from[rb + xb], q = from[rb + xc], r = from[rc + xb], s = from[rc + xc];
                    float least = Math.Min(Math.Min(p, q), Math.Min(r, s)), most = Math.Max(Math.Max(p, q), Math.Max(r, s));
                    into[at] = value < least ? least : value > most ? most : value;
                }
            });

            _spare = from;
            field = into;
        }

        // A field at a place between cells.
        private static float Between(float[] field, int wide, int tall, float x, float y)
        {
            y = MathHelper.Clamp(y, 0f, tall - 1.001f);
            int x0 = (int)Math.Floor(x), y0 = (int)y;
            float fx = x - x0, fy = y - y0;
            int xa = ((x0 % wide) + wide) % wide, xb = (xa + 1) % wide;
            float top = field[xa + y0 * wide] + (field[xb + y0 * wide] - field[xa + y0 * wide]) * fx;
            float bottom = field[xa + (y0 + 1) * wide] + (field[xb + (y0 + 1) * wide] - field[xa + (y0 + 1) * wide]) * fx;
            return top + (bottom - top) * fy;
        }

        /// <summary>How warm the ground is in a direction from the planet's middle, in degrees, as the sun has left it just now.</summary>
        public static float WarmthAt(Vector3 way)
        {
            float lat = (float)Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)), lon = (float)Math.Atan2(way.Z, way.X);
            float fx = (lon + MathHelper.Pi) / MathHelper.TwoPi * FineW - 0.5f, fy = (0.5f - lat / MathHelper.Pi) * FineH - 0.5f;
            WeatherMap model = _now;
            return Between(model.Warm, FineW, FineH, fx, fy)
                + 14f * Swing(Between(model.Heat, FineW, FineH, fx, fy), Resolved.Now.DailyHeating);
        }

        /// <summary>
        /// What lies on the ground in a direction from the planet's middle: how wet it is, how much snow is on it (each 0 to
        /// 1), and the wind that snow came down in (m/s east and north; nothing where no snow lies). False before the model has begun.
        /// </summary>
        public static bool LaidAt(Vector3 way, out float wet, out float snow, out float windEast, out float windNorth)
        {
            wet = snow = windEast = windNorth = 0f;
            WeatherMap model = _now;
            if (!model._started)
                return false;

            float lat = (float)Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)), lon = (float)Math.Atan2(way.Z, way.X);
            float fx = (lon + MathHelper.Pi) / MathHelper.TwoPi * FineW - 0.5f, fy = (0.5f - lat / MathHelper.Pi) * FineH - 0.5f;
            wet = Between(model.LaidWet, FineW, FineH, fx, fy);
            snow = Between(model.LaidSnow, FineW, FineH, fx, fy);
            windEast = Between(model.LaidE, FineW, FineH, fx, fy);
            windNorth = Between(model.LaidN, FineW, FineH, fx, fy);
            return true;
        }

        // How dry the air is at a cell, as the drawing is told it: 0 holding all it can, 1 bone dry.
        //
        // By how much water the air has against how much it could hold, cold as it is. Cold air cannot hold much: at ten
        // degrees of frost a third of what mild air can. This used to go by the water in the air alone, so cold air was
        // always dry air however near to full it was, and the drawing did with it what it does with dry air: it lifted the
        // cloud base a kilometre or two, and dried up what fell from the cloud on its way down. Over frozen ground nine
        // tenths of every fall of snow was gone before it reached the ground: curtains hanging in the air and fading out,
        // and hardly ever a snowstorm, though the weather had as much falling over the cold country as over the mild.
        // (Air warm enough to hold the full measure, fifteen degrees and over, is counted as it always was.)
        private float DryShare(int at)
        {
            return 1f - MathHelper.Clamp(_humid[at] / MathHelper.Clamp(Saturation(Warm[at]), 0.05f, 1f), 0f, 1f);
        }

        // ---- out to the drawing side, and to the menu -------------------------------------------------------------

        /// <summary>For looking at outside the game: the map of the model as it stands, as the drawing would get it.</summary>
        public static void BuildNow(byte[] into)
        {
            _now.Fill(into, 0);
        }

        // The stepping thread: the map for the drawing, what the weather is where the camera is, and the line for the menu.
        private void HandOver()
        {
            HandConditions();
            Fill(Work, WeatherState.SkyShow);
            Vector3 way;
            bool another = !_new || AnotherMap();
            lock (Sync)
            {
                System.Buffer.BlockCopy(Work, 0, Shared, 0, Shared.Length);
                if (another)
                    _sharedVersion++;
                _ready = true;
                way = _cameraWay;
            }

            // What it is doing where the camera is: between the four cells round it, so nothing steps as a cell edge is crossed.
            float lat = (float)Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)), lon = (float)Math.Atan2(way.Z, way.X);
            float fx = (lon + MathHelper.Pi) / MathHelper.TwoPi * FineW - 0.5f, fy = (0.5f - lat / MathHelper.Pi) * FineH - 0.5f;
            float windEast = Between(AirE, FineW, FineH, fx, fy), windNorth = Between(AirN, FineW, FineH, fx, fy);
            if (_new)
                WindNew(fx, fy, ref windEast, ref windNorth);
            // The wind near the ground is also what the weather over it is doing. Air is drawn in
            // towards where it is rising, from all round, to replace what goes up; and under
            // rain the air the rain drags down hits the ground and spreads outwards, hard. So
            // the wind here leans towards stronger rising near by and away from heavier rain,
            // by how fast each changes across the couple of kilometres round the camera.
            // (At the size of the model's cells: it knows a rising place, not each tower in it.)
            float inEast = Between(Updraft, FineW, FineH, fx + 2f, fy) - Between(Updraft, FineW, FineH, fx - 2f, fy);
            float inNorth = Between(Updraft, FineW, FineH, fx, fy - 2f) - Between(Updraft, FineW, FineH, fx, fy + 2f);
            float outEast = Between(Rain, FineW, FineH, fx - 2f, fy) - Between(Rain, FineW, FineH, fx + 2f, fy);
            float outNorth = Between(Rain, FineW, FineH, fx, fy + 2f) - Between(Rain, FineW, FineH, fx, fy - 2f);
            float drawnEast = inEast * 6f + outEast * 14f, drawnNorth = inNorth * 6f + outNorth * 14f;
            float drawn = (float)Math.Sqrt(drawnEast * drawnEast + drawnNorth * drawnNorth);
            if (drawn > 12f)
            {
                drawnEast *= 12f / drawn;
                drawnNorth *= 12f / drawn;
                drawn = 12f;
            }

            HereDrawn = drawn;
            HereRising = Math.Max(Between(Updraft, FineW, FineH, fx, fy), 0f);
            windEast += drawnEast;
            windNorth += drawnNorth;
            float cosLat = (float)Math.Cos(lat), sinLat = (float)Math.Sin(lat), cosLon = (float)Math.Cos(lon), sinLon = (float)Math.Sin(lon);
            HereWind = new Vector3(-sinLon, 0f, cosLon) * windEast + new Vector3(-sinLat * cosLon, cosLat, -sinLat * sinLon) * windNorth;
            HereRain = MathHelper.Clamp(Between(Rain, FineW, FineH, fx, fy), 0f, 1f);
            HereCloud = Math.Max(Between(_cloud, FineW, FineH, fx, fy), 0f);
            HereWarmth = Between(Warm, FineW, FineH, fx, fy) + 14f * Swing(Between(Heat, FineW, FineH, fx, fy), Resolved.Now.DailyHeating);
            // How damp the air is here: what it holds against what it could hold at this warmth (0 dry, 1 holding all it can).
            HereDamp = _new ? DampNew(fx, fy) : MathHelper.Clamp(Between(_humid, FineW, FineH, fx, fy) / Math.Max(Saturation(HereWarmth), 0.05f), 0f, 1.2f);
            HereSnow = Between(LaidSnow, FineW, FineH, fx, fy);
            HereWetGround = Between(LaidWet, FineW, FineH, fx, fy);
            float fromE = Between(LaidE, FineW, FineH, fx, fy), fromN = Between(LaidN, FineW, FineH, fx, fy);
            HereSnowFrom = (MathHelper.ToDegrees((float)Math.Atan2(fromE, fromN)) + 540f) % 360f;       // (the way it came from: against the wind)
            HereValid = true;
            if (_new)
            {
                StatusNew(lat, fx, fy);
                return;
            }

            float cover = 0f, wetting = 0f, whole = 0f;
            for (int y = 0; y < FineH; y++)
            {
                float area = FineCos[y];
                for (int at = y * FineW, end = at + FineW; at < end; at++)
                {
                    cover += MathHelper.Clamp(_cloud[at], 0f, 1f) * area;
                    wetting += Rain[at] > 0.05f ? area : 0f;
                }

                whole += area * FineW;
            }

            int runIn = _runIn;
            Status = "Weather model: \"" + _name + "\", " + (runIn > 0 ? "letting the weather build up (" + (100 - 100 * runIn / RunIn) + "%), " : string.Empty)
                + "day " + (_clock / 86400.0).ToString("0.00", CultureInfo.InvariantCulture)
                + ", " + Swirls.Count + " pressure systems, cloud over " + (100f * cover / whole).ToString("0", CultureInfo.InvariantCulture)
                + "% of the planet, raining over " + (100f * wetting / whole).ToString("0", CultureInfo.InvariantCulture) + "%."
                + "\nUnder you (latitude " + MathHelper.ToDegrees(lat).ToString("0", CultureInfo.InvariantCulture) + "): cloud "
                + HereCloud.ToString("0.00", CultureInfo.InvariantCulture) + ", rain " + HereRain.ToString("0.00", CultureInfo.InvariantCulture)
                + ", humidity " + Between(_humid, FineW, FineH, fx, fy).ToString("0.00", CultureInfo.InvariantCulture)
                + ", ground wetness " + Between(Wet, FineW, FineH, fx, fy).ToString("0.00", CultureInfo.InvariantCulture)
                + ", " + Between(Warm, FineW, FineH, fx, fy).ToString("0", CultureInfo.InvariantCulture) + " degrees, wind "
                + Math.Sqrt(windEast * windEast + windNorth * windNorth).ToString("0", CultureInfo.InvariantCulture) + " m/s, air rising "
                + Between(Rise, FineW, FineH, fx, fy).ToString("0.00", CultureInfo.InvariantCulture) + "."
                + "\nGround read in detail: " + (100L * _detail / FN) + "%. A step of the weather takes "
                + _stepMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms, on a thread of its own.";
        }

        // The map as bytes. For the cloud view: cloud, rain, and the wind (east, north; 40 m/s either
        // way), which the drawing uses to pull the fine structure of the cloud along with the air. For
        // one of the model's own fields: cloud, rain, the field, and the wetness of the ground.
        private void Fill(byte[] into, int show)
        {
            if (_new)
                Filled();
            float[] looked = null;
            float dailyNow = Resolved.Now.DailyHeating;
            if (show != 0)
            {
                looked = Looked;
                // (The views past these are of the conditions, and are read from them.)
                for (int at = 0, end = ConditionViews.Look(show, looked) ? 0 : FN; at < end; at++)
                {
                    switch (show)
                    {
                        case 1: looked[at] = Wet[at]; break;
                        case 2: looked[at] = (Warm[at] + 14f * Swing(Heat[at], dailyNow) + 30f) / 70f; break;     // as the sun has left it just now
                        case 3: looked[at] = _humid[at] / 1.2f; break;
                        case 4: looked[at] = (float)Math.Sqrt(AirE[at] * AirE[at] + AirN[at] * AirN[at]) / 35f; break;
                        case 5: looked[at] = 0.5f + Rise[at] * 0.5f; break;
                        default: looked[at] = High[at]; break;
                    }
                }
            }

            float[] clouds = _cloud, humid = _humid;
            float span = _span, lowShare = _lowShare, liftSpan = Math.Max(LiftSpan, 1f);

            Parallel.For(0, FineH, y =>
            {
                for (int x = 0; x < FineW; x++)
                {
                    int at = x + y * FineW, o = at * 4;
                    float amount = Math.Max(clouds[at], 0f);

                    into[o] = (byte)(MathHelper.Clamp(amount, 0f, 1f) * 255f);
                    into[o + 1] = (byte)(MathHelper.Clamp(Rain[at], 0f, 1f) * 255f);
                    if (looked == null)
                    {
                        into[o + 2] = (byte)(MathHelper.Clamp(0.5f + AirE[at] / 80f, 0f, 1f) * 255f);
                        into[o + 3] = (byte)(MathHelper.Clamp(0.5f + AirN[at] / 80f, 0f, 1f) * 255f);
                    }
                    else
                    {
                        into[o + 2] = (byte)(MathHelper.Clamp(looked[at], 0f, 1f) * 255f);
                        into[o + 3] = (byte)(MathHelper.Clamp(Wet[at], 0f, 1f) * 255f);
                    }

                    // How high the base of the cloud is here, over the height set for it. Cloud begins
                    // where rising air has cooled enough, and that is so far above the ground the air
                    // started from: so the base rides up over high ground. And the drier the air, the
                    // further it has to rise first. (The drawing takes this over a few kilometres round,
                    // so the base follows the lie of the land and not each peak.)
                    if (into.Length >= FN * 8)
                    {
                        float ground = Math.Max(High[at] - lowShare, 0f) * span;
                        float dry = DryLift * DryShare(at);
                        into[FN * 4 + at * 4] = (byte)(MathHelper.Clamp(ground / liftSpan, 0f, 1f) * 255f);
                        into[FN * 4 + at * 4 + 1] = (byte)(dry / DryLift * 255f);
                        into[FN * 4 + at * 4 + 2] = (byte)(MathHelper.Clamp(Updraft[at] / UpdraftSpan, 0f, 1f) * 255f);
                        into[FN * 4 + at * 4 + 3] = (byte)(MathHelper.Clamp(Climb[at] / 1.2f, 0f, 1f) * 255f);
                    }

                    // And four more: how much of what falls here is snow (by how cold the ground is just now: all of it at
                    // freezing, none a degree or two over), so the drawing can let it fall as snow falls; then the snow and
                    // the wet lying on the ground here.
                    if (into.Length >= FN * 12)
                    {
                        into[FN * 8 + at * 4] = (byte)(Land.Cold(Warm[at] + 14f * Swing(Heat[at], dailyNow)) * 255f);
                        into[FN * 8 + at * 4 + 1] = (byte)(MathHelper.Clamp(LaidSnow[at], 0f, 1f) * 255f);
                        into[FN * 8 + at * 4 + 2] = (byte)(MathHelper.Clamp(LaidWet[at], 0f, 1f) * 255f);
                        into[FN * 8 + at * 4 + 3] = 255;
                    }
                }
            });
        }

        // ---- the state copied out, and put back -------------------------------------------------------------------
        //
        // The whole of one planet's weather as plain bytes: a number that says what this is, the number of this
        // layout, and then blocks, each with a name, a length and its contents. Whoever reads it finds its blocks by
        // name, so a block it does not know is passed over, and one it needs and does not find means the state is not
        // taken up (the weather then begins afresh). Numbers are kept whole, bit for bit: put back and run on, the
        // weather comes out exactly as if it had never been copied (tools\state-check.ps1 holds it to that).
        //
        // It crosses a hot reload in this form, since the next copy of the plugin shares no types with this one. It is
        // also what the world's save is to be made of later. Kept in memory only for now: nothing here guards against
        // a damaged file.

        private const int PackMagic = 0x4D575357;       // the letters WSWM
        private const int PackLayout = 1;               // goes up when a block changes its meaning or its form

        // The fine fields that are kept, by the names they go under. The first ten are what the weather to come is
        // worked out from. The ones named "now" are worked out afresh by every step and nothing to come depends on
        // them; they are kept too so that the map given out before the first step afterwards is the one given out
        // last, and not one with no rain and no wind in it. (The coarse map is not kept: every step makes all of it
        // before anything reads it.)
        private KeyValuePair<string, float[]>[] Kept()
        {
            return new[]
            {
                new KeyValuePair<string, float[]>("ground.wet", Wet), new KeyValuePair<string, float[]>("ground.high", High),
                new KeyValuePair<string, float[]>("ground.warm", Warm), new KeyValuePair<string, float[]>("ground.heat", Heat),
                new KeyValuePair<string, float[]>("air.humid", _humid), new KeyValuePair<string, float[]>("air.cloud", _cloud),
                new KeyValuePair<string, float[]>("laid.snow", LaidSnow), new KeyValuePair<string, float[]>("laid.wet", LaidWet),
                new KeyValuePair<string, float[]>("laid.east", LaidE), new KeyValuePair<string, float[]>("laid.north", LaidN),
                new KeyValuePair<string, float[]>("now.rain", Rain), new KeyValuePair<string, float[]>("now.east", AirE),
                new KeyValuePair<string, float[]>("now.north", AirN), new KeyValuePair<string, float[]>("now.rise", Rise),
                new KeyValuePair<string, float[]>("now.climb", Climb), new KeyValuePair<string, float[]>("now.updraft", Updraft),
            };
        }

        /// <summary>
        /// This planet's weather as it stands, as plain bytes. To be called between two steps (holding Stepping, or on
        /// the thread that steps it), and only once the first reading of the ground is done.
        /// </summary>
        internal byte[] Pack()
        {
            if (_new)
                return PackNew();

            double owed;
            lock (Time)
                owed = _owed;

            using (var stream = new MemoryStream(FN * 4 * 17))
            using (var w = new BinaryWriter(stream, Encoding.UTF8))
            {
                w.Write(PackMagic);
                w.Write(PackLayout);
                Block(w, "planet", b => { b.Write(_key); b.Write(_seed); b.Write(_radius); b.Write(_name ?? "?"); });
                Block(w, "clock", b => { b.Write(_clock); b.Write(owed); b.Write(_runIn); b.Write(_chance); });
                Block(w, "survey", b => { b.Write(_span); b.Write(_lowShare); b.Write(_lowGround); b.Write(_first); b.Write(_detail); });
                Block(w, "systems", b =>
                {
                    b.Write(Swirls.Count);
                    foreach (Swirl swirl in Swirls)
                    {
                        b.Write(swirl.At.X); b.Write(swirl.At.Y); b.Write(swirl.At.Z);
                        b.Write(swirl.Radius); b.Write(swirl.Strength); b.Write(swirl.Age); b.Write(swirl.Life);
                    }
                });

                foreach (KeyValuePair<string, float[]> field in Kept())
                {
                    var bytes = new byte[field.Value.Length * 4];
                    System.Buffer.BlockCopy(field.Value, 0, bytes, 0, bytes.Length);
                    w.Write(field.Key);
                    w.Write(bytes.Length);
                    w.Write(bytes);
                }

                w.Flush();
                return stream.ToArray();
            }
        }

        private static void Block(BinaryWriter into, string name, Action<BinaryWriter> write)
        {
            using (var part = new MemoryStream())
            using (var w = new BinaryWriter(part, Encoding.UTF8))
            {
                write(w);
                w.Flush();
                into.Write(name);
                into.Write((int)part.Length);
                into.Write(part.GetBuffer(), 0, (int)part.Length);
            }
        }

        // The blocks of a packed state, by name; null (and why) if it is not one, or is of another layout.
        private static Dictionary<string, byte[]> Blocks(byte[] packed, out string why)
        {
            why = null;
            var blocks = new Dictionary<string, byte[]>();
            using (var r = new BinaryReader(new MemoryStream(packed, false), Encoding.UTF8))
            {
                if (packed.Length < 8 || r.ReadInt32() != PackMagic)
                {
                    why = "it is not a weather state";
                    return null;
                }

                int layout = r.ReadInt32();
                if (layout != PackLayout)
                {
                    why = "its layout is number " + layout + " and this build's is number " + PackLayout;
                    return null;
                }

                while (r.BaseStream.Position < r.BaseStream.Length)
                {
                    string name = r.ReadString();
                    int length = r.ReadInt32();
                    if (length < 0 || length > r.BaseStream.Length - r.BaseStream.Position)
                    {
                        why = "it is cut short in \"" + name + "\"";
                        return null;
                    }

                    blocks[name] = r.ReadBytes(length);
                }
            }

            return blocks;
        }

        private static BinaryReader Open(Dictionary<string, byte[]> blocks, string name)
        {
            if (!blocks.TryGetValue(name, out byte[] bytes))
                throw new InvalidDataException("it has no \"" + name + "\"");
            return new BinaryReader(new MemoryStream(bytes, false), Encoding.UTF8);
        }

        /// <summary>
        /// A planet's weather made again from its plain bytes, as a new object that shares nothing with the one the
        /// bytes were taken from. Null, with the reason, if the bytes are not a state this build can take up.
        /// </summary>
        internal static WeatherMap Unpack(byte[] packed, out string why)
        {
            try
            {
                Dictionary<string, byte[]> blocks = Blocks(packed, out why);
                if (blocks == null)
                    return null;
                if (blocks.ContainsKey("new"))
                    return UnpackNew(blocks);

                var model = new WeatherMap();
                using (BinaryReader b = Open(blocks, "planet"))
                {
                    model._key = b.ReadInt64();
                    model._seed = b.ReadUInt64();
                    model._radius = b.ReadSingle();
                    model._name = b.ReadString();
                }

                using (BinaryReader b = Open(blocks, "clock"))
                {
                    model._clock = b.ReadDouble();
                    model._owed = b.ReadDouble();
                    model._runIn = b.ReadInt32();
                    model._chance = b.ReadUInt64();
                }

                using (BinaryReader b = Open(blocks, "survey"))
                {
                    model._span = b.ReadSingle();
                    model._lowShare = b.ReadSingle();
                    model._lowGround = b.ReadSingle();
                    model._first = b.ReadInt32();
                    model._detail = b.ReadInt32();
                }

                using (BinaryReader b = Open(blocks, "systems"))
                {
                    int count = b.ReadInt32();
                    if (count < 0 || count > 64)
                        throw new InvalidDataException("it has " + count + " pressure systems");
                    for (int n = 0; n < count; n++)
                    {
                        var swirl = new Swirl { At = new Vector3(b.ReadSingle(), b.ReadSingle(), b.ReadSingle()) };
                        swirl.Radius = b.ReadSingle();
                        swirl.Strength = b.ReadSingle();
                        swirl.Age = b.ReadSingle();
                        swirl.Life = b.ReadSingle();
                        model.Swirls.Add(swirl);
                    }
                }

                foreach (KeyValuePair<string, float[]> field in model.Kept())
                {
                    if (!blocks.TryGetValue(field.Key, out byte[] bytes) || bytes.Length != field.Value.Length * 4)
                        throw new InvalidDataException("it has no \"" + field.Key + "\" of this build's size");
                    System.Buffer.BlockCopy(bytes, 0, field.Value, 0, bytes.Length);
                }

                if (model._first < N || model._chance == 0)
                    throw new InvalidDataException("it was taken before the weather had begun");

                model._started = true;
                return model;
            }
            catch (Exception ex)
            {
                why = ex is InvalidDataException ? ex.Message : "it could not be read: " + ex.Message;
                return null;
            }
        }

        // The weather the copy of the plugin before this one left for this planet, if it left any that can be taken up.
        private static WeatherMap TakeBack(long key, ulong seed, float radius)
        {
            try
            {
                if (!(ReloadRecord.Take("model", true) is byte[] packed))
                    return null;

                WeatherMap kept = Unpack(packed, out string why);
                if (kept != null && (kept._key != key || kept._seed != seed || kept._radius != radius))
                {
                    why = kept._key == key && kept._new != NewWeather.On ? "it is the " + (kept._new ? "new" : "old") + " weather system's" : "it is the weather of another planet, \"" + kept._name + "\"";
                    kept = null;
                }

                if (kept == null)
                    Plugin.Log("Weather model: the weather left by the copy of the plugin before is not taken up (" + why + "). It begins afresh.");
                return kept;
            }
            catch (Exception ex)
            {
                Plugin.Log("Weather model: the weather left by the copy of the plugin before could not be taken up: " + ex);
                return null;
            }
        }

        // A short number that stands for some bytes: the same bytes give the same number, in any copy of the plugin.
        private static string Mark(byte[] bytes)
        {
            ulong hash = 14695981039346656037UL;
            for (int n = 0; n < bytes.Length; n++)
                hash = (hash ^ bytes[n]) * 1099511628211UL;
            return hash.ToString("X16", CultureInfo.InvariantCulture);
        }

        // This weather in a few words, with a number that stands for the whole of its state.
        private string Print()
        {
            return "day " + (_clock / 86400.0).ToString("0.000", CultureInfo.InvariantCulture) + ", " + (_new ? _air.LowCount + " lows" : Swirls.Count + " pressure systems") + ", state " + Mark(Pack());
        }

        private void Advance(int steps)
        {
            for (int n = 0; n < steps; n++)
                Step();
        }

        // The names of the blocks in which two packed states are not the same bytes (or are in one and not the other).
        private static string Unlike(byte[] one, byte[] other)
        {
            Dictionary<string, byte[]> a = Blocks(one, out _), b = Blocks(other, out _);
            if (a == null || b == null)
                return "not a state";

            var names = new List<string>();
            foreach (KeyValuePair<string, byte[]> pair in a)
            {
                if (!b.TryGetValue(pair.Key, out byte[] theirs) || !Same(pair.Value, theirs))
                    names.Add(pair.Key);
            }

            foreach (string name in b.Keys)
            {
                if (!a.ContainsKey(name))
                    names.Add(name);
            }

            return string.Join(", ", names);
        }

        private static bool Same(byte[] one, byte[] other)
        {
            if (one.Length != other.Length)
                return false;
            for (int n = 0; n < one.Length; n++)
            {
                if (one[n] != other[n])
                    return false;
            }

            return true;
        }

        private static bool Same(float[] one, float[] other)
        {
            for (int n = 0; n < one.Length; n++)
            {
                // (Compared as the numbers they are: these are not kept as bytes anywhere.)
                if (one[n] != other[n] && !(float.IsNaN(one[n]) && float.IsNaN(other[n])))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// For the check outside the game (tools\state-check.ps1). The made-up planet's weather is run `first` steps,
        /// copied out to plain bytes, made again from them as a new object, and that is run `then` steps more. What
        /// comes of it must be the same, bit for bit, as the same weather run first + then steps without a break:
        /// if it is not, something the weather depends on is not in the state. Then the same again with one thing
        /// spoiled in the copy each time, each of which must show, so that the check is known to be able to fail.
        /// A line for each thing looked at, beginning ok or FAULT.
        /// </summary>
        public static string StateCheck(int first, int then)
        {
            if (NewWeather.On)
                return StateCheckNew(first, then);
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');

            // (The settings' values as used are worked out now, as SelfCheck does.)
            Resolved.Fresh();
            try
            {
                var watch = Stopwatch.StartNew();
                var straight = new WeatherMap();
                straight.MakeUp();
                straight.Advance(first + then);
                byte[] wanted = straight.Pack();
                var wantedMap = new byte[FN * 12];
                straight.Fill(wantedMap, 0);
                said.Append("  " + (first + then) + " steps without a break: " + straight.Print() + " (" + wanted.Length + " bytes; "
                    + (watch.Elapsed.TotalMilliseconds / Math.Max(first + then, 1)).ToString("0.0", CultureInfo.InvariantCulture) + " ms a step)\n");

                var begun = new WeatherMap();
                begun.MakeUp();
                begun.Advance(first);
                byte[] middle = begun.Pack();
                said.Append("  " + first + " steps, then copied out: " + begun.Print() + "\n");

                WeatherMap back = Unpack(middle, out string why);
                Line(back != null, "the bytes are made into a weather again" + (back == null ? " (" + why + ")" : string.Empty));
                if (back == null)
                    return said.ToString();

                Line(!ReferenceEquals(back._humid, begun._humid) && !ReferenceEquals(back.Swirls, begun.Swirls) && !ReferenceEquals(back.Heat, begun.Heat),
                    "it is a new object, sharing no field with the one it was copied from");
                string apart = Unlike(middle, back.Pack());
                Line(apart.Length == 0, "copied out again at once it is the same bytes" + (apart.Length == 0 ? string.Empty : " (not the same: " + apart + ")"));

                // (The object the copy was taken from is spoiled, to show the copy does not lean on it.)
                Array.Clear(begun._humid, 0, FN);
                Array.Clear(begun._cloud, 0, FN);
                begun.Swirls.Clear();

                back.Advance(then);
                byte[] got = back.Pack();
                apart = Unlike(wanted, got);
                Line(apart.Length == 0, "put back and run " + then + " steps more: " + back.Print()
                    + (apart.Length == 0 ? ", every kept block the same as without a break" : ". NOT the same as without a break in: " + apart));
                var gotMap = new byte[FN * 12];
                back.Fill(gotMap, 0);
                Line(Same(wantedMap, gotMap), "the map as the drawing would be given it is the same, byte for byte");
                Line(Same(straight.WindE, back.WindE) && Same(straight.WindN, back.WindN) && Same(straight.Lift, back.Lift) && Same(straight.Deep, back.Deep) && Same(straight.Low, back.Low),
                    "the coarse map (wind, lift, lows), which is not kept, has been made the same again");

                // The check itself, checked: with any one of these spoiled in the copy, what comes of it must differ.
                var spoils = new[]
                {
                    new KeyValuePair<string, Action<WeatherMap>>("the chance one draw further on", m => m.Chance()),
                    new KeyValuePair<string, Action<WeatherMap>>("the clock one step late", m => m._clock -= StepSeconds),
                    new KeyValuePair<string, Action<WeatherMap>>("one pressure system left out", m => { if (m.Swirls.Count > 0) m.Swirls.RemoveAt(0); }),
                    new KeyValuePair<string, Action<WeatherMap>>("the ground's heat forgotten", m => Array.Clear(m.Heat, 0, FN)),
                    new KeyValuePair<string, Action<WeatherMap>>("the humidity of one cell changed", m => m._humid[FN / 2 + FineW / 3] += 0.25f),
                    new KeyValuePair<string, Action<WeatherMap>>("the lying snow forgotten", m => Array.Clear(m.LaidSnow, 0, FN)),
                };

                foreach (KeyValuePair<string, Action<WeatherMap>> spoil in spoils)
                {
                    WeatherMap spoiled = Unpack(middle, out _);
                    spoil.Value(spoiled);
                    spoiled.Advance(then);
                    apart = Unlike(wanted, spoiled.Pack());
                    Line(apart.Length > 0, "put back with " + spoil.Key + ", it does not come out the same" + (apart.Length > 0 ? " (differs in: " + apart + ")" : " (IT DOES: the check cannot see this)"));
                }

                // And a state this build cannot take up is refused, with the reason, and not half read.
                byte[] other = (byte[])middle.Clone();
                other[4] ^= 0x40;
                Line(Unpack(other, out why) == null, "bytes of another layout are refused (" + why + ")");
                var cut = new byte[middle.Length / 2];
                Array.Copy(middle, cut, cut.Length);
                Line(Unpack(cut, out why) == null, "bytes cut short are refused (" + why + ")");
            }
            finally
            {
                // (MakeUp fixes the count of pressure systems for the made-up planet. Whatever happens, the setting counts again afterwards.)
                _checkSystems = -1;
            }

            return said.ToString();
        }

        /// <summary>
        /// For tools\hotreload-check.ps1, in the copy of the plugin that is about to be unloaded: the made-up planet's
        /// weather is run some steps and held to be handed on at unload, as a real planet's is. Says what it is.
        /// </summary>
        public static string TestHold(int steps)
        {
            SelfCheck(steps, out _);
            _testHeld = _now;
            return _testHeld.Print();
        }

        /// <summary>
        /// For tools\hotreload-check.ps1, in the copy loaded next: takes up the weather the copy before left, as Begin
        /// does for a real planet, and says what it is. "nothing" if none was left or it could not be taken up.
        /// </summary>
        public static string TestTaken()
        {
            WeatherMap kept = TakeBack(0L, NewWeather.On ? TestSeed ^ NewMark : TestSeed, Planets.MadeUpFacts(Sky.TestRadius, 7000f).Radius);
            if (kept == null)
                return "nothing";
            _now = kept;
            return kept.Print();
        }
    }
}
