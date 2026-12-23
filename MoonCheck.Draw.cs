using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Pictures of the shadows by moonlight without the game (tools\moon-check.ps1 -What draw:<folder>[;card]). The scene is made up: hills, a ship of blocks,
    // a man, trees and a stone. Everything that makes the shadow is the real thing: the game's own code lays out its six maps towards the moon, the scene is
    // drawn into them as it asks, and MoonShadow.Worked draws the shadow from them, or by its walk. Only the light laid on is the check's own, and plain.
    internal static unsafe partial class MoonCheck
    {
        private struct Corner
        {
            public Vector3 At, Out, Colour;
        }

        private static readonly List<Corner> Corners = new List<Corner>();

        private static void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 colour)
        {
            Vector3 n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            foreach (Vector3 at in new[] { a, b, c, a, c, d })
                Corners.Add(new Corner { At = at, Out = n, Colour = colour });
        }

        private static void Box(Matrix at, Vector3 half, Vector3 colour)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                for (float side = -1f; side < 2f; side += 2f)
                {
                    Vector3 o = Vector3.Zero, u = Vector3.Zero, v = Vector3.Zero;
                    o.SetDim(axis, side * half.GetDim(axis));
                    u.SetDim((axis + 1) % 3, half.GetDim((axis + 1) % 3));
                    v.SetDim((axis + 2) % 3, side * half.GetDim((axis + 2) % 3));
                    Face(Vector3.Transform(o - u - v, at), Vector3.Transform(o + u - v, at), Vector3.Transform(o + u + v, at), Vector3.Transform(o - u + v, at), colour);
                }
            }
        }

        private static float High(float x, float z)
        {
            float far = Math.Min((float)Math.Sqrt(x * x + z * z) / 120f, 1f);
            float one = (x + 420f) / 260f, two = (z + 900f) / 330f, three = (x - 700f) / 420f, four = (z + 1500f) / 380f;
            return 190f * (float)Math.Exp(-one * one - two * two) + 260f * (float)Math.Exp(-three * three - four * four)
                + far * (1.6f * (float)Math.Sin(x * 0.031) * (float)Math.Cos(z * 0.027) + 5f * (float)Math.Sin(x * 0.006 + 1.0) * (float)Math.Sin(z * 0.0071))
                + 0.04f * (float)Math.Sin(x * 1.3) * (float)Math.Sin(z * 1.1);
        }

        private static void Tree(Random any, float x, float z, float tall)
        {
            float y = High(x, z);
            Box(Matrix.CreateTranslation(x, y + tall * 0.45f, z), new Vector3(0.018f * tall, tall * 0.45f, 0.018f * tall), new Vector3(0.20f, 0.14f, 0.10f));
            for (int n = 0; n < 420; n++)
            {
                float up = (float)any.NextDouble(), round = (float)(any.NextDouble() * Math.PI * 2.0), outwards = tall * 0.27f * (1f - up) * (float)Math.Sqrt(any.NextDouble());
                var at = new Vector3(x + outwards * (float)Math.Cos(round), y + tall * (0.2f + 0.8f * up), z + outwards * (float)Math.Sin(round));
                Vector3 a = AnyWay(any) * tall * 0.028f, b = Vector3.Normalize(Vector3.Cross(a, AnyWay(any))) * tall * 0.02f;
                Face(at - a - b, at + a - b, at + a + b, at - a + b, new Vector3(0.13f, 0.24f, 0.10f));
            }
        }

        private static readonly Vector3I ShipDims = new Vector3I(13, 6, 7);
        private static readonly MatrixD ShipAt = MatrixD.CreateRotationY(0.45) * MatrixD.CreateTranslation(-13.0, 4.3, -44.0);    // (the middle of its first cell)

        private static bool ShipHas(int x, int y, int z)
        {
            bool body = y <= 1 && z >= 2 && z <= 4 && x >= 1 && x <= 11, wing = y == 0 && x >= 4 && x <= 6, tower = x >= 2 && x <= 3 && z == 3 && y <= 4, arch = z == 3 && (x == 9 && y <= 4 || y == 4 && x >= 3 && x <= 9);
            return body || wing || tower || arch;
        }

        // The ground: a net of squares, fine near the camera and wide far off.
        private static void Land()
        {
            const int side = 260;
            var line = new float[side + 1];
            for (int n = 0; n <= side; n++)
            {
                float s = n * 2f / side - 1f;
                line[n] = 4200f * s * s * s + 60f * s;
            }

            var net = new Corner[side + 1, side + 1];
            for (int j = 0; j <= side; j++)
            {
                for (int i = 0; i <= side; i++)
                {
                    float x = line[i], z = line[j];
                    var n = Vector3.Normalize(new Vector3(High(x - 0.5f, z) - High(x + 0.5f, z), 1f, High(x, z - 0.5f) - High(x, z + 0.5f)));
                    net[i, j] = new Corner { At = new Vector3(x, High(x, z), z), Out = n, Colour = new Vector3(0.36f, 0.34f, 0.31f) * (0.92f + 0.08f * (float)Math.Sin(x * 0.7 + z * 0.4)) };
                }
            }

            for (int j = 0; j < side; j++)
                for (int i = 0; i < side; i++)
                    Corners.AddRange(new[] { net[i, j], net[i + 1, j], net[i + 1, j + 1], net[i, j], net[i + 1, j + 1], net[i, j + 1] });
        }

        private static FallShadow.State Scenery()
        {
            Corners.Clear();
            var any = new Random(7);
            Land();

            // The ship, and the same blocks as the plugin knows them.
            var blocks = new FallShadow.Blocks { Cells = new ulong[2 * ShipDims.X * ShipDims.Y * ShipDims.Z], X = ShipDims.X, Y = ShipDims.Y, Z = ShipDims.Z };
            for (int z = 0; z < ShipDims.Z; z++)
            {
                for (int y = 0; y < ShipDims.Y; y++)
                {
                    for (int x = 0; x < ShipDims.X; x++)
                    {
                        if (!ShipHas(x, y, z))
                            continue;
                        for (int part = 0; part < 64; part++)
                            BlockCover.Put(blocks.Cells, x + ShipDims.X * (y + ShipDims.Y * z), part, 3);
                        Vector3 paint = y == 1 ? new Vector3(0.45f, 0.20f, 0.14f) : new Vector3(0.40f, 0.42f, 0.45f) * (0.9f + 0.2f * (float)any.NextDouble());
                        Box((Matrix)(MatrixD.CreateTranslation(x * 2.5, y * 2.5, z * 2.5) * ShipAt), new Vector3(1.25f), paint);
                    }
                }
            }

            foreach (int x in new[] { 2, 10 })
                foreach (int z in new[] { 2, 4 })
                    Box((Matrix)(MatrixD.CreateTranslation(x * 2.5, -2.7, z * 2.5) * ShipAt), new Vector3(0.18f, 1.6f, 0.18f), new Vector3(0.25f, 0.25f, 0.27f));

            // A man, a stone, and trees.
            Matrix man = Matrix.CreateRotationY(0.5f) * Matrix.CreateTranslation(-2.6f, High(-2.6f, -9f), -9f);
            var suit = new Vector3(0.62f, 0.50f, 0.22f);
            foreach (float s in new[] { -1f, 1f })
            {
                Box(Matrix.CreateTranslation(0.12f * s, 0.42f, 0f) * man, new Vector3(0.09f, 0.42f, 0.11f), suit * 0.7f);
                Box(Matrix.CreateTranslation(0.33f * s, 1.12f, 0f) * man, new Vector3(0.07f, 0.34f, 0.08f), suit);
            }

            Box(Matrix.CreateTranslation(0f, 1.14f, 0f) * man, new Vector3(0.24f, 0.32f, 0.15f), suit);
            Box(Matrix.CreateTranslation(0f, 1.66f, 0f) * man, new Vector3(0.13f, 0.15f, 0.14f), new Vector3(0.6f, 0.6f, 0.62f));
            Box(Matrix.CreateFromYawPitchRoll(0.6f, 0.5f, 0.3f) * Matrix.CreateTranslation(0.4f, 0.25f, -7.2f), new Vector3(0.45f, 0.35f, 0.55f), new Vector3(0.33f, 0.32f, 0.31f));
            Tree(any, 6.5f, -17f, 9f);
            Tree(any, 11f, -25f, 12f);
            for (int n = 0; n < 26; n++)
                Tree(any, -260f + 460f * (float)any.NextDouble(), -130f - 260f * (float)any.NextDouble(), 10f + 8f * (float)any.NextDouble());

            var state = new FallShadow.State { Blocks = blocks, Count = 1 };
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = new Vector3(0f, -8f, 0f);
            state.Grids[0] = new FallShadow.Grid { Id = 9, WorldInv = MatrixD.Invert(ShipAt), Size = 2.5, Dims = ShipDims };
            return state;
        }

        private const string SceneText = @"
