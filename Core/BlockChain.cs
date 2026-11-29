namespace FintechBlockchain;

public sealed class BlockChain
{
    public const int HalvingInterval = 5;
    private const long InitialRewardSatoshis = 5_000_000_000;
    private const decimal SatoshisPerBitcoin = 100_000_000m;
    internal const int TransactionLimit = 7;
    public int MaxTransactionsPerBlock => TransactionLimit;
    public Mempool Mempool { get; } = new();
    private readonly List<Block> blocks = [];
    private readonly HashingService hashingService = new();
    private readonly MiningService miningService;
    private readonly BalanceService balanceService = new();
    private readonly Action<long, TimeSpan>? reportProgress;

    public IReadOnlyList<Block> Chain { get; }
    public int Difficulty { get; private set; }
    public int AdjustmentInterval { get; }
    public TimeSpan TargetBlockTime { get; }

    public BlockChain(
        int difficulty = 1,
        Action<long, TimeSpan>? reportProgress = null,
        int adjustmentInterval = 3,
        TimeSpan? targetBlockTime = null)
        : this(difficulty, reportProgress, adjustmentInterval, targetBlockTime, true)
    {
    }

    private BlockChain(int difficulty, Action<long, TimeSpan>? reportProgress,
        int adjustmentInterval, TimeSpan? targetBlockTime, bool createGenesis)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(difficulty, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(difficulty, 64);
        ArgumentOutOfRangeException.ThrowIfLessThan(adjustmentInterval, 1);
        TimeSpan target = targetBlockTime ?? TimeSpan.FromSeconds(0.5);
        if (target <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(targetBlockTime), "Target block time must be positive.");
        }

        AdjustmentInterval = adjustmentInterval;
        TargetBlockTime = target;
        miningService = new MiningService(hashingService);
        Difficulty = difficulty;
        this.reportProgress = reportProgress;
        Chain = blocks.AsReadOnly();

        if (!createGenesis) return;

        var genesisBlock = new Block
        {
            Index = 0,
            TimeStamp = DateTime.UtcNow,
            Data = "Genesis Block",
            Author = hashingService.ComputeHash("author:genesis"),
            PreviousHash = "0",
            DifficultyAtMining = Difficulty
        };

