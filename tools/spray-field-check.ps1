# The haze of splashes over a field of high grass, worked out on the processor from the text of the shader itself (Shaders\Spray.hlsl): no graphics card, no game and no build of the plugin.
# The functions that make the haze are turned into C# word for word, and run for each place of a small picture of a made-up field: gentle ground, grass to half a metre in the depth picture, rain in full everywhere, no gusts, nothing that
# keeps the rain off. What is asked:
#   Streaks   that no place is off the mean of its two neighbours in the row: the haze knows nothing of blades. At height 1 and 4, looking level, 30 and 60 degrees down and up.
#   Turned    that a line from the eye has the same haze before it whichever way the camera is turned, whether the ground it goes over is in the picture or not.
#   Walked    that as the camera goes on by two centimetres at a time the haze goes on evenly.
#   Bare      (with -Against) that over bare ground there is as much of it as by the other text.
# The last line is SPRAY FIELD CHECK PASSED or SPRAY FIELD CHECK FAILED.
#   -Shader: another text to try (git show <commit>:Shaders/Spray.hlsl > file).   -Against: one to hold the amounts against.   -Out: a folder for small grey pictures of the haze alone.
param(
    [string]$Shader = (Join-Path $PSScriptRoot "..\Shaders\Spray.hlsl"),
    [string]$Against = "",
    [string]$Out = "",
    [int]$Threads = 2
)
$ErrorActionPreference = "Stop"

# ---- vectors as the shader has them -------------------------------------------------------------------------------------------------
$names = "x", "y", "z", "w"
$sb = New-Object Text.StringBuilder
foreach ($t in "float", "int") { foreach ($n in 2, 3, 4) {
    $v = "$t$n"; $c = $names[0..($n - 1)]
    [void]$sb.AppendLine("public struct $v { public $t " + ($c -join ", ") + ";")
    [void]$sb.AppendLine("public $v(" + (($c | % { "$t $_`_" }) -join ", ") + ") { " + (($c | % { "$_=$_`_;" }) -join " ") + " }")
    [void]$sb.AppendLine("public static implicit operator $v($t s) { return new $v(" + (($c | % { "s" }) -join ",") + "); }")
    if ($t -eq "int") {
        [void]$sb.AppendLine("public static implicit operator float$n($v a) { return new float$n(" + (($c | % { "a.$_" }) -join ",") + "); }")
        [void]$sb.AppendLine("public static explicit operator $v(float$n a) { return new $v(" + (($c | % { "(int)a.$_" }) -join ",") + "); }")
    }
    foreach ($op in "+", "-", "*", "/") { [void]$sb.AppendLine("public static $v operator $op($v a, $v b) { return new $v(" + (($c | % { "a.$_ $op b.$_" }) -join ",") + "); }") }
    [void]$sb.AppendLine("public static $v operator -($v a) { return new $v(" + (($c | % { "-a.$_" }) -join ",") + "); }")
    foreach ($op in "<", ">", "<=", ">=", "==", "!=") { [void]$sb.AppendLine("public static bool$n operator $op($v a, $v b) { return new bool$n(" + (($c | % { "a.$_ $op b.$_" }) -join ",") + "); }") }
    [void]$sb.AppendLine("public override bool Equals(object o) { return false; } public override int GetHashCode() { return 0; }")
    if ($t -eq "float" -and $n -eq 4) { [void]$sb.AppendLine("public float a { get { return w; } }") }
    foreach ($i in $c) { foreach ($j in $c) {
        [void]$sb.AppendLine("public $t`2 $i$j { get { return new $t`2($i,$j); } }")
        foreach ($k in $c) { [void]$sb.AppendLine("public $t`3 $i$j$k { get { return new $t`3($i,$j,$k); } }") } } }
    [void]$sb.AppendLine("}")
} }
foreach ($n in 2, 3, 4) { $c = $names[0..($n - 1)]
    [void]$sb.AppendLine("public struct bool$n { public bool " + ($c -join ", ") + "; public bool$n(" + (($c | % { "bool $_`_" }) -join ", ") + ") { " + (($c | % { "$_=$_`_;" }) -join " ") + " } }") }
