namespace FintechBlockchain;

public sealed class BlockChain
{
    public const decimal MiningReward = 50m;
    public int MaxTransactionsPerBlock => 7;
    public Mempool Mempool { get; } = new();
    private readonly List<Block> blocks = [];
    private readonly HashingService hashingService = new();
    private readonly MiningService miningService;
    private readonly BalanceService balanceService = new();
    private readonly Action<long, TimeSpan>? reportProgress;

    public IReadOnlyList<Block> Chain { get; }
    public int Difficulty { get; private set; }
    public int MiningRuns { get; private set; }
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

        MiningRuns++;
        miningService.MineBlock(genesisBlock, reportProgress);
        blocks.Add(genesisBlock);
    }

    public bool IsAlreadyInChain(string txId)
    {
        return Guid.TryParse(txId, out Guid id)
            && blocks.Any(block => block.Transactions.Any(transaction => transaction.Id == id));
    }

    public void SubmitTransaction(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (IsAlreadyInChain(transaction.Id.ToString()))
            throw new ArgumentException("Transaction is already confirmed in the blockchain");
        ValidatePendingTransactions(Mempool.PendingTransactions.Append(transaction));
        Mempool.AddTransaction(transaction);
    }

    public void MinePending(string author)
    {
        IReadOnlyList<Transaction> batch = Mempool.Peek(MaxTransactionsPerBlock);
        AddBlock(batch, author);
    }

    public void AddBlock(IEnumerable<Transaction> transactions, string author)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        Transaction[] batch = transactions.ToArray();
        WalletService.RequireAddress(author);
        if (!IsValid()) throw new InvalidOperationException("Cannot mine a block on an invalid blockchain");
        if (batch.Length > MaxTransactionsPerBlock)
            throw new ArgumentException($"A block allows at most {MaxTransactionsPerBlock} transfers");
        ValidatePendingTransactions(batch);
        HashSet<Guid> submittedIds = batch.Select(transaction => transaction.Id).ToHashSet();
        Transaction[] remaining = Mempool.PendingTransactions
            .Where(transaction => !submittedIds.Contains(transaction.Id)).ToArray();
        balanceService.ValidateSpending(batch.Concat(remaining), blocks);
        Transaction reward = Transaction.CreateCoinbaseTransaction(author, MiningReward);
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
        Mempool.RemoveConfirmed(submittedIds);
    }

    public decimal GetBalance(string address)
    {
        return balanceService.GetBalance(address, blocks);
    }

    public decimal GetAvailableBalance(string address)
    {
        return balanceService.GetAvailableBalance(address, blocks, Mempool.PendingTransactions);
    }

    public void ValidatePendingTransactions(IEnumerable<Transaction> transactions)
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

    private void ValidateBlockEconomics(Block block, IEnumerable<Block> previousBlocks)
    {
        if (block.Index == 0)
        {
            if (block.Transactions.Count != 0) throw new InvalidOperationException("Genesis must not create funds");
            return;
        }
        if (block.Transactions.Count == 0 || !block.Transactions[0].IsCoinbase
            || block.Transactions.Count(transaction => transaction.IsCoinbase) != 1)
            throw new InvalidOperationException("Each block must start with exactly one mining reward");
        Transaction reward = block.Transactions[0];
        if (reward.To != block.Author || reward.Amount != MiningReward)
            throw new InvalidOperationException("Mining reward must match the miner address and allowed amount");
        balanceService.ValidateSpending(block.Transactions.Skip(1), previousBlocks);
    }

    private void AppendBlock(Block block)
    {
        MiningRuns++;
        miningService.MineBlock(block, reportProgress);
        blocks.Add(block);
        if (block.Index % AdjustmentInterval == 0) AdjustDifficulty();
    }

    public static BlockChain Restore(IReadOnlyList<Block> savedBlocks, int difficulty,
        int adjustmentInterval, TimeSpan targetBlockTime, Action<long, TimeSpan>? reportProgress = null)
    {
        if (savedBlocks.Count == 0) throw new ArgumentException("Stored chain has no genesis block");
        var chain = new BlockChain(difficulty, reportProgress, adjustmentInterval, targetBlockTime, false);
        foreach (Block block in savedBlocks)
        {
            if (block is null || string.IsNullOrWhiteSpace(block.Hash)
                || string.IsNullOrWhiteSpace(block.PreviousHash)
                || string.IsNullOrWhiteSpace(block.Author) || block.Data is null
                || block.TimeStamp.Kind != DateTimeKind.Utc)
                throw new InvalidDataException("Stored block has missing or invalid fields");
        }
        chain.blocks.AddRange(savedBlocks);
        var ids = new HashSet<Guid>();
        foreach (Transaction transaction in savedBlocks.SelectMany(block => block.Transactions))
        {
            TransactionService.Validate(transaction);
            if (!ids.Add(transaction.Id)) throw new ArgumentException("Duplicate stored transaction ID");
        }
        InvalidBlockResult? invalid = chain.FindFirstInvalidBlock();
        if (invalid is not null)
            throw new InvalidDataException($"Stored block {invalid.Index}: {invalid.Reason}");
        return chain;
    }

    private void AdjustDifficulty()
    {
        double averageTicks = blocks.TakeLast(AdjustmentInterval)
            .Average(block => (double)block.MiningDuration.Ticks);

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

    public InvalidBlockResult? FindFirstInvalidBlock()
    {
        var transactionIds = new HashSet<Guid>();
        for (int index = 0; index < blocks.Count; index++)
        {
            Block block = blocks[index];
            string expectedPreviousHash = index == 0 ? "0" : blocks[index - 1].Hash;
            List<string> reasons = [];
            foreach (Transaction transaction in block.Transactions)
            {
                try
                {
                    TransactionService.Validate(transaction);
                    if (!transactionIds.Add(transaction.Id)) reasons.Add("Duplicate transaction ID");
                }
                catch (ArgumentException exception)
                {
                    reasons.Add($"Invalid transaction: {exception.Message}");
                }
            }

            try
            {
                ValidateBlockEconomics(block, blocks.Take(index));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException)
            {
                reasons.Add(exception.Message);
            }

            if (!block.IsMerkleRootValid()) reasons.Add("Invalid MerkleRoot");
            try
            {
                if (block.FindCorruptedTransactions().Count != 0
                    || new MerkleService().ComputeRootFromHashes(block.OriginalTransactionHashes) != block.MerkleRoot)
                    reasons.Add("Transaction reference hashes do not match the block commitment");
            }
            catch (ArgumentException)
            {
                reasons.Add("Invalid transaction reference hashes");
            }

            if (block.Index != index)
            {
                reasons.Add("Incorrect block index");
            }
            if (block.Hash != hashingService.ComputeHash(block))
            {
                reasons.Add("Incorrect Hash");
            }
            if (block.PreviousHash != expectedPreviousHash)
            {
                reasons.Add("Broken PreviousHash");
            }
            if (block.DifficultyAtMining is < 1 or > 64 ||
                !block.Hash.StartsWith(new string('0', block.DifficultyAtMining), StringComparison.Ordinal))
            {
                reasons.Add("Invalid Proof of Work");
            }

            if (reasons.Count > 0)
            {
                return new InvalidBlockResult(index, string.Join(" | ", reasons));
            }
        }

        return null;
    }

    public bool IsValid()
    {
        return FindFirstInvalidBlock() is null;
    }
}
