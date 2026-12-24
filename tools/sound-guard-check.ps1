# Offline check of the sound guard (SoundGuard.cs): the low-pass that runs away, and how loud the rain voices are together.
#   1. The filter's arithmetic: where it runs away, and that what is written instead never raises the top by more than 6 dB
#      and is the very filter asked for wherever that was safe already.
#   2. The engine's own recurrence run over the game's two rain recordings and ours, as Realistic Sound Plus leaves the
#      filter (Frequency 1, OneOverQ 1.5) and as the guard writes it: the first grows without end, the second does not.
#   3. The gains of the four rain voices over every setting, rate and place: never over the ceiling together, no voice over
#      full scale by itself, and nothing changed at the owner's settings.
#   4. The loudness figures the guard goes by, measured again from the four recordings.
# Run in Windows PowerShell after building. Starts no audio, no game and no graphics device; the game's recordings are only read.
# The last line is SOUND GUARD CHECK PASSED, or the fault.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    [string]$Sounds = (Join-Path $PSScriptRoot '..\Sounds')
)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Globalization;
public static class TestSoundGuard {
    static float[] Read(string path, out int rate, out int ch) {
        byte[] b = File.ReadAllBytes(path); int p = 12; rate = 0; ch = 0; int bits = 16;
        while (p + 8 <= b.Length) {
            string id = System.Text.Encoding.ASCII.GetString(b, p, 4); int n = BitConverter.ToInt32(b, p + 4);
            if (id == "fmt ") { ch = BitConverter.ToInt16(b, p + 10); rate = BitConverter.ToInt32(b, p + 12); bits = BitConverter.ToInt16(b, p + 22); }
            if (id == "data") {
                if (bits != 16) throw new Exception(path + ": not 16 bit");
                n = Math.Min(n, b.Length - p - 8); var f = new float[n / 2];
                for (int i = 0; i < f.Length; i++) f[i] = BitConverter.ToInt16(b, p + 8 + i * 2) / 32768f;
                return f;
            }
            p += 8 + n + (n & 1);
        }
        throw new Exception(path + ": no samples");
    }

    // The sound engine's filter as it is run on a voice (the recurrence of XAudio2's state-variable filter, single precision
    // as there), over the recording played as a loop for so many seconds. Out: the loudness (RMS) of the last five seconds
    // and the loudest sample of all, both times the gain.
    static void Filter(float[] x, int ch, int rate, float F, float q, float gain, int seconds, out double rmsEnd, out double peak) {
        var low = new float[ch]; var band = new float[ch]; int frames = x.Length / ch; double sum = 0; long counted = 0; peak = 0;
        long total = (long)seconds * rate, from = total - 5L * rate;
        for (long i = 0; i < total; i++) {
            int at = (int)(i % frames);
            for (int c = 0; c < ch; c++) {
                low[c] = low[c] + F * band[c];
                float high = x[at * ch + c] - low[c] - q * band[c];
                band[c] = F * high + band[c];
                double o = Math.Abs(low[c] * gain); if (o > peak) peak = o;
                if (i >= from) { sum += (double)low[c] * low[c] * gain * gain; counted++; }
            }
        }
        rmsEnd = Math.Sqrt(sum / counted);
    }

    static double Rms(float[] x) { double s = 0; foreach (float v in x) s += (double)v * v; return Math.Sqrt(s / x.Length); }

    static void Levels(float[] x, out float level, out float peak) {
        var a = new float[x.Length]; for (int i = 0; i < x.Length; i++) a[i] = Math.Abs(x[i]);
        Array.Sort(a); level = a[(int)(a.Length * 0.9999) - 1]; peak = a[a.Length - 1];
    }

