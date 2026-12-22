using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using Resource = SharpDX.Direct3D11.Resource;

namespace WeatherSurfaces
{
    /// <summary>
    /// `/ws memory test`, typed while the game is slow: is it because textures of the ground were pushed out of the graphics card, and
    /// does making them anew put it right? One minute, by itself; what it found is said in the chat, and a table is saved beside the
    /// recordings. (Why: docs-research/refactor/slow-state/PLAN.md.)
    ///
    ///   a. Ten seconds of the ground's time on the card, with what is pushed out and the room there is.
    ///   b. The small test (TinyTest.cs) on the three ground arrays and on other large textures: which of them are out.
    ///   c. Each ground array that is out is made anew (GroundArrays.cs), but only with true room for it and 1 GB beside. Then the
    ///      ground's time again, 20 seconds.
    ///   d. Without that room: first the game's texture memory 2 GB lower for as long as the test lasts, 15 seconds of waiting, the
    ///      small test again (they may have come back by themselves), then c.
    ///
    /// Everything that touches the game or the card is done on the drawing thread as a frame begins (OnFrame). Whatever ends the test
    /// early, an error, the world left, `/ws memory stop`, a hot reload, puts back the array that is not proven yet and the game's
    /// texture memory. An array that is proven stays: it is the game's own from then on.
    /// </summary>
    internal static class MemoryTest
    {
        internal const double BeforeS = 10.0, WaitS = 15.0, AfterS = 20.0, ProofS = 3.0, LongestS = 88.0;
        internal const long Beside = 1L << 30, LowerBy = 2 * GameTextures.Gb;
        private const int ProofFrames = 60;

        private enum Phase { Before, Look, Wait, LookAgain, Choose, Copy, Compare, TryNew, Proof, ProofLook, After }

        private sealed class Spell
        {
            internal string Name;
            internal readonly List<double> Ground = new List<double>();
            internal long PushedLeast = long.MaxValue, PushedMost = -1, RoomLeast = long.MaxValue, RoomMost = -1;
            internal double Ms => Median(Ground);
        }

        private sealed class Seen
        {
            internal string Name;
            internal long Bytes;
            internal readonly List<double> Took = new List<double>();   // each time it was looked at (NaN: no answer)
            internal bool Out;
        }

        // What the checks put in the place of the game, the card and the clock.
        internal static Func<double> TestClock;
        internal static Func<List<GroundArrays.Slot>> TestArrays;
        internal static Func<string, double, double> TestTiny;                  // (name, as measured): as it is to count
        internal static Func<KeyValuePair<long, CardGauge.Reading>> TestCard;   // pushed out, the card
        internal static string TestFolder;
        internal static string TestFailAt;                                      // the phase that is to throw

        private static readonly object Gate = new object();
        private static volatile bool _running;
        private static Phase _phase;
        private static double _began, _phaseBegan;
        private static int _phaseFrames;
        private static List<Spell> _spells;
        private static Spell _spell;
        private static List<Seen> _seen;
        private static List<string> _notes, _remade;
        private static Queue<string> _todo;
        private static TinyTest _tiny;
        private static GroundArrays.Remake _remake;
        private static string _remaking;
        private static long _pushedBefore, _pushed;
        private static CardGauge.Reading _card;
        private static bool _lowered, _cameBack, _noRoom, _landedOut, _recording, _wasNew;
        private static Vector3D _from;
        private static double _moved;
        private static string _file;
        private static double _newTook;
        private static Device _device;              // the one its frames are drawn with; none before the first

        internal static bool Running => _running;

        private static double Now => TestClock != null ? TestClock() : Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        internal static string Command(string option)
        {
            switch (option)
            {
                case null:
                    return GpuMemory.Brief() + " " + "The game may fill " + GpuMemory.Size(GameTextures.Now) + " with its textures" + (GameTextures.Now != GameTextures.Own ? " (its own value: " + GpuMemory.Size(GameTextures.Own) + ")" : "")
                        + (_running ? ". The memory test is running." : ". When the game is slow: /ws memory test.");
                case "test":
                    return Start();
                case "stop":
                    if (!_running)
                        return "No memory test is running.";
                    Ask("stopped");
                    return "Stopping the memory test. What was not finished is put back.";
                default:
                    return "Use /ws memory, /ws memory test or /ws memory stop.";
            }
        }

