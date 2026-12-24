using System;
using System.Collections.Generic;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities.Character;
using VRageMath;

namespace WeatherSurfaces
{
    // Where no grid's map covers the head: caves, overhangs, tunnels, a small ship overhead. Two things, both with at most one
    // of the game's rays at an update, and that at every third:
    //
    // The way in. Whoever stands in a cave has walked into it, so the way back to the rain is known without looking for it:
    // crumbs are dropped on the way in, and drawn tight like a string (a crumb is taken away again when the one before it can
    // be seen from the head). What is left of it is the way the sound comes, corners and all, and it leaves the head in the
    // direction of the last crumb. How wide the mouth is is not known: taken for some twelve square metres.
    //
    // And twelve fixed ways to look: a ray out, and up from places along it, until one of them has nothing over it. The share
    // of the ways that end in the open is how open it is. That finds wide openings one has not come in by.
    internal static partial class RainNear
    {
        private const int Crumbs = 64, Looks = 12;
        private const double CrumbStep = 1.5, LookFar = 24.0;
        internal const float Mouth = 12f;       // square metres
        private const int EveryUpdates = 3;

        private static readonly Vector3D[] Crumb = new Vector3D[Crumbs];
        private static int _crumbs, _wait, _rung, _look;
        private static bool _rays, _trailDue, _pull;
        private static double _lookOut;
        private static readonly float[] OpenAt = new float[Looks];      // metres to where a look found the open, 0 for nowhere
        private static int _looked;
        private static readonly double[] Rungs = { 3.0, 8.0, 15.0, LookFar };
        private static readonly List<MyPhysics.HitInfo> Hits = new List<MyPhysics.HitInfo>();

        private static void LoseTrail()
        {
            _crumbs = _looked = _look = _rung = 0;
            _trailDue = false;
            Array.Clear(OpenAt, 0, Looks);
        }

        // The crumbs, a look at a time with the head. In the open there is one, under the head.
        private static void Trail(Vector3D head, int where)
        {
            if (where == 1)
            {
                Crumb[0] = head;
                _crumbs = 1;
                _trailDue = false;
                _looked = _look = _rung = 0;
                return;
            }
            if (_crumbs == 0)
                return;
            double off = Vector3D.DistanceSquared(head, Crumb[_crumbs - 1]);
            if (off > 25.0 * 25.0)
            {
                _crumbs = 0;            // (not on foot)
                _trailDue = false;
                return;
            }
            // Back at one that was dropped before: what came after it is no longer the way.
            for (int n = 0; n < _crumbs - 1; n++)
            {
                if (Vector3D.DistanceSquared(head, Crumb[n]) < 1.0)
                    _crumbs = n + 1;
            }
            if (off > CrumbStep * CrumbStep)
            {
                if (_crumbs >= Crumbs)
                    _crumbs = 0;
                else
                    Crumb[_crumbs++] = head;
            }
            _trailDue = _crumbs > 1;
        }

        private static Vector3D Way(int look, Vector3 up, Vector3 a, Vector3 b)
        {
            bool high = look >= 8;
            double angle = high ? (look - 8 + 0.5) * Math.PI / 2 : look * Math.PI / 4;
            double rise = high ? 0.75 : 0.12, flat = Math.Sqrt(1.0 - rise * rise);
            return (Vector3D)a * (Math.Cos(angle) * flat) + (Vector3D)b * (Math.Sin(angle) * flat) + (Vector3D)up * rise;
        }

        // How far a ray goes before it meets something that is no person; -1 for nothing.
        private static double Meets(Vector3D from, Vector3D to)
        {
            Hits.Clear();
            MyPhysics.CastRay(from, to, Hits, 0);
            double least = -1.0;
            foreach (MyPhysics.HitInfo hit in Hits)
            {
                if (hit.HkHitInfo.GetHitEntity() is MyCharacter)
                    continue;
                double at = Vector3D.Distance(from, hit.Position);
                if (least < 0.0 || at < least)
                    least = at;
            }
            Hits.Clear();
            return least;
        }

