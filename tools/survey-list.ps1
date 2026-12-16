# What the ground survey (Survey.cs, GroundNature.cs) takes every surface of every planet to be, without the game.
# Run after building.
#
# The planets are read from their own files, the game's and those of the installed mods: the definitions say which
# materials there are, by what rule each is laid, and what grows where; the map files say how high the land lies and
# which rule holds. The spots the survey asks for are worked out from those by the game's own rules (its code for them
# is followed step by step: MyPlanetMaterialProvider, MyPlanetShapeProvider, MyProceduralEnvironmentDefinition), and
# the survey itself is then run on them just as it runs in the game: the coarse reading, the slices, the passes, the
# adding up. So what is printed is what the game's log will say of a planet once it has been read, and the pictures are
# of the very numbers the weather will be given.
#
# For each planet it prints every surface by area, what it was taken for, which evidence decided, and the numbers; and
# then the surfaces its definition names that its maps never show.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\survey-list.ps1                        all of them (two or three minutes: Pertam 2.0's maps are very large)
#   ... -Only EarthLike,Satreus                                                           only these, by the name of their generator
#   ... -Pictures <folder>                                                                a sheet of maps for each planet as well
#   ... -Save <folder>                                                                    the survey of each planet in a file, for other tools to run the weather over (GroundSurvey.Open)
#   ... -Save <folder> -Stages                                                            and the two readings before the last beside it, <name>.coarse.ground and <name>.refining.ground (tools\weather-list.ps1 -Coarse)
#   ... -Overrides <file>                                                                 with this file of overrides on every planet listed (see ground-overrides-example.txt)
#   ... -Check                                                                            the checks of the survey and of the sun's path instead; the last line is SURVEY CHECK PASSED or SURVEY CHECK FAILED
# Nothing is written but the pictures and the files asked for.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$ModsFolder = "C:\Program Files (x86)\Steam\steamapps\workshop\content\244850",
    # Satreus, Miasma, Pertam 2.0, Komorebi, and the Cauldron system (Agni, Cauldron, Kor, Tellus).
    [string[]]$Mods = @("2266665708", "3617496051", "2861576305", "3309805284", "3576683005"),
    [string[]]$Only = @(),
    [string]$Pictures = "",
    [string]$Save = "",
    [switch]$Stages,
    [string]$Overrides = "",
    [switch]$Check
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (the same as tools\storm-check.ps1).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The program is compiled here and run as a process of its own, with the game's assemblies found by compiled code and
# never by a script block: the same way, and for the same reasons, as tools\fault-check.ps1.
$driver = @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using VRageMath;

public static class WsSurveyList
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        lock (Found)
        {
            Assembly a;
            if (Found.TryGetValue(name, out a)) return a;
            Found[name] = null;
            string p = Path.Combine(_bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
            return a;
        }
    }

    static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }

    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        Console.OutputEncoding = new UTF8Encoding(false);
        var given = new Dictionary<string, string>();
        foreach (string line in File.ReadAllLines(args[0]))
        {
            int at = line.IndexOf('=');
            if (at > 0) given[line.Substring(0, at)] = line.Substring(at + 1);
        }

        _bin = given["gameBin"];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Exception died = null;
        int faults = 0;
        var thread = new Thread(delegate ()
        {
            try { faults = WsSurveyWork.Run(Assembly.Load(File.ReadAllBytes(given["plugin"])), given); }
            catch (Exception ex) { died = ex; }
        }, 256 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (died != null)
        {
            while (died is TargetInvocationException && died.InnerException != null) died = died.InnerException;
            Say("  FAULT  it stopped: " + died);
            faults++;
        }

        if (given["check"] == "1") Say(faults == 0 ? "SURVEY CHECK PASSED" : "SURVEY CHECK FAILED (" + faults + " faults)");
        Console.Out.Flush();
        Environment.Exit(faults == 0 ? 0 : 1);
        return 0;
    }
}

// A range as the game's definitions write it.
public struct WsRange
{
    public float Min, Max;
    public bool Mirror;
    public WsRange(float min, float max, bool mirror) { Min = min; Max = max; Mirror = mirror; }
    public bool Holds(float v) { if (Mirror) v = Math.Abs(v); return v >= Min && v <= Max; }
    static float Rad(float d) { return (float)((double)d * Math.PI / 180.0); }
    static float Monotonic(float r) { return r > 0f ? 2f - (float)Math.Cos(r) : (float)Math.Cos(r); }
    public WsRange Cosine() { return new WsRange((float)Math.Cos((double)Max * Math.PI / 180.0), (float)Math.Cos((double)Min * Math.PI / 180.0), Mirror); }
    public WsRange Sine() { return new WsRange((float)Math.Sin((double)Min * Math.PI / 180.0), (float)Math.Sin((double)Max * Math.PI / 180.0), Mirror); }
    public WsRange Longitude() { return new WsRange(Monotonic(Rad(Min)), Monotonic(Rad(Max)), Mirror); }
}

public sealed class WsRule
{
    public WsRange Height = new WsRange(0f, 1f, false), Latitude = new WsRange(-90f, 90f, true), Longitude = new WsRange(-180f, 180f, false), Slope = new WsRange(0f, 90f, false);
    public string Top;                                                      // the material on top, for a rule of the ground
    public HashSet<int> Biomes; public HashSet<string> Materials;           // where it holds, for a sowing
    public readonly List<KeyValuePair<string, KeyValuePair<string, float>>> Items = new List<KeyValuePair<string, KeyValuePair<string, float>>>();     // and what is sown: sort, name, density

    public void Read(XmlElement e)
    {
        foreach (XmlNode n in e.ChildNodes)
        {
            XmlElement c = n as XmlElement;
            if (c == null) continue;
            if (c.LocalName == "Height") Height = Range(c, false);
            else if (c.LocalName == "Latitude") Latitude = Range(c, c.GetAttribute("Mirror").ToLowerInvariant() != "false");
            else if (c.LocalName == "Longitude") Longitude = Range(c, false);
            else if (c.LocalName == "Slope") Slope = Range(c, false);
        }
    }

    static WsRange Range(XmlElement e, bool mirror) { return new WsRange(WsDefs.Num(e.GetAttribute("Min"), 0f), WsDefs.Num(e.GetAttribute("Max"), 0f), mirror); }
    public bool Holds(float height, float latitude, float longitude, float slope) { return Height.Holds(height) && Latitude.Holds(latitude) && Longitude.Holds(longitude) && Slope.Holds(slope); }
}

public sealed class WsVoxel { public string Name, Label = ""; public float Grass; }

public sealed class WsPlanet
{
    public string Mod, ModRoot, Name, Folder, Default;
    public float HillMin, HillMax, Radius, Thick = 1f;
    public readonly Dictionary<int, string> Table = new Dictionary<int, string>();
    public readonly Dictionary<int, List<WsRule>> Groups = new Dictionary<int, List<WsRule>>();
    public readonly List<WsRule> Sown = new List<WsRule>();
    public readonly List<string> Named = new List<string>();                // every material it lays on top anywhere
}

public static class WsDefs
{
    public static float Num(string s, float otherwise) { float v; return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : otherwise; }
    public static XmlElement Child(XmlElement e, string name) { if (e != null) foreach (XmlNode n in e.ChildNodes) if (n is XmlElement && n.LocalName == name) return (XmlElement)n; return null; }
    public static string Text(XmlElement e, string name, string otherwise) { XmlElement c = Child(e, name); return c != null && c.InnerText.Trim().Length > 0 ? c.InnerText.Trim() : otherwise; }
    static IEnumerable<XmlElement> Children(XmlElement e) { if (e != null) foreach (XmlNode n in e.ChildNodes) if (n is XmlElement) yield return (XmlElement)n; }

    static string Id(XmlElement e)
    {
        XmlElement id = Child(e, "Id");
        if (id == null) return null;
        string s = Text(id, "SubtypeId", null);
        return s ?? (id.HasAttribute("Subtype") ? id.GetAttribute("Subtype") : null);
    }

    // The material on top, of one entry: the first of its layers, or its one material.
    static string Top(XmlElement e)
    {
        foreach (XmlElement layer in Children(Child(e, "Layers")))
            return layer.GetAttribute("Material");
        if (e.HasAttribute("Material")) return e.GetAttribute("Material");
        return Text(e, "Material", null);
    }

    static XmlDocument Load(string path)
    {
        try { var d = new XmlDocument(); d.Load(path); return d; }
        catch (Exception ex) { Console.Out.WriteLine("  (not read: " + path + ": " + ex.Message + ")"); return null; }
    }

    public static void Voxels(string path, Dictionary<string, WsVoxel> into)
    {
        XmlDocument doc = Load(path);
        if (doc == null) return;
        foreach (XmlNode n in doc.SelectNodes("//*"))
        {
            XmlElement e = n as XmlElement;
            if (e == null || !(e.LocalName == "VoxelMaterial" || (e.LocalName == "Definition" && e.GetAttribute("type", "http://www.w3.org/2001/XMLSchema-instance").IndexOf("VoxelMaterial", StringComparison.Ordinal) >= 0))) continue;
            string name = Id(e);
            if (name == null) continue;
            var v = new WsVoxel { Name = name, Label = Text(e, "MaterialTypeName", "") };
            // (Its grass is there only with a picture for it, as the game has it.)
            string sort = Text(e, "FoliageType", "0");
            if (Child(e, "FoliageColorTextureArray") != null && (sort == "0" || sort == "Grass")) v.Grass = Num(Text(e, "FoliageDensity", "0"), 0f);
            into[name] = v;
        }
    }

