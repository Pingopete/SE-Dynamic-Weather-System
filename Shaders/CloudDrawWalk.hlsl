// The walk of the near rays: one thread for each line of the list (CloudDrawNear.cs gives it out with DispatchIndirect). Each line is today's walk
// (WalkLine in Sky.cs, which reads CloudWalk.hlsl), from and to where the list says, and writes its answers at its corner of the pictures of
// CloudDrawNear.hlsl. Sky.cs puts this file after WalkLine where NEAR_RAYS is defined.

// Both kinds of line of the list are walked here, by the same walk (near-far-plan.md, 5.2 to 5.4): kind 0, a near ray, writes its answers at its corner of
// A, B, C, D and F; kind 1, a place of the map's photograph, goes through the map's MapLine and writes one packed answer into ShotOut. Seven written
// views and an eighth (u7: E, how much of the far cloud shows past the near), all that feature level 11.0 allows. A flash of lightning is added into A's light.

// ---- the walk, along the lines of the list ----

struct OneAnswers { float4 a; float4 b; float4 c; float4 d; float4 f; float4 e; };

RWByteAddressBuffer NearCounts : register(u5);       // Sums: for each kind, lines, looks and lines that came to the most looks (words 0 to 2 near rays, 3 to 5 the map's places); words 64 on: what each photograph holds (CSNear)
RWStructuredBuffer<uint4> ShotOut : register(u6);    // the map's places' answers, packed: slot x 5,184 + place

// (Until the map's Shaders/CloudDrawMapLine.hlsl stands with MapLine in it: the stub it will have, which finds nothing to walk. For proof R1, oneLook.y over 0
// asks instead for made-up lines lying level from the camera, oneLook.z metres long, spread round the compass by the place's number: the longest lines there are.)
bool MapLineHere(uint what, out float3 origin, out float3 dir, out float from, out float to, out float2 uv, out uint seed)
{
    origin = 0.0; dir = float3(0.0, 0.0, 1.0); from = 0.0; to = 0.0; uv = 0.5; seed = 0;
    [branch] if (oneLook.y < 0.5)
        return false;
    float3 up = normalize(-planet.xyz), east = normalize(cross(up, abs(up.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0))), north = cross(east, up);
    float turn = 6.2831853 * ((what & 8191) / (float)DrawPlaces) + 0.37 * ((what >> 13) & 63);
    dir = east * cos(turn) + north * sin(turn);
    to = oneLook.z;
    seed = what;
    return true;
}

// The map's answer packed as near-far-plan.md 5.4 has it. (Until the joiner's PackShot in Shaders/CloudDraw.hlsl stands.)
// (The colour as OneBody makes the near cloud's: WalkTint of the walk's sums, times the warmth the sunlight had on the way.)
uint4 NearPack(float4 sums, float4 where4, float hides, float middle, float first, uint how)
{
    float3 colour = WalkTint(sums, NearHazed, where4) * (NearWarm.w > 1e-7 ? NearWarm.rgb / NearWarm.w : 1.0);
    return PackShot(colour, hides, middle / 1000.0, first / 1000.0, how);
}

// Zero metres means the camera is already in cloud. Reserve a packed zero for
// a miss (-1) so a distant neighbour cannot start finer rays beyond this layer.
// Both the current spread and the next frame's predictor read these distances.
float OnePackedDistance(float metres)
{
    return metres < 0.0 ? 0.0 : 1000.0 / max(metres, 1.0);
}