        private static void OneRay(Vector3D head)
        {
            if (++_wait < EveryUpdates)
                return;
            _wait = 0;
            _pull = !_pull;
            if (_trailDue && (_pull || !_rays))
            {
                // The string drawn tight: can the crumb before the last be seen?
                _trailDue = false;
                if (_crumbs > 1 && Meets(head, Crumb[_crumbs - 2]) < 0.0)
                    _crumbs--;
                return;
            }
            if (!_rays)
                return;

            Vector3 up = WeatherState.Up, a = Vector3.CalculatePerpendicularVector(up), b = Vector3.Cross(up, a);
            Vector3D way = Way(_look, up, a, b);
            if (_rung == 0)
            {
                double met = Meets(head, head + way * LookFar);
                _lookOut = met < 0.0 ? LookFar : Math.Max(met - 0.4, 0.0);
                _rung = 1;
                return;
            }
            double at = Math.Min(Rungs[_rung - 1], _lookOut);
            bool open = Visor.OpenAt(head + way * at);
            if (open || at >= _lookOut || _rung >= Rungs.Length)
            {
                OpenAt[_look] = open ? (float)Math.Max(at, 0.5) : 0f;
                _rung = 0;
                _look = (_look + 1) % Looks;
                _looked = Math.Min(_looked + 1, Looks);
                return;
            }
            _rung++;
        }

        // What the two say. False before there is anything to go by.
        private static bool RaysSay(Vector3D head, out Place place)
        {
            place = default(Place);
            place.Way = RainNearSearch.Far;
            if (_crumbs == 0 && _looked < Looks)
                return false;

            Vector3 up = WeatherState.Up, a = Vector3.CalculatePerpendicularVector(up), b = Vector3.Cross(up, a), way = Vector3.Zero;
            float looks = 0f, kept = 0f, weights = 0f;
            if (_looked >= Looks)
            {
                for (int i = 0; i < Looks; i++)
                {
                    if (OpenAt[i] <= 0f)
                        continue;
                    float weight = (1f + OpenAt[i] / RainNearSearch.Echo) / Looks;
                    looks += weight;
                    kept += weight * (float)Math.Exp(-OpenAt[i] / RainNearSearch.ClearFar);
                    way += (Vector3)Way(i, up, a, b) * weight;
                    place.Way = Math.Min(place.Way, OpenAt[i]);
                }
                weights = looks;
            }

            float in_ = 0f;
            if (_crumbs > 0)
            {
                Vector3D to = Crumb[_crumbs - 1] - head;
                float straight = (float)to.Length(), path = straight;
                for (int n = _crumbs - 1; n > 0; n--)
                    path += (float)Vector3D.Distance(Crumb[n], Crumb[n - 1]);
                in_ = TrailOpen(path, _crumbs - 1, out float clear);
                weights += in_;
                kept += in_ * clear;
                if (straight > 0.01f)
                    way += (Vector3)to * (in_ / straight);
                place.Way = Math.Min(place.Way, path);
            }
            _by = _looked >= Looks ? "by rays and the way in" : "by the way in";
            place.Open = Math.Min(Math.Max(looks, in_), 1f);
            place.Clear = weights > 0f ? kept / weights : 0f;
            place.Towards = weights > 0f ? way / weights : Vector3.Zero;
            return true;
        }

        /// <summary>How open it is so many metres in from a mouth, round so many corners.</summary>
        internal static float TrailOpen(float path, int corners, out float clear)
        {
            corners = Math.Min(corners, 9);
            clear = (float)(Math.Exp(-path / RainNearSearch.ClearFar) * Math.Pow(RainNearSearch.CornerClear, corners));
            return Math.Min(Mouth / (MathHelper.TwoPi * path * path + Mouth) * (1f + path / RainNearSearch.Echo), 1f) * (float)Math.Pow(RainNearSearch.Corner, corners);
        }
    }
}
