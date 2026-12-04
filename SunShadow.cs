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
        private static bool _failed, _told;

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
            }
            catch (Exception ex)
            {
                Plugin.Log("Cloud shadow: could not hook the game's lighting: " + ex.Message);
            }
        }

        // Whichever thread the game is setting its lighting down on. __0 is the list being written, __2 the picture of where the sun reaches.
        private static void BeforeLighting(object __0, object __2)
        {
            if (_failed || __0 == null || __2 == null)
                return;

            try
            {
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
                DeviceContext context = _contextOf(__0);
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

                Sky.Shadow(ShelterFeed.CurrentDevice(), context, mask, view, projection);
                if (!_told)
                {
                    _told = true;
                    Plugin.Log("Cloud shadow: going into the game's own sunlight.");
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Cloud shadow: stopped: " + ex);
            }
        }
    }
}
