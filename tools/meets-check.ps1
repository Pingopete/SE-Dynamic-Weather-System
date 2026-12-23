# Offline check of the sums the cloud's shaders do about the size of the planet. Run after building; the game is not needed.
#
# The shaders work in numbers of about seven figures. On a planet of 1,000 km that is a few centimetres in how far a place
# is from its middle, and far worse in any sum that takes the square of one such length from another. This asks the
# shaders' own functions, as they are in the build, and works out the same in doubles:
#   - where a line of sight meets a sphere round the planet (Meets, MeetsFrom): how far over or under the sphere the place is
#     that they give. Both ways of doing it, the plain one and the one for large planets, on planets from 10 to 1,000 km
#     (on the 10 km one the cloud taken here is a third of the radius deep, three times what it has: nothing may go by the
#     cloud being thin beside its planet);
#   - how high a place is over the cloud base (OverBase against the plain sum): how far out, for places near the camera;
#   - the far world as the game lets it down, where the planet's average radius is under its low ground (Stood): a place is let
#     down here the way the game does it, and the shader has to find where it stood before;
#   - and where a line of sight meets a sphere that is let down so (MeetsDrawn).
# The shader with the questions in it is the plugin's whole sky shader text and a few lines more. It is built here, on a thread
# with a large stack, and kept nowhere.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\meets-check.ps1 [-Hardware]
# The last line is MEETS CHECK PASSED or MEETS CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [switch]$Hardware, [switch]$Software              # on the graphics card, which the game uses, and not the processor standing in for one
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (the same as tools\storm-check.ps1).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The check itself is compiled here into a small program of its own and run as a separate process, on a thread with a large
# stack (see tools\fault-check.ps1, which does the same, for why).
$driver = @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

public static class WsMeetsCheck
{
    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        if (Found.TryGetValue(name, out a)) return a;
        Found[name] = null;
        string p = Path.Combine(_bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
        return a;
    }

    public static int Faults;

    public static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }

    public static void Must(bool holds, string what)
    {
        if (!holds) Faults++;
        Say((holds ? "  ok     " : "  FAULT  ") + what);
    }

    /// <summary>The build, the game's folder, and 1 to draw on the graphics card.</summary>
    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        _bin = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        Exception died = null;
        var thread = new Thread(delegate ()
        {
            try { WsMeetsWork.Check(Assembly.Load(File.ReadAllBytes(args[0])), args[2] == "1"); }
            catch (Exception ex) { died = ex; }
        }, 256 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (died != null)
        {
            while (died is TargetInvocationException && died.InnerException != null) died = died.InnerException;
            Say("  FAULT  the check stopped: " + died);
            Faults++;
        }

        Say(Faults == 0 ? "MEETS CHECK PASSED" : "MEETS CHECK FAILED (" + Faults + " faults)");
        Environment.Exit(Faults == 0 ? 0 : 1);
        return 0;
    }
}

// What the shader is handed, and hands back: numbers of its own size.
public struct Vector3
{
    public float X, Y, Z;
    public Vector3(float x, float y, float z) { X = x; Y = y; Z = z; }
    public static Vector3 operator *(Vector3 a, float k) { return new Vector3(a.X * k, a.Y * k, a.Z * k); }
}

public struct Vector4
{
    public float X, Y, Z, W;
    public Vector4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
    public Vector4(Vector3 v, float w) { X = v.X; Y = v.Y; Z = v.Z; W = w; }
}

