using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The splashes on windows. Glass is not in the picture of how far off things are, so their places are chosen here, on the panes themselves: those the drops on glass go by
    // (PaneShadow.cs has which there are near the camera, and asks for each half metre of them, four times a second, whether the fall reaches it). A place is taken by chance
    // out of all the glass that the rain comes to from outside, by its area and by how squarely the rain meets it, and is let go again if the net says that none falls there. The card
    // lights it and puts it in the same ring as the others (CSSplashPanes): it lies on the outer face, and is seen from inside through the pane as from outside on it.
    //
    // With "Rain shadow on windows" off there is nobody who knows where rain lands on glass, and there are none.
    internal static unsafe partial class Splashes
    {
        private const int LandMost = 512;           // so many at the most on one frame
        private const float PaneNearest = 0.45f;    // metres: a canopy is close to the eye

        [StructLayout(LayoutKind.Sequential)]
        private struct Lands
        {
            public Vector3 Cell;                    // where, in the cells of its grid
            public uint Grid;                       // which of the grids of the rain's shelter
            public Vector3 Faces;                   // the way out of it that the rain comes from, along the grid's axes
            public float Chance;
        }

        // One face that the rain comes to, of one pane near by.
        private struct Face
        {
            public Vector3 A, B, C, Normal;         // metres of its own grid
            public Matrix ToNet;                    // from there to those of the net (if not the same)
            public bool Own;
            public int Grid;
            public float Upto;                      // the weight of all up to and with this one
            public float Most;                      // the most of them there can be to a square metre on it, by the nearest place of it
        }

        private static Face[] _faces = new Face[256];
        private static int _facesNow;
        private static readonly Lands[] Landing = new Lands[LandMost];
        private static Buffer _lands;
        private static ShaderResourceView _landsView;
        private static ComputeShader _panes;
        private static double _owed;
        private static uint _dice = 2463534242u;
        private static float _facesAge = 1e9f;
        private static object _facesOf;
        private static long _facesIn;           // which grids there were, and in which order: a face says by its number which it is of
        private static Vector3 _facesEye, _facesFlow;

        /// <summary>For the checks: how many faces of panes were gone by, and how many landed on them on the last frame.</summary>
        internal static int FacesNow => _facesNow;
        internal static int LandedNow { get; private set; }

        private static float Dice()
        {
            _dice ^= _dice << 13;
            _dice ^= _dice >> 17;
            _dice ^= _dice << 5;
            return (_dice >> 8) * (1f / 16777216f);
        }

        // SplashThins in the shader.
        private static float Thins(in Frame frame, float away)
        {
            float full = Math.Min(frame.Reach.X / Math.Max(away, 0.01f), 1f), close = Math.Min(frame.Reach.Z / Math.Max(away, 0.01f), 1f);
            return Math.Max(full * full, frame.Reach.Y * close * close * close * close) * MathHelper.Clamp((frame.Reach.W - away) / (0.45f * frame.Reach.W), 0f, 1f);
        }

        // All the glass near by that the rain comes to: gone through anew a few times a second, or when the camera or the rain has gone another way.
        private static void Faces(PaneShadow net, FallShadow.State state, in Frame frame, float seconds)
        {
            Vector3 falls = state.Goes[FallShadow.Falling], eye = net.Eye;
            object first = net.Glass.Count > 0 ? net.Glass[0].Items : null;
            long grids = net.Grid;
            for (int n = 0; n < state.Count && n < 6; n++)
                grids = unchecked(grids * 1000003L + state.Grids[n].Id);
            _facesAge += seconds;
            if (_facesAge < 0.2f && grids == _facesIn && ReferenceEquals(first, _facesOf) && Vector3.DistanceSquared(eye, _facesEye) < 0.25f && Vector3.DistanceSquared(falls, _facesFlow) < 0.02f * falls.LengthSquared())
                return;
            _facesAge = 0f;
            _facesOf = first;
            _facesIn = grids;
            _facesEye = eye;
            _facesFlow = falls;
            _facesNow = 0;
            float all = 0f, fast = 2f * falls.Length();
            foreach (PaneShadow.Panes panes in net.Glass)
            {
                int e = 0;
                while (e < state.Count && e < 6 && state.Grids[e].Id != panes.Grid)
                    e++;
                if (e >= state.Count || e >= 6)
                    continue;       // (its blocks are not known: nor is what keeps the rain off it)
                ref FallShadow.Grid grid = ref state.Grids[e];
                Vector3 past = (Vector3)Vector3D.TransformNormal((Vector3D)(falls - grid.Velocity), grid.WorldInv);
                foreach (Scene.GlassItem item in panes.Items)
                {
                    if (item.Outer == null)
                        continue;
                    Vector3 middle = panes.Own ? item.Centre : Vector3.Transform(item.Centre, panes.ToNet);
                    float nearest = Math.Max((middle - eye).Length() - item.Radius, PaneNearest), most = Thins(frame, nearest);
                    if (most <= 0f || (middle - eye).AbsMax() > 16f + item.Radius)
                        continue;
                    foreach (Scene.GlassFace face in item.Outer)
                    {
                        Vector3 normal = Vector3.TransformNormal(face.Normal, item.At);
                        float meets = -Vector3.Dot(normal, past);
                        if (meets > 0f ? !face.Along : !face.Against)
                            continue;
                        if (meets < 0f)
                            normal = -normal;
                        meets = Math.Min(Math.Abs(meets), fast);
                        if (meets * face.Area * most < 1e-4f)
                            continue;
                        if (_facesNow == _faces.Length)
                        {
                            if (_facesNow >= 65536)
                                return;
                            Array.Resize(ref _faces, _facesNow * 2);
                        }

                        all += meets * face.Area * most;
                        _faces[_facesNow++] = new Face
                        {
                            A = Vector3.Transform(face.A, item.At), B = Vector3.Transform(face.B, item.At), C = Vector3.Transform(face.C, item.At),
                            Normal = normal, ToNet = panes.ToNet, Own = panes.Own, Grid = e, Upto = all, Most = most,
                        };
                    }
                }
            }
        }

        // What lands on glass on this frame, into Landing.
        private static int Lay(PaneShadow net, FallShadow.State state, in Frame frame, float seconds)
        {
            if (net == null || state == null || seconds <= 0f)
                return 0;
            Faces(net, state, frame, seconds);
            if (_facesNow == 0)
                return 0;
            float all = _faces[_facesNow - 1].Upto;
            _owed = Math.Min(_owed + (double)all * frame.Flow.W * seconds * ((1f + frame.Gust.W) * frame.Vary.Z), 2.0 * LandMost);
            int tries = (int)_owed, landed = 0;
            _owed -= tries;
            for (int n = 0; n < tries && landed < LandMost; n++)
            {
                float at = Dice() * all;
                int low = 0, high = _facesNow - 1;
                while (low < high)
                {
                    int mid = (low + high) >> 1;
                    if (_faces[mid].Upto < at) low = mid + 1; else high = mid;
                }

                ref Face face = ref _faces[low];
                float u = (float)Math.Sqrt(Dice()), v = Dice();
                Vector3 place = face.A * (1f - u) + face.B * (u * (1f - v)) + face.C * (u * v);
                Vector3 inNet = face.Own ? place : Vector3.Transform(place, face.ToNet);
                float away = (inNet - net.Eye).Length();
                if (away < PaneNearest || Dice() * face.Most >= Thins(frame, away))
                    continue;
                float falls = net.FallsOn(inNet, face.Own ? face.Normal : Vector3.TransformNormal(face.Normal, face.ToNet));
                if (Dice() >= falls)
                    continue;
                ref FallShadow.Grid grid = ref state.Grids[face.Grid];
                Landing[landed++] = new Lands
                {
                    Cell = (Vector3)((Vector3D)place / grid.Size + new Vector3D(0.5) - new Vector3D(grid.Min.X, grid.Min.Y, grid.Min.Z)),
                    Grid = (uint)face.Grid,
                    Faces = face.Normal,
                    Chance = Dice(),
                };
            }

            return landed;
        }

        /// <summary>For the checks: how long the processor takes over the windows on one frame, on the mean, and on the frames that go through all of them anew.</summary>
        internal static string LayTook(PaneShadow net, FallShadow.State state, in RainDrops.Wanted want, in Wanted now)
        {
            Frame frame = Filled(Many(want), want, now, state);
            double all = 0.0, most = 0.0;
            int landed = 0;
            const int frames = 400;
            for (int n = -50; n < frames; n++)
            {
                long at = System.Diagnostics.Stopwatch.GetTimestamp();
                int now1 = Lay(net, state, frame, now.Seconds);
                double took = (System.Diagnostics.Stopwatch.GetTimestamp() - at) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (n < 0)
                    continue;
                all += took;
                most = Math.Max(most, took);
                landed += now1;
            }

            string said = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0000} ms a frame, {1:0.000} at the most; {2} faces, {3:0.0} landed a frame", all / frames, most, _facesNow, landed / (double)frames);
            PanesReset();
            return said;
        }

        private static void PanesMake(Device device)
        {
            _lands = GpuMemory.Made(new Buffer(device, new BufferDescription(LandMost * sizeof(Lands), ResourceUsage.Dynamic, BindFlags.ShaderResource, CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, sizeof(Lands))), "Splashes.lands");
            _landsView = new ShaderResourceView(device, _lands);
        }

        // Lit and put in the ring, with everything on the compute stage that the others are found with.
        private static void PanesRun(DeviceContext context, int landed)
        {
            SharpDX.DataBox box = context.MapSubresource(_lands, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            for (int n = 0; n < landed; n++)
                ((Lands*)box.DataPointer)[n] = Landing[n];
            context.UnmapSubresource(_lands, 0);
            ComputeShaderStage card = context.ComputeShader;
            card.SetShaderResource(77, _landsView);
            card.Set(_panes);
            context.Dispatch((landed + 63) / 64, 1, 1);
            card.SetShaderResource(77, null);
        }

        private static void PanesReset()
        {
            _facesNow = 0;
            _facesAge = 1e9f;
            _facesOf = null;
            _owed = 0.0;
        }
    }
}
