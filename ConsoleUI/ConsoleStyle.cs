namespace FintechBlockchain;

public static class ConsoleStyle
{
    public static void WriteLine(string text, ConsoleColor color = ConsoleColor.Gray)
    {
        if (Console.IsOutputRedirected) { Console.WriteLine(text); return; }
        ConsoleColor previous = Console.ForegroundColor;
        try { Console.ForegroundColor = color; Console.WriteLine(text); }
        finally { Console.ForegroundColor = previous; }
    }

    public static void Heading(string text)
    {
        Console.WriteLine();
        WriteLine(new string('=', 72), ConsoleColor.DarkMagenta);
        WriteLine($"  {text}", ConsoleColor.Magenta);
        WriteLine(new string('-', 72), ConsoleColor.DarkMagenta);
    }

    public static void Detail(string label, string value, ConsoleColor color = ConsoleColor.Blue)
    {
        string prefix = $"  {label,-12}";
        int width = 72;
        if (!Console.IsOutputRedirected)
            width = Math.Clamp(Console.WindowWidth - 1, 40, 100);
        int available = Math.Max(20, width - prefix.Length);
        string remaining = value;
        while (remaining.Length > available)
        {
            int split = remaining.LastIndexOf(' ', available - 1, available);
            if (split <= 0) split = available;
            WriteLine(prefix + remaining[..split], color);
            remaining = remaining[split..].TrimStart();
            prefix = new string(' ', prefix.Length);
        }
        WriteLine(prefix + remaining, color);
    }
}
