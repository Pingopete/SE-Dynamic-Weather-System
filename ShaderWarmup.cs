using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using SharpDX.Direct3D;

namespace WeatherSurfaces
{
    /// <summary>
    /// Fills the game's own shader cache before the game is asked to reload its shaders.
    ///
    /// A shader reload makes the render thread recompile every shader it has. Anything that
    /// includes the overlay has changed, so those are real compiles, and terrain shaders take
    /// seconds each: the game freezes until they are done (about 20 s in the first test).
    ///
    /// The game's compiler keeps a cache keyed by the shader's fully expanded source, and it is
    /// safe to call from other threads. So this walks the game's list of shaders in use and
    /// compiles each one here, in the background, through the game's own compiler. When the
    /// reload then runs, every shader is already in the cache and it only has to load them.
    /// </summary>
    internal static class ShaderWarmup
    {
        internal sealed class Outcome
        {
            public int Total;
            public int Failed;
            public double Seconds;
            public string FirstError;

            /// <summary>Set when the game's shader list could not be read at all, so nothing was compiled here.</summary>
            public string Skipped;
        }

        // How far the run below has got, for the notice on the screen (ShaderNotice.cs).
        internal static int Done, Total;

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        /// <summary>Background thread. Never throws.</summary>
        public static Outcome Run()
        {
            var outcome = new Outcome();
            var timer = Stopwatch.StartNew();
            Volatile.Write(ref Done, 0);
            Volatile.Write(ref Total, 0);

            List<Func<string>> jobs;
            try
            {
                jobs = CollectJobs();
            }
            catch (Exception ex)
            {
                // The game's internals are not laid out as expected. That is not a problem with the
                // overlay; the reload simply goes ahead uncached, as it did before this step existed.
                outcome.Skipped = ex.Message;
                outcome.Seconds = timer.Elapsed.TotalSeconds;
                return outcome;
            }

            try
            {
                outcome.Total = jobs.Count;
                Volatile.Write(ref Total, jobs.Count);

                int failed = 0;
                string firstError = null;

                // A few at a time: enough to finish soon, not so many that the game stutters.
                var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)) };
                // (Handed out one by one in the list's order, which has the longest first: see CollectJobs.)
                Parallel.ForEach(Partitioner.Create(jobs, EnumerablePartitionerOptions.NoBuffering), options, job =>
                {
                    string error;
                    try
                    {
                        error = job();
                    }
                    catch (Exception ex)
                    {
                        Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                        error = inner.Message;
                    }

                    Interlocked.Increment(ref Done);
                    if (error != null)
                    {
                        Interlocked.Increment(ref failed);
                        Interlocked.CompareExchange(ref firstError, error, null);
                    }
                });

