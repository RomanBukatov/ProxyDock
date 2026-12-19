using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ProxyDock.Core.Services;

// Ephemeral IPC model. Never persist this object or log credentials.
public sealed class TunnelRule
{
    public required string[] Paths { get; init; }
    public required string Server { get; init; }
    public required int Port { get; init; }
    public bool KillSwitch { get; init; }
    public string? Login { get; set; }
    public string? Password { get; set; }
}

public static class TunnelPolicy
{
    public const string Interface = "ProxyDockLab";
    public const string EngineFolder = "sing-box-1.14.10-windows-amd64";
    public const string ReadyEvent = @"Global\ProxyDock.Tunnel.Ready.0.2";
    public const string HostMutex = @"Global\ProxyDock.Host.0.2";
    public const string EngineHash = "60B7336156E510111D69EBE58A82D3CEF4F96450EE1C4AA65927BD2C4BF4F663";

    public static string[] PathsFor(string executable)
    {
        var path = Path.GetFullPath(executable);
        if (DiscordInstallation.Root(path) == null) return [path];
        var files = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.exe",
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint });
        return files.Prepend(path).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static byte[] Configuration(TunnelRule[] rules)
    {
        if (rules.Length is 0 or > 64) throw new ArgumentException("Выберите приложения Tunnel.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var routes = new List<object>();
        var exits = new List<object> { new { type = "direct", tag = "ordinary" } };
        foreach (var rule in rules)
        {
            if (!IPAddress.TryParse(rule.Server, out var ip) || rule.Port is < 1 or > 65535 ||
                rule.Paths.Length == 0 || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
                throw new ArgumentException("Tunnel требует SOCKS5 с числовым IP и портом.");
            foreach (var path in rule.Paths)
            {
                if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
                    path.AsSpan(2).Contains(':') || path.Contains('"') || path.Any(char.IsControl) ||
                    !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !seen.Add(path))
                    throw new ArgumentException("Пути EXE для Tunnel должны быть локальными и уникальными.");
            }
            var tag = "socks-" + exits.Count;
            var exit = new Dictionary<string, object> { ["type"]="socks", ["tag"]=tag, ["version"]="5",
                ["server"]=ip.ToString(), ["server_port"]=rule.Port };
            if (rule.Login != null || rule.Password != null)
            {
                if (string.IsNullOrWhiteSpace(rule.Login) || string.IsNullOrEmpty(rule.Password) ||
                    Encoding.UTF8.GetByteCount(rule.Login) > 255 || Encoding.UTF8.GetByteCount(rule.Password) > 255)
                    throw new ArgumentException("Проверьте логин и пароль SOCKS5.");
                exit["username"] = rule.Login;
                exit["password"] = rule.Password;
            }
            exits.Add(exit);
            // Windows path casing can differ between the process image and the profile.
            var patterns = rule.Paths.Select(p => "(?i)^" + Regex.Replace(p, @"[\\.+*?()|\[\]{}^$]", @"\$0") + "$").ToArray();
            routes.Add(new { process_path_regex = patterns, action = "route", outbound = tag });
        }
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            log = new { disabled = true },
            inbounds = new[] { new {
                type = "tun", interface_name = Interface, stack = "mixed",
                address = new[] { "172.31.255.1/30", "fd8d:33ab:4c52::1/126" },
                auto_route = true, strict_route = false, dns_mode = "disabled"
            } },
            outbounds = exits,
            route = new { auto_detect_interface = true, rules = routes, final = "ordinary" }
        });
    }
}
