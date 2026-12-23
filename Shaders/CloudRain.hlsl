// The new weather's answers for the rain under the cloud, in place of the old ones of the same names (Sky.cs, NEW_WEATHER).
// They stand after Trails and its statics in the sky's text, which they use.

// How hard it is raining out of the cloud that the drops at a place set out from: see the old one for what each is.
float RainSetsOut(float3 rel, float t, out float3 from, out float fallen, out float dries, out float snow, out float3 landing)
{
    from = landing = rel;
    fallen = 0.0;
    dries = 0.0;
    snow = 0.0;
    rainRamp = 1.0;
    rainAbove = 0.0;
    Spot s = SpotOf(rel);
    [branch] if (!s.on || s.height > more.x + sunGives.w + planet.w - nestG.x)
        return 0.0;
    float2 sheet = FloorIn(s, 0.0).xy;
    float base = sheet.x + nestH.y;      // over the low ground
    fallen = base - s.height;
    if (fallen <= 0.0)
    {
        if (!rainNearToo)
            return 0.0;
        // (Up in the cloud there falls what has formed over the place: all of it at the base, nothing at the top of the cloud, towers and all: CellRule.BodyTop. Mountains stand in the cloud, and have their snow there.)
        float4 heights = 0.0;
        [branch] if (NewClouds)
            heights = CondHeights.SampleLevel(CondRound, ConditionPlace(s.w), 0.0) * 1000.0;
        rainRamp = saturate(1.0 + fallen / max(0.12 * nestH.x, max(sheet.y, 0.86 * (heights.y - heights.x))));
        if (rainRamp <= 0.0)
            return 0.0;
        rainAbove = -fallen;
        fallen = 0.0;
    }

    float4 dry = FloorIn(s, 3.0);
    float3 wind = WindAt(s);
    snow = dry.y;
    float slower = 8.0 / lerp(8.0, max(trust2.w, 0.3), snow);
    float depth = base - dry.z;
    from = rel + wind * (Trails(fallen, depth) * slower);
    // Project the whole curtain along its existing trajectory onto the ground.
    // At ground level the two wind offsets cancel, so drops and surface gusts agree.
    landing = from - wind * (Trails(max(depth, 0.0), depth) * slower)
        + normalize(rel) * (dry.z - s.height);
    dries = saturate((dry.x - 0.35) / 0.65);
    return Rains(from, snow);
}

// The base in metres over the volume floor at the same coarse level as SkyFilled.
float WideBase(float3 way)
{
    return CondHeights.SampleLevel(CondRound, ConditionPlace(way), 1.0).x * 1000.0 - nestH.y;
}

// How much of the light from all round reaches the air at a place under the cloud: by how full the sky over it is. `cover` is not used.
float UnderCloud(float3 rel, float cover)
{
    float r = length(rel);
    float below = WS_CloudBelow(r - nestG.x - nestH.y, WideBase(rel / r), 0.3 * nestH.x);
    return 1.0 - 0.85 * trust2.y * saturate((SkyFilled(rel / r) - 0.3) / 0.5) * below;
}

// How far below the cloud base over it a place is, metres (under nought: it is above the base).
float UnderBase(float3 rel)
{
    return FloorAt(rel, 0.0).x + nestH.y - (length(rel) - nestG.x);
}
