using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;

namespace FintechBlockchain;

public sealed class P2pService : IDisposable
{
    private const int MaximumMessageBytes = 1_048_576;
    private readonly List<IPEndPoint> peers = [];
    private readonly object peerGate = new();
    private readonly ConcurrentDictionary<IPEndPoint, string> peerStates = new();
    private readonly Channel<Block> incoming = Channel.CreateBounded<Block>(32);
    private readonly Channel<string> notices = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly CancellationTokenSource stopping = new();
    private readonly SemaphoreSlim connections = new(8);
    private TcpListener? listener;
    private Task? listening;
    private Task? synchronizing;
    private Block[] published = [];

    public int? Port => (listener?.LocalEndpoint as IPEndPoint)?.Port;
    public string? ListenAddress => (listener?.LocalEndpoint as IPEndPoint)?.Address.ToString();
    public IReadOnlyList<IPEndPoint> Peers
    {
        get
        {
            lock (peerGate)
                return Array.AsReadOnly(peers.Select(peer => new IPEndPoint(peer.Address, peer.Port)).ToArray());
        }
    }

    public string GetPeerStatus(IPEndPoint peer) => peerStates.GetValueOrDefault(peer, "Not checked");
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

    public void AddPeer(string address, int port)
    {
        if (!IPAddress.TryParse(address, out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Enter an IPv4 address");
        ValidatePort(port);
        if (port == Port && (IPAddress.IsLoopback(ip) || ip.ToString() == ListenAddress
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

    public bool TryReadBlock(out Block? block) => incoming.Reader.TryRead(out block);
    public bool TryReadNotice(out string? notice) => notices.Reader.TryRead(out notice);

    public Task BroadcastBlock(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new NetworkMessage("BLOCK", JsonSerializer.SerializeToElement(block)));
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
            notices.Writer.TryWrite($"Sent block {index} to peer port {peer.Port}");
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
                if (message.Type != "BLOCK") throw new InvalidDataException("Unknown message type");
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
        if (peerStates.TryGetValue(peer, out string? previous) && previous == state) return;
        peerStates[peer] = state;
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

    public void Dispose()
    {
        stopping.Cancel();
        listener?.Stop();
        listening?.GetAwaiter().GetResult();
        synchronizing?.GetAwaiter().GetResult();
        connections.Dispose();
        stopping.Dispose();
    }
}
