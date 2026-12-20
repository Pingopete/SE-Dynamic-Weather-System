using VRageMath;

namespace WeatherSurfaces
{
    // Appearance sliders on the CLOUDS page, one for each look that the new cloud's edges can have (CloudLooks.cs).
    internal sealed partial class WsMenu
    {
        // What each slider does that all looks have, said for each look by what will be seen of it; and the fourth, which is the look's own.
        private static readonly string[][] LookHints =
        {
            new[]
            {
                "How deep the swells of a closed grey sheet are, above and below. 0: the sheet is quite level, like fog from above and like a ceiling from below. Higher: it heaves more.",
                "How wide those swells are. Lower gives many small ones close together, higher a few broad ones.",
                "How softly the sheet begins. Lower gives it a firm surface, higher a hazy one that cloud fades into.",
                "How much of the swells can be seen from the ground, on the sheet's underside. 0: a smooth grey ceiling. Higher: darker bellies that hang down with lighter lanes between them.",
            },
            new[]
            {
                "How far the rounded heads stand out on a fair-weather heap, and how deep the folds between them are. 0: a smooth heap. Higher: more like a cauliflower.",
                "How large those heads are. Lower gives many small ones, higher a few large ones.",
                "How softly the heap ends. Lower gives it a hard white outline, higher a soft, woolly one.",
                "How much there is of the small heads that sit on the large ones. They are what is seen of a heap from near. 0: the large heads are smooth.",
            },
            new[]
            {
                "How far the heads stand out on the sides of a thunderstorm's tower, and how deep the folds between them are. 0: smooth sides. Higher: rougher and more knotted.",
                "How large those heads are. Lower gives many small ones, higher a few large ones.",
                "How softly the tower ends. Lower gives it a hard outline, as cut with a knife, higher a soft one.",
                "How much there is of the small heads that sit on the large ones. They are what makes a tower look crisp and far away. 0: the large heads are smooth.",
            },
            new[]
            {
                "Controls the contrast of thin high cloud away from storms. At zero the veil is even.",
                "Sets the width of cirrus fibres. Lower values give finer strands.",
                "Higher values blend strands into a softer veil.",
                "Stretches wisps along the high wind. Lower values give shorter tufts.",
            },
            new[]
            {
                "How badly a cloud is torn as it dies, and as the wind pulls it to pieces. 0: it only sinks and goes, whole to the last. Higher: more holes and more loose shreds.",
                "How large the shreds are. Lower gives small rags, higher large ones.",
                "How softly the shreds end. Lower is crisp, higher is smoke.",
                "How much there is of the finest shreds on the edges of the larger ones. 0: the rags have smooth edges.",
            },
            new[]
            {
                "Shapes the rounded icy top of a climbing cloud. The spreading anvil above has its own controls.",
                "Higher values give the crown broader swells.",
                "Higher values soften the boundary of the crown.",
                "Adds smaller swells to the crown. At zero only the broad shapes remain.",
            },
            new[]
            {
                "Controls the fibres spreading out from a storm. The centre stays solid where it meets the tower.",
                "Sets the width of the fibres at the anvil rim.",
                "Higher values soften the transitions between fibres at the rim.",
                "Stretches the fibres downwind across the anvil.",
            },
        };

        private void LookRows(ref float y)
        {
            foreach (int k in CloudLooks.MenuOrder)
            {
                if (k == CloudLooks.Cirrus)
                    AddSection(ref y, "High clouds");
                AddSubtitle(ref y, CloudLooks.Names[k] + " (" + CloudLooks.Colours[k] + ")");
                for (int n = 0; n < CloudLooks.Sliders; n++)
                {
                    float[] set = CloudLooks.Set[k];
                    int at = n;
                    AddSlider(ref y, CloudLooks.Label(k, n), CloudLooks.Least[n], CloudLooks.Most[n], 2, () => set[at], v => set[at] = v, 1f, null, LookHints[k][n]);
                }
            }
        }
    }
}
