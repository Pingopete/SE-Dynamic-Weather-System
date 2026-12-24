using System;
using System.Reflection;
using HarmonyLib;
using SharpDX.Direct3D11;

namespace WeatherSurfaces
{
    // Where a fourth target is put beside the game's three as each of its geometry passes has bound the main G-buffer: for WetKept.cs.
    internal static class RainPixels
    {
        private static Func<object, DeviceContext> _legacy, _instance;
        private static FieldInfo _main, _targets;
        private static PropertyInfo _depth, _binding, _dsv;
        internal static bool Supported { get; private set; }

        internal static void Install(Harmony harmony, Type stage2, Func<object, DeviceContext> fromPass, Func<object, DeviceContext> fromRc)
        {
            try
            {
                var old = AccessTools.TypeByName("VRageRender.MyGBufferPass");
                var buffer = AccessTools.TypeByName("VRage.Render11.Resources.MyGBuffer");
                _main = AccessTools.Field(buffer, "Main");
                _targets = AccessTools.Field(buffer, "GbufferRtvs");
                _depth = AccessTools.Property(buffer, "DepthStencil");
                _binding = AccessTools.Property(_depth.PropertyType, "Dsv");
                _dsv = AccessTools.Property(_binding.PropertyType, "Dsv");
                if (_main == null || _targets?.FieldType != typeof(RenderTargetView[]) || _dsv?.PropertyType != typeof(DepthStencilView)
                    || AccessTools.Field(old, "GBuffer") == null || AccessTools.Field(stage2, "m_gbuffer") == null)
                    throw new MissingMemberException("Unknown geometry layout");
                _legacy = fromPass;
                _instance = fromRc;
                // MyRenderingPass.Begin is too early. Its derived Begin sets
                // the render targets after returning from the base method.
                harmony.Patch(AccessTools.DeclaredMethod(old, "Begin"), postfix: new HarmonyMethod(typeof(RainPixels), nameof(Legacy)));
                harmony.Patch(AccessTools.DeclaredMethod(stage2, "BeginDraw"), postfix: new HarmonyMethod(typeof(RainPixels), nameof(Instance)));
                Supported = true;
            }
            catch (Exception ex) { Plugin.Log("The wet finish cannot be kept beside the picture: the game's geometry passes were not found as expected. " + ex); }
        }

        private static void Legacy(object __instance, object ___GBuffer) => Bind(0, __instance, ___GBuffer);
        private static void Instance(object RC, object ___m_gbuffer) => Bind(1, RC, ___m_gbuffer);

        private static void Bind(int pass, object owner, object buffer)
        {
            if (WetKept.Wants)
                WetKept.Attach(pass == 0 ? _legacy : _instance, owner, buffer);
        }

        // The game's own three colour targets for what is solid, and their depth, as they are now. (Also for WetKept.cs, which adds one of its own to them.)
        internal static bool MainTargets(out object main, out RenderTargetView[] targets, out DepthStencilView depth)
        {
            main = null;
            targets = null;
            depth = null;
            if (!Supported) return false;
            main = _main.GetValue(null);
            if (main == null) return false;
            targets = (RenderTargetView[])_targets.GetValue(main);
            depth = (DepthStencilView)_dsv.GetValue(_binding.GetValue(_depth.GetValue(main)));
            return targets?.Length == 3 && depth != null && targets[0] != null && targets[1] != null && targets[2] != null;
        }

    }
}
