using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sandbox.Game.World;

namespace WeatherSurfaces
{
    /// <summary>
    /// What one copy of the plugin's logic hands to the next across a hot reload: the one hand-over there is.
    ///
    /// A hot reload loads a new copy of the logic and every static in it starts from nothing. Whatever is to go on
    /// from where it stood is left here by its owner as the old copy unloads (Leave), sent across when the unload
    /// is done (Send), and taken up by the same owner in the new copy (Arrive, then Take). Owners so far: the
    /// weather model's whole state, the planet record's survey and which planets it held, the registry of stopped
    /// parts, the drift of the cloud's lumps, which set of shader files the game last loaded, and everything that is
    /// kept with the world (WorldStore.cs).
    ///
    /// The two copies share no types of the plugin's, so everything left here is made only of the framework's own
    /// types (numbers, strings, arrays of them). Each owner checks what it takes: a thing left by a build that
    /// kept it in another form is not taken up, and that owner starts from nothing as it always did.
    ///
    /// It is kept in the application's own table of named things, which both copies can reach, for the moment
    /// between the unload and the load, and taken out of it on arrival.
    /// </summary>
    internal static class ReloadRecord
    {
        private const string Slot = "WeatherSurfaces.Reload";
        private const string LeftAt = "left at", LeftIn = "left in";

        // A record older than this was not left by the copy just unloaded. (A reload takes a second or two.)
        private const double GoodFor = 120.0;

        private static readonly object Gate = new object();
        private static Dictionary<string, object> _leaving;     // being filled as this copy unloads
        private static Dictionary<string, object> _arrived;     // what the copy before left, less what has been taken
        private static bool _sameWorld;

        // The world the game is in, by name; empty with none.
        private static string World()
        {
            try
            {
                return MySession.Static?.Name ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>On unload: leaves a thing for the next copy, under a name. Only the framework's own types.</summary>
        public static void Leave(string name, object value)
        {
            lock (Gate)
            {
                if (_leaving == null)
                    _leaving = new Dictionary<string, object>();
                _leaving[name] = value;
            }
        }

        /// <summary>On unload, last of all: what was left is put where the next copy finds it.</summary>
        public static void Send()
        {
            lock (Gate)
            {
                _arrived = null;
                if (_leaving == null)
                    return;

                _leaving[LeftAt] = Stopwatch.GetTimestamp();
                _leaving[LeftIn] = World();
                AppDomain.CurrentDomain.SetData(Slot, _leaving);
                _leaving = null;
            }
        }

        /// <summary>On load, before any owner asks: takes what the copy before left, if it left anything just now.</summary>
        public static void Arrive()
        {
            lock (Gate)
            {
                _arrived = null;
                var left = AppDomain.CurrentDomain.GetData(Slot) as Dictionary<string, object>;
                AppDomain.CurrentDomain.SetData(Slot, null);
                if (left == null || !(left.TryGetValue(LeftAt, out object at) && at is long ticks))
                    return;
                if ((Stopwatch.GetTimestamp() - ticks) / (double)Stopwatch.Frequency > GoodFor)
                    return;

                _sameWorld = left.TryGetValue(LeftIn, out object world) && world is string name && name == World();
                _arrived = left;
            }
        }

        /// <summary>
        /// What the copy before left under a name, or null. It is given once: what is taken is the taker's. A thing
        /// that belongs to a world (`ofWorld`) is given only in the world it was left in.
        /// </summary>
        public static object Take(string name, bool ofWorld)
        {
            lock (Gate)
            {
                if (_arrived == null || !_arrived.TryGetValue(name, out object value))
                    return null;

                _arrived.Remove(name);
                return ofWorld && !_sameWorld ? null : value;
            }
        }

        /// <summary>On unload: lets go of whatever arrived and was never taken.</summary>
        public static void Reset()
        {
            lock (Gate)
                _arrived = null;
        }
    }
}
