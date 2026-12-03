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
        private const float SectionGap = 0.012f;  // space above a section bar
        private const float SliderRow = 0.025f;
        private const float ToggleRow = 0.028f;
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

        private readonly List<SliderBinding> _sliders = new List<SliderBinding>();
        private readonly List<ToggleBinding> _toggles = new List<ToggleBinding>();
        private readonly List<ReadoutBinding> _readouts = new List<ReadoutBinding>();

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

        private WsMenu()
            : base(new Vector2(0.72f, 0.5f), Background, new Vector2(Width, Height), true)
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

            Controls.Clear();
            _sliders.Clear();
            _toggles.Clear();
            _readouts.Clear();

            float y = -Height * 0.5f + 0.040f;
            Add(Label("Weather Surfaces", new Vector2(Left, y), 0.90f, "Blue"));
            y += 0.028f;
            Add(Label("build " + (Plugin.BuildStamp ?? "?") + "  (load #" + Plugin.LoadGeneration + ")   Ctrl+W closes", new Vector2(Left, y), 0.50f, "White"));
            y += 0.006f;

            AddSection(ref y, "Storm");
            AddSlider(ref y, "Intensity", 0f, 1f, 2, () => WeatherState.Intensity, v => WeatherState.Intensity = v, 0f, null,
                "How hard it is coming down. Material builds up while this is above 0 and fades when it is 0.");
            AddChoice(ref y, "Material", () => WeatherState.Type == WeatherState.TypeDust ? "DUST" : WeatherState.Type == WeatherState.TypeRain ? "RAIN" : "SNOW",
                () => WeatherState.Type = WeatherState.Type == WeatherState.TypeSnow ? WeatherState.TypeDust
                    : WeatherState.Type == WeatherState.TypeDust ? WeatherState.TypeRain : WeatherState.TypeSnow,
                "Click to step through snow, dust and rain.");
            AddSlider(ref y, "Build time (s)", 2f, 300f, 0, () => WeatherState.BuildSeconds, v => WeatherState.BuildSeconds = v, 30f, null,
                "Seconds for a surface facing straight into a full-strength fall to become fully covered.");
            AddSlider(ref y, "Fade time (s)", 2f, 900f, 0, () => WeatherState.FadeSeconds, v => WeatherState.FadeSeconds = v, 120f, null,
                "Seconds for a fully covered surface to clear once nothing new arrives on it.");

            float windBar = y + SectionGap;
            AddSection(ref y, "Wind");
            MyGuiControlButton fromView = SmallButton(new Vector2(ButtonX - 0.012f, windBar), "Set the direction so the wind blows the way you are looking.", 0.10f);
            fromView.Text = "FROM VIEW";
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

            AddSlider(ref y, "Peak wind (m/s)", 10f, 100f, 0, () => WeatherState.RainPeakWind, v => WeatherState.RainPeakWind = v, 50f, null,
                "The air speed across a surface at which rain on it reaches its peak movement, with the surface fully streaked. From still air up to this speed drops go smoothly from sitting, to running, to streaks. Lower it and all of that happens at lower speeds.");

            AddSection(ref y, "Rain");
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
            AddSlider(ref y, "Drop amount", 0f, 4f, 2,
                () => WeatherState.RainDropAmountAuto ? WeatherState.RainDropAmountNow : WeatherState.RainDropAmount,
                v => WeatherState.RainDropAmount = v, 1f,
                new AutoSwitch(() => WeatherState.RainDropAmountAuto, v => WeatherState.RainDropAmountAuto = v),
                "How many drops a fully wet surface carries, sitting and running alike. 1 is normal, 0 leaves only the wet sheen, and above 1.25 further layers of drops are stacked on top. With AUTO on it follows the storm intensity (a drizzle leaves a few drops, half intensity about the normal amount, a full downpour the most) and the slider is locked.");
            AddSlider(ref y, "Distortion", 0f, 3f, 2, () => WeatherState.RainBend, v => WeatherState.RainBend = v, 1f, null,
                "Master control: how far water on glass bends the view, applied equally to drops, trails, frost and warble. It does not change how much of each there is; the sliders below do that. 1 is normal; 0 turns all bending off.");
            AddSlider(ref y, "Glass mist", 0f, 1f, 2, () => WeatherState.RainMist, v => WeatherState.RainMist = v, 0.3f, null,
                "How fogged a wet pane is between the drops. Mist dims and blurs the view; drops, their trails and the paths they have just swept are clear windows through it. 0 turns it off.");
            AddSlider(ref y, "Glass frost", 0f, 1f, 2, () => WeatherState.RainFrost, v => WeatherState.RainFrost = v, 0.7f, null,
                "Fine, rough grain over a pane in the rain, like frosted glass. This is its strength in the heaviest rain in still air; it thins as the rain eases and as the wind rises, and drifts slowly the way the drops go. Drops and the paths they have just swept are clear of it. 0 turns it off.");

            AddSection(ref y, "Surfaces");
            AddToggle(ref y, "Detailed surfaces", () => WeatherState.RainDetailedSurfaces, v => WeatherState.RainDetailedSurfaces = v,
                "Read which way nearby surfaces really face from the block models, so drops on slanted glass run down the slope and are pushed up it by a head wind. Off: surfaces are taken to face along the grid's axes, except the one pane you are looking at. The status text shows what it costs.");
            AddToggle(ref y, "Drops on glass only", () => WeatherState.RainGlassOnly, v => WeatherState.RainGlassOnly = v,
                "Draw rain drops on glass only. Metal and other surfaces keep the wet look but skip the drops, which costs less. The drops are still simulated everywhere near you; this only saves the drawing.");
            AddToggle(ref y, "Keep sealed rooms clear", () => WeatherState.ShelterEnabled, v => WeatherState.ShelterEnabled = v,
                "Surfaces inside rooms the outside air cannot reach collect nothing.");
            AddToggle(ref y, "Terrain collects too", () => WeatherState.TerrainEnabled, v => WeatherState.TerrainEnabled = v,
                "Draw the layer on planet and asteroid terrain as well as on grids.");

            y += 0.004f;
            MyGuiControlLabel status = Label(string.Empty, new Vector2(Left, y), 0.46f, "White");
            status.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(status);
            _readouts.Add(new ReadoutBinding(status, StatusText));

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

        public override bool Update(bool hasFocus)
        {
            bool result = base.Update(hasFocus);

            for (int i = 0; i < _sliders.Count; i++)
                _sliders[i].Poll();
            for (int i = 0; i < _toggles.Count; i++)
                _toggles[i].Poll();
            for (int i = 0; i < _readouts.Count; i++)
                _readouts[i].Refresh();

            return result;
        }

        protected override void OnClosed()
        {
            if (ReferenceEquals(_open, this))
                _open = null;
            base.OnClosed();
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

        private void AddSection(ref float y, string title)
        {
            y += SectionGap;
            var panel = new MyGuiControlParent(
                position: new Vector2(0f, y),
                size: new Vector2(Width - 0.03f, 0.028f),
                backgroundColor: Accent,
                toolTip: null);
            panel.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER;
            Add(panel);

            var stripe = new MyGuiControlParent(
                position: new Vector2(-(Width - 0.03f) * 0.5f, y),
                size: new Vector2(0.006f, 0.028f),
                backgroundColor: new Vector4(Accent.X, Accent.Y, Accent.Z, 1f),
                toolTip: null);
            stripe.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER;
            Add(stripe);

            Add(Label(title.ToUpperInvariant(), new Vector2(Left, y), 0.66f, "White"));
            y += 0.033f;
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
            slider.Size = new Vector2(SliderWidth, 0.022f);
            SetHint(slider, tooltip);
            Add(slider);

            Func<bool> locked = null;
            if (auto != null)
            {
                MyGuiControlButton button = SmallButton(new Vector2(ButtonX, y), "AUTO: work this value out automatically and lock the slider. Click again to set it by hand.");
                Add(button);
                _toggles.Add(new ToggleBinding(label + " auto", button, () => auto.Set(!auto.Get()), () => "AUTO", auto.Get));
                locked = auto.Get;
            }

            _sliders.Add(new SliderBinding(slider, valueLabel, decimals, get, set, defaultValue, locked));
            y += SliderRow;
        }

        private void AddToggle(ref float y, string label, Func<bool> get, Action<bool> set, string tooltip)
        {
            MyGuiControlLabel labelControl = Label(label, new Vector2(Left, y), 0.56f, "White");
            SetHint(labelControl, tooltip);
            Add(labelControl);

            MyGuiControlButton button = SmallButton(new Vector2(ButtonX, y), tooltip);
            Add(button);
            _toggles.Add(new ToggleBinding(label, button, () => set(!get()), () => get() ? "ON" : "OFF", get));
            y += ToggleRow;
        }

        // A button that shows the current choice and steps to the next one when clicked.
        private void AddChoice(ref float y, string label, Func<string> getText, Action next, string tooltip)
        {
            MyGuiControlLabel labelControl = Label(label, new Vector2(Left, y), 0.56f, "White");
            SetHint(labelControl, tooltip);
            Add(labelControl);

            MyGuiControlButton button = SmallButton(new Vector2(ButtonX, y), tooltip);
            Add(button);
            _toggles.Add(new ToggleBinding(label, button, next, getText, () => true));
            y += ToggleRow;
        }

        // ---- control helpers (same construction as RspSettingsMenu) ------------------------------------------------

        private void Add(MyGuiControlBase control)
        {
            Controls.Add(control, Controls.Count);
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

        private static MyGuiControlButton Button(string text, Vector2 position, Vector2 size, string tooltip, Action<MyGuiControlButton> click)
        {
            var button = new MyGuiControlButton(
                position: position,
                visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                size: size,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
                toolTip: tooltip,
                text: new StringBuilder(text),
                textScale: 0.60f);
            SetHint(button, tooltip);
            button.ButtonClicked += b =>
            {
                Diag.Mark("menu: " + text);
                click(b);
            };
            return button;
        }

        private static MyGuiControlButton SmallButton(Vector2 position, string tooltip, float width = 0.075f)
        {
            var button = new MyGuiControlButton(
                position: position,
                visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                size: new Vector2(width, 0.028f),
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
                toolTip: tooltip,
                text: new StringBuilder("OFF"),
                textScale: 0.52f);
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
                    if (_slider.IsMouseOver && MyInput.Static != null && MyInput.Static.IsNewRightMousePressed())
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
                _valueLabel.Text = _get().ToString("F" + _decimals, CultureInfo.InvariantCulture);
            }
        }

        // Covers the ON/OFF toggles, the AUTO switches and the "choice" buttons: a click runs an
        // action, and the text and colour follow the current state.
        private sealed class ToggleBinding
        {
            private readonly MyGuiControlButton _button;
            private readonly Func<string> _getText;
            private readonly Func<bool> _isLit;
            private string _lastText;
            private bool _lastLit;

            public ToggleBinding(string name, MyGuiControlButton button, Action click, Func<string> getText, Func<bool> isLit)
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
                _button.Text = _lastText;
                _button.ColorMask = _lastLit ? ToggleOn : ToggleOff;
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
            private bool _dragging;

            /// <summary>Greyed out and not draggable; the value is still shown.</summary>
            public bool Locked;

            public WsSlider(Vector2 position, float minValue, float maxValue, float width, float defaultValue, string toolTip, MyGuiDrawAlignEnum originAlign)
                : base(position: position, minValue: minValue, maxValue: maxValue, width: width, defaultValue: defaultValue, toolTip: toolTip, originAlign: originAlign, showLabel: false)
            {
            }

            public override MyGuiControlBase HandleInput()
            {
                if (Locked)
                {
                    _dragging = false;
                    return null;
                }

                MyGuiControlBase captured = base.HandleInput(); // keep base focus / hover / tooltip / keyboard
                if (MyInput.Static == null)
                    return captured;

                if (IsMouseOver && MyInput.Static.IsNewLeftMousePressed())
                    _dragging = true;
                if (!MyInput.Static.IsLeftMousePressed())
                    _dragging = false;

                if (_dragging)
                {
                    Vector2 topLeft = GetPositionAbsoluteTopLeft();
                    float w = Size.X;
                    if (w > 1e-4f)
                    {
                        float t = (MyGuiManager.MouseCursorPosition.X - topLeft.X) / w;
                        if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                        float v = MinValue + t * (MaxValue - MinValue);
                        if (Math.Abs(v - Value) > 1e-6f)
                            Value = v;
                        captured = this;
                    }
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
    }
}
