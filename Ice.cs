namespace WeatherSurfaces
{
    /// <summary>
    /// Ice on glass, worked out and not drawn from pictures: the shader text for it, shared by
    /// everything that has glass (the helmet visor, and window panes).
    ///
    /// What it makes is a relief, the height of the ice at each place on the glass, as water on
    /// glass is a relief: the view behind is bent by its slopes, and clouded where it is rough.
    /// Three kinds of ice go into it, in whatever shares the conditions give:
    ///
    ///   ferns   Crystals that start at scattered points and grow outwards in six arms, each
    ///           arm with side branches at sixty degrees and finer ones on those: what grows on
    ///           cold glass in still, fairly dry air. Each starts in its own time, the ones near
    ///           the edge of the glass first; each has its own turn, and arms of its own lengths;
    ///           in a wind they turn to face it and grow longest into it.
    ///   plates  Flat-faced sheets with sharp edges between them, each tilted its own way: what a
    ///           film of water turns to when it freezes, near freezing or after rain.
    ///   grain   A fine even roughness: rime, from damp air and from wind.
    ///
    /// It does not cover glass evenly: it takes in patches some centimetres across, nearly all
    /// of them near the edge of the glass and fewer towards the middle.
    ///
    /// Everything about it comes from a number (`seed`), so no two growths are alike and the
    /// same one stays put while it lasts.
    /// </summary>
    internal static class Ice
    {
        public const string Functions = @"
float2 IceHash2(float2 p)
{
    p = float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)));
    return frac(sin(p) * 43758.5453);
}

float IceHash1(float2 p) { return frac(sin(dot(p, float2(41.3, 289.1))) * 23421.631); }

float IceNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(IceHash1(i), IceHash1(i + float2(1, 0)), f.x), lerp(IceHash1(i + float2(0, 1)), IceHash1(i + float2(1, 1)), f.x), f.y);
}

// One arm of a fern crystal with all that grows on it, as a height (0 none, 1 the spine of the arm). `p`: the place, along
// the arm and out from it (the two sides are alike, so only how far out); `reach`: how long the arm has grown; `gap`: from
// one side branch to the next. All in the same measure.
float IceFern(float2 p, float reach, float gap)
{
    if (reach <= 1e-4)
        return 0.0;

    // The arm itself: thick at the root, fine at the tip.
    float on = clamp(p.x, 0.0, reach);
    float high = saturate(1.0 - length(p - float2(on, 0.0)) / (gap * 0.30 * (1.0 - 0.65 * on / reach)));

    // Side branches, every `gap` along it, at sixty degrees: longest part way out, none at the root or the tip, which is
    // what gives a fern its outline. (They stay inside the sixth of the circle that is this arm's.)
    const float2 slant = float2(0.5, 0.8660254);
    float nearest = round((p.x - p.y * 0.5773503) / gap);
    float side = 0.0;
    [unroll] for (int j = 0; j < 2; j++)
    {
        float from = (nearest - j) * gap;
        if (from > 0.5 * gap && from < reach)
        {
            float span = min(from * 0.62, (reach - from) * 0.62);
            float2 r = p - float2(from, 0.0);
            float along = dot(r, slant), t = clamp(along, 0.0, span);
            float branch = saturate(1.0 - length(r - slant * t) / (gap * 0.24 * (1.0 - 0.7 * t / max(span, 1e-4)))) * 0.85;

            // And finer ones on each of those, the same way.
            float out2 = abs(r.x * slant.y - r.y * slant.x), gap2 = gap * 0.42;
            float at2 = round((along - out2 * 0.5773503) / gap2) * gap2;
            if (at2 > 0.4 * gap2 && at2 < span)
            {
                float span2 = min(at2 * 0.6, (span - at2) * 0.6);
                float2 r2 = float2(along - at2, out2);
                float t2 = clamp(dot(r2, slant), 0.0, span2);
                branch = max(branch, saturate(1.0 - length(r2 - slant * t2) / (gap2 * 0.42 * (1.0 - 0.6 * t2 / max(span2, 1e-4)))) * 0.5);
            }

            side = max(side, branch);
        }
    }

    return max(high, side);
}

