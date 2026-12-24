# Sweep the production ice and decay shader fragments on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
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
public static class CloudSheetCheck {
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
        string sky=(string)a.GetType("WeatherSurfaces.CloudMaps",true).GetProperty("Text",flags).GetValue(null,null);
        string walk=(string)a.GetType("WeatherSurfaces.Sky",true).GetProperty("NewText",flags).GetValue(null,null);
        string rim=Regex.Match(walk,@"float rimDistance = [^\n]+\s+float rim = [^\n]+;").Value;
        string direct=Regex.Match(walk,@"float soft = 0\.9 [^\n]+;").Value+"\n"+Regex.Match(walk,@"float thrown = 0\.5 [^\n]+;").Value+"\n"+Regex.Match(walk,@"float sunlight = [^\n]+;").Value+"\n"+Regex.Match(walk,@"sunlight \*= sunShows [^\n]+;").Value+"\n";
        string soften=Regex.Match(walk,@"if \(icy\)\s+sunlight \*= 0\.8;").Value;
        string floor=Part(sky,"Floors PSFloor(");
        floor=floor.Substring(floor.IndexOf("float amount = -log("));
        string span=Part(sky,"float4 PSSpan(");
        int begin=span.IndexOf("float3 iceSpot");
        if(begin<0)begin=span.IndexOf("float4 high = CloudHigh");
        span=span.Substring(begin,span.IndexOf("// Rain:",begin)-begin);
        string decay=Regex.Match(sky,@"o.what = float4\([^\n]+").Value;
        string veil=Part(sky,"float4 PSVeil(");
        veil=veil.Substring(veil.IndexOf("float anvil ="));
        veil=veil.Substring(0,veil.IndexOf("float thick ="));
        string hlsl=@"
#define EdgeLooks 5
RWTexture2D<float4> Output : register(u0);
Texture2DArray<float4> CloudHigh : register(t5);
SamplerState Smooth : register(s3);
static const float4 nestG=float4(60000,0,0,0), nestH=float4(5700,0,0,0), passY=0, passX=0;
static float4 passEye=0;
struct Weather {float High, HighBase, HighDeep;};
struct Result {float4 high, flow, what;};
struct Cell {float4 d;};
static const float4 passE1=float4(1,0,0,0),passN1=float4(0,1,0,0);
struct AnvilSums{float4 sum;float4 flow;};
float3 WayOf(float2 at,out float2 m){m=at;return float3(at/60000,1);}
"+Regex.Match(sky,@"(?m)^#define AnvilRing [\d.]+").Value+"\n"+Part(sky,"struct DrawnSwell","};")+Part(sky,"AnvilSums PSAnvils(")+@"
float DepthOf(float x,float r){
    DrawnSwell i=(DrawnSwell)0;
    i.at.x=x; i.a=float4(0,0,1,5000); i.b=float4(1,6200,2,0); i.c=float4(1,0,0,r);
    float4 a=PSAnvils(i).sum;
    return a.z*1000/a.x;
}
float Beam(float strength,float spread,float degreesAway,float between,bool icy,float sunShows) {
    float phase=1.0, open=1.0, towards=cos(degreesAway*0.01745329252);
    float4 tuneB=float4(strength,1/(spread*spread),0,0);
"+rim+direct+soften+@"
    return sunlight;
}
float Added(float strength,float spread,float degreesAway,float between,bool icy,float sunShows) {
    return Beam(strength,spread,degreesAway,between,icy,sunShows)-Beam(0,spread,degreesAway,between,icy,sunShows);
}
"+Part(sky,"struct Place","};")+Part(sky,"float LayerSlope(")+Part(sky,"void LooksAt(")+@"
Result Column(float3 way){
    Weather air; air.High=0.50; air.HighBase=6500; air.HighDeep=500;
    Result o=(Result)0;
"+floor+@"
float2 Bounds(){
    float4 span=float4(-1e5,1e5,-1e5,1e5);
    float2 spot=0.5;
    {
"+span+@"
    return span.zw;
}
float Dying(float age,float presence) {
    float there=presence,under=0,top=2000,height=2000;
    Cell i; i.d=float4(0,age,0,0);
    Result o=(Result)0;
"+decay+@"
    Place p=(Place)0; p.what=o.what;
    float looks[5];
    LooksAt(p,looks);
    return looks[4];
}
float Core(float amount) {
    float4 flow=float4(0,0,amount,amount);
    float least=amount;
"+veil+Regex.Match(sky,@"float core = saturate\(near [^\n]+").Value+@"
    return core;
}
[numthreads(1,1,1)]
void CS(uint3 id : SV_DispatchThreadID){
    // Pass the local tangent from 4 km below to 4 km above, 10 km away.
    passEye=float4(10000,66750+((float)id.x-4.0)*1000,0,1);
    float2 bounds=Bounds();
    Output[uint2(id.x,0)]=float4(Column(float3(0,1,0)).high.x,bounds,Dying(0,0.06));
    Output[uint2(id.x,1)]=float4(Dying(0,1),Dying(1,1),Core(0.005),Core(1.0));
    Output[uint2(id.x,2)]=float4(DepthOf(0,0),DepthOf(0,1120),DepthOf(0,448),DepthOf(2000,1120)-DepthOf(2000,0));
    Output[uint2(id.x,3)]=float4(Added(1,1,0,0,false,1),Added(1,1,0,0,true,1),Added(1,1,10,0,true,1),Added(1,3,10,0,true,1));
    Output[uint2(id.x,4)]=float4(Added(0,1,0,0,true,1),Added(2,3,0,0,true,1),Added(1,1,0,8,false,1),Added(1,1,0,0,true,0));
    Output[uint2(id.x,5)]=float4(Added(6,2.5,8,1,false,1),Added(12,2.5,8,1,false,1),Added(12,2.5,8,1,true,1),Added(12,2.5,8,1,false,0));
}";
        const int N=9, rows=6;
        var input = new float[8*8*4];
        for(int i=0;i<64;i++) {input[i*4]=1; input[i*4+1]=(i%2==0 ? 6100:6600); input[i*4+2]=125;}
        var desc = new Texture2DDescription {
            Width=8, Height=8, MipLevels=1, ArraySize=2, Format=Format.R32G32B32A32_Float,
            SampleDescription=new SampleDescription(1,0), Usage=ResourceUsage.Default,
            BindFlags=BindFlags.ShaderResource
        };
        var target=desc;target.Width=N;target.ArraySize=1;target.Height=rows;target.BindFlags=BindFlags.UnorderedAccess;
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
        Console.Write("Cirrus optical thickness at eye heights -4 through +4 km from the local tangent, 10 km away: ");
        for(int j=0;j<N;j++) {
            float f=pixels[4*j];
            Console.Write("{0:F3} ",f);
            if(!(Math.Abs(f-Math.Log(2))<0.001))bad++;
        }
        Console.WriteLine();
        Console.WriteLine("Sloped ice, bounds {0:F0}..{1:F0} m. Required 6100..6725 m.",pixels[2],pixels[1]);
        if(!(pixels[2]<=6100 && pixels[1]>=6725))bad++;
        Console.WriteLine("Decay weight at sparse healthy edge {0:F3}, healthy interior {1:F3}, dying interior {2:F3}",pixels[3],pixels[N*4],pixels[N*4+1]);
        if(!(pixels[3]==0 && pixels[N*4]==0 && pixels[N*4+1]>0.5))bad++;
        Console.WriteLine("Anvil core from trace ice {0:F6}, from solid ice {1:F3}",pixels[N*4+2],pixels[N*4+3]);
        if(!(pixels[N*4+2]<0.001 && pixels[N*4+3]>0.9))bad++;
        int s=N*8, t=N*12, u=N*16;
        Console.WriteLine("Ice depth {0:F1} m. Flares on 2 km and 800 m radii {1:F1}, {2:F1} m. Extra depth 2 km away {3:F1} m.",
            pixels[s],pixels[s+1]-pixels[s],pixels[s+2]-pixels[s],pixels[s+3]);
        if(!(Math.Abs(pixels[s]-883.5)<0.01 && Math.Abs(pixels[s+1]-2003.5)<0.01
            && pixels[s+2]>pixels[s] && pixels[s+2]-pixels[s]<449 && pixels[s+3]<80))bad++;
        Console.WriteLine("Added silver lining, water {0:F3}, ice {1:F3}. At ten degrees 1x {2:F3}, 3x {3:F3}.",
            pixels[t],pixels[t+1],pixels[t+2],pixels[t+3]);
        if(!(pixels[t]>2 && Math.Abs(pixels[t]-pixels[t+1])<0.001 && pixels[t+2]>0
            && pixels[t+3]>pixels[t+2] && pixels[t+3]<pixels[t] && pixels[u]==0
            && Math.Abs(pixels[u+1]-2*pixels[t])<0.001 && pixels[u+2]<0.001 && pixels[u+3]==0))bad++;
        int v=N*20;
        Console.WriteLine("Lining at 8 degrees and 2.5x spread, optical depth 1. Water 6 to 12 {0:F3} to {1:F3}, ice 12 {2:F3}, shadow {3:F3}.",
            pixels[v],pixels[v+1],pixels[v+2],pixels[v+3]);
        if(!(pixels[v]>0 && Math.Abs(2*pixels[v]-pixels[v+1])<0.001
            && Math.Abs(pixels[v+2]-pixels[v+1])<0.001 && pixels[v+3]==0))bad++;
        return bad;
    }
}
'@
[CloudSheetCheck]::Resolve($GameBin)
$count=[CloudSheetCheck]::Run((Resolve-Path -LiteralPath $PluginDll).Path)
if ($ExpectFailure -and $count -gt 0) {Write-Output "Reproduced $count failed assertions with the old shader."; return}
if ($ExpectFailure -or $count -ne 0) {throw "Unexpected failure count $count"}
Write-Output 'CLOUD SHEET CHECK PASSED'
