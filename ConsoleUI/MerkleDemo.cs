using System.Security.Cryptography;

namespace FintechBlockchain;

public sealed class MerkleDemo
{
    private readonly BlockChainDisplayService display;

    public MerkleDemo(BlockChainDisplayService display)
    {
        this.display = display;
    }

    public void Run()
    {
        using var sender = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var secondSender = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var thirdSender = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var recipient = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        Wallet[] senders = [sender, secondSender, thirdSender];
        var chain = new BlockChain(1, adjustmentInterval: 100);
        foreach (Wallet wallet in senders) chain.MinePending(wallet.Address);
        var service = new TransactionService();
        for (int amount = 1; amount <= chain.MaxTransactionsPerBlock; amount++)
            chain.SubmitTransaction(service.CreateTransaction(senders[(amount - 1) % senders.Length], recipient.Address, amount));
        chain.MinePending(sender.Address);
        Block block = chain.Chain[^1];
        string originalRoot = block.MerkleRoot;
        Console.WriteLine("ISOLATED DEMONSTRATION | Real signatures and Proof of Work");
        Console.WriteLine($"Funding reward per sender: {chain.Chain[1].Transactions[0].Amount:0.########} BTC | Senders: {senders.Length} | Transfers: {block.Transactions.Count - 1} | Coinbase: 1 | Total: {block.Transactions.Count}");
        Console.WriteLine($"Block hash: {block.Hash}");
        Console.WriteLine($"Original MerkleRoot: {originalRoot}");
        Console.WriteLine();
        Console.WriteLine($"{"Position",-10}{"Type",-12}{"Amount (BTC)",-16}ID");
        for (int index = 0; index < block.Transactions.Count; index++)
        {
            Transaction tx = block.Transactions[index];
            Console.WriteLine($"{index + 1,-10}{(tx.IsCoinbase ? "Coinbase" : "Transfer"),-12}{tx.Amount,-16}{tx.Id}");
        }
        Console.WriteLine();
        Console.WriteLine("1 | ORIGINAL BLOCK");
        display.DisplayMerkleIntegrity(block);

        Transaction original = block.Transactions[3];
        MerkleProof proof = block.GetMerkleProof(original.Id.ToString());
        Console.WriteLine();
        Console.WriteLine("2 | MERKLE PROOF FOR ORIGINAL TRANSACTION");
        display.DisplayMerkleProof(original, proof, originalRoot);

        Transaction[] modified = block.Transactions.ToArray();
        modified[3] = original with { Amount = original.Amount + 1m };
        Block auditCopy = block with { Transactions = modified };
        Console.WriteLine();
        Console.WriteLine($"3 | ONE AMOUNT CHANGED IN AUDIT COPY | Position: 4 | {original.Amount} -> {modified[3].Amount} BTC");
        display.DisplayMerkleIntegrity(auditCopy);
        Console.WriteLine($"Same proof, changed transaction: {(new MerkleService().VerifyMerkleProof(modified[3], proof, originalRoot) ? "Valid" : "Invalid")}");
        Console.WriteLine($"Changed transaction signature valid: {WalletCryptography.VerifySignature(modified[3])}");

        modified[6] = modified[6] with { Amount = modified[6].Amount + 1m };
        modified[7] = modified[7] with { Amount = modified[7].Amount + 1m };
        Block multipleChanges = block with { Transactions = modified };
        Console.WriteLine();
        Console.WriteLine("4 | THREE AMOUNTS CHANGED IN AUDIT COPY | Positions: 4, 7, 8");
        display.DisplayMerkleIntegrity(multipleChanges);
        Console.WriteLine();
        Console.WriteLine($"Original block integrity: {(block.IsMerkleRootValid() ? "Valid" : "Invalid")}");
        Console.WriteLine($"Original chain valid: {chain.IsValid()}");
        Console.WriteLine("Audit copies are not added to the ledger");
    }
}
