using System.Net;

namespace FintechBlockchain;

public interface IPeerNetwork : IDisposable
{
    void PublishMempool(IReadOnlyList<MempoolEntry> entries);
    bool TryReadTransaction(out MempoolEntry? entry);
    bool TryReadSynchronizedPeer(out IPEndPoint? peer);
    Task BroadcastTransaction(MempoolEntry entry);
    Task ExchangeNetworkState(IReadOnlyList<IPEndPoint> targets);
    int? Port { get; }
    string? ListenAddress { get; }
    IReadOnlyList<IPEndPoint> Peers { get; }
    string GetPeerStatus(IPEndPoint peer);
    void PublishChain(IReadOnlyList<Block> blocks);
    void Synchronize(int nextIndex, string genesisHash, string previousHash);
    void Start(int port, string? address = null);
    void AddPeer(string address, int port);
    bool TryReadBlock(out Block? block);
    bool TryReadNotice(out string? notice);
    bool TryReadChain(out Block[]? chain);
    Task SyncChain();
    Task BroadcastBlock(Block block);
    void Stop();
}
