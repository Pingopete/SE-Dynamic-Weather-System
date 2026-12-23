// The near rays of the new drawing of the cloud (CloudDrawNear.cs runs these passes; the walk of each ray is CSNear, CloudDrawWalk.hlsl).
// Brought over from the trial OneFrame (branch night-one-frame) as it stood: step R0 of near-far-plan.md. Sky.cs puts this file in front of
// WalkLine where NEAR_RAYS is defined, and only then: no other shader has a letter of it.
//
// The cloud's picture from the rays of one frame, with nothing kept from the frame before (as in the trial).
//
// Rays stand at the corners of squares, sixteen pixels wide to begin with. A square whose four rays say the same is filled from them.
// One whose rays differ, or that a cloud must reach into because a ray only just went past it, is cut into four, down to the finest
// spacing asked for. What the new rays say is held against what the old corners foretold there: where that was right, it goes no
// further. The answers stand in a small picture for each spacing, one place for each corner there can be. Each is filled from the
// coarser one before it and has the new rays put in: so there is never a step between a fine square and a coarse one beside it,
// and the finest of them, read once for each pixel, is the cloud's whole picture.
//
// No ray knows of anything the game drew. It tells where on its line the cloud is (OneWalk.hlsl), and each pixel of the window takes
// the cloud that is in front of its own ship or hillside: so a ship half in cloud is cut as sharply as the game drew it, nothing of it
// gets into the cloud's picture, and there is nothing that has to be found again when it moves.

cbuffer One : register(b7)
{
    float4 oneSize;     // the window: pixels across and down, and one over each
    float4 oneGrid;     // x, y: how far left of and above the window the first corner stands, pixels; z: the spacing of this pass, pixels; w: the spacing before it (0: this is the widest)
    float4 oneMany;     // x, y: corners across and down at this spacing; z, w: at the one before it
    float4 oneRule;     // x: how far off what was foretold may be, in steps of 255 of the picture as shown; y: no square is left wider than so many metres at the cloud; z: how far from the planet's middle the layer of cloud ends; w: a pixel as an angle
    float4 oneLight;    // x: what light is multiplied by before it is judged; y: how bright what is behind the cloud may be, as judged; z: 1 = lightning about; w: 1 = the game drew something
    float4 oneLast;     // x, y: corners across and down at the finest spacing; z: the finest spacing, pixels; w: 1 = the rays go in two lots (CSNearPattern below), 0 = in one lot for each spacing, the widest first
    float4 oneTile;     // x, y: tiles across and down in OneSolids; z: how many pixels wide one is; w: -
    float4 oneRain;     // x, y: the rain's small picture, across and down (0: no rain); z: pixels to one of its cells; w: -
    float4 oneLook;     // x: the most looks a line may have (160); y: so many made-up lines of the map's kind at the head of the first lot, for proof R1 (0: none); z: how long each is, metres; w: -
    // The camera of the frame before, for the pattern (CSNearPattern): its three directions, and where it stood, from where the camera is now.
    float4 oneWasRight;   // w: how far left of the window the squares' first corner stood then, pixels
    float4 oneWasUp;      // w: how far above it
    float4 oneWasBack;    // w: 1 = there was such a frame
    float4 oneWasAt;      // w: how far off the cloud is that most of the window shows, metres (0: not known)
    float4 oneFirm;       // x: the tolerance for an outline, steps of 255 (oneRule.x is that for everything else); y: how wide the widest squares are, pixels; z: a second lot of fewer lines than this is not walked, w: current / previous lens extent
};

Texture2D<float4> OneA : register(t70);         // the whole line: light, how much it hides
Texture2D<float4> OneB : register(t71);         // where its cloud is, each times how much that body hides: the first body's beginning and middle, the rest's beginning and middle
Texture2D<float4> OneC : register(t72);         // the first body by itself: light, how much it hides
Texture2D<float4> OneD : register(t73);         // r: what share of the air on the line is in front of the cloud, times g, how much that counts for; b, a: how bright it shows on the screen before something dark, before something bright
Texture2D<float4> OneE : register(t74);         // how much of the map's far cloud shows past this line's near cloud: what is left to see where the map begins, times the share of the map that is there (NearGives): r where the furthest of the photographs round about begins, g where the nearest does; b: what this line kept between the two
Texture2D<float4> OneF : register(t75);         // r: 1000 over how far off its first cloud is (0: none); g: by how many pixels it missed the nearest cloud it went past; b: 1000 over how far off the first cloud is that it met or went close by (0: none); a: how far off what was foretold was
Texture2D<float2> OneSolids : register(t76);    // what the game drew, tile by tile, in the game's own numbers (more: nearer; 0: nothing): r the furthest, g the nearest
Texture2D<uint> OneCuts : register(t77);        // which squares were cut
ByteAddressBuffer OneArgs : register(t78);      // how many groups of rays there are to walk, 1, 1, and how many rays

// The list of lines to be walked (near-far-plan.md, 5.2): DrawEntry, DrawListMost and DrawPlaces are the contract's (Shaders/CloudDraw.hlsl, before this file).
//   (4 = 1 px is a spacing code of the near rays' own, only for trying.)
StructuredBuffer<DrawEntry> DrawList : register(t65);
Texture2D<float4> OneFall : register(t80);      // the rain: light, how much it hides
Texture2D<float4> OneFallAt : register(t81);    // r, g: where it begins and where its middle is, each times how much it hides
Texture2D<float4> OneFallLit : register(t82);   // lightning's light on it


// (The two lots: the rays' own answers, each at its corner's place among the corners of the finest spacing. ToldF.a: 1 where a ray of this frame stands. WasF: OneF of the widest squares, a frame ago.)
Texture2D<float4> ToldA : register(t90);
Texture2D<float4> ToldB : register(t91);
Texture2D<float4> ToldC : register(t92);
Texture2D<float4> ToldD : register(t93);
Texture2D<float4> ToldE : register(t94);
Texture2D<float4> ToldF : register(t95);
Texture2D<float4> WasF : register(t96);

RWTexture2D<float4> OneToA : register(u0);
RWTexture2D<float4> OneToB : register(u1);
RWTexture2D<float4> OneToC : register(u2);
RWTexture2D<float4> OneToD : register(u3);
RWTexture2D<float4> OneToF : register(u4);
RWTexture2D<float4> OneToE : register(u5);          // (while the pictures are filled, CSOneSpread)
RWTexture2D<float4> OneToEWalk : register(u7);      // (the same picture, for the walk: u5 and u6 are the counts and the map's answers there)
RWStructuredBuffer<DrawEntry> DrawListTo : register(u6);
RWByteAddressBuffer OneArgsTo : register(u7);

static const float3 OneWeigh = float3(0.3, 0.5, 0.2);

// The spacing code of a near ray's entry: 0 = 16 px, 1 = 8, 2 = 4, 3 = 2, 4 = 1.
uint NearCode(float step) { return (uint)clamp(round(log2(16.0 / step)), 0.0, 4.0); }

// How many of this pass's squares go into one of the pass before, each way: two or four.
uint OneInto() { return max((uint)(oneGrid.w / oneGrid.z + 0.5), 1); }

float OneLeast(float4 v) { return min(min(v.x, v.y), min(v.z, v.w)); }
float OneMost(float4 v) { return max(max(v.x, v.y), max(v.z, v.w)); }

// How bright light is on the screen, in steps of 255.
float OneShown(float light) { return pow(1.0 - exp(-1.6 * max(light, 0.0)), 1.0 / 2.2) * 255.0; }

// How far off something is that the game drew, by the game's own number for it.
float OneMetres(float raw, float stretch) { return raw > 0.0 ? abs(lens.w / (raw + lens.z)) * stretch : 1e9; }

