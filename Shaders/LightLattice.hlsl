// The light from all round, by lattices: what the card works out. LL_PART says which step:
//   1  how the sky stands now: the light of the open ground, and the nine numbers of the sky for the world and for each grid in its own axes
//   2  what each of a grid's six sides gets from that in the open
//   3  asks some points of a lattice anew (or, sweep 99, says they are not known yet)
//   4  what lies between each eight points: nothing at all, or something that has to be looked past
//   5  every frame: each point's shares times the sky and the sun of now, into the lit picture
//   6  what one lattice knows, put into another of the same step that lies elsewhere
// docs-research/refactor/light, papers 4, 6, 8, 9: the sums are those of their test benches.
#include "LightLattice.hlsli"

#define LL_WORDS 43         // of a point: 0 not known, 1 in the open, 2 inside something; then six sides of seven words: nine numbers for the sky, three for the sun off walls in colour, two for the colour of what the sky sends by way of walls, in half floats
#define LL_SIDE 7
#define LL_MORE 14

cbuffer LLRun : register(b13)
{
    uint4 job;          // x: the lattice; y: points a side of 64 to go over in this go, the first; z: how many; w: which sweep
    int4 boxLow;        // the box of points asked, from the lattice's first point; w: per mille of the new answer to mix in, 0: the plain mean of all sweeps
    uint4 boxMany;      // w: rays to a point
};

float3 LLAxis(uint k) { float s = (k & 1) ? -1.0 : 1.0; return k < 2 ? float3(s, 0, 0) : k < 4 ? float3(0, s, 0) : float3(0, 0, s); }

// Where a point of a lattice is kept: the points go round as a ring, so that a lattice can go along with the camera and keep what it knows.
uint LLSlot(uint f, uint3 c)
{
    uint3 n = (uint3)(llMany[f].xyz + 0.5);
    c = LLRing(f, c);
    return c.x + n.x * (c.y + n.y * c.z);
}

#if LL_PART == 1 || LL_PART == 2
RWStructuredBuffer<float4> Sky : register(u0);
#endif

#if LL_PART == 1
Texture2D<float4> SkyPicture : register(t0);       // the sky as the plugin draws it all round, 128 x 64 (PSProbe)

// THE ONE PLACE where this asks what light comes from a way: the sky as the one record of light draws it (Sky.cs, PSProbe). Its alpha is the sky's own share; the rest is
// planets and moons (LightBodies), which reach a surface by the night's own light (WS_NightLight, with the moon's shadow) times how open the place is, and are left out here
// so as not to be counted twice.
float3 LLSkyFrom(float3 way)
{
    float2 p = float2(atan2(way.z, abs(way.x) + abs(way.z) < 1e-5 ? 1.0 : way.x) / 6.2831853 + 0.5, 0.5 - asin(clamp(way.y, -1.0, 1.0)) / LL_PI) * float2(128.0, 64.0);
    float4 seen = SkyPicture.Load(int3((int)p.x & 127, clamp((int)p.y, 0, 63), 0));
    return max(seen.rgb * saturate(seen.a), 0.0) * llGround.w;
}

// The shadow of cloud on what was in view in the last frame (Sky.cs, PSShade): the sun that is thrown on from the ground and the walls round here has come through the same cloud.
Texture2D<float2> ShadePicture : register(t1);
float LLSunComes()
{
    uint w, h;
    ShadePicture.GetDimensions(w, h);
    float2 had = Sky[LL_SAYS + 3].xy;
    if (w < 8)
        return 1.0;
    float passes = 0.0, count = 0.0;
    [loop] for (uint y = 0; y < 18; y++)
        [loop] for (uint x = 0; x < 32; x++)
        {
            float2 s = ShadePicture.Load(int3((int)((x + 0.5) * w / 32.0), (int)((y + 0.5) * h / 18.0), 0));
            passes += (1.0 - saturate(s.x)) * saturate(s.y);
            count += saturate(s.y);
        }

    // (Nothing but sky in view: as it was.)
    float now = count > 4.0 ? passes / count : had.y > 0.5 ? had.x : 1.0;
    return had.y > 0.5 ? lerp(had.x, now, 0.08) : now;
}

