# Compare the actual VSDomes/PSDomes outputs with a previous build. It stays in software (WARP) on purpose: two texts of a shader are held
# against each other to the bit, and the card's driver may do the same sums in another order for each text. It takes seconds.
# The coverage probe replaces the pixel shader only to count rasterized test pixels.
# Use -PixelOnly for changes inside PSDomes that keep the same vertex coverage.
# Use -SplitAcrossFrames to compare one full draw with two scissored draws at the
# same weather instant. In this mode -After defaults to the same DLL as -Before.
param([Parameter(Mandatory=$true)][string]$Before,[string]$After,[switch]$PixelOnly,
      [string]$GameBin='H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
      [switch]$SplitAcrossFrames)
$ErrorActionPreference='Stop'
if ($SplitAcrossFrames -and !$After) { $After=$Before }
if (!$After) { $After=Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll' }
$refs=foreach($name in 'SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','SharpDX.D3DCompiler'){
    $dll=Join-Path $GameBin "$name.dll"
    [Reflection.Assembly]::LoadFrom($dll) | Out-Null
    $dll
}
$refs+=@('System.Runtime','System.Runtime.InteropServices','System.IO','System.Collections','System.Threading','System.Runtime.Extensions','System.Reflection','System.ComponentModel','System.Diagnostics.Debug','System.Text.Encoding','System.Console') | ForEach-Object {Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) "$_.dll"}
Add-Type -ReferencedAssemblies $refs -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using Buffer = SharpDX.Direct3D11.Buffer;
using Color = SharpDX.Mathematics.Interop.RawColor4;
public static class DomeCheck {
    const int N = 96, Instances = 16;
    static string Source(string path) {
        Type t = Assembly.Load(File.ReadAllBytes(path)).GetType("WeatherSurfaces.ShaderText",true);
        return (string)t.GetMethod("Get").Invoke(null,new object[]{"CloudMaps.hlsl",""});
    }
    static byte[] Compile(string text,string entry,string target) {
        using (var result = ShaderBytecode.Compile(text,entry,target)) return result.Bytecode.Data;
    }
    static byte[] Read(DeviceContext c, Texture2D target, Texture2D staging) {
        c.CopyResource(target,staging);
        var data = c.MapSubresource(staging,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
        var bytes = new byte[N*N*8];
        for(int y=0;y<N;y++) Marshal.Copy(IntPtr.Add(data.DataPointer,y*data.RowPitch),bytes,y*N*8,N*8);
        c.UnmapSubresource(staging,0);
        return bytes;
    }
    // Match the production slice layout: two groups of seven in a fine square,
    // one in a coarse square, and a single MAX-blended metadata target for both.
    // Keep the full viewport in both frames so SV_Position and WayOf are unchanged.
    static void CompareSplit(DeviceContext c, Buffer pass, Texture2D[] tex, RenderTargetView[] views,
            Texture2D staging, RasterizerState full, RasterizerState clipped, VertexShader[] vs,
            PixelShader[] ps, PixelShader probe, int batch, int level, float since, float half,
            float reach, float radius, long[] covered, ref int maps, ref int nonempty) {
        int groups = level < 2 ? 2 : 1, metadata = 7 * groups;
        // The last two targets count coverage separately for each height group.
        var expected = new byte[metadata + 1 + groups][];
        var mrt = new RenderTargetView[8];
        mrt[7] = views[metadata];
        for (int version = 0; version < 2; version++) {
            c.Rasterizer.State = version == 0 ? full : clipped;
            c.VertexShader.Set(vs[version]);
            // These private targets survive the midpoint. Clear each one exactly once.
            for (int i = 0; i < expected.Length; i++)
                c.ClearRenderTargetView(views[i], i < metadata ? new Color(-12000,-12000,-12000,-12000) : new Color(0,0,0,0));
            byte[] emptySlice = version == 1 ? Read(c,tex[0],staging) : null;
            for (int part = 0; part <= version; part++) {
                if (version == 1) c.Rasterizer.SetScissorRectangle(part*N/2,0,(part+1)*N/2,N);
                for (int group = 0; group < groups; group++) {
                    int start = group*7;
                    c.UpdateSubresource(new float[]{since,half,reach,N,level,2*half/N,start,0,1,0,0,1,0,0,0,0,0,0,radius,0},pass);
                    c.OutputMerger.SetRenderTargets((DepthStencilView)null,views[metadata+1+group]);
                    c.PixelShader.Set(probe);
                    c.DrawInstanced(4,Instances,0,0);
                    Array.Copy(views,start,mrt,0,7);
                    c.OutputMerger.SetRenderTargets((DepthStencilView)null,mrt);
                    c.PixelShader.Set(ps[version]);
                    c.DrawInstanced(4,Instances,0,0);
                }
                c.OutputMerger.ResetTargets();
                // Read back before continuing. At the midpoint the left half must
                // match the full map and the untouched right half must still be clear.
                bool halfway = version == 1 && part == 0;
                for (int i = 0; i < expected.Length; i++) {
                    byte[] pix = Read(c,tex[i],staging);
                    if (!halfway && i > metadata)
                        for (int j = 1; j < pix.Length; j += 8) if (pix[j] != 0) covered[version]++;
                    if (version == 0) { expected[i] = pix; continue; }
                    for (int j = 0; j < pix.Length; j++) {
                        bool untouched = halfway && (j / 8) % N >= N/2;
                        byte want = untouched ? (i < metadata ? emptySlice[j] : (byte)0) : expected[i][j];
                        if (pix[j] != want)
                            throw new Exception("Split difference in batch "+batch+", part "+part+", target "+i+", byte "+j);
                        if (!halfway && i == metadata && pix[j] != 0) nonempty++;
                    }
                    if (!halfway && i <= metadata) maps++;
                }
            }
        }
    }
    public static void Run(string before,string after,bool pixelOnly,bool splitAcrossFrames) {
        string[] src = {Source(before),Source(after)};
        if (!splitAcrossFrames && src[0]==src[1]) throw new Exception("Expected different shader sources");
        using (var d = new Device(DriverType.Warp)) {
            var c = d.ImmediateContext;
            var vs = new VertexShader[2]; var ps = new PixelShader[2];
            for(int i=0;i<2;i++) {
                vs[i]=new VertexShader(d,Compile(src[i],"VSDomes","vs_5_0"));
                ps[i]=new PixelShader(d,Compile(src[i],"PSDomes","ps_5_0"));
            }
            var probe=new PixelShader(d,Compile("float4 Probe():SV_Target{return 1;}","Probe","ps_5_0"));
            var tex = new Texture2D[splitAcrossFrames ? 17 : 8]; var views = new RenderTargetView[tex.Length];
            var desc = new Texture2DDescription {Width=N,Height=N,MipLevels=1,ArraySize=1,SampleDescription=new SampleDescription(1,0),
                Format=Format.R16G16B16A16_Float,BindFlags=BindFlags.RenderTarget,Usage=ResourceUsage.Default};
            for(int i=0;i<tex.Length;i++) {tex[i]=new Texture2D(d,desc);views[i]=new RenderTargetView(d,tex[i]);}
            desc.Usage=ResourceUsage.Staging; desc.BindFlags=BindFlags.None; desc.CpuAccessFlags=CpuAccessFlags.Read;
            var staging = new Texture2D(d,desc);
            var nest = new Buffer(d,48*16,ResourceUsage.Default,BindFlags.ConstantBuffer,CpuAccessFlags.None,ResourceOptionFlags.None,0);
            var pass = new Buffer(d,5*16,ResourceUsage.Default,BindFlags.ConstantBuffer,CpuAccessFlags.None,ResourceOptionFlags.None,0);
            var input = new Buffer(d,Instances*80,ResourceUsage.Default,BindFlags.ShaderResource,CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,80);
            var srv=new ShaderResourceView(d,input);
            c.VertexShader.SetConstantBuffer(5,nest);c.VertexShader.SetConstantBuffer(6,pass);
            c.PixelShader.SetConstantBuffer(5,nest);c.PixelShader.SetConstantBuffer(6,pass);
            c.VertexShader.SetShaderResource(46,srv);
            var blend=BlendStateDescription.Default();
            blend.RenderTarget[0]=new RenderTargetBlendDescription(true,BlendOption.One,BlendOption.One,BlendOperation.Maximum,BlendOption.One,BlendOption.One,BlendOperation.Maximum,ColorWriteMaskFlags.All);
            c.OutputMerger.SetBlendState(new BlendState(d,blend));
            var raster = new RasterizerStateDescription{CullMode=CullMode.None,FillMode=FillMode.Solid,IsDepthClipEnabled=false};
            var full = new RasterizerState(d,raster);
            raster.IsScissorEnabled = true;
            var clipped = splitAcrossFrames ? new RasterizerState(d,raster) : null;
            c.Rasterizer.State=full;
            c.Rasterizer.SetViewport(0,0,N,N);
            c.InputAssembler.PrimitiveTopology=PrimitiveTopology.TriangleStrip;
            var random = new Random(123);
            var noise = new Texture3D(d,new Texture3DDescription {Width=16,Height=16,Depth=16,MipLevels=1,Format=Format.R8G8_UNorm,Usage=ResourceUsage.Default,BindFlags=BindFlags.ShaderResource});
            byte[] pattern = new byte[16*16*16*2];random.NextBytes(pattern);
            c.UpdateSubresource(pattern,noise,0,32,512);
            c.PixelShader.SetShaderResource(59,new ShaderResourceView(d,noise));
            var sampler=SamplerStateDescription.Default();
            sampler.AddressU=sampler.AddressV=sampler.AddressW=TextureAddressMode.Wrap;
            c.PixelShader.SetSampler(2,new SamplerState(d,sampler));
            long[] covered = new long[2];
            int maps = 0, nonempty = 0;
            for(int batch=0;batch<48;batch++) {
                int level=batch%3;
                float half=3200*(1<<level), R=59400, last=1500+batch*117;
                float since=batch%8, reach=70+batch%5*50, split=last*0.3625f;
                float[] cloud=new float[Instances*20], b=new float[48*4];
                b[0]=R;b[1]=3200;b[2]=4;b[3]=512;b[4]=16940;b[6]=2.97f;b[11]=reach*0.7f;b[37*4+1]=2;
                // Supply the legacy fade endpoints to isolate dome work from the separate
                // planet-radius change. The cloud draw check tests that change directly.
                b[38*4+2]=0.016f*b[4]/0.0018f;b[38*4+3]=0.036f*b[4]/0.0018f;
                b[(4+level)*4]=1;b[(4+level)*4+3]=last;b[(10+level)*4+1]=1;b[(16+level)*4+2]=1;
                for(int i=0;i<Instances;i++) {
                    int j=i*20;
                    float x=(i%4-1.5f)*0.48f*half/R,y=(i/4-1.5f)*0.48f*half/R;
                    bool ball=(i+batch)%2==0;
                    float radius=(float)(random.NextDouble()*0.16+0.02)*half;
                    float height=(float)random.NextDouble()*last;
                    if (batch%4==0) height=split+radius+(i-8)*0.02f;
                    if (batch%4==1) height=split+radius+(i<8?1:-1)*(1.30f*radius+reach+1)+(i%8-4)*0.1f;
                    cloud[j]=x;cloud[j+1]=y;cloud[j+2]=(float)Math.Sqrt(1-x*x-y*y);cloud[j+3]=radius;
                    cloud[j+4]=0.0001f;cloud[j+7]=i%5-2;cloud[j+8]=(i%4-2)*0.06f;
                    cloud[j+11]=height;cloud[j+12]=i%3-1;cloud[j+13]=ball?1:0;
                    cloud[j+14]=ball?0:(i%4)*0.08f;cloud[j+15]=i*0.537f;
                    cloud[j+16]=0.8f;cloud[j+17]=0.3f;cloud[j+18]=i%3==0?0.75f:0;cloud[j+19]=i%2*reach;
                }
                c.UpdateSubresource(b,nest);c.UpdateSubresource(cloud,input);
                if (splitAcrossFrames) {
                    CompareSplit(c,pass,tex,views,staging,full,clipped,vs,ps,probe,batch,level,since,half,reach,R,covered,ref maps,ref nonempty);
                    continue;
                }
                for(int start=0;start<(level<2?14:7);start+=7) {
                    c.UpdateSubresource(new float[]{since,half,reach,N,level,2*half/N,start,0,1,0,0,1,0,0,0,0,0,0,R,0},pass);
                    var old = new byte[8][];
                    for(int version=0;version<2;version++) {
                        c.OutputMerger.SetRenderTargets((DepthStencilView)null,views);
                        for(int i=0;i<8;i++) c.ClearRenderTargetView(views[i],new Color(0,0,0,0));
                        c.VertexShader.Set(vs[version]);c.PixelShader.Set(probe);
                        c.DrawInstanced(4,Instances,0,0);
                        c.OutputMerger.ResetTargets();
                        byte[] cov = Read(c,tex[0],staging);
                        for(int i=1;i<cov.Length;i+=8) if(cov[i]!=0) covered[version]++;
                        c.OutputMerger.SetRenderTargets((DepthStencilView)null,views);
                        for(int i=0;i<7;i++) c.ClearRenderTargetView(views[i],new Color(-12000,-12000,-12000,-12000));
                        c.ClearRenderTargetView(views[7],new Color(0,0,0,0));
                        c.PixelShader.Set(ps[version]);c.DrawInstanced(4,Instances,0,0);
                        c.OutputMerger.ResetTargets();
                        for(int i=0;i<8;i++) {
                            byte[] pix=Read(c,tex[i],staging);
                            if(version==0) {old[i]=pix;continue;}
                            for(int j=0;j<pix.Length;j++) {
                                if(pix[j]!=old[i][j]) throw new Exception("Difference in batch "+batch+", start "+start+", target "+i+", byte "+j);
                                if(i==7 && pix[j]!=0) nonempty++;
                            }
                            maps++;
                        }
                    }
                }
            }
            if(nonempty==0||covered[1]==0) throw new Exception("Missing coverage");
            if(pixelOnly ? covered[1]!=covered[0] : covered[1]>=covered[0])
                throw new Exception(pixelOnly ? "Vertex coverage changed" : "No pixels skipped");
            Console.WriteLine("Matched {0} targets, {1} nonzero metadata bytes. Synthetic quad coverage {2} -> {3} pixels",maps,nonempty,covered[0],covered[1]);
            if (splitAcrossFrames) Console.WriteLine("Both scissored halves matched, including the midpoint clear region and shared metadata.");
            c.ClearState();
            if (clipped != null) clipped.Dispose();
            full.Dispose();
        }
    }
}
'@
[DomeCheck]::Run((Resolve-Path -LiteralPath $Before).Path,(Resolve-Path -LiteralPath $After).Path,[bool]($PixelOnly -or $SplitAcrossFrames),[bool]$SplitAcrossFrames)
