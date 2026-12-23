using System;
using HarmonyLib;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Input;
using VRage.Utils;
using VRageRender;

namespace WeatherSurfaces
{
    // The plugin's actual implementation ("the logic"). It is NOT the type the plugin loader instantiates - that is
    // BootstrapPlugin (HotReloadBootstrap.cs), which loads this assembly from bytes and drives Init/Update/Dispose
    // here, so a rebuilt copy can be swapped in while the game runs. The bootstrap binds to this class BY NAME:
    // keep the type name, the three lifecycle methods, and the static hot-reload members below stable.
    public sealed class Plugin : IDisposable
    {
        public const string HarmonyId = "pete.weather-surfaces";

        private Harmony _harmony;
        private bool _reloadPending;
        private bool _disposed;

        // ---- hot-reload contract (set / read by BootstrapPlugin through reflection) -------------------------------
        private static bool _hotReloadRequested;
        private static bool _unloadingForReload;

        /// <summary>True when this copy was started by the bootstrap from the swappable logic DLL.</summary>
        public static bool HostedByBootstrap { get; set; }

        /// <summary>Build time of the DLL this copy was loaded from.</summary>
        public static string BuildStamp { get; set; }

        /// <summary>How many times the logic has been (re)loaded this game run; 1 = first load.</summary>
        public static int LoadGeneration { get; set; }

        public static void RequestHotReload()
        {
            Diag.Mark("plugin: hot reload requested");
            _hotReloadRequested = true;
        }

        public static bool ConsumeHotReloadRequest()
        {
            if (!_hotReloadRequested)
                return false;

            _hotReloadRequested = false;
            _unloadingForReload = true;
            return true;
        }

        public void Init(object gameInstance)
        {
            Log("Loading (build " + (BuildStamp ?? "?") + ", load #" + LoadGeneration + ").");

            try
            {
                Settings.Load();
                Diag.Start();
                Diag.Mark("plugin: loaded (load #" + LoadGeneration + ")");

                // After a hot reload: what the copy before this one left to be gone on from (ReloadRecord.cs). Each
                // owner takes up its own. The weather model takes its own when it finds its planet (WeatherMap.Begin).
                ReloadRecord.Arrive();
                Faults.Arrive();
                WorldStore.Arrive();
                Planets.Arrive();
                Sky.Arrive();
                Visor.Arrive();
                GroundRecord.Arrive();
                Scene.Arrive();
                ShaderInstaller.Arrive();

                _harmony = new Harmony(HarmonyId);
                FrameFeed.Apply(_harmony);
                ShelterFeed.Apply(_harmony);
                ShaderMemo.Apply(_harmony);
                ShaderNotice.Apply(_harmony);
                Scene.ApplyCameraHook(_harmony);
                Visor.Apply(_harmony);
                StockWeather.Apply(_harmony);
                SunShadow.Apply(_harmony);
                FrameLimits.Apply(_harmony);
                SunFlare.Apply(_harmony);
                MoonShadow.Apply(_harmony);
                SnowDeep.Apply(_harmony);
                WorldStore.Apply(_harmony);
                GameTextures.Apply();
                GroundArrays.Apply(_harmony);
                // VanillaWeather.Apply(_harmony) is left out on purpose: the game's own weather is to run
                // exactly as the game has it for now. The code is still in VanillaWeather.cs.

                // If the override on disk is already current it is active straight away. Shaders the game
                // compiled before the first load were built without it, so they then need one reload; after
                // a hot reload they already have it. A changed overlay is checked in the background first and
                // reloads the shaders itself when it goes live (see Update).
                bool current = ShaderInstaller.Begin(true, out _);
                _reloadPending = current && (LoadGeneration <= 1 || ShaderInstaller.GameIsBehind);
            }
            catch (Exception ex)
            {
                Log("Init failed; the overlay will stay off: " + ex);
            }
        }

