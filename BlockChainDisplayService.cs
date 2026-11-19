namespace FintechBlockchain;

public sealed class BlockChainDisplayService
{
    public void DisplayChain(BlockChain blockchain)
    {
        Console.WriteLine($"BLOCKCHAIN | Next difficulty: {blockchain.Difficulty} | Blocks: {blockchain.Chain.Count} | Genesis included");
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
                Console.WriteLine($"Signature valid: {WalletService.VerifySignature(transaction)}");
            Console.WriteLine();
        }
        if (!any) Console.WriteLine("No transactions");
    }

    public void PrintTransactionHistory(BlockChain blockchain, Wallet wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        PrintTransactionHistory(blockchain, wallet.Address);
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

    public void DisplayMiningProgress(long attempts, TimeSpan elapsed)
    {
        Console.WriteLine($"Mining... Attempts: {attempts} | Elapsed: {elapsed.TotalSeconds:F1} s");
    }
}
