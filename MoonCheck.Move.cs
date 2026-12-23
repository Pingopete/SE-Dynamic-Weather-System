using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Moving pictures of a base at night (tools\moon-check.ps1 -What move:<folder>[;card]...): the shadow as MoonShadow draws it, held frame by frame against the way it was worked out at first, with every
    // pixel for itself (tools\moon-shadow-was.hlsl), from the same depths, the same maps and the same cloud. On the card both are timed in every frame, by turns.
    //
    // The first way looks at sixteen places of the moon's disc from sixteen pixels and is itself a little rough in soft edges. How rough is told by a third picture: the first way again with
    // each pixel looking at other places. What the two ways differ by is to be measured against that.
    internal static unsafe partial class MoonCheck
    {
        private static int _moving, _casting;       // how many corners move (they come first), and how many throw a shadow (all but the grass, which comes last)

        private static void BaseMoves(List<Corner> into, float t)
        {
            Corners.Clear();
            // A rotor over the yard, turning once in two seconds.
            for (int n = 0; n < 4; n++)
                Box(Matrix.CreateTranslation(3.2f, 0f, 0f) * Matrix.CreateRotationY(t * 3.14f + n * 1.5708f) * Matrix.CreateTranslation(-7f, 6.5f, -20f), new Vector3(3f, 0.06f, 0.35f), new Vector3(0.5f, 0.5f, 0.52f));
            // The two halves of the hangar's door, opening and shutting.
            float open = 3.2f + 2.6f * (float)Math.Sin(t * 1.7f);
            foreach (float s in new[] { -1f, 1f })
                Box(Matrix.CreateTranslation(20f + s * (open + 4f), 3.5f, -21.6f), new Vector3(4f, 3.5f, 0.12f), new Vector3(0.55f, 0.42f, 0.16f));
            // A man who walks over the yard.
            Matrix man = Matrix.CreateRotationY(1.2f) * Matrix.CreateTranslation(-3f + 1.6f * t, 0f, -8f);
            float swing = (float)Math.Sin(t * 7f) * 0.45f;
            foreach (float s in new[] { -1f, 1f })
            {
                Box(Matrix.CreateTranslation(0f, -0.42f, 0f) * Matrix.CreateRotationX(s * swing) * Matrix.CreateTranslation(0.12f * s, 0.84f, 0f) * man, new Vector3(0.09f, 0.42f, 0.11f), new Vector3(0.43f, 0.35f, 0.15f));
                Box(Matrix.CreateTranslation(0f, -0.34f, 0f) * Matrix.CreateRotationX(-s * swing) * Matrix.CreateTranslation(0.33f * s, 1.44f, 0f) * man, new Vector3(0.07f, 0.34f, 0.08f), new Vector3(0.62f, 0.50f, 0.22f));
            }

            Box(Matrix.CreateTranslation(0f, 1.14f, 0f) * man, new Vector3(0.24f, 0.32f, 0.15f), new Vector3(0.62f, 0.50f, 0.22f));
            Box(Matrix.CreateTranslation(0f, 1.66f, 0f) * man, new Vector3(0.13f, 0.15f, 0.14f), new Vector3(0.6f, 0.6f, 0.62f));
            // A small ship that comes over at 40 m a second.
            Matrix ship = Matrix.CreateRotationZ(0.1f) * Matrix.CreateTranslation(-38f + 40f * t, 13f, -14f);
            Box(ship, new Vector3(2.4f, 0.6f, 0.9f), new Vector3(0.35f, 0.40f, 0.5f));
            Box(Matrix.CreateTranslation(-0.6f, 0f, 0f) * ship, new Vector3(0.8f, 0.12f, 3.4f), new Vector3(0.45f, 0.20f, 0.14f));
            Box(Matrix.CreateTranslation(-2f, 0.9f, 0f) * ship, new Vector3(0.4f, 0.7f, 0.08f), new Vector3(0.45f, 0.20f, 0.14f));
            into.Clear();
            into.AddRange(Corners);
        }

        private static void Railing(Vector3 from, Vector3 to)
        {
            Vector3 way = to - from;
            float length = way.Length();
            way /= length;
            Vector3 half = new Vector3(Math.Abs(way.X), 0f, Math.Abs(way.Z)) * (length * 0.5f) + new Vector3(0.02f);
            foreach (float y in new[] { 0.55f, 1.05f })
                Box(Matrix.CreateTranslation((from + to) * 0.5f + new Vector3(0f, y, 0f)), half, new Vector3(0.6f, 0.6f, 0.62f));
            for (float at = 0f; at <= length + 0.01f; at += 1.25f)
                Box(Matrix.CreateTranslation(from + way * at + new Vector3(0f, 0.52f, 0f)), new Vector3(0.022f, 0.54f, 0.022f), new Vector3(0.6f, 0.6f, 0.62f));
        }

        private static void Base(Random any)
        {
            var grey = new Vector3(0.40f, 0.42f, 0.45f);
            Vector3 Grey() { return grey * (0.85f + 0.3f * (float)any.NextDouble()); }

            // A yard of plates, each a little higher or lower than the next.
            for (int x = -8; x < 16; x++)
                for (int z = -20; z < 1; z++)
                    Box(Matrix.CreateTranslation(x * 2.5f + 1.25f, -0.35f + 0.012f * ((x * 7 + z * 3) & 3), z * 2.5f + 1.25f), new Vector3(1.235f, 0.4f, 1.235f), Grey());

            // The hangar: 24 m wide, 7 high, 24 deep, open towards the yard, with ribs, a beam and crates in it.
            var wall = new Vector3(0.36f, 0.38f, 0.43f);
            foreach (float s in new[] { -1f, 1f })
            {
                Box(Matrix.CreateTranslation(20f + s * 12f, 3.5f, -34f), new Vector3(0.25f, 3.5f, 12.2f), wall);
                for (int n = 0; n < 9; n++)
                    Box(Matrix.CreateTranslation(20f + s * 11.5f, 3.5f, -45f + n * 2.75f), new Vector3(0.3f, 3.5f, 0.15f), grey);
            }

            Box(Matrix.CreateTranslation(20f, 3.5f, -46.2f), new Vector3(12.2f, 3.5f, 0.25f), wall);
            Box(Matrix.CreateTranslation(20f, 7.2f, -34f), new Vector3(12.4f, 0.25f, 12.6f), wall);
            for (int n = 0; n < 5; n++)
                Box(Matrix.CreateTranslation(20f, 6.7f, -44f + n * 5f), new Vector3(12f, 0.25f, 0.12f), grey);
            for (int n = 0; n < 14; n++)
                Box(Matrix.CreateRotationY((float)any.NextDouble()) * Matrix.CreateTranslation(10f + 20f * (float)any.NextDouble(), 0.6f, -44f + 18f * (float)any.NextDouble()), new Vector3(0.6f), new Vector3(0.45f, 0.36f, 0.2f));
            Railing(new Vector3(8f, 7.45f, -21.6f), new Vector3(32f, 7.45f, -21.6f));
            Railing(new Vector3(8f, 7.45f, -21.6f), new Vector3(8f, 7.45f, -46f));

            // A block of machines with pipes and small things all over it.
            Box(Matrix.CreateTranslation(-14f, 2.5f, -30f), new Vector3(4f, 2.5f, 5f), new Vector3(0.42f, 0.30f, 0.18f));
            Box(Matrix.CreateTranslation(-12f, 6.5f, -32f), new Vector3(1.8f, 1.5f, 2f), wall);
            for (int n = 0; n < 160; n++)
            {
                bool front = n % 2 == 0;
                Vector3 half = new Vector3(0.05f + 0.25f * (float)any.NextDouble(), 0.05f + 0.35f * (float)any.NextDouble(), 0.05f + 0.25f * (float)any.NextDouble());
                Box(Matrix.CreateTranslation(front ? -18f + 8f * (float)any.NextDouble() : -10f, 0.3f + 4.4f * (float)any.NextDouble(), front ? -25f : -35f + 10f * (float)any.NextDouble()), half, Grey());
            }

            for (int n = 0; n < 7; n++)
                Box(Matrix.CreateTranslation(-9.6f + n * 0.35f, 2.2f, -30f), new Vector3(0.09f, 2.2f, 0.09f), Grey());
            Railing(new Vector3(-18f, 5f, -25f), new Vector3(-10f, 5f, -25f));

            // A mast of lattice work, and stays.
            for (int n = 0; n < 12; n++)
            {
                float y = n * 1.5f;
                foreach (float a in new[] { -0.6f, 0.6f })
                {
                    foreach (float b in new[] { -0.6f, 0.6f })
                        Box(Matrix.CreateTranslation(1f + a, y + 0.75f, -31f + b), new Vector3(0.05f, 0.75f, 0.05f), grey);
                    Box(Matrix.CreateRotationZ(n % 2 == 0 ? 0.9f : -0.9f) * Matrix.CreateTranslation(1f, y + 0.75f, -31f + a), new Vector3(0.95f, 0.03f, 0.03f), grey);
                    Box(Matrix.CreateRotationX(n % 2 == 0 ? 0.9f : -0.9f) * Matrix.CreateTranslation(1f + a, y + 0.75f, -31f), new Vector3(0.03f, 0.03f, 0.95f), grey);
                }
            }

            Box(Matrix.CreateTranslation(1f, 21f, -31f), new Vector3(0.03f, 3f, 0.03f), grey);
            // Panels to the sun, on posts.
            for (int n = 0; n < 5; n++)
            {
                Box(Matrix.CreateRotationX(0.7f) * Matrix.CreateTranslation(-8f + n * 3.4f, 3f, -47f), new Vector3(1.5f, 0.05f, 2.2f), new Vector3(0.10f, 0.13f, 0.28f));
                Box(Matrix.CreateTranslation(-8f + n * 3.4f, 1.4f, -47f), new Vector3(0.08f, 1.4f, 0.08f), grey);
            }

            // Lamp posts, trees round the base, and stones.
            for (int n = 0; n < 4; n++)
            {
                Box(Matrix.CreateTranslation(4.5f, 2.2f, -4f - n * 7f), new Vector3(0.05f, 2.2f, 0.05f), grey);
                Box(Matrix.CreateTranslation(4.1f, 4.4f, -4f - n * 7f), new Vector3(0.45f, 0.05f, 0.09f), grey);
            }

            Tree(any, -24f, -16f, 9f);
            Tree(any, -27f, -28f, 12f);
            for (int n = 0; n < 60; n++)
            {
                float round = (float)(any.NextDouble() * Math.PI * 2.0), off = 70f + 260f * (float)any.NextDouble();
                Tree(any, off * (float)Math.Cos(round), off * (float)Math.Sin(round), 8f + 8f * (float)any.NextDouble());
            }

            for (int n = 0; n < 90; n++)
            {
                float x = -90f + 65f * (float)any.NextDouble(), z = -40f + 90f * (float)any.NextDouble(), wide = 0.15f + 0.5f * (float)any.NextDouble();
                Box(Matrix.CreateFromYawPitchRoll(n, 0.5f, 0.3f * n) * Matrix.CreateTranslation(x, High(x, z) + wide * 0.3f, z), new Vector3(wide, wide * 0.8f, wide * 1.2f), new Vector3(0.33f, 0.32f, 0.31f));
            }
        }

        private static void Grass(Random any)
        {
            for (int n = 0; n < 26000; n++)
            {
                float x = -62f + 40f * (float)any.NextDouble(), z = -20f + 45f * (float)any.NextDouble(), y = High(x, z), tall = 0.18f + 0.3f * (float)any.NextDouble(), round = (float)any.NextDouble() * 6.28f;
                Vector3 a = new Vector3((float)Math.Cos(round), 0f, (float)Math.Sin(round)) * 0.012f, lean = new Vector3((float)any.NextDouble() - 0.5f, 0f, (float)any.NextDouble() - 0.5f) * 0.25f * tall;
                Vector3 foot = new Vector3(x, y - 0.02f, z);
                Face(foot - a, foot + a, foot + a * 0.3f + lean + Vector3.Up * tall, foot - a * 0.3f + lean + Vector3.Up * tall, new Vector3(0.14f, 0.24f, 0.10f));
            }
        }

        // The shadow of drifting cloud, made up: patches some 60 m wide, 700 m up. On a picture so many times smaller than the world's; numbers as the sky's pass has them.
        private const string CloudText = @"
cbuffer Seen : register(b0) { row_major matrix turn; float4 lens, right, up, back, moon, colour, sky, size; float4 from; };
Texture2D<float> Depth : register(t2);
struct F { float4 pos : SV_Position; float2 uv : T; };
float4 PSClouds(F i) : SV_Target
{
    uint w, h;
    Depth.GetDimensions(w, h);
    float drawn = Depth.Load(int3(i.uv * float2(w, h), 0));
    if (drawn <= 0)
        for (int k = 0; k < 16; k++) drawn = max(drawn, Depth.Load(int3(i.pos.xy, 0) * int3(4, 4, 1) + int3(k & 3, k >> 2, 0)));      // (as MoonCloud.hlsl)
    if (drawn <= 0) return 0;
    float deep = abs(lens.w / (drawn + lens.z));
    float3 p = (right.xyz * ((i.uv.x * 2 - 1) * lens.x) + up.xyz * ((1 - i.uv.y * 2) * lens.y) - back.xyz) * deep + from.xyz;
    float2 at = (p + moon.xyz * ((700 - p.y) / moon.y)).xz + float2(12, 5) * from.w;
    float thick = sin(at.x * 0.031 + 1.3 * sin(at.y * 0.017)) * sin(at.y * 0.027 + 1.1 * sin(at.x * 0.013)) + 0.35 * sin(at.x * 0.11) * sin(at.y * 0.093);
    return float4(size.z < 0 ? -size.z : 1 / (1 + 4 * smoothstep(0, 0.7, thick)), 1, size.w > 0.5 ? 1.0 : deep / 16, 0);
}
";

        private sealed class Way
        {
            public PixelShader Raw, Lay;
        }

        // The shadow as it was at first, `other`: with every pixel looking at other places of the moon's disc.
        private static Way First(Device device, bool other)
        {
            string text = File.ReadAllText(Environment.GetEnvironmentVariable("WS_MOON_WAS")).Replace("#include \"FallShadow.hlsl\"", ShaderText.Get("FallShadow.hlsl"));
            if (other)
            {
                const string looks = "+ 0.5) / 16.0;\n\n    float byMaps";
                text = text.Replace("\r\n", "\n");
                if (!text.Contains(looks))
                    throw new InvalidOperationException("the first way does not read as expected");
                text = text.Replace(looks, "+ 0.5) / 16.0;\n    turned = frac(turned + 0.53125);\n\n    float byMaps");
            }

            using (ShaderBin.Built raw = ShaderBin.Compile(text, "PSMoonRaw", "ps_5_0"))
            using (ShaderBin.Built lay = ShaderBin.Compile(text, "PSMoonLay", "ps_5_0"))
                return new Way { Raw = new PixelShader(device, raw.Bytecode), Lay = new PixelShader(device, lay.Bytecode) };
        }

        private static T Ours<T>(string name) { return (T)typeof(MoonShadow).GetField(name, All).GetValue(null); }

        private sealed class View
        {
            public string Name;
            public Func<float, Vector3> Eye, To;
            public bool Maps = true, Still;
            public float Over = 1f;     // how far the walk has gone over into the maps
            public float Open = 1.15f, Half = 0.02f;
            public float Heavy = -1f;   // under an even cloud that lets so much through (under 0: the drifting patches)
            public Vector3 Moon = Vector3.Normalize(new Vector3(-0.60f, 0.52f, 0.42f));
        }

        private static Vector3 Turned(float degrees, float down)
        {
            double a = degrees * Math.PI / 180.0;
            return new Vector3((float)Math.Sin(a), -down, -(float)Math.Cos(a));
        }

        private static readonly View[] Moves =
        {
            new View { Name = "base-standing", Eye = t => new Vector3(-3f, 1.75f, 1f), To = t => Turned(14f, 0.07f), Still = true },
            new View { Name = "base-walking", Eye = t => new Vector3(-3f + 0.7f * t, 1.75f + 0.03f * (float)Math.Sin(t * 12f), 1f - 3f * t), To = t => Turned(14f + 2f * (float)Math.Sin(t * 3f), 0.07f) },
            new View { Name = "base-turn", Eye = t => new Vector3(-3f, 1.75f, -6f), To = t => Turned(-70f + 220f * t, 0.09f) },
            new View { Name = "ship-low", Eye = t => new Vector3(-6f + 6f * t, 16f - 5f * t, 85f - 90f * t), To = t => Turned(5f, 0.22f), Open = 1.25f },
            new View { Name = "open-land", Eye = t => new Vector3(-95f, 2.6f + 0.03f * (float)Math.Sin(t * 12f), 70f - 3f * t), To = t => Turned(-20f, 0.03f) },
            new View { Name = "hangar", Eye = t => new Vector3(17f, 1.75f, -42f + 2f * t), To = t => Turned(170f - 12f * t, 0.05f) },
            new View { Name = "grass", Eye = t => new Vector3(-36f, 1.75f, 14f - 2f * t), To = t => Turned(-30f + 6f * t, 0.32f) },
            new View { Name = "base-wide-moon", Eye = t => new Vector3(-3f + 0.7f * t, 1.75f, 1f - 3f * t), To = t => Turned(14f, 0.07f), Half = 0.12f },
            new View { Name = "base-by-walk", Eye = t => new Vector3(-3f + 0.7f * t, 1.75f, 1f - 3f * t), To = t => Turned(14f, 0.07f), Maps = false },
            new View { Name = "base-handover", Eye = t => new Vector3(-3f + 0.7f * t, 1.75f, 1f - 3f * t), To = t => Turned(14f, 0.07f), Over = 0.5f },
            // What the way of sharing it out could miss: thin things near and far, a head that begins and ends its turn, a slow turn, great speed, a moon close to the horizon, a narrow view, thin things
            // against the sky under a cloud.
            new View { Name = "rail-walk", Eye = t => new Vector3(10.2f, 9.2f, -23f - 3f * t), To = t => Turned(-8f, 0.42f) },
            new View { Name = "rail-far", Eye = t => new Vector3(33f - 4f * t, 17f, 4f), To = t => Turned(-28f, 0.36f), Open = 0.9f },
            new View { Name = "turn-ends", Eye = t => new Vector3(-3f, 1.75f, -6f), To = t => Turned(-40f + 90f * MathHelper.SmoothStep(0f, 1f, MathHelper.Clamp((t - 0.05f) / 0.2f, 0f, 1f)), 0.09f) },
            new View { Name = "slow-turn", Eye = t => new Vector3(-3f, 1.75f, 1f), To = t => Turned(14f + 4f * t, 0.07f) },
            new View { Name = "fly-fast", Eye = t => new Vector3(-6f, 11f, 110f - 180f * t), To = t => Turned(4f, 0.16f), Open = 1.25f },
            new View { Name = "low-moon", Eye = t => new Vector3(-3f + 0.7f * t, 1.75f, 1f - 3f * t), To = t => Turned(14f, 0.07f), Moon = Vector3.Normalize(new Vector3(-0.80f, 0.055f, 0.60f)) },
            new View { Name = "low-moon-land", Eye = t => new Vector3(-95f, 4f, 70f - 20f * t), To = t => Turned(-20f, 0.06f), Moon = Vector3.Normalize(new Vector3(-0.80f, 0.12f, 0.60f)) },
            new View { Name = "zoomed", Eye = t => new Vector3(-10f + 2f * t, 4f, 60f), To = t => Turned(9f, 0.03f), Open = 0.22f },
            new View { Name = "mast-sky", Eye = t => new Vector3(-3f + 1.5f * t, 1.75f, -12f), To = t => Turned(12f, -0.55f), Heavy = 0.12f },
            new View { Name = "roof-sky", Eye = t => new Vector3(24f - 3f * t, 1.75f, 0f), To = t => Turned(-8f, -0.33f), Heavy = 0.12f, Open = 0.8f },
        };

        private static void Move(string what)
        {
            string[] words = what.Split(';');
            string folder = words[0];
            bool card = words.Contains("card"), clear = words.Contains("clear");      // (clear: no cloud, for what the looks into squares miss of the shadow itself)
            string Word(string name, string not) { return words.Where(w => w.StartsWith(name + "=")).Select(w => w.Substring(name.Length + 1)).FirstOrDefault() ?? not; }
            int frames = int.Parse(Word("frames", "40")), wide = int.Parse(Word("wide", "3840")), tall = int.Parse(Word("tall", (wide * 9 / 16).ToString())), every = int.Parse(Word("every", "1"));
            string[] only = Word("only", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            int[] save = Word("save", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
            float[] dials = Word("sharp", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(w => float.Parse(w, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            bool film = words.Contains("film"), judge = words.Contains("judge");
            Directory.CreateDirectory(folder);
            Open(out Harmony harmony, out Harmony quiet);
            OwnersShadows();

            // What moves comes first in the list of corners, what throws no shadow last.
            var moving = new List<Corner>();
            BaseMoves(moving, 0f);
            _moving = moving.Count;
            var any = new Random(11);
            Land();
            Base(any);
            _casting = Corners.Count;
            Grass(any);
            Corner[] all = Corners.ToArray();
            _count = all.Length;
            _said.Add("  " + _count / 3 + " triangles, " + wide + " by " + tall + ", " + frames + " frames of each view");

            var let = new List<IDisposable>();
            T Keep<T>(T one) where T : IDisposable
            {
                let.Add(one);
                return one;
            }

            const int side = 2048;
            const BindFlags both = BindFlags.RenderTarget | BindFlags.ShaderResource, depths = BindFlags.DepthStencil | BindFlags.ShaderResource;
            try
            {
                Device device = Keep(new Device(card ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None, FeatureLevel.Level_11_0));
                DeviceContext context = device.ImmediateContext;
                var body = new PlanetFacts { Centre = new Vector3D(0, -60800, 0), Radius = 60000f, MinRadius = 59400f, MaxRadius = 67200f };
                typeof(Planets).GetField("_now", All).SetValue(null, new PlanetFrame { Sky = body, Ground = body, OnSkyPlanet = true, GroundKnown = true, LowGround = 60500f });
                MoonShadow.TestInUse = 1f;
                Shaders(device);
                _vertices = Buffer.Create(device, BindFlags.VertexBuffer, all);
                PixelShader clouds;
                using (ShaderBin.Built built = ShaderBin.Compile(CloudText, "PSClouds", "ps_5_0"))
                    clouds = Keep(new PixelShader(device, built.Bytecode));
                Way first = First(device, false), second = First(device, true);

                Texture2D colours = Keep(Made(device, wide, tall, Format.R8G8B8A8_UNorm_SRgb, both)), normals = Keep(Made(device, wide, tall, Format.R16G16B16A16_Float, both)), deep = Keep(Made(device, wide, tall, Format.R32_Typeless, depths));
                Texture2D lit = Keep(Made(device, wide, tall, Format.R8G8B8A8_UNorm, BindFlags.RenderTarget)), suns = Keep(Made(device, wide, tall, Format.R8_UNorm, both)), shadows = Keep(Made(device, side, side, Format.R32_Typeless, depths, 6));
                Texture2D raw = Keep(Made(device, wide, tall, Format.R8_UNorm, both)), was = Keep(Made(device, wide, tall, Format.R8_UNorm, both));
                Texture2D cloudHalf = Keep(Made(device, wide / 2, tall / 2, Format.R16G16B16A16_Float, both)), cloudQuarter = Keep(Made(device, (wide + 3) / 4, (tall + 3) / 4, Format.R16G16B16A16_Float, both));
                RenderTargetView coloursTarget = Keep(new RenderTargetView(device, colours)), normalsTarget = Keep(new RenderTargetView(device, normals)), litTarget = Keep(new RenderTargetView(device, lit)), sunsTarget = Keep(new RenderTargetView(device, suns));
                RenderTargetView rawTarget = Keep(new RenderTargetView(device, raw)), wasTarget = Keep(new RenderTargetView(device, was)), halfTarget = Keep(new RenderTargetView(device, cloudHalf)), quarterTarget = Keep(new RenderTargetView(device, cloudQuarter));
                ShaderResourceView coloursView = Keep(new ShaderResourceView(device, colours)), normalsView = Keep(new ShaderResourceView(device, normals)), rawView = Keep(new ShaderResourceView(device, raw)), wasView = Keep(new ShaderResourceView(device, was));
                ShaderResourceView halfView = Keep(new ShaderResourceView(device, cloudHalf)), quarterView = Keep(new ShaderResourceView(device, cloudQuarter));
                DepthStencilView deepTarget = Keep(new DepthStencilView(device, deep, new DepthStencilViewDescription { Format = Format.D32_Float, Dimension = DepthStencilViewDimension.Texture2D }));
                ShaderResourceView deepView = Keep(new ShaderResourceView(device, deep, new ShaderResourceViewDescription { Format = Format.R32_Float, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = { MipLevels = 1 } }));
                ShaderResourceView shadowsView = Keep(new ShaderResourceView(device, shadows, new ShaderResourceViewDescription { Format = Format.R32_Float, Dimension = ShaderResourceViewDimension.Texture2DArray, Texture2DArray = { MipLevels = 1, ArraySize = 6 } }));
                Buffer constants = Keep(new Buffer(device, sizeof(Seen), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                Buffer csmBuffer = Keep(new Buffer(device, 1200, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                DeviceContext aside = Keep(new DeviceContext(device));
                var raster = RasterizerStateDescription.Default();
                raster.CullMode = CullMode.None;
                raster.IsDepthClipEnabled = false;
                RasterizerState rasters = Keep(new RasterizerState(device, raster));
                var order = DepthStencilStateDescription.Default();
                order.DepthComparison = Comparison.Greater;
                DepthStencilState nearest = Keep(new DepthStencilState(device, order));
                order.DepthComparison = Comparison.Less;
                DepthStencilState closest = Keep(new DepthStencilState(device, order));
                order.IsDepthEnabled = false;
                DepthStencilState none = Keep(new DepthStencilState(device, order));
                var none4 = new FallShadow.State();

                foreach (View view in Moves)
                {
                    if (only.Length > 0 && !only.Contains(view.Name))
                        continue;
                    var ours = new List<double>();
                    var theirs = new List<double>();
                    var eachOurs = new List<double>();
                    var eachTheirs = new List<double>();
                    double threadOurs = 0, threadTheirs = 0;
                    Motion motion = null;
                    var dialMotion = new Motion[dials.Length];
                    var dialTimes = dials.Select(d => new List<double>()).ToArray();
                    double apart = 0, most = 0, some = 0, lots = 0, worked = 0, pixels = 0, rough = 0, roughSome = 0, roughLots = 0, sways = 0, swaysMost = 0, worstMean = 0, seenApart = 0;
                    float[] before = null;
                    int at = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        float t = f / 60f;
                        Vector3 eye = view.Eye(t);
                        float tan = (float)Math.Tan(view.Open * 0.5);
                        Matrix viewAt0 = Matrix.CreateLookAt(Vector3.Zero, view.To(t), Vector3.Up);
                        var projection = new Matrix(1f / tan, 0, 0, 0, 0, (float)wide / tall / tan, 0, 0, 0, 0, 0, -1f, 0, 0, 0.05f, 0);
                        Look(eye, viewAt0, Matrix.CreatePerspectiveFieldOfView(2f * (float)Math.Atan(tan * tall / wide), (float)wide / tall, 0.05f, 20000f));
                        SunIs(Vector3.Normalize(new Vector3(0.2f, 1f, 0.1f)));
                        MoonLight.Direction = view.Moon;
                        MoonLight.HalfWidth = view.Half;
                        MoonLight.Share = view.Maps ? 1f : 0f;
                        Frame(f == 0 ? 40 : 1);
                        if (f % every != 0)
                            continue;
                        MoonShadow.Asked asked = At(60500, 67200, (Vector3D)eye - body.Centre, Vector3.Normalize(new Vector3(-0.2f, -1f, -0.1f)), view.Moon);
                        asked.HalfWidth = view.Half;
                        MoonShadow.TestPut(new MoonShadow.State { Holds = view.Maps, Known = true, Way = view.Moon, Frames = 100, Maps = view.Maps ? view.Over : 0f, Shown = 1f }, asked);
                        none4.Camera = none4.CameraThen = eye;
                        FallShadow.Send(device, context, none4);
                        BaseMoves(moving, t);
                        context.UpdateSubresource(moving.ToArray(), _vertices, 0, 0, 0, new ResourceRegion(0, 0, 0, _moving * sizeof(Corner), 1, 1));
                        var seen = new Seen
                        {
                            Turn = viewAt0 * projection, Lens = new Vector4(1f / projection.M11, 1f / projection.M22, projection.M33, projection.M43),
                            Right = new Vector4(viewAt0.M11, viewAt0.M21, viewAt0.M31, 0f), Up = new Vector4(viewAt0.M12, viewAt0.M22, viewAt0.M32, 0f), Back = new Vector4(viewAt0.M13, viewAt0.M23, viewAt0.M33, 0f),
                            Moon = new Vector4(view.Moon, view.Half), Colour = new Vector4(0.80f, 0.82f, 0.88f, 1f), Sky = new Vector4(0.030f, 0.040f, 0.062f, 1f), Size = new Vector4(wide, tall, 1f, 0f), From = new Vector4(eye, t),
                        };

                        // The six maps, the world as the camera sees it, and the cloud's small pictures.
                        context.ClearState();
                        context.Rasterizer.State = rasters;
                        context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        context.InputAssembler.InputLayout = _layout;
                        context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_vertices, sizeof(Corner), 0));
                        context.VertexShader.Set(_vsScene);
                        context.VertexShader.SetConstantBuffer(0, constants);
                        MapsDrawn(device, context, seen, constants, closest, shadows, csmBuffer, side, view.Maps);
                        context.UpdateSubresource(ref seen, constants);
                        context.ClearRenderTargetView(normalsTarget, new SharpDX.Mathematics.Interop.RawColor4());
                        context.ClearDepthStencilView(deepTarget, DepthStencilClearFlags.Depth, 0f, 0);
                        context.OutputMerger.SetDepthStencilState(nearest);
                        context.OutputMerger.SetRenderTargets(deepTarget, coloursTarget, normalsTarget);
                        context.Rasterizer.SetViewport(0, 0, wide, tall);
                        context.PixelShader.Set(_psScene);
                        context.Draw(_count, 0);
                        void Whole(RenderTargetView to, int w, int h, PixelShader with, params ShaderResourceView[] from)
                        {
                            context.OutputMerger.SetDepthStencilState(none);
                            context.OutputMerger.SetRenderTargets(to);
                            context.Rasterizer.State = rasters;
                            context.Rasterizer.SetViewport(0, 0, w, h);
                            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                            context.InputAssembler.InputLayout = null;
                            context.VertexShader.Set(_vsFull);
                            context.PixelShader.Set(with);
                            context.PixelShader.SetConstantBuffer(0, constants);
                            context.PixelShader.SetShaderResources(0, from);
                            context.Draw(3, 0);
                            context.ClearState();
                        }

                        if (view.Heavy >= 0f || clear)
                        {
                            seen.Size.Z = clear ? -1f : -view.Heavy;
                            context.UpdateSubresource(ref seen, constants);
                        }

                        Whole(quarterTarget, (wide + 3) / 4, (tall + 3) / 4, clouds, null, null, deepView);
                        seen.Size.W = 1f;
                        context.UpdateSubresource(ref seen, constants);
                        Whole(halfTarget, wide / 2, tall / 2, clouds, null, null, deepView);
                        seen.Size.Z = 1f;

                        // The two ways. (The first takes 1 for "something is drawn there" in its blue.)
                        ShaderResourceView shade = null;
                        WeatherState.MoonShadowSharpness = 1f;      // (the first way takes its numbers from ours: with the last value of the slider it had a narrower moon)
                        Action ourWay = () =>
                        {
                            MoonShadow.TestCloud = quarterView;
                            shade = MoonShadow.Worked(device, context, sunsTarget, deepView, view.Maps ? shadowsView : null, view.Maps ? csmBuffer : null, viewAt0, projection);
                        };
                        for (int n = 0; n < 1200 && shade == null; n++)
                        {
                            ourWay();
                            if (shade == null)
                                System.Threading.Thread.Sleep(50);
                        }

                        if (shade == null)
                            throw new InvalidOperationException("no picture of the moon's shade came");
                        Buffer numbers = Ours<Buffer>("_constants");

                        // "Moon shadow sharpness" at several values, by turns, in place of all the rest.
                        if (dials.Length > 0)
                        {
                            if (card && f == 0)
                                Clock(device, context, ourWay, 200);
                            byte[] firstOld = null;
                            if (judge)
                            {
                                Other(first);
                                firstOld = Bytes(device, context, was, 1);
                            }

                            float[] faces = judge ? Facing(device, context, normals, view.Moon, wide, tall) : null;
                            for (int d = 0; d < dials.Length; d++)
                            {
                                WeatherState.MoonShadowSharpness = dials[d];
                                if (card)
                                    dialTimes[d].Add(Clock(device, context, ourWay, 9));
                                else
                                    ourWay();
                                if (card && f == 0)
                                {
                                    var parts = new List<string>();
                                    for (int stop = 1; stop <= 4; stop++)
                                    {
                                        MoonShadow.TestStop = stop & 3;
                                        parts.Add(N(Clock(device, context, ourWay, 25), "0.000"));
                                    }

                                    _said.Add("  " + view.Name + ", sharpness " + N(dials[d], "0.00") + ", after each of the four steps: " + string.Join(", ", parts) + " ms");
                                }

                                string name = Path.Combine(folder, view.Name + "-" + f.ToString("00") + "-at" + N(dials[d], "0.00"));
                                if (judge)
                                {
                                    dialMotion[d] = dialMotion[d] ?? new Motion(wide, tall);
                                    dialMotion[d].Next(Bytes(device, context, Ours<Texture2D>("_moon"), 1), firstOld, Bytes(device, context, Ours<Texture2D>("_tile"), 4), deep, device, context, seen, f + 1);
                                    dialMotion[d].Judge(faces);
                                }

                                if (!film && !save.Contains(f))
                                    continue;
                                context.UpdateSubresource(ref seen, constants);
                                Whole(litTarget, wide, tall, _psLight, coloursView, normalsView, deepView, shade);
                                byte[] picture = Bytes(device, context, lit, 4);
                                if (save.Contains(f))
                                {
                                    File.WriteAllBytes(name + ".rgba", picture);
                                    File.WriteAllBytes(name + ".r8", Bytes(device, context, Ours<Texture2D>("_moon"), 1));
                                    if (judge)
                                        File.WriteAllBytes(name + "-back.r8", dialMotion[d].Marks);
                                }

                                if (film)
                                {
                                    // (Half as wide and as high, one frame after the other in one file.)
                                    var half = new byte[wide / 2 * (tall / 2) * 4];
                                    for (int y = 0; y < tall / 2; y++)
                                        for (int x = 0; x < wide / 2; x++)
                                            for (int c = 0; c < 4; c++)
                                            {
                                                int from = (y * 2 * wide + x * 2) * 4 + c;
                                                half[(y * (wide / 2) + x) * 4 + c] = (byte)((picture[from] + picture[from + 4] + picture[from + wide * 4] + picture[from + wide * 4 + 4] + 2) / 4);
                                            }

                                    using (var to = new FileStream(Path.Combine(folder, view.Name + "-at" + N(dials[d], "0.00") + ".film"), f == 0 ? FileMode.Create : FileMode.Append))
                                        to.Write(half, 0, half.Length);
                                }
                            }

                            continue;
                        }

                        void Other(Way way)
                        {
                            aside.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                            aside.VertexShader.Set(Ours<VertexShader>("_vs"));
                            aside.Rasterizer.State = rasters;
                            aside.Rasterizer.SetViewport(0, 0, wide, tall);
                            aside.OutputMerger.SetDepthStencilState(none);
                            PixelShaderStage stage = aside.PixelShader;
                            stage.SetConstantBuffer(0, numbers);
                            stage.SetConstantBuffer(4, view.Maps ? csmBuffer : null);
                            stage.SetSampler(0, Ours<SamplerState>("_smooth"));
                            stage.SetSampler(1, Ours<SamplerState>("_exact"));
                            stage.SetSampler(2, Ours<SamplerState>("_nearer"));
                            stage.SetShaderResource(1, deepView);
                            stage.SetShaderResource(2, halfView);
                            stage.SetShaderResource(8, view.Maps ? shadowsView : null);
                            FallShadow.Bind(stage);
                            aside.OutputMerger.SetRenderTargets(rawTarget);
                            stage.Set(way.Raw);
                            aside.Draw(3, 0);
                            if (view.Maps)
                                aside.OutputMerger.SetRenderTargets((DepthStencilView)null, wasTarget, sunsTarget);
                            else
                                aside.OutputMerger.SetRenderTargets(wasTarget);
                            stage.SetShaderResource(3, rawView);
                            stage.Set(way.Lay);
                            aside.Draw(3, 0);
                            aside.ClearState();
                            using (CommandList commands = aside.FinishCommandList(false))
                                context.ExecuteCommandList(commands, true);
                        }

                        if (card)
                        {
                            if (f == 0)
                            {
                                Clock(device, context, ourWay, 200);        // (the card is brought up to its speed)
                                var parts = new List<string>();
                                double upTo = 0;
                                for (int stop = 1; stop <= 4; stop++)
                                {
                                    MoonShadow.TestStop = stop & 3;
                                    double now = Clock(device, context, ourWay, 40);
                                    parts.Add(N(now - upTo, "0.000"));
                                    upTo = now;
                                }

                                _said.Add("  " + view.Name + ": the four steps: the looks " + parts[0] + ", the squares " + parts[1] + ", the edges " + parts[2] + ", the laying " + parts[3] + " ms");
                            }

                            double a = Clock(device, context, () => Other(first), 5), b = Clock(device, context, ourWay, 5);
                            theirs.Add(a);
                            ours.Add(b);

                            // (And every run by itself, in turns, so that a lone dear one shows; and what the thread that records them pays.)
                            for (int n = 0; n < 6; n++)
                            {
                                var watch = System.Diagnostics.Stopwatch.StartNew();
                                eachTheirs.Add(Clock(device, context, () => { watch.Restart(); Other(first); watch.Stop(); }, 1));
                                threadTheirs += watch.Elapsed.TotalMilliseconds;
                                eachOurs.Add(Clock(device, context, () => { watch.Restart(); ourWay(); watch.Stop(); }, 1));
                                threadOurs += watch.Elapsed.TotalMilliseconds;
                            }
                        }

                        byte[] mine = Bytes(device, context, Ours<Texture2D>("_moon"), 1), squares = Bytes(device, context, Ours<Texture2D>("_tile"), 4);
                        Other(first);
                        byte[] old = Bytes(device, context, was, 1);
                        bool saves = save.Contains(f);
                        motion = motion ?? new Motion(wide, tall);
                        motion.Next(mine, old, squares, deep, device, context, seen, f + 1);
                        if (saves)
                        {
                            foreach (bool now in new[] { false, true })
                            {
                                context.UpdateSubresource(ref seen, constants);
                                Whole(litTarget, wide, tall, _psLight, coloursView, normalsView, deepView, now ? shade : wasView);
                                File.WriteAllBytes(Path.Combine(folder, view.Name + "-" + f.ToString("00") + (now ? "-after" : "-before") + ".rgba"), Bytes(device, context, lit, 4));
                            }

                            File.WriteAllBytes(Path.Combine(folder, view.Name + "-" + f.ToString("00") + "-mine.r8"), mine);
                            File.WriteAllBytes(Path.Combine(folder, view.Name + "-" + f.ToString("00") + "-old.r8"), old);
                            File.WriteAllBytes(Path.Combine(folder, view.Name + "-" + f.ToString("00") + "-squares.rgba"), squares);
                        }

                        Other(second);
                        byte[] again = Bytes(device, context, was, 1);
                        float[] facing = Facing(device, context, normals, view.Moon, wide, tall);

                        motion.Judge(facing);

                        // (Over what is drawn; "seen": by how much of the moon's light the surface takes as it faces, so what is turned away does not count.)
                        double sum = 0, there = 0, noise = 0, sway = 0;
                        int over = 0, much = 0, noiseOver = 0, noiseMuch = 0;
                        double top = 0, felt = 0;
                        var off = new float[mine.Length];
                        for (int n = 0; n < mine.Length; n++)
                        {
                            if (facing[n] < 0f)
                                continue;
                            there++;
                            double d = (mine[n] - old[n]) / 255.0, e = (again[n] - old[n]) / 255.0, takes = Math.Min(facing[n] * 2.0, 1.0);
                            off[n] = (float)(d * takes);
                            sum += Math.Abs(d);
                            felt += Math.Abs(d) * facing[n];
                            d = Math.Abs(d) * takes;
                            e = Math.Abs(e) * takes;
                            noise += e;
                            over += d > 0.1 ? 1 : 0;
                            much += d > 0.3 ? 1 : 0;
                            noiseOver += e > 0.1 ? 1 : 0;
                            noiseMuch += e > 0.3 ? 1 : 0;
                            top = Math.Max(top, d);
                            if (before != null)
                                sway += Math.Abs(off[n] - before[n]);
                        }

                        there = Math.Max(there, 1);
                        apart += sum / there;
                        seenApart += felt / there;
                        worstMean = Math.Max(worstMean, sum / there);
                        rough += noise / there;
                        some += over / there;
                        lots += much / there;
                        roughSome += noiseOver / there;
                        roughLots += noiseMuch / there;
                        most = Math.Max(most, top);
                        sways += sway / there;
                        swaysMost = Math.Max(swaysMost, sway / there);
                        if (view.Still)
                            before = off;
                        int busy = 0;
                        for (int n = 0; n < squares.Length; n += 4)
                            busy += squares[n] > 252 ? 1 : 0;
                        worked += busy * 4.0 / squares.Length;
                        pixels += there / mine.Length;
                        at++;
                    }

                    if (dials.Length > 0)
                    {
                        for (int d = 0; d < dials.Length; d++)
                        {
                            if (card)
                                _said.Add("  " + view.Name + ", sharpness " + N(dials[d], "0.00") + ": " + N(dialTimes[d].Average(), "0.000") + " ms on average, " + N(dialTimes[d].Max(), "0.000") + " at most");
                            if (judge)
                                _said.Add("  " + view.Name + ", sharpness " + N(dials[d], "0.00") + dialMotion[d].Said());
                        }

                        continue;
                    }

                    _said.Add("  " + view.Name + ": apart from the first way by " + N(apart / at, "0.0000") + " on average (worst frame " + N(worstMean, "0.0000") + "; as the surfaces face " + N(seenApart / at, "0.0000") + "), at most " + N(most, "0.00")
                        + "; " + N(100 * some / at, "0.000") + " % of the pixels by over 0.1, " + N(100 * lots / at, "0.0000") + " % by over 0.3. The first way from itself with other looks: " + N(rough / at, "0.0000") + ", " + N(100 * roughSome / at, "0.000") + " %, " + N(100 * roughLots / at, "0.0000") + " %. "
                        + (view.Still ? "From frame to frame the difference moves by " + N(sways / at, "0.00000") + " on average, " + N(swaysMost, "0.00000") + " in the worst. " : "") + N(100 * worked / at, "0.0") + " % of the squares have edges in them; " + N(100 * pixels / at, "0") + " % of the picture is drawn on");
                    _said.Add("  " + view.Name + motion.Said());
                    if (card)
                    {
                        eachOurs.Sort();
                        eachTheirs.Sort();
                        double High(List<double> of, double share) { return of[Math.Min((int)(of.Count * share), of.Count - 1)]; }
                        _said.Add("  " + view.Name + ": each run by itself, " + eachOurs.Count + " of each in turns: as it was " + N(eachTheirs.Average(), "0.000") + " ms, 99 in 100 under " + N(High(eachTheirs, 0.99), "0.000") + ", the dearest " + N(eachTheirs.Last(), "0.000")
                            + "; now " + N(eachOurs.Average(), "0.000") + ", " + N(High(eachOurs, 0.99), "0.000") + ", " + N(eachOurs.Last(), "0.000") + ". The thread that draws: " + N(threadTheirs / eachTheirs.Count, "0.000") + " ms, now " + N(threadOurs / eachOurs.Count, "0.000"));
                    }

                    if (card)
                        _said.Add("  " + view.Name + ": card time, as it was " + N(theirs.Average(), "0.000") + " ms on average, " + N(theirs.Max(), "0.000") + " at most; now " + N(ours.Average(), "0.000") + ", " + N(ours.Max(), "0.000") + " at most (each frame's the middle of five)");
                }
            }
            finally
            {
                MoonShadow.TestCloud = null;
                MoonShadow.TestStop = 0;
                WeatherState.MoonShadowSharpness = 1f;
                for (int n = let.Count - 1; n >= 0; n--)
                    let[n].Dispose();
            }

            Judge(true, "done");
        }

        // What the eye follows in a moving picture: each place on what is drawn, found again in the frame before by the camera's movement, and how much its light has changed since. The first way has changes too
        // (the shadows move, and the pixels fall elsewhere): what counts is a change of ours where the first way has none. And what the looks into squares missed: pixels in a square that was given one
        // answer where the first way has another.
        private sealed class Motion
        {
            private readonly int _wide, _tall;
            private byte[] _mine, _old, _mineWas, _oldWas, _squares;
            private float[] _deep, _deepWas, _went, _wentOld;       // (the last two: by how much each place's light changed in the last step, ours and the first way's)
            private Seen _seen, _seenWas;
            private double _moves, _movesOld, _pops, _popsOld, _missed, _missedMuch, _worstPops, _worstMissed, _backs, _backsOld, _worstBacks;
            public byte[] Marks;       // where the light of the last frame went back the way it had come in the one before (255)
            private int _times, _frame, _worstPopsAt, _worstMissedAt;

            public Motion(int wide, int tall)
            {
                _wide = wide;
                _tall = tall;
            }

            public void Next(byte[] mine, byte[] old, byte[] squares, Texture2D deep, Device device, DeviceContext context, Seen seen, int frame)
            {
                _mineWas = _mine;
                _oldWas = _old;
                _deepWas = _deep;
                _seenWas = _seen;
                _mine = mine;
                _old = old;
                _squares = squares;
                _seen = seen;
                _frame = frame - 1;
                byte[] bytes = Bytes(device, context, deep, 4);
                _deep = new float[_wide * _tall];
                System.Buffer.BlockCopy(bytes, 0, _deep, 0, bytes.Length);
                for (int n = 0; n < _deep.Length; n++)
                    _deep[n] = _deep[n] <= 0f ? 0f : Math.Abs(seen.Lens.W / (_deep[n] + seen.Lens.Z));
            }

            private static float Between(byte[] of, int wide, int x, int y, float fx, float fy)
            {
                int n = y * wide + x;
                return ((of[n] * (1f - fx) + of[n + 1] * fx) * (1f - fy) + (of[n + wide] * (1f - fx) + of[n + wide + 1] * fx) * fy) / 255f;
            }

            public void Judge(float[] facing)
            {
                double moves = 0, movesOld = 0;
                float[] goes = _mineWas == null ? null : new float[_wide * _tall], goesOld = goes == null ? null : new float[_wide * _tall];
                Marks = new byte[_wide * _tall];
                long backs = 0, backsOld = 0, pops = 0, popsOld = 0, missed = 0, much = 0, count = 0, there = 0;
                object gate = new object();
                int squaresWide = (_wide + 3) / 4;
                System.Threading.Tasks.Parallel.For(0, _tall, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 6 }, y =>
                {
                    double m = 0, o = 0;
                    long ba = 0, bo = 0, p = 0, po = 0, mi = 0, mu = 0, c = 0, th = 0;
                    for (int x = 0; x < _wide; x++)
                    {
                        int n = y * _wide + x;
                        float takes = facing[n] < 0f ? -1f : Math.Min(facing[n] * 2f, 1f), d = _deep[n];
                        if (takes < 0f)
                            continue;
                        th++;
                        if (_squares[((y >> 2) * squaresWide + (x >> 2)) * 4] <= 252)
                        {
                            float off = Math.Abs(_mine[n] - _old[n]) / 255f * takes;
                            mi += off > 0.1f ? 1 : 0;
                            mu += off > 0.3f ? 1 : 0;
                        }

                        if (_mineWas == null || takes <= 0f)
                            continue;
                        Vector4 r = _seen.Right, u = _seen.Up, b = _seen.Back;
                        float gx = ((x + 0.5f) / _wide * 2f - 1f) * _seen.Lens.X * d, gy = (1f - (y + 0.5f) / _tall * 2f) * _seen.Lens.Y * d;
                        float px = r.X * gx + u.X * gy - b.X * d + _seen.From.X - _seenWas.From.X, py = r.Y * gx + u.Y * gy - b.Y * d + _seen.From.Y - _seenWas.From.Y, pz = r.Z * gx + u.Z * gy - b.Z * d + _seen.From.Z - _seenWas.From.Z;
                        r = _seenWas.Right;
                        u = _seenWas.Up;
                        b = _seenWas.Back;
                        float ahead = -(px * b.X + py * b.Y + pz * b.Z);
                        if (ahead < 0.05f)
                            continue;
                        float atX = ((px * r.X + py * r.Y + pz * r.Z) / (ahead * _seenWas.Lens.X) * 0.5f + 0.5f) * _wide - 0.5f, atY = (0.5f - (px * u.X + py * u.Y + pz * u.Z) / (ahead * _seenWas.Lens.Y) * 0.5f) * _tall - 0.5f;
                        int ix = (int)Math.Floor(atX), iy = (int)Math.Floor(atY);
                        if (ix < 0 || iy < 0 || ix >= _wide - 1 || iy >= _tall - 1)
                            continue;
                        bool same = true;
                        for (int k = 0; k < 4; k++)
                            same &= Math.Abs(_deepWas[(iy + (k >> 1)) * _wide + ix + (k & 1)] - ahead) < 0.01f + 0.01f * ahead;
                        if (!same)
                            continue;
                        c++;
                        float a = (_mine[n] / 255f - Between(_mineWas, _wide, ix, iy, atX - ix, atY - iy)) * takes, e = (_old[n] / 255f - Between(_oldWas, _wide, ix, iy, atX - ix, atY - iy)) * takes;
                        goes[n] = a;
                        goesOld[n] = e;
                        if (_went != null)
                        {
                            // (Up and straight down again, or down and up: that is what flickers.)
                            int then = (int)(atY + 0.5f) * _wide + (int)(atX + 0.5f);
                            bool back = Math.Min(Math.Abs(a), Math.Abs(_went[then])) > 0.08f && a * _went[then] < 0f;
                            Marks[n] = back ? (byte)255 : (byte)0;
                            ba += back ? 1 : 0;
                            bo += Math.Min(Math.Abs(e), Math.Abs(_wentOld[then])) > 0.08f && e * _wentOld[then] < 0f ? 1 : 0;
                        }

                        a = Math.Abs(a);
                        e = Math.Abs(e);
                        m += a;
                        o += e;
                        p += a > 0.15f && e < 0.05f ? 1 : 0;
                        po += e > 0.15f && a < 0.05f ? 1 : 0;
                    }

                    lock (gate)
                    {
                        moves += m;
                        movesOld += o;
                        backs += ba;
                        backsOld += bo;
                        pops += p;
                        popsOld += po;
                        missed += mi;
                        much += mu;
                        count += c;
                        there += th;
                    }
                });

                double of = Math.Max(there, 1), found = Math.Max(count, 1);
                _missed += missed / of;
                _missedMuch += much / of;
                if (much / of > _worstMissed)
                {
                    _worstMissed = much / of;
                    _worstMissedAt = _frame;
                }

                if (_mineWas != null)
                {
                    _moves += moves / found;
                    _movesOld += movesOld / found;
                    _backs += backs / found;
                    _backsOld += backsOld / found;
                    _worstBacks = Math.Max(_worstBacks, backs / found);
                    _pops += pops / found;
                    _popsOld += popsOld / found;
                    if (pops / found > _worstPops)
                    {
                        _worstPops = pops / found;
                        _worstPopsAt = _frame;
                    }
                }

                _went = goes;
                _wentOld = goesOld;
                _times++;
            }

            public string Said()
            {
                double t = Math.Max(_times - 1, 1);
                return ": place by place from frame to frame the light changes by " + N(_moves / t, "0.00000") + ", the first way's by " + N(_movesOld / t, "0.00000") + "; it jumps where the first way's stays in " + N(100 * _pops / t, "0.0000") + " % (worst frame " + N(100 * _worstPops, "0.0000") + " %, number "
                    + _worstPopsAt + "), the other way about in " + N(100 * _popsOld / t, "0.0000") + " %. It goes up and straight down again, or the other way about, in " + N(100 * _backs / Math.Max(_times - 2, 1), "0.0000") + " % (worst frame " + N(100 * _worstBacks, "0.0000") + " %), the first way's in " + N(100 * _backsOld / Math.Max(_times - 2, 1), "0.0000") + " %. In squares given one answer: off by over 0.1 " + N(100 * _missed / _times, "0.0000") + " %, by over 0.3 " + N(100 * _missedMuch / _times, "0.0000") + " % (worst frame " + N(100 * _worstMissed, "0.0000") + " %, number " + _worstMissedAt + ")";
            }
        }

        private static double Clock(Device device, DeviceContext context, Action work, int times)
        {
            var took = new List<double>();
            using (var whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var from = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var to = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            {
                for (int n = 0; n < times; n++)
                {
                    context.Begin(whole);
                    context.End(from);
                    work();
                    context.End(to);
                    context.End(whole);
                    QueryDataTimestampDisjoint rate;
                    while (!context.GetData(whole, out rate))
                        System.Threading.Thread.Sleep(0);
                    long a = 0, b = 0;
                    while (!context.GetData(from, out a) || !context.GetData(to, out b))
                        System.Threading.Thread.Sleep(0);
                    if (!rate.Disjoint)
                        took.Add((b - a) * 1000.0 / rate.Frequency);
                }
            }

            took.Sort();
            return took.Count > 0 ? took[took.Count / 2] : 0.0;
        }

        private static byte[] Bytes(Device device, DeviceContext context, Texture2D from, int each)
        {
            Texture2DDescription read = from.Description;
            read.BindFlags = BindFlags.None;
            read.Usage = ResourceUsage.Staging;
            read.CpuAccessFlags = CpuAccessFlags.Read;
            var bytes = new byte[read.Width * read.Height * each];
            using (var back = new Texture2D(device, read))
            {
                context.CopyResource(from, back);
                SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < read.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, bytes, y * read.Width * each, read.Width * each);
                context.UnmapSubresource(back, 0);
            }

            return bytes;
        }

        // How much of the moon's light each pixel's surface takes as it faces; under nought where nothing is drawn.
        private static float[] Facing(Device device, DeviceContext context, Texture2D normals, Vector3 moon, int wide, int tall)
        {
            byte[] halves = Bytes(device, context, normals, 8);
            var facing = new float[wide * tall];
            fixed (byte* p = halves)
            {
                for (int n = 0; n < facing.Length; n++)
                {
                    ushort* h = (ushort*)(p + n * 8);
                    facing[n] = h[3] == 0 ? -1f : Math.Max(Sky.FromHalf(h[0]) * moon.X + Sky.FromHalf(h[1]) * moon.Y + Sky.FromHalf(h[2]) * moon.Z, 0f);
                }
            }

            return facing;
        }

        // The six maps, as the game's code has just laid them out, and its numbers for them.
        private static void MapsDrawn(Device device, DeviceContext context, Seen seen, Buffer constants, DepthStencilState closest, Texture2D shadows, Buffer csmBuffer, int side, bool mapped)
        {
            var states = (Array)_states.GetValue(_cascades);
            var csm = new float[300];
            var splits = (float[])_cascades.GetType().GetField("m_shadowCascadeSplitDepths", All).GetValue(_cascades);
            MatrixD toPicture = MatrixD.CreateScale(0.5, -0.5, 1.0) * MatrixD.CreateTranslation(0.5, 0.5, 0.0);
            for (int n = 0; n < 6; n++)
            {
                object state = states.GetValue(n), info = state.GetType().GetField("Info", All).GetValue(state);
                var turn = (MatrixD)info.GetType().GetField("LocalToProjection", All).GetValue(info);
                Seen from = seen;
                from.Turn = (Matrix)turn;
                context.UpdateSubresource(ref from, constants);
                var slicing = new DepthStencilViewDescription { Format = Format.D32_Float, Dimension = DepthStencilViewDimension.Texture2DArray, Texture2DArray = { ArraySize = 1, FirstArraySlice = n } };
                using (var slice = new DepthStencilView(device, shadows, slicing))
                {
                    context.ClearDepthStencilView(slice, DepthStencilClearFlags.Depth, 1f, 0);
                    if (mapped)
                    {
                        context.OutputMerger.SetDepthStencilState(closest);
                        context.OutputMerger.SetRenderTargets(slice, (RenderTargetView)null);
                        context.Rasterizer.SetViewport(0, 0, side, side);
                        context.PixelShader.Set(null);
                        context.Draw(_casting, 0);
                    }
                }

                Matrix row = Matrix.Transpose((Matrix)(turn * toPicture));
                for (int k = 0; k < 16; k++)
                    csm[n * 16 + k] = ((float*)&row)[k];
            }

            for (int n = 0; n < 8; n++)
                csm[256 + n] = n < splits.Length ? splits[n] : 1e20f;
            csm[296] = 1f / side;
            int cascades = 6;
            uint valid = (uint)_valid.GetValue(_cascades);
            csm[298] = *(float*)&cascades;
            csm[299] = *(float*)&valid;
            context.UpdateSubresource(csm, csmBuffer);
        }
    }
}
