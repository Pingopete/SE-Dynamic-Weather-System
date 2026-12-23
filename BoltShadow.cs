using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MathHelper = VRageMath.MathHelper;
using Matrix = VRageMath.Matrix;
using Vector3 = VRageMath.Vector3;
using Vector3D = VRageMath.Vector3D;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// What keeps the light of lightning off the world: the planet, for every flash; and for the stronger of two bolts outside the cloud also blocks, ground, hills and cloud, as a shadow.
    ///
    /// THE PLANET. A flash fell off with the distance and with nothing else, so a storm under the horizon lit the ground from below. Now the way from a place to the flash is asked how high
    /// it goes over the ground, taken as a ball (Clears): the light goes under the horizon by degrees, as wide as the glow in the cloud is, and what is thrown about by the lit cloud a little later.
    /// At the camera that is a sum or two for a flash (Behind), and is taken off whatever goes by the camera: the picture of the sky's light, the lattices, drops and glass. The ground in
    /// view is asked place by place (SurfaceFlash.hlsli), but only while a flash is so far off that it could be under the horizon of any of it.
    ///
    /// THE SHADOW. The strict rule on cost: nothing at all in frames without a bolt outside the cloud. So the game's lighting is not touched: the frames with one have a lighting shader of
    /// their own (LightFew.cs, the third and fourth), as the picture itself has (Shaders\BoltShadow.hlsl: one place for 8 x 8 pixels, kept from stroke to stroke while the camera stands).
    /// The bolt's faint way down, before it blazes, has the shadow already, so nothing comes late.
    ///
    /// A flash inside cloud has none of the second, and costs what it did.
    /// </summary>
    internal static unsafe partial class BoltShadow
    {
        /// <summary>Where the lighting finds the picture. Must match SurfaceFlash.hlsli.</summary>
        private const int Slot = 126;
        private const int Coarse = 8;                   // pixels to a place each way. Must match BoltShadow.hlsl
        private const float Reach = 8000f;              // metres from the light: the shadow is gone there, by degrees (the light itself is down to a tenth)
        private const double KeptFor = 0.1;             // seconds that a picture is kept at the most: people go on

        // ---- the planet in the way ------------------------------------------------------------------------------------------

        /// <summary>How wide the glow of a flash is, metres on the stock planet: of what comes straight from it, and of the cloud it lights.</summary>
        private const double Glow = 800.0, LitCloud = 2500.0;

        /// <summary>How much of the light from `to` (from the place) clears a planet of that radius: 1 all of it, 0 none. `rel`: the place from its middle. (WS_FlashClears, SurfaceFlash.hlsli, is the same.)</summary>
        internal static double Clears(Vector3D rel, Vector3D to, double ground, double wide)
        {
            double t = MathHelper.Clamp(-Vector3D.Dot(rel, to) / Math.Max(to.LengthSquared(), 1.0), 0.0, 1.0);
            return MathHelper.Clamp(0.5 + 0.5 * ((rel + to * t).Length() - Math.Min(ground, rel.Length() - 2.0)) / Math.Max(wide * t, 1e-3), 0.0, 1.0);
        }

        /// <summary>What the planet leaves of one flash at the camera, and what the lighting has to know to ask it of another place.</summary>
        internal struct Behind
        {
            public float Ground;                        // the ground between here and there, taken as a ball: its radius (0: no planet is known)
            public float Glow, LitCloud;                // how wide the light is
            public float Straight, Round;               // how much of what comes straight, and of what is thrown about, gets to the camera
            public bool Asks;                           // it is so far off that it may be under the horizon of a place in view

            public float Both => 0.75f * Straight + 0.25f * Round;

            public static readonly Behind Nothing = new Behind { Straight = 1f, Round = 1f };
        }

        internal static Behind Planet(Vector3D camera, Vector4 at)
        {
            PlanetFrame frame = Planets.Now;
            if (at.W <= 0f || frame?.Sky == null)
                return Behind.Nothing;
            Vector3D rel = camera - frame.Sky.Centre, to = new Vector3D(at.X, at.Y, at.Z);
            double low = frame.GroundKnown ? frame.LowGround : frame.Sky.MinRadius, ground = low;
            // (The lower of the ground here and the ground under the flash: from a hilltop the plain is seen beyond its own horizon, and on high country all of it is high.)
            if (frame.GroundKnown)
                ground = Math.Max(Math.Min((Sky.GroundUnder(camera) - frame.Sky.Centre).Length(), (Sky.GroundUnder(camera + to) - frame.Sky.Centre).Length()), low);
            return Planet(rel, to, ground, Resolved.Now?.Planet.AirDepthLess ?? 1f);
        }

        internal static Behind Planet(Vector3D rel, Vector3D to, double ground, double small)
        {
            var it = new Behind { Ground = (float)ground, Glow = (float)(Glow * small), LitCloud = (float)(LitCloud * small) };
            it.Straight = (float)Clears(rel, to, ground, it.Glow);
            it.Round = (float)Clears(rel, to, ground, it.LitCloud);
            double high = Math.Max((rel + to).Length() - ground, 0.0);
            it.Asks = it.Round < 1f || to.Length() > 0.5 * Math.Sqrt(2.0 * ground * high);
            return it;
        }

        // ---- which bolt throws the shadow -----------------------------------------------------------------------------------

        // Kept by itself for each bolt that is lit, or was a moment ago: in a big storm two and three flicker at once, and the shadow goes to and fro between them with the light. Each time it has
        // to be the shadow it was, with the hills in it from the first instant.
        private sealed class Chosen
        {
            public float Seed;                          // tells one bolt from another
            public long LitAt;                          // when it was last lit
            public bool Asked;                          // its skyline is being worked out, or has been (BoltShadow.Hills.cs)
            public volatile Skyline Sky;
            public Vector4[] High;                      // what that is written into
            public volatile bool Done;                  // nobody writes there any more
            public float Peak;                          // the most light it has given at the camera
            public float Strength;                      // of its shadow, 0 to 1
            public Vector3D From, To, Light;            // its channel, and the place that the light is taken to come from
            public Vector3 Tall;                        // from there to the top of the bright part
        }

        private static readonly object Gate = new object();
        private static readonly Chosen NoBolt = new Chosen();
        private static readonly List<Chosen> Bolts = new List<Chosen>();
        private static Chosen _bolt = NoBolt;           // the one that throws the shadow
        private static volatile bool _on;               // _bolt throws a shadow in this frame

        private static float Setting => MathHelper.Clamp(Resolved.Now?.LightningShadows ?? 0f, 0f, 1f);

        // The bolt of a flash: the one it was, or a new one.
        private static Chosen Of(Vector3D camera, Vector4 at, Vector4 to)
        {
            foreach (Chosen one in Bolts)
                if (one.Seed == to.W)
                    return one;
            Vector3D from = camera + new Vector3D(at.X, at.Y, at.Z), end = camera + new Vector3D(to.X, to.Y, to.Z), up = from - end;
            double length = up.Length();
            up = length > 1.0 ? up / length : Vector3D.Up;
            Vector3D centre = Planets.Now?.Sky?.Centre ?? end - up;
            var bolt = new Chosen { Seed = to.W, From = from, To = end };
            // (One that comes to ground: from the bright part near its foot, where shadows are long. One that runs across under the cloud: from its middle.)
            if (Vector3D.Dot(up, Vector3D.Normalize(end - centre)) > 0.5)
            {
                // (Higher for one further off, or a rise of the ground of a few metres would put a mile of country in its shade. As it was when it struck: it does not wander as the camera goes.)
                double high = Math.Min(0.3 * length, MathHelper.Clamp(0.25 * (end - camera).Length(), 200.0, 450.0) * Resolved.Now.Planet.AirDepthLess);
                bolt.Light = end + up * high;
                bolt.Tall = (Vector3)(up * (0.5 * high));
            }
            else
            {
                bolt.Light = (from + end) * 0.5;
                bolt.Tall = (Vector3)(up * Math.Min(0.15 * length, 150.0));
            }

            Bolts.Add(bolt);
            return bolt;
        }

        // Of the two flashes lit, the bolt that throws the shadow: the one that is plainly the brighter just now. Not the one that will be: another bolt on its faint way down took the shadow from
        // one that blazed, and the blazing one then shone through hills.
        private static void Choose(Vector3D camera, Vector4 at0, Vector4 to0, Vector4 hue0, Vector4 at1, Vector4 to1, Vector4 hue1)
        {
            float setting = Setting;
            long now = Stopwatch.GetTimestamp();
            for (int k = Bolts.Count - 1; k >= 0; k--)
                if (now - Bolts[k].LitAt > Stopwatch.Frequency)
                {
                    if (_bolt == Bolts[k])
                        _bolt = NoBolt;
                    Over(Bolts[k]);
                    Bolts.RemoveAt(k);
                }

            Chosen best = null;
            float most = 0f, its = 0f;                  // the light of the brightest just now, and of the one that has the shadow
            for (int n = 0; n < 2 && setting > 0f; n++)
            {
                Vector4 at = n == 0 ? at0 : at1, to = n == 0 ? to0 : to1, hue = n == 0 ? hue0 : hue1;
                if (at.W <= 0f || to.W < 0f)
                    continue;
                Chosen bolt = Of(camera, at, to);
                bolt.LitAt = now;
                // (One too far off to throw a shadow here does not take it from one that does: a storm twelve kilometres away put out the shadows of a bolt close by between its strokes.)
                if ((camera - bolt.Light).LengthSquared() >= 9000.0 * 9000.0)
                    continue;
                float light = at.W * Resolved.Now.LightningGround * 0.65f * Resolved.Now.WxCloudBright / (1f + (at.X * at.X + at.Y * at.Y + at.Z * at.Z) / 6250000f);
                // (On its way down it has a fifteenth of its light: Lightning.Bright.)
                bolt.Peak = Math.Max(bolt.Peak, hue.W < 1f ? light / 0.065f : light);
                if (bolt == _bolt)
                    its = light;
                if (best == null || light > most)
                {
                    best = bolt;
                    most = light;
                }
            }

            if (best == null)
            {
                _on = false;
                return;
            }

            if (its <= 0f || most > 1.5f * its)
                _bolt = best;
            // Not where it cannot be seen: so far off that nothing near it is made out, or by day beside the light of the sky.
            Vector3D sky = Planets.Now?.Sky != null ? Vector3D.Normalize(camera - Planets.Now.Sky.Centre) : Vector3D.Up;
            float day = 0.25f * MathHelper.Clamp(2.5f * (float)Vector3D.Dot(sky, (Vector3D)(Planets.Now?.Sun ?? Vector3.Down)) + 0.05f, 0f, 1f);
            float beside = day <= 0f ? 1f : MathHelper.Clamp((_bolt.Peak / day - 0.04f) / 0.04f, 0f, 1f);
            float near = MathHelper.Clamp((9000f - (float)(camera - _bolt.Light).Length()) / 2000f, 0f, 1f);
            _bolt.Strength = setting * beside * near;
            _on = _bolt.Strength > 0.004f;
        }

        /// <summary>
        /// For whatever goes by the light at the camera (the lattices, the picture of the sky's light): what the planet leaves of a flash there; and while a bolt throws its shadow, the flash is
        /// put half way between where it is in its cloud and the bright part of its channel, as far off as it was, so that it lights the sides of things as its shadow falls.
        /// </summary>
        internal static Behind Here(Vector3D camera, ref Vector4 at, Vector4 to)
        {
            Behind behind = Planet(camera, at);
            if (!_on || at.W <= 0f || to.W < 0f)
                return behind;
            Chosen bolt = _bolt;
            if (to.W == bolt.Seed)
            {
                Vector3 way = Between(camera, at, bolt, out float far);
                at = new Vector4(way * far, at.W);
            }

            return behind;
        }

        private static Vector3 Between(Vector3D camera, Vector4 at, Chosen bolt, out float far)
        {
            var to = new Vector3(at.X, at.Y, at.Z);
            far = Math.Max(to.Length(), 1f);
            return Vector3.Normalize(to / far + Vector3.Normalize((Vector3)(bolt.Light - camera)) * bolt.Strength);
        }

        // ---- the picture ----------------------------------------------------------------------------------------------------

        private struct Constants
        {
            public Vector4 Lens, Right, Up, Back, Size, At, Tall, Planet, SkyUp, SkyToward, SkyAside, From, To;
        }

        private static string Text => ShaderText.Get("BoltShadow.hlsl");
        internal static void Shaders(List<string[]> into) { into.Add(new[] { Text, "CSBolt", "cs_5_0" }); }

        private static Device _device;
        private static DeviceContext _context;
        private static ComputeShader _shader;
        private static Task<byte[]> _making;
        private static Buffer _constants;
        private static SamplerState _smooth;
        private static Texture2D _picture;
        private static UnorderedAccessView _into;
        private static ShaderResourceView _view;
        private static int _wide, _tall;
        private static bool _failed;

        // What the picture was worked out for.
        private static float _ofSeed;
        private static Vector3D _ofCamera;
        private static Matrix _ofView;
        private static Vector4 _ofLens;
        private static long _ofTime;
        private static bool _ofBox;
        private static Skyline _ofSky;
        private static readonly Vector4[] _ofGrids = new Vector4[RainStops.Most * 3];      // where the grids near by were: beside one under way a picture of a tenth of a second ago is ten metres off

        // (For the check: how often it was worked out; and the box of cloud, which the drawing of the cloud has in the game.)
        internal static int Made;
        internal static ShaderResourceView TestBox;
        internal static ShaderResourceView TestSees => _view;
        internal static float TestSeed => _bolt.Seed;
        internal static Vector3D TestLight => _bolt.Light;
        internal static Vector3 TestTall => _bolt.Tall;
        internal static void TestForget(bool pictureAlone = false) { lock (Gate) { _ofSeed = 0f; if (pictureAlone) return; Bolts.ForEach(Over); Bolts.Clear(); _bolt = NoBolt; _on = _shows = false; _ofSeed = 0f; } }

        /// <summary>A bolt throws its shadow in this frame, and the picture of that is there.</summary>
        private static bool _shows;

        /// <summary>
        /// On whichever thread the game sets its lighting down on, before that: finds which bolt throws a shadow and works the picture out if it has to be. Without a flash it looks at one
        /// word and goes. Never throws.
        /// </summary>
        internal static void Draw(Device device, DeviceContext game, ShaderResourceView depth, Matrix view, Matrix projection)
        {
            if (!Lightning.Active)
            {
                if (_on || _shows)
                    lock (Gate)
                        _on = _shows = false;
                if (Lightning.Near && _shader == null && Setting > 0f && device != null && !_failed)
                    try
                    {
                        Ready(device);      // (made off to the side while the storm comes, so that the first bolt has it)
                    }
                    catch (Exception ex)
                    {
                        // (Thrown on from here it took the sun's light on surfaces and the cloud's shadow with it, in every frame until the storm was gone.)
                        Stopped(ex);
                    }
                return;
            }

            if (_failed || device == null || game == null || depth == null || Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f)
                return;
            Vector3D camera = ShelterFeed.CameraNow;
            Lightning.Fill(camera, out Vector4 at0, out Vector4 to0, out Vector4 hue0, out Vector4 at1, out Vector4 to1, out Vector4 hue1);
            Coming.Clear();
            if (Setting > 0f && (to0.W >= 0f || to1.W >= 0f))
                Lightning.Coming(camera, Coming);
            Cast(device, game, depth, camera, view, projection, at0, to0, hue0, at1, to1, hue1);
        }

        // All bolts that are not over, those not yet among the two brightest too (Lightning.Coming): only so that their hills are there when they strike.
        internal static readonly List<KeyValuePair<Vector4, Vector4>> Coming = new List<KeyValuePair<Vector4, Vector4>>();

        /// <summary>The same for two flashes as they are handed over (and for the check: LightCheck.Bolt.cs).</summary>
        internal static void Cast(Device device, DeviceContext game, ShaderResourceView depth, Vector3D camera, Matrix view, Matrix projection, Vector4 at0, Vector4 to0, Vector4 hue0, Vector4 at1, Vector4 to1, Vector4 hue1)
        {
            lock (Gate)
            {
                try
                {
                    _shows = false;
                    Choose(camera, at0, to0, hue0, at1, to1, hue1);
                    foreach (KeyValuePair<Vector4, Vector4> one in Coming)
                        if (one.Value.W >= 0f)
                            Of(camera, one.Key, one.Value).LitAt = Stopwatch.GetTimestamp();
                    foreach (Chosen one in Bolts)
                        Hills(one, camera);
                    if (!_on)
                        return;
                    FallShadow.Keep(FallShadow.Straight);       // (so that the blocks of the grids near by are to hand though nothing falls here)
                    if (!Ready(device))
                    {
                        _on = false;            // (never the light without its shadow for a stroke and then with it: until it is there all is as it was)
                        return;
                    }

                    int wide, tall;
                    using (var picture = depth.ResourceAs<Texture2D>())
                    {
                        wide = picture.Description.Width;
                        tall = picture.Description.Height;
                    }

                    Work(device, game, depth, camera, view, projection, wide, tall);
                    _shows = true;
                }
                catch (Exception ex)
                {
                    Stopped(ex);
                }
            }
        }

        private static void Stopped(Exception ex)
        {
            _failed = true;
            _on = _shows = false;
            try { _context?.ClearState(); _context?.FinishCommandList(false)?.Dispose(); } catch { }
            Plugin.Log("Shadows of lightning stopped: lightning lights the world without them until the plugin is loaded again. " + ex);
        }

        private static void Work(Device device, DeviceContext game, ShaderResourceView depth, Vector3D camera, Matrix view, Matrix projection, int wide, int tall)
        {
            var lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), projection.M33, projection.M43);
            int across = (wide + Coarse - 1) / Coarse, down = (tall + Coarse - 1) / Coarse;
            bool made = _picture == null || across != _wide || down != _tall;
            if (made)
                Picture(device, across, down);
            int which = 0;
            ShaderResourceView cloud = TestBox ?? Sky.FlashBoxFor(_bolt.From, out which);
            bool sky = SkylineReady(device);
            long now = Stopwatch.GetTimestamp();
            // (Read from a camera that has turned or gone a little it is still right: it knows the camera it was drawn from. Only what has come into view since is missing.)
            if (!made && _ofSeed == _bolt.Seed && _ofBox == (cloud != null) && _ofSky == (sky ? _sky : null) && _ofLens == lens && (now - _ofTime) / (double)Stopwatch.Frequency < KeptFor && Vector3D.DistanceSquared(camera, _ofCamera) < 0.02 * 0.02 && FallShadow.Unmoved(_ofGrids)
                && Vector3.DistanceSquared(new Vector3(view.M13, view.M23, view.M33), new Vector3(_ofView.M13, _ofView.M23, _ofView.M33)) < 1e-6f
                && Vector3.DistanceSquared(new Vector3(view.M12, view.M22, view.M32), new Vector3(_ofView.M12, _ofView.M22, _ofView.M32)) < 1e-6f)
                return;

            PlanetFrame frame = Planets.Now;
            var data = new Constants
            {
                Lens = lens,
                Right = new Vector4(view.M11, view.M21, view.M31, 0f),
                Up = new Vector4(view.M12, view.M22, view.M32, 0f),
                Back = new Vector4(view.M13, view.M23, view.M33, 0f),
                Size = new Vector4(wide, tall, 1f / wide, 1f / tall),
                At = new Vector4((Vector3)(_bolt.Light - camera), Reach),
                Tall = new Vector4(_bolt.Tall, 0f),
                Planet = frame?.Sky != null ? new Vector4((Vector3)(frame.Sky.Centre - camera), cloud != null ? 1f : 0f) : Vector4.Zero,
                SkyUp = sky ? new Vector4(_sky.Up, 1f) : Vector4.Zero,
                SkyToward = sky ? new Vector4(_sky.Toward, _sky.Tall) : Vector4.Zero,
                SkyAside = sky ? new Vector4(_sky.Aside, 0f) : Vector4.Zero,
                From = new Vector4((Vector3)(_bolt.From - camera), which),
                To = new Vector4((Vector3)(_bolt.To - camera), 0f),
            };

            DeviceContext context = _context;
            context.UpdateSubresource(ref data, _constants);
            ComputeShaderStage stage = context.ComputeShader;
            stage.SetConstantBuffer(0, _constants);
            stage.SetSampler(0, _smooth);
            stage.SetShaderResources(0, depth, sky ? _skyView : null, cloud);
            FallShadow.Bind(stage);
            stage.SetUnorderedAccessView(0, _into);
            stage.Set(_shader);
            context.Dispatch((across + 7) / 8, (down + 7) / 8, 1);
            context.ClearState();
            using (CommandList commands = context.FinishCommandList(false))
            {
                GpuTime.Open(game);
                game.ExecuteCommandList(commands, true);
                GpuTime.Close(game, "shadows of lightning");
            }

            Made++;
            _ofSeed = _bolt.Seed;
            _ofCamera = camera;
            _ofView = view;
            _ofLens = lens;
            _ofSize = data.Size;
            _ofTime = now;
            _ofBox = cloud != null;
            FallShadow.NoteWhere(_ofGrids);
            _ofSky = sky ? _sky : null;
        }

        // ---- what the lighting is told --------------------------------------------------------------------------------------

        /// <summary>What the lighting's shader for frames with a flash has over the others (SurfaceFlash.hlsli), in the order of its constants.</summary>
        internal struct ForLighting
        {
            public Vector4 Seen0, Seen1, At, Here, Shift, Across, Down, Deep;
        }

        internal const string Declared = @"
    float4 wsFlashSeen[2];  // of each flash, x: the radius of the ground between; y and z: how wide its light is, straight and thrown about; w: how bright it is, whatever the planet keeps off at the camera
    float4 wsBoltAt;        // xyz: the place the light of the bolt is taken to come from; w: how strong its shadow is (0: there is none)
    float4 wsBoltHere;      // xyz: the way its light comes at the camera; w: how much comes straight, as the lattices have it (under 0: it is the second of the two flashes)
    float4 wsBoltShift;     // xyz: from the camera that the picture of the shadow was drawn from to this one; w: its last row
    float4 wsBoltAcross, wsBoltDown, wsBoltDeep;    // where a place is in it; the last one's w: its last column";

        /// <summary>Fills that in and lends the picture. False: the lighting has nothing to ask that it does not have already.</summary>
        internal static bool Tell(DeviceContext context, Vector3D camera, Vector4 at0, Vector4 to0, Vector4 hue0, Vector4 at1, Vector4 to1, Vector4 hue1, in Behind behind0, in Behind behind1, float bright, out ForLighting told)
        {
            told = default;
            bool shows;
            lock (Gate)
            {
                shows = _shows && _view != null && _bolt.Seed != 0f && (at0.W > 0f && to0.W == _bolt.Seed || at1.W > 0f && to1.W == _bolt.Seed);
                if (!shows && !(at0.W > 0f && behind0.Asks) && !(at1.W > 0f && behind1.Asks))
                    return false;
                told.Seen0 = new Vector4(behind0.Ground, Math.Max(behind0.Glow, 1f), Math.Max(behind0.LitCloud, 1f), at0.W);
                told.Seen1 = new Vector4(behind1.Ground, Math.Max(behind1.Glow, 1f), Math.Max(behind1.LitCloud, 1f), at1.W);
                if (shows)
                {
                    bool second = at0.W <= 0f || to0.W != _bolt.Seed;
                    Vector4 at = second ? at1 : at0, hue = second ? hue1 : hue0;
                    Vector3 way = Between(camera, at, _bolt, out float far);
                    float comes = 0.75f * (0.2126f * hue.X + 0.7152f * hue.Y + 0.0722f * hue.Z) * at.W * bright * (second ? behind1 : behind0).Straight / (1f + far * far / 6250000f);
                    told.At = new Vector4((Vector3)(_bolt.Light - camera), _bolt.Strength);
                    told.Here = new Vector4(way, second ? -Math.Max(comes, 1e-9f) : Math.Max(comes, 1e-9f));
                    float w = _ofSize.X / Coarse, h = _ofSize.Y / Coarse;
                    told.Shift = new Vector4((Vector3)(camera - _ofCamera), _tall - 1);
                    told.Across = new Vector4(new Vector3(_ofView.M11, _ofView.M21, _ofView.M31) * (0.5f * w / _ofLens.X), 0.5f * w - (0.5f + 0.5f / Coarse));
                    told.Down = new Vector4(new Vector3(_ofView.M12, _ofView.M22, _ofView.M32) * (-0.5f * h / _ofLens.Y), 0.5f * h - (0.5f + 0.5f / Coarse));
                    told.Deep = new Vector4(-new Vector3(_ofView.M13, _ofView.M23, _ofView.M33), _wide - 1);
                    context.PixelShader.SetShaderResource(Slot, _view);
                }
            }

            return true;
        }

        // ---- what it is made of ---------------------------------------------------------------------------------------------

        internal static bool Ready(Device device)
        {
            if (_shader != null && ReferenceEquals(device, _device))
                return true;
            if (!ReferenceEquals(device, _device))
                lock (Gate)
                {
                    Let();
                    _device = device;
                }

            if (_making == null)
                _making = Task.Run(() =>
                {
                    using (ShaderBin.Built built = ShaderBin.Compile(Text, "CSBolt", "cs_5_0"))
                        return built.Bytecode.Data;
                });
            if (!_making.IsCompleted)
                return false;
            lock (Gate)
            {
                _context = new DeviceContext(device);
                _constants = GpuMemory.Made(new Buffer(device, sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "BoltShadow.constants");
                _smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue });
                _shader = new ComputeShader(device, _making.GetAwaiter().GetResult());
            }

            return true;
        }

        private static Vector4 _ofSize;

        private static void Picture(Device device, int wide, int tall)
        {
            LetPicture();
            _picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R16G16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            }), "BoltShadow.picture");
            _into = new UnorderedAccessView(device, _picture);
            _view = new ShaderResourceView(device, _picture);
            _wide = wide;
            _tall = tall;
            _ofSeed = 0f;
        }

        private static void LetPicture()
        {
            Utilities.Dispose(ref _view);
            Utilities.Dispose(ref _into);
            Utilities.Dispose(ref _picture);
            _wide = _tall = 0;
        }

        private static void Let()
        {
            LetPicture();
            Utilities.Dispose(ref _shader);
            Utilities.Dispose(ref _constants);
            Utilities.Dispose(ref _smooth);
            LetSkyline();
            Utilities.Dispose(ref _context);
            _device = null;
        }

        /// <summary>Lets go of everything (on unload, after the hooks are out).</summary>
        internal static void Release()
        {
            lock (Gate)
            {
                _on = _shows = _failed = false;
                Bolts.Clear();
                _bolt = NoBolt;
                EndHills();
                Let();
            }
        }
    }
}
