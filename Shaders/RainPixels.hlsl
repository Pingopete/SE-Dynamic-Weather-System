// Only dispatched on completed /ws perf pixels snapshots. A nonzero
// instanced result won the game's depth test against the legacy pass.
Texture2D<float> legacyMask : register(t0);
Texture2D<float> instanceMask : register(t1);
RWStructuredBuffer<uint> counts : register(u0);
groupshared uint bins[128];

[numthreads(16,16,1)]
void CountRainPixels(uint3 id : SV_DispatchThreadID, uint i : SV_GroupIndex)
{
    if (i < 128) bins[i] = 0;
    GroupMemoryBarrierWithGroupSync();
    uint w, h;
    legacyMask.GetDimensions(w, h);
    if (id.x < w && id.y < h)
    {
        uint a = (uint)round(legacyMask[id.xy] * 255);
        uint b = (uint)round(instanceMask[id.xy] * 255);
        // One bin per location, including untagged (0). Reserve 63 for
        // unexpected writes. Count covered legacy locations separately.
        uint code = b > 0 ? b : a;
        uint address = (b > 0 ? 64u : 0u) + min(code, 63u);
        InterlockedAdd(bins[address], 1);
        if (a > 0 && b > 0) InterlockedAdd(bins[64], 1);
    }
    GroupMemoryBarrierWithGroupSync();
    if (i < 128)
        if (bins[i] > 0) InterlockedAdd(counts[i], bins[i]);
}
