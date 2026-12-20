#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// Device-local intelligence storage. Holds Classification and Enrichment artifacts keyed by account,
/// remote message id and content hash.
/// It never stores mail bodies or embeddings.
/// </summary>
public interface IMailIntelligenceStore : IInitializeAsync
{
    bool DatabaseExists { get; }

    /// <summary>
    /// Stores the classifier's results in one transaction. A message classified again keeps its first arrival time
    /// and the on-device model's scores.
    /// </summary>
    Task ImportAsync(Guid localAccountId, IReadOnlyList<MailClassificationResult> results, CancellationToken cancellationToken = default);

    // Artifacts.
    Task<IReadOnlyDictionary<string, ClassificationArtifact>> GetClassificationArtifactsAsync(
        Guid localAccountId, IReadOnlyCollection<string> remoteMessageIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, EnrichmentArtifact>> GetEnrichmentArtifactsAsync(
        Guid localAccountId, IReadOnlyCollection<string> remoteMessageIds, CancellationToken cancellationToken = default);

    /// <summary>The messages the classifier processed. Rows only the on-device model wrote do not count.</summary>
    Task<IReadOnlySet<string>> GetProcessedMessageIdsAsync(
        Guid localAccountId, IReadOnlyCollection<string> remoteMessageIds, CancellationToken cancellationToken = default);

    // On-device analysis.

    /// <summary>
    /// Stores what the on-device model found, in one transaction. A message without a row gets a local-only row; a
    /// classifier row keeps its labels and only takes the local scores and pack version. A write without labels creates no
    /// label row: its insight row, empty when nothing was found, records the analysis.
    /// </summary>
    Task SaveLocalAnalysisAsync(Guid localAccountId, IReadOnlyList<LocalAnalysisWrite> writes, CancellationToken cancellationToken = default);

    /// <summary>
    /// The messages the on-device model already analysed with <paramref name="packVersion"/>. A message in
    /// <paramref name="labelFreeIds"/> also counts when only its insights were stored with that pack.
    /// </summary>
    Task<IReadOnlySet<string>> GetLocallyAnalysedIdsAsync(
        Guid localAccountId,
        IReadOnlyCollection<string> remoteMessageIds,
        string packVersion,
        IReadOnlySet<string> labelFreeIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// True when the on-device model analysed mail of the account without writing its labels (the classifier was
    /// going to classify) and no classifier row replaced them yet.
    /// </summary>
    Task<bool> HasLabelFreeAnalysisAsync(Guid localAccountId, CancellationToken cancellationToken = default);

    /// <summary>Null when the on-device model never analysed the message.</summary>
    Task<LocalStoredInsights?> GetLocalInsightsAsync(Guid localAccountId, string remoteMessageId, CancellationToken cancellationToken = default);

    Task<string?> GetSweptPackVersionAsync(Guid localAccountId, CancellationToken cancellationToken = default);
    Task SetSweptPackVersionAsync(Guid localAccountId, string packVersion, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ClassificationArtifact>> GetBriefingCandidatesAsync(Guid localAccountId, CancellationToken cancellationToken = default);

    Task<DateTime?> GetFirstImportedUtcAsync(Guid localAccountId, string remoteMessageId, CancellationToken cancellationToken = default);

    // Briefing state.
    Task SetIgnoredAsync(Guid localAccountId, string remoteMessageId, string contentHash, bool isIgnored, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, string>> GetIgnoredAsync(Guid localAccountId, CancellationToken cancellationToken = default);
    Task<(DateTime? LastOpenedUtc, DateTime? LastViewedUtc)> GetBriefingViewStateAsync(Guid localAccountId, CancellationToken cancellationToken = default);
    Task MarkBriefingViewedAsync(Guid localAccountId, CancellationToken cancellationToken = default);
    Task MarkBriefingOpenedAsync(Guid localAccountId, CancellationToken cancellationToken = default);

    // Lifecycle.
    Task DeleteAccountAsync(Guid localAccountId, CancellationToken cancellationToken = default);
}
