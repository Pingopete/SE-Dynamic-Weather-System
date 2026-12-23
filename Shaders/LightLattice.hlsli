// The light from all round, by lattices: what both sides of it share. (LightLattice.hlsl works the lattices out, LightRead.hlsli asks
// them for a surface, inside the game's own lighting shader: so every name here begins with LL, and nothing of the game's is leaned on.)
//
// A lattice is a set of points in a grid's own axes, or the land's. Each keeps, for the six ways a surface there may face, what SHARE of
// each part of the sky gets to it, straight or off walls, and what the sun throws back at it. No light of the moment is in it: every
// frame the sky of that frame is laid on the shares. docs-research/refactor/light, papers 4, 6 and 8.
#ifndef LL_SHARED
#define LL_SHARED

#define LL_GRIDS 7          // six grids (RainStops.Most) and the land
#define LL_LAND 6
#define LL_FIELDS 14        // a fine and a wide lattice for each
#define LL_PI 3.14159265
#define LL_SPARE 0.05       // of a part: how far round a cube nothing of another thing may lie for LLClear's 4, against rounding
#define LL_LAG 0.25          // metres: how far the camera may have gone since the grids were placed for the same between a grid and the land (LightLattice.cs, Doubts)

// Must match LightLattice.Numbers.cs.
cbuffer LLNumbers : register(b10)
{
    float4 llHead;                  // x: 1 in use; y: how much of the new shade is shown, 0 to 1; z: the least light of a closed place (as a white surface would show it); w: how many lattices are in llOrder
    float4 llSun;                   // xyz towards the sun; w: 1 the beam is thinned by cloud and the rest given to the sky
    float4 llUp;                    // xyz straight up where the camera is; w: the sine of how far under the level the horizon lies (nought or less)
    float4 llBeam;                  // rgb: the sun on a surface square to it, at the ground by the camera
    float4 llGround;                // rgb: how much the open ground throws back; w: how bright the sky's picture is to be taken
    float4 llPicture;               // xyz: one over the size of the lit picture; w: how far apart the six sides lie along its x
    float4 llRow[LL_GRIDS * 3];     // from the camera, in the world's axes, to a grid's own metres
    float4 llLow[LL_GRIDS];         // the low corner of its box of cells; w: 1 it is there
    float4 llCells[LL_GRIDS];       // how many cells; w: where it starts in the picture of the blocks
    float4 llSize[LL_GRIDS];        // x: metres to a part (a quarter of a cell); y: to a cell; z: 1 it rests, 0 it is under way; w: which others that rest are near it, a bit for each
    float4 llTurn;                  // xyz: where the land's first cell lies in its ring of cells; w: metres from the camera beyond which no lattice in llOrder reaches
    float4 llFrom[LL_FIELDS];       // a lattice: its first point in the grid's axes; w: metres from point to point
    float4 llMany[LL_FIELDS];       // how many points each way; w: over how many of them it fades at its edge
    float4 llPlace[LL_FIELDS];      // z: where it starts in the third direction of the lit picture; w: how far it is ready, 0 to 1
    float4 llWrap[LL_FIELDS];       // where its first point lies in its ring of points. (w is not the lattice's: the k-th in llOrder once more, as a plain number)
    uint4 llOrder[4];               // which to ask, the finest first: the lattice's number, and 256 more for one that is under way. The fifteenth: how many of them rest (they come first)
    float4 llMore;                  // x: how much of the light from all round is used, 1 as worked out; y, z: how brightly standing water and dull wet things mirror the sky; w: 1 there is no air here
    float4 llDoubt[LL_FIELDS * 2];  // a lattice: from which cube to which (the second: the first beyond) what LLClear says of the blocks (4, 8, 16) is not to be gone by: they have changed there, or may have
};

Texture3D<uint4> LLBlocks : register(t116);     // two bits for each of a cell's 64 parts, the grids side by side: 0 open, 1 glass or a thin thing, 2 more, 3 solid
Texture3D<uint4> LLLand : register(t117);       // the same of the rock and the trees round the camera, going round as a ring

static const float LLLets[4] = { 1.0, 0.85, 0.4, 0.0 };     // what a part lets through (glass: both faces of a pane)

float3 LLInto(uint g, float3 w) { return float3(dot(llRow[g * 3].xyz, w) + llRow[g * 3].w, dot(llRow[g * 3 + 1].xyz, w) + llRow[g * 3 + 1].w, dot(llRow[g * 3 + 2].xyz, w) + llRow[g * 3 + 2].w); }
float3 LLTurnInto(uint g, float3 w) { return float3(dot(llRow[g * 3].xyz, w), dot(llRow[g * 3 + 1].xyz, w), dot(llRow[g * 3 + 2].xyz, w)); }
float3 LLTurnOut(uint g, float3 l) { return llRow[g * 3].xyz * l.x + llRow[g * 3 + 1].xyz * l.y + llRow[g * 3 + 2].xyz * l.z; }
float3 LLOut(uint g, float3 l) { return LLTurnOut(g, l - float3(llRow[g * 3].w, llRow[g * 3 + 1].w, llRow[g * 3 + 2].w)); }
bool LLRests(uint g) { return llSize[g].z > 0.5 && llLow[g].w > 0.5; }