// Lights in the sky that have a way and a width of their own: planets and moons. xyz towards it, w the cosine of half its width; then rgb its light, as a disc of one brightness.
cbuffer LLDiscs : register(b11)
{
    float4 llDiscs;             // x: how many; yzw: a light from all of the sky alike beside them
    float4 llDisc[16];
};

float LLStands(float3 to) { return saturate((dot(to, llUp.xyz) - llUp.w) * 20.0 + 0.5); }       // whether one is over the horizon

float3 LLWay(uint2 at) { float lat = (0.5 - (at.y + 0.5) / 32.0) * LL_PI, lon = ((at.x + 0.5) / 64.0 - 0.5) * 2.0 * LL_PI; return float3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon)); }

groupshared float4 gGround;
groupshared float3 gPart[64];
groupshared float gMean[64];
groupshared float3 gLevel;
groupshared float gComes;

[numthreads(64, 2, 1)]
void main(uint3 i : SV_DispatchThreadID, uint at : SV_GroupIndex)
{
    uint x, y, j;
    // The light on level ground by the camera, and what that throws back.
    if (i.y == 0)
    {
        float3 sum = 0.0;
        float mean = 0.0;
        for (y = 0; y < 32; y++)
        {
            float3 d = LLWay(uint2(i.x, y));
            float up = dot(d, llUp.xyz), patch = sqrt(max(1.0 - d.y * d.y, 0.0)) * (2.0 * LL_PI / 64.0) * (LL_PI / 32.0);
            if (up > llUp.w)
            {
                float3 l = (LLSkyFrom(d) + llDiscs.yzw) * patch;
                sum += l * max(up, 0.0);
                mean += LLLum(l);
            }
        }

        gPart[i.x] = sum;
        gMean[i.x] = mean;
    }

    GroupMemoryBarrierWithGroupSync();
    if (at == 0)
    {
        float3 sum = 0.0;
        float mean = 0.0;
        for (x = 0; x < 64; x++)
        {
            sum += gPart[x];
            mean += gMean[x];
        }

        uint discs = min((uint)(llDiscs.x + 0.5), 8);
        for (j = 0; j < discs; j++)
            mean += LLLum(llDisc[j * 2 + 1].rgb) * (LLStands(llDisc[j * 2].xyz) * 2.0 * LL_PI * (1.0 - llDisc[j * 2].w));
        for (j = 0; j < discs; j++)
            sum += llDisc[j * 2 + 1].rgb * (LLStands(llDisc[j * 2].xyz) * 2.0 * LL_PI * (1.0 - llDisc[j * 2].w) * max(dot(llDisc[j * 2].xyz, llUp.xyz), 0.0));
        gLevel = sum;
        gComes = LLSunComes();
        gGround = float4((sum + llBeam.rgb * gComes * max(dot(llSun.xyz, llUp.xyz), 0.0)) * llGround.rgb / LL_PI, mean / (2.0 * LL_PI));
    }

    GroupMemoryBarrierWithGroupSync();

    // (Seventy two sums: nine for the world, nine for each grid.)
    if (at < LL_SIDES)
    {
        uint who = at / 9, k = at % 9;
        float3 sum = 0.0;
        [branch] if (who == 0 || llLow[who - 1].w > 0.5)
        {
            [loop] for (y = 0; y < 32; y++)
                [loop] for (x = 0; x < 64; x++)
                {
                    float3 d = LLWay(uint2(x, y));
                    float n[9];
                    LLNine(who == 0 ? d : LLTurnInto(who - 1, d), n);
                    float3 l = dot(d, llUp.xyz) > llUp.w ? LLSkyFrom(d) + llDiscs.yzw : gGround.rgb;
                    sum += l * (n[k] * sqrt(max(1.0 - d.y * d.y, 0.0)));
                }

            sum *= (2.0 * LL_PI / 64.0) * (LL_PI / 32.0);
            uint discs = min((uint)(llDiscs.x + 0.5), 8);
            [loop] for (j = 0; j < discs; j++)
            {
                float3 d = llDisc[j * 2].xyz;
                float n[9];
                LLNine(who == 0 ? d : LLTurnInto(who - 1, d), n);
                sum += llDisc[j * 2 + 1].rgb * (n[k] * LLStands(d) * 2.0 * LL_PI * (1.0 - llDisc[j * 2].w));
            }
        }

        Sky[at] = float4(sum, 0.0);
    }

    if (at == LL_SIDES)
    {
        Sky[LL_SAYS] = gGround;
        // (The lit picture has eleven bits and no more than six of them for how bright: kept near one, by night too.)
        Sky[LL_SAYS + 1] = 0.5 / max(max(gGround.w, LLLum(gGround.rgb)), 1e-9);
        Sky[LL_SAYS + 2] = float4(gLevel, 0.0);
        Sky[LL_SAYS + 3] = float4(gComes, 1.0, 0.0, 0.0);
    }
}
#endif

