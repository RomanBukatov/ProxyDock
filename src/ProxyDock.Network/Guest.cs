using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using Microsoft.Win32;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Models;
using ProxyDock.Infrastructure.Proxy;

internal static class Guest
{
    private const string EngineHash = "60B7336156E510111D69EBE58A82D3CEF4F96450EE1C4AA65927BD2C4BF4F663";
    private static readonly string Engine = Path.Combine(AppContext.BaseDirectory, "sing-box.exe");
    private static readonly string Guard = Path.Combine(AppContext.BaseDirectory, "ProxyDockGuard.exe");

    static async Task<int> Main(string[] args)
    {
        try
        {
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control", "ContainerType", null) is not 4 ||
                !Directory.Exists(@"C:\Users\WDAGUtilityAccount"))
                throw new InvalidOperationException("Only Windows Sandbox is supported.");
            if (args is ["recover"])
            {
                await Once("recover", []);
                return 0;
            }
            var discord = args is ["discord" or "discord-auth", _, _];
            if ((!discord && (args.Length < 4 || args[0] is not ("start" or "start-auth"))) ||
                !IPAddress.TryParse(args[1], out var server) || !ushort.TryParse(args[2], out var port) || port == 0)
                throw new ArgumentException("start|start-auth IP PORT ABSOLUTE_EXE... or recover");

            string? discordExe = null;
            var apps = args[3..].Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (discord)
            {
                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord");
                if (Directory.Exists(root) || Process.GetProcessesByName("Discord").Length != 0)
                    throw new InvalidOperationException("Expected a fresh Windows Sandbox.");
                System.IO.Compression.ZipFile.ExtractToDirectory(@"C:\DockInput\Discord.zip", root);
                var version = Directory.GetDirectories(root, "app-*").Single();
                discordExe = Path.Combine(version, "Discord.exe");
                apps = Directory.GetFiles(version, "*.exe", SearchOption.AllDirectories);
                if (!apps.Contains(discordExe, StringComparer.OrdinalIgnoreCase))
                    throw new FileNotFoundException("Missing Discord executable.");
            }
            if (apps.Any(p => !Path.IsPathFullyQualified(p) || !p.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase)
                || !p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(p)))
                throw new ArgumentException("Expected existing guest EXE paths.");
            if (AdapterExists()) throw new InvalidOperationException("ProxyDockLab already exists.");
            ProxyCredentials? credentials = null;
            if (args[0].EndsWith("-auth", StringComparison.Ordinal))
            {
                if (Console.IsInputRedirected) throw new InvalidOperationException("Interactive console required.");
                Console.Write("SOCKS5 login: ");
                var user = Console.ReadLine()?.Trim() ?? "";
                Console.Write("SOCKS5 password: ");
                var password = new System.Text.StringBuilder();
                while (Console.ReadKey(true) is var key && key.Key != ConsoleKey.Enter)
                {
                    if (key.Key == ConsoleKey.Backspace && password.Length > 0) password.Length--;
                    if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
                }
                Console.WriteLine();
                credentials = new(user, password.ToString());
                password.Clear();
            }
            var profile = new ProxyProfile { Protocol = ProxyProtocol.Socks5, Name = "Guest",
                Host = server.ToString(), Port = port, Username = credentials?.Username };
            CryptographicOperations.ZeroMemory(TunnelManager.Configuration(profile, credentials, true));
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
            Job.Attach();
            await Once("lock", apps);
            Console.WriteLine("LOCKED. Recovery is explicit.");
            var run = new TunnelManager().RunGuestAsync(Engine, EngineHash, profile, credentials, stop.Token);
            try
            {
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                startup.CancelAfter(TimeSpan.FromSeconds(25));
                while (!AdapterExists())
                {
                    if (run.IsCompleted) await run;
                    await Task.Delay(150, startup.Token);
                }
                using var lease = StartGuard("lease", apps);
                try
                {
                    while (await lease.StandardOutput.ReadLineAsync(startup.Token) is { } line)
                    {
                        if (line != "Committed") continue;
                        if (run.IsCompleted) await run;
                        if (lease.HasExited || !AdapterExists()) break;
                        Console.WriteLine("TUN + WFP active. Verify connectivity before starting applications. Ctrl+C to stop.");
                        if (discordExe != null)
                        {
                            using var client = Process.Start(new ProcessStartInfo(discordExe)
                            {
                                UseShellExecute = false,
                                WorkingDirectory = Path.GetDirectoryName(discordExe)!
                            }) ?? throw new IOException("Cannot launch Discord.");
                            Console.WriteLine($"Discord started. {apps.Length} executable paths locked.");
                        }
                        var exited = lease.WaitForExitAsync(stop.Token);
                        await await Task.WhenAny(run, exited);
                        break;
                    }
                    throw new IOException("WFP lease ended.");
                }
                finally
                {
                    if (!lease.HasExited) lease.Kill();
                    await lease.WaitForExitAsync();
                }
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Stopped or timed out. Verify lock state before recovery.");
            return 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    static bool AdapterExists() => NetworkInterface.GetAllNetworkInterfaces()
        .Any(n => n.Name == "ProxyDockLab" && n.OperationalStatus == OperationalStatus.Up);

    static Process StartGuard(string command, string[] paths)
    {
        var info = new ProcessStartInfo(Guard) { UseShellExecute = false, RedirectStandardOutput = true };
        info.ArgumentList.Add(command);
        foreach (var path in paths) info.ArgumentList.Add(path);
        return Process.Start(info) ?? throw new IOException("Guard failed to start.");
    }

    static async Task Once(string command, string[] paths)
    {
        using var guard = StartGuard(command, paths);
        var output = await guard.StandardOutput.ReadToEndAsync();
        await guard.WaitForExitAsync();
        if (guard.ExitCode != 0 || !output.Contains("Committed", StringComparison.Ordinal))
            throw new IOException($"WFP {command} failed.");
    }
}
