# Offline check of what the plugin keeps with a world (WorldStore.cs, WorldFile.cs). Run after building; the game must
# not be running for it, nothing is drawn and no shader is compiled.
#
# The worlds are made up, in a scratch folder, but the saving is the game's own: MySession.Save and
# MySessionSnapshot.Save are run for real with the plugin's three hooks on them, so the folder beside the world, the
# copying over, the clearing away of other files and the backups are all done by the game's code. Only what needs a
# whole game round it is stood in for: the world's own files are a line of text each, with the number of the copy of the
# world they belong to.
#
#   1. The file by itself: made-up sections come back to the byte; a file cut short at any length, with any one byte
#      changed, of a newer or an older form, or of another kind is refused; a section packed in a way nobody knows is
#      handed on as it is.
#   2. In a world: written by the game's save, in its backup, read back when the world is loaded again; save as; two
#      saves on their way at once (each backup must hold the weather of its own copy of the world); a save before any
#      part has started; a damaged, cut short, newer, foreign or missing file; a game that went down while it was copying
#      a save over; a part that fails, refuses or is gone; nothing to keep; the switch off; the plugin gone; two worlds;
#      someone else's world, whose name is also that of a world of the player's own; a hot reload.
#   3. The weather itself (WeatherMap.Keep.cs), on the made-up planet: after a save and a visit later it stands where it
#      stood at the save, to the bit, and goes on from there exactly as it did the first time; with a number in it that is
#      none, or after its stepping has stopped twice, the next visit begins afresh.
#      The new weather (WeatherMap.KeepNew.cs), on the same planet: what comes back is what was seen: the clock that is shown,
#      the conditions of the steps on either side of it and every cell round one place, to the bit; after a save, after the
#      game has gone down, after a save as, after the save is loaded over the running world, with the switch thrown either way
#      in between, and after another planet. Each world has its own. What cannot be used begins afresh with one line in the
#      log. How long a save holds the game's thread.
#   4. What lies on the ground (GroundRecord.Keep.cs), on the same planet: the same, with snow and then rain set by hand.
#      What lies on things (Scene.Keep.cs): ships, the player and the ground round the camera come back to the byte, with no time
#      gone by; an old file without them loads without a word; a ship that is gone is dropped; a damaged section is set aside.
#   5. How long it takes with a state of eight million bytes, as large as the weather model's.
#
# Nothing is read from or written to the player's own saves or the plugin's own folder: the game's folders are moved to the
# scratch folder first, and that is confirmed before anything else is run.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\store-check.ps1 [-Keep] [-Only TheNewWeather]
# The last line is STORE CHECK PASSED or STORE CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [switch]$Keep,                 # leave the scratch folder afterwards
    [string]$Only = ""             # for working on one part: only this one of the checks below is run, by its name
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (the same as tools\storm-check.ps1).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null

# The check is compiled into a small program of its own and run as a separate process, on a thread with a large stack. It is
# called WsStoreCheck because the plugin lets a program of that name use what is in it (WorldStore.cs).
$driver = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using HarmonyLib;
using Sandbox;
using Sandbox.Engine.Multiplayer;
using Sandbox.Engine.Networking;
using Sandbox.Engine.Utils;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game;
using VRage.GameServices;
using VRage.Utils;
using WeatherSurfaces;

public static class WsStoreCheck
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
        lock (Found)
        {
            if (Found.TryGetValue(name, out a)) return a;
            Found[name] = null;
            string p = Path.Combine(_bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
            return a;
        }
    }

    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        _bin = args[0];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        int answer = 1;
        var thread = new Thread(delegate ()
        {
            try { answer = Go(args[1], args.Length > 2 ? args[2] : ""); }
            catch (Exception ex) { Console.WriteLine("  FAULT  the check did not finish: " + ex); Console.WriteLine("STORE CHECK FAILED"); }
            Console.Out.Flush();
        }, 64 << 20);
        thread.Start();
        if (!thread.Join(420000)) { Console.WriteLine("  FAULT  the check hangs: given up after seven minutes"); Console.WriteLine("STORE CHECK FAILED"); Console.Out.Flush(); }
        // (Not by returning: the game's own threads, if any were started, would keep the process.)
        Environment.Exit(answer);
        return answer;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Go(string work, string only) { return StoreCheck.Run(work, only); }
}

// What stands in for the parts of the game's save that need a game round them. Everything else of it runs as it is.
static class Stand
{
    public static string State = "0";                       // the number of the world as it is now: goes into each copy of it
    public static readonly Dictionary<string, ManualResetEventSlim> Holds = new Dictionary<string, ManualResetEventSlim>();     // a copy whose writing is held up, and until when
    public static bool BlockOurs;                           // a folder is put where our file would go, so that it cannot be written
    public static bool Fails;                               // the game cannot write its own files
    public static readonly List<string> Written = new List<string>();       // the copies in the order they were written

    public static bool Skip() { return false; }
    public static bool GetCheckpoint(ref MyObjectBuilder_Checkpoint __result)
    {
        __result = (MyObjectBuilder_Checkpoint)FormatterServices.GetUninitializedObject(typeof(MyObjectBuilder_Checkpoint));
        __result.SessionName = State;
        return false;
    }
    public static bool GetSector(ref MyObjectBuilder_Sector __result)
    {
        __result = (MyObjectBuilder_Sector)FormatterServices.GetUninitializedObject(typeof(MyObjectBuilder_Sector));
        return false;
    }
    public static bool GetVoxelMapsData(ref Dictionary<string, byte[]> __result) { __result = new Dictionary<string, byte[]>(); return false; }
    public static bool SaveSector(string sessionPath, ref ulong sizeInBytes, List<MyCloudFile> fileList, ref bool __result)
    {
        sizeInBytes = 10;
        File.WriteAllText(Path.Combine(sessionPath, "SANDBOX_0_0_0_.sbs"), "a sector");
        __result = !Fails;
        return false;
    }
    public static bool SaveCheckpoint(MyObjectBuilder_Checkpoint checkpoint, string sessionPath, ref ulong sizeInBytes, List<MyCloudFile> fileList, ref bool __result)
    {
        ManualResetEventSlim hold;
        bool held;
        lock (Holds) held = Holds.TryGetValue(checkpoint.SessionName, out hold);
        if (held) hold.Wait();
        sizeInBytes = 10;
        File.WriteAllText(Path.Combine(sessionPath, "Sandbox.sbc"), checkpoint.SessionName);
        if (BlockOurs) Directory.CreateDirectory(Path.Combine(sessionPath, WorldStore.FileName));
        lock (Written) Written.Add(checkpoint.SessionName);
        __result = true;
        return false;
    }
    public static bool Yes(ref bool __result) { __result = true; return false; }
    public static bool Nought(ref long __result) { __result = 0L; return false; }

    // Telling the other players that the world is being saved needs the game's network: the one call of it is sent here instead.
    public static void Raise(Func<VRage.Network.IMyEventOwner, Action<bool>> action, bool saving, VRage.Network.EndpointId to, VRageMath.Vector3D? at) { }
    public static IEnumerable<CodeInstruction> NoNetwork(IEnumerable<CodeInstruction> code)
    {
        foreach (CodeInstruction one in code)
        {
            var called = one.operand as MethodInfo;
            if (called != null && called.Name == "RaiseStaticEvent") one.operand = typeof(Stand).GetMethod("Raise");
            yield return one;
        }
    }
}

// A made-up part: some bytes, and how it behaves.
sealed class Thing
{
    public string Name;
    public int Version = 1;
    public byte[] State;                // as it is now
    public byte[] Got;                  // what it was given back
    public int GotVersion, Copies;
    public bool Nothing, Gone, CopyFails, WriteFails, ReadFails, Refuses;
    public bool GoesOn;

    public Thing(string name, byte[] state) { Name = name; State = state; }

    public Thing Start()
    {
        Got = null;
        GoesOn = WorldStore.Register(Name, Version, Copy, Write, Read);
        return this;
    }

    object Copy()
    {
        Copies++;
        if (CopyFails) throw new InvalidOperationException("a copy that fails, made for the check");
        return Gone ? WorldStore.Nothing : Nothing ? null : State.Clone();
    }

    void Write(object state, BinaryWriter to)
    {
        if (WriteFails) { to.Write(new byte[100]); throw new InvalidOperationException("a writing that fails, made for the check"); }
        var bytes = (byte[])state;
        to.Write(bytes.Length);
        to.Write(bytes);
    }

    bool Read(BinaryReader from, int version)
    {
        GotVersion = version;
        if (ReadFails) throw new InvalidOperationException("a reading that fails, made for the check");
        if (Refuses) return false;
        Got = from.ReadBytes(from.ReadInt32());
        return true;
    }
}

