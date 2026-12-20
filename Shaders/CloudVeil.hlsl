// How the high sheet looks: heads of ice cloud, and the fibres that fall out of them and are drawn out by the wind.
//
// Ice falls slowly out of small heads, into air that the wind carries at another pace: each head has a tail behind it, thinner
// the older it is, and bent where the wind turns. So what there is at a place is what the heads further down the wind have let
// fall: the noise of the heads, added up along the wind, the nearer ones counting for more. Nothing here is laid out in squares or
// stretched about a middle of its own: the noise stands on the planet (and is carried by the wind up there), and the way it is added
// up is the wind's, which bends from place to place as the wind does. So there is nowhere for two patterns to meet.
//
// Worked out once for each spot of the maps (PSVeil in CloudMaps.hlsl), not at each step of each line of sight.

Texture3D<float2> VeilNoise : register(t59);       // a block of noise with smaller copies (CloudMaps.cs, VeilMaking): x the heads, round, with clear air between them; y soft and even, 0 to 1

// The mean of what VeilTails gives, and how far it strays from that (measured over the whole block of noise): the long fibres, the fine ones, and the fine ones where they have next to no tails.
static const float2 VeilLong = float2(0.082, 0.0366), VeilFine = float2(0.068, 0.0202), VeilHeads = float2(0.065, 0.0588);

// What the heads within `tail` metres down the wind have let fall on a place. bend: how far the far end of a tail lies aside, as a share of its length.
// coarse: how far apart the looks are in the middle of the tail at the most, metres. (Further apart than the heads are wide, and a fibre is a row of beads; nearer together than the map's spots is for nothing.)
float VeilTails(float3 at, float3 along, float3 aside, float size, float tail, float bend, float coarse, float spot, float3 off)
{
    float sum = 0.0, weight = 0.0, was = 0.0;
    uint many = (uint)clamp(ceil(1.06 * tail / max(coarse, spot)), 6.0, 56.0);
    [loop] for (uint k = 0; k < many; k++)
    {
        // (Close together near the place and further apart the further off they are: what is far off counts for little, and is spread wide. Each look is as wide as the stretch it stands for.)
        float s = (k + 0.5) / many, far = tail * s * sqrt(s), till = (k + 1.0) / many;
        till = tail * till * sqrt(till);
        float wide = till - was, counts = exp(-2.6 * far / tail) * wide;
        was = till;
        float3 q = at + along * far + aside * (bend * far * far / tail);
        sum += counts * VeilNoise.SampleLevel(Tile, q / size + off, log2(max(max(0.55 * wide, 1.7 * spot) * 128.0 / size, 1.0))).x;
        weight += counts;
    }

    return sum / weight;
}

// How thick the sheet is at a place, 0 to about 1. rel: the place from the planet's middle, at the sheet's height, carried back by the wind already; along: the way its fibres are drawn, one long; drawn: 1 where they are, 0 where the air has no way there; up;
// share: of the sky that is filled there; spot: how wide a spot of the map is, metres (nothing finer is drawn); one, two: metres to a block of the long fibres' heads and of the fine ones'.
float VeilAt(float3 rel, float3 along, float drawn, float3 up, float share, float spot, float one, float two, float tail, float strong, float softness, float3 off)
{
    float3 aside = cross(up, along);
    // (Great patches: here the fibres are long, there small heads stand by themselves in flocks; here the sheet is thicker, there thinner; and the tails bend one way or the other. All of them
    // from the smaller copies of the noise, so that they change over many kilometres and nowhere quickly. The same two looks push the heads about by up to half a block: a block that comes
    // again and again stands in rows else.)
    float2 wide = VeilNoise.SampleLevel(Tile, rel / (one * 9.0) + off.zxy, 2.5), wider = VeilNoise.SampleLevel(Tile, rel / (one * 14.0) + off.yzx, 3.0);
    float flocks = max(smoothstep(0.55, 0.68, wide.y), 1.0 - drawn), longer = lerp(1.0, 0.1, flocks), bend = (wider.y - 0.5) * 2.2;
    float patches = (VeilNoise.SampleLevel(Tile, rel / (one * 5.0) + off.yzx + 0.4, 1.0).y - 0.5) / 0.14;
    float3 at = rel + (along * (wide.y - 0.5) + aside * (wider.y - 0.5)) * (2.2 * one);
    float2 large = lerp(VeilHeads, VeilLong, drawn * drawn);
    float a = (VeilTails(at, along, aside, one, tail * lerp(0.1, 1.0, drawn), bend, 0.055 * one, spot, off) - large.x) / large.y;
    float2 fine = lerp(VeilFine, VeilHeads, flocks * flocks);
    float b = (VeilTails(at, along, aside, two, 0.4 * tail * longer, bend, 0.13 * two, spot, off.yzx + 0.21) - fine.x) / fine.y;
    // (The fuller the sky, the more even the sheet: a full one is a veil with faint fibres in it, and no net with holes.)
    float even = 1.0 - 0.5 * share * share;
    float f = (strong * lerp(0.62 * a + 0.34 * b, 0.35 * a + 0.5 * b + 0.25, flocks) + 0.55 * saturate(strong) * patches) * even * (2.0 / (1.0 + softness));
    // (How much of it has to be there for that share of the sky to be filled. It comes out of nothing softly, over a long way: ice has no edge.)
    float least = -0.62 * log(share / (1.0 - share)) - 0.3, over = log(1.0 + exp(2.6 * min(f - least, 12.0))) / 2.6;
    return over * over / (over * over + 3.2) * lerp(0.75, 1.15, share);
}
