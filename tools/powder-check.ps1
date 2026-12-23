# Compare variation between depth jitter phases for the same synthetic
# snow bank. Run each DLL in a separate process, with -Baseline for an old build.
# Drawn on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
param(
    [switch]$Baseline,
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
public static class PowderCheck {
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
    public static double Run(string path) {
        Assembly a=Assembly.Load(File.ReadAllBytes(path));
        var flags=BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        string sky=(string)a.GetType("WeatherSurfaces.Sky",true).GetProperty("NewText",flags).GetValue(null,null);
        bool grows=sky.Contains("float DriftDepth(");
        string down=sky.Contains("float age, out float down)") ? ",under" : "";      // (newer builds hand back how far down the plume reaches as well)
bool night=sky.Contains("float RecAmbient(");
        string flakes=(string)a.GetType("WeatherSurfaces.RainDrops",true).GetMethod("TextOf",flags).Invoke(null,new object[]{sky});
        bool ridges=flakes.Contains("float FlakeSun(");
        string shadowSource=ridges?@"
static const float4 tuneF=float4(0,60000,0,0);
static float4 sun;
float Ridge(float3 p,int looks){return p.x>0 ? 1.0:0.0;}
float ShadeAt(float3 p,int looks,bool whole,float shift){return p.z>0 && whole && looks==10 ? 8.0:0.0;}
"+Regex.Match(sky,@"float CloudBeam\(float thick\) \{[^}]+\}").Value+"\n"+
        Part(flakes,"float FlakeSun(")+Part(flakes,"float FlakeVisibility("):"";
string nightSource=night?@"
static const float3 RecSeen=float3(0.2126,0.7152,0.0722);
static const float4 snowLook=1;
static float4 recStar;
static const float4 recMoonAt[1]={float4(0,1,0,0.01)};
static const float4 recMoonLit[1]={float4(0.001,0.002,0.004,1)};
float3 RecMoonThrough(float altitude,float high){return 1.0;}
float3 RecRead(float2 at,int slot){return at.x*float3(0.5,0.8,1.5);}
"+Part(sky,"float RecAmbient(")+Part(sky,"float3 SnowDiffuse("):"";
        string hlsl=@"
RWTexture2D<float4> Output:register(u0);
struct VOut {float4 pos;};
struct DriftProfile {float at,sun,hides,grain;};
static DriftProfile blowingNow;
static const float4 drifty=float4(1,10,4,570), nearAt=float4(0,0,0,600);
static const float4 planet=float4(0,-60000,0,1), localWeather=float4(120,1,0,0), tuneC=1, tuneD=0;
static float4 tuneB=0;
static float phase, distanceToBank;
float OverLayer(float3 q,bool allow,out float loose,out float gain) {
    // Horizontal line across a thin bank on a smooth convex crest.
    loose=1; gain=0;
    float x=(q.z-distanceToBank)/16.0;
    return 1.0+10.0*x*x;
}
float OverLayer(float3 q,bool allow,out float loose,out float gain,out float age){
    age=0; return OverLayer(q,allow,loose,gain);
}
// A nearby blocker ends at u=0.5, the second cascade is open sky.
static const float4x4 unit=float4x4(1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1);
static const float4x4 CascadeMatrix[2]={unit,unit};
static const int CascadeCount=2;
static uint ValidCascades=3;
Texture2DArray<float> Maps : register(t8);
SamplerState Exact : register(s1);
"+Part(sky,"float VolumeSun(")+@"
float Drift(float3 p,float over,float loose,float gain){return exp(-3.2*over/15.5);}
float Drift(float3 p,float over,float loose,float gain,float age){return Drift(p,over,loose,gain);}
"+(grows?Part(sky,"float DriftDepth("):"")+(sky.Contains("float LocalWeight(")?Part(sky,"float LocalWeight("):"")
+Part(sky,"void DriftGather(")+Regex.Replace(Part(sky,"void DriftWalk("),@"Blue\.Load\(.*?\)\) \+ tuneD.y","phase + tuneD.y")+@"
" + nightSource + shadowSource + @"
[numthreads(8,8,1)]
void CS(uint3 id:SV_DispatchThreadID) {
    phase=(id.x+0.5)/128.0;
    distanceToBank=350.0+150.0*(id.y/63.0);
    VOut i=(VOut)0;
    blowingNow=(DriftProfile)0;
    DriftWalk(i,float3(0,0,1),1e9);
    float3 p=float3(0.375+0.25*phase,0.5,0.5);
    float filtered=VolumeSun(p,true);
    ValidCascades=2;
    Output[id.xy]=float4(blowingNow.hides,blowingNow.sun,filtered,VolumeSun(p,true));
"+(ridges?@"
    sun=float4(0,1,0,0);
    float open=FlakeSun(float3(0,0,0));
    float blocked=FlakeSun(float3(1,0,0));
    float overcast=FlakeSun(float3(0,0,1));
    sun.y=-1;
    if(open!=1 || blocked!=0 || abs(overcast-exp(-0.53*8.0))>0.0001 || FlakeSun(0)!=0) Output[id.xy]=-1;
    float interpolated=FlakeVisibility(float3(0,0.5,1),(phase-0.5)*120,100);
    if(abs(interpolated-phase)>0.0001) Output[id.xy]=-1;
" : "")+(night?@"
    // Starlight alone, moonlight alone, full daylight and a mixed transition.
    uint mode=id.y%4;
    recStar=mode==0 || mode==3 ? float4(0.00055,0.0009,0.0019,1) : float4(0,0,0,mode==1?2:1);
    float3 skyLight,bounce,brilliance;
    float sunlight=mode==2?1:(mode==3?0.001:0);
    float day=RecAmbient(float3(0,1,0),float2(sunlight,0),skyLight,bounce,brilliance);
    float3 ambient=skyLight+bounce;
    float3 powder=SnowDiffuse(ambient,1.0,day);
    if(mode<2 && (day>0.0001 || any(abs(powder-ambient)>1e-7) || powder.b<3*powder.r || powder.r<0.0005)) Output[id.xy]=-1;
    if(mode==2 && (abs(day-1)>1e-5 || powder.b>=ambient.b)) Output[id.xy]=-1;
    if(mode==3 && !(day>0 && day<1)) Output[id.xy]=-1;
" : "")+(grows?@"
    float age=id.x/127.0, remaining=exp(-3.0*age), under;
    float steady=DriftDepth(1,remaining,age"+down+@");
    tuneB.z=0.01;
    float slight=DriftDepth(1,remaining,age"+down+@");
    tuneB.z=0.2;
    float thick=DriftDepth(1,remaining,age"+down+@");
    tuneB.z=3.0;
float maximum=DriftDepth(1,remaining,age"+down+@");
if(!(abs(maximum-15.5*(1+3.0*age))<0.001 && abs(thick-15.5*(1+0.2*age))<0.001 && abs(steady-15.5)<0.001 && abs(slight-15.5*(1+0.01*age))<0.001))
        Output[id.xy]=-1;
" : "")+@"
}";
        // Constant direct light folds nested conditions together in FXC.
        hlsl=hlsl.Replace("[branch]","");
        const int N=128,rows=64;
        var desc = new Texture2DDescription {
            Width=8, Height=8, MipLevels=1, ArraySize=1, Format=Format.R32G32B32A32_Float,
            SampleDescription=new SampleDescription(1,0), Usage=ResourceUsage.Default,
            BindFlags=BindFlags.ShaderResource
        };
        var target=desc;target.Width=N;target.Height=rows;target.BindFlags=BindFlags.UnorderedAccess;
        desc.Format=Format.R32_Float; desc.ArraySize=2;
        var stage=target;stage.Usage=ResourceUsage.Staging;stage.BindFlags=BindFlags.None;stage.CpuAccessFlags=CpuAccessFlags.Read;
        var pixels=new float[N*rows*4];
        using(var d=new Device(Environment.GetEnvironmentVariable("WS_CHECK_CARD")=="1" ? SharpDX.Direct3D.DriverType.Hardware : SharpDX.Direct3D.DriverType.Warp,DeviceCreationFlags.None))
        using(var c=d.ImmediateContext)
        using(var bytecode=ShaderBytecode.Compile(hlsl,"CS","cs_5_0"))
        using(var shader=new ComputeShader(d,bytecode.Bytecode))
        using(var mapArray=new Texture2D(d,desc))
        using(var view=new ShaderResourceView(d,mapArray))
        using(var sampler=new SamplerState(d,new SamplerStateDescription {
            Filter=Filter.MinMagMipPoint, AddressU=TextureAddressMode.Clamp,
            AddressV=TextureAddressMode.Clamp, AddressW=TextureAddressMode.Clamp,
            ComparisonFunction=Comparison.Never, MaximumLod=float.MaxValue
        }))
        using(var output=new Texture2D(d,target))
        using(var uav=new UnorderedAccessView(d,output))
        using(var staging=new Texture2D(d,stage))
        {
            var depth=new float[64];
            for(int k=0;k<2;k++){
                for(int i=0;i<64;i++) depth[i]=(k==0 && i%8<4)?0.1f:0.9f;
                c.UpdateSubresource(depth,mapArray,k,32,0);
            }
            c.ComputeShader.SetShaderResource(8,view);
            c.ComputeShader.SetSampler(1,sampler);
            c.ComputeShader.Set(shader);
            c.ComputeShader.SetUnorderedAccessView(0,uav);c.Dispatch(N/8,rows/8,1);
            c.ClearState();c.CopyResource(output,staging);
            var map=c.MapSubresource(staging,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
            try {for(int j=0;j<rows;j++)Marshal.Copy(IntPtr.Add(map.DataPointer,j*map.RowPitch),pixels,j*N*4,N*4);}
            finally {c.UnmapSubresource(staging,0);}
        }
        double variance=0, opacity=0;
        int misses=0;
        for(int j=0;j<rows;j++){
            double sum=0, squares=0;
            for(int i=0;i<N;i++){
                int p=(j*N+i)*4;
                double expected=Math.Min(1,Math.Max(0,2*(i+0.5)/N-0.5));
                if(!(Math.Abs(pixels[p+2]-expected)<0.001 && pixels[p+3]==1))
                    throw new Exception("Wrong filtered shadow or invalid cascade fallback at "+i+" received "+pixels[p+2]+", "+pixels[p+3]);
                double mass=pixels[p];
                if(!(mass>=0 && mass<=1) || (mass>0.002 && Math.Abs(pixels[p+1]-1)>0.001))
                    throw new Exception("Invalid opacity or unexpected shadow");
                if(mass<=0.002) misses++;
                sum+=mass; squares+=mass*mass;
            }
            sum/=N;
            opacity+=sum/rows;
            variance+=(squares/N-sum*sum)/rows;
        }
        if(ridges)Console.WriteLine("Passed direct flake visibility with mocked ridge and cloud samples. Clear 1, blocked 0, depth 8 about 0.0144, below horizon 0, and 128 height samples.");
        if(night)Console.WriteLine("Passed blue stars, moonlight, mixed ambient and daytime snow diffusion.");
        if(grows)Console.WriteLine("Passed 128 ages, 15.5 m to 62 m with 300% growth, 18.6 m at 20%, 15.655 m at 1% and steady depth at zero.");
        Console.WriteLine("Passed filtered D3D11 cascade edge and invalid-cascade fallback.");
        double rms=Math.Sqrt(variance);
        Console.WriteLine("64 crest distances from 350 to 500 m, 128 jitter phases each, fully lit.");
        Console.WriteLine("Mean opacity {0:F5}, RMS variation {1:F5}, missed rays {2}/{3}",opacity,rms,misses,N*rows);
        if(!(opacity>0.10 && opacity<0.35))throw new Exception("Unexpected mean opacity");
        return rms;
    }
}
'@
[PowderCheck]::Resolve($GameBin)
$rms=[PowderCheck]::Run((Resolve-Path -LiteralPath $PluginDll).Path)
if (!$Baseline -and !($rms -lt 0.04)) {throw 'Excessive depth sampling variance'}
