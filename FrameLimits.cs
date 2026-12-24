using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using VRage.Library.Utils;
using VRageRender;

namespace WeatherSurfaces
{
    /// <summary>
    /// What a frame waits for, while the test in the game runs (OneTest.cs). The game times its own drawing thread already: at the end of every
    /// frame it hands over how long it drew and how long it waited (MyRenderThread.RenderFrame, SetTimings). The wait is
    /// Present, where the drawing thread stands while the card is behind, then the frame cap and the window's events. Two
    /// clock reads of ours round Present tell the first from the rest. The game thread's time comes from the game too.
    ///
    /// Off, each hook is one read of whether the test runs. In its clean parts the figures go into memory laid out beforehand and nowhere else.
    /// </summary>
    internal static class FrameLimits
    {
        private static long _begun;
        private static double _present = double.NaN, _presentBefore = double.NaN, _stall;

        internal static bool Hooked { get; private set; }

        internal static void Apply(Harmony harmony)
        {
            Hooked = false;
            try
            {
                // (The render proxy calls these through an interface, so the compiler cannot have written them into their callers.)
                Type render = AccessTools.TypeByName("VRageRender.MyDX11Render");
                var present = render == null ? null : AccessTools.DeclaredMethod(render, "Present", Type.EmptyTypes);
                var timings = render == null ? null : AccessTools.DeclaredMethod(render, "SetTimings", new[] { typeof(MyTimeSpan), typeof(MyTimeSpan) });
                if (present == null || timings == null)
                    throw new MissingMethodException("VRageRender.MyDX11Render", present == null ? "Present" : "SetTimings");
                harmony.Patch(present, prefix: new HarmonyMethod(typeof(FrameLimits), nameof(BeforePresent)), postfix: new HarmonyMethod(typeof(FrameLimits), nameof(AfterPresent)));
                harmony.Patch(timings, postfix: new HarmonyMethod(typeof(FrameLimits), nameof(Timed)));
                Hooked = true;
            }
            catch (Exception ex)
            {
                Plugin.Log("What limits a frame will not be measured: " + ex.Message);
            }
        }

        private static void BeforePresent()
        {
            if (PerfTrace.Level == PerfTrace.Off)
            {
                _begun = 0;
                return;
            }

            // How long the first list handed over in this frame was held up by the card. The game forgets it in Present.
            try { _stall = MyRenderProxy.GetDrawCpuNOPGap().Milliseconds; }
            catch (Exception) { _stall = 0.0; }
            _begun = Stopwatch.GetTimestamp();
        }

        private static void AfterPresent()
        {
            if (_begun == 0)
            {
                _present = double.NaN;
                return;
            }

            _present = PerfTrace.Ms(Stopwatch.GetTimestamp() - _begun);
            _begun = 0;
        }

        // `drew`: this frame's drawing without the hold-up in it. `waited`: the hold-up, and all that lay between the last frame's drawing and this one's: the last Present, the cap, the window's events.
        private static void Timed(MyTimeSpan __0, MyTimeSpan __1)
        {
            if (PerfTrace.Level == PerfTrace.Off)
            {
                _presentBefore = double.NaN;
                return;
            }

            double before = _presentBefore;
            _presentBefore = _present;
            if (double.IsNaN(before))
                return;
            Put(__0.Milliseconds, before, _stall, __1.Milliseconds);
        }

        internal static void Put(double drew, double present, double stall, double waited)
        {
            double between = Math.Max(waited - stall - present, 0.0);
            if (PerfTrace.Level == PerfTrace.Clean)
            {
                OneTest.CleanLimits(drew, present, stall, between);
                return;
            }
            Cap(out float cap, out int vsync);
            PerfTrace.Put("limits", "draw_ms,present_ms,stall_ms,between_ms,cap_fps,vsync", drew, present, stall, between, cap, vsync);
        }

        /// <summary>The frame cap the game was given (0: none), and whether it waits for the screen.</summary>
        internal static void Cap(out float cap, out int vsync)
        {
            cap = 0f;
            vsync = 0;
            try
            {
                var thread = MyRenderProxy.RenderThread;
                if (thread != null)
                {
                    cap = thread.TargetFrameRate;
                    vsync = thread.CurrentSettings.VSync;
                }
            }
            catch (Exception) { }
        }

        /// <summary>Game thread, once an update: how long after the one before it, and how long that one took. The game has timed it already.</summary>
        internal static void Update(double intervalMs)
        {
            if (PerfTrace.Level == PerfTrace.Off)
                return;
            double busy = double.NaN, workers = double.NaN;
            bool held = false;
            try { Game(out busy, out workers, out held); }
            catch (Exception) { }
            if (PerfTrace.Level == PerfTrace.Clean)
                OneTest.CleanGame(intervalMs, busy, held);
            else
                PerfTrace.Put("game", "interval_ms,busy_ms,workers_ms,frames_wait_for_it", intervalMs, busy, workers, held ? 1 : 0);
        }

        // (By itself, so that a check outside the game never loads the game's own classes.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Game(out double busy, out double workers, out bool held)
        {
            var game = Sandbox.MySandboxGame.Static;
            busy = game == null ? double.NaN : game.FrameTimeTicks * 1000.0 / Stopwatch.Frequency;
            workers = game == null ? double.NaN : game.ThreadTime;
            held = Sandbox.MySandboxGame.IsRenderUpdateSyncEnabled;
        }
    }
}