# ---- and the functions of the language ----------------------------------------------------------------------------------------------
[void]$sb.AppendLine("public class Lang {")
$one = @{ abs = "Math.Abs({0})"; floor = "(float)Math.Floor({0})"; ceil = "(float)Math.Ceiling({0})"; round = "(float)Math.Round({0})"; exp = "(float)Math.Exp({0})"; exp2 = "(float)Math.Pow(2.0,{0})"; log = "(float)Math.Log({0})"; log2 = "(float)Math.Log({0},2.0)"; sqrt = "(float)Math.Sqrt({0})"; saturate = "Math.Min(Math.Max({0},0f),1f)"; frac = "({0}-(float)Math.Floor({0}))" }
foreach ($f in $one.Keys) {
    [void]$sb.AppendLine("public static float $f(float a) { return " + ($one[$f] -f "a") + "; }")
    foreach ($n in 2, 3, 4) { [void]$sb.AppendLine("public static float$n $f(float$n a) { return new float$n(" + (($names[0..($n - 1)] | % { "$f(a.$_)" }) -join ",") + "); }") } }
foreach ($f in "min", "max", "pow") { $m = (Get-Culture).TextInfo.ToTitleCase($f)
    [void]$sb.AppendLine("public static float $f(float a, float b) { return (float)Math.$m(a,b); }")
    foreach ($n in 2, 3, 4) { [void]$sb.AppendLine("public static float$n $f(float$n a, float$n b) { return new float$n(" + (($names[0..($n - 1)] | % { "$f(a.$_,b.$_)" }) -join ",") + "); }") } }
[void]$sb.AppendLine("public static float lerp(float a, float b, float t) { return a+(b-a)*t; } public static float smoothstep(float a, float b, float x) { float t=saturate((x-a)/(b-a)); return t*t*(3f-2f*t); }")
foreach ($n in 2, 3, 4) { $c = $names[0..($n - 1)]
    [void]$sb.AppendLine("public static float$n lerp(float$n a, float$n b, float t) { return a+(b-a)*t; }")
    [void]$sb.AppendLine("public static float dot(float$n a, float$n b) { return " + (($c | % { "a.$_*b.$_" }) -join "+") + "; } public static float length(float$n a) { return (float)Math.Sqrt(dot(a,a)); } public static float$n normalize(float$n a) { return a/length(a); }")
    [void]$sb.AppendLine("public static bool any(bool$n a) { return " + (($c | % { "a.$_" }) -join "||") + "; } public static bool all(bool$n a) { return " + (($c | % { "a.$_" }) -join "&&") + "; }") 
    [void]$sb.AppendLine("public static float$n float$n(" + (($c | % { "float $_" }) -join ",") + ") { return new float$n(" + ($c -join ",") + "); } public static int$n int$n(" + (($c | % { "int $_" }) -join ",") + ") { return new int$n(" + ($c -join ",") + "); }") }
[void]$sb.AppendLine(@"
public static float3 float3(float2 a, float z) { return new float3(a.x,a.y,z); } public static float4 float4(float3 a, float w) { return new float4(a.x,a.y,a.z,w); } public static int3 int3(int2 a, int z) { return new int3(a.x,a.y,z); }
public static int4 int4(int2 a, int z, int w) { return new int4(a.x,a.y,z,w); } public static float4 float4(float a, float3 b) { return new float4(a,b.x,b.y,b.z); }
public static int2 clamp(int2 a, int2 low, int2 high) { return new int2(Math.Min(Math.Max(a.x,low.x),high.x),Math.Min(Math.Max(a.y,low.y),high.y)); }
public static float clamp(float a, float low, float high) { return Math.Min(Math.Max(a,low),high); }
// Half as many bits, as the card keeps them.
public static int f32tof16(float v) { if (!(v > 0f)) return 0; int e = (int)Math.Floor(Math.Log(v, 2.0)); e = Math.Max(e, -14); int m = (int)Math.Floor(v / Math.Pow(2, e) * 1024.0); return m < 1024 ? m : ((e + 15) << 10) + (m - 1024); }
public static float f16tof32(int h) { h &= 0xFFFF; int e = h >> 10 & 31, m = h & 1023; return (float)(e == 0 ? m / 1024.0 * Math.Pow(2, -14) : (1.0 + m / 1024.0) * Math.Pow(2, e - 15)); }
}
"@)

