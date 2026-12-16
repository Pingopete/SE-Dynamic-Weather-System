# Offline check of what happens when a part of the plugin stops on an error (Faults.cs). Run after building; the game
# is not needed.
#
# A test fault (Sky.TestFault) is thrown from inside each part's own guarded work, so it takes the road a real error
# would. For each part the check then looks that:
#   - the part is marked stopped, with the message, and its saved setting is as it was (the field, and the whole text
#     of the settings file as it would be written, which must not change by a single character);
#   - it stays stopped until five seconds have gone, and then runs again;
#   - a part that keeps failing is tried after 5 s and after 30 s more, and then stays stopped however long is waited,
#     until it is told to try again (Faults.RetryAll, which the menu's Retry button and /ws retry call).
# The light volume, the air grid and the falling drops are drawn for real (the made-up storm, place 5): while stopped the picture must be
# the one with that part switched off, and after the retry it must be the ordinary picture again, pixel for pixel.
# The new weather system's cloud is drawn for real as well (with Sky.TestNew, over a made-up scene): while it is stopped
# the picture must be today's, and after the retry the new one's again, pixel for pixel.
# The weather model's stepping thread is run for real too: it is made to die, is seen to be started again by the
# game thread's watch, and is seen to step the weather afterwards. And the record of what lies on the ground: while it is
# stopped what lies there must stay as it was.
# The cloud drawing, cloud shadow in the game's sunlight, the weather model's update and the survey of the ground need the
# game to do their real work, so for those the check goes as far as the fault and the retry and no further.
#
# The registry's clock is held by the check (Sky.TestFaultClock), so nothing here waits out the thirty seconds.
# No settings file is read except the copy named, and none is written.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\fault-check.ps1 [-SettingsFile <file>] [-Hardware] [-Keep]
# The last line is FAULT CHECK PASSED or FAULT CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$SettingsFile = "",    # the settings to start from (a copy of settings.txt); the owner's own file if not given. It is only read.
    [switch]$Hardware,             # draw on the graphics card (far quicker than the processor standing in for one)
    [switch]$Keep                  # leave the scratch folder, with the pictures, afterwards
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (the same as tools\storm-check.ps1).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The check itself is compiled here into a small program of its own and run as a separate process, on a thread with a
# large stack: nothing of the plugin's or the game's is loaded into PowerShell, and no shader is compiled on
# PowerShell's own thread. The game's assemblies are found by compiled code, never by a script block (see
# tools\storm-check.ps1 for why).
$driver = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;

