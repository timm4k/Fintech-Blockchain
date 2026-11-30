namespace FintechBlockchain;

public interface IWalletStore
{
    WalletInfo CreateWallet(string name, string password);
    Wallet UnlockWallet(string address, string password);
    IReadOnlyList<WalletInfo> ListWallets();
    WalletInfo? FindWallet(string query);
}
