using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static partial class MoonCheck
    {
        /// <summary>The owner's settings: ShadowQuality and ShadowGPUQuality HIGH (the game's log), and the figures of the game's Environment.sbc.</summary>
        private static string OwnersMaps()
        {
            FieldInfo settings = AccessTools.TypeByName("VRageRender.MyRender11").GetField("Settings", All);
            object use = settings.GetValue(null), user = use.GetType().GetField("User", All).GetValue(use);
            foreach (string name in new[] { "ShadowQuality", "ShadowMemoryQuality" })
                Set(user, name, Enum.Parse(user.GetType().GetField(name, All).FieldType, "HIGH"));
            Set(use, "User", user);
            Set(use, "EnableShadows", true);
            settings.SetValue(null, use);
            object shadows = _cascades.GetType().GetField("Settings", All).GetValue(null), data = shadows.GetType().GetField("Data", All).GetValue(shadows);
            foreach (var one in new Dictionary<string, float> { { "ShadowCascadeMaxDistance", 3000f }, { "ShadowCascadeMaxDistanceMultiplierMedium", 5f }, { "ShadowCascadeMaxDistanceMultiplierHigh", 9f },
                { "ShadowCascadeSpreadFactor", 0f }, { "ShadowCascadeZOffset", 40000f }, { "LightDirectionDifferenceThreshold", 0.0175f }, { "LightDirectionChangeDelayMultiplier", 18f } })
                Set(data, one.Key, one.Value);
            Set(shadows, "Data", data);
            return "the game's own switch to leave out maps that few pixels use: " + use.GetType().GetField("ShadowCascadeUsageBasedSkip", All).GetValue(use);
        }

        /// <summary>
        /// The game's shadow maps for the offline pictures (Sky.TestGameMaps): when each is drawn, with which matrix, and which are marked as good, come from THE GAME'S OWN CODE
        /// (MyShadowCascades.PrepareQueries, with our hooks in it as in the game), run once a picture. Made up here are only: the ground drawn into them (the harness's ball or hills, a
        /// mesh), the copy from one of the two swapped arrays to the other (as UpdateCascadeDoubleBuffering does it), and the count of pixels that use each map (ShadowStats.hlsl, worked
        /// out from the picture's own solid depth and handed over late, as the game's is).
        /// </summary>
        internal sealed class GameMaps : IDisposable
        {
            private const int Side = 2048, Count = 6;
            private readonly Device _device;
            private readonly DeviceContext _c;
            private readonly Texture2D[] _array = new Texture2D[2];
            private readonly ShaderResourceView[] _view = new ShaderResourceView[2];
            private readonly DepthStencilView[][] _slice = { new DepthStencilView[Count], new DepthStencilView[Count] };
            private readonly Buffer _settings, _vertices, _indices, _matrix;
            private readonly VertexShader _vs;
            private readonly InputLayout _layout;
            private readonly RasterizerState _raster;
            private readonly DepthStencilState _depth;
            private readonly int _many;
            private readonly Vector3D _from;
            private readonly int _near, _late;
            private readonly Queue<uint[]> _counts = new Queue<uint[]>();
            private readonly uint[] _known;
            private readonly Harmony _harmony, _quiet;
            private int _now;

            public ShaderResourceView View => _view[_now];
            public Buffer Settings => _settings;
            public string Said { get; private set; } = "";

            private static object Of(object on, string name) { return on.GetType().GetField(name, All).GetValue(on); }

            /// <summary>`near`: how many of the first maps the game's mirror picture keeps in use whatever is looked at; `late`: how many frames the counts take to come back; `more`: other solid things, three corners to a triangle, from the camera.</summary>
            public GameMaps(Device device, Vector3D camera, double low, Func<Vector3D, double> hill, int near, int late, Vector3[] more = null)
            {
                _device = device;
                _c = device.ImmediateContext;
                _near = near;
                _late = late;
                _from = camera;
                List<string> before = _said;
                _said = new List<string>();
                foreach (string name in new[] { "0Harmony", "VRage.Library", "VRage", "VRage.Render", "VRage.Render11", "VRage.Game" })
                    Assembly.Load(name);
                string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ws-game-maps")).FullName;
                foreach (FieldInfo path in AccessTools.TypeByName("VRage.FileSystem.MyFileSystem").GetFields(All).Where(p => p.IsStatic && p.FieldType == typeof(string) && !p.IsLiteral && p.GetValue(null) == null))
                    path.SetValue(null, folder);
                Open(out _harmony, out _quiet);
                if (_said.Any(line => line.Contains("FAULT")))
                    throw new InvalidOperationException("the game's shadow maps were not found as expected: " + string.Join("; ", _said));
                _said = before ?? _said;

                Said = OwnersMaps();
                _known = ((uint[])Of(Of(_cascades, "m_cascadeStats"), PixelField()));
                // (As Init leaves them.)
                foreach (object state in (Array)_states.GetValue(_cascades))
                    Set(state, "FirstSkipFrame", (long)_frames.GetValue(null) + 20);
                Array.Clear(_known, 0, _known.Length);

                for (int n = 0; n < 2; n++)
                {
                    _array[n] = new Texture2D(device, new Texture2DDescription { Width = Side, Height = Side, ArraySize = Count, MipLevels = 1, Format = Format.R32_Typeless, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource | BindFlags.DepthStencil });
                    _view[n] = new ShaderResourceView(device, _array[n], new ShaderResourceViewDescription { Format = Format.R32_Float, Dimension = ShaderResourceViewDimension.Texture2DArray, Texture2DArray = new ShaderResourceViewDescription.Texture2DArrayResource { ArraySize = Count, MipLevels = 1 } });
                    for (int k = 0; k < Count; k++)
                    {
                        _slice[n][k] = new DepthStencilView(device, _array[n], new DepthStencilViewDescription { Format = Format.D32_Float, Dimension = DepthStencilViewDimension.Texture2DArray, Texture2DArray = new DepthStencilViewDescription.Texture2DArrayResource { FirstArraySlice = k, ArraySize = 1 } });
                        _c.ClearDepthStencilView(_slice[n][k], DepthStencilClearFlags.Depth, 1f, 0);
                    }
                }

                _settings = new Buffer(device, 1216, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
                _matrix = new Buffer(device, 64, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
                using (var code = ShaderBytecode.Compile("cbuffer M : register(b0) { row_major matrix All; }; float4 main(float3 p : POSITION) : SV_Position { return mul(float4(p, 1), All); }", "main", "vs_5_0"))
                {
                    _vs = new VertexShader(device, code);
                    _layout = new InputLayout(device, code, new[] { new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0) });
                }

                _raster = new RasterizerState(device, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid, IsDepthClipEnabled = true });
                _depth = new DepthStencilState(device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.All, DepthComparison = Comparison.Less });

                // The ground: rings round the camera's foot, from half a metre to 80 km.
                const int Rings = 520, Round = 720;
                Vector3D up = Vector3D.Normalize(camera), east = Vector3D.Normalize(Vector3D.Cross(Vector3D.UnitY, up)), north = Vector3D.Cross(up, east);
                var at = new Vector3[Rings * Round + 1];
                at[0] = (Vector3)(up * (low + hill(up)) - camera);
                System.Threading.Tasks.Parallel.For(0, Rings, r =>
                {
                    double far = 0.5 * Math.Pow(80000.0 / 0.5, r / (Rings - 1.0)) / low;
                    for (int a = 0; a < Round; a++)
                    {
                        double turn = a * 2.0 * Math.PI / Round;
                        Vector3D way = up * Math.Cos(far) + (east * Math.Cos(turn) + north * Math.Sin(turn)) * Math.Sin(far);
                        at[1 + r * Round + a] = (Vector3)(way * (low + hill(way)) - camera);
                    }
                });
                var index = new List<int>();
                for (int a = 0; a < Round; a++)
                {
                    int b = (a + 1) % Round;
                    index.AddRange(new[] { 0, 1 + a, 1 + b });
                    for (int r = 0; r + 1 < Rings; r++)
                    {
                        int i = 1 + r * Round;
                        index.AddRange(new[] { i + a, i + b, i + Round + a, i + b, i + Round + b, i + Round + a });
                    }
                }

                if (more != null)
                {
                    index.AddRange(Enumerable.Range(at.Length, more.Length));
                    at = at.Concat(more).ToArray();
                }

                _many = index.Count;
                _vertices = Buffer.Create(device, BindFlags.VertexBuffer, at);
                _indices = Buffer.Create(device, BindFlags.IndexBuffer, index.ToArray());
            }

            private static string PixelField()
            {
                return _cascades.GetType().GetField("m_cascadeStats", All).FieldType.GetFields(All).First(f => f.FieldType == typeof(uint[]) && f.Name.Contains("PixelCounts")).Name;
            }

            /// <summary>One frame of the game's: the maps laid out, those due drawn, the settings written; then the pixels of this picture counted, for a later frame.</summary>
            public void Step(Vector3D camera, Vector3 right, Vector3 up, Vector3 forward, float lensX, float lensY, Vector3 sun, float[] depths, int wide, int tall)
            {
                if (_counts.Count >= _late)
                    _counts.Dequeue().CopyTo(_known, 0);
                SunIs(-sun);
                Look(camera, Matrix.CreateLookAt(Vector3.Zero, forward, up), Matrix.CreatePerspectiveFieldOfView((float)(2.0 * Math.Atan(lensY)), lensX / lensY, 0.05f, 20000f));
                Frame(1);
                _now = 1 - _now;
                long frame = (long)_frames.GetValue(null);

                Type helpers = AccessTools.TypeByName("VRageRender.MyMatrixHelpers");
                Matrix toTexture = (Matrix)helpers.GetProperty("ClipspaceToTexture", All).GetValue(null);
                var states = (Array)_states.GetValue(_cascades);
                var drawn = new List<int>();
                foreach (object query in (IEnumerable)_queries)
                    drawn.Add((int)Of(query, "ViewIndex"));
                var words = new float[304];
                string ages = "";
                var place = new Matrix[Count];
                for (int k = 0; k < Count; k++)
                {
                    object state = states.GetValue(k), info = Of(state, "Info");
                    long last = (long)Of(state, "LastUpdateFrame");
                    MatrixD whole = (MatrixD)info.GetType().GetProperty("CurrentLocalToProjection", All).GetValue(info);
                    if (drawn.Contains(k))
                    {
                        Matrix m = whole;
                        // (The mesh is told from where the camera first was.)
                        MatrixD all = MatrixD.CreateTranslation(_from - camera) * whole;
                        Matrix single = (Matrix)all;
                        _c.UpdateSubresource(ref single, _matrix);
                        _c.ClearDepthStencilView(_slice[_now][k], DepthStencilClearFlags.Depth, 1f, 0);
                        RasterizerState wasRaster = _c.Rasterizer.State;
                        _c.OutputMerger.SetRenderTargets(_slice[_now][k]);
                        _c.OutputMerger.SetDepthStencilState(_depth);
                        _c.Rasterizer.State = _raster;
                        _c.Rasterizer.SetViewport(0, 0, Side, Side);
                        _c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        _c.InputAssembler.InputLayout = _layout;
                        _c.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_vertices, 12, 0));
                        _c.InputAssembler.SetIndexBuffer(_indices, Format.R32_UInt, 0);
                        Buffer wasBuffer = _c.VertexShader.GetConstantBuffers(0, 1)[0];
                        VertexShader wasShader = _c.VertexShader.Get();
                        _c.VertexShader.SetConstantBuffer(0, _matrix);
                        _c.VertexShader.Set(_vs);
                        _c.PixelShader.Set(null);
                        _c.DrawIndexed(_many, 0, 0);
                        _c.VertexShader.Set(wasShader);
                        _c.VertexShader.SetConstantBuffer(0, wasBuffer);
                        _c.InputAssembler.InputLayout = null;
                        _c.OutputMerger.SetRenderTargets((RenderTargetView)null);
                        _c.OutputMerger.SetDepthStencilState(Sky.TestNoDepth);
                        _c.Rasterizer.State = wasRaster;
                        wasRaster?.Dispose();
                        wasBuffer?.Dispose();
                        wasShader?.Dispose();
                    }
                    else if (last == frame - 1)
                        _c.CopySubresourceRegion(_array[1 - _now], k, null, _array[_now], k);

                    place[k] = (Matrix)(whole * (MatrixD)toTexture);
                    Put(words, k * 16, Matrix.Transpose(place[k]));
                    ages += (k > 0 ? "/" : "") + (frame - last);
                }

                var splits = (float[])Of(_cascades, "m_shadowCascadeSplitDepths");
                for (int n = 0; n < 8; n++)
                    words[256 + n] = n < splits.Length ? splits[n] : 1e20f;
                words[296] = 1f / Side;
                words[297] = 0.01f;
                uint valid = (uint)_valid.GetValue(_cascades);
                words[298] = BitConverter.ToSingle(BitConverter.GetBytes(Count), 0);
                words[299] = BitConverter.ToSingle(BitConverter.GetBytes(valid), 0);
                _c.UpdateSubresource(words, _settings);

                // ShadowStats.hlsl: every second pixel each way, what is solid, by how far off it is; the map before is taken if the place is in its box. The game's picture has 3840x2160 pixels.
                var counts = new uint[8];
                if (depths != null)
                {
                    for (int y = 0; y < tall; y += 2)
                        for (int x = 1; x < wide; x += 2)
                        {
                            float near = depths[x + y * wide];
                            if (near <= 0f)
                                continue;
                            Vector3 p = (forward + right * (((x + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (y + 0.5f) / tall * 2f) * lensY)) / near;
                            float away = p.Length();
                            int index = 0;
                            for (int n = 0; n < 8; n++)
                                if (away >= words[256 + n] && (n == 7 || away < words[257 + n]))
                                    index = n;
                            index = Math.Max(0, index - 1);
                            if (index < Count)
                            {
                                Vector3 at = Vector3.Transform(p, place[index]);
                                if (at.X < 0f || at.X > 1f || at.Y < 0f || at.Y > 1f || at.Z < 0f || at.Z > 1f)
                                    index++;
                            }

                            if (index < Count)
                                counts[index]++;
                        }
                    for (int k = 0; k < 8; k++)
                        counts[k] = (uint)(counts[k] * (3840.0 * 2160.0 / ((double)wide * tall)));
                }

                for (int k = 0; k < _near; k++)
                    counts[k] += 100000;
                _counts.Enqueue(counts);
                Said = string.Format(Plain, "frame%8 {0} good {1} age {2} used {3}", frame % 8, Convert.ToString(valid & 63, 2).PadLeft(6, '0'), ages, string.Join("/", _known.Take(Count)));
            }

            private static void Put(float[] into, int at, Matrix m)
            {
                float[] all = { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
                all.CopyTo(into, at);
            }

            public void Dispose()
            {
                _harmony?.UnpatchAll(_harmony.Id);
                _quiet?.UnpatchAll(_quiet.Id);
                foreach (var slices in _slice)
                    foreach (var one in slices)
                        one?.Dispose();
                foreach (IDisposable one in new IDisposable[] { _view[0], _view[1], _array[0], _array[1], _settings, _matrix, _vertices, _indices, _vs, _layout, _raster, _depth })
                    one?.Dispose();
            }
        }
    }
}
