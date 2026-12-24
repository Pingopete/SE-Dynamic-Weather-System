# Offline check of the menu's pages (WsMenu*.cs): every page is laid out outside the game by the plugin's own code, with the
# game's own controls and the game's own font, and what came of it is looked at. Run after building; the game is not needed,
# and nothing is drawn on the graphics card.
#
#   1. No two controls of a page lie over each other, no text runs on over its slider or out of the page, and no heading
#      stands over nothing.
#   2. Every table row appears in the appropriate cloud modes, and close and far rain controls are grouped in order.
#   3. With -RefDll: every page has the same controls as in that build (laid out with its switch "New weather system" on, if it
#      has one), in the same order, with the same texts and sizes, and at the same places, but for rows whose names this build
#      has retired (Settings.Retired), which may be gone, with what stood below them moved up. What is gone, what is new and
#      which rows have another help text are named.
#   4. The table's own check (Settings.TableFaults) has nothing to say. (A build of before 17 December marked settings that
#      only the old weather's cloud went by, OldOnly: in such a build none of those may have a row in the menu.)
#   5. The lines of "The weather now", for many places, times and lows: never more of them than there is room for, none wider than
#      the page. (Made-up lows on a made-up planet, through the code that says the real ones.)
#   6. A right click on "Fine strength" brings the small shapes of every type of cloud back as built, also after an older settings file (CloudLooks.FineAsBuilt), and one drawn up from 0 begins as built.
#
# -Picture <folder>: each page as a picture as well (drawn by the processor, with a font of Windows' own set to the width the
# game's has), to look at. Under the switch stands the longest there can be, or what is in the file given with -Says.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\menu-check.ps1 [-RefDll <the build to compare with>] [-Picture <folder> [-Says <file>]]
# The last line is MENU CHECK PASSED or MENU CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$RefDll = "",
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Picture = "",
    [string]$Says = ""
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies, and the check in a small program of its own (both as in tools\settings-check.ps1, which says why).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$driver = @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;

