// Lightning a long way off, and the flashes near by that have none of the two full lights (Lightning.Far.cs): some dozens at once. Put after the text of the drawing for frames with a flash
// (StruckText, CloudDrawFlash.cs), whose sums it uses; drawn by CloudDrawFar.cs over the finished sky, added to it, and only over the part of the picture that each flash's light can reach.
//
// What the two full lights have a box of places for (how much cloud lies between the flash and the place that is lit) is told here from the storm's own size: a flash is so far inside its cloud on this
// side and so far under its top. All else is as CloudDrawFlash.hlsl has it: the light goes by where the cloud of this pixel really stands, through the air before it, and over the cloud's own shape.
#include "CloudDrawFlashFarList.hlsl"

// The furthest from a flash that its cheap light goes, metres: there it is a hundredth of what it is close by, and it goes out softly on the way (on an even veil of cloud its edge was seen, as that of a disc). (As FarReach in CloudDrawFar.cs.)
static const float FarFlashReach = 6500.0;

// How much of what is so far off is seen through the rain in front of it.
// (Read as the drawing itself reads it, by how far off what is solid stands here: read plainly, the rain ran out toward every ridge and the lit cloud behind it shone through there as a dotted line.)
float FarFlashRain(float2 pos, float solid, float far)
{
    [branch] if (oneRain.x < 0.5)
        return 1.0;
    OneRained fall = FallAtPixel(pos, solid, false);
    float hides = fall.rain.a;
    [branch] if (hides < 0.002)
        return 1.0;
    return fall.at.g / hides < far ? saturate(1.0 - hides) : 1.0;
}

// The light on cloud at p (where it stands, from the camera) from flash n.
float3 FarFlashLit(uint n, float3 p)
{
    float3 a = farAt[n].xyz, ab = (farTo[n].w >= 0.0 ? farTo[n].xyz : a) - a, d = p - (a + ab * saturate(dot(p - a, ab) / max(dot(ab, ab), 1.0)));
    // (On a planet of ten kilometres, whose storms are a few hundred metres wide, one flash lit a third of the side in view.)
    float far2 = dot(d, d), as2 = far2 / (farSmall.x * farSmall.x), left = saturate(1.0 - as2 / (FarFlashReach * FarFlashReach));
    float3 upward = normalize(a - planet.xyz), m = p - a;
    float h = dot(m, upward), side = length(m - upward * h);
    // (How many times as far off as the edge of its cloud the place is, that way.)
    float out1 = length(float2(side / farBody[n].x, h / (h > 0.0 ? farBody[n].y : farBody[n].z)));
    float thick = 0.008 * FarFlashFilled * ground.w * sqrt(far2) / max(out1, 1.0);
    return farHue[n].rgb * (farAt[n].w * FlashReach(as2) * left * left * rsqrt(1.0 + 0.25 * thick));
}

// What there is of cloud at this pixel. The near rays': `near`, how much each of the four lines round the pixel counts here, times how much its first body of cloud hides and how much the rest behind that does; and
// how far off those are, metres. They are lit line by line, and the light is spread between them: a place half way between cloud close by and cloud far behind it is in neither, and lit as if there were cloud
// there it drew a bright line round every cloud with a flash a good way behind it. The map's: `far`, how much of it is seen, and how far off.
struct FarFlashCloud { float4 first, firstAt, rest, restAt; float far, farAt, hides, at; float3 own; };

FarFlashCloud FarFlashSees(float2 pos, float solid)
{
    FarFlashCloud o = (FarFlashCloud)0;
    bool firm = solid < 1e8;
    float2 corner = (pos + oneGrid.xy) / oneLast.z + 0.5, at = corner / oneLast.xy;
    float4 near = OneA.SampleLevel(Smooth, at, 0);
    [branch] if (near.a > 0.002)
    {
        float2 f = frac(corner - 0.5), mid = (floor(corner - 0.5) + 1.0) / oneLast.xy;
        float4 count = float4((1.0 - f.x) * f.y, f.x * f.y, f.x * (1.0 - f.y), (1.0 - f.x) * (1.0 - f.y));     // (as Gather gives them)
        float4 whole = OneA.GatherAlpha(Exact, mid), body = OneC.GatherAlpha(Exact, mid), rest = max(whole - body, 0.0);
        float4 bodyMid = OneB.GatherGreen(Exact, mid), restMid = OneB.GatherAlpha(Exact, mid);
        // (What is less than some thousandths may be only what the numbers of the pictures are rounded by, and then it stands nowhere.)
        o.first = count * body * step(0.004, body);
        o.firstAt = bodyMid / max(body, 0.0005);
        o.rest = count * rest * step(0.004 + 0.004 * body, rest);
        o.restAt = restMid / max(rest, 0.0005);
        o.own = near.rgb;
        [branch] if (firm)
        {
            float4 begins = OneB.GatherRed(Exact, mid), later = OneB.GatherBlue(Exact, mid);
            [unroll] for (int n = 0; n < 4; n++)
            {
                if (o.first[n] > 0.0) o.first[n] *= OneUpTo(begins[n] / body[n], o.firstAt[n], body[n], solid);
                if (o.rest[n] > 0.0) o.rest[n] *= OneUpTo(later[n] / rest[n], o.restAt[n], rest[n] / max(1.0 - body[n], 0.002), solid);
            }
        }

        o.hides = dot(o.first + o.rest, 1.0);
        o.at = dot(o.first, o.firstAt) + dot(o.rest, o.restAt);
        o.own *= o.hides / near.a;
    }

    [branch] if (cutUse.z > 0.5)
    {
        // (As LayFar lays it.)
        float4 far = FarLight.Load(int3(pos, 0)), past = OneE.SampleLevel(Smooth, at, 0);
        [branch] if (far.a > 0.002 && all(isfinite(far)) && max(past.x, past.y) > 0.0005)
        {
            float4 told = FarDistance.Load(int3(pos, 0));
            float2 where2 = told.xy * 1000.0 / far.a;
            float hides = FarOpacity(far.a, past, saturate(told.z / max(told.w, 1e-4)));
            [branch] if (firm)
                hides *= where2.x < solid ? OneUpTo(where2.x, max(where2.y, where2.x), min(far.a, 1.0), solid) : 0.0;
            o.farAt = where2.y;
            o.far = min(hides, 1.0 - o.hides);
            o.own += far.rgb / far.a * o.far;
            o.hides += o.far;
            o.at += o.far * o.farAt;
        }
    }

    o.at /= max(o.hides, 1e-4);
    return o;
}

