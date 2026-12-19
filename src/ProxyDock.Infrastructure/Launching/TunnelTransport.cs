using System.Diagnostics;
using System.Reflection;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using ProxyDock.Core.Services;

namespace ProxyDock.Infrastructure.Launching;

public class TunnelTransport : IDisposable
{
    public event Action? UnexpectedExit;
    private readonly SemaphoreSlim gate = new(1, 1);
    private NamedPipeServerStream? pipe;
    private StreamReader? reader;
    private Process? host;
    private byte[]? fingerprint;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint client);

    public async Task ConnectAsync(TunnelRule[] rules, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {

            CryptographicOperations.ZeroMemory(TunnelPolicy.Configuration(rules));
            var payload = JsonSerializer.SerializeToUtf8Bytes(rules);
            try
            {
                var digest = SHA256.HashData(payload);
                if (host is { HasExited: false } && fingerprint != null)
                {
                    if (!CryptographicOperations.FixedTimeEquals(fingerprint, digest))
                        throw new LaunchPreparationException("Настройки Tunnel изменились. Закройте все Tunnel-приложения и дождитесь остановки движка.");
                    await pipe!.WriteAsync(new byte[] { 1 }, ct);
                    await ReadyAsync(ct);
                    return;
                }
                Disconnect();
                var key = Guid.NewGuid().ToString("N");
                pipe = new NamedPipeServerStream("ProxyDock-" + key, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
                host = await Task.Run(() => StartHost(key), ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                await pipe.WaitForConnectionAsync(timeout.Token);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) || pid != host.Id)
                    throw new IOException("Не удалось проверить процесс Tunnel.");
                reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                await pipe.WriteAsync(BitConverter.GetBytes(payload.Length), timeout.Token);
                await pipe.WriteAsync(payload, timeout.Token);
                await ReadyAsync(timeout.Token);
                fingerprint = digest;
                host.Exited += (sender, _) =>
                {
                    try { if (((Process)sender!).ExitCode != 0) UnexpectedExit?.Invoke(); }
                    catch (InvalidOperationException) { }
                };
                host.EnableRaisingEvents = true;
            }
            finally { CryptographicOperations.ZeroMemory(payload); }
        }
        catch (LaunchPreparationException) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (fingerprint == null) Disconnect();
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Disconnect();
            throw new LaunchPreparationException($"Tunnel не запущен. {e.Message}", "Прямой запуск отменён.");
        }
        finally { gate.Release(); }
    }

    private async Task ReadyAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        var message = await reader!.ReadLineAsync(deadline.Token);
        if (message != "OK" || host!.HasExited)
            throw new IOException(message ?? "Сетевой процесс остановлен. Повторите запуск.");
    }

    private void Disconnect()
    {
        reader?.Dispose();
        pipe?.Dispose();
        host?.Dispose();
        host = null;
        fingerprint = null;
    }

    public void Dispose() => Disconnect();

    public static Process StartRecovery() => StartHost("recover");

    private static Process StartHost(string argument)
    {
        const string name = "ProxyDock.Host.exe";
        var app = Assembly.GetEntryAssembly()!;
        var hash = app.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(a => a.Key == "TunnelHostSha256")?.Value;
        if (string.IsNullOrEmpty(hash) && app.GetName().Name == "ProxyDock")
            throw new IOException("Используйте полную сборку ProxyDock с проверенным сетевым компонентом.");
        var file = Path.Combine(AppContext.BaseDirectory, name);
        using var embedded = app.GetManifestResourceStream(name);
        if (embedded != null)
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ProxyDock.Tools", "Host-" + hash);
            Directory.CreateDirectory(folder);
            file = Path.Combine(folder, name);
            if (!File.Exists(file))
            {
                var temp = file + "." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                        embedded.CopyTo(output);
                    File.Move(temp, file);
                }
                finally { File.Delete(temp); }
            }
        }
        using var locked = File.OpenRead(file);
        if (hash != null && !string.Equals(Convert.ToHexString(SHA256.HashData(locked)), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ProxyDock.Host.exe SHA-256 mismatch");
        return Process.Start(new ProcessStartInfo(file)
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Environment.SystemDirectory, ArgumentList = { argument }
        }) ?? throw new IOException("Не удалось запустить Tunnel.");
    }
}
