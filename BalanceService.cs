namespace FintechBlockchain;

public sealed class BalanceService
{
    public decimal GetBalance(string address, IEnumerable<Block> chain)
    {
        WalletService.RequireAddress(address);
        decimal balance = 0;
        foreach (Transaction transaction in chain.SelectMany(block => block.Transactions))
        {
            if (transaction.To == address) balance = checked(balance + transaction.Amount);
            if (!transaction.IsCoinbase && transaction.From == address)
                balance = checked(balance - transaction.Amount);
        }
        return balance;
    }

    public decimal GetAvailableBalance(string address, IEnumerable<Block> chain,
        IEnumerable<Transaction> pending)
    {
        decimal balance = GetBalance(address, chain);
        foreach (Transaction transaction in pending)
        {
            if (!transaction.IsCoinbase && transaction.From == address)
                balance = checked(balance - transaction.Amount);
        }
        return balance;
    }

    public bool HasSufficientBalance(string address, decimal amount, IEnumerable<Block> chain,
        IEnumerable<Transaction> pending)
    {
        return amount > 0 && GetAvailableBalance(address, chain, pending) >= amount;
    }

    public void ValidateSpending(IEnumerable<Transaction> transactions, IEnumerable<Block> chain)
    {
        var remaining = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (Transaction transaction in transactions)
        {
            if (transaction.IsCoinbase)
                throw new ArgumentException("Mining rewards cannot be submitted as ordinary transactions");
            if (!remaining.TryGetValue(transaction.From, out decimal available))
                available = GetBalance(transaction.From, chain);
            if (transaction.Amount > available)
                throw new InvalidOperationException(
                    $"Insufficient funds for {DisplayText.Shorten(transaction.From)} | Available: {available} BTC | Required: {transaction.Amount} BTC");
            remaining[transaction.From] = checked(available - transaction.Amount);
        }
    }
}
