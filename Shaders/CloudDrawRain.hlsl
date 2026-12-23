// Far rain, snow curtains and drifting snow: one walk along each line of the rain's small picture (CloudDrawNear.cs, Rain). It stands behind the near rays' text for these shaders alone
// (CloudDraw.RainText), so that a word changed here does not have the near rays' walk built again.
//
// The same sums as RainWalk (Sky.cs), which the sky's other passes still draw by, each made as often as it needs. RainWalk makes all of them at every step of every line, nineteen in twenty of them
// of things that change over hundreds of metres. Here those stand in a coarse grid before the camera, a column for each square of 36 pixels (at 3840 x 2160) and nodes along it that part as the walk's
// own steps do: how hard it rains, how much of it is snow, where it comes to the ground, the cloud and the hills before the sun, and the light from all round (CSRainGrid). The grid is new in every
// frame and keeps nothing. The walk reads between its nodes and works out for itself only what is finer than they are: the sheets the gusts make, roofs and blocks, the shadows of ships and hills
// on the game's maps.
//
// RAIN_DRIFTS: with the dust in the air and the snow blown over the ground. They are two thirds of the shader's length, so there is a shader without them for when there are none.

cbuffer RainPart : register(b2)
{
    float4 oneShare;      // x: one cell in so many along a row; y: which of them this frame; z: how many places the next row's stand aside; w: -
    float4 oneBlown;      // xyz: how far the wind has carried what falls since the frame before, metres
    float4 oneDeep;       // x: how many times as fast the steps grow with distance (1 at the top of "Rain volume depth"); y: 1 with cells wider than at the top of "Rain volume detail"; z: metres from the camera to where the grid begins, 0 but for a camera over all weather; w: metres from its first node to its second
    float4 oneNodes;      // the grid: columns across, down, nodes along each, and pixels to a column
};

static const float RainGust = 24.0;      // metres of a step for each look at the gusts

// The two noises of WsGustSignal (Gusts.hlsli), their throws of the dice laid down in two pictures with depth (CloudDrawNear.cs, Dice): 32 and 128 of them each way.
Texture3D<float> GustBroad : register(t65);
Texture3D<float> GustFine : register(t66);

float GustRead(Texture3D<float> dice, float3 p, float period)
{
    float3 c = floor(p), f = p - c;
    f = f * f * (3.0 - 2.0 * f);
    return dice.SampleLevel(Tile, (c + f + 0.5) / period, 0);
}

float GustAt(float3 p)
{
    float field = 0.6 * GustRead(GustBroad, p / 128.0, 32.0) + 0.4 * GustRead(GustFine, p / 32.0, 128.0);
    return clamp((field - 0.5) * 3.0, -1.0, 1.0);
}

// ---- the grid ----
// (What a node says of its rain is kept times how hard it rains there, and divided by that again where it is read: so a node without any has nothing to say, and need not be asked.)
Texture3D<float4> GridFalls : register(t99);       // how hard it rains, in thousandths of what it hides in a metre; how far under the cloud's base, metres; and times the first: how much of it is snow; the cloud before the sun
Texture3D<float4> GridLands : register(t102);      // times the first: from the node to where the curtain through it comes to the ground, metres; how hard it rains a few hundred metres on towards the sun
Texture3D<float4> GridLight : register(t103);      // times the first: the light from all round, as drops throw it on; how much of the sun hills let by, nought where the sun counts for nothing

// The nodes: 64 m apart at the camera and further with distance, as fast as the walk's own steps at the finest. (From over the weather the first stands where it can begin, a little further from the next.)
float GridFar(float node) { return oneDeep.z + oneDeep.w / scaled.y * (pow(1.0 + scaled.y, node) - 1.0); }
float GridNode(float t) { return log(1.0 + max(t - oneDeep.z, 0.0) * scaled.y / oneDeep.w) / log(1.0 + scaled.y); }

