# Offline check of the settings: the table they are read and written by (SettingsTable.cs), and that a build reads and
# writes settings files exactly as another build does. Run after building; the game is not needed.
#
#   1. The table itself (Settings.TableFaults): no name twice, every field there and of the right kind, every reading
#      and setting going to the field it names, every built-in value the field's own.
#   2. The table's copy of the menu's rows against the text of WsMenu.cs: label, page, slider range, decimal places,
#      the value a right-click puts back, and the AUTO switch.
#   3. With -RefDll: every known settings file, and -Random made-up ones (random sets of names, values out of range or
#      unreadable, names nobody knows, odd spacing), is read by both builds and written by both. Every field of
#      WeatherState, what the menu keeps, and the text and the files written must be the same, byte for byte.
#      Each file is taken four ways in turn: read as the settings file from the built-in values; put in place as a
#      preset; read on top of whatever the file before left; read on top of fields set to anything at all.
#      Three things are allowed to differ. Names this build has retired (Settings.Retired: settings nothing ever
#      read): the reference's lines for them are left out of the comparison, this build must write none of them, and
#      the known files, which still have them, must read without complaint. And names this build has added, which the
#      reference does not write: they are listed, this build's lines for them are left out of the comparison, and
#      each is set by a file of its own and must come back the same from what is then written. And names whose range this
#      build has made wider than the reference's (seen from the two tables): they are listed and left out of the comparison,
#      and each is looked at by itself: inside the reference's range both builds must read and write the same, and past
#      it this build must go on to its own limits and stop there.
#      Two values mean more here than in an older build, and are checked by themselves: the menu's last page
#      (menuGroup past 5) and the views of the conditions (skyShow past 6).
#
# The owner's own settings file and presets are only ever read, by this script, and copied to a scratch folder. The two
# builds are pointed at that scratch folder (their data folder is moved there, and that is confirmed before anything
# else is run), so what they read and write is there and nowhere else. The script also confirms at the end that the
# owner's settings file is as it was.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\settings-check.ps1 -RefDll <the build to compare with>
# The last line is SETTINGS CHECK PASSED or SETTINGS CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$RefDll = "",          # the build whose reading and writing is the standard (a copy of the deployed build, taken before the change)
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [int]$Random = 2000,
    [int]$Seed = 20261214,
    [string[]]$Files = @(),        # more settings files to try
    [switch]$Keep                  # leave the scratch folder (with the text of any file that failed) afterwards
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (the same as tools\storm-check.ps1).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The check itself is compiled here into a small program of its own and run as a separate process, on a thread with a
# large stack: nothing of the plugin's or the game's is loaded into PowerShell. (It has to be a program: the game's
# file-system class, through which the plugin finds its data folder, will not start without one. And the game's
# assemblies are found by compiled code, never by a script block: see tools\storm-check.ps1 for why.)
$driver = @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

