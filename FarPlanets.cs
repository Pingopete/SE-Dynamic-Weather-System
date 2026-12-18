using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The air and cloud of planets seen from far off.
    ///
    /// The game draws the air of every planet that has one, each in its turn, the farthest first, and each planet's cloud
    /// layers with its air (MyAtmosphereRenderer.RenderGBuffer; in it RenderOne and MyCloudRenderer.Render, both by the
    /// atmosphere's number). While our own air was drawn that whole loop used to be left out, and with it the air and cloud
    /// of every other planet in the sky; and the game's cloud layers were hidden on every planet. Now only the sky planet's
    /// own (Planets.Now.Sky: the one whose weather we model and draw) are left out, and only by the share that our own
    /// drawing of it has (Ours). Out to five of its radii all of it is ours, from six on all of it is the game's; between,
    /// and for two seconds when another planet takes the sky's place, the two pass over into each other by one share
    /// (PlanetFrame.Presence). So there is never a frame with neither, nor one with both in full.
    ///
    /// Which of the game's atmospheres is the sky planet's is told by its middle: the key in MyAtmosphereRenderer.m_atmospheres
    /// whose world place is the planet's middle. The game's light probe draws the same air through RenderOne for the light
    /// round the camera; that is left as the game has it, as it always was. The game's storms stay hidden (StockWeather).
    ///
    /// Everything here but Ours runs on the game's drawing thread. Static state with no threads or resources of its own;
    /// the hooks go with the plugin's Harmony and are taken off on unload, and a cloud layer whose colour is changed for a
    /// share is put back as it was within the same call of the game's.
    /// </summary>
    internal static class FarPlanets
    {
        // ---- outside the game -------------------------------------------------------------------------------------

        /// <summary>For the pictures outside the game: our share, whatever the planet's record says (-1: as it says).</summary>
        internal static float TestOurs = -1f;

        /// <summary>For the pictures outside the game: the orbit view (place 0) is taken from so many of the planet's greatest radii from its middle, and our share is what that distance gives (0: as it always was).</summary>
        internal static float TestRadii = 0f;

        // ---- the share ---------------------------------------------------------------------------------------------

        /// <summary>
        /// How much of the sky planet's cloud, air, rain and shadow we draw, 0 to 1 (any thread). The game's own air and cloud
        /// of that planet are drawn by the rest. With no sky planet it is 1: there is then nothing of ours to share.
        /// </summary>
        public static float Ours
        {
            get
            {
                if (TestOurs >= 0f)
                    return Math.Min(TestOurs, 1f);
                if (TestRadii > 0f)
                    return Planets.SeenAt(TestRadii);
                if (Faults.FarPlanets.Stopped)
                    return 1f;      // (as it was: ours in full out to where the planet is given up, and every planet's air left out)
                PlanetFrame frame = Planets.Now;
                return frame.Sky == null ? 1f : frame.Presence;
            }
        }

        /// <summary>For the sky's shader (roomsLit.y): how much of what we draw is held back, 0 (none) to 1 (all).</summary>
        public static float Held => 1f - Ours;

        /// <summary>
        /// The rule, by itself: how much of the game's own drawing of one planet's air or cloud is shown, 0 to 1. `sky`: it is
        /// the sky planet's; `oursOn`: ours takes its place at all (our air is drawn; for cloud, the game's own is to be hidden);
        /// `ours`: our share.
        /// </summary>
        internal static float GameShare(bool sky, bool oursOn, float ours)
        {
            return sky && oursOn ? 1f - ours : 1f;
        }

        // Whether our own air takes the place of the game's at all (as SunShadow.DrawGameAir had it).
        private static bool OurAirOn => WeatherState.OwnAir && WeatherState.SkyModel && WeatherState.SkyShow == 0 && Sky.Alive;

        // ---- the hooks ---------------------------------------------------------------------------------------------

        private static FieldInfo _atmospheres, _place, _layers, _settings, _colour, _atmosphereOf;
        private static bool _eachApart, _cloudsKnown, _cloudsTried;

        /// <summary>Hooks the game's drawing of its air (`air`: MyAtmosphereRenderer). Called by SunShadow.Apply.</summary>
        public static void Apply(Harmony harmony, Type air)
        {
            MethodInfo scene = AccessTools.Method(air, "RenderGBuffer");
            MethodInfo one = AccessTools.Method(air, "RenderOne");
            _atmospheres = AccessTools.Field(air, "m_atmospheres");
            Type atmosphere = AccessTools.TypeByName("VRageRender.MyAtmosphere");
            _place = atmosphere != null ? AccessTools.Field(atmosphere, "WorldMatrix") : null;
            if (scene == null)
            {
                Plugin.Log("Our own air: the game's drawing of its air was not found, so both would show; turn \"Our own air\" off.");
                return;
            }

            // (Each planet apart only if every member is there, with the names and kinds looked for; otherwise all as before.)
            _eachApart = one != null && _place != null && _place.FieldType == typeof(MatrixD) && _atmospheres != null && typeof(IDictionary).IsAssignableFrom(_atmospheres.FieldType)
                && Array.Exists(one.GetParameters(), p => p.Name == "atmosphereId" && p.ParameterType == typeof(uint))
                && Array.Exists(one.GetParameters(), p => p.Name == "intensityMultiplier" && p.ParameterType == typeof(float));
            harmony.Patch(scene, prefix: new HarmonyMethod(typeof(FarPlanets), nameof(SceneBegins)), finalizer: new HarmonyMethod(typeof(FarPlanets), nameof(SceneEnds)));
            if (_eachApart)
                harmony.Patch(one, prefix: new HarmonyMethod(typeof(FarPlanets), nameof(OneAir)));
            else
                Plugin.Log("Far planets: the game's air could not be told planet by planet here, so all of it is left out while ours is drawn, as before; other planets are seen without air.");
        }

        // Drawing thread: the game's air of every planet is about to be drawn (once a frame). False leaves all of it out. (SceneEnds
        // runs after it whatever happens, so the light probe's air is never taken for the scene's.)
        private static bool _inScene;

        private static bool SceneBegins()
        {
            if (!_eachApart)
                return !OurAirOn;

            _inScene = true;
            Look(_atmospheres.GetValue(null) as IDictionary, _place);
            return true;
        }

        private static void SceneEnds()
        {
            _inScene = false;
        }

        // Drawing thread: one planet's air. Its brightness is how much of it is shown (the game adds it to the picture).
        private static bool OneAir(uint atmosphereId, ref float intensityMultiplier)
        {
            if (!_inScene)
                return !Sky.BodiesOwn;    // (the light probe's: as the game has it, but for a body without air where the light of the planets in its sky is ours: LightBodies.cs)

            float share = AirShare(atmosphereId);
            if (share <= 0f)
                return false;
            intensityMultiplier *= share;
            return true;
        }

        /// <summary>How much of the game's own air of this atmosphere is drawn now (drawing thread).</summary>
        internal static float AirShare(uint atmosphereId)
        {
            bool on = OurAirOn;
            if (on && Faults.FarPlanets.Stopped)
                return 0f;
            return GameShare(_skyFound && atmosphereId == _skyId, on, Ours);
        }

        /// <summary>How much of the game's own cloud layers of this atmosphere is drawn now (drawing thread). uint.MaxValue: those of planets without air.</summary>
        internal static float CloudShare(uint atmosphereId)
        {
            bool hide = WeatherState.HideStock;
            if (hide && Faults.FarPlanets.Stopped)
                return 0f;
            return GameShare(_skyFound && atmosphereId == _skyId, hide, Ours);
        }

        // ---- which atmosphere is the sky planet's ---------------------------------------------------------------------

        private static uint _skyId;
        private static bool _skyFound;
        private static PlanetFacts _lookedFor;
        private static int _lookedCount = -1, _lookedFrames;

        // Finds the sky planet's atmosphere among the game's: the one whose middle is the planet's. Looked at again when the
        // sky planet or the number of atmospheres changes, and every two seconds or so besides.
        internal static void Look(IDictionary atmospheres, FieldInfo place)
        {
            PlanetFacts sky = Planets.Now.Sky;
            if (Faults.Holds(Faults.FarPlanets))
                return;

            try
            {
                Faults.Trip(Faults.FarPlanets);
                int count = atmospheres?.Count ?? 0;
                if (ReferenceEquals(sky, _lookedFor) && count == _lookedCount && ++_lookedFrames < 120)
                    return;

                _lookedFor = sky;
                _lookedCount = count;
                _lookedFrames = 0;
                _skyFound = false;
                if (sky == null || atmospheres == null)
                    return;

                // (Its middle is where the game put the planet; a hundredth of the planet's size, or 100 m, is room enough for rounding.)
                double best = Math.Max(0.01 * sky.Radius, 100.0);
                foreach (DictionaryEntry one in atmospheres)
                {
                    double off = Vector3D.Distance(((MatrixD)place.GetValue(one.Value)).Translation, sky.Centre);
                    if (off < best)
                    {
                        best = off;
                        _skyId = (uint)one.Key;
                        _skyFound = true;
                    }
                }
            }
            catch (Exception ex)
            {
                _skyFound = false;
                _lookedFor = null;
                string then = Faults.Stop(Faults.FarPlanets, ex);
                Plugin.Log("Far planets stopped: other planets are drawn without their air and cloud, and ours stops at once at six radii. " + then + " " + ex);
            }
        }

        /// <summary>The sky planet's atmosphere as last found, for the checks: its number, or -1.</summary>
        internal static long SkyAtmosphere => _skyFound ? _skyId : -1L;

        // ---- the game's cloud layers ------------------------------------------------------------------------------------

        // The layers whose colour has been changed for this call, and their colour as it was.
        private static readonly List<KeyValuePair<object, Vector4>> Changed = new List<KeyValuePair<object, Vector4>>();
        private static readonly List<object> Keys = new List<object>();

        /// <summary>
        /// Drawing thread, from StockWeather: the game is about to draw the cloud layers of one atmosphere. False leaves them
        /// out; with a share between, their cover is thinned by it for this one call (CloudsEnd puts it back).
        /// </summary>
        public static bool CloudsBegin(uint atmosphereId)
        {
            float share = CloudShare(atmosphereId);
            if (share <= 0f)
                return false;
            if (share >= 1f)
                return true;

            if (!_cloudsTried)
            {
                _cloudsTried = true;
                Type clouds = AccessTools.TypeByName("VRageRender.MyCloudRenderer"), layer = AccessTools.TypeByName("VRageRender.MyCloudLayer");
                Type settings = AccessTools.TypeByName("VRageRender.Messages.MyCloudLayerSettingsRender");
                _layers = clouds != null ? AccessTools.Field(clouds, "m_cloudLayers") : null;
                _settings = layer != null ? AccessTools.Field(layer, "Settings") : null;
                _colour = settings != null ? AccessTools.Field(settings, "Color") : null;
                _atmosphereOf = settings != null ? AccessTools.Field(settings, "AtmosphereID") : null;
                _cloudsKnown = _layers != null && _settings != null && _colour != null && _colour.FieldType == typeof(Vector4) && _atmosphereOf != null && _atmosphereOf.FieldType == typeof(uint);
                if (!_cloudsKnown)
                    Plugin.Log("Far planets: the game's cloud layers could not be thinned here; a planet's own cloud comes in whole at half way.");
            }

            if (!_cloudsKnown)
                return share >= 0.5f;
            return Thin(_layers.GetValue(null) as IDictionary, _settings, _colour, _atmosphereOf, atmosphereId, share);
        }

        /// <summary>Drawing thread, from StockWeather, after the game has drawn the layers: they are put back as they were.</summary>
        public static void CloudsEnd()
        {
            if (Changed.Count > 0 && _cloudsKnown)
                PutBack(_layers.GetValue(null) as IDictionary, _settings, _colour);
        }

        // The layers of this atmosphere get a cover (the colour's fourth part, which the game's cloud shader takes for how much
        // of what is behind is hidden) of `share` times their own. The game copies its list of layers after this, in the same
        // call, and draws from the copy.
        internal static bool Thin(IDictionary layers, FieldInfo settings, FieldInfo colour, FieldInfo atmosphereOf, uint atmosphereId, float share)
        {
            if (layers == null)
                return true;

            try
            {
                PutBack(layers, settings, colour);     // (anything left over from a call that went wrong)
                Keys.Clear();
                foreach (DictionaryEntry one in layers)
                {
                    if ((uint)atmosphereOf.GetValue(settings.GetValue(one.Value)) == atmosphereId)
                        Keys.Add(one.Key);
                }

                foreach (object key in Keys)
                {
                    object layer = layers[key], held = settings.GetValue(layer);
                    var was = (Vector4)colour.GetValue(held);
                    colour.SetValue(held, new Vector4(was.X, was.Y, was.Z, was.W * share));
                    settings.SetValue(layer, held);
                    layers[key] = layer;
                    Changed.Add(new KeyValuePair<object, Vector4>(key, was));
                }

                return true;
            }
            catch (Exception ex)
            {
                PutBack(layers, settings, colour);
                string then = Faults.Stop(Faults.FarPlanets, ex);
                Plugin.Log("Far planets stopped while thinning the game's cloud: " + then + " " + ex);
                return false;
            }
        }

        internal static void PutBack(IDictionary layers, FieldInfo settings, FieldInfo colour)
        {
            try
            {
                foreach (KeyValuePair<object, Vector4> one in Changed)
                {
                    if (layers == null || !layers.Contains(one.Key))
                        continue;
                    object layer = layers[one.Key], held = settings.GetValue(layer);
                    colour.SetValue(held, one.Value);
                    settings.SetValue(layer, held);
                    layers[one.Key] = layer;
                }
            }
            finally
            {
                Changed.Clear();
            }
        }

        /// <summary>For the checks outside the game: forget what was found, as a new world would.</summary>
        internal static void Forget()
        {
            _skyFound = false;
            _lookedFor = null;
            _lookedCount = -1;
            Changed.Clear();
        }
    }
}
