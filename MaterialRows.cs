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
                Row(MenuPage.Surface, null, "Ground dust (x)", 0f, 4f, 2, () => WeatherState.GroundDust, v => WeatherState.GroundDust = v, 1f,
                    "How much lifted dust settles on the ground."),

                Row(MenuPage.Precipitation, "Dust in the air", "Dust in the air (x)", 0f, 4f, 2, () => WeatherState.DustInAir, v => WeatherState.DustInAir = v, 1f,
                    "How much lifted dust is seen in the air."),
                Row(MenuPage.Precipitation, null, "Dust height (x)", 0.1f, 5f, 2, () => WeatherState.DustHazeHigh, v => WeatherState.DustHazeHigh = v, 1f,
                    "How high dust stands over the ground."),
                Row(MenuPage.Precipitation, null, "Dust brightness (x)", 0f, 4f, 2, () => WeatherState.DustBright, v => WeatherState.DustBright = v, 1f,
                    "How bright dust in the air is."),

                Row(MenuPage.Precipitation, "Blowing dust", "Blowing dust (x)", 0f, 5f, 2, () => WeatherState.DustSheets, v => WeatherState.DustSheets = v, 1f,
                    "Dust streaming along the ground. 0: none."),
                Row(MenuPage.Precipitation, null, "Blowing dust depth (m)", 0.5f, 40f, 1, () => WeatherState.DustSheetDeep, v => WeatherState.DustSheetDeep = v, 6f,
                    "How deep the blowing dust is."),
                Row(MenuPage.Precipitation, null, "Blowing dust distance (m)", 20f, 570f, 0, () => WeatherState.DustSheetFar, v => WeatherState.DustSheetFar = v, 300f,
                    "How far blowing dust is drawn."),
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