public static class WsSettingsCheck
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();

    // The game's assemblies, from the game's folder.
    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        if (Found.TryGetValue(name, out a)) return a;
        Found[name] = null;
        string p = Path.Combine(_bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
        return a;
    }

    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // One build of the plugin, reached by name.
    sealed class Side
    {
        public string Name;
        public Type Settings, State, Menu;
        public MethodInfo Load, Apply, Serialize, Snapshot, Restore, SaveNow, SavePreset, LoadPreset;
        public FieldInfo Snow, LastWritten, Group, Kind, SurfaceKind, ScrollAt;
        public float[][] Looks;     // what is set for the edges of the new cloud (CloudLooks.Set; in the builds that had a slider for each of the sixty numbers, CloudLooks.Now): numbers that are kept beside WeatherState's fields and not among them. None in a build without them.
        public string LooksAre = "(looks)";     // (the two are not the same numbers, and are not compared)
        public Dictionary<string, FieldInfo> Fields = new Dictionary<string, FieldInfo>();

        public Side(string name, Assembly plugin)
        {
            Name = name;
            Settings = plugin.GetType("WeatherSurfaces.Settings", true);
            State = plugin.GetType("WeatherSurfaces.WeatherState", true);
            Menu = plugin.GetType("WeatherSurfaces.WsMenu", true);
            Load = Need(Settings.GetMethod("Load", All), "Settings.Load");
            Apply = Need(Settings.GetMethod("Apply", All), "Settings.Apply");
            Serialize = Need(Settings.GetMethod("Serialize", All), "Settings.Serialize");
            Snapshot = Need(Settings.GetMethod("Snapshot", All), "Settings.Snapshot");
            Restore = Need(Settings.GetMethod("Restore", All), "Settings.Restore");
            SaveNow = Need(Settings.GetMethod("SaveNow", All), "Settings.SaveNow");
            SavePreset = Need(Settings.GetMethod("SavePreset", All), "Settings.SavePreset");
            LoadPreset = Need(Settings.GetMethod("LoadPreset", All), "Settings.LoadPreset");
            Snow = Need(Settings.GetField("_snowHasItsOwn", All), "Settings._snowHasItsOwn");
            LastWritten = Need(Settings.GetField("_lastWritten", All), "Settings._lastWritten");
            Group = Need(Menu.GetField("_group", All), "WsMenu._group");
            Kind = Need(Menu.GetField("_kind", All), "WsMenu._kind");
            SurfaceKind = Need(Menu.GetField("_surfaceKind", All), "WsMenu._surfaceKind");
            ScrollAt = Need(Menu.GetField("ScrollAt", All), "WsMenu.ScrollAt");
            Type looks = plugin.GetType("WeatherSurfaces.CloudLooks", false);
            FieldInfo set = looks == null ? null : looks.GetField("Set", All);
            if (set != null) LooksAre = "(looks, sliders)";
            Looks = looks == null ? new float[0][] : (float[][])Need(set ?? looks.GetField("Now", All), "CloudLooks.Now").GetValue(null);
            foreach (FieldInfo f in State.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (f.IsLiteral || f.IsInitOnly) continue;
                Type t = f.FieldType;
                if (t == typeof(float) || t == typeof(int) || t == typeof(bool) || t == typeof(string))
                    Fields[f.Name] = f;
            }
        }

        static T Need<T>(T found, string what) where T : class
        {
            if (found == null) throw new Exception("not found in the plugin: " + what);
            return found;
        }

        public string FilePath() { return (string)Settings.GetProperty("FilePath", All).GetValue(null, null); }
        public string Text() { return (string)Serialize.Invoke(null, null); }
        public string Snap() { return (string)Snapshot.Invoke(null, null); }

        // A reference from before 18 December is read as this build means its settings (Settings.Folds, Settings.AlwaysOn): after
        // whatever it has read, the first of each folded pair is multiplied into the second and set to 1, and the switches that are
        // always on now are on. Done after each time it reads a file or a preset (Read), as this build does it (Settings.AfterReading).
        public bool Emulate;
        public static readonly List<string[]> FoldFields = new List<string[]>();
        public static readonly List<string> OnFields = new List<string>();
        public object Read(MethodInfo reading, object on, object[] args)
        {
            object said = reading.Invoke(on, args);
            Mean();
            return said;
        }

        public void Mean()
        {
            if (!Emulate) return;
            foreach (string[] f in FoldFields)
            {
                float by = (float)Fields[f[0]].GetValue(null);
                if (by != 1f) { Fields[f[1]].SetValue(null, (float)Fields[f[1]].GetValue(null) * by); Fields[f[0]].SetValue(null, 1f); }
            }
            foreach (string f in OnFields) Fields[f].SetValue(null, true);
        }

        // Every value that reading a settings file can change, by name.
        public Dictionary<string, object> Capture()
        {
            var all = new Dictionary<string, object>();
            foreach (KeyValuePair<string, FieldInfo> f in Fields) all[f.Key] = f.Value.GetValue(null);
            all["(settings) snow has its own"] = Snow.GetValue(null);
            all["(menu) page"] = Group.GetValue(null);
            all["(menu) precipitation page"] = Kind.GetValue(null);
            all["(menu) surface page"] = SurfaceKind.GetValue(null);
            FieldInfo playerKind = Menu.GetField("_playerKind", All);
            if (playerKind != null) all["(menu) player page"] = playerKind.GetValue(null);
            float[] scroll = (float[])ScrollAt.GetValue(null);
            for (int i = 0; i < scroll.Length; i++) all["(menu) scroll " + i] = scroll[i];
            for (int k = 0; k < Looks.Length; k++)
                for (int n = 0; n < Looks[k].Length; n++) all[LooksAre + " " + k + " " + n] = Looks[k][n];
            return all;
        }

        public void Put(Dictionary<string, object> all)
        {
            foreach (KeyValuePair<string, FieldInfo> f in Fields)
            {
                object v;
                if (all.TryGetValue(f.Key, out v)) f.Value.SetValue(null, v);
            }
            Snow.SetValue(null, all["(settings) snow has its own"]);
            Group.SetValue(null, all["(menu) page"]);
            Kind.SetValue(null, all["(menu) precipitation page"]);
            SurfaceKind.SetValue(null, all["(menu) surface page"]);
            FieldInfo playerKind = Menu.GetField("_playerKind", All);
            if (playerKind != null) playerKind.SetValue(null, all["(menu) player page"]);
            float[] scroll = (float[])ScrollAt.GetValue(null);
            for (int i = 0; i < scroll.Length; i++) scroll[i] = (float)all["(menu) scroll " + i];
            for (int k = 0; k < Looks.Length; k++)
                for (int n = 0; n < Looks[k].Length; n++) Looks[k][n] = (float)all[LooksAre + " " + k + " " + n];
            LastWritten.SetValue(null, null);
        }
    }

    static StringBuilder _said;
    static int _faults;
    static string _work;

    static void Say(string line) { _said.AppendLine(line); }

    static void Fault(string line)
    {
        _faults++;
        if (_faults <= 40) Say("  FAULT  " + line);
        else if (_faults == 41) Say("  (more faults, not listed)");
    }

    static bool Same(object a, object b)
    {
        if (a is float && b is float)
            return BitConverter.ToInt32(BitConverter.GetBytes((float)a), 0) == BitConverter.ToInt32(BitConverter.GetBytes((float)b), 0);
        return object.Equals(a, b);
    }

    static string Show(object v)
    {
        if (v == null) return "(null)";
        if (v is float) return ((float)v).ToString("R", CultureInfo.InvariantCulture);
        return Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Runs the whole check on a thread with a large stack and prints what it has to say; the last line says whether it
    /// passed. The one argument is a list, a line each: the two builds, the game's folder, the scratch folder, how many
    /// made-up files, the seed, the menu's text, and then the settings files to try (each a copy in the scratch folder,
    /// with the name it is to be called by).
    /// </summary>
    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        _said = new StringBuilder();
        _faults = 0;
        string pluginPath = null, referencePath = null, menuPath = null;
        int random = 2000, seed = 1;
        var names = new List<string>();
        var texts = new List<string>();
        foreach (string line in File.ReadAllLines(args[0]))
        {
            int at = line.IndexOf('=');
            if (at <= 0) continue;
            string what = line.Substring(0, at), value = line.Substring(at + 1);
            if (what == "plugin") pluginPath = value;
            else if (what == "reference") referencePath = value;
            else if (what == "gameBin") _bin = value;
            else if (what == "work") _work = value;
            else if (what == "random") random = int.Parse(value, CultureInfo.InvariantCulture);
            else if (what == "seed") seed = int.Parse(value, CultureInfo.InvariantCulture);
            else if (what == "menu") menuPath = value;
            else if (what == "file") { int bar = value.IndexOf('|'); texts.Add(File.ReadAllText(value.Substring(0, bar))); names.Add(value.Substring(bar + 1)); }
        }

        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Exception died = null;
        var thread = new Thread(delegate ()
        {
            try
            {
                // (Loaded from their bytes, as the game's loader does: so two builds of the same name can be side by side.)
                Assembly plugin = Assembly.Load(File.ReadAllBytes(pluginPath));
                Assembly reference = string.IsNullOrEmpty(referencePath) ? null : Assembly.Load(File.ReadAllBytes(referencePath));
                Check(plugin, reference, names.ToArray(), texts.ToArray(), random, seed, string.IsNullOrEmpty(menuPath) ? null : File.ReadAllText(menuPath), _bin);
            }
            catch (Exception ex) { died = ex; }
        }, 64 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (died != null)
        {
            Exception inner = died;
            while (inner is TargetInvocationException && inner.InnerException != null) inner = inner.InnerException;
            Say("  FAULT  the check stopped: " + inner);
            _faults++;
        }
        Say(_faults == 0 ? "SETTINGS CHECK PASSED" : "SETTINGS CHECK FAILED (" + _faults + " faults)");
        Console.Out.Write(_said.ToString());
        Console.Out.Flush();
        return _faults == 0 ? 0 : 1;
    }

    static void Check(Assembly plugin, Assembly reference, string[] names, string[] texts, int random, int seed, string menuSource, string gameBin)
    {
        // The plugin finds its data folder through the game. Here that is a scratch folder, and nothing goes on until
        // both builds say that is where their settings file is.
        // (The plugin is built against this one assembly of the game's, so both builds meet the same class.)
        Assembly library = Assembly.LoadFrom(Path.Combine(gameBin, "VRage.Library.dll"));
        Type fileSystem = library.GetType("VRage.FileSystem.MyFileSystem", true);
        FieldInfo userData = fileSystem.GetField("m_userDataPath", All);
        if (userData == null) throw new Exception("the game's data folder could not be moved: nothing was run");
        // (Every folder the game would have named is named, since it will not give one out until all are: each a
        // folder inside the scratch folder, none of them made.)
        foreach (FieldInfo path in fileSystem.GetFields(BindingFlags.Static | BindingFlags.NonPublic))
            if (path.FieldType == typeof(string) && path.Name.StartsWith("m_", StringComparison.Ordinal) && path.Name.EndsWith("Path", StringComparison.Ordinal))
                path.SetValue(null, Path.Combine(_work, "game-" + path.Name.Substring(2)));
        userData.SetValue(null, _work);
        string file = Path.Combine(Path.Combine(_work, "WeatherSurfaces"), "settings.txt");

        var now = new Side("this build", plugin);
        if (!string.Equals(now.FilePath(), file, StringComparison.OrdinalIgnoreCase))
            throw new Exception("this build's settings file is not in the scratch folder (" + now.FilePath() + "): nothing was run");
        Side old = null;
        if (reference != null)
        {
            old = new Side("the reference", reference);
            if (!string.Equals(old.FilePath(), file, StringComparison.OrdinalIgnoreCase))
                throw new Exception("the reference build's settings file is not in the scratch folder (" + old.FilePath() + "): nothing was run");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file));

        // ---- 1. the table itself, while every field still holds its built-in value
        MethodInfo tableFaults = now.Settings.GetMethod("TableFaults", All);
        FieldInfo tableField = now.Settings.GetField("Table", All);
        if (tableFaults == null || tableField == null) { Fault("this build has no settings table (Settings.Table, Settings.TableFaults)"); return; }
        var found = (IEnumerable)tableFaults.Invoke(null, null);
        int before = _faults;
        foreach (object line in found) Fault("table: " + line);
        var defs = new List<object>();
        foreach (object def in (IEnumerable)tableField.GetValue(null)) defs.Add(def);
        // (The folds and the switches always on, 18 December: a reference that has neither is read as this build means it. See Side.Mean.)
        FieldInfo foldsAre = now.Settings.GetField("Folds", All), alwaysAre = now.Settings.GetField("AlwaysOn", All);
        if (old != null && foldsAre != null && old.Settings.GetField("Folds", All) == null)
        {
            var fieldOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (object def in defs) fieldOf[(string)Get(def, "Key")] = (string)Get(def, "Field");
            foreach (string[] pair in (string[][])foldsAre.GetValue(null)) Side.FoldFields.Add(new[] { fieldOf[pair[0]], fieldOf[pair[1]] });
            foreach (string key in (string[])alwaysAre.GetValue(null)) Side.OnFields.Add(fieldOf[key]);
            old.Emulate = true;
            Say("the reference is read as this build means it: folded " + Side.FoldFields.Count + " pairs (" + string.Join(", ", Side.FoldFields.ConvertAll(f => f[0] + " into " + f[1]).ToArray()) + "), always on " + string.Join(", ", Side.OnFields.ToArray()));
        }
        Say("table: " + defs.Count + " settings; " + (_faults == before ? "no faults" : (_faults - before) + " faults"));

        // ---- 2. the table's copy of the menu's rows
        if (menuSource != null) Rows(defs, menuSource);

        Dictionary<string, object> fresh = now.Capture();
        if (old == null)
        {
            // With nothing to compare with, each known file is at least read and written twice over: what is written
            // after reading the file must read back to the same.
            for (int i = 0; i < names.Length; i++)
            {
                now.Put(fresh);
                File.WriteAllText(file, texts[i]);
                now.Read(now.Load, null, null);
                string first = now.Text();
                now.Put(fresh);
                File.WriteAllText(file, first);
                now.Read(now.Load, null, null);
                if (now.Text() != first) Fault(names[i] + ": what is written does not read back to the same");
            }
            Say("no reference build was given (-RefDll): reading and writing were not compared with an earlier build");
            return;
        }

        // ---- 3. the two builds side by side
        // (Names this build has retired: the reference may still write them, and that is the one difference allowed.)
        FieldInfo retiredField = now.Settings.GetField("Retired", All);
        if (retiredField != null)
            foreach (string key in (string[])retiredField.GetValue(null)) _retired.Add(key);
        if (_retired.Count > 0)
        {
            var list = new List<string>(_retired);
            list.Sort(StringComparer.Ordinal);
            Say("retired names (the reference's lines for them are not compared; this build must write none): " + string.Join(", ", list.ToArray()));
            foreach (string line in now.Text().Split('\n'))
            {
                int at = line.IndexOf('=');
                if (at > 0 && _retired.Contains(line.Substring(0, at))) Fault("this build still writes the retired name " + line.Substring(0, at));
            }
        }

        Dictionary<string, object> freshOld = old.Capture();
        CheckIdle(old, file);
        CheckIdle(now, file);
        old.Put(freshOld); now.Put(fresh);
        // (Names this build has added: this build writes them and the reference does not, and that is the other difference
        // allowed. Whether each does what a setting should is asked at the end.)
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in old.Text().Split('\n')) if (line.IndexOf('=') > 0) written.Add(line.Substring(0, line.IndexOf('=')));
        foreach (string line in now.Text().Split('\n')) if (line.IndexOf('=') > 0 && !written.Contains(line.Substring(0, line.IndexOf('=')))) _added.Add(line.Substring(0, line.IndexOf('=')));
        if (_added.Count > 0) Say("added names (this build's lines for them are not compared): " + string.Join(", ", new List<string>(_added).ToArray()));
        // (And names whose range this build has made wider: a file that asks for more than the reference allows is held there by it and not by this build. They are looked at by themselves at the end.)
        var ranges = new Dictionary<string, float[]>(StringComparer.Ordinal);
        foreach (object def in Table(old)) ranges[(string)Get(def, "Key")] = new[] { (float)Get(def, "Min"), (float)Get(def, "Max") };
        var wider = new List<object>();
        foreach (object def in Table(now))
        {
            float[] was;
            float min = (float)Get(def, "Min"), max = (float)Get(def, "Max");
            if (ranges.TryGetValue((string)Get(def, "Key"), out was) && min <= was[0] && max >= was[1] && (min < was[0] || max > was[1])) { wider.Add(def); _wider.Add((string)Get(def, "Key")); }
        }
        if (_wider.Count > 0) Say("names with a wider range (not compared; see the end): " + string.Join(", ", new List<string>(_wider).ToArray()));
        var common = new List<string>();
        var onlyNow = new List<string>();
        var onlyOld = new List<string>();
        foreach (string name in fresh.Keys) { if (freshOld.ContainsKey(name)) common.Add(name); else onlyNow.Add(name); }
        foreach (string name in freshOld.Keys) if (!fresh.ContainsKey(name)) onlyOld.Add(name);
        foreach (object def in wider) common.Remove((string)Get(def, "Field"));
        // (And names whose meaning this build has changed, SettingDef.Was: the reference writes the old name and this build the new one, with the value worked
        // over. Neither line is compared, nor the field; each is looked at by itself at the end.)
        var changedNames = new List<object>();
        foreach (object def in Table(now))
        {
            FieldInfo wasKey = def.GetType().GetField("WasKey");
            string was = wasKey == null ? null : (string)wasKey.GetValue(def);
            if (was == null || ranges.ContainsKey((string)Get(def, "Key")) || !ranges.ContainsKey(was)) continue;
            changedNames.Add(def); _retired.Add(was); common.Remove((string)Get(def, "Field"));
            Say("name with a changed meaning (not compared; see the end): " + was + " is now " + Get(def, "Key"));
        }
        // The old eight-slot array had an unused slot at index 7.
        // Only compare the persisted position when both builds have Player.
        if (!freshOld.ContainsKey("(menu) player page")) common.Remove("(menu) scroll 7");
        common.Sort(StringComparer.Ordinal);
        if (onlyNow.Count > 0) Say("fields only this build has (not compared): " + string.Join(", ", onlyNow.ToArray()));
        if (onlyOld.Count > 0) Say("fields only the reference has (not compared): " + string.Join(", ", onlyOld.ToArray()));
        foreach (string name in common)
            if (!Same(fresh[name], freshOld[name])) Fault("built-in value of " + name + ": reference " + Show(freshOld[name]) + ", this build " + Show(fresh[name]));
        Say("compared: " + common.Count + " values (every plain field of WeatherState, and what the menu keeps)");

        // The check must be able to fail: a file that sets something is seen to set it, in both builds.
        File.WriteAllText(file, "windSpeed=33\r\nskyShow=4\r\nmenuScroll3=12.5\r\n");
        old.Read(old.Load, null, null);
        now.Read(now.Load, null, null);
        foreach (Side side in new[] { old, now })
        {
            Dictionary<string, object> got = side.Capture();
            if (!Same(got["WindSpeed"], 33f) || !Same(got["SkyShow"], 4) || !Same(got["(menu) scroll 3"], 12.5f))
                throw new Exception(side.Name + " did not read the scratch settings file: nothing can be concluded");
        }

        // Unreadable arguments, given straight to the reading of one line.
        old.Put(freshOld); now.Put(fresh);
        foreach (string[] pair in new[] { new string[] { null, "1" }, new[] { "intensity", null }, new[] { "type", null }, new[] { "visorDirt", null }, new[] { "skyModel", null }, new[] { "skyShow", null }, new[] { "", "1" } })
        {
            string a = Try(old, pair), b = Try(now, pair);
            if (a != b) Fault("a line with name " + Show(pair[0]) + " and value " + Show(pair[1]) + ": reference " + a + ", this build " + b);
        }
        Compare(old, now, common, "unreadable arguments", null);

        // The known files, each every way.
        var keys = new List<string>();
        var seen = new HashSet<string>();
        for (int i = 0; i < names.Length; i++)
        {
            for (int mode = 0; mode < 4; mode++) One(old, now, freshOld, fresh, common, file, names[i], texts[i], mode, new Random(seed + i));
            Presets(old, now, freshOld, fresh, common, names[i], texts[i]);
            foreach (string line in texts[i].Split('\n'))
            {
                int at = line.IndexOf('=');
                if (at > 0 && seen.Add(line.Substring(0, at).Trim())) keys.Add(line.Substring(0, at).Trim());
            }
        }
        Say("known files: " + names.Length + ", each read four ways and saved and loaded as a preset");

        // The folds by themselves, on the known files, against the reference as it reads them itself (not as this build means it):
        // what is seen, the product of each pair, must be the same, and this build must hold the first of each pair at 1.
        if (old.Emulate)
            for (int i = 0; i < names.Length; i++)
            {
                old.Put(freshOld); now.Put(fresh);
                File.WriteAllText(file, texts[i]);
                MethodInfo raw = old.Load, reads = now.Load;
                raw.Invoke(null, null);
                reads.Invoke(null, null);
                var said = new List<string>();
                foreach (string[] f in Side.FoldFields)
                {
                    float a = (float)old.Fields[f[0]].GetValue(null), b = (float)old.Fields[f[1]].GetValue(null);
                    float c = (float)now.Fields[f[0]].GetValue(null), d = (float)now.Fields[f[1]].GetValue(null);
                    if (c != 1f || !Same(b * a, d)) Fault(names[i] + ": " + f[1] + " x " + f[0] + " is " + Show(b) + " x " + Show(a) + " in the reference and " + Show(d) + " x " + Show(c) + " in this build");
                    said.Add(f[1] + " " + Show(d) + " (was " + Show(b) + " x " + Show(a) + ")");
                }
                foreach (string f in Side.OnFields)
                    if (!(bool)old.Fields[f].GetValue(null)) said.Add(f + " was off, is on");
                Say("  folded, " + names[i] + ": " + string.Join("; ", said.ToArray()));
            }

        // Made-up files. Their names are every name either build writes, every name in a known file, and the old names.
        old.Put(freshOld); now.Put(fresh);
        foreach (string text in new[] { old.Text(), now.Text() })
            foreach (string line in text.Split('\n'))
            {
                int at = line.IndexOf('=');
                if (at > 0 && seen.Add(line.Substring(0, at))) keys.Add(line.Substring(0, at));
            }
        foreach (string more in new[] { "amount", "cloudErodeDepth", "cloudBillow", "menuScroll6", "menuScroll7", "stepGrow", "rainSmallTrails", "skyBright", "airBright", "cloudSunset" })
            if (seen.Add(more)) keys.Add(more);
        var dice = new Random(seed);
        int changed = 0, lines = 0;
        for (int i = 0; i < random; i++)
        {
            string text = MadeUp(dice, keys);
            lines += text.Split('\n').Length;
            if (One(old, now, freshOld, fresh, common, file, "made-up file " + i + " (seed " + seed + ")", text, i % 4, dice)) changed++;
        }
        Say("made-up files: " + random + " (" + lines + " lines, " + keys.Count + " names to draw from); " + changed + " of them changed at least one value");

        // The first difference that is meant: the last page of the menu is remembered.
        old.Put(freshOld); now.Put(fresh);
        File.WriteAllText(file, "menuGroup=6\r\n");
        old.Read(old.Load, null, null);
        now.Read(now.Load, null, null);
        int oldPage = (int)old.Capture()["(menu) page"], nowPage = (int)now.Capture()["(menu) page"];
        Say("menuGroup=6 (the LIGHTING page): the reference opens on page " + oldPage + ", this build on page " + nowPage + (oldPage == nowPage ? "" : "  (a difference that is meant; made-up files never ask for a page past 5)"));
        if (nowPage != 6 || now.Text().IndexOf("menuGroup=6\r\n", StringComparison.Ordinal) < 0) Fault("this build does not remember the LIGHTING page");
        File.WriteAllText(file, "menuGroup=7\r\nmenuPlayerKind=2\r\nmenuScroll7=0.125\r\nmenuSurfaceKind=1\r\nmenuPrecipKind=0\r\n");
        now.Read(now.Load, null, null);
        File.WriteAllText(file, now.Text());
        now.Put(fresh);
        now.Read(now.Load, null, null);
        var saved = now.Capture();
        if ((int)saved["(menu) page"] != 7 || (int)saved["(menu) player page"] != 2 ||
            (int)saved["(menu) surface page"] != 1 || (int)saved["(menu) precipitation page"] != 0 ||
            !Same(saved["(menu) scroll 7"], 0.125f)) Fault("Player and material tabs did not round-trip");
        now.Put(fresh);

        // And the second: what the planet shows in false colour goes on past the seven views there were, into the conditions (ConditionViews.cs).
        old.Put(freshOld); now.Put(fresh);
        File.WriteAllText(file, "skyShow=12\r\n");
        old.Read(old.Load, null, null);
        now.Read(now.Load, null, null);
        int oldShow = (int)old.Capture()["SkyShow"], nowShow = (int)now.Capture()["SkyShow"];
        Say("skyShow=12 (a view of the conditions): the reference shows view " + oldShow + ", this build view " + nowShow + (oldShow == nowShow ? "" : "  (a difference that is meant; made-up files never ask for a view past 6)"));
        if (nowShow != 12 || now.Text().IndexOf("skyShow=12\r\n", StringComparison.Ordinal) < 0) Fault("this build does not remember the views of the conditions");

        // Each name with a wider range by itself.
        foreach (object def in wider)
        {
            string key = (string)Get(def, "Key");
            float[] was = ranges[key];
            float min = (float)Get(def, "Min"), max = (float)Get(def, "Max");
            old.Put(freshOld); now.Put(fresh);
            if (LineOf(old.Text(), key) != LineOf(now.Text(), key)) Fault("built-in value of " + key + ": reference " + LineOf(old.Text(), key) + ", this build " + LineOf(now.Text(), key));
            for (int n = 0; n <= 20; n++)
            {
                File.WriteAllText(file, key + "=" + (was[0] + (was[1] - was[0]) * n / 20f).ToString("R", CultureInfo.InvariantCulture) + "\r\n");
                old.Read(old.Load, null, null); now.Read(now.Load, null, null);
                if (LineOf(old.Text(), key) != LineOf(now.Text(), key)) Fault(key + " inside the reference's range: reference " + LineOf(old.Text(), key) + ", this build " + LineOf(now.Text(), key));
            }

            foreach (float[] ask in new[] { new[] { was[1] + (max - was[1]) * 0.5f, was[1] + (max - was[1]) * 0.5f }, new[] { max, max }, new[] { max * 10f + 1f, max }, new[] { min - 1f, min } })
            {
                File.WriteAllText(file, key + "=" + ask[0].ToString("R", CultureInfo.InvariantCulture) + "\r\n");
                now.Read(now.Load, null, null);
                // Index settings truncate the clamped value, including half-page inputs.
                float expected = Convert.ToString(Get(def, "Kind")) == "Whole" ? (int)ask[1] : ask[1];
                string wrote = LineOf(now.Text(), key), must = key + "=" + expected.ToString("0.####", CultureInfo.InvariantCulture);
                if (wrote != must) Fault("a file with " + key + "=" + ask[0].ToString("R", CultureInfo.InvariantCulture) + " is written as " + wrote + " and not " + must);
            }

            Say("wider range, by itself: " + key + " was " + was[0] + " to " + was[1] + ", is " + min + " to " + max + "; the same as the reference inside its range, and held at its own limits past it");
        }

        // Each name with a changed meaning by itself: the old name's value is worked over once, the new name's is read as it is, and where a file has both the new one stands.
        foreach (object def in changedNames)
        {
            string key = (string)Get(def, "Key"), was = (string)Get(def, "WasKey");
            var then = (Func<float, float>)Get(def, "WasThen");
            float min = (float)Get(def, "Min"), max = (float)Get(def, "Max");
            // (What must come of it, said here and not asked of the build: "Sky light on cloud": the night kept, the day at most the built-in 0.36; 0.8 and over by its share of the old built-in 0.8.)
            var must = new Dictionary<string, float[]>(StringComparer.Ordinal);
            must["cloudSkyLight"] = new[] { 0f, 0f, 0.01f, 0.054f, 0.05f, 0.27f, 0.0667f, 0.36f, 0.07f, 0.36f, 0.1953f, 0.36f, 0.3f, 0.36f, 0.8f, 0.36f, 0.81f, 0.3645f, 2f, 0.9f, 8f, 3.6f, 99f, 8f, -3f, 0f };
            // (The ten sliders of the weather as a whole that have worked by a curve since 22 December 2026: old value, and where the slider must stand for the model to be given the same, or as near to it as it goes.)
            must["weatherDepth"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.7937f, 1.1f, 1.2833f, 0.5f, 0f, 1.5f, 2f, 0.6f, 0f, 2f, 2f, 3f, 2f, 99f, 2f, -3f, 0f };
            must["modelMoisture"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.5278f, 1.1f, 2.0455f, 0.5f, 0f, 1.5f, 3f, 0.6f, 0f, 2f, 3f, 3f, 3f, 99f, 3f, -3f, 0f };
            must["modelWind"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.9125f, 1.1f, 1.3243f, 0.5f, 0.4243f, 1.5f, 2.3796f, 0.6f, 0.5757f, 2f, 3f, 3f, 3f, 99f, 3f, -3f, 0f };
            must["modelHeat"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.7046f, 1.1f, 1.5665f, 0.5f, 0f, 1.5f, 3f, 0.6f, 0f, 2f, 3f, 3f, 3f, 99f, 3f, -3f, 0f };
            must["modelSpin"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.848f, 1.1f, 1.208f, 0.5f, 0f, 1.5f, 1.885f, 0.6f, 0.263f, 2f, 2.5129f, 3f, 3f, 99f, 3f, -3f, 0f };
            must["modelLowsLikely"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.9f, 1.1f, 1.275f, 0.5f, 0.5f, 1.5f, 2.1699f, 0.6f, 0.6f, 2f, 3f, 3f, 3f, 99f, 3f, -3f, 0f };
            must["modelLowsSize"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.885f, 1.1f, 1.2418f, 0.5f, 0.2435f, 1.5f, 2.0285f, 0.6f, 0.4425f, 2f, 2.7582f, 3f, 3f, 99f, 3f, -3f, 0f };
            must["modelLowsStrength"] = new[] { 1f, 1f, 0f, 0f, 0.9f, 0.8996f, 1.1f, 1.2418f, 0.5f, 0.3397f, 1.5f, 2.0285f, 0.6f, 0.5134f, 2f, 2.7582f, 3f, 3f, 99f, 3f, -3f, 0f };
            must["wxCellSize"] = new[] { 1f, 1f, 0f, 0.25f, 0.9f, 0.8678f, 1.1f, 1.4056f, 0.5f, 0.25f, 1.5f, 2.7254f, 0.6f, 0.3592f, 2f, 3f, 3f, 3f, 99f, 3f, -3f, 0.25f };
            must["wxCellLife"] = new[] { 1f, 1f, 0f, 0.1f, 0.9f, 0.9097f, 1.1f, 1.4865f, 0.5f, 0.4058f, 1.5f, 3.0695f, 0.6f, 0.5621f, 2f, 4f, 3f, 4f, 99f, 4f, -3f, 0.1f };
            float[] pairs;
            if (!must.TryGetValue(was, out pairs)) { Fault(was + ": its meaning has changed, and this check does not know what its values must come to"); continue; }
            for (int n = 0; n < pairs.Length; n += 2)
            {
                string ask = was + "=" + pairs[n].ToString("R", CultureInfo.InvariantCulture), want = key + "=" + pairs[n + 1].ToString("0.####", CultureInfo.InvariantCulture);
                for (int mode = 0; mode < 2; mode++)
                {
                    now.Put(fresh);
                    if (mode == 0) { File.WriteAllText(file, ask + "\r\n"); now.Read(now.Load, null, null); }
                    else now.Read(now.Restore, null, new object[] { ask + "\n" });
                    string wrote = LineOf(now.Text(), key);
                    if (wrote != want) Fault("a " + (mode == 0 ? "file" : "preset") + " with " + ask + " is written as " + wrote + " and not " + want);
                    if (LineOf(now.Text(), was) != "(no line)" || LineOf(now.Snap(), was) != "(no line)") Fault("this build still writes " + was);
                    // (Once only: what is written reads back as it is.)
                    string all = now.Text();
                    now.Put(fresh);
                    File.WriteAllText(file, all);
                    now.Read(now.Load, null, null);
                    if (LineOf(now.Text(), key) != want) Fault(ask + ": written as " + want + ", which reads back as " + LineOf(now.Text(), key));
                }
            }

            // (Both names in one file, either way round: the new name's line stands.)
            foreach (string both in new[] { was + "=0.05\r\n" + key + "=1.25\r\n", key + "=1.25\r\n" + was + "=0.05\r\n" })
            {
                now.Put(fresh);
                File.WriteAllText(file, both);
                now.Read(now.Load, null, null);
                if (LineOf(now.Text(), key) != key + "=1.25") Fault("a file with both " + was + " and " + key + " is written as " + LineOf(now.Text(), key));
                now.Put(fresh);
                now.Read(now.Restore, null, new object[] { both.Replace("\r", "") });
                if (LineOf(now.Text(), key) != key + "=1.25") Fault("a preset with both " + was + " and " + key + " is written as " + LineOf(now.Text(), key));
            }

            // (An unreadable value leaves the setting as it is; one line of it given straight, as the offline tools give it, is worked over too.)
            now.Put(fresh);
            string builtIn = LineOf(now.Text(), key);
            now.Apply.Invoke(null, new object[] { was, "rubbish" });
            if (LineOf(now.Text(), key) != builtIn) Fault(was + "=rubbish changed " + key);
            now.Apply.Invoke(null, new object[] { was, pairs[6].ToString("R", CultureInfo.InvariantCulture) });
            if (LineOf(now.Text(), key) != key + "=" + pairs[7].ToString("0.####", CultureInfo.InvariantCulture)) Fault(was + "=" + pairs[6] + " given as one line is written as " + LineOf(now.Text(), key));
            // (The reference with the old name, and this build with what it makes of it: said, for the eye.)
            old.Put(freshOld); now.Put(fresh);
            Say("changed meaning, by itself: " + was + " (" + min + " to " + max + ") is read as " + key + ": " + pairs.Length / 2 + " values, as a file and as a preset, each worked over once and read back the same; both names in one file: the new one stands");
        }

        // Each added name by itself: a file that sets it changes what is written for it, and what is written reads back.
        foreach (string key in _added)
        {
            now.Put(fresh);
            string builtIn = LineOf(now.Text(), key);
            File.WriteAllText(file, key + "=" + (builtIn == key + "=1" ? "0" : "1") + "\r\n");
            now.Read(now.Load, null, null);
            string set = LineOf(now.Text(), key);
            foreach (string higher in new[] { "2", "100000" })
            {
                // (Built in at the lowest it can be, and held there: higher, then. The lowest may be over 2: then whatever its highest is.)
                if (set != builtIn)
                    break;
                now.Put(fresh);
                File.WriteAllText(file, key + "=" + higher + "\r\n");
                now.Read(now.Load, null, null);
                set = LineOf(now.Text(), key);
            }

            now.Put(fresh);
            File.WriteAllText(file, set + "\r\n");
            now.Read(now.Load, null, null);
            string again = LineOf(now.Text(), key);
            Say("added name, by itself: built in " + builtIn + "; set by a file and written " + set + "; read back and written " + again);
            if (set == builtIn) Fault("setting " + key + " by a file changes nothing");
            if (again != set) Fault(key + ": what is written does not read back to the same");
        }
    }

    static string LineOf(string text, string key)
    {
        foreach (string line in text.Split('\n')) if (line.StartsWith(key + "=", StringComparison.Ordinal)) return line.TrimEnd('\r');
        return "(no line)";
    }

    static string Try(Side side, string[] pair)
    {
        try { side.Apply.Invoke(null, new object[] { pair[0], pair[1] }); return "taken"; }
        catch (TargetInvocationException ex) { return "threw " + ex.InnerException.GetType().Name; }
    }

    // One file, one way. True if it changed anything. Mode 0: read as the settings file, from the built-in values.
    // 1: put in place as a preset is (Restore). 2: read on top of whatever was there. 3: read on top of fields set to anything.
    static bool One(Side old, Side now, Dictionary<string, object> freshOld, Dictionary<string, object> fresh, List<string> common, string file, string name, string text, int mode, Random dice)
    {
        string way = mode == 0 ? "read from the built-in values" : mode == 1 ? "put in place as a preset" : mode == 2 ? "read on top of what was there" : "read on top of fields set to anything";
        if (mode < 2) { old.Put(freshOld); now.Put(fresh); }
        if (mode == 3)
        {
            Anything(old, now, common, dice);
            Compare(old, now, common, name + ", fields set to anything, before reading", text);
        }

        Dictionary<string, object> was = now.Capture();
        if (mode == 1)
        {
            old.Read(old.Restore, null, new object[] { text });
            now.Read(now.Restore, null, new object[] { text });
        }
        else
        {
            File.WriteAllText(file, text);
            old.Read(old.Load, null, null);
            now.Read(now.Load, null, null);
        }

        Compare(old, now, common, name + ", " + way, text);

        // The file each writes, as it lands on the disk.
        if (mode != 1)
        {
            byte[] a = Without(_wider, Without(_retired, Written(old, file))), b = Without(_wider, Without(_added, Written(now, file)));
            if (a == null || b == null || !Equal(a, b)) { Fault(name + ", " + way + ": the settings file written is not the same"); Keep(name, text); }
        }

        Dictionary<string, object> after = now.Capture();
        foreach (string key in common) if (!Same(was[key], after[key])) return true;
        return false;
    }

    // This runs only after both paths have been checked against the scratch folder.
    static void CheckIdle(Side side, string file)
    {
        var save = (Action)Delegate.CreateDelegate(typeof(Action), side.SaveNow);
        save();
        if (!File.Exists(file) || File.ReadAllText(file) != side.Text()) { Fault(side.Name + " initial save mismatch"); return; }
        for (int n = 0; n < 10; n++) save();
        DateTime stamp = File.GetLastWriteTimeUtc(file);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int n = 0; n < 1000; n++) save();
        watch.Stop();
        Say(side.Name + " unchanged settings, microseconds per check " +
            (watch.Elapsed.TotalMilliseconds).ToString("0.00", CultureInfo.InvariantCulture));
        if (File.GetLastWriteTimeUtc(file) != stamp) Fault(side.Name + " rewrote unchanged settings");
        foreach (string pair in new[] { "drawDetail=0.625", "skyFillLooks=0", "visorDirt=offline.jpg", "drawDetail=1" })
        {
            string[] parts = pair.Split('=');
            side.Apply.Invoke(null, new object[] { parts[0], parts[1] });
            save();
            if (File.ReadAllText(file) != side.Text()) Fault(side.Name + " missed " + pair);
        }
    }

    static byte[] Written(Side side, string file)
    {
        if (File.Exists(file)) File.Delete(file);
        side.LastWritten.SetValue(null, null);
        side.SaveNow.Invoke(null, null);
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }

    static bool Equal(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // Every value, the text of the file and the text kept for presets and undo: the same in both builds.
    static void Compare(Side old, Side now, List<string> common, string where, string text)
    {
        Dictionary<string, object> a = old.Capture(), b = now.Capture();
        bool bad = false;
        foreach (string key in common)
            if (!Same(a[key], b[key])) { Fault(where + ": " + key + " is " + Show(a[key]) + " in the reference and " + Show(b[key]) + " in this build"); bad = true; }
        string wroteOld = Without(_wider, Without(_retired, old.Text())), wroteNow = Without(_wider, Without(_added, now.Text()));
        if (wroteOld != wroteNow) { Fault(where + ": the text of the settings file differs" + FirstDifference(wroteOld, wroteNow)); bad = true; }
        string snapOld = Without(_wider, Without(_retired, old.Snap())), snapNow = Without(_wider, Without(_added, now.Snap()));
        if (snapOld != snapNow) { Fault(where + ": the text kept for presets and undo differs" + FirstDifference(snapOld, snapNow)); bad = true; }
        if (bad && text != null) Keep(where, text);
    }

    static readonly HashSet<string> _retired = new HashSet<string>(StringComparer.Ordinal), _added = new HashSet<string>(StringComparer.Ordinal), _wider = new HashSet<string>(StringComparer.Ordinal);

    // The text without the lines of some names: of what the reference wrote the retired ones are left out, and of what
    // this build wrote the added ones.
    static string Without(HashSet<string> names, string text)
    {
        if (names.Count == 0 || text == null) return text;
        var sb = new StringBuilder(text.Length);
        int from = 0;
        while (from < text.Length)
        {
            int end = text.IndexOf('\n', from);
            int next = end < 0 ? text.Length : end + 1;
            int at = text.IndexOf('=', from, next - from);
            if (at <= from || !names.Contains(text.Substring(from, at - from))) sb.Append(text, from, next - from);
            from = next;
        }
        return sb.ToString();
    }

    static byte[] Without(HashSet<string> names, byte[] file)
    {
        return file == null || names.Count == 0 ? file : Encoding.UTF8.GetBytes(Without(names, Encoding.UTF8.GetString(file)));
    }

    static string FirstDifference(string a, string b)
    {
        string[] x = a.Split('\n'), y = b.Split('\n');
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            string p = i < x.Length ? x[i].TrimEnd('\r') : "(no line)", q = i < y.Length ? y[i].TrimEnd('\r') : "(no line)";
            if (p != q) return " at line " + (i + 1) + ": reference '" + p + "', this build '" + q + "'";
        }
        return " in its line endings";
    }

    static int _kept;
    static void Keep(string name, string text)
    {
        if (_kept >= 10) return;
        string path = Path.Combine(_work, "failed-" + (_kept++) + ".txt");
        File.WriteAllText(path, text);
        Say("         (the file is kept as " + path + ")");
    }

    // A preset saved by each build from the same settings is the same file, and loading it says and does the same.
    static void Presets(Side old, Side now, Dictionary<string, object> freshOld, Dictionary<string, object> fresh, List<string> common, string name, string text)
    {
        old.Put(freshOld); now.Put(fresh);
        old.Read(old.Restore, null, new object[] { text });
        now.Read(now.Restore, null, new object[] { text });
        string path = Path.Combine(Path.Combine(Path.Combine(_work, "WeatherSurfaces"), "presets"), "check.txt");
        byte[][] saved = new byte[2][];
        string[] said = new string[2];
        Side[] sides = { old, now };
        for (int i = 0; i < 2; i++)
        {
            if (File.Exists(path)) File.Delete(path);
            said[i] = (string)sides[i].SavePreset.Invoke(null, new object[] { "check" });
            saved[i] = File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        saved[0] = Without(_wider, Without(_retired, saved[0]));
        saved[1] = Without(_wider, Without(_added, saved[1]));
        if (saved[0] == null || saved[1] == null || !Equal(saved[0], saved[1]) || said[0] != said[1]) Fault(name + ": the preset saved is not the same file (" + said[0] + " / " + said[1] + ")");
        old.Put(freshOld); now.Put(fresh);
        string a = (string)old.Read(old.LoadPreset, null, new object[] { "check" }), b = (string)now.Read(now.LoadPreset, null, new object[] { "check" });
        if (a != b || a.IndexOf("Preset loaded", StringComparison.Ordinal) < 0) Fault(name + ": loading the preset said '" + a + "' in the reference and '" + b + "' in this build");
        Compare(old, now, common, name + ", saved as a preset and loaded", text);
        if (File.Exists(path)) File.Delete(path);
    }

    // Sets about half the fields of both builds to the same arbitrary values: far out of range, not numbers, anything.
    static void Anything(Side old, Side now, List<string> common, Random dice)
    {
        foreach (string key in common)
        {
            FieldInfo a, b;
            if (!old.Fields.TryGetValue(key, out a) || !now.Fields.TryGetValue(key, out b) || dice.Next(2) == 0) continue;
            object v;
            if (a.FieldType == typeof(float)) v = AnyFloat(dice);
            else if (a.FieldType == typeof(int)) v = dice.Next(-3, 10);
            else if (a.FieldType == typeof(bool)) v = dice.Next(2) == 0;
            else v = dice.Next(4) == 0 ? null : dice.Next(3) == 0 ? "" : "dirt " + dice.Next(100) + ".png";
            a.SetValue(null, v);
            b.SetValue(null, v);
        }
        float[] x = (float[])old.ScrollAt.GetValue(null), y = (float[])now.ScrollAt.GetValue(null);
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++) x[i] = y[i] = (float)(dice.NextDouble() * 120.0);
    }

    static float AnyFloat(Random dice)
    {
        switch (dice.Next(12))
        {
            case 0: return float.NaN;
            case 1: return float.PositiveInfinity;
            case 2: return float.NegativeInfinity;
            case 3: return -0f;
            case 4: return 1e30f;
            case 5: return -1e30f;
            case 6: return 1e-30f;
            case 7: return (float)(dice.NextDouble() * 2.0 - 1.0) * 100000f;
            case 8: return (float)dice.NextDouble();
            case 9: return (float)Math.Round(dice.NextDouble() * 20.0 - 5.0);
            default: return (float)(dice.NextDouble() * 60.0 - 10.0);
        }
    }

    // ---- made-up settings files

    static readonly string[] Odd = { "NaN", "Infinity", "-Infinity", "1e40", "-1e40", "1e-50", "3.4028235E+38", "-0", "0.00004", "0.00005", "0.00006", "123456789.123456789", "1E+3", "1e3", "2E-2" };
    static readonly string[] Bad = { "", "abc", "1,5", "1.2.3", "0x10", "1.5f", "--1", "+2", "1e", ".5", "5.", "1 000", "(3)", "$4", "one", "1;2", "\u0661\u0662", "\u00bd", "1\u00a0", "null" };
    static readonly string[] Said = { "dust", "rain", "snow", "Dust", "RAIN", " snow ", "sand", "on", "true", "True", "yes", "01", "1.0", "some dirt.png", "a=b", "dirt (2).jpg", "\u00e9t\u00e9.png" };

    static string Value(Random dice)
    {
        int kind = dice.Next(100);
        if (kind < 30)
        {
            double[] tops = { 1, 1, 3, 10, 20, 100, 600, 5000, 40000, 300000 };
            double v = dice.NextDouble() * tops[dice.Next(tops.Length)] * (dice.Next(6) == 0 ? -1.0 : 1.0);
            string[] formats = { "0", "0.#", "0.##", "0.####", "0.######", "R", "E3", "0.0000", "F2" };
            return v.ToString(formats[dice.Next(formats.Length)], CultureInfo.InvariantCulture);
        }
        if (kind < 45) return dice.Next(2) == 0 ? "0" : "1";
        if (kind < 60) return dice.Next(-2, 9).ToString(CultureInfo.InvariantCulture) + (dice.Next(4) == 0 ? "." + dice.Next(10) : "");
        if (kind < 70) return Odd[dice.Next(Odd.Length)];
        if (kind < 82) return Bad[dice.Next(Bad.Length)];
        if (kind < 90) return Said[dice.Next(Said.Length)];
        return ((float)(dice.NextDouble() * 4.0 - 1.0)).ToString("R", CultureInfo.InvariantCulture);
    }

    static string MadeUp(Random dice, List<string> keys)
    {
        var sb = new StringBuilder();
        double share = dice.Next(5) == 0 ? 1.0 : dice.NextDouble();
        bool inOrder = dice.Next(3) == 0;
        var chosen = new List<string>();
        foreach (string key in keys) if (dice.NextDouble() < share) chosen.Add(key);
        if (!inOrder)
            for (int i = chosen.Count - 1; i > 0; i--) { int j = dice.Next(i + 1); string t = chosen[i]; chosen[i] = chosen[j]; chosen[j] = t; }
        int again = dice.Next(4) == 0 ? dice.Next(1, 12) : 0;     // some names twice
        for (int i = 0; i < again && keys.Count > 0; i++) chosen.Insert(dice.Next(chosen.Count + 1), keys[dice.Next(keys.Count)]);
        string end = dice.Next(5) == 0 ? "\n" : "\r\n";
        for (int n = 0; n < chosen.Count; n++)
        {
            string key = chosen[n], value = Value(dice);
            // (The two differences that are meant are kept out of the made-up files: a page past 5, and a view past 6.)
            float parsed;
            if (key == "menuGroup" && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) && parsed >= 6f) value = "5";
            if (key == "skyShow" && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) && parsed > 6f) value = "6";
            int shape = dice.Next(100);
            string line;
            if (shape < 80) line = key + "=" + value;
            else if (shape < 85) line = " " + key + " = " + value + " ";
            else if (shape < 87) line = key + "\t=\t" + value;
            else if (shape < 89) line = key;
            else if (shape < 91) line = "=" + value;
            else if (shape < 93) line = (dice.Next(2) == 0 ? key.ToUpperInvariant() : char.ToUpperInvariant(key[0]) + key.Substring(1)) + "=" + value;
            else if (shape < 95) line = key + (key == "menuGroup" ? "=" : "==") + value;
            else if (shape < 96) line = "# " + key + "=" + value;
            else if (shape < 97) line = "";
            else if (shape < 98) line = "unknown" + dice.Next(1000) + "=" + value;
            else if (shape < 99) line = key + "x=" + value;
            else line = (key == "menuGroup" ? "" : "\t") + key + "=" + value;
            sb.Append(line);
            if (n < chosen.Count - 1 || dice.Next(8) != 0) sb.Append(dice.Next(40) == 0 ? "\n" : end);
        }
        return sb.ToString();
    }

    // ---- the table's copy of the menu's rows, against the menu's own text

    static object Get(object def, string name) { return def.GetType().GetField(name).GetValue(def); }

    // The settings table of a build (none: nothing).
    static System.Collections.IEnumerable Table(Side side)
    {
        FieldInfo table = side.Settings.GetField("Table", All);
        return table == null ? new object[0] : (System.Collections.IEnumerable)table.GetValue(null);
    }

    static float Num(string text) { return float.Parse(text.TrimEnd('f'), CultureInfo.InvariantCulture); }

    static bool Near(float a, float b) { return Math.Abs(a - b) <= 1e-4f * Math.Max(1f, Math.Abs(b)); }

    static void Rows(List<object> defs, string source)
    {
        // Which page a place in the menu's text belongs to: the page function it is in.
        string[,] pages = { { "PlayerPage", "Player" }, { "SurfacePage", "Surface" }, { "WeatherPage", "Global" }, { "CloudsPage", "Clouds" }, { "AtmospherePage", "Atmosphere" }, { "LightingPage", "Lighting" }, { "SettingsPage", "Settings" }, { "PerformancePage", "Performance" }, { "PrecipPage", "Precipitation" }, { "SnowPage", "Precipitation" } };
        var starts = new List<KeyValuePair<int, string>>();
        for (int i = 0; i < pages.GetLength(0); i++)
        {
            int at = source.IndexOf("private void " + pages[i, 0] + "(ref float y)", StringComparison.Ordinal);
            if (at < 0) { Fault("menu: no page function " + pages[i, 0]); return; }
            starts.Add(new KeyValuePair<int, string>(at, pages[i, 1]));
        }
        Func<int, string> pageAt = delegate (int at)
        {
            string page = null; int best = -1;
            foreach (KeyValuePair<int, string> s in starts) if (s.Key <= at && s.Key > best) { best = s.Key; page = s.Value; }
            return page;
        };

        var byField = new Dictionary<string, object>();
        foreach (object def in defs) { string field = (string)Get(def, "Field"); if (field != null) byField[field] = def; }
        var matched = new HashSet<object>();
        var unsaved = new List<string>();
        const string num = @"(-?[0-9.]+)f?";
        const string within = @"(?:(?!Add\w+\(ref y).)*?";       // (anything, but not on into the next row)
        int rows = 0, before = _faults;

        // Far map reach also clears the old fixed-distance test. Match that exact pair
        // before applying the ordinary label, bounds, unit and reset checks below.
        const string reach = "v => { WeatherState.DrawSlide = v; WeatherState.DrawFixed = 0f; }";
        if (!source.Contains(reach)) Fault("Far map reach must clear the fixed distance when moved or reset");
        source = source.Replace(reach, "v => WeatherState.DrawSlide = v");

        foreach (Match m in Regex.Matches(source, @"AddSlider\(ref y, ""([^""]*)"", " + num + ", " + num + @", (\d),\s*\(\) => " + within + @",\s*v => WeatherState\.(\w+) = (" + within + "), " + num + @",\s*(null|new AutoSwitch\(\(\) => WeatherState\.(\w+))", RegexOptions.Singleline))
        {
            string field = m.Groups[5].Value, label = m.Groups[1].Value, page = pageAt(m.Index);
            object def;
            if (page == null) continue;
            if (!byField.TryGetValue(field, out def)) { unsaved.Add(label + " (" + field + ")"); continue; }
            if (!matched.Add(def)) { Say("menu: " + field + " has a second row, '" + label + "' (only its first is in the table)"); continue; }
            rows++;
            string what = "menu row '" + label + "' (" + field + "): ";
            if (Convert.ToString(Get(def, "Row")) != "Slider") { Fault(what + "the table has it as " + Get(def, "Row")); continue; }
            if ((string)Get(def, "Label") != label) Fault(what + "the table's label is '" + Get(def, "Label") + "'");
            if (Convert.ToString(Get(def, "Page")) != page) Fault(what + "the menu has it on " + page + ", the table on " + Get(def, "Page"));
            if (!Same(Get(def, "SliderMin"), Num(m.Groups[2].Value)) || !Same(Get(def, "SliderMax"), Num(m.Groups[3].Value))) Fault(what + "the menu's range is " + m.Groups[2].Value + " to " + m.Groups[3].Value + ", the table's " + Show(Get(def, "SliderMin")) + " to " + Show(Get(def, "SliderMax")));
            if ((int)Get(def, "Decimals") != int.Parse(m.Groups[4].Value)) Fault(what + "decimal places " + m.Groups[4].Value + " in the menu, " + Get(def, "Decimals") + " in the table");
            string setter = m.Groups[6].Value.Trim();
            float times = setter == "v * 1000f" ? 0.001f : 1f;
            if (setter != "v" && setter != "v * 1000f" && setter != "(float)Math.Round(v)") Fault(what + "the menu sets it by '" + setter + "', which this check does not know");
            if (!Same(Get(def, "ShownTimes"), times)) Fault(what + "the table shows it times " + Show(Get(def, "ShownTimes")) + ", the menu times " + Show(times));
            if ((bool)Get(def, "Rounded") != (setter == "(float)Math.Round(v)")) Fault(what + "the table and the menu disagree on whether it is set in whole numbers");
            float resets = (bool)Get(def, "HasResetValue") ? (float)Get(def, "ResetValue") : (float)Get(def, "Default") * times;
            if (!Near(resets, Num(m.Groups[7].Value))) Fault(what + "a right-click puts back " + m.Groups[7].Value + " in the menu, " + Show(resets) + " by the table");
            string auto = m.Groups[9].Success ? m.Groups[9].Value : null;
            if ((string)Get(def, "AutoField") != auto) Fault(what + "AUTO switch " + Show(auto) + " in the menu, " + Show(Get(def, "AutoField")) + " in the table");
            string unit = (string)Get(def, "Unit");
            if (unit != null && !label.EndsWith("(" + unit + ")", StringComparison.Ordinal)) Fault(what + "the table's unit '" + unit + "' is not the one in the label");
        }

        foreach (Match m in Regex.Matches(source, @"AddRatioSlider\(ref y, ""([^""]*)"", " + num + @", \(\) => WeatherState\.(\w+), v => WeatherState\.(\w+) = v, " + num))
        {
            string field = m.Groups[4].Value, label = m.Groups[1].Value, page = pageAt(m.Index);
            object def;
            if (page == null) continue;
            if (!byField.TryGetValue(field, out def)) { unsaved.Add(label + " (" + field + ")"); continue; }
            if (!matched.Add(def)) continue;
            rows++;
            string what = "menu row '" + label + "' (" + field + "): ";
            if (Convert.ToString(Get(def, "Row")) != "RatioSlider" || (string)Get(def, "Label") != label || Convert.ToString(Get(def, "Page")) != page || !Same(Get(def, "SliderMax"), Num(m.Groups[2].Value)))
                Fault(what + "the table has " + Get(def, "Row") + " '" + Get(def, "Label") + "' on " + Get(def, "Page") + " to " + Show(Get(def, "SliderMax")));
            float resets = (bool)Get(def, "HasResetValue") ? (float)Get(def, "ResetValue") : (float)Get(def, "Default");
            if (!Near(resets, Num(m.Groups[5].Value))) Fault(what + "a right-click puts back " + m.Groups[5].Value + " in the menu, " + Show(resets) + " by the table");
        }

        foreach (Match m in Regex.Matches(source, @"AddToggle\(ref y, ""([^""]*)"", \(\) => !?WeatherState\.(\w+), v => WeatherState\.(\w+) = !?v,"))
        {
            string field = m.Groups[3].Value, label = m.Groups[1].Value, page = pageAt(m.Index);
            object def;
            if (page == null) continue;
            if (!byField.TryGetValue(field, out def)) { unsaved.Add(label + " (" + field + ")"); continue; }
            if (!matched.Add(def)) continue;
            rows++;
            if (Convert.ToString(Get(def, "Row")) != "Toggle" || (string)Get(def, "Label") != label || Convert.ToString(Get(def, "Page")) != page)
                Fault("menu row '" + label + "' (" + field + "): the table has " + Get(def, "Row") + " '" + Get(def, "Label") + "' on " + Get(def, "Page"));
        }

        // The rows that the menu lays out from the material table (Materials.All, each material's Rows: MaterialRows.cs), not
        // written out in WsMenu.cs: each against the table's row of the same label, and what it reads and sets against the
        // table's field. (tools\menu-check.ps1 sees that they are on the page.)
        int fromMaterials = 0;
        if (defs.Count > 0)
        {
            Assembly plugin = defs[0].GetType().Assembly;
            Type materials = plugin.GetType("WeatherSurfaces.Materials", false), state = plugin.GetType("WeatherSurfaces.WeatherState", false);
            FieldInfo all = materials == null ? null : materials.GetField("All", All);
            var byLabel = new Dictionary<string, object>();
            foreach (object def in defs) if (Convert.ToString(Get(def, "Row")) != "None") byLabel[(string)Get(def, "Label")] = def;
            if (all != null)
                foreach (object material in (System.Collections.IEnumerable)all.GetValue(null))
                {
                    FieldInfo rowsField = material.GetType().GetField("Rows", All);
                    object list = rowsField == null ? null : rowsField.GetValue(material);
                    if (list == null) continue;
                    foreach (object row in (System.Collections.IEnumerable)list)
                    {
                        string label = (string)Get(row, "Label");
                        object def;
                        string what = "material row '" + label + "': ";
                        if (!byLabel.TryGetValue(label, out def)) { Fault(what + "the table has no row of that label"); continue; }
                        if (!matched.Add(def)) { Fault(what + "the table's row is also written out in WsMenu.cs, or comes twice"); continue; }
                        fromMaterials++;
                        if (Convert.ToString(Get(def, "Row")) != "Slider") Fault(what + "the table has it as " + Get(def, "Row"));
                        if (Convert.ToString(Get(row, "Page")) != Convert.ToString(Get(def, "Page"))) Fault(what + "on " + Get(row, "Page") + ", the table on " + Get(def, "Page"));
                        if (!Same(Get(def, "SliderMin"), (float)Get(row, "Min")) || !Same(Get(def, "SliderMax"), (float)Get(row, "Max"))) Fault(what + "range " + Show(Get(row, "Min")) + " to " + Show(Get(row, "Max")) + ", the table's " + Show(Get(def, "SliderMin")) + " to " + Show(Get(def, "SliderMax")));
                        if ((int)Get(def, "Decimals") != (int)Get(row, "Decimals")) Fault(what + "decimal places " + Get(row, "Decimals") + ", the table's " + Get(def, "Decimals"));
                        float resets = (bool)Get(def, "HasResetValue") ? (float)Get(def, "ResetValue") : (float)Get(def, "Default");
                        if (!Near(resets, (float)Get(row, "Default"))) Fault(what + "a right-click puts back " + Show(Get(row, "Default")) + ", by the table " + Show(resets));
                        // (What it reads and sets is the table's field: set through the row, read from the field, and put back.)
                        string field = (string)Get(def, "Field");
                        FieldInfo f = field == null || state == null ? null : state.GetField(field, All);
                        if (f == null || f.FieldType != typeof(float)) { Fault(what + "the table's field " + Show(field) + " is not a number of WeatherState"); continue; }
                        float was = (float)f.GetValue(null), probe = was + 0.375f;
                        ((Action<float>)Get(row, "Set"))(probe);
                        float got = (float)f.GetValue(null), read = ((Func<float>)Get(row, "Get"))();
                        f.SetValue(null, was);
                        if (got != probe || read != probe) Fault(what + "it does not set and read " + field);
                    }
                }
        }

        // Drop-down lists are written in more than one way in the menu, so only the label and the page are looked for.
        int shared = 0, steps = 0;
        foreach (object def in defs)
        {
            string row = Convert.ToString(Get(def, "Row"));
            if (row == "None" || matched.Contains(def)) continue;
            // (The sliders of the cloud's looks: the menu makes them from the same lists as the table, CloudLooks, so there is no second text to compare. tools\menu-check.ps1 sees that they are on the page.)
            if (Get(def, "Field") == null && ((string)Get(def, "Key")).StartsWith("wxEdge", StringComparison.Ordinal)) { shared++; continue; }
            string label = (string)Get(def, "Label"), key = (string)Get(def, "Key");
            // (The rows with steps: the menu makes them from the same list as the table, PerfPage. Steps and labels are looked at on the page by tools\menu-check.ps1.)
            if (row == "Steps" && Convert.ToString(Get(def, "Page")) == "Performance" && key.StartsWith("perf", StringComparison.Ordinal)) { steps++; continue; }
            int at = row == "Choice" ? source.IndexOf("AddDropdown(ref y, \"" + label + "\"", StringComparison.Ordinal) : -1;
            if (at < 0) { Fault("table: " + key + " has a row '" + label + "' that the menu does not"); continue; }
            rows++;
            if (pageAt(at) != Convert.ToString(Get(def, "Page"))) Fault("menu row '" + label + "' (" + key + "): the menu has it on " + pageAt(at) + ", the table on " + Get(def, "Page"));
        }

        Say("menu rows: " + rows + " of the table's rows checked against WsMenu.cs; " + (_faults == before ? "no faults" : (_faults - before) + " faults") + (shared > 0 ? "; " + shared + " more are made from the same lists as the table (CloudLooks)" : "") + (steps > 0 ? "; " + steps + " with steps made from the same list as the table (PerfPage)" : "") + (fromMaterials > 0 ? "; " + fromMaterials + " laid out from the material table (MaterialRows.cs), checked against it" : ""));
        if (unsaved.Count > 0) Say("menu rows for values that are not saved (not in the table): " + string.Join(", ", unsaved.ToArray()));
    }
}
'@

