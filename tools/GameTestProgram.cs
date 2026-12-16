// A small program behind tools\game-test.ps1 and tools\gametest-check.ps1, which compile it when they need it. The plugin
// and the game's assemblies are loaded here and not in PowerShell (see tools\storm-check.ps1 for why). By its first word:
//
//   check <folder>          the test's own tests (GameTestCheck.cs), in a scratch folder
//   members                 every member of the game that the test uses, looked up one by one in the game's assemblies
//   reads <order> <data>    whether the plugin would go by this order: the script asks before it starts the game
//   pulsar <dll> <args...>  what the plugin loader makes of a command line, by its own reader
//   (anything else)         it was started in the place of the game, with the game's own command line: the stand-in
//
// The plugin is named by the environment variable WS_PLUGIN, the game's folder by WS_GAMEBIN, how the stand-in behaves by WS_STANDIN.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

public static class WsGameTestProgram
{
    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();
    private static readonly List<string> Folders = new List<string>();

    private static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        if (Found.TryGetValue(name, out a))
            return a;
        Found[name] = null;
        foreach (string folder in Folders)
        {
            string p = Path.Combine(folder, name + ".dll");
            if (!File.Exists(p))
                continue;
            a = Assembly.LoadFrom(p);
            Found[name] = a;
            break;
        }

