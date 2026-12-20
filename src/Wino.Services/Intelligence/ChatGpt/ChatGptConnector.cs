#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Wino.Core.Domain.Enums;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>
/// ChatGPT with the user's plan, through <see cref="ChatGptChatClient"/> and the account of
/// <see cref="ChatGptAccountService"/>. The connection carries no key: every request takes the account's current
/// access token. A plan error is never answered with another provider or model.
/// </summary>
public sealed class ChatGptConnector(ChatGptAccountService account) : IAiProviderConnector
{
    public AiProviderKind Kind => AiProviderKind.ChatGpt;

    public AiTextBudget Budget { get; } = new(120_000, 12_000, 120, 100_000, 32_000);

    public IChatClient CreateChatClient(AiProviderConnection connection) => new ChatGptChatClient(account, connection.Model);

    // max_output_tokens is refused on the plan route, so the limit is never sent: it only bounds what is read.
    public ChatOptions CreateOptions(AiProviderConnection connection, AiTextEffort effort, int maxOutputTokens)
        => new() { MaxOutputTokens = maxOutputTokens };

    public async Task<IReadOnlyList<string>> ListModelsAsync(AiProviderConnection connection, CancellationToken cancellationToken)
        => (await new ChatGptChatClient(account, connection.Model).ListModelsAsync(cancellationToken).ConfigureAwait(false)).Select(static m => m.Id).ToList();

    public AiProviderFailure Classify(Exception exception) => ClassifyFailure(exception);

    internal static AiProviderFailure ClassifyFailure(Exception exception) => exception switch
    {
        ChatGptSignedOutException => new(AiProviderError.Unauthorized, false, AiProviderErrorDetail.ChatGptSignedOut),
        ChatGptApiException api => ClassifyApi(api),
        ChatGptAuthException { Failure: ChatGptAuthFailure.Unreachable } => new(AiProviderError.Unreachable, false),
        ChatGptAuthException => new(AiProviderError.Failed, false),
        HttpRequestException request => AiProviderFailure.FromRequest(request),
        JsonException or InvalidDataException => new(AiProviderError.InvalidResponse, false),
        _ => new(AiProviderError.Failed, false),
    };

    private static AiProviderFailure ClassifyApi(ChatGptApiException exception) => exception.Code switch
    {
        "subscription_sharing_usage_limit_exceeded" => new(AiProviderError.RateLimited, false, AiProviderErrorDetail.ChatGptUsageLimit),
        "subscription_sharing_usage_unavailable" or "subscription_sharing_user_unavailable"
            => new(AiProviderError.Failed, true, AiProviderErrorDetail.ChatGptPlanUnavailable),
        "subscription_sharing_user_not_eligible" or "chatpass_v2_scope_not_authorized" or "chatpass_v2_invalid_authorization_context"
            => new(AiProviderError.Failed, false, AiProviderErrorDetail.ChatGptPlanUnavailable),
        "subscription_sharing_unsupported_capability" => new(AiProviderError.Failed, false, AiProviderErrorDetail.ChatGptUnsupportedRequest),
        "subscription_sharing_invalid_user" => new(AiProviderError.Unauthorized, false, AiProviderErrorDetail.ChatGptSignedOut),
        "subscription_sharing_route_not_supported" => new(AiProviderError.Failed, false),
        "model_not_found" => new(AiProviderError.ModelNotFound, false),
        "context_length_exceeded" => new(AiProviderError.TooLong, false),
        "server_error" when exception.StatusCode is null => new(AiProviderError.Failed, true),
        _ => exception.StatusCode switch
        {
            401 => new(AiProviderError.Unauthorized, false, AiProviderErrorDetail.ChatGptSignedOut),
            403 => new(AiProviderError.Failed, false, AiProviderErrorDetail.ChatGptPlanUnavailable),
            503 => new(AiProviderError.Failed, true, AiProviderErrorDetail.ChatGptPlanUnavailable),
            { } status => AiProviderFailure.FromStatus(status),
            null => new(AiProviderError.Failed, false),
        },
    };
}