// How hard it rains out of the cloud over a place (from the planet's middle), as RainIn has it before the sheets; how far under the cloud's base the place is (less than nothing: over it, and it is
// for the asker to leave the rain out there; further over it than `within`: none); how much of it is snow; and where the curtain through the place comes to the ground.
float RainFalls(float3 rel, float within, out float fallen, out float snow, out float3 landing)
{
    landing = rel;
    snow = 0.0;
    fallen = -6e4;
    Spot s = SpotOf(rel);
    [branch] if (!s.on)
        return 0.0;
    float base = FloorIn(s, 0.0).x + nestH.y;
    fallen = base - s.height;
    [branch] if (fallen <= -within)
        return 0.0;
    float4 dry = FloorIn(s, 3.0);
    float3 wind = WindAt(s);
    snow = dry.y;
    float under = max(fallen, 0.0), slower = 8.0 / lerp(8.0, max(trust2.w, 0.3), snow), depth = base - dry.z;
    float3 from = rel + wind * (Trails(under, depth) * slower);
    landing = from - wind * (Trails(max(depth, 0.0), depth) * slower) + s.w * (dry.z - s.height);
    float rate = Rains(from, snow);
    return rate <= 0.0 ? 0.0 : rate * 1.2 * tall.y * exp(-under * saturate((dry.x - 0.35) / 0.65) / 400.0 * scaled3.z);
}

#ifdef RAIN_GRID
RWTexture3D<float4> GridFallsTo : register(u0);
RWTexture3D<float4> GridLandsTo : register(u1);
RWTexture3D<float4> GridLightTo : register(u2);

#define GRID_SLAB 8u       // nodes of a column that are worked out one after another; the column's other lots of so many go beside them (one after another they were most of what the grid took, however few the columns)

[numthreads(8, 8, 1)]
void CSRainGrid(uint3 id : SV_DispatchThreadID)
{
    float stretch;
    float3 dir = Line((id.xy + 0.5) * oneNodes.w * oneSize.zw + shift.xy, stretch);
    float2 shell = Meets(dir, planet.w + sunGives.w), ball = Meets(dir, ground.x);
    float to = shell.y;
    if (ball.y >= ball.x && ball.x > 0.0)
        to = min(to, ball.x);
    to = min(to, max(shell.x, 0.0) + 150000.0 * scaled.x);

    float4 falls = float4(0.0, -6e4, 0.0, 0.0), lands = 0.0, lit = 0.0;
    float through = 1.0, t = 0.0;
    float3 dropLight = tuneG.x * 0.25 * sunGives.rgb / 1.1;
    bool over = false;
    // (Past the end of the line, and behind rain that nothing is seen through, the last node goes on: a line beside this one may read a little of it.)
    uint first = id.z * GRID_SLAB, ends = (uint)max(ceil(GridNode(to)), 0.0);
    [loop] for (uint n = first; n < min(first + GRID_SLAB, (uint)oneNodes.z); n++)
    {
        [branch] if (!over)
        {
            t = GridFar(min(n, ends));
            float3 p = Stood(dir, t) * t, rel = p - planet.xyz;
            falls = float4(0.0, -6e4, 0.0, 0.0);
            lands = lit = 0.0;
            // Rain needs either rain on the weather's map or air rising hard enough for a shower, somewhere within a few kilometres.
            [branch] if (CloudWet(rel))
            {
                // (Over the cloud's base there is none; but a node just over it is read together with the ones just under.)
                float next = GridFar(min(n, ends) + 1.0) - t, around = next * abs(dot(dir, normalize(rel))) * 1.5 + 0.04 * t + 50.0;
                float3 landing;
                float snowing;
                float hard = RainFalls(rel, around, falls.y, snowing, landing);
                falls.y = clamp(falls.y, -6e4, 6e4);
                [branch] if (hard > 0.0)
                {
                    float3 away;
                    float beneath, daylight, snowThere;
                    float shade = min(ShadeAt(p, 6, false, 0.5), 200.0);
                    falls = float4(hard, falls.y, hard * snowing, hard * shade);
                    lands.xyz = hard * (landing - rel);
                    float3 evenly = LitUnder(rel, 0.0, shade, daylight);
                    [branch] if (snowing > 0.0)
                    {
                        float lying = saturate(Kept.SampleLevel(Round, MapPlace(normalize(rel)), 0.0).g * 2.5);
                        evenly = SnowDiffuse(evenly, lying, snowing * daylight);
                    }
                    lit.rgb = hard * evenly * dropLight;
                    // (With so much cloud before the sun, what gets past it is not a hundredth of the light from all round, thrown on forwards as drops do it and all.)
                    [branch] if (recOn.w <= 0.5 || shade < log(max(dot(Sunlight(rel), RecSeen) * 650.0 / max(dot(evenly, RecSeen), 1e-9), 1e-6)))
                    {
                        lit.a = hard * (1.0 - Ridge(p, 6));
                        float beyond = RainFalls(rel + sun.xyz * 350.0, 0.0, beneath, snowThere, away);
                        lands.w = beneath > 0.0 ? hard * beyond * lerp(1.0, trust2.x, snowThere) : 0.0;
                    }
                    [flatten] if (falls.y > 0.0)
                        through *= exp(-hard * 1.1e-3 * lerp(1.0, trust2.x, snowing) * next);
                }
            }
            over = n >= ends || through < 0.002;
        }
        GridFallsTo[uint3(id.xy, n)] = falls;
        GridLandsTo[uint3(id.xy, n)] = lands;
        GridLightTo[uint3(id.xy, n)] = lit;
    }
}
#else

