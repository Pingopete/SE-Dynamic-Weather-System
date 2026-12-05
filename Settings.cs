using System;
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

                _lastWritten = Serialize();
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not read settings: " + ex.Message);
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
                case "visorFringe": WeatherState.VisorFringe = Clamp(value, WeatherState.VisorFringe, 0f, 3f); break;
                case "visorGrime": WeatherState.VisorGrime = Clamp(value, WeatherState.VisorGrime, 0f, 2f); break;
                case "visorGlare": WeatherState.VisorGlare = Clamp(value, WeatherState.VisorGlare, 0f, 3f); break;
                case "visorBreath": WeatherState.VisorBreath = Clamp(value, WeatherState.VisorBreath, 0f, 2f); break;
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
                case "skySpeed": WeatherState.SkySpeed = Clamp(value, WeatherState.SkySpeed, 0f, 5000f); break;
                case "skySystems": WeatherState.SkySystems = Clamp(value, WeatherState.SkySystems, 0f, 24f); break;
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
                case "cloudOvercast": WeatherState.CloudOvercast = Clamp(value, WeatherState.CloudOvercast, 0f, 1f); break;
                case "cloudHaze": WeatherState.CloudHaze = Clamp(value, WeatherState.CloudHaze, 0f, 8f); break;
                case "sunsetDepth": WeatherState.CloudSunset = Clamp(value, WeatherState.CloudSunset, 0f, 4f); break;       // (cloudSunset and cloudUnderlight were for the old sums: left unread)
                case "sunsetWorld": WeatherState.SunsetWorld = Clamp(value, WeatherState.SunsetWorld, 0.01f, 4f); break;
                case "cloudSharp": WeatherState.CloudSharp = Clamp(value, WeatherState.CloudSharp, 1f, 16f); break;
                case "cloudScale": WeatherState.CloudScale = Clamp(value, WeatherState.CloudScale, 1f, 4f); break;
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
                case "stepGrow": WeatherState.StepGrow = Clamp(value, WeatherState.StepGrow, 0.05f, 30f); break;
                case "convectionSize": WeatherState.ConvectionSize = Clamp(value, WeatherState.ConvectionSize, 200f, 20000f); break;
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
                case "menuGroup": WsMenu.SavedGroup = (int)Clamp(value, 0f, 0f, 3f); break;
                case "menuScroll0": WsMenu.SetSavedScroll(0, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll1": WsMenu.SetSavedScroll(1, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll2": WsMenu.SetSavedScroll(2, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll3": WsMenu.SetSavedScroll(3, Clamp(value, 0f, 0f, 100f)); break;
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
            sb.Append("visorFringe=").AppendLine(Text(WeatherState.VisorFringe));
            sb.Append("visorGrime=").AppendLine(Text(WeatherState.VisorGrime));
            sb.Append("visorGlare=").AppendLine(Text(WeatherState.VisorGlare));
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
            sb.Append("stepGrow=").AppendLine(Text(WeatherState.StepGrow));
            sb.Append("convectionSize=").AppendLine(Text(WeatherState.ConvectionSize));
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
            for (int i = 0; i < 4; i++)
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
