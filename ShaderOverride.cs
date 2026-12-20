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
        public const int SkyRoomsSlot = 113;
        private const string LightingShader = @"Lighting\LightDir.hlsl";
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
        // (A surface facing exactly up or down the world's Y axis has neither east nor north in it, and the angle round is then
        // nought over nought, which is not a number: every such face, the flat tops of blocks built square to the world, came out
        // broken, and the game's bloom spread them into black boxes that flashed. Such a face is given an angle of nought.)
        private const string SkyLightReader =
              "Texture2D<float4> WS_SkyLight : register(t110);\r\n\r\n"
            + "float4 WS_SkyLightCell(int2 c)\r\n{\r\n    return WS_SkyLight.Load(int3((c.x % 8 + 8) % 8, clamp(c.y, 0, 3), 0));\r\n}\r\n\r\n"
            + "// The light falling on a surface facing a given way (in the world's axes), between the four nearest of the picture's cells.\r\n"
            + "float4 WS_SkyLightAt(float3 facing)\r\n{\r\n"
            + "    float2 p = float2(atan2(facing.z, abs(facing.x) + abs(facing.z) < 1e-5 ? 1.0 : facing.x) / 6.2831853 + 0.5, 0.5 - asin(clamp(facing.y, -1.0, 1.0)) / 3.1415927) * float2(8.0, 4.0) - 0.5;\r\n"
            + "    int2 c = (int2)floor(p);\r\n    float2 f = p - floor(p);\r\n"
            + "    return lerp(lerp(WS_SkyLightCell(c), WS_SkyLightCell(c + int2(1, 0)), f.x), lerp(WS_SkyLightCell(c + int2(0, 1)), WS_SkyLightCell(c + int2(1, 1)), f.x), f.y);\r\n}\r\n\r\n";

        // The lattices' own text (Shaders\LightRead.hlsli), and the two things the lighting does with it: asking once for each surface, and the game's corner darkening
        // (what is near it on the screen), which is taken off again where a lattice knows the walls: there it would count the same corner twice.
        private static string LatticeReader =>
              ShaderText.Get("LightRead.hlsli").Replace("\n", "\r\n")
            + "static LLLight wsLattice = (LLLight)0;\r\nstatic bool wsLatticeAsked = false;\r\n\r\n"
            + "void WS_AskLattice(float3 position, float3 normal, float3 view)\r\n{\r\n"
            + "    if (!wsLatticeAsked)\r\n        wsLattice = LLAsk(position, normal, reflect(-view, normal));\r\n    wsLatticeAsked = true;\r\n}\r\n\r\n"
            + "float WS_CornerLeft(float occluded)\r\n{\r\n"
            + "    float left = max(saturate(1.0 - (1.0 - occluded) * frame_.Light.aoIndirectLight), 0.02);\r\n"
            + "    return lerp(left, 1.0, wsLattice.room) / left;\r\n}\r\n\r\n";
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
            return source.TrimEnd() + "\r\n\r\n"
                + "// ---- Weather Surfaces: the light of the sky, for the lighting shader ----\r\n"
                + "#if defined(ENVAMBIENT_H__) && !defined(WS_SKYLIGHT_H__)\r\n#define WS_SKYLIGHT_H__\r\n\r\n"
                + SkyLightReader
                + "// (How much of the sky's light is used at all, set in the plugin: carried in the picture's fifth row.)\r\n"
                + "float WS_SkySeenScale()\r\n{\r\n    return WS_SkyLight.Load(int3(1, 4, 0)).w;\r\n}\r\n\r\n"
                + "// How much daylight there is in the sky over a place, by how high the sun stands there (the cosine of its angle from straight up): none well after sunset, all of it with the sun well up.\r\n"
                + "// (By the plugin's record of light where it has one: sixteen heights of the sun, five degrees apart, in the rest of the fifth row; against a sun 51 degrees up.)\r\n"
                + "float WS_LevelLight(float sunUp)\r\n{\r\n"
                + "    float at = clamp((asin(clamp(sunUp, -1.0, 1.0)) * 57.29578 + 24.0) / 5.0, 0.0, 15.0);\r\n"
                + "    int n = min((int)at, 14);\r\n"
                + "    float a = WS_SkyLight.Load(int3(4 + n / 4, 4, 0))[n % 4], b = WS_SkyLight.Load(int3(4 + (n + 1) / 4, 4, 0))[(n + 1) % 4];\r\n"
                + "    return exp2(lerp(a, b, at - n));\r\n}\r\n\r\n"
                + "float WS_Daylight(float sunUp)\r\n{\r\n"
                + "    float4 last = WS_SkyLight.Load(int3(7, 4, 0));\r\n"
                + "    [branch] if (last.w != 0.0)\r\n    {\r\n"
                + "        float at = clamp((asin(clamp(sunUp, -1.0, 1.0)) * 57.29578 + 24.0) / 5.0, 0.0, 15.0);\r\n"
                + "        int n = min((int)at, 14);\r\n"
                + "        float a = WS_SkyLight.Load(int3(4 + n / 4, 4, 0))[n % 4], b = WS_SkyLight.Load(int3(4 + (n + 1) / 4, 4, 0))[(n + 1) % 4];\r\n"
                + "        return exp2(lerp(a, b, at - n) - last.w);\r\n    }\r\n\r\n"
                + "    return smoothstep(-0.14, 0.22, sunUp);\r\n}\r\n\r\n"
                + "// `position`: where the surface is, from the camera. The sky's light was taken at one place, on the ground by the camera; a surface\r\n"
                + "// somewhere else gets it in the measure of the daylight where it is to the daylight there (the picture's fifth row says where the\r\n"
                + "// planet and the sun are), so a far slope on the night side of a sunset is not lit like the ground at one's feet.\r\n"
                + "// Snow set brighter than white (the plugin's setting for how bright snow on the ground is, past what its colour can\r\n"
                + "// give): by so many times, for whatever is white, or as near white as makes no difference, and has no colour. The\r\n"
                + "// ground shader has already made the snow that; this is the rest of what was asked for. (Carried in the picture's fifth row.)\r\n"
                + "float WS_SnowBoost(float3 albedo)\r\n{\r\n"
                + "    float more = WS_SkyLight.Load(int3(3, 4, 0)).y;\r\n"
                + "    if (more <= 1.001)\r\n        return 1.0;\r\n"
                + "    float pale = dot(albedo, float3(0.3, 0.5, 0.2)), most = max(albedo.r, max(albedo.g, albedo.b)), least = min(albedo.r, min(albedo.g, albedo.b));\r\n"
                + "    return lerp(1.0, more, smoothstep(0.86, 0.97, pale) * saturate(1.0 - (most - least) / max(most, 0.01) * 6.0));\r\n}\r\n\r\n"
                + "// How much of the light of a planet or a moon at night gets to a pixel (MoonShadow.cs): all of it where there is no picture to ask.\r\n"
                + "Texture2D<float> WS_MoonShade : register(t119);\r\n\r\n"
                + "float WS_MoonReaches(float2 pixel)\r\n{\r\n    uint w, h;\r\n    WS_MoonShade.GetDimensions(w, h);\r\n    return w == 0 ? 1.0 : WS_MoonShade.Load(int3(pixel, 0));\r\n}\r\n\r\n"
                + "// The same, asked by where the surface is from the camera: the macros below have no pixel, and are read by more shaders than the lighting\r\n"
                + "// step, so the pixel is found from the place, as the screen shows it.\r\n"
                + "float WS_MoonReachesAt(float3 position)\r\n{\r\n    uint w, h;\r\n    WS_MoonShade.GetDimensions(w, h);\r\n    if (w == 0)\r\n        return 1.0;\r\n"
                + "    float4 clip = mul(float4(position, 1.0), frame_.Environment.view_projection_matrix);\r\n    if (clip.w <= 1e-4)\r\n        return 1.0;\r\n"
                + "    float2 at = saturate(clip.xy / clip.w * float2(0.5, -0.5) + 0.5) * float2(w - 1, h - 1);\r\n"
                + "    return WS_MoonShade.Load(int3(at + 0.5, 0));\r\n}\r\n\r\n"
                + "// The light of the night on a surface that faces `N` (the eighth row of the same picture, worked out in Sky.PSGather, where it is said what is in it): the\r\n"
                + "// stars from all over the sky, and up to three planets and moons, each from where it stands, soft by how wide it is, and under the edge of the ground gone. The first\r\n"
                + "// is the strongest; `shadow`: how much of its light gets here, past hills and blocks (1: all).\r\n"
                + "float3 WS_NightLight(float3 N, float3 position, float shadow)\r\n{\r\n"
                + "    uint w, h;\r\n    WS_SkyLight.GetDimensions(w, h);\r\n    if (h < 8)\r\n        return 0.0;\r\n"
                + "    float4 star = WS_SkyLight.Load(int3(0, 7, 0)), white = WS_SkyLight.Load(int3(1, 7, 0)), planet = WS_SkyLight.Load(int3(0, 4, 0));\r\n"
                + "    bool bare = star.w >= 0.0;\r\n"
                + "    float3 up = bare ? 0.0 : normalize(position - planet.xyz);\r\n"
                + "    float day = bare ? star.w : WS_LevelLight(dot(up, WS_SkyLight.Load(int3(1, 4, 0)).xyz));\r\n"
                + "    float3 sum = star.rgb * (0.65 + 0.35 * dot(N, up));\r\n"
                + "    int count = min((int)(white.w + 0.5), 3);\r\n"
                + "    [loop] for (int k = 0; k < count; k++)\r\n    {\r\n"
                + "        float4 at = WS_SkyLight.Load(int3(2 + k * 2, 7, 0)), lit = WS_SkyLight.Load(int3(3 + k * 2, 7, 0));\r\n"
                + "        float c = dot(N, at.xyz), faces = c >= at.w ? c : c <= -at.w ? 0.0 : (c + at.w) * (c + at.w) / (4.0 * at.w);\r\n"
                + "        float there = bare ? 1.0 : smoothstep(0.0, 1.0, 0.5 + 0.5 * dot(up, at.xyz) / max(at.w, 0.01));\r\n"
                + "        float bright = max(dot(lit.rgb, float3(0.2126, 0.7152, 0.0722)), 1e-9);\r\n"
                + "        sum += lit.rgb * (faces * there * max(lit.w, 1.0 / (1.0 + day / (8.0 * bright))) * (k == 0 ? shadow : 1.0));\r\n"
                + "    }\r\n\r\n"
                + "    return sum * white.rgb;\r\n}\r\n\r\n"
                + "// The light from all round, by lattices (LightLattice.cs): asked once for a surface, by the first that wants it. `occluded`: what the game's corner darkening leaves.\r\n"
                + LatticeReader
                + "float3 WS_AmbientDiffuse(float3 albedo, float3 normal, float farFactor, float3 position, float3 view, float occluded)\r\n{\r\n"
                + "    float3 all = AmbientDiffuse(normal, farFactor);\r\n"
                + "    float4 sky = WS_SkyLightAt(normal);\r\n"
                + "    float share = 1.0;\r\n"
                + "    float3 night = 0.0;\r\n"
                + "    if (sky.a > 0.5)\r\n    {\r\n"
                + "        float4 planet = WS_SkyLight.Load(int3(0, 4, 0));\r\n"
                + "        float3 sunWay = WS_SkyLight.Load(int3(1, 4, 0)).xyz;\r\n"
                + "        share = 1.0;\r\n"
                + "        if (planet.w > 1.0)\r\n"
                + "            share = min((WS_Daylight(dot(normalize(position - planet.xyz), sunWay)) + 0.02) / (WS_Daylight(dot(normalize(-planet.xyz), sunWay)) + 0.02), 3.0);\r\n"
                + "        night = WS_NightLight(normal, position, WS_MoonReachesAt(position));\r\n"
                + "        all = (sky.a > 1.001 ? min(all, 1000.0) * (sky.a - 1.0) : 0.0) + (max(sky.rgb, 0.0) * share + night) / max(frame_.Light.ambientDiffuseFactor, 1e-3);\r\n"
                + "    }\r\n\r\n"
                + "    [branch] if (llHead.x > 0.5 && (sky.a > 0.5 || llMore.w > 0.5))\r\n    {\r\n"
                + "        WS_AskLattice(position, normal, view);\r\n"
                + "        // (Shade from the sky: as much of the shade the lattices find as is asked for, the rest the open sky's light for a surface facing so.)\r\n"
                + "        float3 falls = lerp(LLOpenSky(normal), wsLattice.falls, saturate(llBeam.w)) * (share * llMore.x);\r\n"
                + "        // (The night's own light, stars and planets and moons, is kept apart from the sky the lattice was told of, and comes in here by how open the place is;\r\n"
                + "        // the first of the bodies keeps its own shadow. With no air the lattice has them itself.)\r\n"
                + "        if (llMore.w < 0.5)\r\n"
                + "            falls += night * wsLattice.open;\r\n"
                + "        falls = max(falls, llHead.z * wsLattice.room) * WS_CornerLeft(occluded);\r\n"
                + "        all = lerp(all, falls / max(frame_.Light.ambientDiffuseFactor, 1e-3), llHead.y);\r\n"
                + "    }\r\n\r\n"
                + "    return albedo * all * WS_SnowBoost(albedo);\r\n}\r\n\r\n"
                + "#define AmbientDiffuse(albedo, normal, farFactor) WS_AmbientDiffuse(albedo, normal, farFactor, input.position, input.V, input.ao)\r\n"
                + "// (And the sun's own light on it likewise. The game's corner darkening is taken off it again where the light from all round is ours: a corner is dark\r\n"
                + "// because it sees little of the sky, and the sun either reaches it or does not.)\r\n"
                + ShaderText.Get("WorldSun.hlsli").Replace("\n", "\r\n")
                + ShaderText.Get("SurfaceSun.hlsli").Replace("\n", "\r\n")
                + "float3 WS_Direct(float3 lit, float occluded)\r\n{\r\n"
                + "    float corner = llHead.x > 0.5 ? lerp(1.0, 1.0 / max(saturate(1.0 - (1.0 - occluded) * frame_.Light.aoDirLight), 0.02), llHead.y) : 1.0;\r\n"
                + "    float sunOn = WS_SkyLight.Load(int3(3, 4, 0)).z;\r\n"
                + "    return lit * (corner * (sunOn > 0.5 ? sunOn - 1.0 : 1.0));     // (and as strong as Sun on the world says)\r\n}\r\n\r\n"
                // Snow brightness affects diffuse reflectance. Wet highlights keep the game's specular intensity.
                // Load the terrain bit from the same pixel and sample as read_gbuffer.
                + (!markTerrain ? "#define WS_TERRAIN false\r\n" :
                  "#if !defined(MS_SAMPLE_COUNT)\r\n#define WS_TERRAIN (Gbuffer1[uint2(vertex.position.xy)].a > 0.5)\r\n"
                + "#elif defined(PIXEL_FREQ_PASS)\r\n#define WS_TERRAIN (Gbuffer1.Load(uint2(vertex.position.xy), 0).a > 0.5)\r\n"
                + "#else\r\n#define WS_TERRAIN (Gbuffer1.Load(uint2(vertex.position.xy), sample_index).a > 0.5)\r\n#endif\r\n")
                + "#define MainDirectionalLight(surface) WS_Direct(CalculateLight((surface), -frame_.Light.directionalLightVec, "
                + "WS_SurfaceSun((surface).position, frame_.Light.directionalLightColor, WS_TERRAIN), frame_.Light.directionalLightSpecularColor, "
                + "frame_.Light.directionalLightGlossFactor, frame_.Light.directionalLightDiffuseFactor * WS_SnowBoost((surface).albedo), "
                + "frame_.Light.directionalLightSpecularFactor), (surface).ao)\r\n\r\n"
                + "// And what a glossy surface mirrors. The game mirrors a blurred picture of its own background, which has none of this sky in it.\r\n"
                + "// So a surface is given the sky as it is drawn, in the direction it mirrors: sharp in still water and polished metal, more and\r\n"
                + "// more blurred the rougher the surface, until it is the same even light as above. (Sky and cloud and the lit ground only: not ships or hills.)\r\n"
                + "Texture2D<float4> WS_SkySeen : register(t111);\r\n\r\n"
                + "// (a: how much of it is the sky's. The rest is planets and moons, and they go by their own slider: WS_PlanetsSeen.)\r\n"
                + "static bool wsBodies = false;\r\n\r\n"
                + "float3 WS_SkySeenCell(int2 c)\r\n{\r\n    float4 k = WS_SkySeen.Load(int3((c.x % 128 + 128) % 128, clamp(c.y, 0, 63), 0));\r\n    return k.rgb * (wsBodies ? 1.0 - k.a : k.a);\r\n}\r\n\r\n"
                + "float3 WS_SkySeenAt(float3 way)\r\n{\r\n"
                + "    float2 p = float2(atan2(way.z, abs(way.x) + abs(way.z) < 1e-5 ? 1.0 : way.x) / 6.2831853 + 0.5, 0.5 - asin(clamp(way.y, -1.0, 1.0)) / 3.1415927) * float2(128.0, 64.0) - 0.5;\r\n"
                + "    int2 c = (int2)floor(p);\r\n    float2 f = p - floor(p);\r\n"
                + "    return lerp(lerp(WS_SkySeenCell(c), WS_SkySeenCell(c + int2(1, 0)), f.x), lerp(WS_SkySeenCell(c + int2(0, 1)), WS_SkySeenCell(c + int2(1, 1)), f.x), f.y);\r\n}\r\n\r\n"
                + "float3 WS_PlanetsSeen(float3 way)\r\n{\r\n    wsBodies = true;\r\n    float3 seen = WS_SkySeenAt(way);\r\n    wsBodies = false;\r\n    return seen;\r\n}\r\n\r\n"
                + "// Last frame's finished picture, at its full size. What a glossy surface mirrors lies in some direction; if that\r\n"
                + "// direction is on the screen, the picture already holds it, drawn in full: the sky and its clouds, far hills. So it is\r\n"
                + "// looked up there, and a puddle shows the clouds as sharply as the sky itself does. (As if all of it were far off, which\r\n"
                + "// sky and hills are. Towards the edge of the screen it gives way to the coarse picture of the whole sky above.)\r\n"
                + "Texture2D<float4> WS_SkyShown : register(t112);\r\n\r\n"
                + "// Whether a grid stands the way a surface mirrors, by the maps of blocks of the grids near by (the same maps as keep\r\n"
                + "// the rain off: one cell to a block). Gone along a cell at a time for up to 24 cells, beginning a cell and a half out\r\n"
                + "// so that a surface does not find its own block. So where the finished picture cannot be used (what is mirrored is off\r\n"
                + "// the screen), a building still shows in a puddle as a dark shape against the sky, in blocks, and not as open sky.\r\n"
                + "Texture3D<float> WS_Rooms : register(t113);\r\n\r\n"
                + "float WS_GridInWay(float3 from, float3 facing, float3 way)\r\n{\r\n"
                + "    uint rw, rh, rd;\r\n    WS_Rooms.GetDimensions(rw, rh, rd);\r\n    if (rw == 0)\r\n        return 0.0;\r\n"
                + "    int count = min((int)(WS_SkyLight.Load(int3(3, 4, 0)).x + 0.5), 4);\r\n"
                + "    [loop] for (int e = 0; e < count; e++)\r\n    {\r\n"
                + "        int k = e * 3;\r\n"
                + "        float4 r0 = WS_SkyLight.Load(int3(k % 8, 5 + k / 8, 0)), r1 = WS_SkyLight.Load(int3((k + 1) % 8, 5 + (k + 1) / 8, 0)), r2 = WS_SkyLight.Load(int3((k + 2) % 8, 5 + (k + 2) / 8, 0));\r\n"
                + "        float4 box = WS_SkyLight.Load(int3(4 + e, 6, 0));\r\n"
                + "        float3 cell = float3(dot(r0.xyz, from) + r0.w, dot(r1.xyz, from) + r1.w, dot(r2.xyz, from) + r2.w);\r\n"
                + "        // (Begun a little over half a cell out from the surface, the way it faces: a deck is the top of a row of blocks,\r\n"
                + "        // and a line setting out along it at a low angle, begun on the deck itself, ran along inside that row and found\r\n"
                + "        // block after block. Every puddle on a deck then mirrored a wall that was not there, and showed as nothing.)\r\n"
                + "        cell += float3(dot(r0.xyz, facing), dot(r1.xyz, facing), dot(r2.xyz, facing)) / max(length(r0.xyz), 1e-6) * 0.6;\r\n"
                + "        float3 along = float3(dot(r0.xyz, way), dot(r1.xyz, way), dot(r2.xyz, way));\r\n"
                + "        along /= max(max(abs(along.x), max(abs(along.y), abs(along.z))), 1e-4);\r\n"
                + "        [loop] for (int j = 0; j < 24; j++)\r\n        {\r\n"
                + "            float3 c = cell + along * (1.5 + j);\r\n"
                + "            if (all(c >= 0.0) && all(c < box.xyz) && WS_Rooms.Load(int4((int3)c + int3((int)(box.w + 0.5), 0, 0), 0)) > 0.994)\r\n"
                + "                return 1.0;\r\n        }\r\n    }\r\n\r\n    return 0.0;\r\n}\r\n\r\n"
                + "float3 WS_AmbientSpecular(float3 f0, float gloss, float3 N, float3 V, float farFactor, float3 position, float occluded)\r\n{\r\n"
                + "    float3 all = AmbientSpecular(f0, gloss, N, V, farFactor);\r\n"
                + "    float4 sky = WS_SkyLight.Load(int3(0, 0, 0));\r\n"
                + "    if (sky.a > 0.5)\r\n    {\r\n"
                + "        float3 mirrored = reflect(-V, N);\r\n"
                + "        // Standing water and the like mirror the sky brightly and sharply; everything duller (wet rock, paint, worn metal)\r\n"
                + "        // only dimly and blurred, by its own gloss. The two are set apart in the plugin: mirror.x and .y are for the first,\r\n"
                + "        // mirror.z for the second, and a surface is the first from a gloss of about 0.9 up.\r\n"
                + "        float3 mirror = WS_SkyLight.Load(int3(2, 4, 0)).xyz;\r\n"
                + "        float water = smoothstep(0.88, 0.95, gloss);\r\n"
                + "        float sharp = saturate(pow(max(gloss, 1e-3), 2.0 / max(lerp(1.0, mirror.y, water), 0.05)));\r\n"
                + "        mirror.x = lerp(mirror.z, mirror.x, water);\r\n"
                + "        float3 far3 = WS_SkySeenAt(mirrored);\r\n"
                + "        // (A grid in the way: what shows is its side, lit by the sky it faces, and dark as a building's side is.)\r\n"
                + "        if (water > 0.01 && WS_GridInWay(position, N, mirrored) > 0.5)\r\n"
                + "            far3 = WS_SkyLightAt(-mirrored).rgb / max(WS_SkySeenScale(), 1e-5) * 0.35;\r\n"
                + "        float3 skyOnly = far3;\r\n        float4 screen = 0.0;\r\n"
                + "        uint shownW, shownH;\r\n"
                + "        WS_SkyShown.GetDimensions(shownW, shownH);\r\n"
                + "        if (shownW > 8 && sharp > 0.05)\r\n        {\r\n"
                + "            float4 clip = mul(float4(mirrored, 0.0), frame_.Environment.view_projection_matrix);\r\n"
                + "            if (clip.w > 1e-4)\r\n            {\r\n"
                + "                float2 at = clip.xy / clip.w * float2(0.5, -0.5) + 0.5;\r\n"
                + "                float2 rim = min(at, 1.0 - at);\r\n"
                + "                float on = saturate(min(rim.x, rim.y) * 10.0);\r\n"
                + "                if (on > 0.0)\r\n                {\r\n"
                + "                    screen = float4(min(max(WS_SkyShown.SampleLevel(DefaultSampler, at, 0).rgb, 0.0), 1e4), on);\r\n"
                + "                    far3 = lerp(far3, screen.rgb, on);\r\n                }\r\n"
                + "            }\r\n        }\r\n\r\n"
                + "        float3 seen = lerp(WS_SkyLightAt(mirrored).rgb, far3 * (WS_SkySeenScale() * mirror.x), sharp);\r\n"
                + "        float3 bodies = WS_PlanetsSeen(mirrored) * (sharp * WS_MoonReachesAt(position));\r\n"
                + "        seen = max(seen, bodies);\r\n"
                + "        float4 planet = WS_SkyLight.Load(int3(0, 4, 0));\r\n"
                + "        float3 sunWay = WS_SkyLight.Load(int3(1, 4, 0)).xyz;\r\n"
                + "        float share = planet.w > 1.0 ? min((WS_Daylight(dot(normalize(position - planet.xyz), sunWay)) + 0.02) / (WS_Daylight(dot(normalize(-planet.xyz), sunWay)) + 0.02), 3.0) : 1.0;\r\n"
                + "        float2 brdf = AmbientBRDFTex.Sample(DefaultSampler, float2(gloss, saturate(dot(N, V))));\r\n"
                + "        all = (sky.a > 1.001 ? min(all, 1000.0) * (sky.a - 1.0) : 0.0) + max(seen, 0.0) * share * (f0 * brdf.x + brdf.y) / max(frame_.Light.ambientSpecularFactor, 1e-3);\r\n"
                + "        // With the lattices: the sky the way it mirrors, by how much of it gets here from that way. Bare metal shows it as bright as it is; water and wet things as\r\n"
                + "        // their two sliders have it, which here no longer hang on how much of the sky's light is in use.\r\n"
                + "        [branch] if (llHead.x > 0.5)\r\n        {\r\n"
                + "            WS_AskLattice(position, N, V);\r\n"
                + "            float metal = saturate((max(f0.r, max(f0.g, f0.b)) - 0.08) * 5.0), bright = lerp(lerp(llMore.z, 1.0, metal), llMore.y, water);\r\n"
                + "            float3 clear = lerp(skyOnly * wsLattice.mirrored, screen.rgb * lerp(1.0, saturate(wsLattice.mirrored), wsLattice.room), screen.w) * bright;\r\n"
                + "            float3 shine = lerp(LLOpenSky(mirrored) * wsLattice.mirrored * llMore.x, clear, sharp) * (share * WS_CornerLeft(occluded));\r\n"
                + "            shine = max(shine, bodies * (share * saturate(LLLum(wsLattice.mirrored))));\r\n"
                + "            all = lerp(all, max(shine, llHead.z * wsLattice.room) * (f0 * brdf.x + brdf.y) / max(frame_.Light.ambientSpecularFactor, 1e-3), llHead.y);\r\n"
                + "        }\r\n"
                + "    }\r\n\r\n"
                + "    // (No air here: the game's own picture of what stands in the sky, by how much of it gets here from that way.)\r\n"
                + "    [branch] if (sky.a <= 0.5 && llHead.x > 0.5 && llMore.w > 0.5)\r\n    {\r\n"
                + "        WS_AskLattice(position, N, V);\r\n"
                + "        all *= lerp(1.0, saturate(LLLum(wsLattice.mirrored)), llHead.y);\r\n    }\r\n\r\n"
                + "    return all;\r\n}\r\n\r\n"
                + "#define AmbientSpecular(f0, gloss, N, V, farFactor) WS_AmbientSpecular(f0, gloss, N, V, farFactor, input.position, input.ao)\r\n\r\n#endif\r\n";
        }

        /// <summary>The game's EnvAmbient.hlsli with the sky's light added to its light from all round. Null if the file is not as expected.</summary>
        public static string PatchAmbient(string source)
        {
// (The file asks for its neighbour by a name that is only looked for beside it; the copy lives elsewhere, so it asks by the other kind of name.)
            source = source.Replace("#include \"Brdf.hlsli\"", "#include <Lighting/Brdf.hlsli>");
            int at = source.IndexOf(AmbientFunction, StringComparison.Ordinal);
            if (at < 0 || source.IndexOf(AmbientFunction, at + 1, StringComparison.Ordinal) >= 0)
                return null;

            int flip = source.IndexOf("N.x = -N.x;", at, StringComparison.Ordinal);
            int back = source.IndexOf("return skybox;", at, StringComparison.Ordinal);
            if (flip < 0 || back < flip || back - at > 400)
                return null;

            // (The sky's light is NOT put into this copy any more. This copy is the one billboards, particles, glass and the
            // game's own mirror picture are lit by, in passes where nothing puts our picture in its slot for them: with Sky light
            // on, things drawn that way came out as black boxes and shapes that flashed, by a lamp at night. They get the game's
            // own even light, as they always did; the world's surfaces get the sky's through PostprocessBase.hlsli above.)
            return source.Substring(0, at)
                + "// ---- Weather Surfaces: the light of the sky ----\r\n"
                + "#define WS_SKYLIGHT_H__\r\n"
                + SkyLightReader
                + source.Substring(at);
        }
        private const string GrassShader = @"Foliage\Foliage.hlsl";
        private static readonly string GrassBlock = @"
