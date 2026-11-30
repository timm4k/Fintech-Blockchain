using System.Security.Cryptography;

namespace FintechBlockchain;

public sealed class Wallet : IDisposable
{
    private readonly ECDsa key;

    public string Address { get; }
    public string PublicKey { get; }

    internal Wallet(ECDsa key)
    {
        this.key = key;
        byte[] publicKey = key.ExportSubjectPublicKeyInfo();
        PublicKey = Convert.ToBase64String(publicKey);
        Address = WalletCryptography.GetAddress(publicKey);
    }

    public byte[] Sign(byte[] data)
    {
        return key.SignData(data, HashAlgorithmName.SHA256);
    }

    internal byte[] ExportPrivateKey()
    {
        return key.ExportPkcs8PrivateKey();
    }

    public void Dispose()
    {
        key.Dispose();
    }
}
