using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow outside the game only: made-up maps in the shape the contract has them (Shaders\Snow3dStubs.hlsl), put in the place of the parts that are not there. So the drawing can be looked at without
    /// the ground, the depth without the drawing, and so on. Nothing in the game calls this.
    /// </summary>
    internal static class SnowDeepStubs
    {
        internal const int GroundCells = 512, GroundSlices = 5, LiesCells = 256, LiesSlices = 3, DriftCells = 512, Bins = 256, TopCells = 1024, TopSlices = 8;
        internal static float GroundCell(int slice) => 0.05f * (1 << slice);
        internal static float LiesCell(int slice) => 0.25f * (1 << (2 * slice));
        internal const float DriftCell = 0.125f, Bin = 0.5f, Finest = 0.005f;

        private static readonly List<IDisposable> Held = new List<IDisposable>();
        private static ComputeShader _ground, _mark, _lies, _drift;
        private static Buffer _part;
        private static UnorderedAccessView _groundInto, _markInto, _liesInto, _driftInto;
        private static SnowNumbers _numbers;
        private static readonly Vector4[] Squares = new Vector4[GroundSlices];
        internal static float Depth = 0.2f;     // metres of snow
        internal static float Wind = 0.8f;      // 0 to 1

        internal static readonly List<Vector4[]> Roofs = new List<Vector4[]>();     // more places that lie dry: middle and way of one side, half of each side (at most 6)
        internal static bool Squares_;                                              // a check has put the made-up ground in the place of the real one: who makes numbers of his own puts Drive over them

        private static T Keep<T>(T one) where T : IDisposable
        {
            Held.Add(one);
            return one;
        }

        private static ShaderResourceView Map(Device device, int cells, int slices, Format format, bool array, out UnorderedAccessView into)
        {
            Texture2D picture = Keep(new Texture2D(device, new Texture2DDescription
            {
                Width = cells, Height = cells, ArraySize = slices, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            }));
            into = Keep(new UnorderedAccessView(device, picture));
            return Keep(new ShaderResourceView(device, picture));
        }

        /// <summary>
        /// The maps of the parts named (letters: g ground, l depth, d drifts, p prints), whole, for the frame given. Call it again when the camera has moved. After it SnowDeep.Step can be called, with the
        /// real parts in the other places.
        /// </summary>
        internal static void Fill(Device device, DeviceContext context, SnowFrame frame, string parts)
        {
            if (Held.Count == 0)
            {
                string text = ShaderText.Get("Snow3dStubs.hlsl");
                ComputeShader Made(string name)
                {
                    using (ShaderBin.Built built = ShaderBin.Compile(text, name, "cs_5_0"))
                        return Keep(new ComputeShader(device, built.Bytecode));
                }

                _ground = Made("CSStubGround");
                _mark = Made("CSStubMark");
                _lies = Made("CSStubLies");
                _drift = Made("CSStubDrift");
                _part = Keep(new Buffer(device, new BufferDescription(16 + 12 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                if (parts.Contains("g"))
                {
                    SnowDeepGround.MadeUp = true;
                    SnowDeepGround.View = Map(device, GroundCells, GroundSlices, Format.R32_Float, true, out _groundInto);
                    SnowDeepGround.MarkView = Map(device, GroundCells, GroundSlices, Format.R8G8_UNorm, true, out _markInto);
                }

                if (parts.Contains("l"))
                    SnowDeepLies.View = Map(device, LiesCells, LiesSlices, Format.R16G16_Float, true, out _liesInto);
                if (parts.Contains("d"))
                    SnowDeepPrints.DriftView = Map(device, DriftCells, 1, Format.R16G16_Float, false, out _driftInto);
                if (parts.Contains("p"))
                    Prints(device, context);
            }

            // (Where the squares of the ground lie: as the real ones do it, by steps of 32 cells.)
            if (parts.Contains("g"))
                for (int k = 0; k < GroundSlices; k++)
                    Squares[k] = new Vector4((float)Math.Round(frame.Eye.X / GroundCell(k) / 32f) * 32f - GroundCells / 2, (float)Math.Round(frame.Eye.Y / GroundCell(k) / 32f) * 32f - GroundCells / 2, GroundCell(k), 1f);
            if (parts.Contains("l"))
            {
                SnowDeepLies.Most = Depth;
                SnowDeepLies.EyeHigh = 1.7f;
            }

            _numbers = SnowDeep.Told(frame);
            _numbers.SpareLies.X = Depth * frame.Depth;
            Drive(ref _numbers);
            Buffer numbers = SnowDeep.Numbers;
            Buffer own = numbers == null ? new Buffer(device, new BufferDescription(System.Runtime.InteropServices.Marshal.SizeOf(typeof(SnowNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)) : null;
            context.UpdateSubresource(ref _numbers, numbers ?? own);
            ComputeShaderStage card = context.ComputeShader;
            card.SetConstantBuffer(0, numbers ?? own);
            card.SetConstantBuffer(1, _part);
            void Run(ComputeShader with, int slot, UnorderedAccessView into, int cells, int slices, Func<int, float> cell)
            {
                if (into == null)
                    return;
                card.Set(with);
                card.SetUnorderedAccessView(slot, into);
                for (int k = 0; k < slices; k++)
                {
                    float t = cell(k);
                    var at = with == _ground || with == _mark ? new Vector4I((int)Squares[k].X, (int)Squares[k].Y, k, 0)
                        : new Vector4I((int)Math.Floor(frame.Eye.X / t) - cells / 2, (int)Math.Floor(frame.Eye.Y / t) - cells / 2, k, 0);
                    var told = new Vector4I[13];
                    told[0] = at;
                    for (int r = 0; r < Roofs.Count && r < 6; r++)
                        for (int row = 0; row < 2; row++)
                        {
                            Vector4 v = Roofs[r][row];
                            told[1 + 2 * r + row] = new Vector4I(BitConverter.ToInt32(BitConverter.GetBytes(v.X), 0), BitConverter.ToInt32(BitConverter.GetBytes(v.Y), 0), BitConverter.ToInt32(BitConverter.GetBytes(v.Z), 0), BitConverter.ToInt32(BitConverter.GetBytes(v.W), 0));
                        }
                    context.UpdateSubresource(told, _part);
                    context.Dispatch(cells / 8, cells / 8, 1);
                }

                card.SetUnorderedAccessView(slot, null);
            }

            Run(_ground, 0, _groundInto, GroundCells, GroundSlices, GroundCell);
            Run(_mark, 1, _markInto, GroundCells, GroundSlices, GroundCell);
            Run(_lies, 2, _liesInto, LiesCells, LiesSlices, LiesCell);
            Run(_drift, 3, _driftInto, DriftCells, 1, k => DriftCell);
            own?.Dispose();
        }

        /// <summary>The wind of the made-up drifts and where the made-up ground lies, where no part says it: to be put over the numbers of a frame that has stubs in it.</summary>
        internal static void Drive(ref SnowNumbers numbers)
        {
            if (numbers.Ground0 == Vector4.Zero)
            {
                numbers.Ground0 = Squares[0]; numbers.Ground1 = Squares[1]; numbers.Ground2 = Squares[2]; numbers.Ground3 = Squares[3]; numbers.Ground4 = Squares[4];
            }

            if (numbers.Wind == Vector4.Zero)
                numbers.Wind = new Vector4((float)Math.Sin(55.2 * Math.PI / 180.0), (float)Math.Cos(55.2 * Math.PI / 180.0), Wind, 0f);
        }

        // A track of eighteen steps north-north-west from (0.35, 1), as in the trial, and a wheel's beside it. Bins of half a metre, each with whatever reaches into it.
        private static void Prints(Device device, DeviceContext context)
        {
            var prints = new List<Vector4[]>();
            for (int n = 0; n < 18; n++)
            {
                float side = n % 2 * 2 - 1, y = n * 0.68f;
                var at = new Vector2(0.35f - 0.02f * y * y + side * 0.13f, 1f + y);
                var way = Vector2.Normalize(new Vector2(-0.04f * y, 1f)) * 0.15f;
                prints.Add(new[] { new Vector4(at, way.X, way.Y), new Vector4(0.062f, 0.27f, 0f, 1f) });
            }

            for (int n = 0; n < 40; n++)
                prints.Add(new[] { new Vector4(2.4f, 0.5f + n * 0.3f, 0f, 0.2f), new Vector4(0.18f, 0.12f, 1f, 1f) });
            var into = new List<Vector4>();
            var bins = new uint[Bins * Bins];
            for (int y = -Bins / 2; y < Bins / 2; y++)
                for (int x = -Bins / 2; x < Bins / 2; x++)
                {
                    uint first = (uint)(into.Count / 2), many = 0;
                    foreach (Vector4[] one in prints)
                    {
                        float reach = 0.5f, dx = one[0].X - (x + 0.5f) * Bin, dy = one[0].Y - (y + 0.5f) * Bin;
                        if (Math.Abs(dx) > 0.5f * Bin + reach || Math.Abs(dy) > 0.5f * Bin + reach)
                            continue;
                        into.AddRange(one);
                        many++;
                    }

                    bins[(x & (Bins - 1)) + Bins * (y & (Bins - 1))] = many == 0 ? 0u : first << 8 | many;
                }

            Buffer list = Keep(Buffer.Create(device, BindFlags.ShaderResource, into.ToArray(), 0, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 32));
            SnowDeepPrints.ListView = Keep(new ShaderResourceView(device, list));
            Texture2D picture = Keep(new Texture2D(device, new Texture2DDescription
            {
                Width = Bins, Height = Bins, ArraySize = 1, MipLevels = 1, Format = Format.R32_UInt, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            }));
            context.UpdateSubresource(bins, picture, 0, Bins * 4);
            SnowDeepPrints.BinsView = Keep(new ShaderResourceView(device, picture));
        }

        internal static void LetGo()
        {
            foreach (IDisposable one in Held)
                one.Dispose();
            Held.Clear();
            SnowDeepGround.MadeUp = false;
            SnowDeepGround.View = SnowDeepGround.MarkView = SnowDeepLies.View = SnowDeepPrints.DriftView = SnowDeepPrints.BinsView = SnowDeepPrints.ListView = null;
            _groundInto = _markInto = _liesInto = _driftInto = null;
        }
    }
}
