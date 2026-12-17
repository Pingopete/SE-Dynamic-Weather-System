// The shadows thrown by the light of a planet or a moon in the night sky (MoonShadow.cs). Stands by itself: it needs neither the sky's
// text nor the weather, since it is wanted most where there is neither, on a moon without air.
//
// For each pixel: how much of the moon's light reaches what is drawn there, 0 to 1, past what stands in the way. Two ways of finding it,
// and moonHow.x says how much of each is taken:
// - From the game's own shadow maps, when they are drawn towards the moon in place of the sun. Everything the game draws into them throws a
//   true shadow: blocks, characters, trees, rocks, the ground. The edge is as soft as the moon is wide in the sky.
// - By walking the line to the moon, while the maps are still the sun's: past the blocks of the grids near by (FallShadow.hlsl), past what
//   the picture itself shows close to the place, and, from the sky's own pass (MoonCloud.hlsl), past the hills.
// The shadow of the cloud comes from that pass too, for both.
//
// All places are metres from the camera along the axes of the world.

struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

cbuffer MoonPass : register(b0)
{
    float4 lens;            // as the sky's: how far the picture opens each way, and the two numbers that turn its depth into metres
    float4 right, up, back; // the camera's axes
    float4 moonTo;          // xyz: the way to the moon; w: the tangent of half its width in the sky
    float4 moonPlanet;      // xyz: the middle of the planet stood on; w: the radius of its low ground (0: there is none)
    float4 moonSun;         // xyz: the way to the sun; w: 1 while the game's shadow maps are drawn towards the moon
    float4 moonHow;         // x: how much the maps count, 0 to 1 (the walk has the rest); y: how strong the shadow is; z: 1 if there is the sky's pass to read; w: 1 if blocks are to be asked about
    float4 moonSize;        // the picture's width and height, and one over each
};

// (The game's own settings for its shadow maps, bound as it binds them: Shadows/Csm.hlsli.)
cbuffer CSM : register(b4)
{
    matrix CascadeMatrix[8];
    matrix CascadeMatrixExtruded[8];
    float4 SplitDist[2];
    float4 CascadeScale[8];
    float ResolutionInv;
    float ZBias;
    int CascadeCount;
    uint ValidCascades;
};

Texture2D<float> Depth : register(t1);
Texture2D<float4> MoonCloud : register(t2);     // the sky's pass, half as wide: r what the cloud lets through, g what the hills do, b 1 where anything is drawn
Texture2D<float> MoonRaw : register(t3);        // (PSMoonLay) what PSMoonRaw found
Texture2DArray<float> Maps : register(t8);
SamplerState Smooth : register(s0);
SamplerState Exact : register(s1);
SamplerComparisonState Nearer : register(s2);   // 1 where the place is no further from the light than what the map has, between its four places

#include "FallShadow.hlsl"

