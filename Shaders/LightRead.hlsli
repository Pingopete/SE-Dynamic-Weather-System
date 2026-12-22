// The light from all round, by lattices: what a surface in the game's lighting asks (ShaderOverride.PatchPostBase puts this into it).
#include "LightLattice.hlsli"

#ifndef LL_READ
#define LL_READ

Texture3D<float3> LLLit : register(t114);               // the six sides of every lattice, lit by the sky of this frame
Texture3D<uint> LLClear : register(t115);               // what lies between the points
StructuredBuffer<float4> LLSky : register(t118);        // the sky's numbers of this frame (LL_SIDES, LL_SAYS)

struct LLLight
{
    float3 unobstructed; // light on this normal before the local geometry shades it
    float3 falls;       // the light falling on the surface from all round, as a white surface would show it
    float3 mirrored;    // how much of the open sky's light comes from the way it mirrors
    float open;         // how much of the open sky's light gets to it, 0 to 1
    float room;         // how far the answer is a grid's own, 0 to 1: there its walls are known
};

float3 LLOpenSky(float3 n)
{
    float b[9];
    LLNine(n, b);
    float3 s = 0.0;
    [unroll] for (uint j = 0; j < 9; j++)
        s += LLSky[j].rgb * (b[j] * LLWide[j]);
    return max(s, max(LLSky[0].rgb * (b[0] * LLLeast), 1e-9));
}

// What the six sides of a grid get in the open, for a surface facing n (in its axes).
float3 LLOpenAt(uint g, float3 n)
{
    float3 a, b;
    LLGive(n, a, b);
    uint k = LL_SIDES + 6 + g * 6;
    return max(LLSky[k].rgb * a.x + LLSky[k + 1].rgb * b.x + LLSky[k + 2].rgb * a.y + LLSky[k + 3].rgb * b.y + LLSky[k + 4].rgb * a.z + LLSky[k + 5].rgb * b.z, 1e-9);
}

// The light of one lattice at p (its grid's axes) on a surface facing n, and on one facing r, out of the eight points round it that can be reached from there
// through the open. False: no point is known here. `level`: how solid the part is that p lies in (LLStepOut).
//
// What LLClear says of the blocks in the cube p lies in (4, 8, 16: Shaders\LightLattice.hlsl, LL_PART 4) spares the lines to the points, where the lines could
// only find the same: with 4, nothing of another thing is in the cube, and they need not be asked; with 8 as well, and p in an open part, a point in an open part (16)
// is seen through open parts alone, and the line to it need not be gone along at all. Only where p is in the cube itself, and nothing has changed there since.
bool LLField(uint f, float3 p, float3 n, float3 r, uint level, out float3 l, out float3 lr)
{
    l = lr = 0.0;
    uint g = f / 2;
    float3 where = (p - llFrom[f].xyz) / llFrom[f].w, u = clamp(where, 0.0, llMany[f].xyz - 1.001);
    int3 c0 = (int3)floor(u), slab = int3(0, 0, (int)(llPlace[f].z + 0.5)), side = int3((int)(llPicture.w + 0.5), 0, 0);
    float3 q = u - c0, an, bn, ar, br;
    LLGive(n, an, bn);
    LLGive(r, ar, br);
    uint flag = LLClear.Load(int4(LLRing(f, c0) + slab, 0));
    uint k;
    [branch] if (flag & 1)
    {
        float3 at = (u + 0.5 + slab) * llPicture.xyz, along = float3(side.x * llPicture.x, 0.0, 0.0), s[6];
        [unroll] for (k = 0; k < 6; k++)
            s[k] = LLLit.SampleLevel(LinearSampler, at + along * k, 0);
        l = max(s[0] * an.x + s[1] * bn.x + s[2] * an.y + s[3] * bn.y + s[4] * an.z + s[5] * bn.z, 0.0);
        lr = max(s[0] * ar.x + s[1] * br.x + s[2] * ar.y + s[3] * br.y + s[4] * ar.z + s[5] * br.z, 0.0);
        return true;
    }

    float3 blind = 0.0, blindR = 0.0, sum = 0.0, sumR = 0.0;
    float all = 0.0, allBlind = 0.0;
    if (any(where != u) || !(any(c0 < llDoubt[f * 2].xyz) || any(c0 >= llDoubt[f * 2 + 1].xyz)))
        flag = 0;
    bool plain = (flag & 12) == 12 && level == 0;
    uint near = 0;
    [branch] if ((flag & 4) == 0)
        near = LLAbout(g, p, llFrom[f].w * 1.8);
    [loop] for (k = 0; k < 8; k++)
    {
        int3 o = int3(k & 1, (k >> 1) & 1, k >> 2), c = c0 + o;
        uint says = LLClear.Load(int4(LLRing(f, c) + slab, 0));
        if ((says & 2) == 0)
            continue;
        float3 tri = o ? q : 1.0 - q, to = llFrom[f].xyz + c * llFrom[f].w;
        float w = tri.x * tri.y * tri.z + 1e-4, open = 1.0;
        [branch] if (!plain || (says & 16) == 0)
        {
            int steps = (int)(length(to - p) / llSize[g].x * 1.1 + 1.5);
            [loop] for (int h = 1; h < steps && open > 0.0; h++)
                open *= LLLets[LLLevelOf(g, lerp(p, to, h / (float)steps), near)];
        }

        int4 tc = int4(c + slab, 0);
        float3 s0 = LLLit.Load(tc), s1 = LLLit.Load(tc + int4(side, 0)), s2 = LLLit.Load(tc + int4(side * 2, 0)), s3 = LLLit.Load(tc + int4(side * 3, 0)), s4 = LLLit.Load(tc + int4(side * 4, 0)), s5 = LLLit.Load(tc + int4(side * 5, 0));
        float3 v = max(s0 * an.x + s1 * bn.x + s2 * an.y + s3 * bn.y + s4 * an.z + s5 * bn.z, 0.0), vr = max(s0 * ar.x + s1 * br.x + s2 * ar.y + s3 * br.y + s4 * ar.z + s5 * br.z, 0.0);
        float w0 = w * saturate(dot(to - p, n) / llSize[g].x + 1.0) + 1e-5;
        blind += v * w0;
        blindR += vr * w0;
        allBlind += w0;
        w *= open;
        sum += v * w;
        sumR += vr * w;
        all += w;
    }

    if (allBlind <= 0.0)
        return false;
    l = all > 0.0015 ? sum / all : blind / allBlind;
    lr = all > 0.0015 ? sumR / all : blindR / allBlind;
    return true;
}

