using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using HarmonyLib;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using VRage.GameServices;

// tools\store-check.ps1 builds a small program of this name that uses what is in here directly.
[assembly: InternalsVisibleTo("WsStoreCheck")]

namespace WeatherSurfaces
{
    /// <summary>
    /// What the plugin keeps with a world from one visit to the next, and the one place it is kept.
    ///
    /// Any part of the plugin can hand its state over to be kept. All of it goes into one file of ours in the world's own
    /// folder at the moment the game saves the world (autosave, a save by hand, on quitting, save as), and it is given
    /// back when the world is loaded, before the part takes its first step. So the weather belongs to the world the way
    /// everything else in it does: a world left without saving goes back to the weather of its last save, a backup brings
    /// its own weather back with it, and a copy of a world has a copy of its weather.
    ///
    /// HOW A PART USES IT. When it starts, on the game's thread and before its first step, it registers:
    ///
    ///     bool goesOn = WorldStore.Register("weather/" + planet.EntityId, 1,
    ///         copy:  () => model.CopyOut(),                         // quick: the game stands still meanwhile
    ///         write: (state, to) => ((ModelState)state).Write(to),  // on a worker: only what copy gave, nothing live
    ///         read:  (from, version) => model.TakeBack(from));      // at once, inside Register; true: taken up
    ///     if (!goesOn)
    ///         model.BeginAfresh(WorldStore.Seed);
    ///
    /// and when it stops while the world goes on (another planet, its switch), it lets go:
    ///
    ///     WorldStore.Release("weather/" + planet.EntityId);         // its state as it is now stays with the world
    ///
    ///   name     Anything that stays the same from build to build. A part that has one state to a planet puts the
    ///            planet's EntityId behind a stroke, as above: the game keeps that number with the world.
    ///   version  The part's own number for the form its bytes are in. `read` is told the number they were written with, so
    ///            an older form can still be read. A newer one than this build's is never offered.
    ///   copy     Called on the game's thread: at every save, when the part is released, at a hot reload, and in someone
    ///            else's world every few minutes and on leaving it. It must ask nothing of the game (the world may be gone
    ///            by then) and should take a few thousandths of a second at the most. If a thread of the part's own is in the
    ///            middle of a step, hand out the last whole state or wait for the step to end. Null means there is nothing to
    ///            keep yet: whatever was kept before then stays. WorldStore.Nothing means there is nothing to keep any more:
    ///            what was kept before is thrown away.
    ///   write    Called with what `copy` gave, at a save on a worker as a rule. (On the game's thread when the part is released, at a
    ///            hot reload, and if the game itself writes its save there, as when its window is closed.) There is no need to make
    ///            the bytes small: that is done here, and runs of numbers pack best as plain floats or ints one after another.
    ///   read     Called on the game's thread, inside Register, if the world has something under that name. If it answers
    ///            false or throws, what it was given is set aside and the part is to begin afresh.
    ///
    /// Registering ends with the visit: the part registers again in the next world. Registering a name again gives back
    /// what was last kept under it, which is the state at the last save if it was not released: that is the way to go on
    /// after an error. Forget(name) throws away what is kept, for a part that is to begin afresh on purpose, and for a name
    /// that is no longer used. KeepLast("weather/", 2) throws away all but the two last let go of those names that
    /// nobody has registered: a part with a state for each planet calls it when it registers, or a world with many planets
    /// carries them all along in every save and every backup.
    ///
    /// Seed is a number that stands for the world. It is worked out from the world itself the first time and kept in the
    /// file from then on, and is there to be mixed into a part's own chance: the weather of two worlds then differs even
    /// if both were made from the same template, in which case the planets and even the game's own number for the world
    /// (MySession.WorldId) are the same in both.
    ///
    /// WHERE THE FILE GOES (docs-research/refactor/facts-world-save.md has all of it, from the game's code). The game writes a
    /// save into a folder beside the world's files, copies that over them, deletes whatever else is there, and then
    /// makes its backup. So our file is put into that folder with the rest, and the game treats it as one of its own. Nothing
    /// here writes, renames or deletes anything in a world's folder at any other time: with the plugin gone, the game
    /// itself clears the file away at its next save, and the world is as it was. A player in someone else's world has no
    /// folder of it and never saves it. There the file is kept in the plugin's own folder, under what the world is known
    /// by, and is written every few minutes and on leaving.
    ///
    /// Nothing here can make the game's own save fail: each step is guarded, and if a new file cannot be made, the one from
    /// before goes along in its place.
    /// </summary>
    internal static class WorldStore
    {
        /// <summary>The file's name in the world's folder. (The game leaves files of this kind out of what it publishes to the Workshop.)</summary>
        public const string FileName = "WeatherSurfaces.bin";

        private const double SpareEvery = 300.0;                // seconds between two writings in someone else's world
        private const int SparesKept = 20;                      // files of other people's worlds kept, the newest
        private const int AsideKept = 5;                        // files set aside kept, the newest
        private const int MakingWait = 20000;                   // ms the game's save waits for our bytes at the most
        private const int LeavingWait = 10000;                  // ms an unload waits for a save on its way at the most

        // ---- what there is --------------------------------------------------------------------------------------------

        private sealed class Part
        {
            public string Name;
            public int Version;
            public Func<object> Copy;
            public Action<object, BinaryWriter> Write;
            public bool Told;           // that it could not be copied or written has been said in the log
        }