// The ice at a place on the glass.
//   x      the place, metres along the glass
//   grown  how far the ice has grown over the glass as a whole, 0 to 1
//   inward how far this place is from where ice starts (the edge of the glass, its frame): 0 there, 1 at the last place to freeze
//   wind   which way along the glass the air is coming from, its length how hard (0 to 1)
//   kinds  how much of each kind there is: x ferns, y plates, z grain (0 to 1 each)
//   size   metres from one crystal to the next
//   seed   which growth this is
// Gives x = the height of the ice (0 to 1), y = how much of the glass is iced over here (0 to 1), z = how much of that is
// the fine rime, which clouds the view (it lies in patches).
float3 IceAt(float2 x, float grown, float inward, float2 wind, float3 kinds, float size, float seed)
{
    float2 g = x / size, cell = floor(g);

    // Ice does not come over glass evenly. It takes in patches: here a spread of crystals, there bare glass, by where the
    // glass was a little colder or dirtier or the air a little damper against it. The patches are some centimetres
    // across, whatever size the crystals are, and where they are is part of what this growth is. Near the edge of the
    // glass nearly all of them take, and early; towards the middle fewer and later, and at the very middle only the
    // likeliest, in the hardest frost.
    float patchy = IceNoise(x / 0.055 + seed * 1.3) * 0.62 + IceNoise(x / 0.019 + seed * 2.9) * 0.38;
    float bare = saturate((0.62 - patchy) / 0.45);      // 0 in the heart of a patch, 1 well outside any
    float windy = saturate(length(wind)), windFrom = atan2(wind.y, wind.x + 1e-6);
    float fern = 0.0, first = 8.0, second = 8.0, face = 0.0;
    [unroll] for (int j = -1; j <= 1; j++)
    {
        [unroll] for (int i = -1; i <= 1; i++)
        {
            float2 c = cell + float2(i, j), key = c + seed * float2(17.0, 31.0);
            float2 d = g - (c + 0.15 + 0.7 * IceHash2(key));
            float far = length(d);

            // (For the plates: which crystal's ground this is, and how its face is tilted. Each crystal's ground is measured
            // as longer one way than the other, its own way: so the plates are long angular shards and not rounded tiles.)
            float2 lean = normalize(IceHash2(key + 11.3) - 0.5 + 1e-4);
            float shard = length(float2(dot(d, lean), (d.x * lean.y - d.y * lean.x) * 1.8));
            if (shard < first)
            {
                second = first;
                first = shard;
                face = saturate(0.5 + dot(IceHash2(key + 7.7) - 0.5, d) * 1.5 + (IceHash1(key + 3.1) - 0.5) * 0.5);
            }
            else if (shard < second)
            {
                second = shard;
            }

            // A fern: it starts in its own time (sooner near the edge of the glass), and has grown since.
            float starts = IceHash1(key + 1.9) * 0.22 + inward * 0.42 + bare * 0.80;
            float age = saturate((grown * 1.15 - starts) / 0.32);
            if (age > 0.0 && kinds.x > 0.001)
            {
                float turn = lerp(IceHash1(key + 5.3) * 1.0471976, windFrom, windy * 0.85);
                float way = atan2(d.y, d.x) - turn;
                float arm = round(way / 1.0471976), within = way - arm * 1.0471976;
                float which = arm - 6.0 * floor(arm / 6.0);
                // (Each arm its own length; and the arms that point into the wind the longest, the ones in its lee stunted.)
                float reach = age * (0.5 + 0.85 * IceHash1(key + which * 13.1 + 9.7)) * 1.2 * (1.0 + 0.75 * windy * cos(turn + arm * 1.0471976 - windFrom));
                fern = max(fern, IceFern(far * float2(cos(within), abs(sin(within))), reach, 0.17) * (0.55 + 0.45 * age));
            }
        }
    }

    // Plates: flat faces, each tilted its own way, with a sharp groove where two meet. They spread in from the edge.
    float plated = saturate((grown * 1.2 - inward * 0.45 - bare * 0.85) / 0.25) * kinds.y;
    float plates = (0.25 + 0.6 * face) * smoothstep(0.0, 0.035, second - first);

    // Grain: fine rime, a little uneven in how thickly it lies.
    // (Its patches are its own, not the crystals': a little wider, so rime clouds the glass round a patch of crystals as well.)
    float rimed = IceNoise(x / 0.07 + seed * 4.1) * 0.6 + IceNoise(x / 0.024 - seed * 1.7) * 0.4;
    float grained = saturate((grown * 1.25 - inward * 0.45 - saturate((0.66 - rimed) / 0.45) * 0.85) / 0.25) * kinds.z;
    float grain = IceNoise(g * 46.0 + seed) * 0.55 + IceNoise(g * 103.0 - seed) * 0.45;

    float ferned = fern * kinds.x;
    float high = max(ferned, plated * plates) + grained * grain * 0.3 * (1.0 - 0.6 * saturate(ferned * 3.0));
    float iced = saturate(max(max(saturate(ferned * 3.0), plated * 0.85), grained));
    return float3(saturate(high), iced, grained);
}
";
    }
}