    public static void Run(string bin, string path, string sounds) {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            string file = Path.Combine(bin, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        var a = Assembly.Load(File.ReadAllBytes(path));
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var ci = CultureInfo.InvariantCulture;
        Action<bool, string> check = (yes, msg) => { if (!yes) throw new Exception(msg); Console.WriteLine("Passed " + msg); };
        var guard = a.GetType("WeatherSurfaces.SoundGuard", false);
        if (guard == null) throw new Exception("this build has no sound guard (SoundGuard): the faults it is for are all there");
        Func<string, MethodInfo> m = name => { var f = guard.GetMethod(name, flags); if (f == null) throw new Exception("no SoundGuard." + name); return f; };
        Func<string, float> k = name => (float)guard.GetField(name, flags).GetValue(null);
        Func<float, float, float> atTop = (f, q) => (float)m("AtTop").Invoke(null, new object[] { f, q });
        Func<float, float, float> safe = (f, q) => (float)m("SafeOneOverQ").Invoke(null, new object[] { f, q });
        Func<float, float, float> freq = (hz, per) => (float)m("Frequency").Invoke(null, new object[] { hz, per });
        float most = k("MostAtTop");

        // ---- 1. the filter's arithmetic ----
        check(float.IsPositiveInfinity(atTop(1f, 1.5f)), "Frequency 1 with OneOverQ 1.5, the two limits of the engine together, is where its low-pass runs away");
        check(freq(7350f, 44100f) == 1f && freq(8000f, 48000f) == 1f && freq(99999f, 48000f) == 1f,
              "a cutoff of a sixth of the sample rate (7350 Hz at 44100, 8000 at 48000) is Frequency 1 exactly, and nothing is over it");
        check(Math.Abs(safe(1f, 1.5f) - 1.25f) < 1e-5f && Math.Abs(atTop(1f, safe(1f, 1.5f)) - most) < 1e-3f,
              "there the guard writes OneOverQ 1.25, which raises the top by 6 dB and no more");
        check(atTop(1f, 1.4142f) > 5.8f && atTop(1f, 1.4142f) < 5.9f && Math.Abs(safe(1f, 1.4142f) - 1.25f) < 1e-5f,
              "our own low-pass at its top (8000 Hz, OneOverQ 1.4142) raised the top 5.8 times (15 dB); it is eased to 1.25 as well");
        float worst = 0f; int touched = 0, left = 0; bool same = true, lower = true;
        for (int i = 1; i <= 1000; i++) for (int j = 1; j <= 150; j++) {
            float f = i / 1000f, q = j / 100f, s = safe(f, q), was = atTop(f, q);
            worst = Math.Max(worst, atTop(f, s));
            if (s > q) lower = false;
            if (was <= most) { left++; if (s != q) same = false; } else touched++;
        }
        check(worst <= most * 1.001f && lower, "over every Frequency to 1 and OneOverQ to 1.5 what the guard writes raises the top by at most 6 dB (most found: x"
              + worst.ToString("0.000", ci) + "), and is never a higher OneOverQ than was asked");
        check(same && left > 0 && touched > 0, "and wherever the filter asked for was within that already it is written as asked (" + left + " of " + (left + touched) + " cases untouched)");
        float muffled = freq(4609f, 44100f);
        check(safe(muffled, 1.5f) == 1.5f && safe(freq(80f, 44100f), 1.5f) == 1.5f && safe(freq(5540f, 48000f), 1.4142f) == 1.4142f,
              "RSP's muffled filters (4609 Hz and 80 Hz at OneOverQ 1.5, from its log) and our own below the top are left exactly as written");

        // ---- 2. the recurrence over the recordings ----
        string events = Path.GetFullPath(Path.Combine(bin, @"..\Content\Audio\ARC\EVENT"));
        int rate, ch; double rms, peak;
        foreach (var one in new[] { new { File = "Rain_Heavy.wav", Gain = 0.509f, Name = "the game's heavy rain loop at the owner's setting (gain 0.51)" },
                                    new { File = "Rain_Light.wav", Gain = 0.509f, Name = "the game's light rain loop at the owner's setting (gain 0.51)" } }) {
            float[] x = Read(Path.Combine(events, one.File), out rate, out ch);
            double dry = Rms(x) * one.Gain;
            Filter(x, ch, rate, 1f, 1.5f, one.Gain, 60, out rms, out peak);
            double grown = rms / dry, wrongPeak = peak;
            Console.WriteLine("  " + one.Name + ": as recorded RMS " + dry.ToString("0.0000", ci) + "; through Frequency 1, OneOverQ 1.5 for a minute RMS "
                + rms.ToString("0.000", ci) + " (x" + grown.ToString("0", ci) + "), loudest sample " + peak.ToString("0.00", ci) + " of full scale");
            check(grown > 8.0, one.Name + " through the filter RSP leaves grows to many times itself within a minute (the fault)");
            Filter(x, ch, rate, 1f, safe(1f, 1.5f), one.Gain, 60, out rms, out peak);
            Console.WriteLine("  the same through what the guard writes (OneOverQ 1.25): RMS " + rms.ToString("0.0000", ci) + " (x" + (rms / dry).ToString("0.00", ci)
                + "), loudest sample " + peak.ToString("0.00", ci));
            check(rms / dry < 1.5 && peak < 1.0 && peak < wrongPeak, "and through what the guard writes it stays as loud as recorded and under full scale");
        }
        {
            float[] x = Read(Path.Combine(sounds, "RainLocal.wav"), out rate, out ch);
            double dry = Rms(x) * 1.4;
            Filter(x, ch, rate, freq(8000f, rate), 1.4142f, 1.4f, 30, out rms, out peak);
            double before = rms, beforePeak = peak;
            Filter(x, ch, rate, freq(8000f, rate), safe(freq(8000f, rate), 1.4142f), 1.4f, 30, out rms, out peak);
            Console.WriteLine("  our local rain loop, wide open (8000 Hz), gain 1.4: RMS " + dry.ToString("0.0000", ci) + " as recorded, " + before.ToString("0.0000", ci)
                + " before, " + rms.ToString("0.0000", ci) + " now (" + (20 * Math.Log10(rms / before)).ToString("+0.00;-0.00", ci) + " dB); loudest sample "
                + beforePeak.ToString("0.00", ci) + " before, " + peak.ToString("0.00", ci) + " now");
            check(Math.Abs(20 * Math.Log10(rms / before)) < 0.5 && peak < 1.0, "our local rain loop through its own eased low-pass is within half a decibel of what it was, and under full scale");
        }

        // ---- 3. the gains ----
        var state = a.GetType("WeatherSurfaces.WeatherState", true);
        var local = a.GetType("WeatherSurfaces.LocalWeatherSound", true);
        var rain = a.GetType("WeatherSurfaces.RainSound", true);
        Action<string, object> set = (key, val) => state.GetField(key, flags).SetValue(null, val);
        var limit = m("Limit"); var gainOf = local.GetMethod("RainGain", flags); var loudOf = rain.GetMethod("Loudness", flags);
        float knee = k("Knee"), ceiling = k("Ceiling");
        float[] levels = { k("LocalLevel"), k("InteriorLevel"), k("LightLevel"), k("HeavyLevel") };
        float[] peaks = { k("LocalPeak"), k("InteriorPeak"), k("LightPeak"), k("HeavyPeak") };
        check(knee < ceiling && ceiling <= 0.9f, "the ceiling for the rain voices together is " + ceiling.ToString("0.00", ci) + " of full scale (1 dB under), bending over from " + knee.ToString("0.00", ci));

        float mostAsked = 0f, mostAskedPeak = 0f, mostSet = 0f, mostSetPeak = 0f; long cases = 0; bool ownerSame = true; float ownerMost = 0f;
        float[] settings = { 0f, 0.25f, 0.6368f, 1f, 1.5f, 2f };
        float[] dropKinds = { 0.45f, 0.85f, 1f, 1.25f };
        var args = new object[4]; var loud = new object[4];
        foreach (float localSetting in settings) foreach (float interiorSetting in settings) foreach (float rainSetting in settings) {
            set("LocalRainVolume", localSetting); set("InteriorRainVolume", interiorSetting);
            bool owner = localSetting == 2f && rainSetting == 0.6368f && interiorSetting == 1f;
            for (int r = 0; r <= 20; r++) for (int mx = 0; mx <= 8; mx++) foreach (float drops in dropKinds) foreach (float indoors in new[] { 1f, 0.45f }) {
                float rateNow = r / 20f, mix = mx / 8f;
                float level = (float)gainOf.Invoke(null, new object[] { rateNow, 1f, true });
                float lo = level * (float)Math.Cos(mix * Math.PI / 2), inside = level * Math.Min(Math.Max(interiorSetting, 0f), 2f) * (float)Math.Sin(mix * Math.PI / 2);
                loud[0] = rateNow * indoors; loud[1] = drops; loud[2] = 0f; loud[3] = 0f; loudOf.Invoke(null, loud);
                float light = Math.Max((float)loud[2] * rainSetting, 0.004f) * 0.8f, heavy = Math.Max((float)loud[3] * rainSetting, 0.004f) * 0.8f;
                float[] asked = { lo, inside, light, heavy };
                float sumAsked = 0f; for (int i = 0; i < 4; i++) { sumAsked += asked[i] * levels[i]; mostAskedPeak = Math.Max(mostAskedPeak, asked[i] * peaks[i]); }
                mostAsked = Math.Max(mostAsked, sumAsked);
                args[0] = lo; args[1] = inside; args[2] = light; args[3] = heavy;
                float together = (float)limit.Invoke(null, args);
                float sumSet = 0f;
                for (int i = 0; i < 4; i++) {
                    float g = (float)args[i];
                    if (g > asked[i] + 1e-6f) throw new Exception("a voice is set louder than was asked");
                    sumSet += g * levels[i]; mostSetPeak = Math.Max(mostSetPeak, g * peaks[i]);
                    if (owner && g != asked[i]) ownerSame = false;
                }
                if (Math.Abs(sumSet - together) > 1e-4f) throw new Exception("the figure for all together is not the sum of what is set");
                mostSet = Math.Max(mostSet, sumSet);
                if (owner) ownerMost = Math.Max(ownerMost, sumAsked);
                cases++;
            }
        }
        Console.WriteLine("  over " + cases + " cases (every setting 0 to 2, rate, place, drop size): asked for together up to " + mostAsked.ToString("0.00", ci)
            + ", one voice alone up to " + mostAskedPeak.ToString("0.00", ci) + " of full scale at its loudest sample; set: together up to "
            + mostSet.ToString("0.000", ci) + ", one voice alone up to " + mostSetPeak.ToString("0.000", ci));
        check(mostAsked > ceiling && mostAskedPeak > 1f, "as asked for, the settings at their tops come over the ceiling together and put one voice over full scale by itself (the fault)");
        check(mostSet <= ceiling && mostSetPeak <= 1.0005f, "as set, the rain voices together never pass the ceiling and none is over full scale by itself, whatever the settings");
        check(ownerSame && ownerMost < knee, "at the owner's settings (local rain 2, rain 0.6368, interior 1) nothing is turned down at any rate or place: together at most "
              + ownerMost.ToString("0.00", ci) + ", under the knee");

        // (A gain that is no number, from whatever fault, must not reach a voice, and must not take the other three with it.)
        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -1f }) for (int at = 0; at < 4; at++) {
            args[0] = 1.4f; args[1] = 0.5f; args[2] = 0.4f; args[3] = 0.8f; args[at] = bad;
            float together = (float)limit.Invoke(null, args); float sum = 0f;
            for (int i = 0; i < 4; i++) {
                float g = (float)args[i];
                if (float.IsNaN(g) || float.IsInfinity(g) || g < 0f || g * peaks[i] > 1.0005f) throw new Exception("a gain that is no number reaches a voice");
                sum += g * levels[i];
            }
            if (float.IsNaN(together) || together > ceiling || Math.Abs(sum - together) > 1e-4f) throw new Exception("a gain that is no number breaks the sum");
        }
        check(true, "a gain that is not a number, without end or below nothing on any one voice leaves all four finite, under the ceiling and under full scale");

