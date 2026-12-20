#nullable enable
using System;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Exceptions;

/// <summary>
/// One assistant request ended without a reading. The message never contains the request, a name or the answer;
/// <see cref="Models.Ai.AssistantFailureText.Describe"/> gives the sentence to show. Nothing was resent.
/// </summary>
public sealed class AssistantRequestException(AssistantFailure failure, string providerName = "", AiProviderException? provider = null)
    : Exception($"Assistant request failed: {failure}.", provider)
{
    public AssistantFailure Failure { get; } = failure;

    /// <summary>The provider's name as the user named it, for the sentence on screen.</summary>
    public string ProviderName { get; } = providerName;

    /// <summary>The provider's own failure when <see cref="Failure"/> is <see cref="AssistantFailure.Provider"/>.</summary>
    public AiProviderException? Provider { get; } = provider;
}
