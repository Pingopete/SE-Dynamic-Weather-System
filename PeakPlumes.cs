using System;
using Sandbox.Game.Entities;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // One summit per survey patch. Only the game thread touches MyPlanet.
    // No near-ground maps, gust volumes, flakes or ambient audio at this range.
    internal static class PeakPlumes
    {
        internal struct Summit
        {
            internal Vector3D Source;
            internal float Snow;
        }

        private const int W = GroundSurvey.Wide, Patch = 16;
        internal const int Limit = GroundSurvey.Cells / (Patch * Patch);
        private static readonly Summit[] Sites = new Summit[Limit];
        private static readonly object Gate = new object();
        private static GroundSurvey _reading;
        private static int _next, _count;

        internal static void Reset()
        {
            if (_reading == null) return;
            lock (Gate)
            {
                _reading = null;
                _next = _count = 0;
            }
        }

        internal static int Copy(long key, Summit[] into)
        {
            lock (Gate)
            {
                if (_reading == null || _reading.Key != key) return 0;
                Array.Copy(Sites, into, _count);
                return _count;
            }
        }

        internal static int Find(GroundSurvey map, int patch)
        {
            int left = patch % (W / Patch) * Patch, top = patch / (W / Patch) * Patch;
            float[] h = map.Height;
            int pick = -1;
            float best = 0f;
            for (int y = Math.Max(top, 1); y < Math.Min(top + Patch, GroundSurvey.Tall - 1); y++)
            for (int x = left; x < left + Patch; x++)
            {
                int i = y * W + x;
                if (map.Frozen[i] < 0.2f) continue;
                int west = x == 0 ? i + W - 1 : i - 1, east = x == W - 1 ? i - W + 1 : i + 1;
                float high = h[i];
                if (high < h[west] || high < h[east] || high < h[i - W] || high < h[i + W]) continue;
                float rise = high - 0.25f * (h[west] + h[east] + h[i - W] + h[i + W]);
                if (rise < Math.Max(6f, map.Radius * 0.0004f)) continue;
                float score = (rise + 0.3f * map.Relief[i] + 0.04f * high) * map.Frozen[i];
                if (score > best) { best = score; pick = i; }
            }
            return pick;
        }

        internal static void Update(MyPlanet planet, Vector3D centre, Vector3D camera)
        {
            float range = Resolved.Now.HorizonPlumeKm * 1000f;
            GroundSurvey survey = range > 2000f && Planets.Now.Bare == null ? GroundSurvey.Of(planet.EntityId) : null;
            if (survey == null) { Reset(); return; }
            if (!ReferenceEquals(_reading, survey))
            {
                Reset();
                lock (Gate) _reading = survey;
            }
            double reach = planet.MaximumRadius + range;
            if (_next >= Limit || Vector3D.DistanceSquared(camera, centre) > reach * reach) return;
            // Interleave latitudes and longitudes during warm-up. At most 1024
            // cheap comparisons and one five-point refinement per game tick.
            for (int p = 0; p < 4 && _next < Limit; p++)
            {
                int cell = Find(survey, (_next++ * 149) % Limit);
                if (cell < 0) continue;
                double high = 0;
                Vector3D source = centre;
                try
                {
                    for (int j = 0; j < GroundSurvey.Spots; j++)
                    {
                        Vector3D at = centre + (Vector3D)GroundSurvey.Way(cell, j) * survey.Radius;
                        Vector3D point = planet.GetClosestSurfacePointGlobal(ref at);
                        double r = Vector3D.DistanceSquared(point, centre);
                        if (r > high) { source = point; high = r; }
                    }
                }
                catch (Exception) { return; } // Planet unloading, skip this patch.
                if (high > 0)
                    lock (Gate) Sites[_count++] = new Summit { Source = source, Snow = survey.Frozen[cell] };
                break;
            }
        }
    }

    internal static unsafe partial class Sky
    {
        private static Texture2D _peakTex;
        private static ShaderResourceView _peakView;
        private static readonly Vector4[] PeakData = new Vector4[64 * 39];
        private static readonly PeakPlumes.Summit[] Peaks = new PeakPlumes.Summit[PeakPlumes.Limit];

        // Cull the far side of the globe even if the terrain mesh is out of draw range.
        internal static bool PeakVisible(Vector3 source, Vector3 planet, float radius)
        {
            float along = MathHelper.Clamp(Vector3.Dot(planet, source) / Math.Max(source.LengthSquared(), 1f), 0f, 1f);
            return (planet - source * along).LengthSquared() >= radius * radius;
        }

        private static int PackPeaks(Device device, Vector3D camera, ref Constants data)
        {
            Resolved use = Resolved.Now;
            float end = use.HorizonPlumeKm * 1000f;
            if (end <= 2000f || Planets.Now.Bare != null) return 0;
            long key = Planets.Now.Sky?.Key ?? 0L;
            int available = PeakPlumes.Copy(key, Peaks);
            if (available == 0) return 0;
            Vector3 planet = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z);
            Vector3 right = new Vector3(data.Right.X, data.Right.Y, data.Right.Z);
            Vector3 up = new Vector3(data.Up.X, data.Up.Y, data.Up.Z);
            Vector3 back = new Vector3(data.Back.X, data.Back.Y, data.Back.Z);
            Array.Clear(PeakData, 128, 64 * 36);
            int count = 0;
            using (ConditionsView weather = Conditions.Take())
            {
                if (!weather.Weather || weather.Key != key) return 0;
                for (int i = 0; i < available && count < 32; i++)
                {
                    Vector3 source = (Vector3)(Peaks[i].Source - camera);
                    float d = source.Length();
                    if (d <= 2000f || d >= end) continue;
                    // Bound the whole plume before interpolating the weather.
                    float size = 70f + Math.Min(d * 0.005f, 360f);
                    float pad = 2.5f * size, depth = -Vector3.Dot(source, back) + pad;
                    if (depth <= 0f || Math.Abs(Vector3.Dot(source, right)) > depth * data.Lens.X + pad ||
                        Math.Abs(Vector3.Dot(source, up)) > depth * data.Lens.Y + pad ||
                        !PeakVisible(source, planet, data.Ground.X)) continue;
                    Vector3 vertical = Vector3.Normalize(source - planet);
                    // The model's wind aloft is a proxy for exposed crest wind.
                    Condition air = weather.At(vertical);
                    Vector3 wind = Conditions.Along(vertical, air.WindE, air.WindN);
                    float speed = wind.Length();
                    float lift = MathHelper.Clamp((speed * use.SnowDriftLikely - use.SnowDriftWind) / 9f, 0f, 1f);
                    if (speed < 0.01f || lift <= 0f) continue;
                    wind /= speed;
                    float fade = MathHelper.Clamp((d - 2000f) / 500f, 0f, 1f) * MathHelper.Clamp((end - d) / (0.15f * end), 0f, 1f);
                    float length = size * (0.8f + 0.45f * lift);
                    Vector3 a = wind * length, c = vertical * (length * 0.22f);
                    Vector3 mid = source + a * 0.75f + c * 0.52f;
                    if (!BinRidge(PeakData, count, mid, a, Vector3.Cross(vertical, a) * 0.4f, c,
                        right, up, back, data.Lens.X, data.Lens.Y)) continue;
                    PeakData[count] = new Vector4(source, fade * lift * Peaks[i].Snow);
                    PeakData[64 + count] = new Vector4(wind, length);
                    PeakData[64 * 38 + count] = new Vector4((float)((weather.Clock * 0.35 + i * 3.71) % 64.0), 0f, 0f, 0f);
                    count++;
                }
            }
            if (count == 0) return 0;
            if (_peakView == null)
            {
                _peakTex = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = 64, Height = 39, ArraySize = 1, MipLevels = 1,
                    Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource
                }), "Sky.peaks");
                _peakView = new ShaderResourceView(device, _peakTex);
            }
            _context.UpdateSubresource(PeakData, _peakTex, 0, 64 * 16);
            data.RidgeFlow.W = count;
            return count;
        }
    }
}