cbuffer Seen : register(b0) { row_major matrix turn; float4 lens, right, up, back, moon, colour, sky, size; float4 from; };
struct In { float3 at : AT; float3 normal : OUTWARDS; float3 colour : COLOUR; };
struct V { float4 pos : SV_Position; float3 normal : N; float3 colour : C; };
V VSScene(In i) { V o; o.pos = mul(float4(i.at - from.xyz, 1), turn); o.normal = i.normal; o.colour = i.colour; return o; }
struct G { float4 colour : SV_Target0; float4 normal : SV_Target1; };
G PSScene(V i) { G o; o.colour = float4(i.colour, 1); o.normal = float4(normalize(i.normal), 1); return o; }
Texture2D<float4> Colour : register(t0);
Texture2D<float4> Normal : register(t1);
Texture2D<float> Depth : register(t2);
Texture2D<float> Shade : register(t3);
struct F { float4 pos : SV_Position; float2 uv : T; };
F VSFull(uint id : SV_VertexID) { F o; o.uv = float2((id << 1) & 2, id & 2); o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1); return o; }
float4 PSLight(F i) : SV_Target
{
    int3 at = int3(i.pos.xy, 0);
    float3 dir = normalize(right.xyz * ((i.uv.x * 2 - 1) * lens.x) + up.xyz * ((1 - i.uv.y * 2) * lens.y) - back.xyz), c;
    if (Depth.Load(at) <= 0)
    {
        c = sky.rgb * lerp(1.5, 0.5, saturate(dir.y * 2));
        float off = acos(clamp(dot(dir, moon.xyz), -1, 1)) / moon.w;
        c = lerp(c, colour.rgb, smoothstep(1.02, 0.98, off));
    }
    else
    {
        float3 n = normalize(Normal.Load(at).xyz);
        float shade = size.z > 0.5 ? Shade.Load(at) : 1.0;
        c = Colour.Load(at).rgb * (colour.rgb * saturate(dot(n, moon.xyz)) * shade + sky.rgb * (0.6 + 0.4 * n.y));
    }
    return float4(pow(saturate(c), 1 / 2.2), 1);
}
";

        private struct Seen
        {
            public Matrix Turn;
            public Vector4 Lens, Right, Up, Back, Moon, Colour, Sky, Size, From;
        }

        private static VertexShader _vsScene, _vsFull;
        private static PixelShader _psScene, _psLight;
        private static InputLayout _layout;
        private static Buffer _vertices;
        private static int _count;

        private static void Draw(string what)
        {
            bool card = what.EndsWith(";card");
            string folder = card ? what.Substring(0, what.Length - 5) : what;
            Directory.CreateDirectory(folder);
            Open(out Harmony harmony, out Harmony quiet);

            OwnersShadows();
            FallShadow.State grid = Scenery();
            _count = Corners.Count;
            _said.Add("  " + _count / 3 + " triangles in the scene");
            using (var device = new Device(card ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None, FeatureLevel.Level_11_0))
            {
                DeviceContext context = device.ImmediateContext;
                var body = new PlanetFacts { Centre = new Vector3D(0, -60800, 0), Radius = 60000f, MinRadius = 59400f, MaxRadius = 67200f };
                typeof(Planets).GetField("_now", All).SetValue(null, new PlanetFrame { Sky = body, Ground = body, OnSkyPlanet = true, GroundKnown = true, LowGround = 60500f });
                MoonShadow.TestInUse = 1f;
                Shaders(device);
                _vertices = Buffer.Create(device, BindFlags.VertexBuffer, Corners.ToArray());

                Vector3 small = Vector3.Normalize(new Vector3(-0.72f, 0.46f, -0.50f)), low = Vector3.Normalize(new Vector3(-0.80f, 0.20f, -0.45f)), broadWay = Vector3.Normalize(new Vector3(-0.62f, 0.50f, -0.62f));
                var views = new[]
                {
                    new { Name = "near", Eye = new Vector3(-1.5f, 1.75f, -3.2f), To = new Vector3(0.12f, -0.16f, -1f), Open = 1.15f, Way = small },
                    new { Name = "ship", Eye = new Vector3(14f, 13f, -6f), To = new Vector3(-0.45f, -0.30f, -1f), Open = 1.1f, Way = small },
                    new { Name = "hill", Eye = new Vector3(60f, 120f, 120f), To = new Vector3(-0.12f, -0.17f, -1f), Open = 1.0f, Way = low },
                };
                foreach (int wide in card ? new[] { 1280, 2560 } : new[] { 1280 })
                {
                    foreach (var view in views)
                    {
                        foreach (string how in new[] { "none", "walk", "maps", "wide" })
                        {
                            bool broad = how == "wide", maps = how == "maps" || broad, timed = wide > 1280;
                            if (timed && how == "none")
                                continue;
                            Vector3 moon = broad ? broadWay : view.Way;
                            float half = broad ? 0.12f : 0.012f, tan = (float)Math.Tan(view.Open * 0.5);
                            Matrix viewAt0 = Matrix.CreateLookAt(Vector3.Zero, view.To, Vector3.Up);
                            // (The game's own kind of depth: 1 at the near plane, falling to 0 at no end.)
                            var projection = new Matrix(1f / tan, 0, 0, 0, 0, 16f / 9f / tan, 0, 0, 0, 0, 0, -1f, 0, 0, 0.05f, 0);
                            Look(view.Eye, viewAt0, Matrix.CreatePerspectiveFieldOfView(2f * (float)Math.Atan(tan * 9f / 16f), 16f / 9f, 0.05f, 20000f));
                            SunIs(Vector3.Normalize(new Vector3(0.2f, 1f, 0.1f)));
                            MoonLight.Direction = moon;
                            MoonLight.HalfWidth = half;
                            MoonLight.Share = maps ? 1f : 0f;
                            Frame(40);
                            MoonShadow.Asked asked = At(60500, 67200, (Vector3D)view.Eye - body.Centre, Vector3.Normalize(new Vector3(-0.2f, -1f, -0.1f)), moon);
                            asked.HalfWidth = half;
                            MoonShadow.TestPut(new MoonShadow.State { Holds = maps, Known = true, Way = moon, Frames = 100, Maps = maps ? 1f : 0f, Shown = 1f }, asked);
                            grid.Camera = grid.CameraThen = view.Eye;
                            FallShadow.Send(device, context, grid);
                            var seen = new Seen
                            {
                                Turn = viewAt0 * projection, Lens = new Vector4(1f / projection.M11, 1f / projection.M22, projection.M33, projection.M43),
                                Right = new Vector4(viewAt0.M11, viewAt0.M21, viewAt0.M31, 0f), Up = new Vector4(viewAt0.M12, viewAt0.M22, viewAt0.M32, 0f), Back = new Vector4(viewAt0.M13, viewAt0.M23, viewAt0.M33, 0f),
                                Moon = new Vector4(moon, half), Colour = new Vector4(broad ? new Vector3(1.0f, 0.62f, 0.34f) : new Vector3(0.80f, 0.82f, 0.88f), 1f), Sky = new Vector4(0.030f, 0.040f, 0.062f, 1f),
                                Size = new Vector4(wide, wide * 9 / 16, how == "none" ? 0f : 1f, 0f), From = new Vector4(view.Eye, 0f),
                            };
                            One(device, context, seen, viewAt0, projection, maps, timed ? null : Path.Combine(folder, view.Name + "-" + how + ".rgba"), view.Name + ", " + how);
                        }
                    }
                }
            }

            Judge(true, "drawn");
        }

        private static void OwnersShadows()
        {
            // The owner's shadow settings: high, with maps of 2048 on a side.
            Type render = AccessTools.TypeByName("VRageRender.MyRender11");
            object settings = render.GetField("Settings", All).GetValue(null);
            var userField = settings.GetType().GetField("User", All);
            object user = userField.GetValue(settings);
            foreach (string name in new[] { "ShadowQuality", "ShadowMemoryQuality" })
            {
                var field = user.GetType().GetField(name, All);
                field.SetValue(user, Enum.Parse(field.FieldType, "HIGH"));
            }

            userField.SetValue(settings, user);
            render.GetField("Settings", All).SetValue(null, settings);
        }

        private static void Shaders(Device device)
        {
            using (ShaderBin.Built a = ShaderBin.Compile(SceneText, "VSScene", "vs_5_0"))
            using (ShaderBin.Built b = ShaderBin.Compile(SceneText, "PSScene", "ps_5_0"))
            using (ShaderBin.Built c = ShaderBin.Compile(SceneText, "VSFull", "vs_5_0"))
            using (ShaderBin.Built d = ShaderBin.Compile(SceneText, "PSLight", "ps_5_0"))
            {
                _vsScene = new VertexShader(device, a.Bytecode);
                _psScene = new PixelShader(device, b.Bytecode);
                _vsFull = new VertexShader(device, c.Bytecode);
                _psLight = new PixelShader(device, d.Bytecode);
                _layout = new InputLayout(device, a.Bytecode, new[] { new InputElement("AT", 0, Format.R32G32B32_Float, 0, 0), new InputElement("OUTWARDS", 0, Format.R32G32B32_Float, 12, 0), new InputElement("COLOUR", 0, Format.R32G32B32_Float, 24, 0) });
            }
        }

        private static Texture2D Made(Device device, int wide, int tall, Format format, BindFlags binds, int count = 1)
        {
            return new Texture2D(device, new Texture2DDescription { Width = wide, Height = tall, ArraySize = count, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = binds });
        }

        private static void One(Device device, DeviceContext context, Seen seen, Matrix viewAt0, Matrix projection, bool mapped, string file, string name)
        {
            const int side = 2048;
            const BindFlags both = BindFlags.RenderTarget | BindFlags.ShaderResource, depths = BindFlags.DepthStencil | BindFlags.ShaderResource;
            int wide = (int)seen.Size.X, tall = (int)seen.Size.Y;
            var let = new List<IDisposable>();
            T Keep<T>(T one) where T : IDisposable
            {
                let.Add(one);
                return one;
            }

            try
            {
                Texture2D colours = Keep(Made(device, wide, tall, Format.R8G8B8A8_UNorm_SRgb, both)), normals = Keep(Made(device, wide, tall, Format.R16G16B16A16_Float, both)), deep = Keep(Made(device, wide, tall, Format.R32_Typeless, depths));
                Texture2D lit = Keep(Made(device, wide, tall, Format.R8G8B8A8_UNorm, BindFlags.RenderTarget)), suns = Keep(Made(device, wide, tall, Format.R8_UNorm, both)), shadows = Keep(Made(device, side, side, Format.R32_Typeless, depths, 6));
                RenderTargetView coloursTarget = Keep(new RenderTargetView(device, colours)), normalsTarget = Keep(new RenderTargetView(device, normals)), litTarget = Keep(new RenderTargetView(device, lit)), sunsTarget = Keep(new RenderTargetView(device, suns));
                ShaderResourceView coloursView = Keep(new ShaderResourceView(device, colours)), normalsView = Keep(new ShaderResourceView(device, normals));
                DepthStencilView deepTarget = Keep(new DepthStencilView(device, deep, new DepthStencilViewDescription { Format = Format.D32_Float, Dimension = DepthStencilViewDimension.Texture2D }));
                ShaderResourceView deepView = Keep(new ShaderResourceView(device, deep, new ShaderResourceViewDescription { Format = Format.R32_Float, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = { MipLevels = 1 } }));
                ShaderResourceView shadowsView = Keep(new ShaderResourceView(device, shadows, new ShaderResourceViewDescription { Format = Format.R32_Float, Dimension = ShaderResourceViewDimension.Texture2DArray, Texture2DArray = { MipLevels = 1, ArraySize = 6 } }));
                Buffer constants = Keep(new Buffer(device, sizeof(Seen), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                var raster = RasterizerStateDescription.Default();
                raster.CullMode = CullMode.None;
                raster.IsDepthClipEnabled = false;
                RasterizerState rasters = Keep(new RasterizerState(device, raster));
                var order = DepthStencilStateDescription.Default();
                order.DepthComparison = Comparison.Greater;
                DepthStencilState nearest = Keep(new DepthStencilState(device, order));
                order.DepthComparison = Comparison.Less;
                DepthStencilState first = Keep(new DepthStencilState(device, order));
                order.IsDepthEnabled = false;
                DepthStencilState none = Keep(new DepthStencilState(device, order));

                context.ClearState();
                context.Rasterizer.State = rasters;
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.InputAssembler.InputLayout = _layout;
                context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_vertices, sizeof(Corner), 0));
                context.VertexShader.Set(_vsScene);
                context.VertexShader.SetConstantBuffer(0, constants);

                // The six maps, as the game's code has just laid them out.
                var states = (Array)_states.GetValue(_cascades);
                var csm = new float[300];
                var splits = (float[])_cascades.GetType().GetField("m_shadowCascadeSplitDepths", All).GetValue(_cascades);
                MatrixD toPicture = MatrixD.CreateScale(0.5, -0.5, 1.0) * MatrixD.CreateTranslation(0.5, 0.5, 0.0);
                for (int n = 0; n < 6; n++)
                {
                    object state = states.GetValue(n), info = state.GetType().GetField("Info", All).GetValue(state);
                    var turn = (MatrixD)info.GetType().GetField("LocalToProjection", All).GetValue(info);
                    Seen from = seen;
                    from.Turn = (Matrix)turn;
                    context.UpdateSubresource(ref from, constants);
                    var slicing = new DepthStencilViewDescription { Format = Format.D32_Float, Dimension = DepthStencilViewDimension.Texture2DArray, Texture2DArray = { ArraySize = 1, FirstArraySlice = n } };
                    using (var slice = new DepthStencilView(device, shadows, slicing))
                    {
                        context.ClearDepthStencilView(slice, DepthStencilClearFlags.Depth, 1f, 0);
                        if (mapped)
                        {
                            context.OutputMerger.SetDepthStencilState(first);
                            context.OutputMerger.SetRenderTargets(slice, (RenderTargetView)null);
                            context.Rasterizer.SetViewport(0, 0, side, side);
                            context.PixelShader.Set(null);
                            context.Draw(_count, 0);
                        }
                    }

                    Matrix row = Matrix.Transpose((Matrix)(turn * toPicture));
                    for (int k = 0; k < 16; k++)
                        csm[n * 16 + k] = ((float*)&row)[k];
                }

                for (int n = 0; n < 8; n++)
                    csm[256 + n] = n < splits.Length ? splits[n] : 1e20f;
                csm[296] = 1f / side;
                int cascades = 6;
                uint valid = (uint)_valid.GetValue(_cascades);
                csm[298] = *(float*)&cascades;
                csm[299] = *(float*)&valid;
                Buffer csmBuffer = Keep(new Buffer(device, 1200, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                context.UpdateSubresource(csm, csmBuffer);

                // What the camera sees.
                context.UpdateSubresource(ref seen, constants);
                context.ClearDepthStencilView(deepTarget, DepthStencilClearFlags.Depth, 0f, 0);
                context.OutputMerger.SetDepthStencilState(nearest);
                context.OutputMerger.SetRenderTargets(deepTarget, coloursTarget, normalsTarget);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                context.PixelShader.Set(_psScene);
                context.Draw(_count, 0);
                context.OutputMerger.SetRenderTargets((DepthStencilView)null, (RenderTargetView)null);

                ShaderResourceView shade = null;
                if (seen.Size.Z > 0.5f)
                {
                    Func<ShaderResourceView> work = () => MoonShadow.Worked(device, context, sunsTarget, deepView, mapped ? shadowsView : null, mapped ? csmBuffer : null, viewAt0, projection);
                    for (int n = 0; n < 600 && (shade = work()) == null; n++)
                        System.Threading.Thread.Sleep(50);
                    if (shade == null)
                        throw new InvalidOperationException("no picture of the moon's shade came");
                    if (file == null)
                        _said.Add("  card time, " + name + ", " + wide + " by " + tall + ": " + Time(device, context, () => work()));
                }

                if (file == null)
                    return;
                context.ClearState();
                context.Rasterizer.State = rasters;
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                context.OutputMerger.SetDepthStencilState(none);
                context.OutputMerger.SetRenderTargets(litTarget);
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.VertexShader.Set(_vsFull);
                context.PixelShader.Set(_psLight);
                context.PixelShader.SetConstantBuffer(0, constants);
                context.PixelShader.SetShaderResources(0, coloursView, normalsView, deepView, shade);
                context.Draw(3, 0);
                context.ClearState();

                Texture2DDescription read = lit.Description;
                read.BindFlags = BindFlags.None;
                read.Usage = ResourceUsage.Staging;
                read.CpuAccessFlags = CpuAccessFlags.Read;
                Texture2D back = Keep(new Texture2D(device, read));
                context.CopyResource(lit, back);
                SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var bytes = new byte[wide * tall * 4];
                for (int y = 0; y < tall; y++)
                    System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, bytes, y * wide * 4, wide * 4);
                context.UnmapSubresource(back, 0);
                File.WriteAllBytes(file, bytes);
                _said.Add("  drawn: " + name);
            }
            finally
            {
                context.ClearState();
                for (int n = let.Count - 1; n >= 0; n--)
                    let[n].Dispose();
            }
        }

        internal static string Time(Device device, DeviceContext context, Action work)
        {
            var took = new List<double>();
            for (int n = 0; n < 24; n++)
            {
                using (var whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                using (var from = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
                using (var to = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
                {
                    context.Begin(whole);
                    context.End(from);
                    work();
                    context.End(to);
                    context.End(whole);
                    QueryDataTimestampDisjoint rate;
                    while (!context.GetData(whole, out rate))
                        System.Threading.Thread.Sleep(0);
                    long a = 0, b = 0;
                    while (!context.GetData(from, out a) || !context.GetData(to, out b))
                        System.Threading.Thread.Sleep(0);
                    if (!rate.Disjoint)
                        took.Add((b - a) * 1000.0 / rate.Frequency);
                }
            }

            took.Sort();
            return took.Count > 0 ? N(took[took.Count / 2], "0.000") + " ms" : "no reading";
        }
    }
}