// One cell's four words.
uint4 LLCell(uint g, int3 c)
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
uint LLLevelAt(uint g, float3 p)
{
    int3 q = (int3)floor(p);
    bool off = any(q < 0) || any(q >= (int3)(llCells[g].xyz * 4.0 + 0.5));
    q = off ? 0 : q;
    uint4 w = LLCell(g, q >> 2);
    int3 r = q & 3;
    uint part = r.x + r.y * 4 + r.z * 16;
    return off ? 0 : (w[part >> 4] >> ((part & 15) * 2)) & 3;
}

// The same for everything that rests round a thing that rests (l: metres in the axes of g; near: which others to ask, llSize[g].w or fewer, LLAbout).
uint LLLevelOf(uint g, float3 l, uint near)
{
    uint v = LLLevelAt(g, (l - llLow[g].xyz) / llSize[g].x);
    [branch] if (near != 0 && v < 3)
    {
        float3 w = LLOut(g, l);
        [loop] while (near != 0)
        {
            uint h = firstbitlow(near);
            near &= near - 1;
            v = max(v, LLLevelAt(h, (LLInto(h, w) - llLow[h].xyz) / llSize[h].x));
        }
    }

    return v;
}

uint LLLevelAll(uint g, float3 l) { return LLLevelOf(g, l, (uint)(llSize[g].w + 0.5)); }

// Which of them lie within `r` metres of a place at all.
uint LLAbout(uint g, float3 l, float r)
{
    uint near = (uint)(llSize[g].w + 0.5), about = 0;
    [branch] if (near != 0)
    {
        float3 w = LLOut(g, l);
        [loop] while (near != 0)
        {
            uint h = firstbitlow(near);
            near &= near - 1;
            float3 q = LLInto(h, w) - llLow[h].xyz;
            if (all(q > -r) && all(q < llCells[h].xyz * llSize[h].y + r))
                about |= 1u << h;
        }
    }

    return about;
}

// Along a line through one grid's parts, from cell to cell, and through a cell with something in it part by part. o and d in its axes, metres.
// True: something solid stands at t, met square to `axis`. `through` is multiplied by what the half open parts on the way let by.
bool LLMarch(uint g, float3 o, float3 d, float far, out float t, out int axis, inout float through)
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
        uint4 w = LLCell(g, c);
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
                    through *= pow(abs(LLLets[level]), saturate(next - s));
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
int3 LLRing(uint f, int3 c)
{
    int3 n = (int3)(llMany[f].xyz + 0.5);
    c += (int3)(llWrap[f].xyz + 0.5);
    return c >= n ? c - n : c;
}

// The nine numbers a sky is kept in, for one way.
void LLNine(float3 d, out float y[9])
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

static const float LLWide[9] = { 1.0, 0.6666667, 0.6666667, 0.6666667, 0.25, 0.25, 0.25, 0.25, 0.25 };       // what a surface takes of each, over pi

// The least a side gets, of what its first number comes to. Nine numbers cannot hold one narrow light in a black sky (a planet over a moon): they make the side turned away from it
// a little less than nothing, and that took away what comes up off the ground there as well: pitch black, where there is a dim light. Under a whole sky this never counts.
static const float LLLeast = 0.15;

// Where things are in the list of the sky's numbers: nine for the world and for each grid in its own axes; what each of the six sides gets in the open, for
// the same eight; then (LL_SAYS) the light of the open ground with the mean of the sky in w, the scale the lit picture is kept in, the light on level ground, and how
// much of the sun comes through the cloud to where the camera is (y: 1 once that is known).
#define LL_SIDES 72
#define LL_SAYS 120
// From LL_OWN on: the world's nine and each grid's once more, with the light off the open ground as it is; in the first ones it is as strong as "Bounce light" has it. (Only written, and
// only asked for, where that is not 1.)
#define LL_OWN 128
#define LL_LIST 200

// How much each of the six sides gives for a surface facing n: those towards + in a, those towards - in b. What differs between a side and its opposite
// goes by the cosine itself, what they share by its square. (By the squares alone slanted faces came out tinted and in bands.)
void LLGive(float3 n, out float3 a, out float3 b)
{
    a = 0.5 * (n * n + n);
    b = 0.5 * (n * n - n);
}

float LLLum(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

#endif