// Out of the part a surface lies in: along its normal and towards the eye (what the eye sees has open air that way). `level`: how solid the part is that it
// comes out in, with the others that rest near; 3 where that was not looked at.
float3 LLStepOut(uint g, float3 p, float3 n, float3 v, out uint level)
{
    float part = llSize[g].x;
    uint near = LLAbout(g, p, 3.0 * part);
    float3 q = p + n * (0.32 * part);
    level = 3;
    [loop] for (int k = 0; k < 6; k++)
    {
        level = LLLevelOf(g, q, near);
        if (level < 2)
            break;
        level = 3;
        q += (n + v) * (0.256 * part);
    }

    return q;
}

// `p`: the surface from the camera, in the world's axes; `n`: the way it faces; `r`: the way it mirrors.
LLLight LLAsk(float3 p, float3 n, float3 r)
{
    float3 shareR = 1.0, flies = 1.0, fliesR = 1.0, rest = 0.0, restR = 0.0;
    float left = 1.0, room = 0.0, scale = max(LLSky[LL_SAYS + 1].x, 1e-9), least = max(LLSky[LL_SAYS].w * 0.1, 1e-9);
    float3 eye = -p / max(length(p), 1e-3), skyN = LLOpenSky(n);
    // (Those that rest come first in the list, llOrder[3].z of them. Once nothing is left for them the rest of them is passed over at one go: each would be passed over
    // by itself. And no lattice reaches further from the camera than llTurn.w: a surface beyond that is in none of them, and the list is not gone through for it.)
    uint count = dot(p, p) < llTurn.w * llTurn.w ? min((uint)(llHead.w + 0.5), LL_FIELDS) : 0, rests = llOrder[3].z, was = 99;
    float3 q = 0.0, gn = 0.0, gr = 0.0;
    float flying = 0.0;
    uint level = 3;
    [loop] for (uint k = 0; k < count; k++)
    {
        if (left < 0.004 && k < rests)
        {
            k = rests - 1;
            continue;
        }

        // (The same number as llOrder[k >> 2][k & 3], which the compiler picks out with thirty instructions.)
        uint one = (uint)(llWrap[k].w + 0.5), f = one & 255, g = f / 2;
        bool away = one > 255;
        float3 l = LLInto(g, p), a = (l - llFrom[f].xyz) / llFrom[f].w, b = llMany[f].xyz - 1.0 - a;
        float in1 = min(min(a.x, min(a.y, a.z)), min(b.x, min(b.y, b.z)));
        [branch] if (in1 > 0.0)
        {
            float w = saturate(in1 / llMany[f].w) * llPlace[f].w;
            // An inactive lattice contributes no samples. A fully blended
            // moving grid also has no share left for its wider field.
            [branch] if (w <= 0.0 || (away && g == was && flying == 1.0))
                continue;
            if (g != was)
            {
                gn = LLTurnInto(g, n);
                gr = LLTurnInto(g, r);
                q = LLStepOut(g, l, gn, LLTurnInto(g, eye), level);
                was = g;
                flying = 0.0;
            }

            float3 v, vr;
            if (LLField(f, q, gn, gr, level, v, vr))
            {
                float3 open = LLOpenAt(g, gn), openR = LLOpenAt(g, gr);
                if (away)
                {
                    // One under way: how much it leaves of the light, times what the rest leaves. (Near it its shade on the ground below must stay in the answer. Farther off
                    // that shade, as the thing itself sees it, means nothing, and is divided out again.) Its fine lattice answers first, its wide one where that ends.
                    float3 inside = max(llLow[g].xyz - l, l - llLow[g].xyz - llCells[g].xyz * llSize[g].y);
                    float off = max(max(inside.x, max(inside.y, inside.z)), 0.0);
                    open = lerp(skyN, open, saturate(off / (3.2 * llSize[g].y)));
                    float more = w * (1.0 - flying);
                    flies *= lerp(1.0, min(v / (max(open, least) * scale), 2.0), more);
                    fliesR *= lerp(1.0, min(vr / (max(openR, least) * scale), 2.0), more);
                    flying += more;
                }
                else
                {
                    w *= left;
                    // (What the six sides make of it, and as much of what they miss of the open sky as is left of it here. Not simply a share of the open sky's light: on a side
                    // turned away from the only light there is, that is next to nothing, and what comes off a wall would be endlessly more.)
                    v /= scale;
                    rest += max(v + (skyN - open) * min(v / open, 1.0), 0.0) * w;
                    restR += vr / (max(openR, least) * scale) * w;
                    left -= w;
                    if (g != LL_LAND)
                        room += w;
                }
            }
        }
    }

    rest = (rest + left * skyN) * flies;
    shareR = (restR + left) * fliesR;
    LLLight got;
    got.unobstructed = skyN;
    got.falls = rest;
    got.mirrored = shareR;
    got.open = saturate(LLLum(got.falls) / max(LLLum(skyN), 1e-9));
    got.room = room;
    return got;
}

#endif
