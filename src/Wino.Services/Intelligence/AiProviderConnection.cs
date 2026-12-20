#nullable enable
using Wino.Core.Domain.Enums;

namespace Wino.Services.Intelligence;

/// <summary>What one request to a provider needs. A class, not a record, so the key never appears in a generated ToString.</summary>
public sealed class AiProviderConnection(AiProviderKind kind, string endpoint, string model, string? apiKey)
{
    public AiProviderKind Kind { get; } = kind;
    public string Endpoint { get; } = endpoint;
    public string Model { get; } = model;
    public string? ApiKey { get; } = apiKey;
}
