using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The card's side of it: the drops of a frame handed over, lit as the falling drops are and drawn as they are (Shaders\EdgeDrips.hlsl).
    internal static unsafe partial class EdgeDrips
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct From
        {
            public Vector3 At;
            public float Wide;
            public Vector3 Go;
            public float Shows;
        }

        private const int DripBytes = 40;       // (struct Drip in the shader)

        private static Device _device;
        private static ComputeShader _light;
        private static VertexShader _strip;
        private static Buffer _from, _drips;
        private static ShaderResourceView _fromView, _dripsView;
        private static UnorderedAccessView _dripsInto;
        private static int _handed;

        private static readonly Dictionary<string, string> Texts = new Dictionary<string, string>();

        private static string TextOf(string sky)
        {
            lock (Texts)
                return Texts.TryGetValue(sky, out string text) ? text : Texts[sky] = RainDrops.TextOf(sky) + "\n" + ShaderText.Get("EdgeDrips.hlsl");
        }

        /// <summary>Adds these shaders to the list of those to be built.</summary>
        internal static void Shaders(string sky, List<string[]> into)
        {
            into.Add(new[] { TextOf(sky), "CSDrips", "cs_5_0" });
            into.Add(new[] { TextOf(sky), "VSDrip", "vs_5_0" });

            // (What they are drawn with is the falling drops' own: named here so that the card meets the two together, as ShaderBin.Meet has it.)
            into.Add(new[] { TextOf(sky), "PSDrop", "ps_5_0" });
        }

        internal static bool MadeFor(Device device) => _device != null && ReferenceEquals(_device, device) && _strip != null;

        internal static void Create(Device device, string sky)
        {
            Release();
            _device = device;
            using (ShaderBin.Built light = ShaderBin.Compile(TextOf(sky), "CSDrips", "cs_5_0"))
            using (ShaderBin.Built strip = ShaderBin.Compile(TextOf(sky), "VSDrip", "vs_5_0"))
            {
                _light = new ComputeShader(device, light.Bytecode);
                _strip = new VertexShader(device, strip.Bytecode);
            }

            _from = GpuMemory.Made(new Buffer(device, new BufferDescription((LiveMost + 1) * sizeof(From), ResourceUsage.Dynamic, BindFlags.ShaderResource, CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, sizeof(From))), "EdgeDrips.from");
            _fromView = new ShaderResourceView(device, _from);
            _drips = GpuMemory.Made(new Buffer(device, new BufferDescription(LiveMost * DripBytes, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, DripBytes)), "EdgeDrips.drips");
            _dripsView = new ShaderResourceView(device, _drips);
            _dripsInto = new UnorderedAccessView(device, _drips);
        }

        /// <summary>The drops of this frame (Lives) handed to the card, drawn out, as wide and as strong as the settings have a falling drop. After RainDrops.Begin of the same frame. `camera`: how fast the camera goes through the world.</summary>
        internal static void Hand(DeviceContext context, in RainDrops.Wanted want, Vector3 camera)
        {
            SharpDX.DataBox box = context.MapSubresource(_from, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            var into = (From*)box.DataPointer;
            _handed = LivesNow;
            into[0] = new From { Wide = _handed };
            for (int n = 0; n < _handed; n++)
                into[n + 1] = Seen(Lives[n], want, camera);
            context.UnmapSubresource(_from, 0);
        }

        // As DropThere and VSDrop in RainDrops.hlsl have it for a drop of the rain: drawn out over as far as it goes past the eye in one look; never thinner than can be seen, and
        // then longer by as much; the fainter for how much wider it is drawn than it is, and for how fast it crosses the picture. (It stands for nothing but itself, so a far one is faint:
        // it is held up by the root of that, or the edge of a roof thirty metres off would drip unseen.)
        //
        // And no shorter than half of how far it really goes in that look, whatever the setting for the length of the rain's drops says: the owner has those at a tenth, short specks that make
        // a rain by being thousands; one drop by itself as short as that was not seen at all.
        private const float LengthLeast = 0.5f;

        private static From Seen(in Live live, in RainDrops.Wanted want, Vector3 camera)
        {
            Vector3 past = live.Goes - camera;
            float away = live.At.Length(), speed = past.Length(), own = 0.0025f * want.Size * live.Size, least = RainDrops.LeastWide(want) * away;
            float length = RainDrops.DrawnOut(speed, Math.Max(want.Length, LengthLeast)), still = RainDrops.DrawnOut(live.Goes.Length(), Math.Max(want.Length, LengthLeast));
            float longer = MathHelper.Clamp(Math.Min(least / own, Math.Max(length, RainDrops.InOneLook(speed) * want.FarLong) / Math.Max(length, 1e-4f)), 1f, 100f);
            float wide = Math.Max(own, least * (float)Math.Pow(longer, -0.3));
            float shows = (float)Math.Sqrt(own / wide) / (float)Math.Sqrt(longer) * 0.85f * want.Shown * live.Shows;
            shows *= MathHelper.Clamp((still + 2f * own) / (length + 2f * own), 0.3f, 1f);
            return new From { At = live.At, Wide = wide, Go = speed > 0.02f ? past * (length * longer * 0.5f / speed) : Vector3.Zero, Shows = shows };
        }

        /// <summary>Lit. With everything on the compute stage that RainDrops.Find has there, and the frame of the falling drops.</summary>
        internal static void Light(DeviceContext context)
        {
            ComputeShaderStage card = context.ComputeShader;
            RainDrops.Lend(card, true);
            card.SetShaderResource(75, _fromView);
            card.SetUnorderedAccessView(5, _dripsInto);
            card.Set(_light);
            context.Dispatch((_handed + 63) / 64, 1, 1);
            card.SetUnorderedAccessView(5, null);
            card.SetShaderResource(75, null);
            RainDrops.Lend(card, false);
        }

        /// <summary>Drawn, over whatever picture is drawn into, with everything in place that RainDrops.Draw has there.</summary>
        internal static void Draw(DeviceContext context)
        {
            RainDrops.DrawWith(context, _strip);
            context.VertexShader.SetShaderResource(73, _dripsView);
            context.Draw(_handed * 6, 0);
            context.VertexShader.SetShaderResource(73, null);
            context.OutputMerger.SetBlendState(null);
        }

        /// <summary>Lets go of everything on the card.</summary>
        internal static void Release()
        {
            Drop(ref _dripsInto); Drop(ref _dripsView); Drop(ref _drips);
            Drop(ref _fromView); Drop(ref _from);
            Drop(ref _strip); Drop(ref _light);
            _device = null;
            _handed = 0;
        }

        private static void Drop<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }

    internal static unsafe partial class Sky
    {
        private static Vector3 _dripsCamera;        // how fast the camera goes, metres a second along the world's axes

        // Whether water drips from edges in sight on this frame; if so EdgeDrips.Lives has the drops, and the shaders are to hand.
        private static bool DripsWanted(Device device, in Constants data)
        {
            if (WeatherState.EdgeDrips <= 0f || EdgeDrips.Wet <= 0f || Faults.EdgeDrips.Stopped || Faults.Drops.Stopped)
            {
                EdgeDrips.LivesNow = 0;
                return false;
            }

            try
            {
                long started = Perf.Now();
                int live = EdgeDrips.Drop(FallShadow.Said, new Vector3(_fallsSide.X, _fallsSide.Y, _fallsSide.Z), new Vector3(_fallsNorth.X, _fallsNorth.Y, _fallsNorth.Z), new Vector3(_fallsUp.X, _fallsUp.Y, _fallsUp.Z),
                    new Vector3(data.Right.X, data.Right.Y, data.Right.Z), new Vector3(data.Up.X, data.Up.Y, data.Up.Z), -new Vector3(data.Back.X, data.Back.Y, data.Back.Z), new Vector2(data.Lens.X, data.Lens.Y));
                Perf.Took("draw: where the drips from edges are", started, 1.0);
                if (live == 0)
                    return false;
                if (!RainDrops.MadeFor(device))
                    DropsMake(device);
                if (!EdgeDrips.MadeFor(device))
                    EdgeDrips.Create(device, GustText);
                return RainDrops.MadeFor(device);
            }
            catch (Exception ex)
            {
                DripsStopped(ex);
                return false;
            }
        }

        // How wet the edges are (NoteFalls, each frame). `flow`: the way the rain falls, metres a second east, north and up.
        private static void DripsWeather(bool bare, Vector3 flow, Vector3 speed, Vector3 east, Vector3 north, Vector3 up, float seconds)
        {
            // (By the rain where the camera is: the edges that are drawn are within sixty metres. By hand, as the drops are.)
            float rain = bare ? 0f : WeatherState.DropsAuto ? WeatherState.StormHere * WeatherState.WaterShare : WeatherState.DropsHand * (1f - _flakes);
            bool thaws = !bare && (!WeatherState.DropsAuto || WeatherMap.HereWarmth > -1f);
            EdgeDrips.Weather(rain, GroundRecord.HereWet, thaws, flow, seconds);
            _dripsCamera = east * speed.X + north * speed.Y + up * speed.Z;
        }

        // An error in the drips stops them alone: the rain goes on. After RainDrops.Begin, with the compute stage as RainDrops.Find has it.
        private static bool DripsLight(DeviceContext context, in RainDrops.Wanted want)
        {
            try
            {
                EdgeDrips.Hand(context, want, _dripsCamera);
                EdgeDrips.Light(context);
                return true;
            }
            catch (Exception ex)
            {
                DripsStopped(ex);
                return false;
            }
        }

        private static void DripsStopped(Exception ex)
        {
            EdgeDrips.Stopped(ex);
            EdgeDrips.Release();
        }
    }
}
