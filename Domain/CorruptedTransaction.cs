namespace FintechBlockchain;

public sealed record CorruptedTransaction(
    Guid? Id, int Position, string OriginalHash, string CurrentHash);
