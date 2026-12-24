// The haze that hard rain throws up: what is seen of the splashes further off than they are drawn one by one.
//
// (This text comes after that of the falling drops, RainDrops.hlsl, and goes by its light, its map of the rain and its shelter. Spray.cs runs it.)
//
// Over every surface that rain lands on lies a layer of fine drops, thick at the surface and thinner upwards by the same share for every so many centimetres. Straight down next to nothing is seen of it; along the
// ground the look goes through metres of it. No steps are taken through it: over a flat surface what a look goes through is the layer's own depth over the sine of the angle it meets the surface at, and what a look
// goes through that passes over the surface at some height, before a wall, a man's legs, or on past the edge of a hill or a roof, is the same, less by how high it passes there.
//
// Over the planet's own ground it is not the picture that says where it lies, but the maps of the ground round the camera (FallGround, straight down): the picture has the grass, and with a surface found at every blade the haze stood up
// from each in a streak. So the look is followed over that ground, wherever the camera is turned and whether the ground under it is in the picture or not, and only what is solid ends it: grass and what else is low on the ground does not.
//
//   CSSprayLand   for each place of those maps: how high the ground is, and how deep the layer lies on it.
//   CSSprayFrom   for each sixteen pixels: how far off what is solid there is, how flat it is looked at, and how deep the layer lies on it (decks, roofs and floors), and how much of that over the ground the look goes through (SprayAlong). The layer stands for the drops that land there and are NOT drawn as
//                 splashes (SprayDrawn, the same sum as thins the splashes): none at one's feet, more as they thin out, so the one grows out of the other with no ring to be seen.
//   CSSprayWork   which parts of the picture have any of it on what is seen there or up to so many places further down: only for those are the next two sums done.
//   CSSprayNear   for each of them, which of it and the next three down the picture has most.
//   CSSprayLight  how much of it is before each of them: over its own surface, or over one further down the picture that the look has passed; and what light comes from it.
//   CSSprayTiles  which parts of the picture have any; only those are drawn.
//   VSSpray, PSSpray  laid over the picture, each pixel from those of the sixteens that lie as far off as it does.

cbuffer SprayFrame : register(b2)
{
    float4 spraySize;       // xy: the picture, pixels; zw: the small pictures
    float4 sprayLook;       // x: the height over which the layer thins to about a third, metres; y: how deep it lies in the heaviest rain (1: that hides about two thirds of what lies under it, seen from straight above); z, w: it fades out between these, metres
    float4 sprayReach;      // which of the drops are drawn as splashes: as splashReach (Splashes.hlsl)
    float4 sprayFoot;       // xyz: from the camera to where the curtain of rain it is in meets the ground, metres; w: how much more of it there is in a full gust, as a share
    float4 sprayMore;       // x: 1 when the game's pictures of the surfaces are to hand; y: 1 while any of the grids is under way; z: the sea's radius from the planet's middle, metres (0: none known); w: how hard it rains where the map of the rain says nothing, 0 to 1
    float4 sprayDials;      // x: how light it is itself; y: how it goes with the rain (SprayRain); z: how much of the gusts' sheets is taken out of the rain it goes by, 0 to 1; w: what is left of it in a lull, as a share
    float4 sprayGrades;     // x: how slowly it comes in where the splashes thin out (a power, 1: just as they leave off); y: how much of its glow towards the sun
};

#define SPRAY_CELL 4                // pixels to a place of the small pictures, each way
#define SPRAY_TILE 8                // and places of those to a tile
static const float SprayLeast = 0.015;       // what hides less than this of what is behind it is left out: nobody sees it, and from above it would be all over the picture
static const float SprayBacks = 0.22;        // metres: a layer higher than this is looked for no further back along the look than one so high (SprayBack goes by a level surface, and over tens of metres no country is level)
static const float SprayLongest = 60.0;     // so many times the layer's height a look goes through it at the most

Texture2D<float4> SprayLies : register(t78);        // the game's GBuffer1. a: what the surface is, as this plugin marks it (SplashLies in Splashes.hlsl): a third for all that grows
Texture2D<uint> SprayFrom : register(t79);          // see SprayPacked
Texture2D<float3> SprayGives : register(t80);       // the light that comes from it
Texture2D<float> SprayHides : register(t81);        // and how much it hides of what is behind it
StructuredBuffer<uint> SprayTiles : register(t82);     // the tiles to be worked out, or those to be drawn
Texture2D<float> SprayAny : register(t80);          // for each tile: the most of it on anything there
Texture2DArray<float2> SprayLand : register(t81);   // the ground round the camera, seen straight from above, in places of a metre and of four. x: how high it is over the camera, metres; y: how deep the layer lies on it (CSSprayLand)
Texture2D<float4> SprayPasses : register(t81);      // for each place of the picture, of what lies over the ground: x: how much the look goes through; y: how far off that is on the mean, metres; z: how deep it lies where the look comes down (for the checks)
RWTexture2DArray<float2> SprayLandOut : register(u0);
RWTexture2D<float4> SprayPassesOut : register(u2);
Texture2D<float> SprayGusty : register(t80);        // how gusty it is round the camera, seen along the falling rain: SPRAY_GUSTS metres to a place (CSSprayGusts)
RWTexture2D<snorm float> SprayGustyOut : register(u0);
RWTexture2D<uint> SprayFromOut : register(u0);
RWTexture2D<unorm float> SprayAnyOut : register(u1);
RWTexture2D<float3> SprayGivesOut : register(u0);
RWTexture2D<unorm float> SprayHidesOut : register(u1);
RWStructuredBuffer<uint> SprayTilesOut : register(u0);
RWByteAddressBuffer SprayOrders : register(u1);     // what the card is told to draw: how many corners, how many tiles

// One over how far ahead what is solid is, 16 bits; the sine of the angle it is looked at, by its logarithm, 7 bits (1 to a hundred and twenty-eighth); how deep the layer is, by its root, 7 bits, 1: the deepest there can
// be; and 2 bits for CSSprayNear: how many places further down the picture the one is that has most of the next few. 0: nothing solid.
uint SprayPacked(float near, float sine, float deep)
{
    float deepest = sprayLook.y * (1.0 + sprayFoot.w);
    return (f32tof16(near) << 16) | ((uint)(saturate(-log2(max(sine, 1e-4)) / 7.0) * 127.0 + 0.5) << 9) | ((uint)(sqrt(saturate(deep / max(deepest, 1e-6))) * 127.0 + 0.5) << 2);
}

struct SprayAt { float near, sine, deep; };

