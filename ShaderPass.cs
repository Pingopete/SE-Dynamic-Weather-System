using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SharpDX.D3DCompiler;

namespace WeatherSurfaces
{
    /// <summary>
    /// Remembers which sets of shader files have passed the check (ShaderOverride.Validate), so that the same set is
    /// never checked twice: not after it was checked when the plugin was built (ShaderPrep), not in a later session,
    /// not after going back to an earlier build. The check compiles the game's terrain shaders and took two and a
    /// half to four minutes each time.
    ///
    /// A pass may only be used again if the compiler would be given exactly what it was given then, by exactly the
    /// same compiler. So the name a pass is kept under is made from everything that goes in:
    ///   plugin     the files the override supplies (the overlay and the patched copies of the game's files) and the
    ///              number that says what the plugin's code does to the game's shaders;
    ///   checks     which shaders the check builds, with which defines;
    ///   game       every file in the game's shader folder, whichever it is;
    ///   programs   the game's own programs that call the compiler (so: the game's version);
    ///   compiler   the compiler this process has really loaded, byte for byte;
    ///   folders    whatever other folders the game's compiler has been told to look in (another plugin's).
    /// Change one byte of any of them and the name is another, no pass is found, and the whole check runs as before.
    /// If any of them cannot be worked out, no pass is taken and none is noted.
    ///
    /// No game types here either (see ShaderOverride): the game's compiler is looked for by name and may be absent.
    /// </summary>
    internal static class ShaderPass
    {
        private const string FolderName = "ShaderPass";
        private const string Head = "ws-pass 1";
        private const int KeptRecords = 40;

        /// <summary>A folder of this plugin's own that the game's compiler may have been told to look in (the tool's scratch copy), so not "another plugin's".</summary>
        internal static string OwnFolder;

        /// <summary>For the offline check only (tools\prep-check.ps1): stands in for the game's programs, to show that another game voids a pass.</summary>
        internal static string ProgramsForTest;

        /// <summary>For the offline check only: stands in for the compiler's bytes, to show that another compiler voids a pass.</summary>
        internal static string CompilerForTest;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder name, uint size);

        internal static string FolderFor(string liveDir)
        {
            return Path.Combine(Path.GetDirectoryName(liveDir.TrimEnd('\\', '/')), FolderName);
        }

        // ---- what a pass is named by --------------------------------------------------------------------------

        /// <summary>The parts of the name, as "part=hash" lines in a fixed order. `plugin` and `checks` are worked out by ShaderOverride.</summary>
        internal static string[] Parts(string vanillaDir, string liveDir, string plugin, string checks)
        {
            return new[]
            {
                "plugin=" + plugin,
                "checks=" + checks,
                "game=" + Guarded(() => GameShaders(vanillaDir)),
                "programs=" + Guarded(Programs),
                "compiler=" + Guarded(Compiler),
                "folders=" + Guarded(() => OtherFolders(vanillaDir, liveDir)),
            };
        }

        internal static string NameOf(string[] parts)
        {
            return Sha(Encoding.UTF8.GetBytes(string.Join("\n", parts)));
        }

        // What cannot be worked out is called unknown, and a set with anything unknown in it is never taken as passed before, nor noted as passed
        // (Known, below): it is checked every time it is new to the folder the game compiles from, as every set was before there were passes.
        private const string Unknown = "unknown";

        private static string Guarded(Func<string> part)
        {
            try
            {
                return part();
            }
            catch (Exception ex)
            {
                return Unknown + " (" + ex.GetType().Name + ": " + ex.Message.Replace('\r', ' ').Replace('\n', ' ') + ")";
            }
        }

        /// <summary>Null if every part of the name could be worked out; otherwise the first that could not.</summary>
        internal static string NotKnown(string[] parts)
        {
            if (parts == null)
                return "nothing";
            foreach (string part in parts)
            {
                if (part.Substring(part.IndexOf('=') + 1).StartsWith(Unknown, StringComparison.Ordinal))
                    return part;
            }

            return null;
        }

