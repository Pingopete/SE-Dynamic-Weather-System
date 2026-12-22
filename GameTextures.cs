using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;

namespace WeatherSurfaces
{
    /// <summary>
    /// "Game texture memory" on the PERFORMANCE page: how much of the card the game may fill with its single textures.
    ///
    /// The game works that size out once, when its picture settings are applied, from what Windows offers it then (8.8 GB on a card
    /// of 16). Together with everything else it has, and with what we add, that is more than the card holds: something is then moved
    /// into the PC's own memory, and if the ground's textures are among it, every picture with ground in it takes longer. The game
    /// looks at the size at the end of every frame and obeys another one at once, both ways: less, and it lets the textures go that
    /// are wanted least (their small version stays); more, and it loads them again (MyTextureStreamingManager, UpdateStreamingPriority).
    ///
    /// Only that one number is changed: ResourceStreamingPool in the drawing side's own copy of the settings (MyRender11.Settings).
    /// The game's side keeps its own (MyRenderProxy.Settings), so whatever the game sets later is seen here as its own value anew.
    /// At the top step nothing is touched, nor even read. On unload the game's value is put back.
    /// </summary>
    internal static class GameTextures
    {
        internal const string Label = "Game texture memory";
        internal const string Hint = "How much of the card the game may fill with its textures. When the card is over-full, Windows moves data into the PC's own memory, and if the ground's textures are among it, "
            + "every frame with ground in it takes several ms longer. This leaves room. It saves no time while the card is not over-full. "
            + "Lost at the left: the textures wanted least fall back to a blurred version, so some may be soft for a moment when you arrive somewhere or turn quickly. Fully right: the game's own value, untouched.";

        internal const long Gb = 1073741824;
        internal static readonly string[] Names = { "untouched", "1 GB less", "2 GB less" };
        private static readonly long[] LessBy = { 0, Gb, 2 * Gb };
        private const long Fewest = 2 * Gb;     // never lowered under this (a smaller card, where the game's own value is little already)

        private static readonly object Gate = new object();
        private static Func<long> _get;
        private static Func<long, long, long> _swap;        // (to, if it is this): what it was
        private static long _own, _written;                 // the game's own value, and what we put in its place (0: nothing)
        private static long _testLess;                      // `/ws memory test` lowers it further for as long as it lasts
        private static bool _stopped;
        private static string _trouble;

        internal static int Last => Names.Length - 1;

        internal static bool Apply()
        {
            lock (Gate)
            {
                _stopped = false;
                _own = _written = _testLess = 0;
                _trouble = null;
                try
                {
                    Bind(AccessTools.TypeByName("VRageRender.MyRender11"));
                    return true;
                }
                catch (Exception ex)
                {
                    _get = null;
                    _swap = null;
                    _trouble = ex.Message;
                    Plugin.Log(Label + ": the game's own number was not found (" + ex.Message + "); the setting does nothing.");
                    return false;
                }
            }
        }

        // The number is a field of a struct that is itself a static field: read and changed in place, in one step, by two small methods made here.
        internal static void Bind(Type render)
        {
            FieldInfo settings = render == null ? null : AccessTools.Field(render, "Settings");
            FieldInfo pool = settings == null ? null : AccessTools.Field(settings.FieldType, "ResourceStreamingPool");
            if (pool == null || pool.FieldType != typeof(ulong) || !settings.IsStatic || settings.IsInitOnly || !settings.FieldType.IsValueType)
                throw new MissingFieldException("MyRender11.Settings", "ResourceStreamingPool");

            var get = new DynamicMethod("WS_ReadPool", typeof(long), Type.EmptyTypes, typeof(GameTextures).Module, true);
            ILGenerator il = get.GetILGenerator();
            il.Emit(OpCodes.Ldsflda, settings);
            il.Emit(OpCodes.Ldflda, pool);
            il.Emit(OpCodes.Volatile);
            il.Emit(OpCodes.Ldind_I8);
            il.Emit(OpCodes.Ret);

            var swap = new DynamicMethod("WS_SwapPool", typeof(long), new[] { typeof(long), typeof(long) }, typeof(GameTextures).Module, true);
            il = swap.GetILGenerator();
            il.Emit(OpCodes.Ldsflda, settings);
            il.Emit(OpCodes.Ldflda, pool);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(Interlocked).GetMethod(nameof(Interlocked.CompareExchange), new[] { typeof(long).MakeByRefType(), typeof(long), typeof(long) }));
            il.Emit(OpCodes.Ret);

            _get = (Func<long>)get.CreateDelegate(typeof(Func<long>));
            _swap = (Func<long, long, long>)swap.CreateDelegate(typeof(Func<long, long, long>));
        }

        /// <summary>Drawing thread, once a frame, before the game looks at the number (it does at the end of the frame).</summary>
        internal static void OnFrame()
        {
            int step = WeatherState.GameTextureMemory;
            if (step <= 0 && Volatile.Read(ref _testLess) == 0 && Volatile.Read(ref _written) == 0)
                return;
            Settle();
        }

        private static void Settle()
        {
            lock (Gate)
            {
                if (_stopped || _get == null)
                    return;
                long less = LessBy[Math.Min(Math.Max(WeatherState.GameTextureMemory, 0), Last)] + _testLess;
                long now = Read();
                if (now <= 0)
                    return;             // (not there yet)
                if (now != _written)
                    _own = now;         // (the game's own: the first time, and whenever it has set its settings anew)
                long to = Lowered(_own, less);
                if (to != now && _swap(to, now) != now)
                    return;             // (the game set it at this very moment: the next frame sees to it)
                _written = to == _own ? 0 : to;
            }
        }

        // Gate held. 0 if it cannot be read (outside the game its drawing side does not wake: then it is not tried again).
        private static long Read()
        {
            if (_get == null)
                return 0;
            try
            {
                return _get();
            }
            catch (Exception ex)
            {
                _get = null;
                _swap = null;
                _trouble = ex.Message;
                return 0;
            }
        }

        internal static long Lowered(long own, long less) => less <= 0 ? own : Math.Max(own - less, Math.Min(own, Fewest));

        /// <summary>For `/ws memory test`: so much less again than is set, 0: no longer. At once, on any thread.</summary>
        internal static void TestLess(long bytes)
        {
            lock (Gate)
                _testLess = Math.Max(0, bytes);
            Settle();
        }

        /// <summary>On unload: the game's own value is back, and nothing here touches it any more.</summary>
        internal static void Restore()
        {
            lock (Gate)
            {
                _stopped = true;
                _testLess = 0;
                if (_written == 0 || _get == null)
                    return;
                // (Only if it is still ours. If the game has set its own since, that stands.)
                _swap(_own, _written);
                _written = 0;
            }
        }

        /// <summary>What the game may fill now, and what it set itself; 0 when not known.</summary>
        internal static long Now
        {
            get
            {
                lock (Gate)
                    return Read();
            }
        }

        internal static long Own
        {
            get
            {
                lock (Gate)
                    return _written != 0 ? _own : Read();
            }
        }

        /// <summary>At the right end of the row: what it comes to.</summary>
        internal static string Beside()
        {
            long now = Now;
            return _trouble != null ? "not found" : now <= 0 ? string.Empty : GpuMemory.Size(now);
        }

        /// <summary>For the head of a test's table, in words; null at the top.</summary>
        internal static string Stands() => WeatherState.GameTextureMemory > 0 ? Label + " " + Names[Math.Min(WeatherState.GameTextureMemory, Last)] : null;
    }
}
