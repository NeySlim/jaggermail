#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace Wino.Services.Intelligence;

/// <summary>
/// The Claude Messages API, streamed. Only model, max_tokens, system, messages, stream and output_config.effort are
/// sent: no sampling parameter, no thinking parameter, no fallback model. The conversation must end with a user
/// message, since claude-opus-5-5 refuses an assistant prefill.
/// </summary>
public sealed class ClaudeChatClient(HttpClient http, Uri baseAddress, string model, string apiKey) : IChatClient
{
    public const string ApiVersion = "2026-10-21";

    private const long MaxModelListBytes = 16 * 1_024 * 1_024;
    private const int MaxModelListPages = 10;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken).ConfigureAwait(false);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (options?.MaxOutputTokens is not { } maxTokens)
            throw new ArgumentException("Claude needs MaxOutputTokens.", nameof(options));

        var body = CreateRequestBody(messages, options.ModelId ?? model, maxTokens, options.Reasoning?.Effort);

        using var request = CreateRequest(HttpMethod.Post, "v1/messages", "text/event-stream");
        request.Content = AiHttp.CreateJsonContent(body, ClaudeJsonContext.Default.ClaudeMessageRequest);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        if (response.Content.Headers.ContentType?.MediaType is not "text/event-stream")
            throw new InvalidDataException("Claude did not answer with a stream.");

        await using var stream = await AiHttp.ReadBodyAsync(response, AiHttp.MaxStreamBytes(maxTokens), cancellationToken).ConfigureAwait(false);
        await foreach (var item in AiHttp.ReadEventsAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            var streamEvent = JsonSerializer.Deserialize(item.Data, ClaudeJsonContext.Default.ClaudeStreamEvent)
                              ?? throw new InvalidDataException("Claude sent an empty event.");

            switch (streamEvent.Type)
            {
                case "content_block_start" when streamEvent.ContentBlock is { Type: "text", Text.Length: > 0 }:
                    yield return CreateUpdate(streamEvent.ContentBlock.Text, null);
                    break;
                case "content_block_delta" when streamEvent.Delta is { Type: "text_delta", Text.Length: > 0 }:
                    yield return CreateUpdate(streamEvent.Delta.Text, null);
                    break;
                case "message_delta" when streamEvent.Delta?.StopReason is { Length: > 0 } stopReason:
                    yield return CreateUpdate(null, stopReason);
                    break;
                case "message_stop":
                    yield break;
                case "error":
                    throw new ClaudeApiException(null, streamEvent.Error?.Type, streamEvent.Error?.Details?.ErrorCode);
            }
        }

        // The server may close the connection in the middle of an answer without any error event.
        throw new HttpRequestException(HttpRequestError.ResponseEnded, "Claude's stream ended before message_stop.");
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        string? afterId = null;
        for (var page = 0; page < MaxModelListPages; page++)
        {
            var path = afterId is null ? "v1/models?limit=1000" : "v1/models?limit=1000&after_id=" + Uri.EscapeDataString(afterId);
            using var request = CreateRequest(HttpMethod.Get, path, "application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
            await using var stream = await AiHttp.ReadBodyAsync(response, MaxModelListBytes, cancellationToken).ConfigureAwait(false);
            var list = await JsonSerializer.DeserializeAsync(stream, ClaudeJsonContext.Default.ClaudeModelList, cancellationToken).ConfigureAwait(false);
            if (list?.Data is not { } models)
                throw new InvalidDataException("The model list has no data.");

            ids.AddRange(models.Select(static item => item.Id).OfType<string>().Where(static id => id.Length > 0));
            if (list.HasMore != true || string.IsNullOrEmpty(list.LastId))
                break;
            afterId = list.LastId;
        }

        return ids.Distinct(StringComparer.Ordinal).ToList();
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private static ClaudeMessageRequest CreateRequestBody(IEnumerable<ChatMessage> messages, string modelId, int maxTokens, ReasoningEffort? effort)
    {
        var system = new List<string>();
        var turns = new List<ClaudeMessage>();
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.System)
                system.Add(message.Text);
            else if (message.Role == ChatRole.User || message.Role == ChatRole.Assistant)
                turns.Add(new ClaudeMessage(message.Role.Value, message.Text));
            else
                throw new NotSupportedException($"Claude does not take a {message.Role} message here.");
        }

        if (turns.Count == 0 || turns[^1].Role != ChatRole.User.Value)
            throw new ArgumentException("The conversation must end with a user message.", nameof(messages));

        return new ClaudeMessageRequest(
            modelId,
            maxTokens,
            system.Count == 0 ? null : string.Join("\n\n", system),
            turns,
            true,
            effort is { } level ? new ClaudeOutputConfig(ToEffort(level)) : null);
    }

    // claude-opus-5-5 always thinks: effort is the only depth control, and turning thinking off is refused.
    private static string ToEffort(ReasoningEffort effort) => effort switch
    {
        ReasoningEffort.Low => "low",
        ReasoningEffort.Medium => "medium",
        ReasoningEffort.High => "high",
        ReasoningEffort.ExtraHigh => "xhigh",
        _ => throw new NotSupportedException($"Claude has no effort {effort}."),
    };

    // Only the key the user typed is sent; nothing reads ANTHROPIC_API_KEY or another credential of this computer.
    private HttpRequestMessage CreateRequest(HttpMethod method, string path, string accept)
    {
        var request = new HttpRequestMessage(method, new Uri(baseAddress, path));
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", ApiVersion);
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        ClaudeError? error = null;
        try
        {
            var body = await AiHttp.ReadErrorBodyAsync(response, cancellationToken).ConfigureAwait(false);
            error = JsonSerializer.Deserialize(body.Span, ClaudeJsonContext.Default.ClaudeErrorResponse)?.Error;
        }
        catch (JsonException)
        {
        }

        throw new ClaudeApiException((int)response.StatusCode, error?.Type, error?.Details?.ErrorCode);
    }

    private ChatResponseUpdate CreateUpdate(string? text, string? stopReason) => new(ChatRole.Assistant, text ?? string.Empty)
    {
        ModelId = model,
        FinishReason = stopReason switch
        {
            null => null,
            "end_turn" or "stop_sequence" => ChatFinishReason.Stop,
            "max_tokens" or "model_context_window_exceeded" => ChatFinishReason.Length,
            "refusal" => ChatFinishReason.ContentFilter,
            "tool_use" => ChatFinishReason.ToolCalls,
            _ => new ChatFinishReason(stopReason),
        },
    };
}

