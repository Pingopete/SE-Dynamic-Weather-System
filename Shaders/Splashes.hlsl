// Rain hitting what is solid: a small bright splash where a drop lands, on ground and blocks alike.
//
// (This text comes after that of the falling drops, RainDrops.hlsl, and goes by its light, its map of the rain and its shelter. Splashes.cs runs it.)
//
// Where they are is chosen on the picture, once, when a splash is born: so many places of the picture are looked at in a frame, by chance; what is
// solid there says how far off the place is and which way its surface lies; and it is taken by a chance that goes by how much surface that place of the
// picture stands for, how hard it rains there and how squarely the rain meets it. So there are as many to a square metre as the rain asks for however the
// surface is seen. What is taken is written into a ring of them, the oldest first to be written over, with its place in the world, its light and
// its moment: all that costs anything (its shelter, its light) is done once in its life of a fifth of a second. From then on it is only drawn, at its
// place in the world, so it stands still on the surface whatever the camera does. On a grid under way its place is kept in the grid's own cells and rides with it.
//
// None on grass, trees and bushes: the game's own pictures of the surfaces say of each pixel whether something grows there (SplashLies), and a place that does is let go, not looked under. Bare ground, between
// the tufts too, gets what it always got; only a chink of it between two blades, narrower than four pixels, does not.
//
//   CSSplash            looks for the places of the splashes born on this frame.
//   CSSplashPanes       the same for those that land on windows: their places come from the processor (Splashes.Panes.cs), for glass is not in the picture of how far off things are.
//   VSSplash, PSSplash  a small strip for each that lives: a ring that spreads on the surface, and a few drops thrown up from it.

cbuffer SplashFrame : register(b2)
{
    float4 splashFrom[2];   // xyz: where the camera is from each of the two marks in the world that places are kept from, metres along the world's axes (the mark in use, and the one before it, are told apart by one bit of a splash); w of the first: how many land on windows on this frame; of the second: 1 when the game's pictures of the surfaces are to hand
    float4 splashFlow;      // xyz: how the rain goes through the world, metres a second along its axes; w: how many drops there are to a cubic metre in the heaviest rain, close by
    float4 splashReach;     // x: every drop makes its splash out to here, metres; y: how many times as many there are out to z; w: as far as there are any
    float4 splashLook;      // x: how large they are, metres (from the middle of the ring to its side); y: how strongly they show; z: how long one lives, seconds; w: nearer than this there are none, metres
    float4 splashClock;     // x: the clock, seconds; y: how long this frame is; z: half a pixel at a metre off; w: the sea's radius from the planet's middle, metres (0: none known)
    uint4 splashNow;        // x: how many places are looked at on this frame; y: how many splashes there is room for; z: another number every frame; w: which of the two marks is in use
    uint4 splashGrids[2];   // for each grid that keeps the rain off: a number that stays its own while it is about, and 0 in the lowest bit unless it is under way
    float4 splashShows;     // x: how much a splash fades the squarer its surface is looked at (0: not at all); y: how much of it is there, 0 to 1; z: how many times as bright; w: nothing
    float4 splashGust;      // the gusts. xyz: from a place at the camera's height to the foot of the sheet of falling rain it is in, metres along the world's axes; w: how much their number goes up in a full gust and down in a full lull, as a share (0: there are none, or it is not asked for)
    float4 splashVary;      // x: how much the opacity differs from splash to splash by chance (0: not at all); y: the size, 1 as it was made; z: what makes as many land with the gusts as without, on the whole; w: how much more plainly they show in a full gust
};

struct Splash
{
    float3 at;              // from its mark, metres along the world's axes; or a place in the cells of its grid
    float born;             // by the clock
    uint faces;             // which way out its surface faces, as seen by the world or by its grid: 11, 10 and 11 bits
    uint light;             // red and green
    uint more;              // blue; and how strongly it shows
    uint kind;              // the lowest 7 bits: a chance of its own; bit 7: on a window; bit 8: its mark; bits 9 to 11: which grid it rides on, and 1 (0: none); the rest: that grid's number
};

