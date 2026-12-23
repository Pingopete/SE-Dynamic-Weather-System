// How water lies on metal (PuddleShore.hlsli is for earth, rock and concrete; it takes this file in and asks it for every deck, roof and block of metal).
//
// Metal has next to no height of its own. Its normals are flat but for seams, ribs and rivets, and its ao is one all over; what it has is gloss: dull where grime and wear sit and along the seams, and
// smooth between. And water is not held by it as by earth: it draws itself together. So the shore goes in wide round lobes, with no fringe; it is pulled out along seams and over grime, which water
// wets, and stands back from what is smooth; each block is dished a little by its welds and has a shallow pool of its own. Beside the shore stand smaller pools by themselves; about it lies a film that
// draws back in one front, held longer where the metal is dull, with a sheen that fades to the dry metal; and close to there are beads on what it has left.
//
// The noise is another one than the earth's, and costs no picture: the small waves of the water (blue and alpha of WS_ShorePicture) are ninety smooth sines with nothing finer in them, read here seven
// metres wide, and the pools and beads are round drops worked out one to a square.

#ifndef WS_DECK_LOOK
#define WS_DECK_LOOK 5      // for looking at: 0 as earth; 1 round pools, film and beads; 2 plate by plate; 3 by the metal's own gloss, grime and scratches; 4 the best of them together, in use on the floor with a tread;
                            // 5 as 4, but on smooth metal its edges are broken up along the grime and scratches as in 3 (on the floor with a tread it is 4): the one in use, by the owner's choice of 23 December 2026
#endif

// How glossy and how much of a metal the whole of a surface's own pictures are on the mean (their smallest size, one point for all of it): what calls WS_Shore puts it here, 0 where that is not known.
#define WS_DECK_ASKS
#define WS_DECK_GLOSS 0.36
static float WS_ownGloss = 0.0, WS_ownMetal = 0.0;

// Whether a surface is metal or painted smooth. By the mean of both, for a whole block must be the one or the other: asked of each pixel by itself, the panels of inner walls and the blocks of machines,
// which have next to no metalness, went to and fro between the two and flickered as one walked, and the rusty, mossy and striped skins, metal in flecks, had two kinds of shore mixed on one plate.
// (The game's pictures, gloss and metalness on the mean: armour, panels and machines 0.4 and more, the one is enough; dull metal, rust and worn paint, 0.08 to 0.35 and 0.19 or more; concrete 0.19
// and 0.00, wood 0.31 and 0.12 at most, moss 0.26 and 0.16, dust 0.29 and 0.01, stripes 0.19 and 0.04.)
bool WS_IsDeck()
{
    return WS_ownGloss > WS_DECK_GLOSS || WS_ownMetal > 0.18;
}

#if WS_DECK_LOOK == 5
// Whether a surface is the floor with a tread (InteriorWall), one answer for a whole block: a steep mark stands at one and the same place of that floor's normal picture, and nothing steep there in that of
// any armour or painted plate. (Blue of the picture, asked for with a pixel of a 256th of it, so that the game's texture quality makes no difference; read from the game's files: at most 0.90 on the floor
// in all skins but gold, silver and digital camouflage, which are next to flat; 0.99 and more on all plates of armour.)
#define WS_DECK_TREAD(picture, with, uv_) ((picture).SampleGrad(with, uv_, float2(0.00390625, 0.0), float2(0.0, 0.00390625)).z < 0.95)
#define WS_DECK_MARK float2(0.71680, 0.68555)
static bool WS_ownTread = false;
#endif

