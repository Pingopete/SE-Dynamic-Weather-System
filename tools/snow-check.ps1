# Run in Windows PowerShell. Does not start audio, the game or a graphics device.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    [string]$Wave = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
public static class TestSnow {
    public static void Run(string bin,string path,string wav) {
        AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
            string file=Path.Combine(bin,new AssemblyName(e.Name).Name+".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        var a=Assembly.Load(File.ReadAllBytes(path));
        var state=a.GetType("WeatherSurfaces.WeatherState",true);
        var visor=a.GetType("WeatherSurfaces.Visor",true);
        var sound=a.GetType("WeatherSurfaces.LocalWeatherSound",true);
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        Action<string,object> set=(key,val)=>state.GetField(key,flags).SetValue(null,val);
        Action<bool,string> check=(yes,msg)=>{if(!yes)throw new Exception(msg); Console.WriteLine("Passed "+msg);};
        Func<float> local=()=>(float)state.GetProperty("LocalSnow",flags).GetValue(null);
        Func<float> run=()=>{
            object[] args={1f,0f,0f};
            visor.GetMethod("Tried",flags).Invoke(null,args);
            return (float)args[1];
        };
        set("TypeAuto",false);
        set("Type",0);
        set("_rainDriving",true);
        set("RainHere",0.25f);
        set("Intensity",0.95f);
        set("AirPressure",1f);
        set("IndoorsHere",false);
        check(local()==0.25f,"live snow ignores historical intensity");
        set("Type",2);
        check(local()==0f,"rain does not hiss as snow");
        Func<float> rain=()=>(float)state.GetProperty("LocalRain",flags).GetValue(null);
        Func<float,bool,float> gain=(air,open)=>(float)sound.GetMethod("RainGain",flags).Invoke(null,new object[]{rain(),air,open});
        set("RainVolume",0f);
        set("LocalRainVolume",1f);
        check(rain()==0.25f && gain(1,true)==0.175f,"local rain uses the current rate with general rain muted");
        set("RainHere",1f);
        check(gain(1,true)==0.7f && gain(0.5f,true)==0.35f && gain(1,false)==0f,"linear gain, air and overhead shelter");
        set("LocalRainVolume",0f);
        set("RainVolume",1f);
        var ambient=a.GetType("WeatherSurfaces.RainSound",true).GetProperty("Heard",flags);
        check(gain(1,true)==0f && (float)ambient.GetValue(null)>0f,"local mute leaves general rain audible");
        set("LocalRainVolume",1f);
        set("IndoorsHere",true);
        check(rain()==0f && (float)ambient.GetValue(null)>0f,"general rain alone indoors");
        set("IndoorsHere",false);
        set("AirPressure",0f);
        check(rain()==0f,"no local rain in vacuum");
        set("AirPressure",1f);
        set("Type",0);
        check(rain()==0f,"snow is not rain");
        set("Type",1);
        check(rain()==0f,"dust is not rain");
        set("Type",2);
        set("RainHere",0f);
        check(rain()==0f,"no rain tail from lingering storm strength");
        using(var stream=(Stream)sound.GetMethod("Recording",flags).Invoke(null,null)) {
            check(stream.Length==48000*4*10,"embedded ten-second stereo rain PCM");
            var bytes=new byte[stream.Length];
            stream.Position=0;
            check(stream.Read(bytes,0,bytes.Length)==bytes.Length,"recording survives decoder disposal");
            var samplesRain=new short[bytes.Length/2];
            Buffer.BlockCopy(bytes,0,samplesRain,0,bytes.Length);
            for(int ch=0;ch<2;ch++){
                double rainEnergy=0,step=0,overlap=0;
                int preceding=samplesRain[samplesRain.Length-2+ch];
                int jump=Math.Abs(samplesRain[ch]-preceding);
                for(int i=ch;i<samplesRain.Length;i+=2){
                    int v=samplesRain[i];
                    if(Math.Abs(v)>=32767)throw new Exception("clipped rain");
                    rainEnergy+=v*v;
                    if(i<48000*4)overlap+=v*v;
                    step+=(double)(v-preceding)*(v-preceding);
                    preceding=v;
                }
                check(rainEnergy>0 && Math.Abs(10*Math.Log10(5*overlap/rainEnergy))<0.5 &&
                      jump<4*Math.Sqrt(step/480000),"rain seam and overlap, channel "+ch);
            }
        }
        set("Intensity",0f);
        set("VisorAuto",true);
        set("VisorSnow",1f);
        set("FlakesAuto",false);
        set("FlakesHand",1f);
        check(run()>0.3f,"manual snow reaches automatic visor in clear weather");
        var grid=(float[])visor.GetField("SnowAt",flags).GetValue(null);
        check(Array.Exists(grid,x=>x>0),"landed snow has nonzero coverage");
        set("VisorSnow",0f);
        check(run()==0f && Array.TrueForAll(grid,x=>x==0f),"visor zero clears deposited snow");
        set("VisorSnow",1f);
        set("VisorAuto",false);
        set("VisorHand",0f);
        check(run()==0f,"separate visor override");
        set("VisorAuto",true);
        set("IndoorsHere",true);
        check(run()==0f,"interior");
        set("IndoorsHere",false);
        set("AirPressure",0f);
        check(run()==0f,"vacuum");
        set("AirPressure",1f);
        set("FlakesAuto",true);
        check(run()==0f,"return to automatic clear weather");
        var samples=(float[])sound.GetMethod("Noise",flags).Invoke(null,null);
        double sum=0, energy=0, cross=0;
        for(int i=0;i<samples.Length;i++) {
            sum+=samples[i]; energy+=samples[i]*samples[i];
            if((i&1)==1)cross+=samples[i]*samples[i-1];
        }
        check(Math.Abs(sum)<0.1 && Math.Abs(energy/samples.Length-1.0/3)<0.01 && Math.Abs(cross/energy)<0.01,
              "stereo noise mean, energy and channel independence");
        var follow=sound.GetMethod("Follow",flags);
        Func<float,float,float,float> ease=(v,t,d)=>(float)follow.Invoke(null,new object[]{v,t,d});
        float rise=ease(0,1,0.1f), tail=ease(1,0,0.3f);
        check(rise>0.94f && rise<1 && tail<0.045f && tail>0,"100 ms attack and 300 ms release levels");
        check(Math.Abs(rise-ease(ease(0,1,0.05f),1,0.05f))<1e-5,"frame-rate independent envelope");
        if(wav.Length>0) {
            int rate=(int)sound.GetField("Rate",flags).GetRawConstantValue();
            using(var writer=new BinaryWriter(File.Create(wav))) {
                int bytes=samples.Length*2;
                writer.Write("RIFF".ToCharArray());writer.Write(36+bytes);writer.Write("WAVEfmt ".ToCharArray());
                writer.Write(16);writer.Write((short)1);writer.Write((short)2);writer.Write(rate);
                writer.Write(rate*4);writer.Write((short)4);writer.Write((short)16);
                writer.Write("data".ToCharArray());writer.Write(bytes);
                foreach(float sample in samples)writer.Write((short)(sample*0.075*0.4*32767));
            }
        }
    }
}
'@
[TestSnow]::Run($GameBin,(Resolve-Path -LiteralPath $PluginDll).Path,$Wave)
Write-Output 'SNOW CHECK PASSED'
