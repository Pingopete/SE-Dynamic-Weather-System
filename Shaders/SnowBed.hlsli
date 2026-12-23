// Reading the ground's heights (SnowBed.cs). Places are metres east and north in its level frame, heights metres over that frame's middle.
// `squares` is what SnowBed.Squares holds: xy = first cell, z = metres to a cell, w = 1 if there is anything in it.
#define BED_LEVELS 4
#define BED_SIDE 512.0
#ifndef BED_HIGH_SLOT
#define BED_HIGH_SLOT t2
#define BED_MARK_SLOT t3
#define BED_ROUND_SLOT s0
#endif
Texture2DArray<float> BedHigh : register(BED_HIGH_SLOT);
Texture2DArray<float2> BedMark : register(BED_MARK_SLOT);
SamplerState BedRound : register(BED_ROUND_SLOT);       // linear, wrapping round

// Whether a place lies in a square, `rim` cells inside its edge.
bool BedIn(float2 p, float4 square, float rim)
{
    float2 at = p / square.z - square.xy;
    return square.w > 0.5 && all(at > rim) && all(at < BED_SIDE - rim);
}
// x = how high the ground is, y = how sure that is (1: known at all four cells round the place; less: do not go by it), z = how much of it is the planet's own snow.
float3 BedOf(float2 p, float level, float cell)
{
    float3 at = float3(p / (cell * BED_SIDE), level);
    return float3(BedHigh.SampleLevel(BedRound, at, 0), BedMark.SampleLevel(BedRound, at, 0));
}
// From the finest square that has the place.
float3 BedAt(float2 p, float4 squares[BED_LEVELS])
{
    [loop] for (uint l = 0; l < BED_LEVELS; l++)
        if (BedIn(p, squares[l], 1.0))
            return BedOf(p, (float)l, squares[l].z);
    return 0.0;
}
