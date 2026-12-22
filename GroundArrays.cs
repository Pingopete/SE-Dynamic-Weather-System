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
    /// The three texture arrays the game draws the ground with (0.6, 0.6 and 0.2 GB in one piece each), and the making anew of one of
    /// them: a new texture, the slices copied over by the card, and the game's own object made to point at it. Only `/ws memory test`
    /// does it (MemoryTest.cs), when it has found the array pushed out of the card.
    ///
    /// Who holds the array, read in VRage.Render11 (tools\memory-test-check.ps1 goes through the game's own code and holds this
    /// against it): MyGlobalResources.FileArrayTextureVoxel* are MyDynamicFileArrayTexture; each asks its m_arrayTexture, a
    /// MyFileArrayTexture, whose m_resource and m_srv are the only two fields the texture and its view are ever kept in. The ground's
    /// materials (MySrvTable) and the pass that binds them (MyRenderingPass.Begin, slots 10 to 15) hold the outer objects and ask for
    /// .Srv at every bind. MyCommonStage remembers the views it bound last, only to tell whether to bind anew: another view is
    /// another object, so it does. Direct3D itself keeps what is bound alive until something else is. Our own passes bind none of
    /// them. The game does the same exchange itself, when the full version takes the place of the small one.
    ///
    /// Everything here is done on the drawing thread as a frame begins, when no pass is being recorded; the game changes slices on
    /// that thread too (MyDynamicFileArrayTexture.Update, after Present). A slice it changes while the copy is under way is copied
    /// again (SliceChanged, after MyFileArrayTexture.AddSlice), and as long as both are held, whichever is not in use follows the
    /// other, so that going back is right at any moment.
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
        private static Action<Action> _enqueue;
        private static bool _hooked;
        private static volatile Remake _watched;

        /// <summary>Whether an array can be made anew: the game's fields are as expected, its changes of slices are seen, and its drawing thread can be asked to put things back.</summary>
        internal static bool CanRemake => _hooked && _inner != null && _enqueue != null;

        internal static void Apply(Harmony harmony)
        {
            try
            {
                Bind();
                MethodInfo add = AccessTools.DeclaredMethod(_resource.DeclaringType, "AddSlice");
                ParameterInfo[] with = add?.GetParameters();
                if (with == null || with.Length < 1 || with[0].ParameterType != typeof(int))
                    throw new MissingMethodException(_resource.DeclaringType.Name, "AddSlice");
                harmony.Patch(add, postfix: new HarmonyMethod(typeof(GroundArrays), nameof(SliceChanged)));
                _hooked = true;
            }
            catch (Exception ex)
            {
                _hooked = false;
                Plugin.Log("Memory test: the game's ground textures were not found as expected (" + ex.Message + "); the test will only look.");
            }
        }

        /// <summary>On unload, just before the patches go: what the game changes is no longer seen from here on.</summary>
        internal static void Unhooked() => _hooked = false;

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
            MethodInfo enqueue = AccessTools.Method(AccessTools.TypeByName("VRageRender.MyRender11"), "EnqueueUpdate", new[] { typeof(Action) });
            _enqueue = enqueue == null ? null : (Action<Action>)Delegate.CreateDelegate(typeof(Action<Action>), enqueue);
        }

        private static Type Found(string name) => AccessTools.TypeByName(name) ?? throw new TypeLoadException(name);

        private static FieldInfo Of(Type type, string name, Type of)
        {
            FieldInfo field = AccessTools.Field(type, name);
            if (field == null || (of != null && field.FieldType != of))
                throw new MissingFieldException(type.Name, name);
            return field;
        }

        /// <summary>Has the drawing thread do something when it next comes round, whether a world is drawn or not. False if that cannot be asked.</summary>
        internal static bool OnDrawingThread(Action what)
        {
            try
            {
                if (_enqueue == null)
                    return false;
                _enqueue(what);
                return true;
            }
            catch
            {
                return false;
            }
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

        // After MyFileArrayTexture.AddSlice, whichever array it was: it has just written a slice into the texture in use.
        private static void SliceChanged(object __instance, int __0) => _watched?.Changed(__instance, __0);

        /// <summary>One array being made anew. Drawing thread only.</summary>
        internal sealed class Remake
        {
            internal const int SlicesAFrame = 4;

            private readonly Slot _slot;
            private readonly Texture2D _old, _new;
            private readonly ShaderResourceView _oldView, _newView;
            private readonly Texture2DDescription _is;
            private readonly bool[] _owed;          // the slices the texture not in use has still to be given
            private int _owing;
            private Texture2D _readOld, _readNew;   // a small version of every slice of both, on its way back from the card
            private bool _over;

            /// <summary>The game draws with the new one now.</summary>
            internal bool InPlace { get; private set; }
            internal ShaderResourceView NewView => _newView;
            internal int Copied { get; private set; }
            internal int Again { get; private set; }        // of these, slices the game changed meanwhile

            /// <summary>Makes the new texture, empty. Throws as the card does if there is no room for it.</summary>
            internal Remake(Device device, Slot slot)
            {
                _slot = slot;
                _old = slot.Texture;
                _oldView = slot.View;
                _is = _old.Description;
                if (_is.Usage != ResourceUsage.Default || _is.CpuAccessFlags != CpuAccessFlags.None || _is.MipLevels < 1 || _is.ArraySize < 1 || _is.SampleDescription.Count != 1)
                    throw new NotSupportedException("the array is not of the kind expected");
                _owed = new bool[_is.ArraySize];
                for (int n = 0; n < _owed.Length; n++)
                    _owed[n] = true;
                _owing = _owed.Length;
                _new = new Texture2D(device, _is);
                try
                {
                    _new.DebugName = _old.DebugName;
                    // (Made the way the game makes its own: MyFileArrayTexture.OnDeviceInit.)
                    _newView = new ShaderResourceView(device, _new);
                }
                catch
                {
                    _new.Dispose();
                    throw;
                }

                _watched = this;
            }

            internal void Changed(object array, int slice)
            {
                if (_over || !ReferenceEquals(array, _slot.Inner) || slice < 0 || slice >= _owed.Length || _owed[slice])
                    return;
                _owed[slice] = true;
                _owing++;
                Again++;
            }

            /// <summary>Whether the game's object still has the texture and the view this began with, or the ones put in their place.</summary>
            internal bool Holds => !_over && ReferenceEquals(_inner.GetValue(_slot.Outer), _slot.Inner) && ReferenceEquals(_resource.GetValue(_slot.Inner), InPlace ? _new : _old)
                && ReferenceEquals(_view.GetValue(_slot.Inner), InPlace ? _newView : _oldView);

            /// <summary>This frame's share of what is owed. True when nothing is.</summary>
            internal bool Copy(DeviceContext c, int most = SlicesAFrame)
            {
                for (int slice = 0; slice < _owed.Length && _owing > 0 && most > 0; slice++)
                {
                    if (!_owed[slice])
                        continue;
                    for (int mip = 0; mip < _is.MipLevels; mip++)
                    {
                        int at = Resource.CalculateSubResourceIndex(mip, slice, _is.MipLevels);
                        c.CopySubresourceRegion(InPlace ? _new : _old, at, null, InPlace ? _old : _new, at);
                    }

                    _owed[slice] = false;
                    _owing--;
                    Copied++;
                    most--;
                }

                return _owing == 0;
            }

            /// <summary>Asks for a small version of every slice of both back from the card (64 pixels across, or the next there is).</summary>
            internal void AskSame(DeviceContext c)
            {
                ForgetSame();
                int mip = 0;
                while (mip + 1 < _is.MipLevels && _is.Width >> mip > 64 && _is.Height >> mip > 64)
                    mip++;
                Texture2DDescription read = _is;
                read.Width = Math.Max(1, _is.Width >> mip);
                read.Height = Math.Max(1, _is.Height >> mip);
                read.MipLevels = 1;
                read.Usage = ResourceUsage.Staging;
                read.BindFlags = BindFlags.None;
                read.CpuAccessFlags = CpuAccessFlags.Read;
                read.OptionFlags = ResourceOptionFlags.None;
                _readOld = new Texture2D(c.Device, read);
                _readNew = new Texture2D(c.Device, read);
                for (int slice = 0; slice < _is.ArraySize; slice++)
                {
                    int from = Resource.CalculateSubResourceIndex(mip, slice, _is.MipLevels);
                    c.CopySubresourceRegion(_old, from, null, _readOld, slice);
                    c.CopySubresourceRegion(_new, from, null, _readNew, slice);
                }
            }

            /// <summary>Whether they are the same; null: the card has not answered yet, or a slice has changed since (they are then to be asked for again).</summary>
            internal unsafe bool? Same(DeviceContext c)
            {
                if (_readOld == null || _owing > 0)
                    return null;
                Texture2DDescription read = _readOld.Description;
                bool blocks = FormatHelper.IsCompressed(read.Format);
                int rows = blocks ? (read.Height + 3) / 4 : read.Height;
                int wide = blocks ? (read.Width + 3) / 4 * (FormatHelper.SizeOfInBits(read.Format) * 2) : read.Width * FormatHelper.SizeOfInBits(read.Format) / 8;
                for (int slice = 0; slice < read.ArraySize; slice++)
                {
                    SharpDX.DataBox a = c.MapSubresource(_readOld, slice, MapMode.Read, MapFlags.DoNotWait);
                    if (a.IsEmpty)
                        return null;
                    try
                    {
                        SharpDX.DataBox b = c.MapSubresource(_readNew, slice, MapMode.Read, MapFlags.DoNotWait);
                        if (b.IsEmpty)
                            return null;
                        try
                        {
                            for (int row = 0; row < rows; row++)
                            {
                                byte* x = (byte*)a.DataPointer + row * a.RowPitch, y = (byte*)b.DataPointer + row * b.RowPitch;
                                for (int n = 0; n < wide; n++)
                                    if (x[n] != y[n])
                                    {
                                        return false;
                                    }
                            }
                        }
                        finally
                        {
                            c.UnmapSubresource(_readNew, slice);
                        }
                    }
                    finally
                    {
                        c.UnmapSubresource(_readOld, slice);
                    }
                }

                ForgetSame();
                return true;
            }

            private void ForgetSame()
            {
                _readOld?.Dispose();
                _readNew?.Dispose();
                _readOld = _readNew = null;
            }

            /// <summary>The game's object points at the new one from here on. Only with nothing owed and the array still as it was.</summary>
            internal void Put()
            {
                if (_owing > 0 || InPlace || !Holds)
                    throw new InvalidOperationException("the new array is not ready");
                Set(_new, _newView);
                InPlace = true;
            }

            private void Set(Texture2D texture, ShaderResourceView view)
            {
                _resource.SetValue(_slot.Inner, texture);
                _view.SetValue(_slot.Inner, view);
            }

            /// <summary>The new one is proven: the old one goes. What of it anybody else still holds a count on (as told by Direct3D; none expected).</summary>
            internal int Keep()
            {
                if (_over || !InPlace)
                    throw new InvalidOperationException("the new array is not in place");
                End();
                int others = Held(_oldView);
                _oldView.Dispose();
                _old.Dispose();
                return others;
            }

            /// <summary>
            /// Everything as it was: the old one in its place, with every slice as the game has it now, and the new one gone. At any
            /// moment, as often as you like. (After an unload, when changes are no longer seen, a new one that is in place stays:
            /// it is whole, and the old one may not be any more. The same without a context, when the drawing thread does not
            /// answer and the old one is still owed something.)
            /// </summary>
            internal void Drop(DeviceContext c)
            {
                if (_over)
                    return;
                bool holds = Holds;
                if (InPlace && holds && (!_hooked || (c == null && _owing > 0)))
                {
                    Keep();
                    return;
                }

                if (InPlace && holds)
                {
                    if (_owing > 0)
                        Copy(c, int.MaxValue);
                    Set(_old, _oldView);
                    InPlace = false;
                }

                End();
                if (InPlace)
                {
                    // (The game has made its own meanwhile, and let ours go as it lets go any of its own: the old one is then nobody's.)
                    _oldView.Dispose();
                    _old.Dispose();
                }

                if (!_newView.IsDisposed) _newView.Dispose();
                if (!_new.IsDisposed) _new.Dispose();
            }

            private void End()
            {
                _over = true;
                if (ReferenceEquals(_watched, this))
                    _watched = null;
                ForgetSame();
            }

            // How many counts there are on a view beside our own.
            private static int Held(ShaderResourceView view)
            {
                IntPtr at = view.NativePointer;
                System.Runtime.InteropServices.Marshal.AddRef(at);
                return System.Runtime.InteropServices.Marshal.Release(at) - 1;
            }
        }
    }
}
