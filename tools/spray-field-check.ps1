# The haze of splashes over a field of high grass, worked out on the processor from the text of the shader itself (Shaders\Spray.hlsl): no graphics card, no game and no build of the plugin.
# The functions that make the haze are turned into C# word for word, and run for each place of a small picture of a made-up field: gentle ground, grass to half a metre in the depth picture, rain in full everywhere, no gusts, nothing that
# keeps the rain off. What is asked:
#   Streaks   that no place is off the mean of its two neighbours in the row: the haze knows nothing of blades. At height 1 and 4, looking level, 30 and 60 degrees down and up.
#   Turned    that a line from the eye has the same haze before it whichever way the camera is turned, whether the ground it goes over is in the picture or not.
#   Walked    that as the camera goes on by two centimetres at a time the haze goes on evenly.
#   Cave      that from inside a cave under the field there is none on its walls, however thin the hill over it is.
#   Bare      (with -Against) that over bare ground there is as much of it as by the other text.
# The last line is SPRAY FIELD CHECK PASSED or SPRAY FIELD CHECK FAILED.
#   -Shader: another text to try (git show <commit>:Shaders/Spray.hlsl > file).   -Against: one to hold the amounts against.   -Out: a folder for small grey pictures of the haze alone.
param(
    [string]$Shader = (Join-Path $PSScriptRoot "..\Shaders\Spray.hlsl"),
    [string]$Against = "",
    [string]$Out = "",
    [string]$Motion = "",       # still+walk+turn: the motion part instead (see the end)
    [switch]$Jitter, [string]$Set = "",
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
    if ($t -eq "int") { [void]$sb.AppendLine("public static $v operator >>($v a, int s) { return new $v(" + (($c | % { "a.$_>>s" }) -join ",") + "); }") }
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
public static int2 int2f(float2 a) { return (int2)a; }
public static float clamp(float a, float low, float high) { return Math.Min(Math.Max(a,low),high); }
// Half as many bits, as the card keeps them.
public static int f32tof16(float v) { if (!(v > 0f)) return 0; int e = (int)Math.Floor(Math.Log(v, 2.0)); e = Math.Max(e, -14); int m = (int)Math.Floor(v / Math.Pow(2, e) * 1024.0); return m < 1024 ? m : ((e + 15) << 10) + (m - 1024); }
public static float4 f16tof32(int4 h) { return new float4(f16tof32(h.x),f16tof32(h.y),f16tof32(h.z),f16tof32(h.w)); }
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
    $t = [regex]::Replace($t, "( |\)) ?: SV_\w+", '$1')
    $code = ""
    foreach ($m in [regex]::Matches($t, "(?m)^#define (\w+) ([0-9.]+)\s*$")) { $code += "const " + $(if ($m.Groups[2].Value.Contains(".")) { "float" } else { "int" }) + " " + $m.Groups[1].Value + " = " + $m.Groups[2].Value + ";`n" }
    foreach ($m in [regex]::Matches($t, "(?m)^static const float (\w+) = ([^;]+);")) { $code += "const float " + $m.Groups[1].Value + " = " + $m.Groups[2].Value + ";`n" }
    foreach ($m in [regex]::Matches($t, "(?m)^struct (\w+) \{ ([^}]*)\};")) { $code += "public struct " + $m.Groups[1].Value + " { " + [regex]::Replace($m.Groups[2].Value, "(float\d?|bool|uint) ", 'public $1 ') + "}`n" }
    $land = $t.Contains("SprayAlong(")
    foreach ($n in "SprayPacked", "SprayUnpacked", "SprayNear", "SprayWay", "SprayWorld", "SprayPixel", "SprayDrawn", "SprayOver", "SprayLeans", "SprayStands", "SprayHasLand", "CSSprayLand", "SprayLookAlong", "SprayUnder", "SprayPiece", "SprayStandsOn", "SprayAlong", "SpraySlope", "SprayOf",
        "SprayLong", "SprayBefore", "SprayDown", "SprayAtWork", "CSSprayNear", "SprayBack", "CSSprayLight", "SprayBetween", "PSSpray") { $code += Get-Part $t $n }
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
    $code = $code.Replace("id.xy + 0.5f", "(float2)id.xy + 0.5f"); $code = [regex]::Replace($code, "(?<![\w.])(SprayPixel\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\)|pixel|from) \+ 0\.5f", '(float2)$1 + 0.5f'); $code = $code.Replace("pos.xy - (SPRAY_CELL / 2 + 0.5f)", "pos.xy - 2.5f")
    $code = [regex]::Replace($code, "(?m)^(int|void|float|float2|float3|float4|bool|SprayAt|SprayLook|int2) ((CS)?Spray)", 'public $1 $2')
    $goes = if ($land) { "float4 passes; int p = SprayOf(place, out has, out passes); Passes.Put(place, passes); return p;" } else { "return SprayOf(place, out has);" }
    $makes = if ($land) { "for (int m=0;m<2;m++) for (int y=0;y<128;y++) for (int x=0;x<128;x++) CSSprayLand(new int3(x,y,m));" } else { "" }
    return "public class $class : Field {`n" + $code + @"
    float SprayDeep(float3 at, float3 normal, float sine, float away, float what, float deep) { return SprayDeep(at, normal, sine, what, deep); }
    float SprayDeep(float3 at, float3 normal, float sine, float what, float deep) { return SprayWets(at, sine, deep); }
    float SprayWets(float3 at, float sine, float deep) { deep *= Blown(at); return deep < SprayLeast * max(sine, 1f / SprayLongest) ? 0f : deep; }
    float SprayOpen(float3 at, float3 normal, float what) { return 1f; }
    public $class() { SprayTiles.Flag = $(if ($land) { "int.MinValue" } else { "0" }); }
    protected override int From(int2 place, out float has) { $goes }
    protected override void Land() { $makes }
    protected override void Near(int3 g, int3 w) { CSSprayNear(g, w); }
    protected override void Light(int3 g, int3 w) { CSSprayLight(g, w); }
    protected override float4 Pixel(float4 pos) { return PSSpray(pos); }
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
    public int4 GatherRed(int s, float2 uv) { int x = (int)Math.Floor(uv.x * W - .5f + .001f), y = (int)Math.Floor(uv.y * H - .5f + .001f); object a = At(x, y + 1), b = At(x + 1, y + 1), c = At(x + 1, y), d = At(x, y); return new int4((int)a, (int)b, (int)c, (int)d); }
    public T At(int x, int y) { return D[Math.Min(Math.Max(x, 0), W - 1) + Math.Min(Math.Max(y, 0), H - 1) * W]; }
    public Func<T, T, float, T> Mixed; public T SampleLevel(int s, float2 uv, float l) { float x = uv.x * W - .5f, y = uv.y * H - .5f; int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y); return Mixed(Mixed(At(ix, iy), At(ix + 1, iy), x - ix), Mixed(At(ix, iy + 1), At(ix + 1, iy + 1), x - ix), y - iy); }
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
    protected Pic<int> SprayFrom, SprayFromOut; protected Pic<float4> SprayPasses, Passes; protected Pic<float> SprayHidesOut; protected Pic<float3> SprayGivesOut; protected Pic<float3> SprayGives { get { return SprayGivesOut; } } protected Pic<float> SprayHides { get { return SprayHidesOut; } } protected Buf SprayTiles = new Buf();
    protected float3 DropInView(float3 v) { return new float3(dot(v, right.xyz), dot(v, up.xyz), -dot(v, back.xyz)); }
    protected float3 SprayLit(float3 at, float3 dir) { return 1f; }
    protected float DropLeft(float3 dir, float2 uv, float away, float rains) { return Air > 0f ? (float)Math.Exp(-away / Air) : 1f; } public float Air;
    // The gusts of the plugin (Gusts.hlsli, its two larger sizes), on the level; and what they leave of the haze: by the rain that falls there, and by the haze's own share.
    public float Gusty, RainRipple = .2995f, HazeGusts = 1.378f, NeedsRain = .25f, GustX, GustZ, Rains = 1f;
    static float GustHash(int x, int y, uint p) { uint a = (uint)x & (p - 1), c = (uint)y & (p - 1), h = unchecked(a * 374761393u + c * 2246822519u); h = unchecked((h ^ (h >> 13)) * 1274126177u); return ((h ^ (h >> 16)) & 0xFFFF) / 65535f; }
    static float GustNoise(double x, double y, uint p) { int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y); float fx = (float)(x - ix), fy = (float)(y - iy); fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); return lerp(lerp(GustHash(ix, iy, p), GustHash(ix + 1, iy, p), fx), lerp(GustHash(ix, iy + 1, p), GustHash(ix + 1, iy + 1, p), fx), fy); }
    protected float Blown(float3 at) { if (Gusty <= 0f) return 1f; double x = at.x + _eye.x + GustX, z = at.z + _eye.z + GustZ; float g = clamp((.6f * GustNoise(x / 128, z / 128, 32) + .4f * GustNoise(x / 32, z / 32, 128) - .5f) * 3f, -1f, 1f);
        float o = saturate((Math.Min(Rains * Math.Max(1f + Gusty * RainRipple * 1.6f * g, 0f), 1f) - .12f) / .88f); return (float)Math.Pow(o, 2.25 * NeedsRain) * Math.Max(1f + .75f * Gusty * HazeGusts * g, .1f * clamp(2f - HazeGusts, 0f, 1f)); }
    protected float DropFallen(float3 p) { return 1f; }
    protected bool BadWeatherPixel(float4 v) { return false; }
    protected float4 fallsSide = new float4(1f, 0f, 0f, 0f), fallsNorth = new float4(0f, 0f, 1f, 0f);
    protected abstract int From(int2 place, out float has); protected abstract void Land(); protected abstract void Near(int3 g, int3 w); protected abstract void Light(int3 g, int3 w); protected abstract float4 Pixel(float4 pos);

    public int Wide = 1440, Tall = 816; public float Grass = 0.5f; public float Hill = 1f; public bool Smoothed;
    protected float3 _eye; float[] _depth; float[] _lies;
    // Gentle ground, metres. (x east, y up, z north.)
    // `Brow`: a rise of so many metres before the camera, its brow 62 metres north, and down again behind it.
    public float Brow; float Rises(float z) { float a = Math.Min(Math.Max((z - 8f) / 54f, 0f), 1f), b = Math.Max(z - 62f, 0f); return Brow * (a * a * (3f - 2f * a)) - Math.Min(b * b * .004f, .08f * b) * Math.Sign(Brow); }
    public float Ground(float x, float z) { return Rises(z) + Hill * (1.1f * (float)Math.Sin(x / 37.0 + 0.4) * (float)Math.Cos(z / 45.0) + 0.35f * (float)Math.Sin(x / 11.0 + z / 17.0) + 0.05f * (float)Math.Sin(x / 2.3) * (float)Math.Sin(z / 1.9)); }
    static float Dice(int a, int b) { uint h = unchecked((uint)(a * 374761393 + b * 668265263)); h = unchecked((h ^ h >> 13) * 1274126177u); return ((h ^ h >> 16) & 0xFFFF) / 65535f; }
    float Blade(float x, float z) { return Grass * (0.35f + 0.65f * Dice((int)Math.Floor(x / 1.7f), (int)Math.Floor(z / 1.7f))) * Dice((int)Math.Floor(x / 0.05f), (int)Math.Floor(z / 0.05f)); }
    // What sways: the wind goes over the field in waves, and a blade leans by the square of how high it is.
    public float Time, Sways; public float ShiftX, ShiftY; public float[] Trees = new float[0]; public bool Flowers; public Field Shares; public float Step = 1f;
    float3 Leans(float x, float y, float z, float over) { float far = Sways * over * over / Math.Max(Grass, .1f); return new float3(x - far * (float)(.6 + Math.Sin(2.1 * Time - x * .8 - z * .45) + .4 * Math.Sin(5.3 * Time + x * 2.7 + z * 3.1)), y, z - far * .5f * (float)Math.Sin(2.6 * Time - z * .9 + 1.0)); }
    static float Lumps(float x, float y, float z) { return (Dice((int)Math.Floor(x) * 7 + (int)Math.Floor(y) * 131, (int)Math.Floor(z) * 3 - (int)Math.Floor(y) * 57)); }
    void Look(int x, int y, out float near, out float what, out float shade) {
        float3 way = new float3((x + .5f + ShiftX) / Wide * 2f - 1f, -((y + .5f + ShiftY) / Tall * 2f - 1f), 1f) * new float3(lens.x, lens.y, 1f), w = right.xyz * way.x + up.xyz * way.y - back.xyz * way.z;
        near = 0f; what = 0f; shade = 1f; float t = 0.3f, was = 0.3f, tree = 900f, treeShade = 1f;
        // (In a cave: walls so far to both sides and behind, the end so far ahead, a floor at the feet and a roof overhead, all of it the planet's own ground.)
        if (Cave > 0f) { float a = Math.Abs(w.x) > 1e-6f ? Cave / Math.Abs(w.x) : 1e9f, b = w.z > 1e-6f ? CaveLong / w.z : w.z < -1e-6f ? -Cave / w.z : 1e9f, c = w.y > 1e-6f ? 1.5f / w.y : w.y < -1e-6f ? -1.7f / w.y : 1e9f; near = 1f / Math.Min(a, Math.Min(b, c)); what = 1f; return; }
        // (Each tree: where it stands, how thick, how high the crown begins and how wide that is.)
        for (int n = 0; n + 4 < Trees.Length; n += 5) { float ox = _eye.x - Trees[n], oz = _eye.z - Trees[n + 1], foot = Ground(Trees[n], Trees[n + 1]), a = w.x * w.x + w.z * w.z, b = ox * w.x + oz * w.z, c = ox * ox + oz * oz, k = b * b - a * (c - Trees[n + 2] * Trees[n + 2]);
            if (k > 0f) { float at = (-b - (float)Math.Sqrt(k)) / a, high = _eye.y + w.y * at - foot; if (at > .3f && at < tree && high > -1f && high < Trees[n + 3] + 2f) { tree = at; treeShade = .4f + .3f * Dice((int)Math.Floor((_eye.x + w.x * at) * 9f), 5); } }
            float r = Trees[n + 4], oy = _eye.y - foot - Trees[n + 3] - r; float a3 = a + w.y * w.y, b3 = b + oy * w.y, k3 = b3 * b3 - a3 * (c + oy * oy - r * r);
            if (k3 > 0f) { float from = Math.Max((-b3 - (float)Math.Sqrt(k3)) / a3, .3f), to = (-b3 + (float)Math.Sqrt(k3)) / a3; for (float at = from; at < to && at < tree; at += .05f) { float px = _eye.x + w.x * at + .06f * Sways * (float)Math.Sin(3 * Time + at), py = _eye.y + w.y * at, pz = _eye.z + w.z * at; if (Lumps(px * 7f, py * 7f, pz * 7f) > .86f && Lumps(px * 1.1f, py * 1.1f, pz * 1.1f) > .35f) { tree = at; treeShade = .5f + .6f * Lumps(px * 7f, pz * 7f, py * 7f); break; } } } }
        for (int n = 0; n < 1400 && t < tree; n++) {
            float px = _eye.x + w.x * t, py = _eye.y + w.y * t, pz = _eye.z + w.z * t, over = py - Ground(px, pz);
            if (over < Grass * 1.25f && Grass > 0f && t < 150f) { float3 q = Leans(px, py, pz, Math.Max(over, 0f));
                if (Flowers) { int fx = (int)Math.Floor(q.x / .4f), fz = (int)Math.Floor(q.z / .4f); if (Dice(fx, fz + 7000) < .12f) { float ex = q.x - (fx + .5f) * .4f, ez = q.z - (fz + .5f) * .4f, ey = over - Grass * (.8f + .35f * Dice(fz, fx)); if (ex * ex + ey * ey + ez * ez < .035f * .035f) { near = 1f / t; what = 1f / 3f; shade = 3f; return; } } }
                if (over < Blade(q.x, q.z)) { near = 1f / t; what = 1f / 3f; shade = (.35f + .9f * Math.Max(over, 0f) / Grass) * (.7f + .6f * Dice((int)Math.Floor(q.x / .05f), (int)Math.Floor(q.z / .05f) + 99)); if (over > 0f) return; } }
            if (over <= 0f) { float lo = was, hi = t; for (int k = 0; k < 16; k++) { float m = .5f * (lo + hi); if (_eye.y + w.y * m > Ground(_eye.x + w.x * m, _eye.z + w.z * m)) lo = m; else hi = m; } near = 1f / hi; what = 1f; shade = .3f; return; }
            was = t; t += over < Grass * 1.25f && t < 150f ? Step * Math.Min(0.02f + 0.001f * t, 0.1f) : Math.Max(0.02f + 0.002f * t, 0.35f * Math.Max(over - Grass * 1.25f, 0f) / Math.Max(0.35f - w.y, 0.3f)); }
        if (tree < 900f) { near = 1f / tree; what = 1f / 3f; shade = treeShade; return; }
        near = 0f; what = 0f; }
    int[] _seen; int _now; float[] _shade;
    int At(int x, int y) { int n = x + y * Wide; if (_seen[n] != _now) { float a, b, c; Look(x, y, out a, out b, out c); _depth[n] = a; _lies[n] = b; _shade[n] = c; System.Threading.Thread.MemoryBarrier(); _seen[n] = _now; } return n; }
    public float ShadeAt(int x, int y) { if (Shares != null) return Shares.ShadeAt(x, y); return _shade[At(x, y)]; }
    public float LookAt(int x, int y) { if (Shares != null) return Shares.LookAt(x, y); return _depth[At(x, y)]; }
    public float LiesAt(int x, int y) { if (Shares != null) return Shares.LiesAt(x, y); return _lies[At(x, y)]; }

    public float[] Hides, Fars, Marks; public int W, H; public float3 Dir(float x, float y) { float3 way = new float3((x * 4f + 2.5f) / Wide * 2f - 1f, -((y * 4f + 2.5f) / Tall * 2f - 1f), 1f) * new float3(lens.x, lens.y, 1f); return right.xyz * way.x + up.xyz * way.y - back.xyz * way.z; }
    public bool Place(float3 dir, out float x, out float y) { float3 v = DropInView(dir); x = y = 0f; if (v.z < .05f) return false; x = ((v.x / v.z / lens.x * .5f + .5f) * Wide - 2.5f) / 4f; y = ((.5f - .5f * v.y / v.z / lens.y) * Tall - 2.5f) / 4f; return x >= 0f && y >= 0f && x < W - 1 && y < H - 1; }

    // The camera put down, and the maps of the ground round it. `down`, `turned`: degrees.
    public float Haze = 2f, Cave = 0f, CaveLong = 5f; public float Off = -1f; public float4 Tried;
    public void Pose(float ex, float ez, float eyes, float turned, float down, float high) {
        W = Wide / 4; H = Tall / 4; double a = turned * Math.PI / 180, d = down * Math.PI / 180;
        _eye = new float3(ex, Ground(ex, ez) + eyes, ez);
        float3 f = new float3((float)(Math.Sin(a) * Math.Cos(d)), (float)-Math.Sin(d), (float)(Math.Cos(a) * Math.Cos(d))), r = new float3((float)Math.Cos(a), 0f, (float)-Math.Sin(a));
        float3 u = new float3(f.y * r.z - f.z * r.y, f.z * r.x - f.x * r.z, f.x * r.y - f.y * r.x);
        right = float4(r, 0f); up = float4(u, 0f); back = float4(-f, 0f); fallsUp = new float4(0f, 1f, 0f, 0f);
        lens = new float4((float)Math.Tan(35 * Math.PI / 180) * Wide / Tall, (float)Math.Tan(35 * Math.PI / 180), 0f, 1f);
        spraySize = new float4(Wide, Tall, W, H); sprayLook = new float4(.22f * high, .0135f * Haze * (float)Math.Pow(high, .7), 130f, 240f);
        sprayReach = new float4(5f, 4f, 11f, 34f); sprayFoot = new float4(0f, 0f, 0f, 0f); sprayMore = new float4(1f, 0f, 0f, 1f); sprayDials = new float4(1f, 1f, 0f, .1f); sprayGrades = new float4(1f, 1f, 0f, 0f);
        for (int m = 0; m < 6; m++) { if (m == 2 || m == 3) continue; float place = (m & 1) == 0 ? 1f : 4f, lean = m < 2 ? .35f : 0f; fallLies[m] = new float4(1f, place, 0f, 0f);
            int fx = (int)Math.Floor(ex / place / 8f) * 8 - 64, fz = (int)Math.Floor(ez / place / 8f) * 8 - 64; float[] high1 = new float[16384];
            for (int y = 0; y < 128; y++) for (int x = 0; x < 128; x++) { float e = (x + fx + .5f) * place, n = (y + fz + .5f) * place, h = 0f; for (int k = 0; k < 8; k++) h = Ground(e - lean * h, n); high1[x + y * 128] = h - .5f * place; }
            FallGround.D[m] = high1;
            fallMap[m * 3] = new float4(1f / place, lean / place, 0f, (ex + lean * _eye.y) / place - fx); fallMap[m * 3 + 1] = new float4(0f, 0f, 1f / place, ez / place - fz); fallMap[m * 3 + 2] = new float4(0f, 1f, 0f, _eye.y); }
        if (Shares == null) { if (_depth == null) { _depth = new float[Wide * Tall]; _lies = new float[Wide * Tall]; _shade = new float[Wide * Tall]; _seen = new int[Wide * Tall]; } _now++; }
        Depth = new Seen { F = this }; SprayLies = new SeenLies { F = this }; SprayLandOut = SprayLand;
        SprayFrom = SprayFromOut = new Pic<int>(W, H); SprayPasses = Passes = new Pic<float4>(W, H); SprayHidesOut = new Pic<float>(W, H); SprayGivesOut = new Pic<float3>(W, H); SprayHidesOut.Mixed = (p, q, t) => p + (q - p) * t; SprayGivesOut.Mixed = (p, q, t) => p + (q - p) * t; SprayTiles.Wide = (W + 7) / 8;
        lens.z = 0f; lens.w = 1f;
        Land();
    }
    // One picture.
    public void Run(float ex, float ez, float eyes, float turned, float down, float high, int threads) {
        Pose(ex, ez, eyes, turned, down, high);
        var po = new ParallelOptions { MaxDegreeOfParallelism = threads };
        Parallel.For(0, H, po, y => { for (int x = 0; x < W; x++) { float has; SprayFromOut.Put(new int2(x, y), From(new int2(x, y), out has)); } });
        // (The second pass writes two bits into what it reads, which none of its readers looks at: one after the other here.)
        int tw = (W + 7) / 8, th = (H + 7) / 8;
        for (int pass = 0; pass < 2; pass++) { int which = pass; Parallel.For(0, th, po, ty => { for (int tx = 0; tx < tw; tx++) for (int k = 0; k < 64; k++) { var g = new int3(tx + ty * tw, 0, 0); var w = new int3(k & 7, k >> 3, 0); if (which == 0) Near(g, w); else Light(g, w); } }); }
        Hides = SprayHidesOut.D; Fars = new float[W * H]; Marks = new float[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) { float n = LookAt(x * 4 + 2, y * 4 + 2); Fars[x + y * W] = n > 0f ? length(Dir(x, y)) / n : 1e6f; Marks[x + y * W] = LiesAt(x * 4 + 2, y * 4 + 2); }
    }

    // As the pictures on the card keep it: 11, 11 and 10 bits for the light, 8 for how much it hides.
    static float Short(float v, int bits) { if (!(v > 0f)) return 0f; double e = Math.Pow(2, Math.Floor(Math.Log(v, 2.0)) - bits); return (float)(Math.Floor(v / e) * e); }
    // A window of the picture, in pixels (both ways by fours), to the finished pixel: x, y, z the light of the haze, w how much it hides.
    public float4[] Window(int px, int py, int pw, int ph, int threads) {
        var po = new ParallelOptions { MaxDegreeOfParallelism = threads }; int x0 = Math.Max(px / 4 - 14, 0), x1 = Math.Min((px + pw) / 4 + 14, W), y0 = Math.Max(py / 4 - 3, 0), y1 = Math.Min((py + ph) / 4 + 54, H), tw = SprayTiles.Wide;
        Parallel.For(y0, y1, po, y => { for (int x = x0; x < x1; x++) { float has; SprayFromOut.Put(new int2(x, y), From(new int2(x, y), out has)); } });
        for (int pass = 0; pass < 2; pass++) { int which = pass, a = pass == 0 ? x0 : px / 4 - 2, b = pass == 0 ? x1 : (px + pw) / 4 + 2, c = pass == 0 ? y0 : py / 4 - 2, d = pass == 0 ? y1 : (py + ph) / 4 + 2;
            Parallel.For(Math.Max(c, 0), Math.Min(d, H), po, y => { for (int x = Math.Max(a, 0); x < Math.Min(b, W); x++) { var g = new int3(x / 8 + y / 8 * tw, 0, 0); var w = new int3(x & 7, y & 7, 0); if (which == 0) Near(g, w); else { Light(g, w); int n = x + y * W; float3 l = SprayGivesOut.D[n]; SprayGivesOut.D[n] = new float3(Short(l.x, 6), Short(l.y, 6), Short(l.z, 5)); SprayHidesOut.D[n] = (float)Math.Round(SprayHidesOut.D[n] * 255f) / 255f; } } }); }
        var into = new float4[pw * ph];
        Parallel.For(0, ph, po, y => { for (int x = 0; x < pw; x++) into[x + y * pw] = Pixel(new float4(px + x + .5f, py + y + .5f, .5f, 1f)); });
        return into; }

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

