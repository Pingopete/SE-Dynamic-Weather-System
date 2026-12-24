using System;
using System.Globalization;
using VRageMath;

namespace WeatherSurfaces
{
    // The edge controls on the CLOUDS page: a list of the cloud types, and under it the rows of the one that is chosen (CloudLooks.cs).
    internal sealed partial class WsMenu
    {
        private const string TypeHint = "\n\nBillows: small round heads. Lobes: broad round heads. Smooth swells: soft waves. Streaks: thin grooves. Ridges: sharp crests. Pits: small round hollows. Lobes with billows: broad heads with small ones on them.";

        private void LookRows(ref float y)
        {
            var names = new string[CloudLooks.MenuOrder.Length];
            for (int n = 0; n < names.Length; n++)
                names[n] = CloudLooks.Names[CloudLooks.MenuOrder[n]];
            Color[] tints = Array.ConvertAll(CloudLooks.MenuOrder, k => CloudLooks.Tints[k]);
            AddDropdown(ref y, "Cloud type", names, () => Array.IndexOf(CloudLooks.MenuOrder, _cloudType), v => { _cloudType = CloudLooks.MenuOrder[v]; _rebuild = true; },
                "Which clouds the rows below are for. All types keep their settings. Each name has the colour its clouds are painted in by Show cloud types above.", tints);

            int look = _cloudType;
            bool high = CloudLooks.High(look);
            NoiseRow(ref y, look, CloudLooks.Edge, high
                ? "The pattern of this cloud. Streaks, as built, are fibres drawn out by the wind. The others give patches and ripples."
                : "The pattern of the large shapes on the edges.");
            LookRow(ref y, look, CloudLooks.Strength, high ? "How strong the pattern is. 0: an even veil." : "How deep the large shapes are. 0: none.");
            LookRow(ref y, look, CloudLooks.Size, high ? "How wide the pattern is. Higher shows better from far away." : "How wide the large shapes are. " + Wide(look, CloudLooks.Edge) + " Higher shows better from far away.");
            if (high)
                LookRow(ref y, look, CloudLooks.Own, "How far the pattern is drawn out along the wind.");
            else
            {
                NoiseRow(ref y, look, CloudLooks.Fine, "The pattern of the small shapes that sit on the large ones.");
                LookRow(ref y, look, CloudLooks.FineStrength, "How deep the small shapes are. 0: none. Right-click the slider for the shapes as built.");
                LookRow(ref y, look, CloudLooks.FineSize, "How wide the small shapes are. " + Wide(look, CloudLooks.Fine) + " They fade out with distance; larger ones show from further away.");
            }

            if (CloudLooks.HasNoise(look, CloudLooks.Under))
            {
                bool own = CloudLooks.Kinds[look][CloudLooks.Under] > 0;
                NoiseRow(ref y, look, CloudLooks.Under, "The pattern of the cloud's underside. Same as edge: it moves with the edges above, less strongly. The others are a pattern of its own, and cost a little more to draw.");
                LookRow(ref y, look, CloudLooks.Own, own ? "How deep the shapes on the underside are. 0: level." : "How much of the edges' shapes the underside has. 0: level.");
                if (own)
                    LookRow(ref y, look, CloudLooks.UnderSize, "How wide the shapes on the underside are. " + Wide(look, CloudLooks.Under));
            }

            LookRow(ref y, look, CloudLooks.Soft, "How softly the cloud ends. Lower: a firm outline. Higher: a hazy one.");
        }

        private void NoiseRow(ref float y, int look, int noise, string hint)
        {
            int[] kinds = CloudLooks.Kinds[look];
            string[] types = CloudLooks.TypesOf(noise);
            AddDropdown(ref y, CloudLooks.KindLabel(noise), types, () => kinds[noise], v =>
            {
                // (The underside's size has a row only while there is a noise of its own.)
                if (noise == CloudLooks.Under && kinds[noise] > 0 != v > 0)
                    _rebuild = true;
                kinds[noise] = v;
            }, hint + TypeHint + "\nAs built: " + types[CloudLooks.BuiltKind(look, noise)] + ".");
        }

        private void LookRow(ref float y, int look, int n, string hint)
        {
            float[] set = CloudLooks.Set[look];
            if (n != CloudLooks.FineStrength)
            {
                AddSlider(ref y, CloudLooks.Label(look, n), CloudLooks.Least[n], CloudLooks.Most[n], 2, () => set[n], v => set[n] = v, 1f, null, hint);
                return;
            }

            // (Older settings hold a second number for the small shapes, how hard they bite, which has no row: this one sees to it as well.)
            AddSlider(ref y, CloudLooks.Label(look, n), CloudLooks.Least[n], CloudLooks.Most[n], 2, () => set[n], v => CloudLooks.SetFine(look, v), 1f, null, hint);
            _sliders[_sliders.Count - 1].Reset = () => CloudLooks.FineAsBuilt(look);
        }

        private static string Wide(int look, int noise)
        {
            return "At 1 about " + (10.0 * Math.Round(CloudLooks.Wide(look, noise) / 10f)).ToString("0", CultureInfo.InvariantCulture) + " m on the game's planets.";
        }
    }
}
