namespace FintechBlockchain;

public sealed record TransactionVerificationResult(Guid TransactionId, bool IsValid, string Reason);
