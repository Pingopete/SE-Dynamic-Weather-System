// The volume begins below the lowest cloud anywhere on the planet. The local
// base in PSLets.a and the receiver's height are both measured from that floor.
float WS_CloudBelow(float height, float baseHeight, float fadeDepth)
{
    return saturate(1.0 - (height - baseHeight) / max(fadeDepth, 1.0));
}

// Shared by the cloud walk and the game's opaque lighting. airSize = depth, low radius. lift = local and eye exposure.
float2 WS_RecordAtSun(float3 rel, float3 sunWay, float2 airSize, float4 tab)
{
    float r = length(rel);
    return float2(clamp((r - airSize.y) / airSize.x, 0.0, tab.z), dot(rel, sunWay) / max(r, 1e-4));
}

float3 WS_RecordRead(float2 at, int which, float4 tab, float2 lift, Texture2DArray<float4> table, SamplerState readSmooth)
{
    float a = asin(clamp(at.y, -1.0, 1.0)) * 0.63661977;
    float2 uv = (float2(0.5 + 0.5 * sign(a) * sqrt(abs(a)), sqrt(at.x / tab.z)) * (tab.xy - 1.0) + 0.5) / tab.xy;
    float4 kept = table.SampleLevel(readSmooth, float3(uv, which), 0);
    return kept.rgb * (exp2(kept.a * lift.x + lift.y) / 4096.0);
}

// The sun's light as it gets to a place: white from overhead, yellow, orange and red as it comes lower through more air, and then nothing.
//
// The table takes the world to be as wide as the Earth is for its air, whatever size the planet has (see SunAir): that is what gives the edge of night its
// colours, and near the ground it is right. But a moon would stand in the planet's shadow a good part of its way round by it, or in the sun where it is in
// the shadow. So from three depths of air up the sun is asked for by how low its light has really passed over this planet (as RatioOut in
// SkyBare.cs). The dusk is made longer inside the table, so the angle is made as much larger here. In the air itself the longer of the two dusks is taken; at
// the air's top, and out in space, the true shadow.
float3 WS_RecordSun(float3 rel, float3 sunWay, float2 airSize, float4 tab, float2 lift, float dusk, Texture2DArray<float4> table, SamplerState readSmooth)
{
    float r = length(rel), top = airSize.y + tab.z * airSize.x;
    [branch] if (r > top)
    {
        // (Over the table's top: the light as it is where its line comes into the air, if it does.)
        float b = dot(rel, sunWay), k = b * b - r * r + top * top;
        if (b >= 0.0 || k <= 0.0)
            return exp2(lift.y);
        rel += sunWay * (-b - sqrt(k));
        r = top;
    }

    float2 at = WS_RecordAtSun(rel, sunWay, airSize, tab);
    [branch] if (at.x > 3.0 && at.y < 0.0)
    {
        float lowest = (r * sqrt(saturate(1.0 - at.y * at.y)) - airSize.y) / airSize.x;
        float own = -sin(min(acos(saturate((tab.w + lowest) / (tab.w + at.x))) * max(dusk, 1.0), 1.5707963));
        own = lerp(max(own, at.y), own, smoothstep(8.0, 12.0, at.x));
        at.y = lerp(at.y, own, smoothstep(3.0, 4.6, at.x));
    }

    return WS_RecordRead(at, 0, tab, lift, table, readSmooth);
}