SprayAt SprayUnpacked(uint p)
{
    SprayAt a;
    a.near = f16tof32(p >> 16);
    a.sine = exp2(((p >> 9) & 127) * (-7.0 / 127.0));
    a.deep = ((p >> 2) & 127) * (1.0 / 127.0);
    a.deep *= a.deep * sprayLook.y * (1.0 + sprayFoot.w);
    return a;
}

// One over how far ahead whatever is solid is, at a pixel: over a flat surface that goes evenly across the picture. 0: nothing there.
float SprayNear(int2 pixel)
{
    float depth = Depth.Load(int3(clamp(pixel, 0, (int2)spraySize.xy - 1), 0));
    return depth > 0.0 ? abs((depth + lens.z) / lens.w) : 0.0;
}

// The way a pixel looks, as the camera has it: to the right, up, and one metre ahead.
float3 SprayWay(float2 pixel)
{
    return float3((pixel / spraySize.xy * 2.0 - 1.0) * float2(1.0, -1.0) * lens.xy, 1.0);
}

float3 SprayWorld(float3 v) { return right.xyz * v.x + up.xyz * v.y - back.xyz * v.z; }

// The pixel in the middle of a place of the small pictures.
int2 SprayPixel(int2 place) { return place * SPRAY_CELL + SPRAY_CELL / 2; }

// What share of the drops that land so far off is drawn as splashes. (SplashThins, Splashes.hlsl; whatever the controls for the splashes themselves say.)
float SprayDrawn(float away)
{
    float full = min(sprayReach.x / max(away, 0.01), 1.0), close = min(sprayReach.z / max(away, 0.01), 1.0);
    return min(max(full * full, sprayReach.y * close * close * close * close), 1.0) * saturate((sprayReach.w - away) / (0.45 * sprayReach.w));
}

// How high a place (from the camera, along the world's axes) is over the ground, metres, by the maps of it, and how well that is known. False where there is no map.
bool SprayOver(float3 at, out float over, out float rough)
{
    over = 0.0;
    rough = 0.3;
    bool known = false;
    [loop] for (uint m = FALL_NOW * 2; m < FALL_NOW * 2 + 2 && !known; m++)
    {
        [branch] if (fallLies[m].x > 0.5)
        {
            float4 from = float4(at, 1.0);
            float3 on = float3(dot(fallMap[m * 3], from), dot(fallMap[m * 3 + 1], from), dot(fallMap[m * 3 + 2], from));
            [branch] if (all(on.xy >= 0.5) && all(on.xy < FALL_PLACES - 0.5))
            {
                float top = FallGround.SampleLevel(Smooth, float3(on.xy / FALL_PLACES, m), 0);       // (evenly between the places: on a slope the next one is metres higher)
                known = true;
                over = top > -2000.0 ? on.z - top - ((m & 1) != 0 ? 2.0 : 0.5) : 100.0;      // (the maps have the ground so much too low: RainTops, Sunk)
                rough = (m & 1) != 0 ? 0.35 : 0.15;
            }
        }
    }
    return known;
}

// Are there maps of the ground to go by, and is it known what of the picture is ground?
bool SprayHasLand() { return sprayMore.x > 0.5 && fallLies[FALL_STRAIGHT * 2 + 1].x > 0.5; }

// The way the ground faces round a place, over sixteen metres, by the coarse map: how a hillside lies. The picture itself cannot say it where grass stands on it, and says it in facets where the ground is bare.
float3 SprayLeans(float3 at, uint way)
{
    uint m = way * 2 + 1;
    float3 faces = fallsUp.xyz;
    [branch] if (fallLies[m].x > 0.5)
    {
        float4 from = float4(at, 1.0);
        float2 on = float2(dot(fallMap[m * 3], from), dot(fallMap[m * 3 + 1], from));
        [branch] if (all(on >= 3.0) && all(on < FALL_PLACES - 3.0))
        {
            float3 uv = float3(on / FALL_PLACES, m), e = float3(2.0 / FALL_PLACES, 0.0, 0.0);
            float4 tops = float4(FallGround.SampleLevel(Smooth, uv + e.xyz, 0), FallGround.SampleLevel(Smooth, uv - e.xyz, 0), FallGround.SampleLevel(Smooth, uv + e.yxz, 0), FallGround.SampleLevel(Smooth, uv - e.yxz, 0));
            if (min(min(tops.x, tops.y), min(tops.z, tops.w)) > -2000.0)       // (a hole in it, or the sea: as if level)
                faces = normalize(fallMap[m * 3 + 2].xyz - fallMap[m * 3].xyz * (0.25 * (tops.x - tops.y)) - fallMap[m * 3 + 1].xyz * (0.25 * (tops.z - tops.w)));
        }
    }
    return faces;
}

#define SPRAY_GUSTS 4.0
#define SPRAY_GUSTS_WIDE 128.0

// The gusts, worked out for a net of places round the camera and not for each place of the picture: on a screen of 3840 by 2160 one for thirty, and the smallest of the gusts are eight times as wide as its meshes.
[numthreads(8, 8, 1)]
void CSSprayGusts(uint3 id : SV_DispatchThreadID)
{
    float2 q = (id.xy + 0.5 - SPRAY_GUSTS_WIDE * 0.5) * SPRAY_GUSTS;
    SprayGustyOut[id.xy] = WsGustSignal(fallsSide.xyz * q.x + fallsNorth.xyz * q.y + sprayFoot.xyz + herePos.xyz - gusty.xyz);
}

// How much of it there is with so much rain, 1: in the hardest. (sprayDials.y under 1: more of it in lighter rain, over 1: less. None without rain at any.)
float SprayRain(float many)
{
    return sprayDials.y == 1.0 ? many * sqrt(many) : many > 0.0 ? pow(many, 1.5 * sprayDials.y) : 0.0;
}