// And what it is held against: the same in doubles.
public struct V3
{
    public double X, Y, Z;
    public V3(double x, double y, double z) { X = x; Y = y; Z = z; }
    public static V3 operator +(V3 a, V3 b) { return new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
    public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
    public static V3 operator *(V3 a, double k) { return new V3(a.X * k, a.Y * k, a.Z * k); }
    public static double Dot(V3 a, V3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
    public double Length() { return Math.Sqrt(Dot(this, this)); }
    public V3 Unit() { return this * (1.0 / Length()); }
    public Vector3 Short() { return new Vector3((float)X, (float)Y, (float)Z); }
    public static V3 Of(Vector3 v) { return new V3(v.X, v.Y, v.Z); }
}

public static class WsMeetsWork
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // The questions. `a`: a line's way and a sphere's radius; `b`: a place, from the camera, and which question it is.
    const string Asks = @"
Texture2D<float4> AskedOf : register(t100);
float4 PSAsk(VOut i) : SV_Target
{
    int2 at = int2(i.pos.xy);
    float4 a = AskedOf.Load(int3(at.x, at.y * 2, 0)), b = AskedOf.Load(int3(at.x, at.y * 2 + 1, 0));
    if (b.w < 0.5)
        return float4(Meets(a.xyz, a.w), 0.0, 0.0);
    if (b.w < 1.5)
        return float4(MeetsFrom(b.xyz, a.xyz, a.w), 0.0, 0.0);
    if (b.w < 2.5)
        return float4(OverBase(b.xyz, length(b.xyz - planet.xyz)), 0.0, 0.0, 0.0);
    if (b.w < 3.5)
        return float4(StandsAt(b.xyz), 0.0);
    return float4(MeetsDrawn(a.xyz, a.w), 0.0, 0.0);
}
";

    const int Wide = 64;

    static Device _device;
    static DeviceContext _context;
    static VertexShader _vs;
    static PixelShader _ps;
    static Buffer _buffer;
    static Type _constants;
    static int _size;

    static float[] _filled;

    static void Put(string field, double x, double y, double z, double w)
    {
        int at = (int)Marshal.OffsetOf(_constants, field) / 4;
        _filled[at] = (float)x; _filled[at + 1] = (float)y; _filled[at + 2] = (float)z; _filled[at + 3] = (float)w;
    }

    // Every question asked in one drawing, and the answers read back.
    static Vector4[] Ask(List<Vector4> a, List<Vector4> b)
    {
        int tall = (a.Count + Wide - 1) / Wide;
        var asked = new Vector4[Wide * tall * 2];
        for (int n = 0; n < a.Count; n++)
        {
            asked[(n / Wide) * 2 * Wide + n % Wide] = a[n];
            asked[((n / Wide) * 2 + 1) * Wide + n % Wide] = b[n];
        }

        var given = new Vector4[a.Count];
        var about = new Texture2DDescription { Width = Wide, Height = tall * 2, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource };
        GCHandle held = GCHandle.Alloc(asked, GCHandleType.Pinned);
        try
        {
            using (var source = new Texture2D(_device, about, new DataRectangle(held.AddrOfPinnedObject(), Wide * 16)))
            using (var view = new ShaderResourceView(_device, source))
            {
                about.Height = tall; about.BindFlags = BindFlags.RenderTarget;
                using (var drawn = new Texture2D(_device, about))
                using (var target = new RenderTargetView(_device, drawn))
                {
                    about.BindFlags = BindFlags.None; about.Usage = ResourceUsage.Staging; about.CpuAccessFlags = CpuAccessFlags.Read;
                    using (var read = new Texture2D(_device, about))
                    {
                        _context.UpdateSubresource(_filled, _buffer);
                        _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        _context.VertexShader.Set(_vs);
                        _context.PixelShader.Set(_ps);
                        _context.PixelShader.SetConstantBuffer(0, _buffer);
                        _context.PixelShader.SetShaderResource(100, view);
                        _context.Rasterizer.SetViewport(0, 0, Wide, tall);
                        _context.OutputMerger.SetTargets(target);
                        _context.Draw(3, 0);
                        _context.CopyResource(drawn, read);
                        DataBox box = _context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        var row = new float[Wide * 4];
                        for (int y = 0; y < tall; y++)
                        {
                            Marshal.Copy(box.DataPointer + y * box.RowPitch, row, 0, row.Length);
                            for (int x = 0; x < Wide && y * Wide + x < given.Length; x++)
                                given[y * Wide + x] = new Vector4(row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]);
                        }
                        _context.UnmapSubresource(read, 0);
                    }
                }
            }
        }
        finally { held.Free(); }
        return given;
    }

