#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Mail.Contracts.Intelligence;

namespace Wino.Services.Intelligence;

/// <summary>
/// Sorts mail with the provider chosen and agreed to for sorting (<see cref="MailSortingService"/>), never with another
/// one. Classification goes in batches bounded in size and count; only the messages it puts in the briefing go on to
/// Enrichment, one request each. Every classification request reserves its messages from the monthly ceiling first. A
/// request that fails is tried at most twice more, after 15 seconds and a minute; then, or at once for a refused key, a
/// usage limit or no credit, sorting pauses and the rest of the batch is returned as unsent. Logs carry counts, durations
/// and error categories only.
/// </summary>
public sealed class ProviderMailClassifier(AiProviderService providers, MailSortingService sorting) : IMailClassifier
{
    private const int MaxMessagesPerRequest = 10;
    private const int RequestCharacterCeiling = 24_000;
    private const int MessageOverheadCharacters = 300;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1)];

    private readonly ILogger _logger = Log.ForContext<ProviderMailClassifier>();

    public async Task<MailClassificationOutcome> ClassifyAsync(
        IReadOnlyList<MailClassificationInput> messages,
        string languageCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
            return MailClassificationOutcome.Empty;

        var providerId = sorting.SortingProviderId ?? throw new IntelligenceNotConfiguredException();
        using var client = await providers.CreateClientAsync(providerId, cancellationToken).ConfigureAwait(false);
        var budget = Budget.For(client.Budget);
        var stopwatch = Stopwatch.StartNew();

        var takenIds = new HashSet<string>(StringComparer.Ordinal);
        var prepared = messages
            .GroupBy(static message => message.RemoteMessageId, StringComparer.Ordinal)
            .Select(static group => group.First())
            .Select(message =>
            {
                var body = MailSortingPrompts.BoundBody(message.Body, budget.BodyCharacters);
                return new Prepared(message, body, MailSortingPrompts.AddressesTheModel(message, message.Body), CreateId(takenIds));
            })
            .ToList();

        var pending = new Queue<List<Prepared>>(Split(prepared, budget));
        var classified = new List<(Prepared Message, SortingClassification Answer)>();
        var unsent = new List<string>();
        var stopped = false;
        var requests = 0;

        while (pending.TryDequeue(out var batch))
        {
            if (stopped || sorting.SortingProviderId != providerId)
            {
                stopped = true;
                unsent.AddRange(batch.Select(static message => message.Input.RemoteMessageId));
                continue;
            }

            var granted = sorting.TryReserve(batch.Count);
            if (granted < batch.Count)
            {
                // The ceiling is reached: what does not fit waits for next month.
                unsent.AddRange(batch.Skip(granted).Select(static message => message.Input.RemoteMessageId));
                batch = batch.Take(granted).ToList();
                stopped = true;
                if (batch.Count == 0)
                    continue;
            }

            requests++;
            var sent = await SendClassificationAsync(client, providerId, batch, cancellationToken).ConfigureAwait(false);
            switch (sent.Kind)
            {
                case SendKind.Answered:
                    var byId = batch.ToDictionary(static message => message.Id, StringComparer.Ordinal);
                    var answers = MailSortingAnswers.ReadClassifications(sent.Answer, byId.Keys);
                    foreach (var (id, answer) in answers)
                        classified.Add((byId[id], byId[id].IsSuspicious ? HoldBack(answer) : answer));

                    if (answers.Count > 0)
                        sorting.ReportSuccess();
                    else if (sorting.ReportUnreadable())
                        stopped = true;
                    break;

                case SendKind.Split:
                    var half = batch.Count / 2;
                    // The server refused the size: each half is sent again, and counts again.
                    pending = new Queue<List<Prepared>>(new[] { batch.GetRange(0, half), batch.GetRange(half, batch.Count - half) }.Concat(pending));
                    break;

                case SendKind.Unreadable:
                    if (sorting.ReportUnreadable())
                        stopped = true;
                    break;

                case SendKind.Paused:
                    unsent.AddRange(batch.Select(static message => message.Input.RemoteMessageId));
                    stopped = true;
                    break;

                case SendKind.NotSent:
                    unsent.AddRange(batch.Select(static message => message.Input.RemoteMessageId));
                    stopped = true;
                    break;
            }
        }

        var results = new List<MailClassificationResult>(classified.Count);
        var now = sorting.Time.GetUtcNow();
        var enriched = 0;
        foreach (var (message, answer) in classified)
        {
            var key = new MailArtifactKey(message.Input.RemoteMessageId, message.Input.ContentHash);
            var classification = new ClassificationArtifact(key, answer.Labels, answer.Priority, answer.Hints, answer.IncludeInBriefing, now.UtcDateTime);

            EnrichmentArtifact? enrichment = null;
            if (answer.IncludeInBriefing && !stopped && sorting.SortingProviderId == providerId)
            {
                // The briefing request carries the mail again: it counts toward the ceiling like any other send.
                if (sorting.TryReserve(1) == 0)
                {
                    stopped = true;
                    results.Add(new MailClassificationResult(classification, null));
                    continue;
                }

                requests++;
                var entry = await EnrichAsync(client, message, answer, languageCode, budget, cancellationToken).ConfigureAwait(false);
                if (entry.Stop)
                    stopped = true;
                if (entry.Value is { } value)
                {
                    enrichment = new EnrichmentArtifact(key, value.Headline, value.Summary, value.Actions, sorting.Time.GetUtcNow().UtcDateTime);
                    enriched++;
                }
            }

            results.Add(new MailClassificationResult(classification, enrichment));
        }

        _logger.Information("Sorting: {Messages} messages, {Requests} requests, {Classified} classified, {Enriched} with a briefing entry, {Unsent} not sent, {Duration} ms",
            prepared.Count, requests, results.Count, enriched, unsent.Count, stopwatch.ElapsedMilliseconds);
        return new MailClassificationOutcome(results, unsent);
    }

    // ---- classification --------------------------------------------------------------

    private async Task<SendResult> SendClassificationAsync(AiTextClient client, Guid providerId, List<Prepared> batch, CancellationToken cancellationToken)
    {
        var system = MailSortingPrompts.ClassificationSystem();
        var user = MailSortingPrompts.ClassificationUser(batch.Select(static message => (message.Id, message.Input, message.Body)).ToList());
        var maxTokens = Math.Min(client.Budget.MaxOutputTokens, 1_024 + 150 * batch.Count);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return SendResult.Answered(await client.CompleteAsync("sorting", system, user, AiTextEffort.Low, maxTokens, cancellationToken, retryTransient: false).ConfigureAwait(false));
            }
            catch (AiProviderException exception)
            {
                var failure = Categorize(exception);
                if (failure.Kind == FailureKind.Retry && attempt < RetryDelays.Length)
                {
                    await Task.Delay(RetryDelays[attempt], sorting.Time, cancellationToken).ConfigureAwait(false);
                    if (sorting.SortingProviderId != providerId)
                        return SendResult.NotSent;

                    // A request sent again counts again; one the ceiling stops is not sent.
                    var granted = sorting.TryReserve(batch.Count);
                    if (granted < batch.Count)
                    {
                        sorting.Release(granted);
                        return SendResult.NotSent;
                    }

                    continue;
                }

                switch (failure.Kind)
                {
                    // A refusal of this request (too long, or another 4xx such as a content filter) is about the mail in
                    // it, not about the server: the batch is split down to single mails, and a single mail the server
                    // refuses stays unsorted instead of being sent again and again.
                    case FailureKind.TooLong or FailureKind.Rejected when batch.Count > 1:
                        return SendResult.Split;
                    case FailureKind.TooLong or FailureKind.Rejected or FailureKind.Unreadable:
                        return SendResult.Unreadable;
                    default:
                        sorting.Pause(failure.Reason);
                        return SendResult.Paused;
                }
            }
        }
    }

    /// <summary>
    /// A mail that addresses instructions to a model was sorted alone; whatever it made the model say, it gets at most a
    /// normal priority, no "important" label and no briefing entry.
    /// </summary>
    private static SortingClassification HoldBack(SortingClassification answer) => answer with
    {
        Priority = answer.Priority is "high" or "urgent" ? "normal" : answer.Priority,
        Labels = answer.Labels.Where(static label => label != "important").ToList(),
        IncludeInBriefing = false,
    };

    // ---- enrichment ----------------------------------------------------------------

    private async Task<(SortingEnrichment? Value, bool Stop)> EnrichAsync(
        AiTextClient client, Prepared message, SortingClassification answer, string languageCode, Budget budget, CancellationToken cancellationToken)
    {
        var kinds = answer.Hints
            .Select(static hint => Enum.GetValues<SmartActionKind>().FirstOrDefault(kind => SmartActionKindIds.Get(kind) == hint, (SmartActionKind)(-1)))
            .Where(static kind => Enum.IsDefined(kind))
            .ToList();
        var body = MailSortingPrompts.BoundBody(message.Input.Body, budget.EnrichmentCharacters);
        var maxTokens = Math.Min(client.Budget.MaxOutputTokens, 1_536);

        try
        {
            var text = await client.CompleteAsync("sorting-briefing", MailSortingPrompts.EnrichmentSystem(languageCode, kinds),
                MailSortingPrompts.EnrichmentUser(message.Id, message.Input, body, languageCode), AiTextEffort.Low, maxTokens, cancellationToken, retryTransient: false).ConfigureAwait(false);
            var entry = MailSortingAnswers.ReadEnrichment(text, message.Input.Subject + "\n" + body, sorting.Time.GetUtcNow());
            if (entry is not null)
                sorting.ReportSuccess();
            return (entry, false);
        }
        catch (AiProviderException exception)
        {
            // The message keeps its classification; a briefing entry is not worth a retry. A server that is busy,
            // unreachable or failing gets no more briefing requests in this run.
            var failure = Categorize(exception);
            if (failure.Kind is FailureKind.Pause)
            {
                sorting.Pause(failure.Reason);
                return (null, true);
            }

            return (null, failure.Kind is FailureKind.Retry);
        }
    }

    // ---- failures ------------------------------------------------------------------

    private static Failure Categorize(AiProviderException exception) => exception.Detail switch
    {
        AiProviderErrorDetail.ChatGptUsageLimit => Failure.Pause(MailSortingPauseReason.UsageLimit),
        AiProviderErrorDetail.ChatGptSignedOut or AiProviderErrorDetail.ChatGptConsentRequired => Failure.Pause(MailSortingPauseReason.SignedOut),
        AiProviderErrorDetail.ChatGptPlanUnavailable => Failure.Pause(MailSortingPauseReason.PlanUnavailable),
        AiProviderErrorDetail.ChatGptNoModel => Failure.Pause(MailSortingPauseReason.ModelNotFound),
        AiProviderErrorDetail.ReasoningOnly => new Failure(FailureKind.Unreadable, MailSortingPauseReason.UnreadableAnswers),
        _ => exception.Error switch
        {
            AiProviderError.Unauthorized => Failure.Pause(MailSortingPauseReason.KeyRefused),
            AiProviderError.OutOfCredit => Failure.Pause(MailSortingPauseReason.OutOfCredit),
            AiProviderError.ModelNotFound => Failure.Pause(MailSortingPauseReason.ModelNotFound),
            AiProviderError.RateLimited => new Failure(FailureKind.Retry, MailSortingPauseReason.RateLimited),
            AiProviderError.Unreachable => new Failure(FailureKind.Retry, MailSortingPauseReason.Unreachable),
            AiProviderError.Failed when exception.IsTransient => new Failure(FailureKind.Retry, MailSortingPauseReason.ServerFailing),
            AiProviderError.Failed => new Failure(FailureKind.Rejected, MailSortingPauseReason.None),
            AiProviderError.TooLong => new Failure(FailureKind.TooLong, MailSortingPauseReason.None),
            _ => new Failure(FailureKind.Unreadable, MailSortingPauseReason.UnreadableAnswers),
        },
    };

    private enum FailureKind
    {
        Retry,
        Pause,
        TooLong,
        Rejected,
        Unreadable,
    }

    private readonly record struct Failure(FailureKind Kind, MailSortingPauseReason Reason)
    {
        public static Failure Pause(MailSortingPauseReason reason) => new(FailureKind.Pause, reason);
    }

    private enum SendKind
    {
        Answered,
        Split,
        Unreadable,
        Paused,
        NotSent,
    }

    private sealed record SendResult(SendKind Kind, string Answer)
    {
        public static SendResult Split { get; } = new(SendKind.Split, string.Empty);
        public static SendResult Unreadable { get; } = new(SendKind.Unreadable, string.Empty);
        public static SendResult Paused { get; } = new(SendKind.Paused, string.Empty);
        public static SendResult NotSent { get; } = new(SendKind.NotSent, string.Empty);

        public static SendResult Answered(string answer) => new(SendKind.Answered, answer);
    }

    // ---- batches -------------------------------------------------------------------

    /// <summary>
    /// Batches of at most ten messages whose text fits the request size. A mail that addresses the model goes alone, so
    /// it cannot sway how the others are sorted.
    /// </summary>
    private static IEnumerable<List<Prepared>> Split(IReadOnlyList<Prepared> messages, Budget budget)
    {
        var batch = new List<Prepared>();
        var size = 0;
        foreach (var message in messages)
        {
            if (message.IsSuspicious)
            {
                yield return [message];
                continue;
            }

            var length = message.Size;
            if (batch.Count > 0 && (batch.Count >= MaxMessagesPerRequest || size + length > budget.RequestCharacters))
            {
                yield return batch;
                batch = [];
                size = 0;
            }

            batch.Add(message);
            size += length;
        }

        if (batch.Count > 0)
            yield return batch;
    }

    private sealed class Prepared(MailClassificationInput input, string body, bool isSuspicious, string id)
    {
        public MailClassificationInput Input { get; } = input;

        public string Body { get; } = body;

        public bool IsSuspicious { get; } = isSuspicious;

        /// <summary>A short random id that only this request knows: a mail cannot guess the id of another mail of its batch.</summary>
        public string Id { get; } = id;

        public int Size => Body.Length + Input.Subject.Length + Input.Sender.Length + MessageOverheadCharacters;
    }

    private static string CreateId(HashSet<string> taken)
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyz23456789";
        Span<char> id = stackalloc char[5];
        string value;
        do
        {
            for (var i = 0; i < id.Length; i++)
                id[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            value = new string(id);
        }
        while (!taken.Add(value));

        return value;
    }

    /// <summary>How much text a request carries: bounded by the provider kind's budget and by this step's own ceiling.</summary>
    private sealed record Budget(int RequestCharacters, int BodyCharacters, int EnrichmentCharacters)
    {
        public static Budget For(AiTextBudget budget)
        {
            var request = Math.Min(budget.SummaryCharacters, RequestCharacterCeiling);
            return new Budget(request, Math.Clamp(request / 4, 1_000, 4_000), Math.Clamp(request - 1_500, 2_000, 8_000));
        }
    }
}
