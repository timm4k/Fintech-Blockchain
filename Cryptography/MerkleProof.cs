namespace FintechBlockchain;

public sealed record MerkleProofStep(string Hash, bool IsLeft);

public sealed record MerkleProof(
    Guid TransactionId,
    int TransactionIndex,
    int TransactionCount,
    IReadOnlyList<MerkleProofStep> Steps);
