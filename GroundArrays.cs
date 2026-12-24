using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Resource = SharpDX.Direct3D11.Resource;

namespace WeatherSurfaces
{
    /// <summary>
    /// The three texture arrays the game draws the ground with (0.6, 0.6 and 0.2 GB in one piece each), and its other large textures, found
    /// for the test in the game (OneTest.State.cs), which looks whether they lie on the card or were pushed out of it. Nothing of them is changed.
    ///
    /// Who holds an array, read in VRage.Render11: MyGlobalResources.FileArrayTextureVoxel* are MyDynamicFileArrayTexture; each asks its m_arrayTexture, a
    /// MyFileArrayTexture, whose m_resource and m_srv are the only two fields the texture and its view are ever kept in.
    /// </summary>
    internal static class GroundArrays
    {
        internal sealed class Slot
        {
            internal string Says;           // for the chat
            internal string Field;          // of MyGlobalResources
            internal object Outer, Inner;   // MyDynamicFileArrayTexture, MyFileArrayTexture
            internal Texture2D Texture;
            internal ShaderResourceView View;
            internal long Bytes;
        }

        private static readonly string[] Fields = { "FileArrayTextureVoxelCM", "FileArrayTextureVoxelNG", "FileArrayTextureVoxelExt" };
        private static readonly string[] Names = { "the ground's colours", "the ground's bumps and gloss", "the ground's shading" };

        private static Type _resources;
        private static FieldInfo _inner, _resource, _view, _low, _files, _arrays, _fileTextures, _fileResource;

        internal static void Apply()
        {
            try { Bind(); }
            catch (Exception ex)
            {
                _inner = null;
                Plugin.Log("The game's ground textures were not found as expected (" + ex.Message + "); the test in the game cannot say where they lie.");
            }
        }

        internal static void Bind()
        {
            _resources = Found("VRage.Render11.Resources.MyGlobalResources");
            _inner = Of(Found("VRage.Render11.Resources.Internal.MyDynamicFileArrayTexture"), "m_arrayTexture", null);
            Type array = Found("VRage.Render11.Resources.Internal.MyFileArrayTexture");
            _resource = Of(array, "m_resource", typeof(Resource));
            _view = Of(array, "m_srv", typeof(ShaderResourceView));
            _low = Of(array, "<IsLowMipMapVersion>k__BackingField", typeof(bool));
            foreach (string name in Fields)
                Of(_resources, name, null);

            // (For the other large textures; without these the test looks at fewer.)
            Type managers = AccessTools.TypeByName("VRage.Render11.Common.MyManagers");
            Type file = AccessTools.TypeByName("VRage.Render11.Resources.Internal.MyFileTexture");
            _arrays = managers == null ? null : AccessTools.Field(managers, "FileArrayTextures");
            _files = managers == null ? null : AccessTools.Field(managers, "FileTextures");
            _fileTextures = _files == null ? null : AccessTools.Field(_files.FieldType, "m_textures");
            _fileResource = file == null ? null : AccessTools.Field(file, "m_resource");
        }

        private static Type Found(string name) => AccessTools.TypeByName(name) ?? throw new TypeLoadException(name);

        private static FieldInfo Of(Type type, string name, Type of)
        {
            FieldInfo field = AccessTools.Field(type, name);
            if (field == null || (of != null && field.FieldType != of))
                throw new MissingFieldException(type.Name, name);
            return field;
        }

        /// <summary>The three arrays as they are now. Those not there yet, or there only in their small version, are left out.</summary>
        internal static List<Slot> Now()
        {
            var found = new List<Slot>();
            if (_inner == null)
                return found;
            for (int n = 0; n < Fields.Length; n++)
            {
                object outer = AccessTools.Field(_resources, Fields[n]).GetValue(null);
                object inner = outer == null ? null : _inner.GetValue(outer);
                if (inner == null || inner.GetType() != _resource.DeclaringType || (bool)_low.GetValue(inner))
                    continue;
                var texture = _resource.GetValue(inner) as Texture2D;
                var view = _view.GetValue(inner) as ShaderResourceView;
                if (texture == null || view == null || texture.IsDisposed || view.IsDisposed)
                    continue;
                found.Add(new Slot { Says = Names[n], Field = Fields[n], Outer = outer, Inner = inner, Texture = texture, View = view, Bytes = GpuMemory.SizeOf(texture) });
            }

            return found;
        }

        /// <summary>The largest other textures the game has read from files, with their names: its other arrays, then single ones. (The test takes a hold of its own on each at once: the game may let it go at the end of any frame.)</summary>
        internal static List<KeyValuePair<string, Resource>> Others(int arrays, int singles)
        {
            var found = new List<KeyValuePair<string, Resource>>();
            try
            {
                object manager = _arrays?.GetValue(null);
                object pool = manager == null ? null : AccessTools.Field(manager.GetType(), "m_fileTextureArrays")?.GetValue(manager);
                if (pool != null && AccessTools.Property(pool.GetType(), "Active")?.GetValue(pool, null) is IEnumerable active)
                {
                    var ground = new HashSet<object>();
                    foreach (Slot slot in Now())
                        ground.Add(slot.Inner);
                    var all = new List<KeyValuePair<string, Resource>>();
                    foreach (object one in active)
                        if (one != null && !ground.Contains(one) && _resource.GetValue(one) is Texture2D texture && !texture.IsDisposed)
                            all.Add(new KeyValuePair<string, Resource>("game: " + Short(texture.DebugName), texture));
                    found.AddRange(Top(all, arrays));
                }
            }
            catch
            {
                // (Only what else there is to look at: the test goes on without.)
            }

            try
            {
                object manager = _files?.GetValue(null);
                if (manager != null && _fileResource != null && _fileTextures?.GetValue(manager) is IEnumerable held)
                {
                    var all = new List<KeyValuePair<string, Resource>>();
                    PropertyInfo value = null, key = null;
                    foreach (object pair in held)
                    {
                        if (value == null)
                        {
                            value = pair.GetType().GetProperty("Value");
                            key = pair.GetType().GetProperty("Key");
                        }

                        object one = value.GetValue(pair, null);
                        if (one != null && _fileResource.GetValue(one) is Texture2D texture && !texture.IsDisposed)
                            all.Add(new KeyValuePair<string, Resource>("game: " + Short(key.GetValue(pair, null) as string), texture));
                    }

                    found.AddRange(Top(all, singles));
                }
            }
            catch
            {
            }

            return found;
        }

        private static string Short(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "?";
            int at = name.LastIndexOfAny(new[] { '\\', '/' });
            return at >= 0 ? name.Substring(at + 1) : name;
        }

        private static List<KeyValuePair<string, Resource>> Top(List<KeyValuePair<string, Resource>> all, int most)
        {
            var sized = new List<KeyValuePair<long, KeyValuePair<string, Resource>>>();
            var seen = new HashSet<IntPtr>();
            foreach (KeyValuePair<string, Resource> one in all)
                if (seen.Add(one.Value.NativePointer))
                    sized.Add(new KeyValuePair<long, KeyValuePair<string, Resource>>(GpuMemory.SizeOf(one.Value), one));
            sized.Sort((a, b) => b.Key.CompareTo(a.Key));
            var top = new List<KeyValuePair<string, Resource>>();
            for (int n = 0; n < sized.Count && n < most; n++)
                top.Add(sized[n].Value);
            return top;
        }
    }
}
