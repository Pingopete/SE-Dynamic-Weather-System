// The cloud's shadow on far ground, read from pictures of its own (CloudShade.cs keeps them, CloudShade.hlsl works them out).
// Sky.cs puts this into its shaders' text, before PSShade, where the new weather is on.
//
// Far from the camera the light volume's cells are wider than a small cloud, and the shadow read from them was a grey smear
// with streaks in it. So for each of the cloud maps' squares but the innermost there is a picture, as many places across as
// the maps, of how much sunlight comes down through the cloud at each place: taken along the sun's line through the same cloud
// that is drawn. Each picture is laid on the planet at a radius under all cloud, and a place on the ground is read where its
// line to the sun crosses that radius. The pictures go with the wind between one renewal and the next, as the cloud does.

#define ShadeMaps 4
static const float ShadeEases = 0.70;       // (from this share of a picture's half width the next wider one takes over, round as the cloud maps' squares do: CloudShape.hlsl, NestEnds)
cbuffer CloudShadeRead : register(b8)
{
    float4 shadeE[ShadeMaps];   // each picture's east, a way in the world; w: half its width, metres (0: there is none to read)
    float4 shadeN[ShadeMaps];   // its north; w: how wide one of its places is, metres
    float4 shadeC[ShadeMaps];   // its middle, a way out from the planet's middle; w: the radius the light was taken at, metres from the planet's middle
    float4 shadeD[ShadeMaps];   // x, y: how far the wind has carried it since it was laid out, metres east and north; z: the radius its places are measured at; w: how many smaller copies it has, less one
    float4 shadeK;              // x, y: from how far and out to how far from under the camera (metres along the ground) it takes over from the light volume; z: 1 if there is anything to read; w free
};

Texture2DArray<float> ShadeMap : register(t67);

// How much of the sun's light reaches the ground at a place (p: from the camera, where it stands), 0 to 1, from the finest of the
// pictures that has the place. `wide`: how wide a pixel of the asker's is on the ground there, metres: a picture is read in its
// smaller copy that is about as wide, so that a far place is the mean over its pixel and does not shimmer. `weight`: how much of
// the answer is to be taken from here, 0 to 1 (0 where none of the pictures has the place, and near the camera, where the light
// volume's cells are fine enough and the pictures are not renewed as often).
float ShadeFar(float3 p, float wide, out float weight)
{
    weight = 0.0;
    [branch] if (shadeK.z < 0.5)
        return 1.0;
    float3 rel = p - planet.xyz;
    float r = length(rel);
    float3 up = rel / r;
    float high = dot(up, sun.xyz);
    // (Where the sun is all but down there is no shadow, as ShadeAt has it.)
    [branch] if (high < 0.02)
    {
        weight = 1.0;
        return 1.0;
    }

    float away = acos(saturate(dot(up, nestC[0].xyz))) * nestG.x;
    float far = smoothstep(shadeK.x, shadeK.y, away);
    [branch] if (far <= 0.0)
        return 1.0;

    float sum = 0.0, got = 0.0;
    [unroll] for (int k = 0; k < ShadeMaps; k++)
    {
        [branch] if (shadeE[k].w > 0.0 && got < 0.999)
        {
            // (Down the sun's line to the radius the light was taken at; or back down it, for ground that stands over that.)
            float key = shadeC[k].w;
            float3 q = rel;
            if (r < key)
                q += sun.xyz * MeetsFrom(p, sun.xyz, key).y;
            else
            {
                float2 back = MeetsFrom(p, -sun.xyz, key);
                if (back.x > 0.0 && back.y >= back.x)
                    q -= sun.xyz * back.x;
            }

            float3 w = normalize(q);
            float half1 = shadeE[k].w;
            float2 m = float2(dot(w, shadeE[k].xyz), dot(w, shadeN[k].xyz)) * shadeD[k].z - shadeD[k].xy;
            // (Round, and over a wide belt: with straight sides and over the last tenth alone the line between two pictures could be seen on the ground as a square round the camera.)
            // (Not the widest: there is none after it, and it is read to its edge as it lies.)
            bool last = k == ShadeMaps - 1;
            float edge = (last ? max(abs(m.x), abs(m.y)) : length(m)) / half1;
            float here = dot(w, shadeC[k].xyz) > 0.0 ? 1.0 - smoothstep(last ? 0.84 : ShadeEases, NestEnds, edge) : 0.0;
            [branch] if (here > 0.0)
            {
                float lod = clamp(log2(max(wide / shadeN[k].w, 1.0)), 0.0, shadeD[k].w);
                float take = here * (1.0 - got), one = ShadeMap.SampleLevel(Smooth, float3(0.5 + 0.5 * m / half1, k), lod);
                // (The light was taken where the line crosses that radius, nearer the sun than the place. Where the sun is low the
                // shadow fades out by the height of the sun at the place itself, as ShadeAt has it, and not at the picture's.)
                float fade = saturate(high * 8.0) / max(saturate(dot(w, sun.xyz) * 8.0), 0.01);
                [branch] if (fade < 0.999)
                    one = Passes(Thickness(one) * fade);
                sum += take * one;
                got += take;
            }
        }
    }

    weight = far * got;
    return got > 0.0 ? sum / got : 1.0;
}
