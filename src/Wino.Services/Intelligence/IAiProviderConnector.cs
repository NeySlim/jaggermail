#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Wino.Core.Domain.Enums;

namespace Wino.Services.Intelligence;

/// <summary>
/// Everything that differs between provider kinds: the chat client, the request options, the model list and how
/// failures read. A new kind is one more implementation registered in <c>ServicesContainerSetup</c>.
/// </summary>
public interface IAiProviderConnector
{
    AiProviderKind Kind { get; }

    AiTextBudget Budget { get; }

    /// <summary>A client for one operation; the caller disposes it.</summary>
    IChatClient CreateChatClient(AiProviderConnection connection);

    ChatOptions CreateOptions(AiProviderConnection connection, AiTextEffort effort, int maxOutputTokens);

    Task<IReadOnlyList<string>> ListModelsAsync(AiProviderConnection connection, CancellationToken cancellationToken);

    AiProviderFailure Classify(Exception exception);
}

public enum AiTextEffort
{
    Low,
    Medium,
}

/// <summary>How a failed request reads to the user, and whether one retry may help.</summary>
public readonly record struct AiProviderFailure(AiProviderError Error, bool IsTransient, AiProviderErrorDetail Detail = AiProviderErrorDetail.None)
{
    // Redirects are never followed: a POST resent elsewhere would carry the mail text to a host the user never entered.
    public static AiProviderFailure FromStatus(int status) => status switch
    {
        >= 300 and < 400 => new(AiProviderError.Unreachable, false, AiProviderErrorDetail.Redirected),
        401 or 403 => new(AiProviderError.Unauthorized, false),
        402 => new(AiProviderError.OutOfCredit, false),
        404 => new(AiProviderError.ModelNotFound, false),
        408 => new(AiProviderError.Failed, true),
        413 => new(AiProviderError.TooLong, false),
        429 => new(AiProviderError.RateLimited, false),
        >= 500 => new(AiProviderError.Failed, true),
        _ => new(AiProviderError.Failed, false),
    };

    /// <summary>No answer at all. Only a connection the server dropped is worth one more try.</summary>
    public static AiProviderFailure FromRequest(HttpRequestException exception)
        => new(AiProviderError.Unreachable, exception.HttpRequestError == HttpRequestError.ResponseEnded);
}

/// <summary>How much mail text, in characters, one request may carry, so long content is split instead of cut.</summary>
public sealed record AiTextBudget(int SummaryCharacters, int TranslationCharacters, int TranslationSegments, int RewriteCharacters, int MaxOutputTokens);
