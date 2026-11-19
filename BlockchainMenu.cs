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
    private readonly List<Transaction> pending;
    private bool hasUnsavedChanges;

    public BlockchainMenu(BlockchainStorage storage, WalletService wallets)
    {
        this.storage = storage;
        this.wallets = wallets;
        (chain, pending) = storage.Load(display.DisplayMiningProgress);
    }

    public void Run()
    {
        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("1 - Create wallet");
            Console.WriteLine("2 - Show wallet balances");
            Console.WriteLine("3 - Add transaction");
            Console.WriteLine("4 - Mine block");
            Console.WriteLine("5 - Show transaction history");
            Console.WriteLine("6 - Validate blockchain");
            Console.WriteLine("7 - Show blockchain");
            Console.WriteLine("8 - Show wallet transaction history");
            Console.WriteLine("0 - Exit");
            Console.Write("Choose an option: ");
            string? option = Console.ReadLine()?.Trim();
            try
            {
                SaveChanges();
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
                        AddBlock();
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
                    default:
                        Console.WriteLine("Choose a number from 0 to 8");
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

    private void CreateWallet()
    {
        string name = ReadRequired("Wallet name: ");
        if (wallets.FindWallet(name) is not null)
            throw new ArgumentException("A wallet with this name already exists");
        string password = PasswordInput.Read("New wallet password (at least 8 characters): ");
        string confirmation = PasswordInput.Read("Confirm password: ");
        if (password != confirmation) throw new ArgumentException("Passwords do not match");
        WalletInfo wallet = wallets.CreateWallet(name, password);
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
            decimal available = chain.GetAvailableBalance(wallet.Address, pending);
            Console.WriteLine($"{index + 1,-4}{wallet.Name.PadRight(nameWidth)}{DisplayText.Shorten(wallet.Address),-16}{confirmed,12:0.########}{confirmed - available,12:0.########}{available,12:0.########}");
        }
    }

    private void DisplayWallet(WalletInfo wallet)
    {
        decimal confirmed = chain.GetBalance(wallet.Address);
        decimal available = chain.GetAvailableBalance(wallet.Address, pending);
        Console.WriteLine($"Name: {wallet.Name} | Address: {DisplayText.Shorten(wallet.Address)}");
        Console.WriteLine($"Balance: {confirmed} BTC | Reserved: {confirmed - available} BTC | Available: {available} BTC");
    }

    private static void DisplayWalletList(IReadOnlyList<WalletInfo> list)
    {
        for (int index = 0; index < list.Count; index++)
            Console.WriteLine($"[{index + 1}] {list[index].Name} ({DisplayText.Shorten(list[index].Address)})");
    }

    private void CreateTransaction()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string from = SelectWalletAddress(list, "Sender name or number: ");
        string to = SelectWalletAddress(list, "Recipient name, number or full address: ", allowExternal: true);
        decimal available = chain.GetAvailableBalance(from, pending);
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
        chain.ValidatePendingTransactions(pending.Append(transaction));
        pending.Add(transaction);
        hasUnsavedChanges = true;
        SaveChanges();
        Console.WriteLine($"Signed transaction added | Pending: {pending.Count}");
        display.DisplayTransactions([transaction]);
    }

    private void AddBlock()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string author = SelectWalletAddress(list, "Miner name or number: ");
        Console.WriteLine($"Mining block | Transfers: {pending.Count} | Reward: {BlockChain.MiningReward} BTC");
        chain.AddBlock(pending, author);
        pending.Clear();
        hasUnsavedChanges = true;
        SaveChanges();
        Block block = chain.Chain[^1];
        Console.WriteLine($"Block: {block.Index} | Transfers: {block.Transactions.Count - 1} | Reward: {BlockChain.MiningReward} BTC | Miner: {DisplayText.Shorten(author)}");
        Console.WriteLine($"Attempts: {block.MiningAttempts} | Mining time: {block.MiningDuration.TotalMilliseconds:F3} ms");
        Console.WriteLine($"Miner balance: {chain.GetBalance(author)} BTC");
    }

    private void SaveChanges()
    {
        if (!hasUnsavedChanges) return;
        storage.Save(chain, pending);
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
        Console.WriteLine($"TRANSACTION HISTORY | Confirmed: {chain.Chain.Sum(block => block.Transactions.Count)} | Pending: {pending.Count}");
        Console.WriteLine("CONFIRMED");
        display.DisplayTransactions(chain.Chain.SelectMany(block => block.Transactions));
        Console.WriteLine("PENDING");
        display.DisplayTransactions(pending);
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
