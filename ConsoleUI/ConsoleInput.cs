namespace FintechBlockchain;

internal static class ConsoleInput
{
    public static string ReadRequired(string prompt)
    {
        while (true)
        {
            Console.Write(prompt);
            string input = Console.ReadLine()?.Trim() ?? throw new EndOfStreamException();
            if (input.Length > 0) return input;
            Console.WriteLine("Value cannot be empty");
        }
    }

    public static string SelectWalletAddress(IReadOnlyList<WalletInfo> list, string prompt,
        bool allowExternal = false)
    {
        string input = ReadRequired(prompt);
        WalletInfo? named = list.FirstOrDefault(wallet =>
            string.Equals(wallet.Name, input, StringComparison.OrdinalIgnoreCase));
        if (named is not null) return named.Address;
        if (int.TryParse(input, out int number) && number >= 1 && number <= list.Count)
            return list[number - 1].Address;
        string address = input.ToLowerInvariant();
        if (WalletCryptography.IsValidAddress(address)
            && (allowExternal || list.Any(wallet => wallet.Address == address))) return address;
        throw new ArgumentException("Wallet not found, use a listed name or number, or a full address");
    }

    public static void PrintSection(string title)
    {
        ConsoleStyle.Heading(title);
        Console.WriteLine();
    }
}
