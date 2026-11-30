using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;

namespace FintechBlockchain;

public sealed class P2pService : IPeerNetwork
{
    private const int MaximumMessageBytes = 1_048_576;
    private readonly PeerDirectory peerDirectory = new();
    private readonly Channel<Block> incoming = Channel.CreateBounded<Block>(32);
    private readonly Channel<string> notices = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        { FullMode = BoundedChannelFullMode.DropOldest });
    private CancellationTokenSource stopping = new();
    private readonly Channel<Block[]> incomingChains = Channel.CreateBounded<Block[]>(2);
    private Task? chainSynchronization;
    private readonly SemaphoreSlim connections = new(8);
    private TcpListener? listener;
    private Task? listening;
    private Task? synchronizing;
    private Block[] published = [];
    private MempoolEntry[] publishedMempool = [];
    private readonly Channel<MempoolEntry> incomingTransactions = Channel.CreateBounded<MempoolEntry>(256);
    private readonly Channel<IPEndPoint> synchronizedPeers = Channel.CreateBounded<IPEndPoint>(32);
    private Task? exchanging;

    public void PublishMempool(IReadOnlyList<MempoolEntry> entries) => Volatile.Write(ref publishedMempool, entries.ToArray());
    public bool TryReadTransaction(out MempoolEntry? entry) => incomingTransactions.Reader.TryRead(out entry);
    public bool TryReadSynchronizedPeer(out IPEndPoint? peer) => synchronizedPeers.Reader.TryRead(out peer);

    public Task BroadcastTransaction(MempoolEntry entry)
    {
        if (Port is null) return Task.CompletedTask;
        Block[] snapshot = Volatile.Read(ref published);
        var message = new NetworkMessage("NEW_TRANSACTION", JsonSerializer.SerializeToElement(new TransactionAnnouncement(snapshot[0].Hash, entry)));
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        return Task.WhenAll(Peers.Select(peer => SendBlockAsync(peer, bytes, -1)));
    }

    public Task ExchangeNetworkState(IReadOnlyList<IPEndPoint> targets)
    {
        if (Port is null) return Task.CompletedTask;
        if (exchanging is { IsCompleted: false }) return exchanging;
        exchanging = Task.WhenAll(targets.Select(ExchangePeerAsync));
        return exchanging;
    }

    private async Task ExchangePeerAsync(IPEndPoint peer)
    {
        foreach (string type in new[] { "GET_PEERS", "GET_MEMPOOL" })
        {
            using var timeout = CreateTimeout();
            try
            {
                Block[] snapshot = Volatile.Read(ref published);
                using var client = new TcpClient(peer.AddressFamily);
                await client.ConnectAsync(peer.Address, peer.Port, timeout.Token).ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                var request = new NetworkMessage(type, JsonSerializer.SerializeToElement(new StateRequest(snapshot[0].Hash, snapshot[^1].Hash, Port ?? 0)));
                await WriteFrame(stream, JsonSerializer.SerializeToUtf8Bytes(request), timeout.Token).ConfigureAwait(false);
                NetworkMessage response = await ReadFrame(stream, timeout.Token).ConfigureAwait(false);
                if (response.Type == "CHAIN_CHANGED") return;
                if (type == "GET_PEERS" && response.Type == "PEERS")
                {
                    PeerAddress[] addresses = response.Data.Deserialize<PeerAddress[]>() ?? throw new InvalidDataException("Missing peers");
                    if (addresses.Length > 17) throw new InvalidDataException("Too many peers");
                    foreach (PeerAddress? address in addresses)
                        if (address is not null) LearnPeer(address.Address, address.Port);
                }
                else if (type == "GET_MEMPOOL" && response.Type == "MEMPOOL")
                {
                    MempoolEntry[] entries = response.Data.Deserialize<MempoolEntry[]>() ?? throw new InvalidDataException("Missing mempool");
                    foreach (MempoolEntry entry in entries)
                        if (entry is not null && !incomingTransactions.Writer.TryWrite(entry)) break;
                }
                else throw new InvalidDataException("Unexpected network state response");
            }
            catch (Exception exception) when (IsNetworkError(exception))
            { if (!stopping.IsCancellationRequested) UpdatePeer(peer, $"Unavailable ({exception.GetType().Name})"); }
        }
    }

    private void LearnPeer(string address, int port)
    {
        try { AddPeer(address, port); notices.Writer.TryWrite($"Discovered peer port {port}"); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException) { }
    }

    public int? Port => (listener?.LocalEndpoint as IPEndPoint)?.Port;
    public string? ListenAddress => (listener?.LocalEndpoint as IPEndPoint)?.Address.ToString();
    public IReadOnlyList<IPEndPoint> Peers => peerDirectory.Snapshot;
    public string GetPeerStatus(IPEndPoint peer) => peerDirectory.GetStatus(peer);
    public void PublishChain(IReadOnlyList<Block> blocks) => Volatile.Write(ref published, blocks.ToArray());

    public void Synchronize(int nextIndex, string genesisHash, string previousHash)
    {
        if (listener is null || synchronizing is { IsCompleted: false }) return;
        synchronizing = Task.WhenAll(Peers.Select(peer => RequestBlockAsync(peer, nextIndex, genesisHash, previousHash)));
    }

    public void Start(int port, string? address = null)
    {
        ValidatePort(port);
        if (listener is not null) throw new InvalidOperationException("Listener already started");
        IPAddress bindAddress = IPAddress.Any;
        if (address is not null && (!IPAddress.TryParse(address, out bindAddress!) || bindAddress.AddressFamily != AddressFamily.InterNetwork))
            throw new ArgumentException("Enter a local IPv4 address");
        var candidate = new TcpListener(bindAddress, port);
        candidate.Start();
        listener = candidate;
        listening = ListenAsync();
    }

    public void AddPeer(string address, int port) => peerDirectory.Add(address, port, Port, ListenAddress);

    public bool TryReadBlock(out Block? block) => incoming.Reader.TryRead(out block);
    public bool TryReadNotice(out string? notice) => notices.Reader.TryRead(out notice);

    public bool TryReadChain(out Block[]? chain) => incomingChains.Reader.TryRead(out chain);

    public Task SyncChain()
    {
        if (listener is null) throw new InvalidOperationException("Start the node first");
        if (Volatile.Read(ref published).Length == 0) throw new InvalidOperationException("Publish the local history before synchronization");
        if (chainSynchronization is { IsCompleted: false }) return chainSynchronization;
        chainSynchronization = Task.WhenAll(Peers.Select(RequestChainAsync));
        return chainSynchronization;
    }

    private async Task RequestChainAsync(IPEndPoint peer)
    {
        using var timeout = CreateTimeout();
        try
        {
            using var client = new TcpClient(peer.AddressFamily);
            await client.ConnectAsync(peer.Address, peer.Port, timeout.Token).ConfigureAwait(false);
            using NetworkStream stream = client.GetStream();
            Block[] snapshot = Volatile.Read(ref published);
            var request = new NetworkMessage("GET_CHAIN", JsonSerializer.SerializeToElement(new ChainRequest(snapshot[0].Hash, snapshot[^1].Hash, snapshot.Length == 1)));
            await WriteFrame(stream, JsonSerializer.SerializeToUtf8Bytes(request), timeout.Token).ConfigureAwait(false);
            NetworkMessage response = await ReadFrame(stream, timeout.Token).ConfigureAwait(false);
            if (response.Type == "NETWORK_MISMATCH") { UpdatePeer(peer, "Different network genesis"); return; }
            if (response.Type == "UP_TO_DATE") { UpdatePeer(peer, "Reachable"); synchronizedPeers.Writer.TryWrite(peer); return; }
            if (response.Type != "CHAIN") throw new InvalidDataException("Unexpected chain response");
            Block[] candidate = response.Data.Deserialize<Block[]>() ?? throw new InvalidDataException("Missing chain");
            if (!incomingChains.Writer.TryWrite(candidate)) throw new InvalidDataException("Chain queue is full; retry synchronization");
            synchronizedPeers.Writer.TryWrite(peer);
            UpdatePeer(peer, "Reachable");
            notices.Writer.TryWrite($"Chain received from peer port {peer.Port}; queued for validation");
        }
        catch (Exception exception) when (IsNetworkError(exception))
        { if (!stopping.IsCancellationRequested) UpdatePeer(peer, $"Unavailable ({exception.GetType().Name})"); }
    }

    public Task BroadcastBlock(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (Port is null) return Task.CompletedTask;
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new NetworkMessage("NEW_BLOCK", JsonSerializer.SerializeToElement(block)));
        if (bytes.Length > MaximumMessageBytes) throw new InvalidDataException("Block message exceeds 1 MiB");
        return Task.WhenAll(Peers.Select(peer => SendBlockAsync(peer, bytes, block.Index)));
    }

    private async Task SendBlockAsync(IPEndPoint peer, byte[] bytes, int index)
    {
        using var timeout = CreateTimeout();
        try
        {
            using var client = new TcpClient(peer.AddressFamily);
            await client.ConnectAsync(peer.Address, peer.Port, timeout.Token).ConfigureAwait(false);
            using NetworkStream stream = client.GetStream();
            await WriteFrame(stream, bytes, timeout.Token).ConfigureAwait(false);
            UpdatePeer(peer, "Reachable");
            if (index >= 0) notices.Writer.TryWrite($"Sent block {index} to peer port {peer.Port}");
        }
        catch (Exception exception) when (IsNetworkError(exception))
        { if (!stopping.IsCancellationRequested) UpdatePeer(peer, $"Unavailable ({exception.GetType().Name})"); }
    }

    private async Task ListenAsync()
    {
        var clients = new List<Task>();
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                TcpClient client = await listener!.AcceptTcpClientAsync(stopping.Token).ConfigureAwait(false);
                if (!connections.Wait(0)) { client.Dispose(); continue; }
                clients.RemoveAll(task => task.IsCompleted);
                clients.Add(HandleClientAsync(client));
            }
        }
        catch (Exception exception) when (IsNetworkError(exception))
        { if (!stopping.IsCancellationRequested) notices.Writer.TryWrite($"Listener stopped: {exception.GetType().Name}"); }
        finally { await Task.WhenAll(clients).ConfigureAwait(false); }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        using (var timeout = CreateTimeout())
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                NetworkMessage message = await ReadFrame(stream, timeout.Token).ConfigureAwait(false);
                if (message.Type == "NEW_TRANSACTION")
                {
                    var announcement = message.Data.Deserialize<TransactionAnnouncement>() ?? throw new InvalidDataException("Missing transaction");
                    Block[] snapshot = Volatile.Read(ref published);
                    if (snapshot.Length == 0 || announcement.GenesisHash != snapshot[0].Hash) throw new InvalidDataException("Different genesis");
                    if (announcement.Entry is null || !incomingTransactions.Writer.TryWrite(announcement.Entry)) throw new InvalidDataException("Transaction queue full or missing entry");
                    return;
                }
                if (message.Type is "GET_PEERS" or "GET_MEMPOOL")
                {
                    var request = message.Data.Deserialize<StateRequest>() ?? throw new InvalidDataException("Missing state request");
                    Block[] snapshot = Volatile.Read(ref published);
                    NetworkMessage response;
                    if (snapshot.Length == 0 || snapshot[0].Hash != request.GenesisHash || snapshot[^1].Hash != request.TipHash)
                        response = new("CHAIN_CHANGED", JsonSerializer.SerializeToElement(0));
                    else if (message.Type == "GET_PEERS")
                    {
                        if (client.Client.RemoteEndPoint is IPEndPoint remote) LearnPeer(remote.Address.ToString(), request.ListenPort);
                        var addresses = Peers.Select(peer => new PeerAddress(peer.Address.ToString(), peer.Port))
                            .Append(new PeerAddress(LocalPeerAddress.Get(), Port ?? 0)).ToArray();
                        response = new("PEERS", JsonSerializer.SerializeToElement(addresses));
                    }
                    else
                    {
                        var entries = Volatile.Read(ref publishedMempool).Where(entry => DateTimeOffset.UtcNow - entry.ReceivedAt < Mempool.TransactionLifetime).ToArray();
                        response = new("MEMPOOL", JsonSerializer.SerializeToElement(entries));
                    }
                    await WriteFrame(stream, JsonSerializer.SerializeToUtf8Bytes(response), timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (message.Type == "GET_CHAIN")
                {
                    Block[] snapshot = Volatile.Read(ref published);
                    ChainRequest request = message.Data.Deserialize<ChainRequest>() ?? throw new InvalidDataException("Missing chain request");
                    NetworkMessage response = snapshot.Length == 0 || (request.GenesisHash != snapshot[0].Hash && !request.Bootstrap)
                        ? new("NETWORK_MISMATCH", JsonSerializer.SerializeToElement(0))
                        : request.TipHash == snapshot[^1].Hash
                            ? new("UP_TO_DATE", JsonSerializer.SerializeToElement(snapshot.Length))
                            : new("CHAIN", JsonSerializer.SerializeToElement(snapshot));
                    await WriteFrame(stream, JsonSerializer.SerializeToUtf8Bytes(response), timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (message.Type == "GET_BLOCK")
                {
                    BlockRequest request = message.Data.Deserialize<BlockRequest>() ?? throw new InvalidDataException("Missing request");
                    Block[] snapshot = Volatile.Read(ref published);
                    NetworkMessage response;
                    if (snapshot.Length == 0 || request.GenesisHash != snapshot[0].Hash)
                        response = new("NETWORK_MISMATCH", JsonSerializer.SerializeToElement(request.Index));
                    else if (request.Index < 0 || request.Index >= snapshot.Length)
                        response = new("NOT_FOUND", JsonSerializer.SerializeToElement(request.Index));
                    else if (snapshot[request.Index].PreviousHash != request.PreviousHash)
                        response = new("BRANCH_MISMATCH", JsonSerializer.SerializeToElement(request.Index));
                    else response = new("BLOCK", JsonSerializer.SerializeToElement(snapshot[request.Index]));
                    await WriteFrame(stream, JsonSerializer.SerializeToUtf8Bytes(response), timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (message.Type is not ("BLOCK" or "NEW_BLOCK")) throw new InvalidDataException("Unknown message type");
                Block block = message.Data.Deserialize<Block>() ?? throw new InvalidDataException("Missing block");
                if (!incoming.Writer.TryWrite(block)) throw new InvalidDataException("Incoming queue is full");
                notices.Writer.TryWrite($"Received block {block.Index}; queued for validation");
            }
            catch (Exception exception) when (IsNetworkError(exception))
            { if (!stopping.IsCancellationRequested) notices.Writer.TryWrite($"Network message rejected: {exception.GetType().Name}"); }
            finally { connections.Release(); }
        }
    }

    private async Task RequestBlockAsync(IPEndPoint peer, int index, string genesisHash, string previousHash)
    {
        using var timeout = CreateTimeout();
        try
        {
            using var client = new TcpClient(peer.AddressFamily);
            await client.ConnectAsync(peer.Address, peer.Port, timeout.Token).ConfigureAwait(false);
            using NetworkStream stream = client.GetStream();
            var request = new NetworkMessage("GET_BLOCK", JsonSerializer.SerializeToElement(new BlockRequest(index, genesisHash, previousHash)));
            await WriteFrame(stream, JsonSerializer.SerializeToUtf8Bytes(request), timeout.Token).ConfigureAwait(false);
            NetworkMessage response = await ReadFrame(stream, timeout.Token).ConfigureAwait(false);
            if (response.Type is "NETWORK_MISMATCH" or "BRANCH_MISMATCH")
            { UpdatePeer(peer, response.Type == "NETWORK_MISMATCH" ? "Different network genesis" : "Different branch"); return; }
            UpdatePeer(peer, "Reachable");
            if (response.Type == "NOT_FOUND") return;
            if (response.Type != "BLOCK") throw new InvalidDataException("Unexpected response");
            Block block = response.Data.Deserialize<Block>() ?? throw new InvalidDataException("Missing block");
            if (block.Index != index || block.PreviousHash != previousHash) throw new InvalidDataException("Unexpected block or branch");
            if (incoming.Writer.TryWrite(block)) notices.Writer.TryWrite($"Recovery: fetched block {index} from peer port {peer.Port}");
        }
        catch (Exception exception) when (IsNetworkError(exception))
        { if (!stopping.IsCancellationRequested) UpdatePeer(peer, $"Unavailable ({exception.GetType().Name})"); }
    }

    private void UpdatePeer(IPEndPoint peer, string state)
    {
        if (!peerDirectory.UpdateStatus(peer, state)) return;
        notices.Writer.TryWrite($"Peer port {peer.Port}: {state}");
    }

    private CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        return timeout;
    }

    private static bool IsNetworkError(Exception exception) => exception is SocketException or IOException
        or OperationCanceledException or InvalidDataException or JsonException or ArgumentException or InvalidOperationException;

    private static void ValidatePort(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
    }

    private static async Task WriteFrame(NetworkStream stream, byte[] bytes, CancellationToken token)
    {
        if (bytes.Length <= 0 || bytes.Length > MaximumMessageBytes) throw new InvalidDataException("Invalid message size");
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, bytes.Length);
        await stream.WriteAsync(prefix, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private static async Task<NetworkMessage> ReadFrame(NetworkStream stream, CancellationToken token)
    {
        byte[] prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (size <= 0 || size > MaximumMessageBytes) throw new InvalidDataException("Invalid message size");
        byte[] bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<NetworkMessage>(bytes) ?? throw new InvalidDataException("Missing message");
    }

    public void Stop()
    {
        stopping.Cancel();
        listener?.Stop();
        listening?.GetAwaiter().GetResult();
        synchronizing?.GetAwaiter().GetResult();
        chainSynchronization?.GetAwaiter().GetResult();
        exchanging?.GetAwaiter().GetResult();
        listener = null;
        listening = null;
        synchronizing = null;
        chainSynchronization = null;
        exchanging = null;
        while (incomingTransactions.Reader.TryRead(out _)) { }
        while (synchronizedPeers.Reader.TryRead(out _)) { }
        while (incoming.Reader.TryRead(out _)) { }
        while (incomingChains.Reader.TryRead(out _)) { }
        peerDirectory.ClearStatuses();
        stopping.Dispose();
        stopping = new CancellationTokenSource();
    }
    public void Dispose()
    {
        Stop();
        stopping.Dispose();
        connections.Dispose();
    }
}
