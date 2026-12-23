using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Gets cloud shadow into the game's own sunlight.
    ///
    /// Each frame, before it lights the world, the game makes a picture the size of the screen of
    /// where the sun reaches (from its shadow maps): 1 where a surface is lit, 0 where something
    /// stands between it and the sun. Its lighting then multiplies the sunlight on each surface by
    /// that picture, and nothing else: lamps, the light of the sky and glowing things are left
    /// alone, and the haze of the air is added afterwards over the top.
    ///
    /// This steps in just before that lighting and has the cloud drawing (Sky.cs) multiply cloud
    /// shadow into the picture. From there the game treats cloud shadow exactly as it treats the
    /// shadow of a mountain, which is what makes it sit in the scene and not on top of it.
    ///
    /// The game sets its lighting down as a list of drawing to be played later, possibly on
    /// another thread than the one that plays it, so everything here is written into that list.
    /// </summary>
    internal static class SunShadow
    {
        private static Func<object, DeviceContext> _contextOf;
        private static readonly Dictionary<Type, PropertyInfo> TargetOf = new Dictionary<Type, PropertyInfo>();
        private static bool _failed, _told, _mapsTold, _worldSunWarned;
        private static FieldInfo _shadows;
        private static readonly Dictionary<string, PropertyInfo> Members = new Dictionary<string, PropertyInfo>();

        public static void Apply(Harmony harmony)
        {
            try
            {
                Type lights = AccessTools.TypeByName("VRage.Render11.LightingStage.MyLightsRendering");
                MethodInfo render = lights != null ? AccessTools.Method(lights, "Render") : null;
                Type context = AccessTools.TypeByName("VRage.Render11.RenderContext.MyRenderContext");
                PropertyInfo device = context != null ? AccessTools.Property(context, "DeviceContext") : null;
                if (render == null || device == null)
                {
                    Plugin.Log("Cloud shadow: the game's lighting step was not found; shadow will be laid over the finished picture instead.");
                    return;
                }

                _contextOf = rc => device.GetValue(rc, null) as DeviceContext;
                harmony.Patch(render, prefix: new HarmonyMethod(typeof(SunShadow), nameof(BeforeLighting)));
                LightFew.Apply(harmony, lights);
                SceneTimings.Apply(harmony);
                try { harmony.Patch(render, postfix: new HarmonyMethod(typeof(SunShadow), nameof(AfterLighting))); }
                catch (Exception ex) { Plugin.Log("Skipping lighting end measurement: " + ex.Message); }

                Type managers = AccessTools.TypeByName("VRage.Render11.Common.MyManagers");
                _shadows = managers != null ? AccessTools.Field(managers, "Shadows") : null;

                // The game's own air (the blue of the sky and the haze over far ground) of the planet whose sky we draw is left out
                // by the share ours has; every other planet's is drawn by the game (FarPlanets.cs).
                Type air = AccessTools.TypeByName("VRageRender.MyAtmosphereRenderer");
                if (air != null)
                    FarPlanets.Apply(harmony, air);
                else
                    Plugin.Log("Our own air: the game's drawing of its air was not found, so both would show; turn \"Our own air\" off.");
            }
            catch (Exception ex)
            {
                Plugin.Log("Cloud shadow: could not hook the game's lighting: " + ex.Message);
            }
        }

        /// <summary>The list a drawing step of the game writes into, as Direct3D has it.</summary>
        internal static DeviceContext ContextOf(object list) => _contextOf(list);

        // A member of one of the game's own objects, by name, whatever its type is called.
        internal static object Read(object from, string name)
        {
            if (from == null)
                return null;

            Type kind = from.GetType();
            string key = kind.FullName + "." + name;
            PropertyInfo member;
            lock (Members)
            {
                if (!Members.TryGetValue(key, out member))
                {
                    member = kind.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (member == null)
                    {
                        foreach (Type face in kind.GetInterfaces())
                        {
                            member = face.GetProperty(name);
                            if (member != null)
                                break;
                        }
                    }

                    Members[key] = member;
                }
            }

            return member?.GetValue(from, null);
        }

        // The game's shadow maps of this frame and the settings that go with them, for the air to ask.
        private static void NoteShadowMaps()
        {
            try
            {
                object cascades = Read(_shadows?.GetValue(null), "ShadowCascades");
                var maps = Read(Read(cascades, "CascadeShadowmapArray"), "Srv") as ShaderResourceView;
                var settings = Read(Read(cascades, "CascadeConstantBuffer"), "Buffer") as SharpDX.Direct3D11.Buffer;
                Sky.ShadowMaps = maps;
                Sky.ShadowSettings = settings;
                if (!_mapsTold)
                {
                    _mapsTold = true;
                    Plugin.Log(maps != null && settings != null
                        ? "Shafts of light: the game's shadow maps are to hand, so ships and ridges will cast them."
                        : "Shafts of light: the game's shadow maps were not found; only cloud will cast them.");
                }
            }
            catch (Exception ex)
            {
                Sky.ShadowMaps = null;
                Sky.ShadowSettings = null;
                if (!_mapsTold)
                {
                    _mapsTold = true;
                    Plugin.Log("Shafts of light: could not reach the game's shadow maps (" + ex.Message + "); only cloud will cast them.");
                }
            }
        }

        private static void AfterLighting(object __0)
        {
            if (__0 == null) return;
            if (SnowDeep.Now != null)
                SnowDeep.Through(_contextOf(__0));
            if (!PerfTrace.On) return;
            try { GpuTime.Stage(_contextOf(__0), "lighting end"); }
            catch (Exception) { } // Optional timing only.
        }

        // Whichever thread the game is setting its lighting down on. __0 is the list being written, __2 the picture of where the sun reaches.
        private static void BeforeLighting(object __0, object __2)
        {
            Prepare(__0, __2);
            // (Last, when all that the lighting is to read is bound: its time counts as the lighting's own.)
            if (__0 != null)
                LightFew.BeforeLighting(__0);
        }

        private static void Prepare(object __0, object __2)
        {
            NoteShadowMaps();
            if (__0 == null)
                return;

            try
            {
                DeviceContext context = _contextOf(__0);

                // The light of our own sky, for the game's lighting to use in place of its even
                // light from all round (see EnvAmbient.hlsli as patched by ShaderOverride): put
                // where its shaders look for it, in a slot the game leaves alone.
                try
                {
                    bool held = Math.Abs(WeatherState.SkyLightTest - 2f) < 0.5f || FrameTest.Skips(FrameTest.SkyLight);       // (for finding a fault: worked out, but not handed over)
                    ShaderResourceView skyLight = held ? null : Sky.SkyLight;
                    context?.PixelShader.SetShaderResource(ShaderOverride.SkyLightSlot, skyLight);
                    context?.PixelShader.SetShaderResource(ShaderOverride.SkySeenSlot, held ? null : Sky.SkySeen);
                    context?.PixelShader.SetShaderResource(ShaderOverride.SkyShownSlot, held ? null : Sky.SkyShown);
                    if (context != null)
                        Mirror.Bind(ShelterFeed.CurrentDevice(), context, held ? null : Sky.SkyShown);
                    if (context != null)
                        LightLattice.Bind(context.PixelShader, FrameTest.Skips(FrameTest.LatticeRead));
                    context?.PixelShader.SetShaderResource(ShaderOverride.SkyRoomsSlot, held || Sky.SkyLight == null ? null : ShelterFeed.SealedView);
                    if (skyLight != null && context != null)
                        Sky.SkyLightHanded++;
                }
                catch
                {
                }
                // Independent of ambient sky strength and of the cloud shadow mask.
                if (context != null)
                {
                    // (First what a bolt of lightning throws a shadow with, which the numbers of the surfaces' light speak of. Without a flash it only looks whether there is one.)
                    if ((Lightning.Active || Lightning.Near) && Visor.Camera(out Matrix seen, out Matrix shown))
                        BoltShadow.Draw(ShelterFeed.CurrentDevice(), context, ShelterFeed.SceneDepth(), seen, shown);
                    try
                    {
                        Sky.BindWorldSun(ShelterFeed.CurrentDevice(), context);
                    }
                    catch (Exception error)
                    {
                        if (!_worldSunWarned)
                        {
                            _worldSunWarned = true;
                            Plugin.Log("Surface sunlight unavailable. Keeping frame lighting. " + error.Message);
                        }
                    }
                }

                // NO_SHADOWS still needs fresh lighting, even when no mask was provided.
                if (_failed || __2 == null)
                    return;

                Type kind = __2.GetType();
                PropertyInfo target;
                lock (TargetOf)
                {
                    if (!TargetOf.TryGetValue(kind, out target))
                    {
                        // The picture is handed over as something to read, but it is one that can be drawn into as well.
                        target = kind.GetProperty("Rtv", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (target == null)
                        {
                            foreach (Type face in kind.GetInterfaces())
                            {
                                target = face.GetProperty("Rtv");
                                if (target != null)
                                    break;
                            }
                        }

                        TargetOf[kind] = target;
                    }
                }

                var mask = target?.GetValue(__2, null) as RenderTargetView;
                if (mask == null || context == null)
                {
                    if (!_told)
                    {
                        _told = true;
                        Plugin.Log("Cloud shadow: the game's picture of where the sun reaches cannot be drawn into here (" + kind.Name + "); shadow will be laid over the finished picture instead.");
                    }

                    return;
                }

                if (!Visor.Camera(out Matrix view, out Matrix projection))
                    return;

                // (Before the cloud's shadow: while the maps are the moon's it writes the picture of where the sun reaches anew.)
                GpuTime.Boundary(context, "lighting start");
                MoonShadow.Draw(ShelterFeed.CurrentDevice(), context, mask, view, projection);
                if (FrameTest.Skips(FrameTest.SunMask))
                    Sky.ShadowRests(context);
                else
                    Sky.Shadow(ShelterFeed.CurrentDevice(), context, mask, view, projection);
                SnowDeep.Shade(context, mask);      // (lying snow's own shadow, last: it stops by itself)
                if (!_told)
                {
                    _told = true;
                    Plugin.Log("Cloud shadow: going into the game's own sunlight.");
                }
            }
            catch (Exception ex)
            {
                if (!_failed)
                    Plugin.Log("Cloud shadow: stopped: " + ex);
                _failed = true;
            }
        }
    }
}