# The files to try. Each is read here and copied into the scratch folder; the check only ever sees the copies.
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$data = Join-Path $env:APPDATA "SpaceEngineers\WeatherSurfaces"
$live = Join-Path $data "settings.txt"
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-settings-check-" + [Guid]::NewGuid().ToString("N"))
if ($work.StartsWith($env:APPDATA, [StringComparison]::OrdinalIgnoreCase)) { throw "the scratch folder is inside the game's data: $work" }
New-Item -ItemType Directory -Force (Join-Path $work "in") | Out-Null

$paths = @($live)
$paths += Get-ChildItem (Join-Path $root "docs-research\settings-pinned-*.txt") -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
$paths += Get-ChildItem (Join-Path $root "presets\*.txt") -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
$paths += Get-ChildItem (Join-Path $data "presets\*.txt") -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
$paths += $Files
$list = @(
    "plugin=" + (Resolve-Path $PluginDll).Path
    "reference=" + $(if ($RefDll) { (Resolve-Path $RefDll).Path } else { "" })
    "gameBin=$GameBin"
    "work=$work"
    "random=$Random"
    "seed=$Seed"
    "menu=" + $(if (Test-Path (Join-Path $root "WsMenu.cs")) { Join-Path $root "WsMenu.cs" } else { "" })
)
$n = 0
foreach ($path in $paths) {
    if (-not (Test-Path $path)) { Write-Host "not found, left out: $path"; continue }
    $copy = Join-Path $work ("in\{0}.txt" -f $n++)
    [IO.File]::WriteAllBytes($copy, [IO.File]::ReadAllBytes($path))
    $list += "file=$copy|$path"
    Write-Host "file: $path"
}
[IO.File]::WriteAllLines((Join-Path $work "list.txt"), [string[]]$list)