// How deep the layer lies at a place (from the camera, along the world's axes) by how hard it rains there and how it blows, whatever keeps the rain off.
float SprayWets(float3 at, float sine, float deep)
{
    // How hard it rains there. (A little more than in step with how many drops there are: in light rain they are small as well as few.)
    float3 p = float3(dot(at, fallsSide.xyz), dot(at, fallsNorth.xyz), dot(at, fallsUp.xyz));
    float many = falls.z > 0.5 ? DropsFor(DropFallen(p)) : sprayMore.w;
    float2 q = p.xy - falls.xy * (p.z * 0.9 * rooms.z);
    float gust = 0.0;
    [branch] if (max(sprayFoot.w, sprayDials.z) > 0.001)
        gust = SprayGusty.SampleLevel(Smooth, q / (SPRAY_GUSTS * SPRAY_GUSTS_WIDE) + 0.5, 0);
    [branch] if (sprayDials.z > 0.001 && falls.z > 0.5)
    {
        // (Even, whatever the gusts do: the rain as it is without the sheets they make in it. As RainIn has those, in Sky.cs; where a lull has left next to none there is nothing to go by, and so it is.)
        float rain = RainMap.SampleLevel(Smooth, saturate(0.5 + q / (2.0 * RainReach())), 0).r / max(tall.y, 0.01);
        many = DropsFor(saturate(rain / lerp(1.0, max(1.0 + gusty.w * lasts.z * 1.6 * gust, 0.2), sprayDials.z)));
        deep *= 1.0 + 0.3 * sprayDials.z;       // (as much of it on the whole as with the gusts, of which the strong ones make more than the lulls take away)
    }
    deep *= SprayRain(many);
    [branch] if (deep * (1.0 + sprayFoot.w) < SprayLeast * max(sine, 1.0 / SprayLongest))
        return 0.0;         // (too little to be seen in the fullest gust: near the camera, and from above)

    // With the gusts: that of the sheet of falling rain that lands there, as thickens the sheet in the air (RainIn in Sky.cs). So it is the same pattern, at the same place and moment.
    [branch] if (sprayFoot.w > 0.001)
        deep *= max(1.0 + sprayFoot.w * gust, sprayDials.w);
    return deep < SprayLeast * max(sine, 1.0 / SprayLongest) ? 0.0 : deep;         // (too little to be seen: the shelter need not be asked)
}

// How much of it is left by what keeps the rain off a place, on a surface that faces `normal`. `what`: as SprayLies has it.
float SprayOpen(float3 at, float3 normal, float what)
{
    float deep = 1.0;

    // Does the rain get there? What stands on the ground, or is dug into it, may have ground over it.
    [branch] if (what < 0.15)
    {
        float over, rough;
        [branch] if (SprayOver(at + normal, over, rough) && over < -1.5)
            return 0.0;
    }

    // Then past the blocks. (Asked just off the surface, clear of the part of a block that has the face: as for a splash.)
    [branch] if (fallHead.x > 0.5)
    {
        float3 clear = at;
        int count = (int)(fallHead.x + 0.5);
        [loop] for (int e = 0; e < count; e++)
        {
            float3 cell = FallInCells(e, at);
            [branch] if (all(cell > -0.4) && all(cell < fallBox[e].xyz + 0.4))
            {
                float3 leaves = FallTurned(e, normal) / max(fallSpeed[e].w, 1e-3), open = cell + leaves * 0.03125;
                if (FallLevelAt(e, open) + FallLevelAt(e, cell - leaves * 0.03125) + FallLevelAt(e, cell - leaves * 0.15625) + FallLevelAt(e, cell - leaves * 0.28125) == 0)
                    continue;
                float gone = 0.03125;
                [loop] for (int k = 0; k < 3 && FallLevelAt(e, open) > 0; k++)
                {
                    open += leaves * 0.125;
                    gone += 0.125;
                }
                clear = at + normal * (gone / max(fallSpeed[e].w, 1e-3));

                // It is thrown up from a ship under way as from any deck, and rides with it; but the faster she goes the sooner the wind has it off her.
                [branch] if (sprayMore.y > 0.5)
                    deep *= saturate(1.3 - length(fallSpeed[e].xyz) / 20.0);
                break;
            }
        }
        [branch] if (FallProjection[0].x != 0.0)
            deep *= FallProjectedDrops(clear, normal);
        else
            deep *= FallPastBlocks(clear, fallGoes[FALL_NOW].xyz);
    }
    return deep;
}

float SprayDeep(float3 at, float3 normal, float sine, float what, float deep)
{
    deep = SprayWets(at, sine, deep);
    [branch] if (deep > 0.0)
        deep *= SprayOpen(at, normal, what);
    return deep;
}

// What there is of it at such a distance: what is not drawn as splashes, and it fades out far off.
float SprayStands(float away)
{
    float left = max(1.0 - SprayDrawn(away), 0.0);
    if (sprayGrades.x != 1.0)
        left = pow(left, sprayGrades.x);
    return sprayLook.y * left * smoothstep(sprayLook.w, sprayLook.z, away);
}

#define SPRAY_LAND_FINE 1.0
#define SPRAY_LAND_COARSE 4.0
#define SPRAY_LAND_NEAR 36.0        // metres: up to here the ground is by the fine map alone, and from SPRAY_LAND_FAR on by the coarse one
#define SPRAY_LAND_FAR 50.0

// The ground round the camera and the layer on it. The places are those of the maps of the ground, which stand still in the world: so nothing swims as the camera moves, and all this is worked out for 32768 places whatever the screen.
[numthreads(8, 8, 1)]
void CSSprayLand(uint3 id : SV_DispatchThreadID)
{
    uint m = FALL_STRAIGHT * 2 + id.z;
    float4 r0 = fallMap[m * 3], r1 = fallMap[m * 3 + 1], r2 = fallMap[m * 3 + 2];
    float place = id.z == 0 ? SPRAY_LAND_FINE : SPRAY_LAND_COARSE;
    float top = fallLies[m].x > 0.5 ? FallGround.Load(int4(id.xy, m, 0)) : -1e4;
    bool hole = top <= -2000.0;
    float high = hole ? -200.0 : top + (id.z == 0 ? 0.5 : 2.0) - r2.w;     // (the maps have the ground so much too low: RainTops, Sunk)
    float deep = 0.0;
    [branch] if (!hole)
    {
        // (Straight down: the three rows stand square to one another.)
        float2 on = id.xy + 0.5;
        float3 at = r0.xyz * ((on.x - r0.w) * place * place) + r1.xyz * ((on.y - r1.w) * place * place) + r2.xyz * high;
        float away = length(at);
        deep = SprayStands(away) * lerp(0.5, 0.85, saturate((away - 8.0) / 30.0));       // (grass breaks the drops' fall, and near by it is seen to be grass: as much on the whole as over a field when it still went by the picture)
        if (id.z == 1)
        {
            float2 side = min(on, FALL_PLACES - on) * place;
            deep *= saturate((min(side.x, side.y) - 6.0) / 24.0);      // (the end of the map)
        }
        if (sprayMore.z > 0.0)
            deep *= saturate(length(at - planet.xyz) - sprayMore.z + 0.5);        // (the sea's floor)
        [branch] if (deep > 1e-5)
        {
            float3 normal = SprayLeans(at, FALL_STRAIGHT);
            deep *= smoothstep(0.35, 0.75, dot(normal, fallsUp.xyz));      // (water runs off what is steep)
            deep = SprayWets(at, 0.125 / SprayLongest, deep);
            [branch] if (deep > 0.0)
            {
                // What stands over it. (A place of four metres goes by the driest of four parts of it.)
                float open = 1.0;
                uint parts = id.z == 0 ? 1 : 4;
                [loop] for (uint k = 0; k < parts && open > 0.0; k++)
                {
                    float3 there = at + (parts > 1 ? r0.xyz * (((k & 1) * 2.0 - 1.0) * place) + r1.xyz * (((k >> 1) * 2.0 - 1.0) * place) : 0.0);
                    float over, rough;
                    if (SprayOver(there + fallsUp.xyz, over, rough))
                        open = min(open, smoothstep(-3.0, -1.5, over));      // (a hillside to windward)
                    open = min(open, SprayOpen(there, fallsUp.xyz, 1.0));
                }
                deep *= open;
            }
        }
    }
    SprayLandOut[id] = float2(high, deep);
}

