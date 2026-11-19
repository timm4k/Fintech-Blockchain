namespace FintechBlockchain;

public static class DisplayText
{
    public static string Shorten(string value)
    {
        return value.Length <= 10 ? value : $"{value[..5]}...{value[^5..]}";
    }
}