// What share of a body of cloud lies in front of a place `z` along the line, if the body begins at `begins`, the middle of what is seen
// of it lies at `middle` and it hides `hides` in all: as if it were equally thick all the way through.
float OneUpTo(float begins, float middle, float hides, float z)
{
    float a = clamp(hides, 0.001, 0.998), left = 1.0 - a;
    float thick = (1.0 + log(left) * left / a) / max(middle - begins, 0.5);
    return saturate((1.0 - exp(-thick * max(z - begins, 0.0))) / a);
}

// The cloud in front of a place `z` along the line, from what the rays round about say.
float4 OneFront(float4 whole, float4 place, float4 body, float z)
{
    float4 seen = 0.0;
    float rest = max(whole.a - body.a, 0.0);
    [branch] if (body.a > 0.0005)
        seen = body * OneUpTo(place.x / body.a, place.y / body.a, body.a, z);
    [branch] if (rest > 0.0005)
    {
        float much = OneUpTo(place.z / rest, place.w / rest, rest / max(1.0 - body.a, 0.002), z);
        seen += float4(max(whole.rgb - body.rgb, 0.0), rest) * much;
    }

    return seen;
}

// ---- what the game drew, tile by tile ----

float2 PSOneTile(VOut i) : SV_Target0
{
    float2 first = floor(i.pos.xy) * 4.0, o = float2(1e30, 0.0);
    [unroll] for (int n = 0; n < 4; n++)
    {
        float4 d = Depth.Gather(Exact, (first + 1.0 + 2.0 * float2(n & 1, n >> 1)) * oneSize.zw);
        o = float2(min(o.x, OneLeast(d)), max(o.y, OneMost(d)));
    }

    return o;
}

float2 PSOneTiles(VOut i) : SV_Target0
{
    float2 at = (floor(i.pos.xy) * 2.0 + 1.0) / oneTile.xy;
    return float2(OneLeast(OneSolids.GatherRed(Exact, at)), OneMost(OneSolids.GatherGreen(Exact, at)));
}

// ---- which squares are cut ----

RWTexture2D<uint> OneCutTo : register(u0);

// How far apart four lines are that end at `z`.
float OneApart(int2 at, float z)
{
    float4 dark, bright;
    [unroll] for (int n = 0; n < 4; n++)
    {
        int3 c = int3(at + int2(n & 1, n >> 1), 0);
        float4 seen = OneFront(OneA.Load(c), OneB.Load(c), OneC.Load(c), z);
        float lit = dot(seen.rgb, OneWeigh) * oneLight.x;
        dark[n] = OneShown(lit);
        bright[n] = OneShown(lit + (1.0 - seen.a) * oneLight.y);
    }

    return max(OneMost(dark) - OneLeast(dark), OneMost(bright) - OneLeast(bright));
}

[numthreads(8, 8, 1)]
void CSOneCut(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy + 1 >= (uint2)oneMany.xy))
        return;
    if (oneGrid.w > 0.5 && OneCuts.Load(int3(id.xy / OneInto(), 0)) == 0)
    {
        OneCutTo[id.xy] = 0;
        return;
    }

    // (Two lots: a square whose corners have no rays yet, because nobody wanted them a frame ago, cannot be judged. The square it lies in was cut only now: this one is taken to
    // want cutting as well, so that what comes into view has corners two sizes closer at once, and the rest of them a frame later. 2: taken so, and not judged.)
    bool lots = oneLast.w > 0.5, held = false;
    [branch] if (lots)
    {
        uint wide = (uint)(oneGrid.z / oneLast.z + 0.5);
        [branch] if (oneGrid.w > 0.5)
        {
            uint2 at = id.xy * wide;
            if (min(min(ToldF.Load(int3(at, 0)).a, ToldF.Load(int3(at + uint2(wide, 0), 0)).a), min(ToldF.Load(int3(at + uint2(0, wide), 0)).a, ToldF.Load(int3(at + wide, 0)).a)) < 0.5)
            {
                OneCutTo[id.xy] = OneCuts.Load(int3(id.xy / OneInto(), 0)) == 1 ? 2 : 0;
                return;
            }
        }

        held = ToldF.Load(int3(id.xy * wide + wide / 2, 0)).a > 0.5;     // (it was cut a frame ago)
    }

    float2 four = (id.xy + 1.0) / oneMany.xy;       // (the place in the pictures where a square's four corners meet)
    float4 dark = OneD.GatherBlue(Exact, four), bright = OneD.GatherAlpha(Exact, four);
    float4 firsts = OneF.GatherRed(Exact, four), by = OneF.GatherGreen(Exact, four), past = OneF.GatherBlue(Exact, four), off = OneF.GatherAlpha(Exact, four);
    float apart = max(OneMost(dark) - OneLeast(dark), OneMost(bright) - OneLeast(bright));
    float nearest = 1000.0 / max(OneMost(firsts), 1e-6);

    float2 middle = (id.xy + 0.5) * oneGrid.z - oneGrid.xy;
    float stretch;
    float3 dir = Line(middle * oneSize.zw, stretch);
    float ends = 1e9;
    [branch] if (oneLight.w > 0.5)
    {
        // Something solid in the square. Its pixels see the cloud in front of that and no more, so that is what has to agree: in front of the furthest of it, of the nearest, and half way between.
        // (And where sky shows beside it, the whole of the line as well.)
        float2 tile = middle / (oneTile.xy * oneTile.z);
        float begins = OneMetres(OneMost(OneSolids.GatherGreen(Exact, tile)), stretch);
        ends = OneMetres(OneLeast(OneSolids.GatherRed(Exact, tile)), stretch);
        [branch] if (begins < 1e8)
        {
            if (ends < 1e8)
                apart = 0.0;
            [branch] if ((ends < 1e8 ? ends : begins) > nearest)
            {
                apart = max(apart, OneApart(id.xy, begins));
                [branch] if (ends < 1e8)
                    apart = max(apart, max(OneApart(id.xy, ends), OneApart(id.xy, 0.5 * (begins + ends))));
            }
        }
    }

    // Cloud that stands nearer than what its corners found, close enough to reach into the square. (Only where the corners have not caught it themselves.)
    bool4 missed = past > 0.0 && by < 0.75 * oneGrid.z && past * ends > 1000.0;
    // Avoid a fourfold change in tolerance for a tiny prediction error.
    // Keep already refined edges a little longer when the camera moves.
    float confidence = 1.0 - smoothstep(0.35, 0.65, OneMost(off) / max(oneRule.x, 1e-4));
    // (An outline, where some of the four have the world behind them and others hardly any of it, or where one cloud stands in front of another, has a tolerance of its own, half as much:
    // a wavy edge is seen at once, a lump a little too smooth is not. And when there is too much to do the surfaces get coarser first.)
    float rule = oneRule.x;
    [branch] if (lots)
    {
        float4 hide = OneA.GatherAlpha(Exact, four);
        rule = lerp(rule, min(rule, oneFirm.x), max(smoothstep(0.1, 0.4, OneMost(hide) - OneLeast(hide)), smoothstep(0.1, 0.3, 1.0 - OneLeast(firsts) / max(OneMost(firsts), 1e-6)))) * (held ? 0.8 : 1.0);
    }
    bool cut = apart > (1.0 + 3.0 * confidence) * rule || confidence < (held ? 0.65 : 0.5) && any(missed) && oneGrid.z > 2.5 && (all(missed) || oneGrid.z > 4.5);

    // And no square so wide that a small cloud could stand in it unseen: by where its middle line comes down into the layer of cloud, or meets cloud.
    if (!cut)
    {
        float2 layer = Meets(dir, oneRule.z);
        if (layer.y > layer.x && layer.x > 0.0)
            nearest = min(nearest, layer.x);
        cut = nearest < 1e8 && nearest < ends && oneGrid.z > 1.42 * max(oneRule.y / (nearest * oneRule.w), 0.5);
    }

    OneCutTo[id.xy] = cut ? 1 : 0;
}

