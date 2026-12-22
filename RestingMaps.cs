using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The game's far shadow maps while the game leaves them out.
    ///
    /// The game does not draw a shadow map that fewer than ten of the counted solid pixels use (ShadowCascadeUsageBasedSkip): with the view turned up to the sky those are the far two, from 900 m and
    /// from 4.9 km out. It looks at them only on their own turn, one frame in four and one in eight. On that frame it moves the map's matrix to the view as it is now, draws nothing with it, and marks
    /// the map as no good; on every other frame it passes the map over, and the mark falls back to good. So for three frames of four, and seven of eight, an old picture was read by a matrix it was
    /// never drawn with, and open air counted as shaded or shaded air as open; on the frames between, the map was left out. The light in cloud, rain and air close to the camera went back and forth
    /// between the two within every eight frames: the flash of the sky at some angles of the view, looking up and towards the sun.
    ///
    /// Here a map that is left out keeps the matrix its picture was drawn with, and goes on being good: picture and matrix belong together, as they do for a map between two turns, and the world it shows
    /// stands still. Nothing is drawn for that. Only when the view has gone on by an eighth of what the map covers, or the light by a third of a degree, is the game asked to draw it again at its next
    /// turn. All of it is done where the game stores the marks of the frame (MoonShadow.Marked), before it hands matrices and marks to the card, so that its own glass and smoke have the same.
    /// </summary>
    internal static class RestingMaps
    {
        /// <summary>For the checks outside the game: 1 = as the game leaves it.</summary>
        internal static float TestOff = 0f;

        internal const double ViewGoes = 0.125, LightGoes = 0.33 * Math.PI / 180.0;

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        private sealed class One
        {
            public object Info, Scale;          // the matrices the picture in the map was drawn with; nothing before the first
            public Vector3D Light;              // and the way the light went
            public long Drawn = -1;
        }

        private static readonly One[] Maps = new One[8];
        private static object _of;                              // whose they are
        private static bool _ready, _broken;
        private static FieldInfo _states, _count, _frame, _info, _scale, _light, _firstSkip, _origin, _offset, _projection;
        private static AccessTools.FieldRef<object, long> _last;
        private static MethodInfo _used;
        private static int[] _every;
        private static Func<object, object> _copy;

        /// <summary>For the recorder: how many maps rest on an older picture now, and how many times one was asked for again.</summary>
        internal static int Resting, Again;

        private static bool Find(object cascades)
        {
            if (_ready || _broken)
                return _ready;
            _broken = true;
            Type kind = cascades.GetType();
            _states = kind.GetField("m_cascadeStates", All);
            _count = kind.GetField("m_initializedCascadesCount", All);
            _frame = AccessTools.TypeByName("VRage.Render.Scene.MyScene").GetField("FrameCounter", All);
            Type state = _states.FieldType.GetElementType();
            _info = state.GetField("Info", All);
            _scale = state.GetField("Scale", All);
            _light = state.GetField("LightDirection", All);
            _firstSkip = state.GetField("FirstSkipFrame", All);
            _last = AccessTools.FieldRefAccess<long>(state, "LastUpdateFrame");
            _origin = _info.FieldType.GetField("ViewOrigin", All);
            _offset = _info.FieldType.GetField("WorldCameraOffsetPosition", All);
            _projection = _info.FieldType.GetField("Projection", All);
            var turns = (Array)kind.GetField("m_updateIntervals", All).GetValue(null);
            _every = new int[turns.Length];
            for (int n = 0; n < turns.Length; n++)
                _every[n] = (int)turns.GetValue(n).GetType().GetField("Item1", All).GetValue(turns.GetValue(n));
            MethodInfo copy = typeof(object).GetMethod("MemberwiseClone", All);
            _copy = (Func<object, object>)Delegate.CreateDelegate(typeof(Func<object, object>), copy);
            foreach (FieldInfo field in new[] { _states, _count, _frame, _info, _scale, _light, _firstSkip, _origin, _offset, _projection })
                if (field == null)
                    throw new MissingFieldException("the game's shadow maps");
            _broken = false;
            return _ready = true;
        }

        // For the recorder: which maps the game took for good in this frame and which are handed on, how old the pictures of the far two are, and how many pixels use each.
        private static void Tell(object cascades, Array states, int count, uint asGame, uint good)
        {
            long frame = (long)_frame.GetValue(null);
            uint all = (1u << count) - 1;
            PerfTrace.Put("shadow_maps", "turn_of_8,good_by_game,good,age_4,age_5,drawn_again", frame % 8, asGame & all, good & all,
                count > 4 ? frame - _last(states.GetValue(4)) : -1, count > 5 ? frame - _last(states.GetValue(5)) : -1, Again);
            if (_used == null)
                _used = AccessTools.PropertyGetter(cascades.GetType(), "PixelCounts");
            if (_used?.Invoke(cascades, null) is uint[] used && used.Length > 5)
                PerfTrace.Put("shadow_use", "pixels_0,pixels_1,pixels_2,pixels_3,pixels_4,pixels_5", used[0], used[1], used[2], used[3], used[4], used[5]);
        }

        /// <summary>The marks as the game made them for this frame, and what they are to be. The maps are laid out by now and nothing of them has gone to the card.</summary>
        internal static uint Marks(object cascades, uint good, bool afresh)
        {
            if (cascades == null || _broken)
                return good;
            try
            {
                if (!Find(cascades))
                    return good;
                uint asGame = good;
                if (TestOff > 0.5f)
                    return good;
                if (!ReferenceEquals(_of, cascades))
                {
                    _of = cascades;
                    Array.Clear(Maps, 0, Maps.Length);
                }

                var states = (Array)_states.GetValue(cascades);
                int count = Math.Min((int)_count.GetValue(cascades), Maps.Length), resting = 0;
                long frame = 0;
                for (int n = 0; n < count; n++)
                {
                    // (A map that is looked at in every frame is left out in every frame, and is marked so in every frame: there is nothing to mend.)
                    if (n >= _every.Length || _every[n] <= 1)
                        continue;
                    object state = states.GetValue(n);
                    One map = Maps[n] ?? (Maps[n] = new One());
                    long last = _last(state);
                    if (frame == 0)
                        frame = (long)_frame.GetValue(null);
                    if (last != map.Drawn)
                    {
                        // Drawn in this frame (or, the first time here, some frames ago: then its matrix is the picture's only if the game has not moved it since, which nobody can say).
                        map.Info = last == frame ? _copy(_info.GetValue(state)) : null;
                        map.Scale = _scale.GetValue(state);
                        map.Light = (Vector3D)_light.GetValue(state);
                        map.Drawn = last;
                    }

                    if (afresh)
                        _firstSkip.SetValue(state, Math.Max((long)_firstSkip.GetValue(state), frame + _every[n]));      // (the maps go over to a moon, or back to the sun: every one is to be drawn at its next turn)
                    if ((good & (1u << n)) != 0)
                    {
                        if (last + _every[n] <= frame)
                            resting++;
                        continue;
                    }

                    // Left out: its matrix was moved and its picture was not.
                    resting++;
                    if (map.Info == null)
                    {
                        _firstSkip.SetValue(state, frame + _every[n]);
                        continue;
                    }

                    object moved = _info.GetValue(state);
                    Vector3D went = (Vector3D)_origin.GetValue(moved) + (Vector3D)_offset.GetValue(moved) - (Vector3D)_origin.GetValue(map.Info) - (Vector3D)_offset.GetValue(map.Info);
                    double half = 1.0 / Math.Max(Math.Abs(((Matrix)_projection.GetValue(map.Info)).M11), 1e-9);
                    double turned = ((Vector3D)_light.GetValue(state) - map.Light).Length();
                    if (went.LengthSquared() > half * ViewGoes * half * ViewGoes || turned > LightGoes)
                    {
                        _firstSkip.SetValue(state, frame + _every[n]);
                        Again++;
                    }

                    _info.SetValue(state, _copy(map.Info));      // (a copy: the game writes the next matrices into the one it has)
                    _scale.SetValue(state, map.Scale);
                    good |= 1u << n;
                }

                Resting = resting;
                if (PerfTrace.On)
                    Tell(cascades, states, count, asGame, good);
                return good;
            }
            catch (Exception ex)
            {
                _broken = true;
                Plugin.Log("The game's resting shadow maps are left as the game has them: " + ex);
                return good;
            }
        }
    }
}
