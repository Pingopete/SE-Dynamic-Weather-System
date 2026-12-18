// The sky's fill on cloud: the light of the whole sky above, by how much of it each place in the cloud sees through the cloud round it.
//
// The sun stays the strongest light and is not changed here. What the sky gives is the record's light from above (the same table the ground and the air
// read, so clear sky, dusk and night agree), and it is put together once a line in WalkTint. What is worked out here is the SEEING: from each lit place in
// the cloud a few short looks go up a cone round straight up, and each says how much cloud lies that way. Beyond them the light volume says how much cloud
// stands over the end of the look, all the way up. So the top of a heap sees the whole sky, the side of a tower half of it, a hollow between two heads a
// little, and the deck in a tower's shadow shows its own lumps and hollows lit by the sky instead of one flat grey. (Before, it was the column of cloud
// straight over the place alone, from the light volume: one direction, and coarse.)
//
// recFill (LightRecord.hlsl): x how strong the sky's fill is where the sun does not reach (the setting "Sky fill in cloud shade (x)", 1 as in life),
// y 1 = the seeing is looked for so; 2 = from how deep the place is under the cloud's face, with no looks (the cheaper way, setting skyFillLooks off,
// "Sky fill: look around"); 0 = by the light volume's column alone, as before (Sky.TestFillOld). The looks cost about 2 ms of the card under a closed deck and
// 4 ms looking at a tower's shaded side at 3840 wide and draw scale 8 (skyfill build log); the cheaper way costs nothing over the old.

// The looks: one straight up and four leaning 50 degrees from it, between the way to the sun and across it. Fixed ways, not chance ones: by chance the
// fill would change from frame to frame and with one built-up frame that is flicker.
static const float FillLean = 0.766, FillStand = 0.643;
// How far the first look of each way reaches, metres on the stock planet, and how many times as far each next one reaches.
static const float FillFirst = 60.0, FillGrow = 4.0;
// Brought to today's brightness: the shaded parts of the cloud as bright on the whole as they were lit by the column alone (measured on pictures, skyfill
// build log), only shaped.
static const float FillLevel = 2.6;

// How much of the sky's light gets through so much cloud: some straight, and the rest thrown about inside, which fails slowly (CloudSkyPart, the rule
// fitted to light followed through cloud ray by ray). `tau` is what light loses on the way.
float FillThrough(float tau) { return 0.45 * exp(-tau) + 0.55 * CloudSkyPart(tau); }

// And through the cloud far over the end of a look, as the light of the sky got to a place by the column before: more of it the more cloud there is below,
// since it is the cloud below that throws it back up.
float FillFar(float far, float below) { return (0.5 + 0.2 * below) / (0.5 + 0.2 * (below + 0.3 * far)); }

// How much of the sky's light gets to a place in the cloud, as the walk sums it (shade.y and shade.z together, before the strength in shade):
// `shape` is the place's own (rain in it, how open it is), `below` how much cloud there is under it (light volume). Also: `groundSeen`, how much of the
// ground's light gets up to it through the cloud just under it, and `belowFar`, the cloud under it beyond that look.
float SkyFill(float3 p, float3 rel, float t, bool inVolume, float shape, float below, out float groundSeen, out float belowFar)
{
    float3 up = rel / length(rel);
    float3 side = cross(up, sun.xyz);
    float across2 = dot(side, side);
    // (With the sun straight overhead there is no across: any level way will do.)
    side = across2 > 1e-8 ? side * rsqrt(across2) : normalize(cross(up, abs(up.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
    float3 fore = cross(side, up);
    float takes = 0.008 * ground.w, first = FillFirst * scaled3.x;
    bool wasLow = AskLow, wasHigh = AskHigh;
    AskLow = true;
    AskHigh = false;
    LookRise = 0.0;

    float seen = 0.0;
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

        seen += FillThrough(tau * takes) * FillFar(far, below);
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
// where the beam does not get to, and as in life where it does. `groundSeen` and `belowFar` are left as they are where nothing is looked for.
// The cheaper way (recFill.y 2): no looks at all. How deep the place is under the cloud's nearest face, which the walk's own look has just said (`deep`, metres;
// `d` how dense it is there), stands for how much cloud lies between it and the sky; the column over it from the light volume does the rest, as before.
// The side of a tower is near its face and gets the sky, a hollow's floor is too, so this shapes less than the looks: it is the fallback.
static const float FillLevelNear = 1.4;

float SkyFillShade(float column, float3 p, float3 rel, float t, bool icy, bool inVolume, float shape, float below, float above, float d, float deep, float beam,
    inout float groundSeen, inout float belowFar)
{
    float sky = column, sunny = smoothstep(FillSunny.x, FillSunny.y, beam);
    [branch] if (recFill.y > 1.5 && !icy)
        sky = shape * 1.2 * FillLevelNear * FillThrough(0.008 * ground.w * d * max(deep, 0.0)) * FillFar(above, below);
    else if (recFill.y > 0.5 && !icy && sunny < 1.0)
    {
        float seenUp, farDown;
        sky = lerp(SkyFill(p, rel, t, inVolume, shape, below, seenUp, farDown), column, sunny);
        groundSeen = lerp(seenUp, groundSeen, sunny);
        belowFar = lerp(farDown, belowFar, sunny);
    }

    return sky * lerp(recFill.x, 1.0, smoothstep(0.02, 0.4, beam));
}