OneAnswers OneAsked(DrawEntry ask, uint2 corner)
{
    // (In two lots the rays of a lot are of every spacing: each entry says which.)
    bool lots = oneLast.w > 0.5;
    float step = lots ? 16.0 / (float)(1u << ((ask.what >> 23) & 7u)) : oneGrid.z;
    OneAnswers r;
    VOut i;
    // (The walk's chance numbers go by the place on the screen. Nothing is built up here that would even them out, so every line has the same.)
    i.pos = float4(32.5, 32.5, 0.0, 1.0);
    i.uv = (corner * step - oneGrid.xy) * oneSize.zw;
    OneFrom = ask.from;
    OneTo = ask.to;
    // (Its share of the density against the map's: from the cut at its corner. Where the map is ripe the line need go no further than S1.)
    float4 cut = CutAt(corner * step - oneGrid.xy);
    NearKind = 0;
    NearFine = 1.0;
    NearEnds = cut.xy;
    NearRipe = cut.z;
    NearMost = CutNearest(corner * step - oneGrid.xy);
    [flatten] if (cut.z >= 0.999 && cut.y > 0.0)
        OneTo = min(OneTo > 0.0 ? OneTo : 1e9, 1.0 / cut.y);
    OneReach = step * oneRule.w;
    NearLooksMost = oneLook.x;
    Walked o = WalkLine(i);
    bool some = o.far.a > 2.25;
    float4 whole = some ? o.colour : 0.0;
    whole.a = some ? NearHides(NearHid) : 0.0;
    float counts = whole.a;
    OneBody.a = some ? min(OneBody.a, whole.a) : 0.0;
    float rest = whole.a - OneBody.a;

    // How bright it is on the screen, with its own air before it: in front of nothing, and in front of something bright. (What the world is like there is not known here; what differs before neither of the two differs before no world.)
    float stretch;
    float3 dir = Line(i.uv, stretch), light = 0.0, shows = 1.0, struck = 0.0;
    float2 airs = Meets(dir, AirTop()), ball = Meets(dir, ground.x);
    if (airs.y >= airs.x && airs.y > 0.0)
        AirTo(i.uv, max(airs.x, 0.0), airs.y - max(airs.x, 0.0), ball.y >= ball.x && ball.x > 0.0 ? min(ball.x, airs.y) : airs.y, light, shows, struck);
    // (What share of the air on the line is in front of the cloud this line kept.)
    float share = whole.a > 0.003 ? saturate(NearAir / max(NearHid * dot(light, OneWeigh), 1e-9)) : 0.5;
    float through = 1.0 - whole.a, lit = dot(whole.rgb + light * (share + (1.0 - share) * through), OneWeigh) * oneLight.x;
    float2 shown = float2(OneShown(lit), OneShown(lit + through * oneLight.y));
    float off = 1000.0;
    [branch] if (!lots && oneGrid.w > 0.5)
    {
        float2 told = OneD.SampleLevel(Smooth, (corner * (oneGrid.z / oneGrid.w) + 0.5) / oneMany.zw, 0).ba;
        off = max(abs(told.x - shown.x), abs(told.y - shown.y));
    }

    r.a = float4(whole.rgb + (oneLight.z > 0.5 ? o.flash.rgb : 0.0), whole.a);
    r.b = float4(float2(OneFirstAt, OneMid) * OneBody.a, float2(OneSecondAt, OneRest) * rest);
    r.c = OneBody.a > 0.0 ? OneBody : 0.0;
    r.d = float4(share * counts, counts, shown);
    r.f = float4(OnePackedDistance(OneFaceAt), min(OneNearBy / oneRule.w, 1000.0), OnePackedDistance(OneNearFrom), lots ? 1.0 : off);      // (two lots: a ray stands here; how far off the foretelling was is reckoned when the pictures are filled)
    // (Nothing of the map's where it is not ripe: this line has kept all of the cloud then.)
    r.e = float4(saturate((float2(NearPast, NearPastMost) - 0.02) / 0.98), NearHides(NearTwice), dot(whole.rgb, OneWeigh) * saturate(NearTwiceLit / max(NearLit, 1e-9))) * NearRipe;
    return r;
}