// Between how far and how far along the line a grid can stand in the way of what falls on it: for each grid the ball round its box, seen along the fall. (Asked once a line: a step asked every
// grid whether it stood over it, and most of the walk's cost was that, though a roof ends a few steps out. x > y: no grid anywhere.)
float2 RainRoofs(float3 dir)
{
    float2 span = float2(1e9, -1e9);
    [loop] for (int e = 0; e < (int)(fallHead.x + 0.5); e++)
    {
        float per = 1.0 / max(fallSpeed[e].w, 1e-3);
        float3 middle = 0.5 * fallBox[e].xyz - float3(fallRow[e * 3].w, fallRow[e * 3 + 1].w, fallRow[e * 3 + 2].w);
        middle = (fallRow[e * 3].xyz * middle.x + fallRow[e * 3 + 1].xyz * middle.y + fallRow[e * 3 + 2].xyz * middle.z) * per * per;
        float3 up = normalize(fallSpeed[e].xyz - fallGoes[FALL_NOW].xyz + float3(0.0, 1e-6, 0.0));
        float size = 0.5 * length(fallBox[e].xyz) * per;
        // Along the fall the ball is a disc and the line a line across it.
        float3 across = dir - up * dot(dir, up), aside = middle - up * dot(middle, up);
        float square = max(dot(across, across), 1e-6), nearest = dot(aside, across) / square;
        float left = size * size - dot(aside - across * nearest, aside - across * nearest);
        [flatten] if (left > 0.0)
        {
            float half1 = sqrt(left / square);
            span = float2(min(span.x, nearest - half1), max(span.y, nearest + half1));
        }
    }
    return span;
}

// How much of what falls on a stretch of the line gets past blocks and ground: FallenPast, with what cannot stand in the way left out.
float RainPast(float3 dir, float from, float far, float grain, float2 roofs)
{
    bool roofed = from + far > roofs.x && from < roofs.y;
    // (The maps of the ground go 256 m out, to 362 at their corners.)
    [branch] if (fallHead.y < 0.5 || !roofed && from > 370.0)
        return 1.0;
    int looks = from < 40.0 || from < 150.0 && from > 0.7 * fallsAt.w ? 2 : 1;
    float past = 0.0;
    [loop] for (int n = 0; n < looks; n++)
    {
        float3 place = dir * (from + far * (n + grain) / looks);
        float one = from > 370.0 ? 1.0 : FallPastGround(place, 0.0, FALL_NOW);
        [branch] if (one > 0.0 && roofed)
            one *= FallPastBlocks(place, fallGoes[FALL_NOW].xyz);
        past += one;
    }
    return past / looks;
}

