using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;

namespace WeatherSurfaces
{
    /// <summary>
    /// Builds the shader override folder: a patched copy of the game's PixelUtilsMaterials.hlsli
    /// plus the overlay include. The game's shader files are only read, never written.
    ///
    /// A shader that fails to compile inside the game throws and takes the game down, so the
    /// override is compiled here first, against the same material shaders the game will build,
    /// and only copied to the live folder when every variant passes.
    ///
    /// This class deliberately uses no game types so it can also be run outside the game
    /// (see tools/check.ps1).
    /// </summary>
    internal static class ShaderOverride
    {
        public const string TargetRelativePath = @"Geometry\Materials\PixelUtilsMaterials.hlsli";
        public const string OverlayRelativePath = @"WeatherSurfaces\Overlay.hlsli";

        /// <summary>The file every terrain material builds its output in.</summary>
        public const string TerrainRelativePath = @"Geometry\TriplanarSampling.hlsli";

        /// <summary>The file every transparent material hands its finished colour to. Glass panes are hooked here.</summary>
        public const string GlassRelativePath = @"Transparent\OIT\Globals.hlsli";

        /// <summary>Define the plugin adds when the game compiles the glass material (see ShaderMemo).</summary>
        public const string GlassMacro = "WS_GLASS";

        private const string InternalCall = "FeedOutputInternal(pixel, output, cm, extras);";
        private const string IncludeAnchor = "void FeedOutputBuildTangent(";
        private const string TerrainFunction = "void FeedOutputTriplanar(";
        private const string TerrainLastLine = "output.base_color = ColorShift(output.base_color, pixel.custom.color_shift, colorMask);";
        private const string GlassOutputDefine = "#define TransparentColorOutput WeightedOITCendos";
        private const string MarkerFile = "validated.sha1";

        private struct Variant
        {
            public string File;
            public string[] Macros; // "NAME" or "NAME=VALUE"

            public Variant(string file, params string[] macros)
            {
                File = file;
                Macros = macros;
            }

            public override string ToString()
            {
                return File + " [" + string.Join("; ", Macros) + "]";
            }
        }

