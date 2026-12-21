// Wind-aligned depth maps. All coordinates are grid local. A moving
// grid reuses its maps across translations. No world/camera positions baked in.
// Two records per direction (lasting, instantaneous), then a temporary cover
// box for new blocks. See RainDirections.cs. Unbound without a valid map.
StructuredBuffer<float4> FallProjection : register(t122);
// Keep full cover independent of porous surfaces. A grate above a sealed
// roof must never replace it as the reason that rain cannot get through.
StructuredBuffer<uint2> FallHeights : register(t123);

float3 FallAxes(float3 p, float major)
{
    return abs(major) == 1.0 ? p.yzx : abs(major) == 2.0 ? p.zxy : p;
}

float2 FallProjectUV(float3 p, float4 wind)
{
    return p.xy - wind.xy * p.z + max(wind.xy, 0.0) * wind.z + 1.0;
}

// Pending additions can extend beyond the old box. Project their bounds
// directly until their batch is ready. Never open a hole while surveying.
bool FallNewCover(int e, float3 p, float3 up)
{
    float4 lo = FallProjection[e * 6 + 4];
    [branch] if (lo.w > 0.0)
    {
        float3 hi = FallProjection[e * 6 + 5].xyz;
        float3 inv = rcp(abs(up) < 1e-6 ? 1e-6 : up);
        float3 a = (lo.xyz - p) * inv, b = (hi - p) * inv;
        float3 first = min(a,b), last = max(a,b);
        return max(0.0, max(first.x, max(first.y, first.z))) <= min(last.x, min(last.y, last.z));
    }
    return false;
}

float FallDepthOpen(int e, float3 cell, int which)
{
    float4 tile = FallProjection[e * 6 + which], wind = FallProjection[e * 6 + which + 1];
    float3 q = FallAxes(cell * tile.y, tile.x);
    if (tile.x < 0.0) q.z = wind.z - q.z;
    if (q.z >= wind.z) return 1.0;
    float2 uv = FallProjectUV(q, wind);
    if (any(uv < 0.0) || any(uv >= float2(tile.w, wind.w))) return 1.0;
    uint index = (uint)tile.z + (uint)uv.x + (uint)uv.y * (uint)tile.w;
    uint2 roof = FallHeights[index];
    // Zero denotes open sky even for receivers below the grid.
    if (roof.x != 0u && q.z < (float)roof.x) return 0.0;
    if (roof.y != 0u && q.z < (float)(roof.y >> 2))
        return (roof.y & 3u) == 1u ? 0.75 : 0.4;
    return 1.0;
}

float FallProjectedExposure(float3 place, float3 normal, int own, int count)
{
    float through = 1.0;
    float stands = own < 0 ? 1.0 : fallStands[max(0,own)].w;
    [loop] for (int e = 0; e < count && through > 0.0; e++)
    {
        float3 cell = FallInCells(e, place);
        [branch] if (own >= 0 && e == max(own, 0))
        {
            float3 n = FallTurned(e, normal) / fallSpeed[e].w;
            cell += n * 0.03125;
            // Step off the receiver only. A recessed or angled face needs
            // no face ID and never starts another search through the grid.
            [loop] for (int i = 0; i < 3 && FallLevelAt(e, cell) > 0; ++i)
                cell += n * 0.125;
        }
        float weight = e == own ? 1.0 : min(stands, fallStands[e].w);
        if (FallNewCover(e, cell, FallUp(e, fallGoes[FALL_LASTING].xyz))) return 0.0;
        // A passing ship stops new drops but doesn't instantly dry a wet deck.
        [branch] if (weight > 0.01)
            through *= lerp(1.0, FallDepthOpen(e, cell, 0), weight);
    }
    return through;
}

float FallProjectedDrops(float3 at)
{
    float through = 1.0;
    [loop] for (int e = 0; e < (int)(fallHead.x + 0.5) && through > 0.0; e++)
    {
        float3 cell = FallInCells(e, at), up = FallUp(e, fallGoes[FALL_NOW].xyz);
        if (FallNewCover(e, cell, up)) return 0.0;
        [branch] if (FallProjection[e * 6 + 2].x != 0.0)
            through *= FallDepthOpen(e, cell, 2);
        else
            through *= 1.0 - FallSolidOnLine(e, cell, up, 0.0, 1e5);
    }
    return through;
}