        // (The switch between the local voice and the interior one is at equal power: the limit turns both by one factor, so it still is.)
        set("LocalRainVolume", 2f); set("InteriorRainVolume", 1f);
        foreach (float cues in new[] { 0f, 0.5f, 1.6f }) {
            float least = float.MaxValue, mostPower = 0f; float was = -1f; bool even = true;
            for (int mx = 0; mx <= 100; mx++) {
                double turn = mx / 100.0 * Math.PI / 2;
                args[0] = 1.4f * (float)Math.Cos(turn); args[1] = 1.4f * (float)Math.Sin(turn); args[2] = cues * 0.5f; args[3] = cues;
                float a0 = (float)args[0], a1 = (float)args[1];
                limit.Invoke(null, args);
                float l = (float)args[0], n = (float)args[1], power = l * l + n * n;
                if (a0 > 1e-4f && a1 > 1e-4f && Math.Abs(l / a0 - n / a1) > 1e-5f) even = false;      // one factor for both
                least = Math.Min(least, power); mostPower = Math.Max(mostPower, power);
                if (was >= 0f && Math.Abs(power - was) > 0.02f * 1.96f) even = false;                 // and no step on the way
                was = power;
            }
            Console.WriteLine("  switching between the local voice and the interior one with the general rain at " + cues.ToString("0.0", ci)
                + ": power of the two together between " + (least / 1.96f).ToString("0.000", ci) + " and " + (mostPower / 1.96f).ToString("0.000", ci) + " of what was asked");
            check(even && (cues > 0.5f || (least > 1.9599f && mostPower < 1.9601f)),
                  "through the switch both voices are turned by the same factor and without a step" + (cues > 0.5f ? "" : ", and at this level not at all (equal power exactly)"));
        }

