using System.Text;
using FintechBlockchain;

Console.OutputEncoding = Encoding.UTF8;
try
{
    int? port = null;
    int? peerPort = null;
    string? peerAddress = null;
    string storagePath;
    string walletDirectory;
    if (args.Length == 0)
    {
        port = ReadPort("Enter port: ");
        (peerAddress, int enteredPort) = ReadPeer();
        peerPort = enteredPort;
        storagePath = NodeStorage.Prepare(port.Value);
        walletDirectory = Path.Combine(Path.GetDirectoryName(storagePath)!, "wallets");
    }
    else
    {
        storagePath = args[0];
        walletDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storagePath))!, "wallets");
    }
    var display = new BlockChainDisplayService();
    var session = new NodeSession(new BlockchainStorage(storagePath), new P2pService(), display.DisplayMiningProgress);
    using var menu = new BlockchainMenu(session, new WalletService(walletDirectory), display);
    if (port is not null) menu.StartNetwork(port.Value, peerPort!.Value, peerAddress);
    menu.Run();
}
catch (System.Net.Sockets.SocketException exception)
{
    Console.Error.WriteLine($"Cannot start node: {exception.SocketErrorCode}");
    Environment.ExitCode = 1;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
    or InvalidDataException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException
    or System.Security.Cryptography.CryptographicException)
{
    Console.Error.WriteLine($"Cannot open blockchain: {exception.Message}");
    Environment.ExitCode = 1;
}

static int ReadPort(string prompt)
{
    while (true)
    {
        Console.Write(prompt);
        string input = Console.ReadLine() ?? throw new EndOfStreamException();
        if (int.TryParse(input, out int port) && port is >= 1 and <= 65535) return port;
        Console.WriteLine("Enter a port from 1 to 65535");
    }
}

static (string Address, int Port) ReadPeer()
{
    while (true)
    {
        string input = PasswordInput.Read("Other node port or IPv4:port (hidden): ").Trim();
        string[] parts = input.Split(':');
        if (parts.Length is 1 or 2 && int.TryParse(parts[^1], out int port) && port is >= 1 and <= 65535)
        {
            string address = parts.Length == 1 ? LocalPeerAddress.Get() : parts[0];
            if (System.Net.IPAddress.TryParse(address, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                return (address, port);
        }
        Console.WriteLine("Enter a port or IPv4:port");
    }
}