// What is measured of a film of the haze.
public class Film { public int W, H, Count; float[] _sum; List<float[]> _last = new List<float[]>(); float[] _mean; double _flicker, _raw, _level; float[] _was; double[] _step = new double[4]; long[] _steps = new long[4]; double[] _stepAvg = new double[4]; double _rough, _roughAvg; public List<float> WorstRaw = new List<float>(); public List<float> Worst = new List<float>(); long _n;
    public Film(int w, int h) { W = w; H = h; }
    public void Add(float4[] v) { var a = new float[W * H]; for (int n = 0; n < a.Length; n++) a[n] = v[n].x; Count++;
        if (_was != null) for (int n = 0; n < a.Length; n++) { float d = Math.Abs(a[n] - _was[n]); _raw += d; if (n % 7 == 0) WorstRaw.Add(d); } _was = a; _rough += Rough(a);
        Steps(a, _step, true); _last.Add(a); if (_last.Count > 8) _last.RemoveAt(0); if (_last.Count < 8) return;
        var m = new float[W * H]; foreach (var one in _last) for (int n = 0; n < m.Length; n++) m[n] += one[n] / 8f;
        Steps(m, _stepAvg, false); _roughAvg += Rough(m);
        for (int n = 0; n < m.Length; n++) _level += m[n]; _n++;
        if (_mean != null) { for (int n = 0; n < m.Length; n += 1) { float d = Math.Abs(m[n] - _mean[n]); _flicker += d; if (n % 7 == 0) Worst.Add(d); } } _mean = m; }
    // (A place of four pixels goes from its middle: the border between two is where x or y leaves 2 behind when divided by 4.)
    void Steps(float[] a, double[] into, bool count) { for (int y = 1; y < H; y++) for (int x = 1; x < W; x++) { int n = x + y * W; into[x & 3] += Math.Abs(a[n] - a[n - 1]); into[y & 3] += Math.Abs(a[n] - a[n - W]); if (count) { _steps[x & 3]++; _steps[y & 3]++; } } }
    // How uneven it is across the picture by the size of a place: how far a pixel is off the mean of those four to the left and to the right of it.
    double Rough(float[] a) { double all = 0; for (int y = 0; y < H; y++) for (int x = 4; x < W - 4; x++) { int n = x + y * W; all += Math.Abs(a[n] - .5f * (a[n - 4] + a[n + 4])); } return all / H / (W - 8); }
    // The mean of it; how much a pixel changes from frame to frame, raw and after eight frames' mean, and what 99 in 100 are under; the step at the borders and the mean of those inside, raw and after eight.
    public double[] Said() { Worst.Sort(); WorstRaw.Sort(); double p = W * (double)H; double b = _step[2] / _steps[2], c = (_step[0] / _steps[0] + _step[1] / _steps[1] + _step[3] / _steps[3]) / 3, f = Count / (double)_n, d = _stepAvg[2] / _steps[2] * f, e = (_stepAvg[0] / _steps[0] + _stepAvg[1] / _steps[1] + _stepAvg[3] / _steps[3]) / 3 * f;
        return new double[] { _level / p / _n, _raw / p / (Count - 1), _flicker / p / Math.Max(_n - 1, 1), Worst.Count > 0 ? Worst[Worst.Count * 99 / 100] : 0, b, c, d, e, WorstRaw[WorstRaw.Count * 99 / 100], _rough / Count, _roughAvg / Math.Max(_n, 1) }; }
    static byte Tone(double v) { v = Math.Max(v, 0); v = v / (v + .9) * 1.9; return (byte)Math.Min(255, 255 * Math.Pow(Math.Min(v, 1), 1 / 2.2)); }
    public static void Save(string file, int w, int h, float4[][] all, Field f, int px, int py, int enlarge) { using (var b = new System.Drawing.Bitmap(w * all.Length * enlarge, h * 2 * enlarge)) { for (int k = 0; k < all.Length; k++) for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { float4 v = all[k][x + y * w]; float s = f.ShadeAt(px + x, py + y); bool sky = f.LookAt(px + x, py + y) <= 0f, bare = f.LiesAt(px + x, py + y) > .5f;
            double r = sky ? .42 : bare ? .035 : .05 * s, g = sky ? .45 : bare ? .035 : .085 * s, l = sky ? .5 : bare ? .025 : .03 * s; if (s > 2.5f) { r = g = l = .5; } var alone = System.Drawing.Color.FromArgb(Tone(v.x * .42), Tone(v.y * .44), Tone(v.z * .47)); var over = System.Drawing.Color.FromArgb(Tone(r * (1 - v.w) + v.x * .42 * .8), Tone(g * (1 - v.w) + v.y * .44 * .8), Tone(l * (1 - v.w) + v.z * .47 * .8));
            for (int i = 0; i < enlarge; i++) for (int j = 0; j < enlarge; j++) { b.SetPixel((x + k * w) * enlarge + i, y * enlarge + j, alone); b.SetPixel((x + k * w) * enlarge + i, (y + h) * enlarge + j, over); } } b.Save(file, System.Drawing.Imaging.ImageFormat.Png); } }
}
'@
$all = "using System; using System.Collections.Generic; using System.Threading.Tasks;`n#pragma warning disable`n" + $sb.ToString() + $world + (Get-Class $Shader "Mine") + $(if ($Against) { Get-Class $Against "Theirs" })
if ($Out) { New-Item -ItemType Directory -Force $Out | Out-Null; [IO.File]::WriteAllText((Join-Path $Out "said.cs"), $all) }
Add-Type -IgnoreWarnings -ReferencedAssemblies System.Drawing -TypeDefinition $all

