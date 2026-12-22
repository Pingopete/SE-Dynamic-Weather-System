using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.Direct3D;

namespace WeatherSurfaces
{
    /// <summary>
    /// The list of the game's shaders as this player's game really asks for them: which file, of which kind, with which
    /// defines. Every request the game makes of its compiler passes ShaderMemo's patch, and is noted here; the list is
    /// kept in the plugin's folder (GameShaders.txt) and grows over the sessions.
    ///
    /// It is what tools\prep-game-shaders.ps1 (ShaderPrep) builds from when the plugin is built, so that the game finds
    /// its shaders already made for the new overlay. A shader that is missing from the list is built in the game as
    /// before; one that is in it wrongly costs a build nobody uses. Neither can put a wrong shader on the screen: the
    /// game's cache gives a shader back only for the very text it was made from.
    /// </summary>
    internal static class ShaderList
    {
        public const string FileName = "GameShaders.txt";
        private const int DaysKept = 45;
        private const int MostKept = 6000;

        internal sealed class Entry
        {
            public string Profile;
            public string File;         // within the game's shader folder
            public ShaderMacro[] Macros;
            public string Key;          // the line without its day
        }

        private static readonly ConcurrentDictionary<string, byte> Seen = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private static volatile bool _dirty;
        private static long _lastSave;
        private static int _saving;
        private static string _root;

        private static long Now()
        {
            return System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
        }

        private static int Today => (int)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerDay);

        /// <summary>Any thread, whenever the game asks its compiler for a shader. Never throws.</summary>
        public static void Note(string filepath, ShaderMacro[] macros, object profile)
        {
            try
            {
                if (filepath == null || profile == null)
                    return;
                string root = _root ?? (_root = Path.GetFullPath(Path.Combine(VRage.FileSystem.MyFileSystem.ShadersBasePath, "Shaders")).TrimEnd('\\') + "\\");
                string full = Path.GetFullPath(filepath);
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return;
                string key = KeyOf(profile.ToString(), full.Substring(root.Length), macros);
                if (key != null && Seen.TryAdd(key, 0))
                    _dirty = true;
            }
            catch
            {
            }
        }

        /// <summary>Game thread, every update: writes the list down now and then, when there is something new, off the game's thread.</summary>
        public static void Tick()
        {
            if (!_dirty || (Interlocked.Read(ref _lastSave) != 0 && Now() - Interlocked.Read(ref _lastSave) < 20000))
                return;
            if (Interlocked.CompareExchange(ref _saving, 1, 0) != 0)
                return;
            Interlocked.Exchange(ref _lastSave, Now());
            Task.Run(() =>
            {
                try
                {
                    Save(Path.Combine(ShaderInstaller.DataDir, FileName));
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _saving, 0);
                }
            });
        }

        /// <summary>On unload: what is new is written before this copy goes. Never throws.</summary>
        public static void Flush()
        {
            try
            {
                if (_dirty && Interlocked.CompareExchange(ref _saving, 1, 0) == 0)
                {
                    try
                    {
                        Save(Path.Combine(ShaderInstaller.DataDir, FileName));
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _saving, 0);
                    }
                }
            }
            catch
            {
            }
        }

        // The list on disc with this session's requests added, each with the day it was last asked for; those not asked for in weeks go.
        private static void Save(string path)
        {
            _dirty = false;
            int today = Today;
            var all = new Dictionary<string, int>(StringComparer.Ordinal);
            if (File.Exists(path))
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    int bar = line.IndexOf('|');
                    if (bar > 0 && int.TryParse(line.Substring(0, bar), out int day) && today - day <= DaysKept)
                        all[line.Substring(bar + 1)] = day;
                }
            }

            foreach (string key in Seen.Keys)
                all[key] = today;

            var lines = new List<KeyValuePair<string, int>>(all);
            lines.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            if (lines.Count > MostKept)
                lines.RemoveRange(MostKept, lines.Count - MostKept);

            var sb = new StringBuilder(lines.Count * 512);
            foreach (KeyValuePair<string, int> line in lines)
                sb.Append(line.Value).Append('|').Append(line.Key).Append('\n');

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string spare = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
            File.WriteAllText(spare, sb.ToString());
            try
            {
                if (File.Exists(path))
                    File.Replace(spare, path, null);
                else
                    File.Move(spare, path);
            }
            catch
            {
                File.Delete(spare);
                _dirty = true;
            }
        }

        // "profile|file|NAME=definition in base 64,NAME,..." or null if it cannot be written so. (Definitions run over several lines.)
        internal static string KeyOf(string profile, string file, ShaderMacro[] macros)
        {
            if (profile.IndexOf('|') >= 0 || file.IndexOf('|') >= 0 || file.IndexOf('\n') >= 0)
                return null;
            var sb = new StringBuilder(256);
            sb.Append(profile).Append('|').Append(file.Replace('/', '\\')).Append('|');
            if (macros != null)
            {
                for (int i = 0; i < macros.Length; i++)
                {
                    string name = macros[i].Name;
                    if (string.IsNullOrEmpty(name))
                        return null;
                    foreach (char c in name)
                    {
                        if (!(c == '_' || (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')))
                            return null;
                    }

                    if (i > 0)
                        sb.Append(',');
                    sb.Append(name);
                    if (macros[i].Definition != null)
                        sb.Append('=').Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(macros[i].Definition)));
                }
            }

            return sb.ToString();
        }

        /// <summary>Reads a list. Lines that are not as they should be are left out.</summary>
        internal static List<Entry> Read(string path)
        {
            var entries = new List<Entry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string line in File.ReadAllLines(path))
            {
                try
                {
                    string[] parts = line.Split('|');
                    if (parts.Length != 4 || !int.TryParse(parts[0], out _))
                        continue;
                    var macros = new List<ShaderMacro>();
                    if (parts[3].Length > 0)
                    {
                        foreach (string one in parts[3].Split(','))
                        {
                            int eq = one.IndexOf('=');
                            macros.Add(eq < 0 ? new ShaderMacro(one, null) : new ShaderMacro(one.Substring(0, eq), Encoding.UTF8.GetString(Convert.FromBase64String(one.Substring(eq + 1)))));
                        }
                    }

                    var entry = new Entry { Profile = parts[1], File = parts[2], Macros = macros.ToArray(), Key = parts[1] + "|" + parts[2] + "|" + parts[3] };
                    if (KeyOf(entry.Profile, entry.File, entry.Macros) == entry.Key && seen.Add(entry.Key))
                        entries.Add(entry);
                }
                catch
                {
                }
            }

            return entries;
        }
    }
}
