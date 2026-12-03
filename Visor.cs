using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Game.Entity;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Rain on the helmet visor, in first person.
    ///
    /// The game draws no visor in first person: it switches the helmet's glass and the head off
    /// (the character definition's MaterialsDisabledIn1st), so there is nothing to put water on.
    /// This supplies one: a dome around the eye, every direction of view passing through one spot
    /// on it. It has its own small body of simulated water (DropSim.Visor), worked by the same
    /// rules as the water on windows, with gravity and the air past the player turned into the
    /// view's own frame, so drops run down the visor whichever way the player looks and are
    /// blown across it when they move.
    ///
    /// It is drawn over the finished picture of the world, before the game works out exposure and
    /// bloom, as one pass over the whole view: where there is water, the world is shown through
    /// it bent, as through a lens; where there is mist or frost, blurred or broken up.
    ///
    /// Nothing of the game's is changed: no model, no material, no texture.
    /// </summary>
    internal static unsafe class Visor
    {
        /// <summary>The dome's radius, in the simulation's metres. Sets how large drops are seen and how many are in view: at 0.3 a 3 mm drop is a little over half a degree across.</summary>
        public const float Radius = 0.3f;

        /// <summary>A visor is small and curved and sheds much of what hits it: this share of the rain rate lands on it.</summary>
        private const float RateShare = 0.35f;

        // ---- game thread: is there a visor, is it in the rain, how is the player moving -------------------------------

        private static volatile bool _wanted;       // there is a character out in rain: keep the visor's water going
        private static volatile bool _shown;        // and the visor is down in first person: draw it
        private static volatile float _open = 1f;       // 1 = rain can reach the visor, 0 = something is in its way
        private static Vector3 _velocity;
        private static int _tick;
        private static readonly List<MyPhysics.HitInfo> Hits = new List<MyPhysics.HitInfo>();

        /// <summary>For the menu.</summary>
        public static string Status = "Visor: off.";

        public static void UpdateGame()
        {
            try
            {
                MySession session = MySession.Static;
                var camera = MySector.MainCamera;
                MyCharacter character = session?.LocalCharacter;
                if (!WeatherState.RainVisor || camera == null || character == null || WeatherState.Type != WeatherState.TypeRain)
                {
                    _wanted = false;
                    _shown = false;
                    Status = WeatherState.RainVisor ? "Visor: no rain, or no character." : "Visor: off.";
                    return;
                }

                bool helmet = character.OxygenComponent != null && character.OxygenComponent.HelmetEnabled;
                var controller = session.CameraController;
                bool firstPerson = controller is MyEntity && controller.IsInFirstPersonView;
                // The water is kept going whether or not the visor is in view, so lowering it (or coming
                // back from third person) shows it as wet as it would be, not starting dry.
                _wanted = true;
                _shown = helmet && firstPerson;

                MyEntity carried = (session.ControlledEntity?.Entity as MyEntity)?.GetTopMostParent() ?? character;
                _velocity = carried.Physics != null ? carried.Physics.LinearVelocity : Vector3.Zero;

                // Can the rain reach the visor? Look back along the way the rain is coming, a few times
                // a second. Anything solid within 40 m (a roof, the canopy of the cockpit the player is
                // seated in, a cave) keeps it off.
                if (++_tick % 12 == 0)
                {
                    Vector3 fall = WeatherState.Air - WeatherState.Up * Math.Max(WeatherState.FallSpeedNow, 0.5f);
                    Vector3D from = camera.Position + (Vector3D)WeatherState.Up * 0.2;
                    Vector3D to = from - Vector3D.Normalize((Vector3D)fall) * 40.0;
                    Hits.Clear();
                    MyPhysics.CastRay(from, to, Hits, 0);
                    bool blocked = false;
                    foreach (MyPhysics.HitInfo hit in Hits)
                    {
                        if (!(hit.HkHitInfo.GetHitEntity() is MyCharacter))
                        {
                            blocked = true;
                            break;
                        }
                    }

                    _open = blocked ? 0f : 1f;
                }

Status = !helmet ? "Visor: helmet is open; " + DropSim.Visor.DropCount + " drops kept." : !firstPerson ? "Visor: not in first person; " + DropSim.Visor.DropCount + " drops kept." : _open < 0.5f ? "Visor: down, under cover; " + DropSim.Visor.DropCount + " drops."
                    : "Visor: down, in the rain; " + DropSim.Visor.DropCount + " drops, " + DropSim.Visor.MovingCount + " moving.";
            }
            catch (Exception ex)
            {
                _wanted = false;
                Status = "Visor: stopped (" + ex.Message + ").";
            }
        }

        // ---- render thread: the water ---------------------------------------------------------------------------------

        private static Func<Matrix> _view, _projection;
        private static Scene.SurfaceMap[] _dome;
        private static long _generation = 1000;
        private static bool _running, _draw;
        private static float _exposure, _mist, _frost;
        private static Vector3 _easedAir;
        private static bool _failed;

        /// <summary>Once a frame, before anything is drawn. `level` is how hard it is raining (eased), `frost` how much frost has built up.</summary>
        public static void Step(Device device, float seconds, float level, float frost)
        {
            _draw = false;
            if (_failed || device == null || _view == null)
                return;

            try
            {
                if (!_wanted)
                {
                    // No rain or no character any more: next time it starts dry.
                    if (_running)
                    {
                        _running = false;
                        _generation++;
                        _exposure = 0f;
                    }

                    return;
                }

                _running = true;
                _exposure += MathHelper.Clamp(_open - _exposure, -seconds / 0.4f, seconds / 0.4f);

                Matrix view = _view();
                Vector3 up = Vector3.TransformNormal(WeatherState.Up, view);
                Vector3 air = Vector3.TransformNormal((WeatherState.Air - _velocity) * WeatherState.AirScale, view);
                _easedAir += (air - _easedAir) * Math.Min(1f, seconds / 0.25f);

                if (_dome == null)
                    _dome = new[] { BuildDome() };
                _dome[0].Grid = _generation;

                float strength = MathHelper.Clamp(WeatherState.RainVisorAmount, 0f, 5f);
                float rain = level * _exposure * Math.Min(strength, 1f);
                var input = new DropSim.Inputs
                {
                    Grid = _generation,
                    Camera = Vector3.Zero,
                    Up = up,
                    Air = _easedAir,
                    Seconds = seconds,
                    Level = rain,
                    Amount = WeatherState.RainDropAmountNow * RateShare * strength,
                    Size = WeatherState.RainDropSize,
                    Wander = WeatherState.RainWander,
                    Vary = WeatherState.RainVary,
                    Spread = WeatherState.RainSpread,
                    SmallGrip = WeatherState.RainSmallGrip,
                    Jag = WeatherState.RainJag,
                    Surfaces = _dome,
                    WipeSeconds = WeatherState.RainFrostSeconds,
                    Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
                };

                _mist = MathHelper.Clamp(WeatherState.RainMist, 0f, 1f) * MathHelper.Clamp(rain * 3f, 0f, 1f) * (0.6f + 0.4f * MathHelper.Clamp(rain, 0f, 1f));
                _frost = MathHelper.Clamp(WeatherState.RainFrost * frost, 0f, 1f) * _exposure * Math.Min(strength, 1f);
                _draw = DropSim.Step(DropSim.Visor, device, ref input) && _shown && (DropSim.Visor.DropCount > 0 || _mist > 0.003f || _frost > 0.003f);
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Visor rain stopped: " + ex);
            }
        }

        // Which way the dome faces at each spot of its map. The map is the dome seen straight on
        // (x to the right, y up, the eye at the middle); the dome curves away from the eye towards
        // its rim. The simulation runs each drop along the part of gravity and of the wind that
        // lies in the surface there, so drops run down around the curve.
        private static Scene.SurfaceMap BuildDome()
        {
            const int n = 128;
            float period = DropSim.Visor.Period;
            float cell = period / n;
            var normals = new Vector3[n * n];
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float x = (i + 0.5f) * cell, y = (j + 0.5f) * cell;
                if (x > period * 0.5f) x -= period;
                if (y > period * 0.5f) y -= period;
                float rr = x * x + y * y;
                float limit = Radius * Radius * 0.92f;
                if (rr > limit)
                {
                    float shrink = (float)Math.Sqrt(limit / rr);
                    x *= shrink;
                    y *= shrink;
                    rr = limit;
                }

                normals[i + j * n] = Vector3.Normalize(new Vector3(x, y, -(float)Math.Sqrt(Radius * Radius - rr)));
            }

            return new Scene.SurfaceMap { Grid = 0, N = n, Cell = cell, Normals = new[] { null, null, normals } };
        }

        // ---- render thread: the picture -------------------------------------------------------------------------------

        private const string ShaderSource = @"
