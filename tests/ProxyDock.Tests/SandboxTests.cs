using System.IO.Compression;
using System.Text.Json;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Models;
using ProxyDock.Infrastructure.Platform;
using ProxyDock.Infrastructure.Proxy;
using Xunit;

namespace ProxyDock.Tests;

public class SandboxTests
{
    [Fact]
    public void LaunchSharesOnlyReadOnlyBinariesAndNoIdentity()
    {
        var profile = new ProxyProfile { Protocol = ProxyProtocol.Socks5, Username = "private-user",
            Host = "[2001:db8::5]", Port = 1080, Name = "private-name" };
        var config = DiscordSandbox.Configuration(profile, @"C:\Input & Test");
        var mapped = Assert.Single(config.Descendants("MappedFolder"));
        Assert.Equal("true", mapped.Element("ReadOnly")!.Value);
        Assert.Equal("Disable", config.Element("ClipboardRedirection")!.Value);
        Assert.Equal("Disable", config.Element("AudioInput")!.Value);
        Assert.Equal("Enable", DiscordSandbox.Configuration(profile, @"C:\Input", true).Element("AudioInput")!.Value);
        Assert.DoesNotContain("private-", config.ToString());
        Assert.Contains("discord-auth 2001:db8::5 1080", config.Element("LogonCommand")!.Value);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("0.0.0.0")]
    [InlineData("192.0.2.1 & echo")]
    public void RejectsInvalidGuestServer(string host)
    {
        var profile = new ProxyProfile { Protocol = ProxyProtocol.Socks5, Host = host };
        Assert.Throws<ArgumentException>(() => DiscordSandbox.Configuration(profile, @"C:\Input"));
    }

    [Fact]
    public void GuestRoutesBothFamiliesAndDnsThroughOnlySocks()
    {
        var profile = new ProxyProfile { Name = "test", Protocol = ProxyProtocol.Socks5, Host = "192.0.2.1" };
        using var doc = JsonDocument.Parse(TunnelManager.Configuration(profile, null, true));
        var root = doc.RootElement;
        var tun = root.GetProperty("inbounds")[0];
        Assert.True(tun.GetProperty("auto_route").GetBoolean());
        Assert.True(tun.GetProperty("strict_route").GetBoolean());
        Assert.Equal(2, tun.GetProperty("address").GetArrayLength());
        Assert.Equal("proxy", root.GetProperty("dns").GetProperty("servers")[0].GetProperty("detour").GetString());
        Assert.Equal("proxy", root.GetProperty("route").GetProperty("final").GetString());
        Assert.Equal("socks", Assert.Single(root.GetProperty("outbounds").EnumerateArray()).GetProperty("type").GetString());
    }

    [Fact]
    public void PackageExcludesProfileAndLogsButIncludesMediaHelpers()
    {
        using var scope = new TempTestScope();
        var app = Path.Combine(scope.RootPath, "Discord", "app-1.0.10");
        foreach (var path in new[] { "Discord.exe", "modules/voice/helper.exe", "resources/app.asar",
                     "modules/voice/debug.log", "Local Storage/db", "settings.json" })
        {
            var file = Path.Combine(app, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "content");
        }
        var archive = Path.Combine(scope.RootPath, "test.zip");
        DiscordSandbox.PackDiscord(Path.Combine(app,"Discord.exe"), archive);
        using var zip = ZipFile.OpenRead(archive);
        Assert.Equal(3, zip.Entries.Count);
        Assert.NotNull(zip.GetEntry("app-1.0.10/modules/voice/helper.exe"));
    }
}
