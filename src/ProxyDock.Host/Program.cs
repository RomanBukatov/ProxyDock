using System.Diagnostics;
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ProxyDock.Core.Services;

// No elevation of application processes. This helper starts only its embedded
// Guard and one pinned engine in an administrator-owned directory.
internal static class Program
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetBestInterface(uint destination, out uint index);

    [DllImport("kernel32.dll")] static extern bool AllocConsole();
    [DllImport("kernel32.dll")] static extern bool GenerateConsoleCtrlEvent(uint signal, uint group);
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList([Out] uint[] ids, uint count);
    static bool privateConsole;
    static bool announced;

    static string work = "";
    static string Engine => Path.Combine(work, "sing-box.exe");
    static string Guard => Path.Combine(work, "Guard.exe");

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 1 || (args[0] != "recover" && !Guid.TryParseExact(args[0], "N", out _))) return 2;
        using var channel = new NamedPipeClientStream(".", "ProxyDock-" + args[0], PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using var singleton = new Mutex(false, TunnelPolicy.HostMutex, out var owner);
        StreamWriter? messages = null;
        try
        {
            if (args[0] != "recover")
            {
                await channel.ConnectAsync(10000);
                messages = new StreamWriter(channel, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            }
            if (!owner && args[0] == "recover") return 3;
            if (!owner) throw new InvalidOperationException("Сессия Tunnel уже активна. Используйте запустивший её экземпляр ProxyDock.");
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Для сетевого компонента нужны права администратора.");
            Job.Attach();
            privateConsole = args[0] != "recover" && AllocConsole();
            if (privateConsole) Console.CancelKeyPress += (_, e) => e.Cancel = true;
            work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ProxyDock-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Guard")
                ?? throw new IOException("Guard отсутствует в сборке."))
            using (var output = new FileStream(Guard, FileMode.CreateNew, FileAccess.Write))
                await resource.CopyToAsync(output);
            if (args[0] == "recover")
            {
                await GuardCommand("recover", []);
                return 0;
            }
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var header = new byte[4];
            await channel.ReadExactlyAsync(header, startup.Token);
            var size = BitConverter.ToInt32(header);
            if (size is < 1 or > 262144) throw new InvalidDataException();
            var data = new byte[size];
            TunnelRule[] rules;
            try
            {
                await channel.ReadExactlyAsync(data, startup.Token);
                rules = JsonSerializer.Deserialize<TunnelRule[]>(data) ?? throw new InvalidDataException();
            }
            finally { CryptographicOperations.ZeroMemory(data); }

            var config = TunnelPolicy.Configuration(rules);
            try
            {
                await StageEngine();
                await Run(rules, config, channel, messages!, startup.Token);
            }
            finally { CryptographicOperations.ZeroMemory(config); }
            return 0;
        }
        catch (Exception e)
        {
            if (!announced && messages != null)
            {
                try { await messages.WriteLineAsync(e is JsonException ? "Ошибка формата Tunnel." : e.Message).WaitAsync(TimeSpan.FromSeconds(1)); }
                catch (Exception error) when (error is IOException or TimeoutException) { }
            }
            return args[0] == "recover" ? (e is IOException ? 4 : e.HResult) : 1;
        }
        finally
        {
            if (work.Length != 0)
            {
                try { File.Delete(Guard); File.Delete(Engine); Directory.Delete(work); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    static async Task StageEngine()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Tools", "sing-box.exe");
        if (!File.Exists(source)) source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProxyDock.Tools", TunnelPolicy.EngineFolder, "sing-box.exe");
        if (!File.Exists(source)) throw new IOException("Установите официальный sing-box 1.14.10 x64 или поместите его в Tools.");
        // Do not inherit source attributes, alternate streams or user ACLs.
        await using (var input = File.OpenRead(source))
        await using (var output = new FileStream(Engine, FileMode.CreateNew, FileAccess.Write))
        {
            if (input.Length is <= 0 or > 268435456) throw new InvalidDataException("Invalid sing-box size.");
            await input.CopyToAsync(output);
        }
        using var stream = File.OpenRead(Engine);
        if (Convert.ToHexString(await SHA256.HashDataAsync(stream)) != TunnelPolicy.EngineHash)
            throw new InvalidDataException("SHA-256 sing-box не совпадает с официальной сборкой.");
    }

    static Process Start(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { WorkingDirectory = work, UseShellExecute = false,
            CreateNoWindow = !privateConsole || file != Engine, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new IOException("Не удалось запустить сетевой компонент.");
        process.BeginErrorReadLine();
        return process;
    }

    static async Task GuardCommand(string verb, string[] paths)
    {
        using var command = Start(Guard, [verb, ..paths]);
        command.BeginOutputReadLine();
        await command.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        if (command.ExitCode != 0) throw new IOException($"WFP {verb}: ошибка. После закрытия приложений используйте ProxyDock.Host.exe recover.");
    }

    static async Task<Process> Sing(string verb, byte[] config, CancellationToken ct)
    {
        var process = Start(Engine, verb, "-c", "stdin");
        process.BeginOutputReadLine();
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(config, ct);
            process.StandardInput.Close();
            return process;
        }
        catch { Stop(process); throw; }
    }

    static void Stop(Process? p)
    {
        if (p == null) return;
        try
        {
            if (p.HasExited) return;
            // Send Ctrl+C only on a private console containing exactly the host and its engine.
            uint[] ids = new uint[3];
            if (privateConsole && GetConsoleProcessList(ids, 3) == 2 &&
                ids.Contains((uint)Environment.ProcessId) && ids.Contains((uint)p.Id) &&
                GenerateConsoleCtrlEvent(0, 0) && p.WaitForExit(4000)) return;
            if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); }
        }
        catch (InvalidOperationException) when (p.HasExited) { }
        finally { p.Dispose(); }
    }

    static bool Routed()
    {
        if (GetBestInterface(0x01010101, out var index) != 0) return false;
        return NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name == TunnelPolicy.Interface &&
            n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GetIPv4Properties()?.Index == index);
    }

    static bool Active(HashSet<string> paths)
    {
        var found = false;
        foreach (var name in paths.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try { if (p.MainModule?.FileName is { } path && paths.Contains(path)) found = true; }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return found;
    }

    static async Task Run(TunnelRule[] rules, byte[] config, NamedPipeClientStream channel, StreamWriter messages, CancellationToken ct)
    {
        var all = rules.SelectMany(r => r.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var locked = rules.Where(r => r.KillSwitch).SelectMany(r => r.Paths).ToArray();
        if (all.Any(p => new DriveInfo(Path.GetPathRoot(p)!).DriveType != DriveType.Fixed ||
            !File.Exists(p) || !string.Equals(p, Path.GetFullPath(p), StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Проверьте пути приложений Tunnel.");
        if (NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name == TunnelPolicy.Interface &&
            (n.OperationalStatus == OperationalStatus.Up || !n.Description.StartsWith("sing-tun Tunnel", StringComparison.OrdinalIgnoreCase))))
            throw new IOException("Интерфейс ProxyDockLab уже существует.");
        if (Active(all)) throw new IOException("Перед первым запуском закройте все выбранные Tunnel-приложения.");
        using (var check = await Sing("check", config, ct))
        {
            await check.WaitForExitAsync(ct);
            if (check.ExitCode != 0) throw new IOException("sing-box отклонил конфигурацию.");
        }
        if (locked.Length > 0) await GuardCommand("lock", locked);
        Process? lease = null, engine = null;
        bool normal = false;
        try
        {
            engine = await Sing("run", config, ct);
            CryptographicOperations.ZeroMemory(config);
            while (!Routed())
            {
                if (engine.HasExited) throw new IOException("Не удалось создать интерфейс TUN.");
                await Task.Delay(200, ct);
            }
            if (locked.Length > 0)
            {
                lease = Start(Guard, ["lease", ..locked]);
                string? line;
                do { line = await lease.StandardOutput.ReadLineAsync(ct); } while (line != null && line != "Committed");
                if (line == null || lease.HasExited || !Routed()) throw new IOException("Не удалось активировать WFP.");
            }
            using var ready = new EventWaitHandle(true, EventResetMode.ManualReset, TunnelPolicy.ReadyEvent, out var created);
            if (!created) throw new IOException("Tunnel status event already exists.");
            await messages.WriteLineAsync("OK").WaitAsync(ct);
            announced = true;
            long lastSeen = Environment.TickCount64;
            var request = new byte[1];
            Task<int>? next = channel.ReadAsync(request).AsTask();
            while (!engine.HasExited && lease?.HasExited != true)
            {
                if (!Routed()) throw new IOException("TUN lost its route.");
                if (next?.IsCompleted == true)
                {
                    try
                    {
                        if (await next == 1 && request[0] == 1)
                        {
                            if (!Routed()) throw new InvalidOperationException("TUN потерял маршрут.");
                            lastSeen = Environment.TickCount64;
                            await messages.WriteLineAsync("OK").WaitAsync(TimeSpan.FromSeconds(2));
                            next = channel.ReadAsync(request).AsTask();
                        }
                        else next = null;
                    }
                    catch (IOException) { next = null; }
                }
                if (Active(all)) lastSeen = Environment.TickCount64;
                if (Environment.TickCount64 - lastSeen >= 6000) { normal = true; break; }
                await Task.Delay(500);
            }
            if (!normal) throw new IOException("Остановка Tunnel. Проверьте ограничения WFP.");
        }
        finally
        {
            Stop(lease);
            Stop(engine);
            if (locked.Length > 0 && (normal || !announced) && !Active(all)) await GuardCommand("recover", []);
        }
    }
}