    static string F(double value, string form) { return value.ToString(form, CultureInfo.InvariantCulture); }

    // How much of the way to the average radius the game has let a point down that stands so far off.
    static double Share(double off) { return Math.Min(Math.Max((off - 30000.0) / 50000.0, 0.0), 0.8); }

    // Where a place that is seen at `seen` (from the camera; the planet's middle at `middle`) stands, in doubles, by trying until it comes out.
    static V3 Stand(V3 seen, V3 middle, double down)
    {
        V3 stood = seen;
        for (int n = 0; n < 200; n++)
            stood = seen + (stood - middle).Unit() * (Share(stood.Length()) * down);
        return stood;
    }

    public static void Check(Assembly plugin, bool hardware)
    {
        Type sky = plugin.GetType("WeatherSurfaces.Sky", true);
        string source = (string)sky.GetProperty("NewText", All).GetValue(null) + Asks;
        _constants = sky.GetNestedType("Constants", All);
        _size = Marshal.SizeOf(_constants);
        _filled = new float[_size / 4];

        using (_device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
        using (CompilationResult vs = ShaderBytecode.Compile(source, "VS", "vs_5_0"))
        using (CompilationResult ps = ShaderBytecode.Compile(source, "PSAsk", "ps_5_0"))
        using (_vs = new VertexShader(_device, vs.Bytecode.Data))
        using (_ps = new PixelShader(_device, ps.Bytecode.Data))
        using (_buffer = new Buffer(_device, _size, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0))
        {
            _context = _device.ImmediateContext;
            using (var raster = new RasterizerState(_device, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid }))
            {
                _context.Rasterizer.State = raster;
                WsMeetsCheck.Say("drawn on " + (hardware ? "the graphics card" : "the processor") + "; errors are in metres: mean, and worst");
                Crossings();
                Heights();
                LetDown();
            }
        }
    }

    // The camera over the planet, as Sky.Pack hands it over: the whole of it in doubles, and then the constants.
    static V3 Middle(double low, double up, V3 way) { return way * -(low + up); }

    static void Place(V3 middle, double planetBase, bool large, double down)
    {
        double far = middle.Length();
        Put("Planet", middle.X, middle.Y, middle.Z, planetBase);
        double baseAsGiven = (float)planetBase;
        Put("HereUp", -middle.X / far, -middle.Y / far, -middle.Z / far, far);
        Put("FarOff", far - baseAsGiven, large ? 1.0 : 0.0, down, 0.0);
    }

    static readonly V3 Way = new V3(0.36, 0.48, 0.8), Ahead = new V3(0.8, -0.6, 0.0);     // straight up at the camera, and a way square on to it

    static V3 Line(double sine) { return (Ahead * Math.Sqrt(1.0 - sine * sine) + Way * sine); }