// ---- the next spacing: filled from the one before, and which of its corners want rays of their own ----

[numthreads(8, 8, 1)]
void CSOneSpread(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)oneMany.xy))
        return;
    float2 goes = 0.0;      // from where to where the new ray is walked
    // (Two lots: where a ray of this frame stands, its own answer, and how far off that is from what the wider squares foretold there.)
    bool lots = oneLast.w > 0.5;
    if (lots && oneTile.w > 0.5 && OneArgs.Load(0) == 0)       // (filling again after the second lot, and there was none)
        return;
    [branch] if (lots)
    {
        int3 own = int3(id.xy * (uint)(oneGrid.z / oneLast.z + 0.5), 0);
        float4 told = ToldF.Load(own);
        [branch] if (told.a > 0.5)
        {
            float4 d = ToldD.Load(own);
            float off = 1000.0;
            [branch] if (oneGrid.w > 0.5)
            {
                float2 foretold = OneD.SampleLevel(Smooth, (id.xy / (float)OneInto() + 0.5) / oneMany.zw, 0).ba;
                off = all(id.xy % OneInto() == 0) ? 0.0 : max(abs(foretold.x - d.z), abs(foretold.y - d.w));
            }

            OneToA[id.xy] = ToldA.Load(own);
            OneToB[id.xy] = ToldB.Load(own);
            OneToC[id.xy] = ToldC.Load(own);
            OneToD[id.xy] = d;
            OneToE[id.xy] = ToldE.Load(own);
            OneToF[id.xy] = float4(told.rgb, off);
            return;
        }
    }

    [branch] if (oneGrid.w > 0.5)
    {
        uint into = OneInto();
        float2 at = (id.xy / (float)into + 0.5) / oneMany.zw;
        OneToA[id.xy] = OneA.SampleLevel(Smooth, at, 0);
        OneToB[id.xy] = OneB.SampleLevel(Smooth, at, 0);
        OneToC[id.xy] = OneC.SampleLevel(Smooth, at, 0);
        OneToD[id.xy] = OneD.SampleLevel(Smooth, at, 0);
        OneToE[id.xy] = OneE.SampleLevel(Smooth, at, 0);
        int2 square = id.xy / into, over = id.xy % into;
        float4 own = OneF.Load(int3(square, 0));
        if (over.x + over.y == 0)
        {
            OneToF[id.xy] = float4(own.rgb, 0.0);
            return;
        }

        // Where on their lines the four rays round about met cloud, or came close to it: the first such place of any, and the last. A ray between them is walked from there to there, and not all the way again.
        // (A ray that ended in thick cloud does not know what is behind that. If all four did, the new one goes to the end.)
        float2 four = (square + 1.0) / oneMany.zw;
        float first = max(OneMost(OneF.GatherRed(Exact, four)), OneMost(OneF.GatherBlue(Exact, four)));
        OneToF[id.xy] = float4(OneMost(OneF.GatherRed(Exact, four)), own.g, OneMost(OneF.GatherBlue(Exact, four)), 0.0);
        // (Where the rays round about ended is not handed on any more: the walk's pictures are five, so that it writes no more than seven views. A new ray goes to the end of its line.)
        goes = float2(first > 0.0 ? 970.0 / first - 10.0 : 0.0, 0.0);
        uint cut = OneCuts.Load(int3(square, 0));
        if (over.x == 0)
            cut |= OneCuts.Load(int3(square - int2(1, 0), 0));
        if (over.y == 0)
            cut |= OneCuts.Load(int3(square - int2(0, 1), 0));
        if (cut == 0 || lots && oneTile.w > 0.5)       // (oneTile.w: the second lot is walked, this only fills)
            return;
    }

#ifdef ONE_WHOLE
    goes = 0.0;             // (for trying: every ray from its beginning to its end)
#endif
    // No further than the furthest thing that the game drew in any of the squares it is a corner of. (The tiles are twice as wide as the squares: the four round the corner hold all of them.)
    [branch] if (oneLight.w > 0.5)
    {
        float2 place = id.xy * oneGrid.z - oneGrid.xy;
        float stretch;
        Line(place * oneSize.zw, stretch);
        float ends = OneMetres(OneLeast(OneSolids.GatherRed(Exact, place / (oneTile.xy * oneTile.z))), stretch);
        if (ends < 1e8)
            goes.y = min(goes.y > 0.0 ? goes.y : 1e9, ends * 1.03 + 10.0);
    }

    uint n, most;
    OneArgsTo.InterlockedAdd(12, 1, n);
    if (n >= DrawListMost)
        return;
    OneArgsTo.InterlockedMax(0, n / 64 + 1, most);
    DrawEntry e;
    e.what = (NearCode(oneGrid.z) << 23) | ((id.y + 16) << 12) | (id.x + 16);
    e.from = max(goes.x, 0.0);
    e.to = goes.y > 0.0 ? goes.y : 1e9;
    e.spare = 0;
    DrawListTo[n] = e;
}

// ---- the two lots ----
//
// A lot of rays takes as long as its longest line, however few they are: four lots one after the other, each waiting for the last to say where the next is wanted,
// were most of what the near rays took. So the rays go in two. The first has every ray that was wanted a frame ago, of all spacings at once. Then the squares are judged by
// this frame's rays alone, as before, and what turns out to be wanted besides is asked for in the next frame's first lot; only if that is much, after a jump or a sudden start, is
// there a second lot in this one (CSNearEnough: a lot of a few thousand lines takes as long as the first, and made no difference that could be measured). What is handed on from one frame to the next is only which squares were
// cut, and roughly how far off the nearest cloud was: no light and no shape, so nothing can smear.

// Where a place of the window was a frame ago, pixels, if what is seen there is so far off. x under -1e5: behind the camera.
float2 NearWas(float2 p, float far)
{
    float stretch;
    float3 at = Line(p * oneSize.zw, stretch) * far - oneWasAt.xyz;
    float3 was = float3(dot(at, oneWasRight.xyz), dot(at, oneWasUp.xyz), -dot(at, oneWasBack.xyz));
    if (was.z < 0.1)
        return -1e6;
    return (float2(was.x, -was.y) / was.z / lens.xy * oneFirm.w * 0.5 + 0.5) * oneSize.xy;
}

// How far off the nearest cloud was round a place of the window a frame ago, as a thousand over its metres (0: none).
float NearWasAt(float2 was)
{
    int2 at = int2(floor((was + float2(oneWasRight.w, oneWasUp.w)) / oneFirm.y + 0.5));
    float most = 0.0;
    [unroll] for (int n = 0; n < 9; n++)
    {
        float4 f = WasF.Load(int3(at + int2(n % 3, n / 3) - 1, 0));
        most = max(most, max(f.r, f.b));
    }

    return most;
}

// Which squares of this spacing were cut a frame ago, where they are now. (OneCuts: a frame ago, of this spacing; OneCutsNow: of the wider ones, carried here already.)
Texture2D<uint> OneCutsNow : register(t97);

[numthreads(8, 8, 1)]
void CSNearPattern(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy + 1 >= (uint2)oneMany.xy))
        return;
    uint cut = 0;
    [branch] if (oneWasBack.w > 0.5 && (oneGrid.w < 1.5 || OneCutsNow.Load(int3(id.xy / (uint)(oneGrid.w / oneGrid.z + 0.5), 0)) != 0))
    {
        float2 p = (id.xy + 0.5) * oneGrid.z - oneGrid.xy;
        float at = NearWasAt(NearWas(p, oneWasAt.w > 0.0 ? oneWasAt.w : 1e5));
        float2 was = NearWas(p, at > 0.0 ? 1000.0 / at : oneWasAt.w > 0.0 ? oneWasAt.w : 1e5);
        int2 square = int2(floor((was + float2(oneWasRight.w, oneWasUp.w)) / oneGrid.z));
        if (all(square >= 0) && all(square + 1 < (int2)oneMany.xy))
            cut = OneCuts.Load(int3(square, 0)) != 0 ? 1 : 0;
    }

    OneCutTo[id.xy] = cut;
}

