using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Matrix = VRageMath.Matrix;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    // The test in the game itself: four times a second 256 points of the picture that the game has just drawn (its depth, and its own surfaces' mark of planet ground, before any snow is laid on them) are held
    // against the squares. The answers are read some frames later, never waited for.
    internal static unsafe partial class SnowBed
    {
        private const int Asked = 256, Late = 4;
        private const double AskEvery = 0.25;
        private const float Close = 0.02f, Far = 0.3f;
        private static readonly float[] Rings = { 12f, 25f, 50f, 100f, 200f };

        private sealed class Ring
        {
            public long Points, Unknown, Under, Within;
            public double Sum, Off;
            public float Worst;
        }

        private static readonly Ring[] Told = { new Ring(), new Ring(), new Ring(), new Ring(), new Ring() };
        private static Buffer _askNumbers, _toldBuffer;
        private static UnorderedAccessView _toldInto;
        private static readonly Buffer[] _toldBack = new Buffer[Late];
        private static readonly bool[] _toldOut = new bool[Late];
        private static int _askTurn;
        private static uint _askSeed;
        private static long _askedAt;
        private static long _testSince;

        private struct AskNumbers
        {
            public Vector4 Lens, Right, Above, Back, East, North, Up, Size;
            public uint Seed, S1, S2, S3;
        }

        /// <summary>After the game has drawn its solid world and before any snow of ours is drawn on it. `faces`: the game's second picture of surfaces (its normals). `frameNumbers`: SnowDeep.Numbers, of this frame. `always`: without the wait between two askings.</summary>
        internal static void Ask(DeviceContext game, ShaderResourceView depth, ShaderResourceView faces, SnowFrame frame, Buffer frameNumbers, bool always = false)
        {
            if (_context == null || depth == null || faces == null || frameNumbers == null || !Whole)
                return;
            ReadBack(game);
            long now = Stopwatch.GetTimestamp();
            if (!always && now - _askedAt < AskEvery * Stopwatch.Frequency || _toldOut[_askTurn])
                return;
            _askedAt = now;
            if (_testSince == 0)
                _testSince = now;
            if (_toldBuffer == null)
            {
                _askNumbers = GpuMemory.Made(new Buffer(_device, sizeof(AskNumbers), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "SnowBed.ask");
                _toldBuffer = GpuMemory.Made(new Buffer(_device, new BufferDescription(Asked * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)), "SnowBed.told");
                _toldInto = new UnorderedAccessView(_device, _toldBuffer);
                for (int n = 0; n < Late; n++)
                    _toldBack[n] = GpuMemory.Made(new Buffer(_device, new BufferDescription(Asked * 16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, 16)), "SnowBed.told back");
            }

            Vector3D at = Frame.To(frame.Camera);
            Matrix view = frame.View, projection = frame.Projection;
            int wide = frame.Wide, tall = frame.Tall;
            var numbers = new AskNumbers
            {
                Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), projection.M33, projection.M43),
                Right = new Vector4(view.M11, view.M21, view.M31, 0f), Above = new Vector4(view.M12, view.M22, view.M32, 0f), Back = new Vector4(view.M13, view.M23, view.M33, 0f),
                East = new Vector4((Vector3)Frame.East, (float)at.X), North = new Vector4((Vector3)Frame.North, (float)at.Y), Up = new Vector4((Vector3)Frame.Up, (float)at.Z),
                Size = new Vector4(wide, tall, 1f / wide, 1f / tall), Seed = ++_askSeed,
            };
            DeviceContext c = _context;
            c.UpdateSubresource(ref numbers, _askNumbers);
            c.ComputeShader.SetConstantBuffer(0, frameNumbers);
            c.ComputeShader.SetConstantBuffer(2, _askNumbers);
            c.ComputeShader.SetSampler(0, _round);
            c.ComputeShader.SetShaderResources(0, High, Mark);
            c.ComputeShader.SetShaderResources(7, depth, faces);
            c.ComputeShader.SetUnorderedAccessView(0, _toldInto);
            c.ComputeShader.Set(_csAsk);
            c.Dispatch(Asked / 64, 1, 1);
            c.CopyResource(_toldBuffer, _toldBack[_askTurn]);
            c.ClearState();
            using (CommandList commands = c.FinishCommandList(false))
            {
                GpuTime.Open(game);
                game.ExecuteCommandList(commands, true);
                GpuTime.Close(game, "snow: heights held against the picture");
            }

            _toldOut[_askTurn] = true;
            _askTurn = (_askTurn + 1) % Late;
        }

        // The oldest answer first; one that is not there yet is asked for again in the next frame.
        private static void ReadBack(DeviceContext game)
        {
            for (int k = 0; k < Late; k++)
            {
                int n = (_askTurn + k) % Late;
                if (!_toldOut[n])
                    continue;
                DataBox box;
                try
                {
                    box = game.MapSubresource(_toldBack[n], 0, MapMode.Read, MapFlags.DoNotWait);
                }
                catch (SharpDXException ex) when (ex.ResultCode == SharpDX.DXGI.ResultCode.WasStillDrawing)
                {
                    return;
                }

                if (box.IsEmpty)
                    return;
                var told = (Vector4*)box.DataPointer;
                for (int i = 0; i < Asked; i++)
                    Note(told[i]);
                game.UnmapSubresource(_toldBack[n], 0);
                _toldOut[n] = false;
            }
        }

        private static void Note(Vector4 told)
        {
            if (told.W < 0.5f)
                return;
            int r = 0;
            while (r < Rings.Length && told.Y > Rings[r])
                r++;
            if (r == Rings.Length)
                return;
            Ring ring = Told[r];
            ring.Points++;
            if (told.Z < 0.99f)
            {
                ring.Unknown++;
                return;
            }

            // (So far under the squares: under an overhang or in a cave, where there is no snow. Counted by itself, as it could be a fault too.)
            if (told.X > Far)
            {
                ring.Under++;
                return;
            }

            float off = Math.Abs(told.X);
            ring.Sum += told.X;
            ring.Off += off;
            ring.Worst = Math.Max(ring.Worst, off);
            if (off <= Close)
                ring.Within++;
        }

        /// <summary>Begins the test anew.</summary>
        internal static void TestAnew()
        {
            _testSince = 0;
            for (int r = 0; r < Told.Length; r++)
                Told[r] = new Ring();
        }

        /// <summary>The share of the asked points of known ground that lie within 2 cm (all distances together). -1: none asked yet.</summary>
        internal static double Fits
        {
            get
            {
                long known = 0, within = 0;
                foreach (Ring ring in Told)
                {
                    known += ring.Points - ring.Unknown - ring.Under;
                    within += ring.Within;
                }

                return known == 0 ? -1.0 : within / (double)known;
            }
        }

        /// <summary>One line for the status: where the squares are, and how well they fit what the game has drawn, all distances together.</summary>
        internal static string Status()
        {
            CultureInfo plain = CultureInfo.InvariantCulture;
            if (Trouble != null)
                return Trouble;
            if (_context == null)
                return "not in use";
            long points = 0, known = 0, within = 0, unknown = 0;
            double off = 0.0;
            float worst = 0f;
            foreach (Ring ring in Told)
            {
                points += ring.Points;
                unknown += ring.Unknown;
                known += ring.Points - ring.Unknown - ring.Under;
                within += ring.Within;
                off += ring.Off;
                worst = Math.Max(worst, ring.Worst);
            }

            return Kept.Count + " pieces, " + (Waiting == 0 && Whole ? "all drawn" : Waiting + " places waiting") + ", drawn " + Draws + " times" + (known == 0 ? ", not held against the picture yet" : ", off by "
                + (100.0 * off / known).ToString("0.0", plain) + " cm on average, " + (100.0 * worst).ToString("0", plain) + " cm at most, " + (100.0 * within / known).ToString("0.0", plain) + " % within 2 cm, "
                + (100.0 * unknown / points).ToString("0.0", plain) + " % not known (" + points + " points)");
        }

        /// <summary>All of the test, for the file that /ws snow test writes: one line for each distance.</summary>
        internal static string Tell()
        {
            CultureInfo plain = CultureInfo.InvariantCulture;
            var said = new StringBuilder(Status()).AppendLine();
            float from = 0f;
            for (int r = 0; r < Rings.Length; r++)
            {
                Ring ring = Told[r];
                long known = ring.Points - ring.Unknown - ring.Under;
                said.Append("  ").Append(from.ToString("0", plain)).Append(" to ").Append(Rings[r].ToString("0", plain)).Append(" m: ").Append(ring.Points).Append(" points, ").Append(ring.Unknown).Append(" not known, ").Append(ring.Under).Append(" more than 30 cm under it (an overhang or a cave)");
                if (known > 0)
                    said.Append(", snow bed over the ground by ").Append((100.0 * ring.Sum / known).ToString("0.00", plain)).Append(" cm on average, off by ").Append((100.0 * ring.Off / known).ToString("0.00", plain))
                        .Append(" cm, ").Append((100.0 * ring.Worst).ToString("0.0", plain)).Append(" cm at most, ").Append((100.0 * ring.Within / known).ToString("0.0", plain)).Append(" % within 2 cm");
                said.AppendLine();
                from = Rings[r];
            }

            return said.Append("  (Points of planet ground in the game's own picture. Where grass, stones or blocks stand before it they are not asked. For a second after a piece changes its detail the game shows the old one too, by dots.)").AppendLine().ToString();
        }

        private static void RestTest()
        {
            Utilities.Dispose(ref _askNumbers);
            Utilities.Dispose(ref _toldInto);
            Utilities.Dispose(ref _toldBuffer);
            for (int n = 0; n < Late; n++)
            {
                Utilities.Dispose(ref _toldBack[n]);
                _toldOut[n] = false;
            }

            _askTurn = 0;
            _askedAt = 0;
            TestAnew();
        }
    }
}
