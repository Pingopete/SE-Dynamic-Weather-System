using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace WeatherSurfaces
{
    /// <summary>What a setting holds, which decides how its line in the file is read and written.</summary>
    internal enum SettingKind
    {
        Number,     // a decimal number, held to a range
        Switch,     // on or off: "1" or "0"
        Whole,      // a whole number: one of a list of choices
        Words,      // text, kept as it is
        Material    // what is falling: "snow", "dust" or "rain"
    }

    /// <summary>The menu's pages, numbered as the menu numbers them. The settings file keeps the page the menu was left on by this number.</summary>
    internal enum MenuPage
    {
        None = -1,
        Surface = 0,
        Global = 1,
        Settings = 2,
        Clouds = 3,
        Precipitation = 4,
        Atmosphere = 5,
        Lighting = 6
    }

    /// <summary>The kind of row a setting has in the menu.</summary>
    internal enum MenuRow
    {
        None,
        Slider,
        RatioSlider,    // travel by ratio from 0 to its top value (the menu's AddRatioSlider)
        Toggle,
        Choice
    }

    /// <summary>
    /// Everything that is known about one saved setting, in one place: its name in the settings file, where its
    /// value lives, its built-in value, the range the file holds it to, and its row in the menu if it has one.
    /// Reading the file, writing it, and the text kept for presets and undo all go by these (Settings.cs).
    ///
    /// The value itself stays where it always was, in a static field of WeatherState: a great deal of code reads
    /// those fields, and the offline tools set them by name.
    ///
    /// The menu's range for a setting is often narrower or wider than the file's. Both are copied here as they
    /// were found, side by side, and neither has been changed to agree with the other.
    /// </summary>
    internal sealed class SettingDef
    {
        public string Key;              // the name in the settings file
        public string[] OldKeys;        // names earlier builds wrote: read the same way, never written
        public string Field;            // the WeatherState field that holds the value; null for what the menu itself keeps
        public SettingKind Kind;
        public bool Saved = true;       // false for a name that is only read (an old name that sets more than one field)
        public bool MenuState;          // where the menu was left: in the file, but not in presets or undo

        public float Default;           // the built-in value (a switch: 1 or 0; a choice: its number)
        public string DefaultWords;     // the same for text
        public float Min, Max;          // the range the file's value is held to
        public bool FixedFallback;      // a value that cannot be read becomes Fallback; otherwise the setting stays as it is
        public float Fallback;

        public Func<float> GetNumber;
        public Action<float> SetNumber;
        public Func<float> WriteNumber;     // what is written, where that is not simply the value (see the storm strength)
        public Func<bool> GetSwitch;
        public Action<bool> SetSwitch;
        public Func<int> GetWhole;
        public Action<int> SetWhole;
        public Func<string> GetWords;
        public Action<string> SetWords;
        public Action AfterRead;        // run when the file has a line for this setting

        // The row in the menu, where there is one. The menu still builds its own rows (WsMenu.cs); these are a copy of
        // what it shows, kept beside the file's range. tools\settings-check.ps1 checks the copy against the menu's text.
        public MenuRow Row = MenuRow.None;
        public MenuPage Page = MenuPage.None;
        public string Label;
        public string Unit;             // the unit named in the label, if it names one
        public float SliderMin, SliderMax;      // in the units the row shows
        public int Decimals;            // how many decimal places the row shows
        public float ShownTimes = 1f;   // the row shows the stored value times this (metres kept, kilometres shown)
        public bool Rounded;            // the menu only ever sets a whole number
        public bool HasResetValue;      // a right-click in the menu puts back ResetValue, which is not the built-in value
        public float ResetValue;
        public string AutoField;        // the WeatherState switch behind the row's AUTO button
        public string[] Choices;        // what a drop-down lists, where the list is fixed
        public bool ForOld, ForNew;     // the row does something only under the old weather, or only under the new: the menu leaves it out while the other is switched on (OldOnly, NewOnly)

        // How the value used follows the planet (Resolved.cs): the value kept here and in the file is the stock planet's,
        // and the value used is that times the planet's factor for this rule. None: used as it is on every planet.
        public PlanetRule Rule = PlanetRule.None;

        // Set the field of a Resolved record that holds this setting's value as used. (Built by Resolved, once.)
        public Action<Resolved, float> ResolveNumber;
        public Action<Resolved, bool> ResolveSwitch;
        public Action<Resolved, int> ResolveWhole;
        public int Place = -1;          // and its place in that record's list of values (-1: it has none)

        public SettingDef Old(params string[] keys) { OldKeys = keys; return this; }
        public SettingDef Writes(Func<float> write) { WriteNumber = write; return this; }
        public SettingDef Unread(float fallback) { FixedFallback = true; Fallback = fallback; return this; }
        public SettingDef OfTheMenu() { MenuState = true; return this; }
        public SettingDef WhenRead(Action then) { AfterRead = then; return this; }

        public SettingDef Slider(MenuPage page, string label, float min, float max, int decimals)
        {
            Row = MenuRow.Slider; Page = page; Label = label; SliderMin = min; SliderMax = max; Decimals = decimals;
            return this;
        }

        public SettingDef RatioSlider(MenuPage page, string label, float max)
        {
            Row = MenuRow.RatioSlider; Page = page; Label = label; SliderMin = 0f; SliderMax = max; Decimals = 1;
            return this;
        }

        public SettingDef Toggle(MenuPage page, string label)
        {
            Row = MenuRow.Toggle; Page = page; Label = label;
            return this;
        }

        public SettingDef Choice(MenuPage page, string label, string[] choices = null)
        {
            Row = MenuRow.Choice; Page = page; Label = label; Choices = choices;
            return this;
        }

        public SettingDef In(string unit) { Unit = unit; return this; }
        public SettingDef Shown(float times) { ShownTimes = times; return this; }
        public SettingDef RoundedOff() { Rounded = true; return this; }
        public SettingDef ResetsTo(float value) { HasResetValue = true; ResetValue = value; return this; }
        public SettingDef AutoBy(string field) { AutoField = field; return this; }

        /// <summary>The new weather has no use for this setting: its row is not in the menu while that is switched on. (It is read, kept and written all the same.) Nothing has to be done in the menu: WsMenuOnly.cs.</summary>
        public SettingDef OldOnly() { ForOld = true; return this; }

        /// <summary>The other way about: only the new weather goes by it, and its row is there only while that is switched on.</summary>
        public SettingDef NewOnly() { ForNew = true; return this; }

        public SettingDef ByPlanet(PlanetRule rule) { Rule = rule; return this; }
    }

    internal static partial class Settings
    {
        // Every saved setting, in the order of the lines of the settings file. (The order matters: the file must come out
        // line for line as it always has.)
        private static readonly List<SettingDef> Table = new List<SettingDef>();

        /// <summary>The table, for what works every setting's value out from it (Resolved.cs).</summary>
        internal static IReadOnlyList<SettingDef> Defs => Table;

        // The same by name, the old names included, for reading a line.
        private static readonly Dictionary<string, SettingDef> ByKey = new Dictionary<string, SettingDef>(StringComparer.Ordinal);

        // Names given twice while the table was built. (Looked at by TableFaults: the table is built as the plugin starts,
        // where nothing may throw.)
        private static readonly List<string> Twice = new List<string>();

        // Names that were in the file once, for settings nothing ever read (five keep* switches for finding faults,
        // exactPixels, rainStreaksAuto and rainLargeSize: retired 2026-12-14), and two for how far from the camera lying snow
        // was drawn (snowPaintFar and snowPaintFade: 2026-12-15, when it came to be kept and drawn the whole planet over), and the sixty numbers of the new cloud's edges with the
        // choice of which were shown (wxLook...: 2026-12-15, when four sliders a look took their place: CloudLooks). A file that still has them is read as
        // before: a name the table does not have is passed over without complaint, and it is not written again. They
        // are listed so that none is taken for a new setting by mistake (TableFaults looks).
        internal static readonly string[] Retired = CloudLooks.Retired("rainLargeSize", "keepCloudOff", "keepSolidOff", "keepAirOff", "keepByMotion", "keepCutOnly", "exactPixels", "rainStreaksAuto", "snowPaintFar", "snowPaintFade",
            // (The switch between the old weather and the new, 15 December: there is only the one weather now.)
            "newWeather");

        private static readonly string[] NoiseKinds = { "Puffy (inverted Worley)", "Cells (Worley)", "Smooth (value noise)", "Streaks (ridged value noise)" };

        static Settings()
        {
            BuildTable();
            foreach (SettingDef def in Table)
            {
                Index(def.Key, def);
                if (def.OldKeys != null)
                    foreach (string old in def.OldKeys)
                        Index(old, def);
            }
        }

        private static void Index(string key, SettingDef def)
        {
            if (ByKey.ContainsKey(key))
                Twice.Add(key);
            ByKey[key] = def;
        }

        private static SettingDef Add(SettingDef def)
        {
            Table.Add(def);
            return def;
        }

        /// <summary>
        /// For the menu: the setting behind a slider, if it is one that follows the planet; null for any other. The menu
        /// builds its rows itself and knows nothing of the table, so the row is known by what it shows: its name and its
        /// range. (TableFaults looks that no other slider has the same two.)
        /// </summary>
        internal static SettingDef ScaledRow(string label, float min, float max)
        {
            foreach (SettingDef def in Table)
                if (def.Row == MenuRow.Slider && PlanetFactors.Scales(def.Rule) && def.Label == label && def.SliderMin == min && def.SliderMax == max)
                    return def;
            return null;
        }

        /// <summary>
        /// For the menu: whether a row is left out, because it does nothing under the weather that is switched on (OldOnly and
        /// NewOnly). The row is known by what it shows, as above, and by its page. One the table knows nothing of is never left
        /// out. (TableFaults looks that rows which show the same are marked the same.)
        /// </summary>
        internal static bool LeftOut(MenuPage page, MenuRow row, string label, float min, float max)
        {
            foreach (SettingDef def in Table)
                if (def.ForOld && SameRow(def, page, row, label, min, max))
                    return true;
            return false;
        }

        /// <summary>
        /// For the menu: what a right-click on a slider puts back, in the units the row shows. The table's own built-in value (or its
        /// ResetValue) where the table knows the row, so that one number says it; `given` (the menu's own) for a row it does not know.
        /// </summary>
        internal static float RowDefault(MenuPage page, string label, float min, float max, float given)
        {
            foreach (SettingDef def in Table)
                if (def.Kind == SettingKind.Number && SameRow(def, page, MenuRow.Slider, label, min, max))
                    return def.HasResetValue ? def.ResetValue : def.Default * def.ShownTimes;
            return given;
        }

        private static bool SameRow(SettingDef def, MenuPage page, MenuRow row, string label, float min, float max)
        {
            return def.Row == row && def.Page == page && def.Label == label && def.SliderMin == min && def.SliderMax == max;
        }

        private static SettingDef Number(string key, string field, Func<float> get, Action<float> set, float builtIn, float min, float max)
        {
            return Add(new SettingDef { Key = key, Field = field, Kind = SettingKind.Number, GetNumber = get, SetNumber = set, Default = builtIn, Min = min, Max = max });
        }

        private static SettingDef Switch(string key, string field, Func<bool> get, Action<bool> set, bool builtIn)
        {
            return Add(new SettingDef { Key = key, Field = field, Kind = SettingKind.Switch, GetSwitch = get, SetSwitch = set, Default = builtIn ? 1f : 0f, Min = 0f, Max = 1f });
        }

        // (A choice that cannot be read becomes the first of its list, whatever it was: so the file has always been read.)
        private static SettingDef Whole(string key, string field, Func<int> get, Action<int> set, int builtIn, float max)
        {
            return Add(new SettingDef { Key = key, Field = field, Kind = SettingKind.Whole, GetWhole = get, SetWhole = set, Default = builtIn, Min = 0f, Max = max, FixedFallback = true, Fallback = 0f });
        }

        private static SettingDef Words(string key, string field, Func<string> get, Action<string> set, string builtIn)
        {
            return Add(new SettingDef { Key = key, Field = field, Kind = SettingKind.Words, GetWords = get, SetWords = set, DefaultWords = builtIn });
        }

        private static SettingDef Material(string key, string field, Func<int> get, Action<int> set, int builtIn)
        {
            return Add(new SettingDef { Key = key, Field = field, Kind = SettingKind.Material, GetWhole = get, SetWhole = set, Default = builtIn, Min = 0f, Max = 2f });
        }

        // Each line: the name in the file, the field, how to read and set it, the built-in value, the file's range; then
        // the menu's row, if there is one (page, label, the slider's range, decimal places).
        //
        // ByPlanet marks a size or a rate of the weather, and says which of the planet's factors its value is multiplied
        // by when it is used (Resolved.cs; every factor is 1 on the stock planet). The heights and depths go with the depth
        // of the planet's weather, and so do the sizes a cloud is made of: how far apart towers stand, the clusters and the
        // heaps ordinary cloud breaks up into, the bulges on a tower, the bumps on their edges. Only the finest bumps, which
        // get smaller with it, never get larger. How thick cloud and haze are to look through for each metre goes the
        // other way, so that a whole cloud hides as much on every planet; and where that makes cloud thicker, the walk's
        // step by the camera is shorter by as much, or one step of it would go through so much cloud that what is seen of a
        // face is the dark well inside it. What is seen out to the horizon, the height high country begins at and what
        // falls have marks of their own whose factors are 1 everywhere (PlanetFactors says why). Same marks what was looked
        // at and is to stay as it is on every planet: real-world sizes at arm's length, the wind's own carrying of the
        // cloud, the pace of the weather and the life of a tower (no rate follows the planet's size), and the seconds the
        // player watches a surface change in.
        private static void BuildTable()
        {
            // The strength set by hand. What is saved is the hand value whoever has the strength just now, which is why it is written through its own reading.
            Number("intensity", nameof(WeatherState.Intensity), () => WeatherState.Intensity, v => WeatherState.Intensity = v, 0f, 0f, 1f).Old("amount").Writes(() => WeatherState.IntensityToSave).Slider(MenuPage.Surface, "Intensity", 0f, 1f, 2).AutoBy(nameof(WeatherState.IntensityAuto));
            Material("type", nameof(WeatherState.Type), () => WeatherState.Type, v => WeatherState.Type = v, Materials.Rain.Number);
            Switch("fallSpeedAuto", nameof(WeatherState.FallSpeedAuto), () => WeatherState.FallSpeedAuto, v => WeatherState.FallSpeedAuto = v, true);
            Switch("windDirectionAuto", nameof(WeatherState.WindDirectionAuto), () => WeatherState.WindDirectionAuto, v => WeatherState.WindDirectionAuto = v, true);
            Number("windAngle", nameof(WeatherState.WindAngle), () => WeatherState.WindAngle, v => WeatherState.WindAngle = v, 232.4999f, 0f, 360f).Slider(MenuPage.Surface, "Direction (deg)", 0f, 360f, 0).In("deg").AutoBy(nameof(WeatherState.WindDirectionAuto));
            Switch("windSpeedAuto", nameof(WeatherState.WindSpeedAuto), () => WeatherState.WindSpeedAuto, v => WeatherState.WindSpeedAuto = v, true);
            Number("windSpeed", nameof(WeatherState.WindSpeed), () => WeatherState.WindSpeed, v => WeatherState.WindSpeed = v, 19.8693f, 0f, 60f).Slider(MenuPage.Surface, "Speed (m/s)", 0f, 40f, 1).In("m/s").AutoBy(nameof(WeatherState.WindSpeedAuto));
            Number("fallSpeed", nameof(WeatherState.FallSpeed), () => WeatherState.FallSpeed, v => WeatherState.FallSpeed = v, 3.0065f, 0f, 20f).Slider(MenuPage.Surface, "Fall speed (m/s)", 0f, 12f, 1).In("m/s").AutoBy(nameof(WeatherState.FallSpeedAuto)).ByPlanet(PlanetRule.Fall);
            Number("buildSeconds", nameof(WeatherState.BuildSeconds), () => WeatherState.BuildSeconds, v => WeatherState.BuildSeconds = v, 59.3357f, 1f, 3600f).Slider(MenuPage.Surface, "Build time (s)", 2f, 300f, 0).In("s").AutoBy(nameof(WeatherState.BuildAuto)).ByPlanet(PlanetRule.Same);
            Number("fadeSeconds", nameof(WeatherState.FadeSeconds), () => WeatherState.FadeSeconds, v => WeatherState.FadeSeconds = v, 120f, 1f, 36000f).Slider(MenuPage.Surface, "Fade time (s)", 2f, 900f, 0).In("s").AutoBy(nameof(WeatherState.FadeAuto)).ByPlanet(PlanetRule.Same);
            Number("scatter", nameof(WeatherState.Scatter), () => WeatherState.Scatter, v => WeatherState.Scatter = v, 0.3885f, 0f, 1f);
            Number("probe", nameof(WeatherState.Probe), () => WeatherState.Probe, v => WeatherState.Probe = v, 0.3882f, 0.1f, 2f);
            Number("rainDropSize", nameof(WeatherState.RainDropSize), () => WeatherState.RainDropSize, v => WeatherState.RainDropSize = v, 0.5816f, 0.4f, 3f).Slider(MenuPage.Surface, "Drop size", 0.4f, 3f, 2);
            Number("rainDropAmount", nameof(WeatherState.RainDropAmount), () => WeatherState.RainDropAmount, v => WeatherState.RainDropAmount = v, 15f, 0f, 20f).Slider(MenuPage.Surface, "Rain rate", 0f, 20f, 2).AutoBy(nameof(WeatherState.RainDropAmountAuto));
            Switch("rainDropAmountAuto", nameof(WeatherState.RainDropAmountAuto), () => WeatherState.RainDropAmountAuto, v => WeatherState.RainDropAmountAuto = v, true);
            Number("rainBend", nameof(WeatherState.RainBend), () => WeatherState.RainBend, v => WeatherState.RainBend = v, 1.139f, 0f, 3f).Slider(MenuPage.Surface, "Distortion", 0f, 3f, 2);
            Number("rainWindPush", nameof(WeatherState.RainWindPush), () => WeatherState.RainWindPush, v => WeatherState.RainWindPush = v, 1f, 0f, 4f);
            Number("rainPeakWind", nameof(WeatherState.RainPeakWind), () => WeatherState.RainPeakWind, v => WeatherState.RainPeakWind = v, 100f, 5f, 200f).Slider(MenuPage.Surface, "Peak wind (m/s)", 10f, 100f, 0).In("m/s");
            Number("rainFriction", nameof(WeatherState.RainFriction), () => WeatherState.RainFriction, v => WeatherState.RainFriction = v, 1.1222f, 0.25f, 4f).Slider(MenuPage.Surface, "Drop friction", 0.25f, 4f, 2);
            Number("rainWander", nameof(WeatherState.RainWander), () => WeatherState.RainWander, v => WeatherState.RainWander = v, 0.3835f, 0f, 2f).Slider(MenuPage.Surface, "Drop wander", 0f, 2f, 2);
            Number("rainVary", nameof(WeatherState.RainVary), () => WeatherState.RainVary, v => WeatherState.RainVary = v, 1.1005f, 0f, 1.5f).Slider(MenuPage.Surface, "Speed variation", 0f, 1.5f, 2);
            Number("rainSpread", nameof(WeatherState.RainSpread), () => WeatherState.RainSpread, v => WeatherState.RainSpread = v, 0.4583f, 0f, 2f).Slider(MenuPage.Surface, "Size spread", 0f, 2f, 2);
            Number("rainSmallGrip", nameof(WeatherState.RainSmallGrip), () => WeatherState.RainSmallGrip, v => WeatherState.RainSmallGrip = v, 1.7247f, 0f, 2f).Slider(MenuPage.Surface, "Small drop grip", 0f, 2f, 2);
            Number("rainJag", nameof(WeatherState.RainJag), () => WeatherState.RainJag, v => WeatherState.RainJag = v, 0.3426f, 0f, 2f).Slider(MenuPage.Surface, "Trail jaggedness", 0f, 2f, 2);
            Switch("rainDetailedSurfaces", nameof(WeatherState.RainDetailedSurfaces), () => WeatherState.RainDetailedSurfaces, v => WeatherState.RainDetailedSurfaces = v, true).Toggle(MenuPage.Surface, "Detailed surfaces");
            Number("rainMist", nameof(WeatherState.RainMist), () => WeatherState.RainMist, v => WeatherState.RainMist = v, 0.6574f, 0f, 1f).Slider(MenuPage.Surface, "Glass mist", 0f, 1f, 2);
            Number("rainWarble", nameof(WeatherState.RainFilm), () => WeatherState.RainFilm, v => WeatherState.RainFilm = v, 0f, 0f, 2f);
            Number("rainFrost", nameof(WeatherState.RainFrost), () => WeatherState.RainFrost, v => WeatherState.RainFrost = v, 0.1346f, 0f, 1f).Slider(MenuPage.Surface, "Glass frost", 0f, 1f, 2);
            Number("rainFrostSeconds", nameof(WeatherState.RainFrostSeconds), () => WeatherState.RainFrostSeconds, v => WeatherState.RainFrostSeconds = v, 9.4892f, 1f, 15f).Slider(MenuPage.Surface, "Frost and mist build time (s)", 1f, 15f, 1).In("s");
            Number("rainFrostHold", nameof(WeatherState.RainFrostHold), () => WeatherState.RainFrostHold, v => WeatherState.RainFrostHold = v, 3.948f, 0.25f, 6f).Slider(MenuPage.Surface, "Frost wind hold", 0.25f, 6f, 2);
            Switch("rainVisor", nameof(WeatherState.RainVisor), () => WeatherState.RainVisor, v => WeatherState.RainVisor = v, true).Toggle(MenuPage.Surface, "Helmet visor");
            Words("visorDirt", nameof(WeatherState.VisorDirt), () => WeatherState.VisorDirt, v => WeatherState.VisorDirt = v, "Lens dirt 1.jpg").Choice(MenuPage.Surface, "Lens dirt");
            Number("visorFocusBlur", nameof(WeatherState.VisorFocus), () => WeatherState.VisorFocus, v => WeatherState.VisorFocus = v, 0.2439f, 0f, 5f).Slider(MenuPage.Surface, "Visor focus blur", 0f, 5f, 2);
            Number("visorShake", nameof(WeatherState.VisorShake), () => WeatherState.VisorShake, v => WeatherState.VisorShake = v, 1.7556f, 0f, 4f).Slider(MenuPage.Surface, "Visor shake in wind", 0f, 4f, 2);
            Number("visorFringe", nameof(WeatherState.VisorFringe), () => WeatherState.VisorFringe, v => WeatherState.VisorFringe = v, 0.2076f, 0f, 3f).Slider(MenuPage.Surface, "Visor colour fringe", 0f, 3f, 2);
            Number("visorGrime", nameof(WeatherState.VisorGrime), () => WeatherState.VisorGrime, v => WeatherState.VisorGrime = v, 1.4619f, 0f, 2f).Slider(MenuPage.Surface, "Visor grime", 0f, 2f, 2);
            Number("visorGlare", nameof(WeatherState.VisorGlare), () => WeatherState.VisorGlare, v => WeatherState.VisorGlare = v, 0.177f, 0f, 3f).Slider(MenuPage.Surface, "Visor scratches", 0f, 3f, 2);
            Switch("visorBreathAuto", nameof(WeatherState.VisorBreathAuto), () => WeatherState.VisorBreathAuto, v => WeatherState.VisorBreathAuto = v, true);
            Number("visorBreathSpread", nameof(WeatherState.VisorBreathSpread), () => WeatherState.VisorBreathSpread, v => WeatherState.VisorBreathSpread = v, 0f, 0f, 1f).Slider(MenuPage.Surface, "Breath mist reach", 0f, 1f, 2);
            Number("wetShineFar", nameof(WeatherState.WetShineFar), () => WeatherState.WetShineFar, v => WeatherState.WetShineFar = v, 600f, 0f, 20000f).Slider(MenuPage.Surface, "Wet ground shines out to (m)", 0f, 5000f, 0).In("m");
            Number("puddleSize", nameof(WeatherState.PuddleSize), () => WeatherState.PuddleSize, v => WeatherState.PuddleSize = v, 4.119f, 0.1f, 20f).Slider(MenuPage.Surface, "Puddle size", 0.1f, 20f, 2);
            Number("puddleCover", nameof(WeatherState.PuddleCover), () => WeatherState.PuddleCover, v => WeatherState.PuddleCover = v, 0.4287f, 0f, 1f).Slider(MenuPage.Surface, "Puddle coverage", 0f, 1f, 2);
            Number("wetSheen", nameof(WeatherState.WetSheen), () => WeatherState.WetSheen, v => WeatherState.WetSheen = v, 0.3551f, 0f, 1f).Slider(MenuPage.Surface, "Wet sheen", 0f, 1f, 2);
            Number("skyMirrorDull", nameof(WeatherState.SkyMirrorDull), () => WeatherState.SkyMirrorDull, v => WeatherState.SkyMirrorDull = v, 2.5797f, 0f, 8f).Slider(MenuPage.Surface, "Reflection in wet surfaces", 0f, 8f, 2);
            Number("puddles", nameof(WeatherState.Puddles), () => WeatherState.Puddles, v => WeatherState.Puddles = v, 1f, 0f, 3f).Slider(MenuPage.Surface, "Puddles form at", 0f, 3f, 2);
            Number("skyLight", nameof(WeatherState.SkyLight), () => WeatherState.SkyLight, v => WeatherState.SkyLight = v, 0.0198f, 0f, 8f).Slider(MenuPage.Lighting, "Sky light on the world", 0f, 0.1f, 4);
            Number("skyMirror", nameof(WeatherState.SkyMirror), () => WeatherState.SkyMirror, v => WeatherState.SkyMirror = v, 22.4427f, 0f, 100f).Slider(MenuPage.Surface, "Puddle reflection brightness", 0f, 100f, 1);
            Number("skyMirrorSharp", nameof(WeatherState.SkyMirrorSharp), () => WeatherState.SkyMirrorSharp, v => WeatherState.SkyMirrorSharp = v, 1.0985f, 0.1f, 8f).Slider(MenuPage.Surface, "Puddle reflection sharpness", 0.1f, 8f, 2);
            Number("skyLightIndoors", nameof(WeatherState.SkyLightIndoors), () => WeatherState.SkyLightIndoors, v => WeatherState.SkyLightIndoors = v, 0.2755f, 0f, 1f).Slider(MenuPage.Lighting, "Sky light indoors", 0f, 1f, 2);
            Number("skyLightKeeps", nameof(WeatherState.SkyLightKeeps), () => WeatherState.SkyLightKeeps, v => WeatherState.SkyLightKeeps = v, 0f, 0f, 1f).Slider(MenuPage.Lighting, "Game's own fill light kept", 0f, 1f, 2);
            Number("rainStreakGrow", nameof(WeatherState.RainStreakGrow), () => WeatherState.RainStreakGrow, v => WeatherState.RainStreakGrow = v, 2.2315f, 0.1f, 6f).Slider(MenuPage.Precipitation, "Drop size with distance", 0.1f, 6f, 2);
            Number("rainStreakFar", nameof(WeatherState.RainStreakFar), () => WeatherState.RainStreakFar, v => WeatherState.RainStreakFar = v, 75.2509f, 35f, 600f).Slider(MenuPage.Precipitation, "Drop distance (m)", 35f, 600f, 0).In("m");
            Number("visorBreath", nameof(WeatherState.VisorBreath), () => WeatherState.VisorBreath, v => WeatherState.VisorBreath = v, 2f, 0f, 6f).Slider(MenuPage.Surface, "Visor breath mist", 0f, 6f, 2).AutoBy(nameof(WeatherState.VisorBreathAuto));
            Number("visorFrame", nameof(WeatherState.VisorFrame), () => WeatherState.VisorFrame, v => WeatherState.VisorFrame = v, 0.6216f, 0f, 1.5f).Slider(MenuPage.Surface, "Visor frame and tint", 0f, 1.5f, 2);
            Number("rainVisorBob", nameof(WeatherState.RainVisorBob), () => WeatherState.RainVisorBob, v => WeatherState.RainVisorBob = v, 0.4448f, 0f, 2f).Slider(MenuPage.Surface, "Visor head bob", 0f, 2f, 2);
            Number("rainVisorScale", nameof(WeatherState.RainVisorScale), () => WeatherState.RainVisorScale, v => WeatherState.RainVisorScale = v, 0.9097f, 0.55f, 3f).Slider(MenuPage.Surface, "Visor scale", 0.55f, 3f, 2);
            Number("rainVisorBend", nameof(WeatherState.RainVisorBend), () => WeatherState.RainVisorBend, v => WeatherState.RainVisorBend = v, 9.5948f, 0f, 20f).Slider(MenuPage.Surface, "Visor distortion", 0f, 20f, 1);
            Number("rainVisorAmount", nameof(WeatherState.RainVisorAmount), () => WeatherState.RainVisorAmount, v => WeatherState.RainVisorAmount = v, 5f, 0f, 5f).Slider(MenuPage.Surface, "Visor rain amount", 0f, 5f, 2);
            Number("rainGlint", nameof(WeatherState.RainGlint), () => WeatherState.RainGlint, v => WeatherState.RainGlint = v, 5f, 0f, 5f).Slider(MenuPage.Surface, "Lamp glints", 0f, 5f, 2);
            Switch("roofShelter", nameof(WeatherState.RoofShelter), () => WeatherState.RoofShelter, v => WeatherState.RoofShelter = v, true).Toggle(MenuPage.Surface, "Roofs keep the weather off");
            Number("rainLee", nameof(WeatherState.RainLee), () => WeatherState.RainLee, v => WeatherState.RainLee = v, 0.1856f, 0f, 1f).Slider(MenuPage.Surface, "Spray share", 0f, 1f, 2);
            Switch("skyModel", nameof(WeatherState.SkyModel), () => WeatherState.SkyModel, v => WeatherState.SkyModel = v, true).Toggle(MenuPage.Global, "Weather model");
            Switch("hideStock", nameof(WeatherState.HideStock), () => WeatherState.HideStock, v => WeatherState.HideStock = v, true).Toggle(MenuPage.Global, "Hide the game's own weather");
            Switch("typeAuto", nameof(WeatherState.TypeAuto), () => WeatherState.TypeAuto, v => WeatherState.TypeAuto = v, true).Toggle(MenuPage.Surface, "Rain or snow by temperature");
            Switch("intensityAuto", nameof(WeatherState.IntensityAuto), () => WeatherState.IntensityAuto, v => WeatherState.IntensityAuto = v, true);
            Switch("buildAuto", nameof(WeatherState.BuildAuto), () => WeatherState.BuildAuto, v => WeatherState.BuildAuto = v, true);
            Switch("fadeAuto", nameof(WeatherState.FadeAuto), () => WeatherState.FadeAuto, v => WeatherState.FadeAuto = v, true);
            Number("lightning", nameof(WeatherState.Lightning), () => WeatherState.Lightning, v => WeatherState.Lightning = v, 2.8349f, 0f, 100f).Slider(MenuPage.Precipitation, "Lightning", 0f, 100f, 1);
            Number("lightningColour", nameof(WeatherState.LightningColour), () => WeatherState.LightningColour, v => WeatherState.LightningColour = v, 2f, 0f, 2f).Slider(MenuPage.Precipitation, "Lightning colour", 0f, 2f, 2);
            Number("lightningGround", nameof(WeatherState.LightningGround), () => WeatherState.LightningGround, v => WeatherState.LightningGround = v, 0.567f, 0f, 20f).Slider(MenuPage.Precipitation, "Lightning on the ground", 0f, 20f, 2);
            Number("lightningReach", nameof(WeatherState.LightningReach), () => WeatherState.LightningReach, v => WeatherState.LightningReach = v, 1.3561f, 0.25f, 8f).Slider(MenuPage.Precipitation, "Lightning from convection", 0.25f, 8f, 2);
            Number("lightningLength", nameof(WeatherState.LightningLength), () => WeatherState.LightningLength, v => WeatherState.LightningLength = v, 0.6008f, 0.2f, 5f).Slider(MenuPage.Precipitation, "Flash length", 0.2f, 5f, 2);
            Number("lightningAcross", nameof(WeatherState.LightningAcross), () => WeatherState.LightningAcross, v => WeatherState.LightningAcross = v, 0.4062f, 0f, 1f).Slider(MenuPage.Precipitation, "Bolts across the sky", 0f, 1f, 2);
            Number("lightningBolts", nameof(WeatherState.LightningBolts), () => WeatherState.LightningBolts, v => WeatherState.LightningBolts = v, 0.0569f, 0f, 1f).Slider(MenuPage.Precipitation, "Bolts to ground", 0f, 1f, 2);
            Number("lightningLight", nameof(WeatherState.LightningLight), () => WeatherState.LightningLight, v => WeatherState.LightningLight = v, 0.9294f, 0f, 8f).Slider(MenuPage.Precipitation, "Lightning brightness", 0f, 8f, 2);
            Number("windHighGround", nameof(WeatherState.WindHighGround), () => WeatherState.WindHighGround, v => WeatherState.WindHighGround = v, 3000f, 0f, 20000f).Slider(MenuPage.Precipitation, "High-ground wind from (m)", 0f, 12000f, 0).In("m").ByPlanet(PlanetRule.Relief);
            Switch("skyBeforeGlass", nameof(WeatherState.SkyBeforeGlass), () => WeatherState.SkyBeforeGlass, v => WeatherState.SkyBeforeGlass = v, false).Toggle(MenuPage.Settings, "Sky drawn before glass and flames");
            Switch("runWhilePaused", nameof(WeatherState.RunWhilePaused), () => WeatherState.RunWhilePaused, v => WeatherState.RunWhilePaused = v, false).Toggle(MenuPage.Settings, "Weather runs while the game is paused");
            Switch("keepWithWorld", nameof(WeatherState.KeepWithWorld), () => WeatherState.KeepWithWorld, v => WeatherState.KeepWithWorld = v, true).Toggle(MenuPage.Settings, "Weather is kept with the world");
            Switch("thunderMade", nameof(WeatherState.ThunderMade), () => WeatherState.ThunderMade, v => WeatherState.ThunderMade = v, true).Toggle(MenuPage.Precipitation, "Thunder made from each flash");
            Switch("thunderHeadphones", nameof(WeatherState.ThunderHeadphones), () => WeatherState.ThunderHeadphones, v => WeatherState.ThunderHeadphones = v, true).Toggle(MenuPage.Precipitation, "Thunder for headphones");
            Number("thunderCrack", nameof(WeatherState.ThunderCrack), () => WeatherState.ThunderCrack, v => WeatherState.ThunderCrack = v, 1f, 0f, 3f).Slider(MenuPage.Precipitation, "Thunder crack", 0f, 3f, 2);
            Number("thunderPeals", nameof(WeatherState.ThunderPeals), () => WeatherState.ThunderPeals, v => WeatherState.ThunderPeals = v, 1.0042f, 0f, 3f).Slider(MenuPage.Precipitation, "Thunder peals", 0f, 3f, 2);
            Number("thunderWidth", nameof(WeatherState.ThunderWidth), () => WeatherState.ThunderWidth, v => WeatherState.ThunderWidth = v, 1.3557f, 0f, 2f).Slider(MenuPage.Precipitation, "Thunder width", 0f, 2f, 2);
            Number("thunderVolume", nameof(WeatherState.ThunderVolume), () => WeatherState.ThunderVolume, v => WeatherState.ThunderVolume = v, 2f, 0f, 2f).Slider(MenuPage.Precipitation, "Thunder volume", 0f, 2f, 2);
            Number("airStepsFar", nameof(WeatherState.AirStepsFar), () => WeatherState.AirStepsFar, v => WeatherState.AirStepsFar = v, 64f, 8f, 64f).Slider(MenuPage.Settings, "Far air steps", 8f, 64f, 0).RoundedOff();
            Number("rainVolume", nameof(WeatherState.RainVolume), () => WeatherState.RainVolume, v => WeatherState.RainVolume = v, 0.6368f, 0f, 2f).Slider(MenuPage.Precipitation, "Rain sound", 0f, 2f, 2);
            Number("windVolume", nameof(WeatherState.WindVolume), () => WeatherState.WindVolume, v => WeatherState.WindVolume = v, 0.6f, 0f, 2f).Slider(MenuPage.Precipitation, "Wind sound", 0f, 2f, 2);
            Number("gustiness", nameof(WeatherState.Gustiness), () => WeatherState.Gustiness, v => WeatherState.Gustiness = v, 1.5559f, 0f, 2f).Slider(MenuPage.Precipitation, "Gustiness", 0f, 2f, 2);
            Number("grassBend", nameof(WeatherState.GrassBend), () => WeatherState.GrassBend, v => WeatherState.GrassBend = v, 1.0164f, 0f, 3f).Slider(MenuPage.Precipitation, "Grass bend", 0f, 3f, 2);
            Number("dailyHeating", nameof(WeatherState.DailyHeating), () => WeatherState.DailyHeating, v => WeatherState.DailyHeating = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Daily heating", 0f, 3f, 2).OldOnly();
            Number("skySpeed", nameof(WeatherState.SkySpeed), () => WeatherState.SkySpeed, v => WeatherState.SkySpeed = v, 1f, 0f, 5000f).RatioSlider(MenuPage.Global, "Time speed (x)", 2000f).In("x").ByPlanet(PlanetRule.Same);
            // (How many times as deep as suits the planet the weather is: the factors below are worked out with it, so it has none itself. 2026-12-14.)
            Number("weatherDepth", nameof(WeatherState.WeatherDepth), () => WeatherState.WeatherDepth, v => WeatherState.WeatherDepth = v, 1f, 0f, 4f).Slider(MenuPage.Global, "Weather depth (x)", 0f, 2f, 2).In("x");
            Number("skySystems", nameof(WeatherState.SkySystems), () => WeatherState.SkySystems, v => WeatherState.SkySystems = v, 7f, 0f, 10f).Slider(MenuPage.Global, "Pressure systems", 0f, 10f, 0).OldOnly();
            Whole("skyShow", nameof(WeatherState.SkyShow), () => WeatherState.SkyShow, v => WeatherState.SkyShow = v, 0, ConditionViews.Names.Length - 1f).Choice(MenuPage.Global, "Show", ConditionViews.Names);
            Number("skyHeightGround", nameof(WeatherState.SkyHeight), () => WeatherState.SkyHeight, v => WeatherState.SkyHeight = v, 2000f, 50f, 30000f).Slider(MenuPage.Clouds, "Lowest cloud base (m)", 50f, 15000f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Switch("skyDrive", nameof(WeatherState.SkyDrive), () => WeatherState.SkyDrive, v => WeatherState.SkyDrive = v, true).Toggle(MenuPage.Global, "Model drives the weather here");
            Number("cloudLight", nameof(WeatherState.SkyBright), () => WeatherState.SkyBright, v => WeatherState.SkyBright = v, 1f, 0f, 8f).Slider(MenuPage.Clouds, "Cloud brightness", 0f, 4f, 2).OldOnly();
            Number("skyDensity", nameof(WeatherState.SkyOpacity), () => WeatherState.SkyOpacity, v => WeatherState.SkyOpacity = v, 1f, 0.05f, 4f).Slider(MenuPage.Clouds, "Cloud density", 0.05f, 4f, 2).ByPlanet(PlanetRule.PerMetre).OldOnly();
            Number("skyDepth", nameof(WeatherState.SkyDepth), () => WeatherState.SkyDepth, v => WeatherState.SkyDepth = v, 3500f, 300f, 12000f).Slider(MenuPage.Clouds, "Cloud depth (m)", 300f, 12000f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Number("skySteps", nameof(WeatherState.SkySteps), () => WeatherState.SkySteps, v => WeatherState.SkySteps = v, 128f, 8f, 128f).Slider(MenuPage.Settings, "Most steps on a line", 16f, 128f, 0).ResetsTo(64f);
            Number("cloudGroundShadow", nameof(WeatherState.CloudGroundShadow), () => WeatherState.CloudGroundShadow, v => WeatherState.CloudGroundShadow = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Shadows on the ground", 0f, 1f, 2);
            Number("cloudRays", nameof(WeatherState.CloudRays), () => WeatherState.CloudRays, v => WeatherState.CloudRays = v, 1.4681f, 0f, 12f).Slider(MenuPage.Lighting, "Shafts of light", 0f, 10f, 1);
            Switch("ownAir", nameof(WeatherState.OwnAir), () => WeatherState.OwnAir, v => WeatherState.OwnAir = v, true).Toggle(MenuPage.Atmosphere, "Our own air");
            Switch("tintGameSun", nameof(WeatherState.TintGameSun), () => WeatherState.TintGameSun, v => WeatherState.TintGameSun = v, true).Toggle(MenuPage.Atmosphere, "Sunlight on the world takes the air's colour");
            Number("airLight", nameof(WeatherState.AirBright), () => WeatherState.AirBright, v => WeatherState.AirBright = v, 1.7f, 0f, 50f).RatioSlider(MenuPage.Atmosphere, "Air brightness", 50f);
            Number("airMist", nameof(WeatherState.AirMist), () => WeatherState.AirMist, v => WeatherState.AirMist = v, 9.7353f, 0f, 40f).Slider(MenuPage.Atmosphere, "Haze intensity", 0f, 30f, 1).ByPlanet(PlanetRule.PerMetre);
            Number("airDepth", nameof(WeatherState.AirDepth), () => WeatherState.AirDepth, v => WeatherState.AirDepth = v, 3109.218f, 1000f, 12000f).Slider(MenuPage.Atmosphere, "Air depth (m)", 1000f, 12000f, 0).In("m").ByPlanet(PlanetRule.AirDepth);
            Number("airHorizon", nameof(WeatherState.AirHorizon), () => WeatherState.AirHorizon, v => WeatherState.AirHorizon = v, 12f, 1f, 20f).Slider(MenuPage.Atmosphere, "Density fall off", 1f, 12f, 1);
            Number("baseFollow", nameof(WeatherState.BaseFollow), () => WeatherState.BaseFollow, v => WeatherState.BaseFollow = v, 0.6f, 0f, 1f).Slider(MenuPage.Clouds, "Base follows high ground", 0f, 1f, 2).OldOnly();
            Number("airMistHeight", nameof(WeatherState.AirMistHeight), () => WeatherState.AirMistHeight, v => WeatherState.AirMistHeight = v, 785.4349f, 50f, 10000f).Slider(MenuPage.Atmosphere, "Haze height (m)", 100f, 6000f, 0).In("m").ByPlanet(PlanetRule.AirDepth);
            Number("airMistSharp", nameof(WeatherState.AirMistSharp), () => WeatherState.AirMistSharp, v => WeatherState.AirMistSharp = v, 1.3356f, 0.3f, 6f).Slider(MenuPage.Atmosphere, "Haze fall off", 0.3f, 5f, 2);
            Number("airMistContrast", nameof(WeatherState.AirMistContrast), () => WeatherState.AirMistContrast, v => WeatherState.AirMistContrast = v, 5f, 0f, 6f).Slider(MenuPage.Atmosphere, "Haze humidity contrast", 0f, 5f, 2);
            Number("airMistPatchy", nameof(WeatherState.AirMistPatchy), () => WeatherState.AirMistPatchy, v => WeatherState.AirMistPatchy = v, 1f, 0f, 1f).Slider(MenuPage.Atmosphere, "Haze extra patchiness", 0f, 1f, 2);
            Switch("cloudSunShadow", nameof(WeatherState.CloudSunShadow), () => WeatherState.CloudSunShadow, v => WeatherState.CloudSunShadow = v, true).Toggle(MenuPage.Lighting, "Shadows in the game's sunlight");
            // The new weather system.
            // The controls of the new weather (WeatherState.Model.cs, AirControls.cs): each multiplies what is real. 1 is the planet as it is, 0 none of it.
            Number("modelMoisture", nameof(WeatherState.ModelMoisture), () => WeatherState.ModelMoisture, v => WeatherState.ModelMoisture = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Moisture (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelRain", nameof(WeatherState.ModelRain), () => WeatherState.ModelRain, v => WeatherState.ModelRain = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Rain and snow (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelWind", nameof(WeatherState.ModelWind), () => WeatherState.ModelWind, v => WeatherState.ModelWind = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Wind (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelHeat", nameof(WeatherState.ModelHeat), () => WeatherState.ModelHeat, v => WeatherState.ModelHeat = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Sun's heat (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelHigh", nameof(WeatherState.ModelHigh), () => WeatherState.ModelHigh, v => WeatherState.ModelHigh = v, 1f, 0f, 3f).Slider(MenuPage.Global, "High cloud (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelDust", nameof(WeatherState.ModelDust), () => WeatherState.ModelDust, v => WeatherState.ModelDust = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Dust storms (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelSpin", nameof(WeatherState.ModelSpin), () => WeatherState.ModelSpin, v => WeatherState.ModelSpin = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Planet's spin (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelRising", nameof(WeatherState.ModelRising), () => WeatherState.ModelRising, v => WeatherState.ModelRising = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Rising air (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelInstability", nameof(WeatherState.ModelInstability), () => WeatherState.ModelInstability, v => WeatherState.ModelInstability = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Thunderstorms (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelLid", nameof(WeatherState.ModelLid), () => WeatherState.ModelLid, v => WeatherState.ModelLid = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Lid on the heaps (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelLowsLikely", nameof(WeatherState.ModelLowsLikely), () => WeatherState.ModelLowsLikely, v => WeatherState.ModelLowsLikely = v, 1f, 0f, 3f).Slider(MenuPage.Global, "How many lows (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelLowsSize", nameof(WeatherState.ModelLowsSize), () => WeatherState.ModelLowsSize, v => WeatherState.ModelLowsSize = v, 1f, 0f, 3f).Slider(MenuPage.Global, "How wide lows are (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("modelLowsStrength", nameof(WeatherState.ModelLowsStrength), () => WeatherState.ModelLowsStrength, v => WeatherState.ModelLowsStrength = v, 1f, 0f, 3f).Slider(MenuPage.Global, "How strong lows are (x)", 0f, 3f, 2).In("x").NewOnly();
            Number("wxCellSize", nameof(WeatherState.WxCellSize), () => WeatherState.WxCellSize, v => WeatherState.WxCellSize = v, 1f, 0.25f, 4f).Slider(MenuPage.Global, "Cell size (x)", 0.25f, 3f, 2).NewOnly();
            Number("wxCellLife", nameof(WeatherState.WxCellLife), () => WeatherState.WxCellLife, v => WeatherState.WxCellLife = v, 1f, 0.1f, 10f).Slider(MenuPage.Global, "Cell life (x)", 0.1f, 4f, 2).NewOnly();
            Number("wxCloudSolid", nameof(WeatherState.WxCloudSolid), () => WeatherState.WxCloudSolid, v => WeatherState.WxCloudSolid = v, 1f, 0.05f, 10f).Slider(MenuPage.Clouds, "Cloud thickness to light (x)", 0.1f, 4f, 2).NewOnly();
            Number("wxCloudBright", nameof(WeatherState.WxCloudBright), () => WeatherState.WxCloudBright, v => WeatherState.WxCloudBright = v, 1f, 0f, 8f).Slider(MenuPage.Clouds, "Brightness (x)", 0f, 4f, 2).NewOnly();
            Number("wxUnderlight", nameof(WeatherState.WxUnderlight), () => WeatherState.WxUnderlight, v => WeatherState.WxUnderlight = v, 1f, 0f, 4f).Slider(MenuPage.Clouds, "Light from sky and ground (x)", 0f, 2f, 2).NewOnly();
            Switch("wxEdges", nameof(WeatherState.WxEdges), () => WeatherState.WxEdges, v => WeatherState.WxEdges = v, true).Toggle(MenuPage.Clouds, "Edges").NewOnly();
            Switch("wxShowLooks", nameof(WeatherState.WxShowLooks), () => WeatherState.WxShowLooks, v => WeatherState.WxShowLooks = v, false).Toggle(MenuPage.Clouds, "Colour each look").NewOnly();
            // (What the owner sets for each look of the edges. It is kept in CloudLooks and not in WeatherState, so it has no field here; nor does it go by the planet: CloudLooks scales what it multiplies. The menu takes the same labels and ranges from there.)
            for (int k = 0; k < CloudLooks.Looks; k++)
                for (int n = 0; n < CloudLooks.Sliders; n++)
                {
                    float[] of = CloudLooks.Set[k];
                    int at = n;
                    Number("wxEdge" + CloudLooks.Keys[k] + CloudLooks.SetKey(k, n), null, () => of[at], v => of[at] = v, 1f, CloudLooks.Least[n], CloudLooks.Most[n]).Slider(MenuPage.Clouds, CloudLooks.Label(k, n), CloudLooks.Least[n], CloudLooks.Most[n], 2).In("x").NewOnly();
                }

            Switch("lightVolume", nameof(WeatherState.LightVolume), () => WeatherState.LightVolume, v => WeatherState.LightVolume = v, true).Toggle(MenuPage.Lighting, "Shared light volume");
            Switch("groundShadowFromVolume", nameof(WeatherState.GroundShadowFromVolume), () => WeatherState.GroundShadowFromVolume, v => WeatherState.GroundShadowFromVolume = v, true).Toggle(MenuPage.Lighting, "Ground shadow from the light volume");
            Switch("trustKeptStill", nameof(WeatherState.TrustKeptStill), () => WeatherState.TrustKeptStill, v => WeatherState.TrustKeptStill = v, true).Toggle(MenuPage.Settings, "Keep thin cloud while the camera is still");
            Switch("steadyJoin", nameof(WeatherState.SteadyJoin), () => WeatherState.SteadyJoin, v => WeatherState.SteadyJoin = v, true).Toggle(MenuPage.Settings, "Steady clouds at a large draw scale");
            Number("outlineSoftness", nameof(WeatherState.OutlineSoftness), () => WeatherState.OutlineSoftness, v => WeatherState.OutlineSoftness = v, 1f, 0f, 3f).Slider(MenuPage.Settings, "Outline softening", 0f, 3f, 2);
            Number("outlineSharpness", nameof(WeatherState.OutlineSharpness), () => WeatherState.OutlineSharpness, v => WeatherState.OutlineSharpness = v, 0.4565f, 0f, 4f).Slider(MenuPage.Settings, "Outline sharpness", 0f, 4f, 1);
            Switch("smoothThinOutlines", nameof(WeatherState.SmoothThinOutlines), () => WeatherState.SmoothThinOutlines, v => WeatherState.SmoothThinOutlines = v, false).Toggle(MenuPage.Settings, "Thin and overlapping outlines too");
            Switch("smoothOutlines", nameof(WeatherState.SmoothOutlines), () => WeatherState.SmoothOutlines, v => WeatherState.SmoothOutlines = v, true).Toggle(MenuPage.Settings, "Smooth cloud outlines");
            Number("pixelShare", nameof(WeatherState.PixelShare), () => WeatherState.PixelShare, v => WeatherState.PixelShare = v, 0f, 0f, 2f).Slider(MenuPage.Settings, "Shared with neighbouring pixels (pixels)", 0f, 2f, 2);
            Switch("skipClearAir", nameof(WeatherState.SkipClearAir), () => WeatherState.SkipClearAir, v => WeatherState.SkipClearAir = v, true).Toggle(MenuPage.Settings, "Skip clear air above the cloud");
            Number("detailBySteps", nameof(WeatherState.DetailBySteps), () => WeatherState.DetailBySteps, v => WeatherState.DetailBySteps = v, 0f, 0f, 3f).Slider(MenuPage.Settings, "Detail the steps can find", 0f, 3f, 2);
            Switch("airGrid", nameof(WeatherState.AirGrid), () => WeatherState.AirGrid, v => WeatherState.AirGrid = v, true).Toggle(MenuPage.Lighting, "Air grid");
            Number("airGridWide", nameof(WeatherState.AirGridWide), () => WeatherState.AirGridWide, v => WeatherState.AirGridWide = v, 320f, 64f, 320f).Slider(MenuPage.Lighting, "Air grid: places across", 64f, 320f, 0);
            Number("airGridSheets", nameof(WeatherState.AirGridSheets), () => WeatherState.AirGridSheets, v => WeatherState.AirGridSheets = v, 128f, 16f, 128f).Slider(MenuPage.Lighting, "Air grid: sheets in depth", 16f, 128f, 0);
            Number("lightVolSide", nameof(WeatherState.LightVolSide), () => WeatherState.LightVolSide, v => WeatherState.LightVolSide = v, 384f, 64f, 384f).Slider(MenuPage.Lighting, "Cells across", 64f, 384f, 0);
            Number("lightVolLevels", nameof(WeatherState.LightVolLevels), () => WeatherState.LightVolLevels, v => WeatherState.LightVolLevels = v, 64f, 8f, 64f).Slider(MenuPage.Lighting, "Levels", 8f, 64f, 0);
            Number("lightVolFrames", nameof(WeatherState.LightVolFrames), () => WeatherState.LightVolFrames, v => WeatherState.LightVolFrames = v, 54.3852f, 1f, 64f).Slider(MenuPage.Lighting, "Worked out afresh over (frames)", 1f, 64f, 0);
            Number("cloudOvercast", nameof(WeatherState.CloudOvercast), () => WeatherState.CloudOvercast, v => WeatherState.CloudOvercast = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Overcast dimming", 0f, 1f, 2);
            Number("cloudHaze", nameof(WeatherState.CloudHaze), () => WeatherState.CloudHaze, v => WeatherState.CloudHaze = v, 2.0742f, 0f, 8f).Slider(MenuPage.Atmosphere, "Density", 0f, 4f, 2);
            Number("sunsetDepth", nameof(WeatherState.CloudSunset), () => WeatherState.CloudSunset, v => WeatherState.CloudSunset = v, 4f, 0f, 4f).Slider(MenuPage.Atmosphere, "Sunset colour", 0f, 4f, 2);
            Number("sunsetWorld", nameof(WeatherState.SunsetWorld), () => WeatherState.SunsetWorld, v => WeatherState.SunsetWorld = v, 0.02f, 0.01f, 4f).Slider(MenuPage.Atmosphere, "Sunset band (world size)", 0.02f, 2f, 2);
            Number("cloudSharp", nameof(WeatherState.CloudSharp), () => WeatherState.CloudSharp, v => WeatherState.CloudSharp = v, 2f, 1f, 16f).Slider(MenuPage.Clouds, "Edge hardness", 1f, 12f, 1).OldOnly();
            // The new drawing of the cloud (CloudDraw.cs). cloudDrawNew has no row until the gate is passed.
            Switch("cloudDrawNew", nameof(WeatherState.CloudDrawNew), () => WeatherState.CloudDrawNew, v => WeatherState.CloudDrawNew = v, false);
            Number("drawDetail", nameof(WeatherState.DrawDetail), () => WeatherState.DrawDetail, v => WeatherState.DrawDetail = v, 1f, 0.25f, 4f).Slider(MenuPage.Settings, "Detail", 0.25f, 4f, 2);
            Number("drawSlide", nameof(WeatherState.DrawSlide), () => WeatherState.DrawSlide, v => WeatherState.DrawSlide = v, 1f, 0.25f, 4f).Slider(MenuPage.Settings, "The far map comes nearer", 0.25f, 4f, 2);
            Number("drawFixed", nameof(WeatherState.DrawFixed), () => WeatherState.DrawFixed, v => WeatherState.DrawFixed = v, 0f, 0f, 50f).Slider(MenuPage.Settings, "Change at a fixed distance (km, 0: by itself)", 0f, 50f, 1);
            Whole("drawShow", nameof(WeatherState.DrawShow), () => WeatherState.DrawShow, v => WeatherState.DrawShow = v, 0, 5f).Choice(MenuPage.Settings, "Show who draws what", Sky.DrawShowNames);
            Number("cloudScale", nameof(WeatherState.CloudScale), () => WeatherState.CloudScale, v => WeatherState.CloudScale = v, 5.7879f, 1f, 8f).Slider(MenuPage.Settings, "Draw scale (1/x)", 1f, 8f, 0);
            Number("cloudFrames", nameof(WeatherState.CloudFrames), () => WeatherState.CloudFrames, v => WeatherState.CloudFrames = v, 1f, 1f, 256f).Slider(MenuPage.Settings, "Build-up (frames)", 1f, 128f, 0);
            Number("shape1Size", nameof(WeatherState.Shape1Size), () => WeatherState.Shape1Size, v => WeatherState.Shape1Size = v, 6000f, 200f, 20000f).Slider(MenuPage.Clouds, "Size (m)", 500f, 12000f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Number("shape1Strength", nameof(WeatherState.Shape1Strength), () => WeatherState.Shape1Strength, v => WeatherState.Shape1Strength = v, 0.5f, 0f, 1f).Slider(MenuPage.Clouds, "Strength", 0f, 1f, 2).OldOnly();
            Number("shape2Size", nameof(WeatherState.Shape2Size), () => WeatherState.Shape2Size, v => WeatherState.Shape2Size = v, 1800f, 100f, 8000f).Slider(MenuPage.Clouds, "Size (m)", 200f, 4000f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Number("shape2Strength", nameof(WeatherState.Shape2Strength), () => WeatherState.Shape2Strength, v => WeatherState.Shape2Strength = v, 1f, 0f, 1f).Slider(MenuPage.Clouds, "Strength", 0f, 1f, 2).OldOnly();
            Number("shape3Size", nameof(WeatherState.Shape3Size), () => WeatherState.Shape3Size, v => WeatherState.Shape3Size = v, 350f, 20f, 2000f).Slider(MenuPage.Clouds, "Size (m)", 50f, 1200f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Number("shape3Strength", nameof(WeatherState.Shape3Strength), () => WeatherState.Shape3Strength, v => WeatherState.Shape3Strength = v, 0.5f, 0f, 1f).Slider(MenuPage.Clouds, "Strength", 0f, 1f, 2).OldOnly();
            Number("shape4Size", nameof(WeatherState.Shape4Size), () => WeatherState.Shape4Size, v => WeatherState.Shape4Size = v, 80f, 5f, 500f).Slider(MenuPage.Clouds, "Size (m)", 15f, 300f, 0).In("m").ByPlanet(PlanetRule.AirDepthLess).OldOnly();
            Number("shape4Strength", nameof(WeatherState.Shape4Strength), () => WeatherState.Shape4Strength, v => WeatherState.Shape4Strength = v, 0.3f, 0f, 1f).Slider(MenuPage.Clouds, "Strength", 0f, 1f, 2).OldOnly();
            Number("cloudCover", nameof(WeatherState.CloudCover), () => WeatherState.CloudCover, v => WeatherState.CloudCover = v, 2.4f, 0.1f, 10f).Slider(MenuPage.Clouds, "Cover from the model", 0.5f, 6f, 1).OldOnly();
            Number("topSize", nameof(WeatherState.TopSize), () => WeatherState.TopSize, v => WeatherState.TopSize = v, 1500f, 100f, 20000f).Slider(MenuPage.Clouds, "Top height size (m)", 100f, 20000f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Number("topErosion", nameof(WeatherState.TopErosion), () => WeatherState.TopErosion, v => WeatherState.TopErosion = v, 1f, 0f, 4f).Slider(MenuPage.Clouds, "Top erosion", 0f, 4f, 2).OldOnly();
            Number("cloudAmbientColour", nameof(WeatherState.CloudAmbientColour), () => WeatherState.CloudAmbientColour, v => WeatherState.CloudAmbientColour = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Sky and ground colour on cloud", 0f, 4f, 2).OldOnly();
            Number("driveRising", nameof(WeatherState.DriveRising), () => WeatherState.DriveRising, v => WeatherState.DriveRising = v, 0.6f, 0f, 1f).Slider(MenuPage.Clouds, "Rising air: heaped or flat", 0f, 1f, 2).OldOnly();
            Number("driveDry", nameof(WeatherState.DriveDry), () => WeatherState.DriveDry, v => WeatherState.DriveDry = v, 0.6f, 0f, 1f).Slider(MenuPage.Clouds, "Dry air: eroded or full", 0f, 1f, 2).OldOnly();
            Number("driveWind", nameof(WeatherState.DriveWind), () => WeatherState.DriveWind, v => WeatherState.DriveWind = v, 0.5f, 0f, 1f).Slider(MenuPage.Clouds, "Wind: ragged", 0f, 1f, 2).OldOnly();
            Number("cellSpacing", nameof(WeatherState.CellSpacing), () => WeatherState.CellSpacing, v => WeatherState.CellSpacing = v, 3000f, 800f, 20000f).Slider(MenuPage.Clouds, "Cell spacing (m)", 800f, 20000f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Number("cellWidth", nameof(WeatherState.CellWidth), () => WeatherState.CellWidth, v => WeatherState.CellWidth = v, 0.7f, 0.1f, 1.5f).Slider(MenuPage.Clouds, "Cell width", 0.1f, 1.5f, 2).OldOnly();
            Number("cellVariety", nameof(WeatherState.CellVariety), () => WeatherState.CellVariety, v => WeatherState.CellVariety = v, 0.5f, 0f, 1f).Slider(MenuPage.Clouds, "Size variety", 0f, 1f, 2).OldOnly();
            Number("cellTurrets", nameof(WeatherState.CellTurrets), () => WeatherState.CellTurrets, v => WeatherState.CellTurrets = v, 0.5f, 0f, 1f).Slider(MenuPage.Clouds, "Turrets", 0f, 1f, 2).OldOnly();
            Number("cellHighGround", nameof(WeatherState.CellHighGround), () => WeatherState.CellHighGround, v => WeatherState.CellHighGround = v, 0f, 0f, 2f).Slider(MenuPage.Clouds, "High ground favoured", 0f, 2f, 2).OldOnly();
            Number("cellDrift", nameof(WeatherState.CellDrift), () => WeatherState.CellDrift, v => WeatherState.CellDrift = v, 1f, 0f, 3f).Slider(MenuPage.Clouds, "Drift with the wind", 0f, 3f, 2).OldOnly();
            Number("cellLean", nameof(WeatherState.CellLean), () => WeatherState.CellLean, v => WeatherState.CellLean = v, 0.5f, 0f, 2f).Slider(MenuPage.Clouds, "Lean with the wind", 0f, 2f, 2).OldOnly();
            Number("topPuff", nameof(WeatherState.TopPuff), () => WeatherState.TopPuff, v => WeatherState.TopPuff = v, 1f, 0f, 3f).Slider(MenuPage.Clouds, "Top height variation", 0f, 3f, 2).OldOnly();
            Number("cloudShallow", nameof(WeatherState.CloudShallow), () => WeatherState.CloudShallow, v => WeatherState.CloudShallow = v, 0.3f, 0.05f, 1f).Slider(MenuPage.Clouds, "Fair-weather height", 0.05f, 1f, 2).OldOnly();
            Number("liftRise", nameof(WeatherState.CloudRise), () => WeatherState.CloudRise, v => WeatherState.CloudRise = v, 2f, 0f, 8f).Slider(MenuPage.Clouds, "Rise with rising air", 0f, 6f, 1).OldOnly();
            Number("shape1Reach", nameof(WeatherState.Shape1Reach), () => WeatherState.Shape1Reach, v => WeatherState.Shape1Reach = v, 2f, 0.05f, 2f).Slider(MenuPage.Clouds, "Reach", 0.1f, 2f, 2).OldOnly();
            Number("shape2Reach", nameof(WeatherState.Shape2Reach), () => WeatherState.Shape2Reach, v => WeatherState.Shape2Reach = v, 2f, 0.05f, 2f).Slider(MenuPage.Clouds, "Reach", 0.1f, 2f, 2).OldOnly();
            Number("shape3Reach", nameof(WeatherState.Shape3Reach), () => WeatherState.Shape3Reach, v => WeatherState.Shape3Reach = v, 0.7f, 0.05f, 2f).Slider(MenuPage.Clouds, "Reach", 0.1f, 2f, 2).OldOnly();
            Number("shape4Reach", nameof(WeatherState.Shape4Reach), () => WeatherState.Shape4Reach, v => WeatherState.Shape4Reach = v, 0.7f, 0.05f, 2f).Slider(MenuPage.Clouds, "Reach", 0.1f, 2f, 2).OldOnly();
            Whole("shape3Kind", nameof(WeatherState.Shape3Kind), () => WeatherState.Shape3Kind, v => WeatherState.Shape3Kind = v, 0, 3f).Choice(MenuPage.Clouds, "Noise", NoiseKinds).OldOnly();
            Whole("shape4Kind", nameof(WeatherState.Shape4Kind), () => WeatherState.Shape4Kind, v => WeatherState.Shape4Kind = v, 0, 3f).Choice(MenuPage.Clouds, "Noise", NoiseKinds).OldOnly();
            Number("shape1Round", nameof(WeatherState.Shape1Round), () => WeatherState.Shape1Round, v => WeatherState.Shape1Round = v, 0.48f, 0f, 1f).Slider(MenuPage.Clouds, "Roundness", 0f, 1f, 2).OldOnly();
            Number("shape2Round", nameof(WeatherState.Shape2Round), () => WeatherState.Shape2Round, v => WeatherState.Shape2Round = v, 0.48f, 0f, 1f).Slider(MenuPage.Clouds, "Roundness", 0f, 1f, 2).OldOnly();
            Number("stepNear", nameof(WeatherState.StepNear), () => WeatherState.StepNear, v => WeatherState.StepNear = v, 20f, 20f, 500f).Slider(MenuPage.Settings, "Step at your position (m)", 20f, 300f, 0).In("m").ByPlanet(PlanetRule.AirDepthLess);
            Number("stepFar", nameof(WeatherState.StepFar), () => WeatherState.StepFar, v => WeatherState.StepFar = v, 3000f, 20f, 5000f).Slider(MenuPage.Settings, "Step at the far distance (m)", 50f, 3000f, 0).In("m");
            Number("stepFarAt", nameof(WeatherState.StepFarAt), () => WeatherState.StepFarAt, v => WeatherState.StepFarAt = v, 150000f, 1000f, 200000f).Slider(MenuPage.Settings, "Far distance (km)", 2f, 150f, 0).Shown(0.001f).In("km");
            Number("convectionSize", nameof(WeatherState.ConvectionSize), () => WeatherState.ConvectionSize, v => WeatherState.ConvectionSize = v, 1110.897f, 200f, 20000f).ByPlanet(PlanetRule.AirDepth);
            Number("towerEdgeRise", nameof(WeatherState.TowerEdgeRise), () => WeatherState.TowerEdgeRise, v => WeatherState.TowerEdgeRise = v, 2f, 1f, 10f).Slider(MenuPage.Clouds, "Edge 1 rises faster (x)", 1f, 10f, 1).In("x").OldOnly();
            Number("precipDensity", nameof(WeatherState.PrecipDensity), () => WeatherState.PrecipDensity, v => WeatherState.PrecipDensity = v, 10f, 0f, 10f).Slider(MenuPage.Precipitation, "Amount", 0f, 10f, 2);
            Number("precipSharp", nameof(WeatherState.PrecipSharp), () => WeatherState.PrecipSharp, v => WeatherState.PrecipSharp = v, 15.4933f, 0.25f, 20f).Slider(MenuPage.Precipitation, "Edge sharpness", 0.25f, 20f, 2);
            Number("precipRipple", nameof(WeatherState.PrecipRipple), () => WeatherState.PrecipRipple, v => WeatherState.PrecipRipple = v, 0.514f, 0f, 3f).Slider(MenuPage.Precipitation, "Gust sheets", 0f, 3f, 2);
            Number("rainStreakBend", nameof(WeatherState.RainStreakBend), () => WeatherState.RainStreakBend, v => WeatherState.RainStreakBend = v, 7.2366f, 0f, 8f).Slider(MenuPage.Precipitation, "Drop distortion", 0f, 8f, 2);
            Number("rainStreakLength", nameof(WeatherState.RainStreakLength), () => WeatherState.RainStreakLength, v => WeatherState.RainStreakLength = v, 0.1f, 0.1f, 6f).Slider(MenuPage.Precipitation, "Drop length (x)", 0.1f, 6f, 2).In("x");
            Number("rainStreakSpeed", nameof(WeatherState.RainStreakSpeed), () => WeatherState.RainStreakSpeed, v => WeatherState.RainStreakSpeed = v, 1f, 0.05f, 4f).Slider(MenuPage.Precipitation, "Drop speed (x)", 0.05f, 4f, 2).In("x");
            Number("rainStreakWidth", nameof(WeatherState.RainStreakWidth), () => WeatherState.RainStreakWidth, v => WeatherState.RainStreakWidth = v, 3.241f, 0.2f, 8f).Slider(MenuPage.Precipitation, "Drop thickness (x)", 0.2f, 8f, 2).In("x");
            Number("rainStreakShow", nameof(WeatherState.RainStreakShow), () => WeatherState.RainStreakShow, v => WeatherState.RainStreakShow = v, 1.6085f, 0f, 4f).Slider(MenuPage.Precipitation, "Drop opacity (x)", 0f, 4f, 2).In("x");
            Number("rainStreaks", nameof(WeatherState.RainStreaks), () => WeatherState.RainStreaks, v => WeatherState.RainStreaks = v, 3.9676f, 0f, 200f).Slider(MenuPage.Precipitation, "Falling drops", 0f, 200f, 1);
            Number("rainStreakLamp", nameof(WeatherState.RainStreakLamp), () => WeatherState.RainStreakLamp, v => WeatherState.RainStreakLamp = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Lamp light on drops", 0f, 4f, 2);
            Number("rainStreakLight", nameof(WeatherState.RainStreakLight), () => WeatherState.RainStreakLight, v => WeatherState.RainStreakLight = v, 0.0807f, 0f, 4f).Slider(MenuPage.Precipitation, "Drop brightness", 0f, 4f, 2);
            Number("snowFlakes", nameof(WeatherState.SnowFlakes), () => WeatherState.SnowFlakes, v => WeatherState.SnowFlakes = v, 0.7323f, 0f, 40f).Slider(MenuPage.Precipitation, "Falling flakes", 0f, 40f, 1).WhenRead(() => _snowHasItsOwn = true);
            Number("snowDrift", nameof(WeatherState.SnowDrift), () => WeatherState.SnowDrift, v => WeatherState.SnowDrift = v, 0f, 0f, 5f).Slider(MenuPage.Precipitation, "Blowing snow", 0f, 5f, 2);
            Number("snowDriftHeight", nameof(WeatherState.SnowDriftHeight), () => WeatherState.SnowDriftHeight, v => WeatherState.SnowDriftHeight = v, 5f, 0.5f, 40f).Slider(MenuPage.Precipitation, "Blowing snow depth (m)", 0.5f, 40f, 1).In("m").ByPlanet(PlanetRule.Same);
            Number("snowBright", nameof(WeatherState.SnowBright), () => WeatherState.SnowBright, v => WeatherState.SnowBright = v, 8f, 0.6f, 8f).Slider(MenuPage.Surface, "Snow brightness on the ground", 0.6f, 8f, 2);
            Number("snowDriftBright", nameof(WeatherState.SnowDriftBright), () => WeatherState.SnowDriftBright, v => WeatherState.SnowDriftBright = v, 1f, 0f, 5f).Slider(MenuPage.Precipitation, "Blowing snow brightness", 0f, 5f, 2);
            Number("snowDriftWhite", nameof(WeatherState.SnowDriftWhite), () => WeatherState.SnowDriftWhite, v => WeatherState.SnowDriftWhite = v, 0.6f, 0f, 1f).Slider(MenuPage.Precipitation, "Blowing snow whiteness", 0f, 1f, 2);
            Number("snowDriftLikely", nameof(WeatherState.SnowDriftLikely), () => WeatherState.SnowDriftLikely, v => WeatherState.SnowDriftLikely = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Blowing snow likelihood", 0f, 4f, 2);
            Number("snowDriftFar", nameof(WeatherState.SnowDriftFar), () => WeatherState.SnowDriftFar, v => WeatherState.SnowDriftFar = v, 300f, 20f, 570f).Slider(MenuPage.Precipitation, "Blowing snow distance (m)", 20f, 570f, 0).In("m");
            Number("snowDriftWind", nameof(WeatherState.SnowDriftWind), () => WeatherState.SnowDriftWind, v => WeatherState.SnowDriftWind = v, 7f, 1f, 20f).Slider(MenuPage.Precipitation, "Blowing snow from (m/s)", 1f, 20f, 1).In("m/s").ByPlanet(PlanetRule.Fall);
            Number("farRedden", nameof(WeatherState.FarRedden), () => WeatherState.FarRedden, v => WeatherState.FarRedden = v, 0.1877f, 0f, 1f).Slider(MenuPage.Atmosphere, "Far cloud reddening", 0f, 1f, 2);
            Number("planetSky", nameof(WeatherState.PlanetSky), () => WeatherState.PlanetSky, v => WeatherState.PlanetSky = v, 1f, 0f, 2f).Slider(MenuPage.Atmosphere, "Planet's own sky", 0f, 2f, 2);
            Number("snowFlakeSize", nameof(WeatherState.SnowFlakeSize), () => WeatherState.SnowFlakeSize, v => WeatherState.SnowFlakeSize = v, 1f, 0.2f, 8f).Slider(MenuPage.Precipitation, "Flake size (x)", 0.2f, 8f, 2).In("x");
            Number("snowFlakeGrow", nameof(WeatherState.SnowFlakeGrow), () => WeatherState.SnowFlakeGrow, v => WeatherState.SnowFlakeGrow = v, 1f, 0.1f, 6f).Slider(MenuPage.Precipitation, "Flake size with distance", 0.1f, 6f, 2);
            Number("snowFlakeFar", nameof(WeatherState.SnowFlakeFar), () => WeatherState.SnowFlakeFar, v => WeatherState.SnowFlakeFar = v, 85.637f, 35f, 600f).Slider(MenuPage.Precipitation, "Flake distance (m)", 35f, 600f, 0).In("m");
            Number("snowFlakeSpeed", nameof(WeatherState.SnowFlakeSpeed), () => WeatherState.SnowFlakeSpeed, v => WeatherState.SnowFlakeSpeed = v, 1f, 0.05f, 4f).Slider(MenuPage.Precipitation, "Flake speed (x)", 0.05f, 4f, 2).In("x");
            Number("snowFlakeShow", nameof(WeatherState.SnowFlakeShow), () => WeatherState.SnowFlakeShow, v => WeatherState.SnowFlakeShow = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Flake opacity (x)", 0f, 4f, 2).In("x");
            Number("snowFlakeLamp", nameof(WeatherState.SnowFlakeLamp), () => WeatherState.SnowFlakeLamp, v => WeatherState.SnowFlakeLamp = v, 4f, 0f, 4f).Slider(MenuPage.Precipitation, "Lamp light on flakes", 0f, 4f, 2);
            Number("snowSharp", nameof(WeatherState.SnowSharp), () => WeatherState.SnowSharp, v => WeatherState.SnowSharp = v, 3f, 0.25f, 20f).Slider(MenuPage.Precipitation, "Edge sharpness", 0.25f, 20f, 2);
            Number("snowDetail", nameof(WeatherState.SnowDetail), () => WeatherState.SnowDetail, v => WeatherState.SnowDetail = v, 0.8f, 0f, 1f).Slider(MenuPage.Precipitation, "Cores and gaps", 0f, 1f, 2);
            Number("snowRipple", nameof(WeatherState.SnowRipple), () => WeatherState.SnowRipple, v => WeatherState.SnowRipple = v, 1f, 0f, 3f).Slider(MenuPage.Precipitation, "Gust sheets", 0f, 3f, 2);
            Number("snowFallSpeed", nameof(WeatherState.SnowFallSpeed), () => WeatherState.SnowFallSpeed, v => WeatherState.SnowFallSpeed = v, 1.5f, 0.3f, 8f).Slider(MenuPage.Precipitation, "Snow fall speed", 0.3f, 8f, 1).ByPlanet(PlanetRule.Fall);
            Number("snowDensity", nameof(WeatherState.SnowDensity), () => WeatherState.SnowDensity, v => WeatherState.SnowDensity = v, 3f, 0.25f, 10f).Slider(MenuPage.Precipitation, "Snow thickness", 0.25f, 10f, 2);
            Number("iceOpacity", nameof(WeatherState.IceOpacity), () => WeatherState.IceOpacity, v => WeatherState.IceOpacity = v, 0.7962f, 0f, 1.5f).Slider(MenuPage.Surface, "Frost opacity", 0f, 1.5f, 2);
            Number("iceDistortion", nameof(WeatherState.IceDistortion), () => WeatherState.IceDistortion, v => WeatherState.IceDistortion = v, 1f, 0f, 5f).Slider(MenuPage.Surface, "Frost distortion", 0f, 5f, 2);
            Number("iceCrystal", nameof(WeatherState.IceCrystal), () => WeatherState.IceCrystal, v => WeatherState.IceCrystal = v, 1f, 0.25f, 4f).Slider(MenuPage.Surface, "Crystal size", 0.25f, 4f, 2);
            Number("icePatches", nameof(WeatherState.IcePatches), () => WeatherState.IcePatches, v => WeatherState.IcePatches = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Rime patches", 0f, 2f, 2);
            Whole("iceKind", nameof(WeatherState.IceKind), () => WeatherState.IceKind, v => WeatherState.IceKind = v, 0, 3f).Choice(MenuPage.Surface, "Kind of frost", new[] { "By the conditions", "Ferns only", "Plates only", "Rime only" });
            Number("visorSnow", nameof(WeatherState.VisorSnow), () => WeatherState.VisorSnow, v => WeatherState.VisorSnow = v, 3f, 0f, 3f).Slider(MenuPage.Surface, "Snowflake build rate", 0f, 3f, 2);
            Number("visorSnowDeep", nameof(WeatherState.VisorSnowDeep), () => WeatherState.VisorSnowDeep, v => WeatherState.VisorSnowDeep = v, 2.1964f, 0.3f, 3f).Slider(MenuPage.Surface, "Snowflake density", 0.3f, 3f, 2);
            Number("visorSnowSize", nameof(WeatherState.VisorSnowSize), () => WeatherState.VisorSnowSize, v => WeatherState.VisorSnowSize = v, 0.5711f, 0.3f, 4f).Slider(MenuPage.Surface, "Snowflake size", 0.3f, 4f, 2);
            Number("visorSnowSharp", nameof(WeatherState.VisorSnowSharp), () => WeatherState.VisorSnowSharp, v => WeatherState.VisorSnowSharp = v, 1f, 0f, 1f).Slider(MenuPage.Surface, "Snowflake sharpness", 0f, 1f, 2);
            Number("visorSnowMelt", nameof(WeatherState.VisorSnowMelt), () => WeatherState.VisorSnowMelt, v => WeatherState.VisorSnowMelt = v, 600f, 2f, 600f).Slider(MenuPage.Surface, "Snowflake melt time (s)", 2f, 600f, 0).In("s");
            Number("visorIce", nameof(WeatherState.VisorIce), () => WeatherState.VisorIce, v => WeatherState.VisorIce = v, 1.2904f, 0f, 2f).Slider(MenuPage.Surface, "Frost amount", 0f, 2f, 2);
            Number("visorIceSeconds", nameof(WeatherState.VisorIceSeconds), () => WeatherState.VisorIceSeconds, v => WeatherState.VisorIceSeconds = v, 60f, 2f, 600f).Slider(MenuPage.Surface, "Frost build time (s)", 2f, 600f, 0).In("s");
            Number("rainSoften", nameof(WeatherState.RainSoften), () => WeatherState.RainSoften, v => WeatherState.RainSoften = v, 0.3018f, 0f, 2f).Slider(MenuPage.Precipitation, "Soften far rain", 0f, 2f, 2);
            Number("precipDetail", nameof(WeatherState.PrecipDetail), () => WeatherState.PrecipDetail, v => WeatherState.PrecipDetail = v, 0.6779f, 0f, 1f).Slider(MenuPage.Precipitation, "Cores and gaps", 0f, 1f, 2);
            Switch("precipSlantAuto", nameof(WeatherState.PrecipSlantAuto), () => WeatherState.PrecipSlantAuto, v => WeatherState.PrecipSlantAuto = v, true);
            Number("precipSlant", nameof(WeatherState.PrecipSlant), () => WeatherState.PrecipSlant, v => WeatherState.PrecipSlant = v, 0.4573f, 0f, 1f).Slider(MenuPage.Precipitation, "Wind slant", 0f, 1f, 2).AutoBy(nameof(WeatherState.PrecipSlantAuto));
            Number("towerEdge2Far", nameof(WeatherState.TowerEdge2Far), () => WeatherState.TowerEdge2Far, v => WeatherState.TowerEdge2Far = v, 1f, 0.1f, 20f).Slider(MenuPage.Clouds, "Edge 2: kept out to distance (x)", 0.1f, 20f, 1).In("x").OldOnly();
            Number("anvilStream", nameof(WeatherState.AnvilStream), () => WeatherState.AnvilStream, v => WeatherState.AnvilStream = v, 1f, 0f, 1f).Slider(MenuPage.Clouds, "Anvil spread", 0f, 1f, 2).OldOnly();
            Number("ceilingNeeds", nameof(WeatherState.CeilingNeeds), () => WeatherState.CeilingNeeds, v => WeatherState.CeilingNeeds = v, 0.6f, 0.2f, 4f).Slider(MenuPage.Clouds, "Rising needed to reach the ceiling", 0.2f, 4f, 2).OldOnly();
            Number("cellLife", nameof(WeatherState.CellLife), () => WeatherState.CellLife, v => WeatherState.CellLife = v, 40f, 0f, 240f).Slider(MenuPage.Clouds, "Cell life (minutes)", 0f, 240f, 0).In("minutes").ByPlanet(PlanetRule.Same).OldOnly();
            Number("convectionAmount", nameof(WeatherState.ConvectionAmount), () => WeatherState.ConvectionAmount, v => WeatherState.ConvectionAmount = v, 0.55f, 0.05f, 1f).OldOnly();
            Number("towerEdgeSize", nameof(WeatherState.TowerEdgeSize), () => WeatherState.TowerEdgeSize, v => WeatherState.TowerEdgeSize = v, 700f, 50f, 5000f).Slider(MenuPage.Clouds, "Size (m)", 100f, 3000f, 0).In("m").ByPlanet(PlanetRule.AirDepth).OldOnly();
            Number("towerEdgeStrength", nameof(WeatherState.TowerEdgeStrength), () => WeatherState.TowerEdgeStrength, v => WeatherState.TowerEdgeStrength = v, 0.8f, 0f, 3f).Slider(MenuPage.Clouds, "Strength", 0f, 3f, 2).OldOnly();
            Number("towerEdgeReach", nameof(WeatherState.TowerEdgeReach), () => WeatherState.TowerEdgeReach, v => WeatherState.TowerEdgeReach = v, 1f, 0.05f, 3f).Slider(MenuPage.Clouds, "Reach", 0.1f, 3f, 2).OldOnly();
            Whole("towerEdgeKind", nameof(WeatherState.TowerEdgeKind), () => WeatherState.TowerEdgeKind, v => WeatherState.TowerEdgeKind = v, 0, 3f).Choice(MenuPage.Clouds, "Noise", NoiseKinds).OldOnly();
            Number("towerEdge2Size", nameof(WeatherState.TowerEdge2Size), () => WeatherState.TowerEdge2Size, v => WeatherState.TowerEdge2Size = v, 220f, 20f, 2000f).Slider(MenuPage.Clouds, "Size (m)", 30f, 1000f, 0).In("m").ByPlanet(PlanetRule.AirDepthLess).OldOnly();
            Number("towerEdge2Strength", nameof(WeatherState.TowerEdge2Strength), () => WeatherState.TowerEdge2Strength, v => WeatherState.TowerEdge2Strength = v, 0.6f, 0f, 3f).Slider(MenuPage.Clouds, "Strength", 0f, 3f, 2).OldOnly();
            Number("towerEdge2Reach", nameof(WeatherState.TowerEdge2Reach), () => WeatherState.TowerEdge2Reach, v => WeatherState.TowerEdge2Reach = v, 0.6f, 0.05f, 3f).Slider(MenuPage.Clouds, "Reach", 0.1f, 3f, 2).OldOnly();
            Whole("towerEdge2Kind", nameof(WeatherState.TowerEdge2Kind), () => WeatherState.TowerEdge2Kind, v => WeatherState.TowerEdge2Kind = v, 0, 3f).Choice(MenuPage.Clouds, "Noise", NoiseKinds).OldOnly();
            Switch("starFade", nameof(WeatherState.StarFade), () => WeatherState.StarFade, v => WeatherState.StarFade = v, true).Toggle(MenuPage.Atmosphere, "Stars fade in bright light");
            Number("cloudSwirl", nameof(WeatherState.CloudSwirl), () => WeatherState.CloudSwirl, v => WeatherState.CloudSwirl = v, 0.2f, 0f, 3f).Slider(MenuPage.Clouds, "Swirl", 0f, 1.5f, 2).OldOnly();
            Number("cloudDrift", nameof(WeatherState.CloudDrift), () => WeatherState.CloudDrift, v => WeatherState.CloudDrift = v, 0.16f, 0f, 1f).Slider(MenuPage.Clouds, "Wind drift", 0f, 0.5f, 2).ByPlanet(PlanetRule.Same).OldOnly();
            Number("lightAllRound", nameof(WeatherState.CloudUnderlight), () => WeatherState.CloudUnderlight, v => WeatherState.CloudUnderlight = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Light from sky and ground", 0f, 2f, 2).OldOnly();
            Switch("rainGlassOnly", nameof(WeatherState.RainGlassOnly), () => WeatherState.RainGlassOnly, v => WeatherState.RainGlassOnly = v, true).Toggle(MenuPage.Surface, "Drops on glass only");
            Switch("vanillaIndoors", nameof(WeatherState.VanillaIndoors), () => WeatherState.VanillaIndoors, v => WeatherState.VanillaIndoors = v, true);

            // What lies on surfaces and on the ground.
            Number("rainWashes", nameof(WeatherState.RainWashes), () => WeatherState.RainWashes, v => WeatherState.RainWashes = v, 1f, 0f, 5f).Slider(MenuPage.Surface, "Washed off by rain", 0f, 5f, 2);
            Number("groundDust", nameof(WeatherState.GroundDust), () => WeatherState.GroundDust, v => WeatherState.GroundDust = v, 1f, 0f, 4f).Slider(MenuPage.Surface, "Dust left on the ground", 0f, 4f, 2);

            // Dust in the air: the haze of a dust storm and the sheets streaming along the ground (WeatherState.Dust.cs, DustAir.cs). Rows of the DUST tab of PRECIPITATION, from the material table.
            Number("dustInAir", nameof(WeatherState.DustInAir), () => WeatherState.DustInAir, v => WeatherState.DustInAir = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Dust in the air (x)", 0f, 4f, 2).In("x").NewOnly();      // (the dust in the air is the new weather's: DustAir.cs)
            Number("dustHazeHigh", nameof(WeatherState.DustHazeHigh), () => WeatherState.DustHazeHigh, v => WeatherState.DustHazeHigh = v, 1f, 0.1f, 5f).Slider(MenuPage.Precipitation, "Dust haze height (x)", 0.1f, 5f, 2).In("x").NewOnly();      // (the dust in the air is the new weather's: DustAir.cs)
            Number("dustBright", nameof(WeatherState.DustBright), () => WeatherState.DustBright, v => WeatherState.DustBright = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Dust brightness (x)", 0f, 4f, 2).In("x").NewOnly();      // (the dust in the air is the new weather's: DustAir.cs)
            Number("dustSheets", nameof(WeatherState.DustSheets), () => WeatherState.DustSheets, v => WeatherState.DustSheets = v, 1f, 0f, 5f).Slider(MenuPage.Precipitation, "Blowing dust (x)", 0f, 5f, 2).In("x").NewOnly();      // (the dust in the air is the new weather's: DustAir.cs)
            Number("dustSheetDeep", nameof(WeatherState.DustSheetDeep), () => WeatherState.DustSheetDeep, v => WeatherState.DustSheetDeep = v, 6f, 0.5f, 40f).Slider(MenuPage.Precipitation, "Blowing dust depth (m)", 0.5f, 40f, 1).NewOnly();      // (the dust in the air is the new weather's: DustAir.cs)
            Number("dustSheetFar", nameof(WeatherState.DustSheetFar), () => WeatherState.DustSheetFar, v => WeatherState.DustSheetFar = v, 300f, 20f, 570f).Slider(MenuPage.Precipitation, "Blowing dust distance (m)", 20f, 570f, 0).NewOnly();      // (the dust in the air is the new weather's: DustAir.cs)

            // The test controls of what falls and lands near the camera, and how much of each there is for the same weather (WeatherState.Falls.cs).
            Switch("dropsAuto", nameof(WeatherState.DropsAuto), () => WeatherState.DropsAuto, v => WeatherState.DropsAuto = v, true);
            Number("dropsHand", nameof(WeatherState.DropsHand), () => WeatherState.DropsHand, v => WeatherState.DropsHand = v, 1f, 0f, 1f).Slider(MenuPage.Precipitation, "Rain round you", 0f, 1f, 2).AutoBy(nameof(WeatherState.DropsAuto));
            Number("dropsAmount", nameof(WeatherState.DropsAmount), () => WeatherState.DropsAmount, v => WeatherState.DropsAmount = v, 1f, 0f, 10f).Slider(MenuPage.Precipitation, "Drops in the air (x)", 0f, 10f, 2).In("x");
            Switch("flakesAuto", nameof(WeatherState.FlakesAuto), () => WeatherState.FlakesAuto, v => WeatherState.FlakesAuto = v, true);
            Number("flakesHand", nameof(WeatherState.FlakesHand), () => WeatherState.FlakesHand, v => WeatherState.FlakesHand = v, 1f, 0f, 1f).Slider(MenuPage.Precipitation, "Snow round you", 0f, 1f, 2).AutoBy(nameof(WeatherState.FlakesAuto));
            Number("flakesAmount", nameof(WeatherState.FlakesAmount), () => WeatherState.FlakesAmount, v => WeatherState.FlakesAmount = v, 1f, 0f, 10f).Slider(MenuPage.Precipitation, "Flakes in the air (x)", 0f, 10f, 2).In("x");
            Switch("glassAuto", nameof(WeatherState.GlassAuto), () => WeatherState.GlassAuto, v => WeatherState.GlassAuto = v, true);
            Number("glassHand", nameof(WeatherState.GlassHand), () => WeatherState.GlassHand, v => WeatherState.GlassHand = v, 1f, 0f, 1f).Slider(MenuPage.Surface, "Rain on glass", 0f, 1f, 2).AutoBy(nameof(WeatherState.GlassAuto));
            Number("glassAmount", nameof(WeatherState.GlassAmount), () => WeatherState.GlassAmount, v => WeatherState.GlassAmount = v, 1f, 0f, 10f).Slider(MenuPage.Surface, "Drops on glass (x)", 0f, 10f, 2).In("x");
            Switch("visorAuto", nameof(WeatherState.VisorAuto), () => WeatherState.VisorAuto, v => WeatherState.VisorAuto = v, true);
            Number("visorHand", nameof(WeatherState.VisorHand), () => WeatherState.VisorHand, v => WeatherState.VisorHand = v, 1f, 0f, 1f).Slider(MenuPage.Surface, "Rain and snow on the visor", 0f, 1f, 2).AutoBy(nameof(WeatherState.VisorAuto));
            Switch("shelterView", nameof(WeatherState.ShelterView), () => WeatherState.ShelterView, v => WeatherState.ShelterView = v, false).Toggle(MenuPage.Precipitation, "Show what keeps the drops off");

            // Where the menu was left. These are kept in the file and left out of presets and undo.
            // The page is held to the list of pages, so the last page (LIGHTING) is remembered like the rest. It used to be held to 0..5 and came back as ATMOSPHERE.
            Whole("menuGroup", null, () => WsMenu.SavedGroup, v => WsMenu.SavedGroup = v, 0, (float)MenuPage.Lighting).OfTheMenu();
            Whole("menuSurfaceKind", null, () => WsMenu.SavedSurfaceKind, v => WsMenu.SavedSurfaceKind = v, 0, 2f).OfTheMenu();
            Whole("menuPrecipKind", null, () => WsMenu.SavedKind, v => WsMenu.SavedKind = v, 0, 2f).OfTheMenu();
            // (How far down each page was scrolled, every page's: the seventh, LIGHTING, was left out once, and opened at its top every time.)
            for (int page = 0; page <= (int)MenuPage.Lighting; page++)
            {
                int at = page;
                Number("menuScroll" + at.ToString(CultureInfo.InvariantCulture), null, () => WsMenu.GetSavedScroll(at), v => WsMenu.SetSavedScroll(at, v), 0f, 0f, 100f).Unread(0f).OfTheMenu();
            }

            // (Three that are not about the menu were always written after it, and so they still are.)
            Switch("shelter", nameof(WeatherState.ShelterEnabled), () => WeatherState.ShelterEnabled, v => WeatherState.ShelterEnabled = v, true).Toggle(MenuPage.Surface, "Keep sealed rooms clear");
            Switch("terrain", nameof(WeatherState.TerrainEnabled), () => WeatherState.TerrainEnabled, v => WeatherState.TerrainEnabled = v, true).Toggle(MenuPage.Surface, "Terrain collects too");
            Switch("debug", nameof(WeatherState.DebugView), () => WeatherState.DebugView, v => WeatherState.DebugView = v, false);

            // Two names from early builds, each of which set two of today's settings at once. They are read, so that an
            // old file still gives what it gave, and never written. A value that cannot be read gives the figure the
            // build of the time had built in.
            Number("cloudErodeDepth", null, null, v => WeatherState.Shape3Reach = WeatherState.Shape4Reach = v, 0.7f, 0.05f, 2f).Unread(0.7f).Saved = false;        // one reach for the two finest sizes
            Number("cloudBillow", null, null, v => WeatherState.Shape1Round = WeatherState.Shape2Round = v, 0.48f, 0f, 1f).Unread(0.48f).Saved = false;       // one roundness for the two largest
        }

        // ---- a check of the table itself, for tools\settings-check.ps1 --------------------------------------------------

        /// <summary>
        /// What is wrong with the table, one line for each fault; empty if nothing is. Looks for a name given twice, a
        /// field that is not there or is of the wrong kind, a reading or setting that goes to some other field than the
        /// one named, a built-in value that is not the field's own, and a menu row that cannot be. It is to be called
        /// before any settings file has been read, since only then do the fields hold their built-in values. It changes
        /// each field for a moment and puts it back, so it is never called in the game.
        /// </summary>
        internal static List<string> TableFaults()
        {
            var faults = new List<string>();
            foreach (string key in Twice)
                faults.Add(key + ": the name is in the table twice");
            foreach (string key in Retired)
                if (ByKey.ContainsKey(key))
                    faults.Add(key + ": the name is retired (an old file may still hold a value that meant something else) and must not be used again");

            // (A setting with no field in the record of values as used: nothing that reads the record would ever see it.)
            faults.AddRange(Resolved.Unbound());

            const BindingFlags fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            foreach (SettingDef def in Table)
            {
                if (def.Rule != PlanetRule.None && def.Kind != SettingKind.Number)
                    faults.Add(def.Key + ": only a number can follow the planet");
                if (def.MenuState != def.Key.StartsWith("menu", StringComparison.Ordinal))
                    faults.Add(def.Key + ": only what the menu keeps for itself may have a name that begins with menu (presets and undo go by that)");
                if (def.Row == MenuRow.Slider && !(def.SliderMin < def.SliderMax))
                    faults.Add(def.Key + ": the slider's range is empty");
                SettingDef scaled = def.Row == MenuRow.Slider ? ScaledRow(def.Label, def.SliderMin, def.SliderMax) : null;
                if (scaled != null && scaled != def)
                    faults.Add(def.Key + ": its slider has the name and the range of " + scaled.Key + "'s, so the menu cannot tell which of them to write the value used on this planet beside");
                if (def.ForOld && def.ForNew)
                    faults.Add(def.Key + ": it is marked as the old weather's alone and as the new one's alone");
                if ((def.ForOld || def.ForNew) && def.Row != MenuRow.None)
                    foreach (SettingDef other in Table)
                        if ((other.ForOld != def.ForOld || other.ForNew != def.ForNew) && SameRow(other, def.Page, def.Row, def.Label, def.SliderMin, def.SliderMax))
                            faults.Add(def.Key + ": its row shows the same as " + other.Key + "'s on the same page, but only one of them is marked as one weather's alone, and the menu cannot tell them apart");
                if (def.Kind == SettingKind.Number && !(def.Min < def.Max))
                    faults.Add(def.Key + ": the file's range is empty");
                if (def.AutoField != null && typeof(WeatherState).GetField(def.AutoField, fields)?.FieldType != typeof(bool))
                    faults.Add(def.Key + ": no switch named " + def.AutoField + " for its AUTO button");
                if (!def.Saved)
                    continue;

                // The built-in value is the one the field starts with.
                switch (def.Kind)
                {
                    case SettingKind.Number:
                        if (!Same(def.GetNumber(), def.Default))
                            faults.Add(def.Key + ": built in as " + Text(def.Default) + " but its field starts at " + Text(def.GetNumber()));
                        break;
                    case SettingKind.Switch:
                        if (def.GetSwitch() != (def.Default == 1f))
                            faults.Add(def.Key + ": built in as " + def.Default + " but its field starts the other way");
                        break;
                    case SettingKind.Whole:
                    case SettingKind.Material:
                        if (def.GetWhole() != (int)def.Default)
                            faults.Add(def.Key + ": built in as " + def.Default + " but its field starts at " + def.GetWhole());
                        break;
                    case SettingKind.Words:
                        if ((def.GetWords() ?? "") != (def.DefaultWords ?? ""))
                            faults.Add(def.Key + ": built in as '" + def.DefaultWords + "' but its field starts as '" + def.GetWords() + "'");
                        break;
                }

                if (def.Field == null)
                    continue;

                // The reading and the setting go to the field that is named, and to no other.
                FieldInfo field = typeof(WeatherState).GetField(def.Field, fields);
                Type wanted = def.Kind == SettingKind.Number ? typeof(float) : def.Kind == SettingKind.Switch ? typeof(bool) : def.Kind == SettingKind.Words ? typeof(string) : typeof(int);
                if (field == null || field.FieldType != wanted)
                {
                    faults.Add(def.Key + ": WeatherState has no " + wanted.Name + " named " + def.Field);
                    continue;
                }

                object was = field.GetValue(null);
                bool reads, sets;
                switch (def.Kind)
                {
                    case SettingKind.Number:
                        field.SetValue(null, 12345.5f);
                        reads = def.GetNumber() == 12345.5f;
                        def.SetNumber(-54321.25f);
                        sets = (float)field.GetValue(null) == -54321.25f;
                        break;
                    case SettingKind.Switch:
                        field.SetValue(null, !(bool)was);
                        reads = def.GetSwitch() == !(bool)was;
                        def.SetSwitch((bool)was);
                        sets = (bool)field.GetValue(null) == (bool)was;
                        break;
                    case SettingKind.Words:
                        field.SetValue(null, "a test");
                        reads = def.GetWords() == "a test";
                        def.SetWords("another");
                        sets = (string)field.GetValue(null) == "another";
                        break;
                    default:
                        field.SetValue(null, 12345);
                        reads = def.GetWhole() == 12345;
                        def.SetWhole(-54321);
                        sets = (int)field.GetValue(null) == -54321;
                        break;
                }

                field.SetValue(null, was);
                if (!reads)
                    faults.Add(def.Key + ": its reading does not come from " + def.Field);
                if (!sets)
                    faults.Add(def.Key + ": its setting does not go to " + def.Field);
            }

            return faults;
        }

        // The same number, bit for bit.
        private static bool Same(float a, float b)
        {
            return BitConverter.ToInt32(BitConverter.GetBytes(a), 0) == BitConverter.ToInt32(BitConverter.GetBytes(b), 0);
        }
    }
}
