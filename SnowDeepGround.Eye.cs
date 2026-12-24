using System;
using System.Globalization;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    internal static partial class SnowDeepGround
    {
        // How high the eye is over the ground as it is drawn. The game's own answer (WeatherState.OverGround) leaves out the fine shape it gives its slopes, up to five metres of it on a planet like Earth: whoever stood on
        // one was taken to be that far up in the air, and all the snow at his feet was drawn four times as coarse as it is meant to be (seen on 23 December 2026, the prints with stepped edges).
        // So the one cell of the ground's map under the eye is asked for each frame, and read some frames later, when the card has long been past it: nothing ever waits.
        private const int EyeTurns = 4;
        private const float EyeFar = 30f;           // metres to the side that what was said last still counts, where nothing is known under the eye

        private sealed class EyeAsk { public int Laid; public Vector3 At; }

        private static readonly Texture2D[] EyeHighs = new Texture2D[EyeTurns], EyeMarks = new Texture2D[EyeTurns];
        private static readonly Query[] EyeDone = new Query[EyeTurns];
        private static readonly EyeAsk[] EyeAsked = new EyeAsk[EyeTurns];
        private static int _eyeTurn, _eyeLaid;
        private static bool _eyeKnown;
        private static float _eyeSaid;              // what the map said last: how high the eye was over the ground when it was asked. What is used goes after that.
        private static Vector2 _eyeAt;
        private static volatile float _eyeOver = float.NaN;

        /// <summary>How high the eye is over the ground under it, metres: by the ground's own map once that has answered, before that as the game has it.</summary>
        internal static float EyeOver { get { float over = _eyeOver; return MadeUp || float.IsNaN(over) ? SnowDeepLies.EyeHigh : over; } }

        private static void UnderEye(Device device, DeviceContext context, SnowFrame frame)
        {
            var eye = new Vector2(frame.Eye.X, frame.Eye.Y);
            if (_eyeLaid != frame.Laid)
            {
                // (By a new measure: as high as before, until the new squares have answered.)
                _eyeLaid = frame.Laid;
                _eyeAt = eye;
            }

            EyeHear(context, frame);
            if (View != null && MarkView != null)
                EyeAskFor(device, context, frame.Laid, frame.Eye);
            if (_eyeKnown && (_eyeAt - eye).Length() > EyeFar)
                _eyeKnown = false;
            // (Evenly: over the edge of a cliff the sizes of the sheet's pieces would change at once.)
            float over = _eyeOver;
            _eyeOver = !_eyeKnown ? float.NaN : float.IsNaN(over) ? _eyeSaid : over + (_eyeSaid - over) * MathHelper.Clamp(8f * frame.Seconds, 0f, 1f);
        }

        private static void EyeAskFor(Device device, DeviceContext context, int laid, Vector3 eye)
        {
            if (EyeAsked[_eyeTurn] != null)
                return;             // (the card is so far behind: another frame)
            for (int l = 0; l < SnowBed.Levels; l++)
            {
                Vector4 square = SnowBed.Squares[l];
                if (square.W < 0.5f)
                    continue;
                int x = (int)Math.Floor(eye.X / square.Z), y = (int)Math.Floor(eye.Y / square.Z);
                if (x <= square.X || y <= square.Y || x >= square.X + SnowBed.Side - 1 || y >= square.Y + SnowBed.Side - 1)
                    continue;
                if (EyeDone[_eyeTurn] == null)
                {
                    Texture2D Back(Format format) => GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                    {
                        Width = 1, Height = 1, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read,
                    }), "SnowDeepGround.eye[]");
                    EyeHighs[_eyeTurn] = Back(Format.R32_Float);
                    EyeMarks[_eyeTurn] = Back(Format.R8G8_UNorm);
                    EyeDone[_eyeTurn] = new Query(device, new QueryDescription { Type = QueryType.Event });
                }

                x &= SnowBed.Side - 1;
                y &= SnowBed.Side - 1;
                var cell = new ResourceRegion(x, y, 0, x + 1, y + 1, 1);
                using (SharpDX.Direct3D11.Resource highs = View.Resource, marks = MarkView.Resource)
                {
                    context.CopySubresourceRegion(highs, l, cell, EyeHighs[_eyeTurn], 0);
                    context.CopySubresourceRegion(marks, l, cell, EyeMarks[_eyeTurn], 0);
                }

                context.End(EyeDone[_eyeTurn]);
                EyeAsked[_eyeTurn] = new EyeAsk { Laid = laid, At = eye };
                _eyeTurn = (_eyeTurn + 1) % EyeTurns;
                return;
            }
        }

        private static unsafe void EyeHear(DeviceContext context, SnowFrame frame)
        {
            // (The oldest first.)
            for (int n = 0; n < EyeTurns; n++)
            {
                int turn = (_eyeTurn + n) % EyeTurns;
                EyeAsk of = EyeAsked[turn];
                if (of == null)
                    continue;
                if (!context.GetData(EyeDone[turn], AsynchronousFlags.DoNotFlush, out int ready) || ready == 0)
                    return;
                EyeAsked[turn] = null;
                float high = *(float*)context.MapSubresource(EyeHighs[turn], 0, MapMode.Read, MapFlags.None).DataPointer;
                context.UnmapSubresource(EyeHighs[turn], 0);
                bool known = *(byte*)context.MapSubresource(EyeMarks[turn], 0, MapMode.Read, MapFlags.None).DataPointer > 127;
                context.UnmapSubresource(EyeMarks[turn], 0);
                if (!known || of.Laid != frame.Laid || float.IsNaN(high) || float.IsInfinity(high))
                    continue;
                _eyeSaid = of.At.Z - high;
                _eyeAt = new Vector2(of.At.X, of.At.Y);
                _eyeKnown = true;
            }
        }

        /// <summary>For the check outside the game (SnowDeepNearCheck.cs).</summary>
        internal static void TestEye(Device device, DeviceContext context, SnowFrame frame) => UnderEye(device, context, frame);
        internal static void TestEyeRest() => EyeRest();

        private static string EyeTell()
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            float over = _eyeOver;
            return "the eye over the ground: " + (float.IsNaN(over) ? "not known by the map" : over.ToString("0.00", c) + " m by the map") + ", " + SnowDeepLies.EyeHigh.ToString("0.00", c) + " m as the game has it";
        }

        private static void EyeRest()
        {
            for (int n = 0; n < EyeTurns; n++)
            {
                EyeHighs[n]?.Dispose();
                EyeMarks[n]?.Dispose();
                EyeDone[n]?.Dispose();
                EyeHighs[n] = EyeMarks[n] = null;
                EyeDone[n] = null;
                EyeAsked[n] = null;
            }

            _eyeKnown = false;
            _eyeOver = float.NaN;
        }
    }
}