// The light on the map's cloud here. At the outline of a cloud its photographs have it stand between that cloud and whatever is seen beside it, and where the flash stood so far off there was a bright line along
// it: so no more light than the brightest of the cloud a few pixels off to four sides has.
float3 FarFlashFar(uint n, float2 pos, float3 dir, float t)
{
    float3 light = FarFlashLit(n, Stood(dir, t) * t);
    float here = dot(light, 1.0);
    [branch] if (here < 1e-5)
        return light;
    float2 many;
    FarLight.GetDimensions(many.x, many.y);
    int off = max((int)(many.y / 200.0 + 0.5), 2);
    float most = 0.0;
    bool any1 = false;
    [unroll] for (int k = 0; k < 4; k++)
    {
        int3 at = int3(int2(pos) + int2(k == 0 ? off : k == 1 ? -off : 0, k == 2 ? off : k == 3 ? -off : 0), 0);
        float hides = FarLight.Load(at).a;
        [branch] if (hides > 0.02)
        {
            float beside = FarDistance.Load(at).y * 1000.0 / hides;
            most = max(most, dot(FarFlashLit(n, Stood(dir, beside) * beside), 1.0));
            any1 = true;
        }
    }

    return any1 ? light * min(1.0, 1.1 * most / here) : light;
}

float4 PSFarFlash(FarFlashOut i) : SV_Target
{
    uint n = i.n;
    float stretch;
    float3 dir = Line(i.uv, stretch), light = 0.0;
    // (Not where the line goes past all that the flash can light.)
    float3 seen = AsDrawn(farAt[n].xyz), channel = farTo[n].w >= 0.0 ? farTo[n].xyz - farAt[n].xyz : 0.0;
    float by = length(seen - dir * max(dot(seen, dir), 0.0));
    [branch] if (by < FarFlashReach * farSmall.x + length(channel))
    {
        float solid = Solid(dir, i.uv, stretch);
        FarFlashCloud cloud = FarFlashSees(i.pos.xy, solid);
        [branch] if (cloud.hides > 0.0005)
        {
            [unroll] for (int k = 0; k < 4; k++)
            {
                [branch] if (cloud.first[k] > 0.0005)
                    light += FarFlashLit(n, Stood(dir, cloud.firstAt[k]) * cloud.firstAt[k]) * cloud.first[k];
                [branch] if (cloud.rest[k] > 0.0005)
                    light += FarFlashLit(n, Stood(dir, cloud.restAt[k]) * cloud.restAt[k]) * cloud.rest[k];
            }

            [branch] if (cloud.far > 0.0005)
                light += FarFlashFar(n, i.pos.xy, dir, cloud.farAt) * cloud.far;
            // (The last breath of a cloud goes out softly: Struck.)
            light *= saturate(cloud.hides * 40.0 - 0.2);
            [branch] if (dot(light, 1.0) > 1e-6)
                light *= AirShowsTo(dir, i.uv, cloud.at) * FarFlashRain(i.pos.xy, solid, cloud.at) * StruckShape(i.uv, cloud.own, cloud.hides, cloud.at);
            else
                light = 0.0;
        }
    }

    light *= 2.4 * ground.y * max(sunGives.r, max(sunGives.g, sunGives.b));
    return float4(all(isfinite(light)) ? light : 0.0, 0.0);
}

// The channel itself, where it is long enough on the picture to be drawn as a line that stands still (`shows`, told by the processor). As the last of PSDraw has the two near ones.
float4 PSFarBolt(FarFlashOut i) : SV_Target
{
    uint n = i.n;
    float stretch, boltFar;
    float3 dir = Line(i.uv, stretch), light = 0.0;
    // (Its glow goes on for ever, fainter and fainter, and showed the edge of the part of the picture it is drawn in: a fiftieth of it is taken off, and it ends eight pixels from the channel.)
    float bolt = saturate((Bolt(dir, AsDrawn(farAt[n].xyz), AsDrawn(farTo[n].xyz), farTo[n].w, farHue[n].w, boltFar) - 0.02) / 0.98);
    [branch] if (bolt > 0.0)
    {
        float solid = Solid(dir, i.uv, stretch);
        [branch] if (boltFar < solid)
        {
            FarFlashCloud cloud = FarFlashSees(i.pos.xy, solid);
            float through = saturate(1.0 - dot(cloud.first, step(cloud.firstAt, boltFar)) - dot(cloud.rest, step(cloud.restAt, boltFar)) - (cloud.farAt < boltFar ? cloud.far : 0.0));
            light = lerp(farHue[n].rgb, 1.0, 0.5) * AirShowsTo(dir, i.uv, boltFar) * (FarFlashRain(i.pos.xy, solid, boltFar) * bolt * farAt[n].w * farBody[n].w * 8.0 * through * ground.y * max(sunGives.r, max(sunGives.g, sunGives.b)));
        }
    }

    return float4(all(isfinite(light)) ? light : 0.0, 0.0);
}