    public static void Planets(string path, string mod, string modRoot, List<WsPlanet> into)
    {
        XmlDocument doc = Load(path);
        if (doc == null) return;
        foreach (XmlNode n in doc.SelectNodes("//*"))
        {
            XmlElement e = n as XmlElement;
            if (e == null || !(e.LocalName == "PlanetGeneratorDefinition" || (e.LocalName == "Definition" && e.GetAttribute("type", "http://www.w3.org/2001/XMLSchema-instance").IndexOf("PlanetGeneratorDefinition", StringComparison.Ordinal) >= 0))) continue;
            string name = Id(e);
            if (name == null) continue;
            var p = new WsPlanet { Mod = mod, ModRoot = modRoot, Name = name, Folder = Text(e, "FolderName", name) };
            XmlElement hills = Child(e, "HillParams");
            if (hills != null) { p.HillMin = Num(hills.GetAttribute("Min"), 0f); p.HillMax = Num(hills.GetAttribute("Max"), 0f); }
            XmlElement first = Child(e, "DefaultSurfaceMaterial");
            p.Default = first != null ? Top(first) : null;
            Name(p, p.Default);
            foreach (XmlElement m in Children(Child(e, "CustomMaterialTable")))
            {
                string top = Top(m);
                if (top == null) continue;
                p.Table[(int)Num(m.GetAttribute("Value"), 0f)] = top;
                Name(p, top);
            }

            foreach (XmlElement g in Children(Child(e, "ComplexMaterials")))
            {
                var rules = new List<WsRule>();
                foreach (XmlElement r in g.SelectNodes(".//*[local-name()='Rule']"))
                {
                    var rule = new WsRule { Top = Top(r) };
                    if (rule.Top == null) continue;
                    rule.Read(r);
                    rule.Slope = rule.Slope.Cosine();
                    rule.Latitude = rule.Latitude.Sine();
                    rule.Longitude = rule.Longitude.Longitude();
                    rules.Add(rule);
                    Name(p, rule.Top);
                }

                p.Groups[(int)Num(g.GetAttribute("Value"), 0f)] = rules;
            }

            // What grows there. (The game never turns the angles of these rules into sines, so neither does this: their slopes and latitudes are tested as written.)
            foreach (XmlElement s in Children(Child(e, "EnvironmentItems")))
            {
                var sown = new WsRule { Biomes = new HashSet<int>(), Materials = new HashSet<string>() };
                foreach (XmlElement b in Children(Child(s, "Biomes"))) sown.Biomes.Add((int)Num(b.InnerText.Trim(), 0f));
                if (Child(s, "Biomes") == null) sown.Biomes.Add(0);
                foreach (XmlElement m in Children(Child(s, "Materials"))) sown.Materials.Add(m.InnerText.Trim());
                if (Child(s, "Rule") != null) sown.Read(Child(s, "Rule"));
                foreach (XmlElement i in Children(Child(s, "Items")))
                {
                    string type = i.GetAttribute("TypeId").Replace("MyObjectBuilder_", ""), sort;
                    float density = Num(i.GetAttribute("Density"), 0f);
                    if (type == "DestroyableItems") { sort = "Bush"; density *= 0.5f; }
                    else if (type == "Trees") sort = "Tree";
                    else if (type == "Forageable") sort = "Forageable";
                    else if (type == "VoxelMapStorageDefinition") { sort = "VoxelMap"; density *= 0.5f; }
                    else continue;
                    sown.Items.Add(new KeyValuePair<string, KeyValuePair<string, float>>(sort, new KeyValuePair<string, float>(i.GetAttribute("SubtypeId"), density)));
                }

                if (sown.Items.Count > 0 && sown.Materials.Count > 0) p.Sown.Add(sown);
            }

            into.Add(p);
        }
    }

    static void Name(WsPlanet p, string material) { if (material != null && !p.Named.Contains(material)) p.Named.Add(material); }
}

// A PNG read a row at a time, so that a map of twenty thousand pixels a side can be gone through without being held.
public sealed class WsPng : IDisposable
{
    public int Wide, Tall, Channels, Bytes;         // bytes: of one channel, 1 or 2 (the first is the greater)
    byte[] _before, _row;
    Stream _file, _data;