# ---- the text of the shader, as C# -----------------------------------------------------------------------------------------------------
function Get-Part([string]$text, [string]$name) {
    $m = [regex]::Match($text, "(?m)^(\[numthreads[^\n]*\]\n)?(\w+) $name\([^\n]*\)( \{[^\n]*\}| *)\n")
    if (-not $m.Success) { return "" }
    if ($m.Value.TrimEnd().EndsWith("}")) { return $m.Value }
    $end = $text.IndexOf("`n}", $m.Index + $m.Length - 1)
    return $text.Substring($m.Index, $end + 2 - $m.Index) + "`n"
}
function Get-Class([string]$path, [string]$class) {
    $t = [IO.File]::ReadAllText((Resolve-Path $path).Path).Replace("`r`n", "`n")
    $t = [regex]::Replace($t, "//[^\n]*", "")
    $code = ""
    foreach ($m in [regex]::Matches($t, "(?m)^#define (\w+) ([0-9.]+)\s*$")) { $code += "const " + $(if ($m.Groups[2].Value.Contains(".")) { "float" } else { "int" }) + " " + $m.Groups[1].Value + " = " + $m.Groups[2].Value + ";`n" }
    foreach ($m in [regex]::Matches($t, "(?m)^static const float (\w+) = ([^;]+);")) { $code += "const float " + $m.Groups[1].Value + " = " + $m.Groups[2].Value + ";`n" }
    foreach ($m in [regex]::Matches($t, "(?m)^struct (\w+) \{ ([^}]*)\};")) { $code += "public struct " + $m.Groups[1].Value + " { " + [regex]::Replace($m.Groups[2].Value, "(float\d?|bool|uint) ", 'public $1 ') + "}`n" }
    $land = $t.Contains("SprayAlong(")
    foreach ($n in "SprayPacked", "SprayUnpacked", "SprayNear", "SprayWay", "SprayWorld", "SprayPixel", "SprayDrawn", "SprayOver", "SprayLeans", "SprayStands", "SprayHasLand", "CSSprayLand", "SprayLookAlong", "SprayUnder", "SprayPiece", "SprayAlong", "SpraySlope", "SprayOf",
        "SprayLong", "SprayBefore", "SprayDown", "SprayAtWork", "CSSprayNear", "SprayBack", "CSSprayLight") { $code += Get-Part $t $n }
    $code = [regex]::Replace($code, "\[(branch|loop|unroll|numthreads[^\]]*)\]\s*", "")
    $code = [regex]::Replace($code, " : SV_\w+", "")
    $code = [regex]::Replace($code, "\buint(\d?)\b", 'int$1')
    $code = $code.Replace("0x80000000u", "(-2147483647-1)")
    $code = [regex]::Replace($code, "\b(\d+)u\b", '$1')
    $code = [regex]::Replace($code, "(?<![\w.])(\d+\.\d*(e-?\d+)?|\d+e-?\d+)(?![\w.])", '$1f')
    $code = [regex]::Replace($code, "static const float2 parts\[4\] = ", "float2[] parts = ")
    $code = $code.Replace("inout ", "ref ")
    $code = [regex]::Replace($code, "\bconst (int m|int f)\b", '$1')
    $code = $code.Replace(", over, rough)", ", out over, out rough)").Replace(", even, thin)", ", ref even, ref thin)").Replace(", through, lowest)", ", ref through, ref lowest)")
    $code = $code.Replace("id.xy + 0.5f", "(float2)id.xy + 0.5f"); $code = [regex]::Replace($code, "(?<![\w.])(SprayPixel\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\)|pixel|from) \+ 0\.5f", '(float2)$1 + 0.5f')
    $code = [regex]::Replace($code, "(?m)^(int|void|float|float2|float3|float4|bool|SprayAt|SprayLook|int2) ((CS)?Spray)", 'public $1 $2')
    $goes = if ($land) { "float4 passes; int p = SprayOf(place, out has, out passes); Passes.Put(place, passes); return p;" } else { "return SprayOf(place, out has);" }
    $makes = if ($land) { "for (int m=0;m<2;m++) for (int y=0;y<128;y++) for (int x=0;x<128;x++) CSSprayLand(new int3(x,y,m));" } else { "" }
    return "public class $class : Field {`n" + $code + @"
    float SprayDeep(float3 at, float3 normal, float sine, float away, float what, float deep) { return SprayDeep(at, normal, sine, what, deep); }
    float SprayDeep(float3 at, float3 normal, float sine, float what, float deep) { return SprayWets(at, sine, deep); }
    float SprayWets(float3 at, float sine, float deep) { return deep < SprayLeast * max(sine, 1f / SprayLongest) ? 0f : deep; }
    float SprayOpen(float3 at, float3 normal, float what) { return 1f; }
    public $class() { SprayTiles.Flag = $(if ($land) { "int.MinValue" } else { "0" }); }
    protected override int From(int2 place, out float has) { $goes }
    protected override void Land() { $makes }
    protected override void Near(int3 g, int3 w) { CSSprayNear(g, w); }
    protected override void Light(int3 g, int3 w) { CSSprayLight(g, w); }
}
"@
}

