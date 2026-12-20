using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// The sums of the record of light, tried outside the game (tools\light-record-check.ps1). Nothing here runs in the game.
    ///
    ///   - the table against light followed through the air at random, throw by throw, on the processor, with none of the table's own sums: what falls on level
    ///     ground and the mean of the light a depth of air up, with the sun at 50 and 5 degrees and at 4 under the level;
    ///   - the processor's copy against the card's, at places from the ground out to thirty depths of air and at every height of the sun;
    ///   - the dusk: that light on the ground falls all the way as the sun goes down, without a step or a corner, as many times longer as is asked;
    ///   - what comes through cloud: never more than goes in, less with more cloud, whole with none;
    ///   - planets and moons: what a full one, a half one, one under the ground's edge and a small one send, against what it can be worked out to be.
    /// </summary>
    internal static unsafe partial class Sky
    {
        public static string LightRecordCheck(bool hardware)
        {
            var said = new StringBuilder();
            int bad = 0;
            void Judge(bool good, string line)
            {
                said.AppendLine((good ? "  ok     " : "  FAULT  ") + line);
                if (!good)
                    bad++;
            }

            string N(double v, string form = "0.0000") => v.ToString(form, CultureInfo.InvariantCulture);
            using (var device = hardware ? new Device(SharpDX.Direct3D.DriverType.Hardware) : new Device(SharpDX.Direct3D.DriverType.Warp))
            {
                DeviceContext context = device.ImmediateContext;
                Planets.MadeUp();
                var data = new Constants();
                const float Depth = 1200f, Low = 60000f;
                data.AirOver = new Vector4(0.045f, 0.11f, 0.26f, 0f);
                data.AirAlbedo = new Vector4(1f, 1f, 1f, 1f);
                data.AirStops = new Vector4(0f, 0f, 0f, 3.0e-6f);
                data.AirTakes = new Vector4(0f, 0f, 0f, 2.0e-5f);
                data.TuneF = new Vector4(Depth, Low, 0f, 0f);
                data.Sun = new Vector4(1f, 0f, 0f, 0f);
                data.Planet = new Vector4(-Low, 0f, 0f, Low);
                data.SunGives = new Vector4(1f, 1f, 1f, 0f);
                data.Falls3 = new Vector4(0f, 0f, 1f, 0f);
                WeatherState.LightRecord = true;
                WeatherState.StarBright = WeatherState.MoonBright = 0f;       // (the night has its own part, at the end)

                // ---- the table as life has it, against light followed at random ----
                void Set(float length, float bright, float colour)
                {
                    WeatherState.DuskLength = length;
                    WeatherState.DuskBright = bright;
                    WeatherState.DuskColour = colour;
                    Resolved.Fresh();
                    LightRun(device, context, ref data, true);
                }

                TestDuskSoft = 0.01f;
                Set(1f, 0f, 1f);
                RecCopy copy = _recCopy;
                Judge(copy != null, "the table is made: " + LightStatus);
                if (copy == null)
                    return said + "LIGHT RECORD CHECK FAILED";
                RecMade by = _recHas;
                double worst = 0.0;
                foreach (double sunUp in new[] { 50.0, 5.0, -4.0 })
                    for (int where = 0; where < 2; where++)
                    {
                        Vector3 followed = Followed(by, sunUp * Math.PI / 180.0, where, sunUp < 0.0 ? 600000 : 200000, out Vector3 overhead);
                        Vector4 kept = copy.Read(where, Math.Sin(sunUp * Math.PI / 180.0), where == 0 ? 2 : 1);
                        Vector3 have = new Vector3(kept.X, kept.Y, kept.Z) * overhead * (where == 0 ? 1f : 0.5f);
                        double off = Math.Max(Math.Max(Math.Abs(have.X / followed.X - 1.0), Math.Abs(have.Y / followed.Y - 1.0)), Math.Abs(have.Z / followed.Z - 1.0));
                        worst = Math.Max(worst, off);
                        double most = sunUp < 0.0 ? 0.15 : 0.06;
                        Judge(off < most, (where == 0 ? "light on level ground" : "mean light a depth of air up") + ", sun at " + N(sunUp, "0") + ": table " + Three(have) + ", followed " + Three(followed) + ", off by " + N(off * 100.0, "0.0") + " % at the most (" + N(most * 100, "0") + " allowed)");
                    }

                // ---- the dusk as it is drawn ----
                TestDuskSoft = 0f;
                Set(3f, 1f, 1.25f);
                copy = _recCopy;
                double GroundAt(double a, RecCopy c, float up) { Vector4 k = c.Read(0.0, Math.Sin(a), 2), s = c.Read(0.0, Math.Sin(a), 0); return (0.2126 * (k.X + s.X * Math.Max(Math.Sin(a), 0.0)) + 0.7152 * (k.Y + s.Y * Math.Max(Math.Sin(a), 0.0)) + 0.0722 * (k.Z + s.Z * Math.Max(Math.Sin(a), 0.0))) * Math.Pow(2.0, k.W * up); }
                double corner = 0.0, cornerAt = 0.0, rises = 0.0;
                for (double a = -40.0; a < 40.0; a += 0.5)
                {
                    double was = Math.Log(GroundAt((a - 1.0) * Math.PI / 180.0, copy, 1f), 2), here = Math.Log(GroundAt(a * Math.PI / 180.0, copy, 1f), 2), next = Math.Log(GroundAt((a + 1.0) * Math.PI / 180.0, copy, 1f), 2);
                    rises = Math.Max(rises, here - next);
                    if (Math.Abs(next - 2.0 * here + was) > corner) { corner = Math.Abs(next - 2.0 * here + was); cornerAt = a; }
                }

                Judge(rises < 0.01, "light on the ground falls all the way as the sun goes down (rises by " + N(Math.Max(rises, 0.0)) + " stops at the most)");
                Judge(corner < 0.12, "and without a corner: its slope changes by " + N(corner, "0.000") + " stops a degree from one degree to the next at the most, with the sun at " + N(cornerAt, "0.0"));
                double Thousandth(RecCopy c) { double noon = GroundAt(Math.PI / 2.0, c, 0f); for (double a = 10.0; a > -80.0; a -= 0.05) if (GroundAt(a * Math.PI / 180.0, c, 0f) < noon * 1e-3) return a; return -80.0; }
                double longer = Thousandth(copy);
                Set(1f, 1f, 1.25f);
                double plain = Thousandth(_recCopy);
                Judge(Math.Abs((longer + 4.67) / (plain + 2.33) - 3.0) < 0.5 || longer / plain > 2.4 && longer / plain < 3.4, "a thousandth of noon's light is left with the sun at " + N(plain, "0.0") + " as in life, and at " + N(longer, "0.0") + " with the dusk three times as long");
                Set(3f, 1f, 1.25f);
                copy = _recCopy;

                // ---- the card's own answers ----
                const int Asked = 256;
                string ask = NewText + "\nstatic const int Asked = " + Asked + ";\nfloat4 PSRecAsk(VOut i) : SV_Target\n{\n    int n = (int)i.pos.x, which = (int)i.pos.y;\n    float u = (n + 0.5) / Asked, up = cos(3.14159265 * frac(u * 16.0)), h = 30.0 * u * u;\n"
                    + "    if (which == 5) return LetsDown(float3(0, n == 0 ? 62000 : 62500 + (n-1)*855, 0));\n"
                    + "    if (which == 6) { float3 p = float3(62000,0,0); return float4(LetsDown(p).rgb, UnderCloud(p, 0)); }\n"
                    + "    float3 rel = float3(up, sqrt(max(1.0 - up * up, 0.0)), 0.0) * (tuneF.y + h * tuneF.x);\n"
                    + "    if (which == 4) { float thick = 60.0 * u * u, high = frac(u * 16.0); return float4(CloudBeam(thick), CloudAll(thick, high), CloudSkyPart(thick * high), high); }\n"
                    + "    float3 down, groundLit, mean; RecAmbient(rel, RecAt(rel), down, groundLit, mean);\n"
                    + "    return float4(which == 0 ? RecSun(rel) : which == 1 ? mean : which == 2 ? down : groundLit, up);\n}\n";
                float[] card;
                using (ShaderBin.Built vs = ShaderBin.Compile(NewText, "VS", "vs_5_0"))
                using (ShaderBin.Built ps = ShaderBin.Compile(ask, "PSRecAsk", "ps_5_0"))
                using (ShaderBin.Built probe = ShaderBin.Compile(NewText, "PSProbe", "ps_5_0"))
                using (ShaderBin.Built gather = ShaderBin.Compile(NewText, "PSGather", "ps_5_0"))
                using (var front = new VertexShader(device, vs.Bytecode))
                using (var asks = new PixelShader(device, ps.Bytecode))
                using (var probes = new PixelShader(device, probe.Bytecode))
                using (var gathers = new PixelShader(device, gather.Bytecode))
                using (var constants = new Buffer(device, Marshal.SizeOf(typeof(Constants)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0))
                using (SamplerState smooth = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
                {
                    void Ready()
                    {
                        context.UpdateSubresource(ref data, constants);
                        context.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
                        context.VertexShader.Set(front);
                        context.VertexShader.SetConstantBuffer(0, constants);
                        context.PixelShader.SetConstantBuffer(0, constants);
                        context.PixelShader.SetSampler(3, smooth);
                        LightBind(context);
                    }

                    Ready();
                    card = Drawn(device, context, asks, Asked, 5, null);
                    double apart = 0.0, beamed = 0.0;
                    int apartAt = 0;
                    for (int n = 0; n < Asked; n++)
                    {
                        double u = (n + 0.5) / Asked, up = Math.Cos(Math.PI * (u * 16.0 - Math.Floor(u * 16.0))), h = 30.0 * u * u;
                        Vector3D place = new Vector3D(up, Math.Sqrt(Math.Max(1.0 - up * up, 0.0)), 0.0) * (Low + h * Depth);
                        for (int which = 0; which < 4; which++)
                        {
                            Vector3 mine = which == 0 ? RecSunAt(copy, place, Low, Depth, Vector3.Right) : RecLightAt(copy, place, Low, Depth, Vector3.Right, which);
                            int k = (which * Asked + n) * 4;
                            for (int c = 0; c < 3; c++)
                            {
                                double one = c == 0 ? mine.X : c == 1 ? mine.Y : mine.Z, off = Math.Abs(one - card[k + c]) / Math.Max(Math.Max(Math.Abs(one), Math.Abs(card[k + c])), 1e-3);
                                if (off > apart) { apart = off; apartAt = k; }
                            }
                        }
                    }

                    Judge(apart < 0.03, "the processor's copy says what the card's table says: " + Asked + " places, " + N(apart * 100.0, "0.00") + " % apart at the most (height " + N(30.0 * Math.Pow((apartAt / 4 % Asked + 0.5) / Asked, 2), "0.0") + " depths, sun " + N(Math.Asin(MathHelper.Clamp(card[apartAt + 3], -1f, 1f)) * 180.0 / Math.PI, "0") + ", slice " + apartAt / 4 / Asked + ")");
                    // Red moon below the horizon, green high, blue half visible. Check all three outputs of RecAmbient
                    // against the raw transmission table and the measured day contribution at a point on the night side.
                    NightNow previousNight = _recData.Night;
                    _recData.Night = new NightNow
                    {
                        Star = new Vector4(0.1f, 0f, 0f, 4f),
                        At0 = new Vector4(1f, 0f, 0f, 0.02f), At1 = new Vector4(-1f, 0f, 0f, 0.02f), At2 = new Vector4(0f, 0f, 1f, 0.02f),
                        Lit0 = new Vector4(1f, 0f, 0f, 0f), Lit1 = new Vector4(0f, 1f, 0f, 0f), Lit2 = new Vector4(0f, 0f, 1f, 0f)
                    };
                    context.UpdateSubresource(ref _recData, _recNow);
                    float[] moon = Drawn(device, context, asks, Asked, 4, null);
                    _recData.Night = previousNight;
                    context.UpdateSubresource(ref _recData, _recNow);
                    const int Sample = Asked / 2 - 1;       // end of the eighth sweep from noon to midnight
                    double height = 30.0 * Math.Pow((Sample + 0.5) / Asked, 2.0), highMoon = -card[Sample * 4 + 3];
                    double green = copy.Read(height, highMoon, 0).Y, blue = copy.Read(height, 0.0, 0).Z * 0.5;
                    double moonError = 0.0;
                    for (int row = 1; row <= 3; row++)
                    {
                        int at = (row * Asked + Sample) * 4;
                        double[] expected = row == 1 ? new[] { 0.118, green * 0.5, blue * 0.5 } : row == 2
                            ? new[] { 0.1, green * (0.25 + 0.75 * highMoon), blue * 0.25 } : new[] { 0.018, green * 0.18 * highMoon, 0.0 };
                        for (int c = 0; c < 3; c++)
                            moonError = Math.Max(moonError, Math.Abs(moon[at + c] - Math.Sqrt(card[at + c] * card[at + c] + expected[c] * expected[c])));
                    }
                    Judge(moonError < 0.003, "sky, ground and mean moonlight at three elevations, maximum error " + N(moonError));

                    // Ask the actual opaque helper at the same places with five eye offsets, including the
                    // old 1.5-4.5 km tint band. A dark camera must not extinguish a sunlit surface.
                    string surfaceSource = ShaderText.Get("WorldSun.hlsli") + ShaderText.Get("SurfaceSun.hlsli") + @"
float4 SurfaceProbe(float4 screen : SV_Position) : SV_Target
{
    if (screen.y >= 6.0)
        return float4(WS_Cover(float3(1,0,0), 62000), 1);
    if (screen.y >= 5.0)
        return float4(WS_Cover(float3(0,1,0), screen.x < 1 ? 62000 : 62500 + ((int)screen.x-1)*855), 1);
    float u = screen.x / 256.0, up = cos(3.14159265 * frac(u * 16.0)), h = 30.0 * u * u;
    float3 rel = float3(up, sqrt(max(1.0 - up * up, 0.0)), 0.0) * (60000.0 + h * 1200.0);
    // Simulate the vertex shader flattening a summit towards average radius.
    // A grid standing beside it stays at the same physical height.
    if (screen.y >= 2.0)
    {
        float3 grid = wsWorldCentre.xyz + float3(0.0, 62700.0, 0.0);
        float3 peak = grid - float3(0.0, 2700.0 * clamp((length(grid) - 30000.0) / 50000.0, 0.0, 0.8), 0.0);
        if (screen.y >= 3.0)
        {
            float3 upAt, skyAt, groundAt;
            float level;
            // The second column is a tree at the true site (no voxel flattening).
            bool plant = screen.x > 1.0;
            bool lit = WS_LocalSky(plant ? grid : peak, plant ? 1.0 / 3.0 : 1.0, upAt, skyAt, groundAt, level);
            return float4(screen.y < 4.0 ? skyAt : groundAt, lit ? 1.0 : 0.0);
        }
        return float4(WS_SurfacePoint(peak, true).y, WS_SurfacePoint(grid, false).y, 0.0, 1.0);
    }
    // Row 1 is a fixed point on the terminator. Move the eye along the Z axis.
    if (screen.y >= 1.0)
        rel = float3(0.0, 60000.0, 0.0);
    return float4(WS_SurfaceSun(wsWorldCentre.xyz + rel, float3(0.0, 0.25, 0.5), false), 1.0);
}";
                    using (ShaderBin.Built compiled = ShaderBin.Compile(surfaceSource, "SurfaceProbe", "ps_5_0"))
                    using (var surfaceProbe = new PixelShader(device, compiled.Bytecode))
                    {
                        double error = 0.0;
                        var source = new Vector4(0.5f, 1f, 2f, 1f);
                        float[] firstPoint = null;
                        foreach (float offset in new[] { 5f, 1500f, 3000f, 4500f, 70000f })
                        {
                            SetSurfaceLight(device, context, new Vector4(0f, -Low, -offset, Low), new Vector4(Vector3.Right, Depth), source, 0f);
                            float[] pixels = Drawn(device, context, surfaceProbe, Asked, 2, null);
                            if (firstPoint == null)
                                firstPoint = pixels;
                            for (int c = Asked * 4; c < Asked * 4 + 3; c++)
                                error = Math.Max(error, Math.Abs(pixels[c] - firstPoint[c]));
                            for (int n = 0; n < Asked; n++)
                                for (int channel = 0; channel < 3; channel++)
                                {
                                    int at = 4 * n + channel;
                                    double expected = card[at] * (channel == 0 ? source.X : channel == 1 ? source.Y : source.Z);
                                    error = Math.Max(error, Math.Abs(pixels[at] - expected) / Math.Max(1e-3, expected));
                                }
                        }
                        Judge(error < 0.003, "surface and cloud sunlight agree at five camera offsets, maximum difference " + N(error));
                        double reliefError = 0, gridError = 0, localError = 0;
                        // A 2700 m summit at sunset. Check both hemispheres against the
                        // CPU record through the actual b13 packing and terrain inversion.
                        var site = new Vector3D(0, 62700, 0);
                        var gain = WeatherState.SunGives * (Resolved.Now.AirBright * _skyReaches);
                        var expectedSky = RecLightAt(copy, site, 60700, Depth, Vector3.Right, 2) * gain;
                        var expectedGround = RecLightAt(copy, site, 60700, Depth, Vector3.Right, 3) * gain;
                        foreach (float distance in new[] { 5f, 30000f, 50000f, 70000f, 100000f })
                        {
                            SetSurfaceLight(device, context, new Vector4(0f, -62700f - distance, 0f, 60700f),
                                new Vector4(Vector3.Right, Depth), source, 60000f);
                            float[] sample = Drawn(device, context, surfaceProbe, 2, 5, null);
                            for (int row = 3; row <= 4; row++)
                            for (int column = 0; column < 2; column++)
                            {
                                int index = 4 * (2 * row + column);
                                var actual = new Vector3(sample[index], sample[index + 1], sample[index + 2]);
                                var expected = row == 3 ? expectedSky : expectedGround;
                                localError = Math.Max(localError, sample[index + 3] == 1f
                                    ? (actual - expected).Length() / Math.Max(expected.Length(), 1e-6f) : 1.0);
                            }
                            reliefError = Math.Max(reliefError, Math.Abs(sample[16] - 62700f));
                            gridError = Math.Max(gridError, Math.Abs(sample[17] - 62700f));
                        }
                        Judge(localError < 0.003 && expectedSky.Length() > 0f && expectedGround.Length() > 0f,
                            "sky and ground light on foliage and voxels at the same summit from 5 m to 100 km, maximum relative difference " + N(localError, "0.000000"));
                        Judge(reliefError < 0.4 && gridError < 0.01, "sun samples the original summit and grid from 5 m to 100 km, at most "
                            + N(reliefError) + " m and " + N(gridError) + " m off");
                        CheckCloudHeight(device, context, constants, data, smooth, asks, surfaceProbe, Judge);
                        Ready();
                        context.PixelShader.SetShaderResource(120, null);
                        float[] missing = Drawn(device, context, surfaceProbe, 1, 1, null);
                        Judge(missing[0] == 0f && missing[1] == 0.25f && missing[2] == 0.5f, "missing surface texture keeps the frame colour even with constants bound");
                        context.PixelShader.SetConstantBuffer(13, null);
                        context.PixelShader.SetSampler(13, null);
                        float[] fallback = Drawn(device, context, surfaceProbe, 1, 1, null);
                        Judge(fallback[0] == 0f && fallback[1] == 0.25f && fallback[2] == 0.5f, "no surface record keeps the frame colour");
                    }

                    bool right = true, less = true;
                    for (int n = 0; n < Asked; n++)
                    {
                        int k = (4 * Asked + n) * 4;
                        right &= card[k] >= 0f && card[k] <= 1.0001f && card[k + 1] <= 1.0001f && card[k + 1] >= card[k] * 0.999f && card[k + 2] <= 1.0001f && card[k + 2] > 0f;
                        beamed = Math.Max(beamed, card[k + 1]);
                        if (n % 16 == 15 && n > 16)
                            less &= card[k + 1] < card[k + 1 - 64] + 1e-4f;
                    }

                    Judge(right && less, "what comes through cloud is never more than goes in, at the least what comes straight through, and less with more cloud (" + N(beamed, "0.000") + " with next to none)");

                    // Two opposing flashes, both at half brightness from distance alone. Compare the open probe with the
                    // directional and ambient shares given to the indoor light field, including when ground light is off.
                    float previousGain = WeatherState.LightningGround;
                    Constants saved = data;
                    foreach (float gain in new[] { 0f, 0.567f, 2f })
                    {
                        WeatherState.LightningGround = gain;
                        Resolved.Fresh();
                        data.Ground.Y = 2f;
                        data.FlashAt0 = new Vector4(0f, 2500f, 0f, 2f);
                        data.FlashAt1 = new Vector4(0f, -2500f, 0f, 2f);
                        data.FlashHue0 = new Vector4(1f, 0f, 0f, 0f);
                        data.FlashHue1 = new Vector4(0f, 1f, 0f, 0f);
                        LightDiscs.SurfaceFlashes(ref data.FlashAt0, ref data.FlashAt1);
                        Ready();
                        float[] probeLight = Drawn(device, context, gathers, 8, 4, null);
                        var told = new LightLattice.Told();
                        LightDiscs.AddFlash(told, data.FlashAt0, data.FlashHue0, 1f);
                        LightDiscs.AddFlash(told, data.FlashAt1, data.FlashHue1, 1f);
                        float fromAbove = told.Discs[1].X * 2f * (1f - told.Discs[0].W);
                        float fromBelow = told.Discs[3].Y * 2f * (1f - told.Discs[2].W);
                        double facing = Math.Cos(Math.PI / 8);
                        Judge(told.DiscCount == (gain > 0f ? 2 : 0) && Math.Abs(fromAbove - gain * 0.75f) < 1e-5 && Math.Abs(fromBelow - fromAbove) < 1e-5
                            && Math.Abs(probeLight[0] - (told.Around.X + facing * fromAbove)) < 1e-4 && Math.Abs(probeLight[1] - told.Around.Y) < 1e-4,
                            "surface probe and indoor lighting agree at ground flash gain " + N(gain));
                    }
                    data = saved;
                    WeatherState.LightningGround = previousGain;
                    Resolved.Fresh();

                    // ---- planets and moons ----
                    double lon = (7.5 / 8.0 - 0.5) * Math.PI * 2.0, lat = (0.5 - 1.5 / 4.0) * Math.PI;
                    var to = new Vector3D(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), Math.Cos(lat) * Math.Sin(lon));
                    WeatherState.StarBright = 0f;
                    WeatherState.MoonBright = 0f;
                    Resolved.Fresh();
                    Vector3 Lit(PlanetFacts body, Vector3D from, out Vector3 away)
                    {
                        PlanetFrame frame = Planets.Now;
                        frame.Bodies = new[] { frame.Sky, body };
                        data.Planet = new Vector4((Vector3)(frame.Sky.Centre - from), Low);
                        LightRun(device, context, ref data, true);
                        BodiesSet(device, context, from, 0f);
                        Ready();
                        Target(device, 128, 64, Format.R32G32B32A32_Float, out Texture2D sky, out RenderTargetView skyTo, out ShaderResourceView skySeen);
                        Drawn(device, context, probes, 128, 64, null, skyTo);
                        float[] all = Drawn(device, context, gathers, 8, 8, skySeen);
                        skySeen.Dispose();
                        skyTo.Dispose();
                        sky.Dispose();
                        var row = new Vector4[8];
                        for (int k = 0; k < 8; k++)
                            row[k] = new Vector4(all[(56 + k) * 4], all[(56 + k) * 4 + 1], all[(56 + k) * 4 + 2], all[(56 + k) * 4 + 3]);
                        away = NightOn(row, (Vector3)(-to), Vector3.Zero, 0f);
                        return NightOn(row, (Vector3)to, Vector3.Zero, 0f);
                    }

                    // (On a moon far out, with the planet's own place left empty: a ball over the moon, away in the direction that one of the eight ways looks.)
                    PlanetFrame moonFrame = Planets.GivenOut(Planets.MadeUpFacts(Low, 7000f), SunPath.MadeUp, 0f, Planets.MadeUpMoon(new Vector3D(0, 5.0e6, 0)));
                    WeatherState.OwnAir = true;
                    WeatherState.PlanetShine = 1f;
                    Vector3D stood = moonFrame.Bare.Centre + new Vector3D(0.0, moonFrame.Bare.Radius + 2.0, 0.0);
                    PlanetFacts Ball(double degrees, Vector3D way)
                    {
                        PlanetFacts ball = Planets.MadeUpMoon(stood + way * 200000.0, (float)(200000.0 * Math.Sin(degrees * Math.PI / 180.0)));
                        ball.Key = 77;
                        ball.Name = "ball";
                        ball.GroundColour = new Vector3(0.45f, 0.15f, 0.045f);
                        return ball;
                    }

                    foreach (double wide in new[] { 25.0, 10.0, 1.0 })
                    {
                        data.Sun = new Vector4((Vector3)(-to), 0f);
                        Vector3 full = Lit(Ball(wide, to), stood, out Vector3 back);
                        double sine = Math.Sin(wide * Math.PI / 180.0), should = 0.45 * 2.0 / 3.0 * sine * sine;
                        const double most = 0.01;
                        Judge(Math.Abs(full.X / should - 1.0) < most, "a full one " + N(wide, "0") + " degrees from middle to edge sends " + N(full.X, "0.00000") + " of the sun's light in red, where " + N(should, "0.00000") + " is right; its colour " + N(full.Y / full.X, "0.00") + " and " + N(full.Z / full.X, "0.00") + " of that (0.33, 0.10); on what is turned away from it " + N(back.X, "0.00000"));
                    }

                    Vector3D aside = Vector3D.Normalize(Vector3D.Cross(to, Vector3D.Up));
                    data.Sun = new Vector4((Vector3)(-to), 0f);
                    float whole = Lit(Ball(10.0, to), stood, out _).X;
                    data.Sun = new Vector4((Vector3)aside, 0f);
                    float half = Lit(Ball(10.0, to), stood, out _).X;
                    data.Sun = new Vector4((Vector3)to, 0f);
                    float none = Lit(Ball(10.0, to), stood, out _).X;
                    Judge(Math.Abs(half / whole * Math.PI - 1.0) < 0.01 && none < whole * 0.01f, "a half one sends " + N(half / whole, "0.000") + " of what a full one does (0.318 is right), a new one " + N(none / whole, "0.000"));
                    data.Sun = new Vector4((Vector3)(-to), 0f);
                    Vector3 under = Lit(Ball(10.0, new Vector3D(to.X, -to.Y, to.Z)), stood, out _);
                    Judge(under.X < whole * 0.02f, "one under the edge of the ground sends nothing (" + N(under.X / whole, "0.000") + ")");
                    WeatherState.PlanetShine = 0f;
                    Resolved.Fresh();
                    Judge(Lit(Ball(10.0, to), stood, out _).X < 1e-6f, "and none with the sliders at 0");

                    // ---- the night ----
                    WeatherState.PlanetShine = WeatherState.MoonBright = 1f;
                    Resolved.Fresh();
                    float wideOne = Lit(Ball(10.0, to), stood, out _).X, smallOne = Lit(Ball(1.0, to), stood, out _).X;
                    Judge(MoonLight.Share > 0.99f && Vector3.Dot(MoonLight.Direction, (Vector3)to) > 0.9999f && Math.Abs(MoonLight.HalfWidth * 180.0 / Math.PI - 1.0) < 0.01, "at night it is the main light (" + N(MoonLight.Share, "0.00") + "), from where it stands, " + N(MoonLight.HalfWidth * 180.0 / Math.PI, "0.00") + " degrees half across: in red a wide one " + N(wideOne) + ", a small one " + N(smallOne));
                    data.Sun = new Vector4((Vector3)Vector3D.Normalize(Vector3D.Up + aside), 0f);
                    float byDay = Lit(Ball(10.0, to), stood, out _).X;
                    Judge(MoonLight.Share < 0.001f && byDay < wideOne, "and not with the sun up (" + N(MoonLight.Share, "0.00") + ")");
                    WeatherState.StarBright = 1f;
                    Planets.MadeUp();
                    foreach (float length in new[] { 1f, 3f, 5f, 8f })
                    {
                        Set(length, 1f, 1.25f);
                        double up2 = 0.0, upAt = 0.0, was = double.MaxValue, turn = 0.0, turnAt = 0.0, end = 0.0;
                        for (double a = 60.0; a > -89.0; a -= 0.5)
                        {
                            // (What a white sheet on the ground reads, day's sky and stars, with the eye's own place raised as the shaders have it: the camera goes with the sun.)
                            double Reads(double at) { double day = GroundAt(at * Math.PI / 180.0, _recCopy, 1f), star = StarLevel; return Math.Log(Math.Sqrt(day * day + star * star), 2); }
                            double here = Reads(a), bent = Math.Abs(Reads(a - 1.0) - 2.0 * here + Reads(a + 1.0));
                            if (here - was > up2) { up2 = here - was; upAt = a; }
                            if (a < 50.0 && a > -88.0 && bent > turn) { turn = bent; turnAt = a; }
                            was = here;
                            end = Math.Pow(2.0, here);
                        }

                        Judge(up2 < 0.01 && turn < Math.Max(0.4 / length, 0.1) && end >= StarLevel * 0.999, "dusk of length " + N(length, "0.0") + ": no second brightening (" + N(up2) + " stops at " + N(upAt, "0.0") + "), slope turns by " + N(turn, "0.000") + " a degree at " + N(turnAt, "0.0") + ", and what is left is the stars' (" + N(end, "0.00000") + ")");
                    }
                }
            }

            said.Append(bad == 0 ? "LIGHT RECORD CHECK PASSED" : "LIGHT RECORD CHECK FAILED (" + bad + ")");
            return said.ToString();
        }

        private static string Three(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0:0.00000} {1:0.00000} {2:0.00000}", v.X, v.Y, v.Z);

        // A 2 km summit and a 2.5 km cloud base at sunset. A lower cloud elsewhere
        // puts the volume floor at -285 m. Run the real writer and both readers.
        private static void CheckCloudHeight(Device device, DeviceContext context, Buffer constants, Constants data,
            SamplerState smooth, PixelShader air, PixelShader terrain, Action<bool, string> judge)
        {
            const float low = 60000f, slab = -285f, depth = 5700f;
            data.Planet.W = low + slab;
            data.More.X = depth;
            data.Ground.W = 1f;
            data.Trust2.Y = 1f;
            data.VolUp = new Vector4(0, 1, 0, 50000);
            data.VolEast = new Vector4(1, 0, 0, 2000);
            data.VolNorth = new Vector4(0, 0, 1, 1);
            data.VolFill.Y = 1f;
            var surface = new SurfaceLight
            {
                VolUp = data.VolUp, VolEast = data.VolEast, VolNorth = data.VolNorth,
                Weather = new Vector4(data.Planet.W, 0.3f * depth, 0f, 1f)
            };
            var nest = new Vector4[CloudMaps.NestNumbers];
            nest[0] = new Vector4(low, 10000, 0, 1);
            nest[1] = new Vector4(depth, slab, 1, 0);
            nest[4] = Vector4.UnitX;
            nest[10] = Vector4.UnitZ;
            nest[16] = Vector4.UnitY;
            RecPicture(device, 1, 1, 4, Format.R32G32B32A32_Float, out var floor, out var floorView, out var floorTo);
            Target(device, 1, 1, Format.R16G16B16A16_Float, out var map, out var mapTo, out var mapView);
            Target(device, 1, 1, Format.R32_Float, out var bases, out var basesTo, out var basesView);
            Target(device, 1, 1, Format.R32_Float, out var cover, out var coverTo, out var coverView);
            using (floor) using (floorView) using (floorTo)
            using (map) using (mapTo) using (mapView)
            using (bases) using (basesTo) using (basesView)
            using (cover) using (coverTo) using (coverView)
            using (var cells = Buffer.Create(device, BindFlags.ConstantBuffer, nest))
            using (var receiver = Buffer.Create(device, BindFlags.ConstantBuffer, new[] { surface }))
            using (var volume = new Texture3D(device, new Texture3DDescription
            {
                Width = 1, Height = 1, Depth = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess
            }))
            using (var volumeView = new ShaderResourceView(device, volume))
            using (var volumeTo = new UnorderedAccessView(device, volume))
            using (var made = ShaderBin.Compile(NewText, "PSLets", "ps_5_0"))
            using (var writer = new PixelShader(device, made.Bytecode))
            {
                context.UpdateSubresource(ref data, constants);
                context.PixelShader.SetConstantBuffer(13, receiver);
                context.PixelShader.SetConstantBuffer(5, cells);
                context.ClearUnorderedAccessView(floorTo, new SharpDX.Mathematics.Interop.RawVector4(2500f - slab, 0, 0, 0));
                context.PixelShader.SetShaderResource(48, floorView);
                // Outside the light volume, the air has a coarse map in kilometres.
                context.ClearRenderTargetView(basesTo, new SharpDX.Mathematics.Interop.RawColor4(2.5f, 0, 0, 0));
                context.ClearRenderTargetView(coverTo, new SharpDX.Mathematics.Interop.RawColor4(1, 0, 0, 0));
                context.PixelShader.SetSampler(5, smooth);
                context.PixelShader.SetShaderResource(50, basesView);
                context.PixelShader.SetShaderResource(51, coverView);
                foreach (float thick in new[] { 20f, 0f })
                {
                    context.ClearUnorderedAccessView(volumeTo, new SharpDX.Mathematics.Interop.RawVector4(0, thick, 0, 0));
                    context.PixelShader.SetShaderResource(28, volumeView);
                    Drawn(device, context, writer, 1, 1, null, mapTo);
                    context.PixelShader.SetShaderResource(28, null);
                    context.PixelShader.SetShaderResource(101, mapView);
                    context.PixelShader.SetShaderResource(121, mapView);
                    var sky = Drawn(device, context, air, 4, 7, null);
                    var land = Drawn(device, context, terrain, 4, 7, null);
                    context.PixelShader.SetShaderResource(101, null);
                    context.PixelShader.SetShaderResource(121, null);
                    const int summit = 5 * 4 * 4, outside = 6 * 4 * 4;
                    float error = 0;
                    for (int n = 0; n < 4; n++)
                    {
                        // Summit, cloud base, half way through the fade, above it.
                        float expected = 1f - (1f - 1f / (1f + 0.11f * thick)) * Math.Min(1f, (3 - n) * 0.5f);
                        int i = summit + n * 4;
                        error = Math.Max(error, Math.Max(Math.Abs(sky[i] - expected), Math.Abs(land[i] - expected)));
                    }
                    judge(error < 0.002f, (thick > 0f ? "local deck" : "clear sky") + " over a 2 km summit, air and terrain transmission "
                        + sky[summit].ToString("0.0000", CultureInfo.InvariantCulture) + " and " + land[summit].ToString("0.0000", CultureInfo.InvariantCulture));
                    if (thick > 0)
                        judge(Math.Abs(sky[outside] - 1f / 2.32f) < 0.002f && Math.Abs(sky[outside + 3] - 0.15f) < 0.002f
                            && land[outside] == 1f, "beyond the volume the air uses the regional deck and the terrain clears");
                }
                context.PixelShader.SetShaderResource(48, null);
                context.PixelShader.SetShaderResource(50, null);
                context.PixelShader.SetShaderResource(51, null);
                context.PixelShader.SetSampler(5, null);
                context.PixelShader.SetConstantBuffer(5, null);
                context.PixelShader.SetConstantBuffer(13, _surfaceLight);
            }
        }

        // One picture drawn, and what is in it (or, given a target, left there).
        private static float[] Drawn(Device device, DeviceContext context, PixelShader with, int wide, int tall, ShaderResourceView probe, RenderTargetView into = null)
        {
            Texture2D picture = null;
            RenderTargetView target = into;
            ShaderResourceView view = null;
            if (into == null)
                Target(device, wide, tall, Format.R32G32B32A32_Float, out picture, out target, out view);
            context.OutputMerger.SetRenderTargets(target);
            context.Rasterizer.SetViewport(0, 0, wide, tall);
            context.PixelShader.Set(with);
            context.PixelShader.SetShaderResource(14, probe);
            context.Draw(3, 0);
            context.PixelShader.SetShaderResource(14, null);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            if (into != null)
                return null;
            Texture2DDescription d = picture.Description;
            d.Usage = ResourceUsage.Staging;
            d.BindFlags = BindFlags.None;
            d.CpuAccessFlags = CpuAccessFlags.Read;
            var all = new float[wide * tall * 4];
            using (var staged = new Texture2D(device, d))
            {
                context.CopyResource(picture, staged);
                DataBox got = context.MapSubresource(staged, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < tall; y++)
                    Marshal.Copy(got.DataPointer + y * got.RowPitch, all, y * wide * 4, wide * 4);
                context.UnmapSubresource(staged, 0);
            }

            view.Dispose();
            target.Dispose();
            picture.Dispose();
            return all;
        }

        // ---- light followed through the air at random ------------------------------------------------------------------------------

        // One colour at a time, from the place backwards: a line goes a random way and a random length through the air (no air, as if it were everywhere as thick as
        // where it is thickest, and then by chance nothing met), is thrown on at random, and at each throw is given what the sun sends there. Nothing here is the
        // table's: the air straight to the sun is added up afresh each time. where 0: what falls on level ground; 1: the mean over all ways, a depth of air up.
        private static Vector3 Followed(RecMade by, double sunUp, int where, int goes, out Vector3 overhead)
        {
            double world = by.World.X, top = by.World.Y;
            var sunWay = new Vector3D(Math.Cos(sunUp), Math.Sin(sunUp), 0.0);
            var sums = new double[3];
            var over = new double[3];
            for (int colour = 0; colour < 3; colour++)
            {
                double clean = colour == 0 ? by.CleanIn.X : colour == 1 ? by.CleanIn.Y : by.CleanIn.Z, ozone = colour == 0 ? by.OzoneIn.X : colour == 1 ? by.OzoneIn.Y : by.OzoneIn.Z;
                double haze = by.HazeIn.Y / by.HazeIn.X, high = by.HighIn.X / by.HighIn.Z;
                void Air(double h, out double a, out double b, out double c, out double e)
                {
                    a = clean * Math.Exp(-h);
                    b = haze * Math.Exp(-h / by.HazeIn.X);
                    c = ozone * Math.Max(1.0 - Math.Abs(h - by.OzoneIn.W) / by.HighIn.W, 0.0);
                    e = high * Math.Max(1.0 - Math.Abs(h - by.HighIn.Y) / by.HighIn.Z, 0.0);
                }

                double Stops(double h) { Air(h, out double a, out double b, out double c, out double e); return a + b * 1.11 + c + e * 1.02; }
                double Through(Vector3D p, Vector3D way)
                {
                    double r2 = p.LengthSquared(), b = Vector3D.Dot(p, way), k = b * b - r2 + world * world;
                    if (k > 0.0 && b < 0.0)
                        return 0.0;
                    double end = -b + Math.Sqrt(b * b - r2 + (world + top) * (world + top)), sum = 0.0;
                    const int Looks = 60;
                    for (int n = 0; n < Looks; n++)
                    {
                        // (Closer together where the line is lowest: from its start, or from its lowest place.)
                        double t = end * (n + 0.5) / Looks;
                        sum += Stops(Math.Max((p + way * t).Length() - world, 0.0));
                    }

                    return Math.Exp(-sum * end / Looks);
                }

                over[colour] = Through(new Vector3D(0.0, world + 1e-6, 0.0), Vector3D.Up);
                double most = Stops(0.0) + 0.02, all = 0.0;
                object door = new object();
                Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 4 }, () => 0.0, (lot, _, mine) =>
                {
                    var chance = new Random(lot * 7919 + colour * 104729 + where * 31 + (int)(sunUp * 1000.0));
                    Vector3D Any() { double c = chance.NextDouble() * 2.0 - 1.0, s = Math.Sqrt(1.0 - c * c), turn = chance.NextDouble() * Math.PI * 2.0; return new Vector3D(s * Math.Cos(turn), c, s * Math.Sin(turn)); }
                    Vector3D Off(Vector3D n) { Vector3D v = Any() + n; return v.LengthSquared() < 1e-12 ? n : Vector3D.Normalize(v); }
                    Vector3D Turned(Vector3D way, double c)
                    {
                        double s = Math.Sqrt(Math.Max(1.0 - c * c, 0.0)), turn = chance.NextDouble() * Math.PI * 2.0;
                        Vector3D side = Vector3D.Normalize(Vector3D.Cross(way, Math.Abs(way.Y) < 0.9 ? Vector3D.Up : Vector3D.Right)), third = Vector3D.Cross(way, side);
                        return Vector3D.Normalize(way * c + side * (s * Math.Cos(turn)) + third * (s * Math.Sin(turn)));
                    }

                    double Haze(double c, double g) { double k = 1.0 + g * g - 2.0 * g * c; return 0.25 * (1.0 - g * g) / (k * Math.Sqrt(k)); }
                    double HazeTurn(double g) { double q = (1.0 - g * g) / (1.0 - g + 2.0 * g * chance.NextDouble()); return (1.0 + g * g - q * q) / (2.0 * g); }
                    for (int go = 0; go < goes / 64; go++)
                    {
                        var p = new Vector3D(0.0, world + (where == 0 ? 1e-4 : 1.0), 0.0);
                        Vector3D way = where == 0 ? Off(Vector3D.Up) : Any();
                        double weight = 1.0;
                        for (int step = 0; step < 4000 && weight > 1e-4; step++)
                        {
                            double far = -Math.Log(1.0 - chance.NextDouble()) / most, b = Vector3D.Dot(p, way), k = b * b - p.LengthSquared() + world * world;
                            double land = k > 0.0 && b < 0.0 ? -b - Math.Sqrt(k) : 1e30;
                            if (far > land)
                            {
                                p += way * land;
                                Vector3D n = Vector3D.Normalize(p);
                                p = n * (world + 1e-4);
                                weight *= by.HazeIn.W;
                                mine += weight * Through(p, sunWay) * Math.Max(Vector3D.Dot(n, sunWay), 0.0);
                                way = Off(n);
                                continue;
                            }

                            p += way * far;
                            double h = p.Length() - world;
                            if (h > top)
                                break;
                            Air(Math.Max(h, 0.0), out double a, out double c1, out double c2, out double e);
                            double stops = a + c1 * 1.11 + c2 + e * 1.02;
                            if (chance.NextDouble() * most > stops)
                                continue;
                            weight *= (a + c1 + e) / stops;
                            double towards = Vector3D.Dot(way, sunWay), sun = Through(p, sunWay);
                            if (sun > 0.0)
                                mine += weight * sun * (a * 0.1875 * (1.0 + towards * towards) + c1 * Haze(towards, by.HazeIn.Z) + e * Haze(towards, 0.7)) / (a + c1 + e);
                            // (Which of the three threw it on, and which way.)
                            double pick = chance.NextDouble() * (a + c1 + e), turn;
                            if (pick < a)
                            {
                                do turn = chance.NextDouble() * 2.0 - 1.0;
                                while (chance.NextDouble() * 2.0 > 1.0 + turn * turn);
                            }
                            else
                                turn = HazeTurn(pick < a + c1 ? by.HazeIn.Z : 0.7);
                            way = Turned(way, turn);
                        }
                    }

                    return mine;
                }, mine => { lock (door) all += mine; });
                sums[colour] = all / (goes / 64 * 64);
            }

            overhead = new Vector3((float)over[0], (float)over[1], (float)over[2]);
            return new Vector3((float)sums[0], (float)sums[1], (float)sums[2]);
        }
    }
}
