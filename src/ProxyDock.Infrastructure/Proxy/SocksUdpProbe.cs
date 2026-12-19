using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ProxyDock.Core.Enums;
using ProxyDock.Core.Models;
using ProxyDock.Core.Validation;

namespace ProxyDock.Infrastructure.Proxy;

// Explicit diagnostic only. Destination must be a controlled UDP echo service.
public static class SocksUdpProbe
{
    public static async Task CheckAsync(ProxyProfile profile, ProxyCredentials? credentials,
        IReadOnlyList<IPEndPoint> echoes, CancellationToken cancellationToken)
    {
        if (profile.Protocol != ProxyProtocol.Socks5 || echoes.Count is < 1 or > 16 ||
            !ProxyProfileValidator.Validate(profile, credentials?.Password).IsValid ||
            echoes.Any(e => e.Port == 0))
            throw new ArgumentException("Invalid SOCKS5 probe.");
        if (credentials?.Username != profile.Username || (profile.HasCredentials && credentials == null) ||
            (credentials != null && (string.IsNullOrWhiteSpace(credentials.Username) || string.IsNullOrEmpty(credentials.Password))))
            throw new InvalidOperationException("Missing or mismatched credentials.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(profile.CheckTimeoutSeconds));
        await Task.WhenAll(echoes.Select(e => ProbeAsync(profile, credentials, e, timeout.Token)));
    }

    private static async Task ProbeAsync(ProxyProfile profile, ProxyCredentials? credentials, IPEndPoint echo, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(profile.Host.Trim('[', ']'), profile.Port, ct);
        var stream = tcp.GetStream();
        async Task<byte[]> Read(int size)
        {
            var data = new byte[size];
            await stream.ReadExactlyAsync(data, ct);
            return data;
        }
        byte method = credentials == null ? (byte)0 : (byte)2;
        await stream.WriteAsync(new byte[] { 5, 1, method }, ct);
        if (!(await Read(2)).SequenceEqual(new byte[] { 5, method }))
            throw new InvalidDataException("SOCKS5 authentication method rejected.");
        if (credentials != null)
        {
            var user = Encoding.UTF8.GetBytes(credentials.Username);
            var password = Encoding.UTF8.GetBytes(credentials.Password);
            byte[] auth = [1, checked((byte)user.Length), ..user, checked((byte)password.Length), ..password];
            CryptographicOperations.ZeroMemory(password);
            try { await stream.WriteAsync(auth, ct); }
            finally { CryptographicOperations.ZeroMemory(auth); }
            if (!(await Read(2)).SequenceEqual(new byte[] { 1, 0 }))
                throw new InvalidDataException("SOCKS5 authentication failed.");
        }

        await stream.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }, ct);
        var reply = await Read(4);
        if (reply is not [5, 0, 0, 1 or 4])
            throw new InvalidDataException("UDP ASSOCIATE requires a numeric relay.");
        var address = new IPAddress(await Read(reply[3] == 1 ? 4 : 16));
        var port = BinaryPrimitives.ReadUInt16BigEndian(await Read(2));
        var peer = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) address = peer;
        if (address.MapToIPv6().Equals(echo.Address.MapToIPv6()) && port == echo.Port)
            throw new InvalidDataException("Relay cannot be the echo endpoint.");

        using var udp = new UdpClient(address.AddressFamily);
        udp.Connect(address, port);
        var ip = echo.Address.GetAddressBytes();
        byte[] packet = [0, 0, 0, (byte)(ip.Length == 4 ? 1 : 4), ..ip,
            (byte)(echo.Port >> 8), (byte)echo.Port, ..RandomNumberGenerator.GetBytes(24)];
        await udp.SendAsync(packet, ct);
        var response = await udp.ReceiveAsync(ct);
        if (!packet.SequenceEqual(response.Buffer))
            throw new InvalidDataException("Unexpected SOCKS5 UDP echo.");
    }
}
