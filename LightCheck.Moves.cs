using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    // The check of the light from all round while things move (tools\light-check.ps1 -What moves): a camera that goes along while the lattices are first asked.
    internal static partial class LightCheck
    {
        private static void Moves(Device device)
        {
            Build();
            Light(0);
            SendSky(device);
            LightLattice.Release();
            _ground = null;
            Vector3D camera = Base.At(48, 10, 90);

            // The camera goes along at half a metre a frame for a second while everything is asked for the first time (the land's lattices are clipped at
            // every step), then stands. Every lattice must be begun when all is worked out.
            for (int n = 0; n < 60; n++)
            {
                LightLattice.Run(device, Tell(camera + new Vector3D(0.5 * n, 0.0, 0.0)));
                device.ImmediateContext.Flush();
            }

            int frames = Settle(device, camera + new Vector3D(30.0, 0.0, 0.0));
            string left = LightLattice.Unbegun();
            _say("== a camera going along at 30 m/s while the lattices are first asked, then standing: " + (left.Length == 0 ? "all begun" : "NOT BEGUN: " + left) + " after " + (60 + frames) + " frames");
            if (left.Length != 0)
                _failed = true;
        }
    }
}
