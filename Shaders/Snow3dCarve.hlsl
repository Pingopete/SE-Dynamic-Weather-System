// 3D snow, carving (SnowDeepCarve.Map.cs): what has gone through the snow, into the carved map (SnowCarved.hlsli has its shape). Owner: CARVING.
//   VSSkin, PSUnder    the undersides of things from below, straight up, the lowest of each cell: each in a field of its own in one picture
//   VSBone, PSBone     the same for the bones of bodies
//   CSUnder            swept along the way each thing has gone since it was last carved, and made metres over the ground: how much snow it leaves
//   CSAcross, CSAlong  the walls: from every cell that is left lower the snow stands up as a * distance^2 (so it can be done one way after the other, and it is round). Rounded at the foot, steep at the
//                      top: 80 to 85 degrees on the whole in settled snow, less in powder.
//   CSMap              into the map: the least of what was there and this; and how much went (Second: metres, cell by cell). The coarser slices: the mean of the four cells under each.
//   CSSpread, CSBank   what went lies beside it and before it as a bank: spread out over 55 cm round about and laid where the snow still stands. What a wide thing pushes before it is pushed again: so it
//                      grows there, and slides off to the side it is turned to.
//   CSClear, CSFill, CSFiner, CSKept, CSAnew      tiles of 32 cells: nothing in them; new snow and wind; a finer slice from the coarser one; trails from outside the map; over a new frame of measure
#include "SnowDeep.hlsli"
#include "SnowCarved.hlsli"
cbuffer Carve : register(b1)
{
    int4 c_first[4];                // the first tile of each slice's window; z = 1 if it is there
    int4 c_was[4];                  // the same before the frame of measure was laid anew
    row_major float4x4 c_back;      // from this frame of measure to that one (row vectors)
    int4 c_work;                    // x = the first entry of the list, y = slice
};
struct Thing { int4 at; int4 first; float4 way, about, box; };          // at: its field in the first picture, xy = corner, zw = size; first: xy = its first cell; way: xyz = from where it is to where it was, w = turned by; about: xy = its middle, z = leaves, w = wades; box: where it is and was
struct Field { int4 at; int4 first; float4 how; int4 to; };             // at: in the pictures; first: xy = first cell, z = first thing, w = how many; how: x = metres to a cell, y = how far walls reach, cells, to: xy = first cell of the map, z = its slice, w = 1 / which cells the bank reaches
StructuredBuffer<Thing> Things : register(t7);
StructuredBuffer<Field> Fields : register(t8);
StructuredBuffer<int4> Work : register(t9);
Texture2DArray<uint> Stands : register(t12);     // only for CSHole: what the depth remembers of its cells (SnowDeepLies.StandsView; SnowDeep.hlsli there, SNOW_STANDS_HOLE)
Texture2D<uint> First : register(t10);
Texture2D<uint2> Second : register(t11);        // (halves)
StructuredBuffer<uint> KeptCells : register(t14);
struct KeptTile { float4 across, along, how; };  // a place of the frame (x, y, height, 1) to the tile's own cells; how: x = how much snow has come since
StructuredBuffer<KeptTile> KeptTiles : register(t15);
RWTexture2DArray<uint> CarvedTo : register(u0);
RWTexture2D<uint> FirstTo : register(u1);
RWTexture2D<uint> SecondTo : register(u2);
RWStructuredBuffer<uint4> Went : register(u3);  // for each thing: how much, and where from, each times how much

#define OVER 2.00                               // metres over the snow that the walls are made (banks stand against them)
#define BANK 0.55                               // metres that what is pushed away spreads

