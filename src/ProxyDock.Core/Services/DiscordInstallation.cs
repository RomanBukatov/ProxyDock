namespace ProxyDock.Core.Services;

public static class DiscordInstallation
{
    private static Version? ParseFolder(string name) =>
        name.StartsWith("app-", StringComparison.OrdinalIgnoreCase) &&
        Version.TryParse(name[4..], out var version) && version.Build >= 0 &&
        version.ToString() == name[4..] ? version : null;

    public static string? Root(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        var exe = Path.GetFileName(path);
        var folder = Path.GetDirectoryName(path);
        if (folder == null || ParseFolder(Path.GetFileName(folder)) == null) return null;
        var root = Path.GetDirectoryName(folder);
        var channel = Path.GetFileName(root);
        return channel?.ToLowerInvariant() is "discord" or "discordptb" or "discordcanary" &&
               string.Equals(exe, channel + ".exe", StringComparison.OrdinalIgnoreCase) ? root : null;
    }

    public static string Resolve(string path)
    {
        if (Root(path) is not { } root) return path;
        try
        {
            return new DirectoryInfo(root).EnumerateDirectories("app-*")
                .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint) && ParseFolder(d.Name) != null)
                .OrderByDescending(d => ParseFolder(d.Name))
                .Select(d => new FileInfo(Path.Combine(d.FullName, Path.GetFileName(path))))
                .FirstOrDefault(f => f.Exists && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))?.FullName ?? path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return path; }
    }
}
