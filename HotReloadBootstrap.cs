using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using Sandbox.ModAPI;
using VRage.Plugins;
using VRage.Utils;

namespace WeatherSurfaces
{
    // The type the plugin loader instantiates. It contains no plugin logic: it loads the real implementation
    // (WeatherSurfaces.Plugin) from a SEPARATE copy of this same DLL, read into memory as bytes, and forwards
    // Init / Update / Dispose to it. Because that copy is never file-locked, a rebuild can overwrite it while the
    // game runs, and a reload request swaps the running logic for the new build - no restart, no save reload.
    //
    //   plugin.dll (this file, loaded + locked by the loader)   -> hosts BootstrapPlugin only
    //   %AppData%\SpaceEngineers\WeatherSurfaces\bin\WeatherSurfaces.Logic.dll -> the copy whose Plugin runs
    //
    // .NET Framework cannot unload an assembly, so each reload loads one more copy and the previous one simply goes
    // idle (disposed, unpatched) until the game exits.
    //
    // Reload trigger: "/ws hotreload" in chat, or the Hot reload button in the Alt+W menu. Reloads are never
    // automatic. Every reload writes step breadcrumbs to the game log and arms a hang recorder (see
    // ArmHangRecorder) so a freeze after a reload leaves the stuck stack in a file.
    // Changing THIS file needs a normal game restart; everything else hot-reloads.
    //
    // This is the same bootstrap as Realistic Sound Plus uses (HotReloadBootstrap.cs there), with the names changed.
    public sealed class BootstrapPlugin : IPlugin, IDisposable
    {
        private const string CoreTypeName = "WeatherSurfaces.Plugin";

        // (The game's data folder, which is the player's own unless the game was started with another: DataFolder.cs.)
        public static readonly string LogicDirectory = Path.Combine(DataFolder.Weather, "bin");

        public static readonly string LogicPath = Path.Combine(LogicDirectory, "WeatherSurfaces.Logic.dll");

        private object _gameInstance;
        private object _core;
        private Assembly _coreAssembly;
        private Action _coreUpdate;
        private Action _coreDispose;
        private Func<bool> _coreConsumeReloadRequest;
        private DateTime _loadedFileStampUtc;
        private DateTime _lastStampCheckUtc;
        private bool _announcedNewBuild;
        private bool _disposed;
        private int _generation;
        private int _updateFailures;
        private Thread _mainThread;
        private long _updatesCompleted;
        private int _hangRecorderArmed;

        public void Init(object gameInstance)
        {
            _gameInstance = gameInstance;
            _mainThread = Thread.CurrentThread;
            Assembly assembly = LoadLogicAssembly(out string source);
            if (!TryStartCore(assembly, source))
            {
                // The swappable copy would not start: run the logic compiled into this very assembly instead, which
                // is exactly how the plugin worked before hot reload existed.
                if (!ReferenceEquals(assembly, typeof(BootstrapPlugin).Assembly))
                    TryStartCore(typeof(BootstrapPlugin).Assembly, "built-in (logic copy failed)");
            }
        }

        public void Update()
        {
            Action update = _coreUpdate;
            if (update != null)
            {
                try
                {
                    update();
                    _updateFailures = 0;
                }
                catch (Exception ex)
                {
                    // Log, but keep the bootstrap alive so a fixed build can still be hot-loaded.
                    if (_updateFailures++ % 600 == 0)
                        Log("Logic Update threw (" + _updateFailures + "x): " + ex);
                }
            }

            try
            {
                PollReload();
            }
            catch (Exception ex)
            {
                Log("Hot reload poll failed: " + ex.Message);
            }

            Interlocked.Increment(ref _updatesCompleted);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            StopCore();
        }

        // ---- reload --------------------------------------------------------------------------------------------