VOut VSMoon(uint id : SV_VertexID)
{
    VOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

// How far off what a pixel shows is, along the camera's own way; 0 where nothing is drawn.
float MoonDeep(int2 at)
{
    float drawn = Depth.Load(int3(clamp(at, 0, (int2)moonSize.xy - 1), 0));
    return drawn <= 0.0 ? 0.0 : abs(lens.w / (drawn + lens.z));
}

// And where it is.
float3 MoonPlace(int2 at, float deep)
{
    float2 uv = (at + 0.5) * moonSize.zw;
    return (right.xyz * ((uv.x * 2.0 - 1.0) * lens.x) + up.xyz * ((1.0 - uv.y * 2.0) * lens.y) - back.xyz) * deep;
}

// Which way the surface there faces, from the pixels beside it: on each axis from the neighbour that is nearer to it in depth, so that at the
// edge of a thing it is that thing's own face.
float3 MoonFaces(int2 at, float deep, float3 p)
{
    float l = MoonDeep(at - int2(1, 0)), r = MoonDeep(at + int2(1, 0)), a = MoonDeep(at - int2(0, 1)), b = MoonDeep(at + int2(0, 1));
    float3 x = abs(l - deep) < abs(r - deep) ? p - MoonPlace(at - int2(1, 0), l) : MoonPlace(at + int2(1, 0), r) - p;
    float3 y = abs(a - deep) < abs(b - deep) ? p - MoonPlace(at - int2(0, 1), a) : MoonPlace(at + int2(0, 1), b) - p;
    float3 n = cross(y, x);
    float size = length(n);
    n = size > 1e-12 ? n / size : -normalize(p);
    return dot(n, p) > 0.0 ? -n : n;
}

// Each of the sixteen pixels of a block of four by four has its own share of the moon's disc to look at, and the sixteen are joined when
// the shadow is laid (PSMoonLay). The order keeps neighbours far apart on the disc.
static const float MoonOrder[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

// A place on a round disc, the `k`th of `of`, spread evenly over it; `turned`: the whole set turned, 1 once round.
float2 MoonSpot(uint k, uint of, float turned)
{
    float r = sqrt((k + 0.5) / of), a = 2.3999632 * k + turned * 6.2831853;
    float2 at;
    sincos(a, at.y, at.x);
    return at * r;
}

// Past everything in the game's shadow maps, while they are drawn towards the moon. 1 where none of them has the place.
float MoonByMaps(float3 p, float3 n, float turned)
{
    float3 l = moonTo.xyz;
    float faces = max(dot(n, l), 0.05), lit = 1.0, left = 1.0, wide = moonTo.w;
    int count = min(CascadeCount, 8);
    [loop] for (int c = 0; c < count; c++)
    {
        if (left < 0.01)
            break;
        if ((ValidCascades & (1u << c)) == 0)
            continue;
        matrix m = CascadeMatrix[c];
        float3 place = mul(float4(p, 1.0), m).xyz;
        if (any(place != saturate(place)))
            continue;
        float3 ax = float3(m[0][0], m[1][0], m[2][0]), ay = float3(m[0][1], m[1][1], m[2][1]), az = float3(m[0][2], m[1][2], m[2][2]);
        float across = length(ax), deep = length(az), texel = ResolutionInv / across;      // (of the map to a metre; metres to one of its places)

        // (A map covers a box, far longer than it is wide, whose end away from the light is close behind what the camera sees. It counts for less and
        // less towards the sides of its box and that end, and the next wider map takes over.)
        float2 side = min(place.xy, 1.0 - place.xy);
        float counts = saturate(min(min(side.x, side.y), (1.0 - place.z) / deep * across) * 10.0);
        // (Of a very wide moon the nearest map sees too little to each side for a shadow's edge that wide: the next is taken.)
        float most = 0.09 / across;
        if (c + 1 < count && wide * 15.0 > most)
            continue;
        ax /= across;
        ay /= length(ay);

        // How far off is what stands in the way? Looked for within the cone of lines that go from the place to the moon's disc.
        float off = 0.0, found = 0.0, reach = min(max(wide * 1500.0, texel * 1.5), most);
        float bias = texel * (1.0 + 1.5 * (1.0 - faces) / faces) + 0.0004 * length(p);
        [loop] for (uint k = 0; k < 12; k++)
        {
            float2 at = MoonSpot(k, 12, turned);
            at *= reach * dot(at, at);
            float out0 = length(at);
            float3 o = ax * at.x + ay * at.y;
            o += l * (clamp(-dot(n, o) / faces, -3.0 * out0, 3.0 * out0) + bias);
            float3 q = mul(float4(p + o, 1.0), m).xyz;
            float before = (q.z - Maps.SampleLevel(Exact, float3(q.xy, c), 0)) / deep;
            if (before > 0.0 && before * wide + 1.5 * texel > out0)
            {
                off += before;
                found += 1.0;
            }
        }

        // The edge's width is the moon's, seen from there; never narrower than the map can show.
        float r = clamp(found > 0.0 ? wide * off / found : 0.0, texel, most), here = 0.0;
        [loop] for (uint j = 0; j < 16; j++)
        {
            float2 at = MoonSpot(j, 16, turned) * r;
            float3 o = ax * at.x + ay * at.y;
            o += l * (clamp(-dot(n, o) / faces, -3.0 * r, 3.0 * r) + bias);
            float3 q = mul(float4(p + o, 1.0), m).xyz;
            here += Maps.SampleCmpLevelZero(Nearer, float3(q.xy, c), q.z);
        }

        lit -= left * counts * (1.0 - here / 16.0);
        left *= 1.0 - counts;
    }

    return lit;
}

// Past what the picture itself shows close by: for the small things near the camera that no map of blocks has, people, plants, stones.
float MoonByPicture(float3 p, float3 n, float3 l, float turned)
{
    float away = length(p), far = clamp(away * 0.3, 0.5, 12.0);
    float3 from = p + n * (0.004 * away + 0.01);
    [loop] for (int k = 0; k < 20; k++)
    {
        float along = (k + 0.2 + 0.8 * turned) / 20.0;
        along *= along;
        float3 q = from + l * (far * along);
        float deep = -dot(q, back.xyz);
        if (deep < 0.05)
            break;
        float2 at = float2(dot(q, right.xyz) / (deep * lens.x) * 0.5 + 0.5, 0.5 - dot(q, up.xyz) / (deep * lens.y) * 0.5);
        if (any(at != saturate(at)))
            break;
        float there = MoonDeep((int2)(at * moonSize.xy)), behind = deep - there;
        if (there > 0.0 && behind > 0.002 * away + 0.01 && behind < 0.35 + 0.12 * far * along)
            return smoothstep(0.75, 1.0, along);
    }

    return 1.0;
}

float PSMoonRaw(VOut i) : SV_Target
{
    int2 at = (int2)i.pos.xy;
    float deep = MoonDeep(at);
    if (deep <= 0.0)
        return 1.0;
    float3 p = MoonPlace(at, deep), n = MoonFaces(at, deep, p), l = moonTo.xyz;
    float turned = (MoonOrder[(at.x & 3) + 4 * (at.y & 3)] + 0.5) / 16.0;

    float byMaps = 1.0, byWalk = 1.0, maps = moonSun.w > 0.5 ? moonHow.x : 0.0;
    [branch] if (maps > 0.0)
        byMaps = MoonByMaps(p, n, turned);
    [branch] if (maps < 1.0)
    {
        // Each pixel of a block goes to a place of its own on the moon's disc: together they are its width.
        float3 side = normalize(cross(l, abs(l.x) < 0.7 ? float3(1, 0, 0) : float3(0, 1, 0)));
        float2 spot = MoonSpot((uint)(turned * 16.0), 16, 0.0) * moonTo.w;
        float3 way = normalize(l + side * spot.x + cross(l, side) * spot.y);
        byWalk = MoonByPicture(p, n, way, frac(turned * 7.0 + 0.5));
        [branch] if (moonHow.w > 0.5 && byWalk > 0.0 && fallHead.x > 0.5)
            byWalk *= saturate(FallPastBlocksOn(p, n, way * -1e6));
    }

    return lerp(byWalk, byMaps, maps);
}

struct MoonLaid
{
    float moon : SV_Target0;    // how much of the moon's light gets there
    float sun : SV_Target1;     // (only while the maps are the moon's) how much of the sun's does: what the game's own picture of that should hold
};

MoonLaid PSMoonLay(VOut i)
{
    int2 at = (int2)i.pos.xy;
    MoonLaid o;
    o.moon = 1.0;
    o.sun = 1.0;
    float deep = MoonDeep(at);
    if (deep <= 0.0)
        return o;
    float3 p = MoonPlace(at, deep), n = MoonFaces(at, deep, p);

    // The sixteen of a block joined, of those that lie on the same face.
    float sum = 0.0, count = 0.0, near = 0.004 * deep + 0.01;
    [loop] for (int y = -2; y < 2; y++)
    {
        [loop] for (int x = -2; x < 2; x++)
        {
            int2 there = at + int2(x, y);
            float d = MoonDeep(there);
            [branch] if (d > 0.0 && abs(dot(MoonPlace(there, d) - p, n)) < near)
            {
                sum += MoonRaw.Load(int3(clamp(there, 0, (int2)moonSize.xy - 1), 0));
                count += 1.0;
            }
        }
    }

    float reaches = count > 0.0 ? sum / count : MoonRaw.Load(int3(at, 0));

    // The cloud and the hills, from the sky's smaller pass (as PSLay reads the sun's).
    [branch] if (moonHow.z > 0.5)
    {
        float2 cell = moonSize.zw;
        float4 all = MoonCloud.SampleLevel(Smooth, i.uv + cell, 0) + MoonCloud.SampleLevel(Smooth, i.uv - cell, 0)
            + MoonCloud.SampleLevel(Smooth, i.uv + float2(cell.x, -cell.y), 0) + MoonCloud.SampleLevel(Smooth, i.uv + float2(-cell.x, cell.y), 0);
        if (all.b > 0.01)
        {
            // (The game's maps have the hills in them, as far as they reach.)
            float maps = moonSun.w > 0.5 ? moonHow.x : 0.0;
            reaches *= all.r / all.b * lerp(all.g / all.b, 1.0, maps);
        }
    }

    o.moon = lerp(1.0, saturate(reaches), moonHow.y);

    // While the maps are the moon's they say nothing of the sun. It is down for everything near by (that is when they are turned), and still
    // shines on a far peak or a ship high up: wherever the line to it clears the planet's low ground.
    float3 rel = p - moonPlanet.xyz;
    float along = dot(rel, moonSun.xyz);
    if (moonPlanet.w > 0.0 && along < 0.0)
        o.sun = smoothstep(moonPlanet.w, moonPlanet.w * 1.002, length(rel - along * moonSun.xyz));
    return o;
}
