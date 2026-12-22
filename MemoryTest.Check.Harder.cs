using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using Resource = SharpDX.Direct3D11.Resource;

namespace WeatherSurfaces
{
    /// <summary>
    /// The second half of the check of `/ws memory test`, by whoever tried to break it: what does not come one at a time or in the
    /// order hoped for. The drawing thread that does not answer an unload, a device made anew in the middle, a gauge that is not there
    /// or falls silent, slices changed in every frame by the game's own SwapSlice, and hundreds of tests with all of it at random.
    /// </summary>
    internal static partial class MemoryTestCheck
    {
        private static readonly string[] Phases = { "Before", "Look", "Wait", "LookAgain", "Copy", "Compare", "TryNew", "Proof", "ProofLook", "After" };

        private static void Harder(Device device, Harmony harmony)
        {
            Gauge(device);
            Silent();
            int late = Late(harmony);
            int other = OtherDevice();
            GoneDevice();
            int lost = Lost();
            Dice(harmony, out string dice);
            Said.AppendLine("Harder: unloaded while the drawing thread did not answer, its hook gone and slices changed after, " + late + " times; another device in the middle " + other + " times; a device disposed of; the card lost in the middle " + lost + " times; " + dice);
        }

        // The gauge itself: the real call answers for the real card; one that is missing, or a card there is not, is said once and is quiet from then on.
        private static void Gauge(Device device)
        {
            long real = 0;
            using (var factory = new SharpDX.DXGI.Factory1())
                foreach (SharpDX.DXGI.Adapter one in factory.Adapters)
                    using (one)
                        if (real == 0 && one.Description.DedicatedVideoMemory > 1L << 30)
                            real = one.Description.Luid;
            string found = "no card here";
            // (Windows counts for a process only on a card it has a device on, as the game has. Nothing is drawn with this one.)
            Device on = null;
            try { on = real == 0 ? null : new Device(DriverType.Hardware); } catch (SharpDX.SharpDXException) { real = 0; }
            using (on)
                GaugeOf(real, ref found);
            Said.AppendLine("The gauge without a game: the card " + found + "; a missing call and a wrong card are said once and are quiet.");
        }

        private static void GaugeOf(long real, ref string found)
        {
            if (real != 0)
            {
                CardGauge.Use(real);
                CardGauge.Reading now = CardGauge.Read();
                Must(now.There && CardGauge.Broken == null, "the gauge has no answer for the card here: " + CardGauge.Broken);
                Must(now.Size > 1L << 30 && now.Fill > 0 && now.Fill <= now.Size && now.Usable <= now.Size && now.Usable >= CardGauge.UsableOf(now.Size) && now.Room == Math.Max(0, now.Usable - now.Fill), "the gauge's figures do not fit together");
                found = "holds " + now.Fill / Mega + " of " + now.Size / Mega + " MB";
            }

            CardGauge.TestMissing = true;
            try
            {
                CardGauge.Use(12345);
                Must(!CardGauge.Read().There && CardGauge.Broken != null && CardGauge.Broken.Contains("D3DKMTQueryStatistics"), "a missing call is not noticed");
                CardGauge.TestMissing = false;
                Must(!CardGauge.Read().There, "a missing call is tried again");
                Must(GpuMemory.PushedNow(out _) == -1, "with the call missing something is said to be pushed out");
                Must(GpuMemory.Brief().Contains("cannot be read"), "with the call missing the menu says: " + GpuMemory.Brief());
                CardGauge.Use(54321);       // (a card there is not: the call is there and answers with an error)
                Must(!CardGauge.Read().There && CardGauge.Broken != null && CardGauge.Broken.StartsWith("it answered 0x"), "a wrong card: " + CardGauge.Broken);
                CardGauge.Use(real);
                Must(real == 0 || CardGauge.Read().There, "the gauge does not come back with the right card");
            }
            finally
            {
                CardGauge.TestMissing = false;
            }
        }

        // The gauge has nothing to say, from the beginning or from the middle of the copying on: nothing is made anew, the old array is whole.
        private static void Silent()
        {
            Func<KeyValuePair<long, CardGauge.Reading>> made = MemoryTest.TestCard;
            foreach (string from in new[] { "Before", "Copy" })
            {
                bool silent = false;
                MemoryTest.TestCard = () => silent ? new KeyValuePair<long, CardGauge.Reading>(-1, default) : made();
                try
                {
                    var play = new Play { Name = "the gauge falls silent in " + from };
                    play.Each = (at, frame) => silent |= at == from && frame >= 1;
                    List<string> said = Through(play, out double took, null);
                    Must(took <= 90 && !string.Join(" ", said).Contains("cures it"), play.Name + ": " + string.Join(" ", said));
                }
                finally
                {
                    MemoryTest.TestCard = made;
                }
            }
        }