RWByteAddressBuffer SplashCount : register(u5);     // how many have been written since the beginning
RWStructuredBuffer<Splash> SplashInto : register(u6);
StructuredBuffer<Splash> SplashRing : register(t76);

// What lands on a window: where, in the cells of its grid, and which grid; the way out of the pane, along the grid's axes; and a chance of its own.
struct SplashLands
{
    float3 cell;
    uint grid;
    float3 faces;
    float chance;
};
StructuredBuffer<SplashLands> SplashOnPanes : register(t77);

// The game's own pictures of the surfaces, as it drew them this frame. (With neither to hand all is nought: then nothing is known to grow, and splashes land on all that is solid.)
Texture2D<float4> SplashLies : register(t78);       // a: what the surface is, as this plugin marks it (ShaderOverride.MarkFoliage): 0 blocks and all else, a third grass, leaves and trunks, 1 the planet's ground
Texture2D<float4> SplashCut : register(t79);        // a: 0 where the surface is cut out of a sheet by a mask (leaves, gratings), over 0 on all that is solid through

float SplashWhat(int2 pixel) { return SplashLies.Load(int3(pixel, 0)).a; }

bool SplashGrows(float what) { return what > 0.15 && what < 0.5; }

#define SPLASH_ROUND 4096.0     // the clock begins again after so many seconds

uint SplashPacked(float3 way)
{
    uint3 p = (uint3)(saturate(way * 0.5 + 0.5) * float3(2047.0, 1023.0, 2047.0) + 0.5);
    return p.x | (p.y << 11) | (p.z << 21);
}

float3 SplashUnpacked(uint p)
{
    return normalize(float3(p & 2047, (p >> 11) & 1023, p >> 21) * float3(2.0 / 2047.0, 2.0 / 1023.0, 2.0 / 2047.0) - 1.0);
}

uint SplashGrid(uint which)
{
    return splashGrids[which >> 2][which & 3];
}

// One over how far ahead whatever is solid is, at a pixel: over a flat surface that goes evenly across the picture. 0: nothing there.
float SplashNear(int2 pixel)
{
    float depth = Depth.Load(int3(pixel, 0));
    return depth > 0.0 ? abs((depth + lens.z) / lens.w) : 0.0;
}

// How many times the full number of splashes there are so far off.
float SplashThins(float away)
{
    float full = min(splashReach.x / max(away, 0.01), 1.0), close = min(splashReach.z / max(away, 0.01), 1.0);
    return max(full * full, splashReach.y * close * close * close * close) * saturate((splashReach.w - away) / (0.45 * splashReach.w));
}

// What share of the lamps' light at a place comes to the side of the surface that it is on. (A drop in the air is lit from all round. A splash on the outside of a wall or on a roof is not lit by the lamp
// in the room behind it: the walls close round a lamp are not looked at for the drops, LampWalled. Glass lets it through.)
float SplashFaced(float3 at, float3 normal)
{
    float all = 0.0, front = 0.0;
    int count = (int)(falls4.y + 0.5);
    [loop] for (int n = 0; n < count; n++)
    {
        float3 to = lampAt[n].xyz - at;
        float far = max(length(to), 1e-3), reach = saturate(1.0 - far / max(lampAt[n].w, 0.01));
        float lights = reach * reach * dot(lampHue[n].rgb, 1.0) * (lampHue[n].w > -0.5 ? smoothstep(lampHue[n].w, lampHue[n].w + 0.12, dot(-to / far, lampAim[n].xyz)) : 1.0);
        all += lights;
        front += lights * saturate(dot(to, normal) / far * 10.0 + 0.5);
    }
    return all > 0.0 ? front / all : 1.0;
}

