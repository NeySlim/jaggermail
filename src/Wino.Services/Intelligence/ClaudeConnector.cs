#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Services.Intelligence;

/// <summary>Claude through <see cref="ClaudeChatClient"/>, always at the default address with the key the user typed.</summary>
public sealed class ClaudeConnector : IAiProviderConnector, IDisposable
{
    private static readonly Uri BaseAddress = new(AiProviderDefaults.For(AiProviderKind.Claude).Endpoint.TrimEnd('/') + "/");

    private readonly HttpClient _http = AiHttp.CreateClient();

    public AiProviderKind Kind => AiProviderKind.Claude;

    public AiTextBudget Budget { get; } = new(150_000, 12_000, 120, 100_000, 64_000);

    public IChatClient CreateChatClient(AiProviderConnection connection) => CreateClient(connection);

    // claude-opus-5-5 always thinks, and its thinking counts against max_tokens: a limit sized for the answer alone would
    // end some answers on max_tokens before they start. Only the tokens produced are billed; AiTextClient still bounds
    // the answer text by the operation's own limit.
    public ChatOptions CreateOptions(AiProviderConnection connection, AiTextEffort effort, int maxOutputTokens) => new()
    {
        MaxOutputTokens = Math.Max(maxOutputTokens, Budget.MaxOutputTokens),
        Reasoning = new ReasoningOptions { Effort = effort == AiTextEffort.Low ? ReasoningEffort.Low : ReasoningEffort.Medium },
    };

    public Task<IReadOnlyList<string>> ListModelsAsync(AiProviderConnection connection, CancellationToken cancellationToken)
        => CreateClient(connection).ListModelsAsync(cancellationToken);

    public AiProviderFailure Classify(Exception exception) => exception switch
    {
        ClaudeApiException { ErrorType: "billing_error" } or ClaudeApiException { ErrorCode: "enforced_spend_limit_reached" } => new(AiProviderError.OutOfCredit, false),
        ClaudeApiException { StatusCode: null } stream => new(AiProviderError.Failed, stream.ErrorType is "overloaded_error" or "api_error"),
        ClaudeApiException { StatusCode: { } status } => AiProviderFailure.FromStatus(status),
        HttpRequestException request => AiProviderFailure.FromRequest(request),
        JsonException or InvalidDataException => new(AiProviderError.InvalidResponse, false),
        _ => new(AiProviderError.Failed, false),
    };

    public void Dispose() => _http.Dispose();

    private ClaudeChatClient CreateClient(AiProviderConnection connection)
    {
        if (string.IsNullOrWhiteSpace(connection.ApiKey))
            throw new AiProviderException(AiProviderError.Unauthorized, connection.Endpoint, connection.Model);

        return new ClaudeChatClient(_http, BaseAddress, connection.Model, connection.ApiKey);
    }
}