$script:bad = 0
# ---- in motion ------------------------------------------------------------------------------------------------------------------------------
# A window of a picture of 3840 by 2160, to the finished pixel (PSSpray), over a rise with grass that sways, flowers, trunks and crowns: the text of -Shader beside that of -Against. With the camera still, walking, and turning.
if ($Motion) {
    $o = @{ wide = 320; high = 176; px = 1500; py = 1000; frames = 30; haze = 2.0405; height = 2.2866; grass = 0.6; brow = 3; down = 3; turned = 0; fps = 60; every = 1; sways = 0.07; trees = 1; enlarge = 3; gusty = 0; gustx = 0; gustz = 0 }
    foreach ($one in $Set.Split(",")) { if ($one) { $k, $v = $one.Split("="); $o[$k] = [double]$v } }
    if ($Motion -eq "bands") {
        # How much of it there is over the rise, by how far off what is seen is.
        $edges = [single[]](8, 12, 17, 25, 32, 40, 48, 54, 58, 61, 64, 70, 90, 130)
        foreach ($which in @("Mine") + @($(if ($Against) { "Theirs" }) | ? { $_ })) {
            $f = New-Object $which; $f.Wide = 1440; $f.Tall = 816; $f.Haze = $o.haze; $f.Grass = $o.grass; $f.Brow = $o.brow; $f.Gusty = $o.gusty; $f.GustX = $o.gustx; $f.GustZ = $o.gustz; $f.Hill = 0.3; $f.Run(0, 0, 1.7, $o.turned, $o.down, $o.height, $Threads)
            Write-Output ("  {0,-6} hides, at {1} m: {2}" -f $which, ($edges -join " "), (($f.Bands($edges) | % { $_.ToString("0.00") }) -join " "))
            if ($Out) { $f.Save((Join-Path $Out "bands-$which.png")) }
        }
        exit 0
    }
    foreach ($how in $Motion.Split("+")) {
        $a = New-Object Mine; $b = if ($Against) { New-Object Theirs } else { $null }; $both = @($a) + @($b | ? { $_ })
        foreach ($f in $both) { $f.Wide = 3840; $f.Tall = 2160; $f.Haze = $o.haze; $f.Grass = $o.grass; $f.Brow = $o.brow; $f.Gusty = $o.gusty; $f.GustX = $o.gustx; $f.GustZ = $o.gustz; $f.Hill = 0.3; $f.Sways = $o.sways; $f.Air = 400; $f.Flowers = $o.trees -gt 0
            if ($o.trees -gt 0) { $f.Trees = [single[]](0.2, 27, 0.35, 2.6, 2.4, -3.2, 41, 0.4, 3, 3, 4.6, 52, 0.4, 3, 3, -9, 57, 0.5, 3, 4) } }
        if ($b) { $b.Shares = $a }
        $films = @($both | % { New-Object Film ([int]$o.wide), ([int]$o.high) })
        for ($n = 0; $n -lt $o.frames; $n++) {
            $t = $n / $o.fps; $x = 0.0; $z = 0.0; $turn = $o.turned
            if ($how -eq "walk") { $z = 1.5 * $t; $x = 0.4 * $t } elseif ($how -eq "turn") { $turn += 4.0 * $t }
            foreach ($f in $both) { $f.Time = $t
                if ($Jitter) { $f.ShiftX = @(0, -.25, .25, -.375, .125, -.125, .375, -.4375)[$n % 8]; $f.ShiftY = @(-.1667, .1667, -.3889, -.0556, .2778, -.2778, .0556, .3889)[$n % 8] } }
            foreach ($f in $both) { $f.Pose($x, $z, 1.7, $turn, $o.down, $o.height) }
            $v = @($both | % { , ($_.Window([int]$o.px, [int]$o.py, [int]$o.wide, [int]$o.high, $Threads)) })
            for ($k = 0; $k -lt $films.Count; $k++) { $films[$k].Add($v[$k]) }
            if ($Out -and $n % $o.every -eq 0) { $order = if ($v.Count -gt 1) { [float4[][]]@($v[1], $v[0]) } else { [float4[][]]@(, $v[0]) }; [Film]::Save((Join-Path $Out ("$how-{0:00}.png" -f [int]($n / $o.every))), [int]$o.wide, [int]$o.high, $order, $a, [int]$o.px, [int]$o.py, [int]$o.enlarge) }
        }
        for ($k = 0; $k -lt $films.Count; $k++) { $r = $films[$k].Said(); $p = { param($q) ($q * 100).ToString("0.000", [Globalization.CultureInfo]::InvariantCulture) }
            Write-Output ("{0,-5} {1,-6}: haze {2} % on the mean. A pixel changes from frame to frame by {3} (99 in 100 by less than {4}), after eight frames' mean by {5} ({6}). Uneven by the size of a place {7}, after eight {8}. The step from pixel to pixel at the borders of places {9} times that inside them, after eight {10}" -f $how, $(if ($k) { "theirs" } else { "mine" }), (& $p $r[0]), (& $p $r[1]), (& $p $r[8]), (& $p $r[2]), (& $p $r[3]), (& $p $r[9]), (& $p $r[10]), ($r[4] / [Math]::Max($r[5], 1e-9)).ToString("0.00"), ($r[6] / [Math]::Max($r[7], 1e-9)).ToString("0.00")) }
    }
    exit 0
}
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
# In a cave under the hill, so many metres of it over the eye, the end wall so far ahead.
foreach ($under in 6, 10, 20) {
    $worst = 0.0; $where = ""
    foreach ($long in 5, 15, 30) { foreach ($rise in 0, 25, 45) {
        $m = New-Object Mine; $m.Wide = 640; $m.Tall = 360; $m.Haze = 2.0405; $m.Cave = 3; $m.CaveLong = $long; $m.Run(3, 5, (-$under), -10, (-$rise), 2.2866, $Threads)
        $most = ($m.Hides | Measure-Object -Maximum).Maximum
        if ($most -ge $worst) { $worst = $most; $where = "the wall $long m ahead, looking $rise up" }
    } }
    Say ($worst -lt 0.004) ("in a cave $under m under the hill: the haze hides at the most $(& $f3 $worst) ($where)")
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