        // What is kept under a name, and from which copying out it came: an earlier one never takes the place of a later one, and
        // the file has them in this order, the oldest first.
        private sealed class Kept
        {
            public WorldFile.Section Section;
            public long Turn;
        }

        // The world the game is in: what is registered in it, and the last there is of each section.
        private sealed class World
        {
            public readonly object Gate = new object();
            public MySession Session;
            public string Name => Session.Name ?? string.Empty;
            public ulong Seed;
            public string Folder;       // the world's own folder, if it is ours to save: the file goes with the game's saves
            public string Spare;        // otherwise: the file in the plugin's own folder
            public bool Looked;         // the file has been looked for (not while the switch is off)
            public bool Changed;        // something kept is other than what was last copied out, with no part registered to show for it
            public readonly Dictionary<string, Part> Parts = new Dictionary<string, Part>(StringComparer.Ordinal);
            public readonly Dictionary<string, Kept> Stored = new Dictionary<string, Kept>(StringComparer.Ordinal);

            public DateTime Written;    // when the file was last written, this PC's own time; nothing yet: the first moment there is
            public int Size, Count;
            public bool Now;            // in this visit
            public long NextSpare;
            public long SpareTurn;      // the copying out that the file in the plugin's folder is of
            public string Trouble;      // what went wrong last, until a writing goes well
        }

        // One writing of the file: what was copied out for it on the game's thread, and later its bytes.
        private sealed class Job
        {
            public readonly object Gate = new object();
            public readonly ManualResetEventSlim Passed = new ManualResetEventSlim(false);      // the game's save has gone past the point where the file goes in
            public World Of;
            public long Turn;
            public long Began;
            public string From;                     // the world's folder before this save (save as moves the world to another)
            public List<Copied> Copies = new List<Copied>();
            public WorldFile File;
            public byte[] Bytes;                    // null once made: nothing to keep, or Wrong
            public int Count;
            public bool Made, Wrong, Placed;
            public double Copying, Packing;         // ms
        }

        private struct Copied
        {
            public Part Part;                       // null: nobody has registered this name in this visit, it is handed on as it is
            public object State;                    // null: what there was before is handed on
            public WorldFile.Section Before;
            public WorldFile.Section Packed;        // what went into the file
        }

        /// <summary>What `copy` answers if there is nothing to keep any more: what was kept before is thrown away.</summary>
        public static readonly object Nothing = new object();

        private static volatile World _world;
        private static MySession _refused;          // a world that could not be taken up
        private static object[] _left;              // what the copy before a hot reload handed over, until its world is taken up
        private static long _turn;
        private static bool _hooked;                // the three places in the game's save are ours to be called from

        private static readonly ConditionalWeakTable<MySessionSnapshot, Job> Jobs = new ConditionalWeakTable<MySessionSnapshot, Job>();
        private static readonly List<Job> Waiting = new List<Job>();        // copied out, and the game's save not there yet
        [ThreadStatic] private static Job _writing;                         // the save this thread is writing for the game

        private static string SpareDir => Path.Combine(ShaderInstaller.DataDir, "worlds");
        private static string AsideDir => Path.Combine(SpareDir, "set aside");

        private static MySession Session
        {
            get
            {
                // (Outside the game, in the checks, asking may throw.)
                try { return MySession.Static; }
                catch { return null; }
            }
        }

        // ---- for the parts --------------------------------------------------------------------------------------------

        /// <summary>
        /// Hands a part's state over to be kept with the world the game is in, from now until the world is left. On the
        /// game's thread. If something is kept under the name already, `read` is called with it before this returns. True if it
        /// was taken up; false if there was nothing, or nothing that could be used: the part then begins afresh.
        /// </summary>
        public static bool Register(string name, int version, Func<object> copy, Action<object, BinaryWriter> write, Func<BinaryReader, int, bool> read)
        {
            World world = TakeUp(Session);
            if (world == null)
                return false;

            Look(world);
            WorldFile.Section section;
            lock (world.Gate)
            {
                world.Parts[name] = new Part { Name = name, Version = version, Copy = copy, Write = write };
                section = world.Stored.TryGetValue(name, out Kept kept) ? kept.Section : null;
            }

            if (section == null)
                return false;

            string why;
            if (section.Version > version)
                why = "it was written by a newer build (version " + section.Version + ", this one reads up to " + version + ")";
            else
            {
                byte[] plain = section.Unpacked(out why);
                if (plain != null)
                {
                    try
                    {
                        using (var from = new BinaryReader(new MemoryStream(plain, false), Encoding.UTF8))
                        {
                            if (read(from, section.Version))
                                return true;
                        }

                        why = "it was not accepted (version " + section.Version + ")";
                    }
                    catch (Exception ex)
                    {
                        why = "reading it failed (" + ex.Message + ")";
                    }
                }
            }

            // It is of no use to this build, and the next save puts the part's new state in its place: so a copy is set aside.
            lock (world.Gate)
                world.Stored.Remove(name);
            var alone = new WorldFile { World = world.Name, Seed = world.Seed, Written = DateTime.UtcNow.Ticks, Build = Plugin.BuildStamp };
            alone.Sections.Add(section);
            SetAside(world, alone.ToBytes(), "\"" + name + "\" was kept with the world, but " + why + ". It begins afresh");
            return false;
        }

