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
    ///
    /// What the settings are (their names in the file, their ranges, the fields that hold them) is one table, in
    /// SettingsTable.cs. Reading and writing here go through it line by line.
    /// </summary>
    internal static partial class Settings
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

                ApplyLines(File.ReadAllLines(FilePath), false);

                // Settings saved before snow had its own: snow was going by the rain's, so whatever the rain's are now is what
                // the snow has been looking like. It keeps that, as its own, and the rain's can be put back without touching it.
                if (!_snowHasItsOwn)
                {
                    WeatherState.SnowFlakes = Math.Min(WeatherState.RainStreaks * 1.5f, 40f);      // (snow used to be given half as many again as the rain's setting said)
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

                AfterReading();

                // Until 2026-12-14 an error in one of these three parts switched its setting off, and the file kept it off
                // from then on. The file cannot say whether the owner or an error did it, so it is left as it is and said
                // here. (Now an error stops the part and leaves the setting alone: see Faults.cs.)
                if (!WeatherState.SkyModel || !WeatherState.LightVolume || !WeatherState.AirGrid)
                    Plugin.Log("Settings: switched off in the settings file:" + (WeatherState.SkyModel ? "" : " Weather model;") + (WeatherState.LightVolume ? "" : " Shared light volume;")
                        + (WeatherState.AirGrid ? "" : " Air grid;") + " an earlier build switched these off by itself after an error. If that was not your choice, switch them on again in the menu.");

                _lastWritten = Serialize();
                _checkedValues = false;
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
            var sb = new StringBuilder();
            foreach (SettingDef def in Table)
                if (def.Saved && !def.MenuState)
                    sb.Append(def.Key).Append('=').Append(Written(def)).Append('\n');

            return sb.ToString();
        }

        /// <summary>Puts back settings taken with Snapshot (or read from a preset). Where the menu was left is not touched.</summary>
        public static void Restore(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            ApplyLines(text.Split('\n'), true);
            AfterReading();
        }

        private static void ApplyLines(string[] lines, bool preset)
        {
            var edges = new HashSet<string>(StringComparer.Ordinal);
            var small = new Dictionary<int, float>();
            float? oldRidgeKm = null;
            bool hasPlumeKm = false;
            foreach (string line in lines)
            {
                int split = line.IndexOf('=');
                if (split <= 0 || (preset && line.StartsWith("menu", StringComparison.Ordinal)))
                    continue;

                string key = line.Substring(0, split).Trim();
                try
                {
                    if (key == "ridgeSnowRange")
                    {
                        oldRidgeKm = Clamp(line.Substring(split + 1), 0f, 0f, 2400f) / 1000f;
                        continue;
                    }
                    if (key == "horizonPlumeKm") hasPlumeKm = true;
                    int looks = CloudLooks.SmallOf(key);
                    if (looks >= 0)
                    {
                        small[looks] = Clamp(line.Substring(split + 1), 1f, 0f, 3f);
                        continue;
                    }
                    // (A name with an old meaning, where the same file has the setting under its new name too: the new one stands.)
                    if (ByWas.TryGetValue(key, out SettingDef renamed) && HasLine(lines, renamed.Key))
                        continue;
                    Apply(key, line.Substring(split + 1).Trim());
                    if (key.StartsWith("wxEdge", StringComparison.Ordinal))
                        edges.Add(key);
                }
                catch when (preset)
                {
                }
            }

            // A file or preset with either former range keeps its longest enabled reach.
            if (oldRidgeKm.HasValue)
                WeatherState.HorizonPlumeKm = Math.Max(hasPlumeKm ? WeatherState.HorizonPlumeKm : 0f, oldRidgeKm.Value);

            // The old Ice sliders now edit cirrus. Seed missing controls from the
            // same file only, after parsing so an explicit key always wins.
            for (int i = 0; i <= CloudLooks.Own; i++)
            {
                string suffix = CloudLooks.SetKey(CloudLooks.Cirrus, i);
                string ice = "wxEdgeIce" + suffix;
                if (!edges.Contains(ice))
                    continue;
                float value = ByKey[ice].GetNumber();
                if (!edges.Contains("wxEdgeAnvil" + suffix))
                {
                    ByKey["wxEdgeAnvil" + suffix].SetNumber(value);
                    edges.Add("wxEdgeAnvil" + suffix);
                }
                if (i < 3 && !edges.Contains("wxEdgeCrown" + suffix))
                {
                    ByKey["wxEdgeCrown" + suffix].SetNumber(value);
                    edges.Add("wxEdgeCrown" + suffix);
                }
            }

            // Before 23 December 2026 there were no types to choose, Strength and Size moved a look's two noises together, and "Small" was the
            // fine one's reach. A file or preset from then keeps its look: the types as built, and the fine noise's numbers worked out from those.
            for (int k = 0; k < CloudLooks.Looks; k++)
            {
                string name = "wxEdge" + CloudLooks.Keys[k];
                if (edges.Contains(name + "Strength"))
                    CloudLooks.Unsaid(k, key => edges.Contains(name + key));
                if (!CloudLooks.HasNoise(k, CloudLooks.Fine) || edges.Contains(name + "FineStrength") || edges.Contains(name + "FineSize") || edges.Contains(name + "FineBite"))
                    continue;
                bool had = small.TryGetValue(k, out float reach);
                if (had || edges.Contains(name + "Strength") || edges.Contains(name + "Size"))
                    CloudLooks.FromBefore(k, had ? reach : 1f);
            }
        }

        private static bool HasLine(string[] lines, string key)
        {
            foreach (string line in lines)
            {
                int split = line.IndexOf('=');
                if (split > 0 && line.Substring(0, split).Trim() == key)
                    return true;
            }

            return false;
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
                // Poll the actual values, including changes made outside the menu. Only
                // format the file when something changed, using the same captured values.
                bool changed = !_checkedValues || _lastWritten == null;
                _checkedValues = false; // any failure must retry, including a failed disk flush
                if (_values == null) _values = new SavedValue[Table.Count];
                for (int i = 0; i < Table.Count; i++)
                {
                    SettingDef def = Table[i];
                    if (!def.Saved) continue;
                    var next = new SavedValue(def);
                    if (!changed && !next.Same(_values[i])) changed = true;
                    _values[i] = next;
                }
                if (changed)
                {
                    string text = WriteValues(_values);
                    if (text != _lastWritten)
                    {
                        Directory.CreateDirectory(ShaderInstaller.DataDir);
                        Put(text);
                        _lastWritten = text;
                    }
                }
                _checkedValues = true;
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not write settings: " + ex.Message);
            }
        }

        // Written whole beside the old file and onto the disk, and only then put in its place. If the PC goes down in the middle of it
        // the settings are as they were a second before, and not an empty file. (It takes some three thousandths of a second.)
        private static void Put(string text)
        {
            // (If this fails, with the disc full for instance, the old one stands.)
            string beside = FilePath + ".tmp";
            byte[] bytes = new UTF8Encoding(false).GetBytes(text);
            using (var to = new FileStream(beside, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                to.Write(bytes, 0, bytes.Length);
                to.Flush(true);
            }

            try
            {
                if (File.Exists(FilePath))
                    File.Replace(beside, FilePath, null);
                else
                    File.Move(beside, FilePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // (Somebody has the old one open, and it cannot be put away: it is written over, as it always was.)
                File.WriteAllText(FilePath, text);
            }
        }

        /// <summary>
        /// Takes one line of a settings file: the setting of that name is given the value. A name the table does not
        /// have is passed over, and so is a value that cannot be read (the setting stays as it is, or for a choice
        /// goes to the first of its list). The offline tools call this by name, so its name and shape are kept.
        /// </summary>
        private static void Apply(string key, string value)
        {
            // (A name earlier builds wrote for a number that meant something else: worked over into what the setting means now. SettingsTable.cs, ByWas.)
            if (key != null && ByWas.TryGetValue(key, out SettingDef was))
            {
                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float old) && !float.IsNaN(old))
                {
                    float now = MathHelper.Clamp(was.WasThen(MathHelper.Clamp(old, was.Min, was.Max)), was.Min, was.Max);
                    if (now != old)
                        Plugin.Log("Settings: " + key + "=" + Text(old) + " is read as " + was.Key + "=" + Text(now) + ": the setting's meaning has changed, and this keeps its look.");
                    was.SetNumber(now);
                    was.AfterRead?.Invoke();
                }

                return;
            }

            if (key == null || !ByKey.TryGetValue(key, out SettingDef def))
                return;

            switch (def.Kind)
            {
                case SettingKind.Number:
                    def.SetNumber(Clamp(value, def.FixedFallback ? def.Fallback : def.GetNumber(), def.Min, def.Max));
                    break;
                case SettingKind.Switch:
                    def.SetSwitch(value == "1");
                    break;
                case SettingKind.Whole:
                    def.SetWhole((int)Clamp(value, def.Fallback, def.Min, def.Max));
                    break;
                case SettingKind.Words:
                    def.SetWords(value);
                    break;
                case SettingKind.Material:
                    def.SetWhole(Materials.Named(value).Number);
                    break;
            }

            def.AfterRead?.Invoke();
        }

        /// <summary>The whole settings file as text: a line for each saved setting, in the table's order.</summary>
        private static string Serialize() => WriteValues(null);

        private static string WriteValues(SavedValue[] values)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Table.Count; i++)
            {
                SettingDef def = Table[i];
                if (def.Saved)
                    sb.Append(def.Key).Append('=').AppendLine(values == null ? Written(def) : values[i].Format(def.Kind));
            }
            return sb.ToString();
        }

        private static bool _checkedValues;
        private static SavedValue[] _values;

        // All saved fields are a number, a whole value or text. Use the same
        // getters and formatting for presets, the normal save and the idle check.
        private readonly struct SavedValue
        {
            private readonly float _number;
            private readonly int _whole;
            private readonly string _words;

            public SavedValue(SettingDef def) : this()
            {
                switch (def.Kind)
                {
                    case SettingKind.Number: _number = (def.WriteNumber ?? def.GetNumber)(); break;
                    case SettingKind.Switch: _whole = def.GetSwitch() ? 1 : 0; break;
                    case SettingKind.Whole:
                    case SettingKind.Material: _whole = def.GetWhole(); break;
                    default: _words = def.GetWords() ?? ""; break;
                }
            }

            public bool Same(in SavedValue other) =>
                // Signed zero can produce different text on some runtimes; compare without allocating.
                BitConverter.DoubleToInt64Bits(_number) == BitConverter.DoubleToInt64Bits(other._number)
                && _whole == other._whole && _words == other._words;

            public string Format(SettingKind kind)
            {
                switch (kind)
                {
                    case SettingKind.Number: return Text(_number);
                    case SettingKind.Switch: return _whole != 0 ? "1" : "0";
                    case SettingKind.Whole: return _whole.ToString(CultureInfo.InvariantCulture);
                    case SettingKind.Material: return Materials.Of(_whole).Key;
                    default: return _words;
                }
            }
        }

        private static string Written(SettingDef def) => new SavedValue(def).Format(def.Kind);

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