        private static string Start()
        {
            if (_running)
                return "The memory test is running already.";
            if (TestArrays == null && (!ShelterFeed.Ready || Diag.InWorld == false))
                return "Wait until the world is there and the shaders are loaded.";
            string said = TestFolder != null ? PerfTrace.Start(TestFolder) : PerfTrace.Command("start", new string[0]);
            if (!PerfTrace.On || said.StartsWith("Already", StringComparison.Ordinal))
                return "The memory test needs a recording of its own. " + said + " Stop that one first: /ws perf stop.";
            TinyTest.Prepare();
            lock (Gate)
            {
                _recording = true;
                _spells = new List<Spell>();
                _seen = new List<Seen>();
                _notes = new List<string>();
                _remade = new List<string>();
                _todo = new Queue<string>();
                _tiny = null;
                _remake = null;
                _lowered = _cameBack = _noRoom = _landedOut = _wasNew = false;
                _moved = 0;
                _from = default;
                _file = null;
                _pushed = -1;
                _card = default;
                _began = Now;
                Go(Phase.Before);
                Watch("before");
                _running = true;
            }

            return "Memory test: about a minute. Stand still with open ground in view and open no menu. It ends by itself; /ws memory stop ends it sooner.";
        }

        private static void Go(Phase phase)
        {
            _phase = phase;
            _phaseBegan = Now;
            _phaseFrames = 0;
        }

        private static void Watch(string name) => _spells.Add(_spell = new Spell { Name = name });

        /// <summary>From PerfTrace.Put, drawing thread: the time the card took over the ground and the older objects in one frame.</summary>
        internal static void Ground(double ms)
        {
            if (!_running)
                return;
            lock (Gate)
                if (_running && _spell != null && ms > 0.0)
                    _spell.Ground.Add(ms);
        }

        /// <summary>Drawing thread, once a frame, before anything of the frame is drawn.</summary>
        internal static void OnFrame(Device device, Vector3D camera)
        {
            if (!_running || device == null)
                return;
            lock (Gate)
            {
                if (!_running)
                    return;
                try
                {
                    if (_device != null && !ReferenceEquals(_device, device))
                    {
                        // (The game has made its device anew. Nothing of the old one may be handed to the new one, not even a list of commands.)
                        End("the game made its graphics device anew", null);
                        return;
                    }

                    _device = device;
                    if (_from == default(Vector3D))
                        _from = camera;
                    _moved = Math.Max(_moved, Vector3D.Distance(_from, camera));
                    if (TestFailAt == _phase.ToString() && _phaseFrames == 1)
                        throw new InvalidOperationException("a made-up error");
                    Step(device, device.ImmediateContext);
                    _phaseFrames++;
                }
                catch (Exception ex)
                {
                    EndSafely("an error: " + ex.Message, device);
                }
            }
        }

