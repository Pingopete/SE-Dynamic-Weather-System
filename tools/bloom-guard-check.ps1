# Run the installed game's bloom shaders on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1), without loading a world or editing game files.
param(
    [string]$PreviousDll = "",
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
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using Buffer = SharpDX.Direct3D11.Buffer;

public static class BloomGuardCheck {
    const int W=3840,H=2160;
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static Assembly logic;
    static string shaders;
    static Device gpu;
    static DeviceContext ctx;
    static PixelShader down,up,resolve;
    static readonly ShaderMacro[] Normal=new ShaderMacro[0], Anti={new ShaderMacro("BLOOM_ANTIFLICKER",1)};
    static object Make(string type, params object[] args) {
        return Activator.CreateInstance(logic.GetType("WeatherSurfaces.ShaderOverride+"+type,true),All,null,args,null);
    }
    static PixelShader Stock(string name,ShaderMacro[] macros) {
        string file=Path.Combine(shaders,@"Postprocess\Bloom\"+name+".hlsl");
        using(var include=(Include)Make("IncludeHandler",file,null,shaders))
        using(var data=ShaderBytecode.Compile(File.ReadAllText(file),"__pixel_shader","ps_5_0",
            ShaderFlags.None,EffectFlags.None,macros,include,file))return new PixelShader(gpu,data.Bytecode);
    }
    static byte[] Lookup(string file,ShaderMacro[] macros,string profile,bool hit) {
        var method=logic.GetType("WeatherSurfaces.ShaderMemo").GetMethod("Prefix",All);
        object[] args={file,false,new object[]{file,macros,profile,"check",false},null};
        bool useGame=(bool)method.Invoke(null,args);
        byte[] code=args[3] as byte[];
        if (hit==useGame || hit!=(code!=null))throw new Exception("Unexpected shader selection for "+file+" "+profile);
        return code;
    }
    static Texture2D Surface(int w,int h,Format format=Format.R11G11B10_Float,bool cpu=false) {
        return new Texture2D(gpu,new Texture2DDescription {
            Width=w, Height=h, ArraySize=1, MipLevels=1, Format=format, SampleDescription=new SampleDescription(1,0),
            Usage=cpu?ResourceUsage.Staging:ResourceUsage.Default,
            BindFlags=cpu?BindFlags.None:(BindFlags.RenderTarget|BindFlags.ShaderResource),
            CpuAccessFlags=cpu?CpuAccessFlags.Read:CpuAccessFlags.None
        });
    }
    static void Blit(Texture2D input,Texture2D output,PixelShader shader,Texture2D add=null) {
        using(var rt=new RenderTargetView(gpu,output))
        using(var src=new ShaderResourceView(gpu,input))
        using(var sum=add==null?null:new ShaderResourceView(gpu,add)){
            ctx.Rasterizer.SetViewport(0,0,output.Description.Width,output.Description.Height);
            ctx.OutputMerger.SetRenderTargets(rt);
            ctx.PixelShader.Set(shader);
            ctx.PixelShader.SetShaderResource(0,src);
            ctx.PixelShader.SetShaderResource(1,sum);
            ctx.Draw(3,0);
            ctx.OutputMerger.ResetTargets();
            ctx.PixelShader.SetShaderResource(0,null);
            ctx.PixelShader.SetShaderResource(1,null);
        }
    }
    static int[] Read(Texture2D image) {
        int w=image.Description.Width,h=image.Description.Height;
        var result=new int[w*h];
        using(var copy=Surface(w,h,image.Description.Format,true)) {
            ctx.CopyResource(image,copy);
            var data=ctx.MapSubresource(copy,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
            try { for(int y=0;y<h;y++) Marshal.Copy(IntPtr.Add(data.DataPointer,y*data.RowPitch),result,y*w,w); }
            finally { ctx.UnmapSubresource(copy,0); }
        }
        return result;
    }
    static int[] Chain(Texture2D scene,PixelShader pre) {
        var levels=new Texture2D[8];
        try {
            levels[0]=Surface(W,H);
            Blit(scene,levels[0],pre);
            for(int k=1;k<levels.Length;k++){
                levels[k]=Surface(W>>k,H>>k);
                Blit(levels[k-1],levels[k],down);
            }
            for(int k=levels.Length-2;k>=1;k--){
                using(var old=levels[k]){
                    levels[k]=Surface(W>>k,H>>k);
                    Blit(levels[k+1],levels[k],up,old);
                }
            }
            // Linear sampling back onto the 4K grid isolates the bloom contribution.
            Blit(levels[1],levels[0],resolve);
            return Read(levels[0]);
        } finally { foreach(var tex in levels)if(tex!=null)tex.Dispose(); }
    }
    static int Report(string label,int[] data) {
        int n=0,left=W,right=-1,first=H,last=-1,topLeft=W,topRight=-1;
        for(int i=0;i<data.Length;i++) {
            uint p=(uint)data[i];
            if((p&0x7c0u)!=0x7c0u && (p&(0x7c0u<<11))!=(0x7c0u<<11) && (p&(0x3e0u<<22))!=(0x3e0u<<22))continue;
            int x=i%W,y=i/W;
            ++n;left=Math.Min(x,left);right=Math.Max(x,right);
            first=Math.Min(y,first);last=Math.Max(y,last);
            if(y==first){topLeft=Math.Min(x,topLeft);topRight=Math.Max(x,topRight);}
        }
        Console.WriteLine("{0} invalid 4K pixels = {1}{2}",label,n,n==0?"":String.Format(
            ", bounds x={0}..{1} y={2}..{3} top edge={4}..{5}",
            left,right,first,last,topLeft,topRight));
        if(n>0) {
            int dx=label.Contains("+128")?128:0;
            if(Math.Abs(left-1797-dx)>4 || Math.Abs(right-2939-dx)>4 || Math.Abs(first-388)>4 ||
               Math.Abs(last-1515)>4 || Math.Abs(topLeft-2049-dx)>4 || Math.Abs(topRight-2687-dx)>4)
                throw new Exception("4K footprint differs from the observed octagon");
        }
        return n;
    }
    static void CheckVariant(Texture2D input,ShaderMacro[] macros,string file) {
        string label=macros.Length==0?"Normal":"Anti";
        using(var game=Stock("PreFilter",macros))
        using(var guarded=new PixelShader(gpu,Lookup(file,macros,"ps_5_0",true))) {
            // Gradient and finite highlight in a normal scene, followed by an isolated fault.
            var values=new uint[W*H];
            for(int i=0;i<values.Length;i++) {
                uint a=(uint)(0x300+(i%W)*0x130/W);
                values[i]=a|(a<<11)|((a>>1)<<22);
            }
            int spot=950*W+2368;
            values[spot]=0x600u|(0x600u<<11)|(0x300u<<22);
            ctx.UpdateSubresource(values,input,0,4*W);
            var reference=Chain(input,game);
            var actual=Chain(input,guarded);
            if(actual[actual.Length-1]==0 || actual[0]==actual[actual.Length-1])throw new Exception("Missing image "+actual[0]+" "+actual[actual.Length-1]);
            for(int i=0;i<actual.Length;i++)if(reference[i]!=actual[i])throw new Exception("Ordinary bloom changed");
            Console.WriteLine("{0} all {1} packed normal-scene pixels identical",label,actual.Length);
            // A median-filtered variant needs neighboring invalid pixels to survive the filter.
            int radius=macros.Length==0?0:1;
            for(int y=-radius;y<=radius;y++)for(int x=-radius;x<=radius;x++)
                values[spot+x+y*W]=0x7e0u|(0x7e0u<<11)|(0x3f0u<<22);
            ctx.UpdateSubresource(values,input,0,4*W);
            if(Report(label+" stock NaN",Chain(input,game))<1000)throw new Exception("Positive control failed");
            if(Report(label+" guarded NaN",Chain(input,guarded))!=0)throw new Exception("Poison escaped");
            for(int y=-radius;y<=radius;y++)for(int x=-radius;x<=radius;x++){
                values[spot+x+y*W]=0;
                values[spot+x+y*W+128]=0x7c0u|(0x7c0u<<11)|(0x3e0u<<22);
            }
            ctx.UpdateSubresource(values,input,0,4*W);
            if(Report(label+" stock Inf +128",Chain(input,game))<1000)throw new Exception("Infinity control failed");
            if(Report(label+" guarded Inf +128",Chain(input,guarded))!=0)throw new Exception("Infinity escaped");
            using(var output=Surface(W,H)){
                for(int y=-2;y<=2;y++)for(int x=-2;x<=2;x++)
                    values[spot+x+y*W]=0x7bfu|(0x7bfu<<11)|(0x3dfu<<22);
                ctx.UpdateSubresource(values,input,0,4*W);
                Blit(input,output,guarded);
                uint peak=(uint)Read(output)[spot];
                if(peak!=(0x6c0u|(0x6c0u<<11)|(0x360u<<22)))throw new Exception("Unexpected finite peak "+peak.ToString("X8"));
            }
        }
    }
    // The visor reads a 7x4 coarse level when evaluating glare at 4K. Inject one
    // invalid texel at this level while keeping the full-resolution world clean.
    static PixelShader Glass(Assembly a) {
        string src=(string)a.GetType("WeatherSurfaces.Visor",true).GetField("ShaderSource",All).GetRawConstantValue();
        using(var data=ShaderBytecode.Compile(src,"PSGlass","ps_5_0"))return new PixelShader(gpu,data.Bytecode);
    }
    static void CheckGlass(string previous,SamplerState sampler) {
        var desc=new Texture2DDescription {
            Width=W, Height=H, ArraySize=1, MipLevels=10, Format=Format.R11G11B10_Float,
            SampleDescription=new SampleDescription(1,0), Usage=ResourceUsage.Default, BindFlags=BindFlags.ShaderResource
        };
        float[] fields=new float[48];
        fields[0]=1.6f;fields[1]=0.9f;fields[2]=0.20f;
        fields[10]=fields[16]=fields[20]=fields[26]=1; // mips, grime, no final distortion, wear scale
        using(var visor=Buffer.Create(gpu,BindFlags.ConstantBuffer,fields))
        using(var before=Glass(Assembly.Load(File.ReadAllBytes(previous))))
        using(var after=Glass(logic))
        using(var image=new Texture2D(gpu,desc))
        using(var patch=Surface(1,1))
        using(var wear=new ShaderResourceView(gpu,patch))
        using(var output=Surface(W,H)) {
            const uint one=0x3c0u|(0x3c0u<<11)|(0x1e0u<<22);
            ctx.UpdateSubresource(new uint[]{one},patch,0,4);
            for(int k=0;k<=9;k++){
                uint[] data=new uint[(W>>k)*(H>>k)];
                for(int i=0;i<data.Length;i++)data[i]=one;
                if(k==9)data[11]=0x7e0u|(0x7e0u<<11)|(0x3f0u<<22);
                ctx.UpdateSubresource(data,image,k,4*(W>>k));
            }
            ctx.PixelShader.SetConstantBuffer(0,visor);
            ctx.PixelShader.SetSampler(0,sampler);
            ctx.PixelShader.SetSampler(1,sampler);
            ctx.PixelShader.SetShaderResource(2,wear);
            ctx.PixelShader.SetShaderResource(3,wear);
            Blit(image,output,before);
            int[] reference=Read(output);
            Blit(image,output,after);
            int[] actual=Read(output);
            int bad=0,left=W,right=0,first=H,last=0;
            if(reference[0]==0 || reference[0]!=actual[0])throw new Exception("Visor reference failed");
            for(int i=0;i<reference.Length;i++){
                if(actual[i]!=reference[0])throw new Exception("Guarded visor differs from clean scene");
                uint p=(uint)reference[i];
                if((p&0x7c0u)!=0x7c0u)continue;
                ++bad;
                left=Math.Min(left,i%W);right=Math.Max(right,i%W);
                first=Math.Min(first,i/W);last=Math.Max(last,i/W);
            }
            Console.WriteLine("4K visor before = {0} invalid pixels, x={1}..{2} y={3}..{4}, after = 0",bad,left,right,first,last);
            if(bad<100000)throw new Exception("Visor positive control failed");
        }
    }
    public static void Run(string path,string bin,string previous) {
        AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
            string dep=Path.Combine(bin,new AssemblyName(e.Name).Name+".dll");
            return File.Exists(dep)?Assembly.LoadFrom(dep):null;
        };
        logic=Assembly.Load(File.ReadAllBytes(path));
        shaders=Path.GetFullPath(Path.Combine(bin,@"..\Content\Shaders"));
        string file=Path.Combine(shaders,"Postprocess/Bloom/PreFilter.hlsl");
        var memo=logic.GetType("WeatherSurfaces.ShaderMemo",true);
        var active=logic.GetType("WeatherSurfaces.ShaderInstaller",true).GetProperty("Active",All);
        memo.GetField("_bloom",All).SetValue(null,Make("BloomPair",shaders));
        Lookup(file,Normal,"ps_5_0",false);
        active.SetValue(null,true,null);
        Lookup(file,Normal,"vs_5_0",false);
        Lookup(file+"x",Normal,"ps_5_0",false);
        Lookup(file.Replace("Bloom","Other"),Anti,"ps_5_0",false);
        Lookup(file,new[]{new ShaderMacro("BLOOM_ANTIFLICKER",0)},"ps_5_0",false);
        Lookup(file,new[]{new ShaderMacro("UNKNOWN",1)},"ps_5_0",false);
        Lookup(file,null,"ps_5_0",true);
        const string vs="struct V{float4 p:SV_Position;float2 uv:TEXCOORD0;}; V VS(uint i:SV_VertexID){V v;v.uv=float2((i<<1)&2,i&2);v.p=float4(v.uv*float2(2,-2)+float2(-1,1),0.5,1);return v;}";
        const string sample="Texture2D source:register(t0);SamplerState linearSampler:register(s2);float4 PS(float4 p:SV_Position,float2 uv:TEXCOORD0):SV_Target{return source.Sample(linearSampler,uv);}";
        var frame=new float[16384];
        for(int i=0;i<frame.Length;i++)frame[i]=1;
        using(gpu=new Device(Environment.GetEnvironmentVariable("WS_CHECK_CARD")=="1" ? DriverType.Hardware : DriverType.Warp,DeviceCreationFlags.None))
        using(ctx=gpu.ImmediateContext)
        using(var code=ShaderBytecode.Compile(vs,"VS","vs_5_0"))
        using(var vertex=new VertexShader(gpu,code.Bytecode))
        using(var sampler=new SamplerState(gpu,new SamplerStateDescription {
            AddressU=TextureAddressMode.Clamp,AddressV=TextureAddressMode.Clamp,AddressW=TextureAddressMode.Clamp,
            Filter=Filter.MinMagMipLinear, MaximumLod=100, MaximumAnisotropy=1,ComparisonFunction=Comparison.Never
        }))
        using(var constants=Buffer.Create(gpu,BindFlags.ConstantBuffer,frame))
        using(var exp=Surface(1,1,Format.R32G32_Float))
        using(var exposure=new ShaderResourceView(gpu,exp))
        using(var scene=Surface(W,H))
        using(var finish=ShaderBytecode.Compile(sample,"PS","ps_5_0"))
        using(resolve=new PixelShader(gpu,finish.Bytecode))
        using(down=Stock("DownsampleBlur",Normal))
        using(up=Stock("UpsampleBlur",Normal)) {
            ctx.InputAssembler.PrimitiveTopology=PrimitiveTopology.TriangleList;
            ctx.VertexShader.Set(vertex);
            ctx.UpdateSubresource(new float[]{0,0},exp,0,8);
            ctx.PixelShader.SetShaderResource(3,exposure);
            ctx.PixelShader.SetConstantBuffer(0,constants);
            ctx.PixelShader.SetSampler(2,sampler);
            CheckVariant(scene,Normal,file);
            CheckVariant(scene,Anti,file);
            if(!String.IsNullOrEmpty(previous))CheckGlass(previous,sampler);
            ctx.ClearState();
        }
    }
}
'@
if ($PreviousDll) { $PreviousDll=(Resolve-Path -LiteralPath $PreviousDll).Path }
[BloomGuardCheck]::Run((Resolve-Path -LiteralPath $PluginDll).Path,(Resolve-Path -LiteralPath $GameBin).Path,$PreviousDll)
Write-Output 'Bloom selection, 4K cascades and peak guard passed.'
