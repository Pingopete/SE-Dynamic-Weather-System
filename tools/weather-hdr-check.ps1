# Inject bad values into production HDR shader fragments on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
# An old build can serve as a positive control with -ExpectFailure.
param(
    [switch]$ExpectFailure,
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference='Stop'
$libs = @('SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','SharpDX.D3DCompiler','VRage.Math') | ForEach-Object {
    $dll=Join-Path $GameBin "$_.dll"
    [Reflection.Assembly]::LoadFrom($dll) | Out-Null
    $dll
}
Add-Type -ReferencedAssemblies ($libs + [Reflection.Assembly]::Load("System.IO, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a").Location + [Reflection.Assembly]::Load("System.Runtime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a").Location) -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
public static class WeatherHdrCheck {
    public static void Resolve(string bin) {
        AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
            string name = new AssemblyName(e.Name).Name;
            string file = Path.Combine(bin, name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
    }
    static string Part(string source, string signature, string end="}") {
        string found=Regex.Match(source,@"(?ms)^"+Regex.Escape(signature)+@".*?^"+Regex.Escape(end)).Value;
        if(found.Length==0)throw new Exception("Missing "+signature);
        return found+"\n";
    }
    public static int Run(string path) {
        Assembly a=Assembly.Load(File.ReadAllBytes(path));
        var flags=BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        string sky=(string)a.GetType("WeatherSurfaces.Sky",true).GetProperty("NewText",flags).GetValue(null,null);
        string rain=(string)a.GetType("WeatherSurfaces.RainDrops",true).GetMethod("TextOf",flags).Invoke(null,new object[]{sky});
        string visor=(string)a.GetType("WeatherSurfaces.Visor",true).GetField("ShaderSource",flags).GetRawConstantValue();
        // Hold the drop at its centre in open air. clip is a PS-only operation.
        string drop=Regex.Replace(Part(rain,"float4 PSDrop("),@"clip\([^\n]+;", "");
        string finite=sky.Contains("bool BadWeatherPixel(") ? Part(sky,"bool BadWeatherPixel(") : "";
        string glass=visor.Contains("float3 VisorFinite(")
            ? Part(visor,"float3 VisorFinite(")+Part(visor,"float4 VisorOutput(")
            : "float4 VisorOutput(float3 v,float3 original){return float4(v,1);}\n";
        // Test the actual flake, near extinction and glare functions against
        // deterministic incident lighting and a shadow ending 4 m from the eye.
        bool flakes=rain.Contains("float SnowGlint(");
        bool volumes=sky.Contains("float LocalWeight(");
        bool sheet=sky.Contains("float4 HighPart(") && sky.Contains("float RainFrontWeight(");
        bool mountain=flakes && sky.Contains("Drawn SunView(");
        string near=mountain ? (string)a.GetType("WeatherSurfaces.Sky",true).GetProperty("NearText",flags).GetValue(null,null) : "";
        bool plumes=near.Contains("float SummitSun(");
        // Exercise the packed hints written by the real ray, including the old
        // build's inline expression. A foreground hit and a 4 km neighbour
        // must both start refinement at the eye, including next frame.
        string hints=mountain ? Regex.Match(near,@"r\.f = (float4\(One[^;]+);").Groups[1].Value : "";
        string extra=mountain ? @"
static float4 weatherLook=1;
static float4 planet=float4(0,-1,0,1), tuneC=1;
static const float4 sunGives=1, drifty=float4(1,10,4,200), tall=0;
static const float4 oneRule=1, tuneF=float4(0,60000,0,0), scaled=1,scaled2=1,rise=1,nearNorth=1,tuneG=4.4;
static float ridgeHigh=0, cascadeLit=1;
float TestHeight(float3 way){return ridgeHigh * step(0.016,way.z)*step(way.z,0.045);}
float ShadeAt(float3 p,int looks,bool test,float grain){return 0;}
float3 LitUnder(float3 p,float amount,float shade){return 0.05;}
float3 AirShowsTo(float3 dir,float2 uv,float t){return 1;}
float DrawAirShare(float2 uv,float3 dir,float t){return 0;}
static const float4 sunHere=1, nearAt=float4(0,0,0,600), ground=0, shift=0;
static float visibility=1;
static float edge=0.0;
static const float4 oneSize=1, oneGrid=0, oneLast=1, oneRain=1;
#define NEAR_RAYS 1
float AirDamp(float3 p){return 0.5;}
// A branch at five metres with a sky opening on its right, a solid wall further left.
struct VOut { float2 uv; };
struct Rained { float distance; };
struct DriftProfile { float at, sun, hides; };
static float4 localWeather=float4(120,1,0,1);
static float4 ridgeFlow=float4(1,0,0,0), gusty=0, herePos=0;
static float OneRainAt=-1, weatherEnd=1e9;
static const float4 dusty=0;
float WsGustNoise(float3 p,uint period){return 0.5;}
float DriftLifts(float3 p,float gain){return 1;}
float4 TestRidge(int3 loc){
    if(loc.y==38) return float4(0,30,15,30);
    if(loc.y>1) return float4(0,0,0,32768);
    if(loc.x!=63) return float4(0,0,0,0);
    return loc.y==0 ? float4(0,0,300,1) : float4(1,0,0,40);
}
static DriftProfile blowingNow;
float3 Line(float2 uv, out float stretch){stretch=1;return float3(0,0,1);}
float Solid(float3 dir,float2 uv,float stretch){return uv.x<=edge ? 5.0 : 1e9;}
float2 Meets(float3 dir,float radius){return -1;}
void DriftWalk(VOut i, float3 dir, float solid){}
Rained RainWalk(VOut i, float3 dir, float solid){Rained r; r.distance=solid;return r;}
float DepthAt(float2 uv){return uv.x > 0.5 ? 0.0 : 0.2;}
float3 Sunlight(float3 p){return float3(1,0.5,0.25);}
float VolumeSun(float3 p,bool filtered){return cascadeLit*step(4.0,p.z);}
float SunReaches(float3 p){return VolumeSun(p,false);}
"+Part(sky,"float SunCoverage(")+Part(near,"float FarOpacity(")
+Regex.Replace(Regex.Replace(Part(near,"float SunOpening(")
.Replace("SunCoverage(Depth.GatherRed(Smooth, uv), frac(pos - 0.5))","(uv.x<=edge ? 0.0 : 1.0)"),
@"float cloud = SkyOpacity[^\n]*","float cloud = 1.0-visibility;"),
        @"float rain = oneRain[^\n]*","float rain = 0;")
 +Part(sky,"float SunVisible(")+Part(sky,"Drawn SunView(")
 +(sheet ? Regex.Match(sky,@"(?m)^float HighUpTo\([^\n]+").Value+"\n"+Part(sky,"float4 HighPart(")+Part(sky,"float RainFrontWeight(") : "")
 +(volumes ? Part(sky,"float LocalWeight(")+Part(sky,"float WeatherSun(")+Part(sky,"float InteriorFill(")
    +Part(sky,"float2 PlumeInterval(")
    +(plumes ? Part(sky,"float Ridge(").Replace("Lift.SampleLevel(Round, MapPlace(rel / from0), 0.0).r","TestHeight(rel / from0)")
        .Replace("Lift.SampleLevel(Round, MapPlace(rel / r), 0.0).r","TestHeight(rel / r)")+Part(near,"float SummitSun(") : "")
    +Part(near,plumes?"float3 SummitMass(":"float2 SummitMass(").Replace("RidgePlumes.Load(","TestRidge(")
    +(plumes ? Part(near,"void SummitSnow(")+@"
float SnowLight(float3 dir){
    float4 cloud=0; float share=0,cloudAt=0;
    SummitSnow(0.5,dir,500,cloud,share,cloudAt);
    return cloud.r/max(cloud.a,1e-6);
}
" : "") : "")
 +(near.Contains("float OnePackedDistance(") ? Part(near,"float OnePackedDistance(") : "")+@"
float FirstHint(float OneFaceAt, float OneNearFrom) {
    float OneNearBy=1,off=0; bool lots=true;
    float4 h="+hints+@";
    return max(h.r,h.b);
}
"
 +Part(sky,"Rained RainOnly(").Replace("Depth.SampleLevel(Exact, saturate(uv + off * footprint), 0)","DepthAt(saturate(uv + off * footprint))")
 +(sky.Contains("Rained RainOnly(VOut i)") ? "float EndAt(VOut i) { RainOnly(i); return weatherEnd; }" :
    "float EndAt(VOut i) { return RainOnly(i,0.0).distance; }")
+Part(Regex.Replace(near,@"float OneUpTo\([^\n]*;",""),"float OneUpTo(")+Part(sky,"float DriftFlakes(")+Part(sky,"float RainWith(")
 +Part(sky,"float RainFull(")+Part(sky,"void DriftGather(")+Part(sky,"float3 WindColours(")
 +Part(rain,"float SnowGlint(")+@"
float RainReach(){return 100;}
static const float4 falls=0, rooms=0;
static float4 fixture;
"
 +Regex.Match(rain,@"(?ms)^float DropsFor\(float there\)\s*\{.*?^\}").Value+"\n"
 +Regex.Replace(Part(rain,"float DropRain("),@"RainMap\.SampleLevel\([^\n]*\);","fixture;")+@"
float CountAt(float factor,float amount) {
    fixture=float4(amount,1,0,1);
    snowLook.z=factor;
    float share,count;
    DropRain(0,share,count);
    return count;
}
void WeatherProbe(uint x) {
    float3 dir=float3(0,0,1);
    float2 phase=float2(-0.325,1.57079633);
    float4 bank=float4(0,1,0,1);
    Output[uint2(x,8)]=float4(SnowGlint(dir,1,0,0,phase,2),SnowGlint(dir,1,1,0,phase,2),
        SnowGlint(-dir,1,1,0,phase,2),SnowGlint(dir,0,1,0,phase,2));
    if(x>0) {
        weatherLook.z=x==1 ? 0.0 : (x==2 ? 1.0 : (x==3 ? 2.0 : 12.0));
        float gathers=SnowGlint(dir,1,1,0,phase,2);
        float3 beam=1, light=0;
        "+Regex.Match(rain,@"light \+= beam \* \(gathers [^;]+;").Value+@"
        float before=light.x;
        "+Regex.Match(rain,@"if \(weatherLook\.z > 2\.0\)\s+light \+= beam [^;]+;").Value+@"
        Output[uint2(x,8)]=float4(before,light.x,gathers,SnowGlint(dir,1,0,0,phase,2));
        weatherLook.z=1;
    }
    Output[uint2(x,9)]=float4(RainWith(bank,0),RainWith(bank,16),RainFull(bank),RainWith(0,0));
    float visible=1, mass=0, middle=0, first=-1;
    float3 light=0;
    DriftGather(2,log(2.0),200,visible,mass,middle,first,dir,light);
    DriftGather(6,log(2.0),200,visible,mass,middle,first,dir,light);
    Output[uint2(x,10)]=float4(mass,light.x,visible,first);
    "+(volumes ? @"
    if(x==1) Output[uint2(x,10)]=float4(WeatherSun(1*dir,1,dir,2),WeatherSun(4*dir,4,dir,2),WeatherSun(8*dir,8,dir,2),LocalWeight(120));
    float enclosed=InteriorFill(dir,1,50,1,10,0);
    if(x==2) Output[uint2(x,10)]=float4(InteriorFill(dir,1,0,1,10,0),enclosed<0.6,InteriorFill(dir,1,50,1,10,1)>enclosed,InteriorFill(dir,120,50,1,10,0));
    if(x==3) Output[uint2(x,10)]=float4(PlumeInterval(-6*dir,dir,6),SummitMass(0.5,dir,10).x,SummitMass(0.5,dir,500).x>0.01);
    if(x==4) {
        float2 hidden=SummitMass(0.5,dir,200).xy,shown=SummitMass(0.5,dir,500).xy;
        Output[uint2(x,10)]=float4(hidden.x,shown.x>0.01,shown.y>0,hidden.y);
    }
    " : "")+(sheet ? @"
    // Cross cloud base in front of a far cloud and behind a near one.
    if(x==5) Output[uint2(x,10)]=float4(RainFrontWeight(1500,6500,-5,false),RainFrontWeight(1500,6500,5,false),
        RainFrontWeight(6500,1500,5,false),RainFrontWeight(6500,1500,-5,false));
    float4 low=float4(1,2000,1000,0.25), high=float4(1,3000,1000,0.25);
    // Horizontal line entering a sloping sheet, and the reverse walk.
    if(x==6) Output[uint2(x,10)]=HighPart(high,low,2500,2500);
    if(x==7) Output[uint2(x,10)]=float4(HighPart(low,high,2500,2500).x, HighPart(low,low,2500,2500).x,
        RainFrontWeight(1500,1501,0,false),RainFrontWeight(1500,1499,0,true));
    " : "")+@"
    edge=1;
    float blocked=SunView(0,dir,30,1,1).light.x;
    edge=0.5;
    float opening=SunVisible(dir);
    float4 boundary=float4(0,1,1,0);
    Output[uint2(x,17)]=float4(SunCoverage(boundary,float2(0.25,0.5)), SunCoverage(boundary,float2(0.75,0.5)),
        FarOpacity(0.5,float4(0.5,0.6,0.1,0),1), FarOpacity(0.5,float4(0,0,0,0),0));
    edge=0;
    visibility=0;
    float covered=SunView(0,dir,1e9,0,1).light.x;
    visibility=1;
    float3 direct=SunView(0,dir,1e9,1,1).light.rgb;
    visibility=0.25;
    Output[uint2(x,11)]=float4(blocked,covered,SunView(0,dir,1e9,0.25,1).light.x/direct.x,
        direct.x>50 && direct.x>direct.y && direct.y>direct.z ? 1:0);
    float halfCount=CountAt(0.5,0), standard=CountAt(1,0), twice=CountAt(2,0), off=CountAt(0,0.005);
    Output[uint2(x,16)]=float4(halfCount, standard, twice, off-DropsFor(0.5));
    edge=0.5;
    VOut i; i.uv=float2(0.46,0.5);
    float branchZ=EndAt(i);
i.uv.x=0.54;
float gap=EndAt(i);
    i.uv.x=0.2;
    Output[uint2(x,13)]=float4(gap>1e8,branchZ,EndAt(i),RainWith(bank,-8));
    float f=OneUpTo(1,6,0.65,5);
    Output[uint2(x,14)]=float4(OneUpTo(10,20,0.65,5),OneUpTo(10,20,0.65,gap), f>0 && f<1,opening>0.35 && opening<0.65);
    Output[uint2(x,12)]=float4(WindColours(4),WindColours(30).x);
    float distant=FirstHint(4000,-1);
    float faceHint=max(distant,FirstHint(0,-1)), past=max(distant,FirstHint(-1,0));
    Output[uint2(x,18)]=float4(max(970.0/faceHint-10.0,0),max(900.0/past-20.0,0),distant,FirstHint(-1,-1));
"+(plumes ? @"
    float3 m=SummitMass(0.5,dir,500);
    ridgeFlow.y=0.52;
    float3 old=SummitMass(0.5,dir,500);
    ridgeFlow.y=0;
    planet=float4(0,-60500,0,1);
    float sunlit=SnowLight(dir);
    ridgeHigh=1800;
    float behindHill=SnowLight(dir);
    ridgeHigh=0;
    cascadeLit=0;
    float mapped=SnowLight(dir);
    tuneC.w=0;
    Output[uint2(x,19)]=float4(sunlit,behindHill,mapped,SnowLight(dir));
    planet=float4(0,0,60300,1);
    Output[uint2(x,20)]=float4(abs(m.y/m.x-300)<0.01,abs(old.y/old.x-307.8)<0.01,SnowLight(dir),SummitSun(300*dir));
" : "")+@"
}" : "void WeatherProbe(uint x){}";
        string hlsl=@"Texture2D<float4> BehindRain : register(t5);
SamplerState Smooth : register(s3);
RWTexture2D<float4> Output : register(u0);
static const float4 roomsLit=0, falls4=0;
static const float4 sun=float4(0,0,1,0), lens=float4(1,1,0,1);
static const float4 right=float4(1,0,0,0), up=float4(0,1,0,0), back=float4(0,0,-1,0);
static const float4 dropSway=float4(0,0,0.125,0.125);
float DropSolid(float2 uv){return 5;}
static const uint4 dropMost=0;
static float4 snowLook=1;
"+Part(sky,"struct Drawn","};")+finite+Part(sky,"Drawn Lay(")+extra+Part(rain,"struct DropSeen","};")+drop+glass+@"
[numthreads(1,1,1)]
void CS(uint3 id : SV_DispatchThreadID) {
    WeatherProbe(id.x);
    float x=BehindRain.Load(int3(id.x,0,0)).r;
    float3 scene=float3(2,4,8);
    float3 add=float3(x,2,4);
    Drawn d=Lay(add,0.5,1.0);
    Output[uint2(id.x,0)]=float4(d.light.rgb+scene*d.shows.rgb,d.shows.a);
    d=Lay(0.0,x,1.0);
    Output[uint2(id.x,1)]=float4(d.light.rgb+scene*d.shows.rgb,d.shows.a);
    d=Lay(0.0,0.5,float3(1,x,1));
    Output[uint2(id.x,2)]=float4(d.light.rgb+scene*d.shows.rgb,d.shows.a);
    DropSeen i=(DropSeen)0;
    i.pos.xy=4.5;
    i.on.z=2;
    i.more=float4(1,0.5,0,0);
    i.light=float4(add,0);
    Output[uint2(id.x,3)]=PSDrop(i);
    i.more.w=1;
    i.bends=float4(2,2,2,1.5);
    // Dark flakes must be allowed to silhouette against bright snow.
    // Also exercise the refracted sample for a glint on the last case.
    if(id.x==7)i.light.w=1;
    Output[uint2(id.x,4)]=PSDrop(i);
    snowLook.w=2;
    Output[uint2(id.x,15)]=PSDrop(i);
    Output[uint2(id.x,5)]=VisorOutput(add,scene);
    i.more.w=0;
    i.light=float4(30000,30000,30000,0);
    i.more.y=0.25;
    Output[uint2(id.x,6)]=PSDrop(i);
    i.more.y=x;
    Output[uint2(id.x,7)]=PSDrop(i);
}";
        const int N=8;
        var input = new float[N*N*4];
        float[] values={float.NaN,float.PositiveInfinity,float.NegativeInfinity,70000,4,0.5f,0.125f,1};
        for(int i=0;i<N;i++) input[i*4]=values[i];
        for(int k=0;k<3;k++) input[4*(4*N+4)+k]=1000;
        var desc = new Texture2DDescription {
            Width=8, Height=8, MipLevels=1, ArraySize=1, Format=Format.R32G32B32A32_Float,
            SampleDescription=new SampleDescription(1,0), Usage=ResourceUsage.Default,
            BindFlags=BindFlags.ShaderResource
        };
        int rows=21;
        var target=desc;target.Width=N;target.Height=rows;target.BindFlags=BindFlags.UnorderedAccess;
        var stage=target;stage.Usage=ResourceUsage.Staging;stage.BindFlags=BindFlags.None;stage.CpuAccessFlags=CpuAccessFlags.Read;
        var pixels=new float[N*rows*4];
        using(var d=new Device(Environment.GetEnvironmentVariable("WS_CHECK_CARD")=="1" ? SharpDX.Direct3D.DriverType.Hardware : SharpDX.Direct3D.DriverType.Warp,DeviceCreationFlags.None))
        using(var c=d.ImmediateContext)
        using(var bytecode=ShaderBytecode.Compile(hlsl,"CS","cs_5_0"))
        using(var shader=new ComputeShader(d,bytecode.Bytecode))
        using(var was=new Texture2D(d,desc))
        using(var srv=new ShaderResourceView(d,was))
        using(var output=new Texture2D(d,target))
        using(var uav=new UnorderedAccessView(d,output))
        using(var staging=new Texture2D(d,stage))
        using(var sampler=new SamplerState(d,new SamplerStateDescription {
            Filter=Filter.MinMagMipLinear, AddressU=TextureAddressMode.Clamp,
            AddressV=TextureAddressMode.Clamp, AddressW=TextureAddressMode.Clamp,
            ComparisonFunction=Comparison.Never, MaximumLod=float.MaxValue
        })) {
            c.UpdateSubresource(input,was,0,128,0);
            c.ComputeShader.Set(shader);
            c.ComputeShader.SetShaderResource(5,srv);c.ComputeShader.SetSampler(3,sampler);
            c.ComputeShader.SetUnorderedAccessView(0,uav);c.Dispatch(N,1,1);
            c.ClearState();c.CopyResource(output,staging);
            var map=c.MapSubresource(staging,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
            try {for(int j=0;j<rows;j++)Marshal.Copy(IntPtr.Add(map.DataPointer,j*map.RowPitch),pixels,j*N*4,N*4);}
            finally {c.UnmapSubresource(staging,0);}
        }
        int bad=0;
        for(int j=0;j<pixels.Length;j++) {
            float v=pixels[j];
            if(float.IsNaN(v)||float.IsInfinity(v)||Math.Abs(v)>60000){ if(bad==0)Console.WriteLine("First failure at row "+(j/32)+", case "+(j/4%8)+", channel "+(j%4)+", value "+v); bad++; }
        }
        Console.WriteLine("Invalid or out-of-range output channels: "+bad);
        if(bad>0)return bad;
        for(int row=0;row<3;row++)
            for(int i=0;i<4;i++)Check(pixels,row,i,2,4,8,1);
        Check(pixels,0,4,5,4,8,0.5f);
        Check(pixels,1,5,1,2,4,0.5f);
        Check(pixels,2,5,1,1,4,0.5f);
        for(int i=0;i<3;i++){
            Check(pixels,3,i,0,0,0,0);
            Check(pixels,5,i,2,2,4,1);
            Check(pixels,7,i,0,0,0,0);
        }
        Check(pixels,3,4,2,1,2,0.5f);
        if(mountain) {
            Check(pixels,8,0,0,2.4f,0.3f,0);
            if(rain.Contains("if (weatherLook.z > 2.0)")) {
                Check(pixels,8,1,0,0,0,0);
                Check(pixels,8,2,6.72f,6.72f,2.4f,0);
                Check(pixels,8,3,13.44f,13.44f,4.8f,0);
                Check(pixels,8,4,13.44f,80.64f,4.8f,0);
                Console.WriteLine("Passed 0x, 1x, 2x and 12x glints, capped silhouette input and zero glints in shadow.");
            }
            Check(pixels,9,0,0.01f,0,0.01f,0);
            Check(pixels,10,0,0.75f,0.25f,0.25f,2);
            if(volumes) {
                Check(pixels,10,1,0,0.75f,1,0);
                Check(pixels,10,2,1,1,1,1);
                Check(pixels,10,3,5,6,0,1);
                Check(pixels,10,4,0,1,1,0);
                Check(pixels,18,0,0,0,0.25f,0);
                Console.WriteLine("Camera-edge refinement starts at zero for both cloud faces and near intervals, with a distant neighbour.");
                if(plumes) {
                    Check(pixels,19,0,1.1f,0.1f,0.1f,1.1f);
                    Check(pixels,20,0,1,1,0.1f,0);
                    Console.WriteLine("Ridge plumes retain ambient in hill, cascade and planet shadow. Passed centred and +26% heights.");
                }
                if(sheet) {
                    Check(pixels,10,5,1,1,0,0);
                    Check(pixels,10,6,0.375f,0.75f,0.5f,0.09375f);
                    Check(pixels,10,7,0.375f,1,0.5f,1);
                    Console.WriteLine("Passed rain order across cloud base, near powder and level rays through a sloping anvil.");
                }
                Console.WriteLine("Passed local shadow edge, cloud depth and light, clipped ridge 63, visible and occluded chord.");
            }
            float partial=pixels[11*N*4+2];
            if(partial<0.19f || partial>0.25f) throw new Exception("wrong partial sun attenuation "+partial);
            Check(pixels,11,0,0,0,partial,1);
            Check(pixels,13,0,1,5,5,0);
            Check(pixels,14,0,0,1,1,1);
            Check(pixels,15,4,4,2,4,0.5f);
            Check(pixels,16,0,0.5f,1,2,0);
        Check(pixels,17,0,0.75f,0.25f,0.2f,0);
        Console.WriteLine("Passed subpixel sun coverage and far cloud overlap checks.");
            Console.WriteLine("Passed 0.5x, 1x and 2x powder counts and preserved falling snow with powder off.");
            Console.WriteLine("Passed thin branch, gap, wall, front mist, cliff floor and independent flake brightness checks.");
            Check(pixels,12,0,0,0.76f,1,1);
            Console.WriteLine("Passed backlighting, shadow, dry drift, glare occlusion, warm tint and wind colour checks.");
            Check(pixels,4,4,2,1,2,0.5f);
            Check(pixels,4,7,0.5f,1,2,0.5f);
        } else if (flakes) Check(pixels,4,4,2,1,2,0.5f);
        else Check(pixels,4,4,501,501,501,0.5f);
        Check(pixels,5,3,60000,2,4,1);
        Check(pixels,5,4,4,2,4,1);
        Check(pixels,6,4,7500,7500,7500,0.25f);
        return bad;
    }
    static void Check(float[] pixels, int row,int i,params float[] expected){
        for(int j=0;j<4;j++){
            float v=pixels[(row*8+i)*4+j];
            if(float.IsNaN(v) || Math.Abs(v-expected[j])>0.0001f)
                throw new Exception("row "+row+" case "+i+" channel "+j+": expected "+expected[j]+", received "+v);
        }
    }
}
'@
[WeatherHdrCheck]::Resolve($GameBin)
$count=[WeatherHdrCheck]::Run((Resolve-Path -LiteralPath $PluginDll).Path)
if ($ExpectFailure -and $count -gt 0) {Write-Output 'Positive control reproduced invalid output.'; return}
if ($ExpectFailure -or $count -ne 0) {throw "Unexpected bad channel count of $count"}
Write-Output 'HDR check passed for the sky blend, drops, flake contrast and visor.'
