using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Resource = SharpDX.Direct3D11.Resource;

namespace WeatherSurfaces
{
    /// <summary>
    /// Whether a texture lies on the graphics card or was pushed out into the PC's memory: 131,072 reads at places at random all over
    /// it, and how long the card takes over them. On the card 0.02 to 0.03 ms, in the PC's memory ten times that (measured outside
    /// the game with textures of the ground's size). Nothing else says it for one texture: Windows' count is for the whole process,
    /// and QueryResourceResidency calls everything resident.
    ///
    /// Drawing thread, before the frame's own work. The reads go into a list of its own, so nothing of the game's is unbound, and
    /// write to one small buffer, so each waits for the one before. A few textures a frame, five times each, the middle one counts;
    /// the answers are fetched some frames later and never waited for. Views are made for the test and let go with it.
    /// </summary>
    internal sealed class TinyTest : IDisposable
    {
        /// <summary>ms; more than this and it is not on the card.</summary>
        internal const double Out = 0.10;
        internal const int AFrame = 4, Times = 5;

        internal sealed class Look
        {
            internal string Name;
            internal Resource Texture;              // what to look at: a view of its own is made
            internal ShaderResourceView View;       // or a view that is there already, whose owner keeps it
            internal long Bytes;
            internal int Kind;                      // 0 one picture, 1 a stack of them, 2 a block of space; -1 cannot be read
            internal int Wide, High, Deep;
            internal bool Mine;
            internal readonly List<double> Took = new List<double>();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Numbers
        {
            public uint Wide, High, Deep, Shift;
        }

        [StructLayout(LayoutKind.Sequential, Size = 16)]
        private struct Span
        {
            public long Frequency;
            public int Disjoint;
            public int Spare;
        }

        private const string Text = @"cbuffer Numbers : register(b0) { uint3 size; uint shift; };
#if KIND == 0
Texture2D<float4> from : register(t0);
#elif KIND == 1
Texture2DArray<float4> from : register(t0);
#else
Texture3D<float4> from : register(t0);
#endif
RWByteAddressBuffer into : register(u0);
uint Any(uint n) { n = (n ^ 61) ^ (n >> 16); n *= 9; n ^= n >> 4; n *= 0x27d4eb2d; return n ^ (n >> 15); }
[numthreads(8, 8, 1)]
void main(uint3 at : SV_DispatchThreadID)
{
    float4 sum = 0;
    [loop] for (uint k = 0; k < 8; k++)
    {
        uint a = Any(at.x + at.y * 128 + k * 16384 + shift * 131072), b = Any(a + 77);
#if KIND == 0
        sum += from.Load(int3(a % size.x, b % size.y, 0));
#else
        uint c = Any(b + 131);
        sum += from.Load(int4(a % size.x, b % size.y, c % size.z, 0));
#endif
    }
    into.Store4((at.x + at.y * 128) * 16, asuint(sum));
}";
        private static readonly string[] Texts = { "#define KIND 0\n" + Text, "#define KIND 1\n" + Text, "#define KIND 2\n" + Text };

        internal static void Shaders(List<string[]> into)
        {
            foreach (string text in Texts)
                into.Add(new[] { text, "main", "cs_5_0" });
        }

        private static volatile byte[][] _code;
        private static int _preparing;
        private static volatile string _failed;

