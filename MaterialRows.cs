using System;
using System.Collections.Generic;

namespace WeatherSurfaces
{
    /// <summary>
    /// One row of a material's tab in the menu, as the material table has it: which page and section it stands in, what it is
    /// called and says, its range, and the setting it moves. The menu lays a tab out from these, in the order they are listed
    /// (WsMenu: Rows), so a material's controls are written once, beside the rest of what it is. Each label is the one the
    /// settings table gives the same setting (SettingsTable), which is how the menu finds what it is a scale on.
    /// </summary>
    internal sealed class MaterialRow
    {
        public MenuPage Page;
        public string Section;          // the heading it stands under (null: under whatever is above it)
        public string Label, Tip;
        public float Min, Max, Default;
        public int Decimals;
        public Func<float> Get;
        public Action<float> Set;
    }

    /// <summary>The rows of each material's tabs that are laid out from the table.</summary>
    internal static class MaterialRows
    {
        private static MaterialRow Row(MenuPage page, string section, string label, float min, float max, int decimals, Func<float> get, Action<float> set, float standard, string tip)
        {
            return new MaterialRow { Page = page, Section = section, Label = label, Min = min, Max = max, Decimals = decimals, Get = get, Set = set, Default = standard, Tip = tip };
        }

        /// <summary>Dust's: what lies on the ground (SURFACE), and the dust in the air (PRECIPITATION).</summary>
        public static MaterialRow[] Dust()
        {
            return new[]
            {
                Row(MenuPage.Surface, null, "Dust left on the ground", 0f, 4f, 2, () => WeatherState.GroundDust, v => WeatherState.GroundDust = v, 1f,
                    "How much of the dust that the wind raises off loose, dry ground comes to lie on the ground round about, the planet over. At 1 it is as the weather gives it: none over wet, snowy or overgrown country, and a thin cover at the edges of deserts after a hard wind, which the wind takes off again and rain washes away. Higher leaves more, at 0 none. Dust that you make fall yourself is not scaled by this."),

                Row(MenuPage.Precipitation, "Dust in the air", "Dust in the air (x)", 0f, 4f, 2, () => WeatherState.DustInAir, v => WeatherState.DustInAir = v, 1f,
                    "How much of the dust the wind lifts off loose, dry ground is seen in the air and comes onto you, your ships and the things near by. It is the weather's to say where and how much: over deserts and dry, bare country in a strong wind, and more readily where the air is thin. Inside a dust storm it hides what is a few hundred metres off; from far away it is a low brown haze over the desert. At 1 it is as the weather gives it, at 2 twice as thick; at 0 there is none, and nothing of it is drawn. (How much the wind lifts at all is \"Dust storms\" on the WEATHER page.)"),
                Row(MenuPage.Precipitation, null, "Dust haze height (x)", 0.1f, 5f, 2, () => WeatherState.DustHazeHigh, v => WeatherState.DustHazeHigh = v, 1f,
                    "How high the dust in the air stands over the ground: thick at the ground and thinning upwards. On the Earth-like planet a thin haze of it thins to a third by about 200 m, and the thick dust of a storm stands as a wall, to a third by about 800 m; on another planet as much higher or lower as its weather is deeper or shallower. 2 is twice as high."),
                Row(MenuPage.Precipitation, null, "Dust brightness (x)", 0f, 4f, 2, () => WeatherState.DustBright, v => WeatherState.DustBright = v, 1f,
                    "A scale on how bright dust in the air is. At 1 it is lit as it is: tan in the sun, orange and then red where the sun comes through much of it (low sun, or deep in a storm), and dim in the shade of cloud."),

                Row(MenuPage.Precipitation, "Blowing dust", "Blowing dust (x)", 0f, 5f, 2, () => WeatherState.DustSheets, v => WeatherState.DustSheets = v, 1f,
                    "Dust and sand streaming along the ground in the gusts where you are, in a dust storm: a layer a few metres deep, thick right on the ground and in rolling puffs above, coming in waves with the gusts (the same gusts as lay the grass over). A scale on how thick it is; 0 none. It goes by the dust in the air where you are, so there is none outside a dust storm."),
                Row(MenuPage.Precipitation, null, "Blowing dust depth (m)", 0.5f, 40f, 1, () => WeatherState.DustSheetDeep, v => WeatherState.DustSheetDeep = v, 6f,
                    "How deep the layer of blowing dust is in a middling gust, in metres. In a lull it is about half that and in a hard gust half as deep again."),
                Row(MenuPage.Precipitation, null, "Blowing dust distance (m)", 20f, 570f, 0, () => WeatherState.DustSheetFar, v => WeatherState.DustSheetFar = v, 300f,
                    "How far from you blowing dust is drawn. It is all there out to half this distance and thins away to none at the whole of it; beyond, the dust is the haze. No further than 570 m: it lies on the real ground, which is read from the game for so far round you."),
            };
        }

        /// <summary>A material's rows for one page, in order.</summary>
        public static IEnumerable<MaterialRow> On(Material material, MenuPage page)
        {
            if (material.Rows == null)
                yield break;
            foreach (MaterialRow row in material.Rows)
                if (row.Page == page)
                    yield return row;
        }
    }
}
