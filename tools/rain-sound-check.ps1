# Offline check of the rain heard at the character's own place (LocalWeatherSound.cs): which of the two voices plays where
# (out in it, under a roof, in a sealed room, in a sealed or an open cockpit, no rain, no air), how loud, how the two change
# places (half a second, equal power, either way), and that both recordings load as the loops they should be.
# Run in Windows PowerShell after building. Does not start audio, the game or a graphics device.
# The last line is RAIN SOUND CHECK PASSED, or the fault.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64'
)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
public static class TestRainSound {
    public static void Run(string bin,string path) {
        AppDomain.CurrentDomain.AssemblyResolve += (s,e) => {
            string file=Path.Combine(bin,new AssemblyName(e.Name).Name+".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        Go(path);       // (it has the game's own vectors in it, which are found only by what stands above)
    }
    static void Go(string path) {
        var a=Assembly.Load(File.ReadAllBytes(path));
        var state=a.GetType("WeatherSurfaces.WeatherState",true);
        var sound=a.GetType("WeatherSurfaces.LocalWeatherSound",true);
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        Action<string,object> set=(key,val)=>state.GetField(key,flags).SetValue(null,val);
        Action<bool,string> check=(yes,msg)=>{if(!yes)throw new Exception(msg); Console.WriteLine("Passed "+msg);};
        Func<string,MethodInfo> method=name=>{var m=sound.GetMethod(name,flags); if(m==null)throw new Exception("this build has no LocalWeatherSound."+name); return m;};
        Func<string,float> number=name=>(float)state.GetProperty(name,flags).GetValue(null);

        // ---- how hard it rains outside, whatever is overhead ----
        set("TypeAuto",false); set("Type",2); set("_rainDriving",true); set("RainHere",0.5f); set("Intensity",0.9f);
        set("AirPressure",1f); set("IndoorsHere",false); set("LocalRainVolume",1f); set("InteriorRainVolume",1f);
        check(number("LocalRain")==0.5f && number("RainOutside")==0.5f,"in the open the rate outside is the local rain's");
        set("IndoorsHere",true);
        check(number("LocalRain")==0f && number("RainOutside")==0.5f,"in a sealed room nothing lands, and the rate outside is still known");
        set("AirPressure",0f);
        check(number("RainOutside")==0f,"no rain outside where there is no air");
        set("AirPressure",1f); set("Type",0);
        check(number("RainOutside")==0f,"snow is not rain, indoors either");
        set("Type",2); set("IndoorsHere",false);

        // ---- which voice ----
        var place=method("Place"); var seat=method("SeatKeepsOut");
        Func<float,float,bool,bool,bool,int> at=(rate,air,room,cockpit,sky)=>(int)place.Invoke(null,new object[]{rate,air,room,cockpit,sky});
        Func<bool,bool,bool> keeps=(flies,closed)=>(bool)seat.Invoke(null,new object[]{flies,closed});
        check(at(0.5f,1,false,false,true)==1,"out in the open: the rain lands (local voice)");
        check(at(0.5f,1,false,false,false)==2,"under a roof, not sealed: under cover (interior voice)");
        check(at(0.5f,1,true,false,false)==2 && at(0.5f,1,true,false,true)==2,"in a sealed room: under cover, whatever the ray upward says");
        check(keeps(true,true) && at(0.5f,1,false,keeps(true,true),true)==2,"seated in a closed cockpit that flies the ship: under cover though the ray upward finds nothing");
        check(!keeps(true,false) && at(0.5f,1,false,keeps(true,false),true)==1 && at(0.5f,1,false,keeps(true,false),false)==2,"an open cockpit goes by what is overhead");
        check(!keeps(false,true) && !keeps(false,false),"a seat that cannot fly the ship is never taken for sealed");
        check(at(0f,1,false,false,true)==0 && at(0f,1,true,true,false)==0,"no rain there: nothing, in the open or under cover");
        check(at(0.5f,0f,false,false,true)==0 && at(0.5f,0.05f,true,false,false)==0,"no air: nothing");

        // ---- how loud ----
        var gainOf=method("RainGain"); var insideOf=method("InteriorGain");
        Func<float,float,bool,float> gain=(rate,air,on)=>(float)gainOf.Invoke(null,new object[]{rate,air,on});
        Func<float,float,bool,float> inside=(rate,air,on)=>(float)insideOf.Invoke(null,new object[]{rate,air,on});
        check(inside(0.5f,1,true)==gain(0.5f,1,true) && gain(0.5f,1,true)==0.35f && inside(0.5f,0.5f,true)==0.175f && inside(1f,1,true)==0.7f,
              "the interior voice has the local voice's scale: setting, air and rate");
        check(inside(0.5f,1,false)==0f,"no interior voice where the player is not under cover");
        set("InteriorRainVolume",0.5f);
        check(inside(0.5f,1,true)==0.175f && gain(0.5f,1,true)==0.35f,"the interior setting scales the interior voice alone");
        set("InteriorRainVolume",0f);
        check(inside(0.5f,1,true)==0f && gain(0.5f,1,true)==0.35f,"interior setting zero mutes the interior voice alone");
        set("InteriorRainVolume",1f); set("LocalRainVolume",0f);
        check(inside(0.5f,1,true)==0f && gain(0.5f,1,true)==0f,"local rain setting zero mutes both");
        set("LocalRainVolume",1f);

        // ---- the two changing places ----
        var mixOf=method("RainMix");
        float seconds=(float)sound.GetField("SwitchSeconds",flags).GetRawConstantValue();
        check(seconds==0.5f,"the switch takes half a second");
        float level=0f,mix=0f,local=0f,interior=0f;
        Action<float,float,int,float> step=(rate,air,where,dt)=>{
            object[] args={level,mix,rate,air,where,dt,0f,0f};
            mixOf.Invoke(null,args);
            level=(float)args[0]; mix=(float)args[1]; local=(float)args[6]; interior=(float)args[7];
        };
        Func<float,float,float> settle=(rate,air)=>{ for(int i=0;i<120;i++) step(rate,air,1,1f/60f); return local; };
        check(Math.Abs(settle(0.5f,1f)-0.35f)<1e-4 && interior==0f && mix==0f,"steady in the open: the local voice at its gain, the interior voice silent");
        foreach(float fps in new[]{30f,60f,144f}) {
            level=mix=0f; settle(0.5f,1f);
            float took=0f, least=1f, most=0f; bool both=false, order=true; float was=local;
            while(local>0f && took<2f) {
                step(0.5f,1f,2,1f/fps); took+=1f/fps;
                float power=(local*local+interior*interior)/(level*level);
                least=Math.Min(least,power); most=Math.Max(most,power);
                both|=local>0.05f && interior>0.05f;
                order&=local<=was; was=local;
            }
            check(Math.Abs(took-seconds)<=1.5f/fps && Math.Abs(interior-0.35f)<1e-4 && mix==1f,"into cover at "+fps+" frames a second: the local voice is gone and the interior voice full after "+took.ToString("0.000")+" s");
            check(least>0.9999f && most<1.0001f && both && order,"equal power all the way (the two voices' power adds up to "+least.ToString("0.0000")+" to "+most.ToString("0.0000")+" of the level's), both sounding on the way");
            took=0f; least=1f; most=0f;
            while(interior>0f && took<2f) {
                step(0.5f,1f,1,1f/fps); took+=1f/fps;
                float power=(local*local+interior*interior)/(level*level);
                least=Math.Min(least,power); most=Math.Max(most,power);
            }
            check(Math.Abs(took-seconds)<=1.5f/fps && Math.Abs(local-0.35f)<1e-4 && mix==0f && least>0.9999f && most<1.0001f,"and back out at "+fps+" frames a second: "+took.ToString("0.000")+" s, equal power");
        }
        // half way through, turned back: no jump, and it takes as long back as it had gone
        level=mix=0f; settle(0.5f,1f);
        for(int i=0;i<15;i++) step(0.5f,1f,2,1f/60f);
        float halfLocal=local, halfInterior=interior;
        check(Math.Abs(mix-0.5f)<1e-4 && Math.Abs(halfLocal-halfInterior)<1e-4 && Math.Abs(halfLocal-0.35f*0.70711f)<1e-4,"half way both voices are 3 dB down");
        step(0.5f,1f,1,1f/60f);
        check(Math.Abs(local-halfLocal)<0.02f && Math.Abs(interior-halfInterior)<0.02f,"turning back half way makes no jump");
        for(int i=0;i<15;i++) step(0.5f,1f,1,1f/60f);   // a frame over, for the rounding of sixty small steps
        check(mix==0f && interior==0f,"and is back in a quarter of a second (to within a frame)");
        // rain that begins with the player already under cover
        level=mix=0f; float heardLocal=0f;
        for(int i=0;i<60;i++){ step(0.5f,1f,2,1f/60f); heardLocal=Math.Max(heardLocal,local); }
        check(heardLocal==0f && Math.Abs(interior-0.35f)<1e-4,"rain that begins over a roof begins as the interior sound, with nothing of the local one");
        // the rain stops while under cover: dies away as the interior sound, then silence
        heardLocal=0f; float last=interior; bool falling=true;
        for(int i=0;i<120;i++){ step(0f,1f,0,1f/60f); heardLocal=Math.Max(heardLocal,local); falling&=interior<=last; last=interior; }
        check(heardLocal==0f && falling && interior==0f && level==0f,"when the rain stops the interior sound dies away to nothing, and no local sound is heard");
        // the rain stops in the open and comes back under cover
        level=mix=0f; settle(0.5f,1f);
        for(int i=0;i<120;i++) step(0f,1f,0,1f/60f);
        check(local==0f && interior==0f && level==0f,"no rain: silence");
        step(0.5f,1f,2,1f/60f);
        check(local==0f && interior>0f,"and it comes back as what the place now calls for");
        // the interior setting through the mix
        set("InteriorRainVolume",0.5f);
        level=mix=0f; for(int i=0;i<120;i++) step(0.5f,1f,2,1f/60f);
        check(Math.Abs(interior-0.175f)<1e-4 && Math.Abs(interior-inside(0.5f,1f,true))<1e-4,"under cover the interior voice settles at the interior gain");
        set("InteriorRainVolume",1f);
        // thin air
        level=mix=0f; for(int i=0;i<120;i++) step(1f,0.25f,2,1f/60f);
        check(Math.Abs(interior-0.175f)<1e-4,"thin air quietens the interior voice as it does the local one");

        // ---- the general rain round the camera, seated in a sealed cockpit ----
        var heard=a.GetType("WeatherSurfaces.RainSound",true).GetProperty("Heard",flags);
        var seated=sound.GetProperty("InSealedSeat",flags);
        set("RainVolume",1f); set("Intensity",0.8f);
        float open=(float)heard.GetValue(null);
        set("IndoorsHere",true); float indoors=(float)heard.GetValue(null); set("IndoorsHere",false);
        seated.SetValue(null,true); float inSeat=(float)heard.GetValue(null); seated.SetValue(null,false);
        check(open>0f && indoors<open && inSeat==indoors && (float)heard.GetValue(null)==open,"the general rain is heard from a sealed cockpit as from a sealed room");

        // ---- the interior voice and the gusts ----
        var evened=method("Evened"); var swells=method("Swells");
        float even=0f; even=(float)evened.Invoke(null,new object[]{even,0.6f,1f/60f});
        check(even==0.6f,"rain that has only begun to be heard is taken as it is");
        float lowest=9f, highest=0f;
        for(int i=0;i<3600;i++){ even=(float)evened.Invoke(null,new object[]{even,0.6f*(1f+0.9f*(float)Math.Sin(i/60.0*2)),1f/60f}); if(i>1200){lowest=Math.Min(lowest,even);highest=Math.Max(highest,even);} }
        check(highest-lowest<0.12f,"the rain rate's own gusts are evened out before the interior voice ("+lowest.ToString("0.000")+" to "+highest.ToString("0.000")+" of 0.06 to 1.14)");
        for(int i=0;i<3600;i++) even=(float)evened.Invoke(null,new object[]{even,0f,1f/60f});
        check(even==0f,"and when the rain is over it ends");
        var gusts=a.GetType("WeatherSurfaces.Gusts",true);
        var up=new VRageMath.Vector3(0,1,0);
        double slowly=(float)sound.GetField("SwellSeconds",flags).GetRawConstantValue();
        // WS_SWELLS: a file for the swell of each frame at 12 m/s, decibels, to make a recording with (three minutes, 60 a second).
        string keep=Environment.GetEnvironmentVariable("WS_SWELLS"); var kept=new System.Text.StringBuilder();
        foreach(float speed in new[]{4f,12f,25f}) foreach(float set2 in new[]{1f,3f}) {
            var head=new VRageMath.Vector3D(1234,60000,-777); var wind=new VRageMath.Vector3(speed,0,0);
            double sum=0,sq=0,lo=99,hi=-99,eased=0,quick=0,was=0; int n=0,turns=0; bool upward=false;
            for(int i=0;i<60*180;i++){
                double t=i/60.0;
                gusts.GetMethod("Put",flags).Invoke(null,new object[]{new VRageMath.Vector3D(speed*t,0,0),1f});
                gusts.GetMethod("PutSmall",flags).Invoke(null,new object[]{head,wind,up,t,1f,true});
                float db=(float)swells.Invoke(null,new object[]{head,1f,1f,set2});
                eased+=(db-eased)*(1-Math.Exp(-1/60.0/slowly)); if(speed==12f && set2==1f) kept.Append(eased.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture)).Append('\n'); if(i<120){was=eased;continue;}
                sum+=eased; sq+=eased*eased; lo=Math.Min(lo,eased); hi=Math.Max(hi,eased); n++;
                quick=Math.Max(quick,Math.Abs(eased-was)*60); if(eased>was!=upward){upward=!upward;turns++;} was=eased;
            }
            double mean=sum/n, sd=Math.Sqrt(sq/n-mean*mean);
            Console.WriteLine("  wind "+speed+" m/s, slider "+set2+": mean "+mean.ToString("+0.00;-0.00")+" dB, usual "+sd.ToString("0.00")+", from "+lo.ToString("0.0")+" to "+hi.ToString("+0.0;-0.0")+", at most "+quick.ToString("0.0")+" dB a second, a rise or fall each "+(180.0/turns).ToString("0.0")+" s");
            if(set2==1f) check(Math.Abs(mean)<0.8 && sd>0.4 && sd<1.8 && lo>=-4.6 && hi<=4.6,"the swell of the gusts is heard and is gentle");
        }
        if(!string.IsNullOrEmpty(keep)) File.WriteAllText(keep,kept.ToString());
        // Three recordings to choose from: from one to another, and to the third before that has ended.
        var shared=method("Shared"); var shares=new float[]{1f,0f,0f}; bool sharesWhole=true; float stepMost=0f;
        for(int f=0;f<90;f++) {
            var wasShares=(float[])shares.Clone(); shared.Invoke(null,new object[]{shares,f<15?1:2,1f/30f});
            float allShares=0f; for(int i=0;i<3;i++) { allShares+=shares[i]; stepMost=Math.Max(stepMost,Math.Abs(shares[i]-wasShares[i])); if(shares[i]<0f) sharesWhole=false; }
            if(Math.Abs(allShares-1f)>1e-5f) sharesWhole=false;
        }
        check(sharesWhole && stepMost<=1f/30f+1e-5f && shares[2]==1f && shares[0]==0f && shares[1]==0f,"changing between the three recordings, also half way through a change: no step and nothing left playing");
        check((float)swells.Invoke(null,new object[]{new VRageMath.Vector3D(1,2,3),1f,1f,0f})==0f && (float)swells.Invoke(null,new object[]{new VRageMath.Vector3D(1,2,3),0f,1f,1f})==0f,"slider at 0, or no gusts: as even as the recording");

        // ---- the recordings ----
        foreach(var which in new[]{new object[]{"Recording",10,2.0},new object[]{"InteriorRecording",59.2,3.0},new object[]{"InteriorDryRecording",59.2,3.0},new object[]{"InteriorDry2Recording",52.00,3.0}}) {
            double length=Convert.ToDouble(which[1]); double overlap=(double)which[2];
            using(var stream=(Stream)method((string)which[0]).Invoke(null,null)) {
                check(stream.Length==4L*(long)Math.Round(48000.0*length),which[0]+": embedded "+length+" s of 48 kHz stereo PCM16");
                var bytes=new byte[stream.Length];
                stream.Position=0;
                check(stream.Read(bytes,0,bytes.Length)==bytes.Length,which[0]+": survives the decoder's disposal");
                var samples=new short[bytes.Length/2];
                Buffer.BlockCopy(bytes,0,samples,0,bytes.Length);
                int frames=samples.Length/2, across=(int)(overlap*48000);
                for(int ch=0;ch<2;ch++){
                    double energy=0,stepPower=0,joined=0,sum=0;
                    int before=samples[samples.Length-2+ch];
                    int jump=Math.Abs(samples[ch]-before);
                    for(int i=ch;i<samples.Length;i+=2){
                        int v=samples[i];
                        if(Math.Abs(v)>=32767)throw new Exception("clipped");
                        energy+=(double)v*v; sum+=v;
                        if(i<across*2)joined+=(double)v*v;
                        stepPower+=(double)(v-before)*(v-before);
                        before=v;
                    }
                    double level2=10*Math.Log10(joined/across/(energy/frames));
                    check(energy>0 && Math.Abs(level2)<0.5 && jump<3*Math.Sqrt(stepPower/frames) && Math.Abs(sum/frames)<1,
                          which[0]+" channel "+ch+": the overlap is "+level2.ToString("+0.00;-0.00")+" dB against the whole, the step at the wrap "+jump+" against an rms step of "+Math.Sqrt(stepPower/frames).ToString("0")+", no DC");
                }
            }
        }
    }
}
'@ -ReferencedAssemblies (Join-Path $GameBin 'VRage.Math.dll'), 'System.Core', ([Reflection.Assembly]::Load('netstandard, Version=2.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51').Location)
try { [TestRainSound]::Run($GameBin,(Resolve-Path -LiteralPath $PluginDll).Path) }
catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; Write-Output ("RAIN SOUND CHECK FAILED: " + $e.Message); exit 1 }
Write-Output 'RAIN SOUND CHECK PASSED'
