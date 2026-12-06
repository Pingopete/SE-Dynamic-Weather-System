using System;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Checks of the sealed-room logic that need no game: run by tools/check.ps1.
    /// </summary>
    internal static class SelfTest
    {
        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            bool ok = true;

            ok &= Check(sb, "closed box: inside and walls sealed, outside open", ClosedBox());
            ok &= Check(sb, "box with one wall block missing: nothing inside stays sealed", OpenBox());
            ok &= Check(sb, "sliced flood gives the same map as an unsliced one", SlicedMatchesWhole());
            ok &= Check(sb, "position-to-cell rows land on the right cell", RowsHitRightCell());
            ok &= Check(sb, "build-up: the side facing the flow fills, then drains after turning away", TurningObject());
            ok &= Check(sb, "build-up: still air fills only the top; wind adds the windward side", FlowDirections());
            ok &= Check(sb, "object table is written where the shader reads it", TableLayout());

            report = sb.ToString();
            return ok;
        }

        private static bool Check(StringBuilder sb, string name, string failure)
        {
            sb.AppendLine("  " + (failure == null ? "ok     " : "FAILED ") + name + (failure == null ? "" : ": " + failure));
            return failure == null;
        }

        // A 5x5x5 shell of solid blocks (cells 2..6) around a 3x3x3 room, in an 11x11x11 box whose low corner is at -1.
        private static readonly Vector3I BoxMin = new Vector3I(-1, -1, -1);
        private static readonly Vector3I BoxDims = new Vector3I(11, 11, 11);

        private static bool IsShell(Vector3I c, Vector3I? hole)
        {
            if (hole.HasValue && c == hole.Value)
                return false;

            bool inOuter = c.X >= 2 && c.X <= 6 && c.Y >= 2 && c.Y <= 6 && c.Z >= 2 && c.Z <= 6;
            bool inInner = c.X >= 3 && c.X <= 5 && c.Y >= 3 && c.Y <= 5 && c.Z >= 3 && c.Z <= 5;
            return inOuter && !inInner;
        }

        private static byte[] Flood(Vector3I? hole, long budget, out int sealedCells)
        {
            var flood = new ShelterFlood();
            flood.Begin(BoxMin, BoxDims);
            Func<Vector3I, Vector3I, bool> blocked = (a, b) => IsShell(a, hole) || IsShell(b, hole);

            int guard = 0;
            while (!flood.Step(blocked, budget))
            {
                if (++guard > 1000000)
                    throw new InvalidOperationException("flood did not finish");
            }

            return flood.BuildResult(out sealedCells);
        }

        private static byte At(byte[] data, Vector3I cell)
        {
            Vector3I t = cell - BoxMin;
            return data[t.X + BoxDims.X * (t.Y + BoxDims.Y * t.Z)];
        }

        private static string ClosedBox()
        {
            byte[] data = Flood(null, 0, out int sealedCells);
            if (sealedCells != 125)
                return "expected 125 sealed cells (shell + room), got " + sealedCells;
            if (At(data, new Vector3I(4, 4, 4)) != ShelterFlood.Sealed)
                return "room centre is not sealed";
            if (At(data, new Vector3I(2, 4, 4)) != ShelterFlood.Sealed)
                return "wall cell is not sealed";
            if (At(data, new Vector3I(1, 4, 4)) != 0 || At(data, new Vector3I(8, 8, 8)) != 0)
                return "an outside cell is sealed";
            return null;
        }

        private static string OpenBox()
        {
            byte[] data = Flood(new Vector3I(2, 4, 4), 0, out int sealedCells);
            // 98 shell cells minus the missing one; the 27 room cells are now reachable.
            if (sealedCells != 97)
                return "expected 97 sealed cells, got " + sealedCells;
            if (At(data, new Vector3I(5, 5, 5)) != 0)
                return "room corner is still sealed";
            return null;
        }

        private static string SlicedMatchesWhole()
        {
            byte[] whole = Flood(null, 0, out _);
            byte[] sliced = Flood(null, 1, out _);
            for (int i = 0; i < whole.Length; i++)
            {
                if (whole[i] != sliced[i])
                    return "maps differ at index " + i;
            }

            return null;
        }

        // Side order in a record: +X, +Y, +Z, -X, -Y, -Z. Here +Z is the object's front and +Y its top.
        private static string TurningObject()
        {
            var record = new DepositRecord();
            var headOn = new Vector3(0, 0, -10);   // flow driving into the front (+Z side)
            var fromBehind = new Vector3(0, 0, 10);

            // 20 s facing the storm: build time 30 s, flow well above fall speed (capped at 3x), so the front is full.
            for (int i = 0; i < 200; i++)
                record.Integrate(headOn, 1f, 1.5f, 0.1f, 30f, 120f);

            if (record.Sides[2] < 0.99f)
                return "front did not fill (" + record.Sides[2] + ")";
            if (record.Sides[5] > 0.001f)
                return "back collected while facing away (" + record.Sides[5] + ")";

            // Turn around for 60 s: the old front drains at the fade rate (half of 120 s), the back fills.
            for (int i = 0; i < 600; i++)
                record.Integrate(fromBehind, 1f, 1.5f, 0.1f, 30f, 120f);

            if (Math.Abs(record.Sides[2] - 0.5f) > 0.02f)
                return "old front should be half faded, is " + record.Sides[2];
            if (record.Sides[5] < 0.99f)
                return "new windward side did not fill (" + record.Sides[5] + ")";
            return null;
        }

        private static string FlowDirections()
        {
            // Still air: straight down at fall speed fills the top in exactly the build time (less the fade).
            var calm = new DepositRecord();
            for (int i = 0; i < 100; i++)
                calm.Integrate(new Vector3(0, -1.5f, 0), 1f, 1.5f, 0.1f, 30f, 1e9f);

            if (Math.Abs(calm.Sides[1] - 10f / 30f) > 0.01f)
                return "top after 10 s of a 30 s build should be 0.33, is " + calm.Sides[1];
            if (calm.Sides[0] > 0f || calm.Sides[2] > 0f || calm.Sides[3] > 0f || calm.Sides[5] > 0f || calm.Sides[4] > 0f)
                return "a side or the underside collected in still air";

            // Wind towards +X at 6 m/s: the -X side faces into it and fills faster than the top; the +X side gets nothing.
            var windy = new DepositRecord();
            for (int i = 0; i < 50; i++)
                windy.Integrate(new Vector3(6f, -1.5f, 0), 1f, 1.5f, 0.1f, 30f, 1e9f);

            if (!(windy.Sides[3] > windy.Sides[1] && windy.Sides[1] > 0f))
                return "windward side should lead the top (windward " + windy.Sides[3] + ", top " + windy.Sides[1] + ")";
            if (windy.Sides[0] > 0f)
                return "lee side collected";

            // No storm: nothing arrives whatever the flow.
            var dry = new DepositRecord();
            dry.Integrate(new Vector3(6f, -1.5f, 0), 0f, 1.5f, 5f, 30f, 120f);
            return dry.Max > 0f ? "collected with intensity 0" : null;
        }

        // Byte offsets below are the ones tools/check.ps1 reads back from the compiled shader (cbuffer WS_Extra).
        private static unsafe string TableLayout()
        {
            var frame = new Scene.Frame { Count = 2, MaxDepth = 0.75f };
            frame.GroundRow1 = new Vector3(0, 1, 0);
            frame.GPY = 0.4f;
            frame.GNX = 0.2f;

            frame.Entries[1].WorldInv = MatrixD.Identity;
            frame.Entries[1].Scale = new Vector3D(0.4);
            frame.Entries[1].Offset = new Vector3D(3.5, 4.5, 5.5);
            frame.Entries[1].Size = new Vector3(10, 20, 30);
            frame.Entries[1].AtlasX = 64f;
            frame.Entries[1].PZ = 0.9f;
            frame.Entries[1].NY = 0.1f;
            frame.Entries[0].WorldInv = MatrixD.Identity;
            frame.Entries[0].Scale = Vector3D.One;
            frame.Entries[0].Size = Vector3.One;
            frame.Entries[0].AtlasX = -1f;

            float* f = stackalloc float[ShelterFeed.FloatCount];     // (the whole of what Fill writes: a fixed 604 here was overrun when the layout grew)
            frame.GroundFlow = new Vector3(6, -1.5f, 0);
            frame.Entries[1].Flow = new Vector3(-40, -1.5f, 2);
            frame.PlanetCentre = new Vector3D(10, 60000, 0);
            frame.PlanetRadius = 61000f;
            float keepSize = WeatherState.RainDropSize, keepBend = WeatherState.RainBend;
            WeatherState.RainDropSize = 1.5f;
            WeatherState.RainBend = 0.25f;
            frame.GroundMoved = new Vector3(1, 2, 3);
            frame.GroundPath = 5f;
            frame.GroundRate = new Vector3(0, -2, 0);
            frame.Entries[1].Moved = new Vector3(4, 0, 0);
            frame.Entries[1].Path = 1f;
            frame.Entries[1].Rate = new Vector3(2, 0, 0);
            frame.Entries[1].MovedM = new Vector3(0, 7, 0);
            frame.Entries[1].RateM = new Vector3(0, 0, 4);
            frame.GroundMovedS = new Vector3(9, 0, 0);
            frame.Supply = 100f;
            frame.SupplyRate = 1.3f;
            ShelterFeed.Fill(f, frame, new Vector3D(10, 0, 0), true, 0.5f);
            WeatherState.RainDropSize = keepSize;
            WeatherState.RainBend = keepBend;

            if (f[260] != 1.5f || f[262] != 0.25f || f[263] < 1f) return "rain drop settings (ws_rain, byte 1040)";
            if (f[264] != WeatherState.FallSpeedNow || f[266] != WeatherState.AirScale || f[267] != 1f) return "air (ws_air, byte 1056)";
            if (f[268] != 1f || f[269] != 1f || f[271] != 6f || f[273] != -2f || f[275] != 1f) return "drop travel on the ground, carried on half a second (ws_motionGround, byte 1072)";
            if (f[284] != 5f || f[287] != 2f || f[288] != 2f || f[291] != 1f) return "drop travel for entry 1 (ws_motion, byte 1104; entry 1 at byte 1136)";
            if (f[340 + 8 + 8 + 1] != 7f || f[340 + 8 + 8 + 2] != 2f || f[340 + 8 + 8 + 6] != 4f || f[340 + 8 + 8 + 7] != 1f) return "medium drops for entry 1 (ws_motionM, byte 1392; entry 1 at byte 1424)";
            if (f[412] != 9f || f[412 + 7] != 1f) return "small drops on the ground (ws_motionSGround, byte 1648)";
            if (Math.Abs(f[484] - 100.65f) > 1e-3f || f[485] != WeatherState.StormHere || f[486] != WeatherState.RainMist || f[487] != WeatherState.RainFilm) return "storm clock and settings (ws_storm, byte 1936)";
            if (f[491] != -1f || f[496] != DropSim.Period || f[497] != DropSim.Reach) return "rain drop simulation placement (ws_sim, byte 1952; ws_simInfo, byte 1984)";
            if (f[2] != 2f || f[3] != 1f) return "entry count / fed flag (ws_tune.zw, byte 8)";
            if (f[7] != 0.75f) return "deepest build-up (ws_misc.w, byte 28)";
            if (f[13] != 1f) return "ground up row (ws_groundRow1.y, byte 52)";
            if (f[21] != 0.4f || f[24] != 0.2f) return "ground build-up (ws_groundPos.y byte 84, ws_groundNeg.x byte 96)";

            if (f[221] != 60000f || f[223] != 61000f) return "planet (ws_planet, byte 880)";
            if (f[224] != 6f || f[225] != -1.5f) return "ground flow (ws_flowGround, byte 896)";
            if (f[232] != -40f || f[234] != 2f || f[228] != 0f) return "entry flows (ws_entryFlow, byte 912; entry 1 at byte 928)";

            // Entries start at byte 112 and are 96 bytes each.
            float* first = f + 28;
            if (first[15] != -1f) return "entry 0 has no map (box.w, byte 172)";

            float* second = f + 28 + 24;
            if (second[0] != 0.4f || Math.Abs(second[3] - (10 * 0.4f + 3.5f)) > 1e-4f) return "entry 1 row 0 (byte 208)";
            if (second[12] != 10f || second[14] != 30f || second[15] != 64f) return "entry 1 box (byte 256)";
            if (second[18] != 0.9f || second[21] != 0.1f) return "entry 1 build-up (bytes 272, 288)";
            return null;
        }

        private static string RowsHitRightCell()
        {
            // A tilted grid a long way from the world origin, as on a planet.
            MatrixD world = MatrixD.CreateFromYawPitchRoll(0.7, 0.3, -0.2);
            world.Translation = new Vector3D(1034567.25, -58211.5, 402233.75);
            MatrixD worldInv = MatrixD.Invert(world);

            const float gridSize = 2.5f;
            var min = new Vector3I(-12, -4, -30);
            var camera = new Vector3D(1034580.0, -58200.0, 402240.0);

            var cells = new[] { new Vector3I(0, 0, 0), new Vector3I(5, -3, 12), new Vector3I(-11, 7, -29), new Vector3I(40, 20, 3) };
            var inside = new[] { new Vector3D(0.3, -0.4, 0.45), new Vector3D(-0.49, 0.49, 0.0), new Vector3D(0.1, 0.1, -0.3) };

            ShelterMath.BuildRows(ref worldInv, camera, new Vector3D(1.0 / gridSize),
                new Vector3D(0.5 - min.X, 0.5 - min.Y, 0.5 - min.Z), out Vector4 r0, out Vector4 r1, out Vector4 r2);

            foreach (Vector3I cell in cells)
            {
                foreach (Vector3D offset in inside)
                {
                    Vector3D local = (new Vector3D(cell.X, cell.Y, cell.Z) + offset) * gridSize;
                    Vector3D worldPoint = Vector3D.Transform(local, world);
                    Vector3 cameraRelative = (Vector3)(worldPoint - camera);

                    Vector3 texel = ShelterMath.Apply(r0, r1, r2, cameraRelative);
                    var got = new Vector3I((int)Math.Floor(texel.X), (int)Math.Floor(texel.Y), (int)Math.Floor(texel.Z));
                    Vector3I expected = cell - min;
                    if (got != expected)
                        return "cell " + cell + " mapped to texel " + got + ", expected " + expected;
                }
            }

            return null;
        }
    }
}
