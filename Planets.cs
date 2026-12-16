using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What is known of one planet, read once from the game when the planet is first seen and never changed after:
    /// whoever holds one can read it on any thread. (Except Planet, the game's own object, which is for the game
    /// thread only, and is null for a planet made up outside the game.)
    /// </summary>
    internal sealed class PlanetFacts
    {
        public long Key;                // the game's number for the planet, kept in the save
        public string Name = "?";       // its name in the world
        public string Kind = "?";       // the definition it was made from
        public int Seed;
        public Vector3D Centre;
        public float Radius;            // the average radius, as the game has it
        public float MinRadius;         // nothing of the planet is below this
        public float MaxRadius;         // nothing of the planet is above this
        public float HillMin, HillMax;  // the definition's range of ground height, as shares of the radius
        public bool HasAir;             // the definition says it has an atmosphere, and gives it some density. Without: no weather, ever
        public float AirLimit;          // metres over the average radius at which the game's air ends
        public float SurfaceDensity;    // the game's air density at and below the average radius
        public float MaxWind;           // the game's own greatest wind for the planet, m/s
        public float ShellRadius;       // the radius of the shell of air the game draws (not where its air ends)

        // What its author wrote of its sky, and what that comes to (PlanetAir.cs). The one fact that can be replaced: a mod
        // may change a planet's sky while the game runs, and it is then another whole PlanetAir that stands here. (Take one
        // copy and read that.)
        public volatile PlanetAir Air = PlanetAir.Stock;

        public float SurfaceGravity;    // in g
        public float Falloff;           // the power gravity falls off by above the greatest radius
        public float GravityEnds;       // metres from the centre at which the planet's gravity ends
        public string Level = "?";      // the definition's temperature class
        public string Defaulted = "";   // the facts the game did not give, for which a stand-in was taken
        public MyPlanet Planet;

        /// <summary>Metres between the lowest and the highest ground the planet can have: its relief.</summary>
        public float Span;

        /// <summary>
        /// How much air stands over the planet's ground against the stock Earth-like planet, as one number for the weather:
        /// how much water the air can hold, how much cloud there can be, how readily dust flies. Exactly 1 on the stock
        /// planet, exactly 0 with no air, and otherwise from 0.01 to 4. How it is come by, and how far the definition is
        /// believed: PlanetFactors.AirAmount. (It goes by the facts alone, so it can be read on any thread.)
        /// </summary>
        public float AirAmount => PlanetFactors.AirAmount(this);

        /// <summary>The same number as it bears on dust: how dense the air counts as for the wind to lift it, 1 on the stock planet, more in denser air and more where there is little air, never less than 1 (PlanetFactors.DustAir).</summary>
        public float DustAir => PlanetFactors.DustAir(this);

        /// <summary>
        /// The game's air density so far from the centre, by the game's own rule (MyPlanet.GetAirDensity): full at
        /// and below the average radius, thinning evenly to nothing at the air's limit.
        /// </summary>
        public float DensityAt(double fromCentre)
        {
            if (!HasAir || AirLimit <= 0f)
                return 0f;
            return (float)MathHelper.Clamp(1.0 - (fromCentre - Radius) / AirLimit, 0.0, 1.0) * SurfaceDensity;
        }

        /// <summary>
        /// The planet's own gravity so far from its centre, in g, by the game's rule for a planet: full between the
        /// lowest and the highest ground, falling off by a power above, less in proportion below, none past its end.
        /// </summary>
        public float GravityAt(double fromCentre)
        {
            if (fromCentre <= 0.0 || fromCentre >= GravityEnds || SurfaceGravity <= 0f)
                return 0f;
            if (fromCentre > MaxRadius)
                return SurfaceGravity * (float)Math.Pow(fromCentre / MaxRadius, -Falloff);
            if (fromCentre < MinRadius)
                return SurfaceGravity * (float)(fromCentre / MinRadius);
            return SurfaceGravity;
        }
    }

    /// <summary>
    /// Which planet the plugin is on, for one game update: made once at the top of the update and never changed
    /// after, so every reader of one copy sees the same planet all through its work, on any thread.
    /// </summary>
    internal sealed class PlanetFrame
    {
        /// <summary>The planet whose weather is modelled and whose sky is drawn, or null.</summary>
        public PlanetFacts Sky;

        /// <summary>The body the camera stands on: the one whose own gravity is strongest where the camera is. It may have no air. Null out of all gravity.</summary>
        public PlanetFacts Ground;

        /// <summary>
        /// The camera is inside the sky planet's air, and at no body without air. The one answer to whether weather can be
        /// where the camera is: see Planets.AirHere, which is this for everybody to ask.
        /// </summary>
        public bool OnSkyPlanet;

        /// <summary>
        /// The moon or planet without air that the camera is at, on its ground or not far over it; null at any other place.
        /// The sky planet is then only something in this body's sky: its cloud goes on being drawn, far off, and nothing of
        /// its weather, its air's colour or its sky's light reaches the camera.
        /// </summary>
        public PlanetFacts Bare;

        /// <summary>
        /// How much of the sky planet's weather is to be seen from here: 1 out to five of its radii, falling to 0 at six, and
        /// going out and coming in over two seconds when another planet takes the sky's place (Planets.Shown). Our cloud, air,
        /// rain and shadow are drawn by this share, and the game's own air and cloud of that planet by the rest (FarPlanets.cs).
        /// </summary>
        public float Presence;

        /// <summary>Metres from the camera to the sky planet's centre (0 with no sky planet), and to the ground body's.</summary>
        public double SkyDistance, GroundDistance;

        /// <summary>
        /// The low ground of the sky planet, as the weather model measured it: the level one part in ten of the planet
        /// is below, as a share of the way from the lowest ground to the highest and as a radius. Until it has been
        /// measured GroundKnown is false and LowGround is the lowest radius the planet can have.
        /// </summary>
        public bool GroundKnown;
        public float LowShare, LowGround;

        /// <summary>The world's sun: the way to it, the axis it goes round, and how long one turn takes in seconds (0: it does not turn, or the game did not say).</summary>
        public Vector3 Sun = Vector3.Up, SunAxis;
        public float DaySeconds;

        /// <summary>The way the sun goes over this world, and what follows from it: the poles, the equator, the spin (SunPath.cs). Never null.</summary>
        public SunPath Path = SunPath.MadeUp;

        /// <summary>The count of updates.</summary>
        public long Number;
    }

    /// <summary>
    /// The one place that says which planet the plugin is on.
    ///
    /// Four parts of the plugin each used to ask the game for the nearest planet, each by its own rule (the weather
    /// model, the ground layer, the height over the ground, the air density), and the sky's drawing kept a copy of its
    /// own. On the ground of a lone planet they all agreed. Leaving it, or near a moon, they could name three different
    /// bodies at once. Now the question is asked once, at the top of every game update, and the answer is given out
    /// as one record (Now) that nothing changes afterwards.
    ///
    /// Two things are decided, each for itself. The sky planet: the planet with air that the camera is nearest to for
    /// its size, held out to six of its radii, so its cloud goes on being seen from a moon and from space. The ground
    /// body: the one whose gravity holds the camera. Neither is given up lightly: the sky planet never while the camera
    /// is in its air, and otherwise only to one that has been clearly better for two seconds.
    ///
    /// And from the two, and from what the planets' definitions say of air, one answer for all the weather: whether there
    /// is air for it where the camera is (AirHere). On a moon or planet whose definition gives it none there is no weather
    /// of any kind, wherever it stands, inside the reach of a planet with weather too, and whatever is set by hand. The
    /// air pressure where the player stands is not asked: that is the game's own figure and is left to the game.
    ///
    /// Static state with no threads, hooks or resources, and Reset lets go of the game's planets on the way out. A hot
    /// reload starts it clean but for two things handed across (Leave and Arrive): the measure of the low ground, and
    /// which planets were held, so that a planet held on to from far out is not given up by reloading.
    /// </summary>
    internal static class Planets
    {
        /// <summary>The sky planet is held out to this many of its greatest radii from its centre, and its weather is seen in full out to FadeRadii.</summary>
        public const double HoldRadii = 6.0, FadeRadii = 5.0;

        // A sky planet already held is given up only this much further out than it is taken up. Without the margin a
        // camera resting at the hold distance took the planet up and gave it up on alternate updates, and each taking
        // up begins the weather model again from nothing. (Its weather has faded to nothing by HoldRadii, so nothing
        // is seen of it in the margin.)
        private const double GiveUpRadii = HoldRadii * 1.05;

        // A planet is given up for another only when the other has been better by this share for this many seconds.
        private const double BetterBy = 0.2, BetterFor = 2.0;

        private static readonly PlanetFrame Empty = new PlanetFrame();
        private static volatile PlanetFrame _now = Empty;

        /// <summary>The record of this update. Never null: with no world it names no planet. Take one copy and read that.</summary>
        public static PlanetFrame Now => _now;

        /// <summary>
        /// Whether there is air where the camera is for weather to be in. Whatever falls, lands, lies on things, blows, sounds
        /// or flashes round the player asks this, and not the air pressure, or goes by something that has asked it:
        /// WeatherState.StrengthHere and StormHere (how hard it is coming down) and WeatherMap.HereValid (what the model has
        /// for this place).
        ///
        /// (Outside the game, where no planet has been made up either, there is nothing to say no by, and it is yes: the
        /// checks of one part alone are run so.)
        /// </summary>
        public static bool AirHere => _now.OnSkyPlanet || _number == 0;

        // One of the two things decided: what is held, and who is contending for it and since when.
        private sealed class Role
        {
            public PlanetFacts Held, Rival;
            public double Since;
        }

        private static readonly Role SkyRole = new Role(), GroundRole = new Role();
        private static readonly Dictionary<long, PlanetFacts> Known = new Dictionary<long, PlanetFacts>();
        private static readonly List<PlanetFacts> Here = new List<PlanetFacts>();
        private static readonly List<long> Gone = new List<long>();
        private static long _number;

        // The low ground of a planet, as the weather model measured it, kept by the planet's number.
        private sealed class Survey
        {
            public long Key;
            public float LowShare, LowGround;
        }

        private static volatile Survey _survey;

        // ---- every game update, before anything else ----------------------------------------------------------

        public static void Update()
        {
            try
            {
                _number++;
                if (MySession.Static == null || MySector.MainCamera == null)
                {
                    SkyRole.Held = SkyRole.Rival = GroundRole.Held = GroundRole.Rival = _bareHeld = _shownSky = null;
                    Known.Clear();
                    GroundSurvey.Reset();
                    SunPath.Reset();
                    _heldBefore = null;     // (planets held before a hot reload were another world's, if there is no world now)
                    _now = Empty;
                    return;
                }

                Vector3D camera = MySector.MainCamera.Position;
                Gather();
                if (_heldBefore != null)
                    HoldAgain();
                PlanetFrame frame = Decide(Here, camera, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
                frame.Number = _number;
                World(frame);
                _now = frame;
                SayAverage(frame);

                if (WeatherState.PlanetCheck > 0.5f)
                    Check(frame, camera);
                else if (_checked > 0)
                    CheckEnds();
            }
            catch (Exception ex)
            {
                // The record of the last update stays. (Said once: this runs sixty times a second.)
                if (!_failed)
                    Plugin.Log("Planet context: " + ex);
                _failed = true;
            }
        }

        private static bool _failed, _sunFailed;

        /// <summary>On unload: lets go of the game's planets.</summary>
        public static void Reset()
        {
            SkyRole.Held = SkyRole.Rival = GroundRole.Held = GroundRole.Rival = _bareHeld = _shownSky = null;
            Known.Clear();
            Here.Clear();
            _survey = null;
            _heldBefore = null;
            _oldHeld = null;
            _now = Empty;
            GroundSurvey.Reset();
            GroundWords.Reset();
            SunPath.Reset();
            AverageSaid.Clear();
        }

        // ---- across a hot reload ------------------------------------------------------------------------------------

        // The numbers of the planets the copy of the plugin before this one held, sky and ground (0 for none), until
        // the first update in a world has looked for them.
        private static long[] _heldBefore;

        /// <summary>
        /// On unload, before Reset: leaves for the next copy of the plugin the measure of the low ground and the
        /// numbers of the planets held. (The facts of the planets are not left: the next copy reads them again.)
        /// </summary>
        public static void Leave()
        {
            GroundSurvey.Leave();
            Survey survey = _survey;
            ReloadRecord.Leave("planets", new object[]
            {
                survey != null, survey != null ? survey.Key : 0L, survey != null ? survey.LowShare : 0f, survey != null ? survey.LowGround : 0f,
                SkyRole.Held != null ? SkyRole.Held.Key : 0L, GroundRole.Held != null ? GroundRole.Held.Key : 0L
            });
        }

        /// <summary>On load: takes up what the copy before left.</summary>
        public static void Arrive()
        {
            if (!(ReloadRecord.Take("planets", true) is object[] left) || left.Length != 6 || !(left[0] is bool surveyed) || !(left[1] is long key)
                || !(left[2] is float lowShare) || !(left[3] is float lowGround) || !(left[4] is long sky) || !(left[5] is long ground))
                return;

            if (surveyed)
                _survey = new Survey { Key = key, LowShare = lowShare, LowGround = lowGround };
            if (sky != 0L || ground != 0L)
                _heldBefore = new[] { sky, ground };
        }

        // The first update in a world after a hot reload: the planets that were held are held again, if they are still
        // there. From then on the rule decides as ever, and gives up one that no longer stands.
        private static void HoldAgain()
        {
            foreach (PlanetFacts planet in Here)
            {
                if (planet.Key == _heldBefore[0] && SkyRole.Held == null)
                    SkyRole.Held = planet;
                if (planet.Key == _heldBefore[1] && GroundRole.Held == null)
                    GroundRole.Held = planet;
            }

            _heldBefore = null;
        }

        // The planets of the world, as facts. A planet's facts are read once and kept by its number; they are read
        // again only if the game has a different object under that number or has moved it.
        private static void Gather()
        {
            Here.Clear();
            List<MyPlanet> planets = MyPlanets.GetPlanets();
            if (planets != null)
            {
                for (int n = 0; n < planets.Count; n++)
                {
                    MyPlanet planet = planets[n];
                    if (planet == null || planet.Closed || planet.MarkedForClose)
                        continue;

                    long key = planet.EntityId;
                    if (!Known.TryGetValue(key, out PlanetFacts facts) || !ReferenceEquals(facts.Planet, planet) || facts.Centre != planet.PositionComp.GetPosition())
                    {
                        facts = Read(planet);
                        Known[key] = facts;
                        Plugin.Log("Planet context: read " + Describe(facts) + ".");
                    }
                    else if (facts.HasAir && _number % 30 == 0)
                    {
                        SkyAgain(planet, facts);
                    }

                    Here.Add(facts);
                }
            }

            if (Known.Count == Here.Count)
                return;

            Gone.Clear();
            foreach (KeyValuePair<long, PlanetFacts> pair in Known)
            {
                if (!Here.Contains(pair.Value))
                    Gone.Add(pair.Key);
            }

            foreach (long key in Gone)
                Known.Remove(key);
        }

        // A planet's facts from the game. Each is read in a step of its own: a fact the game does not give (a planet
        // from a mod with no definition, a member that has changed) gets a stand-in and is named in Defaulted, and
        // the rest are still read.
        private static PlanetFacts Read(MyPlanet planet)
        {
            var facts = new PlanetFacts { Planet = planet, Key = planet.EntityId };
            var missing = new List<string>();
            facts.Centre = planet.PositionComp.GetPosition();
            facts.Radius = planet.AverageRadius;
            facts.MinRadius = planet.MinimumRadius;
            facts.MaxRadius = planet.MaximumRadius;
            facts.Span = planet.MaximumRadius - planet.MinimumRadius;

            // (Whether there is air is for the definition to say, and the game's own air goes by that: what is breathed, what
            // thrusters and parachutes push on. The flag on the planet itself is a copy made the day the planet was, kept in the
            // save; it only says whether the planet's sky is drawn, and is wrong if the definition has been changed since.)
            facts.HasAir = planet.HasAtmosphere;
            Try(missing, "air", () => facts.HasAir = planet.Generator.HasAtmosphere);
            Try(missing, "name", () => facts.Name = planet.StorageName ?? "?");
            Try(missing, "seed", () => facts.Seed = planet.GetInitArguments.Seed);
            Try(missing, "kind", () => facts.Kind = planet.Generator.Id.SubtypeName);
            Try(missing, "temperature", () => facts.Level = planet.Generator.DefaultSurfaceTemperature.ToString());

            // (The stand-in for the hills is what the radii themselves say.)
            float radius = Math.Max(facts.Radius, 1f);
            facts.HillMin = (facts.MinRadius - facts.Radius) / radius;
            facts.HillMax = (facts.MaxRadius - facts.Radius) / radius;
            Try(missing, "hills", () =>
            {
                facts.HillMin = planet.Generator.HillParams.Min;
                facts.HillMax = planet.Generator.HillParams.Max;
            });

            Try(missing, "air limit", () => facts.AirLimit = planet.AtmosphereAltitude);
            facts.SurfaceDensity = 1f;
            Try(missing, "air density", () => facts.SurfaceDensity = planet.Generator.Atmosphere.Density);
            AirMadeWhole(facts, missing);
            Try(missing, "greatest wind", () => facts.MaxWind = planet.Generator.Atmosphere.MaxWindSpeed);
            Try(missing, "air shell", () => facts.ShellRadius = planet.AtmosphereRadius);
            Try(missing, "sky", () => facts.Air = new PlanetAir(planet.AtmosphereSettings, ShellOf(facts)));

            facts.SurfaceGravity = 1f;
            facts.Falloff = 7f;
            Try(missing, "gravity", () =>
            {
                MyPlanetInitArguments made = planet.GetInitArguments;
                if (!(made.SurfaceGravity > 0f) || !(made.GravityFalloff > 0f))
                    throw new InvalidOperationException();
                facts.SurfaceGravity = made.SurfaceGravity;
                facts.Falloff = made.GravityFalloff;
            });
            facts.GravityEnds = GravityEnds(facts.MaxRadius, facts.SurfaceGravity, facts.Falloff);
            facts.Defaulted = string.Join(", ", missing);
            return facts;
        }

        // What the game gave of a planet's air, made whole (from the facts alone, so the check outside the game runs the same).
        //
        // A definition that says there is air and then gives it no density has none: the game's own figure for it is nothing at
        // any height. A body with no air has no height at which it ends. And where there is air and the game gives no such height,
        // or something that is none, the stand-in is the game's own rule with its usual figures: twice the height of the highest
        // hills of a planet whose hills reach 0.12 of its radius.
        internal static void AirMadeWhole(PlanetFacts facts, List<string> missing)
        {
            if (!facts.HasAir || !(facts.SurfaceDensity > 0f))
            {
                facts.HasAir = false;
                facts.SurfaceDensity = facts.AirLimit = 0f;
                return;
            }

            if (facts.AirLimit > 0f && facts.AirLimit < 1e9f)
                return;
            facts.AirLimit = 0.24f * facts.Radius;
            if (!missing.Contains("air limit"))
                missing.Add("air limit");
        }

        private static float ShellOf(PlanetFacts facts)
        {
            return facts.ShellRadius / Math.Max(facts.Radius, 1f);
        }

        // The game itself never changes a planet's sky once the world is loaded, but a mod can, and its renderer follows at
        // once (MyPlanet.AtmosphereSettings). Looked at twice a second; only the sky is read again, not the planet, so the
        // weather goes on as it was.
        private static void SkyAgain(MyPlanet planet, PlanetFacts facts)
        {
            if (_skyFailed)
                return;

            try
            {
                var settings = planet.AtmosphereSettings;
                float shell = ShellOf(facts);
                if (facts.Air.MadeFrom(settings, shell))
                    return;

                facts.Air = new PlanetAir(settings, shell);
                if (_skySaid < 5)
                    Plugin.Log("Planet context: the sky of \"" + facts.Name + "\" was changed while the game ran: " + facts.Air.Says() + (++_skySaid == 5 ? ". (Further changes are followed and not written here.)" : "."));
            }
            catch (Exception ex)
            {
                _skyFailed = true;
                Plugin.Log("Planet context: the sky settings could not be read again, and are left as they were first read. " + ex.Message);
            }
        }

        private static bool _skyFailed;
        private static int _skySaid;

        private static void Try(List<string> missing, string what, Action read)
        {
            try
            {
                read();
            }
            catch
            {
                missing.Add(what);
            }
        }

        // The game ends a planet's gravity where it has fallen to a twentieth of a g.
        private static float GravityEnds(float maxRadius, float gravity, float falloff)
        {
            return maxRadius * (float)Math.Pow(Math.Max(gravity, 0.05f) / 0.05f, 1.0 / Math.Max(falloff, 0.1f));
        }

        // The facts of the world, which belong to no planet: the sun and the length of the day.
        private static void World(PlanetFrame frame)
        {
            try
            {
                frame.Sun = MySector.DirectionToSunNormalized;
                frame.Path = SunPath.Update();
            }
            catch (Exception ex)
            {
                // (The path as it was last known goes on being used. Said once: this runs sixty times a second.)
                frame.Path = SunPath.Now;
                if (!_sunFailed)
                    Plugin.Log("Planet context: how the sun goes could not be read: " + ex);
                _sunFailed = true;
            }

            frame.SunAxis = (Vector3)frame.Path.Axis;
            frame.DaySeconds = (float)frame.Path.DaySeconds;
        }

        // ---- the rule ------------------------------------------------------------------------------------------

        // Which of these planets is the sky planet and which the ground body, for a camera at this place at this time
        // (seconds, from any beginning). It goes by the facts alone and asks nothing of the game, so it is the same
        // rule in the game and in the check outside it (Roles).
        private static PlanetFrame Decide(List<PlanetFacts> planets, Vector3D camera, double time)
        {
            // The sky planet: among planets with air that the camera is within the hold distance of, the one it is
            // lowest over for the planet's size.
            PlanetFacts bestSky = null, bestGround = null;
            double bestHeight = double.MaxValue, bestPull = 0.0;
            foreach (PlanetFacts planet in planets)
            {
                double far = Vector3D.Distance(camera, planet.Centre);
                if (planet.HasAir && far < HoldRadii * planet.MaxRadius)
                {
                    double height = SkyHeight(planet, far);
                    if (height < bestHeight)
                    {
                        bestHeight = height;
                        bestSky = planet;
                    }
                }

                double pull = planet.GravityAt(far);
                if (pull > bestPull)
                {
                    bestPull = pull;
                    bestGround = planet;
                }
            }

            PlanetFacts sky = SkyRole.Held;
            bool skyStands = false, skyFixed = false;
            double skyHeight = 0.0;
            if (sky != null)
            {
                double far = Vector3D.Distance(camera, sky.Centre);
                skyStands = planets.Contains(sky) && sky.HasAir && far < GiveUpRadii * sky.MaxRadius;
                skyFixed = far < sky.Radius + sky.AirLimit;     // in its air: never given up
                skyHeight = SkyHeight(sky, far);
            }

            // (Better by a fifth: a fifth lower for its size.)
            Settle(SkyRole, bestSky, skyStands, skyFixed, bestSky != null && bestHeight < skyHeight - BetterBy * Math.Abs(skyHeight), time);

            PlanetFacts ground = GroundRole.Held;
            double groundPull = ground != null && planets.Contains(ground) ? ground.GravityAt(Vector3D.Distance(camera, ground.Centre)) : 0.0;
            Settle(GroundRole, bestGround, groundPull > 0.0, false, bestGround != null && bestPull > groundPull * (1.0 + BetterBy), time);

            var frame = new PlanetFrame { Sky = SkyRole.Held, Ground = GroundRole.Held };
            frame.Bare = _bareHeld = BareAt(planets, camera, frame.Sky);
            if (frame.Ground != null)
                frame.GroundDistance = Vector3D.Distance(camera, frame.Ground.Centre);
            if (frame.Sky != null)
            {
                frame.SkyDistance = Vector3D.Distance(camera, frame.Sky.Centre);
                // (Bodies without air have had their say in Bare, by where the camera is; how hard they pull does not count. Nor
                // does it matter to be out of all gravity: a light planet's air can reach further up than its gravity does. But on
                // another planet that has air of its own the answer is no: the weather that is modelled is not that planet's.)
                bool another = frame.Ground != null && frame.Ground.HasAir && !ReferenceEquals(frame.Ground, frame.Sky);
                frame.OnSkyPlanet = frame.Bare == null && !another && frame.SkyDistance < frame.Sky.Radius + frame.Sky.AirLimit;
                frame.Presence = Shown(frame.Sky, frame.SkyDistance, time);
                frame.LowGround = frame.Sky.MinRadius;
                Survey survey = _survey;
                if (survey != null && survey.Key == frame.Sky.Key)
                {
                    frame.GroundKnown = true;
                    frame.LowShare = survey.LowShare;
                    frame.LowGround = survey.LowGround;
                }
            }

            if (frame.Sky == null)
                _shownSky = null;
            return frame;
        }

        // ---- how much of the sky planet's weather is seen (FarPlanets.cs draws by it) ------------------------------------

        // The planet it was last worked out for, then, and what it came to.
        private static PlanetFacts _shownSky;
        private static double _shownAt;
        private static float _shown;

        /// <summary>
        /// How much of the sky planet's weather is to be seen from this far, by distance alone: 1 out to FadeRadii, 0 from
        /// HoldRadii on, eased between.
        /// </summary>
        internal static float SeenAt(double radii)
        {
            double t = MathHelper.Clamp((HoldRadii - radii) / (HoldRadii - FadeRadii), 0.0, 1.0);
            return (float)(t * t * (3.0 - 2.0 * t));
        }

        // How much of the sky planet's weather is seen (Presence). By distance (SeenAt), and never faster than all of it in
        // BetterFor seconds: so it goes out over the two seconds in which another planet waits to take its place, and is
        // gone when that one does; and a planet taken from another comes in over the same time, while the game's own air and
        // cloud of it go out by the same share (FarPlanets). A planet taken up from none (a world loaded, a reload, coming in
        // from deep space) or with the camera already inside its air is seen as it should be at once: there is nothing on
        // the screen for it to come from.
        private static float Shown(PlanetFacts sky, double far, double time)
        {
            bool inAir = far < sky.Radius + sky.AirLimit;
            float want = SkyRole.Rival != null && !inAir ? 0f : SeenAt(far / Math.Max(sky.MaxRadius, 1f));
            if (!ReferenceEquals(sky, _shownSky))
                _shown = _shownSky != null && !inAir ? 0f : want;
            else
            {
                float most = (float)(Math.Max(time - _shownAt, 0.0) / BetterFor);
                _shown += MathHelper.Clamp(want - _shown, -most, most);
            }

            _shownSky = sky;
            _shownAt = time;
            return _shown;
        }

        // How high the camera is over a planet's average radius, for the planet's size.
        private static double SkyHeight(PlanetFacts planet, double fromCentre)
        {
            return (fromCentre - planet.Radius) / Math.Max(planet.Radius, 1f);
        }

        // The same with the body's own hills counted at half, for as far up as they go: whoever stands on a summit stands on the
        // body, and is not to be taken for somebody flying over it.
        private static double OverGround(PlanetFacts body, double fromCentre)
        {
            double top = Math.Max(body.MaxRadius, body.Radius);
            return (0.5 * (Math.Min(fromCentre, top) - body.Radius) + Math.Max(fromCentre - top, 0.0)) / Math.Max(body.Radius, 1f);
        }

        // Which body without air the camera is at, if any.
        //
        // It goes by where the camera is and not by what pulls it hardest. A small moon close to a large planet can be out-pulled
        // on its own ground: 80 km from the middle of the stock planet, a little outside its air, the planet pulls harder than
        // the game's Moon does. And a moon that stands in the planet's own air would have the planet's weather on it, by the
        // planet's gravity and by its air pressure both.
        //
        // So the camera is at such a body when it is within half as far again of its middle as its highest ground (its gravity
        // ends a little inside that), and is lower over it, for its size, than it is over the sky planet. Anyone standing on the
        // body is next to nothing over it, so is always at it; anyone standing on the planet is as low over the planet, so never
        // is, even straight under a moon that all but touches the ground. The body the camera was at a moment ago counts as a
        // little nearer than it is (by a fiftieth of its radius: 190 m on the game's Moon), so that a camera resting on the line
        // between two bodies does not go to and fro.
        private const double AtBareRadii = 1.5, BareHolds = 0.02;
        private static PlanetFacts _bareHeld;

        private static PlanetFacts BareAt(List<PlanetFacts> planets, Vector3D camera, PlanetFacts sky)
        {
            PlanetFacts at = null;
            double lowest = sky != null ? OverGround(sky, Vector3D.Distance(camera, sky.Centre)) : double.MaxValue;
            foreach (PlanetFacts body in planets)
            {
                if (body.HasAir)
                    continue;

                double holds = ReferenceEquals(body, _bareHeld) ? BareHolds : 0.0, far = Vector3D.Distance(camera, body.Centre) - holds * body.Radius;
                double over = OverGround(body, far);
                if (far < AtBareRadii * body.MaxRadius && over < lowest)
                {
                    at = body;
                    lowest = over;
                }
            }

            return at;
        }

        // One role, settled for this update. What is held is kept while it still stands, unless the best to be had is
        // another, is clearly better, and has been so without a break for long enough. What no longer stands gives way
        // to the best at once.
        private static void Settle(Role role, PlanetFacts best, bool heldStands, bool heldFixed, bool bestIsBetter, double time)
        {
            if (role.Held == null || !heldStands)
            {
                role.Held = best;
                role.Rival = null;
                return;
            }

            if (best == null || ReferenceEquals(best, role.Held) || heldFixed || !bestIsBetter)
            {
                role.Rival = null;
                return;
            }

            if (!ReferenceEquals(role.Rival, best))
            {
                role.Rival = best;
                role.Since = time;
                return;
            }

            if (time - role.Since >= BetterFor)
            {
                role.Held = best;
                role.Rival = null;
            }
        }

        /// <summary>
        /// The weather model's measure of a planet's low ground, when it has read the ground (game thread). It is kept
        /// by the planet's number, so it stays while the model is switched off or begun again on the same planet.
        /// </summary>
        public static void Surveyed(long key, float lowShare, float lowGround)
        {
            GroundSurvey.LowGroundIs(key, lowGround);
            SurveyedBefore(key, lowShare, lowGround);
        }

        /// <summary>The same for a planet come back to, whose weather has its ground with it and waits for no reading: the ground survey is left to come to it in its own time.</summary>
        public static void SurveyedBefore(long key, float lowShare, float lowGround)
        {
            _survey = new Survey { Key = key, LowShare = lowShare, LowGround = lowGround };
            PlanetFrame now = _now;
            if (now.Sky == null || now.Sky.Key != key)
                return;

            // (The record of this update is given out again with the measure in it, so the sky can be drawn by it this frame.)
            _now = new PlanetFrame
            {
                Sky = now.Sky, Ground = now.Ground, Bare = now.Bare, OnSkyPlanet = now.OnSkyPlanet, Presence = now.Presence, SkyDistance = now.SkyDistance, GroundDistance = now.GroundDistance,
                GroundKnown = true, LowShare = lowShare, LowGround = lowGround, Sun = now.Sun, SunAxis = now.SunAxis, DaySeconds = now.DaySeconds, Path = now.Path, Number = now.Number
            };
        }

        // ---- a planet made up outside the game -----------------------------------------------------------------

        private const long MadeUpKey = 0x57530C10L;

        /// <summary>
        /// The facts of a made-up planet, for the pictures drawn outside the game. Its low ground is its lowest
        /// ground and its average radius, at lowRadius from the centre, and its highest ground is span above that.
        /// The air ends where the game would end it on a planet of that radius made from its Earth-like definition
        /// (hills to 0.12 of the radius, air to twice their height): 14,400 m at 60 km.
        /// </summary>
        public static PlanetFacts MadeUpFacts(float lowRadius, float span, float gravity = 1f, float density = 1f)
        {
            float radius = Math.Max(lowRadius, 1000f);
            return new PlanetFacts
            {
                Key = MadeUpKey, Name = "made up", Kind = "made up", Level = "Cozy", Centre = Vector3D.Zero,
                Radius = radius, MinRadius = radius, MaxRadius = radius + span, Span = span, HillMin = 0f, HillMax = span / radius,
                HasAir = true, AirLimit = 0.24f * radius, SurfaceDensity = density, MaxWind = 80f, ShellRadius = 1.75f * radius, Air = PlanetAir.MadeUp(),
                SurfaceGravity = gravity, Falloff = 7f, GravityEnds = GravityEnds(radius + span, gravity, 7f)
            };
        }

        /// <summary>The facts of a made-up body without air: the game's Moon (9.5 km, hills of 600 m, a quarter of a g), unless other figures are given.</summary>
        internal static PlanetFacts MadeUpMoon(Vector3D centre, float radius = 9500f, float span = 600f, float gravity = 0.25f)
        {
            PlanetFacts moon = MadeUpFacts(radius, span, gravity);
            moon.Key = MadeUpKey + 1;
            moon.Name = "moon";
            moon.HasAir = false;
            moon.Centre = centre;
            AirMadeWhole(moon, new List<string>());
            return moon;
        }

        /// <summary>
        /// Outside the game: makes up the planet the pictures are of (Sky.TestRadius, and Sky.TestMountains from its
        /// lowest ground to its highest; 60 km and 7 km unless a check sets them), and gives it out as the record, as
        /// the game's update gives out a real one. The camera is taken to stand on it, or with Sky.TestMoon set on a moon
        /// without air whose middle is that many km from the planet's. The day is the two hours of the owner's worlds.
        /// </summary>
        public static PlanetFrame MadeUp()
        {
            PlanetFacts moon = Sky.TestMoon > 0f ? MadeUpMoon(new Vector3D(0.0, Sky.TestMoon * 1000.0, 0.0)) : null;
            return GivenOut(MadeUpFacts(Sky.TestRadius, Sky.TestMountains, 1f, Sky.TestAir), SunPath.MadeUp, 0f, moon);
        }

        /// <summary>Outside the game: the same for any planet, under any sun (tools\climate-check.ps1). `lowGround`: the radius of its low ground in metres, or 0 where that is its lowest ground, as on the made-up planet. `moon`: the body without air that the camera stands on, if it is not on the planet. (Under a name of its own: the checks look MadeUp up by its name.)</summary>
        public static PlanetFrame GivenOut(PlanetFacts facts, SunPath path, float lowGround, PlanetFacts moon = null)
        {
            if (lowGround <= 0f)
                lowGround = facts.MinRadius;
            var frame = new PlanetFrame
            {
                Sky = facts, Ground = moon ?? facts, Bare = moon, OnSkyPlanet = moon == null, Presence = 1f, SkyDistance = moon != null ? moon.Centre.Length() : facts.Radius, GroundDistance = (moon ?? facts).Radius,
                GroundKnown = true, LowShare = (lowGround - facts.MinRadius) / Math.Max(facts.Span, 1f), LowGround = lowGround, DaySeconds = (float)path.DaySeconds, Path = path, Number = ++_number
            };
            _now = frame;
            return frame;
        }

        /// <summary>
        /// Outside the game (NoAirCheck.cs): the record as the rule gives it for a camera at a place among made-up planets at a
        /// time in seconds, given out as the game's update gives out a real one. `goesOn`: what was held a moment ago is still
        /// held, as it is from one update to the next; without it the rule begins afresh, as on loading a world there.
        /// </summary>
        internal static PlanetFrame Pretend(List<PlanetFacts> planets, Vector3D camera, double time, bool goesOn)
        {
            if (!goesOn)
                SkyRole.Held = SkyRole.Rival = GroundRole.Held = GroundRole.Rival = _bareHeld = _shownSky = null;
            PlanetFrame frame = Decide(planets, camera, time);
            frame.Number = ++_number;
            _now = frame;
            return frame;
        }

        /// <summary>
        /// Outside the game (tools\planet-check.ps1): the two roles as the rule gives them for a camera at a list of
        /// places about a made-up planet with air and an airless moon beside it, a line each. The places are gone
        /// through in order as one journey, a minute of the rule's time apart, so the holding on is in it as well.
        /// </summary>
        public static string Roles()
        {
            PlanetFacts planet = MadeUpFacts(60000f, 7000f);
            planet.Name = "planet";
            PlanetFacts moon = MadeUpMoon(new Vector3D(200000.0, 0.0, 0.0));
            var both = new List<PlanetFacts> { planet, moon };

            var places = new[]
            {
                new KeyValuePair<string, Vector3D>("on the planet's ground", new Vector3D(0.0, 60002.0, 0.0)),
                new KeyValuePair<string, Vector3D>("20 km over it", new Vector3D(0.0, 80000.0, 0.0)),
                new KeyValuePair<string, Vector3D>("100 km over it", new Vector3D(0.0, 160000.0, 0.0)),
                new KeyValuePair<string, Vector3D>("on the moon's ground", new Vector3D(200000.0, 9502.0, 0.0)),
                new KeyValuePair<string, Vector3D>("5 radii from the planet", new Vector3D(0.0, 5.0 * 67000.0, 0.0)),
                new KeyValuePair<string, Vector3D>("5.5 radii from the planet", new Vector3D(0.0, 5.5 * 67000.0, 0.0)),
                new KeyValuePair<string, Vector3D>("7 radii from the planet", new Vector3D(0.0, 7.0 * 67000.0, 0.0)),
                new KeyValuePair<string, Vector3D>("back on the planet's ground", new Vector3D(0.0, 60002.0, 0.0)),
            };

            Role keptSky = new Role { Held = SkyRole.Held, Rival = SkyRole.Rival, Since = SkyRole.Since }, keptGround = new Role { Held = GroundRole.Held, Rival = GroundRole.Rival, Since = GroundRole.Since };
            PlanetFacts keptBare = _bareHeld, keptShown = _shownSky;
            double keptShownAt = _shownAt;
            float keptShownAs = _shown;
            SkyRole.Held = SkyRole.Rival = GroundRole.Held = GroundRole.Rival = _bareHeld = _shownSky = null;
            var sb = new StringBuilder();
            CultureInfo c = CultureInfo.InvariantCulture;
            double time = 0.0;
            foreach (KeyValuePair<string, Vector3D> place in places)
            {
                // (Twice, three seconds apart: a change of planet that waits its two seconds is through by the second.)
                Decide(both, place.Value, time);
                PlanetFrame frame = Decide(both, place.Value, time + 3.0);
                time += 60.0;
                Terrain(frame, out _, out float terrain);
                sb.Append(place.Key).Append(": sky=").Append(frame.Sky == null ? "none" : frame.Sky.Name)
                    .Append(" ground=").Append(frame.Ground == null ? "none" : frame.Ground.Name)
                    .Append(" onSky=").Append(frame.OnSkyPlanet ? "yes" : "no")
                    .Append(" presence=").Append(frame.Presence.ToString("0.00", c))
                    .Append(" groundLayerRadius=").Append(terrain.ToString("0", c))
                    .Append(" air=").Append(frame.Sky == null ? "0.000" : frame.Sky.DensityAt(frame.SkyDistance).ToString("0.000", c))
                    .Append(" pull=").Append(frame.Ground == null ? "0.000" : frame.Ground.GravityAt(frame.GroundDistance).ToString("0.000", c))
                    .Append('\n');
            }

            SkyRole.Held = keptSky.Held; SkyRole.Rival = keptSky.Rival; SkyRole.Since = keptSky.Since;
            GroundRole.Held = keptGround.Held; GroundRole.Rival = keptGround.Rival; GroundRole.Since = keptGround.Since;
            _bareHeld = keptBare;
            _shownSky = keptShown;
            _shownAt = keptShownAt;
            _shown = keptShownAs;
            return sb.ToString();
        }

        // ---- what the readers ask ------------------------------------------------------------------------------

        /// <summary>
        /// Whose ground is painted with what lies on it (snow, wet): the sky planet's, at any distance at which there
        /// is one, and not only from inside its air. The radius is a little over its highest ground; 0 says no ground
        /// is painted. Ground of any other body (a moon under the sky planet's weather, an airless planet) is left bare:
        /// also where that body all but touches the planet, and some of its ground is nearer the planet's middle than that
        /// radius. Nothing is then painted while the camera is at it, for what is painted is told by that distance alone.
        /// </summary>
        public static void Terrain(PlanetFrame frame, out Vector3D centre, out float radius)
        {
            PlanetFacts sky = frame.Sky, bare = frame.Bare;
            centre = sky != null ? sky.Centre : Vector3D.Zero;
            radius = sky != null ? sky.MaxRadius * 1.02f : 0f;
            if (bare != null && sky != null && Vector3D.Distance(bare.Centre, centre) - bare.MaxRadius < radius)
                radius = 0f;
        }

        /// <summary>
        /// The body the camera's height over the ground is measured on: the one without air it is at (a planet close by may pull
        /// harder there), or the one whose gravity holds it, or with neither, the sky planet.
        /// </summary>
        public static PlanetFacts Under(PlanetFrame frame)
        {
            return frame.Bare ?? frame.Ground ?? frame.Sky;
        }

        /// <summary>
        /// Where no weather can be because there is no air for it: that, in plain words, and whose air is missing. Nothing at
        /// all ("") where there is air, and with no world loaded. For the status lines, and for the answer to whoever sets
        /// weather by hand in such a place: the setting is kept, and does nothing until there is air again.
        /// </summary>
        public static string NoAirSays()
        {
            PlanetFrame frame = _now;
            if (frame.OnSkyPlanet || frame.Number == 0)
                return string.Empty;

            CultureInfo c = CultureInfo.InvariantCulture;
            if (frame.Bare != null)
                return "No air here, so no weather: \"" + frame.Bare.Name + "\" has no atmosphere."
                    + (frame.Sky == null ? "" : Sky.InPlanetsSky(frame) ? " It stands in the sky of \"" + frame.Sky.Name + "\", and none of that sky is drawn while you are here."
                        : " The cloud of \"" + frame.Sky.Name + "\" is still seen from here, its middle " + (frame.SkyDistance / 1000.0).ToString("0", c) + " km off.");
            if (frame.Sky == null)
                return "No air here, so no weather: you are in open space.";
            // (For the two seconds it takes to go over from one planet's weather to another's, or for as long as one stands in the other's air.)
            if (frame.Ground != null && frame.Ground.HasAir && !ReferenceEquals(frame.Ground, frame.Sky))
                return "No weather here: the weather is still that of \"" + frame.Sky.Name + "\", and you are on \"" + frame.Ground.Name + "\".";
            return "No air here, so no weather: you are " + ((frame.SkyDistance - frame.Sky.Radius - frame.Sky.AirLimit) / 1000.0).ToString("0.0", c) + " km above the air of \"" + frame.Sky.Name + "\".";
        }

        // ---- the average radius and the low ground --------------------------------------------------------------
        //
        // The game draws ground more than 30 km from the camera pulled towards the planet's average radius, by up to four
        // fifths of the way from 70 km on, and the cloud and its shadow are moved to match (Sky.cs). How far, and whether up or
        // down, goes by the one figure said here, which no one could see before: on most planets the average is under the
        // low ground.

        private static readonly HashSet<long> AverageSaid = new HashSet<long>();     // the planets it has been written to the log for

        /// <summary>How far a planet's average radius is from its low ground, in metres and words: "710 m under it". Only once the low ground has been measured.</summary>
        public static string AverageSays(PlanetFrame frame)
        {
            double over = Math.Round((double)frame.Sky.Radius - frame.LowGround);
            return over == 0.0 ? "level with it" : Math.Abs(over).ToString("0", CultureInfo.InvariantCulture) + (over < 0.0 ? " m under it" : " m over it");
        }

        // To the log, once for each planet, as soon as its low ground is known.
        private static void SayAverage(PlanetFrame frame)
        {
            if (frame.Sky == null || !frame.GroundKnown || !AverageSaid.Add(frame.Sky.Key))
                return;
            double over = (double)frame.Sky.Radius - frame.LowGround;
            Plugin.Log("Planet context: the low ground of \"" + frame.Sky.Name + "\" is at " + (frame.LowGround / 1000f).ToString("0.00", CultureInfo.InvariantCulture)
                + " km and its average radius " + AverageSays(frame) + ". The game draws far ground pulled towards the average: from 70 km off, low ground is drawn "
                + Math.Abs(0.8 * over).ToString("0", CultureInfo.InvariantCulture) + " m " + (over < 0.0 ? "lower" : "higher") + " than it stands, and the cloud and its shadow go with it.");
        }

        private static string Describe(PlanetFacts f)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append('"').Append(f.Name).Append("\" (").Append(f.Kind).Append("), radius ").Append((f.Radius / 1000f).ToString("0.0", c))
                .Append(" km, ground from ").Append((f.MinRadius / 1000f).ToString("0.0", c)).Append(" to ").Append((f.MaxRadius / 1000f).ToString("0.0", c))
                .Append(" km (relief ").Append((f.Span / 1000f).ToString("0.0", c)).Append(" km)");
            if (f.HasAir)
                sb.Append(", air to ").Append((f.AirLimit / 1000f).ToString("0.0", c)).Append(" km up at density ").Append(f.SurfaceDensity.ToString("0.00", c))
                    .Append(" (the weather goes by ").Append(f.AirAmount.ToString("0.00", c)).Append(" of the stock planet's air), ").Append(f.Air.Says());
            else
                sb.Append(", no air");
            sb.Append(", gravity ").Append(f.SurfaceGravity.ToString("0.00", c)).Append(" g out to ").Append((f.GravityEnds / 1000f).ToString("0", c)).Append(" km");
            if (f.Defaulted.Length > 0)
                sb.Append(" [not given by the game, stand-ins taken: ").Append(f.Defaulted).Append(']');
            return sb.ToString();
        }

        /// <summary>For the menu's status text and /ws planet: the planet and its facts, in one line.</summary>
        public static string Line()
        {
            PlanetFrame frame = _now;
            CultureInfo c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder("Planet: ");
            if (frame.Sky == null)
                sb.Append("none with air within ").Append(HoldRadii.ToString("0", c)).Append(" of its radii");
            else
            {
                sb.Append(Describe(frame.Sky));
                if (frame.GroundKnown)
                    sb.Append(", low ground at ").Append((frame.LowGround / 1000f).ToString("0.00", c)).Append(" km, average radius ").Append(AverageSays(frame));
                sb.Append("; camera ").Append((frame.SkyDistance / Math.Max(frame.Sky.MaxRadius, 1f)).ToString("0.00", c)).Append(" radii out, ")
                    .Append(frame.OnSkyPlanet ? "in its air" : "out of its air");
                if (frame.Presence < 1f)
                    sb.Append(", weather seen ").Append((frame.Presence * 100f).ToString("0", c)).Append('%');
            }

            if (frame.Bare != null)
                sb.Append("; you are at ").Append(Describe(frame.Bare)).Append(": no air here, so no weather");
            if (frame.Ground != null && !ReferenceEquals(frame.Ground, frame.Sky) && !ReferenceEquals(frame.Ground, frame.Bare))
                sb.Append("; held by the gravity of ").Append(Describe(frame.Ground));
            else if (frame.Ground == null && frame.Sky != null)
                sb.Append(", out of all gravity");
            sb.Append("; ").Append(frame.Path.Says(frame.Sky != null ? frame.Sky.Radius : 0f));
            if (frame.Sky != null)
                sb.Append("; ").Append(GroundSurvey.Says(frame.Sky.Key));
            sb.Append('.');
            if (WeatherState.PlanetCheck > 0.5f)
                sb.Append(' ').Append(CheckSays());
            return sb.ToString();
        }

        // ---- the old lookups, run beside the new (for this build only) ------------------------------------------
        //
        // With the test switch on (WeatherState.PlanetCheck), each of the four questions is also asked of the game
        // the way it was asked before there was one record, and every update on which the old answer and the new are
        // not the same is counted, by question. On the ground of a lone planet none should be. The counts go to the
        // log every ten seconds while they change, and once more when the switch goes off.

        private static MyPlanet _oldHeld;
        private static long _checked, _skyOff, _terrainOff, _underOff, _airOff, _saidAt;
        private static float _airGap, _pullGap;
        private static string _skyFirst, _terrainFirst, _underFirst, _airFirst;

        private static void Check(PlanetFrame frame, Vector3D camera)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            MyPlanet closest = MyGamePruningStructure.GetClosestPlanet(camera);
            string where = frame.Sky != null ? (frame.SkyDistance / Math.Max(frame.Sky.MaxRadius, 1f)).ToString("0.00", c) + " radii out" : "no sky planet";

            // The weather model's: the game's closest, which must have air; or else the one it had, out to six radii.
            MyPlanet oldSky = closest;
            if ((oldSky == null || !oldSky.HasAtmosphere) && _oldHeld != null && !_oldHeld.Closed
                && Vector3D.DistanceSquared(camera, _oldHeld.PositionComp.GetPosition()) < 36.0 * (double)_oldHeld.MaximumRadius * _oldHeld.MaximumRadius)
                oldSky = _oldHeld;
            if (oldSky != null && (!oldSky.HasAtmosphere || oldSky.Closed))
                oldSky = null;
            _oldHeld = oldSky;
            MyPlanet newSky = frame.Sky?.Planet;
            if (!ReferenceEquals(oldSky, newSky))
                Count(ref _skyOff, ref _skyFirst, "old " + Named(oldSky) + ", new " + Named(newSky) + ", " + where);

            // The ground layer's: the game's closest, air or none, while the camera is within 1.3 of its reach; or else the weather model's.
            Vector3D oldCentre = Vector3D.Zero;
            float oldRadius = 0f;
            if (closest != null && Vector3D.Distance(camera, closest.PositionComp.GetPosition()) <= Math.Max(closest.MaximumRadius, closest.AtmosphereRadius) * 1.3)
            {
                oldCentre = closest.PositionComp.GetPosition();
                oldRadius = closest.MaximumRadius * 1.02f;
            }
            else if (oldSky != null)
            {
                oldCentre = oldSky.PositionComp.GetPosition();
                oldRadius = oldSky.MaximumRadius * 1.02f;
            }

            Terrain(frame, out Vector3D newCentre, out float newRadius);
            if (oldRadius != newRadius || (oldRadius > 0f && oldCentre != newCentre))
                Count(ref _terrainOff, ref _terrainFirst, "old radius " + oldRadius.ToString("0", c) + ", new " + newRadius.ToString("0", c) + ", " + where);

            // The height over the ground: the game's closest, air or none.
            MyPlanet newUnder = Under(frame)?.Planet;
            if (!ReferenceEquals(closest, newUnder))
                Count(ref _underOff, ref _underFirst, "old " + Named(closest) + ", new " + Named(newUnder) + ", " + where);

            // The air density: the game's closest, if it has air.
            float oldAir = closest != null && closest.HasAtmosphere ? closest.GetAirDensity(camera) : 0f;
            float newAir = newSky != null ? newSky.GetAirDensity(camera) : 0f;
            if (Math.Abs(oldAir - newAir) > 1e-6f)
                Count(ref _airOff, ref _airFirst, "old " + oldAir.ToString("0.000", c) + ", new " + newAir.ToString("0.000", c) + ", " + where);

            // (And how far the two rules worked out here from the facts are from the game's own figures.)
            if (frame.Sky != null)
                _airGap = Math.Max(_airGap, Math.Abs(newAir - frame.Sky.DensityAt(frame.SkyDistance)));
            float pull = MyGravityProviderSystem.CalculateNaturalGravityInPoint(camera).Length() / 9.81f;
            _pullGap = Math.Max(_pullGap, Math.Abs(pull - (frame.Ground != null ? frame.Ground.GravityAt(frame.GroundDistance) : 0f)));

            _checked++;
            if (_checked - _saidAt >= 600)
            {
                _saidAt = _checked;
                Plugin.Log(CheckSays());
            }
        }

        private static void Count(ref long count, ref string first, string what)
        {
            if (count++ == 0)
                first = what;
        }

        private static string Named(MyPlanet planet)
        {
            return planet == null ? "none" : "\"" + planet.StorageName + "\"";
        }

        private static void CheckEnds()
        {
            Plugin.Log(CheckSays() + " (The check was switched off; its counts begin again from nothing.)");
            _checked = _skyOff = _terrainOff = _underOff = _airOff = _saidAt = 0;
            _airGap = _pullGap = 0f;
            _skyFirst = _terrainFirst = _underFirst = _airFirst = null;
            _oldHeld = null;
        }

        /// <summary>The counts of the check so far, in one line.</summary>
        public static string CheckSays()
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            return "Planet check: over " + _checked + " updates the old lookups differed from the record on: sky planet " + _skyOff + First(_skyFirst)
                + ", ground layer's planet " + _terrainOff + First(_terrainFirst) + ", body under the camera " + _underOff + First(_underFirst)
                + ", air density " + _airOff + First(_airFirst) + ". Furthest the record's own rules were from the game's figures: air density "
                + _airGap.ToString("0.0000", c) + ", gravity " + _pullGap.ToString("0.0000", c) + " g.";
        }

        private static string First(string first)
        {
            return first == null ? "" : " (first: " + first + ")";
        }
    }
}
