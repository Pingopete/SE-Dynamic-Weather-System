// The edge of puddles, the wet ground round them and the wind on them (the settings "Puddle edge roughness", "Puddle wet margin", "Wind ripples"; PuddleShore.cs).
//
// Water stands as high in a hollow as it stands. Where it ends is where the ground comes up through it, and ground is uneven: so there is one number here, how far a place is
// from the shore (metres; more than nothing: under water), and the ground's own unevenness is taken off it. All else follows from that number: deep water is a still mirror,
// in shallow water the ground shows through, at the shore the low places are full and the high ones are not, and outside it the lowest and most level places are wet enough
// still to mirror some of the sky.
//
// What is uneven is first of all the surface's own: which way its detail leans, and its ao. Where it has none, or is too far off
// for it to be seen, a small repeating picture of ours stands in, by as much as is missing. That picture is never drawn: it moves only where water ends and where the sheen lies.

Texture2D<float4> WS_ShorePicture : register(t88);      // R: how high uneven earth is (0 to 1, every height as often as every other); G: the same, finer; BA: which way small waves lean (WS_WAVE_RANGE)

#define WS_WAVE_RANGE 3.5
// How wide each picture is laid, metres, and how it is turned: two layers of uneven ground, two of small waves. (PuddleShore.cs has the same numbers, for the ground.)
#define WS_SHORE_WIDE 1.65
#define WS_SHORE_WIDE2 4.4
#define WS_SHORE_GUSTS 20.0
#define WS_WAVE_WIDE 0.9
#define WS_WAVE_WIDE2 1.34
static const float2 WS_SHORE_TURN = float2(0.9191, 0.3939), WS_SHORE_TURN2 = float2(-0.6374, 0.7705), WS_WAVE_TURN = float2(-0.4472, 0.8944);

// WS_Noise with the way it rises: xyz its slope along p, w itself.
float4 WS_NoiseRise(float3 p, float period)
{
    float3 i = floor(p), f = p - i, u = f * f * (3.0 - 2.0 * f), du = 6.0 * f * (1.0 - f);
    float a = WS_Hash(i, period), b = WS_Hash(i + float3(1, 0, 0), period), c = WS_Hash(i + float3(0, 1, 0), period), d = WS_Hash(i + float3(1, 1, 0), period);
    float e = WS_Hash(i + float3(0, 0, 1), period), g = WS_Hash(i + float3(1, 0, 1), period), h = WS_Hash(i + float3(0, 1, 1), period), k = WS_Hash(i + float3(1, 1, 1), period);
    float2 x0 = float2(lerp(a, b, u.x), lerp(c, d, u.x)), x1 = float2(lerp(e, g, u.x), lerp(h, k, u.x));
    float2 y = float2(lerp(x0.x, x0.y, u.y), lerp(x1.x, x1.y, u.y));
    return float4(lerp(lerp(b - a, d - c, u.y), lerp(g - e, k - h, u.y), u.z) * du.x, lerp(x0.y - x0.x, x1.y - x1.x, u.z) * du.y, (y.y - y.x) * du.z, lerp(y.x, y.y, u.z));
}

// Where a place is on the pictures laid from above. On the ground: how that lies has been worked out for the up of this place (ws_shoreAt), in whole rounds to the 256 m that places are
// counted in, so that it has no seams. On a grid: along the two of its axes that lie most nearly level.
void WS_ShoreLies(float3 at, float3 up, float3 ax, float3 ay, float3 az, int which, out float2 q, out float3 s, out float3 t)
{
    float3 high = abs(float3(dot(up, ax), dot(up, ay), dot(up, az)));
    if (which < 0)
    {
        q = 0.0;
        s = normalize(ws_shoreAt[4].xyz);
        t = normalize(ws_shoreAt[5].xyz);
    }
    else if (high.y >= max(high.x, high.z)) { q = at.xz; s = ax; t = az; }
    else if (high.x >= high.z) { q = at.yz; s = ay; t = az; }
    else { q = at.xy; s = ax; t = ay; }
}

float2 WS_ShoreUv(float3 at, float2 q, int which, uint layer, float2 turn, float wide)
{
    return which < 0 ? float2(dot(at, ws_shoreAt[layer * 2].xyz), dot(at, ws_shoreAt[layer * 2 + 1].xyz)) : float2(dot(q, turn), dot(q, float2(-turn.y, turn.x))) / wide;
}

