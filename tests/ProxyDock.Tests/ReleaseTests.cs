using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Interfaces;
using ProxyDock.Core.Models;
using ProxyDock.Core.Services;
using ProxyDock.Infrastructure.Launching;
using Xunit;

namespace ProxyDock.Tests;

public sealed class ReleaseTests
{
    [Fact]
    public async Task LegacyHttpProfileSurvivesRoundTripWithoutOptingIntoTunnel()
    {
        using var scope = new TempTestScope();
        var config = Directory.CreateDirectory(Path.Combine(scope.RootPath, "config")).FullName;
        var id = Guid.NewGuid();
        var app = Guid.NewGuid();
        void Write(string name, object row) => File.WriteAllText(Path.Combine(config, name + ".json"),
            JsonSerializer.Serialize(new { schemaVersion = 2, updatedAtUtc = DateTimeOffset.UtcNow, data = new[] { row } }));
        Write("proxies", new { id, name = "Legacy", protocol = "Http", host = "127.0.0.1", port = 3128, isDefault = true });
        Write("applications", new { id = app, name = "Legacy", launchKind = "Desktop", executableOrCommand = Environment.ProcessPath,
            proxyMode = "Specific", proxyProfileId = id, useChromiumProxyFlag = true, useNodeEnvProxy = true });
        var apps = scope.Services.GetRequiredService<IApplicationProfileService>();
        var proxies = scope.Services.GetRequiredService<IProxyProfileService>();
        var previous = Assert.Single(await apps.GetAllAsync());
        Assert.Equal(app, previous.Id);
        await apps.SaveAsync(previous);
        var saved = Assert.Single(await apps.GetAllAsync());
        Assert.False(saved.UseTunnel);
        Assert.False(saved.KillSwitch);
        Assert.True(saved.UseChromiumProxyFlag && saved.UseNodeEnvProxy);
        Assert.Equal(id, saved.ProxyProfileId);
        var proxy = await proxies.GetDefaultAsync();
        Assert.Equal(ProxyProtocol.Http, proxy!.Protocol);
        Assert.Equal(id, proxy.Id);
        Assert.Equal("http://127.0.0.1:3128", ProxyUriBuilder.BuildDisplayUri(proxy));
    }

    [Fact]
    public async Task RemovingExplicitTunnelProxyCannotSwitchItToTheDefault()
    {
        using var scope = new TempTestScope();
        var apps = scope.Services.GetRequiredService<IApplicationProfileService>();
        var proxies = scope.Services.GetRequiredService<IProxyProfileService>();
        await proxies.SaveAsync(new() { Name = "Other", Host = "127.0.0.1", Protocol = ProxyProtocol.Socks5 });
        var proxy = await proxies.SaveAsync(new() { Name = "Selected", Host = "127.0.0.2", Protocol = ProxyProtocol.Socks5 });
        await apps.SaveAsync(new() { Name = "Selected", ExecutableOrCommand = Environment.ProcessPath!,
            UseTunnel = true, KillSwitch = true, ProxyMode = ProxyAssignmentMode.Specific, ProxyProfileId = proxy.Id });
        await proxies.DeleteAsync(proxy.Id);
        var saved = Assert.Single(await apps.GetAllAsync());
        Assert.True(saved.UseTunnel && saved.KillSwitch);
        Assert.Equal(ProxyAssignmentMode.Specific, saved.ProxyMode);
        Assert.Null(saved.ProxyProfileId);
    }

    [Fact]
    public async Task InstallerRejectsForgedArchiveBeforeCreatingFiles()
    {
        using var scope = new TempTestScope();
        var path = Path.Combine(scope.RootPath, "tools");
        using var invalid = new MemoryStream([1, 2, 3]);
        await Assert.ThrowsAsync<InvalidDataException>(() => SingBoxInstaller.InstallVerifiedAsync(invalid, path, default));
        Assert.False(Directory.Exists(path));
    }

    [Theory]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData("//server/share/app.exe")]
    [InlineData(@"C:\foo:bar.exe")]
    [InlineData("C:\\foo\".exe")]
    public void RejectsInvalidElevatedTargets(string exe)
    {
        Assert.Throws<ArgumentException>(() => TunnelPolicy.Configuration(
            [new() { Server = "127.0.0.1", Port = 1080, Paths = [exe] }]));
    }

    [Fact]
    public void StatusDistinguishesArmedSessionFromOrphanedFilters()
    {
        Assert.Equal(TunnelState.Off, TunnelStatus.Classify(false, false, false));
        Assert.Equal(TunnelState.Blocked, TunnelStatus.Classify(false, false, true));
        Assert.Equal(TunnelState.StartingOrStopping, TunnelStatus.Classify(true, false, true));
        Assert.Equal(TunnelState.Direct, TunnelStatus.Classify(true, true, false));
        Assert.Equal(TunnelState.Protected, TunnelStatus.Classify(true, true, true));
    }
}