/// <summary>
/// An error status, or an error event inside the stream (<see cref="StatusCode"/> null). Carries the error type and
/// code only, never the message, which may quote the request.
/// </summary>
public sealed class ClaudeApiException(int? statusCode, string? errorType, string? errorCode)
    : Exception(statusCode is { } status ? $"Claude answered {status} ({errorType})." : $"Claude reported {errorType} in the stream.")
{
    public int? StatusCode { get; } = statusCode;
    public string? ErrorType { get; } = errorType;
    public string? ErrorCode { get; } = errorCode;
}

internal sealed record ClaudeMessageRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("max_tokens")] int MaxTokens,
    [property: JsonPropertyName("system"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? System,
    [property: JsonPropertyName("messages")] IReadOnlyList<ClaudeMessage> Messages,
    [property: JsonPropertyName("stream")] bool Stream,
    [property: JsonPropertyName("output_config"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ClaudeOutputConfig? OutputConfig);

internal sealed record ClaudeMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

internal sealed record ClaudeOutputConfig([property: JsonPropertyName("effort")] string Effort);

internal sealed class ClaudeStreamEvent
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("content_block")] public ClaudeStreamPart? ContentBlock { get; set; }
    [JsonPropertyName("delta")] public ClaudeStreamPart? Delta { get; set; }
    [JsonPropertyName("error")] public ClaudeError? Error { get; set; }
}

internal sealed class ClaudeStreamPart
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("stop_reason")] public string? StopReason { get; set; }
}

internal sealed class ClaudeErrorResponse
{
    [JsonPropertyName("error")] public ClaudeError? Error { get; set; }
}

internal sealed class ClaudeError
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("details")] public ClaudeErrorDetails? Details { get; set; }
}

internal sealed class ClaudeErrorDetails
{
    [JsonPropertyName("error_code")] public string? ErrorCode { get; set; }
}

internal sealed class ClaudeModelList
{
    [JsonPropertyName("data")] public List<ClaudeModel>? Data { get; set; }
    [JsonPropertyName("has_more")] public bool? HasMore { get; set; }
    [JsonPropertyName("last_id")] public string? LastId { get; set; }
}

internal sealed class ClaudeModel
{
    [JsonPropertyName("id")] public string? Id { get; set; }
}

[JsonSerializable(typeof(ClaudeMessageRequest))]
[JsonSerializable(typeof(ClaudeStreamEvent))]
[JsonSerializable(typeof(ClaudeErrorResponse))]
[JsonSerializable(typeof(ClaudeModelList))]
internal sealed partial class ClaudeJsonContext : JsonSerializerContext;