uint Put(float x, float y) { return f32tof16(x) | f32tof16(y) << 16; }
float2 Get(uint v) { return float2(f16tof32(v & 0xFFFFu), f16tof32(v >> 16)); }
bool Holds(int2 cell, int k) { int2 tile = (cell >> 5) - c_first[k].xy; return c_first[k].z != 0 && all(tile >= 0) && all(tile < 32); }
float2 Map(int2 cell, int k) { return Get(CarvedTo[int3(cell & (SNOW_CARVED_CELLS - 1), k)]); }
void Write(int2 cell, int k, float2 now) { CarvedTo[int3(cell & (SNOW_CARVED_CELLS - 1), k)] = Put(now.x, now.y); }
// What lies there without prints and trails (as Snow3dSheet.hlsl has it, less the wind's shapes in the open), and how fresh it is.
float2 Lies(float2 p) { float2 lies = SnowLies(p), drift = SnowDrift(p); return float2(lies.x * drift.y + drift.x, saturate(lies.y)); }
// Four cells of the map to one place between them. Where nothing has been counts as somewhat higher than the highest of the others, not as eight metres.
float2 Between(float2 a, float2 b, float2 c, float2 d, float2 f)
{
    float4 x = float4(a.x, b.x, c.x, d.x), y = float4(a.y, b.y, c.y, d.y), w = float4((1 - f.x) * (1 - f.y), f.x * (1 - f.y), (1 - f.x) * f.y, f.x * f.y);
    bool4 none = x > SNOW_CARVED_NONE - 1.0;
    if (all(none)) return float2(SNOW_CARVED_NONE, dot(y, w));
    float4 some = none ? 0.0 : x;
    float high = max(max(some.x, some.y), max(some.z, some.w)) + 0.15;
    return float2(dot(w, float4(none)) > 0.7 ? SNOW_CARVED_NONE : dot(none ? high : x, w), dot(y, w));
}

// ---- the undersides ---------------------------------------------------------------------------
cbuffer One : register(b2) { row_major float4x4 o_now; float4 o_at; };      // o_at: xy = what to take from a place in cells to be at the picture's corner, z = cells to a metre
struct Low { float4 at : SV_Position; nointerpolation float4 a : A, b : B; float3 p : PLACE; };
float4 InPicture(float2 cell) { return float4(cell * float2(2.0, -2.0) / 1024.0 + float2(-1.0, 1.0), 0.5, 1.0); }
Low VSSkin(float3 v : POSITION)
{
    Low o;
    o.p = mul(float4(v, 1.0), o_now).xyz;
    o.a = o.b = 0.0;
    o.at = InPicture(o.p.xy * o_at.z - o_at.xy);
    return o;
}
float PSUnder(Low i) : SV_Target { return i.p.z; }
// Its edges as lines of their own. (Not the card's own way of drawing only edges: that goes by the slope of the whole face, and for one that stands upright it comes out far under the thing.)
[maxvertexcount(6)] void GSEdges(triangle Low i[3], inout LineStream<Low> to)
{
    [unroll] for (int n = 0; n < 3; n++)
    {
        Low a = i[n], b = i[(n + 1) % 3];
        a.a = b.a = float4(min(a.p.z, b.p.z), max(a.p.z, b.p.z), 0.0, 0.0);
        to.Append(a);
        to.Append(b);
        to.RestartStrip();
    }
}
float PSEdges(Low i) : SV_Target { return clamp(i.p.z, i.a.x, i.a.y); }

struct Bone { float4 a, b, at; };                // ends, radius in a.w; at as o_at
StructuredBuffer<Bone> Bones : register(t7);
Low VSBone(uint corner : SV_VertexID, uint which : SV_InstanceID)
{
    Bone one = Bones[which];
    float2 low = min(one.a.xy, one.b.xy) - one.a.w - 1.0 / one.at.z, high = max(one.a.xy, one.b.xy) + one.a.w + 1.0 / one.at.z;
    Low o;
    o.p = float3(corner & 1u ? high.x : low.x, corner & 2u ? high.y : low.y, 0.0);
    o.a = one.a; o.b = one.b;
    o.at = InPicture(o.p.xy * one.at.z - one.at.xy);
    return o;
}
// The lowest side of a round bar over a place (after Quilez: a way straight up from below against it).
float PSBone(Low i) : SV_Target
{
    float3 ba = i.b.xyz - i.a.xyz, oa = float3(i.p.xy - i.a.xy, -4.0);
    if (ba.z < 0.0) { oa = float3(i.p.xy - i.b.xy, -4.0); ba = -ba; }
    float base = i.b.z < i.a.z ? i.b.z : i.a.z, rr = i.a.w * i.a.w, baba = dot(ba, ba), bard = ba.z, baoa = dot(ba, oa), rdoa = oa.z, oaoa = dot(oa, oa);
    float a = baba - bard * bard;
    float3 oc = oa;
    [branch] if (a > 1e-4 * baba)
    {
        float b = baba * rdoa - baoa * bard, c = baba * oaoa - baoa * baoa - rr * baba, h = b * b - a * c;
        if (h < 0.0) discard;
        float t = (-b - sqrt(h)) / a, y = baoa + t * bard;
        if (y > 0.0 && y < baba) return base - 4.0 + t;
        oc = y <= 0.0 ? oa : oa - ba;
    }
    float e = oc.z, g = e * e - dot(oc, oc) + rr;
    if (g < 0.0) discard;
    return base - 4.0 - e - sqrt(g);
}

