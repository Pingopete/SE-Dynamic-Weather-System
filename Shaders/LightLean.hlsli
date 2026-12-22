// The light from all round read out of the lattices, for the shaders of this plugin's own (LightLean.cs, LightFew.cs): the answers of LightRead.hlsli's LLAsk to the last bit, for a
// good deal less work. LightRead.hlsli stands before this and is what the game's own shaders ask; the two must go on saying the same (tools\light-check.ps1 -What few holds each
// picture of the one against the other's).
//
// What it spares:
//   - Lines. For each cube of a lattice LLOpenParts says which of its parts are wholly open, of the grid's own blocks and of everything else at rest beside it. If the parts from a
//     surface's to a point's, taken as a box, are all open, a line between the two can only find open parts, whichever way it runs, and is not gone along. (LLClear's 4 and 8 say
//     so of whole cubes only, and with a wall or the ground in the cube that is none.) The first step out of the surface goes by the same.
//   - What is seen from nowhere. The points' light is fetched once their weights are known: of a point behind a wall nothing is read. Only where none can be seen are all taken.
//   - Turns of the loop. A pixel goes from the end of one line straight on to its next, and does not wait for its neighbours at each.
#ifndef LL_LEAN
#define LL_LEAN

Texture3D<uint> LLOpenParts : register(t124);       // a bit for each of a cube's 27 parts, three each way: 1 it is wholly open (LightLattice.hlsl, LL_PART 4)

// Which of the three it is: those by the cube's near points, those between, those by its far points. (`across`: parts from point to point; the points lie in the middle of parts.)
int LLThird(int part, int across)
{
    int e = (across + 2) / 3;
    return part < e ? 0 : part > across - e ? 2 : 1;
}

// Whether what is said of the blocks in a cube is to be gone by (LightLattice.cs, Doubts).
bool LLSure(uint f, int3 c0) { return any(c0 < (int3)llDoubt[f * 2].xyz) || any(c0 >= (int3)llDoubt[f * 2 + 1].xyz); }

// The open parts of the cube of lattice f that p lies in, and which of them p's own is. None where that is not to be gone by.
uint LLOpenHere(uint f, uint g, float3 p, int3 c0, bool sure, out int3 mine)
{
    mine = 0;
    uint open = 0;
    [branch] if (sure)
    {
        open = LLOpenParts.Load(int4(LLRing(f, c0) + int3(0, 0, (int)(llPlace[f].z + 0.5)), 0));
        int across = (int)(llFrom[f].w / llSize[g].x + 0.5);
        int3 j = (int3)floor((p - llLow[g].xyz) / llSize[g].x) - (int3)floor((llFrom[f].xyz + c0 * llFrom[f].w - llLow[g].xyz) / llSize[g].x);
        mine = int3(LLThird(j.x, across), LLThird(j.y, across), LLThird(j.z, across));
        open = any(j < 0) || any(j > across) ? 0 : open;
    }

    return open;
}

