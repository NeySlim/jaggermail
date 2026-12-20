#nullable enable
using System;
using System.Collections.Generic;

namespace Wino.Core.Domain.Models.Intelligence;

/// <summary>One message as a classifier reads it: sanitized plain text and the facts the device knows.</summary>
public sealed record MailClassificationInput(
    string RemoteMessageId,
    string ContentHash,
    string Subject,
    string Sender,
    string Body,
    DateTimeOffset OccurredAtUtc,
    bool IsOutgoing,
    bool IsDirectRecipient,
    bool HasLaterOutgoingReply,
    string ProviderImportance,
    IReadOnlyList<string> RemoteFolderIds,
    bool HasListUnsubscribe);

/// <summary>The labels and priority of one message, and its briefing text and smart actions when it has any.</summary>
public sealed record MailClassificationResult(ClassificationArtifact Classification, EnrichmentArtifact? Enrichment);

/// <summary>
/// What a classifier returns for a batch. A message in <paramref name="Unsent"/> was not sent, or its request failed in a
/// way worth trying later (sorting paused, ceiling reached, server unreachable): automatic sorting sends it once it
/// resumes. A message in neither list was sent and its answer could not be used: it stays unsorted.
/// </summary>
public sealed record MailClassificationOutcome(IReadOnlyList<MailClassificationResult> Results, IReadOnlyList<string> Unsent)
{
    public static MailClassificationOutcome Empty { get; } = new(Array.Empty<MailClassificationResult>(), Array.Empty<string>());
}
