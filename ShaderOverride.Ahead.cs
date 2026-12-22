using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace WeatherSurfaces
{
    internal static partial class ShaderOverride
    {
        /// <summary>
        /// The check (Validate) built its forty-odd shaders one after another: 150 to 240 seconds, of which five terrain
        /// shaders are three quarters. Nothing in one build depends on another, so here they are all begun at once, the
        /// longest first, a few at a time; the check itself goes through them in its old order, with its old rules, and
        /// where it used to build one it now takes what was built for it (or builds it itself, if nobody has begun it).
        /// What comes out of the compiler is the same: the same text, the same defines, the same call.
        ///
        /// Only builds against the changed files are done ahead. The second build the check makes when one fails, of
        /// the game's own file, to see whether the game could build it at all, is still made there and then.
        /// </summary>
        private sealed class Ahead
        {
            private sealed class Item
            {
                public string Key;
                public int Weight;
                public Func<Item, bool> Build;
                public int State;       // 0 waiting, 1 being built, 2 built
                public bool Ok;
                public string Error;
                public int Instructions;
                public long Ms;
                public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            }

            private readonly Dictionary<string, Item> _byKey = new Dictionary<string, Item>(StringComparer.Ordinal);
            private readonly List<Item> _order = new List<Item>();
            private readonly List<Thread> _threads = new List<Thread>();
            private readonly Stopwatch _watch = Stopwatch.StartNew();
            private volatile bool _stop;
            private int _workers;

            private void Add(string key, int weight, Func<Item, bool> build)
            {
                if (_byKey.ContainsKey(key))
                    return;
                var item = new Item { Key = key, Weight = weight, Build = build };
                _byKey.Add(key, item);
                _order.Add(item);
            }

            // The terrain's shaders for the main pass are the long ones (30 to 50 s each); the lighting takes a second or two; the rest less.
            private static int WeightOf(string file, string[] macros)
            {
                bool main = macros != null && Array.IndexOf(macros, "RENDERING_PASS=0") >= 0;
                if (file.IndexOf("TriplanarMulti", StringComparison.OrdinalIgnoreCase) >= 0) return main ? 50 : 6;
                if (file.IndexOf("TriplanarDebris", StringComparison.OrdinalIgnoreCase) >= 0) return main ? 35 : 6;
                if (file.IndexOf("TriplanarSingle", StringComparison.OrdinalIgnoreCase) >= 0) return main ? 30 : 6;
                if (file == LightingShader) return 3;
                return 1;
            }

            public static Ahead Start(string vanillaDir, string stagingDir, Plan plan)
            {
                var ahead = new Ahead();
                foreach (Variant each in Variants)
                {
                    Variant variant = each;
                    ahead.Add(KeyOf(stagingDir, variant), WeightOf(variant.File, variant.Macros), item =>
                    {
                        bool ok = TryCompile(vanillaDir, stagingDir, variant, out item.Error, out item.Instructions);
                        return ok;
                    });
                }

                int grassAt = plan.Files.FindIndex(file => file.Key == RandomRelativePath);
                if (grassAt >= 0)
                {
                    ahead.AddStage(vanillaDir, stagingDir, GrassShader, "__geometry_shader", "gs_5_0", null, null);
                    if (plan.Files[grassAt].Value.EndsWith(MarkGrass, StringComparison.Ordinal))
                    {
                        ahead.AddStage(vanillaDir, stagingDir, GrassShader, "__pixel_shader", "ps_5_0", null, new[] { GrassMacro });
                        ahead.AddStage(vanillaDir, stagingDir, GrassShader, "__pixel_shader", "ps_5_0", null, new[] { GrassMacro, "ROCK_FOLIAGE" });
                    }
                }

                if (plan.Files.Exists(file => file.Key == AmbientRelativePath))
                {
                    foreach (string[] form in LightingForms)
                        ahead.AddStage(vanillaDir, stagingDir, LightingShader, "__pixel_shader", "ps_5_0", "WS_SkyLight", form);
                }

                if (plan.Files.Exists(file => file.Key == CsmRelativePath))
                {
                    foreach (string[] one in CsmReaders)
                        ahead.AddStage(vanillaDir, stagingDir, one[0], one[1], one[2], null, one.Length > 3 ? new[] { one[3] } : null);
                }

                // The longest first. (A stable order among equals: the check asks for them in the order they were added.)
                var sorted = new List<Item>(ahead._order);
                sorted.Sort((a, b) => a.Weight != b.Weight ? b.Weight.CompareTo(a.Weight) : ahead._order.IndexOf(a).CompareTo(ahead._order.IndexOf(b)));

                // With the checking thread itself that makes four at a time in the game, as many as the step after it (ShaderWarmup) has always run.
                int workers = Workers > 0 ? Workers : Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)) - 1;
                ahead._workers = workers;
                int next = -1;
                for (int n = 0; n < workers; n++)
                {
                    var thread = new Thread(() =>
                    {
                        while (!ahead._stop)
                        {
                            int at = Interlocked.Increment(ref next);
                            if (at >= sorted.Count)
                                return;
                            ahead.Run(sorted[at]);
                        }
                    }, 16 * 1024 * 1024) { IsBackground = true, Name = "WS shader check " + n, Priority = ThreadPriority.BelowNormal };
                    thread.Start();
                    ahead._threads.Add(thread);
                }

                return ahead;
            }

            private void AddStage(string vanillaDir, string stagingDir, string file, string entry, string profile, string mustRead, string[] macros)
            {
                Add(KeyOf(stagingDir, file, entry, profile, mustRead, macros), WeightOf(file, macros), item =>
                    TryCompileStage(vanillaDir, stagingDir, file, entry, profile, out item.Error, mustRead, macros));
            }

            // Builds it, unless somebody else has begun.
            private void Run(Item item)
            {
                if (Interlocked.CompareExchange(ref item.State, 1, 0) != 0)
                    return;

                // (On this thread the builds below are real ones: see Take.)
                Ahead mine = _current;
                _current = null;
                var timer = Stopwatch.StartNew();
                try
                {
                    item.Ok = item.Build(item);
                }
                catch (Exception ex)
                {
                    item.Ok = false;
                    item.Error = ex.Message;
                }
                finally
                {
                    _current = mine;
                    item.Ms = timer.ElapsedMilliseconds;
                    Volatile.Write(ref item.State, 2);
                    item.Done.Set();
                }
            }

            /// <summary>What was built ahead under this key: waits for it, or builds it here if nobody has begun. False if there is no such build.</summary>
            public bool Take(string key, out bool ok, out string error, out int instructions)
            {
                ok = false;
                error = null;
                instructions = 0;
                if (!_byKey.TryGetValue(key, out Item item))
                    return false;

                Run(item);
                item.Done.Wait();
                ok = item.Ok;
                error = item.Error;
                instructions = item.Instructions;
                return true;
            }

            /// <summary>No more are begun, and those in hand are waited for (they read the scratch folder, which is about to go).</summary>
            public void Stop()
            {
                _stop = true;
                foreach (Thread thread in _threads)
                    thread.Join();
            }

            public string Report()
            {
                long sum = 0;
                Item longest = null;
                foreach (Item item in _order)
                {
                    sum += item.Ms;
                    if (longest == null || item.Ms > longest.Ms)
                        longest = item;
                }

                var sb = new StringBuilder();
                sb.AppendLine("  (Built " + (_workers + 1) + " at a time, the longest first: " + (sum / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + " s of compiling in " + (_watch.ElapsedMilliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + " s; the times above are how long the check waited for each. Longest: " + (longest?.Ms ?? 0) + " ms.)");
                return sb.ToString();
            }
        }

        /// <summary>How many threads build ahead besides the checking thread. 0: the game's rule (three). Set by the tool that runs outside the game.</summary>
        internal static int Workers;

        // The builds ahead that belong to the check running on this thread. (Null on every other thread, the builders' own among them.)
        [ThreadStatic] private static Ahead _current;

        private static string KeyOf(string overrideDir, Variant variant)
        {
            return "V|" + overrideDir + "|" + variant;
        }

        private static string KeyOf(string overrideDir, string file, string entry, string profile, string mustRead, string[] macros)
        {
            return "S|" + overrideDir + "|" + file + "|" + entry + "|" + profile + "|" + mustRead + "|" + (macros == null ? "" : string.Join(";", macros));
        }
    }
}
