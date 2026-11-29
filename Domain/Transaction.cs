using System.Text.Json;

namespace FintechBlockchain;

public sealed record Transaction(
    Guid Id,
    string From,
    string To,
    decimal Amount,
    string Asset,
    DateTime TimeStamp,
    string SenderPublicKey,
    string Signature)
{
    public const string CoinbaseSender = "COINBASE";
    public bool IsCoinbase { get; init; }

    public static Transaction CreateCoinbaseTransaction(string to, decimal amount)
    {
        var transaction = new Transaction(Guid.NewGuid(), CoinbaseSender, to, amount,
            "BTC", DateTime.UtcNow, string.Empty, string.Empty) { IsCoinbase = true };
        TransactionService.Validate(transaction);
        return transaction;
    }

    public byte[] GetDataToSign()
    {
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id, From, To, Amount, Asset, TimeStamp, SenderPublicKey, IsCoinbase
        });
    }
}
