using System.Globalization;
using static FintechBlockchain.ConsoleInput;
using static FintechBlockchain.WalletConsole;
using static FintechBlockchain.VerificationDisplay;

namespace FintechBlockchain;

internal sealed class ChecksConsole(NodeSession session, IWalletStore wallets, BlockChainDisplayService display)
{
    private BlockChain chain => session.Chain;
    private TransactionVerificationCenter verification => session.Verification;

    public static void ShowSecurityAudit()
    {
        ConsoleStyle.Detail("Mode", "Isolated audit | Fresh keys, real signatures and Proof of Work");
        ConsoleStyle.Detail("Ledger", "Your wallets and main history are unchanged");
        Console.WriteLine();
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

    public void ResubmitConfirmedTransaction()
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
            session.MarkChanged();
            session.SaveChanges();
            Console.WriteLine("Submission accepted");
        }
        catch (ArgumentException exception)
        {
            Console.WriteLine($"Submission rejected: {exception.Message}");
        }
        Console.WriteLine($"Mempool after:  {chain.Mempool.Count}");
    }

    public void ShowTransactionVerificationCenter()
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
            session.SaveChanges();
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

    public void VerifyTransactionById()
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
            session.MarkChanged();
            session.SaveChanges();
        }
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

    public void ShowMerkleProof()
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

    public void ShowValidation()
    {
        display.DisplayValidationResult(chain.FindFirstInvalidBlock(), chain.Chain.Count);
    }

    public void ShowValidationCopy()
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
}
