namespace FintechBlockchain;

public sealed record InvalidBlockResult(int Index, string Reason, Guid? TransactionId = null)
{
    public override string ToString() => $"Block {Index}: {Reason}"
        + (TransactionId is null ? string.Empty : $" | Transaction ID: {TransactionId}");
}