        private static object Texture => Field("m_resource").GetValue(_inner);
        private static object View => Field("m_srv").GetValue(_inner);
        private static void Between() => AccessTools.Method(AccessTools.TypeByName("VRageRender.MyRender11"), "ProcessUpdates").Invoke(null, null);

        private static void Begin(string name, long room = 3000)
        {
            Fresh();
            _clock += 100;
            _pushed = 700 * Mega;
            _room = room;
            _took = new Dictionary<string, double> { [First] = 0.31 };
            string began = MemoryTest.Command("test");
            Must(MemoryTest.Running, name + ": did not begin: " + began);
        }

        // One frame as the game has them: the test's share, the small test's times as the course wants them, the ground's time.
        private static string Frame(Device device)
        {
            MemoryTest.OnFrame(device, new Vector3D(1, 2, 3));
            _device.ImmediateContext.Flush();
            string phase = Phase;
            if (phase == "Copy") _took[First] = 0.021;
            if (phase == "Wait") _room = 2500;
            MemoryTest.Ground(8.0);
            _clock += 0.05;
            if (phase != "Before" && phase != "Wait" && phase != "Proof" && phase != "After") Thread.Sleep(1);
            return phase;
        }

        private static bool Until(string phase, int frames)
        {
            int inIt = 0;
            for (int n = 0; n < 4000 && MemoryTest.Running; n++)
            {
                inIt = Frame(_device) == phase ? inIt + 1 : 0;
                Between();
                if (inIt > frames)
                    return true;
                if (inIt == 0 && n % 3 == 0) Swap(_inner, Any.Next(Slices));
            }

            return false;
        }

        // After the end, whatever it was: what the game holds is alive, belongs together and is what the game put there.
        private static void Right(string name, long pool)
        {
            Must(!MemoryTest.Running, name + ": the test still runs");
            Must(!((Resource)Texture).IsDisposed && !((ShaderResourceView)View).IsDisposed && SameTexture((ShaderResourceView)View, (Resource)Texture), name + ": what the game holds is not alive or not one");
            Whole(name);
            Must(GameTextures.Now == pool, name + ": the game's texture memory is " + GameTextures.Now);
        }

        private static int Late(Harmony harmony)
        {
            int times = 0;
            long pool = GameTextures.Now;
            foreach (string phase in Phases)
            {
                string name = "unloaded without an answer in " + phase;
                Begin(name, phase == "Wait" || phase == "LookAgain" ? 300 : 3000);
                if (!Until(phase, phase == "Proof" ? 5 : 0) && MemoryTest.Running)
                    Must(false, name + ": not reached");
                object texture = Texture, view = View;
                Exception went = null;
                var other = new Thread(() => { try { MemoryTest.Unload("hot reload"); } catch (Exception ex) { went = ex; } });
                other.Start();
                other.Join();
                Must(went == null, name + ": " + went);
                // (The drawing thread has not been round. What it may be reading at this moment has to be there still, and be what it was.)
                Must(ReferenceEquals(texture, Texture) && ReferenceEquals(view, View), name + ": the game's array was exchanged from another thread");
                Must(!((Resource)texture).IsDisposed && !((ShaderResourceView)view).IsDisposed, name + ": what the drawing thread may be drawing with was let go from another thread");
                GameTextures.Restore();
                GroundArrays.Unhooked();
                harmony.UnpatchAll("weather-surfaces-memory-check");
                for (int n = 0; n < 6; n++) Swap(_inner, Any.Next(Slices));
                Whole(name + ", after changes nobody saw");
                Between();          // (now it comes round, long after the plugin has gone)
                Right(name, pool);
                Swap(_inner, 3);
                Whole(name + ", later");
                times++;
                GroundArrays.Apply(harmony);
                GameTextures.Apply();
                GameTextures.Bind(typeof(MadeUpRender));
                while (PerfTrace.NextSaid() != null) { }
            }

            return times;
        }

