using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FintechBlockchain;

public sealed class WalletService(string directory)
{
    private const int PasswordIterations = 600_000;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;
    private const int MaximumFileSize = 16_384;

    public WalletInfo CreateWallet(string name, string password)
    {
        name = ValidateName(name);
        if (ListWallets().Any(wallet => string.Equals(wallet.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A wallet with this name already exists");
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            throw new ArgumentException("Use a password with at least 8 characters");
        using var wallet = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        byte[] privateKey = wallet.ExportPrivateKey();
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(
            new WalletKeys(Convert.FromBase64String(wallet.PublicKey), privateKey));
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] encryptionKey = DeriveKey(password, salt);
        try
        {
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[TagSize];
            using var aes = new AesGcm(encryptionKey, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Encoding.UTF8.GetBytes(wallet.Address));
            Directory.CreateDirectory(directory);
            string destination = GetPath(wallet.Address);
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    JsonSerializer.Serialize(stream, new EncryptedWallet(wallet.Address, salt, nonce, ciphertext, tag, name, wallet.PublicKey),
                        new JsonSerializerOptions { WriteIndented = true });
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, destination);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            return new WalletInfo(name, wallet.Address, wallet.PublicKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(encryptionKey);
        }
    }

    public Wallet UnlockWallet(string address, string password)
    {
        RequireAddress(address);
        ArgumentException.ThrowIfNullOrEmpty(password);
        EncryptedWallet stored = ReadStoredWallet(address);
        byte[] encryptionKey = DeriveKey(password, stored.Salt);
        byte[] plaintext = new byte[stored.Ciphertext.Length];
        WalletKeys? keys = null;
        try
        {
            using var aes = new AesGcm(encryptionKey, TagSize);
            aes.Decrypt(stored.Nonce, stored.Ciphertext, stored.Tag, plaintext, Encoding.UTF8.GetBytes(address));
            keys = JsonSerializer.Deserialize<WalletKeys>(plaintext)
                ?? throw new InvalidDataException("Wallet keys are missing");
            if (keys.PrivateKey is null || keys.PublicKey is null)
                throw new InvalidDataException("Wallet keys are missing");
            ECDsa key = ECDsa.Create();
            try
            {
                key.ImportPkcs8PrivateKey(keys.PrivateKey, out int bytesRead);
                if (bytesRead != keys.PrivateKey.Length
                    || !key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(keys.PublicKey)
                    || GetAddress(keys.PublicKey) != address)
                    throw new CryptographicException("Wallet key pair does not match its address");
                return new Wallet(key);
            }
            catch
            {
                key.Dispose();
                throw;
            }
        }
        finally
        {
            if (keys?.PrivateKey is not null) CryptographicOperations.ZeroMemory(keys.PrivateKey);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(encryptionKey);
        }
    }

    public IReadOnlyList<WalletInfo> ListWallets()
    {
        if (!Directory.Exists(directory)) return [];
        var result = new List<WalletInfo>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
        {
            string address = Path.GetFileNameWithoutExtension(path);
            if (!IsValidAddress(address)) continue;
            EncryptedWallet stored = ReadStoredWallet(address);
            if (result.Any(wallet => string.Equals(wallet.Name, stored.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Stored wallets have duplicate names");
            result.Add(new WalletInfo(stored.Name, address, stored.PublicKey));
        }
        return result.OrderBy(wallet => wallet.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public WalletInfo? FindWallet(string query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        query = query.Trim();
        return ListWallets().FirstOrDefault(wallet =>
            string.Equals(wallet.Name, query, StringComparison.OrdinalIgnoreCase)
            || string.Equals(wallet.Address, query, StringComparison.OrdinalIgnoreCase));
    }

    private EncryptedWallet ReadStoredWallet(string address)
    {
        string path = GetPath(address);
        if (new FileInfo(path).Length > MaximumFileSize)
            throw new InvalidDataException("Wallet file is too large");
        using FileStream stream = File.OpenRead(path);
        EncryptedWallet stored = JsonSerializer.Deserialize<EncryptedWallet>(stream)
            ?? throw new InvalidDataException("Wallet file is empty");
        if (stored.Address != address || stored.Salt is not { Length: SaltSize }
            || stored.Nonce is not { Length: NonceSize } || stored.Tag is not { Length: TagSize }
            || stored.Ciphertext is not { Length: > 0 and <= MaximumFileSize })
            throw new InvalidDataException("Invalid wallet file");
        ValidateName(stored.Name);
        try
        {
            if (GetAddress(Convert.FromBase64String(stored.PublicKey)) != address)
                throw new InvalidDataException("Wallet public key does not match its address");
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("Invalid wallet public key", exception);
        }
        return stored;
    }

    private static string ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        if (name.Length > 40 || name.Any(char.IsControl) || name.All(char.IsDigit))
            throw new ArgumentException("Use a name up to 40 characters that is not only numbers");
        return name;
    }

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

    private string GetPath(string address)
    {
        return Path.Combine(directory, address + ".json");
    }

    private static byte[] DeriveKey(string password, byte[] salt)
    {
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordIterations, HashAlgorithmName.SHA256, KeySize);
    }

    private sealed record WalletKeys(byte[] PublicKey, byte[] PrivateKey);
    private sealed record EncryptedWallet(string Address, byte[] Salt, byte[] Nonce,
        byte[] Ciphertext, byte[] Tag, string Name, string PublicKey);
}
