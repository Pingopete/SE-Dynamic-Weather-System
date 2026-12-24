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
            GroupPrecip = (int)MenuPage.Precipitation, GroupAtmosphere = (int)MenuPage.Atmosphere, GroupLighting = (int)MenuPage.Lighting, GroupPlayer = (int)MenuPage.Player, GroupPerf = (int)MenuPage.Performance;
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

        private static int _cloudType = 1;
        /// <summary>Which cloud type's edges the CLOUDS page shows: its number in CloudLooks.</summary>
        public static int SavedCloudType
        {
            get { return _cloudType; }
            set { _cloudType = value < 0 || value >= CloudLooks.Looks ? 0 : value; }
        }

        private static int _playerKind = KindRain;
        public static int SavedPlayerKind
        {
            get { return _playerKind; }
            set { _playerKind = value < KindRain || value > KindDust ? KindRain : value; }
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
        private static readonly float[] ScrollAt = new float[GroupPerf + 1];
        private MyGuiControlScrollablePanel _scroll;
        private MyGuiControls _target;      // where Add puts a control: the screen itself, or the scrolling page

        public static int SavedGroup
        {
            get { return _group; }
            set { _group = value < 0 || value > GroupPerf ? GroupSurface : value; }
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
        private bool _cloudModeAtLayout, _statusDetails, _faultAtLayout;
        private int _sizesAtLayout;
        private int _statusTick;
        private string _statusCache;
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
            _cloudModeAtLayout = WeatherState.CloudDrawNew;
            _sizesAtLayout = SizeRows();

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
            _statusCache = null;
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

            y += 0.034f;
            MainTabs(ref y);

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
                SetHint(_presetCombo, "The presets saved so far.");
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
            _afterPicker = 0f;
            y = 0.022f;

            _builtType = WeatherState.Type;
            _builtGroup = _group;
            if (_group == GroupPlayer)
            {
                PlayerPage(ref y);
            }
            else if (_group == GroupSurface)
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
            else if (_group == GroupPerf)
            {
                PerformancePage(ref y);
            }
            else
            {
                SettingsPage(ref y);
            }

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

        private void MainTabs(ref float y)
        {
            const float tabWide4 = 0.1138f, tabStep4 = 0.1198f, tabFirst4 = -0.18615f;
            const float tabWide5 = 0.0898f, tabStep5 = 0.0958f, tabFirst5 = -0.19815f;      // (the second row has five, over the same width)
            AddTab(new Vector2(tabFirst4, y), tabWide4, "PLAYER", GroupPlayer, "Helmet, breathing, head movement and weather sounds. Select a material for its visor settings.");
            AddTab(new Vector2(tabFirst4 + tabStep4, y), tabWide4, "SURFACE", GroupSurface, "Rain, snow and dust on terrain, blocks, glass and characters.");
            AddTab(new Vector2(tabFirst4 + 2f * tabStep4, y), tabWide4, "PRECIPITATION", GroupPrecip, "Local wind, lightning, showers, flakes and airborne dust.");
            AddTab(new Vector2(tabFirst4 + 3f * tabStep4, y), tabWide4, "CLOUDS", GroupClouds, "Cloud edges and lighting. Global controls where clouds form and how tall they grow.");
            y += 0.032f;
            AddTab(new Vector2(tabFirst5, y), tabWide5, "ATMOSPHERE", GroupAtmosphere, "The air: the blue of the sky, the haze over far things and near the ground, and the colours of sunset. (Shafts of light in it are under LIGHTING.)");
            AddTab(new Vector2(tabFirst5 + tabStep5, y), tabWide5, "LIGHTING", GroupLighting, "Light and shadow, for everything at once: the one record of where cloud shadow falls that the cloud, the air, the rain and the snow all read, the shadow on the ground, the shafts in the air, and the light of the sky on the world.");
            AddTab(new Vector2(tabFirst5 + 2f * tabStep5, y), tabWide5, "GLOBAL", GroupWeather, "The planet as a whole. The model of the planet's weather that the clouds, the precipitation and the surface effects are driven by.");
            AddTab(new Vector2(tabFirst5 + 3f * tabStep5, y), tabWide5, "SETTINGS", GroupStatus, "How the plugin runs: whether the weather goes on while the game is paused, which way the cloud is drawn, the switches for finding faults, and what the plugin is doing right now.");
            AddTab(new Vector2(tabFirst5 + 4f * tabStep5, y), tabWide5, "PERFORMANCE", GroupPerf, "What the picture costs: one slider for quality against speed, a row for each thing that can give up a little for it, and how fast the game is drawing.");
            y += 0.030f;
        }

        private void PlayerPage(ref float y)
        {
            AddSection(ref y, "Helmet visor");
            AddToggle(ref y, "Visor", () => WeatherState.RainVisor, v => WeatherState.RainVisor = v,
                "The helmet visor in first person. Off: none of it.");
            AddSlider(ref y, "Visor frame", 0f, 1.5f, 2, () => WeatherState.VisorFrame, v => WeatherState.VisorFrame = v, 0.6216f, null,
                "How strongly the visor's frame and tint show.");
            AddSlider(ref y, "Visor blur", 0f, 5f, 2, () => WeatherState.VisorFocus, v => WeatherState.VisorFocus = v, 0.2439f, null,
                "How out of focus things on the visor are.");
            AddSlider(ref y, "Visor shake", 0f, 4f, 2, () => WeatherState.VisorShake, v => WeatherState.VisorShake = v, 1.7556f, null,
                "Trembling of the visor in strong wind.");
            AddSlider(ref y, "Colour fringe", 0f, 3f, 2, () => WeatherState.VisorFringe, v => WeatherState.VisorFringe = v, 0.2076f, null,
                "Colour fringes towards the visor's edge. 0: none.");
            AddSlider(ref y, "Visor scratches", 0f, 3f, 2, () => WeatherState.VisorGlare, v => WeatherState.VisorGlare = v, 0.177f, null,
                "Fine scratches that light up round lamps. 0: none.");
            AddSlider(ref y, "Breath mist", 0f, 6f, 2, () => WeatherState.VisorBreathAuto ? WeatherState.VisorBreathNow : WeatherState.VisorBreath, v => WeatherState.VisorBreath = v, 2f,
                new AutoSwitch(() => WeatherState.VisorBreathAuto, v => WeatherState.VisorBreathAuto = v),
                "Your breath fogging the visor. AUTO: by how damp the air is.");
            AddSlider(ref y, "Breath mist reach", 0f, 1f, 2, () => WeatherState.VisorBreathSpread, v => WeatherState.VisorBreathSpread = v, 0f, null,
                "0: a patch at the mouth. 1: the whole visor.");
            AddSlider(ref y, "Visor frost", 0f, 2f, 2, () => WeatherState.VisorFrost, v => WeatherState.VisorFrost = v, 1f, null,
                "Mist and grain that rain leaves on the visor. 0: none.");
            AddSlider(ref y, "Visor frost grain", 0f, 2f, 2, () => WeatherState.VisorFrostGrain, v => WeatherState.VisorFrostGrain = v, 1f, null,
                "How grainy that frost is. 0: a smooth mist only.");
            AddSlider(ref y, "Frost build-up (s)", 5f, 300f, 0, () => WeatherState.VisorFrostBuild, v => WeatherState.VisorFrostBuild = v, 45f, null,
                "Seconds in heavy rain until the visor is nearly frosted over.");
            AddSlider(ref y, "Frost fade (s)", 5f, 300f, 0, () => WeatherState.VisorFrostFade, v => WeatherState.VisorFrostFade = v, 40f, null,
                "Seconds until the frost has gone, once out of the rain.");
            AddSlider(ref y, "Visor scale", 0.55f, 3f, 2, () => WeatherState.RainVisorScale, v => WeatherState.RainVisorScale = v, 0.9097f, null,
                "How large drops and grime on the visor look.");
            AddSlider(ref y, "Head bob", 0f, 2f, 2, () => WeatherState.RainVisorBob, v => WeatherState.RainVisorBob = v, 0.4448f, null,
                "How much the visor moves as your head moves.");
            AddSlider(ref y, "Visor weather (test)", 0f, 1f, 2, () => WeatherState.VisorHand, v => WeatherState.VisorHand = v, 1f,
                new AutoSwitch(() => WeatherState.VisorAuto, v => WeatherState.VisorAuto = v),
                "AUTO: as it falls on you. Off: this much, for trying things.");

            AddSection(ref y, "Wind and thunder");
            AddSlider(ref y, "Wind volume", 0f, 2f, 2, () => WeatherState.WindVolume, v => WeatherState.WindVolume = v, 0.6f, null,
                "How loud the wind is.");
            AddSlider(ref y, "High wind sound from (m)", 0f, 12000f, 0, () => WeatherState.WindHighGround, v => WeatherState.WindHighGround = v, 3000f, null,
                "Ground height where wind sounds bare.");
            AddToggle(ref y, "Headphones", () => WeatherState.ThunderHeadphones, v => WeatherState.ThunderHeadphones = v,
                "On: thunder made for headphones. Off: for speakers.");
            AddSlider(ref y, "Thunder crack", 0f, 3f, 2, () => WeatherState.ThunderCrack, v => WeatherState.ThunderCrack = v, 1f, null,
                "How sharp near thunder starts.");
            AddSlider(ref y, "Thunder peals", 0f, 3f, 2, () => WeatherState.ThunderPeals, v => WeatherState.ThunderPeals = v, 1.0042f, null,
                "How much thunder comes in claps.");
            AddSlider(ref y, "Thunder width", 0f, 2f, 2, () => WeatherState.ThunderWidth, v => WeatherState.ThunderWidth = v, 1.3557f, null,
                "How wide thunder sounds.");
            AddSlider(ref y, "Thunder volume", 0f, 2f, 2, () => WeatherState.ThunderVolume, v => WeatherState.ThunderVolume = v, 2f, null,
                "How loud thunder is.");

            MaterialPicker(ref y);
            if (_playerKind == KindRain)
            {
                AddSection(ref y, "Rain: on the visor");
                AddSlider(ref y, "Visor rain (x)", 0f, 5f, 2, () => WeatherState.RainVisorAmount, v => WeatherState.RainVisorAmount = v, 5f, null,
                    "How much rain lands on the visor. 1 is normal.");
                AddSlider(ref y, "Visor bending", 0f, 20f, 1, () => WeatherState.RainVisorBend, v => WeatherState.RainVisorBend = v, 9.5948f, null,
                    "How far water on the visor bends the view. 0: none.");
                AddSlider(ref y, "Rain sound", 0f, 2f, 2, () => WeatherState.RainVolume, v => WeatherState.RainVolume = v, 0.6368f, null,
                    "General rain around the camera. Still audible indoors. Zero mutes this layer.");
                AddSlider(ref y, "Local rain", 0f, 2f, 2, () => WeatherState.LocalRainVolume, v => WeatherState.LocalRainVolume = v, 0.6f, null,
                    "Recorded rain at your character. Under cover it changes to the interior sound. Zero mutes both.");
                AddSlider(ref y, "Interior rain (x)", 0f, 2f, 2, () => WeatherState.InteriorRainVolume, v => WeatherState.InteriorRainVolume = v, 1f, null,
                    "Rain heard from under cover: a sealed room, a roof or a sealed cockpit. Times Local rain. 1 is normal.");
                AddDropdown(ref y, "Interior rain sound", LocalWeatherSound.InsideNames, () => WeatherState.InteriorRainSound, v => WeatherState.InteriorRainSound = v,
                    "Which recording is heard from under cover. Wet has the echo of a large room. Changes over in half a second.");
                AddSlider(ref y, "Interior rain in gusts", 0f, 3f, 2, () => WeatherState.InteriorRainGusts, v => WeatherState.InteriorRainGusts = v, 1f, null,
                    "How much the interior rain swells and sinks as gusts pass over you. 0: even. 1 is normal, 3 is strong.");
                AddSlider(ref y, "Indoor rain by distance", 0f, 2f, 2, () => WeatherState.IndoorRainNear, v => WeatherState.IndoorRainNear = v, 1f, null,
                    "Under cover the rain grows quieter and duller the further you are from the open, and is heard from the side the opening is on. 0: the same everywhere under cover. 1 is normal.");
                AddSlider(ref y, "Rain sound direction", 0f, 2f, 2, () => WeatherState.RainSoundDirection, v => WeatherState.RainSoundDirection = v, 1f, null,
                    "A gust's heavier rain is a little louder on the side it is on as it passes. Moves Local rain, and Interior rain half as much. As loud as before. 0: none.");
            }
            else if (_playerKind == KindSnow)
            {
                AddSection(ref y, "Visor: snowflakes");
                AddSlider(ref y, "Visor snow (x)", 0f, 3f, 2, () => WeatherState.VisorSnow, v => WeatherState.VisorSnow = v, 3f, null,
                    "How much snow lands on the visor. Set to zero to clear it.");
                AddSlider(ref y, "Visor snow thickness", 0.3f, 3f, 2, () => WeatherState.VisorSnowDeep, v => WeatherState.VisorSnowDeep = v, 2.1964f, null,
                    "How thick each flake lies on the visor.");
                AddSlider(ref y, "Visor flake size", 0.3f, 4f, 2, () => WeatherState.VisorSnowSize, v => WeatherState.VisorSnowSize = v, 0.5711f, null,
                    "Changing size clears old deposits so new flakes show at the selected size.");
                AddSlider(ref y, "Visor flake sharpness", 0f, 1f, 2, () => WeatherState.VisorSnowSharp, v => WeatherState.VisorSnowSharp = v, 1f, null,
                    "0: soft smears. 1: white with a crisp edge.");
                AddSlider(ref y, "Visor flake melt (s)", 2f, 600f, 0, () => WeatherState.VisorSnowMelt, v => WeatherState.VisorSnowMelt = v, 600f, null,
                    "How long a flake lasts on the visor.");
                AddSlider(ref y, "Snow hiss", 0f, 2f, 2, () => WeatherState.SnowVolume, v => WeatherState.SnowVolume = v, 0.4f, null,
                    "Soft hiss of flakes reaching you and snow blowing past your feet. Zero mutes it.");

                AddSection(ref y, "Visor: ice");
                AddSlider(ref y, "Visor ice", 0f, 2f, 2, () => WeatherState.VisorIce, v => WeatherState.VisorIce = v, 1.2904f, null,
                    "Ice growing on the visor in the cold. 0: none.");
                AddSlider(ref y, "Ice build time (s)", 2f, 600f, 0, () => WeatherState.VisorIceSeconds, v => WeatherState.VisorIceSeconds = v, 60f, null,
                    "Seconds for ice to cover the visor.");
                AddDropdown(ref y, "Ice kind", new[] { "By the conditions", "Ferns only", "Plates only", "Rime only" },
                    () => WeatherState.IceKind, choice => WeatherState.IceKind = choice,
                    "What the visor ice grows as.");
                AddSlider(ref y, "Ice cloudiness", 0f, 1.5f, 2, () => WeatherState.IceOpacity, v => WeatherState.IceOpacity = v, 0.7962f, null,
                    "How much the ice clouds the view.");
                AddSlider(ref y, "Ice bending", 0f, 5f, 2, () => WeatherState.IceDistortion, v => WeatherState.IceDistortion = v, 1f, null,
                    "How far the ice bends the view. 0: none.");
                AddSlider(ref y, "Crystal size", 0.25f, 4f, 2, () => WeatherState.IceCrystal, v => WeatherState.IceCrystal = v, 1f, null,
                    "Size of the ice crystals.");
                AddSlider(ref y, "Rime", 0f, 2f, 2, () => WeatherState.IcePatches, v => WeatherState.IcePatches = v, 1f, null,
                    "Fine frosted patches between crystals. 0: none.");
            }
            else
            {
                AddSection(ref y, "Visor dust");
                string[] dirtFiles = Visor.DirtNames();
                var dirtNames = new string[dirtFiles.Length + 1];
                dirtNames[0] = "Built-in pattern";
                for (int i = 0; i < dirtFiles.Length; i++)
                    dirtNames[i + 1] = System.IO.Path.GetFileNameWithoutExtension(dirtFiles[i]);
                AddDropdown(ref y, "Grime picture", dirtNames,
                    () =>
                    {
                        int at = Array.FindIndex(dirtFiles, f => string.Equals(f, WeatherState.VisorDirt, StringComparison.OrdinalIgnoreCase));
                        return at + 1;
                    },
                    choice => WeatherState.VisorDirt = choice <= 0 || choice > dirtFiles.Length ? "" : dirtFiles[choice - 1],
                    "Picture the grime is drawn from. Add your own to the LensDirt folder.");
                AddSlider(ref y, "Visor grime", 0f, 2f, 2, () => WeatherState.VisorGrime, v => WeatherState.VisorGrime = v, 1.4619f, null,
                    "Dust on the visor around bright lights. This pattern remains visible in any weather.");
            }
        }

        private void SurfacePage(ref float y)
        {
            int kind = _surfaceKind;
            bool rain = kind == KindRain;
            Material material = Materials.OnPage(kind);
            string kindName = material.Key;

            AddSection(ref y, "Surface coverage");
            AddSlider(ref y, "Strength", 0f, 1f, 2, () => WeatherState.Intensity, v => WeatherState.Intensity = v, 0f,
                new AutoSwitch(() => WeatherState.IntensityAuto, v => WeatherState.IntensityAuto = v),
                "How hard it is falling here, 0 to 1. AUTO: from the weather where you stand. Off: set by hand, for trying things.");
            AddToggle(ref y, "Rain or snow by warmth", () => WeatherState.TypeAuto, v => WeatherState.TypeAuto = v,
                "Snow at freezing and under, rain above. Off: what you picked stays.");
            AddToggle(ref y, "Sealed rooms dry", () => WeatherState.ShelterEnabled, v => WeatherState.ShelterEnabled = v,
                "Nothing collects inside airtight rooms.");
            AddToggle(ref y, "Roofs keep it off", () => WeatherState.RoofShelter, v => WeatherState.RoofShelter = v,
                "Anything under a block stays dry.");
            AddToggle(ref y, "On terrain too", () => WeatherState.TerrainEnabled, v => WeatherState.TerrainEnabled = v,
                "Draw rain, snow and dust on the ground too.");

            MaterialPicker(ref y);
            AddToggle(ref y, "Use " + kindName, () => Materials.Now == material, v =>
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
                "Make this what falls now, whatever the warmth. Turns \"Rain or snow by warmth\" off.");
            if (kind == KindSnow)
            {
                AddSection(ref y, "3D snow");
                AddToggle(ref y, "3D snow", () => WeatherState.Snow3D, v => WeatherState.Snow3D = v,
                    "Snow on the ground gets real depth: it rises as it falls, takes prints, trails and drifts. Off: painted on. What lies is still counted, so it is back at its height at once; marks and drifts are let go of.", Faults.Snow3D, Faults.SnowPrints, Faults.SnowCarve);
                AddSlider(ref y, "Snow depth (x)", 0f, 3f, 2, () => WeatherState.Snow3DDepth, v => WeatherState.Snow3DDepth = v, 1f, null,
                    "How deep the snow lies for what has fallen. 1: natural.");
                AddSlider(ref y, "Depth on planet snow (cm)", 0f, 60f, 0, () => WeatherState.Snow3DOwn, v => WeatherState.Snow3DOwn = v, 25f, null,
                    "Soft snow that always lies on the planet's own snow, for feet and wheels to sink into. New snow comes on top. \"Snow depth\" multiplies it too.");
                AddSlider(ref y, "Footprints (x)", 0f, 2f, 2, () => WeatherState.Snow3DPrints, v => WeatherState.Snow3DPrints = v, 1f, null,
                    "How deep feet, wheels and landing gear press into it. 1: natural. 0: no prints.");
                AddSlider(ref y, "Drifts (x)", 0f, 2f, 2, () => WeatherState.Snow3DDrifts, v => WeatherState.Snow3DDrifts = v, 1f, null,
                    "How much the wind piles snow up behind things. 1: natural. 0: none.");
                AddSlider(ref y, "Snow surface relief (x)", 0f, 2f, 2, () => WeatherState.Snow3DRelief, v => WeatherState.Snow3DRelief = v, 1f, null,
                    "How high ripples, drifts and hollows stand in open snow. Which there are follows from the weather that lay on it. 1: natural. 0: even.");
                AddSlider(ref y, "Light through snow (x)", 0f, 2f, 2, () => WeatherState.Snow3DLight, v => WeatherState.Snow3DLight = v, 1f, null,
                    "Sunlight that glows through thin edges and the rims of prints. 1: natural. 0: none.");
                AddSlider(ref y, "3D snow distance (x)", 0.25f, 2f, 2, () => WeatherState.Snow3DFar, v => WeatherState.Snow3DFar = v, 1f, null,
                    "How far off snow has real depth. Further away it is painted. Less costs less.");
            }

            AddSection(ref y, material.BuildUpHeading);
            AddSlider(ref y, "Cover time (s)", 2f, 300f, 0, () => WeatherState.BuildOf(material), v => WeatherState.BuildSeconds = v, 59.3357f,
                new AutoSwitch(() => WeatherState.BuildAuto, v => WeatherState.BuildAuto = v),
                "Seconds to cover a surface in the heaviest fall. Lighter falls take longer. AUTO: by the material.");
            if (rain)
            {
                AddSubtitle(ref y, "Wet surfaces");
                AddSlider(ref y, "Wet gloss", 0f, 1f, 2, () => WeatherState.WetSheen, v => WeatherState.WetSheen = v, 0.3551f, null,
                    "How glossy wet surfaces are, short of puddles. Low: damp and dull. High: nearly a mirror.");
                AddSlider(ref y, "Wet shine distance (m)", 0f, 5000f, 0, () => WeatherState.WetShineFar, v => WeatherState.WetShineFar = v, 600f, null,
                    "How far off wet ground still shines. 0: at any distance.");
                AddSlider(ref y, "Dry under cover", 0f, 1f, 2, () => WeatherState.WetKeeps, v => WeatherState.WetKeeps = v, 1f, null,
                    "1: dry under roofs, ships and overhangs. 0: wet everywhere alike.");
                AddSlider(ref y, "Wet reflection", 0f, 8f, 2, () => WeatherState.SkyMirrorDull, v => WeatherState.SkyMirrorDull = v, 2.5797f, null,
                    "How bright the sky shows in wet rock, paint, metal. Needs Sky light (LIGHTING).");

                AddSubtitle(ref y, "Puddles");
                AddSlider(ref y, "Puddles", 0f, 3f, 2, () => WeatherState.Puddles, v => WeatherState.Puddles = v, 1f, null,
                    "How soon puddles come as it wets. 0: no puddles.");
                AddSlider(ref y, "Puddle cover", 0f, 1f, 2, () => WeatherState.PuddleCover, v => WeatherState.PuddleCover = v, 0.4287f, null,
                    "How much of flat ground is under water when soaked.");
                AddSlider(ref y, "Puddle size", 0.1f, 20f, 2, () => WeatherState.PuddleSize, v => WeatherState.PuddleSize = v, 4.119f, null,
                    "Size of the pools. Cover stays the same.");
                AddSlider(ref y, "Puddle edge roughness", 0f, 2f, 2, () => WeatherState.PuddleEdge, v => WeatherState.PuddleEdge = v, 1f, null,
                    "How ragged the water's edge is, by the bumps of the ground. 0: smooth.");
                AddSlider(ref y, "Puddle wet margin", 0f, 2f, 2, () => WeatherState.PuddleMargin, v => WeatherState.PuddleMargin = v, 1f, null,
                    "How far dark, patchily shining ground reaches round puddles. 0: none.");
                AddSlider(ref y, "Wind ripples", 0f, 2f, 2, () => WeatherState.WindRipples, v => WeatherState.WindRipples = v, 1f, null,
                    "Small waves on puddles, stronger in wind. 0: always still.");
                AddSlider(ref y, "Puddle reflection", 0f, 100f, 1, () => WeatherState.SkyMirror, v => WeatherState.SkyMirror = v, 22.4427f, null,
                    "How bright the sky shows in standing water. Needs Sky light (LIGHTING).");
                AddSlider(ref y, "Puddle sharpness", 0.1f, 8f, 2, () => WeatherState.SkyMirrorSharp, v => WeatherState.SkyMirrorSharp = v, 1.0985f, null,
                    "How sharp the sky is in standing water.");
                AddSlider(ref y, "Puddle ripples", 0f, 2f, 2, () => WeatherState.PuddleRipples, v => WeatherState.PuddleRipples = v, 1f, null,
                    "Rings that falling rain makes in puddles. They break up what is mirrored, more in heavier rain, and never under a roof. 0: none.");
            }

            AddSlider(ref y, "Clear time (s)", 2f, 900f, 0, () => WeatherState.FadeOf(material), v => WeatherState.FadeSeconds = v, 120f,
                new AutoSwitch(() => WeatherState.FadeAuto, v => WeatherState.FadeAuto = v),
                "Seconds to clear once nothing lands. AUTO: by wind, sun and warmth.");

            if (!rain)
            {
                AddSlider(ref y, "Rain washes off", 0f, 5f, 2, () => WeatherState.RainWashes, v => WeatherState.RainWashes = v, 1f, null,
                    "How fast rain takes snow and dust off.");
            }

            if (kind == KindSnow)
            {
                AddSlider(ref y, "Ground snow brightness", 0.6f, 8f, 2, () => WeatherState.SnowBright, v => WeatherState.SnowBright = v, 8f, null,
                    "How bright snow on the ground is. 1: the game's own. ~2.2: white.");
                AddSlider(ref y, "Light in fallen snow (x)", 0f, 2f, 2, () => WeatherState.SnowLightOurs, v => WeatherState.SnowLightOurs = v, 0f, null,
                    "How far light sinks into the snow this mod lays, and glows out again: soft shade on small shapes, blue in hollows, brighter towards a low sun. 0: off. 1: as in real snow. Costs about 1 ms at 4K with snow filling the view, a little more above 1.");
                AddSlider(ref y, "Light in planet snow (x)", 0f, 2f, 2, () => WeatherState.SnowLightPlanet, v => WeatherState.SnowLightPlanet = v, 0f, null,
                    "The same for snow that is part of the planet's own ground, at the same cost. Ice is left as it is.");
                AddSlider(ref y, "Snow sparkle (x)", 0f, 2f, 2, () => WeatherState.SnowLightSparkle, v => WeatherState.SnowLightSparkle = v, 0f, null,
                    "Tiny glints from crystals on both kinds of snow, close by, in direct sun or moonlight. Less on thawing or wet snow. 0: off.");
            }

            // (A material's own rows that the table lays out: Materials.cs, MaterialRows.cs.)
            Rows(ref y, material, MenuPage.Surface);

            if (rain)
            {
                AddSection(ref y, "Rain: drops");
                AddSlider(ref y, "Streak wind (m/s)", 10f, 100f, 0, () => WeatherState.RainPeakWind, v => WeatherState.RainPeakWind = v, 100f, null,
                    "Wind at which drops on surfaces run as streaks.");
                AddSlider(ref y, "Drop size", 0.4f, 3f, 2, () => WeatherState.RainDropSize, v => WeatherState.RainDropSize = v, 0.5816f, null,
                    "Size of drops on surfaces. 1 is normal.");
                if (DropSim.Sized(0, out _))
                {
                    AddSlider(ref y, "Near drop size (x)", 0.5f, 5f, 2, () => WeatherState.RainDropNear, v => WeatherState.RainDropNear = v, 1f, null,
                        "Drops on windows close by, against their usual size: larger and fewer, or smaller and more. " + (DropSim.Sized(2, out _) ? "It goes for windows within 2 metres. With 2 sets of drop maps, about 5 makes them as large as those further off." : "With the sets as they are now, it goes for all windows.") + SizeHeld);
                    SizeShown(0);
                }

                if (DropSim.Sized(1, out _))
                {
                    AddSlider(ref y, "Middle drop size (x)", 0.5f, 3f, 2, () => WeatherState.RainDropMiddle, v => WeatherState.RainDropMiddle = v, 1f, null,
                        "The same for windows from 2 to 5 metres off." + SizeHeld);
                    SizeShown(1);
                }

                if (DropSim.Sized(2, out _))
                {
                    AddSlider(ref y, "Far drop size (x)", 0.3f, 2f, 2, () => WeatherState.RainDropFar, v => WeatherState.RainDropFar = v, 1f, null,
                        "The same for windows further off than that. With 2 sets of drop maps, smaller ones need \"Drops fade from\" (Performance) set nearer: the far map then covers less and is finer." + SizeHeld);
                    SizeShown(2);
                    AddSlider(ref y, "Drop size blend", 0.1f, 0.95f, 2, () => WeatherState.RainDropBlend, v => WeatherState.RainDropBlend = v, 0.6f, null,
                        "How gradually drops change size as you walk up to a window. Low: within a step, about 2 metres off. High: all the way to the glass.");
                }

                AddSlider(ref y, "Size spread", 0f, 2f, 2, () => WeatherState.RainSpread, v => WeatherState.RainSpread = v, 0.4583f, null,
                    "How different drops are in size. 0: alike. 2: running drops to 9 mm.");
                AddSlider(ref y, "Small drop grip", 0f, 2f, 2, () => WeatherState.RainSmallGrip, v => WeatherState.RainSmallGrip = v, 1.7247f, null,
                    "How much harder small drops cling. 0: all let go alike.");
                AddSlider(ref y, "Drop friction", 0.25f, 4f, 2, () => WeatherState.RainFriction, v => WeatherState.RainFriction = v, 1.1222f, null,
                    "Higher: drops run slower and later.");
                AddSlider(ref y, "Drop wander", 0f, 2f, 2, () => WeatherState.RainWander, v => WeatherState.RainWander = v, 0.3835f, null,
                    "How much running drops wander. 0: straight.");
                AddSlider(ref y, "Trail kinks", 0f, 2f, 2, () => WeatherState.RainJag, v => WeatherState.RainJag = v, 0.3426f, null,
                    "How sharply running drops kink. 0: smooth.");
                AddSlider(ref y, "Run unevenness", 0f, 1.5f, 2, () => WeatherState.RainVary, v => WeatherState.RainVary = v, 1.1005f, null,
                    "How unevenly drops run. 0: even.");
                AddSlider(ref y, "Drops landing", 0f, 20f, 2,
                    () => WeatherState.RainDropAmountAuto ? WeatherState.RainDropAmountNow : WeatherState.RainDropAmount,
                    v => WeatherState.RainDropAmount = v, 15f,
                    new AutoSwitch(() => WeatherState.RainDropAmountAuto, v => WeatherState.RainDropAmountAuto = v),
                    "How fast drops land on surfaces. AUTO: by how hard it rains.");
                AddSlider(ref y, "Drops on glass (x)", 0f, 10f, 2, () => WeatherState.GlassAmount, v => WeatherState.GlassAmount = v, 1f, null,
                    "Extra scale on drops landing on glass. 1: as on other surfaces.");
                AddSlider(ref y, "Gust bursts on glass (x)", 0f, 2f, 2, () => WeatherState.GlassBursts, v => WeatherState.GlassBursts = v, 1f, null,
                    "How far windows and the visor follow each gust: a burst of drops as it hits, running drops blown aside, fewer after it. 0: hardly. 1: as the rain and wind outside.");

                AddSlider(ref y, "Spray", 0f, 1f, 2, () => WeatherState.RainLee, v => WeatherState.RainLee = v, 0.1856f, null,
                    "Rain that still reaches surfaces facing away.");

                AddSection(ref y, "Rain: glass");
                AddSlider(ref y, "Glass bending", 0f, 3f, 2, () => WeatherState.RainBend, v => WeatherState.RainBend = v, 1.139f, null,
                    "How far water on glass bends the view. 0: none.");
                AddSlider(ref y, "Lamp glints", 0f, 5f, 2, () => WeatherState.RainGlint, v => WeatherState.RainGlint = v, 5f, null,
                    "How strongly drops on glass catch lamps.");
                AddSlider(ref y, "Glass mist", 0f, 1f, 2, () => WeatherState.RainMist, v => WeatherState.RainMist = v, 0.6574f, null,
                    "Soft blur between drops where rain reaches windows. 0: none. The visor has its own: Player, Visor frost.");
                AddSlider(ref y, "Glass grain", 0f, 1f, 2, () => WeatherState.RainFrost, v => WeatherState.RainFrost = v, 0.1346f, null,
                    "Fine ripple distortion between drops on wet windows. 0: none. The visor has its own: Player, Visor frost grain.");
                AddSlider(ref y, "Mist & grain time (s)", 1f, 15f, 1, () => WeatherState.RainFrostSeconds, v => WeatherState.RainFrostSeconds = v, 9.4892f, null,
                    "Seconds for mist and grain to gather on windows. The visor has its own: Player, Frost build-up.");
                AddSlider(ref y, "Grain wind hold", 0.25f, 6f, 2, () => WeatherState.RainFrostHold, v => WeatherState.RainFrostHold = v, 3.948f, null,
                    "How much wind the grain on windows survives. 1 is normal.");
                AddToggle(ref y, "Exact surface angles", () => WeatherState.RainDetailedSurfaces, v => WeatherState.RainDetailedSurfaces = v,
                    "Read which way glass really faces. Off: cheaper, grid axes only.");
                AddToggle(ref y, "Drops on glass only", () => WeatherState.RainGlassOnly, v => WeatherState.RainGlassOnly = v,
                    "Draw drops only on glass. Cheaper.");
            }
        }

        // The sizes of drops by set (DropSim.Sized). What is written beside the slider is the size there is: a map can stop short of what is set.
        private const string SizeHeld = " At \"min\" or \"max\" the map can show no smaller or no larger ones.";

        private void SizeShown(int row)
        {
            SliderBinding slider = _sliders[_sliders.Count - 1];
            slider.Live = true;
            slider.Show = () =>
            {
                float set = row == 0 ? WeatherState.RainDropNear : row == 1 ? WeatherState.RainDropMiddle : WeatherState.RainDropFar;
                DropSim.Sized(row, out float times);
                return times.ToString("0.00", CultureInfo.InvariantCulture) + (times > set + 0.005f ? " min" : times < set - 0.005f ? " max" : "");
            };
        }

        // Which of those rows there are.
        private static int SizeRows() => (DropSim.Sized(0, out _) ? 1 : 0) + (DropSim.Sized(1, out _) ? 2 : 0) + (DropSim.Sized(2, out _) ? 4 : 0);

        // Everything under WEATHER SYSTEMS. Clouds and storm systems will be set up here.
        private void WeatherPage(ref float y)
        {
            AddSection(ref y, "The weather now");
            AddWeatherNow(ref y);

            // The controls. At 1 the weather is the planet's own. Each multiplies one thing the weather does by itself; ten of them go from the least to the most that still looks right (SettingCurve). (The numbers in the hints are of the game's 60 km planets, measured: tools\controls-check.ps1.)
            AddSubtitle(ref y, "The weather as a whole");
            AddSlider(ref y, "Moisture (x)", 0f, 3f, 2, () => WeatherState.ModelMoisture, v => WeatherState.ModelMoisture = v, 1f, null,
                "How much water the air holds.\n0: dry, half the sky clear and little rain. 3: grey and wet nearly everywhere.");
            AddSlider(ref y, "Rain and snow (x)", 0f, 3f, 2, () => WeatherState.ModelRain, v => WeatherState.ModelRain = v, 1f, null,
                "How hard it falls from the same clouds.\n0: nothing falls. 3: twice as hard, and as that dries the air, fewer thunderstorms.");
            AddSlider(ref y, "Wind (x)", 0f, 3f, 2, () => WeatherState.ModelWind, v => WeatherState.ModelWind = v, 1f, null,
                "How hard it blows, low and high.\n0: a third of the planet's own wind, and hardly any long rain. 3: nearly twice its own, and more rain in the lows.");
            Marked(SliderMarks.Wind, nameof(WeatherState.ModelWind));
            AddSlider(ref y, "Warmth (x)", 0f, 3f, 2, () => WeatherState.ModelHeat, v => WeatherState.ModelHeat = v, 1f, null,
                "How much the sun warms the land.\n0: a cold planet with snow, few lows and next to no thunderstorms. 3: a hot one with more showers, storms and lows.");
            AddSlider(ref y, "High cloud (x)", 0f, 3f, 2, () => WeatherState.ModelHigh, v => WeatherState.ModelHigh = v, 1f, null,
                "How much thin ice cloud there is high up, by itself and round storms and lows. 0: none.\nIts fibres are under Clouds, High clouds.");
            AddSlider(ref y, "Dust storms (x)", 0f, 3f, 2, () => WeatherState.ModelDust, v => WeatherState.ModelDust = v, 1f, null,
                "Dust lifted from dry ground by strong wind.\n0: none. Under 1/2 it takes stronger gusts as well. Damp, sheltered valleys lift less.");
            AddSlider(ref y, "Planet spin (x)", 0f, 3f, 2, () => WeatherState.ModelSpin, v => WeatherState.ModelSpin = v, 1f, null,
                "How strongly the planet's turning bends the wind into belts and round lows.\n0: half its own. 3: two and a half times. A mild change.");

            AddSubtitle(ref y, "Heaps, showers and thunderstorms");
            AddSlider(ref y, "Heaps and showers (x)", 0f, 3f, 2, () => WeatherState.ModelRising, v => WeatherState.ModelRising = v, 1f, null,
                "How strongly the air rises over warm ground.\n0: flat sheets and hardly a shower. 3: more and larger showers, all day. For lightning use Thunderstorms.");
            AddSlider(ref y, "Thunderstorms (x)", 0f, 3f, 2, () => WeatherState.ModelInstability, v => WeatherState.ModelInstability = v, 1f, null,
                "How cold the air above is, and so how many tall heaps become thunderstorms with an anvil. Most in hot, wet country, some along the fronts of lows, some at night.\n0: none at all. 3: many more.");
            AddSlider(ref y, "Lid on heaps (x)", 0f, 3f, 2, () => WeatherState.ModelLid, v => WeatherState.ModelLid = v, 1f, null,
                "Warm air above that heaps must break through.\n0: weak, more showers and thunderstorms. 3: strong, heaps stay small and fewer break through.");
            AddSlider(ref y, "Cloud size (x)", 0.25f, 3f, 2, () => WeatherState.WxCellSize, v => WeatherState.WxCellSize = v, 1f, null,
                "How far apart heaps and storms stand, and so how big they are.\nLowest: half as big, many small ones. 3: over half as big again, fewer.");
            AddSlider(ref y, "Cloud life (x)", 0.1f, 4f, 2, () => WeatherState.WxCellLife, v => WeatherState.WxCellLife = v, 1f, null,
                "How long each cloud lives.\nLowest: a third as long, the sky changes fast. 4: nearly twice as long.");
            Marked(SliderMarks.CellLife, nameof(WeatherState.WxCellLife));

            AddSubtitle(ref y, "Lows, the great storms");
            AddSlider(ref y, "Lows (x)", 0f, 3f, 2, () => WeatherState.ModelLowsLikely, v => WeatherState.ModelLowsLikely = v, 1f, null,
                "How many lows there are: wide grey cloud with hours of rain or snow.\n0: none. 3: a third more, for they share the same warmth and water.");
            Marked(SliderMarks.LowsLikely, nameof(WeatherState.ModelLowsLikely));
            AddSlider(ref y, "Low size (x)", 0f, 3f, 2, () => WeatherState.ModelLowsSize, v => WeatherState.ModelLowsSize = v, 1f, null,
                "How wide each low and its rain is.\n0: less than half as wide. 3: over twice as wide, and fewer.");
            Marked(SliderMarks.LowsSize, nameof(WeatherState.ModelLowsSize));
            AddSlider(ref y, "Low strength (x)", 0f, 3f, 2, () => WeatherState.ModelLowsStrength, v => WeatherState.ModelLowsStrength = v, 1f, null,
                "How deep each low is: the wind round it and the rain along its fronts.\n0: a third as strong. 3: over twice as strong.");
            Marked(SliderMarks.LowsStrength, nameof(WeatherState.ModelLowsStrength));
            AddSlider(ref y, "Spiral arms (x)", 0f, 2f, 2, () => WeatherState.ModelArms, v => WeatherState.ModelArms = v, 1f, null,
                "Winds the cloud of each low into arms that trail the way it turns, with gaps between them and a clearer middle. The rain stays under closed cloud. Over 1: plainer arms, but shorter spells of overcast. 0: no arms.");
            AddSlider(ref y, "Broken tops (x)", 0f, 2f, 2, () => WeatherState.ModelBreaks, v => WeatherState.ModelBreaks = v, 1f, null,
                "Breaks the top and sides of overcast into towers, turrets and steps, in lows and everywhere else. The underside stays whole. 0: one smooth slab.");

            AddSection(ref y, "Planet weather model");
            AddToggle(ref y, "Weather", () => WeatherState.SkyModel, v => WeatherState.SkyModel = v,
                "The planet's weather and its sky. Off: none of it is drawn.", Faults.Model, Faults.NewModel, Faults.NewClouds);
            AddToggle(ref y, "Model drives the weather here", () => WeatherState.SkyDrive, v => WeatherState.SkyDrive = v,
                "The model sets the storm strength where you are from the rain on its map: under a raining part of the map the surface effects come on, at the strength the map has, and ease off as it passes. Wind set to auto takes its direction and speed from the model too. The Intensity slider does nothing while this is on; your own setting comes back when it is turned off.");
            AddRatioSlider(ref y, "Time speed (x)", 2000f, () => WeatherState.SkySpeed, v => WeatherState.SkySpeed = v, 1f,
                "How fast the weather runs. 1: real pace. 0: stopped.\nOver 1 the weather's days go by as fast; the sun in the sky keeps its pace.");
            AddSlider(ref y, "Weather depth (x)", 0f, 2f, 2, () => WeatherState.WeatherDepth, v => WeatherState.WeatherDepth = v, 1f, null,
                "How deep the weather is: how high towers stand and how far apart clouds are.\n0: a little over half of what suits the planet, more and smaller storms. 2: nearly half as deep again, fewer and larger ones.");
            AddUsed(y - SliderRow, () => "in all x" + Resolved.Now.Planet.AirDepth.ToString("0.##", CultureInfo.InvariantCulture));

            y += 0.004f;
            MyGuiControlLabel model = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            model.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(model);
            // (First the weather in plain words, where the camera is, or that there is no air for any: WeatherWords.cs. Then what the colours on the planet stand for, if any are shown, and the model's own figures.)
            _readouts.Add(new ReadoutBinding(model, () => { string legend = ConditionViews.Legend(WeatherState.SkyShow); return WeatherFigures(legend.Length > 0 ? legend + "\n" : legend); }));
            y += 0.17f;
        }

        // Everything under CLOUDS: how the weather model's map is drawn as cloud (Sky.cs).
        private void CloudsPage(ref float y)
        {
            AddSection(ref y, "Distant clouds");
            AddSlider(ref y, "Flat far cloud from (x)", 0.25f, 2f, 2, () => WeatherState.FlatFarCloud, v => WeatherState.FlatFarCloud = v, 1f, null,
                "At 1, clouds flatten between 0.84 and 1.9 planet radii from the camera. Fully right turns distance flattening off, including at the horizon. Off also clears the smooth fill at the horizon. Tiny clouds can still blend when looking down from orbit.");
            _sliders[_sliders.Count - 1].Show = () => CloudMaps.FlatFadeOff(WeatherState.FlatFarCloud)
                ? "Off" : WeatherState.FlatFarCloud.ToString("F2", CultureInfo.InvariantCulture);

            AddSection(ref y, "Cloud edges");
            AddToggle(ref y, "Show cloud types", () => WeatherState.WxShowLooks, v => WeatherState.WxShowLooks = v,
                "Paints every cloud in the colour of its type, the same colour its name has in the list below. Colours blend where types meet.");
            AddToggle(ref y, "Cloud edges", () => WeatherState.WxEdges, v => WeatherState.WxEdges = v,
                "Noise on the edges of all cloud. Off: the bare cloud shapes, and nothing below has any effect.");
            LookRows(ref y);

            AddSection(ref y, "Light in the cloud");
            AddSlider(ref y, "Cloud thickness (x)", 0.1f, 4f, 2, () => WeatherState.WxCloudSolid, v => WeatherState.WxCloudSolid = v, 1f, null,
                "How dark cloud gets inside. Higher: darker underneath.");
            AddSlider(ref y, "High cloud thickness (x)", 0.1f, 4f, 2, () => WeatherState.WxHighSolid, v => WeatherState.WxHighSolid = v, 1f, null,
                "How much light the ice cloud high up holds back: cirrus and anvils, on top of Cloud thickness.\nLow: a thin veil. High: a white sheet. How much of the sky it covers is High cloud, under GLOBAL.");
            AddSlider(ref y, "Cloud brightness (x)", 0f, 4f, 2, () => WeatherState.WxCloudBright, v => WeatherState.WxCloudBright = v, 0.88f, null,
                "How bright cloud is. 1: as a white wall.");
        }

        // Everything under ATMOSPHERE: the air itself, the haze in it, and the light in both.
        private void AtmospherePage(ref float y)
        {
            AddSection(ref y, "Atmosphere");
            AddToggle(ref y, "Stars fade", () => WeatherState.StarFade, v => WeatherState.StarFade = v,
                "Stars fade when something bright is in view.");
            AddSlider(ref y, "Air thickness", 0f, 4f, 2, () => WeatherState.CloudHaze, v => WeatherState.CloudHaze = v, 2.0742f, null,
                "How thick the air is: the blue of the sky, how soon far things pale.");
            AddSlider(ref y, "Air towards horizon", 1f, 12f, 1, () => WeatherState.AirHorizon, v => WeatherState.AirHorizon = v, 12f, null,
                "Higher: haze pushed out to the horizon.");
            AddRatioSlider(ref y, "Air brightness", 50f, () => WeatherState.AirBright, v => WeatherState.AirBright = v, 1.55f,
                "How bright the sky and haze are.");
            AddSlider(ref y, "Air depth (m)", 1000f, 12000f, 0, () => WeatherState.AirDepth, v => WeatherState.AirDepth = v, 3109.218f, null,
                "Height over which the air thins to a third.");
            AddSlider(ref y, "Mist (x)", 0f, 30f, 1, () => WeatherState.AirMist, v => WeatherState.AirMist = v, 9.7353f, null,
                "White mist near the ground in humid air.");
            AddSlider(ref y, "Mist height (m)", 100f, 6000f, 0, () => WeatherState.AirMistHeight, v => WeatherState.AirMistHeight = v, 785.4349f, null,
                "How high the mist reaches.");
            AddSlider(ref y, "Mist top", 0.3f, 5f, 2, () => WeatherState.AirMistSharp, v => WeatherState.AirMistSharp = v, 1.3356f, null,
                "Higher: a layer with a top, like fog.");
            AddSlider(ref y, "Mist by humidity", 0f, 5f, 2, () => WeatherState.AirMistContrast, v => WeatherState.AirMistContrast = v, 5f, null,
                "At zero, mist spreads evenly. Higher values concentrate it in humid areas near the ground.");
            AddSlider(ref y, "Mist patches", 0f, 1f, 2, () => WeatherState.AirMistPatchy, v => WeatherState.AirMistPatchy = v, 1f, null,
                "Adds drifting patches to the mist layer.");


            AddSection(ref y, "Dusk");
            AddSlider(ref y, "Dusk length (x)", 1f, 8f, 2, () => WeatherState.DuskLength, v => WeatherState.DuskLength = v, 3f, null,
                "How long light lasts after sunset.");
            AddSlider(ref y, "Dusk brightness", 0f, 2f, 2, () => WeatherState.DuskBright, v => WeatherState.DuskBright = v, 1f, null,
                "How much dusk light is raised.");
            AddSlider(ref y, "Dusk colour", 0f, 2.5f, 2, () => WeatherState.DuskColour, v => WeatherState.DuskColour = v, 1.25f, null,
                "How strong dusk colours are.");
            AddSlider(ref y, "Dusk purple", 0f, 4f, 2, () => WeatherState.DuskPurple, v => WeatherState.DuskPurple = v, 1f, null,
                "High haze that turns dusk purple.");

            AddSection(ref y, "Colour of the air");
            AddSlider(ref y, "Planet's sky colour", 0f, 2f, 2, () => WeatherState.PlanetSky, v => WeatherState.PlanetSky = v, 1f, null,
                "How much the air takes the planet's colours.");
        }

        // Everything under LIGHTING, by where the light is: the sun, the sky and what ground and walls throw back of it, light in cloud, shade, night, and light in the air.
        private void LightingPage(ref float y)
        {
            AddSection(ref y, "Sun");
            AddSlider(ref y, "Sunlight (x)", 0f, 3f, 2, () => WeatherState.SunOnWorld, v => WeatherState.SunOnWorld = v, 1f, null,
                "How strong the sun is on the world.");
            AddSlider(ref y, "Sun brightness", 0f, 4f, 2, () => WeatherState.SunBrightness, v => WeatherState.SunBrightness = v, 1f, null,
                "Brightness of the solar disc. Zero leaves the original game disc.");
            AddSlider(ref y, "Sun glare", 0f, 2f, 2, () => WeatherState.SunGlare, v => WeatherState.SunGlare = v, 1f, null,
                "Intensity of the glow, rays and local loss of contrast. Zero restores the game's glow.");
            AddSlider(ref y, "Glare spread", 0.25f, 2f, 2, () => WeatherState.SunSpread, v => WeatherState.SunSpread = v, 1f, null,
                "Width of the glow and the veil around the visible sun.");
            AddSlider(ref y, "Sun rays", 0f, 2f, 2, () => WeatherState.SunRays, v => WeatherState.SunRays = v, 0.65f, null,
                "Fine rays from the exposed part of the sun. Zero removes them.");

            AddSection(ref y, "Sky and bounce light");
            AddToggle(ref y, "Light finds its way indoors", () => WeatherState.Lattice, v => WeatherState.Lattice = v,
                "On: the light from all round is worked out for each place. Round every ship and base near you, and over the ground about you, lies a lattice of points, and each finds out how much of the sky it sees past walls, roofs, rock and trees, and what light comes to it off them, in their colours. So a hangar is light at its mouth and dark at its back, a room is lit by its window, the ground under a parked ship is dark, and the sky's own colour fills every shade as strongly as it truly does, which is far more than before. Windows let light through; opening a door lights the room behind it within a second. At a moon without air, a planet standing in its sky lights the ground from its side. Nothing is remembered from picture to picture, and a ship carries its own light along. Off (as built in, for now): one light from all round for everything, as before; and overcast keeps its sharp shadows. It takes some 220 megabytes of the card's memory while on. Needs the Shaders button (or a restart) once after this was added.", Faults.Lattice);
            MyGuiControlLabel lattices = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            lattices.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(lattices);
            _readouts.Add(new ReadoutBinding(lattices, () => (Faults.Lattice.Stopped ? "Light by lattices: " + Faults.Brief(Faults.Lattice) : LightLattice.Status) + " " + (WeatherState.Lattice ? LightLand.Status : string.Empty), wide: WideSmall));
            y += 0.04f;
            AddSlider(ref y, "Sky light (x)", 0f, 4f, 2, () => WeatherState.LatticeStrength, v => WeatherState.LatticeStrength = v, 1f, null,
                "Controls soft light on surfaces while Light finds its way indoors is on. Lower values darken shadows.");
            AddSlider(ref y, "Bounce light (x)", 0f, 4f, 2, () => WeatherState.BounceLight, v => WeatherState.BounceLight = v, 1f, null,
                "Light thrown back by ground, walls and floors, apart from light straight from the sky (Sky light). 0: none. It shows most in rooms, hangars and under ships.");
            AddSlider(ref y, "Bounce colour (x)", 0f, 3f, 2, () => WeatherState.BounceColour, v => WeatherState.BounceColour = v, 1f, null,
                "How much paint and ground tint the light that bounces off them. 0: grey. Needs Light finds its way indoors.");
            AddSlider(ref y, "Shade colour (x)", 0f, 2f, 2, () => WeatherState.ShadeColour, v => WeatherState.ShadeColour = v, 1f, null,
                "How strong the colours of soft light in the shade are, such as the blue of a clear sky. 0: grey. Its brightness stays.");
            AddSlider(ref y, "Least light indoors", 0f, 0.02f, 4, () => WeatherState.LatticeFloor, v => WeatherState.LatticeFloor = v, 0.0005f, null,
                "Light left in a room no light reaches.");
            AddSlider(ref y, "Sky mirror indoors", 0f, 1f, 2, () => WeatherState.SkyLightIndoors, v => WeatherState.SkyLightIndoors = v, 0.2755f, null,
                "How much the sky shows in glossy floors indoors.");
            AddSlider(ref y, "Sky light on the world", 0f, 0.1f, 4, () => WeatherState.SkyLight, v => WeatherState.SkyLight = v, 0.0198f, null,
                "Sets the sky light on surfaces when indoor lighting is off. With indoor lighting on, use Sky light (x) for brightness. Zero here disables sky light in both modes.");
            AddSlider(ref y, "Game fill light", 0f, 1f, 2, () => WeatherState.SkyLightKeeps, v => WeatherState.SkyLightKeeps = v, 0f, null,
                "How much of the game's flat light is kept.");

            AddSection(ref y, "Light in cloud");
            AddSlider(ref y, "Light scattered in cloud (x)", 0f, 3f, 2, () => WeatherState.CloudScatter, v => WeatherState.CloudScatter = v, 1f, null,
                "How much light bounces about inside cloud. 0: only direct light, so shaded sides turn dark. 1: as built in. More: cloud glows from within. Works on every cloud, day and night. Cloud brightness changes all of a cloud, this only its shade: sunlit faces keep theirs. Far cloud follows in patches, within a second or two.");
            AddSlider(ref y, "Scattering depth (x)", 0.25f, 4f, 2, () => WeatherState.CloudScatterDepth, v => WeatherState.CloudScatterDepth = v, 1f, null,
                "How far that light gets into thick cloud. Low: thick cloud soon turns dark inside and beneath. High: light comes through, as in thin mist. The cloud stays as solid as it was.");
            AddSlider(ref y, "Cloud glow towards sun (x)", 0f, 3f, 2, () => WeatherState.CloudGlow, v => WeatherState.CloudGlow = v, 1f, null,
                "How much brighter all thin cloud is on the sun's side of the sky. Silver lining is the narrow bright rim close to the sun.");
            AddSlider(ref y, "Silver lining intensity", 0f, 12f, 2, () => WeatherState.SilverLining, v => WeatherState.SilverLining = v, 1f, null,
                "Brightens sunlit edges on all clouds, including cirrus. Thick cloud blocks the light. Zero turns off the extra rim light.");
            AddSlider(ref y, "Silver lining spread (x)", 0.25f, 8f, 2, () => WeatherState.SilverSpread, v => WeatherState.SilverSpread = v, 1f, null,
                "How far around the sun cloud rims brighten. 1 keeps the original angle. Higher values widen it without raising peak brightness.");
            AddSubtitle(ref y, "Shaded sides and undersides");
            AddSlider(ref y, "Sky light on cloud", 0f, 3f, 2, () => WeatherState.CloudSkyLight, v => WeatherState.CloudSkyLight = v, 0.36f, null,
                "How strongly the sky lights cloud by day and at sunset. Once the sun's light is gone, and at night, cloud takes under a fifth of it.");
            AddSlider(ref y, "Sky light colour on cloud", 0f, 2.5f, 2, () => WeatherState.CloudSkyColour, v => WeatherState.CloudSkyColour = v, 0.8f, null,
                "0: white. 1: the sky's own colour.");
            AddSlider(ref y, "Sky fill in cloud shade", 0f, 3f, 2, () => WeatherState.SkyFillCloud, v => WeatherState.SkyFillCloud = v, 1f, null,
                "Sky light where the sun is kept off cloud: shaded sides, hollows, creases. Over 1 fills hollows and creases in. Sunlit tops stay.");
            AddSlider(ref y, "Ground light on cloud", 0f, 2f, 2, () => WeatherState.CloudGroundLight, v => WeatherState.CloudGroundLight = v, 0.2f, null,
                "Light from sunlit ground on cloud's underside.");
            AddSlider(ref y, "Cloud interior depth (x)", 0f, 2f, 2, () => WeatherState.CloudInterior, v => WeatherState.CloudInterior = v, 1f, null,
                "Dims the soft light in dense cloud pockets over the near shadow range. Zero keeps the original fill light.");

            AddSection(ref y, "Shade");
            AddSlider(ref y, "Shade", 0f, 1f, 2, () => WeatherState.SkyShade, v => WeatherState.SkyShade = v, 1f, null,
                "How much walls and roofs keep the sky's light off.");
            AddSlider(ref y, "Corner shade (x)", 0f, 3f, 2, () => WeatherState.CornerShade, v => WeatherState.CornerShade = v, 1f, null,
                "How dark small corners and seams are, where surfaces meet, and grass at its foot. Over 1 deepens them indoors too. Needs the game's ambient occlusion on.");
            AddSubtitle(ref y, "Under cloud");
            AddSlider(ref y, "Cloud shadow", 0f, 1f, 2, () => WeatherState.CloudGroundShadow, v => WeatherState.CloudGroundShadow = v, 1f, null,
                "How dark cloud shadows are.");
            AddSlider(ref y, "Flat overcast light", 0f, 1f, 2, () => WeatherState.OvercastFlat, v => WeatherState.OvercastFlat = v, 1f, null,
                "How soft and shadowless light under cloud is.");
            AddSlider(ref y, "Overcast dims fill light", 0f, 1f, 2, () => WeatherState.CloudOvercast, v => WeatherState.CloudOvercast = v, 1f, null,
                "How much thick cloud overhead dims the game's soft fill light near you. 0: not at all.");
            AddSlider(ref y, "Grey under cloud", 0f, 1f, 2, () => WeatherState.GreyUnderCloud, v => WeatherState.GreyUnderCloud = v, 0.85f, null,
                "How colourless the light under cloud is.");
            AddSlider(ref y, "Bright under cloud", 0f, 3f, 2, () => WeatherState.BrightUnderCloud, v => WeatherState.BrightUnderCloud = v, 1f, null,
                "How bright the light under cloud is.");
            AddSlider(ref y, "Lightning shadows", 0f, 1f, 2, () => WeatherState.LightningShadows, v => WeatherState.LightningShadows = v, 1f, null,
                "How dark the shadows of a lightning bolt are, from ships, bases, people, hills and cloud. Bolts you can see only, not flashes inside a cloud. 0: none, and no cost.");

            AddSection(ref y, "Night");
            AddSlider(ref y, "Moonlight (x)", 0f, 5f, 2, () => WeatherState.MoonBright, v => WeatherState.MoonBright = v, 1f, null,
                "How strongly moons light the night.");
            AddSlider(ref y, "Starlight (x)", 0f, 5f, 2, () => WeatherState.StarBright, v => WeatherState.StarBright = v, 1f, null,
                "Faint light of the stars at night. 0: black.");
            AddSlider(ref y, "Starlight blue", 0f, 1f, 2, () => WeatherState.StarBlue, v => WeatherState.StarBlue = v, 0.5f, null,
                "0: grey. 1: strong blue.");
            AddSlider(ref y, "Planet light (x)", 0f, 5f, 2, () => WeatherState.PlanetShine, v => WeatherState.PlanetShine = v, 1f, null,
                "How strongly planets and moons light things.");
            AddSlider(ref y, "Cloud at night (x)", 0f, 4f, 2, () => WeatherState.CloudNight, v => WeatherState.CloudNight = v, 1f, null,
                "How brightly moons, stars and dusk light cloud once the sun is off it. Little of it reaches the ground.");
            AddSlider(ref y, "Distant lightning", 0f, 2f, 2, () => WeatherState.LightningFar, v => WeatherState.LightningFar = v, 1f, null,
                "How bright far storms flash, seen from the ground or from space. 0: only storms near you flash.");
            AddToggle(ref y, "Moon shadows", () => WeatherState.MoonShadows, v => WeatherState.MoonShadows = v,
                "Shadows by the light of planets and moons.");
            AddSlider(ref y, "Moon shadow strength", 0f, 1f, 2, () => WeatherState.MoonShadowStrength, v => WeatherState.MoonShadowStrength = v, 1f, null,
                "How dark moon shadows are.");
            AddSlider(ref y, "Moon shadow sharpness", 0f, 2f, 2, () => WeatherState.MoonShadowSharpness, v => WeatherState.MoonShadowSharpness = v, 1f, null,
                "How crisp the edges of moon shadows are. Lower is softer and cheaper: at 0 they are blurry, and thin things such as rails throw a faint shadow. Over 1 is crisper and costs no more.");
            MyGuiControlLabel moonLine = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            moonLine.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(moonLine);
            _readouts.Add(new ReadoutBinding(moonLine, () => "Shadows by moonlight: " + MoonShadow.Status));
            y += 0.03f;

            AddSection(ref y, "Air");
            AddSlider(ref y, "Light shafts", 0f, 10f, 1, () => WeatherState.CloudRays, v => WeatherState.CloudRays = v, 1.4681f, null,
                "Beams of sunlight in mist and dust.");
            AddSlider(ref y, "Haze glow towards sun (x)", 0f, 3f, 2, () => WeatherState.HazeGlow, v => WeatherState.HazeGlow = v, 1f, null,
                "How much haze and mist brighten around the sun. 0: evenly bright. Clean air and light shafts stay.");
            AddSlider(ref y, "Near shadows (m)", 0f, 180f, 0, () => WeatherState.LocalShadowRange, v => WeatherState.LocalShadowRange = v, 120f, null,
                "Finer shadows inside snow, rain and clouds near the camera. Zero keeps the previous 64 m snow shadows and disables the cloud interior effect.");
        }

        // Everything under SETTINGS: how the plugin runs, the switches for finding faults, and what it is doing now.
        private void SettingsPage(ref float y)
        {
            AddSection(ref y, "Simulation");
            AddToggle(ref y, "Run while paused", () => WeatherState.RunWhilePaused, v => WeatherState.RunWhilePaused = v,
                "On: the weather goes on while paused.");
            AddToggle(ref y, "Save with the world", () => WeatherState.KeepWithWorld, v => WeatherState.KeepWithWorld = v,
                "Weather and ground saved with the world.", Faults.WorldKeeping);
            MyGuiControlLabel kept = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            kept.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(kept);
            _readouts.Add(new ReadoutBinding(kept, () => "Kept with the world: " + (Faults.WorldKeeping.Stopped ? Faults.Brief(Faults.WorldKeeping) : WorldStore.Status), wide: WideSmall));
            y += 0.022f;

            AddSection(ref y, "Cloud drawing");
            AddToggle(ref y, "Near and far clouds", () => WeatherState.CloudDrawNew, v => WeatherState.CloudDrawNew = v,
                "Draws nearby clouds each frame and updates a map for distant clouds. Turn off to use the older drawing controls.", Faults.NearRays);
            MyGuiControlLabel clouds = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            clouds.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(clouds);
            _readouts.Add(new ReadoutBinding(clouds, () => Sky.Status + (WeatherState.CloudDrawNew ? string.Empty : "\nReal pixels: " + Sky.PixelStatus) + "\n" + WeatherState.OvercastStatus, wide: WideSmall));
            y += 0.13f;

            if (!WeatherState.CloudDrawNew)
            {
                AddSection(ref y, "Classic clouds");
                AddSlider(ref y, "Draw scale (1/x)", 1f, 8f, 0, () => WeatherState.CloudScale, v => WeatherState.CloudScale = v, 5.7879f, null,
                    "At 1, clouds use full resolution. Larger divisors use fewer pixels per frame.");
                AddSlider(ref y, "Build-up (frames)", 1f, 128f, 0, () => WeatherState.CloudFrames, v => WeatherState.CloudFrames = v, 1f, null,
                    "How many frames to blend. More frames smooth the image but can leave trails.");
                AddSlider(ref y, "Pixel spread (px)", 0f, 2f, 2, () => WeatherState.PixelShare, v => WeatherState.PixelShare = v, 0f, null,
                    "How far each sample spreads to adjacent pixels. Set to zero to keep samples separate.");
                AddToggle(ref y, "Stabilize clouds", () => WeatherState.SteadyJoin, v => WeatherState.SteadyJoin = v,
                    "Reduces wobble at lower cloud resolutions.");
                AddToggle(ref y, "Keep thin clouds", () => WeatherState.TrustKeptStill, v => WeatherState.TrustKeptStill = v,
                    "Retains faint cloud detail while the view stays still.");
                AddToggle(ref y, "Smooth cloud outlines", () => WeatherState.SmoothOutlines, v => WeatherState.SmoothOutlines = v,
                    "Softens jagged cloud edges in the final picture.");
                AddToggle(ref y, "Smooth thin clouds", () => WeatherState.SmoothThinOutlines, v => WeatherState.SmoothThinOutlines = v,
                    "Also smooth thin or overlapping clouds when edge smoothing is on.");
                AddSlider(ref y, "Outline softening", 0f, 3f, 2, () => WeatherState.OutlineSoftness, v => WeatherState.OutlineSoftness = v, 1f, null,
                    "How strongly to smooth cloud outlines when smoothing is on.");
                AddSlider(ref y, "Outline sharpness", 0f, 4f, 1, () => WeatherState.OutlineSharpness, v => WeatherState.OutlineSharpness = v, 0.4565f, null,
                    "How much edge detail to restore after smoothing.");
            }

            AddSection(ref y, "Drawing order");
            AddToggle(ref y, "Sky before glass", () => WeatherState.SkyBeforeGlass, v => WeatherState.SkyBeforeGlass = v,
                "On: glass, drops and flames go over the sky.");

            // For trying things out, all in one place at the end, out of the way of play.
            AddSection(ref y, "Testing");
            MyGuiControlLabel fromViewLabel = Label("Wind from view", new Vector2(Left, y), 0.56f, "White");
            SetHint(fromViewLabel, "Sets the wind to blow the way you look. Only with wind AUTO off.");
            Add(fromViewLabel);
            WsButton fromView = SmallButton(new Vector2(ButtonX - 0.012f, y), "Sets the wind to blow the way you look. Only with wind AUTO off.", 0.10f);
            fromView.Caption = "FROM VIEW";
            fromView.Plain = true;
            fromView.ButtonClicked += b =>
            {
                Diag.Mark("menu: FROM VIEW");
                if (!WeatherState.SetWindFromCamera())
                    Notify("No camera yet.");
            };
            Add(fromView);
            y += ToggleRow + 0.008f;
            AddSlider(ref y, "Wind direction (deg)", 0f, 360f, 0,
                () => WeatherState.WindDirectionAuto ? WeatherState.WindAngleNow : WeatherState.WindAngle,
                v => WeatherState.WindAngle = v, 232.4999f,
                new AutoSwitch(() => WeatherState.WindDirectionAuto, v => WeatherState.WindDirectionAuto = v),
                "Which way the wind blows. AUTO: from the weather.");
            AddSlider(ref y, "Wind speed (m/s)", 0f, 40f, 1,
                () => WeatherState.WindSpeedAuto ? WeatherState.WindSpeedNow : WeatherState.WindSpeed,
                v => WeatherState.WindSpeed = v, 19.8693f,
                new AutoSwitch(() => WeatherState.WindSpeedAuto, v => WeatherState.WindSpeedAuto = v),
                "Wind speed. AUTO: from the weather.");
            AddSlider(ref y, "Fall speed (m/s)", 0f, 12f, 1,
                () => WeatherState.FallSpeedAuto ? WeatherState.AutoFallSpeed(Materials.Now.Number, WeatherState.Gravity, WeatherState.AirDensity) : WeatherState.FallSpeed,
                v => WeatherState.FallSpeed = v, 3.0065f,
                new AutoSwitch(() => WeatherState.FallSpeedAuto, v => WeatherState.FallSpeedAuto = v),
                "How fast it falls, for its slant on surfaces. AUTO: rain 7, dust 0.5, snow from PRECIPITATION.");
            AddSlider(ref y, "Rain on glass (test)", 0f, 1f, 2, () => WeatherState.GlassHand, v => WeatherState.GlassHand = v, 1f,
                new AutoSwitch(() => WeatherState.GlassAuto, v => WeatherState.GlassAuto = v),
                "AUTO: as it rains here. Off: this much, 0 to 1, for trying things.");
            AddSlider(ref y, "Rain round you (test)", 0f, 1f, 2, () => WeatherState.DropsHand, v => WeatherState.DropsHand = v, 1f,
                new AutoSwitch(() => WeatherState.DropsAuto, v => WeatherState.DropsAuto = v),
                "AUTO: by the rain where each drop is. Off: everywhere, this much.");
            AddToggle(ref y, "Shelter colours (test)", () => WeatherState.ShelterView, v => WeatherState.ShelterView = v,
                "Green falls, red blocked by grids, blue by ground.");
            AddDropdown(ref y, "Show (test)", ConditionViews.Names,
                () => WeatherState.SkyShow, choice => WeatherState.SkyShow = choice,
                "Views of the weather's workings in false colour.");
            AddToggle(ref y, "Full diagnostics", () => _statusDetails,
                v => { _statusDetails = v; _statusCache = null; _rebuild = true; },
                "Shows detailed readings under Status below until the menu closes. Warnings stay visible either way.");
            if (WeatherState.CloudDrawNew)
                AddDropdown(ref y, "Show who draws (test)", Sky.DrawShowNames, () => WeatherState.DrawShow, v => WeatherState.DrawShow = v,
                    "Colours cloud by who drew it.");
            AddDropdown(ref y, "Show borders (test)", Sky.BorderNames, () => WeatherState.ShowBorders, v => WeatherState.ShowBorders = v,
                "Draws where fine and coarse parts meet.");
            AddSlider(ref y, "Sky light test", 0f, 2f, 0, () => WeatherState.SkyLightTest, v => WeatherState.SkyLightTest = (float)Math.Round(v), 0f, null,
                "0: normal. 1: frozen. 2: not given to the game.");
            AddSlider(ref y, "Ground test view", 0f, WeatherState.GroundViews, 0, () => WeatherState.GroundView, v => WeatherState.GroundView = (int)Math.Round(v), 0f, null,
                "Paints the ground in test colours.");
            MyGuiControlLabel ground = Label(string.Empty, new Vector2(Left, y - 0.006f), 0.48f, "White");
            ground.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(ground);
            _readouts.Add(new ReadoutBinding(ground, ShelterFeed.GroundStatus, wide: WideSmall));
            y += 0.066f;

            AddSection(ref y, "Status");
            // A part that stops on an error is tried again by itself twice (see Faults.cs); after that, and at any time
            // before, this starts every stopped part again. What stopped, and why, is in the text below.
            const string retryHint = "Parts stopped by an error. Press to retry.";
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
            // Warnings can wrap over several lines. Leave room when a system is stopped.
            _faultAtLayout = Faults.Any;
            y += _statusDetails || _faultAtLayout ? 0.80f : 0.25f;
        }

        // Everything under PERFORMANCE: what the picture may cost. First the rows that give up something for speed, each with its full quality fully right
        // (PerfPage.cs has the list), then the older settings that cost time.
        private void PerformancePage(ref float y)
        {
            AddSection(ref y, "Speed now");
            MyGuiControlLabel frames = Label(string.Empty, new Vector2(Left, y), 0.56f, "White");
            frames.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            SetHint(frames, "How fast the game is drawing, to judge the settings below by. FPS and frame: now, smoothed over about a third of a second. Average: over about the last ten seconds. Slowest: the longest single frame of the last few seconds, which is what a stutter shows up as.");
            Add(frames);
            _readouts.Add(new ReadoutBinding(frames, () => Sky.FrameStatus));
            y += 0.03f;
            const string testHint = "Measures the frame rate, what each part of the plugin costs and what is wrong, in about two minutes, and writes a short report. The menu closes; a line at the top of the screen says when to stand still and when to walk. Your settings are not touched. Opening any menu, this one too, ends it, and so does /ws test stop.";
            MyGuiControlLabel testLabel = Label("Test the game's speed", new Vector2(Left, y), 0.56f, "White");
            SetHint(testLabel, testHint);
            Add(testLabel);
            WsButton test = SmallButton(new Vector2(ButtonX - 0.012f, y), testHint, 0.10f);
            Add(test);
            _toggles.Add(new ToggleBinding("Run test", test, () => Notify(OneTest.Command(null)), () => OneTest.Running ? "END TEST" : "RUN TEST", () => OneTest.Running));
            y += ToggleRow + 0.004f;

            if (PerfPage.Any)
            {
                AddSection(ref y, "Quality against speed");
                AddSteps(ref y, PerfPage.QualityLabel, PerfPage.Levels, () => WeatherState.PerfQuality, PerfPage.SetLevel, PerfPage.QualityHint);
                SliderBinding quality = _sliders[_sliders.Count - 1];
                quality.Show = () => PerfPage.LevelSaid;
                quality.Reset = PerfPage.AllFull;
                quality.Live = true;
                Add(Label("At the right of each row: what fully left saved, by the last test that had time for it.", new Vector2(Left, y - 0.003f), 0.48f, "White"));
                y += 0.016f;

                string section = null;
                foreach (PerfPage.Control one in PerfPage.Every)
                {
                    PerfPage.Control row = one;
                    if (!row.Shown)
                        continue;
                    if (row.Section != section)
                        AddSection(ref y, section = row.Section);
                    AddUsed(y, () => PerfPage.Beside(row));
                    AddSteps(ref y, row.Label, row.Names, row.Get, row.Set, row.Hint + "\n\n" + PerfPage.Measured(row));
                }
            }

            AddSection(ref y, "The card's memory");
            AddUsed(y, GameTextures.Beside);
            AddSteps(ref y, "Game texture memory", GameTextures.Names, () => WeatherState.GameTextureMemory, v => WeatherState.GameTextureMemory = v, GameTextures.Hint);
            MyGuiControlLabel memory = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            memory.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(memory);
            _readouts.Add(new ReadoutBinding(memory, GpuMemory.Brief));
            y += 0.022f;

            AddSection(ref y, "Cloud detail");
            if (WeatherState.CloudDrawNew)
            {
                AddSlider(ref y, "Cloud detail", 0.25f, 4f, 2, () => WeatherState.DrawDetail, v => WeatherState.DrawDetail = v, 1f, null,
                    "Gives nearby clouds more rays as you increase detail. Higher values cost more.");
                AddSlider(ref y, "Far map reach", 0.25f, 4f, 2, () => WeatherState.DrawSlide, v => { WeatherState.DrawSlide = v; WeatherState.DrawFixed = 0f; }, 1f, null,
                    "Higher values bring the cached cloud map closer. Moving or resetting this slider clears any fixed test distance from an older settings file.");
            }

            AddSlider(ref y, "Near step (m)", 20f, 300f, 0, () => WeatherState.StepNear, v => WeatherState.StepNear = v, 20f, null,
                "Shorter steps reveal more nearby detail and cost more.");
            AddSlider(ref y, "Far step (m)", 50f, 3000f, 0, () => WeatherState.StepFar, v => WeatherState.StepFar = v, 3000f, null,
                "Length of each step at the far distance below.");
            AddSlider(ref y, "Far step distance (km)", 2f, 150f, 0, () => WeatherState.StepFarAt * 0.001f, v => WeatherState.StepFarAt = v * 1000f, 150f, null,
                "Distance at which the steps reach their far length.");
            AddSlider(ref y, "Max cloud steps", 16f, 128f, 0, () => WeatherState.SkySteps, v => WeatherState.SkySteps = v, 64f, null,
                "Limits the steps along each line of sight. Lower values save work and reduce distant detail.");
            if (WeatherState.CloudDrawNew)
            {
                MyGuiControlLabel drawn = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
                drawn.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
                Add(drawn);
                _readouts.Add(new ReadoutBinding(drawn, () => Sky.DrawSaid));
                y += 0.022f;
            }

            AddSection(ref y, "Cloud light and bounce light");
            AddToggle(ref y, "Sky fill: look around", () => WeatherState.SkyFillLooks, v => WeatherState.SkyFillLooks = v,
                "On: looks toward the sky for the fill (more shape, 2-4 ms at 4K in shade). Off: cheaper, flatter.");
            AddToggle(ref y, "Sharp cloud shadows", () => !WeatherState.GroundShadowFromVolume, v => WeatherState.GroundShadowFromVolume = !v,
                "On: cloud shadow on the ground is worked out for each pixel. Off: read from the shadow grid below, softer and cheaper.");
            AddSlider(ref y, "Light update speed (x)", 0.1f, 4f, 2, () => WeatherState.LatticeWork, v => WeatherState.LatticeWork = v, 1f, null,
                "How much bounce light is worked out each frame. Lower: cheaper while you move about, and new places light up later.");

            AddSection(ref y, "Grids of cloud shadow and haze");
            AddSlider(ref y, "Shadow grid size", 64f, 384f, 0, () => WeatherState.LightVolSide, v => WeatherState.LightVolSide = v, 384f, null,
                "Cells across the grid of cloud shadow that haze and shafts read. Lower: softer shafts and less of the card's memory (150 MB at 384 by 64). It saves next to no time.");
            AddSlider(ref y, "Shadow grid levels", 8f, 64f, 0, () => WeatherState.LightVolLevels, v => WeatherState.LightVolLevels = v, 64f, null,
                "Levels in the shadow grid, one over the other. Lower: less of the card's memory. It saves next to no time.");
            AddSlider(ref y, "Shadow grid frames", 1f, 64f, 0, () => WeatherState.LightVolFrames, v => WeatherState.LightVolFrames = v, 54.3852f, null,
                "Frames to renew the whole shadow grid. Higher: cheaper, slower to follow. At 64 it costs next to nothing.");
            MyGuiControlLabel volume = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            volume.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(volume);
            _readouts.Add(new ReadoutBinding(volume, () => "Light volume: " + (Faults.LightVolume.Stopped ? Faults.Brief(Faults.LightVolume) : Sky.VolumeStatus)));
            y += 0.03f;
            MyGuiControlLabel airLine = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            airLine.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(airLine);
            _readouts.Add(new ReadoutBinding(airLine, () => "Air grid: " + (Faults.AirGrid.Stopped ? Faults.Brief(Faults.AirGrid) : Sky.AirStatus)));
            y += 0.03f;
            AddSlider(ref y, "Far air steps", 8f, 64f, 0, () => WeatherState.AirStepsFar, v => WeatherState.AirStepsFar = (float)Math.Round(v), 64f, null,
                "Steps through far air when the sky's light for the world is worked out. Lower: a little cheaper, and that light is less exact.");
        }

        // Everything under PRECIPITATION: the rain seen falling from the cloud at a distance, and the wind near the camera.
        private void PrecipPage(ref float y)
        {
            AddSection(ref y, "Local wind");
            AddSlider(ref y, "Gusts (x)", 0f, 2f, 2, () => WeatherState.Gustiness, v => WeatherState.Gustiness = v, 1.5559f, null,
                "How gusty the wind is.");
            AddSlider(ref y, "Small gusts", 0f, 2f, 2, () => WeatherState.SmallGusts, v => WeatherState.SmallGusts = v, 1f, null,
                "Pockets of wind about 10 m wide inside the larger gusts. Rain, snow, splashes, grass and window drops all follow them. 0: none.");
            AddSlider(ref y, "Grass bend (x)", 0f, 3f, 2, () => WeatherState.GrassBend, v => WeatherState.GrassBend = v, 1.0164f, null,
                "How far wind lays the grass.");
            AddSection(ref y, "Rain and snow");
            AddSlider(ref y, "Rain and snow amount", 0f, 10f, 2, () => WeatherState.PrecipDensity, v => WeatherState.PrecipDensity = v, 10f, null,
                "Scales rain and snow together, including the curtains seen in the distance.");
            AddSlider(ref y, "Rain and snow slant", 0f, 1f, 2, () => WeatherState.PrecipSlantAuto ? Sky.SlantWorkedOut() : WeatherState.PrecipSlant, v => WeatherState.PrecipSlant = v, 0.4573f,
                new AutoSwitch(() => WeatherState.PrecipSlantAuto, v => WeatherState.PrecipSlantAuto = v),
                "How far rain and snow trail their cloud. AUTO follows the wind.");
            if (!WeatherState.CloudDrawNew)
                AddSlider(ref y, "Soften far rain", 0f, 2f, 2, () => WeatherState.RainSoften, v => WeatherState.RainSoften = v, 0.3018f, null,
                    "Softens grain in distant rain. Starts at 300 m and reaches full strength at 2 km.");
            AddSection(ref y, "Lightning");
            AddSlider(ref y, "Lightning (x)", 0f, 100f, 1, () => WeatherState.Lightning, v => WeatherState.Lightning = v, 2.8349f, null,
                "How often lightning comes. 0: none.");
            AddSlider(ref y, "Lightning clouds (x)", 0.25f, 8f, 2, () => WeatherState.LightningReach, v => WeatherState.LightningReach = v, 1.3561f, null,
                "Which storms make lightning. Higher: lesser storms too.");
            AddSlider(ref y, "Ground bolts", 0f, 1f, 2, () => WeatherState.LightningBolts, v => WeatherState.LightningBolts = v, 0.0569f, null,
                "Share of flashes that strike the ground.");
            AddSlider(ref y, "Flash length (x)", 0.2f, 5f, 2, () => WeatherState.LightningLength, v => WeatherState.LightningLength = v, 0.6008f, null,
                "How long a flash lasts.");
            AddSlider(ref y, "Sky bolts", 0f, 1f, 2, () => WeatherState.LightningAcross, v => WeatherState.LightningAcross = v, 0.4062f, null,
                "Share of cloud flashes seen as a channel.");
            AddSlider(ref y, "Flash brightness", 0f, 8f, 2, () => WeatherState.LightningLight, v => WeatherState.LightningLight = v, 0.9294f, null,
                "How bright a flash is.");
            AddSlider(ref y, "Flash on the ground", 0f, 20f, 2, () => WeatherState.LightningGround, v => WeatherState.LightningGround = v, 0.567f, null,
                "How much a flash lights the ground and ships.");
            AddSlider(ref y, "Flash colour", 0f, 2f, 2, () => WeatherState.LightningColour, v => WeatherState.LightningColour = v, 2f, null,
                "0: white. 1: real colours.");

            MaterialPicker(ref y);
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

            AddSection(ref y, "Raindrops");
            AddSlider(ref y, "Base drop density", 0f, 200f, 1, () => WeatherState.RainStreaks, v => WeatherState.RainStreaks = v, 3.9676f, null,
                "Sets the base number of visible drops at all distances. Near density multiplies it close to you.");

            AddSection(ref y, "Near drops");
            AddSlider(ref y, "Near drop density (x)", 1f, 10f, 1, () => WeatherState.RainStreakCrowd, v => WeatherState.RainStreakCrowd = v, 1f, null,
                "Multiplies the drop count inside the near range. Distant rain keeps its base density.");
            AddSlider(ref y, "Near drop range (m)", 5f, 40f, 0, () => WeatherState.RainStreakClose, v => WeatherState.RainStreakClose = v, 5f, null,
                "Distance over which rain keeps full density before thinning. High density or a short far range can limit it.");

            AddSection(ref y, "Far drops");
            AddSlider(ref y, "Far drop range (m)", 35f, 600f, 0, () => WeatherState.RainStreakFar, v => WeatherState.RainStreakFar = v, 75.2509f, null,
                "Outer limit for individual drops. Beyond it, rain appears as a continuous veil.");
            AddSlider(ref y, "Far drop width (x)", 0.1f, 6f, 2, () => WeatherState.RainStreakGrow, v => WeatherState.RainStreakGrow = v, 2.2315f, null,
                "Sets the minimum apparent width of distant drops so they stay visible.");
            AddSlider(ref y, "Far drop length (x)", 0f, 3f, 2, () => WeatherState.DropsFarLong, v => WeatherState.DropsFarLong = v, 1f, null,
                "Controls how much longer distant streaks can grow. Zero keeps the base length.");
            AddSlider(ref y, "Far rain veil (x)", 0f, 5f, 2, () => WeatherState.RainFill, v => WeatherState.RainFill = v, 1.3f, null,
                "Strength of the rain curtain where individual drops fade out.");

            AddSection(ref y, "Drop appearance");
            AddSlider(ref y, "Drop speed (x)", 0.05f, 4f, 2, () => WeatherState.RainStreakSpeed, v => WeatherState.RainStreakSpeed = v, 1f, null,
                "Speed of falling drops.");
            AddSlider(ref y, "Motion slant (x)", 0f, 2f, 2, () => WeatherState.RainStreakSlide, v => WeatherState.RainStreakSlide = v, 1f, null,
                "How strongly your movement changes the slant of the streaks at low speeds.");
            AddSlider(ref y, "Base streak length (x)", 0.1f, 6f, 2, () => WeatherState.RainStreakLength, v => WeatherState.RainStreakLength = v, 0.1f, null,
                "Sets the base streak length. Distant drops can stretch farther.");
            AddSlider(ref y, "Base streak width (x)", 0.2f, 8f, 2, () => WeatherState.RainStreakWidth, v => WeatherState.RainStreakWidth = v, 3.241f, null,
                "Sets the base width of each streak. Distant drops also have a minimum visible width.");
            AddSlider(ref y, "Drop opacity (x)", 0f, 4f, 2, () => WeatherState.RainStreakShow, v => WeatherState.RainStreakShow = v, 1.6085f, null,
                "How opaque each streak appears.");
            AddSlider(ref y, "Drop bending", 0f, 8f, 2, () => WeatherState.RainStreakBend, v => WeatherState.RainStreakBend = v, 7.2366f, null,
                "How much the view bends through each drop.");
            AddSlider(ref y, "Lamps on drops", 0f, 4f, 2, () => WeatherState.RainStreakLamp, v => WeatherState.RainStreakLamp = v, 1f, null,
                "How strongly lamps light falling rain.");
            AddSlider(ref y, "Drop brightness", 0f, 4f, 2, () => WeatherState.RainStreakLight, v => WeatherState.RainStreakLight = v, 0.0807f, null,
                "How much light a drop carries to you.");

            AddSection(ref y, "Splashes");
            AddSlider(ref y, "Splashes (x)", 0f, 3f, 2, () => WeatherState.Splashes, v => WeatherState.Splashes = v, 1f, null,
                "How many splashes rain makes on bare ground, blocks and windows; none on grass, bushes and trees. They follow the rain and the drop density and speed above. Zero: none.");
            AddSlider(ref y, "Splash size (x)", 0.3f, 3f, 2, () => WeatherState.SplashSize, v => WeatherState.SplashSize = v, 1f, null,
                "How large each splash is.");
            AddSlider(ref y, "Splash brightness (x)", 0.2f, 4f, 2, () => WeatherState.SplashBright, v => WeatherState.SplashBright = v, 1f, null,
                "How bright splashes are, by day and by lamps. For fainter ones lower the opacity instead: dim ones look grey.");
            AddSlider(ref y, "Splash opacity", 0f, 1f, 2, () => WeatherState.SplashOpacity, v => WeatherState.SplashOpacity = v, 1f, null,
                "How solid splashes are. Lower: more see-through.");
            AddSlider(ref y, "Splash angle fade", 0f, 3f, 2, () => WeatherState.SplashFacing, v => WeatherState.SplashFacing = v, 1f, null,
                "Fades splashes on surfaces you look straight at. Walls fade almost fully, the ground at your feet by half. 0: no fade. Higher: more, and at more angles.");
            AddSlider(ref y, "Splash opacity variation", 0f, 1f, 2, () => WeatherState.SplashOpacityVary, v => WeatherState.SplashOpacityVary = v, 0f, null,
                "How much opacity differs from splash to splash. 0: all alike. 1: some hardly show and some stand out. The average stays the same.");
            AddSlider(ref y, "Splash size variation", 0f, 2f, 2, () => WeatherState.SplashSizeVary, v => WeatherState.SplashSizeVary = v, 1f, null,
                "How much size differs from splash to splash. 0: all alike. 2: twice the usual spread. The average stays the same.");
            AddSlider(ref y, "Splash gust waves", 0f, 2f, 2, () => WeatherState.SplashGusts, v => WeatherState.SplashGusts = v, 1f, null,
                "Where a gust passes, more splashes land and they show more; in the lulls fewer land. Waves of rain run over the ground with the wind. Needs Gusts above 0.");

            AddSection(ref y, "Splash haze");
            AddSlider(ref y, "Splash haze height (x)", 0.3f, 4f, 2, () => WeatherState.SplashHazeHeight, v => WeatherState.SplashHazeHeight = v, 1f, null,
                "How high the pale mist stands that hard rain throws up from ground, decks and roofs. Low: a thin skin along the ground. 1: gone at about knee height. High: it stands about head high, thicker too, and veils people and the feet of walls.");
            AddSlider(ref y, "Splash haze opacity (x)", 0f, 8f, 2, () => WeatherState.SplashHaze, v => WeatherState.SplashHaze = v, 1f, null,
                "How much the mist hides of what is behind it. 0: no mist, and it costs nothing. 1: a thin veil over the ground further off. High: thick and white, and in the heaviest rain the ground beyond some tens of metres is gone.");
            AddSlider(ref y, "Splash haze brightness (x)", 0.3f, 2f, 2, () => WeatherState.SplashHazeBright, v => WeatherState.SplashHazeBright = v, 1f, null,
                "How light the mist itself is; it hides as much as before. Low: dull and grey. High: pale and bright by day and in lamplight. It stays dark at night away from lamps.");
            AddSlider(ref y, "Splash haze needs rain (x)", 0.25f, 3f, 2, () => WeatherState.SplashHazeRain, v => WeatherState.SplashHazeRain = v, 1f, null,
                "How hard it must rain for the mist. Low: light rain makes it too. 1: it comes with hard rain. High: only the hardest downpour makes it. The heaviest rain makes the same amount at any setting; no rain, no mist.");
            AddSlider(ref y, "Splash haze in gusts (x)", 0f, 3f, 2, () => WeatherState.SplashHazeGusts, v => WeatherState.SplashHazeGusts = v, 1f, null,
                "How much the mist goes with the gusts. 0: even everywhere. 1: a little thicker where a gust passes. High: it blows over the ground in thick bursts with clear ground between. Needs Gusts above 0.");

            AddSection(ref y, "Rain curtains");
            AddSlider(ref y, "Shower edge", 0.25f, 20f, 2, () => WeatherState.PrecipSharp, v => WeatherState.PrecipSharp = v, 15.4933f, null,
                "How sharply a shower ends at its sides.");
            AddSlider(ref y, "Rain cores", 0f, 1f, 2, () => WeatherState.PrecipDetail, v => WeatherState.PrecipDetail = v, 0.6779f, null,
                "How much rain falls in heavy cores with gaps.");
            AddSlider(ref y, "Rain gust sheets", 0f, 3f, 2, () => WeatherState.PrecipRipple, v => WeatherState.PrecipRipple = v, 0.514f, null,
                "Denser sheets of rain in the gusts.");
            AddSection(ref y, "Roof runoff");
            AddSlider(ref y, "Edge drips (x)", 0f, 4f, 2, () => WeatherState.EdgeDrips, v => WeatherState.EdgeDrips = v, 1f, null,
                "Drops falling from roof and rock edges.");
            AddSlider(ref y, "Drips in gusts", 0f, 2f, 2, () => WeatherState.DripsInGusts, v => WeatherState.DripsInGusts = v, 1f, null,
                "A passing gust shakes a short flurry of drops off wet edges and carries them with the wind. After it the edges drip less for some seconds. Needs Gusts above 0 and a fresh wind, and edges that stand still. 0: gusts change nothing.");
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
            AddSection(ref y, "Snow curtains");
            AddSlider(ref y, "Snow fall speed (m/s)", 0.3f, 8f, 1, () => WeatherState.SnowFallSpeed, v => WeatherState.SnowFallSpeed = v, 1.5f, null,
                "How fast snow falls. Slower: carried further by wind.");
            AddSlider(ref y, "Snow thickness", 0.25f, 10f, 2, () => WeatherState.SnowDensity, v => WeatherState.SnowDensity = v, 3f, null,
                "How much a snow shower obscures the view compared with rain.");

            AddSlider(ref y, "Snow shower edge", 0.25f, 20f, 2, () => WeatherState.SnowSharp, v => WeatherState.SnowSharp = v, 3f, null,
                "How sharply a snow shower ends.");
            AddSlider(ref y, "Snow cores", 0f, 1f, 2, () => WeatherState.SnowDetail, v => WeatherState.SnowDetail = v, 0.8f, null,
                "How much snow falls in cores with gaps.");
            AddSlider(ref y, "Snow gust sheets", 0f, 3f, 2, () => WeatherState.SnowRipple, v => WeatherState.SnowRipple = v, 1f, null,
                "Denser sheets of snow in the gusts.");

            AddSection(ref y, "Blowing snow");
            AddSlider(ref y, "Blowing snow", 0f, 5f, 2, () => WeatherState.SnowDrift, v => WeatherState.SnowDrift = v, 0f, null,
                "Snow the wind lifts off the ground. 0: none.");
            AddSlider(ref y, "Blowing snow depth (m)", 0.5f, 40f, 1, () => WeatherState.SnowDriftHeight, v => WeatherState.SnowDriftHeight = v, 5f, null,
                "Starting thickness of nearby blowing snow in a moderate gust. Stronger gusts lift a deeper layer.");
            AddSlider(ref y, "Height growth (%)", 0f, 300f, 0, () => WeatherState.SnowDriftGrowth, v => WeatherState.SnowDriftGrowth = v, 20f, null,
                "Thickness gained during the lifetime of nearby blowing snow. 100% doubles the starting depth and 300% quadruples it. This leaves the base on its path.");
            AddSlider(ref y, "Terrain following (%)", 0f, 100f, 0, () => WeatherState.SnowDriftFollow, v => WeatherState.SnowDriftFollow = v, 50f, null,
                "How strongly nearby blowing snow bends downhill as it travels. Zero keeps the slow natural settling. Higher settings bring snow back towards the slope sooner.");
            AddSlider(ref y, "Blowing snow ease", 0f, 4f, 2, () => WeatherState.SnowDriftLikely, v => WeatherState.SnowDriftLikely = v, 1f, null,
                "How readily the wind lifts snow.");
            AddSlider(ref y, "Blown flake fall (x)", 0f, 2f, 2, () => WeatherState.SnowDriftFall, v => WeatherState.SnowDriftFall = v, 1f, null,
                "Downward speed of powder lifted from the ground. Zero follows the wind horizontally. Falling snow and rain keep their speed.");
            AddSlider(ref y, "Blown flakes (x)", 0f, 4f, 2, () => WeatherState.SnowDriftFlakes, v => WeatherState.SnowDriftFlakes = v, 1f, null,
                "Scales the extra flakes carried by blowing snow in Auto. Zero leaves the mist and natural snowfall.");
            AddSlider(ref y, "Drift lifetime (x)", 0.25f, 4f, 2, () => WeatherState.SnowDriftLife, v => WeatherState.SnowDriftLife = v, 1f, null,
                "How long lifted snow stays airborne. At 1x it fades to a third in about 1.5 weather seconds.");
            AddSlider(ref y, "Blowing snow brightness", 0f, 5f, 2, () => WeatherState.SnowDriftBright, v => WeatherState.SnowDriftBright = v, 1f, null,
                "How bright blown snow is.");
            AddSlider(ref y, "Blowing snow whiteness", 0f, 1f, 2, () => WeatherState.SnowDriftWhite, v => WeatherState.SnowDriftWhite = v, 0.6f, null,
                "Softens blue daylight in shade. Preserves sunset, starlight and moonlight colours.");
            AddSlider(ref y, "Blowing snow distance (m)", 20f, 570f, 0, () => WeatherState.SnowDriftFar, v => WeatherState.SnowDriftFar = v, 300f, null,
                "Range of detailed local snow. Distant ridge plumes have their own range.");
            AddSlider(ref y, "Ridge plume range (km)", 0f, 100f, 1, () => WeatherState.HorizonPlumeKm, v => WeatherState.HorizonPlumeKm = v, 0f, null,
                "One range for snowy ridges from the edge of local blowing snow to the horizon. Zero turns off all ridge plumes.");
            AddSlider(ref y, "Ridge plume size", 0.25f, 3f, 2, () => WeatherState.PlumeSize, v => WeatherState.PlumeSize = v, 1f, null,
                "Scales length, width and height together. 1 keeps the original distant plume size.");
            AddSlider(ref y, "Ridge plume tail", 0.5f, 4f, 2, () => WeatherState.PlumeTail, v => WeatherState.PlumeTail = v, 1f, null,
                "Extends the downwind tail beyond the crest. 2 doubles its reach without widening or lifting the plume.");
            AddSlider(ref y, "Ridge plume height offset (%)", -50f, 50f, 0, () => WeatherState.PlumeHeightOffset, v => WeatherState.PlumeHeightOffset = v, 0f, null,
                "Moves the centre of every ridge plume by a percentage of its full height. Zero centres it on the crest. Negative values lower it. +26 restores the previous height.");
            AddSlider(ref y, "Blowing snow wind (m/s)", 1f, 20f, 1, () => WeatherState.SnowDriftWind, v => WeatherState.SnowDriftWind = v, 7f, null,
                "Wind at which snow starts to lift.");

            AddSection(ref y, "Snowflake field");
            AddSlider(ref y, "Snowflakes", 0f, 40f, 1, () => WeatherState.SnowFlakes, v => WeatherState.SnowFlakes = v, 0.7323f, null,
                "Density scale for the local snowfall. 3 is ordinary and 15 is thick.");
            AddSlider(ref y, "Snowfall intensity", 0f, 1f, 2,
                () => WeatherState.FlakesAuto ? LocalWeatherSound.SnowAtPlayer : WeatherState.FlakesHand,
                v => WeatherState.FlakesHand = v, 1f,
                new AutoSwitch(() => WeatherState.FlakesAuto, v => WeatherState.FlakesAuto = v),
                "AUTO follows falling snow at the player. Turn it off to test snow, visor impacts and hiss even under clear skies. Return to AUTO for natural weather.");
            AddSlider(ref y, "Flake size (x)", 0.2f, 8f, 2, () => WeatherState.SnowFlakeSize, v => WeatherState.SnowFlakeSize = v, 1f, null,
                "How big each flake is.");
            AddSlider(ref y, "Far flake width (x)", 0.1f, 6f, 2, () => WeatherState.SnowFlakeGrow, v => WeatherState.SnowFlakeGrow = v, 1f, null,
                "Minimum apparent width of flakes in the distance.");
            AddSlider(ref y, "Far flake range (m)", 35f, 600f, 0, () => WeatherState.SnowFlakeFar, v => WeatherState.SnowFlakeFar = v, 85.637f, null,
                "Outer limit for individual snowflakes.");
            AddSlider(ref y, "Flake speed (x)", 0.05f, 4f, 2, () => WeatherState.SnowFlakeSpeed, v => WeatherState.SnowFlakeSpeed = v, 1f, null,
                "How fast flakes are seen to go by.");
            AddSlider(ref y, "Flake brightness (x)", 0f, 4f, 2, () => WeatherState.SnowFlakeBright, v => WeatherState.SnowFlakeBright = v, 1f, null,
                "Scales the light on falling and windblown flakes. They still darken in shade.");
            AddSlider(ref y, "Sparkle brightness (x)", 0f, 12f, 2, () => WeatherState.SnowSparkle, v => WeatherState.SnowSparkle = v, 1f, null,
                "Sunlight glints on falling and windblown flakes. Strongest looking toward the sun. 1x is normal, 0 turns glints off.");
            AddSlider(ref y, "Flake opacity (x)", 0f, 4f, 2, () => WeatherState.SnowFlakeShow, v => WeatherState.SnowFlakeShow = v, 1f, null,
                "How solid flakes are.");
            AddSlider(ref y, "Lamps on flakes", 0f, 4f, 2, () => WeatherState.SnowFlakeLamp, v => WeatherState.SnowFlakeLamp = v, 4f, null,
                "How strongly lamps light falling snow.");

        }

        private void AddTab(Vector2 position, float width, string caption, int group, string tooltip)
        {
            WsButton button = SmallButton(position, tooltip, width);
            button.Size = new Vector2(width, 0.030f);
            button.CaptionScale = 0.56f;
            Add(button);
            _toggles.Add(new ToggleBinding(caption, button, () => { _group = group; _rebuild = true; }, () => caption, () => _group == group));
        }

        // Put the selector in the scrolling page. Keep the position of the
        // shared rows when switching material and never change the weather.
        private static int SelectedKind(int page) =>
            page == GroupPlayer ? _playerKind : page == GroupSurface ? _surfaceKind : _kind;

        private float _afterPicker;

        private void MaterialPicker(ref float y)
        {
            int page = _group;
            y += 0.004f;
            Add(new WsRule(y, true));
            y += 0.021f;
            for (int k = KindRain; k <= KindDust; k++)
            {
                int kind = k;
                string caption = Materials.OnPage(kind).Tab;
                string scope = page == GroupPlayer ? "helmet and sound" : page == GroupSurface ? "surface" : "precipitation";
                string hint = "Show " + caption.ToLowerInvariant() + " " + scope +
                    " controls below. The bar marks the active weather. It pulses in automatic mode.";
                WsButton button = SmallButton(new Vector2((kind - 1) * 0.162f, y), hint, 0.156f);
                button.Size = new Vector2(0.156f, 0.027f);
                button.CaptionScale = 0.51f;
                button.Sub = true;
                button.Mark = () => InUse(kind);
                Add(button);
                _toggles.Add(new ToggleBinding(((MenuPage)page) + " " + caption, button, () =>
                {
                    if (SelectedKind(page) == kind) return;
                    if (page == GroupPlayer) _playerKind = kind;
                    else if (page == GroupSurface) _surfaceKind = kind;
                    else _kind = kind;
                    _rebuild = true;
                }, () => caption, () => SelectedKind(page) == kind));
            }
            y += 0.021f;
            Add(new WsRule(y, true));
            y += 0.019f;
            _afterPicker = y;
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

            // Rebuild the visible rows after a mode change from the menu, a preset or a chat command.
            // Screen size changes also require new hint wrapping.
            if (_rebuild || WeatherState.CloudDrawNew != _cloudModeAtLayout || HintScreen() != _hintRoomUsed || _builtGroup == (int)MenuPage.Surface && SizeRows() != _sizesAtLayout
                || (_builtGroup == GroupStatus && !_statusDetails && Faults.Any != _faultAtLayout))
            {
                _rebuild = false;
                _hintRoomUsed = HintScreen();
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
                return ShelterFeed.DropLevel > 0f && id != 0 && !ShelterFeed.GlassInReach ? "Rain drops: none worked out, as there is no glass within 15 m." : "Rain drops: on no grid (none within 15 m, or not raining).";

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
                + DropSim.DropCount + " drops, " + DropSim.MovingCount + " moving. Glass here is as wet as " + (ShelterFeed.Soaked / 15f).ToString("0", CultureInfo.InvariantCulture) + " s of the heaviest rain would make it.";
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

            sb.Append("Precipitation: material ").Append(material).Append(WeatherState.TypeAuto ? " (by temperature; where you are it is " : " (picked by hand; where you are it is ")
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
                .Append("; glass grain ").Append(ShelterFeed.GlassGrainBuilt.ToString("0.00", c))
                .Append(", mist ").Append(ShelterFeed.GlassMistBuilt.ToString("0.00", c))
                .Append("; deepest on any ground in sight ").Append(GroundRecord.InSight.ToString("0.00", c)).Append('.');
            sb.AppendLine().Append("  ").Append(GroundRecord.SaysHere());
            return sb.ToString();
        }

        // The menu polls every frame. Assemble these strings at most four times a second.
        private string StatusText()
        {
            int tick = System.Environment.TickCount;
            if (_statusCache == null || unchecked((uint)(tick - _statusTick)) >= 250u)
            {
                _statusCache = ReadStatus(_statusDetails);
                _statusTick = tick;
            }
            return _statusCache;
        }

        private static void AppendCompactStatus(StringBuilder sb, bool air, bool here, float warmth, float wind,
            float precipitation, bool split, bool recording)
        {
            if (!air)
                sb.AppendLine("No air here.");
            else if (!here)
                sb.AppendLine("Waiting for local weather.");
            else
            {
                var culture = CultureInfo.InvariantCulture;
                sb.Append(warmth.ToString("0.0", culture)).Append(" °C, wind ")
                    .Append(wind.ToString("0.0", culture)).Append(" m/s");
                if (precipitation > 0f)
                    sb.Append(", precipitation ").Append((precipitation * 100f).ToString("0", culture)).Append("%");
                sb.AppendLine();
            }
            sb.Append(split ? "Near and far clouds" : "Classic clouds")
                .Append(recording ? "  |  The test runs" : "");
        }

        private static string ReadStatus(bool details)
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
            if (WeatherState.DrawFixed > 0f && WeatherState.CloudDrawNew)
                sb.AppendLine("Fixed map test active. Move Far map reach to clear it.");
            if (!details)
            {
                AppendCompactStatus(sb, Planets.AirHere, WeatherMap.HereValid, WeatherMap.HereWarmth,
                    WeatherState.WindSpeedNow, WeatherState.RainHere, WeatherState.CloudDrawNew, OneTest.Running);
                return sb.ToString();
            }
            sb.AppendLine(Planets.Line());
            sb.AppendLine(PlanetFactors.Line());
            sb.Append("Weather kept with the world: ").AppendLine(WorldStore.Status);

            sb.Append("Wind heading ").Append(WeatherState.WindAngleNow.ToString("0", CultureInfo.InvariantCulture))
                .Append(" at ").Append(WeatherState.WindSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s, falling at ")
                .Append(WeatherState.FallSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s (gravity ")
                .Append(WeatherState.Gravity.ToString("0.00", CultureInfo.InvariantCulture)).Append(" g, air ")
                .Append(WeatherState.AirDensity.ToString("0.00", CultureInfo.InvariantCulture)).AppendLine(").");
            sb.AppendLine(PrecipStatus());
            sb.Append("Wind here: steady ").Append(WeatherState.WindSpeedLocal.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s, now ")
                .Append(WeatherState.WindSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s with its gusts; gustiness from the weather ")
                .Append((Gusts.Natural * 100f).ToString("0", CultureInfo.InvariantCulture)).Append("% (rising ").Append((Sky.NewHere?.Rising ?? WeatherMap.HereRising).ToString("0.00", CultureInfo.InvariantCulture))
                .Append(Sky.NewHere != null ? ", the edge of a storm's cold air " : ", drawn in or blown out ").Append((Sky.NewHere?.Outflow ?? 0f).ToString("0.0", CultureInfo.InvariantCulture)).Append(Sky.NewHere != null ? "), times your setting = " : " m/s), times your setting = ")
                .Append((Gusts.Strength * 100f).ToString("0", CultureInfo.InvariantCulture)).AppendLine("%.");
            sb.AppendLine(WindSound.Status);
            sb.AppendLine(RainSound.Status);
            sb.AppendLine(LocalWeatherSound.Status);
            sb.AppendLine(Sky.FallsStatus);
            sb.AppendLine(EdgeDrips.Status);
            sb.AppendLine(SnowDeep.Status);
            sb.AppendLine(Lightning.Status);
            sb.AppendLine(ShelterFeed.RoomStatus);
            sb.AppendLine(RainStops.Status);
            sb.AppendLine(RainTops.Status);
            sb.AppendLine(Sky.SkyLightStatus());
            sb.AppendLine(DropStatus());
            sb.AppendLine(Visor.Status);
            sb.AppendLine(Lights.Status);
            if (Scene.GlassStatus.Length > 0)
                sb.AppendLine(Scene.GlassStatus);
            if (PaneShadow.Status.Length > 0)
                sb.AppendLine(PaneShadow.Status);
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

        // Draw the line explicitly. A parent with only a background colour
        // can be invisible on UI skins with no default panel texture.
        private sealed class WsRule : MyGuiControlParent
        {
            private readonly Color _ink;
            public WsRule(float y, bool partition = false)
                : base(position: new Vector2(0f, y), size: new Vector2(Width - 0.04f, 0.0014f), toolTip: null)
            {
                OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
                _ink = partition ? new Color(88, 200, 210, 220) : new Color(97, 155, 181, 182);
            }

            public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
            {
                if (!Visible) return;
                Vector2 size = Size;
                int height = Sandbox.MySandboxGame.ScreenSize.Y;
                if (height > 0) size.Y = Math.Max(size.Y, 1.25f / height);
                var ink = new Color(_ink.R, _ink.G, _ink.B, (byte)(_ink.A * MathHelper.Clamp(transitionAlpha, 0f, 1f)));
                MyGuiManager.DrawRectangle(GetPositionAbsoluteTopLeft(), size, ink);
            }
        }

        private void AddSubtitle(ref float y, string title)
        {
            y += 0.005f;
            Add(new WsRule(y));
            y += 0.014f;
            Add(Label(title, new Vector2(Left, y), 0.68f, "Blue"));
            y += 0.024f;
        }

        private void AddSection(ref float y, string title)
        {
            if (y > 0.023f && y != _afterPicker)
            {
                Add(new WsRule(y));
                y += 0.008f;
            }
            y += SectionGap;
            var panel = new MyGuiControlParent(
                position: new Vector2(0f, y),
                size: new Vector2(Width - 0.04f, 0.024f),
                backgroundColor: Accent,
                toolTip: null);
            panel.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            Add(panel);

            var stripe = new MyGuiControlParent(
                position: new Vector2(Left, y),
                size: new Vector2(0.006f, 0.024f),
                backgroundColor: new Vector4(Accent.X, Accent.Y, Accent.Z, 1f),
                toolTip: null);
            stripe.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER;
            Add(stripe);

            Add(Label(title.ToUpperInvariant(), new Vector2(Left, y), 0.60f, "White"));
            y += 0.029f;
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

        private void AddSlider(ref float y, string label, float min, float max, int decimals, Func<float> get, Action<float> set, float defaultValue, AutoSwitch auto, string tooltip)
        {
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

        // A slider with a stop for each name, the first name (today's picture) fully right. `get` and `set` go by the name's number.
        private void AddSteps(ref float y, string label, string[] names, Func<int> get, Action<int> set, string tooltip)
        {
            int last = names.Length - 1;
            Func<int> at = () => Math.Min(Math.Max(get(), 0), last);
            AddSlider(ref y, label, 0f, last, 0, () => last - at(), v =>
            {
                int to = last - (int)Math.Round(v);
                if (to != at())
                    set(to);
            }, last, null, tooltip);
            _sliders[_sliders.Count - 1].Show = () => names[at()];
        }

        // Puts the marks of where its outcomes land on the slider that was added last.
        private void Marked(SliderMarks marks, string field)
        {
            _sliders[_sliders.Count - 1].Marks = marks;
            _sliders[_sliders.Count - 1].Curve = Settings.CurveOf(field);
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
        private void AddDropdown(ref float y, string label, string[] options, Func<int> get, Action<int> set, string tooltip, Color[] tints = null)
        {
            y += 0.006f;
            MyGuiControlLabel labelControl = Label(label, new Vector2(Left, y), 0.56f, "White");
            SetHint(labelControl, tooltip);
            Add(labelControl);

            var combo = new TintedCombobox(tints,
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
                control.SetToolTip(WrappedHint(text));     // (wrapped onto several lines: WsMenuHints.cs)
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

            /// <summary>What a right-click does, where that is more than putting the default back.</summary>
            public Action Reset;

            /// <summary>What Show says can change with the slider where it is (the rows below "Quality against speed" are moved).</summary>
            public bool Live;

            /// <summary>The thin marks beside the slider's handle (see SliderMarks).</summary>
            public SliderMarks Marks { set => _slider.Marks = value; }
            public SettingCurve Curve { set => _slider.Curve = value; }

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
                        if (Reset != null) Reset();
                        else _set(_defaultValue);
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
                if (Math.Abs(_get() - _lastValue) > 0.0005f || Live && Show() != _valueLabel.Text)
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

            /// <summary>Where what the slider sets comes out, drawn as thin marks on both sides of the handle. Null: no marks.</summary>
            public SliderMarks Marks;

            /// <summary>The curve the slider's value works by, for where its marks stand. Null: none.</summary>
            public SettingCurve Curve;
            private static readonly Color InnerMarkColor = new Color(190, 222, 236, 200);
            private static readonly Color OuterMarkColor = new Color(160, 195, 210, 120);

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

                // (Under the handle, so that one right beneath it is hidden by it.)
                if (Marks != null && Marks.OnSlider(Value, Curve, out float outerLow, out float innerLow, out float innerHigh, out float outerHigh))
                {
                    DrawMark(outerLow, 0.0056f, OuterMarkColor, topLeft.X, midY, transitionAlpha);
                    DrawMark(outerHigh, 0.0056f, OuterMarkColor, topLeft.X, midY, transitionAlpha);
                    DrawMark(innerLow, 0.0080f, InnerMarkColor, topLeft.X, midY, transitionAlpha);
                    DrawMark(innerHigh, 0.0080f, InnerMarkColor, topLeft.X, midY, transitionAlpha);
                }

                float thumbH = size.Y * ThumbHeightFraction;
                float thumbY = topLeft.Y + (size.Y - thumbH) * 0.5f;
                MyGuiManager.DrawRectangle(new Vector2(topLeft.X + fillW - ThumbWidth * 0.5f, thumbY), new Vector2(ThumbWidth, thumbH), ApplyAlpha(Locked ? LockedThumbColor : ThumbColor, transitionAlpha));
            }

            // One thin mark at `at` of the slider's scale, held at the end of the scale if it lies past it.
            private void DrawMark(float at, float tall, Color color, float left, float midY, float transitionAlpha)
            {
                const float Thin = 0.0012f;
                float t = Math.Max(0f, Math.Min(1f, (at - MinValue) / Math.Max(MaxValue - MinValue, 1e-6f)));
                MyGuiManager.DrawRectangle(new Vector2(left + Size.X * t - Thin * 0.5f, midY - tall * 0.5f), new Vector2(Thin, tall), ApplyAlpha(color, transitionAlpha));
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

        // The foot of the weather page. (The new model's own lines are longer than the page is wide.)
        private static string WeatherFigures(string legend)
        {
            string[] lines = WeatherMap.Status.Split('\n');
            for (int n = 0; n < lines.Length; n++)
                lines[n] = WeatherWords.Wrapped(lines[n], WeatherNow.Wide);
            return legend + string.Join("\n", lines);
        }

        // What the weather is doing now (WeatherNow.cs), with room for as many lines as it can come to.
        private void AddWeatherNow(ref float y)
        {
            MyGuiControlLabel now = Label(string.Empty, new Vector2(Left, y - 0.009f), 0.48f, "White");
            now.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(now);
            _readouts.Add(new ReadoutBinding(now, WeatherNow.Text));
            y += WeatherNow.Lines * 0.0129f + 0.004f;
        }
    }
}