        // The game's device is another from one frame to the next (its own objects with it: the array is the new device's, which the test cannot know).
        private static int OtherDevice()
        {
            int times = 0;
            long pool = GameTextures.Now;
            using (var second = new Device(DriverType.Warp))
                foreach (bool renewed in new[] { false, true })
                    foreach (string phase in Phases)
                    {
                        string name = "another device in " + phase + (renewed ? ", the array made anew on it" : "");
                        Begin(name, phase == "Wait" || phase == "LookAgain" ? 300 : 3000);
                        Must(Until(phase, 1) || !MemoryTest.Running, name + ": not reached");
                        if (!MemoryTest.Running)
                            continue;
                        Device first = _device;
                        if (renewed)
                        {
                            ((ShaderResourceView)View).Dispose();
                            ((Texture2D)Texture).Dispose();
                            _device = second;
                            Fill(_inner, Slices, _want);
                        }

                        MemoryTest.OnFrame(second, new Vector3D(1, 2, 3));
                        Must(!MemoryTest.Running, name + ": the test goes on with a device that is not its own");
                        MemoryTest.OnFrame(second, new Vector3D(1, 2, 3));
                        Between();
                        Right(name, pool);
                        if (renewed)
                        {
                            ((ShaderResourceView)View).Dispose();
                            ((Texture2D)Texture).Dispose();
                            _device = first;
                            Fill(_inner, Slices, _want);
                        }

                        times++;
                    }

            return times;
        }

        // Its device has been disposed of when the test is to end: no error may come out where the game runs what it was asked to.
        private static void GoneDevice()
        {
            long pool = GameTextures.Now;
            Begin("a device that is gone");
            var gone = new Device(DriverType.Warp);
            MemoryTest.OnFrame(gone, new Vector3D(1, 2, 3));
            gone.ImmediateContext.Dispose();
            gone.Dispose();
            _clock += 2;
            MemoryTest.Command("stop");
            try { Between(); }
            catch (Exception ex) { Must(false, "a device that is gone: an error came out on the game's drawing thread: " + (ex.InnerException ?? ex)); }
            Right("a device that is gone", pool);
        }

        // The card is lost (the driver starts anew) while the test runs: from then on every question fails. No error comes out, the test ends, and what the game holds is its own old one or a whole new one, alive.
        private static int Lost()
        {
            int times = 0;
            Device first = _device;
            long pool = GameTextures.Now;
            foreach (string phase in new[] { "Before", "Look", "Copy", "Compare", "TryNew", "Proof", "ProofLook", "After" })
            {
                string name = "the card lost in " + phase;
                var lost = new Device(DriverType.Warp);
                _device = lost;
                Context(lost);
                Begin(name);
                Must(Until(phase, 0), name + ": not reached");
                using (var wrong = new Device(DriverType.Warp))     // (told to copy what is another device's: that is how to lose one that is made up)
                using (var one = new Texture2D(wrong, Kind(1)))
                using (var two = new Texture2D(wrong, Kind(1)))
                {
                    lost.ImmediateContext.CopyResource(one, two);
                    for (int n = 0; n < 200 && lost.DeviceRemovedReason.Success; n++) { lost.ImmediateContext.Flush(); Thread.Sleep(5); }
                }

                if (lost.DeviceRemovedReason.Success)
                    Must(false, name + ": the made-up card was not lost");
                else
                    times++;
                try
                {
                    for (int n = 0; n < 4000 && MemoryTest.Running; n++)
                    {
                        MemoryTest.OnFrame(lost, new Vector3D(1, 2, 3));
                        MemoryTest.Ground(8.0);
                        _clock += 0.05;
                        Between();
                    }
                }
                catch (Exception ex)
                {
                    Must(false, name + ": an error came out: " + (ex.InnerException ?? ex));
                }

                Must(!MemoryTest.Running, name + ": the test still runs");
                Must(!((Resource)Texture).IsDisposed && !((ShaderResourceView)View).IsDisposed && SameTexture((ShaderResourceView)View, (Resource)Texture), name + ": what the game holds is not alive or not one");
                Must(GameTextures.Now == pool, name + ": the game's texture memory was not put back");
                foreach (KeyValuePair<object, object> one in Arrays.Values)
                {
                    ((ShaderResourceView)Field("m_srv").GetValue(one.Value)).Dispose();
                    ((Texture2D)Field("m_resource").GetValue(one.Value)).Dispose();
                }

                Arrays.Clear();
                _device = first;
                Context(first);
                lost.Dispose();
                while (PerfTrace.NextSaid() != null) { }
            }

            return times;
        }

