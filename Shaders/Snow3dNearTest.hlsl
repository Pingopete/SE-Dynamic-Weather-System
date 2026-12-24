// 3D snow, outside the game only (SnowDeepNearCheck.cs): how far what is drawn lies off the heights it is made from. Places all over the flat pieces of the sheet (VSSheet itself says where their corners are),
// those the eye can see, and each put on the heights as PSNear does it. Nothing is drawn: sums.
//   GiveNear[2 n]       how far over the heights the flat piece was, and after; how far along the line it was moved; which size of piece
//   GiveNear[2 n + 1]   the place, and 1 if it counts
#include "Snow3dSheet.hlsl"
cbuffer Near : register(b2) { float4 n_about; uint4 n_many; };      // middle and half side of the piece of ground looked at; x = patches, y = places
RWStructuredBuffer<float4> GiveNear : register(u0);
uint Hash(uint h) { h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; return h ^ h >> 16; }
float Rand(inout uint h) { h = Hash(h + 0x9e3779b9u); return (h >> 8) / 16777216.0; }

[numthreads(64, 1, 1)] void CSNear(uint3 id : SV_DispatchThreadID)
{
    GiveNear[2 * id.x] = GiveNear[2 * id.x + 1] = 0.0;
    uint h = Hash(id.x + 77u), many = (uint)s_ends.z, which = 0;
    float4 patch_ = 0.0;
    float2 at = 0.0;
    bool there = false;
    // (Of the pieces those that reach into the ground looked at.)
    [loop] for (int n = 0; n < 24 && !there; n++)
    {
        which = min((uint)(Rand(h) * n_many.x), n_many.x - 1u);
        patch_ = Patches[which];
        float2 a = (n_about.xy - n_about.z - patch_.xy) / (patch_.z * many), b = (n_about.xy + n_about.z - patch_.xy) / (patch_.z * many);
        a = saturate(a); b = saturate(b);
        there = all(b > a);
        at = lerp(a, b, float2(Rand(h), Rand(h))) * many;
    }
    if (!there) return;
    uint2 q = min((uint2)at, many - 1u);
    float2 f = at - q;
    bool upper = f.x + f.y > 1.0;
    uint i0 = q.x + q.y * (many + 1u);
    uint3 c = upper ? uint3(i0 + 1u, i0 + many + 2u, i0 + many + 1u) : uint3(i0, i0 + 1u, i0 + many + 1u);
    float3 w = upper ? float3(1.0 - f.y, f.x + f.y - 1.0, 1.0 - f.x) : float3(1.0 - f.x - f.y, f.x, f.y);
    Cut v0 = VSSheet(c.x, which), v1 = VSSheet(c.y, which), v2 = VSSheet(c.z, which);
    float3 p = v0.it.p * w.x + v1.it.p * w.y + v2.it.p * w.z, side = cross(v1.it.p - v0.it.p, v2.it.p - v0.it.p), to = s_eye.xyz - p;
    float fits = v0.fits * w.x + v1.fits * w.y + v2.fits * w.z;
    if (dot(side, to) * side.z <= 0.0 || min(v0.cut, min(v1.cut, v2.cut)) < 0.0) return;
    float level = LevelAt(Far(p.xy)), whole = floor(level), next = level - whole, off = length(to);
    to /= off;
    // (Nothing between it and the eye.)
    [loop] for (int k = 0; k < 40; k++)
    {
        float3 r = p + to * (0.05 + 0.03 * k);
        if (r.z < HighAt(r.xy, whole, next) + 0.005) return;
    }
    float3 was = p;
    float before = p.z - HighAt(p.xy, whole, next);
    Settle(p, fits);
    GiveNear[2 * id.x] = float4(before, p.z - HighAt(p.xy, whole, next), dot(was - p, to), patch_.w);
    GiveNear[2 * id.x + 1] = float4(was, 1.0);
}
