using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Sandbox.Game.World;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using SharpDX.Direct3D11;
using VRage.Utils;
using VRageMath;

namespace WeatherSurfaces
{
    // The last part of the test (how things stand), what the file says before and after the rows, the ten kept, and what stands for the game.
    internal static partial class OneTest
    {
        // ---- how things stand ----------------------------------------------------------------------------------------------

        // Drawing thread, after the last part: whether the large textures lie on the card (TinyTest.cs): a few reads of each over some forty frames. Nothing is lowered or made anew.
        private static void StateFrame(Run run, long now)
        {
            if (run.Done) return;
            lock (run.TinyGate)
            {
                if (run.Ended) return;
                try
                {
                    var device = run.Device as Device;
                    double inside = PerfTrace.Ms(now - run.Since);
                    if (device == null || inside > 6000.0)
                    {
                        if (device != null) run.State.Add("textures: the card gave no answer in six seconds.");
                    }
                    else
                    {
                        if (!TinyTest.Ready) return;
                        if (run.Tiny == null) run.Tiny = new TinyTest(device, Looks());
                        if (!run.Tiny.Step(device.ImmediateContext)) return;
                        for (int n = 0; n < run.Tiny.Looks.Count; n++)
                        {
                            double took = run.Tiny.Took(n);
                            run.Textures.Add(new KeyValuePair<string, double[]>(run.Tiny.Looks[n].Name, new[] { run.Tiny.Looks[n].Bytes, took, double.IsNaN(took) ? double.NaN : took > TinyTest.Out ? 1 : 0 }));
                        }
                    }
                }
                catch (Exception ex)
                {
                    run.State.Add("textures: could not be looked at: " + ex.Message);
                }
                try { run.Tiny?.Dispose(); }
                catch (Exception) { }
                run.Tiny = null;
                run.Done = true;
            }
        }

        private static List<TinyTest.Look> Looks()
        {
            var looks = new List<TinyTest.Look>();
            foreach (GroundArrays.Slot slot in GroundArrays.Now())
                looks.Add(new TinyTest.Look { Name = slot.Says, Texture = slot.Texture });
            foreach (KeyValuePair<string, SharpDX.Direct3D11.Resource> one in GroundArrays.Others(6, 12))
                looks.Add(new TinyTest.Look { Name = one.Key, Texture = one.Value });
            foreach (KeyValuePair<string, SharpDX.Direct3D11.Resource> one in GpuMemory.Largest(12, 16L << 20))
                looks.Add(new TinyTest.Look { Name = "ours: " + one.Key, Texture = one.Value });
            return looks;
        }

        // Game thread, as the test ends. (On an unload the parts are about to be let go: only what costs nothing to ask.)
        private static void StateOf(Run run, bool unloading)
        {
            if (unloading) return;
            foreach (PerfRows.Text one in PerfRows.Says)
                Tell(run.State, (one.Shown ? "" : "+") + one.About, one.Say);
        }

        // A text as lines "about: line". One that cannot be told says so and the others go on.
        private static void Tell(List<string> into, string about, Func<string> say)
        {
            string text;
            try { text = say(); }
            catch (Exception ex) { text = "could not be told: " + ex.Message; }
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (string line in text.Split('\n'))
                if (line.Trim().Length > 0) into.Add(about + ": " + line.TrimEnd());
        }

        // ---- the file, before and after the rows (the writer's thread) ----------------------------------------------------------

        private static void WriteHead(Run run, string settings, List<string> says, PerfTrace.Session.Writes put)
        {
            put("test", run.Stem);
            foreach (string line in says) put("say", line);
            for (int n = 0; n < run.Course.Trials.Length; n++)
            {
                FrameTest.Trial t = run.Course.Trials[n];
                put("trial", t.Name.Replace('|', '/') + "|" + t.Key + "|" + t.Card + "|" + t.Skip + "|" + t.Held + "|" + t.Says.Replace('|', '/'), n, t.Whole ? 1 : 0);
            }
            string[] now = settings.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in now) put("setting", line);
            foreach (string line in Changed(now, Before(run.Stem))) put("setting_was", line);
        }

