using System.Security.Cryptography;

namespace FintechBlockchain;

public sealed class SecurityAudit
{
    public IReadOnlyList<SecurityAuditResult> Run()
    {
        using var owner = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var signer = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var third = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var fourth = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        using var recipient = new Wallet(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        var service = new TransactionService();
        var results = new List<SecurityAuditResult>();

        void Check(string scenario, Func<string> test)
        {
            try { results.Add(new(scenario, true, test())); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or InvalidDataException or CryptographicException or OverflowException)
            { results.Add(new(scenario, false, exception.Message)); }
        }

        Check("1 | TRANSFER WITHOUT FUNDS", () =>
        {
            var chain = NewChain();
            Require(chain.GetBalance(owner.Address) == 0, "Sender must have no funds");
            return RejectSubmission(chain, service.CreateTransaction(owner, recipient.Address, 1), "Insufficient funds");
        });

        Check("2 | FOURTH OUTGOING TRANSACTION", () =>
        {
            var chain = Fund(owner);
            decimal balance = chain.GetBalance(owner.Address);
            for (int index = 0; index < Mempool.MaxOutgoingPerWallet; index++)
                chain.SubmitTransaction(service.CreateTransaction(owner, recipient.Address, balance / 5));
            Require(chain.Mempool.Count == Mempool.MaxOutgoingPerWallet, "Three transfers must be pending");
            return RejectSubmission(chain, service.CreateTransaction(owner, recipient.Address, balance), "3 unconfirmed");
        });

        Check("2b | RESERVATIONS BEYOND THE NEXT BLOCK BATCH", () =>
        {
            var chain = Fund(owner, signer, third, fourth);
            Wallet[] fillers = [signer, third, fourth];
            for (int index = 0; index < chain.MaxTransactionsPerBlock; index++)
                chain.SubmitTransaction(service.CreateTransaction(fillers[index / Mempool.MaxOutgoingPerWallet], recipient.Address, 1));
            decimal balance = chain.GetBalance(owner.Address);
            chain.SubmitTransaction(service.CreateTransaction(owner, recipient.Address, balance * 0.4m));
            chain.SubmitTransaction(service.CreateTransaction(owner, recipient.Address, balance * 0.4m));
            Require(chain.Mempool.Peek(chain.MaxTransactionsPerBlock).All(tx => tx.From != owner.Address),
                "Sender reservations must be outside the next batch");
            Require(chain.GetAvailableBalance(owner.Address) == balance * 0.2m, "Whole mempool must reserve funds");
            return $"Pending: {chain.Mempool.Count} | Next batch: {chain.MaxTransactionsPerBlock} | Available: {chain.GetAvailableBalance(owner.Address)} BTC\n"
                + RejectSubmission(chain, service.CreateTransaction(owner, recipient.Address, balance * 0.3m), "Insufficient funds");
        });

        Check("3 | USER-CREATED COINBASE OF 1000 BTC", () =>
        {
            var chain = NewChain();
            return RejectSubmission(chain, Transaction.CreateCoinbaseTransaction(owner.Address, 1000), "Only the blockchain");
        });

        Check("4 | ANOTHER KEY SIGNS FOR THE OWNER", () =>
        {
            var chain = Fund(owner);
            Transaction genuine = service.CreateTransaction(owner, recipient.Address, 1);
            chain.SubmitTransaction(genuine);
            Require(chain.Mempool.PendingTransactions.Contains(genuine), "Genuine owner transaction must be accepted");
            var forged = new Transaction(Guid.NewGuid(), owner.Address, recipient.Address, 1,
                "BTC", DateTime.UtcNow, signer.PublicKey, string.Empty);
            forged = forged with { Signature = Convert.ToBase64String(signer.Sign(forged.GetDataToSign())) };
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(signer.PublicKey), out _);
            Require(key.VerifyData(forged.GetDataToSign(), Convert.FromBase64String(forged.Signature), HashAlgorithmName.SHA256),
                "Attack must use a genuine signature from the wrong key");
            return $"Owner: {DisplayText.Shorten(owner.Address)} | Signing key address: {DisplayText.Shorten(signer.Address)}\n"
                + "Genuine owner transfer: Accepted | Signature under attacker's key: Valid\n"
                + RejectSubmission(chain, forged, "Sender address does not match sender public key");
        });

        Check("5 | CONFIRMED REPLAY WITH SUFFICIENT BALANCE", () =>
        {
            var chain = Fund(owner);
            Transaction transaction = service.CreateTransaction(owner, recipient.Address, 1);
            chain.SubmitTransaction(transaction);
            chain.MinePending(owner.Address);
            Require(chain.IsAlreadyInChain(transaction.Id.ToString()), "Transfer must already be confirmed");
            Require(chain.GetAvailableBalance(owner.Address) >= transaction.Amount, "Sender must still have enough funds");
            return $"Already confirmed: True | Available: {chain.GetAvailableBalance(owner.Address)} BTC\n"
                + RejectSubmission(chain, transaction, "already confirmed");
        });

        Check("6 | OLD BLOCKS AFTER DIFFICULTY INCREASE", () =>
        {
            var chain = new BlockChain(1, adjustmentInterval: 2, targetBlockTime: TimeSpan.FromDays(1));
            chain.MinePending(owner.Address);
            Block oldBlock = chain.Chain[^1];
            string oldHash = oldBlock.Hash;
            int previousDifficulty = chain.Difficulty;
            chain.MinePending(owner.Address);
            Require(chain.Difficulty > previousDifficulty, "Difficulty must actually increase");
            chain.MinePending(owner.Address);
            Require(oldBlock.DifficultyAtMining == previousDifficulty && oldBlock.Hash == oldHash,
                "Old block difficulty and hash must remain unchanged");
            Require(chain.Chain[^1].DifficultyAtMining == chain.Difficulty && chain.IsValid(), "New and old blocks must validate");
            var hashing = new HashingService();
            Require(hashing.ComputeHash(oldBlock with { DifficultyAtMining = oldBlock.DifficultyAtMining + 1 }) != oldHash,
                "Difficulty must be committed in the block hash");
            foreach (int invalid in new[] { 0, 65 })
            {
                Block invalidBlock = oldBlock with { DifficultyAtMining = invalid };
                bool miningRejected = false;
                bool hashingRejected = false;
                try { new MiningService(hashing).MineBlock(invalidBlock); }
                catch (ArgumentOutOfRangeException) { miningRejected = true; }
                try { hashing.ComputeHash(invalidBlock); }
                catch (ArgumentOutOfRangeException) { hashingRejected = true; }
                Require(miningRejected && hashingRejected, "Invalid difficulty must be rejected before mining and hashing");
            }
            return $"Difficulty: {previousDifficulty} -> {chain.Difficulty} | Old block: {oldBlock.DifficultyAtMining} | New block: {chain.Chain[^1].DifficultyAtMining}\n"
                + "Old hash unchanged: True | Difficulty committed in hash: True | Blockchain valid: True\nInvalid difficulty (0, 65) rejected by mining and hashing: True";
        });

        Check("7 | DUPLICATE ID ALREADY IN MEMPOOL", () =>
        {
            var chain = Fund(owner);
            Transaction transaction = service.CreateTransaction(owner, recipient.Address, 1);
            chain.SubmitTransaction(transaction);
            return RejectSubmission(chain, transaction, "Duplicate transaction ID");
        });

        Check("8 | MINED BLOCK WITH AN EXCESSIVE REWARD", () =>
        {
            var chain = Fund(owner);
            var block = new Block
            {
                Index = chain.Chain.Count, TimeStamp = DateTime.UtcNow, Data = "Transactions",
                Author = owner.Address, PreviousHash = chain.Chain[^1].Hash, DifficultyAtMining = chain.Difficulty,
                Transactions = [Transaction.CreateCoinbaseTransaction(owner.Address, 1000)]
            };
            new MiningService(new HashingService()).MineBlock(block);
            Require(block.IsMerkleRootValid() && block.Hash == new HashingService().ComputeHash(block)
                && block.Hash.StartsWith(new string('0', block.DifficultyAtMining), StringComparison.Ordinal),
                "Attack block must have a real MerkleRoot and valid Proof of Work");
            string reason;
            try
            {
                BlockChain.Restore(chain.Chain.Append(block).ToArray(), chain.Difficulty,
                    chain.AdjustmentInterval, chain.TargetBlockTime);
                throw new InvalidOperationException("Excessive reward was accepted");
            }
            catch (InvalidDataException exception) { reason = exception.Message; }
            Require(reason.Contains("Invalid mining reward", StringComparison.Ordinal) && chain.IsValid(), "Reward rule must reject the block");
            return $"MerkleRoot and Proof of Work: Valid | Expected reward: {chain.GetCurrentReward()} BTC | Claimed: 1000 BTC\nRejected: {reason}";
        });
        return results.AsReadOnly();
    }

