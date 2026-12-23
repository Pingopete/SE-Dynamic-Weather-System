// What the cloud lets down, and what it does to the light in the air under it (the second half of the record of light: LightRecord.hlsl).
//
// Under a closed deck no blue sky is to be seen, and yet it is not dark: the sunlight and the sky's light that fell on the cloud's top come out of its underside,
// thrown about so often that they come from everywhere and have no colour of their own. So haze, mist, rain, snow and dust under cloud are lit by that grey light,
// and by what of it the ground throws up again; and where the sky is open they are lit by the sky. Which of the two goes by the cloud over the PLACE in the air,
// not over the eye: a gap twenty kilometres off keeps its blue.

// How much of the sun's light gets straight to a place (from the camera) past the cloud, from the light volume: the mean over the volume's cells.
// (Between a cell in the open and one under thick cloud the volume gives the mean of the two thicknesses, r, and the mean of the light that Passes gives, a. From the
// two together it follows how thick that cloud is and what share of the place it stands over, and the mean of the beam follows from those. Taken from the mean
// thickness alone, the shadow of every cloud in the air was a cell too wide.)
float SunBeam(float3 p)
{
    float3 rel = p - planet.xyz;
    float r = length(rel), high = dot(rel, sun.xyz) / r;
    if (high < 0.02 || r >= planet.w + more.x + sunGives.w)
        return 1.0;
    if (r < planet.w)
        rel += sun.xyz * MeetsFrom(p, sun.xyz, planet.w).y;
    float inside;
    float4 kept = LightVol.SampleLevel(Smooth, VolPlace(rel, inside), 0);
    if (inside < 0.5)
        return 1.0;
    float mean = kept.r * ground.w, thick = max(mean / max(1.0 - kept.a, 1e-4) - 6.944, mean);
    float share = mean / max(thick, 1e-4);
    return 1.0 - share * (1.0 - CloudBeam(thick * saturate(high * 8.0)));
}

// The small picture of what the cloud lets down: for each place under the weather two dozen looks at how much cloud stands over the country round it, out to
// about twice as far as the cloud base is high, each counted as much as a flat ceiling at that height would send down from there.
float4 PSLets(VOut i) : SV_Target
{
    float2 c = (i.uv - 0.5) * 2.0 / VolEdge;
    float rho = length(c);
    if (rho >= 1.0)
        return float4(1.0, 0.0, 1.0, 0.0);
    float along = rho * volEast.w / max(1.0 + volEast.w / volUp.w - rho, 1e-4);
    [branch] if (farOff.w > 0.0)
        along = volEast.w * (exp(rho / farOff.w) - 1.0);
    float turn = along / planet.w;
    float3 n = volUp.xyz * cos(turn) + (volEast.xyz * c.x + volNorth.xyz * c.y) / max(rho, 1e-5) * sin(turn);
    float3 east = normalize(cross(abs(n.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0), n)), north = cross(n, east);
    // Use the cloud base from the rain and cloud maps. The volume floor can
    // be kilometres below it when there is fog elsewhere on the planet.
    Spot spot = SpotOf(n * planet.w);
    float baseHeight, land = 0.0;
    [branch] if (spot.on)
    {
        baseHeight = FloorIn(spot, 0.0).x;
        land = FloorIn(spot, 3.0).z;
    }
    else
        baseHeight = WideBase(n);
    float high = dot(n, sun.xyz), wide = max(baseHeight + nestH.y - land, 0.1 * nestH.x) * recGrey.z;
    float3 sum = 0.0;
    float all = 0.0;
    [loop] for (int k = 0; k < 24; k++)
    {
        float off = sqrt((k + 0.5) / 24.0), way = k * 2.3999632;
        float3 at = normalize(n + (east * cos(way) + north * sin(way)) * (off * wide / planet.w)) * (planet.w + 1.0);
        float inside;
        float up = VolRead(at, inside).g * ground.w, w = 1.0 / ((1.0 + off * off * recGrey.z * recGrey.z) * (1.0 + off * off * recGrey.z * recGrey.z));
        if (inside < 0.5)
            continue;
        float slant = up / max(high, 0.05), beam = CloudBeam(slant);
        sum += w * float3(CloudSkyPart(up), high > 0.0 ? max(CloudAll(slant, max(high, 0.05)) - beam, 0.0) : 0.0, beam);
        all += w;
    }

    return float4(all > 0.0 ? sum / all : float3(1.0, 0.0, 1.0), baseHeight);
}

// The same for a place (from the planet's middle): out past the light volume it goes by how full the weather's map says the sky is there.
float4 LetsDown(float3 rel)
{
    float r = length(rel), inside;
    float3 at = VolPlace(rel, inside);
    float4 lets = float4(1.0, 0.0, 1.0, 0.0);
    [branch] if (volNorth.w > 0.5 && inside > 0.5)
        lets = RecLets.SampleLevel(Smooth, at.xy, 0);
    else
    {
        float full = saturate((SkyFilled(rel / r) - 0.3) / 0.5), high = max(dot(rel, sun.xyz) / r, 0.05);
        lets.rgb = lerp(lets.rgb, float3(CloudSkyPart(12.0), max(CloudAll(12.0 / high, high) - CloudBeam(12.0 / high), 0.0), 0.0), full);
        lets.a = WideBase(rel / r);
    }

    float below = WS_CloudBelow(r - nestG.x - nestH.y, lets.a, 0.3 * nestH.x);
    return float4(lerp(float3(1.0, 0.0, 1.0), lets.rgb, below), lets.a);
}