// The gust where a splash lands: -1 in a full lull, 1 in a full gust. It is that of the sheet of falling rain the drop came down in: the same pattern, at the same place and moment, as thickens that sheet in the air
// (RainIn in Sky.cs), which is the pattern at the foot of the sheet. A place is taken along its fall to the camera's height first, as DropRain has it, and its foot is found from there.
float SplashGust(float3 p)
{
    float2 q = p.xy - falls.xy * (p.z * 0.9 * rooms.z);
    return WsGustSignal(fallsSide.xyz * q.x + fallsNorth.xyz * q.y + splashGust.xyz + herePos.xyz - gusty.xyz);
}

// The most a gust can make of their number.
float SplashMost()
{
    return (1.0 + splashGust.w) * splashVary.z;
}

// One written down, with its light: white water, thrown up in small drops. It scatters what comes to it, sun, sky, lamps and lightning, as a flake of snow does, though not all of it.
// `at`: from the camera, along the world's axes; `p`: the same, metres east, north and up; `rides`: which grid it is on, under 0 none; `gust`: SplashGust, 0 where it is not asked.
void SplashBorn(float3 at, float3 normal, float3 p, float rains, float gust, uint4 chance, int rides, bool pane)
{
    float away = length(at);
    float3 v = DropInView(at);
    DropShone on = DropLitAt(at, p, false);
    if (!pane)
        on.lamps *= SplashFaced(at, normal);
    float shade = recOn.w > 0.5 ? 1.0 : 1.0 - 0.85 * trust2.y * (1.0 - on.passes);
    float3 light = (on.sunlight * (0.9 * on.sunOn) + (on.fromSky + DropSky.Load(int3(2, 16, 0)).rgb) * (1.3 * shade)) * sunGives.rgb * (tuneG.x * 0.25 / 1.1)
        + on.lamps * (0.9 * rainWay.w) + Flashes(at) * (0.5 * ground.y);
    float shows = splashLook.y * DropLeft(at / away, saturate(0.5 + float2(0.5, -0.5) * v.xy / (max(v.z, 0.05) * lens.xy)), away, rains) * (1.0 + splashVary.w * max(gust, 0.0));
    if (BadWeatherPixel(float4(light, shows)) || shows <= 0.003)
        return;

    Splash made;
    uint4 more = DropChance(chance);
    uint grid = rides >= 0 ? SplashGrid((uint)rides) : 0u;
    bool moves = (grid & 1u) != 0;
    made.at = moves ? FallInCells(rides, at) : at + splashFrom[splashNow.w].xyz;
    made.born = splashClock.x - splashClock.y * ((more.x >> 8) * (1.0 / 16777216.0));       // (not all of a frame's at one moment)
    made.faces = SplashPacked(moves ? FallTurned(rides, normal) / max(fallSpeed[rides].w, 1e-3) : normal);
    made.light = f32tof16(light.r) | (f32tof16(light.g) << 16);
    made.more = f32tof16(light.b) | (f32tof16(shows) << 16);
    made.kind = (more.y & 127u) | (pane ? 128u : 0u) | (splashNow.w << 8) | (moves ? ((uint)rides + 1u) << 9 : 0u) | (grid & 0xFFFFF000u);
    uint place;
    SplashCount.InterlockedAdd(0, 1, place);
    SplashInto[place % splashNow.y] = made;
}

