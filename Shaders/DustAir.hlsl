// Dust in the air: what the wind lifts off loose, dry ground (Condition.Dust, worked out by the weather model from the survey's
// loose ground, how wet and frozen it is, the wind near the ground and how thin the air is). Drawn into the rain's own picture
// (PSRain, Sky.cs), behind whatever rain is on the line and before the blown snow. Two parts, both of the same dust:
//
//   the haze: dust hanging in the air, thick at the ground and thinning upwards (dusty.z metres thins it to a third), lying over
//   all the dusty country. From inside it hides what is a few hundred metres off; from far off and from above it is a low brown
//   layer over the desert. It goes by the conditions' own map of dust (Conditions.hlsl) and the weather's map of the ground (Lift),
//   two reads a step, and not by the cloud's maps: those are not there under a clear sky, which is when most dust flies.
//   the sheets: near the camera, dust streaming along the ground in the gusts, a few metres deep (dusty.y), dense on the ground
//   and in billows above, as blown snow is (Drift). On the real ground where the game has said how high it is (NearGround).
//
// Lit once, at the middle of what was found on the line, as the blown snow is: by the sun as far as the cloud, the hills and the
// dust itself let it through (which turns it orange and then red as it goes through more dust), and by the sky and the ground.
// Nothing of this runs where there is no dust in reach (dusty.x is then 0, see DustAir.cs), so it changes nothing there.
//
// Constants (Sky.cs): dusty  x = how much (the setting times the most dust there is in reach; 0 = none), y = how deep the sheets
//                            are in a middling gust, metres, z = how high the haze goes (thinned to a third), metres, w = how far
//                            off the sheets are drawn, metres
//                    dusty2 rgb = the colour dust sends light on in, times how bright it is set, w = how thick the sheets are (a scale)
//                    dusty3 x = the radius of the planet's low ground, metres, which the weather's heights are over

// How much dust a metre of air takes out of the light at the ground, with the conditions' dust at 1: a severe dust storm, in
// which one sees some 150 metres (3.9 / 150). Thinner dust in proportion.
static const float DustThick = 0.026;
// And in the sheets, a few metres over the ground, where the wind is carrying grains as well as dust: many times that.
static const float DustSheetThick = 0.12;

// How much higher than dusty.z dust so thick (0 to 1) stands: a thin haze lies low, a storm stands as a wall a kilometre or two
// high, as real dust storms do. (DustAir.Tall says the same.)
float DustTall(float dust) { return 0.5 + 1.5 * saturate(dust); }

// The conditions' dust at a place (x, 0 to 1) and how high the place is over the weather's ground there (y, metres): the ground as the
// cloud's maps have it (CloudMaps.hlsl, PSFloor), a share of rise.x over the low ground.
float2 DustAt(float3 rel)
{
    float r = length(rel);
    float2 place = ConditionPlace(rel / r);
    float dust = CondHigh.SampleLevel(CondRound, place, 0.0).w;
    float high = Lift.SampleLevel(Round, place, 0.0).r * rise.x;
    return float2(dust, r - dusty3.x - high);
}

// How high a place (from the camera) is over the ground: the real ground near by, where the game has said; else the weather's.
float DustOver(float3 q, float coarse)
{
    float over = OverGround(q);
    return over < 1e5 ? over : coarse;
}

// How much of the sheets there is at a place `over` metres over the ground, where the conditions' dust is `dust`: in the faster
// air of the gusts and not between, thick on the ground and in puffs above. (The same gusts as carry blown snow and lay the grass over.)
float DustSheet(float3 q, float over, float dust)
{
    float3 set = q + herePos.xyz - gusty.xyz;
    float sheets = 0.6 * GustNoise(set / 128.0, 32.0) + 0.4 * GustNoise(set / 32.0, 128.0);
    float gust = (0.55 + 0.9 * sheets) * (1.0 + 0.8 * gusty.w * (sheets * 2.0 - 1.0));
    // (More dust, more of each sheet has some: a little blows in the strongest gusts alone, a storm fills nearly all.)
    float from = clamp(0.62 - 0.35 * dust, 0.2, 0.62);
    float lifts = saturate(dust * 3.0 * gust) * smoothstep(from, from + 0.2, sheets);
    if (lifts <= 0.01)
        return 0.0;

    float deep = dusty.y * (0.45 + 1.1 * lifts), high = over / deep;
    if (high >= 1.5 || high < -0.3)
        return 0.0;
    float billow = 0.62 * GustNoise(set / 16.0, 256.0) + 0.38 * GustNoise(set / 4.0, 1024.0);
    return exp(-2.6 * max(high, 0.0)) * saturate((billow - 0.24 - 0.3 * high) * 3.0) * lifts;
}