// The light from all round at a place in the air, cloud and all: on a sheet that looks up, on one that looks down, and twice the mean over all ways.
float RecUnder(float3 rel, float3 sunThere, out float3 down, out float3 up, out float3 mean)     // (`sunThere`: RecSun of the place)
{
    float2 at = RecAt(rel);
    float daylight = RecAmbient(rel, at, down, up, mean);
    [branch] if (recOn.w > 0.5)
    {
        float4 lets = LetsDown(rel);
        float high = max(at.y, 0.0);
        float3 sunOn = sunThere * high, open = sunOn + down, under = sunOn * lets.g + down * lets.r;
        float covered = 1.0 - (lets.b * (0.2 + high) + lets.r * 0.2) / (0.4 + high);
        float3 tint = GreyedTint(down, at.y);
        float white = recGrey.x * covered, much = lerp(1.0, recGrey.y, covered);
        under = lerp(under, dot(under, RecSeen) * tint, white) * much;
        float3 part = (under + sunOn * lets.b) / max(open, 1e-9), thrown = up * part;
        thrown = lerp(thrown, dot(thrown, RecSeen) * tint, 0.5 * white);
        mean = max(under + thrown + (mean - down - up) * lets.r, 0.0);
        down = under;
        up = thrown;
    }
    return daylight;
}

float RecUnder(float3 rel, out float3 down, out float3 up, out float3 mean) { return RecUnder(rel, RecSun(rel), down, up, mean); }

// How much of the sky there is to be seen from a place in the air: less down in a valley than over its ridges. From the weather model's map of the ground, taken
// coarsely: how far the place is under the mean of the country round it, over some three and over some twelve kilometres. What walls hide of the sky they throw
// back some of themselves. On a plain and over the hills it is all of it, and there is no edge to it anywhere.
float SkyOpen(float3 rel)
{
    float r = length(rel), high = r - tuneF.y, open = 1.0;
    float2 at = MapPlace(rel / r);
    [unroll] for (int n = 1; n <= 3; n += 2)
    {
        float wide = 750.0 * scaled.w * (n == 1 ? 2.0 : 8.0), under = max(Lift.SampleLevel(Round, at, n).r * rise.x - high, 0.0) * 2.0 / wide;
        open = min(open, 1.0 / (1.0 + under * under));
    }

    return lerp(0.15, 1.0, open);
}

// What lights the air itself from all round, in the measure its sums want it (four times the mean): with the record, what the cloud lets down; without it, the
// light of a clear sky made less by how full the sky is.
float3 AirLitEvenly(float3 rel, float3 sunThere, float cover)
{
    float3 fromSky, fromGround;
    [branch] if (recOn.x > 0.5)
    {
        float3 mean;
        RecUnder(rel, sunThere, fromSky, fromGround, mean);
        return mean * (2.0 * SkyOpen(rel) * (recOn.w > 0.5 ? 1.0 : UnderCloud(rel, cover)));
    }

    AirAllRound(rel, fromSky, fromGround);
    return (fromSky + fromGround) * (2.0 * UnderCloud(rel, cover));
}

float3 AirLitEvenly(float3 rel, float cover) { return AirLitEvenly(rel, Sunlight(rel), cover); }

// The same for what is in the air (rain, snow, dust): what comes down on it and what comes up, and `below`, how much is taken off that for the cloud over it
// (`shade`: how much cloud is between it and the sun). With the record nothing more is to be taken off.
float3 LitUnder(float3 rel, float cover, float shade, out float daylight)
{
    float3 skyOn, groundOn;
    [branch] if (recOn.w > 0.5)
    {
        float3 mean;
        daylight = RecUnder(rel, skyOn, groundOn, mean);
        return (skyOn + groundOn) * airGives.rgb * SkyOpen(rel);
    }

    daylight = AllRound(rel, skyOn, groundOn);
    return (skyOn + groundOn) * min(UnderCloud(rel, cover), 1.0 - 0.85 * trust2.y * (1.0 - Passes(shade)));
}

float3 LitUnder(float3 rel, float cover, float shade)
{
    float daylight;
    return LitUnder(rel, cover, shade, daylight);
}

// Multiple scattering in snow softens the blue of the sky, especially over lying snow.
// Keep some blue and the same luminance. Direct sunlight, lamps and flashes are added separately.
float3 SnowDiffuse(float3 ambient, float lying, float snowing)
{
    float blue = saturate((ambient.b - max(ambient.r, ambient.g)) / max(0.25 * ambient.b, 1e-6));
    float share = blue * lerp(0.45, 0.75, lying) * saturate(snowing) * snowLook.y;
    return lerp(ambient, dot(ambient, RecSeen), share);
}

// How much of the sun's light comes through cloud and then through so much of rain or snow thrown about, from every side (Passes less what comes straight):
// with the record only what the fall itself throws about, since what the cloud does is in the light from all round already.
float SpreadIn(float shade, float own)
{
    float all = max(Passes(shade + own) - exp(-(shade + own)), 0.0);
    return recOn.w > 0.5 ? max(all - max(Passes(shade) - exp(-shade), 0.0), 0.0) : all;
}