#if LL_PART == 2
[numthreads(48, 1, 1)]
void main(uint3 i : SV_DispatchThreadID)
{
    uint who = i.x / 6;
    float n[9];
    LLNine(LLAxis(i.x % 6), n);
    float3 sum = 0.0;
    for (uint j = 0; j < 9; j++)
        sum += Sky[who * 9 + j].rgb * (n[j] * LLWide[j]);
    Sky[LL_SIDES + i.x] = float4(max(sum, max(Sky[who * 9].rgb * (n[0] * LLLeast), 1e-9)), 0.0);
}
#endif

#if LL_PART == 3
RWByteAddressBuffer Points : register(u0);      // the lattice asked
ByteAddressBuffer Other : register(t0);         // and the grid's other one
Texture3D<float4> Bright : register(t1);        // the mean colour of each cell
Texture3D<float4> BrightLand : register(t2);

uint LLRead(bool own, uint at) { uint v; [branch] if (own) v = Points.Load(at * 4); else v = Other.Load(at * 4); return v; }
float LLShare(bool own, uint probe, uint side, uint j) { uint w = LLRead(own, probe * LL_WORDS + 1 + side * LL_SIDE + (j >> 1)); return f16tof32((j & 1) ? w >> 16 : w); }

float3 LLColour(uint g, float3 p)       // p in metres from the corner of the box
{
    int3 c = (int3)floor(p / llSize[g].y), n = (int3)(llCells[g].xyz + 0.5);
    c = clamp(c, 0, n - 1);
    float3 v;
    [branch] if (g == LL_LAND)
    {
        c += (int3)(llTurn.xyz + 0.5);
        v = BrightLand.Load(int4(c >= n ? c - n : c, 0)).rgb;
    }
    else
        v = Bright.Load(int4(c.x + (int)(llCells[g].w + 0.5), c.yz, 0)).rgb;
    return v;
}

// The point of the grid's lattices nearest a place on a wall, on the side the wall looks to: not one past a thin wall.
bool LLNear(uint g, uint f, float3 x, int axis, float m, out uint probe, out bool own)
{
    probe = 0;
    own = true;
    [loop] for (uint l = 0; l < 2; l++)
    {
        uint e = g * 2 + l;
        if (llMany[e].x < 1.5)
            continue;
        float3 u = (x - llFrom[e].xyz) / llFrom[e].w;
        int3 c = (int3)floor(u + 0.5);
        float ua = axis == 0 ? u.x : axis == 1 ? u.y : u.z;
        int along = m > 0.0 ? (int)ceil(ua + 0.08) : (int)floor(ua - 0.08);
        c = axis == 0 ? int3(along, c.yz) : axis == 1 ? int3(c.x, along, c.z) : int3(c.xy, along);
        if (all(c >= 0) && all(c < (int3)(llMany[e].xyz + 0.5)))
        {
            probe = LLSlot(e, c);
            own = e == f;
            if (LLRead(own, probe * LL_WORDS) != 1)
                continue;
            float3 at = x + (axis == 0 ? float3(m, 0, 0) : axis == 1 ? float3(0, m, 0) : float3(0, 0, m)) * (0.03 * llSize[g].x), way = llFrom[e].xyz + c * llFrom[e].w - at;
            float far = length(way), t, through = 1.0;
            int a;
            if (LLMarch(g, at, way / far, far, t, a, through) || through < 0.5)
                continue;
            return true;
        }
    }

    return false;
}

#define LL_FAR 400.0