        private static void Step(Device device, DeviceContext c)
        {
            double now = Now, here = now - _phaseBegan;
            if (TestCard != null)
            {
                KeyValuePair<long, CardGauge.Reading> made = TestCard();
                _pushed = made.Key;
                _card = made.Value;
            }
            else
                _pushed = GpuMemory.PushedNow(out _card);
            if (_pushed >= 0)
            {
                _spell.PushedLeast = Math.Min(_spell.PushedLeast, _pushed);
                _spell.PushedMost = Math.Max(_spell.PushedMost, _pushed);
                _spell.RoomLeast = Math.Min(_spell.RoomLeast, _card.Room);
                _spell.RoomMost = Math.Max(_spell.RoomMost, _card.Room);
            }

            if (_recording && !PerfTrace.On)
            {
                End("the recording was stopped", c);
                return;
            }

            if (now - _began > LongestS)
            {
                End("the time was up", c);
                return;
            }

            // While both are held: a slice the game has changed goes to the one not in use as well, and nobody else may have put another there.
            if (_remake != null)
            {
                if (!_remake.Holds)
                {
                    _notes.Add(_remaking + ": the game made its own anew meanwhile; ours was let go.");
                    _tiny?.Dispose();
                    _tiny = null;
                    _remake.Drop(c);
                    _remake = null;
                    Go(Phase.Choose);
                    return;
                }

                if (_phase != Phase.Copy)
                    _remake.Copy(c);
                if (_pushed > _pushedBefore + GpuMemory.PushedOut.Much || (_phase == Phase.Copy && _card.Room < Beside / 4))
                {
                    GiveUp(c, "making it anew pushed other data out (" + Size(Math.Max(0, _pushed - _pushedBefore)) + " more, " + Size(_card.Room) + " of room left)");
                    return;
                }
            }

            switch (_phase)
            {
                case Phase.Before:
                    if (here < BeforeS || !TinyTest.Ready)
                        return;
                    Mark("small test");
                    _spell = new Spell();       // (the small tests are not to be in anybody's time)
                    _tiny = new TinyTest(device, Looked(true));
                    Go(Phase.Look);
                    return;

                case Phase.Look:
                case Phase.LookAgain:
                    if (!Answered(c, here))
                        return;
                    // (What is out now, by the last look: one that came back by itself is not made anew.)
                    _todo.Clear();
                    foreach (Seen one in OutNow())
                        if (!_remade.Contains(one.Name))
                            _todo.Enqueue(one.Name);
                    if (_todo.Count > 0 || _remade.Count > 0)
                    {
                        Go(Phase.Choose);
                        return;
                    }

                    if (_phase == Phase.Look)
                    {
                        End(null, c);
                        return;
                    }

                    _cameBack = true;
                    Mark("back by itself");
                    Watch("after making room");
                    Go(Phase.After);
                    return;

                case Phase.Wait:
                    if (here < WaitS)
                        return;
                    Mark("small test again");
                    _spell = new Spell();
                    _tiny = new TinyTest(device, Looked(false));
                    Go(Phase.LookAgain);
                    return;

                case Phase.Choose:
                    Choose(device, c);
                    return;

                case Phase.Copy:
                    if (!_remake.Copy(c))
                        return;
                    _remake.AskSame(c);
                    Go(Phase.Compare);
                    return;

                case Phase.Compare:
                    bool? same = _remake.Same(c);
                    if (same == null)
                    {
                        if (here > 3.0)
                            GiveUp(c, "the card did not answer whether the copy is right");
                        return;
                    }

                    if (same == false)
                    {
                        GiveUp(c, "the copy was not the same");
                        return;
                    }

                    _tiny = new TinyTest(device, new List<TinyTest.Look> { new TinyTest.Look { Name = _remaking, View = _remake.NewView } });
                    Go(Phase.TryNew);
                    return;

                case Phase.TryNew:
                case Phase.ProofLook:
                    if (!_tiny.Step(c) && here < 3.0)
                        return;
                    _newTook = Measured(_remaking, _tiny.Took(0));
                    _tiny.Dispose();
                    _tiny = null;
                    if (double.IsNaN(_newTook) || _newTook > TinyTest.Out)
                    {
                        _landedOut = !double.IsNaN(_newTook);
                        GiveUp(c, _landedOut ? "the new one lies in the PC's memory as well (small test " + Num(_newTook, "0.000") + " ms)" : "the card did not answer for the new one");
                        return;
                    }

                    if (_phase == Phase.TryNew)
                    {
                        // (Owed since a moment ago, if the game changed a slice: next frame.)
                        if (!_remake.Copy(c))
                            _remake.Copy(c, int.MaxValue);
                        _remake.Put();
                        _wasNew = true;
                        Mark(_remaking + " made anew");
                        Watch(_remaking + " made anew");
                        Go(Phase.Proof);
                        return;
                    }

                    int others = _remake.Keep();
                    _notes.Add(_remaking + ": made anew and kept (" + _remake.Copied + " slices copied, " + _remake.Again + " of them twice; small test " + Num(_newTook, "0.000") + " ms" + (others > 0 ? "; something else still held the old one" : "") + ").");
                    _remade.Add(_remaking);
                    _remake = null;
                    Go(Phase.Choose);
                    return;

                case Phase.Proof:
                    if (here < ProofS || _phaseFrames < ProofFrames)
                        return;
                    _tiny = new TinyTest(device, new List<TinyTest.Look> { new TinyTest.Look { Name = _remaking, View = _remake.NewView } });
                    Go(Phase.ProofLook);
                    return;

                case Phase.After:
                    if (here >= AfterS)
                        End(null, c);
                    return;
            }
        }

