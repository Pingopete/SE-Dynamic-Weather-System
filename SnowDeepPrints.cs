using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, prints and drifts: what feet, wheels and landing gear press (Shaders\SnowPressed.hlsli) and what wind and shelter lay (Shaders\Snow3dPrints.hlsl). Owner: that part.
    ///
    ///   SnowDeepPrints.Walk.cs     game thread: who stands or rolls on the ground near by, and where
    ///   SnowDeepPrints.Kept.cs     the prints that are remembered, in the world, and the list and bins of those near the camera
    ///   SnowDeepPrints.Drifts.cs   drawing thread: the map of drifts, a few tiles of 4 m a frame, only round what stands about
    ///
    /// Nothing is made before there is something to show: no list before the first print, no map of drifts before a grid stands near by.
    /// </summary>
    internal static partial class SnowDeepPrints
    {
        /// <summary>SnowDriftAt, SnowBinsAt and SnowPrintList (Shaders\SnowDeep.hlsli has their shape), or null: the sheet is then drawn without.</summary>
        internal static ShaderResourceView DriftView, BinsView, ListView;

        /// <summary>Once an update, game thread, only while it is switched on.</summary>
        internal static void Update()
        {
            SnowFrame frame = SnowDeep.Now;
            if (frame == null)
            {
                if (_many > 0 && SnowDeepLies.Most < 0.002f)
                    Forget();
                return;
            }

            long started = Perf.Now();
            Walk(frame);
            Fill(frame);
            Listed(frame);
            Perf.Took("update: prints in the snow", started, 0.5);
        }

        /// <summary>At unload.</summary>
        internal static void Reset()
        {
            Forget();
            LeaveAll();
        }

        /// <summary>For the status line, a few words.</summary>
        internal static string Status => _listed.ToString(CultureInfo.InvariantCulture) + " prints near by of " + _many.ToString(CultureInfo.InvariantCulture) + ", " + DriftStatus;

        internal static void Shaders(List<string[]> into)
        {
            string text = ShaderText.Get("Snow3dPrints.hlsl");
            foreach (string name in new[] { "CSStands", "CSSoft", "CSDrift" })
                into.Add(new[] { text, name, "cs_5_0" });
        }

        /// <summary>This part's own rows of the numbers.</summary>
        internal static void Fill(ref SnowNumbers numbers, SnowFrame frame)
        {
            Vector3 way = frame.WayIn(_windLaid);
            float length = (float)Math.Sqrt(way.X * way.X + way.Y * way.Y);
            // (Outside the game nobody has said a wind: the made-up one stays, SnowDeepStubs.Drive.)
            if (_windKnown && length > 0.01f)
                numbers.Wind = new Vector4(way.X / length, way.Y / length, Math.Min(_blows * frame.Drifts, 1f), 0f);
        }

        /// <summary>Once a frame, drawing thread, immediate context, before the game draws: the map is brought up to date with the camera and with what has changed, no more of it than fits its share of the frame. (The numbers on the card are still those of the frame before here, but for the drawing's Step.)</summary>
        internal static void Step(Device device, DeviceContext context, SnowFrame frame)
        {
            Wind(frame);
            HandList(device, context, frame);
            ListAwaited(frame);
            Drifts(device, context, frame, FallShadow.Drawn);
        }

        /// <summary>For the test in the game (PerfRows.cs; game thread): lines of its own.</summary>
        internal static void Test(StringBuilder into)
        {
            into.AppendLine(Status);
            TestWalk(into);
            into.AppendLine("wind that shaped it: goes " + (_windKnown ? _windLaid.ToString() : "not known") + ", strength " + _blows.ToString("0.00", CultureInfo.InvariantCulture));
        }

        /// <summary>All of it on the card is let go of. May be called when there is nothing.</summary>
        internal static void Release()
        {
            ReleaseList();
            ReleaseDrifts();
        }
    }
}
