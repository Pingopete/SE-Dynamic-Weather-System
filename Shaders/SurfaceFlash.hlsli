// The light of lightning on the world, in the lighting's own shader for frames with a flash lit in them (LightFew.cs puts this in the place of WS_LocalFlash, SurfaceSun.hlsli, and has the
// lines at its end asked for besides). No other frame has a word of it, and the game's own shaders do not either: those go by wsFlashAt and wsFlashHue alone, made less on the processor by what the planet keeps off at the camera.
//
// Two things that WS_LocalFlash does not ask:
// - whether the planet stands between a place and the flash. A storm under the horizon lit the ground from below, or level.
// - for the stronger of two bolts outside the cloud, whether its light gets to the place (BoltShadow.cs). What does not come straight, a quarter, stays in the shade.
Texture2D<float2> WS_BoltShade : register(t126);

// How much of what comes from `to` (from the place; `rel`: the place from the planet's middle) clears the planet, which is `ground` to its surface. The light is so wide a glow in its cloud:
// it goes under the horizon by degrees. (BoltShadow.Clears is the same on the processor.)
float WS_FlashClears(float3 rel, float3 to, float ground, float wide)
{
    float t = saturate(-dot(rel, to) / max(dot(to, to), 1.0));
    return saturate(0.5 + 0.5 * (length(rel + to * t) - min(ground, length(rel) - 2.0)) / max(wide * t, 1e-3));
}

// How much of the bolt's light gets past what stands in its way: between the nine places round about of the coarse picture, by how near each is to this surface.
float WS_BoltReaches(float3 position)
{
    float3 q = position + wsBoltShift.xyz;
    float deep = max(dot(wsBoltDeep.xyz, q), 1e-3);
    float2 at = float2(dot(wsBoltAcross.xyz, q), dot(wsBoltDown.xyz, q)) / deep + float2(wsBoltAcross.w, wsBoltDown.w);
    int2 c = (int2)floor(at + 0.5), last = int2(wsBoltDeep.w, wsBoltShift.w);
    float2 f = at - c;
    // (Three each way, so that all four of a square of 2 x 2 have the same share wherever the pixel is: PSLay, Sky.cs, does the same.)
    float3 wx = float3(0.25 - 0.5 * f.x, 0.5, 0.25 + 0.5 * f.x), wy = float3(0.25 - 0.5 * f.y, 0.5, 0.25 + 0.5 * f.y);
    float sum = 0.0, all = 0.0, turned = 0.0;
    [unroll] for (int y = 0; y < 3; y++)
    [unroll] for (int x = 0; x < 3; x++)
    {
        float2 has = WS_BoltShade.Load(int3(clamp(c + int2(x - 1, y - 1), 0, last), 0));
        float d = (has.y / deep - 1.0) * 25.0, w = (wx[x] * wy[y] + 1e-4) / (1.0 + d * d);
        [flatten] if (has.x >= 0.0)
        {
            sum += has.x * w;
            all += w;
        }
        else if (has.x < -1.5)
            turned += 1.0;
    }

    return all > 0.0 ? sum / all : turned > 0.0 ? 0.0 : 1.0;
}

// The share of the bolt's straight light that a surface has: none if it is turned from it.
float WS_BoltOn(float3 position, float3 facing, out float3 way)
{
    way = normalize(wsBoltAt.xyz - position);
    float on = saturate(dot(facing, way) * 6.0);
    [branch] if (on > 0.0)
        on *= WS_BoltReaches(position);
    return on;
}

float3 WS_LocalFlash(float3 position, float3 facing)
{
    float3 light = 0.0, rel = position - wsWorldCentre.xyz;
    [loop] for (int i = 0; i < 2; i++)
    {
        [branch] if (wsFlashSeen[i].w > 0.0)
        {
            float3 to = wsFlashAt[i].xyz - position;
            float far2 = max(dot(to, to), 1.0), straight = WS_FlashClears(rel, to, wsFlashSeen[i].x, wsFlashSeen[i].y);
            float3 way = to * rsqrt(far2);
            [branch] if (wsBoltAt.w > 0.0 && i == (int)(wsBoltHere.w < 0.0) && straight > 0.0)
            {
                float3 low;
                straight *= lerp(1.0, WS_BoltOn(position, facing, low), wsBoltAt.w);
                way = normalize(way + low * wsBoltAt.w);
            }

            light += wsFlashHue[i].rgb * (wsFlashSeen[i].w * (0.75 * max(dot(facing, way), 0.0) * straight + 0.25 * WS_FlashClears(rel, to, wsFlashSeen[i].x, wsFlashSeen[i].z))
                / (1.0 + far2 / 6250000.0));
        }
    }
    return light * (0.5 * max(wsGives.r, max(wsGives.g, wsGives.b)) * wsGives.w);
}

// Blocks, people and things have the flash by way of the picture of the sky's light and of the lattices, in one sum with the sky. What of that sum is left once the bolt's straight light is
// taken off by as much as does not get there. `all`: the sum as in the open; `open`: how much of the sky's light gets here (in a room the lattices have kept the straight light off already).
float WS_FlashLeft(float3 position, float3 facing, float all, float open)
{
    float3 low;
    float gone = 1.0 - WS_BoltOn(position, facing, low);
    return 1.0 - wsBoltAt.w * gone * saturate(open * 2.5) * saturate(abs(wsBoltHere.w) * max(dot(facing, wsBoltHere.xyz), 0.0) / max(all, 1e-9));
}
