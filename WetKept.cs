using System;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// "Wetness and rain shelter" on the PERFORMANCE page (PerfPage.WetPixels): where the rain lands on blocks, and where their puddles are, worked out anew for a half or a
    /// quarter of the pixels in each frame and taken over from the last frame's picture for the others (Shaders\Overlay.hlsli, WS_HadWet, which says how a place is found there
    /// and when it is not taken). This is what the shader needs for it: two pictures by turns, one that is read and one that is drawn as a fourth colour target beside the game's
    /// own three, and where every thing was in the last frame.
    ///
    /// At "every frame" there are no pictures, nothing is bound, and the shader goes the way it always went.
    /// </summary>
    internal static unsafe class WetKept
    {
        internal const int Slot = 83;               // Overlay.hlsli, WS_KeptWet
        internal const int Things = 1 + Scene.MaxEntries;
        private const double KeepSeconds = 20.0;    // the pictures are let go when they have not been wanted for so long: the test in the game asks for them a second at a time

        // The fourth colour target of the shaders that draw blocks. (ShaderOverride adds it after the game's own writer and the foliage marker, which it keeps. Not the
        // skinned and the terrain's: they do not keep anything. With nothing bound there what is written goes nowhere.)
        internal const string Output = @"
#if defined(WS_KEEPS_WET) && !defined(CUSTOM_DEPTH) && !defined(STATIC_DECAL)
#include <GBuffer/GBufferWrite.hlsli>
struct WS_KeptOutput
{
    float4 gbuffer0 : SV_Target0;
    float4 gbuffer1 : SV_Target1;
    float4 gbuffer2 : SV_Target2;
    float2 kept : SV_Target3;
};
void WS_WriteKept(out WS_KeptOutput result, float3 color, float metal, float gloss, float3 normal,
                  float ao, float emissive, uint coverage, uint lod)
{
    GbufferOutput original;
    GbufferWrite(original, color, metal, gloss, normal, ao, emissive, coverage, lod);
    result.gbuffer0 = original.gbuffer0;
    result.gbuffer1 = original.gbuffer1;
    result.gbuffer2 = original.gbuffer2;
    result.kept = wsWetKept;
}
#undef GbufferWrite
#define GbufferWrite WS_WriteKept
#define GbufferOutput WS_KeptOutput
#endif
";

        /// <summary>One frame: from where it was seen, and where everything stood in it.</summary>
        internal sealed class Seen
        {
            public bool Valid;
            public Vector3D Camera;
            public Matrix ViewProjection;           // from a place counted from the camera to the picture, times how far off it is
            public int Count;
            public readonly long[] Ids = new long[Scene.MaxEntries];
            public readonly MatrixD[] WorldInv = new MatrixD[Scene.MaxEntries];
            public readonly Vector3D[] From = new Vector3D[Scene.MaxEntries];       // where the camera was when the thing was where this has it

            public void Take(Scene.Frame frame, Vector3D camera, in Matrix viewProjection)
            {
                Valid = true;
                Camera = camera;
                ViewProjection = viewProjection;
                Count = Math.Min(frame.Count, Scene.MaxEntries);
                for (int n = 0; n < Count; n++)
                {
                    ref Scene.Entry entry = ref frame.Entries[n];
                    Ids[n] = entry.Id;
                    WorldInv[n] = entry.WorldInv;
                    From[n] = entry.Rides ? frame.CameraThen : camera;
                }
            }
        }

        // The picture being drawn now, for whichever thread begins a pass: put in place whole, and never changed after.
        private sealed class Now
        {
            public object Main;
            public DepthStencilView Depth;
            public RenderTargetView[] Targets;
            public ShaderResourceView Before;
        }

        private static readonly Texture2D[] Pictures = new Texture2D[2];
        private static readonly ShaderResourceView[] Views = new ShaderResourceView[2];
        private static readonly RenderTargetView[] Targets = new RenderTargetView[2];
        private static int _wide, _high, _at;
        private static Seen _now = new Seen(), _then = new Seen();
        private static volatile Now _drawing;
        private static int _binds;                  // how many passes the picture being drawn was bound to
        private static long _wanted;
        private static volatile bool _failed;
        private static Func<Matrix> _viewProjection;

        /// <summary>
        /// Once a frame, on the drawing thread, after the shaders' numbers are put together and before anything is drawn: says what of the wet is to be worked out in this
        /// frame, and has the picture ready that it is handed on in.
        /// </summary>
        internal static void Frame(Device device, float* extra, Scene.Frame frame, Vector3D camera)
        {
            _drawing = null;
            int every = _failed ? 1 : (int)(PerfPage.Value(PerfPage.WetPixels) + 0.5f);
            if (every < 2 || extra[7] <= 0.001f)
            {
                _then.Valid = false;
                if (Pictures[0] != null && Seconds(_wanted) > KeepSeconds)
                    Drop();
                return;
            }

            try
            {
                _wanted = Stopwatch.GetTimestamp();
                if (!RainPixels.MainTargets(out object main, out RenderTargetView[] three, out DepthStencilView depth))
                {
                    _then.Valid = false;
                    return;
                }

                Texture2DDescription size;
                using (var picture = three[0].ResourceAs<Texture2D>())
                    size = picture.Description;
                if (size.SampleDescription.Count != 1 || size.ArraySize != 1)
                {
                    _then.Valid = false;
                    return;
                }

                if (Pictures[0] == null || size.Width != _wide || size.Height != _high)
                {
                    Drop();
                    Make(device, size.Width, size.Height);
                    _then.Valid = false;
                }

                // (Drawn for a frame that no pass took it in: what is there is from before.)
                if (Volatile.Read(ref _binds) == 0)
                    _then.Valid = false;
                Volatile.Write(ref _binds, 0);

                _at = 1 - _at;
                if (_viewProjection == null)
                    _viewProjection = FindViewProjection();
                _now.Take(frame, camera, _viewProjection());
                Lay(extra, every, _now, _then);
                Seen keep = _then;
                _then = _now;
                _now = keep;

                // (Emptied first: a place that nothing keeps its wet on has nothing there in the next frame.)
                device.ImmediateContext.ClearRenderTargetView(Targets[_at], new RawColor4());
                _drawing = new Now { Main = main, Depth = depth, Targets = new[] { three[0], three[1], three[2], Targets[_at] }, Before = Views[1 - _at] };
            }
            catch (Exception ex)
            {
                extra[GroundRow1 + 3] = 0f;
                Stop(ex);
                Drop();
            }
        }

        // An error stops this alone: the wet is worked out in every frame from then on. (From whatever thread; the pictures are let go by the drawing thread, in Frame.)
        private static void Stop(Exception ex)
        {
            _drawing = null;
            if (_failed)
                return;
            _failed = true;
            Plugin.Log("Keeping wetness from frame to frame stopped: it is worked out in every frame again. " + ex);
        }

        private const int GroundRow1 = 12, GroundRow2 = 16;     // of the shaders' numbers (ShelterFeed.Fill)

        /// <summary>Tells the shader how it goes in this frame: everything is worked out anew every so many frames, and where all was in the last one, if there is one to go by.</summary>
        internal static void Lay(float* extra, int every, Seen now, Seen then)
        {
            extra[GroundRow1 + 3] = every;
            extra[GroundRow2 + 3] = then.Valid ? 1f : 0f;
            float* rows = extra + ShelterFeed.LandIndex + 12;
            for (int n = 0; n < Things * 12; n++)
                rows[n] = 0f;
            if (!then.Valid)
                return;

            // What stands still: it is the camera that went.
            if ((now.Camera - then.Camera).LengthSquared() < 100.0 * 100.0)
                Put(rows, MatrixD.CreateTranslation(now.Camera - then.Camera), then.ViewProjection);

            for (int n = 0; n < now.Count; n++)
            {
                int had = Array.IndexOf(then.Ids, now.Ids[n], 0, then.Count);
                if (had < 0)
                    continue;

                // From the camera now, to the thing's own metres, to the camera then.
                MatrixD world = MatrixD.Invert(then.WorldInv[had]), goes = now.WorldInv[n] * world;
                // (A thing under way that the camera does not ride on is drawn a little on from where it is said to be, by another step in every frame: it could be off by a
                // good many pixels. So it keeps nothing.)
                bool rides = now.From[n] != now.Camera;
                Vector3D middle = world.Translation;
                if (!rides && (Vector3D.Transform(middle, goes) - middle).LengthSquared() + (Vector3D.TransformNormal(Vector3D.One, goes) - Vector3D.One).LengthSquared() * 100.0 > 0.01 * 0.01)
                    continue;

                Put(rows + (1 + n) * 12, MatrixD.CreateTranslation(now.From[n]) * goes * MatrixD.CreateTranslation(-then.From[had]), then.ViewProjection);
            }
        }

        private static void Put(float* into, in MatrixD goes, in Matrix picture)
        {
            var all = (Matrix)goes * picture;
            into[0] = all.M11; into[1] = all.M21; into[2] = all.M31; into[3] = all.M41;
            into[4] = all.M12; into[5] = all.M22; into[6] = all.M32; into[7] = all.M42;
            into[8] = all.M14; into[9] = all.M24; into[10] = all.M34; into[11] = all.M44;
        }

        /// <summary>A pass that draws into the game's own surfaces has begun, on whatever thread: gives it the fourth target and the last picture.</summary>
        internal static void Attach(Func<object, DeviceContext> of, object owner, object buffer)
        {
            Now its = _drawing;
            if (its == null || !ReferenceEquals(buffer, its.Main))
                return;
            try
            {
                DeviceContext context = of(owner);
                if (context == null)
                    return;
                context.OutputMerger.SetTargets(its.Depth, its.Targets);
                context.PixelShader.SetShaderResource(Slot, its.Before);
                Interlocked.Increment(ref _binds);
            }
            catch (Exception ex)
            {
                Stop(ex);
            }
        }

        /// <summary>A frame begins, on the drawing thread: no pass is given the targets of the frame before. (They are the game's own too, which it lets go when the size of its
        /// picture changes; and a frame that stops short of <see cref="Frame"/> would hand the same picture round for ever.)</summary>
        internal static void Rest() => _drawing = null;

        /// <summary>Whether a pass has anything to be given (asked before the pass's own context is looked up).</summary>
        internal static bool Wants => _drawing != null;

        private static double Seconds(long since) => (Stopwatch.GetTimestamp() - since) / (double)Stopwatch.Frequency;

        private static Func<Matrix> FindViewProjection()
        {
            FieldInfo environment = AccessTools.Field(AccessTools.TypeByName("VRageRender.MyRender11"), "Environment");
            FieldInfo matrices = AccessTools.Field(environment.FieldType, "Matrices");
            FieldInfo wanted = AccessTools.Field(matrices.FieldType, "ViewProjectionAt0");
            return Expression.Lambda<Func<Matrix>>(Expression.Field(Expression.Field(Expression.Field(null, environment), matrices), wanted)).Compile();
        }

        private static void Make(Device device, int wide, int high)
        {
            _wide = wide;
            _high = high;
            for (int n = 0; n < 2; n++)
            {
                Pictures[n] = GpuMemory.Made(Picture(device, wide, high), "WetKept.picture");
                Views[n] = new ShaderResourceView(device, Pictures[n]);
                Targets[n] = new RenderTargetView(device, Pictures[n]);
            }
        }

        internal static Texture2D Picture(Device device, int wide, int high)
        {
            return new Texture2D(device, new Texture2DDescription
            {
                Width = wide, Height = high, MipLevels = 1, ArraySize = 1, Format = Format.R16G16_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });
        }

        private static void Drop()
        {
            _drawing = null;
            _then.Valid = false;
            for (int n = 0; n < 2; n++)
            {
                Targets[n]?.Dispose();
                Views[n]?.Dispose();
                Pictures[n]?.Dispose();
                Targets[n] = null;
                Views[n] = null;
                Pictures[n] = null;
            }
        }

        /// <summary>With everything else that goes to the shaders (ShelterFeed.Dispose).</summary>
        internal static void Release()
        {
            Drop();
            _failed = false;
        }
    }
}