        // Representative pixel-shader builds of every material that includes the patched file.
        private static readonly Variant[] Variants =
        {
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "METALNESS_COLORABLE", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "BUILD_TANGENT_IN_PIXEL"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "USE_TEXTURE_INDICES"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "STATIC_DECAL", "USE_COLORMETAL_TEXTURE", "USE_NORMALGLOSS_TEXTURE", "USE_EXTENSIONS_TEXTURE", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=2", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=3"),
            new Variant(@"Geometry\Materials\AlphaMasked\Pixel.hlsl", "RENDERING_PASS=0", "ALPHA_MASKED", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\AlphaMaskedArray\Pixel.hlsl", "RENDERING_PASS=0", "ALPHA_MASKED", "USE_TEXTURE_INDICES"),
            new Variant(@"Geometry\Materials\Glass\Pixel.hlsl", "RENDERING_PASS=5", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            // Glass panes with the plugin's define (hooked), and the other transparent materials (must be untouched).
            new Variant(@"Geometry\Materials\Glass\Pixel.hlsl", "RENDERING_PASS=5", "WS_GLASS", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Glass\Pixel.hlsl", "RENDERING_PASS=5", "WS_GLASS"),
            new Variant(@"Geometry\Materials\Holo\Pixel.hlsl", "RENDERING_PASS=5", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Shield\Pixel.hlsl", "RENDERING_PASS=5", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Transparent\Billboards.hlsl"),
            new Variant(@"Decals\Decals.hlsl"),
            // Characters (old pipeline, skinned) and terrain.
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "USE_SKINNING"),
            new Variant(@"Geometry\Materials\TriplanarSingle\Pixel.hlsl", "RENDERING_PASS=0", "USE_VOXEL_DATA", "USE_VOXEL_MORPHING"),
            new Variant(@"Geometry\Materials\TriplanarSingle\Pixel.hlsl", "RENDERING_PASS=0", "USE_VOXEL_DATA"),
            new Variant(@"Geometry\Materials\TriplanarMulti\Pixel.hlsl", "RENDERING_PASS=0", "USE_VOXEL_DATA", "USE_VOXEL_MORPHING"),
            new Variant(@"Geometry\Materials\TriplanarMulti\Pixel.hlsl", "RENDERING_PASS=0", "USE_VOXEL_DATA"),
            new Variant(@"Geometry\Materials\TriplanarDebris\Pixel.hlsl", "RENDERING_PASS=0"),
            new Variant(@"Geometry\Materials\TriplanarSingle\Pixel.hlsl", "RENDERING_PASS=1", "DEPTH_ONLY", "USE_VOXEL_DATA", "USE_VOXEL_MORPHING"),
            new Variant(@"Geometry\Materials\TriplanarSingle\Pixel.hlsl", "RENDERING_PASS=2", "USE_VOXEL_DATA", "USE_VOXEL_MORPHING"),
        };

        /// <summary>The files an override consists of, and whether the live folder already holds exactly these, validated.</summary>
        internal sealed class Plan
        {
            public readonly List<KeyValuePair<string, string>> Files = new List<KeyValuePair<string, string>>();
            public string Fingerprint;
            public bool AlreadyLive;
        }

        /// <summary>True when the last successful <see cref="Build"/> wrote new files, false when the live folder was already current.</summary>
        public static bool LastBuildChanged { get; private set; }

        /// <summary>
        /// Generates, validates and publishes the override into <paramref name="liveDir"/>, all in one go.
        /// On failure the live folder is left exactly as it was. Slow (terrain shaders take seconds each to
        /// compile), so inside the game the three steps are run separately: see ShaderInstaller.
        /// </summary>
        public static bool Build(string vanillaShadersDir, string liveDir, string overlaySource, out string log)
        {
            LastBuildChanged = false;

            Plan plan = Prepare(vanillaShadersDir, liveDir, overlaySource, out log);
            if (plan == null)
                return false;

            if (plan.AlreadyLive)
            {
                log = "Override already validated; nothing to do.";
                return true;
            }

            if (!Validate(vanillaShadersDir, liveDir, plan, out log))
                return false;

            Publish(liveDir, plan);
            LastBuildChanged = true;
            return true;
        }

        /// <summary>Step 1, quick: patches the game files in memory and checks whether the live folder is already current. Null on failure.</summary>
        internal static Plan Prepare(string vanillaShadersDir, string liveDir, string overlaySource, out string log)
        {
            try
            {
                string targetPath = Path.Combine(vanillaShadersDir, TargetRelativePath);
                string terrainPath = Path.Combine(vanillaShadersDir, TerrainRelativePath);
                string glassPath = Path.Combine(vanillaShadersDir, GlassRelativePath);
                foreach (string required in new[] { targetPath, terrainPath, glassPath })
                {
                    if (!File.Exists(required))
                    {
                        log = "Game shader not found: " + required;
                        return null;
                    }
                }

                string patched = Patch(File.ReadAllText(targetPath), out string patchError);
                if (patched == null)
                {
                    log = "Could not patch " + TargetRelativePath + ": " + patchError;
                    return null;
                }

                string patchedTerrain = PatchTerrain(File.ReadAllText(terrainPath), out patchError);
                if (patchedTerrain == null)
                {
                    log = "Could not patch " + TerrainRelativePath + ": " + patchError;
                    return null;
                }

                string patchedGlass = PatchGlass(File.ReadAllText(glassPath), out patchError);
                if (patchedGlass == null)
                {
                    log = "Could not patch " + GlassRelativePath + ": " + patchError;
                    return null;
                }

                // Every file the override supplies: the three patched game files and the overlay itself.
                var plan = new Plan();
                plan.Files.Add(new KeyValuePair<string, string>(TargetRelativePath, patched));
                plan.Files.Add(new KeyValuePair<string, string>(TerrainRelativePath, patchedTerrain));
                plan.Files.Add(new KeyValuePair<string, string>(GlassRelativePath, patchedGlass));
                plan.Files.Add(new KeyValuePair<string, string>(OverlayRelativePath, overlaySource));
                plan.Fingerprint = Fingerprint(vanillaShadersDir, plan.Files);
                plan.AlreadyLive = IsLiveCurrent(liveDir, plan.Files, plan.Fingerprint);

                log = null;
                return plan;
            }
            catch (Exception ex)
            {
                log = "Override could not be prepared: " + ex;
                return null;
            }
        }

        /// <summary>
        /// Step 2, slow, safe to run on a background thread: compiles the game's material shaders against the
        /// planned files in a scratch folder. Touches nothing the game reads.
        /// </summary>
        internal static bool Validate(string vanillaShadersDir, string liveDir, Plan plan, out string log)
        {
            var sb = new StringBuilder();
            var timings = new StringBuilder();
            string stagingDir = liveDir.TrimEnd('\\', '/') + ".staging-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            try
            {
                ResetDirectory(stagingDir);
                foreach (KeyValuePair<string, string> file in plan.Files)
                    WriteFile(Path.Combine(stagingDir, file.Key), file.Value);

                var total = System.Diagnostics.Stopwatch.StartNew();
                int checkedCount = 0;
                foreach (Variant variant in Variants)
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    if (!TryCompile(vanillaShadersDir, stagingDir, variant, out string error))
                    {
                        // A macro combination the unmodified game cannot build either is not a real variant.
                        if (!TryCompile(vanillaShadersDir, null, variant, out _))
                        {
                            sb.AppendLine("skipped (not a valid vanilla combination): " + variant);
                            continue;
                        }

                        sb.AppendLine("FAILED: " + variant);
                        sb.AppendLine(error);
                        log = sb.ToString();
                        return false;
                    }

                    timings.AppendLine("  " + timer.ElapsedMilliseconds + " ms: " + variant);
                    checkedCount++;
                }

                if (checkedCount == 0)
                {
                    sb.AppendLine("No shader variant could be compiled, so the override was not validated.");
                    log = sb.ToString();
                    return false;
                }

                sb.AppendLine("Override validated against " + checkedCount + " shader variants in " + (total.ElapsedMilliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s.");
                sb.Append(timings);
                log = sb.ToString();
                return true;
            }
            catch (Exception ex)
            {
                sb.AppendLine("Override validation threw: " + ex);
                log = sb.ToString();
                return false;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(stagingDir))
                        Directory.Delete(stagingDir, true);
                }
                catch
                {
                    // A leftover scratch folder is harmless.
                }
            }
        }

