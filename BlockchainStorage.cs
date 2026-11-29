using System.Text.Json;

namespace FintechBlockchain;

public sealed class BlockchainStorage(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public BlockChain Load(Action<long, TimeSpan> reportProgress)
    {
        if (!File.Exists(path)) return new BlockChain(2, reportProgress);
        using FileStream stream = File.OpenRead(path);
        StoredLedger ledger = JsonSerializer.Deserialize<StoredLedger>(stream, Options)
            ?? throw new InvalidDataException("Storage is empty");
        if (ledger.Blocks is null || ledger.Blocks.Any(block => block is null))
            throw new InvalidDataException("Storage requires blocks");
        if (ledger.Blocks.Any(block => string.IsNullOrEmpty(block.MerkleRoot)))
            throw new InvalidDataException("Stored ledger uses the old block format without MerkleRoot, start a new ledger");
        BlockChain chain = BlockChain.Restore(ledger.Blocks, ledger.Difficulty,
            ledger.AdjustmentInterval, ledger.TargetBlockTime, reportProgress);
        foreach (Transaction? transaction in ledger.Pending ?? [])
        {
            DateTimeOffset? arrival = transaction is not null
                && ledger.PendingArrivalTimes is not null
                && ledger.PendingArrivalTimes.TryGetValue(transaction.Id, out DateTimeOffset storedArrival)
                    ? storedArrival : null;
            chain.RestorePendingTransaction(transaction, arrival);
        }
        return chain;
    }

    public void Save(BlockChain chain)
    {
        InvalidBlockResult? invalid = chain.FindFirstInvalidBlock();
        if (invalid is not null)
            throw new InvalidOperationException($"Cannot save block {invalid.Index}: {invalid.Reason}");
        IReadOnlyList<MempoolEntry> entries = chain.Mempool.Entries;
        Transaction[] pending = entries.Select(entry => entry.Transaction).ToArray();
        chain.ValidatePendingTransactions(pending);
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporaryPath = fullPath + ".tmp";
        var ledger = new StoredLedger(chain.Chain.ToList(), chain.Difficulty,
            chain.AdjustmentInterval, chain.TargetBlockTime, pending.ToList(),
            entries.ToDictionary(entry => entry.Transaction.Id, entry => entry.ReceivedAt));
        using (FileStream stream = File.Create(temporaryPath))
        {
            JsonSerializer.Serialize(stream, ledger, Options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporaryPath, fullPath, overwrite: true);
    }

    private sealed record StoredLedger(List<Block> Blocks,
        int Difficulty, int AdjustmentInterval, TimeSpan TargetBlockTime,
        List<Transaction>? Pending = null, Dictionary<Guid, DateTimeOffset>? PendingArrivalTimes = null);
}
