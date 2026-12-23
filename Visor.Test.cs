using System;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    // The visor drawn without the game, by its own way of drawing (OverlayCheck.Drops.cs). Nothing in the game calls this.
    internal static unsafe partial class Visor
    {
        /// <summary>The visor in the rain for so many seconds from a dry start, seen by this camera; then it stands ready for DrawOver.</summary>
        internal static void RainFor(Device device, Matrix view, Matrix projection, float seconds, float level, float frost)
        {
            _view = () => view;
            _projection = () => projection;
            _wanted = _shown = true;
            _running = false;
            _open = 1f;
            _exposure = 1f;
            _fog = _ice = 0f;
            _velocity = Vector3.Zero;
            _easedAir = Vector3.TransformNormal(WeatherState.Air * WeatherState.AirScale, view);
            _easedFall = Vector3.TransformNormal(WeatherState.Air - WeatherState.Up * Math.Max(WeatherState.FallSpeedNow, 0.5f), view);
            for (int n = 0; n < GrimeAt.Length; n++)
                GrimeAt[n] = 0.6f;
            _grimeChanged = true;
            _grimeStill = 0;
            for (int n = 0; n < (int)(seconds * 60f); n++)
                Step(device, 1f / 60f, level, frost);
        }

        /// <summary>Draws the visor over a picture of the world, as at the end of a frame.</summary>
        internal static void DrawOver(Device device, ShaderResourceView world)
        {
            if (_view == null)
                return;
            ShelterFeed.PretendScene(device, world);
            try
            {
                _draw = _skyEarly = _serialTried = true;
                WorldFinished();
            }
            finally { ShelterFeed.PretendScene(null, null); }
        }

        internal static void TestOver()
        {
            _view = _projection = null;
            _wanted = _shown = _draw = _serialTried = false;
            Release();
        }
    }
}