        /// <summary>Step 3, quick: writes a validated plan into the folder the game compiles from.</summary>
        internal static void Publish(string liveDir, Plan plan)
        {
            foreach (KeyValuePair<string, string> file in plan.Files)
                WriteFile(Path.Combine(liveDir, file.Key), file.Value);
            WriteFile(Path.Combine(liveDir, MarkerFile), plan.Fingerprint);
        }

        /// <summary>Inserts the overlay include and the two overlay calls. Returns null if the file is not as expected.</summary>
        public static string Patch(string source, out string error)
        {
            error = null;

            if (source.Contains("WS_ApplyOverlay"))
            {
                error = "the file already references the overlay";
                return null;
            }

            int calls = CountOccurrences(source, InternalCall);
            if (calls != 2)
            {
                error = "expected 2 calls to FeedOutputInternal, found " + calls;
                return null;
            }

            if (CountOccurrences(source, IncludeAnchor) != 1)
            {
                error = "expected exactly one FeedOutputBuildTangent definition";
                return null;
            }

            source = source.Replace(InternalCall, InternalCall + "\r\n    WS_ApplyOverlay(pixel, output, normal);");
            source = source.Insert(source.IndexOf(IncludeAnchor, StringComparison.Ordinal), "#include <WeatherSurfaces/Overlay.hlsli>\r\n\r\n");

            return "// Generated by the Weather Surfaces plugin from the game's own file. Do not edit; it is rebuilt on load.\r\n" + source;
        }

        /// <summary>Adds the terrain overlay call at the end of FeedOutputTriplanar. Returns null if the file is not as expected.</summary>
        public static string PatchTerrain(string source, out string error)
        {
            error = null;

            if (source.Contains("WS_ApplyTerrain"))
            {
                error = "the file already references the overlay";
                return null;
            }

            if (CountOccurrences(source, TerrainFunction) != 1)
            {
                error = "expected exactly one FeedOutputTriplanar definition";
                return null;
            }

            if (CountOccurrences(source, TerrainLastLine) != 1)
            {
                error = "the end of FeedOutputTriplanar is not as expected";
                return null;
            }

            // The terrain normal is in the terrain object's own frame; the same matrix the game
            // uses for its shading normal turns it to world.
            source = source.Replace(TerrainLastLine, TerrainLastLine
                + "\r\n\r\n    WS_ApplyTerrain(pixel, output, normalize(mul(triplanarInput.N, pixel.custom.world_matrix)));");
            source = source.Insert(source.IndexOf(TerrainFunction, StringComparison.Ordinal), "#include <WeatherSurfaces/Overlay.hlsli>\r\n\r\n");

            return "// Generated by the Weather Surfaces plugin from the game's own file. Do not edit; it is rebuilt on load.\r\n" + source;
        }

