using System.Globalization;
using System.Security.Cryptography;

namespace FintechBlockchain;

public sealed class BlockchainMenu
{
    private readonly BlockchainStorage storage;
    private readonly WalletService wallets;
    private readonly BlockChainDisplayService display = new();
    private readonly TransactionService transactions = new();
    private readonly BlockChain chain;
    private bool hasUnsavedChanges;

    public BlockchainMenu(BlockchainStorage storage, WalletService wallets)
    {
        this.storage = storage;
        this.wallets = wallets;
        chain = storage.Load(display.DisplayMiningProgress);
    }

    public void Run()
    {
        while (true)
        {
            Console.WriteLine();
            Console.WriteLine(new string('=', 66));
            Console.WriteLine($"  BLOCKCHAIN MENU                         Mempool: {chain.Mempool.Count}");
            Console.WriteLine(new string('-', 66));
            Console.WriteLine("  1 - Create wallet            6 - Validate blockchain");
            Console.WriteLine("  2 - Show wallet balances     7 - Show blockchain");
            Console.WriteLine("  3 - Add transaction          8 - Show wallet transaction history");
            Console.WriteLine("  4 - Mine block               9 - Show mempool");
            Console.WriteLine("  5 - Show transaction history");
            Console.WriteLine(" 10 - Resubmit confirmed transaction");
            Console.WriteLine(" 11 - Verify transaction Merkle proof");
            Console.WriteLine(" 12 - Demonstrate Merkle integrity (8 transactions)");
            Console.WriteLine(" 13 - Demonstrate safe block creation");
            Console.WriteLine("  0 - Exit");
            Console.WriteLine(new string('=', 66));
            Console.Write("Choose an option: ");
            string? option = Console.ReadLine()?.Trim();
            try
            {
                SaveChanges();
                string? heading = option switch
                {
                    "1" => "CREATE WALLET",
                    "2" => "WALLET BALANCES",
                    "3" => "ADD TRANSACTION",
                    "4" => "MINE BLOCK",
                    "5" => "TRANSACTION HISTORY",
                    "6" => "VALIDATE BLOCKCHAIN",
                    "7" => "BLOCKCHAIN",
                    "8" => "WALLET TRANSACTION HISTORY",
                    "9" => "MEMPOOL",
                    "10" => "RESUBMIT CONFIRMED TRANSACTION",
                    "11" => "MERKLE PROOF",
                    "12" => "MERKLE INTEGRITY DEMONSTRATION",
                    "13" => "SAFE BLOCK CREATION",
                    _ => null
                };
                if (heading is not null) PrintSection(heading);
                switch (option)
                {
                    case null:
                    case "0":
                        return;
                    case "1":
                        CreateWallet();
                        break;
                    case "2":
                        ShowWallets();
                        break;
                    case "3":
                        CreateTransaction();
                        break;
                    case "4":
                        MineBlock();
                        break;
                    case "5":
                        ShowHistory();
                        break;
                    case "6":
                        ShowValidation();
                        break;
                    case "7":
                        display.DisplayChain(chain);
                        break;
                    case "8":
                        ShowWalletHistory();
                        break;
                    case "9":
                        display.DisplayMempool(chain.Mempool);
                        break;
                    case "10":
                        ResubmitConfirmedTransaction();
                        break;
                    case "11":
                        ShowMerkleProof();
                        break;
                    case "12":
                        new MerkleDemo(display).Run();
                        break;
                    case "13":
                        ShowBlockSafety();
                        break;
                    default:
                        Console.WriteLine("Choose a number from 0 to 13");
                        break;
                }
            }
            catch (EndOfStreamException)
            {
                return;
            }
            catch (AuthenticationTagMismatchException)
            {
                Console.WriteLine("Cannot decrypt wallet: password does not match or encrypted data has changed");
            }
            catch (CryptographicException exception)
            {
                Console.WriteLine($"Wallet cryptography error: {exception.Message}");
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or InvalidDataException or System.Text.Json.JsonException)
            {
                Console.WriteLine($"Cannot complete operation: {exception.Message}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Storage error: {exception.Message}");
                if (hasUnsavedChanges)
                    Console.WriteLine("Current data remains in memory, saving will retry with the next action");
                if (option is null) throw;
            }
        }
    }

