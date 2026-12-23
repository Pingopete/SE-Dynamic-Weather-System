using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Runtime.Serialization;
using System.Threading;
using HarmonyLib;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The check of the shadows by moonlight (MoonShadow.cs), without the game and without a graphics card (tools\moon-check.ps1).
    ///
    /// The game's own code for laying out its shadow maps is run, as it is hooked in the game, for hundreds of frames through nights, faults, switches and
    /// leaving the world, and each time it is seen which way the maps look: to the moon only while they may, and THE SUN'S WAY AGAIN after whatever ends it,
    /// with the sun's own direction never changed by a bit. And the rule for when they may be turned is tried by itself on many planets and hours: no place
    /// near the camera may have the sun on it while they are the moon's.
    /// </summary>
    internal static partial class MoonCheck
    {
        private static List<string> _said;
        private static CultureInfo Plain => CultureInfo.InvariantCulture;
        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }
        private static string N(double value, string form = "0.##") { return value.ToString(form, Plain); }

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        public static string Run(string what)
        {
            _said = new List<string>();
            var thread = new Thread(() =>
            {
                try
                {
                    if (what != null && what.StartsWith("draw:"))
                    {
                        Draw(what.Substring(5));
                        return;
                    }

                    if (what != null && what.StartsWith("move:"))
                    {
                        Move(what.Substring(5));
                        return;
                    }

                    if (what == "near")
                    {
                        Near();
                        return;
                    }

                    Rule();
                    Nights();
                    Maps(what);
                }
                catch (Exception ex)
                {
                    Judge(false, "the check itself broke: " + ex);
                }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            return string.Join("\n", _said);
        }

        // ---- the rule ---------------------------------------------------------------------------------------------------

        private static Vector3 AnyWay(Random any)
        {
            while (true)
            {
                var v = new Vector3((float)any.NextDouble() * 2f - 1f, (float)any.NextDouble() * 2f - 1f, (float)any.NextDouble() * 2f - 1f);
                float l = v.Length();
                if (l > 0.1f && l < 1f)
                    return v / l;
            }
        }

        private static MoonShadow.Asked At(double low, double high, Vector3D place, Vector3 sun, Vector3 moon)
        {
            return new MoonShadow.Asked { On = true, Planet = true, Place = place, Low = low, High = high, Sun = sun, Moon = moon, HalfWidth = 0.04f, Share = 1f, Seconds = 1f / 60f };
        }

        private static void Rule()
        {
            // The radii of the stock planets and moons: lowest ground, highest ground.
            var bodies = new[] { new[] { 59400.0, 67200.0 }, new[] { 58200.0, 65300.0 }, new[] { 9215.0, 9785.0 }, new[] { 38600.0, 43400.0 }, new[] { 2400.0, 2700.0 } };
            var any = new Random(51);
            int held = 0, tried = 0, sunlit = 0, under = 0, unders = 0;
            foreach (double[] body in bodies)
            {
                for (int n = 0; n < 6000; n++)
                {
                    double low = body[0], high = body[1];
                    Vector3 up = AnyWay(any), sun = AnyWay(any), moon = AnyWay(any);
                    double height = low + (high - low) * any.NextDouble() + (n % 4 == 0 ? any.NextDouble() * low * 0.5 : 2.0);
                    MoonShadow.Asked a = At(low, high, (Vector3D)up * height, sun, moon);
                    tried++;
                    var was = new MoonShadow.State { Holds = true, Known = true, Way = moon };
                    MoonShadow.State now = MoonShadow.Next(was, a);

                    // A moon wholly under the horizon throws nothing. (Found here from the ground itself: the line to the nearest edge of it meets the low ground.)
                    double dip = height > low ? Math.Acos(low / height) : 0.0, stands = Math.Asin(MathHelper.Clamp(Vector3.Dot(up, moon), -1f, 1f));
                    if (stands + a.HalfWidth < -dip)
                    {
                        under++;
                        if (now.Known || now.Holds || now.Shown > 0f)
                            unders++;
                        continue;
                    }

                    if (!now.Holds)
                        continue;
                    held++;
                    double near = MoonShadow.Near(low);
                    for (int k = 0; k < 40; k++)
                    {
                        // Places out to the near, some on the sun's own side at the very top, where the sun comes first.
                        Vector3D side = (Vector3D)(k < 8 ? Vector3.Normalize(sun - up * Vector3.Dot(up, sun)) : Vector3.Normalize(Vector3.Cross(up, AnyWay(any))));
                        Vector3D p = a.Place + side * near * (k < 8 ? 1.0 : any.NextDouble());
                        double top = Math.Max(Math.Min(high, height + near), height);
                        p = Vector3D.Normalize(p) * (k < 8 ? top : low + (top - low) * any.NextDouble());
                        double along = Vector3D.Dot(p, (Vector3D)sun);
                        bool dark = along < 0.0 && (p - (Vector3D)sun * along).Length() <= low;
                        if (!dark && p.Length() > low)
                            sunlit++;
                    }
                }
            }

            Judge(sunlit == 0 && held > 2000, "while the maps are the moon's nothing near can have the sun on it (" + held + " of " + tried + " hours and places at which they may be, 40 spots each out to 2 km and up to the highest ground; " + sunlit + " sunlit)");
            Judge(unders == 0 && under > 5000, "a moon under the horizon throws no shadow (" + under + " tried, " + unders + " did)");
        }

        private static void Nights()
        {
            foreach (var one in new[] { new { Name = "Earth-like planet", Low = 60500.0, High = 67200.0, Over = 300.0, Day = 7200.0 }, new { Name = "Earth-like planet, a day of four minutes", Low = 60500.0, High = 67200.0, Over = 300.0, Day = 240.0 },
                new { Name = "a moon of 9.5 km", Low = 9215.0, High = 9785.0, Over = 200.0, Day = 7200.0 } })
            {
                var state = default(MoonShadow.State);
                bool held = false, sudden = false, early = false;
                double taken = 0, full = 0, back = 0, most = 0;
                float before = 0f;
                int turns = 0;
                for (double t = 0; t < one.Day; t += 1.0 / 60.0)
                {
                    double down = t / one.Day * Math.PI * 2.0;      // (from noon)
                    var sun = new Vector3((float)Math.Sin(down), (float)Math.Cos(down), 0f);
                    state = MoonShadow.Next(state, At(one.Low, one.High, new Vector3D(0, one.Low + one.Over, 0), sun, Vector3.Normalize(new Vector3(0.3f, 0.6f, 0.4f))));
                    double under = -Math.Asin(sun.Y) * 180.0 / Math.PI;
                    if (state.Holds != held)
                    {
                        turns++;
                        sudden |= before > 0.02f || state.Maps > 0f;
                        if (state.Holds)
                            taken = under;
                        else
                            back = under;
                    }

                    early |= state.Maps > 0f && state.Frames <= MoonShadow.FramesToTurn;
                    if (full == 0 && state.Maps > 0.999f)
                        full = under;
                    most = Math.Max(most, Math.Abs(state.Maps - before));
                    before = state.Maps;
                    held = state.Holds;
                }

                Judge(turns == 2 && !sudden && !early && full > taken && most < 0.03, one.Name + ": the maps are turned with the sun " + N(taken, "0.0") + " degrees down, count for all from " + N(full, "0.0") + ", go back at " + N(back, "0.0")
                    + "; at both turnings they count for nothing, and their share never moves by more than " + N(most, "0.000") + " in a frame");
            }

            // Another moon takes over in the middle of the night: its shadow begins from nothing.
            MoonShadow.Asked a = At(60500, 67200, new Vector3D(0, 60800, 0), Vector3.Down, Vector3.Normalize(new Vector3(0.5f, 0.8f, 0f)));
            var s = default(MoonShadow.State);
            for (int n = 0; n < 600; n++)
                s = MoonShadow.Next(s, a);
            bool all = s.Maps > 0.999f && s.Shown > 0.999f;
            a.Moon = Vector3.Normalize(new Vector3(-0.5f, 0.8f, 0f));
            s = MoonShadow.Next(s, a);
            Judge(all && s.Holds && s.Turned && s.Maps == 0f && s.Shown < 0.05f, "another moon in place of the first: the shadow begins again from nothing (" + N(s.Shown, "0.000") + " of it in the first frame)");
            // Out in space there is no planet to hide the sun.
            a.Planet = false;
            s = MoonShadow.Next(s, a);
            Judge(!s.Holds && s.Going == MoonShadow.FramesToTurn, "away from every planet the maps are the sun's");
        }

        // ---- the game's own maps ----------------------------------------------------------------------------------------

        // (Stands for the game's textures, none of which is touched, and for the machine it runs on: everything asked of it is answered with nothing, or with another such.)
        private sealed class Nothing : RealProxy
        {
            public Nothing(Type kind) : base(kind) { }
            public override IMessage Invoke(IMessage message)
            {
                var call = (IMethodCallMessage)message;
                Type back = ((MethodInfo)call.MethodBase).ReturnType;
                object answer = back == typeof(void) ? null : back.IsValueType ? Activator.CreateInstance(back) : back.IsInterface && !back.IsGenericType ? new Nothing(back).GetTransparentProxy() : null;
                return new ReturnMessage(answer, null, 0, call.LogicalCallContext, call);
            }
        }

        private static bool Skip() { return false; }

        private static object _cascades, _environment, _queries;
        private static MethodInfo _prepare;
        private static FieldInfo _data, _light, _sunField, _frames, _states, _valid;
        private static Vector3 _sunGoes;
        private static bool _sunKept = true;

        private static void Set(object on, string name, object value) { on.GetType().GetField(name, All).SetValue(on, value); }

        private static void SunIs(Vector3 goes)
        {
            object data = _data.GetValue(_environment), light = _light.GetValue(data);
            _sunField.SetValue(light, goes);
            _light.SetValue(data, light);
            _data.SetValue(_environment, data);
            _sunGoes = goes;
        }

        private static Vector3 SunNow => (Vector3)_sunField.GetValue(_light.GetValue(_data.GetValue(_environment)));

        private static void Frame(int count)
        {
            for (int n = 0; n < count; n++)
            {
                _frames.SetValue(null, (long)_frames.GetValue(null) + 1);
                ((IList)_queries).Clear();
                _prepare.Invoke(_cascades, new[] { null, _queries });
                _sunKept &= SunNow == _sunGoes;
            }
        }

        // How far, in degrees, the worst of the six maps looks from along that way.
        private static double Off(Vector3 goes)
        {
            double worst = 0;
            var states = (Array)_states.GetValue(_cascades);
            for (int n = 0; n < 6; n++)
            {
                object state = states.GetValue(n), info = state.GetType().GetField("Info", All).GetValue(state);
                var m = (MatrixD)info.GetType().GetField("LocalToProjection", All).GetValue(info);
                Vector3D deep = Vector3D.Normalize(new Vector3D(m.M13, m.M23, m.M33));      // (the way depth grows in it: away from the light)
                worst = Math.Max(worst, Math.Acos(MathHelper.Clamp(Math.Abs(Vector3D.Dot(deep, Vector3D.Normalize((Vector3D)goes))), -1.0, 1.0)) * 180.0 / Math.PI);
            }

            return worst;
        }

        private static bool Marked => ((uint)_valid.GetValue(_cascades) & MoonShadow.SunsMark) == 0;

        private static void Suns(string when, int frames)
        {
            Frame(frames);
            double off = Off(_sunGoes);
            Judge(off < 0.6 && !Marked && !MoonShadow.Holds, when + ": the game's shadow maps are the sun's again within " + frames + " frames (" + N(off, "0.000") + " degrees off it, " + (Marked ? "STILL MARKED as a moon's" : "marked as the sun's") + ")");
        }

        private static void Moons(string when, Vector3 to)
        {
            Frame(40);
            double off = Off(-to);
            Judge(off < 0.6 && Marked && MoonShadow.Holds, when + ": the maps are drawn towards the moon (" + N(off, "0.000") + " degrees off it, " + (Marked ? "marked as a moon's" : "NOT MARKED") + ")");
        }

        // The game's renderer is made ready to lay out shadow maps, and nothing else, with our hooks in it.
        private static void Open(out Harmony harmony, out Harmony quiet)
        {
            // (The renderer asks where the game's files are as soon as it is touched. It is told of the folder of the little program this runs in, which is thrown away after it: its log goes there.)
            Type files = AccessTools.TypeByName("VRage.FileSystem.MyFileSystem");
            foreach (FieldInfo path in files.GetFields(All).Where(p => p.IsStatic && p.FieldType == typeof(string) && p.GetValue(null) == null))
                path.SetValue(null, AppDomain.CurrentDomain.BaseDirectory);
            PropertyInfo machine = AccessTools.TypeByName("VRage.MyVRage").GetProperty("Platform", All);
            machine.GetSetMethod(true).Invoke(null, new[] { new Nothing(machine.PropertyType).GetTransparentProxy() });
            foreach (PropertyInfo who in AccessTools.TypeByName("ParallelTasks.Parallel").GetProperties(All).Where(p => p.PropertyType.IsInterface && p.CanWrite))
                who.GetSetMethod(true).Invoke(null, new[] { new Nothing(who.PropertyType).GetTransparentProxy() });
            harmony = new Harmony("weathersurfaces.mooncheck");
            quiet = new Harmony("weathersurfaces.mooncheck.quiet");
            Type kind = AccessTools.TypeByName("VRageRender.MyShadowCascades"), render = AccessTools.TypeByName("VRageRender.MyRender11");
            MoonShadow.Apply(harmony);
            var ours = harmony.GetPatchedMethods().Select(m => m.DeclaringType.Name + "." + m.Name).OrderBy(m => m).ToArray();
            Judge((bool)typeof(MoonShadow).GetField("_turns", All).GetValue(null) && string.Join(", ", ours) == "MyShadowCascades.CreateGlobalMatrix, MyShadowCascades.PrepareQueries",
                "the game's code was found as expected: three reads of the sun's way and one storing of the mark, in " + string.Join(" and ", ours) + ", and nothing else is hooked");

            foreach (string name in new[] { "FillConstantBuffer", "UpdateCascadeDoubleBuffering", "DebugProcessFrustrums" })
                quiet.Patch(AccessTools.Method(kind, name), prefix: new HarmonyMethod(typeof(MoonCheck), nameof(Skip)));
            FieldInfo statsField = kind.GetField("m_cascadeStats", All);
            quiet.Patch(AccessTools.Method(statsField.FieldType, "Update"), prefix: new HarmonyMethod(typeof(MoonCheck), nameof(Skip)));

            _environment = render.GetField("Environment", All).GetValue(null);
            _data = _environment.GetType().GetField("Data", All);
            _light = _data.FieldType.GetField("EnvironmentLight", All);
            _sunField = _light.FieldType.GetField("SunLightDirection", All);
            _frames = AccessTools.TypeByName("VRage.Render.Scene.MyScene").GetField("FrameCounter", All);
            _states = kind.GetField("m_cascadeStates", All);
            _valid = kind.GetField("m_validCascades", All);
            _prepare = AccessTools.Method(kind, "PrepareQueries");

            _cascades = FormatterServices.GetUninitializedObject(kind);
            Set(_cascades, "m_initializedCascadesCount", 6);
            Set(_cascades, "m_shadowCascadeSplitDepths", new float[7]);
            foreach (string name in new[] { "m_cornersCS", "m_blockOS" })
                Set(_cascades, name, new[] { new Vector3D(-1, -1, 0), new Vector3D(-1, 1, 0), new Vector3D(1, 1, 0), new Vector3D(1, -1, 0), new Vector3D(-1, -1, 1), new Vector3D(-1, 1, 1), new Vector3D(1, 1, 1), new Vector3D(1, -1, 1) });
            Set(_cascades, "m_frustumVerticesWS", new Vector3D[8]);
            Set(_cascades, "m_tmpUntransformedVertices", new Vector3D[4]);
            Set(_cascades, "m_tmpCascadesMatrices", new MatrixD[8]);
            Set(_cascades, "m_tmpCascadesMatricesExtruded", new MatrixD[8]);
            object stats = FormatterServices.GetUninitializedObject(statsField.FieldType);
            foreach (FieldInfo field in stats.GetType().GetFields(All).Where(f => f.FieldType == typeof(uint[])))
                field.SetValue(stats, Enumerable.Repeat(1000000u, 8).ToArray());
            statsField.SetValue(_cascades, stats);
            Type stateKind = _states.FieldType.GetElementType();
            Array states = Array.CreateInstance(stateKind, 8);
            for (int n = 0; n < 8; n++)
            {
                object state = Activator.CreateInstance(stateKind, true);
                Set(state, "Index", n);
                Set(state, "Info", Activator.CreateInstance(stateKind.GetField("Info", All).FieldType, true));
                states.SetValue(state, n);
            }

            _states.SetValue(_cascades, states);
            foreach (string name in new[] { "m_cascadeShadowmapArray", "m_cascadeShadowmapArray2" })
            {
                FieldInfo field = kind.GetField(name, All);
                field.SetValue(_cascades, new Nothing(field.FieldType).GetTransparentProxy());
            }

            _queries = Activator.CreateInstance(_prepare.GetParameters()[1].ParameterType);
        }

        // Where the camera is, and how it looks: `viewAt0` as if from the middle of the world.
        private static void Look(Vector3D camera, Matrix viewAt0, Matrix projection)
        {
            object matrices = _environment.GetType().GetField("Matrices", All).GetValue(_environment);
            MatrixD view = MatrixD.CreateTranslation(-camera) * (MatrixD)viewAt0;
            Set(matrices, "CameraPosition", camera);
            Set(matrices, "Projection", projection);
            Set(matrices, "InvViewAt0", Matrix.Invert(viewAt0));
            Set(matrices, "InvViewProjectionD", MatrixD.Invert(view * (MatrixD)projection));
            ShelterFeed.CameraNow = camera;
        }

        private static void Maps(string what)
        {
            Open(out Harmony harmony, out Harmony quiet);

            // A camera on an Earth-like planet, a moon well up, and the sun straight under foot.
            var body = new PlanetFacts { Centre = new Vector3D(120000, 5000, -30000), Radius = 60000f, MinRadius = 59400f, MaxRadius = 67200f };
            Vector3D camera = body.Centre + new Vector3D(0, 60800, 0);
            Look(camera, Matrix.CreateLookAt(Vector3.Zero, new Vector3(0.4f, -0.1f, -1f), Vector3.Up), Matrix.CreatePerspectiveFieldOfView(1.1f, 16f / 9f, 0.05f, 20000f));
            FieldInfo planets = typeof(Planets).GetField("_now", All);
            object nowhere = planets.GetValue(null), here = new PlanetFrame { Sky = body, Ground = body, OnSkyPlanet = true, GroundKnown = true, LowGround = 60500f };

            MoonShadow.TestInUse = 1f;
            Vector3 moon = Vector3.Normalize(new Vector3(0.5f, 0.6f, 0.3f)), night = Vector3.Normalize(new Vector3(0.2f, 1f, 0.1f)), noon = Vector3.Normalize(new Vector3(-0.3f, -1f, 0.2f));
            try
            {
                planets.SetValue(null, here);
                MoonLight.Direction = moon;
                MoonLight.HalfWidth = 0.02f;
                MoonLight.Share = 0f;
                SunIs(night);
                Suns("with no moonlight", 40);
                MoonLight.Share = 1f;
                Moons("in the night", moon);
                Vector3 drift = Vector3.Normalize(moon + new Vector3(0.004f, 0f, 0f));
                MoonLight.Direction = drift;
                Frame(100);
                Judge(Off(-drift) < 0.6 && MoonShadow.Now.Shown > 0f, "the maps go with a moon that moves (" + N(Off(-drift), "0.000") + " degrees off it)");
                MoonLight.Direction = moon;
                Vector3 other = Vector3.Normalize(new Vector3(0.5f, 0.6f, 0.22f));
                Frame(100);
                MoonLight.Direction = other;
                Frame(9);
                Judge(Off(-other) < 0.6, "another moon only " + N(Math.Acos(Vector3.Dot(moon, other)) * 180.0 / Math.PI, "0.0") + " degrees away: every map is drawn towards it within nine frames (" + N(Off(-other), "0.000") + " degrees off it)");
                MoonLight.Direction = Vector3.Up;
                Moons("a moon straight overhead", Vector3.Up);
                MoonLight.Direction = moon;
                Moons("the first again", moon);

                if (what == "break")
                {
                    // (To see that this check would notice: the end of it is made to leave the maps with the moon.)
                    typeof(MoonShadow).GetField("_turns", All).SetValue(null, true);
                    quiet.Patch(AccessTools.Method(typeof(MoonShadow), nameof(MoonShadow.Step)), prefix: new HarmonyMethod(typeof(MoonCheck), nameof(Skip)));
                }

                SunIs(noon);
                Suns("the sun is up", 19);
                SunIs(night);
                Moons("night", moon);
                WeatherState.MoonShadows = false;
                Suns("switched off in the menu", 19);
                WeatherState.MoonShadows = true;
                Moons("switched on", moon);
                WeatherState.MoonShadowStrength = 0f;
                Suns("strength at 0", 19);
                WeatherState.MoonShadowStrength = 1f;
                Moons("strength at 1", moon);
                MoonLight.Share = 0f;
                Suns("the moon has set", 19);
                MoonLight.Share = 1f;
                Moons("the moon is up", moon);
                planets.SetValue(null, nowhere);
                Suns("the world was left, or the planet", 19);
                planets.SetValue(null, here);
                Moons("back", moon);
                MoonLight.Direction = new Vector3(float.NaN, 0f, 1f);
                Suns("a way that is no number", 19);
                MoonLight.Direction = moon;
                Moons("a way again", moon);

                Sky.TestFaultClock = 1000f;
                Sky.TestFault = Faults.MoonShadow.Number;
                Sky.TestFaultTimes = 1f;
                Frame(1);
                Judge(Faults.MoonShadow.Stopped, "a fault in this part stops this part");
                Suns("stopped on a fault", 19);
                Sky.TestFaultClock = 1006f;
                Moons("tried again after five seconds", moon);
                Sky.TestFault = 0f;

                Rest(what == "rest-off", night, moon);
                MoonShadow.Release();
                Judge(!MoonShadow.Holds, "let go of on unloading: the maps are no longer held");
                Moons("(held once more)", moon);
                harmony.UnpatchAll("weathersurfaces.mooncheck");
                MoonShadow.Release();
                Frame(19);
                double off = Off(_sunGoes);
                Judge(off < 0.6, "the plugin unloaded (hot reload) in the middle of the night: the maps are the sun's again (" + N(off, "0.000") + " degrees off it)");
                Judge(_sunKept, "and through all of it the sun's own direction, which everything else in the game reads, was not changed by a bit");
            }
            finally
            {
                harmony.UnpatchAll("weathersurfaces.mooncheck");
                quiet.UnpatchAll("weathersurfaces.mooncheck.quiet");
                planets.SetValue(null, nowhere);
                MoonShadow.TestInUse = 0f;
                MoonLight.Share = 0f;
            }
        }
    }
}
