namespace FintechBlockchain;

public sealed record TransactionVerificationResult(Guid TransactionId, bool IsValid, string Reason);

public sealed class TransactionVerificationCenter
{
    private readonly TransactionService transactionService = new();
    private readonly Dictionary<Guid, Transaction> reviewed = new();

    public int TotalChecked { get; private set; }
    public int Accepted { get; private set; }
    public int Rejected { get; private set; }
    public int UniqueTransactionIds => reviewed.Count;

    public Transaction? FindReviewedTransaction(Guid id) => reviewed.GetValueOrDefault(id);

    public TransactionVerificationResult Verify(Transaction transaction)
    {
        return Check(transaction, () => transactionService.ValidateTransaction(transaction));
    }

    public TransactionVerificationResult Submit(BlockChain chain, Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(chain);
        return Check(transaction, () =>
        {
            transactionService.ValidateTransaction(transaction);
            chain.SubmitTransaction(transaction);
        });
    }

    private TransactionVerificationResult Check(Transaction transaction, Action validate)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        bool valid;
        string reason;
        try
        {
            validate();
            valid = true;
            reason = "All required checks passed";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException)
        {
            valid = false;
            reason = exception.Message;
        }
        reviewed[transaction.Id] = transaction;
        TotalChecked++;
        if (valid) Accepted++;
        else Rejected++;
        return new TransactionVerificationResult(transaction.Id, valid, reason);
    }
}