// A place of the map's photograph: its line, walked by the same walk, with nothing of the game's depth. (What the plan wants besides for this kind, no ground
// shadow, no air, no flash, the density times Over: once MapLine and the contract's Over stand, step M2.)
uint4 MapAsked(DrawEntry ask)
{
    float3 origin, dir;
    float from, to;
    float2 uv;
    uint seed;
    // (oneLook.w = 1: the map's own MapLine, Shaders/CloudDrawMapLine.hlsl; else the stand-in of proof R1.)
    // (Not by ?: which in HLSL calls both, the second's answers overwriting the first's.)
    bool there;
    [branch] if (oneLook.w > 0.5)
        there = MapLine(ask.what, origin, dir, from, to, uv, seed);
    else
        there = MapLineHere(ask.what, origin, dir, from, to, uv, seed);
    [branch] if (!there)
    {
        // (Why, for the line under an offline picture: words 6 to 9 of Sums.)
        [branch] if (oneLook.w > 0.5)
        {
            MapLeaf l = MapShots[(ask.what >> 13) & 63u];
            float a, b, c, e;
            uint why = l.ripe <= 0.0 ? 6u : !Slab(dir, a, b, c, e) ? 7u : from >= to ? 8u : 9u;
            NearCounts.InterlockedAdd(4 * why, 1);
        }
        return 0;
    }
    NearKind = 1;
    NearFine = oneLook.w > 0.5 ? max(drawPace.w, 1.0) : 1.0;
    NearEnds = oneLook.w > 0.5 ? MapLineEnds : 0.0;
    VOut i;
    // (The walk's chance numbers go by the place in its photograph (the joiner's, 2026-12-16): with one number for every place, all the
    // places' steps fell alike, and far cloud at the horizon came out in stripes and dark flecks where the steps stepped over the same parts.)
    uint place = ask.what & 8191u;
    i.pos = float4(float(place % 72u) + 0.5, float(place / 72u) + 0.5, 0.0, 1.0);
    i.uv = uv;
    NearOwnDir = true;
    NearDir = dir;
    OneFrom = from;
    OneTo = to;
    OneReach = 0.0;
    NearLooksMost = oneLook.x;
    Walked o = WalkLine(i);
    // (DEBUG, the joiner: a place walked with no look at all, and where its line and stretches lie, metres: words 10 to 16 of Sums.)
    [branch] if (NearLooked < 0.5)
    {
        float a, b, c, e;
        bool met = Slab(dir, a, b, c, e);
        NearCounts.InterlockedAdd(40, 1);
        NearCounts.InterlockedAdd(68, NearEnds.x > 0.0 ? 1u : 0u);
        NearCounts.InterlockedAdd(44, (uint)clamp(from, 0.0, 1e6));
        NearCounts.InterlockedAdd(48, (uint)clamp(to, 0.0, 1e6));
        NearCounts.InterlockedAdd(52, (uint)clamp(a, 0.0, 1e6));
        NearCounts.InterlockedAdd(56, (uint)clamp(b, 0.0, 1e6));
        NearCounts.InterlockedAdd(60, (uint)clamp(c, 0.0, 1e6));
        NearCounts.InterlockedAdd(64, (uint)clamp(e, 0.0, 1e6));
    }
    // (The middle of ALL the cloud on the line, not of its first body: the far cloud's air is reckoned from it (DrawAirShare). By the first body's,
    // a wisp in front of a bank took the bank's middle to the wisp, and the bank had too little air in front of it there: dark flecks, the joiner's, 2026-12-16.)
    float hides = NearHides(NearHid), middle = NearMiddle, first = NearHid > 1e-4 ? min(NearBegun / NearHid, middle) : middle;      // (the beginnings of its bodies, weighed: OneBegins)
    // (A place on the ball keeps its distances as in front of the ball along its line, near-far-plan.md 5.4; the walk's are from the camera.
    // The joiner's, 2026-12-16: without it the map put far cloud where the walk's middle, taken as in front of the ball, said, at the horizon far off.)
    [flatten] if (oneLook.w > 0.5 && MapLineBall > 0.0)
    {
        middle = MapLineBall - middle;
        first = MapLineBall - first;
    }
    bool good = all(isfinite(o.colour)) && all(isfinite(NearSums));
    return good ? NearPack(NearSums, NearWhere, hides, middle, first, NearCapped ? 2 : 1) : 0;
}

