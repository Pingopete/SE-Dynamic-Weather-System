// How thick the cloud is, taken evenly, between each flash and the places round it: put after the sky's text (CloudDrawFlash.cs), whose Cloud it asks.
#include "CloudDrawFlashBox.hlsl"

RWTexture3D<float> FlashBoxTo : register(u0);

[numthreads(4, 4, 4)]
void CSFlash(uint3 id : SV_DispatchThreadID)
{
    int f = id.z >= (uint)FlashBoxMany.z ? 1 : 0;
    float thick = 0.0;
    [branch] if (flashAt[f].w > 0.0)
    {
        float3 east, north, upward;
        FlashBoxWays(f, east, north, upward);
        float3 m = FlashBoxMetres((float3(id.xy, id.z - f * FlashBoxMany.z) + 0.5) / FlashBoxMany * 2.0 - 1.0);
        float3 p = flashAt[f].xyz + east * m.x + north * m.y + upward * m.z, from = FlashNearest(f, p), d = p - from;
        float far = length(d), part = far / 6.0;
        [branch] if (FlashReach(far * far) > 0.0)
        {
            // (Each look stands for a sixth of the way and asks how much of that is in cloud, as the looks towards the sun do.)
            LookWide = part;
            LookRise = part * abs(dot(d, upward)) / max(far, 1.0);
            LookWay = d * (dot(d, upward) < 0.0 ? -1.0 / 6.0 : 1.0 / 6.0);
            LookPlain = true;
            [loop] for (int j = 0; j < 6; j++)
            {
                float3 q = from + d * ((j + 0.5) / 6.0);
                float h, rainy, open;
                thick += Cloud(q, false, length(q), h, rainy, open);
            }

            thick *= 0.008 / 6.0 * ground.w;
        }
    }

    FlashBoxTo[id] = thick * 1000.0;        // (for each kilometre: half precision has it well)
}
