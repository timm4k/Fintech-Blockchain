namespace FintechBlockchain;

public sealed class BlockchainValidator
{
    private readonly HashingService hashing = new();
    private readonly MerkleService merkle = new();

    public InvalidBlockResult? FindFirstInvalidBlock(IReadOnlyList<Block> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (blocks.Count == 0) return new(0, "Blockchain has no genesis block");
        var ids = new HashSet<Guid>();
        var balances = new Dictionary<string, decimal>(StringComparer.Ordinal);
        for (int index = 0; index < blocks.Count; index++)
        {
            Block? block = blocks[index];
            if (block is null) return new(index, "Block is missing");
            if (block.Index != index) return new(index, $"Incorrect block index: stored {block.Index}");
            if (!WalletCryptography.IsValidAddress(block.Author) || block.TimeStamp.Kind != DateTimeKind.Utc || block.Data is null)
                return new(index, "Invalid block author, timestamp or data");
            if (block.DifficultyAtMining is < 1 or > 64) return new(index, "Invalid Proof of Work difficulty");
            if (block.Nonce < 0) return new(index, "Nonce must not be negative");
            string previous = index == 0 ? "0" : blocks[index - 1].Hash;
            if (block.PreviousHash != previous) return new(index, "Broken PreviousHash");
            if (index == 0 && block.Transactions.Count != 0) return new(index, "Genesis must not create funds");
            if (block.Transactions.Count > BlockChain.TransactionLimit + 1)
                return new(index, $"A block may contain at most {BlockChain.TransactionLimit} transfers and one mining reward");
            if (index > 0 && block.Transactions.Count == 0) return new(index, "Missing mining reward");

            var spent = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var updated = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var hashes = new List<string>(block.Transactions.Count);
            for (int position = 0; position < block.Transactions.Count; position++)
            {
                Transaction? transaction = block.Transactions[position];
                Guid? id = transaction is not null && transaction.Id != Guid.Empty ? transaction.Id : null;
                InvalidBlockResult Error(string reason) => new(index, $"Transaction at position {position + 1}: {reason}", id);
                if (transaction is null) return Error("Transaction is missing");
                try { TransactionService.Validate(transaction); }
                catch (ArgumentException exception) { return Error(exception.Message); }
                if (!ids.Add(transaction.Id)) return Error("Duplicate transaction ID");
                if (position == 0 && !transaction.IsCoinbase)
                    return Error("Each block must start with exactly one mining reward");
                if (position > 0 && transaction.IsCoinbase)
                    return Error("Additional coinbase transaction is forbidden");
                if (transaction.IsCoinbase)
                {
                    decimal expected = BlockChain.GetRewardForBlock(index);
                    if (transaction.Amount != expected || transaction.To != block.Author)
                        return Error($"Invalid mining reward for block {index} | Expected: {expected:0.########} BTC | Actual: {transaction.Amount:0.########} BTC | Recipient must match block author");
                }
                try
                {
                    if (!transaction.IsCoinbase)
                    {
                        decimal available = balances.GetValueOrDefault(transaction.From) - spent.GetValueOrDefault(transaction.From);
                        if (transaction.Amount > available)
                            return Error($"Insufficient funds | Available: {available} BTC | Required: {transaction.Amount} BTC");
                        spent[transaction.From] = checked(spent.GetValueOrDefault(transaction.From) + transaction.Amount);
                        updated[transaction.From] = checked(Current(transaction.From) - transaction.Amount);
                    }
                    updated[transaction.To] = checked(Current(transaction.To) + transaction.Amount);
                }
                catch (OverflowException) { return Error("Balance exceeds the supported numeric range"); }
                hashes.Add(merkle.ComputeTransactionHash(transaction));
            }
            if (hashes.Count != block.OriginalTransactionHashes.Count)
                return new(index, "Transaction reference hash count does not match the block");
            for (int position = 0; position < hashes.Count; position++)
                if (hashes[position] != block.OriginalTransactionHashes[position])
                    return new(index, $"Transaction reference hash mismatch at position {position + 1}", block.Transactions[position].Id);
            if (merkle.ComputeRootFromHashes(hashes) != block.MerkleRoot) return new(index, "Invalid MerkleRoot");
            if (block.Hash != hashing.ComputeHash(block)) return new(index, "Incorrect Hash");
            if (!block.Hash.StartsWith(new string('0', block.DifficultyAtMining), StringComparison.Ordinal))
                return new(index, "Invalid Proof of Work");
            foreach ((string address, decimal balance) in updated) balances[address] = balance;

            decimal Current(string address) => updated.TryGetValue(address, out decimal balance)
                ? balance : balances.GetValueOrDefault(address);
        }
        return null;
    }
}