        /// <summary>The part stops, and the world goes on: its state as it is now stays with the world, and is given back if the name is registered again.</summary>
        public static void Release(string name)
        {
            World world = _world;
            if (world == null)
                return;

            Part part;
            lock (world.Gate)
            {
                if (!world.Parts.TryGetValue(name, out part))
                    return;
                world.Parts.Remove(name);
            }

            PutDown(world, part);
        }

        /// <summary>Throws away what is kept under a name: for a part that is to begin afresh on purpose, or a name that is no longer used.</summary>
        public static void Forget(string name)
        {
            World world = TakeUp(Session);
            if (world == null)
                return;

            Look(world);
            lock (world.Gate)
            {
                world.Parts.Remove(name);
                world.Changed |= world.Stored.Remove(name);
            }
        }

        /// <summary>Of the names that begin like this and that no part has registered, only the last few let go stay kept.</summary>
        public static void KeepLast(string beginning, int count)
        {
            World world = TakeUp(Session);
            if (world == null)
                return;

            Look(world);
            lock (world.Gate)
            {
                List<string> older = world.Stored.Where(kept => kept.Key.StartsWith(beginning, StringComparison.Ordinal) && !world.Parts.ContainsKey(kept.Key))
                    .OrderByDescending(kept => kept.Value.Turn).Skip(count).Select(kept => kept.Key).ToList();
                foreach (string name in older)
                    world.Changed |= world.Stored.Remove(name);
            }
        }

        /// <summary>The number that stands for the world the game is in (see above); nought with no world.</summary>
        public static ulong Seed
        {
            get
            {
                World world = TakeUp(Session);
                if (world == null)
                    return 0UL;
                Look(world);
                return world.Seed;
            }
        }

        // A part's state as it is now is put with what is kept, as bytes, on this thread. (If there is none or it cannot be had, what
        // was kept before stays.)
        private static void PutDown(World world, Part part)
        {
            try
            {
                object state = part.Copy();
                if (state == null)
                    return;
                WorldFile.Section section = ReferenceEquals(state, Nothing) ? null : WrittenBy(part, state);
                lock (world.Gate)
                {
                    if (section == null)
                        world.Stored.Remove(part.Name);
                    else
                        world.Stored[part.Name] = new Kept { Section = section, Turn = Interlocked.Increment(ref _turn) };
                    world.Changed = true;
                }
            }
            catch (Exception ex)
            {
                Tell(part, ex);
            }
        }

        private static WorldFile.Section WrittenBy(Part part, object state)
        {
            using (var memory = new MemoryStream())
            using (var to = new BinaryWriter(memory, Encoding.UTF8))
            {
                part.Write(state, to);
                to.Flush();
                return WorldFile.Section.Of(part.Name, part.Version, memory.ToArray());
            }
        }

        // (Said once to a visit: a part that fails once fails at every save, and the game saves every few minutes.)
        private static void Tell(Part part, Exception ex)
        {
            if (part.Told)
                return;
            part.Told = true;
            Plugin.Log("World store: the state of \"" + part.Name + "\" could not be copied out, so what was kept of it before is kept on: " + ex);
        }

        // ---- taking a world up ----------------------------------------------------------------------------------------

        // The world the game is in, taken up if it has not been yet. Null: there is none. (A world is taken up by whoever asks
        // first: the first update in it, a part that starts, or a save: a campaign's mission is saved before there is any update.)
        private static World TakeUp(MySession session)
        {
            World world = _world;
            if (session == null || ReferenceEquals(session, _refused))
                return null;
            if (world != null && ReferenceEquals(world.Session, session))
                return world;

            try
            {
                if (world != null)
                    Let(world);
                return Begin(session);
            }
            catch (Exception ex)
            {
                // (Not tried again in this visit: the parts begin afresh, as they would with nothing kept.)
                _refused = session;
                Plugin.Log("World store: nothing can be kept with this world: " + ex);
                return null;
            }
        }

        private static World Begin(MySession session)
        {
            // Whether the world is ours to save is what the game says it is, never a matter of the path: in someone else's world
            // the path names a folder among this player's own saves, which may be a world of his with the same name. (And there the
            // session is there for a while before anything of the world is: without its name there is no world yet.)
            bool ours = Sync.IsServer;
            if (!ours && string.IsNullOrEmpty(session.Name))
                return null;
            var world = new World { Session = session };
            string folder = session.CurrentPath;
            ulong stands = StandsFor(session, ours);
            world.Seed = stands;
            if (ours && _hooked && !string.IsNullOrEmpty(folder))
                world.Folder = folder;
            else
                world.Spare = Path.Combine(SpareDir, Plainly(world.Name) + "-" + stands.ToString("X16", CultureInfo.InvariantCulture) + ".bin");
            world.NextSpare = Stopwatch.GetTimestamp() + (long)(SpareEvery * Stopwatch.Frequency);

            TakeLeft(world);
            _world = world;
            return world;
        }