public static class WsFaultCheck
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static string _bin, _work;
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

    static int _faults;

    static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }

    static void Must(bool holds, string what)
    {
        string apart = _apart;
        _apart = "";
        if (holds) { Say("  ok     " + what); return; }
        _faults++;
        Say("  FAULT  " + what + apart);
    }

    // How far apart the last two pictures compared were, for the line that fails by it.
    static string _apart = "";

    static Type _sky, _state, _faultsType, _settings, _map;
    static float _clock = 1000f;

    static T Need<T>(T found, string what) where T : class
    {
        if (found == null) throw new Exception("not found in the plugin: " + what);
        return found;
    }

    static void SetSky(string name, float value) { Need(_sky.GetField(name, All), "Sky." + name).SetValue(null, value); }
    static float GetSky(string name) { return (float)Need(_sky.GetField(name, All), "Sky." + name).GetValue(null); }
    static string Written() { return (string)Need(_settings.GetMethod("Serialize", All), "Settings.Serialize").Invoke(null, null); }
    static bool Setting(string name) { return (bool)Need(_state.GetField(name, All), "WeatherState." + name).GetValue(null); }

    // The registry's clock, which stands still unless the check moves it.
    static void Wait(float seconds) { _clock += seconds; SetSky("TestFaultClock", _clock); }

    static object Part(string name) { return Need(_faultsType.GetField(name, All), "Faults." + name).GetValue(null); }
    static bool Stopped(object part) { return (bool)part.GetType().GetField("Stopped", All).GetValue(part); }
    static int Times(object part) { return (int)part.GetType().GetField("Times", All).GetValue(part); }
    static string Message(object part) { return (string)part.GetType().GetField("Message", All).GetValue(part); }
    static string RetryAll() { return (string)Need(_faultsType.GetMethod("RetryAll", All), "Faults.RetryAll").Invoke(null, null); }

    static void Fault(int part, int times) { SetSky("TestFault", part); SetSky("TestFaultTimes", times); }

    /// <summary>The one argument is a list, a line each: the build, the game's folder, the scratch folder, the settings file, whether to draw on the graphics card.</summary>
    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        string pluginPath = null, settingsPath = null;
        bool hardware = false;
        foreach (string line in File.ReadAllLines(args[0]))
        {
            int at = line.IndexOf('=');
            if (at <= 0) continue;
            string what = line.Substring(0, at), value = line.Substring(at + 1);
            if (what == "plugin") pluginPath = value;
            else if (what == "gameBin") _bin = value;
            else if (what == "work") _work = value;
            else if (what == "settings") settingsPath = value;
            else if (what == "hardware") hardware = value == "1";
        }

        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Exception died = null;
        var thread = new Thread(delegate ()
        {
            try { Check(Assembly.Load(File.ReadAllBytes(pluginPath)), settingsPath, hardware); }
            catch (Exception ex) { died = ex; }
        }, 256 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (died != null)
        {
            Exception inner = died;
            while (inner is TargetInvocationException && inner.InnerException != null) inner = inner.InnerException;
            Say("  FAULT  the check stopped: " + inner);
            _faults++;
        }
        Say(_faults == 0 ? "FAULT CHECK PASSED" : "FAULT CHECK FAILED (" + _faults + " faults)");
        // (Ended at once: the model's stepping thread and whatever the drawing left behind are not waited for.)
        Console.Out.Flush();
        Environment.Exit(_faults == 0 ? 0 : 1);
        return 0;
    }

    static void Check(Assembly plugin, string settingsPath, bool hardware)
    {
        _sky = plugin.GetType("WeatherSurfaces.Sky", true);
        _state = plugin.GetType("WeatherSurfaces.WeatherState", true);
        _faultsType = plugin.GetType("WeatherSurfaces.Faults", true);
        _settings = plugin.GetType("WeatherSurfaces.Settings", true);
        _map = plugin.GetType("WeatherSurfaces.WeatherMap", true);

        // The owner's settings, read a line at a time as tools\storm-check.ps1 -Live reads them (the plugin finds the file
        // through the game, which is not running). Nothing is written anywhere.
        MethodInfo apply = Need(_settings.GetMethod("Apply", All), "Settings.Apply");
        foreach (string line in File.ReadAllLines(settingsPath))
        {
            int at = line.IndexOf('=');
            if (at > 0) apply.Invoke(null, new object[] { line.Substring(0, at).Trim(), line.Substring(at + 1).Trim() });
        }

        // The three settings the old error handlers used to switch off are switched on here if the file has them off,
        // so that there is something to be kept. (The owner's file has all three on.)
        foreach (string name in new[] { "SkyModel", "LightVolume", "AirGrid" })
        {
            if (!Setting(name)) Say("note: " + name + " is off in the settings file; switched on for the check");
            _state.GetField(name, All).SetValue(null, true);
        }
        string written = Written();
        Say("settings: " + written.Split('\n').Length + " lines as they would be written; skyModel, lightVolume and airGrid are on");
        Wait(0f);

        // The model on its made-up planet: its fields are what the stepping thread steps, further down.
        object[] modelArgs = { 3, "" };
        byte[] cells = (byte[])Need(_map.GetMethod("SelfCheck", All), "WeatherMap.SelfCheck").Invoke(null, modelArgs);

        // ---- the weather model's update (game thread) ----------------------------------------------------------------
        Say("the weather model's update:");
        MethodInfo update = Need(_map.GetMethod("Update", All), "WeatherMap.Update");
        object model = Part("Model");
        Ladder("Weather model", model, 5, "SkyModel", written, delegate { update.Invoke(null, null); });
        // (Its real work needs the game. That it runs again after the retry is seen by its meeting a fresh fault.)
        Fault(5, 1);
        update.Invoke(null, null);
        Must(Stopped(model) && Times(model) == 1 && GetSky("TestFaultTimes") == 0f, "after Retry its work is entered again (a fresh fault is met, and counts as a first stop)");
        Fault(0, 0);
        RetryAll();
        Must(Setting("SkyModel") && Written() == written, "skyModel is still on, and the settings file would be written the same");
        string status;

        // ---- the survey of the ground ----------------------------------------------------------------------------------
        Say("the survey of the ground:");
        MethodInfo ground = Need(plugin.GetType("WeatherSurfaces.GroundSurvey", true).GetMethod("Update", All), "GroundSurvey.Update");
        Ladder("Ground survey", Part("Ground"), 11, "SkyModel", written, delegate { ground.Invoke(null, new object[] { null, false }); });
        Must(!Stopped(model), "and the weather model goes on without it");
        RetryAll();

        // ---- the record of what lies on the ground -----------------------------------------------------------------------
        Say("the record of what lies on the ground:");
        Type recordType = plugin.GetType("WeatherSurfaces.GroundRecord", true);
        MethodInfo pass = Need(recordType.GetMethod("TestPass", All), "GroundRecord.TestPass"), lies = Need(recordType.GetMethod("TestTaken", All), "GroundRecord.TestTaken");
        // (Two passes: the first only puts the planet's ground there, with no time gone yet.)
        pass.Invoke(null, null);
        pass.Invoke(null, null);
        string lay = (string)lies.Invoke(null, null);
        Ladder("Ground record", Part("GroundRecord"), 14, "SkyModel", written, delegate { pass.Invoke(null, null); });
        Must(!Stopped(model) && lay != "nothing" && (string)lies.Invoke(null, null) == lay, "the weather model goes on without it, and what lies on the ground is as it was when it stopped (" + lay + ")");
        pass.Invoke(null, null);
        Must(!Stopped(Part("GroundRecord")) && (string)lies.Invoke(null, null) != lay, "after Retry it runs again, and the ground is moved on");
        RetryAll();

        // ---- the cloud drawing ---------------------------------------------------------------------------------------
        Say("the cloud drawing:");
        MethodInfo draw = Need(_sky.GetMethod("DrawHeld", All), "Sky.DrawHeld");
        object[] drawArgs = Blank(draw);
        object clouds = Part("Clouds");
        Ladder("Cloud drawing", clouds, 3, "SkyModel", written, delegate { draw.Invoke(null, drawArgs); });
        draw.Invoke(null, drawArgs);
        status = (string)_sky.GetField("Status", All).GetValue(null);
        Must(!Stopped(clouds) && status != null && status.IndexOf("waiting for the weather model", StringComparison.Ordinal) >= 0,
            "after Retry it runs again, as far as it can without the game (it says: " + status + ")");

        // ---- cloud shadow in the game's sunlight -----------------------------------------------------------------------
        Say("cloud shadow in the game's sunlight:");
        MethodInfo shadow = Need(_sky.GetMethod("Shadow", All), "Sky.Shadow");
        object[] shadowArgs = Blank(shadow);
        object sunShadow = Part("SunShadow");
        // (It runs only with these three as they are set here. They are put back afterwards.)
        FieldInfo sunField = _state.GetField("CloudSunShadow", All), darkField = _state.GetField("CloudGroundShadow", All), showField = _state.GetField("SkyShow", All);
        object sunWas = sunField.GetValue(null), darkWas = darkField.GetValue(null), showWas = showField.GetValue(null);
        if (!(bool)sunWas || (float)darkWas <= 0f || (int)showWas != 0)
            Say("  note: the settings file has it off (or a view of the model's workings on); switched on for the check and put back");
        sunField.SetValue(null, true);
        if ((float)darkWas <= 0f) darkField.SetValue(null, 0.6f);
        showField.SetValue(null, 0);
        string writtenShadow = Written();
        Ladder("Cloud shadow", sunShadow, 4, "CloudSunShadow", writtenShadow, delegate { shadow.Invoke(null, shadowArgs); });
        shadow.Invoke(null, shadowArgs);
        Must(!Stopped(sunShadow), "after Retry it runs again, as far as it can without the game");
        sunField.SetValue(null, sunWas); darkField.SetValue(null, darkWas); showField.SetValue(null, showWas);
        Must(Written() == written, "with those put back, the settings file would be written exactly as at the start");

        // ---- the light volume and the air grid, drawn ------------------------------------------------------------------
        if (hardware) SetSky("TestHardware", 1f);
        MethodInfo picture = Need(_sky.GetMethod("Picture", All), "Sky.Picture");
        Func<string, string> take = delegate (string name)
        {
            string path = Path.Combine(_work, name + ".png");
            string said = (string)picture.Invoke(null, new object[] { cells, path, 5 });
            if (said == null || !said.StartsWith("ok", StringComparison.Ordinal) || !File.Exists(path)) throw new Exception("the picture " + name + " was not drawn: " + said);
            return path;
        };
        Say("drawing the ordinary picture" + (hardware ? " (on the graphics card)" : " (in software: some minutes a picture)") + "...");
        string plain = take("plain");
        Must(Differing(plain, take("plain-again")) == 0, "the ordinary picture comes out the same twice (so a difference below means something)");

        Drawn("the light volume", Part("LightVolume"), 1, "LightVolume", "TestNoVolume", written, plain, take);
        Drawn("the air grid", Part("AirGrid"), 2, "AirGrid", "TestNoAirGrid", written, plain, take);

        // (The rain seen falling close by, drawn over the same picture. Its setting is a number, so what is looked at is that the settings file would be the same.)
        SetSky("TestRain", 4f);
        SetSky("TestDropsTrue", 1f);
        Drawn("the falling drops", Part("Drops"), 18, "SkyModel", "TestNoDrops", written, take("drops"), take);
        SetSky("TestDropsTrue", 0f);
        SetSky("TestRain", 0f);

        // What keeps the drops off is given to the card as the sky is drawn. With no card to give it to, each of the two stops by itself, and the sky goes on.
        Say("what keeps the drops off, given to the card:");
        RetryAll();
        object stops = Part("RainStops"), tops = Part("RainTops");
        Type stopsType = plugin.GetType("WeatherSurfaces.RainStops", true);
        FieldInfo many = Need(stopsType.GetField("_out", All), "RainStops._out"), held = Need(stopsType.GetField("_packed", All), "RainStops._packed");
        object packed = Activator.CreateInstance(Need(stopsType.GetNestedType("Packed", All), "RainStops.Packed"), true);
        foreach (string side in new[] { "X", "Y", "Z" }) Need(packed.GetType().GetField(side, All), "Packed." + side).SetValue(packed, 1);
        Need(packed.GetType().GetField("Cells", All), "Packed.Cells").SetValue(packed, new ulong[1]);
        object hadMany = many.GetValue(null), hadPacked = held.GetValue(null);
        many.SetValue(null, 1);
        held.SetValue(null, packed);
        MethodInfo blocksOver = Need(_sky.GetMethod("BlocksOver", All), "Sky.BlocksOver"), groundOver = Need(_sky.GetMethod("GroundOver", All), "Sky.GroundOver");
        blocksOver.Invoke(null, new object[] { null, null });
        Must(Stopped(stops) && Times(stops) == 1, "an error in the map of the blocks stops that part (" + Message(stops) + ")");
        blocksOver.Invoke(null, new object[] { null, null });
        Must(Stopped(stops) && Times(stops) == 1 && (int)Need(stopsType.GetField("Count", All), "RainStops.Count").GetValue(null) == 0, "while it is stopped it is not entered again, and no blocks are counted");
        ParameterInfo[] takes = groundOver.GetParameters();
        groundOver.Invoke(null, new object[] { null, null, Activator.CreateInstance(takes[2].ParameterType), Activator.CreateInstance(takes[3].ParameterType.GetElementType()) });
        Must(Stopped(tops) && Times(tops) == 1, "an error in the map of the ground stops that part (" + Message(tops) + ")");
        Must(!Stopped(Part("Clouds")) && !Stopped(Part("NewClouds")) && !Stopped(Part("Drops")), "the clouds and the drops are not stopped by either");
        Must(Written() == written, "the settings file would be written the same");
        many.SetValue(null, hadMany);
        held.SetValue(null, hadPacked);
        RetryAll();

        // ---- the new weather system's cloud, drawn -----------------------------------------------------------------------
        // (Thrown from its maps. The picture in which it is thrown has a sky with no cloud; from the next on the old weather is drawn, until it is tried again.)
        Say("the new weather system's cloud:");
        object newClouds = Part("NewClouds");
        SetSky("TestScene", 10f);
        SetSky("TestNew", -1f);
        string today = take("new-off");
        SetSky("TestNew", 1f);
        string other = take("new-on");
        int differs = Differing(today, other);
        Must(differs > 0, "the picture is another with it switched on (" + differs + " pixels differ)");
        Must(Differing(other, take("new-again")) == 0, "and it comes out the same twice");
        Fault(12, 1);
        take("new-thrown");
        Must(Stopped(newClouds) && Times(newClouds) == 1 && GetSky("TestFaultTimes") == 0f && (Message(newClouds) ?? "").IndexOf("made for the test", StringComparison.Ordinal) >= 0,
            "the fault stops it, with the message (" + Message(newClouds) + ")");
        Must(Written() == written, "the settings file would be written the same");
        Must(Differing(take("new-stopped"), today) == 0, "while it is stopped the picture is today's, pixel for pixel");
        Wait(4f);
        Must(Differing(take("new-still"), today) == 0 && Stopped(newClouds), "4 s on it is still stopped");
        Wait(2f);
        Must(Differing(take("new-back"), other) == 0 && !Stopped(newClouds) && Times(newClouds) == 1, "6 s on it is tried again and runs, and the picture is the new one, pixel for pixel");
        Wait(200f);
        Ladder("New weather system", newClouds, 12, "SkyModel", written, delegate { take("new-ladder"); });
        Must(Differing(take("new-retried"), other) == 0, "after Retry the picture is the new one again, pixel for pixel");
        SetSky("TestNew", 0f);
        SetSky("TestScene", 0f);
        Must(Differing(take("plain-after"), plain) == 0, "and with it put back as it was, the ordinary picture is the one it was at the start");

        // ---- the weather model's stepping thread -----------------------------------------------------------------------
        Say("the weather model's stepping thread:");
        object steps = Part("ModelSteps");
        FieldInfo generationField = Need(_map.GetField("_generation", All), "WeatherMap._generation");
        FieldInfo clockField = Need(_map.GetField("_clock", All), "WeatherMap._clock");
        FieldInfo owedField = Need(_map.GetField("_owed", All), "WeatherMap._owed");
        FieldInfo diedField = Need(_map.GetField("_died", All), "WeatherMap._died");
        object timeLock = Need(_map.GetField("Time", All), "WeatherMap.Time").GetValue(null);
        MethodInfo run = Need(_map.GetMethod("Run", All), "WeatherMap.Run");
        MethodInfo watch = Need(_map.GetMethod("Watch", All), "WeatherMap.Watch");
        // (The clock, the time owed and the stepping belong to one planet's weather, which is an object: the one in hand,
        // the made-up planet's from the start of this check.)
        object weather = Need(Need(_map.GetField("_now", All), "WeatherMap._now").GetValue(null), "the weather in hand");
        int generation = (int)generationField.GetValue(null);
        double planetTime = (double)clockField.GetValue(weather);

        Fault(6, 1);
        var first = new Thread(delegate () { run.Invoke(weather, new object[] { generation, (ulong)12345, false }); }, 64 * 1024 * 1024);
        first.IsBackground = true;
        first.Start();
        Must(first.Join(20000), "the stepping thread ends when its work throws (it does not take the game down)");
        Must(Stopped(steps) && Times(steps) == 1 && (Message(steps) ?? "").IndexOf("made for the test", StringComparison.Ordinal) >= 0 && (int)diedField.GetValue(null) == generation,
            "its death is marked: stopped, with the message (" + Message(steps) + ")");
        Must(Setting("SkyModel") && Written() == written, "skyModel is still on, and the settings file would be written the same");
        status = (string)_map.GetField("Status", All).GetValue(null);
        Must(status != null && status.IndexOf("STOPPED", StringComparison.Ordinal) >= 0, "the model's line in the menu says so (" + status + ")");
        Wait(4f);
        watch.Invoke(null, null);
        Must(Stopped(steps) && (int)diedField.GetValue(null) == generation, "4 s on, the game thread's watch leaves it stopped");
        Wait(2f);
        lock (timeLock) owedField.SetValue(weather, 120.0 * 3 + 1);       // three steps of the planet's time are owed
        watch.Invoke(null, null);
        Must(!Stopped(steps) && (int)diedField.GetValue(null) == -1, "6 s on, the watch starts another thread");
        bool stepped = false;
        for (int n = 0; n < 600 && !stepped; n++)
        {
            Thread.Sleep(100);
            stepped = (double)clockField.GetValue(weather) >= planetTime + 359.0;
        }
        Must(stepped, "the new thread steps the weather (planet time went from " + planetTime.ToString("0") + " s to " + ((double)clockField.GetValue(weather)).ToString("0") + " s)");
        Must(!Stopped(steps) && Times(steps) == 1, "and it is running, not stopped");
        // (The model is let go, which ends the thread: the generation it belongs to is over.)
        generationField.SetValue(null, generation + 1);
        Must(Written() == written, "at the end the settings file would still be written exactly as at the start");
    }

    // Arguments for a call that has to get past a test for nothing being there: objects never set up for the graphics
    // classes (the part throws, or finds it has nothing to draw with, before it touches one), and zeros for the rest.
    static object[] Blank(MethodInfo method)
    {
        ParameterInfo[] wanted = method.GetParameters();
        var args = new object[wanted.Length];
        for (int i = 0; i < wanted.Length; i++)
        {
            Type type = wanted[i].ParameterType;
            if (type.IsValueType) { args[i] = Activator.CreateInstance(type); continue; }
            args[i] = FormatterServices.GetUninitializedObject(type);
            GC.SuppressFinalize(args[i]);
        }
        return args;
    }

    // A part that fails every time it is tried: stopped at once, tried at 5 s and at 30 s more, then left until told.
    // Ends with the part told to try again and the fault taken away.
    static void Ladder(string name, object part, int number, string setting, string written, Action call)
    {
        Fault(number, 99);
        call();
        Must(Stopped(part) && Times(part) == 1 && (Message(part) ?? "").IndexOf("made for the test", StringComparison.Ordinal) >= 0, "the fault stops it, with the message (" + Message(part) + ")");
        Must(Setting(setting) && Written() == written, "its setting is still on, and the settings file would be written the same");
        float left = GetSky("TestFaultTimes");
        Wait(4f);
        call();
        Must(Stopped(part) && Times(part) == 1 && GetSky("TestFaultTimes") == left, "4 s on it is still stopped, and its work has not been entered");
        Wait(2f);
        call();
        Must(Stopped(part) && Times(part) == 2 && GetSky("TestFaultTimes") == left - 1f, "6 s on it is tried again (and fails again: stopped a second time)");
        Wait(29f);
        call();
        Must(Stopped(part) && Times(part) == 2 && GetSky("TestFaultTimes") == left - 1f, "29 s after that it is still stopped");
        Wait(2f);
        call();
        Must(Stopped(part) && Times(part) == 3 && GetSky("TestFaultTimes") == left - 2f, "31 s after it is tried a second time (and fails again: stopped a third time)");
        Wait(100000f);
        call();
        Must(Stopped(part) && Times(part) == 3 && GetSky("TestFaultTimes") == left - 2f, "a day later it is still stopped: no third try by itself");
        Must(Setting(setting) && Written() == written, "its setting is still on, and the settings file would be written the same");
        Fault(0, 0);
        string said = RetryAll();
        Must(!Stopped(part) && Times(part) == 0, "Retry starts it again (" + said + ")");
    }

    // The same for a part that is really drawn, with the pictures to show for it.
    static void Drawn(string name, object part, int number, string setting, string offSwitch, string written, string plain, Func<string, string> take)
    {
        Say(name + ":");
        SetSky(offSwitch, 1f);
        string off = take(setting + "-off");
        SetSky(offSwitch, 0f);
        int apart = Differing(plain, off);
        Must(apart > 0, "the picture uses it (" + apart + " pixels differ with it switched off)");

        // (The falling drops are made by the card all at once, in whatever order it comes to them, and where two overlap the later one lies over the other: so no two pictures
        // of the same drops are quite alike. How much that is shows from the ordinary picture taken twice, and the ones after a retry may differ by that much and no more.)
        int loose = 0;
        if (setting == "SkyModel" && offSwitch == "TestNoDrops")
        {
            loose = Differing(plain, take(setting + "-again"));
            Must(loose < apart / 10, "the same drops twice differ only in which of two that overlap lies over the other (" + loose + " pixels)");
            loose += loose / 2 + 200;
        }

        // One fault, on the first go at it.
        Fault(number, 1);
        string stopped = take(setting + "-stopped");
        Must(Stopped(part) && Times(part) == 1 && GetSky("TestFaultTimes") == 0f && (Message(part) ?? "").IndexOf("made for the test", StringComparison.Ordinal) >= 0,
            "the fault stops it, with the message (" + Message(part) + ")");
        Must(Setting(setting) && Written() == written, "its setting is still on, and the settings file would be written the same");
        Must(Differing(stopped, off) == 0, "while it is stopped the picture is the one with it switched off, pixel for pixel");
        Wait(4f);
        string still = take(setting + "-still");
        Must(Stopped(part) && Differing(still, off) == 0, "4 s on it is still stopped");
        Wait(2f);
        string back = take(setting + "-back");
        Must(!Stopped(part) && Times(part) == 1, "6 s on it is tried again, and runs");
        Must(Differing(back, plain) <= loose, loose == 0 ? "and the picture is the ordinary one again, pixel for pixel" : "and the picture is the ordinary one again, but for that");
        Must(Setting(setting) && Written() == written, "its setting is still on, and the settings file would be written the same");

        // And a part that fails every time. (Three minutes on first: a part that has run that long since it was started
        // again is taken to have been running well, and its next stop counts as a first one.)
        Wait(200f);
        Ladder(name, part, number, setting, written, delegate { take(setting + "-ladder"); });
        Must(Differing(take(setting + "-retried"), plain) <= loose, loose == 0 ? "after Retry the picture is the ordinary one again, pixel for pixel" : "after Retry the picture is the ordinary one again, but for that");
    }

    // How many pixels differ between two pictures; -1 if they are not the same size.
    static int Differing(string first, string second)
    {
        using (var a = new Bitmap(first))
        using (var b = new Bitmap(second))
        {
            if (a.Width != b.Width || a.Height != b.Height) return -1;
            var area = new Rectangle(0, 0, a.Width, a.Height);
            BitmapData x = a.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData y = b.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var p = new byte[x.Stride * a.Height];
                var q = new byte[y.Stride * b.Height];
                System.Runtime.InteropServices.Marshal.Copy(x.Scan0, p, 0, p.Length);
                System.Runtime.InteropServices.Marshal.Copy(y.Scan0, q, 0, q.Length);
                int differ = 0, most = 0, left = a.Width, top = a.Height, right = 0, bottom = 0;
                for (int n = 0; n < p.Length; n += 4)
                {
                    int by = 0;
                    for (int c = 0; c < 4; c++) by = Math.Max(by, Math.Abs(p[n + c] - q[n + c]));
                    if (by == 0) continue;
                    int column = n % x.Stride / 4, row = n / x.Stride;
                    differ++;
                    most = Math.Max(most, by);
                    left = Math.Min(left, column); right = Math.Max(right, column);
                    top = Math.Min(top, row); bottom = Math.Max(bottom, row);
                }

                if (differ > 0) _apart = " (" + differ + " of " + p.Length / 4 + " pixels differ, by " + most + " of 255 at most, between " + left + ", " + top + " and " + right + ", " + bottom + ")";
                return differ;
            }
            finally { a.UnlockBits(x); b.UnlockBits(y); }
        }
    }
}
'@

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$live = Join-Path $env:APPDATA "SpaceEngineers\WeatherSurfaces\settings.txt"
if (-not $SettingsFile) { $SettingsFile = $live }
if (-not (Test-Path $SettingsFile)) { throw "no settings file at $SettingsFile" }
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-fault-check-" + [Guid]::NewGuid().ToString("N"))
if ($work.StartsWith($env:APPDATA, [StringComparison]::OrdinalIgnoreCase)) { throw "the scratch folder is inside the game's data: $work" }
New-Item -ItemType Directory -Force $work | Out-Null

