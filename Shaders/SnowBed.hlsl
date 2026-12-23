// The ground's heights near the camera, for lying snow with a shape of its own (SnowBed.cs): the game's own voxel meshes drawn once from above, straight down, into squares of heights.
//   VSPiece, PSPiece   a mesh as the game has it on the card, highest surface first.
//   VSAll, PSNone      what is drawn anew is emptied first: no ground known.
//   CSAsk              the test in the game: some points of the picture the game has just drawn, held against the squares.
cbuffer Square : register(b0)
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
    o.high = i.high;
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

#ifdef BED_ASK
#include "SnowBed.hlsli"
cbuffer Ask : register(b1)
{
    float4 ask_lens;                // 1 over the lens's first two numbers; its third row's third and fourth
    float4 ask_right, ask_above, ask_back;
    float4 ask_east, ask_north, ask_up;     // the level frame's axes; w = where the camera is in it
    float4 ask_size;                // xy = the picture
    uint4 ask_seed;
    float4 bed_square[BED_LEVELS];
};
Texture2D<float> Depth : register(t0);
Texture2D<float4> Faces : register(t1);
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
    float3 bed = BedAt(f.xy, bed_square);
    Told[id.x] = float4(bed.x - f.z, length(p), bed.y, 1.0);
}
#endif