// ---- how much snow each leaves -----------------------------------------------------------------
// The sheet does not lie on the ground itself but on the mean of it round about, as far as snow fills it (Snow3dSheet.hlsl, CSSnowTop: these are its lines, and have to stay so). How much snow comes up to
// the height `up` there, metres; so what is left ends where the thing ends, on a hump and in a hollow.
float Round(float2 p, int k)
{
    float2 a = float2(0.42, 0.16), b = float2(-0.16, 0.42), c = float2(0.52, 0.73), d = float2(-0.73, 0.52);
    return 0.14 * (SnowGroundIn(p + a, k) + SnowGroundIn(p - a, k) + SnowGroundIn(p + b, k) + SnowGroundIn(p - b, k)) + 0.11 * (SnowGroundIn(p + c, k) + SnowGroundIn(p - c, k) + SnowGroundIn(p + d, k) + SnowGroundIn(p - d, k));
}
float UpTo(float2 p, float ground, float up)
{
    float next, more = up - ground;
    int k = SnowGroundSlice(p, 0.9, next);
    [branch] if (k < 0 || more < -0.5 || more > 4.0) return more;
    float even = Round(p, k), x = more;
    [branch] if (next > 0.0 && k + 1 < SNOW_GROUND_SLICES && s_ground[k + 1].w > 0.5) even = lerp(even, Round(p, k + 1), next);
    [unroll] for (int n = 0; n < 4; n++)
    {
        float l = max(x, 0.0), least = ground - 0.65 * l, over = even - least;
        x = up - lerp(ground, least + 0.5 * (over + sqrt(over * over + 0.16 * l * l)), saturate(l / 0.045));
    }
    return x;
}
[numthreads(8, 8, 1)] void CSUnder(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    Field f = Fields[work.x];
    int2 at = work.yz + (int2)id.xy;
    if (any(at >= f.at.zw)) return;
    float u = f.how.x, least = 1e5, leaves = 0.0, wades = 0.0;
    float2 p = ((float2)(f.first.xy + at) + 0.5) * u;
    uint who = 0u;
    [loop] for (int n = 0; n < f.first.w; n++)
    {
        Thing o = Things[f.first.z + n];
        if (any(p < o.box.xy) || any(p > o.box.zw)) continue;
        // (By steps of a cell, back along the way it has come: a narrow blade at 100 m/s leaves no gaps. It is turned as it goes, and brought up or down.)
        float2 off = p - o.about.xy, goes = abs(o.way.xy) + abs(o.way.w * off.yx);
        float far = max(goes.x, goes.y) / u;
        int steps = clamp((int)ceil(far < 16.0 ? 2.0 * far : far), 0, 128);
        [loop] for (int s = 0; s <= steps; s++)
        {
            float k = steps > 0 ? (float)s / steps : 0.0;
            float2 q = off - o.way.xy * k;
            [branch] if (o.way.w != 0.0) { float2 r; sincos(-o.way.w * k, r.y, r.x); q = float2(q.x * r.x - q.y * r.y, q.x * r.y + q.y * r.x); }
            int2 in_ = (int2)floor((o.about.xy + q) / u) - o.first.xy;
            if (any(in_ < 0) || any(in_ >= o.at.zw)) continue;
            float high = asfloat(First[o.at.xy + in_]) + o.way.z * k;
            if (high < least) { least = high; leaves = o.about.z; wades = o.about.w; who = (uint)(f.first.z + n); }
        }
    }
    float left = SNOW_CARVED_NONE;
    [branch] if (least < 9e4)
    {
        float known, ground = SnowGroundHigh(p, known), lies = known > 0.5 ? Lies(p).x : 0.0;
        // (A centimetre under it: the snow must never lie on what goes through it.)
        float under = known > 0.5 ? UpTo(p, ground, least - 0.01) : 9.0;
        if (lies > 0.004 && under < lies + 0.3)
        {
            // (Where somebody wades the bottom is trodden: here more and there less.)
            left = max(under, max(leaves, 0.02) * lies * (wades > 0.5 ? 1.0 + 0.8 * SnowLumps(p / 0.33 + 7.0) : 1.0));
            if (wades > 0.5) { float w = SnowWades(lies); left = w > 0.01 ? lies - w * (lies - left) : SNOW_CARVED_NONE; }
        }
    }
    SecondTo[f.at.xy + at] = f32tof16(left) | who << 16;
}