// A look over that ground: where it begins on each of the two maps, and how it goes over them, a metre at a time.
struct SprayLook { float2 fine, fineGoes, coarse, coarseGoes; float rises; bool near; };

SprayLook SprayLookAlong(float3 dir)
{
    const uint f = FALL_STRAIGHT * 2, c = f + 1;
    SprayLook l;
    l.near = fallLies[f].x > 0.5;
    l.fine = float2(fallMap[f * 3].w, fallMap[f * 3 + 1].w) / FALL_PLACES;
    l.fineGoes = float2(dot(fallMap[f * 3].xyz, dir), dot(fallMap[f * 3 + 1].xyz, dir)) / FALL_PLACES;
    l.coarse = float2(fallMap[c * 3].w, fallMap[c * 3 + 1].w) / FALL_PLACES;
    l.coarseGoes = float2(dot(fallMap[c * 3].xyz, dir), dot(fallMap[c * 3 + 1].xyz, dir)) / FALL_PLACES;
    l.rises = dot(fallMap[c * 3 + 2].xyz, dir);
    return l;
}

// How high the look is over the ground `t` metres on, and how deep the layer lies there.
float2 SprayUnder(SprayLook l, float t)
{
    float2 on = l.fine + l.fineGoes * t;
    float2 side = min(on, 1.0 - on);
    float fine = l.near ? smoothstep(SPRAY_LAND_FAR, SPRAY_LAND_NEAR, t * length(l.fineGoes) * FALL_PLACES * SPRAY_LAND_FINE) * saturate(min(side.x, side.y) * 32.0 - 0.25) : 0.0;
    float2 land = 0.0;
    [branch] if (fine < 1.0)
        land = SprayLand.SampleLevel(Smooth, float3(l.coarse + l.coarseGoes * t, 1.0), 0);
    [branch] if (fine > 0.0)
        land = lerp(land, SprayLand.SampleLevel(Smooth, float3(on, 0.0), 0), fine);
    return float2(l.rises * t - land.x, land.y);
}

// What a look goes through between two places of it, `a` and `b` metres on: over ground that goes evenly between them. `into`: x the layer's own depths, y how much of it, z that times how far off.
void SprayPiece(float a, float b, float2 at0, float2 at1, float t0, float t1, float counts, inout float3 into, inout float lowest)
{
    [branch] if (b <= a || counts <= 0.0)
        return;
    float2 from = lerp(at0, at1, (a - t0) / (t1 - t0)), to = lerp(at0, at1, (b - t0) / (t1 - t0));
    float2 high = max(float2(from.x, to.x), 0.0) / sprayLook.x, thick = exp(-high);
    lowest = min(lowest, min(high.x, high.y) - log(counts));
    float x = high.y - high.x;
    float path = counts * (b - a) / sprayLook.x * (abs(x) < 0.02 ? 0.5 * (thick.x + thick.y) : (thick.x - thick.y) / x);
    float deep = dot(float2(from.y, to.y), thick) / max(thick.x + thick.y, 1e-20);
    into += float3(path, path * deep, path * deep * 0.5 * (a + b));
}

#define SPRAY_STEPS 28
#define SPRAY_FIRST 3.0
#define SPRAY_FURTHER 1.1765       // (240 metres in all)

// Whether what grows at a place, `over` metres over the ground, is a trunk or a bush and no grass: that stands on, higher than grass gets, as far off. (The game's pictures of the surfaces have one mark for all that grows.)
bool SprayStandsOn(float3 at, float over)
{
    float3 above = DropInView(at + fallsUp.xyz * (max(1.3, over + 0.4) - over));
    [branch] if (above.z < 0.3)
        return false;
    float near = SprayNear((int2)floor((0.5 + float2(0.5, -0.5) * above.xy / (above.z * lens.xy)) * spraySize.xy));
    return near > 0.0 && abs(1.0 / near - above.z) < 0.6;
}

// How much of the layer over the ground a look goes through. `solid`: how far off what is seen is, metres, and `low`: whether that is ground or grows on it, so that if it does not stand high it does not end the look: the ground does.
// `grows`: it is no bare ground.
float4 SprayAlong(float3 dir, float solid, bool low, bool grows)
{
    SprayLook l = SprayLookAlong(dir);
    float passes = 0.0, further = 8.0;       // (and how many times as far off as what is seen the look goes on past it at the most)
    [branch] if (low)
    {
        float over = SprayUnder(l, min(solid, 240.0)).x;
        // (What is seen well under the ground of the map is the wall of a cave or a tunnel: that ends it.)
        passes = (1.0 - smoothstep(0.9, 1.6, over)) * smoothstep(-3.0, -1.5, over);
        [branch] if (grows && passes > 0.0 && solid < 240.0)
        {
            // (A trunk ends it, but for a little at its foot: the grass before it has that much of the haze behind it.)
            if (SprayStandsOn(dir * solid, over))
                further = 1.4;
        }
    }
    float3 through = 0.0;
    float lowest = 1e3, under = 0.0, t0 = 0.0, t1 = SPRAY_FIRST, ends = 0.0;
    float2 at0 = SprayUnder(l, 0.0);
    bool been = at0.x > 0.0;
    [loop] for (int n = 0; n < SPRAY_STEPS; n++)
    {
        float2 at1 = SprayUnder(l, t1);
        [branch] if (at0.x > 0.0 || at1.x > 0.0)
        {
            float meets = saturate(at0.x / (at0.x - at1.x + (at0.x == at1.x ? 1.0 : 0.0)));
            float a = at0.x < 0.0 ? lerp(t0, t1, meets) : t0, b = at1.x < 0.0 ? lerp(t0, t1, meets) : t1;
            // (Past a crest that it went under by a hand's breadth the look goes on, less and less: the map knows the crest no better than that.)
            float counts = saturate(1.0 - under / 0.6);
            [branch] if (min(at0.x, at1.x) < 14.0 * sprayLook.x)
            {
                SprayPiece(a, min(b, solid), at0, at1, t0, t1, counts, through, lowest);
                [branch] if (b > solid && passes > 0.0)
                    SprayPiece(max(a, solid), b, at0, at1, t0, t1, counts * passes * saturate((further - 0.5 * (max(a, solid) + b) / solid) / min(further - 1.0, 5.0)), through, lowest);        // (a blade right before one's eyes has the haze behind it)
            }
            if (at1.x < 0.0 && ends == 0.0 && (passes > 0.0 || b <= solid))
                ends = lerp(at0.y, at1.y, meets);
            been = true;
        }
        if (been)
            under = max(under, -at1.x);
        t0 = t1;
        at0 = at1;
        t1 *= SPRAY_FURTHER;
        if (under > 0.6 || t0 > solid * (passes > 0.0 ? further : 1.0) || at0.x > 40.0 && l.rises > 0.0)
            break;
    }
    // (No longer a way through it than over any other surface.)
    float much = through.y * min(1.0, SprayLongest * exp(-max(lowest, 0.0)) / max(through.x, 1e-6));
    return float4(much, through.z / max(through.y, 1e-9), ends, 0.0);
}