        internal static string Sha(byte[] bytes)
        {
            using (SHA1 sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        // Every file of a folder: its name within the folder and its bytes.
        private static string FolderSum(string dir)
        {
            string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + "\\";
            string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            using (SHA1 sha = SHA1.Create())
            {
                foreach (string file in files)
                {
                    byte[] name = Encoding.UTF8.GetBytes(file.Substring(root.Length).ToLowerInvariant() + "\0");
                    sha.TransformBlock(name, 0, name.Length, null, 0);
                    byte[] bytes = File.ReadAllBytes(file);
                    byte[] length = BitConverter.GetBytes(bytes.LongLength);
                    sha.TransformBlock(length, 0, length.Length, null, 0);
                    sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
                }

                sha.TransformFinalBlock(new byte[0], 0, 0);
                return files.Length + "-" + BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        private static string GameShaders(string vanillaDir)
        {
            return FolderSum(vanillaDir);
        }

        // The game's programs: those that decide how the compiler is called, byte for byte, and the large ones by version, size and date
        // (an update of the game replaces them all).
        private static string Programs()
        {
            if (ProgramsForTest != null)
                return ProgramsForTest;

            string bin = Path.GetDirectoryName(typeof(ShaderBytecode).Assembly.Location);
            if (string.IsNullOrEmpty(bin))
                throw new InvalidOperationException("the game's folder is not known");

            var sb = new StringBuilder();
            foreach (string name in new[] { "VRage.Render11.dll", "VRage.Render.dll", "SharpDX.D3DCompiler.dll", "SharpDX.dll" })
                sb.Append(name).Append('=').Append(Sha(File.ReadAllBytes(Path.Combine(bin, name)))).Append(';');
            foreach (string name in new[] { "SpaceEngineers.exe", "SpaceEngineers.Game.dll", "Sandbox.Game.dll", "VRage.dll", "VRage.Game.dll", "VRage.Library.dll" })
            {
                var file = new FileInfo(Path.Combine(bin, name));
                if (!file.Exists)
                    throw new FileNotFoundException(name);
                sb.Append(name).Append('=').Append(file.Length).Append(',').Append(file.LastWriteTimeUtc.Ticks).Append(',')
                    .Append(FileVersionInfo.GetVersionInfo(file.FullName).FileVersion).Append(';');
            }

            return Sha(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        // The compiler the shaders are built by: the one beside SharpDX.D3DCompiler.dll, which is where .NET looks first for what that
        // assembly calls, in the game and outside it. It has to be in this process from that very file (Windows may have another of the
        // same name loaded for somebody else, from its own folder); if it is not, no pass is found.
        private static string Compiler()
        {
            if (CompilerForTest != null)
                return CompilerForTest;

            string bin = Path.GetDirectoryName(typeof(ShaderBytecode).Assembly.Location);
            if (string.IsNullOrEmpty(bin))
                throw new InvalidOperationException("the game's folder is not known");
            string path = Path.Combine(bin, "d3dcompiler_47.dll");
            if (!File.Exists(path))
                throw new FileNotFoundException(path);

            if (!Loaded(path))
            {
                // Not asked for yet in this process: ask, so that the one that will be used is loaded.
                try
                {
                    ShaderBytecode.Compile("float4 f() : SV_Target { return 0; }", "f", "ps_4_0").Dispose();
                }
                catch
                {
                }

                if (!Loaded(path))
                    throw new InvalidOperationException("the compiler in use is not the one beside the game");
            }

            return Sha(File.ReadAllBytes(path));
        }

        // Whether this very file is the module of its name in this process (asked by its path; and, should Windows know it by another spelling of the path, by its name).
        private static bool Loaded(string path)
        {
            if (GetModuleHandleW(path) != IntPtr.Zero)
                return true;
            IntPtr module = GetModuleHandleW(Path.GetFileName(path));
            if (module == IntPtr.Zero)
                return false;
            var name = new StringBuilder(1024);
            uint length = GetModuleFileNameW(module, name, (uint)name.Capacity);
            return length > 0 && length < name.Capacity && string.Equals(Path.GetFullPath(name.ToString()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        }

        // Folders the game's compiler looks in besides its own and ours. Read from the field, so that the game is not made to set its list up.
        private static string OtherFolders(string vanillaDir, string liveDir)
        {
            Type compiler = Type.GetType("VRageRender.MyShaderCompiler, VRage.Render11", false);
            if (compiler == null)
            {
                foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "VRage.Render11")
                        compiler = assembly.GetType("VRageRender.MyShaderCompiler", false);
                }
            }

            if (compiler == null)
                return "none";

            System.Reflection.FieldInfo field = compiler.GetField("m_includes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (field == null)
                throw new InvalidOperationException("the compiler's list of folders is not where it was");
            if (!(field.GetValue(null) is IEnumerable<string> list))
                return "none";

            var sb = new StringBuilder();
            foreach (string dir in new List<string>(list))
            {
                if (Same(dir, vanillaDir) || Same(dir, liveDir) || (OwnFolder != null && Same(dir, OwnFolder)))
                    continue;
                sb.Append(Path.GetFullPath(dir).ToLowerInvariant()).Append('=').Append(Directory.Exists(dir) ? FolderSum(dir) : "missing").Append(';');
            }

            return sb.Length == 0 ? "none" : Sha(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        private static bool Same(string a, string b)
        {
            return a != null && b != null && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        // ---- the check, or the pass that stands for it ----------------------------------------------------------

        /// <summary>In the game: the check, unless this very set has passed it before. Background thread.</summary>
        internal static bool Check(string vanillaDir, string liveDir, ShaderOverride.Plan plan, out string log)
        {
            return Check(vanillaDir, liveDir, FolderFor(liveDir), plan, "in the game", out log);
        }

        /// <summary>`stagingBase`: where the check may make its scratch folder (beside it). `passDir`: where passes are kept.</summary>
        internal static bool Check(string vanillaDir, string stagingBase, string passDir, ShaderOverride.Plan plan, string where, out string log)
        {
            string changed = null;
            try
            {
                if (TryUse(passDir, plan, out log))
                    return true;
                changed = ChangedSinceLast(passDir, plan);
            }
            catch
            {
                // Any doubt about a pass: the check itself.
            }

            int planned = plan.Files.Count;
            bool ok = ShaderOverride.Validate(vanillaDir, stagingBase, plan, out log);
            if (changed != null)
                log = changed + "\r\n" + log;

            // Only a check that kept every file and built every shader it meant to is remembered. One that left a part out (the grass, the
            // sky's light, the moon's mark) or skipped a shader may have done so for a passing reason, the game's process short of memory
            // say; remembered, that part would stay out for as long as nothing else changed. Not remembered, it is checked again next
            // time, as every set was before there were passes.
            if (ok && plan.Files.Count == planned && (log == null || log.IndexOf("skipped (", StringComparison.Ordinal) < 0))
                Write(passDir, plan, where);
            else if (ok)
                log += "\r\n(This check left something out, so it is not remembered: it runs again next time.)";
            return ok;
        }

        /// <summary>True, with the plan cut down to what passed then, if exactly this set has passed before.</summary>
        internal static bool TryUse(string passDir, ShaderOverride.Plan plan, out string log)
        {
            log = null;
            plan.CheckedBefore = false;
            if (plan.Parts == null || plan.Fingerprint == null || plan.Fingerprint != NameOf(plan.Parts) || NotKnown(plan.Parts) != null)
                return false;

            string path = Path.Combine(passDir, plan.Fingerprint + ".pass");
            if (!File.Exists(path))
                return false;

            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 3 + plan.Parts.Length || lines[0] != Head || lines[1] != plan.Fingerprint)
                return false;
            for (int i = 0; i < plan.Parts.Length; i++)
            {
                if (lines[2 + i] != "part " + plan.Parts[i])
                    return false;
            }

            var kept = new HashSet<string>(StringComparer.Ordinal);
            string when = "?";
            bool whole = false;
            for (int i = 2 + plan.Parts.Length; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("kept ", StringComparison.Ordinal))
                    kept.Add(lines[i].Substring(5));
                else if (lines[i].StartsWith("when ", StringComparison.Ordinal))
                    when = lines[i].Substring(5);
                else if (lines[i] == "end")
                    whole = true;
            }

            // (A file cut short has no last line; and what passed must be files of this plan, the ones nothing works without among them.)
            if (!whole)
                return false;
            foreach (string must in new[] { ShaderOverride.TargetRelativePath, ShaderOverride.TerrainRelativePath, ShaderOverride.GlassRelativePath, ShaderOverride.OverlayRelativePath })
            {
                if (!kept.Contains(must))
                    return false;
            }

            foreach (string name in kept)
            {
                if (!plan.Files.Exists(file => file.Key == name))
                    return false;
            }

            var left = new List<string>();
            foreach (KeyValuePair<string, string> file in plan.Files)
            {
                if (!kept.Contains(file.Key))
                    left.Add(file.Key);
            }

            // (A check that left a file out is not remembered, see Check; a record of one is not taken either.)
            if (left.Count > 0)
                return false;

            plan.CheckedBefore = true;
            log = "Overlay shader already checked with exactly these files, this game and this compiler (" + when + "): not compiled again."
                + (left.Count > 0 ? "\r\nLeft out, as that check found: " + string.Join(", ", left) + "." : "");
            return true;
        }

        // Says which kind of thing is different from the newest pass on record, for the log: why the check has to run.
        private static string ChangedSinceLast(string passDir, ShaderOverride.Plan plan)
        {
            string notKnown = NotKnown(plan.Parts);
            if (notKnown != null)
                return "Checking afresh, and this check will not be remembered: could not be identified: " + notKnown + ".";
            if (!Directory.Exists(passDir))
                return null;

            FileInfo newest = null;
            foreach (FileInfo file in new DirectoryInfo(passDir).GetFiles("*.pass"))
            {
                if (newest == null || file.LastWriteTimeUtc > newest.LastWriteTimeUtc)
                    newest = file;
            }

            if (newest == null)
                return null;

            var before = new HashSet<string>(File.ReadAllLines(newest.FullName), StringComparer.Ordinal);
            var names = new Dictionary<string, string>
            {
                { "plugin", "the plugin's shader files" }, { "checks", "the list of shaders checked" }, { "game", "the game's shader files" },
                { "programs", "the game's programs" }, { "compiler", "the shader compiler" }, { "folders", "another plugin's shader folder" },
            };
            var different = new List<string>();
            foreach (string part in plan.Parts)
            {
                if (!before.Contains("part " + part))
                    different.Add(names[part.Substring(0, part.IndexOf('='))]);
            }

            return different.Count == 0 ? null : "Checking afresh; changed since the last check that passed: " + string.Join(", ", different) + ".";
        }

        /// <summary>Notes that this plan, as the check has left it, passed. Never throws; nothing is lost if it cannot be written.</summary>
        internal static void Write(string passDir, ShaderOverride.Plan plan, string where)
        {
            try
            {
                if (plan.Parts == null || plan.Fingerprint != NameOf(plan.Parts) || NotKnown(plan.Parts) != null)
                    return;

                var sb = new StringBuilder();
                sb.Append(Head).Append('\n').Append(plan.Fingerprint).Append('\n');
                foreach (string part in plan.Parts)
                    sb.Append("part ").Append(part).Append('\n');
                foreach (KeyValuePair<string, string> file in plan.Files)
                    sb.Append("kept ").Append(file.Key).Append('\n');
                sb.Append("when ").Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)).Append(" UTC, ").Append(where).Append('\n');
                sb.Append("end\n");

                Directory.CreateDirectory(passDir);
                string path = Path.Combine(passDir, plan.Fingerprint + ".pass");
                string spare = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
                File.WriteAllText(spare, sb.ToString());
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                    File.Move(spare, path);
                }
                catch
                {
                    File.Delete(spare);
                }

                // Only the newest few are kept.
                FileInfo[] all = new DirectoryInfo(passDir).GetFiles("*.pass");
                Array.Sort(all, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (int i = KeptRecords; i < all.Length; i++)
                    all[i].Delete();
            }
            catch
            {
            }
        }

        /// <summary>Takes a pass back: the game's own shaders did not build with that set after all. `fingerprint` may carry ShaderInstaller's suffix.</summary>
        internal static void Void(string liveDir, string fingerprint)
        {
            try
            {
                if (string.IsNullOrEmpty(fingerprint))
                    return;
                int cut = fingerprint.IndexOf('/');
                string path = Path.Combine(FolderFor(liveDir), (cut < 0 ? fingerprint : fingerprint.Substring(0, cut)) + ".pass");
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