        // A number for what a world is known by. Ours: the folder it is in, of which there is only one by that name. Someone
        // else's: what stays the same from visit to visit (the game's own number for it is the template's, and a server's number may
        // be a new one each time it starts). The host's name goes into the number and is written nowhere.
        private static ulong StandsFor(MySession session, bool ours)
        {
            var facts = new StringBuilder();
            facts.Append(session.WorldId.ToString("N")).Append('|');
            facts.Append(session.Settings == null ? 0 : session.Settings.ProceduralSeed).Append('|');
            if (ours)
                facts.Append("own|").Append(Path.GetFileName((session.CurrentPath ?? string.Empty).TrimEnd('/', '\\')));
            else
                facts.Append("other|").Append(session.Name).Append('|').Append(MyMultiplayer.Static?.HostName);
            byte[] bytes = Encoding.UTF8.GetBytes(facts.ToString());
            ulong sum = WorldFile.Sum(bytes, bytes.Length);
            return sum == 0UL ? 1UL : sum;
        }

        private static string Plainly(string name)
        {
            var plain = new StringBuilder();
            foreach (char c in name ?? string.Empty)
                if (plain.Length < 40 && (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == ' ' || c == '-' || c == '_'))
                    plain.Append(c);
            string said = plain.ToString().Trim();
            return said.Length == 0 ? "world" : said;
        }

        // Looks for the file of the world, once, and takes its sections. (Not while the switch is off. Switched on again in the
        // middle of a visit it is looked for then: what nobody has registered is still to be had from it.)
        private static void Look(World world)
        {
            if (world.Looked || !WeatherState.KeepWithWorld)
                return;
            world.Looked = true;

            // The file itself; and if there is none that can be used, the whole one that is left beside the world if the game
            // went down in the middle of copying a save over it.
            string[] places = world.Folder != null
                ? new[] { Path.Combine(world.Folder, FileName), Path.Combine(world.Folder, ".new", FileName) }
                : new[] { world.Spare };
            foreach (string path in places)
            {
                string why;
                try
                {
                    if (!File.Exists(path))
                        continue;

                    byte[] bytes = ReadAll(path);
                    WorldFile file = WorldFile.Read(bytes, out why);
                    if (file != null)
                    {
                        TakeFrom(world, file, bytes.Length);
                        return;
                    }

                    SetAside(world, bytes, "the file kept with the world cannot be used: " + why + ". What it held begins afresh");
                }
                catch (Exception ex)
                {
                    world.Trouble = "the file could not be read: " + Short(ex);
                    Plugin.Log("World store: the file kept with \"" + world.Name + "\" could not be read, so the weather begins afresh: " + ex);
                }
            }

            if (world.Trouble == null)
                Plugin.Log("World store: nothing is kept with \"" + world.Name + "\" yet" + (world.Folder == null ? " (someone else's world: what there is goes into the plugin's own folder)." : "."));
        }

        private static void TakeFrom(World world, WorldFile file, int size)
        {
            lock (world.Gate)
            {
                foreach (WorldFile.Section section in file.Sections)
                    if (!world.Stored.ContainsKey(section.Name) && !world.Parts.ContainsKey(section.Name))
                        world.Stored[section.Name] = new Kept { Section = section, Turn = Interlocked.Increment(ref _turn) };
                if (file.Seed != 0UL)
                    world.Seed = file.Seed;
                if (!world.Now)
                {
                    world.Written = file.Written > 0L && file.Written < DateTime.MaxValue.Ticks ? new DateTime(file.Written, DateTimeKind.Utc).ToLocalTime() : default;
                    world.Size = size;
                    world.Count = file.Sections.Count;
                }
            }

            TimeSpan played = world.Session.ElapsedGameTime, then = new TimeSpan(file.Played);
            Plugin.Log("World store: found what is kept with \"" + world.Name + "\": " + SaySize(size) + ", " + SayParts(file.Sections.Count) + " ("
                + string.Join(", ", file.Sections.Select(section => section.Name)) + "), written " + SayDate(world.Written) + " at " + SayPlayed(then) + " of game time; the world is at " + SayPlayed(played) + ".");
        }

        // The world is left. In one of our own the game has saved it or not, as the player wished, and the file went along or did not.
        // In someone else's the last of it is written now.
        private static void Let(World world)
        {
            if (ReferenceEquals(_world, world))
                _world = null;
            if (world.Spare != null)
                WriteSpare(world, false);
        }

