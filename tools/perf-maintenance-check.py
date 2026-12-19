#!/usr/bin/env python3
"""Portable checks: actual Settings.cs with fixture definitions, and actual rain lifetime methods
with disposable stand-ins. Needs .NET 8 SDK; no game files. Does not exercise Direct3D or shaders.
Usage: python3 tools/perf-maintenance-check.py --dotnet /path/to/dotnet
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape

FIXTURES = r'''
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
namespace VRageMath { static class MathHelper { public static float Clamp(float v,float a,float b) => Math.Max(a,Math.Min(b,v)); } }
namespace WeatherSurfaces {
 enum SettingKind { Number, Switch, Whole, Words, Material }
 class SettingDef {
  public string Key; public SettingKind Kind; public bool Saved=true, MenuState, FixedFallback;
  public float Fallback, Min=-100000, Max=100000;
  public Func<float> GetNumber, WriteNumber; public Action<float> SetNumber;
  public Func<bool> GetSwitch; public Action<bool> SetSwitch;
  public Func<int> GetWhole; public Action<int> SetWhole;
  public Func<string> GetWords; public Action<string> SetWords; public Action AfterRead;
 }
 static class Plugin { public static int Errors; public static void Log(string s) { Errors++; } }
 static class ShaderInstaller { public static string DataDir; }
 static class WeatherState {
  public static float SnowFlakes,RainStreaks,SnowFlakeSize,RainStreakWidth,SnowFlakeGrow,RainStreakGrow,
   SnowFlakeFar,RainStreakFar,SnowFlakeSpeed,RainStreakSpeed,SnowFlakeShow,RainStreakShow,
   SnowFlakeLamp,RainStreakLamp,SnowSharp,PrecipSharp,SnowDetail,PrecipDetail,SnowRipple,PrecipRipple;
  public static bool SkyModel=true, LightVolume=true, AirGrid=true;
 }
 class Material { public int Number; public string Key; }
 static class Materials {
  static Material[] All = {new Material{Number=0,Key="rain"},new Material{Number=1,Key="snow"},new Material{Number=2,Key="dust"}};
  public static Material Of(int n) => All[Math.Clamp(n,0,2)];
  public static Material Named(string s) => Array.Find(All,m=>m.Key==s)??All[0];
 }
 static partial class Settings {
  internal static readonly List<SettingDef> Table=new List<SettingDef>();
  static readonly Dictionary<string,SettingDef> ByKey=new Dictionary<string,SettingDef>();
  static void AfterReading() { }
  internal static void Add(SettingDef d) { Table.Add(d); ByKey.Add(d.Key,d); }
  internal static string PlainText() => Serialize();
  internal static void ForceWrite() { _lastWritten=null; }
 }
 class FakeResource : IDisposable {
  public int Disposals; public bool Throws;
  public void Dispose() { Disposals++; if(Throws) throw new Exception("fixture dispose failure"); }
 }
}
class Program {
 static void Check(bool ok,string why) { if(!ok) throw new Exception(why); }
 static string Disk => File.ReadAllText(Path.Combine(WeatherSurfaces.ShaderInstaller.DataDir,"settings.txt"));
 static void Saved() { WeatherSurfaces.Settings.SaveNow(); Check(Disk==WeatherSurfaces.Settings.PlainText(),"saved bytes differ from original serializer"); }
 static void SettingsCheck(string root) {
  using var culture=new CultureScope();
  WeatherSurfaces.ShaderInstaller.DataDir=Path.Combine(root,"settings");
  float number=1.25f, other=2f; bool flag=true; int whole=3,material=0; string words="hello",menu="page2";
  var S=WeatherSurfaces.Settings.Table;
  WeatherSurfaces.Settings.Add(new(){Key="number",Kind=WeatherSurfaces.SettingKind.Number,GetNumber=()=>number,SetNumber=v=>number=v});
  WeatherSurfaces.Settings.Add(new(){Key="derived",Kind=WeatherSurfaces.SettingKind.Number,GetNumber=()=>number,WriteNumber=()=>other,SetNumber=v=>other=v});
  WeatherSurfaces.Settings.Add(new(){Key="flag",Kind=WeatherSurfaces.SettingKind.Switch,GetSwitch=()=>flag,SetSwitch=v=>flag=v});
  WeatherSurfaces.Settings.Add(new(){Key="whole",Kind=WeatherSurfaces.SettingKind.Whole,GetWhole=()=>whole,SetWhole=v=>whole=v});
  WeatherSurfaces.Settings.Add(new(){Key="material",Kind=WeatherSurfaces.SettingKind.Material,GetWhole=()=>material,SetWhole=v=>material=v});
  WeatherSurfaces.Settings.Add(new(){Key="words",Kind=WeatherSurfaces.SettingKind.Words,GetWords=()=>words,SetWords=v=>words=v});
  WeatherSurfaces.Settings.Add(new(){Key="menu",Kind=WeatherSurfaces.SettingKind.Words,MenuState=true,GetWords=()=>menu,SetWords=v=>menu=v});
  WeatherSurfaces.Settings.Add(new(){Key="readOnly",Kind=WeatherSurfaces.SettingKind.Number,Saved=false,GetNumber=()=>throw new Exception("read-only getter was called"),SetNumber=v=>{}});
  Saved();
  string initial=Disk;
  Check(initial.Contains("number=1.25"),"culture changed decimal format");
  var stamp=new DateTime(2001,1,1,0,0,0,DateTimeKind.Utc);
  string path=Path.Combine(WeatherSurfaces.ShaderInstaller.DataDir,"settings.txt");
  File.SetLastWriteTimeUtc(path,stamp);
  for(int i=0;i<100;i++) WeatherSurfaces.Settings.SaveNow();
  Check(File.GetLastWriteTimeUtc(path)==stamp,"unchanged settings rewritten");
  long before=GC.GetAllocatedBytesForCurrentThread();
  for(int i=0;i<10000;i++) WeatherSurfaces.Settings.SaveNow();
  long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
  Check(allocated==0,"unchanged save checks allocated "+allocated+" bytes");
  Console.WriteLine("Settings: 10,000 unchanged save checks allocated 0 bytes.");
  var rng=new Random(20261219);
  for(int i=0;i<2000;i++) {
   switch(i%7) {
    case 0: number=(float)(rng.NextDouble()*100-50);break;
    case 1: other=(float)(rng.NextDouble()*100-50);break;
    case 2: flag=!flag;break;
    case 3: whole=rng.Next(-100,100);break;
    case 4: material=rng.Next(3);break;
    case 5: words=i%2==0?null:"a=b é "+i;break;
    case 6: menu="page"+i;break;
   }
   Saved();
  }
  foreach(float special in new[]{0f,-0f,float.NaN,float.PositiveInfinity,float.NegativeInfinity,float.MaxValue,float.MinValue}) {number=special;Saved();}
  number=1.00001f;Saved();File.SetLastWriteTimeUtc(path,stamp);
  number=1.00002f;Saved();Check(File.GetLastWriteTimeUtc(path)==stamp,"rounded-identical text rewritten");
  number=1.00003f;Saved();number=1.1f;Saved();
  string snapshot=WeatherSurfaces.Settings.Snapshot();
  Check(!snapshot.Contains("menu="),"snapshot captured menu state");
  number=9; flag=!flag; words="changed"; WeatherSurfaces.Settings.Restore(snapshot);Saved();
  Check(WeatherSurfaces.Settings.Snapshot()==snapshot,"preset restore changed text");
  WeatherSurfaces.Settings.SavePreset("test");number=10;WeatherSurfaces.Settings.LoadPreset("test");Saved();
  File.WriteAllText(path,"number=12.5\nflag=0\nwords=loaded\nmenu=page9\n");
  WeatherSurfaces.Settings.Load();Check(number==12.5f&&!flag&&words=="loaded"&&menu=="page9","load failed");
  File.SetLastWriteTimeUtc(path,stamp);WeatherSurfaces.Settings.SaveNow();Check(File.GetLastWriteTimeUtc(path)==stamp,"load baseline rewritten");
  WeatherSurfaces.Settings.ForceWrite();Saved();
  // A failed disk write must not make the cache claim that these values were saved.
  string goodDir=WeatherSurfaces.ShaderInstaller.DataDir;
  string blocked=Path.Combine(root,"blocked");File.WriteAllText(blocked,"file, not directory");
  WeatherSurfaces.ShaderInstaller.DataDir=blocked; number=99;int errors=WeatherSurfaces.Plugin.Errors;
  WeatherSurfaces.Settings.SaveNow();Check(WeatherSurfaces.Plugin.Errors==errors+1,"write failure not reported");
  WeatherSurfaces.ShaderInstaller.DataDir=goodDir;Saved();
  Console.WriteLine("Settings: 2,000 edits, derived values, rounding, culture, presets, load, forced save and failed-write retry passed.");
 }
 static void RainCheck() {
  Type t=typeof(WeatherSurfaces.RainDrops);
  Dictionary<string,WeatherSurfaces.FakeResource> Fill() {
   WeatherSurfaces.RainDrops.Release();
   var resources=new Dictionary<string,WeatherSurfaces.FakeResource>();
   foreach(var f in t.GetFields(BindingFlags.NonPublic|BindingFlags.Static)) if(f.FieldType==typeof(WeatherSurfaces.FakeResource)) {
    var r=new WeatherSurfaces.FakeResource();f.SetValue(null,r);resources[f.Name]=r;
   }
   return resources;
  }
  bool Alive(string name)=>t.GetField(name,BindingFlags.NonPublic|BindingFlags.Static).GetValue(null)!=null;
  long now=System.Diagnostics.Stopwatch.Frequency, second=now;
  var r=Fill();
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now);
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+9*second);
  Check(Alive("_drops")&&Alive("_frame"),"released storage before grace period");
  WeatherSurfaces.RainDrops.TrimIdle(true,false,now+9*second);
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+10*second);
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+19*second);
  Check(Alive("_drops"),"short return of rain did not reset timeout");
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+20*second);
  Check(!Alive("_drops")&&!Alive("_frame")&&Alive("_draw")&&Alive("_device"),"idle release did not preserve shaders/device");
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+30*second);
  Check(r["_drops"].Disposals==1,"idle release disposed particle twice");
  WeatherSurfaces.RainDrops.Release();Check(r.Values.All(x=>x.Disposals==1 || ReferenceEquals(x,r["_device"])&&x.Disposals==0),"full release leaked or double disposed");
  r=Fill();
  WeatherSurfaces.RainDrops.TrimIdle(false,true,now);
  WeatherSurfaces.RainDrops.TrimIdle(false,true,now+10*second);
  Check(!Alive("_counts")&&!Alive("_lots")&&!Alive("_dropsNear")&&Alive("_frame")&&Alive("_wideView"),"drips must keep lighting but release rain particles");
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+11*second);
  WeatherSurfaces.RainDrops.TrimIdle(false,true,now+20*second);
  Check(Alive("_frame"),"drips did not reset lighting timeout");
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+21*second);
  WeatherSurfaces.RainDrops.TrimIdle(false,false,now+31*second);
  Check(!Alive("_frame"),"lighting not released after drips stopped");
  r=Fill(); r["_dropsView"].Throws=true;
  WeatherSurfaces.RainDrops.Release();WeatherSurfaces.RainDrops.Release();
  Check(!Alive("_drops")&&!Alive("_draw")&&!Alive("_device")&&r["_frame"].Disposals==1,"disposal failure prevented cleanup");
  Console.WriteLine("Rain: grace period, rain restart, drips-only lighting, shader retention, repeated release and disposal failure passed (disposable stand-ins).");
 }
 static void SyntaxCheck(string root) {
  int count=0;
  foreach(string file in Directory.GetFiles(root,"*.cs",SearchOption.TopDirectoryOnly)) {
   var tree=Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(File.ReadAllText(file),path:file);
   var errors=tree.GetDiagnostics().Where(d=>d.Severity==Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToArray();
   Check(errors.Length==0,string.Join("\n",errors.Select(d=>d.ToString())));count++;
  }
  Console.WriteLine("C#: syntax checked "+count+" source files (no game assembly/type check).");
 }
 static int Main(string[] args) {
  string root=Path.Combine(Path.GetTempPath(),"ws-maintenance-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try {SyntaxCheck(args[0]);SettingsCheck(root);RainCheck();Console.WriteLine("PERF MAINTENANCE CHECK PASSED");return 0;}
  catch(Exception e) {Console.Error.WriteLine(e);return 1;}
  finally {Directory.Delete(root,true);}
 }
 sealed class CultureScope:IDisposable {
  readonly CultureInfo old=CultureInfo.CurrentCulture;
  public CultureScope(){CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");}
  public void Dispose(){CultureInfo.CurrentCulture=old;}
 }
}
'''

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    repo = Path(__file__).resolve().parent.parent
    source = (repo / 'RainDrops.cs').read_text()
    # Compile the real lifetime methods unchanged, replacing only the GPU object fields with disposable stand-ins.
    lifetime = source[source.index('        internal static void TrimIdle('):source.index('    internal static unsafe partial class Sky')]
    fields = sorted(set(re.findall(r'Drop\(ref (\w+)\)', lifetime)) | {'_device'})
    rain = ('using System;\nnamespace WeatherSurfaces { internal static class RainDrops {\n'
            'static long _idleSince, _particlesIdleSince;\nstatic FakeResource ' + ','.join(fields) + ';\n' + lifetime + '}')
    with tempfile.TemporaryDirectory(prefix='ws-maintenance-build-') as work:
        work = Path(work)
        (work / 'Program.cs').write_text(FIXTURES)
        (work / 'RainLifetime.cs').write_text(rain)
        project = ('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework>'
                   '<OutputType>Exe</OutputType><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable>'
                   '<Optimize>true</Optimize><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup><Compile Include="' +
                   escape(str(repo / 'Settings.cs')) + '" Link="Settings.cs" /></ItemGroup><ItemGroup>'
                   '<Reference Include="Microsoft.CodeAnalysis"><HintPath>$(MSBuildSDKsPath)/../Roslyn/bincore/Microsoft.CodeAnalysis.dll</HintPath></Reference>'
                   '<Reference Include="Microsoft.CodeAnalysis.CSharp"><HintPath>$(MSBuildSDKsPath)/../Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll</HintPath></Reference>'
                   '</ItemGroup></Project>')
        (work / 'Check.csproj').write_text(project)
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Check.csproj'), '-c', 'Release', '--', str(repo)], check=True)

if __name__ == '__main__':
    main()
