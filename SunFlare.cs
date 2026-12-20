using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using VRage.Utils;
using VRageRender.Messages;

namespace WeatherSurfaces
{
    // Only filter the layers submitted for drawing. Keep the game's actual
    // description intact for occlusion queries, other lights and hot reload.
    internal static class SunFlare
    {
        internal static volatile bool Active;
        [ThreadStatic] private static MySubGlare[] _small;

        internal static void Apply(Harmony harmony)
        {
            try
            {
                var renderer = AccessTools.TypeByName("VRageRender.MyFlareRenderer");
                var draw = Array.Find(renderer.GetMethods(BindingFlags.Static | BindingFlags.NonPublic), method =>
                {
                    var args = method.GetParameters();
                    return method.Name == "Draw" && args.Length == 5 && args[0].ParameterType.Name == "FlareId";
                });
                if (draw == null)
                    throw new MissingMethodException("MyFlareRenderer.Draw(FlareId)");
                harmony.Patch(draw, transpiler: new HarmonyMethod(typeof(SunFlare), nameof(Replace)));
            }
            catch (Exception e)
            {
                Plugin.Log("Sun glare: leaving the stock layers in place. " + e.Message);
            }
        }

        private static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions)
        {
            int matches = 0;
            foreach (CodeInstruction op in instructions)
            {
                yield return op;
                if (op.opcode == OpCodes.Ldfld && op.operand is FieldInfo field &&
                    field.Name == "Glares" && field.FieldType == typeof(MySubGlare[]))
                {
                    matches++;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SunFlare), nameof(WithoutGlow)));
                }
            }
            if (matches != 1)
                throw new InvalidOperationException("Unexpected flare layout.");
        }

        private static class Layers
        {
            internal static readonly MyStringId Glow = MyStringId.GetOrCompute("SunBigGlow");
            internal static readonly MyStringId Rays = MyStringId.GetOrCompute("SunBigRays");
        }

        internal static MySubGlare[] WithoutGlow(MySubGlare[] all)
        {
            if (!Active || !WeatherState.SkyModel || Faults.Clouds.Stopped || Faults.OverPicture.Stopped ||
                all == null || all.Length < 4 || all[0].Material != Layers.Glow ||
                all[1].Material != Layers.Rays || all[2].Material != Layers.Rays || all[3].Material != Layers.Rays)
                return all;

            if (_small == null || _small.Length != all.Length - 4)
                _small = new MySubGlare[all.Length - 4];
            Array.Copy(all, 4, _small, 0, _small.Length);
            return _small;
        }
    }
}