// The walls. How steep: 0.6 m high over 6 cm in settled snow (84 degrees), over 12 cm in powder (78); here more and there less.
float Steep(float2 p) { return lerp(165.0, 42.0, saturate(SnowLies(p).y)) * (1.0 + 0.3 * SnowLumps(p / 0.4)); }
[numthreads(8, 8, 1)] void CSAcross(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    Field f = Fields[work.x];
    int2 at = work.yz + (int2)id.xy;
    if (any(at >= f.at.zw)) return;
    int reach = (int)f.how.y;
    float a = Steep(((float2)(f.first.xy + at) + 0.5) * f.how.x) * f.how.x * f.how.x, least = SNOW_CARVED_NONE;
    uint who = 0u;
    [loop] for (int n = max(-reach, -at.x); n <= min(reach, f.at.z - 1 - at.x); n++)
    {
        uint2 one = Second[f.at.xy + at + int2(n, 0)];
        float high = f16tof32(one.x) + a * n * n;
        if (high < least) { least = high; who = one.y; }
    }
    FirstTo[f.at.xy + at] = f32tof16(least) | who << 16;
}
[numthreads(8, 8, 1)] void CSAlong(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    Field f = Fields[work.x];
    int2 at = work.yz + (int2)id.xy;
    if (any(at >= f.at.zw)) return;
    int reach = (int)f.how.y;
    float a = Steep(((float2)(f.first.xy + at) + 0.5) * f.how.x) * f.how.x * f.how.x, least = SNOW_CARVED_NONE;
    uint who = 0u;
    [loop] for (int n = max(-reach, -at.y); n <= min(reach, f.at.w - 1 - at.y); n++)
    {
        uint one = First[f.at.xy + at + int2(0, n)];
        float high = f16tof32(one & 0xFFFFu) + a * n * n;
        if (high < least) { least = high; who = one >> 16; }
    }
    SecondTo[f.at.xy + at] = f32tof16(least) | who << 16;
}