[numthreads(64, 1, 1)]
void CSSplash(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= splashNow.x)
        return;
    uint4 chance = DropChance(uint4(id.x, splashNow.z, 0x51A5Bu, id.x ^ 0x9E3779B9u));
    float4 own = (chance >> 8) * (1.0 / 16777216.0);

    // What is there, and how far off?
    float2 size = 1.0 / dropSway.zw;
    int2 pixel = clamp((int2)(own.xy * size), 2, (int2)size - 3);
    float middle = SplashNear(pixel), ahead = 1.0 / max(middle, 1e-9);
    float2 uv = (pixel + 0.5) * dropSway.zw;
    float3 v = float3((uv * 2.0 - 1.0) * float2(1.0, -1.0) * lens.xy, 1.0);       // (a metre ahead)
    float away = length(v) * ahead;
    [branch] if (middle <= 0.0 || away >= splashReach.w || away <= splashLook.w)
        return;

    // Most places are let go by their chance alone, before anything is asked of them: no surface there would get so many. (`fast`: rain is taken to land no faster than
    // twice as fast as it falls, however fast a ship goes through it: or in fast flight there would be nothing but splashes, each gone before it is seen.)
    float fast = 2.0 * length(splashFlow.xyz), tried = splashFlow.w * splashClock.y * SplashThins(away) / splashNow.x, spread = 4.0 * lens.x * lens.y * ahead * ahead;
    [branch] if (own.z >= tried * fast * spread * 33.0 * SplashMost())
        return;

    // On something that grows? (Asked of the few that are left, once for each.)
    float what = SplashWhat(pixel);
    [branch] if (SplashGrows(what))
        return;

    // Which way does it face? One over how far ahead goes evenly across a flat surface: how fast it does each way is the surface. Of the two sides, the one that differs less: at the
    // edge of a thing the other is what is behind it.
    float left = middle - SplashNear(pixel - int2(2, 0)), right2 = SplashNear(pixel + int2(2, 0)) - middle, over = middle - SplashNear(pixel - int2(0, 2)), under = SplashNear(pixel + int2(0, 2)) - middle;
    [branch] if (what > 0.5)
    {
        // (A blade of grass beside a place says nothing of how the ground lies there. With blades on both sides it is a chink in the grass, and what landed in it would seem to sit on them.)
        bool4 blades = bool4(SplashGrows(SplashWhat(pixel - int2(2, 0))), SplashGrows(SplashWhat(pixel + int2(2, 0))), SplashGrows(SplashWhat(pixel - int2(0, 2))), SplashGrows(SplashWhat(pixel + int2(0, 2))));
        if (all(blades.xy) || all(blades.zw))
            return;
        left = blades.x ? 1e9 : left;
        right2 = blades.y ? 1e9 : right2;
        over = blades.z ? 1e9 : over;
        under = blades.w ? 1e9 : under;
    }

    float2 slopes = float2(abs(left) < abs(right2) ? left : right2, abs(over) < abs(under) ? over : under) / (4.0 * dropSway.zw * lens.xy) * float2(1.0, -1.0);
    float3 faces = -normalize(float3(slopes, middle - dot(slopes, v.xy)));      // (as the camera has it, towards the camera)
    float3 at = (right.xyz * v.x + up.xyz * v.y - back.xyz) * ahead, normal = right.xyz * faces.x + up.xyz * faces.y - back.xyz * faces.z;

    // On a grid? Then the rain goes past it as it is under way.
    float3 goes = splashFlow.xyz;
    int rides = -1, count = (int)(fallHead.x + 0.5);
    bool within = false;        // in what the surface effects count as a grid's: its box and one cell more each way (Scene.FloodBox)
    float3 clear = at;          // (a place just off the surface, clear of the part of a block that has the face)
    [loop] for (int e = 0; e < count && rides < 0; e++)
    {
        float3 cell = FallInCells(e, at);
        within = within || all(cell > -1.02) && all(cell < fallBox[e].xyz + 1.02);
        [branch] if (all(cell > -0.4) && all(cell < fallBox[e].xyz + 0.4))
        {
            // (Its box reaches over ground too, and that does not ride with it: there has to be something of its own at the place.)
            float3 leaves = FallTurned(e, normal) / max(fallSpeed[e].w, 1e-3), open = cell + leaves * 0.03125;
            if (FallLevelAt(e, open) + FallLevelAt(e, cell - leaves * 0.03125) + FallLevelAt(e, cell - leaves * 0.15625) + FallLevelAt(e, cell - leaves * 0.28125) == 0)
                continue;
            rides = e;
            goes -= fallSpeed[e].xyz;
            float gone = 0.03125;
            [loop] for (int k = 0; k < 3 && FallLevelAt(e, open) > 0; k++)
            {
                open += leaves * 0.125;
                gone += 0.125;
            }
            clear = at + normal * (gone / max(fallSpeed[e].w, 1e-3));
        }
    }

    // (There leaves are not marked, for all in it counts as the grid's: what is cut out of a sheet there, and is on none of its blocks, is taken for leaves.)
    [branch] if (within && rides < 0 && splashFrom[1].w > 0.5 && what < 0.15 && SplashCut.Load(int3(pixel, 0)).a < 0.002)
        return;

    float meets = min(-dot(normal, goes), fast);
    if (meets <= 0.0)
        return;

    // How many land there in this frame, on as much surface as one of the places looked at stands for?
    float3 p = float3(dot(at, fallsSide.xyz), dot(at, fallsNorth.xyz), dot(at, fallsUp.xyz));
    float rains = 1.0, drift = 0.0, many = 1.0;
    [branch] if (falls.z > 0.5)
    {
        rains = DropRain(p, drift, many);
        many *= 1.0 - drift;
    }
    float lands = tried * many * meets * spread / max(abs(dot(faces, v)), 0.03);
    if (own.z >= lands * SplashMost())
        return;

    // More of them in a gust, fewer in a lull. (Asked once in the life of a splash, and of those alone that a full gust would have here.)
    float gust = 0.0;
    [branch] if (splashGust.w > 0.0)
    {
        gust = SplashGust(p);
        if (own.z >= lands * ((1.0 + splashGust.w * gust) * splashVary.z))
            return;
    }

    // Under water? (What is solid there is the floor of the sea.)
    if (splashClock.w > 0.0 && length(at - planet.xyz) < splashClock.w)
        return;

    // Under a roof, in a cave: by what keeps the drops off, asked just off the surface. A share of what gets through open work gets through, by its own chance.
    [branch] if (FallPastGround(at, normal, FALL_NOW) < 0.5)
        return;
    [branch] if (fallHead.x > 0.5)
    {
        float reaches;
        [branch] if (FallProjection[0].x != 0.0)
            reaches = FallProjectedDrops(clear, normal);
        else
            reaches = FallPastBlocks(clear, fallGoes[FALL_NOW].xyz);
        if (reaches <= own.w)
            return;
    }

    SplashBorn(at, normal, p, rains, gust, chance.wzyx, rides, false);
}

