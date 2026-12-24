using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Render-thread side of the extra shader inputs: one constant buffer (tuning values, the
    /// ground's build-up, and the table of tracked objects) and one 3D texture (every sealed-room
    /// map, side by side).
    ///
    /// Both are plain Direct3D objects owned by the plugin. They sit in slots the game never
    /// uses, so the game's own render-state tracking is not disturbed, and they are bound at the
    /// start of each geometry pass by two small postfix patches. If any of this fails the
    /// shader reads zeros and falls back to the simple directional look.
    /// </summary>
    internal static unsafe class ShelterFeed
    {
        /// <summary>Pixel-shader constant buffer slot. The game uses 0 to 7. Must match Overlay.hlsli.</summary>
        public const int ConstantSlot = 12;

        /// <summary>Pixel-shader texture slot. The game uses up to 29. Must match Overlay.hlsli.</summary>
        public const int TextureSlot = 40;

        /// <summary>Pixel-shader texture slots for the record of what lies on the planet's ground (GroundRecord.cs), and for what is coming down on it, which only a fault view reads. Must match Overlay.hlsli.</summary>
        public const int RecordSlot = 42, ComingSlot = 43;

        /// <summary>And for the finer squares of that record round the camera (GroundRecord.Near.cs), with what is coming down on them in further slices.</summary>
        public const int NearSlot = 44;
        private const int ComingClears = 512;   // how many times a pass is begun with the second of them emptied, after that view goes off
        private static int _comingClears;       // and how many of those are still to come (counted down from whichever thread begins a pass; one lost between two of them does no harm)

        // Layout, in float4s (must match cbuffer WS_Extra in Overlay.hlsli):
        //   0      tune    x scatter, y probe distance (cells), z entry count, w 1 = this buffer is fed
        //   1      misc    x debug view, y sealed-room test on, z terrain on, w deepest build-up anywhere
        //   2..4   ground frame rows (world direction -> ground frame: east, up, north); the first row's w = which ground fault view is asked for (0 = none)
        //   5, 6   ground build-up in the material in use: +X +Y +Z / -X -Y -Z
        //   7..54  8 entries of 6: three position rows, box (xyz size, w atlas offset or -1), build-up in the material in use + / -
        //   55     planet the camera is on: xyz centre relative to the camera, w how far its terrain reaches (0 = none)
        //   56     flow for anything standing still: wind + fall, world axes, m/s
        //   57..64 the same for each entry, less the entry's own velocity
        //   65     rain drops: x size, y how many, z how far drops on glass bend the view, w 1 = set, 2 = set and drops are drawn on glass only
        //   66     air: x fall speed of the material (m/s), y air density, z what air speeds are multiplied by before they act on drops, w 1 = set
        //   67, 68 rain drops on anything standing still: how far carried (xyz) and the path length (w); how fast now (xyz), w 1 = set
        //   69..84 the same pair for each entry, in the entry's own frame
        //   85..102, 103..120  the same again for medium drops, then for small ones (67..84 are large ones)
        //   121    x the clock drops come and go on (seconds, faster in heavier rain, wrapped), y storm intensity now, z mist on glass, w water film
        //   122    rain drop simulation: xyz middle of its square in the grid's own metres, w which entry it belongs to (-1 none)
        //   123    xyz what to take off a position in that entry's box to get the grid's own metres, w how hard it is raining (eased)
        //   124    x metres the water maps repeat over, y half the side of the square in use, z metres per map pixel, w frost on glass: the setting times how much has built up
        // New fields are added at the END, so a shader built for an older layout still reads what it expects
        // during the moments after a hot reload when it is still the one in use.
        private const int HeaderVectors = 7;
        private const int EntryVectors = 6;
        private const int MotionVectors = 2 + Scene.MaxEntries * 2;   // one pair for the ground, one per entry
        //   last of all, after the squares of ground below: what has built up of every material, where the pairs above (5, 6
        //     and each entry's last two) hold only the one in use, for a shader built from a text before these were here.
        //     A pair of vectors (+X +Y +Z, then -X -Y -Z) for the ground and then for each entry: how wet; the same again
        //     for snow; and again for dust;
        //     how much there is about of each that is loose, rain, snow, dust (xyz), w 1 = set;
        //     how snow looks lying on a surface, then how dust does, two vectors each: colour and gloss; how much it hides,
        //     how much sooner creases fill, how much darker it is when wet.
        private const int BuiltVectors = (1 + Scene.MaxEntries) * 2;
        private const int MaterialVectors = BuiltVectors * 3 + 1 + 4;
        //     and then the ground record: how many cells round the planet it has (x) and from pole to pole (y); whether what is
        //     coming down on the ground is there to be read too (z); w 1 = set, and there is a record of this ground;
        //     and its finer squares round the camera, seven vectors, and three of how it writes heights and how steep ground holds what
        //     lies on it: GroundRecord.Fill says what is in them.
        //   before all those, after the lamps: two squares of ground round the camera, which what lies on the ground was painted
        //     from before there was a record of the whole planet. Nothing is written in them and nothing reads them now, but
        //     a shader built from an older text does, for the moments after a hot reload: nought in the first one's w tells it
        //     that there are none. Between the two, the two vectors of wet settings, which are in use.
        internal const int SquareSide = 32;                  // cells across one
        internal const int Land2Index = WetIndex + 8;        // (after the two vectors of wet settings) three rows of where the 3D snow has the ground bare (SnowDeepLies.Paint); the cells after them are not used
        private const int LandVectors = 3 + SquareSide * SquareSide / 4 + 2 + 3 + SquareSide * SquareSide / 4;     // (and two more after the cells of the first: how far off wet ground shines, and how much of it stands in puddles)
        internal const int WetIndex = LandIndex + 12 + SquareSide * SquareSide;
        private const int TailVectors = 1 + 1 + Scene.MaxEntries + 1 + 1 + MotionVectors * 3 + 1 + 3 + 1 + Lights.Max * 3 + 1 + LandVectors + MaterialVectors + 1 + GroundRecord.FillVectors + 1 + 3 + PuddleShore.Vectors + 1 + 1;
        private const int AirIndex = RainIndex + 4;
        private const int MotionIndex = AirIndex + 4;
        private const int MotionMIndex = MotionIndex + MotionVectors * 4;
        private const int MotionSIndex = MotionMIndex + MotionVectors * 4;
        private const int StormIndex = MotionSIndex + MotionVectors * 4;
        private const int SimIndex = StormIndex + 4;
        internal const int MoreIndex = SimIndex + 12;
        internal const int LightsIndex = MoreIndex + 4;
        private const int LastIndex = LightsIndex + Lights.Max * 12;
        internal const int LandIndex = LastIndex + 4;
        private const int WetOnIndex = Land2Index + 12 + SquareSide * SquareSide;
        private const int SnowOnIndex = WetOnIndex + BuiltVectors * 4;
        private const int DustOnIndex = SnowOnIndex + BuiltVectors * 4;
        private const int LooseIndex = DustOnIndex + BuiltVectors * 4;
        private const int LookIndex = LooseIndex + 4;
        internal const int LiesIndex = LookIndex + 16;
        internal const int NearIndex = LiesIndex + 4;
        internal const int HighIndex = NearIndex + (GroundRecord.FillVectors - 3) * 4, FlatIndex = HighIndex + 4, SlopesIndex = FlatIndex + 4;      // (written by GroundRecord.Fill with the rest)
        internal const int SnowLightIndex = SlopesIndex + 4;         // light in lying snow: SnowGround.Fill
        internal const int SetsIndex = SnowLightIndex + 4;     // the three sets of water maps, three vectors (DropSim.Fill)
        internal const int ShoreIndex = SetsIndex + 12;     // the edge of puddles and the wind on them (PuddleShore.cs)
        internal const int RippleIndex = ShoreIndex + PuddleShore.Vectors * 4;   // rings of rain in puddles (Ripples.cs)
        internal const int SetWideIndex = RippleIndex + 4;     // the sets of water maps once more (DropSim.Fill)
        private static readonly Lights.Lamp[] Lamps = new Lights.Lamp[Lights.Max];
        internal const int FlowIndex = PlanetIndex + 4;
        private const int RainIndex = FlowIndex + 4 + Scene.MaxEntries * 4;
        private const int PlanetIndex = (HeaderVectors + Scene.MaxEntries * EntryVectors) * 4;
        internal const int FloatCount = (HeaderVectors + Scene.MaxEntries * EntryVectors + TailVectors) * 4;

        /// <summary>
        /// Where each thing in the buffer begins, in numbers, by the name the shader has for it. Nothing in the game reads
        /// this: tools\overlay-check.ps1 sets it against the built shader, so that the two sides cannot drift apart unseen.
        /// </summary>
        internal static readonly KeyValuePair<string, int>[] Places =
        {
            At("ws_tune", 0), At("ws_misc", 4), At("ws_groundRow0", 8), At("ws_groundRow1", 12), At("ws_groundRow2", 16), At("ws_groundPos", 20), At("ws_groundNeg", 24),
            At("ws_entries", HeaderVectors * 4), At("ws_planet", PlanetIndex), At("ws_flowGround", FlowIndex), At("ws_entryFlow", FlowIndex + 4), At("ws_rain", RainIndex), At("ws_air", AirIndex),
            At("ws_motionGround", MotionIndex), At("ws_motion", MotionIndex + 8), At("ws_motionMGround", MotionMIndex), At("ws_motionM", MotionMIndex + 8), At("ws_motionSGround", MotionSIndex), At("ws_motionS", MotionSIndex + 8),
            At("ws_storm", StormIndex), At("ws_sim", SimIndex), At("ws_simOrigin", SimIndex + 4), At("ws_simInfo", SimIndex + 8), At("ws_more", MoreIndex), At("ws_lights", LightsIndex), At("ws_last", LastIndex),
            At("ws_landAt", LandIndex), At("ws_landEast", LandIndex + 4), At("ws_landNorth", LandIndex + 8), At("ws_land", LandIndex + 12), At("ws_wet", WetIndex), At("ws_wet2", WetIndex + 4),
            At("ws_landAt2", Land2Index), At("ws_landEast2", Land2Index + 4), At("ws_landNorth2", Land2Index + 8), At("ws_land2", Land2Index + 12),
            At("ws_wetOn", WetOnIndex), At("ws_snowOn", SnowOnIndex), At("ws_dustOn", DustOnIndex), At("ws_loose", LooseIndex), At("ws_look", LookIndex), At("ws_lies", LiesIndex),
            At("ws_near", NearIndex), At("ws_nearWay", NearIndex + 4), At("ws_nearAt", NearIndex + 8), At("ws_high", HighIndex), At("ws_flat", FlatIndex), At("ws_slopes", SlopesIndex), At("ws_snowLight", SnowLightIndex),
            At("ws_sets", SetsIndex), At("ws_setPixel", SetsIndex + 4), At("ws_setCoarser", SetsIndex + 8),
            At("ws_shore", ShoreIndex), At("ws_shoreAt", ShoreIndex + 4), At("ws_shoreGone", ShoreIndex + 36), At("ws_shoreWind", ShoreIndex + 68), At("ws_shoreGust", ShoreIndex + 76), At("ws_ripples", RippleIndex), At("ws_setWide", SetWideIndex),
        };

        private static KeyValuePair<string, int> At(string name, int index)
        {
            return new KeyValuePair<string, int>(name, index);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public fixed float Data[FloatCount];
        }

        public static bool Ready { get; private set; }

        /// <summary>
        /// The game has two ways of drawing glass. The newer one gives the glass shader the finished
        /// picture of everything solid and its depth (slots 18 and 21); the older one, used for the
        /// ship you are seated in among others, leaves those slots empty. Rain drops on glass need
        /// both to show the view through them, so the plugin fills the slots for the older pass.
        /// </summary>
        public static bool SceneForOldGlass { get; private set; }

        private const int SceneColorSlot = 18;   // LBUFFER_SLOT in the game's shaders
        private const int SceneDepthSlot = 21;   // DEPTHBUFFER_SLOT
        private static Type _oldGlassPass;
        private static Func<ShaderResourceView> _sceneColor;
        private static Func<ShaderResourceView> _sceneDepth;
        private static Func<ShaderResourceView> _sceneFaces, _sceneCover;
        private static int _sceneErrors;

        private static readonly Scene.Frame Frame = new Scene.Frame();

        private static Func<Device> _device;
        private static Func<object, DeviceContext> _contextFromPass;
        private static Func<object, DeviceContext> _contextFromRc;

        private static Buffer _constants;
        private static Texture3D _texture;
        private static ShaderResourceView _view;

        /// <summary>For the game's lighting: the maps of what is solid or sealed (null if there are none), how many grids' worth are described in RoomData, and that description
        /// (for each, three rows that turn a place from the camera into a cell, and its box: how many cells it is each way and where its map starts in the picture).</summary>
        public static ShaderResourceView SealedView => _view;

        public static int RoomCount;
        public static string RoomStatus = "Rooms: not looked at yet.";
        public static readonly float[] RoomData = new float[4 * 16];
        private static readonly System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<double, int>> RoomOrder = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<double, int>>();
        private static long _roomSaid;      // when RoomStatus was last put together (Stopwatch ticks)
        private static int _textureVersion = -1;
        private static Vector3I _textureSize;
        private static bool _stopped;
        private static int _errors;

        public static bool Apply(Harmony harmony)
        {
            try
            {
                Type render = AccessTools.TypeByName("VRageRender.MyRender11");
                Type pass = AccessTools.TypeByName("VRageRender.MyRenderingPass");
                Type stage2Pass = AccessTools.TypeByName("VRage.Render11.GeometryStage2.RenderPass.MyGBufferRenderPass");
                Type context = AccessTools.TypeByName("VRage.Render11.RenderContext.MyRenderContext");

                PropertyInfo deviceInstance = render == null ? null : AccessTools.Property(render, "DeviceInstance");
                PropertyInfo passRc = pass == null ? null : AccessTools.Property(pass, "RC");
                PropertyInfo deviceContext = context == null ? null : AccessTools.Property(context, "DeviceContext");
                MethodInfo begin = pass == null ? null : AccessTools.Method(pass, "Begin");
                MethodInfo beginDraw = stage2Pass == null ? null : AccessTools.Method(stage2Pass, "BeginDraw");

                if (deviceInstance == null || passRc == null || deviceContext == null || begin == null || beginDraw == null)
                {
                    Plugin.Log("Render pass hooks not found; build-up records and sealed rooms will not reach the shaders.");
                    return false;
                }

                _device = Expression.Lambda<Func<Device>>(
                    Expression.Convert(Expression.Property(null, deviceInstance), typeof(Device))).Compile();

                ParameterExpression arg = Expression.Parameter(typeof(object), "o");
                _contextFromRc = Expression.Lambda<Func<object, DeviceContext>>(
                    Expression.Convert(Expression.Property(Expression.Convert(arg, context), deviceContext), typeof(DeviceContext)), arg).Compile();
                _contextFromPass = Expression.Lambda<Func<object, DeviceContext>>(
                    Expression.Convert(Expression.Property(Expression.Property(Expression.Convert(arg, pass), passRc), deviceContext), typeof(DeviceContext)), arg).Compile();

                // Old pipeline (terrain, characters, some blocks): every geometry pass starts in MyRenderingPass.Begin.
                harmony.Patch(begin, postfix: new HarmonyMethod(typeof(ShelterFeed), nameof(PassBeginPostfix)));
                // New pipeline: the G-buffer pass sets up its context in BeginDraw.
                harmony.Patch(beginDraw, postfix: new HarmonyMethod(typeof(ShelterFeed), nameof(Stage2BeginPostfix)));
                RainPixels.Install(harmony, stage2Pass, _contextFromPass, _contextFromRc);

                // New pipeline, transparent pass: where glass panes are drawn.
                Type transparentPass = AccessTools.TypeByName("VRage.Render11.GeometryStage2.RenderPass.MyTransparentRenderPass");
                MethodInfo transparentBegin = transparentPass == null ? null : AccessTools.Method(transparentPass, "BeginDraw");
                if (transparentBegin != null)
                    harmony.Patch(transparentBegin, postfix: new HarmonyMethod(typeof(ShelterFeed), nameof(Stage2BeginPostfix)));
                else
                    Plugin.Log("Transparent pass hook not found; glass panes will not collect.");

                SceneForOldGlass = FindScene();
                if (!SceneForOldGlass)
                    Plugin.Log("Scene picture for the older glass pass not found; rain drops on the glass of the ship you are seated in will not show the view through them.");

                _stopped = false;
                Ready = true;
                Plugin.Log("Render pass hooks installed (constants b" + ConstantSlot + ", sealed-room maps t" + TextureSlot + ").");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log("Render pass hooks failed: " + ex);
                Ready = false;
                return false;
            }
        }

        /// <summary>
        /// Whether the menu is open, asked from the drawing thread: for status text that only the menu shows, which is
        /// not put together while it is shut. (The menu is opened and shut on the game's own thread, and WsMenu.IsOpen
        /// looks at it twice: caught between the two as it shuts, the answer is simply no.)
        /// </summary>
        internal static bool MenuOpen()
        {
            try
            {
                return WsMenu.IsOpen;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Render thread, once per frame, before any geometry pass is recorded.</summary>
        public static void OnFrame(Vector3D camera)
        {
            Diag.Drawing();
            Perf.FrameMark();
            PerfTrace.BeginFrame();
            // (Here because nothing of this frame is being drawn or recorded yet: a texture of the ground can be exchanged now.)
            GameTextures.OnFrame();
            if (MemoryTest.Running)
                MemoryTest.OnFrame(CurrentDevice(), camera);
            CameraNow = camera;
            WetKept.Rest();     // (nothing is handed on in a frame that does not get so far as to say so below)
            if (Ready)
            {
                // Start the disjoint query before the first GPU work, including light and shadow.
                GpuTime.NewFrame();
                FallShadow.OnFrame(null, camera);      // (what keeps the rain off; it stops by itself, and goes on when the rest of this here has stopped)
                LightLattice.OnFrame(camera);          // (the light from all round: the same)
                SnowDeep.OnFrame(camera);              // (lying snow with shape: the same)
            }

            if (!Ready || _stopped)
                return;

            long frameStarted = Perf.Now();
            try
            {
                Device device = _device();
                if (device == null)
                    return;

                if (_constants == null)
                {
                    _constants = GpuMemory.Made(new Buffer(device, new BufferDescription(
                        sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "ShelterFeed.constants");
                }

                Scene.CopyFrame(Frame);

                Scene.Atlas atlas = Frame.Atlas;
                if (atlas == null)
                {
                    if (_view != null)
                        ReleaseTexture();
                }
                else if (atlas.Version != _textureVersion)
                {
                    long tUpload = Perf.Now();
                    Upload(device, atlas);
                    Perf.Took("draw: room maps to the graphics card", tUpload, 2.0);
                }

                Constants data = default;
                // Seconds since the game thread last added up the drop travel. Capped, so drops stop when the game is paused.
                double ahead = (System.Diagnostics.Stopwatch.GetTimestamp() - Frame.MotionTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
                if (FrameTest.Skips(FrameTest.Drops))
                    Visor.Rests();
                else
                {
                    long tDrops = Perf.Now();
                    RunDrops(device, camera, ahead);
                    Perf.Took("draw: window drops", tDrops, 12.0);
                    tDrops = Perf.Now();
                    Visor.Step(device, _dropSeconds, _visorLevel);
                    Perf.Took("draw: visor drops", tDrops, 3.0);
                    DropSim.Fit(device);        // (the maps at the size that is set: before the numbers below, which say how large they are)
                }
                long tGround = Perf.Now();
                GroundRecord.Send(device);
                Perf.Took("draw: the ground record to the graphics card", tGround, 1.0);
                Fill(data.Data, Frame, camera, _view != null, (float)Math.Max(0.0, Math.Min(ahead, 0.1)));

                // The same maps of what is solid and what is sealed, for the game's lighting (ShaderOverride.cs: whether
                // a grid stands the way a puddle mirrors): the first four grids that have a map, each as the three rows
                // that turn a place from the camera into a cell of its map, and its box. (The rain seen falling went by
                // them too. It has its own now, of what stands there at the moment: RainStops.cs.)
                // (Those the camera is in or beside come first: a base with other grids about it must not be left out for want of room.)
                int rooms = 0;

                // The words for the status page are put together only when something is going to read them: while the
                // menu is open, and once a second while anything is falling, for the note in the log (Plugin.NoteShelter,
                // every ten seconds). (They were put together every frame, a dozen strings and more, read or not.)
                long saidNow = System.Diagnostics.Stopwatch.GetTimestamp();
                bool saying = MenuOpen() || (WeatherState.StrengthHere > 0f && saidNow - _roomSaid > System.Diagnostics.Stopwatch.Frequency);
                System.Text.StringBuilder said = saying ? new System.Text.StringBuilder() : null;
                if (_view != null)
                {
                    // Which four. The grid the camera is inside comes first, then those it is beside, then the rest; and
                    // within each, the largest first. (They used to be taken in the order they came, among those the camera
                    // was beside: at a base with a few small craft parked about, the four places went to the craft and the
                    // base itself, whose roof the camera stood under, was left out. Rain then fell through the whole building.)
                    // (The list is kept from frame to frame: a new one was made every frame. Drawing thread only.)
                    System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<double, int>> order = RoomOrder;
                    order.Clear();
                    for (int e = 0; e < Frame.Count && e < Scene.MaxEntries; e++)
                    {
                        float* entry = data.Data + HeaderVectors * 4 + e * EntryVectors * 4;
                        if (entry[15] < -0.5f)
                            continue;       // no map (or a character)

                        // Where the camera is in this grid's cells (the rows give a cell for a place from the camera; the camera is at nothing).
                        float cx = entry[3], cy = entry[7], cz = entry[11];
                        bool inside = cx >= 0f && cy >= 0f && cz >= 0f && cx < entry[12] && cy < entry[13] && cz < entry[14];
                        bool near = cx > -11f && cy > -11f && cz > -11f && cx < entry[12] + 11f && cy < entry[13] + 11f && cz < entry[14] + 11f;
                        double size = (double)entry[12] * entry[13] * entry[14];
                        order.Add(new System.Collections.Generic.KeyValuePair<double, int>(-(size + (inside ? 1e12 : near ? 1e9 : 0.0)), e));
                    }

                    order.Sort((one, two) => one.Key.CompareTo(two.Key));
                    for (int pick = 0; pick < order.Count && rooms < 4; pick++)
                    {
                        int e = order[pick].Value;
                        {
                            float* entry = data.Data + HeaderVectors * 4 + e * EntryVectors * 4;
                            float cx = entry[3], cy = entry[7], cz = entry[11];
                            bool near = cx > -11f && cy > -11f && cz > -11f && cx < entry[12] + 11f && cy < entry[13] + 11f && cz < entry[14] + 11f;

                            for (int n = 0; n < 16; n++)
                                RoomData[rooms * 16 + n] = entry[n];
                            rooms++;
                            if (!saying)
                                continue;

                            // For the status page: what the map holds at the camera's own cell.
                            Scene.Atlas held = Frame.Atlas;
                            int ix = (int)Math.Floor(cx), iy = (int)Math.Floor(cy), iz = (int)Math.Floor(cz);
                            string at = "outside its box";
                            if (held != null && held.Data != null && ix >= 0 && iy >= 0 && iz >= 0 && ix < (int)entry[12] && iy < (int)entry[13] && iz < (int)entry[14])
                            {
                                int index = ix + (int)(entry[15] + 0.5f) + held.X * (iy + held.Y * iz);
                                at = index >= 0 && index < held.Data.Length ? "its cell holds " + held.Data[index] + " of 255" : "its cell is off the map";
                            }

                            said.Append(" [grid of ").Append((int)entry[12]).Append('x').Append((int)entry[13]).Append('x').Append((int)entry[14])
                                .Append(near ? " cells, camera in or beside it, " : " cells, camera away from it, ").Append(at).Append(']');
                        }
                    }
                }

                if (saying)
                {
                    _roomSaid = saidNow;
                    RoomStatus = rooms == 0
                        ? "Rooms: no grid near by has a map of them" + (_view == null ? " (there are no maps at all)." : ".")
                        : "Rooms: " + rooms + " grid map" + (rooms == 1 ? "" : "s") + ":" + said + " (0 = open air, 253 = sealed or under cover, 254 = pane, 255 = solid).";
                }

                RoomCount = rooms;
                // Keep the ordinary projection and the optional bypass on the same frame.
                int trial = PerfTrace.MaterialMode();
                if (PerfTrace.TestingFaces || RainFaces.Allocated)
                    trial = RainFaces.Frame(device, trial);
                data.Data[LandIndex] = RainDirections.Frame(device, trial);
                WetKept.Frame(device, data.Data, Frame, camera);
                SnowDeepLies.Paint(data.Data + Land2Index);
                device.ImmediateContext.UpdateSubresource(ref data, _constants);
            }
            catch (Exception ex)
            {
                LogError("frame update", ex);
            }

            Perf.RenderSpent(frameStarted);
        }

        private static int _simEntry = -1;
        private static Vector3 _simCentre, _simOrigin;
        private static float _dropLevel, _dropSeconds, _simWait, _inCloud;
        public static float DropLevel => _dropLevel;
        private static long _simStepped;
        private static GlassGusts.Sum _gustSum;
        private static Vector3 _simAt;

        /// <summary>For the visor's drawing pass: the graphics device, and the game's finished picture of the world.</summary>
        internal static Device CurrentDevice()
        {
            return _device != null ? _device() : null;
        }

        /// <summary>For drawing the visor outside the game (Visor.Test.cs): a card and a picture in place of the game's. Nulls: neither.</summary>
        internal static void PretendScene(Device device, ShaderResourceView world)
        {
            _device = device == null ? (Func<Device>)null : () => device;
            _sceneColor = world == null ? (Func<ShaderResourceView>)null : () => world;
        }

        /// <summary>The game's depth of everything solid in the finished picture.</summary>
        internal static ShaderResourceView SceneDepth()
        {
            return _sceneDepth != null ? _sceneDepth() : null;
        }

        /// <summary>The game's pictures of the surfaces that are seen: which way each looks, with this plugin's mark of what it is (ShaderOverride.MarkFoliage), and its gloss, with 0 for what is cut out of a
        /// sheet by a mask. Both null where they cannot be had, or have several samples to a pixel.</summary>
        internal static void SceneSurfaces(out ShaderResourceView faces, out ShaderResourceView cover)
        {
            faces = _sceneFaces?.Invoke();
            cover = _sceneCover?.Invoke();
            if (faces != null && cover != null)
            {
                using (var picture = faces.ResourceAs<Texture2D>())
                    if (picture.Description.SampleDescription.Count == 1)
                        return;
            }

            faces = cover = null;
        }

        /// <summary>Where the camera is for the frame being drawn.</summary>
        internal static Vector3D CameraNow;

        internal static ShaderResourceView SceneColor()
        {
            return _sceneColor != null ? _sceneColor() : null;
        }
        private static long _lastDrops;
        private static float _frostBuilt, _mistBuilt, _glassSupply;
        internal static float GlassGrainBuilt => Math.Min(_frostBuilt, _glassSupply);
        internal static float GlassMistBuilt => Math.Min(_mistBuilt, _glassSupply);

        /// <summary>
        /// Mist and frost thin with the air, smoothly: all of them down to about a third of an
        /// atmosphere, none by the time there is next to no air. (They used to take no notice of
        /// the air at all, so climbing out of an atmosphere they stayed at full strength until the
        /// last of the wetness under them dried, and then went in a single frame.)
        /// </summary>
        internal static float AirHaze
        {
            get
            {
                float t = MathHelper.Clamp((WeatherState.WeatherAir - 0.02f) / 0.28f, 0f, 1f);
                return t * t * (3f - 2f * t);
            }
        }
        private static long _easedFor;
        private static Vector3 _easedAir;

        /// <summary>
        /// For drawing the overlay outside the game (OverlayCheck.cs): says which entry of the table the drops belong to
        /// and where the camera is in it (as RunDrops works out from the game), how hard it is raining as the drops have
        /// it, how far frost and mist have gathered, and how much loose rain, snow and dust there is about. Nothing in the
        /// game calls this.
        /// </summary>
        internal static void Pretend(int simEntry, Vector3 simCentre, Vector3 simOrigin, float dropLevel, float frost, float mist, Vector3 loose)
        {
            _simEntry = simEntry;
            _simCentre = simCentre;
            _simOrigin = simOrigin;
            _dropLevel = dropLevel;
            _visorLevel = dropLevel;
            _frostBuilt = frost;

            _mistBuilt = mist;
            _glassSupply = Math.Max(frost, mist); // the test supplies the two final amounts directly
            _loose = loose;
        }

        // How much loose rain, snow and dust there is about, 0 to 1 each, for the specks on surfaces that are not
        // collecting (drawing thread only). They go by what is falling now: flakes blow off a wall within the minute once
        // it has stopped snowing, however long the snow lies on top of it. (They went by what had built up, and stayed as
        // long as that did: a ship with snow on its back was speckled all over for hours after the last flake.) A quarter
        // of the hardest fall brings all of them, as lasting light snow always came to.
        private static Vector3 _loose;
        private static bool _looseKnown;

        private static float Loose(float had, Material material, float seconds)
        {
            float want = MathHelper.Clamp(4f * LooseNow(material), 0f, 1f);
            return _looseKnown ? had + MathHelper.Clamp(want - had, -seconds / 30f, seconds / 10f) : want;
        }

        /// <summary>How hard a material is coming down where the camera is, 0 to 1, as the loose specks of it are counted from.</summary>
        internal static float LooseNow(Material material)
        {
            return WeatherState.StormHere * WeatherState.ShareOf(material);
        }

        // Inside cloud there is water in the air whether or not rain is falling: a windscreen flown through cloud gathers
        // drops. A little, a fifth of what the heaviest rain gives in the thickest cloud, and only where the air is not
        // freezing the rain into snow (the same test as rain itself).
        private static float CloudWets => 0.2f * Sky.CloudHere * (WeatherState.StrengthHere <= 0f ? 1f : WeatherState.WaterShare);

        /// <summary>How hard it is raining here as the drops on glass and other surfaces are to have it, 0 to 1 (they get there over a few seconds).</summary>
        internal static float DropsWanted => WeatherState.GlassAuto ? Math.Max(WeatherState.StrengthHere * WeatherState.WaterShare, CloudWets) : MathHelper.Clamp(WeatherState.GlassHand, 0f, 1f);

        // How hard it rains on the visor: as on the glass round you, or by hand (the test control, WeatherState.Falls.cs). Eased as the glass's is.
        // (By hand too only the share of it that is water: the snow's share lands as flakes, Visor.GrowSnow. Without it the visor ran with water and plastered over with snow at once in a cold place.)
        internal static float VisorWanted => WeatherState.VisorAuto ? Math.Max(WeatherState.StrengthHere * WeatherState.WaterShare, CloudWets) : MathHelper.Clamp(WeatherState.VisorHand, 0f, 1f) * WeatherState.WaterShare;

        private static float _visorLevel;

        private static long _simGrid;

        /// <summary>Which grid the rain drop simulation belongs to at the moment (an entity id), 0 for none.</summary>
        public static long SimGrid => _simGrid;

        /// <summary>For the menu: whether the simulation ran this frame, and whether the camera is inside the box of the grid it is on.</summary>
        public static bool SimRunning => _simEntry >= 0;
        public static bool SimInside;

        // Which tracked grid the simulation should belong to. It stays with the grid it has for as
        // long as the camera is within reach of that grid: changing grids throws every drop away, and
        // picking afresh each frame did exactly that whenever the camera came near a smaller grid (a
        // door on a hinge, a parked rover, a rotor head). Otherwise the largest grid within reach.
        private static int PickSimEntry(Vector3D camera)
        {
            // In order: the grid the player is seated in; the grid in use, while the camera is inside
            // its box; the largest grid the camera is inside; the grid in use, while it is within
            // reach; the largest within reach. (Reach is 15 m. Staying with the grid in use for as
            // long as it was within reach, as this did when reach was under 2 m, kept the drops on
            // a parked ship while the player walked all over the base beside it.)
            int best = -1, current = -1, bestInside = -1;
            bool currentInside = false;
            float bestVolume = -1f, bestInsideVolume = -1f;
            for (int i = 0; i < Frame.Count; i++)
            {
                ref Scene.Entry entry = ref Frame.Entries[i];
                if (entry.AtlasX == Scene.CharacterEntry)
                    continue;

                Vector3D local = Vector3D.Transform(entry.Rides ? Frame.CameraThen : camera, entry.WorldInv);
                Vector3D cell = local * entry.Scale + entry.Offset;
                Vector3D margin = entry.Scale * DropSim.FarReach;
                if (cell.X < -margin.X || cell.Y < -margin.Y || cell.Z < -margin.Z
                    || cell.X > entry.Size.X + margin.X || cell.Y > entry.Size.Y + margin.Y || cell.Z > entry.Size.Z + margin.Z)
                    continue;

                // The grid the player is in comes before everything; then the grid already in use.
                if (entry.Own)
                {
                    _simGrid = entry.Id;
                    SimInside = true;
                    return i;
                }

                bool within = cell.X >= 0 && cell.Y >= 0 && cell.Z >= 0 && cell.X <= entry.Size.X && cell.Y <= entry.Size.Y && cell.Z <= entry.Size.Z;
                if (entry.Id == _simGrid)
                {
                    current = i;
                    currentInside = within;
                }

                float volume = (float)(entry.Size.X / entry.Scale.X * entry.Size.Y / entry.Scale.Y * entry.Size.Z / entry.Scale.Z);
                if (volume > bestVolume)
                {
                    bestVolume = volume;
                    best = i;
                }

                if (within && volume > bestInsideVolume)
                {
                    bestInsideVolume = volume;
                    bestInside = i;
                }
            }

            SimInside = currentInside || bestInside >= 0;
            if (current >= 0 && (currentInside || bestInside < 0))
                return current;

            if (bestInside >= 0)
                best = bestInside;

            if (best >= 0)
                _simGrid = Frame.Entries[best].Id;
            return best;
        }

        // The rain drop simulation (DropSim.cs) belongs to the grid the camera is in or right beside.
        // It runs here, once a frame, before anything is drawn.
        private static void RunDrops(Device device, Vector3D camera, double sinceGameUpdate)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            float seconds = _lastDrops == 0 ? 0f : (float)Math.Min((now - _lastDrops) / (double)System.Diagnostics.Stopwatch.Frequency, 0.1);
            _lastDrops = now;

            // No game updates for a while means the game is paused or loading: hold everything still.
            if (sinceGameUpdate > 0.25)
                seconds = 0f;
            _dropSeconds = seconds;

            // (What is falling already when the plugin is loaded, or a world, has been falling: it starts with all of it.)
            _loose = new Vector3(Loose(_loose.X, Materials.Rain, seconds), Loose(_loose.Y, Materials.Snow, seconds), Loose(_loose.Z, Materials.Dust, seconds));
            _looseKnown = true;

            // Drops follow how hard it is raining now, eased over a few seconds.
            _inCloud = CloudWets;
            GlassGusts.Update(camera, seconds, WeatherState.StrengthHere * WeatherState.WaterShare, _inCloud);
            _dropLevel += MathHelper.Clamp(DropsWanted - _dropLevel, -seconds / 3f, seconds / 3f);
            _visorLevel = WeatherState.VisorAuto && WeatherState.GlassAuto ? _dropLevel : _visorLevel + MathHelper.Clamp(VisorWanted - _visorLevel, -seconds / 3f, seconds / 3f);

            // Frost is built up, not switched on. It gathers as rain lands (at a rain rate of 1 in the
            // heaviest rain, about 45 seconds from bare to full), is stripped off by fast air in a
            // second or two, and once stripped has to gather again from wherever it got to. When
            // the rain stops it goes over half a minute.
            Vector3 frostAir = _simEntry >= 0 ? _easedAir : WeatherState.Air * WeatherState.AirScale;
            float frostHold = Math.Max(WeatherState.RainFrostHold, 0.1f);
            float frostWind = frostAir.LengthSquared() * MathHelper.Clamp(WeatherState.WeatherDensity, 0f, 2f) / 1600f * 4f / (frostHold * frostHold);
            // Gathering closes 95% of the gap to full in the build time, in the heaviest rain. (It used
            // to go with the rain rate as well, up to four times over, so at today's rates the
            // setting was a quarter of what it said.)
            //
            // How far it gets goes by how hard it is raining: all the way in rain of two fifths
            // strength or more, part of the way in less, in proportion. And what there is beyond
            // what the rain now falling keeps up goes over half a minute, whether the rain has
            // stopped or only eased. (It used to gather towards full in any rain at all, however
            // light, only more slowly, and to go only once the rain had all but stopped: with
            // rain that comes and goes in showers and never quite stops, the glass was frosted
            // right over all the time.)
            float keeps = MathHelper.Clamp(_dropLevel * 2.5f, 0f, 1f);
            float quick = MathHelper.Clamp(WeatherState.RainDropAmountNow, 0f, 1f) * 3f / Math.Max(WeatherState.RainFrostSeconds, 0.5f);
            float gather = Math.Max(keeps - _frostBuilt, 0f) * quick;
            float strip = _frostBuilt * frostWind * frostWind * 1.5f + Math.Max(_frostBuilt - keeps, 0f) / 30f;
            _frostBuilt = MathHelper.Clamp(_frostBuilt + seconds * (gather - strip), 0f, 1f);

            // Mist gathers the same way, in the same time, and goes the same way.
            float mistGather = Math.Max(keeps - _mistBuilt, 0f) * quick;
            _mistBuilt = MathHelper.Clamp(_mistBuilt + seconds * (mistGather - Math.Max(_mistBuilt - keeps, 0f) / 30f), 0f, 1f);

            // How much rain has landed on what is out in it, kept up all the time, with glass near or far or none: it is all that has to be known for a
            // window the player comes up to, however fast and from wherever, to be as wet as the storm has made it. (The drops themselves are
            // worked out only where there is glass within reach, and there they begin with what this says.)
            float amount = DropAmount;
            // Glass amount, cloud wetting and manual rain affect the panes, independently of the visor.
            _glassSupply = DropSim.GlassSupplyAfter(_glassSupply, seconds, _dropLevel, amount, WeatherState.RainFrostSeconds);
            _soaked = DropSim.Soaking(_soaked, seconds, _dropLevel, amount);
            if (SoakHere(ref _soaked, ref _soakAsk, ref _soakPlace, camera, seconds, _dropLevel, GroundRecord.HereWet))
                DropSim.Main.Clear();

            _simEntry = -1;
            if (_dropLevel <= 0f && DropSim.DropCount == 0 && _soaked <= 0.5f)
            {
                DropSim.RestMain(seconds);
                PaneShadow.Rest(seconds);
                return;
            }

            int chosen = PickSimEntry(camera);
            bool found = false;
            for (int i = chosen; i >= 0 && i < Frame.Count; i++)
            {
                ref Scene.Entry entry = ref Frame.Entries[i];
                if (entry.AtlasX == Scene.CharacterEntry)
                    continue;

                Vector3D local = Vector3D.Transform(entry.Rides ? Frame.CameraThen : camera, entry.WorldInv);
                Vector3D cell = local * entry.Scale + entry.Offset;
                Vector3D margin = entry.Scale * DropSim.FarReach;
                if (cell.X < -margin.X || cell.Y < -margin.Y || cell.Z < -margin.Z
                    || cell.X > entry.Size.X + margin.X || cell.Y > entry.Size.Y + margin.Y || cell.Z > entry.Size.Z + margin.Z)
                    continue;

                found = true;

                // The air past the grid twitches from one update to the next (a ship's speed wavers). It is eased over a
                // quarter of a second. It does not move a drop's place, only how drops are driven, so easing it
                // cannot make the rain swim.
                float ease = _easedFor == entry.Id ? Math.Min(1f, seconds / 0.25f) : 1f;
                _easedFor = entry.Id;
                _easedAir += (entry.AirLocal - _easedAir) * ease;
                Vector3 gust = (Vector3)Vector3D.TransformNormal((Vector3D)GlassGusts.Gust, entry.WorldInv);
                var input = new DropSim.Inputs
                {
                    Grid = entry.Id,
                    Camera = (Vector3)local,
                    Up = entry.UpLocal,
                    Air = _easedAir + GlassGusts.Pushes(gust, _easedAir),
                    Seconds = seconds,
                    Level = _dropLevel,
                    Amount = amount,
                    Burst = WeatherState.GlassAuto ? GlassGusts.Lands(ref _gustSum, entry.AirLocal / WeatherState.AirScale - entry.UpLocal * Math.Max(WeatherState.FallSpeedNow, 0.5f), gust, seconds, _dropLevel) : 0f,
                    Size = WeatherState.DropSizeNow,
                    Wander = WeatherState.RainWander,
                    Vary = WeatherState.RainVary,
                    Spread = WeatherState.RainSpread,
                    SmallGrip = WeatherState.RainSmallGrip,
                    Jag = WeatherState.RainJag,
                    Surfaces = Frame.Surfaces,
                    WipeSeconds = WeatherState.RainFrostSeconds,
                    Fall = (Vector3)Vector3D.TransformNormal((Vector3D)entry.Flow, entry.WorldInv),
                    Lee = WeatherState.RainLee,
                    Even = true,
                    Wanted = MapsWanted,
                    Soaked = _soaked,
                    Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
                };

                // Only where there is something to see them on (Scene.Glass.cs): with glass only, the maps that a pane near by reads, and none at all
                // with no glass within reach.
                bool any = true;
                if (WeatherState.RainGlassOnly)
                {
                    Scene.GlassView view = Visor.Camera(out Matrix renderView, out Matrix lens)
                        ? new Scene.GlassView(renderView, lens, entry.WorldInv) : default;
                    any = Scene.GlassNear(Frame, i, (Vector3)local, MapsWanted, view, out input.Hidden);
                }
                else
                    for (int map = 0; map < MapsWanted.Length; map++)
                        MapsWanted[map] = true;

                GlassInReach = any;
                if (!any)
                {
                    // (And nothing is looked up by the surfaces drawn, as no entry of the table is said to have drops.)
                    PaneShadow.Rest(seconds);
                    if (DropSim.DropCount > 0)
                        DropSim.Main.Clear();
                    DropSim.RestMain(seconds);
                    _simStepped = 0;
                    break;
                }

                // The drops are moved on at most about 75 times a second. At higher frame rates the
                // frames between show the maps as they are: a drop crosses a small part of a pixel in
                // that time, and it halves the work at 120 frames a second. (But not when the camera has moved a hand's breadth meanwhile:
                // the square that holds drops goes with it, also while the game is paused and no time passes.)
                _simWait += seconds;
                bool same = entry.Id == _simStepped;
                if (same && _simWait < 0.0133f && DropSim.View != null && !DropSim.Sharpening && Vector3.DistanceSquared((Vector3)local, _simAt) < 0.01f)
                {
                    _simEntry = i;
                    _simCentre = (Vector3)local;
                    _simOrigin = (Vector3)(entry.Offset / entry.Scale);
                    break;
                }

                input.Seconds = Math.Min(_simWait, 0.05f);
                _simWait = 0f;
                _simStepped = entry.Id;
                _simAt = (Vector3)local;

                // What keeps the rain off the glass near by: asked before any drop lands.
                long shelterStart = PerfTrace.On ? Perf.Now() : 0;
                input.Kept = PaneShadow.For(device, Frame, i, (Vector3)local, input.Seconds, Math.Max(quick, 0.05f), MapsWanted);
                PerfTrace.Leg(ref shelterStart, "windows: pane shelter");

                if (DropSim.Step(DropSim.Main, device, ref input))
                {
                    _simEntry = i;
                    _simCentre = (Vector3)local;
                    _simOrigin = (Vector3)(entry.Offset / entry.Scale);
                }

                break;
            }

            // Age the compact pane history even after the detailed maps have gone.
            if (!found)
            {
                DropSim.RestMain(seconds);
                PaneShadow.Rest(seconds);
                if (DropSim.Main.Grid == 0)
                    return;
                DropSim.Main.Clear();
                DropSim.Main.Grid = 0;
                _simStepped = 0;
            }
        }

        private static float _soaked, _soakAsk = 10f;       // rain landed so far (DropSim.Soaking); for how many seconds yet the ground is asked how long it has rained here
        private static Vector3D _soakPlace;

        /// <summary>
        /// The sum is of the rain the camera was in. Coming from far off into rain (a world entered in the middle of a storm, the plugin loaded again, a
        /// flight out of fair weather into a shower, a jump to another place), what stands there has been in it for longer: for how long, the
        /// wetness of the ground there tells (GroundRecord.cs: it belongs to the place and is kept with the world). True if glass already
        /// worked out is to be begun anew, as it was begun much too dry.
        /// </summary>
        internal static bool SoakHere(ref float soaked, ref float ask, ref Vector3D place, Vector3D camera, float seconds, float level, float groundWet)
        {
            // A new place. (Asked for some seconds: the record of the ground is read in on another thread.)
            if (Vector3D.DistanceSquared(camera, place) > 300.0 * 300.0)
            {
                place = camera;
                ask = Math.Max(ask, 5f);
            }

            if (ask <= 0f)
                return false;

            // (While nothing falls nothing is asked: glass dries in seconds and the ground does not. Rain that begins here then finds it dry, as it should.)
            ask -= seconds;
            float by = DropSim.SoakedBy(groundWet);
            if (level <= 0.02f || by <= soaked)
                return false;

            bool much = by > soaked * 2f + 100f;
            soaked = by;
            return much;
        }

        /// <summary>For the menu: whether the last grid looked at had glass near enough to the camera for drops to be worked out.</summary>
        public static bool GlassInReach;

        private static readonly bool[] MapsWanted = new bool[DropSim.Levels * 3];

        /// <summary>How much rain has landed on what is out in it (see DropSim.Soaking), for the menu and the checks.</summary>
        internal static float Soaked => _soaked;

        // How many drops land, against the normal: from how hard it rains; in cloud with no rain, as many as that little rain would give; and with the test
        // control (WeatherState.GlassHand), as many as rain that hard would bring. (With the test control in dry weather it was as many as no rain
        // brings, a sixtieth, and nothing was to be seen of it for minutes.)
        private static float DropAmount
        {
            get
            {
                float air = MathHelper.Clamp(WeatherState.WeatherAir, 0f, 1f);
                float by = Math.Max(WeatherState.RainDropAmountNow, 14f * _inCloud * air);
                if (!WeatherState.GlassAuto && WeatherState.RainDropAmountAuto)
                    by = Math.Max(by, WeatherState.AutoDropAmount(WeatherState.GlassHand) * air);
                return by * WeatherState.GlassAmount;
            }
        }

        /// <summary>Writes the constant buffer contents. Separate and free of Direct3D so it can be checked without the game.</summary>
        internal static void Fill(float* f, Scene.Frame frame, Vector3D camera, bool mapsBound, float ahead)
        {
            for (int i = 0; i < FloatCount; i++)
                f[i] = 0f;

            // (Every setting's value as used, already held to its range: one copy for the whole of the filling.)
            Resolved use = Resolved.Now;
            f[0] = WeatherState.Scatter;
            f[1] = WeatherState.Probe;
            f[2] = frame.Count;
            f[3] = 1f;

            f[4] = WeatherState.DebugView ? 1f : 0f;
            f[5] = WeatherState.ShelterEnabled ? 1f : 0f;
            f[6] = WeatherState.TerrainEnabled ? 1f : 0f;
            // The shader does nothing at all when this is 0. It used to be the deepest build-up alone, so
            // once the wetness under them had dried, whatever drops, mist and frost were still fading
            // went in one frame. They keep it alive now until they are gone themselves.
            float grain = GlassGrainBuilt * AirHaze * WeatherState.RainFrost;
            float mist = GlassMistBuilt * AirHaze;
            float stillFading = Math.Max(mist * WeatherState.RainMist, grain);
            if (_simEntry >= 0 && DropSim.DropCount > 0)
                stillFading = Math.Max(stillFading, 0.01f);
            // (And the deepest of what lies on any ground that can be seen from here.)
            bool lies = GroundRecord.Drawn;
            f[7] = Math.Max(Math.Max(frame.MaxDepth, Math.Min(stillFading, 1f)), lies ? GroundRecord.InSight : 0f);

            // (With the first row, in the place it leaves over: which ground fault view is asked for. Nothing else is done
            // for that view on this side: the shader works its colours out from what it is sent anyway.)
            Put(f + 8, frame.GroundRow0, WeatherState.GroundView);
            Put(f + 12, frame.GroundRow1, 0f);
            Put(f + 16, frame.GroundRow2, 0f);
            Material inUse = Materials.Now;
            Put(f + 20, frame.GroundBuilt.Of(inUse));
            PutBuilt(f, 0, ref frame.GroundBuilt);
            // A weighted side blend cannot exceed the largest face. Leave a margin
            // below the 0.002 layer threshold and include the unowned fallback.
            bool rainOnly = _loose.Y + _loose.Z < 0.001f &&
                frame.GroundBuilt.Snow.Most + frame.GroundBuilt.Dust.Most < 0.001f;
            PutLook(f + LookIndex, Materials.Snow);
            PutLook(f + LookIndex + 8, Materials.Dust);
            Vector3D planetCentre = frame.PlanetCentre;
            float planetReach = frame.PlanetRadius;
            GroundRecord.Place(ref planetCentre, ref planetReach);
            Put(f + PlanetIndex, (Vector3)(planetCentre - camera), planetReach);
            Put(f + FlowIndex, frame.GroundFlow, DropSim.TallestDrop(WeatherState.RainSpread));
            for (int i = 0; i < frame.Count; i++)
                Put(f + FlowIndex + 4 + i * 4, frame.Entries[i].Flow, 0f);
            Put(f + RainIndex, new Vector3(WeatherState.DropSizeNow, WeatherState.RainDropAmountNow * WeatherState.GlassAmount, WeatherState.RainBend), WeatherState.RainGlassOnly ? 2f : 1f);

            Put(f + AirIndex, new Vector3(WeatherState.FallSpeedNow, MathHelper.Clamp(WeatherState.WeatherDensity, 0f, 2f), WeatherState.AirScale), 1f);

            // Drop travel is added up on the game thread; carry it on to the moment being drawn.
            PutMotion(f + MotionIndex, frame.GroundMoved, frame.GroundPath, frame.GroundRate, ahead);
            PutMotion(f + MotionMIndex, frame.GroundMovedM, frame.GroundPathM, frame.GroundRateM, ahead);
            PutMotion(f + MotionSIndex, frame.GroundMovedS, frame.GroundPathS, frame.GroundRateS, ahead);
            for (int i = 0; i < frame.Count; i++)
            {
                ref Scene.Entry moving = ref frame.Entries[i];
                PutMotion(f + MotionIndex + 8 + i * 8, moving.Moved, moving.Path, moving.Rate, ahead);
                PutMotion(f + MotionMIndex + 8 + i * 8, moving.MovedM, moving.PathM, moving.RateM, ahead);
                PutMotion(f + MotionSIndex + 8 + i * 8, moving.MovedS, moving.PathS, moving.RateS, ahead);
            }

            f[StormIndex] = frame.Supply + frame.SupplyRate * ahead;
            f[StormIndex + 1] = WeatherState.StormHere;
            f[StormIndex + 2] = WeatherState.RainMist;
            f[StormIndex + 3] = WeatherState.RainFilm;

            Put(f + SimIndex, _simCentre, _simEntry);
            Put(f + SimIndex + 4, _simOrigin, _dropLevel);
            f[SimIndex + 8] = DropSim.Period;
            f[SimIndex + 9] = DropSim.Reach;
            f[SimIndex + 10] = DropSim.Period / DropSim.Resolution;     // (only a shader from before there were three below reads it)
            f[SimIndex + 11] = grain;
            DropSim.Fill(f + SetsIndex, f + SetWideIndex);
            f[MoreIndex] = WeatherState.RainFrostHold;

            // Lamps near the camera, for glints in drops on glass: where each is from the camera, how
            // far it reaches, its colour, and for a beam which way it points and how wide it is.
            int lamps = WeatherState.RainGlint > 0f ? Lights.Copy(Lamps) : 0;

            // Lightning, as one more light for drops on glass to catch (two, if two flashes are lit at once): where the flash
            // is, however far off, as bright as it is from here, and wide, since what is seen of a flash is mostly the
            // cloud it lights up: a patch of sky some twenty degrees across, not a point. (`Wide`: how wide, as an angle.)
            int flashes = 0;
            if (WeatherState.RainGlint > 0f && WeatherSurfaces.Lightning.Active)
            {
                WeatherSurfaces.Lightning.Fill(camera, out Vector4 at0, out _, out Vector4 hue0, out Vector4 at1, out _, out Vector4 hue1);
                for (int n = 0; n < 2; n++)
                {
                    Vector4 at = n == 0 ? at0 : at1, hue = n == 0 ? hue0 : hue1;
                    if (at.W <= 0.001f)
                        continue;
                    int slot = lamps < Lamps.Length ? lamps++ : Lamps.Length - 1 - flashes;       // (in place of the last lamp, if all eight are taken)
                    var to = new Vector3(at.X, at.Y, at.Z);
                    float far = to.Length();
                    Lamps[slot] = new Lights.Lamp
                    {
                        Place = camera + (Vector3D)to,
                        Range = far * 1000f + 1000f,
                        Color = new Vector3(hue.X, hue.Y, hue.Z) * (at.W * BoltShadow.Planet(camera, at).Both * 0.6f / (1f + far * far / (2500f * 2500f))),
                        Cone = -1f,
                        Aim = Vector3.Zero,
                        Wide = 0.35f,
                    };
                    flashes++;
                }
            }
            f[MoreIndex + 1] = lamps;
            f[MoreIndex + 2] = WeatherState.RainGlint;
            f[MoreIndex + 3] = mist;
            f[LastIndex] = WeatherState.RainLee;
            f[LastIndex + 1] = GlassGrainBuilt;
            f[LastIndex + 2] = GlassMistBuilt;
            f[LastIndex + 3] = 1f;

            f[WetIndex] = use.WetShineFar;
            f[WetIndex + 1] = use.Puddles;
            f[WetIndex + 2] = use.SkyLightIndoors;
            f[WetIndex + 3] = Sky.SkyLight != null ? 1f : 0f;
            f[WetIndex + 4] = use.PuddleSize;
            f[WetIndex + 5] = use.PuddleCover;
            f[WetIndex + 6] = use.WetSheen;
            f[WetIndex + 7] = use.SnowBright;     // (over a half: the shader takes that as these being set)
            PuddleShore.Fill(f + ShoreIndex, frame);
            Ripples.Fill(f + RippleIndex);

            // What lies on the ground, the planet over, is a picture of its own (GroundRecord): here is only how it is laid out.
            f[LiesIndex] = GroundRecord.Wide;
            f[LiesIndex + 1] = GroundRecord.Tall;
            f[LiesIndex + 2] = GroundRecord.ComingView != null ? 1f : 0f;
            f[LiesIndex + 3] = 0f;      // (a shader built from a text before the record had heights would take them for dust: to it there is no record)
            GroundRecord.Fill(f + NearIndex, camera - planetCentre);
            f[FlatIndex + 3] = lies ? 1f : 0f;
            SnowGround.Fill(f + SnowLightIndex, use);

            for (int i = 0; i < lamps; i++)
            {
                float* l = f + LightsIndex + i * 12;
                Put(l, (Vector3)(Lamps[i].Place - camera), Lamps[i].Range);
                Put(l + 4, Lamps[i].Color, Lamps[i].Cone);
                Put(l + 8, Lamps[i].Aim, Lamps[i].Wide);
            }

            for (int i = 0; i < frame.Count; i++)
            {
                ref Scene.Entry entry = ref frame.Entries[i];
                float* e = f + (HeaderVectors + i * EntryVectors) * 4;

                ShelterMath.BuildRows(ref entry.WorldInv, entry.Rides ? frame.CameraThen : camera, entry.Scale, entry.Offset, out Vector4 r0, out Vector4 r1, out Vector4 r2);
                Put(e, r0);
                Put(e + 4, r1);
                Put(e + 8, r2);
                // Negative values are markers (no map, or a character's entry) and pass through untouched.
                Put(e + 12, entry.Size, entry.AtlasX < 0f || mapsBound ? entry.AtlasX : -1f);
                Put(e + 16, entry.Built.Of(inUse));
                PutBuilt(f, 1 + i, ref entry.Built);
                rainOnly = rainOnly && entry.Built.Snow.Most + entry.Built.Dust.Most < 0.001f;
            }
            Put(f + LooseIndex, _loose, rainOnly ? 2f : 1f);
        }

        // What has built up of each material on the ground (which 0) or on an entry (its number and one).
        private static void PutBuilt(float* f, int which, ref BuiltUp built)
        {
            Put(f + WetOnIndex + which * 8, built.Wet);
            Put(f + SnowOnIndex + which * 8, built.Snow);
            Put(f + DustOnIndex + which * 8, built.Dust);
        }

        private static void PutLook(float* target, Material material)
        {
            Put(target, material.Colour, material.Gloss);
            target[4] = material.Opacity;
            target[5] = material.Crevice;
            target[6] = material.WetDarkens;
        }

        // Six sides, as a pair of vectors: +X +Y +Z, then -X -Y -Z.
        private static void Put(float* target, in SixSides sides)
        {
            Put(target, new Vector3(sides.PX, sides.PY, sides.PZ), 0f);
            Put(target + 4, new Vector3(sides.NX, sides.NY, sides.NZ), 0f);
        }

        // How far drops have been carried, carried on to the moment being drawn, and how fast they are going.
        private static void PutMotion(float* target, Vector3 moved, float path, Vector3 rate, float ahead)
        {
            Put(target, moved + rate * ahead, path + rate.Length() * ahead);
            Put(target + 4, rate, 1f);
        }

        private static void Put(float* target, Vector3 xyz, float w)
        {
            target[0] = xyz.X;
            target[1] = xyz.Y;
            target[2] = xyz.Z;
            target[3] = w;
        }

        private static void Put(float* target, Vector4 value)
        {
            target[0] = value.X;
            target[1] = value.Y;
            target[2] = value.Z;
            target[3] = value.W;
        }

        private static void ReleaseTexture()
        {
            ShaderResourceView oldView = _view;
            Texture3D oldTexture = _texture;
            _view = null;
            _texture = null;
            _textureVersion = -1;
            oldView?.Dispose();
            oldTexture?.Dispose();
        }

        private static void Upload(Device device, Scene.Atlas atlas)
        {
            // Same size as last time (the usual case while a room is filling or clearing): overwrite in place.
            if (_texture != null && _view != null && _textureSize.X == atlas.X && _textureSize.Y == atlas.Y && _textureSize.Z == atlas.Z)
            {
                fixed (byte* pointer = atlas.Data)
                    device.ImmediateContext.UpdateSubresource(new SharpDX.DataBox((IntPtr)pointer, atlas.X, atlas.X * atlas.Y), _texture, 0);

                _textureVersion = atlas.Version;
                return;
            }

            ReleaseTexture();

            var description = new Texture3DDescription
            {
                Width = atlas.X,
                Height = atlas.Y,
                Depth = atlas.Z,
                MipLevels = 1,
                Format = Format.R8_UNorm,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
                CpuAccessFlags = CpuAccessFlags.None,
                OptionFlags = ResourceOptionFlags.None,
            };

            fixed (byte* pointer = atlas.Data)
            {
                var box = new SharpDX.DataBox((IntPtr)pointer, atlas.X, atlas.X * atlas.Y);
                _texture = GpuMemory.Made(new Texture3D(device, description, new[] { box }), "ShelterFeed.texture");
            }

            _view = new ShaderResourceView(device, _texture);
            _textureVersion = atlas.Version;
            _textureSize = new Vector3I(atlas.X, atlas.Y, atlas.Z);
            Diag.Mark("render: sealed-room texture created, " + atlas.X + "x" + atlas.Y + "x" + atlas.Z);
        }

        private static void PassBeginPostfix(object __instance)
        {
            if (_stopped || _constants == null)
                return;

            try
            {
                DeviceContext context = _contextFromPass(__instance);
                Bind(context);

                if (SceneForOldGlass && context != null && __instance.GetType() == _oldGlassPass)
                    BindScene(context);
            }
            catch (Exception ex)
            {
                LogError("pass bind", ex);
            }
        }

        private static void Stage2BeginPostfix(object RC)
        {
            if (_stopped || _constants == null)
                return;

            try
            {
                Bind(_contextFromRc(RC));
            }
            catch (Exception ex)
            {
                LogError("G-buffer bind", ex);
            }
        }

        private static bool FindScene()
        {
            try
            {
                Type gbuffer = AccessTools.TypeByName("VRage.Render11.Resources.MyGBuffer");
                Type bindable = AccessTools.TypeByName("VRage.Render11.Resources.ISrvBindable");
                Type depthStencil = AccessTools.TypeByName("VRage.Render11.Resources.IDepthStencil");
                _oldGlassPass = AccessTools.TypeByName("VRageRender.MyTransparentModelPass");
                if (gbuffer == null || bindable == null || depthStencil == null || _oldGlassPass == null)
                    return false;

                FieldInfo main = AccessTools.Field(gbuffer, "Main");
                PropertyInfo color = AccessTools.Property(gbuffer, "LBuffer");
                PropertyInfo resolved = AccessTools.Property(gbuffer, "ResolvedDepthStencil");
                PropertyInfo depth = AccessTools.Property(depthStencil, "SrvDepth");
                PropertyInfo view = AccessTools.Property(bindable, "Srv");
                if (main == null || color == null || resolved == null || depth == null || view == null)
                    return false;

                Expression buffer = Expression.Field(null, main);
                _sceneColor = Expression.Lambda<Func<ShaderResourceView>>(Expression.Convert(
                    Expression.Property(Expression.Convert(Expression.Property(buffer, color), bindable), view), typeof(ShaderResourceView))).Compile();
                _sceneDepth = Expression.Lambda<Func<ShaderResourceView>>(Expression.Convert(
                    Expression.Property(Expression.Convert(Expression.Property(Expression.Property(buffer, resolved), depth), bindable), view), typeof(ShaderResourceView))).Compile();

                // (These two only say what grows, SceneSurfaces: all else goes on without them.)
                try
                {
                    Func<string, Func<ShaderResourceView>> seen = name => Expression.Lambda<Func<ShaderResourceView>>(Expression.Convert(
                        Expression.Property(Expression.Convert(Expression.Property(buffer, AccessTools.Property(gbuffer, name)), bindable), view), typeof(ShaderResourceView))).Compile();
                    _sceneFaces = seen("GBuffer1");
                    _sceneCover = seen("GBuffer2");
                }
                catch (Exception ex)
                {
                    Plugin.Log("The game's pictures of surfaces were not found (" + ex.Message + "): rain splashes on grass and leaves as well.");
                }

                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log("Scene picture lookup failed: " + ex.Message);
                return false;
            }
        }

        // Raw Direct3D, like the plugin's own slots. If the picture happens to be the target being
        // drawn to at that moment, Direct3D leaves the slot empty by itself and the shader falls back.
        private static void BindScene(DeviceContext context)
        {
            try
            {
                ShaderResourceView color = _sceneColor();
                ShaderResourceView depth = _sceneDepth();
                if (color == null || depth == null)
                    return;

                context.PixelShader.SetShaderResource(SceneColorSlot, color);
                context.PixelShader.SetShaderResource(SceneDepthSlot, depth);
            }
            catch (Exception ex)
            {
                if (System.Threading.Interlocked.Increment(ref _sceneErrors) == 3)
                {
                    SceneForOldGlass = false;
                    Plugin.Log("Scene picture for the older glass pass turned off after errors: " + ex.Message);
                }
            }
        }

        private static void Bind(DeviceContext context)
        {
            if (context == null)
                return;

            long bindStarted = Perf.Now();
            try
            {
                BindNow(context);
            }
            finally
            {
                Perf.RenderSpent(bindStarted);
            }
        }

        /// <summary>The plugin's numbers for the game's lighting, which reads a few of them for lying snow (SnowLight.hlsli).</summary>
        internal static bool BindNumbers(DeviceContext context)
        {
            Buffer constants = _constants;
            if (constants != null)
                context.PixelShader.SetConstantBuffer(ConstantSlot, constants);
            return constants != null;
        }

        private static void BindNow(DeviceContext context)
        {
            FallShadow.Bind(context.PixelShader);
            if (RainFaces.Ready)
                RainFaces.Bind(context.PixelShader);
            if (RainDirections.Ready)
            {
                RainDirections.Bind(context.PixelShader);
                RainDirections.BindSeen(context.PixelShader);
            }
            Buffer constants = _constants;
            if (constants == null)
                return;

            context.PixelShader.SetConstantBuffer(ConstantSlot, constants);
            context.PixelShader.SetShaderResource(TextureSlot, _view);
            DropSim.Bind(context.PixelShader);
            context.PixelShader.SetSampler(DropSim.SamplerSlot, DropSim.Sampler);
            context.PixelShader.SetShaderResource(PaneShadow.TextureSlot, PaneShadow.View);
            PuddleShore.Bind(context.PixelShader);

            // What lies on the planet's ground. And what is coming down on it, for the one ground fault view that shows that,
            // and only while the view is on: for a while after it goes off the slot is emptied again, and then left alone.
            context.PixelShader.SetShaderResource(RecordSlot, GroundRecord.View);
            context.PixelShader.SetShaderResource(NearSlot, GroundRecord.NearView);
            SnowDeepLies.BindPaint(context.PixelShader);
            ShaderResourceView coming = GroundRecord.ComingView;
            if (coming != null)
            {
                context.PixelShader.SetShaderResource(ComingSlot, coming);
                _comingClears = ComingClears;
            }
            else if (_comingClears > 0)
            {
                _comingClears--;
                context.PixelShader.SetShaderResource(ComingSlot, null);
            }
        }

        // ---- the ground fault view -------------------------------------------------------------------------------

        /// <summary>What a ground fault view shows and what each of its colours means, for the chat and the menu.</summary>
        public static string GroundViewSays(int view)
        {
            switch (view)
            {
                case 1: return "1, did the layer run: green = ran and this ground passed the planet test (dark green: passed, but nothing is held anywhere, so the layer is not run); red = failed the planet test; grey = no planet given out; yellow = terrain switched off; blue = left out as a projection; magenta = the plugin's buffer is not reaching the shader; the ground's own colours = a shader built without the layer.";
                case 2: return "2, which level of the ground record this ground is read from: orange = the whole planet's own cells, deep blue = the finer level round the camera, light blue = the finest, and between two where one goes over into the other; the edges of the cells are drawn dark; purple = there is no record of this planet; magenta = buffer not reaching the shader.";
                case 3: return "3, what the record holds here, with nothing taken off it: red = snow, green = wet, blue = dust (mixed where there is more than one), brighter for more; grey = it holds nothing; purple = no record.";
                case 4: return "4, what took stored snow away: red = planet test, blue = slope, cyan = too thin for the cover rule; white = drawn (towards white: drawn in part); grey = no snow stored; purple = no record.";
                case 5: return "5, what is coming down on the ground now, as the record takes it: red = snow, green = rain, blue = dust, brighter for more; grey = nothing; brown = not known (no pass has been made with the view on yet, or the weather model has nothing to give); purple = no record.";
                default: return "off.";
            }
        }

        /// <summary>
        /// Everything the shader's choice of what to paint on the ground goes by, in words, to set beside the colours of the
        /// ground fault view: whether the scene's tracking is asleep, which planet has been given out, the record of what
        /// lies on its ground, and whether the feed and the game's shaders are as they should be.
        /// (Game thread. It reads what the drawing thread last copied, which is good enough for words.)
        /// </summary>
        public static string GroundStatus()
        {
            try
            {
                var c = System.Globalization.CultureInfo.InvariantCulture;
                var sb = new System.Text.StringBuilder();
                Vector3D camera = CameraNow;
                int view = WeatherState.GroundView;
                sb.Append("Ground fault view ").Append(view == 0 ? "off" : view.ToString(c)).Append(". Scene tracking ").Append(Scene.Idle ? "asleep" : "awake").Append(". ");
                float radius = Frame.PlanetRadius;
                if (radius > 0f)
                    sb.Append("Planet given out: its ground reaches ").Append((radius / 1000f).ToString("0.0", c)).Append(" km, camera ")
                        .Append((Vector3D.Distance(Frame.PlanetCentre, camera) / 1000.0).ToString("0.0", c)).Append(" km from its middle.");
                else
                    sb.Append("NO planet given out (radius 0): no ground passes the planet test.");

                sb.AppendLine().Append(GroundRecord.Says());
                if (!GroundRecord.Drawn) sb.Append(" It is NOT on the graphics card for this planet, so nothing is painted on the ground.");
                if (!WeatherState.TerrainEnabled) sb.Append(" Terrain is switched off.");
                if (!WeatherState.SkyModel) sb.Append(" The weather model is off: only weather set by hand falls, round the camera.");
                else if (!WeatherMap.UnderKnown) sb.Append(" The weather model has nothing for this place yet.");
                sb.Append(Sky.RainKnown ? "" : " (Sky not drawn yet: only the steady rain of the conditions is laid.)")
                    .AppendLine().Append("Feed errors ").Append(_errors.ToString(c)).Append(_stopped ? ", STOPPED" : "")
                    .Append(ShaderInstaller.GameIsBehind ? "; the game's shaders are BEHIND this build." : "; the game's shaders are this build's.");
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "Ground fault view: " + ex.Message;
            }
        }

        /// <summary>Call after the patches are removed.</summary>
        public static void Dispose()
        {
            _stopped = true;
            Ready = false;

            ShaderResourceView view = _view;
            Texture3D texture = _texture;
            Buffer constants = _constants;
            _view = null;
            _texture = null;
            _constants = null;
            _textureVersion = -1;

            // Direct3D keeps its own reference to anything still bound, so letting go here is safe.
            try { view?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
            try { constants?.Dispose(); } catch { }
            GroundRecord.Release();
            FallShadow.Release();
            WetKept.Release();
            LightLattice.Release();
            Visor.Reset();
            PaneShadow.Drop();
            DropSim.Reset();
            PuddleShore.Release();
        }

        private static void LogError(string where, Exception ex)
        {
            // These run every frame on render threads: say it a few times, then go quiet and stop.
            int count = System.Threading.Interlocked.Increment(ref _errors);
            if (count <= 3)
                Plugin.Log("Shader feed error in " + where + ": " + ex);
            if (count == 3)
            {
                _stopped = true;
                Plugin.Log("Shader feed stopped after repeated errors.");
            }
        }
    }
}
