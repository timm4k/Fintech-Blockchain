namespace FintechBlockchain;

internal static class VerificationDisplay
{
    public static void DisplayVerification(TransactionVerificationResult result)
    {
        Console.WriteLine($"Transaction ID: {result.TransactionId}");
        ConsoleStyle.WriteLine($"Verification: {(result.IsValid ? "Valid" : "Invalid")}", ConsoleTone.Highlight);
        ConsoleStyle.Detail("Reason", result.Reason, ConsoleTone.Highlight);
    }
}
