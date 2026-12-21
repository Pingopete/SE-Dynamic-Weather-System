// The experimental receiver pass runs before opaque geometry. Reuse the
// reference angular distribution at each physical sample. This pass never
// reads its own output or the previous frame's weather.
#include "FallShadow.hlsl"
#include "FallLeft.hlsl"

StructuredBuffer<uint> FallPages : register(t87);
RWStructuredBuffer<float> FallBake : register(u0);

[numthreads(8, 8, 1)]
void CSRainFaces(uint3 id : SV_DispatchThreadID)
{
    uint e = FallPages[0] - 1u;
    uint3 dims = (uint3)(fallBox[e].xyz + 0.5);
    uint address = FallPages[1u + dims.x * dims.y * dims.z + id.z / 3u];
    uint axis = id.z % 3u;
    float3 c = float3(address % dims.x, (address / dims.x) % dims.y, address / (dims.x * dims.y));
    float4 x = fallRow[e * 3], y = fallRow[e * 3 + 1], z = fallRow[e * 3 + 2];
    float3 eye = float3(x.w, y.w, z.w);
    float3 toEye = eye - c - 0.5;
    float along = axis == 0u ? toEye.x : axis == 1u ? toEye.y : toEye.z;
    float side = along >= 0.0 ? 1.0 : -1.0;
    float2 uv = (id.xy + 0.5) / 32.0;
    float3 local = float3(0.5 + side * 0.5, uv);
    float3 offset = c - eye + (axis == 0u ? local : axis == 1u ? local.zxy : local.yzx);
    float scale = 1.0 / fallSpeed[e].w;
    float3 place = (x.xyz * offset.x + y.xyz * offset.y + z.xyz * offset.z) * (scale * scale);
    float3 normal = (axis == 0u ? x.xyz : axis == 1u ? y.xyz : z.xyz) * (side * scale);
    float share = -1.0;
    // Back-facing plates and plates more than 150 m away cannot be read.
    // Coverage right at the distance cutoff always goes to the original path.
    [branch] if (abs(along) >= 0.5 && dot(place,place) < 150.0 * 150.0)
    {
        bool knows;
        share = FallLeftBlocks(place, normal, false, true, knows);
        if (!knows) share = -1.0;
    }
    FallBake[id.z * 1024u + id.x + id.y * 32u] = share;
}
