using System;
using System.Globalization;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>Chat commands. Everything here is also in the Alt+W menu; these are for quick changes and for the things the menu leaves out.</summary>
    internal static class Commands
    {
        private const string Prefix = "/ws";
        private const string Sender = "WeatherSurfaces";

        private static IMyUtilities _registeredOn;

        public static void TryRegister()
        {
            IMyUtilities utilities = MyAPIGateway.Utilities;
            if (utilities == null || ReferenceEquals(utilities, _registeredOn))
                return;

            Unregister();
            utilities.MessageEntered += OnMessageEntered;
            _registeredOn = utilities;
        }

        public static void Unregister()
        {
            if (_registeredOn == null)
                return;

            try
            {
                _registeredOn.MessageEntered -= OnMessageEntered;
            }
            catch
            {
                // The session that owned the event may already be gone.
            }

            _registeredOn = null;
        }

        private static void OnMessageEntered(string messageText, ref bool sendToOthers)
        {
            if (messageText == null)
                return;

            string text = messageText.Trim();
            if (!text.Equals(Prefix, StringComparison.OrdinalIgnoreCase) && !text.StartsWith(Prefix + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;

            try
            {
                Handle(text.Substring(Prefix.Length).Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            }
            catch (Exception ex)
            {
                Say("Command failed: " + ex.Message);
                Plugin.Log("Command failed: " + ex);
            }
        }

        private static void Handle(string[] args)
        {
            string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
            string option = args.Length > 1 ? args[1].ToLowerInvariant() : null;
            bool hasNumber = TryParse(option, out float number);

            // "/ws 0.5" is shorthand for "/ws intensity 0.5".
            if (args.Length == 1 && TryParse(args[0], out float bare))
            {
                SetIntensity(bare);
                return;
            }

            switch (verb)
            {
                case "status":
                    Say(Status());
                    break;

                case "intensity":
                case "amount":
                    if (hasNumber) SetIntensity(number);
                    else Say("Usage: /ws intensity <0 to 1>");
                    break;

                case "off":
                    WeatherState.Intensity = 0f;
                    Say("Storm off. Left to itself a soaked surface is dry here in " + Number(WeatherState.FadeOf(Materials.Rain), "0") + " s, and a full cover of snow is gone in " + Number(WeatherState.FadeOf(Materials.Snow), "0") + " s; /ws clear takes everything off now.");
                    break;

                case "fill":
                    Scene.SetAll(1f);
                    Say("Everything tracked set to fully covered in " + Materials.Now.Key + ".");
                    break;

                case "clear":
                    Scene.SetAll(0f);
                    Say("Build-up cleared.");
                    break;

                case "snow":
                    if (option == "test")
                    {
                        Say(SnowDeep.Test());
                        break;
                    }

                    if (option == "3d")
                    {
                        if (args.Length > 3 && args[2].ToLowerInvariant() == "lay" && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float centimetres))
                        {
                            WeatherState.Snow3D = true;
                            GroundRecord.LayDeep(centimetres / 100f);
                            Say(Number(centimetres, "0") + " cm of snow are laid on the ground round you.");
                            break;
                        }

                        WeatherState.Snow3D = args.Length > 2 ? args[2].ToLowerInvariant() == "on" : !WeatherState.Snow3D;
                        Say(SnowDeep.Status);
                        break;
                    }

                    SetType(verb);
                    break;

                case "dust":
                case "rain":
                    SetType(verb);
                    break;

                case "type":
                    if (Materials.Known(option)) SetType(option);
                    else Say("Usage: /ws type snow|dust|rain");
                    break;

                case "wind":
                    if (option == "auto")
                    {
                        WeatherState.WindDirectionAuto = true;
                        Say("Wind direction: auto.");
                    }
                    else if (hasNumber)
                    {
                        WeatherState.WindAngle = ((number % 360f) + 360f) % 360f;
                        WeatherState.WindDirectionAuto = false;
                        Say("Wind heading " + Number(WeatherState.WindAngle, "0") + " degrees.");
                    }
                    else if (option == "off" || option == "calm")
                    {
                        WeatherState.WindSpeed = 0f;
                        WeatherState.WindSpeedAuto = false;
                        Say("Wind speed 0: material falls straight down.");
                    }
                    else if (WeatherState.SetWindFromCamera())
                    {
                        Say("Wind now blows the way you are looking (heading " + Number(WeatherState.WindAngle, "0") + ").");
                    }
                    else
                    {
                        Say("No camera yet; load a world first.");
                    }
                    break;

                case "speed":
                    if (option == "auto")
                    {
                        WeatherState.WindSpeedAuto = true;
                        Say("Wind speed: auto.");
                    }
                    else if (hasNumber)
                    {
                        WeatherState.WindSpeed = MathHelper.Clamp(number, 0f, 60f);
                        WeatherState.WindSpeedAuto = false;
                        Say("Wind speed " + Number(WeatherState.WindSpeed, "0.#") + " m/s.");
                    }
                    else
                    {
                        Say("Usage: /ws speed <m/s> | auto");
                    }
                    break;

                case "fall":
                case "build":
                case "fade":
                case "scatter":
                case "probe":
                    if (verb == "fall" && option == "auto")
                    {
                        WeatherState.FallSpeedAuto = true;
                        Say("Fall speed: auto (from the material, gravity and air).");
                        break;
                    }

                    if (!hasNumber)
                    {
                        Say("Usage: /ws " + verb + " <number>" + (verb == "fall" ? " | auto" : ""));
                        break;
                    }

                    if (verb == "fall")
                    {
                        WeatherState.FallSpeed = MathHelper.Clamp(number, 0f, 20f);
                        WeatherState.FallSpeedAuto = false;
                    }
                    else if (verb == "build") WeatherState.BuildSeconds = MathHelper.Clamp(number, 1f, 3600f);
                    else if (verb == "fade") WeatherState.FadeSeconds = MathHelper.Clamp(number, 1f, 36000f);
                    else if (verb == "scatter") WeatherState.Scatter = MathHelper.Clamp(number, 0f, 1f);
                    else WeatherState.Probe = MathHelper.Clamp(number, 0.1f, 2f);
                    Say(verb + " set.");
                    break;

                case "drops":
                    if (option == "surfaces")
                    {
                        WeatherState.RainDetailedSurfaces = args.Length > 2 ? args[2].ToLowerInvariant() == "on" : !WeatherState.RainDetailedSurfaces;
                        Say("Detailed surfaces: " + (WeatherState.RainDetailedSurfaces ? "on. " : "off. ") + Scene.SurfaceStatus);
                        break;
                    }

                    if (option == "glass")
                    {
                        WeatherState.RainGlassOnly = args.Length > 2 ? args[2].ToLowerInvariant() == "on" : !WeatherState.RainGlassOnly;
                        Say("Drops on glass only: " + (WeatherState.RainGlassOnly ? "on." : "off."));
                        break;
                    }

                    if (option == "amount" && args.Length > 2 && args[2].ToLowerInvariant() == "auto")
                    {
                        WeatherState.RainDropAmountAuto = true;
                        Say("Drop amount: auto (follows the storm intensity).");
                    }
                    else if (args.Length > 2 && TryParse(args[2], out float dropValue) && (option == "size" || option == "amount" || option == "bend" || option == "push" || option == "mist" || option == "film" || option == "frost" || option == "peak" || option == "friction" || option == "wander" || option == "vary" || option == "spread" || option == "grip" || option == "jag"))
                    {
                        if (option == "size") WeatherState.RainDropSize = MathHelper.Clamp(dropValue, 0.4f, 3f);
                        else if (option == "amount")
                        {
                            WeatherState.RainDropAmount = MathHelper.Clamp(dropValue, 0f, 20f);
                            WeatherState.RainDropAmountAuto = false;
                        }
                        else if (option == "push") WeatherState.RainWindPush = MathHelper.Clamp(dropValue, 0f, 4f);
                        else if (option == "mist") WeatherState.RainMist = MathHelper.Clamp(dropValue, 0f, 1f);
                        else if (option == "film") WeatherState.RainFilm = MathHelper.Clamp(dropValue, 0f, 2f);
                        else if (option == "frost") WeatherState.RainFrost = MathHelper.Clamp(dropValue, 0f, 1f);
                        else if (option == "peak") WeatherState.RainPeakWind = MathHelper.Clamp(dropValue, 5f, 200f);
                        else if (option == "friction") WeatherState.RainFriction = MathHelper.Clamp(dropValue, 0.25f, 4f);
                        else if (option == "wander") WeatherState.RainWander = MathHelper.Clamp(dropValue, 0f, 2f);
                        else if (option == "vary") WeatherState.RainVary = MathHelper.Clamp(dropValue, 0f, 1.5f);
                        else if (option == "spread") WeatherState.RainSpread = MathHelper.Clamp(dropValue, 0f, 2f);
                        else if (option == "grip") WeatherState.RainSmallGrip = MathHelper.Clamp(dropValue, 0f, 2f);
                        else if (option == "jag") WeatherState.RainJag = MathHelper.Clamp(dropValue, 0f, 2f);
                        else WeatherState.RainBend = MathHelper.Clamp(dropValue, 0f, 3f);
                        Say("Rain drops: size " + Number(WeatherState.RainDropSize, "0.##") + ", amount " + (WeatherState.RainDropAmountAuto ? "auto" : Number(WeatherState.RainDropAmount, "0.##"))
                            + ", bend " + Number(WeatherState.RainBend, "0.##") + ", wind push " + Number(WeatherState.RainWindPush, "0.##") + ", mist " + Number(WeatherState.RainMist, "0.##") + ", frost " + Number(WeatherState.RainFrost, "0.##") + ", film " + Number(WeatherState.RainFilm, "0.##") + ".");
                    }
                    else
                    {
                        Say("Usage: /ws drops size <0.4 to 3> | amount <0 to 20>|auto | bend <0 to 3> | push <0 to 4> | mist <0 to 1> | frost <0 to 1> | film <0 to 2> | peak <m/s> | friction <0.25 to 4> | wander <0 to 2> | vary <0 to 1.5> | spread <0 to 2> | grip <0 to 2> | jag <0 to 2>");
                    }
                    break;

                case "shelter":
                    if (option == "on" || option == "off")
                        WeatherState.ShelterEnabled = option == "on";
                    Say("Sealed-room test " + (WeatherState.ShelterEnabled ? "on" : "off") + ". " + Scene.Status().Replace("\n", "; "));
                    break;

                case "terrain":
                    WeatherState.TerrainEnabled = option == null ? !WeatherState.TerrainEnabled : option == "on";
                    Say("Terrain " + (WeatherState.TerrainEnabled ? "collects too." : "is left alone."));
                    break;

                case "retry":
                    // Every part that has stopped on an error is tried again now (Faults.cs). With "status" after it, only how they stand.
                    if (option != "status")
                        Say(Faults.RetryAll());
                    if (Faults.Any)
                        Say(Faults.Status().Replace("\r", "").Replace("\n", " "));
                    break;

                case "perf":
                    // (These four held the maps of the fall against the lines gone along through the blocks before there were maps. The game's shaders have not got those
                    // lines any more: only being there they took room that made all that is done to blocks a third dearer. Shaders\FallLeft.hlsl, FALL_BY_MAPS.)
                    if (option == "shelter" || option == "faces" || option == "pixels" || option == "directions")
                    {
                        Say("There is nothing left to compare: the old way of finding rain shelter is gone from the game's shaders. Use /ws perf materials or frame.");
                        break;
                    }
                    if (option == "stop" || option == "start" || option == "flash" || option == "materials" || option == "mark" || option == "status" || option == "frame" || option == "levels" || option == "watch")
                    {
                        Say(PerfTrace.Command(option, args));
                        break;
                    }
                    if (option != null && option != "on" && option != "off")
                    {
                        Say("Use /ws perf frame, levels, watch, on, off, start, flash, materials, mark <text>, status or stop.");
                        break;
                    }
                    if (PerfTrace.On && option != "on")
                    {
                        Say(PerfTrace.Stop("off"));
                        Perf.Enabled = false;
                        break;
                    }
                    if (PerfTrace.On)
                        PerfTrace.Aloud();
                    Perf.Enabled = option == null ? !Perf.Enabled : option == "on";
                    Say(Perf.Enabled ? "Timing on: slow work, late frames and late game updates go to the game log, with a summary every ten seconds, and the graphics card's time on each part of the plugin's drawing." : "Timing off.");
                    break;

                case "memory":
                    Say(MemoryTest.Command(option));
                    break;

                case "windmap":
                    if (option == null) WeatherState.WindMap = WeatherState.WindMap == 0 ? 1 : 0;
                    else if (option == "on" || option == "speed") WeatherState.WindMap = 1;
                    else if (option == "lift") WeatherState.WindMap = 2;
                    else if (option == "off") WeatherState.WindMap = 0;
                    else if (option != "status")
                    {
                        Say("Use /ws windmap [speed | lift | status | off]");
                        break;
                    }
                    Say(WeatherState.WindMap == 0 ? "Wind map off." : WeatherState.WindMap == 1
                        ? "Ground wind in m/s. Blue 0, cyan 4, green 7, yellow 12, red 20, white 30+. Use /ws windmap lift for snow."
                        : "Snow lift. Blue none, green weak, red strong, white full. Includes loose snow and local gusts.");
                    Say("Local wind " + Number(WeatherState.WindSpeedNow, "0.0") + " m/s. Snow lifts above "
                        + Number(Resolved.Now.SnowDriftWind / Math.Max(Resolved.Now.SnowDriftLikely, 0.001f), "0.0") + " m/s. "
                        + (WeatherState.TerrainEnabled ? "Unmapped ground keeps its normal colour." : "Terrain is off."));
                    break;

                case "debug":
                    WeatherState.DebugView = option == null ? !WeatherState.DebugView : option == "on";
                    Say(WeatherState.DebugView ? "Debug view on: red sealed, green open, blue outside any mapped grid." : "Debug view off.");
                    break;

                case "ground":
                    // The ground fault view: why snow lying on the ground is or is not drawn. By number or by name; with
                    // nothing after it, only the words. (It is not the debug view above, which wakes the scene's tracking.)
                    if (option != null)
                    {
                        int view = option == "off" ? 0 : option == "ran" ? 1 : option == "level" ? 2 : option == "stored" ? 3 : option == "factors" ? 4 : option == "falling" ? 5
                            : hasNumber ? (int)Math.Round(number) : -1;
                        if (view < 0 || view > WeatherState.GroundViews)
                        {
                            Say("Usage: /ws ground off | 1 (ran) | 2 (level) | 3 (stored) | 4 (factors) | 5 (falling); /ws ground alone tells how things stand.");
                            break;
                        }

                        WeatherState.GroundView = view;
                        Say("Ground fault view " + ShelterFeed.GroundViewSays(view));
                    }

                    Say(ShelterFeed.GroundStatus().Replace("\r", "").Replace("\n", " "));
                    break;

                case "planet":
                    // Which planet the plugin has itself on, the facts it read of it (Planets.cs) and what that planet makes
                    // of the settings (PlanetFactors), as in the menu's status text.
                    Say(Planets.Line());
                    Say(PlanetFactors.Line().Replace("\n", " "));
                    break;

                case "weather":
                    // What the weather is like where the camera is, in plain words, and what is on its way (WeatherWords.cs). With
                    // "numbers" after it, also the conditions those words were made from.
                    if (option != null && option != "numbers")
                    {
                        Say("Usage: /ws weather | /ws weather numbers");
                        break;
                    }

                    foreach (string line in WeatherWords.Report(option == "numbers"))
                        Say(line);
                    break;

                case "farshadow":
                    // The two switches for finding why far cloud shadows drop below the ground on a very large planet
                    // (WeatherState.FarShadowNoVolume, FarShiftOff). With nothing after it, only how they stand.
                    if (option != null)
                    {
                        string to = args.Length > 2 ? args[2].ToLowerInvariant() : null;
                        if ((option != "volume" && option != "shift" && option != "off") || (option != "off" && to != "on" && to != "off"))
                        {
                            Say("Usage: /ws farshadow volume on|off | shift on|off | off (both off); /ws farshadow alone tells how they stand.");
                            break;
                        }

                        if (option == "off")
                            WeatherState.FarShadowNoVolume = WeatherState.FarShiftOff = 0f;
                        else if (option == "volume")
                            WeatherState.FarShadowNoVolume = to == "on" ? 1f : 0f;
                        else
                            WeatherState.FarShiftOff = to == "on" ? 1f : 0f;
                    }

                    Say("Far shadow tests (not saved). Ground shadow without the light volume: " + (WeatherState.FarShadowNoVolume > 0.5f ? "ON" : "off")
                        + ". Far-ground shift left out: " + (WeatherState.FarShiftOff > 0.5f ? "ON" : "off") + ".");
                    break;

                case "reload":
                    Say(Plugin.ReloadShaders());
                    break;

                case "menu":
                    WsMenu.Toggle();
                    break;

                case "hotreload":
                    if (Plugin.HostedByBootstrap)
                    {
                        Say("Hot reload requested.");
                        Plugin.RequestHotReload();
                    }
                    else
                    {
                        Say("Hot reload is not available: the plugin was not started by its bootstrap.");
                    }
                    break;

                default:
                    Say("Commands: /ws <0-1> | off | fill | clear | snow | dust | rain | wind [deg|auto|calm] | speed <m/s>|auto | fall <m/s>|auto | build | fade | scatter | probe | drops size|amount|bend|push|mist|frost|film|peak <n> | shelter on|off | terrain on|off | debug | ground off|1-5 | farshadow volume|shift on|off | planet | weather [numbers] | perf on|off | memory [test|stop] | retry | menu | reload | hotreload | status");
                    break;
            }
        }

        private static void SetIntensity(float value)
        {
            WeatherState.Intensity = MathHelper.Clamp(value, 0f, 1f);
            string noAir = Planets.NoAirSays();
            Say("Storm intensity " + Number(WeatherState.Intensity, "0.00")
                + (noAir.Length > 0 && WeatherState.Intensity > 0f ? ". " + noAir + " It is kept as set, and does nothing until you are in a planet's air." : "") + Problems());
        }

        private static void SetType(string name)
        {
            WeatherState.Type = Materials.Named(name).Number;
            Say("Material: " + name + ".");
        }

        private static string Status()
        {
            string type = Materials.Now.Key, noAir = Planets.NoAirSays();
            return (noAir.Length > 0 ? noAir + " " : "") + "intensity " + Number(WeatherState.Intensity, "0.00") + ", " + type
                + ", wind heading " + Number(WeatherState.WindAngleNow, "0") + (WeatherState.WindDirectionAuto ? " (auto)" : "")
                + " at " + Number(WeatherState.WindSpeedNow, "0.#") + " m/s" + (WeatherState.WindSpeedAuto ? " (auto)" : "")
                + ", falling at " + Number(WeatherState.FallSpeedNow, "0.#") + " m/s" + (WeatherState.FallSpeedAuto ? " (auto)" : "")
                + ". " + Scene.Status().Replace("\n", "; ") + Problems() + (Faults.Any ? " STOPPED: " + Faults.Status().Replace("\r", "").Replace("\n", " ") : "");
        }

        private static string Problems()
        {
            if (!ShaderInstaller.Active)
                return " [shader override NOT active; see game log]";
            if (!FrameFeed.Ready)
                return " [frame feed NOT active; see game log]";
            if (!ShelterFeed.Ready)
                return " [render pass hooks NOT active; only the simple fallback look is drawn]";
            return "";
        }

        private static string Number(float value, string format)
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static bool TryParse(string text, out float value)
        {
            value = 0f;
            return text != null && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static void Say(string text)
        {
            MyAPIGateway.Utilities?.ShowMessage(Sender, text);
        }
    }
}