        return a;
    }

    private static object Call(Assembly plugin, string type, string method, params object[] with)
    {
        Type t = plugin.GetType("WeatherSurfaces." + type, true);
        MethodInfo m = t.GetMethod(method, All);
        if (m == null)
            throw new Exception("not found in the plugin: " + type + "." + method);
        return m.Invoke(null, with);
    }

    private static void Say(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }

    public static int Main(string[] args)
    {
        // (No error box from Windows if this process dies: it would wait on the screen to be clicked.)
        SetErrorMode(0x8003);
        string bin = Environment.GetEnvironmentVariable("WS_GAMEBIN");
        if (!string.IsNullOrEmpty(bin))
            Folders.Add(bin);
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        string what = args.Length > 0 ? args[0] : "";
        try
        {
            switch (what)
            {
                case "check":
                    string said = (string)Call(Plugin(null), "GameTestCheck", "Run", args[1]);
                    Say(said.TrimEnd());
                    return said.Contains("ALL HOLDS") ? 0 : 1;
                case "members": return Members(Plugin(null));
                case "reads":
                    string reads = (string)Call(Plugin(null), "GameTestCheck", "Reads", args[1], args[2]);
                    Say(reads);
                    return reads.StartsWith("ok") ? 0 : 1;
                case "pulsar": return Pulsar(args);
                default: return StandIn(args);
            }
        }
        catch (Exception ex)
        {
            // (The stand-in is told to fall over now and then, and then it does, the hard way.)
            if (what != "check" && what != "members" && what != "reads" && what != "pulsar")
                throw;
            Say("STOPPED: " + (ex is TargetInvocationException ? ex.InnerException : ex));
            return 2;
        }
    }

    private static Assembly Plugin(string path)
    {
        return Assembly.Load(File.ReadAllBytes(path ?? Environment.GetEnvironmentVariable("WS_PLUGIN")));
    }

    // ---- in the place of the game -----------------------------------------------------------------------------------

    private static int StandIn(string[] args)
    {
        string how = Environment.GetEnvironmentVariable("WS_STANDIN") ?? "well";
        int at = Array.IndexOf(args, "-appdata");
        if (at < 0 || at + 1 >= args.Length)
            throw new Exception("the stand-in was started without -appdata, and will not touch the player's folder");
        string data = args[at + 1];
        if (how == "astray")
        {
            // (A game that does not go by -appdata: its log comes into the player's folder, here the made-up one of the check.)
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("WS_ASTRAY"), "SpaceEngineers_" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + ".log"), "made by the stand-in, in the wrong folder\r\n");
            System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
        }

        // What the game does with its folder, as far as the script has to do with it: a log, and the note of the last world.
        File.WriteAllText(Path.Combine(data, "SpaceEngineers_" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + ".log"),
            "made by the stand-in\r\n[WeatherSurfaces] Logic loaded\r\n" + (how == "fails" ? "[WeatherSurfaces] Cloud drawing stopped: made-up fault\r\n" : "") + "the end of it\r\n");
        Assembly plugin = Plugin(Path.Combine(data, "WeatherSurfaces", "bin", "WeatherSurfaces.Logic.dll"));
        string given = (string)plugin.GetType("WeatherSurfaces.DataFolder", true).GetField("Given", All).GetValue(null);
        if (!string.Equals(given, Path.GetFullPath(data), StringComparison.OrdinalIgnoreCase))
            throw new Exception("the plugin takes another data folder than the game: " + given);
        Call(plugin, "GameTestCheck", "StandIn", how, given);
        return 0;
    }

    // ---- the plugin loader's reader ---------------------------------------------------------------------------------

    private static int Pulsar(string[] args)
    {
        Folders.Add(Path.GetDirectoryName(args[1]));
        // (Read into memory, so that nothing of the owner's is held open.)
        Assembly shared = Assembly.Load(File.ReadAllBytes(args[1]));
        string[] line = new string[args.Length - 2];
        Array.Copy(args, 2, line, 0, line.Length);
        shared.GetType("Pulsar.Shared.Arguments.Parser", true).GetMethod("Initialize").Invoke(null, new object[] { line, true });
        Type flags = shared.GetType("Pulsar.Shared.Arguments.Flags", true);
        object now = flags.GetProperty("Current").GetValue(null, null), usual = Activator.CreateInstance(flags);
        foreach (PropertyInfo p in flags.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.GetIndexParameters().Length == 0 && !Equals(p.GetValue(now, null), p.GetValue(usual, null)))
                Say(p.Name + "=" + p.GetValue(now, null));
        return 0;
    }

    // ---- the game's members -----------------------------------------------------------------------------------------

    // Every one that the test's own code calls, reads or writes is looked up in the game's assemblies as they are now, and must be public; and
    // every method of that code is compiled for the machine, which fails if anything in it does not fit.
    private static int Members(Assembly plugin)
    {
        var mine = new List<Type>();
        foreach (Type t in plugin.GetTypes())
            for (Type top = t; top != null; top = top.DeclaringType)
                if (top.Name == "GameHands" || top.Name == "GameTest" || top.Name == "TestRun" || top.Name == "DataFolder" || top.Name == "TestTally")
                {
                    mine.Add(t);
                    break;
                }

        var methods = new List<MethodBase>();
        foreach (Type t in mine)
        {
            methods.AddRange(t.GetMethods(All));
            methods.AddRange(t.GetConstructors(All));
        }

        foreach (string one in new[] { "Tour.Place", "Tour.Most", "WeatherMap.get_StillToCome", "Settings.Knows" })
            methods.Add(plugin.GetType("WeatherSurfaces." + one.Split('.')[0], true).GetMethod(one.Split('.')[1], All));

        var used = new SortedDictionary<string, string>(StringComparer.Ordinal);
        int faults = 0, made = 0;
        foreach (MethodBase m in methods)
        {
            if (m == null)
            {
                faults++;
                Say("  FAULT  a method of the test's own is not there");
                continue;
            }

            if (m.IsAbstract)
                continue;
            try
            {
                if (!m.ContainsGenericParameters)
                    RuntimeHelpers.PrepareMethod(m.MethodHandle);
                made++;
                foreach (MemberInfo member in Uses(m))
                {
                    Type of = member.DeclaringType ?? member as Type;
                    if (of == null || of.Assembly == plugin)
                        continue;
                    string file = of.Assembly.GetName().Name;
                    if (!file.StartsWith("Sandbox") && !file.StartsWith("VRage") && !file.StartsWith("SpaceEngineers"))
                        continue;
                    bool open = of.IsVisible && (member is Type || member is MethodBase && ((MethodBase)member).IsPublic || member is FieldInfo && ((FieldInfo)member).IsPublic);
                    string name = of.FullName + (member is Type ? "" : "." + member.Name);
                    used[name] = open ? file : "NOT PUBLIC in " + file;
                    if (!open)
                        faults++;
                }
            }
            catch (Exception ex)
            {
                faults++;
                Say("  FAULT  " + m.DeclaringType.Name + "." + m.Name + ": " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        foreach (KeyValuePair<string, string> one in used)
            Say("  " + one.Key + "  (" + one.Value + ")");
        Say((faults == 0 ? "MEMBERS: ALL THERE" : "MEMBERS: " + faults + " FAULTS") + ": " + used.Count + " of the game's, used by " + made + " methods");
        return faults == 0 ? 0 : 1;
    }

    private static readonly OpCode[] One = new OpCode[256], Two = new OpCode[256];

    // What a method's code names: its instructions, read one after another.
    private static IEnumerable<MemberInfo> Uses(MethodBase m)
    {
        if (One[0].Size == 0 || One[0x28].Size == 0)
            foreach (FieldInfo f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var code = (OpCode)f.GetValue(null);
                if (code.Size == 1)
                    One[code.Value & 0xff] = code;
                else
                    Two[code.Value & 0xff] = code;
            }

        MethodBody body = m.GetMethodBody();
        if (body == null)
            yield break;
        byte[] il = body.GetILAsByteArray();
        Type[] ofType = m.DeclaringType != null && m.DeclaringType.IsGenericType ? m.DeclaringType.GetGenericArguments() : null, ofMethod = m.IsGenericMethod ? m.GetGenericArguments() : null;
        for (int at = 0; at < il.Length;)
        {
            OpCode code = il[at] == 0xfe ? Two[il[at + 1]] : One[il[at]];
            at += code.Size;
            switch (code.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: at += 1; break;
                case OperandType.InlineVar: at += 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: at += 8; break;
                case OperandType.InlineSwitch: at += 4 + 4 * BitConverter.ToInt32(il, at); break;
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    int token = BitConverter.ToInt32(il, at);
                    at += 4;
                    yield return m.Module.ResolveMember(token, ofType, ofMethod);
                    break;
                default: at += 4; break;
            }
        }
    }
}