// Whether the second lot is worth its while.
[numthreads(1, 1, 1)]
void CSNearEnough(uint3 id : SV_DispatchThreadID)
{
    if (OneArgsTo.Load(12) < (uint)oneFirm.z)
        OneArgsTo.Store(0, 0);
}

// The first lot's rays of one spacing. (OneCutsNow: the wider squares' pattern.)
[numthreads(8, 8, 1)]
void CSNearWish(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)oneMany.xy))
        return;
    float2 goes = 0.0, place = id.xy * oneGrid.z - oneGrid.xy;
    [branch] if (oneGrid.w > 0.5)
    {
        uint into = OneInto();
        int2 square = id.xy / into, over = id.xy % into;
        if (over.x + over.y == 0)
            return;
        uint cut = OneCutsNow.Load(int3(square, 0));
        if (over.x == 0)
            cut |= OneCutsNow.Load(int3(square - int2(1, 0), 0));
        if (over.y == 0)
            cut |= OneCutsNow.Load(int3(square - int2(0, 1), 0));
        if (cut == 0)
            return;
        // (It begins where a frame ago the widest squares' rays round about came near to cloud, less a tenth, less what the camera has gone.)
        float at = NearWasAt(NearWas(place, oneWasAt.w > 0.0 ? oneWasAt.w : 1e5));
        goes.x = at > 0.0 ? 900.0 / at - 20.0 - 2.0 * length(oneWasAt.xyz) : 0.0;
    }

    [branch] if (oneLight.w > 0.5)
    {
        float stretch;
        Line(place * oneSize.zw, stretch);
        float ends = OneMetres(OneLeast(OneSolids.GatherRed(Exact, place / (oneTile.xy * oneTile.z))), stretch);
        if (ends < 1e8)
            goes.y = ends * 1.03 + 10.0;
    }

    uint n, most;
    OneArgsTo.InterlockedAdd(12, 1, n);
    if (n >= DrawListMost)
        return;
    OneArgsTo.InterlockedMax(0, n / 64 + 1, most);
    DrawEntry e;
    e.what = (NearCode(oneGrid.z) << 23) | ((id.y + 16) << 12) | (id.x + 16);
    e.from = max(goes.x, 0.0);
    e.to = goes.y > 0.0 ? goes.y : 1e9;
    e.spare = 0;
    DrawListTo[n] = e;
}

// For proof R1: so many made-up entries of the map's kind at the head of the list, before the near rays of the first lot are put after them.
[numthreads(64, 1, 1)]
void CSNearDummy(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)oneLook.y)
        return;
    DrawEntry e;
    e.what = 0x80000000 | ((id.x / DrawPlaces % 40) << 13) | (id.x % DrawPlaces);
    e.from = 0.0;
    e.to = 0.0;
    e.spare = 0;
    DrawListTo[id.x] = e;
}

// How far off the first cloud of the widest squares' rays is: so many of them in each quarter of a doubling. (The middle one says how far the squares are to go along with the cloud. It is read back some frames later.)
[numthreads(8, 8, 1)]
void CSOneFar(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)oneMany.xy))
        return;
    float at = OneF.Load(int3(id.xy, 0)).r;
    if (at > 0.0)
        OneArgsTo.InterlockedAdd(4 * (uint)clamp(log2(1000.0 / at) * 8.0, 0.0, 191.0), 1);
}

float SkyOpacity(float nearOpacity, float2 pos, float2 at)
{
    [branch] if (cutUse.z < 0.5 || nearOpacity >= 1.0) return nearOpacity;
    int3 px = int3(min(pos, oneSize.xy - 1.0), 0);
    float opacity = FarLight.Load(px).a;
    [branch] if (!(opacity > 0.002) || !isfinite(opacity)) return nearOpacity;
    float4 past = OneE.SampleLevel(Smooth, at, 0);
    float2 weight = FarDistance.Load(px).zw;
    return saturate(nearOpacity + FarOpacity(opacity, past, saturate(weight.x / max(weight.y, 1e-4))));
}

// ---- the rain, by itself ----

struct OneRained { float4 rain : SV_Target0; float4 at : SV_Target1; float4 flash : SV_Target2; };

OneRained PSOneRain(VOut i)
{
    OneRained o;
    i.uv = i.pos.xy * oneRain.z * oneSize.zw;       // (its cells are so many pixels wide, whether or not the window is a whole number of them across)
    Rained r = RainOnly(i);
    // (And the dust in the air, behind the rain: DustAir.hlsl. It needs no rain: this is drawn while there is dust too, CloudDrawNear.cs.)
    [branch] if (dusty.x > 0.0)
        DustOn(i, r);
    // RainOnly has already resolved visibility. Add only the exposed drift light here.
    [branch] if (drifty.x > 0.001)
        DriftOn(i, r);
    o.rain = r.rain;
    o.at = float4(float2(max(OneRainAt, 0.0), max(r.more.a * scaled.z, 0.5)) * r.rain.a, blowingNow.hides, weatherEnd);
    o.flash = float4(r.more.rgb, 0.0);
    return o;
}

// Carry the endpoint even for empty rays. Never let the light, opacity
// and first two distance moments come from different sides of an edge.
float FallMatch(float a, float b)
{
    return 1.0 - smoothstep(0.025, 0.12, abs(a-b) / max(min(a,b), 4.0));
}

OneRained PSOneRainSoft(VOut i)
{
    int2 cell = int2(i.pos.xy);
    float z = OneFallAt.Load(int3(cell, 0)).w;
    OneRained o = (OneRained)0;
    float sum = 0.0;
    bool drift = drifty.x > 0.001 && nearAt.w > 1.0;
    // Centred 1 2 2 2 1 gives every phase of the 4x4 jitter equal weight.
    // For powder use a smoother binomial kernel. Centre is always valid.
    [loop] for (int y = -2; y <= 2; ++y)
    [unroll] for (int x = -2; x <= 2; ++x)
    {
        int2 d = int2(x, y);
        int3 p = int3(clamp(cell + d, 0, int2(oneRain.xy) - 1), 0);
        float4 a = OneFallAt.Load(p);
        float2 k = drift ? 6.0 - 2.0 * abs(d) - step(1.5, abs(d)) : 2.0 - step(1.5, abs(d));
        float w = k.x * k.y * FallMatch(z, a.w);
        sum += w;
        o.rain += OneFall.Load(p) * w;
        o.at.xyz += a.xyz * w;
        if (oneLight.z > 0.5) o.flash += OneFallLit.Load(p) * w;
    }
    float norm = rcp(max(sum, 1e-5));
    o.rain *= norm;
    o.at = float4(o.at.xyz * norm, z);
    o.flash *= norm;
    return o;
}

