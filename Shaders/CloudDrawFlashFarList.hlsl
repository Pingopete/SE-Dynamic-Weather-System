// The flashes that have the cheap light (CloudDrawFar.cs, CloudDrawFlashFar.hlsl), and the part of the picture each of them can light: one instance of two triangles for each.
static const float FarFlashFilled = 0.7;       // how much of the way from a flash to the edge of its storm is in thick cloud

cbuffer FarFlashes : register(b9)
{
    float4 farAt[48];       // xyz: where it is, from the camera, metres; w: how bright it is this instant
    float4 farTo[48];       // xyz: the other end of its channel; w: the number its shape goes by, under 0: none
    float4 farHue[48];      // rgb: its colour; w: how far the channel has got
    float4 farBody[48];     // x: half as wide as its storm, metres; y: how much of that is over the flash; z: under it; w: how much of its channel is shown
    float4 farRect[48];     // the part of the picture: left, top, right, bottom, 0 to 1
    float4 farSmall;        // x: how much smaller than the stock planet's this planet's storms are (1: not at all): its flashes light so much less far
};

struct FarFlashOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; nointerpolation uint n : TEXCOORD1; };

FarFlashOut VSFarFlash(uint corner : SV_VertexID, uint n : SV_InstanceID)
{
    FarFlashOut o;
    float2 to = corner == 1 || corner == 4 ? float2(1.0, 0.0) : corner == 2 || corner == 3 ? float2(0.0, 1.0) : corner == 5 ? 1.0 : 0.0;
    o.uv = lerp(farRect[n].xy, farRect[n].zw, to);
    o.pos = float4(o.uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.n = n;
    return o;
}
