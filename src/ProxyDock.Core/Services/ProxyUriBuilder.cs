using System.Net;
using System.Net.Sockets;
using ProxyDock.Core.Models;

namespace ProxyDock.Core.Services;

/// <summary>
/// Формирует безопасные для отображения и runtime HTTP-адреса прокси.
/// </summary>
public static class ProxyUriBuilder
{
    private static string Scheme(ProxyProfile profile) => profile.Protocol switch
    {
        Enums.ProxyProtocol.Http => "http",
        Enums.ProxyProtocol.Socks5 => "socks5",
        _ => throw new ArgumentOutOfRangeException(nameof(profile.Protocol))
    };

    public static string FormatHost(string host)
    {
        var trimmed = host.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            return trimmed;
        }

        if (IPAddress.TryParse(trimmed, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return $"[{trimmed}]";
        }

        return trimmed;
    }

    public static string BuildDisplayUri(ProxyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var host = FormatHost(profile.Host);
        return $"{Scheme(profile)}://{host}:{profile.Port}";
    }

    public static string BuildMaskedUri(ProxyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var host = FormatHost(profile.Host);
        if (profile.HasCredentials || !string.IsNullOrWhiteSpace(profile.Username))
        {
            return $"{Scheme(profile)}://***@{host}:{profile.Port}";
        }

        return $"{Scheme(profile)}://{host}:{profile.Port}";
    }

    public static string BuildRuntimeUri(ProxyProfile profile, ProxyCredentials? credentials)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var host = FormatHost(profile.Host);

        if (credentials is not null && !string.IsNullOrEmpty(credentials.Username))
        {
            var user = Uri.EscapeDataString(credentials.Username);
            var pass = Uri.EscapeDataString(credentials.Password);
            return $"{Scheme(profile)}://{user}:{pass}@{host}:{profile.Port}";
        }

        return $"{Scheme(profile)}://{host}:{profile.Port}";
    }
}
