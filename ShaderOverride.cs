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
    internal static partial class ShaderOverride
    {
        public const string TargetRelativePath = @"Geometry\Materials\PixelUtilsMaterials.hlsli";
        public const string OverlayRelativePath = @"WeatherSurfaces\Overlay.hlsli";

        /// <summary>The file every terrain material builds its output in.</summary>
        public const string TerrainRelativePath = @"Geometry\TriplanarSampling.hlsli";

        /// <summary>The file every transparent material hands its finished colour to. Glass panes are hooked here.</summary>
        public const string GlassRelativePath = @"Transparent\OIT\Globals.hlsli";

        /// <summary>Define the plugin adds when the game compiles the glass material (see ShaderMemo).</summary>
        public const string GlassMacro = "WS_GLASS";

        // The grass. The game's grass shader (Foliage\GrassFoliage.hlsli) leans each blade by the
        // wind, times an even ripple. It includes that file by a quoted name, which is only ever
        // looked for beside the file including it, so it cannot be replaced from here. What can
        // be is Random.hlsli, which the grass shader includes first, by the other kind of name:
        // the copy here adds the gust pattern (the same as Gusts.cs) and gives the one call the
        // grass makes for its ripple a new meaning, so that what comes back is the gust at that
        // blade, with a little of the old ripple left on it as flutter.
        public const string RandomRelativePath = "Random.hlsli";

        // The light of the sky. The game lights every surface, besides its sun, with one light
        // from all round, taken from a blurred picture of its own background of stars
        // (Lighting\EnvAmbient.hlsli, AmbientDiffuse). The copy here adds to that the light of
        // the sky as this plugin draws it (Sky.cs, PSGather: a small picture of the light falling
        // on a surface facing each way), when the plugin has put one in SkyLightSlot; with none
        // there it reads nothing and the game's own light is all there is, as before.
        public const string AmbientRelativePath = @"Lighting\EnvAmbient.hlsli";
        public const int SkyLightSlot = 110;     // (46 and 47 were used: the game puts textures of its own there in some of its passes, and those passes drew with ours)
        public const int SkySeenSlot = 111;
        public const int SkyShownSlot = 112;
        public const int ShownFromSlot = 7;     // (constants: where that picture was seen from, Mirror.cs. The game's own b7 is for its forward passes alone.)
        public const int SkyRoomsSlot = 113;     // (109: the small copy of the finished picture, RingMirror.cs)
        internal const string LightingShader = @"Lighting\LightDir.hlsl";
        private const string AmbientFunction = "float3 AmbientDiffuse(float3 N, float farFactor)";

        // The game's main lighting shader (Lighting\LightDir.hlsl, which lights every solid surface)
        // does not take EnvAmbient.hlsli from here: it asks for it, by way of Light.hlsli, by the
        // kind of name that is only ever looked for beside the file asking, and so always gets the
        // game's own. (The copy above is still what glass, particles and the like get.) What it does
        // take from here is Postprocess\PostprocessBase.hlsli, which it includes afterwards. So the
        // copy of that adds the same light there: where the game's own EnvAmbient.hlsli has been
        // read and ours has not, the call the lighting makes for its light from all round is given a
        // new meaning, the game's answer with the sky's light put in.
        public const string PostBaseRelativePath = @"Postprocess\PostprocessBase.hlsli";
        // The game's shadow maps are drawn towards a planet or a moon in the sky at night (MoonShadow.cs). Glass, smoke, billboards,
        // decals and the mirror picture ask them for the sun's shadow through this file, and would take the moon's light for the sun's:
        // a lit billboard is as bright as by day wherever it is told there is no shadow. The maps carry a mark then, the highest bit of
        // ValidCascades taken off, and the copy here answers that the sun does not get there. (The game sets that bit and never reads it.
        // The shader that makes the sun's shadow on solid things, Shadows.hlsl, asks for this file by the kind of name that cannot be
        // replaced, and goes on reading the maps as they are; MoonShadow writes over what it makes.)
        public const string CsmRelativePath = @"Shadows\Csm.hlsli";
        private static readonly string[] CsmAnswers =
        {
            "float CalculateShadow(float3 world_pos, int filteredCascades)", "float CalculateShadowFast(float3 world_pos)", "float CalculateShadowFastFromCascade(float3 world_pos, int cascadeIndex)",
        };

        /// <summary>The game's Csm.hlsli, whose three answers are "no sun" while the maps are a moon's. Null if the file is not as expected.</summary>
        public static string PatchCsm(string source)
        {
            if (!source.Contains("uint    ValidCascades;") || !source.Contains("int    CascadeCount;"))
                return null;
            foreach (string answer in CsmAnswers)
            {
                int at = source.IndexOf(answer, StringComparison.Ordinal), open = at < 0 ? -1 : source.IndexOf('{', at);
                if (open < 0 || source.IndexOf(answer, at + 1, StringComparison.Ordinal) >= 0)
                    return null;
                source = source.Insert(open + 1, "\r\n    if (csm_.CascadeCount > 0 && (csm_.ValidCascades >> 31) == 0)\r\n        return 0;     // (Weather Surfaces: these maps are a moon's, and the sun is down)");
            }

            return "// Generated by the Weather Surfaces plugin from the game's own file. Do not edit; it is rebuilt on load.\r\n" + source;
        }

        /// <summary>The game's PostprocessBase.hlsli with the sky's light added for the lighting shader that includes it.</summary>
        public static string PatchPostBase(string source, bool markTerrain)
        {
            string defines = markTerrain ? "#define WS_PLANET_TERRAIN" : "";
            return source.TrimEnd() + "\r\n\r\n" + ShaderText.Get("SurfaceSky.hlsli", defines).Replace("\n", "\r\n");
        }

        /// <summary>Keep engine ambient lighting in passes without the surface probe. Return null for an unexpected include.</summary>
        public static string PatchAmbient(string source)
        {
            // The copy lives in the override directory and needs a shader-root include for Brdf.hlsli.
            source = source.Replace("#include \"Brdf.hlsli\"", "#include <Lighting/Brdf.hlsli>");
            int at = source.IndexOf(AmbientFunction, StringComparison.Ordinal);
            if (at < 0 || source.IndexOf(AmbientFunction, at + 1, StringComparison.Ordinal) >= 0)
                return null;

            int flip = source.IndexOf("N.x = -N.x;", at, StringComparison.Ordinal);
            int back = source.IndexOf("return skybox;", at, StringComparison.Ordinal);
            if (flip < 0 || back < flip || back - at > 400)
                return null;

            // LightDir includes the original EnvAmbient by a relative path and receives SurfaceSky through PostprocessBase.
            // Billboards, glass and particles use this copy. The guard keeps them from sampling unbound textures.
            return source.Substring(0, at)
                + "// Weather Surfaces keeps engine ambient light for this pass.\r\n"
                + "#define WS_SKYLIGHT_H__\r\n"
                + source.Substring(at);
        }
        internal const string GrassShader = @"Foliage\Foliage.hlsl";
        internal const string GrassMacro = "WS_GRASS_PIXEL";
        private static readonly string GrassBlock = @"
// ---- Weather Surfaces: gusts in the grass --------------------------------------------------------
#include <Math/Math.hlsli>
#ifndef WS_GUSTS_H
#define WS_GUSTS_H

" + ShaderText.Get("Gusts.hlsli") + ShaderText.Get("GustsSmall.hlsli") + @"
// What the grass multiplies the wind by at one blade (as four numbers, of which it takes the mean).
// `local` is where the blade is in its patch of ground, `rows` that patch's place in the world from
// the camera, `camera` the camera's own place (brought into 256 m) and `gone` what to take off the sum
// of those to get the blade's place in the gusty air (Gusts.DriftFor; the pattern repeats over 4096 m), `strength` how gusty it is, `ripple` what the game's own ripple was fed;
// `small`, `wind` and `up` are for the smallest gusts (GustsSmall.hlsli): small.w is nought where there are none.
float4 WsGrassWaves(float3 local, float4 row0, float4 row1, float4 row2, float3 camera, float3 gone, float strength, float4 small, float3 wind, float3 up, float4 ripple)
{
    // (If the patch's place is not to be had at this stage of drawing, the blade's place in its patch has to do.)
    float3 world = any(row0.xyz) ? float3(dot(row0, float4(local, 1)), dot(row1, float4(local, 1)), dot(row2, float4(local, 1))) : local;
    float3 at = world + camera - gone;
    float blows;
    [branch] if (small.w > 0.0)
    {
        // (A blade that is told its place only in its patch has the larger gusts alone: where the camera is from it is not known.)
        float broad = WsGustFast(at / 128.0, 32u), middling = WsGustFast(at / 32.0, 128u), signal = clamp((0.6 * broad + 0.4 * middling - 0.5) * 3.0, -1.0, 1.0);
        if (any(row0.xyz))
            signal = WsGustRide(signal, WsGustPocket(world, small.xyz, wind, up), small.w);
        blows = max(1.0 + strength * signal, 0.1);
    }
    else
        blows = WsWindScale(at, strength);
    float4 flutter = abs(frac(ripple + 0.5) * 2.0 - 1.0);
    flutter = flutter * flutter * (3.0 - 2.0 * flutter);
    return blows * (0.7 + 0.3 * flutter);
}

#ifndef ROCK_FOLIAGE
#define smooth_triangle_wave(ripple) WsGrassWaves(position, object_.matrix_row0, object_.matrix_row1, object_.matrix_row2, float3(frame_.Screen.__pad0, frame_.Screen.__pad1, frame_.Screen.__pad2), frame_.Light.__pad0, frame_.Post.Res1, float4(frame_.Light.SunDiscColor2, frame_.Light._pad1), float3(frame_.Voxels.__pad1, frame_.Voxels.__pad2, frame_.Voxels.__pad3), float3(frame_.Environment.__pad0, frame_.Environment.__pad1, frame_.Foliage.__pad), ripple)
#endif

#endif
";

        /// <summary>The game's Random.hlsli with the gusts for the grass added after it.</summary>
        public static string PatchRandom(string source)
        {
            return source.TrimEnd() + "\r\n" + GrassBlock;
        }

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

        // Everything that reads the shadow maps through Csm.hlsli and is not among the materials below: file, entry, kind, and a define.
        private static readonly string[][] CsmReaders =
        {
            new[] { @"Transparent\Billboards.hlsl", "__vertex_shader", "vs_5_0", "LIT_PARTICLE" },
            new[] { @"Transparent\Billboards.hlsl", "__pixel_shader", "ps_5_0", "LIT_PARTICLE" },
            new[] { @"Transparent\GPUParticles\Emit.hlsl", "__compute_shader", "cs_5_0" },
            new[] { @"Transparent\GPUParticles\Simulation.hlsl", "__compute_shader", "cs_5_0" },
            new[] { @"Transparent\GPUParticles\Render.hlsl", "__vertex_shader", "vs_5_0" },
            new[] { @"Transparent\GPUParticles\Render.hlsl", "__pixel_shader", "ps_5_0" },
            new[] { @"Decals\Decals.hlsl", "__pixel_shader", "ps_5_0" },
            new[] { LightingShader, "__pixel_shader", "ps_5_0" },
        };

        // Representative pixel-shader builds of every material that includes the patched file.
        private static readonly Variant[] Variants =
        {
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "METALNESS_COLORABLE", "USE_SIMPLE_INSTANCING", "USE_SIMPLE_INSTANCING_COLORING"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "BUILD_TANGENT_IN_PIXEL"),
            new Variant(@"Geometry\Materials\Standard\Pixel.hlsl", "RENDERING_PASS=0", "USE_GENERIC_INSTANCING", "DISTANCE_FADE"),
            new Variant(@"Geometry\Materials\AlphaMasked\Pixel.hlsl", "RENDERING_PASS=0", "USE_GENERIC_INSTANCING", "DISTANCE_FADE", "ALPHA_MASKED"),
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

            /// <summary>What the fingerprint is made from, part by part (ShaderPass.Parts).</summary>
            public string[] Parts;

            /// <summary>True when this very set passed the check before and was not compiled again (ShaderPass.TryUse).</summary>
            public bool CheckedBefore;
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
                // (What the overlay takes from files of the plugin's own, the shadow of what falls, is put into it: the game's compiler knows nothing of them.)
                overlaySource = ShaderText.Whole(overlaySource);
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

                bool markTerrain = CanMarkTerrain(vanillaShadersDir);
                if (markTerrain)
                {
                    patched += MarkFoliage;
                    patched += WetKept.Output;
                }
                string patchedTerrain = PatchTerrain(File.ReadAllText(terrainPath), markTerrain, out patchError);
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
                string ambientPath = Path.Combine(vanillaShadersDir, AmbientRelativePath);
                if (File.Exists(ambientPath) && File.Exists(Path.Combine(vanillaShadersDir, LightingShader)))
                {
                    string ambient = PatchAmbient(File.ReadAllText(ambientPath));
                    string postBase = Path.Combine(vanillaShadersDir, PostBaseRelativePath);
                    if (ambient != null && File.Exists(postBase))
                    {
                        plan.Files.Add(new KeyValuePair<string, string>(AmbientRelativePath, ambient));
                        plan.Files.Add(new KeyValuePair<string, string>(PostBaseRelativePath, PatchPostBase(File.ReadAllText(postBase), markTerrain)));
                    }
                }

                string csmPath = Path.Combine(vanillaShadersDir, CsmRelativePath), csm = File.Exists(csmPath) ? PatchCsm(File.ReadAllText(csmPath)) : null;
                if (csm != null)
                    plan.Files.Add(new KeyValuePair<string, string>(CsmRelativePath, csm));

                string randomPath = Path.Combine(vanillaShadersDir, RandomRelativePath);
                if (File.Exists(randomPath) && File.Exists(Path.Combine(vanillaShadersDir, GrassShader)))
                {
                    string random = PatchRandom(File.ReadAllText(randomPath));
                    if (markTerrain)
                        random += MarkGrass;
                    plan.Files.Add(new KeyValuePair<string, string>(RandomRelativePath, random));
                }
                plan.Files.Add(new KeyValuePair<string, string>(TargetRelativePath, patched));
                plan.Files.Add(new KeyValuePair<string, string>(TerrainRelativePath, patchedTerrain));
                plan.Files.Add(new KeyValuePair<string, string>(GlassRelativePath, patchedGlass));
                plan.Files.Add(new KeyValuePair<string, string>(OverlayRelativePath, overlaySource));
                plan.Parts = FingerprintParts(vanillaShadersDir, liveDir, plan.Files);
                plan.Fingerprint = ShaderPass.NameOf(plan.Parts);
                // (If the game's own shader files could not all be read, the name says nothing about them, and nothing is taken as current.)
                plan.AlreadyLive = !Array.Exists(plan.Parts, part => part.StartsWith("game=unknown", StringComparison.Ordinal)) && IsLiveCurrent(liveDir, plan.Files, plan.Fingerprint);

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
        // How far the check below has got, for the notice on the screen (ShaderNotice.cs).
        internal static volatile int CheckDone, CheckTotal;

        internal static bool Validate(string vanillaShadersDir, string liveDir, Plan plan, out string log)
        {
            CheckDone = 0;
            CheckTotal = Variants.Length;
            var sb = new StringBuilder();
            var timings = new StringBuilder();
            string stagingDir = liveDir.TrimEnd('\\', '/') + ".staging-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            try
            {
                ResetDirectory(stagingDir);
                foreach (KeyValuePair<string, string> file in plan.Files)
                    WriteFile(Path.Combine(stagingDir, file.Key), file.Value);

                // Every build the check will ask for is begun now, several at a time (ShaderOverride.Ahead.cs); below they are taken as they were before.
                _current = Ahead.Start(vanillaShadersDir, stagingDir, plan);

                var total = System.Diagnostics.Stopwatch.StartNew();
                int checkedCount = 0;
                foreach (Variant variant in Variants)
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    if (!TryCompile(vanillaShadersDir, stagingDir, variant, out string error, out int instructions))
                    {
                        // A macro combination the unmodified game cannot build either is not a real variant.
                        if (!TryCompile(vanillaShadersDir, null, variant, out _, out _))
                        {
                            sb.AppendLine("skipped (not a valid vanilla combination): " + variant);
                            CheckDone++;
                            continue;
                        }

                        sb.AppendLine("FAILED: " + variant);
                        sb.AppendLine(error);
                        log = sb.ToString();
                        return false;
                    }

                    timings.AppendLine("  " + timer.ElapsedMilliseconds + " ms, " + instructions + " instructions: " + variant);
                    checkedCount++;
                    CheckDone++;
                }

                // The grass, which is drawn by a shader of another kind. If it will not build with
                // the gusts in it (and does without), the gusts are left out and the rest goes ahead.
                int grassAt = plan.Files.FindIndex(file => file.Key == RandomRelativePath);
                if (grassAt >= 0 && !TryCompileStage(vanillaShadersDir, stagingDir, GrassShader, "__geometry_shader", "gs_5_0", out string grassError))
                {
                    if (TryCompileStage(vanillaShadersDir, null, GrassShader, "__geometry_shader", "gs_5_0", out _))
                    {
                        sb.AppendLine("The grass shader would not build with the gusts in it, so grass keeps the game's own wind:");
                        sb.AppendLine(grassError);
                        plan.Files.RemoveAt(grassAt);
                    }
                    else
                    {
                        sb.AppendLine("The grass shader could not be checked here (" + grassError + "); the gusts are left out of it.");
                        plan.Files.RemoveAt(grassAt);
                    }
                }
                else if (grassAt >= 0)
                {
                    sb.AppendLine("Grass shader builds with the gusts in it.");
                    if (plan.Files[grassAt].Value.EndsWith(MarkGrass, StringComparison.Ordinal))
                    {
                        foreach (var macros in new[] { new[] { GrassMacro }, new[] { GrassMacro, "ROCK_FOLIAGE" } })
                        {
                            if (!TryCompileStage(vanillaShadersDir, stagingDir, GrassShader, "__pixel_shader", "ps_5_0", out grassError, null, macros))
                            {
                                log = sb + "Grass lighting validation failed: " + grassError;
                                return false;
                            }
                        }
                        sb.AppendLine("Grass and rock pixel shaders build with the local sky marker enabled.");
                    }
                }

                // The game's lighting, which is where the light of the sky goes in. The same rule: if it will not build with it, it is left out.
                int ambientAt = plan.Files.FindIndex(file => file.Key == AmbientRelativePath);
                if (ambientAt >= 0)
                {
                    // (In every form the game builds it in: with and without shadows, and by samples when its smoothing of edges asks for that.)
                    string ambientError = null;
                    bool builds = true;
                    var lightTime = System.Diagnostics.Stopwatch.StartNew();
                    foreach (string[] form in LightingForms)
                        builds = builds && TryCompileStage(vanillaShadersDir, stagingDir, LightingShader, "__pixel_shader", "ps_5_0", out ambientError, "WS_SkyLight", form);
                    if (builds)
                    {
                        sb.AppendLine("Lighting shader builds with the sky's light in it, in its " + LightingForms.Length + " forms (" + lightTime.ElapsedMilliseconds + " ms), and reads it.");
                    }
                    else
                    {
                        sb.AppendLine("The lighting shader would not build with the sky's light in it, so surfaces keep the game's own light from all round:");
                        sb.AppendLine(ambientError);
                        plan.Files.RemoveAll(file => file.Key == AmbientRelativePath || file.Key == PostBaseRelativePath);
                    }
                }

                // What asks the shadow maps for the sun (the materials among them were built above, with it): left out if one of these will not build,
                // and the maps are then never drawn towards a moon (MoonShadow.InUse).
                if (plan.Files.Exists(file => file.Key == CsmRelativePath))
                {
                    foreach (string[] one in CsmReaders)
                    {
                        if (TryCompileStage(vanillaShadersDir, stagingDir, one[0], one[1], one[2], out string csmError, null, one.Length > 3 ? new[] { one[3] } : null))
                            continue;
                        if (!TryCompileStage(vanillaShadersDir, null, one[0], one[1], one[2], out _, null, one.Length > 3 ? new[] { one[3] } : null))
                        {
                            sb.AppendLine("skipped (the game's own will not build here either): " + one[0] + " " + one[1]);
                            continue;
                        }

                        sb.AppendLine("The game's shadow reading would not build with our change (" + one[0] + "); its shadow maps stay the sun's at night:");
                        sb.AppendLine(csmError);
                        plan.Files.RemoveAll(file => file.Key == CsmRelativePath);
                        break;
                    }

                    if (plan.Files.Exists(file => file.Key == CsmRelativePath))
                        sb.AppendLine("The game's shadow reading builds with the moon's mark in it.");
                }

                if (checkedCount == 0)
                {
                    sb.AppendLine("No shader variant could be compiled, so the override was not validated.");
                    log = sb.ToString();
                    return false;
                }

                sb.AppendLine("Override validated against " + checkedCount + " shader variants in " + (total.ElapsedMilliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s.");
                sb.Append(timings);
                sb.Append(_current?.Report());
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
                _current?.Stop();
                _current = null;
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

        // The spare normal alpha holds zero for ordinary surfaces and one for
        // planet voxels. One third survives even a two-bit alpha channel and
        // requests the local sky without applying voxel height correction.
        private const string MarkFoliage = @"
#if defined(WS_MARK_FOLIAGE) && !defined(CUSTOM_DEPTH) && !defined(STATIC_DECAL)
#include <GBuffer/GBufferWrite.hlsli>
void WS_WritePlant(out GbufferOutput output, float3 color, float metal, float gloss, float3 normal,
                   float ao, float emissive, uint coverage, uint lod)
{
    GbufferWrite(output, color, metal, gloss, normal, ao, emissive, coverage, lod);
    if (wsLocalPlant)
        output.gbuffer1.a = 1.0 / 3.0;
}
#define GbufferWrite WS_WritePlant
#endif
";

        // The game binds three colour targets. The fourth is discarded unless
        // the user is taking a snapshot. Keep the existing writer, including
        // the foliage marker. No UAV writes, changes to depth tests or clips.
        private const string RainPixelOutput = @"
#if defined(WS_FACE_TEST) && defined(WS_OPAQUE_PASS) && !defined(CUSTOM_DEPTH) && !defined(STATIC_DECAL) && !defined(USE_VOXEL_DATA)
#include <GBuffer/GBufferWrite.hlsli>
struct WS_PixelOutput
{
    float4 gbuffer0 : SV_Target0;
    float4 gbuffer1 : SV_Target1;
    float4 gbuffer2 : SV_Target2;
    float reason : SV_Target3;
};
void WS_WritePixel(out WS_PixelOutput result, float3 color, float metal, float gloss, float3 normal,
                   float ao, float emissive, uint coverage, uint lod)
{
    GbufferOutput original;
    GbufferWrite(original, color, metal, gloss, normal, ao, emissive, coverage, lod);
    result.gbuffer0 = original.gbuffer0;
    result.gbuffer1 = original.gbuffer1;
    result.gbuffer2 = original.gbuffer2;
    result.reason = (wsFaceReason | wsFaceRays) / 255.0;
}
#undef GbufferWrite
#define GbufferWrite WS_WritePixel
#define GbufferOutput WS_PixelOutput
#endif
";

        // Grass bypasses PixelUtilsMaterials. Reuse the same output wrapper
        // after the game's clip, only in its dedicated non-rock pixel pass.
        private const string MarkGrass = @"
#if defined(" + GrassMacro + @") && !defined(ROCK_FOLIAGE)
#define WS_MARK_FOLIAGE
static const bool wsLocalPlant = true;
" + MarkFoliage + @"
#endif
";

        private const string BufferWriter = @"GBuffer\GBufferWrite.hlsli";

        // Only use the spare normal alpha on the known opaque layout. If the
        // game changes it, both shaders fall back to the drawn position.
        internal static bool CanMarkTerrain(string vanillaDir)
        {
            string path = Path.Combine(vanillaDir, BufferWriter);
            return File.Exists(path) && File.ReadAllText(path).Contains("output.gbuffer1 = float4(nenc, ao, 0);");
        }

        /// <summary>Adds the terrain overlay call at the end of FeedOutputTriplanar. Returns null if the file is not as expected.</summary>
        public static string PatchTerrain(string source, bool markTerrain, out string error)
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
                + "\r\n\r\n    WS_ApplyTerrain(pixel, output, normalize(mul(triplanarInput.N, pixel.custom.world_matrix)));\r\n    WS_MarkGround(output, triplanar.ext.z);");
            source = source.Insert(source.IndexOf(TerrainFunction, StringComparison.Ordinal), "#include <WeatherSurfaces/Overlay.hlsli>\r\n\r\n");

            // How much of the ground is of a material that is snow: a number the game leaves unused in each material's constants (SnowGround.cs writes it), brought
            // along in one that it leaves unused in what it reads of a material, so that its own mixing of up to three of them mixes this too.
            source += "\r\n#define SampleTriplanarBranched(m, i, o) { SampleTriplanarBranched(m, i, o); o.ext.z = TILING_TYPE(m)._padding1; }\r\n";

            // The opaque terrain overlay knows which vertices the game flattens.
            // Preserve this distinction for LightDir in the unused alpha of its
            // normal target. All other outputs, decals and non-planet voxels keep
            // the stock writer. Include it before redirecting its single call.
            if (markTerrain)
                source += @"
#if defined(WS_OPAQUE_PASS) && defined(USE_VOXEL_DATA) && !defined(USE_MERGE_INSTANCING) && !defined(CUSTOM_DEPTH)
#include <GBuffer/GBufferWrite.hlsli>
void WS_WriteTerrain(out GbufferOutput output, float3 color, float metal, float gloss, float3 normal,
                     float ao, float emissive, uint coverage, uint lod)
{
    GbufferWrite(output, color, metal, gloss, normal, ao, emissive, coverage, lod);
    float3 offset = object_.spherizeCenter - ws_planet.xyz;
    if (object_.spherizeTo > 0.0 && ws_planet.w > 0.0 && dot(offset, offset) < 0.000001 * ws_planet.w * ws_planet.w)
        output.gbuffer1.a = 1.0;
}
#define GbufferWrite WS_WriteTerrain
#endif
";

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

        private static readonly string[][] LightingForms = { new string[0], new[] { "NO_SHADOWS" }, new[] { "SAMPLE_FREQ_PASS" }, new[] { "SAMPLE_FREQ_PASS", "NO_SHADOWS" } };

        /// <summary>The game's lighting shader as this plugin has it built, for a check outside the game (LightCheck.Draw.cs). `folder`: a scratch folder for the changed files.</summary>
        internal static byte[] LightingAsPatched(string vanillaDir, string folder, params string[] form)
        {
            foreach (string name in new[] { AmbientRelativePath, PostBaseRelativePath })
            {
                string at = Path.Combine(folder, name), text = File.ReadAllText(Path.Combine(vanillaDir, name));
                Directory.CreateDirectory(Path.GetDirectoryName(at));
                File.WriteAllText(at, name == AmbientRelativePath ? PatchAmbient(text) : PatchPostBase(text, CanMarkTerrain(vanillaDir)));
            }

            string path = Path.Combine(vanillaDir, LightingShader);
            using (var include = new IncludeHandler(path, folder, vanillaDir))
            using (CompilationResult result = ShaderBytecode.Compile(File.ReadAllText(path), "__pixel_shader", "ps_5_0", ShaderFlags.None, EffectFlags.None, MacrosOf(form), include, path))
                return result.Bytecode ?? throw new InvalidOperationException(result.Message);
        }

        private static ShaderMacro[] MacrosOf(string[] names)
        {
            var macros = new ShaderMacro[names?.Length ?? 0];
            for (int i = 0; i < macros.Length; i++)
            {
                string[] parts = names[i].Split(new[] { '=' }, 2);
                macros[i] = new ShaderMacro(parts[0], parts.Length > 1 ? parts[1] : null);
            }
            return macros;
        }

        // `mustRead`: the name of something the built shader must be found to read (a picture of ours), or it counts as not built:
        // a shader that builds but never got our change is no use, and building alone does not tell the two apart.
        private static bool TryCompileStage(string vanillaDir, string overrideDir, string file, string entry, string profile, out string error, string mustRead = null, string[] macros = null)
        {
            if (overrideDir != null && _current != null && _current.Take(KeyOf(overrideDir, file, entry, profile, mustRead, macros), out bool built, out error, out _))
                return built;

            string path = Path.Combine(vanillaDir, file);
            try
            {
                using (var include = new IncludeHandler(path, overrideDir, vanillaDir))
                using (CompilationResult result = ShaderBytecode.Compile(File.ReadAllText(path), entry, profile, ShaderFlags.None, EffectFlags.None, MacrosOf(macros), include, path))
                {
                    if (result == null || result.HasErrors || result.Bytecode == null)
                    {
                        error = result?.Message ?? "compiler returned no bytecode";
                        return false;
                    }

                    if (mustRead != null)
                    {
                        bool reads = false, sunTable = false, sunBuffer = false, sunSampler = false;
                        using (var reflection = new ShaderReflection(result.Bytecode))
                        {
                            for (int i = 0; i < reflection.Description.BoundResources; i++)
                            {
                                var binding = reflection.GetResourceBindingDescription(i);
                                reads |= binding.Name == mustRead;
                                sunTable |= binding.Name == "WS_SunTable" && binding.BindPoint == 120;
                                sunBuffer |= binding.Name == "WS_SurfaceLight" && binding.BindPoint == 13;
                                sunSampler |= binding.Name == "WS_SunClamp" && binding.BindPoint == 13;
                            }
                        }

                        if (file == LightingShader && !(sunTable && sunBuffer && sunSampler))
                        {
                            error = "Missing the surface sun table, constants or sampler in the directional light shader";
                            return false;
                        }

                        if (!reads)
                        {
                            error = "it builds, but what was built does not read " + mustRead + ": the change is not reaching this shader";
                            return false;
                        }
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

        // `instructions`: how many the built shader has, which says what it costs to draw with better than how long it took to build.
        private static bool TryCompile(string vanillaDir, string overrideDir, Variant variant, out string error, out int instructions)
        {
            if (overrideDir != null && _current != null && _current.Take(KeyOf(overrideDir, variant), out bool built, out error, out instructions))
                return built;

            instructions = 0;
            string path = Path.Combine(vanillaDir, variant.File);
            if (!File.Exists(path))
            {
                error = "missing file " + path;
                return false;
            }

            ShaderMacro[] macros = MacrosOf(variant.Macros);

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

                    using (var reflection = new ShaderReflection(result.Bytecode))
                        instructions = reflection.Description.InstructionCount;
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

            ShaderMacro[] macros = MacrosOf(variant.Macros);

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

        // Covers everything the compiler is given and the compiler itself (see ShaderPass), so that an update of the
        // game, of the plugin or of the compiler forces a fresh validation, and nothing else does.
        private static string[] FingerprintParts(string vanillaDir, string liveDir, List<KeyValuePair<string, string>> files)
        {
            var sb = new StringBuilder();

            // Bump this when the plugin's CODE changes what the game's shaders compile to (for example the
            // define it adds for glass) without any shader file changing. A new fingerprint makes the next
            // load check the override again, refill the shader cache and reload the game's shaders, which
            // is the only way already-compiled shaders pick the change up.
            sb.Append("hooks:7").Append('\0');

            foreach (KeyValuePair<string, string> file in files)
                sb.Append(file.Key).Append('\0').Append(file.Value).Append('\0');
            string plugin = ShaderPass.Sha(Encoding.UTF8.GetBytes(sb.ToString()));

            // What the check builds: a pass says nothing about a shader it did not build.
            // (Bump the number when the check's RULES change, what it demands of a build, without the lists below changing.)
            sb.Clear();
            sb.Append("rules:1").Append('\0');
            foreach (Variant variant in Variants)
                sb.Append(variant).Append('\0');
            foreach (string[] reader in CsmReaders)
                sb.Append(string.Join("|", reader)).Append('\0');
            foreach (string[] form in LightingForms)
                sb.Append("light ").Append(string.Join("|", form)).Append('\0');
            sb.Append(GrassShader).Append('|').Append(GrassMacro).Append("|ROCK_FOLIAGE").Append('\0');
            string checks = ShaderPass.Sha(Encoding.UTF8.GetBytes(sb.ToString()));

            return ShaderPass.Parts(vanillaDir, liveDir, plugin, checks);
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
