using System.Text;
using SharpDX.Direct3D11;

namespace WeatherSurfaces
{
    // SHAPES. What is in the snow, or may be in a moment; the underside of each; where it stands. Owner: that part. (A skeleton so far: it finds nothing.)
    //
    //   game thread      Look: each update the places of all that is known, at most every half second who is near; a set is filled (Empty) and given (Give). The triangles are read off the game's models
    //                    here, a little at a time (as RainStops.Capture does), and worked into a skin beside the game (Task).
    //   drawing thread   Shape: what is to be made or let go of on the card.
    internal static partial class SnowDeepCarve
    {
        private static void Look(SnowFrame frame)
        {
        }

        private static void Shape(Device device, DeviceContext context, SnowFrame frame)
        {
        }

        private static void ReleaseShapes()
        {
        }

        private static void ResetShapes()
        {
        }

        private static string ShapesStatus => "no shapes yet";

        private static void TestShapes(StringBuilder into)
        {
        }
    }
}
