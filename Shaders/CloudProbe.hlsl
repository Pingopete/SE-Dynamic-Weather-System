        // The cloud on one of the few hundred looks round the sky that the game's surfaces are lit by (PSProbe in Sky.cs), where the new
        // weather is on: over the clear in one go, and through cloud in long steps that each ask how much of their stretch is cloud.
        // (Ten looks spread evenly from the bottom of the weather to its top, as the old cloud has them, meet a hard cloud or miss it.)
        float t = from;
        [loop] for (int k = 0; k < 48 && t < to && through > 0.03; k++)
        {
            float within, stride = 80.0 * scaled3.x + 0.04 * t, clear = ClearAhead(dir * t - planet.xyz, dir, 2, cloudSize, within);
            if (clear > stride || !(MayLow || MayHigh))
            {
                t += max(clear, 1.0);
                continue;
            }

            stride = min(min(stride, max(within / 3.0, 80.0 * scaled3.x)), to - t + 1.0);
            float3 p = dir * (t + 0.5 * stride), rel = p - planet.xyz;
            float h, rainy, open;
            LookWide = stride;
            LookRise = stride * abs(dot(dir, rel)) / length(rel);
            float d = Cloud(p, false, t, h, rainy, open);
            LookWide = 0.0;
            LookRise = 0.0;
            if (d > 0.002)
            {
                float between = ShadeAt(p, 2, false, 0.5);
                float sunlight = (0.45 * exp(-between) + 0.4 * exp(-0.35 * between) + 0.15 * exp(-0.1 * between)) * (1.0 - Ridge(p, 6));
                // (With the scattering in cloud set otherwise, by as much as the drawn cloud changes seen from the side: ScatterSun.)
                [branch] if (ScatterSet())
                    sunlight *= ScatterSun(between, 1.0, 1.0, 0.0) / max((0.5 * exp(-between) + 0.7 * exp(-0.35 * between) + 0.35 * exp(-0.12 * between) + 0.112 * exp(-0.04 * between)) / 1.66, 1e-6);
                float3 fromSky, fromGround, sunHere = Sunlight(rel);
                [branch] if (recOn.x > 0.5)
                {
                    // (As AllRound has it, with the strength of the sky's light by how much of the sun's gets here: CloudSkyStrength.)
                    float3 mean;
                    RecAmbient(rel, RecAt(rel), fromSky, fromGround, mean);
                    float strength = CloudSkyStrength(sunHere, fromSky);
                    fromSky = RecColoured(fromSky * airGives.rgb, recCloud.y) * strength;
                    fromGround *= airGives.rgb * recCloud.z;
                }
                else
                    AllRound(rel, fromSky, fromGround);

                float3 shade = (sunHere * sunlight + (fromSky * lerp(0.3, 1.0, h) + fromGround * lerp(1.0, 0.3, h)) * (recOn.x > 0.5 ? 1.0 : tuneC.y)) * ground.y * sunGives.rgb;
                float stops = 1.0 - exp(-d * 0.008 * ground.w * stride);
                light += through * stops * shade;
                reached += through * stops * (t + 0.5 * stride);
                counted += through * stops;
                through *= 1.0 - stops;
            }

            t += stride;
        }
