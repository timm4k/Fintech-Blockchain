using System.Globalization;
using System.Security.Cryptography;

namespace FintechBlockchain;

public sealed class BlockchainMenu : IDisposable
{
    private readonly BlockchainStorage storage;
    private readonly WalletService wallets;
    private readonly BlockChainDisplayService display = new();
    private readonly TransactionService transactions = new();
    private readonly TransactionVerificationCenter verification = new();
    private readonly BlockChain chain;
    private bool hasUnsavedChanges;
    private readonly P2pService network = new();
    private DateTime nextSynchronization = DateTime.MinValue;
    public void Dispose() => network.Dispose();

    public BlockchainMenu(BlockchainStorage storage, WalletService wallets)
    {
        this.storage = storage;
        this.wallets = wallets;
        chain = storage.Load(display.DisplayMiningProgress);
        network.PublishChain(chain.Chain);
    }

    public void StartNetwork(int port, int peerPort)
    {
        if (port == peerPort) throw new ArgumentException("Node and peer must use different ports");
        network.Start(port);
        network.AddPeer(LocalPeerAddress.Get(), peerPort);
        ConsoleStyle.Detail("Listening", $"Port {port}");
        ConsoleStyle.Detail("Peer", $"Port {peerPort}");
    }

    public void Run()
    {
        while (true)
        {
            ReportMempoolRemovals();
            ConsoleStyle.Heading("BLOCKCHAIN");
            ConsoleStyle.Detail("State", $"Mempool: {chain.Mempool.Count} | Next block: {chain.Chain.Count}");
            ConsoleStyle.Detail("Mining", $"Reward: {chain.GetCurrentReward():0.########} BTC | Halving interval: {BlockChain.HalvingInterval}");
            Console.WriteLine();
            ConsoleStyle.WriteLine("  WALLETS & TRANSFERS", ConsoleTone.Heading);
            Console.WriteLine("   1  Create wallet                2  Wallet balances");
            Console.WriteLine("   3  Add transaction              8  Wallet transaction history");
            Console.WriteLine();
            ConsoleStyle.WriteLine("  BLOCKCHAIN & MEMPOOL", ConsoleTone.Heading);
            Console.WriteLine("   4  Mine block                   5  Transaction history");
            Console.WriteLine("   6  Validate blockchain          7  Show blockchain");
            Console.WriteLine("   9  Show mempool");
            Console.WriteLine();
            ConsoleStyle.WriteLine("  SECURITY & MERKLE", ConsoleTone.Heading);
            Console.WriteLine("  10  Resubmit confirmed transaction");
            Console.WriteLine("  11  Verify transaction Merkle proof");
            Console.WriteLine("  12  Merkle integrity (8 transactions)");
            Console.WriteLine("  13  Transaction verification center");
            ConsoleStyle.WriteLine("  14  Security Audit", ConsoleTone.Highlight);
            Console.WriteLine("  15  Find first error (audit copy)");
            Console.WriteLine();
            Console.WriteLine("  16  P2P network");
            Console.WriteLine("   0  Exit");
            ConsoleStyle.WriteLine(new string('=', 72), ConsoleTone.Border);
            Console.Write("Choose an option: ");
            string? option = null;
            try
            {
                option = ReadMenuOption();
                ProcessIncomingBlocks();
                ReportMempoolRemovals();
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
                    "13" => "TRANSACTION VERIFICATION CENTER",
                    "14" => "SECURITY AUDIT",
                    "15" => "FIND FIRST INVALID BLOCK",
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
                        ShowTransactionVerificationCenter();
                        break;
                    case "14":
                        ShowSecurityAudit();
                        break;
                    case "15":
                        ShowValidationCopy();
                        break;
                    case "16":
                        ShowNetwork();
                        break;
                    default:
                        Console.WriteLine("Choose a number from 0 to 16");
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
            catch (System.Net.Sockets.SocketException exception)
            {
                ConsoleStyle.Detail("Network", $"Socket error: {exception.SocketErrorCode}", ConsoleTone.Highlight);
            }
            catch (CryptographicException exception)
            {
                Console.WriteLine($"Wallet cryptography error: {exception.Message}");
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or InvalidDataException or System.Text.Json.JsonException)
            {
                ConsoleStyle.WriteLine($"Cannot complete operation: {exception.Message}", ConsoleTone.Highlight);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Storage error: {exception.Message}");
                if (hasUnsavedChanges)
                    Console.WriteLine("Current data remains in memory, saving will retry with the next action");
                if (option is null) throw;
            }
            finally
            {
                ReportMempoolRemovals();
            }
        }
    }

    private string? ReadMenuOption()
    {
        Task<string?> input = Task.Run(Console.ReadLine);
        DateTime retryAfter = DateTime.MinValue;
        while (!input.Wait(100))
        {
            if (DateTime.UtcNow < retryAfter) continue;
            try
            {
                if (hasUnsavedChanges) SaveChanges();
                ProcessIncomingBlocks();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ConsoleStyle.Detail("Storage", exception.Message, ConsoleTone.Highlight);
                retryAfter = DateTime.UtcNow.AddSeconds(2);
            }
        }
        return input.GetAwaiter().GetResult()?.Trim();
    }

    private void ProcessIncomingBlocks()
    {
        bool advanced = false;
        while (network.TryReadBlock(out Block? block))
        {
            if (block is null) continue;
            if (chain.TryAddBlock(block, out string reason))
            {
                hasUnsavedChanges = true;
                network.PublishChain(chain.Chain);
                advanced = true;
                SaveChanges();
                network.BroadcastBlock(block).GetAwaiter().GetResult();
            }
            ConsoleStyle.Detail("Peer block", $"{block.Index}: {reason}", ConsoleTone.Highlight);
        }
        if (advanced || DateTime.UtcNow >= nextSynchronization)
        {
            network.Synchronize(chain.Chain.Count, chain.Chain[0].Hash, chain.Chain[^1].Hash);
            nextSynchronization = DateTime.UtcNow.AddSeconds(2);
        }
        while (network.TryReadNotice(out string? notice))
            if (notice is not null) ConsoleStyle.Detail("Network", notice);
    }

    private void ShowNetwork()
    {
        ConsoleStyle.Heading("P2P NETWORK");
        ConsoleStyle.Detail("Listener", network.Port is int activePort ? $"Port {activePort}" : "Stopped");
        ConsoleStyle.Detail("Neighbors", network.Peers.Count.ToString());
        foreach (var peer in network.Peers)
            ConsoleStyle.Detail("Peer", $"Port {peer.Port} | {network.GetPeerStatus(peer)}");
        ConsoleStyle.Detail("Blocks", chain.Chain.Count.ToString());
        ConsoleStyle.Detail("Last index", chain.Chain[^1].Index.ToString());
        ConsoleStyle.Detail("Last hash", chain.Chain[^1].Hash, wrap: false);
        if (network.Port is null) Console.WriteLine("1 - Start local listener");
        Console.WriteLine("2 - Add peer");
        Console.WriteLine("3 - Rebroadcast block by index");
        Console.WriteLine("4 - Show my wallet addresses and balances");
        Console.WriteLine("0 - Back");
        switch (ReadRequired("Network option: "))
        {
            case "1":
                if (!int.TryParse(ReadRequired("Listen port: "), out int port)) throw new ArgumentException("Invalid port");
                network.Start(port);
                ConsoleStyle.Detail("Listening", $"Port {network.Port}");
                break;
            case "2":
                string address = PasswordInput.Read("Peer IP (hidden): ").Trim();
                if (!int.TryParse(ReadRequired("Peer port: "), out int peerPort)) throw new ArgumentException("Invalid port");
                network.AddPeer(address, peerPort);
                break;
            case "3":
                if (!int.TryParse(ReadRequired("Block index to broadcast: "), out int index)) throw new ArgumentException("Invalid index");
                Block block = chain.FindBlockByIndex(index) ?? throw new ArgumentException("Block not found");
                network.BroadcastBlock(block).GetAwaiter().GetResult();
                ConsoleStyle.Detail("Broadcast", $"Block {index}");
                break;
            case "4":
                foreach (WalletInfo wallet in wallets.ListWallets())
                {
                    ConsoleStyle.Detail("Wallet", wallet.Name);
                    ConsoleStyle.Detail("Address", wallet.Address, wrap: false);
                    ConsoleStyle.Detail("Balance", $"{chain.GetBalance(wallet.Address):0.########} BTC");
                }
                break;
            case "0": break;
            default: throw new ArgumentException("Choose a listed network option");
        }
        ProcessIncomingBlocks();
    }

    private static void ShowSecurityAudit()
    {
        ConsoleStyle.Detail("Mode", "Isolated audit | Fresh keys, real signatures and Proof of Work");
        ConsoleStyle.Detail("Ledger", "Your wallets and main history are unchanged");
        Console.WriteLine();
        ConsoleStyle.WriteLine("  PURPLE: scenario    BLUE: state    YELLOW: result / reason", ConsoleTone.Heading);
        IReadOnlyList<SecurityAuditResult> results = new SecurityAudit().Run();
        int passed = results.Count(result => result.Passed);
        ConsoleStyle.Detail("Summary", $"{passed}/{results.Count} passed | Failed: {results.Count - passed}", ConsoleTone.Highlight);
        foreach (SecurityAuditResult result in results)
        {
            ConsoleStyle.Heading(result.Scenario);
            ConsoleStyle.Detail("Result", result.Passed ? "PASS - protection works" : "FAIL - review required", ConsoleTone.Highlight);
            foreach (string line in result.Evidence.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Rejected:", StringComparison.Ordinal))
                    ConsoleStyle.Detail("Reason", line["Rejected:".Length..].Trim(), ConsoleTone.Highlight);
                else if (line.StartsWith("Blocks:", StringComparison.Ordinal))
                {
                    foreach (string state in line.Split(" | "))
                        ConsoleStyle.Detail("State", state);
                }
                else ConsoleStyle.Detail("Evidence", line);
            }
        }
        ConsoleStyle.Heading("AUDIT REPORT");
        ConsoleStyle.Detail("Total", results.Count.ToString());
        ConsoleStyle.Detail("Passed", passed.ToString(), ConsoleTone.Highlight);
        ConsoleStyle.Detail("Failed", (results.Count - passed).ToString(), ConsoleTone.Highlight);
        ConsoleStyle.WriteLine(new string('=', 72), ConsoleTone.Border);
    }

    private static void PrintSection(string title)
    {
        ConsoleStyle.Heading(title);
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
        Console.WriteLine($"BALANCES (BTC) | Next block reward: {chain.GetCurrentReward():0.########}");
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
        available = chain.GetAvailableBalance(from);
        if (amount > available)
            throw new InvalidOperationException($"Insufficient funds | Available: {available} BTC | Required: {amount} BTC");
        WalletInfo selected = list.Single(wallet => wallet.Address == from);
        Console.WriteLine($"Sender: {selected.Name} | {DisplayText.Shorten(from)}");
        using Wallet sender = wallets.UnlockWallet(from, PasswordInput.Read("Sender wallet password: "));
        Transaction transaction = transactions.CreateTransaction(sender, to, amount);
        TransactionVerificationResult verificationResult = verification.Submit(chain, transaction);
        DisplayVerification(verificationResult);
        if (!verificationResult.IsValid) return;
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
        Console.WriteLine($"Mining block | Transfers: {Math.Min(chain.Mempool.Count, chain.MaxTransactionsPerBlock)} | Reward: {chain.GetCurrentReward():0.########} BTC");
        Block mined = chain.MinePending(author);
        hasUnsavedChanges = true;
        SaveChanges();
        network.PublishChain(chain.Chain);
        network.BroadcastBlock(mined).GetAwaiter().GetResult();
        Block block = mined;
        PrintSection("BLOCK MINED");
        Console.WriteLine($"  Block:              {block.Index}");
        Console.WriteLine($"  Transfers:          {block.Transactions.Count - 1} / {chain.MaxTransactionsPerBlock}");
        Console.WriteLine($"  MerkleRoot:         {block.MerkleRoot}");
        Console.WriteLine($"  Merkle integrity:   {(block.IsMerkleRootValid() ? "Valid" : "Invalid")}");
        Console.WriteLine($"  Miner:              {DisplayText.Shorten(author)}");
        Console.WriteLine($"  Coinbase reward:    {block.Transactions[0].Amount:0.########} BTC");
        Console.WriteLine($"  Next block reward:  {chain.GetCurrentReward():0.########} BTC");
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

    private void ShowTransactionVerificationCenter()
    {
        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("1 - Verify transaction by ID");
            Console.WriteLine("2 - Change transaction data and attempt submission");
            Console.WriteLine("3 - Attempt to impersonate another wallet");
            Console.WriteLine("4 - Show verification report");
            Console.WriteLine("5 - Find wallet by name or full address");
            Console.WriteLine("0 - Back");
            string option = ReadRequired("Security option: ");
            SaveChanges();
            switch (option)
            {
                case "0": return;
                case "1": VerifyTransactionById(); break;
                case "2": SubmitChangedTransaction(); break;
                case "3": SubmitForgedTransaction(); break;
                case "4": ShowVerificationReport(); break;
                case "5": FindWallet(); break;
                default: Console.WriteLine("Choose a number from 0 to 5"); break;
            }
        }
    }

    private Transaction ReadOriginalTransaction()
    {
        if (!Guid.TryParse(ReadRequired("Transaction ID: "), out Guid id))
            throw new ArgumentException("Enter a valid transaction ID");
        Transaction? pending = chain.Mempool.PendingTransactions.FirstOrDefault(transaction => transaction.Id == id);
        Transaction? confirmed = chain.FindTransactionById(id)?.Transaction;
        return pending ?? confirmed ?? throw new ArgumentException("Transaction not found in mempool or blockchain");
    }

    private void VerifyTransactionById()
    {
        if (!Guid.TryParse(ReadRequired("Transaction ID: "), out Guid id))
            throw new ArgumentException("Enter a valid transaction ID");
        Transaction? original = chain.Mempool.PendingTransactions.FirstOrDefault(transaction => transaction.Id == id)
            ?? chain.FindTransactionById(id)?.Transaction;
        Transaction? reviewed = verification.FindReviewedTransaction(id);
        Transaction transaction;
        if (original is not null && reviewed is not null && original != reviewed)
        {
            Console.WriteLine("1 - Original transaction from mempool or blockchain");
            Console.WriteLine("2 - Last reviewed copy");
            transaction = ReadRequired("Version: ") switch
            {
                "1" => original,
                "2" => reviewed,
                _ => throw new ArgumentException("Choose version 1 or 2")
            };
        }
        else transaction = original ?? reviewed ?? throw new ArgumentException("Transaction not found");
        display.DisplayTransactions([transaction]);
        DisplayVerification(verification.Verify(transaction));
    }

    private void SubmitChangedTransaction()
    {
        Transaction original = ReadOriginalTransaction();
        if (original.IsCoinbase) throw new ArgumentException("Select a signed transfer, not a mining reward");
        Console.WriteLine("1 - Change amount");
        Console.WriteLine("2 - Change recipient");
        Console.WriteLine("3 - Remove signature");
        Transaction changed;
        switch (ReadRequired("Change: "))
        {
            case "1":
                string input = ReadRequired("New amount in BTC: ");
                if (!decimal.TryParse(input.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out decimal amount))
                    throw new ArgumentException("Enter a numeric BTC amount");
                if (amount == original.Amount) throw new ArgumentException("Enter an amount different from the original");
                changed = original with { Amount = amount };
                Console.WriteLine($"Amount: {original.Amount} -> {amount} BTC");
                break;
            case "2":
                IReadOnlyList<WalletInfo> list = wallets.ListWallets();
                DisplayWalletList(list);
                string recipient = SelectWalletAddress(list, "New recipient name, number or full address: ", true);
                if (recipient == original.To || recipient == original.From)
                    throw new ArgumentException("Choose a different recipient, other than the sender");
                changed = original with { To = recipient };
                Console.WriteLine($"Recipient: {DisplayText.Shorten(original.To)} -> {DisplayText.Shorten(recipient)}");
                break;
            case "3":
                changed = original with { Signature = string.Empty };
                Console.WriteLine("Digital signature removed from the review copy");
                break;
            default: throw new ArgumentException("Choose a change from 1 to 3");
        }
        Console.WriteLine("Only the review copy is changed; the original transaction is unchanged");
        SubmitSecurityCandidate(changed);
    }

    private void SubmitForgedTransaction()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count < 2) throw new InvalidOperationException("Create at least two wallets first");
        DisplayWalletList(list);
        string claimedSender = SelectWalletAddress(list, "Claimed sender name, number or full address: ", true);
        string attackerAddress = SelectWalletAddress(list, "Signing wallet name or number: ");
        if (claimedSender == attackerAddress) throw new ArgumentException("Choose a signing wallet different from the claimed sender");
        string recipient = SelectWalletAddress(list, "Recipient name, number or full address: ", true);
        if (recipient == claimedSender) throw new ArgumentException("Sender and recipient must be different");
        string input = ReadRequired("Amount in BTC: ");
        if (!decimal.TryParse(input.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal amount) || amount <= 0 || decimal.Round(amount, 8) != amount)
            throw new ArgumentException("Enter a positive BTC amount with at most 8 decimal places");
        using Wallet attacker = wallets.UnlockWallet(attackerAddress, PasswordInput.Read("Signing wallet password: "));
        var forged = new Transaction(Guid.NewGuid(), claimedSender, recipient, amount, "BTC", DateTime.UtcNow,
            attacker.PublicKey, string.Empty);
        forged = forged with { Signature = Convert.ToBase64String(attacker.Sign(forged.GetDataToSign())) };
        Console.WriteLine($"Claimed sender: {DisplayText.Shorten(claimedSender)}");
        Console.WriteLine($"Address derived from signing public key: {DisplayText.Shorten(attacker.Address)}");
        SubmitSecurityCandidate(forged);
    }

    private void SubmitSecurityCandidate(Transaction transaction)
    {
        int blocksBefore = chain.Chain.Count;
        int pendingBefore = chain.Mempool.Count;
        bool confirmedBefore = chain.IsAlreadyInChain(transaction.Id.ToString());
        TransactionVerificationResult result = verification.Submit(chain, transaction);
        DisplayVerification(result);
        Console.WriteLine($"Blocks: {blocksBefore} -> {chain.Chain.Count}");
        Console.WriteLine($"Mempool: {pendingBefore} -> {chain.Mempool.Count}");
        Console.WriteLine($"ID confirmed before: {confirmedBefore} | After: {chain.IsAlreadyInChain(transaction.Id.ToString())}");
        Console.WriteLine($"Blockchain is valid: {chain.IsValid()}");
        if (result.IsValid)
        {
            hasUnsavedChanges = true;
            SaveChanges();
        }
    }

    private static void DisplayVerification(TransactionVerificationResult result)
    {
        Console.WriteLine($"Transaction ID: {result.TransactionId}");
        ConsoleStyle.WriteLine($"Verification: {(result.IsValid ? "Valid" : "Invalid")}", ConsoleTone.Highlight);
        ConsoleStyle.Detail("Reason", result.Reason, ConsoleTone.Highlight);
    }

    private void ShowVerificationReport()
    {
        Console.WriteLine("VERIFICATION REPORT | Current session");
        Console.WriteLine($"Total checked: {verification.TotalChecked}");
        Console.WriteLine($"Accepted checks: {verification.Accepted}");
        Console.WriteLine($"Rejected checks: {verification.Rejected}");
        Console.WriteLine($"Unique transaction IDs: {verification.UniqueTransactionIds}");
        Console.WriteLine("Repeated checks of the same ID count as separate attempts");
    }

    private void FindWallet()
    {
        WalletInfo wallet = wallets.FindWallet(ReadRequired("Wallet name or full address: "))
            ?? throw new ArgumentException("Wallet not found");
        Console.WriteLine($"Name: {wallet.Name}");
        Console.WriteLine($"Address: {wallet.Address}");
        Console.WriteLine($"Public key: {DisplayText.Shorten(wallet.PublicKey)}");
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

    private void ReportMempoolRemovals()
    {
        IReadOnlyList<string> reasons = chain.Mempool.TakeRemovalReasons();
        foreach (string reason in reasons) ConsoleStyle.Detail("Removed", reason, ConsoleTone.Highlight);
        if (reasons.Count > 0) hasUnsavedChanges = true;
    }

    private void SaveChanges()
    {
        ReportMempoolRemovals();
        if (!hasUnsavedChanges) return;
        storage.Save(chain);
        hasUnsavedChanges = false;
    }

    private void ShowValidation()
    {
        display.DisplayValidationResult(chain.FindFirstInvalidBlock(), chain.Chain.Count);
    }

    private void ShowValidationCopy()
    {
        ConsoleStyle.Detail("Mode", "Only an audit copy is modified; main history is retained");
        ConsoleStyle.Detail("Blocks", $"Available indices: 0..{chain.Chain.Count - 1}");
        if (!int.TryParse(ReadRequired("Block index: "), out int index))
            throw new ArgumentException("Enter a valid block index");
        Block block = chain.FindBlockByIndex(index) ?? throw new ArgumentException("Block not found");
        Console.WriteLine("1 - Change transaction amount");
        Console.WriteLine("2 - Change PreviousHash");
        Block modified;
        switch (ReadRequired("Change: "))
        {
            case "1":
                if (block.Transactions.Count == 0) throw new ArgumentException("This block contains no transactions");
                for (int position = 0; position < block.Transactions.Count; position++)
                    Console.WriteLine($"[{position + 1}] {block.Transactions[position].Id} | {block.Transactions[position].Amount} BTC");
                if (!int.TryParse(ReadRequired("Transaction number: "), out int number)
                    || number < 1 || number > block.Transactions.Count)
                    throw new ArgumentException("Choose a listed transaction number");
                if (!decimal.TryParse(ReadRequired("New amount in BTC: ").Replace(',', '.'),
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount))
                    throw new ArgumentException("Enter a numeric BTC amount");
                Transaction[] transactions = block.Transactions.ToArray();
                Transaction original = transactions[number - 1];
                if (amount == original.Amount) throw new ArgumentException("Enter a different amount");
                transactions[number - 1] = original with { Amount = amount };
                modified = block with { Transactions = transactions };
                ConsoleStyle.Detail("Changed", $"Transaction: {original.Id} | Amount: {original.Amount} -> {amount} BTC");
                break;
            case "2":
                string previous = ReadRequired("New PreviousHash: ");
                if (previous == block.PreviousHash) throw new ArgumentException("Enter a different hash");
                modified = block with { PreviousHash = previous };
                break;
            default: throw new ArgumentException("Choose change 1 or 2");
        }
        Block[] copy = chain.Chain.ToArray();
        copy[index] = modified;
        ConsoleStyle.Heading("AUDIT COPY RESULT");
        display.DisplayValidationResult(new BlockchainValidator().FindFirstInvalidBlock(copy), copy.Length);
        ConsoleStyle.Heading("ORIGINAL HISTORY");
        display.DisplayValidationResult(chain.FindFirstInvalidBlock(), chain.Chain.Count);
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
