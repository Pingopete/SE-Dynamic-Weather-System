// Lightning on the cloud, near and far alike: the box of places round each flash (CloudDrawFlash.cs). How much cloud lies between a flash and the places round it is worked out for the places of this
// box alone, once a frame while a flash is lit (CloudDrawFlashFill.hlsl), and read from it at every pixel for whatever cloud is drawn there, the near rays' or the map's (CloudDrawFlash.hlsl).
//
// The box hangs in the world round where the flash is in its cloud: level with the ground there, turned by the planet's own axes, its places close together at the flash and wider apart further out.
// So it moves neither with the camera nor with the view, and what is read from it does not swim.

static const float3 FlashBoxHalf = float3(13000.0, 13000.0, 9000.0);     // half as wide as the light is reckoned (FlashReach is nothing from 12.8 km on), and half as high as it need be
static const float3 FlashBoxMany = float3(48.0, 48.0, 32.0);             // places across, along and up, for each of the two flashes
static const float FlashBoxGrows = 1.8;                                  // sinh of this and under: the places at the box's edge are 3.1 times as far apart as at the flash

void FlashBoxWays(int f, out float3 east, out float3 north, out float3 upward)
{
    upward = normalize(flashAt[f].xyz - planet.xyz);
    float3 by = abs(upward.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    east = normalize(cross(by, upward));
    north = cross(upward, east);
}

// The nearest place of the flash's channel (Flashes, Sky.cs, has the same).
float3 FlashNearest(int f, float3 p)
{
    float3 a = flashAt[f].xyz, ab = (flashTo[f].w >= 0.0 ? flashTo[f].xyz : a) - a;
    return a + ab * saturate(dot(p - a, ab) / max(dot(ab, ab), 1.0));
}

// From the box's places (-1 to 1) to metres from the flash, and back.
float3 FlashBoxMetres(float3 u) { return FlashBoxHalf * sinh(u * FlashBoxGrows) / sinh(FlashBoxGrows); }
float3 FlashBoxPlace(float3 m)
{
    float3 x = m / FlashBoxHalf * sinh(FlashBoxGrows);
    return sign(x) * log(abs(x) + sqrt(x * x + 1.0)) / FlashBoxGrows;
}

// The share of its light that comes so far (squared), were nothing in the way: as FlashLit (Sky.cs) has it.
float FlashReach(float far2)
{
    float reach = 1.0 / (1.0 + far2 / (700.0 * 700.0));
    return reach * saturate((reach - 0.003) / 0.012);
}