Rained RainAlong(VOut i, float3 dir, float solid)
{
    Rained o;
    o.rain = float4(0.0, 0.0, 0.0, blowingNow.hides);
    o.more = float4(0.0, 0.0, 0.0, blowingNow.at / scaled.z);
    if (tall.y <= 0.001)
        return o;
    float2 shell = Meets(dir, planet.w + sunGives.w);
    if (shell.y < shell.x || shell.y <= 0.0)
        return o;
    float from = max(shell.x, 0.0), to = min(shell.y, solid);
    float2 ball = Meets(dir, ground.x);
    if (ball.y >= ball.x && ball.x > 0.0)
        to = min(to, ball.x);
    to = min(to, from + 150000.0 * scaled.x);
    if (to <= from + 0.5)
        return o;

    int2 cell4 = int2(i.pos.xy) & 3;
    float grain = (((cell4.x ^ cell4.y) & 1) * 8 + (cell4.y & 1) * 4 + (((cell4.x ^ cell4.y) >> 1) & 1) * 2 + ((cell4.y >> 1) & 1) + 0.5) / 16.0;
    float towards = dot(dir, sun.xyz);
    float dropWay = 0.5 + 0.5 * min(0.4224 / pow(max(1.5776 - 1.52 * towards, 0.002), 1.5), 12.0);
    float3 dropLight = tuneG.x * 0.25 * sunGives.rgb / 1.1;
    bool struck = flashAt[0].w + flashAt[1].w > 0.0;

    float3 light = 0.0, flashed = 0.0;
    float through = 1.0, reached = 0.0, counted = 0.0, t = from;
    // (The steps: with "Rain volume depth" lower they grow faster with distance, and are as fine as ever at the camera, where a long step would show as a band.)
    float grows = scaled.y * max(oneDeep.x, 1.0), first = 12.0;
    float2 roofs = RainRoofs(dir);
    float2 column = i.pos.xy * oneRain.z / (oneNodes.w * oneNodes.xy);
    [loop] for (int k = 0; k < 96; k++)
    {
        if (t >= to || through < 0.02)
            break;
        float stride = first + grows * t, length1 = min(stride, to - t);
        float at = t + length1 * lerp(grain, 0.5, LocalWeight(t));
        float3 place = float3(column, (GridNode(at) + 0.5) / oneNodes.z);
        float4 falls = GridFalls.SampleLevel(Smooth, place, 0);
        [branch] if (falls.x <= 0.0 || falls.y <= 0.0)
        {
            // (None within a few kilometres: on in long strides.)
            t += falls.y < -5e4 ? (first + scaled.y * t) * 4.0 : stride;
            continue;
        }

        float3 p = Stood(dir, at) * at, rel = p - planet.xyz;
        float per = 1.0 / falls.x, snowing = falls.z * per, drops = falls.x * 1e-3 * RainPast(dir, t, length1, grain, roofs);
        float4 lands = GridLands.SampleLevel(Smooth, place, 0) * per;
        float ripples = gusty.w * lerp(lasts.z, snowy.z, snowing) * saturate(2.0 - min(first + scaled.y * t, to - t) / 80.0);
        [branch] if (ripples > 0.001 && drops > 0.0)
        {
            int places = (int)clamp(ceil(length1 / RainGust), 1.0, 6.0);
            float signal = 0.0;
            float3 set = p + lands.xyz + herePos.xyz - gusty.xyz, up = normalize(rel), along = dir * length1, across = along - up * dot(along, up);
            // (The smallest gusts where the looks are close enough to find them, their mean where they are not, as in RainIn: asked for where the curtain passes the camera's height.)
            float fine = 0.0;
#ifdef SMALL_GUSTS
            [branch] if (gustSmall.w > 0.0)
            {
                float apart = length(across) / (9.0 * places);
                fine = exp(-apart * apart);
                set -= gustFoot.xyz;
            }
#endif
            [loop] for (int s = 0; s < places; s++)
            {
                float3 seat = set + across * ((s + 0.5) / places - 0.5);
                float one = GustAt(seat);
#ifdef SMALL_GUSTS
                [branch] if (fine > 0.004)
                    one = lerp(one, WsGustRide(one, WsGustPocket(seat - herePos.xyz + gusty.xyz, gustSmall.xyz, gustAlong.xyz, gustUp.xyz), gustSmall.w), fine);
#endif
                signal += one;
            }
            drops *= max(1.0 + ripples * 1.6 * signal / places, 0.0);
        }
        [branch] if (drops > 0.0)
        {
            float4 lit = GridLight.SampleLevel(Smooth, place, 0) * per;
            drops *= lerp(1.0, trust2.x, snowing);
            float wayNow = lerp(dropWay, 0.5 + 0.5 * dropWay, snowing), sunOn = 0.0, spread = 0.0;
            float3 sunlight = 0.0;
            [branch] if (lit.a > 0.0 || tuneE.y < 1.0)
                sunlight = Sunlight(rel);
            [branch] if (lit.a > 0.0)
            {
                float open = lit.a, shade = falls.w * per, beyond = lands.w * 1e-3;
                [branch] if (tuneC.w > 0.5 && at < 1500.0)
                    open *= lerp(1.0, WeatherSun(p, at, dir, 2.0 * min(at - t, t + length1 - at)), saturate((1500.0 - at) / 400.0));
                sunOn = exp(-shade) * open;
                float selfThick = drops * 385.0;
                if (sunOn > 0.01)
                {
                    selfThick = 1.1 * ((drops + beyond) * 175.0 + beyond * 350.0);
                    sunOn *= exp(-selfThick);
                }
                spread = SpreadIn(shade, selfThick) * open;
            }
            sunOn = 1.0 - (1.0 - sunOn) * saturate(tuneE.y);
            float shafts = lerp(1.0, max(tuneE.y, 1.0), exp(-drops * 330.0));
            float inside = 0.5 + 0.5 * exp(-drops * 385.0);
            float3 lights = sunlight * (sunOn * wayNow * shafts + spread) * dropLight + lit.rgb * (2.0 * inside);
            float taken = 1.0 - exp(-drops * 1.1 * length1 * (fallsAt.w > 1.0 ? Filled(at) : 1.0));
            float visible = through * taken;
            [branch] if (blowingNow.hides > 0.0)
                visible *= 1.0 - blowingNow.hides * saturate((t + length1 - blowingNow.at) / length1);
            light += visible * lights;
            [branch] if (struck)
                flashed += visible * (tuneG.x * 0.6) * FlashLit(p);
            if ((OneRainAt < 0.0 || t < OneRainAt) && taken > 0.0005)
                OneRainAt = t;
            reached += visible * at;
            counted += visible;
            through *= 1.0 - taken;
        }
        t += stride;
    }

    o.rain = float4(light, 1.0 - saturate((through - 0.02) / 0.98));
    o.more = float4(flashed, counted > 0.001 ? min(reached / counted / scaled.z, 60000.0) : 0.0);
    [branch] if (blowingNow.hides > 0.0)
    {
        float scale = 1.0 / max(1.0 - through, 0.98);
        float rain = min(counted * scale, o.rain.a);
        float both = o.rain.a + (1.0 - o.rain.a) * blowingNow.hides;
        blowingNow.hides = both - rain;
        o.more.a = (min(reached * scale / scaled.z, 60000.0 * rain) + blowingNow.at / scaled.z * blowingNow.hides) / both;
        o.rain.a = both;
    }
    return o;
}