    private static BlockChain NewChain() => new(1, adjustmentInterval: 10000);

    private static BlockChain Fund(params Wallet[] wallets)
    {
        BlockChain chain = NewChain();
        foreach (Wallet wallet in wallets) chain.MinePending(wallet.Address);
        return chain;
    }

    private static string RejectSubmission(BlockChain chain, Transaction transaction, string expectedReason)
    {
        string[] blocks = chain.Chain.Select(block => block.Hash).ToArray();
        Guid[] pending = chain.Mempool.PendingTransactions.Select(tx => tx.Id).ToArray();
        string? rejection = null;
        try { chain.SubmitTransaction(transaction); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException)
        { rejection = exception.Message; }
        Require(rejection is not null && rejection.Contains(expectedReason, StringComparison.Ordinal),
            $"Expected rejection: {expectedReason} | Actual: {rejection ?? "Accepted"}");
        Require(blocks.SequenceEqual(chain.Chain.Select(block => block.Hash))
            && pending.SequenceEqual(chain.Mempool.PendingTransactions.Select(tx => tx.Id)) && chain.IsValid(),
            "Rejected submission must leave the ledger and queue unchanged");
        return $"Rejected: {rejection}\nBlocks: {blocks.Length} -> {chain.Chain.Count} | Mempool: {pending.Length} -> {chain.Mempool.Count} | Blockchain valid: True";
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