        // The next array that is out, if there is room for it; if there is none, room is made, once.
        private static void Choose(Device device, DeviceContext c)
        {
            while (_todo.Count > 0)
            {
                string name = _todo.Peek();
                GroundArrays.Slot slot = Arrays().Find(s => s.Says == name);
                if (slot == null || !GroundArrays.CanRemake || _pushed < 0)
                {
                    _todo.Dequeue();
                    _notes.Add(name + ": not made anew; " + (slot == null ? "it is not there any more." : _pushed < 0 ? "how full the card is cannot be read here." : "the game is not as expected."));
                    continue;
                }

                if (_card.Room < slot.Bytes + Beside)
                {
                    if (!_lowered && GameTextures.Now > 0)
                    {
                        _lowered = true;
                        long was = GameTextures.Now;
                        GameTextures.TestLess(LowerBy);
                        _notes.Add("Too little room (" + Size(_card.Room) + "; " + Size(slot.Bytes + Beside) + " needed): the game's texture memory was lowered from " + Size(was) + " to " + Size(GameTextures.Now) + " for the test.");
                        Mark("game textures lowered");
                        Watch("waiting, 2 GB less for the game's textures");
                        Go(Phase.Wait);
                        return;
                    }

                    _todo.Dequeue();
                    _noRoom = true;
                    _notes.Add(name + ": not made anew; there is room for " + Size(_card.Room) + " and " + Size(slot.Bytes + Beside) + " is needed.");
                    continue;
                }

                // (Not begun if the time left does not hold it, its proof and something of the measuring after.)
                if (Now - _began > LongestS - ProofS - 15.0)
                {
                    _todo.Dequeue();
                    _notes.Add(name + ": not made anew; no time was left.");
                    continue;
                }

                _todo.Dequeue();
                _remaking = name;
                _pushedBefore = _pushed;
                _spell = new Spell();
                _remake = new GroundArrays.Remake(device, slot);
                Go(Phase.Copy);
                return;
            }

            if (_remade.Count == 0)
            {
                End(null, c);
                return;
            }

            Mark("after");
            Watch("after");
            Go(Phase.After);
        }

        // The array being made is let go, the old one is in its place. No other is tried: what went wrong with this one would with the next.
        private static void GiveUp(DeviceContext c, string why)
        {
            _todo.Clear();
            _tiny?.Dispose();
            _tiny = null;
            _remake.Drop(c);
            _remake = null;
            _notes.Add(_remaking + ": not kept, the old one is back; " + why + ".");
            _spell = new Spell();
            Go(Phase.Choose);
        }

        private static List<GroundArrays.Slot> Arrays() => TestArrays != null ? TestArrays() : GroundArrays.Now();

        private static List<TinyTest.Look> Looked(bool all)
        {
            var looks = new List<TinyTest.Look>();
            foreach (GroundArrays.Slot slot in Arrays())
                looks.Add(new TinyTest.Look { Name = slot.Says, Texture = slot.Texture });
            if (looks.Count == 0)
                _notes.Add("The ground's textures were not found.");
            if (all)
            {
                foreach (KeyValuePair<string, Resource> one in GroundArrays.Others(6, 12))
                    looks.Add(new TinyTest.Look { Name = one.Key, Texture = one.Value });
                foreach (KeyValuePair<string, Resource> one in GpuMemory.Largest(12, 16L << 20))
                    looks.Add(new TinyTest.Look { Name = "ours: " + one.Key, Texture = one.Value });
            }
            else
                foreach (Seen one in _seen)
                    if (one.Out && !looks.Exists(l => l.Name == one.Name))
                    {
                        // (Found afresh by its name: the game may have let the texture go since.)
                        foreach (KeyValuePair<string, Resource> now in GroundArrays.Others(6, 40))
                            if (now.Key == one.Name && !looks.Exists(l => l.Name == one.Name))
                                looks.Add(new TinyTest.Look { Name = now.Key, Texture = now.Value });
                    }

            return looks;
        }

        // The small tests' answers are in (or too long in coming): written down. True when done.
        private static bool Answered(DeviceContext c, double here)
        {
            if (!_tiny.Step(c) && here < 5.0)
                return false;
            foreach (Seen one in _seen)
                one.Out = false;
            for (int n = 0; n < _tiny.Looks.Count; n++)
            {
                TinyTest.Look look = _tiny.Looks[n];
                Seen seen = _seen.Find(s => s.Name == look.Name);
                if (seen == null)
                    _seen.Add(seen = new Seen { Name = look.Name });
                seen.Bytes = look.Bytes;
                double took = Measured(look.Name, _tiny.Took(n));
                seen.Took.Add(took);
                seen.Out = took > TinyTest.Out;
            }

            _tiny.Dispose();
            _tiny = null;
            return true;
        }

