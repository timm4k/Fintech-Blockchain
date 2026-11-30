using System.Globalization;
using static FintechBlockchain.ConsoleInput;
using static FintechBlockchain.VerificationDisplay;

namespace FintechBlockchain;

internal sealed class WalletConsole(NodeSession session, IWalletStore wallets, BlockChainDisplayService display)
{
    private readonly TransactionService transactions = new();
    private BlockChain chain => session.Chain;
    public string? ActiveWallet { get; private set; }
    private string? activeWallet => ActiveWallet;

    public void SelectActiveWallet()
    {
        var available = wallets.ListWallets();
        DisplayWalletList(available);
        ActiveWallet = SelectWalletAddress(available, "Active wallet name or number: ");
        DisplayWallet(available.Single(wallet => wallet.Address == ActiveWallet));
    }

    public void CreateWallet()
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

    public void ShowWallets()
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

    public static void DisplayWalletList(IReadOnlyList<WalletInfo> list)
    {
        Console.WriteLine($"  {"#",-4}{"Name",-28}Address");
        for (int index = 0; index < list.Count; index++)
            Console.WriteLine($"  {index + 1,-4}{list[index].Name,-28}{DisplayText.Shorten(list[index].Address)}");
        Console.WriteLine();
    }

    public void CreateTransaction()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string from = activeWallet ?? SelectWalletAddress(list, "Sender name or number: ");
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
        TransactionVerificationResult verificationResult = session.SubmitTransaction(transaction);
        DisplayVerification(verificationResult);
        if (!verificationResult.IsValid) return;
        Console.WriteLine();
        Console.WriteLine($"Signed transaction added | Pending: {chain.Mempool.Count}");
        display.DisplayTransactions([transaction]);
    }

    public void MineBlock()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string author = activeWallet ?? SelectWalletAddress(list, "Miner name or number: ");
        Console.WriteLine($"Mining block | Transfers: {Math.Min(chain.Mempool.Count, chain.MaxTransactionsPerBlock)} | Reward: {chain.GetCurrentReward():0.########} BTC");
        Block block = session.MineBlock(author);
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

    public void ShowWalletHistory()
    {
        IReadOnlyList<WalletInfo> list = wallets.ListWallets();
        if (list.Count == 0) throw new InvalidOperationException("Create a wallet first");
        DisplayWalletList(list);
        string address = SelectWalletAddress(list, "Wallet name or number: ");
        display.PrintTransactionHistory(chain, address);
    }

    public void ShowHistory()
    {
        Console.WriteLine($"TRANSACTION HISTORY | Confirmed: {chain.Chain.Sum(block => block.Transactions.Count)} | Pending: {chain.Mempool.Count}");
        Console.WriteLine("CONFIRMED");
        display.DisplayTransactions(chain.Chain.SelectMany(block => block.Transactions));
        Console.WriteLine("PENDING");
        display.DisplayTransactions(chain.Mempool.PendingTransactions);
    }
}