// How fast one over the distance goes from place to place, of the two sides of it: that which goes less where they are far apart (at the edge of a thing the other is what is behind it), the mean of the two where they are not.
float SpraySlope(float before, float middle, float after, inout bool even, inout bool thin)
{
    float a = middle - before, b = after - middle;
    bool alike = abs(a - b) < 0.04 * middle;
    even = even && alike;
    thin = thin || !alike && min(abs(a), abs(b)) > 0.04 * middle;
    return alike ? 0.5 * (a + b) : abs(a) < abs(b) ? a : b;
}

uint SprayOf(int2 place, out float has, out float4 passes)
{
    has = 0.0;
    passes = 0.0;
    bool land = SprayHasLand();
    int2 pixel = SprayPixel(place);
    float near = SprayNear(pixel);
    float3 v = SprayWay(pixel + 0.5);

    // (Where there is a sea, its surface is what the rain falls on; what is solid under it is its floor.)
    bool sea = false;
    [branch] if (sprayMore.z > 0.0)
    {
        float3 dir = SprayWorld(v);
        float a = dot(dir, dir), b = dot(dir, planet.xyz), c = dot(planet.xyz, planet.xyz) - sprayMore.z * sprayMore.z, d = b * b - a * c;
        if (c > 0.0 && d > 0.0 && b > 0.0 && (b - sqrt(d)) / a * near < 1.0)
        {
            near = a / (b - sqrt(d));
            sea = true;
        }
    }

    float away = length(v) / max(near, 1e-9);
    float what = sprayMore.x > 0.5 && !sea && near > 0.0 ? SprayLies.Load(int3(pixel, 0)).a : 0.0;
    [branch] if (land)
    {
        passes = SprayAlong(SprayWorld(v) / length(v), near > 0.0 ? max(away, 0.05) : 1e6, what > 0.15, what < 0.5);
        if (what > 0.15)
            return SprayPacked(near, 1.0, 0.0);         // (what lies on the ground is in that)
    }
    [branch] if (near <= 0.0 || away >= sprayLook.w || away < 1.0)
        return SprayPacked(near, 1.0, 0.0);
    float deep = SprayStands(away);
    [branch] if (deep <= 1e-5)
        return SprayPacked(near, 1.0, 0.0);

    float3 at = SprayWorld(v) / near, normal = fallsUp.xyz;
    [branch] if (sea)
        normal = normalize(at - planet.xyz);
    else
    {
        // The planet's ground, and what grows on it. Grass throws up less, for it breaks the drops' fall, and a crown of leaves is no ground at all. (Far off, where nobody can tell how much of what is seen is grass, it is
        // the ground's all the same: with less over grass everywhere there was a line where the grass ends.) This is for as long as there are no maps of the ground straight down.
        bool natural = what > 0.15, thin = false, even = true;
        [branch] if (natural)
        {
            float over, rough;
            bool known = SprayOver(at, over, rough);
            if (what < 0.5)
                deep *= known ? smoothstep(1.2, 0.4, -over) * exp(max(over - rough, 0.0) / (-1.5 * sprayLook.x)) * lerp(0.6, 1.0, saturate((away - 10.0) / 25.0)) : 0.0;
            else if (known && over < -3.0)
                deep = 0.0;         // (in a cave)
            normal = SprayLeans(at, FALL_NOW);
        }
        [branch] if (what < 0.15 || what > 0.5)
        {
            float2 slopes = float2(SpraySlope(SprayNear(pixel - int2(6, 0)), near, SprayNear(pixel + int2(6, 0)), even, thin), SpraySlope(SprayNear(pixel - int2(0, 4)), near, SprayNear(pixel + int2(0, 4)), even, thin)) * float2(1.0 / 6.0, -0.25) * spraySize.xy / (2.0 * lens.xy);
            float3 seen = normalize(SprayWorld(-normalize(float3(slopes, near - dot(slopes, v.xy)))));
            if (!natural)
                normal = seen;
            else if (even)
                normal = normalize(normal + seen);      // (bare ground: as much by the picture as by the map. Between tufts of grass the picture says nothing of it.)
            if (thin && !natural)
                deep = 0.0;         // (a rail, a wire, the edge of a grating: what is on either side of it is something else, and nothing to speak of lies on it)
        }
    }

    // (Water runs off what is steep, and is thrown from it to the side.)
    float sine = -dot(normal, SprayWorld(v)) / length(v);
    deep *= smoothstep(0.35, 0.75, dot(normal, fallsUp.xyz));
    [branch] if (sine <= 0.0 || deep <= 1e-5)
        return SprayPacked(near, 1.0, 0.0);
    deep = SprayDeep(at, normal, sine, what, deep);
    has = deep * min(1.0 / max(sine, 1e-4), SprayLongest);
    return SprayPacked(near, sine, deep);
}

groupshared uint sprayMost;

