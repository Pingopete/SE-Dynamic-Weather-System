using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// A very simple model of a planet's weather, on a coarse map of the whole planet.
    ///
    /// The map is 128 cells round the equator by 64 from pole to pole: on a planet of 60 km radius a
    /// cell is about 3 km. Each cell knows three fixed things about the ground under it, read from
    /// the planet once: how wet it is (grass and ice give water to the air, sand gives almost
    /// none), how high it is, and how warm it would be (by latitude, height and what covers it).
    ///
    /// On top of that, four things change with time:
    ///   wind      set bands by latitude (easterly near the equator, westerly in the middle
    ///             latitudes), stirred by a few slow pressure systems that drift and turn the air
    ///             round them
    ///   humidity  water in the air: rises off wet warm ground, carried by the wind
    ///   cloud     forms where humid air is lifted (into a low, up a mountain side, over warm wet
    ///             ground), carried by the wind, thins where air sinks or is dry
    ///   rain      falls out of thick cloud
    ///
    /// Nothing places a storm. A storm is what happens where humid air meets lift. The pressure
    /// systems are the only things placed, and they are only wind.
    ///
    /// It is not an accurate model of an atmosphere and is not meant to be. It is meant to give
    /// weather that differs by place, moves, and never repeats, cheaply enough to run for a whole
    /// planet all the time. Game thread.
    /// </summary>
    internal static class WeatherMap
    {
        public const int W = 128, H = 64;
        private const int N = W * H;
        private const float StepSeconds = 120f;     // one step of the model, in the planet's own time

        // What is fixed about each cell.
        private static readonly float[] Wet = new float[N], High = new float[N], Warm = new float[N];
        private static readonly Vector3[] Dir = new Vector3[N], East = new Vector3[N], North = new Vector3[N];
        private static readonly float[] CosLat = new float[H], Lat = new float[H];

        // What changes.
        private static float[] _humid = new float[N], _cloud = new float[N];
        private static float[] _spare = new float[N];
        private static readonly float[] Rain = new float[N], WindE = new float[N], WindN = new float[N], Lift = new float[N];

        private sealed class Swirl
        {
            public Vector3 At;              // where it is: a direction from the planet's middle
            public float Radius;            // metres along the ground to its strongest wind
            public float Strength;          // m/s at that radius; above 0 a low (air turns in and rises), below 0 a high
            public float Age, Life;         // seconds of the planet's time
        }

        private static readonly List<Swirl> Swirls = new List<Swirl>();
        private static readonly Random Rng = new Random();

        private static MyPlanet _planet;
        private static float _radius = 60000f;
        private const int RunIn = 1000;         // steps run at once when a planet's weather is begun
        private static int _runIn;
        private static int _sampled;            // cells of the ground read so far
        private static double _owed;            // planet time not yet stepped
        private static long _lastTicks;
        private static double _clock;           // planet time since the model started, seconds
        private static readonly Dictionary<string, int> Ground = new Dictionary<string, int>();
        private static bool _groundLogged;
        private static int _tick;

        // ---- handed to the drawing side ---------------------------------------------------------------------------

        private static readonly object Sync = new object();
        private static readonly byte[] Shared = new byte[N * 4];
        private static int _sharedVersion;
        private static Vector3D _centre;
        private static float _groundRadius, _topRadius;
        private static Vector3 _sun = Vector3.Up;
        private static bool _ready;

        /// <summary>For the menu.</summary>
        public static string Status = "Weather model: off.";

        /// <summary>
        /// What the model has where the camera is, for the surface effects (game thread): whether
        /// there is anything to go by, rain from 0 to 1, and the wind in the world, m/s.
        /// </summary>
        public static bool HereValid;
        public static float HereRain;
        public static float HereCloud;
        public static Vector3 HereWind;

        private static float _meanGround = 60000f;     // the radius of the low ground: what cloud height is measured from

        /// <summary>
        /// Render thread: the planet the map is of, and the map itself if it has changed since
        /// `version`. Four bytes a cell: cloud, rain, the field chosen to look at, and wetness of the ground.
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
                    System.Buffer.BlockCopy(Shared, 0, into, 0, Shared.Length);
                    version = _sharedVersion;
                }

                return true;
            }
        }

        // ---- every game update ------------------------------------------------------------------------------------

        public static void Update()
        {
            try
            {
                if (!WeatherState.SkyModel || MySession.Static == null || MySector.MainCamera == null)
                {
                    Stop("Weather model: off.");
                    return;
                }

                Vector3D camera = MySector.MainCamera.Position;
                MyPlanet planet = MyGamePruningStructure.GetClosestPlanet(camera);
                if (planet == null || !planet.HasAtmosphere || planet.Closed)
                {
                    Stop("Weather model: no planet with air near by.");
                    return;
                }

                if (!ReferenceEquals(planet, _planet))
                    Begin(planet);

                lock (Sync)
                {
                    _centre = planet.PositionComp.GetPosition();
                    _groundRadius = planet.MinimumRadius;      // nothing of the planet is below this
                    _topRadius = _meanGround;
                    _sun = MySector.DirectionToSunNormalized;
                }

                if (_sampled < N)
                {
                    ReadGround(planet);
                    Status = "Weather model: reading the ground of \"" + planet.StorageName + "\", " + (100 * _sampled / N) + "%.";
                    return;
                }

                // Planet time runs faster than the player's, by the speed set in the menu.
                long now = Stopwatch.GetTimestamp();
                double real = _lastTicks == 0 ? 0.0 : Math.Min((now - _lastTicks) / (double)Stopwatch.Frequency, 0.1);
                _lastTicks = now;
                _owed += real * MathHelper.Clamp(WeatherState.SkySpeed, 0f, 5000f);

                // Just begun: the model starts from a clear sky, and at a low time speed would take a long
                // while to make any weather. So it is run on quickly, a few steps an update, for about a
                // day and a half of its own time before it settles to the speed set.
                if (_runIn > 0)
                {
                    for (int n = 0; n < 6 && _runIn > 0; n++, _runIn--)
                        Step();
                    Publish(planet, camera);
                    if (_runIn > 0)
                    {
                        Status = "Weather model: letting the weather of \"" + planet.StorageName + "\" build up, " + (100 - 100 * _runIn / RunIn) + "%.";
                        return;
                    }
                }

                int steps = 0;
                while (_owed >= StepSeconds && steps < 3)
                {
                    _owed -= StepSeconds;
                    Step();
                    steps++;
                }

                if (_owed > StepSeconds * 6)
                    _owed = StepSeconds * 6;    // cannot keep up at this speed: do not save it up

                if (steps > 0 || ++_tick % 30 == 0)
                    Publish(planet, camera);
            }
            catch (Exception ex)
            {
                Stop("Weather model: stopped (" + ex.Message + ").");
                Plugin.Log("Weather model stopped: " + ex);
                WeatherState.SkyModel = false;
            }
        }

        private static void Stop(string status)
        {
            Status = status;
            HereValid = false;
            _planet = null;
            _lastTicks = 0;
            lock (Sync)
                _ready = false;
        }

        private static void Begin(MyPlanet planet)
        {
            _planet = planet;
            _radius = planet.AverageRadius;
            Setup();
        }

        private static void Setup()
        {
            _sampled = 0;
            _runIn = RunIn;
            _owed = 0;
            _clock = 0;
            _lastTicks = 0;
            _groundLogged = false;
            Ground.Clear();
            Swirls.Clear();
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
        }

        /// <summary>
        /// For looking at outside the game (tools\sim-check.ps1 -Sky): runs the model on a made-up
        /// planet (wet middle latitudes, a dry belt, a few mountain ranges, cold poles) for a number
        /// of steps, and hands back its map, two bytes a cell: cloud and rain.
        /// </summary>
        public static byte[] SelfCheck(int steps, out string summary)
        {
            _planet = null;
            _radius = 60000f;
            Setup();
            WeatherState.SkySystems = 7f;
            for (int at = 0; at < N; at++)
            {
                int i = at % W, j = at / W;
                float lat = Math.Abs(MathHelper.ToDegrees(Lat[j]));
                float lumps = Patch(i * 0.09f, j * 0.09f);
                float dryBelt = MathHelper.Clamp(1f - Math.Abs(lat - 24f) / 12f, 0f, 1f);
                Wet[at] = MathHelper.Clamp(0.25f + 0.6f * lumps - 0.7f * dryBelt, 0.05f, 0.85f);
                High[at] = MathHelper.Clamp((Patch(i * 0.16f + 9f, j * 0.16f) - 0.55f) * 2.2f, 0f, 1f);
                Warm[at] = -15f + 45f * CosLat[j] - 28f * High[at];
                _humid[at] = Saturation(Warm[at]) * (0.35f + 0.5f * Wet[at]);
                _cloud[at] = 0f;
            }

            _sampled = N;
            // How far the wind and the lift move from one step to the next, at worst: a jump here is a fault.
            float windJump = 0f, liftJump = 0f;
            var lastE = new float[N]; var lastN = new float[N]; var lastLift = new float[N];
            for (int n = 0; n < steps; n++)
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

            var picture = new byte[N * 2];
            float cover = 0f, raining = 0f, thickest = 0f;
            for (int at = 0; at < N; at++)
            {
                picture[at * 2] = (byte)(MathHelper.Clamp(_cloud[at], 0f, 1f) * 255f);
                picture[at * 2 + 1] = (byte)(Rain[at] * 255f);
                cover += MathHelper.Clamp(_cloud[at], 0f, 1f);
                raining += Rain[at] > 0.05f ? 1f : 0f;
                thickest = Math.Max(thickest, _cloud[at]);
            }

            summary = steps + " steps (" + (_clock / 86400.0).ToString("0.0", CultureInfo.InvariantCulture) + " days), " + Swirls.Count
                + " pressure systems, mean cloud " + (cover / N).ToString("0.00", CultureInfo.InvariantCulture) + ", thickest "
                + thickest.ToString("0.00", CultureInfo.InvariantCulture) + ", raining in " + (100f * raining / N).ToString("0", CultureInfo.InvariantCulture) + "% of cells; biggest change in one step: wind "
                + windJump.ToString("0.0", CultureInfo.InvariantCulture) + " m/s, lift " + liftJump.ToString("0.00", CultureInfo.InvariantCulture);
            return picture;
        }

        // ---- the ground -------------------------------------------------------------------------------------------

        // A slice of the cells each update: where the surface is, and what it is made of.
        private static void ReadGround(MyPlanet planet)
        {
            float low = planet.MinimumRadius, span = Math.Max(planet.MaximumRadius - planet.MinimumRadius, 1f);

            // The game measures the surface from the planet\x27s middle, but asks for a spot to name the
            // material of measured from the corner of the planet\x27s block of voxels. The middle is at
            // the middle of that block.
            Vector3 middle = planet.SizeInMetresHalf;
            for (int n = 0; n < 96 && _sampled < N; n++, _sampled++)
            {
                int at = _sampled, j = at / W;
                Vector3 outward = Dir[at] * planet.AverageRadius;
                Vector3D surface = planet.GetClosestSurfacePointLocal(ref outward);
                float height = MathHelper.Clamp(((float)surface.Length() - low) / span, 0f, 1f);

                string name = "?";
                try
                {
                    Vector3 spot = (Vector3)surface + middle;
                    // The game's way of asking that works everything out afresh. Its usual way goes through a
                    // small store of recent answers that its own terrain building is using at the same time,
                    // and gave a different planet from one reading to the next.
                    VRage.Game.MyVoxelMaterialDefinition material = null;
                    if (planet.Provider != null && planet.Provider.Material != null)
                    {
                        planet.Provider.Material.GetMaterialForPositionDebug(ref spot, out var found);
                        material = found.Material;
                    }

                    if (material != null)
                        name = material.Id.SubtypeName;    // its own name: the game\x27s "type" of a material only tells rock from ice
                }
                catch
                {
                }

                Ground.TryGetValue(name, out int seen);
                Ground[name] = seen + 1;

                // How much water the ground gives the air, and how it shifts the warmth.
                string kind = name.ToLowerInvariant();
                float wet = 0.3f, shift = 0f;
                if (kind.Contains("sand") || kind.Contains("desert")) { wet = 0.06f; shift = 6f; }
                else if (kind.Contains("dry") || kind.Contains("bare") || kind.Contains("old")) { wet = 0.35f; shift = 3f; }
                else if (kind.Contains("grass") || kind.Contains("wood") || kind.Contains("moss")) { wet = 0.8f; }
                else if (kind.Contains("soil") || kind.Contains("mud")) { wet = 0.55f; }
                else if (kind.Contains("ice")) { wet = 0.7f; shift = -6f; }
                else if (kind.Contains("snow")) { wet = 0.45f; shift = -10f; }
                else if (kind.Contains("rock") || kind.Contains("stone")) { wet = 0.2f; }

                Wet[at] = wet;
                High[at] = height;

                // Warm at the equator, cold at the poles, colder with height. Degrees, roughly.
                Warm[at] = -15f + 45f * CosLat[j] - 28f * height + shift;
            }

            if (_sampled < N)
                return;

            // The usual height of the ground, each cell counted by its area: cloud height is measured from it.
            float heights = 0f, areas = 0f;
            for (int at = 0; at < N; at++)
            {
                heights += High[at] * CosLat[at / W];
                areas += CosLat[at / W];
            }

            // Measured from the low ground, not the average: the average is pulled up by the mountains
            // and sits a kilometre or two over the plains, where most of the planet is. The level that
            // one cell in ten is below.
            var sorted = (float[])High.Clone();
            Array.Sort(sorted);
            _meanGround = low + span * sorted[N / 10];
            Plugin.Log("Weather model: low ground at " + (_meanGround / 1000f).ToString("0.00", CultureInfo.InvariantCulture) + " km from the middle, the average at "
                + ((low + span * heights / Math.Max(areas, 1f)) / 1000f).ToString("0.00", CultureInfo.InvariantCulture) + " km.");

            // Smooth the ground a little: one cell is one reading, and one odd reading is not a climate.
            Smooth(Wet, 0.5f);
            Smooth(Wet, 0.5f);
            Smooth(High, 0.35f);
            Smooth(Warm, 0.35f);
            EvenPoles(Wet);
            EvenPoles(High);
            EvenPoles(Warm);

            for (int at = 0; at < N; at++)
            {
                _humid[at] = Saturation(Warm[at]) * (0.35f + 0.5f * Wet[at]);
                _cloud[at] = 0f;
            }

            if (!_groundLogged)
            {
                _groundLogged = true;
                var text = new StringBuilder("Weather model: ground of \"" + planet.StorageName + "\" read at " + N + " spots (radius "
                    + (planet.AverageRadius / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " km, a cell is about "
                    + (planet.AverageRadius * MathHelper.TwoPi / W / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " km). Found:");
                foreach (KeyValuePair<string, int> pair in Ground)
                    text.Append(' ').Append(pair.Key).Append(' ').Append(100 * pair.Value / N).Append("%;");
                Plugin.Log(text.ToString());
            }
        }

        private static void Smooth(float[] field, float amount)
        {
            float[] spare = _spare;
            for (int j = 0; j < H; j++)
            {
                int up = Math.Max(j - 1, 0) * W, down = Math.Min(j + 1, H - 1) * W, row = j * W;
                for (int i = 0; i < W; i++)
                {
                    int left = (i + W - 1) % W, right = (i + 1) % W;
                    float around = (field[row + left] + field[row + right] + field[up + i] + field[down + i]) * 0.25f;
                    spare[row + i] = field[row + i] + (around - field[row + i]) * amount;
                }
            }

            Array.Copy(spare, field, N);
        }

        // Towards the poles the cells of a row get narrow: at the last row, a few tens of metres
        // against three kilometres at the equator. Left alone, each of those slivers goes its own
        // way and the map shows as spokes round the pole. So each row near a pole is averaged
        // along itself, over as many cells as make up the width of one cell at the equator: the
        // model then has the same fineness everywhere on the ground.
        private static void EvenPoles(float[] field)
        {
            float[] spare = _spare;
            for (int j = 0; j < H; j++)
            {
                int reach = Math.Min((int)(0.5f / Math.Max(CosLat[j], 0.004f)), W / 2 - 1);
                if (reach < 1)
                    continue;

                int row = j * W;
                float sum = 0f;
                for (int i = -reach; i <= reach; i++)
                    sum += field[row + (i + W) % W];

                float share = 1f / (2 * reach + 1);
                for (int i = 0; i < W; i++)
                {
                    spare[i] = sum * share;
                    sum += field[row + (i + reach + 1) % W] - field[row + (i - reach + W) % W];
                }

                Array.Copy(spare, 0, field, row, W);
            }
        }

        // How much water the air can hold at this warmth, in the model's own units (about 1 at 15 degrees).
        private static float Saturation(float warm)
        {
            return MathHelper.Clamp(0.25f + 0.025f * (warm + 15f), 0.12f, 1.4f);
        }

        // ---- one step of the model --------------------------------------------------------------------------------

        private static void Step()
        {
            float dt = StepSeconds;
            _clock += dt;
            float radius = _radius;

            MoveSwirls(dt, radius);
            FindWind(radius);

            // Water rises off wet ground into air that can take more.
            for (int at = 0; at < N; at++)
            {
                // Towards what this ground can keep the air at: nearly full over grass, far from it over sand.
                float room = Saturation(Warm[at]) * (0.45f + 0.55f * Wet[at]) - _humid[at];
                if (room > 0f)
                    _humid[at] += room * dt / 3000f;
            }

            // The wind carries the humidity and the cloud along.
            Carry(ref _humid, dt, radius);
            Carry(ref _cloud, dt, radius);

            float turn = (float)(_clock / 3600.0);
            for (int j = 0; j < H; j++)
            for (int i = 0; i < W; i++)
            {
                int at = i + j * W;
                float lift = Lift[at];

                // Warm wet ground sets off lift of its own, in patches that come and go.
                // Only the strongest patches count: showers in clumps, clear air between.
                float patch = Math.Max(Patch(i * 0.27f + turn * 0.7f, j * 0.27f - turn * 0.4f) - 0.62f, 0f) * 2.6f;
                lift += patch * 0.9f * MathHelper.Clamp((Warm[at] + 5f) / 30f, 0f, 1f) * (0.2f + 0.8f * Wet[at]);

                // Lifted air cools and can hold less: what it can no longer hold becomes cloud.
                float holds = Saturation(Warm[at]) * (1f - 0.6f * MathHelper.Clamp(lift, 0f, 1.2f));
                float humid = _humid[at], cloud = _cloud[at];
                if (humid > holds)
                {
                    float forms = (humid - holds) * Math.Min(1f, dt / 300f);
                    cloud += forms;
                    humid -= forms;
                }

                // Cloud thins on its own, faster in sinking or dry air.
                float dries = 0.35f + Math.Max(-lift, 0f) * 3f + MathHelper.Clamp(1f - humid / Math.Max(holds, 0.05f), 0f, 1f);
                cloud -= cloud * Math.Min(1f, dries * dt / 3600f);

                // Thick cloud rains, and the rain takes the cloud with it.
                float rain = Math.Max(cloud - 0.36f, 0f);
                cloud -= rain * Math.Min(1f, dt / 1800f);
                Rain[at] = MathHelper.Clamp(rain * 2.4f, 0f, 1f);

                _humid[at] = MathHelper.Clamp(humid, 0f, 2f);
                _cloud[at] = MathHelper.Clamp(cloud, 0f, 1.5f);
            }

            Smooth(_humid, 0.06f);
            Smooth(_cloud, 0.04f);
            EvenPoles(_humid);
            EvenPoles(_cloud);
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
        private static void MoveSwirls(float dt, float radius)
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

            int wanted = MathHelper.Clamp((int)(WeatherState.SkySystems + 0.5f), 0, 24);
            if (Swirls.Count < wanted && Rng.NextDouble() < 0.25)
            {
                bool tropical = Rng.NextDouble() < 0.3;
                bool high = !tropical && Rng.NextDouble() < 0.3;
                float lat = MathHelper.ToRadians(tropical ? 8f + 16f * (float)Rng.NextDouble() : 32f + 34f * (float)Rng.NextDouble()) * (Rng.NextDouble() < 0.5 ? 1f : -1f);
                float lon = (float)(Rng.NextDouble() * MathHelper.TwoPi);
                float size = radius * (tropical ? 0.16f + 0.08f * (float)Rng.NextDouble() : 0.16f + 0.16f * (float)Rng.NextDouble());
                Swirls.Add(new Swirl
                {
                    At = new Vector3((float)(Math.Cos(lat) * Math.Cos(lon)), (float)Math.Sin(lat), (float)(Math.Cos(lat) * Math.Sin(lon))),
                    Radius = size,
                    Strength = (high ? -1f : 1f) * (tropical ? 22f + 14f * (float)Rng.NextDouble() : 10f + 12f * (float)Rng.NextDouble()),
                    Life = 3600f * (tropical ? 10f + 14f * (float)Rng.NextDouble() : 14f + 22f * (float)Rng.NextDouble()),
                });
            }
        }

        // The set wind by latitude, m/s towards the east: easterly near the equator, westerly in the
        // middle latitudes, easterly again and weak near the poles.
        private static float Band(float lat)
        {
            return -13f * (float)Math.Cos(3f * lat) * (float)Math.Pow(Math.Max(Math.Cos(lat), 0.0), 0.4);
        }

        private static void FindWind(float radius)
        {
            for (int j = 0; j < H; j++)
            {
                float band = Band(Lat[j]);
                float across = 1.8f * (float)Math.Sin(6f * Lat[j]);     // a slow drift towards and away from the poles

                // The air's own rising and sinking by latitude: up in a band at the equator, where the
                // two sets of easterlies meet; down around 27 degrees, where deserts are; up a little
                // around 58, where the westerlies meet the polar air; gently down everywhere else.
                float degrees = Math.Abs(MathHelper.ToDegrees(Lat[j]));
                float turnOver = -0.12f + 0.55f * (float)Math.Exp(-degrees * degrees / 60f)
                    - 0.4f * (float)Math.Exp(-(degrees - 27f) * (degrees - 27f) / 70f)
                    + 0.25f * (float)Math.Exp(-(degrees - 58f) * (degrees - 58f) / 80f);
                for (int i = 0; i < W; i++)
                {
                    int at = i + j * W;
                    float east = band, north = across, lift = turnOver;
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
                        float edge = MathHelper.Clamp(4f - rel, 0f, 1f);
                        float speed = swirl.Strength * grown * rel * (float)Math.Exp(1f - rel) * edge * edge * (3f - 2f * edge)
                            * (rel / (rel + 0.35f)) * 1.35f;    // a calm eye: the wind builds up from the middle, not at once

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
                    }

                    WindE[at] = east;
                    WindN[at] = north;
                    Lift[at] = lift;
                }
            }

            // Wind blowing up a slope lifts the air; down one, it sinks.
            for (int j = 1; j < H - 1; j++)
            for (int i = 0; i < W; i++)
            {
                int at = i + j * W;
                float slopeE = High[(i + 1) % W + j * W] - High[(i + W - 1) % W + j * W];
                float slopeN = High[i + (j - 1) * W] - High[i + (j + 1) * W];
                Lift[at] += MathHelper.Clamp((WindE[at] * slopeE + WindN[at] * slopeN) * 0.35f, -0.6f, 0.8f);
            }
        }

        // Carries a field along with the wind: each cell takes the value from where its air came from.
        private static void Carry(ref float[] field, float dt, float radius)
        {
            float[] from = field, into = _spare;
            float cellNorth = MathHelper.Pi * radius / H;
            for (int j = 0; j < H; j++)
            {
                float cellEast = MathHelper.TwoPi * radius * Math.Max(CosLat[j], 0.08f) / W;
                for (int i = 0; i < W; i++)
                {
                    int at = i + j * W;
                    float x = i - WindE[at] * dt / cellEast;
                    float y = j + WindN[at] * dt / cellNorth;      // rows run from north to south
                    y = MathHelper.Clamp(y, 0f, H - 1.001f);
                    int x0 = (int)Math.Floor(x), y0 = (int)y;
                    float fx = x - x0, fy = y - y0;
                    int xa = ((x0 % W) + W) % W, xb = (xa + 1) % W;
                    float top = from[xa + y0 * W] + (from[xb + y0 * W] - from[xa + y0 * W]) * fx;
                    float bottom = from[xa + (y0 + 1) * W] + (from[xb + (y0 + 1) * W] - from[xa + (y0 + 1) * W]) * fx;
                    into[at] = top + (bottom - top) * fy;
                }
            }

            _spare = from;
            field = into;
        }

        // A field at a place between cells.
        private static float Between(float[] field, float x, float y)
        {
            y = MathHelper.Clamp(y, 0f, H - 1.001f);
            int x0 = (int)Math.Floor(x), y0 = (int)y;
            float fx = x - x0, fy = y - y0;
            int xa = ((x0 % W) + W) % W, xb = (xa + 1) % W;
            float top = field[xa + y0 * W] + (field[xb + y0 * W] - field[xa + y0 * W]) * fx;
            float bottom = field[xa + (y0 + 1) * W] + (field[xb + (y0 + 1) * W] - field[xa + (y0 + 1) * W]) * fx;
            return top + (bottom - top) * fy;
        }

        // ---- out to the drawing side, and to the menu -----------------------------------------------------------------

        private static void Publish(MyPlanet planet, Vector3D camera)
        {
            int show = WeatherState.SkyShow;
            lock (Sync)
            {
                for (int at = 0; at < N; at++)
                {
                    float third;
                    switch (show)
                    {
                        case 1: third = Wet[at]; break;
                        case 2: third = (Warm[at] + 30f) / 70f; break;
                        case 3: third = _humid[at] / 1.2f; break;
                        case 4: third = (float)Math.Sqrt(WindE[at] * WindE[at] + WindN[at] * WindN[at]) / 35f; break;
                        case 5: third = 0.5f + Lift[at] * 0.5f; break;
                        case 6: third = High[at]; break;
                        default: third = 0f; break;
                    }

                    Shared[at * 4] = (byte)(MathHelper.Clamp(_cloud[at], 0f, 1f) * 255f);
                    Shared[at * 4 + 1] = (byte)(Rain[at] * 255f);
                    if (show == 0)
                    {
                        // In the cloud view the last two carry the wind (east, north; 40 m/s either way), which
                        // the drawing uses to pull the fine structure of the cloud along with the air.
                        Shared[at * 4 + 2] = (byte)(MathHelper.Clamp(0.5f + WindE[at] / 80f, 0f, 1f) * 255f);
                        Shared[at * 4 + 3] = (byte)(MathHelper.Clamp(0.5f + WindN[at] / 80f, 0f, 1f) * 255f);
                    }
                    else
                    {
                        Shared[at * 4 + 2] = (byte)(MathHelper.Clamp(third, 0f, 1f) * 255f);
                        Shared[at * 4 + 3] = (byte)(Wet[at] * 255f);
                    }
                }

                _sharedVersion++;
                _ready = true;
            }

            // What it is doing where the camera is.
            Vector3 toCamera = (Vector3)Vector3D.Normalize(camera - planet.PositionComp.GetPosition());
            float lat = (float)Math.Asin(MathHelper.Clamp(toCamera.Y, -1f, 1f)), lon = (float)Math.Atan2(toCamera.Z, toCamera.X);
            int ci = MathHelper.Clamp((int)((lon + MathHelper.Pi) / MathHelper.TwoPi * W), 0, W - 1);
            int cj = MathHelper.Clamp((int)((0.5f - lat / MathHelper.Pi) * H), 0, H - 1);
            int here = ci + cj * W;

            // For the surface effects: between the four cells round the camera, so nothing steps as a cell edge is crossed.
            float fx = (lon + MathHelper.Pi) / MathHelper.TwoPi * W - 0.5f, fy = (0.5f - lat / MathHelper.Pi) * H - 0.5f;
            float windEast = Between(WindE, fx, fy), windNorth = Between(WindN, fx, fy);
            float cosLat = (float)Math.Cos(lat), sinLat = (float)Math.Sin(lat), cosLon = (float)Math.Cos(lon), sinLon = (float)Math.Sin(lon);
            HereWind = new Vector3(-sinLon, 0f, cosLon) * windEast + new Vector3(-sinLat * cosLon, cosLat, -sinLat * sinLon) * windNorth;
            HereRain = MathHelper.Clamp(Between(Rain, fx, fy), 0f, 1f);
            HereCloud = Math.Max(Between(_cloud, fx, fy), 0f);
            HereValid = true;

            float cover = 0f, wetting = 0f;
            for (int at = 0; at < N; at++)
            {
                cover += MathHelper.Clamp(_cloud[at], 0f, 1f) * CosLat[at / W];
                wetting += Rain[at] > 0.05f ? CosLat[at / W] : 0f;
            }

            float whole = 0f;
            for (int j = 0; j < H; j++)
                whole += CosLat[j] * W;

            Status = "Weather model: \"" + planet.StorageName + "\", day " + (_clock / 86400.0).ToString("0.00", CultureInfo.InvariantCulture)
                + ", " + Swirls.Count + " pressure systems, cloud over " + (100f * cover / whole).ToString("0", CultureInfo.InvariantCulture)
                + "% of the planet, raining over " + (100f * wetting / whole).ToString("0", CultureInfo.InvariantCulture) + "%."
                + "\nUnder you (latitude " + MathHelper.ToDegrees(lat).ToString("0", CultureInfo.InvariantCulture) + "): cloud "
                + _cloud[here].ToString("0.00", CultureInfo.InvariantCulture) + ", rain " + Rain[here].ToString("0.00", CultureInfo.InvariantCulture)
                + ", humidity " + _humid[here].ToString("0.00", CultureInfo.InvariantCulture) + ", ground wetness " + Wet[here].ToString("0.00", CultureInfo.InvariantCulture)
                + ", " + Warm[here].ToString("0", CultureInfo.InvariantCulture) + " degrees, wind "
                + Math.Sqrt(WindE[here] * WindE[here] + WindN[here] * WindN[here]).ToString("0", CultureInfo.InvariantCulture) + " m/s.";
        }
    }
}
