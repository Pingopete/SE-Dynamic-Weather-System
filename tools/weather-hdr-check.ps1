# Inject bad values into production HDR shader fragments using D3D11 WARP.
# An old build can serve as a positive control with -ExpectFailure.
param(
    [switch]$ExpectFailure,
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64'
)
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
        string hlsl=@"Texture2D<float4> BehindRain : register(t5);
SamplerState Smooth : register(s3);
RWTexture2D<float4> Output : register(u0);
static const float4 roomsLit=0, falls4=0;
static const float4 dropSway=float4(0,0,0.125,0.125);
float DropSolid(float2 uv){return 5;}
"+Part(sky,"struct Drawn","};")+finite+Part(sky,"Drawn Lay(")+Part(rain,"struct DropSeen","};")+drop+glass+@"
[numthreads(1,1,1)]
void CS(uint3 id : SV_DispatchThreadID) {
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
    Output[uint2(id.x,4)]=PSDrop(i);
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
        var target=desc;target.Width=N;target.Height=N;target.BindFlags=BindFlags.UnorderedAccess;
        var stage=target;stage.Usage=ResourceUsage.Staging;stage.BindFlags=BindFlags.None;stage.CpuAccessFlags=CpuAccessFlags.Read;
        var pixels=new float[N*N*4];
        using(var d=new Device(SharpDX.Direct3D.DriverType.Warp,DeviceCreationFlags.None))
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
            try {for(int j=0;j<N;j++)Marshal.Copy(IntPtr.Add(map.DataPointer,j*map.RowPitch),pixels,j*N*4,N*4);}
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
        Check(pixels,4,4,501,501,501,0.5f);
        Check(pixels,5,3,60000,2,4,1);
        Check(pixels,5,4,4,2,4,1);
        Check(pixels,6,4,7500,7500,7500,0.25f);
        return bad;
    }
    static void Check(float[] pixels, int row,int i,params float[] expected){
        for(int j=0;j<4;j++){
            float v=pixels[(row*8+i)*4+j];
            if(Math.Abs(v-expected[j])>0.0001f)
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
