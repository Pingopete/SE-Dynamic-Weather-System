using System.Collections.Generic;
using System.Text;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, drawing: the finished heights, the sheet into the game's pictures of surfaces, its own shadow and the light through it (Shaders\Snow3dSheet.hlsl). Owner: the drawing part. A stand-in so far: draws nothing.
    /// </summary>
    internal static partial class SnowDeepDraw
    {
        internal static bool Ready => false;

        /// <summary>The sheet into the game's three pictures of surfaces and its depth. Drawing thread, immediate context, whose state must be left as it was (a list of its own, played with the state restored: as Sky.Shadow does).</summary>
        internal static void Sheet(Device device, DeviceContext context, SnowFrame frame, RenderTargetView[] into, DepthStencilView depth)
        {
        }

        /// <summary>Its own shadow, multiplied into the game's picture of where the sun reaches. Any thread, into the game's list, whose state must be left as it was.</summary>
        internal static void Shade(Device device, DeviceContext context, SnowFrame frame, RenderTargetView mask)
        {
        }

        /// <summary>The light through the snow, added to the picture of light. As Shade.</summary>
        internal static void Through(Device device, DeviceContext context, SnowFrame frame, RenderTargetView lit)
        {
        }

        /// <summary>For the status line, a few words.</summary>
        internal static string Status = "not made yet";

        internal static void Shaders(List<string[]> into)
        {
            string text = ShaderText.Get("Snow3dSheet.hlsl");
            foreach (string[] one in new[] { new[] { "CSSnowTop", "cs_5_0" }, new[] { "VSSheet", "vs_5_0" }, new[] { "PSSheet", "ps_5_0" }, new[] { "VSFull", "vs_5_0" }, new[] { "PSShade", "ps_5_0" }, new[] { "PSThrough", "ps_5_0" } })
                into.Add(new[] { text, one[0], one[1] });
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
