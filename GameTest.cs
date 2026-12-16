using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace WeatherSurfaces
{
    // A test inside the real game that runs by itself (tools\game-test.ps1 starts it and judges it).
    //
    // The script starts the game with a data folder of its own (-appdata) and lays an order into it: which world, which scenes,
    // where the pictures go. The plugin looks for that order once, at the main menu. Then it loads the world without a click,
    // walks through the scenes, takes pictures and times, writes everything straight to the disk, and ends the game.
    //
    // A game the player starts can never become a test. The order is looked for only if the game was started with -appdata,
    // which nobody does but the script; it is taken away as it is read; it is good for ten minutes; and every line of it has
    // to be of the exact form. In any other case the plugin does nothing, and asking costs it one test of a flag an update.
    //
    // This file knows nothing of the game: what it does to the game goes through TestHands. GameTestHands.cs has the real ones;
    // GameTestCheck.cs has made-up ones, by which the whole run is tried outside the game (tools\gametest-check.ps1).

    /// <summary>One thing to show or to do, as a line of the scenes file says it: see Keys.</summary>
    internal sealed class TestScene
    {
        /// <summary>What a line can say, with what each means. (The scenes file's own head says the same: tools\game-test-scenes.txt.)</summary>
        public const string Keys = "place planet at look over time set settle measure fly pictures every do";

        public string Name = "", Place = "start", Planet = "", Time = "", Do = "";
        public double[] At, Look;                                   // a fixed place in the world, and the way to look from it (place=at)
        public double Over = double.NaN;                            // metres over the ground, in place of the height the place comes with
        public bool OverRadii;                                      // (or, with an r after it, radii of the planet)
        public double Settle = 12.0, Measure = 8.0, Fly, Every = 1.0;   // seconds; seconds; metres a second; seconds between pictures
        public int Pictures = 1;
        public readonly List<string> Set = new List<string>();      // key=value, laid over the settings the test began with
        public string Line = "";                                    // as it was written

        // After the scene's pictures. stand: the player and a few blocks are put on the ground before the camera, for the scenes after it to look at.
        private static readonly string[] Doings = { "", "stand", "save-load", "hot-reload" };

        /// <summary>Reads what stands after the word "scene". Null, and what is wrong, if any of it is not of the form.</summary>
        public static TestScene Read(string line, out string wrong)
        {
            wrong = null;
            string[] words = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words[0].IndexOf('=') >= 0)
            {
                wrong = "a scene without a name: " + line;
                return null;
            }

            var scene = new TestScene { Name = words[0], Line = string.Join(" ", words) };
            foreach (char c in scene.Name)
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_')
                    wrong = "a scene's name is made of letters, digits, - and _: " + scene.Name;
            for (int n = 1; n < words.Length && wrong == null; n++)
            {
                int split = words[n].IndexOf('=');
                string key = split > 0 ? words[n].Substring(0, split) : "", value = split > 0 ? words[n].Substring(split + 1) : "";
                bool good = value.Length > 0;
                switch (key)
                {
                    case "place": scene.Place = value; break;
                    case "planet": scene.Planet = value.Replace('_', ' '); break;
                    case "at": good = Three(value, out scene.At); break;
                    case "look": good = Three(value, out scene.Look); break;
                    case "over":
                        scene.OverRadii = value.EndsWith("r", StringComparison.Ordinal);
                        good = Number(value.TrimEnd('r'), scene.OverRadii ? 0.01 : 0.5, 5e6, out scene.Over);
                        break;
                    case "time": scene.Time = value; good = value == "asis" || Number(value, 0.0, 24.0, out _); break;
                    case "settle": good = Number(value, 0.0, 600.0, out scene.Settle); break;
                    case "measure": good = Number(value, 0.0, 600.0, out scene.Measure); break;
                    case "fly": good = Number(value, 0.0, 5000.0, out scene.Fly); break;
                    case "every": good = Number(value, 0.0, 60.0, out scene.Every); break;
                    case "pictures": good = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out scene.Pictures) && scene.Pictures <= 20; break;
                    case "do": scene.Do = value; good = Array.IndexOf(Doings, value) > 0; break;
                    case "set":
                        foreach (string one in value.Split(','))
                        {
                            int colon = one.IndexOf(':');
                            good &= colon > 0;
                            if (colon > 0)
                                scene.Set.Add(one.Substring(0, colon) + "=" + one.Substring(colon + 1));
                        }

                        break;
                    default: good = false; break;
                }

                if (!good)
                    wrong = "scene " + scene.Name + ": \"" + words[n] + "\" is not of the form (" + Keys + ")";
            }

            if (wrong == null && scene.Place == "at" && scene.At == null)
                wrong = "scene " + scene.Name + ": place=at needs at=x,y,z";
            return wrong == null ? scene : null;
        }

        private static bool Number(string text, double least, double most, out double value)
        {
            return double.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && value >= least && value <= most;
        }

        private static bool Three(string text, out double[] three)
        {
            string[] parts = text.Split(',');
            three = new double[3];
            bool good = parts.Length == 3;
            for (int n = 0; n < 3 && good; n++)
                good = Number(parts[n], -1e9, 1e9, out three[n]);
            if (!good)
                three = null;
            return good;
        }
    }

    /// <summary>What the script has ordered. Every line has its place and its form; anything else is not an order.</summary>
    internal sealed class TestOrder
    {
        public const string First = "WEATHER SURFACES GAME TEST 1";

        /// <summary>An order is good for so many minutes after it was made. (The script makes it just before it starts the game, which is at its main menu within a minute or two.)</summary>
        public const double GoodMinutes = 10.0;

        public string Text, Id, World, Out;
        public double Minutes;
        public readonly List<TestScene> Scenes = new List<TestScene>();

        /// <summary>
        /// Reads an order. Null, and why, if it is not one, or too old, or names a world outside the test's own data folder: the test saves
        /// the world it has loaded, and may never do that to one of the player's.
        /// </summary>
        public static TestOrder Read(string text, DateTime nowUtc, DateTime writtenUtc, string dataFolder, out string wrong)
        {
            wrong = null;
            string[] lines = (text ?? "").Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            if (lines.Length < 8 || lines[0] != First)
            {
                wrong = "it does not begin with \"" + First + "\", or it is too short";
                return null;
            }

            var order = new TestOrder { Text = string.Join("\n", lines) };
            string Of(int line, string name)
            {
                return lines[line].StartsWith(name + " ", StringComparison.Ordinal) ? lines[line].Substring(name.Length + 1) : null;
            }

            string made = Of(1, "made"), minutes = Of(5, "minutes"), end = Of(lines.Length - 1, "end");
            order.Id = Of(2, "id");
            order.World = Of(3, "world");
            order.Out = Of(4, "out");
            if (made == null || order.Id == null || order.World == null || order.Out == null || minutes == null || end == null)
                wrong = "a line is missing or stands in another place than it should (made, id, world, out, minutes, scenes, end)";
            else if (end != lines.Length.ToString(CultureInfo.InvariantCulture))
                wrong = "it says it has " + end + " lines and has " + lines.Length;
            else if (!DateTime.TryParseExact(made, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime at))
                wrong = "it does not say when it was made";
            else if (Math.Abs((nowUtc - at).TotalMinutes) > GoodMinutes || Math.Abs((nowUtc - writtenUtc).TotalMinutes) > GoodMinutes)
                wrong = "it is not of the last " + GoodMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes";
            else if (order.Id.Length < 8 || order.Id.IndexOf(' ') >= 0)
                wrong = "it has no proper number of its own";
            else if (!double.TryParse(minutes, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out order.Minutes) || order.Minutes < 0.1 || order.Minutes > 120.0)
                wrong = "it does not say how many minutes the test may take";
            else if (!Within(order.World, dataFolder))
                wrong = "its world is not in the test's own data folder";
            else if (!Rooted(order.Out))
                wrong = "it does not say where the pictures go";
            for (int n = 6; n < lines.Length - 1 && wrong == null; n++)
            {
                string line = Of(n, "scene");
                TestScene scene = line == null ? null : TestScene.Read(line, out wrong);
                if (line == null)
                    wrong = "line " + (n + 1) + " is not a scene: " + lines[n];
                else if (scene != null)
                    order.Scenes.Add(scene);
            }

            return wrong == null ? order : null;
        }

        private static bool Rooted(string path)
        {
            return path.Length > 3 && path[1] == ':' && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }

        private static bool Within(string path, string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Rooted(path))
                return false;
            return Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Takes the order from its file, if there is one: the file is gone before anything is done by it, so one order is one test. Null, and
        /// why, if there is no order to go by. (`why` is null as well when there was no file.)
        /// </summary>
        public static TestOrder Take(string file, DateTime nowUtc, string dataFolder, out string why)
        {
            why = null;
            if (!File.Exists(file))
                return null;
            DateTime written = File.GetLastWriteTimeUtc(file);
            string text = new FileInfo(file).Length < 100000 ? File.ReadAllText(file) : "";
            File.Delete(file);
            if (!File.Exists(file))
                return Read(text, nowUtc, written, dataFolder, out why);
            why = "it could not be taken away";
            return null;
        }
    }

    /// <summary>Something the test found wrong. Its message goes into the verdict.</summary>
    internal sealed class TestFailure : Exception
    {
        public TestFailure(string message) : base(message)
        {
        }
    }

    /// <summary>Somebody at the PC wants the game gone: they have closed its window, or asked for it in its menu. The test makes way at once.</summary>
    internal sealed class TestLeft : Exception
    {
        public TestLeft(string message) : base(message)
        {
        }
    }

    /// <summary>What the frames of one measurement took. Made by TestTally.</summary>
    internal sealed class TestCounts
    {
        public readonly List<float> Frames = new List<float>(), Updates = new List<float>(), Card = new List<float>();   // ms each: a frame; the plugin's work in a game update; the card's whole frame as the game has it (smoothed)
        public readonly Dictionary<string, double> Parts = new Dictionary<string, double>();    // ms in all, by part of the plugin's own drawing
        public int PartFrames;                                                                  // the frames those were counted over

        public static double Mean(List<float> of)
        {
            double sum = 0.0;
            foreach (float one in of)
                sum += one;
            return of.Count > 0 ? sum / of.Count : 0.0;
        }

        /// <summary>What all but one in a hundred stay under.</summary>
        public static double Dear(List<float> of, double share = 0.99)
        {
            if (of.Count == 0)
                return 0.0;
            var sorted = new List<float>(of);
            sorted.Sort();
            return sorted[(int)Math.Min(Math.Ceiling(share * sorted.Count), sorted.Count) - 1];
        }

        public double Ours
        {
            get
            {
                double sum = 0.0;
                foreach (double one in Parts.Values)
                    sum += one;
                return PartFrames > 0 ? sum / PartFrames : 0.0;
            }
        }
    }

    /// <summary>
    /// Counts while the test is measuring: Perf and GpuTime tell it what they time anyway (one test of a flag when it is off, which
    /// it is in every game but a test).
    /// </summary>
    internal static class TestTally
    {
        public static volatile bool On;
        private static readonly object Gate = new object();
        private static TestCounts _counts = new TestCounts();

        public static void Start()
        {
            lock (Gate)
                _counts = new TestCounts();
            On = true;
        }

        public static TestCounts Stop()
        {
            On = false;
            lock (Gate)
                return _counts;
        }

        /// <summary>Drawing thread: the time from the last frame to this one, and what the game says the card took for a whole one.</summary>
        public static void Frame(double ms, float card)
        {
            lock (Gate)
            {
                _counts.Frames.Add((float)ms);
                if (card > 0f)
                    _counts.Card.Add(card);
            }
        }

        /// <summary>Drawing thread: a part of the plugin's own drawing, in a frame the card has answered for.</summary>
        public static void Part(string name, double ms)
        {
            lock (Gate)
            {
                _counts.Parts.TryGetValue(name, out double sum);
                _counts.Parts[name] = sum + ms;
            }
        }

        public static void PartFrame()
        {
            lock (Gate)
                _counts.PartFrames++;
        }

        /// <summary>Game thread: the plugin's whole work in one update.</summary>
        public static void Update(double ms)
        {
            lock (Gate)
                _counts.Updates.Add((float)ms);
        }
    }

    /// <summary>
    /// Everything the test does to the game and asks of it. All of it on the game's thread. What takes more than one update gives
    /// back what it is waiting for, and null when it is done; it is then asked again at each update.
    /// </summary>
    internal abstract class TestHands
    {
        /// <summary>Seconds, from a clock that only goes forwards and is the same for every copy of the plugin.</summary>
        public abstract double Now { get; }

        /// <summary>The data folder the game itself writes into, asked of the game.</summary>
        public abstract string DataPath { get; }

        /// <summary>The game is at its main menu and has nothing else to do.</summary>
        public abstract bool AtMenu { get; }

        /// <summary>The game's screens that are open, by name: for the log, when the menu does not come.</summary>
        public abstract string Screens { get; }

        /// <summary>What a message box of the game says that stands in the way, or null. Asking closes it. Throws TestLeft if it is the question that comes when somebody closes the game.</summary>
        public abstract string Box();

        public abstract void Load(string world);
        public abstract string WorldStands();

        /// <summary>The plugin's own part: its shaders are checked, the weather of the planet is there.</summary>
        public abstract string WeatherStands();

        /// <summary>No autosave, no damage, not paused; and somebody stands in the world.</summary>
        public abstract void MakeSafe();

        /// <summary>At every update of a scene: the camera stays where the scene has put it, whatever the game does with it.</summary>
        public abstract void Hold();

        /// <summary>Puts the player, and a few blocks, on the ground before the camera.</summary>
        public abstract void Stand();

        public abstract string Settings();

        /// <summary>Puts these settings in: all of `all`, and over them `more`. Gives back the keys of `more` that the plugin does not know.</summary>
        public abstract string Settings(string all, List<string> more);

        /// <summary>Begins to go to the scene's place, and to set its time of day.</summary>
        public abstract void Choose(TestScene scene);
        public abstract string Arrives();

        /// <summary>The camera goes so many metres on, the way it looks, at the same height over the planet.</summary>
        public abstract void Fly(double metres);

        public abstract void Picture(string file);
        public abstract string PictureThere(string file);
        public abstract void Count(bool on);
        public abstract TestCounts Counted();

        /// <summary>In words: where the camera is and what the weather is there.</summary>
        public abstract string Here();

        /// <summary>What the plugin's menu says on its status page.</summary>
        public abstract string Status();

        /// <summary>In words: how large the picture is, and on what it is drawn.</summary>
        public abstract string Screen();

        /// <summary>Megabytes: the program's own, and the part of it the plugin's world (.NET) has.</summary>
        public abstract void Memory(out double whole, out double managed);

        /// <summary>What the weather is over the whole planet, as some hundreds of numbers: for laying beside another moment's.</summary>
        public abstract float[] Sky();

        public abstract void Save();
        public abstract string Saved();
        public abstract void HotReload();
        public abstract int Generation { get; }

        /// <summary>Where the camera is, as text, to be handed over a hot reload.</summary>
        public abstract string Place { get; set; }

        /// <summary>A part of the plugin that has stopped on an error, in words, or null.</summary>
        public abstract string Stopped();

        public abstract void Exit();
        public abstract void Log(string line);
    }

    /// <summary>The run: the world is loaded, the scenes are shown one after another, the verdict is written, the game is ended. One step of it at each game update.</summary>
    internal sealed class TestRun
    {
        private readonly TestOrder _order;
        private readonly TestHands _hands;
        private int _at;                                // 0: the world is being loaded; 1 and on: the scenes; after the last: the end
        private bool _after;                            // the scene in hand has asked for a hot reload, and this is the copy after it
        private double _ends;                           // when the test is to be over, on the hands' clock
        private string _first = "";                     // the settings it began with
        private readonly List<string> _failures = new List<string>(), _skipped = new List<string>();     // what was wrong; and what this weather or this world had no place for
        private float[] _sky;                           // the sky before what the scene does,
        private int _generation;                        // and which copy of the plugin it was seen with
        private IEnumerator<string> _work;
        private string _waits = "", _said = "", _stopped = "";
        private double _saidAt;
        private bool _over;

        public TestRun(TestOrder order, TestHands hands)
        {
            _order = order;
            _hands = hands;
            _ends = hands.Now + order.Minutes * 60.0;
            Directory.CreateDirectory(order.Out);
            Write("table.csv", "scene,place,set,frames,frame ms mean,frame ms 1 in 100,frame ms worst,card ms whole frame,card ms ours,update ms mean,update ms worst,memory MB,managed MB,here,picture");
            Write("parts.csv", "scene,part,card ms a frame");
            Say("the test " + order.Id + " begins: " + order.Scenes.Count + " scenes, " + F("{0:0.#}", order.Minutes) + " minutes at the most");
        }

        private TestRun(TestOrder order, TestHands hands, bool goesOn)
        {
            _order = order;
            _hands = hands;
            _after = goesOn;
        }

        private static string F(string how, params object[] with) => string.Format(CultureInfo.InvariantCulture, how, with);

        // ---- across a hot reload ------------------------------------------------------------------------------------

        private const string Slot = "WeatherSurfaces.GameTest";
        private const double SlotGoodFor = 120.0;

        // What the copy after a hot reload needs to go on from here: the framework's own types only, as the two copies share no others.
        private void Leave()
        {
            AppDomain.CurrentDomain.SetData(Slot, new object[] { _hands.Now, _order.Text, _order.Id, _order.World, _order.Out, _order.Minutes, _at, _ends, _first, _failures.ToArray(), _sky, _generation, _hands.Place, _skipped.ToArray() });
        }

        /// <summary>The run the copy of the plugin before this one was in the middle of, if there was one.</summary>
        public static TestRun GoesOn(TestHands hands)
        {
            object kept = AppDomain.CurrentDomain.GetData(Slot);
            if (kept == null)
                return null;
            AppDomain.CurrentDomain.SetData(Slot, null);
            if (!(kept is object[] left) || left.Length != 14 || !(left[0] is double at) || Math.Abs(hands.Now - at) > SlotGoodFor)
                return null;
            var order = new TestOrder { Text = (string)left[1], Id = (string)left[2], World = (string)left[3], Out = (string)left[4], Minutes = (double)left[5] };
            foreach (string line in order.Text.Split('\n'))
                if (line.StartsWith("scene ", StringComparison.Ordinal))
                    order.Scenes.Add(TestScene.Read(line.Substring(6), out _));
            var run = new TestRun(order, hands, true) { _at = (int)left[6], _ends = (double)left[7], _first = (string)left[8], _sky = (float[])left[10], _generation = (int)left[11] };
            run._failures.AddRange((string[])left[9]);
            run._skipped.AddRange((string[])left[13]);
            hands.Place = (string)left[12];
            return run;
        }

        // ---- one update ---------------------------------------------------------------------------------------------

        /// <summary>Goes one step on. False when there is nothing more to do (the game has been asked to end, or this copy has handed over).</summary>
        public bool Step()
        {
            if (_over)
                return false;
            if (_work == null)
                _work = _at == 0 ? Loads() : _at <= _order.Scenes.Count ? (_after ? After(_order.Scenes[_at - 1]) : Shows(_order.Scenes[_at - 1])) : Ends();

            string name = _at == 0 ? "loading the world" : _at <= _order.Scenes.Count ? "scene " + _order.Scenes[_at - 1].Name : "the end";
            bool goes = true;
            try
            {
                string box = _hands.Box();
                if (box != null)
                    throw new TestFailure("the game says: " + box.Replace("\r", "").Replace("\n", " "));
                if (_at > 0)
                    _hands.Hold();
                goes = _work.MoveNext();
                if (goes)
                    _waits = _work.Current ?? "";
                if (goes && _at <= _order.Scenes.Count && _hands.Now > _ends)
                    throw new TestFailure(F("the {0:0.#} minutes are over, while waiting for {1}; {2} scenes were not shown", _order.Minutes, _waits, _order.Scenes.Count - Math.Max(_at - 1, 0)));
            }
            catch (TestSkipped ex)
            {
                _hands.Count(false);
                goes = false;
                Skipped(name + ": " + ex.Message);
            }
            catch (TestLeft ex)
            {
                // (Whoever is at the PC comes first: no scene more, the verdict is written and the game goes.)
                _hands.Count(false);
                goes = false;
                Failed(name + ": " + ex.Message);
                _over = _at > _order.Scenes.Count;
                _at = _order.Scenes.Count;
                if (_over)
                    _hands.Exit();
            }
            catch (Exception ex)
            {
                Failed(name + ": " + (ex is TestFailure ? ex.Message : ex.ToString()));
                _hands.Count(false);
                goes = false;
                if (_at > _order.Scenes.Count)
                {
                    // (The end itself went wrong, the disk is full perhaps: no second try, the game is only to go.)
                    _over = true;
                    _hands.Exit();
                }
                else if (_at == 0 || _hands.Now > _ends)
                    _at = _order.Scenes.Count;      // (with no world, or no time, there is nothing to show: straight to the end)
            }

            if (goes)
            {
                // What it is waiting for, when that changes and now and then: the last of these lines says where a test was that hangs.
                if (_waits != _said || _hands.Now - _saidAt > 15.0)
                    Say("  " + name + ": waits for " + _waits);
                _said = _waits;
                return !_over;
            }

            _work = null;
            _after = false;
            _at++;
            return !_over;
        }

        private IEnumerable<string> Until(Func<string> waitsFor, double most)
        {
            double until = _hands.Now + most;
            for (string what = waitsFor(); what != null; what = waitsFor())
            {
                if (_hands.Now > until)
                    throw new TestFailure(F("waited {0:0} s for {1}", most, what));
                yield return what;
            }
        }

        private IEnumerable<string> Rest(double seconds, string why)
        {
            double until = _hands.Now + seconds;
            while (_hands.Now < until)
                yield return why;
        }

        // ---- the pieces ---------------------------------------------------------------------------------------------

        // Seconds that may pass at the most. (A world with many mods takes one and a half minutes; the first weather some seconds; the game's shaders up to two minutes when they have to be built.)
        private const double WorldMost = 420.0, WeatherMost = 240.0, SaveMost = 120.0, PictureMost = 20.0;

        private IEnumerator<string> Loads()
        {
            Say("loading " + _order.World);
            double from = _hands.Now;
            foreach (string waits in LoadsWorld())
                yield return waits;
            _first = _hands.Settings();
            Say(F("the world stands after {0:0} s", _hands.Now - from));
            Write("table.txt", _hands.Screen() + "\r\n\r\nscene                  frames    ms a frame  1 in 100   worst   card: whole   ours   our update: mean  worst   memory MB  weather there");
            Say(_hands.Screen());
            // (The game goes on fetching ground and textures for some seconds, which is nothing to measure by.)
            foreach (string waits in Rest(6.0, "the game to come to rest"))
                yield return waits;
        }

        private IEnumerable<string> LoadsWorld()
        {
            _hands.Load(_order.World);
            foreach (string waits in Until(_hands.WorldStands, WorldMost))
                yield return waits;
            _hands.MakeSafe();
            foreach (string waits in Until(_hands.WeatherStands, WeatherMost))
                yield return waits;
        }

        private string File(TestScene scene, string more)
        {
            return Path.Combine(_order.Out, F("{0:00}-{1}{2}.png", _at, scene.Name, more));
        }

        private IEnumerable<string> Pictured(string file)
        {
            _hands.Picture(file);
            return Until(() => _hands.PictureThere(file), PictureMost);
        }

        // The same wait, with the camera flying on meanwhile if the scene says so. (The game makes sixty updates in a second of its own time.)
        private IEnumerable<string> InFlight(TestScene scene, IEnumerable<string> waiting)
        {
            foreach (string waits in waiting)
            {
                if (scene.Fly > 0.0)
                    _hands.Fly(scene.Fly / 60.0);
                yield return waits;
            }
        }

        private IEnumerator<string> Shows(TestScene scene)
        {
            Say(F("scene {0} of {1}: {2}", _at, _order.Scenes.Count, scene.Line));
            _hands.MakeSafe();
            string unknown = _hands.Settings(_first, scene.Set);
            if (unknown.Length > 0)
                Say("  (the plugin does not know " + unknown + ": the scene is shown without)");
            foreach (string waits in Until(_hands.WeatherStands, WeatherMost))
                yield return waits;
            _hands.Choose(scene);
            foreach (string waits in Until(_hands.Arrives, WeatherMost))
                yield return waits;
            foreach (string waits in Rest(scene.Settle, "the picture to settle"))
                yield return waits;

            _hands.Count(true);
            foreach (string waits in InFlight(scene, Rest(scene.Measure, "the measuring")))
                yield return waits;
            _hands.Count(false);
            string first = "";
            for (int n = 0; n < scene.Pictures; n++)
            {
                string file = File(scene, scene.Pictures > 1 ? "-" + (n + 1) : "");
                first = first.Length > 0 ? first : Path.GetFileName(file);
                foreach (string waits in InFlight(scene, Pictured(file)))
                    yield return waits;
                if (n + 1 < scene.Pictures)
                    foreach (string waits in InFlight(scene, Rest(scene.Every, "the next picture")))
                        yield return waits;
            }

            Row(scene, _hands.Counted(), first);
            Sound(scene);

            if (scene.Do == "stand")
            {
                _hands.Stand();
                foreach (string waits in Rest(4.0, "the player to stand"))
                    yield return waits;
                Sound(scene);
            }
            else if (scene.Do == "save-load")
            {
                _sky = _hands.Sky();
                Say("  saving the world, and loading it again");
                _hands.Save();
                foreach (string waits in Until(_hands.Saved, SaveMost))
                    yield return waits;
                string place = _hands.Place;
                foreach (string waits in LoadsWorld())
                    yield return waits;
                _hands.Place = place;
                foreach (string waits in Again(scene, "the world was saved and loaded again"))
                    yield return waits;
            }
            else if (scene.Do == "hot-reload")
            {
                _sky = _hands.Sky();
                _generation = _hands.Generation;
                Say("  reloading the plugin");
                Leave();
                _hands.HotReload();
                // (If it comes, this copy is never asked again, and the next one goes on at After.)
                foreach (string waits in Rest(45.0, "the hot reload"))
                    yield return waits;
                AppDomain.CurrentDomain.SetData(Slot, null);
                throw new TestFailure("the hot reload did not come");
            }
        }

        // The copy of the plugin after a hot reload: is it another one, and is the sky the same?
        private IEnumerator<string> After(TestScene scene)
        {
            _hands.MakeSafe();
            if (_hands.Generation != _generation + 1)
                throw new TestFailure("after the hot reload the plugin is at load " + _hands.Generation + ", and was at " + _generation);
            foreach (string waits in Until(_hands.WeatherStands, WeatherMost))
                yield return waits;
            foreach (string waits in Again(scene, "the plugin was reloaded"))
                yield return waits;
        }

        // How far the sky may be from what it was, as the mean over the planet of how much of it cloud and rain take (0 to 1). (It is taken up where it was left, and goes on by the seconds that the test looks away.)
        private const double SameSky = 0.03;

        private IEnumerable<string> Again(TestScene scene, string what)
        {
            double apart = Apart(_sky, _hands.Sky());
            Say(F("  {0}: the sky is {1:0.0000} from what it was (0 the same, up to {2:0.00} is taken for it)", what, apart, SameSky));
            if (!(apart <= SameSky))
                Failed(F("scene {0}: {1}, and the sky is another: {2:0.000} from what it was", scene.Name, what, apart));
            foreach (string waits in Rest(Math.Max(scene.Settle, 5.0), "the picture to settle"))
                yield return waits;
            foreach (string waits in Pictured(File(scene, "-after")))
                yield return waits;
            Sound(scene);
        }

        /// <summary>The mean of how far two skies are apart; not a number if one of them is not there.</summary>
        internal static double Apart(float[] one, float[] two)
        {
            if (one == null || two == null || one.Length == 0 || one.Length != two.Length)
                return double.NaN;
            double sum = 0.0;
            for (int n = 0; n < one.Length; n++)
                sum += Math.Abs(one[n] - two[n]);
            return sum / one.Length;
        }

        private void Sound(TestScene scene)
        {
            // (Once for each that stops, not again for every scene after it.)
            string stopped = _hands.Stopped() ?? "";
            if (stopped.Length > 0 && stopped != _stopped)
                Failed("scene " + scene.Name + ": a part of the plugin has stopped: " + stopped);
            _stopped = stopped;
        }

        private void Row(TestScene scene, TestCounts c, string picture)
        {
            _hands.Memory(out double whole, out double managed);
            string here = _hands.Here();
            double mean = TestCounts.Mean(c.Frames), dear = TestCounts.Dear(c.Frames), worst = TestCounts.Dear(c.Frames, 1.0), card = TestCounts.Mean(c.Card);
            Write("table.txt", F("{0,-22} {1,6} {2,13:0.00} {3,9:0.00} {4,7:0.0} {5,13:0.0} {6,6:0.00} {7,18:0.00} {8,6:0.0} {9,11:0}  {10}", scene.Name, c.Frames.Count, mean, dear, worst, card, c.Ours,
                TestCounts.Mean(c.Updates), TestCounts.Dear(c.Updates, 1.0), whole, here));
            Write("table.csv", F("{0},{1},{2},{3},{4:0.000},{5:0.000},{6:0.000},{7:0.000},{8:0.000},{9:0.000},{10:0.000},{11:0},{12:0},\"{13}\",{14}", scene.Name, scene.Place, string.Join(" ", scene.Set), c.Frames.Count,
                mean, dear, worst, card, c.Ours, TestCounts.Mean(c.Updates), TestCounts.Dear(c.Updates, 1.0), whole, managed, here.Replace('"', '\''), picture));
            var names = new List<string>(c.Parts.Keys);
            names.Sort((a, b) => c.Parts[b].CompareTo(c.Parts[a]));
            foreach (string name in names)
                Write("parts.csv", F("{0},{1},{2:0.0000}", scene.Name, name.Replace(',', ';'), c.Parts[name] / Math.Max(c.PartFrames, 1)));
            Say(F("  {0} frames, {1:0.0} ms a frame, 1 in 100 over {2:0.0}; the card {3:0.0} ms, of it ours {4:0.0}; {5}", c.Frames.Count, mean, dear, card, c.Ours, here));
            if (scene.Measure > 0.0 && c.Frames.Count == 0)
                Failed("scene " + scene.Name + ": no frame was drawn while it was measured");
            try
            {
                Write("status.txt", "==== " + scene.Name + "\r\n" + _hands.Status().Trim().Replace("\r", "").Replace("\n", "\r\n") + "\r\n");
            }
            catch (Exception ex)
            {
                Failed("scene " + scene.Name + ": the menu's status page stops on an error: " + ex);
            }
        }

        // The verdict stands on the disk before the game is asked to end: the plugin loader ends it by stopping the program where it is.
        private IEnumerator<string> Ends()
        {
            _hands.Settings(_first, new List<string>());
            var text = new StringBuilder("id " + _order.Id + "\n" + (_failures.Count == 0 ? "PASSED" : "FAILED") + "\n");
            foreach (string failure in _failures)
                text.Append("- ").Append(failure).Append('\n');
            foreach (string skipped in _skipped)
                text.Append("not shown: ").Append(skipped).Append('\n');
            text.Append("end\n");
            Say(_failures.Count == 0 ? "PASSED: every scene was shown" : "FAILED, " + _failures.Count + " times; the first: " + _failures[0]);
            Write("verdict.txt", text.ToString().TrimEnd('\n'));
            _hands.Exit();
            foreach (string waits in Rest(120.0, "the game to end"))
                yield return waits;
            _over = true;
        }

        // ---- telling ------------------------------------------------------------------------------------------------

        private void Skipped(string what)
        {
            _skipped.Add(what);
            Write("table.txt", F("{0,-22} (not shown: {1})", _order.Scenes[_at - 1].Name, what));
            Say("not shown: " + what);
        }

        private void Failed(string what)
        {
            what = what.Replace("\r", "").Replace("\n", " | ");
            _failures.Add(what);
            Say("FAILED: " + what);
        }

        private void Say(string line)
        {
            _saidAt = _hands.Now;
            Write("progress.txt", DateTime.Now.ToString("HH:mm:ss.f", CultureInfo.InvariantCulture) + "  " + line);
            _hands.Log("Game test: " + line.Trim());
        }

        // Straight to the disk: what is known when the game or the PC goes down is then there.
        private void Write(string file, string line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\r\n");
            using (var to = new FileStream(Path.Combine(_order.Out, file), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.WriteThrough))
            {
                to.Write(bytes, 0, bytes.Length);
                to.Flush(true);
            }
        }
    }

    /// <summary>The one place the plugin calls, at the end of each game update.</summary>
    internal static class GameTest
    {
        public const string OrderFile = "game-test-order.txt";

        private static bool _nothing;       // there is no test in this run of the game, or it is over: the one thing that is asked from then on
        private static TestRun _run;
        private static TestHands _hands;
        private static double _lookedAt;    // when it was last said what the game shows in place of its menu, on the hands' clock

        private static bool Same(string one, string other)
        {
            return one != null && string.Equals(Path.GetFullPath(one).TrimEnd('\\'), Path.GetFullPath(other).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        public static void Update()
        {
            if (!_nothing)
                _nothing = !Goes(DataFolder.Given, () => new GameHands());
        }

        /// <summary>False when there is nothing more to ask about. (The folder and the hands are given so that a check can give its own.)</summary>
        internal static bool Goes(string dataFolder, Func<TestHands> hands)
        {
            if (dataFolder == null)
                return false;
            try
            {
                if (_hands == null)
                {
                    _hands = hands();
                    _lookedAt = _hands.Now;
                }

                // (The command line has named a folder. The test goes on only if the game says itself that this is the one it uses: in any other case what it loads and saves would be the player's.)
                if (_run == null && !Same(_hands.DataPath, dataFolder))
                {
                    Plugin.Log("Game test: the game was told to use the folder " + dataFolder + " and uses " + (_hands.DataPath ?? "none") + ": no test.");
                    return false;
                }

                if (_run == null)
                    _run = TestRun.GoesOn(_hands);
                if (_run == null)
                {
                    // (A message of the game's that stands before its menu would stand there for ever: nobody is there to click it.)
                    string box = _hands.Box();
                    if (box != null)
                        Plugin.Log("Game test: the game said before its menu, and was answered: " + box.Replace("\r", "").Replace("\n", " "));
                    if (!_hands.AtMenu)
                    {
                        if (_hands.Now - _lookedAt > 30.0)
                        {
                            _lookedAt = _hands.Now;
                            Plugin.Log("Game test: waits for the main menu; the game shows: " + _hands.Screens + ".");
                        }

                        return true;
                    }

                    TestOrder order = TestOrder.Take(Path.Combine(dataFolder, "WeatherSurfaces", OrderFile), DateTime.UtcNow, dataFolder, out string why);
                    if (why != null)
                        Plugin.Log("Game test: there was an order for a test, and it is not one to go by: " + why + ".");
                    if (order == null)
                        return false;
                    _run = new TestRun(order, _hands);
                }

                return _run.Step();
            }
            catch (TestLeft ex)
            {
                // (Before the test has begun.)
                Plugin.Log("Game test: " + ex.Message + ".");
                _hands.Exit();
                return false;
            }
            catch (Exception ex)
            {
                // (The script sees that no verdict comes, and ends what it has started.)
                Plugin.Log("Game test stopped: " + ex);
                return false;
            }
        }

        /// <summary>For a check that runs one test after another: as if the plugin had just been loaded.</summary>
        internal static void Forget()
        {
            _nothing = false;
            _run = null;
            _hands = null;
        }
    }
}
