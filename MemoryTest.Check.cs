using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using Resource = SharpDX.Direct3D11.Resource;

namespace WeatherSurfaces
{
    /// <summary>
    /// The check of the gauge's rule, the game texture memory and `/ws memory test`, without the game: tools\memory-test-check.ps1.
    /// The arrays are the game's own classes (VRage.Render11), their slices are changed by the game's own code, and what the plugin
    /// does with them is the very code that runs in the game; made up are only the clock, the card's fill and what lies where.
    /// </summary>
    internal static partial class MemoryTestCheck
    {
        private static readonly StringBuilder Said = new StringBuilder();
        private static int _failed;

        private static void Must(bool ok, string what)
        {
            if (ok) return;
            _failed++;
            Said.AppendLine("  WRONG: " + what);
        }

        // In place of MyRender11: the same shape, a struct in a static field.
        internal struct MadeUpSettings { public int Before; public ulong ResourceStreamingPool; public int After; }
        internal static class MadeUpRender { internal static MadeUpSettings Settings; }

        internal static string Run(bool card, string folder)
        {
            Said.Clear();
            _failed = 0;
            try
            {
                string content = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(AccessTools.TypeByName("VRageRender.MyRender11").Assembly.Location)) ?? "", "Content");
                Directory.CreateDirectory(folder);
                if (!VRage.FileSystem.MyFileSystem.IsInitialized)
                    VRage.FileSystem.MyFileSystem.Init(content, Path.Combine(folder, "user"), "Mods", null, null);
                PropertyInfo log = typeof(VRage.Utils.MyLog).GetProperty("Default");
                if (log.GetValue(null, null) == null)
                    log.GetSetMethod(true).Invoke(null, new[] { Activator.CreateInstance(typeof(VRage.Utils.MyLog), new object[] { false }) });
                PropertyInfo platform = AccessTools.Property(typeof(VRage.MyVRage), "Platform");
                if (platform.GetValue(null, null) == null)
                    platform.GetSetMethod(true).Invoke(null, new[] { new Nobody(platform.PropertyType).GetTransparentProxy() });
                Rule();
                Pool();
                Holders();
                using (var device = new Device(card ? DriverType.Hardware : DriverType.Warp))
                {
                    Said.AppendLine("Device: " + (card ? "the graphics card" : "the processor (WARP)"));
                    Tests(device, folder);
                    if (card) Pressed(device);
                }
            }
            catch (Exception ex)
            {
                _failed++;
                Said.AppendLine("  STOPPED: " + ex);
            }

