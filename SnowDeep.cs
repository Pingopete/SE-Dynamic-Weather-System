using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static partial class WeatherState
    {
        // Lying snow with real shape on the ground (SnowDeep.cs). Off, nothing of it runs and nothing is held for it. The rest: 1 = natural.
        public static bool Snow3D = false;
        public static float Snow3DDepth = 1f;       // how deep it lies
        public static float Snow3DOwn = 25f;        // how much of it there is on the planet's own snow, under what falls, cm
        public static float Snow3DPrints = 1f;      // how deep feet, wheels and landing gear press it
        public static float Snow3DDrifts = 1f;      // how much wind and what stands about shape it
        public static float Snow3DRelief = 1f;      // how high the shapes stand that the weather gives its surface (Shaders\SnowFace.hlsli)
        public static float Snow3DLight = 1f;       // how much light comes through its edges
        public static float Snow3DFar = 1f;         // how far off it has shape
    }

    /// <summary>One frame of the 3D snow: where its frame of measure stands, where the camera is in it, what the owner has set. Made anew each frame and never changed after: any thread may read it.</summary>
    internal sealed class SnowFrame
    {
        public long Number;             // counts up by one a frame
        public int Laid;                // rises when the frame of measure is laid anew: every map is then void, and so is every place kept in frame metres
        public long Planet;             // PlanetFacts.Key
        public Vector3D Middle;         // the planet's centre, in the world
        public Vector3D Origin;         // where the frame of measure begins, in the world, on the level of the ground
        public Vector3 East, North, Up; // its axes, in the world
        public Vector2 Shift;           // what is added to a place in it for patterns that have to lie as they lay in the frame before (whose axes it goes on with, turned only as far as up has turned)
        public Vector3D Camera;         // in the world
        public Vector3 Eye;             // the same, in frame metres
        public float Seconds;           // since the frame before, 0.1 at most; 0 while the game stands still
        public float Runs;              // seconds the snow has run, to 1000 and round
        public Matrix View, Projection; // the game's own for this frame, with the camera at nothing
        public Vector3 Sun;             // the way to the sun, in the world
        public int Wide, Tall;          // the game's picture, pixels
        public float Fade;              // how far the sheet has come up, 0 to 1
        public float Depth, Prints, Drifts, Light, Far;     // the owner's dials
        public float Relief = 1f;       // and that of the shapes of its surface

        public Vector3 In(Vector3D world)
        {
            Vector3 off = (Vector3)(world - Origin);
            return new Vector3(Vector3.Dot(off, East), Vector3.Dot(off, North), Vector3.Dot(off, Up));
        }

        public Vector3 WayIn(Vector3 way) => new Vector3(Vector3.Dot(way, East), Vector3.Dot(way, North), Vector3.Dot(way, Up));
        public Vector3D Out(Vector3 place) => Origin + (Vector3D)(East * place.X + North * place.Y + Up * place.Z);
    }

    /// <summary>The numbers of a frame as the shaders have them (cbuffer Snow3d, Shaders\SnowDeep.hlsli, line for line). Each part writes its own rows in its Fill.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SnowNumbers
    {
        public Matrix Clip, Back;
        public Vector4 Eye, Right, Above, Ahead, East, North, Up, Screen, Have, Dials, Fade;
        public Vector4 Sun, SunLight, Look, Ends;       // drawing
        public Vector4 Wind;                            // prints and drifts
        public Vector4 Ground0, Ground1, Ground2, Ground3, Ground4;     // ground
        public Vector4 SpareGround, SpareDraw, SpareLies, SparePrints;
    }

    /// <summary>
    /// Lying snow with real shape: a sheet of its own over the ground the game draws, that stands as high as snow has fallen, with prints, drifts and light through its edges.
    /// docs-research/refactor/snow3d/CONTRACT.md is the plan of it: what the four parts hand each other, and when each runs.
    ///
    ///   SnowDeepGround.cs   how high the ground stands
    ///   SnowDeepLies.cs     how much snow lies where
    ///   SnowDeepPrints.cs   feet, wheels, landing gear; drifts
    ///   SnowDeepCarve.cs    the trails of what goes through it, by its own shape
    ///   SnowDeepDraw.cs     the finished heights, the sheet, its shadow and the light through it
    ///
    /// This file has what is common to them: the switch, the frame of measure, the hooks into the game's own frame, and that an error stops the snow and nothing else.
    ///
    /// Off, or with no snow near by, each hook is one look at a flag. The maps are made when there is snow about and let go of again half a minute after there is none, or at once when it is switched off.
    /// </summary>
    internal static class SnowDeep
    {
        private const float TiltMost = 0.03f;       // how far off upright the frame's up may come to be, radians: a little under two degrees
        private const float FarMost = 1000f;        // metres from its origin at the most (a float still has a tenth of a millimetre there)
        private const float HighMost = 160f;        // metres over the ground from which on no shape is seen any more
        private const double KeepSeconds = 30.0;    // the maps are held so long after the last snow
        private const float FadeSeconds = 0.6f;
        private const float Looks = 1.5f;           // seconds that the blocks near by are given to be seen, before any snow stands

        private static readonly object Gate = new object();
        private static SnowFrame _now;              // the frame that is being drawn, or null: nothing of the snow runs
        private static bool _held;                  // something is held on the card, or the sheet is still on its way down
        private static bool _drawn;                 // the sheet went into this frame's pictures
        private static long _number, _ticks, _wantedTicks;
        private static int _laid;
        private static float _fade, _runs, _awake;
        private static Buffer _numbers;
        private static Device _device;
        private static Task _building;
        private static volatile string _buildFault;
        private static string _why = "off";

        /// <summary>The frame being drawn, for any thread; null while nothing of the snow runs. (The game's thread reads that of the frame before.)</summary>
        internal static SnowFrame Now => Volatile.Read(ref _now);

        /// <summary>Whether it is switched on and not stopped: what the game's thread goes by.</summary>
        internal static bool On => WeatherState.Snow3D && !Faults.Snow3D.Stopped;

        /// <summary>The numbers of this frame on the card (register b0 of every shader of the snow).</summary>
        internal static Buffer Numbers => _numbers;

        // ---- the switch and the hooks ------------------------------------------------------------------------------

        private static Func<RenderTargetView[]> _surfaces;
        private static Func<DepthStencilView> _depth;
        private static Func<RenderTargetView> _lit;
        private static Func<int> _samples;
        private static bool _hooked, _keeps;

        /// <summary>The game's three pictures of surfaces and its depth, to be drawn into (AfterGeometry), and the picture of light (Through).</summary>
        internal static RenderTargetView[] Surfaces => _surfaces?.Invoke();
        internal static DepthStencilView Depth => _depth?.Invoke();
        internal static RenderTargetView Lit => _lit?.Invoke();

        public static void Apply(Harmony harmony)
        {
            try
            {
                Type gbuffer = AccessTools.TypeByName("VRage.Render11.Resources.MyGBuffer"), stencil = AccessTools.TypeByName("VRage.Render11.Resources.IDepthStencil"),
                    into = AccessTools.TypeByName("VRage.Render11.Resources.IRtvBindable"), deep = AccessTools.TypeByName("VRage.Render11.Resources.IDsvBindable");
                Expression main = Expression.Field(null, AccessTools.Field(gbuffer, "Main"));
                _surfaces = Expression.Lambda<Func<RenderTargetView[]>>(Expression.Field(main, AccessTools.Field(gbuffer, "GbufferRtvs"))).Compile();
                _depth = Expression.Lambda<Func<DepthStencilView>>(Expression.Property(Expression.Convert(Expression.Property(Expression.Property(main, AccessTools.Property(gbuffer, "DepthStencil")),
                    AccessTools.Property(stencil, "Dsv")), deep), AccessTools.Property(deep, "Dsv"))).Compile();
                _lit = Expression.Lambda<Func<RenderTargetView>>(Expression.Property(Expression.Convert(Expression.Property(main, AccessTools.Property(gbuffer, "LBuffer")), into), AccessTools.Property(into, "Rtv"))).Compile();
                _samples = Expression.Lambda<Func<int>>(Expression.Property(main, AccessTools.Property(gbuffer, "SamplesCount"))).Compile();

                // When all that is solid is in the game's pictures of surfaces and its depth, and before anything has been read from them: its copy of the ways things face, its decals, its grass, the
                // corners it darkens, its light (MyRenderScheduler.Done). On the drawing thread, on the immediate context. (Low: after the mark for the card's clock that hangs on the same place.)
                Type geometry = AccessTools.TypeByName("VRage.Render11.GeometryStage2.Rendering.MyGeometryRenderer");
                MethodInfo done = geometry == null ? null : AccessTools.DeclaredMethod(geometry, "DoneFrame", Type.EmptyTypes);
                if (done == null)
                    throw new MissingMethodException("MyGeometryRenderer", "DoneFrame");
                harmony.Patch(done, postfix: new HarmonyMethod(typeof(SnowDeep), nameof(AfterGeometry)) { priority = Priority.Low });
                SnowDeepLies.EmptiedTo = SnowDeepCarve.Emptied;
                _hooked = true;
            }
            catch (Exception ex)
            {
                _hooked = false;
                Plugin.Log("3D snow: the game's pictures of surfaces cannot be drawn into here (" + ex.Message + "); snow on the ground stays painted.");
            }
        }

        // ---- the game's own thread ---------------------------------------------------------------------------------

        /// <summary>Once an update, on the game's thread, after the ground record (Plugin.Update).</summary>
        public static void Update()
        {
            // (Switched off, nothing is kept but how deep the snow lies, which the ground record has: prints, tracks and trails are let go of.)
            if (_keeps && !WeatherState.Snow3D)
            {
                SnowDeepPrints.Reset();
                SnowDeepCarve.Forget();
            }

            _keeps = WeatherState.Snow3D;
            if (!_keeps)
                SnowDeepCarve.Off();
            if (!WeatherState.Snow3D || !_hooked || Faults.Holds(Faults.Snow3D))
                return;
            try
            {
                SnowDeepLies.Update();
            }
            catch (Exception ex)
            {
                Stopped(ex, "how much lies");
            }

            SnowDeepCarve.Update();
            if (Faults.Holds(Faults.SnowPrints))
                return;
            try
            {
                Faults.Trip(Faults.SnowPrints);
                SnowDeepPrints.Update();
            }
            catch (Exception ex)
            {
                Plugin.Log("Prints and drifts in the snow stopped. " + Faults.Stop(Faults.SnowPrints, ex) + " " + ex);
            }
        }

        // ---- the drawing thread ------------------------------------------------------------------------------------

        /// <summary>
        /// Once a frame, before the game draws or records anything of it (ShelterFeed.OnFrame), on the drawing thread: the frame of measure, the numbers, and what each part has to do to its map. The
        /// immediate context may be left in any state: the game clears its own right after.
        /// </summary>
        public static void OnFrame(Vector3D camera)
        {
            _drawn = false;
            if (!WeatherState.Snow3D && !_held)
                return;
            if (_held && _device != null)
                SnowDeepStands.Begin(_device.ImmediateContext);
            long started = Perf.Now();
            try
            {
                bool runs = WeatherState.Snow3D && _hooked && !Faults.Holds(Faults.Snow3D);
                if (!runs && WeatherState.Snow3D)
                {
                    LetGo();
                    _why = !_hooked ? "not possible in this version of the game" : Faults.Says(Faults.Snow3D);
                    return;
                }

                if (runs)
                    Faults.Trip(Faults.Snow3D);
                Device device = ShelterFeed.CurrentDevice();
                if (device == null)
                    return;
                if (!ReferenceEquals(device, _device))
                {
                    LetGo();
                    _device = device;
                }

                PlanetFacts planet = Wanted(camera, runs);
                long ticks = System.Diagnostics.Stopwatch.GetTimestamp();
                if (planet != null)
                    _wantedTicks = ticks;
                if (!_held && planet == null)
                    return;
                if (planet == null && _fade <= 0f)
                {
                    // Gone down. Switched off it all goes at once; with only no snow about it is kept for a while.
                    Volatile.Write(ref _now, null);
                    if (!runs || (ticks - _wantedTicks) / (double)System.Diagnostics.Stopwatch.Frequency > KeepSeconds)
                        LetGo();
                    return;
                }

                if (!Built() || !Visor.Camera(out Matrix view, out Matrix projection))
                    return;
                _held = true;
                float seconds = _ticks == 0 ? 0f : (float)Math.Min((ticks - _ticks) / (double)System.Diagnostics.Stopwatch.Frequency, 0.1);
                _ticks = ticks;
                SnowFrame frame = Placed(planet, camera, view, projection, seconds, Paused());
                using (var picture = ShelterFeed.SceneDepth()?.ResourceAs<Texture2D>())
                {
                    if (picture == null)
                        return;
                    frame.Wide = picture.Description.Width;
                    frame.Tall = picture.Description.Height;
                }

                Step(device, device.ImmediateContext, frame);
            }
            catch (Exception ex)
            {
                Stopped(ex, "a frame");
            }
            finally
            {
                Perf.Took("draw: 3D snow, its maps", started, 1.0);
            }
        }

        // Which planet's ground snow may lie on round the camera, or null: none near enough to have a shape, or nowhere to have one.
        private static PlanetFacts Wanted(Vector3D camera, bool runs)
        {
            if (!runs)
            {
                _why = "off";
                return null;
            }

            PlanetFrame planets = Planets.Now;
            PlanetFacts planet = planets != null && planets.OnSkyPlanet ? planets.Sky : null;
            if (planet == null || !WeatherState.TerrainEnabled)
            {
                _why = planet == null ? "no planet with weather here" : "\"On terrain too\" is off";
                return null;
            }

            if (_samples() > 1)
            {
                _why = "not with several samples to a pixel (the game's anti-aliasing)";
                return null;
            }

            double from = (camera - planet.Centre).Length();
            if (from > planet.MaxRadius + HighMost || from < planet.MinRadius - 50f || SnowDeepLies.EyeHigh > HighMost)
            {
                _why = "too high up";
                return null;
            }

            if (SnowDeepLies.Most < 0.004f)
            {
                _why = "no snow lies near by";
                return null;
            }

            return planet;
        }

        // This frame's place in the frame of measure. That stands still in the world: it is laid anew only once the camera is so far from its origin that its up is two degrees off. The drawing goes
        // on with what it has by the old one until all is made for the new (SnowDeepDraw.Keep); after a jump there is nothing to go on with, and the sheet comes up out of the painted snow.
        private static SnowFrame Placed(PlanetFacts planet, Vector3D camera, Matrix view, Matrix projection, float seconds, bool paused)
        {
            SnowFrame had = _now;
            bool anew = had == null, jumped = anew;
            if (had != null && planet != null)
            {
                Vector3 eye = had.In(camera);
                double across = Math.Sqrt((double)eye.X * eye.X + (double)eye.Y * eye.Y), may = Math.Min(FarMost, planet.Radius * (double)TiltMost);
                // (Laid anew at once: what was laid before goes on being drawn until the new is ready, SnowDeepDraw.Keep.)
                anew = had.Planet != planet.Key || across > may;
                jumped = had.Planet != planet.Key || across > may + 300.0;
            }

            var frame = new SnowFrame
            {
                Number = ++_number, Camera = camera, View = view, Projection = projection, Sun = Planets.Now.Sun, Seconds = paused ? 0f : seconds,
                Depth = MathHelper.Clamp(WeatherState.Snow3DDepth, 0f, 4f), Prints = MathHelper.Clamp(WeatherState.Snow3DPrints, 0f, 4f), Drifts = MathHelper.Clamp(WeatherState.Snow3DDrifts, 0f, 4f),
                Light = MathHelper.Clamp(WeatherState.Snow3DLight, 0f, 4f), Far = MathHelper.Clamp(WeatherState.Snow3DFar, 0.1f, 4f),
                Relief = MathHelper.Clamp(WeatherState.Snow3DRelief, 0f, 2f),
            };
            if (anew && planet != null)
            {
                Lay(frame, planet.Key, planet.Centre, camera, jumped ? null : had);
                if (jumped || _fade <= 0f || !SnowDeepDraw.Keep(_device, _device.ImmediateContext, had))
                {
                    SnowDeepDraw.Drop();
                    _fade = 0f;
                }
            }
            else
            {
                frame.Laid = had.Laid; frame.Planet = had.Planet; frame.Middle = had.Middle; frame.Origin = had.Origin; frame.East = had.East; frame.North = had.North; frame.Up = had.Up; frame.Shift = had.Shift;
            }

            frame.Eye = frame.In(camera);
            // (When it has only just begun, what stands about has not been looked at yet: for a moment there would be snow in every room.)
            _awake += seconds;
            bool up = planet != null && (Ready && _awake > Looks || SnowDeepDraw.Holds);
            _fade = MathHelper.Clamp(_fade + (up ? seconds : -seconds) / FadeSeconds, 0f, 1f);
            frame.Fade = _fade * _fade * (3f - 2f * _fade);
            _runs = (_runs + frame.Seconds) % 1000f;
            frame.Runs = _runs;
            return frame;
        }

        /// <summary>The frame of measure with its origin where the camera is: up is away from the planet's middle, north towards its pole. After another (`had`) its axes go on from that one's, so that what is cut by them lies as it did. (The planet's own axes are the world's: the game's planets do not turn.)</summary>
        internal static void Lay(SnowFrame frame, long planet, Vector3D middle, Vector3D camera, SnowFrame had = null)
        {
            Vector2 on = Vector2.Zero;
            if (had != null)
            {
                // (By whole cells of the coarsest map: near by every map's cells then lie where they lay, and steep edges look the same.)
                Vector3 at = had.In(camera);
                on = new Vector2((float)Math.Round(at.X / 4f), (float)Math.Round(at.Y / 4f)) * 4f;
                camera = had.Out(new Vector3(on, at.Z));
            }

            Vector3 up = Vector3.Normalize((Vector3)(camera - middle)), pole = Math.Abs(up.Y) > 0.999f ? Vector3.Right : Vector3.Up;
            frame.Laid = ++_laid;
            frame.Planet = planet;
            frame.Middle = middle;
            frame.Origin = camera;
            frame.Up = up;
            frame.East = Vector3.Normalize(Vector3.Cross(pole, up));
            frame.Shift = Vector2.Zero;
            if (had != null)
            {
                frame.East = Vector3.Normalize(had.East - up * Vector3.Dot(had.East, up));
                frame.Shift = had.Shift + on;
                // (Many kilometres on a number no longer tells a centimetre: once in a long flight the patterns begin anew.)
                if (Math.Abs(frame.Shift.X) + Math.Abs(frame.Shift.Y) > 8000f)
                    frame.Shift = Vector2.Zero;
            }

            frame.North = Vector3.Cross(up, frame.East);
        }

        // (All that the sheet cannot be without. Prints and drifts it can: it only waits a little for the first ones, so that none grow before one's eyes.)
        private static bool Ready => SnowDeepGround.Ready && SnowDeepLies.Ready && SnowDeepDraw.Ready && PrintsReady;
        internal static bool PrintsReady => SnowDeepPrints.Ready || Faults.Holds(Faults.SnowPrints);

        private static bool Paused()
        {
            try { return Sandbox.Game.World.MySession.Static != null && Sandbox.MySandboxGame.IsPaused; }
            catch { return false; }
        }

        /// <summary>
        /// What every frame does before the game draws, by the frame given: outside the game too (SnowDeepCheck.cs). Each part brings its map up to date, the finished heights last, which are made from the others.
        /// </summary>
        internal static void Step(Device device, DeviceContext context, SnowFrame frame)
        {
            if (_numbers == null)
                _numbers = GpuMemory.Made(new Buffer(device, new BufferDescription(Marshal.SizeOf(typeof(SnowNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "SnowDeep.numbers");
            Volatile.Write(ref _now, frame);
            bool prints = !Faults.Holds(Faults.SnowPrints);
            GpuTime.Open(context);
            SnowDeepGround.Step(device, context, frame);
            GpuTime.Close(context, "3D snow: heights of the ground");
            SnowDeepLies.Step(device, context, frame);
            GpuTime.Close(context, "3D snow: how much lies");
            if (prints)
            {
                try
                {
                    Faults.Trip(Faults.SnowPrints);
                    SnowDeepPrints.Step(device, context, frame);
                }
                catch (Exception ex)
                {
                    prints = false;
                    Plugin.Log("Prints and drifts in the snow stopped. " + Faults.Stop(Faults.SnowPrints, ex) + " " + ex);
                }
            }

            if (!prints)
                SnowDeepPrints.Release();
            GpuTime.Close(context, "3D snow: prints and drifts");
            SnowDeepCarve.Step(device, context, frame);
            GpuTime.Close(context, "3D snow: carving");
            SnowNumbers numbers = Told(frame);
            context.UpdateSubresource(ref numbers, _numbers);
            SnowDeepDraw.Step(device, context, frame);
            GpuTime.Close(context, "3D snow: finished heights");
            Unbind(context.ComputeShader);
            _why = "running";
        }

        /// <summary>The numbers of a frame, each part's own rows by itself.</summary>
        internal static SnowNumbers Told(SnowFrame frame)
        {
            // (The rows of the game's view are the camera's axes, stood on end.)
            Matrix v = frame.View;
            Vector3 right = frame.WayIn(new Vector3(v.M11, v.M21, v.M31)), above = frame.WayIn(new Vector3(v.M12, v.M22, v.M32)), back = frame.WayIn(new Vector3(v.M13, v.M23, v.M33));
            var turned = new Matrix(right.X, above.X, back.X, 0f, right.Y, above.Y, back.Y, 0f, right.Z, above.Z, back.Z, 0f, 0f, 0f, 0f, 1f);
            var numbers = new SnowNumbers
            {
                Clip = turned * frame.Projection,
                Eye = new Vector4(frame.Eye, frame.Seconds),
                Right = new Vector4(right, 1f / Math.Abs(frame.Projection.M11)), Above = new Vector4(above, 1f / Math.Abs(frame.Projection.M22)), Ahead = new Vector4(-back, 1f),
                East = new Vector4(frame.East, SnowDeepGround.EyeOver), North = new Vector4(frame.North, 0f), Up = new Vector4(frame.Up, 0f),
                Screen = new Vector4(frame.Wide, frame.Tall, 1f / Math.Max(frame.Wide, 1), 1f / Math.Max(frame.Tall, 1)),
                Have = new Vector4(SnowDeepGround.Ready ? 1f : 0f, SnowDeepLies.View != null ? 1f : 0f, SnowDeepPrints.DriftView != null ? 1f : 0f, SnowDeepPrints.ListOf(frame) ? 1f : 0f),
                Dials = new Vector4(frame.Prints, frame.Drifts, frame.Light, frame.Far),
                Fade = new Vector4(frame.Fade, SnowDeepLies.Most, frame.Runs, 0f),
            };
            numbers.Back = Matrix.Invert(numbers.Clip);
            SnowDeepGround.Fill(ref numbers, frame);
            SnowDeepLies.Fill(ref numbers, frame);
            SnowDeepPrints.Fill(ref numbers, frame);
            SnowDeepCarve.Fill(ref numbers, frame);
            SnowDeepDraw.Fill(ref numbers, frame);
            return TestNumbers == null ? numbers : TestNumbers(numbers);
        }

        /// <summary>For the checks outside the game: puts right what parts that are not there would have said.</summary>
        internal static Func<SnowNumbers, SnowNumbers> TestNumbers;

        /// <summary>For the check of the drawing (SnowDeepDrawCheck.cs): a frame of it alone, over whatever maps the other parts are said to have.</summary>
        internal static void StepDrawing(Device device, DeviceContext context, SnowFrame frame)
        {
            if (_numbers == null)
                _numbers = new Buffer(device, new BufferDescription(Marshal.SizeOf(typeof(SnowNumbers)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            Volatile.Write(ref _now, frame);
            SnowNumbers numbers = Told(frame);
            context.UpdateSubresource(ref numbers, _numbers);
            SnowDeepDraw.Step(device, context, frame);
        }

        /// <summary>The numbers and every map there is, on one stage: b0, s0, s1, t0 to t5, t13 (carved), t14 (what the weather has done to its surface). (The finished heights, t6, are the drawing's: it binds them itself, since it also writes them.)</summary>
        internal static void Bind(CommonShaderStage stage, SamplerState round, SamplerState clamped)
        {
            stage.SetConstantBuffer(0, _numbers);
            stage.SetSampler(0, round);
            stage.SetSampler(1, clamped);
            stage.SetShaderResource(0, SnowDeepGround.View);
            stage.SetShaderResource(1, SnowDeepGround.MarkView);
            stage.SetShaderResource(2, SnowDeepLies.View);
            stage.SetShaderResource(3, SnowDeepPrints.DriftView);
            stage.SetShaderResource(4, SnowDeepPrints.BinsView);
            stage.SetShaderResource(5, SnowDeepPrints.ListView);
            stage.SetShaderResource(14, SnowDeepLies.FaceView);
            stage.SetShaderResource(13, SnowDeepCarve.View);
        }

        internal static void Unbind(CommonShaderStage stage)
        {
            for (int slot = 0; slot < 16; slot++)
                stage.SetShaderResource(slot, null);
            if (stage is ComputeShaderStage compute)
                for (int slot = 0; slot < 4; slot++)
                    compute.SetUnorderedAccessView(slot, null);
        }

        // Everything solid is in the game's pictures, on the drawing thread: the sheet goes in with it.
        private static void AfterGeometry()
        {
            SnowFrame frame = _now;
            if (frame == null || !_held || frame.Fade <= 0f || Faults.Snow3D.Stopped)
                return;
            long started = Perf.Now();
            try
            {
                Device device = ShelterFeed.CurrentDevice();
                RenderTargetView[] into = Surfaces;
                DepthStencilView depth = Depth;
                if (!ReferenceEquals(device, _device) || into == null || depth == null)
                    return;
                DeviceContext context = device.ImmediateContext;
                SnowDeepGround.Hold(context, frame);     // (before the sheet covers the ground)
                GpuTime.Open(context);
                SnowDeepDraw.Sheet(device, context, frame, into, depth);
                GpuTime.Close(context, "3D snow: the sheet");
                _drawn = true;
            }
            catch (Exception ex)
            {
                Stopped(ex, "the sheet");
            }
            finally
            {
                Perf.Took("draw: 3D snow, the sheet", started, 1.0);
            }
        }

        /// <summary>
        /// The game sets its lighting down, on whichever thread, while the drawing thread waits: `context` is its list, `mask` its picture of where the sun reaches (SunShadow.Prepare, after the cloud's
        /// shadow). It is played after AfterGeometry has drawn, so the depth it reads then has the sheet in it.
        /// </summary>
        public static void Shade(DeviceContext context, RenderTargetView mask)
        {
            SnowFrame frame = _now;
            if (frame == null || !_held || frame.Fade <= 0f || context == null || mask == null || Faults.Snow3D.Stopped)
                return;
            try
            {
                SnowDeepDraw.Shade(_device, context, frame, mask);
            }
            catch (Exception ex)
            {
                Stopped(ex, "its shadow");
            }
        }

        /// <summary>The same, when the game's lighting has been set down (SunShadow.AfterLighting): the light through the snow is added to the picture of light.</summary>
        public static void Through(DeviceContext context)
        {
            SnowFrame frame = _now;
            if (frame == null || !_held || frame.Fade <= 0f || frame.Light <= 0f || context == null || Faults.Snow3D.Stopped)
                return;
            try
            {
                RenderTargetView into = Lit;
                if (into != null)
                    SnowDeepDraw.Through(_device, context, frame, into);
            }
            catch (Exception ex)
            {
                Stopped(ex, "the light through it");
            }
        }

        private static void Stopped(Exception ex, string at)
        {
            Plugin.Log("3D snow stopped at " + at + ": snow on the ground is painted only. " + Faults.Stop(Faults.Snow3D, ex) + " " + ex);
        }

        // ---- what has changed on the ground ------------------------------------------------------------------------

        /// <summary>A piece of ground, in frame metres, whose finished heights have to be made anew, in the slices from `First` to `Last` of them.</summary>
        internal struct Touch
        {
            public Vector2 Low, High;
            public int First, Last, Laid;
            public bool Depth;              // the depth's own word (SnowDeepLies.cs), which it need not hear again
        }

        private static readonly List<Touch> Touches = new List<Touch>();

        /// <summary>A part's map has changed there (any thread). The drawing makes those heights anew within a frame or two, the nearest first. `last`: 7 for the ground and the depth, 3 for a print (finer than 5 cm).</summary>
        internal static void Touched(Vector2 low, Vector2 high, int first = 0, int last = 7, bool depth = false)
        {
            SnowFrame frame = Now;
            if (frame == null || !(low.X <= high.X) || !(low.Y <= high.Y))
                return;
            if (last == 7)
                SnowDeepPrints.Under(low, high, frame.Laid);        // (drifts go by the ground and by what lies on it)
            lock (Touches)
            {
                // (Far too many: all of it, once.)
                if (Touches.Count >= 256)
                {
                    Touches.Clear();
                    low = new Vector2(-1e5f);
                    high = new Vector2(1e5f);
                    first = 0;
                    last = 7;
                    depth = false;
                }

                Touches.Add(new Touch { Low = low, High = high, First = first, Last = last, Laid = frame.Laid, Depth = depth });
            }
        }

        /// <summary>What has been touched since the drawing last took it, but for the depth's own: for the depth, which goes by how the ground lies too. Nothing is taken.</summary>
        internal static void SeeTouched(List<Touch> into)
        {
            into.Clear();
            lock (Touches)
                foreach (Touch one in Touches)
                    if (!one.Depth)
                        into.Add(one);
        }

        /// <summary>The drawing takes what has been touched since. (Those of a frame of measure that is no more are left out.)</summary>
        internal static void TakeTouched(List<Touch> into)
        {
            into.Clear();
            int laid = Now?.Laid ?? -1;
            lock (Touches)
            {
                foreach (Touch one in Touches)
                    if (one.Laid == laid)
                        into.Add(one);
                Touches.Clear();
            }
        }

        // ---- shaders, letting go -----------------------------------------------------------------------------------

        /// <summary>The picture of the snow's height for the effects over it (Sky.Stands.cs) failed: that stops the snow as any other part of it does.</summary>
        internal static void StandsStopped(Exception ex) => Stopped(ex, "its height for the effects over it");

        /// <summary>Adds the shaders of all parts to the list of those that are built with the plugin (Sky.Shaders).</summary>
        internal static void Shaders(List<string[]> into)
        {
            SnowDeepGround.Shaders(into);
            SnowDeepLies.Shaders(into);
            SnowDeepPrints.Shaders(into);
            SnowDeepCarve.Shaders(into);
            SnowDeepDraw.Shaders(into);
            SnowDeepStands.Shaders(into);
            Sky.StandsShaders(into);
        }

        // (Built or fetched beside the game the first time it is switched on: a frame never waits for the compiler. After that each part finds its own ready made: ShaderBin.Compile.)
        private static bool Built()
        {
            if (_building == null)
            {
                _buildFault = null;
                _building = Task.Run(() =>
                {
                    var list = new List<string[]>();
                    Shaders(list);
                    foreach (string[] one in list)
                    {
                        try { using (ShaderBin.Compile(one[0], one[1], one[2])) { } }
                        catch (Exception ex) { _buildFault = one[1] + ": " + ex.Message; return; }
                    }
                });
            }

            if (!_building.IsCompleted)
            {
                _why = "building its shaders";
                return false;
            }

            string fault = _buildFault;
            if (fault == null)
                return true;
            _building = null;
            throw new InvalidOperationException("a shader could not be built: " + fault);
        }

        /// <summary>Everything on the card is let go of (drawing thread, or at unload).</summary>
        private static void LetGo()
        {
            Volatile.Write(ref _now, null);
            _held = false;
            _fade = _awake = 0f;
            _ticks = 0;
            SnowDeepStands.Release();
            Sky.StandsRelease();
            SnowDeepDraw.Release();
            SnowDeepCarve.Release();
            SnowDeepPrints.Release();
            SnowDeepLies.Release();
            SnowDeepGround.Release();
            _numbers?.Dispose();
            _numbers = null;
            lock (Touches)
                Touches.Clear();
        }

        /// <summary>At unload, when the hooks are out.</summary>
        public static void Reset()
        {
            lock (Gate)
            {
                LetGo();
                _device = null;
                _building = null;
                SnowDeepLies.Reset();
                SnowDeepPrints.Reset();
                SnowDeepCarve.Reset();
            }
        }

        // ---- how it stands -----------------------------------------------------------------------------------------

        /// <summary>One line for the status text.</summary>
        public static string Status
        {
            get
            {
                if (!WeatherState.Snow3D)
                    return "3D snow: off.";
                if (Faults.Snow3D.Stopped)
                    return "3D snow: " + Faults.Says(Faults.Snow3D);
                SnowFrame frame = Now;
                return "3D snow: " + _why + (frame == null ? "." : ", " + (frame.Fade * 100f).ToString("0", CultureInfo.InvariantCulture) + " % up; ground: " + SnowDeepGround.Status + "; depth: " + SnowDeepLies.Status
                    + "; prints and drifts: " + (Faults.SnowPrints.Stopped ? Faults.Brief(Faults.SnowPrints) : SnowDeepPrints.Status) + "; carving: " + (Faults.SnowCarve.Stopped ? Faults.Brief(Faults.SnowCarve) : SnowDeepCarve.Status) + "; drawing: " + SnowDeepDraw.Status + (_drawn ? "." : " (not in this frame)."));
            }
        }

        /// <summary>`/ws snow test`: what could not be measured outside the game, into a file; the answer says where. Game thread.</summary>
        public static string Test()
        {
            string path = System.IO.Path.Combine(ShaderInstaller.DataDir, "snow3d-test.txt");
            System.IO.File.WriteAllText(path, Tell());
            return (Now == null ? Status + " " : "") + "Written to " + path + ".";
        }

        internal static string Tell()
        {
            var said = new StringBuilder();
            said.AppendLine("3D snow, test in the game, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            said.AppendLine(Status);
            SnowFrame frame = Now;
            if (frame != null)
            {
                said.AppendLine("frame " + frame.Number + ", laid " + frame.Laid + " times, planet " + frame.Planet + ", eye " + Three(frame.Eye) + " m from its origin, picture " + frame.Wide + " x " + frame.Tall);
                said.AppendLine("dials: depth " + frame.Depth + ", footprints " + frame.Prints + ", drifts " + frame.Drifts + ", light " + frame.Light + ", distance " + frame.Far);
            }

            foreach (KeyValuePair<string, Action<StringBuilder>> part in new[]
            {
                new KeyValuePair<string, Action<StringBuilder>>("ground", SnowDeepGround.Test), new KeyValuePair<string, Action<StringBuilder>>("depth", SnowDeepLies.Test),
                new KeyValuePair<string, Action<StringBuilder>>("prints and drifts", SnowDeepPrints.Test), new KeyValuePair<string, Action<StringBuilder>>("carving", SnowDeepCarve.Test), new KeyValuePair<string, Action<StringBuilder>>("drawing", SnowDeepDraw.Test),
            })
            {
                said.AppendLine().AppendLine("== " + part.Key);
                try { part.Value(said); }
                catch (Exception ex) { said.AppendLine("FAILED: " + ex.Message); }
            }

            if (frame != null)
            {
                float over = SnowDeepStands.Over(frame.Camera, out float share, out _, out _);
                said.AppendLine().AppendLine("== the effects over it").AppendLine(share > 0f ? "told that the eye is " + over.ToString("0.00", CultureInfo.InvariantCulture) + " m over the snow" : "told nothing now (they ask only while snow is blown over the ground)");
            }

            return said.ToString();
        }

        private static string Three(Vector3 v) => v.X.ToString("0.00", CultureInfo.InvariantCulture) + " " + v.Y.ToString("0.00", CultureInfo.InvariantCulture) + " " + v.Z.ToString("0.00", CultureInfo.InvariantCulture);
    }
}
