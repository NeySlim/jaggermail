#nullable enable
using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Exceptions;

/// <summary>A request to an AI provider failed. The message never contains the key, the prompt or the answer.</summary>
public sealed class AiProviderException(AiProviderError error, string? endpoint = null, string? model = null, Exception? innerException = null)
    : Exception($"AI provider request failed: {error}.", innerException)
{
    public AiProviderError Error { get; } = error;

    /// <summary>The address the request went to, for messages such as an unreachable server.</summary>
    public string? Endpoint { get; } = endpoint;

    public string? Model { get; } = model;

    /// <summary>The kind of provider that failed, when known, so the text fits it (a fixed cloud address or a server of the user's).</summary>
    public AiProviderKind? Kind { get; init; }

    public AiProviderErrorDetail Detail { get; init; }

    /// <summary>The failure may pass if the same request is sent again later (a dropped connection, a 5xx or a 408); false for a refusal of this request (another 4xx).</summary>
    public bool IsTransient { get; init; }
}
