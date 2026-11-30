using System.Security.Cryptography;

namespace FintechBlockchain;

public static class WalletCryptography
{
    public static bool IsValidAddress(string? address)
    {
        return address is { Length: 64 }
            && address.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    public static void RequireAddress(string address)
    {
        if (!IsValidAddress(address))
            throw new ArgumentException("Address must contain 64 lowercase hexadecimal characters");
    }

    public static string GetAddress(ReadOnlySpan<byte> publicKey)
    {
        return Convert.ToHexStringLower(SHA256.HashData(publicKey));
    }

    public static bool VerifySignature(Transaction transaction)
    {
        return GetSignatureError(transaction) is null;
    }

    public static string? GetSignatureError(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (string.IsNullOrWhiteSpace(transaction.SenderPublicKey)) return "Sender public key is missing";
        if (string.IsNullOrWhiteSpace(transaction.Signature)) return "Digital signature is missing";
        byte[] publicKey;
        using var key = ECDsa.Create();
        try
        {
            publicKey = Convert.FromBase64String(transaction.SenderPublicKey);
            key.ImportSubjectPublicKeyInfo(publicKey, out int bytesRead);
            if (bytesRead != publicKey.Length || key.KeySize != 256) return "Invalid sender public key";
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or ArgumentException)
        {
            return "Invalid sender public key";
        }
        if (GetAddress(publicKey) != transaction.From)
            return "Sender address does not match sender public key";
        try
        {
            return key.VerifyData(transaction.GetDataToSign(), Convert.FromBase64String(transaction.Signature),
                HashAlgorithmName.SHA256) ? null : "Digital signature does not match transaction data";
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or ArgumentException)
        {
            return "Invalid digital signature encoding or value";
        }
    }
}
