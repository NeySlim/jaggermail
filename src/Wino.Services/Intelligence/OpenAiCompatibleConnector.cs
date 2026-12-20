#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Services.Intelligence;

/// <summary>A server on this computer or the network that speaks Chat Completions (Ollama, LM Studio, llama.cpp, vLLM, OpenRouter).</summary>
public sealed partial class OpenAiCompatibleConnector : IAiProviderConnector, IDisposable
{
    private const string ChatCompletionsPath = "/chat/completions";

    private readonly HttpClient _http = AiHttp.CreateClient();

    public AiProviderKind Kind => AiProviderKind.OpenAiCompatible;

    // Many local servers run with a small context (2048 to 8192 tokens). A summary that does not fit is split again in
    // halves when the server says so; a rewrite draft is HTML, so its limit counts the markup the model writes back too.
    public AiTextBudget Budget { get; } = new(8_000, 3_000, 40, 12_000, 4_096);

    public IChatClient CreateChatClient(AiProviderConnection connection)
        => new OpenAiCompatibleChatClient(_http, NormalizeEndpoint(connection.Endpoint), connection.Model, connection.ApiKey);

    public ChatOptions CreateOptions(AiProviderConnection connection, AiTextEffort effort, int maxOutputTokens)
        => new() { MaxOutputTokens = maxOutputTokens };

    public Task<IReadOnlyList<string>> ListModelsAsync(AiProviderConnection connection, CancellationToken cancellationToken)
        => new OpenAiCompatibleChatClient(_http, NormalizeEndpoint(connection.Endpoint), connection.Model, connection.ApiKey).ListModelsAsync(cancellationToken);

    public AiProviderFailure Classify(Exception exception) => exception switch
    {
        OpenAiCompatibleStatusException { StatusCode: System.Net.HttpStatusCode.NotFound, IsModelList: true } => new(AiProviderError.Unreachable, false),
        OpenAiCompatibleStatusException { StatusCode: System.Net.HttpStatusCode.BadRequest, MentionsContext: true } => new(AiProviderError.TooLong, false),
        OpenAiCompatibleStatusException status => AiProviderFailure.FromStatus((int)status.StatusCode),
        HttpRequestException request => AiProviderFailure.FromRequest(request),
        JsonException or InvalidDataException => new(AiProviderError.InvalidResponse, false),
        _ => new(AiProviderError.Failed, false),
    };

    /// <summary>
    /// The base address ending in "/": accepts an address typed without "/v1", with a trailing slash or with
    /// "/chat/completions". A preset's documented base (Gemini, DeepSeek) is kept as written.
    /// </summary>
    public static Uri NormalizeEndpoint(string endpoint)
    {
        var text = endpoint.Trim().TrimEnd('/');
        if (text.EndsWith(ChatCompletionsPath, StringComparison.OrdinalIgnoreCase))
            text = text[..^ChatCompletionsPath.Length];

        var uri = new Uri(text, UriKind.Absolute);
        if (!VersionedPath().IsMatch(uri.AbsolutePath) && !AiProviderPresets.IsDocumentedBase(uri))
            text += "/v1";

        return new Uri(text + "/", UriKind.Absolute);
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"/v\d+[a-z0-9]*/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionedPath();
}