#ifdef RAIN_WIDE
// The two of these for cells wider than at the top of "Rain volume detail" (oneRain.w 1). (In this part of the text, which only the shaders have that draw by it: CloudDrawNear.cs, DrawText.)
//
// Ground seen at a slant is further off by a tenth and more from one such row of cells to the next, long before the horizon. Taken for the break between one thing and another, no row was
// softened with the next nor blended into it, and the ground there had steps across it as high as the cells. But one over the distance goes evenly across any flat face, and at a break it does not.
OneRained PSOneRainSoftWide(VOut i)
{
    int2 cell = int2(i.pos.xy), most = int2(oneRain.xy) - 1;
    float z = OneFallAt.Load(int3(cell, 0)).w, e = 1.0 / max(z, 1e-3);
    float4 round4;
    [unroll] for (int n = 0; n < 4; n++)
        round4[n] = 1.0 / max(OneFallAt.Load(int3(clamp(cell + (n < 2 ? int2(2 * n - 1, 0) : int2(0, 2 * n - 5)), 0, most), 0)).w, 1e-3);
    float2 goes = 0.5 * (round4.yw - round4.xz);
    goes *= step(abs(round4.xz + round4.yw - 2.0 * e), 0.1 * e);
    bool drift = drifty.x > 0.001 && nearAt.w > 1.0, flat1 = all(goes == 0.0);
    OneRained o = (OneRained)0;
    float sum = 0.0;
    [loop] for (int y = -2; y <= 2; ++y)
    [unroll] for (int x = -2; x <= 2; ++x)
    {
        int2 d = int2(x, y);
        int3 p = int3(clamp(cell + d, 0, most), 0);
        float4 a = OneFallAt.Load(p);
        float2 k = drift ? 6.0 - 2.0 * abs(d) - step(1.5, abs(d)) : 2.0 - step(1.5, abs(d));
        float w = k.x * k.y * FallMatch(flat1 ? z : 1.0 / max(e + dot(goes, d), 1e-9), a.w);
        sum += w;
        o.rain += OneFall.Load(p) * w;
        o.at.xyz += a.xyz * w;
        if (oneLight.z > 0.5) o.flash += OneFallLit.Load(p) * w;
    }
    float norm = rcp(max(sum, 1e-5));
    o.rain *= norm;
    o.at = float4(o.at.xyz * norm, z);
    o.flash *= norm;
    return o;
}

OneRained FallAtPixelWide(float2 pos, float z, bool struck)
{
    float2 grid = pos / oneRain.z - 0.5, part = frac(grid);
    int2 base = int2(floor(grid)), most = int2(oneRain.xy) - 1;
    float4 k4 = float4((1.0 - part.x) * (1.0 - part.y), part.x * (1.0 - part.y), (1.0 - part.x) * part.y, part.x * part.y);
    float4 ends;
    [unroll] for (int n = 0; n < 4; n++)
        ends[n] = OneFallAt.Load(int3(clamp(base + int2(n & 1, n >> 1), 0, most), 0)).w;
    float e = 1.0 / max(z, 1e-3), across = dot(k4, 1.0 / max(ends, 1e-3));
    OneRained o = (OneRained)0;
    [branch] if (abs(across - e) <= 0.03 * max(e, across) || OneLeast(ends) > 1e6 && z > 1e6)
    {
        float2 uv = pos / oneRain.z / oneRain.xy;
        o.rain = OneFall.SampleLevel(Smooth, uv, 0);
        o.at = OneFallAt.SampleLevel(Smooth, uv, 0);
        if (struck) o.flash = OneFallLit.SampleLevel(Smooth, uv, 0);
        return o;
    }

    // At a break: the cells of the four, and then of the twelve round them, that end at the same thing.
    float sum = 0.0;
    [unroll] for (int m = 0; m < 4; m++)
    {
        float w = k4[m] * FallMatch(z, ends[m]);
        int3 p = int3(clamp(base + int2(m & 1, m >> 1), 0, most), 0);
        o.rain += OneFall.Load(p) * w;
        o.at += OneFallAt.Load(p) * w;
        if (struck) o.flash += OneFallLit.Load(p) * w;
        sum += w;
    }
    int3 like = int3(clamp(base, 0, most), 0);
    [branch] if (sum <= 1e-5)
    {
        // (And if none does, the one whose end is the least past it, which has all the rain before it and is cut to it as the rest is: one that ends short of it has too little, and left a bright spot.)
        float worst = 1e9;
        [loop] for (int j = 0; j < 16; j++)
        {
            int2 d = int2(j & 3, j >> 2) - 1;
            int3 p = int3(clamp(base + d, 0, most), 0);
            float4 a = OneFallAt.Load(p);
            float w = FallMatch(z, a.w) / (1.0 + dot(part - d, part - d)), off = a.w >= z ? a.w / z : 8.0 * z / max(a.w, 0.1);
            [flatten] if (off < worst) { worst = off; like = p; }
            o.rain += OneFall.Load(p) * w;
            o.at += a * w;
            if (struck) o.flash += OneFallLit.Load(p) * w;
            sum += w;
        }
    }
    [branch] if (sum <= 1e-5)
    {
        o.rain = OneFall.Load(like);
        o.at = OneFallAt.Load(like);
        o.flash = struck ? OneFallLit.Load(like) : 0.0;
        return o;
    }
    o.rain /= sum;
    o.at /= sum;
    o.flash /= sum;
    return o;
}
#endif
// Regular surfaces use hardware interpolation. At a break, use only walks
// reaching this surface. If a branch falls between all four walks, retain
// their moments for the per-pixel truncation below.
OneRained FallAtPixel(float2 pos, float z, bool struck)
{
#ifdef RAIN_WIDE
    [branch] if (oneRain.w > 0.5)
        return FallAtPixelWide(pos, z, struck);
#endif
    float2 grid = pos / oneRain.z;
    float2 uv = grid / oneRain.xy;
    float4 ends = OneFallAt.GatherAlpha(Smooth, uv);
    OneRained o = (OneRained)0;
    [branch] if (max(abs(z - OneMost(ends)), abs(z - OneLeast(ends))) > 0.025 * max(min(z, OneLeast(ends)), 4.0))
    {
        float2 part = frac(grid - 0.5);
        int2 base = int2(floor(grid - 0.5));
        float sum = 0.0;
        [unroll] for (int i = 0; i < 4; ++i)
        {
            int2 d = int2(i & 1, i >> 1);
            int3 p = int3(clamp(base + d, 0, int2(oneRain.xy) - 1), 0);
            float4 a = OneFallAt.Load(p);
            float2 k = lerp(1.0 - part, part, d);
            float w = k.x * k.y * FallMatch(z, a.w);
            o.rain += OneFall.Load(p) * w;
            o.at += a * w;
            if (struck) o.flash += OneFallLit.Load(p) * w;
            sum += w;
        }
        // A narrow gap or a single twig can miss all four samples. Look
        // one ring farther out before falling back to the depth moments.
        [branch] if (sum <= 1e-5)
        {
            [loop] for (int j = 0; j < 16; j++)
            {
                int2 d = int2(j & 3, j >> 2) - 1;
                if (all(d >= 0) && all(d <= 1)) continue;
                int3 p = int3(clamp(base + d, 0, int2(oneRain.xy) - 1), 0);
                float4 a = OneFallAt.Load(p);
                float w = FallMatch(z, a.w) / (1.0 + dot(part - d, part - d));
                o.rain += OneFall.Load(p) * w;
                o.at += a * w;
                if (struck) o.flash += OneFallLit.Load(p) * w;
                sum += w;
            }
        }
        if (sum > 1e-5)
        {
            o.rain /= sum;
            o.at /= sum;
            o.flash /= sum;
            return o;
        }
    }
    o.rain = OneFall.SampleLevel(Smooth, uv, 0);
    o.at = OneFallAt.SampleLevel(Smooth, uv, 0);
    if (struck) o.flash = OneFallLit.SampleLevel(Smooth, uv, 0);
    return o;
}

