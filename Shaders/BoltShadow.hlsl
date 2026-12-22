// The shadows thrown by a bolt of lightning that stands outside the cloud (BoltShadow.cs). Run only in frames with such a bolt lit, and then only if what it was run for last has changed.
//
// It is over in an instant, so it is coarse: one place for each 8 x 8 pixels of the picture. For each: how much of the bolt's light gets there, 0 to 1, past the blocks of the grids near by
// (FallShadow.hlsl), past what the picture itself shows (people, trees, a ridge), past the ground and the hills, and past the cloud between. The lighting (SurfaceFlash.hlsli) reads it between
// its places, by how far off they are, and works out for each pixel by itself which way it faces.
//
// The light is one place on the bright part of the channel under the cloud, a few hundred metres up; four lines go from each place here to four heights on that part. So a shadow is
// sharp at the foot of what throws it and softer further off, and the staircase of so coarse a picture is smoothed besides.
//
// All places are metres from the camera along the axes of the world.

cbuffer BoltPass : register(b0)
{
    float4 lens;            // as the sky's: how far the picture opens each way, and the two numbers that turn its depth into metres
    float4 right, up, back; // the camera's axes
    float4 boltSize;        // the picture's width and height, and one over each
    float4 boltAt;          // xyz: the place that the light is taken to come from; w: how far from it shadows are looked for
    float4 boltTall;        // xyz: from there to the top of the bright part of the channel
    float4 boltPlanet;      // xyz: the planet's middle; w: 1 if there is a box of the cloud round the flash
    float4 boltSkyUp;       // for the skyline (BoltShadow.Hills.cs), as seen from the light, xyz: up; w: 1 if there is one
    float4 boltSkyToward;   // xyz: the way in the middle of it, level; w: how far up and down from the light the channel is bright
    float4 boltSkyAside;    // xyz: level across that
    float4 boltFrom;        // xyz: where the channel begins in the cloud; w: which of the two in the box it is
    float4 boltTo;          // xyz: where it ends
};

Texture2D<float> Depth : register(t0);
Texture2D<float4> Skyline : register(t1);       // how steeply the highest ground up to each distance (x) each way (y) stands, seen from four heights on the bright part of the channel, the lowest first
Texture3D<float> FlashBox : register(t2);       // how much cloud lies between the channel and the places round it (CloudDrawFlashFill.hlsl)
SamplerState Smooth : register(s0);
RWTexture2D<float2> BoltTo : register(u0);      // x: how much of the light gets there, -1 where nothing is drawn, -2 where the surface is turned away; y: how far off the surface is

#include "FallShadow.hlsl"

float BoltDeep(int2 at)
{
    float drawn = Depth.Load(int3(clamp(at, 0, (int2)boltSize.xy - 1), 0));
    return drawn <= 0.0 ? 0.0 : abs(lens.w / (drawn + lens.z));
}

float3 BoltRay(float2 at)
{
    float2 uv = at * boltSize.zw;
    return right.xyz * ((uv.x * 2.0 - 1.0) * lens.x) + up.xyz * ((1.0 - uv.y * 2.0) * lens.y) - back.xyz;
}

// Which way the surface faces (MoonShadow.hlsl, MoonFaces).
float3 BoltFaces(int2 at, float deep, float3 p)
{
    float l = BoltDeep(at - int2(1, 0)), r = BoltDeep(at + int2(1, 0)), a = BoltDeep(at - int2(0, 1)), b = BoltDeep(at + int2(0, 1));
    float2 mid = at + 0.5;
    float3 x = abs(l - deep) < abs(r - deep) ? p - BoltRay(mid - float2(1, 0)) * l : BoltRay(mid + float2(1, 0)) * r - p;
    float3 y = abs(a - deep) < abs(b - deep) ? p - BoltRay(mid - float2(0, 1)) * a : BoltRay(mid + float2(0, 1)) * b - p;
    float3 n = cross(y, x);
    float size = length(n);
    n = size > 1e-12 ? n / size : -normalize(p);
    return dot(n, p) > 0.0 ? -n : n;
}

