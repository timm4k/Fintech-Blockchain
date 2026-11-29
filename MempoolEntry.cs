namespace FintechBlockchain;

public sealed record MempoolEntry(Transaction Transaction, DateTimeOffset ReceivedAt);