# ---- the field, and the run --------------------------------------------------------------------------------------------------------------
$world = @'
public class Buf { public int Wide, Flag; public int this[int n] { get { return (int)((n % Wide) | (n / Wide) << 16 | Flag); } } }
public class Pic<T> { public int W, H; public T[] D; public T None;
    public Pic(int w, int h) { W = w; H = h; D = new T[w * h]; }
    public T Load(int3 p) { return p.x < 0 || p.y < 0 || p.x >= W || p.y >= H ? None : D[p.x + p.y * W]; }
    public void Put(int2 p, T v) { D[p.x + p.y * W] = v; }
    public T this[int2 p] { get { return Load(new int3(p.x, p.y, 0)); } set { Put(p, value); } } }
public class Maps { public float[][] D = new float[6][];
    public float Load(int4 p) { return D[p.z][p.x + p.y * 128]; }
    static int C(int v) { return Math.Min(Math.Max(v, 0), 127); }
    public float SampleLevel(int s, float3 uv, float l) { float x = uv.x * 128f - .5f, y = uv.y * 128f - .5f; int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y); x -= ix; y -= iy; float[] d = D[(int)(uv.z + .5f)];
        float a = d[C(ix) + C(iy) * 128], b = d[C(ix + 1) + C(iy) * 128], c = d[C(ix) + C(iy + 1) * 128], e = d[C(ix + 1) + C(iy + 1) * 128]; return (a + (b - a) * x) * (1f - y) + (c + (e - c) * x) * y; } }
public class Lands { public float2[][] D = { new float2[16384], new float2[16384] };
    static int C(int v) { return Math.Min(Math.Max(v, 0), 127); }
    public float2 this[int3 p] { set { D[p.z][p.x + p.y * 128] = value; } }
    public float2 SampleLevel(int s, float3 uv, float l) { float x = uv.x * 128f - .5f, y = uv.y * 128f - .5f; int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y); x -= ix; y -= iy; float2[] d = D[(int)(uv.z + .5f)];
        float2 a = d[C(ix) + C(iy) * 128], b = d[C(ix + 1) + C(iy) * 128], c = d[C(ix) + C(iy + 1) * 128], e = d[C(ix + 1) + C(iy + 1) * 128]; return (a + (b - a) * x) * (1f - y) + (c + (e - c) * x) * y; } }
public class Seen { public Field F;
    public float Load(int3 p) { return F.LookAt(p.x, p.y); } }
public class SeenLies { public Field F; public float4 Load(int3 p) { return new float4(0f, 0f, 0f, F.LiesAt(p.x, p.y)); } }

public abstract class Field : Lang {
    public const int FALL_NOW = 0, FALL_STRAIGHT = 2, FALL_PLACES = 128;
    protected const int Smooth = 0, Exact = 0;
    protected float4 spraySize, sprayLook, sprayReach, sprayFoot, sprayMore, sprayDials, sprayGrades, lens, right, up, back, planet, fallsUp, falls;
    protected float4[] fallMap = new float4[18], fallLies = new float4[6];
    protected Seen Depth; protected SeenLies SprayLies; protected Maps FallGround = new Maps(); protected Lands SprayLand = new Lands(), SprayLandOut;
    protected Pic<int> SprayFrom, SprayFromOut; protected Pic<float4> SprayPasses, Passes; protected Pic<float> SprayHidesOut; protected Pic<float3> SprayGivesOut; protected Buf SprayTiles = new Buf();
    protected float3 DropInView(float3 v) { return new float3(dot(v, right.xyz), dot(v, up.xyz), -dot(v, back.xyz)); }
    protected float3 SprayLit(float3 at, float3 dir) { return 1f; }
    protected float DropLeft(float3 dir, float2 uv, float away, float rains) { return 1f; }
    protected float DropFallen(float3 p) { return 1f; }
    protected bool BadWeatherPixel(float4 v) { return false; }
    protected float4 fallsSide = new float4(1f, 0f, 0f, 0f), fallsNorth = new float4(0f, 0f, 1f, 0f);
    protected abstract int From(int2 place, out float has); protected abstract void Land(); protected abstract void Near(int3 g, int3 w); protected abstract void Light(int3 g, int3 w);