    sealed class Parts : Stream
    {
        readonly Stream _from; int _left; bool _over;
        public Parts(Stream from, int left) { _from = from; _left = left; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            while (_left == 0)
            {
                if (_over) return 0;
                var head = new byte[12];
                for (int n = 0; n < 12;) { int got = _from.Read(head, n, 12 - n); if (got <= 0) { _over = true; return 0; } n += got; }
                _left = (head[4] << 24) | (head[5] << 16) | (head[6] << 8) | head[7];
                if (head[8] != 'I' || head[9] != 'D' || head[10] != 'A' || head[11] != 'T') { _over = true; return 0; }
            }
            int read = _from.Read(buffer, offset, Math.Min(count, _left));
            if (read <= 0) { _over = true; return 0; }
            _left -= read;
            return read;
        }
        public override bool CanRead { get { return true; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } } public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); } public override void SetLength(long v) { throw new NotSupportedException(); } public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); }
    }

    public WsPng(string path)
    {
        _file = new BufferedStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), 1 << 16);
        var b = new byte[8];
        Need(b, 8);
        for (; ; )
        {
            Need(b, 8);
            int length = (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
            string what = Encoding.ASCII.GetString(b, 4, 4);
            if (what == "IDAT") { _data = new BufferedStream(new Stripped(new Parts(_file, length)), 1 << 16); break; }
            var body = new byte[length + 4];
            Need(body, body.Length);
            if (what != "IHDR") continue;
            Wide = (body[0] << 24) | (body[1] << 16) | (body[2] << 8) | body[3];
            Tall = (body[4] << 24) | (body[5] << 16) | (body[6] << 8) | body[7];
            int bits = body[8], sort = body[9];
            if (bits != 8 && bits != 16 || body[12] != 0 || sort == 3) throw new Exception("a kind of PNG this does not read: " + path);
            Bytes = bits / 8;
            Channels = sort == 0 ? 1 : sort == 2 ? 3 : sort == 4 ? 2 : 4;
        }
        _before = new byte[Wide * Channels * Bytes];
        _row = new byte[_before.Length];
    }

    // (The two bytes a zlib stream begins with, which the framework's own reader does not want.)
    sealed class Stripped : DeflateStream { public Stripped(Stream from) : base(Skip(from), CompressionMode.Decompress) { } static Stream Skip(Stream s) { var b = new byte[2]; int n = 0; while (n < 2) n += s.Read(b, n, 2 - n); return s; } }

    void Need(byte[] into, int count) { for (int n = 0; n < count;) { int got = _file.Read(into, n, count - n); if (got <= 0) throw new Exception("the PNG ends early"); n += got; } }

    public byte[] Next()
    {
        int filter = _data.ReadByte(), step = Channels * Bytes, length = _row.Length;
        byte[] row = _before, above = _row;         // (the row before last is written over)
        for (int n = 0; n < length;) { int got = _data.Read(row, n, length - n); if (got <= 0) throw new Exception("the PNG ends early"); n += got; }
        switch (filter)
        {
            case 1: for (int n = step; n < length; n++) row[n] = (byte)(row[n] + row[n - step]); break;
            case 2: for (int n = 0; n < length; n++) row[n] = (byte)(row[n] + above[n]); break;
            case 3: for (int n = 0; n < length; n++) row[n] = (byte)(row[n] + (((n >= step ? row[n - step] : 0) + above[n]) >> 1)); break;
            case 4:
                for (int n = 0; n < length; n++)
                {
                    int a = n >= step ? row[n - step] : 0, b = above[n], c = n >= step ? above[n - step] : 0, p = a + b - c;
                    int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    row[n] = (byte)(row[n] + (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
                }
                break;
        }
        _before = above;
        _row = row;
        return row;
    }

    public void Dispose() { _file.Dispose(); }
}

public sealed class WsSurveyWork
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static int _faults;
    static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }
    static void Must(bool holds, string what) { if (!holds) _faults++; Say((holds ? "  ok     " : "  FAULT  ") + what); }
    static T Need<T>(T found, string what) where T : class { if (found == null) throw new Exception("not found in the plugin: " + what); return found; }

    static Type _survey, _words, _plants, _told, _sunPath, _sunClock;
    static MethodInfo _resolve, _count, _updateFrom, _lowGroundIs, _way, _firstWay, _reset;
    static FieldInfo _now;
    static object _lines;
    static readonly Dictionary<string, WsVoxel> Voxels = new Dictionary<string, WsVoxel>();

    public static int Run(Assembly plugin, Dictionary<string, string> given)
    {
        _survey = plugin.GetType("WeatherSurfaces.GroundSurvey", true);
        _words = plugin.GetType("WeatherSurfaces.GroundWords", true);
        _plants = plugin.GetType("WeatherSurfaces.GroundPlants", true);
        _told = plugin.GetType("WeatherSurfaces.ToldGround", true);
        _sunPath = plugin.GetType("WeatherSurfaces.SunPath", true);
        _sunClock = plugin.GetType("WeatherSurfaces.SunClock", true);
        _resolve = Need(_words.GetMethod("Resolve", All), "GroundWords.Resolve");
        _count = Need(_words.GetMethod("Count", All), "GroundWords.Count");
        _updateFrom = Need(_survey.GetMethod("UpdateFrom", All), "GroundSurvey.UpdateFrom");
        _lowGroundIs = Need(_survey.GetMethod("LowGroundIs", All), "GroundSurvey.LowGroundIs");
        _way = Need(_survey.GetMethod("Way", All), "GroundSurvey.Way");
        _firstWay = Need(_survey.GetMethod("FirstWay", All), "GroundSurvey.FirstWay");
        _reset = Need(_survey.GetMethod("Reset", All), "GroundSurvey.Reset");
        _now = Need(_survey.GetField("_now", All), "GroundSurvey._now");

        string content = Path.Combine(Path.GetDirectoryName(given["gameBin"]), "Content");
        if (given["overrides"].Length > 0)
        {
            var wrong = new List<string>();
            _lines = Need(_words.GetMethod("Read", All), "GroundWords.Read").Invoke(null, new object[] { File.ReadAllText(given["overrides"]), wrong });
            Say("overrides: " + ((ICollection)_lines).Count + " lines from " + given["overrides"] + (wrong.Count > 0 ? "; not understood: " + string.Join("; ", wrong.ToArray()) : ""));
        }

        // Every material first (a mod's own stand in for the game's of the same name), and then the planets.
        foreach (string f in new[] { "VoxelMaterials_asteroids.sbc", "VoxelMaterials_planetary.sbc" }) WsDefs.Voxels(Path.Combine(content, "Data", f), Voxels);
        var planets = new List<WsPlanet>();
        WsDefs.Planets(Path.Combine(content, "Data", "PlanetGeneratorDefinitions.sbc"), "the game", null, planets);
        var modVoxels = new Dictionary<string, Dictionary<string, WsVoxel>>();
        foreach (string mod in given["mods"].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string root = Path.Combine(given["modsFolder"], mod);
            if (!Directory.Exists(root)) { Say("(mod " + mod + " is not installed)"); continue; }
            var own = modVoxels[mod] = new Dictionary<string, WsVoxel>();
            foreach (string f in Directory.GetFiles(Path.Combine(root, "Data"), "*.sbc", SearchOption.AllDirectories)) { WsDefs.Voxels(f, own); WsDefs.Planets(f, mod, root, planets); }
        }

        var only = new HashSet<string>(given["only"].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        if (given["check"] == "1") { Checks(planets, modVoxels, content); return _faults; }

        foreach (WsPlanet p in planets)
        {
            if (p.Name.IndexOf("Tutorial", StringComparison.Ordinal) >= 0 || p.Name == "SystemTestMap" || (only.Count > 0 && !only.Contains(p.Name) && !only.Contains(p.Name + "@" + p.Mod))) continue;
            var ground = new WsGround(p, Own(p, modVoxels), content);
            Say("");
            Say("==== " + p.Name + " (" + (p.ModRoot == null ? "the game's own" : "mod " + p.Mod) + "), taken with a radius of " + (p.Radius / 1000f).ToString("0.#", CultureInfo.InvariantCulture) + " km");
            if (!ground.Load()) Say("  it has no map files of its own" + (ground.Missing != null ? " (" + ground.Missing + ")" : "") + ": its surfaces are listed from its definition alone");
            else
            {
                string path0 = given["save"].Length > 0 ? Path.Combine(given["save"], (p.ModRoot == null ? "" : p.Mod + "-") + p.Name) : null;
                MethodInfo save = Need(_survey.GetMethod("Save", All), "GroundSurvey.Save");
                object survey = ground.Survey(1000.0, delegate(object early, string stage)
                {
                    if (path0 != null && given["stages"] == "1") save.Invoke(early, new object[] { path0 + "." + stage.ToLowerInvariant() + ".ground" });
                });
                Say((string)_survey.GetMethod("Report", All).Invoke(survey, null));
                Numbers(survey);
                if (path0 != null)
                {
                    string path = path0 + ".ground";
                    save.Invoke(survey, new object[] { path });
                    Say("  file: " + path);
                }
                if (given["pictures"].Length > 0)
                {
                    string path = Path.Combine(given["pictures"], "survey-" + (p.ModRoot == null ? "" : p.Mod + "-") + p.Name + ".png");
                    WsSheet.Draw(_survey, survey, path, p.Name + (p.ModRoot == null ? "" : " (" + p.Mod + ")"));
                    Say("  picture: " + path);
                }
            }

            ground.Unmet();
        }

        return _faults;
    }

    static Dictionary<string, WsVoxel> Own(WsPlanet p, Dictionary<string, Dictionary<string, WsVoxel>> mods)
    {
        Dictionary<string, WsVoxel> own;
        return mods.TryGetValue(p.Mod, out own) ? own : new Dictionary<string, WsVoxel>();
    }

    public static float[] Field(object survey, string name) { return (float[])Need(_survey.GetField(name, All), "GroundSurvey." + name).GetValue(survey); }

    // The survey's fields in a few numbers each, so that one gone wrong is seen.
    static void Numbers(object survey)
    {
        var text = new StringBuilder("  the fields, at their least, a tenth up, the middle, nine tenths up, the greatest: ");
        foreach (string name in new[] { "Height", "Relief", "Steep", "SlopeE", "SlopeN", "Heats", "Water", "Rough", "Dust", "Bright", "Frozen", "Trees" })
        {
            var sorted = (float[])Field(survey, name).Clone();
            Array.Sort(sorted);
            string form = name == "Height" || name == "Relief" ? "0" : "0.00";
            text.Append("\r\n    ").Append(name.PadRight(8));
            foreach (double at in new[] { 0.0, 0.1, 0.5, 0.9, 1.0 }) text.Append(' ').Append(sorted[(int)(at * (sorted.Length - 1))].ToString(form, CultureInfo.InvariantCulture).PadLeft(8));
        }
        Say(text.ToString());
    }

    // ---- one planet's ground, from its files -------------------------------------------------------------------------

    public sealed class WsGround
    {
        readonly WsPlanet _p;
        readonly Dictionary<string, WsVoxel> _own;
        readonly string _content;
        readonly bool _planted;
        public string Missing;
        public float LowGround;

        Vector3[] _ways;                        // every spot the survey asks for, in the order it asks for them
        public float[] Heights, Steeps;         // metres from the middle, metres up a metre
        public long[] Keys;
        readonly List<KeyValuePair<string, long>> _surfaces = new List<KeyValuePair<string, long>>();       // material, sowings that apply
        readonly Dictionary<string, long> _index = new Dictionary<string, long>();
        int _asked;

        static readonly Dictionary<string, float> Sizes = new Dictionary<string, float>
        {
            { "Moon", 9500f }, { "Europa", 9500f }, { "Titan", 9500f }, { "Triton", 40127f }, { "Pertam", 30000f }, { "Satreus", 120000f }, { "Komorebi", 250000f }, { "Pertam@2861576305", 500000f }
        };

        public WsGround(WsPlanet p, Dictionary<string, WsVoxel> own, string content)
        {
            _p = p;
            _own = own;
            _content = content;
            float radius;
            p.Radius = Sizes.TryGetValue(p.Name + "@" + p.Mod, out radius) || Sizes.TryGetValue(p.Name, out radius) ? radius : 60000f;
            object any = Activator.CreateInstance(_plants);
            foreach (WsRule sown in p.Sown) Add(ref any, sown);
            _planted = (float)_plants.GetField("Trees", All).GetValue(any) > 0f;
        }

        static void Add(ref object plants, WsRule sown)
        {
            foreach (var item in sown.Items)
            {
                var args = new object[] { plants, item.Key, item.Value.Key, item.Value.Value };
                _count.Invoke(null, args);
                plants = args[0];
            }
        }

        WsVoxel Voxel(string name)
        {
            WsVoxel v;
            return _own.TryGetValue(name, out v) || Voxels.TryGetValue(name, out v) ? v : new WsVoxel { Name = name };
        }

        // A surface: its material, and which of the maker's sowings apply to it (a bit for each).
        object Surface(string material, long sown, object overrides)
        {
            WsVoxel v = Voxel(material);
            object plants = Activator.CreateInstance(_plants);
            int apply = 0;
            for (int n = 0; n < _p.Sown.Count; n++)
                if ((sown & (1L << n)) != 0L) { Add(ref plants, _p.Sown[n]); apply++; }
            foreach (string name in new[] { "Trees", "Bushes", "Fungi", "Stones" })
            {
                FieldInfo f = _plants.GetField(name, All);
                f.SetValue(plants, (float)f.GetValue(plants) * _p.Thick / Math.Max(apply, 1));
            }
            _plants.GetField("Known", All).SetValue(plants, _planted);
            _plants.GetField("Grass", All).SetValue(plants, v.Grass);
            return _resolve.Invoke(null, new object[] { v.Name, v.Label, plants, overrides ?? _lines });
        }

        string File1(string name)
        {
            foreach (string root in new[] { _p.ModRoot, _content })
            {
                if (root == null) continue;
                string path = Path.Combine(root, "Data", "PlanetDataFiles", _p.Folder, name + ".png");
                if (File.Exists(path)) return path;
            }
            return null;
        }

        static readonly string[] Faces = { "front", "back", "left", "right", "up", "down" };

        // Works out every spot the survey will ask for, by going once through each of the planet's maps.
        public bool Load()
        {
            foreach (string face in Faces)
                if (File1(face) == null) { Missing = "no " + face + ".png in " + _p.Folder; return false; }

            int first = 128 * 64, cells = 512 * 256, spots = 5;
            _ways = new Vector3[first + cells * spots];
            for (int n = 0; n < first; n++) _ways[n] = (Vector3)_firstWay.Invoke(null, new object[] { n });
            Parallel.For(0, spots, s => { for (int n = 0; n < cells; n++) _ways[first + s * cells + n] = (Vector3)_way.Invoke(null, new object[] { n, s }); });

            int count = _ways.Length;
            var face1 = new int[count];
            var tex = new Vector2[count];
            for (int n = 0; n < count; n++)
            {
                Vector3 way = _ways[n];
                Sandbox.Engine.Voxels.Planet.MyCubemapHelpers.CalculateSampleTexcoord(ref way, out face1[n], out tex[n]);
            }

            var ratio = new float[count];
            var cos = new float[count];
            var material = new byte[count];
            var biome = new byte[count];
            Parallel.For(0, 6, f =>
            {
                var mine = new List<int>();
                for (int n = 0; n < count; n++) if (face1[n] == f) mine.Add(n);
                int[] spot = mine.ToArray();
                HeightFace(File1(Faces[f]), spot, tex, ratio, cos);
                string mats = File1(Faces[f] + "_mat");
                if (mats != null) MaterialFace(mats, spot, tex, material, biome);
            });

            Heights = new float[count];
            Steeps = new float[count];
            Keys = new long[count];
            for (int n = 0; n < count; n++)
            {
                Vector3 g = _ways[n];
                float latitude = g.Y, flat = (float)Math.Sqrt(g.X * g.X + g.Z * g.Z), longitude = flat > 0f ? -g.Z / flat : 0f;
                if (-g.X > 0f) longitude = 2f - longitude;
                Heights[n] = _p.Radius * (1f + _p.HillMin + ratio[n] * (_p.HillMax - _p.HillMin));
                float c = Math.Min(Math.Max(cos[n], 0.05f), 1f);
                Steeps[n] = (float)Math.Sqrt(1f / (c * c) - 1f);

                string top;
                if (!_p.Table.TryGetValue(material[n], out top))
                {
                    List<WsRule> rules;
                    if (_p.Groups.TryGetValue(material[n], out rules))
                        foreach (WsRule rule in rules)
                            if (rule.Holds(ratio[n], latitude, longitude, cos[n])) { top = rule.Top; break; }
                    if (top == null) top = _p.Default ?? "?";
                }

                long sown = 0L;
                for (int s = 0; s < _p.Sown.Count && s < 62; s++)
                    if (_p.Sown[s].Materials.Contains(top) && _p.Sown[s].Biomes.Contains(biome[n]) && _p.Sown[s].Holds(ratio[n], latitude, longitude, cos[n])) sown |= 1L << s;
                string key = top + "|" + sown;
                long at;
                if (!_index.TryGetValue(key, out at)) { at = _surfaces.Count; _index[key] = at; _surfaces.Add(new KeyValuePair<string, long>(top, sown)); }
                Keys[n] = at;
            }

            // The low ground as the model measures it: a tenth of the way up its coarse reading.
            var sorted = new float[first];
            Array.Copy(Heights, sorted, first);
            Array.Sort(sorted);
            LowGround = sorted[first / 10];
            return true;
        }

        // The heights: the game's own curve through the sixteen points round a spot, and its slope.
        void HeightFace(string path, int[] spot, Vector2[] tex, float[] ratio, float[] cos)
        {
            using (var png = new WsPng(path))
            {
                int size = png.Wide, last = size - 1;
                float scale = (float)(Math.PI * 0.5 / size) / Math.Max(_p.HillMax - _p.HillMin, 1e-6f);
                var rows = new int[spot.Length];
                for (int n = 0; n < spot.Length; n++) rows[n] = (int)(tex[spot[n]].Y * last);
                Array.Sort(rows, spot);
                var held = new ushort[4][];
                for (int n = 0; n < 4; n++) held[n] = new ushort[size];
                int read = -1, next = 0;
                while (next < spot.Length)
                {
                    int row = rows[next], need = Math.Min(row + 2, last);
                    while (read < need)
                    {
                        read++;
                        byte[] b = png.Next();
                        ushort[] into = held[read & 3];
                        if (png.Bytes == 2) for (int x = 0, at = 0; x < size; x++, at += png.Channels * 2) into[x] = (ushort)((b[at] << 8) | b[at + 1]);
                        else for (int x = 0, at = 0; x < size; x++, at += png.Channels) into[x] = (ushort)(b[at] * 256);
                    }

                    int i = spot[next++];
                    float fx = tex[i].X * last, fy = tex[i].Y * last;
                    int px = (int)fx;
                    float s = fx - px, t = fy - row;
                    float value = 0f, dx = 0f, dy = 0f;
                    for (int j = 0; j < 4; j++)
                    {
                        ushort[] line = held[Math.Min(Math.Max(row - 1 + j, 0), last) & 3];
                        float a = line[Math.Max(px - 1, 0)], b = line[px], c = line[Math.Min(px + 1, last)], d = line[Math.Min(px + 2, last)];
                        float along = Curve(a, b, c, d, s), up = Rise(a, b, c, d, s);
                        value += along * Weight(j, t);
                        dx += up * Weight(j, t);
                        dy += along * Lean(j, t);
                    }

                    ratio[i] = value / 65535f;
                    dx /= 65535f;
                    dy /= 65535f;
                    cos[i] = scale / (float)Math.Sqrt(dx * dx + dy * dy + scale * scale);
                }
            }
        }

        static float Weight(int n, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return n == 0 ? 0.5f * (-t + 2f * t2 - t3) : n == 1 ? 0.5f * (2f - 5f * t2 + 3f * t3) : n == 2 ? 0.5f * (t + 4f * t2 - 3f * t3) : 0.5f * (t3 - t2);
        }

        static float Lean(int n, float t)
        {
            float t2 = t * t;
            return n == 0 ? 0.5f * (-1f + 4f * t - 3f * t2) : n == 1 ? 0.5f * (-10f * t + 9f * t2) : n == 2 ? 0.5f * (1f + 8f * t - 9f * t2) : 0.5f * (3f * t2 - 2f * t);
        }

        static float Curve(float a, float b, float c, float d, float s) { return a * Weight(0, s) + b * Weight(1, s) + c * Weight(2, s) + d * Weight(3, s); }
        static float Rise(float a, float b, float c, float d, float s) { return a * Lean(0, s) + b * Lean(1, s) + c * Lean(2, s) + d * Lean(3, s); }

        // The rule of the ground (red) and the part of the planet (green) at each spot.
        static void MaterialFace(string path, int[] spot, Vector2[] tex, byte[] material, byte[] biome)
        {
            using (var png = new WsPng(path))
            {
                int size = png.Wide, read = -1, step = png.Channels * png.Bytes;
                var rows = new int[spot.Length];
                for (int n = 0; n < spot.Length; n++) rows[n] = (int)(size * tex[spot[n]].Y);
                Array.Sort(rows, spot);
                byte[] b = null;
                for (int n = 0; n < spot.Length; n++)
                {
                    while (read < rows[n]) { read++; b = png.Next(); }
                    int at = (int)(size * tex[spot[n]].X) * step;
                    material[spot[n]] = b[at];
                    if (png.Channels >= 3) biome[spot[n]] = b[at + png.Bytes];
                }
            }
        }

        /// <summary>How much of the map each material is, in hundredths, counting the middle of every cell the same: as the weather model's own line in the game's log counts them.</summary>
        public Dictionary<string, double> ByCells()
        {
            var count = new Dictionary<string, double>();
            for (int n = 128 * 64; n < 128 * 64 + 512 * 256; n++)
            {
                string name = _surfaces[(int)Keys[n]].Key;
                double so;
                count.TryGetValue(name, out so);
                count[name] = so + 100.0 / (512 * 256);
            }
            return count;
        }

        // ---- the survey run on it ----

        public void Tell(Vector3 way, out float height, out float steep, out long surface)
        {
            if (Vector3.DistanceSquared(way, _ways[_asked]) > 1e-10f) throw new Exception("the survey asked for another spot than the next one in its order");
            height = Heights[_asked];
            steep = Steeps[_asked];
            surface = Keys[_asked];
            _asked++;
        }

        public object Make(long surface, object overrides)
        {
            return Surface(_surfaces[(int)surface].Key, _surfaces[(int)surface].Value, ((ICollection)overrides).Count > 0 ? overrides : null);
        }

        public object Source()
        {
            object source = Activator.CreateInstance(_told);
            _told.GetField("Key", All).SetValue(source, (long)(_p.Name + _p.Mod).GetHashCode());
            _told.GetField("Name", All).SetValue(source, _p.Name);
            _told.GetField("Kind", All).SetValue(source, _p.Name);
            _told.GetField("Radius", All).SetValue(source, _p.Radius);
            FieldInfo told = _told.GetField("Told", All), made = _told.GetField("Made", All);
            told.SetValue(source, Delegate.CreateDelegate(told.FieldType, this, GetType().GetMethod("Tell")));
            made.SetValue(source, Delegate.CreateDelegate(made.FieldType, this, GetType().GetMethod("Make")));
            _asked = 0;
            return source;
        }

        public static object Now { get { return _now.GetValue(null); } }
        public static string Stage(object survey) { return _survey.GetField("Stage", All).GetValue(survey).ToString(); }
        public long Key { get { return (long)(_p.Name + _p.Mod).GetHashCode(); } }
        public void Step(object source, double milliseconds) { _updateFrom.Invoke(null, new object[] { source, true, milliseconds }); }
        public void Low() { _lowGroundIs.Invoke(null, new object[] { Key, LowGround }); }

        // The whole reading, from nothing to done, as the game would do it. `early` is told each reading that is given out before the last, and what it is called.
        public object Survey(double milliseconds, Action<object, string> early = null)
        {
            _reset.Invoke(null, null);
            object source = Source();
            Step(source, milliseconds);
            Low();
            var clock = Stopwatch.StartNew();
            object told = null;
            while (Now == null || Stage(Now) != "Done")
            {
                Step(source, milliseconds);
                object now = Now;
                if (early != null && now != null && !ReferenceEquals(now, told) && Stage(now) != "Done") { early(now, Stage(now)); told = now; }
                Thread.Sleep(0);
                if (clock.Elapsed.TotalSeconds > 120.0) throw new Exception("the survey was not done after two minutes");
            }
            return Now;
        }

        // The materials it names that its maps never show (or all of them, without maps), with each thing that may grow on them.
        public void Unmet()
        {
            var met = new HashSet<string>();
            if (Keys != null) foreach (var s in _surfaces) met.Add(s.Key);
            var lines = new List<string>();
            foreach (string name in _p.Named)
            {
                if (met.Contains(name)) continue;
                var ways = new List<long> { 0L };
                foreach (int part in Biomes(name))
                {
                    long sown = 0L;
                    for (int s = 0; s < _p.Sown.Count && s < 62; s++) if (_p.Sown[s].Materials.Contains(name) && _p.Sown[s].Biomes.Contains(part)) sown |= 1L << s;
                    if (!ways.Contains(sown)) ways.Add(sown);
                }

                string before = null;
                foreach (long sown in ways)
                {
                    object surface = Surface(name, sown, null);
                    Type t = surface.GetType();
                    string line = t.GetField("Name", All).GetValue(surface) + " [" + t.GetField("Label", All).GetValue(surface) + "] = " + t.GetField("Called", All).GetValue(surface) + ", by " + t.GetField("Why", All).GetValue(surface) + ": " + t.GetField("Nature", All).GetValue(surface);
                    if (line != before) lines.Add(line);
                    before = line;
                }
            }

            if (lines.Count == 0) return;
            Say(Keys != null ? "  named in its definition and never met on its maps:" : "  its surfaces, with each thing that may grow on them:");
            foreach (string line in lines) Say("            " + line);
        }

        IEnumerable<int> Biomes(string material)
        {
            var parts = new SortedSet<int>();
            foreach (WsRule s in _p.Sown) if (s.Materials.Contains(material)) foreach (int b in s.Biomes) parts.Add(b);
            return parts;
        }
    }

    // ---- the checks ---------------------------------------------------------------------------------------------------

    static void Checks(List<WsPlanet> planets, Dictionary<string, Dictionary<string, WsVoxel>> mods, string content)
    {
        WsChecks.Words(_words, _plants, Must, Say);
        WsChecks.Sun(_sunPath, _sunClock, Must, Say);
        WsPlanet earth = planets.Find(p => p.Name == "EarthLike" && p.ModRoot == null);
        var ground = new WsGround(earth, Own(earth, mods), content);
        if (!ground.Load()) { Must(false, "the stock planet's map files are there: " + ground.Missing); return; }
        WsChecks.Reading(_survey, ground, Must, Say);
    }
}

