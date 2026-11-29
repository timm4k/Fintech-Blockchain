namespace FintechBlockchain;

public enum ConsoleTone
{
    Normal,
    Heading,
    Border,
    Information,
    Highlight
}

public static class ConsoleStyle
{
    private static ConsoleColor GetColor(ConsoleTone tone) => tone switch
    {
        ConsoleTone.Heading => ConsoleColor.Magenta,
        ConsoleTone.Border => ConsoleColor.DarkMagenta,
        ConsoleTone.Information => ConsoleColor.Blue,
        ConsoleTone.Highlight => ConsoleColor.Yellow,
        _ => ConsoleColor.Gray
    };

    public static void WriteLine(string text, ConsoleTone tone = ConsoleTone.Normal)
    {
        if (Console.IsOutputRedirected) { Console.WriteLine(text); return; }
        ConsoleColor previous = Console.ForegroundColor;
        try { Console.ForegroundColor = GetColor(tone); Console.WriteLine(text); }
        finally { Console.ForegroundColor = previous; }
    }

    public static void Heading(string text)
    {
        Console.WriteLine();
        WriteLine(new string('=', 72), ConsoleTone.Border);
        WriteLine($"  {text}", ConsoleTone.Heading);
        WriteLine(new string('-', 72), ConsoleTone.Border);
    }

    public static void Detail(string label, string value, ConsoleTone tone = ConsoleTone.Information, bool wrap = true)
    {
        string prefix = $"  {label,-12}";
        if (!wrap) { WriteLine(prefix + value, tone); return; }
        int width = 72;
        if (!Console.IsOutputRedirected)
            width = Math.Clamp(Console.WindowWidth - 1, 40, 100);
        int available = Math.Max(20, width - prefix.Length);
        string remaining = value;
        while (remaining.Length > available)
        {
            int split = remaining.LastIndexOf(' ', available - 1, available);
            if (split <= 0) split = available;
            WriteLine(prefix + remaining[..split], tone);
            remaining = remaining[split..].TrimStart();
            prefix = new string(' ', prefix.Length);
        }
        WriteLine(prefix + remaining, tone);
    }
}