        /// <summary>The shaders, read back or built on another thread, before they are wanted.</summary>
        internal static void Prepare()
        {
            if (_code != null || Interlocked.Exchange(ref _preparing, 1) != 0)
                return;
            _failed = null;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var code = new byte[Texts.Length][];
                    for (int n = 0; n < code.Length; n++)
                        using (ShaderBin.Built built = ShaderBin.Compile(Texts[n], "main", "cs_5_0"))
                            code[n] = built.Bytecode;
                    _code = code;
                }
                catch (Exception ex)
                {
                    _failed = ex.Message;
                }
                finally
                {
                    Volatile.Write(ref _preparing, 0);
                }
            });
        }

        internal static bool Ready => _failed == null ? _code != null : throw new InvalidOperationException("the small test's shaders: " + _failed);

        private sealed class Batch
        {
            internal Query Whole;
            internal readonly Query[] At = new Query[AFrame + 1];
            internal int[] Of;
        }

        internal readonly List<Look> Looks;
        private readonly Device _device;
        private readonly DeviceContext _list;
        private readonly ComputeShader[] _shaders = new ComputeShader[3];
        private readonly Buffer _numbers, _into;
        private readonly UnorderedAccessView _intoView;
        private readonly List<Batch> _asked = new List<Batch>();
        private readonly Queue<int> _todo = new Queue<int>();
        private uint _shift;
        private bool _over;

        internal TinyTest(Device device, List<Look> looks)
        {
            Looks = looks;
            _device = device;
            try
            {
                for (int n = 0; n < 3; n++)
                    _shaders[n] = new ComputeShader(device, _code[n]);
                _numbers = new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                _into = new Buffer(device, new BufferDescription(128 * 128 * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews, 0));
                _intoView = new UnorderedAccessView(device, _into, new UnorderedAccessViewDescription
                {
                    Format = Format.R32_Typeless,
                    Dimension = UnorderedAccessViewDimension.Buffer,
                    Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = 128 * 128 * 4, Flags = UnorderedAccessViewBufferFlags.Raw },
                });
                _list = new DeviceContext(device);
                foreach (Look look in looks)
                    Take(look);
            }
            catch
            {
                Dispose();
                throw;
            }

            for (int time = 0; time < Times; time++)
                for (int n = 0; n < looks.Count; n++)
                    if (looks[n].Kind >= 0)
                        _todo.Enqueue(n);
        }

        // Its size, and a view of it that holds it for as long as the test lasts. One that a shader cannot read as numbers is left out.
        private void Take(Look look)
        {
            look.Kind = -1;
            Resource resource = look.Texture;
            bool found = false;
            if (resource == null)
            {
                if (look.View == null)
                    return;
                resource = look.View.Resource;      // (one more hold on it, let go below)
                found = true;
            }

            try
            {
                // (By what it says of itself: the wrapper at hand may be the general one.)
                using (var flat = resource.QueryInterfaceOrNull<Texture2D>())
                using (var block = flat == null ? resource.QueryInterfaceOrNull<Texture3D>() : null)
                {
                    var view = new ShaderResourceViewDescription();
                    int kind;
                    if (flat != null)
                    {
                        Texture2DDescription kindOf = flat.Description;
                        look.Bytes = GpuMemory.SizeOf(flat);
                        if (kindOf.SampleDescription.Count != 1 || (kindOf.BindFlags & BindFlags.ShaderResource) == 0 || !Reads(kindOf.Format))
                            return;
                        kind = kindOf.ArraySize > 1 ? 1 : 0;
                        look.Wide = kindOf.Width;
                        look.High = kindOf.Height;
                        look.Deep = kindOf.ArraySize;
                        view.Format = kindOf.Format;
                        view.Dimension = kind == 1 ? ShaderResourceViewDimension.Texture2DArray : ShaderResourceViewDimension.Texture2D;
                        if (kind == 1)
                            view.Texture2DArray = new ShaderResourceViewDescription.Texture2DArrayResource { MipLevels = 1, ArraySize = kindOf.ArraySize };
                        else
                            view.Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 };
                    }
                    else if (block != null)
                    {
                        Texture3DDescription kindOf = block.Description;
                        look.Bytes = GpuMemory.SizeOf(block);
                        if ((kindOf.BindFlags & BindFlags.ShaderResource) == 0 || !Reads(kindOf.Format))
                            return;
                        kind = 2;
                        look.Wide = kindOf.Width;
                        look.High = kindOf.Height;
                        look.Deep = kindOf.Depth;
                        view.Format = kindOf.Format;
                        view.Dimension = ShaderResourceViewDimension.Texture3D;
                        view.Texture3D = new ShaderResourceViewDescription.Texture3DResource { MipLevels = 1 };
                    }
                    else
                        return;

                    if (look.View == null)
                    {
                        look.View = new ShaderResourceView(_device, resource, view);
                        look.Mine = true;
                    }

                    look.Kind = kind;
                }
            }
            catch (SharpDX.SharpDXException) when (!found)
            {
                // (This one cannot be looked at; the others can.)
            }
            finally
            {
                look.Texture = null;
                if (found)
                    resource.Dispose();
            }
        }

        private static bool Reads(Format format)
        {
            string name = format.ToString();
            return format != Format.Unknown && !name.Contains("Typeless") && !name.Contains("UInt") && !name.Contains("SInt") && !name.StartsWith("D", StringComparison.Ordinal);
        }

        /// <summary>One frame's share. True when every answer is in.</summary>
        internal bool Step(DeviceContext c)
        {
            for (int n = _asked.Count - 1; n >= 0; n--)
                if (Read(c, _asked[n]))
                {
                    Free(_asked[n]);
                    _asked.RemoveAt(n);
                }

            if (_todo.Count == 0)
                return _asked.Count == 0;
            if (_asked.Count < 8)
                Ask(c);
            return false;
        }

        private void Ask(DeviceContext c)
        {
            int count = Math.Min(AFrame, _todo.Count);
            var batch = new Batch { Of = new int[count], Whole = new Query(_device, new QueryDescription { Type = QueryType.TimestampDisjoint }) };
            _asked.Add(batch);
            for (int n = 0; n <= count; n++)
                batch.At[n] = new Query(_device, new QueryDescription { Type = QueryType.Timestamp });
            _list.ComputeShader.SetConstantBuffer(0, _numbers);
            _list.ComputeShader.SetUnorderedAccessView(0, _intoView);
            for (int n = 0; n < count; n++)
            {
                batch.Of[n] = _todo.Dequeue();
                Look look = Looks[batch.Of[n]];
                if (n == 0)
                {
                    // (One that does not count: whatever was still being drawn is done with before the first time is taken.)
                    Reach(look, 8);
                    _list.End(batch.At[0]);
                }

                Reach(look, 128);
                _list.End(batch.At[n + 1]);
            }

            c.Begin(batch.Whole);
            using (CommandList list = _list.FinishCommandList(false))
                c.ExecuteCommandList(list, true);
            c.End(batch.Whole);
        }

        private void Reach(Look look, int across)
        {
            var numbers = new Numbers { Wide = (uint)look.Wide, High = (uint)look.High, Deep = (uint)Math.Max(1, look.Deep), Shift = ++_shift };
            _list.UpdateSubresource(ref numbers, _numbers);
            _list.ComputeShader.Set(_shaders[look.Kind]);
            _list.ComputeShader.SetShaderResource(0, look.View);
            _list.Dispatch(across / 8, across / 8, 1);
        }

        private bool Read(DeviceContext c, Batch batch)
        {
            if (!c.GetData(batch.Whole, AsynchronousFlags.None, out Span whole))
                return false;
            if (whole.Disjoint != 0 || whole.Frequency <= 0)
            {
                foreach (int n in batch.Of)
                    if (Looks[n].Took.Count + 1 < Times)
                        _todo.Enqueue(n);
                return true;
            }

            var at = new long[batch.Of.Length + 1];
            for (int n = 0; n < at.Length; n++)
                if (!c.GetData(batch.At[n], AsynchronousFlags.None, out at[n]))
                    return false;
            for (int n = 0; n < batch.Of.Length; n++)
                if (at[n + 1] >= at[n] && at[n] > 0)
                    Looks[batch.Of[n]].Took.Add((at[n + 1] - at[n]) * 1000.0 / whole.Frequency);
            return true;
        }

        /// <summary>The middle one of its times, ms; not a number if there was no answer.</summary>
        internal double Took(int n) => MemoryTest.Median(Looks[n].Took);

        private static void Free(Batch batch)
        {
            batch.Whole?.Dispose();
            foreach (Query at in batch.At)
                at?.Dispose();
        }

        public void Dispose()
        {
            if (_over)
                return;
            _over = true;
            foreach (Batch batch in _asked)
                Free(batch);
            _asked.Clear();
            foreach (Look look in Looks)
                if (look.Mine)
                {
                    look.View?.Dispose();
                    look.View = null;
                }

            foreach (ComputeShader shader in _shaders)
                shader?.Dispose();
            _numbers?.Dispose();
            _intoView?.Dispose();
            _into?.Dispose();
            _list?.Dispose();
        }
    }
}
