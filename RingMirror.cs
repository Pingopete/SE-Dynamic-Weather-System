using System;
using System.Collections.Generic;
using System.Threading;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The small copy of the finished picture for puddles in the rain (Shaders\RingMirror.hlsl, where it is told what it is for). Made right after the big one, of it, and so seen
    /// from the same camera (Mirror.cs). Only while it rains and there is water in view that shows it: a few thousand places of the game's picture of gloss are looked at every
    /// few frames, and the count comes back when the card has it. Without it the lighting reads the big picture, as it did before there was a small one.
    /// </summary>
    internal static unsafe class RingMirror
    {
        internal const int Slot = 109, Levels = 6;
        private const int Rows = 32, Apart = 16, Every = 8;     // rows of the first copy to a group; pixels between the places looked at; frames from one look to the next
        private const int Stays = 90;                           // so many frames it goes on being made when no more water is found

        private static readonly string[] Entries = { "CSRingCopy", "CSRingSeek" };

        private static Device _device;
        private static ComputeShader _copy, _seek;
        private static SamplerState _smooth;
        private static Buffer _frame, _found, _read;
        private static UnorderedAccessView _foundInto;
        private static Texture2D _picture;
        private static UnorderedAccessView _into;
        private static ShaderResourceView _view;
        private static int _wide, _tall, _w, _h, _all, _sent;
        private static bool _asked, _failed;
        private static long _count, _seen = long.MinValue / 2;

        private sealed class Ready
        {
            public ShaderResourceView View;
            public Vector4 Layout;
        }

        private static Ready _ready;

        /// <summary>For the check: 1 always made, 0 never; under 0 as in play.</summary>
        internal static int Test = -1;
        internal static int Made;
        internal static bool Holds => _picture != null;
        internal static bool Shows => _ready != null;
        internal static bool Whole => _copy != null;

        internal static void Shaders(List<string[]> into)
        {
            foreach (string one in Entries)
                into.Add(new[] { ShaderText.Get("RingMirror.hlsl"), one, "cs_5_0" });
        }

        /// <summary>
        /// The big picture `shown` has just been copied: the small one is made of it if it is wanted. `gloss`: the game's GBuffer2, or null. What is bound on the compute stage's
        /// first places is taken off.
        /// </summary>
        internal static void Take(Device device, DeviceContext context, ShaderResourceView shown, ShaderResourceView gloss, int wide, int tall)
        {
            bool rains = shown != null && Ripples.Broken > 0f && !_failed;
            if (!rains && _picture == null)
                return;
            try
            {
                if (!rains)
                {
                    // (Dry again: its 4 MB are let go of after a while.)
                    Volatile.Write(ref _ready, null);
                    if (++_count - _seen > 20 * Stays)
                        Release();
                    return;
                }

                _count++;
                if (_copy == null || !ReferenceEquals(_device, device))
                    Create(device);
                if (Test == 0 || Test < 0 && !Wanted(context, gloss, wide, tall))
                {
                    Volatile.Write(ref _ready, null);
                    return;
                }

                if (_picture == null || _wide != wide || _tall != tall)
                    Make(device, wide, tall);
                Say(context, wide, tall);
                ComputeShaderStage card = context.ComputeShader;
                card.SetConstantBuffer(0, _frame);
                card.SetSampler(0, _smooth);
                card.SetShaderResource(0, shown);
                card.SetUnorderedAccessView(0, _into);
                card.Set(_copy);
                context.Dispatch(_w / 4, _h / Rows, 1);
                Unbind(card);
                Made++;
                if (_ready == null)
                    Volatile.Write(ref _ready, new Ready { View = _view, Layout = new Vector4(wide / (4f * _w), tall / 4f, _h, 1f / _all) });
            }
            catch (Exception ex)
            {
                _failed = true;
                Unbind(context.ComputeShader);
                Release();
                Plugin.Log("Puddles in the rain: the small copy of the picture could not be made (" + ex.Message + "); far puddles mirror the big one, a little grainier.");
            }
        }

        /// <summary>For the lighting: the small copy, or in its place the big one, and how it is laid out. True when it is the small one.</summary>
        internal static bool Bind(PixelShaderStage stage, ShaderResourceView shown, int high, out Vector4 layout)
        {
            Ready now = Volatile.Read(ref _ready);
            stage.SetShaderResource(Slot, now != null && shown != null ? now.View : shown);
            layout = now != null ? now.Layout : new Vector4(1f, high, high, 1f / Math.Max(high, 1));
            return now != null;
        }

        // Is there water in view that rain falls on? Looked for every few frames; the answer is some frames old, and stays for a second or so, or it would come and go at the picture's edge.
        private static bool Wanted(DeviceContext context, ShaderResourceView gloss, int wide, int tall)
        {
            if (gloss == null)
                return true;
            if (_asked)
            {
                SharpDX.DataBox box = context.MapSubresource(_read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.DoNotWait);
                if (box.DataPointer != IntPtr.Zero)
                {
                    // (Less than one in five hundred of the picture is not worth it: there the big one is read, and costs less.)
                    if (*(uint*)box.DataPointer * 500L > (long)(wide / Apart) * (tall / Apart))
                        _seen = _count;
                    context.UnmapSubresource(_read, 0);
                    _asked = false;
                }
            }

            if (!_asked && _count % Every == 0)
            {
                Look(context, gloss, wide, tall);
                _asked = true;
            }

            return _count - _seen < Stays;
        }

        internal static void Look(DeviceContext context, ShaderResourceView gloss, int wide, int tall)
        {
            uint none = 0;
            context.UpdateSubresource(ref none, _found);
            ComputeShaderStage card = context.ComputeShader;
            card.SetShaderResource(0, gloss);
            card.SetUnorderedAccessView(1, _foundInto);
            card.Set(_seek);
            context.Dispatch((wide / Apart + 7) / 8, (tall / Apart + 7) / 8, 1);
            Unbind(card);
            context.CopyResource(_found, _read);
        }

        private static void Say(DeviceContext context, int wide, int tall)
        {
            if (_sent == wide * 65536 + tall)
                return;
            var size = new Vector4(1f / wide, 1f / tall, _h, 0f);
            context.UpdateSubresource(ref size, _frame);
            _sent = wide * 65536 + tall;
        }

        private static void Unbind(ComputeShaderStage card)
        {
            card.SetUnorderedAccessView(0, null);
            card.SetUnorderedAccessView(1, null);
            card.SetShaderResource(0, null);
        }

        private static void Create(Device device)
        {
            Release();
            _device = device;
            var made = new ComputeShader[2];
            for (int n = 0; n < 2; n++)
                using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Get("RingMirror.hlsl"), Entries[n], "cs_5_0"))
                    made[n] = new ComputeShader(device, built.Bytecode);
            _copy = made[0];
            _seek = made[1];
            _smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue });
            _frame = GpuMemory.Made(new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "RingMirror.frame");
            _found = GpuMemory.Made(new Buffer(device, new BufferDescription(4, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews, 0)), "RingMirror.found");
            _foundInto = new UnorderedAccessView(device, _found, new UnorderedAccessViewDescription
            {
                Format = Format.R32_Typeless, Dimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = 1, Flags = UnorderedAccessViewBufferFlags.Raw },
            });
            _read = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = 4, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }), "RingMirror.read");
        }

        // About 4 MB for a screen of 3840 by 2160, while it rains on water in view.
        private static void Make(Device device, int wide, int tall)
        {
            ReleasePicture();
            _wide = wide;
            _tall = tall;
            _w = (wide + 15) / 16 * 4;
            _h = (tall + 4 * Rows - 1) / (4 * Rows) * Rows;
            _all = 2 * _h - (_h >> (Levels - 1));
            _picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = _w, Height = _all, ArraySize = 1, MipLevels = 1, Format = Format.R11G11B10_Float,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource,
            }), "RingMirror.picture");
            _into = new UnorderedAccessView(device, _picture);
            _view = new ShaderResourceView(device, _picture);
        }

        private static void ReleasePicture()
        {
            Volatile.Write(ref _ready, null);
            _view?.Dispose(); _into?.Dispose(); _picture?.Dispose();
            _view = null; _into = null; _picture = null;
            _wide = _tall = _sent = 0;
        }

        internal static void Release()
        {
            ReleasePicture();
            _copy?.Dispose(); _seek?.Dispose(); _smooth?.Dispose(); _frame?.Dispose(); _foundInto?.Dispose(); _found?.Dispose(); _read?.Dispose();
            _copy = _seek = null; _smooth = null; _frame = _found = _read = null; _foundInto = null;
            _device = null;
            _asked = false;
            _seen = long.MinValue / 2;
        }
    }
}
