// What cloud and hills leave of the light of a planet or a moon in the night sky, for the shadows it throws (MoonShadow.cs, SkyMoon.cs).
// Stands after the sky's text (as Borders.hlsl does), and is run with the moon in the sun's place in the constants (sun.xyz): so what is
// asked here is asked in the same words as for the sun. The light volume and the pictures of the light on far ground are the sun's, and
// are not read.
//
// It changes slowly, so each frame works out a quarter of its small picture, one in four of its squares of eight by eight (the card works on many pixels at once and all
// of them wait for the slowest: every fourth pixel for itself would save next to nothing), and has the rest from the last one: from where
// the same place on the ground was in it, if what was seen there was as far off as this. What has just come into view or from behind something is worked out at once,
// and nothing is handed on for more than a few frames, whatever the camera does.

cbuffer MoonCloudWas : register(b3)
{
    float4 cloudWasRight, cloudWasUp, cloudWasBack; // the camera's axes in the last picture; the first two's w: how far it opened that way
    float4 cloudWent;                               // xyz: how far the camera has gone since, metres; w: 1 if the last picture can be gone by
    float4 cloudTurn;                               // x: which of the four squares of eight by eight in a block of two by two is worked out in this frame; y: for how many frames one is handed on at the most
};
Texture2D<float4> CloudWas : register(t120);        // the last picture

// On a small picture, joined by PSMoonTile and laid by PSMoonLay: r what the cloud lets through, g what the hills do, b how far off it is along the camera's own way, in 16 m
// (0 in all where nothing is drawn), a how many frames ago it was worked out.
float4 PSMoonCloud(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float drawn = Depth.SampleLevel(Exact, i.uv, 0);
    // (Sky in the middle of the square: then whatever is drawn elsewhere in it. A rail or a mast against the sky had no cloud over it wherever the middles of the squares passed it by,
    // and stood there in dashes of full moonlight.)
    [branch] if (drawn <= 0.0)
    {
        float2 one = 0.25 * shift.zw;
        float4 any = max(max(Depth.GatherRed(Exact, i.uv - one), Depth.GatherRed(Exact, i.uv + one)), max(Depth.GatherRed(Exact, i.uv + float2(one.x, -one.y)), Depth.GatherRed(Exact, i.uv + float2(-one.x, one.y))));
        drawn = max(max(any.x, any.y), max(any.z, any.w));
    }

    float deep = drawn > 0.0 ? abs(lens.w / (drawn + lens.z)) : 0.0, off = deep * stretch;
    int2 pixel = int2(i.pos.xy);
    float2 passes = 0.0;        // what the cloud lets through, and the hills
    float age = -1.0;           // (under 0: it is to be worked out)
    [branch] if (drawn > 0.0 && cloudWent.w > 0.5 && ((pixel.x >> 3) & 1) + 2 * ((pixel.y >> 3) & 1) != (int)cloudTurn.x)
    {
        float3 then = dir * off + cloudWent.xyz;
        float ahead = -dot(then, cloudWasBack.xyz);
        [branch] if (ahead > 0.05)
        {
            float2 at = 0.5 + 0.5 * float2(dot(then, cloudWasRight.xyz) / (ahead * cloudWasRight.w), -dot(then, cloudWasUp.xyz) / (ahead * cloudWasUp.w));
            [branch] if (all(at == saturate(at)))
            {
                float4 had = CloudWas.SampleLevel(Exact, at, 0);
                [branch] if (had.b > 0.0 && had.a < cloudTurn.y && abs(had.b * 16.0 - ahead) < 0.3 + 0.03 * ahead)
                {
                    // (Between the four round about, where they all lie as far off: taken from the nearest alone, each step of a turning view put it up to half a pixel out of place,
                    // and the edges of the cloud's shadow trembled.)
                    float4 four = abs(CloudWas.GatherBlue(Exact, at) * 16.0 - ahead);
                    if (max(max(four.x, four.y), max(four.z, four.w)) < 0.3 + 0.03 * ahead)
                        had.rg = CloudWas.SampleLevel(Smooth, at, 0).rg;
                    passes = had.rg;
                    age = had.a + 1.0;
                }
            }
        }
    }

    [branch] if (drawn > 0.0 && age < 0.0)
    {
        float3 p = Stood(dir, off) * off;
        // (Each pixel of a block of two by two looks at its own places along the line, and the four are joined: PSShade says why.)
        float along = (pixel.x & 1) != 0 ? ((pixel.y & 1) != 0 ? 0.375 : 0.625) : ((pixel.y & 1) != 0 ? 0.875 : 0.125);
        // (Sixteen looks, where the sun's shadow takes ten near by and reads the rest from its pictures: with eight, a moon 12 degrees up had 0.72 of its
        // light come through where the cloud looked at closely lets 0.56 through; with sixteen 0.62.)
        passes.x = Passes(ShadeAt(p, 16, true, along));
        passes.y = 1.0;
        [branch] if (shift.x > 0.5)
            passes.y -= Ridge(p, 6);
    }

    // The four of a block that are worked out together are joined here already, where they all lie about as far off. (Left to PSMoonTile, it was even only while the camera stood:
    // carried on by a turning view, each one's own looks came to lie beside others than before, and the soft edges of the cloud's shadow went grainy.)
    float2 way = float2((pixel.x & 1) != 0 ? -0.5 : 0.5, (pixel.y & 1) != 0 ? -0.5 : 0.5);
    float4 sum = float4(passes, deep, age < 0.0 && drawn > 0.0 ? 1.0 : 0.0);
    sum += way.x * ddx_fine(sum);
    sum += way.y * ddy_fine(sum);
    float apart = abs(sum.z - deep);
    apart += abs(ddx_fine(apart)) + abs(ddy_fine(apart));
    if (sum.w > 0.99 && apart < 0.3 + 0.03 * deep)
        passes = sum.xy;
    return drawn > 0.0 ? float4(passes, deep / 16.0, max(age, 0.0)) : 0.0;
}