// Check direct sunlight where each visible chord actually lies. Two plumes
// on one ray can be on opposite sides of a ridge. Ridge raises its starting
// point to clear coarse ground, so test the planet at the original height.
float SummitSun(float3 p)
{
    float3 rel = p - planet.xyz;
    float r = max(length(rel), 1.0);
    float tangent = sqrt(max(0.0, (r - tuneF.y) * (r + tuneF.y)));
    float open = smoothstep(-0.005, 0.005, (dot(rel, sun.xyz) + tangent) / r);
    [branch] if (open <= 0.0) return 0.0;
    open *= 1.0 - Ridge(p, 12);
    [branch] if (open > 0.0 && tuneC.w > 0.5)
        open *= VolumeSun(p, true);
    return open;
}

// One analytic chord per binned plume. Mass, distance moment and sunlit mass.
float3 SummitMass(float2 uv, float3 dir, float solid)
{
    int2 tile = clamp(int2(uv * float2(64,36)), int2(0,0), int2(63,35));
    uint4 words = (uint4)RidgePlumes.Load(int3(tile.x,tile.y+2,0));
    uint2 bits = words.xz | (words.yw << 16);
    float mass = 0.0, weighted = 0.0, litMass = 0.0;
    [loop] while ((bits.x | bits.y) != 0u)
    {
        uint n;
        if (bits.x != 0u) { n = firstbitlow(bits.x); bits.x &= bits.x - 1u; }
        else { n = 32u + firstbitlow(bits.y); bits.y &= bits.y - 1u; }
        float4 src = RidgePlumes.Load(int3(n,0,0)), wind = RidgePlumes.Load(int3(n,1,0));
        float3 up = normalize(src.xyz - planet.xyz), side = cross(up, wind.xyz);
        float4 profile = RidgePlumes.Load(int3(n,38,0));
        float3 extent = float3(wind.w, profile.yz);
        float3 centre = src.xyz + wind.xyz * profile.w + up * (extent.z * ridgeFlow.y);
        float3 eye = -float3(dot(centre,wind.xyz),dot(centre,side),dot(centre,up)) / extent;
        float3 ray = float3(dot(dir,wind.xyz),dot(dir,side),dot(dir,up)) / extent;
        float2 span = PlumeInterval(eye, ray, solid);
        [branch] if (span.y <= span.x) continue;
        float t = 0.5 * (span.x + span.y);
        float3 q = eye + t * ray;
        float phase = profile.x;
        float grain = WsGustNoise(q * float3(2.5,2,2) - float3(phase,0,0),64u);
        float core = saturate(1.0 - dot(q,q));
        float w = src.w * core * (1.0 - 0.55 * q.x) * smoothstep(0.1,0.85,grain)
            * min((span.y - span.x) / extent.y, 2.0) * 0.42
            * smoothstep(0.4 * ridgeFlow.x, 0.8 * ridgeFlow.x, t);
        [branch] if (w > 0.0)
            litMass += w * SummitSun(dir * t);
        mass += w;
        weighted += w * t;
    }
    return float3(mass, weighted, litMass);
}

void SummitSnow(float2 uv, float3 dir, float solid, inout float4 cloud, inout float share, inout float cloudAt)
{
    float3 sum = SummitMass(uv, dir, solid);
    float mass = sum.x;
    [branch] if (mass < 0.001) return;
    float t = sum.y / mass;
    float3 rel = dir * t - planet.xyz;
    float shade = ShadeAt(dir * t, 2, false, 0.5);
    float open = saturate(sum.z / mass);
    float3 light = (Sunlight(rel) * (open * exp(-shade)) + 2.0 * LitUnder(rel, 0.0, shade))
        * (tuneG.x * 0.25 / 1.1) * sunGives.rgb * nearNorth.w * AirShowsTo(dir,uv,t);
    float opacity = 1.0 - exp(-mass);
    float front = cloudAt > 0.0 ? smoothstep(-100.0,100.0,cloudAt - t) : 0.0;
    float keep = 1.0 - opacity * front;
    float snow = opacity * (1.0 - cloud.a * (1.0 - front));
    cloud = cloud * keep + float4(light,1.0) * snow;
    float fraction = snow / max(cloud.a,1e-6);
    share = lerp(share, DrawAirShare(uv,dir,t), fraction);
    cloudAt = lerp(cloudAt, t, fraction);
}

// ---- for one pixel of the window: everything PSDraw wants to know ----
//
// `solid`: how far off what the game drew there is (from 1e8 on: nothing). The cloud and the rain handed back are what is in front of
// that. `air`: the air in front of them both, with what is between the two seen past the nearer; `behind`: the air beyond, and how much
// of the world shows through all of it. `cloudAt`: how far off the middle of the cloud is.
#ifdef NEAR_STRUCK
static float3 struckAt = 0.0, struckHides = 0.0;        // the near rays' first body, the rest of their cloud, and the map's
#endif
void OneTake(float2 pos, float2 uv, float3 dir, float solid, out float4 cloud, out float4 rain, out float rainAt, out float4 air, out float4 behind, out float3 flash, out float3 rainFlash, out float cloudAt, out float driftOpacity)
{
    driftOpacity = 0.0;
    rain = 0.0; rainAt = 0.0; air = float4(0.0, 0.0, 0.0, 1.0); behind = float4(0.0, 0.0, 0.0, 1.0); flash = 0.0; rainFlash = 0.0; cloudAt = 0.0;
    bool firm = solid < 1e8, struck = oneLight.z > 0.5;
    float2 at = ((pos + oneGrid.xy) / oneLast.z + 0.5) / oneLast.xy;
    cloud = OneA.SampleLevel(Smooth, at, 0);
    float2 part = OneD.SampleLevel(Smooth, at, 0).rg;
    float share = part.g > 0.003 ? saturate(part.r / part.g) : 0.5, lost = 1.0;
    [branch] if ((firm || struck || oneRain.x > 0.5 || ridgeFlow.w > 0.0) && cloud.a > 0.002)
    {
        float4 place = OneB.SampleLevel(Smooth, at, 0), body = OneC.SampleLevel(Smooth, at, 0);
        cloudAt = (place.y + place.w) / cloud.a;
#ifdef NEAR_STRUCK
        float before = cloud.a;     // (all of it, also what is behind something solid)
#endif
        [branch] if (firm)
        {
            float all = cloud.a;
            cloud = OneFront(cloud, place, body, solid);
            lost = cloud.a / all;
        }
#ifdef NEAR_STRUCK
        // (For the flash's light: how much each of the two bodies hides here, and how far off its middle is, km.)
        float rest = max(before - body.a, 0.0), seen = body.a > 0.0005 ? body.a : 0.0;
        struckAt.x = place.y * 0.001 / max(body.a, 1e-4);
        struckAt.y = rest > 0.0005 ? place.w * 0.001 / rest : struckAt.x;
        [branch] if (firm && seen > 0.0)
            seen *= OneUpTo(place.x / body.a, place.y / body.a, body.a, solid);
        struckHides.xy = float2(min(seen, cloud.a), max(cloud.a - seen, 0.0));
#endif
    }

    // The map's far cloud behind the near one (the joiner's, Shaders/CloudDrawLay.hlsl; nothing while the map is off).
#ifdef NEAR_STRUCK
    float nearAt = cloudAt, nearHides = cloud.a;
#endif
    LayFar(pos, uv, dir, solid, OneE.SampleLevel(Smooth, at, 0), cloud, share, cloudAt);
#ifdef NEAR_STRUCK
    struckHides.z = max(cloud.a - nearHides, 0.0);
    struckAt.z = struckHides.z > 0.0005 ? (cloudAt * cloud.a - nearAt * nearHides) * 0.001 / struckHides.z : cloudAt * 0.001;
#endif
    [branch] if (ridgeFlow.w > 0.0 && solid > 0.4 * ridgeFlow.x)
        SummitSnow(uv, dir, solid, cloud, share, cloudAt);

    [branch] if (oneRain.x > 0.5)
    {
        OneRained fall = FallAtPixel(pos, solid, struck);
        rain = fall.rain;
        [branch] if (rain.a > 0.002)
        {
            float3 moments = fall.at.xyz;
            float2 where = moments.rg / rain.a;
            driftOpacity = moments.b;
            rainFlash = fall.flash.rgb;
            rainAt = where.y;
            // The matched ray already stopped at the surface. Only clip
            // when this pixel is closer, e.g. a sub-cell leaf or railing.
            if (firm && solid < 0.975 * fall.at.w)
            {
                float much = OneUpTo(where.x, where.y, rain.a, solid);
                rain *= much;
                rainFlash *= much;
                driftOpacity *= much;
                rainAt = min(rainAt, 0.5 * (where.x + max(solid, where.x)));
            }
        }
        else
            rain = 0.0;
    }

    // All the air on this pixel's own line, to the very thing that is solid on it, from the grid; and how the cloud and the rain part it (as in PSKeep).
    float2 airs = Meets(dir, AirTop());
    [branch] if (airs.y >= airs.x && airs.y > 0.0)
    {
        float begin = max(airs.x, 0.0), span = airs.y - begin, last = min(solid, airs.y);
        float3 light, shows, lit, inRain = 1.0;
        AirTo(uv, begin, span, last, light, shows, lit);
        [branch] if (firm && cloud.a > 0.002)
        {
            // (The share is of the air on the whole line, as the rays know it. In front of something solid there is less of it.)
            float2 ball = Meets(dir, ground.x);
            float end = min(ball.y >= ball.x && ball.x > 0.0 ? ball.x : 1e9, airs.y);
            float3 whole = AirLight.SampleLevel(Smooth, float3(AirPlace(uv, end), (max(sqrt(saturate((end - begin) / span)) * airGrid.z, 1.0) - 0.5) / airGrid.z), 0).rgb;
            share = saturate(share * dot(whole, OneWeigh) / max(dot(light, OneWeigh), 1e-9));
        }

        float rainPasses = 1.0;
        [branch] if (rainAt > 0.0 && rain.a > 0.001)
        {
            float3 rL, rT, rF;
            AirTo(uv, begin, span, min(rainAt, last), rL, rT, rF);
            inRain = saturate(rL / max(light, 1e-9));
            rainPasses = 1.0 - rain.a;
        }

        float3 nearer = min(share, inRain), further = max(share, inRain);
        float3 between = lerp(rainPasses, 1.0 - cloud.a, step(share, inRain));     // (past whichever of the two is the nearer)
        air = float4(light * (nearer + (further - nearer) * between), 1.0);
        behind = float4(light * (1.0 - further), dot(shows, OneWeigh));
        // Lightning: what the rays found on the whole line; in front of something solid, its light in the air up to there and on the cloud that is left.
        [branch] if (struck)
        {
            // (The flash on the near cloud itself is in its light already, A: near-far-plan.md, the picture E folded into A. What is left is the flash's light in the air.)
            flash = lit;
        }
    }
}

