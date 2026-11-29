using System.Text.Json.Serialization;

namespace FintechBlockchain;

public sealed record Block
{
    private IReadOnlyList<Transaction> transactions = Array.AsReadOnly(Array.Empty<Transaction>());

    public IReadOnlyList<Transaction> Transactions
    {
        get => transactions;
        init => transactions = Array.AsReadOnly(value.ToArray());
    }

    private IReadOnlyList<string> originalTransactionHashes = Array.AsReadOnly(Array.Empty<string>());

    public IReadOnlyList<string> OriginalTransactionHashes
    {
        get => originalTransactionHashes;
        init => originalTransactionHashes = Array.AsReadOnly(value.ToArray());
    }

    [JsonInclude]
    public string MerkleRoot { get; internal set; } = string.Empty;

    internal void PrepareMerkleTree()
    {
        var merkle = new MerkleService();
        if (MerkleRoot.Length != 0)
        {
            if (!IsMerkleRootValid() || FindCorruptedTransactions().Count != 0
                || merkle.ComputeRootFromHashes(OriginalTransactionHashes) != MerkleRoot)
                throw new InvalidOperationException("Cannot mine a block with changed transaction commitments");
            return;
        }
        originalTransactionHashes = Array.AsReadOnly(Transactions.Select(merkle.ComputeTransactionHash).ToArray());
        MerkleRoot = merkle.ComputeRootFromHashes(OriginalTransactionHashes);
    }

    public bool IsMerkleRootValid() => new MerkleService().ComputeMerkleRoot(Transactions) == MerkleRoot;

    public MerkleProof GetMerkleProof(string transactionId)
    {
        if (!Guid.TryParse(transactionId, out Guid id)) throw new ArgumentException("Invalid transaction ID");
        int index = -1;
        for (int position = 0; position < Transactions.Count; position++)
            if (Transactions[position].Id == id) { index = position; break; }
        if (index < 0) throw new ArgumentException("Transaction not found in this block");
        var merkle = new MerkleService();
        if (OriginalTransactionHashes.Count != Transactions.Count
            || merkle.ComputeRootFromHashes(OriginalTransactionHashes) != MerkleRoot)
            throw new InvalidOperationException("Stored transaction hashes do not match the original MerkleRoot");
        return merkle.GetMerkleProof(OriginalTransactionHashes, id, index);
    }

    public IReadOnlyList<CorruptedTransaction> FindCorruptedTransactions()
    {
        var merkle = new MerkleService();
        var results = new List<CorruptedTransaction>();
        for (int index = 0; index < Math.Max(Transactions.Count, OriginalTransactionHashes.Count); index++)
        {
            string original = index < OriginalTransactionHashes.Count ? OriginalTransactionHashes[index] : "<missing>";
            string current = index < Transactions.Count ? merkle.ComputeTransactionHash(Transactions[index]) : "<missing>";
            if (original != current)
                results.Add(new CorruptedTransaction(index < Transactions.Count ? Transactions[index].Id : null,
                    index, original, current));
        }
        return results.AsReadOnly();
    }

    public int Index { get; init; }
    public DateTime TimeStamp { get; init; }
    public string Data { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string PreviousHash { get; init; } = string.Empty;
    public int DifficultyAtMining { get; init; } = 1;
    [JsonInclude]
    public long Nonce { get; internal set; }
    [JsonInclude]
    public long MiningAttempts { get; internal set; }
    [JsonInclude]
    public TimeSpan MiningDuration { get; internal set; }
    [JsonInclude]
    public string Hash { get; internal set; } = string.Empty;
}