public static class WsChecks
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static object Get(object of, string name) { return of.GetType().GetField(name, All).GetValue(of); }
    static float Num(object nature, string name) { return (float)Get(nature, name); }

    // ---- what names are taken to mean: the ones that have gone wrong before, and the rules they stand for --------------

    public static void Words(Type words, Type plants, Action<bool, string> must, Action<string> say)
    {
        say("names:");
        MethodInfo resolve = words.GetMethod("Resolve", All), read = words.GetMethod("Read", All);
        Func<string, string, float, object, object> tell = delegate (string name, string label, float trees, object lines)
        {
            object p = Activator.CreateInstance(plants);
            plants.GetField("Known", All).SetValue(p, trees >= 0f);
            plants.GetField("Trees", All).SetValue(p, Math.Max(trees, 0f));
            return resolve.Invoke(null, new object[] { name, label, p, lines });
        };

        // name, label, trees planted (below 0: nobody says), what it must be called, the evidence that must decide
        string[][] wanted =
        {
            new[] { "Gold_01", "Stone", "-1", "ore", "Name" },
            new[] { "Mold_Green", "Grass", "-1", "fungus", "Name" },
            new[] { "Grass_old", "Grass", "-1", "old grass", "Name" },
            new[] { "Stone_old", "Stone", "-1", "rock", "Name" },
            new[] { "IceMuddy", "Ice", "-1", "muddy ice", "Name" },
            new[] { "Salt_Flats_01", "Snow", "-1", "salt", "Name" },
            new[] { "AcidLake", "YellowGrass", "-1", "acid water", "Name" },
            new[] { "Basalt_01", "Stone", "-1", "basalt", "Name" },
            new[] { "Cobaltite", "Stone", "-1", "", "Label" },
            new[] { "CrackedSoil", "Soil", "-1", "cracked soil", "Name" },
            new[] { "Ground_red_Satreus", "MarsSoil", "-1", "martian soil", "Label" },
            new[] { "MuddyDirtBare", "MuddyDirtBare", "-1", "bare muddy soil", "Name" },
            new[] { "Green_02_bare", "GrassDry", "0", "bare dry grass", "Label" },
            new[] { "DesertRocks", "Rock", "-1", "desert rock", "Name" },
            new[] { "Redsand", "Grass", "-1", "sand", "Name" },
            new[] { "Tellus_Forest", "Grass", "-1", "forest", "Name" },
            new[] { "Green_05", "DryGrass", "0.6", "forest", "Plants" },
            new[] { "Green_07", "Soil", "0", "soil", "Label" },
            new[] { "Zog_12", "", "-1", "unknown ground", "None" }
        };
        foreach (string[] row in wanted)
        {
            object s = tell(row[0], row[1], float.Parse(row[2], CultureInfo.InvariantCulture), null);
            string called = (string)Get(s, "Called"), by = Get(s, "By").ToString();
            must((row[3].Length == 0 || called == row[3]) && by == row[4], row[0] + " [" + row[1] + "] is " + called + ", by " + by + (called == row[3] || row[3].Length == 0 ? "" : " (it should be " + row[3] + ", by " + row[4] + ")"));
        }

        object forest = Get(tell("Woods", "DryGrass", 0.6f, null), "Nature"), dry = Get(tell("Grass_old", "DryGrass", -1f, null), "Nature"), muddy = Get(tell("IceMuddy", "Ice", -1f, null), "Nature"), ice = Get(tell("Ice", "Ice", -1f, null), "Nature");
        must(Num(forest, "Water") > 2f * Num(dry, "Water") && Num(forest, "Rough") > Num(dry, "Rough") + 0.3f && Num(forest, "Heats") < Num(dry, "Heats") - 0.2f && Num(forest, "Trees") > 0.9f,
            "a forest is not dry grass: " + forest + "; against " + dry);
        must(Num(muddy, "Frozen") > 0.5f && Num(muddy, "Frozen") < 1f && Num(ice, "Frozen") == 1f, "muddy ice is ice, with some mud in it: " + muddy);

        object mud = Get(tell("MuddyDirtBare", "MuddyDirtBare", -1f, null), "Nature"), mars = Get(tell("MarsSoil", "MarsSoil", -1f, null), "Nature");
        must(Num(mud, "Dust") < 0.1f && Num(mud, "Water") > 0.5f, "there is no dust to speak of on mud: " + mud);
        must(Num(mars, "Water") < 0.16f && Num(mars, "Dust") > 0.5f, "the soil of Mars is dry and dusty: " + mars);

        var wrong = new List<string>();
        object over = read.Invoke(null, new object[] { "# a remark\r\nGreen_* = forest\r\nGreen_07 = dry grass, water 0.2 # and one for one surface\r\nSalt_Flats_* = dust 0.2\r\nnonsense\r\nRock = blorp\r\n", wrong });
        object a = tell("Green_05", "DryGrass", -1f, over), b = tell("green_07", "Soil", -1f, over), c = tell("Salt_Flats_01", "Snow", -1f, over), d = tell("Rock", "Rock", -1f, over);
        must((string)Get(a, "Called") == "forest" && Get(a, "By").ToString() == "Override" && (string)Get(b, "Called") == "dry grass" && Num(Get(b, "Nature"), "Water") == 0.2f,
            "a planet's file comes before everything, a later line before an earlier one, whatever the case: Green_05 is " + Get(a, "Called") + ", green_07 is " + Get(b, "Called") + " with water " + Num(Get(b, "Nature"), "Water"));
        must((string)Get(c, "Called") == "salt" && Num(Get(c, "Nature"), "Dust") == 0.2f && Get(d, "By").ToString() == "Name", "a line may set one number and leave the rest; a line that says nothing is passed over");
        must(wrong.Count == 3, "what cannot be read in it is named: " + string.Join("; ", wrong.ToArray()));
    }

    // ---- the sun's path against the game's own sums ----------------------------------------------------------------------

    static Vector3D Game(Vector3 first, double seconds, float interval, out Vector3 axis)
    {
        VRage.Game.MySunProperties p = VRage.Game.MySunProperties.Default;
        p.BaseSunDirectionNormalized = first;
        axis = p.SunRotationAxis;
        float angle = interval > 0f ? 6.283186f * (float)(seconds / interval) : 0f;
        Vector3 sun = Vector3.Transform(first, Matrix.CreateFromAxisAngle(axis, angle));
        sun.Normalize();
        return sun;
    }

    public static void Sun(Type pathType, Type clockType, Action<bool, string> must, Action<string> say)
    {
        say("the sun's path:");
        ConstructorInfo make = pathType.GetConstructor(All, null, new[] { typeof(Vector3D), typeof(Vector3D), typeof(double) }, null);
        MethodInfo at = pathType.GetMethod("At", All), mean = pathType.GetMethod("MeanSun", All), turning = pathType.GetMethod("Turning", All), spin = pathType.GetMethod("Spin", All), lat = pathType.GetMethod("SunLatitude", All);
        var chance = new Random(12345);
        double worst = 0.0;
        for (int n = 0; n < 4000; n++)
        {
            Vector3 first = n == 0 ? new Vector3(0f, 0f, 1f) : n == 1 ? new Vector3(0.33946735f, 0.70979536f, -0.61721337f) : n == 2 ? Vector3.Up : Vector3.Normalize(new Vector3((float)chance.NextDouble() - 0.5f, (float)chance.NextDouble() - 0.5f, (float)chance.NextDouble() - 0.5f));
            float interval = 60f * (float)(5.0 + chance.NextDouble() * 1000.0);
            double seconds = chance.NextDouble() * interval * 30.0;
            Vector3 axis;
            Vector3D game = Game(first, seconds, interval, out axis);
            object path = make.Invoke(new object[] { (Vector3D)axis, (Vector3D)first, (double)interval });
            worst = Math.Max(worst, Vector3D.Distance(game, (Vector3D)at.Invoke(path, new object[] { seconds })));
        }
        must(worst < 5e-5, "it goes where the game's own sums put the sun (its own axis, its own turning), for 4000 first directions, days and times: at most " + worst.ToString("0.0e0", CultureInfo.InvariantCulture) + " apart");

        // Three worlds as the game itself saved them: the first direction, minutes to a day, the world's clock in ticks, and where the sun stood.
        double[][] saved =
        {
            new[] { 0.0, 0, 1, 119.999992, 4643200000.0, 0.394198626, 0, 0.919025242 },
            new[] { 0.0, 0, 1, 501.999268, 22929763360000.0, 0.7209604, 0, 0.6929763 }
        };
        foreach (double[] s in saved)
        {
            Vector3 axis, first = new Vector3((float)s[0], (float)s[1], (float)s[2]);
            Game(first, 0.0, 1f, out axis);
            object path = make.Invoke(new object[] { (Vector3D)axis, (Vector3D)first, s[3] * 60.0 });
            var stood = new Vector3D(s[5], s[6], s[7]);
            double apart = Vector3D.Distance(stood, (Vector3D)at.Invoke(path, new object[] { s[4] / 1e7 }));
            must(apart < 0.002, "a saved world's sun, after " + (s[4] / 1e7 / 60.0 / s[3]).ToString("0.00", CultureInfo.InvariantCulture) + " days of " + s[3].ToString("0", CultureInfo.InvariantCulture) + " min, is where its save has it: " + apart.ToString("0.00000", CultureInfo.InvariantCulture) + " apart");
        }

        // The mean sun by its formula, against the day added up.
        double off = 0.0;
        var leaning = make.Invoke(new object[] { Vector3D.Up, new Vector3D(Math.Cos(0.4), Math.Sin(0.4), 0.0), 7200.0 });      // (a sun that stays 23 degrees north)
        foreach (object path in new[] { pathType.GetField("MadeUp", All).GetValue(null), leaning })
        {
            for (int n = 0; n < 60; n++)
            {
                double up = (n + 0.5) / 30.0 - 1.0, round = n * 2.4;
                var way = new Vector3D(Math.Sqrt(1.0 - up * up) * Math.Cos(round), up, Math.Sqrt(1.0 - up * up) * Math.Sin(round));
                double sum = 0.0;
                for (int k = 0; k < 2000; k++) sum += Math.Max(Vector3D.Dot(way, (Vector3D)at.Invoke(path, new object[] { k * 3.6 })), 0.0);
                off = Math.Max(off, Math.Abs(sum / 2000.0 - (double)mean.Invoke(path, new object[] { way })));
            }
        }
        must(off < 1e-3, "how much sun a place gets in a day is what the day adds up to: at most " + off.ToString("0.0e0", CultureInfo.InvariantCulture) + " apart");

        // The turning of the wind, straight from the sun's own motion: under a sun that goes round the axis at w, a thing moving at v over the ground is turned by 2 w axis x v.
        object plain = pathType.GetField("MadeUp", All).GetValue(null);
        double rate = 2.0 * Math.PI / 7200.0, wrong = 0.0, unsteady = 0.0, westward = -1.0;
        for (int n = 0; n < 1000; n++)
        {
            double up = chance.NextDouble() * 1.9 - 0.95, round = chance.NextDouble() * 6.28, cos = Math.Sqrt(1.0 - up * up);
            var way = new Vector3D(cos * Math.Cos(round), up, cos * Math.Sin(round));
            var east = new Vector3D(-Math.Sin(round), 0.0, Math.Cos(round));
            var north = new Vector3D(-up * Math.Cos(round), cos, -up * Math.Sin(round));
            double e = chance.NextDouble() * 20.0 - 10.0, nn = chance.NextDouble() * 20.0 - 10.0, f = (double)turning.Invoke(plain, new object[] { way });
            Vector3D turned = Vector3D.Cross(Vector3D.Up, east * e + north * nn) * (2.0 * rate);
            wrong = Math.Max(wrong, Math.Max(Math.Abs(Vector3D.Dot(turned, east) - f * nn), Math.Abs(Vector3D.Dot(turned, north) + f * e)));

            // The wind a slope of pressure settles to (the sums written down at SunPath.Turning): nothing pushes it any more, in the world's own directions.
            double pe = e * 1e-4, pn = nn * 1e-4, r = 1e-4, all = r * r + f * f;
            Vector3D wind = east * (-(r * pe + f * pn) / all) + north * (-(r * pn - f * pe) / all);
            Vector3D push = Vector3D.Cross(Vector3D.Up, wind) * (2.0 * rate) - wind * r - (east * pe + north * pn);
            unsteady = Math.Max(unsteady, Math.Max(Math.Abs(Vector3D.Dot(push, east)), Math.Abs(Vector3D.Dot(push, north))));

            // And where the sun goes: from the model's east to its west.
            double now = chance.NextDouble() * 7200.0;
            var sun = (Vector3D)at.Invoke(plain, new object[] { now });
            Vector3D moved = (Vector3D)at.Invoke(plain, new object[] { now + 1.0 }) - sun;
            westward = Math.Max(westward, Vector3D.Dot(Vector3D.Normalize(moved), Vector3D.Normalize(new Vector3D(-sun.Z, 0.0, sun.X))));
        }
        must(westward < -0.999, "the sun goes from the model's east to its west");
        must(unsteady < 1e-12, "the wind that a slope of pressure and a drag settle to, as it is written down there, is steady");
        must(wrong < 1e-12, "the turning of the wind has the sign it says, in the model's own east and north: east gains f x north, north loses f x east");

        object still = make.Invoke(new object[] { Vector3D.Up, Vector3D.Backward, 0.0 });
        must((float)spin.Invoke(still, new object[] { 60000f }) == 0f && (double)turning.Invoke(still, new object[] { Vector3D.Up }) == 0.0 && Vector3D.Distance((Vector3D)at.Invoke(still, new object[] { 99999.0 }), Vector3D.Backward) == 0.0
            && Math.Abs((double)lat.Invoke(still, new object[] { Vector3D.Forward }) - Math.PI) < 1e-9, "a sun that stands still has no spin and no turning, stays where it was, and the far side is half a turn from it");
        must(Math.Abs((float)spin.Invoke(plain, new object[] { 60000f }) - 1f) < 1e-5f && Math.Abs((float)spin.Invoke(plain, new object[] { 240000f }) - 4f) < 1e-4f, "the stock planet's spin is 1, and 4 on a planet four times the size with the same day");

        // The weather's clock beside the world's.
        object clock = clockType.GetConstructor(All, null, new[] { pathType, typeof(double), typeof(double), typeof(double) }, null).Invoke(new object[] { plain, 84000.0, 5000.0, 120.0 });
        Vector3D then = (Vector3D)clockType.GetMethod("At", All).Invoke(clock, new object[] { 84000.0 - 120.0 * 1800.0 }), there = (Vector3D)at.Invoke(plain, new object[] { 3200.0 });
        must(Vector3D.Distance(then, there) < 1e-9, "asked by the weather's clock, the sun a quarter of a day back is the sun a quarter of a day back");
    }

    // ---- the reading itself: the slices, the passes, the hand-over ---------------------------------------------------------

    static double Sum(object survey)
    {
        // (A sum that any change of any number in any field would change.)
        double sum = 0.0;
        int k = 0;
        foreach (string name in new[] { "Height", "Relief", "Steep", "SlopeE", "SlopeN", "Heats", "Water", "Rough", "Dust", "Bright", "Frozen", "Trees" })
        {
            float[] field = (float[])survey.GetType().GetField(name, All).GetValue(survey);
            for (int n = 0; n < field.Length; n++) sum = sum * 1.0000001 + field[n] * ((n * 31 + k * 17) % 97 + 1);
            k++;
        }
        ushort[] what = (ushort[])survey.GetType().GetField("What", All).GetValue(survey);
        for (int n = 0; n < what.Length; n++) sum += what[n] * (n % 89 + 1);
        return sum;
    }

    public static void Reading(Type surveyType, WsSurveyWork.WsGround ground, Action<bool, string> must, Action<string> say)
    {
        say("the reading, on the stock planet's own maps:");

        // This tool's reading of the maps against the game's own: what the weather model wrote in the game's log of the same planet (hundredths of its cells).
        var logged = new Dictionary<string, double> { { "Snow", 30 }, { "Stone", 14 }, { "Rocks_grass", 16 }, { "Woods_grass", 10 }, { "Ice_03", 0 }, { "Grass", 14 }, { "Grass_old", 9 }, { "DesertRocks", 2 }, { "Sand_02", 1 }, { "Soil", 1 } };
        Dictionary<string, double> here = ground.ByCells();
        var pairs = new List<string>();
        double most = 0.0;
        foreach (var one in logged)
        {
            double share;
            here.TryGetValue(one.Key, out share);
            most = Math.Max(most, Math.Abs(share - one.Value));
            pairs.Add(one.Key + " " + share.ToString("0.0", CultureInfo.InvariantCulture) + " (" + one.Value.ToString("0", CultureInfo.InvariantCulture) + ")");
        }
        must(most < 1.6 && Math.Abs(ground.LowGround - 60850f) < 60f, "its spots are the game's own: hundredths of the cells, and in brackets what the game's log gave for this planet: " + string.Join(", ", pairs.ToArray()) + "; low ground " + (ground.LowGround / 1000f).ToString("0.000", CultureInfo.InvariantCulture) + " km (60.85)");

        MethodInfo reset = surveyType.GetMethod("Reset", All), leave = surveyType.GetMethod("Leave", All), says = surveyType.GetMethod("Says", All), of = surveyType.GetMethod("Of", All), atWay = surveyType.GetMethod("At", All);
        Type record = surveyType.Assembly.GetType("WeatherSurfaces.ReloadRecord", true);

        // Once straight through, in slices of a fifth of a millisecond, noting each survey as it is given out.
        reset.Invoke(null, null);
        object source = ground.Source();
        ground.Step(source, 0.2);
        must(of.Invoke(null, new object[] { ground.Key }) == null, "after one slice there is no survey yet (" + says.Invoke(null, new object[] { ground.Key }) + ")");
        ground.Low();
        object first = WsSurveyWork.WsGround.Now;
        must(first != null && WsSurveyWork.WsGround.Stage(first) == "Coarse" && of.Invoke(null, new object[] { ground.Key }) != null && of.Invoke(null, new object[] { ground.Key + 1 }) == null,
            "as soon as the low ground is known there is a whole coarse one, and none for any other planet (" + says.Invoke(null, new object[] { ground.Key }) + ")");
        var given = new List<object> { first };
        var sums = new List<double> { Sum(first) };
        int steps = 0;
        var clock = Stopwatch.StartNew();
        while (WsSurveyWork.WsGround.Stage(WsSurveyWork.WsGround.Now) != "Done" && clock.Elapsed.TotalSeconds < 60.0)
        {
            ground.Step(source, 0.2);
            steps++;
            object now = WsSurveyWork.WsGround.Now;
            if (!ReferenceEquals(now, given[given.Count - 1]))
            {
                given.Add(now);
                sums.Add(Sum(now));
                say("         given out after " + steps + " slices: " + says.Invoke(null, new object[] { ground.Key }));
            }
        }
        must(given.Count == 3 && WsSurveyWork.WsGround.Stage(given[1]) == "Refining" && WsSurveyWork.WsGround.Stage(given[2]) == "Done", "it was given out three times: coarse, refining, done");
        bool whole = true;
        for (int n = 0; n < given.Count; n++) whole &= Sum(given[n]) == sums[n];
        must(whole, "none of them was changed after it was given out");
        object done = given[given.Count - 1];
        int told = 0;
        foreach (int n in (int[])surveyType.GetField("ByEvidence", All).GetValue(done)) told += n;
        must(told == 512 * 256, "every cell has its evidence counted (" + told + ")");

        // Once more, with a hot reload in the middle of the third pass (the same classes stand in for the new copy's).
        reset.Invoke(null, null);
        source = ground.Source();
        ground.Step(source, 1000.0);
        ground.Low();
        for (int n = 0; n < 3; n++) { ground.Step(source, 1000.0); Wait(surveyType); }
        ground.Step(source, 5.0);
        string half = (string)says.Invoke(null, new object[] { ground.Key });
        leave.Invoke(null, null);
        reset.Invoke(null, null);
        record.GetMethod("Send", All).Invoke(null, null);
        record.GetMethod("Arrive", All).Invoke(null, null);
        must(WsSurveyWork.WsGround.Now == null, "after the unload nothing of it is left (" + half + ")");
        ground.Step(source, 0.0);
        ground.Low();
        object after = WsSurveyWork.WsGround.Now;
        must(after != null && WsSurveyWork.WsGround.Stage(after) == "Refining", "the next copy gives out what was read at once (" + says.Invoke(null, new object[] { ground.Key }) + ")");
        clock.Restart();
        while (WsSurveyWork.WsGround.Stage(WsSurveyWork.WsGround.Now) != "Done" && clock.Elapsed.TotalSeconds < 60.0) ground.Step(source, 1.0);
        must(Sum(WsSurveyWork.WsGround.Now) == Sum(done), "and ends with the very same survey, number for number");

        // To a file and back.
        string file = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "check.ground");
        surveyType.GetMethod("Save", All).Invoke(done, new object[] { file });
        object back = surveyType.GetMethod("Open", All).Invoke(null, new object[] { file, 77L });
        must(Sum(back) == Sum(done) && (long)Get(back, "Key") == 77L && ReferenceEquals(of.Invoke(null, new object[] { 77L }), back), "written to a file and read again it is the same, number for number");

        // The slopes, against the heights they are of: which way is east, which way is north, and how steep.
        float radius = (float)surveyType.GetField("Radius", All).GetValue(done);
        double worst = 0.0, size = 0.0;
        int count = 0;
        for (int y = 24; y < 232; y += 7)
        {
            for (int x = 0; x < 512; x += 11)
            {
                double lat = (0.5 - (y + 0.5) / 256.0) * Math.PI, lon = (x + 0.5) / 512.0 * 2.0 * Math.PI - Math.PI;
                var way = new Vector3D(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), Math.Cos(lat) * Math.Sin(lon));
                var east = new Vector3D(-Math.Sin(lon), 0.0, Math.Cos(lon));
                var north = new Vector3D(-Math.Sin(lat) * Math.Cos(lon), Math.Cos(lat), -Math.Sin(lat) * Math.Sin(lon));
                double wide = 2.0 * Math.PI * Math.Cos(lat) / 512.0, tall = Math.PI / 256.0;
                double e = (H(atWay, done, way + east * wide) - H(atWay, done, way - east * wide)) / (2.0 * wide * radius), nn = (H(atWay, done, way + north * tall) - H(atWay, done, way - north * tall)) / (2.0 * tall * radius);
                int at = x + y * 512;
                double es = ((float[])surveyType.GetField("SlopeE", All).GetValue(done))[at], ns = ((float[])surveyType.GetField("SlopeN", All).GetValue(done))[at];
                int reach = Math.Max((int)Math.Round(1.0 / Math.Cos(lat)), 1);
                if (reach == 1) { worst += Math.Abs(e - es); size += Math.Abs(es); }
                worst += Math.Abs(nn - ns);
                size += Math.Abs(ns);
                count++;
            }
        }
        must(worst < 0.05 * size, "the slopes to the east and to the north are the rise of its heights that way, in the world's own directions (" + count + " places: off by " + (100.0 * worst / size).ToString("0.0", CultureInfo.InvariantCulture) + "% of the slope on the average)");
        reset.Invoke(null, null);
    }

    static double H(MethodInfo at, object survey, Vector3D way)
    {
        object point = at.Invoke(survey, new object[] { (Vector3)Vector3D.Normalize(way) });
        return (float)point.GetType().GetField("Height", All).GetValue(point);
    }

    static void Wait(Type surveyType)
    {
        object work = surveyType.GetField("_work", All).GetValue(null);
        FieldInfo adding = work.GetType().GetField("Adding", All);
        while ((bool)adding.GetValue(work)) Thread.Sleep(1);
    }
}

