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
// HOW IT IS SHARED OUT. Nearly all of a picture lies wholly in the moon's light or wholly out of it, and only the edges of shadows need every pixel looked at. So
// 1. PSMoonProbe looks at one pixel in each square of four by four, wherever the depths in the square are those of one plane, and at three where they are not (the nearest
//    thing, the furthest, and one between);
// 2. PSMoonTile asks of each square whether it and the eight round it all found the same. Then that is its answer. If not, its pixels are to be worked out. It joins the
//    cloud's small picture as well, once a square and not once a pixel;
// 3. PSMoonRaw works out half the pixels of those squares, as on a chessboard, each with its own share of the moon's disc;
// 4. PSMoonLay joins them, eight to a pixel, and lays the cloud over it.
// Nothing of the shadow is kept from one frame to the next, so nothing of it can lag, smear or be left behind: a door, a rotor or a ship going by throws the shadow of
// this very frame. Only the cloud and the far hills are carried on (MoonCloud.hlsl), and they hardly move.
//
// HOW SHARP ("Moon shadow sharpness", 0 to 2). At 1 it is as said above. Over 1 the edges are drawn for a narrower moon (moonTo.w), by the same shaders. Under 1 the four that end in Soft
// stand in for theirs. The moon is taken wider; the look into a square is spread over all of it, and those of nine squares are joined (PSMoonTileSoft), which makes a smooth picture of the
// shadow, a quarter as wide. Of the pixels a quarter are worked out in place of half, for fewer looks the lower it is, and laid over that picture for less and less: at 0.35 and under
// none is. Wherever looks are joined, each way of dealing them out has the same weight at every pixel, so that no dots are left to crawl when the camera moves.
//
// All places are metres from the camera along the axes of the world.

struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

cbuffer MoonPass : register(b0)
{
    float4 lens;            // as the sky's: how far the picture opens each way, and the two numbers that turn its depth into metres
    float4 right, up, back; // the camera's axes; right's w: moonTo.w as wide as the moon truly is, whatever the sharpness
    float4 moonTo;          // xyz: the way to the moon; w: the tangent of half its width in the sky
    float4 moonPlanet;      // xyz: the middle of the planet stood on; w: the radius of its low ground (0: there is none)
    float4 moonSun;         // xyz: the way to the sun; w: 1 while the game's shadow maps are drawn towards the moon
    float4 moonHow;         // x: how much the maps count, 0 to 1 (the walk has the rest); y: how strong the shadow is; z: 1 if there is the sky's pass to read; w: 1 if blocks are to be asked about
    float4 moonSize;        // the picture's width and height, and one over each
    float4 moonDial;        // (the Soft ones) x: how much the pixels worked out one by one count, the squares' looks having the rest; y, z: in how many places each of them asks how far off, and whether; w: how sharp, 0 to 1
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
Texture2D<float4> MoonCloud : register(t2);     // the sky's pass, a quarter as wide: r what the cloud lets through, g what the hills do, b how far off it is there along the camera's way, in 16 m (0 where nothing is drawn)
Texture2D<float> MoonRaw : register(t3);        // (PSMoonLay) what PSMoonRaw found: half as wide, the pixels of a chessboard
Texture2D<float4> MoonProbe : register(t4);     // (PSMoonTile) what PSMoonProbe found
Texture2D<float4> MoonTile : register(t5);      // (PSMoonRaw, PSMoonLay) what PSMoonTile made of it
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
    // (There is no neighbour outside the picture: read as if the last pixel went on there, it was as near as could be, and the outermost row faced the wrong way.)
    l = at.x < 1 ? -1e9 : l;
    a = at.y < 1 ? -1e9 : a;
    r = at.x > (int)moonSize.x - 2 ? -1e9 : r;
    b = at.y > (int)moonSize.y - 2 ? -1e9 : b;
    float3 x = abs(l - deep) < abs(r - deep) ? p - MoonPlace(at - int2(1, 0), l) : MoonPlace(at + int2(1, 0), r) - p;
    float3 y = abs(a - deep) < abs(b - deep) ? p - MoonPlace(at - int2(0, 1), a) : MoonPlace(at + int2(0, 1), b) - p;
    float3 n = cross(y, x);
    float size = length(n);
    n = size > 1e-12 ? n / size : -normalize(p);
    return dot(n, p) > 0.0 ? -n : n;
}