        // Everything at random: changes in any frame, what is pushed out and the room going up and down, the small test now so now so, and an end of any kind at any moment.
        private static void Dice(Harmony harmony, out string told)
        {
            if (!int.TryParse(Environment.GetEnvironmentVariable("WS_MEMORY_TESTS"), out int tests)) tests = 100;     // (400 were run once, 22 December 2026: all right)
            var ends = new SortedDictionary<string, int>();
            int kept = 0, changes = 0;
            long pool = GameTextures.Now;
            for (int test = 0; test < tests; test++)
            {
                string name = "at random, " + test;
                var dice = new Random(1000 + test);
                Begin(name, dice.Next(3) == 0 ? 300 : 3000);
                if (dice.Next(3) == 0) _took[Second] = 0.3;
                double often = dice.NextDouble() * dice.NextDouble() * 3.0, restless = dice.Next(4) == 0 ? 0.02 : 0;
                string way = new[] { "none", "none", "stop", "world", "unload", "late", "replaced", "error", "device" }[dice.Next(9)];
                string at = Phases[dice.Next(4) == 0 ? dice.Next(Phases.Length) : dice.Next(4, Phases.Length)];
                int into = dice.Next(6), seen = 0;
                object was = Texture;
                bool done = false, late = false;
                MemoryTest.TestFailAt = way == "error" ? at : null;
                for (int frame = 0; frame < 4000 && MemoryTest.Running; frame++)
                {
                    string phase = Frame(_device);
                    if (dice.NextDouble() < restless) _pushed = dice.Next(0, 900) * Mega;
                    if (dice.NextDouble() < restless) _room = dice.Next(0, 4000);
                    if (dice.NextDouble() < restless) _took[First] = dice.Next(2) == 0 ? 0.3 : 0.02;
                    for (double n = often; n > dice.NextDouble(); n--) { Swap(_inner, dice.Next(Slices)); changes++; }
                    if (dice.Next(40) == 0) Whole(name + ", on the way");
                    if (!done && phase == at && ++seen > into)
                    {
                        done = true;
                        _clock += 2;
                        switch (way)
                        {
                            case "stop": MemoryTest.Command("stop"); break;
                            case "world": MemoryTest.Update(false); break;
                            case "unload":
                                // (It asks, and the drawing thread comes round while it waits.)
                                var waits = new Thread(() => MemoryTest.Unload("unload"));
                                waits.Start();
                                while (!waits.Join(1)) Between();
                                break;
                            case "late":
                                var other = new Thread(() => MemoryTest.Unload("hot reload"));
                                other.Start();
                                other.Join();
                                GameTextures.Restore();
                                GroundArrays.Unhooked();
                                harmony.UnpatchAll("weather-surfaces-memory-check");
                                Swap(_inner, dice.Next(Slices));
                                Swap(_inner, dice.Next(Slices));
                                late = true;
                                break;
                            case "replaced":
                                ((ShaderResourceView)View).Dispose();
                                ((Texture2D)Texture).Dispose();
                                Fill(_inner, Slices, _want);
                                break;
                            case "device":
                                using (var second = new Device(DriverType.Warp))
                                    MemoryTest.OnFrame(second, new Vector3D(1, 2, 3));
                                break;
                        }
                    }

                    Between();
                }

                MemoryTest.TestFailAt = null;
                Right(name + " (" + way + " in " + at + ")", pool);
                if (!ReferenceEquals(was, Texture)) kept++;
                string end = !done && way != "error" ? "to the end" : way;
                ends[end] = ends.TryGetValue(end, out int n2) ? n2 + 1 : 1;
                if (late)
                {
                    GroundArrays.Apply(harmony);
                    GameTextures.Apply();
                    GameTextures.Bind(typeof(MadeUpRender));
                }

                while (PerfTrace.NextSaid() != null) { }
                if (_failed > 12) break;
            }

            told = tests + " tests at random (" + string.Join(", ", ends.Select(e => e.Key + " " + e.Value)) + "; " + kept + " ended with another array than they began with, " + changes.ToString(CultureInfo.InvariantCulture) + " slices changed by the game's own SwapSlice).";
        }

        // As the game changes a slice: MyDynamicFileArrayTexture.Load asks for SwapSlice, which asks for AddSlice. (Whether the hook is reached that way as well.)
        private static void Swap(object inner, int slice)
        {
            FieldInfo paths = Field("m_subresourceTextures");
            var list = (IList)paths.GetValue(inner);
            if (list == null)
            {
                list = (IList)Activator.CreateInstance(paths.FieldType);
                object none = Activator.CreateInstance(paths.FieldType.GetGenericArguments()[0]);
                for (int n = 0; n < Slices; n++) list.Add(none);
                paths.SetValue(inner, list);
            }

            object from = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(_innerType);
            using (var texture = new Texture2D(_device, Kind(1)))
            {
                byte[] bytes = Noise();
                Write(texture, 0, 1, bytes);
                Field("m_resource").SetValue(from, texture);
                AccessTools.DeclaredMethod(_innerType, "SwapSlice").Invoke(inner, new[] { slice, "made up", from });
                _want[slice] = bytes;
            }
        }
    }
}
