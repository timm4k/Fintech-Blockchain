namespace FintechBlockchain;

internal sealed record MenuCommand(string Label, string? Heading, Action Execute)
{
    public static readonly MenuCommand Navigation = new("", null, () => { });
}

internal sealed class MenuLayout
{
    public IReadOnlyDictionary<string, (string Title, MenuCommand[] Items)> Sections { get; }
    public MenuCommand Network { get; }

    public MenuLayout(WalletConsole wallet, ChecksConsole checks, NetworkConsole network,
        BlockChainDisplayService display, BlockChain chain, IWalletStore store)
    {
        Sections = new Dictionary<string, (string, MenuCommand[])>
        {
            ["1"] = ("WALLET", [
                new("Create wallet", "CREATE WALLET", wallet.CreateWallet),
                new("List wallets", null, () => WalletConsole.DisplayWalletList(store.ListWallets())),
                new("Wallet balances", "WALLET BALANCES", wallet.ShowWallets),
                new("Wallet transaction history", "WALLET TRANSACTION HISTORY", wallet.ShowWalletHistory),
                new("Select active wallet", null, wallet.SelectActiveWallet)]),
            ["2"] = ("TRANSACTIONS", [
                new("Create transaction", "ADD TRANSACTION", wallet.CreateTransaction),
                new("Transaction history", "TRANSACTION HISTORY", wallet.ShowHistory),
                new("Show mempool", "MEMPOOL", () => display.DisplayMempool(chain.Mempool)),
                new("Verify transaction by ID", null, checks.VerifyTransactionById)]),
            ["3"] = ("MINING", [
                new("Mine block", "MINE BLOCK", wallet.MineBlock),
                new("Show blockchain", "BLOCKCHAIN", () => display.DisplayChain(chain))]),
            ["4"] = ("BLOCKCHAIN VALIDATION", [
                new("Validate blockchain / find first invalid block", "VALIDATE BLOCKCHAIN", checks.ShowValidation),
                new("Merkle proof", "MERKLE PROOF", checks.ShowMerkleProof),
                new("Merkle integrity (8 transactions)", "MERKLE INTEGRITY DEMONSTRATION", () => new MerkleDemo(display).Run())]),
            ["5"] = ("SECURITY & AUDIT", [
                new("Security audit", "SECURITY AUDIT", ChecksConsole.ShowSecurityAudit),
                new("Audit copy: find first invalid block", "FIND FIRST INVALID BLOCK", checks.ShowValidationCopy),
                new("Transaction verification center", "TRANSACTION VERIFICATION CENTER", checks.ShowTransactionVerificationCenter),
                new("Resubmit confirmed transaction", "RESUBMIT CONFIRMED TRANSACTION", checks.ResubmitConfirmedTransaction)])
        };
        Network = new("P2P Network", null, network.Show);
    }
}
