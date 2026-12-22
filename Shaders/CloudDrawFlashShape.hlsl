// Fills the mean light of CloudDrawFlashMean.hlsl from the finished pictures of the near rays and of the planet's map, once in each frame with a flash (CloudDrawFlash.cs). By itself: nothing of the sky's text.
#include "CloudDrawFlashMean.hlsl"

cbuffer One : register(b7)      // (CloudDrawNear.hlsl)
{
    float4 oneSize : packoffset(c0);
    float4 oneGrid : packoffset(c1);
    float4 oneLast : packoffset(c5);
};
cbuffer DrawConstants : register(b8) { float4 cutUse : packoffset(c3); };       // (CloudDraw.hlsl)

Texture2D<float4> FarLight : register(t68);
Texture2D<float4> FarDistance : register(t69);
Texture2D<float4> OneA : register(t70);
Texture2D<float4> OneB : register(t71);
RWTexture3D<float2> FlashMeanTo : register(u0);

[numthreads(8, 6, 1)]
void CSFlashShape(uint3 id : SV_DispatchThreadID)
{
    float2 deep[18];
    [unroll] for (int z = 0; z < 18; z++) deep[z] = 0.0;
    // (Each place asks 12 x 12 pixels as far as the middles of the places beside it, the near ones for more: what a pixel then reads between eight places goes evenly over the picture.)
    [loop] for (int n = 0; n < 144; n++)
    {
        float2 off = (float2(n % 12, n / 12) + 0.5) / 6.0 - 1.0, pos = (float2(id.xy) + 0.5 + off) / FlashMeanMany.xy * oneSize.xy;
        float share = (1.0 - abs(off.x)) * (1.0 - abs(off.y));
        [branch] if (all(pos >= 0.0) && all(pos < oneSize.xy))
        {
            float4 light[2], where2 = 0.0;
            int3 corner = int3(min((pos + oneGrid.xy) / oneLast.z + 0.5, oneLast.xy - 1.0), 0);
            light[0] = OneA.Load(corner);
            light[1] = 0.0;
            float4 place = OneB.Load(corner);
            where2.x = place.y + place.w;
            [branch] if (cutUse.z > 0.5)
            {
                light[1] = FarLight.Load(int3(pos, 0));
                where2.y = FarDistance.Load(int3(pos, 0)).y * 1000.0;
            }

            [loop] for (int b = 0; b < 2; b++)
            {
                float4 one = light[b] * (b == 0 ? 1.0 : 1.0 - light[0].a);
                [branch] if (light[b].a > 0.002 && all(isfinite(light[b])) && isfinite(where2[b]))
                {
                    float at = FlashMeanDeep(where2[b] / light[b].a) - 0.5;
                    int whole = (int)at;
                    float2 adds = share * float2(dot(one.rgb, float3(0.3, 0.5, 0.2)), one.a);
                    deep[whole] += adds * (1.0 - (at - whole));
                    deep[whole + 1] += adds * (at - whole);
                }
            }
        }
    }

    [unroll] for (int d = 0; d < 16; d++)
        FlashMeanTo[uint3(id.xy, d)] = deep[d] / 36.0;
}
