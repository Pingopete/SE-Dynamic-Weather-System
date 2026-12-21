using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Where what a fall has left lies (Shaders\FallLeft.hlsl): the share of the wet that one place of a floor, a wall or the ground has. Asked under a canopy on
    // posts with the wind on it, under a ship that stands and one that goes by, on walls turned from the rain, and on the made-up country with its cave and its arch.
    internal static unsafe partial class ShelterCheck
    {
        // (x: the share. y: whether the blocks of the thing it is on are known. The place's w says whether it is the ground.)
        private const string LeftQuestion = @"
StructuredBuffer<float4> ShadowAsk : register(t70);
RWStructuredBuffer<float4> ShadowSays : register(u0);
[numthreads(64, 1, 1)]
void CSShadowCheck(uint3 id : SV_DispatchThreadID)
{
    float4 place = ShadowAsk[id.x * 2];
    bool knows;
    float left = FallLeft(place.xyz, ShadowAsk[id.x * 2 + 1].xyz, place.w > 0.5, knows);
    ShadowSays[id.x] = float4(left, knows ? 1.0 : 0.0, 0.0, 0.0);
}
";

        private static string LeftText => ShaderText.Get("FallLeft.hlsl") + LeftQuestion;

        private static Vector4[] AskLeft(Device device, FallShadow.State state, Vector3[] places, Vector3[] normals, bool ground)
        {
            int count = (places.Length + 63) / 64 * 64;
            var ask = new Vector4[count * 2];
            for (int n = 0; n < count; n++)
            {
                ask[2 * n] = new Vector4(places[n % places.Length], ground ? 1f : 0f);
                ask[2 * n + 1] = new Vector4(normals[n % normals.Length], 0f);
            }

            return Put(device, state, ask, 1, out _, LeftText);
        }

        private static void Left(bool hardware)
        {
            Say("What the rain has left, by where it landed (FallLeft.hlsl):");
            Vector3D camera = BlocksCamera;
            var falls = new Vector3(4f, -8f, 0f);           // (the mean of a fresh wind: half a metre along for each metre down)
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                // A deck of 24 by 24 blocks with a canopy of 8 by 8 on four posts over its middle, three blocks clear; and a small ship lying beside it on the deck's own level, on nothing.
                Made deck = New("deck", camera + new Vector3D(0, -6, 0), Vector3.Zero, 2.5, new Vector3I(24, 8, 24), Vector3.Zero);
                deck.Fill(new Vector3I(0, 0, 0), new Vector3I(23, 0, 23));
                deck.Fill(new Vector3I(8, 4, 8), new Vector3I(15, 4, 15));
                foreach (Vector2I post in new[] { new Vector2I(8, 8), new Vector2I(15, 8), new Vector2I(8, 15), new Vector2I(15, 15) })
                    deck.Fill(new Vector3I(post.X, 1, post.Y), new Vector3I(post.X, 3, post.Y));
                deck.Fill(new Vector3I(2, 1, 4), new Vector3I(2, 3, 19));        // a wall standing free, across the wind
                var blocks = new FallShadow.Blocks { Cells = deck.Cells, X = 24, Y = 8, Z = 24 };
                FallShadow.State state = StateOf(new[] { deck }, blocks, camera, falls);
                var paths = new RainPaths(deck.Dims);
                paths.Step(blocks, 0, long.MaxValue);
                state.Grids[0].Paths = paths.Ready;

                // Along the middle of the deck from upwind to downwind, at the level of its top: the deck's own cell x is (metres + 30) / 2.5.
                const int count = 512;
                var line = new Vector3[count];
                var up = new[] { Vector3.Up };
                double floor = -6.0 + 1.25, under = floor + 3 * 2.5;          // (cell 0 is centred on its place: its top is half a cell over it; and the underside of the canopy)
                for (int n = 0; n < count; n++)
                    line[n] = new Vector3(-20f + 40f * n / (count - 1), (float)floor, 1.25f);
                Vector4[] says = AskLeft(device, state, line, up, false);

                // (The canopy goes from x = -11.25 to 8.75. The rain comes from the west, a half along for each down: the dry place begins 3.75 m in from the west edge, and ends by the height of the roof's top, 5 m past the east one.)
                double west = -11.25 + (under - floor) * 0.5, east = 8.75 + (under + 2.5 - floor) * 0.5;
                double wet = 0.0, dry = 0.0, jump = 0.0, half = double.NaN, halfEast = double.NaN, first = double.NaN, last = double.NaN;
                int wets = 0, dries = 0;
                for (int n = 0; n < count; n++)
                {
                    double x = line[n].X, got = says[n].X;
                    if (x > -14.0 && x < west - 2.1 || x > east + 2.7) { wet += got; wets++; }
                    if (x > west + 2.1 && x < east - 2.7) { dry += got; dries++; }
                    if (n == 0)
                        continue;
                    jump = Math.Max(jump, Math.Abs(got - says[n - 1].X));
                    if (double.IsNaN(half) && x > -14.0 && got < 0.5) half = x;
                    if (x > 0.0 && double.IsNaN(halfEast) && got > 0.5) halfEast = x;
                    if (x > -14.0 && double.IsNaN(first) && got < 0.98) first = x;
                    if (x < 0.0 && got > 0.02) last = x;
                }

                Judge(says[0].Y > 0.5 && wet / wets > 0.999 && dry / dries < 0.001, "a deck under a canopy of 20 m, 7.5 m over it, in a wind: " + N(100.0 * wet / wets) + "% of the wet lies beside it and " + N(100.0 * dry / dries) + "% under it");
                Judge(Math.Abs(half - west) < 0.5 && Math.Abs(halfEast - east) < 0.8, "it is wet " + N(half + 11.25) + " m in from the windward edge (the mean way says " + N(west + 11.25) + "), and dry " + N(halfEast - 8.75) + " m out past the lee one (" + N(east - 8.75) + ")");
                Judge(last - first > 0.8 && last - first < 4.0 && jump < 0.35, "its edge is " + N(last - first) + " m wide, and no step in it is more than " + N(100.0 * jump, "0") + "%");

                // The free wall, both its faces, half way up, and the underside of the canopy: only what stands over a face keeps the wet off it.
                Vector3 wallWest = new Vector3(-26.25f, (float)(floor + 4.0), 1.25f), wallEast = wallWest + new Vector3(2.5f, 0f, 0f);
                var faces = new[] { wallWest, wallEast, new Vector3(-11.25f, (float)under + 1.2f, 1.25f), new Vector3(8.75f, (float)under + 1.2f, 1.25f), new Vector3(0f, (float)under + 2.5f, 1.25f), new Vector3(-8.75f, (float)floor + 1f, -10f + 1.25f), new Vector3(8.75f - 2.5f, (float)floor + 3f, -10f) };
                var ways = new[] { Vector3.Left, Vector3.Right, Vector3.Left, Vector3.Right, Vector3.Up, Vector3.Right, Vector3.Left };
                says = AskLeft(device, state, faces, ways, false);
                Judge(says[0].X > 0.98 && says[1].X > 0.98 && says[2].X > 0.98 && says[3].X > 0.98 && says[4].X > 0.98, "walls in the open have their whole share, to windward " + N(says[0].X) + " and to leeward " + N(says[1].X) + ", so have the sides of the canopy (" + N(says[2].X) + ", " + N(says[3].X) + ") and its top (" + N(says[4].X) + ")");
                Judge(says[5].X < 0.02, "the side of a post that looks in under the canopy has " + N(says[5].X));

                // The ground under the deck: dry while the deck stands; wet under a thing that goes by; and wet under one just come to rest, less and less.
                var ground = new[] { new Vector3(0f, (float)floor - 6f, 0f), new Vector3(60f, (float)floor - 6f, 0f) };
                float stands = AskLeft(device, state, ground, up, true)[0].X, beside = AskLeft(device, state, ground, up, true)[1].X;
                state.Grids[0].Stands = 0f;
                float goes = AskLeft(device, state, ground, up, true)[0].X, deckGoes = AskLeft(device, state, new[] { new Vector3(0f, (float)floor, 1.25f) }, up, false)[0].X;
                state.Grids[0].Stands = 0.5f;
                float between = AskLeft(device, state, ground, up, true)[0].X;
                Judge(stands < 0.001f && beside > 0.999f && goes > 0.999f && Math.Abs(between - 0.5f) < 0.01f && deckGoes < 0.001f, "the ground under a ship that stands has " + N(stands) + " of the wet and beside it " + N(beside) + "; under one that goes by " + N(goes)
                    + ", half way between " + N(between) + "; and what stands over the ship's own deck keeps it dry under way too (" + N(deckGoes) + ")");

                // A thing whose blocks are not known is left as it is.
                says = AskLeft(device, state, new[] { new Vector3(0f, 80f, 0f) }, up, false);
                Judge(says[0].X == 1f && says[0].Y == 0f, "of a thing whose blocks are not known nothing is said");
                var none = new FallShadow.State { Camera = camera, CameraThen = camera, Keeps = 1f };
                for (int way = 0; way < FallShadow.Ways; way++)
                    none.Goes[way] = falls;
                says = AskLeft(device, none, new[] { Vector3.Zero }, up, true);
                Judge(says[0].X == 1f, "and with nothing handed over all the ground is wet");

                Standing_();
                LeftCountry(device);
            }
        }

        // How long a grid has stood where it is.
        private static void Standing_()
        {
            var state = new FallShadow.State { Count = 1 };
            MatrixD world = MatrixD.CreateFromYawPitchRoll(0.3, 0.1, 0.2);
            world.Translation = new Vector3D(1e6, 2e6, -5e5);
            state.Grids[0] = new FallShadow.Grid { Id = 771177, WorldInv = MatrixD.Invert(world), Size = 2.5, Dims = new Vector3I(4, 4, 4) };
            FallShadow.Stand(state, 0.016f, true);
            float met = state.Grids[0].Stands;
            state.Grids[0].Velocity = new Vector3(0f, 0f, 12f);
            for (int n = 0; n < 240; n++)
                FallShadow.Stand(state, 1f / 60f, true);
            float off = state.Grids[0].Stands;
            Vector3 slowly = state.Grids[0].Slowly;
            state.Grids[0].Velocity = Vector3.Zero;
            for (int n = 0; n < 45 * 60; n++)
                FallShadow.Stand(state, 1f / 60f, true);
            float rests = state.Grids[0].Stands;
            for (int n = 0; n < 60 * 60; n++)
                FallShadow.Stand(state, 1f / 60f, false);
            float long_ = state.Grids[0].Stands;
            state.Grids[0].WorldInv = MatrixD.Invert(MatrixD.CreateFromAxisAngle(Vector3D.Up, 0.05) * world);
            FallShadow.Stand(state, 1f, false);
            float turned = state.Grids[0].Stands;
            Judge(met == 1f && off == 0f && Math.Abs(rests - 0.5f) < 0.02f && long_ == 1f && turned < 0.7f && slowly.Z > 0.5f && slowly.Z < 2f, "a grid met standing counts in full, four seconds after it left not at all, three quarters of a minute after it came down " + N(rests) + ", and in full after a minute and a half; its slow mean after four seconds under way at 12 m/s is " + N(slowly.Z) + " m/s");
        }

        // On the made-up country of Country: flat ground under the arch of rock and in the cave is dry, the lee of the hill is not.
        private static void LeftCountry(Device device)
        {
            var middle = new Vector3D(-402134.5, 61200.25, 190877.75);
            Vector3 up = Vector3.Normalize(new Vector3(0.3f, 0.8f, -0.2f)), east = Vector3.Normalize(Vector3.Cross(up, new Vector3(0.3f, 0.2f, 0.9f))), north = Vector3.Cross(up, east);
            MatrixD into = MatrixD.Invert(MatrixD.CreateFromYawPitchRoll(0.7, 0.2, 1.1));
            into.Translation = new Vector3D(2048) - Vector3D.TransformNormal(middle, into);
            var planet = new MadeUp(Hills, into, Vector3I.Zero, new Vector3I(4096), middle, east, north, up);
            var camera = middle + (Vector3D)(east * 70f + up * 8f);
            var state = new FallShadow.State { Camera = camera, CameraThen = camera, Keeps = 1f };
            var lean = new Vector2(0.9f, 0f);
            for (int way = 0; way < FallShadow.Ways; way++)
            {
                Vector2 its = way == FallShadow.Straight ? Vector2.Zero : lean;
                state.Goes[way] = (east * its.X + north * its.Y - up) * 8f;
                for (int m = 0; m < 2; m++)
                {
                    if (way == FallShadow.Lasting)
                    {
                        state.Grounds[way * 2 + m] = state.Grounds[m];
                        continue;
                    }

                    RainTopsMaker.Scale scale = m == 0 ? RainTopsMaker.Fine : RainTopsMaker.Coarse;
                    var maker = new RainTopsMaker();
                    var high = new float[RainTops.Side * RainTops.Side];
                    for (int goes = 0; goes < 5000 && !maker.Make(scale, new RainGround[] { planet }, camera, east, north, up, its, -RainTops.Side / 2, -RainTops.Side / 2, 0f, 0.005, high); goes++) { }
                    state.Grounds[way * 2 + m] = new FallShadow.Ground { High = high, Place = scale.Place, At = camera, East = east, North = north, Up = up, Lean = its, FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
                }
            }

            // The ground itself along a line east through the middle of the arch, and one over the hill.
            string told = "";
            double arch = 0.0, open = 0.0, lee = 0.0, jump = 0.0;
            int arches = 0, opens = 0, lees = 0;
            foreach (double o in new[] { 0.0, 60.0 })
            {
                var places = new Vector3[1024];
                var normals = new Vector3[1024];
                var at = new Vector2D[1024];
                for (int n = 0; n < 1024; n++)
                {
                    double e = -260.0 + 600.0 * n / 1023.0, u = o < 1.0 ? 24.0 : 70.0;
                    while (Hills(e, o, u) < 0.0)
                        u -= 0.05;
                    const double d = 0.2;
                    Vector3D slope = -Vector3D.Normalize(new Vector3D(Hills(e + d, o, u) - Hills(e - d, o, u), Hills(e, o + d, u) - Hills(e, o - d, u), Hills(e, o, u + d) - Hills(e, o, u - d)));
                    normals[n] = east * (float)slope.X + north * (float)slope.Y + up * (float)slope.Z;
                    places[n] = east * (float)(e - 70.0) + north * (float)o + up * (float)(u - 8.0);
                    at[n] = new Vector2D(e, u);
                }

                Vector4[] says = AskLeft(device, state, places, normals, true);
                for (int n = 0; n < 1024; n++)
                {
                    double e = at[n].X, got = says[n].X;
                    if (n > 0 && Math.Abs(at[n].Y - at[n - 1].Y) < 0.5 && Math.Abs(got - says[n - 1].X) > jump)
                    {
                        jump = Math.Abs(got - says[n - 1].X);
                        told = " (at " + N(e) + " east, " + N(o) + " north, " + N(at[n].Y) + " up; before it " + N(at[n - 1].Y) + ", facing up by " + N(Vector3.Dot(normals[n], up)) + " and " + N(Vector3.Dot(normals[n - 1], up)) + ")";
                    }

                    if (o < 1.0)
                    {
                        // (The arch is from 60 to 140 east, 25 to 40 up; its shade leans to the lee, 0.9 for each metre down.)
                        if (e > 92.0 && e < 152.0) { arch += got; arches++; }
                        if (e > 5.0 && e < 45.0 || e > 190.0 && e < 250.0) { open += got; opens++; }
                    }
                    else if (e > -105.0 && e < -76.0)
                    {
                        lee += got;
                        lees++;
                    }
                }
            }

            Judge(arch / arches < 0.02 && open / opens > 0.97, "flat ground under an arch of rock has " + N(arch / arches) + " of the wet, beside it " + N(open / opens));
            Judge(lee / lees > 0.4, "the steep lee of a hill, with nothing over it but the way the wind blows, " + N(lee / lees));
            Judge(jump < 0.6, "between one place and the next, a little over half a metre, it changes by no more than " + N(jump) + told);
        }
    }
}
