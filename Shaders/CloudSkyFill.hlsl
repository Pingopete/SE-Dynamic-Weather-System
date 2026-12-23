// The sky's fill on cloud: the light of the whole sky above, by how much of it each place in the cloud sees through the cloud round it.
//
// The sun stays the strongest light and is not changed here. What the sky gives is the record's light from above (the same table the ground and the air
// read, so clear sky, dusk and night agree), and it is put together once a line in WalkTint. What is worked out here is the SEEING: from each lit place in
// the cloud a few short looks go up a cone round straight up, and each says how much cloud lies that way. Beyond them the light volume says how much cloud
// stands over the end of the look, all the way up. So the top of a heap sees the whole sky, the side of a tower half of it, a hollow between two heads a
// little, and the deck in a tower's shadow shows its own lumps and hollows lit by the sky instead of one flat grey. (Before, it was the column of cloud
// straight over the place alone, from the light volume: one direction, and coarse.)
//
// THE FILL ("Sky fill in cloud shade", recFill.x) is how strong that light is where the sun's light is kept off: the shaded side of a tower, cloud under
// other cloud, a hollow, a crease. Where that is goes by how much of the sun's thrown-about light an open crown would have at the place (`sunKept`, the walk's
// own sum: all of it on a sunlit crown, less the more cloud is in the sun's way, none in a crease, behind the ground or at night), squared so that the few
// metres under a sunlit crown's skin, which are what makes it white, count as sunlit. Not by the sun's straight beam, as until 21 December 2026: that is gone
// just under a sunlit face, so the setting brightened sunlit tops and outer bulges, where most sky is seen, and did least in the creases.
// Up to 1 the setting is a plain strength on the sky's light there (0: none; 1: the sky's light as it falls, most on open faces). What is set over 1 is
// given WITHOUT the dimming a crease has in the sky's own light (`open`): light that fills in a shadow has been thrown about and comes from all round. So
// from 1 up a hollow and a crease gain as much as an open face beside them, and fill in. An open face in full shade is as bright as before at every value,
// and so is the night's cloud top. It is part of the same sum as the sky's light (shade.y), so it has that light's strength and colour: "Sky light on
// cloud" and "Sky light colour on cloud" go for both.
//
// recFill (LightRecord.hlsl): x how strong the sky's light is where the sun's light is kept off (the setting),
// y 1 = the seeing is looked for so; 2 = from how deep the place is under the cloud's face, with no looks (the cheaper way, setting skyFillLooks off,
// "Sky fill: look around"); 0 = by the light volume's column alone, as before (Sky.TestFillOld). The looks cost about 2 ms of the card under a closed deck and
// 4 ms looking at a tower's shaded side at 3840 wide and draw scale 8 (skyfill build log); the cheaper way costs nothing over the old.

// The looks: one straight up and four leaning 50 degrees from it, spaced evenly around it. Fixed ways, not chance ones: by chance the
// fill would change from frame to frame and with one built-up frame that is flicker.
static const float FillLean = 0.766, FillStand = 0.643;
// How far the first look of each way reaches, metres on the stock planet, and how many times as far each next one reaches.
static const float FillFirst = 60.0, FillGrow = 4.0;
// Brought to today's brightness: the shaded parts of the cloud as bright on the whole as they were lit by the column alone (measured on pictures, skyfill
// build log), only shaped.
static const float FillLevel = 2.6;

// How much of the sky's light gets through so much cloud: some straight, and the rest thrown about inside, which fails slowly (CloudSkyPart, the rule
// fitted to light followed through cloud ray by ray). `tau` is what light loses on the way.
//
// HOW MUCH LIGHT IS SCATTERED ON INSIDE CLOUD (LIGHTING page: "Light scattered in cloud", "Scattering depth"; localWeather.z and .w, each less 1, so that nought is as built in).
// Light comes to a place in cloud straight, which fails by halves and halves again, and thrown on by the cloud itself, once, twice, many times, which fails slowly: that is what
// lights a cloud's shaded side, its underside and its inside. The first slider says how much there is of the second kind; the other how thick cloud must be before it has failed so far.
// A face that light falls on squarely keeps its brightness whatever is set, by the light that is thrown on there making room for the light that comes straight, or the other way round: so neither
// is one more setting for how bright cloud is. The same rule holds for the sun's light (ScatterSun), and for the sky's, the stars', the moons' and the ground's (FillThrough, ScatterFar).
bool ScatterSet() { return localWeather.z != 0.0 || localWeather.w != 0.0; }
float ScatterMany() { return max(1.0 + localWeather.z, 0.0); }
float ScatterIn(float thick) { return thick / max(1.0 + localWeather.w, 0.05); }