void DustOn(VOut i, inout Rained o)
{
    float2 uv = i.uv + shift.xy;
    float stretch;
    float3 dir = Line(uv, stretch);
    float solid = Solid(dir, uv, stretch);
    float high = max(dusty.z, 1.0), most = dusty.x;

    // The haze: from where the line comes down under the highest it reaches (six of its heights over the highest ground the
    // weather has) to what is solid, or the planet taken as a smooth ball.
    float2 shell = Meets(dir, dusty3.x + max(rise.x, 0.0) + 6.0 * DustTall(1.0) * high);
    // (For finding faults outside the game, Sky.TestDust: red = the dust where the camera is, four times; green = how high the camera is over the weather's ground, a hundred metres to 1; blue = the line meets the haze.)
    [branch] if (dusty2.w < -0.5 && dusty2.w > -1.5)
    {
        float2 eye = DustAt(-planet.xyz);
        o.rain = float4(40.0 * float3(saturate(4.0 * eye.x), saturate(eye.y / 100.0), shell.y >= shell.x && shell.y > 0.0 ? 1.0 : 0.0), 1.0);
        o.more = float4(0.0, 0.0, 0.0, 10.0);
        return;
    }
    if (shell.y < shell.x || shell.y <= 0.0)
        return;
    float from = max(shell.x, 0.0), to = min(shell.y, solid);
    float2 ball = Meets(dir, ground.x);
    if (ball.y >= ball.x && ball.x > 0.0)
        to = min(to, ball.x);
    to = min(to, from + 150000.0 * scaled.x);
    if (to <= from + 0.5)
        return;

    float grain = frac(Blue.Load(int3((int2(i.pos.xy) + int2(13, 37)) & 63, 0)) + tuneD.y * 0.61803399);
    float through = 1.0, gathered = 0.0, middle = 0.0, found = 0.0, overAt = 0.0;
    float first = max(from, 1.0), span = log(max(to, first + 0.5) / first);
    [loop] for (int k = 0; k < 24; k++)
    {
        float t = first * exp(span * (k + grain) / 24.0), pace = t * span / 24.0;
        if (t > to)
            break;
        float3 q = Stood(dir, t) * t;
        float2 here = DustAt(q - planet.xyz);
        if (here.x <= 0.002)
            continue;
        float over = max(t < nearAt.w ? DustOver(q, here.y) : here.y, 0.0);
        float some = most * DustThick * here.x * exp(-1.1 * over / (high * DustTall(here.x)));
        float took = 1.0 - exp(-some * pace);
        gathered += through * took;
        middle += through * took * t;
        found += through * took * here.x;
        overAt += through * took * over;
        through *= 1.0 - took;
    }
    // (Sky.TestDust 2: red = how much the haze hides, green = how far the walk went, a kilometre to 1, blue = how far off what is solid is, a kilometre to 1.)
    [branch] if (dusty2.w < -1.5)
    {
        o.rain = float4(12.0 * float3(gathered, saturate(to / 1000.0), saturate(solid / 1000.0)), 1.0);
        o.more = float4(0.0, 0.0, 0.0, 10.0);
        return;
    }

    // The sheets: only where the camera is in dust, near the ground, out to dusty.w.
    float2 atEye = DustAt(-planet.xyz);
    float reach = min(solid, dusty.w);
    [branch] if (atEye.x > 0.01 && dusty2.w > 0.0 && reach > 3.0 && atEye.y < dusty.y * 4.0 + 200.0)
    {
        float thicken = most * dusty2.w * DustSheetThick * sqrt(atEye.x);
        float deepest = dusty.y * 2.2;
        float3 aloft = normalize(dir * min(reach, dusty.w * 0.5) - planet.xyz);
        float fine = solid < reach + 1.0 ? min(deepest / max(abs(dot(dir, aloft)), 0.04), solid * 0.5) : 0.0;
        float last = reach - fine;
        if (last > 3.0)
        {
            float steps = log(last / 2.0);
            [loop] for (int k = 0; k < 16; k++)
            {
                float t = 2.0 * exp(steps * (k + grain) / 16.0), pace = t * steps / 16.0;
                float3 q = dir * t;
                float over = DustOver(q, atEye.y + dot(dir, aloft) * t);
                if (over > deepest || over < -3.0)
                    continue;
                float some = DustSheet(q, max(over, 0.0), atEye.x) * thicken * saturate((dusty.w - t) / max(dusty.w * 0.5, 1.0));
                float took = 1.0 - exp(-some * pace);
                gathered += through * took;
                middle += through * took * t;
                found += through * took * atEye.x;
                overAt += through * took * max(over, 0.0);
                through *= 1.0 - took;
            }
        }

        // And the last of a line that comes down onto the ground: walked finely, since the sheets are thin.
        if (fine > 0.0)
        {
            float fades = saturate((dusty.w - solid) / max(dusty.w * 0.5, 1.0));
            [unroll] for (int n = 0; n < 5; n++)
            {
                float t = solid - fine * (4.0 - n + grain) / 5.0;
                float3 q = dir * t;
                float over = DustOver(q, atEye.y + dot(dir, aloft) * t);
                if (over > deepest || over < -3.0)
                    continue;
                float some = DustSheet(q, max(over, 0.0), atEye.x) * thicken * fades;
                float took = 1.0 - exp(-some * fine / 5.0);
                gathered += through * took;
                middle += through * took * t;
                found += through * took * atEye.x;
                overAt += through * took * max(over, 0.0);
                through *= 1.0 - took;
            }
        }
    }

    if (gathered <= 0.002)
        return;

    // Lit at the middle of what was found: by the sun as far as cloud and hills let it through and as far as it gets down
    // through the dust over the place (which takes the blue out first: orange in a thick storm, red low down in one at sunset),
    // and by the sky and the ground, which the dust over the place dims as well.
    float where = middle / gathered, dust = found / gathered, over = overAt / gathered;
    float3 p = Stood(dir, where) * where, relP = p - planet.xyz, up = normalize(relP);
    float shade = ShadeAt(p, 4, false, grain);
    float sunOn = exp(-shade);
    if (tuneC.w > 0.5 && where < 1500.0)
        sunOn *= lerp(1.0, SunReaches(p), saturate((1500.0 - where) / 400.0));
    float tall = high * DustTall(dust);
    float above = most * DustThick * dust * tall / 1.1 * exp(-1.1 * over / tall);      // (how much dust stands over the place, straight up)
    float slant = min(above / max(dot(sun.xyz, up), 0.05), 30.0);
    float3 sunThrough = exp(-slant * float3(0.75, 1.0, 1.4));
    // (What comes down through thick dust is not only the sun that got through untouched: dust stops little and sends most of
    // it on, over and over, so a dust storm is bright and not dark. That light is taken as going down a quarter as fast, and
    // dust keeps back more blue than red each time, so it goes orange, and red with the sun low. With the sun low it also
    // comes in from the side and through the thinner top of the dust, not only down the long slant: so its slant is
    // taken as if the sun stood at least fifteen degrees up.)
    float3 sunSpread = 0.65 * exp(-0.25 * min(above / max(dot(sun.xyz, up), 0.26), 30.0) * float3(0.5, 1.0, 1.9));
    float3 skyOn, groundOn;
    AllRound(relP, skyOn, groundOn);
    float below = min(UnderCloud(relP, 0.0), 1.0 - 0.85 * trust2.y * (1.0 - Passes(shade)));
    // (Dust sends most of what it stops on forwards, as mist does: bright looking towards the sun, dull with it behind.)
    float way = 0.45 + 0.55 * min(0.4224 / pow(max(1.5776 - 1.52 * dot(dir, sun.xyz), 0.002), 1.5), 12.0);
    float spread = max(Passes(shade) - exp(-shade), 0.0);
    float3 lights = (Sunlight(relP) * (sunThrough * (sunOn * way + spread) + sunSpread * Passes(shade)) + (skyOn + groundOn) * (2.0 * below * exp(-0.5 * above))) * (tuneG.x * 0.25 / 1.1) * sunGives.rgb;
    lights *= dusty2.rgb;

    // Behind whatever rain or snow is falling on the line, as the blown snow is.
    float seen = 1.0 - o.rain.a, both = o.rain.a + seen * gathered;
    o.rain.rgb += seen * gathered * lights;
    o.more.a = (o.more.a * o.rain.a + where / scaled.z * seen * gathered) / max(both, 1e-4);
    o.rain.a = both;
}