public static class WsMenuCheck
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static string _bin, _pictures;
    static int _faults;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        if (Found.TryGetValue(name, out a)) return a;
        Found[name] = null;
        string p = Path.Combine(_bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
        return a;
    }

    static void Say(string line) { Console.Out.WriteLine(line); }
    static void Fault(string line) { _faults++; if (_faults < 60) Say("  FAULT  " + line); }
    static string N(float v) { return v.ToString("0.0000", CultureInfo.InvariantCulture); }

    // One control of a page, as it was laid out: its box in the page's own measures, and what it says.
    class Item
    {
        public string Kind, Text, Font, Help;
        public bool Lit;
        public float[] Marks;      // (how far along it the thin marks of where its outcomes land stand, see SliderMarks; null for none)
        public float X0, Y0, X1, Y1, Scale, Along;       // (Along: how far along its line a slider's knob stands, 0 to 1)
        public float HelpW, HelpH, HelpScale;            // the size the game gives its hint's text (MyToolTips.Size), and the hint's letters' size
        public override string ToString() { return Kind + " '" + (Text ?? "").Replace("\n", " / ") + "' at " + N(X0) + " to " + N(X1) + ", " + N(Y0) + " to " + N(Y1); }
    }

    class Page { public string Name; public List<Item> Items = new List<Item>(); public float Tall; }

    // One build of the plugin.
    class Build
    {
        public string Name;
        public Type Menu, Sky, Settings, Def, Words, NowWords;
        readonly Assembly _plugin;
        public int Blank;

        public Build(string name, string path)
        {
            Name = name;
            _plugin = Assembly.Load(File.ReadAllBytes(path));
            Menu = T("WsMenu"); Sky = T("Sky"); Settings = T("Settings"); Def = T("SettingDef"); Words = T("WeatherWords"); NowWords = T("WeatherNow");
        }

        public Type T(string name) { return _plugin.GetType("WeatherSurfaces." + name); }
        // (The switch itself, as the owner throws it. The three others are on in a game that shows this plugin's weather.)
        public void Switch(bool on)
        {
            Type state = Sky.Assembly.GetType("WeatherSurfaces.WeatherState");
            FieldInfo theSwitch = state.GetField("NewWeather", All);     // (none since the old weather was taken out)
            if (theSwitch != null) theSwitch.SetValue(null, on);
            foreach (string name in new[] { "SkyModel", "HideStock", "SkyDrive" })
                state.GetField(name, All).SetValue(null, true);
        }

        // A menu that was never opened, with the page's own code run on it.
        public Page Lay(string name, string function, int group, string kindField, int kind, bool details = false)
        {
            object menu = FormatterServices.GetUninitializedObject(Menu);
            if (details) Menu.GetField("_statusDetails", All).SetValue(menu, true);
            foreach (string list in new[] { "_sliders", "_toggles", "_readouts", "_dropdowns" })
            {
                FieldInfo f = Menu.GetField(list, All);
                f.SetValue(menu, Activator.CreateInstance(f.FieldType));
            }
            FieldInfo target = Menu.GetField("_target", All);
            object controls = Activator.CreateInstance(target.FieldType, All, null, new object[] { null }, null);
            target.SetValue(menu, controls);
            Menu.GetField("_group", All).SetValue(null, function == "MainTabs" ? 7 : group);
            FieldInfo cloudType = Menu.GetField("_cloudType", All);      // (none in a build from before the types of edge noise)
            if (cloudType != null)
            {
                bool own = kindField == "_cloudType" && kind >= 100;
                cloudType.SetValue(null, kindField == "_cloudType" ? kind % 100 : 1);
                if (own) ((int[][])T("CloudLooks").GetField("Kinds", All).GetValue(null))[kind % 100][2] = 1;
            }
            else if (kindField == "_cloudType") kindField = null;
            if (kindField != null && kindField != "_cloudType") Menu.GetField(kindField, All).SetValue(null, kind);
            var at = new object[] { 0.022f };
            Menu.GetMethod(function, All).Invoke(menu, at);
            MethodInfo end = Menu.GetMethod("EndHeadings", All);
            if (end != null) end.Invoke(menu, at);
            // (Each slider and switch takes its value, as when the page is opened. A few ask the game for theirs, which is not there: they stay blank.)
            foreach (string list in new[] { "_sliders", "_toggles" })
                foreach (object one in (IEnumerable)Menu.GetField(list, All).GetValue(menu))
                    try { one.GetType().GetMethod("Sync", All).Invoke(one, null); } catch (TargetInvocationException) { Blank++; }
            // (And the figures beside the rows of the PERFORMANCE page, and its lines about the drawing.)
            if (function == "PerformancePage")
                foreach (object one in (IEnumerable)Menu.GetField("_readouts", All).GetValue(menu))
                    try { one.GetType().GetMethod("Refresh", All).Invoke(one, null); } catch (TargetInvocationException) { Blank++; }
            if (function == "CloudsPage" && cloudType != null) FineRow(name, menu, (int)cloudType.GetValue(null));
            var page = new Page { Name = name, Tall = (float)at[0] };
            foreach (object control in (IEnumerable)controls) page.Items.Add(Read(control));
            return page;
        }

        // The one row of the page whose right click does more than put the slider back: the second number of the small shapes, which no row shows.
        public int FineRows;
        void FineRow(string name, object menu, int look)
        {
            Type looks = T("CloudLooks");
            if (looks.GetMethod("FineAsBuilt", All) == null) return;        // (a build from before 24 December)
            Func<string, int> place = of => (int)looks.GetField(of, All).GetValue(null);
            float[] set = ((float[][])looks.GetField("Set", All).GetValue(null))[look], was = (float[])set.Clone();
            foreach (object one in (IEnumerable)Menu.GetField("_sliders", All).GetValue(menu))
            {
                var reset = one.GetType().GetField("Reset", All).GetValue(one) as Action;
                if (reset == null) continue;
                var slide = (Action<float>)one.GetType().GetField("_set", All).GetValue(one);
                int strength = place("FineStrength"), bite = place("FineBite");
                set[strength] = 1f; set[bite] = 0.46f;
                slide(0.8f);
                bool keeps = set[strength] == 0.8f && set[bite] == 0.46f;
                reset();
                bool back = set[strength] == 1f && set[bite] == 1f;
                set[strength] = 0f; set[bite] = 0.46f;
                slide(0.7f);
                if (!keeps || !back || set[strength] != 0.7f || set[bite] != 1f) Fault(name + ": the slider of the small shapes does not bring them back as built");
                FineRows++;
            }
            Array.Copy(was, set, was.Length);
        }

        static object Get(object of, string name)
        {
            for (Type t = of.GetType(); t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(name, All | BindingFlags.DeclaredOnly);
                if (p != null && p.GetGetMethod(true) != null) return p.GetValue(of, null);
                FieldInfo f = t.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(of);
            }
            return null;
        }

        static Item Read(object control)
        {
            object position = Get(control, "Position"), size = Get(control, "Size");
            float x = F(position, "X"), y = F(position, "Y"), w = F(size, "X"), h = F(size, "Y");
            string align = Convert.ToString(Get(control, "OriginAlign"));
            // (A label sizes itself by the game's language, which is not there: so it is measured here, in English. And of a slider only so
            // much counts as is drawn: a line, and a thumb half as high as the control, see WsSlider.)
            if (control.GetType().Name.Contains("Label")) { float[] own = Measure(Get(control, "Text") as string ?? "", (float)Get(control, "TextScale")); w = own[0]; h = string.IsNullOrEmpty(Get(control, "Text") as string) ? 0f : own[1]; }
            if (control.GetType().Name.Contains("Slider")) h *= 0.5f;
            float left = align.Contains("HORISONTAL_LEFT") ? x : align.Contains("HORISONTAL_RIGHT") ? x - w : x - w * 0.5f;
            float top = align.Contains("VERTICAL_TOP") ? y : align.Contains("VERTICAL_BOTTOM") ? y - h : y - h * 0.5f;
            string type = control.GetType().Name;
            string kind = type.Contains("Label") ? "label" : type.Contains("Slider") ? "slider" : type.Contains("Button") ? "button" : type.Contains("Combo") ? "list" : (type.Contains("Parent") || type == "WsRule") ? "panel" : type;
            var item = new Item { Kind = kind, X0 = left, X1 = left + w, Y0 = top, Y1 = top + h };
            if (kind == "label") { item.Text = Get(control, "Text") as string; item.Font = Get(control, "Font") as string; item.Scale = (float)Get(control, "TextScale"); }
            if (kind == "button")
            {
                item.Text = Get(control, "Caption") as string;
                item.Scale = (float)Get(control, "CaptionScale");
                item.Lit = (bool)Get(control, "Lit");
            }
            if (kind == "slider")
            {
                float least = (float)Get(control, "MinValue"), most = (float)Get(control, "MaxValue");
                item.Along = Math.Max(0f, Math.Min(1f, ((float)Get(control, "Value") - least) / Math.Max(most - least, 1e-6f)));
                FieldInfo marks = control.GetType().GetField("Marks", All);
                object table = marks != null ? marks.GetValue(control) : null;
                var at = new object[] { (float)Get(control, "Value"), 0f, 0f, 0f, 0f };
                if (table != null && (bool)table.GetType().GetMethod("At", All).Invoke(table, at))
                    item.Marks = at.Skip(1).Select(m => Math.Max(0f, Math.Min(1f, ((float)m - least) / Math.Max(most - least, 1e-6f)))).ToArray();
            }
            object tips = Get(control, "m_toolTip");
            if (tips != null)
            {
                var all = new StringBuilder();
                var lines = Get(tips, "ToolTips") as IEnumerable;
                if (lines != null) foreach (object tip in lines) { all.Append(Convert.ToString(Get(tip, "Text"))).Append('|'); item.HelpScale = (float)Get(tip, "Scale"); }
                item.Help = all.ToString();
                object size2 = Get(tips, "Size");
                item.HelpW = F(size2, "X"); item.HelpH = F(size2, "Y");
            }
            return item;
        }

        static float F(object of, string name) { return (float)of.GetType().GetField(name).GetValue(of); }
    }

    static readonly string[,] Pages =
    {
        { "SURFACE rain", "SurfacePage", "0", "_surfaceKind", "0" }, { "SURFACE snow", "SurfacePage", "0", "_surfaceKind", "1" }, { "SURFACE dust", "SurfacePage", "0", "_surfaceKind", "2" },
        { "GLOBAL", "WeatherPage", "1", null, "0" }, { "SETTINGS", "SettingsPage", "2", null, "0" }, { "CLOUDS", "CloudsPage", "3", null, "0" },
        { "PRECIPITATION rain", "PrecipPage", "4", "_kind", "0" }, { "PRECIPITATION snow", "PrecipPage", "4", "_kind", "1" }, { "PRECIPITATION dust", "PrecipPage", "4", "_kind", "2" },
        { "ATMOSPHERE", "AtmospherePage", "5", null, "0" }, { "LIGHTING", "LightingPage", "6", null, "0" },
        { "PLAYER rain", "PlayerPage", "7", "_playerKind", "0" }, { "PLAYER snow", "PlayerPage", "7", "_playerKind", "1" }, { "PLAYER dust", "PlayerPage", "7", "_playerKind", "2" },
        { "PERFORMANCE", "PerformancePage", "8", null, "0" },
        { "TABS", "MainTabs", "-2", null, "0" },
        // (The rows of each cloud type, by its number in CloudLooks: CLOUDS above is that of the small puffy cloud. 100 more: with an underside of its own.)
        { "CLOUDS stratus", "CloudsPage", "3", "_cloudType", "0" }, { "CLOUDS tower", "CloudsPage", "3", "_cloudType", "102" }, { "CLOUDS cirrus", "CloudsPage", "3", "_cloudType", "3" },
        { "CLOUDS dissolving", "CloudsPage", "3", "_cloudType", "104" }, { "CLOUDS tower top", "CloudsPage", "3", "_cloudType", "5" }, { "CLOUDS anvil", "CloudsPage", "3", "_cloudType", "6" },
    };

    static List<Page> AllOf(Build build, bool on, bool nearAndFar = true)
    {
        build.Switch(on);
        FieldInfo mode = build.T("WeatherState").GetField("CloudDrawNew", All);
        if (mode != null) mode.SetValue(null, nearAndFar);
        FieldInfo weather = build.T("WeatherState").GetField("ModelNew", All);        // (a reference of the evening of 22 December, when the weather there is now was on trial: with it on)
        if (weather != null) weather.SetValue(null, true);
        var pages = new List<Page>();
        for (int n = 0; n < Pages.GetLength(0); n++)
        {
            // Older reference DLLs predate Player, Performance and the separate tab layout.
            if (build.T("WsMenu").GetMethod(Pages[n, 1], All) == null && (Pages[n, 2] == "7" || Pages[n, 2] == "8" || Pages[n, 2] == "-2"))
                pages.Add(new Page { Name = Pages[n, 0] });
            else
                pages.Add(build.Lay(Pages[n, 0], Pages[n, 1], int.Parse(Pages[n, 2]), Pages[n, 3], int.Parse(Pages[n, 4])));
        }
        return pages;
    }

    // Stands in for what the game asks the machine under it (VRage's platform), and answers nothing to everything: the game's
    // controls ask it one or two things as their classes start, of which none matters to where they stand.
    class Nobody : System.Runtime.Remoting.Proxies.RealProxy
    {
        public Nobody(Type face) : base(face) { }
        public override System.Runtime.Remoting.Messaging.IMessage Invoke(System.Runtime.Remoting.Messaging.IMessage message)
        {
            var call = (System.Runtime.Remoting.Messaging.IMethodCallMessage)message;
            Type gives = ((MethodInfo)call.MethodBase).ReturnType;
            object answer = gives == typeof(void) ? null : gives.IsInterface ? new Nobody(gives).GetTransparentProxy() : gives.IsValueType ? Activator.CreateInstance(gives) : null;
            return new System.Runtime.Remoting.Messaging.ReturnMessage(answer, null, 0, call.LogicalCallContext, call);
        }
    }

    // The game's font, given the names the menu asks for it by, and a screen to measure on.
    static void Fonts()
    {
        PropertyInfo platform = Assembly.LoadFrom(Path.Combine(_bin, "VRage.dll")).GetType("VRage.MyVRage", true).GetProperty("Platform", All);
        platform.GetSetMethod(true).Invoke(null, new[] { new Nobody(platform.PropertyType).GetTransparentProxy() });
        FieldInfo render = Assembly.LoadFrom(Path.Combine(_bin, "VRage.Render.dll")).GetType("VRageRender.MyRenderProxy", true).GetField("m_render", All);
        render.SetValue(null, new Nobody(render.FieldType).GetTransparentProxy());
        Assembly graphics = Assembly.LoadFrom(Path.Combine(_bin, "Sandbox.Graphics.dll"));
        // (A log that was never opened, which takes what it is told and writes nothing; and this thread is the one that may touch the menu.)
        Type log = null;
        foreach (string dll in new[] { "VRage.Library.dll", "VRage.dll" })
            log = log ?? Assembly.LoadFrom(Path.Combine(_bin, dll)).GetType("VRage.Utils.MyLog");
        object quiet = FormatterServices.GetUninitializedObject(log);
        FieldInfo kept = log.GetField("Default", All);
        if (kept != null) kept.SetValue(null, quiet); else log.GetProperty("Default", All).GetSetMethod(true).Invoke(null, new[] { quiet });
        Type screens = graphics.GetType("Sandbox.Graphics.GUI.MyScreenManager", true);
        FieldInfo thread = screens.GetField("UpdateThread", All);
        if (thread != null) thread.SetValue(null, Thread.CurrentThread); else screens.GetProperty("UpdateThread", All).GetSetMethod(true).Invoke(null, new object[] { Thread.CurrentThread });
        Type manager = graphics.GetType("Sandbox.Graphics.MyGuiManager", true);
        FieldInfo rectangle = manager.GetField("m_safeGuiRectangle", All);
        rectangle.SetValue(null, Activator.CreateInstance(rectangle.FieldType, 240, 0, 1440, 1080));
        manager.GetField("m_safeScreenScale", All).SetValue(null, 1f);
        Type definition = null, hash = null, font = null;
        foreach (string dll in new[] { "VRage.Game.dll", "VRage.Library.dll", "VRage.dll", "VRage.Render.dll", "Sandbox.Game.dll" })
        {
            Assembly a = Assembly.LoadFrom(Path.Combine(_bin, dll));
            definition = definition ?? a.GetType("VRage.Game.Definitions.MyFontDefinition");
            hash = hash ?? a.GetType("VRage.Utils.MyStringHash");
            font = font ?? a.GetType("VRageRender.MyFont");
        }
        if (definition == null || hash == null || font == null) throw new Exception("the game's font classes are not where they were");
        var fonts = (IDictionary)definition.GetField("m_fontsById", All).GetValue(null);
        // (Read by its own code, but not through its constructor, which tells the log of the game's renderer of it, and there is none here.)
        object one = Activator.CreateInstance(font, "", 1, true);
        font.GetField("Spacing", All).SetValue(one, 1);
        var xml = new System.Xml.XmlDocument();
        xml.Load(Path.Combine(Path.GetDirectoryName(_bin), "Content\\Fonts\\white\\FontDataPA.xml"));
        font.GetMethod("LoadFontXML", All, null, new[] { typeof(System.Xml.XmlNodeList) }, null).Invoke(one, new object[] { xml.ChildNodes });
        var glyph = new object[] { 'a', null };
        if ((bool)font.GetMethod("TryGetGlyphInfo", All).Invoke(one, glyph))
        {
            Func<string, int> of = field => Convert.ToInt32(glyph[1].GetType().GetField(field, All).GetValue(glyph[1]));
            font.GetField("AverageLineHeight", All).SetValue(one, of("pxHeightOffset") + of("pxHeight"));
            font.GetField("AverageFontLineOffset", All).SetValue(one, of("pxHeight") - of("pxHeightOffset"));
        }
        MethodInfo name = hash.GetMethod("GetOrCompute", new[] { typeof(string) });
        foreach (string called in new[] { "White", "Blue", "Red", "Green" }) fonts[name.Invoke(null, new object[] { called })] = one;
        _measure = manager.GetMethod("MeasureString", new[] { typeof(string), typeof(string), typeof(float) });
        Language(1f);
    }

    // How much larger than in English the game's language has its letters (MyLanguage.LanguageTextScale: 0 here, where no
    // language was ever loaded). A hint's letters are that much larger.
    static void Language(float scale)
    {
        Type language = Assembly.LoadFrom(Path.Combine(_bin, "VRage.Game.dll")).GetType("VRage.Game.Localization.MyLanguage", true);
        object one = language.GetProperty("Instance", All).GetValue(null, null);
        one.GetType().GetProperty("LanguageTextScale", All).GetSetMethod(true).Invoke(one, new object[] { scale });
    }

    static MethodInfo _measure;
    static float[] Measure(string text, float scale)
    {
        object size = _measure.Invoke(null, new object[] { "White", text, scale });
        return new[] { (float)size.GetType().GetField("X").GetValue(size), (float)size.GetType().GetField("Y").GetValue(size) };
    }

    const float Edge = 0.2385f;      // the page's own edge on each side: what is further out is under the scrolling bar or outside

    // Whether two controls lie over each other, by more than a line's thickness.
    static bool Over(Item a, Item b)
    {
        const float play = 0.0015f;
        return a.X0 + play < b.X1 && b.X0 + play < a.X1 && a.Y0 + play < b.Y1 && b.Y0 + play < a.Y1;
    }

    // (The list under a slider touches the half of its height that it is given here, by two thousandths: nobody sees it. A button
    // on a bar, beside the bar's own name, is meant. And one name on the SETTINGS page has always run on a little over its slider.)
    static bool Meant(Item a, Item b)
    {
        return b.Kind == "list" && a.Kind == "slider" && a.Y1 - b.Y0 < 0.003f || a.Text == "Shared with neighbouring pixels (pixels)" && b.Kind == "slider" && a.X1 - b.X0 < 0.03f;
    }

    static HashSet<string> Overlaps(Page page, List<string> told)
    {
        var all = new HashSet<string>();
        List<Item> solid = page.Items.Where(i => i.Kind != "panel" && !(i.Kind == "label" && string.IsNullOrEmpty(i.Text))).ToList();
        for (int a = 0; a < solid.Count; a++)
            for (int b = a + 1; b < solid.Count; b++)
                if (Over(solid[a], solid[b]) && !Meant(solid[a], solid[b]) && all.Add(Plain(solid[a]) + " and " + Plain(solid[b])) && told != null)
                    told.Add(solid[a] + " and " + solid[b]);
        // (A bar has its own name on it and nothing else, but for a button at its right end.)
        foreach (Item bar in page.Items.Where(i => i.Kind == "panel"))
            foreach (Item on in solid.Where(i => Over(bar, i)).Where(i => !(i.Kind == "label" && Math.Abs((i.Y0 + i.Y1) - (bar.Y0 + bar.Y1)) < 0.002f) && !(i.Kind == "button" && i.X0 > 0.1f && i.Y0 > bar.Y0 - 0.001f && i.Y1 < bar.Y1 + 0.001f)))
                if (all.Add("bar and " + Plain(on)) && told != null)
                    told.Add("a bar " + bar + " and " + on);
        return all;
    }

    static string Plain(Item i) { return i.Kind + " '" + i.Text + "'"; }

    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        string plugin = args[0], reference = args[1] == "-" ? null : args[1];
        _bin = args[2];
        _pictures = args[3] == "-" ? null : args[3];
        _says = args[4] == "-" ? null : File.ReadAllText(args[4]).Replace("\r\n", "\n").TrimEnd();
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Exception died = null;
        var thread = new Thread(delegate () { try { Check(plugin, reference); } catch (Exception ex) { died = ex; } }, 64 * 1024 * 1024);
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (died != null)
        {
            while (died is TargetInvocationException && died.InnerException != null) died = died.InnerException;
            Fault("the check stopped: " + died);
        }
        Say(_faults == 0 ? "MENU CHECK PASSED" : "MENU CHECK FAILED (" + _faults + " faults)");
        Console.Out.Flush();
        return _faults == 0 ? 0 : 1;
    }

    static void Check(string plugin, string reference)
    {
        Fonts();
        var now = new Build("this build", plugin);
        // The PERFORMANCE page's own rows (PerfPage.cs): every one shown here, whether its control is there in this build or not, and with the longest figure there
        // can be beside it. (As the build has them they are laid out by themselves further down.) The figures of the player's own last test are not read.
        Type perf = now.T("PerfPage");
        var perfRows = ((IEnumerable)perf.GetField("All", All).GetValue(null)).Cast<object>().ToList();
        FieldInfo isOn = perfRows[0].GetType().GetField("On", All);
        var built = perfRows.Select(c => (bool)isOn.GetValue(c)).ToList();
        foreach (object c in perfRows) isOn.SetValue(c, true);
        FieldInfo figures = perf.GetField("_figures", All);
        object made = Activator.CreateInstance(figures.FieldType);
        foreach (object c in perfRows)
        {
            object figure = Activator.CreateInstance(perf.GetNestedType("Figure", BindingFlags.NonPublic), true);
            figure.GetType().GetField("Saved").SetValue(figure, 12.34);
            figure.GetType().GetField("Says").SetValue(figure, made.GetType().GetProperty("Count").GetValue(made, null).Equals(0) ? "None" : "Saves");
            figure.GetType().GetField("When").SetValue(figure, "22 Dec 2026, 01:30");
            ((IDictionary)made).Add(c.GetType().GetField("Key", All).GetValue(c), figure);
        }
        figures.SetValue(null, made);
        var defs = ((IEnumerable)now.Settings.GetField("Table", All).GetValue(null)).Cast<object>().ToList();
        Func<object, string, object> get = (of, name) => of.GetType().GetField(name, All).GetValue(of);

        // ---- 4. the table's own check (Settings.TableFaults, while every setting still has its built-in value: it asks for that) has
        // nothing to say; and with a row marked as the old weather's alone that still has a row in the menu, it says so.
        {
            MethodInfo faults = now.Settings.GetMethod("TableFaults", All);
            Func<List<string>> told = () => ((IEnumerable)faults.Invoke(null, null)).Cast<object>().Select(o => o.ToString()).ToList();
            List<string> clean = told();
            if (clean.Count != 0)
                Fault("the table's check: " + string.Join("; ", clean.ToArray()));
            FieldInfo mark = now.Def.GetField("ForOld", All);
            object any = defs.FirstOrDefault(d => Convert.ToString(get(d, "Row")) != "None" && (mark == null || !(bool)mark.GetValue(d)));
            if (mark == null)
                Say("the table's check has nothing to say, and nothing in the table is marked as the old weather's any more");
            else
            {
                mark.SetValue(any, true);
                List<string> one = told();
                mark.SetValue(any, false);
                if (one.Count != 1 || !one[0].Contains("has a row in the menu"))
                    Fault("the table's check, with " + get(any, "Key") + " marked as the old weather's alone: " + string.Join("; ", one.ToArray()));
                else
                    Say("the table's check has nothing to say" + (clean.Count == 0 ? "" : " (but see above)") + "; with " + get(any, "Key") + " marked as the old weather's alone it says: " + one[0]);
            }
        }

        // (There is one weather. A reference from before the old weather was taken out is laid out with its switch on, as the owner had it.)
        List<Page> classic = AllOf(now, true, false);
        List<Page> on = AllOf(now, true);
        if (now.T("CloudLooks").GetMethod("FineAsBuilt", All) != null)
        {
            if (now.FineRows < 5) Fault("the slider of the small shapes was tried on " + now.FineRows + " pages only");
            else Say("a right click on the slider of the small shapes brings them back as built, on each of " + now.FineRows + " pages of clouds laid out");
        }
        // Exercise both sizes and the actual line wrapper, without calling game-only readouts.
        {
            Page fullStatus = now.Lay("SETTINGS", "SettingsPage", 2, null, 0, true);
            if (fullStatus.Tall < on.First(p => p.Name == "SETTINGS").Tall + 0.5f)
                Fault("Full diagnostics did not expand the status area");
            MethodInfo append = now.Menu.GetMethod("AppendCompactStatus", All);
            MethodInfo wrap = now.Menu.GetNestedType("ReadoutBinding", BindingFlags.NonPublic).GetMethod("Wrap", All);
            object columns = now.Menu.GetField("WideStatus", All).GetValue(null);
            for (int mask = 0; mask < 16; mask++)
            {
                bool air = (mask & 1) != 0, here = (mask & 2) != 0, split = (mask & 4) != 0, recording = (mask & 8) != 0;
                var statusText = new StringBuilder();
                append.Invoke(null, new object[] { statusText, air, here, -125.5f, 123.5f, 1f, split, recording });
                string shown = (string)wrap.Invoke(null, new object[] { statusText.ToString(), columns });
                if (shown.Split('\n').Length != 2 || shown.Contains("precipitation 100%") != (air && here)
                    || !shown.Contains(split ? "Near and far clouds" : "Classic clouds")
                    || shown.Contains("The test runs") != recording)
                    Fault("Unexpected compact status for case " + mask + " " + shown);
            }
        }
        // The PERFORMANCE page: each row at each of its steps has room for what it says; the slider over them all says where it stands; and in this build only
        // the rows whose control is there are shown, with no heading over nothing (looked at in part 1).
        var asBuilt = new List<Page>();
        {
            Func<string, int, Page> lay = (name, unused) => { now.Switch(true); return now.Lay(name, "PerformancePage", 8, null, 0); };
            FieldInfo quality = now.T("WeatherState").GetField("PerfQuality", All);
            Func<object, string, object> of = (c, name) => c.GetType().GetField(name, All).GetValue(c);
            int most = perfRows.Max(c => ((string[])of(c, "Names")).Length);
            for (int step = 1; step < most; step++)
            {
                foreach (object c in perfRows) ((Action<int>)of(c, "Set"))(Math.Min(step, ((string[])of(c, "Names")).Length - 1));
                Page page = lay("PERFORMANCE at step " + step, 0);
                foreach (object c in perfRows)
                {
                    int row = page.Items.FindIndex(i => i.Kind == "label" && i.Text == (string)of(c, "Label"));
                    string says = ((string[])of(c, "Names"))[Math.Min(step, ((string[])of(c, "Names")).Length - 1)];
                    if (row < 0 || page.Items[row + 1].Text != says) Fault("PERFORMANCE: the row '" + of(c, "Label") + "' says '" + (row < 0 ? "nothing" : page.Items[row + 1].Text) + "' at its step " + step + ", not '" + says + "'");
                }
                if (!page.Items.Any(i => i.Text == "own mix")) Fault("PERFORMANCE: rows set by hand do not show as an own mix");
                if (page.Items.Count(i => i.Text == "saves 12.3 ms") != perfRows.Count - 1 || page.Items.Count(i => i.Text == "no clear gain") != 1) Fault("PERFORMANCE: the figures beside the rows are not there");
                asBuilt.Add(page);
            }
            MethodInfo set = perf.GetMethod("SetLevel", All);
            string[] names = (string[])perf.GetField("LevelNames", All).GetValue(null);
            for (int level = names.Length - 1; level >= 0; level--)
            {
                if (level == 0) perf.GetMethod("AllFull", All).Invoke(null, null); else set.Invoke(null, new object[] { level });
                Page page = lay("PERFORMANCE at " + names[level], 0);
                int row = page.Items.FindIndex(i => i.Text == "Quality against speed");
                if (page.Items.Skip(row).Take(3).All(i => i.Text != names[level])) Fault("PERFORMANCE: the slider over the rows does not say " + names[level]);
                asBuilt.Add(page);
            }
            foreach (object c in perfRows) isOn.SetValue(c, false);
            asBuilt.Add(lay("PERFORMANCE with none of its controls there", 0));
            for (int n = 0; n < perfRows.Count; n++) isOn.SetValue(perfRows[n], built[n]);
            Page shown = lay("PERFORMANCE as built", 0);
            asBuilt.Add(shown);
            for (int n = 0; n < perfRows.Count; n++)
                if (shown.Items.Any(i => i.Text == (string)of(perfRows[n], "Label")) != built[n]) Fault("PERFORMANCE: the row '" + of(perfRows[n], "Label") + "' is " + (built[n] ? "not shown, and its control is there" : "shown, and its control is not there"));
            if (shown.Items.Any(i => i.Text == "Quality against speed") != built.Contains(true)) Fault("PERFORMANCE: the slider over the rows is shown with no rows, or the other way round");
            foreach (object c in perfRows) isOn.SetValue(c, true);
            Say("the PERFORMANCE page's own rows: " + perfRows.Count + ", of which " + built.Count(b => b) + " have their control in this build; each looked at at every step");
        }
        List<Page> wasOn = null;
        Build old = null;
        if (reference != null)
        {
            old = new Build("the reference", reference);
            wasOn = AllOf(old, true);
        }

        // ---- 1. nothing lies over anything else, nothing runs out of the page
        {
            List<Page> pages = on.Concat(classic.Where(p => p.Name == "SETTINGS" || p.Name == "PERFORMANCE" || p.Name == "PRECIPITATION rain")).Concat(asBuilt).ToList();
            int controls = 0, over = 0, wide = 0, empty = 0, known = 0;
            for (int n = 0; n < pages.Count; n++)
            {
                Page page = pages[n];
                controls += page.Items.Count;
                var told = new List<string>();
                HashSet<string> before = wasOn == null || n >= wasOn.Count ? new HashSet<string>() : Overlaps(wasOn[n], null), here = Overlaps(page, told);
                foreach (string one in here) if (before.Contains(one)) known++;
                int k = 0;
                foreach (string one in here) { if (!before.Contains(one)) { over++; Fault(page.Name + ": over each other: " + told[k]); } k++; }
                foreach (Item i in page.Items)
                    if (i.Kind != "panel" && i.Kind != "label" && (i.X0 < -0.2455f || i.X1 > 0.2455f) || i.Kind == "label" && (i.X1 > 0.2455f || i.X0 < -0.2455f)) { wide++; Fault(page.Name + ": out of the page: " + i); }
                // A heading with another heading (or the end of the page) right after it.
                List<Item> heads = page.Items;
                for (int i = 0; i < heads.Count; i++)
                    if (Heading(heads, i) != 0)
                    {
                        int next = i + Length(heads, i);
                        bool none = next >= heads.Count || Heading(heads, next) == 1 || Heading(heads, next) == 2 && Heading(heads, i) == 2;
                        if (none) { empty++; Fault(page.Name + ": nothing under the heading " + heads[i + Length(heads, i) - 1]); }
                    }
            }
            Say(pages.Count + " pages, " + controls + " controls; over each other " + over + (known > 0 ? " (and " + known + " that were so in the reference)" : "") + ", out of the page " + wide + ", headings over nothing " + empty);
        }

        // ---- 2. every row of the table is on its page (but for one marked as the old weather's alone, while such marks are still there)
        int rows = 0;
        var hidden = new List<string>();
        var classicOnly = new HashSet<string> { "cloudScale", "cloudFrames", "pixelShare", "steadyJoin", "trustKeptStill",
            "smoothOutlines", "smoothThinOutlines", "outlineSoftness", "outlineSharpness", "rainSoften" };
        var splitOnly = new HashSet<string> { "drawDetail", "drawSlide", "drawShow", "perfRain", "perfRainFine", "perfRainDeep", "perfCloudCoarse", "perfCloudRefresh" };
        foreach (object def in defs)
        {
            if (Convert.ToString(get(def, "Row")) == "None") continue;
            string label = (string)get(def, "Label");
            int group = Convert.ToInt32(get(def, "Page"));
            FieldInfo oldOnly = def.GetType().GetField("ForOld", All);
            bool forOld = oldOnly != null && (bool)oldOnly.GetValue(def);
            Func<List<Page>, bool> has = pages => pages.Where((p, n) => int.Parse(Pages[n, 2]) == group).Any(p => p.Items.Any(i => i.Kind == "label" && i.Text == label));
            string setting = (string)get(def, "Key");
            bool inSplit = has(on), inClassic = has(classic);
            bool there = inSplit || inClassic;
            bool expectSplit = !classicOnly.Contains(setting), expectClassic = !splitOnly.Contains(setting);
            if (!forOld && inSplit != expectSplit) Fault("Near and far clouds: incorrect visibility of " + setting);
            if (!forOld && inClassic != expectClassic) Fault("Classic clouds: incorrect visibility of " + setting);
            rows++;
            if (forOld) { hidden.Add(label); if (there && defs.Count(d => Convert.ToString(get(d, "Row")) != "None" && Convert.ToInt32(get(d, "Page")) == group && (string)get(d, "Label") == label) == 1) Fault("the row '" + label + "' is the old weather's alone, and is there"); }
            else if (!there) Fault("the row '" + label + "' is not on its page");
        }
        Say(rows + " rows of the table looked for on their pages" + (hidden.Count > 0 ? "; left out as the old weather's alone: " + string.Join(", ", hidden.ToArray()) : ""));

        foreach (List<Page> mode in new[] { on, classic })
        {
            Page tabs = mode.First(p => p.Name == "TABS");
            if (string.Join(",", tabs.Items.Select(i => i.Text).ToArray()) != "PLAYER,SURFACE,PRECIPITATION,CLOUDS,ATMOSPHERE,LIGHTING,GLOBAL,SETTINGS,PERFORMANCE")
                Fault("Incorrect main tab order");
            foreach (Item tab in tabs.Items)
                if (Measure(tab.Text, tab.Scale)[0] > tab.X1 - tab.X0 - 0.006f) Fault("Tab caption too wide: " + tab.Text);

            foreach (string group in new[] {"PLAYER", "SURFACE", "PRECIPITATION"})
            {
                string common = null;
                foreach (string kind in new[] {"rain", "snow", "dust"})
                {
                    Page material = mode.First(p => p.Name == group + " " + kind);
                    List<Item> items = material.Items;
                    int split = items.FindIndex(i => i.Kind == "button" && string.Equals(i.Text, "rain", StringComparison.OrdinalIgnoreCase));
                    if (split < 1 || items.Count <= split + 4 || items[split - 1].Kind != "panel" || items[split + 3].Kind != "panel" ||
                        string.Join(",", items.Skip(split).Take(3).Select(i => i.Text).ToArray()).ToUpperInvariant() != "RAIN,SNOW,DUST")
                    { Fault("Missing material partition on " + material.Name); continue; }
                    string above = string.Join("|", items.Take(split).Select(i => i.Kind + i.Text).ToArray());
                    if (common != null && above != common) Fault("Shared controls changed on " + material.Name);
                    common = above;
                    Func<string,bool> hasLabel = name => items.Any(i => i.Kind == "label" && i.Text == name);
                    bool player = group == "PLAYER";
                    if (hasLabel("Visor") != player || hasLabel("Visor weather (test)") != player ||
                        hasLabel("Visor rain (x)") != (player && kind == "rain") || hasLabel("Rain sound") != (player && kind == "rain") ||
                        hasLabel("Snow hiss") != (player && kind == "snow") || hasLabel("Visor ice") != (player && kind == "snow") ||
                        hasLabel("Visor snow (x)") != (player && kind == "snow") || hasLabel("Grime picture") != (player && kind == "dust"))
                        Fault("Misplaced player controls on " + material.Name);
                }
            }
            Page clouds = mode.First(p => p.Name == "CLOUDS");
            if (clouds.Items.Count(i => i.Kind == "label" && i.Text == "Flat far cloud from (x)") != 1)
                Fault("Expected one planet-relative flat cloud control");
            Page rain = mode.First(p => p.Name == "PRECIPITATION rain");
            int at = -1;
            foreach (string name in new[] { "Base drop density", "Near drop density (x)", "Near drop range (m)", "Far drop range (m)",
                "Far drop width (x)", "Far drop length (x)", "Far rain veil (x)" })
            {
                int index = rain.Items.FindIndex(i => i.Kind == "label" && i.Text == name);
                if (index <= at) Fault("Missing or out-of-order rain control: " + name);
                at = index;
            }
            if (mode.Any(p => p.Items.Any(i => i.Text == "Fixed map distance (km, test)" || i.Text == "Sky and ground colour on cloud")))
                Fault("Obsolete cloud controls are still visible");
        }

        // ---- 3. with -RefDll: each page against the reference's, with its switch on. Only rows whose names this build has retired may be gone;
        // what stands below a row that is gone may have moved up by it, and nowhere else may anything have moved.
        if (wasOn != null)
        {
            var retired = new HashSet<string>(((IEnumerable)now.Settings.GetField("Retired", All).GetValue(null)).Cast<string>());
            FieldInfo unlistedField = now.Settings.GetField("Unlisted", All);
            var unlisted = new HashSet<string>(unlistedField == null ? new string[0] : ((IEnumerable)unlistedField.GetValue(null)).Cast<string>());
            var refDefs = ((IEnumerable)old.Settings.GetField("Table", All).GetValue(null)).Cast<object>().ToList();
            Func<object, string, object> got = (of, name) => of.GetType().GetField(name, All).GetValue(of);
            int same = 0;
            var gone = new SortedSet<string>();
            var added = new SortedSet<string>();
            var helps = new SortedSet<string>();
            for (int n = 0; n < on.Count; n++)
            {
                List<Item> a = wasOn[n].Items, b = on[n].Items;
                // The longest run of controls the two have in the same order, by what they are and say and where they stand across.
                // (What says nothing, the line under a heading or a slider, goes by the words before it too: since the PERFORMANCE page took rows off
                // other pages, 22 December, the line of a heading that is gone could be taken for the next heading's.)
                var after = new Dictionary<Item, string>();
                foreach (List<Item> page in new[] { a, b }) { string words = ""; foreach (Item i in page) { if (string.IsNullOrEmpty(i.Text)) after[i] = words; else words = i.Text; } }
                Func<Item, string> key = i => i.Kind + "|" + i.Text + "|" + i.Font + "|" + Math.Round(i.X0, 3) + "|" + Math.Round(i.X1, 3) + (string.IsNullOrEmpty(i.Text) ? "|" + after[i] : "");
                var L = new int[a.Count + 1, b.Count + 1];
                for (int i = a.Count - 1; i >= 0; i--)
                    for (int j = b.Count - 1; j >= 0; j--)
                        L[i, j] = key(a[i]) == key(b[j]) ? L[i + 1, j + 1] + 1 : Math.Max(L[i + 1, j], L[i, j + 1]);
                int x = 0, y = 0;
                bool fine = true, gap = true;
                float down = 0f;
                while (x < a.Count || y < b.Count)
                {
                    if (x < a.Count && y < b.Count && key(a[x]) == key(b[y]))
                    {
                        float shift = a[x].Y0 - b[y].Y0;
                        if (!gap && (Math.Abs(shift - down) > 1.5e-4f || Math.Abs((a[x].Y1 - a[x].Y0) - (b[y].Y1 - b[y].Y0)) > 1.5e-4f))
                        {
                            fine = false;
                            Fault(on[n].Name + ": the reference has " + a[x] + " and this build " + b[y]);
                        }
                        down = shift;
                        gap = false;
                        if (Flat(a[x].Help) != Flat(b[y].Help) && a[x].Kind == "label") helps.Add(a[x].Text);
                        x++; y++;
                    }
                    else if (y >= b.Count || x < a.Count && L[x + 1, y] >= L[x, y + 1])
                    {
                        if (a[x].Kind == "label" && !string.IsNullOrEmpty(a[x].Text))
                        {
                            string label = a[x].Text;
                            object row = refDefs.FirstOrDefault(d => (string)got(d, "Label") == label && Convert.ToString(got(d, "Row")) != "None" && Convert.ToInt32(got(d, "Page")) == int.Parse(Pages[n, 2]));
                            // (A row may also go whose setting this build marks as read only by the old weather's drawing: OldOnly. The setting
                            // is still read and written; its row is what has gone, and its name is retired with its readers, removal-plan.md step 7.)
                            string rowKey = row == null ? null : (string)got(row, "Key");
                            FieldInfo oldMark = now.Def.GetField("ForOld", All);
                            // (And since the menu was made anew, 18 December: a row whose setting this build still has a row for, under another
                            // name or on another page (Settings.TableFaults and part 2 above see that it stands there), and a row taken out on
                            // purpose whose setting is still read and written: Settings.Unlisted.)
                            bool allowed = row == null || retired.Contains(rowKey) || unlisted.Contains(rowKey)
                                || defs.Any(d => (string)got(d, "Key") == rowKey && Convert.ToString(got(d, "Row")) != "None")
                                || oldMark != null && defs.Any(d => (string)got(d, "Key") == rowKey && (bool)oldMark.GetValue(d));
                            gone.Add(on[n].Name + ": " + label + (row == null ? "" : " (" + got(row, "Key") + ")"));
                            if (!allowed) { fine = false; Fault(on[n].Name + ": the row '" + label + "' (" + got(row, "Key") + ") is gone, and its name is not retired"); }
                        }
                        x++; gap = true;
                    }
                    else
                    {
                        if (b[y].Kind == "label" && !string.IsNullOrEmpty(b[y].Text)) added.Add(on[n].Name + ": " + b[y].Text);
                        y++; gap = true;
                    }
                }
                if (fine) same++;
            }
            Say("against the reference: " + same + " of " + on.Count + " pages as there, but for what is gone and new; gone: " + (gone.Count > 0 ? string.Join("; ", gone.ToArray()) : "nothing")
                + "; new: " + (added.Count > 0 ? string.Join("; ", added.ToArray()) : "nothing") + (helps.Count > 0 ? "; another help text: " + string.Join(", ", helps.ToArray()) : ""));
        }

        // ---- 5. the lines under the switch
        Lines(now, on.First(p => p.Name == "GLOBAL"));

        // ---- 6. every hint inside the screen, on many screens
        Hints(now, old, on);

        if (_pictures != null)
        {
            Directory.CreateDirectory(_pictures);
            foreach (Page page in on)
                Draw(page, Path.Combine(_pictures, "menu-" + page.Name.ToLowerInvariant().Replace(' ', '-') + ".png"), now, page.Name == "GLOBAL");
        }
    }


    // (A hint as one line: what it says, whatever lines it was broken into.)
    static string Flat(string help) { return help == null ? null : System.Text.RegularExpressions.Regex.Replace(help, @"\s+", " ").Trim(); }

    // The screens a hint is laid out for: width, height, and whether the game takes it for three screens side by side.
    static readonly int[,] Screens = { { 3840, 2160, 0 }, { 2560, 1440, 0 }, { 1920, 1080, 0 }, { 1280, 720, 0 }, { 1024, 768, 0 }, { 1280, 1024, 0 }, { 3440, 1440, 0 }, { 5120, 1440, 0 }, { 1080, 1920, 0 }, { 5760, 1080, 1 } };

    // The game's own screen measures for a screen of that size (MyGuiManager.UpdateScreenSize, the four that a hint goes by).
    static object[] Screen(int x, int y, bool triple)
    {
        Type manager = Assembly.LoadFrom(Path.Combine(_bin, "Sandbox.Graphics.dll")).GetType("Sandbox.Graphics.MyGuiManager", true);
        string[] names = { "m_fullscreenRectangle", "m_safeGuiRectangle", "m_safeFullscreenRectangle", "m_safeScreenScale" };
        var was = names.Select(n => manager.GetField(n, All).GetValue(null)).ToArray();
        Type rect = manager.GetField(names[0], All).FieldType;
        int gui = Math.Min(x, (int)(y * 1.3333334f)), full = triple ? x / 3 : x;
        manager.GetField(names[0], All).SetValue(null, Activator.CreateInstance(rect, 0, 0, x, y));
        manager.GetField(names[1], All).SetValue(null, Activator.CreateInstance(rect, x / 2 - gui / 2, 0, gui, y));
        manager.GetField(names[2], All).SetValue(null, Activator.CreateInstance(rect, x / 2 - full / 2, 0, full, y));
        manager.GetField(names[3], All).SetValue(null, y / 1080f);
        return was;
    }
    static void Unscreen(object[] was)
    {
        Type manager = Assembly.LoadFrom(Path.Combine(_bin, "Sandbox.Graphics.dll")).GetType("Sandbox.Graphics.MyGuiManager", true);
        string[] names = { "m_fullscreenRectangle", "m_safeGuiRectangle", "m_safeFullscreenRectangle", "m_safeScreenScale" };
        for (int n = 0; n < names.Length; n++) manager.GetField(names[n], All).SetValue(null, was[n]);
    }

    // The room a hint's box has on the screen, as MyToolTips.Draw keeps it (from the safe rectangle, or the whole screen: the
    // smaller of the two is taken, to hold for either), in the menu's measure.
    static float[] Room(int x, int y, bool triple)
    {
        int gui = Math.Min(x, (int)(y * 1.3333334f)), full = triple ? x / 3 : x;
        return new[] { (float)full / gui - 0.006f, 1f - 0.006f };
    }

    // ---- 6. Every hint of every page, laid out for many screens (4K among them): its box (the text and the border round it)
    // inside the screen, no line of it wider than the hint's width but for a single word, and letters no smaller than the
    // least the menu allows. The reference's hints are measured the same way, to say how many ran off the screen there.
    static void Hints(Build now, Build old, List<Page> laid)
    {
        float wide = (float)now.Menu.GetField("HintWide", All).GetValue(null);
        int boxes = 0, lines = 0, most = 0, shrunk = 0, offNow = 0, offRef = 0, refBoxes = 0;
        float widest = 0f, tallest = 0f, refWidest = 0f;
        string longest = null;
        var widened = new SortedSet<string>();
        var each = new List<string>();
        for (int pass = 0; pass < 2 * Screens.GetLength(0); pass++)
        {
            // (Each screen twice: in English, and with letters 1.4 times as large, as the largest of the game's languages has them or more.)
            int s = pass % Screens.GetLength(0);
            float letters = pass < Screens.GetLength(0) ? 1f : 1.4f;
            Language(letters);
            int sx = Screens[s, 0], sy = Screens[s, 1];
            bool triple = Screens[s, 2] == 1;
            float[] room = Room(sx, sy, triple);
            object[] was = Screen(sx, sy, triple);
            try
            {
                List<Page> alternate = AllOf(now, true, false);
                List<Page> pages = AllOf(now, true);
                pages.AddRange(alternate.Where(p => p.Name == "SETTINGS" || p.Name == "PERFORMANCE" || p.Name == "PRECIPITATION rain"));
                List<Item> mine = pages.SelectMany(p => p.Items).Where(i => i.Help != null).ToList(), theirs = old == null ? null : AllOf(old, true).SelectMany(p => p.Items).Where(i => i.Help != null).ToList();
                each.Add(sx + " x " + sy + (triple ? " (three)" : "") + (letters > 1f ? " larger letters" : "") + ": at the most " + mine.Max(i => i.Help.Split('\n').Length) + " lines, " + N(mine.Max(i => i.HelpW) + 0.01f) + " x " + N(mine.Max(i => i.HelpH) + 0.004f)
                    + " of " + N(room[0]) + " x " + N(room[1]) + (theirs == null ? "" : "; the reference: " + theirs.Count(i => i.HelpW + 0.01f > room[0] + 1e-4f || i.HelpH + 0.004f > room[1] + 1e-4f) + " of " + theirs.Count + " off the screen, the widest " + N(theirs.Max(i => i.HelpW) + 0.01f)));
                foreach (Page page in pages)
                    foreach (Item i in page.Items.Where(i => i.Help != null))
                    {
                        boxes++;
                        string text = i.Help.TrimEnd('|');
                        float w = i.HelpW + 0.010f, h = i.HelpH + 0.004f;
                        int count = text.Split('\n').Length;
                        lines += count;
                        if (count > most && letters == 1f) { most = count; longest = text; }
                        widest = Math.Max(widest, w); tallest = Math.Max(tallest, h);
                        if (i.HelpScale < 0.699f) shrunk++;
                        if (w > room[0] + 1e-4f || h > room[1] + 1e-4f)
                        {
                            offNow++;
                            Fault(sx + " x " + sy + (triple ? " (three screens)" : "") + (letters > 1f ? ", larger letters" : "") + ", " + page.Name + ": the hint of " + i + " is " + N(w) + " x " + N(h) + " and the screen has room for " + N(room[0]) + " x " + N(room[1]));
                        }
                        foreach (string line in text.Split('\n'))
                        {
                            float lw = Measure(line, i.HelpScale * letters)[0];
                            // (A hint too tall for the screen at its usual width is made wider, up to the screen's width: see WsMenu.WrappedHint.)
                            if (lw > wide + 1e-4f && line.Trim().IndexOf(' ') >= 0) widened.Add(sx + " x " + sy + (letters > 1f ? ", larger letters" : "") + ": " + page.Name + " '" + i.Text + "'");
                            if (lw > room[0] + 1e-4f && line.Trim().IndexOf(' ') >= 0)
                                Fault(sx + " x " + sy + (letters > 1f ? ", larger letters" : "") + ", " + page.Name + ": a line of the hint of " + i + " is " + N(lw) + " wide: " + line);
                        }
                    }
                if (old != null)
                    foreach (Page page in AllOf(old, true))
                        foreach (Item i in page.Items.Where(i => i.Help != null))
                        {
                            refBoxes++;
                            float w = i.HelpW + 0.010f, h = i.HelpH + 0.004f;
                            refWidest = Math.Max(refWidest, w);
                            if (w > room[0] + 1e-4f || h > room[1] + 1e-4f) offRef++;
                        }
                if (_pictures != null && sx == 3840 && sy == 2160 && letters == 1f)
                {
                    Directory.CreateDirectory(_pictures);
                    Sheet(pages, Path.Combine(_pictures, "hint-4k-this.png"), sx, sy);
                    if (old != null) Sheet(AllOf(old, true), Path.Combine(_pictures, "hint-4k-reference.png"), sx, sy);
                }
            }
            finally { Unscreen(was); }
        }
        Language(1f);
        Say("hints on " + Screens.GetLength(0) + " screens (3840 x 2160 among them), in English and with letters 1.4 times as large: " + boxes + " hints, " + lines + " lines in all, at the most " + most + " lines; the widest box "
            + N(widest) + " and the tallest " + N(tallest) + " (a 16:9 screen has room for 1.327 x 0.994); off the screen " + offNow + "; with smaller letters to fit " + shrunk
            + (old != null ? "; the reference: " + refBoxes + " hints, the widest " + N(refWidest) + ", off the screen " + offRef : ""));
        foreach (string one in each) Say("    " + one);
        Say("    made wider than " + N(wide) + " to fit the screen's height: " + (widened.Count == 0 ? "none" : widened.Count + ": " + string.Join("; ", widened.ToArray())));
        if (longest != null) Say("    the hint with the most lines:\n    " + longest.Replace("\n", "\n    "));
    }

    // A screen of the given size, at half its pixels each way, with the menu where it stands and
    // the longest hint of the pages drawn where the game puts it when the mouse is on the left of its row's name.
    static void Sheet(List<Page> pages, string path, int sx, int sy)
    {
        Item pick = null; Page on = null;
        foreach (Page page in pages) foreach (Item i in page.Items.Where(i => i.Help != null && i.Kind == "label"))
            if (pick == null || i.HelpW * i.HelpH > pick.HelpW * pick.HelpH) { pick = i; on = page; }
        if (pick == null) return;
        const float k = 0.5f;
        int gui = Math.Min(sx, (int)(sy * 1.3333334f)), left = sx / 2 - gui / 2;
        Func<float, float> px = nx => (left + nx * gui) * k;
        Func<float, float> py = ny => ny * sy * k;
        float across = sx / (float)sy, edge = 0.5f + 0.5f * across * 0.75f, gap = (1f - 0.98f) * 0.5f * 0.75f, centre = edge - gap - 0.26f;
        using (var map = new Bitmap((int)(sx * k), (int)(sy * k)))
        using (Graphics g = Graphics.FromImage(map))
        {
            g.Clear(Color.FromArgb(70, 92, 110));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var brush = new SolidBrush(Color.FromArgb(240, 5, 6, 8))) g.FillRectangle(brush, px(centre - 0.26f), py(0.01f), px(centre + 0.26f) - px(centre - 0.26f), py(0.99f) - py(0.01f));
            Letters(g, "the menu (" + on.Name + ")", px(centre - 0.24f), py(0.03f), 300 * k * sy / 1080f, 22 * k * sy / 1080f, Color.FromArgb(150, 200, 225));
            Letters(g, pick.Text, px(centre - 0.24f), py(0.5f) - 10 * k * sy / 1080f, (pick.X1 - pick.X0) * gui * k, 20 * k * sy / 1080f, Color.White);
            // (MyToolTips.Draw: at the mouse and a little down and right, then moved back inside the screen.)
            float bw = pick.HelpW + 0.010f, bh = pick.HelpH + 0.004f;
            float bx = centre - 0.24f + 0.02f + 0.025f - 0.005f, by = 0.5f + 0.03f;
            float right = (sx - left) / (float)gui - 0.003f, lowest = 1f - 0.003f, leftmost = -left / (float)gui + 0.003f;
            if (bx + bw > right) bx = right - bw;
            if (by + bh > lowest) by = lowest - bh;
            if (bx < leftmost) bx = leftmost;
            if (by < 0.003f) by = 0.003f;
            using (var brush = new SolidBrush(Color.FromArgb(235, 30, 44, 52))) g.FillRectangle(brush, px(bx), py(by), px(bx + bw) - px(bx), py(by + bh) - py(by));
            string[] lines = pick.Help.TrimEnd('|').Split('\n');
            float y = by + 0.002f;
            foreach (string line in lines)
            {
                float[] one = Measure(line, pick.HelpScale);
                float lh = pick.HelpH / lines.Length;
                Letters(g, line, px(bx + 0.005f), py(y), one[0] * gui * k, lh * sy * k * 0.95f, Color.FromArgb(222, 230, 234));
                y += lh;
            }
            using (var pen = new Pen(Color.FromArgb(230, 90, 80), 3f)) g.DrawRectangle(pen, 1, 1, map.Width - 3, map.Height - 3);
            map.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        Say("picture: " + path + " (the hint of '" + pick.Text + "', " + N(pick.HelpW + 0.01f) + " x " + N(pick.HelpH + 0.004f) + ")");
    }

    const string NewCloud = "NEW WEATHER SYSTEM: ITS CLOUD";

    // (Places are sums of thousandths: they come out a hair apart when what is above them is another sum.)
    static bool Close(Item a, Item b, float down)
    {
        return a.Kind == b.Kind && a.Text == b.Text && a.Font == b.Font && Math.Abs(a.X0 - b.X0) < 1e-4f && Math.Abs(a.X1 - b.X1) < 1e-4f && Math.Abs(a.Y0 - down - b.Y0) < 1.5e-4f && Math.Abs(a.Y1 - down - b.Y1) < 1.5e-4f;
    }

    // 1: a section (a bar, a stripe and a name on them); 2: a heading inside one (a thin line and a name under it); 0: neither.
    static int Heading(List<Item> all, int at)
    {
        if (all[at].Kind != "panel") return 0;
        if (at + 2 < all.Count && all[at + 1].Kind == "panel" && all[at + 2].Kind == "label") return 1;
        return at + 1 < all.Count && all[at + 1].Kind == "label" && all[at].Y1 - all[at].Y0 < 0.004f && all[at + 1].Font == "Blue" ? 2 : 0;
    }
    static int Length(List<Item> all, int at) { return Heading(all, at) == 1 ? 3 : 2; }

    static List<string> _sample;
    static string _says;

    // What is said under the switch, at many places and with many lows, through the code that says it in the game.
    static void Lines(Build build, Page page)
    {
        Type map = build.T("WeatherMap"), work = map.GetNestedType("AtWork", All), low = map.GetNestedType("LowSeen", All), path = build.T("SunPath");
        if (build.NowWords == null || work == null) { Fault("this build has no WeatherNow"); return; }
        MethodInfo say = build.NowWords.GetMethod("Say", All), whole = build.NowWords.GetMethod("Whole", All);
        int most = (int)build.NowWords.GetField("Lines", All).GetValue(null);
        Type vector = work.Assembly.GetReferencedAssemblies().Where(a => a.Name == "VRage.Math").Select(a => Assembly.Load(a).GetType("VRageMath.Vector3")).First(), vectorD = vector.Assembly.GetType("VRageMath.Vector3D");
        Func<double, double, double, object> v = (x, y, z) => Activator.CreateInstance(vector, (float)x, (float)y, (float)z);
        Func<double, double, double, object> vd = (x, y, z) => Activator.CreateInstance(vectorD, x, y, z);
        var chance = new Random(20261215);
        Func<object> any = () => { double z = 2 * chance.NextDouble() - 1, a = 2 * Math.PI * chance.NextDouble(), r = Math.Sqrt(1 - z * z); return v(r * Math.Cos(a), z, r * Math.Sin(a)); };
        // (As long a first line as the weather in words comes to: the longest of each of its parts.)
        string here = "Here: Broken tall heaps under a closed high sheet, heavy sleet with a few sleet showers about, thunder again and again, dust in the air, moderate north-west wind; base 1,250 m; -14 degrees; "
            + "thunderstorms over high ground 28 km to the north-west (behind on the right); a standing front 24 km to the south-west (ahead on the left), nearing, here in about 595 min";
        int tall = 0;
        float wide = 0f, high = 0f;
        var seen = new HashSet<string>();
        _sample = new List<string>();
        for (int n = 0; n < 4000; n++)
        {
            int count = n % 40 == 0 ? 0 : chance.Next(1, 60);
            Array lows = Array.CreateInstance(low, count);
            for (int k = 0; k < count; k++)
            {
                object one = Activator.CreateInstance(low);
                low.GetField("At").SetValue(one, any());
                low.GetField("Reach").SetValue(one, (float)(chance.NextDouble() * 60000));
                low.GetField("Wind").SetValue(one, (float)(chance.NextDouble() * 100));
                low.GetField("Grows").SetValue(one, chance.Next(2) == 0);
                lows.SetValue(one, k);
            }
            object at = Activator.CreateInstance(work, true);
            work.GetField("Radius").SetValue(at, n % 7 == 0 ? 1000000f : 60000f);
            work.GetField("Crossing").SetValue(at, n % 7 == 0 ? 100000f : 6000f);
            work.GetField("Step").SetValue(at, n % 3 == 0 ? 480f : 60f);
            work.GetField("Takes").SetValue(at, (float)(chance.NextDouble() * 400));
            work.GetField("Lows").SetValue(at, lows);
            object sun = Activator.CreateInstance(path, vd(0, 1, 0), n % 11 == 0 ? vd(0.3, 0.9, 0.2) : vd(0, 0, 1), n % 13 == 0 ? 0.0 : n % 5 == 0 ? 86400.0 : 7200.0);
            var said = new List<string> { here };
            foreach (object line in (IEnumerable)say.Invoke(null, new[] { at, any(), any(), sun, (object)(chance.NextDouble() * 1e6), (object)(n % 17 == 0 ? 0.0 : n % 5 == 1 ? 1.0 : n % 2 == 0 ? 120.0 : 2000.0) })) said.Add((string)line);
            string all = (string)whole.Invoke(null, new object[] { said });
            int made = 0;
            foreach (string one in said) made += ((string)build.Words.GetMethod("Wrapped", All).Invoke(null, new object[] { one, build.NowWords.GetField("Wide", All).GetValue(null) })).Split('\n').Length;
            tall = Math.Max(tall, made);
            float[] size = Measure(all, 0.48f);
            wide = Math.Max(wide, size[0]);
            high = Math.Max(high, size[1]);
            if (made > most && seen.Add("tall")) Fault("the lines under the switch: " + made + " of them, and room for " + most + ":\n" + string.Join("\n", said.ToArray()));
            if (size[0] > 0.4785f && seen.Add("wide")) Fault("the lines under the switch: " + N(size[0]) + " wide, and the page has 0.478:\n" + all);
            if (n == 1 || n == 2 || n == 26 || n == 40 || n == 34) _sample.Add(all);
        }
        // (Their label is the first one on the page with nothing in it yet that begins at the left edge. What stands next under it is the line over the first group of controls.)
        int block = page.Items.FindIndex(i => i.Kind == "label" && i.Text == "" && i.X0 < -0.23f);
        float room = page.Items[block + 1].Y0 - page.Items[block].Y0, above = page.Items[block].Y0 - page.Items[block - 1].Y1;
        if (room < high || above < 0f) Fault("the lines under the switch are " + N(high) + " high, and there is room for " + N(room) + " (and " + N(above) + " between them and the switch)");
        Say("the lines under the switch, 4000 times: at the most " + tall + " of them (there is room for " + most + "), " + N(wide) + " wide (the page has 0.4780) and " + N(high) + " high (there is room for " + N(room) + ")");
        foreach (string one in _sample) Say("    " + one.Replace("\n", "\n    "));
    }

    // A page as it would be seen, near enough: the boxes as they are, the letters of another font set to the same width.
    static void Draw(Page page, string path, Build build, bool lit)
    {
        const float per = 1440f;
        int w = (int)(0.50f * per), h = (int)((page.Tall + 0.02f) * 1080f);
        using (var map = new Bitmap(w, h))
        using (Graphics g = Graphics.FromImage(map))
        {
            g.Clear(Color.FromArgb(14, 18, 22));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (Item i in page.Items)
            {
                var box = new RectangleF((i.X0 + 0.25f) * per, i.Y0 * 1080f, (i.X1 - i.X0) * per, (i.Y1 - i.Y0) * 1080f);
                if (i.Kind == "panel") using (var brush = new SolidBrush(box.Height < 4 ? Color.FromArgb(90, 130, 148) : Color.FromArgb(34, 58, 68))) g.FillRectangle(brush, box);
                else if (i.Kind == "slider")
                {
                    float mid = box.Y + box.Height / 2;
                    using (var pen = new Pen(Color.FromArgb(90, 112, 124), 2f)) g.DrawLine(pen, box.Left, mid, box.Right, mid);
                    for (int n = 0; i.Marks != null && n < 4; n++)
                    {
                        bool inner = n == 1 || n == 2;
                        float tall = inner ? 8.6f : 6f;
                        using (var brush = new SolidBrush(inner ? Color.FromArgb(200, 190, 222, 236) : Color.FromArgb(120, 160, 195, 210))) g.FillRectangle(brush, box.Left + box.Width * i.Marks[n] - 0.9f, mid - tall / 2, 1.8f, tall);
                    }
                    using (var brush = new SolidBrush(Color.FromArgb(214, 234, 242))) g.FillRectangle(brush, box.Left + box.Width * i.Along - 4f, mid - 5f, 8f, 10f);
                }
                else if (i.Kind == "button" || i.Kind == "list")
                {
                    using (var brush = new SolidBrush(i.Lit ? Color.FromArgb(46, 150, 176) : Color.FromArgb(30, 36, 40))) g.FillRectangle(brush, box);
                    if (!string.IsNullOrEmpty(i.Text))
                    {
                        float[] extent = Measure(i.Text, i.Scale);
                        float textW = Math.Min(box.Width - 8, extent[0] * per), textH = Math.Min(box.Height - 2, extent[1] * 1080f);
                        Letters(g, i.Text, box.X + (box.Width - textW) / 2, box.Y + (box.Height - textH) / 2, textW, textH, Color.White);
                    }
                }
                else if (i.Kind == "label")
                {
                    string text = i.Text;
                    if (string.IsNullOrEmpty(text) && i.X0 < -0.23f)
                        text = lit && i.Y0 < 0.2f ? _says ?? _sample[0] : "(the model's own figures)";
                    if (string.IsNullOrEmpty(text)) continue;
                    float[] size = Measure(text, i.Scale);
                    float y = i.Y0;
                    foreach (string line in text.Split('\n'))
                    {
                        float[] one = Measure(line, i.Scale);
                        Letters(g, line, (i.X0 + 0.25f) * per, y * 1080f, one[0] * per, one[1] * 1080f, i.Font == "Blue" ? Color.FromArgb(150, 200, 225) : i.Font == "Red" ? Color.FromArgb(230, 90, 80) : Color.FromArgb(222, 230, 234));
                        y += size[1] / text.Split('\n').Length;
                    }
                }
            }
            map.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        Say("picture: " + path);
    }

    static void Letters(Graphics g, string text, float x, float y, float w, float h, Color colour)
    {
        if (text.Length == 0 || w <= 0f) return;
        using (var font = new Font("Segoe UI", Math.Max(h * 0.72f, 4f), GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(colour))
        {
            SizeF size = g.MeasureString(text, font, 10000, StringFormat.GenericTypographic);
            GraphicsState state = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(w / Math.Max(size.Width, 1f), 1f);
            g.DrawString(text, font, brush, 0f, 0f, StringFormat.GenericTypographic);
            g.Restore(state);
        }
    }
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-menu-check-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "menu-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies System, System.Core, System.Drawing, System.Xml -TypeDefinition $driver
$reference = if ($RefDll) { (Resolve-Path $RefDll).Path } else { "-" }
$pictures = if ($Picture) { [IO.Path]::GetFullPath($Picture) } else { "-" }
$words = if ($Says) { (Resolve-Path $Says).Path } else { "-" }
$said = @(& $program (Resolve-Path $PluginDll).Path $reference $GameBin $pictures $words)
$passed = $LASTEXITCODE -eq 0 -and $said.Count -gt 0 -and $said[-1] -like "MENU CHECK PASSED*"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
$said | ForEach-Object { Write-Output $_ }
if (-not $passed -and ($said.Count -eq 0 -or $said[-1] -notlike "MENU CHECK FAILED*")) { Write-Output "MENU CHECK FAILED (the check did not finish)" }
if (-not $passed) { exit 1 }