    public int Wide = 1440, Tall = 816; public float Grass = 0.5f; public float Hill = 1f; public bool Smoothed;
    float3 _eye; float[] _depth; float[] _lies;
    // Gentle ground, metres. (x east, y up, z north.)
    public float Ground(float x, float z) { return Hill * (1.1f * (float)Math.Sin(x / 37.0 + 0.4) * (float)Math.Cos(z / 45.0) + 0.35f * (float)Math.Sin(x / 11.0 + z / 17.0) + 0.05f * (float)Math.Sin(x / 2.3) * (float)Math.Sin(z / 1.9)); }
    static float Dice(int a, int b) { uint h = unchecked((uint)(a * 374761393 + b * 668265263)); h = unchecked((h ^ h >> 13) * 1274126177u); return ((h ^ h >> 16) & 0xFFFF) / 65535f; }
    float Blade(float x, float z) { return Grass * (0.35f + 0.65f * Dice((int)Math.Floor(x / 1.7f), (int)Math.Floor(z / 1.7f))) * Dice((int)Math.Floor(x / 0.05f), (int)Math.Floor(z / 0.05f)); }
    void Look(int x, int y, out float near, out float what) {
        float3 way = new float3((x + .5f) / Wide * 2f - 1f, -((y + .5f) / Tall * 2f - 1f), 1f) * new float3(lens.x, lens.y, 1f), w = right.xyz * way.x + up.xyz * way.y - back.xyz * way.z;
        near = 0f; what = 0f; float t = 0.3f, was = 0.3f;
        for (int n = 0; n < 600 && t < 900f; n++) {
            float over = _eye.y + w.y * t - Ground(_eye.x + w.x * t, _eye.z + w.z * t);
            if (over < Grass && Grass > 0f && t < 150f) { if (over < Blade(_eye.x + w.x * t, _eye.z + w.z * t)) { near = 1f / t; what = 1f / 3f; if (over > 0f) return; } }
            if (over <= 0f) { float lo = was, hi = t; for (int k = 0; k < 16; k++) { float m = .5f * (lo + hi); if (_eye.y + w.y * m > Ground(_eye.x + w.x * m, _eye.z + w.z * m)) lo = m; else hi = m; } near = 1f / hi; what = 1f; return; }
            was = t; t += over < Grass && t < 150f ? Math.Min(0.02f + 0.001f * t, 0.1f) : Math.Max(0.02f + 0.002f * t, 0.35f * Math.Max(over - Grass, 0f) / Math.Max(0.35f - w.y, 0.3f)); }
        near = 0f; what = 0f; }
    int At(int x, int y) { int n = x + y * Wide; if (_lies[n] < 0f) { float a, b; Look(x, y, out a, out b); _depth[n] = a; _lies[n] = b; } return n; }
    public float LookAt(int x, int y) { return _depth[At(x, y)]; }
    public float LiesAt(int x, int y) { return _lies[At(x, y)]; }

    public float[] Hides, Fars, Marks; public int W, H; public float3 Dir(float x, float y) { float3 way = new float3((x * 4f + 2.5f) / Wide * 2f - 1f, -((y * 4f + 2.5f) / Tall * 2f - 1f), 1f) * new float3(lens.x, lens.y, 1f); return right.xyz * way.x + up.xyz * way.y - back.xyz * way.z; }
    public bool Place(float3 dir, out float x, out float y) { float3 v = DropInView(dir); x = y = 0f; if (v.z < .05f) return false; x = ((v.x / v.z / lens.x * .5f + .5f) * Wide - 2.5f) / 4f; y = ((.5f - .5f * v.y / v.z / lens.y) * Tall - 2.5f) / 4f; return x >= 0f && y >= 0f && x < W - 1 && y < H - 1; }

