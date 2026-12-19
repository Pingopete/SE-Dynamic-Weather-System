// The opaque pass needs the sun before any exposure or tint at the camera.
// Share the sky's table. A missing buffer leaves the game's existing sunlight intact.
cbuffer WS_SurfaceLight : register(b13)
{
    float4 wsWorldCentre; // planet centre relative to this eye, low radius
    float4 wsWorldSun;    // direction, air depth
    float4 wsWorldTab;
    float4 wsWorldTune;   // the record's two raises, twilight length, terrain lowering
    float4 wsWorldRaw;    // game light before camera tint, share of planet weather
};
Texture2DArray<float4> WS_SunTable : register(t120);
SamplerState WS_SunClamp : register(s13);

float3 WS_SurfaceSun(float3 position, float3 fallback)
{
    [branch] if (wsWorldRaw.w <= 0.0 || wsWorldCentre.w <= 0.0 || wsWorldSun.w <= 0.0)
        return fallback;

    // Another game pass may clear the texture slot without clearing our constants.
    uint wide, tall, layers;
    WS_SunTable.GetDimensions(wide, tall, layers);
    [branch] if (wide != (uint)wsWorldTab.x || tall != (uint)wsWorldTab.y || layers == 0)
        return fallback;

    float3 rel = position - wsWorldCentre.xyz;
    // Undo the game's distant ground lowering, exactly as Stood does for air and shadows.
    float down = wsWorldTune.w;
    [branch] if (down > 0.0 && dot(position, position) > 30000.0 * 30000.0)
    {
        float t = length(position);
        float3 upward = normalize(rel);
        rel += upward * (down * clamp((t - 30000.0) / (50000.0 - down * dot(position / t, upward)), 0.0, 0.8));
    }

    float3 tint = WS_RecordSun(rel, wsWorldSun.xyz, float2(wsWorldSun.w, wsWorldCentre.w),
        wsWorldTab, wsWorldTune.xy, wsWorldTune.z, WS_SunTable, WS_SunClamp);
    return wsWorldRaw.rgb * lerp(1.0, tint, wsWorldRaw.w);
}
