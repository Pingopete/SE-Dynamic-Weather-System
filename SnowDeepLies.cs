using System.Collections.Generic;
using System.Text;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, depth: how many metres of snow lie where (Shaders\Snow3dLies.hlsl), from the ground record. Owner: the depth part. A stand-in so far: nothing lies, so nothing runs.
    /// </summary>
    internal static partial class SnowDeepLies
    {
        /// <summary>SnowLiesAt (Shaders\SnowDeep.hlsli has its shape), or null.</summary>
        internal static ShaderResourceView View;

        internal static bool Ready => View != null;

        /// <summary>The most snow there is on the ground within some 400 m of the camera, metres, the depth dial in it. Written by Update; under 4 mm nothing of the 3D snow runs.</summary>
        internal static volatile float Most;

        /// <summary>How high the camera is over the ground under it, metres. Written by Update.</summary>
        internal static volatile float EyeHigh = 1e6f;

        /// <summary>Once an update, game thread, only while it is switched on.</summary>
        internal static void Update()
        {
        }

        /// <summary>At unload.</summary>
        internal static void Reset()
        {
            Most = 0f;
            EyeHigh = 1e6f;
        }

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