            Said.AppendLine(_failed == 0 ? "MEMORY TEST CHECK PASSED" : "MEMORY TEST CHECK FAILED (" + _failed + ")");
            return Said.ToString();
        }

        // ---- the log's rule --------------------------------------------------------------------------------------------------

        private static void Rule()
        {
            const long mb = 1 << 20;
            var card = new CardGauge.Reading { There = true, Fill = 13900 * mb, Usable = 13980 * mb, Size = 15977 * mb };
            List<int> At(Func<int, long> pushed, int seconds, List<string> lines = null)
            {
                var rule = new GpuMemory.PushedOut();
                var said = new List<int>();
                for (int s = 0; s < seconds; s++)
                    if (rule.Take(1000 + s, pushed(s) * mb, card) is string line)
                    {
                        said.Add(s);
                        lines?.Add(line);
                    }

                return said;
            }

            void Same(List<int> got, string what, params int[] want) => Must(got.SequenceEqual(want), what + ": said at " + string.Join(",", got) + ", not at " + string.Join(",", want));

            var texts = new List<string>();
            Same(At(s => 0, 300), "nothing pushed out");
            Same(At(s => 99, 300), "under 100 MB");
            Same(At(s => s % 10 < 3 ? 500 : 0, 300), "spells of two seconds");
            Same(At(s => s >= 10 && s < 200 ? 600 : 5, 300, texts), "once out, once back", 13, 203);
            Same(At(s => s >= 10 && s < 20 ? 600 : 5, 300), "back within the minute: said when it is up", 13, 73);
            var often = At(s => s / 10 % 2 == 1 ? 600 : 0, 1200);
            for (int n = 1; n < often.Count; n++)
                Must(often[n] - often[n - 1] >= 60, "two lines within a minute, at " + often[n - 1] + " and " + often[n]);
            Must(texts.Count == 2 && texts[0].Contains("0.59 GB") && texts[1].Contains("190 s"), "the texts: " + string.Join(" / ", texts));
            Said.AppendLine("The log's rule: 3 s, one line a minute.");
            foreach (string line in texts)
                Said.AppendLine("    Video memory: " + line);
        }

        // ---- the game's texture memory ---------------------------------------------------------------------------------------

        private static void Pool()
        {
            const ulong gb = 1UL << 30;
            int was = WeatherState.GameTextureMemory;
            ulong Now() => MadeUpRender.Settings.ResourceStreamingPool;
            void Frame(int step, ulong want, string what)
            {
                WeatherState.GameTextureMemory = step;
                GameTextures.OnFrame();
                Must(Now() == want, what + ": " + Now() + " in place of " + want);
            }

            try
            {
                GameTextures.Apply();       // (starts afresh; whether it finds the game's own is seen below)
                GameTextures.Bind(typeof(MadeUpRender));
                ulong own = 8812UL << 20;
                MadeUpRender.Settings = new MadeUpSettings { Before = 1234, ResourceStreamingPool = own, After = 5678 };
                Frame(0, own, "top step");
                Frame(1, own - gb, "1 GB less");
                Frame(1, own - gb, "1 GB less, the next frame");
                Frame(2, own - 2 * gb, "2 GB less");
                Frame(1, own - gb, "back to 1 GB less");
                Frame(0, own, "back to the game's own");
                Frame(2, own - 2 * gb, "2 GB less again");
                MadeUpRender.Settings.ResourceStreamingPool = 6 * gb;       // the game sets its settings anew
                Frame(2, 4 * gb, "the game set 6 GB meanwhile");
                Must(GameTextures.Own == (long)(6 * gb), "the game's own value is remembered");
                Frame(0, 6 * gb, "and back to those 6 GB");
                MadeUpRender.Settings.ResourceStreamingPool = 5 * gb;
                Frame(0, 5 * gb, "top step leaves what the game sets alone");
                MadeUpRender.Settings.ResourceStreamingPool = 3 * gb;
                Frame(2, 2 * gb, "never under 2 GB");
                MadeUpRender.Settings.ResourceStreamingPool = gb;
                Frame(2, gb, "a game that has less by itself is left alone");
                MadeUpRender.Settings.ResourceStreamingPool = own;
                Frame(1, own - gb, "1 GB less");
                GameTextures.TestLess((long)(2 * gb));
                Must(Now() == own - 3 * gb, "the test lowers it further at once");
                Frame(1, own - 3 * gb, "and it stays so");
                GameTextures.TestLess(0);
                Must(Now() == own - gb, "and the test gives it back at once");
                GameTextures.Restore();
                Must(Now() == own, "unloading puts the game's value back");
                Frame(2, own, "after unloading nothing touches it");
                GameTextures.TestLess((long)gb);
                Must(Now() == own, "nor does the test");
                Must(MadeUpRender.Settings.Before == 1234 && MadeUpRender.Settings.After == 5678, "only that one number is written");

                // The game's own: is it there, and of the shape expected.
                Type render = AccessTools.TypeByName("VRageRender.MyRender11");
                Must(render != null, "the game's MyRender11 was not found");
                GameTextures.Bind(render);
                string read;
                try { read = "read as " + GameTextures.Now + " (no game: nothing set)"; }
                catch (Exception ex) { read = "found; not read without the game (" + (ex.InnerException ?? ex).GetType().Name + ")"; }
                Said.AppendLine("The game's texture memory: both ways, live, back on unload. The game's own number: " + read + ".");
            }
            finally
            {
                WeatherState.GameTextureMemory = was;
            }
        }

        // ---- who holds a view or a texture in the game's drawing code --------------------------------------------------------

        // Every field in VRage.Render11 that can hold a view for longer than a call, read and judged one by one: the array's view can only
        // come to be in those marked with a word here. A field that is not on this list (the game was updated) fails the check.
        private static readonly string[] Holding =
        {
            "MyFileArrayTexture.m_srv",         // the one that is exchanged
            "MyCommonStage.m_srvs",             // only compared with, by reference, to tell whether to bind anew; Direct3D keeps what is bound
        };

        private static void Holders()
        {
            Assembly game = AccessTools.TypeByName("VRageRender.MyRender11").Assembly;
            Type array = AccessTools.TypeByName("VRage.Render11.Resources.Internal.MyFileArrayTexture");
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            Type[] types;
            try { types = game.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

            // 1. The methods that write the array's two fields, and that change its slices.
            FieldInfo resource = AccessTools.Field(array, "m_resource"), srv = AccessTools.Field(array, "m_srv");
            MethodInfo add = AccessTools.DeclaredMethod(array, "AddSlice");
            var views = new List<string>();
            foreach (Type t in types)
                foreach (FieldInfo f in t.GetFields(all))
                    if (Holds(f.FieldType))
                        views.Add(t.Name + "." + f.Name);
            var writes = new SortedSet<string>();
            var reads = new SortedSet<string>();
            var adds = new SortedSet<string>();
            var takes = new SortedSet<string>();        // methods that ask anything for its .Srv and then store a view in a field
            var asks = new SortedSet<string>();
            int bodies = 0, general = 0;
            var named = new HashSet<int> { resource.MetadataToken, srv.MetadataToken, add.MetadataToken };
            foreach (Type t in types)
                if (AccessTools.DeclaredProperty(t, "Srv")?.GetGetMethod(true) is MethodInfo get)
                    named.Add(get.MetadataToken);
            var failures = new List<string>();
            foreach (Type t in types)
                foreach (MethodBase m in t.GetMethods(all).Cast<MethodBase>().Concat(t.GetConstructors(all)))
                {
                    if (m.GetMethodBody() == null)
                        continue;
                    List<KeyValuePair<System.Reflection.Emit.OpCode, object>> body;
                    try { body = PatchProcessor.ReadMethodBody(m).ToList(); bodies++; }
                    catch (NotSupportedException)
                    {
                        // (A method for any type, which cannot be read whole: none of what matters here is so much as named in it.)
                        general++;
                        byte[] il = m.GetMethodBody().GetILAsByteArray();
                        for (int n = 0; n + 4 <= il.Length; n++)
                            if (named.Contains(BitConverter.ToInt32(il, n)))
                                failures.Add(t.FullName + "." + m.Name);
                        continue;
                    }
                    bool asksSrv = false, stores = false;
                    foreach (KeyValuePair<System.Reflection.Emit.OpCode, object> one in body)
                    {
                        if (one.Value is FieldInfo f)
                        {
                            bool store = one.Key == System.Reflection.Emit.OpCodes.Stfld || one.Key == System.Reflection.Emit.OpCodes.Stsfld;
                            if (f == resource || f == srv)
                                (store || one.Key == System.Reflection.Emit.OpCodes.Ldflda ? writes : reads).Add(m.Name);
                            stores |= store && Holds(f.FieldType);
                        }
                        else if (one.Value is MethodInfo called)
                        {
                            if (called == add) adds.Add(m.Name);
                            asksSrv |= called.Name == "get_Srv";
                        }

                        stores |= one.Key == System.Reflection.Emit.OpCodes.Stelem_Ref || one.Key == System.Reflection.Emit.OpCodes.Stelem;
                    }

                    if (asksSrv) asks.Add(t.Name + "." + m.Name);
                    if (asksSrv && stores) takes.Add(t.Name + "." + m.Name);
                }

            Must(failures.Count == 0, "general methods that name the array's texture or a view: " + string.Join("; ", failures));
            Must(writes.IsSubsetOf(new[] { "OnDeviceInit", "OnDeviceEnd", "Dispose", "DisposeTextures", "Destroy", "Release" }), "the array's fields are written in " + string.Join(", ", writes));
            Must(adds.IsSubsetOf(new[] { "AddSlices", "SwapSlice", "OnDeviceInit" }), "slices are changed from " + string.Join(", ", adds));
            Said.AppendLine("The game's code (" + bodies + " methods read, " + general + " general ones looked through):");
            Said.AppendLine("    fields that can hold a view: " + string.Join(", ", views));
            Said.AppendLine("    the array's texture and view: written in " + string.Join(", ", writes) + "; read in " + string.Join(", ", reads) + "; slices changed in " + string.Join(", ", adds));
            Said.AppendLine("    asks something for its view: " + string.Join(", ", asks));
            Said.AppendLine("    asks for a view and stores something: " + string.Join(", ", takes));
            Must(takes.IsSubsetOf(Storing), "asks for a view, stores something and has not been looked at: " + string.Join(", ", takes.Except(Storing)));
            foreach (string one in Holding)
                Must(views.Contains(one), one + " is not there any more");
            foreach (string one in views)
                Must(Array.IndexOf(Holding, one) >= 0 || Array.IndexOf(OwnOnly, one) >= 0, "a field that may hold a view and has not been looked at: " + one);
        }

        // The others: a view of the object's own texture, or one handed in that is no file array's. Looked at one by one, 22 December 2026.
        private static readonly string[] OwnOnly =
        {
            "MyBackbuffer.m_srv", "MyTextureInternal.m_srv", "MyCustomTextureFormat.m_srv", "MyDepthStencilSrv.<Srv>k__BackingField", "MyGeneratedTexture.m_srv",
            "MyGeneratedTextureFromPattern.m_srv", "MySrvBuffer.m_srv", "MySrvUavBuffer.m_srv",
            "MyArraySubresourceSrv.<Srv>k__BackingField", "MyArrayTextureResource.<Srv>k__BackingField",    // the arrays it draws into (shadows, probes)
            "MySrvWrapper.<Srv>k__BackingField",                                                            // the video player's picture
            "MyFileTexture.m_srv", "MyFileTexture.m_currentSrv", "<>c__DisplayClass71_0.oldSrv",            // single files, or the stand-in for one not loaded
            "MyCommonStage.m_tmpSrvs",                                                                      // written afresh by SetSrvs just before it binds them
        };

        // The methods that ask anything for its view and store something: read one by one, the same day. (The first keeps the format; the two of MyCommonStage bind.)
        private static readonly string[] Storing = { "MyBillboardRenderer.AddBatch", "MyCommonStage.SetSrv", "MyCommonStage.SetSrvs", "MyFileTexture.SetCheckerTexture", "MyFileTexture.SwapResources", "MySrvWrapper..ctor" };

        private static bool Holds(Type t)
        {
            if (typeof(ShaderResourceView).IsAssignableFrom(t))
                return true;
            if (t.HasElementType)
                return Holds(t.GetElementType());
            return t.IsGenericType && t.GetGenericArguments().Any(a => !a.IsGenericParameter && a != t && Holds(a));
        }

        // ---- the test itself -------------------------------------------------------------------------------------------------

        private const int Side = 256, Mips = 9, Slices = 26;
        private const long Mega = 1L << 20;
        private static double _clock;
        private static long _pushed, _room;
        private static Dictionary<string, double> _took;        // what the small test is to say of each
        private static Device _device;
        private static byte[][] _want;                          // what each slice of the first array is to hold
        private static object _outer, _inner;
        private static Type _innerType;
        private static readonly Random Any = new Random(5);

        private static void Tests(Device device, string folder)
        {
            _device = device;
            _innerType = AccessTools.TypeByName("VRage.Render11.Resources.Internal.MyFileArrayTexture");
            var harmony = new Harmony("weather-surfaces-memory-check");
            Directory.CreateDirectory(folder);
            GroundArrays.Apply(harmony);
            Must(GroundArrays.CanRemake, "the game's arrays were not found as expected");
            GameTextures.Apply();
            GameTextures.Bind(typeof(MadeUpRender));
            MadeUpRender.Settings.ResourceStreamingPool = 8812UL << 20;
            Context(device);
            TinyTest.Prepare();
            for (int n = 0; n < 600 && !TinyTest.Ready; n++) Thread.Sleep(50);
            try
            {
                MemoryTest.TestClock = () => _clock;
                MemoryTest.TestFolder = folder;
                MemoryTest.TestArrays = ArraysNow;
                MemoryTest.TestCard = () => new KeyValuePair<long, CardGauge.Reading>(_pushed, new CardGauge.Reading { There = true, Card = 9000 * Mega, Main = _pushed, Size = 15977 * Mega, Usable = 14000 * Mega, Fill = (14000 - _room) * Mega });
                MemoryTest.TestTiny = (name, took) =>
                {
                    Must(!double.IsNaN(took), "the small test gave no time for " + name);
                    return _took.TryGetValue(name, out double t) ? t : 0.02;
                };

                Plays();
                Breaks();
                Harder(device, harmony);
                Real(device);
            }
            finally
            {
                harmony.UnpatchAll("weather-surfaces-memory-check");
                GroundArrays.Unhooked();
                MemoryTest.TestClock = null;
                MemoryTest.TestArrays = null;
                MemoryTest.TestCard = null;
                MemoryTest.TestTiny = null;
            }
        }

        private const string First = "the ground's colours", Second = "the ground's bumps and gloss";

        // The small test for real, with nothing in its place: that it answers, for each kind of texture.
        private static void Real(Device device)
        {
            using (var one = new Texture2D(device, new Texture2DDescription { Width = 512, Height = 512, MipLevels = 1, ArraySize = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource }))
            using (var block = new Texture3D(device, new Texture3DDescription { Width = 64, Height = 64, Depth = 64, MipLevels = 1, Format = Format.R8G8B8A8_UNorm, BindFlags = BindFlags.ShaderResource }))
            using (var none = new Texture2D(device, new Texture2DDescription { Width = 64, Height = 64, MipLevels = 1, ArraySize = 1, Format = Format.R32_UInt, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource }))
            using (var tiny = new TinyTest(device, new List<TinyTest.Look> { new TinyTest.Look { Name = "one", Texture = one }, new TinyTest.Look { Name = "stack", View = (ShaderResourceView)Field("m_srv").GetValue(_inner) },
                new TinyTest.Look { Name = "block", Texture = block }, new TinyTest.Look { Name = "whole numbers", Texture = none } }))
            {
                for (int n = 0; n < 2000 && !tiny.Step(device.ImmediateContext); n++) { device.ImmediateContext.Flush(); Thread.Sleep(1); }
                for (int n = 0; n < 3; n++)
                    Must(tiny.Took(n) > 0.0 && tiny.Looks[n].Took.Count == TinyTest.Times, "the small test has no answer for " + tiny.Looks[n].Name + " (" + tiny.Looks[n].Took.Count + ")");
                Must(tiny.Looks[3].Kind == -1, "a texture of whole numbers is left out");
                Said.AppendLine("The small test itself: " + string.Join(", ", tiny.Looks.Take(3).Select((l, n) => l.Name + " " + tiny.Took(n).ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + " ms")));
            }
        }

        private sealed class Play
        {
            internal string Name;
            internal long Room = 3000, Pushed = 700;                    // MB, as it begins
            internal double Before = 8.1, After = 2.4;                  // the ground's ms, before and once an array is in its place
            internal string[] OutFirst = { First };
            internal bool NewIsOut, NoGame;
            internal long RoomWhenLowered = -1;                         // MB; -1: lowering makes none
            internal bool BackWhenLowered;
            internal long PushedInCopy;
            internal bool Kept, Changes = true;
            internal string[] Says;
            internal Action<string, int> Each;                          // (phase, frame in it)
        }

        /// <summary>In place of the PC the game asks after as its settings wake: every question has nought for an answer, or another such.</summary>
        private sealed class Nobody : System.Runtime.Remoting.Proxies.RealProxy
        {
            internal Nobody(Type of) : base(of) { }

            public override System.Runtime.Remoting.Messaging.IMessage Invoke(System.Runtime.Remoting.Messaging.IMessage message)
            {
                var call = (System.Runtime.Remoting.Messaging.IMethodCallMessage)message;
                Type back = ((MethodInfo)call.MethodBase).ReturnType;
                object answer = back == typeof(void) ? null : back.IsInterface && !back.IsGenericType ? new Nobody(back).GetTransparentProxy() : back.IsValueType ? Activator.CreateInstance(back) : null;
                return new System.Runtime.Remoting.Messaging.ReturnMessage(answer, null, 0, call.LogicalCallContext, call);
            }
        }

        private static string Phase => AccessTools.Field(typeof(MemoryTest), "_phase").GetValue(null).ToString();

        private static void Plays()
        {
            var plays = new[]
            {
                new Play { Name = "nothing out", OutFirst = new string[0], Pushed = 10, Says = new[] { "all where they should be", "Next to nothing" } },
                new Play { Name = "one out, room, cured", Kept = true, Says = new[] { "8.1 to 2.4 ms", "cures it" } },
                new Play { Name = "one out, room, not cured", After = 8.0, Kept = true, Says = new[] { "hardly changed" } },
                new Play { Name = "two out, room", OutFirst = new[] { First, Second }, Kept = true, Says = new[] { "Made anew: " + First + ", " + Second, "cures it" } },
                new Play { Name = "no room, room by lowering", Room = 300, RoomWhenLowered = 2500, Kept = true, Says = new[] { "cures it", "is back at 8.61 GB" } },
                new Play { Name = "no room at all", Room = 300, Says = new[] { "not enough room", "is back at 8.61 GB" } },
                new Play { Name = "no room, back by itself", Room = 300, RoomWhenLowered = 2500, BackWhenLowered = true, Says = new[] { "came back by themselves", "8.1 to 2.4 ms" } },
                new Play { Name = "the new one lands outside too", NewIsOut = true, Says = new[] { "landed in the PC's memory" } },
                new Play { Name = "the copying pushes others out", PushedInCopy = 400, Says = new[] { "could not be made anew" } },
            };
            foreach (Play play in plays)
            {
                List<string> said = Through(play, out double took, null);
                Must(took <= 90.0, play.Name + ": took " + took + " s");
                string whole = string.Join(" ", said);
                foreach (string want in play.Says)
                    Must(whole.Contains(want), play.Name + ": does not say \"" + want + "\"");
                Must(!whole.Contains("ended early"), play.Name + ": ended early");
                Said.AppendLine("  " + play.Name + " (" + took.ToString("0") + " s)");
                foreach (string line in said)
                    Said.AppendLine("      " + line);
            }

            Said.AppendLine("The table of the last but one whole cure: " + _keptTable);
        }

        private static string _keptTable;

        // Cut short in every phase, in every way: the old array is in its place, whole, and the game's texture memory its own.
        private static void Breaks()
        {
            string[] phases = { "Before", "Look", "Wait", "LookAgain", "Copy", "Compare", "TryNew", "Proof", "ProofLook", "After" };
            int cut = 0;
            foreach (string way in new[] { "error", "unload", "stop", "world", "replaced" })
                foreach (string phase in phases)
                {
                    if (way == "replaced" && (phase == "Before" || phase == "Look" || phase == "Wait" || phase == "LookAgain" || phase == "After"))
                        continue;
                    var play = new Play { Name = way + " in " + phase, Room = 300, RoomWhenLowered = 2500 };
                    bool done = false;
                    object own = null;
                    play.Each = (at, frame) =>
                    {
                        if (done || at != phase)
                            return;
                        done = true;
                        switch (way)
                        {
                            case "unload":
                                Exception went = null;
                                var other = new Thread(() => { try { MemoryTest.Unload("unload"); } catch (Exception ex) { went = ex; } });
                                other.Start();
                                other.Join();
                                Must(went == null, play.Name + ": " + went);
                                break;
                            case "stop":
                                _clock += 2;
                                MemoryTest.Command("stop");
                                break;
                            case "world":
                                _clock += 2;
                                MemoryTest.Update(false);
                                break;
                            case "replaced":
                                // (What MyDynamicFileArrayTexture.DisposeTextures and OnDeviceInit do: the two in use are disposed, and others made.)
                                ((ShaderResourceView)Field("m_srv").GetValue(_inner)).Dispose();
                                ((Texture2D)Field("m_resource").GetValue(_inner)).Dispose();
                                Fill(_inner, Slices, _want);
                                own = Field("m_resource").GetValue(_inner);
                                break;
                        }
                    };
                    MemoryTest.TestFailAt = way == "error" ? phase : null;
                    List<string> said = Through(play, out double took, way == "replaced" ? null : way);
                    MemoryTest.TestFailAt = null;
                    if (way == "error" || done)
                        cut++;
                    else
                        Must(false, play.Name + ": the phase was never reached");
                    if (way == "replaced")
                        Must(ReferenceEquals(own, Field("m_resource").GetValue(_inner)) || _madeAgain, play.Name + ": the game's own new array is not in place");
                    else
                        Must(string.Join(" ", said).Contains("ended early"), play.Name + ": does not say that it ended early: " + string.Join(" ", said));
                }

            Said.AppendLine("Cut short " + cut + " times, by an error, an unload, a stop, the world left and the game's own renewal, in every phase: array and texture memory right each time.");
        }

        private static bool _madeAgain;

        // One test from beginning to end, frame by frame; then everything about the array is looked at.
        private static List<string> Through(Play play, out double took, string cut)
        {
            Fresh();
            while (PerfTrace.NextSaid() != null) { }
            _clock += 100;
            _pushed = play.Pushed * Mega;
            _room = play.Room;
            _took = new Dictionary<string, double>();
            foreach (string name in play.OutFirst) _took[name] = 0.31;
            object wasResource = Field("m_resource").GetValue(_inner), wasView = Field("m_srv").GetValue(_inner);
            long pool = GameTextures.Now;
            string began = MemoryTest.Command("test");
            Must(MemoryTest.Running, play.Name + ": did not begin: " + began);
            double start = _clock;
            var shown = new List<Resource>();
            string lastPhase = "";
            MethodInfo updates = AccessTools.Method(AccessTools.TypeByName("VRageRender.MyRender11"), "ProcessUpdates");
            int inPhase = 0, changed = 0;
            object first = Slot(First).Inner;
            for (int frame = 0; frame < 4000 && MemoryTest.Running; frame++)
            {
                MemoryTest.OnFrame(_device, new Vector3D(1, 2, 3));
                _device.ImmediateContext.Flush();
                string phase = Phase;
                inPhase = phase == lastPhase ? inPhase + 1 : 0;
                lastPhase = phase;
                bool isNew = !ReferenceEquals(Field("m_resource").GetValue(_inner), wasResource);
                if (MemoryTest.Running)
                {
                    if (phase == "Copy" && play.PushedInCopy > 0 && inPhase == 2) _pushed += play.PushedInCopy * Mega;
                    if (phase == "Copy" && play.NewIsOut) _took[First] = 0.29;
                    else if (phase == "Copy") _took[Remaking] = 0.021;
                    if (phase == "Wait" && inPhase == 20)
                    {
                        Must(GameTextures.Now == pool - 2 * GameTextures.Gb, play.Name + ": the game's texture memory was not lowered");
                        if (play.RoomWhenLowered >= 0) _room = play.RoomWhenLowered;
                        if (play.BackWhenLowered) { _took.Clear(); play = Copy(play); play.Before = play.After; }
                    }

                    MemoryTest.Ground(isNew || play.BackWhenLowered && _took.Count == 0 ? play.After : play.Before);

                    // The game changes a slice now and then, as it does when a planet's materials change: after the frame, with its own code.
                    if (play.Changes && (phase == "Copy" || phase == "Compare" || phase == "TryNew" || phase == "Proof" || phase == "ProofLook") && inPhase % 3 == 0)
                    {
                        Change(first, Any.Next(Slices));
                        changed++;
                    }

                    // (What is in place is whole at every moment.)
                    if (isNew && inPhase % 20 == 0)
                        Whole(play.Name + ", while in place");
                }

                play.Each?.Invoke(phase, inPhase);
                updates.Invoke(null, null);     // (as the game does between frames: what was asked of its drawing thread)
                _clock += 0.05;
                if (phase == "Look" || phase == "LookAgain" || phase == "Compare" || phase == "TryNew" || phase == "ProofLook") Thread.Sleep(1);
            }

            took = _clock - start;
            Must(!MemoryTest.Running, play.Name + ": never ended");
            var said = new List<string>();
            for (int n = 0; n < 200; n++)
            {
                string line = PerfTrace.NextSaid();
                if (line != null) { said.Add(line); n = 0; }
                if (said.Count > 0 && said[said.Count - 1].StartsWith("Table:")) break;
                Thread.Sleep(10);
            }

            Must(said.Count > 1 && said[said.Count - 1].StartsWith("Table:"), play.Name + ": no table");
            object nowResource = Field("m_resource").GetValue(_inner), nowView = Field("m_srv").GetValue(_inner);
            if (play.Kept)
            {
                Must(!ReferenceEquals(nowResource, wasResource) && !ReferenceEquals(nowView, wasView), play.Name + ": the new array is not in place");
                Must(((Resource)wasResource).IsDisposed && ((ShaderResourceView)wasView).IsDisposed, play.Name + ": the old array was not let go");
                _keptTable = "\n" + (MemoryTest.LastFile == null ? "" : File.ReadAllText(MemoryTest.LastFile));
            }
            else if (cut != null || play.Each == null)
            {
                bool proven = !ReferenceEquals(nowResource, wasResource) && ((Resource)wasResource).IsDisposed;
                Must(proven ? cut != null : ReferenceEquals(nowResource, wasResource) && ReferenceEquals(nowView, wasView), play.Name + ": the old array is not in its place");
                Must(!proven || play.Name.EndsWith("After") || play.Name.Contains("unload"), play.Name + ": a new array that was not proven was left");
            }

            _madeAgain = play.Name.StartsWith("replaced", StringComparison.Ordinal) && !((Resource)nowResource).IsDisposed;
            Must(!((Resource)nowResource).IsDisposed && !((ShaderResourceView)nowView).IsDisposed, play.Name + ": the array in place was disposed");
            Must(ReferenceEquals(((ShaderResourceView)nowView).Tag, nowResource) || SameTexture((ShaderResourceView)nowView, (Resource)nowResource), play.Name + ": the view is not of the texture");
            Whole(play.Name);
            Must(GameTextures.Now == pool, play.Name + ": the game's texture memory was not put back");
            Must(!PerfTrace.On, play.Name + ": the recording goes on");
            // Another change after the end goes to the array in place and nowhere else, and does no harm.
            Change(first, 1);
            Whole(play.Name + ", after a change that came later");
            return said;
        }

        private static Play Copy(Play p) => (Play)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(p, null);
        private static string Remaking => (string)AccessTools.Field(typeof(MemoryTest), "_remaking").GetValue(null) ?? First;

        private static bool SameTexture(ShaderResourceView view, Resource texture)
        {
            using (Resource of = view.Resource)
                return of.NativePointer == texture.NativePointer;
        }

        // The real thing on the real card, in half a minute: three arrays of the ground's size, the card filled up beside them until some of it is pushed out, the
        // gauge and the small test asked; then the room given back but for what an array out still is, and that one made anew by the plugin's own code.
        private static void Pressed(Device device)
        {
            DeviceContext c = device.ImmediateContext;
            long luid;
            Adapter3 adapter;
            using (var dxgi = device.QueryInterface<SharpDX.DXGI.Device>())
            using (Adapter one = dxgi.Adapter)
            {
                luid = one.Description.Luid;
                adapter = one.QueryInterface<Adapter3>();
            }

            CardGauge.Use(luid);
            long Pushed(out CardGauge.Reading card)
            {
                card = CardGauge.Read();
                return card.Main - adapter.QueryVideoMemoryInfo(0, MemorySegmentGroup.NonLocal).CurrentUsage;
            }

            string Of(string when)
            {
                long pushed = Pushed(out CardGauge.Reading g);
                return "    " + when.PadRight(34) + "DXGI: " + adapter.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local).CurrentUsage / Mega + " on the card, " + adapter.QueryVideoMemoryInfo(0, MemorySegmentGroup.NonLocal).CurrentUsage / Mega
                    + " shared. Windows: " + g.Card / Mega + " on the card, " + g.Main / Mega + " in the PC (pushed out " + pushed / Mega + "); the card holds " + g.Fill / Mega + " of " + g.Size / Mega + ", room " + g.Room / Mega;
            }

            void Settle() { using (var q = new Query(device, new QueryDescription { Type = QueryType.Event })) { c.End(q); c.Flush(); while (!c.GetData(q, AsynchronousFlags.None, out int _)) Thread.Sleep(1); } }
            double[] Small(params GroundArrays.Slot[] of)
            {
                using (var tiny = new TinyTest(device, of.Select(s => new TinyTest.Look { Name = s.Says, Texture = s.Texture }).ToList()))
                {
                    for (int n = 0; n < 3000 && !tiny.Step(c); n++) { c.Flush(); Thread.Sleep(1); }
                    return of.Select((s, n) => tiny.Took(n)).ToArray();
                }
            }

            string Times(double[] ms) => string.Join(" ", ms.Select(t => t.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)));
            var filler = new List<Texture2D>();
            var slots = new List<GroundArrays.Slot>();
            Type outerType = AccessTools.TypeByName("VRage.Render11.Resources.Internal.MyDynamicFileArrayTexture");
            try
            {
                Said.AppendLine("Under pressure on the card (MB):");
                foreach (int slices in new[] { 110, 110, 42 })
                {
                    var texture = new Texture2D(device, new Texture2DDescription { Width = 2048, Height = 2048, MipLevels = 12, ArraySize = slices, Format = Format.BC7_UNorm_SRgb, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource });
                    var noise = new byte[2048 * 512 * 4];
                    Any.NextBytes(noise);
                    for (int s = 0; s < slices; s++)
                    {
                        for (int mip = 0; mip < 12; mip++) { int blocks = Math.Max(1, (2048 >> mip) / 4); c.UpdateSubresource(noise, texture, Resource.CalculateSubResourceIndex(mip, s, 12), blocks * 16, blocks * blocks * 16); }
                        if (s % 8 == 7) Settle();
                    }

                    object inner = FormatterServices.GetUninitializedObject(_innerType), outer = FormatterServices.GetUninitializedObject(outerType);
                    Field("m_resource").SetValue(inner, texture);
                    Field("m_srv").SetValue(inner, new ShaderResourceView(device, texture));
                    AccessTools.Field(outerType, "m_arrayTexture").SetValue(outer, inner);
                    slots.Add(new GroundArrays.Slot { Says = "array " + slots.Count, Outer = outer, Inner = inner, Texture = texture, View = (ShaderResourceView)Field("m_srv").GetValue(inner), Bytes = GpuMemory.SizeOf(texture) });
                }

                Settle();
                Said.AppendLine(Of("arrays made"));
                double[] good = Small(slots.ToArray());
                Said.AppendLine("    the small test: " + Times(good) + " ms");
                Must(good.All(t => t > 0 && t < TinyTest.Out / 2), "on an empty card the small test should be well under " + TinyTest.Out);

                // (Filled until enough is out, the filler used all the while and the arrays not.)
                for (int n = 0; n < 150 && Pushed(out _) < 700 * Mega; n++)
                {
                    filler.Add(new Texture2D(device, new Texture2DDescription { Width = 8192, Height = 4096, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget }));
                    foreach (Texture2D one in filler)
                        using (var target = new RenderTargetView(device, one)) c.ClearRenderTargetView(target, new SharpDX.Mathematics.Interop.RawColor4(n, 0, 0, 1));
                    Settle();
                }

                Said.AppendLine(Of(filler.Count * 128 + " MB beside them, all in use"));
                double[] pressed = Small(slots.ToArray());
                Said.AppendLine("    the small test: " + Times(pressed) + " ms");
                Must(Pushed(out CardGauge.Reading full) > GpuMemory.PushedOut.Much, "nothing was pushed out");
                int worst = Array.IndexOf(pressed, pressed.Max());
                Must(pressed[worst] > TinyTest.Out, "the small test does not show it");

                // Room for one array and 1 GB: the test's own rule. The one that is out is made anew at once, before Windows brings it back by itself.
                while (filler.Count > 0 && Pushed(out CardGauge.Reading now) >= 0 && now.Room < slots[worst].Bytes + MemoryTest.Beside)
                {
                    filler[filler.Count - 1].Dispose();
                    filler.RemoveAt(filler.Count - 1);
                    Settle();
                }

                Said.AppendLine(Of("room made"));
                Said.AppendLine("    the small test: " + Times(Small(slots.ToArray())) + " ms");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var remake = new GroundArrays.Remake(device, slots[worst]);
                int frames = 1;
                double longest = 0;
                bool all;
                do
                {
                    double at = watch.Elapsed.TotalMilliseconds;
                    all = remake.Copy(c);
                    Settle();
                    longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds - at);
                    frames++;
                } while (!all);
                remake.AskSame(c);
                Settle();
                Must(remake.Same(c) == true, "the array made anew under pressure is not the same");
                remake.Put();
                remake.Keep();
                slots[worst].Texture = (Texture2D)Field("m_resource").GetValue(slots[worst].Inner);
                double[] cured = Small(slots.ToArray());
                Said.AppendLine(Of(slots[worst].Says + " made anew"));
                Said.AppendLine("    the small test: " + Times(cured) + " ms; copied in " + frames + " steps of " + GroundArrays.Remake.SlicesAFrame + " slices, the longest " + longest.ToString("0.0") + " ms with the wait for the card");
                Must(cured[worst] < TinyTest.Out / 2, "making it anew did not cure it");
            }
            finally
            {
                foreach (Texture2D one in filler) one.Dispose();
                foreach (GroundArrays.Slot slot in slots)
                {
                    ((ShaderResourceView)Field("m_srv").GetValue(slot.Inner)).Dispose();
                    ((Texture2D)Field("m_resource").GetValue(slot.Inner)).Dispose();
                }

                c.Flush();
                adapter.Dispose();
            }
        }

        // ---- the game's arrays, made by hand ---------------------------------------------------------------------------------

        private static FieldInfo Field(string name) => AccessTools.Field(_innerType, name);
        private static readonly Dictionary<string, KeyValuePair<object, object>> Arrays = new Dictionary<string, KeyValuePair<object, object>>();

        private static List<GroundArrays.Slot> ArraysNow()
        {
            var found = new List<GroundArrays.Slot>();
            foreach (KeyValuePair<string, KeyValuePair<object, object>> one in Arrays)
                found.Add(new GroundArrays.Slot { Says = one.Key, Outer = one.Value.Key, Inner = one.Value.Value, Texture = (Texture2D)Field("m_resource").GetValue(one.Value.Value), View = (ShaderResourceView)Field("m_srv").GetValue(one.Value.Value), Bytes = 592 * Mega });
            return found;
        }

        private static GroundArrays.Slot Slot(string name) => ArraysNow().Find(s => s.Says == name);

        private static void Fresh()
        {
            foreach (KeyValuePair<object, object> one in Arrays.Values)
            {
                ((ShaderResourceView)Field("m_srv").GetValue(one.Value)).Dispose();
                ((Texture2D)Field("m_resource").GetValue(one.Value)).Dispose();
            }

            Arrays.Clear();
            _want = new byte[Slices][];
            for (int n = 0; n < Slices; n++) _want[n] = Noise();
            foreach (string name in new[] { First, Second })
            {
                object inner = FormatterServices.GetUninitializedObject(_innerType);
                Fill(inner, Slices, name == First ? _want : null);
                object outer = FormatterServices.GetUninitializedObject(AccessTools.TypeByName("VRage.Render11.Resources.Internal.MyDynamicFileArrayTexture"));
                AccessTools.Field(outer.GetType(), "m_arrayTexture").SetValue(outer, inner);
                Arrays[name] = new KeyValuePair<object, object>(outer, inner);
            }

            _outer = Arrays[First].Key;
            _inner = Arrays[First].Value;
        }

        private static Texture2DDescription Kind(int slices) => new Texture2DDescription { Width = Side, Height = Side, MipLevels = Mips, ArraySize = slices, Format = Format.BC7_UNorm_SRgb, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource };
        private static int Bytes(int mip) { int blocks = Math.Max(1, (Side >> mip) / 4); return blocks * blocks * 16; }
        private static byte[] Noise() { var b = new byte[Enumerable.Range(0, Mips).Sum(m => Bytes(m))]; Any.NextBytes(b); return b; }

        private static void Fill(object inner, int slices, byte[][] with)
        {
            var texture = new Texture2D(_device, Kind(slices)) { DebugName = "made up" };
            for (int s = 0; s < slices; s++) Write(texture, s, slices, with == null ? Noise() : with[s]);
            Field("m_resource").SetValue(inner, texture);
            Field("m_srv").SetValue(inner, new ShaderResourceView(_device, texture));
            Field("m_description").SetValue(inner, texture.Description);
            Field("m_size").SetValue(inner, new Vector2I(Side, Side));
            Field("<MipLevels>k__BackingField").SetValue(inner, Mips);
        }

        private static unsafe void Write(Texture2D texture, int slice, int slices, byte[] bytes)
        {
            fixed (byte* p = bytes)
                for (int mip = 0, at = 0; mip < Mips; at += Bytes(mip++))
                    _device.ImmediateContext.UpdateSubresource(texture, Resource.CalculateSubResourceIndex(mip, slice, Mips), null, (IntPtr)(p + at), Math.Max(1, (Side >> mip) / 4) * 16, Bytes(mip));
        }

        // The game's own code puts another picture into a slice: MyFileArrayTexture.AddSlice, from another of its objects.
        private static void Change(object inner, int slice)
        {
            object from = FormatterServices.GetUninitializedObject(_innerType);
            using (var texture = new Texture2D(_device, Kind(1)))
            {
                byte[] bytes = Noise();
                Write(texture, 0, 1, bytes);
                Field("m_resource").SetValue(from, texture);
                AccessTools.DeclaredMethod(_innerType, "AddSlice").Invoke(inner, new object[] { slice, from, 0, false });
                _want[slice] = bytes;
            }
        }

        // The game's drawing context, as far as copying needs it.
        private static void Context(Device device)
        {
            Type render = AccessTools.TypeByName("VRageRender.MyRender11"), context = AccessTools.TypeByName("VRage.Render11.RenderContext.MyRenderContext");
            object rc = FormatterServices.GetUninitializedObject(context);
            FieldInfo held = AccessTools.Field(context, "m_deviceContext");
            held.SetValue(rc, held.FieldType == typeof(DeviceContext) ? device.ImmediateContext : device.ImmediateContext.QueryInterface<DeviceContext1>());
            PropertyInfo property = AccessTools.Property(render, "RC");
            if (property != null && property.GetSetMethod(true) != null) property.SetValue(null, rc, null);
            else AccessTools.Field(render, "RC").SetValue(null, rc);
        }

        // Every slice in every size, byte for byte, of the array the game would draw with.
        private static unsafe void Whole(string when)
        {
            var texture = (Texture2D)Field("m_resource").GetValue(_inner);
            DeviceContext c = _device.ImmediateContext;
            Texture2DDescription kind = texture.Description;
            kind.Usage = ResourceUsage.Staging;
            kind.BindFlags = BindFlags.None;
            kind.CpuAccessFlags = CpuAccessFlags.Read;
            using (var read = new Texture2D(_device, kind))
            {
                c.CopyResource(texture, read);
                for (int s = 0; s < Slices; s++)
                    for (int mip = 0, at = 0; mip < Mips; at += Bytes(mip++))
                    {
                        int sub = Resource.CalculateSubResourceIndex(mip, s, Mips), blocks = Math.Max(1, (Side >> mip) / 4);
                        SharpDX.DataBox box = c.MapSubresource(read, sub, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        try
                        {
                            for (int row = 0; row < blocks; row++)
                                for (int n = 0; n < blocks * 16; n++)
                                    if (((byte*)box.DataPointer)[row * box.RowPitch + n] != _want[s][at + row * blocks * 16 + n])
                                    {
                                        Must(false, when + ": slice " + s + ", size " + mip + " is not what the game put there");
                                        return;
                                    }
                        }
                        finally
                        {
                            c.UnmapSubresource(read, sub);
                        }
                    }
            }
        }
    }
}