    static void Crossings()
    {
        double plainTiny = 0.0, plainSmall = 0.0, exactLarge = 0.0, plainLarge = 0.0;
        foreach (double low in new[] { 10000.0, 60000.0, 250000.0, 1000000.0 })
        {
            double planetBase = low + 1500.0 * Math.Sqrt(low / 60000.0), top = planetBase + 9000.0 * Math.Sqrt(low / 60000.0), ball = low - 300.0;
            foreach (bool large in new[] { false, true })
            {
                double sum = 0.0, worst = 0.0, lost = 0.0;
                var along = new List<double>();
                foreach (double up in new[] { 2.0, 150.0, 5000.0, 20000.0 })
                {
                    V3 middle = Middle(low, up, Way);
                    Place(middle, planetBase, large, 0.0);
                    var a = new List<Vector4>(); var b = new List<Vector4>(); var radii = new List<double>();
                    foreach (double radius in new[] { ball, planetBase, top })
                    {
                        // (Half of the lines evenly from well under the horizon to well over it. Half close about the line that only just
                        // touches the sphere, where there is one: that is the edge of the world, where most of a picture's far ground is.)
                        double touches = low + up > radius ? -Math.Sqrt(1.0 - radius * radius / ((low + up) * (low + up))) : 0.0;
                        for (int n = 0; n < 400; n++)
                        {
                            double sine = (n & 1) == 0 || touches == 0.0 ? -0.3 + 0.6 * (n + 0.5) / 400 : touches * (1.0 + 0.5 * Math.Pow(0.985, n));
                            Vector3 way = Line(sine).Unit().Short();
                            a.Add(new Vector4(way, (float)radius)); b.Add(new Vector4(0f, 0f, 0f, 0f)); radii.Add((float)radius);
                            // (And the same from a place some way along the line, for MeetsFrom.)
                            a.Add(new Vector4(way, (float)radius)); b.Add(new Vector4(Line(0.1).Short() * 3000f, 1f)); radii.Add((float)radius);
                        }
                    }

                    Vector4[] given = Ask(a, b);
                    for (int n = 0; n < given.Length; n++)
                    {
                        V3 from = V3.Of(new Vector3(b[n].X, b[n].Y, b[n].Z)), way = V3.Of(new Vector3(a[n].X, a[n].Y, a[n].Z));
                        double climbs = V3.Dot(from - middle, way), far2 = V3.Dot(from - middle, from - middle), inside = climbs * climbs - V3.Dot(way, way) * (far2 - radii[n] * radii[n]);
                        bool meets = inside > 0.0, said = given[n].Y >= given[n].X;
                        if (meets != said)
                        {
                            lost++;
                            continue;
                        }

                        if (!meets)
                            continue;
                        for (int which = 0; which < 2; which++)
                        {
                            double t = which == 0 ? given[n].X : given[n].Y;
                            double right = which == 0 ? (-climbs - Math.Sqrt(inside)) / V3.Dot(way, way) : (-climbs + Math.Sqrt(inside)) / V3.Dot(way, way);
                            if (right <= 0.0)
                                continue;       // (behind the camera: never asked after)
                            double height = Math.Abs((from + way * t - middle).Length() - radii[n]);
                            sum += height;
                            worst = Math.Max(worst, height);
                            along.Add(Math.Abs(t - right));
                        }
                    }
                }

                along.Sort();
                double mean = 0.0;
                foreach (double one in along) mean += one / along.Count;
                double most = along[along.Count - 1];
                if (!large && low < 20000.0) plainTiny = mean;
                else if (!large && low < 70000.0) plainSmall = mean;
                if (!large && low > 900000.0) plainLarge = mean;
                if (large && low > 900000.0) exactLarge = mean;
                WsMeetsCheck.Say("  crossings, " + F(low / 1000.0, "0") + " km, " + (large ? "from the camera's own height" : "the plain way") + ": along the line " + F(mean, "0.000") + ", " + F(most, "0.0") + " (one in a hundred over " + F(along[along.Count * 99 / 100], "0.00")
                    + "); in height " + F(sum / along.Count, "0.0000") + ", " + F(worst, "0.000") + "; found where there are none, or the other way about: " + F(lost, "0") + " of " + (along.Count + lost));
            }
        }

        WsMeetsCheck.Must(plainTiny <= plainSmall, "on 10 km, with cloud a third of the radius deep, the crossings are as near as on 60 km (" + F(plainTiny, "0.000") + " against " + F(plainSmall, "0.000") + " along the line, on average)");
        WsMeetsCheck.Must(exactLarge <= Math.Max(0.25 * plainLarge, plainSmall), "on 1,000 km the crossings for large planets are at least four times nearer than the plain way has them (" + F(exactLarge, "0.000") + " against " + F(plainLarge, "0.000") + " along the line; the plain way on 60 km: " + F(plainSmall, "0.000") + ")");
    }

