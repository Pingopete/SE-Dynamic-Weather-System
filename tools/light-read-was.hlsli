// The reading of the light from all round AS IT WAS in the installed build c493ca6 (Shaders\LightRead.hlsli and the functions of Shaders\LightLattice.hlsli it uses), every
// name of its own begun with LW. Only tools\light-check.ps1 -What same reads this: it asks the reading of now and this one the same things and holds the answers against
// each other bit for bit. It reads the same pictures and numbers as the one of now (LLLit, LLClear, LLSky, LLBlocks, LLLand, the numbers ll...). Made by machine from
// those two files; never changed by hand, never shipped.
static const float LWLets[4] = { 1.0, 0.85, 0.4, 0.0 };     // what a part lets through (glass: both faces of a pane)

float3 LWInto(uint g, float3 w) { return float3(dot(llRow[g * 3].xyz, w) + llRow[g * 3].w, dot(llRow[g * 3 + 1].xyz, w) + llRow[g * 3 + 1].w, dot(llRow[g * 3 + 2].xyz, w) + llRow[g * 3 + 2].w); }
float3 LWTurnInto(uint g, float3 w) { return float3(dot(llRow[g * 3].xyz, w), dot(llRow[g * 3 + 1].xyz, w), dot(llRow[g * 3 + 2].xyz, w)); }
float3 LWTurnOut(uint g, float3 l) { return llRow[g * 3].xyz * l.x + llRow[g * 3 + 1].xyz * l.y + llRow[g * 3 + 2].xyz * l.z; }
float3 LWOut(uint g, float3 l) { return LWTurnOut(g, l - float3(llRow[g * 3].w, llRow[g * 3 + 1].w, llRow[g * 3 + 2].w)); }
bool LWRests(uint g) { return llSize[g].z > 0.5 && llLow[g].w > 0.5; }

// One cell's four words.
uint4 LWCell(uint g, int3 c)
{
    uint4 w;
    [branch] if (g == LL_LAND)
    {
        int3 n = (int3)(llCells[LL_LAND].xyz + 0.5);
        c += (int3)(llTurn.xyz + 0.5);
        w = LLLand.Load(int4(c >= n ? c - n : c, 0));
    }
    else
        w = LLBlocks.Load(int4(c.x + (int)(llCells[g].w + 0.5), c.yz, 0));
    return w;
}

// How solid the part is that a place lies in (p: in parts from the corner of the box).
uint LWLevelAt(uint g, float3 p)
{
    int3 q = (int3)floor(p);
    bool off = any(q < 0) || any(q >= (int3)(llCells[g].xyz * 4.0 + 0.5));
    q = off ? 0 : q;
    uint4 w = LWCell(g, q >> 2);
    int3 r = q & 3;
    uint part = r.x + r.y * 4 + r.z * 16;
    return off ? 0 : (w[part >> 4] >> ((part & 15) * 2)) & 3;
}

// The same for everything that rests round a thing that rests (l: metres in the axes of g; near: which others to ask, llSize[g].w or fewer, LWAbout).
uint LWLevelOf(uint g, float3 l, uint near)
{
    uint v = LWLevelAt(g, (l - llLow[g].xyz) / llSize[g].x);
    [branch] if (near != 0 && v < 3)
    {
        float3 w = LWOut(g, l);
        [loop] while (near != 0)
        {
            uint h = firstbitlow(near);
            near &= near - 1;
            v = max(v, LWLevelAt(h, (LWInto(h, w) - llLow[h].xyz) / llSize[h].x));
        }
    }

    return v;
}

uint LWLevelAll(uint g, float3 l) { return LWLevelOf(g, l, (uint)(llSize[g].w + 0.5)); }

// Which of them lie within `r` metres of a place at all.
uint LWAbout(uint g, float3 l, float r)
{
    uint near = (uint)(llSize[g].w + 0.5), about = 0;
    [branch] if (near != 0)
    {
        float3 w = LWOut(g, l);
        [loop] while (near != 0)
        {
            uint h = firstbitlow(near);
            near &= near - 1;
            float3 q = LWInto(h, w) - llLow[h].xyz;
            if (all(q > -r) && all(q < llCells[h].xyz * llSize[h].y + r))
                about |= 1u << h;
        }
    }

    return about;
}