// LLField's answer.
bool LLFieldLean(uint f, float3 p, float3 n, float3 r, uint level, out float3 l, out float3 lr)
{
    l = lr = 0.0;
    uint g = f / 2, k;
    float3 where = (p - llFrom[f].xyz) / llFrom[f].w, u = clamp(where, 0.0, llMany[f].xyz - 1.001);
    int3 c0 = (int3)floor(u), slab = int3(0, 0, (int)(llPlace[f].z + 0.5)), side = int3((int)(llPicture.w + 0.5), 0, 0);
    float3 q = u - c0, an, bn, ar, br;
    LLGive(n, an, bn);
    LLGive(r, ar, br);
    uint flag = LLClear.Load(int4(LLRing(f, c0) + slab, 0));
    [branch] if (flag & 1)
    {
        float3 at = (u + 0.5 + slab) * llPicture.xyz, along = float3(side.x * llPicture.x, 0.0, 0.0), s[6];
        [unroll] for (k = 0; k < 6; k++)
            s[k] = LLLit.SampleLevel(LinearSampler, at + along * k, 0);
        l = max(s[0] * an.x + s[1] * bn.x + s[2] * an.y + s[3] * bn.y + s[4] * an.z + s[5] * bn.z, 0.0);
        lr = max(s[0] * ar.x + s[1] * br.x + s[2] * ar.y + s[3] * br.y + s[4] * ar.z + s[5] * br.z, 0.0);
        return true;
    }

    bool sure = all(where == u) && LLSure(f, c0);
    flag = sure ? flag : 0;
    bool plain = (flag & 12) == 12 && level == 0;
    int3 mine;
    uint parts = LLOpenHere(f, g, p, c0, sure, mine);
    // Which points are known, to which of them a line must be gone along, and what each weighs.
    uint known = 0, lines = 0;
    float4 wA = 0.0, wB = 0.0;
    [unroll] for (k = 0; k < 8; k++)
    {
        int3 o = int3(k & 1, (k >> 1) & 1, k >> 2), low = o ? mine : 0, high = o ? 2 : mine;
        uint says = LLClear.Load(int4(LLRing(f, c0 + o) + slab, 0));
        float3 tri = o ? q : 1.0 - q;
        float w = tri.x * tri.y * tri.z + 1e-4;
        // (The box of parts from p's to the point's, as bits: a run of bits each way, and the three multiplied out.)
        uint3 run = (2u << (uint3)high) - (1u << (uint3)low);
        uint box = run.x * ((run.y & 1) + (run.y & 2) * 4 + (run.y & 4) * 16) * ((run.z & 1) + (run.z & 2) * 256 + (run.z & 4) * 65536);
        bool has = (says & 2) != 0, spared = (plain && (says & 16) != 0) || (parts & box) == box;
        known |= has ? 1u << k : 0;
        lines |= has && !spared ? 1u << k : 0;
        if (k < 4) wA[k] = has ? w : 0.0; else wB[k - 4] = has ? w : 0.0;
    }

    if (known == 0)
        return false;
    float4 openA = 1.0, openB = 1.0;
    [branch] if (lines != 0)
    {
        uint near = 0;
        [branch] if ((flag & 4) == 0)
            near = LLAbout(g, p, llFrom[f].w * 1.8);
        int h = 0, steps = 0;
        float open = 1.0;
        float3 to = 0.0;
        k = 0;
        [loop] while (true)
        {
            if (h >= steps || !(open > 0.0))
            {
                if (steps > 0)
                {
                    openA = k == uint4(0, 1, 2, 3) ? open : openA;
                    openB = k == uint4(4, 5, 6, 7) ? open : openB;
                }

                if (lines == 0)
                    break;
                k = firstbitlow(lines);
                lines &= lines - 1;
                to = llFrom[f].xyz + (c0 + int3(k & 1, (k >> 1) & 1, k >> 2)) * llFrom[f].w;
                steps = (int)(length(to - p) / llSize[g].x * 1.1 + 1.5);
                h = 1;
                open = 1.0;
            }

            if (h < steps)
                open *= LLLets[LLLevelOf(g, lerp(p, to, h / (float)steps), near)];
            h++;
        }
    }

    float4 seenA = wA * openA, seenB = wB * openB;
    // (Each product goes into the sum unrounded, as LLField's do on a card. Put down as x + y the compiler takes two rounded products for the first two, and beside glass, where a line
    // lets a part of the light by, the answer came out a last bit apart. So the first is no bare product here. Not `precise`: that rounds every sum of the shader otherwise.)
    float all8 = max(seenA.x, 0.0);
    all8 += seenA.y; all8 += seenA.z; all8 += seenA.w; all8 += seenB.x; all8 += seenB.y; all8 += seenB.z; all8 += seenB.w;
    [branch] if (!(all8 > 0.0015))
    {
        // (None of them can be seen from here: all of them then, by how far each lies before the surface.)
        all8 = 0.0;
        [unroll] for (k = 0; k < 8; k++)
        {
            float3 to = llFrom[f].xyz + (c0 + int3(k & 1, (k >> 1) & 1, k >> 2)) * llFrom[f].w;
            float w0 = known >> k & 1 ? (k < 4 ? wA[k & 3] : wB[k & 3]) * saturate(dot(to - p, n) / llSize[g].x + 1.0) + 1e-5 : 0.0;
            if (k < 4) seenA[k] = w0; else seenB[k - 4] = w0;
            all8 += w0;
        }
    }

    float3 sum = 0.0, sumR = 0.0;
    [loop] for (k = 0; k < 8; k++)
    {
        float w = (k < 4 ? seenA : seenB)[k & 3];
        [branch] if (w > 0.0)
        {
            int4 tc = int4(c0 + int3(k & 1, (k >> 1) & 1, k >> 2) + slab, 0);
            float3 s0 = LLLit.Load(tc), s1 = LLLit.Load(tc + int4(side, 0)), s2 = LLLit.Load(tc + int4(side * 2, 0)), s3 = LLLit.Load(tc + int4(side * 3, 0)), s4 = LLLit.Load(tc + int4(side * 4, 0)), s5 = LLLit.Load(tc + int4(side * 5, 0));
            float3 v = max(s0 * an.x + s1 * bn.x + s2 * an.y + s3 * bn.y + s4 * an.z + s5 * bn.z, 0.0), vr = max(s0 * ar.x + s1 * br.x + s2 * ar.y + s3 * br.y + s4 * ar.z + s5 * br.z, 0.0);
            sum += v * w;
            sumR += vr * w;
        }
    }

    l = sum / all8;
    lr = sumR / all8;
    return true;
}

