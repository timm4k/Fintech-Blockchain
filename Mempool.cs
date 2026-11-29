namespace FintechBlockchain;

public sealed class Mempool
{
    private readonly Queue<Transaction> pending = new();
    private readonly TransactionService transactionService = new();

    public int Count => pending.Count;
    public IReadOnlyList<Transaction> PendingTransactions => Array.AsReadOnly(pending.ToArray());

    internal void AddTransaction(Transaction transaction)
    {
        transactionService.ValidateTransaction(transaction);
        if (transaction.IsCoinbase)
            throw new ArgumentException("Mining rewards cannot enter the mempool");
        if (pending.Any(existing => existing.Id == transaction.Id))
            throw new ArgumentException("Duplicate transaction ID");
        pending.Enqueue(transaction);
    }

    public IReadOnlyList<Transaction> Peek(int maxCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        return Array.AsReadOnly(pending.Take(maxCount).ToArray());
    }

    internal void RemoveConfirmed(IReadOnlySet<Guid> confirmedIds)
    {
        int count = pending.Count;
        for (int index = 0; index < count; index++)
        {
            Transaction transaction = pending.Dequeue();
            if (!confirmedIds.Contains(transaction.Id)) pending.Enqueue(transaction);
        }
    }
}
