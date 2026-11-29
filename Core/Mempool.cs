namespace FintechBlockchain;

public sealed class Mempool(TimeProvider? timeProvider = null)
{
    public const int MaxOutgoingPerWallet = 3;
    public static readonly TimeSpan TransactionLifetime = TimeSpan.FromMinutes(2);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly Queue<MempoolEntry> pending = new();
    private readonly Queue<string> removalReasons = new();

    public int Count { get { RemoveExpired(); return pending.Count; } }
    public IReadOnlyList<MempoolEntry> Entries
    {
        get { RemoveExpired(); return Array.AsReadOnly(pending.ToArray()); }
    }
    public IReadOnlyList<Transaction> PendingTransactions =>
        Array.AsReadOnly(Entries.Select(entry => entry.Transaction).ToArray());

    internal MempoolEntry PrepareEntry(Transaction transaction, DateTimeOffset? receivedAt = null)
    {
        RemoveExpired();
        if (transaction.IsCoinbase)
            throw new ArgumentException("Mining rewards cannot enter the mempool");
        if (pending.Any(entry => entry.Transaction.Id == transaction.Id))
            throw new ArgumentException("Duplicate transaction ID in the mempool");
        if (pending.Count(entry => entry.Transaction.From == transaction.From) >= MaxOutgoingPerWallet)
            throw new ArgumentException("Sender already has 3 unconfirmed outgoing transactions");
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset arrival = receivedAt ?? now;
        if (arrival > now)
            throw new ArgumentException("Mempool arrival time cannot be in the future");
        if (now - arrival >= TransactionLifetime)
            throw new ArgumentException("Mempool lifetime of 2 minutes expired");
        return new MempoolEntry(transaction, arrival);
    }

    internal void EnqueueValidated(MempoolEntry entry) => pending.Enqueue(entry);

    public void RemoveExpired()
    {
        DateTimeOffset now = clock.GetUtcNow();
        int count = pending.Count;
        for (int index = 0; index < count; index++)
        {
            MempoolEntry entry = pending.Dequeue();
            if (now - entry.ReceivedAt >= TransactionLifetime)
                RecordRemoval(entry.Transaction.Id, "Mempool lifetime of 2 minutes expired");
            else pending.Enqueue(entry);
        }
    }

    internal void RecordRemoval(Guid? id, string reason)
    {
        removalReasons.Enqueue($"Transaction {id?.ToString() ?? "<missing ID>"} removed: {reason}");
    }

    public IReadOnlyList<string> TakeRemovalReasons()
    {
        RemoveExpired();
        string[] reasons = removalReasons.ToArray();
        removalReasons.Clear();
        return Array.AsReadOnly(reasons);
    }

    public IReadOnlyList<Transaction> Peek(int maxCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        return Array.AsReadOnly(PendingTransactions.Take(maxCount).ToArray());
    }

    internal void RemoveConfirmed(IReadOnlyList<Transaction> transactions)
    {
        var ids = transactions.Select(transaction => transaction.Id).ToHashSet();
        int count = pending.Count;
        for (int index = 0; index < count; index++)
        {
            MempoolEntry entry = pending.Dequeue();
            if (!ids.Contains(entry.Transaction.Id)) pending.Enqueue(entry);
        }
    }
}
