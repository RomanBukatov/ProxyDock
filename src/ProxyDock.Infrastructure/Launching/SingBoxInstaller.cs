using System.IO.Compression;
using System.Security.Cryptography;
using ProxyDock.Core.Services;

namespace ProxyDock.Infrastructure.Launching;

public static class SingBoxInstaller
{
    private const string ArchiveSha256 = "D7511909646E200C4E37CA518755D9C111D890EB41DB7314E88C92C5F8005A77";
    private const string Asset = TunnelPolicy.EngineFolder;
    private const string Url = "https://github.com/SagerNet/sing-box/releases/download/v1.14.10/" + Asset + ".zip";

    public static async Task InstallAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 100_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ProxyDock/0.2.0");
        using var archive = new MemoryStream(await http.GetByteArrayAsync(Url, ct), writable: false);
        await InstallVerifiedAsync(archive, Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "ProxyDock.Tools"), ct);
    }

    internal static async Task InstallVerifiedAsync(Stream input, string root, CancellationToken ct)
    {
        if (Convert.ToHexString(await SHA256.HashDataAsync(input, ct)) != ArchiveSha256)
            throw new InvalidDataException("sing-box ZIP SHA-256 mismatch");
        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var stage = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var target = Path.Combine(root, Asset);
        var file = Path.Combine(target, "sing-box.exe");
        if (File.Exists(file))
        {
            await VerifyAsync(file, ct);
            return;
        }
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var name in new[] { "LICENSE", "sing-box.exe" })
            {
                var entry = zip.GetEntry(Asset + "/" + name) ?? throw new InvalidDataException(name);
                using var source = entry.Open();
                await using var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write);
                await source.CopyToAsync(output, ct);
            }
            await VerifyAsync(Path.Combine(stage, "sing-box.exe"), ct);
            Directory.Move(stage, target);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static async Task VerifyAsync(string path, CancellationToken ct)
    {
        await using var input = File.OpenRead(path);
        if (Convert.ToHexString(await SHA256.HashDataAsync(input, ct)) != TunnelPolicy.EngineHash)
            throw new InvalidDataException("sing-box 1.14.10 x64 EXE SHA-256 mismatch");
    }
}
