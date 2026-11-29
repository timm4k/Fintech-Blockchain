using System.Text.Json;

namespace FintechBlockchain;

public sealed record NetworkMessage(string Type, JsonElement Data);
