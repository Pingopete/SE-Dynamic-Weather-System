param(
    [Parameter(Mandatory=$true)][string]$Before,
    [string]$After,
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64'
)
# Run with Windows PowerShell. Compare the records supplied to the renderer, not just counts.
$ErrorActionPreference='Stop'
if (!$After) { $After=Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll' }
[Reflection.Assembly]::LoadFrom((Join-Path $GameBin 'VRage.Math.dll')) | Out-Null
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
public class PlanCompare {
    Type t;
    MethodInfo view, plan;
    object instance;
    FieldInfo leaves, shots, count, asks;
    byte[] data = new byte[256000];
    int size;
    PlanCompare(string path) {
        t = Assembly.Load(File.ReadAllBytes(path)).GetType("WeatherSurfaces.MapPlan", true);
        view = t.GetMethod("StockView", BindingFlags.Static | BindingFlags.NonPublic);
        plan = t.GetMethod("Plan");
        leaves = t.GetField("Leaves"); shots = t.GetField("Shots");
        count = t.GetField("Count"); asks = t.GetField("ShotCount");
    }
    void Read(FieldInfo field, int n) {
        var a = (Array)field.GetValue(instance);
        int length = Marshal.SizeOf(a.GetType().GetElementType()) * n;
        GCHandle h = GCHandle.Alloc(a, GCHandleType.Pinned);
        try { Marshal.Copy(h.AddrOfPinnedObject(), data, size, length); size += length; }
        finally { h.Free(); }
    }
    int Frame(double h, double pitch, int frame, bool cut) {
        if (frame == 0) instance = Activator.CreateInstance(t, true);
        object v = view.Invoke(null, new object[] {h, pitch, frame/120.0, cut});
        plan.Invoke(instance, new object[] {v, 30000.0});
        size = 0;
        int n = (int)count.GetValue(instance);
        Read(leaves, n); Read(shots, (int)asks.GetValue(instance));
        return n;
    }
    public static void Check(string before, string after) {
        var a = new PlanCompare(before); var b = new PlanCompare(after);
        int total = 0, frames = 0;
        foreach (bool cut in new[]{false,true})
        foreach (double h in new[]{5000.0,9000.0,34000.0})
        foreach (double pitch in new[]{-30.0,-60.0})
        for (int f = 0; f < 240; f++) {
            int n = a.Frame(h,pitch,f,cut);
            if (n != b.Frame(h,pitch,f,cut) || a.size != b.size) throw new Exception("Different counts at frame "+f);
            for (int i=0; i<a.size; i++) if (a.data[i] != b.data[i])
                throw new Exception("Different records at height "+h+", pitch "+pitch+", frame "+f+", byte "+i);
            frames++; total+=n;
        }
        if (total == 0) throw new Exception("No leaves");
        Console.WriteLine("Matched all leaf and shot records for {0} frames, {1} leaves", frames, total);
    }
}
"@
[PlanCompare]::Check((Resolve-Path -LiteralPath $Before).Path,(Resolve-Path -LiteralPath $After).Path)