        public void Update()
        {
            Diag.Tick(InWorld());
            Perf.UpdateMark();
            long updateStarted = Perf.Now();

            // Which world this is, before any part steps in it: a part that starts is given what was kept of it (WorldStore.cs).
            WorldStore.Update();
            // Which planet this is: said once for the whole update, before anything else asks (Planets.cs).
            Planets.Update();
            // And every setting's value as used on that planet, worked out once for the whole update (Resolved.cs).
            Resolved.Fresh();
            Perf.Took("game: planet", updateStarted);

            // (Held back for a frame or two, a third of a second at most, until the notice of it is on the screen: the game stands still on
            // the last picture it drew, and that picture is to say why.)
            if (_reloadPending && ShaderNotice.SeenBeforeReload())
            {
                _reloadPending = false;
                Diag.Mark("shaders: reload requested (first load)");
                ShaderNotice.GameReloadAsked();
                MyRenderProxy.ReloadEffects();
                ShaderInstaller.NoteLoaded();
                Log("Requested shader reload.");
            }

            PollShaderCheck();
            MemoryTest.Update(InWorld());
            string materialResult = (InWorld() ? null : PerfTrace.LeftWorld()) ?? PerfTrace.CheckMaterialTest();
            if (materialResult != null)
                MyAPIGateway.Utilities?.ShowMessage("WeatherSurfaces", materialResult);
            for (string said = PerfTrace.NextSaid(); said != null; said = PerfTrace.NextSaid())
                MyAPIGateway.Utilities?.ShowMessage("WeatherSurfaces", said);
            ShaderMemo.Tick();
            NoteShelter();
            Commands.TryRegister();
            PollMenuHotkey();
            long t = Perf.Now();
            WeatherState.UpdateFromGame();
            Perf.Took("game: weather readings", t);
            Diag.Game.At("Scene.Update");
            t = Perf.Now();
            Scene.Update();
            Perf.Took("game: scene (all of it)", t);
            Diag.Game.At("Visor.UpdateGame");
            t = Perf.Now();
            Visor.UpdateGame();
            Perf.Took("game: visor", t);
            Diag.Game.At("WeatherMap.Update, StockWeather, CloudShowers");
            t = Perf.Now();
            WeatherMap.Update();
            StockWeather.Update();
            CloudShowers.Update();
            Perf.Took("game: weather model", t);
            Diag.Game.At("GroundRecord.Update, rain over ground and blocks, drips, lamps");
            t = Perf.Now();
            GroundRecord.Update();
            Perf.Took("game: ground record", t);
            t = Perf.Now();
            SnowDeep.Update();
            Perf.Took("game: 3D snow", t);
            t = Perf.Now();
            RainTops.Update();
            Perf.Took("game: the ground over the rain", t);
            t = Perf.Now();
            RainStops.Update();
            LightLand.Update();
            Perf.Took("game: the blocks over the rain", t);
            t = Perf.Now();
            EdgeDrips.Update();
            Perf.Took("game: drips from edges", t);
            t = Perf.Now();
            Lights.UpdateGame();
            Perf.Took("game: lamps", t);

            // Scene.ProbeToLog() is left out: it was for tracking down rain indoors (it writes what
            // the room maps say about the block being looked at) and does a search of its own.
            t = Perf.Now();
            Settings.Update();
            Perf.Took("game: settings file", t);
            Perf.Report();
            Perf.GameSpent(updateStarted);
            // Last, so that nothing of it is counted: the test that runs by itself. (One flag, in every game that is not one.)
            GameTest.Update();
            Diag.Game.At("Plugin.Update", true);
        }

        // Alt+W toggles the menu. Only while in a world, and only when the game itself has focus (or the menu is
        // already open), so it never fires while typing in chat, the terminal and so on.
        private static void PollMenuHotkey()
        {
            try
            {
                IMyInput input = MyInput.Static;
                if (input == null || !input.IsNewKeyPressed(MyKeys.W))
                    return;
                // (It was Ctrl and W, which the game uses for turning a block while building.)
                if (!input.IsAnyAltKeyPressed() || input.IsAnyShiftKeyPressed() || input.IsAnyCtrlKeyPressed())
                    return;
                if (MyAPIGateway.Session == null)
                    return;

                if (!WsMenu.IsOpen)
                {
                    MyGuiScreenBase focus = MyScreenManager.GetScreenWithFocus();
                    if (focus != null && !string.Equals(focus.GetType().Name, "MyGuiScreenGamePlay", StringComparison.Ordinal))
                        return;
                }

                WsMenu.Toggle();
            }
            catch
            {
            }
        }

        // For finding out why rain or wet gets into a building: what the maps of shelter say where the camera is, written to the
        // log every ten seconds while it rains, when it has changed.
        private static long _shelterNoted;
        private static string _shelterSaid;

        private static void NoteShelter()
        {
            try
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (now - _shelterNoted < 10 * System.Diagnostics.Stopwatch.Frequency || MyAPIGateway.Session == null || WeatherState.StrengthHere <= 0f)
                    return;
                _shelterNoted = now;
                string said = (Scene.Status() + " | " + ShelterFeed.RoomStatus + " | " + RainStops.Status + " | " + RainTops.Status + " | " + EdgeDrips.Status + " | " + Sky.FallsStatus).Replace('\n', '|');
                if (said == _shelterSaid)
                    return;
                _shelterSaid = said;
                Log("Shelter: " + said);
            }
            catch
            {
            }
        }

