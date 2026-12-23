using System;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    // The light from all round, by lattices: how often the sky of the moment is laid on what the points know (the PERFORMANCE page's "Bounce light updates").
    //
    // At the first step that is every frame. At the others it is every second, fourth or eighth, and the last light is read on between: it lies in the grids' own
    // axes, so it goes along with them and with the camera. (The sky it is made from is itself drawn one frame in four.) What must not wait does not: lightning, a
    // sun or a sky that has changed by more than a little, a grid that has turned, other grids. And a lattice whose points lie elsewhere than when it was last lit, or some of
    // whose points have only now been said to be known, is lit in the same frame, by the sky that the others were lit by: or a place would show the light of another for a moment.
    internal static partial class LightLattice
    {
        private static int _sinceSky;                   // frames since the sky was last taken
        private static int _flashLeft;                  // frames yet for which it is taken every frame, for lightning
        private static readonly Vector4[] WasDiscs = new Vector4[LightDiscs.Most * 2];
        private static int _wasDiscs;
        private static Vector3 _wasAround, _wasBeam, _wasSun, _wasUp, _wasGround;
        private static float _wasBright, _wasDepth;
        private static Vector2 _bounce;                 // "Bounce light" and "Bounce colour" as they are laid on what the points know, each less 1
        private static ShaderResourceView _wasSky;
        private static readonly long[] WasGrid = new long[Grids];
        private static readonly MatrixD[] WasTurn = new MatrixD[Grids];

        /// <summary>For the check: how often the sky was taken since everything was let go, and how many lattices were lit between.</summary>
        internal static int SkyTaken, LitBetween;

        // Whether the sky is to be taken in this frame.
        private static bool SkyDue(Told told)
        {
            int every = (int)PerfPage.Value(PerfPage.Bounce);
            _sinceSky++;
            var bounce = new Vector2(told.Bounce - 1f, told.BounceColour - 1f);
            bool moved = bounce != _bounce;
            _bounce = bounce;
            // (Lightning, and a few frames past its end: the picture of the sky it lit is drawn one frame in four, and the last of the flash must not stay on in rooms.)
            _flashLeft = Lightning.Active ? 6 : Math.Max(_flashLeft - 1, 0);
            if (every <= 1 || _sinceSky >= every || _sinceSky < 1 || _flashLeft > 0 || moved || SkyChanged(told))
                return true;
            return false;
        }

        private static bool SkyChanged(Told told)
        {
            if (!ReferenceEquals(told.Sky, _wasSky) || told.DiscCount != _wasDiscs || Off(told.Around, _wasAround) || Off(told.Beam, _wasBeam) || Off(told.Ground, _wasGround)
                || Vector3.Dot(told.Sun, _wasSun) < 0.99999f || Vector3.Dot(told.Up, _wasUp) < 0.9999f || Math.Abs(told.SkyBright - _wasBright) > 0.02f * _wasBright || Math.Abs(told.ShadeDepth - _wasDepth) > 0.01f)
                return true;
            for (int n = 0; n < told.DiscCount * 2; n += 2)
                if ((told.Discs[n] - WasDiscs[n]).LengthSquared() > 1e-5f || Off(new Vector3(told.Discs[n + 1].X, told.Discs[n + 1].Y, told.Discs[n + 1].Z), new Vector3(WasDiscs[n + 1].X, WasDiscs[n + 1].Y, WasDiscs[n + 1].Z)))
                    return true;
            for (int n = 0; n < Grids; n++)
            {
                if ((Now[n]?.Id ?? 0) != WasGrid[n])
                    return true;
                if (Now[n] == null)
                    continue;
                // (Half a degree.)
                MatrixD turn = InvOf(told, n), was = WasTurn[n];
                if (Math.Abs(turn.M11 - was.M11) + Math.Abs(turn.M12 - was.M12) + Math.Abs(turn.M13 - was.M13) + Math.Abs(turn.M31 - was.M31) + Math.Abs(turn.M32 - was.M32) + Math.Abs(turn.M33 - was.M33) > 0.01)
                    return true;
            }

            return false;
        }

        // Lights that differ by more than a thirtieth of the greater.
        private static bool Off(Vector3 a, Vector3 b)
        {
            float most = Math.Max(Math.Max(a.AbsMax(), b.AbsMax()), 1e-9f);
            return (a - b).AbsMax() > most / 30f;
        }

        private static void NoteSky(Told told)
        {
            _sinceSky = 0;
            SkyTaken++;
            _wasSky = told.Sky;
            _wasDiscs = told.DiscCount;
            Array.Copy(told.Discs, WasDiscs, told.DiscCount * 2);
            _wasAround = told.Around;
            _wasBeam = told.Beam;
            _wasGround = told.Ground;
            _wasSun = told.Sun;
            _wasUp = told.Up;
            _wasBright = told.SkyBright;
            _wasDepth = told.ShadeDepth;
            for (int n = 0; n < Grids; n++)
            {
                WasGrid[n] = Now[n]?.Id ?? 0;
                if (Now[n] != null)
                    WasTurn[n] = InvOf(told, n);
            }
        }

        // The shadow of cloud on what is in view is taken a little at a time (LL_PART 1, LLSunComes): told how many frames have gone, it takes as much as it would have.
        private static void TellSince()
        {
            // (And how strong bounce light is.)
            var job = new Job { LagX = _bounce.X, LagY = _bounce.Y, LagW = _sinceSky <= 1 ? 0f : _sinceSky };
            _context.UpdateSubresource(ref job, _run);
        }

        private static void ForgetSky()
        {
            _sinceSky = -1;
            _wasSky = null;
            SkyTaken = LitBetween = 0;
        }
    }
}
