using System.Security.Cryptography;
using static FintechBlockchain.ConsoleInput;

namespace FintechBlockchain;

public sealed class BlockchainMenu : IDisposable
{
    private readonly NodeSession session;
    private readonly WalletConsole walletActions;
    private readonly MenuLayout layout;
    private BlockChain chain => session.Chain;
    private string? section;

    public BlockchainMenu(NodeSession session, IWalletStore wallets, BlockChainDisplayService display)
    {
        this.session = session;
        session.Notice += DisplayNotice;
        walletActions = new WalletConsole(session, wallets, display);
        var checks = new ChecksConsole(session, wallets, display);
        var network = new NetworkConsole(session, wallets, ReadMenuOption);
        layout = new MenuLayout(walletActions, checks, network, display, chain, wallets);
    }

    private static void DisplayNotice(string label, string message, bool highlight) =>
        ConsoleStyle.Detail(label, message, highlight ? ConsoleTone.Highlight : ConsoleTone.Information);

    public void StartNetwork(int port, int peerPort, string? peerAddress = null)
    {
        session.Network.Start(port);
        session.Network.AddPeer(peerAddress ?? LocalPeerAddress.Get(), peerPort);
        ConsoleStyle.Detail("Listening", $"Port {port}");
        ConsoleStyle.Detail("Peer", $"Port {peerPort}");
    }

    public void Dispose()
    {
        session.Notice -= DisplayNotice;
        session.Dispose();
    }

    public void Run()
    {
        while (true)
        {
            session.ReportMempoolRemovals();
            MenuCommand? option = null;
            try
            {
                option = ReadMenuAction();
                session.Tick();
                session.ReportMempoolRemovals();
                session.SaveChanges();
                if (option is null) return;
                if (option.Heading is not null) PrintSection(option.Heading);
                option.Execute();
            }
            catch (EndOfStreamException)
            {
                return;
            }
            catch (AuthenticationTagMismatchException)
            {
                Console.WriteLine("Cannot decrypt wallet: password does not match or encrypted data has changed");
            }
            catch (System.Net.Sockets.SocketException exception)
            {
                ConsoleStyle.Detail("Network", $"Socket error: {exception.SocketErrorCode}", ConsoleTone.Highlight);
            }
            catch (CryptographicException exception)
            {
                Console.WriteLine($"Wallet cryptography error: {exception.Message}");
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or InvalidDataException or System.Text.Json.JsonException)
            {
                ConsoleStyle.WriteLine($"Cannot complete operation: {exception.Message}", ConsoleTone.Highlight);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Storage error: {exception.Message}");
                if (session.HasUnsavedChanges)
                    Console.WriteLine("Current data remains in memory, saving will retry with the next action");
                if (option is null) throw;
            }
            finally
            {
                session.ReportMempoolRemovals();
            }
        }
    }

    private MenuCommand? ReadMenuAction()
    {
        ConsoleStyle.Heading(section is null ? "BLOCKCHAIN" : layout.Sections[section].Title);
        ConsoleStyle.Detail("State", $"Blocks: {chain.Chain.Count} | Mempool: {chain.Mempool.Count} | Reward: {chain.GetCurrentReward():0.########} BTC");
        ConsoleStyle.Detail("Chainwork", chain.Chainwork.ToString());
        if (walletActions.ActiveWallet is not null) ConsoleStyle.Detail("Active", DisplayText.Shorten(walletActions.ActiveWallet));
        if (section is null)
        {
            Console.WriteLine("1 - Wallet\n2 - Transactions\n3 - Mining\n4 - Blockchain validation\n5 - Security & Audit\n6 - P2P Network\n0 - Exit");
            Console.Write("Section: ");
            string? choice = ReadMenuOption();
            if (choice is null or "0") return null;
            if (choice == "6") return layout.Network;
            if (!layout.Sections.ContainsKey(choice)) throw new ArgumentException("Choose a section from 1 to 6");
            section = choice;
            return MenuCommand.Navigation;
        }
        var actions = layout.Sections[section].Items;
        for (int index = 0; index < actions.Length; index++) Console.WriteLine($"{index + 1} - {actions[index].Label}");
        Console.WriteLine("0 - Back");
        Console.Write("Option: ");
        string? input = ReadMenuOption();
        if (input is null) return null;
        if (input == "0") { section = null; return MenuCommand.Navigation; }
        if (!int.TryParse(input, out int selected) || selected < 1 || selected > actions.Length)
            throw new ArgumentException("Choose a listed option");
        return actions[selected - 1];
    }

    private string? ReadMenuOption()
    {
        Task<string?> input = Task.Run(Console.ReadLine);
        DateTime retryAfter = DateTime.MinValue;
        while (!input.Wait(100))
        {
            if (DateTime.UtcNow < retryAfter) continue;
            try
            {
                if (session.HasUnsavedChanges) session.SaveChanges();
                session.Tick();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ConsoleStyle.Detail("Storage", exception.Message, ConsoleTone.Highlight);
                retryAfter = DateTime.UtcNow.AddSeconds(2);
            }
        }
        return input.GetAwaiter().GetResult()?.Trim();
    }
}