// ---- into the map ------------------------------------------------------------------------------
float LeftAt(Field f, float2 p, float most, inout uint who, inout float least)
{
    float2 at = p / f.how.x - 0.5 - (float2)f.first.xy, i = floor(at), w = at - i;
    int2 a = (int2)i;
    if (any(a < 0) || any(a + 1 >= f.at.zw)) return most;
    a += f.at.xy;
    uint2 v0 = Second[a], v1 = Second[a + int2(1, 0)], v2 = Second[a + int2(0, 1)], v3 = Second[a + int2(1, 1)];
    who = v0.y;
    float4 x = float4(f16tof32(v0.x), f16tof32(v1.x), f16tof32(v2.x), f16tof32(v3.x));
    least = min(least, min(min(x.x, x.y), min(x.z, x.w)));
    x = min(x, most);
    return lerp(lerp(x.x, x.y, w.x), lerp(x.z, x.w, w.x), w.y);
}
[numthreads(8, 8, 1)] void CSMap(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];               // w: 0 the slice it goes to first, 1 a finer one, 2 a coarser one
    Field f = Fields[work.x];
    int k = c_work.y;
    int2 cell = work.yz + (int2)id.xy, in_ = cell - f.to.xy;
    bool first = work.w == 0, holds = Holds(cell, k);
    if (first && any(in_ >= f.at.zw)) return;
    float t = SNOW_CARVED_CELL(k), went = 0.0;
    float2 p = ((float2)cell + 0.5) * t;
    [branch] if (holds && work.w == 2 && Holds(cell * 2, k - 1) && Holds(cell * 2 + 1, k - 1))
    {
        // (The mean of what is seen of the four under it: so a trail is as wide and as deep from far off as from near by.)
        float2 a = Map(cell * 2, k - 1), b = Map(cell * 2 + int2(1, 0), k - 1), c = Map(cell * 2 + int2(0, 1), k - 1), d = Map(cell * 2 + 1, k - 1), now = float2(SNOW_CARVED_NONE, 0.0);
        // (A cell beside a trail holds what lies there and a lip's height, not the eight metres of nothing: the edge is then where the share of its neighbour puts it, and goes in no steps when it runs aslant.)
        float near_ = SNOW_CARVED_NONE;
        [unroll] for (int n = 0; n < 16; n++)
        {
            int2 at = cell * 2 + int2(n & 3, n >> 2) - 1;
            if (Holds(at, k - 1)) near_ = min(near_, Map(at, k - 1).x);
        }
        [branch] if (near_ < SNOW_CARVED_NONE - 1.0 || a.y + b.y + c.y + d.y > 0.0)
        {
            float lies = Lies(p).x, mean = 0.25 * (min(a.x, lies + a.y) + min(b.x, lies + b.y) + min(c.x, lies + c.y) + min(d.x, lies + d.y));
            now = mean < lies - 0.002 ? float2(mean, 0.0) : float2(near_ < SNOW_CARVED_NONE - 1.0 ? mean + min(0.08, 0.4 * lies) : SNOW_CARVED_NONE, mean - lies);
        }
        Write(cell, k, max(now, 0.0));
    }
    else if (holds)
    {
        float2 had = Map(cell, k), now = had;
        float lies = Lies(p).x, most = lies + OVER;
        uint who = 0u;
        float least = SNOW_CARVED_NONE, left = 0.25 * (LeftAt(f, p + t * float2(0.25, 0.25), most, who, least) + LeftAt(f, p + t * float2(-0.25, 0.25), most, who, least) + LeftAt(f, p + t * float2(0.25, -0.25), most, who, least) + LeftAt(f, p - t * 0.25, most, who, least));
        // (Its walls are written well beyond where they come out of the snow: whoever looks between the cells finds them there, and not the eight metres of nothing.)
        [branch] if (least < min(most + 1.2, SNOW_CARVED_NONE - 1.0) && left < had.x && lies > 0.004)
        {
            now.x = left;
            went = max(min(had.x, lies + had.y) - min(left, lies + had.y), 0.0);
            if (work.w == 1) now.y = max(now.y, Map(cell >> 1, k + 1).y);
        }
        else if (work.w == 1 && k + 1 <= f.to.z)
        {
            // (What a large thing has heaped up, which was reckoned on wider cells.)
            float2 at = p / (2.0 * t) - 0.5, i = floor(at);
            int2 a = (int2)i;
            float y = Between(Map(a, k + 1), Map(a + int2(1, 0), k + 1), Map(a + int2(0, 1), k + 1), Map(a + 1, k + 1), at - i).y;
            now.y = max(y, had.y);
        }
        // (A heap goes on for a cell and a half under the wall that cuts it off: whoever looks takes the lower of the two, and finds a clean line there, not the cells. Farther in there is none.)
        [branch] if (now.y > 0.0 && now.x < lies)
        {
            float r = 1.5 * t;
            if (max(max(LeftAt(f, p + float2(r, 0), most, who, least), LeftAt(f, p - float2(r, 0), most, who, least)), max(LeftAt(f, p + float2(0, r), most, who, least), LeftAt(f, p - float2(0, r), most, who, least))) < lies) now.y = 0.0;
        }
        if (any(now != had)) Write(cell, k, now);
        if (first && went > 0.001)
        {
            // (Litres, by sixteenths.)
            uint many = (uint)(went * t * t * 16000.0 + 0.5);
            InterlockedAdd(Went[who].x, many);
            InterlockedAdd(Went[who].y, many * (uint)in_.x);
            InterlockedAdd(Went[who].z, many * (uint)in_.y);
        }
    }
    if (first) FirstTo[f.at.xy + in_] = asuint(went);
}

