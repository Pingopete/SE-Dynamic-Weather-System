using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The Alt+W pop-up. Sits to one side with no background fade, so the effect of a slider is
    /// visible in the world while it is dragged. Look and controls follow the Realistic Sound Plus
    /// settings menu (RspSettingsMenu.cs): flat dark panel, accent section bars, thin-track sliders,
    /// teal ON / dark OFF toggle buttons.
    /// </summary>
    internal sealed partial class WsMenu : MyGuiScreenBase
    {
        private const float Width = 0.52f;
        private const float Height = 0.98f;
        private const float SectionGap = 0.008f;  // space above a section bar
        private const float SliderRow = 0.023f;
        private const float ToggleRow = 0.026f;
        private const float Left = -0.24f;       // labels start here
        private const float SliderX = 0.0f;      // slider centre
        private const float SliderWidth = 0.17f;
        private const float ValueX = 0.148f;     // values end here
        private const float ButtonX = 0.20f;     // toggle / auto buttons are centred here

        private static readonly Vector4 Background = new Vector4(0.02f, 0.025f, 0.03f, 0.94f);
        private static readonly Vector4 Accent = new Vector4(0.10f, 0.20f, 0.24f, 0.55f);
        private static readonly Vector4 ToggleOn = new Vector4(0.20f, 0.48f, 0.56f, 1f);
        private static readonly Vector4 ToggleOff = new Vector4(0.13f, 0.17f, 0.19f, 1f);

        private static WsMenu _open;

        // Which group of pages is showing: the surface effects (rain, snow, dust), or the weather
        // systems that will come to drive them. Kept while the game runs.
        // (The numbers are the settings table's list of pages, which is also what the settings file keeps the page by.)
        private const int GroupSurface = (int)MenuPage.Surface, GroupWeather = (int)MenuPage.Global, GroupStatus = (int)MenuPage.Settings, GroupClouds = (int)MenuPage.Clouds,
            GroupPrecip = (int)MenuPage.Precipitation, GroupAtmosphere = (int)MenuPage.Atmosphere, GroupLighting = (int)MenuPage.Lighting;
        private static int _group = GroupSurface;

        // PRECIPITATION has a page for each thing that falls.
        private const int KindRain = 0, KindSnow = 1, KindDust = 2;
        private static int _kind = KindRain;

        public static int SavedKind
        {
            get { return _kind; }
            set { _kind = value < KindRain || value > KindDust ? KindRain : value; }
        }

        // SURFACE has a page for each material too. Which page is open is not which material is in use: any of the three
        // can be looked at and set up whatever is falling.
        private static int _surfaceKind = KindRain;

        public static int SavedSurfaceKind
        {
            get { return _surfaceKind; }
            set { _surfaceKind = value < KindRain || value > KindDust ? KindRain : value; }
        }

        // Whether a material is the one in use now: 0 no, 1 picked by hand, 2 chosen by the temperature.
        private static int InUse(int kind)
        {
            if (Materials.Now != Materials.OnPage(kind))
                return 0;
            return WeatherState.TypeAuto && Materials.OnPage(kind).ByTemperature ? 2 : 1;
        }

        // How far down each group's page is scrolled. Both are kept in the settings file, so the menu
        // opens where it was left, in the next game run too.
        private static readonly float[] ScrollAt = new float[8];       // (one for each page: more than there are, so that a new page cannot run off the end)
        private MyGuiControlScrollablePanel _scroll;
        private MyGuiControls _target;      // where Add puts a control: the screen itself, or the scrolling page

        public static int SavedGroup
        {
            get { return _group; }
            set { _group = value < 0 || value > GroupLighting ? GroupSurface : value; }
        }

        public static float GetSavedScroll(int group)
        {
            return ScrollAt[group];
        }

        public static void SetSavedScroll(int group, float value)
        {
            ScrollAt[group] = Math.Max(0f, value);
        }

        private void KeepScroll()
        {
            if (_scroll != null)
                ScrollAt[_builtGroup] = Math.Max(0f, _scroll.ScrollbarVPosition);
        }

        private int _builtGroup;

        // The controls depend on the group and the material. They are rebuilt from Update, never from
        // inside a click, which would pull the list of controls out from under the game's input loop.
        private bool _rebuild;
        private int _builtType = -1;

        private readonly List<SliderBinding> _sliders = new List<SliderBinding>();
        private readonly List<ToggleBinding> _toggles = new List<ToggleBinding>();
        private readonly List<ReadoutBinding> _readouts = new List<ReadoutBinding>();
        private readonly List<DropdownBinding> _dropdowns = new List<DropdownBinding>();

        // Undo and redo. The settings are kept as they were after each change made in the menu (each
        // as one piece of text, up to 300 of them), and Ctrl+Z steps back through them, Ctrl+Y or
        // Ctrl+Shift+Z forward again. A drag of a slider counts as one change: nothing is kept
        // until the mouse button is let go. Kept while the game runs (not over a hot reload).
        private static readonly List<string> History = new List<string>();
        private static int _historyAt = -1;

        // The row for saving the settings under a name and getting them back.
        private static bool _presetsOpen;
        private static string _presetName = string.Empty;
        private MyGuiControlTextbox _nameBox;
        private MyGuiControlCombobox _presetCombo;
        private List<string> _presetNames;

        private void Track()
        {
            string now = Settings.Snapshot();
            if (_historyAt < 0 || History.Count == 0)
            {
                History.Clear();
                History.Add(now);
                _historyAt = 0;
                return;
            }

            if (now == History[_historyAt] || MyInput.Static == null || MyInput.Static.IsLeftMousePressed())
                return;

            History.RemoveRange(_historyAt + 1, History.Count - _historyAt - 1);
            History.Add(now);
            if (History.Count > 300)
                History.RemoveAt(0);
            _historyAt = History.Count - 1;
        }

        private void Step(int by)
        {
            if (_historyAt < 0)
                return;

            // A change not yet kept (the mouse is still down on it) is kept first, so undo takes that back and not the one before it.
            string now = Settings.Snapshot();
            if (now != History[_historyAt])
            {
                History.RemoveRange(_historyAt + 1, History.Count - _historyAt - 1);
                History.Add(now);
                _historyAt = History.Count - 1;
            }

            int to = _historyAt + by;
            if (to < 0 || to >= History.Count)
            {
                Notify(by < 0 ? "Nothing more to undo." : "Nothing more to redo.");
                return;
            }

            _historyAt = to;
            Settings.Restore(History[to]);
            WsSlider.LetGo();
            _rebuild = true;
        }

        public static bool IsOpen => _open != null && _open.State != MyGuiScreenState.CLOSED;

        public static void Toggle()
        {
            if (IsOpen)
            {
                _open.CloseScreen(false);
                return;
            }

            _open = new WsMenu();
            MyGuiSandbox.AddScreen(_open);
        }

        public static void CloseIfOpen()
        {
            if (IsOpen)
                _open.CloseScreen(false);
            _open = null;
        }

        // Where the middle of the menu goes: against the right edge of the screen, with the same gap
        // from it as the menu has from the top and the bottom. (The game measures across in units
        // of four thirds of the screen's height, with a half at the middle of the screen: so how
        // far over the right edge is depends on how wide the screen is.)
        private static Vector2 Place()
        {
            float across = 16f / 9f;
            try
            {
                Vector2I screen = Sandbox.MySandboxGame.ScreenSize;
                if (screen.X > 0 && screen.Y > 0)
                    across = screen.X / (float)screen.Y;
            }
            catch
            {
            }

            float edge = 0.5f + 0.5f * across * 0.75f;
            float gap = (1f - Height) * 0.5f * 0.75f;
            return new Vector2(edge - gap - Width * 0.5f, 0.5f);
        }

        private WsMenu()
            : base(Place(), Background, new Vector2(Width, Height), true)
        {
            EnabledBackgroundFade = false;
            DrawMouseCursor = true;
            CanHideOthers = false;
            CloseButtonEnabled = true;
            CloseButtonOffset = new Vector2(-0.02f, 0.02f);
            RecreateControls(true);
        }

        public override string GetFriendlyName()
        {
            return "WeatherSurfacesMenu";
        }

        public override void RecreateControls(bool constructor)
        {
            base.RecreateControls(constructor);

            KeepScroll();
            if (_nameBox != null)
                _presetName = _nameBox.Text ?? string.Empty;
            _nameBox = null;
            _presetCombo = null;
            _scroll = null;
            _target = Controls;
            Controls.Clear();
            _sliders.Clear();
            _toggles.Clear();
            _readouts.Clear();
            _dropdowns.Clear();

            float y = -Height * 0.5f + 0.040f;
            Add(Label("Weather Surfaces", new Vector2(Left, y), 0.90f, "Blue"));
            // (Some of the test switches are kept from one run to the next like every other setting, and each of them makes
            // the picture wrong on purpose: so while any is on, the heading says so, in red. It says so too while a part
            // of the plugin has stopped on an error. It is looked at again on every update, since either can change
            // while the menu is open.)
            string build = "build " + (Plugin.BuildStamp ?? "?") + "  (load #" + Plugin.LoadGeneration + ")   ";
            MyGuiControlLabel heading = Label(build + "Alt+W closes", new Vector2(-0.075f, y + 0.003f), 0.46f, "White");
            Add(heading);
            // (And after those, that there is no air where you are: whatever is set here, no weather can be.)
            _readouts.Add(new ReadoutBinding(heading, () => { string warning = Faults.Heading(); return build + (warning.Length > 0 ? warning : Planets.AirHere ? "Alt+W closes" : "NO AIR HERE, SO NO WEATHER"); },
                () => Faults.Heading().Length > 0 ? "Red" : "White"));

            // The two groups of pages. The lit one is the heading of everything below it.
            y += 0.034f;
            // (Six of them, in two rows of three: in one row their names would not fit.)
            const float tabWide = 0.1537f, tabStep = 0.1597f, tabFirst = -0.1662f;
            AddTab(new Vector2(tabFirst, y), tabWide, "SURFACE", GroupSurface, "Surface effects. Rain, snow and dust on surfaces: what you see on grids, glass, characters and terrain.");
            AddTab(new Vector2(tabFirst + tabStep, y), tabWide, "PRECIPITATION", GroupPrecip, "Precipitation volumes. Rain falling from the cloud, seen from any distance, the raindrop field round you, lightning, and the local wind and gusts that drive them.");
            AddTab(new Vector2(tabFirst + 2f * tabStep, y), tabWide, "CLOUDS", GroupClouds, "How the clouds look: where they sit, how tall they stand, their shape and their light.");
            y += 0.032f;
            // (And four in the second row, each a little narrower: the names there are shorter.)
            const float tabWide4 = 0.1138f, tabStep4 = 0.1198f, tabFirst4 = tabFirst - (tabWide - tabWide4) * 0.5f;
            AddTab(new Vector2(tabFirst4, y), tabWide4, "ATMOSPHERE", GroupAtmosphere, "The air: the blue of the sky, the haze over far things and near the ground, and the colours of sunset. (Shafts of light in it are under LIGHTING.)");
            AddTab(new Vector2(tabFirst4 + tabStep4, y), tabWide4, "LIGHTING", GroupLighting, "Light and shadow, for everything at once: the one record of where cloud shadow falls that the cloud, the air, the rain and the snow all read, the shadow on the ground, the shafts in the air, and the light of the sky on the world.");
            AddTab(new Vector2(tabFirst4 + 2f * tabStep4, y), tabWide4, "GLOBAL", GroupWeather, "The planet as a whole. The model of the planet's weather that the clouds, the precipitation and the surface effects are driven by.");
            AddTab(new Vector2(tabFirst4 + 3f * tabStep4, y), tabWide4, "SETTINGS", GroupStatus, "How the plugin runs: whether the weather goes on while the game is paused, what the sky costs to draw, the switches for finding faults, and what the plugin is doing right now.");
            y += 0.030f;

            // SURFACE and PRECIPITATION each have a page for rain, one for snow and one for dust: a third row, fixed under the
            // tabs while the page below it scrolls. It is set a little in from the tabs, under a thin line that carries the
            // name of the group it belongs to, so it reads as part of that group and not as three more groups. The material
            // in use just now has a bar along the foot of its button (steady if picked by hand, breathing if the temperature
            // chose it).
            if (_group == GroupSurface || _group == GroupPrecip)
            {
                bool surface = _group == GroupSurface;
                float thin = 0.0011f;
                try
                {
                    int tallPixels = Sandbox.MySandboxGame.ScreenSize.Y;
                    if (tallPixels > 0)
                        thin = 1.2f / tallPixels;
                }
                catch
                {
                }

                float ruleAt = y - 0.013f;
                var rule = new MyGuiControlParent(position: new Vector2(tabFirst + tabStep, ruleAt), size: new Vector2(3f * tabStep - (tabStep - tabWide), thin), backgroundColor: new Vector4(0.30f, 0.55f, 0.64f, 0.55f), toolTip: null);
                rule.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
                Add(rule);
                y += 0.003f;

                const float inset = 0.012f;
                float subWide = tabWide - inset * 2f / 3f, subStep = tabStep - inset * 2f / 3f, subFirst = tabFirst + inset * 2f / 3f;
                AddSub(new Vector2(subFirst, y), subWide, Materials.OnPage(KindRain).Tab, KindRain, surface,
                    surface ? "Surface, rain: wetting, puddles, drops on surfaces and glass, and rain on the visor." : "Precipitation, rain: the curtains falling from the cloud, the raindrop field round you, and (for now) the lightning and the local wind.");
                AddSub(new Vector2(subFirst + subStep, y), subWide, Materials.OnPage(KindSnow).Tab, KindSnow, surface,
                    surface ? "Surface, snow: the layer of snow that builds up on surfaces." : "Precipitation, snow: the curtains of it falling from the cloud, and the flakes round you. Where the ground is freezing, what falls is snow.");
                AddSub(new Vector2(subFirst + 2f * subStep, y), subWide, Materials.OnPage(KindDust).Tab, KindDust, surface,
                    surface ? "Surface, dust: the layer of dust that builds up on surfaces." : "Precipitation, dust: dust in the air, the haze of a dust storm and dust blowing along the ground.");
                y += 0.031f;
            }

            // Undo and redo, and the presets.
            var small = new Vector2(0.062f, 0.026f);
            Add(Button("Undo", new Vector2(-0.209f, y), small, "Take back the last change made in this menu. Ctrl+Z does the same. A drag of a slider is one change.", b => Step(-1)));
            Add(Button("Redo", new Vector2(-0.143f, y), small, "Put back the change last undone. Ctrl+Y or Ctrl+Shift+Z does the same.", b => Step(1)));
            Add(Button(_presetsOpen ? "Presets  ^" : "Presets  v", new Vector2(0.195f, y), new Vector2(0.090f, 0.026f), "Save all the settings as they are now under a name of your own, or load a set saved before. They are kept as text files in the plugin's data folder, under presets.", b =>
            {
                _presetsOpen = !_presetsOpen;
                _rebuild = true;
            }));
            y += 0.030f;

            if (_presetsOpen)
            {
                _nameBox = new MyGuiControlTextbox(new Vector2(-0.160f, y), _presetName, 48);
                _nameBox.Size = new Vector2(0.160f, _nameBox.Size.Y);
                SetHint(_nameBox, "The name to save under. Saving under a name already used replaces that preset.");
                Add(_nameBox);
                Add(Button("Save", new Vector2(-0.046f, y), new Vector2(0.056f, 0.030f), "Save the settings as they are now under the name typed.", b =>
                {
                    string name = _nameBox != null ? _nameBox.Text : _presetName;
                    Notify(Settings.SavePreset(name));
                    _presetName = name ?? string.Empty;
                    _rebuild = true;
                }));

                _presetNames = Settings.Presets();
                _presetCombo = new MyGuiControlCombobox(
                    position: new Vector2(-0.010f, y),
                    size: new Vector2(0.170f, 0.035f),
                    openAreaItemsCount: 10,
                    toolTip: "The presets saved so far.",
                    originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
                for (int i = 0; i < _presetNames.Count; i++)
                    _presetCombo.AddItem(i, _presetNames[i], null, null, false);
                if (_presetNames.Count > 0)
                {
                    int chosen = Math.Max(_presetNames.FindIndex(n => string.Equals(n, _presetName.Trim(), StringComparison.OrdinalIgnoreCase)), 0);
                    _presetCombo.SelectItemByKey(chosen, false);
                }

                Add(_presetCombo);
                Add(Button("Load", new Vector2(0.212f, y), new Vector2(0.056f, 0.030f), "Put the chosen preset's settings in place of the ones you have. Ctrl+Z takes it back.", b =>
                {
                    long key = _presetCombo != null ? _presetCombo.GetSelectedKey() : -1;
                    if (_presetNames == null || key < 0 || key >= _presetNames.Count)
                    {
                        Notify("There is no preset to load yet.");
                        return;
                    }

                    _presetName = _presetNames[(int)key];
                    Notify(Settings.LoadPreset(_presetName));
                    WsSlider.LetGo();
                    _rebuild = true;
                }));
                y += 0.038f;
            }

            // The page itself scrolls, between the tabs and the buttons at the bottom, so it can hold
            // any number of rows. It is laid out from its own top, then centred in a box of exactly
            // its height (the scrolling panel shows the box from its middle outwards).
            float pageTop = y - 0.014f;
            float pageBottom = Height * 0.5f - 0.072f;
            var content = new MyGuiControlParent(position: Vector2.Zero, size: new Vector2(Width - 0.03f, 0.1f), backgroundColor: new Vector4(0f, 0f, 0f, 0f), toolTip: null);
            content.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            _target = content.Controls;
            y = 0.022f;

            _builtType = WeatherState.Type;
            _builtGroup = _group;
            if (_group == GroupSurface)
            {
                SurfacePage(ref y);
            }
            else if (_group == GroupWeather)
            {
                WeatherPage(ref y);
            }
            else if (_group == GroupClouds)
            {
                CloudsPage(ref y);
            }
            else if (_group == GroupPrecip)
            {
                PrecipPage(ref y);
            }
            else if (_group == GroupAtmosphere)
            {
                AtmospherePage(ref y);
            }
            else if (_group == GroupLighting)
            {
                LightingPage(ref y);
            }
            else
            {
                SettingsPage(ref y);
            }

            EndHeadings(ref y);
            float total = Math.Max(y + 0.012f, pageBottom - pageTop);
            foreach (MyGuiControlBase child in content.Controls)
                child.Position = new Vector2(child.Position.X, child.Position.Y - total * 0.5f);
            content.Size = new Vector2(content.Size.X, total);
            _target = Controls;

            var scroll = new MyGuiControlScrollablePanel(content);
            scroll.Position = new Vector2(0f, (pageTop + pageBottom) * 0.5f);
            scroll.Size = new Vector2(Width - 0.008f, pageBottom - pageTop);
            scroll.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            scroll.ScrollbarVEnabled = true;
            scroll.ScrollbarHEnabled = false;
            scroll.RefreshInternals();
            scroll.SetVerticalScrollbarValue(ScrollAt[_group]);
            scroll.PanelScrolled += panel => { if (panel != null) ScrollAt[_builtGroup] = Math.Max(0f, panel.ScrollbarVPosition); };
            _scroll = scroll;
            Add(scroll);

            float bottom = Height * 0.5f - 0.042f;
            var buttonSize = new Vector2(0.115f, 0.042f);
            Add(Button("Fill", new Vector2(-0.18f, bottom), buttonSize, "Cover everything tracked at once, in whichever of rain, snow and dust is in use. What else lies there stays under it.", b => Scene.SetAll(1f)));
            Add(Button("Clear", new Vector2(-0.06f, bottom), buttonSize, "Take off everything that has built up: the wet, the snow and the dust.", b => Scene.SetAll(0f)));
            Add(Button("Shaders", new Vector2(0.06f, bottom), buttonSize, "Rebuild the overlay shader (uses Overlay.dev.hlsli if present) and reload the game's shaders. A changed overlay is checked in the background first, which takes a little while.", b =>
                Notify(Plugin.ReloadShaders())));
            Add(Button("Hot reload", new Vector2(0.18f, bottom), buttonSize, "Swap in the newest built DLL without restarting the game. The menu closes; press Alt+W to reopen it.", b =>
            {
                if (Plugin.HostedByBootstrap)
                    Plugin.RequestHotReload();
                else
                    Notify("Hot reload is not available: the plugin was not started by its bootstrap.");
            }));

            Sync();
        }

        // Everything under SURFACE EFFECTS. Intensity and the material are shared; what follows
        // depends on the material.
        private void SurfacePage(ref float y)
        {
            int kind = _surfaceKind;
            bool rain = kind == KindRain;
            Material material = Materials.OnPage(kind);
            string kindName = material.Key;

            AddSlider(ref y, "Intensity", 0f, 1f, 2, () => WeatherState.Intensity, v => WeatherState.Intensity = v, 0f,
                new AutoSwitch(() => WeatherState.IntensityAuto, v => WeatherState.IntensityAuto = v),
                "How hard it is coming down, for whichever material is chosen. Everything below follows it. Material builds up while this is above 0 and fades when it is 0. On auto it is the rain falling where you are, as the weather system has it and as it is drawn falling from the cloud (with \"Model drives the weather here\" on, under GLOBAL). Off auto it is what you set here, and the weather is not asked. Where there is no air (out in space, or on a moon or planet without an atmosphere) nothing comes down, whatever is set here: the top of this menu then says so.");

            AddToggle(ref y, "Use " + kindName + " now", () => Materials.Now == material, v =>
                {
                    if (v)
                    {
                        // Picked by hand: it stays, whatever the temperature says.
                        WeatherState.Type = material.Number;
                        WeatherState.TypeAuto = false;
                    }
                    else if (Materials.Now == material && material.ByTemperature)
                    {
                        WeatherState.TypeAuto = true;       // handed back to the temperature
                    }
                    else if (Materials.Now == material)
                    {
                        WeatherState.Type = Materials.Usual.Number;
                        WeatherState.TypeAuto = true;
                    }
                },
                "Whether " + kindName + " is the material in use just now: what is falling and building up on surfaces. Turn it on to make it so by hand, whatever the temperature is; that turns \"Rain or snow by temperature\" off, so it stays. Turn it off to hand the choice back to the temperature. This page can be opened and its settings changed whichever material is in use.");
            AddToggle(ref y, "Rain or snow by temperature", () => WeatherState.TypeAuto, v => WeatherState.TypeAuto = v,
                "What falls goes by how cold the ground is where you are, as the weather model has it (latitude, height, the kind of ground, and the sun's heating by day): snow at freezing or under, rain where it is warmer, changing over a little either side of freezing so it does not flick back and forth. Needs \"Model drives the weather here\" on. Dust is left alone when picked. Off, the material is the one switched on by hand above, on its own page.");

            AddSection(ref y, material.BuildUpHeading);
            AddSlider(ref y, "Build time (s)", 2f, 300f, 0, () => WeatherState.BuildOf(material), v => WeatherState.BuildSeconds = v, 59.3357f,
                new AutoSwitch(() => WeatherState.BuildAuto, v => WeatherState.BuildAuto = v),
                "Seconds for a surface facing straight into a full-strength fall to become fully covered. Lighter falls take longer in proportion, so how fast anything is covered already follows how hard it is coming down. On auto this is 20 seconds for rain and snow (a downpour soaks a bare surface in about that) and a minute for dust. Off auto it is what you set, for all three.");
            if (rain)
            {
                AddSubtitle(ref y, "Wet surfaces");
                AddSlider(ref y, "Wet sheen", 0f, 1f, 2, () => WeatherState.WetSheen, v => WeatherState.WetSheen = v, 0.3551f, null,
                    "How glossy wet ground and wet surfaces get, short of standing water. Low is a damp sheen: wet rock and earth go dark and only dully catch the sky. High is close to a mirror. It is the puddles that are meant to mirror the sky; this is everything else that is wet. Drops on the ground are no glossier than this either (on grids and glass they are as glossy as water).");
                AddSlider(ref y, "Wet ground shines out to (m)", 0f, 5000f, 0, () => WeatherState.WetShineFar, v => WeatherState.WetShineFar = v, 600f, null,
                    "Wet ground is dark from any distance, but it only shines close to: from far off a wet hillside does not glint. This is how far off the sheen on wet ground is gone; it is all there out to half of this. Ships and other grids are not affected. At 0 wet ground has its sheen at any distance.");
                AddSlider(ref y, "Reflection in wet surfaces", 0f, 8f, 2, () => WeatherState.SkyMirrorDull, v => WeatherState.SkyMirrorDull = v, 2.5797f, null,
                    "How bright the sky is mirrored in surfaces that are not standing water: wet rock and earth, paint, worn metal. Each shows it blurred by its own roughness. A scale on what the sky gives. Needs Sky light on the world above 0 (Atmosphere page).");

                AddSubtitle(ref y, "Puddles");
                AddSlider(ref y, "Puddles form at", 0f, 3f, 2, () => WeatherState.Puddles, v => WeatherState.Puddles = v, 1f, null,
                    "How soon puddles come as a surface wets. At 1 they grow in step with the wetting, the first hollows filling early and the last when it is soaked. Higher, and they are all there while the surface is still only damp; lower, and only a soaked surface has many. At 0 there are none. Flat ground, and the level decks and roofs of grids (a face within a few degrees of level: a base not set dead level still counts).");
                AddSlider(ref y, "Puddle coverage", 0f, 1f, 2, () => WeatherState.PuddleCover, v => WeatherState.PuddleCover = v, 0.4287f, null,
                    "How much of a flat surface is under puddles once it is as wet as it gets. Low: a few separate pools in the deepest hollows. High: most of it under water, with islands left.");
                AddSlider(ref y, "Puddle size", 0.1f, 20f, 2, () => WeatherState.PuddleSize, v => WeatherState.PuddleSize = v, 4.119f, null,
                    "How big the hollows are that puddles stand in. At 1 they are some three metres across with smaller ones among them; higher gives broad pools, lower many small ones. Coverage stays as set: the same share of the surface, in larger or smaller pieces.");
                AddSlider(ref y, "Puddle reflection brightness", 0f, 100f, 1, () => WeatherState.SkyMirror, v => WeatherState.SkyMirror = v, 22.4427f, null,
                    "How bright the sky is mirrored in standing water (and anything else as glossy: drops on glass, polished metal). A scale on what the sky gives, which is itself scaled by Sky light on the world (Atmosphere page): with that at 0.02, about 50 here is the sky at its true brightness. Needs Sky light on the world above 0.");
                AddSlider(ref y, "Puddle reflection sharpness", 0.1f, 8f, 2, () => WeatherState.SkyMirrorSharp, v => WeatherState.SkyMirrorSharp = v, 1.0985f, null,
                    "How sharp the sky is in standing water. Where what is mirrored is on the screen it is taken from the finished picture itself, as sharp as the sky is drawn; where it is off the screen (looking steeply down, the sky mirrored is overhead), from a coarse picture of the whole sky, where a cloud's shape shows and its fine edges do not. Lower blurs it.");
            }

            AddSlider(ref y, "Fade time (s)", 2f, 900f, 0, () => WeatherState.FadeOf(material), v => WeatherState.FadeSeconds = v, 120f,
                new AutoSwitch(() => WeatherState.FadeAuto, v => WeatherState.FadeAuto = v),
                "Seconds for a fully covered surface to clear once nothing new arrives on it. On auto it goes by the weather: about a quarter of an hour in still air under an overcast sky, sooner the more wind there is and the more sun gets through, down to about five minutes in a stiff breeze under a clear sky. Snow goes by how warm it is where you are: never sooner than that, and not for hours in the frost. Wet, snow and dust each go in their own time, whichever of them is falling, so snow on a ship is still snow when it turns to rain. Off auto it is what you set, for all three.");

            if (!rain)
            {
                AddSlider(ref y, "Washed off by rain", 0f, 5f, 2, () => WeatherState.RainWashes, v => WeatherState.RainWashes = v, 1f, null,
                    "How fast rain takes snow and dust off the ground and off the ships, blocks and people it lands on. At 1 snow goes twice as fast as the same rain wets a bare surface (some ten seconds in the heaviest downpour, minutes in a drizzle) and dust as fast as it wets. It goes first from the sides the rain lands on, in shrinking patches, and then, some ten times slower, from the others, with the water that runs on over them; what is under it is wet. Higher is faster; at 0 rain takes nothing off, and snow goes only by melting.");
            }

            if (kind == KindSnow)
            {
                AddSlider(ref y, "Snow brightness on the ground", 0.6f, 8f, 2, () => WeatherState.SnowBright, v => WeatherState.SnowBright = v, 8f, null,
                    "How bright snow on terrain is: the planet's own snow and ice (the game's, which is a dull light grey) and the snow this lays over the ground, together. 1 is the game's own colour. Up to about 2.2 it goes into the colour of the snow, which by then is pure white. Past that the snow is lit brighter than white: at 4.4, twice as bright as a white surface in the same light, at 8 over three and a half times. Only pale, colourless ground counts as snow: rock, sand and grass are left alone. (Past 2.2 anything else that is pure white with no colour is brightened with it, white-painted blocks among them. And that part needs Sky light on the world above 0, on the Atmosphere page.) Needs the Shaders button (or a restart) once after it was changed.");
            }

            // (A material's own rows that the table lays out: Materials.cs, MaterialRows.cs.)
            Rows(ref y, material, MenuPage.Surface);

            // The snow page's own: what the cold and the snow put on the visor. Up here, near the top of the page, and not down
            // among the helmet's general settings where they were.
            if (kind == KindSnow)
            {
                AddSection(ref y, "Visor: frost");
                AddSlider(ref y, "Frost amount", 0f, 2f, 2, () => WeatherState.VisorIce, v => WeatherState.VisorIce = v, 1.2904f, null,
                    "Ice growing over the visor in the cold: from the rim in towards the middle, in feathered crystals, the world seen through it as through frosted glass. How far it grows goes by how hard the frost is (none at freezing, all it can at twelve degrees of it) and by how much water there is in the air to make it of (a quarter in the driest air, all of it in air holding all it can, more again while snow falls on you). None in a sealed room or a closed cockpit with air in it. With no air at all there is still your breath, freezing on the cold visor: a light frost round the rim. This is a scale on all of that: 1 as worked out, 2 twice as far, 0 none. Water running on the visor clears it where it runs.");
                AddSlider(ref y, "Frost build time (s)", 2f, 600f, 0, () => WeatherState.VisorIceSeconds, v => WeatherState.VisorIceSeconds = v, 60f, null,
                    "Seconds for the ice to grow from nothing to covering all of the visor it can. It melts off in under half that when you come into the warm.");
                AddDropdown(ref y, "Kind of frost", new[] { "By the conditions", "Ferns only", "Plates only", "Rime only" },
                    () => WeatherState.IceKind, choice => WeatherState.IceKind = choice,
                    "What the ice is made of. It is all worked out, not drawn from pictures, and no two growths are alike. Ferns: crystals that start at scattered points and grow in six arms with side branches, in hard frost and still, fairly dry air; in a wind they turn to face it and grow longest into it. Plates: flat-faced sheets with sharp edges, each tilted its own way, which is a film of water frozen: within a few degrees of freezing. Rime: a fine even roughness lying in patches, from damp air and from wind. By the conditions: each in the share that the cold, the damp and the wind where you are give. The others are for looking at one kind alone.");
                AddSlider(ref y, "Frost opacity", 0f, 1.5f, 2, () => WeatherState.IceOpacity, v => WeatherState.IceOpacity = v, 0.7962f, null,
                    "How much ice clouds and whitens what is seen through it: the rime most, the crystals a little with their own thickness. At 0 ice is perfectly clear and shows only by how it bends the view.");
                AddSlider(ref y, "Frost distortion", 0f, 5f, 2, () => WeatherState.IceDistortion, v => WeatherState.IceDistortion = v, 1f, null,
                    "How far ice bends the view behind it. The ice is a relief, as water on glass is: every arm of a crystal, every tilted plate and every grain of rime is a small lens, and what is seen through it is shifted by its slope. 0 turns the bending off and leaves only the clouding.");
                AddSlider(ref y, "Crystal size", 0.25f, 4f, 2, () => WeatherState.IceCrystal, v => WeatherState.IceCrystal = v, 1f, null,
                    "How big the crystals are, and how far apart they start. 1 is about a centimetre and a half from one to the next on the visor: small, a few dozen pixels. Smaller is a fine close frost; 4 or so is a few large ferns or plates. The patches the ice takes in stay the size they are.");
                AddSlider(ref y, "Rime patches", 0f, 2f, 2, () => WeatherState.IcePatches, v => WeatherState.IcePatches = v, 1f, null,
                    "How much of the fine rime there is: the patches where the view is clouded as through frosted glass, between and over the crystals. A scale on what the damp and the wind give. 0: crystals only, on clear glass.");

                AddSection(ref y, "Visor: snowflakes");
                AddSlider(ref y, "Snowflake build rate", 0f, 3f, 2, () => WeatherState.VisorSnow, v => WeatherState.VisorSnow = v, 3f, null,
                    "Snow landing on the visor, kept flake by flake. Each flake that hits and sticks leaves its own lump of snow where it landed; lumps lie on one another, and snow catches snow far more readily than bare glass does, so it gathers into clumps with clear glass between. A clump thickens as more lands on it, and the thicker it is the less light comes through: white at first, then grey, then dark. It all melts a little all the time, thin edges first. How many land goes by how hard it is snowing where you are, how hard the wind (or your own speed) drives it at you, the snow blowing along the ground when you stand in it, and which way each part of the visor faces: most on the side the snow comes at, little on the side turned from it. None under cover or indoors. This is a scale on how many land: 1 usual, 0 none.");
                AddSlider(ref y, "Snowflake density", 0.3f, 3f, 2, () => WeatherState.VisorSnowDeep, v => WeatherState.VisorSnowDeep = v, 2.1964f, null,
                    "How thickly each flake lies where it lands. Higher, and a few flakes on one another are already a solid clump that stops the light: the visor blocks up sooner, and what is on it lasts longer before it has melted. Lower, and each is a thin smear and it takes many to make a clump. (How many land is the build rate, above; how long one lasts, the melt time, below.)");
                AddSlider(ref y, "Snowflake size", 0.3f, 4f, 2, () => WeatherState.VisorSnowSize, v => WeatherState.VisorSnowSize = v, 0.5711f, null,
                    "How big the lump is that each flake leaves on the visor. At 1, some five to ten millimetres across on the glass.");
                AddSlider(ref y, "Snowflake sharpness", 0f, 1f, 2, () => WeatherState.VisorSnowSharp, v => WeatherState.VisorSnowSharp = v, 1f, null,
                    "How much of the snow on the visor is solid, and how crisp its edge is. At 0 it is all soft: smears that only blur the view behind them, with no shape. Higher, the snow turns white and solid further and further out towards its edge, and the edge sharpens: at 1 it is white right up to a thin blurred rim. The white is lit by what is behind it, through it: bright against the sky, dull against dark ground or in shadow, and darker the thicker the snow.");
                AddSlider(ref y, "Snowflake melt time (s)", 2f, 600f, 0, () => WeatherState.VisorSnowMelt, v => WeatherState.VisorSnowMelt = v, 600f, null,
                    "About how long a single flake lasts on the visor before it has melted, at freezing. It always melts in the end, the visor being warm from inside: in hard frost it takes up to four times as long, and above freezing a fraction of the time. A clump several flakes deep lasts that many times longer.");
            }

            float windBar = y + SectionGap;
            AddSection(ref y, "Wind");
            WsButton fromView = SmallButton(new Vector2(ButtonX - 0.012f, windBar), "Set the direction so the wind blows the way you are looking.", 0.10f);
            fromView.Caption = "FROM VIEW";
            fromView.Plain = true;
            fromView.ButtonClicked += b =>
            {
                Diag.Mark("menu: FROM VIEW");
                if (!WeatherState.SetWindFromCamera())
                    Notify("No camera yet.");
            };
            Add(fromView);

            AddSlider(ref y, "Direction (deg)", 0f, 360f, 0,
                () => WeatherState.WindDirectionAuto ? WeatherState.WindAngleNow : WeatherState.WindAngle,
                v => WeatherState.WindAngle = v, 232.4999f,
                new AutoSwitch(() => WeatherState.WindDirectionAuto, v => WeatherState.WindDirectionAuto = v),
                "Heading the wind blows towards, turned around the up axis. With AUTO on it follows the game's weather and the slider is locked.");
            AddSlider(ref y, "Speed (m/s)", 0f, 40f, 1,
                () => WeatherState.WindSpeedAuto ? WeatherState.WindSpeedNow : WeatherState.WindSpeed,
                v => WeatherState.WindSpeed = v, 19.8693f,
                new AutoSwitch(() => WeatherState.WindSpeedAuto, v => WeatherState.WindSpeedAuto = v),
                "Wind speed. Faster wind tilts the fall further and plasters the windward side sooner. With AUTO on it follows the game's weather and the slider is locked.");
            AddSlider(ref y, "Fall speed (m/s)", 0f, 12f, 1,
                () => WeatherState.FallSpeedAuto ? WeatherState.AutoFallSpeed(material.Number, WeatherState.Gravity, WeatherState.AirDensity) : WeatherState.FallSpeed,
                v => WeatherState.FallSpeed = v, 3.0065f,
                new AutoSwitch(() => WeatherState.FallSpeedAuto, v => WeatherState.FallSpeedAuto = v),
                "How fast the material falls in still air. Against the wind speed this sets how steeply it comes in. With AUTO on it is worked out from the material (snow about 1.5 m/s on Earth, dust 0.5, rain 7), this planet's gravity and its air density, and the slider is locked.");

            if (rain)
            {
                AddSlider(ref y, "Peak wind (m/s)", 10f, 100f, 0, () => WeatherState.RainPeakWind, v => WeatherState.RainPeakWind = v, 100f, null,
                    "The air speed across a surface at which rain on it reaches its peak movement, with the surface fully streaked. From still air up to this speed drops go smoothly from sitting, to running, to streaks. Lower it and all of that happens at lower speeds.");

                AddSection(ref y, "Rain: drops");
                AddSlider(ref y, "Drop size", 0.4f, 3f, 2, () => WeatherState.RainDropSize, v => WeatherState.RainDropSize = v, 0.5816f, null,
                    "Size of every drop. 1 is normal. There are no kinds of drop: each lands small, swells, and its size decides how it moves.");
                AddSlider(ref y, "Size spread", 0f, 2f, 2, () => WeatherState.RainSpread, v => WeatherState.RainSpread = v, 0.4583f, null,
                    "How far apart the smallest and largest drops are. Drops grow by swelling and by absorbing one another; this sets how big they may get. 0 keeps all drops much alike (up to 3 mm); 2 lets running drops grow to 9 mm. The biggest drops are always the ones that run.");
                AddSlider(ref y, "Small drop grip", 0f, 2f, 2, () => WeatherState.RainSmallGrip, v => WeatherState.RainSmallGrip = v, 1.7247f, null,
                    "How much harder small drops hold on than large ones. Lower it and smaller drops start to run too; at 0 every drop lets go as easily as the largest. Raise it and only the biggest move. 1 is normal.");
                AddSlider(ref y, "Drop friction", 0.25f, 4f, 2, () => WeatherState.RainFriction, v => WeatherState.RainFriction = v, 1.1222f, null,
                    "How strongly a surface holds on to drops, small and large. Higher is stickier: drops run slower at any given wind or slope and need more push to start. Lower lets them slide faster. 1 is normal.");
                AddSlider(ref y, "Drop wander", 0f, 2f, 2, () => WeatherState.RainWander, v => WeatherState.RainWander = v, 0.3835f, null,
                    "How much a running drop's heading drifts from side to side. Each drop drifts by its own amount. 1 is normal; 0 runs them dead straight.");
                AddSlider(ref y, "Trail jaggedness", 0f, 2f, 2, () => WeatherState.RainJag, v => WeatherState.RainJag = v, 0.3426f, null,
                    "How sharply a running drop kinks: it catches every centimetre or so and goes off at a new angle, so its trail is a run of short straight pieces. 0 leaves only the smooth wander.");
                AddSlider(ref y, "Speed variation", 0f, 1.5f, 2, () => WeatherState.RainVary, v => WeatherState.RainVary = v, 1.1005f, null,
                    "How uneven a running drop's speed is: how much drops differ from one another, and how much one drop hangs and surges along its run. 1 is normal; 0 is even.");
                AddSlider(ref y, "Rain rate", 0f, 20f, 2,
                    () => WeatherState.RainDropAmountAuto ? WeatherState.RainDropAmountNow : WeatherState.RainDropAmount,
                    v => WeatherState.RainDropAmount = v, 15f,
                    new AutoSwitch(() => WeatherState.RainDropAmountAuto, v => WeatherState.RainDropAmountAuto = v),
                    "How fast rain lands on a surface: at 1, about 30 new drops a square metre a second in the heaviest rain, and less in proportion as the storm eases. It does not set how many drops there are; that comes out of drops landing, joining, running off and drying. With AUTO on it follows the intensity (15 at full intensity) and the slider is locked.");
                AddSlider(ref y, "Rain on glass", 0f, 1f, 2, () => WeatherState.GlassHand, v => WeatherState.GlassHand = v, 1f,
                    new AutoSwitch(() => WeatherState.GlassAuto, v => WeatherState.GlassAuto = v),
                    "For trying things out: how hard it rains on the glass of windows and canopies. With AUTO on (as it should be for play) it is as hard as it rains where you are: the rain drawn falling from the cloud, worked out for your own place, the same that wets the ground round you. It does not go by the drops seen falling in the air. With AUTO off it is this, 0 to 1 of the heaviest rain, whatever the clouds are doing: set it to 1 to have the glass running with water in a dry sky. A roof still keeps it off. The visor has its own switch.");
                AddSlider(ref y, "Drops on glass (x)", 0f, 10f, 2, () => WeatherState.GlassAmount, v => WeatherState.GlassAmount = v, 1f, null,
                    "How many drops land on glass for the same rain: a scale on what the rain gives. 1 is as it always was; 2 is twice as many drops landing in the same shower, 0 none. It works on top of Rain rate and of Rain on glass above, by hand or on AUTO.");

                AddSlider(ref y, "Spray share", 0f, 1f, 2, () => WeatherState.RainLee, v => WeatherState.RainLee = v, 0.1856f, null,
                    "Rain lands on a surface by its angle to the rain's own direction (wind and fall together): all of it square on, none where the rain runs parallel to the surface or it faces away. This is the share that gets round anyway as fine spray: most to surfaces side-on to the rain, least to ones facing straight away. It lands as small drops that gather and run by the same rules, only later and less often. 0 leaves sheltered faces dry.");

                AddSection(ref y, "Rain: glass");
                AddSlider(ref y, "Distortion", 0f, 3f, 2, () => WeatherState.RainBend, v => WeatherState.RainBend = v, 1.139f, null,
                    "Master control: how far water on glass bends the view, applied equally to drops, trails, frost and warble. It does not change how much of each there is; the sliders below do that. 1 is normal; 0 turns all bending off.");
                AddSlider(ref y, "Lamp glints", 0f, 5f, 2, () => WeatherState.RainGlint, v => WeatherState.RainGlint = v, 5f, null,
                    "How strongly drops on glass catch your suit light and the lighting blocks close by (up to seven, within 25 m). A drop shows a lamp the way it shows the world behind the pane, bent by the same Distortion; a lamp on your side is seen at its reflection in the pane. Within about 8 m. There are no shadows in it: a lamp behind a wall still glints. 0 turns it off.");
                AddSlider(ref y, "Glass mist", 0f, 1f, 2, () => WeatherState.RainMist, v => WeatherState.RainMist = v, 0.6574f, null,
                    "How fogged a wet pane is between the drops. Mist dims and blurs the view; drops, their trails and the paths they have just swept are clear windows through it. 0 turns it off.");
                AddSlider(ref y, "Glass frost", 0f, 1f, 2, () => WeatherState.RainFrost, v => WeatherState.RainFrost = v, 0.1346f, null,
                    "Fine, rough grain over a pane in the rain, like frosted glass. This is its full strength. It builds up gradually as rain lands, is stripped off by fast air, and has to build up again afterwards; it drifts slowly the way the drops go. Drops and the paths they have just swept are clear of it. 0 turns it off.");
                AddSlider(ref y, "Frost and mist build time (s)", 1f, 15f, 1, () => WeatherState.RainFrostSeconds, v => WeatherState.RainFrostSeconds = v, 9.4892f, null,
                    "Seconds for frost and mist to gather on glass, in the heaviest rain: when the rain starts, after wind has stripped the frost, and where drops have wiped paths through them. Lighter rain takes longer in proportion.");
                AddSlider(ref y, "Frost wind hold", 0.25f, 6f, 2, () => WeatherState.RainFrostHold, v => WeatherState.RainFrostHold = v, 3.948f, null,
                    "How well frost holds against wind. The air speed needed to strip it is multiplied by this: at 2 it survives twice the wind it does at 1, at 0.5 half. It comes off the same way, only later or sooner. 1 is normal.");
            }

            // The visor is there whatever the weather; only what lands on it depends on the material.
            AddSection(ref y, "Helmet visor");
            AddToggle(ref y, "Helmet visor", () => WeatherState.RainVisor, v => WeatherState.RainVisor = v,
                "In first person with the helmet closed, you look out through a visor: its frame around the edge of the view, grime on the glass, glare from bright lights, your breath fogging it, and whatever the weather puts on it. The game draws no visor of its own in first person. Off: none of it.");
            AddSlider(ref y, "Visor frame and tint", 0f, 1.5f, 2, () => WeatherState.VisorFrame, v => WeatherState.VisorFrame = v, 0.6216f, null,
                "How strongly the visor itself shows: the helmet's frame darkening the edge of the view, a faint cool tint, and a slight bending of the view towards the edge. The frame shifts with your head. 0 leaves the view clear to the corners.");
            string[] dirtFiles = Visor.DirtNames();
            var dirtNames = new string[dirtFiles.Length + 1];
            dirtNames[0] = "Built-in pattern";
            for (int i = 0; i < dirtFiles.Length; i++)
                dirtNames[i + 1] = System.IO.Path.GetFileNameWithoutExtension(dirtFiles[i]);
            AddDropdown(ref y, "Lens dirt", dirtNames,
                () =>
                {
                    int at = Array.FindIndex(dirtFiles, f => string.Equals(f, WeatherState.VisorDirt, StringComparison.OrdinalIgnoreCase));
                    return at + 1;
                },
                choice => WeatherState.VisorDirt = choice <= 0 || choice > dirtFiles.Length ? "" : dirtFiles[choice - 1],
                "The picture the visor's grime is drawn from. Its brightness is taken as how thick the dirt is and its colour tints the glow. Any .png, .jpg or .bmp put in the LensDirt folder beside the plugin's settings shows here the next time the menu opens. 'Built-in pattern' uses none.");
            AddSlider(ref y, "Visor grime", 0f, 2f, 2, () => WeatherState.VisorGrime, v => WeatherState.VisorGrime = v, 1.4619f, null,
                "Dust on the outside of the visor, drawn from the lens dirt picture chosen above. It does not blur the view: it catches light, so a bright point on or behind it (a drop with a lamp in it, a lamp itself) blooms on the dust around it, in the dust's own shape and colour. It settles over a few minutes; running drops cut clean paths through it and steady rain washes most of it off. 0 keeps the visor clean.");
            AddSlider(ref y, "Visor focus blur", 0f, 5f, 2, () => WeatherState.VisorFocus, v => WeatherState.VisorFocus = v, 0.2439f, null,
                "How far out of focus the visor is. Your eye is set on the world, far off, and the visor is a hand's width away, so what is on it blurs: drops lose their edges, dust swells into soft discs, a lit drop spreads into a disc of light. Only what the visor adds is blurred (water, grime and scratches alike); the world stays sharp, and so does the frame. 0 is off.");
            AddSlider(ref y, "Visor shake in wind", 0f, 4f, 2, () => WeatherState.VisorShake, v => WeatherState.VisorShake = v, 1.7556f, null,
                "A very slight, quick trembling of the whole visor (drops, grime, scratches and frame together) when air is rushing past the helmet: in a strong gust of wind, and when you are flying fast through the air. It goes by the speed of the air past you (the wind with its gusts, less your own speed) and by how much air there is: nothing in a light wind, in still air at walking pace, or in vacuum. 0 turns it off.");
            AddSlider(ref y, "Visor colour fringe", 0f, 3f, 2, () => WeatherState.VisorFringe, v => WeatherState.VisorFringe = v, 0.2076f, null,
                "Colour fringing: the visor bends red, green and blue by slightly different amounts, so the edges of things split into colours, more towards the edge of the view. It is the visor's own and only shows with the visor down. 0 turns it off.");
            AddSlider(ref y, "Visor scratches", 0f, 3f, 2, () => WeatherState.VisorGlare, v => WeatherState.VisorGlare = v, 0.177f, null,
                "Fine scratches in the visor, running every way. They only show where they catch light: a scratch throws light sideways across itself, so around a bright source the scratches that run round it light up as arcs, and shift as your head moves. 0 turns them off.");
            AddSlider(ref y, "Visor breath mist", 0f, 6f, 2, () => WeatherState.VisorBreathAuto ? WeatherState.VisorBreathNow : WeatherState.VisorBreath, v => WeatherState.VisorBreath = v, 2f,
                new AutoSwitch(() => WeatherState.VisorBreathAuto, v => WeatherState.VisorBreathAuto = v),
                "How heavily your breath mists the visor at each breath out, clearing again in a couple of seconds. It is the same mist the rain makes, so drops cut clear paths through it. On auto it goes by how damp the air is where you are, as the weather model has it: slight in dry air, heavy in air that is holding nearly all the water it can, and heavier again while it rains. Off auto it is what you set, up to 6 (it was 2 at the most). Running and sprinting make the breaths quicker and heavier either way.");
            AddSlider(ref y, "Breath mist reach", 0f, 1f, 2, () => WeatherState.VisorBreathSpread, v => WeatherState.VisorBreathSpread = v, 0f, null,
                "How much of the visor your breath mists. At 0 only a patch low down in front of the mouth. Higher, the patch spreads up and out from there. At 1 the whole visor mists over.");
            AddSlider(ref y, "Visor scale", 0.55f, 3f, 2, () => WeatherState.RainVisorScale, v => WeatherState.RainVisorScale = v, 0.9097f, null,
                "How large everything on the visor is seen: drops, trails, grime and the gaps between them together. Below 1 everything is smaller and more of it is in view; above 1 larger and less. It is the visor moved further from or nearer to the eye; nothing about how the drops behave changes. 1 is normal.");
            AddSlider(ref y, "Visor head bob", 0f, 2f, 2, () => WeatherState.RainVisorBob, v => WeatherState.RainVisorBob = v, 0.4448f, null,
                "How much the visor shifts as your head moves inside the helmet, in all three directions. G-force throws the head the other way to any change of speed, yours or your ship's: land hard and the visor seems to rise. Each footfall knocks it down, a little forward and to one side (harder and quicker at a run or a sprint, no two alike). Forward and back show as the water growing and shrinking. Each knock dies away in a few swings. At 1 a sprint moves it about 5% of the visor; 0 turns it off.");
            AddSlider(ref y, "Rain and snow on the visor", 0f, 1f, 2, () => WeatherState.VisorHand, v => WeatherState.VisorHand = v, 1f,
                new AutoSwitch(() => WeatherState.VisorAuto, v => WeatherState.VisorAuto = v),
                "For trying things out: how hard it rains or snows on the visor. With AUTO on (as it should be for play) it is as hard as it falls where you are, the same rain or snow that lands on the glass round you. With AUTO off it is this, 0 to 1 of the heaviest, whatever the clouds are doing: set it to 1 to have the visor run with water, or plaster over with flakes, under a dry sky. Rain or snow goes by what is falling (or picked) just now; a roof or a closed cockpit still keeps it off. How much lands for it is Visor rain amount and Snowflake build rate.");

            if (rain)
            {
                AddSection(ref y, "Rain: on the visor");
                AddSlider(ref y, "Visor rain amount", 0f, 5f, 2, () => WeatherState.RainVisorAmount, v => WeatherState.RainVisorAmount = v, 5f, null,
                    "How much rain the visor gets, against everything else. It multiplies the rain landing on the visor; below 1 it also thins the visor's mist and frost. Every other rain setting applies to the visor as it is. Under a roof or in a closed cockpit nothing new lands; the water is kept while the visor is up. 1 is normal; 0 is none.");
                AddSlider(ref y, "Visor distortion", 0f, 20f, 1, () => WeatherState.RainVisorBend, v => WeatherState.RainVisorBend = v, 9.5948f, null,
                    "How far water on the visor bends the view: drops, trails and frost. The visor's own control; the Distortion slider above is for glass panes only. 1 is normal; 0 turns the bending off. High values make each drop take in the world from far to one side, so a bright light shows in drops across much of the view.");
            }

            AddSection(ref y, "Surfaces");
            if (rain)
            {
                AddToggle(ref y, "Detailed surfaces", () => WeatherState.RainDetailedSurfaces, v => WeatherState.RainDetailedSurfaces = v,
                    "Read which way nearby surfaces really face from the block models, so drops on slanted glass run down the slope and are pushed up it by a head wind. Off: surfaces are taken to face along the grid's axes, except the one pane you are looking at. The status text shows what it costs.");
                AddToggle(ref y, "Drops on glass only", () => WeatherState.RainGlassOnly, v => WeatherState.RainGlassOnly = v,
                    "Draw rain drops on glass only. Metal and other surfaces keep the wet look but skip the drops, which costs less. The drops are still simulated everywhere near you; this only saves the drawing.");
            }

            AddToggle(ref y, "Keep sealed rooms clear", () => WeatherState.ShelterEnabled, v => WeatherState.ShelterEnabled = v,
                "Surfaces inside rooms the outside air cannot reach collect nothing.");
            AddToggle(ref y, "Roofs keep the weather off", () => WeatherState.RoofShelter, v => WeatherState.RoofShelter = v,
                "Anything with a block somewhere above it collects nothing, whether or not the room is airtight. Needs 'Keep sealed rooms clear' on. Off: only rooms the game counts as airtight are kept clear. A change shows after the room maps are next worked out, within a few seconds.");
            AddToggle(ref y, "Terrain collects too", () => WeatherState.TerrainEnabled, v => WeatherState.TerrainEnabled = v,
                "Draw the layer on planet and asteroid terrain as well as on grids.");
        }

        // Everything under WEATHER SYSTEMS. Clouds and storm systems will be set up here.
        private void WeatherPage(ref float y)
        {
            AddSection(ref y, "The weather now");
            AddWeatherNow(ref y);

            // The controls. Each multiplies one thing the weather does by itself, and its help says what is to be seen of it. (The numbers in them are of the game's 60 km planets, measured: tools\controls-check.ps1.)
            AddSubtitle(ref y, "The weather as a whole");
            AddSlider(ref y, "Moisture (x)", 0f, 3f, 2, () => WeatherState.ModelMoisture, v => WeatherState.ModelMoisture = v, 1f, null,
                "How much water there is in the air, and so how much cloud, rain and drizzle. At 1, as it is in truth, about a fifth of one of the game's own planets has a clear sky at any time, and the rest has heaps, sheets and some rain. Lower is fair weather: at 0.5 it is clear nearly everywhere, nearly always, and at 0 there is never a cloud. Higher is grey weather: at 2 the sky is closed nearly everywhere, it drizzles over nearly half of the planet, and rain that goes on for hours is twice as common. Like most of these it works on what the weather carries along, the water in the air, which takes hours to come round by itself. So a few seconds after you let go of it, the weather is worked out again as it would be had the slider stood there for the last few hours, and the sky goes over to that in about two seconds: the same clouds grow or shrink where they are, and some are born or die. (On a planet many times as large as the game's own it is only the last part of that, and the rest comes in the weather's own time.)");
            AddSlider(ref y, "Rain and snow (x)", 0f, 3f, 2, () => WeatherState.ModelRain, v => WeatherState.ModelRain = v, 1f, null,
                "How hard it rains and snows. At 0 the same clouds go over, but nothing falls from them. At 0.5 it falls half as hard, at 2 twice as hard: light rain becomes a downpour. Showers are somewhat fewer when they are heavier, since each one cools the air that would feed the next.");
            AddSlider(ref y, "Wind (x)", 0f, 3f, 2, () => WeatherState.ModelWind, v => WeatherState.ModelWind = v, 1f, null,
                "How hard it blows, on the ground and up where the clouds are, and so how fast they go over you. At 1 most places have a light or moderate wind, and the great storms a gale. At 0 the air stands still everywhere, clouds stay where they grow, and hardly anything falls from them. At 2 it all blows twice as hard, there is always a gale somewhere, and rain that goes on for hours is about four times as common, since fronts run together harder.");
            AddSlider(ref y, "Sun's heat (x)", 0f, 3f, 2, () => WeatherState.ModelHeat, v => WeatherState.ModelHeat = v, 1f, null,
                "How much the sun warms the planet. At 1 the game's own planets have 12 degrees on the average. At 0.5 it is 3 below freezing: most of what falls is snow, great storms are few, and a shower is hardly ever seen. At 0 it is an ice planet at 18 below, without a single shower or great storm, and clear over a third of it. At 2 it is a hothouse of over 40 degrees, with twice as many great storms, more than three times the steady rain, and many times the showers and the thunder. Like Moisture, it shows a few seconds after you let go of it: the weather is worked out again as if the slider had stood there for the last few hours. (Left at a new value for many hours more, the planet goes on warming or cooling a little.)");
            AddSlider(ref y, "High cloud (x)", 0f, 3f, 2, () => WeatherState.ModelHigh, v => WeatherState.ModelHigh = v, 1f, null,
                "The thin white sheets and streaks of ice cloud, high over all the other cloud. At 0 there are none, and the sky between the heaps is always open. At 2 there are twice as many, and the sun is often behind a veil. They change little else.");
            AddSlider(ref y, "Dust storms (x)", 0f, 3f, 2, () => WeatherState.ModelDust, v => WeatherState.ModelDust = v, 1f, null,
                "How much dust a strong wind lifts from dry, bare ground. At 0 it lifts none. At 2 it lifts twice as much, a dust storm is twice as thick, and more of it comes to lie on the ground round about. Green and wet country has none at any setting. (Dust in the air is not drawn yet: so far you see what it leaves on the ground, and it is told in the words above and shown on the planet by Show, under Air: dust.)");
            AddSlider(ref y, "Planet's spin (x)", 0f, 3f, 2, () => WeatherState.ModelSpin, v => WeatherState.ModelSpin = v, 1f, null,
                "How fast the planet goes round, as the wind feels it: the spin is what bends the wind into belts round the planet and into wheels round the lows. It is the mildest of these: between 0.5 and 2 there is little to see but that the lows are fewer, and blow less hard, when it is higher. At 0 the wind goes straight from the cold country to the warm, half as hard again, and where the two meet there is far more steady rain, and many times the showers and thunderstorms.");

            AddSubtitle(ref y, "Heaps, showers and thunderstorms");
            AddSlider(ref y, "Rising air (x)", 0f, 3f, 2, () => WeatherState.ModelRising, v => WeatherState.ModelRising = v, 1f, null,
                "How readily air goes up over warm ground: that is what makes heaps of cloud, and showers out of the tallest. At 0 there are no heaps and no showers at all, and what cloud there is lies in flat sheets. At 0.5 there are less than half the showers. At 2 there are about half as many showers and thunderstorms again.");
            AddSlider(ref y, "Thunderstorms (x)", 0f, 3f, 2, () => WeatherState.ModelInstability, v => WeatherState.ModelInstability = v, 1f, null,
                "How readily a heap of cloud grows on into a shower, and a shower into a thunderstorm. At 0 there is as good as no thunder, and a shower only where a cold front throws the heaps up. At 0.5 there are about half the showers, and half the thunder. At 2 there are more showers, and more of them grow into thunderstorms.");
            AddSlider(ref y, "Lid on the heaps (x)", 0f, 3f, 2, () => WeatherState.ModelLid, v => WeatherState.ModelLid = v, 1f, null,
                "Most days a layer of warm air lies over the heaps like a lid, and keeps them low until the ground is at its warmest, or until a front throws them up: that is why thunderstorms are not seen every day. At 0 there is no lid: heaps shoot up at any hour, and there are ten times as many showers and thunderstorms or more. Nearly all of that comes between 0.5 and 0. Over 1 there are only somewhat fewer showers, since at 1 it holds nearly all it can.");
            AddSlider(ref y, "Cell size (x)", 0.25f, 3f, 2, () => WeatherState.WxCellSize, v => WeatherState.WxCellSize = v, 1f, null,
                "How far apart the heaps of cloud stand, and so how wide a single cloud can get, as a multiple of what is real for the depth of the planet's weather: at 1 small heaps are about 900 m apart, middling ones 2.5 km and great ones 6 km on a 60 km planet. Moving it puts other clouds in the sky at once.");
            AddSlider(ref y, "Cell life (x)", 0.1f, 4f, 2, () => WeatherState.WxCellLife, v => WeatherState.WxCellLife = v, 1f, null,
                "How long a single cloud lives, as a multiple of what is real: at 1 a small heap is there for a quarter of an hour, a middling one for half an hour and a great one for an hour of the planet's own time, which the Time speed below makes shorter for you. Moving it puts other clouds in the sky at once.");

            AddSubtitle(ref y, "Lows, the great storms");
            AddSlider(ref y, "How many lows (x)", 0f, 3f, 2, () => WeatherState.ModelLowsLikely, v => WeatherState.ModelLowsLikely = v, 1f, null,
                "A low is one of the great storms that wander over the planet: a wheel of cloud with rain that goes on for hours, and a strong wind round its middle. At 1 the game's own planets have about 25 at a time, and each lives for some three hours of the planet's time. At 0 there are none, and less than half the steady rain. At 0.5 there are half as many. At 2 there are half as many again, with nearly half as much steady rain again: there is not room for twice as many.");
            AddSlider(ref y, "How wide lows are (x)", 0f, 3f, 2, () => WeatherState.ModelLowsSize, v => WeatherState.ModelLowsSize = v, 1f, null,
                "How far round its middle a low reaches. At 1 the wind is strongest about 3 km from the middle of an ordinary one, and its cloud and rain go several times as far out. At 0.5 all of that is half as wide, it is over you and gone in half the time, and there is half the steady rain. At 2 it is twice as wide, with more cloud and more steady rain on the planet, and there is room for fewer: 17 in place of 25. At 0 there are as good as none.");
            AddSlider(ref y, "How strong lows are (x)", 0f, 3f, 2, () => WeatherState.ModelLowsStrength, v => WeatherState.ModelLowsStrength = v, 1f, null,
                "How hard it blows in the lows, and how much cloud and rain they gather. At 1 the strongest reach the wind of a storm, 25 to 30 m/s on the ground. At 0.5 they reach about half of that. At 2 the strongest are hurricanes of 50 m/s, there is always a gale somewhere, and somewhat more steady rain. At 0 they go over without anybody noticing, and there is a third of the steady rain.");

            AddSection(ref y, "Planet weather model");
            AddToggle(ref y, "Weather model", () => WeatherState.SkyModel, v => WeatherState.SkyModel = v,
                "The weather of the whole planet you are at, worked out on threads of its own. Off: it stands still, and none of our sky is drawn: no cloud, no rain and no air. If a part of it stops on an error it says so here: the weather's steps (the weather then stands still as it was) or the weather's cloud (no cloud is drawn). Each is tried again after 5 s, then after 30 s, and after that waits for Retry.", Faults.Model, Faults.ModelSteps, Faults.NewModel, Faults.NewClouds);
            AddToggle(ref y, "Hide the game's own weather", () => WeatherState.HideStock, v => WeatherState.HideStock = v,
                "Puts the game's own cloud layers and its weather out of sight, so the model's layer is the only weather showing. The game's clouds are simply not drawn, and its weather is held at no strength: no fog, rain, sound or lightning from it, and it no longer changes what solar panels and wind turbines get. Nothing is deleted; turn this off and it all comes back.");
            AddToggle(ref y, "Model drives the weather here", () => WeatherState.SkyDrive, v => WeatherState.SkyDrive = v,
                "The model sets the storm strength where you are from the rain on its map: under a raining part of the map the surface effects come on, at the strength the map has, and ease off as it passes. Wind set to auto takes its direction and speed from the model too. The Intensity slider does nothing while this is on; your own setting comes back when it is turned off.");
            AddRatioSlider(ref y, "Time speed (x)", 2000f, () => WeatherState.SkySpeed, v => WeatherState.SkySpeed = v, 1f,
                "How many times as fast as your own time the planet's weather runs. 1 is its normal rate, the pace of real weather; at 120 a minute of yours is two hours of weather. 0 stops it. It is the same on a planet of any size: the winds blow at real speeds everywhere, so on a larger planet a system only takes longer to go round it. Above a few hundred the model cannot keep up on every update and runs as fast as it can.");
            AddSlider(ref y, "Weather depth (x)", 0f, 2f, 2, () => WeatherState.WeatherDepth, v => WeatherState.WeatherDepth = v, 1f, null,
                "How deep the whole of the weather is, as a multiple of what suits the planet. Each planet has a depth of its own, worked out from how far up its air goes, how warm it is and how hard it is pulled: the game's 60 km planets count as 1, a 10 km planet has about a fifth of that, a 1,000 km one three and a half times it. This multiplies that. Higher, and the cloud base, the cloud's depth, the air, the haze, how far apart the towers stand and the sizes of the cloud's shapes all grow together (the finest bumps do not, past their size on a 60 km planet), and cloud and haze get thinner for each metre, so that a whole cloud still hides as much; lower, and they all shrink together. It is never made so deep that the tallest storms would stand above where the game's air ends; on a small planet, and on one with hardly any hills, that can hold it back. At the right: what it comes to with the planet's own. The settings it works on have what they come to written beside them in the same way.");
            AddUsed(y - SliderRow, () => "in all x" + Resolved.Now.Planet.AirDepth.ToString("0.##", CultureInfo.InvariantCulture));
            AddSlider(ref y, "Daily heating", 0f, 3f, 2, () => WeatherState.DailyHeating, v => WeatherState.DailyHeating = v, 1f, null,
                "How much the sun heating the ground counts. The ground warms where the sun stands over it, more on dry ground and much less under cloud, and cools after dark; it follows the sun by a couple of hours of the planet's time. Heated ground sets off rising air over far more of its area, so towers build through the day over sunlit land and die down at night. At 0 the ground is as warm at night as by day, as it was before. 1 is the heating as worked out; higher multiplies the day's part of it, for more and stronger rising over sunlit land. The night is left as it is at 1. Show: Warmth shows the ground as the sun has left it.");
            AddSlider(ref y, "Pressure systems", 0f, 10f, 0, () => WeatherState.SkySystems, v => WeatherState.SkySystems = v, 7f, null,
                "How many slow-moving lows and highs are kept going at once. A low draws air in from all round: it turns the wind round its middle, the air rises slowly over the whole breadth of it and hard in its two arms, and the damp air it gathers turns to cloud: a wide sheet of cloud for a day or two as it passes, with bands of rain in it, even over dry country that makes little cloud of its own. A high is the other way about: sinking air and clear skies. They are not all alike: most are middling, some slight, now and then one is big or fierce; near the equator most are slight patches of gathered cloud that drift west and hardly turn. 0 leaves only the bands of wind, the mountains and the warm wet ground to make weather. With only one or two, a long time can pass before one comes over you.");
            AddDropdown(ref y, "Show", ConditionViews.Names,
                () => WeatherState.SkyShow, choice => WeatherState.SkyShow = choice,
                "What to show on the planet. Cloud is the model's result. The others are its workings, in false colour from blue (low) through green to red (high): what the ground gives it, and the fields it carries; and then, in groups, everything the new clouds, rain and lightning go by. The line below says what the colours stand for.");

            y += 0.004f;
            MyGuiControlLabel model = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            model.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(model);
            // (First the weather in plain words, where the camera is, or that there is no air for any: WeatherWords.cs. Then what the colours on the planet stand for, if any are shown, and the model's own figures. With the new weather the words are up under its switch.)
            _readouts.Add(new ReadoutBinding(model, () => { string legend = ConditionViews.Legend(WeatherState.SkyShow); return WeatherFigures(legend.Length > 0 ? legend + "\n" : legend); }));
            y += 0.17f;
        }

        // Everything under CLOUDS: how the weather model's map is drawn as cloud (Sky.cs).
        private void CloudsPage(ref float y)
        {
            // (The rows of the new weather and those of the old: WsMenuOnly.cs leaves out the ones that do nothing.)
            AddSection(ref y, "Edges of the cloud");
            AddToggle(ref y, "Edges", () => WeatherState.WxEdges, v => WeatherState.WxEdges = v,
                "The one switch for everything that is done to the edges of the cloud. Off: you see the bare shape, as the rising air makes it, smooth, with nothing added to it and nothing taken away. Judge the shapes with this off, and then the edges with it on. The sliders below keep what they are set to.");
            AddToggle(ref y, "Colour each look", () => WeatherState.WxShowLooks, v => WeatherState.WxShowLooks = v,
                "Paints every part of the cloud in the colour of the look its edges have, so that you can see which of the five blocks below to turn to: yellow a grey sheet, green a fair-weather heap, red a tower, light blue ice, violet a cloud that is dying. Where two looks meet the colours run into each other, as the looks do. It shows them with Edges off as well.");
            LookRows(ref y);

            AddSection(ref y, "Light in the cloud");
            AddSlider(ref y, "Cloud thickness to light (x)", 0.1f, 4f, 2, () => WeatherState.WxCloudSolid, v => WeatherState.WxCloudSolid = v, 1f, null,
                "How soon light is lost in cloud, as a multiple of what is real: higher is harder and darker underneath, lower is thin and glowing.");
            AddSlider(ref y, "Brightness (x)", 0f, 4f, 2, () => WeatherState.WxCloudBright, v => WeatherState.WxCloudBright = v, 1f, null,
                "How bright the cloud is, as a multiple of what is real: at 1 its sunlit side is as bright as a white wall that faces the same sun.");
            AddSlider(ref y, "Light from sky and ground (x)", 0f, 2f, 2, () => WeatherState.WxUnderlight, v => WeatherState.WxUnderlight = v, 1f, null,
                "How much light the cloud gets from the sky all round and from the sunlit ground below, as a multiple of what is real. It is what its shaded sides and its underside are lit by.");

            AddSection(ref y, "Where the cloud is");
            AddSlider(ref y, "Lowest cloud base (m)", 50f, 15000f, 0, () => WeatherState.SkyHeight, v => WeatherState.SkyHeight = v, 2000f, null,
                "The lowest the base of any cloud can be, in metres over the planet's low ground. That is where cloud forms in damp air over low country. Everything else only ever puts the base higher than this, and is worked out, not set: drier air has to rise further before it turns to cloud, by 25 m for each per cent short of full its humidity is where it stands (on a 60 km planet; as much less or more as the weather of the planet you are at is shallower or deeper); broad high country lifts the base with it (see Base follows high ground); and where wind is forced up a slope the base lifts to the crest.");
            AddSlider(ref y, "Cloud depth (m)", 300f, 12000f, 0, () => WeatherState.SkyDepth, v => WeatherState.SkyDepth = v, 3500f, null,
                "How far the very tallest cloud can stand above the cloud base: the top of a rain cloud. How much of this other cloud uses is set by the next two.");
            AddSlider(ref y, "Base follows high ground", 0f, 1f, 2, () => WeatherState.BaseFollow, v => WeatherState.BaseFollow = v, 0.6f, null,
                "The level at which air turns to cloud is much the same over a whole region, so the base of the cloud is flat, and a mountain taller than it stands in the cloud. Broad high country raises it, gently. This is how much of the way: at 0 the base is one height everywhere and all high ground is in cloud; at 1 it rises the full height of the land, taken over some tens of kilometres, so only single peaks and ridges reach into it. Apart from this, where the weather model has wind forced up a slope the base lifts to the crest, which is the cloud that forms on and streams off a peak.");
            AddSlider(ref y, "Fair-weather height", 0.05f, 1f, 2, () => WeatherState.CloudShallow, v => WeatherState.CloudShallow = v, 0.3f, null,
                "How tall cloud stands where the weather model has only a little of it, as a share of the cloud depth. At 0.3 fair-weather heaps fill the bottom third. At 1 all cloud is the full depth.");
            AddSlider(ref y, "Top height variation", 0f, 3f, 2, () => WeatherState.TopPuff, v => WeatherState.TopPuff = v, 1f, null,
                "How much the height of the tops of ordinary cloud differs from place to place. At 0 every top is at Fair-weather height. Higher, and the top stands taller in some places and lower in others. It only says where the top is: the cloud there is then cut and eroded by the Regular clouds settings below exactly as the rest of the cloud is, so the rises are heaps of the same cloud and not smooth domes. At 1 the tallest tops stand a little under twice Fair-weather height. It does not change towers or anvils.");
            AddSlider(ref y, "Top height size (m)", 100f, 20000f, 0, () => WeatherState.TopSize, v => WeatherState.TopSize = v, 1500f, null,
                "How wide each rise and dip of the tops is. Small gives many separate heaps close together; large gives broad swells, with the erosion below working on their surface.");
            AddSlider(ref y, "Top erosion", 0f, 4f, 2, () => WeatherState.TopErosion, v => WeatherState.TopErosion = v, 1f, null,
                "How deeply the edge erosion set below (the third and fourth sizes under Regular clouds) carves the tops. Each of those pushes the surface of the top down, by as much at each place as its noise has there: at 1, up to about one of its own lumps deep at full strength; at 4, four lumps deep. Their own sizes, strengths and kinds of noise are used as set, so the top is carved into bumps of the same size and character as the rest of the cloud's edges, and as deep on a top that has been raised as on one that has not. At 0 the top is left smooth.");
            AddSlider(ref y, "Cover from the model", 0.5f, 6f, 1, () => WeatherState.CloudCover, v => WeatherState.CloudCover = v, 2.4f, null,
                "How much sky a given amount of cloud on the weather model's map fills. Lower leaves more blue between the heaps; higher joins them into sheets sooner.");

            AddSection(ref y, "Shaped by the weather");
            AddSlider(ref y, "Rising air: heaped or flat", 0f, 1f, 2, () => WeatherState.DriveRising, v => WeatherState.DriveRising = v, 0.6f, null,
                "How much the rising of the air where a cloud is decides what kind of cloud it is. Where the air is going up, ordinary cloud heaps up: its tops stand taller and vary more, and its edge is firmer, as cumulus is. Where the air is still it lies lower and level, with a soft edge, as a sheet of cloud does. At 0 ordinary cloud is the same everywhere, exactly as the settings on this page make it; they are then what it is in middling weather, and this is how far the weather moves it from that. It scales Top height variation and Edge hardness from place to place.");
            AddSlider(ref y, "Dry air: eroded or full", 0f, 1f, 2, () => WeatherState.DriveDry, v => WeatherState.DriveDry = v, 0.6f, null,
                "How much the dryness of the air where a cloud is decides how eroded it is. Dry air round a cloud eats into it: the edge erosion below and Top erosion above bite up to twice as hard there, and the cloud is ragged and broken. In moist air they bite about half as hard, and the cloud is full and smooth-edged. At 0 the erosion is the same everywhere.");
            AddSlider(ref y, "Wind: ragged", 0f, 1f, 2, () => WeatherState.DriveWind, v => WeatherState.DriveWind = v, 0.5f, null,
                "How much a strong wind where a cloud is tears at it. In a gale the finest of the edge erosion bites up to two and a half times as hard and the rest somewhat harder, so the cloud is shredded at its edges. In calm air nothing is changed. At 0 the wind does not change the cloud's edges at all. It does not stretch the cloud along the wind.");

            AddSection(ref y, "Regular clouds");
            AddSlider(ref y, "Edge hardness", 1f, 12f, 1, () => WeatherState.CloudSharp, v => WeatherState.CloudSharp = v, 2f, null,
                "How suddenly the cloud begins at its edge. At 1 it thins away gradually and the edge is soft and hazy. Higher and it is solid nearly to the edge, so the bumps the wisps cut show crisply, like the hard outline of a heaped cloud.");
            AddSlider(ref y, "Swirl", 0f, 1.5f, 2, () => WeatherState.CloudSwirl, v => WeatherState.CloudSwirl = v, 0.2f, null,
                "Bends and curls the clusters and chunks by pushing them about with more, larger noise. 0 leaves them as the noise has them. High values pull them into strands.");
            AddSlider(ref y, "Wind drift", 0f, 0.5f, 2, () => WeatherState.CloudDrift, v => WeatherState.CloudDrift = v, 0.16f, null,
                "How far the weather model's wind carries the shapes before they are started again. Higher shows more movement, and draws the shapes out more where the wind differs from place to place.");
            AddSubtitle(ref y, "Level 1");
            AddSlider(ref y, "Size (m)", 500f, 12000f, 0, () => WeatherState.Shape1Size, v => WeatherState.Shape1Size = v, 6000f, null,
                "Start here, looking at the whole planet. The weather model above says where there is cloud and how much. Everything in this section cuts that cloud down with noise, at four sizes, one after another, each working on what the one before left. This is the first and largest: it breaks the model's cloud into clusters with clear air between. The size is roughly that of one cluster.");
            AddSlider(ref y, "Strength", 0f, 1f, 2, () => WeatherState.Shape1Strength, v => WeatherState.Shape1Strength = v, 0.5f, null,
                "How much the clusters cut away. 0 and this size is not there at all: the model's cloud is left whole. 1 and it is cut right through wherever the noise is low, most where the model has little cloud.");
            AddSlider(ref y, "Reach", 0.1f, 2f, 2, () => WeatherState.Shape1Reach, v => WeatherState.Shape1Reach = v, 2f, null,
                "How far in from the edge of the cloud this size cuts. Low, and only the thin outer skin is nibbled, leaving the body solid with a rough surface. At 1 it reaches the middle, weakly. At 2 it cuts right through.");
            AddSlider(ref y, "Roundness", 0f, 1f, 2, () => WeatherState.Shape1Round, v => WeatherState.Shape1Round = v, 0.48f, null,
                "The kind of noise this size is made of. 0 is smooth, drifting noise: soft shapes with no pattern to them. 1 is rounded cells packed together: cauliflower heaps.");
            AddSubtitle(ref y, "Level 2");
            AddSlider(ref y, "Size (m)", 200f, 4000f, 0, () => WeatherState.Shape2Size, v => WeatherState.Shape2Size = v, 1800f, null,
                "The second size: breaks each cluster into chunks, the separate heaps of cloud. Keep it a few times smaller than the clusters.");
            AddSlider(ref y, "Strength", 0f, 1f, 2, () => WeatherState.Shape2Strength, v => WeatherState.Shape2Strength = v, 1f, null,
                "How much the chunks cut away from the clusters. 0 leaves each cluster as one mass.");
            AddSlider(ref y, "Reach", 0.1f, 2f, 2, () => WeatherState.Shape2Reach, v => WeatherState.Shape2Reach = v, 2f, null,
                "How far in from the edge of the cloud this size cuts. Low, and only the thin outer skin is nibbled, leaving the body solid with a rough surface. At 1 it reaches the middle, weakly. At 2 it cuts right through.");
            AddSlider(ref y, "Roundness", 0f, 1f, 2, () => WeatherState.Shape2Round, v => WeatherState.Shape2Round = v, 0.48f, null,
                "The kind of noise this size is made of. 0 is smooth, drifting noise: soft shapes with no pattern to them. 1 is rounded cells packed together: cauliflower heaps.");
            AddSubtitle(ref y, "Edge 1");
            AddDropdown(ref y, "Noise", new[] { "Puffy (inverted Worley)", "Cells (Worley)", "Smooth (value noise)", "Streaks (ridged value noise)" }, () => WeatherState.Shape3Kind, v => WeatherState.Shape3Kind = v,
                "The kind of noise the bites are made of. Puffy (inverted Worley): Worley (cell) noise with a ball-shaped profile, at small sizes and turned inside out, so the bites fall between the cells and leave rounded heads packed together: the cauliflower look of a growing cloud. Cells (Worley): the same noise at larger sizes and the right way out: broad rounded lobes. Smooth (value noise): soft drifting noise with no pattern to it: gentle swells and hollows. Streaks (ridged value noise): thin curling cuts along the lines where two smooth noises cross: stringy and torn.");
            AddSlider(ref y, "Size (m)", 50f, 1200f, 0, () => WeatherState.Shape3Size, v => WeatherState.Shape3Size = v, 350f, null,
                "The third size: rounded bites out of each chunk, which leave the bumps of a heaped cloud between them. Come in close to set this: it is left out at distances where it would be smaller than a pixel (beyond about 80 times this size it is gone).");
            AddSlider(ref y, "Strength", 0f, 1f, 2, () => WeatherState.Shape3Strength, v => WeatherState.Shape3Strength = v, 0.5f, null,
                "How much the detail cuts away from the chunks. How far in from the edge it goes is Detail reach, below.");
            AddSlider(ref y, "Reach", 0.1f, 2f, 2, () => WeatherState.Shape3Reach, v => WeatherState.Shape3Reach = v, 0.7f, null,
                "How far in from the edge of the cloud this size cuts. Low, and only the thin outer skin is nibbled, leaving the body solid with a rough surface. At 1 it reaches the middle, weakly. At 2 it cuts right through.");
            AddSubtitle(ref y, "Edge 2");
            AddDropdown(ref y, "Noise", new[] { "Puffy (inverted Worley)", "Cells (Worley)", "Smooth (value noise)", "Streaks (ridged value noise)" }, () => WeatherState.Shape4Kind, v => WeatherState.Shape4Kind = v,
                "The kind of noise the bites are made of. Puffy (inverted Worley): Worley (cell) noise with a ball-shaped profile, at small sizes and turned inside out, so the bites fall between the cells and leave rounded heads packed together: the cauliflower look of a growing cloud. Cells (Worley): the same noise at larger sizes and the right way out: broad rounded lobes. Smooth (value noise): soft drifting noise with no pattern to it: gentle swells and hollows. Streaks (ridged value noise): thin curling cuts along the lines where two smooth noises cross: stringy and torn.");
            AddSlider(ref y, "Size (m)", 15f, 300f, 0, () => WeatherState.Shape4Size, v => WeatherState.Shape4Size = v, 80f, null,
                "The fourth and smallest size: the crisp texture of the surface, seen from the ground or flying through. It is only worked out for cloud near you.");
            AddSlider(ref y, "Strength", 0f, 1f, 2, () => WeatherState.Shape4Strength, v => WeatherState.Shape4Strength = v, 0.3f, null,
                "How much the fine detail cuts away.");
            AddSlider(ref y, "Reach", 0.1f, 2f, 2, () => WeatherState.Shape4Reach, v => WeatherState.Shape4Reach = v, 0.7f, null,
                "How far in from the edge of the cloud this size cuts. Low, and only the thin outer skin is nibbled, leaving the body solid with a rough surface. At 1 it reaches the middle, weakly. At 2 it cuts right through.");

            AddSection(ref y, "Convecting cells");
            AddSlider(ref y, "Rise with rising air", 0f, 6f, 1, () => WeatherState.CloudRise, v => WeatherState.CloudRise = v, 2f, null,
                "How tall cloud stands goes by how hard the weather model has the air rising there: over warm ground, up windward slopes, into lows. Sinking or still air has only the shallow fair-weather layer, however much cloud is in it. This is how much height a given amount of rising gives: higher, and gentler rising gets cloud to the top of the weather. Where cloud gets to the top, it spreads into an anvil. Rain has no say in the height: rain comes of deep cloud, not the other way about.");
            AddSlider(ref y, "Rising needed to reach the ceiling", 0.2f, 4f, 2, () => WeatherState.CeilingNeeds, v => WeatherState.CeilingNeeds = v, 0.6f, null,
                "How much rising air it takes to get a tower all the way to the top of the weather (Cloud depth), where it spreads into an anvil. Low, and most towers get there and are cut off level. Higher, and ordinary towers top out lower, each at its own height, and only the strongest reach the top: so an anvil stands clear above the towers round it. An anvil only ever grows from a tower that has reached the top, and spreads further the more rising that tower has to spare.");
            AddSlider(ref y, "Cell spacing (m)", 800f, 20000f, 0, () => WeatherState.CellSpacing, v => WeatherState.CellSpacing = v, 3000f, null,
                "A tower grows from a cell: one place on the planet where air goes up. The cells are laid out all round the planet, this far apart, always in the same places. Each asks the weather how hard the air is rising where it is: with little, it has no tower; with more, a low heap; with a lot, a tower to the top of the weather. So where towers stand, how many and how tall all follow the weather's map of rising air, cell by cell. Smaller spacing gives more towers closer together.");
            AddSlider(ref y, "Cell width", 0.1f, 1.5f, 2, () => WeatherState.CellWidth, v => WeatherState.CellWidth = v, 0.7f, null,
                "How wide a tower is, as a share of the spacing. Low, and towers are slim columns standing well apart; at 1 a full-grown tower is as wide as the gap to the next and neighbours touch; higher, and they merge into one mass. A tower is narrower while it is low and reaches this width as it gets to the top. The edge settings below then bite into its sides.");
            AddSlider(ref y, "Size variety", 0f, 1f, 2, () => WeatherState.CellVariety, v => WeatherState.CellVariety = v, 0.5f, null,
                "How much towers differ from one another in width. At 0 every full-grown tower is the same width; at 1 some are less than a third as wide as others. Which is which is fixed to the cell.");
            AddSlider(ref y, "Turrets", 0f, 1f, 2, () => WeatherState.CellTurrets, v => WeatherState.CellTurrets = v, 0.5f, null,
                "How readily smaller towers gather round a large one. Round every cell that has a tower there are places for nine small ones, a third the size and never as tall. This is how many of those are taken up: none at 0, all at 1. They join the main tower at its base and make a cluster of it.");
            AddSlider(ref y, "High ground favoured", 0f, 2f, 2, () => WeatherState.CellHighGround, v => WeatherState.CellHighGround = v, 0f, null,
                "How much a cell over high ground is helped, and one over low ground held back. Hills and ridges set air rising: at 0 only the weather's own rising counts; higher, and cells over the high ground of the weather's map grow taller for the same rising while those over low ground grow less.");
            AddSlider(ref y, "Drift with the wind", 0f, 3f, 2, () => WeatherState.CellDrift, v => WeatherState.CellDrift = v, 1f, null,
                "How far the wind carries a tower during its life. It begins upwind of its cell's place, passes over it at the height of its life and ends downwind, never further than about half way to the next cell. At 0 towers stand over their places. Needs Cell life to be more than 0.");
            AddSlider(ref y, "Lean with the wind", 0f, 2f, 2, () => WeatherState.CellLean, v => WeatherState.CellLean = v, 0.5f, null,
                "How far a tower leans downwind as it goes up. At 0 it stands straight; at 1, in a wind of twenty metres a second, its top is about two fifths of its height downwind of its base.");
            AddSlider(ref y, "Cell life (minutes)", 0f, 240f, 0, () => WeatherState.CellLife, v => WeatherState.CellLife = v, 40f, null,
                "How long a rising bubble of air lasts, in the planet's time (so it goes faster with Time speed). The cloud over it builds higher and higher while the air keeps rising, stands a while, then sinks back, and another starts with a strength of its own. Only a strong one gets all the way up and grows an anvil, which stays on a little after its tower has sunk. At 0 cells do not change: each keeps the height it has.");
            AddSlider(ref y, "Edge 1 rises faster (x)", 1f, 10f, 1, () => WeatherState.TowerEdgeRise, v => WeatherState.TowerEdgeRise = v, 2f, null,
                "How much faster the bulges on a tower's sides (Edge 1 and Edge 2 below) travel upwards than the cloud itself does, where the air is rising. At 1 they go up with the cloud. Higher, and the surface boils upwards through the tower, as rising air turning over at its surface does. It follows Wind drift and how hard the air is rising: none where the air is still.");
            AddSubtitle(ref y, "Edge 1");
            AddDropdown(ref y, "Noise", new[] { "Puffy (inverted Worley)", "Cells (Worley)", "Smooth (value noise)", "Streaks (ridged value noise)" }, () => WeatherState.TowerEdgeKind, v => WeatherState.TowerEdgeKind = v,
                "The kind of noise the bites are made of. Puffy (inverted Worley): Worley (cell) noise with a ball-shaped profile, at small sizes and turned inside out, so the bites fall between the cells and leave rounded heads packed together: the cauliflower look of a growing cloud. Cells (Worley): the same noise at larger sizes and the right way out: broad rounded lobes. Smooth (value noise): soft drifting noise with no pattern to it: gentle swells and hollows. Streaks (ridged value noise): thin curling cuts along the lines where two smooth noises cross: stringy and torn.");
            AddSlider(ref y, "Size (m)", 100f, 3000f, 0, () => WeatherState.TowerEdgeSize, v => WeatherState.TowerEdgeSize = v, 700f, null,
                "Rising towers are one solid mass of cloud: the Level 1 and Level 2 noise that parts regular cloud is kept out of them, and so are the regular clouds' two edges. Their sides and tops are shaped by two edges of their own, which only ever bite in from the outside. This is the first and larger: roughly the size of one bite, and of the head left between bites.");
            AddSlider(ref y, "Strength", 0f, 3f, 2, () => WeatherState.TowerEdgeStrength, v => WeatherState.TowerEdgeStrength = v, 0.8f, null,
                "How deep each bite into a tower's side is. 0 leaves the sides smooth. Up to 1 the bites deepen. Past 1 they cannot get deeper, so more and more of each bite is a full one: the clefts widen and the heads between them get smaller.");
            AddSlider(ref y, "Reach", 0.1f, 3f, 2, () => WeatherState.TowerEdgeReach, v => WeatherState.TowerEdgeReach = v, 1f, null,
                "How far in from the surface of a tower the bites can go, as a share of the way to its middle: at 1 the outer third, at 2 two thirds, at 3 right to the middle. Further in than that the tower is left whole, however strong the bites. 3 is as far as it goes: past the middle there is nothing left to keep the tower in one piece.");
            AddSubtitle(ref y, "Edge 2");
            AddDropdown(ref y, "Noise", new[] { "Puffy (inverted Worley)", "Cells (Worley)", "Smooth (value noise)", "Streaks (ridged value noise)" }, () => WeatherState.TowerEdge2Kind, v => WeatherState.TowerEdge2Kind = v,
                "The kind of noise the bites are made of. Puffy (inverted Worley): Worley (cell) noise with a ball-shaped profile, at small sizes and turned inside out, so the bites fall between the cells and leave rounded heads packed together: the cauliflower look of a growing cloud. Cells (Worley): the same noise at larger sizes and the right way out: broad rounded lobes. Smooth (value noise): soft drifting noise with no pattern to it: gentle swells and hollows. Streaks (ridged value noise): thin curling cuts along the lines where two smooth noises cross: stringy and torn.");
            AddSlider(ref y, "Size (m)", 30f, 1000f, 0, () => WeatherState.TowerEdge2Size, v => WeatherState.TowerEdge2Size = v, 220f, null,
                "The second, smaller edge on towers: bites into what the first has left, for the small bumps on the heads. It is left out at distances where it would be smaller than a pixel.");
            AddSlider(ref y, "Strength", 0f, 3f, 2, () => WeatherState.TowerEdge2Strength, v => WeatherState.TowerEdge2Strength = v, 0.6f, null,
                "How deep the second edge's bites are. Past 1, more of each bite is a full one.");
            AddSlider(ref y, "Reach", 0.1f, 3f, 2, () => WeatherState.TowerEdge2Reach, v => WeatherState.TowerEdge2Reach = v, 0.6f, null,
                "How far in from the surface the second edge's bites can go, as a share of the way to the middle of the tower (at 3, all the way). Keep it shorter than the first edge's for small bumps that sit on the larger heads.");

            AddSlider(ref y, "Edge 2: kept out to distance (x)", 0.1f, 20f, 1, () => WeatherState.TowerEdge2Far, v => WeatherState.TowerEdge2Far = v, 1f, null,
                "How far away Edge 2 is still worked out. It is dropped with distance, as its bumps get too small to see, to save the cost of it: all of it out to 40 times the width of its block of noise, none beyond 80 times, at 1. Higher keeps it on to that many times further; lower drops it sooner. Further costs more, and past the point where a bump is smaller than a pixel it only adds flicker.");
            AddSubtitle(ref y, "Anvil");
            AddSlider(ref y, "Anvil spread", 0f, 1f, 2, () => WeatherState.AnvilStream, v => WeatherState.AnvilStream = v, 1f, null,
                "How far an anvil reaches out beyond the sides of its tower. An anvil is a flat disc at the top of the weather, and forms over any tower whose own shape gets up that far: at 0 it is hardly wider than the tower, at 1 it reaches out about three tower-widths all round. It is thickest over the tower and thins to nothing at its rim.");
            AddSection(ref y, "Brightness and thickness");
            AddSlider(ref y, "Cloud brightness", 0f, 4f, 2, () => WeatherState.SkyBright, v => WeatherState.SkyBright = v, 1f, null,
                "How bright the cloud is, as a multiple of what the game's own sun gives it. At 1 the cloud is lit by the same sun, at the same strength, as the ground and your ship, which makes thick cloud facing the sun a little brighter than anything else in the picture, as it is in life. It moves the cloud only: the sky and the haze have Air brightness. The line at the bottom of this page says what the game's sun is.");
            AddSlider(ref y, "Cloud density", 0.05f, 4f, 2, () => WeatherState.SkyOpacity, v => WeatherState.SkyOpacity = v, 1f, null,
                "How thick the cloud itself is. Higher is more solid, with darker undersides; lower is thin and hazy.");

        }

        // Everything under ATMOSPHERE: the air itself, the haze in it, and the light in both.
        private void AtmospherePage(ref float y)
        {
            AddSection(ref y, "Atmosphere");
            AddToggle(ref y, "Our own air", () => WeatherState.OwnAir, v => WeatherState.OwnAir = v,
                "On: the air is drawn by this plugin and the game's own is left out. The blue of the sky, the paling of far ground and far cloud, the red of dusk and the shafts of light are then all one thing, worked out along each line of sight: at every step the air is lit only if the sun gets to it, past cloud and past ships, blocks and ridges (from the game's own shadow maps, which reach a kilometre or two). Off: the game's air is used, with shafts as a simple dimming and brightening over it.");
            AddToggle(ref y, "Sunlight on the world takes the air's colour", () => WeatherState.TintGameSun, v => WeatherState.TintGameSun = v,
                "On: the game's own sunlight, which lights the ground, ships and everything else, is given the colour and strength our air gives the sun where you are: white by day, yellow, orange and red as the sun gets low, and gone once it has set. So rock and cloud are lit by the same sun. Off: the game's sun stays white right up to the edge of night, as the game has it. The game has one colour of sun for the whole view, which is given the colour for where the camera is; ground further off than a couple of kilometres is then put right for where it is, so the edge of night looks the same from the ground, from high up and from space. Needs Our own air on.");
            AddToggle(ref y, "Stars fade in bright light", () => WeatherState.StarFade, v => WeatherState.StarFade = v,
                "On: the stars and the rest of the far sky (whatever skybox the game or a mod has) fade out when there is something bright to look at, as they do to the eye and to a camera, which cannot be set for sunlit ground and for stars at once. They go altogether while a sunlit planet fills much of the view or you look towards the sun, coming back over a second or so when you look away; and, place by place, they are not seen through lit air or cloud, so none show in the day sky or through mist. Off: the far sky is always shown at full. It does not yet know about a bright ship in view.");
            AddSlider(ref y, "Density", 0f, 4f, 2, () => WeatherState.CloudHaze, v => WeatherState.CloudHaze = v, 2.0742f, null,
                "How much air there is to look through. With our own air on this is how thick the air is altogether: the depth of the blue of the sky and how soon far ground and far cloud pale. With it off, it is only how much far cloud pales.");
            AddSlider(ref y, "Density fall off", 1f, 12f, 1, () => WeatherState.AirHorizon, v => WeatherState.AirHorizon = v, 12f, null,
                "Pushes the haze out towards the edge of what you can see. At 1 the air counts the same whichever way you look through it. Higher, and air looked straight through (down at the ground below you from high up, or straight overhead) counts for that many times less, while air looked along (out to the horizon, or across the rim of the planet from space) counts in full. So the ground under you clears and the haze stays at the horizon. It works on everything our air does: the blue of the sky, the paling and reddening of far things, mist and shafts of light. It needs Our own air on.");
            AddRatioSlider(ref y, "Air brightness", 50f, () => WeatherState.AirBright, v => WeatherState.AirBright = v, 1.7f,
                "How bright our air is (the sky, the haze over far things and the shafts of light), as a multiple of what the game's own sun gives it. At 1 the air scatters that sun's light as real air does, which leaves a clear sky several times dimmer than sunlit cloud. Much above that, the haze over the planet outshines the cloud, and the game darkens the whole picture to make up for it, so the cloud looks grey.");
            AddSlider(ref y, "Air depth (m)", 1000f, 12000f, 0, () => WeatherState.AirDepth, v => WeatherState.AirDepth = v, 3109.218f, null,
                "The height over which the air thins to about a third. Higher and the blue reaches further up and the planet has a thicker rim of air seen from space.");
            AddSlider(ref y, "Haze intensity", 0f, 30f, 1, () => WeatherState.AirMist, v => WeatherState.AirMist = v, 9.7353f, null,
                "Haze is the air itself, which scatters blue: it is what makes the sky blue and far things pale and bluish, and it is the same everywhere. Mist is water in the air near the ground, which scatters all colours alike and so is white. It is not the same everywhere: it goes by how humid the weather model has the air, over a wide area, so it lies thick over wet country and under rain and thins away to nothing over desert, changing smoothly from one to the other. This is how much mist fully humid air has. Mist is what shafts of light and the shadows of clouds show up in: both are worked out in it as they are in the haze.");
            AddSlider(ref y, "Haze height (m)", 100f, 6000f, 0, () => WeatherState.AirMistHeight, v => WeatherState.AirMistHeight = v, 785.4349f, null,
                "How high the mist reaches. It is thickest at the low ground and thins steadily upwards: at this height there is about a third of it left, at twice this height about a ninth. Low keeps it lying in the valleys and over the plains; high fills the air well up the mountains. It is measured from the planet's low ground, not from the ground under you, so high country stands above low mist.");
            AddSlider(ref y, "Haze fall off", 0.3f, 5f, 2, () => WeatherState.AirMistSharp, v => WeatherState.AirMistSharp = v, 1.3356f, null,
                "How the haze near the ground thins with height. At 1 it thins steadily: a third left at Haze height, a ninth at twice that. Higher, and it stays nearly even up to about Haze height and then is gone quickly above it: a layer with a top to it, like a bank of fog. Lower, and it thins at once but trails a long way up.");
            AddSlider(ref y, "Haze humidity contrast", 0f, 5f, 2, () => WeatherState.AirMistContrast, v => WeatherState.AirMistContrast = v, 5f, null,
                "How much the weather model's humidity counts for where the haze near the ground is. At 0 it is the same everywhere, whatever the humidity. At 1 it follows the humidity gently. Higher, and it gathers more and more into the most humid places (wet country, under rain) and clears from everywhere else, so there are distinct hazy regions and clear ones. Raise Haze intensity with it, since less of the planet then has any.");
            AddSlider(ref y, "Haze extra patchiness", 0f, 1f, 2, () => WeatherState.AirMistPatchy, v => WeatherState.AirMistPatchy = v, 1f, null,
                "Where the haze lies already follows the weather model's humidity closely: wet ground and dry, air that has given up its water as cloud, damp air carried in on the wind. That is what makes it lie in one valley and not the next and come and go as the weather moves, and Haze humidity contrast says how strongly. This adds something that is not from the model, for when that is not variety enough: noise that gathers the haze into banks some ten or twenty kilometres across, drifting and changing slowly. At 0, the default, there is none of it. It never puts haze where the air is too dry for it.");


            AddSection(ref y, "Colour of the air");
            AddSlider(ref y, "Planet's own sky", 0f, 2f, 2, () => WeatherState.PlanetSky, v => WeatherState.PlanetSky = v, 1f, null,
                "How much our air takes after the planet you are on. Every planet's author has set the colour, the depth and the brightness of its sky for the game's own air, and ours is made from those same numbers: the alien planet's is green, Mars's the tan of dust, Europa's all but black, and a planet from the Workshop has whatever its author gave it. They colour the sky, the haze over far ground, the sunset and the light that falls on cloud; the cloud itself is white water and ice everywhere. 1: all of it. 0: none, and every planet has the blue air of the Earth-like planet. Between: part of the way. Over 1: more than the author asked for. On the Earth-like planet itself it changes nothing, because that is the planet our air was made for.");
            AddSlider(ref y, "Far cloud reddening", 0f, 1f, 2, () => WeatherState.FarRedden, v => WeatherState.FarRedden = v, 0.1877f, null,
                "How much cloud and rain a long way off are reddened by the air they are seen through. Air takes the blue out of what is seen through it first, then the green: far white cloud goes cream, then pink, then orange, the more air and the more haze there is in front of it. At 1 this is all that the air does, which with a lot of haze set turns every cloud near the horizon a strong orange-pink, in daylight as at sunset. Lower keeps far cloud paler. 0: far cloud keeps its own colour. The ground and ships are not changed by this.");
            AddSlider(ref y, "Sunset colour", 0f, 4f, 2, () => WeatherState.CloudSunset, v => WeatherState.CloudSunset = v, 4f, null,
                "How much the air takes out of low sunlight. Sunlight near the edge of night has come a long way through the air, which takes the blue out first: yellow, then orange, then deep red, then nothing. 1 is clean air, as on a clear day on Earth. Higher is dustier, damper air: deeper red, and the light gives out a little sooner, so the dark edge moves a little towards the day. How wide the band of colour is belongs to the next setting, not this one.");
            AddSlider(ref y, "Sunset band (world size)", 0.02f, 2f, 2, () => WeatherState.SunsetWorld, v => WeatherState.SunsetWorld = v, 0.02f, null,
                "How wide the band of colour at the edge of night is. What sets it in life is how big the world is against the depth of its air. On a big world a low sun's light runs nearly level through the air for a very long way, so it reddens deeply and is gone within a few degrees of the edge: a narrow, rich band. On a small world the ground curves away, the light is soon out of the air again, and the colour is weak and spread wide. This is the size of world the light is worked out for, in Earths: 1 gives the Earth's band, in proportion, on this planet. Lower widens and weakens it, down to this planet's true size, which is as low as it goes.");
        }

        // Everything under LIGHTING: where light and shadow fall, for all that is drawn in the sky and under it. In the order
        // the light goes: first the one record of cloud shadow that everything reads, then what that shadow does to the
        // ground, then to the air, and last the light that does not come straight from the sun at all.
        private void LightingPage(ref float y)
        {
            AddSection(ref y, "Light volume");
            AddToggle(ref y, "Shared light volume", () => WeatherState.LightVolume, v => WeatherState.LightVolume = v,
                "On: how much cloud lies between each place and the sun is worked out once, for a coarse grid that fills the weather all round you, and the cloud, the air, the rain and the blown snow all read it from there. They agree with one another about where the shadow is, and a step through cloud costs far less, because it no longer looks all the way to the sun for itself. Off: each of them works out its own shadow, as before. Turn it off and on to compare. The line under these settings says how the grid is laid out just now.", Faults.LightVolume);
            AddSlider(ref y, "Cells across", 64f, 384f, 0, () => WeatherState.LightVolSide, v => WeatherState.LightVolSide = v, 384f, null,
                "How many cells the grid has from side to side. It reaches as far as cloud can be seen, and its cells are smallest near you: with 192, about fifty metres there. More cells give a finer edge to the shadow of one cloud on another and on the air, and cost more to work out, in proportion to the square of this. The shadow close in, of one bulge of a cloud on the next, is not taken from the grid and does not get coarser with fewer cells. (Set in steps of sixteen.)");
            AddSlider(ref y, "Levels", 8f, 64f, 0, () => WeatherState.LightVolLevels, v => WeatherState.LightVolLevels = v, 64f, null,
                "How many levels the grid has between the cloud base and the top of the weather. They are close together low down, where most of the cloud is. More levels follow the height of the shadow inside tall cloud more closely, and cost more in proportion.");
            AddSlider(ref y, "Worked out afresh over (frames)", 1f, 64f, 0, () => WeatherState.LightVolFrames, v => WeatherState.LightVolFrames = v, 54.3852f, null,
                "Over how many frames the whole grid is worked out again. At 1 all of it is done every frame, which costs the most and is never needed: cloud and the sun move slowly. At 8, an eighth of it each frame, and the shadow everything reads is at most a fraction of a second old. Higher costs less still; set very high, shadow can be seen to lag behind fast cloud at a high time speed.");
            MyGuiControlLabel volume = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            volume.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(volume);
            _readouts.Add(new ReadoutBinding(volume, () => "Light volume: " + (Faults.LightVolume.Stopped ? Faults.Brief(Faults.LightVolume) : Sky.VolumeStatus)));
            y += 0.03f;

            AddSection(ref y, "Cloud shadow on the world");
            AddSlider(ref y, "Shadows on the ground", 0f, 1f, 2, () => WeatherState.CloudGroundShadow, v => WeatherState.CloudGroundShadow = v, 1f, null,
                "How dark the shadow of the cloud is on the ground, on ships and on anything else under it. At 1 no direct sunlight gets through thick cloud. How dark a cloud's shadow is follows how thick the cloud is between the ground and the sun: a thin cloud takes off a little of the sunlight, an ordinary heap about half, a deep tower nearly all of it, because light is thrown about inside cloud and much of it still comes out underneath. (Cloud density changes it too, as it changes how thick the cloud is.)");
            AddToggle(ref y, "Shadows in the game's sunlight", () => WeatherState.CloudSunShadow, v => WeatherState.CloudSunShadow = v,
                "On: cloud shadow is given to the game's own lighting as shadow, the same as the shadow of a mountain. Only sunlight is cut; lamps, glowing things and the light of the sky are not, and the game's haze lies over the shadow as it does over everything else. Off: the shadow is laid over the finished picture, which dims everything alike, haze included, and looks pasted on at a distance. Needs the game's shadows turned on in its graphics settings; if they are off, the old way is used.");
            AddToggle(ref y, "Ground shadow from the light volume", () => WeatherState.GroundShadowFromVolume, v => WeatherState.GroundShadowFromVolume = v,
                "On: the shadow of cloud on the ground, on ships and on everything else is read from the light volume, the same record the cloud, the air and the rain read. It costs next to nothing and agrees with them exactly; its edge is as soft as the volume's cells are wide (more Cells across, above, sharpens it). Off: it is worked out for itself, by looking through the cloud towards the sun ten times for every pixel of the shadow, with all the cloud's finest detail: a crisper edge to the shadow of a small cloud, and one of the dearest things the sky does.");
            AddSlider(ref y, "Overcast dimming", 0f, 1f, 2, () => WeatherState.CloudOvercast, v => WeatherState.CloudOvercast = v, 1f, null,
                "How much thick cloud overhead dims the light of the sky on everything near you: the soft light that fills the shade, not the sun. It does nothing under a clear or lightly clouded sky. It comes in as the model's cloud where you are passes about a third cover, is full at about four fifths or wherever it rains, and eases in and out over a few seconds. At 1, full overcast leaves 15% of the sky's light. The line at the bottom of this page says what it is doing now.");

            AddSection(ref y, "Light and shadow in the air");
            AddToggle(ref y, "Air grid", () => WeatherState.AirGrid, v => WeatherState.AirGrid = v,
                "On: the air, with its haze and the shafts of light and shadow in it, is worked out once each frame for a coarse grid that fills your view, from the light volume, and every pixel reads it from there, blended smoothly. There is no grain in it, so none to smooth away, and nothing of it is joined across the outlines of things. Off: the air is walked afresh along every line of sight, as before. Needs the light volume above, and our own air (Atmosphere). The line under these settings says how the grid is laid out.", Faults.AirGrid);
            AddSlider(ref y, "Air grid: places across", 64f, 320f, 0, () => WeatherState.AirGridWide, v => WeatherState.AirGridWide = v, 320f, null,
                "How many places the grid has across the screen (and in proportion down it). More gives finer edges to shafts of light and to the shadows of hills and ships in the air near you, and costs more in proportion to the square of this. (Set in steps of eight.)");
            AddSlider(ref y, "Air grid: sheets in depth", 16f, 128f, 0, () => WeatherState.AirGridSheets, v => WeatherState.AirGridSheets = v, 128f, null,
                "How many sheets the grid has going away from you. They are close together near by and further apart far off. More follows a shadow in the air more closely along your line of sight, and costs more in proportion.");
            MyGuiControlLabel airLine = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            airLine.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(airLine);
            _readouts.Add(new ReadoutBinding(airLine, () => "Air grid: " + (Faults.AirGrid.Stopped ? Faults.Brief(Faults.AirGrid) : Sky.AirStatus)));
            y += 0.03f;
            AddSlider(ref y, "Shafts of light", 0f, 10f, 1, () => WeatherState.CloudRays, v => WeatherState.CloudRays = v, 1.4681f, null,
                "Beams of sunlight and bars of shadow in the air. With our own air on: up to 1, how much of the sunlight is kept from air the sun does not reach (at 1, all of it, which is as it is in life). Past 1 it is pushed further than life: mist and dust in sunlight send more of it towards you, so the beams are brighter. The air in shadow is left as it is, and there is no more or less mist or haze than before. Beams show in mist and dust, so they need some Haze intensity, and humid air, to show at all. With our own air off, this is how strongly the game's picture is dimmed and brightened.");

            AddSection(ref y, "Light from the sky");
            AddSlider(ref y, "Sky light on the world", 0f, 0.1f, 4, () => WeatherState.SkyLight, v => WeatherState.SkyLight = v, 0.0198f, null,
                "The game lights everything, besides its sun, with one even light from all round that knows nothing of this sky: so at sunset the ground is black under a sky half full of blazing cloud. With this, the sky as it is drawn (cloud, air and the lit ground, all round you) lights the ground, ships and characters: each surface by the part of the sky it faces, so what faces the red cloud is red and what faces the dark side stays dark. 1 is the light as worked out; higher is more. At 0 the game's own light is left as it is. Needs the Shaders button (or a restart) once after this was added.");
            AddSlider(ref y, "Sky light indoors", 0f, 1f, 2, () => WeatherState.SkyLightIndoors, v => WeatherState.SkyLightIndoors = v, 0.2755f, null,
                "How much of the light from all round reaches what is in a sealed room or under a roof, and how much of the sky is mirrored in glossy surfaces there. The game's lighting does not know indoors from out, so without this every floor inside a building mirrors the sky and looks wet. At 0 nothing indoors gets any (lamps and the sun through an opening still light it); at 1 indoors is lit as the open is. Goes by the same maps of shelter as keep the rain off.");
            AddSlider(ref y, "Game's own fill light kept", 0f, 1f, 2, () => WeatherState.SkyLightKeeps, v => WeatherState.SkyLightKeeps = v, 0f, null,
                "How much of the game's own even light from all round is kept beside the sky's light above. It lights indoors as well as out, so a little of it keeps rooms and deep shadow from going quite black; at 1 it is all still there and the sky's light is added on top.");
            AddSlider(ref y, "Light from sky and ground", 0f, 2f, 2, () => WeatherState.CloudUnderlight, v => WeatherState.CloudUnderlight = v, 1f, null,
                "The light that reaches cloud from all round and not straight from the sun: sunlight the air overhead has scattered down, and sunlight the lit ground below sends back up. It is what lights the underside and the shaded folds. Both are worked out from the sun where the cloud is, so they redden and fail with it at the edge of night, and the sky gives a little for a short while after (twilight). 1 is as worked out; 0 leaves cloud lit by the sun alone, black wherever the sun does not reach.");
            AddSlider(ref y, "Sky and ground colour on cloud", 0f, 4f, 2, () => WeatherState.CloudAmbientColour, v => WeatherState.CloudAmbientColour = v, 1f, null,
                "How much of their own colour the light of the sky and the light thrown up by the ground give the cloud. The slider above sets how strong that light is; this sets how coloured. At 0 it lights the cloud just as brightly but white. At 1 it has the colour it really has there: blue from a clear sky by day, warm and then red towards the edge of night. Higher pushes that colour further than it is. The sun's own light on the cloud is not changed.");
        }

        // Everything under SETTINGS: how the plugin runs and what it costs, the switches for finding faults, and what it is doing now.
        private void SettingsPage(ref float y)
        {
            AddSection(ref y, "Simulation");
            AddToggle(ref y, "Weather runs while the game is paused", () => WeatherState.RunWhilePaused, v => WeatherState.RunWhilePaused = v,
                "Off: when the game is paused the weather is held as it is. The planet's weather stops, the cloud stops drifting and changing, the gusts stand still and no lightning strikes; it all goes on from where it was when the game does. So a sky you like is still there when you come back. On: the weather goes on running while the game is paused, as it used to.");
            AddToggle(ref y, "Weather is kept with the world", () => WeatherState.KeepWithWorld, v => WeatherState.KeepWithWorld = v,
                "On: the weather belongs to the world. Whenever the game saves the world (by itself, by hand, on quitting, or under another name) the weather is saved with it, and what lies on the ground, in one file of the plugin's own in the world's folder (WeatherSurfaces.bin), and when the world is loaded again it goes on exactly from there. Leave a world without saving and its weather goes back to the last save with the rest of it; bring back one of the game's backups and the weather of that moment comes back too. In a world that somebody else saves (you joined a server or a friend) the file is kept in the plugin's own folder instead, written every few minutes and as you leave.\nOff: nothing is put into the world's folder, the game clears away what was there at its next save, and the weather begins afresh each time the world is loaded.", Faults.WorldKeeping);
            MyGuiControlLabel kept = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            kept.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(kept);
            _readouts.Add(new ReadoutBinding(kept, () => "Kept with the world: " + (Faults.WorldKeeping.Stopped ? Faults.Brief(Faults.WorldKeeping) : WorldStore.Status), wide: WideSmall));
            y += 0.022f;

            AddSection(ref y, "Drawing of the cloud");
            AddSlider(ref y, "Detail", 0.25f, 4f, 2, () => WeatherState.DrawDetail, v => WeatherState.DrawDetail = v, 1f, null,
                "How much work the new drawing of the cloud may do each frame. At 1 it takes about what draw scale 8 took beside a cloud, wherever you are: inside a cloud, beside one or high above. 2 puts twice as many lines of sight where the cloud needs them, and costs about twice as much. (Only used while the new drawing is switched on.)");
            AddSlider(ref y, "The far map comes nearer", 0.25f, 4f, 2, () => WeatherState.DrawSlide, v => WeatherState.DrawSlide = v, 1f, null,
                "Far cloud is drawn from a map fixed to the planet, each place of which is looked at now and then and kept for a while; near cloud is looked at afresh every frame. Which of the two draws a piece of cloud goes by how fast it slides past you: what slides less than about a pixel between two looks of the map is drawn from the map. Higher brings the map nearer (cheaper, and near cloud that moves fast may lag a little); lower keeps more of the cloud fresh each frame.");
            AddSlider(ref y, "Change at a fixed distance (km, 0: by itself)", 0f, 50f, 1, () => WeatherState.DrawFixed, v => WeatherState.DrawFixed = v, 0f, null,
                "For trying things: the map draws all cloud beyond this many kilometres and the fresh lines of sight all cloud nearer than a third of it, mixing the two between. 0: the change goes by how fast each piece of cloud slides past you, as the slider above sets it.");
            AddDropdown(ref y, "Show who draws what", Sky.DrawShowNames, () => WeatherState.DrawShow, v => WeatherState.DrawShow = v,
                "For looking at how the new drawing works. Off: the cloud as it is. Near blue, map orange: the cloud coloured by who drew it. The two test views show the far cloud alone: how far off it is against what stands in front of it, or its own colour. Map off: the fresh lines of sight draw all of it. No new photographs: the map keeps what it has.");
            MyGuiControlLabel drawn = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            drawn.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(drawn);
            _readouts.Add(new ReadoutBinding(drawn, () => Sky.DrawSaid));
            y += 0.022f;

            AddSection(ref y, "Cost");
            AddSlider(ref y, "Draw scale (1/x)", 1f, 8f, 0, () => WeatherState.CloudScale, v => WeatherState.CloudScale = v, 5.7879f, null,
                "The cloud is worked out on a picture this many times smaller than the screen each way, and built up to full size over several frames. At 2 a quarter of the pixels are worked out each frame, at 3 a ninth, at 4 a sixteenth. This is the setting that saves the most. 1 works out every pixel every frame.");
            AddSlider(ref y, "Build-up (frames)", 1f, 128f, 0, () => WeatherState.CloudFrames, v => WeatherState.CloudFrames = v, 1f, null,
                "How long the picture of the cloud is built up over. One pixel of each block (the draw scale, squared) is worked out each frame, and every pixel keeps a running average of the answers that land on it and right beside it. At a draw scale of 1 or 2 the average reaches back about this many frames; at higher scales, this many times half the scale. More is steadier, above all on thin edges of cloud, and slower to follow cloud that is changing; fewer is quicker and grainier. While the camera is moving fast the average is cut back to about one round of the block, so the picture keeps up.");
            AddSlider(ref y, "Shared with neighbouring pixels (pixels)", 0f, 2f, 2, () => WeatherState.PixelShare, v => WeatherState.PixelShare = v, 0f, null,
                "How far the answer worked out for one pixel is shared with the pixels beside it as the picture is built up. At 0 each pixel is built from its own turns alone: the sharpest picture possible, and at a draw scale of 4 a pixel has one turn in sixteen frames, so thin edges of cloud crawl with grain. At 1 a pixel also takes the answers that land one pixel away at about half weight, and those two away at about an eighth: five or six times as much goes into each pixel, grain falls to well under half, and edges are softened by about a pixel. At 2 it is steadier and softer again. Has no effect at a draw scale of 1.");
            AddToggle(ref y, "Steady clouds at a large draw scale", () => WeatherState.SteadyJoin, v => WeatherState.SteadyJoin = v,
                "On: stops the whole cloud bobbing a few pixels to and fro at a large draw scale. Each block of pixels has one line of sight walked each frame, through a different pixel of the block every time; its answer belongs to that pixel. Where this frame's answers are joined into the kept picture, each was being taken as if it were at the middle of its block: so the join stood a little to one side, a different way every frame, and the kept picture was carried about with it, once for each round of the block (about twice a second at a draw scale of 8). Here each answer is taken from where its line of sight really went. Off: as it was, for comparing.");
            AddToggle(ref y, "Keep thin cloud while the camera is still", () => WeatherState.TrustKeptStill, v => WeatherState.TrustKeptStill = v,
                "On: while the camera is not moving or turning, the kept cloud picture is left as it is between a pixel's own turns. Normally each frame it is pulled in to what that frame's lines of sight found round about, which is what clears away cloud that is no longer there when the view moves. But at a large draw scale there is one line of sight to a block of pixels, through a different pixel of the block each frame: a distant cloud thinner than a block is caught one frame and missed the next, and each time it was missed the kept picture of it was pulled in to nothing. So thin cloud on the horizon came and went and seemed to bob, about twice a second at a draw scale of 8. With the camera moving the pulling in is as it was. Off: as it was, for comparing.");
            AddToggle(ref y, "Smooth cloud outlines", () => WeatherState.SmoothOutlines, v => WeatherState.SmoothOutlines = v,
                "On: the outline of the cloud is smoothed as the cloud is laid over the world. With a large draw scale the walk looks along one line of sight for a whole block of pixels each frame; in the body of a cloud that is enough, but at its outline one block catches the cloud and the next misses it, and the outline comes out in squares the size of a block, shifting as each block's turn comes round. Here, wherever the cloud round a pixel differs a good deal in how much it hides, the pixel takes the mean of the cloud about it, out to half a block each way: a soft edge in place of the squares. The body of the cloud is not touched, and cloud in front of a ship is not mixed with cloud in front of the hill behind it. Off: the outline as the walk leaves it.");
            AddToggle(ref y, "Thin and overlapping outlines too", () => WeatherState.SmoothThinOutlines, v => WeatherState.SmoothThinOutlines = v,
                "With 'Smooth cloud outlines' on: also smooths the outline of thin, see-through cloud, and of cloud that stands in front of other cloud. The smoothing finds an outline by how much the cloud round a pixel differs in how much it hides. A thin cloud hides little, so its edge was not found; and where one cloud is in front of another, everything behind is hidden already and only the brightness changes. On: a change counts by its share of the cloud that is there, and a sharp change in brightness between blocks counts as an outline as well. It may soften strong shading inside a cloud where one block is much brighter than the next. Off: only where a thick cloud meets sky or ground, as it was.");
            AddSlider(ref y, "Outline softening", 0f, 3f, 2, () => WeatherState.OutlineSoftness, v => WeatherState.OutlineSoftness = v, 1f, null,
                "With 'Smooth cloud outlines' on: how much of the smoothing is applied. 0: none, the outline as the walk leaves it, in squares the size of a block. Up to 1: that share of it, so at 0.5 each outline pixel is half its own and half the smoothed value. 1: all of it. Over 1: all of it, and smoothed over a wider stretch as well, for a softer, broader edge. 'Outline sharpness' below then narrows the edge again without bringing the squares back.");
            AddSlider(ref y, "Outline sharpness", 0f, 4f, 1, () => WeatherState.OutlineSharpness, v => WeatherState.OutlineSharpness = v, 0.4565f, null,
                "With 'Smooth cloud outlines' on: how firm the smoothed outline is drawn. Smoothed, the outline of a cloud is a soft slope about one block of pixels wide. Here the slope is made steeper about its middle, which stays where it is: the outline keeps its smooth line and comes out narrower and crisper, the way lettering kept small can be drawn large with a clean edge. 0: as soft as it comes. 1: about half as wide. Higher: narrower still; very high, and the rounded shape of the blocks begins to show in the outline and thin wisps get a hard edge.");
            AddSlider(ref y, "Step at your position (m)", 20f, 300f, 0, () => WeatherState.StepNear, v => WeatherState.StepNear = v, 20f, null,
                "Each line of sight is walked through the cloud in steps. This is the length of a step right where you are: shorter shows finer shapes and less grain in cloud close to you, and costs more. Steps get longer evenly from here out to the far distance below.");
            AddSlider(ref y, "Step at the far distance (m)", 50f, 3000f, 0, () => WeatherState.StepFar, v => WeatherState.StepFar = v, 3000f, null,
                "The length of a step at the far distance set below. Longer is cheaper and makes cloud out there coarser. Beyond the far distance steps go on getting longer at the same rate.");
            AddSlider(ref y, "Detail the steps can find", 0f, 3f, 2, () => WeatherState.DetailBySteps, v => WeatherState.DetailBySteps = v, 0f, null,
                "The walk's steps get longer the further off the cloud is (the two settings above). Noise whose lumps are smaller than a step cannot be found by the walk as shapes: each line of sight hits a lump or misses by chance, differently every frame, and the thin edges of far cloud crawl with grain that never settles. At 1, each size of noise (Level 2, Edge 1, Edge 2, and the towers' edges) has its shapes in full only as far out as a step is no longer than one of its lumps, and by where a step is two lumps long it is evened out: it cuts the cloud back by the same amount on the whole, without the shapes. So far cloud is the size it is near to, with a plainer edge and a still one. Higher is stricter (stiller, plainer sooner); lower lets detail go further out, grain and all; 0 turns this off. To keep detail further out without the grain, shorten the step at the far distance.");
            AddToggle(ref y, "Skip clear air above the cloud", () => WeatherState.SkipClearAir, v => WeatherState.SkipClearAir = v,
                "On: the cloud's walk no longer steps through the clear air above the cloud. Where cloud can be is worked out once a frame for every place on the planet, from the weather's map, the height of the cloud base there, the highest the top of the layer can come by the settings, and where the air is rising (towers stand nowhere else); a line of sight that is above all of that strides straight on to where it comes down to it again. The picture is the same: only air with no cloud in it is passed over. Off: every step asks the cloud itself, all the way up through the depth of the weather, as it used to; that is most of what the walk costs under ordinary cloud. For comparing the two with /ws perf.");
            AddSlider(ref y, "Far air steps", 8f, 64f, 0, () => WeatherState.AirStepsFar, v => WeatherState.AirStepsFar = (float)Math.Round(v), 64f, null,
                "How many steps the air and haze beyond the nearest stretch are walked in, on each line of sight. This is separate from the cloud's steps. More, and shafts of light and cloud shadow far off in the haze are found and keep their edges; fewer, and they smear into an even dimming. Each step costs the same, so 40 is about twice the work of 20 for that part of the picture.");
            AddSlider(ref y, "Far distance (km)", 2f, 150f, 0, () => WeatherState.StepFarAt * 0.001f, v => WeatherState.StepFarAt = v * 1000f, 150f, null,
                "How far away a step reaches the length set above. Nearer, and quality falls off sooner; further, and it holds for longer and costs more.");
            AddSlider(ref y, "Most steps on a line", 16f, 128f, 0, () => WeatherState.SkySteps, v => WeatherState.SkySteps = v, 64f, null,
                "A limit on how many close looks at the cloud one line of sight may have, so the cost cannot run away where you look a long way through cloud. Where a line would need more than this, its steps are made to grow faster with distance until it fits: the step at your position is kept, and far cloud gets coarser. So if far cloud looks coarser than the far step you set, this limit is why.");

            y += 0.006f;
            MyGuiControlLabel frames = Label(string.Empty, new Vector2(Left, y), 0.56f, "White");
            frames.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            SetHint(frames, "How fast the game is drawing, to judge the settings above by. FPS and frame: now, smoothed over about a third of a second. Average: over about the last ten seconds. Slowest: the longest single frame of the last few seconds, which is what a stutter shows up as.");
            Add(frames);
            _readouts.Add(new ReadoutBinding(frames, () => Sky.FrameStatus));
            y += 0.03f;

            MyGuiControlLabel clouds = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            clouds.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(clouds);
            _readouts.Add(new ReadoutBinding(clouds, () => Sky.Status + "\nReal pixels: " + Sky.PixelStatus + "\n" + WeatherState.OvercastStatus, wide: WideSmall));
            y += 0.13f;

            AddSection(ref y, "Finding faults");
            AddToggle(ref y, "Sky drawn before glass and flames", () => WeatherState.SkyBeforeGlass, v => WeatherState.SkyBeforeGlass = v,
                "On: the cloud, rain, air and lightning are drawn before the game's see-through things, where its own clouds would be. Glass and the drops on it then go over the sky as they should: a drop shows the cloud and the lightning behind it, and is not washed out against a cloudy sky; thruster flames and smoke are not dimmed by cloud that is behind them. Off: as it was, the sky laid over everything at the end. Turn it off if the sun's disc, or flames and lights far off, show through cloud that should hide them: those are drawn by the game after this point.");
            AddSlider(ref y, "Sky light fault test", 0f, 2f, 0, () => WeatherState.SkyLightTest, v => WeatherState.SkyLightTest = (float)Math.Round(v), 0f, null,
                "Only for finding the cause of the black flashing shapes; it is not saved. 0: as normal. 1: the sky's light is worked out once and then left as it is (the passes that work it out stop running). 2: it goes on being worked out, but is not handed to the game's lighting.");
            AddSlider(ref y, "Ground fault view", 0f, WeatherState.GroundViews, 0, () => WeatherState.GroundView, v => WeatherState.GroundView = (int)Math.Round(v), 0f, null,
                "Only for finding why snow lying on the ground is not drawn; it is not saved. Paints planet terrain in flat colours (look by daylight). 0: off. "
                + "1, did the layer run: green = yes and the ground passed the planet test, dark green = passed but nothing is held anywhere, red = failed the planet test, grey = no planet given out, yellow = terrain switched off, magenta = the plugin's buffer is not reaching the shader, the ground's own colours = a shader without the layer. "
                + "2, which level of the ground record is read: orange = the cells of the whole planet, deep blue = the finer ones round you, light blue = the finest, the edges of the cells dark. "
                + "3, what the record holds here, with nothing taken off it: red = snow, green = wet, blue = dust, grey = nothing. "
                + "4, what took stored snow away: red = planet test, blue = slope, cyan = too thin for the cover rule, white = drawn. "
                + "5, what is coming down on the ground now, as the record takes it: red = snow, green = rain, blue = dust, grey = nothing, brown = not known. "
                + "Purple in 2 to 5: there is no record of this ground. It does not wake the scene tracking, so what it shows is how things really stand. Also /ws ground <0 to 5>.");
            MyGuiControlLabel ground = Label(string.Empty, new Vector2(Left, y - 0.006f), 0.48f, "White");
            ground.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(ground);
            _readouts.Add(new ReadoutBinding(ground, ShelterFeed.GroundStatus, wide: WideSmall));
            y += 0.066f;
            AddToggle(ref y, "Far shadow test: no light volume", () => WeatherState.FarShadowNoVolume > 0.5f, v => WeatherState.FarShadowNoVolume = v ? 1f : 0f,
                "Only for finding why far cloud shadows drop below the ground on a very large planet; it is not saved. On: cloud shadow on the ground is worked out for itself at every pixel, by ten looks at the cloud along the sun's line, and is not read from the light volume (whose cells are kilometres wide far out on a large planet). The volume still lights the cloud, the air and the rain. Dearer while on. If the far shadows now lie on the ground under their clouds, the light volume is the cause. With only ten looks a small cloud's shadow may flicker or go missing: that is this test's own limit, not the fault. Also /ws farshadow volume on|off.");
            AddToggle(ref y, "Far shadow test: far-ground shift off", () => WeatherState.FarShiftOff > 0.5f, v => WeatherState.FarShiftOff = v ? 1f : 0f,
                "Only for finding why far cloud shadows drop below the ground on a very large planet; it is not saved. The game draws ground more than 30 km off pulled towards the planet's average radius, and the cloud base and the rain under it are moved by the same rule to stay with it. On: they are not moved at all. Cloud beyond 30 km then sits higher or lower than before (watch it shift as you flip this), and its shadow moves with it. If the far shadows now lie on the ground under their clouds, the shift is the cause. Nothing changes within 30 km. Also /ws farshadow shift on|off.");

            AddToggle(ref y, "Planet lookup check", () => WeatherState.PlanetCheck > 0.5f, v => WeatherState.PlanetCheck = v ? 1f : 0f,
                "Only for checking the one record of which planet this is against the four separate lookups it took the place of; it is not saved, and nothing is drawn differently. On: the old lookups are run as well, every update, and each update on which an old answer and the record differ is counted. The counts are at the end of the Planet line in the status text below and go to the game's log every ten seconds. On the ground of a planet with air they should all stay at 0. Also /ws planet check on|off.");

            AddSection(ref y, "Status");
            // A part that stops on an error is tried again by itself twice (see Faults.cs); after that, and at any time
            // before, this starts every stopped part again. What stopped, and why, is in the text below.
            const string retryHint = "A part of the plugin that hits an error is stopped, and its switch stays as you set it: the switch then reads ON: STOPPED. A stopped part is tried again by itself after 5 seconds, and once more after 30; if it stops a third time it stays stopped. Press this to try every stopped part again now. The chat command /ws retry does the same, and so does switching the part off and on. What stopped and why is listed in the status text below, and in the game log.";
            MyGuiControlLabel stoppedLabel = Label("Stopped parts", new Vector2(Left, y), 0.56f, "White");
            SetHint(stoppedLabel, retryHint);
            Add(stoppedLabel);
            WsButton retry = SmallButton(new Vector2(ButtonX, y), retryHint);
            Add(retry);
            _toggles.Add(new ToggleBinding("Retry stopped parts", retry, () => Notify(Faults.RetryAll()), () => Faults.Any ? "RETRY (" + Faults.Count + ")" : "NONE", () => Faults.Any));
            y += ToggleRow + 0.008f;
            MyGuiControlLabel status = Label(string.Empty, new Vector2(Left, y - 0.008f), 0.50f, "White");
            status.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(status);
            _readouts.Add(new ReadoutBinding(status, StatusText, wide: WideStatus));
            y += 0.33f;
        }

        // Everything under PRECIPITATION: the rain seen falling from the cloud at a distance, and the wind near the camera.
        private void PrecipPage(ref float y)
        {
            if (_kind == KindSnow)
            {
                SnowPage(ref y);
                return;
            }

            if (_kind == KindDust)
            {
                Rows(ref y, Materials.Dust, MenuPage.Precipitation);
                return;
            }

            AddSection(ref y, "Rain volumes");
            CurtainSettings(ref y, false);

            AddSection(ref y, "Raindrop field");
            AddSlider(ref y, "Falling drops", 0f, 200f, 1, () => WeatherState.RainStreaks, v => WeatherState.RainStreaks = v, 3.9676f, null,
                "How many drops are seen falling close to you: a scale on what the weather gives. Each drop goes by how hard it is raining where that drop is (the same rain as is drawn falling from the cloud, with its curtains, its slant in the wind and its gaps): none where it is dry or only thinly raining, and this many to a place where it is heaviest. 2 is ordinary rain, 12 a dense downpour, 30 and more a wall of water as in a film. The graphics card makes each drop by itself and only those you can see, so the cost goes by how many are seen: next to nothing up to a dense downpour (12: about a sixth of a millisecond a frame), about a millisecond at 120, and little more beyond, where the far drops are thinned to hold it there; none when no rain is near. Drops are seen only out to Drop distance: to see a shower standing 50 m off, set that to 75 or more. The drops stand in the world and not round you: they lean and drift with the wind and its gusts, are hidden by anything solid in front of them, and there are none under a roof, in a room, or in a cave.");
            AddSlider(ref y, "Drops in the air (x)", 0f, 10f, 2, () => WeatherState.DropsAmount, v => WeatherState.DropsAmount = v, 1f, null,
                "How many drops are seen falling for the same rain: a scale on Falling drops. 1 is as it always was; 2 is twice as many in the same shower, 0 none. (Falling drops sets how many there are in the heaviest rain; this is the amount on top of it, the same as the visor and the glass have.)");
            AddSlider(ref y, "Rain round you", 0f, 1f, 2, () => WeatherState.DropsHand, v => WeatherState.DropsHand = v, 1f,
                new AutoSwitch(() => WeatherState.DropsAuto, v => WeatherState.DropsAuto = v),
                "For trying things out: where the drops seen falling are. With AUTO on (as it should be for play) each drop goes by the rain where it is, the volumes of rain falling from the clouds: none outside them. With AUTO off it rains everywhere round you, this much (0 to 1 of the heaviest rain), whatever the clouds are doing: set it to 1 for a downpour under a clear sky, to look at how roofs, rooms, caves and overhangs keep the drops off. Nothing else is changed by it: not the glass, the visor or the ground.");
            AddToggle(ref y, "Show what keeps the drops off", () => WeatherState.ShelterView, v => WeatherState.ShelterView = v,
                "For trying things out: every drop and flake is drawn in a strong colour, and none is left out for being sheltered. Green: it falls there. Red: the blocks of a grid keep it off (a roof, a wall it has to come through, a ship over you). Blue: the ground keeps it off (a cave, an overhang, the lee of a cliff). So the dry places are seen in the world as red and blue, slanting the way the drops slant, and a gap in a roof shows as green inside the red. Best with Rain round you by hand at 1. Turn it off to play.");
            AddSlider(ref y, "Drop size with distance", 0.1f, 6f, 2, () => WeatherState.RainStreakGrow, v => WeatherState.RainStreakGrow = v, 2.2315f, null,
                "How wide drops are drawn as they get further off. A real drop is a couple of millimetres across, which a few metres away is already less than a pixel: so a drop is never drawn thinner than about a pixel for its distance, and is drawn fainter by as much, so that far rain is a fine even veil and does not sparkle. This scales that least width. Higher, and far rain is made of thicker streaks, plainer to see; lower, and it is finer. Drops close to are their true size either way (see Drop thickness).");
            AddSlider(ref y, "Drop distance (m)", 35f, 600f, 0, () => WeatherState.RainStreakFar, v => WeatherState.RainStreakFar = v, 75.2509f, null,
                "How far off falling drops are drawn. A few metres round you every drop is there; further off there are fewer and fewer, evenly and with no edge to be seen, each drawn the stronger for those it stands for. Beyond this distance only the grey curtain of the distant rain is left. Further costs a little more.");
            AddSlider(ref y, "Drop length (x)", 0.1f, 6f, 2, () => WeatherState.RainStreakLength, v => WeatherState.RainStreakLength = v, 0.1f, null,
                "A scale on how long each falling drop's streak is. At 1 it is as long as the drop goes past your eye in the time of one look (about a thirtieth of a second), and along the way it goes: standing still that is its own fall and the wind, and flying fast through rain the drops come at you from ahead as long lines. The longer a drop is drawn out the fainter it is.");
            AddSlider(ref y, "Drop speed (x)", 0.05f, 4f, 2, () => WeatherState.RainStreakSpeed, v => WeatherState.RainStreakSpeed = v, 1f, null,
                "A scale on how fast the drops fall and drift. At 1 they go at the rain's own speed: its fall and the wind. How fast you fly through them adds to that by itself. It changes only what is seen, not the slant or anything else.");
            AddSlider(ref y, "Drop thickness (x)", 0.2f, 8f, 2, () => WeatherState.RainStreakWidth, v => WeatherState.RainStreakWidth = v, 3.241f, null,
                "A scale on how thick each streak is. At 1 a drop is two and a half millimetres across, and further off it is drawn no thinner than can be seen.");
            AddSlider(ref y, "Drop opacity (x)", 0f, 4f, 2, () => WeatherState.RainStreakShow, v => WeatherState.RainStreakShow = v, 1.6085f, null,
                "A scale on how strongly the streaks show at all: lower, and they are fainter and more see-through; higher, and more solid. (Drop brightness below is how much light a drop gathers; this is how much of a drop there is to see.)");
            AddSlider(ref y, "Drop distortion", 0f, 8f, 2, () => WeatherState.RainStreakBend, v => WeatherState.RainStreakBend = v, 7.2366f, null,
                "How far a falling drop bends the view straight behind it. A drop is a lens: what is seen through its middle is not what is straight behind it but a little of the picture beside it, turned over and pulled in. Higher bends further, so each streak shows a smeared, shifted bit of the lights, the clouds and the sky behind it. At 0 the middle of a drop shows what is straight behind it unbent. It costs the same whatever it is set to.");
            AddSlider(ref y, "Lamp light on drops", 0f, 4f, 2, () => WeatherState.RainStreakLamp, v => WeatherState.RainStreakLamp = v, 1f, null,
                "How strongly lamps light the rain falling through their reach: the suit light, and working lights and spotlights on grids near by. This is what shows the drops at night. It is a scale on what the lamps' own strength, reach and beam give; at 0 lamps do not light the rain at all. It is apart from Drop brightness, which is only the daylight a drop carries. Lightning lights the drops whatever either is set to.");
            AddSlider(ref y, "Drop brightness", 0f, 4f, 2, () => WeatherState.RainStreakLight, v => WeatherState.RainStreakLight = v, 0.0807f, null,
                "How much of the light round it a falling drop carries to your eye. A drop is clear water, a small lens with no light of its own: it shows a wide view of the world round it, turned over, so mostly the sky above it, and a little of the sky in its skin as in a mirror. So before an evenly bright cloud or sky a drop is about as bright as the cloud, hard to see as real rain is against grey; before dark ground or a hillside it shows bright, since it carries the sky's light; and with the sun behind it, it glints. 1 is a real drop. Lower, and a drop shows less of that and more of what is straight behind it; at 0 it only bends what is behind it. Higher makes its own share stronger, everywhere alike. Lamps and lightning light the drops apart from this (see Lamp light on drops).");
            AddSlider(ref y, "Rain sound", 0f, 2f, 2, () => WeatherState.RainVolume, v => WeatherState.RainVolume = v, 0.6368f, null,
                "A scale on how loud the rain is. How loud it is comes from how hard it is raining where you are (the same figure as drives the drops and the wetting): the game's own light rain sound from the first of it, its heavy rain sound added as it gets harder, both following each shower as it comes over and passes. Quieter in a sealed room, silent with no air. This multiplies that. 0 turns it off.");
            AddSection(ref y, "Lightning");
            AddSlider(ref y, "Lightning", 0f, 100f, 1, () => WeatherState.Lightning, v => WeatherState.Lightning = v, 2.8349f, null,
                "How often lightning comes: a scale on what the weather gives. Flashes come where the weather model has air rising hard through a cloud that stands close to the top of the weather (the towers that grow anvils) and is raining, and the more often the stronger both are: a fierce storm every few seconds, a weak one now and then, a shallow shower never. It goes with Time speed (Weather page): at the usual 120 times it is as described, and at ten times that there are ten times as many, so a storm run through quickly has as much lightning in it as it would have had. At 0 there is none.");
            AddSlider(ref y, "Lightning from convection", 0.25f, 8f, 2, () => WeatherState.LightningReach, v => WeatherState.LightningReach = v, 1.3561f, null,
                "How readily convection makes lightning: which clouds count, and for how much. At 1 a tower must stand seven tenths of the way to the top of the weather and the air under it be rising fairly hard, and it must be raining; such places are few. Higher, and those bars come down in proportion: at 2 a tower four tenths of the way up will do and gentler rising counts, so more of every storm, and lesser storms, make lightning, and the places that already did make more. Past about 3 any raining tower can. Lower, and only the tallest, hardest-rising cores are left. This is where lightning comes from; the Lightning setting above is how often it comes from there.");
            AddSlider(ref y, "Bolts to ground", 0f, 1f, 2, () => WeatherState.LightningBolts, v => WeatherState.LightningBolts = v, 0.0569f, null,
                "The share of flashes that come down to the ground as a bolt you can see. The rest stay inside the cloud and only light it up from within. About a third is usual; at 1 every flash is a bolt, at 0 none is.");
            AddSlider(ref y, "Flash length", 0.2f, 5f, 2, () => WeatherState.LightningLength, v => WeatherState.LightningLength = v, 0.6008f, null,
                "How long a flash goes on, as a scale on the usual. A flash is several strokes down the same channel, each a sudden light that dies away: at 1 most have two or three strokes over a few tenths of a second, a few a single one, a few five or six, and some are quicker and some more drawn out, each scattered about its usual value. Higher, and the strokes are further apart, slower to die and more of them, so flashes flicker on for a second or more; lower, and they are single sharp blinks.");
            AddSlider(ref y, "Bolts across the sky", 0f, 1f, 2, () => WeatherState.LightningAcross, v => WeatherState.LightningAcross = v, 0.4062f, null,
                "Of the flashes that do not come to ground, the share that are seen as a channel all the same: running out sideways just under the cloud base for a kilometre or several, forking as it goes, and ending in the air or the cloud further along. The rest stay hidden inside the cloud and only light it. At 0 none is seen; at 1 every flash that is not a ground bolt is.");
            AddSlider(ref y, "Lightning brightness", 0f, 8f, 2, () => WeatherState.LightningLight, v => WeatherState.LightningLight = v, 0.9294f, null,
                "How bright a flash is: the glow in the cloud and the rain, the bolt, and the light it throws on the ground, ships and you (that last needs Sky light on the world above 0, on the Atmosphere page).");
            AddSlider(ref y, "Lightning on the ground", 0f, 20f, 2, () => WeatherState.LightningGround, v => WeatherState.LightningGround = v, 0.567f, null,
                "How much light a flash throws on the ground, grids and characters, apart from everything else it does: a scale on what its brightness and distance give. The glow in the cloud, the rain and the haze, and the bolt, are not changed by this (Lightning brightness scales all of them together, this included). At 0 a flash lights the sky and not the world. Needs Sky light on the world above 0 (Atmosphere page).");
            AddSlider(ref y, "Lightning colour", 0f, 2f, 2, () => WeatherState.LightningColour, v => WeatherState.LightningColour = v, 2f, null,
                "How much colour lightning has. At 0 every flash is plain white. At 1 each has the colour lightning really shows: most a blue-white, a good many plainly violet (blue and violet get through air and rain best, and glowing nitrogen adds its own), now and then a pale yellow one seen through a lot of hazy air. Past 1 the colours are pushed further from white. It colours the glow in the cloud and the rain, the light on the ground, and (less) the bolt itself, which is white-hot.");
            AddToggle(ref y, "Thunder made from each flash", () => WeatherState.ThunderMade, v => WeatherState.ThunderMade = v,
                "On: each flash's thunder is made from its own shape. Every few metres of its channel, the bolt, its branches and the kilometres of it inside the cloud, sends one pulse, and each pulse is heard when its sound has had time to arrive, in each ear by itself: the crack from the nearest of it, then the long roll from the rest, duller the further it has come. No two are alike, and it is all round you. Off: the game's one recording, played lower for distance.");
            AddToggle(ref y, "Thunder for headphones", () => WeatherState.ThunderHeadphones, v => WeatherState.ThunderHeadphones = v,
                "On: the two ears are a head apart, as yours are: right for headphones, where each ear hears only its own side. Off: for loudspeakers, where each ear hears both: the two sides are made to differ more, so that it is still wide in the room.");
            AddSlider(ref y, "Thunder crack", 0f, 3f, 2, () => WeatherState.ThunderCrack, v => WeatherState.ThunderCrack = v, 1f, null,
                "How sharp near thunder is at its start. Close to the channel each pulse is still the shock it began as, a millisecond or two long, which is the tearing crack of a strike near by; it lengthens and softens as it travels and from half a kilometre off is a low thump like the rest. 0: no sharper near than far (dull). 1: usual. Higher: harder and brighter. Far thunder is not changed by this.");
            AddSlider(ref y, "Thunder peals", 0f, 3f, 2, () => WeatherState.ThunderPeals, v => WeatherState.ThunderPeals = v, 1.0042f, null,
                "How much thunder comes in claps that swell up again after the first, and not as one bang dying away. A channel is not equally hot all along: some stretches of a few hundred metres carry far more than others, and each is heard in its own time, by how far off it is; and a stretch lying square to you arrives all at once. 0: every stretch alike and facing counts for nothing: a bang and a steady fade, as far as the shape of the channel allows. 1: usual. Higher: a few stretches carry nearly everything, clap after clap with quiet between.");
            AddSlider(ref y, "Thunder width", 0f, 2f, 2, () => WeatherState.ThunderWidth, v => WeatherState.ThunderWidth = v, 1.3557f, null,
                "How differently the two ears hear it. 1: as a head has it, each pulse a fraction of a millisecond sooner and a little louder in the nearer ear. 0: the same in both ears apart from the scattered tail. Lower it if the start of a clap seems to sweep from side to side.");
            AddSlider(ref y, "Thunder volume", 0f, 2f, 2, () => WeatherState.ThunderVolume, v => WeatherState.ThunderVolume = v, 2f, null,
                "How loud thunder is. It follows its flash by the distance at the speed of sound, three seconds to the kilometre (in your own time, whatever Time speed is). It halves for each doubling of the distance and the air soaks up a little more with every kilometre: plain at five, faint at fifteen, gone by twenty-five or so. And it is duller the further it has come, a crack close by and a low rumble far off (played lower and slower with distance, which is the nearest the game allows to taking the high part out). The game's own thunder sounds. At 0 lightning is silent.");

            AddSection(ref y, "Local wind");
            AddSlider(ref y, "Gustiness", 0f, 2f, 2, () => WeatherState.Gustiness, v => WeatherState.Gustiness = v, 1.5559f, null,
                "A scale on how gusty the wind near you is. How gusty it is comes from the weather: slight on a calm settled day, more where warm ground is sending air up, more where air is being drawn towards a rising place or blown out from under rain, most under rain itself. This multiplies that (1 = as the weather has it; the STATUS page shows both). The gusts are patches of faster and slower air some tens of metres across, carried by the wind; the grass, the water running on surfaces, the sheets in falling rain, the wind's sound and the shake of the visor all go by them. 0 is a steady wind.");
            AddSlider(ref y, "Wind sound", 0f, 2f, 2, () => WeatherState.WindVolume, v => WeatherState.WindVolume = v, 0.6f, null,
                "A scale on how loud the wind is. How loud it is comes from how hard it is blowing where you are, gusts included: nothing in still air, plain in a breeze, full in a gale, following each gust as it comes and goes; quieter in thin air and silent with none. Which wind is heard goes by where you are. Near the ground in mild country: wind in grass and leaves on low ground, a more open wind on high ground. Where it is freezing: a light cold wind, giving way to a hard one as it blows up. From 50 m over the ground, and wholly by 100 m: the rush of open air, with nothing for it to blow through. The game's own wind loop for the place, which never changes with the wind, is turned down while this plays; its birds and night sounds are left alone. The STATUS text on the Settings page shows which are sounding.");
            AddSlider(ref y, "High-ground wind from (m)", 0f, 12000f, 0, () => WeatherState.WindHighGround, v => WeatherState.WindHighGround = v, 3000f, null,
                "How high the ground has to be, in metres over the planet's low ground, for the wind over it to be the open high-country one and not the one with grass and leaves in it. It comes in over the 1500 m above this. The STATUS text on the Settings page says how high the ground under you is.");
            AddSlider(ref y, "Grass bend", 0f, 3f, 2, () => WeatherState.GrassBend, v => WeatherState.GrassBend = v, 1.0164f, null,
                "A scale on how far the wind lays the grass over. How far it lays it comes from the wind where you are: its direction and strength from the weather model, with the gusts on it, so the grass stands in still air, leans in a breeze, and is flattened in bands that roll downwind in a gale. This multiplies that. Needs the Shaders button (or a restart) once after this was added.");
        }

        // The rows of a material's tab on one page that the material table lays out (MaterialRows), each section under its heading, in the table's order.
        private void Rows(ref float y, Material material, MenuPage page)
        {
            foreach (MaterialRow row in MaterialRows.On(material, page))
            {
                if (row.Section != null)
                    AddSection(ref y, row.Section);
                MaterialRow one = row;
                AddSlider(ref y, one.Label, one.Min, one.Max, one.Decimals, one.Get, one.Set, one.Default, null, one.Tip);
            }
        }

        // PRECIPITATION, SNOW: what is snow's own, and then the settings of the curtains that snow goes by as rain does.
        private void SnowPage(ref float y)
        {
            AddSection(ref y, "Snow volumes");
            AddSlider(ref y, "Snow fall speed", 0.3f, 8f, 1, () => WeatherState.SnowFallSpeed, v => WeatherState.SnowFallSpeed = v, 1.5f, null,
                "How fast snow comes down, in metres a second. Rain falls at about 8; dry snow at 1 to 1.5, wet heavy flakes at 2 or more. The slower it falls the further the wind carries it on the way: a curtain of snow sweeps back behind its cloud several times as far as rain from the same cloud would, and comes to ground that much further from under it. Where the ground is near freezing what falls is part rain and part snow, and falls at a speed between. The snow left on the ground follows: it lies where the curtain as drawn comes down. The flakes seen falling close to you, and the snow that builds up on surfaces, fall at this speed too (while the fall speed on the Surface page is on auto).");
            AddSlider(ref y, "Snow thickness", 0.25f, 10f, 2, () => WeatherState.SnowDensity, v => WeatherState.SnowDensity = v, 3f, null,
                "How much thicker falling snow is to look through than rain falling just as hard. Snow hides far more: there is more of it in the air at once, because it falls slowly, and a flake stands in the way of more light than the drop it would melt to. 1: no thicker than rain. 3: usual, a heavy fall is a white wall a few hundred metres deep. Higher: a whiteout.");

            AddSlider(ref y, "Edge sharpness", 0.25f, 20f, 2, () => WeatherState.SnowSharp, v => WeatherState.SnowSharp = v, 3f, null,
                "How clearly a fall of snow ends at its sides: low, it thins away gradually into the clear air round it; higher, it is a curtain with sides that can be picked out a long way off. Snow's own setting; the rain has its own.");
            AddSlider(ref y, "Cores and gaps", 0f, 1f, 2, () => WeatherState.SnowDetail, v => WeatherState.SnowDetail = v, 0.8f, null,
                "How much of the snow comes down in cores of heavy snow with gaps of next to none between, so that one cloud has several separate curtains under it. At 0 it snows evenly under the cloud. Snow's own setting; the rain has its own.");
            AddSlider(ref y, "Gust sheets", 0f, 3f, 2, () => WeatherState.SnowRipple, v => WeatherState.SnowRipple = v, 1f, null,
                "How much the gusts show in falling snow: denser sheets with lighter air between, sweeping along with the wind. Snow is light and shows them more than rain does. Seen within a few kilometres. 0 leaves it even. Snow's own setting; the rain has its own.");

            AddSection(ref y, "Blowing snow");
            AddSlider(ref y, "Blowing snow", 0f, 5f, 2, () => WeatherState.SnowDrift, v => WeatherState.SnowDrift = v, 0f, null,
                "Snow picked up off the ground by the wind: a layer of it a few metres deep streaming over the snow, thick right on the surface and in rolling puffs above, coming in waves with the gusts (the same gusts as make the sheets in falling rain and lay the grass over). It is there wherever snow is lying, as the weather has kept it for the whole planet, and the wind near the ground is over the speed set below. It follows the ground as it is seen, every slope and hollow. Seen along the ground it hides the ground a little way off; looked down on it is faint. This is how thick it is: 0 none, 1 usual, higher a ground blizzard.");
            AddSlider(ref y, "Blowing snow depth (m)", 0.5f, 40f, 1, () => WeatherState.SnowDriftHeight, v => WeatherState.SnowDriftHeight = v, 5f, null,
                "How deep the layer of blown snow is in a middling gust, in metres. In a lull it is about half that and in a hard gust half as deep again. A couple of metres is snow snaking along at knee height; ten or twenty is a ground blizzard with the tops of trees standing out of it.");
            AddSlider(ref y, "Blowing snow likelihood", 0f, 4f, 2, () => WeatherState.SnowDriftLikely, v => WeatherState.SnowDriftLikely = v, 1f, null,
                "How readily a given wind lifts snow off the ground. Blown snow goes by the wind near the ground where you are, as the weather model has it (the same wind as leans the grass and the falling snow, and is heard), and fades in as that wind rises through the speed set below, in the gusts first. This scales how that wind is counted: at 2 a wind of half the speed does as much, and more of each gust carries snow; at 0.5 it takes twice the wind and only the heart of the hardest gusts has any. 0: never. The STATUS text on the Settings page shows the wind here.");
            AddSlider(ref y, "Blowing snow brightness", 0f, 5f, 2, () => WeatherState.SnowDriftBright, v => WeatherState.SnowDriftBright = v, 1f, null,
                "A scale on how bright blown snow is. At 1 it is lit as falling snow is: by the sun where cloud and near things let it through, and by the sky and the ground.");
            AddSlider(ref y, "Blowing snow whiteness", 0f, 1f, 2, () => WeatherState.SnowDriftWhite, v => WeatherState.SnowDriftWhite = v, 0.6f, null,
                "The colour of blown snow. At 0 it is the colour of the light that falls on it: warm in low sun, and in the shade the blue of the sky. At 1 it is white (grey, in dim light) whatever lights it. Between, between.");
            AddSlider(ref y, "Blowing snow distance (m)", 20f, 570f, 0, () => WeatherState.SnowDriftFar, v => WeatherState.SnowDriftFar = v, 300f, null,
                "How far from you blown snow is drawn. It is all there out to half this distance and thins away to none at the whole of it. No further than 570 m: it lies on the real ground, which is read from the game for that far round you.");
            AddSlider(ref y, "Blowing snow from (m/s)", 1f, 20f, 1, () => WeatherState.SnowDriftWind, v => WeatherState.SnowDriftWind = v, 7f, null,
                "The wind near the ground at which lying snow starts to lift, in metres a second, by the weather model's wind where you are. It comes in gradually from this speed and is all there at not quite twice it. It is a thing of the gusts: only ever in the sheets of faster air that sweep along with the wind, never between them. So in a wind near this speed there are a few streamers where the hardest gusts pass, and in a gale most of the ground is streaming. Lower, and snow blows in any breeze; higher, only in a gale.");

            AddSection(ref y, "Snowflake field");
            AddSlider(ref y, "Falling flakes", 0f, 40f, 1, () => WeatherState.SnowFlakes, v => WeatherState.SnowFlakes = v, 0.7323f, null,
                "How many flakes are seen falling close to you: a scale on what the weather gives. Each flake goes by how hard it is snowing where that flake is (the same snow as is drawn falling from the cloud): none where it is clear, and this many to a place where it is heaviest. 3 is ordinary snow, 15 and more a thick fall that hides what is behind it. The graphics card makes each flake by itself and only those you can see, so more cost little. Rain has its own setting for its drops; this one changes nothing about rain.");
            AddSlider(ref y, "Flakes in the air (x)", 0f, 10f, 2, () => WeatherState.FlakesAmount, v => WeatherState.FlakesAmount = v, 1f, null,
                "How many flakes are seen falling for the same snow: a scale on Falling flakes. 1 is as it always was; 2 is twice as many in the same fall, 0 none.");
            AddSlider(ref y, "Snow round you", 0f, 1f, 2, () => WeatherState.FlakesHand, v => WeatherState.FlakesHand = v, 1f,
                new AutoSwitch(() => WeatherState.FlakesAuto, v => WeatherState.FlakesAuto = v),
                "For trying things out: where the flakes seen falling are. With AUTO on (as it should be for play) each flake goes by the snow where it is, the volumes of snow falling from the clouds. With AUTO off it snows everywhere round you, this much (0 to 1 of the heaviest), whatever the clouds are doing: to look at how roofs, rooms and caves keep the flakes off. It shows while what is falling is snow (cold enough, or snow picked); the glass, the visor and the ground are not changed by it. Show what keeps the drops off (rain tab) colours the flakes too.");
            AddSlider(ref y, "Flake size (x)", 0.2f, 8f, 2, () => WeatherState.SnowFlakeSize, v => WeatherState.SnowFlakeSize = v, 1f, null,
                "A scale on how big each flake is. At 1 a flake is about two centimetres across close to.");
            AddSlider(ref y, "Flake size with distance", 0.1f, 6f, 2, () => WeatherState.SnowFlakeGrow, v => WeatherState.SnowFlakeGrow = v, 1f, null,
                "How big flakes are drawn as they get further off. A flake a few tens of metres away is less than a pixel: it is never drawn smaller than about a pixel for its distance, and this scales that least size. Higher, and far snow is made of bigger, plainer dots; lower, finer and fainter.");
            AddSlider(ref y, "Flake distance (m)", 35f, 600f, 0, () => WeatherState.SnowFlakeFar, v => WeatherState.SnowFlakeFar = v, 85.637f, null,
                "How far off falling flakes are drawn. Further off there are fewer and fewer, evenly and with no edge to be seen; beyond this distance only the white of the distant snow is left. Further costs a little more.");
            AddSlider(ref y, "Flake speed (x)", 0.05f, 4f, 2, () => WeatherState.SnowFlakeSpeed, v => WeatherState.SnowFlakeSpeed = v, 1f, null,
                "A scale on how fast the flakes are seen to go by. At 1 they go at the speed the snow is really passing you: its own fall (Snow fall speed, above) and the wind. It changes only what is seen.");
            AddSlider(ref y, "Flake opacity (x)", 0f, 4f, 2, () => WeatherState.SnowFlakeShow, v => WeatherState.SnowFlakeShow = v, 1f, null,
                "A scale on how solid the flakes are: lower, fainter and more see-through; higher, more solid.");
            AddSlider(ref y, "Lamp light on flakes", 0f, 4f, 2, () => WeatherState.SnowFlakeLamp, v => WeatherState.SnowFlakeLamp = v, 4f, null,
                "How strongly lamps light the snow falling through their reach: the suit light, and working lights and spotlights near by. At 0 lamps do not light the flakes at all.");

            AddSection(ref y, "Shared with rain");
            Add(Label("One setting for both: changing these changes rain as well.", new Vector2(Left, y), 0.50f, "White"));
            y += 0.026f;
            CurtainSettings(ref y, true);
        }

        // The settings of what falls from the cloud that rain and snow both go by: there is one of each, shown on both pages.
        // (`sharedOnly`: only the three that rain and snow have one of between them. The other three are the rain's; snow has its own.)
        private void CurtainSettings(ref float y, bool sharedOnly)
        {
            AddSlider(ref y, "Amount", 0f, 10f, 2, () => WeatherState.PrecipDensity, v => WeatherState.PrecipDensity = v, 10f, null,
                "One scale on all the rain there is: how thick it is drawn falling, and with it how hard it is felt where you are and how fast it wets the ground where it lands. How hard it rains at any one place is not set here: that comes from the weather. It falls under towers that are at or near their full height (none while a tower is still building), harder under taller ones, and lightly and widely under thick layer cloud where the weather model has rain. It is drawn as part of the air, a grey curtain hanging from the cloud base, so it reaches as far as the cloud does and shafts of sunlight show up in it. 0 draws none.");
            if (!sharedOnly)
                AddSlider(ref y, "Edge sharpness", 0.25f, 20f, 2, () => WeatherState.PrecipSharp, v => WeatherState.PrecipSharp = v, 15.4933f, null,
                "How clearly a shower ends at its sides. Low, and rain thins away gradually into the clear air round it. Higher, and it comes in over a narrower and narrower edge, so a shower is a curtain with sides that can be picked out a long way off. How hard it rains inside the edge is not changed.");
            AddSlider(ref y, "Soften far rain", 0f, 2f, 2, () => WeatherState.RainSoften, v => WeatherState.RainSoften = v, 0.3018f, null,
                "Rain a long way off is made soft, to be rid of its grain: it is seen through all the rain and mist in between, and has no fine detail to keep. Nothing is done to rain within three hundred metres, so a sheet of rain beside you keeps its edge and the bands in it; from there the softening widens with distance, to its full width at two kilometres. 0: none, far rain as sharp and as grainy as it comes. 1: usual. 2: twice as wide, smoother still and with less shape to far curtains.");
            if (!sharedOnly)
                AddSlider(ref y, "Cores and gaps", 0f, 1f, 2, () => WeatherState.PrecipDetail, v => WeatherState.PrecipDetail = v, 0.6779f, null,
                "Rain does not fall evenly out of the cloud that makes it. This is how much of it comes down in cores of heavy rain (some 600 m across, with narrower bands on them) with gaps of next to none between, so that one cloud has several separate curtains under it. The pattern is the rain's own, carried along with the cloud; it is not the wind's gusts. Where you stand, the rain on surfaces follows it: it comes on as a core reaches you and eases off as it passes (with \"Model drives the weather here\" on). At 0 it rains evenly under the cloud.");
            AddSlider(ref y, "Wind slant", 0f, 1f, 2, () => WeatherState.PrecipSlantAuto ? Sky.SlantWorkedOut() : WeatherState.PrecipSlant, v => WeatherState.PrecipSlant = v, 0.4573f,
                new AutoSwitch(() => WeatherState.PrecipSlantAuto, v => WeatherState.PrecipSlantAuto = v),
                "How far the rain is left behind its cloud as it falls. A cloud goes along with the wind up where it is, and the wind is slower towards the ground: falling rain is carried by less and less wind, so it drops behind, and a shower's foot is well back from under its cloud, upwind. On Auto this is worked out from how the wind slackens with height (as it does over open country, about twice as strong at the cloud base as at ten metres): the curtain hangs nearly straight under the cloud and sweeps back towards the ground, further in a stronger wind and under a higher cloud; the number shown is the share of the wind the foot is left behind by. Off Auto it is that share as you set it, and the curtain is a straight slant. Which way is always the weather's own wind. At 0 by hand it falls straight down.");
            if (!sharedOnly)
                AddSlider(ref y, "Gust sheets", 0f, 3f, 2, () => WeatherState.PrecipRipple, v => WeatherState.PrecipRipple = v, 0.514f, null,
                "How much the gusts show in falling rain: denser sheets with lighter air between, which sweep along with the wind and hang slanting as the rain does. They are the same gusts as move the grass, and are stronger where the wind is gustier (see Gustiness below). Seen in rain within a few kilometres; further off the sheets are too fine to draw. 0 leaves the rain even.");
        }

        private void AddTab(Vector2 position, float width, string caption, int group, string tooltip)
        {
            WsButton button = SmallButton(position, tooltip, width);
            button.Size = new Vector2(width, 0.030f);
            button.CaptionScale = 0.56f;
            Add(button);
            _toggles.Add(new ToggleBinding(caption, button, () => { _group = group; _rebuild = true; }, () => caption, () => _group == group));
        }

        private void AddSub(Vector2 position, float width, string caption, int kind, bool surface, string tooltip)
        {
            WsButton button = SmallButton(position, tooltip + " A bar along the foot of the button marks the material in use now: steady if picked by hand, slowly breathing if the temperature chose it.", width);
            button.Size = new Vector2(width, 0.026f);
            button.CaptionScale = 0.50f;
            button.Sub = true;
            button.Mark = () => InUse(kind);
            Add(button);
            _toggles.Add(new ToggleBinding((surface ? "Surface " : "Precipitation ") + caption, button, () =>
            {
                if (surface)
                {
                    if (_surfaceKind != kind)
                        ScrollAt[GroupSurface] = 0f;    // another page: from its top
                    _surfaceKind = kind;
                }
                else
                {
                    if (_kind != kind)
                        ScrollAt[GroupPrecip] = 0f;
                    _kind = kind;
                }

                _rebuild = true;
            }, () => caption, () => (surface ? _surfaceKind : _kind) == kind));
        }

        private void AddMaterial(Vector2 position, string caption, Material material)
        {
            WsButton button = SmallButton(position, "Show and use the " + caption.ToLowerInvariant() + " surface effect. Intensity is shared by all three.", 0.08f);
            Add(button);
            _toggles.Add(new ToggleBinding("Material " + caption, button, () => { WeatherState.Type = material.Number; _rebuild = true; }, () => caption, () => Materials.Now == material));
        }

        public override bool Update(bool hasFocus)
        {
            bool result = base.Update(hasFocus);

            // Ctrl+Z, and Ctrl+Y or Ctrl+Shift+Z.
            IMyInput keys = MyInput.Static;
            if (keys != null && keys.IsAnyCtrlKeyPressed())
            {
                if (keys.IsNewKeyPressed(MyKeys.Z))
                    Step(keys.IsAnyShiftKeyPressed() ? 1 : -1);
                else if (keys.IsNewKeyPressed(MyKeys.Y))
                    Step(1);
            }

            // A different page was asked for, or the material was changed from outside (a chat command).
            if (_rebuild)
            {
                _rebuild = false;
                WsSlider.LetGo();
                RecreateControls(false);
                return result;
            }

            for (int i = 0; i < _sliders.Count; i++)
                _sliders[i].Poll();
            for (int i = 0; i < _toggles.Count; i++)
                _toggles[i].Poll();
            for (int i = 0; i < _readouts.Count; i++)
                _readouts[i].Refresh();
            for (int i = 0; i < _dropdowns.Count; i++)
                _dropdowns[i].Poll();

            Track();
            return result;
        }

        protected override void OnClosed()
        {
            if (ReferenceEquals(_open, this))
                _open = null;
            WsSlider.LetGo();
            KeepScroll();
            Settings.SaveNow();
            base.OnClosed();
        }

        // Which grid the rain drops are being worked out for. Only one grid has them at a time.
        private static string DropStatus()
        {
            long id = ShelterFeed.SimGrid;
            if (id == 0 || !ShelterFeed.SimRunning)
                return "Rain drops: on no grid (none within 15 m, or not raining).";

            string name = "grid " + id;
            string kind = "";
            try
            {
                if (Sandbox.Game.Entities.MyEntities.TryGetEntityById(id, out VRage.Game.Entity.MyEntity entity) && entity is Sandbox.Game.Entities.MyCubeGrid grid)
                {
                    name = "\"" + grid.DisplayName + "\"";
                    kind = grid.IsStatic ? ", static" : ", mobile";
                }
            }
            catch
            {
            }

            return "Rain drops: on " + name + kind + (ShelterFeed.SimInside ? ", camera inside its box; " : ", camera outside its box; ")
                + DropSim.DropCount + " drops, " + DropSim.MovingCount + " moving.";
        }

        // The whole of how rain gets from the weather to a pane of glass, each step with its figure, so that when
        // drops do not show it can be seen which step has nothing coming out of it.
        private static string PrecipStatus()
        {
            var c = CultureInfo.InvariantCulture;
            string material = Materials.Now.Key, noAir = Planets.NoAirSays();
            bool driving = WeatherState.SkyDrive && WeatherState.SkyModel && WeatherMap.HereValid;
            var sb = new StringBuilder();
            // (Where there is no air there is nothing to follow from the weather to the glass: that, and what is set all the same.)
            if (noAir.Length > 0)
            {
                sb.Append("Precipitation: ").Append(noAir).Append(" Intensity is ").Append(WeatherState.Intensity.ToString("0.00", c)).Append(WeatherState.IntensityAuto ? " (auto)" : " (by hand)")
                    .Append(" and does nothing here.");
                return sb.ToString();
            }

            sb.Append("Precipitation: material ").Append(material).Append(WeatherState.TypeAuto ? " (by temperature; ground here " : " (picked by hand; ground here ")
                .Append(WeatherMap.HereWarmth.ToString("0.0", c)).Append(" degrees). ");
            sb.Append(driving ? "The weather drives it here. " : "The weather is NOT driving it here (model off, or \"Model drives the weather here\" off, or no planet). ");
            sb.Append("Rain falling here ").Append(WeatherState.RainHere.ToString("0.00", c))
                .Append(" (the model's cell has ").Append(WeatherMap.HereRain.ToString("0.00", c)).Append(")");
            Sky.HereNew here = Sky.NewHere;
            if (here != null)
                sb.Append(": steady ").Append(here.Steady.ToString("0.00", c)).Append(", shower ").Append(here.Shower.ToString("0.00", c)).Append(", drizzle ").Append(here.Drizzle.ToString("0.00", c))
                    .Append("; drops ").Append(WeatherState.DropKind.ToString("0.00", c)).Append(" of the size you set");
            sb.AppendLine().Append("  -> intensity ").Append(WeatherState.Intensity.ToString("0.00", c)).Append(WeatherState.IntensityAuto ? " (auto)" : " (by hand)")
                .Append(", in air ").Append(WeatherState.StormHere.ToString("0.00", c))
                .Append(" -> drops: level ").Append(ShelterFeed.DropLevel.ToString("0.00", c))
                .Append(", amount ").Append(WeatherState.RainDropAmountNow.ToString("0.0", c)).Append(WeatherState.RainDropAmountAuto ? " (auto)" : " (by hand)")
                .Append("; frost built ").Append(ShelterFeed.FrostBuiltRaw.ToString("0.00", c))
                .Append("; deepest on any ground in sight ").Append(GroundRecord.InSight.ToString("0.00", c)).Append('.');
            sb.AppendLine().Append("  ").Append(GroundRecord.SaysHere());
            return sb.ToString();
        }

        private static string StatusText()
        {
            var sb = new StringBuilder();
            // (First, what the owner most needs to know: a part that has stopped, and a test switch left on.)
            sb.Append(Faults.Status());
            List<string> testing = Faults.TestSwitchesOn();
            if (testing.Count > 0)
                sb.Append("Test switches on: ").Append(string.Join("; ", testing)).AppendLine(".");
            if (ShaderInstaller.Checking)
                sb.AppendLine(ShaderInstaller.Phase ?? "Working on shaders in the background...");
            else if (!ShaderInstaller.Active)
                sb.AppendLine("Shader override NOT active; see the game log.");
            if (!FrameFeed.Ready)
                sb.AppendLine("Frame feed NOT active; see the game log.");
            if (!ShelterFeed.Ready)
                sb.AppendLine("Render pass hooks NOT active; only the simple fallback look is drawn.");
            sb.AppendLine(Planets.Line());
            sb.AppendLine(PlanetFactors.Line());
            sb.Append("Weather kept with the world: ").AppendLine(WorldStore.Status);

            sb.Append("Wind heading ").Append(WeatherState.WindAngleNow.ToString("0", CultureInfo.InvariantCulture))
                .Append(" at ").Append(WeatherState.WindSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s, falling at ")
                .Append(WeatherState.FallSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s (gravity ")
                .Append(WeatherState.Gravity.ToString("0.00", CultureInfo.InvariantCulture)).Append(" g, air ")
                .Append(WeatherState.AirDensity.ToString("0.00", CultureInfo.InvariantCulture)).AppendLine(").");
            sb.AppendLine(PrecipStatus());
            sb.Append("Wind here: steady ").Append(WeatherState.WindSpeedSteady.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s, now ")
                .Append(WeatherState.WindSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s with its gusts; gustiness from the weather ")
                .Append((Gusts.Natural * 100f).ToString("0", CultureInfo.InvariantCulture)).Append("% (rising ").Append((Sky.NewHere?.Rising ?? WeatherMap.HereRising).ToString("0.00", CultureInfo.InvariantCulture))
                .Append(Sky.NewHere != null ? ", the edge of a storm's cold air " : ", drawn in or blown out ").Append((Sky.NewHere?.Outflow ?? WeatherMap.HereDrawn).ToString("0.0", CultureInfo.InvariantCulture)).Append(Sky.NewHere != null ? "), times your setting = " : " m/s), times your setting = ")
                .Append((Gusts.Strength * 100f).ToString("0", CultureInfo.InvariantCulture)).AppendLine("%.");
            sb.AppendLine(WindSound.Status);
            sb.AppendLine(RainSound.Status);
            sb.AppendLine(Sky.FallsStatus);
            sb.AppendLine(Lightning.Status);
            sb.AppendLine(ShelterFeed.RoomStatus);
            sb.AppendLine(RainStops.Status);
            sb.AppendLine(RainTops.Status);
            sb.AppendLine(Sky.SkyLightStatus());
            sb.AppendLine(DropStatus());
            sb.AppendLine(Visor.Status);
            sb.AppendLine(Lights.Status);
            sb.AppendLine(Scene.ViewedStatus);
            sb.AppendLine(Scene.SurfaceStatus);
            sb.Append(Scene.Status());
            return sb.ToString();
        }

        private void Sync()
        {
            for (int i = 0; i < _sliders.Count; i++)
                _sliders[i].Sync();
            for (int i = 0; i < _toggles.Count; i++)
                _toggles[i].Sync();
            for (int i = 0; i < _readouts.Count; i++)
                _readouts[i].Refresh();
        }

        // ---- rows ----------------------------------------------------------------------------------------------

        /// <summary>A heading inside a section, over a group of sliders that belong together: a thin line across, then the name, larger than the names of the settings under it.</summary>
        private void AddSubtitle(ref float y, string title)
        {
            BeginSubtitle(ref y);
            y += 0.006f;
            float thin = 0.0011f;       // about one pixel
            try
            {
                int tall = Sandbox.MySandboxGame.ScreenSize.Y;
                if (tall > 0)
                    thin = 1.2f / tall;
            }
            catch
            {
            }

            var line = new MyGuiControlParent(
                position: new Vector2(0f, y),
                size: new Vector2(Width - 0.05f, thin),
                backgroundColor: new Vector4(0.55f, 0.72f, 0.80f, 0.45f),
                toolTip: null);
            line.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            Add(line);
            y += 0.014f;
            Add(Label(title, new Vector2(Left, y), 0.68f, "Blue"));
            y += 0.024f;
            _subtitle.To = _target.Count;
        }

        private void AddSection(ref float y, string title)
        {
            BeginSection(ref y);
            y += SectionGap;
            var panel = new MyGuiControlParent(
                position: new Vector2(0f, y),
                size: new Vector2(Width - 0.05f, 0.024f),
                backgroundColor: Accent,
                toolTip: null);
            panel.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            Add(panel);

            var stripe = new MyGuiControlParent(
                position: new Vector2(-(Width - 0.05f) * 0.5f, y),
                size: new Vector2(0.006f, 0.024f),
                backgroundColor: new Vector4(Accent.X, Accent.Y, Accent.Z, 1f),
                toolTip: null);
            stripe.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER;
            Add(stripe);

            Add(Label(title.ToUpperInvariant(), new Vector2(Left, y), 0.60f, "White"));
            y += 0.029f;
            _section.To = _target.Count;
        }

        /// <summary>The "auto" flag beside a slider: when on, the slider shows the automatic value and is locked.</summary>
        private sealed class AutoSwitch
        {
            public readonly Func<bool> Get;
            public readonly Action<bool> Set;

            public AutoSwitch(Func<bool> get, Action<bool> set)
            {
                Get = get;
                Set = set;
            }
        }

        // (Every row that the settings table knows asks first whether it is one the weather now switched on has no use for: WsMenuOnly.cs.)
        private void AddSlider(ref float y, string label, float min, float max, int decimals, Func<float> get, Action<float> set, float defaultValue, AutoSwitch auto, string tooltip)
        {
            if (LeftOut(MenuRow.Slider, label, min, max))
                return;

            // (What a right-click puts back is the table's built-in value, the owner's own of 14 December: see SettingsTable.cs.)
            defaultValue = Settings.RowDefault((MenuPage)_group, label, min, max, defaultValue);

            // A setting that follows the planet (the settings table says which do) is set for the stock planet, and what it
            // comes to on this one is written at the right end of its row, where other rows have their AUTO button.
            SettingDef scaled = auto == null ? Settings.ScaledRow(label, min, max) : null;
            if (scaled != null)
            {
                tooltip += "\n\nThe setting is for the game's 60 km planets. At the right is what it comes to on the planet you are at: the setting times what suits that planet (the planet's factors are in the text under Status, on the SETTINGS page).";
                AddUsed(y, () => Resolved.Now.Here(scaled));
            }

            // One aligned row: [name] .... [slider] [value] [AUTO]. Right-click the slider to restore its default.
            MyGuiControlLabel nameLabel = Label(label, new Vector2(Left, y), 0.56f, "White");
            MyGuiControlLabel valueLabel = Label(string.Empty, new Vector2(ValueX, y), 0.52f, "White");
            valueLabel.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER;
            SetHint(nameLabel, tooltip);
            Add(nameLabel);
            Add(valueLabel);

            var slider = new WsSlider(
                position: new Vector2(SliderX, y),
                minValue: min,
                maxValue: max,
                width: SliderWidth,
                defaultValue: defaultValue,
                toolTip: tooltip,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
            slider.Size = new Vector2(SliderWidth, 0.020f);
            SetHint(slider, tooltip);
            Add(slider);

            Func<bool> locked = null;
            if (auto != null)
            {
                WsButton button = SmallButton(new Vector2(ButtonX, y), "AUTO: work this value out automatically and lock the slider. Click again to set it by hand.");
                Add(button);
                _toggles.Add(new ToggleBinding(label + " auto", button, () => auto.Set(!auto.Get()), () => "AUTO", auto.Get));
                locked = auto.Get;
            }

            _sliders.Add(new SliderBinding(slider, valueLabel, decimals, get, set, defaultValue, locked));
            y += SliderRow;
        }

        // What a setting comes to on this planet, at the right end of the slider's row at `y`.
        private void AddUsed(float y, Func<string> text)
        {
            MyGuiControlLabel used = Label(string.Empty, new Vector2(ValueX + 0.010f, y), 0.50f, "Blue");
            Add(used);
            _readouts.Add(new ReadoutBinding(used, text));
        }

        // A slider from 0 to `max` whose travel is by ratio and not by amount: each step along it
        // multiplies the value, so the low end has room for 1, 2 and 5 and the high end still reaches
        // `max`. The far left is exactly 0.
        private void AddRatioSlider(ref float y, string label, float max, Func<float> get, Action<float> set, float defaultValue, string tooltip)
        {
            if (LeftOut(MenuRow.RatioSlider, label, 0f, max))
                return;

            double whole = Math.Log(1.0 + max);
            Func<float, float> along = value => (float)(Math.Log(1.0 + Math.Max(value, 0f)) / whole);
            Func<float, float> valueAt = place =>
            {
                double value = Math.Exp(MathHelper.Clamp(place, 0f, 1f) * whole) - 1.0;
                value = value < 10.0 ? Math.Round(value * 10.0) / 10.0 : value < 100.0 ? Math.Round(value) : Math.Round(value / 5.0) * 5.0;
                return (float)Math.Min(value, max);
            };

            AddSlider(ref y, label, 0f, 1f, 3, () => along(get()), place => set(valueAt(place)), along(defaultValue), null, tooltip);
            _sliders[_sliders.Count - 1].Show = () => get().ToString(get() < 10f ? "0.0" : "0", CultureInfo.InvariantCulture);
        }

        // `parts`: the parts of the plugin this switch is for, if they can stop on an error (Faults.cs). While one of them is
        // stopped the switch stays as the owner set it and reads ON: STOPPED; a click on it starts them again.
        private void AddToggle(ref float y, string label, Func<bool> get, Action<bool> set, string tooltip, params Faults.Part[] parts)
        {
            if (LeftOut(MenuRow.Toggle, label))
                return;

            MyGuiControlLabel labelControl = Label(label, new Vector2(Left, y), 0.56f, "White");
            SetHint(labelControl, tooltip);
            Add(labelControl);

            WsButton button = SmallButton(new Vector2(ButtonX, y), tooltip);
            Add(button);
            if (parts == null || parts.Length == 0)
            {
                _toggles.Add(new ToggleBinding(label, button, () => set(!get()), () => get() ? "ON" : "OFF", get));
            }
            else
            {
                Func<bool> stopped = () =>
                {
                    foreach (Faults.Part part in parts)
                        if (part.Stopped)
                            return true;
                    return false;
                };
                _toggles.Add(new ToggleBinding(label, button, () =>
                {
                    set(!get());
                    foreach (Faults.Part part in parts)
                        Faults.Retry(part);
                }, () => !get() ? "OFF" : stopped() ? "ON: STOPPED" : "ON", get));
            }

            y += ToggleRow;
        }

        // A drop-down list (same control as the filter lists in RspSettingsMenu). Read back in Update.
        private void AddDropdown(ref float y, string label, string[] options, Func<int> get, Action<int> set, string tooltip)
        {
            if (LeftOut(MenuRow.Choice, label))
                return;

            y += 0.006f;
            MyGuiControlLabel labelControl = Label(label, new Vector2(Left, y), 0.56f, "White");
            SetHint(labelControl, tooltip);
            Add(labelControl);

            var combo = new MyGuiControlCombobox(
                position: new Vector2(-0.085f, y),
                size: new Vector2(0.32f, 0.035f),
                openAreaItemsCount: 8,
                toolTip: tooltip,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            SetHint(combo, tooltip);
            for (int i = 0; i < options.Length; i++)
                combo.AddItem(i, options[i], null, null, false);

            int now = get();
            combo.SelectItemByKey(now >= 0 && now < options.Length ? now : 0, false);
            Add(combo);
            _dropdowns.Add(new DropdownBinding(combo, options.Length, set));
            y += 0.040f;
        }

        private sealed class DropdownBinding
        {
            private readonly MyGuiControlCombobox _combo;
            private readonly int _count;
            private readonly Action<int> _set;
            private long _last;

            public DropdownBinding(MyGuiControlCombobox combo, int count, Action<int> set)
            {
                _combo = combo;
                _count = count;
                _set = set;
                _last = combo.GetSelectedKey();
            }

            public void Poll()
            {
                long key = _combo.GetSelectedKey();
                if (key == _last || key < 0 || key >= _count)
                    return;

                _last = key;
                _set((int)key);
                Diag.Mark("menu: drop-down -> " + key);
            }
        }

        // ---- control helpers (same construction as RspSettingsMenu) ------------------------------------------------

        private void Add(MyGuiControlBase control)
        {
            (_target ?? Controls).Add(control, (_target ?? Controls).Count);
        }

        private static MyGuiControlLabel Label(string text, Vector2 position, float scale, string font)
        {
            return new MyGuiControlLabel(
                position: position,
                text: text,
                textScale: scale,
                font: font,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
                isAutoScaleEnabled: true,
                minimumTextScale: 0.45f);
        }

        private static WsButton Button(string text, Vector2 position, Vector2 size, string tooltip, Action<MyGuiControlButton> click)
        {
            var button = new WsButton(position, size, tooltip) { Caption = text, CaptionScale = 0.60f, Plain = true };
            SetHint(button, tooltip);
            button.ButtonClicked += b =>
            {
                Diag.Mark("menu: " + text);
                click(b);
            };
            return button;
        }

        private static WsButton SmallButton(Vector2 position, string tooltip, float width = 0.075f)
        {
            var button = new WsButton(position, new Vector2(width, 0.024f), tooltip) { Caption = "OFF" };
            SetHint(button, tooltip);
            return button;
        }

        private static void SetHint(MyGuiControlBase control, string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                control.SetToolTip(text);
                control.TooltipDelay = 250;
            }
        }

        private static void Notify(string message)
        {
            MyAPIGateway.Utilities?.ShowMessage("WeatherSurfaces", message);
        }

        // ---- bindings ------------------------------------------------------------------------------------------

        // How many letters a line of a readout has at the most, at its size, before it is wrapped onto the next (WeatherNow.Wide is
        // what fits the page at 0.48: the menu check measures it). The long lines of the SETTINGS page ran out of the page.
        private const int WideSmall = WeatherNow.Wide, WideStatus = WeatherNow.Wide * 48 / 50;

        private sealed class ReadoutBinding
        {
            private readonly MyGuiControlLabel _label;
            private readonly Func<string> _getText;
            private readonly Func<string> _getFont;     // which font (they differ by colour), where that changes with what is said
            private readonly int _wide;                 // letters to a line at the most, wrapped at a space; 0: as it comes
            private string _lastText;
            private string _lastFont;

            public ReadoutBinding(MyGuiControlLabel label, Func<string> getText, Func<string> getFont = null, int wide = 0)
            {
                _label = label;
                _getText = getText;
                _getFont = getFont;
                _wide = wide;
            }

            public void Refresh()
            {
                if (_getFont != null)
                {
                    string font = _getFont();
                    if (!string.Equals(font, _lastFont, StringComparison.Ordinal))
                    {
                        _lastFont = font;
                        _label.Font = font;
                    }
                }

                string text = _getText() ?? string.Empty;
                if (string.Equals(text, _lastText, StringComparison.Ordinal))
                    return;

                _lastText = text;
                _label.Text = _wide > 0 ? Wrap(text, _wide) : text;
            }

            // Each line that is too long is broken at spaces (WeatherWords.Wrapped), and what it was broken into stands one under the other.
            private static string Wrap(string text, int wide)
            {
                string[] lines = text.Split('\n');
                for (int n = 0; n < lines.Length; n++)
                    if (lines[n].Length > wide)
                        lines[n] = WeatherWords.Wrapped(lines[n].TrimEnd('\r'), wide);
                return string.Join("\n", lines);
            }
        }

        private sealed class SliderBinding
        {
            private readonly WsSlider _slider;
            private readonly MyGuiControlLabel _valueLabel;
            private readonly int _decimals;
            private readonly Func<float> _get;
            private readonly Action<float> _set;
            private readonly float _defaultValue;
            private readonly Func<bool> _locked;
            private float _lastValue;

            /// <summary>What to write beside the slider, where that is not simply the slider's own number.</summary>
            public Func<string> Show;

            public SliderBinding(WsSlider slider, MyGuiControlLabel valueLabel, int decimals, Func<float> get, Action<float> set, float defaultValue, Func<bool> locked)
            {
                _slider = slider;
                _valueLabel = valueLabel;
                _decimals = decimals;
                _get = get;
                _set = set;
                _defaultValue = defaultValue;
                _locked = locked;
            }

            public void Poll()
            {
                bool locked = _locked != null && _locked();
                if (_slider.Locked != locked)
                {
                    _slider.Locked = locked;
                    Sync();
                    return;
                }

                if (!locked)
                {
                    if (_slider.PointerOver() && MyInput.Static != null && MyInput.Static.IsNewRightMousePressed())
                    {
                        _set(_defaultValue);
                        Sync();
                        return;
                    }

                    // Changed by the slider?
                    if (Math.Abs(_slider.Value - _lastValue) > 0.0005f)
                    {
                        _set(_slider.Value);
                        Sync();
                        return;
                    }
                }

                // Changed from outside (a chat command, or the automatic value moving)?
                if (Math.Abs(_get() - _lastValue) > 0.0005f)
                    Sync();
            }

            public void Sync()
            {
                _slider.Locked = _locked != null && _locked();
                _slider.Value = _get();
                _lastValue = _slider.Value; // the slider clamps
                _valueLabel.Text = Show != null ? Show() : _get().ToString("F" + _decimals, CultureInfo.InvariantCulture);
            }
        }

        // Covers the ON/OFF toggles, the AUTO switches and the "choice" buttons: a click runs an
        // action, and the text and colour follow the current state.
        private sealed class ToggleBinding
        {
            private readonly WsButton _button;
            private readonly Func<string> _getText;
            private readonly Func<bool> _isLit;
            private string _lastText;
            private bool _lastLit;

            public ToggleBinding(string name, WsButton button, Action click, Func<string> getText, Func<bool> isLit)
            {
                _button = button;
                _getText = getText;
                _isLit = isLit;
                _button.ButtonClicked += b =>
                {
                    click();
                    Sync();
                    Diag.Mark("menu: " + name + " -> " + _lastText + (_lastLit ? " (on)" : " (off)"));
                };
            }

            public void Poll()
            {
                if (_getText() != _lastText || _isLit() != _lastLit)
                    Sync();
            }

            public void Sync()
            {
                _lastText = _getText();
                _lastLit = _isLit();
                _button.Caption = _lastText;
                _button.Lit = _lastLit;
            }
        }

        // Slider with a clean, flat custom track instead of the engine's default grey rail box. Because the
        // visual is fully custom, the VALUE is also mapped from our own geometry in HandleInput - otherwise the
        // base maps clicks over its internal rail (offset from our full-width draw) and the grab point sits to
        // the side of the drawn thumb. (Same control as RspSlider in Realistic Sound Plus, plus a locked state.)
        private sealed class WsSlider : MyGuiControlSlider
        {
            private static readonly Color TrackColor = new Color(120, 150, 165, 110);
            private static readonly Color FillColor = new Color(150, 200, 222, 190);
            private static readonly Color ThumbColor = new Color(214, 234, 242, 255);
            private static readonly Color LockedTrackColor = new Color(90, 95, 100, 90);
            private static readonly Color LockedFillColor = new Color(110, 115, 120, 120);
            private static readonly Color LockedThumbColor = new Color(130, 135, 140, 160);
            private const float ThumbWidth = 0.006f;
            private const float ThumbHeightFraction = 0.5f;
            // The one slider being dragged, if any. Only the slider the press began on moves, and it
            // keeps the drag until the button is let go, wherever the pointer wanders meanwhile.
            private static WsSlider _held;

            /// <summary>Greyed out and not draggable; the value is still shown.</summary>
            public bool Locked;

            // Half the height of the band around the track that counts as this slider: 6.5 thousandths
            // of the screen each way, in rows 23 apart, so there is a clear gap between any two.
            private const float GrabHalfHeight = 0.0065f;

            /// <summary>The pointer is in this slider's own band, worked out afresh each time it is asked.</summary>
            public bool PointerOver()
            {
                Vector2 topLeft = GetPositionAbsoluteTopLeft();
                Vector2 mouse = MyGuiManager.MouseCursorPosition;
                float middle = topLeft.Y + Size.Y * 0.5f;
                return mouse.X >= topLeft.X - 0.004f && mouse.X <= topLeft.X + Size.X + 0.004f && Math.Abs(mouse.Y - middle) <= GrabHalfHeight;
            }

            public static void LetGo()
            {
                _held = null;
            }

            public WsSlider(Vector2 position, float minValue, float maxValue, float width, float defaultValue, string toolTip, MyGuiDrawAlignEnum originAlign)
                : base(position: position, minValue: minValue, maxValue: maxValue, width: width, defaultValue: defaultValue, toolTip: toolTip, originAlign: originAlign, showLabel: false)
            {
            }

            public override MyGuiControlBase HandleInput()
            {
                if (Locked || MyInput.Static == null)
                {
                    if (ReferenceEquals(_held, this))
                        _held = null;
                    return null;
                }

                // The engine's slider takes clicks over a taller area than the strip drawn here, so
                // two rows overlapped and a press between them could move the one below. Only the
                // strip itself counts, the rows do not overlap, and whatever the engine's own
                // handling does to the value is undone: the value is set from this geometry alone.
                Vector2 topLeft = GetPositionAbsoluteTopLeft();
                Vector2 mouse = MyGuiManager.MouseCursorPosition;
                bool over = PointerOver();

                if (!MyInput.Static.IsLeftMousePressed() && ReferenceEquals(_held, this))
                    _held = null;
                if (over && _held == null && MyInput.Static.IsNewLeftMousePressed())
                    _held = this;

                bool mine = ReferenceEquals(_held, this);
                if (!mine && !(over && _held == null))
                    return null;

                float keep = Value;
                MyGuiControlBase captured = base.HandleInput(); // focus and tooltip
                if (Math.Abs(Value - keep) > 1e-6f)
                    Value = keep;

                if (mine && Size.X > 1e-4f)
                {
                    float t = (mouse.X - topLeft.X) / Size.X;
                    if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                    float v = MinValue + t * (MaxValue - MinValue);
                    if (Math.Abs(v - Value) > 1e-6f)
                        Value = v;
                    captured = this;
                }

                return captured;
            }

            public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
            {
                // Intentionally NOT calling base.Draw: that is what paints the grey rail box.
                if (!Visible)
                    return;

                Vector2 topLeft = GetPositionAbsoluteTopLeft();
                Vector2 size = Size;
                float midY = topLeft.Y + size.Y * 0.5f;
                float trackH = 0.0016f;
                float trackY = midY - trackH * 0.5f;

                float range = MaxValue - MinValue;
                float t = range > 1e-6f ? (Value - MinValue) / range : 0f;
                if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                float fillW = size.X * t;

                MyGuiManager.DrawRectangle(new Vector2(topLeft.X, trackY), new Vector2(size.X, trackH), ApplyAlpha(Locked ? LockedTrackColor : TrackColor, transitionAlpha));
                if (fillW > 0f)
                    MyGuiManager.DrawRectangle(new Vector2(topLeft.X, trackY), new Vector2(fillW, trackH), ApplyAlpha(Locked ? LockedFillColor : FillColor, transitionAlpha));

                float thumbH = size.Y * ThumbHeightFraction;
                float thumbY = topLeft.Y + (size.Y - thumbH) * 0.5f;
                MyGuiManager.DrawRectangle(new Vector2(topLeft.X + fillW - ThumbWidth * 0.5f, thumbY), new Vector2(ThumbWidth, thumbH), ApplyAlpha(Locked ? LockedThumbColor : ThumbColor, transitionAlpha));
            }

            private static Color ApplyAlpha(Color color, float transitionAlpha)
            {
                float a = transitionAlpha < 0f ? 0f : (transitionAlpha > 1f ? 1f : transitionAlpha);
                return new Color(color.R, color.G, color.B, (byte)(color.A * a));
            }
        }
        // A button drawn flat in the menu's own colours. The engine's button changes its look on
        // hover and keeps a "focused" look after a click, on top of whatever colour it is given, so
        // an OFF button could look lit and an ON one dark. Here the fill says only one thing: lit =
        // on / chosen, dark = off / not chosen. Hovering adds a thin outline and nothing else.
        private sealed class WsButton : MyGuiControlButton
        {
            private static readonly Color OnFill = new Color(46, 150, 176, 255);
            private static readonly Color OffFill = new Color(30, 36, 40, 255);
            private static readonly Color PlainFill = new Color(52, 66, 74, 255);
            private static readonly Color OnText = new Color(255, 255, 255, 255);
            private static readonly Color OffText = new Color(150, 162, 168, 255);
            private static readonly Color Outline = new Color(200, 228, 238, 255);

            public string Caption = string.Empty;
            public float CaptionScale = 0.52f;
            public bool Lit;

            /// <summary>A button that does something when clicked and has no on or off state.</summary>
            public bool Plain;

            /// <summary>One of a row of pages inside a group: drawn a shade apart from the groups' own tabs.</summary>
            public bool Sub;

            /// <summary>If set: a bar along the foot of the button while this gives 1 (steady) or 2 (slowly breathing).</summary>
            public Func<int> Mark;
            private static readonly Color SubOnFill = new Color(40, 122, 142, 255);
            private static readonly Color SubOffFill = new Color(24, 33, 38, 255);
            private static readonly Color MarkFill = new Color(150, 224, 240, 255);

            public WsButton(Vector2 position, Vector2 size, string toolTip)
                : base(position: position, visualStyle: MyGuiControlButtonStyleEnum.Rectangular, size: size,
                    originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, toolTip: toolTip, text: new StringBuilder(string.Empty), textScale: 0.52f)
            {
            }

            public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
            {
                // Intentionally NOT calling base.Draw: that is what paints the engine's own states.
                if (!Visible)
                    return;

                Vector2 topLeft = GetPositionAbsoluteTopLeft();
                Vector2 size = Size;
                MyGuiManager.DrawRectangle(topLeft, size, Fade(Plain ? PlainFill : Sub ? (Lit ? SubOnFill : SubOffFill) : Lit ? OnFill : OffFill, transitionAlpha));

                int mark = Mark != null ? Mark() : 0;
                if (mark > 0)
                {
                    float breath = mark == 2 ? 0.55f + 0.45f * (float)Math.Sin(Environment.TickCount * 0.0035) : 1f;
                    const float foot = 0.0024f;
                    MyGuiManager.DrawRectangle(new Vector2(topLeft.X + size.X * 0.2f, topLeft.Y + size.Y - foot), new Vector2(size.X * 0.6f, foot), Fade(MarkFill, transitionAlpha * breath));
                }

                if (IsMouseOver)
                {
                    const float line = 0.0012f;
                    Color outline = Fade(Outline, transitionAlpha);
                    MyGuiManager.DrawRectangle(topLeft, new Vector2(size.X, line), outline);
                    MyGuiManager.DrawRectangle(new Vector2(topLeft.X, topLeft.Y + size.Y - line), new Vector2(size.X, line), outline);
                    MyGuiManager.DrawRectangle(topLeft, new Vector2(line * 0.75f, size.Y), outline);
                    MyGuiManager.DrawRectangle(new Vector2(topLeft.X + size.X - line * 0.75f, topLeft.Y), new Vector2(line * 0.75f, size.Y), outline);
                }

                MyGuiManager.DrawString("White", Caption ?? string.Empty, topLeft + size * 0.5f, CaptionScale,
                    Fade(Plain || Lit ? OnText : OffText, transitionAlpha), MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
            }

            private static Color Fade(Color color, float transitionAlpha)
            {
                float a = transitionAlpha < 0f ? 0f : (transitionAlpha > 1f ? 1f : transitionAlpha);
                return new Color(color.R, color.G, color.B, (byte)(color.A * a));
            }
        }
    }
}
