using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The PERFORMANCE page's rows for what the rain does to blocks (PerfPage.WetPixels, WetFar, Grids), looked at without the game: a base with halls and machinery on
    // it and five ships beside it, drawn as the game draws blocks (triangles, a depth test, three colour targets, nothing sorted) by the real overlay with the real maps
    // of the fall. What a step costs on the card, how far its picture is from today's, and what either does while the camera moves.
    // tools\wet-check.ps1. (A screen-filling triangle, as tools\overlay-check.ps1 draws, will not do here: what is shared out among four pixels lies on one triangle in the game.)
    internal static unsafe partial class ShelterCheck
    {
        private struct WetCorner { public Vector3 At, Normal, Colour; }

        private const string WetShaders = @"
#ifndef STUB_WITH_OVERLAY
struct WetSeen { float4 at : SV_Position; nointerpolation float3 n : NORMAL; nointerpolation float3 colour : COLOR; };
WetSeen VSWet(float3 p : POSITION, float3 n : NORMAL, float3 colour : COLOR)
{
    WetSeen o;
    p -= stub_base[0].xyz;      // (the corners are laid out from where the camera began)
    o.at = float4(dot(p, stub_right.xyz) / stub_eye.x, dot(p, stub_above.xyz) / stub_eye.y, 0.1, dot(p, stub_ahead.xyz));
    o.n = n;
    o.colour = colour;
    return o;
}
#else
struct WetSeen { float4 at : SV_Position; nointerpolation float3 n : NORMAL; nointerpolation float3 colour : COLOR; };
struct WetMade
{
    float4 a : SV_Target0, b : SV_Target1, c : SV_Target2;
#ifdef WS_KEEPS_WET
    float2 d : SV_Target3;
#endif
};
WetMade PSWet(WetSeen i)
{
    StubBegin();
    PixelInterface pixel;
    pixel.screen_position = float3(i.at.xy, i.at.z / 0.1);
    pixel.custom_alpha = 0.0;
    pixel.custom.normal = i.n;
    pixel.custom.positionw = 0.0;
    MaterialOutputInterface made;
    made.base_color = i.colour;
    made.metalness = 0.2;
    made.normal = i.n;
    made.gloss = 0.3;
    made.ao = 1.0;
    made.emissive = 0.0;
    made.coverage = 1u;
#if STUB_KIND == 3
    WS_ApplyTerrain(pixel, made, i.n);
#else
    WS_ApplyOverlay(pixel, made, i.n);
#endif
    WetMade kept;
    kept.a = float4(made.base_color, made.metalness);
    kept.b = float4(made.normal * 0.5 + 0.5, made.gloss);
    kept.c = float4(made.ao, made.emissive, 0.0, 1.0);
#ifdef WS_KEEPS_WET
    kept.d = wsWetKept;
#endif
    return kept;
}
#endif
";

        private sealed class WetScene
        {
            public Made[] Grids;
            public FallShadow.Blocks Packed;
            public FallShadow.State State;
            public Scene.Frame Frame;
            public byte[] Rooms;
            public WetCorner[] Corners;
            public int Blocks;          // how many corners are the blocks'; those after them are the ground's
        }

        private static readonly Vector3D WetCamera = BlocksCamera;
        private const float WetDeck = 1.9f;     // how high the eye is over the deck

        // The base and the ships by it. `ships`: how many of the five.
        // How the rain falls in the scene. WS_WET_GALE: so many times as far along as down (over 1 the ridge fix is at work: FallProjectedExposure takes its step along the floor).
        private static Vector3 WetFalls
        {
            get
            {
                float.TryParse(Environment.GetEnvironmentVariable("WS_WET_GALE") ?? "", NumberStyles.Float, CultureInfo.InvariantCulture, out float gale);
                return gale > 0f ? new Vector3(0.946f * 8f * gale, -8f, 0.324f * 8f * gale) : new Vector3(3.5f, -8f, 1.2f);
            }
        }

        // What keeps the rain off changes between two frames, as when a roof goes or a door opens: the wind goes round, and the shade of every roof with it. Set by WetRun.
        private static Action<bool> _wetChanges;

        private static WetScene MakeWetScene(int triangles, bool rails)
        {
            var scene = new WetScene();
            var random = new Random(20261222);
            Made home = New("home", WetCamera + new Vector3D(0, -3.75 - WetDeck, 0), new Vector3(0.35f, 0f, 0f), 2.5, new Vector3I(64, 14, 64), Vector3.Zero);
            home.Fill(new Vector3I(2, 0, 2), new Vector3I(61, 1, 61));
            for (int n = 0; n < 520; n++)
            {
                int x = random.Next(3, 60), z = random.Next(3, 60), high = random.Next(1, 5);
                if (Math.Abs(x - 32) < 3 && z < 34)
                    continue;       // (a way is left free before the camera)
                home.Fill(new Vector3I(x, 2, z), new Vector3I(x, 1 + high, z), random.Next(3) == 0 ? TopLayer() : ulong.MaxValue);
            }
            // Three roofs on posts, one of them of grating; a hall with walls; a bridge over the way.
            home.Fill(new Vector3I(6, 6, 8), new Vector3I(26, 6, 24));
            home.Fill(new Vector3I(38, 5, 6), new Vector3I(58, 5, 18), TopLayer());
            home.Fill(new Vector3I(40, 8, 30), new Vector3I(56, 8, 44), TopLayer(), 0.4f);
            home.Fill(new Vector3I(8, 9, 34), new Vector3I(28, 9, 56));
            home.Fill(new Vector3I(8, 2, 34), new Vector3I(8, 9, 56));
            home.Fill(new Vector3I(8, 2, 34), new Vector3I(28, 9, 34));
            home.Fill(new Vector3I(28, 7, 19), new Vector3I(40, 7, 21));
            var made = new List<Made> { home };
            for (int n = 0; n < 5; n++)
            {
                bool large = n % 2 == 1;
                double turn = 0.6 + n * 1.2566, far = 14.0 + 9.0 * n;
                Made ship = New("ship " + n, WetCamera + new Vector3D(Math.Sin(turn) * far, large ? 9.0 : 0.4, -Math.Abs(Math.Cos(turn)) * far - 4.0), new Vector3(0.9f * n, 0.05f, 0.03f), large ? 2.5 : 0.5,
                    large ? new Vector3I(12, 6, 26) : new Vector3I(40, 9, 60), Vector3.Zero);
                Vector3I d = ship.Dims;
                ship.Fill(new Vector3I(d.X / 2 - d.X / 8, 1, 1), new Vector3I(d.X / 2 + d.X / 8, d.Y - 2, d.Z - 2));
                ship.Fill(new Vector3I(1, d.Y / 2, d.Z / 3), new Vector3I(d.X - 2, d.Y / 2, 2 * d.Z / 3), TopLayer());
                made.Add(ship);
            }
            if (_standing)
                made = StandGrids();
            scene.Grids = made.ToArray();

            int wide = 0, tall = 1, deep = 1;
            foreach (Made one in made)
            {
                one.AtX = wide;
                wide += one.Dims.X;
                tall = Math.Max(tall, one.Dims.Y);
                deep = Math.Max(deep, one.Dims.Z);
            }
            var blocks = scene.Packed = new FallShadow.Blocks { Cells = new ulong[2 * wide * tall * deep], X = wide, Y = tall, Z = deep };
            scene.Rooms = new byte[wide * tall * deep];
            foreach (Made one in made)
                for (int z = 0; z < one.Dims.Z; z++)
                    for (int x = 0; x < one.Dims.X; x++)
                    {
                        bool under = false;
                        for (int y = one.Dims.Y - 1; y >= 0; y--)
                        {
                            int from = x + one.Dims.X * (y + one.Dims.Y * z), to = one.AtX + x + wide * (y + tall * z);
                            ulong a = one.Cells[2 * from], b = one.Cells[2 * from + 1];
                            blocks.Cells[2 * to] = a;
                            blocks.Cells[2 * to + 1] = b;
                            bool solid = (a | b) != 0;
                            scene.Rooms[to] = (byte)(solid ? 255 : under ? 252 : 0);
                            under |= solid;
                        }
                    }

            Vector3 falls = WetFalls;
            var state = scene.State = StateOf(scene.Grids, blocks, WetCamera, falls);
            for (int n = 0; n < made.Count; n++)
            {
                state.Grids[n].Occupied = OccupiedOf(made[n]);
                state.Grids[n].Mobile = n > 0;
            }
            Vector3 east = Vector3.Right, north = Vector3.Forward, up = Vector3.Up;
            for (int way = 0; way < FallShadow.Ways; way++)
            {
                Vector2 lean = way == FallShadow.Straight ? Vector2.Zero : new Vector2(falls.X / 8f, -falls.Z / 8f);
                if (way == FallShadow.Straight)
                    state.Goes[way] = new Vector3(0f, -8f, 0f);
                for (int m = 0; m < 2 && way != FallShadow.Falling; m++)
                {
                    var high = new float[RainTops.Side * RainTops.Side];
                    for (int n = 0; n < high.Length; n++)
                        high[n] = -3.75f - WetDeck - 1f;
                    state.Grounds[way * 2 + m] = new FallShadow.Ground { High = high, Place = m == 0 ? 1f : 4f, At = WetCamera, East = east, North = north, Up = up, Lean = lean, FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
                }
            }

            // The frame as the game side hands it over: small grids first, since a surface belongs to the first whose box it is in.
            var frame = scene.Frame = new Scene.Frame
            {
                Count = made.Count, GroundRow0 = east, GroundRow1 = up, GroundRow2 = north, GroundFlow = WeatherState.GroundFlow, Supply = 123.4f, SupplyRate = 1f, CameraThen = WetCamera,
                PlanetCentre = WetCamera - new Vector3D(0, 60000, 0), PlanetRadius = 62000f,
            };
            for (int n = 0; n < made.Count; n++)
            {
                Made one = made[made.Count - 1 - n];
                ref Scene.Entry entry = ref frame.Entries[n];
                entry.Id = 100 + made.Count - 1 - n;
                entry.WorldInv = MatrixD.Invert(one.World);
                entry.Scale = new Vector3D(1.0 / one.Size);
                entry.Offset = new Vector3D(0.5) - (Vector3D)one.Min;
                entry.Size = new Vector3(one.Dims.X, one.Dims.Y, one.Dims.Z);
                entry.AtlasX = one.AtX;
                entry.Flow = WeatherState.GroundFlow;
                entry.UpLocal = (Vector3)Vector3D.TransformNormal(Vector3D.Up, entry.WorldInv);
                entry.Built.Wet = new SixSides { PX = 0.7f, PY = 0.8f, PZ = 0.6f, NX = 0.7f, NY = 0.1f, NZ = 0.6f };
            }
            frame.GroundBuilt.Wet = new SixSides { PX = 0.6f, PY = 0.8f, PZ = 0.6f, NX = 0.6f, NY = 0.1f, NZ = 0.6f };
            frame.MaxDepth = 0.8f;

            // The faces, a cell at a time in no order (as the game draws its instances), each cut up as a block's model is: finer close by.
            var corners = new List<WetCorner>();
            var cells = new List<Vector2I>();
            for (int g = 0; g < made.Count; g++)
                foreach (int cell in state.Grids[g].Occupied)
                    cells.Add(new Vector2I(g, cell));
            for (int n = cells.Count - 1; n > 0; n--)
            {
                int k = random.Next(n + 1);
                Vector2I keep = cells[n];
                cells[n] = cells[k];
                cells[k] = keep;
            }
            foreach (Vector2I each in cells)
            {
                Made one = made[each.X];
                int x = each.Y % one.Dims.X, y = each.Y / one.Dims.X % one.Dims.Y, z = each.Y / one.Dims.X / one.Dims.Y;
                float shade = _standing ? 0.42f : 0.25f + 0.5f * (float)random.NextDouble();
                var colour = new Vector3(shade, shade * 0.95f, shade * (_standing ? 0.95f : 0.8f + 0.3f * (float)random.NextDouble()));
                bool flat = one.Cells[2 * each.Y] != ulong.MaxValue;
                for (int side = 0; side < 6; side++)
                {
                    int axis = side % 3, sign = side < 3 ? 1 : -1;
                    var to = new Vector3I(x + (axis == 0 ? sign : 0), y + (axis == 1 ? sign : 0), z + (axis == 2 ? sign : 0));
                    bool outside = to.X < 0 || to.Y < 0 || to.Z < 0 || to.X >= one.Dims.X || to.Y >= one.Dims.Y || to.Z >= one.Dims.Z;
                    int next = outside ? -1 : to.X + one.Dims.X * (to.Y + one.Dims.Y * to.Z);
                    if (next >= 0 && one.Cells[2 * next] == ulong.MaxValue)
                        continue;
                    Vector3D normal = Vector3D.Zero, u = Vector3D.Zero, v = Vector3D.Zero, corner = new Vector3D(x, y, z);
                    normal.SetDim(axis, sign);
                    int a = (axis + 1) % 3, b = (axis + 2) % 3;
                    u.SetDim(a, 1.0);
                    v.SetDim(b, 1.0);
                    if (sign > 0)
                        corner.SetDim(axis, corner.GetDim(axis) + 1.0);
                    if (flat)
                    {
                        // (Its top quarter alone.)
                        if (axis == 1 && sign < 0)
                            corner.Y += 0.75;
                        if (axis != 1)
                        {
                            corner.Y += 0.75;
                            if (a == 1) u *= 0.25; else v *= 0.25;
                        }
                    }
                    Vector3 way = (Vector3)Vector3D.TransformNormal(normal, one.World);
                    double far = (OfCell(one, corner + (u + v) * 0.5, WetCamera)).Length();
                    int cuts = (int)MathHelper.Clamp((float)(triangles * one.Size / 2.5 * Math.Min(1.0, 22.0 / far)), 1f, triangles);
                    for (int i = 0; i < cuts; i++)
                        for (int j = 0; j < cuts; j++)
                        {
                            Vector3D p = corner + u * ((double)i / cuts) + v * ((double)j / cuts), du = u / cuts, dv = v / cuts;
                            Vector3 p0 = OfCell(one, p, WetCamera), p1 = OfCell(one, p + du, WetCamera), p2 = OfCell(one, p + dv, WetCamera), p3 = OfCell(one, p + du + dv, WetCamera);
                            foreach (Vector3 at in new[] { p0, p1, p2, p1, p3, p2 })
                                corners.Add(new WetCorner { At = at, Normal = way, Colour = colour });
                        }
                }
            }
            // (For the pictures: a railing of thin bars close before the eye, with the wet deck and its dry places behind it. What stands behind bars that go across the view is
            // uncovered and covered again in every frame.)
            if (rails)
                for (int n = -40; n <= 40; n++)
                {
                    float x = n * 0.12f, z = -1.6f, low = -WetDeck, high = -WetDeck + 1.05f;
                    foreach (Vector3 at in new[] { new Vector3(x, low, z), new Vector3(x + 0.03f, low, z), new Vector3(x, high, z), new Vector3(x + 0.03f, low, z), new Vector3(x + 0.03f, high, z), new Vector3(x, high, z) })
                        corners.Add(new WetCorner { At = at, Normal = Vector3.Backward, Colour = new Vector3(0.5f, 0.45f, 0.1f) });
                }
            scene.Blocks = corners.Count;
            const int ground = 120;
            for (int i = -ground; i < ground; i++)
                for (int j = -ground; j < ground; j++)
                {
                    const float step = 6f;
                    float low = -3.75f - WetDeck - 1f;
                    foreach (Vector2 q in new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) })
                        corners.Add(new WetCorner { At = new Vector3((i + q.X) * step, low, (j + q.Y) * step), Normal = Vector3.Up, Colour = new Vector3(0.2f, 0.24f, 0.12f) });
                }
            scene.Corners = corners.ToArray();
            return scene;
        }

        private static byte[] WetCompile(string stub, string overlay, string entry, string profile, int kind)
        {
            var macros = new List<ShaderMacro>();
            if (overlay != null)
            {
                macros.Add(new ShaderMacro("STUB_WITH_OVERLAY", "1"));
                macros.Add(new ShaderMacro("RENDERING_PASS", "0"));
                macros.Add(new ShaderMacro("STUB_KIND", kind.ToString()));
                if (kind == 3)
                    macros.Add(new ShaderMacro("USE_VOXEL_DATA", "1"));
            }
            byte[] code = null;
            string error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using (var include = new OverlayCheck.OverlayInclude { Text = overlay ?? "" })
                    using (CompilationResult result = ShaderBytecode.Compile(stub + WetShaders, entry, profile, ShaderFlags.None, EffectFlags.None, macros.ToArray(), include, "OverlayStub.hlsl"))
                    {
                        if (result.HasErrors || result.Bytecode == null)
                            error = result.Message;
                        else
                        {
                            code = result.Bytecode.Data;
                            using (var read = new ShaderReflection(result.Bytecode))
                                Say("  " + entry + (overlay != null ? " (" + (kind == 3 ? "ground" : "blocks") + ")" : "") + ": " + read.Description.InstructionCount + " instructions, " + read.Description.TempRegisterCount + " registers");
                        }
                    }
                }
                catch (Exception ex) { error = ex.Message; }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            if (code == null)
                throw new InvalidOperationException(entry + " did not build: " + error);
            return code;
        }

        // One state of the rows, by the numbers the overlay is sent.
        private sealed class WetSet
        {
            public string Name;
            public bool Old;                 // the wet by the maps of the fall, as before it was summed over time (WetField)
            public bool Moves, Fresh;        // Fresh: with nothing to go by from the frame before, as after a jump
            public int Mode = RainDirections.Selector, Every = 1, Grids = 6;
        }

        /// <summary>What tools\wet-check.ps1 runs.</summary>
        internal static string Wet(string stub, string overlay, string was, string settings, string folder, bool hardware, int wide, int high, int triangles, bool time, string only)
        {
            _said = new List<string>();
            try { WetRun(stub, overlay, was, settings, folder, hardware, wide, high, triangles, time, only); }
            catch (Exception ex) { Judge(false, "the check stopped: " + ex); }
            return string.Join("\n", _said);
        }

        private static void WetWeather(string settings)
        {
            Settings.Restore(settings);
            WeatherState.Type = Materials.Rain.Number;
            WeatherState.Intensity = 1f;
            WeatherState.DebugView = false;
            WeatherState.Up = Vector3.Up;
            WeatherState.East = Vector3.Right;
            WeatherState.North = Vector3.Forward;
            WeatherState.Gravity = WeatherState.AirDensity = WeatherState.AirPressure = 1f;
            WeatherState.WindDirection = Vector3.Normalize(new Vector3(3.5f, 0f, 1.2f));
            WeatherState.WindSpeedSteady = WeatherState.WindSpeedNow = 4f;
            WeatherState.FallSpeedNow = 8f;
            WeatherState.GroundFlow = new Vector3(3.5f, -8f, 1.2f);
            WeatherState.TerrainEnabled = WeatherState.ShelterEnabled = true;
            Resolved.Fresh();
        }

        private static float WetWrapped(double place) => (float)(place - Math.Floor(place / 256.0) * 256.0);

        private static void WetRun(string stub, string overlay, string was, string settings, string folder, bool hardware, int wide, int high, int triangles, bool time, string only)
        {
            var c = CultureInfo.InvariantCulture;
            WetWeather(settings);
            if (was != null && !was.Contains("ws_shore"))
            {
                WeatherState.PuddleEdge = WeatherState.PuddleMargin = WeatherState.WindRipples = 0f;      // (another overlay from before the edge of puddles: the same to the byte only without it)
                Resolved.Fresh();
            }
            if (was != null && !was.Contains("ws_ripples"))
            {
                WeatherState.PuddleRipples = 0f;
                Resolved.Fresh();
            }
            _standing = only != null && only.StartsWith("stand", StringComparison.Ordinal);
            _huts = _standing && only.StartsWith("standdoubt", StringComparison.Ordinal);
            WetScene scene = MakeWetScene(triangles, !time && !_standing);
            Say("What the rain does to blocks, by the steps of the PERFORMANCE page: a base and five ships, " + scene.Blocks / 3 + " triangles of blocks, " + wide + " x " + high + ", " + (hardware ? "on the card" : "on the processor"));
            if (!time)
                WetPlaces();
            var held = new List<IDisposable>();
            T Keep<T>(T one) where T : IDisposable { held.Add(one); return one; }
            try
            {
                var device = Keep(new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None));
                DeviceContext context = device.ImmediateContext;
                if (!time)
                    WetUntold(device, context);
                byte[] vsCode = WetCompile(stub, null, "VSWet", "vs_5_0", 0);
                var vs = Keep(new VertexShader(device, vsCode));
                var layout = Keep(new InputLayout(device, vsCode, new[] { new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0), new InputElement("NORMAL", 0, Format.R32G32B32_Float, 12, 0), new InputElement("COLOR", 0, Format.R32G32B32_Float, 24, 0) }));
                var now = Keep(new PixelShader(device, WetCompile(stub, overlay, "PSWet", "ps_5_0", 1)));
                var nowLand = Keep(new PixelShader(device, WetCompile(stub, overlay, "PSWet", "ps_5_0", 3)));
                PixelShader then = was == null ? null : Keep(new PixelShader(device, WetCompile(stub, was, "PSWet", "ps_5_0", 1)));
                PixelShader thenLand = was == null ? null : Keep(new PixelShader(device, WetCompile(stub, was, "PSWet", "ps_5_0", 3)));

                Buffer corners;
                fixed (WetCorner* from = scene.Corners)
                    corners = Keep(new Buffer(device, (IntPtr)from, new BufferDescription(scene.Corners.Length * 36, ResourceUsage.Immutable, BindFlags.VertexBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                var frameBuffer = Keep(new Buffer(device, new BufferDescription(22 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                var extraBuffer = Keep(new Buffer(device, new BufferDescription(ShelterFeed.FloatCount * 4, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                var targets = new Texture2D[3];
                var into = new RenderTargetView[3];
                var desc = new Texture2DDescription { Width = wide, Height = high, MipLevels = 1, ArraySize = 1, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget };
                for (int n = 0; n < 3; n++)
                {
                    desc.Format = n == 1 ? Format.R10G10B10A2_UNorm : Format.R8G8B8A8_UNorm;
                    if (!time) desc.Format = Format.R8G8B8A8_UNorm;
                    targets[n] = Keep(new Texture2D(device, desc));
                    into[n] = Keep(new RenderTargetView(device, targets[n]));
                }
                desc.Format = Format.R8G8B8A8_UNorm;
                desc.BindFlags = BindFlags.None;
                desc.Usage = ResourceUsage.Staging;
                desc.CpuAccessFlags = CpuAccessFlags.Read;
                var back = Keep(new Texture2D(device, desc));
                desc.CpuAccessFlags = CpuAccessFlags.None;
                desc.Usage = ResourceUsage.Default;
                desc.BindFlags = BindFlags.DepthStencil;
                desc.Format = Format.D32_Float;
                var depth = Keep(new DepthStencilView(device, Keep(new Texture2D(device, desc))));
                DepthStencilStateDescription nearer = DepthStencilStateDescription.Default();
                nearer.DepthComparison = Comparison.Greater;
                var test = Keep(new DepthStencilState(device, nearer));
                RasterizerStateDescription raster = RasterizerStateDescription.Default();
                raster.CullMode = CullMode.None;
                var plain = Keep(new RasterizerState(device, raster));
                SamplerStateDescription sampling = SamplerStateDescription.Default();
                sampling.Filter = Filter.MinMagMipLinear;
                var linear = Keep(new SamplerState(device, sampling));
                ShaderResourceView rooms;
                fixed (byte* bytes = scene.Rooms)
                {
                    var made = Keep(new Texture3D(device, new Texture3DDescription { Width = scene.Packed.X, Height = scene.Packed.Y, Depth = scene.Packed.Z, MipLevels = 1, Format = Format.R8_UNorm, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource },
                        new[] { new SharpDX.DataBox((IntPtr)bytes, scene.Packed.X, scene.Packed.X * scene.Packed.Y) }));
                    rooms = Keep(new ShaderResourceView(device, made));
                }

                FallShadow.Release();
                Vector3D eye = Vector3D.Zero;
                double yaw = 0.0, pitch = -4.0;
                // (What WetKept has in the game: two pictures by turns, and the frame before.)
                var kept = new Texture2D[2];
                var keptInto = new RenderTargetView[2];
                var keptFrom = new ShaderResourceView[2];
                for (int n = 0; n < 2; n++)
                {
                    kept[n] = Keep(WetKept.Picture(device, wide, high));
                    keptInto[n] = Keep(new RenderTargetView(device, kept[n]));
                    keptFrom[n] = Keep(new ShaderResourceView(device, kept[n]));
                }
                WetKept.Seen seenNow = new WetKept.Seen(), seenThen = new WetKept.Seen();
                int keptAt = 0;
                bool keeping = false;

                void Put(WetSet set)
                {
                    WetField.Off = set.Old;
                    int count = Math.Min(set.Grids, scene.State.Count);
                    scene.State.Count = count;
                    scene.State.Camera = scene.State.CameraThen = WetCamera + eye;
                    FallShadow.Send(device, context, scene.State);
                    RainDirections.Bake(device, scene.State, count);
                    scene.State.Count = scene.Grids.Length;

                    double y = yaw * Math.PI / 180.0, p = pitch * Math.PI / 180.0;
                    var ahead = new Vector3((float)(Math.Sin(y) * Math.Cos(p)), (float)Math.Sin(p), (float)(-Math.Cos(y) * Math.Cos(p)));
                    Vector3 right = Vector3.Normalize(Vector3.Cross(ahead, Vector3.Up)), above = Vector3.Cross(right, ahead);
                    // (The corners were laid out from where the camera begins: the shader takes them from where it is.)
                    float tall = 0.6f;
                    var f = new float[22 * 4];
                    int at = 0;
                    void Row(Vector3 v, float w) { f[at++] = v.X; f[at++] = v.Y; f[at++] = v.Z; f[at++] = w; }
                    f[at++] = tall * wide / high; f[at++] = tall; f[at++] = wide; f[at++] = high;
                    Row(right, 77.7f); Row(above, 0.9f); Row(ahead, 1.5f); Row(Vector3.Up, 60000f); Row(Vector3.Right, 0f); Row(Vector3.Forward, Materials.Rain.Number);
                    Row(Vector3.Normalize(new Vector3(0.5f, 0.6f, -0.6f)), 0.35f); Row(WeatherState.WindDirection, 0.8f);
                    Row(new Vector3(WetWrapped(WetCamera.X + eye.X), WetWrapped(WetCamera.Y + eye.Y), WetWrapped(WetCamera.Z + eye.Z)), 0f);
                    Row((Vector3)eye, 0f);
                    fixed (float* v = f)
                        context.UpdateSubresource(new SharpDX.DataBox((IntPtr)v), frameBuffer, 0);

                    var extra = new float[ShelterFeed.FloatCount];
                    ShelterFeed.Pretend(-1, Vector3.Zero, Vector3.Zero, 1f, 0f, 0f, new Vector3(1f, 0f, 0f));
                    scene.Frame.CameraThen = WetCamera + eye;
                    fixed (float* v = extra)
                    {
                        ShelterFeed.Fill(v, scene.Frame, WetCamera + eye, true, 0.01f);
                        v[ShelterFeed.WetIndex + 3] = 1f;
                        v[ShelterFeed.LandIndex] = set.Mode;
                        keeping = set.Every > 1;
                        if (keeping)
                        {
                            keptAt = 1 - keptAt;
                            // (The same picture as the vertices go by: across, up, and one over how far off along the view.)
                            float ex = f[0], ey = f[1];
                            var seen = new Matrix(right.X / ex, above.X / ey, 0f, ahead.X, right.Y / ex, above.Y / ey, 0f, ahead.Y, right.Z / ex, above.Z / ey, 0f, ahead.Z, 0f, 0f, 0.1f, 0f);
                            seenNow.Take(scene.Frame, WetCamera + eye, seen);
                            seenThen.Valid &= !set.Fresh;
                            WetKept.Lay(v, set.Every, seenNow, seenThen);
                            WetKept.Seen keep = seenThen;
                            seenThen = seenNow;
                            seenNow = keep;
                        }
                        else
                            seenThen.Valid = false;
                        context.UpdateSubresource(new SharpDX.DataBox((IntPtr)v), extraBuffer, 0);
                    }
                }

                void Draw(PixelShader ps, PixelShader land)
                {
                    context.ClearState();
                    context.OutputMerger.SetRenderTargets(depth, keeping ? new[] { into[0], into[1], into[2], keptInto[keptAt] } : into);
                    context.OutputMerger.SetDepthStencilState(test);
                    context.Rasterizer.State = plain;
                    context.Rasterizer.SetViewport(0, 0, wide, high);
                    context.InputAssembler.InputLayout = layout;
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(corners, 36, 0));
                    context.VertexShader.Set(vs);
                    context.VertexShader.SetConstantBuffer(0, frameBuffer);
                    context.PixelShader.SetConstantBuffer(0, frameBuffer);
                    context.PixelShader.SetConstantBuffer(ShelterFeed.ConstantSlot, extraBuffer);
                    context.PixelShader.SetShaderResource(ShelterFeed.TextureSlot, rooms);
                    context.PixelShader.SetSampler(DropSim.SamplerSlot, linear);
                    FallShadow.Bind(context.PixelShader);
                    RainDirections.BindMaps(context.PixelShader);
                    RainDirections.BindSeen(context.PixelShader);
                    if (keeping)
                    {
                        context.PixelShader.SetShaderResource(WetKept.Slot, keptFrom[1 - keptAt]);
                        context.ClearRenderTargetView(keptInto[keptAt], new RawColor4());
                    }
                    foreach (RenderTargetView one in into)
                        context.ClearRenderTargetView(one, new RawColor4(0f, 0f, 0f, 0f));
                    context.ClearDepthStencilView(depth, DepthStencilClearFlags.Depth, 0f, 0);
                    if (ps != null)
                    {
                        context.PixelShader.Set(ps);
                        context.Draw(scene.Blocks, 0);
                    }
                    if (land != null)
                    {
                        context.PixelShader.Set(land);
                        context.Draw(scene.Corners.Length - scene.Blocks, scene.Blocks);
                    }
                }

                byte[][] Read()
                {
                    var read = new byte[3][];
                    for (int n = 0; n < 3; n++)
                    {
                        read[n] = new byte[wide * high * 4];
                        context.CopyResource(targets[n], back);
                        SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        for (int y = 0; y < high; y++)
                            System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, read[n], y * wide * 4, wide * 4);
                        context.UnmapSubresource(back, 0);
                    }
                    return read;
                }

                FallShadow.State asMade = scene.State;
                Vector3 lasting = asMade.Goes[FallShadow.Lasting];
                // What has been summed of the rain, as it is after some minutes of it. Not where another overlay is held against this to the last byte.
                void Sum()
                {
                    for (int n = 0; n < 60 && !_standing && (time || was == null); n++)
                    {
                        FallShadow.Send(device, context, scene.State);
                        for (int k = 0; k < 40; k++)
                            WetField.Step(device, scene.State, scene.State.Count, 0.5f, true, 600f);
                    }
                }
                // (The sum goes over to the other wind as well: by itself it stands still, and nothing would change on the blocks.)
                _wetChanges = other =>
                {
                    asMade.Goes[FallShadow.Lasting] = other ? new Vector3(-lasting.X, lasting.Y, lasting.Z) : lasting;
                    Sum();
                };
                Sum();
                if (WetField.Count > 0)
                    Say("  summed for " + WetField.Count + " grids, " + N(WetField.Bytes / 1048576.0, "0.0") + " MB");
                if (_standing)
                    WetStand(device, scene, Put, Draw, Read, now, nowLand, then, thenLand, folder, wide, high, only, by => eye = by, (a, b) => { yaw = a; pitch = b; });
                else if (time && only == "light")
                {
                    Put(WetTimed[0]);
                    WetLight(device, context, scene, vs, layout, corners, frameBuffer, depth, test, plain, linear, wide, high);
                }
                else if (time)
                    WetTimes(device, context, Put, Draw, now, nowLand, then, thenLand, only, n => { eye = new Vector3D(0.02 * n, 0, -0.05 * n); yaw = 0.5 * n; });
                else
                    WetPictures(Put, Draw, Read, now, nowLand, then, thenLand, folder, wide, high, by => eye = by, (a, b) => { yaw = a; pitch = b; });
                context.ClearState();
            }
            finally
            {
                FallShadow.Release();
                RainDirections.Release();
                held.Reverse();
                foreach (IDisposable one in held)
                    one.Dispose();
            }
        }

        // Where a place on each thing was in the last picture, by the rows the shader is given, against the sum done plainly: on what stands still while the camera goes and turns, on the
        // ship the camera rides on, on one that goes by (which is to have none), on one that was not there before, and on the ground after the camera has jumped.
        private static void WetPlaces()
        {
            var random = new Random(4471);
            double Any(double most) => (random.NextDouble() * 2.0 - 1.0) * most;
            var extra = new float[ShelterFeed.FloatCount];
            double worst = 0.0;
            int asked = 0, wrong = 0;
            for (int go = 0; go < 200; go++)
            {
                bool jumps = go % 20 == 19;
                Vector3D then = WetCamera + new Vector3D(Any(900), Any(900), Any(900)), step = new Vector3D(Any(2), Any(2), Any(2)), now = then + step + (jumps ? new Vector3D(0, 5000, 0) : Vector3D.Zero);
                MatrixD World(Vector3D at) { MatrixD m = MatrixD.CreateFromYawPitchRoll(Any(3), Any(3), Any(3)); m.Translation = at + new Vector3D(Any(60), Any(60), Any(60)); return m; }
                MatrixD stands = World(then), rides = World(then), by = World(then), fresh = World(then), turned = MatrixD.CreateFromYawPitchRoll(0.01, -0.02, 0.005);
                MatrixD ridesNow = rides * MatrixD.CreateTranslation(step), byNow = turned * by * MatrixD.CreateTranslation(new Vector3D(0.6, 0, 0.3));
                Matrix Picture() => Matrix.CreateLookAt(Vector3.Zero, Vector3.Normalize(new Vector3((float)Any(1), (float)Any(0.4), -1f)), Vector3.Up) * Matrix.CreatePerspectiveFieldOfView(1.1f, 1.78f, 0.05f, 5000f);
                Matrix pictureThen = Picture(), pictureNow = Picture();
                var a = new Scene.Frame { Count = 3, CameraThen = then };
                a.Entries[0] = new Scene.Entry { Id = 1, WorldInv = MatrixD.Invert(stands) };
                a.Entries[1] = new Scene.Entry { Id = 2, WorldInv = MatrixD.Invert(rides), Rides = true };
                a.Entries[2] = new Scene.Entry { Id = 3, WorldInv = MatrixD.Invert(by) };
                // (In another order, and one more. What the camera rides on is a little behind where it is drawn, and so is the camera it is given with.)
                var lag = new Vector3D(0.4, 0.1, -0.3);
                var b = new Scene.Frame { Count = 4, CameraThen = now - lag };
                b.Entries[0] = new Scene.Entry { Id = 9, WorldInv = MatrixD.Invert(fresh) };
                b.Entries[1] = new Scene.Entry { Id = 3, WorldInv = MatrixD.Invert(byNow) };
                b.Entries[2] = new Scene.Entry { Id = 2, WorldInv = MatrixD.Invert(ridesNow * MatrixD.CreateTranslation(-lag)), Rides = true };
                b.Entries[3] = new Scene.Entry { Id = 1, WorldInv = MatrixD.Invert(stands) };
                WetKept.Seen seenThen = new WetKept.Seen(), seenNow = new WetKept.Seen();
                seenThen.Take(a, then, pictureThen);
                seenNow.Take(b, now, pictureNow);
                fixed (float* f = extra)
                    WetKept.Lay(f, 4, seenNow, seenThen);
                for (int whose = 0; whose < 5; whose++)
                {
                    var local = new Vector3D(Any(8), Any(8), Any(8));
                    Vector3D at = whose == 0 ? now + new Vector3D(Any(80), Any(80), Any(80)) : whose == 1 ? Vector3D.Transform(local, fresh) : whose == 2 ? Vector3D.Transform(local, byNow) : whose == 3 ? Vector3D.Transform(local, ridesNow) : Vector3D.Transform(local, stands);
                    Vector3D was = whose == 3 ? Vector3D.Transform(local, rides) : at;
                    var place = new Vector4((Vector3)(at - now), 1f);
                    Vector4 Row(int n) { int k = ShelterFeed.LandIndex + 12 + (whose * 3 + n) * 4; return new Vector4(extra[k], extra[k + 1], extra[k + 2], extra[k + 3]); }
                    var says = new Vector3(Vector4.Dot(Row(0), place), Vector4.Dot(Row(1), place), Vector4.Dot(Row(2), place));
                    Vector4 truth = Vector4.Transform(new Vector4((Vector3)(was - then), 1f), pictureThen);
                    asked++;
                    if (whose == 1 || whose == 2 || whose == 0 && jumps)
                        wrong += says != Vector3.Zero ? 1 : 0;
                    else if (truth.W > 1f && Math.Abs(truth.X) < truth.W && Math.Abs(truth.Y) < truth.W)
                        worst = Math.Max(worst, Math.Max(Math.Abs(says.X / says.Z - truth.X / truth.W), Math.Abs(says.Y / says.Z - truth.Y / truth.W)) * 1920.0);
                }
            }
            Judge(wrong == 0 && worst < 0.1, "where " + asked + " places were in the last picture, while the camera goes and turns, on what stands, on the ship it rides on: at most " + N(worst, "0.000") + " of a pixel out at 3840 across; " + wrong
                + " on what goes by, is new, or after a jump are given a place where there is none");

            // Whose light is their own when it is to be fewer (RainStops.Rank): the one the player flies however small, the base he is in, then by size and nearness, and no change of mind for a little.
            double own = RainStops.Ranked(true, 0.0, 8.0, false), home = RainStops.Ranked(false, 0.0, 150.0, true), hangar = RainStops.Ranked(false, 0.0, 40.0, false), near = RainStops.Ranked(false, 10.0, 40.0, false), far = RainStops.Ranked(false, 80.0, 40.0, false), big = RainStops.Ranked(false, 80.0, 400.0, false);
            Judge(own < home && home < hangar && hangar < big && big < near && near < far && RainStops.Ranked(false, 12.0, 40.0, true) < near, "of the grids the one the player is in comes first, then the base round him, then by size and nearness; and one that has light of its own keeps it from one that is only a little nearer");
        }

        private static readonly WetSet[] WetTimed =
        {
            new WetSet { Name = "full" },
            new WetSet { Name = "effects on objects off", Mode = 17 },
            new WetSet { Name = "full, by the maps and not summed", Old = true },
            new WetSet { Name = "rain paths off", Mode = 18 },
            new WetSet { Name = "rain paths and room maps off", Mode = 19 },
            new WetSet { Name = "wet finish off", Mode = 20 },
            new WetSet { Name = "every 2nd frame", Every = 2 },
            new WetSet { Name = "every 4th frame", Every = 4 },
            new WetSet { Name = "every 4th frame, turning and walking", Every = 4, Moves = true },
            new WetSet { Name = "every 4th frame, just jumped", Every = 4, Fresh = true },
            new WetSet { Name = "full, turning and walking", Moves = true },
            // (Not a step of any row: what the rain shelter of four more grids costs on surfaces, which is why "Grids with own light" leaves it alone.)
            new WetSet { Name = "rain kept off by 2 grids of the 6", Grids = 2 },
        };

        private static void WetTimes(Device device, DeviceContext context, Action<WetSet> put, Action<PixelShader, PixelShader> draw, PixelShader now, PixelShader nowLand, PixelShader then, PixelShader thenLand, string only, Action<int> stand)
        {
            const int Over = 8, Goes = 21;
            using (var whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var before = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var after = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var ran = new Query(device, new QueryDescription { Type = QueryType.PipelineStatistics }))
            {
                double Once(WetSet set, PixelShader ps, PixelShader land, out long runs)
                {
                    for (int n = -4; n < 0; n++)
                    {
                        stand(set.Moves ? n : 0);
                        put(set);
                        draw(ps, land);
                    }
                    context.Begin(ran);
                    context.Begin(whole);
                    context.End(before);
                    for (int n = 0; n < Over; n++)
                    {
                        stand(set.Moves ? n : 0);
                        put(set);
                        draw(ps, land);
                    }
                    context.End(after);
                    context.End(whole);
                    context.End(ran);
                    context.Flush();
                    QueryDataTimestampDisjoint clock;
                    long from, to;
                    QueryDataPipelineStatistics counted;
                    while (!context.GetData(whole, AsynchronousFlags.None, out clock) || !context.GetData(before, AsynchronousFlags.None, out from) || !context.GetData(after, AsynchronousFlags.None, out to) || !context.GetData(ran, AsynchronousFlags.None, out counted))
                        Thread.Sleep(0);
                    runs = counted.PSInvocationCount / Over;
                    return clock.Disjoint ? double.NaN : (to - from) * 1000.0 / clock.Frequency / Over;
                }

                // One frame after another, each timed for itself, while the camera walks and turns: whether they are even.
                foreach (int every in new[] { 1, 2, 4 })
                {
                    const int Frames = 16;
                    var set = new WetSet { Every = every, Moves = true };
                    var each = new List<double>[Frames];
                    for (int n = 0; n < Frames; n++)
                        each[n] = new List<double>();
                    for (int go = 0; go < 9; go++)
                    {
                        for (int n = -5; n < 0; n++)
                        {
                            stand(n);
                            put(set);
                            draw(now, null);
                        }
                        for (int n = 0; n < Frames; n++)
                        {
                            stand(n);
                            put(set);
                            context.Begin(whole);
                            context.End(before);
                            draw(now, null);
                            context.End(after);
                            context.End(whole);
                            context.Flush();
                            QueryDataTimestampDisjoint clock;
                            long from, to;
                            while (!context.GetData(whole, AsynchronousFlags.None, out clock) || !context.GetData(before, AsynchronousFlags.None, out from) || !context.GetData(after, AsynchronousFlags.None, out to))
                                Thread.Sleep(0);
                            if (!clock.Disjoint)
                                each[n].Add((to - from) * 1000.0 / clock.Frequency);
                        }
                    }
                    var middles = new List<double>();
                    foreach (List<double> one in each)
                    {
                        one.Sort();
                        if (one.Count > 0)
                            middles.Add(one[Math.Min(2, one.Count - 1)]);
                    }
                    middles.Sort();
                    Say("  every " + every + ": " + Frames + " frames one after another, walking and turning: " + N(middles[0], "0.000") + " to " + N(middles[middles.Count - 1], "0.000") + " ms each");
                }

                foreach (bool land in new[] { false, true })
                {
                    var rows = new List<WetSet>(WetTimed);
                    if (!string.IsNullOrEmpty(only))
                        rows.RemoveAll(one => one != WetTimed[0] && one != WetTimed[1] && one.Name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0);
                    var took = new List<double>[rows.Count + 1];
                    for (int n = 0; n < took.Length; n++)
                        took[n] = new List<double>();
                    long runs = 0;
                    for (int go = 0; go < Goes; go++)
                        for (int n = 0; n < took.Length; n++)
                        {
                            if (n == rows.Count && then == null)
                                continue;
                            WetSet set = n < rows.Count ? rows[n] : rows[0];
                            PixelShader ps = n < rows.Count ? now : then, its = n < rows.Count ? nowLand : thenLand;
                            double ms = Once(set, land ? null : ps, land ? its : null, out runs);
                            if (!double.IsNaN(ms))
                                took[n].Add(ms);
                        }
                    // (The third least of them: whatever else the card has to do only adds to a time, and the least alone may be a stroke of luck.)
                    double Middle(List<double> all) { all.Sort(); return all.Count == 0 ? double.NaN : all[Math.Min(2, all.Count - 1)]; }
                    double full = Middle(took[0]);
                    Say("  " + (land ? "the ground" : "blocks") + ", ms a drawing (the third least of " + Goes + "; " + runs.ToString("N0", CultureInfo.InvariantCulture) + " runs of the pixel shader):");
                    for (int n = 0; n < took.Length; n++)
                    {
                        if (took[n].Count == 0)
                            continue;
                        double ms = Middle(took[n]);
                        Say("    " + (n < rows.Count ? rows[n].Name : "the overlay compared with, full").PadRight(34) + N(ms, "0.000") + "   saves " + N(full - ms, "0.000") + "   (from " + N(took[n][0], "0.000") + " to " + N(took[n][took[n].Count - 1], "0.000") + ")");
                    }
                }
            }
        }

        // What the light from all round takes (LightRead.hlsli, asked once for every pixel that shows a block) with so many grids in the lattices, and what keeping them does.
        private static void WetLight(Device device, DeviceContext context, WetScene scene, VertexShader vs, InputLayout layout, Buffer corners, Buffer frameBuffer, DepthStencilView depth, DepthStencilState test, RasterizerState plain, SamplerState linear, int wide, int high)
        {
            const string where = @"
struct WetSeen { float4 at : SV_Position; nointerpolation float3 n : NORMAL; nointerpolation float3 colour : COLOR; };
cbuffer StubFrame : register(b0) { float4 stub_eye, stub_right, stub_above, stub_ahead; };
void PSWhere(WetSeen i, out float4 a : SV_Target0, out float4 b : SV_Target1)
{
    float2 uv = i.at.xy / stub_eye.zw;
    a = float4((stub_ahead.xyz + stub_right.xyz * ((uv.x * 2.0 - 1.0) * stub_eye.x) + stub_above.xyz * ((1.0 - uv.y * 2.0) * stub_eye.y)) * (0.1 / i.at.z), 1.0);
    b = float4(i.n, 1.0);
}";
            string ask = ShaderText.Whole("SamplerState LinearSampler : register(s2);\n#include \"LightRead.hlsli\"\n#include \"LightLean.hlsli\"\n") + @"
Texture2D<float4> Where : register(t0);
Texture2D<float4> Which : register(t1);
RWTexture2D<float4> Says : register(u0);
[numthreads(8, 8, 1)] void main(uint3 i : SV_DispatchThreadID)
{
    float4 p = Where[i.xy];
    if (p.w < 0.5) return;
    float3 n = Which[i.xy].xyz;
    LLLight l = LLAskLean(p.xyz, n, reflect(normalize(p.xyz), n));
    Says[i.xy] = float4(dot(l.falls, 1.0 / 3.0), dot(l.mirrored, 1.0 / 3.0), 0.0, 1.0);
}";
            var held = new List<IDisposable>();
            T Keep<T>(T one) where T : IDisposable { held.Add(one); return one; }
            try
            {
                var seen = new ShaderResourceView[2];
                var into = new RenderTargetView[2];
                var desc = new Texture2DDescription { Width = wide, Height = high, MipLevels = 1, ArraySize = 1, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource, Format = Format.R32G32B32A32_Float };
                for (int n = 0; n < 2; n++)
                {
                    var picture = Keep(new Texture2D(device, desc));
                    into[n] = Keep(new RenderTargetView(device, picture));
                    seen[n] = Keep(new ShaderResourceView(device, picture));
                }
                desc.BindFlags = BindFlags.UnorderedAccess;
                desc.Format = Format.R16G16B16A16_Float;
                var picture_ = Keep(new Texture2D(device, desc));
                var says = Keep(new UnorderedAccessView(device, picture_));
                desc.BindFlags = BindFlags.None;
                desc.Usage = ResourceUsage.Staging;
                desc.CpuAccessFlags = CpuAccessFlags.Read;
                var copy = Keep(new Texture2D(device, desc));
                float[] full = null;
                float[] Falls()
                {
                    var falls = new float[wide * high];
                    context.CopyResource(picture_, copy);
                    SharpDX.DataBox box = context.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    for (int y = 0; y < high; y++)
                        for (int x = 0; x < wide; x++)
                            falls[x + y * wide] = new VRageMath.PackedVector.HalfVector2 { PackedValue = ((ushort*)(box.DataPointer + y * box.RowPitch))[x * 4] }.ToVector2().X;
                    context.UnmapSubresource(copy, 0);
                    return falls;
                }
                PixelShader ps;
                ComputeShader cs;
                using (ShaderBin.Built code = ShaderBin.Compile(where, "PSWhere", "ps_5_0"))
                    ps = Keep(new PixelShader(device, code.Bytecode));
                using (ShaderBin.Built code = ShaderBin.Compile(ask, "main", "cs_5_0"))
                    cs = Keep(new ComputeShader(device, code.Bytecode));
                context.ClearState();
                context.OutputMerger.SetRenderTargets(depth, into);
                context.OutputMerger.SetDepthStencilState(test);
                context.Rasterizer.State = plain;
                context.Rasterizer.SetViewport(0, 0, wide, high);
                context.InputAssembler.InputLayout = layout;
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(corners, 36, 0));
                context.VertexShader.Set(vs);
                context.VertexShader.SetConstantBuffer(0, frameBuffer);
                context.PixelShader.SetConstantBuffer(0, frameBuffer);
                context.PixelShader.Set(ps);
                foreach (RenderTargetView one in into)
                    context.ClearRenderTargetView(one, new RawColor4());
                context.ClearDepthStencilView(depth, DepthStencilClearFlags.Depth, 0f, 0);
                context.Draw(scene.Blocks, 0);
                context.ClearState();

                LightCheck.Build();
                LightCheck.Light(1);
                LightCheck.SendSky(device);
                LightCheck.WithLand = false;
                LightLattice.Release();
                string times = "";
                foreach (int grids in new[] { 6, 5, 4, 3, 2, 6 })
                {
                    LightLattice.Told told = LightCheck.Tell(WetCamera);
                    var bright = new uint[scene.Packed.Cells.Length / 2];
                    for (int n = 0; n < bright.Length; n++)
                        bright[n] = LightCheck.Colour(0.5, 0.5, 0.5);
                    told.Blocks = new FallShadow.Blocks { Cells = scene.Packed.Cells, Light = scene.Packed.Cells, Bright = bright, X = scene.Packed.X, Y = scene.Packed.Y, Z = scene.Packed.Z };
                    told.Count = scene.State.Count;
                    Array.Copy(scene.State.Grids, told.Grids, scene.State.Grids.Length);
                    for (int n = 0; n < told.Count; n++)
                        told.Grids[n].Beyond = n >= grids;
                    int frames = 0;
                    do
                    {
                        LightLattice.Run(device, told);
                        context.Flush();
                    }
                    while (++frames < 3000 && (LightLattice.Waiting > 0 || frames < 60));
                    // (The least of nine middles: other programs draw on the card too.)
                    double Least(Action work, Action after) { double least = double.MaxValue; for (int n = 0; n < 9; n++) least = Math.Min(least, LightCheck.Timed(device, 9, work, after)); return least; }
                    double still = Least(() => LightLattice.Run(device, told), null);
                    double read = Least(() =>
                    {
                        LightLattice.Bind(context.ComputeShader);
                        LightLattice.BindLean(context.ComputeShader);
                        context.ComputeShader.SetSampler(2, linear);
                        context.ComputeShader.SetShaderResource(0, seen[0]);
                        context.ComputeShader.SetShaderResource(1, seen[1]);
                        context.ComputeShader.SetUnorderedAccessView(0, says);
                        context.ComputeShader.Set(cs);
                        context.Dispatch((wide + 7) / 8, (high + 7) / 8, 1);
                    }, () => context.ClearState());
                    float[] its = Falls();
                    full = full ?? its;
                    long lit = 0, lighter = 0, darker = 0;
                    for (int n = 0; n < its.Length; n++)
                    {
                        if (full[n] <= 0f)
                            continue;
                        lit++;
                        lighter += its[n] > full[n] * 1.25f ? 1 : 0;
                        darker += its[n] < full[n] * 0.8f ? 1 : 0;
                    }
                    times += (times.Length > 0 ? " " : "") + N(read, "0.000");
                    Say("    " + grids + " grids: reading it " + N(read, "0.000") + " ms, keeping it with nothing to ask " + N(still, "0.000") + " ms (" + frames + " frames till all was asked, " + LightLattice.Waiting + " left); of the pixels that show blocks " + N(100.0 * lighter / Math.Max(lit, 1), "0.0") + "% get over a quarter more light than with 6, " + N(100.0 * darker / Math.Max(lit, 1), "0.0") + "% over a fifth less");

                    // And from six to two and back, frame by frame: how far the last grid's fine lattice is shown.
                    if (grids == 6 && times.Contains(" "))
                    {
                        float last = 1f, most = 0f, least = 1f;
                        int back = 0;
                        for (int n = 0; n < 160; n++)
                        {
                            for (int k = 2; k < told.Count; k++)
                                told.Grids[k].Beyond = n < 80;
                            LightLattice.Run(device, told);
                            LightLattice.LatticeNow(2 * (told.Count - 1), out _, out _, out float shown, out _);
                            most = Math.Max(most, Math.Abs(shown - last));
                            least = Math.Min(least, shown);
                            back += n >= 80 && shown < 1f ? 1 : 0;
                            last = shown;
                        }
                        Judge(least == 0f && last == 1f && most < 0.05f && back < 50, "a grid that is left out goes, and comes back, a little at a time: at most " + N(most, "0.000") + " of it in a frame, down to " + N(least) + ", and whole again after " + back + " frames");
                    }
                }
            }
            finally
            {
                LightLattice.Release();
                held.Reverse();
                foreach (IDisposable one in held)
                    one.Dispose();
            }
        }

        // How the camera goes in the pictures, metres and degrees a frame: a walk and a slow turn, a quick look round, a step to the side along a railing, and past at a hundred metres a second.
        private static readonly (string Name, double Across, double On, double Turns)[] WetWays = { ("going", 0.03, -0.08, 0.7), ("turning", 0.0, 0.0, 4.0), ("along", 0.05, 0.0, 0.0), ("flying", 0.2, -1.6, 0.0) };

        // The game draws decals, trees and the ground into the same targets by shaders that know nothing of the fourth. What is in it there has to stay as it was.
        private static void WetUntold(Device device, DeviceContext context)
        {
            const string text = @"
float4 VSAll(uint n : SV_VertexID) : SV_Position { return float4(n == 2 ? 3.0 : -1.0, n == 1 ? 3.0 : -1.0, 0.5, 1.0); }
struct Four { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2; float2 d : SV_Target3; };
struct Three { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2; };
Four PSFour(float4 at : SV_Position) { Four o; o.a = 0.1; o.b = 0.2; o.c = 0.3; o.d = float2(0.25, 0.75); return o; }
Three PSThree(float4 at : SV_Position) { Three o; o.a = at.x / 64.0; o.b = 0.6; o.c = at.y / 64.0; return o; }";
            var held = new List<IDisposable>();
            T Keep<T>(T one) where T : IDisposable { held.Add(one); return one; }
            try
            {
                const int Side = 64;
                var into = new RenderTargetView[4];
                Texture2D kept = null;
                for (int n = 0; n < 4; n++)
                {
                    Texture2D one = Keep(n == 3 ? WetKept.Picture(device, Side, Side) : new Texture2D(device, new Texture2DDescription { Width = Side, Height = Side, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget }));
                    into[n] = Keep(new RenderTargetView(device, one));
                    kept = one;
                }
                Texture2DDescription desc = kept.Description;
                desc.Usage = ResourceUsage.Staging;
                desc.BindFlags = BindFlags.None;
                desc.CpuAccessFlags = CpuAccessFlags.Read;
                var back = Keep(new Texture2D(device, desc));
                var vs = Keep(new VertexShader(device, ShaderBytecode.Compile(text, "VSAll", "vs_5_0").Bytecode));
                var four = Keep(new PixelShader(device, ShaderBytecode.Compile(text, "PSFour", "ps_5_0").Bytecode));
                var three = Keep(new PixelShader(device, ShaderBytecode.Compile(text, "PSThree", "ps_5_0").Bytecode));
                // (As the game's MyBlendStateManager.BlendDecalNormalColorExt.)
                BlendStateDescription mixes = BlendStateDescription.Default();
                mixes.IndependentBlendEnable = true;
                for (int n = 0; n < 3; n++)
                {
                    mixes.RenderTarget[n].IsBlendEnabled = true;
                    mixes.RenderTarget[n].SourceBlend = n == 1 ? BlendOption.SourceAlpha : BlendOption.One;
                    mixes.RenderTarget[n].DestinationBlend = BlendOption.InverseSourceAlpha;
                    mixes.RenderTarget[n].RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue;
                }
                var decal = Keep(new BlendState(device, mixes));
                int wrong = 0;
                foreach (BlendState blend in new[] { null, decal })
                {
                    context.ClearState();
                    context.OutputMerger.SetRenderTargets(null, into);
                    context.Rasterizer.SetViewport(0, 0, Side, Side);
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    context.VertexShader.Set(vs);
                    context.PixelShader.Set(four);
                    context.Draw(3, 0);
                    context.OutputMerger.SetBlendState(blend);
                    context.PixelShader.Set(three);
                    context.Draw(3, 0);
                    context.CopyResource(kept, back);
                    SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    for (int y = 0; y < Side; y++)
                        for (int x = 0; x < Side; x++)
                        {
                            ushort* at = (ushort*)(box.DataPointer + y * box.RowPitch) + x * 2;
                            wrong += Math.Abs(at[0] - 16384) > 1 || Math.Abs(at[1] - 49151) > 1 ? 1 : 0;
                        }
                    context.UnmapSubresource(back, 0);
                }
                context.ClearState();
                Judge(wrong == 0, "what a shader that knows nothing of the fourth target draws, mixed in as a decal and not, leaves what is in it: " + wrong + " places are otherwise");
            }
            finally
            {
                held.Reverse();
                foreach (IDisposable one in held)
                    one.Dispose();
            }
        }

        private static void WetPictures(Action<WetSet> put, Action<PixelShader, PixelShader> draw, Func<byte[][]> read, PixelShader now, PixelShader nowLand, PixelShader then, PixelShader thenLand, string folder, int wide, int high, Action<Vector3D> stand, Action<double, double> look)
        {
            var views = new[] { new Vector3D(0, -4, 0), new Vector3D(35, -8, 0), new Vector3D(-40, -10, 0), new Vector3D(150, -6, 0), new Vector3D(-20, -25, 12) };
            var steps = new[] { new WetSet { Name = "every2", Every = 2 }, new WetSet { Name = "every4", Every = 4 } };
            foreach (Vector3D view in views)
            {
                stand(new Vector3D(0, view.Z, 0));
                look(view.X, view.Y);
                put(WetTimed[0]);
                draw(now, nowLand);
                byte[][] full = read();
                string name = "view" + Array.IndexOf(views, view);
                WetSave(folder, name + "-full", full, wide, high);
                if (then != null)
                {
                    draw(then, thenLand);
                    byte[][] old = read();
                    int apart = 0;
                    for (int n = 0; n < 3; n++)
                        for (int k = 0; k < old[n].Length; k++)
                            apart += old[n][k] != full[n][k] ? 1 : 0;
                    Judge(apart == 0, name + ": at full quality " + apart + " bytes of the picture are not those of the overlay compared with");
                }
                foreach (WetSet step in steps)
                {
                    {
                        // Standing still, and then going on, turning and rising, a dozen frames, each against the same frame worked out whole.
                        for (int n = 0; n < 9; n++)
                        {
                            put(step);
                            draw(now, nowLand);
                        }
                        byte[][] still = read();
                        Say("  " + name + " " + step.Name.PadRight(8) + "standing still: " + WetApart(full, still, wide, high));
                        // What keeps the rain off is another from one frame to the next. Within the row's own count of frames nothing may be left of what was kept.
                        {
                            _wetChanges(true);
                            for (int n = 0; n < step.Every; n++)
                            {
                                put(step);
                                draw(now, nowLand);
                            }
                            byte[][] after = read();
                            put(WetTimed[0]);
                            draw(now, nowLand);
                            byte[][] whole = read();
                            double left = WetMuch(whole, after, wide, high), usual = WetMuch(full, still, wide, high), went = WetMuch(full, whole, wide, high);
                            Judge(went > 0.2 && left <= usual + 0.1, name + " " + step.Name + ": the shelter changes (" + N(went, "0.00") + "% of the blocks by over a tenth); " + step.Every + " frames on " + N(left, "0.00") + "% are still off, and standing still "
                                + N(usual, "0.00") + "%");
                            _wetChanges(false);
                            for (int n = 0; n < step.Every; n++)
                            {
                                put(step);
                                draw(now, nowLand);
                            }
                        }
                        foreach (var way in WetWays)
                        {
                        // (Each begins from having stood still.)
                        stand(new Vector3D(0, view.Z, 0));
                        look(view.X, view.Y);
                        for (int n = 0; n < 5; n++)
                        {
                            put(step);
                            draw(now, nowLand);
                        }
                        var frames = new byte[13][][];
                        for (int n = 0; n < frames.Length; n++)
                        {
                            stand(new Vector3D(way.Across * n, 0.01 * n + view.Z, way.On * n));
                            look(view.X + way.Turns * n, view.Y + 0.1 * n);
                            put(step);
                            draw(now, nowLand);
                            frames[n] = read();
                        }
                        double worst = 0.0, flicker = 0.0, flickerFull = 0.0;
                        string said = "";
                        byte[][] before = null;
                        for (int n = 0; n < frames.Length; n++)
                        {
                            stand(new Vector3D(way.Across * n, 0.01 * n + view.Z, way.On * n));
                            look(view.X + way.Turns * n, view.Y + 0.1 * n);
                            put(WetTimed[0]);
                            draw(now, nowLand);
                            byte[][] whole = read();
                            double much = WetMuch(whole, frames[n], wide, high);
                            if (much >= worst)
                            {
                                worst = much;
                                said = WetApart(whole, frames[n], wide, high);
                                WetSave(folder, name + "-" + step.Name + "-" + way.Name, frames[n], wide, high);
                                WetSave(folder, name + "-" + step.Name + "-" + way.Name + "-full", whole, wide, high);
                            }
                            if (before != null)
                            {
                                flickerFull += WetMuch(before, whole, wide, high);
                                flicker += WetMuch(frames[n - 1], frames[n], wide, high);
                            }
                            before = whole;
                        }
                        Say("  " + name + " " + step.Name.PadRight(8) + way.Name + ", the worst of " + frames.Length + " frames: " + said + "; from one frame to the next " + N(flicker / (frames.Length - 1), "0.00") + "% changes by over a tenth, and " + N(flickerFull / (frames.Length - 1), "0.00") + "% when worked out whole");
                        Judge(worst < 0.6, name + " " + step.Name + " " + way.Name + ": no more than 0.6 % of the blocks wetter or drier than worked out whole in any frame (" + N(worst, "0.00") + "%)");
                        }
                        stand(new Vector3D(0, view.Z, 0));
                        look(view.X, view.Y);
                    }
                }
            }
            stand(Vector3D.Zero);
            look(0.0, -4.0);
        }

        // How much of a picture is not as wet as another has it, by over a tenth of all there is, in hundredths.
        private static double WetMuch(byte[][] full, byte[][] its, int wide, int high)
        {
            long blocks = 0, much = 0;
            for (int n = 0; n < wide * high; n++)
            {
                if (full[2][n * 4 + 3] == 0)
                    continue;
                blocks++;
                much += Math.Abs(its[1][n * 4 + 3] - full[1][n * 4 + 3]) > 25 ? 1 : 0;
            }
            return 100.0 * much / Math.Max(blocks, 1);
        }

        // How far a picture is from the full one: how much of it differs, and by how much in how wet it looks (its gloss) and in its colour.
        private static string WetApart(byte[][] full, byte[][] its, int wide, int high)
        {
            long blocks = 0, any = 0, much = 0, wetter = 0;
            double sum = 0.0;
            for (int n = 0; n < wide * high; n++)
            {
                if (full[2][n * 4 + 3] == 0)
                    continue;
                blocks++;
                int gloss = its[1][n * 4 + 3] - full[1][n * 4 + 3], colour = 0;
                for (int k = 0; k < 3; k++)
                    colour = Math.Max(colour, Math.Abs(its[0][n * 4 + k] - full[0][n * 4 + k]));
                any += gloss != 0 || colour != 0 ? 1 : 0;
                much += Math.Abs(gloss) > 25 || colour > 25 ? 1 : 0;
                wetter += gloss > 25 ? 1 : 0;
                sum += (double)gloss * gloss;
            }
            return N(100.0 * any / blocks, "0.00") + "% of the picture differs at all, " + N(100.0 * much / blocks, "0.00") + "% by over a tenth (" + N(100.0 * wetter / blocks, "0.00") + "% wetter); gloss " + N(Math.Sqrt(sum / blocks) / 255.0, "0.0000") + " rms";
        }

        // A plain picture of it: lit from above, and brighter the glossier it is. (32-bit BMP: nothing needed to write it.)
        private static void WetSave(string folder, string name, byte[][] made, int wide, int high)
        {
            if (string.IsNullOrEmpty(folder))
                return;
            byte[] shown = WetShown(made, wide, high);
            var file = new byte[54 + wide * high * 4];
            using (var into = new BinaryWriter(new MemoryStream(file)))
            {
                into.Write((ushort)0x4D42); into.Write(file.Length); into.Write(0); into.Write(54); into.Write(40); into.Write(wide); into.Write(-high);
                into.Write((ushort)1); into.Write((ushort)32); into.Write(0); into.Write(wide * high * 4); into.Write(0L); into.Write(0L);
            }
            System.Buffer.BlockCopy(shown, 0, file, 54, shown.Length);
            File.WriteAllBytes(Path.Combine(folder, name + ".bmp"), file);
        }

        private static byte[] WetShown(byte[][] made, int wide, int high)
        {
            var shown = new byte[wide * high * 4];
            for (int n = 0; n < wide * high; n++)
            {
                float up = made[1][n * 4 + 1] / 127.5f - 1f, side = made[1][n * 4] / 127.5f - 1f, gloss = made[1][n * 4 + 3] / 255f, ao = made[2][n * 4] / 255f;
                float light = made[2][n * 4 + 3] == 0 ? 0f : (0.55f + 0.3f * up + 0.15f * side) * ao, shine = made[2][n * 4 + 3] == 0 ? 0.7f : gloss * gloss * (0.25f + 0.2f * up) * ao;
                for (int k = 0; k < 3; k++)
                    shown[n * 4 + 2 - k] = (byte)MathHelper.Clamp(255f * (float)Math.Sqrt(Math.Max(made[0][n * 4 + k] / 255f * light + shine, 0f)), 0f, 255f);
            }
            return shown;
        }
    }
}
