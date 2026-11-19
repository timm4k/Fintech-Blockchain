using System.Text;
using FintechBlockchain;

Console.OutputEncoding = Encoding.UTF8;
string storagePath = args.Length == 0 ? Path.Combine("data", "balance-ledger.json") : args[0];
try
{
    string walletDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storagePath))!, "wallets");
    new BlockchainMenu(new BlockchainStorage(storagePath), new WalletService(walletDirectory)).Run();
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
    or InvalidDataException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException
    or System.Security.Cryptography.CryptographicException)
{
    Console.Error.WriteLine($"Cannot open blockchain: {exception.Message}");
    Environment.ExitCode = 1;
}
