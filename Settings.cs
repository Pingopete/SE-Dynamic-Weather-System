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
                case "rainVisorBend": WeatherState.RainVisorBend = Clamp(value, WeatherState.RainVisorBend, 0f, 20f); break;
                case "rainVisorAmount": WeatherState.RainVisorAmount = Clamp(value, WeatherState.RainVisorAmount, 0f, 5f); break;
                case "rainGlassOnly": WeatherState.RainGlassOnly = value == "1"; break;
                case "vanillaIndoors": WeatherState.VanillaIndoors = value == "1"; break;
                case "menuGroup": WsMenu.SavedGroup = (int)Clamp(value, 0f, 0f, 2f); break;
                case "menuScroll0": WsMenu.SetSavedScroll(0, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll1": WsMenu.SetSavedScroll(1, Clamp(value, 0f, 0f, 100f)); break;
                case "menuScroll2": WsMenu.SetSavedScroll(2, Clamp(value, 0f, 0f, 100f)); break;
                case "shelter": WeatherState.ShelterEnabled = value == "1"; break;
                case "terrain": WeatherState.TerrainEnabled = value == "1"; break;
                case "debug": WeatherState.DebugView = value == "1"; break;
            }
        }

        private static string Serialize()
        {
            var sb = new StringBuilder();
            sb.Append("intensity=").AppendLine(Text(WeatherState.Intensity));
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
            sb.Append("rainVisorBend=").AppendLine(Text(WeatherState.RainVisorBend));
            sb.Append("rainVisorAmount=").AppendLine(Text(WeatherState.RainVisorAmount));
            sb.Append("rainGlassOnly=").AppendLine(WeatherState.RainGlassOnly ? "1" : "0");
            sb.Append("vanillaIndoors=").AppendLine(WeatherState.VanillaIndoors ? "1" : "0");
            sb.Append("menuGroup=").AppendLine(WsMenu.SavedGroup.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < 3; i++)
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
