# Exercise the live camera samples through deferred copies, in a private process, on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference = "Stop"
$references = foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math", "VRage.Library", "VRage") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")).Location
}
$references += 'netstandard', 'System.Runtime', 'System.Runtime.InteropServices'
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Reflection;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Device = SharpDX.Direct3D11.Device;

public static class SampleCheck
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.NonPublic;

    public static void Run(Assembly plugin)
    {
        var sky = plugin.GetType("WeatherSurfaces.Sky", true);
        var read = sky.GetMethod("ReadHere", All);
        Func<string, object> get = name => sky.GetField(name, All).GetValue(null);
        var copies = (Texture2D[])get("HereCopies");
        var events = (Query[])get("HereDone");
        var issued = (long[])get("HereIssued");
        var positions = (VRageMath.Vector3D[])get("HereAskedAt");
        using (var device = new Device(Environment.GetEnvironmentVariable("WS_CHECK_CARD")=="1" ? SharpDX.Direct3D.DriverType.Hardware : SharpDX.Direct3D.DriverType.Warp))
        using (var deferred = new DeviceContext(device))
        {
            var context = device.ImmediateContext;
            var description = new Texture2DDescription
            {
                Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float,
                SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget
            };
            using (var source = new Texture2D(device, description))
            using (var target = new RenderTargetView(device, source))
            {
                description.BindFlags = BindFlags.None;
                description.Usage = ResourceUsage.Staging;
                description.CpuAccessFlags = CpuAccessFlags.Read;
                int polls = 0;
                for (int i = 0; i < copies.Length; i++)
                {
                    if (!(bool)read.Invoke(null, new object[]{context, i})) throw new Exception("Empty slot unavailable");
                    copies[i] = new Texture2D(device, description);
                    events[i] = new Query(device, new QueryDescription { Type = QueryType.Event });
                }
                try
                {
                    for (int i = 0; i < 24; i++)
                    {
                        int slot = i % copies.Length;
                        long last = (long)get("_hereTicks");
                        bool stale = i % 5 == 4;
                        bool invalid = i % 6 == 3;
                        float rain = invalid ? float.NaN : i + 1;
                        deferred.ClearRenderTargetView(target, new RawColor4(rain, -1, 2, 1));
                        deferred.CopyResource(source, copies[slot]);
                        deferred.End(events[slot]);
                        using (var list = deferred.FinishCommandList(false))
                            context.ExecuteCommandList(list, true);
                        positions[slot] = new VRageMath.Vector3D(i, 0, 0);
                        issued[slot] = Stopwatch.GetTimestamp() - (stale ? 2 * Stopwatch.Frequency : 0);
                        var clock = Stopwatch.StartNew();
                        while (!(bool)read.Invoke(null, new object[]{context, slot}))
                        {
                            if ((long)get("_hereTicks") != last) throw new Exception("Published incomplete sample");
                            if (clock.ElapsedMilliseconds > 2000) throw new Exception("Readback timeout");
                            // Only the harness flushes to mimic the game's Present.
                            context.Flush();
                            polls++;
                            System.Threading.Thread.Sleep(1);
                        }
                        if (stale || invalid)
                        {
                            if ((long)get("_hereTicks") != last) throw new Exception("Accepted stale or invalid sample");
                        }
                        else if ((long)get("_hereTicks") != issued[slot] || (float)get("_hereRain") != rain ||
                            (float)get("_hereCloud") != 1 || (float)get("_hereAround") != 0 ||
                            ((VRageMath.Vector3D)get("_hereAt")).X != i)
                            throw new Exception("Wrong camera sample at " + i);
                    }
                    Console.WriteLine("Camera readback passed, 24 deferred copies, {0} pending polls, {1} slots", polls, copies.Length);
                }
                finally
                {
                    for (int i = 0; i < copies.Length; i++)
                    {
                        events[i].Dispose();
                        copies[i].Dispose();
                    }
                }
            }
        }
    }
}
'@
[SampleCheck]::Run([Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path)))