// Where the line of a cell ends. With the cells at their finest: at what stands at its middle. In a wider one a railing or an antenna can lie between the middles of all the cells round about, and
// the pixels on it then had no rain of their own to take: it flickered as the view moved. So where one thing ends before another in such a cell, every other one takes the nearer and the next the further (as the
// squares of a chessboard lie), and a pixel at an edge finds both among the four about it.
float CellEnd(int2 cell, float3 dir, float2 uv, float stretch)
{
    float solid = Solid(dir, uv, stretch);
    [branch] if (oneDeep.y > 0.5)
    {
        float middle = 1.0 / max(solid, 1e-3), near1 = middle, far1 = middle, breaks = 0.0;
        [loop] for (int n = 0; n < 8; n++)
        {
            // (Two places at a time, on either side of the middle: on one flat face, however slanting, one over the distance goes evenly from the one to the other, and there is nothing to choose.)
            float2 aside = ((float2(n & 3, n >> 2) + 0.5) * 0.25 - 0.5) * oneRain.z * oneSize.zw;
            float slant, other;
            float3 way = Line(uv + aside, slant), back1 = Line(uv - aside, other);
            float one = 1.0 / max(Solid(way, uv + aside, slant), 1e-3), two = 1.0 / max(Solid(back1, uv - aside, other), 1e-3);
            near1 = max(near1, max(one, two));
            far1 = min(far1, min(one, two));
            breaks = max(breaks, abs(one + two - 2.0 * middle));
        }
        // (Not at the horizon, where ground a kilometre off ends before the sky: there it made dashes of a low band of blown snow.)
        [flatten] if (breaks > 0.1 * near1 && near1 > 0.0025)
            solid = 1.0 / (((cell.x ^ cell.y) & 1) != 0 ? near1 : max(far1, 1e-9));
    }
    return solid;
}

OneRained RainCell(VOut i)
{
    OneRained o;
    i.uv = i.pos.xy * oneRain.z * oneSize.zw;
    blowingNow = (DriftProfile)0;
    float2 uv = i.uv + shift.xy;
    float stretch;
    float3 dir = Line(uv, stretch);
    float solid = CellEnd(int2(i.pos.xy), dir, uv, stretch);
    weatherEnd = solid;
#ifdef RAIN_DRIFTS
    bool blows = drifty.x > 0.001 && nearAt.w * 0.96 >= 3.0;
    [branch] if (blows)
        DriftWalk(i, dir, solid);
#endif
    Rained r = RainAlong(i, dir, solid);
#ifdef RAIN_DRIFTS
    [branch] if (dusty.x > 0.0)
        DustOn(i, r);
    [branch] if (drifty.x > 0.001)
        DriftOn(i, r);
#endif
    o.rain = r.rain;
    o.at = float4(float2(max(OneRainAt, 0.0), max(r.more.a * scaled.z, 0.5)) * r.rain.a, blowingNow.hides, weatherEnd);
    o.flash = float4(r.more.rgb, 0.0);
    return o;
}

OneRained PSOneRainAll(VOut i) { return RainCell(i); }
#endif
