// The third and smallest size of gusts: pockets of eight to thirteen metres that ride on the two larger ones (Gusts.hlsli). Keep in step with Gusts.cs.
//
// It is one noise more, of the same field: whatever asks for the gust at a place gets all three sizes. It is laid out from the camera and not from the middle of the world, because it is drawn
// out along the wind and slowly changes as it goes, and neither can be had from a place in the moving air alone. Gusts.Update carries `from` along with the camera's steps and the wind, so the
// pockets themselves stay where they are in the air. The same over a place at every height: grass, splashes and the drops over them are in one pocket.

// The sum of WsGustNoise, to the last bit, with the multiplications that its eight corners have in common done once.
float WsGustFast(float3 p, uint period)
{
    float3 c = floor(p), f = p - c;
    f = f * f * (3.0 - 2.0 * f);
    uint3 low = asuint((int3)c) & (period - 1u), high = (low + 1u) & (period - 1u);
    uint2 x = uint2(low.x, high.x) * 374761393u, y = uint2(low.y, high.y) * 668265263u, z = uint2(low.z, high.z) * 2246822519u;
    uint4 xy = uint4(x.x + y.x, x.y + y.x, x.x + y.y, x.y + y.y), near = xy + z.x, far = xy + z.y;
    near = (near ^ (near >> 13)) * 1274126177u;
    far = (far ^ (far >> 13)) * 1274126177u;
    float4 a = ((near ^ (near >> 16)) & 0xFFFF) / 65535.0, b = ((far ^ (far >> 16)) & 0xFFFF) / 65535.0;
    return lerp(lerp(lerp(a.x, a.y, f.x), lerp(a.z, a.w, f.x), f.y), lerp(lerp(b.x, b.y, f.x), lerp(b.z, b.w, f.x), f.y), f.z);
}

// The small pockets' own noise, 0 to 1, at a place `d` from the camera: cells of 8 m across the wind and 13 m along it.
float WsGustPocket(float3 d, float3 from, float3 along, float3 upward)
{
    float ahead = dot(d, along);
    return WsGustFast((from + d - upward * dot(d, upward) + ahead * (0.4 * upward - 0.55 * along)) / 8.0, 512u);
}

// The two larger sizes' signal with the pockets on it: stronger in a gust than in a lull. The larger ones give way a little, so that the wind and the rain are as strong on the mean as without.
float WsGustRide(float signal, float pocket, float ride)
{
    float small = clamp((pocket - 0.5) * 3.2, -1.0, 1.0);
    return clamp((1.0 - 0.93 * ride * ride * ride) * signal + ride * (1.0 + signal) * small + 0.017 * ride, -1.0, 1.0);
}

#ifdef SMALL_GUSTS
// For the sky's own shaders, which have the constants. (The names of Gusts.hlsli stand for these from here on.)
static float wsPocket = 0.5;        // the pockets' noise where the gust was last asked for: the billows of blown snow and dust are made of it too

// `fine`: how much of the small size is asked for, 1 all of it, 0 its mean (what is asked for over a wider place than a pocket).
float WsGustAll(float3 p, float gain, float fine)
{
    float broad = WsGustFast(p / 128.0, 32u), middling = WsGustFast(p / 32.0, 128u);
    float field = 0.6 * broad + 0.4 * middling + 0.8 * max(gain, 0.0) * (middling - broad);
    float signal = clamp((field - 0.5) * 3.0, -1.0, 1.0);
    [branch] if (gustSmall.w > 0.0 && fine > 0.004)
    {
        wsPocket = WsGustPocket(p - herePos.xyz + gusty.xyz, gustSmall.xyz, gustAlong.xyz, gustUp.xyz);
        signal = lerp(signal, WsGustRide(signal, wsPocket, gustSmall.w), fine);
    }
    return signal;
}
// The two larger sizes alone, by the very sums of Gusts.hlsli, and the small one put on a signal that is known: for the rain in the air, which asks at several places in a step.
float WsGustLarge(float3 p) { return WsGustSignal(p); }
float WsGustPut(float signal, float3 p, float fine)
{
    return lerp(signal, WsGustRide(signal, WsGustPocket(p - herePos.xyz + gusty.xyz, gustSmall.xyz, gustAlong.xyz, gustUp.xyz), gustSmall.w), fine);
}
float WsGustAll(float3 p, float gain) { return WsGustAll(p, gain, 1.0); }
float WsGustAll(float3 p) { return WsGustAll(p, 0.0, 1.0); }
float WsWindAll(float3 p, float strength) { return max(1.0 + strength * WsGustAll(p), 0.1); }

#define WsGustNoise WsGustFast
#define WsGustSignal WsGustAll
#define WsWindScale WsWindAll
#endif