        private static double Measured(string name, double took) => TestTiny != null ? TestTiny(name, took) : took;

        // The ground arrays that are out, as last looked at.
        private static List<Seen> OutNow()
        {
            var found = new List<Seen>();
            foreach (GroundArrays.Slot slot in Arrays())
                if (_seen.Find(s => s.Name == slot.Says && s.Out) is Seen one)
                    found.Add(one);
            return found;
        }

        private static void Mark(string what) => PerfTrace.Put("mark", "memory test: " + what);

        /// <summary>Game thread, every update: ends a test that has no world any more, or no frames.</summary>
        internal static void Update(bool inWorld)
        {
            if (!_running)
                return;
            if (!inWorld)
                Ask("the world was left");
            else if (Now - _began > LongestS + 5.0)
                Ask("nothing was drawn");
        }

        private static double _asked;

        // Ends it on the drawing thread, which goes on taking such requests when no world is drawn.
        private static void Ask(string why)
        {
            if (Now - _asked < 1.0)
                return;
            _asked = Now;
            if (!GroundArrays.OnDrawingThread(() => EndNow(why)))
                EndHere(why);
        }

        // Drawing thread, from the game's own list of things to do there, which catches nothing: no error may leave this.
        private static void EndNow(string why)
        {
            lock (Gate)
                if (_running)
                    EndSafely(why, _device);
        }

        // Any other thread. An array that is being made anew is never touched from here, not even let go: the drawing thread may be reading
        // its view at this very moment. (There is none if the drawing thread cannot be asked: GroundArrays.CanRemake.)
        private static void EndHere(string why)
        {
            if (!Monitor.TryEnter(Gate, 1000))
                return;
            try
            {
                if (_running && _remake == null)
                    EndSafely(why, null);
            }
            finally
            {
                Monitor.Exit(Gate);
            }
        }

        // Gate held.
        private static void EndSafely(string why, Device device)
        {
            DeviceContext c = null;
            try
            {
                c = device == null || device.IsDisposed ? null : device.ImmediateContext;
            }
            catch
            {
                // (A device that is no more: an array in place is then no longer the game's either, and is only let go.)
            }

            try
            {
                End(why, c);
            }
            catch (Exception ex)
            {
                try { Plugin.Log("Memory test: ended with an error: " + ex); } catch { }
            }
        }

        /// <summary>
        /// Before the plugin is unloaded, its patches still in place: the test ends and what it began is put back, on the drawing
        /// thread. If that does not come round within a second, an array that is in the making is left to it: what was asked stays in the
        /// game's list and is done when it does, also after the unload (GroundArrays.Remake.Drop knows that its hook is then gone).
        /// Everything else ends here.
        /// </summary>
        internal static void Unload(string why)
        {
            if (!_running)
                return;
            using (var done = new ManualResetEventSlim())
            {
                if (GroundArrays.OnDrawingThread(() => { EndNow(why); try { done.Set(); } catch (ObjectDisposedException) { } }))
                    done.Wait(1000);
            }

            EndHere(why);
        }

        // Gate held. `early`: what cut it short, or null when it went its whole way.
        private static void End(string early, DeviceContext c)
        {
            _running = false;
            _device = null;
            try
            {
                _tiny?.Dispose();
            }
            catch
            {
            }

            _tiny = null;
            if (_remake != null)
            {
                bool shown = _remake.InPlace;
                try
                {
                    _remake.Drop(c);
                    _notes.Add(_remaking + ": not proven yet when the test ended; the old one is " + (shown ? "back." : "still in its place."));
                }
                catch (Exception ex)
                {
                    _notes.Add(_remaking + ": could not be put back (" + ex.Message + ").");
                }

                _remake = null;
            }

            if (_lowered)
                GameTextures.TestLess(0);
            if (_recording)
            {
                string flight = PerfTrace.On ? PerfTrace.Stop("memory test ended") : null;
                if (flight != null)
                    _notes.Add(flight);
                _recording = false;
            }

            List<string> said;
            string table;
            try
            {
                said = Verdict(early);
                table = Table(early, said);
            }
            catch (Exception ex)
            {
                table = "The memory test ended" + (early == null ? "" : " early: " + early) + ". Its table could not be put together: " + ex;
                said = new List<string> { "The memory test ended" + (early == null ? "" : " early: " + early) + ". What it found could not be put into words." };
            }

            string folder = TestFolder ?? Path.Combine(DataFolder.Weather, "perf");
            string name = "memory-test-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, name), table, new UTF8Encoding(false));
                    said.Add("Table: WeatherSurfaces\\perf\\" + name);
                    _file = Path.Combine(folder, name);
                }
                catch (Exception ex)
                {
                    said.Add("The table could not be saved: " + ex.Message);
                }

