using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>
    /// A made-up game for the test to run in, so that the test itself can be tried without the real one (tools\gametest-check.ps1). It
    /// has its own clock, which the check turns: a run of ten minutes takes a moment. What is to go wrong in it is said by name.
    /// </summary>
    internal sealed class MadeUpHands : TestHands
    {
        public double Clock;
        public double Speed;                                    // 0: the check turns the clock. Otherwise (the stand-in for the game) the computer does, and it goes so many times as fast
        public string Goes = "well";                            // well, box, left, noworld, error, othersky, noreload, nopicture, unsafe
        public string Folder;                                   // the data folder this game says it uses
        public readonly List<string> Did = new List<string>();
        public bool Ended, ReloadAsked;
        public int Load_ = 1;
        private double _busyUntil;
        private bool _boxed;
        private TestCounts _counts = new TestCounts();
        private string _place = "0,0,0;0,0,-1;0,1,0";
        private string _settings = "";

        public override double Now => Speed > 0.0 ? Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency * Speed : Clock;
        public override bool AtMenu => Now >= MenuAt;
        public double MenuAt;
        public override string DataPath => Folder;
        public override string Screens => "MyGuiScreenMadeUp (opened)";

        private string Busy(string what) => Now < _busyUntil ? what : null;
        private void Takes(double seconds) => _busyUntil = Now + seconds;

        public override string Box()
        {
            if (Goes != "box" && Goes != "left" || _boxed || Did.Count < (Goes == "left" ? 12 : 4))
                return null;
            _boxed = true;
            if (Goes == "left")
                throw new TestLeft("somebody at the PC has closed the game, and the test made way for them");
            return "The mods could not be fetched.";
        }

        public override void Load(string world)
        {
            Did.Add("load " + Path.GetFileName(world));
            Takes(Goes == "noworld" ? 1e9 : Speed > 0.0 ? 2.0 : 80.0);
        }

        public override string WorldStands() => Busy("the world to be loaded");
        public override string WeatherStands() => Busy("the weather");
        public override void MakeSafe() => Did.Add("safe");
        public override void Stand() => Did.Add("stand");

        public override void Hold()
        {
        }

        public override string Settings() => "cloudScale=8\nnewWeather=1\n";

        public override string Settings(string all, List<string> more)
        {
            _settings = all + string.Join("\n", more);
            Did.Add("settings " + string.Join(",", more));
            return more.Contains("noSuchSetting=1") ? "noSuchSetting" : "";
        }

        public override void Choose(TestScene scene)
        {
            Did.Add("go " + scene.Place);
            if (scene.Place == "fog")
                _busyUntil = -1.0;
            else
                Takes(2.0);
        }

        public override string Arrives()
        {
            if (_busyUntil < 0.0)
            {
                _busyUntil = 0.0;
                throw new TestSkipped("there is no place \"fog\" in the weather of this moment");
            }

            return Busy("the place");
        }

        public override void Fly(double metres)
        {
            Flown += metres;
        }

        public double Flown;        // metres

        public override void Picture(string file)
        {
            Did.Add("picture " + Path.GetFileName(file));
            Takes(0.5);
            if (Goes != "nopicture")
                using (var picture = new System.Drawing.Bitmap(64, 36))
                    picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }

        public override string PictureThere(string file) => File.Exists(file) ? Busy("the picture") : "the picture";

        public override void Count(bool on)
        {
            Did.Add(on ? "count" : "counted");
            if (!on)
                return;
            // (A hundred frames of 10 ms and, in every hundred, one of 40: the mean and the dearest 1 in 100 are known beforehand.)
            TestTally.Start();
            for (int n = 0; n < 400; n++)
            {
                TestTally.Frame(n % 80 == 7 ? 40.0 : 10.0, 9f);
                TestTally.Part("clouds", 3.0);
                TestTally.Part("rain, near", 1.0);
                TestTally.PartFrame();
                TestTally.Update(0.5);
            }

            _counts = TestTally.Stop();
        }

        public override TestCounts Counted() => _counts;
        public override string Status() => "A made-up plugin.\nAll is well with it.";
        public override string Screen() => "The window: 3840 x 2160, on a made-up card.";
        public override string Here() => "made-up planet, 25 m up, 10.5 h: clear";

        public override void Memory(out double whole, out double managed)
        {
            whole = 12000.0;
            managed = 3000.0;
        }

        public int Skies;

        public override float[] Sky()
        {
            Skies++;
            var sky = new float[300];
            for (int n = 0; n < sky.Length; n++)
                sky[n] = n % 7 / 7f + (Goes == "othersky" && Skies > 1 ? 0.2f : 0.001f * Skies);
            return sky;
        }

        public override void Save()
        {
            if (Goes == "unsafe")
                throw new TestFailure("the world in hand is not the test's own copy, and is not saved");
            Did.Add("save");
            Takes(5.0);
        }

        public override string Saved() => Busy("the world to be saved");

        public override void HotReload()
        {
            Did.Add("hot reload");
            ReloadAsked = Goes != "noreload";
        }

        public override int Generation => Load_;

        public override string Place
        {
            get { return _place; }
            set
            {
                _place = value;
                Did.Add("place");
            }
        }

        public override string Stopped() => Goes == "error" && Did.Contains("count") ? "Cloud drawing: STOPPED (made-up fault)" : null;

        public override void Exit()
        {
            Did.Add("exit");
            Ended = true;
        }

        public override void Log(string line)
        {
        }
    }

    /// <summary>For tools\gametest-check.ps1 and tools\game-test.ps1: the test's own tests, and the stand-in for the game.</summary>
    internal static class GameTestCheck
    {
        private static readonly StringBuilder Text = new StringBuilder();
        private static int _faults;

        private static void Must(bool holds, string what)
        {
            if (!holds)
                _faults++;
            Text.Append(holds ? "  ok     " : "  FAULT  ").AppendLine(what);
        }

        /// <summary>An order, as the script writes it. (The script's own is read by this same reader before the game is started: see Reads.)</summary>
        internal static string Order(DateTime made, string world, string into, string minutes, params string[] scenes)
        {
            var lines = new List<string> { TestOrder.First, "made " + made.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), "id 0123456789abcdef", "world " + world, "out " + into, "minutes " + minutes };
            foreach (string scene in scenes)
                lines.Add("scene " + scene);
            lines.Add("end " + (lines.Count + 1).ToString(CultureInfo.InvariantCulture));
            return string.Join("\r\n", lines) + "\r\n";
        }

        /// <summary>For the script, before it starts anything: "ok", or what is wrong with an order it is about to give.</summary>
        public static string Reads(string file, string dataFolder)
        {
            TestOrder order = TestOrder.Read(File.ReadAllText(file), DateTime.UtcNow, File.GetLastWriteTimeUtc(file), dataFolder, out string wrong);
            return order != null ? "ok: " + order.Scenes.Count + " scenes" : wrong;
        }

        /// <summary>The order file, good and bad; the rule for the data folder; whole runs in the made-up game. `work`: a folder of the check's own.</summary>
        public static string Run(string work)
        {
            Text.Clear();
            _faults = 0;
            try
            {
                Folder();
                Orders(work);
                Runs(work);
            }
            catch (Exception ex)
            {
                _faults++;
                Text.AppendLine("  FAULT  the check itself stopped: " + ex);
            }

            Text.AppendLine(_faults == 0 ? "GAME TEST: ALL HOLDS" : "GAME TEST: " + _faults + " FAULTS");
            return Text.ToString();
        }

        private static void Folder()
        {
            Text.AppendLine("the data folder (DataFolder.cs)");
            string usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers");
            Must(DataFolder.Read(new[] { "Legacy.exe", "SpaceEngineers.exe", "-noUpdate" }) == null, "the player's own start gives none");
            Must(DataFolder.Read(new[] { "Legacy.exe", "-appdata", @"C:\x y\data", "-noUpdate" }) == @"C:\x y\data", "-appdata is found");
            Must(DataFolder.Read(new[] { "Legacy.exe", "--appdata", @"C:\x\..\data" }) == @"C:\data", "--appdata is found, and made whole");
            Must(DataFolder.Read(new[] { "Legacy.exe", "-appdata" }) == null && DataFolder.Read(new[] { "Legacy.exe", "-appdata", "-noUpdate" }) == null, "-appdata with nothing after it gives none, as in the game");
            Must(DataFolder.Given == null && DataFolder.Whole == usual && DataFolder.Weather == Path.Combine(usual, "WeatherSurfaces"), "here, with none, it is the player's own: " + DataFolder.Weather);
            Must(BootstrapPlugin.LogicDirectory == Path.Combine(usual, "WeatherSurfaces", "bin"), "and the logic is loaded from where it always was: " + BootstrapPlugin.LogicDirectory);
            int asked = 0;
            GameTest.Forget();
            bool goes = GameTest.Goes(null, () => { asked++; return new MadeUpHands(); });
            Must(!goes && asked == 0, "a game started without -appdata asks nothing and has nothing more to ask");
        }

        private static void Orders(string work)
        {
            Text.AppendLine("the order file");
            string data = Path.Combine(work, "data"), world = Path.Combine(data, "Saves", "1", "A world"), into = Path.Combine(work, "out"), file = Path.Combine(data, "WeatherSurfaces", GameTest.OrderFile);
            Directory.CreateDirectory(world);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            DateTime now = DateTime.UtcNow;
            string good = Order(now, world, into, "12", "plain place=plain settle=5 measure=3 set=cloudScale:8,rainVolume:0", "deck place=deck|low fly=100 pictures=2", "spot place=at at=1.5,-2,3 look=0,1,0 time=13.5 over=20 planet=Mars do=save-load", "far place=planet over=2.5r");

            string why;
            Must(TestOrder.Take(file, now, data, out why) == null && why == null, "no file: no test, and nothing to say");
            File.WriteAllText(file, good);
            TestOrder order = TestOrder.Take(file, DateTime.UtcNow, data, out why);
            Must(order != null && order.Scenes.Count == 4 && order.Minutes == 12.0 && order.World == world, "a good one is read" + (why != null ? ": " + why : ""));
            Must(!File.Exists(file), "and its file is gone");
            Must(order != null && order.Scenes[0].Set.Count == 2 && order.Scenes[0].Set[0] == "cloudScale=8" && order.Scenes[1].Fly == 100.0 && order.Scenes[1].Pictures == 2 && order.Scenes[2].At[1] == -2.0 && order.Scenes[2].Over == 20.0 && !order.Scenes[2].OverRadii && order.Scenes[3].Over == 2.5 && order.Scenes[3].OverRadii
                && order.Scenes[2].Do == "save-load" && order.Scenes[2].Time == "13.5" && order.Scenes[2].Planet == "Mars", "its scenes say what was written");

            void Bad(string text, string what, double written = 0.0)
            {
                File.WriteAllText(file, text);
                if (written != 0.0)
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(written));
                TestOrder got = TestOrder.Take(file, DateTime.UtcNow, data, out string said);
                Must(got == null && said != null && !File.Exists(file), what + ": no test, the file is gone (" + said + ")");
            }

            Bad(Order(now.AddMinutes(-11.0), world, into, "12", "a place=start"), "made eleven minutes ago");
            Bad(Order(now.AddMinutes(30.0), world, into, "12", "a place=start"), "made in the future");
            Bad(good, "a good one whose file is of yesterday", -1440.0);
            Bad("", "empty");
            Bad(good.Substring(0, good.Length / 2), "cut off in the middle");
            Bad(good.Replace("GAME TEST 1", "GAME TEST 2"), "of another form");
            Bad(good.Replace("end 11", "end 10"), "with a wrong count of lines");
            Bad(good.Replace("settle=5", "settle=five"), "with a word for a number");
            Bad(good.Replace("settle=5", "wait=5"), "with a key nobody knows");
            Bad(good.Replace("scene plain", "scen plain"), "with a line that is no scene");
            Bad(good.Replace("do=save-load", "do=format"), "with a doing nobody knows");
            Bad(good.Replace("at=1.5,-2,3", "at=1.5,-2"), "with half a place");
            Bad(Order(now, @"C:\Users\somebody\Saves\A world", into, "12", "a place=start"), "for a world outside the test's folder");
            Bad(Order(now, data + @"\..\other\A world", into, "12", "a place=start"), "for a world that only looks as if it were inside");
            Bad(Order(now, world, into, "0", "a place=start"), "for no time at all");
            Bad(Order(now, world, "out", "12", "a place=start"), "with pictures going nowhere");
            Bad(Order(now, world, into, "12"), "with no scenes");

            // A file that cannot be taken away is not gone by: it would start a test again and again.
            File.WriteAllText(file, good);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                TestOrder held = null;
                try
                {
                    held = TestOrder.Take(file, DateTime.UtcNow, data, out why);
                }
                catch (IOException)
                {
                }

                Must(held == null && File.Exists(file), "one that cannot be taken away: no test");
            }

            File.Delete(file);
            int asked = 0;
            GameTest.Forget();
            var hands = new MadeUpHands { MenuAt = 5.0, Folder = data };
            bool early = GameTest.Goes(data, () => { asked++; return hands; });
            hands.Clock = 6.0;
            bool late = GameTest.Goes(data, () => { asked++; return hands; });
            Must(early && !late && asked == 1 && hands.Did.Count == 0, "with -appdata and no order: asked once, at the main menu, and then never again");

            // The command line names the test's folder, and the game uses another for all that (the player's): a good order is not even looked at.
            File.WriteAllText(file, good);
            foreach (string other in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers"), null })
            {
                GameTest.Forget();
                hands = new MadeUpHands { Folder = other };
                Must(!GameTest.Goes(data, () => hands) && hands.Did.Count == 0 && File.Exists(file), "a good order in a game that uses " + (other == null ? "no folder it can name" : "the player's folder") + ": no test");
            }

            File.Delete(file);
        }

        // ---- whole runs ---------------------------------------------------------------------------------------------

        private static readonly string[] Scenes =
        {
            "plain place=plain settle=5 measure=3 set=cloudScale:8", "odd place=same set=noSuchSetting:1", "mist place=fog", "deck place=deck fly=100 measure=4 pictures=2 do=stand", "again place=start do=save-load", "reload place=start do=hot-reload", "last place=low pictures=0"
        };

        private static void Runs(string work)
        {
            Text.AppendLine("whole runs, in a made-up game");
            MadeUpHands hands = Play(work, "well", "well", "12", Scenes, out string verdict, out string table, out string progress);
            Must(verdict.Contains("\nPASSED\n") && verdict.StartsWith("id 0123456789abcdef", StringComparison.Ordinal) && verdict.EndsWith("end", StringComparison.Ordinal), "all goes well: PASSED");
            Must(verdict.Contains("not shown: scene mist"), "a place this weather has not is told, and is no fault");
            Must(hands.Ended && hands.Did[hands.Did.Count - 1] == "exit", "the game is asked to end, after the verdict");
            Must(table.Contains("plain ") && table.Contains("deck ") && table.Contains("last ") && table.Contains("(not shown"), "the table has a line for every scene");
            Must(File.ReadAllText(Path.Combine(work, "out-well", "status.txt")).Contains("==== plain\r\nA made-up plugin.\r\nAll is well with it.\r\n"), "what the menu's status page says is written down for each scene");
            Must(progress.Contains("does not know noSuchSetting"), "a setting nobody knows is told");
            Must(hands.Did.Contains("stand") && hands.Did.IndexOf("stand") > hands.Did.IndexOf("picture 04-deck-2.png"), "the player was put before the camera, after the pictures of the scene that asked for it");
            Must(hands.Did.Contains("save") && hands.Load_ == 2, "the world was saved and loaded again, and the plugin reloaded");
            Must(hands.Did.FindAll(d => d == "load A world").Count == 2, "the world was loaded twice in all");
            string folder = Path.Combine(work, "out-well");
            string[] pictures = Directory.GetFiles(folder, "*.png");
            Must(pictures.Length == 8 && File.Exists(Path.Combine(folder, "04-deck-2.png")) && File.Exists(Path.Combine(folder, "05-again-after.png")) && File.Exists(Path.Combine(folder, "06-reload-after.png")), "eight pictures, by the scenes' names");
            Must(Math.Abs(hands.Flown - 600.0) < 15.0, "a flight at 100 m/s through 4 s of measuring, two pictures of half a second and the second between them goes 600 m (" + hands.Flown.ToString("0", CultureInfo.InvariantCulture) + ")");
            string[] rows = File.ReadAllLines(Path.Combine(folder, "table.csv"));
            Must(rows.Length == 7 && rows[1].Contains(",400,10.375,40.000,40.000,9.000,4.000,0.500,0.500,"), "the numbers in it are the ones that were put in: " + (rows.Length > 1 ? rows[1] : "no line"));
            Must(File.ReadAllText(Path.Combine(folder, "parts.csv")).Contains("plain,clouds,3.0000"), "and so are the parts of our own drawing");

            Play(work, "box", "box", "12", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("the game says: The mods could not be fetched."), "a message box of the game is told and closed: " + Line(verdict, 2));
            hands = Play(work, "left", "left", "12", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("somebody at the PC has closed the game") && hands.Ended && !table.Contains("last ") && !hands.Did.Contains("save"), "somebody closes the game's window: no scene more, the verdict, and the game goes: " + Line(verdict, 2));
            hands = Play(work, "noworld", "noworld", "20", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("loading the world: waited 420 s") && hands.Ended && !table.Contains("plain "), "a world that never stands: FAILED, and straight to the end");
            Play(work, "error", "error", "12", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("a part of the plugin has stopped: Cloud drawing"), "a part of the plugin that stops: FAILED, and says which");
            Play(work, "othersky", "othersky", "12", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("the sky is another"), "another sky after loading: FAILED");
            hands = Play(work, "noreload", "noreload", "12", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("the hot reload did not come") && table.Contains("last "), "a hot reload that does not come: FAILED, and the scenes after it are shown");
            Play(work, "nopicture", "nopicture", "12", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("waited 20 s for the picture"), "a picture that is never written: FAILED");
            Play(work, "unsafe", "unsafe", "12", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("not the test's own copy"), "a world that is not the test's own is not saved: FAILED");
            hands = Play(work, "short", "well", "2", Scenes, out verdict, out table, out progress);
            Must(verdict.Contains("FAILED") && verdict.Contains("the 2 minutes are over") && hands.Ended, "a test longer than its time: FAILED, with what was shown until then: " + Line(verdict, 2));
        }

        private static string Line(string text, int n)
        {
            string[] lines = text.Split('\n');
            return n < lines.Length ? lines[n] : "";
        }

        private static MadeUpHands Play(string work, string name, string goes, string minutes, string[] scenes, out string verdict, out string table, out string progress)
        {
            string data = Path.Combine(work, "data"), world = Path.Combine(data, "Saves", "1", "A world"), into = Path.Combine(work, "out-" + name);
            File.WriteAllText(Path.Combine(data, "WeatherSurfaces", GameTest.OrderFile), Order(DateTime.UtcNow, world, into, minutes, scenes));
            var hands = new MadeUpHands { Goes = goes, MenuAt = 3.0, Folder = data };
            GameTest.Forget();
            int updates = 0;
            while (GameTest.Goes(data, () => hands) && !hands.Ended && updates++ < 200000)
            {
                hands.Clock += 1.0 / 60.0;
                if (!hands.ReloadAsked)
                    continue;
                // (As the bootstrap does it: the copy that asked is not called again, and another one is.)
                hands.ReloadAsked = false;
                hands.Load_++;
                GameTest.Forget();
            }

            string Of(string file) => File.Exists(Path.Combine(into, file)) ? File.ReadAllText(Path.Combine(into, file)).Replace("\r\n", "\n").TrimEnd('\n') : "";
            verdict = Of("verdict.txt");
            table = Of("table.txt");
            progress = Of("progress.txt");
            return hands;
        }

        // ---- the stand-in -------------------------------------------------------------------------------------------

        /// <summary>
        /// Stands in for the game when the script itself is tried: a program that is started with the game's own arguments, finds the order the
        /// script has written and runs the test in the made-up game, on a clock that goes five times as fast. `how`: well; fails (a part of the plugin stops); hang (it stops answering in the middle); crash (it
        /// falls over in the middle); stays (it does not go when it is asked to); deaf (the plugin never takes the order). The program ends by being stopped, as the real one does.
        /// </summary>
        public static void StandIn(string how, string dataFolder)
        {
            var hands = new MadeUpHands { Speed = 5.0, Goes = how == "fails" ? "error" : "well", Folder = dataFolder };
            hands.MenuAt = hands.Now + 1.0;
            int updates = 0;
            if (how != "deaf")
                while (GameTest.Goes(dataFolder, () => hands) && !hands.Ended)
                {
                    System.Threading.Thread.Sleep(2);
                    if (hands.ReloadAsked)
                    {
                        hands.ReloadAsked = false;
                        hands.Load_++;
                        GameTest.Forget();
                    }

                    if (hands.Did.Contains("counted") && updates++ > 20 && (how == "hang" || how == "crash"))
                        break;
                }

            if (how == "crash")
                throw new InvalidOperationException("the stand-in falls over, as it was told to");
            if (how != "well" && how != "fails")
                System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
            Process.GetCurrentProcess().Kill();
        }
    }
}