[numthreads(64, 1, 1)]
void main(uint3 i : SV_DispatchThreadID)
{
    if (i.x >= job.z)
        return;
    uint f = job.x, g = f / 2, n = job.y + i.x, j, k;
    int3 c = boxLow.xyz + int3(n % boxMany.x, n / boxMany.x % boxMany.y, n / (boxMany.x * boxMany.y));
    if (any(c < 0) || any(c >= (int3)(llMany[f].xyz + 0.5)))
        return;
    uint probe = LLSlot(f, c), sweep = job.w;
    if (sweep == 99)
    {
        Points.Store(probe * LL_WORDS * 4, 0);
        return;
    }

    float3 o = llFrom[f].xyz + c * llFrom[f].w;
    if (LLLevelAll(g, o) >= 2)
    {
        Points.Store(probe * LL_WORDS * 4, 2);
        return;
    }

    bool fresh = Points.Load(probe * LL_WORDS * 4) != 1;
    float sum[84];
    for (j = 0; j < 84; j++)
        sum[j] = 0.0;
    uint rays = boxMany.w, near = (uint)(llSize[g].w + 0.5);
    float3 sunHere = LLTurnInto(g, llSun.xyz);
    float turn = frac(0.5 + sweep * 0.61803399);      // (a later sweep's rays go between the earlier ones' and are added to the mean: the answer grows finer, then stands still)
    [loop] for (uint r = 0; r < rays; r++)
    {
        float y = 1.0 - 2.0 * (r + turn) / rays, q = sqrt(max(1.0 - y * y, 0.0)), a = r * 2.39996323 + sweep * 1.17;
        float3 d = float3(cos(a) * q, y, sin(a) * q);
        float t, through = 1.0;
        int axis;
        float got[LL_MORE];
        for (j = 0; j < LL_MORE; j++)
            got[j] = 0.0;
        bool hit = LLMarch(g, o, d, LL_FAR, t, axis, through);
        uint who = g;
        [branch] if (near != 0)       // (what else rests round it is in the way as well)
        {
            float3 ow = LLOut(g, o), dw = LLTurnOut(g, d);
            float best = hit ? t : LL_FAR;
            // Visit the same neighbours in ascending order, skipping empty slots.
            [loop] for (uint rest = near; rest != 0; rest &= rest - 1u)
            {
                uint h = firstbitlow(rest);
                float t9, by = 1.0;
                int a9;
                if (LLMarch(h, LLInto(h, ow), LLTurnInto(h, dw), best, t9, a9, by))
                {
                    best = t9;
                    who = h;
                    axis = a9;
                }

                through *= by;
            }

            t = best;
            hit = hit || who != g;
        }

        float3 tint = 1.0;
        if (hit)
        {
            // Where it met something, whose side it is, and which of the six ways that side looks in this grid's own axes.
            float3 wall, share3 = 0.0, atHit = o + d * t;
            float m;
            int side1;
            float3 normal;      // in this grid's axes
            if (who == g)
            {
                float da = axis == 0 ? d.x : axis == 1 ? d.y : d.z;
                m = da > 0.0 ? -1.0 : 1.0;
                normal = axis == 0 ? float3(m, 0, 0) : axis == 1 ? float3(0, m, 0) : float3(0, 0, m);
                side1 = axis;
                wall = LLColour(g, atHit - normal * (0.02 * llSize[g].y) - llLow[g].xyz);
            }
            else
            {
                float3 dh = LLTurnInto(who, LLTurnOut(g, d));
                float3 nh = axis == 0 ? float3(-sign(dh.x), 0, 0) : axis == 1 ? float3(0, -sign(dh.y), 0) : float3(0, 0, -sign(dh.z));
                normal = LLTurnInto(g, LLTurnOut(who, nh));
                float3 an = abs(normal);
                side1 = an.x > an.y && an.x > an.z ? 0 : an.y > an.z ? 1 : 2;
                m = (side1 == 0 ? normal.x : side1 == 1 ? normal.y : normal.z) > 0.0 ? 1.0 : -1.0;
                wall = LLColour(who, LLInto(who, LLOut(g, atHit)) - nh * (0.02 * llSize[who].y) - llLow[who].xyz);
            }

            float light = max(LLLum(wall), 1e-4);
            uint p2, side2 = side1 * 2 + (m > 0.0 ? 0 : 1);
            bool own;
            float3 x = o + d * (t - (who == g ? 0.016 : 0.1) * llSize[g].x);
            [branch] if (sweep > 0 && LLNear(g, f, x, side1, m, p2, own))
            {
                for (j = 0; j < 9; j++)
                    got[j] = light * LLShare(own, p2, side2, j);
                for (j = 0; j < 3; j++)
                    got[9 + j] = wall[j] * LLShare(own, p2, side2, 9 + j);
                float r2 = LLShare(own, p2, side2, 12), b2 = LLShare(own, p2, side2, 13);
                tint = wall / light * float3(r2, max(1.0 - 0.2126 * r2 - 0.0722 * b2, 0.0) / 0.7152, b2);
                float lt = max(LLLum(tint), 1e-4);
                tint /= lt;
                for (j = 0; j < 9; j++)
                    got[j] *= lt;
            }
            else if (who != g)
            {
                // (Beyond its own points: as an open wall would have it.)
                float b9[9];
                LLNine(normal, b9);
                for (j = 0; j < 9; j++)
                    got[j] = light * 0.6 * b9[j] * LLWide[j];
                tint = wall / light;
            }

            float facing = dot(sunHere, normal);
            if (facing > 0.0 && llHead.x > 0.5)
            {
                float3 xs = atHit + normal * (0.1 * llSize[who].x);
                float ts, by = 1.0;
                int as;
                bool lit = !LLMarch(g, xs, sunHere, LL_FAR, ts, as, by);
                [branch] if (lit && near != 0)
                {
                    float3 xw = LLOut(g, xs);
                    [loop] for (uint rest = near; rest != 0 && lit; rest &= rest - 1u)
                    {
                        uint h = firstbitlow(rest);
                        lit = !LLMarch(h, LLInto(h, xw), LLTurnInto(h, llSun.xyz), LL_FAR, ts, as, by);
                    }
                }

                if (lit)
                {
                    float e = facing / LL_PI * by;
                    got[9] += wall.r * e;
                    got[10] += wall.g * e;
                    got[11] += wall.b * e;
                }
            }

            for (j = 0; j < LL_MORE; j++)
                got[j] *= through;
        }
        else
        {
            float b[9];
            LLNine(d, b);
            for (j = 0; j < 9; j++)
                got[j] = b[j] * through;
        }

        got[12] = tint.r * got[0];
        got[13] = tint.b * got[0];
        float3 w = abs(d) * (4.0 / rays);
        uint sx = d.x > 0.0 ? 0 : 14, sy = d.y > 0.0 ? 28 : 42, sz = d.z > 0.0 ? 56 : 70;
        for (j = 0; j < LL_MORE; j++)
        {
            sum[sx + j] += got[j] * w.x;
            sum[sy + j] += got[j] * w.y;
            sum[sz + j] += got[j] * w.z;
        }
    }

    for (k = 0; k < 6; k++)
    {
        float all = sum[k * 14];
        sum[k * 14 + 12] = all > 1e-6 ? sum[k * 14 + 12] / all : 1.0;
        sum[k * 14 + 13] = all > 1e-6 ? sum[k * 14 + 13] / all : 1.0;
    }

    float mix1 = fresh ? 1.0 : boxLow.w > 0 ? boxLow.w / 1000.0 : sweep > 2 ? 1.0 / (sweep - 1.0) : 1.0;
    for (k = 0; k < 42; k++)
    {
        uint at = (probe * LL_WORDS + 1 + k) * 4;
        float2 v = float2(sum[k * 2], sum[k * 2 + 1]);
        if (mix1 < 1.0)
        {
            uint had = Points.Load(at);
            v = lerp(float2(f16tof32(had), f16tof32(had >> 16)), v, mix1);
        }

        Points.Store(at, f32tof16(v.x) | (f32tof16(v.y) << 16));
    }

    Points.Store(probe * LL_WORDS * 4, 1);
}
#endif

