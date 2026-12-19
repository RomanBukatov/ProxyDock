using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Models;
using ProxyDock.Core.Validation;

namespace ProxyDock.Infrastructure.Proxy;

// Routed configuration is only run by the isolated guest helper.
public sealed class TunnelManager
{
    internal static byte[] Configuration(ProxyProfile profile, ProxyCredentials? credentials, bool isolatedGuest = false)
    {
        if (profile.Protocol != ProxyProtocol.Socks5 ||
            !ProxyProfileValidator.Validate(profile, credentials?.Password).IsValid ||
            !IPAddress.TryParse(profile.Host.Trim('[', ']'), out var server))
            throw new ArgumentException("Tunnel requires a numeric SOCKS5 server address.");

        var socks = new Dictionary<string, object>
        {
            ["type"] = "socks", ["tag"] = "proxy", ["version"] = "5",
            ["server"] = server.ToString(), ["server_port"] = profile.Port
        };
        if (!string.IsNullOrWhiteSpace(profile.Username) || profile.HasCredentials || credentials != null)
        {
            if (credentials == null || string.IsNullOrEmpty(credentials.Password) ||
                string.IsNullOrWhiteSpace(credentials.Username) || credentials.Username != profile.Username)
                throw new InvalidOperationException("Missing or mismatched SOCKS5 credentials.");
            socks["username"] = credentials.Username;
            socks["password"] = credentials.Password;
        }

        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            log = new { disabled = true },
            dns = new {
                servers = new[] { new {
                    type = "https", tag = "remote", server = "1.1.1.1", detour = "proxy",
                    tls = new { enabled = true, server_name = "cloudflare-dns.com" }
                } },
                final = "remote"
            },
            inbounds = new[] { new {
                type = "tun", interface_name = "ProxyDockLab",
                address = new[] { "172.31.255.1/30", "fd8d:33ab:4c52::1/126" },
                auto_route = isolatedGuest, strict_route = isolatedGuest, stack = "mixed"
            } },
            outbounds = new[] { socks },
            route = new { auto_detect_interface = isolatedGuest && !IPAddress.IsLoopback(server), final = "proxy" }
        });
    }

    public Task CheckAsync(string executable, string binarySha256, ProxyProfile profile,
        ProxyCredentials? credentials, CancellationToken cancellationToken) =>
        ExecuteAsync("check", executable, binarySha256, profile, credentials, cancellationToken, false);

#if PROXYDOCK_GUEST
    internal async Task RunGuestAsync(string executable, string binarySha256, ProxyProfile profile,
        ProxyCredentials? credentials, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled) throw new ArgumentException("A stop token is required.");
        if (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control", "ContainerType", null) is not 4)
            throw new InvalidOperationException("Windows Sandbox required.");
        await ExecuteAsync("check", executable, binarySha256, profile, credentials, cancellationToken, true);
        await ExecuteAsync("run", executable, binarySha256, profile, credentials, cancellationToken, true);
        throw new IOException("Tunnel stopped unexpectedly.");
    }
#endif

    private static async Task ExecuteAsync(string command, string executable, string binarySha256, ProxyProfile profile,
        ProxyCredentials? credentials, CancellationToken cancellationToken, bool isolatedGuest)
    {
        if (!Path.IsPathFullyQualified(executable) ||
            !string.Equals(Path.GetFileName(executable), "sing-box.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected absolute path to sing-box.exe.");

        await using var file = File.OpenRead(executable);
        var digest = await SHA256.HashDataAsync(file, cancellationToken);
        if (!CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(binarySha256)))
            throw new InvalidDataException("sing-box SHA256 mismatch.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (command == "check") deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var config = Configuration(profile, credentials, isolatedGuest);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardError = true,
                ArgumentList = { command, "-c", "stdin" }
            }) ?? throw new InvalidOperationException("sing-box failed to start.");
            try
            {
                var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
                await process.StandardInput.BaseStream.WriteAsync(config, deadline.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(deadline.Token);
                await drain;
                if (process.ExitCode != 0)
                    throw new InvalidDataException(command == "check"
                        ? "sing-box rejected configuration."
                        : $"sing-box stopped (exit {process.ExitCode}). WFP lock remains.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    await process.WaitForExitAsync();
                }
            }
        }
        finally { CryptographicOperations.ZeroMemory(config); }
    }
}