[numthreads(SPRAY_TILE, SPRAY_TILE, 1)]
void CSSprayFrom(uint3 id : SV_DispatchThreadID, uint3 tile : SV_GroupID, uint n : SV_GroupIndex)
{
    if (n == 0)
        sprayMost = 0;
    GroupMemoryBarrierWithGroupSync();
    [branch] if (all(id.xy < (uint2)spraySize.zw))
    {
        float has;
        float4 passes;
        SprayFromOut[id.xy] = SprayOf(id.xy, has, passes);
        SprayPassesOut[id.xy] = passes;
        uint any = has > 0.0 ? 255 : passes.x > 0.5 * SprayLeast ? 100 : 0;        // (what lies on a surface is looked for from tiles further up the picture as well; what lies over the ground is in its own)
        [branch] if (any > 0)
            InterlockedMax(sprayMost, any);
    }
    GroupMemoryBarrierWithGroupSync();
    if (n == 0)
        SprayAnyOut[tile.xy] = sprayMost / 255.0;
}


// How much of the layer a look goes through that meets the surface it lies on at such an angle, for the depth of it there (`from`: how far off the camera is over the surface's own plane, metres: from within the layer less).
float SprayLong(float sine, float from)
{
    return (1.0 - exp(-from / sprayLook.x)) / max(sine, 1.0 / SprayLongest);
}

// What counts of a surface found `off` metres ahead for a look that ends at something solid nearer than that: the ground seen under a ship's hull lies behind it, and what its slope would be at the hull is chance. (Under the layer's usual
// height that is never seen, for nothing of it reaches so high. A higher one stands before whole hulls, and was in stripes there.)
float SprayBefore(float off, float solid)
{
    float tall = saturate(sprayLook.x / SprayBacks - 1.0);
    return tall > 0.0 ? 1.0 - tall * saturate((off / solid - 1.0) * 10.0) : 1.0;
}

// Which way is down on the picture at a place, in whole places along the longer of its two directions. (The camera may be on its side.)
float2 SprayDown(int2 here)
{
    float3 upIs = DropInView(fallsUp.xyz), v = SprayWay(SprayPixel(here) + 0.5);
    float2 falls2d = -(upIs.xy - v.xy * upIs.z) * float2(1.0, -1.0) / lens.xy * spraySize.zw;
    float most = max(abs(falls2d.x), abs(falls2d.y));
    return most > 1.0 ? falls2d / most : 0.0;
}

// Which tiles have any of it on what is seen in them, or so far down the picture from them as is looked (below). Those are listed, one group of work each; the highest bit: there is some that lies on a surface.
[numthreads(8, 8, 1)]
void CSSprayWork(uint3 id : SV_DispatchThreadID)
{
    int2 many = ((int2)spraySize.zw + SPRAY_TILE - 1) / SPRAY_TILE;
    if (any((int2)id.xy >= many))
        return;
    float2 down = SprayDown((int2)id.xy * SPRAY_TILE + SPRAY_TILE / 2);
    float most = SprayAny.Load(int3(id.xy, 0));
    [loop] for (int n = 1; n <= 6 && most < 0.9 && any(down != 0.0); n++)
    {
        float2 there = id.xy + down * n;
        if (any(there < -1.0) || any(there > many))
            break;
        // (All four that a tile moved so far lies over: with the camera on its side that is as many.)
        int3 low = int3((int2)floor(there), 0), high = int3((int2)ceil(there), 0);
        float there1 = max(max(SprayAny.Load(low), SprayAny.Load(high)), max(SprayAny.Load(int3(low.x, high.y, 0)), SprayAny.Load(int3(high.x, low.y, 0))));
        if (there1 > 0.9)
            most = there1;
    }
    [branch] if (most > 0.0)
    {
        uint place;
        SprayOrders.InterlockedAdd(16, 1, place);
        SprayTilesOut[place] = id.x | (id.y << 16) | (most > 0.9 ? 0x80000000u : 0u);
    }
}

int2 SprayAtWork(uint group, uint2 within)
{
    uint tile = SprayTiles[group];
    return int2(tile & 0xFFFF, (tile >> 16) & 0x7FFF) * SPRAY_TILE + within;
}

// For the looks down the picture (CSSprayLight), so that they need take only every fourth place and miss none: which of this one and the three below it has most. Written into the two bits left for it, which nobody else reads here.
[numthreads(SPRAY_TILE, SPRAY_TILE, 1)]
void CSSprayNear(uint3 group : SV_GroupID, uint3 within : SV_GroupThreadID)
{
    int2 here = SprayAtWork(group.x, within.xy), last = (int2)spraySize.zw - 1;
    if (any(here > last) || (SprayTiles[group.x] & 0x80000000u) == 0)
        return;
    uint own = SprayFromOut[here], which = 0;
    float2 down = SprayDown(here);
    float most = 0.0;
    [unroll] for (uint n = 0; n < 4; n++)
    {
        int2 there = (int2)round(here + down * n);
        uint p = all(there >= 0) && all(there <= last) ? SprayFromOut[there] : 0;
        SprayAt a = SprayUnpacked(p);
        float has = a.deep * min(1.0 / a.sine, SprayLongest);
        if (has > most * 1.02)
        {
            most = has;
            which = n;
        }
    }
    [branch] if (which > 0)
        SprayFromOut[here] = (own & ~3u) | which;
}

float3 SprayLit(float3 at, float3 dir)
{
    // The light of a splash (SplashBorn, Splashes.hlsl): sun and sky as they come past the cloud, lamps, lightning. Fine drops send most of it on the way it was going, so with the sun behind it the haze is the brighter.
    // (Asked in the middle of the layer, not on the surface under it: that is the face of a block, and whether a lamp behind it counts as walled off there is chance.)
    at += fallsUp.xyz * max(0.7 * sprayLook.x, 0.1);
    float3 p = float3(dot(at, fallsSide.xyz), dot(at, fallsNorth.xyz), dot(at, fallsUp.xyz));
    float3 sunlight = DropSky.Load(int3(0, 16, 0)).rgb * 0.9, sky = (DropSky.Load(int3(1, 16, 0)).rgb + DropSky.Load(int3(2, 16, 0)).rgb) * 1.3, lamps = 0.0;
    float passes = DropSky.SampleLevel(Smooth, clamp(8.0 + p.xy / fallsAt.w * 8.0, 0.5, 15.5) / float2(16.0, 17.0), 0).r;
    sky *= recOn.w > 0.5 ? 1.0 : 1.0 - 0.85 * trust2.y * (1.0 - passes);
    float towards = saturate(dot(dir, sun.xyz) * 0.5 + 0.5);
    sunlight *= passes * (0.7 + 0.7 * sprayGrades.y * towards * towards * towards * towards);      // (no more than that: with the sun low under thick cloud a whole field of it glowed brighter than the sky behind it)
    [branch] if (tuneC.w > 0.5 && dot(sunlight, 1.0) > 0.02 * dot(sky, 1.0))
        sunlight *= VolumeSun(at, false);
    int count = (int)(falls4.y + 0.5);
    [loop] for (int n = 0; n < count; n++)
    {
        float3 to = lampAt[n].xyz - at;
        float far = length(to), reach = saturate(1.0 - far / max(lampAt[n].w, 0.01));
        [branch] if (reach > 0.02)
        {
            float lights = reach * reach * (lampHue[n].w > -0.5 ? smoothstep(lampHue[n].w, lampHue[n].w + 0.12, dot(-to / max(far, 1e-3), lampAim[n].xyz)) : 1.0);
            [branch] if (lights > 0.002 && fallHead.x > 0.5)
                lights *= 1.0 - LampWalled(lampAt[n].xyz, at);
            lamps += lampHue[n].rgb * lights;
        }
    }
    return sprayDials.x * (sunlight + sky) * sunGives.rgb * (tuneG.x * 0.25 / 1.1) + lamps * (0.7 * sprayDials.x) + Flashes(at) * (0.5 * ground.y * sprayDials.x);
}

