using System.Net;
using ProxyDock.Infrastructure.Proxy;
using System.Text.Json;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Interfaces;
using ProxyDock.Core.Models;
using ProxyDock.Core.Services;
using ProxyDock.Core.Validation;
using Xunit;

namespace ProxyDock.Tests;

public class AlphaTests
{
    [Fact]
    public async Task EditorPersistsSocksAndClearsCredentialsForIpAuth()
    {
        using var scope = new TempTestScope();
        var editor = new ProxyDock.App.ViewModels.ProxyEditorViewModel(new ProxyDock.App.Localization.LocalizationService());
        Assert.True(editor.TryApplyRawProxyString("socks5://u:secret@127.0.0.1:1080"));
        Assert.True(editor.UseSocks5);
        Assert.True(editor.TryApplyRawProxyString("socks5://127.0.0.1:1081"));
        Assert.Empty(editor.Password);
        Assert.Empty(editor.Username);
        editor.SaveCommand.Execute(null);
        var service = scope.Services.GetRequiredService<IProxyProfileService>();
        await service.SaveAsync(editor.SavedProfile!);
        var saved = await service.GetDefaultAsync();
        Assert.Equal(ProxyProtocol.Socks5, saved!.Protocol);
        Assert.False(saved.HasCredentials);
    }

    [Fact]
    public void DiscordMatchesOnlySameInstallationAcrossVersions()
    {
        using var temp = new TempTestScope();
        string Exe(string version) => Path.Combine(temp.RootPath, "Discord", "app-" + version, "Discord.exe");
        foreach (var version in new[] { "1.0.9", "1.0.10", "1.0.bad" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Exe(version))!);
            File.WriteAllText(Exe(version), "");
        }
        Assert.Equal(Exe("1.0.10"), DiscordInstallation.Resolve(Exe("1.0.8")));
        RawProcessCandidate Candidate(int id, string? path) =>
            new(id, null, "Discord", path, null, null, null, true, "Discord", true);
        var result = ProcessInstanceClassifier.Classify([
            Candidate(21, Exe("1.0.9")), Candidate(22, Exe("1.0.bad")),
            Candidate(23, null), Candidate(24, Path.Combine(temp.RootPath, "other", "Discord", "app-1.0.9", "Discord.exe"))
        ], new(Exe("1.0.10")));
        Assert.Equal(21, Assert.Single(result.ActiveMainProcessIds));
    }

    [Fact]
    public async Task ConcurrentUdpAssociationsPreserveIpv4AndIpv6Destinations()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var profile = new ProxyProfile { Name = "local", Protocol = ProxyProtocol.Socks5,
            Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port };
        var check = SocksUdpProbe.CheckAsync(profile, null,
            [new(IPAddress.Loopback, 12000), new(IPAddress.IPv6Loopback, 12001)], ct);
        using var first = await listener.AcceptTcpClientAsync(ct);
        using var second = await listener.AcceptTcpClientAsync(ct);

        async Task<byte> Relay(TcpClient tcp)
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            var stream = tcp.GetStream();
            byte[] greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting, ct);
            Assert.Equal(new byte[] { 5, 1, 0 }, greeting);
            await stream.WriteAsync(new byte[] { 5, 0 }, ct);
            byte[] request = new byte[10];
            await stream.ReadExactlyAsync(request, ct);
            Assert.Equal(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }, request);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, (byte)(port >> 8), (byte)port }, ct);
            var packet = await udp.ReceiveAsync(ct);
            await udp.SendAsync(packet.Buffer, packet.RemoteEndPoint, ct);
            return packet.Buffer[3];
        }
        var families = await Task.WhenAll(Relay(first), Relay(second));
        await check;
        Assert.Equal(new byte[] { 1, 4 }, families.Order().ToArray());
    }

    [Fact]
    public async Task TunnelRejectsBadHashAndMissingSecrets()
    {
        using var scope = new TempTestScope();
        var profile = new ProxyProfile { Name = "lab", Protocol = ProxyProtocol.Socks5, Host = "192.0.2.1" };
        var exe = Path.Combine(scope.RootPath, "sing-box.exe");
        File.WriteAllText(exe, "invalid");
        await Assert.ThrowsAsync<InvalidDataException>(() => new TunnelManager()
            .CheckAsync(exe, new string('0', 64), profile, null, default));
        using var config = JsonDocument.Parse(TunnelManager.Configuration(profile, null));
        var root = config.RootElement;
        Assert.False(root.GetProperty("inbounds")[0].GetProperty("auto_route").GetBoolean());
        Assert.Equal("socks", Assert.Single(root.GetProperty("outbounds").EnumerateArray()).GetProperty("type").GetString());
        profile.Username = "u";
        profile.HasCredentials = true;
        Assert.Throws<InvalidOperationException>(() => TunnelManager.Configuration(profile, null));
    }

    [Fact]
    public void SocksUrisAndCredentialLimits()
    {
        Assert.True(ProxyInputParser.TryParseProfile("socks5://u:p%40ss@[::1]:1080", out var input, out var protocol));
        Assert.Equal(ProxyProtocol.Socks5, protocol);
        Assert.Equal("p@ss", input!.Password);
        var profile = new ProxyProfile { Name = "test", Protocol = protocol.GetValueOrDefault(), Host = input.Host, Port = input.Port, Username = input.Username };
        var uri = ProxyUriBuilder.BuildRuntimeUri(profile, new("u", "p@ss"));
        Assert.Equal("socks5://u:p%40ss@[::1]:1080", uri);
        Assert.DoesNotContain("p%40ss", SecretRedactor.Redact(uri));
        Assert.False(ProxyProfileValidator.Validate(profile, new string('я', 128)).IsValid);
        Assert.False(ProxyProfileValidator.Validate(profile).IsValid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SocksConnectThroughLocalServer(bool password)
    {
        using var scope = new TempTestScope();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = timeout.Token;
        var profile = new ProxyProfile
        {
            Name = "local", Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            Protocol = ProxyProtocol.Socks5, Username = password ? "u" : null,
            DiagnosticEndpointUrl = "http://example.invalid/ip"
        };
        var check = scope.Services.GetRequiredService<IProxyConnectivityTester>()
            .TestAsync(profile, password ? new ProxyCredentials("u", "p") : null, false, ct);
        using var probe = await listener.AcceptTcpClientAsync(ct);
        using var client = await listener.AcceptTcpClientAsync(ct);
        var stream = client.GetStream();
        async Task<byte[]> Read(int count)
        {
            var data = new byte[count];
            await stream.ReadExactlyAsync(data, ct);
            return data;
        }
        var hello = await Read(2);
        Assert.Equal(5, hello[0]);
        byte method = password ? (byte)2 : (byte)0;
        Assert.Contains(method, await Read(hello[1]));
        await stream.WriteAsync(new byte[] { 5, method }, ct);
        if (password)
        {
            Assert.Equal(new byte[] { 1, 1, 117, 1, 112 }, await Read(5));
            await stream.WriteAsync(new byte[] { 1, 0 }, ct);
        }
        Assert.Equal(new byte[] { 5, 1, 0, 3 }, await Read(4));
        Assert.Equal("example.invalid", Encoding.ASCII.GetString(await Read((await Read(1))[0])));
        Assert.Equal(new byte[] { 0, 80 }, await Read(2));
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 80 }, ct);
        using var reader = new StreamReader(stream);
        Assert.StartsWith("GET /ip ", await reader.ReadLineAsync(ct));
        while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 9\r\n\r\n192.0.2.1"u8.ToArray(), ct);
        Assert.Equal(ProxyCheckStatus.Reachable, (await check).Status);
    }
}
