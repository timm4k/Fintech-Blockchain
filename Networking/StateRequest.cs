namespace FintechBlockchain;

public sealed record StateRequest(string GenesisHash, string TipHash, int ListenPort);