// THE WATER'S FACE: which way it leans at a place, in the world, as the tangent of how steep it is (nothing: level). All that moves the water is added up here.
// `open`: how much of the wind and rain gets here; `deep`: 0 at the shore, 1 where the ground no longer holds the water back; `along`: how much of the water a pixel covers the way one looks, metres.
// `lost`: how much of it is too fine to be seen from here, 0 to 1.
float3 WS_WaterLean(float3 camRel, float3 at, float2 q, float3 s, float3 t, int which, float open, float deep, float along, out float lost)
{
    // Wind: two layers of the same small waves, turned against each other, that go along with it at different speeds. (How far each has come is added up in PuddleShore.cs.)
    uint entry = (uint)max(which, 0);
    float strong = ws_shore.z * (which < 0 ? ws_shoreAt[0].w : ws_shoreWind[entry >> 2][entry & 3]) * open * deep;
    // (Patches of rougher water that run over a yard with the gusts: between 4 by 4 places round the camera.)
    float2 set = clamp(float2(dot(camRel, ws_shoreAt[4].xyz), dot(camRel, ws_shoreAt[5].xyz)) * (WS_WAVE_WIDE / WS_SHORE_GUSTS) + 1.5, 0.0, 3.0);
    float4 by = saturate(1.0 - abs(set.x - float4(0, 1, 2, 3))), down = saturate(1.0 - abs(set.y - float4(0, 1, 2, 3)));
    strong *= dot(down, float4(dot(by, ws_shoreGust[0]), dot(by, ws_shoreGust[1]), dot(by, ws_shoreGust[2]), dot(by, ws_shoreGust[3])));
    lost = strong * 16.0 * saturate(along / 0.09 - 0.25);
    [branch]
    if (strong < 1e-4 || along > 0.5)
        return 0.0;
    float4 gone = which < 0 ? float4(ws_shoreAt[4].w, ws_shoreAt[5].w, ws_shoreAt[6].w, ws_shoreAt[7].w) : ws_shoreGone[entry];
    float level = log2(max(along * 512.0 / WS_WAVE_WIDE, 1e-3)) - 0.7;
    float2 one = (WS_ShorePicture.SampleLevel(WS_WaterSampler, WS_ShoreUv(at, q, which, 2, float2(1, 0), WS_WAVE_WIDE) - gone.xy, level).ba * 2.0 - 1.0) * WS_WAVE_RANGE;
    float2 two = (WS_ShorePicture.SampleLevel(WS_WaterSampler, WS_ShoreUv(at, q, which, 3, WS_WAVE_TURN, WS_WAVE_WIDE2) - gone.zw, level - 0.6).ba * 2.0 - 1.0) * WS_WAVE_RANGE;
    float2 lean = one * 0.6 + float2(dot(two, float2(WS_WAVE_TURN.x, -WS_WAVE_TURN.y)), dot(two, float2(WS_WAVE_TURN.y, WS_WAVE_TURN.x))) * 0.6;
    // (Rings of rain, or whatever else moves the water, are to be added to `lean` here, along s and t.)
    return (s * lean.x + t * lean.y) * strong;
}

// How uneven the surface itself is here: -1 a hollow to 1 a hump. `toWater`: the way to the nearest water along the ground; `foot`: how much of the surface a pixel covers, metres. `has`: how much
// there is of that, 0 to 1.
// A normal says how steep a place is and not how high. Taken along the way to the water it still gives every bump as it is seen: the side that faces the water is wetted from it, the side turned from
// it lies dry behind the bump, and between the two it goes over as the height does, a quarter of a bump further on. ao is less in what is deep. And what is steep on a deck is the wall of a seam or the
// rim round a rivet, where water is caught. (How the face turns from pixel to pixel, which is the truer sign of a hump or a hollow, was tried and left out: it is grain, a pixel wide, and it flickers.)
float WS_OwnUneven(float3 detailN, float3 geomN, float3 toWater, float ao, bool terrain, float foot, out float has)
{
    float3 tilt = detailN - geomN * dot(detailN, geomN);
    float steep = length(tilt), fades = 1.0 / (1.0 + foot * foot * 12000.0);
    has = saturate(steep * 7.0) * fades;
    return clamp(-1.25 * dot(tilt, toWater) / (steep * 0.6 + 0.10) - (terrain ? 0.0 : 1.5 * steep / (steep + 0.2)) - 1.6 * (1.0 - ao), -1.0, 1.0) * fades;
}

// The gloss on the way from the wet ground to water, `t` of the way. The lighting mirrors the sky dimly in what is dull and brightly in what is nearly a mirror (SurfaceSky.hlsli, from 0.88 to 0.95),
// and at 0.88, between the two, it is darkest of all: 94, where wet ground is 117 and water 131. So a gloss that went evenly from the one to the other drew a thin dark line round each spot of
// water, as round the islands on a map. Half way it steps from where it was to 0.922, which is as bright as wet ground is. (`step`: how much of the way a pixel covers.)
float WS_ToWater(float from, float to, float t, float step)
{
    float over = lerp(max(0.922, from), max(to, from), saturate(t * 2.0 - 1.0));
    return lerp(from, over, saturate((t - 0.5) / max(step, 0.12) + 0.5));
}

