#include "FallShadow.hlsl"
#include "RainDirections.hlsl"

// A page is one occupied block cell, including the footprint of open
// construction on mobile grids. Only a changed direction or a changed
// set of blockers needs another projection.
StructuredBuffer<uint> FallOccupied : register(t124);
RWStructuredBuffer<uint2> FallOutput : register(u0);
cbuffer FallJob : register(b0)
{
    uint fallGrid;
    uint fallWhich;
    uint fallCount;
    uint fallGroups;
};

[numthreads(8,8,1)]
void CSClearProjection(uint3 id : SV_DispatchThreadID)
{
    uint slot = fallGrid * 6 + fallWhich;
    float4 tile = FallProjection[slot];
    if (id.x < (uint)tile.w && id.y < (uint)FallProjection[slot + 1].w)
        FallOutput[(uint)tile.z + id.x + id.y * (uint)tile.w] = 0u;
}

[numthreads(64,1,1)]
void CSProjectRain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    uint slot = fallGrid * 6 + fallWhich;
    float4 tile = FallProjection[slot], wind = FallProjection[slot + 1];
    uint page = group.x + group.y * fallGroups;
    bool coarse = tile.y == 1.0;
    if (coarse) page = page * 64 + lane;
    if (page >= fallCount) return;
    uint address = FallOccupied[page];
    uint3 dims = (uint3)fallBox[fallGrid].xyz;
    uint3 block = uint3(address % dims.x, (address / dims.x) % dims.y, address / (dims.x * dims.y));
    float3 corner = block;
    uint level = 3u;
    [branch] if (!coarse)
    {
        uint4 shape = FallBlocks.Load(int4(block + uint3((uint)fallBox[fallGrid].w,0,0),0));
        uint word = lane < 32 ? (lane < 16 ? shape.x : shape.y) : (lane < 48 ? shape.z : shape.w);
        level = (word >> ((lane & 15) * 2)) & 3u;
        if (level == 0u) return;
        corner = corner * 4.0 + float3(lane & 3, (lane >> 2) & 3, lane >> 4);
    }
    float3 q = FallAxes(corner, tile.x);
    if (tile.x < 0.0) q.z = wind.z - q.z - 1.0;
    float2 at = FallProjectUV(q, wind);
    // Rasterize a swept square. Sample at texel centres on detailed grids.
    // For a ship, cover every touched bin, including the thin trailing edge.
    float2 a = at - max(wind.xy, 0.0);
    float2 b = at + 1.0 - min(wind.xy, 0.0);
    int2 lo = max(0, (int2)floor(a + (coarse ? 0.0 : 0.5)));
    int2 hi = min(int2(tile.w, wind.w), (int2)ceil(b - (coarse ? 0.0 : 0.5)));
    [loop] for (int y = lo.y; y < hi.y; ++y)
        [loop] for (int x = lo.x; x < hi.x; ++x)
        {
            uint dest = (uint)tile.z + y * (uint)tile.w + x;
            uint depth = (uint)q.z + 1u;
            if (level == 3u)
                InterlockedMax(FallOutput[dest].x, depth);
            else
                InterlockedMax(FallOutput[dest].y, (depth << 2) | level);
        }
}