    // One picture. `down`, `turned`: degrees.
    public void Run(float ex, float ez, float eyes, float turned, float down, float high, int threads) {
        W = Wide / 4; H = Tall / 4; double a = turned * Math.PI / 180, d = down * Math.PI / 180;
        _eye = new float3(ex, Ground(ex, ez) + eyes, ez);
        float3 f = new float3((float)(Math.Sin(a) * Math.Cos(d)), (float)-Math.Sin(d), (float)(Math.Cos(a) * Math.Cos(d))), r = new float3((float)Math.Cos(a), 0f, (float)-Math.Sin(a));
        float3 u = new float3(f.y * r.z - f.z * r.y, f.z * r.x - f.x * r.z, f.x * r.y - f.y * r.x);
        right = float4(r, 0f); up = float4(u, 0f); back = float4(-f, 0f); fallsUp = new float4(0f, 1f, 0f, 0f);
        lens = new float4((float)Math.Tan(35 * Math.PI / 180) * Wide / Tall, (float)Math.Tan(35 * Math.PI / 180), 0f, 1f);
        spraySize = new float4(Wide, Tall, W, H); sprayLook = new float4(.22f * high, .0135f * 2f * (float)Math.Pow(high, .7), 130f, 240f);
        sprayReach = new float4(5f, 4f, 11f, 34f); sprayFoot = new float4(0f, 0f, 0f, 0f); sprayMore = new float4(1f, 0f, 0f, 1f); sprayDials = new float4(1f, 1f, 0f, .1f); sprayGrades = new float4(1f, 1f, 0f, 0f);
        for (int m = 0; m < 6; m++) { if (m == 2 || m == 3) continue; float place = (m & 1) == 0 ? 1f : 4f, lean = m < 2 ? .35f : 0f; fallLies[m] = new float4(1f, place, 0f, 0f);
            int fx = (int)Math.Floor(ex / place / 8f) * 8 - 64, fz = (int)Math.Floor(ez / place / 8f) * 8 - 64; float[] high1 = new float[16384];
            for (int y = 0; y < 128; y++) for (int x = 0; x < 128; x++) { float e = (x + fx + .5f) * place, n = (y + fz + .5f) * place, h = 0f; for (int k = 0; k < 8; k++) h = Ground(e - lean * h, n); high1[x + y * 128] = h - .5f * place; }
            FallGround.D[m] = high1;
            fallMap[m * 3] = new float4(1f / place, lean / place, 0f, (ex + lean * _eye.y) / place - fx); fallMap[m * 3 + 1] = new float4(0f, 0f, 1f / place, ez / place - fz); fallMap[m * 3 + 2] = new float4(0f, 1f, 0f, _eye.y); }
        _depth = new float[Wide * Tall]; _lies = new float[Wide * Tall]; for (int n = 0; n < _lies.Length; n++) _lies[n] = -1f;
        Depth = new Seen { F = this }; SprayLies = new SeenLies { F = this }; SprayLandOut = SprayLand;
        SprayFrom = SprayFromOut = new Pic<int>(W, H); SprayPasses = Passes = new Pic<float4>(W, H); SprayHidesOut = new Pic<float>(W, H); SprayGivesOut = new Pic<float3>(W, H); SprayTiles.Wide = (W + 7) / 8;
        lens.z = 0f; lens.w = 1f;
        Land();
        var po = new ParallelOptions { MaxDegreeOfParallelism = threads };
        Parallel.For(0, H, po, y => { for (int x = 0; x < W; x++) { float has; SprayFromOut.Put(new int2(x, y), From(new int2(x, y), out has)); } });
        // (The second pass writes two bits into what it reads, which none of its readers looks at: one after the other here.)
        int tw = (W + 7) / 8, th = (H + 7) / 8;
        for (int pass = 0; pass < 2; pass++) { int which = pass; Parallel.For(0, th, po, ty => { for (int tx = 0; tx < tw; tx++) for (int k = 0; k < 64; k++) { var g = new int3(tx + ty * tw, 0, 0); var w = new int3(k & 7, k >> 3, 0); if (which == 0) Near(g, w); else Light(g, w); } }); }
        Hides = SprayHidesOut.D; Fars = new float[W * H]; Marks = new float[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) { float n = LookAt(x * 4 + 2, y * 4 + 2); Fars[x + y * W] = n > 0f ? length(Dir(x, y)) / n : 1e6f; Marks[x + y * W] = LiesAt(x * 4 + 2, y * 4 + 2); }
    }

