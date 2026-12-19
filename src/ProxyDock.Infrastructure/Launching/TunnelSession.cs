using ProxyDock.Core.Enums;
using ProxyDock.Core.Interfaces;
using ProxyDock.Core.Models;
using ProxyDock.Core.Services;

namespace ProxyDock.Infrastructure.Launching;

public sealed class TunnelSession(IApplicationProfileService applications, IProxyProfileService proxies,
    ICredentialStore credentials, IExecutableDiscoveryService discovery) : TunnelTransport
{
    private async Task<TunnelRule[]> SnapshotAsync(ApplicationProfile current, string path, ProxyProfile selected,
        ProxyCredentials? currentCredentials, CancellationToken ct)
    {
        var apps = (await applications.GetAllAsync(ct)).Where(a => a.Id != current.Id && a.UseTunnel)
            .Append(current).OrderBy(a => a.Id);
        var rules = new List<TunnelRule>();
        foreach (var app in apps)
        {
            if (app.LaunchKind != LaunchKind.Desktop || app.ProxyMode == ProxyAssignmentMode.DirectNoProxy)
                throw new LaunchPreparationException($"Назначьте SOCKS5 приложению «{app.Name}» или отключите Tunnel.");
            var exe = app.Id == current.Id ? path : discovery.Resolve(app).ResolvedPath;
            if (exe == null || !File.Exists(exe))
                throw new LaunchPreparationException($"Не найден EXE для Tunnel «{app.Name}».");
            var proxy = app.Id == current.Id ? selected :
                app.ProxyMode == ProxyAssignmentMode.Specific
                    ? (app.ProxyProfileId is Guid id ? await proxies.GetByIdAsync(id, ct) : null)
                    : await proxies.GetDefaultAsync(ct);
            if (proxy?.Protocol != ProxyProtocol.Socks5)
                throw new LaunchPreparationException($"Для Tunnel «{app.Name}» требуется SOCKS5.");
            var login = app.Id == current.Id ? currentCredentials :
                proxy.HasCredentials ? await credentials.LoadAsync(proxy.Id, ct) : null;
            if ((proxy.HasCredentials || !string.IsNullOrWhiteSpace(proxy.Username)) &&
                (login == null || login.Username != proxy.Username || string.IsNullOrEmpty(login.Password)))
                throw new LaunchPreparationException($"Недоступны учётные данные для «{proxy.Name}».");
            rules.Add(new TunnelRule { Paths = TunnelPolicy.PathsFor(exe), Server = proxy.Host.Trim('[', ']'),
                Port = proxy.Port, Login = login?.Username, Password = login?.Password, KillSwitch = app.KillSwitch });
        }
        return rules.ToArray();
    }

    public async Task PrepareAsync(ApplicationProfile app, string path, ProxyProfile proxy, ProxyCredentials? login,
        CancellationToken ct)
    {
        var rules = await SnapshotAsync(app, path, proxy, login, ct);
        await ConnectAsync(rules, ct);
    }
}
