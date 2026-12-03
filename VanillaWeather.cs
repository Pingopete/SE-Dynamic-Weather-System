using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;

namespace WeatherSurfaces
{
    /// <summary>
    /// Keeps the game's own weather particles (rain, snow, and the drifting mist that is part of
    /// those effects) visible when the player is indoors or seated.
    ///
    /// How the game hides them (MySectorWeatherComponent): about once a second it asks the
    /// character's reverb detector how much grid is around the player. More than 20 hits, or
    /// being seated in any cockpit, counts as "inside", and it then sets every weather particle
    /// effect's SoftParticleDistanceScaleMultiplier to 1000. That setting is the distance over
    /// which a particle fades out where it nears something solid; at a thousand times normal,
    /// every particle is faded to nothing everywhere. It is a way of not showing rain indoors
    /// without working out where indoors is.
    ///
    /// The game's fog proper (the fog settings a weather carries) is not touched by any of that
    /// and needs nothing done.
    ///
    /// And while "inside" (the grid count, not the cockpit), it places the emitters differently
    /// (IsPositionSafe): any emitter that has a block of a large grid within 30 m below it is put
    /// 28 m higher. Standing in a base, that is nearly all of them, so the rain and the mist that
    /// drifts around each emitter end up far overhead and the air at eye level is clear.
    ///
    /// This undoes both: the fade is put back to normal, and the game is told it is never inside
    /// a grid, so emitters stay at the height they have outdoors. The rest of the game's placing
    /// is left alone: it still never moves an emitter to a spot with a roof over it.
    /// </summary>
    internal static class VanillaWeather
    {
        private static MethodInfo _soften;
        private static FieldInfo _effects, _insideGrid;
        private static bool? _applied;
        private static int _tick;

        public static bool Apply(Harmony harmony)
        {
            try
            {
                _soften = AccessTools.Method(typeof(MySectorWeatherComponent), "UpdateCameraSoftRadiusMultiplier");
                _effects = AccessTools.Field(typeof(MySectorWeatherComponent), "m_particleEffects");
                if (_soften == null || _effects == null)
                {
                    Plugin.Log("Vanilla weather indoors: the game's method or field was not found; left as the game has it.");
                    return false;
                }

                harmony.Patch(_soften, postfix: new HarmonyMethod(typeof(VanillaWeather), nameof(Softened)));

                _insideGrid = AccessTools.Field(typeof(MySectorWeatherComponent), "m_insideGrid");
                MethodInfo local = AccessTools.Method(typeof(MySectorWeatherComponent), "UpdateLocalData");
                if (_insideGrid == null || local == null)
                    Plugin.Log("Vanilla weather indoors: the game's \"inside a grid\" check was not found; emitters will still be raised indoors.");
                else
                    harmony.Patch(local, postfix: new HarmonyMethod(typeof(VanillaWeather), nameof(Located)));
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log("Vanilla weather indoors: could not hook the game: " + ex.Message);
                return false;
            }
        }

        // Runs after the game has set an effect up for "inside" or "outside".
        private static void Softened(MyParticleEffect particleEffect)
        {
            if (WeatherState.VanillaIndoors && particleEffect != null)
                particleEffect.SoftParticleDistanceScaleMultiplier = 1f;
        }

        // Runs after the game has decided, about once a second, whether the player is inside a grid.
        // (The game notices its own answer differs from this next time round and sets the effects
        // up again; Softened then puts the fade back, so nothing shows.)
        private static void Located(MySectorWeatherComponent __instance)
        {
            if (WeatherState.VanillaIndoors)
                _insideGrid.SetValue(__instance, false);
        }

        /// <summary>
        /// Game thread, every update. The game only sets its effects up when "inside" changes, so
        /// when the setting here changes (or the plugin has just loaded) have it do so again now.
        /// </summary>
        public static void Update()
        {
            if (++_tick % 60 != 0 || _soften == null || _applied == WeatherState.VanillaIndoors)
                return;

            try
            {
                MySectorWeatherComponent weather = MySession.Static?.GetComponent<MySectorWeatherComponent>();
                if (weather == null)
                    return;

                if (_effects.GetValue(weather) is List<MyParticleEffect> effects)
                {
                    var one = new object[1];
                    foreach (MyParticleEffect effect in effects)
                    {
                        if (effect == null)
                            continue;

                        one[0] = effect;
                        _soften.Invoke(weather, one);
                    }
                }

                _applied = WeatherState.VanillaIndoors;
                Plugin.Log("Vanilla weather indoors: " + (WeatherState.VanillaIndoors ? "kept visible." : "as the game has it."));
            }
            catch (Exception ex)
            {
                _soften = null;
                Plugin.Log("Vanilla weather indoors: stopped: " + ex.Message);
            }
        }
    }
}