#if LL_PART == 4
// 1: nothing at all stands between the eight points from here on, so that a surface there may simply take the mean of them. And 2: this point is in the open.
ByteAddressBuffer Points : register(t0);
RWTexture3D<uint> Clear : register(u0);
[numthreads(4, 4, 4)]
void main(uint3 i : SV_DispatchThreadID)
{
    // (Kept going round as the points are, so that it stays right when the lattice goes along with the camera. boxLow and boxMany: what is to be looked at again.)
    uint f = job.x, g = f / 2;
    int3 n = (int3)(llMany[f].xyz + 0.5), c = boxLow.xyz + (int3)i;
    if (any(c < 0) || any(c >= n) || any(i >= boxMany.xyz))
        return;
    uint v = all(c + 1 < n) ? 1 : 0;
    if (v)
    {
        [loop] for (uint k = 0; k < 8; k++)
            if (Points.Load(LLSlot(f, c + int3(k & 1, (k >> 1) & 1, k >> 2)) * LL_WORDS * 4) != 1)
                v = 0;
        float3 lo = llFrom[f].xyz + c * llFrom[f].w - 0.99 * llSize[g].x;
        int m = (int)(llFrom[f].w / llSize[g].x + 2.5);
        [loop] for (int z = 0; z < m && v; z++)
            [loop] for (int y = 0; y < m && v; y++)
                [loop] for (int x = 0; x < m && v; x++)
                    if (LLLevelAll(g, lo + float3(x, y, z) * llSize[g].x) >= 2)
                        v = 0;
    }

    uint good = Points.Load(LLSlot(f, c) * LL_WORDS * 4) == 1 ? 2 : 0;
    Clear[LLRing(f, c) + int3(0, 0, (int)(llPlace[f].z + 0.5))] = v | good;
}
#endif

