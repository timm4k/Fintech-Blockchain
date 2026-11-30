namespace FintechBlockchain;

public sealed class BlockChainDisplayService
{
    public void DisplayValidationResult(InvalidBlockResult? invalid, int count)
    {
        ConsoleStyle.WriteLine($"Blockchain is valid: {invalid is null}", ConsoleTone.Highlight);
        ConsoleStyle.Detail("Scope", $"Checked from genesis | Blocks in input: {count}");
        if (invalid is null)
        {
            ConsoleStyle.Detail("Result", "All blocks passed validation", ConsoleTone.Highlight);
            return;
        }
        ConsoleStyle.Detail("First error", $"Block: {invalid.Index}", ConsoleTone.Highlight);
        ConsoleStyle.Detail("Reason", invalid.Reason, ConsoleTone.Highlight);
        ConsoleStyle.Detail("Transaction", invalid.TransactionId?.ToString() ?? "Not identifiable / block-level error");
        ConsoleStyle.Detail("Scan", "Stopped at the first invalid block");
    }

    public void DisplayChain(BlockChain blockchain)
    {
        Console.WriteLine($"BLOCKCHAIN | Next difficulty: {blockchain.Difficulty} | Blocks: {blockchain.Chain.Count} | Genesis included");
        Console.WriteLine($"Next block reward: {blockchain.GetCurrentReward():0.########} BTC | Halving interval: {BlockChain.HalvingInterval} mined blocks");
        Console.WriteLine();

        foreach (Block block in blockchain.Chain)
        {
            DisplayBlock(block);
        }
    }

    public void DisplayBlock(Block block)
    {
        Console.WriteLine($"Index:        {block.Index}");
        Console.WriteLine($"TimeStamp:    {block.TimeStamp:O}");
        Console.WriteLine($"Data:         {block.Data}");
        Console.WriteLine($"Author:       {DisplayText.Shorten(block.Author)}");
        Console.WriteLine($"PreviousHash: {block.PreviousHash}");
        Console.WriteLine($"Difficulty:   {block.DifficultyAtMining}");
        Console.WriteLine($"Nonce:        {block.Nonce}");
        Console.WriteLine($"Hash:         {block.Hash}");
        Console.WriteLine($"MerkleRoot:   {block.MerkleRoot}");
        Console.WriteLine($"Transactions: {block.Transactions.Count} | Merkle integrity: {(block.IsMerkleRootValid() ? "Valid" : "Invalid")}");
        Console.WriteLine($"Attempts:     {block.MiningAttempts}");
        Console.WriteLine($"Mining time:  {block.MiningDuration.TotalMilliseconds:F3} ms");
        if (block.Transactions.Count > 0) DisplayTransactions(block.Transactions);
        Console.WriteLine(new string('-', 78));
    }

    public void DisplayTransactions(IEnumerable<Transaction> transactions)
    {
        bool any = false;
        foreach (Transaction transaction in transactions)
        {
            any = true;
            Console.WriteLine($"ID:     {transaction.Id}");
            Console.WriteLine($"Type:   {(transaction.IsCoinbase ? "Coinbase" : "Transfer")}");
            Console.WriteLine($"From:   {DisplayText.Shorten(transaction.From)}");
            Console.WriteLine($"To:     {DisplayText.Shorten(transaction.To)}");
            Console.WriteLine($"Amount: {transaction.Amount} {transaction.Asset} | UTC: {transaction.TimeStamp:O}");
            if (!transaction.IsCoinbase)
                Console.WriteLine($"Signature valid: {WalletCryptography.VerifySignature(transaction)}");
            Console.WriteLine();
        }
        if (!any) Console.WriteLine("No transactions");
    }

