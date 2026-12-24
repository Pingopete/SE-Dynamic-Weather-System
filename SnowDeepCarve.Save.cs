using System;
using System.Collections.Generic;
using System.IO;
using VRageMath;

namespace WeatherSurfaces
{
    // CARVING. The trails kept with the world (order 27 of the owner): in our own part of the game's save (WorldStore.cs), so they belong to it as the weather does. Copying them out takes no cells, only where
    // they are (a cell once kept is never changed); the writing and packing is done on a worker.
    //
    // What somebody has gone through in the last two seconds before a save is not in it: it is still on the card alone.
    internal static partial class SnowDeepCarve
    {
        private const string SaveName = "snow-trails";
        private const int SaveLayout = 1;
        private static readonly object Own = new object();      // what is kept: the drawing thread for its turn in a frame, the game's thread at a save and when it is let go of
        private static KeptTile[] _brought;                     // read from the save, until the drawing thread takes them
        private static bool _forget;
        private static readonly WeakReference SavedWith = new WeakReference(null), OffIn = new WeakReference(null);     // the visit to a world (weak: one that has been left is not held on to)

        /// <summary>Each update, game thread: a world just come to gives back its trails, and has them from now on whenever it is saved.</summary>
        private static void KeepWithWorld()
        {
            object world = Sandbox.Game.World.MySession.Static;
            if (world == null || ReferenceEquals(world, SavedWith.Target))
                return;
            // (Another world, or the same one loaded again: what was gone through before belongs to that visit. The first world after a start has nothing to let go of.)
            if (_visited)
                Forget();
            _visited = true;
            SavedWith.Target = world;
            WorldStore.Register(SaveName, SaveLayout, CopyOut, (state, to) => Write((Saved)state, to), (from, version) => Read(from));
        }

        /// <summary>The 3D snow has been switched off, or this is another world: its trails are let go of (game thread; the card's part of it at the drawing thread's next turn, or when it lets go of the maps). Switched off: also from the save.</summary>
        internal static void Forget()
        {
            lock (Own)
            {
                _brought = null;
                if (View == null)
                    ResetMap();
                else
                    _forget = true;
            }

            SavedWith.Target = null;
            if (!WeatherState.Snow3D)
                WorldStore.Forget(SaveName);
        }

        private static bool _visited;

        /// <summary>Each update while 3D snow is off, game thread. A world come to with it off: the trails that were saved with it are thrown away too, or they would be there again, and not filled, when it is switched on much later.</summary>
        internal static void Off()
        {
            object world = Sandbox.Game.World.MySession.Static;
            if (world == null || ReferenceEquals(world, OffIn.Target))
                return;
            OffIn.Target = world;
            WorldStore.Forget(SaveName);
        }

        internal sealed class Saved
        {
            public KeptTile[] Tiles;
            public int Many;
            public double Filled;
        }

        // On the game's thread, quick: 16384 places, no cells. (Nothing there: what was kept before is thrown away.)
        internal static object CopyOut()
        {
            lock (Own)
            {
                KeptTile[] brought = _brought ?? new KeptTile[0];
                int here = _forget ? 0 : _keptMany, both = brought.Length + here;
                if (both == 0)
                    return WorldStore.Nothing;
                var saved = new Saved { Tiles = new KeptTile[both], Many = both, Filled = Filled };
                // (Marked there too: their cells are lent to the worker, and are not to be used again once the drawing thread has taken them.)
                for (int n = 0; n < brought.Length; n++)
                    brought[n].Shared = true;
                Array.Copy(brought, saved.Tiles, brought.Length);
                // (Those just read have so much due as they were written with, whatever has come down here since: they take it up when they are laid.)
                for (int n = 0; n < brought.Length; n++)
                    saved.Tiles[n].Filled += Filled;
                for (int n = 0; n < here; n++)
                    KeptAll[n].Shared = true;
                Array.Copy(KeptAll, 0, saved.Tiles, brought.Length, here);
                return saved;
            }
        }

        // On a worker, from the copy alone.
        internal static void Write(Saved saved, BinaryWriter to)
        {
            var axes = new List<Axes>();
            int many = 0;
            for (int n = 0; n < saved.Many; n++)
            {
                ref KeptTile one = ref saved.Tiles[n];
                // (Filled up long since.)
                if (saved.Filled - one.Filled > 2.0)
                    continue;
                if (!axes.Contains(one.By))
                    axes.Add(one.By);
                saved.Tiles[many++] = one;
            }

            to.Write(axes.Count);
            foreach (Axes by in axes)
            {
                to.Write(by.Planet);
                to.Write(by.Origin.X); to.Write(by.Origin.Y); to.Write(by.Origin.Z);
                foreach (Vector3 v in new[] { by.East, by.North, by.Up })
                {
                    to.Write(v.X); to.Write(v.Y); to.Write(v.Z);
                }
            }

            to.Write(many);
            for (int n = 0; n < many; n++)
            {
                ref KeptTile one = ref saved.Tiles[n];
                to.Write(axes.IndexOf(one.By));
                to.Write(one.At.X);
                to.Write(one.At.Y);
                to.Write(one.High);
                to.Write((float)(saved.Filled - one.Filled));
            }

            var bytes = new byte[2 * TileCells * TileCells];
            for (int n = 0; n < many; n++)
            {
                System.Buffer.BlockCopy(saved.Tiles[n].Cells, 0, bytes, 0, bytes.Length);
                to.Write(bytes);
            }
        }

        // On the game's thread, once, when the world is come to.
        internal static bool Read(BinaryReader from)
        {
            int axesMany = from.ReadInt32();
            if (axesMany < 0 || axesMany > KeptMost)
                return false;
            var axes = new Axes[axesMany];
            Vector3 Way() => new Vector3(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
            for (int n = 0; n < axesMany; n++)
                axes[n] = new Axes { Planet = from.ReadInt64(), Origin = new Vector3D(from.ReadDouble(), from.ReadDouble(), from.ReadDouble()), East = Way(), North = Way(), Up = Way(), Laid = int.MinValue + n };
            int many = from.ReadInt32();
            if (many < 0 || many > 2 * KeptMost)
                return false;
            var tiles = new KeptTile[many];
            for (int n = 0; n < many; n++)
                tiles[n] = new KeptTile { By = axes[from.ReadInt32()], At = new Vector2I(from.ReadInt32(), from.ReadInt32()), High = from.ReadSingle(), Filled = -from.ReadSingle() };
            for (int n = 0; n < many; n++)
            {
                byte[] bytes = from.ReadBytes(2 * TileCells * TileCells);
                if (bytes.Length < 2 * TileCells * TileCells)
                    return false;
                tiles[n].Cells = new ushort[TileCells * TileCells];
                System.Buffer.BlockCopy(bytes, 0, tiles[n].Cells, 0, bytes.Length);
            }

            lock (Own)
                _brought = tiles;
            return true;
        }

        // The drawing thread's turn: what was read is older than all there is, so it goes before it. Laid when the frame of measure is there (KeptAnew).
        private static bool TakeBrought()
        {
            KeptTile[] brought = _brought;
            if (brought == null)
                return false;
            _brought = null;
            int take = Math.Min(brought.Length, KeptMost - _keptMany);
            if (take <= 0)
                return false;
            var all = new KeptTile[Math.Max(256, take + _keptMany)];
            Array.Copy(brought, brought.Length - take, all, 0, take);
            for (int n = 0; n < take; n++)
                all[n].Filled += Filled;
            Array.Copy(KeptAll, 0, all, take, _keptMany);
            KeptAll = all;
            _keptMany += take;
            return true;
        }
    }
}