[numthreads(64, 1, 1)]
void CSNear(uint3 id : SV_DispatchThreadID)
{
    uint requested = OneArgs.Load(12);
    // Each dispatch has a separate list. The first batch also contains the far map.
    // Count once per nonempty dispatch, using spare words in the existing readback.
    [branch] if (id.x == 0 && requested > 0)
    {
        NearCounts.InterlockedAdd(72, 1u);
        NearCounts.InterlockedMax(76, requested);
        NearCounts.InterlockedAdd(80, requested - min(requested, DrawListMost));
    }
    if (id.x >= min(requested, DrawListMost))
        return;
    DrawEntry ask = DrawList[id.x];
    uint kind = ask.what >> 31;
    [branch] if (kind == 1)
    {
        uint slot = (ask.what >> 13) & 63;
        uint4 shot = MapAsked(ask);
        ShotOut[slot * DrawPlaces + (ask.what & 8191)] = shot;
        // What the photograph holds, for the plan (MapPlan.Told; words 64 + 3 slot on, the greatest of each over its places): how near its nearest cloud stands (1/km) and how far
        // its furthest goes (as far behind a line's middle as its beginning is in front of it; m), both from the camera and both as a float's bits, which for numbers over
        // nothing are in the same order as the numbers; and its tile + 1, so that the plan knows whose count this is. Only photographs of directions: by these the plan tells how
        // wrong one is once the camera has gone on (MapPlan.Gone). A place that hides less than a thirtieth is not seen to be out of place and does not count.
        [branch] if (oneLook.w > 0.5)
        {
            MapLeaf l = MapShots[slot];
            NearCounts.InterlockedMax(4 * (66 + 3 * slot), l.tile + 1u);
            float hides = f16tof32(shot.y >> 16);
            [branch] if (shot.w != 0u && MapDirs(l) && hides > 0.0333)
            {
                float middle = 1000.0 * f16tof32(shot.z) / hides, first = min(1000.0 * f16tof32(shot.z >> 16) / hides, middle);
                [branch] if (isfinite(middle) && isfinite(first) && middle > 0.0)
                {
                    NearCounts.InterlockedMax(4 * (64 + 3 * slot), asuint(1000.0 / max(first, 1.0)));
                    NearCounts.InterlockedMax(4 * (65 + 3 * slot), asuint(2.0 * middle - first));
                }
            }
        }
    }
    else
    {
        uint2 corner = uint2(ask.what & 4095, (ask.what >> 12) & 2047) - 16;
        OneAnswers r = OneAsked(ask, corner);
        // (Word 25 of the counts: near rays with an answer that is not a number. The lay shows the game's own picture wherever one of them reaches: Lay, Sky.cs.)
        if (!all(isfinite(r.a)) || !all(isfinite(r.b)) || !all(isfinite(r.c)) || !all(isfinite(r.d)))
            NearCounts.InterlockedAdd(100, 1);
        // (Two lots: all answers stand at their places among the finest corners.)
        [flatten] if (oneLast.w > 0.5)
            corner *= (uint)(16.0 / (float)(1u << ((ask.what >> 23) & 7u)) / oneLast.z + 0.5);
        OneToA[corner] = r.a;
        OneToB[corner] = r.b;
        OneToC[corner] = r.c;
        OneToD[corner] = r.d;
        OneToF[corner] = r.f;
        OneToEWalk[corner] = r.e;
    }

    NearCounts.InterlockedAdd(12 * kind, 1);
    NearCounts.InterlockedAdd(12 * kind + 4, (uint)NearLooked);
    if (NearCapped)
        NearCounts.InterlockedAdd(12 * kind + 8, 1);
    // (For a recording. Words 21 and 22: near rays that began inside cloud, and how many metres in, added up. Word 24: near rays whose cloud the game's own shadows took the sun from.)
    [branch] if (kind == 0 && NearBeganIn > 0.0)
    {
        NearCounts.InterlockedAdd(84, 1);
        NearCounts.InterlockedAdd(88, (uint)min(NearBeganIn, 1e5));
    }
    if (kind == 0 && NearShaded > 0.5)
        NearCounts.InterlockedAdd(96, 1);
}
