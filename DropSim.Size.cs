using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // How large the water maps are ("Rain drop map size" on the PERFORMANCE page, PerfPage.DropMaps). The windows' nine and the visor's one go down by the same share.
    //
    // The drops themselves know nothing of it: they are worked out in metres, and are the same drops at every size of map. What changes is what a map can hold of them.
    // A small drop is about as wide as a pixel of the largest map already. Drawn as it is into a smaller one it falls between the pixels: fewer of the small
    // drops are seen at all, those that are bend the view a third to a half less, and trails break up. So at the smaller sizes, and only there, a drop is drawn into the map a little
    // differently: never narrower than a pixel can carry, a trifle narrower where it is wider than that (reading between pixels widens it again), and higher at its middle, by as
    // much as brings back, once read, the number, the extent and the slope that it has at full size (Shaped, below; the sums are in tools\drop-size-fit.js). It costs a few sums a drop on the processor and nothing on the card.
    internal static unsafe partial class DropSim
    {
        /// <summary>The metres a pixel of the windows' nearest maps covers, as they are now. For the shader.</summary>
        internal static float PixelNow => Period / (_main?.Resolution ?? Resolution);

        internal static int SizeAt(int full, int step) => step <= 0 ? full : (int)(full * PerfPage.DropMaps.Values[step] / Resolution / 4f + 0.5f) * 4;

        // Pixels across the windows' maps and the visor's; how many of them there are is said by the sets.
        private const int VisorResolution = 2048;

        /// <summary>What both sets of maps take on the card at a step, bytes.</summary>
        internal static long BytesAt(int step)
        {
            long glass = SizeAt(Resolution, step), visor = SizeAt(VisorResolution, step);
            return 4 * (glass * glass * Maps + visor * visor);
        }

        // ---- going over to another size --------------------------------------------------------------------------------------

        internal static bool TestPlain;       // (for comparing: drops drawn into the smaller maps as into the full ones)

        private const int Settles = 8;      // frames for which the slider has to have stood still: dragged across the steps, the maps are made anew once
        private const int Sharpest = 24;    // steps in which every map that is looked at has had its turn to be drawn afresh, the wider ones stepped every other time
        private static int _askedFor, _stood;

        /// <summary>The windows' maps were just made anew and are not all drawn afresh yet: steps are wanted, also while the game is paused.</summary>
        internal static bool Sharpening => _main != null && _main.Maps != null && _main.Sharpens > 0;

        /// <summary>
        /// Drawing thread, once a frame, after the drops have been moved on and before anything reads the maps, also while the game is paused. Maps of another size than the one
        /// that is set are made anew, one set of them a frame. What is in them goes over in the same frame, stretched to fit, so that nothing on the glass blinks; the drops
        /// are then drawn afresh, all that sit on a map at once, a map a step (Set.Anew): what is seen a quarter of a second later is what this size looks like, but for trails, which take four seconds to fade.
        /// The old ones are let go of in that frame, and the card is rid of them half a second later (GiveBack).
        /// Maps nobody is looking at (RestMain, RestVisor) are only let go of, and made at the new size when they are next wanted.
        /// </summary>
        internal static void Fit(Device device)
        {
            int step = PerfPage.At(PerfPage.DropMaps);
            if (step != _askedFor)
            {
                _askedFor = step;
                _stood = 0;
            }

            if (_stood < Settles)
            {
                _stood++;
                return;
            }

            // (Never in a frame that makes maps as well.)
            if (_device != null && ReferenceEquals(_device, device) && (!FitOne(_main, step) || !FitOne(_visor, step)))
                return;
            GiveBack(device);
        }

        // The driver keeps what is let go of, for the next thing that is made: without this the card held 397 MB after full, five sixths, two thirds, where 160 are in use (Windows'
        // own figure for the process; five seconds later it was the same). So once the windows' maps have been another size for half a second, and the card is done with the old ones, it is
        // told once to give back what nobody uses. That can hold the drawing up for a frame (1 to 9 ms in the tests, 26 in one with all the rest of the plugin), which is why nothing but a move of this row asks for it.
        private const int GivesBackAfter = 30;
        private static int _givesBack;

        private static void GiveBack(Device device)
        {
            if (_givesBack <= 0 || --_givesBack > 0)
                return;
            long started = Perf.Now();
            try
            {
                using (var card = device.QueryInterfaceOrNull<SharpDX.DXGI.Device3>())
                {
                    if (card == null)
                        return;
                    card.Trim();
                }

                Plugin.Log("Rain drop maps: the card's driver gave back what it had kept, in " + PerfTrace.Ms(Perf.Now() - started).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms.");
            }
            catch (Exception ex)
            {
                Plugin.Log("Rain drop maps: the card's driver could not be told to give back what it had kept: " + ex.Message);
            }
        }

        /// <summary>The same at once, for one set, whatever the slider has done. For the checks.</summary>
        internal static void FitNow(Set set) => FitOne(set, PerfPage.At(PerfPage.DropMaps));

        // False: this set was made anew just now (the other waits for the next frame).
        private static bool FitOne(Set set, int step)
        {
            if (set?.Maps == null || set.Resolution == SizeAt(set.Full, step))
                return true;
            if (ReferenceEquals(set, _main))
                _givesBack = GivesBackAfter;
            if (set.IdleSeconds > 0f)
            {
                ReleaseMaps(set);
                return true;
            }

            long started = Perf.Now();
            int was = set.Resolution;
            try
            {
                Resize(set, step);
                Plugin.Log("Rain drop maps, " + set.Name + ": from " + was + " to " + set.Resolution + " pixels across, " + ((long)set.Resolution * set.Resolution * set.SliceCount * 4 / 1000000) + " MB, in " + PerfTrace.Ms(Perf.Now() - started).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms.");
            }
            catch (Exception ex)
            {
                // (No room on the card for the old and the new at once, most likely. Everything is let go of and made at the size that is set at the next step, with room for one then:
                // the drops are laid out again as wet as the rain has made things. Only if that fails too do they stop. It cannot go round: maps made there are of the right size.)
                Release();
                Plugin.Log(set.Name + " drops: their maps could not be made anew at another size beside the old ones; both are let go of and they begin again. " + ex);
            }

            return false;
        }

        private static void Resize(Set set, int step)
        {
            Device device = _device;
            Texture2D old = set.Maps;
            RenderTargetView[] oldTargets = set.Targets;
            ShaderResourceView oldView = set.View;
            var slices = new ShaderResourceView[set.MapCount];
            try
            {
                MakeMaps(device, set, step);
                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.InputAssembler.InputLayout = null;
                _context.Rasterizer.State = _raster;
                _context.Rasterizer.SetViewport(0, 0, set.Resolution, set.Resolution);
                _context.OutputMerger.SetBlendState(null);
                _context.VertexShader.Set(_vsAll);
                _context.PixelShader.Set(_psCarry);
                _context.PixelShader.SetSampler(0, _sampler);
                for (int map = 0; map < set.MapCount; map++)
                {
                    if (set.Targets[map] == null)
                        continue;
                    // (One that nothing reads, or that is to be cleared anyway, begins clear.)
                    if (!set.Planes[map].Placed || set.Wipe[map])
                    {
                        _context.ClearRenderTargetView(set.Targets[map], new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                        continue;
                    }

                    var one = new ShaderResourceViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = ShaderResourceViewDimension.Texture2DArray };
                    one.Texture2DArray.MipLevels = 1;
                    one.Texture2DArray.FirstArraySlice = set.SliceOf(map);
                    one.Texture2DArray.ArraySize = 1;
                    slices[map] = new ShaderResourceView(device, old, one);
                    _context.OutputMerger.SetRenderTargets(set.Targets[map]);
                    _context.PixelShader.SetShaderResource(0, slices[map]);
                    _context.Draw(3, 0);
                    set.Anew[map] = true;
                    set.Sharpens = Sharpest;
                }

                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);
            }
            finally
            {
                for (int map = 0; map < slices.Length; map++)
                    Dispose(ref slices[map]);
                Dispose(ref oldView);
                foreach (RenderTargetView target in oldTargets)
                    target?.Dispose();
                Dispose(ref old);
            }
        }

        private const string CarrySource = @"
Texture2DArray Was : register(t0);
SamplerState Between : register(s0);
struct Whole { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
Whole VSAll(uint id : SV_VertexID)
{
    Whole o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv.x * 2.0 - 1.0, 1.0 - o.uv.y * 2.0, 0.0, 1.0);
    return o;
}
float4 PSCarry(Whole i) : SV_Target
{
    return Was.SampleLevel(Between, float3(i.uv, 0.0), 0);
}";

        private static VertexShader _vsAll, _vsDropSmall;
        private static PixelShader _psCarry, _psMovingSmall, _psRubSmall;

        // ---- a drop in a smaller map --------------------------------------------------------------------------------------------

        // Added to the text of the drops' shaders. `fit`: x how wide the drop is drawn against its true width, y the same of its trail (half of it, in the drop's own half-widths), z how much higher.
        // What is wiped and rubbed out goes by the true drop, or by the drawn one where that is wider.
        private const string SmallSource = @"
struct SmallOut { float4 pos : SV_Position; float2 loc : TEXCOORD0; float3 par : TEXCOORD1; float3 fit : TEXCOORD2; };
SmallOut VSDropSmall(DropIn i)
{
    DropOut d = VSDrop(i);
    uint three = (uint)(i.c.w + 0.5);
    SmallOut o;
    o.pos = d.pos;
    o.loc = d.loc;
    o.par = d.par;
    o.fit = float3(three & 255, (three >> 8) & 255, three >> 16) * 0.01;
    return o;
}
float ShapeSmall(SmallOut i, float wider)
{
    DropOut d;
    d.pos = i.pos;
    d.loc = i.loc / wider;
    d.par = i.par;
    return Shape(d);
}
float4 PSMovingSmall(SmallOut i) : SV_Target
{
    float wiped = ShapeSmall(i, max(i.fit.x, 1.0)), narrow = i.loc.y / i.fit.y;
    float along = i.loc.x < 0.0 ? i.loc.x / i.par.y : i.loc.x;
    return float4(saturate(1.0 - ShapeSmall(i, i.fit.x)) * max(i.par.x, 0.0) * i.fit.z, step(wiped, 1.25) * saturate(abs(i.par.x) * 8.0),
        saturate(1.0 - narrow * narrow) * step(along * along, 0.9) * i.par.z, 0.0);
}
float4 PSRubSmall(SmallOut i) : SV_Target
{
    clip(min(1.25 - ShapeSmall(i, max(i.fit.x, 1.0)), abs(i.par.x) * 8.0 - 0.3));
    return float4(0.0, 0.0, 0.0, 0.0);
}";

        /// <summary>
        /// How drops are drawn into maps of one of the smaller sizes. The numbers were found by drawing single drops and single trails, of every size and at every place between the pixels, into
        /// a map of today's size and into the smaller one, reading both as the glass does, and looking for the width and height which give the same extent, the same sum of slopes and
        /// the same share of drops that are seen at all (tools\drop-size-fit.js). They go by how many pixels of the map the drop is from its middle to its edge.
        /// </summary>
        internal sealed class Shaped
        {
            private const float Finest = 16f, Least = 0.58f, LeastTrail = 0.5f;
            private const int Places = 97;
            private static readonly float[] SitAt = { 0f, 0.3f, 0.45f, 0.6f, 0.9f, 1.3f, 1.7f, 2.7f, 6f }, RunAt = { 0f, 0.2f, 0.35f, 0.5f, 0.7f, 0.9f, 1.1f, 1.4f, 2.5f, 6f };
            private static readonly float[][] SitHigh =
            {
                new[] { 0.85f, 0.85f, 0.95f, 1.15f, 1.5f, 1.35f, 1.2f, 1.1f, 1f },
                new[] { 0.8f, 0.8f, 0.95f, 1.3f, 1.95f, 1.7f, 1.4f, 1.2f, 1f },
                new[] { 0.7f, 0.7f, 0.95f, 1.8f, 2.2f, 2.1f, 1.6f, 1.25f, 1f },
            };
            private static readonly float[][] RunHigh =
            {
                new[] { 0.8f, 0.8f, 0.9f, 1.1f, 1.2f, 1.2f, 1.15f, 1.1f, 1f, 1f },
                new[] { 0.8f, 0.8f, 1f, 1.3f, 1.6f, 1.45f, 1.3f, 1.2f, 1.05f, 1f },
                new[] { 0.8f, 0.8f, 1.1f, 1.6f, 1.85f, 1.95f, 1.7f, 1.4f, 1.15f, 1f },
            };
            private static readonly float[] Narrower = { 0.11f, 0.21f, 0.30f };
            // What a trail gets of that. It takes seconds to fade, so what is higher is also longer there: measured with overlay-check.ps1 -Only drop-sizes, so that trails cover what they do at full.
            private static readonly float[] TrailHigh = { 0.91f, 0.79f, 0.76f };

            private readonly float _pixels, _less, _trail;
            private readonly float[] _sits = new float[Places], _runs = new float[Places];

            internal Shaped(int step, int pixels)
            {
                int row = Math.Min(step, Narrower.Length) - 1;
                _pixels = pixels;
                _less = Narrower[row];
                _trail = TrailHigh[row];
                for (int n = 0; n < Places; n++)
                {
                    _sits[n] = Between(SitAt, SitHigh[row], n / Finest);
                    _runs[n] = Between(RunAt, RunHigh[row], n / Finest);
                }
            }

            private static float Between(float[] at, float[] value, float x)
            {
                int n = 1;
                while (n < at.Length - 1 && x > at[n]) n++;
                return MathHelper.Lerp(value[n - 1], value[n], MathHelper.Clamp((x - at[n - 1]) / (at[n] - at[n - 1]), 0f, 1f));
            }

            private static float Read(float[] table, float across)
            {
                float at = across * Finest;
                int n = (int)at;
                return n >= Places - 1 ? table[Places - 1] : table[n] + (table[n + 1] - table[n]) * (at - n);
            }

            /// <summary>A sitting drop: its half-width in the map's own units, and its height.</summary>
            internal void Sit(ref float half, ref float height)
            {
                float across = half * _pixels;
                half = Math.Max(across - _less, Least) / _pixels;
                height = Math.Min(height * Read(_sits, across), 1f);
            }

            /// <summary>A moving drop, or a piece of the path behind one.</summary>
            internal void Run(ref Instance o)
            {
                float across = Math.Max(o.Wide / o.LocY * _pixels, 0.05f), trail = across * 0.42f;
                float wide = Math.Min(Math.Max(across - _less, Least) / across, 2.5f), line = Math.Min(Math.Max(trail - _less, LeastTrail) / across, 2.5f);
                float room = Math.Max(1f, Math.Max(wide, line / o.LocY));
                o.Trail *= Read(_runs, trail) * _trail;
                o.Pad = Hundredths(wide) + 256f * Hundredths(line) + 65536f * Hundredths(Read(_runs, across));
                o.Long *= room;
                o.Wide *= room;
                o.LocX *= room;
                o.LocY *= room;
            }

            private static float Hundredths(float value) => (int)(value * 100f + 0.5f);
        }
    }
}
