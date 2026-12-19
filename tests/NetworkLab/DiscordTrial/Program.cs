using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Interfaces;
using ProxyDock.Core.Models;
using ProxyDock.Infrastructure;

if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control","ContainerType",null) is not 4 ||
    !Environment.UserName.Equals("WDAGUtilityAccount",StringComparison.OrdinalIgnoreCase)) return 2;
using var log=new StreamWriter(@"C:\Evidence\discord.txt"){AutoFlush=true};
try
{
    var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Discord");
    if (Directory.Exists(root)) throw new InvalidOperationException("Requires clean guest");
    ZipFile.ExtractToDirectory(@"C:\Input\Discord.zip",root);
    using var upstream=Process.Start(new ProcessStartInfo(@"C:\Lab\upstream.exe")
        { UseShellExecute=false,CreateNoWindow=true,ArgumentList={"run","-c",@"C:\Input\upstream.json"} })!;
    await Task.Delay(1200);
    if (upstream.HasExited) throw new IOException("No lab proxy");
    var services=new ServiceCollection();
    services.AddProxyDockInfrastructure(@"C:\Lab\profile");
    using var provider=services.BuildServiceProvider();
    var proxy=await provider.GetRequiredService<IProxyProfileService>().SaveAsync(new()
        {Name="Lab",Protocol=ProxyProtocol.Socks5,Host="127.0.0.1",Port=11080});
    var app=await provider.GetRequiredService<IApplicationProfileService>().SaveAsync(new()
    {
        Name="Discord",ExecutableOrCommand=Path.Combine(root,"app-0.0.1","Discord.exe"),
        ProxyMode=ProxyAssignmentMode.Specific,ProxyProfileId=proxy.Id,UseTunnel=true,KillSwitch=true
    });
    var result=await provider.GetRequiredService<IApplicationLauncher>().LaunchAsync(new(){Application=app});
    log.WriteLine($"{result.Status} {result.Strategy} {result.Message}");
    if (result.ProcessId==null || result.Strategy!=LaunchRoutingStrategy.Tunnel) return 1;
    await Task.Delay(14000);
    var tracker=provider.GetRequiredService<IProcessTracker>();
    var path=provider.GetRequiredService<IExecutableDiscoveryService>().Resolve(app).ResolvedPath!;
    var inspection=tracker.InspectApplication(app,path);
    log.WriteLine("Confirmed "+inspection.ConfirmedProcesses.Count);
    if(inspection.ConfirmedProcesses.Count==0) return 1;
    var stop=await tracker.StopApplicationAsync(app,inspection,force:false);
    log.WriteLine($"{stop.Outcome} {stop.GracefulStrategyUsed}");
    await Task.Delay(12000);
    foreach(var name in new[]{"Discord","ProxyDock.Host","Guard","sing-box"})
    {
        var count=Process.GetProcessesByName(name).Length;
        log.WriteLine($"{name} remaining {count}");
        if(count!=0) return 1;
    }
    return 0;
}
catch(Exception e){log.WriteLine(e);return 1;}