// Past the blocks of the grids near by. `to`: from the place to the light. (As FallPastBlocksOn, but only as far as the light.)
float BoltPastBlocks(float3 p, float3 n, float3 to)
{
    int count = (int)(fallHead.x + 0.5);
    float through = 1.0;
    [loop] for (int e = 0; e < count && through > 0.0; e++)
    {
        float3 cell = FallInCells(e, p), way = FallTurned(e, to), box = fallBox[e].xyz;
        float most = max(max(abs(way.x), max(abs(way.y), abs(way.z))), 1e-4);
        way /= most;
        // (Most lines miss the box of a grid, and are done with here.)
        float3 per = 1.0 / (abs(way) < 1e-5 ? 1e-5 : way), one = -cell * per, other = (box - cell) * per, goesIn = min(one, other), goesOut = max(one, other);
        [branch] if (max(max(goesIn.x, goesIn.y), max(goesIn.z, 0.0)) < min(min(goesOut.x, goesOut.y), min(goesOut.z, most)))
        {
            [branch] if (all(cell > -0.4) && all(cell < box + 0.4))
            {
                float3 leaves = normalize(FallTurned(e, n));
                cell += leaves * 0.03125;
                [loop] for (int k = 0; k < 3 && FallLevelAt(e, cell) > 0; k++)
                    cell += leaves * 0.125;
            }

            through *= 1.0 - FallSolidOnLine(e, cell, way, 0.0, most);
        }
    }

    return through;
}

// Past what the picture shows: close by for people, plants and stones, and further out for ridges and whatever no map has. What is seen from in front is taken to be as thick as a small part
// of the way gone, and of how far off it is itself. (With a third of the way a ship was as deep as it was wide and threw squares beside its shadow, and the struts of a cockpit marked the plain.)
float BoltPastPicture(float3 p, float3 n, float3 l, float dist, float nudge)
{
    float away = length(p), through = 1.0, first = 0.004 * away + 0.02, last = min(dist * 0.9, max(away * 1.5, 12.0));
    float3 from = p + n * first;
    float grows = log(max(last / (first * 3.0), 2.0));
    [loop] for (int k = 0; k < 14; k++)
    {
        float s = first * 3.0 * exp(grows * (k + nudge) / 14.0);
        float3 q = from + l * s;
        float deep = -dot(q, back.xyz);
        if (deep < 0.05)
            break;
        float2 at = float2(dot(q, right.xyz) / (deep * lens.x) * 0.5 + 0.5, 0.5 - dot(q, up.xyz) / (deep * lens.y) * 0.5);
        if (any(at != saturate(at)))
            break;
        float there = BoltDeep((int2)(at * boltSize.xy)), behind = deep - there;
        if (there > 0.0 && behind > first && behind < min(0.4 + 0.12 * s, 0.1 + 0.3 * there))
            return 0.0;
    }

    return 1.0;
}

// Past the ground near by, by the maps of its height that keep the rain off (a metre to a place for 64 m about, four for 256 m).
float BoltPastGround(float3 p, float3 n, float3 l, float dist)
{
    float blocked = 0.0;
    [branch] if (fallLies[FALL_STRAIGHT * 2].x > 0.5 || fallLies[FALL_STRAIGHT * 2 + 1].x > 0.5)
    {
        [loop] for (int k = 0; k < 9 && blocked < 1.0; k++)
        {
            float s = 2.5 * exp(0.52 * k);
            if (s > dist)
                break;
            float4 from = float4(p + n * 1.5 + l * s, 1.0);
            [loop] for (uint m = FALL_STRAIGHT * 2; m < FALL_STRAIGHT * 2 + 2; m++)
            {
                float3 at = float3(dot(fallMap[m * 3], from), dot(fallMap[m * 3 + 1], from), dot(fallMap[m * 3 + 2], from));
                [branch] if (fallLies[m].x > 0.5 && all(at.xy >= 0.0) && all(at.xy < (float)FALL_PLACES))
                {
                    blocked = max(blocked, saturate((FallGround.Load(int4((int2)at.xy, m, 0)) - at.z) / (0.5 + 0.05 * s)));
                    break;
                }
            }
        }
    }

    return 1.0 - blocked;
}

// Past the hills: is the place lower than the skyline, seen from the light? The part of the bright channel that stands clear of it.
float BoltPastHills(float3 p)
{
    [branch] if (boltSkyUp.w < 0.5)
        return 1.0;
    float3 off = p - boltAt.xyz;
    float over = dot(off, boltSkyUp.xyz);
    float2 level = float2(dot(off, boltSkyToward.xyz), dot(off, boltSkyAside.xyz));
    float far = max(length(level), 1.0), turn = atan2(level.y, level.x) / 3.14159265 * sinh(3.0);
    // (Up to a ring short of the place itself: the slope that it lies on would shade it. What is that near is the business of the others.)
    float2 at = float2(log(far / 15.0) / log(600.0) - 1.2 / 64.0, sign(turn) * log(abs(turn) + sqrt(turn * turn + 1.0)) / 3.0 * 0.5 + 0.5);
    [branch] if (at.x <= 0.0)
        return 1.0;
    // (How many metres under the edge of the shade, for each of the four heights; between two of them it goes evenly. As sure as the heights are.)
    float4 under = Skyline.SampleLevel(Smooth, at, 0) * far - (over + boltSkyToward.w * float4(1.0, 1.0 / 3.0, -1.0 / 3.0, -1.0));
    float sure = 3.0 + 0.006 * far;
    return 1.0 - dot(saturate((under.xyz + sure) / (max(under.xyz - under.yzw, 0.0) + 2.0 * sure)), 1.0 / 3.0);
}

