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
            Pair(harmony, "VRageRender.MyRenderingPass", "ExecuteCommandList", nameof(GeometryPass));
            Pair(harmony, "VRage.Render11.GeometryStage2.RenderPass.MyRenderPass", "PostprocessWork", nameof(GeometryPass));
            Pair(harmony, "VRageRender.MyTransparentRendering", "ConsumeWork", nameof(TransparentPass));
        }

        private static void Pair(Harmony harmony, string type, string method, string prefix)
        {
            try
            {
                var owner = AccessTools.TypeByName(type);
                var target = owner == null ? null : AccessTools.DeclaredMethod(owner, method);
                if (target == null) throw new MissingMethodException(type, method);
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(SceneTimings), prefix),
                    postfix: new HarmonyMethod(typeof(SceneTimings), nameof(PassEnd)));
            }
            catch (Exception ex) { Plugin.Log("Skipping GPU measurement " + method + ": " + ex.Message); }
        }

        // Only time command lists consumed by Done on this thread. In particular
        // transparent instances also call PostprocessWork on a recording worker.
        [ThreadStatic] private static bool _geometry;

        private static void GeometryPass(object __instance, out int __state)
        {
            __state = 0;
            if (!_geometry || !PerfTrace.On) return;
            string name;
            switch (__instance.GetType().Name)
            {
                case "MyGBufferPass": name = "legacy surfaces"; break;
                case "MyDepthPass": name = "legacy depth"; break;
                case "MyForwardPass": name = "legacy probes"; break;
                case "MyGBufferRenderPass": name = "instance surfaces"; break;
                case "MyDepthRenderPass": name = "instance depth"; break;
                case "MyForwardRenderPass": name = "instance probes"; break;
                default: return;
            }
            __state = GpuTime.BeginPass(name);
        }

        private static void TransparentPass(out int __state) =>
            __state = PerfTrace.On ? GpuTime.BeginPass("transparency") : 0;

        private static void PassEnd(int __state)
        {
            if (__state > 0) GpuTime.EndPass(__state);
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

        private static void Begin()
        {
            _geometry = PerfTrace.On;
            Mark("geometry start");
        }
        private static void Legacy() => Mark("legacy geometry end");
        private static void Instances()
        {
            _geometry = false;
            Mark("instance geometry end");
        }
        private static void Decals() => Mark("decals end");
        private static void Resolve() => Mark("resolve start");
        private static void Resolved() => Mark("resolve end");

        private static void Mark(string name)
        {
            if (!PerfTrace.Timed) return;
            try { GpuTime.Stage(ShelterFeed.CurrentDevice()?.ImmediateContext, name); }
            catch (Exception) { } // Optional diagnostic, never interrupt the renderer.
        }
    }
}
