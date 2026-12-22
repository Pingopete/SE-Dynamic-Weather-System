// The cloud's own light, evenly over about a twelfth of the picture's height and kept apart by how far off the cloud is: what the shape of the cloud under a flash is held against (StruckShape,
// CloudDrawFlash.hlsl). Places across, down and into the distance; in each the light times how much it hides, and how much it hides.
static const float3 FlashMeanMany = float3(32.0, 18.0, 16.0);

// The place (0.5: the middle of the first) for cloud `metres` off: from 200 m, each place 1.6 times as far off as the one before it.
float FlashMeanDeep(float metres) { return clamp(log2(max(metres, 1.0) / 200.0) * 1.4748 + 0.5, 0.5, FlashMeanMany.z - 0.5); }