// The sun's light at a place with so much cloud before the sun, in the walk's own measure. (The silver lining, `rim`, is left as it is.)
float ScatterSun(float between, float phase, float soft, float rim)
{
    float in1 = ScatterIn(between), much = ScatterMany(), straight = 0.5 * phase, full = 1.162 * soft;
    float thrown = (0.5 * exp(-0.35 * in1) + 0.25 * exp(-0.12 * in1) + 0.08 * exp(-0.04 * in1)) * 1.4 * soft;
    float all = exp(-between) * straight + much * thrown, most = straight + much * full;
    // (With more of it a place is brought towards the brightness of a sunlit face and never past it, and one with more cloud before the sun is never the brighter of two.)
    all = much > 1.0 ? all / (1.0 + all * (1.0 / (straight + full) - 1.0 / most)) : all * lerp(1.0, (straight + full) / most, exp(-0.5 * in1));
    return (all + exp(-between) * 0.5 * rim) / 1.66;
}

float FillThrough(float tau)
{
    [branch] if (ScatterSet())
        return (0.45 * exp(-tau) + 0.55 * ScatterMany() * CloudSkyPart(ScatterIn(tau))) / (0.45 + 0.55 * ScatterMany());
    return 0.45 * exp(-tau) + 0.55 * CloudSkyPart(tau);
}

// Scattered light from the other side of a sample must also travel back through the cloud.
// Counting the whole opposite column at full strength cancelled the loss at the centre
// of thick clouds. Use the same diffuse transmission as the nearby looks on this return.
float FillReturn(float depth) { return 0.5 + 0.2 * depth * CloudSkyPart(depth); }
float FillFar(float depth, float bounce) { return bounce / (bounce + 0.2 * depth); }

// What is left of the sky's light under a whole column of cloud, `was` as built in: where that column is thick, all that is left has been thrown on.
float ScatterFar(float was, float depth, float bounce)
{
    float straight = 0.45 * exp(-depth);
    return was * (straight + 0.55 * ScatterMany() * FillFar(ScatterIn(depth), bounce)) / ((0.45 + 0.55 * ScatterMany()) * (straight + 0.55 * FillFar(depth, bounce)));
}

// Transport the map's east to the sample along the sphere. The map covers only
// its forward hemisphere, so the denominator stays at least one. Using the sun
// to orient the cone made all four looks spin when the sun passed overhead.
float3 FillSide(float3 up)
{
    float3 centre = nestC[0].xyz, east = nestE[0].xyz;
    return east - (centre + up) * (dot(east, up) / (1.0 + dot(centre, up)));
}

