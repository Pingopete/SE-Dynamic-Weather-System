using System;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;

namespace WeatherSurfaces
{
    /// <summary>
    /// Puts the game's own clouds and weather out of sight while the planet weather model is being
    /// judged, so that what is seen from orbit is the model's layer and nothing else.
    ///
    /// Two things, both undone the moment the setting is turned off or the plugin unloads:
    ///
    /// The cloud layers. The game draws them as textured spheres round each planet
    /// (MyCloudRenderer.Render); that draw is skipped for the planet whose sky we draw, by the share
    /// our own cloud has (FarPlanets.cs), and every other planet keeps its own. Nothing is removed
    /// from the game, the layers are still there and come straight back.
    ///
    /// The weather where the player is. The game has a setting of its own for how strongly the
    /// current weather applies (MySectorWeatherComponent.WeatherIntensityOverride, which the game's
    /// own admin tools use); it is held at nothing, set anew every update. Only its strength is
    /// taken: what the game does each frame for the weather it has running still goes on, and costs
    /// what it costs. At a strength of nothing its fog, particles, sound and lightning fade out, and so
    /// do the changes it makes to sunlight and wind for solar panels and turbines.
    /// </summary>
    internal static class StockWeather
    {
        private static bool _held;

        public static void Apply(Harmony harmony)
        {
            try
            {
                Type clouds = AccessTools.TypeByName("VRageRender.MyCloudRenderer");
                MethodInfo render = clouds != null ? AccessTools.Method(clouds, "Render") : null;
                if (render == null)
                {
                    Plugin.Log("Stock weather: the game's cloud drawing was not found; its clouds will stay visible.");
                    return;
                }

                harmony.Patch(render, prefix: new HarmonyMethod(typeof(StockWeather), nameof(DrawClouds)), finalizer: new HarmonyMethod(typeof(FarPlanets), nameof(FarPlanets.CloudsEnd)));
            }
            catch (Exception ex)
            {
                Plugin.Log("Stock weather: could not hook the game's cloud drawing: " + ex.Message);
            }
        }

        // Render thread. False skips the game's draw. The game draws each planet's cloud layers with its air, by the number
        // of the atmosphere, and once more after all of them those that belong to no air (uint.MaxValue). Only the sky planet's
        // own are hidden, by the share our cloud has; every other planet keeps its cloud (FarPlanets.cs).
        private static bool DrawClouds(object rc, uint atmosphereID)
        {
            // (And the last of these calls, after the air of every planet, is the place in the frame for the plugin's own sky:
            // see Visor.BeforeSeeThrough. Once a frame.)
            if (atmosphereID == uint.MaxValue)
                Visor.BeforeSeeThrough(rc);
            return FarPlanets.CloudsBegin(atmosphereID);
        }

        /// <summary>Game thread, every update.</summary>
        public static void Update()
        {
            try
            {
                bool hold = WeatherState.HideStock;
                if (!hold && !_held)
                    return;

                MySectorWeatherComponent weather = MySession.Static?.GetComponent<MySectorWeatherComponent>();
                if (weather == null)
                    return;

                if (hold)
                {
                    // Set every update: cheap, and it survives the session being reloaded.
                    weather.WeatherIntensityOverride = 0f;
                    if (!_held)
                        Plugin.Log("Stock weather: the game's clouds and weather are hidden.");
                    _held = true;
                }
                else
                {
                    weather.WeatherIntensityOverride = null;
                    _held = false;
                    Plugin.Log("Stock weather: the game's clouds and weather are back as the game has them.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log("Stock weather: " + ex.Message);
            }
        }

        /// <summary>On unload: hand the weather back to the game.</summary>
        public static void Reset()
        {
            try
            {
                if (!_held)
                    return;

                _held = false;
                MySectorWeatherComponent weather = MySession.Static?.GetComponent<MySectorWeatherComponent>();
                if (weather != null)
                    weather.WeatherIntensityOverride = null;
            }
            catch
            {
            }
        }
    }
}