// Along a line through one grid's parts, from cell to cell, and through a cell with something in it part by part. o and d in its axes, metres.
// True: something solid stands at t, met square to `axis`. `through` is multiplied by what the half open parts on the way let by.
bool LWMarch(uint g, float3 o, float3 d, float far, out float t, out int axis, inout float through)
{
    float3 p = (o - llLow[g].xyz) / llSize[g].x, box = llCells[g].xyz * 4.0, inv = 1.0 / (abs(d) < 1e-6 ? 1e-6 : d), up = inv > 0.0 ? 1.0 : 0.0, a = -p * inv, b = (box - p) * inv, lo = min(a, b), hi = max(a, b);
    float s = max(lo.x, max(lo.y, lo.z)), end = min(min(hi.x, min(hi.y, hi.z)), far / llSize[g].x);
    axis = s == lo.x ? 0 : s == lo.y ? 1 : 2;
    s = max(s, 0.0) + 1e-3;
    t = far;
    int3 most = (int3)(llCells[g].xyz + 0.5) - 1;
    [loop] for (int n = 0; n < 300 && s < end; n++)
    {
        int3 c = clamp((int3)floor((p + d * s) * 0.25), 0, most);
        uint4 w = LWCell(g, c);
        float3 e = ((c + up) * 4.0 - p) * inv;
        float leave = min(e.x, min(e.y, e.z));
        [branch] if (any(w != 0))
        {
            [loop] for (int k = 0; k < 11 && s < leave; k++)
            {
                int3 q = clamp((int3)floor(p + d * s) - c * 4, 0, 3);
                uint part = q.x + q.y * 4 + q.z * 16, level = (w[part >> 4] >> ((part & 15) * 2)) & 3;
                if (level == 3)
                {
                    t = s * llSize[g].x;
                    return s < end;
                }

                float3 f = (c * 4 + q + up - p) * inv;
                float next = min(f.x, min(f.y, f.z));
                if (level > 0)
                    through *= pow(abs(LWLets[level]), saturate(next - s));
                axis = next == f.x ? 0 : next == f.y ? 1 : 2;
                s = max(next, s) + 1e-3;
            }
        }
        else
        {
            axis = leave == e.x ? 0 : leave == e.y ? 1 : 2;
            s = max(leave, s) + 1e-3;
        }
    }

    return false;
}

// Where in its ring a point of a lattice is kept.
int3 LWRing(uint f, int3 c)
{
    int3 n = (int3)(llMany[f].xyz + 0.5);
    c += (int3)(llWrap[f].xyz + 0.5);
    return c >= n ? c - n : c;
}

// The nine numbers a sky is kept in, for one way.
void LWNine(float3 d, out float y[9])
{
    y[0] = 0.2820948;
    y[1] = 0.4886025 * d.y;
    y[2] = 0.4886025 * d.z;
    y[3] = 0.4886025 * d.x;
    y[4] = 1.0925484 * d.x * d.y;
    y[5] = 1.0925484 * d.y * d.z;
    y[6] = 0.3153916 * (3.0 * d.z * d.z - 1.0);
    y[7] = 1.0925484 * d.x * d.z;
    y[8] = 0.5462742 * (d.x * d.x - d.y * d.y);
}

static const float LWWide[9] = { 1.0, 0.6666667, 0.6666667, 0.6666667, 0.25, 0.25, 0.25, 0.25, 0.25 };       // what a surface takes of each, over pi

// The least a side gets, of what its first number comes to. Nine numbers cannot hold one narrow light in a black sky (a planet over a moon): they make the side turned away from it
// a little less than nothing, and that took away what comes up off the ground there as well: pitch black, where there is a dim light. Under a whole sky this never counts.
static const float LWLeast = 0.15;

// Where things are in the list of the sky's numbers: nine for the world and for each grid in its own axes; what each of the six sides gets in the open, for
// the same eight; then (LL_SAYS) the light of the open ground with the mean of the sky in w, the scale the lit picture is kept in, the light on level ground, and how
// much of the sun comes through the cloud to where the camera is (y: 1 once that is known).

// How much each of the six sides gives for a surface facing n: those towards + in a, those towards - in b. What differs between a side and its opposite
// goes by the cosine itself, what they share by its square. (By the squares alone slanted faces came out tinted and in bands.)
void LWGive(float3 n, out float3 a, out float3 b)
{
    a = 0.5 * (n * n + n);
    b = 0.5 * (n * n - n);
}

