// The new weather's answers for the rain under the cloud, in place of the old ones of the same names (Sky.cs, NEW_WEATHER).
// They stand after Trails and its statics in the sky's text, which they use.

// How hard it is raining out of the cloud that the drops at a place set out from: see the old one for what each is.
float RainSetsOut(float3 rel, float t, out float3 from, out float fallen, out float dries, out float snow)
{
    from = rel;
    fallen = 0.0;
    dries = 0.0;
    snow = 0.0;
    rainRamp = 1.0;
    rainAbove = 0.0;
    Spot s = SpotOf(rel);
    [branch] if (!s.on || s.height > more.x + sunGives.w + planet.w - nestG.x)
        return 0.0;
    float2 uv = 0.5 + 0.5 * s.m / s.half;
    float2 sheet = CloudFloor.SampleLevel(Smooth, float3(uv, s.level * 4.0), 0).xy;
    float base = sheet.x + nestH.y;      // over the low ground
    fallen = base - s.height;
    if (fallen <= 0.0)
    {
        if (!rainNearToo)
            return 0.0;
        // (Up in the cloud there falls what has formed over the place: all of it at the base, nothing at the top of the sheet. Mountains stand in the cloud, and have their snow there.)
        rainRamp = saturate(1.0 + fallen / max(0.12 * nestH.x, sheet.y));
        if (rainRamp <= 0.0)
            return 0.0;
        rainAbove = -fallen;
        fallen = 0.0;
    }

    float4 air = CloudFloor.SampleLevel(Smooth, float3(uv, s.level * 4.0 + 1.0), 0), dry = CloudFloor.SampleLevel(Smooth, float3(uv, s.level * 4.0 + 3.0), 0);
    float3 wind = nestE[(uint)s.level].xyz * air.x + nestN[(uint)s.level].xyz * air.y;
    snow = dry.y;
    float slower = 8.0 / lerp(8.0, max(trust2.w, 0.3), snow);
    from = rel + wind * (Trails(fallen, base - dry.z) * slower);
    dries = saturate((dry.x - 0.35) / 0.65);
    return Rains(from, snow);
}

// How much of the light from all round reaches the air at a place under the cloud: by how full the sky over it is. `cover` is not used.
float UnderCloud(float3 rel, float cover)
{
    float r = length(rel), over = (r - nestG.x - nestH.y) / max(0.3 * nestH.x, 1.0);
    return 1.0 - 0.85 * trust2.y * saturate((SkyFilled(rel / r) - 0.3) / 0.5) * saturate(1.0 - over);
}

// How far below the cloud base over it a place is, metres (under nought: it is above the base).
float UnderBase(float3 rel)
{
    return FloorAt(rel, 0.0).x + nestH.y - (length(rel) - nestG.x);
}
