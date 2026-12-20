#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.SemanticIndexing;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// Classifies mail from this device through <see cref="IMailClassifier"/>: selects messages, sends them in batches and
/// stores each result. A batch that does not finish leaves its messages unprocessed for the next run.
/// </summary>
public interface IMailIntelligenceCoordinator
{
    Task InitializeAsync();

    /// <summary>
    /// What <see cref="StartProcessingAsync"/> would send for these messages: how many, how many were sorted before, and
    /// what is left of this month's ceiling. Sends nothing. Show it to the user before starting a sort of older mail.
    /// </summary>
    Task<MailSortingEstimate> EstimateAsync(
        Guid localMailAccountId,
        IReadOnlyCollection<string> remoteMessageIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sorts the selected messages in batches, at the user's request (older mail, or a run the user starts). Runs in the
    /// background; progress is published as <see cref="Messaging.UI.MailIntelligenceJobChanged"/>. A run already going
    /// for the account wins and this call does nothing. Starting it ends a pause that waits for the user; the monthly
    /// ceiling still applies, and a run that reaches it ends as failed with the pause text.
    /// </summary>
    Task StartProcessingAsync(
        Guid localMailAccountId,
        IReadOnlyCollection<string> remoteMessageIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The remote message ids among <paramref name="captures"/> that "New mail: Automatic" would classify right now:
    /// classification is available, the account indexes new mail automatically, and a copy sits in an included folder.
    /// Never throws; empty when nothing would be sent.
    /// </summary>
    Task<IReadOnlySet<string>> GetAutomaticallyProcessedAsync(
        Guid localMailAccountId,
        IReadOnlyCollection<SynchronizedMailCapture> captures,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Classifies one message at the user's request and stores the result before it returns. Throws
    /// <see cref="Exceptions.MailSortingPausedException"/> when it cannot be sent now (monthly ceiling, or a pause that
    /// the request itself caused).
    /// </summary>
    Task ProcessMessageAsync(Guid localMailAccountId, string mailUniqueId, CancellationToken cancellationToken = default);

    /// <summary>Cancels the account's run.</summary>
    Task CancelAsync(Guid localMailAccountId, CancellationToken cancellationToken = default);

    MailIntelligenceJobSnapshot GetJobSnapshot(Guid localMailAccountId);
    Task<MailIntelligenceAccountState> GetStateAsync(Guid localMailAccountId, CancellationToken cancellationToken = default);
    Task<MailMessageIntelligenceState> GetMessageStateAsync(Guid localMailAccountId, string mailUniqueId, CancellationToken cancellationToken = default);

    Task DeleteLocalIntelligenceAsync(Guid localMailAccountId, CancellationToken cancellationToken = default);
}