        /// <summary>
        /// Wraps the transparent pass's final output call so a glass pane's colour passes through the overlay
        /// first. Only the glass material in the transparent geometry pass is touched: billboards, particles,
        /// decals and the other transparent materials include this file too and are left exactly as they were.
        /// Returns null if the file is not as expected.
        /// </summary>
        public static string PatchGlass(string source, out string error)
        {
            error = null;

            if (source.Contains("WS_ApplyGlass"))
            {
                error = "the file already references the overlay";
                return null;
            }

            if (CountOccurrences(source, GlassOutputDefine) != 1 || !source.Contains("void WeightedOITCendos(float4 color, float linearZ, float z, float weightFactor, out float4 accumTarget, out float4 coverageTarget)"))
            {
                error = "the transparent output function is not as expected";
                return null;
            }

            // The pass calls TransparentColorOutput(resultColor, depth, z, weight, accum, coverage) with `pixel`
            // in scope. Redefining that name as a macro lets the pane's colour be adjusted on its way through.
            string addition =
                "\r\n\r\n// --- Weather Surfaces: glass panes ---\r\n"
                + "#if defined(" + GlassMacro + ") && defined(RENDERING_PASS) && (RENDERING_PASS == 5) && defined(OIT) && !defined(DEBUG_UNIFORM_ACCUM) && !defined(DEPTH_ONLY)\r\n"
                + "#define WS_GLASS_PART\r\n"
                + "#include <WeatherSurfaces/Overlay.hlsli>\r\n"
                + "#undef TransparentColorOutput\r\n"
                + "#define TransparentColorOutput(wsColorIn, wsLinearZ, wsZ, wsWeight, wsAccum, wsCoverage) \\\r\n"
                + "    { float4 wsColor = wsColorIn; float wsBoost; WS_ApplyGlass(pixel, wsColor, wsBoost); WeightedOITCendos(wsColor, wsLinearZ, wsZ, (wsWeight) * wsBoost, wsAccum, wsCoverage); }\r\n"
                + "#endif\r\n";

            return "// Generated by the Weather Surfaces plugin from the game's own file. Do not edit; it is rebuilt on load.\r\n" + source + addition;
        }

