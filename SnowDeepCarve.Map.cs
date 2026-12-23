using System.Collections.Generic;
using System.Text;
using SharpDX.Direct3D11;

namespace WeatherSurfaces
{
    // CARVING. The carved map: how much snow may lie at the most over each place that something has gone through, and what is heaped beside it. Owner: that part. (A skeleton so far: it makes nothing.)
    //
    // Each frame: the map goes on with the camera (tiles that leave are read back late and kept, those that come in are laid again); it is brought over when the frame of measure is laid anew; what has
    // fallen fills it; then each of Moved(frame), as many as fit, and Done for each. What has changed is told with SnowDeep.Touched(low, high, 0, TellTo): never 7, or the depth would make its map anew.
    internal static partial class SnowDeepCarve
    {
        internal const int Cells = 1024, Slices = 4, TileCells = 32, TellTo = 6;
        internal static float Cell(int slice) => 0.04f * (1 << slice);

        private static void Carve(Device device, DeviceContext context, SnowFrame frame)
        {
        }

        private static void MapShaders(List<string[]> into)
        {
        }

        private static void ReleaseMap()
        {
        }

        private static void ResetMap()
        {
        }

        private static string MapStatus => "no map yet";

        private static void TestMap(StringBuilder into)
        {
        }
    }
}