        miningService.MineBlock(genesisBlock, reportProgress);
        blocks.Add(genesisBlock);
    }

    public bool IsAlreadyInChain(string txId)
    {
        return Guid.TryParse(txId, out Guid id)
            && blocks.Any(block => block.Transactions.Any(transaction => transaction.Id == id));
    }

    public void SubmitTransaction(Transaction transaction) => SubmitTransaction(transaction, null);

    internal void SubmitTransaction(Transaction transaction, DateTimeOffset? receivedAt)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (IsAlreadyInChain(transaction.Id.ToString()))
            throw new ArgumentException("Transaction is already confirmed in the blockchain");
        TransactionService.Validate(transaction);
        if (transaction.IsCoinbase)
            throw new ArgumentException("Only the blockchain can add mining rewards");
        MempoolEntry entry = Mempool.PrepareEntry(transaction, receivedAt);
        balanceService.ValidateSpending(Mempool.PendingTransactions.Append(transaction), blocks);
        Mempool.EnqueueValidated(entry);
    }

    internal void RestorePendingTransaction(Transaction? transaction, DateTimeOffset? receivedAt)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(transaction);
            if (receivedAt is null)
                throw new ArgumentException("Stored mempool arrival time is missing; the original lifetime cannot be verified");
            if (DateTimeOffset.UtcNow - receivedAt.Value >= Mempool.TransactionLifetime)
                throw new ArgumentException("Mempool lifetime of 2 minutes expired");
            SubmitTransaction(transaction, receivedAt);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException)
        {
            Mempool.RecordRemoval(transaction?.Id, exception.Message);
        }
    }

    public decimal GetCurrentReward()
    {
        return GetRewardForBlock(blocks.Count);
    }

    internal static decimal GetRewardForBlock(int blockIndex)
    {
        if (blockIndex <= 0) return 0m;
        int halvings = (blockIndex - 1) / HalvingInterval;
        if (halvings >= 63) return 0m;
        return (InitialRewardSatoshis >> halvings) / SatoshisPerBitcoin;
    }

    public Block MinePending(string author)
    {
        IReadOnlyList<Transaction> batch = Mempool.Peek(MaxTransactionsPerBlock);
        WalletService.RequireAddress(author);
        if (!IsValid()) throw new InvalidOperationException("Cannot mine a block on an invalid blockchain");
        ValidatePendingTransactions(batch);
        Transaction reward = Transaction.CreateCoinbaseTransaction(author, GetCurrentReward());
        var block = new Block
        {
            Index = blocks.Count,
            TimeStamp = DateTime.UtcNow,
            Data = "Transactions",
            Author = author,
            PreviousHash = blocks[^1].Hash,
            DifficultyAtMining = Difficulty,
            Transactions = [reward, .. batch]
        };
        AppendBlock(block);
        Mempool.RemoveConfirmed(batch);
        return block;
    }

    public bool TryAddBlock(Block block, out string reason)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (block.Index != blocks.Count || block.PreviousHash != blocks[^1].Hash)
        { reason = "Block does not extend the current tip (duplicate, fork or missing history)"; return false; }
        if (block.DifficultyAtMining != Difficulty)
        { reason = "Block difficulty does not match the expected next difficulty"; return false; }
        InvalidBlockResult? invalid = new BlockchainValidator().FindFirstInvalidBlock(blocks.Append(block).ToArray());
        if (invalid is not null) { reason = invalid.ToString(); return false; }
        blocks.Add(block);
        if (block.Index % AdjustmentInterval == 0) AdjustDifficulty();
        Mempool.RemoveConfirmed(block.Transactions);
        var retained = new List<Transaction>();
        foreach (Transaction transaction in Mempool.PendingTransactions)
        {
            try
            {
                balanceService.ValidateSpending(retained.Append(transaction), blocks);
                retained.Add(transaction);
            }
            catch (Exception exception) when (exception is InvalidOperationException or OverflowException)
            {
                Mempool.RemoveConfirmed([transaction]);
                Mempool.RecordRemoval(transaction.Id, "New confirmed block invalidated pending spending: " + exception.Message);
            }
        }
        reason = "Block accepted";
        return true;
    }

    public decimal GetBalance(string address)
    {
        return balanceService.GetBalance(address, blocks);
    }

    public decimal GetAvailableBalance(string address)
    {
        return balanceService.GetAvailableBalance(address, blocks, Mempool.PendingTransactions);
    }

    internal void ValidatePendingTransactions(IEnumerable<Transaction> transactions)
    {
        IReadOnlyList<Transaction> snapshot = transactions as IReadOnlyList<Transaction> ?? transactions.ToArray();
        var confirmedIds = blocks.SelectMany(block => block.Transactions).Select(transaction => transaction.Id).ToHashSet();
        var batchIds = new HashSet<Guid>();
        for (int position = 0; position < snapshot.Count; position++)
        {
            Transaction transaction = snapshot[position];
            try
            {
                TransactionService.Validate(transaction);
                if (transaction.IsCoinbase) throw new ArgumentException("Only the blockchain can add mining rewards");
                if (confirmedIds.Contains(transaction.Id))
                    throw new ArgumentException("Transaction is already confirmed in the blockchain");
                if (!batchIds.Add(transaction.Id))
                    throw new ArgumentException("Duplicate transaction ID in the submitted list");
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"Transaction at position {position + 1}: {exception.Message}", exception);
            }
        }
        balanceService.ValidateSpending(snapshot, blocks);
    }

    private void AppendBlock(Block block)
    {
        miningService.MineBlock(block, reportProgress);
        blocks.Add(block);
        if (block.Index % AdjustmentInterval == 0) AdjustDifficulty();
    }

    public static BlockChain Restore(IReadOnlyList<Block> savedBlocks, int difficulty,
        int adjustmentInterval, TimeSpan targetBlockTime, Action<long, TimeSpan>? reportProgress = null)
    {
        ArgumentNullException.ThrowIfNull(savedBlocks);
        var chain = new BlockChain(difficulty, reportProgress, adjustmentInterval, targetBlockTime, false);
        chain.blocks.AddRange(savedBlocks);
        InvalidBlockResult? invalid = chain.FindFirstInvalidBlock();
        if (invalid is not null)
            throw new InvalidDataException($"Stored {invalid}");
        return chain;
    }

    private void AdjustDifficulty()
    {
        int start = Math.Max(0, blocks.Count - 1 - AdjustmentInterval);
        double averageTicks = (blocks[^1].TimeStamp - blocks[start].TimeStamp).Ticks
            / (double)(blocks.Count - 1 - start);

        if (averageTicks < TargetBlockTime.Ticks / 2.0)
        {
            Difficulty = Math.Min(64, Difficulty + 1);
        }
        else if (averageTicks > TargetBlockTime.Ticks * 2.0)
        {
            Difficulty = Math.Max(1, Difficulty - 1);
        }
    }

    public Block? FindBlockByIndex(int index)
    {
        return index >= 0 && index < blocks.Count ? blocks[index] : null;
    }

    public (Transaction Transaction, int BlockIndex)? FindTransactionById(Guid id)
    {
        foreach (Block block in blocks)
        {
            Transaction? transaction = block.Transactions.FirstOrDefault(tx => tx.Id == id);
            if (transaction is not null) return (transaction, block.Index);
        }
        return null;
    }

    public IReadOnlyList<(Transaction Transaction, int BlockIndex)> FindTransactionsByAddress(
        string address, TransactionDirection direction = TransactionDirection.All)
    {
        WalletService.RequireAddress(address);
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        var results = new List<(Transaction Transaction, int BlockIndex)>();
        foreach (Block block in blocks)
        {
            foreach (Transaction transaction in block.Transactions)
            {
                bool isSender = string.Equals(transaction.From, address, StringComparison.OrdinalIgnoreCase);
                bool isRecipient = string.Equals(transaction.To, address, StringComparison.OrdinalIgnoreCase);
                bool matches = direction switch
                {
                    TransactionDirection.Sent => isSender,
                    TransactionDirection.Received => isRecipient,
                    _ => isSender || isRecipient
                };
                if (matches) results.Add((transaction, block.Index));
            }
        }
        return results;
    }

    public InvalidBlockResult? FindFirstInvalidBlock() => new BlockchainValidator().FindFirstInvalidBlock(blocks);

    public bool IsValid()
    {
        return FindFirstInvalidBlock() is null;
    }
}