    private static void PrintSection(string title)
    {
        Console.WriteLine();
        Console.WriteLine(new string('-', 66));
        Console.WriteLine($"  {title}");
        Console.WriteLine(new string('-', 66));
        Console.WriteLine();
    }

    private void CreateWallet()
    {
        string name = ReadRequired("Wallet name: ");
        if (wallets.FindWallet(name) is not null)
            throw new ArgumentException("A wallet with this name already exists");
        string password = PasswordInput.Read("New wallet password (at least 8 characters): ");
        string confirmation = PasswordInput.Read("Confirm password: ");
        if (password != confirmation) throw new ArgumentException("Passwords do not match");
        WalletInfo wallet = wallets.CreateWallet(name, password);
        Console.WriteLine();
        DisplayWallet(wallet);
        Console.WriteLine("Private key saved in an encrypted wallet file");
    }

    private void ShowWallets()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        Console.WriteLine($"BALANCES (BTC) | Mining reward: {BlockChain.MiningReward}");
        if (list.Count == 0)
        {
            Console.WriteLine("No wallets");
            return;
        }
        int nameWidth = Math.Max(4, list.Max(wallet => wallet.Name.Length)) + 2;
        Console.WriteLine($"{"#",-4}{"Name".PadRight(nameWidth)}{"Address",-16}{"Balance",12}{"Reserved",12}{"Available",12}");
        for (int index = 0; index < list.Count; index++)
        {
            WalletInfo wallet = list[index];
            decimal confirmed = chain.GetBalance(wallet.Address);
            decimal available = chain.GetAvailableBalance(wallet.Address);
            Console.WriteLine($"{index + 1,-4}{wallet.Name.PadRight(nameWidth)}{DisplayText.Shorten(wallet.Address),-16}{confirmed,12:0.########}{confirmed - available,12:0.########}{available,12:0.########}");
        }
    }

    private void DisplayWallet(WalletInfo wallet)
    {
        decimal confirmed = chain.GetBalance(wallet.Address);
        decimal available = chain.GetAvailableBalance(wallet.Address);
        Console.WriteLine($"Name: {wallet.Name} | Address: {DisplayText.Shorten(wallet.Address)}");
        Console.WriteLine($"Balance: {confirmed} BTC | Reserved: {confirmed - available} BTC | Available: {available} BTC");
    }

    private static void DisplayWalletList(IReadOnlyList<WalletInfo> list)
    {
        Console.WriteLine($"  {"#",-4}{"Name",-28}Address");
        for (int index = 0; index < list.Count; index++)
            Console.WriteLine($"  {index + 1,-4}{list[index].Name,-28}{DisplayText.Shorten(list[index].Address)}");
        Console.WriteLine();
    }

    private void CreateTransaction()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string from = SelectWalletAddress(list, "Sender name or number: ");
        string to = SelectWalletAddress(list, "Recipient name, number or full address: ", allowExternal: true);
        decimal available = chain.GetAvailableBalance(from);
        Console.WriteLine($"Available to send: {available} BTC");
        decimal amount;
        while (true)
        {
            string input = ReadRequired("Amount in BTC: ");
            if (decimal.TryParse(input.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out amount) && amount > 0
                && decimal.Round(amount, 8) == amount) break;
            Console.WriteLine("Enter a positive BTC amount with at most 8 decimal places");
        }
        if (amount > available)
            throw new InvalidOperationException($"Insufficient funds | Available: {available} BTC | Required: {amount} BTC");
        WalletInfo selected = list.Single(wallet => wallet.Address == from);
        Console.WriteLine($"Sender: {selected.Name} | {DisplayText.Shorten(from)}");
        using Wallet sender = wallets.UnlockWallet(from, PasswordInput.Read("Sender wallet password: "));
        Transaction transaction = transactions.CreateTransaction(sender, to, amount);
        chain.SubmitTransaction(transaction);
        hasUnsavedChanges = true;
        SaveChanges();
        Console.WriteLine();
        Console.WriteLine($"Signed transaction added | Pending: {chain.Mempool.Count}");
        display.DisplayTransactions([transaction]);
    }