#if LL_PART == 5
ByteAddressBuffer Points : register(t0);
StructuredBuffer<float4> Sky : register(t1);
RWTexture3D<float3> Lit : register(u0);
[numthreads(8, 8, 4)]
void main(uint3 i : SV_DispatchThreadID)
{
    uint f = job.x, g = f / 2 + 1, k, j;
    uint3 n = (uint3)(llMany[f].xyz + 0.5);
    if (any(i >= n))
        return;
    uint probe = LLSlot(f, i);
    uint3 at = i + uint3(0, 0, (uint)(llPlace[f].z + 0.5));
    bool good = Points.Load(probe * LL_WORDS * 4) == 1;
    float3 sky[9];
    for (j = 0; j < 9; j++)
        sky[j] = Sky[g * 9 + j].rgb;
    float scale = Sky[LL_SAYS + 1].x;
    float3 beam = llBeam.rgb * Sky[LL_SAYS + 3].x;
    [unroll] for (k = 0; k < 6; k++)
    {
        float v[14];
        [unroll] for (j = 0; j < 7; j++)
        {
            uint w = Points.Load((probe * LL_WORDS + 1 + k * LL_SIDE + j) * 4);
            v[j * 2] = f16tof32(w);
            v[j * 2 + 1] = f16tof32(w >> 16);
        }

        float3 sum = 0.0;
        [unroll] for (j = 0; j < 9; j++)
            sum += v[j] * sky[j];
        sum = max(sum, max(sky[0] * (v[0] * LLLeast), 0.0)) * float3(v[12], max(1.0 - 0.2126 * v[12] - 0.0722 * v[13], 0.0) / 0.7152, v[13]) + float3(v[9], v[10], v[11]) * beam;
        Lit[at + uint3(k * (uint)(llPicture.w + 0.5), 0, 0)] = good ? max(sum, 0.0) * scale : 0.0;
    }
}
#endif

#if LL_PART == 6
// (The numbers of the go stand for other things here: job.xyz how many points the old one has each way, boxLow.xyz where the new one begins in it, job.w, boxLow.w and boxMany.w how
// many the new one has; boxMany.xyz where each begins in its ring, the old one's in the lower half.)
ByteAddressBuffer Was : register(t0);
RWByteAddressBuffer Points : register(u0);
[numthreads(4, 4, 4)]
void main(uint3 i : SV_DispatchThreadID)
{
    int3 many = int3(job.w, boxLow.w, boxMany.w), had = (int3)job.xyz, from = (int3)i + boxLow.xyz;
    if (any((int3)i >= many) || any(from < 0) || any(from >= had))
        return;
    int3 a = from + (int3)(boxMany.xyz & 0xffff), b = (int3)i + (int3)(boxMany.xyz >> 16);
    a = a >= had ? a - had : a;
    b = b >= many ? b - many : b;
    uint p = (a.x + had.x * (a.y + had.y * a.z)) * LL_WORDS, q = (b.x + many.x * (b.y + many.y * b.z)) * LL_WORDS;
    [loop] for (uint k = 0; k < LL_WORDS; k++)
        Points.Store((q + k) * 4, Was.Load((p + k) * 4));
}
#endif