#include "PuddleDeck.hlsli"

// In place of the plain puddle of WS_Apply. `held`: how near the shore this place was found to be (0: dry and out of the margin, 1: in deep water, else between), kept for the next frames
// (WS_KeepWet): only what is plainly the one or the other is taken from there, all between is worked out anew for every pixel, so that keeping it does not coarsen the edge.
void WS_Shore(float3 camRel, float3 geomN, float3 detailN, float3 up, bool terrain, float level, float wet, float open, float dryGloss, float ao, bool had, inout float held, inout MaterialOutputInterface output)
{
    float3 at, ax, ay, az;
    int which;
    WS_RainFrame(camRel, terrain, at, ax, ay, az, which);
    float far = length(camRel);
    // (How much of the surface a pixel covers: across the view, the way one looks, and between the two.)
    float across = far * 2.0 / (length(float3(frame_.Environment.view_projection_matrix._m01_m11_m21)) * frame_.Screen.resolution.y);
    float slant = clamp(abs(dot(geomN, camRel)) / max(far, 1e-3), 0.03, 1.0), along = across / slant, foot = across / sqrt(slant);

    // How far from the shore, by the wide hollows alone: how much higher the water stands than the ground here, over how steeply the ground rises. (The hollows, and how full they are, are the plain puddle's.)
    float lumps = ws_wet2.w > 0.5 ? clamp(round(80.0 / max(ws_wet2.x, 0.05)), 4.0, 640.0) : 80.0, wide = 256.0 / lumps;
    float4 broad = WS_NoiseRise(at / wide, lumps), less = WS_NoiseRise(at * 4.0 / wide, lumps * 4.0);
    float hollows = 0.65 * broad.w + 0.35 * less.w;
    float3 rise = (0.65 * broad.xyz + 1.4 * less.xyz) / wide, toWater = ax * rise.x + ay * rise.y + az * rise.z;
    toWater -= up * dot(toWater, up);
    float most = ws_wet2.w > 0.5 ? lerp(0.86, 0.2, saturate(ws_wet2.y)) : 0.38;
    float fills = lerp(0.86, most, saturate(wet * ws_wet.y));
    float gentle = 0.4 / wide, steepness = sqrt(dot(toWater, toWater) + gentle * gentle);
    toWater /= steepness;
    float shore = (hollows - fills - 0.02) / steepness - (1.0 - level) * 1.2;

    // (Water lies on metal in another way than on earth, rock and concrete.)
    float seen = saturate((1200.0 - far) / 600.0);
    float2 q;
    float3 s, t;
    WS_ShoreLies(at, up, ax, ay, az, which, q, s, t);
    float puddle, deep, shallow;
    [branch]
    if (!terrain && WS_DECK_LOOK > 0 && ws_shore.x + ws_shore.y > 0.0 && WS_IsDeck(output.metalness))
    {
        float plainly = smoothstep(fills, fills + 0.05, hollows) * level;
        [branch]
        if (!WS_ShoreDeck(at, q, s, t, which, up, geomN, detailN, toWater, shore, wide, wet, dryGloss, along, foot, across, seen, plainly, held, puddle, deep, shallow, output))
            return;
    }
    else
    {

    // How far the unevenness moves the shore, and how far out the wet margin goes: wide on earth and rock, less on a deck, least on smooth paint.
    float matt = terrain ? 1.0 : 1.0 - saturate((dryGloss - 0.35) / 0.35);
    // (And with "Puddle size" low, no further than such small hollows leave room for: or all between them would be margin.)
    float moves = min(ws_shore.x * (terrain ? 0.36 : lerp(0.09, 0.2, matt)), 0.12 * wide), reach = clamp(ws_shore.y * (terrain ? 1.35 : lerp(0.4, 0.8, matt)), 1e-3, 0.3 * wide);
    float soft = 0.02 + 0.12 * moves + 0.55 * along;
    [branch]
    if (shore < -max(reach * 1.5, 1.3 * moves + soft) - 0.05 * wide)
    {
        held = 0.0;
        return;
    }
    held = shore > 1.4 * moves + 0.5 + 0.06 * wide ? 1.0 : 0.5;

    // The unevenness.
    float uneven = 0.0, patchy = 0.0;
    [branch]
    if (held < 1.0 && ws_shore.x + ws_shore.y > 0.0)
    {
        float has;
        float own = WS_OwnUneven(detailN, geomN, toWater, ao, terrain, foot, has);
        // (Ours: two sizes, turned against each other, so that it is not seen to come again. On a deck without its finest part: on smooth plate water draws itself together and its edge is round.)
        float rounder = terrain ? 0.0 : 4.6 - 2.4 * matt, by = terrain ? 1.0 : 0.6;
        float2 one = WS_ShorePicture.SampleLevel(WS_WaterSampler, WS_ShoreUv(at, q, which, 0, WS_SHORE_TURN, WS_SHORE_WIDE * by), max(log2(max(foot * 512.0 / (WS_SHORE_WIDE * by), 1e-3)), rounder)).rg;
        float2 two = WS_ShorePicture.SampleLevel(WS_WaterSampler, WS_ShoreUv(at, q, which, 1, WS_SHORE_TURN2, WS_SHORE_WIDE2 * by), max(log2(max(foot * 512.0 / (WS_SHORE_WIDE2 * by), 1e-3)), rounder - 1.4)).rg;
        float broadly = two.r * 2.0 - 1.0, finely = (terrain ? one.r : one.g) * 2.0 - 1.0;
        // (The surface's own has next to nothing that is wider than a hand or two, so of the broad part of ours some is always missing.)
        uneven = ws_shore.w < 1.5 ? own * 0.75 + broadly * 0.45 + finely * (0.62 * (1.0 - has)) : ws_shore.w < 2.5 ? own : broadly * 0.55 + finely * 0.62;
        uneven = clamp(uneven, -1.2, 1.2);
        // (The patches that shine out on the wet ground lie together in places, more than the shore is moved about: there the broad part counts for more.)
        patchy = ws_shore.w < 1.5 ? clamp(uneven * 0.8 + broadly * 0.4, -1.2, 1.2) : uneven;
    }

    float apart = shore - moves * uneven;
    float plain = smoothstep(fills, fills + 0.05, hollows) * level;
    puddle = lerp(plain, smoothstep(-soft, soft, apart), saturate(ws_shore.x * 2.5)) * seen;
    deep = lerp(plain, saturate(apart / 0.2), saturate(ws_shore.x * 2.5));

    // The margin: ground dark with water, and on it the places that lie low, wet enough to mirror. Few and faint at its outer side, more and stronger towards the water, till they run together in it.
    float near = ws_shore.y > 0.0 ? saturate(1.0 + (shore - 0.42 * reach * patchy) / reach) * saturate(wet * 4.0) * seen : 0.0;
    float blurs = min(along * 14.0, 1.0);
    float dark = smoothstep(0.0, 0.8, near), from = lerp(0.85, -0.8, near) - 0.3 * blurs, sheen = smoothstep(from, from + 0.55 + blurs, -patchy) * smoothstep(0.0, 0.35, near);

    output.base_color *= lerp(1.0, terrain ? lerp(0.55, 0.45, saturate(ws_shore.y)) : 0.85, max(puddle, dark));
    shallow = (1.0 - deep) * saturate(ws_shore.x * 2.5);
    // (All of the margin has a film of water on it that the surface's own bumps stand in: they carry a fine sheen, more of it towards the water.)
    output.gloss = lerp(output.gloss, max(output.gloss, 0.885), near * near * (0.75 - 0.35 * patchy));
    float one = along / soft;
    output.gloss = WS_ToWater(output.gloss, 0.91 + 0.035 * near, sheen, one);
    output.normal = normalize(lerp(output.normal, up, sheen * 0.65));
    output.gloss = lerp(lerp(output.gloss, 0.96 - 0.0076 * shallow, puddle), WS_ToWater(output.gloss, 0.96 - 0.0076 * shallow, puddle, one), saturate(ws_shore.x * 2.5));
    output.normal = normalize(lerp(output.normal, up, puddle * (0.97 - 0.07 * shallow)));
    output.ao = lerp(output.ao, 1.0, max(puddle, sheen) * 0.5);
    }

    [branch]
    if (ws_shore.z > 0.0 && puddle > 0.02)
    {
        float lost;
        float3 lean = WS_WaterLean(camRel, at, q, s, t, which, open, puddle * smoothstep(0.0, 0.6, deep), along, lost);
        output.normal = normalize(output.normal - lean * puddle);
        output.gloss -= min(lost, 1.0) * (1.0 - shallow) * 0.0076 * puddle;
    }
    // (The gloss of water is 0.9524 to 0.96, and no less whatever stirs it: the lighting may read from it that rain falls here, and how far to draw the mirrored picture out.)
#ifdef WS_RIP_LAYERS
    // The rings of rain (Ripples.hlsli, to be taken in before this file).
    [branch]
    if (ws_ripples.x > 0.0 && puddle > 0.02 && open > 0.02)
    {
        float still = output.gloss;
        WS_RainRings(camRel, up, terrain, puddle * smoothstep(0.0, 0.6, deep), open, output.normal, output.gloss);
        output.gloss = max(output.gloss, min(still, 0.9524));
    }
#endif
}