// Every pixel that is worked out has its own share of the moon's disc to look at, and those of a block of four by four are joined when the shadow is laid (PSMoonLay).
// The order keeps neighbours far apart on the disc. The even squares of the chessboard have 0 to 7.
static const float MoonOrder[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

// A place on a round disc, the `k`th of `of`, spread evenly over it; `turned`: the whole set turned, 1 once round. Each turn has its own distances from the middle too,
// and the turns go by a share of the circle that was sought out for eight of them together: dealt out less evenly, the wide soft edge of a far thing's shadow stood in bands.
float2 MoonSpot(uint k, uint of, float turned)
{
    float r = sqrt((k + turned) / of), a = 2.3999632 * k + turned * (8.0 * 0.548 * 6.2831853);
    float2 at;
    sincos(a, at.y, at.x);
    return at * r;
}

// Past everything in the game's shadow maps, while they are drawn towards the moon. 1 where none of them has the place. `first`: in how many places it is asked how far off
// what stands in the way is; `looks`: in how many whether anything does. `wider`: so many times as wide a moon. `soft`: a look into a square for the soft ones, its looks dealt
// out over a piece of the surface as well, which goes so far each way (goesX, goesY).
float MoonByMaps(float3 p, float3 n, float turned, uint first, uint looks, float wider, bool soft, float3 goesX, float3 goesY)
{
    float3 l = moonTo.xyz;
    float faces = max(dot(n, l), 0.05), lit = 1.0, left = 1.0, wide = moonTo.w * wider;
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
        // (Of a very wide moon the nearest map sees too little to each side for a shadow's edge that wide: the next is taken. By its own width, whoever asks: a look into a
        // square went to another map than the square's pixels, and missed what only the nearest has.)
        float most = 0.09 / across;
        if (c + 1 < count && right.w * 15.0 > most)
            continue;
        ax /= across;
        ay /= length(ay);

        // (A step on the disc or along the light, in the map's own measures: the map lies square to the light, so its places go by the one and its depth by the other.)
        float3 mx = mul(ax, (float3x3)m), my = mul(ay, (float3x3)m), ml = mul(l, (float3x3)m);
        float2 leans = -float2(dot(n, ax), dot(n, ay)) / faces;

        // How far off is what stands in the way? Looked for within the cone of lines that go from the place to the moon's disc.
        float off = 0.0, found = 0.0, reach = min(max(wide * 1500.0, texel * 1.5), most);
        float bias = texel * (1.0 + 1.5 * (1.0 - faces) / faces) + 0.0004 * length(p);
        place += ml * bias;
        float3 onX = 0.0, onY = 0.0;
        if (soft)
        {
            onX = mul(goesX, (float3x3)m);
            onY = mul(goesY, (float3x3)m);
        }

        [loop] for (uint k = 0; k < first; k++)
        {
            float2 at = MoonSpot(k, first, turned);
            // (Few places, and a wide moon: then more of them close by, where they find what throws the shadow of a rail.)
            at *= reach * dot(at, at) * (soft ? length(at) : 1.0);
            float out0 = length(at);
            float3 q = place + mx * at.x + my * at.y + ml * clamp(dot(leans, at), -3.0 * out0, 3.0 * out0);
            float before = (q.z - Maps.SampleLevel(Exact, float3(q.xy, c), 0)) / deep;
            if (before > 0.0 && before * wide + 1.5 * texel > out0)
            {
                off += before;
                found += 1.0;
            }
        }

        // The edge's width is the moon's, seen from there; never narrower than the map can show.
        float r = clamp(found > 0.0 ? wide * off / found : 0.0, texel * wider, most), here = 0.0;
        // (Nothing in the way anywhere round about, or something everywhere: then few looks tell as much as many.)
        uint many = found < 0.5 || found > first - 0.5 ? min(looks, 8) : looks;
        [loop] for (uint j = 0; j < many; j++)
        {
            uint which = j;
            if (soft)
            {
                // (24 looks, dealt out so that the first eight are spread over the disc by themselves: if those are all of one mind, they will do.)
                which = many > 8 ? (j & 7) * 3 + (j >> 3) : j;
                if (j == 8 && (here < 0.01 || here > 7.99))
                {
                    many = 8;
                    break;
                }
            }

            float2 at = MoonSpot(which, many, turned) * r;
            float3 q = place + mx * at.x + my * at.y + ml * clamp(dot(leans, at), -3.0 * r, 3.0 * r);
            if (soft)
            {
                float2 on = frac(float2(0.7549, 0.5698) * (which + 8.0 * turned) + 0.5) - 0.5;
                q += onX * on.x + onY * on.y;
            }

            here += Maps.SampleCmpLevelZero(Nearer, float3(q.xy, c), q.z);
        }

        lit -= left * counts * (1.0 - here / many);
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

// Where a place of the picture (in pixels, between them too) lies on the plane through p that faces n.
float3 MoonOnPlane(float2 at, float3 p, float3 n, float deep)
{
    float3 way = MoonPlace(int2(0, 0), 1.0) + right.xyz * (at.x * 2.0 * moonSize.z * lens.x) - up.xyz * (at.y * 2.0 * moonSize.w * lens.y);
    float down = dot(way, n);
    return way * clamp(dot(p, n) / (down < 0.0 ? min(down, -1e-6) : max(down, 1e-6)), 0.8 * deep, 1.25 * deep);
}

// How much of the moon's light reaches a place p that faces n. `turned`: which share of the moon's disc it looks at, 0 to 1, one of `shares`. The rest: as said of MoonByMaps.
// `stands`: where the walk begins.
float MoonReachesPlace(float3 p, float3 n, float3 stands, float turned, uint shares, uint first, uint looks, float wider, bool soft, float3 goesX, float3 goesY)
{
    float3 l = moonTo.xyz;
    float byMaps = 1.0, byWalk = 1.0, maps = moonSun.w > 0.5 ? moonHow.x : 0.0;
    [branch] if (maps > 0.0)
        byMaps = MoonByMaps(p, n, turned, first, looks, wider, soft, goesX, goesY);
    [branch] if (maps < 1.0)
    {
        // Each pixel of a block goes to a place of its own on the moon's disc: together they are its width.
        float3 side = normalize(cross(l, abs(l.x) < 0.7 ? float3(1, 0, 0) : float3(0, 1, 0)));
        float2 spot = MoonSpot((uint)(turned * shares), shares, 0.0) * moonTo.w;
        float3 way = normalize(l + side * spot.x + cross(l, side) * spot.y);
        byWalk = MoonByPicture(stands, n, way, frac(turned * 7.0 + 0.5));
        [branch] if (moonHow.w > 0.5 && byWalk > 0.0 && fallHead.x > 0.5)
            byWalk *= saturate(FallPastBlocksOn(stands, n, way * -1e6));
    }

    return lerp(byWalk, byMaps, maps);
}

// And what one pixel shows.
float MoonReaches(int2 at, float deep, float turned, uint shares, uint first, uint looks, float wider)
{
    float3 p = MoonPlace(at, deep);
    return MoonReachesPlace(p, MoonFaces(at, deep, p), p, turned, shares, first, looks, wider, false, 0.0, 0.0);
}

// The first look into a square for the soft ones: not what the pixel `at` alone shows but the whole of its square. `flat`: what is drawn in it is one plane, or as good as that: a joint between two
// slabs, a pixel high, stood as a row of dots where only every other square looked at it. Then p is its middle, and n the way it faces.
float MoonLooked(int2 at, float deep, float turned, bool flat, float3 p, float3 n)
{
    float2 mid = flat ? (at >> 2) * 4 + 1.5 : at;
    float3 stands = p;
    if (flat)
    {
        // (The walk goes by what the picture shows: so from what is drawn there, not from where the plane would have it.)
        int2 drawn = min((at >> 2) * 4 + 2, (int2)moonSize.xy - 1);
        stands = MoonPlace(drawn, MoonDeep(drawn));
    }
    else
        n = MoonFaces(at, deep, p);

    // (Not so far round a single pixel: beside a blade of grass its plane goes into the ground.)
    float wide = flat ? 2.5 : 1.0;
    float3 goesX = (MoonOnPlane(mid + float2(2, 0), p, n, deep) - p) * wide, goesY = (MoonOnPlane(mid + float2(0, 2), p, n, deep) - p) * wide;
    // (Many looks where part of the moon is hidden: with eight, the wide soft shadow of a far thing was blotchy, and the blotches changed as the camera turned.)
    return MoonReachesPlace(p, n, stands, turned, 4, 8, 24, 2.4 - 0.8 * moonDial.w, true, goesX, goesY);
}

// ---- 1. a look into each square of four by four pixels ----------------------------------------------------------------------------------

// (Which pixel: another place in each of the sixteen squares round about, and any four in a row or a column look at every column and every row of theirs: a thin upright strip is
// not stepped over by all of them.)
int MoonBetween(int2 tile)
{
    return ((tile.x + tile.y) & 3) + 4 * ((tile.x + 2 * tile.y + 1) & 3);
}

// r, g: the least and the most that was found (r over g: nothing is drawn there); b: what the first look found, a: what the one at the nearest thing did.
float4 MoonProbed(int2 tile, bool soft)
{
    int2 base = tile * 4;
    float drawn[16];
    [unroll] for (int g = 0; g < 4; g++)
    {
        int2 q = int2(g & 1, g >> 1) * 2;
        float4 four = Depth.GatherRed(Exact, (base + q + 1) * moonSize.zw);     // (their order: under left, under right, over right, over left)
        drawn[q.x + 4 * q.y + 4] = four.x;
        drawn[q.x + 4 * q.y + 5] = four.y;
        drawn[q.x + 4 * q.y + 1] = four.z;
        drawn[q.x + 4 * q.y] = four.w;
    }

    // (What the depth picture holds goes evenly across a plane: so the depths of one plane are a slope, found here by least squares, and what departs from it is another thing.)
    float most = 0.0, least = 1e9, mean = 0.0;
    float2 slope = 0.0;
    int nearest = 0, furthest = 0;
    [unroll] for (int k = 0; k < 16; k++)
    {
        float d = drawn[k];
        mean += d / 16.0;
        slope += d * (float2(k & 3, k >> 2) - 1.5) / 20.0;
        if (d > most)
        {
            most = d;
            nearest = k;
        }

        if (d > 0.0 && d < least)
        {
            least = d;
            furthest = k;
        }
    }

    [branch] if (most <= 0.0)
        return float4(1.0, 0.0, 1.0, 1.0);
    float off = 0.0;
    [unroll] for (int j = 0; j < 16; j++)
        off = max(off, abs(mean + dot(slope, float2(j & 3, j >> 2) - 1.5) - drawn[j]));
    bool broken = off > 0.002 * most, flat = !broken;
    float3 middle = 0.0, faces = 0.0;
    if (soft)
    {
        // (One over the distance goes evenly across a plane too: from it and its slope, the plane.)
        float2 half2 = 0.5 * moonSize.xy, spot = (base + 2.0 - half2) / half2 * lens.xy * float2(1, -1), goes = slope / lens.w * half2 / lens.xy * float2(1, -1);
        float one = (mean + lens.z) / lens.w;
        middle = (right.xyz * spot.x + up.xyz * spot.y - back.xyz) / abs(one);
        faces = right.xyz * goes.x + up.xyz * goes.y - back.xyz * (one - dot(spot, goes));
        faces /= max(length(faces), 1e-12);
        faces = dot(faces, middle) > 0.0 ? -faces : faces;
        float deep = 1.0 / abs(one);
        // (Not all in one plane, but no further from it than what is taken for the same face when the looks are joined.)
        flat = least > 0.0 && off < 0.03 * most && off / most * abs(dot(faces, middle)) < 0.004 * deep + 0.01;
        // (Taken from before the foremost of it, or a plane between a blade of grass and the ground lay under the ground, in the dark.)
        middle *= broken ? 1.0 - off / most : 1.0;
    }

    int turn = (tile.x & 3) + 4 * (tile.y & 3);
    float turned = (MoonOrder[turn] + 0.5) / 16.0;
    int between = MoonBetween(tile);
    int3 looks = int3(drawn[between] > 0.0 ? between : nearest, nearest, furthest);
    float lo = 1.0, hi = 0.0;
    float2 each = 1.0;
    int count = (soft ? !flat : broken) ? 3 : 1;
    [loop] for (int c = 0; c < count; c++)
    {
        int at = looks[c];
        int2 pixel = min(base + int2(at & 3, at >> 2), (int2)moonSize.xy - 1);
        // (Fewer looks than for an edge: nine squares have a say in whether one is all alike. And for a moon half as wide again: or the faint rim of a soft edge was missed, and cut off in steps.)
        float found;
        if (!soft)
            found = MoonReaches(pixel, MoonDeep(pixel), frac(turned + c * 0.375), 16, 8, 8, 1.6);
        else
        {
            // (Four ways of dealing out the looks, in each two by two squares: PSMoonTileSoft joins them evenly.)
            turned = ((tile.x & 1) + 2 * ((tile.x + tile.y) & 1) + 0.5) / 4.0;
            [branch] if (c == 0)
                found = MoonLooked(pixel, MoonDeep(pixel), turned, flat, flat ? middle : MoonPlace(pixel, MoonDeep(pixel)), faces);
            else
                found = MoonReaches(pixel, MoonDeep(pixel), turned, 4, 8, 8, 2.4 - 0.8 * moonDial.w);
        }

        lo = min(lo, found);
        hi = max(hi, found);
        if (c == 0)
            each = found;
        else if (c == 1)
            each.y = found;
    }

    return float4(lo, hi, each);
}

float4 PSMoonProbe(VOut i) : SV_Target { return MoonProbed((int2)i.pos.xy, false); }

float4 PSMoonProbeSoft(VOut i) : SV_Target { return MoonProbed((int2)i.pos.xy, true); }

// ---- 2. what each square has to do ------------------------------------------------------------------------------------------------------

static const float MoonWhole = 250.0 / 255.0;       // (what "all of it" is kept as in MoonTile.r; 1 there: the pixels are to be worked out)

// What was found in a square and in the eight round it, of those that looked at the same face, joined: the four ways of dealing out the looks have the same weight in it.
float MoonNine(int2 tile, int2 last)
{
    int between = MoonBetween(tile);
    int2 at = tile * 4 + int2(between & 3, between >> 2);
    float deep = MoonDeep(at), own = MoonProbe.Load(int3(tile, 0)).b;
    [branch] if (deep <= 0.0)
        return own;
    float3 p = MoonPlace(at, deep), n = MoonFaces(at, deep, p);
    float along = dot(p, n), one = along / deep, near = 0.004 * deep + 0.01;
    float goesX = 2.0 * moonSize.z * lens.x * dot(right.xyz, n), goesY = -2.0 * moonSize.w * lens.y * dot(up.xyz, n);
    float sum = 0.0, total = 0.0;
    [unroll] for (int k = 0; k < 9; k++)
    {
        int2 by = int2(k % 3, k / 3) - 1, from = clamp(tile + by, 0, last);
        int which = MoonBetween(from);
        int2 there = from * 4 + int2(which & 3, which >> 2);
        float d = MoonDeep(there), away = ((one + (there.x - at.x) * goesX + (there.y - at.y) * goesY) * d - along) / near;
        float counts = d > 0.0 ? (by.x == 0 ? 2.0 : 1.0) * (by.y == 0 ? 2.0 : 1.0) / (1.0 + away * away * away * away) : 0.0;
        sum += counts * MoonProbe.Load(int3(from, 0)).b;
        total += counts;
    }

    return sum / total;
}

// r: how much of the moon's light gets to all of this square, or 1 (or, of the soft ones, what is neither nought nor MoonWhole: what the looks found): not the same everywhere; g: what cloud and hills let through, times b; b: 1 if that is known here;
// a: 1 if things at very different distances meet here under a cloud's edge, and it must be taken from the squares that lie as far off as the pixel.
float4 MoonTiled(int2 tile, bool soft)
{
    int2 last = (int2)((moonSize.xy + 3.0) * 0.25) - 1;
    float lo = 1.0, hi = 0.0, mine = moonHow.z > 0.5 ? MoonCloud.Load(int3(tile, 0)).b : 0.0;
    float sum = 0.0, total = 0.0, dark = 1.0, light = 0.0, near = 1e9, far = 0.0;
    float maps = moonSun.w > 0.5 ? moonHow.x : 0.0;
    [unroll] for (int k = 0; k < 9; k++)
    {
        int2 by = int2(k % 3, k / 3) - 1;
        int3 at = int3(clamp(tile + by, 0, last), 0);
        float2 found = MoonProbe.Load(at).rg;
        if (found.x <= found.y)
        {
            lo = min(lo, found.x);
            hi = max(hi, found.y);
        }

        [branch] if (moonHow.z > 0.5)
        {
            float4 cloud = MoonCloud.Load(at);
            if (cloud.b > 0.0)
            {
                // (The game's maps have the hills in them, as far as they reach. The weights of three by three have each of the four turns of a block of two by two alike.)
                float passes = cloud.r * lerp(cloud.g, 1.0, maps), other = (cloud.b - mine) / (0.0125 + 0.045 * mine);
                float w = (by.x == 0 ? 2.0 : 1.0) * (by.y == 0 ? 2.0 : 1.0) / (1.0 + other * other);
                sum += passes * w;
                total += w;
                dark = min(dark, passes);
                light = max(light, passes);
                near = min(near, cloud.b);
                far = max(far, cloud.b);
            }
        }
    }

    float4 o;
    // (Neither wholly lit nor wholly dark is an edge as well: nine that all found one eighth stood as a square of its own in the soft rim.)
    bool edge = hi - lo > 3.5 / 255.0 || (hi > 3.5 / 255.0 && lo < 251.5 / 255.0);
    // (What is no edge is all of it or nothing. Given what the looks had found, a crack of light of one part in a hundred on a dark side, a pixel wide, stood there as a dotted row of whole squares.)
    o.r = lo > hi ? MoonWhole : edge ? 1.0 : lo + hi > 1.0 ? MoonWhole : 0.0;
    o.b = moonHow.z > 0.5 ? (mine > 0.0 ? 1.0 : 0.0) : 1.0;
    o.g = moonHow.z > 0.5 ? o.b * sum / max(total, 1e-6) : 1.0;
    o.a = light - dark > 0.04 && far > near * 1.15 ? 1.0 : 0.0;
    [branch] if (soft && edge && lo <= hi)
        o.r = clamp(MoonNine(tile, last), 1.0 / 250.0, 249.0 / 250.0) * MoonWhole;
    return o;
}

float4 PSMoonTile(VOut i) : SV_Target { return MoonTiled((int2)i.pos.xy, false); }

float4 PSMoonTileSoft(VOut i) : SV_Target { return MoonTiled((int2)i.pos.xy, true); }

// ---- 3. the edges -----------------------------------------------------------------------------------------------------------------------

float PSMoonRaw(VOut i) : SV_Target
{
    int2 at = (int2)i.pos.xy;
    at.x = min(at.x * 2 + (at.y & 1), (int)moonSize.x - 1);
    float whole = MoonTile.Load(int3(at >> 2, 0)).r;
    [branch] if (whole < 0.99)
        return whole / MoonWhole;
    float deep = MoonDeep(at);
    [branch] if (deep <= 0.0)
        return 1.0;
    return MoonReaches(at, deep, (MoonOrder[(at.x & 3) + 4 * (at.y & 3)] + 0.5) / 8.0, 8, 20, 24, 1.0);     // (eight by 24, as even as sixteen by 16)
}

bool MoonEdge(float kept) { return kept > 0.5 / 255.0 && kept < MoonWhole - 0.5 / 255.0; }

// For the soft ones: four pixels of each square, no two in one row or column. So any four by four pixels have one of each of them, as evenly to every side as can be, and each of the four has its
// own share of the disc. They are kept side by side, two by two for a square.
static const int2 MoonFour[4] = { int2(0, 1), int2(2, 0), int2(1, 3), int2(3, 2) };

float PSMoonRawSoft(VOut i) : SV_Target
{
    int2 kept = (int2)i.pos.xy;
    int which = (kept.x & 1) + 2 * (kept.y & 1);
    int2 at = min((kept >> 1) * 4 + MoonFour[which], (int2)moonSize.xy - 1);
    float whole = MoonTile.Load(int3(at >> 2, 0)).r;
    [branch] if (!MoonEdge(whole))
        return whole / MoonWhole;
    float deep = MoonDeep(at);
    [branch] if (deep <= 0.0)
        return 1.0;
    return MoonReaches(at, deep, (which + 0.5) / 4.0, 4, (uint)moonDial.y, (uint)moonDial.z, 2.4 - 1.4 * moonDial.w);
}

// ---- 4. all of it laid ------------------------------------------------------------------------------------------------------------------

struct MoonLaid
{
    float moon : SV_Target0;    // how much of the moon's light gets there
    float sun : SV_Target1;     // (only while the maps are the moon's) how much of the sun's does: what the game's own picture of that should hold
};

// The eight of a block that were worked out joined, of those that lie on the same face.
float MoonJoined(int2 at, float deep)
{
    float3 p = MoonPlace(at, deep), n = MoonFaces(at, deep, p);
    // (How far each lies from the plane of this one: a line of sight goes evenly from pixel to pixel, so its share of the way out of the plane does too.)
    float along = dot(p, n), one = along / deep, near = 0.004 * deep + 0.01;
    float goesX = 2.0 * moonSize.z * lens.x * dot(right.xyz, n), goesY = -2.0 * moonSize.w * lens.y * dot(up.xyz, n);
    float sum = 0.0, count = 0.0, least = 1e9, nearest = 1.0;
    [unroll] for (int k = 0; k < 8; k++)
    {
        int y = (k >> 1) - 2, x = (k & 1) * 2 - 2;
        x += (at.x + x + at.y + y) & 1;
        int2 there = at + int2(x, y);
        float d = MoonDeep(there), away = abs((one + x * goesX + y * goesY) * d - along);
        int2 kept = clamp(there, 0, (int2)moonSize.xy - 1);
        float found = MoonRaw.Load(int3(kept.x >> 1, kept.y, 0));
        if (d > 0.0 && away < near)
        {
            sum += found;
            count += 1.0;
        }

        if (d > 0.0 && away < least)
        {
            least = away;
            nearest = found;
        }
    }

    return count > 0.0 ? sum / count : nearest;
}

// And for the soft ones, x: what was found, y: how much there was to go by. `single`: the four of a block that were worked out one by one; else the four squares round about, as they lie to the pixel.
float2 MoonOfFour(int2 at, float deep, float3 p, float3 n, bool single)
{
    float along = dot(p, n), one = along / deep, near = 0.004 * deep + 0.01;
    float goesX = 2.0 * moonSize.z * lens.x * dot(right.xyz, n), goesY = -2.0 * moonSize.w * lens.y * dot(up.xyz, n);
    float2 spot = (at + 0.5) * 0.25 - 0.5, part = frac(spot);
    int2 last = ((int2)moonSize.xy + 3) / 4 - 1, first = at - 2;
    float sum = 0.0, total = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        int2 there;
        float w = 1.0, found;
        if (single)
        {
            // (The one place in the block that lies in its own square as the kth of the four does.)
            there = first + ((MoonFour[k] - first) & 3);
            found = MoonRaw.Load(int3((there >> 2) * 2 + int2(k & 1, k >> 1), 0));
            w = all(there >= 0) && all(there < (int2)moonSize.xy) ? 1.0 : 0.0;
        }
        else
        {
            int2 by = int2(k & 1, k >> 1), from = clamp((int2)floor(spot) + by, 0, last);
            int between = MoonBetween(from);
            there = from * 4 + int2(between & 3, between >> 2);
            found = MoonTile.Load(int3(from, 0)).r / MoonWhole;
            w = (by.x ? part.x : 1.0 - part.x) * (by.y ? part.y : 1.0 - part.y);
        }

        float d = MoonDeep(there), away = ((one + (there.x - at.x) * goesX + (there.y - at.y) * goesY) * d - along) / near;
        float counts = d > 0.0 ? w / (1.0 + away * away * away * away) : 0.0;
        sum += counts * found;
        total += counts;
    }

    return float2(sum / max(total, 1e-6), total);
}

float MoonSoftly(int2 at, float deep)
{
    float3 p = MoonPlace(at, deep), n = MoonFaces(at, deep, p);
    float2 found = MoonOfFour(at, deep, p, n, false);
    // (A rail or a mast that hardly any of the four fell on: what was found at the nearest thing in its own square, if it is that; else at what is not.)
    [branch] if (found.y < 0.1)
    {
        int2 tile = at >> 2;
        float2 mid = (tile * 4 + 2) * moonSize.zw, step = moonSize.zw;
        float4 a = max(max(Depth.GatherRed(Exact, mid - step), Depth.GatherRed(Exact, mid + step)), max(Depth.GatherRed(Exact, mid + float2(step.x, -step.y)), Depth.GatherRed(Exact, mid + float2(-step.x, step.y))));
        float nearest = abs(lens.w / (max(max(a.x, a.y), max(a.z, a.w)) + lens.z));
        float4 own = MoonProbe.Load(int3(tile, 0));
        float mine = deep < nearest * 1.03 + 0.05 ? own.a : abs(own.a - own.r) > abs(own.a - own.g) ? own.r : own.g;
        found.x = lerp(mine, found.x, found.y * 10.0);
    }

    [branch] if (moonDial.x > 0.0)
    {
        float2 fine = MoonOfFour(at, deep, p, n, true);
        found.x = lerp(found.x, fine.x, moonDial.x * saturate(fine.y * 10.0));
    }

    return found.x;
}

MoonLaid MoonAllLaid(VOut i, bool soft)
{
    int2 at = (int2)i.pos.xy;
    MoonLaid o;
    o.moon = 1.0;
    o.sun = 1.0;
    float deep = MoonDeep(at);
    [branch] if (deep <= 0.0)
        return o;

    [branch] if (moonHow.y > 0.0)
    {
        float4 tile = MoonTile.Load(int3(at >> 2, 0));
        float reaches = tile.r / MoonWhole;
        [branch] if (soft ? MoonEdge(tile.r) : tile.r > 0.99)
            reaches = soft ? MoonSoftly(at, deep) : MoonJoined(at, deep);

        // The cloud and the hills.
        [branch] if (moonHow.z > 0.5 && reaches > 0.0)
        {
            float2 cloud = 0.0;
            [branch] if (tile.a < 0.5)
                cloud = MoonTile.SampleLevel(Smooth, i.uv, 0).gb;
            else
            {
                float2 size = floor((moonSize.xy + 3.0) * 0.25), spot = i.uv * size - 0.5, part = frac(spot);
                float mine = deep / 16.0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    int2 by = int2(k & 1, k >> 1);
                    int3 from = int3(clamp((int2)floor(spot) + by, 0, (int2)size - 1), 0);
                    float other = (MoonCloud.Load(from).b - mine) / (0.0125 + 0.045 * mine);
                    cloud += MoonTile.Load(from).gb * (((by.x ? part.x : 1.0 - part.x) * (by.y ? part.y : 1.0 - part.y) + 0.01) / (1.0 + other * other));
                }
            }

            if (cloud.y > 1e-5)
                reaches *= saturate(cloud.x / cloud.y);
        }

        o.moon = lerp(1.0, saturate(reaches), moonHow.y);
    }

    // While the maps are the moon's they say nothing of the sun. It is down for everything near by (that is when they are turned), and still
    // shines on a far peak or a ship high up: wherever the line to it clears the planet's low ground.
    [branch] if (moonPlanet.w > 0.0)
    {
        float3 rel = MoonPlace(at, deep) - moonPlanet.xyz;
        float along = dot(rel, moonSun.xyz);
        if (along < 0.0)
            o.sun = smoothstep(moonPlanet.w, moonPlanet.w * 1.002, length(rel - along * moonSun.xyz));
    }

    return o;
}

MoonLaid PSMoonLay(VOut i) { return MoonAllLaid(i, false); }

MoonLaid PSMoonLaySoft(VOut i) { return MoonAllLaid(i, true); }
