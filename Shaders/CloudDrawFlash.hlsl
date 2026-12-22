// Lightning on the cloud at one pixel, in the drawing's shader for frames with a flash in them (StruckText, CloudDrawFlash.cs: the same PSDraw, with what stands between #ifdef NEAR_STRUCK and #endif).
//
// The cloud of a line is drawn by two: near cloud by the near rays, far cloud by the planet's map, whose photographs are kept for seconds and so can have no flash in them. The near rays used to work the
// flash out for their own share, and the map's cloud had none: a storm was lit where the near rays had it, in squares as wide as the map's leaves, and dark beside it; and what the rays did light was
// cut into squares as wide as the cloud, dark at night, had asked for. So neither has any now. The flash is put on here, on the finished cloud of the pixel, by where each part of it stands and
// how much of it is seen, whoever drew it.
//
// At every pixel by itself that cost 0.7 ms at 4K. The light goes softly from place to place and only the cloud's outlines are sharp, so it is worked out for 480 x 270 places of the picture (CSStruck), in
// each for three distances at which there is cloud round about, and a pixel only looks up how far off its own cloud is among them.
#include "CloudDrawFlashBox.hlsl"
#include "CloudDrawFlashMean.hlsl"

Texture3D<float> FlashBox : register(t106);
Texture3D<float2> FlashMean : register(t107);
Texture2D<float4> FlashNear : register(t108);       // the light of the flash on the nearest cloud round about; and how far off that is, km
Texture2D<float4> FlashMid : register(t109);        // the same for the cloud that is nearest to the flash
Texture2D<float4> FlashFar : register(t110);        // and for the furthest
Texture2D<float4> FlashGlow : register(t111);       // how bright the air before each of the three glows (all three colours added up)
static const float2 FlashLitMany = float2(480.0, 270.0);

// The light of the flashes on cloud at p (from the camera): FlashLit (Sky.cs) with the cloud in the way read from the box.
float3 StruckLit(float3 p)
{
    float3 sum = 0.0;
    [unroll] for (int f = 0; f < 2; f++)
    {
        [branch] if (flashAt[f].w > 0.0)
        {
            float3 d = p - FlashNearest(f, p);
            float far2 = dot(d, d), reach = FlashReach(far2);
            [branch] if (reach > 0.0)
            {
                float3 east, north, upward, m = p - flashAt[f].xyz;
                FlashBoxWays(f, east, north, upward);
                float3 at = saturate(FlashBoxPlace(float3(dot(m, east), dot(m, north), dot(m, upward))) * 0.5 + 0.5);
                at.z = (clamp(at.z * FlashBoxMany.z, 0.5, FlashBoxMany.z - 0.5) + f * FlashBoxMany.z) / (2.0 * FlashBoxMany.z);
                float thick = FlashBox.SampleLevel(Smooth, at, 0) * 0.001 * sqrt(far2);
                // (Cloud throws light about and takes next to none of it: all of it comes out of the storm at last, most of it where the way is short. So it falls off fast at first and slowly after that: three fifths after
                // three hundred metres of thick cloud, two fifths after a kilometre, a fifth after four. By FlashLit's three exponentials a storm stayed dark round a flash in its middle.)
                sum += flashHue[f].rgb * (flashAt[f].w * reach * rsqrt(1.0 + 0.25 * thick));
            }
        }
    }

    // (2.4: the walk's 3 times the 0.8 that a place in open cloud came to between the hollows and the crowns.)
    return sum * (2.4 * ground.y * max(sunGives.r, max(sunGives.g, sunGives.b)));
}

// Whether the line comes so near to a flash that anything on it can be lit.
bool StruckComesBy(float3 dir)
{
    bool by = false;
    [unroll] for (int f = 0; f < 2; f++)
    {
        float3 a = flashAt[f].xyz, off = a - dir * max(dot(a, dir), 0.0);
        by = by || flashAt[f].w > 0.0 && length(off) < 12800.0 + (flashTo[f].w >= 0.0 ? length(flashTo[f].xyz - a) : 0.0);
    }
    return by;
}

