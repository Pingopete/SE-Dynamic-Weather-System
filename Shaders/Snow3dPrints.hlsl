// 3D snow, drifts: where wind and shelter lay more or less, into SnowDriftAt (SnowDeepPrints.Drifts.cs). Owner: prints and drifts.
// Worked out in tiles of 32 x 32 cells (4 m), a few a frame, and only near what stands about:
//   CSStands   how high what stands on the ground reaches over it at each cell, and how low the lowest thing hangs over it: from the picture of the blocks that keep the rain off (FallShadow.hlsl)
//   CSSoft     the same evened out over about half a metre: the picture has parts of 0.6 m, and a drift made from their corners is all lumps. A thin leg comes out low and broad, as its drift is.
//   CSDrift    what the wind lays behind that and takes away before it, and the soft edge of what lies dry; one step from what the map has now towards that
#include "SnowDeep.hlsli"
#include "FallShadow.hlsl"
cbuffer Part : register(b1)
{
    int4 u_part;            // xy = first cell of the tile; zw = first cell of all that is held (the map wraps: past its edge lies the other side)
    float4 u_how;           // x = how strongly the wind shapes it, the dial in it, 0 to 2; y = 1: at once, not by steps; z, w = how far one step goes: metres, share
    uint4 u_grids;          // x = a bit for each grid that is under way and leaves no drift
};
Texture2D<float2> StandsAt : register(t7);
Texture2D<float2> SoftAt : register(t8);
RWTexture2D<float2> Into : register(u0);

#define OPEN 9.0            // (nothing hangs over it)
#define PER (1.0 / (SNOW_DRIFT_CELLS * SNOW_DRIFT_CELL))

float2 Place(uint3 id) { return ((float2)(u_part.xy + (int2)id.xy) + 0.5) * SNOW_DRIFT_CELL; }
bool Held(float2 p) { float2 q = p / SNOW_DRIFT_CELL - (float2)u_part.zw; return all(q >= 1.0) && all(q <= SNOW_DRIFT_CELLS - 1.0); }
float2 Stands(float2 p) { return Held(p) ? StandsAt.SampleLevel(SnowRound, p * PER, 0) : float2(0.0, OPEN); }
float2 Soft(float2 p) { return Held(p) ? SoftAt.SampleLevel(SnowRound, p * PER, 0) : float2(0.0, 0.0); }

[numthreads(8, 8, 1)] void CSStands(uint3 id : SV_DispatchThreadID)
{
    float2 p = Place(id), said = float2(0.0, OPEN);
    float known, ground = SnowGroundHigh(p, known);
    [branch] if (known > 0.0)
    {
        float3 foot = SnowFromCamera(float3(p, ground)), at[6], up[6];
        int count = min((int)(fallHead.x + 0.5), 6);
        [loop] for (int e = 0; e < count; e++) { at[e] = FallInCells(e, foot); up[e] = FallTurned(e, s_up.xyz); }
        // Up from the ground by 30 cm at a time: what goes on from there without a gap stands on it, the first thing after a gap hangs over it.
        float most = 0.0, top = 0.0;
        [loop] for (int j = 0; j < 15; j++)
        {
            float high = 0.08 + 0.30 * j, stops = 0.0;
            [loop] for (int k = 0; k < count; k++)
                if (!(u_grids.x >> k & 1u))
                    stops = max(stops, FallLevelAt(k, at[k] + up[k] * high) / 3.0);
            if (stops < 0.3) continue;
            if (high - top > 0.65) { said.y = high; break; }
            top = high + 0.12;
            most = max(most, stops);
        }
        said.x = top * most;
    }
    Into[(u_part.xy + (int2)id.xy) & (SNOW_DRIFT_CELLS - 1)] = said;
}

[numthreads(8, 8, 1)] void CSSoft(uint3 id : SV_DispatchThreadID)
{
    float2 p = Place(id), sum = 0.0;
    float all_ = 0.0;
    [loop] for (int y = -2; y <= 2; y++)
        [loop] for (int x = -2; x <= 2; x++)
        {
            float2 o = float2(x, y) * 0.22, s = Stands(p + o);
            float w = exp(-dot(o, o) / 0.11);
            sum += w * float2(min(s.x, 2.5), s.y < 7.0 ? 1.0 : 0.0);
            all_ += w;
        }
    Into[(u_part.xy + (int2)id.xy) & (SNOW_DRIFT_CELLS - 1)] = sum / all_;
}

// As much of `much` as there is snow about to make it of: at most `most`, without a corner.
float Of(float much, float most) { return most <= 0.0 ? 0.0 : most * (1.0 - exp(-much / most)); }