                outcome.Failed = failed;
                outcome.FirstError = firstError;
            }
            catch (Exception ex)
            {
                outcome.Skipped = "stopped part-way: " + ex.Message;
            }

            outcome.Seconds = timer.Elapsed.TotalSeconds;
            return outcome;
        }

        /// <summary>
        /// Checks that every game member <see cref="CollectJobs"/> relies on exists, without touching any
        /// game state. Returns null when all are there, otherwise the name of the first one missing.
        /// Run by tools/check.ps1, because in the game a missing member only shows up as the freeze coming back.
        /// </summary>
        public static string MissingBinding()
        {
            Type compiler = AccessTools.TypeByName("VRageRender.MyShaderCompiler");
            Type shaders = AccessTools.TypeByName("VRageRender.MyShaders");
            Type materials = AccessTools.TypeByName("VRageRender.MyMaterialShaders");
            Type infoType = AccessTools.TypeByName("VRageRender.MyShaderCompilationInfo");
            Type profileType = AccessTools.TypeByName("VRageRender.MyShaderProfile");
            Type bundleType = AccessTools.TypeByName("VRageRender.MyMaterialShadersInfo");
            if (compiler == null) return "type MyShaderCompiler";
            if (shaders == null) return "type MyShaders";
            if (materials == null) return "type MyMaterialShaders";
            if (infoType == null) return "type MyShaderCompilationInfo";
            if (profileType == null) return "type MyShaderProfile";
            if (bundleType == null) return "type MyMaterialShadersInfo";

            if (compiler.GetProperty("ShadersPath", All) == null) return "MyShaderCompiler.ShadersPath";
            if (compiler.GetMethod("Compile", All, null, new[] { infoType.MakeByRefType(), typeof(bool) }, null) == null)
                return "MyShaderCompiler.Compile(ref info, bool)";
            if (compiler.GetMethod("Compile", All, null, new[] { typeof(string), typeof(ShaderMacro[]), profileType, typeof(string), typeof(bool) }, null) == null)
                return "MyShaderCompiler.Compile(path, macros, profile, name, bool)";
            if (!Enum.IsDefined(profileType, "vs_5_0") || !Enum.IsDefined(profileType, "ps_5_0")) return "MyShaderProfile.vs_5_0 / ps_5_0";

            FieldInfo registry = shaders.GetField("m_shaderInfos", All);
            if (registry == null) return "MyShaders.m_shaderInfos";
            PropertyInfo registryData = registry.FieldType.GetProperty("Data");
            if (registryData == null || registry.FieldType.GetProperty("FilledSize") == null) return "MyFreelist.Data / FilledSize";
            if (registryData.PropertyType.GetElementType()?.GetField("Info", All)?.FieldType != infoType) return "MyShaders.MyShaderInfo.Info";
            if (infoType.GetField("File", All) == null) return "MyShaderCompilationInfo.File";

            FieldInfo hashIndex = materials.GetField("m_hashIndex", All);
            if (hashIndex == null || !typeof(IDictionary).IsAssignableFrom(hashIndex.FieldType)) return "MyMaterialShaders.m_hashIndex";
            Type[] hashArguments = hashIndex.FieldType.GetGenericArguments();
            if (hashArguments.Length != 2 || hashArguments[1].GetField("Index", All) == null) return "MyMaterialShadersBundleId.Index";
            FieldInfo bundleInfo = materials.GetField("BundleInfo", All);
            if (bundleInfo?.FieldType.GetProperty("Data")?.PropertyType.GetElementType() != bundleType) return "MyMaterialShaders.BundleInfo";

            MethodInfo passMacro = AccessTools.Method(materials, "GetRenderingPassMacro");
            if (passMacro == null || passMacro.ReturnType != typeof(ShaderMacro) || passMacro.GetParameters().Length != 1) return "MyMaterialShaders.GetRenderingPassMacro(string)";
            MethodInfo flagMacros = AccessTools.Method(materials, "AddMaterialShaderFlagMacrosTo");
            if (flagMacros == null || flagMacros.GetParameters().Length != 3) return "MyMaterialShaders.AddMaterialShaderFlagMacrosTo(list, flags, textures)";

            foreach (string field in new[] { "Material", "Pass", "Layout", "Flags", "TextureTypes" })
            {
                if (bundleType.GetField(field, All) == null)
                    return "MyMaterialShadersInfo." + field;
            }

            PropertyInfo layoutInfo = bundleType.GetField("Layout", All).FieldType.GetProperty("Info", All);
            if (layoutInfo?.PropertyType.GetField("Macros", All)?.FieldType != typeof(ShaderMacro[])) return "VertexLayoutId.Info.Macros";

            return null;
        }

        // Each job compiles one shader and returns null, or a description of what failed.
        // The terrain's pixel shaders come first in the list, those of the main pass before the others. They are the long ones, 30 to 50 s
        // each when they really have to be built; begun last, as they used to be, one of them alone held the whole step up for 40 s after
        // everything else was done (82 s where 48 would have done, 21 Dec).
        private static List<Func<string>> CollectJobs()
        {
            var jobs = new List<Func<string>>();
            var longest = new List<Func<string>>();
            var longer = new List<Func<string>>();

            Type compiler = AccessTools.TypeByName("VRageRender.MyShaderCompiler");
            Type shaders = AccessTools.TypeByName("VRageRender.MyShaders");
            Type materials = AccessTools.TypeByName("VRageRender.MyMaterialShaders");
            Type infoType = AccessTools.TypeByName("VRageRender.MyShaderCompilationInfo");
            Type profileType = AccessTools.TypeByName("VRageRender.MyShaderProfile");
            if (compiler == null || shaders == null || materials == null || infoType == null || profileType == null)
                throw new InvalidOperationException("render types not found");

            string shadersPath = (string)AccessTools.Property(compiler, "ShadersPath").GetValue(null, null);
            MethodInfo compileInfo = compiler.GetMethod("Compile", All, null, new[] { infoType.MakeByRefType(), typeof(bool) }, null);
            MethodInfo compileFile = compiler.GetMethod("Compile", All, null,
                new[] { typeof(string), typeof(ShaderMacro[]), profileType, typeof(string), typeof(bool) }, null);
            if (compileInfo == null || compileFile == null)
                throw new InvalidOperationException("compiler entry points not found");

            // 1. Every shader created through the general registry (new-pipeline block shaders,
            //    post-processing and so on). Most are untouched by the overlay and come straight from the cache.
            object registry = AccessTools.Field(shaders, "m_shaderInfos").GetValue(null);
            var entries = (Array)registry.GetType().GetProperty("Data").GetValue(registry, null);
            int filled = Math.Min(entries.Length, (int)registry.GetType().GetProperty("FilledSize").GetValue(registry, null));
            FieldInfo entryInfo = entries.GetType().GetElementType().GetField("Info", All);
            FieldInfo infoFile = infoType.GetField("File", All);

            for (int i = 0; i < filled; i++)
            {
                object info = entryInfo.GetValue(entries.GetValue(i));
                string file = infoFile.GetValue(info)?.ToString();
                if (string.IsNullOrEmpty(file) || !File.Exists(Path.Combine(shadersPath, file)))
                    continue; // a freed slot

                jobs.Add(() =>
                {
                    object result = compileInfo.Invoke(null, new[] { info, (object)false });
                    return result == null ? file : null;
                });
            }

            // 2. Material shader bundles of the old pipeline: terrain, characters, cube-instanced blocks.
            //    The macro list is built the same way the game's MyMaterialShaders.InitBundle builds it.
            object hashIndex = AccessTools.Field(materials, "m_hashIndex").GetValue(null);
            object bundleInfo = AccessTools.Field(materials, "BundleInfo").GetValue(null);
            MethodInfo passMacro = AccessTools.Method(materials, "GetRenderingPassMacro");
            MethodInfo flagMacros = AccessTools.Method(materials, "AddMaterialShaderFlagMacrosTo");
            Type bundleType = AccessTools.TypeByName("VRageRender.MyMaterialShadersInfo");
            FieldInfo material = bundleType.GetField("Material", All);
            FieldInfo pass = bundleType.GetField("Pass", All);
            FieldInfo layout = bundleType.GetField("Layout", All);
            FieldInfo flags = bundleType.GetField("Flags", All);
            FieldInfo textureTypes = bundleType.GetField("TextureTypes", All);
            PropertyInfo layoutInfo = layout.FieldType.GetProperty("Info", All);
            FieldInfo layoutMacros = layoutInfo.PropertyType.GetField("Macros", All);
            object vertexProfile = Enum.Parse(profileType, "vs_5_0");
            object pixelProfile = Enum.Parse(profileType, "ps_5_0");

            var bundles = new List<object>();
            lock (hashIndex) // the game takes this same lock when it adds a bundle
            {
                var data = (Array)bundleInfo.GetType().GetProperty("Data").GetValue(bundleInfo, null);
                foreach (object id in ((IDictionary)hashIndex).Values)
                {
                    int index = (int)id.GetType().GetField("Index", All).GetValue(id);
                    if (index >= 0 && index < data.Length)
                        bundles.Add(data.GetValue(index));
                }
            }

            foreach (object bundle in bundles)
            {
                string materialName = material.GetValue(bundle)?.ToString();
                string passName = pass.GetValue(bundle)?.ToString();
                if (string.IsNullOrEmpty(materialName) || string.IsNullOrEmpty(passName))
                    continue;

                ShaderMacro[] macroArray;
                try
                {
                    var macros = new List<ShaderMacro> { (ShaderMacro)passMacro.Invoke(null, new object[] { passName }) };
                    flagMacros.Invoke(null, new[] { macros, flags.GetValue(bundle), textureTypes.GetValue(bundle) });
                    if (layoutMacros.GetValue(layoutInfo.GetValue(layout.GetValue(bundle), null)) is ShaderMacro[] fromLayout)
                        macros.AddRange(fromLayout);
                    macroArray = macros.ToArray();
                }
                catch
                {
                    continue; // a freed or half-built slot; the game will not recompile it either
                }

                string folder = Path.Combine(shadersPath, "Geometry", "Materials", materialName);
                string name = "[" + passName + "][" + materialName + "]";

                foreach (KeyValuePair<string, object> stage in new[]
                {
                    new KeyValuePair<string, object>("Vertex.hlsl", vertexProfile),
                    new KeyValuePair<string, object>("Pixel.hlsl", pixelProfile),
                })
                {
                    string path = Path.Combine(folder, stage.Key);
                    if (!File.Exists(path))
                        continue;

                    object profile = stage.Value;
                    string description = name + " " + stage.Key;
                    bool terrain = stage.Key == "Pixel.hlsl" && materialName.StartsWith("Triplanar", StringComparison.OrdinalIgnoreCase);
                    (!terrain ? jobs : passName == "GBuffer" ? longest : longer).Add(() =>
                    {
                        object result = compileFile.Invoke(null, new[] { path, macroArray, profile, description, (object)false });
                        return result == null ? description : null;
                    });
                }
            }

            longest.AddRange(longer);
            longest.AddRange(jobs);
            return longest;
        }
    }
}
