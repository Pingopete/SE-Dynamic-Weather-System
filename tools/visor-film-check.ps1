# The visor's film (VisorFilm.cs, Visor.GrowFilm: the mist and grain that rain leaves on the helmet visor), stepped through what
# happens to a player, without the game: it has to gather and go gradually, and never appear or vanish in a frame. In under a
# minute; the last part steps the visor's water too, on the processor.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\visor-film-check.ps1
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64'
)
$ErrorActionPreference = 'Stop'
foreach ($n in 'SharpDX', 'SharpDX.DXGI', 'SharpDX.Direct3D11', 'VRage.Math') { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$n.dll")) | Out-Null }
Add-Type -ReferencedAssemblies (Join-Path $GameBin 'VRage.Math.dll'), (Join-Path $GameBin 'SharpDX.dll'), (Join-Path $GameBin 'SharpDX.Direct3D11.dll'), 'netstandard', 'System.Runtime', 'System.Core' -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using VRageMath;
public static class FilmCheck
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static Type _visor, _film, _state, _map;
    static Action<float, float> _grow;
    static Func<float> _mist, _frost, _mistThere, _frostThere;
    static int _bad;

    static Func<float> Reads(string name)
    {
        return System.Linq.Expressions.Expression.Lambda<Func<float>>(System.Linq.Expressions.Expression.Field(null, _visor.GetField(name, All))).Compile();
    }
    static void Set(Type t, string name, object value)
    {
        FieldInfo f = t.GetField(name, All);
        if (f != null) f.SetValue(null, value); else t.GetProperty(name, All).SetValue(null, value, null);
    }
    static void Check(bool ok, string what) { if (!ok) _bad++; Console.WriteLine((ok ? "  ok      " : "  FAILED  ") + what); }

    // The scene: what the player is doing, from which each frame's film is worked out.
    static float _level, _rain, _time, _worst, _worstAt, _worstGrain;
    static bool _begun;
    static readonly float[] Takes = { 0.3f, 1f, 2.1f };      // the thinnest place on the visor, a usual one and the soonest
    static readonly float[] Was = new float[6];

    static void Bare()
    {
        Set(_film, "Now", _film.GetProperty("Bare", All).GetValue(null, null));
        _level = _time = _worst = _worstAt = _worstGrain = 0f; _begun = false;
        Air(true, false, 1f, 10f, 0.6f); Out(true, true); Set(_visor, "_easedAir", Vector3.Zero); Set(_visor, "_exertion", 0f); Set(_visor, "_struckFrom", Vector3.Zero);
        Sliders(1f, 1f, 45f, 40f);
        Array.Clear(Was, 0, Was.Length);
    }
    static void Sliders(float strength, float grain, float build, float fade) { Set(_state, "VisorFrost", strength); Set(_state, "VisorFrostGrain", grain); Set(_state, "VisorFrostBuild", build); Set(_state, "VisorFrostFade", fade); }
    static void Air(bool there, bool indoors, float pressure, float warmth, float damp) { Set(_state, "AirPressure", there ? pressure : 0f); Set(_state, "IndoorsHere", indoors); Set(_map, "HereWarmth", warmth); Set(_map, "HereDamp", damp); }
    static void Out(bool open, bool down) { Set(_visor, "_wanted", true); Set(_visor, "_open", open ? 1f : 0f); Set(_visor, "_down", down); }

    static float Shown(float all, float there, float takes) { return all <= 0f ? 0f : Math.Min(1f, all * (float)((1.0 - Math.Pow(1.0 - Math.Min(there, 1f), takes)) / Math.Max(there, 1e-3f))); }

    static void Frame(float dt)
    {
        _level += Math.Max(-dt / 3f, Math.Min(dt / 3f, _rain - _level));
        _grow(Math.Min(dt, 0.1f), _level);
        _time += dt;
        Look();
    }
    static void Look()
    {
        for (int k = 0; k < 3; k++)
        {
            float mist = Shown(_mist(), _mistThere(), Takes[k]), grain = Shown(_frost(), _frostThere(), Takes[k]);
            if (_begun)
            {
                if (Math.Abs(mist - Was[k]) > _worst) { _worst = Math.Abs(mist - Was[k]); _worstAt = _time; }
                _worstGrain = Math.Max(_worstGrain, Math.Abs(grain - Was[k + 3]));
            }
            Was[k] = mist; Was[k + 3] = grain;
        }
        _begun = true;
    }
    static void For(float seconds, float dt) { for (float t = 0f; t < seconds - dt * 0.5f; t += dt) Frame(dt); }
    static string Now { get { return "mist " + (_mistThere() * 100f).ToString("0") + "%, grain " + (_frostThere() * 100f).ToString("0") + "%"; } }
    static void Worst(float atMost, string what) { Check(_worst <= atMost && _worstGrain <= atMost, what + ": the greatest change in one frame is " + _worst.ToString("0.0000") + " of the mist (at " + _worstAt.ToString("0.0") + " s), " + _worstGrain.ToString("0.0000") + " of the grain, at most " + atMost + " allowed"); }

    public static int Run(string bin, string path, SharpDX.Direct3D11.Device device)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => { string f = Path.Combine(bin, new AssemblyName(e.Name).Name + ".dll"); return File.Exists(f) ? Assembly.LoadFrom(f) : null; };
        Go(path, device);
        return _bad;
    }

    static void Go(string path, SharpDX.Direct3D11.Device device)
    {
        Assembly a = Assembly.Load(File.ReadAllBytes(path));
        _visor = a.GetType("WeatherSurfaces.Visor", true); _film = a.GetType("WeatherSurfaces.VisorFilm", true); _state = a.GetType("WeatherSurfaces.WeatherState", true); _map = a.GetType("WeatherSurfaces.WeatherMap", true);
        _grow = (Action<float, float>)Delegate.CreateDelegate(typeof(Action<float, float>), _visor.GetMethod("GrowFilm", All));
        _mist = Reads("_mist"); _frost = Reads("_frost"); _mistThere = Reads("_mistThere"); _frostThere = Reads("_frostThere");
        Set(_map, "HereValid", true);
        Set(_visor, "_easedFall", new Vector3(0.2f, -1f, 0.1f));
        const float F = 1f / 60f, Usual = 0.004f;

        Console.WriteLine("1. Indoors for ten minutes of the hardest rain, then out, then back under a roof (build 45 s, fade 40 s)");
        Bare(); _rain = 1f; Out(false, true); Air(true, true, 1f, 20f, 0.6f);
        For(600f, F);
        Check(_mistThere() < 0.001f, "still bare after ten minutes: " + Now);
        Out(true, true); Air(true, false, 1f, 10f, 0.6f); float t0 = 0f, last = 0f; bool rises = true;
        foreach (float at in new[] { 1f, 5f, 15f, 30f, 45f, 60f, 120f })
        {
            For(at - t0, F); t0 = at; rises &= _mistThere() > last || at == 1f; last = _mistThere();
            Console.WriteLine("          " + at.ToString("0") + " s out: " + Now);
            if (at == 1f) Check(_mistThere() < 0.01f, "nothing to be seen after a second");
            if (at == 15f) Check(_frostThere() < 0.4f * _mistThere(), "the mist comes before the grain");
            if (at == 45f) Check(_mistThere() > 0.88f && _mistThere() < 0.98f, "nearly full in the time set");
        }
        Check(rises && _mistThere() > 0.99f && Math.Abs(_mist() - 0.8596f) < 0.01f && Math.Abs(_frost() - 0.2387f) < 0.005f, "full is what the windows' mist 0.86 and grain 0.24 gave: " + _mist().ToString("0.000") + " and " + _frost().ToString("0.000"));
        Out(false, true); t0 = 0f;
        foreach (float at in new[] { 5f, 10f, 20f, 30f, 40f, 42f }) { For(at - t0, F); t0 = at; Console.WriteLine("          " + at.ToString("0") + " s back in: " + Now); }
        Check(_mistThere() < 0.005f, "gone in the time set");
        Worst(Usual, "all of it");

        Console.WriteLine("2. A doorway: in and out every five seconds");
        Bare(); _rain = 1f; Set(_visor, "_open", 0f);
        for (int n = 0; n < 40; n++) { Out(n % 2 == 0, true); For(5f, F); }
        float low = 1f, high = 0f;
        for (int n = 0; n < 8; n++) { Out(n % 2 == 0, true); for (int k = 0; k < 300; k++) { Frame(F); low = Math.Min(low, _mistThere()); high = Math.Max(high, _mistThere()); } }
        Check(low > 0.1f && high < 0.6f && high - low < 0.12f, "a level between: from " + (low * 100f).ToString("0") + "% to " + (high * 100f).ToString("0") + "%");
        Worst(Usual, "all of it");
        Bare(); for (int n = 0; n < 600; n++) { Out(n % 2 == 0, true); For(0.2f, F); }
        Worst(Usual, "to and fro five times a second");

        Console.WriteLine("3. Light and heavy rain, and rain that stops (out in it all the time)");
        float before = -1f; bool more = true;
        foreach (float rain in new[] { 0.05f, 0.1f, 0.2f, 0.3f, 0.4f, 1f })
        {
            Bare(); _rain = rain; For(300f, F); more &= _mistThere() >= before; before = _mistThere();
            Console.WriteLine("          rain " + rain.ToString("0.00") + ", five minutes: " + Now + ", drawn at " + _mist().ToString("0.00") + " and " + _frost().ToString("0.00"));
        }
        Check(more, "more rain, more film");
        _rain = 0.1f; For(60f, F); Console.WriteLine("          eased to 0.10 for a minute: " + Now);
        _rain = 1f; For(60f, F); _rain = 0f; For(20f, F); Console.WriteLine("          stopped, 20 s: " + Now); For(25f, F);
        Check(_mistThere() < 0.005f, "gone 45 s after the rain began to stop");
        Worst(Usual, "all of it");

        Console.WriteLine("4. Damp air without rain, breath, frost");
        Bare(); _rain = 0f; Air(true, false, 1f, 2f, 0.99f); For(30f, F); Console.WriteLine("          2 degrees, damp 0.99, 30 s: " + Now); For(270f, F);
        Check(_mistThere() > 0.03f && _mistThere() < 0.2f, "a small part of the film after five minutes: " + Now);
        Set(_visor, "_exertion", 1f); Set(_state, "VisorBreathNow", 3f); For(120f, F); Check(_mistThere() < 0.25f, "and running hard: " + Now);
        Set(_visor, "_exertion", 0f); Air(true, false, 1f, 20f, 0.3f); For(60f, F); Check(_mistThere() < 0.005f, "gone in dry air: " + Now);
        Air(true, false, 1f, -8f, 0.99f); For(120f, F); Check(_mistThere() < 0.005f, "none in hard frost (it goes to ice there): " + Now);
        Worst(Usual, "all of it");

        Console.WriteLine("5. Helmet open and shut; the head turning; fast air; no air");
        Bare(); _rain = 1f; For(90f, F); Out(true, false); For(5f, F); Console.WriteLine("          open for 5 s: " + Now); Out(true, true); For(5f, F); Out(true, false); For(45f, F);
        Check(_mistThere() < 0.005f, "open for 45 s: " + Now); Worst(Usual, "opened and shut");
        Bare(); _rain = 1f; For(20f, F); float turned = 0f;
        for (int n = 0; n < 40; n++)
        {
            Set(_visor, "_easedFall", n % 2 == 0 ? new Vector3(0f, -0.1f, 1f) : new Vector3(0f, -0.1f, -1f));
            for (int k = 0; k < 15; k++) { Vector3 s0 = (Vector3)_visor.GetField("_struckFrom", All).GetValue(null); Frame(F); turned = Math.Max(turned, ((Vector3)_visor.GetField("_struckFrom", All).GetValue(null) - s0).Length()); }
        }
        Set(_visor, "_easedFall", new Vector3(0.2f, -1f, 0.1f));
        Check(turned < 0.01f, "looking to and fro does not move the film about: its side turns by " + turned.ToString("0.0000") + " a frame at the most");
        Bare(); _rain = 1f; For(90f, F); Set(_visor, "_easedAir", new Vector3(0f, 0f, 40f)); For(10f, F);     // (80 m/s: the drops are given half of it)
        Check(_frost() < 0.08f && _mistThere() > 0.95f, "80 m/s in the rain takes grain (" + _frost().ToString("0.00") + " left of 0.24), not mist"); For(20f, F);
        Set(_visor, "_easedAir", Vector3.Zero); Air(true, false, 0f, 10f, 0.6f); For(4f, F); Check(_mist() < 0.01f, "no air: nothing drawn after four seconds"); For(30f, F); Check(_mistThere() < 0.005f, "and none left after half a minute: " + Now);
        Worst(0.01f, "fast air, and the air going in one frame");

        Console.WriteLine("6. Pause, and few frames a second");
        Bare(); _rain = 1f; For(20f, F); float held = _mistThere();
        // (The plugin is still called while the game is paused, and time still goes by: so it is the game's own word that has to hold the film.)
        FieldInfo paused = Assembly.Load("Sandbox.Game").GetType("Sandbox.MySandboxGame", true).GetField("m_isPaused", All);
        paused.SetValue(null, true); Out(false, true); For(10f, F); Out(true, true); paused.SetValue(null, false);
        Check(held > 0.1f && held == _mistThere(), "ten seconds of the game's pause: as it was, " + Now); For(1f, F); Check(_mistThere() > held, "and goes on after it");
        foreach (float rate in new[] { 144f, 60f, 30f, 10f }) { Bare(); _rain = 1f; For(30f, 1f / rate); string there = Now; For(60f, 1f / rate); Out(false, true); For(20f, 1f / rate); Worst(Usual * Math.Max(1f, 60f / rate), rate.ToString("0") + " frames a second, 30 s out " + there + ", then 20 s in " + Now); }

        Console.WriteLine("7. The sliders, and the windows' own");
        foreach (float[] s in new[] { new[] { 5f, 5f }, new[] { 300f, 300f }, new[] { 300f, 5f }, new[] { 5f, 300f } })
        {
            Bare(); Sliders(1f, 1f, s[0], s[1]); _rain = 1f; _level = 1f; For(s[0], F); float full = _mistThere(); For(3f * s[0], F); Out(false, true); For(s[1], F);
            Check(full > 0.8f && _mistThere() < 0.03f, "build " + s[0] + " s, fade " + s[1] + " s: " + (full * 100f).ToString("0") + "% at the one, " + (_mistThere() * 100f).ToString("0") + "% at the other; most in a frame " + _worst.ToString("0.0000"));
        }
        Bare(); _rain = 1f; For(120f, F); float m1 = _mist(), g1 = _frost(); Sliders(2f, 1f, 45f, 40f); Frame(F); float m2 = _mist(), g2 = _frost(); Sliders(0f, 1f, 45f, 40f); Frame(F); float m0 = _mist() + _frost(); Sliders(1f, 0f, 45f, 40f); Frame(F);
        Check(Math.Abs(m2 / m1 - 2f) < 0.01f && Math.Abs(g2 / g1 - 2f) < 0.01f && m0 == 0f && _frost() == 0f && Math.Abs(_mist() - m1) < 0.01f, "strength 2 doubles both, 0 takes both away, grain 0 takes only the grain");
        float[] ends = new float[2];
        for (int k = 0; k < 2; k++) { Set(_state, "RainMist", k == 0 ? 0f : 1f); Set(_state, "RainFrost", k == 0 ? 0f : 1f); Set(_state, "RainFrostSeconds", k == 0 ? 1f : 15f); Set(_state, "RainFrostHold", k == 0 ? 0.25f : 6f); Bare(); _rain = 1f; For(25f, F); ends[k] = _mist() * 100f + _frost(); }
        Check(ends[0] == ends[1], "Glass mist, Glass grain, Mist & grain time and Grain wind hold do not reach the visor");

        Console.WriteLine("8. The visor itself (Visor.Step, with its water): third person, and going to rest");
        MethodInfo step = _visor.GetMethod("Step", All);
        Set(_visor, "_view", new Func<Matrix>(() => Matrix.Identity)); Set(_visor, "_wanted", true); Set(_visor, "_shown", true);
        Action<float, float> whole = (dt, level) => { _time += dt; step.Invoke(null, new object[] { device, dt, level }); Look(); };
        Bare(); for (int k = 0; k < 200; k++) whole(0.1f, 1f);
        Check((bool)_visor.GetField("_running", All).GetValue(null), "its water is worked in the rain; 20 s: " + Now);
        float third = _mistThere(); _worst = _worstGrain = 0f;
        Set(_visor, "_shown", false); for (int k = 0; k < 100; k++) whole(0.1f, 1f); Check(!(bool)_visor.GetField("_running", All).GetValue(null) && _mistThere() > third, "third person for 10 s: the water is let go of, the film goes on: " + Now);
        Set(_visor, "_shown", true); for (int k = 0; k < 20; k++) whole(0.1f, 1f);
        float restAt = -1f, left = 0f, since = _time;
        for (int k = 0; k < 1500 && restAt < 0f; k++) { whole(0.1f, 0f); if (!(bool)_visor.GetField("_running", All).GetValue(null)) { restAt = _time - since; left = _mist(); } }
        Check(restAt > 25f && left < 0.01f, "it rests " + restAt.ToString("0") + " s after the rain, with " + left.ToString("0.0000") + " of mist left");
        Worst(0.02f, "all of it, at ten frames a second");

        // Rain that turns to snow: the water has to dry off, not to stand still on the visor for as long as it snows.
        object water = a.GetType("WeatherSurfaces.DropSim").GetProperty("Visor", All).GetValue(null, null);
        const BindingFlags Its = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Func<int> drops = () => Convert.ToInt32(water.GetType().GetProperty("DropCount", Its) != null ? water.GetType().GetProperty("DropCount", Its).GetValue(water, null) : water.GetType().GetField("DropCount", Its).GetValue(water));
        Func<bool> works = () => (bool)_visor.GetField("_running", All).GetValue(null), stale = () => (bool)_visor.GetField("_waterStale", All).GetValue(null);
        Bare(); Set(_state, "RainDropAmountNow", 1f); for (int k = 0; k < 1200; k++) whole(1f / 60f, 1f);
        int wet = drops(); Set(_visor, "_wanted", false); _worst = 0f; whole(1f / 60f, 1f); bool still = works();
        float dried = -1f; for (int k = 0; k < 9000 && dried < 0f; k++) { whole(1f / 60f, 0f); if (!works()) dried = k / 60f; }
        Check(wet > 0 && still && dried > 0f && drops() == 0 && stale(), "rain turned to snow: " + wet + " drops dry off, the water rests after " + dried.ToString("0") + " s and its last picture is not shown");
        Worst(0.005f, "the film meanwhile");
        // And the paths wiped through the film close before the water rests, also with a long build-up and a short fade.
        Bare(); Sliders(1f, 1f, 300f, 5f); Air(true, false, 1f, 2f, 0.99f); for (int k = 0; k < 600; k++) whole(0.1f, 1f);
        float gone = -1f; for (int k = 0; k < 3000 && gone < 0f; k++) { whole(0.1f, 0f); if (!works()) gone = k * 0.1f; }
        Check(gone > 63f, "build-up 300 s, fade 5 s, damp air that keeps some film: the water rests after " + gone.ToString("0") + " s, wiped paths need 63");

        Console.WriteLine("8b. Anything at any moment: a million frames of door, helmet, rain, snow, warmth, damp, wind, air and time sliders thrown about");
        Bare(); var dice = new Random(5); float most = 0f; string by = ""; string last1 = "";
        var dirs = new[] { new Vector3(0f, 0f, -1f), Vector3.Normalize(new Vector3(0.7f, 0.4f, -1f)), Vector3.Normalize(new Vector3(-0.7f, -0.4f, -1f)) };
        var before1 = new float[12]; bool first = true;
        FieldInfo from = _visor.GetField("_struckFrom", All);
        for (int n = 0; n < 1000000; n++)
        {
            if (dice.Next(40) == 0)
                switch (dice.Next(9))
                {
                    case 0: Set(_visor, "_open", (float)dice.Next(2)); last1 = "door"; break;
                    case 1: Set(_visor, "_down", dice.Next(2) == 0); last1 = "helmet"; break;
                    case 2: _rain = (float)dice.NextDouble(); last1 = "rain"; break;
                    case 3: Set(_visor, "_wanted", dice.Next(3) > 0); last1 = "snow"; break;
                    case 4: Set(_map, "HereWarmth", (float)dice.NextDouble() * 60f - 25f); Set(_map, "HereDamp", (float)dice.NextDouble()); last1 = "warmth"; break;
                    case 5: Set(_visor, "_easedAir", new Vector3(0f, 0f, (float)dice.NextDouble() * 60f)); last1 = "wind"; break;
                    case 6: Set(_state, "IndoorsHere", dice.Next(2) == 0); last1 = "room"; break;
                    case 7: Set(_state, "VisorFrostBuild", 20f + 280f * (float)dice.NextDouble()); Set(_state, "VisorFrostFade", 20f + 280f * (float)dice.NextDouble()); last1 = "time sliders"; break;
                    case 8: Set(_visor, "_easedFall", new Vector3((float)dice.NextDouble() - 0.5f, (float)dice.NextDouble() - 0.7f, (float)dice.NextDouble() - 0.5f)); last1 = "head"; break;
                }
            _level += Math.Max(-F / 3f, Math.Min(F / 3f, _rain - _level));
            _grow(F, _level);
            Vector3 fall = (Vector3)from.GetValue(null); float jump = 0f;
            for (int d = 0; d < 3; d++) for (int k = 0; k < 2; k++)
            {
                float facing = -Vector3.Dot(dirs[d], fall), on = Math.Max(facing, 0f), share = Math.Max(Math.Min(on + 0.3f * (0.35f + 0.325f * (facing + 1f)) * (1f - on), 1f), 0.02f);
                float takes = (k == 0 ? 0.6f : 1.4f) * (0.67f + 0.67f * share);
                float mist = Shown(_mist(), _mistThere(), takes), grain = Shown(_frost(), _frostThere(), takes);
                if (!first) jump = Math.Max(jump, Math.Max(Math.Abs(mist - before1[d * 4 + k * 2]), Math.Abs(grain - before1[d * 4 + k * 2 + 1])));
                before1[d * 4 + k * 2] = mist; before1[d * 4 + k * 2 + 1] = grain;
            }
            first = false; if (jump > most) { most = jump; by = last1; }
        }
        Check(most < 0.006f, "the greatest change in one frame anywhere on the visor: " + most.ToString("0.0000") + " (after: " + by + ")");

        Console.WriteLine("9. Across a hot reload");
        // (Into a second copy of the plugin with every number of its own at nothing, as in the game: in the same copy what was forgotten would still be there.)
        Bare(); _rain = 1f; For(25f, F); float kept = _mist(), keptGrain = _frost(); Vector3 side = (Vector3)from.GetValue(null);
        _visor.GetMethod("Leave", All).Invoke(null, null); a.GetType("WeatherSurfaces.ReloadRecord", true).GetMethod("Send", All).Invoke(null, null);
        Assembly next = Assembly.Load(File.ReadAllBytes(path)); Type visor = next.GetType("WeatherSurfaces.Visor", true), state = next.GetType("WeatherSurfaces.WeatherState", true);
        Set(state, "AirPressure", 1f); Set(state, "VisorFrost", 1f); Set(state, "VisorFrostGrain", 1f); Set(state, "VisorFrostBuild", 45f); Set(state, "VisorFrostFade", 40f);
        next.GetType("WeatherSurfaces.ReloadRecord", true).GetMethod("Arrive", All).Invoke(null, null); visor.GetMethod("Arrive", All).Invoke(null, null);
        visor.GetMethod("GrowFilm", All).Invoke(null, new object[] { F, 0f });
        float mist2 = (float)visor.GetField("_mist", All).GetValue(null), grain2 = (float)visor.GetField("_frost", All).GetValue(null); Vector3 side2 = (Vector3)visor.GetField("_struckFrom", All).GetValue(null);
        Check(kept > 0.4f && Math.Abs(mist2 - kept) < 0.004f && Math.Abs(grain2 - keptGrain) < 0.004f && (side2 - side).Length() < 0.01f, "the next copy goes on with the same film in its first frame: mist " + kept.ToString("0.000") + " then " + mist2.ToString("0.000") + ", grain " + keptGrain.ToString("0.000") + " then " + grain2.ToString("0.000") + ", its side moved " + (side2 - side).Length().ToString("0.000"));
        Console.WriteLine(_bad == 0 ? "VISOR FILM CHECK PASSED" : "VISOR FILM CHECK FAILED: " + _bad);
    }
}
'@
$device = New-Object SharpDX.Direct3D11.Device ([SharpDX.Direct3D.DriverType]::Warp)
$watch = [Diagnostics.Stopwatch]::StartNew()
try { $bad = [FilmCheck]::Run($GameBin, (Resolve-Path $PluginDll).Path, $device.PSObject.BaseObject) }
finally { $device.Dispose() }
Write-Host ("({0:0} s)" -f $watch.Elapsed.TotalSeconds)
if ($bad) { exit 1 }
