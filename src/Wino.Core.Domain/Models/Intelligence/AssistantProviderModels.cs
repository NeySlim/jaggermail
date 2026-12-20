#nullable enable
using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Intelligence;

/// <summary>Where the written assistant stands.</summary>
public enum AssistantProviderStatus
{
    /// <summary>No provider is chosen for the assistant (the default). Nothing is sent.</summary>
    Off,

    /// <summary>The provider chosen for the assistant was removed. Nothing is sent and nothing else is used instead.</summary>
    ProviderMissing,

    /// <summary>The provider chosen for the assistant lacks a model, an address, a key or, for ChatGPT, a ready account.</summary>
    ProviderIncomplete,

    /// <summary>The provider is complete, but the user has not agreed to what the assistant sends to it.</summary>
    AgreementRequired,

    /// <summary>The assistant can be used: each request the user sends goes to this provider, once.</summary>
    Ready,
}

/// <summary>
/// Everything the screens show about the assistant's provider. Holds no key and no request. <paramref name="StatusText"/>
/// is the plain-language sentence for the current status, in the app's language.
/// </summary>
public sealed record AssistantProviderState(
    AssistantProviderStatus Status,
    Guid? ProviderId,
    string ProviderName,
    string ProviderAddress,
    AiProviderKind? ProviderKind,
    DateTimeOffset? AgreedUtc,
    string StatusText)
{
    /// <summary>Requests can be sent: a complete provider is chosen and agreed to.</summary>
    public bool IsReady => Status == AssistantProviderStatus.Ready;

    public bool NeedsAgreement => Status == AssistantProviderStatus.AgreementRequired;
}

/// <summary>The agreement the user reads before the assistant sends anything to a provider.</summary>
/// <param name="Text">The whole text, in the app's language: who receives each request (provider and address), exactly what one request carries, that nothing is sent without the user sending it, and how to stop.</param>
public sealed record AssistantAgreementText(
    Guid ProviderId,
    string ProviderName,
    string ProviderAddress,
    string Title,
    string Text,
    string AgreeButtonText);

/// <summary>Why an assistant request ended without a reading. The provider's own failures keep their <see cref="Exceptions.AiProviderException"/>.</summary>
public enum AssistantFailure
{
    /// <summary>No complete, agreed provider is chosen for the assistant: nothing was sent.</summary>
    NotConfigured,

    /// <summary>The provider failed (key refused, signed out, usage limit, unreachable...): see the inner <see cref="Exceptions.AiProviderException"/>.</summary>
    Provider,

    /// <summary>The provider answered, but nothing in the answer could be read as commands. Nothing was changed.</summary>
    AnswerUnreadable,

    /// <summary>The typed request is longer than the assistant sends: nothing was sent.</summary>
    RequestTooLong,
}