#if WS_DECK_LOOK == 1
#define DECK_DISH 0.0
#define DECK_LOBES 0.20
#define DECK_OWN 0.0
#define DECK_SEAM 0.04
#define DECK_FILM_OWN 0.0
#define DECK_DROPS 1.0
#elif WS_DECK_LOOK == 2
#define DECK_DISH 0.9
#define DECK_LOBES 0.07
#define DECK_OWN 0.0
#define DECK_SEAM 0.25
#define DECK_FILM_OWN 0.0
#define DECK_DROPS 0.3
#elif WS_DECK_LOOK == 3
#define DECK_DISH 0.0
#define DECK_LOBES 0.06
#define DECK_OWN 0.6
#define DECK_SEAM 0.10
#define DECK_FILM_OWN 2.2
#define DECK_DROPS 0.3
#elif WS_DECK_LOOK == 5
#define DECK_DISH 0.75
#define DECK_LOBES 0.10
#define DECK_OWN (WS_ownTread ? 0.10 : 0.6)
#define DECK_SEAM 0.20
#define DECK_FILM_OWN (WS_ownTread ? 0.7 : 2.2)
#define DECK_DROPS 0.7
#else
#define DECK_DISH 0.75
#define DECK_LOBES 0.10
#define DECK_OWN 0.10
#define DECK_SEAM 0.20
#define DECK_FILM_OWN 0.7
#define DECK_DROPS 0.7
#endif
#ifndef DECK_LEFT
#define DECK_LEFT 0.75      // 5: how many of the places for a drop outside the film's front have one, at the most
#endif

// Water that stands by itself, one drop at most to a square `wide` metres across: how far inside it a place is, metres (less than nothing: beside it), and the way out from its middle in yz.
// `most`: how many of the squares have one, 0 to 1.
float3 WS_DeckDrop(float2 q, float wide, float most, uint goes, float2 sizes)
{
    float2 at = q / wide, set = floor(at);
    uint2 c = (uint2)(int2)set & goes;
    uint h = c.x * 73856093u ^ c.y * 19349663u;
    h ^= h >> 13;
    h *= 0x5bd1e995u;
    h ^= h >> 15;
    float4 r = float4((h >> uint4(0, 6, 12, 18)) & 63u) / 63.0;
    // (Each shrinks to nothing where there are to be fewer of them, and none reaches out of its square.)
    float big = lerp(sizes.x, sizes.y, r.x * r.x) * wide * saturate((most - r.w) * 5.0);
    float2 off = (at - set - 0.5 - (r.yz - 0.5) * 0.3) * wide;
    float far = max(length(off), 1e-4);
    return float3(big > 0.0 ? big - far : -1.0, off / far);
}

