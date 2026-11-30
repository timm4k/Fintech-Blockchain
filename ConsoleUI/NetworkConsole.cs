using static FintechBlockchain.ConsoleInput;

namespace FintechBlockchain;

internal sealed class NetworkConsole(NodeSession session, IWalletStore wallets, Func<string?> readOption)
{
    private BlockChain chain => session.Chain;
    private string? ReadMenuOption() => readOption();

    public void Show()
    {
        ConsoleStyle.Heading("P2P NETWORK");
        ConsoleStyle.Detail("Listener", session.Network.Port is int activePort ? $"Port {activePort}" : "Stopped");
        ConsoleStyle.Detail("Neighbors", session.Network.Peers.Count.ToString());
        foreach (var peer in session.Network.Peers)
            ConsoleStyle.Detail("Peer", $"Port {peer.Port} | {session.Network.GetPeerStatus(peer)}");
        ConsoleStyle.Detail("Blocks", chain.Chain.Count.ToString());
        ConsoleStyle.Detail("Last index", chain.Chain[^1].Index.ToString());
        ConsoleStyle.Detail("Last hash", chain.Chain[^1].Hash, wrap: false);
        Console.WriteLine("1 - Start node");
        Console.WriteLine("2 - Add peer");
        Console.WriteLine("3 - Rebroadcast block by index");
        Console.WriteLine("4 - Show my wallet addresses and balances");
        Console.WriteLine("5 - Stop node");
        Console.WriteLine("6 - Sync chain, then mempool and peers");
        Console.WriteLine("0 - Back");
        Console.Write("Network option: ");
        switch (ReadMenuOption())
        {
            case "1":
                if (!int.TryParse(ReadRequired("Listen port: "), out int port)) throw new ArgumentException("Invalid port");
                session.Network.Start(port);
                ConsoleStyle.Detail("Listening", $"Port {session.Network.Port}");
                break;
            case "2":
                string address = PasswordInput.Read("Peer IP (hidden): ").Trim();
                if (!int.TryParse(ReadRequired("Peer port: "), out int peerPort)) throw new ArgumentException("Invalid port");
                session.Network.AddPeer(address, peerPort);
                break;
            case "3":
                if (!int.TryParse(ReadRequired("Block index to broadcast: "), out int index)) throw new ArgumentException("Invalid index");
                Block block = chain.FindBlockByIndex(index) ?? throw new ArgumentException("Block not found");
                session.Network.BroadcastBlock(block).GetAwaiter().GetResult();
                ConsoleStyle.Detail("Broadcast", $"Block {index}");
                break;
            case "4":
                foreach (WalletInfo wallet in wallets.ListWallets())
                {
                    ConsoleStyle.Detail("Wallet", wallet.Name);
                    ConsoleStyle.Detail("Address", wallet.Address, wrap: false);
                    ConsoleStyle.Detail("Balance", $"{chain.GetBalance(wallet.Address):0.########} BTC");
                }
                break;
            case "5":
                session.Network.Stop();
                ConsoleStyle.Detail("Listener", "Stopped; local history and peers retained");
                break;
            case "6":
                session.Network.SyncChain().GetAwaiter().GetResult();
                ConsoleStyle.Detail("Sync", "Peer requests completed; received candidates will be validated");
                break;
            case "0": break;
            default: throw new ArgumentException("Choose a listed network option");
        }
        session.Tick();
    }
}
