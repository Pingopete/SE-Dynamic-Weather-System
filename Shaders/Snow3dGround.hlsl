// 3D snow, the ground's heights (SnowBed.cs, SnowDeepGround.cs): the game's own voxel meshes drawn once from above, straight down, into squares of heights.
//   VSPiece, PSPiece   a mesh as the game has it on the card, highest surface first.
//   VSAll, PSNone      what is drawn anew is emptied first: no ground known.
//   CSAsk              the test in the game: some points of the picture the game has just drawn, held against the squares.
#include "SnowDeep.hlsli"
cbuffer Square : register(b1)
{
    float4 bed_paper;               // xy = the first cell of this sheet of the paper, z = metres to a cell, w = cells across
    uint4 bed_own[2];               // which of the game's 256 voxel materials are snow, a bit each
};
struct Corner
{
    float3 p : POSITION;
    uint4 what : MATERIAL;          // three materials, and which of them this corner has
    float4 east : EAST, north : NORTH, up : UP;
};
struct Laid { float4 at : SV_Position; float high : HIGH; float own : OWN; };

Laid VSPiece(Corner c)
{
    float4 q = float4(c.p, 1.0);
    float3 f = float3(dot(q, c.east), dot(q, c.north), dot(q, c.up));
    float2 on = (f.xy / bed_paper.z - bed_paper.xy) / bed_paper.w;
    uint what = c.what.w < 3u ? c.what[c.what.w] : 255u;
    Laid o;
    o.at = float4(on.x * 2.0 - 1.0, 1.0 - on.y * 2.0, 0.5 - f.z / 8000.0, 1.0);
    o.high = f.z;
    o.own = what < 255u && (bed_own[what >> 7][(what >> 5) & 3u] >> (what & 31u) & 1u) ? 1.0 : 0.0;
    return o;
}
struct Kept { float high : SV_Target0; float2 mark : SV_Target1; };
// (Seen from its under side: the ground over it is not there yet, or the hole goes right through. Then nothing is known. The game's triangles go round the other way, seen from outside.)
Kept PSPiece(Laid i, bool face : SV_IsFrontFace)
{
    Kept o;
    o.high = face ? 0.0 : i.high;
    o.mark = float2(face ? 0.0 : 1.0, i.own);
    return o;
}
float4 VSAll(uint i : SV_VertexID) : SV_Position { return float4(float2((i << 1) & 2, i & 2) * float2(2, -2) + float2(-1, 1), 0, 1); }
Kept PSNone(float4 at : SV_Position)
{
    Kept o;
    o.high = 0.0;
    o.mark = 0.0;
    return o;
}

//   PSMend     a lone cell that is not known (a crack between two of the game's triangles), or that stands by itself far over or under all eight round it (one of them seen edge on, or through a crack
//              what lies beneath), gets the mean of two that lie opposite. A hole of two cells or more stays one.
Texture2D<float> HighWas : register(t9);
Texture2D<float2> MarkWas : register(t10);
Kept PSMend(float4 at : SV_Position)
{
    static const int2 ways[4] = { int2(1, 0), int2(0, 1), int2(1, 1), int2(1, -1) };
    int2 cell = (int2)at.xy;
    float here = HighWas.Load(int3(cell, 0)), far = 4.0 * bed_paper.z, best = 2.0 * far, most = -1e9, least = 1e9;
    float some = 0.0;
    Kept o = (Kept)0;
    [unroll] for (int n = 0; n < 4; n++)
    {
        int3 a = int3((cell + ways[n]) & 511, 0), b = int3((cell - ways[n]) & 511, 0);
        float2 marks = float2(MarkWas.Load(a).x, MarkWas.Load(b).x), highs = float2(HighWas.Load(a), HighWas.Load(b));
        if (marks.x > 0.5) { most = max(most, highs.x); least = min(least, highs.x); some++; }
        if (marks.y > 0.5) { most = max(most, highs.y); least = min(least, highs.y); some++; }
        if (min(marks.x, marks.y) > 0.5 && abs(highs.x - highs.y) < best)
        {
            best = abs(highs.x - highs.y);
            o.high = 0.5 * (highs.x + highs.y);
            o.mark = float2(1.0, 0.5 * (MarkWas.Load(a).y + MarkWas.Load(b).y));
        }
    }
    bool alone = here > most + far || here < least - far;
    // (Six of eight: a crack of one cell's breadth, not the corner of a hole.)
    if (o.mark.x < 0.5 || some < 5.5 || MarkWas.Load(int3(cell, 0)).x > 0.5 && !alone) discard;
    return o;
}

cbuffer Ask : register(b2)
{
    float4 ask_lens;                // 1 over the lens's first two numbers; its third row's third and fourth
    float4 ask_right, ask_above, ask_back;
    float4 ask_east, ask_north, ask_up;     // the level frame's axes; w = where the camera is in it
    float4 ask_size;                // xy = the picture
    uint4 ask_seed;
};
Texture2D<float> Depth : register(t7);
Texture2D<float4> Faces : register(t8);
RWStructuredBuffer<float4> Told : register(u0);
[numthreads(64, 1, 1)] void CSAsk(uint3 id : SV_DispatchThreadID)
{
    uint2 h = uint2(id.x * 73856093u ^ ask_seed.x * 19349663u, id.x * 83492791u ^ ask_seed.x * 2654435761u);
    h ^= h >> 15; h *= 0x5bd1e995u; h ^= h.yx >> 13; h *= 0x2c1b3c6du; h ^= h >> 16;
    int2 at = (int2)min((float2)(h & 0xFFFFFFu) / 16777216.0 * ask_size.xy, ask_size.xy - 1.0);
    float depth = Depth.Load(int3(at, 0));
    Told[id.x] = 0.0;
    // (Planet ground says so itself in the spare part of its normal: ShaderOverride.cs.)
    if (depth <= 0.0 || Faces.Load(int3(at, 0)).a < 0.9) return;
    float2 uv = ((float2)at + 0.5) / ask_size.xy;
    float z = abs(ask_lens.w / (depth + ask_lens.z));
    float3 v = float3((uv.x * 2.0 - 1.0) * ask_lens.x, (1.0 - uv.y * 2.0) * ask_lens.y, -1.0) * z;
    float3 p = v.x * ask_right.xyz + v.y * ask_above.xyz + v.z * ask_back.xyz;
    float3 f = float3(dot(p, ask_east.xyz) + ask_east.w, dot(p, ask_north.xyz) + ask_north.w, dot(p, ask_up.xyz) + ask_up.w);
    float known, high = SnowGroundHigh(f.xy, known);       // (as the snow reads it)
    Told[id.x] = float4(high - f.z, length(p), known, 1.0);
}
