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

        // ---- the coarse map: the wind and the great risings and sinkings of the air -------------------------------

        private readonly float[] WindE = new float[N], WindN = new float[N], Lift = new float[N];
        // How far inside a low each place is (above nought, to about one and a half at the middle of a deep one), or a high
        // (below nought): on the coarse map, and brought to each fine cell. See FindWind and Step.
        private readonly float[] Deep = new float[N], Low = new float[FN];
        private readonly float[] FirstWet = new float[N], FirstHigh = new float[N], FirstWarm = new float[N];
        private static readonly Vector3[] Dir = new Vector3[N], East = new Vector3[N], North = new Vector3[N];
        private static readonly float[] CosLat = new float[H], Lat = new float[H];
        private readonly float[] SpareCoarse = new float[N];

        // ---- the fine map: the ground, and the water in the air -----------------------------------------------------

        private readonly float[] Wet = new float[FN], High = new float[FN], Warm = new float[FN];
        private static readonly float[] FineCos = new float[FineH];
        private float[] _humid = new float[FN], _cloud = new float[FN];
        private float[] _spare = new float[FN];
        private readonly float[] Rain = new float[FN], AirE = new float[FN], AirN = new float[FN], Rise = new float[FN];
        private readonly byte[] GroundHumidity = new byte[FN];  // relative humidity for the ground mist, 255 at saturation
        private readonly float[] Updraft = new float[FN];    // all the rising there is at each place: the great risings, the wind climbing slopes, and warm ground setting off its own
        private readonly float[] Looked = new float[FN];

        private static readonly float[] FineSin = new float[FineH], FineCosLon = new float[FineW], FineSinLon = new float[FineW];

        // What the planet's weather is begun from: a number that stands for the planet (Identity, then SeedNew), so the same
        // planet is given the same weather each time it is begun afresh.
        private ulong _seed = TestSeed;
        private const ulong TestSeed = 0x57530C10D5EEDUL;   // for the made-up planet of SelfCheck: any number, so long as it stays the same
        private static int _checkSystems = -1;             // while SelfCheck runs: how many pressure systems it keeps going, whatever the setting says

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
        private double _owed;                       // planet time not yet stepped (of the new weather: from its model's clock to the clock that is shown, which is less than nothing. See WeatherMap.Pace.cs)
        private static long _lastTicks;
        private double _clock;                      // planet time since the model started, seconds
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
        /// body it is looked at: for what is said of that ground, and for nothing that happens where the camera is.
        /// </summary>
        public static bool UnderKnown => _underKnown;
        private static volatile bool _underKnown;
        public static float HereRain;
        public static float HereCloud;
        public static Vector3 HereWind;
        public static float HereLow;                // how much of the sky low cloud fills where the camera is, by the conditions, 0 to 1
        public static float HereWarmth = 10f;       // how warm a surface is where the camera is, at the height the camera is at, degrees (WarmthAt)
        public static float HereGround = 10f;       // how warm the ground is under the camera where it lies as high as the land round about, degrees
        public static float HereDamp = 0.5f;        // how damp the air is where the camera is: what it holds against what it could (0 dry, 1 full)
        public static float HereRising;     // how hard the air is rising where the camera is (0 = not at all, 1 = hard)

        /// <summary>
        /// Render thread: the planet the map is of, and the map itself if it has changed since
        /// `version`. Four bytes a cell: cloud, rain, and either the wind (east, north) or the field chosen to look at.
        /// After all of those, four more bytes a cell: how far the cloud base is raised there by high ground (a share of GroundLift) and by dry air (a share of DryLift), how hard the air is rising there (a share of UpdraftSpan; sinking air is 0), and the ground mist's relative humidity (1 = saturated).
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

        private static MySession _inWorld;      // the world at the last update, null for none (game thread)

        public static void Update()
        {
            try
            {
                // The world has been left: what stopped in it is forgotten, the model's own parts and the drawing's, so
                // that a part stopped for good there is not found still stopped in the next world. (This comes before
                // the test below, which would otherwise return first. It is done on leaving and not for as long as
                // there is no world: the checks outside the game stop parts with no world at all.)
                // A world can also be loaded over another, or over an earlier save of itself, from the menu in the game. The game
                // does that within one update, and there is none of ours in between with no world. So the worlds themselves are
                // compared, and the weather of the one before is let go here: it is not to go on in this one.
                MySession inWorld = MySession.Static;
                if (_inWorld != null && !ReferenceEquals(_inWorld, inWorld))
                {
                    Stop("Weather model: off.");
                    Faults.Clear(Faults.Ground);
                    Faults.Clear(Faults.GroundRecord);
                    Faults.Clear(Faults.WorldKeeping);
                    Faults.Clear(Faults.Model);
                    Faults.Clear(Faults.NewModel);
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
                    Stop("Weather model: no planet with air near by.");
                    return;
                }

                if (!ReferenceEquals(planet, _planet))
                    Begin(planet);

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

                HereWarmth = WarmthAt(camera);

                // (And the ground close round the camera, in detail: for what lies on it. It is this planet's ground, so not from a
                // moon or a planet without air, where the ground close by is another's and nothing blows over it.)
                if (Planets.Now.Bare == null && NearGround.InReach(Vector3D.DistanceSquared(camera, middle), sky.MaxRadius, PeakPlumes.CrestRange(Resolved.Now.HorizonPlumeKm)))
                    NearGround.Update(planet, middle, camera);
                else
                    NearGround.Reset();

                // (And what the ground of the whole planet is like, which the model goes by: Survey.cs. Its turn at the detail is after the first reading.)
                GroundSurvey.Update(planet, model._started);
            PeakPlumes.Update(planet, middle, camera);

                if (!model._started)
                {
                    model.ReadFirst(planet);
                    Status = "Weather model: reading the ground of \"" + model._name + "\", " + (100 * model._first / N) + "%.";
                    return;
                }

                // (Its stepping thread, if that has ended on an error, is started again when its wait is over.)
                Watch();

                // (The weather keeps its own time, by the clock that is shown: WeatherMap.Pace.cs.)
                _lastTicks = Stopwatch.GetTimestamp();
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

        /// <summary>
        /// How warm a surface is at a place in the world, degrees, by how high it is: the same warmth that the ground there has for the
        /// snow that lies on it (GroundRecord.Heights), so that the hull standing on a white peak is white too, and the one in the
        /// valley at its foot as wet as the valley. (There was one warmth for everything round the camera, that of land as high as it lies round
        /// about, hundreds of metres under the peaks, and eleven degrees too warm for a thing on one that stands a kilometre over it.)
        /// Game thread. Where the weather does not say it, what it was last known to be where the camera is.
        /// </summary>
        public static float WarmthAt(Vector3D place)
        {
            PlanetFacts sky = Planets.Now.Sky;
            if (sky == null)
                return HereWarmth;
            Vector3D off = place - sky.Centre;
            double far = off.Length();
            // (Over the top of the weather it gets no colder: what is asked up there is only how hard it freezes.)
            return far > 1.0 && Conditions.WarmthAt((Vector3)(off / far), (float)(far - _now._lowGround), out float warmth) ? Math.Max(warmth, ColdestAloft) : HereWarmth;
        }

        private const float ColdestAloft = -60f;

        // The stepping goes on a thread of its own, which is begun from one of the pool's and not from the game's. Whoever begins a thread waits until it runs, and for as
        // long as the graphics driver is building shaders that are new to it (after a world is loaded, or the weathers are switched) no new thread of the program gets to
        // run: the game stood still for two to nine seconds.
        private static void OnItsOwn(Action run)
        {
            Task.Run(() => Task.Factory.StartNew(run, TaskCreationOptions.LongRunning));
        }

        // Game thread, each update while the weather runs: if the stepping thread has ended on an error, it is started
        // again once its wait is over. It goes on from the fields as they stand, with the chance where it had got to.
        private static void Watch()
        {
            int generation = _generation;
            if (_died != generation)
                return;

            // (The weather is begun again as a whole: BeginAgain. Asking Holds is what lets it be tried when its wait is over.)
            if (Faults.Holds(Faults.NewModel))
                Status = "Weather model: " + Faults.Says(Faults.NewModel);
            else
                BeginAgain();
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
            _inWorld = null;        // (nothing of this copy is to hold on to a world that may be left later)
            Stop("Weather model: off.");
            _now = new WeatherMap();        // (a copy of the plugin that has been unloaded stays in the process for good, and with it all that it still holds on to: some fifty megabytes of weather)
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
            NearGround.Reset();
            NearGround.Ridges.Forget();
            PeakPlumes.Reset();
            // (The stepping thread is told to end before the world is given its weather to keep. While a weather is run in, that thread
            // takes the lock round its steps again as soon as it has let go of it, and the game waited a tenth of a second and more for its turn.)
            WeatherMap model = _now;
            if (_planet != null || model._started)
                _generation++;
            LetGo();
            // (A stepping thread that had stopped belonged to the model now let go: there is nothing left of it to retry.)
            Faults.Clear(Faults.NewModel);
            Status = status;
            HereValid = false;
            _planet = null;
            model._started = false;

            Conditions.Clear();     // (after _started, never before: see HandConditions)
            _lastTicks = 0;
            lock (Sync)
                _ready = false;
        }

        private static void Begin(MyPlanet planet)
        {
            // (Straight from another planet's weather: a stop belonged to that one. Not after a hot reload, when nothing is in hand yet
            // and a stop handed over is to be kept; and before Keep, which forgets a kept state that has stopped the weather twice.)
            if (_planet != null && !ReferenceEquals(_planet, planet))
                Faults.Clear(Faults.NewModel);
            _generation++;
            _died = -1;
            _planet = planet;
            ulong seed = SeedNew(Identity(planet));

            // After a hot reload: the weather this planet had in the copy of the plugin before, if that left it (see
            // Shutdown). It is taken up as it stood, on a stepping thread that goes on with the chance where it had
            // got to, and whatever of the ground was still to be read in detail is read from where that had got to.
            // Or else what the world has of it, from an earlier visit or from before another planet was gone to (WeatherMap.Keep.cs).
            WeatherMap kept = Keep(planet.EntityId, seed, planet.AverageRadius, TakeBack(planet.EntityId, seed, planet.AverageRadius));
            if (kept != null)
            {
                kept._name = planet.StorageName;
                Setup();
                _now = kept;
                Conditions.Clear();
                if (kept._seen != null)
                    Planets.SurveyedBefore(planet.EntityId, kept._lowShare, kept._lowGround);
                else
                    Planets.Surveyed(planet.EntityId, kept._lowShare, kept._lowGround);
                // (Said before its thread is started: the line has a number in it that is worked out from the whole state.)
                Plugin.Log("Weather model: the weather of \"" + kept._name + "\" is taken up where it was left (" + kept.Print() + ").");
                int generation = _generation;
                OnItsOwn(() => kept.Run(generation, seed, true));
                return;
            }

            var begun = new WeatherMap { _key = planet.EntityId, _radius = planet.AverageRadius, _name = planet.StorageName, _seed = seed };
            begun.Inherit(_now);
            Setup();
            _now = begun;
            Conditions.Clear();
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
            var made = new WeatherMap();
            made.MakeUp();
            _now = made;
            return made.Check(steps, out summary);
        }

        // The made-up planet of the checks outside the game, with its weather at its beginning (MakeUpNew), the chance begun
        // from the test's own number.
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

            _checkSystems = 7;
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

            // (Its ground as a real planet's would be surveyed, made from these and changing none of them.)
            GroundSurvey.MakeUp(made, Wet, High, Warm);

            _started = true;
            // (Its ground is all there from the start: nothing of it is still to be read.)
            _first = N;
            _detail = FN;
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
                AdvanceNew(steps);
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
            float cover = 0f, raining = 0f, thickest = 0f;
            float frozen = 0f, frozenFalls = 0f, frozenCloud = 0f, mild = 0f, mildFalls = 0f, mildCloud = 0f;
            float frozenDrawn = 0f, mildDrawn = 0f, frozenTowers = 0f, mildTowers = 0f;
            float frozenLands = 0f, frozenFell = 0f, mildLands = 0f, mildFell = 0f, frozenDry = 0f, mildDry = 0f;
            const float coverSet = 2.4f;     // (how much of the sky a share of cloud on the map counts for in these figures)
            for (int at = 0; at < FN; at++)
            {
                // (How often it is falling, and how much cloud there is, on frozen ground against the rest.)
                if (Warm[at] < 0f)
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

            summary = "THE NEW WEATHER: as long as " + steps + " steps (" + (_clock / 86400.0).ToString("0.0", CultureInfo.InvariantCulture) + " days), " + _air.LowCount
                + " lows, mean cloud " + (cover / FN).ToString("0.00", CultureInfo.InvariantCulture) + ", thickest "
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
            Plugin.Log(text.ToString());

            // The weather can begin: its stepping goes on a thread of its own from here.
            GroundKnown();
            _started = true;
            int generation = _generation;
            ulong seed = _seed;
            OnItsOwn(() => Run(generation, seed, false));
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
            RunNew(generation);
        }

        // ---- one step of the model --------------------------------------------------------------------------------

        private void Step()
        {
            StepNew();
            if (TakesAfterStep) StormsTake();
        }

        internal static bool TakesAfterStep;      // (trial TryStorms, for checks that step the weather as play does)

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
            HandConditionsNew();
            Fill(Work, WeatherState.SkyShow);
            Vector3 way;
            bool another = AnotherMap();
            lock (Sync)
            {
                // (Let go while this was being made: another planet's weather has begun, and is not to be shown with this one's map.)
                if (!ReferenceEquals(this, _now))
                    return;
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
            WindNew(fx, fy, ref windEast, ref windNorth);
            // (The model has the air that is drawn in to where it rises in its own wind already, and the cold air out from under a storm comes from the storm itself: Sky.NewHere.)
            HereRising = Math.Max(Between(Updraft, FineW, FineH, fx, fy), 0f);

            float cosLat = (float)Math.Cos(lat), sinLat = (float)Math.Sin(lat), cosLon = (float)Math.Cos(lon), sinLon = (float)Math.Sin(lon);
            HereWind = new Vector3(-sinLon, 0f, cosLon) * windEast + new Vector3(-sinLat * cosLon, cosLat, -sinLat * sinLon) * windNorth;
            HereRain = MathHelper.Clamp(Between(Rain, FineW, FineH, fx, fy), 0f, 1f);
            HereCloud = Math.Max(Between(_cloud, FineW, FineH, fx, fy), 0f);
            // (The new model's own air at the ground. It is what the field Warm is filled with.)
            HereGround = Between(_air.Ts, FineW, FineH, fx, fy);
            // (What the snow and the visor go by is for the height the camera is at, and is worked out on the game's thread. Until that has been: this.)
            if (!HereValid)
                HereWarmth = HereGround;
            // How much of the sky low cloud fills here, by the conditions: what is overhead before the cells have anything to say (WeatherState.OverheadHere).
            HereLow = MathHelper.Clamp(Conditions.At(way).Low, 0f, 1f);
            // How damp the air is here: what it holds against what it could hold at this warmth (0 dry, 1 holding all it can).
            HereDamp = DampNew(fx, fy);
            HereValid = true;
            StatusNew(lat, fx, fy);
        }

        // The map as bytes. For the cloud view: cloud, rain, and the wind (east, north; 40 m/s either
        // way), which the drawing uses to pull the fine structure of the cloud along with the air. For
        // one of the model's own fields: cloud, rain, the field, and the wetness of the ground.
        private void Fill(byte[] into, int show)
        {
            Filled();
            float[] looked = null;
            if (show != 0)
            {
                looked = Looked;
                // (The views past these are of the conditions, and are read from them.)
                for (int at = 0, end = ConditionViews.Look(show, looked) ? 0 : FN; at < end; at++)
                {
                    switch (show)
                    {
                        case 1: looked[at] = Wet[at]; break;
                        case 2: looked[at] = (Warm[at] + 30f) / 70f; break;     // as the sun has left it just now
                        case 3: looked[at] = GroundHumidity[at] / (255f * 1.2f); break;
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
                        into[FN * 4 + at * 4 + 3] = GroundHumidity[at];
                    }

                    // And four more: how much of what falls here is snow (by how cold the ground is just now: all of it at
                    // freezing, none a degree or two over), so the drawing can let it fall as snow falls; then the snow and
                    // the wet lying on the ground here, which the record of the ground has (below).
                    if (into.Length >= FN * 12)
                    {
                        into[FN * 8 + at * 4] = (byte)(Land.Cold(Warm[at]) * 255f);
                        into[FN * 8 + at * 4 + 3] = 255;
                    }
                }
            });

            if (into.Length >= FN * 12)
                GroundRecord.GiveSky(into, FN * 8, _key);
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

        /// <summary>
        /// This planet's weather as it stands, as plain bytes. To be called between two steps (holding Stepping, or on
        /// the thread that steps it), and only once the first reading of the ground is done.
        /// </summary>
        internal byte[] Pack()
        {
            return PackNew();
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

                // (The weather of the old system, which is no more: refused, and the weather begins afresh.)
                why = "it is the old weather system's, which is no more";
                return null;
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
                    why = "it is the weather of another planet, \"" + kept._name + "\"";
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
            if (_seen != null)
                return _seen.Print();       // (still to be put together, on its own thread)
            return "day " + (_clock / 86400.0).ToString("0.000", CultureInfo.InvariantCulture) + ", " + _air.LowCount + " lows" + ", state " + Mark(Pack());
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
            return StateCheckNew(first, then);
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
            WeatherMap kept = TakeBack(0L, TestSeed ^ NewMark, Planets.MadeUpFacts(Sky.TestRadius, 7000f).Radius);
            if (kept == null)
                return "nothing";
            _now = kept;
            return kept.Print();
        }
    }
}
