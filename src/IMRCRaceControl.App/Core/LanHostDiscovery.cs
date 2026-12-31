using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace IMRCRaceControl.Core;

// Discovery is deliberately independent of timing and the internet. The UDP
// reply is an advertisement, NOT authentication; a separate authenticated
// database connection must verify the host before any records are exchanged.
public sealed record LanHostAdvertisement(string HostId, string Name, string Address, int Port);

public sealed class LanHostDiscovery : IAsyncDisposable
{
    public const int DiscoveryPort = 48533;
    public const int DatabasePort = 48534;
    private const string Protocol = "IMRC-LAN-1";
    private sealed record Probe(string Protocol, string Nonce);
    private sealed record Reply(string Protocol, string Nonce, string HostId, string Name, int Port);
    private readonly UdpClient _socket;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listener;

    public static bool IsPrivateIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 ||
            (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
            (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    public LanHostDiscovery(string hostId, string name, int databasePort = DatabasePort,
        int discoveryPort = DiscoveryPort)
    {
        if (!Guid.TryParse(hostId, out _) || databasePort is < 1 or > 65535)
            throw new ArgumentException("Invalid LAN host identity or port.");
        _socket = new UdpClient(new IPEndPoint(IPAddress.Any, discoveryPort));
        _listener = ListenAsync(hostId, string.IsNullOrWhiteSpace(name) ? Environment.MachineName :
            name.Trim()[..Math.Min(name.Trim().Length, 80)], databasePort);
    }

    private async Task ListenAsync(string hostId, string name, int databasePort)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var packet = await _socket.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                if (packet.Buffer.Length > 512 || !IsPrivateIPv4(packet.RemoteEndPoint.Address)) continue;
                Probe? probe;
                try { probe = JsonSerializer.Deserialize<Probe>(packet.Buffer); }
                catch (JsonException) { continue; }
                if (probe?.Protocol != Protocol || !Guid.TryParse(probe.Nonce, out _)) continue;
                var reply = JsonSerializer.SerializeToUtf8Bytes(new Reply(Protocol, probe.Nonce, hostId, name, databasePort));
                await _socket.SendAsync(reply, packet.RemoteEndPoint, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { break; }
            catch (SocketException) when (!_stop.IsCancellationRequested)
            { await Task.Delay(500, _stop.Token).ConfigureAwait(false); }
        }
    }

    // Send both limited broadcast and directed subnet broadcasts. This covers
    // common Wi-Fi/Ethernet setups without scanning arbitrary IP addresses.
    private static IEnumerable<IPAddress> BroadcastTargets()
    {
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var item in nic.GetIPProperties().UnicastAddresses)
            {
                if (!IsPrivateIPv4(item.Address) || IPAddress.IsLoopback(item.Address) ||
                    item.IPv4Mask is not { } mask) continue;
                var ip = item.Address.GetAddressBytes();
                var m = mask.GetAddressBytes();
                targets.Add(new IPAddress(ip.Select((b, i) => (byte)(b | ~m[i])).ToArray()));
            }
        }
        return targets;
    }

    public static async Task<IReadOnlyList<LanHostAdvertisement>> FindAsync(
        TimeSpan timeout, CancellationToken cancellationToken = default,
        IPAddress? directedAddress = null, int discoveryPort = DiscoveryPort)
    {
        if (directedAddress is not null && !IsPrivateIPv4(directedAddress))
            throw new ArgumentException("Only local IPv4 addresses are supported.");
        using var socket = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        socket.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        var nonce = Guid.NewGuid().ToString("N");
        var request = JsonSerializer.SerializeToUtf8Bytes(new Probe(Protocol, nonce));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var found = new Dictionary<string, LanHostAdvertisement>(StringComparer.OrdinalIgnoreCase);
        var targets = directedAddress is null ? BroadcastTargets() : new[] { directedAddress };
        foreach (var target in targets)
        {
            try { await socket.SendAsync(request, new IPEndPoint(target, discoveryPort), deadline.Token).ConfigureAwait(false); }
            catch (SocketException) { /* a disconnected adapter is not fatal */ }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { break; }
        }
        while (!deadline.IsCancellationRequested)
        {
            try
            {
                var packet = await socket.ReceiveAsync(deadline.Token).ConfigureAwait(false);
                if (packet.Buffer.Length > 1024 || !IsPrivateIPv4(packet.RemoteEndPoint.Address)) continue;
                Reply? reply;
                try { reply = JsonSerializer.Deserialize<Reply>(packet.Buffer); }
                catch (JsonException) { continue; }
                if (reply?.Protocol != Protocol || reply.Nonce != nonce ||
                    !Guid.TryParse(reply.HostId, out _) || reply.Port is < 1 or > 65535 ||
                    string.IsNullOrWhiteSpace(reply.Name) || reply.Name.Length > 80) continue;
                var host = new LanHostAdvertisement(reply.HostId, reply.Name, packet.RemoteEndPoint.Address.ToString(), reply.Port);
                // Same host on Ethernet and Wi-Fi is one result, not two databases.
                found[host.HostId] = host;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { break; }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return found.Values.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.HostId).ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _socket.Dispose();
        try { await _listener.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
