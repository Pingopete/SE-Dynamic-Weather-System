// The finest of the near rays' pictures filled where the rays' own answers stand (CloudDrawNear.cs, Fill). It stands behind the near rays' text for this one shader
// alone (Sky.FillHereText), so that no other shader has a letter of it.
//
// The rays' answers are kept at their places among the finest corners. Until 22 December a second set of pictures of that size was then made of them: the answer where a
// ray of this frame stands, and what the wider squares say everywhere else. But the first of the two is there already. So only the second is written, into the same
// pictures: 112 MB less at 3840 x 2160, and nothing is copied. What says where a ray stands (ToldF.a) is a picture of its own and is only read here: a second lot of rays
// and a second filling after it find it as they would have.
//
// And filled once, when both lots of rays are walked. Before the second lot this only asks for the rays that are wanted besides: what it would fill in then nobody reads before it is
// filled again. (The wider spacings are filled both times: the next one is judged by them.)
//
// Otherwise it is CSOneSpread (CloudDrawNear.hlsl) for the finest spacing with the rays in two lots; what is changed there has to be changed here. OneF is
// not filled: of the finest corners nobody reads it.
[numthreads(8, 8, 1)]
void CSOneFillHere(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)oneMany.xy))
        return;
    uint into = OneInto();
    if (oneTile.w > 0.5)
    {
        if (ToldF.Load(int3(id.xy, 0)).a > 0.5)
            return;
        // (The second lot is walked, or there was none: filled now, once.)
        float2 at = (id.xy / (float)into + 0.5) / oneMany.zw;
        OneToA[id.xy] = OneA.SampleLevel(Smooth, at, 0);
        OneToB[id.xy] = OneB.SampleLevel(Smooth, at, 0);
        OneToC[id.xy] = OneC.SampleLevel(Smooth, at, 0);
        OneToD[id.xy] = OneD.SampleLevel(Smooth, at, 0);
        OneToE[id.xy] = OneE.SampleLevel(Smooth, at, 0);
        return;
    }

    float2 goes = 0.0;      // from where to where the new ray is walked
    int2 square = id.xy / into, over = id.xy % into;
    if (over.x + over.y == 0)
        return;
    uint cut = OneCuts.Load(int3(square, 0));
    if (over.x == 0)
        cut |= OneCuts.Load(int3(square - int2(1, 0), 0));
    if (over.y == 0)
        cut |= OneCuts.Load(int3(square - int2(0, 1), 0));
    if (cut == 0)
        return;
    if (ToldF.Load(int3(id.xy, 0)).a > 0.5)     // (asked last: most squares are not cut, and what says so is a small picture)
        return;

    // Where on their lines the four rays round about met cloud, or came close to it: the first such place of any.
    float2 four = (square + 1.0) / oneMany.zw;
    float first = max(OneMost(OneF.GatherRed(Exact, four)), OneMost(OneF.GatherBlue(Exact, four)));
    goes = float2(first > 0.0 ? 970.0 / first - 10.0 : 0.0, 0.0);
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