                foreach (string line in said)
                    PerfTrace.Say(line);
                try { Plugin.Log("Memory test: " + string.Join(" ", said.ToArray())); } catch { }
            });
        }

        /// <summary>For the checks: the table of the last test, once written.</summary>
        internal static string LastFile => _file;

        // ---- what it found, in words -------------------------------------------------------------------------------------

        private static List<string> Verdict(string early)
        {
            var said = new List<string>();
            Spell before = _spells[0], after = _spells.Find(s => s.Name.StartsWith("after", StringComparison.Ordinal) && s.Ground.Count > 0);
            string ground = double.IsNaN(before.Ms) ? "The time of the ground could not be read." : "The ground took " + Num(before.Ms, "0.0") + " ms a frame.";
            if (early != null)
                said.Add("The memory test ended early: " + early + "." + (_wasNew || _lowered ? " What it had not proven was put back." : " Nothing was changed.")
                    + (_remade.Count > 0 ? " Made anew and kept: " + Few(_remade) + "." : ""));
            string push = before.PushedMost < 0 ? "How much was pushed out of the card could not be read." : before.PushedMost > GpuMemory.PushedOut.Much
                ? "Up to " + Size(before.PushedMost) + " of the game's data was pushed out of the card." : "Next to nothing was pushed out of the card (" + Size(before.PushedMost) + ").";
            said.Add("Memory test. " + ground + " " + push + (before.RoomMost >= 0 ? " Room on the card: " + Size(before.RoomLeast) + "." : ""));
            if (_seen.Count == 0)
                return said;

            var ours = new List<string>();
            var others = new List<string>();
            foreach (Seen one in _seen)
                if (one.Took.Count > 0 && one.Took[0] > TinyTest.Out)
                    (IsGround(one.Name) ? ours : others).Add(one.Name);
            if (ours.Count == 0)
            {
                bool any = _seen.Exists(s => IsGround(s.Name) && s.Took.Count > 0 && !double.IsNaN(s.Took[0]));
                said.Add(!any ? "The ground's textures could not be tested." : others.Count > 0
                    ? "The ground's textures are where they should be, but these are not: " + Few(others) + ". Send the table on: it says where to look."
                    : "The ground's textures and the other large ones are all where they should be." + (before.PushedMost > GpuMemory.PushedOut.Much ? " Something smaller was pushed out." : " If it is slow now, it is not for this."));
                return said;
            }

            said.Add("Pushed out of the card: " + Few(ours) + (others.Count > 0 ? ", and beside them " + Few(others) : "") + ". The card reads " + (ours.Count + others.Count > 1 ? "them" : "it") + " from the PC's memory, ten times as slowly.");
            if (early != null)
                return said;
            string times = after == null || double.IsNaN(after.Ms) || double.IsNaN(before.Ms) ? null : Num(before.Ms, "0.0") + " to " + Num(after.Ms, "0.0") + " ms";
            bool fell = times != null && before.Ms - after.Ms > Math.Max(0.5, before.Ms * 0.2);
            if (_cameBack)
                said.Add("They came back by themselves within " + Num(WaitS, "0") + " s once the game's textures were given 2 GB less. The ground went from " + (times ?? "?") + ". So room is the cure: set \"" + GameTextures.Label + "\" on the PERFORMANCE page lower.");
            else if (_remade.Count > 0)
                said.Add("Made anew: " + Few(_remade) + ". " + (times == null ? "The ground's time after it could not be read." : fell
                    ? "The ground went from " + times + ": this is the cause, and making them anew cures it."
                    : "The ground's time hardly changed (" + times + "): making them anew does not cure it."));
            else if (_landedOut)
                said.Add("A new copy landed in the PC's memory as well, so the old one was kept. Making them anew does not help while it is like this.");
            else if (_noRoom)
                said.Add("There was not enough room on the card to make them anew" + (_lowered ? ", not even with 2 GB less for the game's textures" : "") + ". Nothing was changed.");
            else
                said.Add("They could not be made anew; the old ones are in their place. The table says why.");
            if (_lowered)
                said.Add("The game's texture memory is back at " + Size(GameTextures.Now) + "." + (_remade.Count > 0 ? " It may fill up again; \"" + GameTextures.Label + "\" on the PERFORMANCE page keeps it lower." : ""));
            if (_moved > 5.0)
                said.Add("You moved " + Num(_moved, "0") + " m meanwhile, so the times do not compare well.");
            return said;
        }

        private static bool IsGround(string name) => name.StartsWith("the ground's", StringComparison.Ordinal);

        private static string Few(List<string> names)
        {
            const int most = 4;
            return names.Count <= most ? string.Join(", ", names.ToArray()) : string.Join(", ", names.GetRange(0, most).ToArray()) + " and " + (names.Count - most) + " more";
        }

        private static string Table(string early, List<string> said)
        {
            var text = new StringBuilder();
            text.AppendLine("Weather Surfaces memory test, " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC, build " + (Plugin.BuildStamp ?? "offline"));
            text.AppendLine(early == null ? "Went its whole way, " + Num(Now - _began, "0") + " s." : "Ended early after " + Num(Now - _began, "0") + " s: " + early + ".");
            text.AppendLine();
            foreach (string line in said)
                text.AppendLine(line);
            text.AppendLine();
            text.AppendLine("THE GROUND'S TIME (ms on the card, \"legacy geometry and materials\": the ground and the older objects)");
            text.AppendLine("  median   least    most  frames   pushed out (MB)      room on the card (MB)");
            foreach (Spell s in _spells)
            {
                var sorted = new List<double>(s.Ground);
                sorted.Sort();
                text.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,6}  {1,6}  {2,6}  {3,6}   {4,-18}   {5,-18}   {6}", Num(s.Ms, "0.00"), sorted.Count == 0 ? "-" : Num(sorted[0], "0.00"),
                    sorted.Count == 0 ? "-" : Num(sorted[sorted.Count - 1], "0.00"), sorted.Count, s.PushedMost < 0 ? "not read" : Mb(s.PushedLeast) + " to " + Mb(s.PushedMost), s.RoomMost < 0 ? "not read" : Mb(s.RoomLeast) + " to " + Mb(s.RoomMost), s.Name));
            }

            text.AppendLine();
            text.AppendLine("THE SMALL TEST (131,072 reads at random places; over " + Num(TinyTest.Out, "0.00") + " ms: it lies in the PC's memory)");
            text.AppendLine("      MB   first ms   again ms");
            foreach (Seen s in _seen)
                text.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,6}   {1,8}   {2,8}   {3}{4}", Mb(s.Bytes), Num(s.Took[0], "0.000"), s.Took.Count > 1 ? Num(s.Took[s.Took.Count - 1], "0.000") : "", s.Name, s.Took[0] > TinyTest.Out ? "   PUSHED OUT" : ""));
            text.AppendLine();
            text.AppendLine("WHAT WAS DONE");
            foreach (string note in _notes)
                text.AppendLine("  " + note);
            text.AppendLine("  Moved at most " + Num(_moved, "0.0") + " m from where it began.");
            text.AppendLine("  " + GameTextures.Label + ": " + Size(GameTextures.Now) + " now, the game's own value " + Size(GameTextures.Own) + ".");
            text.AppendLine("  PERFORMANCE page: " + (PerfPage.Stands() ?? "full quality"));
            return text.ToString();
        }

        private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0", CultureInfo.InvariantCulture);
        private static string Size(long bytes) => GpuMemory.Size(bytes);
        private static string Num(double value, string form) => double.IsNaN(value) ? "-" : value.ToString(form, CultureInfo.InvariantCulture);

        internal static double Median(List<double> of)
        {
            if (of.Count == 0)
                return double.NaN;
            var sorted = new List<double>(of);
            sorted.Sort();
            return sorted[sorted.Count / 2];
        }
    }
}
