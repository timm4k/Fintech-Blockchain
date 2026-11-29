using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FintechBlockchain;

public sealed class HashingService
{
    public string ComputeHash(string data)
    {
        return Convert.ToHexStringLower(ComputeDigest(data));
    }

    public string ComputeHash(string data, long nonce)
    {
        return ComputeHash($"{data}|{nonce}");
    }

    public string ComputeHash(Block block)
    {
        return ComputeHash(GetBlockData(block), block.Nonce);
    }

    public string GetBlockData(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentOutOfRangeException.ThrowIfLessThan(block.DifficultyAtMining, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(block.DifficultyAtMining, 64);
        return JsonSerializer.Serialize(new
        {
            block.Index, block.TimeStamp, block.Data, block.PreviousHash,
            block.DifficultyAtMining, block.Author, block.MerkleRoot,
            TransactionCount = block.Transactions.Count
        });
    }

    private static byte[] ComputeDigest(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return SHA256.HashData(Encoding.UTF8.GetBytes(data));
    }
}