        private void PollReload()
        {
            bool requested = false;
            Func<bool> consume = _coreConsumeReloadRequest;
            if (consume != null && consume())
                requested = true;

            if (requested)
            {
                Reload();
                return;
            }

            // Once a second: has a newer build been deployed than the one running? Say so once.
            DateTime now = DateTime.UtcNow;
            if ((now - _lastStampCheckUtc).TotalSeconds < 1.0)
                return;

            _lastStampCheckUtc = now;
            if (_announcedNewBuild || !File.Exists(LogicPath))
                return;

            if (File.GetLastWriteTimeUtc(LogicPath) > _loadedFileStampUtc.AddSeconds(1))
            {
                _announcedNewBuild = true;
                Notify("Weather Surfaces: new build ready - /ws hotreload to load it (experimental)");
            }
        }

        private void Reload()
        {
            if (!File.Exists(LogicPath))
            {
                Notify("Weather Surfaces hot reload: no logic DLL at " + LogicPath);
                return;
            }

            Log("Hot reload requested. Steps are logged; a hang recorder is armed.");
            ArmHangRecorder();
            Assembly previous = _coreAssembly;
            Log("reload step 1/4: disposing the running logic");
            StopCore();
            Log("reload step 2/4: old logic disposed; reading the new image");

            Assembly assembly = LoadLogicAssembly(out string source);
            Log("reload step 3/4: image loaded; starting it");
            // LoadLogicAssembly falls back to this assembly's built-in logic when the file can't be loaded. That is
            // right at startup but is NOT a reload (it would silently run the old code), so treat it as a failure.
            bool loadedNewCopy = !ReferenceEquals(assembly, typeof(BootstrapPlugin).Assembly);
            if (loadedNewCopy && TryStartCore(assembly, source))
            {
                Notify("Weather Surfaces hot reload OK - build " + FormatStamp(_loadedFileStampUtc) + " (load #" + _generation + ")");
                return;
            }

            // New build would not start: bring the previous copy back so the session is not left without the plugin.
            if (previous != null && TryStartCore(previous, "previous build (new build failed)"))
                Notify("Weather Surfaces hot reload FAILED - previous build restored. See the game log.");
            else
                Notify("Weather Surfaces hot reload FAILED - plugin is stopped. Restart the game to recover.");
        }

        // ---- core lifecycle ------------------------------------------------------------------------------------

        private Assembly LoadLogicAssembly(out string source)
        {
            try
            {
                if (File.Exists(LogicPath))
                {
                    byte[] image = ReadAllBytesShared(LogicPath);
                    // REQUIRED, not cosmetic: see TryRandomizeModuleId. Without a unique module id this copy is
                    // indistinguishable from plugin.dll to Harmony, so refuse to run it rather than run it wrong.
                    if (!TryRandomizeModuleId(image))
                        throw new InvalidOperationException("could not assign a unique module id to the logic image");

                    byte[] symbols = null;
                    string symbolPath = Path.ChangeExtension(LogicPath, ".pdb");
                    try
                    {
                        if (File.Exists(symbolPath))
                            symbols = ReadAllBytesShared(symbolPath);
                    }
                    catch
                    {
                        symbols = null;
                    }

                    Assembly loaded = symbols != null ? Assembly.Load(image, symbols) : Assembly.Load(image);
                    _loadedFileStampUtc = File.GetLastWriteTimeUtc(LogicPath);
                    _announcedNewBuild = false;
                    source = LogicPath;
                    return loaded;
                }
            }
            catch (Exception ex)
            {
                Log("Could not load logic DLL from " + LogicPath + ": " + ex);
            }

            // No separate copy (or it would not load): use the logic compiled into this assembly.
            _loadedFileStampUtc = DateTime.MaxValue.AddDays(-1); // never report "new build ready" against nothing
            try
            {
                string own = typeof(BootstrapPlugin).Assembly.Location;
                if (!string.IsNullOrEmpty(own) && File.Exists(own))
                    _loadedFileStampUtc = File.GetLastWriteTimeUtc(own);
            }
            catch
            {
            }

            source = "built-in";
            return typeof(BootstrapPlugin).Assembly;
        }