// The sheet of maps: what the survey holds, a panel to each field, north at the top.
public static class WsSheet
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static readonly float[][] Ramp = { new[] { 0.267f, 0.005f, 0.329f }, new[] { 0.231f, 0.318f, 0.545f }, new[] { 0.129f, 0.569f, 0.549f }, new[] { 0.369f, 0.788f, 0.384f }, new[] { 0.993f, 0.906f, 0.144f } };

    static int Colour(float r, float g, float b) { return unchecked((int)0xFF000000) | (Byte(r) << 16) | (Byte(g) << 8) | Byte(b); }
    static int Byte(float v) { return (int)(Math.Min(Math.Max(v, 0f), 1f) * 255f + 0.5f); }
    static int Shade(float v)
    {
        v = Math.Min(Math.Max(v, 0f), 1f) * 4f;
        int n = Math.Min((int)v, 3);
        float f = v - n;
        return Colour(Ramp[n][0] + (Ramp[n + 1][0] - Ramp[n][0]) * f, Ramp[n][1] + (Ramp[n + 1][1] - Ramp[n][1]) * f, Ramp[n][2] + (Ramp[n + 1][2] - Ramp[n][2]) * f);
    }

    public static void Draw(Type type, object survey, string path, string title)
    {
        Func<string, float[]> f = delegate (string name) { return (float[])type.GetField(name, All).GetValue(survey); };
        float[] height = f("Height"), relief = f("Relief"), steep = f("Steep"), slopeE = f("SlopeE"), slopeN = f("SlopeN"), heats = f("Heats"), water = f("Water"), rough = f("Rough"), dust = f("Dust"), bright = f("Bright"), frozen = f("Frozen"), trees = f("Trees");
        ushort[] what = (ushort[])type.GetField("What", All).GetValue(survey);
        Array surfaces = (Array)type.GetField("Surfaces", All).GetValue(survey);
        var by = new int[surfaces.Length];
        for (int n = 0; n < by.Length; n++) { object s = surfaces.GetValue(n); by[n] = (int)s.GetType().GetField("By", All).GetValue(s); }
        int[] kinds = { Colour(1f, 1f, 1f), Colour(0.2f, 0.6f, 0.9f), Colour(0.2f, 0.75f, 0.3f), Colour(0.95f, 0.6f, 0.1f), Colour(0.9f, 0.1f, 0.1f) };

        const int W = 512, H = 256, Gap = 22;
        float top = 1f;
        foreach (float h in height) top = Math.Max(top, h);
        var names = new[] { "roughly as it would look (light from the north-west)",
            "height over the low ground, 0 to " + top.ToString("0", CultureInfo.InvariantCulture) + " m", "steepness of the ground itself, 0 to 1 (45 degrees)",
            "heats: 0 to 1", "water given to the air: 0 to 1", "rough: 0 to 1", "loose dust: 0 to 1", "bright: 0 to 1", "frozen: 0 to 1", "trees: 0 to 1", "told by: blue name, green plants, orange label, white the planet's file, red nothing", "rise to the east, -0.5 to 0.5 (yellow: rising eastward)" };
        var panels = new Func<int, int>[]
        {
            delegate (int n) { return Look(heats[n], water[n], dust[n], bright[n], frozen[n], trees[n], Math.Min(Math.Max(1f + 1.2f * (slopeE[n] - slopeN[n]), 0.55f), 1.4f)); },
            delegate (int n) { return Shade(height[n] / top); }, delegate (int n) { return Shade(steep[n]); },
            delegate (int n) { return Shade(heats[n]); }, delegate (int n) { return Shade(water[n]); }, delegate (int n) { return Shade(rough[n]); }, delegate (int n) { return Shade(dust[n]); }, delegate (int n) { return Shade(bright[n]); },
            delegate (int n) { return Shade(frozen[n]); }, delegate (int n) { return Shade(trees[n]); }, delegate (int n) { return kinds[by[what[n]]]; }, delegate (int n) { return Shade(0.5f + slopeE[n]); }
        };

        using (var sheet = new Bitmap(W * 3 + 8, (H + Gap) * 4 + 26, PixelFormat.Format32bppArgb))
        using (Graphics g = Graphics.FromImage(sheet))
        using (var font = new Font("Segoe UI", 8f))
        {
            g.Clear(System.Drawing.Color.FromArgb(24, 24, 26));
            g.DrawString(title + ": the ground as surveyed (north at the top, the middle of each map is the world's +X side)", font, Brushes.White, 2f, 4f);
            var pixels = new int[W * H];
            for (int p = 0; p < panels.Length; p++)
            {
                for (int n = 0; n < pixels.Length; n++) pixels[n] = panels[p](n);
                using (var map = new Bitmap(W, H, PixelFormat.Format32bppArgb))
                {
                    BitmapData data = map.LockBits(new System.Drawing.Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
                    map.UnlockBits(data);
                    int x = p % 3 * (W + 4), y = 24 + p / 3 * (H + Gap);
                    g.DrawString(names[p], font, Brushes.Gainsboro, x + 1f, y + 2f);
                    g.DrawImageUnscaled(map, x, y + 18);
                }
            }
            sheet.Save(path, ImageFormat.Png);
        }
    }

    // A colour from what the ground is like, to be recognised by.
    static int Look(float heats, float water, float dust, float bright, float frozen, float trees, float light)
    {
        float green = Math.Min(Math.Max((water - 0.1f) * 2f, 0f), 1f), wet = Math.Min(Math.Max((water - 0.85f) * 8f, 0f), 1f) * (1f - frozen);
        float r = bright * (1.35f - 0.75f * green), gg = bright * (1.1f + 0.1f * green), b = bright * (0.75f - 0.35f * green);
        r += (0.05f - r) * trees * 0.8f; gg += (0.16f - gg) * trees * 0.8f; b += (0.05f - b) * trees * 0.8f;
        r += (0.05f - r) * wet; gg += (0.15f - gg) * wet; b += (0.35f - b) * wet;
        r += (bright * 1.05f - r) * frozen; gg += (bright * 1.1f - gg) * frozen; b += (bright * 1.2f - b) * frozen;
        return Colour((float)Math.Pow(r * light, 0.65), (float)Math.Pow(gg * light, 0.65), (float)Math.Pow(b * light, 0.65));
    }
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-survey-list-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
if ($Pictures) { New-Item -ItemType Directory -Force $Pictures | Out-Null; $Pictures = (Resolve-Path $Pictures).Path }
if ($Save) { New-Item -ItemType Directory -Force $Save | Out-Null; $Save = (Resolve-Path $Save).Path }
$list = @(
    "plugin=" + (Resolve-Path $PluginDll).Path
    "gameBin=$GameBin"
    "modsFolder=$ModsFolder"
    "mods=" + ($Mods -join ",")
    "only=" + ($Only -join ",")
    "pictures=$Pictures"
    "save=$Save"
    "stages=" + $(if ($Stages) { "1" } else { "0" })
    "overrides=" + $(if ($Overrides) { (Resolve-Path $Overrides).Path } else { "" })
    "check=" + $(if ($Check) { "1" } else { "0" })
)
[IO.File]::WriteAllLines((Join-Path $work "list.txt"), [string[]]$list)
$program = Join-Path $work "survey-list.exe"
$references = @("System", "System.Core", "System.Drawing", "System.Xml", (Join-Path $GameBin "VRage.Math.dll"), (Join-Path $GameBin "VRage.Game.dll"), (Join-Path $GameBin "VRage.Library.dll"), (Join-Path $GameBin "VRage.dll"), (Join-Path $GameBin "VRage.Render.dll"), (Join-Path $GameBin "Sandbox.Game.dll"), "netstandard")
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies $references -TypeDefinition $driver
& $program (Join-Path $work "list.txt")
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
if ($code -ne 0) { exit 1 }
