using System;
using HarmonyLib;
using SharpDX.Direct3D11;

namespace WeatherSurfaces
{
    // The scheduler consumes these lists once on the render thread. The lighting
    // list itself is recorded on a worker and runs inside ConsumeWork.
    internal static class SceneTimings
    {
        internal static void Apply(Harmony harmony)
        {
            Hook(harmony, "VRage.Render11.Render.MyRenderScheduler", "Done", nameof(Begin), true);
            Hook(harmony, "VRageRender.MyGeometryRendererOld", "DoneFrame", nameof(Legacy));
            Hook(harmony, "VRage.Render11.GeometryStage2.Rendering.MyGeometryRenderer", "DoneFrame", nameof(Instances));
            Hook(harmony, "VRageRender.MyScreenDecals", "ConsumeDrawDeferred", nameof(Decals));
            Hook(harmony, "VRage.Render11.GBufferResolve.MyGBufferResolver", "ConsumeWork", nameof(Resolve), true);
            Hook(harmony, "VRage.Render11.GBufferResolve.MyGBufferResolver", "ConsumeWork", nameof(Resolved));
        }

        private static void Hook(Harmony harmony, string type, string name, string marker, bool before = false)
        {
            try
            {
                var owner = AccessTools.TypeByName(type);
                var method = owner == null ? null : AccessTools.DeclaredMethod(owner, name, Type.EmptyTypes);
                if (method == null) throw new MissingMethodException(type, name);
                var hook = new HarmonyMethod(typeof(SceneTimings), marker);
                if (before) harmony.Patch(method, prefix: hook);
                else harmony.Patch(method, postfix: hook);
            }
            catch (Exception ex) { Plugin.Log("Skipping GPU measurement " + marker + ": " + ex.Message); }
        }

        private static void Begin() => Mark("geometry start");
        private static void Legacy() => Mark("legacy geometry end");
        private static void Instances() => Mark("instance geometry end");
        private static void Decals() => Mark("decals end");
        private static void Resolve() => Mark("resolve start");
        private static void Resolved() => Mark("resolve end");

        private static void Mark(string name)
        {
            if (!PerfTrace.On) return;
            try { GpuTime.Stage(ShelterFeed.CurrentDevice()?.ImmediateContext, name); }
            catch (Exception) { } // Optional diagnostic, never interrupt the renderer.
        }
    }
}
