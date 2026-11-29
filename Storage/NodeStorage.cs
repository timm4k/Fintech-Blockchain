using System.Security.Cryptography;
using System.Text;

namespace FintechBlockchain;

public static class NodeStorage
{
    public static string Prepare(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        string root = Path.GetFullPath(Path.Combine("data", "p2p"));
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root)))[..24];
        using var guard = new Mutex(false, "Local\\FintechBlockchain-" + name);
        bool acquired;
        try { acquired = guard.WaitOne(TimeSpan.FromSeconds(10)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("Another node is initializing storage");
        try
        {
            Directory.CreateDirectory(root);
            string seed = Path.Combine(root, "initial-ledger.json");
            if (!File.Exists(seed))
            {
                string existing = Path.Combine("data", "balance-ledger.json");
                BlockChain initial;
                if (File.Exists(existing))
                {
                    BlockChain saved = new BlockchainStorage(existing).Load((_, _) => { });
                    initial = BlockChain.Restore(saved.Chain, saved.Difficulty, saved.AdjustmentInterval, saved.TargetBlockTime);
                }
                else initial = new BlockChain(2);
                new BlockchainStorage(seed).Save(initial);
            }
            string directory = Path.Combine(root, port.ToString());
            Directory.CreateDirectory(directory);
            string ledger = Path.Combine(directory, "ledger.json");
            if (!File.Exists(ledger))
            {
                string temporary = ledger + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(seed, temporary);
                    File.Move(temporary, ledger);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return ledger;
        }
        finally { guard.ReleaseMutex(); }
    }
}
