using VRageMath;

namespace WeatherSurfaces
{
    internal static partial class OverlayCheck
    {
        // One step of the track from 1.5, 3 and 6 metres, slantwise (tools\snow3d-draw-check.ps1): whether the walls of a print are even.
        private static readonly Stand[] NearStands =
        {
            new Stand { Name = "print15", Eye = new Vector3(0.63f, 2.62f, 1.1f), At = new Vector3(0.12f, 3.5f, 0.05f), Lens = 40f },
            new Stand { Name = "print30", Eye = new Vector3(1.36f, 1.36f, 1.7f), At = new Vector3(0.12f, 3.5f, 0.05f), Lens = 25f },
            new Stand { Name = "print60", Eye = new Vector3(3.0f, -1.47f, 1.7f), At = new Vector3(0.12f, 3.5f, 0.05f), Lens = 14f },
        };
    }
}