    static void Heights()
    {
        double exactLarge = 0.0;
        foreach (double low in new[] { 10000.0, 60000.0, 1000000.0 })
        {
            double planetBase = low + 1500.0 * Math.Sqrt(low / 60000.0);
            foreach (bool large in new[] { false, true })
            {
                double sum = 0.0, worst = 0.0;
                int count = 0;
                V3 middle = Middle(low, 1.83, Way);
                Place(middle, planetBase, large, 0.0);
                var a = new List<Vector4>(); var b = new List<Vector4>();
                for (int n = 0; n < 1200; n++)
                {
                    double off = 0.5 * Math.Pow(1.0062, n);      // (from half a metre to 800 m)
                    a.Add(new Vector4(0f, 0f, 1f, 0f));
                    b.Add(new Vector4((Ahead * off + Way * (-1.5 + (n % 37) * 0.05)).Short(), 2f));
                }

                Vector4[] given = Ask(a, b);
                for (int n = 0; n < given.Length; n++)
                {
                    V3 at = V3.Of(new Vector3(b[n].X, b[n].Y, b[n].Z));
                    double error = Math.Abs(given[n].X - ((at - middle).Length() - (float)planetBase));
                    sum += error; count++;
                    worst = Math.Max(worst, error);
                }

                if (large && low > 900000.0) exactLarge = worst;
                WsMeetsCheck.Say("  heights near the camera, " + F(low / 1000.0, "0") + " km, " + (large ? "from the camera's own height" : "the plain way             ") + ": " + F(sum / count, "0.0000") + ", " + F(worst, "0.0000"));
            }
        }

        WsMeetsCheck.Must(exactLarge <= 0.004, "on 1,000 km a height near the camera is right to four millimetres (" + F(exactLarge, "0.0000") + ")");
    }

