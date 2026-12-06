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
    /// The Ctrl+W pop-up. Sits to one side with no background fade, so the effect of a slider is
    /// visible in the world while it is dragged. Look and controls follow the Realistic Sound Plus
    /// settings menu (RspSettingsMenu.cs): flat dark panel, accent section bars, thin-track sliders,
    /// teal ON / dark OFF toggle buttons.
    /// </summary>
    internal sealed class WsMenu : MyGuiScreenBase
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
        private const int GroupSurface = 0, GroupWeather = 1, GroupStatus = 2, GroupClouds = 3, GroupPrecip = 4, GroupAtmosphere = 5;
        private static int _group = GroupSurface;

        // How far down each group's page is scrolled. Both are kept in the settings file, so the menu
        // opens where it was left, in the next game run too.
        private static readonly float[] ScrollAt = new float[6];
        private MyGuiControlScrollablePanel _scroll;
        private MyGuiControls _target;      // where Add puts a control: the screen itself, or the scrolling page

        public static int SavedGroup
        {
            get { return _group; }
            set { _group = value < 0 || value > GroupPrecip ? GroupSurface : value; }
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
            Add(Label("build " + (Plugin.BuildStamp ?? "?") + "  (load #" + Plugin.LoadGeneration + ")   Ctrl+W closes", new Vector2(-0.075f, y + 0.003f), 0.46f, "White"));

            // The two groups of pages. The lit one is the heading of everything below it.
            y += 0.034f;
            // (Six of them, in two rows of three: in one row their names would not fit.)
            const float tabWide = 0.1537f, tabStep = 0.1597f, tabFirst = -0.1662f;
            AddTab(new Vector2(tabFirst, y), tabWide, "SURFACE", GroupSurface, "Surface effects. Rain, snow and dust on surfaces: what you see on grids, glass, characters and terrain.");
            AddTab(new Vector2(tabFirst + tabStep, y), tabWide, "PRECIPITATION", GroupPrecip, "Precipitation volumes. Rain falling from the cloud, seen from any distance, the raindrop field round you, lightning, and the local wind and gusts that drive them.");
            AddTab(new Vector2(tabFirst + 2f * tabStep, y), tabWide, "CLOUDS", GroupClouds, "How the clouds look: where they sit, how tall they stand, their shape and their light.");
            y += 0.032f;
            AddTab(new Vector2(tabFirst, y), tabWide, "ATMOSPHERE", GroupAtmosphere, "The air: the blue of the sky, the haze over far things and near the ground, the colours of sunset, and the shafts of light in it.");
            AddTab(new Vector2(tabFirst + tabStep, y), tabWide, "WEATHER", GroupWeather, "Weather systems. The model of the planet's weather that the clouds, the precipitation and the surface effects are driven by.");
            AddTab(new Vector2(tabFirst + 2f * tabStep, y), tabWide, "SETTINGS", GroupStatus, "How the plugin runs: whether the weather goes on while the game is paused, what the sky costs to draw, the switches for finding faults, and what the plugin is doing right now.");
            y += 0.030f;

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
            Add(Button("Fill", new Vector2(-0.18f, bottom), buttonSize, "Set everything tracked to fully covered at once.", b => Scene.SetAll(1f)));
            Add(Button("Clear", new Vector2(-0.06f, bottom), buttonSize, "Remove everything that has built up.", b => Scene.SetAll(0f)));
            Add(Button("Shaders", new Vector2(0.06f, bottom), buttonSize, "Rebuild the overlay shader (uses Overlay.dev.hlsli if present) and reload the game's shaders. A changed overlay is checked in the background first, which takes a little while.", b =>
                Notify(Plugin.ReloadShaders())));
            Add(Button("Hot reload", new Vector2(0.18f, bottom), buttonSize, "Swap in the newest built DLL without restarting the game. The menu closes; press Ctrl+W to reopen it.", b =>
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
            bool rain = WeatherState.Type == WeatherState.TypeRain;

            AddSlider(ref y, "Intensity", 0f, 1f, 2, () => WeatherState.Intensity, v => WeatherState.Intensity = v, 0f,
                new AutoSwitch(() => WeatherState.IntensityAuto, v => WeatherState.IntensityAuto = v),
                "How hard it is coming down, for whichever material is chosen. Everything below follows it. Material builds up while this is above 0 and fades when it is 0. On auto it is the rain falling where you are, as the weather system has it and as it is drawn falling from the cloud (with \"Model drives the weather here\" on, under WEATHER). Off auto it is what you set here, and the weather is not asked.");

            MyGuiControlLabel material = Label("Material", new Vector2(Left, y), 0.56f, "White");
            Add(material);
            AddMaterial(new Vector2(0.030f, y), "RAIN", WeatherState.TypeRain);
            AddMaterial(new Vector2(0.115f, y), "SNOW", WeatherState.TypeSnow);
            AddMaterial(new Vector2(0.200f, y), "DUST", WeatherState.TypeDust);
            y += ToggleRow;
            AddToggle(ref y, "Rain or snow by temperature", () => WeatherState.TypeAuto, v => WeatherState.TypeAuto = v,
                "What falls goes by how cold the ground is where you are, as the weather model has it (latitude, height, the kind of ground, and the sun's heating by day): snow at freezing or under, rain where it is warmer, changing over a little either side of freezing so it does not flick back and forth. Needs \"Model drives the weather here\" on. Dust is left alone when picked. Off, the material is the one you pick above.");

            AddSection(ref y, rain ? "Rain: wetting" : WeatherState.Type == WeatherState.TypeDust ? "Dust: build-up" : "Snow: build-up");
            AddSlider(ref y, "Build time (s)", 2f, 300f, 0, () => WeatherState.BuildAuto ? WeatherState.BuildNow : WeatherState.BuildSeconds, v => WeatherState.BuildSeconds = v, 30f,
                new AutoSwitch(() => WeatherState.BuildAuto, v => WeatherState.BuildAuto = v),
                "Seconds for a surface facing straight into a full-strength fall to become fully covered. Lighter falls take longer in proportion, so how fast anything is covered already follows how hard it is coming down. On auto this is 20 seconds: a downpour soaks a bare surface in about that. Off auto it is what you set.");
            if (rain)
            {
                AddSubtitle(ref y, "Wet surfaces");
                AddSlider(ref y, "Wet sheen", 0f, 1f, 2, () => WeatherState.WetSheen, v => WeatherState.WetSheen = v, 0.4f, null,
                    "How glossy wet ground and wet surfaces get, short of standing water. Low is a damp sheen: wet rock and earth go dark and only dully catch the sky. High is close to a mirror. It is the puddles that are meant to mirror the sky; this is everything else that is wet. Drops on the ground are no glossier than this either (on grids and glass they are as glossy as water).");
                AddSlider(ref y, "Wet ground shines out to (m)", 0f, 5000f, 0, () => WeatherState.WetShineFar, v => WeatherState.WetShineFar = v, 600f, null,
                    "Wet ground is dark from any distance, but it only shines close to: from far off a wet hillside does not glint. This is how far off the sheen on wet ground is gone; it is all there out to half of this. Ships and other grids are not affected. At 0 wet ground has its sheen at any distance.");
                AddSlider(ref y, "Reflection in wet surfaces", 0f, 8f, 2, () => WeatherState.SkyMirrorDull, v => WeatherState.SkyMirrorDull = v, 1f, null,
                    "How bright the sky is mirrored in surfaces that are not standing water: wet rock and earth, paint, worn metal. Each shows it blurred by its own roughness. A scale on what the sky gives. Needs Sky light on the world above 0 (Clouds page).");

                AddSubtitle(ref y, "Puddles");
                AddSlider(ref y, "Puddles form at", 0f, 3f, 2, () => WeatherState.Puddles, v => WeatherState.Puddles = v, 1f, null,
                    "How soon puddles come as a surface wets. At 1 they grow in step with the wetting, the first hollows filling early and the last when it is soaked. Higher, and they are all there while the surface is still only damp; lower, and only a soaked surface has many. At 0 there are none. Flat ground, and the level decks and roofs of grids (a face within a few degrees of level: a base not set dead level still counts).");
                AddSlider(ref y, "Puddle coverage", 0f, 1f, 2, () => WeatherState.PuddleCover, v => WeatherState.PuddleCover = v, 0.7f, null,
                    "How much of a flat surface is under puddles once it is as wet as it gets. Low: a few separate pools in the deepest hollows. High: most of it under water, with islands left.");
                AddSlider(ref y, "Puddle size", 0.1f, 20f, 2, () => WeatherState.PuddleSize, v => WeatherState.PuddleSize = v, 1f, null,
                    "How big the hollows are that puddles stand in. At 1 they are some three metres across with smaller ones among them; higher gives broad pools, lower many small ones. Coverage stays as set: the same share of the surface, in larger or smaller pieces.");
                AddSlider(ref y, "Puddle reflection brightness", 0f, 100f, 1, () => WeatherState.SkyMirror, v => WeatherState.SkyMirror = v, 1f, null,
                    "How bright the sky is mirrored in standing water (and anything else as glossy: drops on glass, polished metal). A scale on what the sky gives, which is itself scaled by Sky light on the world (Clouds page): with that at 0.02, about 50 here is the sky at its true brightness. Needs Sky light on the world above 0.");
                AddSlider(ref y, "Puddle reflection sharpness", 0.1f, 8f, 2, () => WeatherState.SkyMirrorSharp, v => WeatherState.SkyMirrorSharp = v, 1f, null,
                    "How sharp the sky is in standing water. Where what is mirrored is on the screen it is taken from the finished picture itself, as sharp as the sky is drawn; where it is off the screen (looking steeply down, the sky mirrored is overhead), from a coarse picture of the whole sky, where a cloud's shape shows and its fine edges do not. Lower blurs it.");
            }

            AddSlider(ref y, "Fade time (s)", 2f, 900f, 0, () => WeatherState.FadeAuto ? WeatherState.FadeNow : WeatherState.FadeSeconds, v => WeatherState.FadeSeconds = v, 120f,
                new AutoSwitch(() => WeatherState.FadeAuto, v => WeatherState.FadeAuto = v),
                "Seconds for a fully covered surface to clear once nothing new arrives on it. On auto it goes by the weather: about a quarter of an hour in still air under an overcast sky, sooner the more wind there is and the more sun gets through, down to about five minutes in a stiff breeze under a clear sky. Off auto it is what you set.");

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
                v => WeatherState.WindAngle = v, 0f,
                new AutoSwitch(() => WeatherState.WindDirectionAuto, v => WeatherState.WindDirectionAuto = v),
                "Heading the wind blows towards, turned around the up axis. With AUTO on it follows the game's weather and the slider is locked.");
            AddSlider(ref y, "Speed (m/s)", 0f, 40f, 1,
                () => WeatherState.WindSpeedAuto ? WeatherState.WindSpeedNow : WeatherState.WindSpeed,
                v => WeatherState.WindSpeed = v, 6f,
                new AutoSwitch(() => WeatherState.WindSpeedAuto, v => WeatherState.WindSpeedAuto = v),
                "Wind speed. Faster wind tilts the fall further and plasters the windward side sooner. With AUTO on it follows the game's weather and the slider is locked.");
            AddSlider(ref y, "Fall speed (m/s)", 0f, 12f, 1,
                () => WeatherState.FallSpeedAuto ? WeatherState.FallSpeedNow : WeatherState.FallSpeed,
                v => WeatherState.FallSpeed = v, 1.5f,
                new AutoSwitch(() => WeatherState.FallSpeedAuto, v => WeatherState.FallSpeedAuto = v),
                "How fast the material falls in still air. Against the wind speed this sets how steeply it comes in. With AUTO on it is worked out from the material (snow about 1.5 m/s on Earth, dust 0.5, rain 7), this planet's gravity and its air density, and the slider is locked.");

            if (rain)
            {
                AddSlider(ref y, "Peak wind (m/s)", 10f, 100f, 0, () => WeatherState.RainPeakWind, v => WeatherState.RainPeakWind = v, 50f, null,
                    "The air speed across a surface at which rain on it reaches its peak movement, with the surface fully streaked. From still air up to this speed drops go smoothly from sitting, to running, to streaks. Lower it and all of that happens at lower speeds.");

                AddSection(ref y, "Rain: drops");
                AddSlider(ref y, "Drop size", 0.4f, 3f, 2, () => WeatherState.RainDropSize, v => WeatherState.RainDropSize = v, 1f, null,
                    "Size of every drop. 1 is normal. There are no kinds of drop: each lands small, swells, and its size decides how it moves.");
                AddSlider(ref y, "Size spread", 0f, 2f, 2, () => WeatherState.RainSpread, v => WeatherState.RainSpread = v, 0.6f, null,
                    "How far apart the smallest and largest drops are. Drops grow by swelling and by absorbing one another; this sets how big they may get. 0 keeps all drops much alike (up to 3 mm); 2 lets running drops grow to 9 mm. The biggest drops are always the ones that run.");
                AddSlider(ref y, "Small drop grip", 0f, 2f, 2, () => WeatherState.RainSmallGrip, v => WeatherState.RainSmallGrip = v, 1f, null,
                    "How much harder small drops hold on than large ones. Lower it and smaller drops start to run too; at 0 every drop lets go as easily as the largest. Raise it and only the biggest move. 1 is normal.");
                AddSlider(ref y, "Drop friction", 0.25f, 4f, 2, () => WeatherState.RainFriction, v => WeatherState.RainFriction = v, 1f, null,
                    "How strongly a surface holds on to drops, small and large. Higher is stickier: drops run slower at any given wind or slope and need more push to start. Lower lets them slide faster. 1 is normal.");
                AddSlider(ref y, "Drop wander", 0f, 2f, 2, () => WeatherState.RainWander, v => WeatherState.RainWander = v, 1f, null,
                    "How much a running drop's heading drifts from side to side. Each drop drifts by its own amount. 1 is normal; 0 runs them dead straight.");
                AddSlider(ref y, "Trail jaggedness", 0f, 2f, 2, () => WeatherState.RainJag, v => WeatherState.RainJag = v, 1f, null,
                    "How sharply a running drop kinks: it catches every centimetre or so and goes off at a new angle, so its trail is a run of short straight pieces. 0 leaves only the smooth wander.");
                AddSlider(ref y, "Speed variation", 0f, 1.5f, 2, () => WeatherState.RainVary, v => WeatherState.RainVary = v, 1f, null,
                    "How uneven a running drop's speed is: how much drops differ from one another, and how much one drop hangs and surges along its run. 1 is normal; 0 is even.");
                AddSlider(ref y, "Rain rate", 0f, 20f, 2,
                    () => WeatherState.RainDropAmountAuto ? WeatherState.RainDropAmountNow : WeatherState.RainDropAmount,
                    v => WeatherState.RainDropAmount = v, 1f,
                    new AutoSwitch(() => WeatherState.RainDropAmountAuto, v => WeatherState.RainDropAmountAuto = v),
                    "How fast rain lands on a surface: at 1, about 30 new drops a square metre a second in the heaviest rain, and less in proportion as the storm eases. It does not set how many drops there are; that comes out of drops landing, joining, running off and drying. With AUTO on it follows the intensity (15 at full intensity) and the slider is locked.");

                AddSlider(ref y, "Spray share", 0f, 1f, 2, () => WeatherState.RainLee, v => WeatherState.RainLee = v, 0.3f, null,
                    "Rain lands on a surface by its angle to the rain's own direction (wind and fall together): all of it square on, none where the rain runs parallel to the surface or it faces away. This is the share that gets round anyway as fine spray: most to surfaces side-on to the rain, least to ones facing straight away. It lands as small drops that gather and run by the same rules, only later and less often. 0 leaves sheltered faces dry.");

                AddSection(ref y, "Rain: glass");
                AddSlider(ref y, "Distortion", 0f, 3f, 2, () => WeatherState.RainBend, v => WeatherState.RainBend = v, 1f, null,
                    "Master control: how far water on glass bends the view, applied equally to drops, trails, frost and warble. It does not change how much of each there is; the sliders below do that. 1 is normal; 0 turns all bending off.");
                AddSlider(ref y, "Lamp glints", 0f, 5f, 2, () => WeatherState.RainGlint, v => WeatherState.RainGlint = v, 1f, null,
                    "How strongly drops on glass catch your suit light and the lighting blocks close by (up to seven, within 25 m). A drop shows a lamp the way it shows the world behind the pane, bent by the same Distortion; a lamp on your side is seen at its reflection in the pane. Within about 8 m. There are no shadows in it: a lamp behind a wall still glints. 0 turns it off.");
                AddSlider(ref y, "Glass mist", 0f, 1f, 2, () => WeatherState.RainMist, v => WeatherState.RainMist = v, 0.3f, null,
                    "How fogged a wet pane is between the drops. Mist dims and blurs the view; drops, their trails and the paths they have just swept are clear windows through it. 0 turns it off.");
                AddSlider(ref y, "Glass frost", 0f, 1f, 2, () => WeatherState.RainFrost, v => WeatherState.RainFrost = v, 0.7f, null,
                    "Fine, rough grain over a pane in the rain, like frosted glass. This is its full strength. It builds up gradually as rain lands, is stripped off by fast air, and has to build up again afterwards; it drifts slowly the way the drops go. Drops and the paths they have just swept are clear of it. 0 turns it off.");
                AddSlider(ref y, "Frost and mist build time (s)", 1f, 15f, 1, () => WeatherState.RainFrostSeconds, v => WeatherState.RainFrostSeconds = v, 8f, null,
                    "Seconds for frost and mist to gather on glass, in the heaviest rain: when the rain starts, after wind has stripped the frost, and where drops have wiped paths through them. Lighter rain takes longer in proportion.");
                AddSlider(ref y, "Frost wind hold", 0.25f, 6f, 2, () => WeatherState.RainFrostHold, v => WeatherState.RainFrostHold = v, 1f, null,
                    "How well frost holds against wind. The air speed needed to strip it is multiplied by this: at 2 it survives twice the wind it does at 1, at 0.5 half. It comes off the same way, only later or sooner. 1 is normal.");
            }

            // The visor is there whatever the weather; only what lands on it depends on the material.
            AddSection(ref y, "Helmet visor");
            AddToggle(ref y, "Helmet visor", () => WeatherState.RainVisor, v => WeatherState.RainVisor = v,
                "In first person with the helmet closed, you look out through a visor: its frame around the edge of the view, grime on the glass, glare from bright lights, your breath fogging it, and whatever the weather puts on it. The game draws no visor of its own in first person. Off: none of it.");
            AddSlider(ref y, "Visor frame and tint", 0f, 1.5f, 2, () => WeatherState.VisorFrame, v => WeatherState.VisorFrame = v, 1f, null,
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
            AddSlider(ref y, "Visor grime", 0f, 2f, 2, () => WeatherState.VisorGrime, v => WeatherState.VisorGrime = v, 1f, null,
                "Dust on the outside of the visor, drawn from the lens dirt picture chosen above. It does not blur the view: it catches light, so a bright point on or behind it (a drop with a lamp in it, a lamp itself) blooms on the dust around it, in the dust's own shape and colour. It settles over a few minutes; running drops cut clean paths through it and steady rain washes most of it off. 0 keeps the visor clean.");
            AddSlider(ref y, "Visor focus blur", 0f, 5f, 2, () => WeatherState.VisorFocus, v => WeatherState.VisorFocus = v, 1f, null,
                "How far out of focus the visor is. Your eye is set on the world, far off, and the visor is a hand's width away, so what is on it blurs: drops lose their edges, dust swells into soft discs, a lit drop spreads into a disc of light. Only what the visor adds is blurred (water, grime and scratches alike); the world stays sharp, and so does the frame. 0 is off.");
            AddSlider(ref y, "Visor shake in wind", 0f, 4f, 2, () => WeatherState.VisorShake, v => WeatherState.VisorShake = v, 1f, null,
                "A very slight, quick trembling of the whole visor (drops, grime, scratches and frame together) when air is rushing past the helmet: in a strong gust of wind, and when you are flying fast through the air. It goes by the speed of the air past you (the wind with its gusts, less your own speed) and by how much air there is: nothing in a light wind, in still air at walking pace, or in vacuum. 0 turns it off.");
            AddSlider(ref y, "Visor colour fringe", 0f, 3f, 2, () => WeatherState.VisorFringe, v => WeatherState.VisorFringe = v, 1f, null,
                "Colour fringing: the visor bends red, green and blue by slightly different amounts, so the edges of things split into colours, more towards the edge of the view. It is the visor's own and only shows with the visor down. 0 turns it off.");
            AddSlider(ref y, "Visor scratches", 0f, 3f, 2, () => WeatherState.VisorGlare, v => WeatherState.VisorGlare = v, 1f, null,
                "Fine scratches in the visor, running every way. They only show where they catch light: a scratch throws light sideways across itself, so around a bright source the scratches that run round it light up as arcs, and shift as your head moves. 0 turns them off.");
            AddSlider(ref y, "Visor breath mist", 0f, 6f, 2, () => WeatherState.VisorBreathAuto ? WeatherState.VisorBreathNow : WeatherState.VisorBreath, v => WeatherState.VisorBreath = v, 1f,
                new AutoSwitch(() => WeatherState.VisorBreathAuto, v => WeatherState.VisorBreathAuto = v),
                "How heavily your breath mists the visor at each breath out, clearing again in a couple of seconds. It is the same mist the rain makes, so drops cut clear paths through it. On auto it goes by how damp the air is where you are, as the weather model has it: slight in dry air, heavy in air that is holding nearly all the water it can, and heavier again while it rains. Off auto it is what you set, up to 6 (it was 2 at the most). Running and sprinting make the breaths quicker and heavier either way.");
            AddSlider(ref y, "Breath mist reach", 0f, 1f, 2, () => WeatherState.VisorBreathSpread, v => WeatherState.VisorBreathSpread = v, 0f, null,
                "How much of the visor your breath mists. At 0 only a patch low down in front of the mouth. Higher, the patch spreads up and out from there. At 1 the whole visor mists over.");
            AddSlider(ref y, "Visor scale", 0.55f, 3f, 2, () => WeatherState.RainVisorScale, v => WeatherState.RainVisorScale = v, 1f, null,
                "How large everything on the visor is seen: drops, trails, grime and the gaps between them together. Below 1 everything is smaller and more of it is in view; above 1 larger and less. It is the visor moved further from or nearer to the eye; nothing about how the drops behave changes. 1 is normal.");
            AddSlider(ref y, "Visor head bob", 0f, 2f, 2, () => WeatherState.RainVisorBob, v => WeatherState.RainVisorBob = v, 1f, null,
                "How much the visor shifts as your head moves inside the helmet, in all three directions. G-force throws the head the other way to any change of speed, yours or your ship's: land hard and the visor seems to rise. Each footfall knocks it down, a little forward and to one side (harder and quicker at a run or a sprint, no two alike). Forward and back show as the water growing and shrinking. Each knock dies away in a few swings. At 1 a sprint moves it about 5% of the visor; 0 turns it off.");

            if (rain)
            {
                AddSection(ref y, "Rain: on the visor");
                AddSlider(ref y, "Visor rain amount", 0f, 5f, 2, () => WeatherState.RainVisorAmount, v => WeatherState.RainVisorAmount = v, 1f, null,
                    "How much rain the visor gets, against everything else. It multiplies the rain landing on the visor; below 1 it also thins the visor's mist and frost. Every other rain setting applies to the visor as it is. Under a roof or in a closed cockpit nothing new lands; the water is kept while the visor is up. 1 is normal; 0 is none.");
                AddSlider(ref y, "Visor distortion", 0f, 20f, 1, () => WeatherState.RainVisorBend, v => WeatherState.RainVisorBend = v, 1f, null,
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
            AddSection(ref y, "Planet weather model");
            AddToggle(ref y, "Weather model", () => WeatherState.SkyModel, v => WeatherState.SkyModel = v,
                "A very simple model of the weather of the planet you are at, on a map of the whole planet about 3 km to a cell: wind in bands by latitude stirred by a few slow pressure systems, water rising off wet ground, cloud forming where humid air is lifted, rain falling from thick cloud. Its map is shown on the planet as one flat layer, to judge the model by; it does not drive the surface effects yet.");
            AddToggle(ref y, "Hide the game's own weather", () => WeatherState.HideStock, v => WeatherState.HideStock = v,
                "Puts the game's own cloud layers and its weather out of sight, so the model's layer is the only weather showing. The game's clouds are simply not drawn, and its weather is held at no strength: no fog, rain, sound or lightning from it, and it no longer changes what solar panels and wind turbines get. Nothing is deleted; turn this off and it all comes back.");
            AddToggle(ref y, "Model drives the weather here", () => WeatherState.SkyDrive, v => WeatherState.SkyDrive = v,
                "The model sets the storm strength where you are from the rain on its map: under a raining part of the map the surface effects come on, at the strength the map has, and ease off as it passes. Wind set to auto takes its direction and speed from the model too. The Intensity slider does nothing while this is on; your own setting comes back when it is turned off.");
            AddRatioSlider(ref y, "Time speed (x)", 2000f, () => WeatherState.SkySpeed, v => WeatherState.SkySpeed = v, 120f,
                "How fast the planet's weather runs against your own time. At 120 a minute of yours is two hours of weather. 0 stops it. Above a few hundred the model cannot keep up on every update and runs as fast as it can.");
            AddSlider(ref y, "Daily heating", 0f, 3f, 2, () => WeatherState.DailyHeating, v => WeatherState.DailyHeating = v, 1f, null,
                "How much the sun heating the ground counts. The ground warms where the sun stands over it, more on dry ground and much less under cloud, and cools after dark; it follows the sun by a couple of hours of the planet's time. Heated ground sets off rising air over far more of its area, so towers build through the day over sunlit land and die down at night. At 0 the ground is as warm at night as by day, as it was before. 1 is the heating as worked out; higher multiplies the day's part of it, for more and stronger rising over sunlit land. The night is left as it is at 1. Show: Warmth shows the ground as the sun has left it.");
            AddSlider(ref y, "Pressure systems", 0f, 24f, 0, () => WeatherState.SkySystems, v => WeatherState.SkySystems = v, 7f, null,
                "How many slow-moving lows and highs are kept going at once. They are only wind: air turning round a middle, rising in a low and sinking in a high. Storms form where they lift humid air. 0 leaves only the bands of wind, the mountains and the warm wet ground to make weather.");
            AddDropdown(ref y, "Show", new[] { "Cloud", "Ground wetness", "Warmth", "Humidity", "Wind speed", "Lift", "Height of the ground" },
                () => WeatherState.SkyShow, choice => WeatherState.SkyShow = choice,
                "What to show on the planet. Cloud is the model's result. The others are its workings, in false colour from blue (low) through green to red (high): what the ground gives it, and the fields it carries.");

            y += 0.004f;
            MyGuiControlLabel model = Label(string.Empty, new Vector2(Left, y), 0.48f, "White");
            model.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(model);
            _readouts.Add(new ReadoutBinding(model, () => WeatherMap.Status));
            y += 0.17f;
        }

        // Everything under CLOUDS: how the weather model's map is drawn as cloud (Sky.cs).
        private void CloudsPage(ref float y)
        {
            AddSection(ref y, "Where the cloud is");
            AddSlider(ref y, "Lowest cloud base (m)", 50f, 15000f, 0, () => WeatherState.SkyHeight, v => WeatherState.SkyHeight = v, 2000f, null,
                "The lowest the base of any cloud can be, in metres over the planet's low ground. That is where cloud forms in damp air over low country. Everything else only ever puts the base higher than this, and is worked out, not set: drier air has to rise further before it turns to cloud, by 25 m for each per cent short of full its humidity is where it stands; broad high country lifts the base with it (see Base follows high ground); and where wind is forced up a slope the base lifts to the crest.");
            AddSlider(ref y, "Cloud depth (m)", 300f, 12000f, 0, () => WeatherState.SkyDepth, v => WeatherState.SkyDepth = v, 3500f, null,
                "How far the very tallest cloud can stand above the cloud base: the top of a rain cloud. How much of this other cloud uses is set by the next two.");
            AddSlider(ref y, "Base follows high ground", 0f, 1f, 2, () => WeatherState.BaseFollow, v => WeatherState.BaseFollow = v, 0.6f, null,
                "The level at which air turns to cloud is much the same over a whole region, so the base of the cloud is flat, and a mountain taller than it stands in the cloud. Broad high country raises it, gently. This is how much of the way: at 0 the base is one height everywhere and all high ground is in cloud; at 1 it rises the full height of the land, taken over some tens of kilometres, so only single peaks and ridges reach into it. Apart from this, where the weather model has wind forced up a slope the base lifts to the crest, which is the cloud that forms on and streams off a peak.");
            AddSlider(ref y, "Fair-weather height", 0.05f, 1f, 2, () => WeatherState.CloudShallow, v => WeatherState.CloudShallow = v, 0.3f, null,
                "How tall cloud stands where the weather model has only a little of it, as a share of the cloud depth. At 0.3 fair-weather heaps fill the bottom third. At 1 all cloud is the full depth.");
            AddSlider(ref y, "Cover from the model", 0.5f, 6f, 1, () => WeatherState.CloudCover, v => WeatherState.CloudCover = v, 2.4f, null,
                "How much sky a given amount of cloud on the weather model's map fills. Lower leaves more blue between the heaps; higher joins them into sheets sooner.");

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
            AddSlider(ref y, "Cell map: width (m)", 500f, 8000f, 0, () => WeatherState.ConvectionSize, v => WeatherState.ConvectionSize = v, 2500f, null,
                "Where the model has the air rising, the cloud does not go up as one mound: it goes up in separate towers, one to each rising bubble of air. The model says where air rises and how hard; this pattern says where each bubble is inside that. This is roughly the width of one. Each tower gets its own height.");
            AddSlider(ref y, "Cell map: how much blooms", 0.05f, 1f, 2, () => WeatherState.ConvectionAmount, v => WeatherState.ConvectionAmount = v, 0.55f, null,
                "How much of a place where the air is rising actually goes up into towers. Low, and a few towers stand apart over a wide shallow layer. Higher, and they crowd together until they fill it. Over the last fifth of the setting the towers also stop differing in height, so that at 1 the whole of a rising place goes up as one mass, as high as the rising takes it.");
            AddSlider(ref y, "Cell life (minutes)", 0f, 240f, 0, () => WeatherState.CellLife, v => WeatherState.CellLife = v, 40f, null,
                "How long a rising bubble of air lasts, in the planet's time (so it goes faster with Time speed). The cloud over it builds higher and higher while the air keeps rising, stands a while, then sinks back, and another starts with a strength of its own. Only a strong one gets all the way up and grows an anvil, which stays on a little after its tower has sunk. At 0 cells do not change: each keeps the height it has.");
            AddSlider(ref y, "Edges rise faster (x)", 1f, 10f, 1, () => WeatherState.TowerEdgeRise, v => WeatherState.TowerEdgeRise = v, 2f, null,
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
            AddSlider(ref y, "Streams downwind", 0f, 1f, 2, () => WeatherState.AnvilStream, v => WeatherState.AnvilStream = v, 1f, null,
                "How far the wind at the top of the weather draws an anvil out downwind of its tower, in one trail that gets fainter. At 0 it spreads evenly round the tower. How far a tower's anvil goes also follows how much rising that tower has to spare beyond what got it to the top: a tower that only just gets there keeps its anvil over itself. It is never drawn further than a few towers' widths, so it stays joined to the tower it came from.");
            AddSection(ref y, "Light");
            AddSlider(ref y, "Cloud brightness", 0f, 4f, 2, () => WeatherState.SkyBright, v => WeatherState.SkyBright = v, 1f, null,
                "How bright the cloud is, as a multiple of what the game's own sun gives it. At 1 the cloud is lit by the same sun, at the same strength, as the ground and your ship, which makes thick cloud facing the sun a little brighter than anything else in the picture, as it is in life. It moves the cloud only: the sky and the haze have Air brightness. The line at the bottom of this page says what the game's sun is.");
            AddSlider(ref y, "Cloud density", 0.05f, 4f, 2, () => WeatherState.SkyOpacity, v => WeatherState.SkyOpacity = v, 1f, null,
                "How thick the cloud itself is. Higher is more solid, with darker undersides; lower is thin and hazy.");
            AddSlider(ref y, "Light from sky and ground", 0f, 2f, 2, () => WeatherState.CloudUnderlight, v => WeatherState.CloudUnderlight = v, 1f, null,
                "The light that reaches cloud from all round and not straight from the sun: sunlight the air overhead has scattered down, and sunlight the lit ground below sends back up. It is what lights the underside and the shaded folds. Both are worked out from the sun where the cloud is, so they redden and fail with it at the edge of night, and the sky gives a little for a short while after (twilight). 1 is as worked out; 0 leaves cloud lit by the sun alone, black wherever the sun does not reach.");

            AddSlider(ref y, "Sky light on the world", 0f, 0.1f, 4, () => WeatherState.SkyLight, v => WeatherState.SkyLight = v, 0.03f, null,
                "The game lights everything, besides its sun, with one even light from all round that knows nothing of this sky: so at sunset the ground is black under a sky half full of blazing cloud. With this, the sky as it is drawn (cloud, air and the lit ground, all round you) lights the ground, ships and characters: each surface by the part of the sky it faces, so what faces the red cloud is red and what faces the dark side stays dark. 1 is the light as worked out; higher is more. At 0 the game's own light is left as it is. Needs the Shaders button (or a restart) once after this was added.");
            AddSlider(ref y, "Sky light indoors", 0f, 1f, 2, () => WeatherState.SkyLightIndoors, v => WeatherState.SkyLightIndoors = v, 0.15f, null,
                "How much of the light from all round reaches what is in a sealed room or under a roof, and how much of the sky is mirrored in glossy surfaces there. The game's lighting does not know indoors from out, so without this every floor inside a building mirrors the sky and looks wet. At 0 nothing indoors gets any (lamps and the sun through an opening still light it); at 1 indoors is lit as the open is. Goes by the same maps of shelter as keep the rain off.");
            AddSlider(ref y, "Game's own fill light kept", 0f, 1f, 2, () => WeatherState.SkyLightKeeps, v => WeatherState.SkyLightKeeps = v, 0.15f, null,
                "How much of the game's own even light from all round is kept beside the sky's light above. It lights indoors as well as out, so a little of it keeps rooms and deep shadow from going quite black; at 1 it is all still there and the sky's light is added on top.");
            AddSlider(ref y, "Shadows on the ground", 0f, 1f, 2, () => WeatherState.CloudGroundShadow, v => WeatherState.CloudGroundShadow = v, 0.6f, null,
                "How dark the shadow of the cloud is on the ground, on ships and on anything else under it. At 1 no direct sunlight gets through thick cloud. How dark a cloud's shadow is follows how thick the cloud is between the ground and the sun: a thin cloud takes off a little of the sunlight, an ordinary heap about half, a deep tower nearly all of it, because light is thrown about inside cloud and much of it still comes out underneath. (Cloud density changes it too, as it changes how thick the cloud is.)");
            AddToggle(ref y, "Shadows in the game's sunlight", () => WeatherState.CloudSunShadow, v => WeatherState.CloudSunShadow = v,
                "On: cloud shadow is given to the game's own lighting as shadow, the same as the shadow of a mountain. Only sunlight is cut; lamps, glowing things and the light of the sky are not, and the game's haze lies over the shadow as it does over everything else. Off: the shadow is laid over the finished picture, which dims everything alike, haze included, and looks pasted on at a distance. Needs the game's shadows turned on in its graphics settings; if they are off, the old way is used.");
            AddSlider(ref y, "Overcast dimming", 0f, 1f, 2, () => WeatherState.CloudOvercast, v => WeatherState.CloudOvercast = v, 0.5f, null,
                "How much thick cloud overhead dims the light of the sky on everything near you: the soft light that fills the shade, not the sun. It does nothing under a clear or lightly clouded sky. It comes in as the model's cloud where you are passes about a third cover, is full at about four fifths or wherever it rains, and eases in and out over a few seconds. At 1, full overcast leaves 15% of the sky's light. The line at the bottom of this page says what it is doing now.");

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
            AddSlider(ref y, "Density", 0f, 4f, 2, () => WeatherState.CloudHaze, v => WeatherState.CloudHaze = v, 1f, null,
                "How much air there is to look through. With our own air on this is how thick the air is altogether: the depth of the blue of the sky and how soon far ground and far cloud pale. With it off, it is only how much far cloud pales.");
            AddSlider(ref y, "Density fall off", 1f, 12f, 1, () => WeatherState.AirHorizon, v => WeatherState.AirHorizon = v, 1f, null,
                "Pushes the haze out towards the edge of what you can see. At 1 the air counts the same whichever way you look through it. Higher, and air looked straight through (down at the ground below you from high up, or straight overhead) counts for that many times less, while air looked along (out to the horizon, or across the rim of the planet from space) counts in full. So the ground under you clears and the haze stays at the horizon. It works on everything our air does: the blue of the sky, the paling and reddening of far things, mist and shafts of light. It needs Our own air on.");
            AddRatioSlider(ref y, "Air brightness", 50f, () => WeatherState.AirBright, v => WeatherState.AirBright = v, 1f,
                "How bright our air is (the sky, the haze over far things and the shafts of light), as a multiple of what the game's own sun gives it. At 1 the air scatters that sun's light as real air does, which leaves a clear sky several times dimmer than sunlit cloud. Much above that, the haze over the planet outshines the cloud, and the game darkens the whole picture to make up for it, so the cloud looks grey.");
            AddSlider(ref y, "Air depth (m)", 1000f, 12000f, 0, () => WeatherState.AirDepth, v => WeatherState.AirDepth = v, 4000f, null,
                "The height over which the air thins to about a third. Higher and the blue reaches further up and the planet has a thicker rim of air seen from space.");
            AddSlider(ref y, "Haze intensity", 0f, 30f, 1, () => WeatherState.AirMist, v => WeatherState.AirMist = v, 2f, null,
                "Haze is the air itself, which scatters blue: it is what makes the sky blue and far things pale and bluish, and it is the same everywhere. Mist is water in the air near the ground, which scatters all colours alike and so is white. It is not the same everywhere: it goes by how humid the weather model has the air, over a wide area, so it lies thick over wet country and under rain and thins away to nothing over desert, changing smoothly from one to the other. This is how much mist fully humid air has. Mist is what shafts of light and the shadows of clouds show up in: both are worked out in it as they are in the haze.");
            AddSlider(ref y, "Haze height (m)", 100f, 6000f, 0, () => WeatherState.AirMistHeight, v => WeatherState.AirMistHeight = v, 1200f, null,
                "How high the mist reaches. It is thickest at the low ground and thins steadily upwards: at this height there is about a third of it left, at twice this height about a ninth. Low keeps it lying in the valleys and over the plains; high fills the air well up the mountains. It is measured from the planet's low ground, not from the ground under you, so high country stands above low mist.");
            AddSlider(ref y, "Haze fall off", 0.3f, 5f, 2, () => WeatherState.AirMistSharp, v => WeatherState.AirMistSharp = v, 1f, null,
                "How the haze near the ground thins with height. At 1 it thins steadily: a third left at Haze height, a ninth at twice that. Higher, and it stays nearly even up to about Haze height and then is gone quickly above it: a layer with a top to it, like a bank of fog. Lower, and it thins at once but trails a long way up.");
            AddSlider(ref y, "Haze humidity contrast", 0f, 5f, 2, () => WeatherState.AirMistContrast, v => WeatherState.AirMistContrast = v, 1f, null,
                "How much the weather model's humidity counts for where the haze near the ground is. At 0 it is the same everywhere, whatever the humidity. At 1 it follows the humidity gently. Higher, and it gathers more and more into the most humid places (wet country, under rain) and clears from everywhere else, so there are distinct hazy regions and clear ones. Raise Haze intensity with it, since less of the planet then has any.");
            AddSlider(ref y, "Haze extra patchiness", 0f, 1f, 2, () => WeatherState.AirMistPatchy, v => WeatherState.AirMistPatchy = v, 0f, null,
                "Where the haze lies already follows the weather model's humidity closely: wet ground and dry, air that has given up its water as cloud, damp air carried in on the wind. That is what makes it lie in one valley and not the next and come and go as the weather moves, and Haze humidity contrast says how strongly. This adds something that is not from the model, for when that is not variety enough: noise that gathers the haze into banks some ten or twenty kilometres across, drifting and changing slowly. At 0, the default, there is none of it. It never puts haze where the air is too dry for it.");

            AddSection(ref y, "Light in the air");
            AddSlider(ref y, "Sunset colour", 0f, 4f, 2, () => WeatherState.CloudSunset, v => WeatherState.CloudSunset = v, 1f, null,
                "How much the air takes out of low sunlight. Sunlight near the edge of night has come a long way through the air, which takes the blue out first: yellow, then orange, then deep red, then nothing. 1 is clean air, as on a clear day on Earth. Higher is dustier, damper air: deeper red, and the light gives out a little sooner, so the dark edge moves a little towards the day. How wide the band of colour is belongs to the next setting, not this one.");
            AddSlider(ref y, "Sunset band (world size)", 0.02f, 2f, 2, () => WeatherState.SunsetWorld, v => WeatherState.SunsetWorld = v, 1f, null,
                "How wide the band of colour at the edge of night is. What sets it in life is how big the world is against the depth of its air. On a big world a low sun's light runs nearly level through the air for a very long way, so it reddens deeply and is gone within a few degrees of the edge: a narrow, rich band. On a small world the ground curves away, the light is soon out of the air again, and the colour is weak and spread wide. This is the size of world the light is worked out for, in Earths: 1 gives the Earth's band, in proportion, on this planet. Lower widens and weakens it, down to this planet's true size, which is as low as it goes.");
            AddSlider(ref y, "Shafts of light", 0f, 10f, 1, () => WeatherState.CloudRays, v => WeatherState.CloudRays = v, 1f, null,
                "Beams of sunlight and bars of shadow in the air. With our own air on: up to 1, how much of the sunlight is kept from air the sun does not reach (at 1, all of it, which is as it is in life). Past 1 it is pushed further than life: mist and dust in sunlight send more of it towards you, so the beams are brighter. The air in shadow is left as it is, and there is no more or less mist or haze than before. Beams show in mist and dust, so they need some Haze intensity, and humid air, to show at all. With our own air off, this is how strongly the game's picture is dimmed and brightened.");
        }

        // Everything under SETTINGS: how the plugin runs and what it costs, the switches for finding faults, and what it is doing now.
        private void SettingsPage(ref float y)
        {
            AddSection(ref y, "Simulation");
            AddToggle(ref y, "Weather runs while the game is paused", () => WeatherState.RunWhilePaused, v => WeatherState.RunWhilePaused = v,
                "Off: when the game is paused the weather is held as it is. The planet's weather stops, the cloud stops drifting and changing, the gusts stand still and no lightning strikes; it all goes on from where it was when the game does. So a sky you like is still there when you come back. On: the weather goes on running while the game is paused, as it used to.");

            AddSection(ref y, "Cost");
            AddSlider(ref y, "Draw scale (1/x)", 1f, 4f, 0, () => WeatherState.CloudScale, v => WeatherState.CloudScale = v, 2f, null,
                "The cloud is worked out on a picture this many times smaller than the screen each way, and built up to full size over several frames. At 2 a quarter of the pixels are worked out each frame, at 3 a ninth, at 4 a sixteenth. This is the setting that saves the most. 1 works out every pixel every frame.");
            AddSlider(ref y, "Build-up (frames)", 1f, 128f, 0, () => WeatherState.CloudFrames, v => WeatherState.CloudFrames = v, 12f, null,
                "How many frames the picture of the cloud is built up over. More is smoother and sharper when you are still, but cloud takes longer to settle after you turn or move fast. 1 shows each frame's rough picture as it is.");
            AddSlider(ref y, "Step at your position (m)", 20f, 300f, 0, () => WeatherState.StepNear, v => WeatherState.StepNear = v, 90f, null,
                "Each line of sight is walked through the cloud in steps. This is the length of a step right where you are: shorter shows finer shapes and less grain in cloud close to you, and costs more. Steps get longer evenly from here out to the far distance below.");
            AddSlider(ref y, "Step at the far distance (m)", 50f, 3000f, 0, () => WeatherState.StepFar, v => WeatherState.StepFar = v, 400f, null,
                "The length of a step at the far distance set below. Longer is cheaper and makes cloud out there coarser. Beyond the far distance steps go on getting longer at the same rate.");
            AddSlider(ref y, "Far air steps", 8f, 64f, 0, () => WeatherState.AirStepsFar, v => WeatherState.AirStepsFar = (float)Math.Round(v), 20f, null,
                "How many steps the air and haze beyond the nearest stretch are walked in, on each line of sight. This is separate from the cloud's steps. More, and shafts of light and cloud shadow far off in the haze are found and keep their edges; fewer, and they smear into an even dimming. Each step costs the same, so 40 is about twice the work of 20 for that part of the picture.");
            AddSlider(ref y, "Far distance (km)", 2f, 150f, 0, () => WeatherState.StepFarAt * 0.001f, v => WeatherState.StepFarAt = v * 1000f, 30f, null,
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
            _readouts.Add(new ReadoutBinding(clouds, () => Sky.Status + "\n" + WeatherState.OvercastStatus));
            y += 0.13f;

            AddSection(ref y, "Finding faults");
            AddToggle(ref y, "Sky drawn before glass and flames", () => WeatherState.SkyBeforeGlass, v => WeatherState.SkyBeforeGlass = v,
                "On: the cloud, rain, air and lightning are drawn before the game's see-through things, where its own clouds would be. Glass and the drops on it then go over the sky as they should: a drop shows the cloud and the lightning behind it, and is not washed out against a cloudy sky; thruster flames and smoke are not dimmed by cloud that is behind them. Off: as it was, the sky laid over everything at the end. Turn it off if the sun's disc, or flames and lights far off, show through cloud that should hide them: those are drawn by the game after this point.");
            AddToggle(ref y, "Test: cloud not built up over frames", () => WeatherState.KeepCloudOff, v => WeatherState.KeepCloudOff = v,
                "For finding which layer a smear or a ghost comes from. On: the picture of the cloud and rain against the sky is each frame's own, as it comes, with nothing kept from the frames before. It will be grainy. If a fault goes away with this on, it comes from what is kept of the cloud.");
            AddToggle(ref y, "Test: cloud over solid things not built up", () => WeatherState.KeepSolidOff, v => WeatherState.KeepSolidOff = v,
                "For finding faults. On: the cloud and rain in front of the ground, ships and moons are each frame's own, with nothing kept. Grainy over hills in rain. If a fault goes away with this on, it comes from what is kept in front of solid things.");
            AddToggle(ref y, "Test: air and haze not built up", () => WeatherState.KeepAirOff, v => WeatherState.KeepAirOff = v,
                "For finding faults. On: the air, the haze and the shafts of light in it are each frame's own, as they were before they were smoothed over frames. If a fault goes away with this on, it comes from what is kept of the air.");
            AddToggle(ref y, "Fix: trust kept pictures less when moving fast", () => WeatherState.KeepByMotion, v => WeatherState.KeepByMotion = v,
                "On (as it should be): the faster things shift across the screen by your own moving, the more of each frame's own picture is used and the less of what was kept, so flying fast past cloud it does not smear; a little grainier while you do. Off: as it was. Here to compare.");
            AddToggle(ref y, "Fix: solid things share the sky's cloud picture", () => WeatherState.KeepCutOnly, v => WeatherState.KeepCutOnly = v,
                "On (as it should be): the ground, a ship or a moon only gets its own picture of the cloud and rain where it actually hides some of them. Under a deck of cloud seen from above, or behind all the cloud, it uses the same picture as the sky beside it, so the ground does not show through the cloud. Off: as it was. Here to compare.");
            AddSlider(ref y, "Sky light fault test", 0f, 2f, 0, () => WeatherState.SkyLightTest, v => WeatherState.SkyLightTest = (float)Math.Round(v), 0f, null,
                "Only for finding the cause of the black flashing shapes; it is not saved. 0: as normal. 1: the sky's light is worked out once and then left as it is (the passes that work it out stop running). 2: it goes on being worked out, but is not handed to the game's lighting.");

            AddSection(ref y, "Status");
            MyGuiControlLabel status = Label(string.Empty, new Vector2(Left, y - 0.008f), 0.50f, "White");
            status.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(status);
            _readouts.Add(new ReadoutBinding(status, StatusText));
            y += 0.30f;
        }

        // Everything under PRECIPITATION: the rain seen falling from the cloud at a distance, and the wind near the camera.
        private void PrecipPage(ref float y)
        {
            AddSection(ref y, "Rain volumes");
            AddSlider(ref y, "Amount", 0f, 10f, 2, () => WeatherState.PrecipDensity, v => WeatherState.PrecipDensity = v, 1f, null,
                "One scale on all the rain there is: how thick it is drawn falling, and with it how hard it is felt where you are and how fast it wets the ground where it lands. How hard it rains at any one place is not set here: that comes from the weather. It falls under towers that are at or near their full height (none while a tower is still building), harder under taller ones, and lightly and widely under thick layer cloud where the weather model has rain. It is drawn as part of the air, a grey curtain hanging from the cloud base, so it reaches as far as the cloud does and shafts of sunlight show up in it. 0 draws none.");
            AddSlider(ref y, "Edge sharpness", 0.25f, 20f, 2, () => WeatherState.PrecipSharp, v => WeatherState.PrecipSharp = v, 3f, null,
                "How clearly a shower ends at its sides. Low, and rain thins away gradually into the clear air round it. Higher, and it comes in over a narrower and narrower edge, so a shower is a curtain with sides that can be picked out a long way off. How hard it rains inside the edge is not changed.");
            AddSlider(ref y, "Cores and gaps", 0f, 1f, 2, () => WeatherState.PrecipDetail, v => WeatherState.PrecipDetail = v, 0.8f, null,
                "Rain does not fall evenly out of the cloud that makes it. This is how much of it comes down in cores of heavy rain (some 600 m across, with narrower bands on them) with gaps of next to none between, so that one cloud has several separate curtains under it. The pattern is the rain's own, carried along with the cloud; it is not the wind's gusts. Where you stand, the rain on surfaces follows it: it comes on as a core reaches you and eases off as it passes (with \"Model drives the weather here\" on). At 0 it rains evenly under the cloud.");
            AddSlider(ref y, "Wind slant", 0f, 1f, 2, () => WeatherState.PrecipSlantAuto ? Sky.SlantWorkedOut() : WeatherState.PrecipSlant, v => WeatherState.PrecipSlant = v, 0.15f,
                new AutoSwitch(() => WeatherState.PrecipSlantAuto, v => WeatherState.PrecipSlantAuto = v),
                "How far the rain is left behind its cloud as it falls. A cloud goes along with the wind up where it is, and the wind is slower towards the ground: falling rain is carried by less and less wind, so it drops behind, and a shower's foot is well back from under its cloud, upwind. On Auto this is worked out from how the wind slackens with height (as it does over open country, about twice as strong at the cloud base as at ten metres): the curtain hangs nearly straight under the cloud and sweeps back towards the ground, further in a stronger wind and under a higher cloud; the number shown is the share of the wind the foot is left behind by. Off Auto it is that share as you set it, and the curtain is a straight slant. Which way is always the weather's own wind. At 0 by hand it falls straight down.");
            AddSlider(ref y, "Gust sheets", 0f, 3f, 2, () => WeatherState.PrecipRipple, v => WeatherState.PrecipRipple = v, 1f, null,
                "How much the gusts show in falling rain: denser sheets with lighter air between, which sweep along with the wind and hang slanting as the rain does. They are the same gusts as move the grass, and are stronger where the wind is gustier (see Gustiness below). Seen in rain within a few kilometres; further off the sheets are too fine to draw. 0 leaves the rain even.");

            AddSection(ref y, "Raindrop field");
            AddSlider(ref y, "Falling drops", 0f, 12f, 2, () => WeatherState.RainStreaks, v => WeatherState.RainStreaks = v, 2f, null,
                "How dense the rain seen falling close to you is: a scale on what the weather gives. Each drop goes by how hard it is raining where that drop is (the same rain as is drawn falling from the cloud, with its curtains, its slant in the wind and its gaps): none where it is dry or only thinly raining, and this many drops to a place where it is heaviest. So 2 is the rain as it was, 4 twice as dense, 12 six times. More drops cost more to draw, but only where they are: a view with no rain in it costs next to nothing whatever this is set to. The drops are fixed in the world, lean and drift with the wind and its gusts, are hidden by anything solid nearer than they are, and are left out where a grid's blocks or a sealed room stand in the rain's way.");
            AddSlider(ref y, "Drop size with distance", 0.1f, 6f, 2, () => WeatherState.RainStreakGrow, v => WeatherState.RainStreakGrow = v, 1f, null,
                "How wide drops are drawn as they get further off. A real drop is a couple of millimetres across, which a few metres away is already less than a pixel: so a drop is never drawn thinner than about a pixel for its distance, and this scales that least width. Higher, and far rain is made of thicker streaks, plainer to see; lower, and it is finer and fainter. Drops close to are their true size either way (see Drop width).");
            AddSlider(ref y, "Drop distance (m)", 35f, 600f, 0, () => WeatherState.RainStreakFar, v => WeatherState.RainStreakFar = v, 100f, null,
                "How far off falling drops are drawn. Out to 100 m they are as closely spaced as they get. Further than that they are drawn in larger and larger squares of ground, so the further you set it the fewer drops there are to the metre out there; beyond it, only the grey curtain of the distant rain is left. Further costs a little more.");
            AddSlider(ref y, "Drop length (x)", 0.1f, 6f, 2, () => WeatherState.RainStreakLength, v => WeatherState.RainStreakLength = v, 1f, null,
                "A scale on how long each falling drop's streak is. At 1 it is as long as the drop travels in the time of one look (about a thirtieth of a second), so it is already longer when the rain is passing you faster.");
            AddSlider(ref y, "Drop speed (x)", 0.05f, 4f, 2, () => WeatherState.RainStreakSpeed, v => WeatherState.RainStreakSpeed = v, 1f, null,
                "A scale on how fast the drops are seen to go by. At 1 they go at the speed the rain is really passing you: its own fall and the wind, less your own speed. It changes only what is seen, not the slant or anything else.");
            AddSlider(ref y, "Drop thickness (x)", 0.2f, 8f, 2, () => WeatherState.RainStreakWidth, v => WeatherState.RainStreakWidth = v, 1f, null,
                "A scale on how thick each streak is. At 1 a drop is two and a half millimetres across, and further off it is drawn no thinner than can be seen.");
            AddSlider(ref y, "Drop opacity (x)", 0f, 4f, 2, () => WeatherState.RainStreakShow, v => WeatherState.RainStreakShow = v, 1f, null,
                "A scale on how strongly the streaks show at all: lower, and they are fainter and more see-through; higher, and more solid. (Drop brightness below is how much light a drop gathers; this is how much of a drop there is to see.)");
            AddSlider(ref y, "Drop distortion", 0f, 8f, 2, () => WeatherState.RainStreakBend, v => WeatherState.RainStreakBend = v, 1f, null,
                "How far a falling drop bends the view behind it. A drop is a lens: what is seen through it is not what is straight behind it but a little of the scene from above and to the sides, pulled in. Higher bends further, so each streak shows a smeared, shifted bit of the lights and the sky behind it. At 0 a drop only brightens what is straight behind it.");
            AddSlider(ref y, "Lamp light on drops", 0f, 4f, 2, () => WeatherState.RainStreakLamp, v => WeatherState.RainStreakLamp = v, 1f, null,
                "How strongly lamps light the rain falling through their reach: the suit light, and working lights and spotlights on grids near by. This is what shows the drops at night. It is a scale on what the lamps' own strength, reach and beam give; at 0 lamps do not light the rain at all. It is apart from Drop brightness, which is only how drops show against what is behind them and in daylight.");
            AddSlider(ref y, "Drop brightness", 0f, 4f, 2, () => WeatherState.RainStreakLight, v => WeatherState.RainStreakLight = v, 1f, null,
                "How strongly a falling drop shows. A drop is clear water and has no colour of its own: it makes brighter whatever is seen through it, so a lamp or a bright sky behind it lights it up and against the dark it hardly shows, and it scatters a little of the daylight from all round.");
            AddSlider(ref y, "Rain sound", 0f, 2f, 2, () => WeatherState.RainVolume, v => WeatherState.RainVolume = v, 0.7f, null,
                "A scale on how loud the rain is. How loud it is comes from how hard it is raining where you are (the same figure as drives the drops and the wetting): the game's own light rain sound from the first of it, its heavy rain sound added as it gets harder, both following each shower as it comes over and passes. Quieter in a sealed room, silent with no air. This multiplies that. 0 turns it off.");
            AddSection(ref y, "Lightning");
            AddSlider(ref y, "Lightning", 0f, 100f, 1, () => WeatherState.Lightning, v => WeatherState.Lightning = v, 1f, null,
                "How often lightning comes: a scale on what the weather gives. Flashes come where the weather model has air rising hard through a cloud that stands close to the top of the weather (the towers that grow anvils) and is raining, and the more often the stronger both are: a fierce storm every few seconds, a weak one now and then, a shallow shower never. It goes with Time speed (Weather page): at the usual 120 times it is as described, and at ten times that there are ten times as many, so a storm run through quickly has as much lightning in it as it would have had. At 0 there is none.");
            AddSlider(ref y, "Lightning from convection", 0.25f, 8f, 2, () => WeatherState.LightningReach, v => WeatherState.LightningReach = v, 1f, null,
                "How readily convection makes lightning: which clouds count, and for how much. At 1 a tower must stand seven tenths of the way to the top of the weather and the air under it be rising fairly hard, and it must be raining; such places are few. Higher, and those bars come down in proportion: at 2 a tower four tenths of the way up will do and gentler rising counts, so more of every storm, and lesser storms, make lightning, and the places that already did make more. Past about 3 any raining tower can. Lower, and only the tallest, hardest-rising cores are left. This is where lightning comes from; the Lightning setting above is how often it comes from there.");
            AddSlider(ref y, "Bolts to ground", 0f, 1f, 2, () => WeatherState.LightningBolts, v => WeatherState.LightningBolts = v, 0.35f, null,
                "The share of flashes that come down to the ground as a bolt you can see. The rest stay inside the cloud and only light it up from within. About a third is usual; at 1 every flash is a bolt, at 0 none is.");
            AddSlider(ref y, "Flash length", 0.2f, 5f, 2, () => WeatherState.LightningLength, v => WeatherState.LightningLength = v, 1f, null,
                "How long a flash goes on, as a scale on the usual. A flash is several strokes down the same channel, each a sudden light that dies away: at 1 most have two or three strokes over a few tenths of a second, a few a single one, a few five or six, and some are quicker and some more drawn out, each scattered about its usual value. Higher, and the strokes are further apart, slower to die and more of them, so flashes flicker on for a second or more; lower, and they are single sharp blinks.");
            AddSlider(ref y, "Bolts across the sky", 0f, 1f, 2, () => WeatherState.LightningAcross, v => WeatherState.LightningAcross = v, 0.3f, null,
                "Of the flashes that do not come to ground, the share that are seen as a channel all the same: running out sideways just under the cloud base for a kilometre or several, forking as it goes, and ending in the air or the cloud further along. The rest stay hidden inside the cloud and only light it. At 0 none is seen; at 1 every flash that is not a ground bolt is.");
            AddSlider(ref y, "Lightning brightness", 0f, 8f, 2, () => WeatherState.LightningLight, v => WeatherState.LightningLight = v, 1f, null,
                "How bright a flash is: the glow in the cloud and the rain, the bolt, and the light it throws on the ground, ships and you (that last needs Sky light on the world above 0, on the Clouds page).");
            AddSlider(ref y, "Lightning on the ground", 0f, 20f, 2, () => WeatherState.LightningGround, v => WeatherState.LightningGround = v, 1f, null,
                "How much light a flash throws on the ground, grids and characters, apart from everything else it does: a scale on what its brightness and distance give. The glow in the cloud, the rain and the haze, and the bolt, are not changed by this (Lightning brightness scales all of them together, this included). At 0 a flash lights the sky and not the world. Needs Sky light on the world above 0 (Clouds page).");
            AddSlider(ref y, "Lightning colour", 0f, 2f, 2, () => WeatherState.LightningColour, v => WeatherState.LightningColour = v, 1f, null,
                "How much colour lightning has. At 0 every flash is plain white. At 1 each has the colour lightning really shows: most a blue-white, a good many plainly violet (blue and violet get through air and rain best, and glowing nitrogen adds its own), now and then a pale yellow one seen through a lot of hazy air. Past 1 the colours are pushed further from white. It colours the glow in the cloud and the rain, the light on the ground, and (less) the bolt itself, which is white-hot.");
            AddToggle(ref y, "Thunder made from each flash", () => WeatherState.ThunderMade, v => WeatherState.ThunderMade = v,
                "On: each flash's thunder is made from its own shape. Every few metres of its channel, the bolt, its branches and the kilometres of it inside the cloud, sends one pulse, and each pulse is heard when its sound has had time to arrive, in each ear by itself: the crack from the nearest of it, then the long roll from the rest, duller the further it has come. No two are alike, and it is all round you. Off: the game's one recording, played lower for distance.");
            AddToggle(ref y, "Thunder for headphones", () => WeatherState.ThunderHeadphones, v => WeatherState.ThunderHeadphones = v,
                "On: the two ears are a head apart, as yours are: right for headphones, where each ear hears only its own side. Off: for loudspeakers, where each ear hears both: the two sides are made to differ more, so that it is still wide in the room.");
            AddSlider(ref y, "Thunder crack", 0f, 3f, 2, () => WeatherState.ThunderCrack, v => WeatherState.ThunderCrack = v, 1f, null,
                "How sharp near thunder is at its start. Close to the channel each pulse is still the shock it began as, a millisecond or two long, which is the tearing crack of a strike near by; it lengthens and softens as it travels and from half a kilometre off is a low thump like the rest. 0: no sharper near than far (dull). 1: usual. Higher: harder and brighter. Far thunder is not changed by this.");
            AddSlider(ref y, "Thunder peals", 0f, 3f, 2, () => WeatherState.ThunderPeals, v => WeatherState.ThunderPeals = v, 1f, null,
                "How much thunder comes in claps that swell up again after the first, and not as one bang dying away. A channel is not equally hot all along: some stretches of a few hundred metres carry far more than others, and each is heard in its own time, by how far off it is; and a stretch lying square to you arrives all at once. 0: every stretch alike and facing counts for nothing: a bang and a steady fade, as far as the shape of the channel allows. 1: usual. Higher: a few stretches carry nearly everything, clap after clap with quiet between.");
            AddSlider(ref y, "Thunder width", 0f, 2f, 2, () => WeatherState.ThunderWidth, v => WeatherState.ThunderWidth = v, 1f, null,
                "How differently the two ears hear it. 1: as a head has it, each pulse a fraction of a millisecond sooner and a little louder in the nearer ear. 0: the same in both ears apart from the scattered tail. Lower it if the start of a clap seems to sweep from side to side.");
            AddSlider(ref y, "Thunder volume", 0f, 2f, 2, () => WeatherState.ThunderVolume, v => WeatherState.ThunderVolume = v, 1f, null,
                "How loud thunder is. It follows its flash by the distance at the speed of sound, three seconds to the kilometre (in your own time, whatever Time speed is). It halves for each doubling of the distance and the air soaks up a little more with every kilometre: plain at five, faint at fifteen, gone by twenty-five or so. And it is duller the further it has come, a crack close by and a low rumble far off (played lower and slower with distance, which is the nearest the game allows to taking the high part out). The game's own thunder sounds. At 0 lightning is silent.");

            AddSection(ref y, "Local wind");
            AddSlider(ref y, "Gustiness", 0f, 2f, 2, () => WeatherState.Gustiness, v => WeatherState.Gustiness = v, 1f, null,
                "A scale on how gusty the wind near you is. How gusty it is comes from the weather: slight on a calm settled day, more where warm ground is sending air up, more where air is being drawn towards a rising place or blown out from under rain, most under rain itself. This multiplies that (1 = as the weather has it; the STATUS page shows both). The gusts are patches of faster and slower air some tens of metres across, carried by the wind; the grass, the water running on surfaces, the sheets in falling rain, the wind's sound and the shake of the visor all go by them. 0 is a steady wind.");
            AddSlider(ref y, "Wind sound", 0f, 2f, 2, () => WeatherState.WindVolume, v => WeatherState.WindVolume = v, 0.6f, null,
                "A scale on how loud the wind is. How loud it is comes from how hard it is blowing where you are, gusts included: nothing in still air, plain in a breeze, full in a gale, following each gust as it comes and goes; quieter in thin air and silent with none. Which wind is heard goes by where you are. Near the ground in mild country: wind in grass and leaves on low ground, a more open wind on high ground. Where it is freezing: a light cold wind, giving way to a hard one as it blows up. From 50 m over the ground, and wholly by 100 m: the rush of open air, with nothing for it to blow through. The game's own wind loop for the place, which never changes with the wind, is turned down while this plays; its birds and night sounds are left alone. The STATUS text on the Settings page shows which are sounding.");
            AddSlider(ref y, "High-ground wind from (m)", 0f, 12000f, 0, () => WeatherState.WindHighGround, v => WeatherState.WindHighGround = v, 3000f, null,
                "How high the ground has to be, in metres over the planet's low ground, for the wind over it to be the open high-country one and not the one with grass and leaves in it. It comes in over the 1500 m above this. The STATUS text on the Settings page says how high the ground under you is.");
            AddSlider(ref y, "Grass bend", 0f, 3f, 2, () => WeatherState.GrassBend, v => WeatherState.GrassBend = v, 1f, null,
                "A scale on how far the wind lays the grass over. How far it lays it comes from the wind where you are: its direction and strength from the weather model, with the gusts on it, so the grass stands in still air, leans in a breeze, and is flattened in bands that roll downwind in a gale. This multiplies that. Needs the Shaders button (or a restart) once after this was added.");
        }

        private void AddTab(Vector2 position, float width, string caption, int group, string tooltip)
        {
            WsButton button = SmallButton(position, tooltip, width);
            button.Size = new Vector2(width, 0.030f);
            button.CaptionScale = 0.56f;
            Add(button);
            _toggles.Add(new ToggleBinding(caption, button, () => { _group = group; _rebuild = true; }, () => caption, () => _group == group));
        }

        private void AddMaterial(Vector2 position, string caption, int type)
        {
            WsButton button = SmallButton(position, "Show and use the " + caption.ToLowerInvariant() + " surface effect. Intensity is shared by all three.", 0.08f);
            Add(button);
            _toggles.Add(new ToggleBinding("Material " + caption, button, () => { WeatherState.Type = type; _rebuild = true; }, () => caption, () => WeatherState.Type == type));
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
            if (_rebuild || (_group == GroupSurface && WeatherState.Type != _builtType))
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
            string material = WeatherState.Type == WeatherState.TypeRain ? "rain" : WeatherState.Type == WeatherState.TypeDust ? "dust" : "snow";
            bool driving = WeatherState.SkyDrive && WeatherState.SkyModel && WeatherMap.HereValid;
            var sb = new StringBuilder();
            sb.Append("Precipitation: material ").Append(material).Append(WeatherState.TypeAuto ? " (by temperature; ground here " : " (picked by hand; ground here ")
                .Append(WeatherMap.HereWarmth.ToString("0.0", c)).Append(" degrees). ");
            sb.Append(driving ? "The weather drives it here. " : "The weather is NOT driving it here (model off, or \"Model drives the weather here\" off, or no planet). ");
            sb.Append("Rain falling here ").Append(WeatherState.RainHere.ToString("0.00", c))
                .Append(" (the model's cell has ").Append(WeatherMap.HereRain.ToString("0.00", c)).Append(")");
            sb.AppendLine().Append("  -> intensity ").Append(WeatherState.Intensity.ToString("0.00", c)).Append(WeatherState.IntensityAuto ? " (auto)" : " (by hand)")
                .Append(", in air ").Append(WeatherState.StormHere.ToString("0.00", c))
                .Append(" -> drops: level ").Append(ShelterFeed.DropLevel.ToString("0.00", c))
                .Append(", amount ").Append(WeatherState.RainDropAmountNow.ToString("0.0", c)).Append(WeatherState.RainDropAmountAuto ? " (auto)" : " (by hand)")
                .Append("; frost built ").Append(ShelterFeed.FrostBuiltRaw.ToString("0.00", c))
                .Append("; ground map deepest ").Append(Land.Most.ToString("0.00", c)).Append('.');
            return sb.ToString();
        }

        private static string StatusText()
        {
            var sb = new StringBuilder();
            if (ShaderInstaller.Checking)
                sb.AppendLine(ShaderInstaller.Phase ?? "Working on shaders in the background...");
            else if (!ShaderInstaller.Active)
                sb.AppendLine("Shader override NOT active; see the game log.");
            if (!FrameFeed.Ready)
                sb.AppendLine("Frame feed NOT active; see the game log.");
            if (!ShelterFeed.Ready)
                sb.AppendLine("Render pass hooks NOT active; only the simple fallback look is drawn.");

            sb.Append("Wind heading ").Append(WeatherState.WindAngleNow.ToString("0", CultureInfo.InvariantCulture))
                .Append(" at ").Append(WeatherState.WindSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s, falling at ")
                .Append(WeatherState.FallSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s (gravity ")
                .Append(WeatherState.Gravity.ToString("0.00", CultureInfo.InvariantCulture)).Append(" g, air ")
                .Append(WeatherState.AirDensity.ToString("0.00", CultureInfo.InvariantCulture)).AppendLine(").");
            sb.AppendLine(PrecipStatus());
            sb.Append("Wind here: steady ").Append(WeatherState.WindSpeedSteady.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s, now ")
                .Append(WeatherState.WindSpeedNow.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s with its gusts; gustiness from the weather ")
                .Append((Gusts.Natural * 100f).ToString("0", CultureInfo.InvariantCulture)).Append("% (rising ").Append(WeatherMap.HereRising.ToString("0.00", CultureInfo.InvariantCulture))
                .Append(", drawn in or blown out ").Append(WeatherMap.HereDrawn.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m/s), times your setting = ")
                .Append((Gusts.Strength * 100f).ToString("0", CultureInfo.InvariantCulture)).AppendLine("%.");
            sb.AppendLine(WindSound.Status);
            sb.AppendLine(RainSound.Status);
            sb.AppendLine(Sky.FallsStatus);
            sb.AppendLine(Lightning.Status);
            sb.AppendLine(ShelterFeed.RoomStatus);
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
        }

        private void AddSection(ref float y, string title)
        {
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

        private void AddToggle(ref float y, string label, Func<bool> get, Action<bool> set, string tooltip)
        {
            MyGuiControlLabel labelControl = Label(label, new Vector2(Left, y), 0.56f, "White");
            SetHint(labelControl, tooltip);
            Add(labelControl);

            WsButton button = SmallButton(new Vector2(ButtonX, y), tooltip);
            Add(button);
            _toggles.Add(new ToggleBinding(label, button, () => set(!get()), () => get() ? "ON" : "OFF", get));
            y += ToggleRow;
        }

        // A drop-down list (same control as the filter lists in RspSettingsMenu). Read back in Update.
        private void AddDropdown(ref float y, string label, string[] options, Func<int> get, Action<int> set, string tooltip)
        {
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

        private sealed class ReadoutBinding
        {
            private readonly MyGuiControlLabel _label;
            private readonly Func<string> _getText;
            private string _lastText;

            public ReadoutBinding(MyGuiControlLabel label, Func<string> getText)
            {
                _label = label;
                _getText = getText;
            }

            public void Refresh()
            {
                string text = _getText() ?? string.Empty;
                if (string.Equals(text, _lastText, StringComparison.Ordinal))
                    return;

                _lastText = text;
                _label.Text = text;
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
                MyGuiManager.DrawRectangle(topLeft, size, Fade(Plain ? PlainFill : Lit ? OnFill : OffFill, transitionAlpha));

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