// How much of the sky's light gets to a place in the cloud, as the walk sums it (shade.y and shade.z together, before the strength in shade):
// `shape` is the place's own (rain in it, how open it is), `below` how much cloud there is under it (light volume). Also: `groundSeen`, how much of the
// ground's light gets up to it through the cloud just under it, and `belowFar`, the cloud under it beyond that look.
float SkyFill(float3 p, float3 rel, float t, bool inVolume, float shape, float below, out float groundSeen, out float belowFar)
{
    float3 up = rel / length(rel);
    float3 side = FillSide(up);
    float3 fore = cross(side, up);
    float takes = 0.008 * ground.w, first = FillFirst * scaled3.x;
    bool wasLow = AskLow, wasHigh = AskHigh;
    AskLow = true;
    AskHigh = false;
    LookRise = 0.0;

    float seen = 0.0, bounce = FillReturn(below);
    [loop] for (int k = 0; k < 5; k++)
    {
        float2 turn = k == 1 ? float2(0.7071, 0.7071) : k == 2 ? float2(-0.7071, 0.7071) : k == 3 ? float2(-0.7071, -0.7071) : float2(0.7071, -0.7071);
        float3 way = k == 0 ? up : up * FillStand + (fore * turn.x + side * turn.y) * FillLean;
        float tau = 0.0, gone = 0.0, reach = first;
        // (The first look with the cloud's edges, so the small heads shade one another; the second, four times as long, the bare shape.)
        [loop] for (int j = 0; j < 2; j++)
        {
            float h2, r2, o2;
            LookPlain = j > 0;
            LookWide = reach;
            tau += Cloud(p + way * (gone + 0.5 * reach), false, t, h2, r2, o2) * reach * (1.0 + 1.2 * r2);
            gone += reach;
            reach *= FillGrow;
        }

        float far = 0.0;
        [branch] if (inVolume)
        {
            float known;
            far = VolRead(rel + way * gone, known).g * ground.w / (k == 0 ? 1.0 : FillStand);
            far = known > 0.5 ? max(far, 0.0) : 0.0;
        }

        // (With the scattering set otherwise: the cloud beyond the two looks lets the light through by the same depth.)
        [branch] if (ScatterSet())
            far = ScatterIn(far);
        seen += FillThrough(tau * takes) * FillFar(0.3 * far, bounce);
    }

    // The ground's light from below, the same way: one look straight down, and the rest of the cloud under it as before.
    float hd, rd, od;
    LookPlain = true;
    LookWide = 2.0 * first;
    float tauDown = Cloud(p - up * first, false, t, hd, rd, od) * 2.0 * first * (1.0 + 1.2 * rd) * takes;
    groundSeen = FillThrough(tauDown) / FillThrough(0.0);
    belowFar = max(below - tauDown, 0.0);

    LookWide = 0.0;
    LookPlain = false;
    AskLow = wasLow;
    AskHigh = wasHigh;
    return shape * 1.2 * FillLevel * seen / 5.0;
}

// Where the sun's own beam gets to (`beam`: how much of it, past cloud and ground), the sun outweighs the sky by far and the column straight over the place, which is
// already known, does as well: the looks are spared from FillSunny up, and given a smooth way over to it.
static const float2 FillSunny = float2(0.35, 0.75);

// The sky's light at a lit place, as the walk sums it: `column` is what the column over it alone gives (as before), the rest as SkyFill. Then as strong as set
// where the sun's light is kept off (`sunKept`: how much of the sun's thrown-about light an open crown has here, of what it has in full sun; `open`: 1 on a
// crown, 0 in a crease), and as it is where the sun is: see THE FILL above. `groundSeen` and `belowFar` are left as they are where nothing is looked for.
// The cheaper way (recFill.y 2): no looks at all. How deep the place is under the cloud's nearest face, which the walk's own look has just said (`deep`, metres;
// `d` how dense it is there), stands for how much cloud lies between it and the sky; the column over it from the light volume does the rest, as before.
// The side of a tower is near its face and gets the sky, a hollow's floor is too, so this shapes less than the looks: it is the fallback.
static const float FillLevelNear = 1.4;

float SkyFillShade(float3 p, float3 rel, float t, bool icy, bool inVolume, float shape, float below, float above, float d, float deep, float beam,
    float sunKept, float open, inout float groundSeen, inout float belowFar)
{
    float column = shape * 1.2 * FillFar(0.3 * above, FillReturn(below));
    [branch] if (ScatterSet())
        column = ScatterFar(column, 0.3 * above, FillReturn(below));
    float sky = column, sunny = smoothstep(FillSunny.x, FillSunny.y, beam);
    [branch] if (recFill.y > 1.5 && !icy)
        sky = column * FillLevelNear * FillThrough(0.008 * ground.w * d * max(deep, 0.0));
    else if (recFill.y > 0.5 && !icy && sunny < 1.0)
    {
        float seenUp, farDown;
        sky = lerp(SkyFill(p, rel, t, inVolume, shape, below, seenUp, farDown), column, sunny);
        groundSeen = lerp(seenUp, groundSeen, sunny);
        belowFar = lerp(farDown, belowFar, sunny);
    }

    // (In the shade: the sky's light as strong as set up to 1, and what is set over 1 without the crease's dimming.)
    float shadow = (1.0 - sunKept) * (1.0 - sunKept);
    float inShade = sky * (min(recFill.x, 1.0) + max(recFill.x - 1.0, 0.0) / (0.3 + 0.7 * open));
    return lerp(sky, inShade, shadow);
}