// Those that land on windows. Whether the rain reaches the pane has been asked already, of the net that the drops on it go by; how hard it rains there is asked here.
[numthreads(64, 1, 1)]
void CSSplashPanes(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)(splashFrom[0].w + 0.5))
        return;
    SplashLands lands = SplashOnPanes[id.x];
    float3 r0 = fallRow[lands.grid * 3].xyz, r1 = fallRow[lands.grid * 3 + 1].xyz, r2 = fallRow[lands.grid * 3 + 2].xyz;
    float3 off = lands.cell - float3(fallRow[lands.grid * 3].w, fallRow[lands.grid * 3 + 1].w, fallRow[lands.grid * 3 + 2].w);
    float3 at = (r0 * off.x + r1 * off.y + r2 * off.z) / max(dot(r0, r0), 1e-9), normal = normalize(r0 * lands.faces.x + r1 * lands.faces.y + r2 * lands.faces.z);
    float3 p = float3(dot(at, fallsSide.xyz), dot(at, fallsNorth.xyz), dot(at, fallsUp.xyz));
    float rains = 1.0, drift = 0.0, many = 1.0;
    [branch] if (falls.z > 0.5)
    {
        rains = DropRain(p, drift, many);
        many *= 1.0 - drift;
    }
    // (The processor has laid down as many as a full gust would bring: Splashes.Lay.)
    float gust = 0.0;
    [branch] if (splashGust.w > 0.0)
    {
        gust = SplashGust(p);
        many *= (1.0 + splashGust.w * gust) / (1.0 + splashGust.w);
    }
    if (lands.chance >= many)
        return;
    SplashBorn(at, normal, p, rains, gust, DropChance(uint4(id.x, splashNow.z, 0x9A2Eu, asuint(lands.chance))), (int)lands.grid, true);
}