        /// <summary>On the game's thread at the start of every update, before any part steps: notices a world that has been entered or left.</summary>
        public static void Update()
        {
            try
            {
                MySession session = Session;
                World world = _world;
                if (world != null && !ReferenceEquals(world.Session, session))
                {
                    Let(world);
                    world = null;
                }

                if (session == null)
                {
                    _refused = null;
                    return;
                }

                // (Someone else's world is taken up by the first part that starts in it: the session is there well before the world is.)
                if (world == null)
                {
                    if (!Sync.IsServer)
                        return;
                    world = TakeUp(session);
                }

                if (world == null)
                    return;
                Look(world);

                if (world.Spare != null && Stopwatch.GetTimestamp() >= world.NextSpare)
                {
                    world.NextSpare = Stopwatch.GetTimestamp() + (long)(SpareEvery * Stopwatch.Frequency);
                    WriteSpare(world, false);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log("World store: " + ex);
            }
        }

        // ---- copying out, and the bytes -------------------------------------------------------------------------------

        // Everything the world has to keep, as it is at this moment. On the game's thread.
        private static Job CopyOut(World world, string from)
        {
            long began = Stopwatch.GetTimestamp();
            var job = new Job
            {
                Of = world,
                From = from,
                Began = began,
                Turn = Interlocked.Increment(ref _turn),
                File = new WorldFile
                {
                    World = world.Name,
                    Played = world.Session.ElapsedGameTime.Ticks,
                    Written = DateTime.UtcNow.Ticks,
                    Build = Plugin.BuildStamp,
                    Seed = world.Seed
                }
            };

            List<Part> parts;
            lock (world.Gate)
            {
                parts = world.Parts.Values.ToList();
                foreach (KeyValuePair<string, Kept> kept in world.Stored.OrderBy(kept => kept.Value.Turn))
                    if (!world.Parts.ContainsKey(kept.Key))
                        job.Copies.Add(new Copied { Before = kept.Value.Section });
                world.Changed = false;
            }

            foreach (Part part in parts)
            {
                var copied = new Copied { Part = part };
                lock (world.Gate)
                    copied.Before = world.Stored.TryGetValue(part.Name, out Kept kept) ? kept.Section : null;
                try
                {
                    copied.State = part.Copy();
                    if (ReferenceEquals(copied.State, Nothing))
                    {
                        copied.State = copied.Before = null;
                        lock (world.Gate)
                            world.Stored.Remove(part.Name);
                    }
                }
                catch (Exception ex)
                {
                    Tell(part, ex);
                }

                if (copied.State != null || copied.Before != null)
                    job.Copies.Add(copied);
            }

            job.Copying = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
            return job;
        }

        // The job's bytes. Whichever thread asks first makes them (the worker started for it, or the one that writes the game's
        // save, if it gets there sooner); another waits for it.
        private static byte[] Make(Job job, int wait, out bool wrong)
        {
            wrong = true;
            if (!Monitor.TryEnter(job.Gate, wait))
                return null;

            try
            {
                if (!job.Made)
                {
                    job.Made = true;
                    long began = Stopwatch.GetTimestamp();
                    try
                    {
                        Faults.Trip(Faults.WorldKeeping);
                        for (int n = 0; n < job.Copies.Count; n++)
                        {
                            Copied copied = job.Copies[n];
                            WorldFile.Section section = null;
                            if (copied.State != null)
                            {
                                try
                                {
                                    section = WrittenBy(copied.Part, copied.State);
                                }
                                catch (Exception ex)
                                {
                                    Tell(copied.Part, ex);
                                }
                            }

                            copied.State = section == null ? null : copied.State;
                            copied.Packed = (section ?? copied.Before)?.Packed();
                            if (copied.Packed != null)
                                job.File.Sections.Add(copied.Packed);
                            job.Copies[n] = copied;
                        }

                        job.Count = job.File.Sections.Count;
                        if (job.Count > 0)
                            job.Bytes = job.File.ToBytes();

                        // What is kept now is the last there is of each, should a part fail at the next save or begin again. (What was only
                        // handed on is as old as it was, and is now at least packed.)
                        lock (job.Of.Gate)
                        {
                            foreach (Copied copied in job.Copies)
                            {
                                if (copied.Packed == null)
                                    continue;
                                string name = copied.Packed.Name;
                                bool any = job.Of.Stored.TryGetValue(name, out Kept kept);
                                if (copied.State != null ? any ? kept.Turn <= job.Turn : job.Of.Parts.ContainsKey(name) : any && ReferenceEquals(kept.Section, copied.Before))
                                    job.Of.Stored[name] = new Kept { Section = copied.Packed, Turn = copied.State != null ? job.Turn : kept.Turn };
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        job.Wrong = true;
                        job.Bytes = null;
                        job.Of.Trouble = "the last one could not be made: " + Short(ex);
                        Plugin.Log("World store: the file could not be made. " + Faults.Stop(Faults.WorldKeeping, ex) + " " + ex);
                    }

                    job.Copies = null;
                    job.File = null;
                    job.Packing = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                }

                wrong = job.Wrong;
                return job.Bytes;
            }
            finally
            {
                Monitor.Exit(job.Gate);
            }
        }

        private static void NoteWritten(Job job, string where)
        {
            World world = job.Of;
            lock (world.Gate)
            {
                world.Written = DateTime.Now;
                world.Size = job.Bytes.Length;
                world.Count = job.Count;
                world.Now = true;
                world.Trouble = null;
            }

            Plugin.Log("World store: " + where + ", " + SaySize(job.Bytes.Length) + ", " + SayParts(job.Count) + " (copied out in "
                + job.Copying.ToString("0.0", CultureInfo.InvariantCulture) + " ms, made into bytes beside the game in " + job.Packing.ToString("0", CultureInfo.InvariantCulture) + " ms).");
        }

        // ---- with the game's save -------------------------------------------------------------------------------------

        public static void Apply(Harmony harmony)
        {
            _hooked = false;
            try
            {
                MethodInfo copying = AccessTools.Method(typeof(MySession), nameof(MySession.Save), new[] { typeof(MySessionSnapshot).MakeByRefType(), typeof(string), typeof(Action<SaveProgress>) });
                MethodInfo writing = AccessTools.Method(typeof(MySessionSnapshot), nameof(MySessionSnapshot.Save), new[] { typeof(Func<bool>), typeof(string), typeof(Action<SaveProgress>) });
                MethodInfo staging = AccessTools.Method(typeof(MyGridStorageHelper), nameof(MyGridStorageHelper.CopyGridFilesTo), new[] { typeof(string), typeof(List<MyCloudFile>) });
                if (copying == null || writing == null || staging == null)
                {
                    Plugin.Log("World store: the game's own save is not as this build knows it, so the weather is kept in the plugin's own folder instead of the world's.");
                    return;
                }

                harmony.Patch(copying, prefix: Hook(nameof(BeforeCopying)), postfix: Hook(nameof(AfterCopying)));
                harmony.Patch(writing, prefix: Hook(nameof(BeforeWriting)), finalizer: Hook(nameof(AfterWriting)));
                harmony.Patch(staging, postfix: Hook(nameof(InStaging)));
                _hooked = true;
            }
            catch (Exception ex)
            {
                Plugin.Log("World store: the game's save could not be joined, so the weather is kept in the plugin's own folder instead of the world's: " + ex);
            }
        }

        private static HarmonyMethod Hook(string name)
        {
            return new HarmonyMethod(typeof(WorldStore).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
        }

        // The game is about to copy the world in memory, on its own thread. A world that no part has started in yet is taken up
        // first, from the folder it is in now: save as moves it to another in the middle of this.
        private static void BeforeCopying(MySession __instance, out string __state)
        {
            __state = null;
            try
            {
                if (!_hooked || __instance == null || !Sync.IsServer)
                    return;
                __state = __instance.CurrentPath;
                World world = TakeUp(__instance);
                if (world != null)
                    Look(world);
            }
            catch (Exception ex)
            {
                Plugin.Log("World store: before a save: " + ex);
            }
        }

        // The copy of the world is made and nothing of it is written yet: the moment our own state is copied, so that the two are of
        // the same instant. What is copied goes with that copy of the world and no other, however many saves are on their way.
        private static void AfterCopying(MySession __instance, bool __result, MySessionSnapshot snapshot, string __state)
        {
            try
            {
                if (!_hooked || !Sync.IsServer)
                    return;
                World world = TakeUp(__instance);
                if (world == null || world.Folder == null)
                    return;

                // (Save as has moved the world to another folder: a hot reload finds it again by the folder it is in.)
                if (!string.IsNullOrEmpty(__instance.CurrentPath))
                    world.Folder = __instance.CurrentPath;
                if (!__result || snapshot == null || !WeatherState.KeepWithWorld || Faults.Holds(Faults.WorldKeeping))
                    return;

                Job job = CopyOut(world, __state);
                Jobs.Add(snapshot, job);
                lock (Waiting)
                {
                    // (A copy that is never written, whatever the reason, is not to be waited for at some later unload.)
                    Waiting.RemoveAll(old => job.Began - old.Began > 120 * Stopwatch.Frequency);
                    Waiting.Add(job);
                }

                ThreadPool.UnsafeQueueUserWorkItem(made => Make((Job)made, Timeout.Infinite, out _), job);
            }
            catch (Exception ex)
            {
                Plugin.Log("World store: the state could not be copied out for this save. " + Faults.Stop(Faults.WorldKeeping, ex) + " " + ex);
            }
        }

        // The game begins to write one of its copies, on a worker or on its own thread: until it ends, what this thread writes is of
        // that copy.
        private static void BeforeWriting(MySessionSnapshot __instance, out object __state)
        {
            __state = _writing;
            _writing = __instance != null && Jobs.TryGetValue(__instance, out Job job) ? job : null;
        }

        private static void AfterWriting(bool __result, object __state)
        {
            Job job = _writing;
            _writing = __state as Job;
            if (job == null)
                return;

            try
            {
                job.Passed.Set();
                lock (Waiting)
                    Waiting.Remove(job);
                if (__result && job.Placed && job.Bytes != null)
                    NoteWritten(job, "kept with \"" + job.Of.Name + "\" as the game saved it");
            }
            catch (Exception ex)
            {
                Plugin.Log("World store: after a save: " + ex);
            }
        }

        // The game has written its own files into the folder beside the world's and is about to copy them over: ours goes in with
        // them. (The copying over, the backup and clearing away what is old are then all the game's doing.)
        private static void InStaging(string dirPath, List<MyCloudFile> fileList)
        {
            Job job = _writing;
            string path = null;
            try
            {
                if (!WeatherState.KeepWithWorld || string.IsNullOrEmpty(dirPath))
                    return;

                path = Path.Combine(dirPath, FileName);
                bool wrong = true;
                byte[] bytes = job == null ? null : Make(job, MakingWait, out wrong);
                if (bytes != null)
                    File.WriteAllBytes(path, bytes);
                else if (wrong)
                {
                    // There should be one and it could not be made (or the copy of the world was made before this build of the plugin was
                    // loaded): the one from before goes along, or the game would clear it away.
                    string before = Path.Combine(job?.From ?? Path.GetDirectoryName(dirPath) ?? string.Empty, FileName);
                    if (!File.Exists(before))
                        return;
                    File.Copy(before, path, true);
                    Plugin.Log("World store: nothing new could be kept at this save; what was kept before goes along with it.");
                }
                else
                    return;

                if (job != null)
                    job.Placed = true;
                fileList?.Add(new MyCloudFile(path));
            }
            catch (Exception ex)
            {
                // (Part of a file must not be copied over a whole one.)
                try
                {
                    if (path != null && File.Exists(path))
                        File.Delete(path);
                }
                catch
                {
                }

                if (job != null)
                    job.Of.Trouble = "the last one could not be written: " + Short(ex);
                Plugin.Log("World store: the file could not be put with the game's save. " + Faults.Stop(Faults.WorldKeeping, ex) + " " + ex);
            }
            finally
            {
                job?.Passed.Set();
            }
        }

        // ---- in someone else's world ------------------------------------------------------------------------------------

        private static readonly object SpareGate = new object();

        private static void WriteSpare(World world, bool wait)
        {
            try
            {
                if (!WeatherState.KeepWithWorld || Faults.Holds(Faults.WorldKeeping))
                    return;
                lock (world.Gate)
                    if (world.Parts.Count == 0 && !world.Changed)
                        return;

                Job job = CopyOut(world, null);
                if (wait)
                    WriteSpare(job);
                else
                    ThreadPool.UnsafeQueueUserWorkItem(written => WriteSpare((Job)written), job);
            }
            catch (Exception ex)
            {
                world.Trouble = "the last one could not be made: " + Short(ex);
                Plugin.Log("World store: the state could not be copied out. " + Faults.Stop(Faults.WorldKeeping, ex) + " " + ex);
            }
        }

        private static void WriteSpare(Job job)
        {
            World world = job.Of;
            try
            {
                byte[] bytes = Make(job, Timeout.Infinite, out _);
                if (bytes == null)
                    return;

                lock (SpareGate)
                {
                    // (Of two that were made one after the other, the later one is not to be written over by the earlier.)
                    if (job.Turn < world.SpareTurn)
                        return;
                    WriteBeside(world.Spare, bytes);
                    world.SpareTurn = job.Turn;
                    KeepNewest(SpareDir, SparesKept);
                }

                NoteWritten(job, "kept for \"" + world.Name + "\", someone else's world, in the plugin's own folder");
            }
            catch (Exception ex)
            {
                world.Trouble = "the last one could not be written: " + Short(ex);
                Plugin.Log("World store: the file in the plugin's folder could not be written. " + Faults.Stop(Faults.WorldKeeping, ex) + " " + ex);
            }
        }

        // ---- files --------------------------------------------------------------------------------------------------------

        // (Opened so that nobody else is kept from it, and let go at once: the game fails a whole save if a file in the world's
        // folder is held open by someone.)
        private static byte[] ReadAll(string path)
        {
            for (int tries = 1; ; tries++)
            {
                try
                {
                    using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var bytes = new byte[checked((int)from.Length)];
                        int at = 0, got;
                        while (at < bytes.Length && (got = from.Read(bytes, at, bytes.Length - at)) > 0)
                            at += got;
                        if (at < bytes.Length)
                            Array.Resize(ref bytes, at);
                        return bytes;
                    }
                }
                catch (IOException) when (tries < 5)
                {
                    // (Held by something that looks at every new file, as a virus scanner does: it lets go in a moment, and the weather
                    // of a world is worth half a second of its loading.)
                    Thread.Sleep(50 * tries);
                }
            }
        }

        // Written whole beside the old one and onto the disk, and only then put in its place: at no moment is there half a file
        // under the name.
        private static void WriteBeside(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string beside = path + ".tmp";
            using (var to = new FileStream(beside, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                to.Write(bytes, 0, bytes.Length);
                to.Flush(true);
            }

            for (int tries = 1; ; tries++)
            {
                try
                {
                    if (File.Exists(path))
                        File.Replace(beside, path, null);
                    else
                        File.Move(beside, path);
                    return;
                }
                catch (IOException) when (tries < 4)
                {
                    // (Something is looking at the old one, as a virus scanner does: it is done in a moment.)
                    Thread.Sleep(50 * tries);
                }
            }
        }

        // A file or a section that is of no use to this build is never just lost: it is put into the plugin's folder, and the log says so.
        private static void SetAside(World world, byte[] bytes, string why)
        {
            string path = null;
            try
            {
                Directory.CreateDirectory(AsideDir);
                string name = Plainly(world.Name) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
                path = Path.Combine(AsideDir, name + ".bin");
                for (int more = 2; File.Exists(path); more++)
                    path = Path.Combine(AsideDir, name + " " + more.ToString(CultureInfo.InvariantCulture) + ".bin");
                File.WriteAllBytes(path, bytes);
                KeepNewest(AsideDir, AsideKept);
            }
            catch (Exception ex)
            {
                path = null;
                Plugin.Log("World store: a file could not be set aside: " + ex.Message);
            }

            Plugin.Log("World store: \"" + world.Name + "\": " + why + "." + (path == null ? string.Empty : " It was set aside as " + path));
        }

        private static void KeepNewest(string folder, int count)
        {
            foreach (FileInfo old in new DirectoryInfo(folder).GetFiles("*.bin").OrderByDescending(file => file.LastWriteTimeUtc).Skip(count))
            {
                try { old.Delete(); }
                catch { }
            }
        }

        // ---- across a hot reload ------------------------------------------------------------------------------------------

        /// <summary>
        /// On unload, before any part is let go: a save that is on its way is waited for (the next copy of the plugin knows nothing
        /// of it, and the game would clear our file away), and for a hot reload everything the world has to keep is left for the
        /// next copy, as it is at this moment and not as at the last save. Otherwise, in someone else's world, it is written.
        /// </summary>
        public static void Leave(bool reloading)
        {
            try
            {
                Job[] waiting;
                lock (Waiting)
                    waiting = Waiting.ToArray();
                long until = Stopwatch.GetTimestamp() + LeavingWait * Stopwatch.Frequency / 1000;
                foreach (Job job in waiting)
                {
                    long left = (until - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
                    if (!job.Passed.Wait((int)Math.Max(left, 0L)))
                        Plugin.Log("World store: the game was still writing a save when the plugin was unloaded; the weather may be missing from it. The next save has it again.");
                }

                World world = _world;
                _world = null;
                if (world == null)
                    return;
                if (!reloading)
                {
                    if (world.Spare != null)
                        WriteSpare(world, true);
                    return;
                }

                List<Part> parts;
                lock (world.Gate)
                    parts = world.Parts.Values.ToList();
                foreach (Part part in parts)
                    PutDown(world, part);

                var rows = new List<object[]>();
                lock (world.Gate)
                {
                    foreach (WorldFile.Section section in world.Stored.Values.OrderBy(kept => kept.Turn).Select(kept => kept.Section))
                        rows.Add(new object[] { section.Name, section.Version, section.Form, section.Length, section.Mark, section.Bytes, section.Loose });
                }

                ReloadRecord.Leave("world store", new object[] { world.Folder ?? world.Spare, world.Seed, world.Looked, world.Written, world.Size, world.Count, world.Now, rows.ToArray() });
            }
            catch (Exception ex)
            {
                Plugin.Log("World store: on unloading: " + ex);
            }
        }

        /// <summary>On load: what the copy before left is held until its world is taken up.</summary>
        public static void Arrive()
        {
            _left = ReloadRecord.Take("world store", true) as object[];
        }

        private static void TakeLeft(World world)
        {
            object[] left = _left;
            _left = null;
            if (left == null || left.Length != 8 || !(left[0] is string place) || !(left[1] is ulong seed) || !(left[2] is bool looked) || !(left[3] is DateTime written)
                || !(left[4] is int size) || !(left[5] is int count) || !(left[6] is bool now) || !(left[7] is object[][] rows) || place != (world.Folder ?? world.Spare))
                return;

            foreach (object[] row in rows)
            {
                if (row != null && row.Length == 7 && row[0] is string name && row[1] is int version && row[2] is byte form && row[3] is int length && row[4] is ulong mark
                    && row[5] is byte[] bytes && row[6] is bool loose)
                    world.Stored[name] = new Kept { Section = new WorldFile.Section(name, version, form, length, mark, bytes, loose), Turn = Interlocked.Increment(ref _turn) };
            }

            world.Changed = world.Stored.Count > 0;
            world.Seed = seed;
            world.Looked = looked;      // (what was found in the file is among the rows)
            world.Written = written;
            world.Size = size;
            world.Count = count;
            world.Now = now;
        }

        // ---- what is said of it ------------------------------------------------------------------------------------------

        /// <summary>For the menu and the chat: when the file was last written and how large it is.</summary>
        public static string Status
        {
            get
            {
                try
                {
                    World world = _world;
                    if (!WeatherState.KeepWithWorld)
                        return world == null ? "Not kept: switched off." : "Not kept: switched off. What was kept goes from the world's folder at the next save.";
                    if (world == null)
                        return "No world yet.";

                    var say = new StringBuilder();
                    lock (world.Gate)
                    {
                        string what = SaySize(world.Size) + ", " + SayParts(world.Count);
                        if (world.Now)
                            say.Append("Last written ").Append(world.Written.ToString("HH:mm", CultureInfo.InvariantCulture)).Append(", ").Append(what).Append('.');
                        else if (world.Count > 0)
                            say.Append("Found with the world: written ").Append(SayDate(world.Written)).Append(", ").Append(what).Append('.');
                        else
                            say.Append(world.Parts.Count == 0 ? "Nothing to keep yet." : world.Folder != null ? "Not written yet: it goes with the game's next save." : "Not written yet.");
                        if (world.Folder == null)
                            say.Append(" Kept in the plugin's own folder: this world is saved by someone else.");
                        if (world.Trouble != null)
                            say.Append(" TROUBLE: ").Append(world.Trouble).Append('.');
                    }

                    return say.ToString();
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            }
        }

        // (For a line in the menu: the first of it, without the paths that errors about files are full of.)
        private static string Short(Exception ex)
        {
            string message = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
            int path = message.IndexOf('\''), end = path < 0 ? -1 : message.IndexOf('\'', path + 1);
            if (end > 0)
                message = message.Substring(0, path) + FileName + message.Substring(end + 1);
            return message.Trim().TrimEnd('.');
        }

        private static string SaySize(int bytes)
        {
            return bytes >= 1024 * 1024 ? (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
                : (bytes / 1024.0).ToString(bytes >= 10240 ? "0" : "0.0", CultureInfo.InvariantCulture) + " KB";
        }

        private static string SayParts(int count)
        {
            return count == 1 ? "1 part" : count.ToString(CultureInfo.InvariantCulture) + " parts";
        }

        private static string SayDate(DateTime when)
        {
            return when == default ? "at an unknown time" : when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        private static string SayPlayed(TimeSpan played)
        {
            return ((long)played.TotalHours).ToString(CultureInfo.InvariantCulture) + played.ToString("\\:mm\\:ss", CultureInfo.InvariantCulture);
        }
    }
}
