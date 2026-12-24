using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Sandbox.Graphics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// When the notice is on the screen, worked out from what each piece of shader work says of itself. Nothing of the game is
    /// used here, so that tools\notice-check.ps1 can run it by itself, on a clock of its own.
    ///
    /// A piece of work is shown once it has gone on for a moment (so that work over in an instant never flashes), stays until
    /// a little after the last of it has ended (so that the notice does not blink between one step and the next), and is given
    /// up on if it has made no progress for too long, or has gone on for too long altogether: the notice can never stay for ever.
    /// </summary>
    internal sealed class NoticeMachine
    {
        /// <summary>What one piece of work says: whether it is going on, and how far it has got if it can count.</summary>
        internal struct Work
        {
            public bool Busy;
            public int Done, Total;

            /// <summary>Shown at once, without the moment's wait: the game is about to stand still, and the picture it stands still on is to carry the notice.</summary>
            public bool AtOnce;
        }

        public const double ShowAfter = 0.4;        // seconds of work before the notice comes up
        public const double Linger = 0.75;          // seconds it stays after the last work ended
        public const double Stall = 300.0;          // seconds without any progress before a piece of work is given up on (one terrain shader of the overlay check took 91 s on a busy machine)
        public const double Longest = 1800.0;       // seconds one piece of work may be shown for, whatever it says (the whole overlay check took 493 s beside the running game)
        public const double DotStep = 0.5;          // seconds between one dot and the next

        private struct Kept
        {
            public bool Was, GivenUp;
            public double Since, Changed;
            public int Done, Total;
        }

        private Kept[] _kept = new Kept[0];
        private bool _shown;
        private double _shownSince, _lastLive;

        public bool Shown => _shown;

        /// <summary>How many dots (0 to 3) and which count (total 0 when none is known) the notice has now. False when it is not on the screen.</summary>
        public bool Step(double now, Work[] works, out int dots, out int done, out int total)
        {
            if (_kept.Length != works.Length)
                _kept = new Kept[works.Length];

            bool live = false, ripe = false;
            done = total = 0;
            for (int n = 0; n < works.Length; n++)
            {
                Work work = works[n];
                if (!work.Busy)
                {
                    _kept[n] = default(Kept);       // (ended: whatever was given up on may be shown again the next time it starts)
                    continue;
                }

                if (!_kept[n].Was)
                    _kept[n] = new Kept { Was = true, Since = now, Changed = now, Done = work.Done, Total = work.Total };
                else if (work.Done != _kept[n].Done || work.Total != _kept[n].Total)
                {
                    _kept[n].Changed = now;
                    _kept[n].Done = work.Done;
                    _kept[n].Total = work.Total;
                }

                if (now < _kept[n].Since)
                    _kept[n].Since = _kept[n].Changed = now;        // (a clock that went backwards must not hold anything up)
                if (now - _kept[n].Changed > Stall || now - _kept[n].Since > Longest)
                    _kept[n].GivenUp = true;
                if (_kept[n].GivenUp)
                    continue;

                live = true;
                if (work.AtOnce || now - _kept[n].Since >= ShowAfter)
                    ripe = true;
                if (total == 0 && work.Total >= 2)
                {
                    total = work.Total;
                    done = Math.Max(0, Math.Min(work.Done, work.Total));
                }
            }

            if (live)
                _lastLive = now;
            if (!_shown && ripe)
            {
                _shown = true;
                _shownSince = now;
            }
            else if (_shown && !live && (now - _lastLive >= Linger || now < _lastLive))
                _shown = false;

            dots = 0;
            if (!_shown)
            {
                done = total = 0;
                return false;
            }

            double shownFor = Math.Max(0.0, now - _shownSince);
            dots = (int)(Math.Floor(shownFor / DotStep) % 4.0);
            return true;
        }

        /// <summary>Work that only counts how many it has begun and ended since the plugin was loaded: how far the stretch going on now has got.</summary>
        internal struct Stretch
        {
            private int _from;

            public Work Of(int begun, int ended)
            {
                if (begun == ended)
                {
                    _from = ended;
                    return default(Work);
                }

                return new Work { Busy = true, Done = ended - _from, Total = begun - _from };
            }
        }

        /// <summary>
        /// The game building its shaders again after it was asked to. Nothing says when that is over, but every shader it builds goes
        /// through its compiler, which is watched: it is over when the compiler has been asked since and has then been quiet for a moment.
        /// If the compiler is never heard of, it is taken to be over after a few seconds. Times are in seconds, negative for never.
        /// </summary>
        internal struct Reload
        {
            public const double Quiet = 1.5, Unheard = 8.0, AtMost = 150.0;
            private double _asked;
            private bool _going;

            public void Ask(double now)
            {
                _asked = now;
                _going = true;
            }

            public bool Going(double now, double lastCompile)
            {
                if (!_going)
                    return false;
                double since = now - _asked;
                bool heard = lastCompile >= _asked;
                if (since < 0.0 || since >= AtMost || (heard ? now - lastCompile >= Quiet : since >= Unheard))
                    _going = false;
                return _going;
            }
        }

        /// <summary>
        /// The game's compiler at work outside a reload: a shader it has been at for a quarter of a second is one it is really building
        /// (one it already has takes it a few thousandths), and so was one that took half a second. One that never comes back is forgotten after a minute.
        /// </summary>
        internal static bool Compiling(double now, double lastStart, double lastEnd, double lastLongEnd)
        {
            bool inHand = lastStart >= 0.0 && lastStart > lastEnd && now - lastStart >= 0.25 && now - lastStart < 60.0;
            bool justLong = lastLongEnd >= 0.0 && now >= lastLongEnd && now - lastLongEnd < 0.75;
            return inHand || justLong;
        }

        /// <summary>The words on the screen.</summary>
        internal static string Text(int dots, int done, int total)
        {
            string text = ShaderNotice.Words;
            if (total >= 2)
                text += " (" + done.ToString(CultureInfo.InvariantCulture) + " of " + total.ToString(CultureInfo.InvariantCulture) + ")";
            return text + new string('.', Math.Max(0, Math.Min(3, dots)));
        }

        // ---- the check (tools\notice-check.ps1) ---------------------------------------------------------------------

        /// <summary>Runs the notice through every case on a clock of its own. One line for each case, "ok" or "FAILED" first.</summary>
        internal static string SelfCheck()
        {
            var said = new System.Text.StringBuilder();
            Action<string, bool, string> say = (name, good, what) => said.AppendLine((good ? "ok      " : "FAILED  ") + name + ": " + what);
            const double frame = 1.0 / 60.0;

            // 1. Nothing to do: never shown, for an hour.
            {
                var machine = new NoticeMachine();
                var works = new Work[6];
                bool ever = false;
                for (double t = 0; t < 3600.0; t += 0.25)
                    ever |= machine.Step(t, works, out _, out _, out _);
                say("idle", !ever, "shown in an hour of nothing: " + ever);
            }

            // 2. Work with a count: comes up after the wait, counts, dots go 0 1 2 3 0, gone soon after the end.
            {
                var machine = new NoticeMachine();
                var works = new Work[2];
                double up = -1, down = -1;
                string dotsSeen = "", counts = "";
                int lastDots = -1;
                bool wrongCount = false;
                for (int f = 0; f < 60 * 30; f++)
                {
                    double t = f * frame;
                    bool busy = t >= 1.0 && t < 11.0;
                    int at = (int)Math.Min(425, (t - 1.0) * 42.5);
                    works[0] = busy ? new Work { Busy = true, Done = at, Total = 425 } : default(Work);
                    bool shown = machine.Step(t, works, out int dots, out int done, out int total);
                    if (shown && up < 0) up = t;
                    if (!shown && up >= 0 && down < 0) down = t;
                    if (shown && dots != lastDots)
                    {
                        if (dotsSeen.Length < 9) dotsSeen += dots;
                        lastDots = dots;
                    }

                    if (shown && busy && (total != 425 || done != at)) wrongCount = true;
                    if (shown && f == 60 * 6) counts = Text(dots, done, total);
                }

                bool good = Math.Abs(up - 1.0 - ShowAfter) < 2 * frame && Math.Abs(down - 11.0 - Linger) < 2 * frame && dotsSeen == "012301230" && !wrongCount
                    && counts.StartsWith(ShaderNotice.Words + " (212 of 425)", StringComparison.Ordinal);
                say("start, progress, end", good, "up at " + F(up) + " s (work from 1.0), down at " + F(down) + " s (work to 11.0), dots " + dotsSeen + ", at 6 s \"" + counts + "\"");
            }

            // 3. Work over in an instant (shorter than the wait): never shown. And the same asked for at once: shown from its first frame.
            {
                var machine = new NoticeMachine();
                var works = new Work[1];
                bool ever = false;
                for (int f = 0; f < 600; f++)
                {
                    double t = f * frame;
                    works[0] = new Work { Busy = t >= 1.0 && t < 1.3 };
                    ever |= machine.Step(t, works, out _, out _, out _);
                }

                var second = new NoticeMachine();
                works[0] = new Work { Busy = true, AtOnce = true };
                bool first = second.Step(5.0, works, out int firstDots, out _, out int noTotal);
                say("short work, and work shown at once", !ever && first && firstDots == 0 && noTotal == 0, "0.3 s of work shown: " + ever + "; at-once work shown on its first frame: " + first);
            }

            // 4. Error: the work stops without ever reaching its count. Gone as after any end.
            {
                var machine = new NoticeMachine();
                var works = new Work[1];
                double down = -1;
                bool was = false;
                for (int f = 0; f < 60 * 20; f++)
                {
                    double t = f * frame;
                    works[0] = t < 5.0 ? new Work { Busy = true, Done = 3, Total = 27 } : default(Work);
                    bool shown = machine.Step(t, works, out _, out _, out _);
                    was |= shown;
                    if (was && !shown && down < 0) down = t;
                }

                say("end on error", was && Math.Abs(down - 5.0 - Linger) < 2 * frame && !machine.Shown, "work stopped at 3 of 27 at 5.0 s, down at " + F(down) + " s");
            }

            // 5. Timeouts: work that says it is busy for ever. Without progress it is given up after Stall; with progress, after Longest. It may be shown again once it has ended and begun afresh.
            {
                var machine = new NoticeMachine();
                var works = new Work[1];
                double stalled = -1, longest = -1;
                for (double t = 0; t < Longest + 200.0; t += 0.1)
                {
                    works[0] = new Work { Busy = true, Done = 5, Total = 10 };
                    if (!machine.Step(t, works, out _, out _, out _) && t > 1.0 && stalled < 0) stalled = t;
                }

                bool stays = !machine.Shown;
                works[0] = default(Work);
                machine.Step(Longest + 200.0, works, out _, out _, out _);
                works[0] = new Work { Busy = true };
                machine.Step(Longest + 201.0, works, out _, out _, out _);
                bool again = machine.Step(Longest + 202.0, works, out _, out _, out _);

                var moving = new NoticeMachine();
                for (double t = 0; t < Longest + 200.0; t += 0.1)
                {
                    works[0] = new Work { Busy = true, Done = (int)t, Total = 100000 };
                    if (!moving.Step(t, works, out _, out _, out _) && t > 1.0 && longest < 0) longest = t;
                }

                bool good = Math.Abs(stalled - Stall - Linger) < 0.5 && stays && again && Math.Abs(longest - Longest - Linger) < 0.5 && !moving.Shown;
                say("timeout", good, "stuck work given up at " + F(stalled) + " s and stayed down: " + stays + "; shown again after a fresh start: " + again + "; endless work given up at " + F(longest) + " s");
            }

            // 6. One step after another with no gap, then a reload: one unbroken notice, the count of whichever step is going on.
            {
                var machine = new NoticeMachine();
                var works = new Work[4];
                var reload = new Reload();
                int breaks = 0;
                bool was = false, asked = false;
                double down = -1;
                string counts = "";
                for (int f = 0; f < 60 * 60; f++)
                {
                    double t = f * frame;
                    works[0] = t < 10.0 ? new Work { Busy = true, Done = (int)(t * 2.7), Total = 27 } : default(Work);
                    works[1] = t >= 10.0 && t < 20.0 ? new Work { Busy = true, Done = (int)((t - 10.0) * 42.5), Total = 425 } : default(Work);
                    if (t >= 20.0 && !asked)
                    {
                        asked = true;
                        reload.Ask(t);
                    }

                    // (The game builds from 20.2 to 27.0 s, a shader every tenth of a second.)
                    double lastCompile = t < 20.2 ? 3.0 : Math.Min(27.0, Math.Floor(t * 10.0) / 10.0);
                    works[3] = new Work { Busy = reload.Going(t, lastCompile), AtOnce = true };
                    bool shown = machine.Step(t, works, out int dots, out int done, out int total);
                    if (was && !shown) breaks++;
                    if (was && !shown && down < 0) down = t;
                    was = shown;
                    if (f == 60 * 5 || f == 60 * 15 || f == 60 * 24) counts += "[" + Text(0, done, total).Substring(ShaderNotice.Words.Length).Trim() + "]";
                }

                bool good = breaks == 1 && Math.Abs(down - 27.0 - Reload.Quiet - Linger) < 0.2 && counts == "[(13 of 27)][(212 of 425)][]";
                say("check, cache, reload in a row", good, "came down " + breaks + " time(s), at " + F(down) + " s (the game's last shader at 27.0); counts " + counts);
            }

            // 7. A reload the compiler is never heard of in, and one that never ends: both over by themselves.
            {
                var reload = new Reload();
                reload.Ask(100.0);
                double unheard = -1, endless = -1;
                for (double t = 100.0; t < 400.0; t += 0.05)
                    if (!reload.Going(t, 50.0) && unheard < 0) unheard = t - 100.0;
                reload.Ask(100.0);
                for (double t = 100.0; t < 400.0; t += 0.05)
                    if (!reload.Going(t, t) && endless < 0) endless = t - 100.0;
                var none = new Reload();
                bool idle = !none.Going(5.0, 4.0);
                say("reload unheard and reload without end", Math.Abs(unheard - Reload.Unheard) < 0.1 && Math.Abs(endless - Reload.AtMost) < 0.1 && idle,
                    "over after " + F(unheard) + " s unheard, after " + F(endless) + " s of compiling without end; never asked: " + (idle ? "not going" : "GOING"));
            }

            // 8. Hot reload: the new copy starts from nothing, whatever the old one was showing.
            {
                var old = new NoticeMachine();
                var works = new Work[1];
                works[0] = new Work { Busy = true, Done = 1, Total = 9 };
                old.Step(0.0, works, out _, out _, out _);
                bool oldShown = old.Step(1.0, works, out _, out _, out _);
                var fresh = new NoticeMachine();
                works[0] = default(Work);
                bool freshIdle = !fresh.Step(1.1, works, out _, out _, out _);
                works[0] = new Work { Busy = true, Done = 0, Total = 80 };
                fresh.Step(1.2, works, out _, out _, out _);
                bool freshShown = fresh.Step(1.25 + ShowAfter, works, out _, out _, out int total);
                say("hot reload", oldShown && freshIdle && freshShown && total == 80, "old copy showing: " + oldShown + "; new copy idle until its own work: " + freshIdle + ", then shown: " + freshShown);
            }

            // 9. The plugin's own shaders: counted from how many were begun and ended since loading, each stretch from nought.
            {
                var stretch = new Stretch();
                Work none = stretch.Of(0, 0);
                Work a = stretch.Of(30, 12);
                Work done = stretch.Of(30, 30);
                Work b = stretch.Of(33, 31);
                say("stretches", !none.Busy && a.Busy && a.Done == 12 && a.Total == 30 && !done.Busy && b.Busy && b.Done == 1 && b.Total == 3,
                    "first " + a.Done + " of " + a.Total + ", then idle: " + !done.Busy + ", second " + b.Done + " of " + b.Total);
            }

            // 10. The game's compiler outside a reload: one it already has (thousandths of a second) is nothing; one it is really building is.
            {
                bool quick = Compiling(10.0, 9.990, 9.995, -1.0);
                bool inHandEarly = Compiling(10.0, 9.9, 9.0, -1.0);
                bool inHand = Compiling(10.0, 9.5, 9.0, -1.0);
                bool justLong = Compiling(10.0, 8.0, 9.7, 9.7);
                bool longAgo = Compiling(10.0, 8.0, 9.0, 9.0);
                bool lost = Compiling(100.0, 30.0, 20.0, -1.0);
                say("game compiler", !quick && !inHandEarly && inHand && justLong && !longAgo && !lost,
                    "kept shader: " + quick + "; 0.1 s in hand: " + inHandEarly + "; 0.5 s in hand: " + inHand + "; long one just over: " + justLong + "; over a second ago: " + longAgo + "; never came back: " + lost);
            }

            // 11. A hitch: the notice is not stepped for ten seconds while the work goes on and ends. It is down within the linger of the next step.
            {
                var machine = new NoticeMachine();
                var works = new Work[1];
                works[0] = new Work { Busy = true };
                machine.Step(0.0, works, out _, out _, out _);
                bool up = machine.Step(1.0, works, out _, out _, out _);
                works[0] = default(Work);
                bool held = machine.Step(11.0, works, out _, out _, out _);
                bool down = !machine.Step(11.0 + frame, works, out _, out _, out _);
                bool back = !machine.Step(0.5, works, out _, out _, out _);       // (and a clock set back leaves nothing up)
                say("hitch", up && down && back, "up before the hitch: " + up + "; at the first step after it: " + (held ? "still up" : "down") + "; one frame on: " + (down ? "down" : "UP"));
            }

            // 12. The words.
            {
                string none = Text(0, 0, 0), three = Text(3, 0, 0), counted = Text(2, 7, 27), one = Text(1, 0, 1);
                bool good = none == ShaderNotice.Words && three == ShaderNotice.Words + "..." && counted == ShaderNotice.Words + " (7 of 27).." && one == ShaderNotice.Words + ".";
                say("words", good, "\"" + none + "\", \"" + three + "\", \"" + counted + "\"");
            }

            return said.ToString();
        }

        private static string F(double value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// The line "Dynamic Weather System: compiling shaders..." at the top of the screen, left of the game's own warnings in the right corner, while shaders are being built because of this
    /// plugin, so that whoever plays knows why the game is slow or stands still for a while after a world has loaded.
    ///
    /// What counts as building, and what says so:
    ///   the check of a new overlay against the game's shaders (ShaderInstaller, ShaderOverride.Validate: counted);
    ///   the filling of the game's shader cache that follows it (ShaderWarmup: counted);
    ///   the game building its shaders again (asked for in Plugin.cs; over when its compiler has been quiet for a moment);
    ///   the game's compiler really building a shader at any other time (ShaderMemo's patch on it times every call);
    ///   the plugin's own shaders, where their text has changed (ShaderBin: counted), and the graphics driver building them (ShaderBin.Meet).
    ///
    /// It is drawn after the game's own screens, with the game's own text drawing, on the game's thread: when nothing is being
    /// built that is a dozen numbers read and nothing drawn. While the game stands still the dots stand still with it.
    /// </summary>
    internal static class ShaderNotice
    {
        public const string Words = "Dynamic Weather System: compiling shaders";

        private const string Font = "White";
        private const float Scale = 0.6f;

        private static readonly NoticeMachine Machine = new NoticeMachine();
        private static readonly NoticeMachine.Work[] Works = new NoticeMachine.Work[6];
        private static NoticeMachine.Stretch _own;
        private static NoticeMachine.Reload _reload;
        private static bool _patched;
        private static int _drawn;              // how many times the notice has been put on the screen
        private static int _waitFrom = -1, _waited;

        // What was last drawn, so that nothing is put together again while it stays the same.
        private static int _textDone = -1, _textTotal = -1;
        private static readonly string[] Texts = new string[4];
        private static Vector2 _size;

        private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        private static double Seconds(long ticks)
        {
            return ticks <= 0 ? -1.0 : ticks / (double)Stopwatch.Frequency;
        }

        public static void Apply(Harmony harmony)
        {
            try
            {
                MethodInfo draw = AccessTools.Method(AccessTools.TypeByName("Sandbox.Graphics.GUI.MyDX9Gui"), "Draw");
                if (draw == null)
                {
                    Plugin.Log("The notice of shaders being compiled cannot be shown: the game's screen drawing was not found.");
                    return;
                }

                harmony.Patch(draw, postfix: new HarmonyMethod(typeof(ShaderNotice), nameof(AfterScreens)));
                _patched = true;
            }
            catch (Exception ex)
            {
                Plugin.Log("The notice of shaders being compiled cannot be shown: " + ex.Message);
            }
        }

        /// <summary>The game has just been asked, or is about to be asked, to build its shaders again.</summary>
        public static void GameReloadAsked()
        {
            _reload.Ask(Now);
        }

        /// <summary>
        /// Game thread, each update while a reload is being held back for it: true once the notice has been on the screen for a frame
        /// or two, so that the picture the game then stands still on carries it. True after twenty updates whatever happened, and at once where it cannot be drawn.
        /// </summary>
        public static bool SeenBeforeReload()
        {
            if (_waitFrom < 0)
            {
                _waitFrom = Volatile.Read(ref _drawn);
                _waited = 0;
                GameReloadAsked();
            }

            _waited++;
            if (_patched && _waited < 20 && Volatile.Read(ref _drawn) - _waitFrom < 2)
                return false;
            _waitFrom = -1;
            return true;
        }

        private static void AfterScreens()
        {
            try
            {
                if (OneTest.Running && !Hidden())
                    OneTest.Show();
                Draw();
            }
            catch
            {
                // (Whatever goes wrong with a line of text, the game's own drawing goes on.)
            }
        }

        private static void Draw()
        {
            double now = Now;
            Works[0] = ShaderInstaller.CheckRunning ? new NoticeMachine.Work { Busy = true, Done = ShaderOverride.CheckDone, Total = ShaderOverride.CheckTotal } : default(NoticeMachine.Work);
            Works[1] = ShaderInstaller.WarmRunning ? new NoticeMachine.Work { Busy = true, Done = ShaderWarmup.Done, Total = ShaderWarmup.Total } : default(NoticeMachine.Work);
            Works[2] = _own.Of(ShaderBin.Begun, ShaderBin.Ended);
            Works[3] = new NoticeMachine.Work { Busy = ShaderBin.Meeting > 0 };
            double lastStart = Seconds(ShaderMemo.LastStart), lastEnd = Seconds(ShaderMemo.LastEnd);
            Works[4] = new NoticeMachine.Work { Busy = _reload.Going(now, Math.Max(lastStart, lastEnd)), AtOnce = true };
            Works[5] = new NoticeMachine.Work { Busy = NoticeMachine.Compiling(now, lastStart, lastEnd, Seconds(ShaderMemo.LastLongEnd)) };

            if (!Machine.Step(now, Works, out int dots, out int done, out int total))
                return;
            if (Hidden())
                return;

            if (done != _textDone || total != _textTotal || Texts[0] == null)
            {
                _textDone = done;
                _textTotal = total;
                for (int n = 0; n < 4; n++)
                    Texts[n] = NoticeMachine.Text(n, done, total);
                _size = MyGuiManager.MeasureString(Font, Texts[3], Scale);       // (as wide as it gets, so that it does not move as the dots come and go)
            }

            // At the top, towards the right. The corner itself is the game's: its warnings ("Experimental mode", "Unsafe grids", a slow server) come up there
            // just after a world has loaded, in a box 441 by 124 of the game's 1600 by 1200, drawn at two thirds, 4 of 1080 in from the right edge
            // (MyGuiScreenHudSpace.DrawPerformanceWarning, and the same at the main menu). So the notice ends a little to the left of where that box begins.
            // Sizes are in the game's own measure for screens, which goes with the height of the picture: the same share of it at 1920x1080 and at 3840x2160.
            const float edge = 0.008f, padX = 0.006f, padY = 0.003f;
            const float gameWarning = 441f / 1600f / 1.5f + 4f / 1440f;
            var corner = new Vector2(MyGuiManager.GetMaxMouseCoord().X - gameWarning - edge, MyGuiManager.GetMinMouseCoord().Y + edge);
            var boxSize = new Vector2(_size.X + 2f * padX, _size.Y + 2f * padY);
            var boxAt = new Vector2(corner.X - boxSize.X, corner.Y);
            MyGuiManager.DrawRectangle(boxAt, boxSize, new Color(0, 0, 0, 150));
            MyGuiManager.DrawString(Font, Texts[dots], new Vector2(boxAt.X + padX, boxAt.Y + padY), Scale, new Color(230, 236, 242, 255));
            Interlocked.Increment(ref _drawn);
        }

        // Not in a picture taken by the test that runs by itself, and not while the player has the game's own display switched off.
        private static bool Hidden()
        {
            if (DataFolder.Given != null)
                return true;
            if (Sandbox.Game.World.MySession.Static == null)
                return false;
            return Sandbox.Game.Gui.MyHud.IsHudMinimal || Sandbox.Game.Gui.MyHud.MinimalHud || Sandbox.Game.Gui.MyHud.CutsceneHud;
        }
    }
}