    static void LetDown()
    {
        foreach (double[] planet in new[] { new[] { 10000.0, 118.0 }, new[] { 60000.0, 710.0 }, new[] { 250000.0, 3000.0 }, new[] { 1000000.0, 12000.0 } })
        {
            // (A planet so small has no ground far enough from a camera on it for the game to let it down: there it is looked at from space.)
            bool tiny = planet[0] < 20000.0;
            double low = planet[0], down = planet[1], planetBase = low + 1500.0 * Math.Sqrt(low / 60000.0), top = planetBase + 9000.0 * Math.Sqrt(low / 60000.0);
            double sum = 0.0, worst = 0.0, crossSum = 0.0, crossWorst = 0.0;
            int count = 0, crossCount = 0, lost = 0, crossings = 0;
            foreach (double up in tiny ? new[] { 15000.0, 25000.0, 40000.0, 60000.0 } : new[] { 2.0, 1200.0, 5000.0, 20000.0 })
            {
                V3 middle = Middle(low, up, Way);
                Place(middle, planetBase, low > 100000.0, down);
                var a = new List<Vector4>(); var b = new List<Vector4>(); var stand = new List<V3>();
                foreach (double over in tiny ? new[] { 0.0, 300.0, 1800.0 } : new[] { 0.0, 1500.0, 9000.0 })
                {
                    for (int n = 0; n < 200; n++)
                    {
                        // A place so far off, so high over the low ground, let down as the game does it.
                        double turn = tiny ? 1.2 * n / 200.0 : (25000.0 + 1300.0 * n) / low;
                        V3 spot = middle + (Way * Math.Cos(turn) + Ahead * Math.Sin(turn)) * (low + over);
                        V3 seen = spot - (spot - middle).Unit() * (Share(spot.Length()) * down);
                        a.Add(new Vector4(0f, 0f, 1f, 0f)); b.Add(new Vector4(seen.Short(), 3f)); stand.Add(spot);
                    }
                }

                Vector4[] given = Ask(a, b);
                for (int n = 0; n < given.Length; n++)
                {
                    double error = (V3.Of(new Vector3(given[n].X, given[n].Y, given[n].Z)) - stand[n]).Length();
                    sum += error; count++;
                    worst = Math.Max(worst, error);
                }

                a.Clear(); b.Clear();
                foreach (double radius in new[] { planetBase, top })
                {
                    for (int n = 0; n < 400; n++)
                    {
                        a.Add(new Vector4(Line(tiny ? -1.0 + 0.4 * (n + 0.5) / 400 : -0.35 + 0.5 * (n + 0.5) / 400).Unit().Short(), (float)radius));
                        b.Add(new Vector4(0f, 0f, 0f, 4f));
                    }
                }

                given = Ask(a, b);
                for (int n = 0; n < given.Length; n++)
                {
                    // What the line does in truth: how high it stands over the sphere all the way along, in steps of 100 m.
                    V3 way = V3.Of(new Vector3(a[n].X, a[n].Y, a[n].Z));
                    double radius = a[n].W;
                    bool some = false;
                    for (double t = 100.0; t < 900000.0 && !some; t += 100.0 + t * 0.002)
                        some = (Stand(way * t, middle, down) - middle).Length() < radius;
                    bool said = given[n].Y >= given[n].X && given[n].Y > 0f;
                    crossings++;
                    if (some != said)
                    {
                        lost++;
                        continue;
                    }

                    if (!said)
                        continue;
                    foreach (double t in new double[] { given[n].X, given[n].Y })
                    {
                        if (t <= 0.0)
                            continue;
                        double height = Math.Abs((Stand(way * t, middle, down) - middle).Length() - radius);
                        crossSum += height; crossCount++;
                        crossWorst = Math.Max(crossWorst, height);
                    }
                }
            }

            WsMeetsCheck.Say("  " + F(low / 1000.0, "0") + " km, the average " + F(down, "0") + " m under the low ground: a far place put back up is out by " + F(sum / count, "0.0") + ", " + F(worst, "0.0")
                + "; a crossing with a sphere let down by " + F(crossSum / Math.Max(crossCount, 1), "0.0") + ", " + F(crossWorst, "0.0") + " in height; found where there are none, or the other way about: " + lost + " of " + crossings);
            WsMeetsCheck.Must(worst < down / 30.0 && crossWorst < down / 30.0 && lost <= crossings / 100, "both are within a thirtieth of how far the world is let down there (" + F(down / 30.0, "0") + " m)");
        }
    }
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-meets-check-" + [Guid]::NewGuid().ToString("N"))
if ($work.StartsWith($env:APPDATA, [StringComparison]::OrdinalIgnoreCase)) { throw "the scratch folder is inside the game's data: $work" }
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "meets-check.exe"
# (The game's SharpDX is built against the split-up names of the framework's own parts: the compiler has to be told where those are.)
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$with = @("System", "System.Core") + @("System.Runtime", "System.Runtime.InteropServices", "System.IO", "netstandard" | ForEach-Object { Join-Path $framework "$_.dll" } | Where-Object { Test-Path $_ }) + @("SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler" | ForEach-Object { Join-Path $GameBin "$_.dll" })
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies $with -TypeDefinition $driver
$said = @(& $program (Resolve-Path $PluginDll).Path $GameBin $(if ($Hardware) { "1" } else { "0" }))
$passed = $LASTEXITCODE -eq 0 -and $said.Count -gt 0 -and $said[-1] -like "MEETS CHECK PASSED*"
$said | ForEach-Object { Write-Host $_ }
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
if (-not $passed) {
    if ($said.Count -eq 0 -or $said[-1] -notlike "MEETS CHECK FAILED*") { Write-Host "MEETS CHECK FAILED (the check did not finish)" }
    exit 1
}