// ---- Weather Surfaces: gusts in the grass --------------------------------------------------------
#include <Math/Math.hlsli>
#ifndef WS_GUSTS_H
#define WS_GUSTS_H

" + ShaderText.Get("Gusts.hlsli") + @"
// What the grass multiplies the wind by at one blade (as four numbers, of which it takes the mean).
// `local` is where the blade is in its patch of ground, `rows` that patch's place in the world from
// the camera, `camera` the camera's own place (brought into 256 m) and `gone` what to take off the sum
// of those to get the blade's place in the gusty air (Gusts.DriftFor; the pattern repeats over 4096 m), `strength` how gusty it is, `ripple` what the game's own ripple was fed.
float4 WsGrassWaves(float3 local, float4 row0, float4 row1, float4 row2, float3 camera, float3 gone, float strength, float4 ripple)
{
    // (If the patch's place is not to be had at this stage of drawing, the blade's place in its patch has to do.)
    float3 world = any(row0.xyz) ? float3(dot(row0, float4(local, 1)), dot(row1, float4(local, 1)), dot(row2, float4(local, 1))) : local;
    float3 at = world + camera - gone;
    float blows = WsWindScale(at, strength);
    float4 flutter = abs(frac(ripple + 0.5) * 2.0 - 1.0);
    flutter = flutter * flutter * (3.0 - 2.0 * flutter);
    return blows * (0.7 + 0.3 * flutter);
}

