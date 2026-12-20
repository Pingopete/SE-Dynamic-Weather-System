// Working out the pictures of the sunlight that comes down through the cloud to far ground (CloudShade.cs keeps them,
// CloudShadeRead.hlsl reads them). Built from the sky's own text with this put after it, so that changing this does not
// build the sky's shaders again: Cloud, ClearAhead, MeetsFrom and Passes are the sky's.
//
// One place of a picture is a place on the planet at the radius the light is taken at, under all cloud. From there the
// sun's line goes up through the weather, and the cloud along it is added up as ShadeAt adds it up, by asking Cloud: the
// same cloud as is drawn, so that shadow and cloud agree. Where the map of what can be passed over says there is nothing,
// the line goes on to where there may be; where a look finds clear air or solid cloud for some way round it, the line goes
// that far in one step. The high sheet is walked by itself, in a few long stretches that each ask what all of it meets.

cbuffer CloudShadeWork : register(b9)
{
    float4 workE;       // the picture's east, a way in the world; w: half its width, metres
    float4 workN;       // its north; w: how wide one of its places is, metres
    float4 workC;       // its middle, a way out from the planet's middle; w: the radius the light is taken at, metres from the planet's middle
    float4 workD;       // x, y: how far the wind has carried it, metres east and north; z: the radius its places are measured at; w: places a side
    float4 workS;       // x: the shortest step through low cloud, metres; y: the longest; z: the most looks at low cloud; w: looks at the high sheet
    float4 workSun;     // xyz: one direction for all rows of this picture
};

float PSShadeMap(VOut i) : SV_Target
{
    float2 m = (i.pos.xy / workD.w * 2.0 - 1.0) * workE.w;
    float2 e = (m + workD.xy) / workD.z;
    float3 w = normalize(workC.xyz * sqrt(saturate(1.0 - dot(e, e))) + workE.xyz * e.x + workN.xyz * e.y);
    float high = dot(w, workSun.xyz);
    [branch] if (high < 0.02)
        return 1.0;

    float3 rel = w * workC.w;
    float leaves = MeetsFrom(rel + planet.xyz, workSun.xyz, planet.w + more.x + sunGives.w).y;
    float sum = 0.0;

    // The low cloud.
    AskLow = true;
    AskHigh = false;
    float t = 0.0, size = 2.0;
    // (Where the sun is low the line goes a long way through the cloud: so many more looks, up to four times as many. Else they
    // ran out halfway through, and the shadow at dusk came out a fifth too light. Longer steps in their place made it a third
    // too dark: a look is told how much of its stretch is in cloud only as far as the maps can tell, and a long one counted
    // all of a stretch that only clipped the side of a heap.)
    int most = (int)(workS.z * clamp(0.5 / high, 1.0, 4.0));
    int looks = 0;
    [loop] for (int k = 0; k < 512; k++)
    {
        if (t >= leaves || looks >= most)
            break;
        float3 q = rel + workSun.xyz * t;
        float within;
        float clear = ClearAhead(q, workSun.xyz, 0, size, within);
        [branch] if (!MayLow)
        {
            t += max(clear, 1.0);
            continue;
        }

        // (Each look stands for a stretch of the line: no more than an eighth of the way it has to go through the cloud of these
        // blocks, so that a small cloud is not stepped over.)
        float stride = clamp(within / 8.0, workS.x, workS.y);
        float3 c = q + workSun.xyz * (0.5 * stride), pc = c + planet.xyz;
        LookWide = stride;
        LookRise = stride * high;
        LookWay = workSun.xyz * stride;
        float h, rainy, open;
        float d = Cloud(pc, true, length(pc), h, rainy, open);
        float takes = 1.0 + 1.2 * rainy;
        sum += d * takes * stride;
        looks++;
        // (Clear for some way round the look: on to there. Not so inside: how far a place is inside the cloud is measured across, at
        // its height, and a line towards a high sun leaves a heap through its top long before it has gone that far.)
        t += d <= 0.0 ? 0.5 * stride + max(CloudFree, 0.5 * stride) : stride;
    }

    // The high sheet and the anvils: where the map says the line goes through them, a few long stretches.
    AskLow = false;
    AskHigh = true;
    t = 0.0;
    size = 2.0;
    [loop] for (int n = 0; n < 8; n++)
    {
        if (t >= leaves)
            break;
        float3 q = rel + workSun.xyz * t;
        float within;
        float clear = ClearAhead(q, workSun.xyz, 1, size, within);
        [branch] if (!MayHigh)
        {
            t += max(clear, 1.0);
            continue;
        }

        float through = clamp(min(within, leaves - t), 1.0, 1e5), stride = through / workS.w;
        [loop] for (int j = 0; j < (int)workS.w; j++)
        {
            float3 c = q + workSun.xyz * (stride * (j + 0.5)), pc = c + planet.xyz;
            LookWide = stride;
            LookRise = stride * high;
            LookWay = workSun.xyz * stride;
            float h, rainy, open;
            sum += Cloud(pc, true, length(pc), h, rainy, open) * stride;
        }

        t += through;
    }

    AskLow = true;
    AskHigh = true;
    LookWide = 0.0;
    LookRise = 0.0;
    LookWay = 0.0;
    return Passes(sum * 0.008 * ground.w * saturate(high * 8.0));
}
