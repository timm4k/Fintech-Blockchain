namespace FintechBlockchain;

public sealed class NodeSession : IDisposable
{
    private readonly IBlockchainStorage storage;
    private bool disposed;
    private readonly HashSet<Guid> relayedTransactions = [];
    private readonly Queue<Guid> relayOrder = new();
    private DateTime nextChainSynchronization = DateTime.MinValue;
    private DateTime nextSynchronization = DateTime.MinValue;
    private BlockChain chain => Chain;
    private IPeerNetwork network => Network;
    public BlockChain Chain { get; }
    public IPeerNetwork Network { get; }
    public TransactionVerificationCenter Verification { get; } = new();
    public bool HasUnsavedChanges { get; private set; }
    public event Action<string, string, bool>? Notice;

    public NodeSession(IBlockchainStorage storage, IPeerNetwork network, Action<long, TimeSpan> progress)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(progress);
        this.storage = storage;
        Network = network;
        Chain = storage.Load(progress);
        PublishState();
    }

    public TransactionVerificationResult SubmitTransaction(Transaction transaction)
    {
        var result = Verification.Submit(chain, transaction);
        if (!result.IsValid) return result;
        MarkChanged();
        SaveChanges();
        RememberTransaction(transaction.Id);
        var entry = chain.Mempool.Entries.Single(item => item.Transaction.Id == transaction.Id);
        network.BroadcastTransaction(entry).GetAwaiter().GetResult();
        return result;
    }

    public Block MineBlock(string author)
    {
        Block block = chain.MinePending(author);
        MarkChanged();
        SaveChanges();
        network.BroadcastBlock(block).GetAwaiter().GetResult();
        return block;
    }

    public void MarkChanged() => HasUnsavedChanges = true;
    private void Report(string label, string message, bool highlight = false) => Notice?.Invoke(label, message, highlight);
    private void PublishState()
    {
        network.PublishChain(chain.Chain);
        network.PublishMempool(chain.Mempool.Entries);
    }

    public void ReportMempoolRemovals()
    {
        var reasons = chain.Mempool.TakeRemovalReasons();
        foreach (string reason in reasons) Report("Removed", reason, true);
        if (reasons.Count > 0) HasUnsavedChanges = true;
    }

    public void SaveChanges()
    {
        ReportMempoolRemovals();
        if (!HasUnsavedChanges) return;
        storage.Save(chain);
        PublishState();
        HasUnsavedChanges = false;
    }

    public void Tick()
    {
        while (network.TryReadChain(out Block[]? candidate))
        {
            if (candidate is null) continue;
            if (chain.TryReplaceChain(candidate, out string result, allowBootstrap: chain.Chain.Count == 1))
            {
                HasUnsavedChanges = true;
                SaveChanges();
                network.PublishChain(chain.Chain);
            }
            Report("Sync", result, true);
        }
        if (network.Port is not null && DateTime.UtcNow >= nextChainSynchronization)
        {
            _ = network.SyncChain();
            nextChainSynchronization = DateTime.UtcNow.AddSeconds(15);
        }
        bool advanced = false;
        while (network.TryReadBlock(out Block? block))
        {
            if (block is null) continue;
            if (chain.TryAddBlock(block, out string reason))
            {
                HasUnsavedChanges = true;
                network.PublishChain(chain.Chain);
                advanced = true;
                SaveChanges();
                network.BroadcastBlock(block).GetAwaiter().GetResult();
            }
            Report("Peer block", $"{block.Index}: {reason}", true);
        }
        if (advanced || DateTime.UtcNow >= nextSynchronization)
        {
            network.Synchronize(chain.Chain.Count, chain.Chain[0].Hash, chain.Chain[^1].Hash);
            nextSynchronization = DateTime.UtcNow.AddSeconds(2);
        }
        ProcessNetworkTransactions();
        while (network.TryReadNotice(out string? notice))
            if (notice is not null) Report("Network", notice);
    }

    private void ProcessNetworkTransactions()
    {
        var synchronized = new List<System.Net.IPEndPoint>();
        while (network.TryReadSynchronizedPeer(out var peer)) if (peer is not null) synchronized.Add(peer);
        if (synchronized.Count > 0) _ = network.ExchangeNetworkState(synchronized);
        while (network.TryReadTransaction(out MempoolEntry? entry))
        {
            if (entry?.Transaction is null) continue;
            Transaction transaction = entry.Transaction;
            if (relayedTransactions.Contains(transaction.Id)
                || chain.IsAlreadyInChain(transaction.Id.ToString())
                || chain.Mempool.PendingTransactions.Any(item => item.Id == transaction.Id)) continue;
            try
            {
                chain.SubmitTransaction(transaction, entry.ReceivedAt);
                RememberTransaction(transaction.Id);
                HasUnsavedChanges = true;
                SaveChanges();
                network.BroadcastTransaction(entry).GetAwaiter().GetResult();
                Report("Transaction", $"{transaction.Id}: Accepted and relayed");
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException)
            { Report("Transaction", $"{transaction.Id}: Rejected: {exception.Message}", true); }
        }
    }

    private void RememberTransaction(Guid id)
    {
        if (!relayedTransactions.Add(id)) return;
        relayOrder.Enqueue(id);
        if (relayOrder.Count > 4096) relayedTransactions.Remove(relayOrder.Dequeue());
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Network.Dispose();
    }
}
