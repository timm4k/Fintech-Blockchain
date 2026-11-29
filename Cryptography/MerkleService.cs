using System.Text.Json;

namespace FintechBlockchain;

public sealed class MerkleService
{
    private readonly HashingService hashingService = new();

    public string ComputeTransactionHash(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return hashingService.ComputeHash(JsonSerializer.Serialize(transaction));
    }

    public string ComputeMerkleRoot(IEnumerable<Transaction> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        return ComputeRootFromHashes(transactions.Select(ComputeTransactionHash).ToArray());
    }

    public string ComputeRootFromHashes(IReadOnlyList<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        if (hashes.Count == 0) return hashingService.ComputeHash(string.Empty);
        if (hashes.Any(hash => !IsHash(hash))) throw new ArgumentException("Invalid transaction hash");
        List<string> level = hashes.ToList();
        while (level.Count > 1) level = NextLevel(level);
        return level[0];
    }

    public MerkleProof GetMerkleProof(IReadOnlyList<string> hashes, Guid transactionId, int index)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, hashes.Count);
        if (hashes.Any(hash => !IsHash(hash))) throw new ArgumentException("Invalid transaction hash");
        int originalIndex = index;
        List<string> level = hashes.ToList();
        var steps = new List<MerkleProofStep>();
        while (level.Count > 1)
        {
            bool isLeft = index % 2 == 1;
            int siblingIndex = isLeft ? index - 1 : Math.Min(index + 1, level.Count - 1);
            steps.Add(new MerkleProofStep(level[siblingIndex], isLeft));
            level = NextLevel(level);
            index /= 2;
        }
        return new MerkleProof(transactionId, originalIndex, hashes.Count, steps.AsReadOnly());
    }

    public bool VerifyMerkleProof(Transaction transaction, MerkleProof proof, string originalMerkleRoot)
    {
        return IsHash(originalMerkleRoot) && RecoverMerkleRoot(transaction, proof) == originalMerkleRoot;
    }

    public string? RecoverMerkleRoot(Transaction transaction, MerkleProof proof)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(proof);
        if (proof.TransactionId != transaction.Id
            || proof.TransactionCount <= 0 || proof.TransactionIndex < 0
            || proof.TransactionIndex >= proof.TransactionCount || proof.Steps is null) return null;
        string hash = ComputeTransactionHash(transaction);
        int index = proof.TransactionIndex;
        int width = proof.TransactionCount;
        foreach (MerkleProofStep step in proof.Steps)
        {
            if (width <= 1 || step is null || !IsHash(step.Hash)
                || step.IsLeft != (index % 2 == 1)) return null;
            if (index % 2 == 0 && index + 1 == width && step.Hash != hash) return null;
            hash = step.IsLeft ? HashPair(step.Hash, hash) : HashPair(hash, step.Hash);
            index /= 2;
            width = width / 2 + width % 2;
        }
        return width == 1 ? hash : null;
    }

    private List<string> NextLevel(IReadOnlyList<string> level)
    {
        var next = new List<string>((level.Count + 1) / 2);
        for (int index = 0; index < level.Count; index += 2)
            next.Add(HashPair(level[index], level[Math.Min(index + 1, level.Count - 1)]));
        return next;
    }

    private string HashPair(string left, string right) => hashingService.ComputeHash(left + right);

    private static bool IsHash(string? hash) => hash is { Length: 64 }
        && hash.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