// LLStepOut's answer. (`f`: the lattice that is about to be asked. Mostly the first place is in an open part of its cube.)
float3 LLStepOutLean(uint f, uint g, float3 p, float3 n, float3 v, out uint level)
{
    float part = llSize[g].x;
    float3 q = p + n * (0.32 * part), where = (q - llFrom[f].xyz) / llFrom[f].w;
    int3 c0 = (int3)floor(where), mine;
    uint parts = LLOpenHere(f, g, q, c0, all(where >= 0.0) && all(where <= llMany[f].xyz - 1.001) && LLSure(f, c0), mine);
    level = 0;
    [branch] if ((parts >> (mine.x + mine.y * 3 + mine.z * 9) & 1) == 0)
    {
        uint near = LLAbout(g, p, 3.0 * part);
        level = 3;
        [loop] for (int k = 0; k < 6; k++)
        {
            level = LLLevelOf(g, q, near);
            if (level < 2)
                break;
            level = 3;
            q += (n + v) * (0.256 * part);
        }
    }

    return q;
}

// LLAsk's answer, word for word but for the two above. `p`: the surface from the camera, in the world's axes; `n`: the way it faces; `r`: the way it mirrors.
LLLight LLAskLean(float3 p, float3 n, float3 r)
{
    float3 shareR = 1.0, flies = 1.0, fliesR = 1.0, rest = 0.0, restR = 0.0;
    float left = 1.0, room = 0.0, scale = max(LLSky[LL_SAYS + 1].x, 1e-9), least = max(LLSky[LL_SAYS].w * 0.1, 1e-9);
    float3 eye = -p / max(length(p), 1e-3), skyN = LLOpenSky(n);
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

        uint one = (uint)(llWrap[k].w + 0.5), f = one & 255, g = f / 2;
        bool away = one > 255;
        float3 l = LLInto(g, p), a = (l - llFrom[f].xyz) / llFrom[f].w, b = llMany[f].xyz - 1.0 - a;
        float in1 = min(min(a.x, min(a.y, a.z)), min(b.x, min(b.y, b.z)));
        [branch] if (in1 > 0.0)
        {
            float w = saturate(in1 / llMany[f].w) * llPlace[f].w;
            [branch] if (w <= 0.0 || (away && g == was && flying == 1.0))
                continue;
            if (g != was)
            {
                gn = LLTurnInto(g, n);
                gr = LLTurnInto(g, r);
                q = LLStepOutLean(f, g, l, gn, LLTurnInto(g, eye), level);
                was = g;
                flying = 0.0;
            }

            float3 v, vr;
            if (LLFieldLean(f, q, gn, gr, level, v, vr))
            {
                float3 open = LLOpenAt(g, gn), openR = LLOpenAt(g, gr);
                if (away)
                {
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
