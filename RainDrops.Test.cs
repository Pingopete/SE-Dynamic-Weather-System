using System;
using System.Globalization;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>The falling drops in a picture drawn outside the game (Sky.Picture): what the game would say of them, made up, and how long the card takes over them.</summary>
    internal static unsafe partial class Sky
    {
        //   TestDropsTrue 1 (with TestRain, how many): the drops are drawn as the loaded settings have them, size, length, distance, brightness and the bending of what is behind them, and not
        //                 the plain ones a picture has always had. With TestTime the card's time for laying everything over the world is said too, the drops in it.
        public static float TestDropsTrue = 0f;

        private static string _fallsSaid = "";
        private static Texture2D _testBehind;
        private static ShaderResourceView _testBehindView;

        // What the game's frame would say of the drops (NoteFalls), from the settings.
        private static void TestFalls(Resolved use, ref Frame frame, Instead instead)
        {
            float snow = MathHelper.Clamp(TestSnow, 0f, 1f), down = MathHelper.Lerp(7.5f, 1.5f, snow);
            instead.StreakBend = null;
            frame.Seen = true;
            frame.Flakes = snow;
            frame.Falls2 = new Vector4(3.7f, 1f, MathHelper.Lerp(Materials.Rain.Length(use, down), Materials.Snow.Length(use, down), snow), use.RainStreakLight);
            frame.FallsUp.W = Materials.Seen(use, snow, m => m.Grows);
            frame.FallsAt.W = Materials.Seen(use, snow, m => m.Far);
            frame.RainWay.W = Materials.Seen(use, snow, m => m.LampLit);
        }

        // The picture so far handed to the pass that lays all over the world, for the drops to bend, and that pass timed (TestTime times over, into a picture of its own).
        private static void TestBehind(Device device, DeviceContext context, Texture2D picture, RenderTargetView target)
        {
            _fallsSaid = "";
            if (TestDropsTrue < 0.5f)
                return;
            TestBehindDone();
            Texture2DDescription d = picture.Description;
            d.BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget;
            _testBehind = new Texture2D(device, d);
            _testBehindView = new ShaderResourceView(device, _testBehind);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            context.CopyResource(picture, _testBehind);
            context.PixelShader.SetShaderResource(13, _testBehindView);
            if (TestTime > 0.5f)
            {
                using (var scrap = new Texture2D(device, d))
                using (var into = new RenderTargetView(device, scrap))
                {
                    context.OutputMerger.SetRenderTargets(into);
                    double ms = TestTook(device, context, () => context.Draw(3, 0));
                    _fallsSaid = string.Format(CultureInfo.InvariantCulture, "\n  laying all over the world: {0:0.000} ms for {1} x {2}", ms, d.Width, d.Height);
                }
            }

            context.OutputMerger.SetRenderTargets(target);
        }

        private static void TestBehindDone()
        {
            Dispose(ref _testBehindView);
            Dispose(ref _testBehind);
        }

        // How long the card takes over something, in milliseconds: done TestTime times over, so that the card's clock is up, with the card waited for before and after; the quickest of five such goes.
        private static double TestTook(Device device, DeviceContext context, Action what)
        {
            int times = Math.Max((int)TestTime, 1);
            double least = double.MaxValue;
            using (var done = new Query(device, new QueryDescription { Type = QueryType.Event }))
            {
                for (int go = 0; go < 5; go++)
                {
                    context.End(done);
                    while (!context.GetData(done, out int before) || before == 0) { device.DeviceRemovedReason.CheckError(); }
                    long began = System.Diagnostics.Stopwatch.GetTimestamp();
                    for (int again = 0; again < times; again++)
                        what();
                    context.End(done);
                    while (!context.GetData(done, out int after) || after == 0) { device.DeviceRemovedReason.CheckError(); }
                    least = Math.Min(least, (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / times);
                }
            }

            return least;
        }
    }
}