    // How far each place is off the mean of its two neighbours in the row, more than the rows over and under it would have it (the haze ends at the crest of the country, and that line slopes): the mean, and what 999 in 1000 are under. (What stands within eight metres is left out: a blade right before the eyes has the haze behind it.)
    public float[] Streaks() { var l = new List<float>(); double all = 0, off = 0; for (int y = 1; y < H - 1; y++) for (int x = 1; x < W - 1; x++) { int n = x + y * W; if (Fars[n] < 8f || Fars[n - 1] < 8f || Fars[n + 1] < 8f) continue; float o = Math.Max(Math.Abs(Hides[n] - .5f * (Hides[n - 1] + Hides[n + 1])) - .25f * Math.Abs(Hides[n - W] - Hides[n + W]), 0f); l.Add(o); off += o; all += Hides[n]; }
        l.Sort(); int c = Math.Max(l.Count, 1); return new float[] { (float)(off / c), l.Count > 0 ? l[l.Count - 1 - l.Count / 1000] : 0f, l.Count, (float)(all / c) }; }
    // The same down the columns: a step across the picture.
    public float[] Steps() { var l = new List<float>(); for (int y = 1; y < H - 1; y++) for (int x = 0; x < W; x++) { int n = x + y * W; if (Fars[n] < 8f || Fars[n - W] < 8f || Fars[n + W] < 8f) continue; l.Add(Math.Abs(Hides[n] - .5f * (Hides[n - W] + Hides[n + W]))); } l.Sort(); return new float[] { l.Count > 0 ? l[l.Count - 1 - l.Count / 1000] : 0f, l.Count }; }
    // The lines that are in the other picture as well: how many, how much it hides of them there and here, and by how much 99 in 100 at the most are out of what the sixteen places round them there have.
    public float[] Held(Field other) { var l = new List<float>(); double a = 0, b = 0; for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) { if (Fars[x + y * W] < 8f) continue; float px, py; if (!other.Place(Dir(x, y), out px, out py)) continue; int ix = (int)px, iy = (int)py, n = ix + iy * W; px -= ix; py -= iy; float[] h = other.Hides;
        float then = lerp(lerp(h[n], h[n + 1], px), lerp(h[n + W], h[n + W + 1], px), py), low = 9f, most = 0f; if (ix < 1 || iy < 1 || ix > W - 3 || iy > H - 3) continue; for (int k = -1; k < 3; k++) for (int c1 = -1; c1 < 3; c1++) { low = Math.Min(low, h[n + c1 + k * W]); most = Math.Max(most, h[n + c1 + k * W]); } float now = Hides[x + y * W];
        l.Add(Math.Max(Math.Max(low - now, now - most), 0f)); a += then; b += now; } l.Sort(); int c = l.Count; return c == 0 ? new float[] { 0, 0, 0, 0 } : new float[] { c, (float)(a / c), (float)(b / c), l[c * 99 / 100] }; }
    public float[] Bands(float[] edges) { var r = new float[edges.Length - 1]; for (int k = 0; k < r.Length; k++) { double s = 0; int c = 0; for (int n = 0; n < Hides.Length; n++) if (Fars[n] >= edges[k] && Fars[n] < edges[k + 1]) { s += Hides[n]; c++; } r[k] = c > 0 ? (float)(s / c) : 0f; } return r; }
    public float Differ(float[] was) { var l = new List<float>(); for (int n = 0; n < Hides.Length; n++) if (Fars[n] >= 8f) l.Add(Math.Abs(Hides[n] - was[n])); l.Sort(); return l[l.Count - 1 - l.Count / 1000]; }
    public void Save(string file) { using (var b = new System.Drawing.Bitmap(W, H)) { for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) { int v = Math.Min((int)(Hides[x + y * W] * 255f + .5f), 255); b.SetPixel(x, y, System.Drawing.Color.FromArgb(v, v, v)); } b.Save(file, System.Drawing.Imaging.ImageFormat.Png); } }
}
'@
$all = "using System; using System.Collections.Generic; using System.Threading.Tasks;`n#pragma warning disable`n" + $sb.ToString() + $world + (Get-Class $Shader "Mine") + $(if ($Against) { Get-Class $Against "Theirs" })
if ($Out) { New-Item -ItemType Directory -Force $Out | Out-Null; [IO.File]::WriteAllText((Join-Path $Out "said.cs"), $all) }
Add-Type -IgnoreWarnings -ReferencedAssemblies System.Drawing -TypeDefinition $all