    private void MineBlock()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string author = SelectWalletAddress(list, "Miner name or number: ");
        Console.WriteLine($"Mining block | Transfers: {Math.Min(chain.Mempool.Count, chain.MaxTransactionsPerBlock)} | Reward: {BlockChain.MiningReward} BTC");
        chain.MinePending(author);
        hasUnsavedChanges = true;
        SaveChanges();
        Block block = chain.Chain[^1];
        PrintSection("BLOCK MINED");
        Console.WriteLine($"  Block:              {block.Index}");
        Console.WriteLine($"  Transfers:          {block.Transactions.Count - 1} / {chain.MaxTransactionsPerBlock}");
        Console.WriteLine($"  MerkleRoot:         {block.MerkleRoot}");
        Console.WriteLine($"  Merkle integrity:   {(block.IsMerkleRootValid() ? "Valid" : "Invalid")}");
        Console.WriteLine($"  Miner:              {DisplayText.Shorten(author)}");
        Console.WriteLine($"  Coinbase reward:    {BlockChain.MiningReward} BTC");
        Console.WriteLine($"  Attempts:           {block.MiningAttempts}");
        Console.WriteLine($"  Mining time:        {block.MiningDuration.TotalMilliseconds:F3} ms");
        Console.WriteLine($"  Mempool remaining:  {chain.Mempool.Count}");
        Console.WriteLine($"  Miner balance:      {chain.GetBalance(author)} BTC");

    }

    private void ResubmitConfirmedTransaction()
    {
        string input = ReadRequired("Confirmed transaction ID: ");
        if (!Guid.TryParse(input, out Guid id))
            throw new ArgumentException("Enter a valid transaction ID");
        var result = chain.FindTransactionById(id);
        if (result is null)
            throw new ArgumentException("Transaction not found in the blockchain");
        Transaction transaction = result.Value.Transaction;
        if (transaction.IsCoinbase)
            throw new ArgumentException("Select a transfer, not a mining reward");

        Console.WriteLine();
        Console.WriteLine($"Confirmed in block: {result.Value.BlockIndex}");
        display.DisplayTransactions([transaction]);
        Console.WriteLine($"Already in chain: {chain.IsAlreadyInChain(transaction.Id.ToString())}");
        Console.WriteLine($"Mempool before: {chain.Mempool.Count}");
        try
        {
            chain.SubmitTransaction(transaction);
            hasUnsavedChanges = true;
            SaveChanges();
            Console.WriteLine("Submission accepted");
        }
        catch (ArgumentException exception)
        {
            Console.WriteLine($"Submission rejected: {exception.Message}");
        }
        Console.WriteLine($"Mempool after:  {chain.Mempool.Count}");
    }

    private void ShowBlockSafety()
    {
        Transaction[] batch = chain.Mempool.Peek(chain.MaxTransactionsPerBlock).ToArray();
        if (batch.Length == 0)
            throw new InvalidOperationException("Add transactions through option 3 first");
        Console.WriteLine();
        Console.WriteLine($"BLOCK CANDIDATE | Transfers: {batch.Length} | Taken in FIFO order");
        for (int index = 0; index < batch.Length; index++)
            Console.WriteLine($"[{index + 1}] {batch[index].Id} | {batch[index].Amount} BTC");
        Console.WriteLine();
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        DisplayWalletList(list);
        string miner = SelectWalletAddress(list, "Miner name or number: ");
        if (!int.TryParse(ReadRequired("Transaction number to change (0 = keep all unchanged): "), out int number)
            || number < 0 || number > batch.Length)
            throw new ArgumentException("Choose a listed transaction number or 0");
        if (number != 0)
        {
            string input = ReadRequired("New amount in block candidate (0 or negative = invalid): ");
            if (!decimal.TryParse(input.Replace(',', '.'),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal amount))
                throw new ArgumentException("Enter a numeric BTC amount");
            Transaction original = batch[number - 1];
            batch[number - 1] = original with { Amount = amount };
            Console.WriteLine($"Candidate transaction {number}: {original.Amount} -> {amount} BTC");
            Console.WriteLine("The original transaction in the mempool is unchanged");
        }

        Console.WriteLine();
        int blocksBefore = chain.Chain.Count;
        int miningBefore = chain.MiningRuns;
        int pendingBefore = chain.Mempool.Count;
        int confirmedBefore = batch.Count(transaction => chain.IsAlreadyInChain(transaction.Id.ToString()));
        bool accepted = false;
        try
        {
            chain.AddBlock(batch, miner);
            accepted = true;
            hasUnsavedChanges = true;
            Console.WriteLine("Result: Accepted");
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            Console.WriteLine("Result: Rejected");
            Console.WriteLine($"Reason: {exception.Message}");
        }
        Console.WriteLine($"Submitted transfers: {batch.Length}");
        Console.WriteLine($"Blocks:      {blocksBefore} -> {chain.Chain.Count}");
        Console.WriteLine($"Mining runs: {miningBefore} -> {chain.MiningRuns} | Started: {chain.MiningRuns - miningBefore}");
        Console.WriteLine($"Mempool:     {pendingBefore} -> {chain.Mempool.Count}");
        int newlyConfirmed = batch.Count(transaction => chain.IsAlreadyInChain(transaction.Id.ToString())) - confirmedBefore;
        Console.WriteLine($"New submitted IDs added: {newlyConfirmed}");
        Console.WriteLine($"Blockchain is valid: {chain.IsValid()}");
        if (accepted) SaveChanges();
    }

    private void ShowMerkleProof()
    {
        if (!int.TryParse(ReadRequired("Block index: "), out int index))
            throw new ArgumentException("Enter a valid block index");
        Block block = chain.FindBlockByIndex(index)
            ?? throw new ArgumentException("Block not found");
        if (block.Transactions.Count == 0)
            throw new ArgumentException("This block contains no transactions");
        for (int position = 0; position < block.Transactions.Count; position++)
        {
            Transaction item = block.Transactions[position];
            Console.WriteLine($"[{position + 1}] {item.Id} | {item.Amount} BTC | {(item.IsCoinbase ? "Coinbase" : "Transfer")}");
        }
        if (!int.TryParse(ReadRequired("Transaction number: "), out int number)
            || number < 1 || number > block.Transactions.Count)
            throw new ArgumentException("Choose a listed transaction number");
        Transaction transaction = block.Transactions[number - 1];
        MerkleProof proof = block.GetMerkleProof(transaction.Id.ToString());
        Console.WriteLine();
        display.DisplayMerkleProof(transaction, proof, block.MerkleRoot);
        Transaction changed = transaction with { Amount = transaction.Amount + 1m };
        Console.WriteLine($"Changed Amount: {transaction.Amount} -> {changed.Amount} BTC");
        Console.WriteLine($"Same proof after amount change: {(new MerkleService().VerifyMerkleProof(changed, proof, block.MerkleRoot) ? "Valid" : "Invalid")}");
    }

    private void SaveChanges()
    {
        if (!hasUnsavedChanges) return;
        storage.Save(chain);
        hasUnsavedChanges = false;
    }

    private void ShowValidation()
    {
        InvalidBlockResult? invalid = chain.FindFirstInvalidBlock();
        Console.WriteLine($"Blockchain is valid: {invalid is null}");
        if (invalid is not null)
            Console.WriteLine($"Block: {invalid.Index} | Reason: {invalid.Reason}");
    }

    private void ShowWalletHistory()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string address = SelectWalletAddress(list, "Wallet name or number: ");
        display.PrintTransactionHistory(chain, address);
    }

    private void ShowHistory()
    {
        Console.WriteLine($"TRANSACTION HISTORY | Confirmed: {chain.Chain.Sum(block => block.Transactions.Count)} | Pending: {chain.Mempool.Count}");
        Console.WriteLine("CONFIRMED");
        display.DisplayTransactions(chain.Chain.SelectMany(block => block.Transactions));
        Console.WriteLine("PENDING");
        display.DisplayTransactions(chain.Mempool.PendingTransactions);
    }

    private static string SelectWalletAddress(IReadOnlyList<WalletInfo> list, string prompt,
        bool allowExternal = false)
    {
        string input = ReadRequired(prompt);
        WalletInfo? named = list.FirstOrDefault(wallet =>
            string.Equals(wallet.Name, input, StringComparison.OrdinalIgnoreCase));
        if (named is not null) return named.Address;
        if (int.TryParse(input, out int number) && number >= 1 && number <= list.Count)
            return list[number - 1].Address;
        string address = input.ToLowerInvariant();
        if (WalletService.IsValidAddress(address)
            && (allowExternal || list.Any(wallet => wallet.Address == address))) return address;
        throw new ArgumentException("Wallet not found, use a listed name or number, or a full address");
    }

    private static string ReadRequired(string prompt)
    {
        while (true)
        {
            Console.Write(prompt);
            string input = Console.ReadLine()?.Trim() ?? throw new EndOfStreamException();
            if (input.Length > 0) return input;
            Console.WriteLine("Value cannot be empty");
        }
    }
}
