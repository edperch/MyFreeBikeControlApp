using System.Net;
using System.Net.Sockets;

namespace MyFreeBikeControlApp.Obc;

/// <summary>Everything needed to advertise one OpenBikeControl service instance over mDNS.</summary>
public sealed class MdnsServiceInfo
{
    public const string ServiceType = "_openbikecontrol._tcp.local.";

    /// <summary>Fully-qualified instance name, e.g. "OBC Gamepad Bridge._openbikecontrol._tcp.local.".</summary>
    public required string InstanceName { get; init; }

    /// <summary>SRV target host name, e.g. "my-pc.local.".</summary>
    public required string HostName { get; init; }

    /// <summary>The advertised IPv4 address (A record).</summary>
    public required IPAddress Address { get; init; }

    /// <summary>The TCP port the OBC server listens on (SRV record).</summary>
    public required ushort Port { get; init; }

    /// <summary>TXT record entries in "key=value" form (version, id, name, service-uuids, …).</summary>
    public required IReadOnlyList<string> TxtEntries { get; init; }
}

/// <summary>
/// A hand-rolled, socket-based mDNS responder (US-102) — no Makaretu.Dns or other
/// third-party Zeroconf package. It joins 224.0.0.251:5353, answers queries for
/// <see cref="MdnsServiceInfo.ServiceType"/> and our instance, and sends a few
/// unsolicited announcements on start so MyWhoosh discovers the bridge promptly.
/// Stopping fully drops multicast membership and frees the port.
/// </summary>
public sealed class MdnsResponder : IDisposable
{
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("224.0.0.251");
    private const int MdnsPort = 5353;
    private const uint Ttl = 120; // seconds, per common mDNS practice

    private readonly MdnsServiceInfo _info;
    private Socket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop;

    public MdnsResponder(MdnsServiceInfo info) => _info = info;

    public bool IsRunning => _socket is not null;

    /// <summary>
    /// Binds the multicast socket and starts responding. Throws
    /// <see cref="SocketException"/> if port 5353 cannot be bound even with address
    /// reuse — the caller (BridgeEngine) turns that into a user-facing status
    /// message rather than a crash (US-304).
    /// </summary>
    public void Start()
    {
        if (IsRunning) return;

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Address reuse lets us coexist with Bonjour and other mDNS services on 5353.
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            socket.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.AddMembership,
                new MulticastOption(MulticastAddress, IPAddress.Any));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
        _cts = new CancellationTokenSource();
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));

        // Announce ourselves proactively (gratuitous responses).
        Announce();
    }

    /// <summary>Stops responding, drops multicast membership, and frees the port.</summary>
    public void Stop()
    {
        _cts?.Cancel();
        try
        {
            _socket?.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.DropMembership,
                new MulticastOption(MulticastAddress, IPAddress.Any));
        }
        catch { /* socket may already be down */ }

        try { _socket?.Close(); } catch { }
        _socket?.Dispose();
        _socket = null;

        try { _receiveLoop?.Wait(500); } catch { }
        _receiveLoop = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        var buffer = new byte[4096];
        var remote = new IPEndPoint(IPAddress.Any, 0);

        while (!token.IsCancellationRequested && _socket is not null)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, remote, token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; } // transient; keep listening

            var msg = DnsWireFormat.Parse(buffer.AsSpan(0, result.ReceivedBytes));
            if (msg is null || !msg.IsQuery) continue;

            if (Matches(msg, out bool unicast))
            {
                var response = BuildResponse();
                var target = unicast && result.RemoteEndPoint is IPEndPoint rep
                    ? rep
                    : new IPEndPoint(MulticastAddress, MdnsPort);
                try { await _socket.SendToAsync(response, SocketFlags.None, target, token); }
                catch { /* best-effort */ }
            }
        }
    }

    private bool Matches(ParsedDnsMessage msg, out bool unicast)
    {
        unicast = false;
        foreach (var q in msg.Questions)
        {
            bool nameMatch =
                NameEquals(q.Name, MdnsServiceInfo.ServiceType) ||
                NameEquals(q.Name, _info.InstanceName) ||
                NameEquals(q.Name, _info.HostName);

            bool typeMatch = q.Type is DnsRecordType.PTR or DnsRecordType.SRV
                or DnsRecordType.TXT or DnsRecordType.A or DnsRecordType.ANY;

            if (nameMatch && typeMatch)
            {
                unicast = q.WantsUnicast;
                return true;
            }
        }
        return false;
    }

    private void Announce()
    {
        if (_socket is null) return;
        var response = BuildResponse();
        var target = new IPEndPoint(MulticastAddress, MdnsPort);
        // Two quick announcements improve the odds of prompt discovery.
        for (int i = 0; i < 2; i++)
        {
            try { _socket.SendTo(response, target); } catch { }
        }
    }

    private byte[] BuildResponse()
    {
        return new DnsWireFormat.ResponseBuilder()
            .AddPtr(MdnsServiceInfo.ServiceType, Ttl, _info.InstanceName)
            .AddSrv(_info.InstanceName, Ttl, priority: 0, weight: 0, port: _info.Port, target: _info.HostName)
            .AddTxt(_info.InstanceName, Ttl, _info.TxtEntries)
            .AddA(_info.HostName, Ttl, _info.Address)
            .Build();
    }

    private static bool NameEquals(string a, string b)
        => string.Equals(a.TrimEnd('.'), b.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
}