float Spreads(int n, float t) { float k = max(1.0 - (n * t / BANK) * (n * t / BANK), 0.0); return k * k; }
[numthreads(8, 8, 1)] void CSSpread(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    Field f = Fields[work.x];
    int2 in_ = work.yz + (int2)id.xy - f.to.xy;
    if (any(in_ >= f.at.zw)) return;
    float t = SNOW_CARVED_CELL(c_work.y), all_ = 0.0, sum = 0.0;
    int reach = (int)(BANK / t);
    [loop] for (int n = -reach; n <= reach; n++)
    {
        float w = Spreads(n, t);
        all_ += w;
        int x = in_.x + n;
        if (x >= 0 && x < f.at.z) sum += w * asfloat(First[f.at.xy + int2(x, in_.y)]);
    }
    SecondTo[f.at.xy + in_] = asuint(sum / all_);
}
[numthreads(8, 8, 1)] void CSBank(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    Field f = Fields[work.x];
    int k = c_work.y;
    int2 cell = work.yz + (int2)id.xy, in_ = cell - f.to.xy;
    if (any(in_ >= f.at.zw) || !Holds(cell, k)) return;
    float t = SNOW_CARVED_CELL(k), all_ = 0.0, sum = 0.0;
    int reach = (int)(BANK / t);
    [loop] for (int n = -reach; n <= reach; n++)
    {
        float w = Spreads(n, t);
        all_ += w;
        int y = in_.y + n;
        if (y >= 0 && y < f.at.w) { uint2 v = Second[f.at.xy + int2(in_.x, y)]; sum += w * asfloat(v.x | v.y << 16); }
    }
    sum /= all_;
    if (sum < 0.00005) return;
    float2 p = ((float2)cell + 0.5) * t, had = Map(cell, k), lies = Lies(p);
    if (lies.x < 0.004) return;
    // (Not where it has been carved, but for the first cell under the wall, as in CSMap.)
    float2 b0 = Map(cell + int2(1, 0), k), b1 = Map(cell - int2(1, 0), k), b2 = Map(cell + int2(0, 1), k), b3 = Map(cell - int2(0, 1), k);
    bool4 open = float4(b0.x, b1.x, b2.x, b3.x) > lies.x;
    if (had.x <= lies.x && !any(open)) return;
    // (Half of the way round is free, so a good half of what went lies there again; the rest is pressed together, in powder more of it. Crumbly: here more and there less.)
    float crumbs = 1.0 + 0.4 * SnowLumps(p / 0.6 + 9.0) + 0.15 * SnowLumps(p / 0.19 + 3.0);
    float y = had.y + sum * lerp(1.2, 0.85, lies.y) * crumbs, highest = 0.15 + 0.9 * lies.x;
    if (y > 0.6 * highest) y = lerp(had.y, y, saturate((highest - had.y) / (0.4 * highest)));
    // (It slides down where it stands steep, and evens out as long as something works in it.)
    y += 0.35 * (0.25 * dot(open ? float4(b0.y, b1.y, b2.y, b3.y) : y, 1.0) - y);
    Write(cell, k, float2(had.x, max(y, 0.0)));
}

