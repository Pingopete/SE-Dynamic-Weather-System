using System.Collections.Generic;
using System.Text;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, ground: how high the ground that the game draws stands, once from straight above into a picture (Shaders\Snow3dGround.hlsl). Owner: the ground part. A stand-in so far: no ground, so no sheet.
    /// </summary>
    internal static partial class SnowDeepGround
    {
        /// <summary>SnowGroundAt and SnowSureAt (Shaders\SnowDeep.hlsli has their shape), or null.</summary>
        internal static ShaderResourceView View, SureView;

        /// <summary>The ground round the camera is known out to where the sheet ends, or as far as there is any.</summary>
        internal static bool Ready => View != null && SureView != null;

        /// <summary>For the status line, a few words.</summary>
        internal static string Status = "not made yet";

        internal static void Shaders(List<string[]> into)
        {
        }

        /// <summary>This part's own rows of the numbers.</summary>
        internal static void Fill(ref SnowNumbers numbers, SnowFrame frame)
        {
        }

        /// <summary>Once a frame, drawing thread, immediate context, before the game draws: the map is brought up to date with the camera and with what has changed, no more of it than fits its share of the frame. (The numbers on the card are still those of the frame before here, but for the drawing's Step.)</summary>
        internal static void Step(Device device, DeviceContext context, SnowFrame frame)
        {
        }

        /// <summary>For `/ws snow test` (game thread): lines of its own.</summary>
        internal static void Test(StringBuilder into)
        {
            into.AppendLine("nothing to measure yet");
        }

        /// <summary>All of it on the card is let go of. May be called when there is nothing.</summary>
        internal static void Release()
        {
        }
    }
}