// ---- the drawing -------------------------------------------------------------------------------------------------------

struct SplashSeen
{
    float4 pos : SV_Position;
    float3 on : TEXCOORD0;                          // where in it, in sizes of its own: across, and up along the way its surface faces; and how far ahead of the camera
    nointerpolation float4 light : TEXCOORD1;       // its light, and how strongly it shows
    nointerpolation float4 how : TEXCOORD2;         // how far through its life it is; how flat its surface is seen (the sine of the angle); how much of its height is seen; how plain it is, 0 a few pixels to 1
    nointerpolation float4 own : TEXCOORD3;         // its chance, as an angle; how many of its sizes one pixel is; how far behind its middle the surface under it can be, metres (a window: anything); and how much of it is left to see (SplashFacing, and the control)
};

// Where a splash is now, from the camera, and which way its surface faces. False: it is no more.
bool SplashAt(Splash s, out float3 at, out float3 faces)
{
    uint rides = (s.kind >> 9) & 7;
    faces = SplashUnpacked(s.faces);
    at = s.at - splashFrom[(s.kind >> 8) & 1].xyz;
    [branch] if (rides > 0)
    {
        // (The grids may have been handed over in another order than when it was born: it is found by its number.)
        uint e = rides - 1, number = s.kind & 0xFFFFF000u;
        [loop] for (uint k = 0; k < 6 && (SplashGrid(e) & 0xFFFFF000u) != number; k++)
            e = k;
        if ((SplashGrid(e) & 0xFFFFF000u) != number)
            return false;
        float3 r0 = fallRow[e * 3].xyz, r1 = fallRow[e * 3 + 1].xyz, r2 = fallRow[e * 3 + 2].xyz;
        float3 off = s.at - float3(fallRow[e * 3].w, fallRow[e * 3 + 1].w, fallRow[e * 3 + 2].w);
        at = (r0 * off.x + r1 * off.y + r2 * off.z) / max(dot(r0, r0), 1e-9);
        faces = normalize(r0 * faces.x + r1 * faces.y + r2 * faces.z);
    }
    return true;
}

// How much of a splash is left to see on a surface that is looked at so squarely (`flat`: 1 straight on, 0 along it). Along a deck all of it; straight at a wall next to nothing,
// for there the ring is a full circle and nothing stands up from the wall. On a wall, with the control at 1, by the degrees from straight on: 98 % at 75, 78 % at 60, 34 % at 45, 7 % at 30, 4 % straight on
// (it goes so far to the sides that a wall one stands before fades from end to end, and not in its middle alone).
// `level`: how nearly the surface lies level, facing up. What lies level gets the rain full on, and half of its splashes are left when one looks straight down at one's own feet, 82 % at 45 degrees: with
// as few as on a wall a bare round patch went about with whoever looked down. The control is a power of the whole: at 2 it takes away twice over what it does at 1, and near 0 next to nothing.
float SplashFacing(float flat, float level)
{
    float square = flat * flat;
    level *= level;
    level *= level;
    return splashShows.x > 0.0 ? pow(lerp(lerp(0.04, 0.5, level), 1.0, pow(max(1.0 - square * square, 1e-4), lerp(4.0, 1.5, level))), splashShows.x) : 1.0;
}

// Two numbers by chance that are a splash's own for as long as it lives, 0 to 1: from its place in the ring and all that is written there of its birth and its kind. They have nothing to do with the one in `kind`,
// that its shape and the length of its life go by: the faint ones are not the small ones, nor those that are soon over.
float2 SplashOwn(uint place, Splash s)
{
    return (DropChance(uint4(place, asuint(s.born), s.kind, 0x6D2B79F5u)).xy >> 8) * (1.0 / 16777216.0);
}