// Through the cloud between: from the box that is filled for the flash's light on cloud (CloudDrawFlashBox.hlsl has the same measures).
float BoltPastCloud(float3 p)
{
    [branch] if (boltPlanet.w < 0.5)
        return 1.0;
    const float3 half0 = float3(13000.0, 13000.0, 9000.0), many = float3(48.0, 48.0, 32.0);
    float3 upward = normalize(boltFrom.xyz - boltPlanet.xyz), by = abs(upward.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 east = normalize(cross(by, upward)), north = cross(upward, east), m = p - boltFrom.xyz;
    float3 x = float3(dot(m, east), dot(m, north), dot(m, upward)) / half0 * sinh(1.8);
    float3 at = saturate(sign(x) * log(abs(x) + sqrt(x * x + 1.0)) / 1.8 * 0.5 + 0.5);
    at.z = (clamp(at.z * many.z, 0.5, many.z - 0.5) + boltFrom.w * many.z) / (2.0 * many.z);
    float3 ab = boltTo.xyz - boltFrom.xyz;
    float far = length(m - ab * saturate(dot(m, ab) / max(dot(ab, ab), 1.0)));
    return exp(-0.5 * FlashBox.SampleLevel(Smooth, at, 0) * 0.001 * far);
}

[numthreads(8, 8, 1)]
void CSBolt(uint3 id : SV_DispatchThreadID)
{
    int2 at = (int2)id.xy * 8 + 4;
    float deep = BoltDeep(at);
    [branch] if (deep <= 0.0)
    {
        BoltTo[id.xy] = float2(-1.0, 0.0);
        return;
    }

    float3 p = BoltRay(at + 0.5) * deep, n = BoltFaces(at, deep, p), to = boltAt.xyz - p;
    float dist = length(to), reaches = 1.0;
    [branch] if (dot(n, to) <= 0.0)
        reaches = -2.0;
    else [branch] if (dist < boltAt.w)
    {
        float cloud = BoltPastCloud(p);
        reaches = BoltPastHills(p);
        [branch] if (reaches * cloud > 0.02)
            reaches = min(reaches, BoltPastGround(p, n, to / dist, dist));
        [branch] if (reaches * cloud > 0.02)
        {
            // (Four pixels of the 8 x 8, each on the surface that is drawn at the middle one, and each to a height of its own on the channel.)
            static const float2 Spots[4] = { float2(-2.6, -0.9), float2(0.9, -2.6), float2(-0.9, 2.6), float2(2.6, 0.9) };
            // (Of sixteen heights: the four places of a square of 2 x 2 have four each of their own, and the lighting reads as much of each of the four. With the same four everywhere a soft edge was four hard ones.)
            static const float Heights[4] = { 0.0, 2.0, 1.0, 3.0 }, Turns[4] = { 0.125, 0.625, 0.875, 0.375 };
            float turn = Turns[(id.x & 1) + 2 * (id.y & 1)];
            float sum = 0.0, flat0 = dot(p, n);
            [loop] for (int k = 0; k < 4; k++)
            {
                float3 ray = BoltRay(at + 0.5 + Spots[k]), q = ray * clamp(flat0 / min(dot(ray, n), -1e-4), 0.8 * deep, 1.25 * deep), l = boltAt.xyz + boltTall.xyz * ((Heights[k] + turn) * 0.5 - 1.0) - q;
                float far = length(l);
                float through = BoltPastPicture(q, n, l / far, far, frac(k * 0.25 + turn * 0.25));
                [branch] if (through > 0.0 && fallHead.x > 0.5)
                    through *= BoltPastBlocks(q, n, l);
                sum += through;
            }

            // (The less of the two and not the one times the other: a hill that is in the picture as well was counted twice.)
            reaches = min(reaches, 0.25 * sum);
        }

        reaches *= cloud;

        reaches = lerp(reaches, 1.0, smoothstep(0.75, 1.0, dist / boltAt.w));
    }

    BoltTo[id.xy] = float2(reaches, min(deep, 60000.0));
}