// The shape of the cloud under the flash, about 1: a hollow has less light than what is round about it, whatever the light is. The walk knows how open each place of the cloud is and its own light
// has that in it; here it is had back from that light, held against the light of the cloud round about that is as far off (CloudDrawFlashShape.hlsl). (Held against four places a few pixels off it drew
// a dark line beside every outline.)
float StruckShape(float2 uv, float3 own, float hides, float t)
{
    float2 round = FlashMean.SampleLevel(Smooth, float3(uv, FlashMeanDeep(t) / FlashMeanMany.z), 0);
    // (Its own light counts besides, so that where little round about is as far off there is little shape to be had, and no step where the last of it ends.)
    float here = dot(own, OneWeigh) / max(hides, 1e-4), there = (round.x + 0.1 * here) / (round.y + 0.1);
    return there > 0.0 && isfinite(here) ? clamp(here / there, 0.4, 1.5) : 1.0;
}

// The flash's light on cloud so far off along a line, through the air before it; and that air's own glow.
float3 StruckAt(float3 dir, float2 uv, float t, out float glows)
{
    float2 airs = Meets(dir, AirTop());
    float3 light, shows = 1.0, glow = 0.0;
    [branch] if (airs.y >= airs.x && airs.y > 0.0)
        AirTo(uv, max(airs.x, 0.0), airs.y - max(airs.x, 0.0), min(t, airs.y), light, shows, glow);
    glows = dot(glow, 1.0);
    return StruckLit(Stood(dir, t) * t) * shows;
}

// How far off a line comes nearest to a flash (to the one it comes nearest to, if there are two).
float StruckNearest(float3 dir)
{
    float best = 1e9, at = 0.0;
    [unroll] for (int f = 0; f < 2; f++)
    {
        float t = max(dot(FlashNearest(f, dir * max(dot(flashAt[f].xyz, dir), 0.0)), dir), 0.0), off = length(FlashNearest(f, dir * t) - dir * t);
        [flatten] if (flashAt[f].w > 0.0 && off < best)
        {
            best = off;
            at = t;
        }
    }
    return at;
}

