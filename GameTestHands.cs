using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Engine.Platform.VideoMode;
using Sandbox.Engine.Utils;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.Gui;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.Screens;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace WeatherSurfaces
{
    /// <summary>A scene that this weather, or this world, has nothing for: there is no fog today, say. That is told, and is no fault.</summary>
    internal sealed class TestSkipped : Exception
    {
        public TestSkipped(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// What the test does to the game, with the game's own means: the same calls its own menus and tools make. Read in the game's
    /// code (1.211.019) member by member; tools\gametest-check.ps1 looks that each of them is there.
    /// </summary>
    internal sealed class GameHands : TestHands
    {
        private object _left;                           // the world that stood when another was asked for
        private double _menuSince = -1.0, _stoodSince = -1.0;
        private int _saving;                            // 0: not asked; 1: asked; 2: begun
        private DateTime _savedFrom;
        private long _told;                             // the plugin's count of updates when the settings were last put in
        private TestCounts _counted = new TestCounts();

        public override double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        public override void Log(string line) => Plugin.Log(line);

        // ---- the game as a whole ------------------------------------------------------------------------------------

        public override bool AtMenu
        {
            get
            {
                var menu = MyScreenManager.GetFirstScreenOfType<MyGuiScreenMainMenuBase>();
                bool there = menu != null && menu.State == MyGuiScreenState.OPENED && MyScreenManager.GetFirstScreenOfType<MyGuiScreenLoading>() == null;
                _menuSince = !there ? -1.0 : _menuSince < 0.0 ? Now : _menuSince;
                return there && Now - _menuSince > 2.0;
            }
        }

        public override string DataPath => VRage.FileSystem.MyFileSystem.UserDataPath;

        public override string Screens
        {
            get
            {
                var names = new List<string>();
                foreach (MyGuiScreenBase screen in MyScreenManager.Screens)
                    names.Add(screen.GetType().Name + " (" + screen.State.ToString().ToLowerInvariant() + ")");
                return names.Count > 0 ? string.Join(", ", names) : "nothing";
            }
        }

        // What the game asks when its window is closed or its menu's way out is taken. Nothing in the test does either, so it is somebody at the PC who wants it gone. (To click the question away, as any other box, would
        // leave them with a game that cannot be closed.)
        private static bool Leaving(string says)
        {
            foreach (MyStringId one in new[] { MyCommonTexts.MessageBoxTextDoYouWantToSaveYourProgress, MyCommonTexts.MessageBoxTextSaveChangesBeforeExit, MyCommonTexts.MessageBoxTextAreYouSureYouWantToExit, MyCommonTexts.MessageBoxTextCampaignBeforeExit, MyCommonTexts.MessageBoxTextAnyWorldBeforeExit })
                if (says.Length > 0 && says == MyTexts.Get(one).ToString())
                    return true;
            return false;
        }

        public override string Box()
        {
            foreach (MyGuiScreenBase screen in MyScreenManager.Screens)
                if (screen is MyGuiScreenMessageBox box && (box.State == MyGuiScreenState.OPENED || box.State == MyGuiScreenState.OPENING))
                {
                    string says = box.MessageText?.ToString() ?? "";
                    box.CloseScreen();
                    if (Leaving(says))
                        throw new TestLeft("somebody at the PC has closed the game, and the test made way for them");
                    return says.Length > 0 ? says : "(a message box with no text)";
                }

            return null;
        }

        public override void Load(string world)
        {
            _left = MySession.Static;
            _stoodSince = -1.0;
            _held = null;
            // (The game's own switch for a tool that tests it. All it does: no fading in from black for five seconds after a world is loaded, and no note on the screen about each picture.)
            MyFakes.TESTING_TOOL_PLUGIN = true;
            MySandboxGame.Static.Invoke(() => MySessionLoader.LoadSingleplayerSession(world), "WeatherSurfaces.GameTest");
        }

        public override string WorldStands()
        {
            string waits = null;
            MySession session = MySession.Static;
            if (session == null || ReferenceEquals(session, _left))
                waits = "the world to be loaded";
            else if (!session.Ready)
                waits = "the world to be ready";
            else if (MyScreenManager.GetFirstScreenOfType<MyGuiScreenLoading>() != null)
                waits = "the loading screen to go";
            else if (MyGuiScreenGamePlay.Static == null || MyGuiScreenGamePlay.Static.State != MyGuiScreenState.OPENED)
                waits = "the game's own screen";
            else if (!MySandboxGame.IsGameReady)
                waits = "the ground to be drawn";
            else if (MySector.MainCamera == null)
                waits = "the camera";

            _stoodSince = waits != null ? -1.0 : _stoodSince < 0.0 ? Now : _stoodSince;
            if (waits != null || Now - _stoodSince < 2.0)
                return waits ?? "the world to stand for two seconds";
            _left = null;
            return null;
        }

        public override void MakeSafe()
        {
            MySession session = MySession.Static;
            if (session == null)
                return;
            session.Settings.AutoSaveInMinutes = 0u;
            session.Settings.GameMode = VRage.Library.Utils.MyGameModeEnum.Creative;
            // (The game asks the second of the two before it hurts a character; the first is what the admin screen shows.)
            const AdminSettingsEnum Safe = AdminSettingsEnum.Invulnerable | AdminSettingsEnum.Untargetable;
            session.AdminSettings |= Safe;
            session.RemoteAdminSettings.TryGetValue(Sync.MyId, out AdminSettingsEnum had);
            session.RemoteAdminSettings[Sync.MyId] = had | Safe;
            Wake(session);
            if (MySandboxGame.IsPaused)
                MySandboxGame.IsPaused = false;
            Perf.Enabled = true;        // (the plugin's own timers, which are off in an ordinary game)
        }

        // Gives the player a body, if there is none. (A world nobody has begun in has none: the game then shows its screen for choosing where to begin, and pauses behind it.)
        private static void Wake(MySession session)
        {
            MyPlayer player = session.LocalHumanPlayer;
            if (player == null || session.LocalCharacter != null && !session.LocalCharacter.IsDead)
                return;
            MyPlanet home = null;
            List<MyPlanet> all = MyPlanets.GetPlanets();
            if (all != null)
                foreach (MyPlanet planet in all)
                    if (planet.HasAtmosphere && (home == null || Homely(planet) > Homely(home)))
                        home = planet;
            if (home == null)
                throw new TestFailure("there is no planet with air in this world to put the player on");
            Vector3D centre = home.PositionComp.GetPosition(), sun = MySector.DirectionToSunNormalized, across = Vector3D.CalculatePerpendicularVector(sun), way = Vector3D.Normalize(sun + across * 0.6), over = centre + way * (home.MaximumRadius + 10.0);
            Vector3D ground = home.GetClosestSurfacePointGlobal(ref over);
            player.SpawnAt(MatrixD.CreateWorld(ground + way * 0.5, Vector3D.CalculatePerpendicularVector(way), way), Vector3.Zero, null, null);
            session.Players.RespawnComponent?.CloseRespawnScreen();
            Plugin.Log("Game test: nobody stood in this world; the player was put on " + home.StorageName + ".");
        }

        // (The planet most like home: the one made after the earth, else the biggest.)
        private static double Homely(MyPlanet planet) => planet.AverageRadius + (planet.StorageName.StartsWith("EarthLike", StringComparison.OrdinalIgnoreCase) ? 1e9 : 0.0);

        public override void Save()
        {
            string at = MySession.Static.CurrentPath ?? "";
            if (DataFolder.Given == null || !Path.GetFullPath(at).StartsWith(DataFolder.Given, StringComparison.OrdinalIgnoreCase))
                throw new TestFailure("the world in hand is not the test's own copy, and is not saved: " + at);
            _saving = 1;
            _savedFrom = DateTime.UtcNow.AddSeconds(-2.0);
            MySandboxGame.Static.Invoke(() =>
            {
                MyAsyncSaving.Start();
                _saving = 2;
            }, "WeatherSurfaces.GameTest");
        }

        public override string Saved()
        {
            if (_saving < 2 || MyAsyncSaving.InProgress)
                return "the world to be saved";
            string file = Path.Combine(MySession.Static.CurrentPath, "Sandbox.sbc");
            if (!System.IO.File.Exists(file) || System.IO.File.GetLastWriteTimeUtc(file) < _savedFrom)
                throw new TestFailure("the world was not written: " + file);
            return null;
        }

        public override void HotReload() => Plugin.RequestHotReload();
        public override int Generation => Plugin.LoadGeneration;
        public override void Exit() => MySandboxGame.ExitThreadSafe();

        // ---- the plugin ---------------------------------------------------------------------------------------------

        public override string Settings() => WeatherSurfaces.Settings.Snapshot();

        public override string Settings(string all, List<string> more)
        {
            var unknown = new List<string>();
            foreach (string line in more)
                if (!WeatherSurfaces.Settings.Knows(line.Substring(0, line.IndexOf('='))))
                    unknown.Add(line.Substring(0, line.IndexOf('=')));
            WeatherSurfaces.Settings.Restore(all + "\n" + string.Join("\n", more));
            _told = Planets.Now.Number;
            return string.Join(", ", unknown);
        }

        public override string WeatherStands()
        {
            // (What is set is taken up at the next update: until then the weather answers for what it was.)
            if (Planets.Now.Number >= _told && Planets.Now.Number < _told + 4)
                return "the settings to be taken up";
            if (ShaderInstaller.Checking)
                return "the game's shaders to be built";
            return Planets.Now.Sky == null ? null : WeatherMap.StillToCome;
        }

        public override string Stopped() => Faults.Any ? Faults.Status().Trim() : null;

        public override float[] Sky()
        {
            const int Places = 600;
            var sky = new float[Places * 3];
            using (ConditionsView view = Conditions.Take())
                for (int n = 0; n < Places; n++)
                {
                    // (Places spread evenly over the planet, each turned on from the last by the golden angle.)
                    double up = 1.0 - (2 * n + 1) / (double)Places, out_ = Math.Sqrt(1.0 - up * up), turn = n * 2.399963229728653;
                    Condition c = view.At(new Vector3((float)(out_ * Math.Cos(turn)), (float)up, (float)(out_ * Math.Sin(turn))));
                    sky[n * 3] = c.Low;
                    sky[n * 3 + 1] = c.High;
                    sky[n * 3 + 2] = c.Steady;
                }

            return sky;
        }

        public override void Count(bool on)
        {
            if (on)
                TestTally.Start();
            else if (TestTally.On)
                _counted = TestTally.Stop();
        }

        public override TestCounts Counted() => _counted;

        public override void Memory(out double whole, out double managed)
        {
            using (Process me = Process.GetCurrentProcess())
                whole = me.PrivateMemorySize64 / 1048576.0;
            managed = GC.GetTotalMemory(false) / 1048576.0;
        }

        public override void Picture(string file)
        {
            MyRenderProxy.TakeScreenshot(Vector2.One, file, false, true, false);
        }

        public override string PictureThere(string file)
        {
            const string Waits = "the picture to be written";
            if (!System.IO.File.Exists(file))
                return Waits;
            try
            {
                // (Nobody else has it open any more: it is whole.)
                using (var picture = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                    return picture.Length > 1000 ? null : Waits;
            }
            catch (IOException)
            {
                return Waits;
            }
        }

        // ---- where the camera is ------------------------------------------------------------------------------------

        // A place for the camera.
        private sealed class Spot
        {
            public Vector3D At, Look, Up;
            public Vector3D? Sun;               // where the sun is to stand for it
            public TourView Tour;               // a place found in the weather: its height is still to be laid over the real ground
            public float Over;                  // how high over the model's own ground that was meant to be
        }

        private static readonly string[] AtHome = { "start", "me", "grid", "slope" };

        private Spot _held;                 // where the camera was last put, and is to stay
        private TestScene _scene;
        private int _stage;
        private bool _sent;
        private double _since;
        private Task<Spot> _search;

        public override void Choose(TestScene scene)
        {
            _scene = scene;
            _stage = 0;
            _sent = false;
            _since = Now;
            _search = null;
        }

        public override string Arrives()
        {
            bool stays = _scene.Place == "same" || _scene.Place == "at" && _scene.Planet.Length == 0;
            if (_stage == 0)
            {
                // First the planet: the weather of one planet is made at a time, the one the camera is at.
                MyPlanet planet = stays ? null : Wanted();
                if (planet != null)
                {
                    PlanetFrame frame = Planets.Now;
                    if (!planet.HasAtmosphere)
                        throw new TestSkipped("the planet " + planet.StorageName + " has no air, and no weather");
                    if (frame.Sky == null || frame.Sky.Key != planet.EntityId)
                    {
                        if (!_sent)
                        {
                            Vector3D sun = MySector.DirectionToSunNormalized, across = Vector3D.CalculatePerpendicularVector(sun), from = Vector3D.Normalize(sun + across);
                            Put(new Spot { At = planet.PositionComp.GetPosition() + from * planet.MaximumRadius * 1.1, Look = -from, Up = across });
                            _sent = true;
                        }

                        return "the planet " + planet.StorageName;
                    }
                }

                _stage = 1;
            }

            if (_stage == 1)
            {
                string waits = stays ? null : WeatherStands();
                if (waits != null)
                    return waits;
                _stage = 2;
            }

            if (_stage == 2)
            {
                if (_scene.Place != "same")
                {
                    if (_search == null)
                        _search = Search(_scene);
                    if (!_search.IsCompleted)
                        return "the place to be found";
                    if (_search.Exception != null)
                        throw _search.Exception.InnerException ?? _search.Exception;
                    Spot spot = _search.Result;
                    OverGround(spot);
                    Put(spot);
                    Time(spot);
                }
                else
                {
                    Time(Here_());
                }

                _stage = 3;
            }

            return null;
        }

        private static MyEntity Me
        {
            get
            {
                MySession session = MySession.Static;
                return (MyEntity)session.LocalCharacter ?? session.ControlledEntity?.Entity as MyEntity ?? throw new TestSkipped("nobody is in this world whose place could be asked");
            }
        }

        // The planet the scene is on: the one it names, or the one the player stands on.
        private MyPlanet Wanted()
        {
            List<MyPlanet> all = MyPlanets.GetPlanets();
            if (all == null || all.Count == 0)
                throw new TestSkipped("there is no planet in this world");
            Vector3D me = Me.PositionComp.GetPosition();
            MyPlanet best = null;
            double least = double.MaxValue;
            long home = 0;
            foreach (MyPlanet planet in all)
            {
                double off = Vector3D.Distance(planet.PositionComp.GetPosition(), me) - planet.AverageRadius;
                if (off < least)
                {
                    least = off;
                    best = planet;
                    home = planet.EntityId;
                }
            }

            if (_scene.Planet.Length == 0)
                return best;
            least = double.MaxValue;
            best = null;
            foreach (MyPlanet planet in all)
            {
                bool it = _scene.Planet == "other" ? planet.EntityId != home && planet.HasAtmosphere : planet.StorageName.IndexOf(_scene.Planet, StringComparison.OrdinalIgnoreCase) >= 0;
                double off = Vector3D.Distance(planet.PositionComp.GetPosition(), me) - planet.AverageRadius;
                if (it && off < least)
                {
                    least = off;
                    best = planet;
                }
            }

            return best ?? throw new TestSkipped("there is no planet \"" + _scene.Planet + "\" in this world");
        }

        public override void Hold()
        {
            MySession session = MySession.Static;
            if (session == null || _held == null)
                return;
            // (The screen for choosing where to begin, if it comes only now: it moves the camera about for its pictures of the places.)
            if (session.LocalCharacter != null && session.Players.RespawnComponent?.IsInRespawnScreen() == true)
                session.Players.RespawnComponent.CloseRespawnScreen();
            if (session.CameraController != MySpectatorCameraController.Static || Vector3D.DistanceSquared(MySpectatorCameraController.Static.Position, _held.At) > 1e-4)
                Put(_held);
            if (MySandboxGame.IsPaused)
                MySandboxGame.IsPaused = false;
        }

        private void Put(Spot spot)
        {
            _held = spot;
            MySpectatorCameraController camera = MySpectatorCameraController.Static;
            // (Fixed: what the mouse and the keys do does not move it.)
            MySession.Static.SetCameraController(MyCameraControllerEnum.SpectatorFixed, null, spot.At);
            camera.Velocity = Vector3D.Zero;
            camera.SetTarget(spot.At + spot.Look, spot.Up);
        }

        public override string Place
        {
            get
            {
                MatrixD at = Matrix_();
                string V(Vector3D v) => v.X.ToString("R", CultureInfo.InvariantCulture) + "," + v.Y.ToString("R", CultureInfo.InvariantCulture) + "," + v.Z.ToString("R", CultureInfo.InvariantCulture);
                return V(at.Translation) + ";" + V(at.Forward) + ";" + V(at.Up);
            }
            set
            {
                string[] parts = value.Split(';');
                Vector3D V(string text)
                {
                    string[] n = text.Split(',');
                    return new Vector3D(double.Parse(n[0], CultureInfo.InvariantCulture), double.Parse(n[1], CultureInfo.InvariantCulture), double.Parse(n[2], CultureInfo.InvariantCulture));
                }

                Put(new Spot { At = V(parts[0]), Look = V(parts[1]), Up = V(parts[2]) });
            }
        }

        private static MatrixD Matrix_()
        {
            MySpectatorCameraController camera = MySpectatorCameraController.Static;
            return MySession.Static.CameraController == camera ? MatrixD.CreateWorld(camera.Position, camera.Orientation.Forward, camera.Orientation.Up) : MySector.MainCamera.WorldMatrix;
        }

        private static Spot Here_()
        {
            MatrixD at = Matrix_();
            return new Spot { At = at.Translation, Look = at.Forward, Up = at.Up };
        }

        public override void Fly(double metres)
        {
            Spot spot = Here_();
            PlanetFacts planet = Planets.Now.Sky;
            if (planet == null)
            {
                spot.At += spot.Look * metres;
            }
            else
            {
                // (Round the planet, not straight on: at the same height, and with the look turned as the ground turns under it.)
                Vector3D from = spot.At - planet.Centre, up = Vector3D.Normalize(from), on = Vector3D.Normalize(spot.Look - up * Vector3D.Dot(spot.Look, up)), to = Vector3D.Normalize(from + on * metres), turn = Vector3D.Cross(up, to);
                spot.At = planet.Centre + to * from.Length();
                spot.Look = Vector3D.Normalize(spot.Look + Vector3D.Cross(turn, spot.Look));
                spot.Up = Vector3D.Normalize(spot.Up + Vector3D.Cross(turn, spot.Up));
            }

            Put(spot);
        }

        // How far the real ground is from the planet's middle at a place.
        private static double Surface(PlanetFacts planet, Vector3D way)
        {
            Vector3D over = planet.Centre + way * (planet.MaxRadius + 10.0);
            return Vector3D.Distance(planet.Planet.GetClosestSurfacePointGlobal(ref over), planet.Centre);
        }

        // A place found in the weather comes with a height over the model's ground, whose cells are 700 m wide. The real ground has its hills in between.
        private void OverGround(Spot spot)
        {
            PlanetFacts planet = Planets.Now.Sky;
            if (planet == null)
                return;
            Vector3D way = Vector3D.Normalize(spot.At - planet.Centre);
            double real = Surface(planet, way), height = Vector3D.Distance(spot.At, planet.Centre);
            if (!double.IsNaN(_scene.Over))
                height = real + _scene.Over * (_scene.OverRadii ? planet.Radius : 1.0);
            else if (spot.Tour != null && spot.Over < 1500f)
                height = real + Math.Max(spot.Over, 2f);
            else if (spot.Tour != null)
                height = Math.Max(height, real + 150.0);
            else
                height = Math.Max(height, real + 1.5);

            // And nothing of the ground in front of the camera's nose.
            if (spot.Tour != null || !double.IsNaN(_scene.Over))
                for (double off = 25.0; off < 700.0; off *= 1.4)
                {
                    Vector3D ahead = planet.Centre + way * height + spot.Look * off;
                    double ground = Surface(planet, Vector3D.Normalize(ahead - planet.Centre)), there = Vector3D.Distance(ahead, planet.Centre);
                    if (there < ground + 3.0)
                        height += ground + 3.0 - there;
                }

            spot.At = planet.Centre + way * height;
        }

        // ---- the time of day ----------------------------------------------------------------------------------------

        private void Time(Spot spot)
        {
            SunPath path = SunPath.Now;
            PlanetFacts planet = Planets.Now.Sky;
            if (_scene.Time == "asis" || _scene.Time.Length == 0 && spot.Sun == null || !path.Moves)
                return;
            Vector3D way = Vector3D.Normalize(spot.At - (planet != null ? planet.Centre : Vector3D.Zero));
            double hour = 0.0;
            bool byHour = _scene.Time.Length > 0 && double.TryParse(_scene.Time, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out hour);
            MySession session = MySession.Static;
            double now = session.ElapsedGameTime.TotalSeconds, best = 0.0, most = double.MinValue;
            const int Steps = 2880;
            for (int n = 0; n <= Steps; n++)
            {
                // (The nearest time to now that will do, so that the world's clock is moved as little as can be.)
                double off = (n / (double)Steps - 0.5) * path.DaySeconds;
                Vector3D sun = path.At(now + off);
                double worth = (byHour ? -Math.Abs(Math.IEEERemainder(Hour(way, sun) - hour, 24.0)) : Vector3D.Dot(sun, spot.Sun.Value)) - 1e-7 * Math.Abs(off) / path.DaySeconds;
                if (worth > most)
                {
                    most = worth;
                    best = off;
                }
            }

            // (Already as good as there: the clock is let be.)
            if (Math.Abs(best) < path.DaySeconds / 720.0)
                return;
            double to = now + best;
            session.ElapsedGameTime = TimeSpan.FromSeconds(to > 1.0 ? to : to + path.DaySeconds);
        }

        // The hour by the sun at a place: 12 when it stands highest. (The same as the tour has it.)
        internal static double Hour(Vector3D way, Vector3D sun)
        {
            double out_ = Math.Sqrt(Math.Max(1.0 - way.Y * way.Y, 1e-9));
            var level = new Vector3D(way.X, 0.0, way.Z) / out_;
            return 12.0 - Math.Atan2(Vector3D.Dot(sun, (Vector3D)Conditions.East((Vector3)way)), Vector3D.Dot(sun, level)) * 12.0 / Math.PI;
        }

        // ---- finding the place --------------------------------------------------------------------------------------

        private Task<Spot> Search(TestScene scene)
        {
            if (Array.IndexOf(AtHome, scene.Place) >= 0)
                return Task.FromResult(Home(scene.Place));
            if (scene.Place == "at")
            {
                var at = new Vector3D(scene.At[0], scene.At[1], scene.At[2]);
                PlanetFacts by = Planets.Now.Sky;
                Vector3D up = by != null ? Vector3D.Normalize(at - by.Centre) : Vector3D.Up, look = scene.Look != null ? new Vector3D(scene.Look[0], scene.Look[1], scene.Look[2]) : Vector3D.CalculatePerpendicularVector(up);
                return Task.FromResult(new Spot { At = at, Look = Vector3D.Normalize(look), Up = up });
            }

            // In the weather: a second's work or so over the whole planet, which is not for the game's thread.
            PlanetFacts planet = Planets.Now.Sky;
            if (planet == null)
                throw new TestSkipped("there is no weather here to find a place in");
            var sun = (Vector3)MySector.DirectionToSunNormalized;
            string wanted = scene.Place;
            return Task.Run(() =>
            {
                foreach (string name in wanted.Split('|'))
                {
                    TourView one = Tour.Place(name, sun, out float low, out float over);
                    if (one == null)
                        continue;
                    Vector3D way = Vector3D.Normalize((Vector3D)one.Foot), up = one.Up == Vector3.Zero ? way : (Vector3D)one.Up;
                    return new Spot { Tour = one, Over = over, At = planet.Centre + way * (low + (double)one.Height), Look = Vector3D.Normalize((Vector3D)one.Forward), Up = up, Sun = (Vector3D)one.Sun };
                }

                throw new TestSkipped("there is no place \"" + wanted + "\" in the weather of this moment");
            });
        }

        // The places about the player in the saved world.
        private static Spot Home(string place)
        {
            MyEntity me = Me;
            PlanetFacts planet = Planets.Now.Sky;
            Vector3D at = me.PositionComp.GetPosition(), up = planet != null ? Vector3D.Normalize(at - planet.Centre) : me.WorldMatrix.Up, sun = MySector.DirectionToSunNormalized;
            Vector3D Flat(Vector3D v)
            {
                Vector3D flat = v - up * Vector3D.Dot(v, up);
                return flat.LengthSquared() > 1e-6 ? Vector3D.Normalize(flat) : Vector3D.CalculatePerpendicularVector(up);
            }

            Vector3D ahead = Flat(me.WorldMatrix.Forward), lit = Vector3D.Dot(sun, up) > 0.05 ? Flat(sun) : ahead;
            switch (place)
            {
                case "start":
                    return new Spot { At = at + up * 2.4 + ahead * 1.2, Look = ahead, Up = up };
                case "me":
                    return new Spot { At = at + up * 1.9 + ahead * 3.0, Look = Vector3D.Normalize(up * -0.7 - ahead * 3.0), Up = up };
                case "grid":
                    MyCubeGrid near = null;
                    double least = 4000.0;
                    foreach (MyEntity entity in MyEntities.GetEntities())
                        if (entity is MyCubeGrid grid && grid.Projector == null && !grid.IsPreview && !grid.MarkedForClose && grid.BlocksCount >= 8 && Vector3D.Distance(grid.PositionComp.WorldVolume.Center, at) < least)
                        {
                            least = Vector3D.Distance(grid.PositionComp.WorldVolume.Center, at);
                            near = grid;
                        }

                    if (near == null)
                        throw new TestSkipped("there are no blocks within four kilometres of the player");
                    double wide = MathHelper.Clamp(near.PositionComp.WorldVolume.Radius, 4.0, 60.0);
                    Vector3D middle = near.PositionComp.WorldVolume.Center, from = middle + lit * wide * 1.5 + up * wide * 0.8;
                    return new Spot { At = from, Look = Vector3D.Normalize(middle - from), Up = up };
                default:
                    return Slope(planet, at, up);
            }
        }

        // The nearest ground that is steep, seen from below it.
        private static Spot Slope(PlanetFacts planet, Vector3D at, Vector3D up)
        {
            if (planet == null)
                throw new TestSkipped("there is no planet here that could have a slope");
            Vector3D one = Vector3D.CalculatePerpendicularVector(up), two = Vector3D.Cross(up, one), best = Vector3D.Zero, down = Vector3D.Zero;
            double least = 25.0;
            Vector3D Ground(Vector3D place)
            {
                Vector3D way = Vector3D.Normalize(place - planet.Centre);
                return planet.Centre + way * Surface(planet, way);
            }

            foreach (double off in new[] { 40.0, 80.0, 150.0, 300.0, 600.0, 1000.0, 1600.0, 2500.0, 4000.0 })
                for (int k = 0; k < 32; k++)
                {
                    Vector3D there = Ground(at + (one * Math.Cos(k * Math.PI / 16.0) + two * Math.Sin(k * Math.PI / 16.0)) * off);
                    Vector3D stands = Vector3D.Normalize(Vector3D.Cross(Ground(there + one * 8.0) - there, Ground(there + two * 8.0) - there));
                    stands *= Math.Sign(Vector3D.Dot(stands, up));
                    double steep = Math.Acos(MathHelper.Clamp(Vector3D.Dot(stands, up), -1.0, 1.0)) * 180.0 / Math.PI, costs = Math.Abs(steep - 40.0) + off / 400.0;
                    if (costs < least)
                    {
                        least = costs;
                        best = there;
                        down = Vector3D.Normalize(stands - up * Vector3D.Dot(stands, up));
                    }
                }

            if (best == Vector3D.Zero)
                throw new TestSkipped("there is no steep ground within four kilometres of the player");
            Vector3D from = best + down * 12.0 + up * 2.0, under = Ground(from);
            if (Vector3D.Dot(from - under, up) < 2.0)
                from = under + up * 2.0;
            return new Spot { At = from, Look = Vector3D.Normalize(best + up * 1.0 - from), Up = up };
        }

        // ---- something for the rain to fall on ----------------------------------------------------------------------

        // Blocks of the game itself, each one cell big. What stands on the floor is in rows from the back (away from the camera) to the front.
        private const string Plain = "MyObjectBuilder_CubeBlock/LargeBlockArmorBlock", Heavy = "MyObjectBuilder_CubeBlock/LargeHeavyBlockArmorBlock", Sloped = "MyObjectBuilder_CubeBlock/LargeBlockArmorSlope", Corner = "MyObjectBuilder_CubeBlock/LargeBlockArmorCorner",
            Crate = "MyObjectBuilder_CargoContainer/LargeBlockSmallContainer", Seat = "MyObjectBuilder_Cockpit/LargeBlockCockpitSeat", Glass = "MyObjectBuilder_CubeBlock/LargeWindowSquare", Walk = "MyObjectBuilder_CubeBlock/LargeSteelCatwalk";

        public override void Stand()
        {
            PlanetFacts planet = Planets.Now.Sky;
            MySession session = MySession.Static;
            if (planet == null || session.LocalCharacter == null)
                throw new TestSkipped("there is no ground here to stand on, or nobody to stand on it");
            Spot eye = Here_();
            Vector3D up = Vector3D.Normalize(eye.At - planet.Centre);
            Vector3D Flat(Vector3D v, Vector3D by)
            {
                Vector3D flat = v - by * Vector3D.Dot(v, by);
                return flat.LengthSquared() > 1e-6 ? Vector3D.Normalize(flat) : Vector3D.CalculatePerpendicularVector(by);
            }

            Vector3D Ground(Vector3D place)
            {
                Vector3D way = Vector3D.Normalize(place - planet.Centre);
                return planet.Centre + way * Surface(planet, way);
            }

            // The levelest place before the camera.
            Vector3D ahead = Flat(eye.Look, up), side = Vector3D.Cross(ahead, up), best = Vector3D.Zero;
            double least = double.MaxValue, highest = 0.0;
            foreach (double off in new[] { 16.0, 24.0, 34.0, 48.0, 70.0, 100.0 })
                for (int k = -3; k <= 3; k++)
                {
                    Vector3D there = Ground(eye.At + (ahead * Math.Cos(k * 0.25) + side * Math.Sin(k * 0.25)) * off);
                    double middle = Vector3D.Distance(there, planet.Centre), low = middle, high = middle;
                    for (int c = 0; c < 8; c++)
                    {
                        double ground = Vector3D.Distance(Ground(there + (ahead * Math.Cos(c * Math.PI / 4.0) + side * Math.Sin(c * Math.PI / 4.0)) * 8.0), planet.Centre);
                        low = Math.Min(low, ground);
                        high = Math.Max(high, ground);
                    }

                    if (high - low + off * 0.02 >= least)
                        continue;
                    least = high - low + off * 0.02;
                    best = there;
                    highest = high;
                }

            Vector3D stands = Vector3D.Normalize(best - planet.Centre), away = Flat(best - eye.At, stands);
            const double Cell = 2.5;
            var grid = MyObjectBuilderSerializerKeen.CreateNewObject<MyObjectBuilder_CubeGrid>();
            // (The floor's upper side is a hand over the highest ground under it.)
            grid.PositionAndOrientation = new MyPositionAndOrientation(planet.Centre + stands * (highest + 0.1 - Cell / 2.0), (Vector3)away, (Vector3)stands);
            grid.GridSizeEnum = MyCubeSize.Large;
            grid.IsStatic = true;
            grid.CreatePhysics = true;
            grid.PersistentFlags |= MyPersistentEntityFlags2.Enabled | MyPersistentEntityFlags2.InScene;
            grid.EntityId = MyEntityIdentifier.AllocateId();
            grid.DisplayName = "Weather Surfaces test";
            long owner = session.LocalHumanPlayer?.Identity?.IdentityId ?? 0L;
            string missing = "";
            void Block(string what, int x, int y, int z, Color paint)
            {
                if (!MyDefinitionId.TryParse(what, out MyDefinitionId id) || MyDefinitionManager.Static.GetCubeBlockDefinition(id) == null || !(MyObjectBuilderSerializerKeen.CreateNewObject(id) is MyObjectBuilder_CubeBlock block))
                {
                    missing += " " + what;
                    return;
                }

                block.EntityId = MyEntityIdentifier.AllocateId();
                block.Min = new Vector3I(x, y, z);
                block.ColorMaskHSV = paint.ColorToHSVDX11();
                block.BuiltBy = owner;
                block.Owner = owner;
                grid.CubeBlocks.Add(block);
            }

            Color[] paints = { Color.White, new Color(140, 140, 140), new Color(150, 30, 25), new Color(35, 60, 130), new Color(200, 165, 40), new Color(25, 25, 25), new Color(60, 100, 50) };
            for (int x = -3; x <= 3; x++)
                for (int z = -2; z <= 1; z++)
                    Block(Plain, x, 0, z, paints[x + 3]);
            string[] back = { Plain, Sloped, Heavy, Glass }, middle_ = { Corner, Crate, Walk, Seat };
            for (int n = 0; n < 4; n++)
            {
                Block(back[n], n - 3, 1, -2, paints[n]);
                Block(middle_[n], n - 3, 1, 0, paints[(n + 2) % 7]);
            }

            // A roof on three legs over the rest: under it no rain falls.
            foreach (Vector3I leg in new[] { new Vector3I(1, 1, -2), new Vector3I(3, 1, -2), new Vector3I(3, 1, 0) })
                Block(Plain, leg.X, leg.Y, leg.Z, paints[1]);
            for (int x = 1; x <= 3; x++)
                for (int z = -2; z <= 0; z++)
                    Block(Plain, x, 2, z, paints[1]);
            if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null)
                throw new TestFailure("the blocks could not be put up");
            if (missing.Length > 0)
                Plugin.Log("Game test: this game has not these blocks:" + missing + ".");

            // The player before them, looking at the camera.
            MyEntity me = session.LocalCharacter;
            Vector3D feet = Ground(best - away * (Cell * 2.0 + 2.5));
            MatrixD standing = MatrixD.CreateWorld(feet + Vector3D.Normalize(feet - planet.Centre) * 0.3, Flat(eye.At - feet, Vector3D.Normalize(feet - planet.Centre)), Vector3D.Normalize(feet - planet.Centre));
            me.PositionComp.SetWorldMatrix(ref standing);
            if (me.Physics != null)
                me.Physics.LinearVelocity = Vector3.Zero;
            // (In a creative world the suit's jetpack is on from the start, and whoever wears it hangs in the air where he was put.)
            session.LocalCharacter.JetpackComp?.TurnOnJetpack(false);
        }

        public override string Status() => WsMenu.StatusNow();

        public override string Screen()
        {
            Vector2I size = MySandboxGame.ScreenSize;
            MyRenderDeviceSettings now = MyVideoSettingsManager.CurrentDeviceSettings;
            MyAdapterInfo[] cards = MyVideoSettingsManager.Adapters;
            string card = cards != null && now.AdapterOrdinal >= 0 && now.AdapterOrdinal < cards.Length ? cards[now.AdapterOrdinal].Name : "an unknown card";
            return "The window: " + size.X + " x " + size.Y + (size.X == now.BackBufferWidth && size.Y == now.BackBufferHeight ? "" : " (its settings say " + now.BackBufferWidth + " x " + now.BackBufferHeight + ")") + ", "
                + now.WindowMode + ", vertical sync " + (now.VSync > 0 ? "on" : "off") + ", on " + card + ".";
        }

        public override string Here()
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            PlanetFacts planet = Planets.Now.Sky;
            Vector3D at = MySector.MainCamera.Position;
            if (planet == null)
                return "in space";
            Vector3D up = Vector3D.Normalize(at - planet.Centre);
            double over = Vector3D.Distance(at, planet.Centre) - Surface(planet, up), sun = Math.Asin(MathHelper.Clamp(Vector3D.Dot(up, (Vector3D)MySector.DirectionToSunNormalized), -1.0, 1.0)) * 180.0 / Math.PI;
            return planet.Name + ", " + over.ToString("0", c) + " m up, " + Hour(up, MySector.DirectionToSunNormalized).ToString("0.0", c) + " h (sun " + sun.ToString("0", c) + " deg): " + WeatherWords.Here(150).Replace("\n", " ");
        }
    }

    internal sealed partial class WsMenu
    {
        /// <summary>For the test in the game: the text of the status page, without the menu.</summary>
        internal static string StatusNow() => StatusText();
    }

    internal static partial class Settings
    {
        /// <summary>Whether there is a setting of this name. (For the test in the game, whose scenes name settings.)</summary>
        internal static bool Knows(string key) => key != null && ByKey.ContainsKey(key);
    }

    internal sealed unsafe partial class WeatherMap
    {
        /// <summary>For the test in the game: what the weather of the planet in hand still waits for before it is to be seen. Null: it is there.</summary>
        internal static string StillToCome
        {
            get
            {
                WeatherMap now = _now;
                if (!WeatherState.SkyModel)
                    return null;
                if (now._new != NewWeather.On)
                    return "the weather to change over";
                if (!now._started)
                    return "the ground of the planet to be read";
                if (now._new ? now._air == null || now._runInNew > 0 : now._runIn > 0)
                    return "the planet's first weather";
                return Conditions.Stands(now._key, now._seed, Stopwatch.GetTimestamp(), out _, out _) ? null : "the weather to be given out";
            }
        }
    }

    internal static unsafe partial class Tour
    {
        /// <summary>
        /// For the test in the game: one of the tour's places in the weather of this moment, or one of two more (deck: over a closed sheet
        /// of cloud; wettest: where it rains the most). `low`: the radius of the low ground its height counts from; `over`: how high that is over the model's
        /// ground there. Null: this weather has none. Any thread.
        /// </summary>
        internal static TourView Place(string name, Vector3 sun, out float low, out float over)
        {
            TourView one = null;
            AirModel air = WeatherMap.TourAir;
            using (ConditionsView view = Conditions.Take())
            {
                low = view.LowGround;
                over = 0f;
                if (!view.Weather)
                    return null;
                if (name == "deck" || name == "wettest")
                {
                    one = Most(view, name, sun);
                }
                else if (air != null)
                {
                    var found = new List<TourView>();
                    new Finder(view, air, WeatherMap.TourSun).All(found);
                    one = found.Find(v => v.Name == name);
                }
            }

            if (one != null)
                over = one.Height - (air != null ? Math.Max(Globe.At(air.Land.Height, Globe.W, Globe.H, one.Foot), 0f) : 0f);
            return one;
        }

        private static TourView Most(ConditionsView view, string name, Vector3 sun)
        {
            bool deck = name == "deck";
            Vector3 best = Vector3.Zero, look = Vector3.Zero;
            float most = deck ? 0.55f : 0.03f, low = view.LowGround;
            for (int n = 0; n < Globe.CN; n++)
            {
                Vector3 way = Globe.CWay(n % Globe.CW, n / Globe.CW);
                float up = Vector3.Dot(way, sun);
                if (up < 0.3f)
                    continue;
                Condition c = view.At(way);
                if (deck ? c.Low < 0.9f || c.High > 0.5f : c.Steady < most)
                    continue;
                if (!deck)
                {
                    most = c.Steady;
                    best = way;
                    look = Conditions.North(way);
                    continue;
                }

                // (A deck goes on in front of the camera: the way there is the most of it.)
                for (int k = 0; k < 12; k++)
                {
                    Vector3 along = Conditions.North(way) * (float)Math.Cos(k * MathHelper.TwoPi / 12f) + Conditions.East(way) * (float)Math.Sin(k * MathHelper.TwoPi / 12f);
                    float closed = 1f;
                    for (int s = 1; s <= 4; s++)
                        closed = Math.Min(closed, view.At(Vector3.Normalize(way + along * (s * 5000f / low))).Low);
                    float worth = closed * (0.7f + 0.3f * c.Layered) * (1f - 0.4f * c.High) - 0.1f * Math.Max(Vector3.Dot(along, sun), 0f);
                    if (worth > most)
                    {
                        most = worth;
                        best = way;
                        look = along;
                    }
                }
            }

            if (best == Vector3.Zero)
                return null;
            Condition at = view.At(best);
            float pitch = deck ? -0.12f : 0.12f;
            return new TourView
            {
                Name = name, Title = deck ? "Over a closed deck of cloud" : "Where it rains the most", Foot = best, Sun = sun,
                Height = deck ? WeatherKinds.SheetTop(ref at) + 350f : Math.Max(Globe.At(WeatherMap.TourAir?.Land.Height ?? new float[Globe.N], Globe.W, Globe.H, best), 0f) + 30f,
                Forward = Vector3.Normalize(look * (float)Math.Cos(pitch) + best * (float)Math.Sin(pitch))
            };
        }
    }
}
