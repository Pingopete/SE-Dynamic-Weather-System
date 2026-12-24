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
        Lighting = 6,
        Player = 7,
        Performance = 8
    }

    /// <summary>The kind of row a setting has in the menu.</summary>
    internal enum MenuRow
    {
        None,
        Slider,
        RatioSlider,    // travel by ratio from 0 to its top value (the menu's AddRatioSlider)
        Toggle,
        Choice,
        Steps           // a slider with a stop for each name, today's picture fully right (the menu's AddSteps)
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
    /// <summary>
    /// What a slider of the weather as a whole comes to in the model: 1 at 1, the least that can still be drawn well at its low end and the most at its high end, and evenly by ratio between them (by amount where the least is 0).
    /// So every place on the slider does something, and none can break the clouds. The limits were found by runs of three weeks each on 22 December 2026 (docs-research\refactor\globe).
    /// </summary>
    internal sealed class SettingCurve
    {
        public readonly float From, To, Least, Most;

        public SettingCurve(float from, float to, float least, float most) { From = from; To = to; Least = least; Most = most; }

        /// <summary>What the model is given for a slider that stands at `v`.</summary>
        public float Used(float v)
        {
            if (v == 1f) return 1f;
            if (v > 1f) return (float)Math.Pow(Most, Math.Min((v - 1f) / (To - 1f), 1f));
            float down = Math.Min((1f - v) / (1f - From), 1f);
            return Least > 0f ? (float)Math.Pow(Least, down) : 1f - down;
        }

        /// <summary>Where the slider stands for the model to be given `u`, or as near to it as the slider goes (for the marks: SliderMarks.OnSlider).</summary>
        public float Back(float u)
        {
            if (u == 1f) return 1f;
            if (u > 1f) return 1f + (To - 1f) * Math.Min((float)(Math.Log(u) / Math.Log(Most)), 1f);
            if (u <= Least) return From;
            return 1f - (1f - From) * (Least > 0f ? (float)(Math.Log(u) / Math.Log(Least)) : 1f - u);
        }
    }

    internal sealed class SettingDef
    {
        public string Key;              // the name in the settings file
        public string[] OldKeys;        // names earlier builds wrote: read the same way, never written
        public string WasKey;           // a name earlier builds wrote for a number that meant something else: read through WasThen, never written
        public Func<float, float> WasThen;      // what a value written under WasKey comes to as this setting means it now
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
        public string[] Choices;        // what a drop-down lists, where the list is fixed; or the names of a row's steps, from today's on
        public Func<bool> InMenu;       // whether the row is in the menu at all (null: always). A row whose control is not there yet has none

        // How the value used follows the planet (Resolved.cs): the value kept here and in the file is the stock planet's,
        // and the value used is that times the planet's factor for this rule. None: used as it is on every planet.
        public PlanetRule Rule = PlanetRule.None;

        // Set the field of a Resolved record that holds this setting's value as used. (Built by Resolved, once.)
        public Action<Resolved, float> ResolveNumber;
        public SettingCurve Curve;      // what the value comes to before it is used, where that is not the value itself (Resolved.Fresh)
        public Action<Resolved, bool> ResolveSwitch;
        public Action<Resolved, int> ResolveWhole;
        public int Place = -1;          // and its place in that record's list of values (-1: it has none)

        public SettingDef Old(params string[] keys) { OldKeys = keys; return this; }
        public SettingDef Was(string key, Func<float, float> then) { WasKey = key; WasThen = then; return this; }
        /// <summary>The value works by a curve from `least` at the slider's low end over 1 at 1 to `most` at its high end.</summary>
        public SettingDef Curved(float least, float most) { Curve = new SettingCurve(SliderMin, SliderMax, least, most); return this; }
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

        public SettingDef Steps(MenuPage page, string label, string[] names, Func<bool> shown)
        {
            Row = MenuRow.Steps; Page = page; Label = label; Choices = names; InMenu = shown;
            return this;
        }

        public SettingDef OnlyIf(Func<bool> shown) { InMenu = shown; return this; }
        public SettingDef In(string unit) { Unit = unit; return this; }
        public SettingDef Shown(float times) { ShownTimes = times; return this; }
        public SettingDef RoundedOff() { Rounded = true; return this; }
        public SettingDef ResetsTo(float value) { HasResetValue = true; ResetValue = value; return this; }
        public SettingDef AutoBy(string field) { AutoField = field; return this; }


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

        // Names earlier builds wrote for a number whose meaning has changed since (SettingDef.Was): the setting has a new name, and a line
        // with the old one is worked over into it as it is read. It is never written again, so that happens once for a file. A file or
        // preset that has both goes by the new name's line.
        private static readonly Dictionary<string, SettingDef> ByWas = new Dictionary<string, SettingDef>(StringComparer.Ordinal);

        /// <summary>
        /// "Sky light on cloud" as files of before 21 December 2026 have it (cloudSkyLight), as it is meant now (cloudSkyLevel). It was one
        /// strength for the sky's light by day and the stars' by night; now the night takes a share of it (Sky.NightOnCloud), and the built-in day level is 0.36 (was 0.8). A value under
        /// the built-in 0.8 was a cloud dimmed for the night's sake: it keeps that night, and by day goes no higher
        /// than the built-in look. 0.8 and over keeps its share of the built-in level: 0.8 becomes 0.36.
        /// </summary>
        internal static float SkyLightWas(float old) => old >= 0.8f ? old * 0.45f : Math.Min(old / Sky.NightOnCloud, 0.36f);

        // Names given twice while the table was built. (Looked at by TableFaults: the table is built as the plugin starts,
        // where nothing may throw.)
        private static readonly List<string> Twice = new List<string>();

        // Names that were in the file once, for settings nothing ever read (five keep* switches for finding faults,
        // exactPixels, rainStreaksAuto and rainLargeSize: retired 2026-12-14), and two for how far from the camera lying snow
        // was drawn (snowPaintFar and snowPaintFade: 2026-12-15, when it came to be kept and drawn the whole planet over), and the sixty numbers of the new cloud's edges with the
        // choice of which were shown (wxLook...: 2026-12-15, when four sliders a look took their place: CloudLooks). A file that still has them is read as
        // before: a name the table does not have is passed over without complaint, and it is not written again. They
        // are listed so that none is taken for a new setting by mistake (TableFaults looks).
        internal static readonly string[] Retired = CloudLooks.Retired("ridgeSnowRange", "rainLargeSize", "finerFar", "keepCloudOff", "keepSolidOff", "keepAirOff", "keepByMotion", "keepCutOnly", "exactPixels", "rainStreaksAuto", "snowPaintFar", "snowPaintFade",
            // (The switch between the old weather and the new, 15 December: there is only the one weather now. And two settings only
            // the old weather's model read: how much the sun's heating counted, and how many pressure systems it kept going.)
            "newWeather", "dailyHeating", "skySystems",
            // (The switch to the weather of 22 December while it was on trial, for one evening: since then there is only that one.)
            "newWeatherTrial",
            // (Three sliders of the old weather's cloud, 17 December: its brightness, its density and the light it got from sky and ground. The cloud has gone by wxCloudBright, wxCloudSolid
            // and wxUnderlight since it was made anew, and these three were written over before anything was drawn with them.)
            "cloudLight", "skyDensity", "lightAllRound",
            // (And what else only the old weather's cloud went by: its height and depth, the four sizes of its noise, its cells, towers, edges and tops, 17 December.
            // None of them had a row in the menu any more. The last two are names of early builds that set two of them at once.)
            "skyHeightGround", "skyDepth", "baseFollow", "skipClearAir", "detailBySteps", "cloudSharp", "shape1Size", "shape1Strength", "shape2Size",
            "shape2Strength", "shape3Size", "shape3Strength", "shape4Size", "shape4Strength", "cloudCover", "topSize", "topErosion", "driveRising",
            "driveDry", "driveWind", "cellSpacing", "cellWidth", "cellVariety", "cellTurrets", "cellHighGround", "cellDrift", "cellLean",
            "topPuff", "cloudShallow", "liftRise", "shape1Reach", "shape2Reach", "shape3Reach", "shape4Reach", "shape3Kind", "shape4Kind",
            "shape1Round", "shape2Round", "convectionSize", "towerEdgeRise", "towerEdge2Far", "anvilStream", "ceilingNeeds", "cellLife", "convectionAmount",
            "towerEdgeSize", "towerEdgeStrength", "towerEdgeReach", "towerEdgeKind", "towerEdge2Size", "towerEdge2Strength", "towerEdge2Reach", "towerEdge2Kind", "cloudSwirl",
            "cloudDrift", "cloudErodeDepth", "cloudBillow");


        // (18 December, the menu made anew: docs menu-revamp-table.) Two settings that were a second scale on the same count as
        // another, each folded into that one: as a file is read, the first of a pair is multiplied into the second and is then 1.
        // What is seen is the same (WeatherState.FallingMany still multiplies the two), and an older build reading the file
        // written after it sees the same too. Both names are still read and written.
        internal static readonly string[][] Folds = { new[] { "dropsAmount", "rainStreaks" }, new[] { "flakesAmount", "snowFlakes" } };

        // Switches whose off position was the old way of doing a thing. They have no row in the menu any more, and are on
        // whatever a file says: the name is still read and written (as 1). The old way's code goes with the old system's removal.
        internal static readonly string[] AlwaysOn = { "hideStock", "glassShadow", "thunderMade", "ownAir", "tintGameSun", "lightRecord",
            "cloudLetsDown", "lightVolume", "cloudSunShadow", "airGrid" };

        // Settings retained in files without a menu row. These include the fixed map test override,
        // the two folded scales and obsolete controls for lighting and air (offline tests T2 of the
        // revamp table). tools\menu-check.ps1 lets these rows be gone.
        internal static readonly string[] Unlisted = Concat(AlwaysOn, new[] { "dropsAmount", "flakesAmount", "wxUnderlight", "farRedden", "sunsetDepth", "sunsetWorld", "drawFixed", "cloudAmbientColour", "airGridWide", "airGridSheets" });

        private static string[] Concat(string[] a, string[] b)
        {
            var all = new string[a.Length + b.Length];
            a.CopyTo(all, 0);
            b.CopyTo(all, a.Length);
            return all;
        }

        /// <summary>After a file or a preset is read: the folds and the switches that are always on (see above).</summary>
        private static void AfterReading()
        {
            foreach (string[] fold in Folds)
            {
                SettingDef from = ByKey[fold[0]], into = ByKey[fold[1]];
                float by = from.GetNumber();
                if (by != 1f)
                {
                    into.SetNumber(into.GetNumber() * by);
                    from.SetNumber(1f);
                }
            }
            foreach (string key in AlwaysOn)
                ByKey[key].SetSwitch(true);
        }

        static Settings()
        {
            BuildTable();
            foreach (SettingDef def in Table)
            {
                Index(def.Key, def);
                if (def.OldKeys != null)
                    foreach (string old in def.OldKeys)
                        Index(old, def);
                if (def.WasKey != null)
                    ByWas[def.WasKey] = def;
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

        /// <summary>The curve the setting kept in this field works by, null for one that is used as it is.</summary>
        internal static SettingCurve CurveOf(string field)
        {
            foreach (SettingDef def in Table)
                if (def.Field == field)
                    return def.Curve;
            return null;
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
            Number("intensity", nameof(WeatherState.Intensity), () => WeatherState.Intensity, v => WeatherState.Intensity = v, 0f, 0f, 1f).Old("amount").Writes(() => WeatherState.IntensityToSave).Slider(MenuPage.Surface, "Strength", 0f, 1f, 2).AutoBy(nameof(WeatherState.IntensityAuto));
            Material("type", nameof(WeatherState.Type), () => WeatherState.Type, v => WeatherState.Type = v, Materials.Rain.Number);
            Switch("fallSpeedAuto", nameof(WeatherState.FallSpeedAuto), () => WeatherState.FallSpeedAuto, v => WeatherState.FallSpeedAuto = v, true);
            Switch("windDirectionAuto", nameof(WeatherState.WindDirectionAuto), () => WeatherState.WindDirectionAuto, v => WeatherState.WindDirectionAuto = v, true);
            Number("windAngle", nameof(WeatherState.WindAngle), () => WeatherState.WindAngle, v => WeatherState.WindAngle = v, 232.4999f, 0f, 360f).Slider(MenuPage.Settings, "Wind direction (deg)", 0f, 360f, 0).In("deg").AutoBy(nameof(WeatherState.WindDirectionAuto));
            Switch("windSpeedAuto", nameof(WeatherState.WindSpeedAuto), () => WeatherState.WindSpeedAuto, v => WeatherState.WindSpeedAuto = v, true);
            Number("windSpeed", nameof(WeatherState.WindSpeed), () => WeatherState.WindSpeed, v => WeatherState.WindSpeed = v, 19.8693f, 0f, 60f).Slider(MenuPage.Settings, "Wind speed (m/s)", 0f, 40f, 1).In("m/s").AutoBy(nameof(WeatherState.WindSpeedAuto));
            Number("fallSpeed", nameof(WeatherState.FallSpeed), () => WeatherState.FallSpeed, v => WeatherState.FallSpeed = v, 3.0065f, 0f, 20f).Slider(MenuPage.Settings, "Fall speed (m/s)", 0f, 12f, 1).In("m/s").AutoBy(nameof(WeatherState.FallSpeedAuto)).ByPlanet(PlanetRule.Fall);
            Number("buildSeconds", nameof(WeatherState.BuildSeconds), () => WeatherState.BuildSeconds, v => WeatherState.BuildSeconds = v, 59.3357f, 1f, 3600f).Slider(MenuPage.Surface, "Cover time (s)", 2f, 300f, 0).In("s").AutoBy(nameof(WeatherState.BuildAuto)).ByPlanet(PlanetRule.Same);
            Number("fadeSeconds", nameof(WeatherState.FadeSeconds), () => WeatherState.FadeSeconds, v => WeatherState.FadeSeconds = v, 120f, 1f, 36000f).Slider(MenuPage.Surface, "Clear time (s)", 2f, 900f, 0).In("s").AutoBy(nameof(WeatherState.FadeAuto)).ByPlanet(PlanetRule.Same);
            Number("scatter", nameof(WeatherState.Scatter), () => WeatherState.Scatter, v => WeatherState.Scatter = v, 0.3885f, 0f, 1f);
            Number("probe", nameof(WeatherState.Probe), () => WeatherState.Probe, v => WeatherState.Probe = v, 0.3882f, 0.1f, 2f);
            Number("rainDropSize", nameof(WeatherState.RainDropSize), () => WeatherState.RainDropSize, v => WeatherState.RainDropSize = v, 0.5816f, 0.4f, 3f).Slider(MenuPage.Surface, "Drop size", 0.4f, 3f, 2);
            Number("rainDropNear", nameof(WeatherState.RainDropNear), () => WeatherState.RainDropNear, v => WeatherState.RainDropNear = v, 1f, 0.5f, 5f).Slider(MenuPage.Surface, "Near drop size (x)", 0.5f, 5f, 2);
            Number("rainDropMiddle", nameof(WeatherState.RainDropMiddle), () => WeatherState.RainDropMiddle, v => WeatherState.RainDropMiddle = v, 1f, 0.5f, 3f).Slider(MenuPage.Surface, "Middle drop size (x)", 0.5f, 3f, 2);
            Number("rainDropFar", nameof(WeatherState.RainDropFar), () => WeatherState.RainDropFar, v => WeatherState.RainDropFar = v, 1f, 0.3f, 2f).Slider(MenuPage.Surface, "Far drop size (x)", 0.3f, 2f, 2);
            Number("rainDropBlend", nameof(WeatherState.RainDropBlend), () => WeatherState.RainDropBlend, v => WeatherState.RainDropBlend = v, 0.6f, 0.1f, 0.95f).Slider(MenuPage.Surface, "Drop size blend", 0.1f, 0.95f, 2);
            Number("rainDropAmount", nameof(WeatherState.RainDropAmount), () => WeatherState.RainDropAmount, v => WeatherState.RainDropAmount = v, 15f, 0f, 20f).Slider(MenuPage.Surface, "Drops landing", 0f, 20f, 2).AutoBy(nameof(WeatherState.RainDropAmountAuto));
            Switch("rainDropAmountAuto", nameof(WeatherState.RainDropAmountAuto), () => WeatherState.RainDropAmountAuto, v => WeatherState.RainDropAmountAuto = v, true);
            Number("rainBend", nameof(WeatherState.RainBend), () => WeatherState.RainBend, v => WeatherState.RainBend = v, 1.139f, 0f, 3f).Slider(MenuPage.Surface, "Glass bending", 0f, 3f, 2);
            Number("rainWindPush", nameof(WeatherState.RainWindPush), () => WeatherState.RainWindPush, v => WeatherState.RainWindPush = v, 1f, 0f, 4f);
            Number("rainPeakWind", nameof(WeatherState.RainPeakWind), () => WeatherState.RainPeakWind, v => WeatherState.RainPeakWind = v, 100f, 5f, 200f).Slider(MenuPage.Surface, "Streak wind (m/s)", 10f, 100f, 0).In("m/s");
            Number("rainFriction", nameof(WeatherState.RainFriction), () => WeatherState.RainFriction, v => WeatherState.RainFriction = v, 1.1222f, 0.25f, 4f).Slider(MenuPage.Surface, "Drop friction", 0.25f, 4f, 2);
            Number("rainWander", nameof(WeatherState.RainWander), () => WeatherState.RainWander, v => WeatherState.RainWander = v, 0.3835f, 0f, 2f).Slider(MenuPage.Surface, "Drop wander", 0f, 2f, 2);
            Number("rainVary", nameof(WeatherState.RainVary), () => WeatherState.RainVary, v => WeatherState.RainVary = v, 1.1005f, 0f, 1.5f).Slider(MenuPage.Surface, "Run unevenness", 0f, 1.5f, 2);
            Number("rainSpread", nameof(WeatherState.RainSpread), () => WeatherState.RainSpread, v => WeatherState.RainSpread = v, 0.4583f, 0f, 2f).Slider(MenuPage.Surface, "Size spread", 0f, 2f, 2);
            Number("rainSmallGrip", nameof(WeatherState.RainSmallGrip), () => WeatherState.RainSmallGrip, v => WeatherState.RainSmallGrip = v, 1.7247f, 0f, 2f).Slider(MenuPage.Surface, "Small drop grip", 0f, 2f, 2);
            Number("rainJag", nameof(WeatherState.RainJag), () => WeatherState.RainJag, v => WeatherState.RainJag = v, 0.3426f, 0f, 2f).Slider(MenuPage.Surface, "Trail kinks", 0f, 2f, 2);
            Switch("rainDetailedSurfaces", nameof(WeatherState.RainDetailedSurfaces), () => WeatherState.RainDetailedSurfaces, v => WeatherState.RainDetailedSurfaces = v, true).Toggle(MenuPage.Surface, "Exact surface angles");
            Number("rainMist", nameof(WeatherState.RainMist), () => WeatherState.RainMist, v => WeatherState.RainMist = v, 0.6574f, 0f, 1f).Slider(MenuPage.Surface, "Glass mist", 0f, 1f, 2);
            Number("rainWarble", nameof(WeatherState.RainFilm), () => WeatherState.RainFilm, v => WeatherState.RainFilm = v, 0f, 0f, 2f);
            Number("rainFrost", nameof(WeatherState.RainFrost), () => WeatherState.RainFrost, v => WeatherState.RainFrost = v, 0.1346f, 0f, 1f).Slider(MenuPage.Surface, "Glass grain", 0f, 1f, 2);
            Number("rainFrostSeconds", nameof(WeatherState.RainFrostSeconds), () => WeatherState.RainFrostSeconds, v => WeatherState.RainFrostSeconds = v, 9.4892f, 1f, 15f).Slider(MenuPage.Surface, "Mist & grain time (s)", 1f, 15f, 1).In("s");
            Number("rainFrostHold", nameof(WeatherState.RainFrostHold), () => WeatherState.RainFrostHold, v => WeatherState.RainFrostHold = v, 3.948f, 0.25f, 6f).Slider(MenuPage.Surface, "Grain wind hold", 0.25f, 6f, 2);
            Switch("rainVisor", nameof(WeatherState.RainVisor), () => WeatherState.RainVisor, v => WeatherState.RainVisor = v, true).Toggle(MenuPage.Player, "Visor");
            Words("visorDirt", nameof(WeatherState.VisorDirt), () => WeatherState.VisorDirt, v => WeatherState.VisorDirt = v, "Lens dirt 1.jpg").Choice(MenuPage.Player, "Grime picture");
            Number("visorFocusBlur", nameof(WeatherState.VisorFocus), () => WeatherState.VisorFocus, v => WeatherState.VisorFocus = v, 0.2439f, 0f, 5f).Slider(MenuPage.Player, "Visor blur", 0f, 5f, 2);
            Number("visorShake", nameof(WeatherState.VisorShake), () => WeatherState.VisorShake, v => WeatherState.VisorShake = v, 1.7556f, 0f, 4f).Slider(MenuPage.Player, "Visor shake", 0f, 4f, 2);
            Number("visorFringe", nameof(WeatherState.VisorFringe), () => WeatherState.VisorFringe, v => WeatherState.VisorFringe = v, 0.2076f, 0f, 3f).Slider(MenuPage.Player, "Colour fringe", 0f, 3f, 2);
            Number("visorGrime", nameof(WeatherState.VisorGrime), () => WeatherState.VisorGrime, v => WeatherState.VisorGrime = v, 1.4619f, 0f, 2f).Slider(MenuPage.Player, "Visor grime", 0f, 2f, 2);
            Number("visorGlare", nameof(WeatherState.VisorGlare), () => WeatherState.VisorGlare, v => WeatherState.VisorGlare = v, 0.177f, 0f, 3f).Slider(MenuPage.Player, "Visor scratches", 0f, 3f, 2);
            Switch("visorBreathAuto", nameof(WeatherState.VisorBreathAuto), () => WeatherState.VisorBreathAuto, v => WeatherState.VisorBreathAuto = v, true);
            Number("visorBreathSpread", nameof(WeatherState.VisorBreathSpread), () => WeatherState.VisorBreathSpread, v => WeatherState.VisorBreathSpread = v, 0f, 0f, 1f).Slider(MenuPage.Player, "Breath mist reach", 0f, 1f, 2);
            Number("visorFrost", nameof(WeatherState.VisorFrost), () => WeatherState.VisorFrost, v => WeatherState.VisorFrost = v, 1f, 0f, 2f).Slider(MenuPage.Player, "Visor frost", 0f, 2f, 2);
            Number("visorFrostGrain", nameof(WeatherState.VisorFrostGrain), () => WeatherState.VisorFrostGrain, v => WeatherState.VisorFrostGrain = v, 1f, 0f, 2f).Slider(MenuPage.Player, "Visor frost grain", 0f, 2f, 2);
            Number("visorFrostBuild", nameof(WeatherState.VisorFrostBuild), () => WeatherState.VisorFrostBuild, v => WeatherState.VisorFrostBuild = v, 45f, 5f, 300f).Slider(MenuPage.Player, "Frost build-up (s)", 5f, 300f, 0).In("s");
            Number("visorFrostFade", nameof(WeatherState.VisorFrostFade), () => WeatherState.VisorFrostFade, v => WeatherState.VisorFrostFade = v, 40f, 5f, 300f).Slider(MenuPage.Player, "Frost fade (s)", 5f, 300f, 0).In("s");
            Number("wetShineFar", nameof(WeatherState.WetShineFar), () => WeatherState.WetShineFar, v => WeatherState.WetShineFar = v, 600f, 0f, 20000f).Slider(MenuPage.Surface, "Wet shine distance (m)", 0f, 5000f, 0).In("m");
            Number("puddleSize", nameof(WeatherState.PuddleSize), () => WeatherState.PuddleSize, v => WeatherState.PuddleSize = v, 4.119f, 0.1f, 20f).Slider(MenuPage.Surface, "Puddle size", 0.1f, 20f, 2);
            Number("puddleCover", nameof(WeatherState.PuddleCover), () => WeatherState.PuddleCover, v => WeatherState.PuddleCover = v, 0.4287f, 0f, 1f).Slider(MenuPage.Surface, "Puddle cover", 0f, 1f, 2);
            Number("wetSheen", nameof(WeatherState.WetSheen), () => WeatherState.WetSheen, v => WeatherState.WetSheen = v, 0.3551f, 0f, 1f).Slider(MenuPage.Surface, "Wet gloss", 0f, 1f, 2);
            Number("skyMirrorDull", nameof(WeatherState.SkyMirrorDull), () => WeatherState.SkyMirrorDull, v => WeatherState.SkyMirrorDull = v, 2.5797f, 0f, 8f).Slider(MenuPage.Surface, "Wet reflection", 0f, 8f, 2);
            Number("puddles", nameof(WeatherState.Puddles), () => WeatherState.Puddles, v => WeatherState.Puddles = v, 1f, 0f, 3f).Slider(MenuPage.Surface, "Puddles", 0f, 3f, 2);
            Number("puddleEdge", nameof(WeatherState.PuddleEdge), () => WeatherState.PuddleEdge, v => WeatherState.PuddleEdge = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Puddle edge roughness", 0f, 2f, 2);
            Number("puddleMargin", nameof(WeatherState.PuddleMargin), () => WeatherState.PuddleMargin, v => WeatherState.PuddleMargin = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Puddle wet margin", 0f, 2f, 2);
            Number("windRipples", nameof(WeatherState.WindRipples), () => WeatherState.WindRipples, v => WeatherState.WindRipples = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Wind ripples", 0f, 2f, 2);
            Number("puddleRipples", nameof(WeatherState.PuddleRipples), () => WeatherState.PuddleRipples, v => WeatherState.PuddleRipples = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Puddle ripples", 0f, 2f, 2);
            Number("wetKeeps", nameof(WeatherState.WetKeeps), () => WeatherState.WetKeeps, v => WeatherState.WetKeeps = v, 1f, 0f, 1f).Slider(MenuPage.Surface, "Dry under cover", 0f, 1f, 2);
            Number("sunBrightness", nameof(WeatherState.SunBrightness), () => WeatherState.SunBrightness, v => WeatherState.SunBrightness = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Sun brightness", 0f, 4f, 2);
            Number("sunSpread", nameof(WeatherState.SunSpread), () => WeatherState.SunSpread, v => WeatherState.SunSpread = v, 1f, 0.25f, 2f).Slider(MenuPage.Lighting, "Glare spread", 0.25f, 2f, 2);
            Number("sunRays", nameof(WeatherState.SunRays), () => WeatherState.SunRays, v => WeatherState.SunRays = v, 0.65f, 0f, 2f).Slider(MenuPage.Lighting, "Sun rays", 0f, 2f, 2);
            Number("silverLining", nameof(WeatherState.SilverLining), () => WeatherState.SilverLining, v => WeatherState.SilverLining = v, 1f, 0f, 12f).Slider(MenuPage.Lighting, "Silver lining intensity", 0f, 12f, 2);
            Number("silverSpread", nameof(WeatherState.SilverSpread), () => WeatherState.SilverSpread, v => WeatherState.SilverSpread = v, 1f, 0.25f, 8f).Slider(MenuPage.Lighting, "Silver lining spread (x)", 0.25f, 8f, 2).In("x");
            Number("sunGlare", nameof(WeatherState.SunGlare), () => WeatherState.SunGlare, v => WeatherState.SunGlare = v, 1f, 0f, 2f).Slider(MenuPage.Lighting, "Sun glare", 0f, 2f, 2);
            Number("skyLight", nameof(WeatherState.SkyLight), () => WeatherState.SkyLight, v => WeatherState.SkyLight = v, 0.0198f, 0f, 8f).Slider(MenuPage.Lighting, "Sky light on the world", 0f, 0.1f, 4);
            Switch("lattice", nameof(WeatherState.Lattice), () => WeatherState.Lattice, v => WeatherState.Lattice = v, false).Toggle(MenuPage.Lighting, "Light finds its way indoors");
            Number("latticeStrength", nameof(WeatherState.LatticeStrength), () => WeatherState.LatticeStrength, v => WeatherState.LatticeStrength = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Sky light (x)", 0f, 4f, 2).In("x");
            Number("latticeFloor", nameof(WeatherState.LatticeFloor), () => WeatherState.LatticeFloor, v => WeatherState.LatticeFloor = v, 0.0005f, 0f, 0.05f).Slider(MenuPage.Lighting, "Least light indoors", 0f, 0.02f, 4);
            Number("latticeWork", nameof(WeatherState.LatticeWork), () => WeatherState.LatticeWork, v => WeatherState.LatticeWork = v, 1f, 0.1f, 4f).Slider(MenuPage.Performance, "Light update speed (x)", 0.1f, 4f, 2).In("x");
            Number("latticeLand", nameof(WeatherState.LatticeLand), () => WeatherState.LatticeLand, v => WeatherState.LatticeLand = v, 1f, 0f, 1f);
            // The sun and the shade on the world (light build, stage 3).
            Number("overcastFlat", nameof(WeatherState.OvercastFlat), () => WeatherState.OvercastFlat, v => WeatherState.OvercastFlat = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Flat overcast light", 0f, 1f, 2);
            Number("sunOnWorld", nameof(WeatherState.SunOnWorld), () => WeatherState.SunOnWorld, v => WeatherState.SunOnWorld = v, 1f, 0f, 3f).Slider(MenuPage.Lighting, "Sunlight (x)", 0f, 3f, 2).In("x");
            Number("skyShade", nameof(WeatherState.SkyShade), () => WeatherState.SkyShade, v => WeatherState.SkyShade = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Shade", 0f, 1f, 2);
            Number("skyMirror", nameof(WeatherState.SkyMirror), () => WeatherState.SkyMirror, v => WeatherState.SkyMirror = v, 22.4427f, 0f, 100f).Slider(MenuPage.Surface, "Puddle reflection", 0f, 100f, 1);
            Number("skyMirrorSharp", nameof(WeatherState.SkyMirrorSharp), () => WeatherState.SkyMirrorSharp, v => WeatherState.SkyMirrorSharp = v, 1.0985f, 0.1f, 8f).Slider(MenuPage.Surface, "Puddle sharpness", 0.1f, 8f, 2);
            Number("skyLightIndoors", nameof(WeatherState.SkyLightIndoors), () => WeatherState.SkyLightIndoors, v => WeatherState.SkyLightIndoors = v, 0.2755f, 0f, 1f).Slider(MenuPage.Lighting, "Sky mirror indoors", 0f, 1f, 2);
            Number("skyLightKeeps", nameof(WeatherState.SkyLightKeeps), () => WeatherState.SkyLightKeeps, v => WeatherState.SkyLightKeeps = v, 0f, 0f, 1f).Slider(MenuPage.Lighting, "Game fill light", 0f, 1f, 2);
            Number("rainStreakGrow", nameof(WeatherState.RainStreakGrow), () => WeatherState.RainStreakGrow, v => WeatherState.RainStreakGrow = v, 2.2315f, 0.1f, 6f).Slider(MenuPage.Precipitation, "Far drop width (x)", 0.1f, 6f, 2);
            Number("rainStreakFar", nameof(WeatherState.RainStreakFar), () => WeatherState.RainStreakFar, v => WeatherState.RainStreakFar = v, 75.2509f, 35f, 600f).Slider(MenuPage.Precipitation, "Far drop range (m)", 35f, 600f, 0).In("m");
            Number("rainStreakClose", nameof(WeatherState.RainStreakClose), () => WeatherState.RainStreakClose, v => WeatherState.RainStreakClose = v, 5f, 5f, 40f).Slider(MenuPage.Precipitation, "Near drop range (m)", 5f, 40f, 0).In("m");
            Number("rainStreakCrowd", nameof(WeatherState.RainStreakCrowd), () => WeatherState.RainStreakCrowd, v => WeatherState.RainStreakCrowd = v, 1f, 1f, 10f).Slider(MenuPage.Precipitation, "Near drop density (x)", 1f, 10f, 1).In("x");
            Number("rainStreakSlide", nameof(WeatherState.RainStreakSlide), () => WeatherState.RainStreakSlide, v => WeatherState.RainStreakSlide = v, 1f, 0f, 2f).Slider(MenuPage.Precipitation, "Motion slant (x)", 0f, 2f, 2).In("x");
            Number("visorBreath", nameof(WeatherState.VisorBreath), () => WeatherState.VisorBreath, v => WeatherState.VisorBreath = v, 2f, 0f, 6f).Slider(MenuPage.Player, "Breath mist", 0f, 6f, 2).AutoBy(nameof(WeatherState.VisorBreathAuto));
            Number("visorFrame", nameof(WeatherState.VisorFrame), () => WeatherState.VisorFrame, v => WeatherState.VisorFrame = v, 0.6216f, 0f, 1.5f).Slider(MenuPage.Player, "Visor frame", 0f, 1.5f, 2);
            Number("rainVisorBob", nameof(WeatherState.RainVisorBob), () => WeatherState.RainVisorBob, v => WeatherState.RainVisorBob = v, 0.4448f, 0f, 2f).Slider(MenuPage.Player, "Head bob", 0f, 2f, 2);
            Number("rainVisorScale", nameof(WeatherState.RainVisorScale), () => WeatherState.RainVisorScale, v => WeatherState.RainVisorScale = v, 0.9097f, 0.55f, 3f).Slider(MenuPage.Player, "Visor scale", 0.55f, 3f, 2);
            Number("rainVisorBend", nameof(WeatherState.RainVisorBend), () => WeatherState.RainVisorBend, v => WeatherState.RainVisorBend = v, 9.5948f, 0f, 20f).Slider(MenuPage.Player, "Visor bending", 0f, 20f, 1);
            Number("rainVisorAmount", nameof(WeatherState.RainVisorAmount), () => WeatherState.RainVisorAmount, v => WeatherState.RainVisorAmount = v, 5f, 0f, 5f).Slider(MenuPage.Player, "Visor rain (x)", 0f, 5f, 2);
            Number("rainGlint", nameof(WeatherState.RainGlint), () => WeatherState.RainGlint, v => WeatherState.RainGlint = v, 5f, 0f, 5f).Slider(MenuPage.Surface, "Lamp glints", 0f, 5f, 2);
            Switch("roofShelter", nameof(WeatherState.RoofShelter), () => WeatherState.RoofShelter, v => WeatherState.RoofShelter = v, true).Toggle(MenuPage.Surface, "Roofs keep it off");
            Number("rainLee", nameof(WeatherState.RainLee), () => WeatherState.RainLee, v => WeatherState.RainLee = v, 0.1856f, 0f, 1f).Slider(MenuPage.Surface, "Spray", 0f, 1f, 2);
            Switch("skyModel", nameof(WeatherState.SkyModel), () => WeatherState.SkyModel, v => WeatherState.SkyModel = v, true).Toggle(MenuPage.Global, "Weather");
            Switch("hideStock", nameof(WeatherState.HideStock), () => WeatherState.HideStock, v => WeatherState.HideStock = v, true);
            Switch("typeAuto", nameof(WeatherState.TypeAuto), () => WeatherState.TypeAuto, v => WeatherState.TypeAuto = v, true).Toggle(MenuPage.Surface, "Rain or snow by warmth");
            Switch("intensityAuto", nameof(WeatherState.IntensityAuto), () => WeatherState.IntensityAuto, v => WeatherState.IntensityAuto = v, true);
            Switch("buildAuto", nameof(WeatherState.BuildAuto), () => WeatherState.BuildAuto, v => WeatherState.BuildAuto = v, true);
            Switch("fadeAuto", nameof(WeatherState.FadeAuto), () => WeatherState.FadeAuto, v => WeatherState.FadeAuto = v, true);
            Number("lightning", nameof(WeatherState.Lightning), () => WeatherState.Lightning, v => WeatherState.Lightning = v, 2.8349f, 0f, 100f).Slider(MenuPage.Precipitation, "Lightning (x)", 0f, 100f, 1);
            Number("lightningColour", nameof(WeatherState.LightningColour), () => WeatherState.LightningColour, v => WeatherState.LightningColour = v, 2f, 0f, 2f).Slider(MenuPage.Precipitation, "Flash colour", 0f, 2f, 2);
            Number("lightningGround", nameof(WeatherState.LightningGround), () => WeatherState.LightningGround, v => WeatherState.LightningGround = v, 0.567f, 0f, 20f).Slider(MenuPage.Precipitation, "Flash on the ground", 0f, 20f, 2);
            Number("lightningReach", nameof(WeatherState.LightningReach), () => WeatherState.LightningReach, v => WeatherState.LightningReach = v, 1.3561f, 0.25f, 8f).Slider(MenuPage.Precipitation, "Lightning clouds (x)", 0.25f, 8f, 2);
            Number("lightningLength", nameof(WeatherState.LightningLength), () => WeatherState.LightningLength, v => WeatherState.LightningLength = v, 0.6008f, 0.2f, 5f).Slider(MenuPage.Precipitation, "Flash length (x)", 0.2f, 5f, 2);
            Number("lightningAcross", nameof(WeatherState.LightningAcross), () => WeatherState.LightningAcross, v => WeatherState.LightningAcross = v, 0.4062f, 0f, 1f).Slider(MenuPage.Precipitation, "Sky bolts", 0f, 1f, 2);
            Number("lightningBolts", nameof(WeatherState.LightningBolts), () => WeatherState.LightningBolts, v => WeatherState.LightningBolts = v, 0.0569f, 0f, 1f).Slider(MenuPage.Precipitation, "Ground bolts", 0f, 1f, 2);
            Number("lightningLight", nameof(WeatherState.LightningLight), () => WeatherState.LightningLight, v => WeatherState.LightningLight = v, 0.9294f, 0f, 8f).Slider(MenuPage.Precipitation, "Flash brightness", 0f, 8f, 2);
            Number("windHighGround", nameof(WeatherState.WindHighGround), () => WeatherState.WindHighGround, v => WeatherState.WindHighGround = v, 3000f, 0f, 20000f).Slider(MenuPage.Player, "High wind sound from (m)", 0f, 12000f, 0).In("m").ByPlanet(PlanetRule.Relief);
            Switch("skyBeforeGlass", nameof(WeatherState.SkyBeforeGlass), () => WeatherState.SkyBeforeGlass, v => WeatherState.SkyBeforeGlass = v, false).Toggle(MenuPage.Settings, "Sky before glass");
            Switch("runWhilePaused", nameof(WeatherState.RunWhilePaused), () => WeatherState.RunWhilePaused, v => WeatherState.RunWhilePaused = v, false).Toggle(MenuPage.Settings, "Run while paused");
            Switch("keepWithWorld", nameof(WeatherState.KeepWithWorld), () => WeatherState.KeepWithWorld, v => WeatherState.KeepWithWorld = v, true).Toggle(MenuPage.Settings, "Save with the world");
            Switch("thunderMade", nameof(WeatherState.ThunderMade), () => WeatherState.ThunderMade, v => WeatherState.ThunderMade = v, true);
            Switch("thunderHeadphones", nameof(WeatherState.ThunderHeadphones), () => WeatherState.ThunderHeadphones, v => WeatherState.ThunderHeadphones = v, true).Toggle(MenuPage.Player, "Headphones");
            Number("thunderCrack", nameof(WeatherState.ThunderCrack), () => WeatherState.ThunderCrack, v => WeatherState.ThunderCrack = v, 1f, 0f, 3f).Slider(MenuPage.Player, "Thunder crack", 0f, 3f, 2);
            Number("thunderPeals", nameof(WeatherState.ThunderPeals), () => WeatherState.ThunderPeals, v => WeatherState.ThunderPeals = v, 1.0042f, 0f, 3f).Slider(MenuPage.Player, "Thunder peals", 0f, 3f, 2);
            Number("thunderWidth", nameof(WeatherState.ThunderWidth), () => WeatherState.ThunderWidth, v => WeatherState.ThunderWidth = v, 1.3557f, 0f, 2f).Slider(MenuPage.Player, "Thunder width", 0f, 2f, 2);
            Number("thunderVolume", nameof(WeatherState.ThunderVolume), () => WeatherState.ThunderVolume, v => WeatherState.ThunderVolume = v, 2f, 0f, 2f).Slider(MenuPage.Player, "Thunder volume", 0f, 2f, 2);
            Number("airStepsFar", nameof(WeatherState.AirStepsFar), () => WeatherState.AirStepsFar, v => WeatherState.AirStepsFar = v, 64f, 8f, 64f).Slider(MenuPage.Performance, "Far air steps", 8f, 64f, 0).RoundedOff();
            Number("snowVolume", nameof(WeatherState.SnowVolume), () => WeatherState.SnowVolume, v => WeatherState.SnowVolume = v, 0.4f, 0f, 2f).Slider(MenuPage.Player, "Snow hiss", 0f, 2f, 2);
            Number("rainVolume", nameof(WeatherState.RainVolume), () => WeatherState.RainVolume, v => WeatherState.RainVolume = v, 0.6368f, 0f, 2f).Slider(MenuPage.Player, "Rain sound", 0f, 2f, 2);
            Number("localRainVolume", nameof(WeatherState.LocalRainVolume), () => WeatherState.LocalRainVolume, v => WeatherState.LocalRainVolume = v, 0.6f, 0f, 2f).Slider(MenuPage.Player, "Local rain", 0f, 2f, 2);
            Number("interiorRainVolume", nameof(WeatherState.InteriorRainVolume), () => WeatherState.InteriorRainVolume, v => WeatherState.InteriorRainVolume = v, 1f, 0f, 2f).Slider(MenuPage.Player, "Interior rain (x)", 0f, 2f, 2);
            Number("interiorRainGusts", nameof(WeatherState.InteriorRainGusts), () => WeatherState.InteriorRainGusts, v => WeatherState.InteriorRainGusts = v, 1f, 0f, 3f).Slider(MenuPage.Player, "Interior rain in gusts", 0f, 3f, 2);
            Whole("interiorRainSound", nameof(WeatherState.InteriorRainSound), () => WeatherState.InteriorRainSound, v => WeatherState.InteriorRainSound = v, 0, LocalWeatherSound.InsideNames.Length - 1f).Choice(MenuPage.Player, "Interior rain sound", LocalWeatherSound.InsideNames);
            Number("indoorRainNear", nameof(WeatherState.IndoorRainNear), () => WeatherState.IndoorRainNear, v => WeatherState.IndoorRainNear = v, 1f, 0f, 2f).Slider(MenuPage.Player, "Indoor rain by distance", 0f, 2f, 2);
            Number("rainSoundDirection", nameof(WeatherState.RainSoundDirection), () => WeatherState.RainSoundDirection, v => WeatherState.RainSoundDirection = v, 1f, 0f, 2f).Slider(MenuPage.Player, "Rain sound direction", 0f, 2f, 2);
            Number("windVolume", nameof(WeatherState.WindVolume), () => WeatherState.WindVolume, v => WeatherState.WindVolume = v, 0.6f, 0f, 2f).Slider(MenuPage.Player, "Wind volume", 0f, 2f, 2);
            Number("gustiness", nameof(WeatherState.Gustiness), () => WeatherState.Gustiness, v => WeatherState.Gustiness = v, 1.5559f, 0f, 2f).Slider(MenuPage.Precipitation, "Gusts (x)", 0f, 2f, 2);
            Number("smallGusts", nameof(WeatherState.SmallGusts), () => WeatherState.SmallGusts, v => WeatherState.SmallGusts = v, 1f, 0f, 2f).Slider(MenuPage.Precipitation, "Small gusts", 0f, 2f, 2);
            Number("grassBend", nameof(WeatherState.GrassBend), () => WeatherState.GrassBend, v => WeatherState.GrassBend = v, 1.0164f, 0f, 3f).Slider(MenuPage.Precipitation, "Grass bend (x)", 0f, 3f, 2);
            Number("skySpeed", nameof(WeatherState.SkySpeed), () => WeatherState.SkySpeed, v => WeatherState.SkySpeed = v, 1f, 0f, 5000f).RatioSlider(MenuPage.Global, "Time speed (x)", 2000f).In("x").ByPlanet(PlanetRule.Same);
            // (How many times as deep as suits the planet the weather is: the factors below are worked out with it, so it has none itself. 2026-12-14.)
            Number("weatherDepth", nameof(WeatherState.WeatherDepth), () => WeatherState.WeatherDepth, v => WeatherState.WeatherDepth = v, 1f, 0f, 4f).Slider(MenuPage.Global, "Weather depth (x)", 0f, 2f, 2).In("x").Curved(0.6f, 1.4f);
            Whole("skyShow", nameof(WeatherState.SkyShow), () => WeatherState.SkyShow, v => WeatherState.SkyShow = v, 0, ConditionViews.Names.Length - 1f).Choice(MenuPage.Settings, "Show (test)", ConditionViews.Names);
            Switch("skyDrive", nameof(WeatherState.SkyDrive), () => WeatherState.SkyDrive, v => WeatherState.SkyDrive = v, true).Toggle(MenuPage.Global, "Model drives the weather here");
            Number("skySteps", nameof(WeatherState.SkySteps), () => WeatherState.SkySteps, v => WeatherState.SkySteps = v, 128f, 8f, 128f).Slider(MenuPage.Performance, "Max cloud steps", 16f, 128f, 0).ResetsTo(64f);
            Number("cloudGroundShadow", nameof(WeatherState.CloudGroundShadow), () => WeatherState.CloudGroundShadow, v => WeatherState.CloudGroundShadow = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Cloud shadow", 0f, 1f, 2);
            Number("cloudRays", nameof(WeatherState.CloudRays), () => WeatherState.CloudRays, v => WeatherState.CloudRays = v, 1.4681f, 0f, 12f).Slider(MenuPage.Lighting, "Light shafts", 0f, 10f, 1);
            Switch("ownAir", nameof(WeatherState.OwnAir), () => WeatherState.OwnAir, v => WeatherState.OwnAir = v, true);
            Switch("tintGameSun", nameof(WeatherState.TintGameSun), () => WeatherState.TintGameSun, v => WeatherState.TintGameSun = v, true);
            Number("airLight", nameof(WeatherState.AirBright), () => WeatherState.AirBright, v => WeatherState.AirBright = v, 1.55f, 0f, 50f).RatioSlider(MenuPage.Atmosphere, "Air brightness", 50f);
            Number("airMist", nameof(WeatherState.AirMist), () => WeatherState.AirMist, v => WeatherState.AirMist = v, 9.7353f, 0f, 40f).Slider(MenuPage.Atmosphere, "Mist (x)", 0f, 30f, 1).ByPlanet(PlanetRule.PerMetre);
            Number("airDepth", nameof(WeatherState.AirDepth), () => WeatherState.AirDepth, v => WeatherState.AirDepth = v, 3109.218f, 1000f, 12000f).Slider(MenuPage.Atmosphere, "Air depth (m)", 1000f, 12000f, 0).In("m").ByPlanet(PlanetRule.AirDepth);
            Number("airHorizon", nameof(WeatherState.AirHorizon), () => WeatherState.AirHorizon, v => WeatherState.AirHorizon = v, 12f, 1f, 20f).Slider(MenuPage.Atmosphere, "Air towards horizon", 1f, 12f, 1);
            Number("airMistHeight", nameof(WeatherState.AirMistHeight), () => WeatherState.AirMistHeight, v => WeatherState.AirMistHeight = v, 785.4349f, 50f, 10000f).Slider(MenuPage.Atmosphere, "Mist height (m)", 100f, 6000f, 0).In("m").ByPlanet(PlanetRule.AirDepth);
            Number("airMistSharp", nameof(WeatherState.AirMistSharp), () => WeatherState.AirMistSharp, v => WeatherState.AirMistSharp = v, 1.3356f, 0.3f, 6f).Slider(MenuPage.Atmosphere, "Mist top", 0.3f, 5f, 2);
            Number("airMistContrast", nameof(WeatherState.AirMistContrast), () => WeatherState.AirMistContrast, v => WeatherState.AirMistContrast = v, 5f, 0f, 6f).Slider(MenuPage.Atmosphere, "Mist by humidity", 0f, 5f, 2);
            Number("airMistPatchy", nameof(WeatherState.AirMistPatchy), () => WeatherState.AirMistPatchy, v => WeatherState.AirMistPatchy = v, 1f, 0f, 1f).Slider(MenuPage.Atmosphere, "Mist patches", 0f, 1f, 2);
            Switch("cloudSunShadow", nameof(WeatherState.CloudSunShadow), () => WeatherState.CloudSunShadow, v => WeatherState.CloudSunShadow = v, true);
            Switch("moonShadows", nameof(WeatherState.MoonShadows), () => WeatherState.MoonShadows, v => WeatherState.MoonShadows = v, true).Toggle(MenuPage.Lighting, "Moon shadows");
            Number("moonShadowStrength", nameof(WeatherState.MoonShadowStrength), () => WeatherState.MoonShadowStrength, v => WeatherState.MoonShadowStrength = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Moon shadow strength", 0f, 1f, 2);
            Number("moonShadowSharpness", nameof(WeatherState.MoonShadowSharpness), () => WeatherState.MoonShadowSharpness, v => WeatherState.MoonShadowSharpness = v, 1f, 0f, 2f).Slider(MenuPage.Lighting, "Moon shadow sharpness", 0f, 2f, 2);
            Number("lightningShadows", nameof(WeatherState.LightningShadows), () => WeatherState.LightningShadows, v => WeatherState.LightningShadows = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Lightning shadows", 0f, 1f, 2);
            // The new weather system.
            // The controls of the new weather (WeatherState.Model.cs, AirControls.cs): each multiplies what is real. 1 is the planet as it is, 0 none of it.
            Number("modelMoisture", nameof(WeatherState.ModelMoisture), () => WeatherState.ModelMoisture, v => WeatherState.ModelMoisture = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Moisture (x)", 0f, 3f, 2).In("x").Curved(0.8f, 1.2f);
            Number("modelRain", nameof(WeatherState.ModelRain), () => WeatherState.ModelRain, v => WeatherState.ModelRain = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Rain and snow (x)", 0f, 3f, 2).In("x");
            Number("modelWind", nameof(WeatherState.ModelWind), () => WeatherState.ModelWind, v => WeatherState.ModelWind = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Wind (x)", 0f, 3f, 2).In("x").Curved(0.3f, 1.8f);
            Number("modelHeat", nameof(WeatherState.ModelHeat), () => WeatherState.ModelHeat, v => WeatherState.ModelHeat = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Warmth (x)", 0f, 3f, 2).In("x").Curved(0.7f, 1.4f);
            Number("modelHigh", nameof(WeatherState.ModelHigh), () => WeatherState.ModelHigh, v => WeatherState.ModelHigh = v, 1f, 0f, 3f).Slider(MenuPage.Global, "High cloud (x)", 0f, 3f, 2).In("x");
            Number("modelDust", nameof(WeatherState.ModelDust), () => WeatherState.ModelDust, v => WeatherState.ModelDust = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Dust storms (x)", 0f, 3f, 2).In("x");
            Number("modelSpin", nameof(WeatherState.ModelSpin), () => WeatherState.ModelSpin, v => WeatherState.ModelSpin = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Planet spin (x)", 0f, 3f, 2).In("x").Curved(0.5f, 2.5f);
            Number("modelRising", nameof(WeatherState.ModelRising), () => WeatherState.ModelRising, v => WeatherState.ModelRising = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Heaps and showers (x)", 0f, 3f, 2).In("x");
            Number("modelInstability", nameof(WeatherState.ModelInstability), () => WeatherState.ModelInstability, v => WeatherState.ModelInstability = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Thunderstorms (x)", 0f, 3f, 2).In("x");
            Number("modelLid", nameof(WeatherState.ModelLid), () => WeatherState.ModelLid, v => WeatherState.ModelLid = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Lid on heaps (x)", 0f, 3f, 2).In("x");
            Number("modelLowsLikely", nameof(WeatherState.ModelLowsLikely), () => WeatherState.ModelLowsLikely, v => WeatherState.ModelLowsLikely = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Lows (x)", 0f, 3f, 2).In("x").Curved(0f, 2f);
            Number("modelLowsSize", nameof(WeatherState.ModelLowsSize), () => WeatherState.ModelLowsSize, v => WeatherState.ModelLowsSize = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Low size (x)", 0f, 3f, 2).In("x").Curved(0.4f, 2.2f);
            Number("modelLowsStrength", nameof(WeatherState.ModelLowsStrength), () => WeatherState.ModelLowsStrength, v => WeatherState.ModelLowsStrength = v, 1f, 0f, 3f).Slider(MenuPage.Global, "Low strength (x)", 0f, 3f, 2).In("x").Curved(0.35f, 2.2f);
            // (How the cloud of the lows and of any full sky is shaped: AirModel.Arms.cs.)
            Number("modelArms", nameof(WeatherState.ModelArms), () => WeatherState.ModelArms, v => WeatherState.ModelArms = v, 1f, 0f, 2f).Slider(MenuPage.Global, "Spiral arms (x)", 0f, 2f, 2).In("x");
            Number("modelBreaks", nameof(WeatherState.ModelBreaks), () => WeatherState.ModelBreaks, v => WeatherState.ModelBreaks = v, 1f, 0f, 2f).Slider(MenuPage.Global, "Broken tops (x)", 0f, 2f, 2).In("x");
            Number("wxCellSize", nameof(WeatherState.WxCellSize), () => WeatherState.WxCellSize, v => WeatherState.WxCellSize = v, 1f, 0.25f, 4f).Slider(MenuPage.Global, "Cloud size (x)", 0.25f, 3f, 2).Curved(0.55f, 1.6f);
            Number("wxCellLife", nameof(WeatherState.WxCellLife), () => WeatherState.WxCellLife, v => WeatherState.WxCellLife = v, 1f, 0.1f, 10f).Slider(MenuPage.Global, "Cloud life (x)", 0.1f, 4f, 2).Curved(0.35f, 1.8f);
            Number("wxCloudSolid", nameof(WeatherState.WxCloudSolid), () => WeatherState.WxCloudSolid, v => WeatherState.WxCloudSolid = v, 1f, 0.05f, 10f).Slider(MenuPage.Clouds, "Cloud thickness (x)", 0.1f, 4f, 2);
            Number("wxHighSolid", nameof(WeatherState.WxHighSolid), () => WeatherState.WxHighSolid, v => WeatherState.WxHighSolid = v, 1f, 0.05f, 8f).Slider(MenuPage.Clouds, "High cloud thickness (x)", 0.1f, 4f, 2);
            Number("wxCloudBright", nameof(WeatherState.WxCloudBright), () => WeatherState.WxCloudBright, v => WeatherState.WxCloudBright = v, 0.88f, 0f, 8f).Slider(MenuPage.Clouds, "Cloud brightness (x)", 0f, 4f, 2);
            Number("wxUnderlight", nameof(WeatherState.WxUnderlight), () => WeatherState.WxUnderlight, v => WeatherState.WxUnderlight = v, 1f, 0f, 4f);
            Switch("wxEdges", nameof(WeatherState.WxEdges), () => WeatherState.WxEdges, v => WeatherState.WxEdges = v, true).Toggle(MenuPage.Clouds, "Cloud edges");
            Number("flatFarCloud", nameof(WeatherState.FlatFarCloud), () => WeatherState.FlatFarCloud, v => WeatherState.FlatFarCloud = v, 1f, 0.25f, 2f).Slider(MenuPage.Clouds, "Flat far cloud from (x)", 0.25f, 2f, 2).In("x");
            Switch("wxShowLooks", nameof(WeatherState.WxShowLooks), () => WeatherState.WxShowLooks, v => WeatherState.WxShowLooks = v, false).Toggle(MenuPage.Settings, "Colour looks (test)");
            // (What the owner sets for each look of the edges. It is kept in CloudLooks and not in WeatherState, so it has no field here; nor does it go by the planet: CloudLooks scales what it multiplies. The menu takes the same labels and ranges from there.)
            for (int k = 0; k < CloudLooks.Looks; k++)
            {
                string name = "wxEdge" + CloudLooks.Keys[k];
                float[] of = CloudLooks.Set[k];
                int[] kinds = CloudLooks.Kinds[k];
                for (int n = 0; n < CloudLooks.Noises; n++)
                {
                    int at = n;
                    if (CloudLooks.HasNoise(k, n))
                        Whole(name + CloudLooks.KindKey(n), null, () => kinds[at], v => kinds[at] = v, CloudLooks.BuiltKind(k, n), CloudLooks.TypesOf(n).Length - 1f).Unread(CloudLooks.BuiltKind(k, n)).Choice(MenuPage.Clouds, CloudLooks.KindLabel(n), CloudLooks.TypesOf(n));
                }

                for (int n = 0; n < CloudLooks.Sliders; n++)
                {
                    int at = n;
                    if (!CloudLooks.Has(k, n))
                        continue;
                    SettingDef def = Number(name + CloudLooks.SetKey(k, n), null, () => of[at], v => of[at] = v, 1f, CloudLooks.Least[n], CloudLooks.FileMost(n));
                    if (CloudLooks.Label(k, n) != null)
                        def.Slider(MenuPage.Clouds, CloudLooks.Label(k, n), CloudLooks.Least[n], CloudLooks.Most[n], 2).In("x");
                    // (An underside that moves with the edges has no size of its own.)
                    if (n == CloudLooks.UnderSize)
                        def.OnlyIf(() => kinds[CloudLooks.Under] > 0);
                }
            }

            Switch("lightVolume", nameof(WeatherState.LightVolume), () => WeatherState.LightVolume, v => WeatherState.LightVolume = v, true);
            Switch("groundShadowFromVolume", nameof(WeatherState.GroundShadowFromVolume), () => WeatherState.GroundShadowFromVolume, v => WeatherState.GroundShadowFromVolume = v, true).Toggle(MenuPage.Performance, "Sharp cloud shadows");
            Switch("trustKeptStill", nameof(WeatherState.TrustKeptStill), () => WeatherState.TrustKeptStill, v => WeatherState.TrustKeptStill = v, true).Toggle(MenuPage.Settings, "Keep thin clouds");
            Switch("steadyJoin", nameof(WeatherState.SteadyJoin), () => WeatherState.SteadyJoin, v => WeatherState.SteadyJoin = v, true).Toggle(MenuPage.Settings, "Stabilize clouds");
            Number("outlineSoftness", nameof(WeatherState.OutlineSoftness), () => WeatherState.OutlineSoftness, v => WeatherState.OutlineSoftness = v, 1f, 0f, 3f).Slider(MenuPage.Settings, "Outline softening", 0f, 3f, 2);
            Number("outlineSharpness", nameof(WeatherState.OutlineSharpness), () => WeatherState.OutlineSharpness, v => WeatherState.OutlineSharpness = v, 0.4565f, 0f, 4f).Slider(MenuPage.Settings, "Outline sharpness", 0f, 4f, 1);
            Switch("smoothThinOutlines", nameof(WeatherState.SmoothThinOutlines), () => WeatherState.SmoothThinOutlines, v => WeatherState.SmoothThinOutlines = v, false).Toggle(MenuPage.Settings, "Smooth thin clouds");
            Switch("smoothOutlines", nameof(WeatherState.SmoothOutlines), () => WeatherState.SmoothOutlines, v => WeatherState.SmoothOutlines = v, true).Toggle(MenuPage.Settings, "Smooth cloud outlines");
            Number("pixelShare", nameof(WeatherState.PixelShare), () => WeatherState.PixelShare, v => WeatherState.PixelShare = v, 0f, 0f, 2f).Slider(MenuPage.Settings, "Pixel spread (px)", 0f, 2f, 2);
            Switch("airGrid", nameof(WeatherState.AirGrid), () => WeatherState.AirGrid, v => WeatherState.AirGrid = v, true);
            Number("airGridWide", nameof(WeatherState.AirGridWide), () => WeatherState.AirGridWide, v => WeatherState.AirGridWide = v, 320f, 64f, 320f);      // (the most there can be: the rows "Haze detail" and "Haze depth" of the PERFORMANCE page choose from there down)
            Number("airGridSheets", nameof(WeatherState.AirGridSheets), () => WeatherState.AirGridSheets, v => WeatherState.AirGridSheets = v, 128f, 16f, 128f);
            Number("lightVolSide", nameof(WeatherState.LightVolSide), () => WeatherState.LightVolSide, v => WeatherState.LightVolSide = v, 384f, 64f, 384f).Slider(MenuPage.Performance, "Shadow grid size", 64f, 384f, 0);
            Number("lightVolLevels", nameof(WeatherState.LightVolLevels), () => WeatherState.LightVolLevels, v => WeatherState.LightVolLevels = v, 64f, 8f, 64f).Slider(MenuPage.Performance, "Shadow grid levels", 8f, 64f, 0);
            Number("lightVolFrames", nameof(WeatherState.LightVolFrames), () => WeatherState.LightVolFrames, v => WeatherState.LightVolFrames = v, 54.3852f, 1f, 64f).Slider(MenuPage.Performance, "Shadow grid frames", 1f, 64f, 0);
            Number("cloudOvercast", nameof(WeatherState.CloudOvercast), () => WeatherState.CloudOvercast, v => WeatherState.CloudOvercast = v, 1f, 0f, 1f).Slider(MenuPage.Lighting, "Overcast dims fill light", 0f, 1f, 2);
            Number("cloudHaze", nameof(WeatherState.CloudHaze), () => WeatherState.CloudHaze, v => WeatherState.CloudHaze = v, 2.0742f, 0f, 8f).Slider(MenuPage.Atmosphere, "Air thickness", 0f, 4f, 2);
            Number("sunsetDepth", nameof(WeatherState.CloudSunset), () => WeatherState.CloudSunset, v => WeatherState.CloudSunset = v, 4f, 0f, 4f);
            Number("sunsetWorld", nameof(WeatherState.SunsetWorld), () => WeatherState.SunsetWorld, v => WeatherState.SunsetWorld = v, 0.02f, 0.01f, 4f);
            // The new drawing of the cloud (CloudDraw.cs), on trial: off unless the owner switches it on.
            Switch("cloudDrawNew", nameof(WeatherState.CloudDrawNew), () => WeatherState.CloudDrawNew, v => WeatherState.CloudDrawNew = v, false).Toggle(MenuPage.Settings, "Near and far clouds");
            Number("drawDetail", nameof(WeatherState.DrawDetail), () => WeatherState.DrawDetail, v => WeatherState.DrawDetail = v, 1f, 0.25f, 4f).Slider(MenuPage.Performance, "Cloud detail", 0.25f, 4f, 2);
            Number("drawSlide", nameof(WeatherState.DrawSlide), () => WeatherState.DrawSlide, v => WeatherState.DrawSlide = v, 1f, 0.25f, 4f).Slider(MenuPage.Performance, "Far map reach", 0.25f, 4f, 2);
            Number("drawFixed", nameof(WeatherState.DrawFixed), () => WeatherState.DrawFixed, v => WeatherState.DrawFixed = v, 0f, 0f, 50f);
            Whole("drawShow", nameof(WeatherState.DrawShow), () => WeatherState.DrawShow, v => WeatherState.DrawShow = v, 0, 5f).Choice(MenuPage.Settings, "Show who draws (test)", Sky.DrawShowNames);
            Whole("showBorders", nameof(WeatherState.ShowBorders), () => WeatherState.ShowBorders, v => WeatherState.ShowBorders = v, 0, 7f).Choice(MenuPage.Settings, "Show borders (test)", Sky.BorderNames);
            Number("cloudScale", nameof(WeatherState.CloudScale), () => WeatherState.CloudScale, v => WeatherState.CloudScale = v, 5.7879f, 1f, 8f).Slider(MenuPage.Settings, "Draw scale (1/x)", 1f, 8f, 0);
            Number("cloudFrames", nameof(WeatherState.CloudFrames), () => WeatherState.CloudFrames, v => WeatherState.CloudFrames = v, 1f, 1f, 256f).Slider(MenuPage.Settings, "Build-up (frames)", 1f, 128f, 0);
            // The record of light (LightRecord.cs).
            Switch("lightRecord", nameof(WeatherState.LightRecord), () => WeatherState.LightRecord, v => WeatherState.LightRecord = v, true);
            Number("duskLength", nameof(WeatherState.DuskLength), () => WeatherState.DuskLength, v => WeatherState.DuskLength = v, 3f, 0.25f, 12f).Slider(MenuPage.Atmosphere, "Dusk length (x)", 1f, 8f, 2);
            Number("duskBright", nameof(WeatherState.DuskBright), () => WeatherState.DuskBright, v => WeatherState.DuskBright = v, 1f, 0f, 3f).Slider(MenuPage.Atmosphere, "Dusk brightness", 0f, 2f, 2);
            Number("duskColour", nameof(WeatherState.DuskColour), () => WeatherState.DuskColour, v => WeatherState.DuskColour = v, 1.25f, 0f, 4f).Slider(MenuPage.Atmosphere, "Dusk colour", 0f, 2.5f, 2);
            Number("duskPurple", nameof(WeatherState.DuskPurple), () => WeatherState.DuskPurple, v => WeatherState.DuskPurple = v, 1f, 0f, 8f).Slider(MenuPage.Atmosphere, "Dusk purple", 0f, 4f, 2);
            Number("cloudSkyLevel", nameof(WeatherState.CloudSkyLight), () => WeatherState.CloudSkyLight, v => WeatherState.CloudSkyLight = v, 0.36f, 0f, 8f).Was("cloudSkyLight", SkyLightWas).Slider(MenuPage.Lighting, "Sky light on cloud", 0f, 3f, 2);
            Number("cloudSkyColour", nameof(WeatherState.CloudSkyColour), () => WeatherState.CloudSkyColour, v => WeatherState.CloudSkyColour = v, 0.8f, 0f, 4f).Slider(MenuPage.Lighting, "Sky light colour on cloud", 0f, 2.5f, 2);
            Number("skyFillCloud", nameof(WeatherState.SkyFillCloud), () => WeatherState.SkyFillCloud, v => WeatherState.SkyFillCloud = v, 1f, 0f, 8f).Slider(MenuPage.Lighting, "Sky fill in cloud shade", 0f, 3f, 2);
            Switch("skyFillLooks", nameof(WeatherState.SkyFillLooks), () => WeatherState.SkyFillLooks, v => WeatherState.SkyFillLooks = v, true).Toggle(MenuPage.Performance, "Sky fill: look around");
            Number("cloudGroundLight", nameof(WeatherState.CloudGroundLight), () => WeatherState.CloudGroundLight, v => WeatherState.CloudGroundLight = v, 0.2f, 0f, 8f).Slider(MenuPage.Lighting, "Ground light on cloud", 0f, 2f, 2);
            Switch("cloudLetsDown", nameof(WeatherState.CloudLetsDown), () => WeatherState.CloudLetsDown, v => WeatherState.CloudLetsDown = v, true);
            Number("greyUnderCloud", nameof(WeatherState.GreyUnderCloud), () => WeatherState.GreyUnderCloud, v => WeatherState.GreyUnderCloud = v, 0.85f, 0f, 1f).Slider(MenuPage.Lighting, "Grey under cloud", 0f, 1f, 2);
            Number("brightUnderCloud", nameof(WeatherState.BrightUnderCloud), () => WeatherState.BrightUnderCloud, v => WeatherState.BrightUnderCloud = v, 1f, 0f, 8f).Slider(MenuPage.Lighting, "Bright under cloud", 0f, 3f, 2);
            Number("planetShine", nameof(WeatherState.PlanetShine), () => WeatherState.PlanetShine, v => WeatherState.PlanetShine = v, 1f, 0f, 10f).Slider(MenuPage.Lighting, "Planet light (x)", 0f, 5f, 2);
            Number("starBright", nameof(WeatherState.StarBright), () => WeatherState.StarBright, v => WeatherState.StarBright = v, 1f, 0f, 20f).Slider(MenuPage.Lighting, "Starlight (x)", 0f, 5f, 2);
            Number("starBlue", nameof(WeatherState.StarBlue), () => WeatherState.StarBlue, v => WeatherState.StarBlue = v, 0.5f, 0f, 1f).Slider(MenuPage.Lighting, "Starlight blue", 0f, 1f, 2);
            Number("lightningFar", nameof(WeatherState.LightningFar), () => WeatherState.LightningFar, v => WeatherState.LightningFar = v, 1f, 0f, 2f).Slider(MenuPage.Lighting, "Distant lightning", 0f, 2f, 2);
            Number("moonBright", nameof(WeatherState.MoonBright), () => WeatherState.MoonBright, v => WeatherState.MoonBright = v, 1f, 0f, 20f).Slider(MenuPage.Lighting, "Moonlight (x)", 0f, 5f, 2);

            // Light in cloud, bounce light, shade and haze: the finer rows of the LIGHTING page. All 1 as built in, and the picture is then what it was without them.
            Number("cloudScatter", nameof(WeatherState.CloudScatter), () => WeatherState.CloudScatter, v => WeatherState.CloudScatter = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Light scattered in cloud (x)", 0f, 3f, 2).In("x");
            Number("cloudScatterDepth", nameof(WeatherState.CloudScatterDepth), () => WeatherState.CloudScatterDepth, v => WeatherState.CloudScatterDepth = v, 1f, 0.1f, 8f).Slider(MenuPage.Lighting, "Scattering depth (x)", 0.25f, 4f, 2).In("x");
            Number("cloudGlow", nameof(WeatherState.CloudGlow), () => WeatherState.CloudGlow, v => WeatherState.CloudGlow = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Cloud glow towards sun (x)", 0f, 3f, 2).In("x");
            Number("cloudNight", nameof(WeatherState.CloudNight), () => WeatherState.CloudNight, v => WeatherState.CloudNight = v, 1f, 0f, 5f).Slider(MenuPage.Lighting, "Cloud at night (x)", 0f, 4f, 2).In("x");
            Number("bounceLight", nameof(WeatherState.BounceLight), () => WeatherState.BounceLight, v => WeatherState.BounceLight = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Bounce light (x)", 0f, 4f, 2).In("x");
            Number("bounceColour", nameof(WeatherState.BounceColour), () => WeatherState.BounceColour, v => WeatherState.BounceColour = v, 1f, 0f, 3f).Slider(MenuPage.Lighting, "Bounce colour (x)", 0f, 3f, 2).In("x");
            Number("shadeColour", nameof(WeatherState.ShadeColour), () => WeatherState.ShadeColour, v => WeatherState.ShadeColour = v, 1f, 0f, 3f).Slider(MenuPage.Lighting, "Shade colour (x)", 0f, 2f, 2).In("x");
            Number("cornerShade", nameof(WeatherState.CornerShade), () => WeatherState.CornerShade, v => WeatherState.CornerShade = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Corner shade (x)", 0f, 3f, 2).In("x");
            Number("hazeGlow", nameof(WeatherState.HazeGlow), () => WeatherState.HazeGlow, v => WeatherState.HazeGlow = v, 1f, 0f, 4f).Slider(MenuPage.Lighting, "Haze glow towards sun (x)", 0f, 3f, 2).In("x");
            Number("cloudAmbientColour", nameof(WeatherState.CloudAmbientColour), () => WeatherState.CloudAmbientColour, v => WeatherState.CloudAmbientColour = v, 0.6444f, 0f, 4f);
            Number("stepNear", nameof(WeatherState.StepNear), () => WeatherState.StepNear, v => WeatherState.StepNear = v, 20f, 20f, 500f).Slider(MenuPage.Performance, "Near step (m)", 20f, 300f, 0).In("m").ByPlanet(PlanetRule.AirDepthLess);
            Number("stepFar", nameof(WeatherState.StepFar), () => WeatherState.StepFar, v => WeatherState.StepFar = v, 3000f, 20f, 5000f).Slider(MenuPage.Performance, "Far step (m)", 50f, 3000f, 0).In("m");
            Number("stepFarAt", nameof(WeatherState.StepFarAt), () => WeatherState.StepFarAt, v => WeatherState.StepFarAt = v, 150000f, 1000f, 200000f).Slider(MenuPage.Performance, "Far step distance (km)", 2f, 150f, 0).Shown(0.001f).In("km");
            Number("precipDensity", nameof(WeatherState.PrecipDensity), () => WeatherState.PrecipDensity, v => WeatherState.PrecipDensity = v, 10f, 0f, 10f).Slider(MenuPage.Precipitation, "Rain and snow amount", 0f, 10f, 2);
            Number("precipSharp", nameof(WeatherState.PrecipSharp), () => WeatherState.PrecipSharp, v => WeatherState.PrecipSharp = v, 15.4933f, 0.25f, 20f).Slider(MenuPage.Precipitation, "Shower edge", 0.25f, 20f, 2);
            Number("precipRipple", nameof(WeatherState.PrecipRipple), () => WeatherState.PrecipRipple, v => WeatherState.PrecipRipple = v, 0.514f, 0f, 3f).Slider(MenuPage.Precipitation, "Rain gust sheets", 0f, 3f, 2);
            Number("rainStreakBend", nameof(WeatherState.RainStreakBend), () => WeatherState.RainStreakBend, v => WeatherState.RainStreakBend = v, 7.2366f, 0f, 8f).Slider(MenuPage.Precipitation, "Drop bending", 0f, 8f, 2);
            Number("rainStreakLength", nameof(WeatherState.RainStreakLength), () => WeatherState.RainStreakLength, v => WeatherState.RainStreakLength = v, 0.1f, 0.1f, 6f).Slider(MenuPage.Precipitation, "Base streak length (x)", 0.1f, 6f, 2).In("x");
            Number("rainStreakSpeed", nameof(WeatherState.RainStreakSpeed), () => WeatherState.RainStreakSpeed, v => WeatherState.RainStreakSpeed = v, 1f, 0.05f, 4f).Slider(MenuPage.Precipitation, "Drop speed (x)", 0.05f, 4f, 2).In("x");
            Number("rainStreakWidth", nameof(WeatherState.RainStreakWidth), () => WeatherState.RainStreakWidth, v => WeatherState.RainStreakWidth = v, 3.241f, 0.2f, 8f).Slider(MenuPage.Precipitation, "Base streak width (x)", 0.2f, 8f, 2).In("x");
            Number("rainStreakShow", nameof(WeatherState.RainStreakShow), () => WeatherState.RainStreakShow, v => WeatherState.RainStreakShow = v, 1.6085f, 0f, 4f).Slider(MenuPage.Precipitation, "Drop opacity (x)", 0f, 4f, 2).In("x");
            Number("rainStreaks", nameof(WeatherState.RainStreaks), () => WeatherState.RainStreaks, v => WeatherState.RainStreaks = v, 3.9676f, 0f, 2000f).Slider(MenuPage.Precipitation, "Base drop density", 0f, 200f, 1);
            Number("rainStreakLamp", nameof(WeatherState.RainStreakLamp), () => WeatherState.RainStreakLamp, v => WeatherState.RainStreakLamp = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Lamps on drops", 0f, 4f, 2);
            Number("rainStreakLight", nameof(WeatherState.RainStreakLight), () => WeatherState.RainStreakLight, v => WeatherState.RainStreakLight = v, 0.0807f, 0f, 4f).Slider(MenuPage.Precipitation, "Drop brightness", 0f, 4f, 2);
            Number("snowFlakes", nameof(WeatherState.SnowFlakes), () => WeatherState.SnowFlakes, v => WeatherState.SnowFlakes = v, 0.7323f, 0f, 400f).Slider(MenuPage.Precipitation, "Snowflakes", 0f, 40f, 1).WhenRead(() => _snowHasItsOwn = true);
            Number("snowDrift", nameof(WeatherState.SnowDrift), () => WeatherState.SnowDrift, v => WeatherState.SnowDrift = v, 0f, 0f, 5f).Slider(MenuPage.Precipitation, "Blowing snow", 0f, 5f, 2);
            Number("snowDriftGrowth", nameof(WeatherState.SnowDriftGrowth), () => WeatherState.SnowDriftGrowth, v => WeatherState.SnowDriftGrowth = v, 20f, 0f, 300f).Slider(MenuPage.Precipitation, "Height growth (%)", 0f, 300f, 0);
            Number("snowDriftFollow", nameof(WeatherState.SnowDriftFollow), () => WeatherState.SnowDriftFollow, v => WeatherState.SnowDriftFollow = v, 50f, 0f, 100f).Slider(MenuPage.Precipitation, "Terrain following (%)", 0f, 100f, 0);
            Number("snowDriftHeight", nameof(WeatherState.SnowDriftHeight), () => WeatherState.SnowDriftHeight, v => WeatherState.SnowDriftHeight = v, 5f, 0.5f, 40f).Slider(MenuPage.Precipitation, "Blowing snow depth (m)", 0.5f, 40f, 1).In("m").ByPlanet(PlanetRule.Same);
            Number("snowBright", nameof(WeatherState.SnowBright), () => WeatherState.SnowBright, v => WeatherState.SnowBright = v, 8f, 0.6f, 8f).Slider(MenuPage.Surface, "Ground snow brightness", 0.6f, 8f, 2);
            Number("snowLightOurs", nameof(WeatherState.SnowLightOurs), () => WeatherState.SnowLightOurs, v => WeatherState.SnowLightOurs = v, 0f, 0f, 2f).Slider(MenuPage.Surface, "Light in fallen snow (x)", 0f, 2f, 2).In("x");
            Number("snowLightPlanet", nameof(WeatherState.SnowLightPlanet), () => WeatherState.SnowLightPlanet, v => WeatherState.SnowLightPlanet = v, 0f, 0f, 2f).Slider(MenuPage.Surface, "Light in planet snow (x)", 0f, 2f, 2).In("x");
            Number("snowLightSparkle", nameof(WeatherState.SnowLightSparkle), () => WeatherState.SnowLightSparkle, v => WeatherState.SnowLightSparkle = v, 0f, 0f, 2f).Slider(MenuPage.Surface, "Snow sparkle (x)", 0f, 2f, 2).In("x");
            Switch("snow3d", nameof(WeatherState.Snow3D), () => WeatherState.Snow3D, v => WeatherState.Snow3D = v, false).Toggle(MenuPage.Surface, "3D snow");
            Number("snow3dDepth", nameof(WeatherState.Snow3DDepth), () => WeatherState.Snow3DDepth, v => WeatherState.Snow3DDepth = v, 1f, 0f, 3f).Slider(MenuPage.Surface, "Snow depth (x)", 0f, 3f, 2).In("x");
            Number("snow3dOwn", nameof(WeatherState.Snow3DOwn), () => WeatherState.Snow3DOwn, v => WeatherState.Snow3DOwn = v, 25f, 0f, 60f).Slider(MenuPage.Surface, "Depth on planet snow (cm)", 0f, 60f, 0).In("cm");
            Number("snow3dPrints", nameof(WeatherState.Snow3DPrints), () => WeatherState.Snow3DPrints, v => WeatherState.Snow3DPrints = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Footprints (x)", 0f, 2f, 2).In("x");
            Number("snow3dDrifts", nameof(WeatherState.Snow3DDrifts), () => WeatherState.Snow3DDrifts, v => WeatherState.Snow3DDrifts = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Drifts (x)", 0f, 2f, 2).In("x");
            Number("snow3dRelief", nameof(WeatherState.Snow3DRelief), () => WeatherState.Snow3DRelief, v => WeatherState.Snow3DRelief = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Snow surface relief (x)", 0f, 2f, 2).In("x");
            Number("snow3dLight", nameof(WeatherState.Snow3DLight), () => WeatherState.Snow3DLight, v => WeatherState.Snow3DLight = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Light through snow (x)", 0f, 2f, 2).In("x");
            Number("snow3dFar", nameof(WeatherState.Snow3DFar), () => WeatherState.Snow3DFar, v => WeatherState.Snow3DFar = v, 1f, 0.25f, 2f).Slider(MenuPage.Surface, "3D snow distance (x)", 0.25f, 2f, 2).In("x");
            Number("snowDriftFall", nameof(WeatherState.SnowDriftFall), () => WeatherState.SnowDriftFall, v => WeatherState.SnowDriftFall = v, 1f, 0f, 2f).Slider(MenuPage.Precipitation, "Blown flake fall (x)", 0f, 2f, 2).In("x");
            Number("snowDriftFlakes", nameof(WeatherState.SnowDriftFlakes), () => WeatherState.SnowDriftFlakes, v => WeatherState.SnowDriftFlakes = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Blown flakes (x)", 0f, 4f, 2).In("x");
            Number("horizonPlumeKm", nameof(WeatherState.HorizonPlumeKm), () => WeatherState.HorizonPlumeKm, v => WeatherState.HorizonPlumeKm = v, 0f, 0f, 100f).Slider(MenuPage.Precipitation, "Ridge plume range (km)", 0f, 100f, 1).In("km");
            Number("plumeSize", nameof(WeatherState.PlumeSize), () => WeatherState.PlumeSize, v => WeatherState.PlumeSize = v, 1f, 0.25f, 3f).Slider(MenuPage.Precipitation, "Ridge plume size", 0.25f, 3f, 2);
            Number("plumeTail", nameof(WeatherState.PlumeTail), () => WeatherState.PlumeTail, v => WeatherState.PlumeTail = v, 1f, 0.5f, 4f).Slider(MenuPage.Precipitation, "Ridge plume tail", 0.5f, 4f, 2);
            Number("plumeHeightOffset", nameof(WeatherState.PlumeHeightOffset), () => WeatherState.PlumeHeightOffset, v => WeatherState.PlumeHeightOffset = v, 0f, -50f, 50f).Slider(MenuPage.Precipitation, "Ridge plume height offset (%)", -50f, 50f, 0);
            Number("localShadowRange", nameof(WeatherState.LocalShadowRange), () => WeatherState.LocalShadowRange, v => WeatherState.LocalShadowRange = v, 120f, 0f, 180f).Slider(MenuPage.Lighting, "Near shadows (m)", 0f, 180f, 0).In("m");
            Number("cloudInterior", nameof(WeatherState.CloudInterior), () => WeatherState.CloudInterior, v => WeatherState.CloudInterior = v, 1f, 0f, 2f).Slider(MenuPage.Lighting, "Cloud interior depth (x)", 0f, 2f, 2).In("x");
            Number("snowDriftLife", nameof(WeatherState.SnowDriftLife), () => WeatherState.SnowDriftLife, v => WeatherState.SnowDriftLife = v, 1f, 0.25f, 4f).Slider(MenuPage.Precipitation, "Drift lifetime (x)", 0.25f, 4f, 2).In("x");
            Number("snowDriftBright", nameof(WeatherState.SnowDriftBright), () => WeatherState.SnowDriftBright, v => WeatherState.SnowDriftBright = v, 1f, 0f, 5f).Slider(MenuPage.Precipitation, "Blowing snow brightness", 0f, 5f, 2);
            Number("snowDriftWhite", nameof(WeatherState.SnowDriftWhite), () => WeatherState.SnowDriftWhite, v => WeatherState.SnowDriftWhite = v, 0.6f, 0f, 1f).Slider(MenuPage.Precipitation, "Blowing snow whiteness", 0f, 1f, 2);
            Number("snowDriftLikely", nameof(WeatherState.SnowDriftLikely), () => WeatherState.SnowDriftLikely, v => WeatherState.SnowDriftLikely = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Blowing snow ease", 0f, 4f, 2);
            Number("snowDriftFar", nameof(WeatherState.SnowDriftFar), () => WeatherState.SnowDriftFar, v => WeatherState.SnowDriftFar = v, 300f, 20f, 570f).Slider(MenuPage.Precipitation, "Blowing snow distance (m)", 20f, 570f, 0).In("m");
            Number("snowDriftWind", nameof(WeatherState.SnowDriftWind), () => WeatherState.SnowDriftWind, v => WeatherState.SnowDriftWind = v, 7f, 1f, 20f).Slider(MenuPage.Precipitation, "Blowing snow wind (m/s)", 1f, 20f, 1).In("m/s").ByPlanet(PlanetRule.Fall);
            Number("farRedden", nameof(WeatherState.FarRedden), () => WeatherState.FarRedden, v => WeatherState.FarRedden = v, 0.1877f, 0f, 1f);
            Number("planetSky", nameof(WeatherState.PlanetSky), () => WeatherState.PlanetSky, v => WeatherState.PlanetSky = v, 1f, 0f, 2f).Slider(MenuPage.Atmosphere, "Planet's sky colour", 0f, 2f, 2);
            Number("snowSparkle", nameof(WeatherState.SnowSparkle), () => WeatherState.SnowSparkle, v => WeatherState.SnowSparkle = v, 1f, 0f, 12f).Slider(MenuPage.Precipitation, "Sparkle brightness (x)", 0f, 12f, 2).In("x");
            Number("snowFlakeSize", nameof(WeatherState.SnowFlakeSize), () => WeatherState.SnowFlakeSize, v => WeatherState.SnowFlakeSize = v, 1f, 0.2f, 8f).Slider(MenuPage.Precipitation, "Flake size (x)", 0.2f, 8f, 2).In("x");
            Number("snowFlakeGrow", nameof(WeatherState.SnowFlakeGrow), () => WeatherState.SnowFlakeGrow, v => WeatherState.SnowFlakeGrow = v, 1f, 0.1f, 6f).Slider(MenuPage.Precipitation, "Far flake width (x)", 0.1f, 6f, 2);
            Number("snowFlakeFar", nameof(WeatherState.SnowFlakeFar), () => WeatherState.SnowFlakeFar, v => WeatherState.SnowFlakeFar = v, 85.637f, 35f, 600f).Slider(MenuPage.Precipitation, "Far flake range (m)", 35f, 600f, 0).In("m");
            Number("snowFlakeSpeed", nameof(WeatherState.SnowFlakeSpeed), () => WeatherState.SnowFlakeSpeed, v => WeatherState.SnowFlakeSpeed = v, 1f, 0.05f, 4f).Slider(MenuPage.Precipitation, "Flake speed (x)", 0.05f, 4f, 2).In("x");
            Number("snowFlakeBright", nameof(WeatherState.SnowFlakeBright), () => WeatherState.SnowFlakeBright, v => WeatherState.SnowFlakeBright = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Flake brightness (x)", 0f, 4f, 2).In("x");
            Number("snowFlakeShow", nameof(WeatherState.SnowFlakeShow), () => WeatherState.SnowFlakeShow, v => WeatherState.SnowFlakeShow = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Flake opacity (x)", 0f, 4f, 2).In("x");
            Number("snowFlakeLamp", nameof(WeatherState.SnowFlakeLamp), () => WeatherState.SnowFlakeLamp, v => WeatherState.SnowFlakeLamp = v, 4f, 0f, 4f).Slider(MenuPage.Precipitation, "Lamps on flakes", 0f, 4f, 2);
            Number("snowSharp", nameof(WeatherState.SnowSharp), () => WeatherState.SnowSharp, v => WeatherState.SnowSharp = v, 3f, 0.25f, 20f).Slider(MenuPage.Precipitation, "Snow shower edge", 0.25f, 20f, 2);
            Number("snowDetail", nameof(WeatherState.SnowDetail), () => WeatherState.SnowDetail, v => WeatherState.SnowDetail = v, 0.8f, 0f, 1f).Slider(MenuPage.Precipitation, "Snow cores", 0f, 1f, 2);
            Number("snowRipple", nameof(WeatherState.SnowRipple), () => WeatherState.SnowRipple, v => WeatherState.SnowRipple = v, 1f, 0f, 3f).Slider(MenuPage.Precipitation, "Snow gust sheets", 0f, 3f, 2);
            Number("snowFallSpeed", nameof(WeatherState.SnowFallSpeed), () => WeatherState.SnowFallSpeed, v => WeatherState.SnowFallSpeed = v, 1.5f, 0.3f, 8f).Slider(MenuPage.Precipitation, "Snow fall speed (m/s)", 0.3f, 8f, 1).ByPlanet(PlanetRule.Fall);
            Number("snowDensity", nameof(WeatherState.SnowDensity), () => WeatherState.SnowDensity, v => WeatherState.SnowDensity = v, 3f, 0.25f, 10f).Slider(MenuPage.Precipitation, "Snow thickness", 0.25f, 10f, 2);
            Number("iceOpacity", nameof(WeatherState.IceOpacity), () => WeatherState.IceOpacity, v => WeatherState.IceOpacity = v, 0.7962f, 0f, 1.5f).Slider(MenuPage.Player, "Ice cloudiness", 0f, 1.5f, 2);
            Number("iceDistortion", nameof(WeatherState.IceDistortion), () => WeatherState.IceDistortion, v => WeatherState.IceDistortion = v, 1f, 0f, 5f).Slider(MenuPage.Player, "Ice bending", 0f, 5f, 2);
            Number("iceCrystal", nameof(WeatherState.IceCrystal), () => WeatherState.IceCrystal, v => WeatherState.IceCrystal = v, 1f, 0.25f, 4f).Slider(MenuPage.Player, "Crystal size", 0.25f, 4f, 2);
            Number("icePatches", nameof(WeatherState.IcePatches), () => WeatherState.IcePatches, v => WeatherState.IcePatches = v, 1f, 0f, 2f).Slider(MenuPage.Player, "Rime", 0f, 2f, 2);
            Whole("iceKind", nameof(WeatherState.IceKind), () => WeatherState.IceKind, v => WeatherState.IceKind = v, 0, 3f).Choice(MenuPage.Player, "Ice kind", new[] { "By the conditions", "Ferns only", "Plates only", "Rime only" });
            Number("visorSnow", nameof(WeatherState.VisorSnow), () => WeatherState.VisorSnow, v => WeatherState.VisorSnow = v, 3f, 0f, 3f).Slider(MenuPage.Player, "Visor snow (x)", 0f, 3f, 2);
            Number("visorSnowDeep", nameof(WeatherState.VisorSnowDeep), () => WeatherState.VisorSnowDeep, v => WeatherState.VisorSnowDeep = v, 2.1964f, 0.3f, 3f).Slider(MenuPage.Player, "Visor snow thickness", 0.3f, 3f, 2);
            Number("visorSnowSize", nameof(WeatherState.VisorSnowSize), () => WeatherState.VisorSnowSize, v => WeatherState.VisorSnowSize = v, 0.5711f, 0.3f, 4f).Slider(MenuPage.Player, "Visor flake size", 0.3f, 4f, 2);
            Number("visorSnowSharp", nameof(WeatherState.VisorSnowSharp), () => WeatherState.VisorSnowSharp, v => WeatherState.VisorSnowSharp = v, 1f, 0f, 1f).Slider(MenuPage.Player, "Visor flake sharpness", 0f, 1f, 2);
            Number("visorSnowMelt", nameof(WeatherState.VisorSnowMelt), () => WeatherState.VisorSnowMelt, v => WeatherState.VisorSnowMelt = v, 600f, 2f, 600f).Slider(MenuPage.Player, "Visor flake melt (s)", 2f, 600f, 0).In("s");
            Number("visorIce", nameof(WeatherState.VisorIce), () => WeatherState.VisorIce, v => WeatherState.VisorIce = v, 1.2904f, 0f, 2f).Slider(MenuPage.Player, "Visor ice", 0f, 2f, 2);
            Number("visorIceSeconds", nameof(WeatherState.VisorIceSeconds), () => WeatherState.VisorIceSeconds, v => WeatherState.VisorIceSeconds = v, 60f, 2f, 600f).Slider(MenuPage.Player, "Ice build time (s)", 2f, 600f, 0).In("s");
            Number("rainSoften", nameof(WeatherState.RainSoften), () => WeatherState.RainSoften, v => WeatherState.RainSoften = v, 0.3018f, 0f, 2f).Slider(MenuPage.Precipitation, "Soften far rain", 0f, 2f, 2);
            Number("precipDetail", nameof(WeatherState.PrecipDetail), () => WeatherState.PrecipDetail, v => WeatherState.PrecipDetail = v, 0.6779f, 0f, 1f).Slider(MenuPage.Precipitation, "Rain cores", 0f, 1f, 2);
            Switch("precipSlantAuto", nameof(WeatherState.PrecipSlantAuto), () => WeatherState.PrecipSlantAuto, v => WeatherState.PrecipSlantAuto = v, true);
            Number("precipSlant", nameof(WeatherState.PrecipSlant), () => WeatherState.PrecipSlant, v => WeatherState.PrecipSlant = v, 0.4573f, 0f, 1f).Slider(MenuPage.Precipitation, "Rain and snow slant", 0f, 1f, 2).AutoBy(nameof(WeatherState.PrecipSlantAuto));
            Switch("starFade", nameof(WeatherState.StarFade), () => WeatherState.StarFade, v => WeatherState.StarFade = v, true).Toggle(MenuPage.Atmosphere, "Stars fade");
            Switch("rainGlassOnly", nameof(WeatherState.RainGlassOnly), () => WeatherState.RainGlassOnly, v => WeatherState.RainGlassOnly = v, true).Toggle(MenuPage.Surface, "Drops on glass only");
            Switch("vanillaIndoors", nameof(WeatherState.VanillaIndoors), () => WeatherState.VanillaIndoors, v => WeatherState.VanillaIndoors = v, true);

            // What lies on surfaces and on the ground.
            Number("rainWashes", nameof(WeatherState.RainWashes), () => WeatherState.RainWashes, v => WeatherState.RainWashes = v, 1f, 0f, 5f).Slider(MenuPage.Surface, "Rain washes off", 0f, 5f, 2);
            Number("groundDust", nameof(WeatherState.GroundDust), () => WeatherState.GroundDust, v => WeatherState.GroundDust = v, 1f, 0f, 4f).Slider(MenuPage.Surface, "Ground dust (x)", 0f, 4f, 2);

            // Dust in the air: the haze of a dust storm and the sheets streaming along the ground (WeatherState.Dust.cs, DustAir.cs). Rows of the DUST tab of PRECIPITATION, from the material table.
            Number("dustInAir", nameof(WeatherState.DustInAir), () => WeatherState.DustInAir, v => WeatherState.DustInAir = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Dust in the air (x)", 0f, 4f, 2).In("x");
            Number("dustHazeHigh", nameof(WeatherState.DustHazeHigh), () => WeatherState.DustHazeHigh, v => WeatherState.DustHazeHigh = v, 1f, 0.1f, 5f).Slider(MenuPage.Precipitation, "Dust height (x)", 0.1f, 5f, 2).In("x");
            Number("dustBright", nameof(WeatherState.DustBright), () => WeatherState.DustBright, v => WeatherState.DustBright = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Dust brightness (x)", 0f, 4f, 2).In("x");
            Number("dustSheets", nameof(WeatherState.DustSheets), () => WeatherState.DustSheets, v => WeatherState.DustSheets = v, 1f, 0f, 5f).Slider(MenuPage.Precipitation, "Blowing dust (x)", 0f, 5f, 2).In("x");
            Number("dustSheetDeep", nameof(WeatherState.DustSheetDeep), () => WeatherState.DustSheetDeep, v => WeatherState.DustSheetDeep = v, 6f, 0.5f, 40f).Slider(MenuPage.Precipitation, "Blowing dust depth (m)", 0.5f, 40f, 1);
            Number("dustSheetFar", nameof(WeatherState.DustSheetFar), () => WeatherState.DustSheetFar, v => WeatherState.DustSheetFar = v, 300f, 20f, 570f).Slider(MenuPage.Precipitation, "Blowing dust distance (m)", 20f, 570f, 0);

            // The test controls of what falls and lands near the camera, and how much of each there is for the same weather (WeatherState.Falls.cs).
            Switch("dropsAuto", nameof(WeatherState.DropsAuto), () => WeatherState.DropsAuto, v => WeatherState.DropsAuto = v, true);
            Number("dropsHand", nameof(WeatherState.DropsHand), () => WeatherState.DropsHand, v => WeatherState.DropsHand = v, 1f, 0f, 1f).Slider(MenuPage.Settings, "Rain round you (test)", 0f, 1f, 2).AutoBy(nameof(WeatherState.DropsAuto));
            Number("dropsAmount", nameof(WeatherState.DropsAmount), () => WeatherState.DropsAmount, v => WeatherState.DropsAmount = v, 1f, 0f, 10f);
            Number("dropsFarLong", nameof(WeatherState.DropsFarLong), () => WeatherState.DropsFarLong, v => WeatherState.DropsFarLong = v, 1f, 0f, 3f).Slider(MenuPage.Precipitation, "Far drop length (x)", 0f, 3f, 2).In("x");
            Number("edgeDrips", nameof(WeatherState.EdgeDrips), () => WeatherState.EdgeDrips, v => WeatherState.EdgeDrips = v, 1f, 0f, 4f).Slider(MenuPage.Precipitation, "Edge drips (x)", 0f, 4f, 2).In("x");
            Number("dripsInGusts", nameof(WeatherState.DripsInGusts), () => WeatherState.DripsInGusts, v => WeatherState.DripsInGusts = v, 1f, 0f, 2f).Slider(MenuPage.Precipitation, "Drips in gusts", 0f, 2f, 2);
            Number("splashes", nameof(WeatherState.Splashes), () => WeatherState.Splashes, v => WeatherState.Splashes = v, 1f, 0f, 3f).Slider(MenuPage.Precipitation, "Splashes (x)", 0f, 3f, 2).In("x");
            Number("splashSize", nameof(WeatherState.SplashSize), () => WeatherState.SplashSize, v => WeatherState.SplashSize = v, 1f, 0.3f, 3f).Slider(MenuPage.Precipitation, "Splash size (x)", 0.3f, 3f, 2).In("x");
            Number("splashBright", nameof(WeatherState.SplashBright), () => WeatherState.SplashBright, v => WeatherState.SplashBright = v, 1f, 0.2f, 4f).Slider(MenuPage.Precipitation, "Splash brightness (x)", 0.2f, 4f, 2).In("x");
            Number("splashOpacity", nameof(WeatherState.SplashOpacity), () => WeatherState.SplashOpacity, v => WeatherState.SplashOpacity = v, 1f, 0f, 1f).Slider(MenuPage.Precipitation, "Splash opacity", 0f, 1f, 2);
            Number("splashFacing", nameof(WeatherState.SplashFacing), () => WeatherState.SplashFacing, v => WeatherState.SplashFacing = v, 1f, 0f, 3f).Slider(MenuPage.Precipitation, "Splash angle fade", 0f, 3f, 2);
            Number("splashOpacityVary", nameof(WeatherState.SplashOpacityVary), () => WeatherState.SplashOpacityVary, v => WeatherState.SplashOpacityVary = v, 0f, 0f, 1f).Slider(MenuPage.Precipitation, "Splash opacity variation", 0f, 1f, 2);
            Number("splashSizeVary", nameof(WeatherState.SplashSizeVary), () => WeatherState.SplashSizeVary, v => WeatherState.SplashSizeVary = v, 1f, 0f, 2f).Slider(MenuPage.Precipitation, "Splash size variation", 0f, 2f, 2);
            Number("splashGusts", nameof(WeatherState.SplashGusts), () => WeatherState.SplashGusts, v => WeatherState.SplashGusts = v, 1f, 0f, 2f).Slider(MenuPage.Precipitation, "Splash gust waves", 0f, 2f, 2);
            Number("splashHazeHeight", nameof(WeatherState.SplashHazeHeight), () => WeatherState.SplashHazeHeight, v => WeatherState.SplashHazeHeight = v, 1f, 0.3f, 4f).Slider(MenuPage.Precipitation, "Splash haze height (x)", 0.3f, 4f, 2).In("x");
            Number("splashHaze", nameof(WeatherState.SplashHaze), () => WeatherState.SplashHaze, v => WeatherState.SplashHaze = v, 1f, 0f, 8f).Slider(MenuPage.Precipitation, "Splash haze opacity (x)", 0f, 8f, 2).In("x");
            Number("splashHazeBright", nameof(WeatherState.SplashHazeBright), () => WeatherState.SplashHazeBright, v => WeatherState.SplashHazeBright = v, 1f, 0.3f, 2f).Slider(MenuPage.Precipitation, "Splash haze brightness (x)", 0.3f, 2f, 2).In("x");
            Number("splashHazeRain", nameof(WeatherState.SplashHazeRain), () => WeatherState.SplashHazeRain, v => WeatherState.SplashHazeRain = v, 1f, 0.25f, 3f).Slider(MenuPage.Precipitation, "Splash haze needs rain (x)", 0.25f, 3f, 2).In("x");
            Number("splashHazeGusts", nameof(WeatherState.SplashHazeGusts), () => WeatherState.SplashHazeGusts, v => WeatherState.SplashHazeGusts = v, 1f, 0f, 3f).Slider(MenuPage.Precipitation, "Splash haze in gusts (x)", 0f, 3f, 2).In("x");
            Number("rainFill", nameof(WeatherState.RainFill), () => WeatherState.RainFill, v => WeatherState.RainFill = v, 1.3f, 0f, 5f).Slider(MenuPage.Precipitation, "Far rain veil (x)", 0f, 5f, 2).In("x");
            Switch("flakesAuto", nameof(WeatherState.FlakesAuto), () => WeatherState.FlakesAuto, v => WeatherState.FlakesAuto = v, true);
            Number("flakesHand", nameof(WeatherState.FlakesHand), () => WeatherState.FlakesHand, v => WeatherState.FlakesHand = v, 1f, 0f, 1f).Slider(MenuPage.Precipitation, "Snowfall intensity", 0f, 1f, 2).AutoBy(nameof(WeatherState.FlakesAuto));
            Number("flakesAmount", nameof(WeatherState.FlakesAmount), () => WeatherState.FlakesAmount, v => WeatherState.FlakesAmount = v, 1f, 0f, 10f);
            Switch("glassAuto", nameof(WeatherState.GlassAuto), () => WeatherState.GlassAuto, v => WeatherState.GlassAuto = v, true);
            Number("glassHand", nameof(WeatherState.GlassHand), () => WeatherState.GlassHand, v => WeatherState.GlassHand = v, 1f, 0f, 1f).Slider(MenuPage.Settings, "Rain on glass (test)", 0f, 1f, 2).AutoBy(nameof(WeatherState.GlassAuto));
            Number("glassAmount", nameof(WeatherState.GlassAmount), () => WeatherState.GlassAmount, v => WeatherState.GlassAmount = v, 1f, 0f, 10f).Slider(MenuPage.Surface, "Drops on glass (x)", 0f, 10f, 2).In("x");
            Number("glassBursts", nameof(WeatherState.GlassBursts), () => WeatherState.GlassBursts, v => WeatherState.GlassBursts = v, 1f, 0f, 2f).Slider(MenuPage.Surface, "Gust bursts on glass (x)", 0f, 2f, 2).In("x");
            Switch("glassShadow", nameof(WeatherState.GlassShadow), () => WeatherState.GlassShadow, v => WeatherState.GlassShadow = v, true);
            Switch("visorAuto", nameof(WeatherState.VisorAuto), () => WeatherState.VisorAuto, v => WeatherState.VisorAuto = v, true);
            Number("visorHand", nameof(WeatherState.VisorHand), () => WeatherState.VisorHand, v => WeatherState.VisorHand = v, 1f, 0f, 1f).Slider(MenuPage.Player, "Visor weather (test)", 0f, 1f, 2).AutoBy(nameof(WeatherState.VisorAuto));
            Switch("shelterView", nameof(WeatherState.ShelterView), () => WeatherState.ShelterView, v => WeatherState.ShelterView = v, false).Toggle(MenuPage.Settings, "Shelter colours (test)");

            // The rows of the PERFORMANCE page that have steps (PerfPage.cs, the one list of them), the slider over them all, and what the owner had set before he moved it.
            foreach (PerfPage.Control one in PerfPage.Every)
            {
                PerfPage.Control row = one;
                Whole(row.Key, row.Field, row.Get, row.Set, 0, row.Last).Steps(MenuPage.Performance, row.Label, row.Names, () => row.Shown);
            }
            Whole("perfQuality", nameof(WeatherState.PerfQuality), () => WeatherState.PerfQuality, v => WeatherState.PerfQuality = v, 0, PerfPage.LastLevel).Steps(MenuPage.Performance, PerfPage.QualityLabel, PerfPage.Levels, () => PerfPage.Any);
            Whole("perfGameTextures", nameof(WeatherState.GameTextureMemory), () => WeatherState.GameTextureMemory, v => WeatherState.GameTextureMemory = v, 0, GameTextures.Last).Steps(MenuPage.Performance, GameTextures.Label, GameTextures.Names, () => true);
            Words("perfOwn", nameof(WeatherState.PerfOwn), () => WeatherState.PerfOwn, v => WeatherState.PerfOwn = v, "");

            // Where the menu was left. These are kept in the file and left out of presets and undo.
            // The page is held to the list of pages, so the last page is remembered like the rest. It used to be held to 0..5 and came back as ATMOSPHERE.
            Whole("menuGroup", null, () => WsMenu.SavedGroup, v => WsMenu.SavedGroup = v, 0, (float)MenuPage.Performance).OfTheMenu();
            Whole("menuSurfaceKind", null, () => WsMenu.SavedSurfaceKind, v => WsMenu.SavedSurfaceKind = v, 0, 2f).OfTheMenu();
            Whole("menuPlayerKind", null, () => WsMenu.SavedPlayerKind, v => WsMenu.SavedPlayerKind = v, 0, 2f).OfTheMenu();
            Whole("menuPrecipKind", null, () => WsMenu.SavedKind, v => WsMenu.SavedKind = v, 0, 2f).OfTheMenu();
            Whole("menuCloudType", null, () => WsMenu.SavedCloudType, v => WsMenu.SavedCloudType = v, 1, CloudLooks.Looks - 1f).OfTheMenu();
            // (How far down each page was scrolled, every page's: the seventh, LIGHTING, was left out once, and opened at its top every time.)
            for (int page = 0; page <= (int)MenuPage.Performance; page++)
            {
                int at = page;
                Number("menuScroll" + at.ToString(CultureInfo.InvariantCulture), null, () => WsMenu.GetSavedScroll(at), v => WsMenu.SetSavedScroll(at, v), 0f, 0f, 100f).Unread(0f).OfTheMenu();
            }

            // (Three that are not about the menu were always written after it, and so they still are.)
            Switch("shelter", nameof(WeatherState.ShelterEnabled), () => WeatherState.ShelterEnabled, v => WeatherState.ShelterEnabled = v, true).Toggle(MenuPage.Surface, "Sealed rooms dry");
            Switch("terrain", nameof(WeatherState.TerrainEnabled), () => WeatherState.TerrainEnabled, v => WeatherState.TerrainEnabled = v, true).Toggle(MenuPage.Surface, "On terrain too");
            Switch("debug", nameof(WeatherState.DebugView), () => WeatherState.DebugView, v => WeatherState.DebugView = v, false);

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

            foreach (KeyValuePair<string, SettingDef> was in ByWas)
                if (ByKey.ContainsKey(was.Key) || Array.IndexOf(Retired, was.Key) >= 0 || was.Value.Kind != SettingKind.Number || was.Value.WasThen == null)
                    faults.Add(was.Key + ": the old name of " + was.Value.Key + " with another meaning, but it is still a name of the table, or retired, or not a number's");

            foreach (string[] fold in Folds)
                foreach (string key in fold)
                    if (!ByKey.TryGetValue(key, out SettingDef folded) || folded.Kind != SettingKind.Number)
                        faults.Add(key + ": folded, but not a number of the table");
            foreach (string key in AlwaysOn)
                if (!ByKey.TryGetValue(key, out SettingDef on) || on.Kind != SettingKind.Switch)
                    faults.Add(key + ": always on, but not a switch of the table");
            foreach (string key in Unlisted)
                if (!ByKey.TryGetValue(key, out SettingDef gone) || gone.Row != MenuRow.None)
                    faults.Add(key + ": its row was taken out, but the table " + (gone == null ? "does not have it" : "still has a row for it"));

            // (A setting with no field in the record of values as used: nothing that reads the record would ever see it.)
            faults.AddRange(Resolved.Unbound());
            faults.AddRange(PerfPage.Faults());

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