    public void PrintTransactionHistory(BlockChain blockchain, string address)
    {
        ArgumentNullException.ThrowIfNull(blockchain);
        var results = blockchain.FindTransactionsByAddress(address);
        Console.WriteLine($"CONFIRMED WALLET HISTORY | Address: {DisplayText.Shorten(address)} | Transactions: {results.Count}");
        if (results.Count == 0)
        {
            Console.WriteLine("No transactions for this wallet");
            return;
        }
        foreach (var result in results)
        {
            string direction = result.Transaction.IsCoinbase ? "Mining reward"
                : result.Transaction.From == address ? "Sent" : "Received";
            Console.WriteLine($"Block: {result.BlockIndex} | {direction}");
            DisplayTransactions([result.Transaction]);
        }
    }

    public void DisplayMempool(Mempool mempool)
    {
        IReadOnlyList<MempoolEntry> entries = mempool.Entries;
        Console.WriteLine($"MEMPOOL | Pending: {entries.Count} | Order: FIFO");
        Console.WriteLine($"Maximum outgoing per wallet: {Mempool.MaxOutgoingPerWallet} | Lifetime: 2 minutes from arrival");
        foreach (MempoolEntry entry in entries)
        {
            Console.WriteLine($"Received UTC: {entry.ReceivedAt:O} | Expires UTC: {entry.ReceivedAt + Mempool.TransactionLifetime:O}");
            DisplayTransactions([entry.Transaction]);
        }
        if (entries.Count == 0) Console.WriteLine("No transactions");
    }

    public void DisplayMerkleIntegrity(Block block)
    {
        var merkle = new MerkleService();
        Console.WriteLine($"Stored root:     {block.MerkleRoot}");
        string recomputedRoot = merkle.ComputeMerkleRoot(block.Transactions);
        Console.WriteLine($"Recomputed root: {recomputedRoot}");
        Console.WriteLine($"Merkle integrity: {(recomputedRoot == block.MerkleRoot ? "Valid" : "Invalid")}");
        IReadOnlyList<CorruptedTransaction> corrupted = block.FindCorruptedTransactions();
        Console.WriteLine($"Corrupted transactions: {corrupted.Count}");
        if (corrupted.Count == 0) Console.WriteLine("All transactions are intact");
        foreach (CorruptedTransaction item in corrupted)
        {
            Console.WriteLine();
            Console.WriteLine($"Position: {item.Position + 1} | ID: {item.Id?.ToString() ?? "<missing>"}");
            Console.WriteLine($"Original hash: {item.OriginalHash}");
            Console.WriteLine($"Current hash:  {item.CurrentHash}");
        }
    }

    public void DisplayMerkleProof(Transaction transaction, MerkleProof proof, string originalRoot)
    {
        var merkle = new MerkleService();
        string transactionHash = merkle.ComputeTransactionHash(transaction);
        Console.WriteLine($"Transaction: {transaction.Id} | Amount: {transaction.Amount} BTC");
        Console.WriteLine($"Position: {proof.TransactionIndex + 1} | Block transactions: {proof.TransactionCount}");
        Console.WriteLine($"Transaction hash: {transactionHash}");
        Console.WriteLine($"Proof hashes: {proof.Steps.Count}");
        for (int index = 0; index < proof.Steps.Count; index++)
        {
            MerkleProofStep step = proof.Steps[index];
            Console.WriteLine($"Step {index + 1} | Sibling: {(step.IsLeft ? "Left" : "Right")} | {step.Hash}");
        }
        Console.WriteLine($"Trusted root:    {originalRoot}");
        Console.WriteLine($"Recovered root:  {merkle.RecoverMerkleRoot(transaction, proof) ?? "Invalid proof"}");
        Console.WriteLine($"Proof result: {(merkle.VerifyMerkleProof(transaction, proof, originalRoot) ? "Valid" : "Invalid")}");
    }

    public void DisplayMiningProgress(long attempts, TimeSpan elapsed)
    {
        Console.WriteLine($"Mining... Attempts: {attempts} | Elapsed: {elapsed.TotalSeconds:F1} s");
    }
}
