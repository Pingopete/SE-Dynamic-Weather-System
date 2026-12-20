using System;
using System.IO;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;

namespace WeatherSurfaces
{
    internal static partial class ShaderOverride
    {
        // Work on the exposed sample, before the first downsample can spread a single bad pixel.
        // The stock prefilter computes the threshold and optional flicker filter first. The bloom
        // chain adds at most ten levels into packed float targets. 4096 leaves headroom in blue
        // even with every level at the ceiling. This never changes the underlying HDR scene.
        internal sealed class BloomPair
        {
            private const string Relative = @"Postprocess\Bloom\PreFilter.hlsl";
            private const string Anti = "BLOOM_ANTIFLICKER";
            private string Source => @"
#define __pixel_shader WS_StockBloom
" + File.ReadAllText(_path) + @"
#undef __pixel_shader
float4 __pixel_shader(PostprocessVertex input) : SV_Target0
{
    float4 value = WS_StockBloom(input);
    bool4 bad = (asuint(value) & 0x7f800000u) == 0x7f800000u;
    return bad ? 0.0 : clamp(value, 0.0, 4096.0);
}
";
            private readonly string _path;
            private readonly byte[] _normal, _anti;

            internal BloomPair(string vanillaDir)
            {
                _path = Path.GetFullPath(Path.Combine(vanillaDir, Relative));
                _normal = Compile(vanillaDir, false);
                _anti = Compile(vanillaDir, true);
            }

            // MyModernBloom requests exactly these two pixel shaders by absolute filename.
            // Any other profile, path or macro combination goes through the original compiler.
            internal byte[] Match(string file, ShaderMacro[] macros, object profile)
            {
                if (file == null || !file.EndsWith("PreFilter.hlsl", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(file.Replace('/', '\\'), _path, StringComparison.OrdinalIgnoreCase) ||
                    profile?.ToString() != "ps_5_0")
                    return null;
                if (macros == null || macros.Length == 0)
                    return _normal;
                return macros.Length == 1 && macros[0].Name == Anti && macros[0].Definition == "1" ? _anti : null;
            }

            private byte[] Compile(string vanillaDir, bool anti)
            {
                var macros = anti ? new[] { new ShaderMacro(Anti, 1) } : new ShaderMacro[0];
                using (var include = new IncludeHandler(_path, null, vanillaDir))
                using (var result = ShaderBytecode.Compile(Source, "__pixel_shader", "ps_5_0",
                    ShaderFlags.None, EffectFlags.None, macros, include, _path))
                {
                    if (result == null || result.HasErrors || result.Bytecode == null)
                        throw new InvalidOperationException(result?.Message ?? "Missing bloom bytecode");
                    using (var reflection = new ShaderReflection(result.Bytecode))
                    {
                        bool source = false, exposure = false, sampler = false, frame = false;
                        for (int i = 0; i < reflection.Description.BoundResources; i++)
                        {
                            var b = reflection.GetResourceBindingDescription(i);
                            source |= b.Name == "Source" && b.BindPoint == 0;
                            exposure |= b.Name == "Exposure" && b.BindPoint == 3;
                            sampler |= b.Name == "LinearSampler" && b.BindPoint == 2;
                            frame |= b.Name == "Frame" && b.BindPoint == 0;
                        }
                        if (!(source && exposure && sampler && frame) || reflection.Description.BoundResources != 4)
                            throw new InvalidOperationException("Unexpected bloom inputs");
                    }
                    return result.Bytecode.Data;
                }
            }
        }
    }
}
