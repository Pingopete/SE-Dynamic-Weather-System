using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        private static Texture2D _ridgeTex;
        private static ShaderResourceView _ridgeView;
        private static readonly Vector4[] RidgeData = new Vector4[64 * 38];
        private static readonly NearGround.Crest[] RidgeSources = new NearGround.Crest[128];

        // Project a conservative box around the tilted ellipsoid. A near-plane
        // crossing must never discard a visible tile. Each mask word is an
        // exact 16-bit integer in a float, including the last bit of slot 63.
        private static float Extent(Vector3 axis, Vector3 a, Vector3 b, Vector3 c)
        {
            return Math.Abs(Vector3.Dot(axis, a)) + Math.Abs(Vector3.Dot(axis, b)) + Math.Abs(Vector3.Dot(axis, c));
        }

        private static int Edge(float p, float near, float far, float lens, int side, bool low)
        {
            float z = (p < 0f) == low ? near : far;
            float tile = 0.5f * side * (1f + p / (z * lens));
            return (int)Math.Floor(MathHelper.Clamp(tile, -2f, side + 2f)) + (low ? -1 : 1);
        }

        internal static bool BinRidge(Vector4[] rows, int index, Vector3 centre, Vector3 a, Vector3 b, Vector3 c,
            Vector3 right, Vector3 up, Vector3 back, float lensX, float lensY)
        {
            float z = -Vector3.Dot(centre, back), dz = Extent(back, a, b, c);
            if (z + dz <= 0f) return false;
            float near = Math.Max(z - dz, 0.001f), far = Math.Max(z + dz, near);
            float x = Vector3.Dot(centre, right), dx = Extent(right, a, b, c);
            float y = -Vector3.Dot(centre, up), dy = Extent(up, a, b, c);
            int left = Math.Max(0, Edge(x - dx, near, far, lensX, 64, true));
            int top = Math.Max(0, Edge(y - dy, near, far, lensY, 36, true));
            int last = Math.Min(63, Edge(x + dx, near, far, lensX, 64, false));
            int bottom = Math.Min(35, Edge(y + dy, near, far, lensY, 36, false));
            if (left > last || top > bottom) return false;
            float bit = 1 << (index & 15);
            for (int j = top; j <= bottom; j++)
                for (int i = left; i <= last; i++)
                {
                    ref Vector4 mask = ref rows[(j + 2) * 64 + i];
                    switch (index >> 4)
                    {
                        case 0: mask.X += bit; break;
                        case 1: mask.Y += bit; break;
                        case 2: mask.Z += bit; break;
                        case 3: mask.W += bit; break;
                    }
                }
            return true;
        }

        private static int PackRidges(Device device, Vector3D camera, ref Constants data)
        {
            Resolved use = Resolved.Now;
            float speed = data.DriftMore.Y * data.DriftMore.Z;
            if (use.RidgeSnowRange <= data.Drifty.W || data.Drifty.X <= 0.001f || data.NearAt.W <= 1f || speed <= 0f)
                return 0;
            int available = NearGround.Ridges.Copy(RidgeSources, Planets.Now.Sky?.Key ?? 0L);
            Vector3 wind = WeatherState.WindDirection;
            if (available == 0 || wind.LengthSquared() < 0.001f) return 0;
            wind.Normalize();
            Vector3 planet = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z);
            Vector3 right = new Vector3(data.Right.X, data.Right.Y, data.Right.Z);
            Vector3 up = new Vector3(data.Up.X, data.Up.Y, data.Up.Z);
            Vector3 back = new Vector3(data.Back.X, data.Back.Y, data.Back.Z);
            Array.Clear(RidgeData, 128, RidgeData.Length - 128);
            float length = MathHelper.Clamp(20f + 3f * speed * use.SnowDriftLife, 24f, 96f);
            float width = 24f + length * 0.19f;
            float height = MathHelper.Clamp(5f + data.Drifty.Y * 0.75f, 7f, 22f);
            int count = 0;
            for (int i = 0; i < available && count < 64; i++)
            {
                ref NearGround.Crest site = ref RidgeSources[i];
                Vector3 source = (Vector3)(site.Source - camera);
                Vector3 vertical = Vector3.Normalize(source - planet);
                Vector3 across = Vector3.Cross(vertical, wind);
                if (across.LengthSquared() < 0.001f) continue;
                across.Normalize();
                Vector3 a = Vector3.Cross(across, vertical) * length;
                Vector3 c = vertical * height;
                Vector3 centre = source + a * 0.75f + c * 0.52f;
                if (!BinRidge(RidgeData, count, centre, a, across * width, c, right, up, back, data.Lens.X, data.Lens.Y))
                    continue;
                RidgeData[count] = new Vector4(source, site.Powder);
                RidgeData[64 + count] = new Vector4(length, width, height, site.Gain);
                count++;
            }
            if (count == 0) return 0;
            if (_ridgeView == null)
            {
                _ridgeTex = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = 64, Height = 38, ArraySize = 1, MipLevels = 1,
                    Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource
                }), "Sky.ridges");
                _ridgeView = new ShaderResourceView(device, _ridgeTex);
            }
            _context.UpdateSubresource(RidgeData, _ridgeTex, 0, 64 * 16);
            data.LocalWeather.Z = use.RidgeSnowRange;
            data.LocalWeather.W = data.Drifty.X;
            data.RidgeFlow = new Vector4(wind, 0f);
            return count;
        }
    }
}
