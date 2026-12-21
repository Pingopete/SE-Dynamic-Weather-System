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

        // Fine crest discovery stays within the rolling survey even at 100 km.
        internal static float CrestRange(float km) => Math.Min(km * 1000f, 2400f);

        internal static Vector4 Shape(float scale, float tail)
        {
            // Half axes and centre along the wind. Anchor the upwind end a
            // quarter scale before the crest, even as the tail gets longer.
            float along = scale * (0.25f + 1.75f * tail) * 0.5f;
            return new Vector4(along, scale * 0.4f, scale * 0.22f, along - scale * 0.25f);
        }

        internal static float Fade(float d, float local, float end)
        {
            if (d <= 0.65f * local || d >= end) return 0f;
            return MathHelper.Clamp((d / local - 0.65f) / 0.35f, 0f, 1f)
                * MathHelper.Clamp((1f - d / end) / 0.15f, 0f, 1f);
        }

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
            GroundSurvey survey = range > 0f && Planets.Now.Bare == null ? GroundSurvey.Of(planet.EntityId) : null;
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

        private static bool AlreadyPacked(Vector3 source, int count)
        {
            // The two surveys can find the same crest within one 80 m cell diagonal.
            for (int i = 0; i < count; i++)
            {
                Vector4 p = PeakData[i];
                if (Vector3.DistanceSquared(source, new Vector3(p.X, p.Y, p.Z)) < 120f * 120f) return true;
            }
            return false;
        }

        private static int PackPeaks(Device device, Vector3D camera, ref Constants data)
        {
            Resolved use = Resolved.Now;
            float end = use.HorizonPlumeKm * 1000f;
            float local = use.SnowDriftFar;
            // Slider is a percentage of full height. The ellipsoid uses half axes.
            float offset = use.PlumeHeightOffset * 0.02f;
            if (end <= 0.65f * local || Planets.Now.Bare != null)
            {
                DrawnCrests.Clear();
                return 0;
            }
            long key = Planets.Now.Sky?.Key ?? 0L;
            int available = PeakPlumes.Copy(key, Peaks);
            int current = NearGround.Ridges.Copy(RidgeSources, key, out int revision);
            int crests = DrawnCrests.Append(RidgeSources, current, key, revision, camera);
            if (available + crests == 0) return 0;
            Vector3 planet = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z);
            Vector3 right = new Vector3(data.Right.X, data.Right.Y, data.Right.Z);
            Vector3 up = new Vector3(data.Up.X, data.Up.Y, data.Up.Z);
            Vector3 back = new Vector3(data.Back.X, data.Back.Y, data.Back.Z);
            Array.Clear(PeakData, 128, 64 * 36);
            int count = 0;
            using (ConditionsView weather = Conditions.Take())
            {
                if (!weather.Weather || weather.Key != key) return 0;
                // Up to 32 global summits and 16 fresh crests. Recalled crests
                // borrow spare slots within the same 48-plume draw budget.
                int fineCount = 0;
                for (int i = 0; i < available + crests; i++)
                {
                    int j = i - available;
                    bool fine = j >= 0;
                    if (!fine && count >= 32) { i = available - 1; continue; }
                    if (count >= 48) break;
                    if (fine && j < current && fineCount >= 16)
                    {
                        i = available + current - 1;
                        continue;
                    }
                    Vector3 source = (Vector3)((fine ? RidgeSources[j].Source : Peaks[i].Source) - camera);
                    float d = source.Length();
                    float fade = PeakPlumes.Fade(d, local, end);
                    if (fade <= 0f) continue;
                    // Bound the whole plume before interpolating the weather.
                    float size = (70f + Math.Min(d * 0.005f, 360f)) * use.PlumeSize;
                    float pad = size * 1.25f * (1.75f * use.PlumeTail + 0.7f);
                    float depth = -Vector3.Dot(source, back) + pad;
                    if (depth <= 0f || Math.Abs(Vector3.Dot(source, right)) > depth * data.Lens.X + pad ||
                        Math.Abs(Vector3.Dot(source, up)) > depth * data.Lens.Y + pad ||
                        !PeakVisible(source, planet, data.Ground.X)) continue;
                    if (fine && AlreadyPacked(source, count)) continue;
                    Vector3 vertical = Vector3.Normalize(source - planet);
                    // The model's wind aloft is a proxy for exposed crest wind.
                    Condition air = weather.At(vertical);
                    Vector3 wind = Conditions.Along(vertical, air.WindE, air.WindN);
                    float speed = wind.Length();
                    float lift = MathHelper.Clamp((speed * use.SnowDriftLikely - use.SnowDriftWind) / 9f, 0f, 1f);
                    if (speed < 0.01f || lift <= 0f) continue;
                    wind /= speed;
                    Vector4 shape = PeakPlumes.Shape(size * (0.8f + 0.45f * lift), use.PlumeTail);
                    Vector3 a = wind * shape.X, b = Vector3.Cross(vertical, wind) * shape.Y, c = vertical * shape.Z;
                    Vector3 mid = source + wind * shape.W + c * offset;
                    if (!BinRidge(PeakData, count, mid, a, b, c, right, up, back, data.Lens.X, data.Lens.Y)) continue;
                    float snow = fine ? RidgeSources[j].Powder : Peaks[i].Snow;
                    int seed = fine ? RidgeSources[j].Site : i;
                    float phase = (float)((weather.Clock * 0.35 + seed * 3.71) % 64.0);
                    PeakData[count] = new Vector4(source, fade * lift * snow);
                    PeakData[64 + count] = new Vector4(wind, shape.X);
                    PeakData[64 * 38 + count] = new Vector4(phase, shape.Y, shape.Z, shape.W);
                    if (fine && j < current)
                    {
                        DrawnCrests.Remember(RidgeSources[j]);
                        fineCount++;
                    }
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
            data.RidgeFlow = new Vector4(local, offset, 0f, count);
            return count;
        }
    }
}
