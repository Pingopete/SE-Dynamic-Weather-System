using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, all of it together, outside the game (tools\snow3d-whole-check.ps1): the ground from the game's own mesher on the game's own classes (SnowBedCheck.cs), and on it the real depth, prints, drifts
    /// and drawing, by SnowDeep.Step as in the game. A hut and a ship stand on it, somebody walks. Whether the parts meet, whether the frame of measure can be laid anew unseen, whether switching leaves
    /// anything behind, whether an error in one part leaves the rest. Nothing in the game calls this.
    /// </summary>
    internal static class SnowDeepWholeCheck
    {
        private static Action<string> _say;
        private static bool _right, _card;
        private static Device _device;
        private static DeviceContext _c;
        private static Vector3D _middle;
        private static Func<double, double, double> _ground;        // by the frame the ground was made in (_first)
        private static SnowFrame _first;
        private static SnowDeepPrintsCheck.MadeGrid[] _grids;
        private static GroundRecord.DeepTable _table;
        private static long _number;
        private const float Deep = 0.25f;
        private const int Wide = 960, Tall = 540;

        private static string F(double v, string form = "0.000") => v.ToString(form, CultureInfo.InvariantCulture);
        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        internal static bool Run(string content, bool card, string folder, Action<string> say)
        {
            _say = say;
            _right = true;
            _card = card;
            SharpDX.Configuration.EnableObjectTracking = true;
            return SnowBedCheck.InWorld(content, card, folder, say, Whole) && _right;
        }

        private static float High(float x, float y) => (float)_ground(x, y);

        // A frame with the camera at a place of the first frame, so high over the ground there. `had`: the frame before; `anew`: the frame of measure is laid anew there.
        private static SnowFrame At(Vector3 place, float turn, float down, SnowFrame had, bool anew = false, float seconds = 1f / 60f)
        {
            var frame = new SnowFrame { Number = ++_number, Seconds = seconds, Wide = Wide, Tall = Tall, Fade = 1f, Depth = 1f, Prints = 1f, Drifts = 1f, Light = 1f, Far = 1f };
            Vector3D camera = _first == null ? _middle : _first.Out(place);
            if (had == null || anew)
                SnowDeep.Lay(frame, 1, _middle, camera, had);
            else
            {
                frame.Laid = had.Laid; frame.Planet = had.Planet; frame.Middle = had.Middle; frame.Origin = had.Origin; frame.East = had.East; frame.North = had.North; frame.Up = had.Up; frame.Shift = had.Shift;
            }

            frame.Camera = camera;
            frame.Eye = frame.In(camera);
            double a = turn * Math.PI / 180.0, d = down * Math.PI / 180.0;
            Vector3 ahead = _first.East * (float)(Math.Sin(a) * Math.Cos(d)) + _first.North * (float)(Math.Cos(a) * Math.Cos(d)) - _first.Up * (float)Math.Sin(d);
            frame.View = Matrix.CreateLookAt(Vector3.Zero, ahead, _first.Up);
            frame.Projection = new Matrix(1.2f * Tall / Wide, 0f, 0f, 0f, 0f, 1.2f, 0f, 0f, 0f, 0f, 0f, -1f, 0f, 0f, 0.05f, 0f);
            frame.Sun = Vector3.Normalize(_first.East * 0.6f + _first.North * 0.3f + _first.Up * 0.35f);
            SnowDeepLies.Most = Deep;
            SnowDeepLies.EyeHigh = Math.Max(place.Z - High(place.X, place.Y), 0.3f);
            return frame;
        }

        // Like a frame of the game: the grids to the card, the prints' list, the four parts.
        private static double Go(SnowFrame frame)
        {
            FallShadow.State state = FallShadow.Made;
            if (state == null)
            {
                FallShadow.Made = state = SnowDeepPrintsCheck.StateOf(frame.Camera, _grids);
                for (int way = 0; way < state.Goes.Length; way++) state.Goes[way] = -8f * _first.Up;
            }

            state.Camera = state.CameraThen = frame.Camera;
            FallShadow.Send(_device, _c, state);
            SnowDeepPrints.PutListed(frame);
            long begun = Stopwatch.GetTimestamp();
            SnowDeep.Step(_device, _c, frame);
            double ms = (Stopwatch.GetTimestamp() - begun) * 1000.0 / Stopwatch.Frequency;
            if (_blown)
            {
                // (What draws blown snow asks for the picture of the snow's height, later in the frame.)
                SnowDeepStands.Begin(_c);
                SnowDeepStands.Run(_device, _c);
            }

            return ms;
        }

        private static bool _blown;             // there is snow in the air over the ground

        private static bool Ready => SnowDeepGround.Ready && SnowDeepLies.Ready && SnowDeepDraw.Ready && SnowDeepPrints.Ready;

        // Until nothing is on its way any more. How many frames until the snow could come up.
        private static int Settle(ref SnowFrame frame, Vector3 place, float turn, float down, int most = 4000)
        {
            int up = -1, still = 0;
            for (int n = 0; n < most && still < 8; n++)
            {
                frame = At(place, turn, down, frame, false, 0.1f);
                Go(frame);
                if (up < 0 && Ready) up = n;
                still = Ready && SnowDeepDraw.LastMade == 0 && !SnowDeepPrints.DriftsWait ? still + 1 : 0;
                if (!Ready) System.Threading.Thread.Sleep(2);
            }

            return up;
        }

        // Until the card has done all it was given.
        private static void Finish()
        {
            using (var done = new Query(_device, new QueryDescription { Type = QueryType.Event }))
            {
                _c.End(done);
                while (!_c.GetData(done, AsynchronousFlags.None, out int there) || there == 0)
                    System.Threading.Thread.Sleep(1);
            }
        }

        // The finished heights in a slice, as they are on the card.
        private static float[] Tops(int slice)
        {
            var view = (ShaderResourceView)typeof(SnowDeepDraw).GetField("_topsView", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            using (var from = view.ResourceAs<Texture2D>())
                return Read(from, slice, 1024, 1024);
        }

        private static float[] Read(Texture2D from, int slice, int wide, int tall)
        {
            Texture2DDescription kind = from.Description;
            kind.ArraySize = 1; kind.Usage = ResourceUsage.Staging; kind.BindFlags = BindFlags.None; kind.CpuAccessFlags = CpuAccessFlags.Read; kind.OptionFlags = ResourceOptionFlags.None;
            using (var read = new Texture2D(_device, kind))
            {
                _c.CopySubresourceRegion(from, slice, null, read, 0);
                var back = new float[wide * tall];
                SharpDX.DataBox box = _c.MapSubresource(read, 0, MapMode.Read, MapFlags.None);
                for (int y = 0; y < tall; y++)
                    Marshal.Copy(box.DataPointer + y * box.RowPitch, back, y * wide, wide);
                _c.UnmapSubresource(read, 0);
                return back;
            }
        }

        private const int K = 3;            // (4 cm to a cell, 41 m across)
        private const float T = 0.04f;

        // How high the snow stands over the ground at a place of the first frame.
        private static float Over(float[] tops, SnowFrame frame, float x, float y)
        {
            Vector3 p = frame.In(_first.Out(new Vector3(x, y, High(x, y))));
            return tops[((int)Math.Floor(p.X / T) & 1023) + 1024 * ((int)Math.Floor(p.Y / T) & 1023)] - p.Z;
        }

        private static bool Whole(Device device, Vector3D foot, Vector3D middle, Func<double, double, double> ground)
        {
            WeatherState.Snow3DOwn = 0f;        // (every height here is held against what fell)
            _device = device;
            _c = device.ImmediateContext;
            _middle = middle;
            _ground = ground;
            _number = 0;
            _first = new SnowFrame();
            SnowDeep.Lay(_first, 1, middle, foot);
            using (var plain = new Texture2D(device, new Texture2DDescription { Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
                SnowDeepDraw.TestCrust = new ShaderResourceView(device, plain);
            SnowDeepDraw.TestSun = new Vector4(Vector3.Normalize(_first.East + _first.Up), 60f);
            SnowDeepDraw.TestLight = Vector4.One;
            _table = new GroundRecord.DeepTable { Frame = _first, FirstX = -20, FirstY = -20, FirstZ = 10, StepUp = 35f, LowRadius = (float)(foot - middle).Length() - 500f, Changed = 1, Lies = new Vector4[41 * 41 * 16] };
            for (int n = 0; n < _table.Lies.Length; n++)
                _table.Lies[n] = new Vector4(Deep, 1f, 0.8f, Deep);
            SnowDeepLies.TestHand(_table);
            SnowDeepPrints.WindHeld = true;
            SnowDeepPrints.PutWind((_first.East * 0.8f + _first.North * 0.6f) * 8f);

            // A hut 7.5 by 5 m without a door, half a metre in the ground; a block of a ship that stands on it.
            const float hutX = -14f, hutY = 8f;
            var hut = new SnowDeepPrintsCheck.MadeGrid(SnowDeepPrintsCheck.Stands(_first, new Vector3(hutX, hutY, High(hutX + 3.7f, hutY - 2.5f) - 1f), 0f), 2.5, new Vector3I(3, 2, 2));
            hut.Box(new Vector3(0f, 0f, 0f), new Vector3(7.5f, 5f, 0.625f)); hut.Box(new Vector3(0f, 0f, 4.375f), new Vector3(7.5f, 5f, 5f));
            hut.Box(new Vector3(0f, 0f, 0f), new Vector3(0.625f, 5f, 5f)); hut.Box(new Vector3(6.875f, 0f, 0f), new Vector3(7.5f, 5f, 5f)); hut.Box(new Vector3(0f, 4.375f, 0f), new Vector3(7.5f, 5f, 5f));
            var ship = new SnowDeepPrintsCheck.MadeGrid(SnowDeepPrintsCheck.Stands(_first, new Vector3(6f, -10f, High(7f, -11f) - 0.2f), 30f), 0.5, new Vector3I(6, 5, 8)) { Mobile = true };
            ship.Box(new Vector3(0f, 0f, 0f), new Vector3(3f, 2.5f, 4f));
            _grids = new[] { hut, ship };
            FallShadow.Made = null;
            var made = new int[1];

            // ---- the parts meet ----
            Vector3 eye = new Vector3(0f, -4f, High(0f, -4f) + 1.7f);
            SnowFrame frame = At(eye, 0f, 10f, null);
            frame = null;
            frame = At(eye, 0f, 10f, _first);
            int up = Settle(ref frame, eye, 0f, 10f);
            Expect("the snow comes up", up >= 0, "after " + up + " frames; " + SnowDeepGround.Status + "; " + SnowDeepLies.Status + "; " + SnowDeepPrints.Status + "; " + SnowDeepDraw.Status);
            if (up < 0)
                return false;
            var who = new SnowDeepPrintsCheck.MadeWalker { Goes = s => new Vector2(0.5f, -3f + (float)s), High = p => High(p.X, p.Y) };
            while (who.Gone < 9.0)
            {
                who.Tick(frame, 1f / 60f, Deep, made);
                frame = At(eye, 0f, 10f, frame);
                Go(frame);
            }

            Settle(ref frame, eye, 0f, 10f);
            float[] tops = Tops(K);
            bool Clear(float x, float y) => (new Vector2(x, y) - new Vector2(9f, 4f)).Length() > 4.5f && (new Vector2(x, y) - new Vector2(hutX + 3.7f, hutY - 2.5f)).Length() > 12f && (new Vector2(x, y) - new Vector2(7f, -11f)).Length() > 9f && Math.Abs(x - 0.5f) > 0.8f;
            var over = new List<double>();
            for (float y = -18f; y < 12f; y += 0.37f)
                for (float x = -16f; x < 16f; x += 0.41f)
                    if (Clear(x, y))
                        over.Add(Over(tops, frame, x, y));
            over.Sort();
            Expect("in the open it stands about as deep as it lies, on the real ground", over[over.Count / 100] > 0.02 && over[over.Count * 99 / 100] < 0.65 && Math.Abs(over[over.Count / 2] - Deep) < 0.08, over.Count + " places: " + F(over[over.Count / 100]) + " to " + F(over[over.Count * 99 / 100]) + " m over the ground, " + F(over[over.Count / 2]) + " in the middle, for " + F(Deep) + " that lie");
            double In(float x, float y, float r) { double most = -9; for (float v = -r; v <= r; v += 0.2f) for (float u = -r; u <= r; u += 0.2f) most = Math.Max(most, Over(tops, frame, x + u, y + v)); return most; }
// (Held against the ground as the snow knows it: where none lies the sheet is three centimetres under that, and what is drawn of the ground is flat pieces a metre wide, some centimetres off its field.)
            float[] bed = SnowDeepLiesCheck.GroundMap(_device, _c);
            double Bed(float x, float y)
            {
                Vector3 at = frame.In(_first.Out(new Vector3(x, y, 0f)));
                float u = at.X / 0.2f - 0.5f, w = at.Y / 0.2f - 0.5f;
                int i = (int)Math.Floor(u), j = (int)Math.Floor(w);
                double V(int a, int c) => bed[(a & 511) + (c & 511) * 512];
                return (V(i, j) * (1 - u + i) + V(i + 1, j) * (u - i)) * (1 - w + j) + (V(i, j + 1) * (1 - u + i) + V(i + 1, j + 1) * (u - i)) * (w - j);
            }

            double within = -9, behind = 0;
            var highest = Vector2.Zero;
            for (float v = -1f; v <= 1f; v += 0.2f)
                for (float u = -1f; u <= 1f; u += 0.2f)
                {
                    float x = hutX + 3.7f + u, y = hutY - 2.5f + v;
                    double stands = Over(tops, frame, x, y) + High(x, y) - Bed(x, y);
                    if (stands <= within)
                        continue;
                    within = stands;
                    highest = new Vector2(x, y);
                }

            // (What the depth has there: metres that lie, in cells of 25 cm.)
            Vector3 hutAt = frame.In(_first.Out(new Vector3(highest, 0f)));
            float lies = SnowDeepLiesCheck.Of(SnowDeepLiesCheck.LiesAll(_device, _c), hutAt.X, hutAt.Y);
            for (float s = 3.5f; s < 7f; s += 0.3f) behind = Math.Max(behind, Over(tops, frame, hutX + 3.7f + 0.8f * s, hutY - 2.5f + 0.6f * s));
            Expect("none in the hut, more of it in its lee", within < 0.02 && behind > Deep + 0.05, F(within) + " m at the most within (at " + F(highest.X - hutX - 3.7f, "0.0") + " " + F(highest.Y - hutY + 2.5f, "0.0") + " from its middle, where the depth has " + F(lies) + " m lying; the bed there " + F(Bed(highest.X, highest.Y) - High(highest.X, highest.Y)) + " m over the made ground), up to " + F(behind) + " behind it");
            var steps = who.Stood.Where(p => p.Y < 5.5f).Select(p => (double)(In(p.X, p.Y, 0f) - Math.Max(Over(tops, frame, p.X + 0.45f, p.Y), Over(tops, frame, p.X - 0.45f, p.Y)))).OrderBy(v => v).ToList();
            Expect("each step has gone into it", steps[steps.Count * 9 / 10] < -0.04, steps.Count + " steps, " + F(-steps[steps.Count / 2]) + " m deep in the middle, the shallowest " + F(-steps[steps.Count - 1]));

            // (WS_WHOLE_BRIEF=1: no further than the hut, the steps and what the effects are told.)
            bool brief = Environment.GetEnvironmentVariable("WS_WHOLE_BRIEF") == "1";
            if (brief)
            {
                _say("  the hut, 9 by 7 m about its middle, every half a metre, north up: centimetres that lie by the depth's map / that stand over the bed");
                float[] all = SnowDeepLiesCheck.LiesAll(_device, _c);
                for (float v = 3.5f; v >= -3.5f; v -= 0.5f)
                {
                    string row = "   ";
                    for (float u = -4.5f; u <= 4.5f; u += 0.5f)
                    {
                        float x = hutX + 3.7f + u, y = hutY - 2.5f + v;
                        Vector3 p = frame.In(_first.Out(new Vector3(x, y, 0f)));
                        row += (F(100f * SnowDeepLiesCheck.Of(all, p.X, p.Y), "0") + "/" + F(100.0 * (Over(tops, frame, x, y) + High(x, y) - Bed(x, y)), "0")).PadLeft(8);
                    }

                    _say(row);
                }
            }

            // ---- what is seen of it, from the open, from a cave, from under a slope ----
            if (!brief)
            {
            Seen("in the open", ref frame, eye, 0f, 12f);
            Seen("in a cave", ref frame, new Vector3(-8f, -6f, High(-8f, -6f) - 5.2f), 40f, 0f);
            Seen("with the head hardly over it", ref frame, new Vector3(3f, 8f, High(3f, 8f) + 0.35f), 200f, 5f);
            Seen("in it", ref frame, new Vector3(3f, 8f, High(3f, 8f) + 0.1f), 200f, 5f);
            }

            Settle(ref frame, eye, 0f, 10f);

            // ---- what the effects over it are told ----
            bool was = WeatherState.Snow3D;
            WeatherState.Snow3D = _blown = true;
            Vector3D asked = _first.Out(new Vector3(2.5f, -6f, High(2.5f, -6f)));
            for (int n = 0; n < 30; n++)
            {
                SnowDeepStands.Feet(asked);
                frame = At(eye, 0f, 10f, frame);
                Go(frame);
                _c.Flush();
                System.Threading.Thread.Sleep(2);
                // (In software a frame takes longer than all of these together, and an answer over a second old counts for nothing: there each of the last frames is waited for.)
                if (!_card && n >= 20)
                    Finish();
            }

            float told = -SnowDeepStands.Over(asked, out float share, out _, out _), toldEye = SnowDeepStands.Over(frame.Camera, out float shareEye, out _, out _);
            tops = Tops(K);
            float there0 = Over(tops, frame, 2.5f, -6f), thereEye = eye.Z - High(eye.X, eye.Y) - Over(tops, frame, eye.X, eye.Y);
            Expect("the effects over it are told how high it stands", share > 0.95f && shareEye > 0.95f && Math.Abs(told - there0) < 0.06f && Math.Abs(toldEye - thereEye) < 0.06f, "at the feet " + F(told) + " m of snow (the map has " + F(there0) + "), the eye " + F(toldEye) + " m over it (" + F(thereEye) + ")");
            if (brief)
                return Ended();
            _say("---- what the test in the game would write here ----");
            foreach (string line in SnowDeep.Tell().Split('\n'))
                _say("        " + line.TrimEnd());
            _say("----");

            // ---- the frame of measure laid anew ----
            tops = Tops(K);
            var before = new List<float>();
            var places = new List<Vector2>();
            for (float y = -14f; y < 8f; y += 0.31f)
                for (float x = -16f; x < 14f; x += 0.33f) { places.Add(new Vector2(x, y)); before.Add(Over(tops, frame, x, y)); }
            var times = new List<double>();
            int held = 0, gap = 0;
            for (int n = 0; n < 2; n++)
            {
                Vector3 there = eye + new Vector3(3f - 5f * n, 2f, 0f);
                SnowFrame had = frame;
                long begun = Stopwatch.GetTimestamp();
                bool kept = SnowDeepDraw.Keep(_device, _c, had);
                frame = At(there, 0f, 10f, had, true);
                double ms = (Stopwatch.GetTimestamp() - begun) * 1000.0 / Stopwatch.Frequency;
                Expect("what is drawn is kept", kept);
                times.Add(ms + Go(frame));
                for (int k = 0; k < 300 && SnowDeepDraw.Holds; k++)
                {
                    if (SnowDeepDraw.PatchCount == 0) gap++;
                    held++;
                    frame = At(there, 0f, 10f, frame);
                    times.Add(Go(frame));
                }

                Expect("the new heights take over, and every part is ready then", !SnowDeepDraw.Holds && Ready && SnowDeepDraw.PatchCount > 0 && gap == 0, held + " frames by the old ones so far");
                tops = Tops(K);
                var off = new List<double>();
                for (int k = 0; k < places.Count; k++)
                {
                    off.Add(Math.Abs(Over(tops, frame, places[k].X, places[k].Y) - before[k]));
                    if (off[k] > 100.0)
                        _say("          no ground known at " + places[k] + ": " + F(before[k]) + " m before, " + F(Over(tops, frame, places[k].X, places[k].Y)) + " after");
                }

                off.Sort();
                Expect("in the first frame of them the snow stands as it stood", off[off.Count / 2] < 0.004 && off[off.Count * 98 / 100] < 0.05, F(1000 * off[off.Count / 2], "0.0") + " mm other in the middle, 98 of 100 places within " + F(1000 * off[off.Count * 98 / 100], "0") + " mm, worst " + F(1000 * off[off.Count - 1], "0"));
                Settle(ref frame, there, 0f, 10f);
            }

            times.Sort();
            _say("  time    the processor, a frame of these, all of it before the game draws: " + F(times[times.Count / 2]) + " ms in the middle, worst " + F(times[times.Count - 1]));
            times.Clear();
            for (int n = 0; n < 600; n++)
            {
                who.Goes = s => new Vector2(-1.5f + 0.2f * (float)Math.Sin(s), -5f + (float)(s - 9.0) % 12f);
                who.Tick(frame, 1f / 60f, Deep, made);
                frame = At(eye + new Vector3(0f, n * 1.4f / 60f, 0f), 0f, 10f, frame);
                times.Add(Go(frame));
            }

            times.Sort();
            _say("  time    the same while somebody walks: " + F(times[times.Count / 2]) + " ms in the middle, 99 of 100 under " + F(times[594]) + ", worst " + F(times[599]));

            // ---- an error in the prints ----
            Sky.TestFault = 62f;
            Sky.TestFaultTimes = 1f;
            frame = At(eye, 0f, 10f, frame);
            Go(frame);
            Sky.TestFault = Sky.TestFaultTimes = 0f;
            for (int n = 0; n < 3; n++) { frame = At(eye, 0f, 10f, frame); Go(frame); }
            Expect("an error in the prints leaves the snow, without them", Faults.SnowPrints.Stopped && !Faults.Snow3D.Stopped && SnowDeepPrints.DriftView == null && SnowDeepDraw.Ready && SnowDeepDraw.PatchCount > 0);
            Faults.RetryAll();
            Settle(ref frame, eye, 0f, 10f);
            Expect("and they come back", !Faults.SnowPrints.Stopped && SnowDeepPrints.DriftView != null);

            // ---- off and on ----
            var left = new List<string>();
            int things = 0;
            for (int round = 0; round < 12; round++)
            {
                frame = At(eye, 0f, 10f, _first);
                for (int n = 0; n < 400 && !(Ready && n > 60); n++)
                {
                    if (n == 40 && Ready) { SnowDeepDraw.Keep(_device, _c, frame); frame = At(eye, 0f, 10f, frame, true); }        // (switched off in the middle of a frame of measure laid anew, too)
                    else frame = At(eye, 0f, 10f, frame);
                    Go(frame);
                    if (round % 3 == 2 && SnowDeepDraw.Holds) break;
                    System.Threading.Thread.Sleep(1);
                }

                SnowDeep.Reset();
                SnowDeepLies.TestHand(_table);
                _c.ClearState();
                _c.Flush();
                GpuMemory.CountOwn(out string top);
                string mine = string.Join(", ", top.Split(',').Select(s => s.Trim()).Where(s => s.StartsWith("Snow")));
                int alive = SharpDX.Diagnostics.ObjectTracker.FindActiveObjects().Count;
                if (round == 2) things = alive;
                left.Add(alive.ToString(CultureInfo.InvariantCulture));
                if (mine.Length > 0 || SnowDeep.Now != null || SnowDeep.Numbers != null || SnowDeepGround.View != null || SnowDeepLies.View != null || SnowDeepPrints.DriftView != null || SnowDeepPrints.ListView != null)
                    Expect("nothing of it is left", false, mine);
                if (round == 11)
                    Expect("switched on and off twelve times, nothing is left on the card and nothing adds up", alive <= things, "things of the card's alive after each: " + string.Join(" ", left));
            }

            return Ended();

            bool Ended()
            {
                SnowDeep.Reset();
                _blown = false;
                WeatherState.Snow3D = was;
                FallShadow.Made = null;
                FallShadow.Release();
                SnowDeepDraw.TestCrust.Dispose();
                SnowDeepDraw.TestCrust = null;
                SnowDeepDraw.TestSun = Vector4.Zero;
                Expect("the card is well", _device.DeviceRemovedReason.Success);
                return _right;
            }
        }

        // The sheet alone drawn from there: every point of it that is seen has to lie on the ground, or no higher over it than snow can.
        private static void Seen(string from, ref SnowFrame frame, Vector3 eye, float turn, float down)
        {
            Settle(ref frame, eye, turn, down);
            Texture2D Paper(Format format, BindFlags use) => new Texture2D(_device, new Texture2DDescription { Width = Wide, Height = Tall, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = use });
            using (Texture2D a = Paper(Format.R8G8B8A8_UNorm_SRgb, BindFlags.RenderTarget), b = Paper(Format.R10G10B10A2_UNorm, BindFlags.RenderTarget), e = Paper(Format.R8G8B8A8_UNorm, BindFlags.RenderTarget), depth = Paper(Format.D32_Float, BindFlags.DepthStencil))
            using (RenderTargetView a1 = new RenderTargetView(_device, a), b1 = new RenderTargetView(_device, b), e1 = new RenderTargetView(_device, e))
            using (var deep = new DepthStencilView(_device, depth))
            {
                _c.ClearDepthStencilView(deep, DepthStencilClearFlags.Depth, 0f, 0);
                SnowDeepDraw.Sheet(_device, _c, frame, new[] { a1, b1, e1 }, deep);
                _c.ClearState();
                float[] seen = Read(depth, 0, Wide, Tall);
                Matrix back = SnowDeep.Told(frame).Back;
                int some = 0, wrong = 0, near = 0;
                double low = 9, high = -9;
                for (int y = 0; y < Tall; y += 3)
                    for (int x = 0; x < Wide; x += 3)
                    {
                        float d = seen[x + y * Wide];
                        if (d <= 0f)
                            continue;
                        Vector4 at = Vector4.Transform(new Vector4((x + 0.5f) / Wide * 2f - 1f, 1f - (y + 0.5f) / Tall * 2f, d, 1f), back);
                        Vector3 p = new Vector3(at.X, at.Y, at.Z) / at.W;
                        if (p.Length() > 40f)
                            continue;
                        Vector3 there = _first.In(frame.Out(p + frame.Eye));
                        if ((new Vector2(there.X, there.Y) - new Vector2(9f, 4f)).Length() < 4.5f)
                            continue;
                        some++;
                        if (p.Length() < 4f) near++;
                        double stands = there.Z - High(there.X, there.Y);
                        low = Math.Min(low, stands);
                        high = Math.Max(high, stands);
                        if (stands < -0.35 || stands > 1.3) wrong++;
                    }

                Expect("seen from " + from + ", the snow lies on the ground", wrong * 1000 <= some && (some > 0 || SnowDeepLies.EyeHigh <= 0.3f), some + " places looked at, " + near + " within 4 m, " + F(low, "0.00") + " to " + F(high, "0.00") + " m over it, " + wrong + " where none can be");
            }
        }
    }
}