// ---- tiles -------------------------------------------------------------------------------------
[numthreads(32, 32, 1)] void CSClear(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    Write(work.xy * 32 + (int2)id.xy, work.z, float2(SNOW_CARVED_NONE, 0.0));
}
// New snow and what the wind brings: higher by so much, softer, the banks lower; where nothing is to be seen any more, nothing.
[numthreads(32, 32, 1)] void CSFill(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    int k = work.z;
    int2 cell = work.xy * 32 + (int2)id.xy;
    float2 had = Map(cell, k);
    if (had.x > SNOW_CARVED_NONE - 1.0 && had.y <= 0.0) return;
    float more = asfloat(work.w), soft = saturate(more * 25.0 / exp2((float)k));
    float4 w = 0.0, x = 0.0, y = 0.0;
    [unroll] for (int n = 0; n < 4; n++)
    {
        int2 by = cell + (n < 2 ? int2(n * 2 - 1, 0) : int2(0, n * 2 - 5));
        if (!Holds(by, k)) continue;
        float2 one = Map(by, k);
        float4 of = float4(n == 0, n == 1, n == 2, n == 3);
        if (one.x < SNOW_CARVED_NONE - 1.0) w += of;
        x += of * one.x;
        y += of * one.y;
    }
    float2 now = had;
    float some = dot(w, 1.0);
    if (had.x < SNOW_CARVED_NONE - 1.0)
    {
        now.x += more;
        if (some > 0.0) now.x += soft * (dot(x, w) / some - had.x);
        float lies = Lies(((float2)cell + 0.5) * SNOW_CARVED_CELL(k)).x;
        if (had.x < lies - 0.01) had.y = 0.0;
        if (lies > 0.004 && now.x > lies + OVER + 0.5) now.x = SNOW_CARVED_NONE;
    }
    now.y = max(had.y + soft * (0.25 * dot(y, 1.0) - had.y) - 0.6 * more, 0.0);
    Write(cell, k, now);
}
// Something that covered this place is gone: there is a hole, with the snow round it standing. Once, with walls as a trail has them, and a little that has crumbled off them at their foot.
[numthreads(32, 32, 1)] void CSHole(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];               // w: what the heights are to be multiplied by
    int k = work.z;
    int2 cell = work.xy * 32 + (int2)id.xy;
    float t = SNOW_CARVED_CELL(k);
    float2 p = ((float2)cell + 0.5) * t;
    int from = SnowOut(p, SNOW_LIES_CELLS, SNOW_LIES_CELL(0)) < 1.0 ? 0 : SnowOut(p, SNOW_LIES_CELLS, SNOW_LIES_CELL(1)) < 1.0 ? 1 : 2;
    // (How much of the places round about is a hole: over three cells of the depth and smooth, so that a block that stands askew leaves a straight wall and no steps.)
    float2 at = p / SNOW_LIES_CELL(from), i = floor(at), f = at - i;
    float3 wx = float3(0.5 * (1.0 - f.x) * (1.0 - f.x), 0.75 - (f.x - 0.5) * (f.x - 0.5), 0.5 * f.x * f.x), wy = float3(0.5 * (1.0 - f.y) * (1.0 - f.y), 0.75 - (f.y - 0.5) * (f.y - 0.5), 0.5 * f.y * f.y);
    float hole = 0.0, left = 0.0;
    [unroll] for (int n = 0; n < 9; n++)
    {
        uint v = Stands[int3(((int2)i + int2(n % 3 - 1, n / 3 - 1)) & (SNOW_LIES_CELLS - 1), from)];
        if (v >> 24 != 3u) continue;
        float w = wx[n % 3] * wy[n / 3];
        hole += w;
        left += w * (v & 0xFFFFFFu) * (4.0 / 16777215.0);
    }
    if (hole < 0.001) return;
    left = left / hole * asfloat(work.w);
    hole = min(hole, 1.0);
    // (Metres outside its edge, or inside: right for a straight edge.)
    float off = (hole < 0.5 ? 1.0 - sqrt(2.0 * hole) : sqrt(2.0 * (1.0 - hole)) - 1.0) * SNOW_LIES_CELL(from) * 0.75 + 0.015 * SnowLumps(p / 0.17);
    float2 had = Map(cell, k), now = had;
    now.x = min(had.x, left + max(off, 0.0) * max(off, 0.0) * Steep(p) + 0.35 * max(0.15 + min(off, 0.0), 0.0) * (1.0 + 0.6 * SnowLumps(p / 0.12)));
    if (off < 0.0) now.y = 0.0;
    if (any(now != had)) Write(cell, k, now);
}
// A tile of a finer slice that has come in, from the coarser one.
[numthreads(32, 32, 1)] void CSFiner(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    int k = work.z;
    int2 cell = work.xy * 32 + (int2)id.xy;
    float2 at = ((float2)cell + 0.5) * 0.5 - 0.5, i = floor(at);
    int2 a = (int2)i;
    float2 v[4];
    [unroll] for (int n = 0; n < 4; n++)
    {
        int2 one = a + int2(n & 1, n >> 1);
        v[n] = Holds(one, k + 1) ? Map(one, k + 1) : float2(SNOW_CARVED_NONE, 0.0);
    }
    Write(cell, k, Between(v[0], v[1], v[2], v[3], at - i));
}
float2 KeptAt(uint first, int2 cell)
{
    cell = clamp(cell, 0, 31);
    uint n = (uint)(cell.y * 32 + cell.x), v = KeptCells[first + (n >> 1)] >> (n & 1u) * 16u, x = v & 1023u, y = v >> 10 & 63u;
    return float2(x == 1023u ? SNOW_CARVED_NONE : x * (3.0 / 1022.0), y * y / 3969.0);
}
[numthreads(8, 8, 1)] void CSKept(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];               // xy = first cell, z = which, w = slice
    int k = work.w;
    int2 cell = work.xy + (int2)id.xy;
    if (!Holds(cell, k)) return;
    KeptTile tile = KeptTiles[work.z];
    float t = SNOW_CARVED_CELL(k), known;
    float2 p = ((float2)cell + 0.5) * t;
    // (The frame of measure may lean a little against the one it was made in: its height matters, a little.)
    float ground = SnowGroundHigh(p, known);
    if (known < 0.5) ground = tile.how.y;
    float2 at = float2(dot(tile.across, float4(p, ground, 1.0)), dot(tile.along, float4(p, ground, 1.0)));
    if (any(at < 0.0) || any(at >= 32.0)) return;
    float2 now;
    [branch] if (k == 1)
    {
        float2 b = at - 0.5, i = floor(b);
        int2 a = (int2)i;
        now = Between(KeptAt(work.z * 512u, a), KeptAt(work.z * 512u, a + int2(1, 0)), KeptAt(work.z * 512u, a + int2(0, 1)), KeptAt(work.z * 512u, a + 1), b - i);
    }
    else
    {
        // (Many of its cells to one: the mean of what is seen of them.)
        float lies = Lies(p).x, mean = 0.0;
        int many = 1 << (k - 1);
        bool some = false;
        [loop] for (int n = 0; n < many * many; n++)
        {
            float2 one = KeptAt(work.z * 512u, (int2)floor(at + (float2(n % many, n / many) + 0.5) - 0.5 * many));
            some = some || one.x < SNOW_CARVED_NONE - 1.0 || one.y > 0.0;
            mean += min(one.x, lies + one.y) / (many * many);
        }
        if (!some) return;
        now = mean < lies - 0.002 ? float2(mean, 0.0) : float2(SNOW_CARVED_NONE, mean - lies);
    }
    if (now.x < SNOW_CARVED_NONE - 1.0) now.x += tile.how.x;
    now.y = max(now.y - 0.6 * tile.how.x, 0.0);
    float2 had = Map(cell, k);
    Write(cell, k, float2(min(had.x, now.x), max(had.y, now.y)));
}
// The frame of measure has been laid anew: the slice as it was is in Second.
[numthreads(32, 32, 1)] void CSAnew(uint3 id : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    int4 work = Work[c_work.x + group.x];
    int k = work.z;
    int2 cell = work.xy * 32 + (int2)id.xy;
    float t = SNOW_CARVED_CELL(k), known;
    float2 p = ((float2)cell + 0.5) * t;
    float ground = SnowGroundHigh(p, known);
    if (known < 0.5) ground = asfloat(work.w);
    float2 at = mul(float4(p, ground, 1.0), c_back).xy / t - 0.5, i = floor(at);
    int2 a = (int2)i;
    float2 v[4];
    [unroll] for (int n = 0; n < 4; n++)
    {
        int2 one = a + int2(n & 1, n >> 1), tile = (one >> 5) - c_was[k].xy;
        uint2 had = Second[one & (SNOW_CARVED_CELLS - 1)];
        v[n] = all(tile >= 0) && all(tile < 32) ? float2(f16tof32(had.x), f16tof32(had.y)) : float2(SNOW_CARVED_NONE, 0.0);
    }
    Write(cell, k, Between(v[0], v[1], v[2], v[3], at - i));
}