$script:bad = 0
function Say([bool]$good, [string]$what) { if (-not $good) { $script:bad++ }; Write-Output ($(if ($good) { "  ok     " } else { "  FAULT  " }) + $what) }
$f3 = { param($v) $v.ToString("0.0000", [Globalization.CultureInfo]::InvariantCulture) }
Write-Output "The haze by $Shader"
foreach ($high in 1, 4) {
    $first = $null
    foreach ($down in 0, 30, 60, -30, -60) {
        $m = New-Object Mine; $m.Run(3, 5, 1.7, -40, $down, $high, $Threads)
        if ($Out) { $m.Save((Join-Path $Out ("h{0}-{1}.png" -f $high, $(if ($down -lt 0) { "up$(-$down)" } else { "down$down" })))) }
        $s = $m.Streaks(); $t = $m.Steps()
        Say ($s[0] -lt 0.002 -and $s[1] -lt 0.012) ("height $high, looking $down down: off the mean of its neighbours in the row by $(& $f3 $s[0]) on the mean, 999 in 1000 of $($s[2]) places by less than $(& $f3 $s[1]); in the column $(& $f3 $t[0]); it hides $(& $f3 $s[3]) on the mean")
        if ($first -eq $null) { $first = $m; continue }
        $h = $m.Held($first)
        if ($h[0] -gt 500) { Say ($h[3] -lt 0.03 -and [Math]::Abs($h[1] - $h[2]) -lt 0.02 * [Math]::Max($h[1], 0.05)) ("         of $($h[0]) lines that are in the first picture too it hides $(& $f3 $h[2]), there $(& $f3 $h[1]); 99 in 100 are out by less than $(& $f3 $h[3])") }
    }
    # Turned about at one place, and on by two centimetres at a time.
    $m = New-Object Mine; $m.Run(3, 5, 1.7, -10, 0, $high, $Threads); $h = $m.Held($first)
    Say ($h[3] -lt 0.03) ("         turned 30 degrees round: $(& $f3 $h[2]), there $(& $f3 $h[1]); 99 in 100 are out by less than $(& $f3 $h[3])")
    $was = $null; $worst = 0.0; $jump = 0.0; $before = -1.0
    foreach ($n in 0..7) { $m = New-Object Mine; $m.Grass = 0; $m.Run((7.93 + 0.02 * $n), 5, 1.7, -40, 3, $high, $Threads); if ($was) { $d = $m.Differ($was); $worst = [Math]::Max($worst, $d) }; $was = $m.Hides }
    Say ($worst -lt 0.03) ("         on by two centimetres, eight times, over the border of the maps' own places: 999 in 1000 places differ from one picture to the next by less than $(& $f3 $worst)")
}
if ($Against) {
    $edges = [single[]](8, 12, 17, 25, 40, 70, 120, 200)
    foreach ($bare in 0.0, 0.5) { foreach ($high in 1, 2.29, 4) {
        $a = New-Object Mine; $b = New-Object Theirs; $a.Grass = $b.Grass = $bare; $a.Run(3, 5, 1.7, -40, 3, $high, $Threads); $b.Run(3, 5, 1.7, -40, 3, $high, $Threads)
        $x = $a.Bands($edges); $y = $b.Bands($edges)
        Write-Output ("  $(if ($bare) { 'grass' } else { 'bare ' }) at height $high, 8 12 17 25 40 70 120 200 m: " + (($x | % { $_.ToString('0.000') }) -join ' ') + "   by the other text " + (($y | % { $_.ToString('0.000') }) -join ' '))
        if ($Out) { $a.Save((Join-Path $Out "mine-$bare-$high.png")); $b.Save((Join-Path $Out "theirs-$bare-$high.png")) }
    } }
}
if ($script:bad) { Write-Output "SPRAY FIELD CHECK FAILED ($script:bad)"; exit 1 }
Write-Output "SPRAY FIELD CHECK PASSED"