// ---- what the walk tells besides: where its cloud lies on the line ----
//
// The line ends at nothing that the game drew. So the same line serves every pixel round about, whatever stands in front of it or in it:
// each pixel takes as much of the cloud as is in front of its own ship or hillside (OneUpTo). The cloud on a line is taken as two bodies:
// the first that the line comes to, and all the rest. Of each is told where it begins, how far off the middle of what is seen of it is,
// and how much it hides. The walk (CloudWalk.hlsl) is not changed for it: every look it takes goes past NearLook first (Sky.cs, a macro
// round the include), which sees the walk's own sums as they stand before that look is added.

static float OneFrom = 0.0, OneTo = 0.0;                        // the line is followed from here to here, metres (0: from its beginning, to its end): what is before that and beyond it concerns no pixel it serves
static float OneReach = 0.0;                                    // cloud that the line goes past by less than this, an angle seen from the camera, is told of besides: a ray between this one and the next may meet it
static float OneNearFrom = -1.0, OneNearTo = -1.0;              // the first place and the last where it was so near to cloud, or in it
static float OneFaceAt = -1.0;                                  // where the line comes to the face of a cloud of drops (less than nothing: nowhere)
static float OneFirstAt = -1.0, OneSecondAt = -1.0, OneLeftAt = -1.0;      // where its first body begins, where the rest does, where it last came out of a body
static float OneNearAt = -1.0, OneNearBy = 10.0;                // where it went past a cloud before it met any, and by how much: an angle, seen from the camera
static float OnePassAt = -1.0, OnePassBy = 10.0;                // the cloud it is going past just now
static float4 OneSums = 0.0, OneWhere = 0.0, OneWarm = 0.0;     // the walk's own sums as they stood when the second body began (or at the end): what the first body alone gives
static float OneHazed = 0.0, OneThrough = 1.0, OneReached = 0.0, OneCounted = 0.0;
static float4 OneBody = 0.0;                                    // the first body by itself: its light, how much it hides
static float OneMid = 0.0, OneRest = 0.0;                       // how far off the middle of what is seen of it is, and of the rest
static float NearLooksMost = 1e9;                               // a line that has had so many looks gives what it has (the cap of near-far-plan.md, 160 for the list's lines)
static float NearLooked = 0.0;
// (For a recording, CSNear's counts.) A ray that was not walked from its beginning and was in cloud at its first look: how many metres in (less than nothing: it was not). It was to
// begin in front of the cloud (CSNearWish), and from inside it brings back the dark of the cloud in place of its lit face.
static float NearBeganIn = -1.0;
// 1: the game's own shadow maps took the sun from cloud on this line. (Looking up from open ground, nothing solid stands between a cloud and the sun.)
static float NearShaded = 0.0;
static bool NearCapped = false;
static bool NearOwnDir = false;                                 // the line goes this way, and not through the pixel its uv says (the map's lines, kind 1)
static float3 NearDir = float3(0.0, 0.0, 1.0);
static float4 NearSums = 0.0, NearWhere = 0.0;                  // the walk's own sums at the end of the line, for the map's packed answer
static float NearHazed = 0.0;
static float4 NearWarm = 0.0;
static float NearMiddle = 0.0;                                  // the middle of all the cloud on the line, metres from the camera (0: none)
static float NearBodyAt = 0.0, NearBegun = 0.0;                 // where the body it is in now begins; and these beginnings added up, each by how much of what the line keeps is in its body
static float NearFine = 1.0;                                    // the walk's steps made so many times shorter on this line (the map's places: drawPace.w)
static uint NearKind = 0;                                       // which kind of line this is: 0 a near ray, 1 a place of the map's photograph (near-far-plan.md 2.2)
static float2 NearEnds = 0.0;                                   // its 1/S3 and 1/S1 (per metre; 0: no map, the near ray has all of the density)
static float2 NearMost = 0.0;                                   // (a near ray) 1/S3 and 1/S1 of the photograph round about that begins the nearest; NearEnds are those of the one that begins the furthest
static float NearRipe = 0.0;                                    // (a near ray) the share of the map's photographs that is there to draw with

// The share of what is seen at t (metres from the camera) that a line of this kind keeps: the map's Over(t) for its places, the rest for a near ray where the map is ripe.
//
// Both kinds walk the cloud as it is, whole, and stop where nothing more is to be seen. At first they shared the cloud's density between them: the near ray of
// a place half given over walked cloud half as thick, saw twice as deep into it, and what it brought back was the dark inside of the cloud instead of its lit
// face; and though it hid everything, the map's bright face behind it was never seen. Along the whole belt stood grey bricks the size of the map's leaves
// (loose ends 108). Now each keeps its share of the light of the same face, and the two shares add up to the one cloud (16 December, evening).
float NearShare(float t)
{
    float over = Over(t, NearEnds);
    // (A place of the map's with no cut at it has all of the density: Over is 0 where there are no ends, which is right for a near ray only.)
    return NearKind == 1 ? (NearEnds.x > 0.0 ? over : 1.0) : 1.0 - over * NearRipe;
}