[numthreads(8, 8, 1)] void CSDrift(uint3 id : SV_DispatchThreadID)
{
    float2 p = Place(id), here = Stands(p), w = s_wind.xy, aside = float2(-w.y, w.x);
    float given = SnowLies(p).x, covered = Soft(p).y, blows = u_how.x, blow1 = min(blows, 1.0);
    float within = smoothstep(0.10, 0.55, here.x);      // (nothing here goes over from one to the other at a stroke: each such line would be seen as a crease)

    // The edge of what lies dry is no line: evened out over a metre or so, but not through a wall. Within a wall it goes on for a hand's breadth, so that no gap is left along its foot.
    float much = 1.0 - within, sum = given * much, about = 2.0 * pow(covered, 4.0);
    [loop] for (int d = 0; d < 8; d++)
    {
        float2 to;
        sincos((d + 0.5) * 0.78539816, to.y, to.x);
        float seen = 1.0;
        [loop] for (int k = 0; k < 4; k++)
        {
            float far = 0.18 + 0.30 * k;
            float2 q = p + to * far;
            float stands = smoothstep(0.10, 0.55, Stands(q).x), hangs = max(Soft(q).y, stands) * (1.0 - far * 0.6);
            about += 0.5 * pow(hangs, 4.0);
            seen *= 1.0 - stands * (1.0 - within);
            float weight = exp(-far * far / 0.45) * seen * (1.0 - stands);
            sum += SnowLies(q).x * weight;
            much += weight;
        }
    }
    float fills = lerp(1.0, smoothstep(0.4, 1.8, much), within);
    float even = much > 0.02 ? sum / much : given;
    float evens = smoothstep(0.1, 0.6, sqrt(sqrt(min(about, 1.0))));
    float lies = lerp(given, even, evens) * fills;

    // What there is round about for the wind to carry.
    float most = max(even, given);
    [loop] for (int m = 0; m < 4; m++)
        most = max(most, SnowLies(p - w * (1.5 + m) + aside * ((m & 1) ? 1.2 : -1.2)).x);

    float lee = 0.0, ridge = 0.0, hollow = 0.0;
    [branch] if (blows > 0.01 && most > 0.0005)
    {
        [loop] for (int j = 0; j < 5; j++)
        {
            float s, c;
            sincos((j - 2) * 0.17, s, c);
            float2 way = float2(w.x * c - w.y * s, w.x * s + w.y * c);
            // (Even steps, no longer than what stands is evened out over, and each of the five begins a little further on: or their steps are seen as ribs in the snow.)
            float shift = ((j * 2) % 5) / 5.0, behind = 0.0, before = 0.0, cut = 0.0;
            [loop] for (int k = 0; k < 29; k++)
            {
                float far = 0.10 + 0.30 * (k + shift), high = Soft(p - way * far).x;       // (what stands up the wind: a tail in its lee, highest a little way behind it)
                if (high > 0.04) { float x = far / high; behind = max(behind, high * 0.55 * lerp(0.62, 1.0, smoothstep(0.0, 0.7, x)) * exp(-pow(x / 2.7, 1.5)) * smoothstep(8.6, 4.5, far)); }
                if (k > 14) continue;
                high = Soft(p + way * far).x;                   // (and down the wind: the wind turns down before it and scoops a hollow at its foot; what it took lies in a low bank before that)
                if (high > 0.04) { float x = far / high; before = max(before, high * 0.30 * exp(-(x - 1.15) * (x - 1.15) / 0.22) * smoothstep(4.4, 3.2, far)); cut = max(cut, saturate(high / 0.45) * smoothstep(0.85, 0.12, x)); }
            }
            lee += behind * 0.2; ridge += before * 0.2; hollow += cut * 0.2;
        }
        // The wind is squeezed past the ends of a thing and takes some away there.
        float ends = 0.0;
        [loop] for (int n = 0; n < 5; n++)
        {
            float far = 0.2 + 0.25 * n;
            ends = max(ends, saturate(max(Soft(p + aside * far).x, Soft(p - aside * far).x) * 1.5) * (1.0 - far / 1.4));
        }
        lies *= (1.0 - 0.78 * hollow * blow1) * (1.0 - 0.35 * ends * blow1 * saturate(1.0 - lee * 4.0));
        // (Under a roof or a hull the wind lays none but what comes in at the edge.)
        float free = fills * smoothstep(0.85, 0.25, covered);
        lies += free * (Of(lee * blows, 2.2 * most) + Of(ridge * blows, 0.9 * most) * (1.0 - hollow * blow1));
    }

    // (Near things all of it is told as laid on top: what lies there by the map of the depth has cells of a quarter of a metre, whose edges would be seen through the evened one.)
    float keeps = given > 1e-4 ? min(lies / given, 1.0 - evens) : 1.0 - evens;
    float2 to_ = float2(max(lies - given * keeps, 0.0), keeps);
    float shut = SnowShut(p);
    to_ = lerp(to_, float2(0.0, 1.0), shut);
    if (u_how.y < 0.5 && shut < 0.5)
    {
        float2 now = SnowDriftAt.Load(int3((u_part.xy + (int2)id.xy) & (SNOW_DRIFT_CELLS - 1), 0));
        to_ = now + clamp(to_ - now, -u_how.zw, u_how.zw);
    }
    Into[id.xy] = to_;
}