[numthreads(8, 8, 1)]
void CSStruck(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)FlashLitMany))
        return;
    float2 uv = (float2(id.xy) + 0.5) / FlashLitMany, wide = oneSize.xy / FlashLitMany;
    float stretch;
    float3 dir = Line(uv, stretch);
    float4 a = 0.0, m = 0.0, b = 0.0;
    float3 glows = 0.0;
    [branch] if (StruckComesBy(dir))
    {
        // Where there is cloud round about: each of the near rays' two bodies and the map's, as far as the middles of the places beside this one, so that what a pixel reads between four places has its own cloud in all
        // of them. (Real cloud alone counts, never the mean of two: that stands in the clear air between them, by the flash itself, and drew a bright line round every cloud before a lit one.)
        float by = StruckNearest(dir), nearest = 1e9, furthest = 0.0, mid = 0.0, miss = 1e9;
        [loop] for (int ring = 0; ring < 2 && furthest <= 0.0; ring++)
            [loop] for (int n = 0; n < 9; n++)
            {
                float2 pos = clamp(uv * oneSize.xy + (float2(n % 3, n / 3) - 1.0) * wide * (ring == 0 ? 1.0 : 0.5), 0.5, oneSize.xy - 0.5);
                float2 at = ((pos + oneGrid.xy) / oneLast.z + 0.5) / oneLast.xy;
                float4 whole = OneA.GatherAlpha(Exact, at), first = min(OneC.GatherAlpha(Exact, at), whole), rest = whole - first;
                float4 where1 = OneB.GatherGreen(Exact, at) / max(first, 1e-4), where2 = OneB.GatherAlpha(Exact, at) / max(rest, 1e-4), far = 0.0, where3 = 0.0;
                [branch] if (cutUse.z > 0.5)
                {
                    far = FarLight.GatherAlpha(Exact, pos * oneSize.zw);
                    where3 = FarDistance.GatherGreen(Exact, pos * oneSize.zw) * 1000.0 / max(far, 1e-4);
                }

                float4 near1 = first > 0.002 && where1 > 0.0 ? where1 : 1e9, near2 = rest > 0.002 && where2 > 0.0 ? where2 : 1e9, near3 = far > 0.002 && where3 > 0.0 ? where3 : 1e9;
                nearest = min(nearest, min(OneLeast(near1), min(OneLeast(near2), OneLeast(near3))));
                [unroll] for (int k = 0; k < 3; k++)
                {
                    float4 ats = k == 0 ? near1 : k == 1 ? near2 : near3;
                    // (Four that are not alike stand on an outline, and what is between their least and most may be the mean of two clouds: not for the middle one.)
                    float4 there = ats < 1e8;
                    float most = OneMost(ats * there);
                    bool alike = most < OneLeast(ats) * 1.04 + 50.0;
                    furthest = max(furthest, most);
                    [unroll] for (int j = 0; j < 4; j++)
                        [flatten] if (alike && ats[j] < 1e8)
                        {
                            if (abs(ats[j] - by) < miss)
                            {
                                miss = abs(ats[j] - by);
                                mid = ats[j];
                            }
                        }
                }
            }

        [branch] if (furthest > 0.0)
        {
            b = float4(StruckAt(dir, uv, furthest, glows.z), furthest * 0.001);
            a = m = b;
            glows = glows.z;
            [branch] if (nearest < furthest * 0.99)
            {
                a = float4(StruckAt(dir, uv, nearest, glows.x), nearest * 0.001);
                m = mid <= nearest ? a : b;
                glows.y = mid <= nearest ? glows.x : glows.z;
                [branch] if (mid > nearest && mid < furthest)
                    m = float4(StruckAt(dir, uv, mid, glows.y), mid * 0.001);
            }
        }
    }

    OneToA[id.xy] = a;
    OneToB[id.xy] = m;
    OneToC[id.xy] = b;
    OneToD[id.xy] = float4(glows, 0.0);
}

// `own`: the cloud's own light here. `lit`: the flash's light in all the air of the line as far as what is solid. Handed back: that light as far as it is seen past the cloud, and the light on the cloud, `showCloud` of which is seen past the rain.
float3 Struck(float2 pos, float2 uv, float cloudAt, float hidden, float3 own, float showCloud, float3 lit)
{
    [branch] if (hidden <= 0.0005)
        return lit;
    float at = cloudAt * 0.001;
    float4 a = FlashNear.SampleLevel(Smooth, uv, 0), m = FlashMid.SampleLevel(Smooth, uv, 0), b = FlashFar.SampleLevel(Smooth, uv, 0), glows = FlashGlow.SampleLevel(Smooth, uv, 0);
    // (What is nearly as far off as one of them is that one: or the dark cloud round a bright one had a little of its light, as far as the places of the three pictures reach.)
    float4 one = at < m.w ? float4(a.rgb, glows.x) : float4(m.rgb, glows.y), two = at < m.w ? float4(m.rgb, glows.y) : float4(b.rgb, glows.z);
    float2 ends = at < m.w ? float2(a.w, m.w) : float2(m.w, b.w);
    float4 on = lerp(one, two, saturate((at - ends.x) / max(ends.y - ends.x, 1e-3) * 1.3 - 0.15));
    [branch] if (dot(on.rgb, 1.0) > 0.0)
        on.rgb *= StruckShape(uv, own, hidden, cloudAt);
    // (The last breath of a cloud, too thin to be found for the pictures, has no light in them: it goes out softly, or it ended in steps as wide as their places.)
    hidden *= saturate(hidden * 40.0 - 0.2);
    // The air's own glow: what is in front of the cloud, and what is beyond it as far as it is seen past the cloud.
    return lit * lerp(1.0, saturate(on.a / max(dot(lit, 1.0), 1e-9)), hidden) + on.rgb * (hidden * showCloud);
}
