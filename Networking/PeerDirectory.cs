using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FintechBlockchain;

internal sealed class PeerDirectory
{
    private readonly List<IPEndPoint> peers = [];
    private readonly object peerGate = new();
    private readonly ConcurrentDictionary<IPEndPoint, string> peerStates = new();
    public IReadOnlyList<IPEndPoint> Snapshot
    {
        get
        {
            lock (peerGate)
                return Array.AsReadOnly(peers.Select(peer => new IPEndPoint(peer.Address, peer.Port)).ToArray());
        }
    }
    public string GetStatus(IPEndPoint peer) => peerStates.GetValueOrDefault(peer, "Not checked");
    public bool UpdateStatus(IPEndPoint peer, string state)
    {
        if (peerStates.TryGetValue(peer, out string? previous) && previous == state) return false;
        peerStates[peer] = state;
        return true;
    }
    public void ClearStatuses() => peerStates.Clear();

    public void Add(string address, int port, int? localPort, string? listenAddress)
    {
        if (!IPAddress.TryParse(address, out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Enter an IPv4 address");
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        if (port == localPort && (IPAddress.IsLoopback(ip) || ip.ToString() == listenAddress
            || NetworkInterface.GetAllNetworkInterfaces().Any(adapter =>
                adapter.GetIPProperties().UnicastAddresses.Any(item => item.Address.Equals(ip)))))
            throw new ArgumentException("Cannot add this node to itself");
        var endpoint = new IPEndPoint(ip, port);
        lock (peerGate)
        {
            if (peers.Contains(endpoint)) throw new ArgumentException("Peer already exists");
            if (peers.Count >= 16) throw new InvalidOperationException("Maximum 16 peers");
            peers.Add(endpoint);
        }
    }
}
