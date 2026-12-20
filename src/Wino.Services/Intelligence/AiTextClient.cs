#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Serilog;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;

namespace Wino.Services.Intelligence;

/// <summary>
/// One operation's requests to one provider: streaming with an idle timeout instead of a total one, at most one retry
/// for a transient failure before any text arrived, and failures as <see cref="AiProviderException"/>. Logs kind,
/// model, duration and error category only, never a prompt or an answer.
/// </summary>
public sealed partial class AiTextClient : IDisposable
{
    // A local server may load the model for minutes before its first chunk; after that, chunks come steadily.
    private static readonly TimeSpan FirstChunkTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BetweenChunksTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private const int CharactersPerToken = 8;

    private readonly ILogger _logger = Log.ForContext<AiTextClient>();
    private readonly IAiProviderConnector _connector;
    private readonly AiProviderConnection _connection;
    private readonly IChatClient _client;

    public AiTextClient(IAiProviderConnector connector, AiProviderConnection connection)
    {
        _connector = connector;
        _connection = connection;
        _client = connector.CreateChatClient(connection);
    }

    public AiTextBudget Budget => _connector.Budget;

    public AiProviderKind Kind => _connection.Kind;

    public string Model => _connection.Model;

    /// <summary>
    /// Sends the system and user text and returns the answer without any leading reasoning block. Without
    /// <paramref name="retryTransient"/> a transient failure is not sent again here: automatic sorting counts every send
    /// against its ceiling and bounds its own retries.
    /// </summary>
    public async Task<string> CompleteAsync(string operation, string systemPrompt, string userText, AiTextEffort effort, int maxOutputTokens, CancellationToken cancellationToken, bool retryTransient = true)
    {
        List<ChatMessage> messages = [new(ChatRole.System, systemPrompt), new(ChatRole.User, userText)];
        var options = _connector.CreateOptions(_connection, effort, maxOutputTokens);
        var stopwatch = Stopwatch.StartNew();

        // A server may ignore max_tokens; without this bound one that keeps streaming would fill the memory.
        var maxCharacters = (long)maxOutputTokens * CharactersPerToken + 4_096;

        for (var attempt = 0; ; attempt++)
        {
            var text = new StringBuilder();
            ChatFinishReason? finishReason = null;
            var reasoned = false;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            idle.CancelAfter(FirstChunkTimeout);
            try
            {
                await foreach (var update in _client.GetStreamingResponseAsync(messages, options, idle.Token).WithCancellation(idle.Token).ConfigureAwait(false))
                {
                    idle.CancelAfter(BetweenChunksTimeout);
                    foreach (var content in update.Contents)
                    {
                        if (content is TextContent { Text: { Length: > 0 } chunk })
                            text.Append(chunk);
                        else if (content is TextReasoningContent { Text.Length: > 0 })
                            reasoned = true;
                    }

                    if (text.Length > maxCharacters)
                        throw new AiProviderException(AiProviderError.InvalidResponse, _connection.Endpoint, _connection.Model) { Kind = Kind };

                    finishReason = update.FinishReason ?? finishReason;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not AiProviderException)
            {
                // A cancellation the caller did not ask for is the first-chunk or gap timer, or the connection timeout.
                var failure = exception is OperationCanceledException
                    ? new AiProviderFailure(AiProviderError.Unreachable, false, idle.IsCancellationRequested ? AiProviderErrorDetail.TimedOut : AiProviderErrorDetail.None)
                    : _connector.Classify(exception);

                if (retryTransient && failure.IsTransient && attempt == 0 && text.Length == 0)
                {
                    _logger.Warning("AI request {Operation} to {Kind} {Model} failed ({Error}); retrying once", operation, Kind, Model, failure.Error);
                    await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw Fail(operation, failure.Error, stopwatch, exception, failure.Detail, failure.IsTransient);
            }
            catch (AiProviderException exception)
            {
                throw Fail(operation, exception.Error, stopwatch, exception, exception.Detail, exception.IsTransient);
            }

            if (finishReason == ChatFinishReason.ContentFilter)
                throw Fail(operation, AiProviderError.Refused, stopwatch, null);
            var answer = RemoveReasoning(text.ToString());
            if (finishReason == ChatFinishReason.Length)
            {
                // A thinking model can spend the whole output limit before it writes a word: a shorter text would not help.
                var reasoningOnly = answer.Length == 0 && (reasoned || text.Length > 0);
                throw Fail(operation, AiProviderError.TooLong, stopwatch, null, reasoningOnly ? AiProviderErrorDetail.ReasoningOnly : AiProviderErrorDetail.None);
            }

            _logger.Information("AI request {Operation} to {Kind} {Model} finished in {Duration} ms", operation, Kind, Model, stopwatch.ElapsedMilliseconds);
            return answer;
        }
    }

    public void Dispose() => _client.Dispose();

    private AiProviderException Fail(string operation, AiProviderError error, Stopwatch stopwatch, Exception? exception, AiProviderErrorDetail detail = AiProviderErrorDetail.None, bool isTransient = false)
    {
        _logger.Warning("AI request {Operation} to {Kind} {Model} failed after {Duration} ms: {Error} {Detail}", operation, Kind, Model, stopwatch.ElapsedMilliseconds, error, detail);
        return exception is AiProviderException known && known.Error == error && known.Kind == Kind
            ? known
            : new AiProviderException(error, _connection.Endpoint, _connection.Model, exception) { Kind = Kind, Detail = detail, IsTransient = isTransient };
    }

    /// <summary>Drops a leading reasoning block that some local models write into the answer itself.</summary>
    public static string RemoveReasoning(string text)
    {
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
            return text.Trim();

        var match = ThinkBlock().Match(trimmed);
        return match.Success ? trimmed[match.Length..].Trim() : string.Empty;
    }

    [GeneratedRegex(@"^<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ThinkBlock();
}