        private static bool TryCompile(string vanillaDir, string overrideDir, Variant variant, out string error)
        {
            string path = Path.Combine(vanillaDir, variant.File);
            if (!File.Exists(path))
            {
                error = "missing file " + path;
                return false;
            }

            var macros = new ShaderMacro[variant.Macros.Length];
            for (int i = 0; i < macros.Length; i++)
            {
                string[] parts = variant.Macros[i].Split(new[] { '=' }, 2);
                macros[i] = new ShaderMacro(parts[0], parts.Length > 1 ? parts[1] : null);
            }

            try
            {
                using (var include = new IncludeHandler(path, overrideDir, vanillaDir))
                using (CompilationResult result = ShaderBytecode.Compile(File.ReadAllText(path), "__pixel_shader", "ps_5_0", ShaderFlags.None, EffectFlags.None, macros, include, path))
                {
                    if (result == null || result.HasErrors || result.Bytecode == null)
                    {
                        error = result?.Message ?? "compiler returned no bytecode";
                        return false;
                    }

                    error = null;
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Compiles one block shader against an override folder and lists where the named constant
        /// buffer's members ended up, as "name offset size" lines, the buffer's total size first.
        /// Used by tools/check.ps1 to prove the C# side writes what the shader reads.
        /// </summary>
        public static string DescribeConstants(string vanillaDir, string overrideDir, string bufferName)
        {
            return Describe(vanillaDir, overrideDir, bufferName, Variants[0]);
        }

        /// <summary>The same for the hooked glass material. An empty result means the glass hook is not reaching the shader.</summary>
        public static string DescribeGlass(string vanillaDir, string overrideDir, string bufferName)
        {
            return Describe(vanillaDir, overrideDir, bufferName,
                new Variant(@"Geometry\Materials\Glass\Pixel.hlsl", "RENDERING_PASS=5", GlassMacro, "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"));
        }

        private static string Describe(string vanillaDir, string overrideDir, string bufferName, Variant variant)
        {
            string path = Path.Combine(vanillaDir, variant.File);

            var macros = new ShaderMacro[variant.Macros.Length];
            for (int i = 0; i < macros.Length; i++)
            {
                string[] parts = variant.Macros[i].Split(new[] { '=' }, 2);
                macros[i] = new ShaderMacro(parts[0], parts.Length > 1 ? parts[1] : null);
            }

            var sb = new StringBuilder();
            using (var include = new IncludeHandler(path, overrideDir, vanillaDir))
            using (CompilationResult result = ShaderBytecode.Compile(File.ReadAllText(path), "__pixel_shader", "ps_5_0", ShaderFlags.None, EffectFlags.None, macros, include, path))
            using (var reflection = new ShaderReflection(result.Bytecode))
            {
                for (int i = 0; i < reflection.Description.ConstantBuffers; i++)
                {
                    ConstantBuffer buffer = reflection.GetConstantBuffer(i);
                    if (buffer.Description.Name != bufferName)
                        continue;

                    sb.AppendLine("total 0 " + buffer.Description.Size);
                    for (int v = 0; v < buffer.Description.VariableCount; v++)
                    {
                        ShaderVariableDescription variable = buffer.GetVariable(v).Description;
                        sb.AppendLine(variable.Name + " " + variable.StartOffset + " " + variable.Size);
                    }
                }

                for (int i = 0; i < reflection.Description.BoundResources; i++)
                {
                    InputBindingDescription binding = reflection.GetResourceBindingDescription(i);
                    if (binding.Name == bufferName || binding.Name == "WS_SealedMap")
                        sb.AppendLine("slot:" + binding.Name + " " + binding.BindPoint + " 0");
                }
            }

            return sb.ToString();
        }

        private static bool IsLiveCurrent(string liveDir, List<KeyValuePair<string, string>> files, string fingerprint)
        {
            try
            {
                string marker = Path.Combine(liveDir, MarkerFile);
                if (!File.Exists(marker) || File.ReadAllText(marker) != fingerprint)
                    return false;

                foreach (KeyValuePair<string, string> file in files)
                {
                    string path = Path.Combine(liveDir, file.Key);
                    if (!File.Exists(path) || File.ReadAllText(path) != file.Value)
                        return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        // Covers our files and the game headers the overlay relies on, so a game update
        // that changes any of them forces a fresh validation.
        private static string Fingerprint(string vanillaDir, List<KeyValuePair<string, string>> files)
        {
            var sb = new StringBuilder();

            // Bump this when the plugin's CODE changes what the game's shaders compile to (for example the
            // define it adds for glass) without any shader file changing. A new fingerprint makes the next
            // load check the override again, refill the shader cache and reload the game's shaders, which
            // is the only way already-compiled shaders pick the change up.
            sb.Append("hooks:2").Append('\0');

            foreach (KeyValuePair<string, string> file in files)
                sb.Append(file.Key).Append('\0').Append(file.Value).Append('\0');

            foreach (string dependency in new[] { "Frame.hlsli", @"Geometry\PixelTemplateBase.hlsli", "Common.hlsli", @"Math\Math.hlsli" })
            {
                string path = Path.Combine(vanillaDir, dependency);
                sb.Append(File.Exists(path) ? File.ReadAllText(path) : "<missing>").Append('\0');
            }

            foreach (Variant variant in Variants)
                sb.Append(variant).Append('\0');

            using (SHA1 sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()))).Replace("-", "");
        }

        private static int CountOccurrences(string text, string value)
        {
            int count = 0;
            for (int i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
                count++;
            return count;
        }

        private static void ResetDirectory(string dir)
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
        }

        private static void WriteFile(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
        }

        /// <summary>Resolves includes the way the game does: beside the including file, then override folder, then game folder.</summary>
        private sealed class IncludeHandler : Include
        {
            private readonly string _baseDir;
            private readonly List<string> _roots = new List<string>();

            public IncludeHandler(string filePath, string overrideDir, string vanillaDir)
            {
                _baseDir = Path.GetDirectoryName(filePath);
                if (overrideDir != null)
                    _roots.Add(overrideDir);
                _roots.Add(vanillaDir);
            }

            public IDisposable Shadow { get; set; }

            public Stream Open(IncludeType type, string fileName, Stream parentStream)
            {
                if (type == IncludeType.Local)
                {
                    // As in the game: a quoted include is only ever looked for beside the file that includes it.
                    string dir = parentStream is FileStream parent ? Path.GetDirectoryName(parent.Name) : _baseDir;
                    string local = Path.Combine(dir, fileName);
                    if (File.Exists(local))
                        return new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);

                    throw new FileNotFoundException("Include not found: " + local);
                }

                foreach (string root in _roots)
                {
                    string candidate = Path.Combine(root, fileName);
                    if (File.Exists(candidate))
                        return new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
                }

                throw new FileNotFoundException("Include not found: " + fileName);
            }

            public void Close(Stream stream)
            {
                stream.Dispose();
            }

            public void Dispose()
            {
            }
        }
    }
}