// How deep the layer lies, on the mean, along a look through it that ends at `x` (as the camera has it), on a surface at that level where it is `deep`: parts of the way are looked at further back. Where the surface has
// ended by then, at the near edge of a deck or a crate, in the dry under a roof, there is so much less of it.
float SprayBack(int2 here, float3 x, float3 way, float3 upIs, float deep, float through)
{
    int2 last = (int2)spraySize.zw - 1;
    static const float2 parts[4] = { float2(0.14, 0.26), float2(0.48, 0.24), float2(0.96, 0.23), float2(1.9, 0.27) };     // (how far back, in lengths of the way through it, and how much of what is seen lies round there)
    float mean = 0.0;
    [unroll] for (int part = 0; part < 4; part++)
    {
        float back1 = parts[part].x * through, there1 = deep;
        float3 on = x - way * back1;
        on += upIs * (dot(x, upIs) - dot(on, upIs));        // (kept to the level of the surface)
        [branch] if (on.z > 0.3 && back1 > 0.1)
        {
            int2 there = (int2)floor((0.5 + float2(0.5, -0.5) * on.xy / (on.z * lens.xy)) * spraySize.zw);
            [branch] if (any(there != here) && all(there >= 0) && all(there <= last))
            {
                SprayAt before = SprayUnpacked(SprayFrom.Load(int3(there, 0)));
                float off = before.near * on.z;     // 1: it is the same surface; less: that has ended there; more: something stands before it
                float under = (1.0 - 1.0 / max(off, 1e-3)) * dot(on, upIs);      // how much lower what is seen there lies, metres: beside a crate that is the deck it stands on
                there1 = off > 1.12 ? deep : off < 0.88 || under > 0.25 + 0.15 * back1 ? 0.0 : before.deep;
            }
        }
        mean += there1 * parts[part].y;
    }
    return mean;
}

[numthreads(SPRAY_TILE, SPRAY_TILE, 1)]
void CSSprayLight(uint3 group : SV_GroupID, uint3 within : SV_GroupThreadID)
{
    int2 here = SprayAtWork(group.x, within.xy), last = (int2)spraySize.zw - 1;
    if (any(here > last))
        return;
    SprayAt own = SprayUnpacked(SprayFrom.Load(int3(here, 0)));
    float3 v = SprayWay(SprayPixel(here) + 0.5);
    float slant = length(v), solid = own.near > 0.0 ? 1.0 / own.near : 1e6;

    float3 upIs = DropInView(fallsUp.xyz);
    float2 down = SprayDown(here);
    float most = 0.0, ahead = solid;

    // Over its own surface.
    float through = SprayLong(own.sine, own.sine * slant * solid);
    [branch] if (own.near > 0.0 && (own.deep > 0.0 ? 2.0 * own.deep : own.sine < 0.7 ? sprayLook.y * (1.0 + sprayFoot.w) : 0.0) * through > SprayLeast)       // (or too little to be seen, even with more of it further back)
        most = SprayBack(here, v * solid, v / slant, upIs, own.deep, min(1.0 / own.sine, SprayLongest) * min(sprayLook.x, SprayBacks)) * through;

    // Over one further down the picture that the line has passed: of all of them the one there is most of.
    [branch] if (any(down != 0.0) && (SprayTiles[group.x] & 0x80000000u) != 0)
    {
        int best = 0;
        float bestMost = most;
        [loop] for (int k = 0; k < 11; k++)
        {
            int n = 1 + 4 * k;
            int2 there = (int2)round(here + down * n);
            if (any(there < 0) || any(there > last))
                break;
            uint p = SprayFrom.Load(int3(there, 0));
            [branch] if ((p & 3) != 0)
            {
                n += p & 3;
                there = (int2)round(here + down * n);
                p = SprayFrom.Load(int3(there, 0));
            }
            SprayAt a = SprayUnpacked(p);
            [branch] if (a.deep > 0.0)
            {
                // How far off does its surface end? At what stands before the look, or where the last place up the picture from it lies on it, if that is nearer.
                float3 q = SprayWay(SprayPixel(there) + 0.5), r = SprayWay(SprayPixel((int2)round(here + down * (n - 1))) + 0.5);
                float off = 1.0 / a.near, drop = a.sine * length(q), rises = dot(upIs, r - q);
                float ends = min(drop > rises * 1.0001 ? off * drop / (drop - rises) : 1e6, min(solid, 2.0 * off + 2.0));
                float high = dot(upIs, v - q) * ends - drop * (ends - off);
                float there1 = a.deep * SprayLong(a.sine, a.sine * length(q) * off) * exp(-max(high, 0.0) / sprayLook.x) * saturate((46.0 - n) / 12.0) * SprayBefore(off, solid);
                if (there1 > bestMost)
                {
                    bestMost = there1;
                    best = n;
                }
            }
        }

        [branch] if (best > 0 && bestMost > 0.5 * SprayLeast)
        {
            // And that one again with its edge found to the pixel: between the place that is on the surface and the one next to it that is not. (By whole places the haze over an edge jumped as the camera moved.)
            int2 there = (int2)round(here + down * best);
            SprayAt a = SprayUnpacked(SprayFrom.Load(int3(there, 0)));
            int2 from = SprayPixel(there), to = SprayPixel((int2)round(here + down * (best - 1)));
            float3 q = SprayWay(from + 0.5);
            float off = 1.0 / a.near, drop = a.sine * length(q), lower = 0.0, upper = 1.0;
            [unroll] for (int k = 0; k < 3; k++)
            {
                float middle = 0.5 * (lower + upper);
                int2 pixel = (int2)round(lerp((float2)from, (float2)to, middle));
                float plane = (drop - dot(upIs, SprayWay(pixel + 0.5) - q)) / (off * drop);      // (one over how far ahead the surface is there, if it goes on)
                bool goes = SprayNear(pixel) > plane * 0.97;
                lower = goes ? middle : lower;
                upper = goes ? upper : middle;
            }
            float rises = dot(upIs, SprayWay(lerp((float2)from, (float2)to, upper) + 0.5) - q);
            float ends = min(drop > rises * 1.0001 ? off * drop / (drop - rises) : 1e6, min(solid, 2.0 * off + 2.0));
            float high = dot(upIs, v - q) * ends - drop * (ends - off);
            float deep = SprayBack(there, q * off, q / length(q), upIs, a.deep, max(min(1.0 / a.sine, SprayLongest) * min(sprayLook.x, SprayBacks), 4.0));
            deep *= saturate((deep / max(a.deep, 1e-6) - 0.26) / 0.74);      // (the wind takes it off a small thing, a crate, a man's head, before there is a layer of it to stand over that: it takes some two metres of the way the look goes)
            float over = deep * SprayLong(a.sine, a.sine * length(q) * off) * exp(-max(high, 0.0) / sprayLook.x) * saturate((46.0 - best) / 12.0) * SprayBefore(off, solid);
            if (over > most)
            {
                most = over;
                ahead = ends;
            }
        }
    }

    // And what lies over the ground (SprayAlong), which has none in common with those.
    float2 passes = SprayPasses.Load(int3(here, 0)).xy;
    [branch] if (passes.x > 0.0)
    {
        ahead = lerp(ahead, passes.y / slant, passes.x / (passes.x + most));
        most += passes.x;
    }

    float hides = 1.0 - exp(-most);
    float3 light = 0.0;
    hides = max(hides - SprayLeast, 0.0) / (1.0 - SprayLeast);
    [branch] if (hides > 0.003)
    {
        float3 at = SprayWorld(v) * ahead, dir = at / max(length(at), 1e-3);
        light = SprayLit(at - dir * min(0.1 * length(at), 1.25), dir);      // (from a little before where the look ends: that may be the face of a wall, and whether a lamp's light gets there is asked by whole blocks)
        float3 p = float3(dot(at, fallsSide.xyz), dot(at, fallsNorth.xyz), dot(at, fallsUp.xyz));
        hides *= DropLeft(dir, (SprayPixel(here) + 0.5) / spraySize.xy, length(at), falls.z > 0.5 ? DropFallen(p) : sprayMore.w);
        if (BadWeatherPixel(float4(light, hides)))
            hides = 0.0;
    }
    SprayGivesOut[here] = min(light, 30000.0) * hides;
    SprayHidesOut[here] = hides > 0.003 ? hides : 0.0;
}

