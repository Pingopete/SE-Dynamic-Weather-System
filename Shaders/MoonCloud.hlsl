// What cloud and hills leave of the light of a planet or a moon in the night sky, for the shadows it throws (MoonShadow.cs, SkyMoon.cs).
// Stands after the sky's text (as Borders.hlsl does), and is run with the moon in the sun's place in the constants (sun.xyz): so what is
// asked here is asked in the same words as for the sun. The light volume and the pictures of the light on far ground are the sun's, and
// are not read.

// On a small picture, laid by PSMoonLay: r what the cloud lets through, g what the hills do, b 1 where anything is drawn (0 in all where nothing is).
float4 PSMoonCloud(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float drawn = Depth.SampleLevel(Exact, i.uv, 0);
    if (drawn <= 0.0)
        return 0.0;
    float off = abs(lens.w / (drawn + lens.z)) * stretch;
    float3 p = Stood(dir, off) * off;
    // (Each pixel of a block of two by two looks at its own places along the line, and the four are joined: PSShade says why.)
    int2 pixel = int2(i.pos.xy);
    float along = (pixel.x & 1) != 0 ? ((pixel.y & 1) != 0 ? 0.375 : 0.625) : ((pixel.y & 1) != 0 ? 0.875 : 0.125);
    // (Sixteen looks, where the sun's shadow takes ten near by and reads the rest from its pictures: with eight, a moon 12 degrees up had 0.72 of its
    // light come through where the cloud looked at closely lets 0.56 through; with sixteen 0.62.)
    float cloud = Passes(ShadeAt(p, 16, true, along));
    float hills = 1.0;
    [branch] if (shift.x > 0.5)
        hills -= Ridge(p, 6);
    return float4(cloud, hills, 1.0, 1.0);
}