cbuffer Visor : register(b0)
{
    float4 lens;    // xy = tangent of half the field of view across and up, z = dome radius, w = metres the map repeats over
    float4 look;    // x = one map pixel in map coordinates, y = metres per map pixel, z = how far water bends the view, w = mist
    float4 more;    // x = frost, y = which slice of the maps
};

Texture2D<float4> Scene : register(t0);
Texture2DArray<float4> Water : register(t1);
SamplerState Clamped : register(s0);
SamplerState Wrapped : register(s1);

struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VOut VS(uint id : SV_VertexID)
{
    VOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

float Noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
}

float4 PS(VOut i) : SV_Target
{
    // Where this pixel's line of sight passes through the dome, on the dome's map.
    float3 dir = normalize(float3((i.uv.x * 2.0 - 1.0) * lens.x, (1.0 - i.uv.y * 2.0) * lens.y, -1.0));
    float2 p = dir.xy * lens.z;
    float2 uv = p / lens.w;

    float4 here = Water.SampleLevel(Wrapped, float3(uv, more.y), 0);
    float4 alongU = Water.SampleLevel(Wrapped, float3(uv + float2(look.x, 0), more.y), 0);
    float4 alongV = Water.SampleLevel(Wrapped, float3(uv + float2(0, look.x), more.y), 0);

    // Red is the moving drops, alpha the sitting ones, blue the trails, green where a drop has lately wiped.
    float grip = lerp(0.03, 0.14, Noise(p * 450.0));
    float fromDrops = smoothstep(0.02, 0.07, max(here.r, here.a));
    float fromTrail = smoothstep(grip, grip + 0.05, here.b);
    float water = max(fromDrops, fromTrail);

    float height = max(max(here.r, here.b), here.a);
    float2 rise = float2(max(max(alongU.r, alongU.b), alongU.a) - height, max(max(alongV.r, alongV.b), alongV.a) - height) / look.y;

    float clear = 1.0 - max(here.g, water);
    float mist = look.w * clear;
    float frost = more.x * clear;
    float cover = saturate(max(water, max(mist, frost * 0.7)));
    clip(cover - 0.004);

    // A drop is a small lens: the world is seen through it from a little to one side, further the
    // steeper its surface. Frost breaks the view up finely.
    float2 bend = float2(rise.x * lens.y / lens.x, -rise.y) * (0.00006 * look.z * water);
    bend += (float2(Noise(p * 2600.0), Noise(p * 2600.0 + 37.0)) - 0.5) * (0.006 * frost * look.z);
    float size = length(bend);
    bend *= min(1.0, 0.45 / max(size, 1e-5));

    float3 color = Scene.SampleLevel(Clamped, i.uv + bend, 0).rgb;
    color *= lerp(1.0, 0.82, saturate(length(rise) * 0.0012) * water);

    // Mist: the world blurred and a little dimmed.
    [branch]
    if (mist > 0.01)
    {
        float2 ring = float2(0.006 * lens.y / lens.x, 0.006) * (0.4 + 0.6 * mist);
        float3 soft = color;
        for (int k = 0; k < 6; k++)
        {
            float a = k * 1.0472 + 0.3;
            soft += Scene.SampleLevel(Clamped, i.uv + bend + float2(cos(a), sin(a)) * ring, 0).rgb;
        }

        color = lerp(color, soft * (0.93 / 7.0), saturate(mist * (1.0 - water)));
    }

    return float4(color, cover);
}";

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public Vector4 Lens, Look, More;
        }

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static PixelShader _ps;
        private static Buffer _constants;
        private static BlendState _blend;
        private static RasterizerState _raster;
        private static DepthStencilState _noDepth;
        private static SamplerState _clamped;
        private static Texture2D _scene, _copy;
        private static ShaderResourceView _copyView;
        private static RenderTargetView _target;
        private static IntPtr _sceneKey;
        private static int _width, _height;

        /// <summary>Finds the camera in the renderer and hooks the moment the picture of the world is finished.</summary>
        public static bool Apply(Harmony harmony)
        {
            try
            {
                Type render = AccessTools.TypeByName("VRageRender.MyRender11");
                Type exposure = AccessTools.TypeByName("VRageRender.MyEyeAdaptation");
                FieldInfo environment = render != null ? AccessTools.Field(render, "Environment") : null;
                FieldInfo matrices = environment != null ? AccessTools.Field(environment.FieldType, "Matrices") : null;
                FieldInfo view = matrices != null ? AccessTools.Field(matrices.FieldType, "ViewAt0") : null;
                FieldInfo projection = matrices != null ? AccessTools.Field(matrices.FieldType, "Projection") : null;
                MethodInfo adapt = exposure != null ? AccessTools.Method(exposure, "Run") : null;
                MethodInfo constant = exposure != null ? AccessTools.Method(exposure, "ConstantExposure") : null;
                if (view == null || projection == null || adapt == null || constant == null)
                {
                    Plugin.Log("Visor rain: the renderer's camera or exposure step was not found; no rain on the visor.");
                    return false;
                }

                Expression held = Expression.Field(Expression.Field(null, environment), matrices);
                _view = Expression.Lambda<Func<Matrix>>(Expression.Field(held, view)).Compile();
                _projection = Expression.Lambda<Func<Matrix>>(Expression.Field(held, projection)).Compile();

                // The game does one or the other each frame, straight after the world is finished.
                harmony.Patch(adapt, prefix: new HarmonyMethod(typeof(Visor), nameof(WorldFinished)));
                harmony.Patch(constant, prefix: new HarmonyMethod(typeof(Visor), nameof(WorldFinished)));
                return true;
            }
            catch (Exception ex)
            {
                _view = null;
                Plugin.Log("Visor rain: could not hook the renderer: " + ex.Message);
                return false;
            }
        }

        // Render thread. The finished picture of the world is in the game's main colour buffer.
        private static void WorldFinished()
        {
            if (!_draw || _failed)
                return;

            _draw = false;
            try
            {
                Device device = ShelterFeed.CurrentDevice();
                ShaderResourceView world = ShelterFeed.SceneColor();
                ShaderResourceView water = DropSim.Visor.View;
                if (device == null || world == null || water == null)
                    return;

                if (!ReferenceEquals(device, _device))
                {
                    Release();
                    Create(device);
                }

                if (world.NativePointer != _sceneKey && !Adopt(device, world))
                    return;

                Matrix projection = _projection();
                if (Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f)
                    return;

                DropSim.Set set = DropSim.Visor;
                var data = new Constants
                {
                    Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), Radius, set.Period),
                    Look = new Vector4(1f / set.Resolution, set.Period / set.Resolution, WeatherState.RainVisorBend, _mist),
                    More = new Vector4(_frost, set.OnlyAxis, 0f, 0f),
                };

                // On a context of the plugin's own, played back with "restore state afterwards", so
                // nothing the game has set up is disturbed (the same way the water maps are drawn).
                _context.UpdateSubresource(ref data, _constants);
                _context.CopyResource(_scene, _copy);
                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.InputAssembler.InputLayout = null;
                _context.VertexShader.Set(_vs);
                _context.PixelShader.Set(_ps);
                _context.PixelShader.SetConstantBuffer(0, _constants);
                _context.PixelShader.SetShaderResource(0, _copyView);
                _context.PixelShader.SetShaderResource(1, water);
                _context.PixelShader.SetSampler(0, _clamped);
                _context.PixelShader.SetSampler(1, DropSim.Sampler);
                _context.Rasterizer.State = _raster;
                _context.Rasterizer.SetViewport(0, 0, _width, _height);
                _context.OutputMerger.SetDepthStencilState(_noDepth);
                _context.OutputMerger.SetBlendState(_blend);
                _context.OutputMerger.SetRenderTargets(_target);
                _context.Draw(3, 0);

                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Visor rain stopped while drawing: " + ex);
                Release();
            }
        }

        // The game's colour buffer has changed (first use, or a new resolution): take a view to draw
        // into it and make a copy of the same size to read the world from.
        private static bool Adopt(Device device, ShaderResourceView world)
        {
            Dispose(ref _target);
            Dispose(ref _copyView);
            Dispose(ref _copy);
            Dispose(ref _scene);
            _sceneKey = IntPtr.Zero;

            Texture2D scene = world.ResourceAs<Texture2D>();
            Texture2DDescription description = scene.Description;
            if (description.SampleDescription.Count != 1 || (description.BindFlags & BindFlags.RenderTarget) == 0)
            {
                scene.Dispose();
                _failed = true;
                Plugin.Log("Visor rain: the game's colour buffer cannot be drawn into here (" + description.SampleDescription.Count + " samples, " + description.BindFlags + "); no rain on the visor.");
                return false;
            }

            Format format = world.Description.Format;
            _scene = scene;
            _width = description.Width;
            _height = description.Height;
            _target = new RenderTargetView(device, scene, new RenderTargetViewDescription
            {
                Format = format,
                Dimension = RenderTargetViewDimension.Texture2D,
            });

            description.BindFlags = BindFlags.ShaderResource;
            description.Usage = ResourceUsage.Default;
            description.CpuAccessFlags = CpuAccessFlags.None;
            description.OptionFlags = ResourceOptionFlags.None;
            _copy = new Texture2D(device, description);
            var readDescription = new ShaderResourceViewDescription { Format = format, Dimension = ShaderResourceViewDimension.Texture2D };
            readDescription.Texture2D.MipLevels = 1;
            readDescription.Texture2D.MostDetailedMip = 0;
            _copyView = new ShaderResourceView(device, _copy, readDescription);
            _sceneKey = world.NativePointer;
            return true;
        }

        private static void Create(Device device)
        {
            _device = device;
            _context = new DeviceContext(device);

            using (CompilationResult vs = ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0"))
            using (CompilationResult ps = ShaderBytecode.Compile(ShaderSource, "PS", "ps_5_0"))
            {
                _vs = new VertexShader(device, vs.Bytecode);
                _ps = new PixelShader(device, ps.Bytecode);
            }

            _constants = new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));

            // Laid over the world by how much of the pixel the water takes; the buffer's own alpha is left alone.
            BlendStateDescription blend = BlendStateDescription.Default();
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.SourceAlpha,
                DestinationBlend = BlendOption.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.Zero,
                DestinationAlphaBlend = BlendOption.One,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue,
            };
            _blend = new BlendState(device, blend);

            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);

            DepthStencilStateDescription depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            _noDepth = new DepthStencilState(device, depth);

            _clamped = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Clamp,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });
        }

        private static void Release()
        {
            Dispose(ref _target);
            Dispose(ref _copyView);
            Dispose(ref _copy);
            Dispose(ref _scene);
            _sceneKey = IntPtr.Zero;
            Dispose(ref _vs);
            Dispose(ref _ps);
            Dispose(ref _constants);
            Dispose(ref _blend);
            Dispose(ref _raster);
            Dispose(ref _noDepth);
            Dispose(ref _clamped);
            Dispose(ref _context);
            _device = null;
        }

        /// <summary>
        /// For running outside the game (tools\sim-check.ps1): builds the drawing shaders and runs the
        /// visor's water for five seconds, looking level in heavy rain. Says what happened.
        /// </summary>
        public static string SelfCheck(Device device)
        {
            try
            {
                using (ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PS", "ps_5_0"))
                {
                }

                var dome = new[] { BuildDome() };
                dome[0].Grid = 7;
                for (int frame = 0; frame < 300; frame++)
                {
                    var input = new DropSim.Inputs
                    {
                        Grid = 7, Camera = Vector3.Zero, Up = Vector3.Up, Air = Vector3.Zero, Seconds = 1f / 60f, Level = 1f, Amount = 15f * RateShare,
                        Size = 1f, Slip = 1f, Wander = 1f, Vary = 1f, Spread = 0.6f, SmallGrip = 1f, Jag = 1f, Surfaces = dome,
                    };
                    if (!DropSim.Step(DropSim.Visor, device, ref input))
                        return "FAILED: the visor's water did not step";
                }

                return "ok: shaders build; after 5 s of the heaviest rain, " + DropSim.Visor.DropCount + " drops on the visor, " + DropSim.Visor.MovingCount + " moving";
            }
            catch (Exception ex)
            {
                return "FAILED: " + ex.Message;
            }
        }

        /// <summary>For a hot reload: let go of everything and allow a fresh start.</summary>
        public static void Reset()
        {
            _draw = false;
            Release();
            _failed = false;
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