static class StoreCheck
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static string _work, _saves, _data, _log;
    static int _faults, _passed;
    static Harmony _ours, _standing;

    static void Say(string text) { Console.WriteLine(text); }
    static void Expect(string what, bool right)
    {
        if (right) _passed++; else _faults++;
        Say((right ? "  ok     " : "  FAULT  ") + what);
    }

    static bool Same(byte[] a, byte[] b) { return a != null && b != null && a.Length == b.Length && a.SequenceEqual(b); }

    static byte[] Bytes(int seed, int count) { var b = new byte[count]; new Random(seed).NextBytes(b); return b; }
    static byte[] Text(string text) { return Encoding.UTF8.GetBytes(text); }
    static string Read(byte[] text) { return text == null ? "nothing" : Encoding.UTF8.GetString(text); }

    // A field like the weather's: numbers that change little from one to the next.
    static byte[] Field(int seed, int count)
    {
        var dice = new Random(seed);
        var numbers = new float[count];
        double a = dice.NextDouble() * 6.0, b = dice.NextDouble() * 6.0;
        for (int i = 0; i < count; i++) numbers[i] = (float)(20.0 * Math.Sin(a + i * 0.0031) + 5.0 * Math.Sin(b + i * 0.047) + 0.02 * dice.NextDouble());
        var bytes = new byte[count * 4];
        Buffer.BlockCopy(numbers, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    // ---- what the log has been told since it was last looked at
    static long _logged;
    static string Logged()
    {
        using (var from = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            from.Position = _logged;
            string text = new StreamReader(from).ReadToEnd();
            _logged = from.Length;
            return text;
        }
    }
    static int Times(string text, string part) { int n = 0; for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal)) n++; return n; }

    // ---- worlds

    static void SetStatic(MySession session) { typeof(MySession).GetField("m_static", All).SetValue(null, session); }

    // The world in a folder is loaded, as the game leaves it when the loading is done.
    static MySession Load(string folder, string name, double hours)
    {
        var session = (MySession)FormatterServices.GetUninitializedObject(typeof(MySession));
        typeof(MySession).GetField("VoxelMaps", All).SetValue(session, FormatterServices.GetUninitializedObject(typeof(MyVoxelMaps)));
        session.Settings = (MyObjectBuilder_SessionSettings)FormatterServices.GetUninitializedObject(typeof(MyObjectBuilder_SessionSettings));
        session.Settings.MaxBackupSaves = 50;
        session.Settings.ProceduralSeed = 7;
        session.CurrentPath = folder;
        session.Name = name;
        session.WorldId = new Guid("b08f6368-8e1f-422a-855e-a42b99bfe336");     // (as of the template most worlds are made from: the same in every world here)
        session.ElapsedGameTime = TimeSpan.FromHours(hours);
        SetStatic(session);
        return session;
    }

    static void Leave() { SetStatic(null); WorldStore.Update(); }

    static string World(string name)
    {
        string folder = Path.Combine(_saves, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    static string Ours(string folder) { return Path.Combine(folder, WorldStore.FileName); }

    static MySessionSnapshot CopyOf(MySession session, string state, string asName)
    {
        Stand.State = state;
        MySessionSnapshot snapshot;
        if (!session.Save(out snapshot, asName, null)) throw new Exception("the game's copy of the world failed");
        return snapshot;
    }

    static bool Save(MySession session, string state) { return CopyOf(session, state, null).Save(null, null, null); }

    static WorldFile FileOf(string path) { string why; return File.Exists(path) ? WorldFile.Read(File.ReadAllBytes(path), out why) : null; }

    static byte[] SectionOf(string path, string name)
    {
        WorldFile file = FileOf(path);
        if (file == null) return null;
        foreach (WorldFile.Section section in file.Sections)
        {
            if (section.Name != name) continue;
            string why;
            byte[] plain = section.Unpacked(out why);
            if (plain == null) return null;
            using (var from = new BinaryReader(new MemoryStream(plain))) return from.ReadBytes(from.ReadInt32());
        }
        return null;
    }

    static string[] Names(string folder) { return Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray(); }
    static string[] Backups(string folder) { string b = Path.Combine(folder, "Backup"); return Directory.Exists(b) ? Directory.GetDirectories(b).OrderBy(n => n, StringComparer.Ordinal).ToArray() : new string[0]; }
    static int Aside() { string a = Path.Combine(Path.Combine(_data, "worlds"), "set aside"); return Directory.Exists(a) ? Directory.GetFiles(a, "*.bin").Length : 0; }
    static void ClearAside() { string a = Path.Combine(Path.Combine(_data, "worlds"), "set aside"); if (Directory.Exists(a)) Directory.Delete(a, true); }

    // (The game names a backup by the second it was made in: two in one second would be one.)
    static void NextSecond() { int now = DateTime.Now.Second; while (DateTime.Now.Second == now) Thread.Sleep(20); }

    // ---- making ready

    static void Ready()
    {
        // The game's folders are moved into the scratch folder, and the plugin must say that is where its own is.
        Type fileSystem = typeof(VRage.FileSystem.MyFileSystem);
        foreach (FieldInfo path in fileSystem.GetFields(BindingFlags.Static | BindingFlags.NonPublic))
            if (path.FieldType == typeof(string) && path.Name.StartsWith("m_", StringComparison.Ordinal) && path.Name.EndsWith("Path", StringComparison.Ordinal))
                path.SetValue(null, Path.Combine(_work, "game-" + path.Name.Substring(2)));
        fileSystem.GetField("m_userDataPath", All).SetValue(null, _work);
        fileSystem.GetField("m_savesPath", All).SetValue(null, _saves);
        if (!ShaderInstaller.DataDir.StartsWith(_work, StringComparison.OrdinalIgnoreCase) || VRage.FileSystem.MyFileSystem.SavesPath != _saves)
            throw new Exception("the game's folders could not be moved: nothing was run");
        _data = ShaderInstaller.DataDir;
        Directory.CreateDirectory(_saves);

        _log = Path.Combine(_work, "check.log");
        var log = new MyLog(true);
        log.Init(_log, new StringBuilder("the store's check"));
        MyLog.Default = log;
        MySandboxGame.Log = log;
        MySandboxGame.Config = (MyConfig)FormatterServices.GetUninitializedObject(typeof(MyConfig));
        MyFakes.PRIORITIZED_VICINITY_ASSETS_LOADING = false;

        _standing = new Harmony("ws.store.check");
        Instead(AccessTools.Method(typeof(MySession), "GetCheckpoint", new[] { typeof(string), typeof(bool) }), "GetCheckpoint");
        Instead(AccessTools.Method(typeof(MySession), "GetSector", new[] { typeof(bool) }), "GetSector");
        Instead(AccessTools.Method(typeof(MySession), "SaveDataComponents"), "Skip");
        Instead(AccessTools.Method(typeof(MySession), "SaveEnded"), "Skip");
        Instead(AccessTools.Method(typeof(MyLog), "GetManagedMemory"), "Nought");
        _standing.Patch(AccessTools.Method(typeof(MySession), "Save", new[] { typeof(MySessionSnapshot).MakeByRefType(), typeof(string), typeof(Action<SaveProgress>) }),
            transpiler: new HarmonyMethod(typeof(Stand).GetMethod("NoNetwork")));
        Instead(AccessTools.Method(typeof(MySession), "LogMemoryUsage"), "Skip");
        Instead(AccessTools.Method(typeof(MyVoxelMaps), "GetVoxelMapsData"), "GetVoxelMapsData");
        Instead(AccessTools.Method(typeof(VRage.Game.News.NewContentNotification.MyNewContentNotificationsBase), "SaveViewedContentInfo"), "Skip");
        Instead(AccessTools.Method(typeof(MyLocalCache), "SaveSector"), "SaveSector");
        Instead(AccessTools.Method(typeof(MyLocalCache), "SaveCheckpoint", new[] { typeof(MyObjectBuilder_Checkpoint), typeof(string), typeof(ulong).MakeByRefType(), typeof(List<MyCloudFile>) }), "SaveCheckpoint");
        Instead(AccessTools.Method(typeof(MyLocalCache), "SaveLastSessionInfo", new[] { typeof(string), typeof(bool), typeof(bool), typeof(string), typeof(string), typeof(int) }), "Yes");
    }

    static void Instead(MethodInfo of, string with)
    {
        if (of == null) throw new Exception("the game has no method to stand in for with " + with);
        try { _standing.Patch(of, prefix: new HarmonyMethod(typeof(Stand).GetMethod(with))); }
        catch (Exception ex) { throw new Exception("nothing can stand in for " + of.DeclaringType.Name + "." + of.Name + ": " + ex.Message, ex); }
    }

    static void Hooks(bool on)
    {
        _ours.UnpatchAll("ws.store.check.ours");
        if (on) WorldStore.Apply(_ours);
    }

    // ---- the checks

    public static int Run(string work, string only)
    {
        _work = work;
        _saves = Path.Combine(work, "Saves");
        Ready();
        _ours = new Harmony("ws.store.check.ours");
        if (only.Length > 0)
        {
            Hooks(true);
            typeof(StoreCheck).GetMethod(only, All).Invoke(null, null);
            Say((_faults == 0 ? "STORE CHECK PASSED, that part of it (" : "STORE CHECK FAILED (" + _faults + " faults, ") + _passed + " things)");
            return _faults == 0 ? 0 : 1;
        }

        FileAlone();
        WithoutUs();
        Hooks(true);
        FirstVisits();
        SaveAs();
        TwoAtOnce();
        BeforeAnyPart();
        BadFiles();
        BadParts();
        CannotBeMade();
        GameFails();
        Off();
        NothingToKeep();
        TwoWorlds();
        SomeoneElses();
        Reloading();
        ManyPlanets();
        TheNewWeather();
        TheWeather();
        TheGround();
        TheThings();
        Costs();

        Say(_faults == 0 ? "STORE CHECK PASSED (" + _passed + " things)" : "STORE CHECK FAILED (" + _faults + " faults, " + _passed + " passed)");
        return _faults == 0 ? 0 : 1;
    }

    static void FileAlone()
    {
        Say("The file by itself:");
        var plain = new Dictionary<string, byte[]>
        {
            { "nothing in it", new byte[0] }, { "one byte", new byte[] { 7 } }, { "three", new byte[] { 1, 2, 3 } }, { "sixty-three", Bytes(1, 63) },
            { "chance", Bytes(2, 100003) }, { "noughts", new byte[70001] }, { "words/12345", Text(string.Concat(Enumerable.Repeat("rain, and then more rain. ", 4000))) },
            { "field/-9", Field(3, 60001) }, { "\u00e9t\u00e9 \u96e8", Field(4, 4097) }
        };
        var file = new WorldFile { World = "A world = with = signs", Played = 123456789012345L, Written = DateTime.UtcNow.Ticks, Build = "made for the check", Seed = 0xFEDCBA9876543210UL };
        int version = 1;
        foreach (KeyValuePair<string, byte[]> one in plain) file.Sections.Add(WorldFile.Section.Of(one.Key, version++, one.Value));
        byte[] bytes = file.ToBytes();
        string why;
        WorldFile back = WorldFile.Read(bytes, out why);
        bool same = back != null && back.Sections.Count == plain.Count;
        version = 1;
        foreach (KeyValuePair<string, byte[]> one in plain)
        {
            WorldFile.Section section = same ? back.Sections[version - 1] : null;
            same &= section != null && section.Name == one.Key && section.Version == version && Same(section.Unpacked(out why), one.Value);
            version++;
        }
        Expect(plain.Count + " made-up sections (none, odd lengths, chance, words, numbers) come back to the byte, with their names and versions: " + plain.Values.Sum(b => b.Length) + " bytes in a file of " + bytes.Length, same);
        Expect("what it says of itself comes back (the world's name, the time played, the number that stands for it)", back != null && back.World == file.World && back.Played == file.Played && back.Written == file.Written && back.Build == file.Build && back.Seed == file.Seed);
        Expect("the same state gives the same file, byte for byte", Same(bytes, file.ToBytes()));
        Expect("read and written again without being unpacked it is the same file", back != null && Same(bytes, back.ToBytes()));

        var small = new WorldFile { World = "Small" };
        small.Sections.Add(WorldFile.Section.Of("a", 1, Bytes(5, 300)));
        small.Sections.Add(WorldFile.Section.Of("b", 2, Text(string.Concat(Enumerable.Repeat("snow ", 200)))));
        byte[] whole = small.ToBytes();
        int wrong = 0;
        for (int length = 0; length < whole.Length; length++) if (WorldFile.Read(whole.Take(length).ToArray(), out why) != null || why == null) wrong++;
        Expect("cut short at every one of its " + whole.Length + " lengths it is refused (" + wrong + " let through)", wrong == 0);
        wrong = 0;
        for (int at = 0; at < whole.Length; at++)
            for (int bit = 0; bit < 8; bit++)
            {
                var bad = (byte[])whole.Clone();
                bad[at] ^= (byte)(1 << bit);
                if (WorldFile.Read(bad, out why) != null || why == null) wrong++;
            }
        Expect("with any one bit changed, " + whole.Length * 8 + " tries, it is refused (" + wrong + " let through)", wrong == 0);
        Expect("longer than it says it is refused", WorldFile.Read(whole.Concat(new byte[] { 0 }).ToArray(), out why) == null);

        byte[] other = (byte[])whole.Clone();
        BitConverter.GetBytes(WorldFile.Format + 1).CopyTo(other, 8);
        Expect("of a newer form it is refused, and the reason says so: \"" + Why(other) + "\"", Why(other).Contains("newer version"));
        BitConverter.GetBytes(WorldFile.Format - 1).CopyTo(other, 8);
        Expect("of an older form likewise: \"" + Why(other) + "\"", Why(other).Contains("older version"));
        Expect("something else altogether is refused: \"" + Why(Text("<?xml version=\"1.0\"?> this is not a file of ours at all")) + "\"", Why(Text("<?xml version=\"1.0\"?> this is not a file of ours at all")).Contains("not a file of this plugin"));

        // A section packed by a later build in a way this one does not know.
        var later = new WorldFile { World = "Later" };
        byte[] unknown = Bytes(6, 5000);
        later.Sections.Add(new WorldFile.Section("later", 9, 77, 123456, 42UL, unknown, false));
        WorldFile again = WorldFile.Read(later.ToBytes(), out why);
        again = WorldFile.Read(again.ToBytes(), out why);
        Expect("a section packed in a way nobody here knows is not read but handed on as it is", again != null && again.Sections[0].Unpacked(out why) == null && Same(again.Sections[0].Bytes, unknown)
            && again.Sections[0].Version == 9 && again.Sections[0].Form == 77 && again.Sections[0].Length == 123456 && again.Sections[0].Mark == 42UL);
    }

    static string Why(byte[] bytes) { string why; return WorldFile.Read(bytes, out why) == null ? why : "read"; }

    // How the game treats a file of ours with nobody looking after it: the reason for all the rest.
    static void WithoutUs()
    {
        Say("The game's own save, without the plugin:");
        string folder = World("Left alone");
        MySession session = Load(folder, "Left alone", 1.0);
        File.WriteAllText(Ours(folder), "put here by hand");
        File.WriteAllText(Path.Combine(folder, "thumb.jpg"), "a picture");
        bool saved = Save(session, "1");
        Expect("the save runs outside the game and goes well (" + string.Join(", ", Names(folder)) + ")", saved && File.ReadAllText(Path.Combine(folder, "Sandbox.sbc")) == "1");
        Expect("a file simply put in the world's folder is cleared away by it", !File.Exists(Ours(folder)));
        Expect("it makes a backup (" + string.Join(", ", Backups(folder).SelectMany(Names).ToArray()) + ")", Backups(folder).Length == 1);
        SetStatic(null);
        Logged();
    }

    static void FirstVisits()
    {
        Say("In a world, through the game's own save:");
        string folder = World("Star System");
        byte[] weather = Field(10, 50000), ground = Bytes(11, 7777);

        MySession session = Load(folder, "Star System", 3.5);
        WorldStore.Update();
        ulong seed = WorldStore.Seed;
        Thing a = new Thing("weather/5", weather).Start(), b = new Thing("ground/5", ground).Start();
        Expect("the first time there is nothing to go on from", !a.GoesOn && !b.GoesOn && a.Got == null);
        Expect("before a save nothing is in the folder (" + Names(folder).Length + " files)", Names(folder).Length == 0);
        Say("         the menu says: " + WorldStore.Status);
        Expect("the save goes well with the hooks on", Save(session, "1"));
        Expect("the file is in the world's folder beside the game's (" + string.Join(", ", Names(folder)) + ")", File.Exists(Ours(folder)));
        Expect("and in the backup, the same to the byte", Backups(folder).Length == 1 && Same(File.ReadAllBytes(Ours(folder)), File.ReadAllBytes(Ours(Backups(folder)[0]))));
        Expect("the folder beside the world's is gone again", !Directory.Exists(Path.Combine(folder, ".new")));
        string log = Logged();
        Expect("one line in the log says so", Times(log, "kept with \"Star System\" as the game saved it") == 1);
        Say("         the menu says: " + WorldStore.Status);
        Expect("the menu's line says when and how large", WorldStore.Status.StartsWith("Last written ", StringComparison.Ordinal) && WorldStore.Status.Contains("2 parts"));

        Leave();
        Expect("out of the world nothing is at hand", WorldStore.Seed == 0UL && !new Thing("weather/5", weather).Start().GoesOn);
        session = Load(folder, "Star System", 3.5);
        WorldStore.Update();
        Say("         the menu says: " + WorldStore.Status);
        a = new Thing("weather/5", null).Start();
        b = new Thing("ground/5", null).Start();
        Expect("loaded again, each part is given back its state to the byte", a.GoesOn && Same(a.Got, weather) && a.GotVersion == 1 && b.GoesOn && Same(b.Got, ground));
        Expect("the number that stands for the world is the same (" + seed.ToString("X16") + ")", WorldStore.Seed == seed && seed != 0UL);

        // Only one of the two goes on: the other is nobody's now, and is kept.
        byte[] before = FileOf(Ours(folder)).Sections.First(s => s.Name == "ground/5").Bytes;
        Leave();
        session = Load(folder, "Star System", 3.6);
        WorldStore.Update();
        a = new Thing("weather/5", Field(12, 50000)).Start();
        NextSecond();
        Save(session, "2");
        WorldFile.Section kept = FileOf(Ours(folder)).Sections.FirstOrDefault(s => s.Name == "ground/5");
        Expect("a section nobody asks for is kept as it is, byte for byte, when the rest is written anew", kept != null && Same(kept.Bytes, before) && Same(SectionOf(Ours(folder), "weather/5"), a.State));

        // The world is left without saving: it is as it was at the last save.
        byte[] saved = a.State;
        a.State = Field(13, 50000);
        Leave();
        Load(folder, "Star System", 3.6);
        WorldStore.Update();
        Expect("left without saving, the world has the weather of its last save", new Thing("weather/5", null).Start().Got.SequenceEqual(saved));

        // A backup is brought back as the game does it: the top of the folder cleared, the backup's files copied up.
        SetStatic(null);
        WorldStore.Update();
        foreach (string file in Directory.GetFiles(folder)) File.Delete(file);
        foreach (string file in Directory.GetFiles(Backups(folder)[0])) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        Load(folder, "Star System", 3.5);
        WorldStore.Update();
        Expect("a backup brought back brings its own weather", Same(new Thing("weather/5", null).Start().Got, weather));

        // A part lets go and starts again while the world goes on.
        Thing c = new Thing("weather/6", Text("the other planet")).Start();
        WorldStore.Release("weather/6");
        Thing d = new Thing("weather/6", null).Start();
        Expect("a part that lets go and starts again has the state it let go with, without any save", d.GoesOn && Read(d.Got) == "the other planet" && c.Copies == 1);
        WorldStore.Forget("weather/6");
        Expect("what is thrown away on purpose is gone", !new Thing("weather/6", Text("x")).Start().GoesOn);
        Leave();
        Logged();
    }

    static void SaveAs()
    {
        Say("Save as:");
        string folder = World("First"), copy = Path.Combine(_saves, "Second");
        MySession session = Load(folder, "First", 1.0);
        WorldStore.Update();
        Thing a = new Thing("weather", Text("one")).Start();
        Save(session, "1");
        ulong seed = WorldStore.Seed;
        byte[] old = File.ReadAllBytes(Ours(folder));
        a.State = Text("two");
        bool saved = CopyOf(session, "2", "Second").Save(null, null, null);
        session.Name = "Second";
        Expect("the new folder has the weather of that moment, and the old one what it had", saved && Read(SectionOf(Ours(copy), "weather")) == "two" && Same(File.ReadAllBytes(Ours(folder)), old));
        WorldStore.Update();
        a.State = Text("three");
        Save(session, "3");
        Expect("the visit goes on in the new one: the next save goes there", Read(SectionOf(Ours(copy), "weather")) == "three" && Same(File.ReadAllBytes(Ours(folder)), old));
        Leave();
        Load(copy, "Second", 1.0);
        WorldStore.Update();
        Expect("loaded later, the copy goes on from its own last save, with the number it was begun with", Read(new Thing("weather", null).Start().Got) == "three" && WorldStore.Seed == seed);
        Leave();

        // As the load screen does it: every file at the top of the folder copied to another.
        string third = World("Third");
        foreach (string file in Directory.GetFiles(folder)) File.Copy(file, Path.Combine(third, Path.GetFileName(file)));
        Load(third, "Third", 1.0);
        WorldStore.Update();
        Expect("a folder copied by the load screen has the weather too", Read(new Thing("weather", null).Start().Got) == "one");
        Leave();
        Logged();
    }

    static void TwoAtOnce()
    {
        Say("Two saves on their way at once:");
        foreach (bool turned in new[] { false, true })
        {
            string folder = World(turned ? "Turned" : "Twice");
            MySession session = Load(folder, "Twice", 1.0);
            WorldStore.Update();
            Thing a = new Thing("weather", Text("state 1")).Start();
            lock (Stand.Written) Stand.Written.Clear();
            var first = new ManualResetEventSlim(false);
            var second = new ManualResetEventSlim(turned);
            lock (Stand.Holds) { Stand.Holds["1"] = first; Stand.Holds["2"] = second; }

            // The first is copied and its writing held up, as a slow disk would; the second is copied meanwhile.
            MySessionSnapshot one = CopyOf(session, "1", null);
            a.State = Text("state 2");
            MySessionSnapshot two = CopyOf(session, "2", null);
            a.State = Text("state 3");
            bool good = true;
            Thread writesOne = new Thread(delegate () { good &= one.Save(null, null, null); NextSecond(); }), writesTwo = new Thread(delegate () { good &= two.Save(null, null, null); NextSecond(); });
            (turned ? writesTwo : writesOne).Start();
            if (turned) writesTwo.Join(); else Thread.Sleep(300);
            (turned ? writesOne : writesTwo).Start();
            Thread.Sleep(300);
            first.Set();
            writesOne.Join();
            second.Set();           // (the game's lock has let it in by now: held back here so that the two backups are not of one second)
            writesTwo.Join();
            lock (Stand.Holds) Stand.Holds.Clear();

            string order = string.Join(" then ", Stand.Written.ToArray());
            string[] backups = Backups(folder);
            bool match = good && backups.Length == 2;
            foreach (string backup in backups) match &= Read(SectionOf(Ours(backup), "weather")) == "state " + File.ReadAllText(Path.Combine(backup, "Sandbox.sbc"));
            match &= Read(SectionOf(Ours(folder), "weather")) == "state " + File.ReadAllText(Path.Combine(folder, "Sandbox.sbc"));
            Expect("written " + order + ": in the folder and in both backups the weather is that of the very copy of the world it lies beside", match);
            Expect("the visit's own state is none the worse", Read(a.State) == "state 3" && Save(session, "3") && Read(SectionOf(Ours(folder), "weather")) == "state 3");
            Leave();
        }
        Logged();
    }

    static void BeforeAnyPart()
    {
        Say("A save before any part has started (a campaign's mission is saved inside its loading):");
        string folder = World("Campaign");
        MySession session = Load(folder, "Campaign", 1.0);
        WorldStore.Update();
        Thing a = new Thing("weather", Text("kept")).Start();
        Save(session, "1");
        Leave();

        session = Load(folder, "Campaign", 1.0);
        Save(session, "2");
        Expect("the weather goes along though nothing has asked for it yet", Read(SectionOf(Ours(folder), "weather")) == "kept");
        WorldStore.Update();
        Expect("and the part that then starts has it", Read(new Thing("weather", null).Start().Got) == "kept");
        Leave();

        session = Load(folder, "Campaign", 1.0);
        CopyOf(session, "3", "Campaign 2").Save(null, null, null);
        Expect("the same if that save moves the world to another folder", Read(SectionOf(Ours(Path.Combine(_saves, "Campaign 2")), "weather")) == "kept");
        Leave();
        Logged();
    }

    static void BadFiles()
    {
        Say("A file that cannot be used:");
        ClearAside();
        string folder = World("Bad");
        MySession session = Load(folder, "Bad", 1.0);
        WorldStore.Update();
        new Thing("weather", Field(20, 3000)).Start();
        Save(session, "1");
        Leave();
        byte[] good = File.ReadAllBytes(Ours(folder));
        Logged();

        byte[] flipped = (byte[])good.Clone(), newer = (byte[])good.Clone(), older = (byte[])good.Clone();
        flipped[good.Length / 2] ^= 1;
        BitConverter.GetBytes(WorldFile.Format + 1).CopyTo(newer, 8);
        BitConverter.GetBytes(0).CopyTo(older, 8);
        var bad = new Dictionary<string, byte[]>
        {
            { "damaged", flipped }, { "cut short", good.Take(good.Length / 3).ToArray() }, { "empty", new byte[0] }, { "of a newer form", newer }, { "of an older form", older }, { "of another kind", Text("nothing of ours, but long enough to look at") }
        };
        int aside = 0;
        foreach (KeyValuePair<string, byte[]> one in bad)
        {
            File.WriteAllBytes(Ours(folder), one.Value);
            session = Load(folder, "Bad", 1.0);
            WorldStore.Update();
            Thing a = new Thing("weather", Text("begun afresh")).Start();
            string log = Logged();
            string line = log.Split('\n').FirstOrDefault(l => l.Contains("cannot be used"));
            bool right = !a.GoesOn && a.Got == null && Aside() == Math.Min(++aside, 5) && line != null && Same(File.ReadAllBytes(Ours(folder)), one.Value);
            Expect(one.Key + ": begins afresh, is set aside, the world's folder is left alone", right);
            if (line != null) Say("         log: " + line.Substring(line.IndexOf("World store", StringComparison.Ordinal)).Trim().Replace(_work, "..."));
            Expect("   and the next save puts a good one in its place", Save(session, "2") && Read(SectionOf(Ours(folder), "weather")) == "begun afresh");
            Leave();
            Logged();
        }
        Expect("no more than five are kept (" + Aside() + ")", Aside() == 5);
        ClearAside();

        File.Delete(Ours(folder));
        session = Load(folder, "Bad", 1.0);
        WorldStore.Update();
        Expect("missing: begins afresh, nothing is set aside", !new Thing("weather", Text("x")).Start().GoesOn && Aside() == 0);
        Leave();

        // The game went down while it was copying a save over: ours is cut short, and the whole one is still beside the world.
        File.WriteAllBytes(Ours(folder), good.Take(good.Length / 2).ToArray());
        Directory.CreateDirectory(Path.Combine(folder, ".new"));
        File.WriteAllBytes(Ours(Path.Combine(folder, ".new")), good);
        session = Load(folder, "Bad", 1.0);
        WorldStore.Update();
        Expect("cut short by the game going down in the middle of a save: the whole one it left beside the world is used", Same(new Thing("weather", null).Start().Got, Field(20, 3000)));
        Expect("   and the next save clears up after it", Save(session, "3") && !Directory.Exists(Path.Combine(folder, ".new")) && FileOf(Ours(folder)) != null);
        Leave();

        // Held open by something else, without leave to read it.
        using (new FileStream(Ours(folder), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            session = Load(folder, "Bad", 1.0);
            WorldStore.Update();
            Expect("held by another program: begins afresh, with a line in the log", !new Thing("weather", Text("x")).Start().GoesOn && Logged().Contains("could not be read"));
            Say("         the menu says: " + WorldStore.Status);
        }
        Leave();
        ClearAside();
        Logged();
    }

    static void BadParts()
    {
        Say("A part that fails, or is of another version:");
        string folder = World("Parts");
        MySession session = Load(folder, "Parts", 1.0);
        WorldStore.Update();
        Thing good = new Thing("good", Text("good 1")).Start(), bad = new Thing("bad", Text("bad 1")) { Version = 2 }.Start();
        Save(session, "1");
        good.State = Text("good 2");
        bad.State = Text("bad 2");
        bad.CopyFails = true;
        Logged();
        Expect("one whose state cannot be copied: the save goes well, the others are kept, and of it what there was before", Save(session, "2") && Read(SectionOf(Ours(folder), "good")) == "good 2" && Read(SectionOf(Ours(folder), "bad")) == "bad 1");
        bad.CopyFails = false;
        bad.WriteFails = true;
        good.State = Text("good 3");
        Expect("one whose state cannot be written: the same", Save(session, "3") && Read(SectionOf(Ours(folder), "good")) == "good 3" && Read(SectionOf(Ours(folder), "bad")) == "bad 1");
        string log = Logged();
        Expect("it is said once in the log, not at every save", Times(log, "could not be copied out, so what was kept") == 1);
        bad.WriteFails = false;
        Save(session, "4");
        Expect("once it works again it is kept again", Read(SectionOf(Ours(folder), "bad")) == "bad 2");
        Leave();

        ClearAside();
        Load(folder, "Parts", 1.0);
        WorldStore.Update();
        Thing older = new Thing("bad", Text("afresh")) { Version = 3 }.Start();
        Expect("a part of a later version is told the version its state was written with (" + older.GotVersion + ")", older.GoesOn && older.GotVersion == 2 && Read(older.Got) == "bad 2");
        Leave();
        Load(folder, "Parts", 1.0);
        WorldStore.Update();
        Thing newer = new Thing("bad", Text("afresh")) { Version = 1 }.Start(), still = new Thing("good", null).Start();
        Expect("a state newer than the part is not offered to it: set aside, it begins afresh, the others go on", !newer.GoesOn && newer.GotVersion == 0 && Aside() == 1 && Read(still.Got) == "good 3");
        WorldFile set = FileOf(Directory.GetFiles(Path.Combine(Path.Combine(_data, "worlds"), "set aside"))[0]);
        Expect("   what was set aside can be read again", set != null && set.Sections.Count == 1 && set.Sections[0].Name == "bad" && set.Sections[0].Version == 2);
        Leave();
        Load(folder, "Parts", 1.0);
        WorldStore.Update();
        Expect("a part that refuses its state, and one that throws over it: likewise", !new Thing("bad", Text("x")) { Version = 2, Refuses = true }.Start().GoesOn && !new Thing("good", Text("x")) { ReadFails = true }.Start().GoesOn && Aside() >= 2);
        foreach (string line in Logged().Split('\n').Where(l => l.Contains("It begins afresh"))) Say("         log: " + line.Substring(line.IndexOf("World store", StringComparison.Ordinal)).Trim().Replace(_work, "..."));
        Leave();
        ClearAside();
    }

    static void CannotBeMade()
    {
        Say("When our own side fails, the game's save must not:");
        string folder = World("Trouble");
        MySession session = Load(folder, "Trouble", 1.0);
        WorldStore.Update();
        Thing a = new Thing("weather", Text("state 1")).Start();
        Save(session, "1");
        Sky.TestFault = Faults.WorldKeeping.Number;
        Sky.TestFaultTimes = 1f;
        a.State = Text("state 2");
        Expect("the file cannot be made: the game's save goes well, and the file from before goes along", Save(session, "2") && File.ReadAllText(Path.Combine(folder, "Sandbox.sbc")) == "2" && Read(SectionOf(Ours(folder), "weather")) == "state 1");
        Expect("the part that stopped says so (" + Faults.Brief(Faults.WorldKeeping) + ")", Faults.WorldKeeping.Stopped);
        Say("         the menu says: " + WorldStore.Status);
        Expect("while it is stopped, what there is still goes along", Save(session, "3") && Read(SectionOf(Ours(folder), "weather")) == "state 1");
        Sky.TestFault = 0f;
        Faults.Retry(Faults.WorldKeeping);
        Expect("tried again it works", Save(session, "4") && Read(SectionOf(Ours(folder), "weather")) == "state 2");

        Stand.BlockOurs = true;
        a.State = Text("state 5");
        bool went = Save(session, "5");
        Stand.BlockOurs = false;
        Expect("our file cannot be written: the game's save goes well all the same", went && File.ReadAllText(Path.Combine(folder, "Sandbox.sbc")) == "5");
        Faults.Retry(Faults.WorldKeeping);
        Expect("and the next one has it again", Save(session, "6") && Read(SectionOf(Ours(folder), "weather")) == "state 5" && Logged().Contains("could not be put with the game's save"));
        Leave();
        Logged();
    }

    static void GameFails()
    {
        Say("When the game's save fails:");
        string folder = World("Failing");
        MySession session = Load(folder, "Failing", 1.0);
        WorldStore.Update();
        Thing a = new Thing("weather", Text("state 1")).Start();
        Save(session, "1");
        byte[] before = File.ReadAllBytes(Ours(folder));
        Logged();

        a.State = Text("state 2");
        Stand.Fails = true;
        bool went = Save(session, "2");
        Stand.Fails = false;
        Expect("it cannot write the world's own files: nothing is changed, ours with the rest, and it is not said to be written", !went && Same(File.ReadAllBytes(Ours(folder)), before) && File.ReadAllText(Path.Combine(folder, "Sandbox.sbc")) == "1"
            && !Directory.Exists(Path.Combine(folder, ".new")) && !Logged().Contains("as the game saved it"));

        // A file of the world's is held open by something else: the game gives the whole save up before it begins.
        using (new FileStream(Path.Combine(folder, "Sandbox.sbc"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) went = Save(session, "3");
        Expect("a file of the world is held by another program: the same", !went && Same(File.ReadAllBytes(Ours(folder)), before));

        // The folder cannot be made at all: the error is the game's own to deal with and goes through to it.
        MySessionSnapshot snapshot = CopyOf(session, "4", null);
        snapshot.TargetDir = Path.Combine(Path.Combine(folder, "Sandbox.sbc"), "in a file");
        Exception error = null;
        try { snapshot.Save(null, null, null); } catch (Exception ex) { error = ex; }
        Expect("an error of its own goes through to the game (" + (error == null ? "none" : error.GetType().Name) + ")", error is IOException);
        Expect("and the next save has the weather", Save(session, "5") && Read(SectionOf(Ours(folder), "weather")) == "state 2");
        Leave();
        Logged();
    }

    static void Off()
    {
        Say("The switch off, and the plugin gone:");
        string folder = World("Switch");
        MySession session = Load(folder, "Switch", 1.0);
        WorldStore.Update();
        new Thing("weather", Text("kept")).Start();
        Save(session, "1");
        Leave();

        byte[] before = File.ReadAllBytes(Ours(folder));
        WeatherState.KeepWithWorld = false;
        session = Load(folder, "Switch", 1.0);
        WorldStore.Update();
        Thing a = new Thing("weather", Text("not kept")).Start();
        Expect("off: what is there is not read and not touched", !a.GoesOn && a.Got == null && Same(File.ReadAllBytes(Ours(folder)), before));
        Say("         the menu says: " + WorldStore.Status);
        WeatherState.KeepWithWorld = true;
        WorldStore.Update();
        Expect("switched on in the middle of a visit: what is already running goes on and is kept, and what nobody has asked for yet is still there", Save(session, "2") && Read(SectionOf(Ours(folder), "weather")) == "not kept");
        WeatherState.KeepWithWorld = false;
        Save(session, "3");
        Expect("off at a save: nothing is put in, and the game clears the old one away (" + string.Join(", ", Names(folder)) + ")", !File.Exists(Ours(folder)) && Names(folder).Length == 2);
        WeatherState.KeepWithWorld = true;
        Save(session, "4");
        Expect("on again: it is back", File.Exists(Ours(folder)));
        Leave();

        Hooks(false);
        session = Load(folder, "Switch", 1.0);
        Save(session, "5");
        Expect("with the plugin gone the next save leaves the folder as the game has it (" + string.Join(", ", Names(folder)) + ")", Names(folder).Length == 2 && !File.Exists(Ours(folder)));
        SetStatic(null);
        Hooks(true);
        Logged();
    }

    static void NothingToKeep()
    {
        Say("A world with nothing to keep:");
        string folder = World("Bare");
        MySession session = Load(folder, "Bare", 1.0);
        WorldStore.Update();
        Save(session, "1");
        Expect("no part: no file", !File.Exists(Ours(folder)));
        Thing a = new Thing("weather", null) { Nothing = true }.Start();
        Save(session, "2");
        Expect("a part that has nothing yet: no file (" + string.Join(", ", Names(folder)) + ")", !File.Exists(Ours(folder)) && a.Copies == 1);
        Say("         the menu says: " + WorldStore.Status);
        Leave();
        Expect("nothing in the plugin's own folder either", !Directory.Exists(Path.Combine(_data, "worlds")) || Directory.GetFiles(Path.Combine(_data, "worlds")).Length == 0);
        Logged();
    }

    static void TwoWorlds()
    {
        Say("Two worlds made from the same template, one after the other:");
        string one = World("Alpha"), two = World("Beta");
        MySession session = Load(one, "Alpha", 1.0);
        WorldStore.Update();
        ulong seedOne = WorldStore.Seed;
        new Thing("weather/5", Text("alpha's")).Start();
        Save(session, "1");

        // (Straight from the one into the other, with no update between, as when a world is loaded from inside another.)
        session = Load(two, "Beta", 2.0);
        Thing b = new Thing("weather/5", Text("beta's"));
        b.Start();
        Expect("the second has nothing of the first's", !b.GoesOn);
        ulong seedTwo = WorldStore.Seed;
        Expect("and another number, though the planets and the game's own number for the world are the same", seedTwo != seedOne && seedTwo != 0UL);
        Save(session, "2");
        Expect("each folder has its own", Read(SectionOf(Ours(one), "weather/5")) == "alpha's" && Read(SectionOf(Ours(two), "weather/5")) == "beta's");
        Load(one, "Alpha", 1.0);
        WorldStore.Update();
        Expect("back in the first, it goes on from its own", Read(new Thing("weather/5", null).Start().Got) == "alpha's" && WorldStore.Seed == seedOne);
        Leave();
        Logged();
    }

    // This player is a guest: the game's own class for that, with nothing in it but the host's name.
    static void Guest(string host)
    {
        if (host == null) { MyMultiplayer.Static = null; return; }
        var guest = (MyMultiplayerBase)FormatterServices.GetUninitializedObject(typeof(MyMultiplayerBase).Assembly.GetType("Sandbox.Engine.Multiplayer.MyMultiplayerClient", true));
        guest.HostName = host;
        MyMultiplayer.Static = guest;
    }

    static string[] Spares() { string s = Path.Combine(_data, "worlds"); return Directory.Exists(s) ? Directory.GetFiles(s, "*.bin") : new string[0]; }

    static bool Until(Func<bool> done) { for (int i = 0; i < 200 && !done(); i++) Thread.Sleep(25); return done(); }

    static void SomeoneElses()
    {
        Say("In someone else's world, whose name is also that of a world of this player's own:");
        string folder = World("Shared name");
        MySession session = Load(folder, "Shared name", 1.0);
        WorldStore.Update();
        new Thing("weather", Text("my own world's")).Start();
        Save(session, "1");
        Leave();
        byte[] own = File.ReadAllBytes(Ours(folder));
        string[] ownNames = Names(folder);
        int before = Spares().Length;

        Guest("A friend");
        session = Load(folder, "Shared name", 9.0);     // (the path is what the game sets for a guest: a folder of his own by that name)
        WorldStore.Update();
        Thing a = new Thing("weather", Text("the friend's 1")).Start();
        Expect("nothing of the player's own world is taken for it", !a.GoesOn);
        Say("         the menu says: " + WorldStore.Status);
        Leave();
        bool there = Until(delegate () { return Spares().Length == before + 1; });
        Expect("on leaving it is written in the plugin's own folder (" + string.Join(", ", Spares().Select(Path.GetFileName).ToArray()) + ")", there);
        Expect("and the player's own world of that name is not touched", Same(File.ReadAllBytes(Ours(folder)), own) && Names(folder).SequenceEqual(ownNames));

        Load(folder, "Shared name", 12.0);
        WorldStore.Update();
        a = new Thing("weather", null).Start();
        Expect("the next visit goes on from it", Read(a.Got) == "the friend's 1");
        a.State = Text("the friend's 2");
        WorldStore.Leave(false);
        Expect("the game is closed from inside the world: the last of it is written before the plugin is gone", Read(SectionOf(Spares()[0], "weather")) == "the friend's 2");
        SetStatic(null);
        WorldStore.Update();

        Guest("Another server");
        Load(folder, "Shared name", 1.0);
        WorldStore.Update();
        Expect("another host's world of the same name has nothing of it", !new Thing("weather", Text("the other's")).Start().GoesOn);
        Leave();
        Until(delegate () { return Spares().Length == before + 2; });

        // What is left of a writing that was broken off is never read, and the whole one is.
        foreach (string file in Spares()) File.WriteAllBytes(file + ".tmp", new byte[10]);
        Guest("A friend");
        Load(folder, "Shared name", 12.0);
        WorldStore.Update();
        Expect("a writing broken off half-way leaves the one before it whole", Read(new Thing("weather", Text("x")).Start().Got) == "the friend's 2");
        Leave();
        Thread.Sleep(300);

        // Without its name there is no world yet: the game has the session of a guest ready before the world comes.
        session = Load(null, null, 0.0);
        WorldStore.Update();
        Expect("before the world has come there is nothing to take up", WorldStore.Seed == 0UL);
        Leave();
        Guest(null);
        Logged();
    }

    static void Reloading()
    {
        Say("Across a hot reload:");
        string folder = World("Reload");
        MySession session = Load(folder, "Reload", 1.0);
        WorldStore.Update();
        Thing a = new Thing("weather", Text("at the save")).Start(), other = new Thing("planet before", Text("let go")).Start();
        WorldStore.Release("planet before");
        Save(session, "1");
        ulong seed = WorldStore.Seed;
        a.State = Field(30, 40000);

        // A save is on its way when the plugin is told to unload: it is waited for.
        var hold = new ManualResetEventSlim(false);
        lock (Stand.Holds) Stand.Holds["2"] = hold;
        MySessionSnapshot snapshot = CopyOf(session, "2", null);
        bool good = false;
        var writes = new Thread(delegate () { good = snapshot.Save(null, null, null); });
        writes.Start();
        new Thread(delegate () { Thread.Sleep(700); hold.Set(); }).Start();
        var clock = Stopwatch.StartNew();
        a.State = Field(31, 40000);
        WorldStore.Leave(true);
        double waited = clock.Elapsed.TotalMilliseconds;
        ReloadRecord.Send();
        Hooks(false);
        writes.Join();
        lock (Stand.Holds) Stand.Holds.Clear();
        Expect("a save on its way is waited for (" + waited.ToString("0", CultureInfo.InvariantCulture) + " ms) and has its weather", good && waited > 500 && Same(SectionOf(Ours(folder), "weather"), Field(30, 40000)));

        Hooks(true);
        ReloadRecord.Arrive();
        WorldStore.Arrive();
        WorldStore.Update();
        Thing again = new Thing("weather", null).Start(), old = new Thing("planet before", null).Start();
        Expect("the next copy goes on from the moment of the reload, not from the last save", again.GoesOn && Same(again.Got, Field(31, 40000)));
        Expect("what was let go of before is there too, and the number is the same", Read(old.Got) == "let go" && WorldStore.Seed == seed);
        Say("         the menu says: " + WorldStore.Status);
        again.State = again.Got;
        old.State = old.Got;
        Save(session, "3");
        Expect("and a save after it has everything", Same(SectionOf(Ours(folder), "weather"), Field(31, 40000)) && Read(SectionOf(Ours(folder), "planet before")) == "let go");

        // The world is moved to another folder by save as, and goes on a while before the plugin is loaded again.
        CopyOf(session, "4", "Reload 2").Save(null, null, null);
        again.State = Field(32, 40000);
        WorldStore.Leave(true);
        ReloadRecord.Send();
        ReloadRecord.Arrive();
        WorldStore.Arrive();
        WorldStore.Update();
        again = new Thing("weather", null).Start();
        Expect("after a save as the next copy goes on from the moment of the reload too", again.GoesOn && Same(again.Got, Field(32, 40000)) && WorldStore.Seed == seed);

        // Left in one world and arriving in another.
        WorldStore.Leave(true);
        ReloadRecord.Send();
        Load(World("Elsewhere"), "Elsewhere", 1.0);
        ReloadRecord.Arrive();
        WorldStore.Arrive();
        WorldStore.Update();
        Expect("in another world it is not taken up", !new Thing("weather", Text("x")).Start().GoesOn);
        Leave();
        Logged();
    }

    // A part with a state for each of many planets: only the last few that were left stay.
    static void ManyPlanets()
    {
        Say("A part with a state for each planet:");
        string folder = World("Planets");
        MySession session = Load(folder, "Planets", 1.0);
        WorldStore.Update();
        new Thing("another/1", Text("another part's")).Start();
        for (int planet = 1; planet <= 4; planet++)
        {
            new Thing("weather/" + planet, Text("planet " + planet)).Start();
            WorldStore.KeepLast("weather/", 2);
            if (planet < 4) WorldStore.Release("weather/" + planet);
        }
        Save(session, "1");
        Func<string> held = delegate () { return string.Join(", ", FileOf(Ours(folder)).Sections.Select(one => one.Name).ToArray()); };
        Expect("at the fourth, the two before it are kept and the first is not, in the order they were left (" + held() + ")", held() == "weather/2, weather/3, another/1, weather/4");
        Leave();
        Load(folder, "Planets", 1.0);
        WorldStore.Update();
        new Thing("weather/5", Text("planet 5")).Start();
        WorldStore.KeepLast("weather/", 2);
        Save(session = MySession.Static, "2");
        Expect("which holds from one visit to the next (" + held() + ")", held() == "weather/3, another/1, weather/4, weather/5" || held() == "weather/3, weather/4, another/1, weather/5" || held() == "another/1, weather/3, weather/4, weather/5");
        new Thing("another/1", null) { Gone = true }.Start();
        Save(session, "3");
        Expect("a part that says there is nothing to keep any more has nothing kept (" + held() + ")", !held().Contains("another/1"));
        Leave();
        Logged();
    }

    // ---- the new weather

    static string Air(string folder) { WorldFile file = FileOf(Ours(folder)); return file == null ? null : file.Sections.Select(one => one.Name).FirstOrDefault(one => one.StartsWith("air/", StringComparison.Ordinal)); }
    static string Holds(string folder) { WorldFile file = FileOf(Ours(folder)); return file == null ? "nothing" : string.Join(", ", file.Sections.Select(one => one.Name.Substring(0, one.Name.IndexOf('/'))).OrderBy(one => one, StringComparer.Ordinal).ToArray()); }
    static bool Until(Func<bool> there, double seconds) { for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(3)) if (there()) return true; return there(); }
    static void Come(string folder, string name, out MySession session) { session = Load(folder, name, 1.0); WorldStore.Update(); }
    static void AnotherInHand() { string ignored; Sky.TestNew = -1f; WeatherMap.SelfCheck(20, out ignored); Sky.TestNew = 1f; }
    static void Two(string what, string[] one, string[] other, int lines) { Say("         " + what); for (int n = 0; n < Math.Min(lines, Math.Min(one.Length, other.Length)); n++) { Say("           before: " + one[n]); Say("           after:  " + other[n]); } }

    // (What the world's clock stands at as a planet's weather is come to: what it stood at in the save, where one is loaded.)
    static void WorldAt(double seconds)
    {
        FieldInfo moment = typeof(SunPath).GetField("_moment", All);
        object now = moment.GetValue(null), then = Activator.CreateInstance(now.GetType(), true);
        foreach (FieldInfo field in now.GetType().GetFields(All | BindingFlags.Instance)) if (!field.IsStatic) field.SetValue(then, field.Name == "World" ? (object)seconds : field.GetValue(now));
        moment.SetValue(null, then);
    }

    static void TheNewWeather()
    {
        Say("The new weather, kept with a world:");
        float speed = WeatherState.SkySpeed, newWeather = Sky.TestNew;
        CultureInfo c = CultureInfo.InvariantCulture;
        Sky.TestNew = 1f;
        WeatherState.SkySpeed = 240f;
        try
        {
            // It is run, saved, and run on without another save: then the game goes down.
            string folder = World("New weather");
            MySession session;
            Come(folder, "New weather", out session);
            WorldAt(5000.0);
            bool begins = !WeatherMap.TestCome();
            string first = WeatherMap.TestState(), lows = WeatherMap.TestLows();
            Expect("in a new world it begins, and is run in (" + first + ")", begins);
            WeatherMap.TestPass(6.13);
            VRageMath.Vector3 place = WeatherMap.TestStormiest();
            string[] lines, back;
            string shown = WeatherMap.TestShown(), cells = WeatherMap.TestCells(place, out lines);
            double world = WeatherMap.TestWorld;
            Say("         at the save it is shown at " + shown);
            Say("         round the stormiest place there are " + cells);
            Save(session, "1");
            string kept = Logged().Split('\n').Last(l => l.Contains("kept with \"New weather\""));
            Say("         log: " + kept.Substring(kept.IndexOf("World store", StringComparison.Ordinal)).Trim());
            WorldFile.Section section = FileOf(Ours(folder)).Sections.FirstOrDefault(one => one.Name == Air(folder));
            Expect("it is in the world's file, as \"" + Air(folder) + "\"", section != null);
            Say("         " + section.Length + " bytes, packed to " + section.Bytes.Length);
            string why;
            byte[] plain = section.Unpacked(out why), file = File.ReadAllBytes(Ours(folder));
            Expect("nobody's name is in it, nor a path, nor this PC's name", !new[] { Environment.UserName, Environment.MachineName, _work, "\\Users\\", "AppData", "Made up" }.Any(word => Has(plain, Encoding.UTF8.GetBytes(word)) || Has(plain, Encoding.Unicode.GetBytes(word))));
            double after = WeatherMap.TestModelClock + 40 * WeatherMap.TestModelStep, between = after - 0.4 * WeatherMap.TestModelStep;
            WeatherMap.TestPassTo(after);
            string later = WeatherMap.TestState();
            WeatherMap.TestPass(0.25);
            Conditions.HoldClock(between, 240.0);
            string shownLater = WeatherMap.TestShown(), cellsLater = WeatherMap.TestCells(place, out back);
            Say("         40 steps on, never saved: " + later);

            for (int visit = 1; visit <= 2; visit++)
            {
                Leave();
                WeatherMap.TestLeave();
                AnotherInHand();
                Come(folder, "New weather", out session);
                WorldAt(world);
                var clock = Stopwatch.StartNew();
                WeatherMap.TestCome(true);
                double read = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                bool goesOn = WeatherMap.TestCome();
                double took = clock.Elapsed.TotalMilliseconds;
                string again = WeatherMap.TestShown(), cellsBack = WeatherMap.TestCells(place, out back);
                string log = Logged();
                string said = log.Split('\n').FirstOrDefault(l => l.Contains("stands as it was seen last"));
                string times = visit == 1 ? "the game has gone down, and the world is loaded from that save: " : "loaded from it once more: ";
                Expect(times + "it goes on from it", goesOn && said != null);
                if (said != null) Say("         log: " + said.Substring(said.IndexOf("Weather model", StringComparison.Ordinal)).Trim() + " (On the game's thread it is read out of the file in " + read.ToString("0", c) + " ms; it is there to be seen after " + took.ToString("0", c) + ".)");
                Expect("   what is shown is the same to the bit: the clock, and the conditions of the steps on either side of it", again == shown);
                if (again != shown) Say("         it is shown at " + again);
                Expect("   there are the same cells round that place, each of them to the bit (" + cellsBack + ")", cellsBack == cells);
                if (visit == 1) Two("the cells there that rain hardest:", lines, back, 4);
                WeatherMap.TestPassTo(after);
                string state = WeatherMap.TestState();
                Expect("   40 steps on the model stands where it stood without the break, to the bit (" + state + ")", state == later);
                WeatherMap.TestPass(0.25);
                Conditions.HoldClock(between, 240.0);
                string shownBack = WeatherMap.TestShown(), cellsThen = WeatherMap.TestCells(place, out back);
                Expect("   and so do what is shown then, and the cells", shownBack == shownLater && cellsThen == cellsLater);
                Expect("   the file is as it was", Same(File.ReadAllBytes(Ours(folder)), file));
            }

            // Loaded once more from the menu in the game, over the world that is running: the game goes from the one to the other within one update, and the weather there is now is still in hand.
            Come(folder, "New weather", out session);
            WorldAt(world);
            Expect("loaded over the running world from the game's own menu: it stands as in the save, and not as it had come to stand", WeatherMap.TestCome() && WeatherMap.TestShown() == shown && WeatherMap.TestCells(place, out back) == cells && Same(File.ReadAllBytes(Ours(folder)), file));

            // Saved as another world, the moment it has been loaded.
            Leave();
            WeatherMap.TestLeave();
            Come(folder, "New weather", out session);
            WeatherMap.TestCome();
            CopyOf(session, "2", "New weather 2").Save(null, null, null);
            session.Name = "New weather 2";
            WorldStore.Update();
            Expect("there is something to save of it the moment it has been loaded", WeatherMap.TestCopy() >= 0.0);
            Leave();
            WeatherMap.TestLeave();
            Come(Path.Combine(_saves, "New weather 2"), "New weather 2", out session);
            WorldAt(world);
            Expect("saved as another world then, the copy stands where the first one did, and has the same cells", WeatherMap.TestCome() && WeatherMap.TestShown() == shown && WeatherMap.TestCells(place, out back) == cells);
            WeatherMap.TestPassTo(after);
            Save(session, "3");
            string third = WeatherMap.TestShown();
            Leave();
            WeatherMap.TestLeave();
            WorldAt(WeatherMap.TestWorld);
            Come(Path.Combine(_saves, "New weather 2"), "New weather 2", out session);
            Expect("   saved there again later, it goes on from that, and the first world still has what it had", WeatherMap.TestCome() && WeatherMap.TestShown() == third && Same(File.ReadAllBytes(Ours(folder)), file));

            // The planet is left for another and come back to, in the same visit, just after the time speed has been moved about.
            WeatherMap.TestPass(1.37);
            foreach (float fast in new[] { 2000f, 600f, 240f }) { WeatherState.SkySpeed = fast; WeatherMap.TestPass(0.45); }
            shown = WeatherMap.TestShown();
            var held = Stopwatch.StartNew();
            WeatherMap.TestLeave();
            double letGo = held.Elapsed.TotalMilliseconds;
            WorldAt(WeatherMap.TestWorld + 4.0);
            AnotherInHand();
            Expect("left for another planet just after the time speed was moved about, and come back to at once, it stands as it was seen last", WeatherMap.TestCome() && WeatherMap.TestShown() == shown);
            Say("         let go in " + letGo.ToString("0.0", c) + " ms on the game's thread");
            double stood = WeatherMap.TestShownClock;
            WeatherMap.TestLeave();
            WorldAt(WeatherMap.TestWorld + 1800.0);
            bool wentOn = WeatherMap.TestCome();
            double on = WeatherMap.TestShownClock - stood;
            Expect("come back to after half an hour of the world's, it has gone on by that at the time speed of 240 (" + (on / 3600.0).ToString("0.00", c) + " hours of 120), and there is something to save of it", wentOn && Math.Abs(on - 1800.0 * 240.0) < 600.0 && WeatherMap.TestCopy() >= 0.0);
            string gone = Logged().Split('\n').FirstOrDefault(l => l.Contains("have gone by"));
            if (gone != null) Say("         log: " + gone.Substring(gone.IndexOf("Weather model", StringComparison.Ordinal)).Trim());

            // At a time speed of 1 the next step is a minute away. What has been set in the menu a second before has to be in what is kept all the same.
            // (One step further each time: every second of them is one after which the state is copied anyhow.)
            // (And one of the new weather's own controls with it, where the build has them. They are the owner's and not the world's, and so not in the file: the steps taken again have to go by them as they stand.)
            FieldInfo control = typeof(WeatherState).GetField("ModelRising", BindingFlags.Public | BindingFlags.Static);
            float deep = WeatherState.WeatherDepth;
            int same = 0;
            float[] moved = { 1.15f, 1.3f, 1.1f, 0.9f, 1.2f, 1f };
            foreach (float by in moved)
            {
                WeatherState.SkySpeed = 60f;
                WeatherMap.TestPassTo(WeatherMap.TestModelClock + WeatherMap.TestModelStep);
                WeatherState.SkySpeed = 1f;
                WeatherMap.TestPass(1.5);
                WeatherState.WeatherDepth = deep * by;
                if (control != null) control.SetValue(null, 2f - by);
                WeatherMap.TestPass(1.5);
                shown = WeatherMap.TestShown();
                cells = WeatherMap.TestCells(place, out lines);
                WeatherMap.TestLeave();
                WorldAt(WeatherMap.TestWorld);
                AnotherInHand();
                if (WeatherMap.TestCome() && WeatherMap.TestShown() == shown && WeatherMap.TestCells(place, out back) == cells) same++;
            }
            Expect("at a time speed of 1, the weather's depth" + (control != null ? " and how hard air rises" : "") + " moved in the menu and the planet left a second later: it is seen as it was, with the same cells (" + same + " times of " + moved.Length + ")", same == moved.Length);
            if (control != null) control.SetValue(null, 1f);
            WeatherState.WeatherDepth = deep;

            // At a time speed of 1, Moisture moved: within seconds the weather is brought round to it from a copy of its state some
            // crossings back (WeatherMap.Turn.cs), and what is shown glides over to it. Saved right after that, it comes back as it was seen.
            FieldInfo moisture = typeof(WeatherState).GetField("ModelMoisture", BindingFlags.Public | BindingFlags.Static);
            WeatherState.SkySpeed = 240f;
            WeatherMap.TestPass(60.0);
            WeatherState.SkySpeed = 1f;
            WeatherMap.TestPass(1.5);
            int turns = WeatherMap.TestTurns;
            moisture.SetValue(null, 1.6f);
            WeatherMap.TestPass(8.0);
            bool turned = WeatherMap.TestTurns == turns + 1;
            shown = WeatherMap.TestShown();
            cells = WeatherMap.TestCells(place, out lines);
            WeatherMap.TestLeave();
            WorldAt(WeatherMap.TestWorld);
            AnotherInHand();
            bool cameBack = WeatherMap.TestCome(), sameShown = WeatherMap.TestShown() == shown, sameCells = WeatherMap.TestCells(place, out back) == cells;
            Expect("at a time speed of 1, Moisture moved: the weather is brought round to it within 8 s (" + (turned ? "it was" : "IT WAS NOT") + "), and the planet left at once: it is seen as it was, with the same cells", turned && cameBack && sameShown && sameCells);
            if (!sameShown || !sameCells) Say("         " + (sameShown ? "" : "what is shown is another; ") + (sameCells ? "" : "the cells are others"));
            moisture.SetValue(null, 1f);
            WeatherState.SkySpeed = 240f;
            Leave();
            WeatherMap.TestLeave();

            // Each world has its own.
            string other = World("Another world");
            Come(other, "Another world", out session);
            WorldAt(5000.0);
            WeatherMap.TestCome();
            string otherFirst = WeatherMap.TestState();
            Expect("another world, with the same planet in it, has its own weather from the start", otherFirst != first && WeatherMap.TestLows() != lows);
            Say("         the strongest lows after the run-in, degrees north and east: " + lows + " | there: " + WeatherMap.TestLows());
            Leave();
            WeatherMap.TestLeave();
            Come(other, "Another world", out session);
            Expect("begun once more it has the same again, to the bit", !WeatherMap.TestCome() && WeatherMap.TestState() == otherFirst);
            Leave();
            WeatherMap.TestLeave();

            Unusable(folder, file);
            Switched();
        }
        finally
        {
            WeatherMap.TestLeave();
            Sky.TestNew = newWeather;
            WeatherState.SkySpeed = speed;
            ClearAside();
            Logged();
        }
    }

    static bool Has(byte[] all, byte[] part)
    {
        for (int at = 0; at + part.Length <= all.Length; at++)
        {
            int n = 0;
            while (n < part.Length && all[at + n] == part[n]) n++;
            if (n == part.Length) return true;
        }
        return false;
    }

    // A file that the new weather cannot be taken up from: it begins afresh, with one line in the log, and the save is left alone.
    static void Unusable(string folder, byte[] good)
    {
        MySession session;
        string why;
        WorldFile whole = WorldFile.Read(good, out why);
        WorldFile.Section section = whole.Sections.First(one => one.Name.StartsWith("air/", StringComparison.Ordinal));
        byte[] plain = section.Unpacked(out why), flipped = (byte[])good.Clone(), none = (byte[])plain.Clone();
        flipped[good.Length / 2] ^= 4;
        Func<int, byte[], byte[]> with = delegate (int version, byte[] state) { var made = new WorldFile { World = whole.World, Played = whole.Played, Written = whole.Written, Build = whole.Build, Seed = whole.Seed }; made.Sections.Add(WorldFile.Section.Of(section.Name, version, state)); return made.ToBytes(); };
        var bad = new Dictionary<string, byte[]>
        {
            { "damaged", flipped }, { "cut short", good.Take(good.Length / 3).ToArray() }, { "its part cut short", with(section.Version, plain.Take(plain.Length / 2).ToArray()) },
            { "of a newer build", with(section.Version + 1, plain) }, { "of an older layout", with(section.Version - 1, plain) }, { "of a planet two metres larger", good }
        };
        foreach (KeyValuePair<string, byte[]> one in bad)
        {
            File.WriteAllBytes(Ours(folder), one.Value);
            float radius = Sky.TestRadius;
            if (one.Key.Contains("larger")) Sky.TestRadius = radius + 2f;
            Logged();
            Come(folder, "New weather", out session);
            bool goesOn = WeatherMap.TestCome(true);
            Sky.TestRadius = radius;
            string[] log = Logged().Split('\n').Where(l => l.Contains("egins afresh")).ToArray();
            Expect(one.Key + ": it begins afresh, with one line in the log, and the save is left alone", !goesOn && log.Length == 1 && Same(File.ReadAllBytes(Ours(folder)), one.Value));
            if (log.Length > 0) Say("         log: " + log[0].Substring(log[0].IndexOf("World store", StringComparison.Ordinal)).Trim().Replace(_work, "..."));
            WeatherMap.TestLeave();
            Leave();
        }

        // A number that is none, and an error that comes a second time.
        File.WriteAllBytes(Ours(folder), good);
        Come(folder, "New weather", out session);
        bool there = WeatherMap.TestCome();
        WeatherMap.TestSpoilNew();
        Save(session, "bad");
        Leave();
        WeatherMap.TestLeave();
        Logged();
        Come(folder, "New weather", out session);
        Expect("with a number in it that is none it begins afresh", there && !WeatherMap.TestCome(true) && Logged().Contains("there are numbers in it that are none"));
        Leave();

        File.WriteAllBytes(Ours(folder), good);
        Come(folder, "New weather", out session);
        WeatherMap.TestCome();
        Sky.TestFaultClock = 1000f;
        Faults.Stop(Faults.NewModel, new InvalidOperationException("made for the check"));
        Save(session, "4");
        Expect("stopped once on an error, it is kept, and is tried from there", Air(folder) != null);
        Sky.TestFaultClock = 1010f;
        bool waits = Faults.Holds(Faults.NewModel);
        Faults.Stop(Faults.NewModel, new InvalidOperationException("made for the check"));
        Save(session, "5");
        Sky.TestFaultClock = 0f;
        Expect("stopped twice, it is not", !waits && Air(folder) == null);
        Faults.Clear(Faults.NewModel);
        Leave();
        WeatherMap.TestLeave();
        Logged();
    }

    // From the one weather to the other and back, with saves in between, on the threads they have in the game.
    static void Switched()
    {
        Say("The switch between the two weathers, with saves in between:");
        CultureInfo c = CultureInfo.InvariantCulture;
        string folder = World("Switched");
        MySession session;
        bool goesOn;
        Come(folder, "Switched", out session);
        Sky.TestNew = -1f;
        WeatherMap.TestKeep(60, out goesOn);
        string old = WeatherMap.TestStep(0);
        Save(session, "1");
        Expect("with the old weather a save has that alone (" + Holds(folder) + ")", Holds(folder) == "weather");

        WeatherState.SkySpeed = 5000f;
        WeatherMap.TestSwitch(true);
        bool running = Until(() => WeatherMap.TestStepsToGo > 0, 30.0);
        Save(session, "2");
        Expect("switched to the new one and saved while that is being run in, it has the old one as it stood (" + WeatherMap.TestStepsToGo + " steps to go: " + Holds(folder) + ")", running && Holds(folder) == "weather");
        bool seen = Until(() => WeatherMap.TestIsSeen, 60.0);
        var copied = new List<double>();
        for (int n = 0; n < 100; n++) { Thread.Sleep(7); double took = WeatherMap.TestCopy(); if (took >= 0.0) copied.Add(took); }
        double clock = WeatherMap.TestModelClock;
        Thread.Sleep(300);
        bool steps = WeatherMap.TestModelClock > clock;
        copied.Sort();
        Expect("a hundred copies for a save, taken on this thread while the model steps as fast as it can: " + (copied.Count == 0 ? "none" : copied[copied.Count / 2].ToString("0.000", c) + " ms in the middle, " + copied[copied.Count - 1].ToString("0.000", c) + " at the most")
            + " (under 3 is wanted)", seen && steps && copied.Count == 100 && copied[99] < 3.0);
        WeatherState.SkySpeed = 0f;
        Thread.Sleep(700);
        string shown = WeatherMap.TestShown();
        Save(session, "3");
        Expect("saved with the new one, it has both (" + Holds(folder) + ")", Holds(folder) == "air, weather" && WeatherMap.TestShown() == shown);

        WeatherMap.TestSwitch(false);
        string now = WeatherMap.TestStep(0);
        Expect("switched back, the old one goes on from where it stood (" + now + ")", !WeatherMap.TestIsNew && now == old);
        Save(session, "4");
        Expect("saved then, it still has both", Holds(folder) == "air, weather");
        WeatherMap.TestSwitch(true);
        Expect("switched on again, the new one stands as it was seen last", Until(() => WeatherMap.TestIsSeen, 30.0) && WeatherMap.TestShown() == shown);
        WeatherMap.TestSwitch(false);
        Leave();
        WeatherMap.TestLeave();

        Come(folder, "Switched", out session);
        now = WeatherMap.TestKeep(1, out goesOn);
        Expect("loaded with the old weather, that goes on from the save (" + now + ")", goesOn && now == old);
        Leave();
        WeatherMap.TestLeave();
        Sky.TestNew = 1f;
        Come(folder, "Switched", out session);
        Expect("loaded with the new one, that stands as it was seen before it was switched off", WeatherMap.TestCome() && WeatherMap.TestShown() == shown);
        for (int n = 0; n < 12; n++) Save(session, "again");
        copied.Clear();
        foreach (string line in Logged().Split('\n').Where(l => l.Contains("copied out in "))) copied.Add(double.Parse(Between(line, "copied out in ", " ms"), CultureInfo.InvariantCulture));
        copied.Sort();
        Say("         twelve saves: copied out on the game's thread in " + Show(copied));
        Leave();
        WeatherMap.TestLeave();
        Logged();
    }

    // Today's weather model, on the made-up planet of the checks, in a made-up world.
    static void TheWeather()
    {
        Say("The weather itself, kept with a world:");
        string folder = World("Weather");
        MySession session = Load(folder, "Weather", 1.0);
        WorldStore.Update();
        bool goesOn;
        WeatherMap.TestKeep(300, out goesOn);
        Expect("in a new world it begins", !goesOn);
        string saved = WeatherMap.TestStep(0);
        Say("         at the save: " + saved);
        Save(session, "1");
        string kept = Logged().Split('\n').Last(l => l.Contains("kept with \"Weather\""));
        Say("         log: " + kept.Substring(kept.IndexOf("World store", StringComparison.Ordinal)).Trim());
        string later = WeatherMap.TestStep(150);
        Say("         150 steps on, not saved: " + later);
        Leave();
        WeatherMap.TestLeave();

        // (Another weather is in hand meanwhile, so that nothing can be left standing from the first.)
        string ignored;
        WeatherMap.SelfCheck(20, out ignored);
        session = Load(folder, "Weather", 1.0);
        WorldStore.Update();
        var clock = Stopwatch.StartNew();
        string back = WeatherMap.TestKeep(1, out goesOn);
        double took = clock.Elapsed.TotalMilliseconds;
        Expect("in the next visit it stands where it stood at the save, to the bit (" + back + ")", goesOn && back == saved);
        string again = WeatherMap.TestStep(150);
        Expect("and goes on as it did the first time, to the bit (" + again + ")", again == later);

        // Another planet is gone to and come back from: it stands as it was left, with no save between.
        clock.Restart();
        WeatherMap.TestLeave();
        double left = clock.Elapsed.TotalMilliseconds;
        WeatherMap.SelfCheck(20, out ignored);
        clock.Restart();
        back = WeatherMap.TestKeep(1, out goesOn);
        Expect("left for another planet and come back to, it stands as it was left", goesOn && back == later);
        Say("         on the game's thread: taken up out of the file in " + took.ToString("0", CultureInfo.InvariantCulture) + " ms, let go in " + left.ToString("0", CultureInfo.InvariantCulture)
            + " ms, taken up again in " + clock.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms (with the number in the log that stands for it)");

        WeatherMap.TestSpoil();
        Save(session, "2");
        Leave();
        WeatherMap.TestLeave();
        Logged();
        session = Load(folder, "Weather", 1.0);
        WorldStore.Update();
        WeatherMap.TestKeep(30, out goesOn);
        string log = Logged();
        Expect("with a number in it that is none, it begins afresh", !goesOn && log.Contains("there are numbers in it that are none"));

        // (What a save costs the game's own thread: the weather is copied between two of its steps.)
        for (int i = 0; i < 12; i++) Save(session, "again");
        var copied = new List<double>();
        foreach (string line in Logged().Split('\n').Where(l => l.Contains("kept with \"Weather\""))) copied.Add(double.Parse(Between(line, "copied out in ", " ms"), CultureInfo.InvariantCulture));
        copied.Sort();
        Say("         twelve saves: copied out on the game's thread in " + Show(copied));

        // Its stepping has stopped twice on an error. (The clock of the waits is held by the check.)
        Sky.TestFaultClock = 1000f;
        Faults.Stop(Faults.ModelSteps, new InvalidOperationException("made for the check"));
        Save(session, "4");
        Expect("stopped once on an error, its stepping may go on: it is kept", FileOf(Ours(folder)) != null && FileOf(Ours(folder)).Sections.Count == 1);
        Sky.TestFaultClock = 1010f;
        bool waits = Faults.Holds(Faults.ModelSteps);
        Faults.Stop(Faults.ModelSteps, new InvalidOperationException("made for the check"));
        Save(session, "5");
        Sky.TestFaultClock = 0f;
        Expect("stopped twice, it is not: the next visit begins afresh", !waits && !File.Exists(Ours(folder)));
        Leave();
        WeatherMap.TestLeave();
        Faults.Clear(Faults.ModelSteps);
        ClearAside();
        Logged();
    }

    // What lies on the ground, on the same made-up planet, with snow and then rain set by hand round the camera.
    static void TheGround()
    {
        Say("What lies on the ground, kept with a world:");
        string folder = World("Ground");
        MySession session = Load(folder, "Ground", 1.0);
        WorldStore.Update();
        GroundRecord.Reset();
        string bare = GroundRecord.TestMeet();
        for (int i = 0; i < 12; i++) GroundRecord.TestFall(true);
        string saved = GroundRecord.TestTaken();
        Save(session, "1");
        string kept = Logged().Split('\n').Last(l => l.Contains("kept with \"Ground\""));
        Say("         log: " + kept.Substring(kept.IndexOf("World store", StringComparison.Ordinal)).Trim());
        for (int i = 0; i < 12; i++) GroundRecord.TestFall(false);
        string later = GroundRecord.TestTaken();
        Expect("it snows, it is saved, and then it rains (" + bare + "; " + saved + "; " + later + ")", bare != saved && later != saved);
        Leave();
        GroundRecord.Reset();

        session = Load(folder, "Ground", 1.0);
        WorldStore.Update();
        var clock = Stopwatch.StartNew();
        string back = GroundRecord.TestMeet();
        double took = clock.Elapsed.TotalMilliseconds;
        Expect("left without saving and loaded again, on the ground lies what lay there at the save, to the bit", back == saved);
        for (int i = 0; i < 12; i++) GroundRecord.TestFall(false);
        Expect("and under the same rain it goes on as it did the first time, to the bit", GroundRecord.TestTaken() == later);
        Save(session, "2");
        Leave();
        GroundRecord.Reset();

        session = Load(folder, "Ground", 1.0);
        WorldStore.Update();
        Expect("saved later, the next visit has the later of the two", GroundRecord.TestMeet() == later);
        for (int i = 0; i < 12; i++) Save(session, "again");
        var copied = new List<double>();
        foreach (string line in Logged().Split('\n').Where(l => l.Contains("kept with \"Ground\""))) if (line.Contains("copied out in ")) copied.Add(double.Parse(Between(line, "copied out in ", " ms"), CultureInfo.InvariantCulture));
        copied.Sort();
        Say("         taken up out of the file in " + took.ToString("0", CultureInfo.InvariantCulture) + " ms of the game's thread; twelve saves: copied out on it in " + Show(copied));
        Leave();
        GroundRecord.Reset();
        session = Load(World("Ground too"), "Ground too", 1.0);
        WorldStore.Update();
        Expect("another world with the same planet in it has nothing of it", GroundRecord.TestMeet() == bare);
        Leave();
        GroundRecord.Reset();
        Logged();
    }

    // What lies on things (Scene.Keep.cs): three ships and the player, and the ground round the camera.
    static void TheThings()
    {
        Say("What lies on things, kept with a world:");
        string folder = World("Things");
        MySession session = Load(folder, "Things", 1.0);
        WorldStore.Update();
        // (A file from a build before this one: something else of ours is kept in it, and nothing of things.)
        new Thing("other", Text("other 1")).Start();
        Save(session, "0");
        Leave();
        session = Load(folder, "Things", 1.0);
        WorldStore.Update();
        Logged();
        Scene.TestMeet();
        Expect("a world saved by an older build, whose file has no section for things: bare, and nothing said in the log", FileOf(Ours(folder)) != null && SectionOf(Ours(folder), "things") == null && Scene.TestTaken() == "nothing" && !Logged().Contains("Scene:"));
        Scene.TestLay(5, 9000L, 9001L, 9002L, 9003L);
        string saved = Scene.TestTaken();
        byte[] packed = Scene.TestPacked();
        Save(session, "1");
        Scene.TestLay(6, 9000L, 9001L, 9002L, 9003L);
        string later = Scene.TestTaken();
        Expect("snow, wet and dust are laid on the ground, the player and three ships, and saved; then more (" + saved + "; " + later + ")", saved != "nothing" && saved.StartsWith("4 things", StringComparison.Ordinal) && later != saved);
        Leave();
        Scene.Reset();

        session = Load(folder, "Things", 1.0);
        WorldStore.Update();
        Scene.TestMeet();
        Expect("left without saving and loaded again, everything has on it what it had at the save, to the byte", Scene.TestTaken() == saved && Same(Scene.TestPacked(), packed));
        string met = Scene.TestMetAgain();
        Expect("no time has gone by: met again, nothing on any of them is less (" + met + ")", met.Length > 0 && met.Split(';').All(one => one.Length == 0 || one.EndsWith(" same", StringComparison.Ordinal)) && Same(Scene.TestPacked(), packed));
        Expect("   and the log says so once", Times(Logged(), "Scene: what lay on 4 things") == 1);

        // One of the ships is gone from the world.
        Func<long, bool> exists = Scene.Exists;
        Scene.Exists = id => id != 9002L;
        int dropped = Scene.DropGone();
        Scene.Exists = exists;
        Expect("a ship that is no longer in the world is dropped, and only it (" + dropped + ")", dropped == 1 && Scene.TestTaken().StartsWith("3 things", StringComparison.Ordinal));
        Save(session, "2");
        Leave();
        Scene.Reset();
        session = Load(folder, "Things", 1.0);
        WorldStore.Update();
        Scene.TestMeet();
        string three = Scene.TestTaken();
        Expect("   and the next visit has three things, not four (" + three + ")", three.StartsWith("3 things", StringComparison.Ordinal));
        Leave();
        Scene.Reset();

        // The section is damaged: cut short by ten bytes, the file itself sound.
        WorldFile whole = FileOf(Ours(folder)), damaged = new WorldFile { World = whole.World, Played = whole.Played, Written = whole.Written, Build = whole.Build, Seed = whole.Seed };
        foreach (WorldFile.Section section in whole.Sections)
        {
            if (section.Name != "things") { damaged.Sections.Add(section); continue; }
            string why;
            byte[] plain = section.Unpacked(out why);
            byte[] cut = new byte[plain.Length - 10];
            Buffer.BlockCopy(plain, 0, cut, 0, cut.Length);
            damaged.Sections.Add(WorldFile.Section.Of("things", section.Version, cut).Packed());
        }
        File.WriteAllBytes(Ours(folder), damaged.ToBytes());
        ClearAside();
        Logged();
        session = Load(folder, "Things", 1.0);
        WorldStore.Update();
        Scene.TestMeet();
        string log = Logged();
        Expect("a damaged section: everything begins bare, it is set aside, and the log says so once", Scene.TestTaken() == "nothing" && Aside() == 1 && Times(log, "It begins afresh") == 1 && Times(log, "\"things\"") >= 1);
        foreach (string line in log.Split('\n').Where(l => l.Contains("It begins afresh"))) Say("         log: " + line.Substring(line.IndexOf("World store", StringComparison.Ordinal)).Trim().Replace(_work, "..."));
        Leave();
        Scene.Reset();
        ClearAside();

        session = Load(World("Things too"), "Things too", 1.0);
        WorldStore.Update();
        Scene.TestMeet();
        Expect("another world has nothing of it", Scene.TestTaken() == "nothing");
        Leave();
        Scene.Reset();
        Logged();
    }

    static string Between(string text, string before, string after) { int at = text.IndexOf(before, StringComparison.Ordinal) + before.Length; return text.Substring(at, text.IndexOf(after, at, StringComparison.Ordinal) - at); }
    static string Show(List<double> sorted) { return sorted[sorted.Count / 2].ToString("0.0", CultureInfo.InvariantCulture) + " ms in the middle, " + sorted[0].ToString("0.0", CultureInfo.InvariantCulture) + " to " + sorted[sorted.Count - 1].ToString("0.0", CultureInfo.InvariantCulture); }

    static void Costs()
    {
        Say("What it costs with a state of eight million bytes, as large as the weather model's of today:");
        string folder = World("Large");
        MySession session = Load(folder, "Large", 1.0);
        WorldStore.Update();
        byte[] state = Field(40, 2097152);
        Thing a = new Thing("weather", state).Start();
        Logged();
        for (int i = 0; i < 12; i++) Save(session, "again");
        var copied = new List<double>();
        var made = new List<double>();
        string size = "?";
        foreach (string line in Logged().Split('\n').Where(l => l.Contains("kept with \"Large\"")))
        {
            copied.Add(double.Parse(Between(line, "copied out in ", " ms"), CultureInfo.InvariantCulture));
            made.Add(double.Parse(Between(line, "beside the game in ", " ms"), CultureInfo.InvariantCulture));
            size = Between(line, "game saved it, ", ",");
        }
        copied.Sort();
        made.Sort();
        Say("         a file of " + size + ". Twelve saves: copied out on the game's thread in " + Show(copied) + "; made into bytes on a worker in " + Show(made));
        var clock = new Stopwatch();
        Leave();
        clock.Restart();
        Load(folder, "Large", 1.0);
        WorldStore.Update();
        double looking = clock.Elapsed.TotalMilliseconds;
        a = new Thing("weather", null).Start();
        Expect("it comes back to the byte; on loading, " + looking.ToString("0.0", CultureInfo.InvariantCulture) + " ms to read the file and " + (clock.Elapsed.TotalMilliseconds - looking).ToString("0.0", CultureInfo.InvariantCulture) + " ms to unpack it", Same(a.Got, state));
        Leave();
    }
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-store-check-" + [Guid]::NewGuid().ToString("N"))
if ($work.StartsWith($env:APPDATA, [StringComparison]::OrdinalIgnoreCase)) { throw "the scratch folder is inside the game's data: $work" }
New-Item -ItemType Directory -Force $work | Out-Null
# (The program finds the plugin beside itself, under the plugin's own name.)
$plugin = Join-Path $work "Weather Surfaces.dll"
Copy-Item (Resolve-Path $PluginDll).Path $plugin
$program = Join-Path $work "WsStoreCheck.exe"
$parts = @("System", "System.Core", $plugin) + @("0Harmony", "Sandbox.Game", "Sandbox.Common", "VRage", "VRage.Library", "VRage.Game", "VRage.Math" | ForEach-Object { Join-Path $GameBin "$_.dll" })
$netstandard = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) "netstandard.dll"
if (Test-Path $netstandard) { $parts += $netstandard }
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies $parts -IgnoreWarnings -TypeDefinition $driver

# (The player's own folders are only looked at here, to say that nothing in them changed.)
$own = { @("Saves", "WeatherSurfaces\worlds") | ForEach-Object { $p = Join-Path $env:APPDATA "SpaceEngineers\$_"; if (Test-Path $p) { Get-ChildItem $p -Directory -Recurse -Depth 1 | ForEach-Object { $_.FullName + " " + $_.LastWriteTimeUtc.Ticks } } } }
$before = (& $own) -join "`n"
$said = @(& $program $GameBin $work $Only)
$code = $LASTEXITCODE
$after = (& $own) -join "`n"
$said | Select-Object -First ([Math]::Max($said.Count - 1, 0)) | ForEach-Object { Write-Output $_ }
if ($Keep) { Write-Output "scratch folder kept: $work" } else { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
$untouched = $before -eq $after
Write-Output $(if ($untouched) { "the player's own saves: untouched" } else { "  FAULT  something in the player's own saves changed while this ran (the game may be running; if not, this check did it)" })
$last = if ($said.Count -gt 0) { [string]$said[-1] } else { "" }
if ($code -eq 0 -and $untouched -and $last -like "STORE CHECK PASSED*") { Write-Output $last } else { Write-Output $(if ($last -like "STORE CHECK FAILED*") { $last } else { "STORE CHECK FAILED (the check did not finish)" }); exit 1 }