// In place of what WS_Shore does for earth. `shore`: how far inside the water by the wide hollows alone, metres, as there; `plainly`: how much of a puddle there is by the plain rule, which
// "Puddle edge roughness" at 0 keeps to; `along`, `foot`, `across`: how much of the surface a pixel covers. False: dry and out of reach.
bool WS_ShoreDeck(float3 at, float2 q, float3 s, float3 t, int which, float3 up, float3 geomN, float3 detailN, float3 toWater, float shore, float wide, float wet, float dryGloss, float along, float foot,
    float across, float seen, float plainly, inout float held, out float puddle, out float deep, out float shallow, inout MaterialOutputInterface output)
{
    puddle = deep = shallow = 0.0;
    float edge = ws_shore.x * min(1.0, wide * 0.25), reach = clamp(ws_shore.y * 0.8, 1e-3, 0.3 * wide), soft = 0.004 + 0.6 * along, by = saturate(ws_shore.x * 2.5);
    // (The most that all below can move it, so that what is kept for the next frame is never wrong; and the plain rule's puddle has a soft edge of its own.)
    float most = edge * (DECK_DISH * 1.05 + DECK_LOBES * 2.0 + DECK_OWN * 0.4 + DECK_SEAM);
    [branch]
    if (shore < -most - max(reach * 1.4, edge > 1e-3 ? 0.7 : 0.0) - soft - 0.05 * wide * (1.0 - by))
    {
        held = 0.0;
        return false;
    }
    held = shore > edge * (DECK_DISH * 0.45 + DECK_LOBES * 2.0 + DECK_OWN * 0.2) + 0.25 + soft + (0.15 + 0.06 * wide) * (1.0 - by) ? 1.0 : 0.5;

    // The metal's own: how dull (grime, wear, the seams' floor), and how steep (seams, ribs, rivets).
    float3 tilt = detailN - geomN * dot(detailN, geomN);
    float fades = 1.0 / (1.0 + foot * foot * 40000.0), dull = clamp(0.45 - dryGloss, -0.2, 0.4) * fades, seam = saturate(length(tilt) * 3.0 - 0.1) * fades;
    float apart = shore, film = 0.0, near = 0.0, bead = 0.0, brim = 0.0;
    float2 out_ = 0.0;
    [branch]
    if (held < 1.0)
    {
        uint goes = which < 0 ? 63u : 0xffffu;
        float2 waves = (WS_ShorePicture.SampleLevel(WS_WaterSampler, WS_ShoreUv(at, q, which, 1, WS_SHORE_TURN2, 7.3), max(log2(max(foot * 512.0 / 7.3, 1e-3)), 1.0)).ba * 2.0 - 1.0) * WS_WAVE_RANGE;
        // (`on`: metres along the surface, in the first layer's lay; whole rounds of 64 beads to its width.)
        float2 on = WS_ShoreUv(at, q, which, 0, WS_SHORE_TURN, WS_SHORE_WIDE) * WS_SHORE_WIDE;
        float2 small = (WS_ShorePicture.SampleLevel(WS_WaterSampler, on / WS_SHORE_WIDE, max(log2(max(foot * 512.0 / WS_SHORE_WIDE, 1e-3)), 2.0)).ba * 2.0 - 1.0) * WS_WAVE_RANGE;
        float smooth_ = apart + edge * waves.x * DECK_LOBES;
        apart += edge * (clamp(waves.x + small.x * 0.08, -2.0, 2.0) * DECK_LOBES + dull * DECK_OWN + seam * DECK_SEAM);
#if WS_DECK_LOOK != 1 && WS_DECK_LOOK != 3
        [branch]
        if (which >= 0)
        {
            // (Each block a plate that has sagged between its welds, some more than others.)
            float block = 1.0 / max(length(ws_entries[which].row0.xyz), 1e-3);
            float2 in_ = q / block, set = floor(in_), p = (in_ - set) * 2.0 - 1.0, sinks = 1.0 - p * p;
            apart += (sinks.x * sinks.y * (0.5 + WS_Hash(float3(set, 5.0), 65536.0)) - 0.45) * DECK_DISH * min(block / 2.5, 1.0) * edge;
        }
#endif
        // Pools that stand by themselves beside the shore, fewer and smaller further out; round, pushed a little out of shape, and grown into the shore where they touch it.
        float solid = apart;
        out_ = -float2(dot(toWater, s), dot(toWater, t));
        [branch]
        if (edge > 1e-3 && abs(apart + 0.26) < 0.44)
        {
        float2 bent = on + small * 0.022;
        float beside = saturate(1.0 + apart / 0.7);
        float3 pool = WS_DeckDrop(bent, WS_SHORE_WIDE / 4.0, beside * 0.75 * DECK_DROPS, goes, float2(0.08, 0.30)), less = WS_DeckDrop(bent.yx + 0.137 * WS_SHORE_WIDE, WS_SHORE_WIDE / 11.0, beside * 0.6 * DECK_DROPS, goes, float2(0.08, 0.32));
#if WS_DECK_LOOK == 5
        // (Small ones have their edge from the metal too, and none stands on what is dull through and through.)
        pool.x += WS_ownTread ? 0.0 : dull * 0.10;
        less.x += WS_ownTread ? 0.0 : dull * 0.05 - max(dull - 0.12, 0.0) * 0.4;
#endif
        float drop = max(pool.x, less.x), neck = max(0.05 - abs(apart - drop), 0.0);
        float2 way = pool.x > less.x ? pool.yz : less.zy;
        out_ = drop > apart ? WS_SHORE_TURN * way.x + float2(-WS_SHORE_TURN.y, WS_SHORE_TURN.x) * way.y : out_;
        apart = max(apart, drop) + neck * neck * 5.0;
        }

        // The film: from the shore as far as the metal holds it, further where it is dull or a seam leads it, and drawn back in round lobes.
        near = ws_shore.y > 0.0 ? saturate(1.0 + max(solid / reach, apart / reach - 0.42) + min(dull * DECK_FILM_OWN + seam * 0.5 + waves.y * 0.22, 0.5)) * saturate(wet * 4.0) * seen : 0.0;
        near = saturate(near + small.y * 0.012 * near);
        film = smoothstep(0.49, 0.62 + min(along / reach, 0.4), near);

        // Beads, close to.
        float close = saturate(2.0 - across / 0.0012);
#if WS_DECK_LOOK == 5
        // Water that drew back leaves drops: on smooth metal just outside the film's front, most where that has gone back furthest, fewer and smaller further out. Each is drawn along the scratch or seam it
        // touches; dull, grimy metal keeps a film and no drops.
        float left = saturate(1.0 + smooth_ / (1.3 * reach));
        [branch]
        if (close > 0.0 && film < 1.0 && (WS_ownTread ? near > 0.02 : left > 0.0 && ws_shore.y > 0.0))
        {
            float many = WS_ownTread ? saturate(near * 1.5) * saturate(1.0 - dull * 3.0) * DECK_DROPS * 0.7 : left * saturate(0.62 - waves.y * 0.7) * DECK_LEFT * saturate(wet * 4.0);
            float3 one = WS_DeckDrop(WS_ownTread ? on : on + small * 0.006, WS_SHORE_WIDE / (WS_ownTread ? 64.0 : 32.0), many, goes, WS_ownTread ? float2(0.08, 0.33) : float2(0.05, 0.05 + 0.17 * left));
            one.x += WS_ownTread ? 0.0 : min(saturate(dull * 16.0) + seam, 1.0) * 0.004 - max(dull - 0.10, 0.0) * 0.12;
            float half_ = 0.5 * (WS_ownTread ? across : foot);
            bead = smoothstep(-half_, half_, one.x) * close * (1.0 - film) * (WS_ownTread ? 1.0 : seen);
#else
        [branch]
        if (close > 0.0 && near > 0.02 && film < 1.0)
        {
            float3 one = WS_DeckDrop(on, WS_SHORE_WIDE / 64.0, saturate(near * 1.5) * saturate(1.0 - dull * 3.0) * DECK_DROPS * 0.7, goes, float2(0.08, 0.33));
            bead = smoothstep(-0.5 * across, 0.5 * across, one.x) * close * (1.0 - film);
#endif
            [flatten]
            if (bead > 0.0)
            {
                out_ = WS_SHORE_TURN * one.y + float2(-WS_SHORE_TURN.y, WS_SHORE_TURN.x) * one.z;
                brim = bead * 0.8 * saturate(1.0 - one.x / 0.006);
            }
        }
        brim = max(brim, saturate(1.6 - across / 0.0007) * by * saturate(1.0 - abs(apart - 0.003) / 0.004) * 0.15);
    }
    puddle = lerp(plainly, smoothstep(-soft, soft, apart), by) * seen;
    deep = lerp(plainly, saturate(apart / 0.2), by);
    shallow = (1.0 - deep) * by;

    output.base_color *= lerp(1.0, 0.85, max(max(puddle, bead), film * 0.6));
    output.gloss = lerp(output.gloss, max(output.gloss, 0.70), smoothstep(0.1, 0.55, near));
    output.gloss = WS_ToWater(output.gloss, 0.922 + 0.01 * smoothstep(0.55, 1.0, near), film, 0.12);
    output.normal = normalize(lerp(output.normal, up, film * (0.35 + 0.4 * near)));
    output.gloss = lerp(lerp(output.gloss, 0.96, puddle), WS_ToWater(output.gloss, 0.96 - 0.0076 * shallow, puddle, along / soft), by);
    output.gloss = WS_ToWater(output.gloss, 0.95, bead, 0.5);
    output.normal = normalize(lerp(output.normal, up, max(puddle * (0.97 - 0.05 * shallow), bead * 0.9)));
    output.normal = normalize(output.normal + (s * out_.x + t * out_.y) * brim);
    output.ao = lerp(output.ao, 1.0, max(puddle, film) * 0.5);
    return true;
}
