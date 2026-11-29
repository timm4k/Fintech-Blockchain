namespace FintechBlockchain;

public sealed class TransactionService
{
    public Transaction CreateTransaction(Wallet sender, string to, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(sender);
        WalletService.RequireAddress(to);
        ValidateAmount(amount);
        if (sender.Address == to) throw new ArgumentException("Sender and recipient must be different");
        var transaction = new Transaction(Guid.NewGuid(), sender.Address, to, amount,
            "BTC", DateTime.UtcNow, sender.PublicKey, string.Empty);
        transaction = transaction with
        {
            Signature = Convert.ToBase64String(sender.Sign(transaction.GetDataToSign()))
        };
        Validate(transaction);
        return transaction;
    }

    public void ValidateTransaction(Transaction transaction)
    {
        Validate(transaction);
    }

    public static void Validate(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        WalletService.RequireAddress(transaction.To);
        ValidateAmount(transaction.Amount, allowZero: transaction.IsCoinbase);
        if (transaction.Asset != "BTC") throw new ArgumentException("Only BTC transactions are supported");
        if (transaction.Id == Guid.Empty || transaction.TimeStamp.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Transaction requires an ID and a UTC timestamp");
        if (transaction.IsCoinbase)
        {
            if (transaction.From != Transaction.CoinbaseSender
                || transaction.SenderPublicKey != string.Empty || transaction.Signature != string.Empty)
                throw new ArgumentException("Invalid coinbase transaction");
            return;
        }
        WalletService.RequireAddress(transaction.From);
        if (transaction.From == transaction.To)
            throw new ArgumentException("Sender and recipient must be different");
        string? signatureError = WalletService.GetSignatureError(transaction);
        if (signatureError is not null) throw new ArgumentException(signatureError);
    }

    private static void ValidateAmount(decimal amount, bool allowZero = false)
    {
        if (amount < 0 || (!allowZero && amount == 0) || decimal.Round(amount, 8) != amount)
            throw new ArgumentException(allowZero
                ? "Coinbase amount must be non-negative with at most 8 decimal places"
                : "BTC amount must be positive with at most 8 decimal places");
    }
}
