#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Mail.Contracts.Content;
using Wino.Services.ContentProcessing;

namespace Wino.Services;

/// <summary>Reads message bodies and turns them into the sanitized plain text a classifier reads.</summary>
internal sealed class MailClassificationInputBuilder(IIntelligenceMessageContextResolver messageResolver)
{
    /// <summary>
    /// Preparing a message is CPU work (sanitizing and tokenizing the body) after one file read, so it scales with the
    /// cores the machine has.
    /// </summary>
    private static readonly int PreparationConcurrency = Math.Clamp(Environment.ProcessorCount, 4, 16);

    private static readonly Serilog.ILogger Logger = Serilog.Log.ForContext<MailClassificationInputBuilder>();

    private readonly MailContentProcessor _contentProcessor = new();

    /// <summary>
    /// Reads every body in one pass (local MIME first, then the provider in as few round trips as it allows), then
    /// prepares them in parallel. A message whose body cannot be read is left out.
    /// </summary>
    public async Task<IReadOnlyList<MailClassificationInput>> PrepareAsync(
        MailAccount account,
        IReadOnlyList<IntelligenceMessageCandidate> candidates,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        var contents = await messageResolver.GetContentsAsync(account.Id, candidates, cancellationToken).ConfigureAwait(false);
        var results = new MailClassificationInput?[candidates.Count];
        await Parallel.ForAsync(0, candidates.Count, new ParallelOptions
        {
            MaxDegreeOfParallelism = PreparationConcurrency,
            CancellationToken = cancellationToken,
        }, (index, _) =>
        {
            var candidate = candidates[index];
            if (contents.TryGetValue(candidate.RemoteMessageId, out var content))
            {
                try
                {
                    results[index] = Prepare(account, candidate, content);
                }
                catch (Exception exception)
                {
                    Logger.Warning(exception, "A message could not be prepared for classification.");
                }
            }

            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        return [.. results.OfType<MailClassificationInput>()];
    }

    public async Task<MailClassificationInput> PrepareOneAsync(
        MailAccount account,
        IntelligenceMessageCandidate candidate,
        CancellationToken cancellationToken)
        => Prepare(account, candidate, await messageResolver.GetContentAsync(account.Id, candidate, cancellationToken).ConfigureAwait(false));

    private MailClassificationInput Prepare(MailAccount account, IntelligenceMessageCandidate candidate, SemanticMailContent content)
    {
        var from = content.From.Count > 0
            ? content.From
            : [new MailAddress(candidate.Sender, candidate.SenderName)];
        var processed = _contentProcessor.Prepare(from, candidate.Subject, content.Body, MailContentProfile.Default);

        return new MailClassificationInput(
            candidate.RemoteMessageId,
            processed.ContentHash,
            processed.Subject,
            processed.From,
            processed.Body,
            ToUtc(candidate.ReceivedAt),
            candidate.IsOutgoing,
            content.ToRecipients.Any(address => string.Equals(address, account.Address, StringComparison.OrdinalIgnoreCase)),
            candidate.HasLaterOutgoingReply,
            candidate.ProviderImportance,
            candidate.RemoteFolderIds,
            content.HasListUnsubscribe);
    }

    private static DateTimeOffset ToUtc(DateTime value)
        => value.Kind == DateTimeKind.Utc
            ? new DateTimeOffset(value, TimeSpan.Zero)
            : new DateTimeOffset(value.ToUniversalTime(), TimeSpan.Zero);
}
