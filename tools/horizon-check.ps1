# Exercise the embedded map shader without starting the game, on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference = 'Stop'
$refs = foreach ($name in 'SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','SharpDX.D3DCompiler') {
    $dll = Join-Path $GameBin "$name.dll"
    [Reflection.Assembly]::LoadFrom($dll) | Out-Null
    $dll
}
$refs += 'System.Runtime','System.Runtime.InteropServices','System.IO','System.Collections','System.Threading','System.Runtime.Extensions','System.Reflection','System.ComponentModel','System.Diagnostics.Debug','System.Text.Encoding','System.Console' | ForEach-Object {
    Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) "$_.dll"
}
Add-Type -ReferencedAssemblies $refs -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using Buffer = SharpDX.Direct3D11.Buffer;

public static class HorizonCheck {
    // A single invocation reads a location on the floor, then places a tower there.
    // Keep the production sampling, optics and map axes. Only the input maps are uniform.
    const string Probe = @"
cbuffer ProbeLocation : register(b7) { float4 sampleAt; };
RWTexture2D<float4> answers : register(u0);
[numthreads(1,1,1)]
void ProbeCS() {
    float2 m;
    float3 way = normalize(WayOf(sampleAt.xy, m));
    Floors f = PSFloor(sampleAt);
    DrawnSwell tower;
    tower.at = sampleAt;
    tower.a = float4(way, 1500);
    tower.b = float4(1, 5500, 2, 0);
    tower.c = float4(0, 1, 0, 600);
    tower.d = 0;
    AnvilSums anvil = PSAnvils(tower);
    answers[uint2(0,0)] = float4(f.c.x, f.a.z, f.high.x, anvil.sum.x);
    answers[uint2(1,0)] = float4(LayerSlope(way, 1430), LayerSlope(way, 4500), f.c.z, f.c.w);
    answers[uint2(2,0)] = float4(SpotHere(0), SpotHere(0.75 * NestEnds), SpotHere(1), SpotHere(OutOn(way)));
    // A 200 m radius column with 500 m of drift per kilometre of rise.
    // The old warp put the axis 500 m outside its expected position.
    float3 lean = float3(0.5,0,0), axis = 2000 * lean;
    float3 moved = RoughOffset(axis,lean,dot(axis,lean),dot(lean,lean),3000,-0.5);
    float3 side = float3(0,100,0);
    answers[uint2(3,0)] = float4(length(moved-axis),
        InsideAt(2000,dot(moved,moved),dot(moved,lean),dot(lean,lean),200,3000,200).x > 0.0,
        RoughOffset(side,0,0,0,3000,-0.5).y,
        RoughOffset(axis+side,lean,dot(axis,lean),dot(lean,lean),3000,0.45).y);
}";
    delegate float[] SampleOf(bool off, float eye, double offset=0, float pixels=256, float cell=40, float fade=90000);
    static void Near(string name, float got, double expected, double tolerance = 1e-5) {
        if (!(Math.Abs(got - expected) <= tolerance))
            throw new Exception(name + " expected " + expected + ", got " + got);
    }
    public static void Run(string path) {
        Type t = Assembly.Load(File.ReadAllBytes(path)).GetType("WeatherSurfaces.ShaderText", true);
        string source = (string)t.GetMethod("Get").Invoke(null, new object[]{"CloudMaps.hlsl",""});
        var tex = new Texture2DDescription {
            Width=1, Height=1, ArraySize=1, MipLevels=1, Format=Format.R32G32B32A32_Float,
            SampleDescription=new SampleDescription(1,0), BindFlags=BindFlags.ShaderResource
        };
        var output=tex; output.Width=4; output.BindFlags=BindFlags.UnorderedAccess;
        var copy=output; copy.Usage=ResourceUsage.Staging; copy.BindFlags=BindFlags.None; copy.CpuAccessFlags=CpuAccessFlags.Read;
        using (var device = new Device(Environment.GetEnvironmentVariable("WS_CHECK_CARD")=="1" ? SharpDX.Direct3D.DriverType.Hardware : SharpDX.Direct3D.DriverType.Warp))
        using (var c = device.ImmediateContext)
        using (var code = ShaderBytecode.Compile(source + "\n" + Probe, "ProbeCS", "cs_5_0"))
        using (var shader = new ComputeShader(device,code.Bytecode))
        using (var nest = new Buffer(device,48*16,ResourceUsage.Default,BindFlags.ConstantBuffer,CpuAccessFlags.None,ResourceOptionFlags.None,0))
        using (var pass = new Buffer(device,5*16,ResourceUsage.Default,BindFlags.ConstantBuffer,CpuAccessFlags.None,ResourceOptionFlags.None,0))
        using (var point = new Buffer(device,16,ResourceUsage.Default,BindFlags.ConstantBuffer,CpuAccessFlags.None,ResourceOptionFlags.None,0))
        using (var results = new Texture2D(device,output))
        using (var uav = new UnorderedAccessView(device,results))
        using (var stage = new Texture2D(device,copy))
        using (var sampler = new SamplerState(device,SamplerStateDescription.Default()))
        using (var noise = new Texture3D(device,new Texture3DDescription {
            Width=1, Height=1, Depth=1, MipLevels=1, Format=Format.R32G32_Float, BindFlags=BindFlags.ShaderResource }))
        using (var noiseView = new ShaderResourceView(device,noise)) {
            var cs=c.ComputeShader;
            cs.Set(shader);
            cs.SetConstantBuffer(5,nest);
            cs.SetConstantBuffer(6,pass);
            cs.SetConstantBuffer(7,point);
            cs.SetUnorderedAccessView(0,uav);
            foreach (int slot in new[]{0,2,3,5}) cs.SetSampler(slot,sampler);
            // The context holds the views until ClearState. Unbound ground, wind and swells read as zero.
            Action<int, float[]> map4 = (slot, values) => {
                using (var map=new Texture2D(device,tex))
                using (var view=new ShaderResourceView(device,map)) {
                    c.UpdateSubresource(values,map,0,16,0);
                    cs.SetShaderResource(slot,view);
                }
            };
            map4(50,new float[]{1,2,5,3});          // Base 1000 m, closed sheet midpoint 1430 m
            map4(51,new float[]{1,0,0,0});          // True overcast
            map4(53,new float[]{0.45f,4,1,0});      // High ice midpoint 4500 m
            map4(54,new float[]{0.3f,0.1f,0,5});    // Steady rain and drizzle
            map4(64,new float[]{0.8f,900,0,0});     // Small cells, separate from the closed sheet
            c.UpdateSubresource(new[]{0.5f,0.5f},noise,0,8,8);
            cs.SetShaderResource(59,noiseView);

            // Last square, 512 slice texels and 256 floor texels. The eye is on +Z.
            const float R=60000, Half=51200, Depth=5700, Orbit=18000;
            var b=new float[48*4];
            b[0]=R; b[1]=3200; b[2]=4; b[3]=512; b[4]=Depth; b[6]=1; b[12]=0.025f;
            b[(4+4)*4]=1; b[(10+4)*4+1]=1; b[(16+4)*4+2]=1;
            // Pick a place where the eye has a specified signed elevation sine over a layer.
            Func<double, double, double> Offset = (altitude, sine) => {
                double r=R+altitude, eye=R+Orbit;
                double distance=Math.Sqrt(eye*eye-r*r*(1-sine*sine))-r*sine;
                return R/Half * distance*Math.Sqrt(1-sine*sine)/eye;
            };
            SampleOf Sample = (noDetail, at, offset, pixels, cell, fade) => {
                // The default fade starts beyond all samples. A shorter one tests actual replacement.
                b[38*4+2]=noDetail ? 1e20f : fade;
                b[38*4+3]=noDetail ? 2e20f : 2*fade;
                c.UpdateSubresource(b,nest);
                c.UpdateSubresource(new float[]{0,Half,800,pixels, 4,200,0,Math.Max(0,at-1000),
                    1,0,0,0, 100000,100000,cell,cell, 0,0,R+at,noDetail ? 1 : 0},pass);
                c.UpdateSubresource(new float[]{(float)(0.5*pixels*(1+offset)),0.5f*pixels,0,1},point);
                c.Dispatch(1,1,1);
                c.CopyResource(results,stage);
                var data=c.MapSubresource(stage,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
                float[] a=new float[16];
                try { Marshal.Copy(data.DataPointer,a,0,a.Length); }
                finally { c.UnmapSubresource(stage,0); }
                return a;
            };

            const int residual=0, closed=1, ice=2, anvil=3, lowSlope=4, highSlope=5;
            double limb=Offset(4500,0);
            var on=Sample(false,Orbit,limb);
            var off=Sample(true,Orbit,limb);
            if (!(on[residual]>0 && on[closed]>0 && on[anvil]>0)) throw new Exception("Empty reference cloud");
            Near("Tilted axis stays fixed",on[12],0);
            Near("Solid tilted core",on[13],1);
            Near("Upright variation",on[14],150);
            Near("Leaning side variation",on[15],55);
            Near("Limb slope",off[highSlope],0);
            Near("Limb residual",off[residual],0);
            // (High ice no longer thins toward the horizon: 90b687e, 20 December 2026; tools\cloud-sheet-check.ps1 holds it even through the tangent.)
            Near("Limb ice",off[ice],on[ice]);
            Near("Enabled ice",on[ice],-Math.Log(0.55));
            Near("Overcast",off[closed],on[closed]);
            Near("Tower ice",off[anvil],on[anvil]);
            Near("Steady rain",off[6],0.3);
            Near("Drizzle",off[7],0.1);
            var above=Sample(true,Orbit);
            var below=Sample(true,300);
            Near("Downward slope",above[lowSlope],1);
            Near("Upward slope",below[lowSlope],-1);
            Near("Orbital residual",above[residual],on[residual]);
            Near("Ground residual",below[residual],0);
            Near("High sheet from below",below[ice],on[ice]);
            Near("High sheet from above",above[ice],on[ice]);
            Near("Altitude transition",Sample(true,1000+1.25f*Depth)[residual],0.5*on[residual]);
            Near("Angle transition",Sample(true,Orbit,Offset(1430,0.45))[residual],0.5*on[residual]);
            Near("Ice transition",Sample(true,Orbit,Offset(4500,0.2))[ice],on[ice]);
            Near("Coincident eye",Sample(true,1430)[lowSlope],0);
            var far=Sample(false,Orbit,limb,fade:10000);
            Near("Distant overcast replaced",far[closed],0);
            if (!(far[residual]>on[residual])) throw new Exception("Missing distant sheet replacement");

            var slices=Sample(false,Orbit,limb,512);
            Near("Centre spot",on[8],100);
            Near("Intermediate spot",on[9],150);
            Near("Outer spot",on[10],200);
            Near("Radial position",on[11],200*limb/0.94,0.001);
            for (int i=8;i<=11;i++) Near("Slice and floor spot",slices[i],on[i]);
            Near("Resolved cells",Sample(false,300,0,256,300)[residual],0);

            // Broken cloud leaves only the unresolved share, without a closed deck masking it.
            map4(51,new float[]{0.4f,0,0,0});
            var broken=Sample(true,Orbit,limb);
            Near("No solid deck",broken[closed],0);
            Near("Broken cloud at limb",broken[residual],0);
            Near("Broken cloud overhead",Sample(true,Orbit)[residual],on[residual]);
            Near("Broken cloud with flattening enabled",Sample(false,Orbit,limb)[residual],on[residual]);
            c.ClearState();
            Console.WriteLine("Passed tilted cores, horizon slopes, residual coverage, overcast, ice, anvils, rain and slice/floor spot widths.");
        }
    }
}
'@
[HorizonCheck]::Run((Resolve-Path -LiteralPath $PluginDll).Path)