float LWLum(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

struct LWLight
{
    float3 unobstructed; // light on this normal before the local geometry shades it
    float3 falls;       // the light falling on the surface from all round, as a white surface would show it
    float3 mirrored;    // how much of the open sky's light comes from the way it mirrors
    float open;         // how much of the open sky's light gets to it, 0 to 1
    float room;         // how far the answer is a grid's own, 0 to 1: there its walls are known
};

float3 LWOpenSky(float3 n)
{
    float b[9];
    LWNine(n, b);
    float3 s = 0.0;
    [unroll] for (uint j = 0; j < 9; j++)
        s += LLSky[j].rgb * (b[j] * LWWide[j]);
    return max(s, max(LLSky[0].rgb * (b[0] * LWLeast), 1e-9));
}

// What the six sides of a grid get in the open, for a surface facing n (in its axes).
float3 LWOpenAt(uint g, float3 n)
{
    float3 a, b;
    LWGive(n, a, b);
    uint k = LL_SIDES + 6 + g * 6;
    return max(LLSky[k].rgb * a.x + LLSky[k + 1].rgb * b.x + LLSky[k + 2].rgb * a.y + LLSky[k + 3].rgb * b.y + LLSky[k + 4].rgb * a.z + LLSky[k + 5].rgb * b.z, 1e-9);
}

// The light of one lattice at p (its grid's axes) on a surface facing n, and on one facing r, out of the eight points round it that can be reached from there
// through the open. False: no point is known here.
bool LWField(uint f, float3 p, float3 n, float3 r, out float3 l, out float3 lr)
{
    l = lr = 0.0;
    uint g = f / 2;
    float3 u = clamp((p - llFrom[f].xyz) / llFrom[f].w, 0.0, llMany[f].xyz - 1.001);
    int3 c0 = (int3)floor(u), slab = int3(0, 0, (int)(llPlace[f].z + 0.5)), side = int3((int)(llPicture.w + 0.5), 0, 0);
    float3 q = u - c0, an, bn, ar, br;
    LWGive(n, an, bn);
    LWGive(r, ar, br);
    uint flag = LLClear.Load(int4(LWRing(f, c0) + slab, 0));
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
    uint near = LWAbout(g, p, llFrom[f].w * 1.8);
    [loop] for (k = 0; k < 8; k++)
    {
        int3 o = int3(k & 1, (k >> 1) & 1, k >> 2), c = c0 + o;
        if ((LLClear.Load(int4(LWRing(f, c) + slab, 0)) & 2) == 0)
            continue;
        float3 tri = o ? q : 1.0 - q, to = llFrom[f].xyz + c * llFrom[f].w;
        float w = tri.x * tri.y * tri.z + 1e-4, open = 1.0;
        int steps = (int)(length(to - p) / llSize[g].x * 1.1 + 1.5);
        [loop] for (int h = 1; h < steps && open > 0.0; h++)
            open *= LWLets[LWLevelOf(g, lerp(p, to, h / (float)steps), near)];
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

// Out of the part a surface lies in: along its normal and towards the eye (what the eye sees has open air that way).
float3 LWStepOut(uint g, float3 p, float3 n, float3 v)
{
    float part = llSize[g].x;
    uint near = LWAbout(g, p, 3.0 * part);
    float3 q = p + n * (0.32 * part);
    [loop] for (int k = 0; k < 6; k++)
    {
        if (LWLevelOf(g, q, near) < 2)
            break;
        q += (n + v) * (0.256 * part);
    }

    return q;
}

// `p`: the surface from the camera, in the world's axes; `n`: the way it faces; `r`: the way it mirrors.
LWLight LWAsk(float3 p, float3 n, float3 r)
{
    float3 shareR = 1.0, flies = 1.0, fliesR = 1.0, rest = 0.0, restR = 0.0;
    float left = 1.0, room = 0.0, scale = max(LLSky[LL_SAYS + 1].x, 1e-9), least = max(LLSky[LL_SAYS].w * 0.1, 1e-9);
    float3 eye = -p / max(length(p), 1e-3), skyN = LWOpenSky(n);
    uint count = min((uint)(llHead.w + 0.5), LL_FIELDS), was = 99;
    float3 q = 0.0, gn = 0.0, gr = 0.0;
    float flying = 0.0;
    [loop] for (uint k = 0; k < count; k++)
    {
        uint one = llOrder[k >> 2][k & 3], f = one & 255, g = f / 2;
        bool away = one > 255;
        if (!away && left < 0.004)
            continue;
        float3 l = LWInto(g, p), a = (l - llFrom[f].xyz) / llFrom[f].w, b = llMany[f].xyz - 1.0 - a;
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
                gn = LWTurnInto(g, n);
                gr = LWTurnInto(g, r);
                q = LWStepOut(g, l, gn, LWTurnInto(g, eye));
                was = g;
                flying = 0.0;
            }

            float3 v, vr;
            if (LWField(f, q, gn, gr, v, vr))
            {
                float3 open = LWOpenAt(g, gn), openR = LWOpenAt(g, gr);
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
    LWLight got;
    got.unobstructed = skyN;
    got.falls = rest;
    got.mirrored = shareR;
    got.open = saturate(LWLum(got.falls) / max(LWLum(skyN), 1e-9));
    got.room = room;
    return got;
}