static float NearHid = 0.0, NearBodyHid = 0.0;                  // how much of what is behind this line's kept share hides, so far; and as it stood when the second body began
static float NearPast = 1.0;                                    // (a near ray) what is left to see where the map's share begins
static float NearPastMost = 1.0;                                // the same where the nearest of the photographs round about begins
static float NearTwice = 0.0;                                   // what this line kept that a photograph which begins the nearest has as well
static float NearLit = 0.0, NearTwiceLit = 0.0;                 // how bright what it kept is, added up, and how bright that part of it is
static float NearAir = 0.0;                                     // the air in front of what it kept, added up by how much of each step it kept

// One step of the walk (CloudWalk.hlsl): `through` is left of what is behind before it, and it hides `stops` of that. Hands back this line's share of it.
float NearGives(float t, float through, float stops, float3 airLit, float bright)
{
    float share = NearShare(t), kept = through * stops * share;
    NearHid += kept;
    NearBegun += kept * NearBodyAt;
    NearLit += kept * bright;
    NearAir += kept * dot(airLit, OneWeigh);
    [flatten] if (Over(t, NearEnds) <= 0.0)
        NearPast = through * (1.0 - stops);
    [flatten] if (NearKind == 0 && NearMost.x > 0.0)
    {
        float most = Over(t, NearMost);
        float twice = through * stops * max(most - Over(t, NearEnds), 0.0);
        NearTwice += twice;
        NearTwiceLit += twice * bright;
        NearPastMost = most <= 0.0 ? through * (1.0 - stops) : NearPastMost;
    }
    return share;
}

// (The walk stops when a fiftieth of what is behind is left, and that counts as nothing: the rest is stretched to match, as in WalkLine.)
float NearHides(float kept) { return saturate(kept / 0.98); }

void OneKeeps(float4 where4, float through, float reached, float counted, float4 sums, float hazed, float4 warm4)
{
    OneWhere = where4;
    OneThrough = through;
    NearBodyHid = NearHid;
    OneReached = reached;
    OneCounted = counted;
    OneSums = sums;
    OneHazed = hazed;
    OneWarm = warm4;
}

// Clear air so far along the line, and the nearest cloud so many metres from there. (Each cloud it goes past counts by the nearest it
// came to it. The way up to the one it does meet is no miss.)
void OneNear(float at, float until)
{
    OneNearFrom = OneNearFrom < 0.0 ? at : OneNearFrom;
    OneNearTo = max(OneNearTo, until);
}

void OneClear(float t, float off)
{
    if (off < OneReach * t)
        OneNear(t, t + off);
    // At the camera itself a miss has no angular width. The first probe can be at zero inside the weather shell.
    if (OneFaceAt >= 0.0 || t <= 0.0)
        return;
    float by = off / t;
    if (by > OnePassBy * 1.1 + 2.0 / t)
    {
        if (OnePassBy < OneNearBy)
        {
            OneNearBy = OnePassBy;
            OneNearAt = OnePassAt;
        }

        OnePassBy = 10.0;
    }

    if (by < OnePassBy)
    {
        OnePassBy = by;
        OnePassAt = t;
    }
}

// (Each hands back whether the line's second body begins here.)
bool OneBegins(float at, float4 where4, float through, float reached, float counted, float4 sums, float hazed, float4 warm4)
{
    // (A hair of high ice kilometres in front of a deck is a body of its own. What begins there and has its middle in the deck would reach as far again behind it, through the ground: of a deck seen from
    // above a third was cut away wherever such ice was before it, in dark bands and leaves, 17 December. So every body tells where it begins, and they are weighed.)
    if (NearBodyAt <= 0.0 || at - OneLeftAt > max(0.03 * at, 100.0))
        NearBodyAt = max(at, 1.0);
    if (OneFirstAt < 0.0)
        OneFirstAt = at;
    else if (OneSecondAt < 0.0 && at - OneLeftAt > max(0.03 * at, 100.0))
    {
        OneSecondAt = at;
        OneKeeps(where4, through, reached, counted, sums, hazed, warm4);
        return true;
    }

    return false;
}

// One look of the walk (CloudWalk.hlsl, through the macro in Sky.cs). `main`: the look along the line itself, and not one towards the sun or the open sky.
// What stands after `main` is the walk's own state as it is before this look: whether it looks at the high sheet, whether it is in cloud, how far it
// has come, how long its step is, how many looks it has had, and its sums.
float NearLook(float3 p, bool wisps, float t, out float h, out float rainy, out float open, bool main, bool icy, bool inside, float edge, float stride, inout float looks,
    float4 where4, float through, float reached, float counted, float4 sums, float hazed, float4 warm4)
{
    float d = Cloud(p, wisps, t, h, rainy, open);
    [branch] if (main)
    {
        float deep = CloudIn;
        [branch] if (icy)
        {
            // (How near the ice is cannot be said where there is none: wherever there may be some, the line counts as near to it.)
            OneNear(t - 0.5 * stride, t + 0.5 * stride);
            if (d * 0.008 * ground.w * stride > 0.0005)
            {
                OneBegins(t - 0.5 * stride, where4, through, reached, counted, sums, hazed, warm4);
                OneLeftAt = max(OneLeftAt, t + 0.5 * stride);
            }
        }
        else if (d <= 0.002)
            OneClear(t, -deep);
        else if (!inside)
        {
            // The face of a cloud of drops: the walk takes it to stand `deep` in front of this look (and looks again in between if that is far).
            float at = max(t - max(deep, 0.0), 0.0);
            if (OneFaceAt < 0.0)
                OneFaceAt = at;
            if (OneFrom > 0.0 && t <= OneFrom + 1.0 && deep > 0.0)
                NearBeganIn = deep;
            OneBegins(at, where4, through, reached, counted, sums, hazed, warm4);
        }
        else
        {
            OneLeftAt = edge + stride;
            OneNear(edge, edge + stride);
        }

        // (A line that has had its share of looks ends after this one: what it found so far is its answer, and the rest of it is somebody else's.)
        NearLooked += 1.0;
        if (NearLooked >= NearLooksMost)
        {
            NearCapped = true;
            looks = 1e9;
        }
    }

    return d;
}

// The line is done.
void OneDone(float4 where4, float through, float reached, float counted, float4 sums, float hazed, float4 warm4)
{
    if (OneSecondAt < 0.0)
        OneKeeps(where4, through, reached, counted, sums, hazed, warm4);
    if (OneSecondAt >= 0.0 && NearHid - NearBodyHid > 0.0005)
        OneSecondAt = max((NearBegun - OneFirstAt * NearBodyHid) / (NearHid - NearBodyHid), OneFirstAt);
    NearSums = sums;
    NearWhere = where4;
    NearHazed = hazed;
    NearWarm = warm4;
    NearMiddle = counted > 1e-4 ? reached / counted : 0.0;
    OneBody = float4(WalkTint(OneSums, OneHazed, OneWhere) * (OneWarm.w > 1e-7 ? OneWarm.rgb / OneWarm.w : 1.0), NearHides(NearBodyHid));
    OneMid = OneCounted > 1e-4 ? OneReached / OneCounted : OneFirstAt;
    OneRest = counted - OneCounted > 1e-4 ? (reached - OneReached) / (counted - OneCounted) : OneSecondAt;
    if (OneFaceAt < 0.0 && OnePassBy < OneNearBy)
    {
        OneNearBy = OnePassBy;
        OneNearAt = OnePassAt;
    }
}
