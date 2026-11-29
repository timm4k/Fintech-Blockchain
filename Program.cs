using System.Text;
using FintechBlockchain;

Console.OutputEncoding = Encoding.UTF8;
try
{
    int? port = null;
    int? peerPort = null;
    string storagePath;
    string walletDirectory;
    if (args.Length == 0)
    {
        port = ReadPort("Enter port: ");
        do
        {
            peerPort = ReadPort("Other node port: ");
            if (peerPort == port) Console.WriteLine("Choose a different port for the other node");
        } while (peerPort == port);
        storagePath = NodeStorage.Prepare(port.Value);
        walletDirectory = Path.Combine(Path.GetDirectoryName(storagePath)!, "wallets");
    }
    else
    {
        storagePath = args[0];
        walletDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storagePath))!, "wallets");
    }
    using var menu = new BlockchainMenu(new BlockchainStorage(storagePath), new WalletService(walletDirectory));
    if (port is not null) menu.StartNetwork(port.Value, peerPort!.Value);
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