// Which tiles have any in them, or right beside them: from there their pixels take some.
[numthreads(8, 8, 1)]
void CSSprayTiles(uint3 id : SV_DispatchThreadID)
{
    uint2 many = ((uint2)spraySize.zw + SPRAY_TILE - 1) / SPRAY_TILE;
    if (any(id.xy >= many))
        return;
    float most = 0.0;
    [unroll] for (int y = 0; y < 5; y++)
        [unroll] for (int x = 0; x < 5; x++)
        {
            float4 four = SprayHides.GatherRed(Exact, (id.xy * SPRAY_TILE + float2(x, y) * 2.0) / spraySize.zw);
            most = max(most, max(max(four.x, four.y), max(four.z, four.w)));
        }
    [branch] if (most > 0.0)
    {
        uint place;
        SprayOrders.InterlockedAdd(4, 1, place);
        SprayTilesOut[place] = id.x | (id.y << 16);
    }
}

float4 VSSpray(uint corner : SV_VertexID, uint which : SV_InstanceID) : SV_Position
{
    uint tile = SprayTiles[which], side = SPRAY_TILE * SPRAY_CELL;
    corner = corner < 3 ? corner : corner == 3 ? 2 : corner == 4 ? 1 : 3;
    float2 at = min((float2(tile & 0xFFFF, tile >> 16) + float2(corner & 1, corner >> 1)) * side, spraySize.xy);
    return float4(at / spraySize.xy * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.5, 1.0);
}

float4 PSSpray(float4 pos : SV_Position) : SV_Target
{
    // Between which four places does the pixel lie, and are they all as far off as it is? Then what there is is read evenly between them; if not, each counts for as much as it is as far off as the pixel.
    float2 at = (pos.xy - (SPRAY_CELL / 2 + 0.5)) / SPRAY_CELL, part = frac(at);
    float2 uv = (at + 0.5) / spraySize.zw;
    float near = SprayNear((int2)pos.xy);
    uint4 four = SprayFrom.GatherRed(Exact, (floor(at) + 1.0) / spraySize.zw);
    float4 nears = f16tof32(four >> 16), off = abs(nears - near) / max(max(near, max(max(nears.x, nears.y), max(nears.z, nears.w))), 1e-6);
    [branch] if (all(off < 0.06))
        return float4(SprayGives.SampleLevel(Smooth, uv, 0), SprayHides.SampleLevel(Smooth, uv, 0));
    float4 counts = float4((1.0 - part.x) * part.y, part.x * part.y, part.x * (1.0 - part.y), (1.0 - part.x) * (1.0 - part.y)) + 0.02;      // (as a gather has them: lower left, lower right, upper right, upper left)
    counts *= 1.0 / (0.002 + off * off);
    counts /= dot(counts, 1.0);
    int2 low = (int2)floor(at);
    int3 last = int3((int2)spraySize.zw - 1, 0);
    int3 a = int3(clamp(low + int2(0, 1), 0, last.xy), 0), b = int3(clamp(low + int2(1, 1), 0, last.xy), 0), c = int3(clamp(low + int2(1, 0), 0, last.xy), 0), d = int3(clamp(low, 0, last.xy), 0);
    return float4(SprayGives.Load(a) * counts.x + SprayGives.Load(b) * counts.y + SprayGives.Load(c) * counts.z + SprayGives.Load(d) * counts.w,
        SprayHides.Load(a) * counts.x + SprayHides.Load(b) * counts.y + SprayHides.Load(c) * counts.z + SprayHides.Load(d) * counts.w);
}