        // A background check of a new overlay has finished: reload the game's shaders if it passed, and say so.
        private static void PollShaderCheck()
        {
            try
            {
                bool reload = ShaderInstaller.Poll(out string message);
                if (message == null)
                    return;

                if (reload)
                {
                    Diag.Mark("shaders: reload requested (new overlay)");
                    // Everything the reload will ask for was compiled moments ago; hand those results straight back.
                    ShaderMemo.Serve(20.0);
                    ShaderNotice.GameReloadAsked();
                    MyRenderProxy.ReloadEffects();
                    ShaderInstaller.NoteLoaded();
                    Log("Requested shader reload.");
                }

                if (MyAPIGateway.Session != null)
                {
                    string firstLine = message.Split('\n')[0].Trim();
                    MyAPIGateway.Utilities?.ShowMessage("WeatherSurfaces", reload ? "New overlay shader is live. " + firstLine : firstLine + " See the game log.");
                }
            }
            catch (Exception ex)
            {
                Log("Shader check could not be applied: " + ex);
            }
        }

        /// <summary>
        /// Rebuilds the override (picking up Overlay.dev.hlsli if present) and reloads the game's shaders.
        /// A changed overlay is checked in the background first; the returned text says which happened.
        /// </summary>
        public static string ReloadShaders()
        {
            if (ShaderInstaller.Begin(true, out string message))
            {
                Diag.Mark("shaders: reload requested (by hand, overlay unchanged)");
                ShaderNotice.GameReloadAsked();
                MyRenderProxy.ReloadEffects();
                ShaderInstaller.NoteLoaded();
                return "Nothing changed in the overlay; the game's shaders were reloaded.";
            }

            return message;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                // (First, with the patches still in: a texture of the game's that is not proven yet goes back, and its texture memory is its own again.)
                MemoryTest.Unload(_unloadingForReload ? "hot reload" : "unload");
                GameTextures.Restore();
            }
            catch (Exception ex)
            {
                Log("unload: the memory test could not be ended: " + ex.Message);
            }

            PerfTrace.Stop(_unloadingForReload ? "hot reload" : "unload");

            try
            {
                // What the next copy is to go on from, if this is a hot reload: left first, before anything is let go
                // (letting go clears some of it). The weather model leaves its own in Shutdown, below.
                WorldStore.Leave(_unloadingForReload);
                Faults.Leave();
                Planets.Leave();
                Sky.Leave();
                Visor.Leave();
                GroundRecord.Leave();
                Scene.Leave();
                ShaderInstaller.Leave();

                // Each step is logged as it completes: if an unload ever hangs, the last line names the step.
                Diag.Stop();
                ShaderMemo.Stop();
                Settings.SaveNow();
                WsMenu.CloseIfOpen();
                Commands.Unregister();
                StockWeather.Reset();
                WindSound.Stop();
                RainSound.Stop();
            LocalWeatherSound.Stop();
                Lightning.Stop();
                WeatherMap.Shutdown();
                Log("unload: menu closed, chat unregistered; removing game patches");
                GroundArrays.Unhooked();    // (before they go, not after: a change of the game's in between would be missed)
                _harmony?.UnpatchAll(HarmonyId);
                Log("unload: patches removed; releasing render resources");
                MoonShadow.Release();
                BoltShadow.Release();
                SnowDeep.Reset();
                ShelterFeed.Dispose();
                GpuTime.Release();
                Scene.Reset();
                EdgeDrips.Reset();
                RainTops.Reset();
                RainStops.Reset();
                LightLand.Reset();
                GroundRecord.Reset();
                DustAir.Reset();
                CloudShowers.Clear();
                Planets.Reset();
                Resolved.Reset();
                ReloadRecord.Reset();

                // On a hot reload the next copy re-adds the same folder a moment later; taking it out in between
                // would let a shader compiled in that gap miss the overlay.
                if (!_unloadingForReload)
                    ShaderInstaller.Uninstall();

                Log("Unloaded.");
            }
            catch (Exception ex)
            {
                Log("Error during unload: " + ex);
            }
            finally
            {
                // (Whatever went wrong above, what was left is still sent: each thing in it stands by itself.)
                ReloadRecord.Send();
            }
        }

        // For the hang recorder: whether a world is loaded and running (a stall before that is loading, counted apart).
        private static bool InWorld()
        {
            try
            {
                return Sandbox.Game.World.MySession.Static != null && Sandbox.Game.World.MySession.Static.Ready;
            }
            catch
            {
                return false;
            }
        }

        internal static void Log(string message)
        {
            // Null outside the game (tools/check.ps1 loads this assembly on its own).
            MyLog.Default?.WriteLineAndConsole("[WeatherSurfaces] " + message);
        }
    }
}
