using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Remembers the hand-set values between game runs and across hot reloads (a reloaded copy
    /// starts with fresh statics). Plain "key=value" lines in the plugin's data folder.
    /// What has built up on objects is not saved yet.
    /// </summary>
    internal static class Settings
    {
        private static string _lastWritten;
        private static int _tick;

        private static string FilePath => Path.Combine(ShaderInstaller.DataDir, "settings.txt");


        private static bool _snowHasItsOwn;     // the settings file has snow's own settings in it

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return;

                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int split = line.IndexOf('=');
                    if (split <= 0)
                        continue;

                    Apply(line.Substring(0, split).Trim(), line.Substring(split + 1).Trim());
                }

                // Settings saved before snow had its own: snow was going by the rain's, so whatever the rain's are now is what
                // the snow has been looking like. It keeps that, as its own, and the rain's can be put back without touching it.
                if (!_snowHasItsOwn)
                {
                    WeatherState.SnowFlakes = Math.Min(WeatherState.RainStreaks * 1.5f, 12f);      // (snow used to be given half as many again as the rain's setting said)
                    WeatherState.SnowFlakeSize = WeatherState.RainStreakWidth;
                    WeatherState.SnowFlakeGrow = WeatherState.RainStreakGrow;
                    WeatherState.SnowFlakeFar = WeatherState.RainStreakFar;
                    WeatherState.SnowFlakeSpeed = WeatherState.RainStreakSpeed;
                    WeatherState.SnowFlakeShow = WeatherState.RainStreakShow;
                    WeatherState.SnowFlakeLamp = WeatherState.RainStreakLamp;
                    WeatherState.SnowSharp = WeatherState.PrecipSharp;
                    WeatherState.SnowDetail = WeatherState.PrecipDetail;
                    WeatherState.SnowRipple = WeatherState.PrecipRipple;
                    _snowHasItsOwn = true;
                    Plugin.Log("Settings: snow now has its own settings for the flakes and the curtains; they begin as the rain's were.");
                }

                _lastWritten = Serialize();
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not read settings: " + ex.Message);
            }
        }

        // ---- the settings as one piece of text: for the menu's undo, and for named presets ---------------------------

        /// <summary>Every setting as text, without where the menu itself was left (its page and how far it was scrolled).</summary>
        public static string Snapshot()
        {
            var sb = new System.Text.StringBuilder();
            foreach (string line in Serialize().Split('\n'))
            {
                string kept = line.TrimEnd('\r');
                if (kept.Length > 0 && !kept.StartsWith("menu", StringComparison.Ordinal))
                    sb.Append(kept).Append('\n');
            }

            return sb.ToString();
        }

        /// <summary>Puts back settings taken with Snapshot (or read from a preset). Where the menu was left is not touched.</summary>
        public static void Restore(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            foreach (string line in text.Split('\n'))
            {
                int split = line.IndexOf('=');
                if (split <= 0 || line.StartsWith("menu", StringComparison.Ordinal))
                    continue;

                try
                {
                    Apply(line.Substring(0, split).Trim(), line.Substring(split + 1).Trim());
                }
                catch
                {
                }
            }
        }

        private static string PresetDir => Path.Combine(ShaderInstaller.DataDir, "presets");

        /// <summary>A name made fit to be a file's name; null if nothing is left of it.</summary>
        private static string PresetFile(string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in (name ?? string.Empty).Trim())
                if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0 && c != '.')
                    sb.Append(c);
            string clean = sb.ToString().Trim();
            if (clean.Length > 48)
                clean = clean.Substring(0, 48).Trim();
            return clean.Length == 0 ? null : clean;
        }

        /// <summary>The names of the saved presets, in order.</summary>
        public static List<string> Presets()
        {
            var names = new List<string>();
            try
            {
                if (Directory.Exists(PresetDir))
                    foreach (string file in Directory.GetFiles(PresetDir, "*.txt"))
                        names.Add(Path.GetFileNameWithoutExtension(file));
                names.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not list presets: " + ex.Message);
            }

            return names;
        }

        /// <summary>Saves the settings as they are now under a name. Says what happened.</summary>
        public static string SavePreset(string name)
        {
            string clean = PresetFile(name);
            if (clean == null)
                return "Type a name for the preset first.";

            try
            {
                Directory.CreateDirectory(PresetDir);
                string path = Path.Combine(PresetDir, clean + ".txt");
                bool was = File.Exists(path);
                File.WriteAllText(path, Snapshot());
                return (was ? "Preset replaced: " : "Preset saved: ") + clean;
            }
            catch (Exception ex)
            {
                return "Could not save the preset: " + ex.Message;
            }
        }

        /// <summary>Puts a saved preset's settings in place. Says what happened.</summary>
        public static string LoadPreset(string name)
        {
            string clean = PresetFile(name);
            try
            {
                string path = clean == null ? null : Path.Combine(PresetDir, clean + ".txt");
                if (path == null || !File.Exists(path))
                    return "No such preset.";

                Restore(File.ReadAllText(path));
                return "Preset loaded: " + clean + "  (Ctrl+Z puts back what you had)";
            }
            catch (Exception ex)
            {
                return "Could not load the preset: " + ex.Message;
            }
        }

        /// <summary>Writes the file when a value has changed. Checked about once a second.</summary>
        public static void Update()
        {
            if (++_tick % 60 == 0)
                SaveNow();
        }

        public static void SaveNow()
        {
            try
            {
                string text = Serialize();
                if (text == _lastWritten)
                    return;

                Directory.CreateDirectory(ShaderInstaller.DataDir);
                File.WriteAllText(FilePath, text);
                _lastWritten = text;
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not write settings: " + ex.Message);
            }
        }

        private static void Apply(string key, string value)
        {
            switch (key)
            {
                case "amount": // name used by the first builds
                case "intensity": WeatherState.Intensity = Clamp(value, WeatherState.Intensity, 0f, 1f); break;
                case "type": WeatherState.Type = value == "dust" ? WeatherState.TypeDust : value == "rain" ? WeatherState.TypeRain : WeatherState.TypeSnow; break;
                case "fallSpeedAuto": WeatherState.FallSpeedAuto = value == "1"; break;
                case "windDirectionAuto": WeatherState.WindDirectionAuto = value == "1"; break;
                case "windAngle": WeatherState.WindAngle = Clamp(value, WeatherState.WindAngle, 0f, 360f); break;
                case "windSpeedAuto": WeatherState.WindSpeedAuto = value == "1"; break;
                case "windSpeed": WeatherState.WindSpeed = Clamp(value, WeatherState.WindSpeed, 0f, 60f); break;
                case "fallSpeed": WeatherState.FallSpeed = Clamp(value, WeatherState.FallSpeed, 0f, 20f); break;
                case "buildSeconds": WeatherState.BuildSeconds = Clamp(value, WeatherState.BuildSeconds, 1f, 3600f); break;
                case "fadeSeconds": WeatherState.FadeSeconds = Clamp(value, WeatherState.FadeSeconds, 1f, 36000f); break;
                case "scatter": WeatherState.Scatter = Clamp(value, WeatherState.Scatter, 0f, 1f); break;
                case "probe": WeatherState.Probe = Clamp(value, WeatherState.Probe, 0.1f, 2f); break;
                case "rainDropSize": WeatherState.RainDropSize = Clamp(value, WeatherState.RainDropSize, 0.4f, 3f); break;
                case "rainDropAmount": WeatherState.RainDropAmount = Clamp(value, WeatherState.RainDropAmount, 0f, 20f); break;
                case "rainDropAmountAuto": WeatherState.RainDropAmountAuto = value == "1"; break;
                case "rainBend": WeatherState.RainBend = Clamp(value, WeatherState.RainBend, 0f, 3f); break;
                case "rainWindPush": WeatherState.RainWindPush = Clamp(value, WeatherState.RainWindPush, 0f, 4f); break;
                case "rainPeakWind": WeatherState.RainPeakWind = Clamp(value, WeatherState.RainPeakWind, 5f, 200f); break;
                case "rainLargeSize": WeatherState.RainLargeSize = Clamp(value, WeatherState.RainLargeSize, 0.4f, 3f); break;
                case "rainFriction": WeatherState.RainFriction = Clamp(value, WeatherState.RainFriction, 0.25f, 4f); break;
                case "rainWander": WeatherState.RainWander = Clamp(value, WeatherState.RainWander, 0f, 2f); break;
                case "rainVary": WeatherState.RainVary = Clamp(value, WeatherState.RainVary, 0f, 1.5f); break;
                case "rainSpread": WeatherState.RainSpread = Clamp(value, WeatherState.RainSpread, 0f, 2f); break;
                case "rainSmallGrip": WeatherState.RainSmallGrip = Clamp(value, WeatherState.RainSmallGrip, 0f, 2f); break;
                case "rainJag": WeatherState.RainJag = Clamp(value, WeatherState.RainJag, 0f, 2f); break;
                case "rainDetailedSurfaces": WeatherState.RainDetailedSurfaces = value == "1"; break;
                case "rainMist": WeatherState.RainMist = Clamp(value, WeatherState.RainMist, 0f, 1f); break;
                case "rainWarble": WeatherState.RainFilm = Clamp(value, WeatherState.RainFilm, 0f, 2f); break;
                case "rainFrost": WeatherState.RainFrost = Clamp(value, WeatherState.RainFrost, 0f, 1f); break;
                case "rainFrostSeconds": WeatherState.RainFrostSeconds = Clamp(value, WeatherState.RainFrostSeconds, 1f, 15f); break;
                case "rainFrostHold": WeatherState.RainFrostHold = Clamp(value, WeatherState.RainFrostHold, 0.25f, 6f); break;
                case "rainVisor": WeatherState.RainVisor = value == "1"; break;
                case "visorDirt": WeatherState.VisorDirt = value; break;
                case "visorFocusBlur": WeatherState.VisorFocus = Clamp(value, WeatherState.VisorFocus, 0f, 5f); break;
                case "visorShake": WeatherState.VisorShake = Clamp(value, WeatherState.VisorShake, 0f, 4f); break;
                case "visorFringe": WeatherState.VisorFringe = Clamp(value, WeatherState.VisorFringe, 0f, 3f); break;
                case "visorGrime": WeatherState.VisorGrime = Clamp(value, WeatherState.VisorGrime, 0f, 2f); break;
                case "visorGlare": WeatherState.VisorGlare = Clamp(value, WeatherState.VisorGlare, 0f, 3f); break;
                case "visorBreath": WeatherState.VisorBreath = Clamp(value, WeatherState.VisorBreath, 0f, 6f); break;
                case "visorBreathAuto": WeatherState.VisorBreathAuto = value == "1"; break;
                case "visorBreathSpread": WeatherState.VisorBreathSpread = Clamp(value, WeatherState.VisorBreathSpread, 0f, 1f); break;
                case "wetShineFar": WeatherState.WetShineFar = Clamp(value, WeatherState.WetShineFar, 0f, 20000f); break;
                case "puddleSize": WeatherState.PuddleSize = Clamp(value, WeatherState.PuddleSize, 0.1f, 20f); break;
                case "puddleCover": WeatherState.PuddleCover = Clamp(value, WeatherState.PuddleCover, 0f, 1f); break;
                case "wetSheen": WeatherState.WetSheen = Clamp(value, WeatherState.WetSheen, 0f, 1f); break;
                case "skyMirrorDull": WeatherState.SkyMirrorDull = Clamp(value, WeatherState.SkyMirrorDull, 0f, 8f); break;
                case "puddles": WeatherState.Puddles = Clamp(value, WeatherState.Puddles, 0f, 3f); break;
                case "skyLight": WeatherState.SkyLight = Clamp(value, WeatherState.SkyLight, 0f, 8f); break;
                case "skyMirror": WeatherState.SkyMirror = Clamp(value, WeatherState.SkyMirror, 0f, 100f); break;
                case "skyMirrorSharp": WeatherState.SkyMirrorSharp = Clamp(value, WeatherState.SkyMirrorSharp, 0.1f, 8f); break;
                case "skyLightIndoors": WeatherState.SkyLightIndoors = Clamp(value, WeatherState.SkyLightIndoors, 0f, 1f); break;
                case "skyLightKeeps": WeatherState.SkyLightKeeps = Clamp(value, WeatherState.SkyLightKeeps, 0f, 1f); break;
                case "rainStreakGrow": WeatherState.RainStreakGrow = Clamp(value, WeatherState.RainStreakGrow, 0.1f, 6f); break;
                case "rainStreakFar": WeatherState.RainStreakFar = Clamp(value, WeatherState.RainStreakFar, 35f, 600f); break;
                case "visorFrame": WeatherState.VisorFrame = Clamp(value, WeatherState.VisorFrame, 0f, 1.5f); break;
                case "rainVisorBob": WeatherState.RainVisorBob = Clamp(value, WeatherState.RainVisorBob, 0f, 2f); break;
                case "rainVisorScale": WeatherState.RainVisorScale = Clamp(value, WeatherState.RainVisorScale, 0.55f, 3f); break;
                case "rainVisorBend": WeatherState.RainVisorBend = Clamp(value, WeatherState.RainVisorBend, 0f, 20f); break;
                case "rainVisorAmount": WeatherState.RainVisorAmount = Clamp(value, WeatherState.RainVisorAmount, 0f, 5f); break;
                case "rainGlint": WeatherState.RainGlint = Clamp(value, WeatherState.RainGlint, 0f, 5f); break;
                case "roofShelter": WeatherState.RoofShelter = value == "1"; break;
                case "rainLee": WeatherState.RainLee = Clamp(value, WeatherState.RainLee, 0f, 1f); break;
                case "skyModel": WeatherState.SkyModel = value == "1"; break;
                case "hideStock": WeatherState.HideStock = value == "1"; break;
                case "typeAuto": WeatherState.TypeAuto = value == "1"; break;
                case "intensityAuto": WeatherState.IntensityAuto = value == "1"; break;
                case "buildAuto": WeatherState.BuildAuto = value == "1"; break;
                case "fadeAuto": WeatherState.FadeAuto = value == "1"; break;
                case "lightning": WeatherState.Lightning = Clamp(value, WeatherState.Lightning, 0f, 100f); break;
                case "lightningColour": WeatherState.LightningColour = Clamp(value, WeatherState.LightningColour, 0f, 2f); break;
                case "lightningGround": WeatherState.LightningGround = Clamp(value, WeatherState.LightningGround, 0f, 20f); break;
                case "lightningReach": WeatherState.LightningReach = Clamp(value, WeatherState.LightningReach, 0.25f, 8f); break;
                case "lightningLength": WeatherState.LightningLength = Clamp(value, WeatherState.LightningLength, 0.2f, 5f); break;
                case "lightningAcross": WeatherState.LightningAcross = Clamp(value, WeatherState.LightningAcross, 0f, 1f); break;
                case "lightningBolts": WeatherState.LightningBolts = Clamp(value, WeatherState.LightningBolts, 0f, 1f); break;
                case "lightningLight": WeatherState.LightningLight = Clamp(value, WeatherState.LightningLight, 0f, 8f); break;
                case "windHighGround": WeatherState.WindHighGround = Clamp(value, WeatherState.WindHighGround, 0f, 20000f); break;
                case "keepCloudOff": WeatherState.KeepCloudOff = value == "1"; break;
                case "keepSolidOff": WeatherState.KeepSolidOff = value == "1"; break;
                case "keepAirOff": WeatherState.KeepAirOff = value == "1"; break;
                case "keepByMotion": WeatherState.KeepByMotion = value == "1"; break;
                case "keepCutOnly": WeatherState.KeepCutOnly = value == "1"; break;
                case "skyBeforeGlass": WeatherState.SkyBeforeGlass = value == "1"; break;
                case "runWhilePaused": WeatherState.RunWhilePaused = value == "1"; break;
                case "thunderMade": WeatherState.ThunderMade = value == "1"; break;
                case "thunderHeadphones": WeatherState.ThunderHeadphones = value == "1"; break;
                case "thunderCrack": WeatherState.ThunderCrack = Clamp(value, WeatherState.ThunderCrack, 0f, 3f); break;
                case "thunderPeals": WeatherState.ThunderPeals = Clamp(value, WeatherState.ThunderPeals, 0f, 3f); break;
                case "thunderWidth": WeatherState.ThunderWidth = Clamp(value, WeatherState.ThunderWidth, 0f, 2f); break;
                case "thunderVolume": WeatherState.ThunderVolume = Clamp(value, WeatherState.ThunderVolume, 0f, 2f); break;
                case "airStepsFar": WeatherState.AirStepsFar = Clamp(value, WeatherState.AirStepsFar, 8f, 64f); break;
                case "rainVolume": WeatherState.RainVolume = Clamp(value, WeatherState.RainVolume, 0f, 2f); break;
                case "windVolume": WeatherState.WindVolume = Clamp(value, WeatherState.WindVolume, 0f, 2f); break;
                case "gustiness": WeatherState.Gustiness = Clamp(value, WeatherState.Gustiness, 0f, 2f); break;
                case "grassBend": WeatherState.GrassBend = Clamp(value, WeatherState.GrassBend, 0f, 3f); break;
                case "dailyHeating": WeatherState.DailyHeating = Clamp(value, WeatherState.DailyHeating, 0f, 3f); break;
                case "skySpeed": WeatherState.SkySpeed = Clamp(value, WeatherState.SkySpeed, 0f, 5000f); break;
                case "skySystems": WeatherState.SkySystems = Clamp(value, WeatherState.SkySystems, 0f, 10f); break;
                case "skyShow": WeatherState.SkyShow = (int)Clamp(value, 0f, 0f, 6f); break;
                case "skyHeightGround": WeatherState.SkyHeight = Clamp(value, WeatherState.SkyHeight, 50f, 30000f); break;
                case "skyDrive": WeatherState.SkyDrive = value == "1"; break;
                case "cloudLight": WeatherState.SkyBright = Clamp(value, WeatherState.SkyBright, 0f, 8f); break;      // (skyBright, airBright and airLevel were brightness on the old made-up scale: left unread)
                case "skyDensity": WeatherState.SkyOpacity = Clamp(value, WeatherState.SkyOpacity, 0.05f, 4f); break;
                case "skyDepth": WeatherState.SkyDepth = Clamp(value, WeatherState.SkyDepth, 300f, 12000f); break;
                case "skySteps": WeatherState.SkySteps = Clamp(value, WeatherState.SkySteps, 8f, 128f); break;
                case "cloudErodeDepth": WeatherState.Shape3Reach = WeatherState.Shape4Reach = Clamp(value, 0.7f, 0.05f, 2f); break;     // as it was first kept: one reach for the two finest
                case "cloudGroundShadow": WeatherState.CloudGroundShadow = Clamp(value, WeatherState.CloudGroundShadow, 0f, 1f); break;
                case "cloudRays": WeatherState.CloudRays = Clamp(value, WeatherState.CloudRays, 0f, 12f); break;
                case "ownAir": WeatherState.OwnAir = value == "1"; break;
                case "tintGameSun": WeatherState.TintGameSun = value == "1"; break;
                case "airLight": WeatherState.AirBright = Clamp(value, WeatherState.AirBright, 0f, 50f); break;
                case "airMist": WeatherState.AirMist = Clamp(value, WeatherState.AirMist, 0f, 40f); break;
                case "airDepth": WeatherState.AirDepth = Clamp(value, WeatherState.AirDepth, 1000f, 12000f); break;
                case "airHorizon": WeatherState.AirHorizon = Clamp(value, WeatherState.AirHorizon, 1f, 20f); break;
                case "baseFollow": WeatherState.BaseFollow = Clamp(value, WeatherState.BaseFollow, 0f, 1f); break;
                case "airMistHeight": WeatherState.AirMistHeight = Clamp(value, WeatherState.AirMistHeight, 50f, 10000f); break;
                case "airMistSharp": WeatherState.AirMistSharp = Clamp(value, WeatherState.AirMistSharp, 0.3f, 6f); break;
                case "airMistContrast": WeatherState.AirMistContrast = Clamp(value, WeatherState.AirMistContrast, 0f, 6f); break;
                case "airMistPatchy": WeatherState.AirMistPatchy = Clamp(value, WeatherState.AirMistPatchy, 0f, 1f); break;
                case "cloudSunShadow": WeatherState.CloudSunShadow = value == "1"; break;
                case "lightVolume": WeatherState.LightVolume = value == "1"; break;
                case "groundShadowFromVolume": WeatherState.GroundShadowFromVolume = value == "1"; break;
                case "trustKeptStill": WeatherState.TrustKeptStill = value == "1"; break;
                case "steadyJoin": WeatherState.SteadyJoin = value == "1"; break;
                case "outlineSoftness": WeatherState.OutlineSoftness = Clamp(value, WeatherState.OutlineSoftness, 0f, 3f); break;
                case "outlineSharpness": WeatherState.OutlineSharpness = Clamp(value, WeatherState.OutlineSharpness, 0f, 4f); break;
                case "smoothThinOutlines": WeatherState.SmoothThinOutlines = value == "1"; break;
                case "smoothOutlines": WeatherState.SmoothOutlines = value == "1"; break;
                case "pixelShare": WeatherState.PixelShare = Clamp(value, WeatherState.PixelShare, 0f, 2f); break;
                case "skipClearAir": WeatherState.SkipClearAir = value == "1"; break;
                case "detailBySteps": WeatherState.DetailBySteps = Clamp(value, WeatherState.DetailBySteps, 0f, 3f); break;
                case "exactPixels": WeatherState.ExactPixels = value == "1"; break;
                case "airGrid": WeatherState.AirGrid = value == "1"; break;
                case "airGridWide": WeatherState.AirGridWide = Clamp(value, WeatherState.AirGridWide, 64f, 320f); break;
                case "airGridSheets": WeatherState.AirGridSheets = Clamp(value, WeatherState.AirGridSheets, 16f, 128f); break;
                case "lightVolSide": WeatherState.LightVolSide = Clamp(value, WeatherState.LightVolSide, 64f, 384f); break;
                case "lightVolLevels": WeatherState.LightVolLevels = Clamp(value, WeatherState.LightVolLevels, 8f, 64f); break;
                case "lightVolFrames": WeatherState.LightVolFrames = Clamp(value, WeatherState.LightVolFrames, 1f, 64f); break;
                case "cloudOvercast": WeatherState.CloudOvercast = Clamp(value, WeatherState.CloudOvercast, 0f, 1f); break;
                case "cloudHaze": WeatherState.CloudHaze = Clamp(value, WeatherState.CloudHaze, 0f, 8f); break;
                case "sunsetDepth": WeatherState.CloudSunset = Clamp(value, WeatherState.CloudSunset, 0f, 4f); break;       // (cloudSunset and cloudUnderlight were for the old sums: left unread)
                case "sunsetWorld": WeatherState.SunsetWorld = Clamp(value, WeatherState.SunsetWorld, 0.01f, 4f); break;
                case "cloudSharp": WeatherState.CloudSharp = Clamp(value, WeatherState.CloudSharp, 1f, 16f); break;
                case "cloudScale": WeatherState.CloudScale = Clamp(value, WeatherState.CloudScale, 1f, 8f); break;
                case "cloudFrames": WeatherState.CloudFrames = Clamp(value, WeatherState.CloudFrames, 1f, 256f); break;
                case "shape1Size": WeatherState.Shape1Size = Clamp(value, WeatherState.Shape1Size, 200f, 20000f); break;      // (cloudLump, cloudWisp, cloudErode, cloudGroups and the three erode shares were the old shape: left unread)
                case "shape1Strength": WeatherState.Shape1Strength = Clamp(value, WeatherState.Shape1Strength, 0f, 1f); break;
                case "shape2Size": WeatherState.Shape2Size = Clamp(value, WeatherState.Shape2Size, 100f, 8000f); break;
                case "shape2Strength": WeatherState.Shape2Strength = Clamp(value, WeatherState.Shape2Strength, 0f, 1f); break;
                case "shape3Size": WeatherState.Shape3Size = Clamp(value, WeatherState.Shape3Size, 20f, 2000f); break;
                case "shape3Strength": WeatherState.Shape3Strength = Clamp(value, WeatherState.Shape3Strength, 0f, 1f); break;
                case "shape4Size": WeatherState.Shape4Size = Clamp(value, WeatherState.Shape4Size, 5f, 500f); break;
                case "shape4Strength": WeatherState.Shape4Strength = Clamp(value, WeatherState.Shape4Strength, 0f, 1f); break;
                case "cloudCover": WeatherState.CloudCover = Clamp(value, WeatherState.CloudCover, 0.1f, 10f); break;
                case "topSize": WeatherState.TopSize = Clamp(value, WeatherState.TopSize, 100f, 20000f); break;
                case "topErosion": WeatherState.TopErosion = Clamp(value, WeatherState.TopErosion, 0f, 4f); break;
                case "cloudAmbientColour": WeatherState.CloudAmbientColour = Clamp(value, WeatherState.CloudAmbientColour, 0f, 4f); break;
                case "driveRising": WeatherState.DriveRising = Clamp(value, WeatherState.DriveRising, 0f, 1f); break;
                case "driveDry": WeatherState.DriveDry = Clamp(value, WeatherState.DriveDry, 0f, 1f); break;
                case "driveWind": WeatherState.DriveWind = Clamp(value, WeatherState.DriveWind, 0f, 1f); break;
                case "cellSpacing": WeatherState.CellSpacing = Clamp(value, WeatherState.CellSpacing, 800f, 20000f); break;
                case "cellWidth": WeatherState.CellWidth = Clamp(value, WeatherState.CellWidth, 0.1f, 1.5f); break;
                case "cellVariety": WeatherState.CellVariety = Clamp(value, WeatherState.CellVariety, 0f, 1f); break;
                case "cellTurrets": WeatherState.CellTurrets = Clamp(value, WeatherState.CellTurrets, 0f, 1f); break;
                case "cellHighGround": WeatherState.CellHighGround = Clamp(value, WeatherState.CellHighGround, 0f, 2f); break;
                case "cellDrift": WeatherState.CellDrift = Clamp(value, WeatherState.CellDrift, 0f, 3f); break;
                case "cellLean": WeatherState.CellLean = Clamp(value, WeatherState.CellLean, 0f, 2f); break;
                case "topPuff": WeatherState.TopPuff = Clamp(value, WeatherState.TopPuff, 0f, 3f); break;
                case "cloudShallow": WeatherState.CloudShallow = Clamp(value, WeatherState.CloudShallow, 0.05f, 1f); break;
                case "liftRise": WeatherState.CloudRise = Clamp(value, WeatherState.CloudRise, 0f, 8f); break;       // (cloudRise went by the amount of cloud, towerSize and towerStrength were the fixed towers: left unread)
                case "cloudBillow": WeatherState.Shape1Round = WeatherState.Shape2Round = Clamp(value, 0.48f, 0f, 1f); break;       // as it was first kept: one roundness for the two largest
                case "shape1Reach": WeatherState.Shape1Reach = Clamp(value, WeatherState.Shape1Reach, 0.05f, 2f); break;
                case "shape2Reach": WeatherState.Shape2Reach = Clamp(value, WeatherState.Shape2Reach, 0.05f, 2f); break;
                case "shape3Reach": WeatherState.Shape3Reach = Clamp(value, WeatherState.Shape3Reach, 0.05f, 2f); break;
                case "shape4Reach": WeatherState.Shape4Reach = Clamp(value, WeatherState.Shape4Reach, 0.05f, 2f); break;
                case "shape3Kind": WeatherState.Shape3Kind = (int)Clamp(value, 0f, 0f, 3f); break;
                case "shape4Kind": WeatherState.Shape4Kind = (int)Clamp(value, 0f, 0f, 3f); break;
                case "shape1Round": WeatherState.Shape1Round = Clamp(value, WeatherState.Shape1Round, 0f, 1f); break;
                case "shape2Round": WeatherState.Shape2Round = Clamp(value, WeatherState.Shape2Round, 0f, 1f); break;
                case "stepNear": WeatherState.StepNear = Clamp(value, WeatherState.StepNear, 20f, 500f); break;
                case "stepFar": WeatherState.StepFar = Clamp(value, WeatherState.StepFar, 20f, 5000f); break;
                case "stepFarAt": WeatherState.StepFarAt = Clamp(value, WeatherState.StepFarAt, 1000f, 200000f); break;
                case "convectionSize": WeatherState.ConvectionSize = Clamp(value, WeatherState.ConvectionSize, 200f, 20000f); break;
                case "towerEdgeRise": WeatherState.TowerEdgeRise = Clamp(value, WeatherState.TowerEdgeRise, 1f, 10f); break;
                case "precipDensity": WeatherState.PrecipDensity = Clamp(value, WeatherState.PrecipDensity, 0f, 10f); break;
                case "precipSharp": WeatherState.PrecipSharp = Clamp(value, WeatherState.PrecipSharp, 0.25f, 20f); break;
                case "precipRipple": WeatherState.PrecipRipple = Clamp(value, WeatherState.PrecipRipple, 0f, 3f); break;
                case "rainStreakBend": WeatherState.RainStreakBend = Clamp(value, WeatherState.RainStreakBend, 0f, 8f); break;
                case "rainStreakLength": WeatherState.RainStreakLength = Clamp(value, WeatherState.RainStreakLength, 0.1f, 6f); break;
                case "rainStreakSpeed": WeatherState.RainStreakSpeed = Clamp(value, WeatherState.RainStreakSpeed, 0.05f, 4f); break;
                case "rainStreakWidth": WeatherState.RainStreakWidth = Clamp(value, WeatherState.RainStreakWidth, 0.2f, 8f); break;
                case "rainStreakShow": WeatherState.RainStreakShow = Clamp(value, WeatherState.RainStreakShow, 0f, 4f); break;
                case "rainStreaks": WeatherState.RainStreaks = Clamp(value, WeatherState.RainStreaks, 0f, 12f); break;
                case "rainStreaksAuto": WeatherState.RainStreaksAuto = value == "1"; break;
                case "rainStreakLamp": WeatherState.RainStreakLamp = Clamp(value, WeatherState.RainStreakLamp, 0f, 4f); break;
                case "rainStreakLight": WeatherState.RainStreakLight = Clamp(value, WeatherState.RainStreakLight, 0f, 4f); break;
                case "snowFlakes": WeatherState.SnowFlakes = Clamp(value, WeatherState.SnowFlakes, 0f, 12f); _snowHasItsOwn = true; break;
                case "snowDrift": WeatherState.SnowDrift = Clamp(value, WeatherState.SnowDrift, 0f, 5f); break;
                case "snowDriftHeight": WeatherState.SnowDriftHeight = Clamp(value, WeatherState.SnowDriftHeight, 0.5f, 40f); break;
                case "snowPaintFar": WeatherState.SnowPaintFar = Clamp(value, WeatherState.SnowPaintFar, 1f, 100f); break;
                case "snowPaintFade": WeatherState.SnowPaintFade = Clamp(value, WeatherState.SnowPaintFade, 0.5f, 50f); break;
                case "snowBright": WeatherState.SnowBright = Clamp(value, WeatherState.SnowBright, 0.6f, 8f); break;
                case "snowDriftBright": WeatherState.SnowDriftBright = Clamp(value, WeatherState.SnowDriftBright, 0f, 5f); break;
                case "snowDriftWhite": WeatherState.SnowDriftWhite = Clamp(value, WeatherState.SnowDriftWhite, 0f, 1f); break;
                case "snowDriftLikely": WeatherState.SnowDriftLikely = Clamp(value, WeatherState.SnowDriftLikely, 0f, 4f); break;
                case "snowDriftFar": WeatherState.SnowDriftFar = Clamp(value, WeatherState.SnowDriftFar, 20f, 570f); break;
                case "snowDriftWind": WeatherState.SnowDriftWind = Clamp(value, WeatherState.SnowDriftWind, 1f, 20f); break;
                case "farRedden": WeatherState.FarRedden = Clamp(value, WeatherState.FarRedden, 0f, 1f); break;
                case "snowFlakeSize": WeatherState.SnowFlakeSize = Clamp(value, WeatherState.SnowFlakeSize, 0.2f, 8f); break;
                case "snowFlakeGrow": WeatherState.SnowFlakeGrow = Clamp(value, WeatherState.SnowFlakeGrow, 0.1f, 6f); break;
                case "snowFlakeFar": WeatherState.SnowFlakeFar = Clamp(value, WeatherState.SnowFlakeFar, 35f, 600f); break;
                case "snowFlakeSpeed": WeatherState.SnowFlakeSpeed = Clamp(value, WeatherState.SnowFlakeSpeed, 0.05f, 4f); break;
                case "snowFlakeShow": WeatherState.SnowFlakeShow = Clamp(value, WeatherState.SnowFlakeShow, 0f, 4f); break;
                case "snowFlakeLamp": WeatherState.SnowFlakeLamp = Clamp(value, WeatherState.SnowFlakeLamp, 0f, 4f); break;
                case "snowSharp": WeatherState.SnowSharp = Clamp(value, WeatherState.SnowSharp, 0.25f, 20f); break;
                case "snowDetail": WeatherState.SnowDetail = Clamp(value, WeatherState.SnowDetail, 0f, 1f); break;
                case "snowRipple": WeatherState.SnowRipple = Clamp(value, WeatherState.SnowRipple, 0f, 3f); break;
                case "snowFallSpeed": WeatherState.SnowFallSpeed = Clamp(value, WeatherState.SnowFallSpeed, 0.3f, 8f); break;
                case "snowDensity": WeatherState.SnowDensity = Clamp(value, WeatherState.SnowDensity, 0.25f, 10f); break;
                case "iceOpacity": WeatherState.IceOpacity = Clamp(value, WeatherState.IceOpacity, 0f, 1.5f); break;
                case "iceDistortion": WeatherState.IceDistortion = Clamp(value, WeatherState.IceDistortion, 0f, 5f); break;
                case "iceCrystal": WeatherState.IceCrystal = Clamp(value, WeatherState.IceCrystal, 0.25f, 4f); break;
                case "icePatches": WeatherState.IcePatches = Clamp(value, WeatherState.IcePatches, 0f, 2f); break;
                case "iceKind": WeatherState.IceKind = (int)Clamp(value, 0f, 0f, 3f); break;
                case "visorSnow": WeatherState.VisorSnow = Clamp(value, WeatherState.VisorSnow, 0f, 3f); break;
                case "visorSnowDeep": WeatherState.VisorSnowDeep = Clamp(value, WeatherState.VisorSnowDeep, 0.3f, 3f); break;
                case "visorSnowSize": WeatherState.VisorSnowSize = Clamp(value, WeatherState.VisorSnowSize, 0.3f, 4f); break;
                case "visorSnowSharp": WeatherState.VisorSnowSharp = Clamp(value, WeatherState.VisorSnowSharp, 0f, 1f); break;
                case "visorSnowMelt": WeatherState.VisorSnowMelt = Clamp(value, WeatherState.VisorSnowMelt, 2f, 600f); break;
                case "visorIce": WeatherState.VisorIce = Clamp(value, WeatherState.VisorIce, 0f, 2f); break;
                case "visorIceSeconds": WeatherState.VisorIceSeconds = Clamp(value, WeatherState.VisorIceSeconds, 2f, 600f); break;
                case "rainSoften": WeatherState.RainSoften = Clamp(value, WeatherState.RainSoften, 0f, 2f); break;
                case "precipDetail": WeatherState.PrecipDetail = Clamp(value, WeatherState.PrecipDetail, 0f, 1f); break;
                case "precipSlantAuto": WeatherState.PrecipSlantAuto = value == "1"; break;
                case "precipSlant": WeatherState.PrecipSlant = Clamp(value, WeatherState.PrecipSlant, 0f, 1f); break;
                case "towerEdge2Far": WeatherState.TowerEdge2Far = Clamp(value, WeatherState.TowerEdge2Far, 0.1f, 20f); break;
                case "anvilStream": WeatherState.AnvilStream = Clamp(value, WeatherState.AnvilStream, 0f, 1f); break;
                case "ceilingNeeds": WeatherState.CeilingNeeds = Clamp(value, WeatherState.CeilingNeeds, 0.2f, 4f); break;
                case "cellLife": WeatherState.CellLife = Clamp(value, WeatherState.CellLife, 0f, 240f); break;
                case "convectionAmount": WeatherState.ConvectionAmount = Clamp(value, WeatherState.ConvectionAmount, 0.05f, 1f); break;
                case "towerEdgeSize": WeatherState.TowerEdgeSize = Clamp(value, WeatherState.TowerEdgeSize, 50f, 5000f); break;
                case "towerEdgeStrength": WeatherState.TowerEdgeStrength = Clamp(value, WeatherState.TowerEdgeStrength, 0f, 3f); break;
                case "towerEdgeReach": WeatherState.TowerEdgeReach = Clamp(value, WeatherState.TowerEdgeReach, 0.05f, 3f); break;
                case "towerEdgeKind": WeatherState.TowerEdgeKind = (int)Clamp(value, 0f, 0f, 3f); break;
                case "towerEdge2Size": WeatherState.TowerEdge2Size = Clamp(value, WeatherState.TowerEdge2Size, 20f, 2000f); break;
                case "towerEdge2Strength": WeatherState.TowerEdge2Strength = Clamp(value, WeatherState.TowerEdge2Strength, 0f, 3f); break;
                case "towerEdge2Reach": WeatherState.TowerEdge2Reach = Clamp(value, WeatherState.TowerEdge2Reach, 0.05f, 3f); break;
                case "towerEdge2Kind": WeatherState.TowerEdge2Kind = (int)Clamp(value, 0f, 0f, 3f); break;
                case "starFade": WeatherState.StarFade = value == "1"; break;
                case "cloudSwirl": WeatherState.CloudSwirl = Clamp(value, WeatherState.CloudSwirl, 0f, 3f); break;
                case "cloudDrift": WeatherState.CloudDrift = Clamp(value, WeatherState.CloudDrift, 0f, 1f); break;
                case "lightAllRound": WeatherState.CloudUnderlight = Clamp(value, WeatherState.CloudUnderlight, 0f, 4f); break;
                case "rainGlassOnly": WeatherState.RainGlassOnly = value == "1"; break;
                case "vanillaIndoors": WeatherState.VanillaIndoors = value == "1"; break;
                case "menuGroup": WsMenu.SavedGroup = (int)Clamp(value, 0f, 0f, 5f); break;
                case "menuSurfaceKind": WsMenu.SavedSurfaceKind = (int)Clamp(value, 0f, 0f, 2f); break;
                case "menuPrecipKind": WsMenu.SavedKind = (int)Clamp(value, 0f, 0f, 2f); break;
                case "menuScroll5": WsMenu.SetSavedScroll(5, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll0": WsMenu.SetSavedScroll(0, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll1": WsMenu.SetSavedScroll(1, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll2": WsMenu.SetSavedScroll(2, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll3": WsMenu.SetSavedScroll(3, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll4": WsMenu.SetSavedScroll(4, Clamp(value, 0f, 0f, 100f)); break;
                case "shelter": WeatherState.ShelterEnabled = value == "1"; break;
                case "terrain": WeatherState.TerrainEnabled = value == "1"; break;
                case "debug": WeatherState.DebugView = value == "1"; break;
            }
        }

        private static string Serialize()
        {
            var sb = new StringBuilder();
            sb.Append("intensity=").AppendLine(Text(WeatherState.IntensityToSave));
            sb.Append("type=").AppendLine(WeatherState.Type == WeatherState.TypeDust ? "dust" : WeatherState.Type == WeatherState.TypeRain ? "rain" : "snow");
            sb.Append("fallSpeedAuto=").AppendLine(WeatherState.FallSpeedAuto ? "1" : "0");
            sb.Append("windDirectionAuto=").AppendLine(WeatherState.WindDirectionAuto ? "1" : "0");
            sb.Append("windAngle=").AppendLine(Text(WeatherState.WindAngle));
            sb.Append("windSpeedAuto=").AppendLine(WeatherState.WindSpeedAuto ? "1" : "0");
            sb.Append("windSpeed=").AppendLine(Text(WeatherState.WindSpeed));
            sb.Append("fallSpeed=").AppendLine(Text(WeatherState.FallSpeed));
            sb.Append("buildSeconds=").AppendLine(Text(WeatherState.BuildSeconds));
            sb.Append("fadeSeconds=").AppendLine(Text(WeatherState.FadeSeconds));
            sb.Append("scatter=").AppendLine(Text(WeatherState.Scatter));
            sb.Append("probe=").AppendLine(Text(WeatherState.Probe));
            sb.Append("rainDropSize=").AppendLine(Text(WeatherState.RainDropSize));
            sb.Append("rainDropAmount=").AppendLine(Text(WeatherState.RainDropAmount));
            sb.Append("rainDropAmountAuto=").AppendLine(WeatherState.RainDropAmountAuto ? "1" : "0");
            sb.Append("rainBend=").AppendLine(Text(WeatherState.RainBend));
            sb.Append("rainWindPush=").AppendLine(Text(WeatherState.RainWindPush));
            sb.Append("rainPeakWind=").AppendLine(Text(WeatherState.RainPeakWind));
            sb.Append("rainLargeSize=").AppendLine(Text(WeatherState.RainLargeSize));
            sb.Append("rainFriction=").AppendLine(Text(WeatherState.RainFriction));
            sb.Append("rainWander=").AppendLine(Text(WeatherState.RainWander));
            sb.Append("rainVary=").AppendLine(Text(WeatherState.RainVary));
            sb.Append("rainSpread=").AppendLine(Text(WeatherState.RainSpread));
            sb.Append("rainSmallGrip=").AppendLine(Text(WeatherState.RainSmallGrip));
            sb.Append("rainJag=").AppendLine(Text(WeatherState.RainJag));
            sb.Append("rainDetailedSurfaces=").AppendLine(WeatherState.RainDetailedSurfaces ? "1" : "0");
            sb.Append("rainMist=").AppendLine(Text(WeatherState.RainMist));
            sb.Append("rainWarble=").AppendLine(Text(WeatherState.RainFilm));
            sb.Append("rainFrost=").AppendLine(Text(WeatherState.RainFrost));
            sb.Append("rainFrostSeconds=").AppendLine(Text(WeatherState.RainFrostSeconds));
            sb.Append("rainFrostHold=").AppendLine(Text(WeatherState.RainFrostHold));
            sb.Append("rainVisor=").AppendLine(WeatherState.RainVisor ? "1" : "0");
            sb.Append("visorDirt=").AppendLine(WeatherState.VisorDirt ?? "");
            sb.Append("visorFocusBlur=").AppendLine(Text(WeatherState.VisorFocus));
            sb.Append("visorShake=").AppendLine(Text(WeatherState.VisorShake));
            sb.Append("visorFringe=").AppendLine(Text(WeatherState.VisorFringe));
            sb.Append("visorGrime=").AppendLine(Text(WeatherState.VisorGrime));
            sb.Append("visorGlare=").AppendLine(Text(WeatherState.VisorGlare));
            sb.Append("visorBreathAuto=").AppendLine(WeatherState.VisorBreathAuto ? "1" : "0");
            sb.Append("visorBreathSpread=").AppendLine(Text(WeatherState.VisorBreathSpread));
            sb.Append("wetShineFar=").AppendLine(Text(WeatherState.WetShineFar));
            sb.Append("puddleSize=").AppendLine(Text(WeatherState.PuddleSize));
            sb.Append("puddleCover=").AppendLine(Text(WeatherState.PuddleCover));
            sb.Append("wetSheen=").AppendLine(Text(WeatherState.WetSheen));
            sb.Append("skyMirrorDull=").AppendLine(Text(WeatherState.SkyMirrorDull));
            sb.Append("puddles=").AppendLine(Text(WeatherState.Puddles));
            sb.Append("skyLight=").AppendLine(Text(WeatherState.SkyLight));
            sb.Append("skyMirror=").AppendLine(Text(WeatherState.SkyMirror));
            sb.Append("skyMirrorSharp=").AppendLine(Text(WeatherState.SkyMirrorSharp));
            sb.Append("skyLightIndoors=").AppendLine(Text(WeatherState.SkyLightIndoors));
            sb.Append("skyLightKeeps=").AppendLine(Text(WeatherState.SkyLightKeeps));
            sb.Append("rainStreakGrow=").AppendLine(Text(WeatherState.RainStreakGrow));
            sb.Append("rainStreakFar=").AppendLine(Text(WeatherState.RainStreakFar));
            sb.Append("visorBreath=").AppendLine(Text(WeatherState.VisorBreath));
            sb.Append("visorFrame=").AppendLine(Text(WeatherState.VisorFrame));
            sb.Append("rainVisorBob=").AppendLine(Text(WeatherState.RainVisorBob));
            sb.Append("rainVisorScale=").AppendLine(Text(WeatherState.RainVisorScale));
            sb.Append("rainVisorBend=").AppendLine(Text(WeatherState.RainVisorBend));
            sb.Append("rainVisorAmount=").AppendLine(Text(WeatherState.RainVisorAmount));
            sb.Append("rainGlint=").AppendLine(Text(WeatherState.RainGlint));
            sb.Append("roofShelter=").AppendLine(WeatherState.RoofShelter ? "1" : "0");
            sb.Append("rainLee=").AppendLine(Text(WeatherState.RainLee));
            sb.Append("skyModel=").AppendLine(WeatherState.SkyModel ? "1" : "0");
            sb.Append("hideStock=").AppendLine(WeatherState.HideStock ? "1" : "0");
            sb.Append("typeAuto=").AppendLine(WeatherState.TypeAuto ? "1" : "0");
            sb.Append("intensityAuto=").AppendLine(WeatherState.IntensityAuto ? "1" : "0");
            sb.Append("buildAuto=").AppendLine(WeatherState.BuildAuto ? "1" : "0");
            sb.Append("fadeAuto=").AppendLine(WeatherState.FadeAuto ? "1" : "0");
            sb.Append("lightning=").AppendLine(Text(WeatherState.Lightning));
            sb.Append("lightningColour=").AppendLine(Text(WeatherState.LightningColour));
            sb.Append("lightningGround=").AppendLine(Text(WeatherState.LightningGround));
            sb.Append("lightningReach=").AppendLine(Text(WeatherState.LightningReach));
            sb.Append("lightningLength=").AppendLine(Text(WeatherState.LightningLength));
            sb.Append("lightningAcross=").AppendLine(Text(WeatherState.LightningAcross));
            sb.Append("lightningBolts=").AppendLine(Text(WeatherState.LightningBolts));
            sb.Append("lightningLight=").AppendLine(Text(WeatherState.LightningLight));
            sb.Append("windHighGround=").AppendLine(Text(WeatherState.WindHighGround));
            sb.Append("keepCloudOff=").AppendLine(WeatherState.KeepCloudOff ? "1" : "0");
            sb.Append("keepSolidOff=").AppendLine(WeatherState.KeepSolidOff ? "1" : "0");
            sb.Append("keepAirOff=").AppendLine(WeatherState.KeepAirOff ? "1" : "0");
            sb.Append("keepByMotion=").AppendLine(WeatherState.KeepByMotion ? "1" : "0");
            sb.Append("keepCutOnly=").AppendLine(WeatherState.KeepCutOnly ? "1" : "0");
            sb.Append("skyBeforeGlass=").AppendLine(WeatherState.SkyBeforeGlass ? "1" : "0");
            sb.Append("runWhilePaused=").AppendLine(WeatherState.RunWhilePaused ? "1" : "0");
            sb.Append("thunderMade=").AppendLine(WeatherState.ThunderMade ? "1" : "0");
            sb.Append("thunderHeadphones=").AppendLine(WeatherState.ThunderHeadphones ? "1" : "0");
            sb.Append("thunderCrack=").AppendLine(Text(WeatherState.ThunderCrack));
            sb.Append("thunderPeals=").AppendLine(Text(WeatherState.ThunderPeals));
            sb.Append("thunderWidth=").AppendLine(Text(WeatherState.ThunderWidth));
            sb.Append("thunderVolume=").AppendLine(Text(WeatherState.ThunderVolume));
            sb.Append("airStepsFar=").AppendLine(Text(WeatherState.AirStepsFar));
            sb.Append("rainVolume=").AppendLine(Text(WeatherState.RainVolume));
            sb.Append("windVolume=").AppendLine(Text(WeatherState.WindVolume));
            sb.Append("gustiness=").AppendLine(Text(WeatherState.Gustiness));
            sb.Append("grassBend=").AppendLine(Text(WeatherState.GrassBend));
            sb.Append("dailyHeating=").AppendLine(Text(WeatherState.DailyHeating));
            sb.Append("skySpeed=").AppendLine(Text(WeatherState.SkySpeed));
            sb.Append("skySystems=").AppendLine(Text(WeatherState.SkySystems));
            sb.Append("skyShow=").AppendLine(WeatherState.SkyShow.ToString(CultureInfo.InvariantCulture));
            sb.Append("skyHeightGround=").AppendLine(Text(WeatherState.SkyHeight));
            sb.Append("skyDrive=").AppendLine(WeatherState.SkyDrive ? "1" : "0");
            sb.Append("cloudLight=").AppendLine(Text(WeatherState.SkyBright));
            sb.Append("skyDensity=").AppendLine(Text(WeatherState.SkyOpacity));
            sb.Append("skyDepth=").AppendLine(Text(WeatherState.SkyDepth));
            sb.Append("skySteps=").AppendLine(Text(WeatherState.SkySteps));
            sb.Append("cloudGroundShadow=").AppendLine(Text(WeatherState.CloudGroundShadow));
            sb.Append("cloudRays=").AppendLine(Text(WeatherState.CloudRays));
            sb.Append("ownAir=").AppendLine(WeatherState.OwnAir ? "1" : "0");
            sb.Append("tintGameSun=").AppendLine(WeatherState.TintGameSun ? "1" : "0");
            sb.Append("airLight=").AppendLine(Text(WeatherState.AirBright));
            sb.Append("airMist=").AppendLine(Text(WeatherState.AirMist));
            sb.Append("airDepth=").AppendLine(Text(WeatherState.AirDepth));
            sb.Append("airHorizon=").AppendLine(Text(WeatherState.AirHorizon));
            sb.Append("baseFollow=").AppendLine(Text(WeatherState.BaseFollow));
            sb.Append("airMistHeight=").AppendLine(Text(WeatherState.AirMistHeight));
            sb.Append("airMistSharp=").AppendLine(Text(WeatherState.AirMistSharp));
            sb.Append("airMistContrast=").AppendLine(Text(WeatherState.AirMistContrast));
            sb.Append("airMistPatchy=").AppendLine(Text(WeatherState.AirMistPatchy));
            sb.Append("cloudSunShadow=").AppendLine(WeatherState.CloudSunShadow ? "1" : "0");
            sb.Append("lightVolume=").AppendLine(WeatherState.LightVolume ? "1" : "0");
            sb.Append("groundShadowFromVolume=").AppendLine(WeatherState.GroundShadowFromVolume ? "1" : "0");
            sb.Append("trustKeptStill=").AppendLine(WeatherState.TrustKeptStill ? "1" : "0");
            sb.Append("steadyJoin=").AppendLine(WeatherState.SteadyJoin ? "1" : "0");
            sb.Append("outlineSoftness=").AppendLine(Text(WeatherState.OutlineSoftness));
            sb.Append("outlineSharpness=").AppendLine(Text(WeatherState.OutlineSharpness));
            sb.Append("smoothThinOutlines=").AppendLine(WeatherState.SmoothThinOutlines ? "1" : "0");
            sb.Append("smoothOutlines=").AppendLine(WeatherState.SmoothOutlines ? "1" : "0");
            sb.Append("pixelShare=").AppendLine(Text(WeatherState.PixelShare));
            sb.Append("skipClearAir=").AppendLine(WeatherState.SkipClearAir ? "1" : "0");
            sb.Append("detailBySteps=").AppendLine(Text(WeatherState.DetailBySteps));
            sb.Append("exactPixels=").AppendLine(WeatherState.ExactPixels ? "1" : "0");
            sb.Append("airGrid=").AppendLine(WeatherState.AirGrid ? "1" : "0");
            sb.Append("airGridWide=").AppendLine(Text(WeatherState.AirGridWide));
            sb.Append("airGridSheets=").AppendLine(Text(WeatherState.AirGridSheets));
            sb.Append("lightVolSide=").AppendLine(Text(WeatherState.LightVolSide));
            sb.Append("lightVolLevels=").AppendLine(Text(WeatherState.LightVolLevels));
            sb.Append("lightVolFrames=").AppendLine(Text(WeatherState.LightVolFrames));
            sb.Append("cloudOvercast=").AppendLine(Text(WeatherState.CloudOvercast));
            sb.Append("cloudHaze=").AppendLine(Text(WeatherState.CloudHaze));
            sb.Append("sunsetDepth=").AppendLine(Text(WeatherState.CloudSunset));
            sb.Append("sunsetWorld=").AppendLine(Text(WeatherState.SunsetWorld));
            sb.Append("cloudSharp=").AppendLine(Text(WeatherState.CloudSharp));
            sb.Append("cloudScale=").AppendLine(Text(WeatherState.CloudScale));
            sb.Append("cloudFrames=").AppendLine(Text(WeatherState.CloudFrames));
            sb.Append("shape1Size=").AppendLine(Text(WeatherState.Shape1Size));
            sb.Append("shape1Strength=").AppendLine(Text(WeatherState.Shape1Strength));
            sb.Append("shape2Size=").AppendLine(Text(WeatherState.Shape2Size));
            sb.Append("shape2Strength=").AppendLine(Text(WeatherState.Shape2Strength));
            sb.Append("shape3Size=").AppendLine(Text(WeatherState.Shape3Size));
            sb.Append("shape3Strength=").AppendLine(Text(WeatherState.Shape3Strength));
            sb.Append("shape4Size=").AppendLine(Text(WeatherState.Shape4Size));
            sb.Append("shape4Strength=").AppendLine(Text(WeatherState.Shape4Strength));
            sb.Append("cloudCover=").AppendLine(Text(WeatherState.CloudCover));
            sb.Append("topSize=").AppendLine(Text(WeatherState.TopSize));
            sb.Append("topErosion=").AppendLine(Text(WeatherState.TopErosion));
            sb.Append("cloudAmbientColour=").AppendLine(Text(WeatherState.CloudAmbientColour));
            sb.Append("driveRising=").AppendLine(Text(WeatherState.DriveRising));
            sb.Append("driveDry=").AppendLine(Text(WeatherState.DriveDry));
            sb.Append("driveWind=").AppendLine(Text(WeatherState.DriveWind));
            sb.Append("cellSpacing=").AppendLine(Text(WeatherState.CellSpacing));
            sb.Append("cellWidth=").AppendLine(Text(WeatherState.CellWidth));
            sb.Append("cellVariety=").AppendLine(Text(WeatherState.CellVariety));
            sb.Append("cellTurrets=").AppendLine(Text(WeatherState.CellTurrets));
            sb.Append("cellHighGround=").AppendLine(Text(WeatherState.CellHighGround));
            sb.Append("cellDrift=").AppendLine(Text(WeatherState.CellDrift));
            sb.Append("cellLean=").AppendLine(Text(WeatherState.CellLean));
            sb.Append("topPuff=").AppendLine(Text(WeatherState.TopPuff));
            sb.Append("cloudShallow=").AppendLine(Text(WeatherState.CloudShallow));
            sb.Append("liftRise=").AppendLine(Text(WeatherState.CloudRise));
            sb.Append("shape1Reach=").AppendLine(Text(WeatherState.Shape1Reach));
            sb.Append("shape2Reach=").AppendLine(Text(WeatherState.Shape2Reach));
            sb.Append("shape3Reach=").AppendLine(Text(WeatherState.Shape3Reach));
            sb.Append("shape4Reach=").AppendLine(Text(WeatherState.Shape4Reach));
            sb.Append("shape3Kind=").AppendLine(WeatherState.Shape3Kind.ToString(CultureInfo.InvariantCulture));
            sb.Append("shape4Kind=").AppendLine(WeatherState.Shape4Kind.ToString(CultureInfo.InvariantCulture));
            sb.Append("shape1Round=").AppendLine(Text(WeatherState.Shape1Round));
            sb.Append("shape2Round=").AppendLine(Text(WeatherState.Shape2Round));
            sb.Append("stepNear=").AppendLine(Text(WeatherState.StepNear));
            sb.Append("stepFar=").AppendLine(Text(WeatherState.StepFar));
            sb.Append("stepFarAt=").AppendLine(Text(WeatherState.StepFarAt));
            sb.Append("convectionSize=").AppendLine(Text(WeatherState.ConvectionSize));
            sb.Append("towerEdgeRise=").AppendLine(Text(WeatherState.TowerEdgeRise));
            sb.Append("precipDensity=").AppendLine(Text(WeatherState.PrecipDensity));
            sb.Append("precipSharp=").AppendLine(Text(WeatherState.PrecipSharp));
            sb.Append("precipRipple=").AppendLine(Text(WeatherState.PrecipRipple));
            sb.Append("rainStreakBend=").AppendLine(Text(WeatherState.RainStreakBend));
            sb.Append("rainStreakLength=").AppendLine(Text(WeatherState.RainStreakLength));
            sb.Append("rainStreakSpeed=").AppendLine(Text(WeatherState.RainStreakSpeed));
            sb.Append("rainStreakWidth=").AppendLine(Text(WeatherState.RainStreakWidth));
            sb.Append("rainStreakShow=").AppendLine(Text(WeatherState.RainStreakShow));
            sb.Append("rainStreaksAuto=").AppendLine(WeatherState.RainStreaksAuto ? "1" : "0");
            sb.Append("rainStreaks=").AppendLine(Text(WeatherState.RainStreaks));
            sb.Append("rainStreakLamp=").AppendLine(Text(WeatherState.RainStreakLamp));
            sb.Append("rainStreakLight=").AppendLine(Text(WeatherState.RainStreakLight));
            sb.Append("snowFlakes=").AppendLine(Text(WeatherState.SnowFlakes));
            sb.Append("snowDrift=").AppendLine(Text(WeatherState.SnowDrift));
            sb.Append("snowDriftHeight=").AppendLine(Text(WeatherState.SnowDriftHeight));
            sb.Append("snowPaintFar=").AppendLine(Text(WeatherState.SnowPaintFar));
            sb.Append("snowPaintFade=").AppendLine(Text(WeatherState.SnowPaintFade));
            sb.Append("snowBright=").AppendLine(Text(WeatherState.SnowBright));
            sb.Append("snowDriftBright=").AppendLine(Text(WeatherState.SnowDriftBright));
            sb.Append("snowDriftWhite=").AppendLine(Text(WeatherState.SnowDriftWhite));
            sb.Append("snowDriftLikely=").AppendLine(Text(WeatherState.SnowDriftLikely));
            sb.Append("snowDriftFar=").AppendLine(Text(WeatherState.SnowDriftFar));
            sb.Append("snowDriftWind=").AppendLine(Text(WeatherState.SnowDriftWind));
            sb.Append("farRedden=").AppendLine(Text(WeatherState.FarRedden));
            sb.Append("snowFlakeSize=").AppendLine(Text(WeatherState.SnowFlakeSize));
            sb.Append("snowFlakeGrow=").AppendLine(Text(WeatherState.SnowFlakeGrow));
            sb.Append("snowFlakeFar=").AppendLine(Text(WeatherState.SnowFlakeFar));
            sb.Append("snowFlakeSpeed=").AppendLine(Text(WeatherState.SnowFlakeSpeed));
            sb.Append("snowFlakeShow=").AppendLine(Text(WeatherState.SnowFlakeShow));
            sb.Append("snowFlakeLamp=").AppendLine(Text(WeatherState.SnowFlakeLamp));
            sb.Append("snowSharp=").AppendLine(Text(WeatherState.SnowSharp));
            sb.Append("snowDetail=").AppendLine(Text(WeatherState.SnowDetail));
            sb.Append("snowRipple=").AppendLine(Text(WeatherState.SnowRipple));
            sb.Append("snowFallSpeed=").AppendLine(Text(WeatherState.SnowFallSpeed));
            sb.Append("snowDensity=").AppendLine(Text(WeatherState.SnowDensity));
            sb.Append("iceOpacity=").AppendLine(Text(WeatherState.IceOpacity));
            sb.Append("iceDistortion=").AppendLine(Text(WeatherState.IceDistortion));
            sb.Append("iceCrystal=").AppendLine(Text(WeatherState.IceCrystal));
            sb.Append("icePatches=").AppendLine(Text(WeatherState.IcePatches));
            sb.Append("iceKind=").AppendLine(WeatherState.IceKind.ToString(CultureInfo.InvariantCulture));
            sb.Append("visorSnow=").AppendLine(Text(WeatherState.VisorSnow));
            sb.Append("visorSnowDeep=").AppendLine(Text(WeatherState.VisorSnowDeep));
            sb.Append("visorSnowSize=").AppendLine(Text(WeatherState.VisorSnowSize));
            sb.Append("visorSnowSharp=").AppendLine(Text(WeatherState.VisorSnowSharp));
            sb.Append("visorSnowMelt=").AppendLine(Text(WeatherState.VisorSnowMelt));
            sb.Append("visorIce=").AppendLine(Text(WeatherState.VisorIce));
            sb.Append("visorIceSeconds=").AppendLine(Text(WeatherState.VisorIceSeconds));
            sb.Append("rainSoften=").AppendLine(Text(WeatherState.RainSoften));
            sb.Append("precipDetail=").AppendLine(Text(WeatherState.PrecipDetail));
            sb.Append("precipSlantAuto=").AppendLine(WeatherState.PrecipSlantAuto ? "1" : "0");
            sb.Append("precipSlant=").AppendLine(Text(WeatherState.PrecipSlant));
            sb.Append("towerEdge2Far=").AppendLine(Text(WeatherState.TowerEdge2Far));
            sb.Append("anvilStream=").AppendLine(Text(WeatherState.AnvilStream));
            sb.Append("ceilingNeeds=").AppendLine(Text(WeatherState.CeilingNeeds));
            sb.Append("cellLife=").AppendLine(Text(WeatherState.CellLife));
            sb.Append("convectionAmount=").AppendLine(Text(WeatherState.ConvectionAmount));
            sb.Append("towerEdgeSize=").AppendLine(Text(WeatherState.TowerEdgeSize));
            sb.Append("towerEdgeStrength=").AppendLine(Text(WeatherState.TowerEdgeStrength));
            sb.Append("towerEdgeReach=").AppendLine(Text(WeatherState.TowerEdgeReach));
            sb.Append("towerEdgeKind=").AppendLine(WeatherState.TowerEdgeKind.ToString(CultureInfo.InvariantCulture));
            sb.Append("towerEdge2Size=").AppendLine(Text(WeatherState.TowerEdge2Size));
            sb.Append("towerEdge2Strength=").AppendLine(Text(WeatherState.TowerEdge2Strength));
            sb.Append("towerEdge2Reach=").AppendLine(Text(WeatherState.TowerEdge2Reach));
            sb.Append("towerEdge2Kind=").AppendLine(WeatherState.TowerEdge2Kind.ToString(CultureInfo.InvariantCulture));
            sb.Append("starFade=").AppendLine(WeatherState.StarFade ? "1" : "0");
            sb.Append("cloudSwirl=").AppendLine(Text(WeatherState.CloudSwirl));
            sb.Append("cloudDrift=").AppendLine(Text(WeatherState.CloudDrift));
            sb.Append("lightAllRound=").AppendLine(Text(WeatherState.CloudUnderlight));
            sb.Append("rainGlassOnly=").AppendLine(WeatherState.RainGlassOnly ? "1" : "0");
            sb.Append("vanillaIndoors=").AppendLine(WeatherState.VanillaIndoors ? "1" : "0");
            sb.Append("menuGroup=").AppendLine(WsMenu.SavedGroup.ToString(CultureInfo.InvariantCulture));
            sb.Append("menuSurfaceKind=").AppendLine(WsMenu.SavedSurfaceKind.ToString(CultureInfo.InvariantCulture));
            sb.Append("menuPrecipKind=").AppendLine(WsMenu.SavedKind.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < 6; i++)
                sb.Append("menuScroll").Append(i).Append('=').AppendLine(Text(WsMenu.GetSavedScroll(i)));
            sb.Append("shelter=").AppendLine(WeatherState.ShelterEnabled ? "1" : "0");
            sb.Append("terrain=").AppendLine(WeatherState.TerrainEnabled ? "1" : "0");
            sb.Append("debug=").AppendLine(WeatherState.DebugView ? "1" : "0");
            return sb.ToString();
        }

        private static string Text(float value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static float Clamp(string text, float fallback, float min, float max)
        {
            float value = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : fallback;
            return MathHelper.Clamp(value, min, max);
        }
    }
}
