using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>
    /// The text of a shader that is kept in a file of its own under Shaders\ and built into the plugin (an
    /// EmbeddedResource of the project file, with its file name as its LogicalName).
    ///
    /// Get gives the text with every line of the form
    ///     #include "Other.hlsl"
    /// replaced by that file's own text, each file once however often it is asked for. The shader compiler is given one
    /// plain text (ShaderBin), so its own way of including is never used.
    /// </summary>
    internal static class ShaderText
    {
        private static readonly Dictionary<string, string> Read = new Dictionary<string, string>();

        /// <summary>The whole text, the same every time. `before` is put in front of it: the #define lines that say what is wanted of it.</summary>
        public static string Get(string name, string before = "")
        {
            string key = before + "\n" + name;
            lock (Read)
            {
                if (Read.TryGetValue(key, out string text))
                    return text;

                var sb = new StringBuilder(before);
                if (before.Length > 0 && !before.EndsWith("\n", StringComparison.Ordinal))
                    sb.Append('\n');
                Put(name, sb, new HashSet<string>(StringComparer.Ordinal));
                return Read[key] = sb.ToString();
            }
        }

        /// <summary>The same for a text that is at hand already (the overlay's own, which may be a file beside the settings: ShaderInstaller): its #include lines replaced by what they name, all else of it left as it is.</summary>
        public static string Whole(string text)
        {
            var sb = new StringBuilder();
            var already = new HashSet<string>(StringComparer.Ordinal);
            int from = 0;
            while (from < text.Length)
            {
                int end = text.IndexOf('\n', from);
                end = end < 0 ? text.Length : end + 1;
                string line = text.Substring(from, end - from), bare = line.Trim();
                from = end;
                if (bare.StartsWith("#include \"", StringComparison.Ordinal))
                    Put(bare.Substring(10, bare.LastIndexOf('"') - 10), sb, already);
                else
                    sb.Append(line);
            }

            return sb.ToString();
        }

        private static void Put(string name, StringBuilder into, HashSet<string> already)
        {
            if (!already.Add(name))
                return;

            using (Stream stream = typeof(ShaderText).Assembly.GetManifestResourceStream(name))
            {
                if (stream == null)
                    throw new FileNotFoundException("the plugin has no shader text named " + name);
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    // (Line by line, and each ended the same way, so that the text does not depend on how the file was checked out:
                    // a compiled shader is kept under what its text comes to.)
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string bare = line.Trim();
                        if (bare.StartsWith("#include", StringComparison.Ordinal))
                        {
                            int from = bare.IndexOf('"'), to = bare.LastIndexOf('"');
                            if (from < 0 || to <= from)
                                throw new FormatException(name + ": not an #include this can read: " + bare);
                            Put(bare.Substring(from + 1, to - from - 1), into, already);
                            continue;
                        }

                        into.Append(line).Append('\n');
                    }
                }
            }
        }
    }
}
