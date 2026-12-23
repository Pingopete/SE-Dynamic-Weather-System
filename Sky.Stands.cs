using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Snow blown along the ground, and the flakes in it, by the height of the 3D snow (SnowDeepStands.cs has the picture of it, SnowStands.hlsli reads it). The shaders that do so are the same text as the others with
    /// the part between #ifdef SNOW_STANDS and #endif in it; they are drawn with only in a frame that has both. Everything else gets the text without a letter of it (SkyNew.cs, AllText).
    /// </summary>
    internal static unsafe partial class Sky
    {
        private static PixelShader _rainMapStands;
        private static string _gustStandsText;
        internal static string GustStandsText => _gustStandsText ?? (_gustStandsText = "#define SNOW_STANDS 1\n#define SMALL_GUSTS 1\n" + WithoutNear(WithoutStruck(WithoutPart(StandsText, "RAIN_WIDE"))));

        internal static void StandsShaders(List<string[]> into)
        {
            into.Add(new[] { GustStandsText, "PSRainMap", "ps_5_0" });
            NearStandsShaders(into);
        }

        internal static void StandsRelease()
        {
            _rainMapStands?.Dispose();
            _rainMapStands = null;
        }

        /// <summary>Drawing thread, once a frame, when snow blows along the ground near by: the picture of how high the 3D snow stands, if there is any.</summary>
        private static void StandsRun(Device device)
        {
            try
            {
                if (SnowDeep.Now == null || !SnowDeepStands.Run(device, _context))
                    return;
                if (_rainMapStands == null)
                    using (ShaderBin.Built built = ShaderBin.Compile(GustStandsText, "PSRainMap", "ps_5_0"))
                        _rainMapStands = new PixelShader(device, built.Bytecode);
                GpuTime.Close(_context, "how high the 3D snow stands, for the snow blown over it");
            }
            catch (Exception ex)
            {
                SnowDeep.StandsStopped(ex);
            }
        }

        // What the processor goes by where the camera is, or the feet: `above`, metres over the survey's ground, brought to the snow's own surface as OverLayer does it.
        private static float StandsAbove(Vector3D at, float above, float hangs, ref float gain, out float thin)
        {
            thin = 1f;
            float over = SnowDeepStands.Over(at, out float share, out float wake, out float local);
            if (share <= 0f)
                return above;
            above = MathHelper.Lerp(above, over - hangs, share);
            gain += share * local;
            wake *= share * Sat(1f - hangs);
            if (wake > 0f && above > 0f)
            {
                thin = MathHelper.Lerp(0.25f, 1f, Smooth(0f, 1f, above / wake));
                above = Math.Max(above - wake, 0f);
            }

            return above;
        }
    }
}
