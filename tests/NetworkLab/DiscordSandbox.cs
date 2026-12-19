using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Models;
using ProxyDock.Core.Services;

namespace ProxyDock.Infrastructure.Platform;

// The unit of routing is the disposable guest. Never run the network helper on the host.
public static class DiscordSandbox
{
    private const string EngineHash = "60B7336156E510111D69EBE58A82D3CEF4F96450EE1C4AA65927BD2C4BF4F663";

    internal static XElement Configuration(ProxyProfile profile, string input, bool microphone = false)
    {
        if (profile.Protocol != ProxyProtocol.Socks5 || profile.Port is < 1 or > 65535 ||
            !IPAddress.TryParse(profile.Host.Trim('[', ']'), out var server) ||
            IPAddress.IsLoopback(server) || server.IsIPv6LinkLocal || server.Equals(IPAddress.Any) ||
            server.Equals(IPAddress.IPv6Any))
            throw new ArgumentException("Windows Sandbox requires a reachable numeric SOCKS5 address.");

        var action = profile.HasCredentials || !string.IsNullOrWhiteSpace(profile.Username) ? "discord-auth" : "discord";
        var command = @"cmd.exe /d /k mkdir C:\Dock && copy C:\DockInput\*.exe C:\Dock\ && " +
            $@"C:\Dock\ProxyDock.Guest.exe {action} {server} {profile.Port}";
        return new XElement("Configuration",
            new XElement("MemoryInMB", 6144),
            new XElement("Networking", "Enable"),
            new XElement("ClipboardRedirection", "Disable"),
            new XElement("AudioInput", microphone ? "Enable" : "Disable"),
            new XElement("VideoInput", "Disable"),
            new XElement("MappedFolders", new XElement("MappedFolder",
                new XElement("HostFolder", input), new XElement("SandboxFolder", @"C:\DockInput"),
                new XElement("ReadOnly", true))),
            new XElement("LogonCommand", new XElement("Command", command)));
    }

    internal static void PackDiscord(string exe, string archive)
    {
        var root = DiscordInstallation.Root(exe) ?? throw new ArgumentException("Invalid Discord installation.");
        var folder = Path.GetDirectoryName(exe)!;
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Discord directory links are not supported.");
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            var relative = Path.GetRelativePath(folder, file);
            if (Path.GetExtension(file).Equals(".log", StringComparison.OrdinalIgnoreCase)) continue;
            if (relative.Contains(Path.DirectorySeparatorChar) &&
                relative.Split(Path.DirectorySeparatorChar)[0] is not ("modules" or "resources" or "locales")) continue;
            if (!relative.Contains(Path.DirectorySeparatorChar) &&
                Path.GetExtension(file).ToLowerInvariant() is not
                    (".exe" or ".dll" or ".node" or ".bin" or ".pak" or ".dat" or ".ico" or ".winmd") &&
                relative != "vk_swiftshader_icd.json") continue;
            zip.CreateEntryFromFile(file, Path.GetRelativePath(root, file).Replace('\\', '/'), CompressionLevel.NoCompression);
        }
    }

    public static string InstalledEngine => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProxyDock.Tools", "sing-box-1.14.10-windows-amd64", "sing-box.exe");

    public static async Task LaunchAsync(ProxyProfile profile, string engine, bool microphone)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var guest = Path.Combine(AppContext.BaseDirectory, "Guest");
        if (!File.Exists(engine)) throw new FileNotFoundException("Install official sing-box 1.14.10 x64 separately.");
        var discord = DiscordInstallation.Resolve(Path.Combine(local, "Discord", "app-0.0.0", "Discord.exe"));
        if (!File.Exists(discord)) throw new FileNotFoundException("Discord Desktop not found.");
        var staging = Directory.CreateTempSubdirectory("ProxyDock-");
        try
        {
            var input = staging.CreateSubdirectory("Input").FullName;
            var config = Configuration(profile, input, microphone);
            await Task.Run(() =>
            {
                foreach (var name in new[] { "ProxyDock.Guest.exe", "ProxyDockGuard.exe" })
                    File.Copy(Path.Combine(guest, name), Path.Combine(input, name));
                var copy = Path.Combine(input, "sing-box.exe");
                File.Copy(engine, copy);
                using var stream = File.OpenRead(copy);
                if (Convert.ToHexString(SHA256.HashData(stream)) != EngineHash)
                    throw new InvalidDataException("Invalid sing-box SHA-256.");
                PackDiscord(discord, Path.Combine(input, "Discord.zip"));
            });
            var cli = Path.Combine(local, "Microsoft", "WindowsApps", "wsb.exe");
            var id = Guid.NewGuid().ToString();
            async Task<string> InvokeAsync(params string[] arguments)
            {
                var info = new ProcessStartInfo(cli)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
                };
                foreach (var argument in arguments) info.ArgumentList.Add(argument);
                info.ArgumentList.Add("--raw");
                using var command = Process.Start(info) ?? throw new IOException("Windows Sandbox CLI unavailable.");
                var output = await command.StandardOutput.ReadToEndAsync();
                await command.WaitForExitAsync();
                if (command.ExitCode != 0) throw new IOException($"Windows Sandbox {arguments[0]} failed ({command.ExitCode}).");
                return output;
            }
            await InvokeAsync("start", "--id", id, "--config", config.ToString(SaveOptions.DisableFormatting));
            try
            {
                await InvokeAsync("connect", "--id", id);
                while (true)
                {
                    using var list = JsonDocument.Parse(await InvokeAsync("list"));
                    if (!list.RootElement.GetProperty("WindowsSandboxEnvironments").EnumerateArray()
                        .Any(e => e.GetProperty("Id").GetGuid() == Guid.Parse(id))) break;
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
            }
            catch
            {
                await InvokeAsync("stop", "--id", id);
                throw;
            }
        }
        finally
        {
            try { staging.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
