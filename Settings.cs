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
