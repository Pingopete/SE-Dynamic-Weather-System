# Offline draw/readback test for /ws perf pixels. No running game required. Drawn on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
param([string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference = 'Stop'
$refs = foreach ($name in 'SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','SharpDX.D3DCompiler','VRage.Math','VRage.Library','VRage','VRage.Render','0Harmony') {
    $path = Join-Path $GameBin "$name.dll"
    [Reflection.Assembly]::LoadFrom($path) | Out-Null
    $path
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$refs += 'System','System.Core','System.Runtime','System.Runtime.InteropServices','System.Collections','System.IO'
Add-Type -ReferencedAssemblies $refs -TypeDefinition @'
using System;
using System.Reflection;
using System.Threading;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.D3DCompiler;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
public static class RainMaskTest {
    const BindingFlags All = BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Instance;
    static object Call(object obj, string name, params object[] args) {
        Type t = obj as Type;
        return (t ?? obj.GetType()).GetMethod(name,All).Invoke(t == null ? obj : null,args);
    }
    const string Shape = @"
        float4 vs(uint id : SV_VertexID) : SV_Position {
            return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
        }
        static const float4 fallSpeed[1] = {float4(0,0,0,1)};
        static const float4 fallBox[1] = {float4(2,1,1,0)};
        static const float4 fallRow[3] = {float4(0,0,0,3),float4(0,0,0,3),float4(0,0,0,3)};
        float3 FallTurned(int e,float3 v) {return v;}
        float3 FallInCells(int e,float3 v) {return v;}
        struct GbufferOutput {float4 gbuffer0,gbuffer1,gbuffer2;};
        void GbufferWrite(out GbufferOutput o,float3 c,float m,float g,float3 n,float a,float e,uint v,uint l) {
            o.gbuffer0 = c.x; o.gbuffer1 = a; o.gbuffer2 = g;
        }
        #define WS_OPAQUE_PASS
        #define WS_FACE_TEST
    ";
    const string Draw = @"
        WS_PixelOutput ps(float4 pos:SV_Position) {
            uint x = (uint)pos.x;
        #ifdef INSTANCED
            if (x < 14 || x > 17) discard;
        #else
            if (x >= 16) discard;
        #endif
            float3 p = float3(1,0.5,0.5), n = float3(1,0,0);
            if (x == 5) p.x = pos.y < 8.0 ? -1.0 : 3.0;
            if (x == 6) n = float3(0.8,0.6,0);
            if (x == 7) p.x = 0.9;
            if (x == 8) p.x = 2;
            if (x == 9) p.y = 0;
            if (x == 10) p.y = 2.0/32;
            if (x == 11) p.y = 5.0/32;
            if (x == 12) p.y = 8.0/32;
            float v = FallReadFace(x==4 ? 1 : 0,p,n);
            wsFaceReason = x<4 ? x+1 : (v>=0 ? 14u : (uint)abs(v));
            wsFaceRays = x==6 ? 32u : (x==7 ? 16u : 0u);
            WS_PixelOutput result;
            GbufferWrite(result,1,0,0.5,n,0.75,0,0,0);
            return result;
        }";
    public static void Run(Assembly asm, string folder) {
        Type trace = asm.GetType("WeatherSurfaces.PerfTrace"), px = asm.GetType("WeatherSurfaces.RainPixels");
        Type cls = px.GetNestedType("Capture", All);
        string left = (string)Call(asm.GetType("WeatherSurfaces.ShaderText"),"Get","FallLeft.hlsl","");
        left = left.Substring(left.IndexOf("StructuredBuffer<uint> FallPages"));
        left = left.Substring(0,left.IndexOf("#endif"));
        string write = (string)asm.GetType("WeatherSurfaces.ShaderOverride").GetField("RainPixelOutput",All).GetRawConstantValue();
        string shader = Shape+left+write.Replace("#include <GBuffer/GBufferWrite.hlsli>","")+Draw;
        using (var device = new Device(Environment.GetEnvironmentVariable("WS_CHECK_CARD")=="1" ? DriverType.Hardware : DriverType.Warp,DeviceCreationFlags.None))
        using (var rc = device.ImmediateContext)
        using (var deferred = new DeviceContext(device))
        using (var probe = (IDisposable)Activator.CreateInstance(cls,true))
        using (var vb = ShaderBytecode.Compile(Shape,"vs","vs_5_0"))
        using (var vs = new VertexShader(device,vb))
        using (var pages = Buffer.Create(device,new uint[]{1,1,0},new BufferDescription(12,ResourceUsage.Default,BindFlags.ShaderResource,CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,4)))
        using (var pageView = new ShaderResourceView(device,pages)) {
            var data = new float[1024];
            for(int k=0;k<data.Length;k++) data[k]=0.6f;
            data[15*32+1]=-1; data[15*32+4]=0; data[15*32+7]=0.1f;
            using (var values = Buffer.Create(device,data,new BufferDescription(4096,ResourceUsage.Default,BindFlags.ShaderResource,CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,4)))
            using (var valueView = new ShaderResourceView(device,values)) {
                var targets = new RenderTargetView[3];
                for(int i=0;i<3;i++)
                    using(var color = new Texture2D(device,new Texture2DDescription {
                        Width=19,Height=17,ArraySize=1,MipLevels=1,Format=SharpDX.DXGI.Format.R8G8B8A8_UNorm,
                        SampleDescription=new SharpDX.DXGI.SampleDescription(1,0),BindFlags=BindFlags.RenderTarget
                    })) targets[i] = new RenderTargetView(device,color);
                Call(trace,"Start",folder);
                Call(trace,"Next",1L,0L,0L);
                Call(trace,"Put","rain_faces","active",1d,0d,1d,2d,1d,1d,-1L);
                Call(probe,"Create",device,probe,targets,null);
                Call(probe,"Start",rc,probe,targets,null);
                px.GetField("_drawing",All).SetValue(null,probe);
                for(int pass=0;pass<2;pass++) {
                    using(var code=ShaderBytecode.Compile((pass==0?"":"#define INSTANCED\n")+shader,"ps","ps_5_0"))
                    using(var ps=new PixelShader(device,code)) {
                        deferred.Rasterizer.SetViewport(0,0,19,17);
                        deferred.InputAssembler.PrimitiveTopology=PrimitiveTopology.TriangleList;
                        deferred.VertexShader.Set(vs);
                        deferred.PixelShader.Set(ps);
                        deferred.PixelShader.SetShaderResource(87,pageView);
                        deferred.PixelShader.SetShaderResource(89,valueView);
                        deferred.OutputMerger.SetTargets(targets);
                        px.GetField(pass==0?"_legacy":"_instance",All).SetValue(null,new Func<object,DeviceContext>(o=>deferred));
                        Call(px,"Bind",pass,probe,probe);
                        deferred.Draw(3,0);
                        using (var commands = deferred.FinishCommandList(false)) rc.ExecuteCommandList(commands,true);
                    }
                }
                Call(probe,"Count",rc);
                rc.Flush();
                for(int i=0;!(bool)Call(probe,"Read",rc);i++) {
                    if(i==500)throw new Exception("GPU readback timeout");
                    Thread.Sleep(2);
                }
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                Call(trace,"Next",now,now-1000,0L);
                Call(trace,"Stop","stop");
                foreach(var t in targets)t.Dispose();
            }
        }
    }
}
'@
$dir = Join-Path $env:TEMP ("ws-pixels-" + [Guid]::NewGuid().ToString('N'))
[RainMaskTest]::Run($plugin,$dir)
$file = Get-ChildItem -LiteralPath $dir -Filter '*.tsv' | Select-Object -First 1
for ($i=0;$i -lt 100;$i++) {
    if ((Get-Content -LiteralPath $file.FullName -Tail 1) -match "end\s+stop") { break }
    Start-Sleep -Milliseconds 20
}
$rows = Import-Csv -Delimiter ([char]9) -LiteralPath $file.FullName
$result = @($rows | Where-Object kind -eq 'pixel_result')
if ($result.Count -ne 1 -or $result[0].a -ne '17' -or $result[0].b -ne '34') { throw "Overlap or padding error in $file" }
$expected = 1,2,3,4,5,6,39,24,9,10,11,12,13,14
foreach ($key in $expected) {
    $bins = @($rows | Where-Object { $_.kind -eq 'pixel_bins' -and $_.name -eq 'legacy' -and $_.a -eq "$key" })
    if ($bins.Count -ne 1 -or $bins[0].b -ne '17') { throw "Unexpected legacy bin $key in $file" }
}
$instances = @($rows | Where-Object { $_.kind -eq 'pixel_bins' -and $_.name -eq 'instanced' })
if ($instances.Count -ne 1 -or $instances[0].a -ne '14' -or $instances[0].b -ne '68') { throw "Unexpected instanced bin in $file" }
Write-Host "Two deferred geometry lists, 19 x 17, all 14 decisions, trace flags, overlap and delayed GPU readback passed."
Write-Host $file.FullName