// Its size against the others, 0.55 to 1.45 as it was made. The control draws them all towards their mean, or further from it (never to nothing: at 2 the least is a quarter).
float SplashLarge(float chance)
{
    float made = 0.55 + 0.9 * chance * chance;
    return max(made + (made - 0.846493) * (splashVary.y - 1.0), 0.1);
}

SplashSeen VSSplash(uint id : SV_VertexID)
{
    SplashSeen o = (SplashSeen)0;
    o.pos = float4(0.0, 0.0, -1.0, 1.0);        // (nothing is drawn of it)
    Splash s = SplashRing[id / 6];
    float chance = (s.kind & 127u) / 128.0, lives = splashLook.z * (0.7 + 0.6 * frac(chance * 7.0)), old = splashClock.x - s.born;
    old += old < 0.0 ? SPLASH_ROUND : 0.0;
    float t = old / lives;
    [branch] if (t >= 1.0)
        return o;
    float3 at, faces;
    if (!SplashAt(s, at, faces))
        return o;
    float3 v = DropInView(at), out3 = DropInView(faces);
    float2 here = v.xy / max(v.z, 1e-3);
    bool pane = (s.kind & 128u) != 0;
    if (v.z < (pane ? 0.2 : 0.4) || any(abs(here) > lens.xy * 1.02))
        return o;

    // Is what it landed on still there? Something in front of it hides it; and if what it lay on has gone from there, a door, a ship, somebody's shoulder, it goes too.
    // (How far off a surface is goes by up to so much from one pixel to the next: more the flatter it is seen.)
    float pixel = 2.0 * splashClock.z * v.z, square = dot(out3, v), slant = v.z * length(out3.xy) / max(abs(square), 1e-3);
    float solid = 1.0 / max(SplashNear((int2)((0.5 + float2(0.5, -0.5) * here / lens.xy) / dropSway.zw)), 1e-9);
    // (Of a window nothing is seen there: what is behind it is, and only what is in front of it hides it.)
    float near = 0.04 + 0.004 * v.z + 1.5 * pixel * slant;
    if (solid < v.z - near || (!pane && solid > v.z + near))
        return o;

    // How much of it is to be seen? (Under this the picture drops it pixel by pixel.)
    float flat = saturate(abs(square) / max(length(v), 1e-3)), left = SplashFacing(flat, saturate(dot(faces, fallsUp.xyz))) * splashShows.y;
    left *= 1.0 + splashVary.x * (2.0 * SplashOwn(id / 6, s).x - 1.0);
    if (left <= 0.004)
        return o;

    // Its shape on the picture: `rise` is the way its surface faces there. Not smaller than can be seen: a far one is a speck, the fainter for being drawn larger than it is.
    float size = splashLook.x * SplashLarge(chance) * (pane ? 0.75 : 1.0);
    float2 rise = out3.xy - here * out3.z;
    float tall = min(length(rise), 1.0);
    rise = tall > 1e-3 ? normalize(rise) : float2(0.0, 1.0);
    float drawn = max(size, 1.1 * pixel), fainter = size / drawn;
    uint corner = id % 6;
    corner = corner < 3 ? corner : corner == 3 ? 2 : corner == 4 ? 1 : 3;
    float edge = 1.0 + pixel / drawn;
    float2 on = float2((corner & 1) ? edge : -edge, corner >= 2 ? max(1.35 * tall + 0.16, flat) + edge - 1.0 : -max(flat, 0.35) - (edge - 1.0));
    float2 spot = here + (float2(rise.y, -rise.x) * on.x + rise * on.y) * (drawn / v.z);
    o.pos = float4(spot / lens.xy * v.z, 0.5 * v.z, v.z);
    o.on = float3(on, v.z);
    o.light = float4(f16tof32(s.light & 0xFFFF), f16tof32(s.light >> 16), f16tof32(s.more & 0xFFFF), f16tof32(s.more >> 16) * fainter * (pane && square > 0.0 ? 0.8 : 1.0));     // (from behind it is seen through the pane)
    o.how = float4(t, max(flat, 0.12), tall, saturate((drawn / pixel - 2.5) / 5.0));
    o.light.rgb = min(o.light.rgb * splashShows.z, 60000.0);        // (brighter than that a pixel counts as broken and is left out: BadWeatherPixel)
    o.own = float4(chance * 6.2831853, pixel / drawn, pane ? 1e9 : near + 2.0 * size, left);
    return o;
}

