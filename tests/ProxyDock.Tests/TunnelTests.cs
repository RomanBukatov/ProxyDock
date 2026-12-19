using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Interfaces;
using ProxyDock.Core.Models;
using ProxyDock.Core.Services;
using ProxyDock.Core.Validation;
using ProxyDock.Infrastructure.Launching;
using Xunit;

namespace ProxyDock.Tests;

public class TunnelTests
{
    private static TunnelRule Entry(string path) => new() { Server="192.0.2.1", Port=1080, Paths=[path] };

    [Fact]
    public void SelectionIsExactAndPreservesDns()
    {
        var rule=Entry(@"C:\My apps (2)\test+[v1].exe");
        using var doc=JsonDocument.Parse(TunnelPolicy.Configuration([rule, Entry(@"D:\Apps\other.exe")]));
        var root=doc.RootElement;
        var tun=root.GetProperty("inbounds")[0];
        Assert.True(tun.GetProperty("auto_route").GetBoolean());
        Assert.Equal("disabled",tun.GetProperty("dns_mode").GetString());
        var route=root.GetProperty("route");
        Assert.Equal("ordinary",route.GetProperty("final").GetString());
        Assert.Equal("direct",root.GetProperty("outbounds")[0].GetProperty("type").GetString());
        Assert.Equal("socks-2",route.GetProperty("rules")[1].GetProperty("outbound").GetString());
        var pattern=route.GetProperty("rules")[0].GetProperty("process_path_regex")[0].GetString()!;
        Assert.Matches(pattern,rule.Paths[0].ToUpperInvariant());
        Assert.DoesNotMatch(pattern,rule.Paths[0]+".old");
        Assert.DoesNotMatch(pattern,@"C:\Another\test+[v1].exe");
    }

    [Fact]
    public void ConflictingProfilesCannotSilentlyChangeEgress()
    {
        Assert.Throws<ArgumentException>(()=>TunnelPolicy.Configuration([Entry(@"C:\App.exe"),Entry(@"c:\app.exe")]));
        Assert.Throws<ArgumentException>(()=>TunnelPolicy.Configuration([Entry("App.exe")]));
        Assert.Throws<ArgumentException>(()=>TunnelPolicy.Configuration([new TunnelRule
            { Paths=[@"D:\App.exe"], Server="192.0.2.2", Port=1080, Login="u" }]));
    }

    [Fact]
    public async Task DesktopTunnelUsesNeitherLauncherCredentialsNorChromiumFlag()
    {
        using var scope=new TempTestScope();
        var desktop=new DesktopLaunchStrategy(scope.Services.GetRequiredService<IExecutableDiscoveryService>());
        var app=new ApplicationProfile { Name="App", ExecutableOrCommand=TestPaths.LocateTestChildExecutable(),
            UseTunnel=true, UseChromiumProxyFlag=true };
        var proxy=new ProxyProfile { Name="Socks", Protocol=ProxyProtocol.Socks5, Host="192.0.2.3",
            Port=1080, HasCredentials=true, Username="alice" };
        var plan=await desktop.BuildPlanAsync(app,proxy,new("alice","private"),new(),false);
        Assert.Equal(LaunchRoutingStrategy.Tunnel,plan.Strategy);
        Assert.DoesNotContain(plan.Arguments,s=>s.StartsWith("--proxy-server"));
        Assert.DoesNotContain(plan.EnvironmentSet.Keys,k=>ProxyEnvironmentBuilder.ProxyVariableNames.Contains(k));
        Assert.Contains("ALL_PROXY",plan.EnvironmentRemove);
        Assert.DoesNotContain("private",JsonSerializer.Serialize(plan));
        app.Arguments="--proxy-server=direct://";
        await Assert.ThrowsAsync<LaunchPreparationException>(()=>desktop.BuildPlanAsync(app,proxy,null,new(),false));
    }

    [Fact]
    public async Task ExplicitDirectAndHttpCannotStartTunnelApplication()
    {
        using var scope=new TempTestScope();
        var launcher=scope.Services.GetRequiredService<IApplicationLauncher>();
        var app=new ApplicationProfile { Name="App", UseTunnel=true, KillSwitch=true,
            ExecutableOrCommand=TestPaths.LocateTestChildExecutable() };
        await scope.Services.GetRequiredService<IProxyProfileService>().SaveAsync(new(){Name="HTTP",Host="localhost",IsDefault=true});
        foreach (bool direct in new[]{true,false})
        {
            var result=await launcher.LaunchAsync(new(){Application=app, ForceDirectNoProxy=direct});
            Assert.Equal(LaunchStatus.Failed,result.Status);
            Assert.Null(result.ProcessId);
        }
        app.ProxyMode=ProxyAssignmentMode.DirectNoProxy;
        Assert.False(ApplicationProfileValidator.Validate(app).IsValid);
    }

    [Fact]
    public void VersionedHelpersStayWithinSelectedFolder()
    {
        using var scope=new TempTestScope();
        string PathIn(string version, string name) => Path.Combine(scope.RootPath,"Discord","app-"+version,name);
        var exe=PathIn("1.0.1","Discord.exe");
        var helper=PathIn("1.0.1",@"modules\voice.exe");
        foreach (var file in new[]{exe,helper,PathIn("1.0.0","Discord.exe")})
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file,"");
        }
        var paths=TunnelPolicy.PathsFor(exe);
        Assert.Equal(2,paths.Length);
        Assert.Contains(helper,paths);
    }
}