$stamp = { if (Test-Path $live) { (Get-FileHash $live).Hash + " " + (Get-Item $live).LastWriteTimeUtc.Ticks } else { "" } }
$liveBefore = & $stamp
$program = Join-Path $work "settings-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies System, System.Core -TypeDefinition $driver
$said = @(& $program (Join-Path $work "list.txt"))
$passed = $LASTEXITCODE -eq 0 -and $said.Count -gt 0 -and $said[-1] -like "SETTINGS CHECK PASSED*"
$liveAfter = & $stamp

$said | Select-Object -First ([Math]::Max($said.Count - 1, 0)) | ForEach-Object { Write-Host $_ }
if ($Keep) { Write-Host "scratch folder kept: $work" } else { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
if ($liveBefore -ne $liveAfter) {
    Write-Host "  FAULT  the owner's settings file changed while the check ran (the game may be running; if not, this check wrote to it)"
    Write-Host "SETTINGS CHECK FAILED"
    exit 1
}
Write-Host "the owner's settings file: untouched (same contents and time as before the check)"
if ($passed) { Write-Host $said[-1] } elseif ($said.Count -gt 0 -and $said[-1] -like "SETTINGS CHECK FAILED*") { Write-Host $said[-1] } else { Write-Host "SETTINGS CHECK FAILED (the check did not finish)" }
if (-not $passed) { exit 1 }
