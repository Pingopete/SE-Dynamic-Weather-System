using VRageMath;

namespace WeatherSurfaces
{
    // The sliders of the look that is chosen on the CLOUDS page (CloudLooks.cs): the new weather's cloud edges.
    internal sealed partial class WsMenu
    {
        private static readonly string[] LookLabels =
        {
            "Edge 1 size (m)", "Edge 1 strength", "Edge 1 reach", "Edge 1 kind", "Edge 2 size (m)", "Edge 2 strength", "Edge 2 reach", "Edge 2 kind",
            "Softness (m)", "Rises at (m/s)", "Drawn out by the wind (x)", "Density (x)",
        };

        private static readonly string[] LookHints =
        {
            "How large the noise of the first, coarser edge is: one block of it, whose lumps are about a fifth of that. The real weather's depth scales it, so it is the same for the cloud on any planet.",
            "How hard the first edge moves the surface of the cloud in and out. 0 is none.",
            "How far the first edge can move the surface, in lumps of its own.",
            "What the first edge is made of: 0 rounded heads, 1 broad lobes, 2 soft swells, 3 streaks.",
            "How large the noise of the second, finer edge is. It is gone where it would be too small to be seen.",
            "How hard the second edge moves the surface of the cloud in and out. 0 is none.",
            "How far the second edge can move the surface, in lumps of its own.",
            "What the second edge is made of: 0 rounded heads, 1 broad lobes, 2 soft swells, 3 streaks.",
            "How far it is from no cloud to solid cloud at the surface: small is a hard edge, large a soft one.",
            "How fast the edges go up the side of the cloud, as the air in it does.",
            "How much longer the edges are along the wind than across it.",
            "How thick cloud with this look is against the rest.",
        };

        // (Narrower than what a settings file may say: these are what is of use.)
        private static readonly float[] LookTo = { 6000f, 4f, 3f, 3f, 1500f, 4f, 3f, 3f, 300f, 10f, 8f, 1f };
        private static readonly int[] LookDecimals = { 0, 2, 2, 0, 0, 2, 2, 0, 0, 1, 1, 2 };

        private void LookRows(ref float y)
        {
            int look = MathHelper.Clamp(WeatherState.WxLook, 0, CloudLooks.Looks - 1);
            float[] now = CloudLooks.Now[look], built = CloudLooks.Built[look];
            AddSubtitle(ref y, CloudLooks.Names[look]);
            for (int n = 0; n < CloudLooks.Numbers; n++)
            {
                int at = n;
                bool whole = n == 3 || n == 7;
                AddSlider(ref y, LookLabels[n], CloudLooks.Least[n], LookTo[n], LookDecimals[n], () => now[at], v => now[at] = whole ? (float)System.Math.Round(v) : v, built[n], null, "New weather only. " + LookHints[n]);
            }
        }
    }
}