        /// <summary>The settings of the newest test before this one that can be read, or null.</summary>
        internal static List<string> Before(string stem)
        {
            List<string> stems;
            try { stems = Stems(); }
            catch (Exception) { return null; }       // (the test goes on without)
            foreach (string one in stems)
            {
                if (string.CompareOrdinal(one, stem) >= 0) continue;
                string path = Path.Combine(Folder, one + ".tsv.gz");
                // (A file that is broken, the PC having lost power while it was written, tells nothing: the one before it is asked. So too one that ends among its settings: they are not all there.)
                try
                {
                    if (!File.Exists(path)) continue;
                    var found = new List<string>();
                    bool whole = false;
                    using (var from = new StreamReader(new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), CompressionMode.Decompress)))
                    {
                        from.ReadLine();
                        for (string line = from.ReadLine(); line != null; line = from.ReadLine())
                        {
                            string[] at = line.Split('\t');
                            if (at.Length < 5) continue;
                            if (at[3] == "setting") found.Add(at[4]);
                            else if (at[3] != "start" && at[3] != "test" && at[3] != "say" && at[3] != "trial")
                            {
                                whole = true;
                                break;
                            }
                        }
                    }
                    if (whole && found.Count > 0) return found;
                }
                catch (Exception) { }
            }
            return null;
        }

        internal static List<string> Changed(string[] now, List<string> before)
        {
            var changed = new List<string>();
            if (before == null) return changed;
            var was = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in before)
            {
                int at = line.IndexOf('=');
                if (at > 0) was[line.Substring(0, at)] = line.Substring(at + 1);
            }
            foreach (string line in now)
            {
                int at = line.IndexOf('=');
                if (at <= 0) continue;
                string key = line.Substring(0, at), value = line.Substring(at + 1);
                if (!was.TryGetValue(key, out string old)) changed.Add(key + ": new, " + value);
                else if (old != value) changed.Add(key + ": " + old + ", now " + value);
            }
            if (changed.Count == 0) changed.Add("none");
            return changed;
        }

        private static void WriteLast(Run run, PerfTrace.Session.Writes put)
        {
            foreach (CleanPart part in new[] { run.First, run.Last })
            {
                if (part.Marks < 2) continue;
                // (As if they had been written where they belong: the first before every other frame, the last after.)
                for (int n = 0; n < part.Frames; n++)
                    put("clean", part.Name, PerfTrace.Ms(part.At[n + 1] - part.At[n]), Number(part.Draw[n]), Number(part.Present[n]), Number(part.Stall[n]), Number(part.Between[n]), frame: n + 1);
                for (int n = 0; n < part.Updates; n++)
                    put("clean_game", part.Name, Number(part.Every[n]), Number(part.Busy[n]), part.Held[n] ? 1 : 0, frame: n + 1);
                FrameLimits.Cap(out float cap, out int vsync);
                put("clean_sum", part.Name, part.Gc0, part.Gc1, part.Gc2, part.Moved, part.Turned, part.Clocked ? part.ClockLeast : double.NaN);
                put("clean_more", part.Name, part.Clocked ? part.ClockMost : double.NaN, cap, vsync, part.Behind ? 1 : 0, part.Missed);
            }
            foreach (KeyValuePair<string, double[]> one in run.Textures) put("texture", one.Key, one.Value[0], one.Value[1], one.Value[2]);
            foreach (string line in run.State) put("say", line);
            foreach (string line in FromLog(run.Hands.LogFile)) put("say", line);
        }

        private static double Number(float value) => float.IsNaN(value) ? double.NaN : value;

        private static readonly string[] Troubles = { "The game thread stalled", "The game thread has not updated", "Hitch:", "STOPPED", "stopped on an error", "Unhandled", "could not be" };
        private const int MostLines = 12;

        /// <summary>What the game's own log says of this session: our lines about stalls, hitches and parts that stopped. Counted, and the last few in full.</summary>
        internal static List<string> FromLog(string path)
        {
            var said = new List<string>();
            if (path == null) return said;
            var counts = new int[Troubles.Length];
            var last = new Queue<string>();
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > 64L << 20) stream.Seek(-(64L << 20), SeekOrigin.End);
                    using (var from = new StreamReader(stream, Encoding.UTF8))
                        for (string line = from.ReadLine(); line != null; line = from.ReadLine())
                        {
                            int at = line.IndexOf("[WeatherSurfaces]", StringComparison.Ordinal);
                            if (at < 0) continue;
                            for (int n = 0; n < Troubles.Length; n++)
                                if (line.IndexOf(Troubles[n], at, StringComparison.Ordinal) >= 0)
                                {
                                    counts[n]++;
                                    last.Enqueue((line.Length > 23 ? line.Substring(11, Math.Min(12, at)).Trim() + " " : "") + line.Substring(at + 17).Trim());
                                    if (last.Count > MostLines) last.Dequeue();
                                    break;
                                }
                        }
                }
            }
            catch (Exception ex)
            {
                said.Add("log: could not be read: " + ex.Message);
                return said;
            }
            said.Add("log: this session " + counts[0] + " stalls of the game, " + counts[1] + " longer hangs, " + counts[2] + " hitches written down, " + (counts[3] + counts[4] + counts[5] + counts[6]) + " lines about something that failed.");
            foreach (string line in last) said.Add("+log: " + (line.Length > 300 ? line.Substring(0, 300) : line));
            return said;
        }

        // ---- when the file is closed ---------------------------------------------------------------------------------------------

        private static string Written(Run run, string ended, string wrong)
        {
            try
            {
                OneTestReport report = run.Session.Reader;
                report.Finish(ended);
                string file = run.Stem + ".txt", trouble = wrong == null ? "" : " The data file broke off: " + wrong + ".";
                try
                {
                    Directory.CreateDirectory(Folder);
                    File.WriteAllText(Path.Combine(Folder, file), report.Text(), new UTF8Encoding(false));
                    trouble += PerfPage.Keep(report.Costs) is string unsaved ? " " + unsaved : "";
                }
                catch (Exception ex)
                {
                    trouble += " The report could not be saved: " + ex.Message;
                    file = null;
                }
                string line = report.Chat + (file != null ? " Report: WeatherSurfaces\\" + Path.GetFileName(Folder) + "\\" + file + "." : "") + trouble;
                PerfTrace.Say(line);
                Prune();
                return "Test: " + line;
            }
            catch (Exception ex)
            {
                PerfTrace.Say("The test could not be worked out: " + ex.Message);
                return "The test could not be worked out: " + ex;
            }
            finally
            {
                _writing = false;
            }
        }

        private static readonly Regex Ours = new Regex(@"^(test-\d{8}-\d{6})\.(tsv\.gz|txt)$", RegexOptions.CultureInvariant);

        // The tests on the disc, newest first. (By our own way of naming them alone: nothing else in the folder is seen.)
        private static List<string> Stems()
        {
            var stems = new List<string>();
            if (!Directory.Exists(Folder)) return stems;
            foreach (string path in Directory.GetFiles(Folder))
            {
                Match match = Ours.Match(Path.GetFileName(path));
                if (match.Success && !stems.Contains(match.Groups[1].Value)) stems.Add(match.Groups[1].Value);
            }
            stems.Sort((a, b) => string.CompareOrdinal(b, a));
            return stems;
        }

        /// <summary>Only the newest ten are kept. Nothing but what this test wrote is ever let go; the recordings of the old tests lie in another folder.</summary>
        internal static void Prune()
        {
            List<string> stems = Stems();
            for (int n = Keep; n < stems.Count; n++)
                foreach (string end in new[] { ".tsv.gz", ".txt" })
                    try { File.Delete(Path.Combine(Folder, stems[n] + end)); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        // ---- the line on the screen ------------------------------------------------------------------------------------------------

        private static string _measured;
        private static Vector2 _size;

        /// <summary>Game thread, after the game's own screens (ShaderNotice.cs): what is going on, what to do and how long is left, at the top in the middle.</summary>
        internal static void Show()
        {
            string text = Line();
            if (text == null) return;
            const float scale = 0.8f, padX = 0.008f, padY = 0.004f;
            if (_measured == null || _measured.Length != text.Length)
            {
                _measured = text;
                _size = MyGuiManager.MeasureString("White", text, scale);
            }
            Vector2 least = MyGuiManager.GetMinMouseCoord(), most = MyGuiManager.GetMaxMouseCoord();
            var size = new Vector2(_size.X + 2f * padX, _size.Y + 2f * padY);
            var at = new Vector2((least.X + most.X - size.X) * 0.5f, least.Y + 0.045f);
            MyGuiManager.DrawRectangle(at, size, new Color(0, 0, 0, 170));
            MyGuiManager.DrawString("White", text, new Vector2(at.X + padX, at.Y + padY), scale, new Color(255, 214, 120, 255));
        }

        // ---- the game ------------------------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Hands InGame() => new Game();

        // (By itself, so that a check outside the game never loads the game's own classes.)
        private sealed class Game : Hands
        {
            internal override string Blocked() => MySession.Static == null || !MySession.Static.Ready ? "Open a world first."
                : !ShaderInstaller.CanTestMaterials || !ShelterFeed.Ready ? "The shaders are being built or loaded. Try /ws test again when that is over." : null;
            internal override void CloseMenu() => WsMenu.CloseIfOpen();
            internal override bool Falling => WeatherState.StrengthHere > 0f || WeatherState.RainHere > 0f || Sky.NewHere?.GroundRain > 0f;
            internal override bool Drops => ShelterFeed.DropsWanted > 0f || ShelterFeed.VisorWanted > 0f;
            internal override object Device => ShelterFeed.CurrentDevice();
            internal override bool Dead => MySession.Static?.LocalCharacter?.IsDead == true;
            internal override bool InFront => Sandbox.MySandboxGame.Static == null || Sandbox.MySandboxGame.Static.IsActive;
            internal override float Clock => WeatherState.SpeedNow;
            internal override string Settings() => WeatherSurfaces.Settings.Snapshot();
            internal override string LogFile => MyLog.Default?.GetFilePath();

            internal override string Screen
            {
                get
                {
                    MyGuiScreenBase focus = MyScreenManager.GetScreenWithFocus();
                    string name = focus?.GetType().Name;
                    return name == null || name == "MyGuiScreenGamePlay" || name == "MyGuiScreenChat" ? null : name.Replace("MyGuiScreen", "");
                }
            }

            internal override bool Camera(out Vector3D at, out Vector3 way)
            {
                VRage.Game.Utils.MyCamera camera = MySector.MainCamera;
                at = camera == null ? Vector3D.Zero : camera.Position;
                way = camera == null ? Vector3.Forward : camera.ForwardVector;
                return camera != null;
            }

            internal override string Versions() => "Weather Surfaces " + (Plugin.BuildStamp ?? "?") + ", load " + Plugin.LoadGeneration + "; Space Engineers " + VRage.Game.MyFinalBuildConstants.APP_VERSION_STRING_DOTS + "; "
                + Environment.ProcessorCount + " threads; world \"" + MySession.Static?.Name + "\"";
        }
    }
}
