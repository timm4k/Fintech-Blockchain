namespace FintechBlockchain;

public sealed record ChainRequest(string GenesisHash, string TipHash, bool Bootstrap = false);