# (The settings are read from a copy: the check never opens the owner's file itself.)
$copy = Join-Path $work "settings-in.txt"
[IO.File]::WriteAllBytes($copy, [IO.File]::ReadAllBytes((Resolve-Path $SettingsFile).Path))
$list = @(
    "plugin=" + (Resolve-Path $PluginDll).Path
    "gameBin=$GameBin"
    "work=$work"
    "settings=$copy"
    "hardware=" + $(if ($Hardware) { "1" } else { "0" })
)
[IO.File]::WriteAllLines((Join-Path $work "list.txt"), [string[]]$list)

$stamp = { if (Test-Path $live) { (Get-FileHash $live).Hash + " " + (Get-Item $live).LastWriteTimeUtc.Ticks } else { "" } }
$liveBefore = & $stamp
$program = Join-Path $work "fault-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies System, System.Core, System.Drawing -TypeDefinition $driver
$said = @(& $program (Join-Path $work "list.txt"))
$passed = $LASTEXITCODE -eq 0 -and $said.Count -gt 0 -and $said[-1] -like "FAULT CHECK PASSED*"
$liveAfter = & $stamp

$said | Select-Object -First ([Math]::Max($said.Count - 1, 0)) | ForEach-Object { Write-Host $_ }
if ($Keep) { Write-Host "scratch folder kept: $work" } else { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
if ($liveBefore -ne $liveAfter) {
    Write-Host "  FAULT  the owner's settings file changed while the check ran (the game may be running; if not, this check wrote to it)"
    Write-Host "FAULT CHECK FAILED"
    exit 1
}
Write-Host "the owner's settings file: untouched (same contents and time as before the check)"
if ($passed) { Write-Host $said[-1] } elseif ($said.Count -gt 0 -and $said[-1] -like "FAULT CHECK FAILED*") { Write-Host $said[-1] } else { Write-Host "FAULT CHECK FAILED (the check did not finish)" }
if (-not $passed) { exit 1 }