float4 PSSplash(SplashSeen i) : SV_Target
{
    // Hidden by what is in front of it. (Its middle has been looked at already: this cuts it off along the edge of a near thing.)
    float solid = DropSolid(i.pos.xy * dropSway.zw), t = i.how.x, fades = 1.0 - t;
    clip(solid - i.on.z + 0.06 + 0.02 * i.on.z);
    // (And nothing of it over grass that it lies among: what lands between two blades is not to be seen on them. A window is not among what stands behind it.)
    [branch] if (solid < i.on.z + 0.5 && i.own.z < 1e8 && SplashGrows(SplashWhat((int2)i.pos.xy)))
        discard;
    float soft = max(i.own.y, 0.05);

    // Far off: a speck that is there and goes.
    float2 round = i.on.xy * float2(1.0, 1.0 / max(i.how.y, 0.6)) - float2(0.0, 0.25 * i.how.z);
    float speck = saturate(1.0 - dot(round, round)) * fades * 0.8, shape = 0.0;
    [branch] if (i.how.w > 0.0)
    {
        // The ring, lying on the surface: it runs outwards and thins.
        float2 lies = float2(i.on.x, i.on.y / i.how.y);
        float runs = 0.25 + 0.65 * sqrt(t), wide = 0.10 + 0.16 * fades;
        shape = saturate((wide + soft - abs(length(lies) - runs)) / (wide + soft)) * fades * fades * 0.55;
        shape = solid > i.on.z + i.own.z ? 0.0 : shape;       // (there is no surface for it to lie on past the edge of a thing: round a railing it hung in the air)

        // The burst where the drop hit, at first; and what is thrown up from it: five drops that go up and outwards and come down again.
        float2 burst = (i.on.xy - float2(0.0, 0.25 * i.how.z * t)) / float2(0.34, 0.20 + 0.45 * i.how.z);
        shape += saturate(1.0 - dot(burst, burst)) * saturate(1.0 - 2.2 * t) * 1.1;
        [unroll] for (int k = 0; k < 5; k++)
        {
            float angle = i.own.x + k * 1.2566371 + 0.5 * sin(i.own.x * 3.0 + k * 2.1), high = 0.75 + 0.45 * sin(i.own.x * 5.0 + k * 3.7);
            float2 way = float2(cos(angle), sin(angle) * i.how.y) * (0.2 + 0.7 * t) + float2(0.0, i.how.z * high * 4.0 * t * (1.05 - t));
            float thick = 0.13 * (1.0 - 0.45 * t) + 0.5 * soft;
            float2 from = (i.on.xy - way) / thick;
            shape += saturate(1.0 - dot(from, from)) * saturate(2.5 * fades) * saturate(9.0 * t - 0.6) * 0.9;      // (not before they have left the burst: together the two were a small star)
        }
    }

    float shows = saturate(lerp(speck, shape, i.how.w) * i.light.w) * i.own.w;
    clip(shows - 0.004);
    float4 result = float4(i.light.rgb * shows, min(shows * 0.6, 1.0));       // (some of what is behind it is seen through it: it adds more light than it hides)
    return BadWeatherPixel(result) ? 0.0 : result;
}