        private bool TryStartCore(Assembly assembly, string source)
        {
            try
            {
                Type type = assembly.GetType(CoreTypeName, true);
                bool hosted = !ReferenceEquals(assembly, typeof(BootstrapPlugin).Assembly);
                _generation++;
                SetStatic(type, "HostedByBootstrap", hosted);
                SetStatic(type, "BuildStamp", FormatStamp(_loadedFileStampUtc));
                SetStatic(type, "LoadGeneration", _generation);

                object core = Activator.CreateInstance(type);
                type.GetMethod("Init", new[] { typeof(object) }).Invoke(core, new[] { _gameInstance });

                _core = core;
                _coreAssembly = assembly;
                _coreUpdate = (Action)Delegate.CreateDelegate(typeof(Action), core, type.GetMethod("Update", Type.EmptyTypes));
                _coreDispose = (Action)Delegate.CreateDelegate(typeof(Action), core, type.GetMethod("Dispose", Type.EmptyTypes));
                MethodInfo consume = type.GetMethod("ConsumeHotReloadRequest", BindingFlags.Public | BindingFlags.Static);
                _coreConsumeReloadRequest = consume != null ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), consume) : null;
                _updateFailures = 0;
                Log("Logic started from " + source + " (build " + FormatStamp(_loadedFileStampUtc) + ", load #" + _generation + ").");
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Log("Logic failed to start from " + source + ": " + inner);
                _core = null;
                _coreUpdate = null;
                _coreDispose = null;
                _coreConsumeReloadRequest = null;
                return false;
            }
        }

        private void StopCore()
        {
            Action dispose = _coreDispose;
            _core = null;
            _coreUpdate = null;
            _coreDispose = null;
            _coreConsumeReloadRequest = null;
            if (dispose == null)
                return;

            try
            {
                dispose();
            }
            catch (Exception ex)
            {
                Log("Logic Dispose threw: " + ex);
            }
        }

        // ---- hang recorder -------------------------------------------------------------------------------------

        // If the game thread stops completing Updates after a reload, record WHY instead of leaving a frozen window
        // and a guess. A background thread watches the update counter for 60 s; if it stalls for 8 s it samples the
        // game thread's managed stack three times (suspend -> StackTrace -> resume) plus per-thread CPU use, and
        // writes them to %AppData%\SpaceEngineers\WeatherSurfaces\hotreload-hang-<time>.txt. The stack shows what
        // the game thread is blocked in; the CPU table shows whether another thread is spinning.
        private void ArmHangRecorder()
        {
            if (Interlocked.Exchange(ref _hangRecorderArmed, 1) != 0)
                return;

            Thread recorder = new Thread(HangRecorderLoop) { IsBackground = true, Name = "Weather Surfaces hot-reload hang recorder" };
            recorder.Start();
        }

        private void HangRecorderLoop()
        {
            try
            {
                long last = Interlocked.Read(ref _updatesCompleted);
                int stalledSeconds = 0;
                for (int second = 0; second < 60; second++)
                {
                    Thread.Sleep(1000);
                    long now = Interlocked.Read(ref _updatesCompleted);
                    if (now != last)
                    {
                        last = now;
                        stalledSeconds = 0;
                        continue;
                    }

                    if (++stalledSeconds < 8)
                        continue;

                    WriteHangReport();
                    return;
                }

                Log("Hang recorder: 60 s of normal updates after the reload - disarmed.");
            }
            catch (Exception ex)
            {
                Log("Hang recorder failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _hangRecorderArmed, 0);
            }
        }

        private void WriteHangReport()
        {
            System.Text.StringBuilder report = new System.Text.StringBuilder(8192);
            report.AppendLine("Weather Surfaces hot-reload hang report  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            report.AppendLine("The game thread completed no Update for 8 s after a hot reload (load #" + _generation + ").");
            report.AppendLine();

            Thread main = _mainThread;
            for (int sample = 1; sample <= 3 && main != null; sample++)
            {
                report.AppendLine("--- game thread managed stack, sample " + sample + " (state: " + main.ThreadState + ")");
                report.AppendLine(CaptureStack(main));
                Thread.Sleep(400);
            }

            report.AppendLine("--- per-thread CPU over 1 s (a thread near 1000 ms is spinning)");
            try
            {
                System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess();
                System.Collections.Generic.Dictionary<int, double> before = new System.Collections.Generic.Dictionary<int, double>();
                foreach (System.Diagnostics.ProcessThread thread in process.Threads)
                    before[thread.Id] = thread.TotalProcessorTime.TotalMilliseconds;
                Thread.Sleep(1000);
                process.Refresh();
                System.Collections.Generic.List<string> lines = new System.Collections.Generic.List<string>();
                foreach (System.Diagnostics.ProcessThread thread in process.Threads)
                {
                    double delta = before.TryGetValue(thread.Id, out double was) ? thread.TotalProcessorTime.TotalMilliseconds - was : 0.0;
                    if (delta < 20.0)
                        continue;

                    string wait = thread.ThreadState == System.Diagnostics.ThreadState.Wait ? " " + thread.WaitReason : string.Empty;
                    lines.Add(delta.ToString("0000", CultureInfo.InvariantCulture) + " ms  os-thread " + thread.Id + "  " + thread.ThreadState + wait);
                }

                lines.Sort(StringComparer.Ordinal);
                lines.Reverse();
                foreach (string line in lines)
                    report.AppendLine(line);
            }
            catch (Exception ex)
            {
                report.AppendLine("(thread CPU sampling failed: " + ex.Message + ")");
            }

            try
            {
                // (A check outside the game loads a logic of its own from a folder of its own, and its report belongs there: it used to be left in the player's folder.)
                string logicIn = Path.GetDirectoryName(LogicPath);
                string directory = string.Equals(logicIn, LogicDirectory, StringComparison.OrdinalIgnoreCase) ? DataFolder.Weather : logicIn;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "hotreload-hang-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
                File.WriteAllText(path, report.ToString());
                Log("HANG after hot reload - report written to " + path);
            }
            catch (Exception ex)
            {
                Log("HANG after hot reload - could not write report: " + ex.Message);
            }
        }

        // Thread.Suspend / StackTrace(Thread) are obsolete because they can deadlock a healthy program; here the
        // program is already hung, and this is the only in-process way on .NET Framework to see another thread's stack.
#pragma warning disable 618
        private static string CaptureStack(Thread thread)
        {
            bool suspended = false;
            try
            {
                thread.Suspend();
                suspended = true;
                return new System.Diagnostics.StackTrace(thread, true).ToString();
            }
            catch (Exception ex)
            {
                return "(could not capture: " + ex.GetType().Name + ": " + ex.Message + ")";
            }
            finally
            {
                if (suspended)
                {
                    try
                    {
                        thread.Resume();
                    }
                    catch
                    {
                    }
                }
            }
        }
#pragma warning restore 618

        // ---- helpers -------------------------------------------------------------------------------------------

        // Give the in-memory image a fresh module version id (MVID) before loading it.
        //
        // Harmony stores each patch as (module MVID, method token) and, whenever it rebuilds a patched method,
        // resolves the patch method again by finding the FIRST loaded module with that MVID. The logic copy is
        // byte-identical to plugin.dll (same build), and builds are deterministic, so several loaded copies can
        // share one MVID - and Harmony then binds the game hooks to whichever copy loaded first, i.e. the idle
        // plugin.dll copy whose statics never run. (Caught by the offline hot-reload test: all 23 patches resolved
        // to plugin.dll.) Overwriting the MVID in the bytes makes every loaded copy unique, so a patch can only
        // ever resolve to the copy that registered it. The MVID lives in the metadata #GUID heap; nothing else in
        // an unsigned assembly depends on it (symbols match on the separate debug-directory id).
        private static bool TryRandomizeModuleId(byte[] image)
        {
            try
            {
                int pe = BitConverter.ToInt32(image, 0x3C);
                if (pe <= 0 || pe + 24 > image.Length || image[pe] != (byte)'P' || image[pe + 1] != (byte)'E')
                    return false;

                int sectionCount = BitConverter.ToUInt16(image, pe + 6);
                int optionalSize = BitConverter.ToUInt16(image, pe + 20);
                int optional = pe + 24;
                ushort magic = BitConverter.ToUInt16(image, optional);
                int directories = optional + (magic == 0x20B ? 112 : 96);
                int sections = optional + optionalSize;

                // Data directory 14 = CLI (COM descriptor) header.
                int cliRva = BitConverter.ToInt32(image, directories + 14 * 8);
                int cli = RvaToOffset(image, sections, sectionCount, cliRva);
                if (cli < 0)
                    return false;

                int metadataRva = BitConverter.ToInt32(image, cli + 8);
                int metadata = RvaToOffset(image, sections, sectionCount, metadataRva);
                if (metadata < 0 || BitConverter.ToUInt32(image, metadata) != 0x424A5342u) // "BSJB"
                    return false;

                int versionLength = BitConverter.ToInt32(image, metadata + 12);
                int cursor = metadata + 16 + versionLength;
                int streamCount = BitConverter.ToUInt16(image, cursor + 2);
                cursor += 4;
                for (int i = 0; i < streamCount; i++)
                {
                    int offset = BitConverter.ToInt32(image, cursor);
                    int size = BitConverter.ToInt32(image, cursor + 4);
                    int nameStart = cursor + 8;
                    int nameEnd = nameStart;
                    while (image[nameEnd] != 0)
                        nameEnd++;

                    string name = System.Text.Encoding.ASCII.GetString(image, nameStart, nameEnd - nameStart);
                    if (name == "#GUID")
                    {
                        if (size < 16)
                            return false;

                        // Module.Mvid is GUID index 1 = the first entry of the heap.
                        byte[] fresh = Guid.NewGuid().ToByteArray();
                        Buffer.BlockCopy(fresh, 0, image, metadata + offset, 16);
                        return true;
                    }

                    cursor = nameStart + ((nameEnd - nameStart + 1 + 3) & ~3); // name is NUL-terminated, padded to 4
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static int RvaToOffset(byte[] image, int sections, int sectionCount, int rva)
        {
            for (int i = 0; i < sectionCount; i++)
            {
                int header = sections + i * 40;
                int virtualSize = BitConverter.ToInt32(image, header + 8);
                int virtualAddress = BitConverter.ToInt32(image, header + 12);
                int rawSize = BitConverter.ToInt32(image, header + 16);
                int rawPointer = BitConverter.ToInt32(image, header + 20);
                int span = Math.Max(virtualSize, rawSize);
                if (rva >= virtualAddress && rva < virtualAddress + span)
                    return rva - virtualAddress + rawPointer;
            }

            return -1;
        }

        private static void SetStatic(Type type, string property, object value)
        {
            try
            {
                type.GetProperty(property, BindingFlags.Public | BindingFlags.Static)?.SetValue(null, value, null);
            }
            catch
            {
            }
        }

        // The build may still be finishing its copy: open shared and retry briefly rather than fail the reload.
        private static byte[] ReadAllBytesShared(string path)
        {
            IOException last = null;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        byte[] buffer = new byte[stream.Length];
                        int offset = 0;
                        while (offset < buffer.Length)
                        {
                            int read = stream.Read(buffer, offset, buffer.Length - offset);
                            if (read <= 0)
                                break;
                            offset += read;
                        }

                        if (offset == buffer.Length && buffer.Length > 0)
                            return buffer;
                    }
                }
                catch (IOException ex)
                {
                    last = ex;
                }

                Thread.Sleep(100);
            }

            throw last ?? new IOException("Could not read " + path);
        }

        private static string FormatStamp(DateTime utc)
        {
            return utc.Year > 9000 ? "?" : utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static void Notify(string message)
        {
            Log(message);
            try
            {
                if (MyAPIGateway.Utilities != null && MyAPIGateway.Session != null)
                    MyAPIGateway.Utilities.ShowNotification(message, 4000);
            }
            catch
            {
            }
        }

        private static void Log(string message)
        {
            try
            {
                MyLog.Default.WriteLineAndConsole("[WeatherSurfaces] [bootstrap] " + message);
            }
            catch
            {
            }
        }
    }
}
