#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace Wino.Services.Intelligence;

/// <summary>
/// Chat Completions as Ollama, LM Studio, llama.cpp, vLLM and OpenRouter serve it. Only model, messages, stream and
/// max_tokens are sent, which every such server accepts; api.openai.com gets max_completion_tokens instead, because
/// OpenAI's reference says max_tokens is deprecated and not compatible with its o-series models. Reasoning output is
/// passed on as reasoning content, never as text.
/// </summary>
public sealed class OpenAiCompatibleChatClient(HttpClient http, Uri baseAddress, string model, string? apiKey) : IChatClient
{
    private const long MaxModelListBytes = 16 * 1_024 * 1_024;

    private bool UsesMaxCompletionTokens => string.Equals(baseAddress.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken).ConfigureAwait(false);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var body = new ChatCompletionRequest(
            options?.ModelId ?? model,
            [.. messages.Select(static message => new ChatCompletionMessage(message.Role.Value, message.Text))],
            true,
            UsesMaxCompletionTokens ? null : options?.MaxOutputTokens,
            UsesMaxCompletionTokens ? options?.MaxOutputTokens : null);

        using var request = CreateRequest(HttpMethod.Post, "chat/completions");
        request.Content = AiHttp.CreateJsonContent(body, OpenAiCompatibleJsonContext.Default.ChatCompletionRequest);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, false, cancellationToken).ConfigureAwait(false);

        await using var stream = await AiHttp.ReadBodyAsync(response, AiHttp.MaxStreamBytes(options?.MaxOutputTokens), cancellationToken).ConfigureAwait(false);

        // A server that ignores "stream" answers with one JSON completion.
        if (response.Content.Headers.ContentType?.MediaType is "application/json")
        {
            var completion = await JsonSerializer.DeserializeAsync(stream, OpenAiCompatibleJsonContext.Default.ChatCompletionResponse, cancellationToken).ConfigureAwait(false);
            ThrowIfError(completion?.Error);
            var choice = completion?.Choices?.FirstOrDefault() ?? throw new InvalidDataException("The completion has no choice.");
            yield return CreateUpdate(choice.Message?.Content, choice.FinishReason);
            yield break;
        }

        await foreach (var item in AiHttp.ReadEventsAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            if (item.Data.Trim() == "[DONE]")
                yield break;

            var chunk = JsonSerializer.Deserialize(item.Data, OpenAiCompatibleJsonContext.Default.ChatCompletionChunk)
                        ?? throw new InvalidDataException("The stream sent an empty chunk.");
            ThrowIfError(chunk.Error);
            if (chunk.Choices?.FirstOrDefault() is { } choice)
            {
                // Reasoning is never part of the answer; it is passed on only so the caller knows the model was thinking.
                if (choice.Delta?.ReasoningText is { Length: > 0 } reasoning)
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent(reasoning)]) { ModelId = model };
                yield return CreateUpdate(choice.Delta?.Content, choice.FinishReason);
            }
        }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, "models");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, true, cancellationToken).ConfigureAwait(false);
        await using var stream = await AiHttp.ReadBodyAsync(response, MaxModelListBytes, cancellationToken).ConfigureAwait(false);
        var list = await JsonSerializer.DeserializeAsync(stream, OpenAiCompatibleJsonContext.Default.ModelListResponse, cancellationToken).ConfigureAwait(false);
        return list?.Data is { } models
            ? models.Select(static item => item.Id).OfType<string>().Where(static id => id.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : throw new InvalidDataException("The model list has no data.");
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(baseAddress, path));
        request.Headers.Accept.ParseAdd(method == HttpMethod.Get ? "application/json" : "text/event-stream");
        if (!string.IsNullOrEmpty(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, bool isModelList, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        // The body is read only to tell a context overflow apart.
        var body = Encoding.UTF8.GetString((await AiHttp.ReadErrorBodyAsync(response, cancellationToken).ConfigureAwait(false)).Span);
        throw new OpenAiCompatibleStatusException(response.StatusCode, isModelList, body.Contains("context", StringComparison.OrdinalIgnoreCase));
    }

    private static void ThrowIfError(JsonElement? error)
    {
        if (error is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            throw new OpenAiCompatibleStreamException();
    }

    private ChatResponseUpdate CreateUpdate(string? text, string? finishReason) => new(ChatRole.Assistant, text ?? string.Empty)
    {
        ModelId = model,
        FinishReason = finishReason switch
        {
            null or "" => null,
            "stop" => ChatFinishReason.Stop,
            "length" => ChatFinishReason.Length,
            "content_filter" => ChatFinishReason.ContentFilter,
            "tool_calls" or "function_call" => ChatFinishReason.ToolCalls,
            _ => new ChatFinishReason(finishReason),
        },
    };
}

/// <summary>The server answered with an error status. Carries no response text.</summary>
public sealed class OpenAiCompatibleStatusException(HttpStatusCode statusCode, bool isModelList, bool mentionsContext)
    : Exception($"The server answered {(int)statusCode}.")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public bool IsModelList { get; } = isModelList;
    public bool MentionsContext { get; } = mentionsContext;
}

/// <summary>The server reported an error inside the stream.</summary>
public sealed class OpenAiCompatibleStreamException() : Exception("The server reported an error in the stream.");

internal sealed record ChatCompletionRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("messages")] IReadOnlyList<ChatCompletionMessage> Messages,
    [property: JsonPropertyName("stream")] bool Stream,
    [property: JsonPropertyName("max_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxTokens,
    [property: JsonPropertyName("max_completion_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxCompletionTokens);

internal sealed record ChatCompletionMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

internal sealed class ChatCompletionChunk
{
    [JsonPropertyName("choices")] public List<ChatCompletionChoice>? Choices { get; set; }
    [JsonPropertyName("error")] public JsonElement? Error { get; set; }
}

internal sealed class ChatCompletionResponse
{
    [JsonPropertyName("choices")] public List<ChatCompletionChoice>? Choices { get; set; }
    [JsonPropertyName("error")] public JsonElement? Error { get; set; }
}

internal sealed class ChatCompletionChoice
{
    [JsonPropertyName("delta")] public ChatCompletionContent? Delta { get; set; }
    [JsonPropertyName("message")] public ChatCompletionContent? Message { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal sealed class ChatCompletionContent
{
    [JsonPropertyName("content")] public string? Content { get; set; }

    // llama.cpp, vLLM and LM Studio name it reasoning_content; Ollama and OpenRouter name it reasoning. Read loosely:
    // a server that sends another shape must not make the answer unreadable.
    [JsonPropertyName("reasoning_content")] public JsonElement? ReasoningContent { get; set; }
    [JsonPropertyName("reasoning")] public JsonElement? Reasoning { get; set; }

    [JsonIgnore] public string? ReasoningText => ReasoningContent is { ValueKind: JsonValueKind.String } content ? content.GetString() : Reasoning is { ValueKind: JsonValueKind.String } reasoning ? reasoning.GetString() : null;
}

internal sealed class ModelListResponse
{
    [JsonPropertyName("data")] public List<ModelListItem>? Data { get; set; }
}

internal sealed class ModelListItem
{
    [JsonPropertyName("id")] public string? Id { get; set; }
}

[JsonSerializable(typeof(ChatCompletionRequest))]
[JsonSerializable(typeof(ChatCompletionChunk))]
[JsonSerializable(typeof(ChatCompletionResponse))]
[JsonSerializable(typeof(ModelListResponse))]
internal sealed partial class OpenAiCompatibleJsonContext : JsonSerializerContext;
