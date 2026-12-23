# Exercise the actual WasSharp shader without creating the weather simulation, on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
# A thin clear strip on a negative filter tap must never make transmitted light negative.
param(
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
public static class CloudOpacityCheck {
    public static void Resolve(string bin) {
        AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
            string name = new AssemblyName(e.Name).Name;
            string file = Path.Combine(bin, name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
    }
    public static float[] Run(string path, int scene) {
        Assembly a = Assembly.Load(File.ReadAllBytes(path));
        Type sky = a.GetType("WeatherSurfaces.Sky",true);
        string source=(string)sky.GetProperty("NewText", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static).GetValue(null,null);
        string helper=Regex.Match(source,@"(?ms)^float4 WasSharp\(float2 uv\).*?^}").Value;
        if(helper.Length==0)throw new Exception("Missing WasSharp");
        string hlsl=@"Texture2D<float4> Was : register(t5);
SamplerState Smooth : register(s3);
RWTexture2D<float4> Output : register(u0);
"+helper+@"
[numthreads(1,1,1)]
void CS(uint3 id : SV_DispatchThreadID) {
    Output[id.xy]=WasSharp((3.5 + float2(id.xy)/16.0)/8.0);
}";
        const int N=17;
        var input = new float[8*8*4];
        for(int i=0;i<64;i++){
            input[4*i]=4; input[4*i+1]=2; input[4*i+2]=0.5f;
            int x = i % 8;
            // Sample from the middle of texel 3 to the middle of texel 4.
            if (scene == 0) input[4*i+3] = x == 2 ? 0f : 1f;  // clear gap
            if (scene == 1) input[4*i+3] = x == 2 ? 1f : 0f;  // opaque strip
            if (scene == 2) input[4*i+3] = x >= 4 ? 1f : 0f;  // edge
            if (scene == 3) input[4*i+3] = 0.375f;             // thin sheet
        }
        var desc = new Texture2DDescription {
            Width=8, Height=8, MipLevels=1, ArraySize=1, Format=Format.R32G32B32A32_Float,
            SampleDescription=new SampleDescription(1,0), Usage=ResourceUsage.Default,
            BindFlags=BindFlags.ShaderResource
        };
        var target=desc;target.Width=N;target.Height=N;target.BindFlags=BindFlags.UnorderedAccess;
        var stage=target;stage.Usage=ResourceUsage.Staging;stage.BindFlags=BindFlags.None;stage.CpuAccessFlags=CpuAccessFlags.Read;
        var pixels=new float[N*N*4];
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
            c.ComputeShader.SetUnorderedAccessView(0,uav);c.Dispatch(N,N,1);
            c.ClearState();c.CopyResource(output,staging);
            var map=c.MapSubresource(staging,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
            try {for(int j=0;j<N;j++)Marshal.Copy(IntPtr.Add(map.DataPointer,j*map.RowPitch),pixels,j*N*4,N*4);}
            finally {c.UnmapSubresource(staging,0);}
        }
        return pixels;
    }
}
'@
[CloudOpacityCheck]::Resolve($GameBin)

$path = (Resolve-Path -LiteralPath $PluginDll).Path
$names = 'clear gap','opaque strip','rising edge','thin sheet'
$rgb = 4,2,0.5
for ($scene=0; $scene -lt $names.Count; $scene++) {
    $pixels = [CloudOpacityCheck]::Run($path,$scene)
    for ($i=0; $i -lt $pixels.Length; $i+=4) {
        $a = $pixels[$i+3]
        if ([float]::IsNaN($a) -or $a -lt 0 -or $a -gt 1) {
            throw "Invalid opacity $a on $($names[$scene]) at sample $($i/4)"
        }
        $x = ($i/4) % 17
        if (($scene -eq 0 -and $a -lt 0.99999) -or ($scene -eq 1 -and $a -gt 0.00001) -or
            ($scene -eq 2 -and ($x % 8) -eq 0 -and [math]::Abs($a-$x/16) -gt 0.00001) -or
            ($scene -eq 3 -and [math]::Abs($a-0.375) -gt 0.00001)) {
            throw "Wrong opacity $a on $($names[$scene]) at sample $($i/4)"
        }
        for ($k=0; $k -lt 3; $k++) {
            $value = $pixels[$i+$k]
            if ([float]::IsNaN($value) -or [math]::Abs($value-$rgb[$k]) -gt 0.00002) {
                throw "HDR channel $k changed on $($names[$scene]) at sample $($i/4)"
            }
        }
    }
    Write-Output "Passed $($names[$scene]) at $($pixels.Length/4) sample positions."
}