        var softOf = m("Soft"); float last = 0f; bool rising = true, smooth = true;
        for (int i = 0; i <= 4000; i++) {
            float t = i / 1000f, s = (float)softOf.Invoke(null, new object[] { t });
            if (s < last - 1e-7f || s > ceiling || s > t + 1e-7f) rising = false;
            if (i > 0 && s - last > 0.001001f) smooth = false;
            last = s;
        }
        check(rising && smooth && (float)softOf.Invoke(null, new object[] { knee }) == knee,
              "the limit is soft: louder asked is never quieter set, it never steps, it is nothing at all up to the knee and it never reaches the ceiling");

        // ---- 4. the loudness figures ----
        string[] files = { Path.Combine(sounds, "RainLocal.wav"), Path.Combine(sounds, "RainInsideDry.wav"), Path.Combine(events, "Rain_Light.wav"), Path.Combine(events, "Rain_Heavy.wav") };
        for (int i = 0; i < 4; i++) {
            float level, top; Levels(Read(files[i], out rate, out ch), out level, out top);
            // (Any of the three recordings of the interior voice may be playing: it is taken to be as loud as the loudest of them.)
            if (i == 1) foreach (string also in new[] { "RainInsideWet.wav", "RainInsideDry2.wav" }) {
                float level2, top2; Levels(Read(Path.Combine(sounds, also), out rate, out ch), out level2, out top2);
                Console.WriteLine("  " + also + ": level " + level2.ToString("0.000", ci) + ", loudest sample " + top2.ToString("0.000", ci));
                level = Math.Max(level, level2); top = Math.Max(top, top2);
            }
            check(Math.Abs(level - levels[i]) <= 0.02f * levels[i] + 0.001f && Math.Abs(top - peaks[i]) <= 0.02f * peaks[i] + 0.001f,
                  Path.GetFileName(files[i]) + " is as loud as the guard takes it to be (level " + level.ToString("0.000", ci) + ", loudest sample " + top.ToString("0.000", ci) + ")");
        }
    }
}
'@
[TestSoundGuard]::Run($GameBin, (Resolve-Path $PluginDll).Path, (Resolve-Path $Sounds).Path)
'SOUND GUARD CHECK PASSED'
