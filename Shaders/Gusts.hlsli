// Wind in the moving 4096 m repeat. Keep the hash, interpolation and
// signal in sync with Gusts.cs. Each noise period is a power of two.
float WsGustHash(float3 c, uint period)
{
    uint3 u = asuint((int3)c) & (period - 1u);
    uint h = u.x * 374761393u + u.y * 668265263u + u.z * 2246822519u;
    h = (h ^ (h >> 13)) * 1274126177u;
    return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
}

float WsGustNoise(float3 p, uint period)
{
    float3 c = floor(p), f = p - c;
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(WsGustHash(c, period), WsGustHash(c + float3(1, 0, 0), period), f.x);
    float b = lerp(WsGustHash(c + float3(0, 1, 0), period), WsGustHash(c + float3(1, 1, 0), period), f.x);
    float d = lerp(WsGustHash(c + float3(0, 0, 1), period), WsGustHash(c + float3(1, 0, 1), period), f.x);
    float e = lerp(WsGustHash(c + float3(0, 1, 1), period), WsGustHash(c + float3(1, 1, 1), period), f.x);
    return lerp(lerp(a, b, f.y), lerp(d, e, f.y), f.z);
}

float WsGustSignal(float3 p, float gain)
{
    float broad = WsGustNoise(p / 128.0, 32u), fine = WsGustNoise(p / 32.0, 128u);
    float field = 0.6 * broad + 0.4 * fine + 0.8 * max(gain, 0.0) * (fine - broad);
    return clamp((field - 0.5) * 3.0, -1.0, 1.0);
}

float WsGustSignal(float3 p) { return WsGustSignal(p, 0.0); }

float WsWindScale(float3 p, float strength)
{
    return max(1.0 + strength * WsGustSignal(p), 0.1);
}
