#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Serilog;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>
/// The Responses API with the user's ChatGPT plan, streamed. A request carries only <c>model</c>, <c>instructions</c>,
/// <c>input</c> (user and assistant messages), <c>store: false</c> and <c>stream: true</c>: none of the fields the plan
/// route refuses (sampling, output limit, metadata, user, service tier…), no tool, no previous response. Success is
/// <c>response.completed</c> only; any other end fails the request.
/// </summary>
internal sealed class ChatGptChatClient(ChatGptAccountService account, string model) : IChatClient
{
    private const long MaxModelListBytes = 4 * 1024 * 1024;
    private const int MaxModelTextLength = 200;

    private static readonly ILogger Logger = Log.ForContext<ChatGptChatClient>();

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken).ConfigureAwait(false);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var modelId = options?.ModelId ?? model;
        account.EnsureReady(modelId);
        var body = CreateRequestBody(messages, modelId);
        var maxBytes = AiHttp.MaxStreamBytes(options?.MaxOutputTokens);

        var access = await account.GetAccessAsync(null, cancellationToken).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, access.Session);
        var response = await SendResponsesAsync(access.Token, body, linked.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            access = await account.GetAccessAsync(access.Token, cancellationToken).ConfigureAwait(false);
            response = await SendResponsesAsync(access.Token, body, linked.Token).ConfigureAwait(false);
        }

        using var _ = response;
        await EnsureSuccessAsync(response, linked.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentType?.MediaType is { } mediaType && mediaType != "text/event-stream")
            throw new InvalidDataException("ChatGPT did not answer with a stream.");

        await using var stream = await AiHttp.ReadBodyAsync(response, maxBytes, linked.Token).ConfigureAwait(false);
        await foreach (var item in AiHttp.ReadEventsAsync(stream, linked.Token).ConfigureAwait(false))
        {
            if (item.Data.Trim() == "[DONE]")
                continue;

            var streamEvent = JsonSerializer.Deserialize(item.Data, ChatGptJsonContext.Default.ChatGptStreamEvent)
                              ?? throw new InvalidDataException("ChatGPT sent an empty event.");
            var type = streamEvent.Type ?? item.EventType;

            switch (type)
            {
                case "response.output_text.delta" when streamEvent.Delta is { Length: > 0 } delta:
                    yield return CreateUpdate(delta, null);
                    break;
                case "response.completed":
                    yield return CreateUpdate(null, ChatFinishReason.Stop);
                    yield break;
                case "response.incomplete":
                    var reason = streamEvent.Response?.IncompleteDetails?.Reason;
                    if (reason is "max_output_tokens")
                    {
                        yield return CreateUpdate(null, ChatFinishReason.Length);
                        yield break;
                    }
                    if (reason is "content_filter")
                    {
                        yield return CreateUpdate(null, ChatFinishReason.ContentFilter);
                        yield break;
                    }
                    throw Failed(null, "response_incomplete", null, response);
                case "response.failed":
                    var error = streamEvent.Response?.Error ?? default;
                    throw Failed(null, ChatGptJson.Code(error) ?? "unknown_error", ChatGptJson.Param(error), response);
                case "error":
                    throw Failed(null, ChatGptJson.String(streamEvent.Code) ?? ChatGptJson.Code(streamEvent.Error) ?? "unknown_error",
                                 ChatGptJson.String(streamEvent.Param) ?? ChatGptJson.Param(streamEvent.Error), response);
            }
        }

        // A stream that closes without response.completed is a dropped connection, never a success.
        throw new HttpRequestException(HttpRequestError.ResponseEnded, "ChatGPT's stream ended before response.completed.");
    }

    /// <summary>The account's models meant for display, in the server's order.</summary>
    public async Task<IReadOnlyList<AiModelChoice>> ListModelsAsync(CancellationToken cancellationToken)
    {
        var access = await account.GetAccessAsync(null, cancellationToken).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, access.Session);
        var response = await SendModelsAsync(access.Token, linked.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            access = await account.GetAccessAsync(access.Token, cancellationToken).ConfigureAwait(false);
            response = await SendModelsAsync(access.Token, linked.Token).ConfigureAwait(false);
        }

        using var _ = response;
        await EnsureSuccessAsync(response, linked.Token).ConfigureAwait(false);
        await using var stream = await AiHttp.ReadBodyAsync(response, MaxModelListBytes, linked.Token).ConfigureAwait(false);
        var list = await JsonSerializer.DeserializeAsync(stream, ChatGptJsonContext.Default.ChatGptModelList, linked.Token).ConfigureAwait(false);
        if (list?.Models is not { } models)
            throw new InvalidDataException("The model list has no models.");

        var choices = new List<AiModelChoice>();
        foreach (var entry in models.Where(static m => m.Visibility == "list"))
        {
            if (entry.Slug is not { Length: > 0 and <= MaxModelTextLength } slug || entry.DisplayName is not { Length: > 0 and <= MaxModelTextLength } name)
                throw new InvalidDataException("A listed model has no usable slug or name.");
            if (choices.All(c => c.Id != slug))
                choices.Add(new AiModelChoice(slug, name));
        }

        return choices;
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private static ChatGptResponsesRequest CreateRequestBody(IEnumerable<ChatMessage> messages, string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            throw new ArgumentException("A ChatGPT request needs a model from the account's list.", nameof(modelId));

        var instructions = new List<string>();
        var input = new List<ChatGptInputMessage>();
        foreach (var message in messages)
        {
            // The plan route refuses system-role input items: system text goes into instructions.
            if (message.Role == ChatRole.System)
                instructions.Add(message.Text);
            else if (message.Role == ChatRole.User || message.Role == ChatRole.Assistant)
                input.Add(new ChatGptInputMessage(message.Role.Value, message.Text));
            else
                throw new NotSupportedException($"ChatGPT does not take a {message.Role} message here.");
        }

        if (input.Count == 0 || input[^1].Role != ChatRole.User.Value)
            throw new ArgumentException("The conversation must end with a user message.", nameof(messages));

        return new ChatGptResponsesRequest(modelId, instructions.Count == 0 ? null : string.Join("\n\n", instructions), input, Store: false, Stream: true);
    }

    private Task<HttpResponseMessage> SendResponsesAsync(string token, ChatGptResponsesRequest body, CancellationToken cancellationToken)
    {
        var request = CreateRequest(HttpMethod.Post, "responses", "text/event-stream", token);
        request.Content = AiHttp.CreateJsonContent(body, ChatGptJsonContext.Default.ChatGptResponsesRequest);
        return SendAsync(request, cancellationToken);
    }

    private Task<HttpResponseMessage> SendModelsAsync(string token, CancellationToken cancellationToken)
        => SendAsync(CreateRequest(HttpMethod.Get, "models", "application/json", token), cancellationToken);

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
            return await account.ApiHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, string accept, string token)
    {
        var request = new HttpRequestMessage(method, new Uri(account.Environment.ApiBase, path));
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        string? code = null;
        string? param = null;
        try
        {
            var body = await AiHttp.ReadErrorBodyAsync(response, cancellationToken).ConfigureAwait(false);
            if (JsonSerializer.Deserialize(body.Span, ChatGptJsonContext.Default.ChatGptApiErrorBody) is { } error)
            {
                code = ChatGptJson.Code(error.Error);
                param = ChatGptJson.Param(error.Error);
            }
        }
        catch (JsonException)
        {
        }

        throw Failed((int)response.StatusCode, code, param, response);
    }

    private static ChatGptApiException Failed(int? status, string? code, string? param, HttpResponseMessage response)
    {
        var failure = new ChatGptApiException(status, code, param, RequestId(response));
        Logger.Warning("ChatGPT request failed: status {Status}, code {Code}, param {Param}, request {RequestId}", failure.StatusCode, failure.Code, failure.Param, failure.RequestId);
        return failure;
    }

    private static string? RequestId(HttpResponseMessage response)
    {
        foreach (var name in (ReadOnlySpan<string>)["openai-request-id", "x-request-id"])
        {
            if (response.Headers.TryGetValues(name, out var values) && values.FirstOrDefault() is { Length: > 0 } value)
                return value;
        }

        return null;
    }

    private ChatResponseUpdate CreateUpdate(string? text, ChatFinishReason? finishReason) => new(ChatRole.Assistant, text ?? string.Empty)
    {
        ModelId = model,
        FinishReason = finishReason,
    };
}
