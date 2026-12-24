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
    /// 3D snow outside the game only, for the two halves of the carving: made-up things that drive and walk over the made-up ground (for CARVING, in the place of SHAPES), and a made-up carved map (for
    /// whoever draws, in the place of CARVING). Nothing in the game calls this.
    /// </summary>
    internal static class SnowDeepCarveStubs
    {
        private static readonly List<IDisposable> Held = new List<IDisposable>();
        private static CarveSkin _belly, _wheel, _blade;
        internal const float WheelRadius = 0.5f, WheelHalf = 0.2f, Clear = 0.35f;

        private static T Keep<T>(T one) where T : IDisposable
        {
            Held.Add(one);
            return one;
        }

        // ---- the made-up ground, on the processor (Snow3dStubs.hlsl, StubGround) --------------------------------------

        private static float Lumps(Vector2 p)
        {
            float ix = (float)Math.Floor(p.X), iy = (float)Math.Floor(p.Y), fx = p.X - ix, fy = p.Y - iy, sx = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f), sy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);
            uint ux = (uint)((int)ix + 1000000), uy = (uint)((int)iy + 1000000);
            float At(uint dx, uint dy)
            {
                uint h = unchecked((ux + dx) * 73856093u ^ (uy + dy) * 19349663u);
                h ^= h >> 13;
                h = unchecked(h * 0x5bd1e995u);
                h ^= h >> 15;
                double a = (h & 0xFFFFFFu) / 16777215.0 * 6.2831853;
                return (float)(Math.Sin(a) * (fx - dx) + Math.Cos(a) * (fy - dy));
            }

            return 1.5f * MathHelper.Lerp(MathHelper.Lerp(At(0, 0), At(1, 0), sx), MathHelper.Lerp(At(0, 1), At(1, 1), sx), sy);
        }

        private static float Smooth(float a, float b, float v)
        {
            v = MathHelper.Clamp((v - a) / (b - a), 0f, 1f);
            return v * v * (3f - 2f * v);
        }

        private static float Corner(float x, float y)
        {
            var p = new Vector2(x, y);
            float away = p.Length(), level = Smooth(6f, 60f, away);
            float h = level * (Lumps(p / 90f + 3.3f) * 5.5f + Lumps(p / 34f + 9.1f) * 1.8f + 1.2f * Smooth(40f, 260f, away) * away * 0.02f);
            h += 0.10f * Lumps(p / 5.3f + 2f) + 0.05f * Lumps(p / 2.3f + 8f) * Smooth(3f, 9f, away);
            Vector2 hole = p - new Vector2(7f, 5f);
            return h + 0.9f * Smooth(11f, 15.5f, x - 0.1f * y) - 0.75f * (float)Math.Exp(-hole.LengthSquared() / 2.4f);
        }

        /// <summary>How high the made-up ground stands, frame metres.</summary>
        internal static float Ground(float x, float y)
        {
            float ix = (float)Math.Floor(x), iy = (float)Math.Floor(y), fx = x - ix, fy = y - iy, a = Corner(ix, iy), b = Corner(ix + 1f, iy), c = Corner(ix, iy + 1f), d = Corner(ix + 1f, iy + 1f);
            return fx + fy < 1f ? a + (b - a) * fx + (c - a) * fy : d + (c - d) * (1f - fx) + (b - d) * (1f - fy);
        }

        // ---- made-up things -------------------------------------------------------------------------------------------

        // A strip of profile points (across, up) pulled out along z from -half to half: triangles of the outside alone.
        private static CarveSkin Pulled(Device device, Vector2[] line, float half, bool closed)
        {
            var points = new List<Vector3>();
            var into = new List<int>();
            foreach (Vector2 p in line)
            {
                points.Add(new Vector3(p.X, p.Y, -half));
                points.Add(new Vector3(p.X, p.Y, half));
            }

            int n = line.Length;
            for (int k = 0; k < (closed ? n : n - 1); k++)
            {
                int a = 2 * k, b = 2 * ((k + 1) % n);
                into.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
            }

            // (And its two ends.)
            if (closed)
                for (int k = 1; k + 1 < n; k++)
                    into.AddRange(new[] { 0, 2 * k, 2 * k + 2, 1, 2 * k + 1, 2 * k + 3 });
            var skin = new CarveSkin { Many = into.Count, Low = new Vector3(1e9f), High = new Vector3(-1e9f) };
            foreach (Vector3 p in points)
            {
                skin.Low = Vector3.Min(skin.Low, p);
                skin.High = Vector3.Max(skin.High, p);
            }

            skin.Vertices = Keep(Buffer.Create(device, BindFlags.VertexBuffer, points.ToArray()));
            skin.Indices = Keep(Buffer.Create(device, BindFlags.IndexBuffer, into.ToArray()));
            return skin;
        }

        /// <summary>A ship's flat underside, `wide` across and `along` its way, its middle in the middle.</summary>
        internal static CarveSkin Hull(Device device, float wide, float along)
        {
            var points = new[] { new Vector3(-wide / 2f, 0f, -along / 2f), new Vector3(wide / 2f, 0f, -along / 2f), new Vector3(wide / 2f, 0f, along / 2f), new Vector3(-wide / 2f, 0f, along / 2f) };
            return new CarveSkin { Many = 6, Low = points[0], High = points[2] + new Vector3(0f, 0.1f, 0f), Vertices = Keep(Buffer.Create(device, BindFlags.VertexBuffer, points)), Indices = Keep(Buffer.Create(device, BindFlags.IndexBuffer, new[] { 0, 1, 2, 0, 2, 3 })) };
        }

        /// <summary>It lies low over the ground with its middle at that place, and slides north.</summary>
        internal static void Lies(CarveSet set, SnowFrame frame, CarveSkin hull, Vector3 middle) =>
            set.Things[set.Many++] = new CarveThing { Id = 900, Whose = 900, Skin = hull, Leaves = 0.04f, At = MatrixD.CreateWorld(frame.Out(middle), frame.North, frame.Up) };

        /// <summary>
        /// A look at them after so many seconds, ready to Give. The rover goes north along x = 8 (its belly 35 cm over the ground, four wheels: 1 its hull, 2 to 5 its wheels) at `speed`; the dozer's blade (6), 3 m
        /// wide and 5 cm over the ground, along x = -8 at 2 m/s, turned by 20 degrees; somebody (7) walks along x = 0 at 1.4 m/s, thirteen bones. All start at y = -8, but the walker, at 1.
        /// </summary>
        internal static CarveSet Things(Device device, SnowFrame frame, float seconds, float speed = 8f)
        {
            if (_belly == null)
            {
                // (Pulled out along z, which is their length for the hull and across for the wheels and the blade.)
                _belly = Pulled(device, new[] { new Vector2(-1.1f, 0.9f), new Vector2(-1.1f, 0.25f), new Vector2(-0.7f, 0f), new Vector2(0.7f, 0f), new Vector2(1.1f, 0.25f), new Vector2(1.1f, 0.9f) }, 2.6f, false);
                var round = new Vector2[24];
                for (int k = 0; k < round.Length; k++)
                    round[k] = new Vector2((float)Math.Cos(k * Math.PI / 12.0), (float)Math.Sin(k * Math.PI / 12.0)) * WheelRadius;
                _wheel = Pulled(device, round, WheelHalf, true);
                _blade = Pulled(device, new[] { new Vector2(0.35f, 0f), new Vector2(0.12f, 0.12f), new Vector2(0f, 0.45f), new Vector2(0.1f, 0.9f), new Vector2(0f, 0.9f), new Vector2(-0.12f, 0.45f), new Vector2(0f, 0.08f) }, 1.5f, true);
            }

            CarveSet set = SnowDeepCarve.Empty();
            // A thing's own axes, in frame metres: x across, y up, z behind.
            MatrixD Stands(Vector3 at, Vector3 ahead, Vector3 up)
            {
                Vector3 World(Vector3 v) => frame.East * v.X + frame.North * v.Y + frame.Up * v.Z;
                ahead = Vector3.Normalize(ahead);
                Vector3 across = Vector3.Normalize(Vector3.Cross(ahead, up));
                return MatrixD.CreateWorld(frame.Out(at), World(ahead), World(Vector3.Cross(across, ahead)));
            }

            float y = -8f + speed * seconds;
            const float x = 8f, wide = 0.95f, axle = 1.7f;
            float front = 0.5f * (Ground(x - wide, y + axle) + Ground(x + wide, y + axle)), rear = 0.5f * (Ground(x - wide, y - axle) + Ground(x + wide, y - axle));
            Vector3 ahead_ = new Vector3(0f, 2f * axle, front - rear);
            set.Things[set.Many++] = new CarveThing { Id = 1, Whose = 1, Skin = _belly, Leaves = 0.04f, At = Stands(new Vector3(x, y, 0.5f * (front + rear) + Clear), ahead_, Vector3.UnitZ) };
            for (int k = 0; k < 4; k++)
            {
                float wx = x + ((k & 1) == 0 ? -wide : wide), wy = y + (k < 2 ? -axle : axle), turned = (y + 8f) / WheelRadius;
                // (A wheel's own z is its axle here; it turns about it.)
                set.Things[set.Many++] = new CarveThing { Id = 2 + k, Whose = 1, Skin = _wheel, Leaves = 0.06f, At = Stands(new Vector3(wx, wy, Ground(wx, wy) + WheelRadius), Vector3.UnitX, new Vector3(0f, (float)Math.Sin(turned), (float)Math.Cos(turned))) };
            }

            float by = -8f + 2f * seconds;
            const float slant = 0.35f;
            set.Things[set.Many++] = new CarveThing { Id = 6, Whose = 6, Skin = _blade, Leaves = 0.04f, At = Stands(new Vector3(-8f, by, Ground(-8f, by) + 0.05f), new Vector3(-(float)Math.Cos(slant), (float)Math.Sin(slant), 0f), Vector3.UnitZ) };

            // Somebody 1.8 m tall: legs that swing, a trunk, arms, a head. Own metres: x to the right, y up, z behind.
            float step = seconds * 1.4f / 0.7f * (float)Math.PI, sy = 1f + 1.4f * seconds;
            int first = set.BonesMany;
            void Bone(Vector3 a, Vector3 b, float r) => set.Bones[set.BonesMany++] = new CarveBone { A = a, B = b, Radius = r };
            for (int side = -1; side <= 1; side += 2)
            {
                float swing = (float)Math.Sin(step) * side, lift = Math.Max((float)Math.Cos(step) * side, 0f);
                var hip = new Vector3(0.11f * side, 0.92f, 0f);
                var ankle = new Vector3(0.11f * side, 0.09f + 0.14f * lift, -0.35f * swing);
                Vector3 knee = 0.5f * (hip + ankle) + new Vector3(0f, 0f, -0.05f - 0.16f * lift);
                Bone(hip, knee, 0.09f);
                Bone(knee, ankle, 0.07f);
                Bone(ankle + new Vector3(0f, -0.03f, 0.06f), ankle + new Vector3(0f, -0.03f, -0.18f), 0.055f);
                var shoulder = new Vector3(0.22f * side, 1.45f, 0f);
                var elbow = new Vector3(0.28f * side, 1.17f, 0.1f * swing);
                Bone(shoulder, elbow, 0.06f);
                Bone(elbow, new Vector3(0.28f * side, 0.93f, 0.25f * swing), 0.05f);
            }

            Bone(new Vector3(0f, 0.95f, 0f), new Vector3(0f, 1.2f, 0f), 0.17f);
            Bone(new Vector3(0f, 1.2f, 0f), new Vector3(0f, 1.42f, 0f), 0.18f);
            Bone(new Vector3(0f, 1.62f, 0f), new Vector3(0f, 1.68f, 0f), 0.13f);
            set.Things[set.Many++] = new CarveThing { Id = 7, Whose = 7, First = first, Many = set.BonesMany - first, Leaves = 0.10f, Wades = true, At = Stands(new Vector3(0f, sy, Ground(0f, sy)), Vector3.UnitY, Vector3.UnitZ) };
            return set;
        }

        // ---- a made-up carved map --------------------------------------------------------------------------------------

        /// <summary>The map as SnowCarved.hlsli has it, empty: how the real one is made too (written through a view of R32_UINT, which every card of this kind can read and write in place).</summary>
        internal static Texture2D Map(Device device, out ShaderResourceView from, out UnorderedAccessView into)
        {
            var map = new Texture2D(device, new Texture2DDescription
            {
                Width = SnowDeepCarve.Cells, Height = SnowDeepCarve.Cells, ArraySize = SnowDeepCarve.Slices, MipLevels = 1, Format = Format.R16G16_Typeless, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            });
            from = new ShaderResourceView(device, map, new ShaderResourceViewDescription { Format = Format.R16G16_Float, Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.Texture2DArray, Texture2DArray = { MipLevels = 1, ArraySize = SnowDeepCarve.Slices } });
            into = new UnorderedAccessView(device, map, new UnorderedAccessViewDescription { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Texture2DArray, Texture2DArray = { ArraySize = SnowDeepCarve.Slices } });
            return map;
        }

        private static ShaderResourceView _from;
        private static UnorderedAccessView _into;
        private static ComputeShader _shader;
        private static Buffer _part;

        /// <summary>Puts it in the place of the real one, whole, for the frame given. Call it before SnowDeepStubs.Fill, so that the numbers say it is there.</summary>
        internal static void Fill(Device device, DeviceContext context, SnowFrame frame)
        {
            if (_shader == null)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Get("Snow3dCarveStubs.hlsl"), "CSStubCarved", "cs_5_0"))
                    _shader = Keep(new ComputeShader(device, built.Bytecode));
                Keep(Map(device, out _from, out _into));
                Keep(_from);
                Keep(_into);
                _part = Keep(new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
            }

            ComputeShaderStage card = context.ComputeShader;
            card.Set(_shader);
            card.SetConstantBuffer(1, _part);
            card.SetUnorderedAccessView(0, _into);
            for (int k = 0; k < SnowDeepCarve.Slices; k++)
            {
                float t = SnowDeepCarve.Cell(k);
                context.UpdateSubresource(new[] { (int)Math.Floor(frame.Eye.X / t) - SnowDeepCarve.Cells / 2, (int)Math.Floor(frame.Eye.Y / t) - SnowDeepCarve.Cells / 2, k, 0 }, _part);
                context.Dispatch(SnowDeepCarve.Cells / 8, SnowDeepCarve.Cells / 8, 1);
            }

            card.SetUnorderedAccessView(0, null);
            SnowDeepCarve.View = _from;
            SnowDeepCarve.Wading = true;
        }

        internal static void LetGo()
        {
            foreach (IDisposable one in Held)
                one.Dispose();
            Held.Clear();
            _belly = _wheel = _blade = null;
            _shader = null;
            if (ReferenceEquals(SnowDeepCarve.View, _from))
                SnowDeepCarve.View = null;
            _from = null;
            _into = null;
        }
    }
}