#ifndef ROCK_FOLIAGE
#define smooth_triangle_wave(ripple) WsGrassWaves(position, object_.matrix_row0, object_.matrix_row1, object_.matrix_row2, float3(frame_.Screen.__pad0, frame_.Screen.__pad1, frame_.Screen.__pad2), frame_.Light.__pad0, frame_.Post.Res1, ripple)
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
                    plan.Files.Add(new KeyValuePair<string, string>(RandomRelativePath, PatchRandom(File.ReadAllText(randomPath))));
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
                    if (!TryCompile(vanillaShadersDir, stagingDir, variant, out string error, out int instructions))
                    {
                        // A macro combination the unmodified game cannot build either is not a real variant.
                        if (!TryCompile(vanillaShadersDir, null, variant, out _, out _))
                        {
                            sb.AppendLine("skipped (not a valid vanilla combination): " + variant);
                            continue;
                        }

                        sb.AppendLine("FAILED: " + variant);
                        sb.AppendLine(error);
                        log = sb.ToString();
                        return false;
                    }

                    timings.AppendLine("  " + timer.ElapsedMilliseconds + " ms, " + instructions + " instructions: " + variant);
                    checkedCount++;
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

        private const string BufferWriter = @"GBuffer\GBufferWrite.hlsli";

        // Only use the spare normal alpha on the known opaque layout. If the
        // game changes it, both shaders fall back to the drawn position.
        private static bool CanMarkTerrain(string vanillaDir)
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
                + "\r\n\r\n    WS_ApplyTerrain(pixel, output, normalize(mul(triplanarInput.N, pixel.custom.world_matrix)));");
            source = source.Insert(source.IndexOf(TerrainFunction, StringComparison.Ordinal), "#include <WeatherSurfaces/Overlay.hlsli>\r\n\r\n");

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

        // Covers our files and the game headers the overlay relies on, so a game update
        // that changes any of them forces a fresh validation.
        private static string Fingerprint(string vanillaDir, List<KeyValuePair<string, string>> files)
        {
            var sb = new StringBuilder();

            // Bump this when the plugin's CODE changes what the game's shaders compile to (for example the
            // define it adds for glass) without any shader file changing. A new fingerprint makes the next
            // load check the override again, refill the shader cache and reload the game's shaders, which
            // is the only way already-compiled shaders pick the change up.
            sb.Append("hooks:7").Append('\0');

            foreach (KeyValuePair<string, string> file in files)
                sb.Append(file.Key).Append('\0').Append(file.Value).Append('\0');

            foreach (string dependency in new[] { "Frame.hlsli", @"Geometry\PixelTemplateBase.hlsli", "Common.hlsli", @"Math\Math.hlsli",
                BufferWriter, @"GBuffer\GBuffer.hlsli", @"Geometry\Passes\GBuffer\PixelStage.hlsli", @"Geometry\VertexTemplateBase.hlsli",
                LightingShader, @"Lighting\LightDefs.hlsli" })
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
