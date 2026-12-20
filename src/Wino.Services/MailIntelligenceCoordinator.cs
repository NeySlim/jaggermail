#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Extensions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.SemanticIndexing;
using Wino.Services.Intelligence;

namespace Wino.Services;

/// <summary>
/// Classifies mail on this device's behalf through <see cref="IMailClassifier"/>. A run selects messages, sends them
/// in batches and stores each batch's results. Automatic runs send only new mail (arrived after the user agreed, and
/// recently) and stop as soon as sorting pauses; what they could not send waits for the pause to end. A run the user
/// starts ends a pause that waits for the user, but never the monthly ceiling. Nothing here runs while classification is
/// not available, and nothing here retries: the classifier bounds its own retries, and a paused sorting resumes only
/// through <see cref="MailSortingService"/>.
/// </summary>
public sealed partial class MailIntelligenceCoordinator(
    IAccountService accountService,
    IIntelligenceAccessService access,
    IMailClassifier classifier,
    IMailIntelligenceStore store,
    ILocalIntelligenceService localIntelligenceService,
    ISemanticIndexJobRegistry jobRegistry,
    ITranslationService translationService,
    IIntelligenceMessageContextResolver messageResolver,
    MailSortingService sorting,
    IFolderService folderService,
    IMessenger messenger)
    : IMailIntelligenceCoordinator, IAsyncDisposable
{
    private const int BatchSize = 25;

    /// <summary>Progress is published at most this often; status changes always go out.</summary>
    private static readonly TimeSpan ProgressPublishInterval = TimeSpan.FromMilliseconds(250);

    private static readonly Serilog.ILogger Logger = Serilog.Log.ForContext<MailIntelligenceCoordinator>();

    private readonly MailClassificationInputBuilder _inputBuilder = new(messageResolver);
    private readonly ConcurrentDictionary<Guid, MailIntelligenceJobSnapshot> _snapshots = new();
    private readonly ConcurrentDictionary<string, Task> _singleMessageRuns = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifecycle = new();

    public Task InitializeAsync()
    {
        messenger.Register<AccountSynchronizationCompleted>(this, static (recipient, message) =>
            _ = ((MailIntelligenceCoordinator)recipient).DrainSynchronizedQueueAsync(message.AccountId));
        messenger.Register<MailAddedMessage>(this, static (recipient, message) =>
            ((MailIntelligenceCoordinator)recipient).CaptureSynchronizedMails([message.AddedMail], message.Source));
        messenger.Register<BulkMailAddedMessage>(this, static (recipient, message) =>
            ((MailIntelligenceCoordinator)recipient).CaptureSynchronizedMails(message.AddedMails, message.Source));
        messenger.Register<AccountRemovedMessage>(this, static (recipient, message) =>
        {
            var coordinator = (MailIntelligenceCoordinator)recipient;
            coordinator._synchronizedQueues.TryRemove(message.Account.Id, out _);
            _ = coordinator.CancelAsync(message.Account.Id);
        });
        messenger.Register<IntelligenceAccessChanged>(this, static (recipient, message) =>
            ((MailIntelligenceCoordinator)recipient).AccessChanged(message.Available));
        messenger.Register<MailSortingStateChanged>(this, static (recipient, message) =>
            ((MailIntelligenceCoordinator)recipient).SortingStateChanged(message.State));

        Volatile.Write(ref _automaticSorting, sorting.CanSortAutomatically ? 1 : 0);
        if (Volatile.Read(ref _automaticSorting) == 1 && sorting.WaitingSinceUtc is not null)
        {
            // New mail that waited when the app last closed is sorted now, as long as it is still recent.
            _ = CatchUpAsync();
        }

        return Task.CompletedTask;
    }

    private void AccessChanged(IntelligenceFeatures available)
    {
        if (available.HasFlag(IntelligenceFeatures.Classification))
        {
            // Mails that arrived while classification was not available were held back.
            DrainAllSynchronizedQueues();
        }
        else
        {
            // Mail held while sorting was set up but paused is dropped with the agreement: none of it may go later.
            _synchronizedQueues.Clear();
            _ = jobRegistry.CancelAllAndWaitAsync();
        }
    }

    // ---- runs ----------------------------------------------------------------------

    public async Task<MailSortingEstimate> EstimateAsync(
        Guid localMailAccountId,
        IReadOnlyCollection<string> remoteMessageIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(remoteMessageIds);
        var distinct = remoteMessageIds.Distinct(StringComparer.Ordinal).ToArray();
        var processed = distinct.Length == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : await store.GetProcessedMessageIdsAsync(localMailAccountId, distinct, cancellationToken).ConfigureAwait(false);
        var alreadySorted = distinct.Count(processed.Contains);
        return new MailSortingEstimate(distinct.Length - alreadySorted, alreadySorted, sorting.State.RemainingThisMonth);
    }

    public Task StartProcessingAsync(
        Guid localMailAccountId,
        IReadOnlyCollection<string> remoteMessageIds,
        CancellationToken cancellationToken = default)
    {
        ThrowIfUnavailable();
        ArgumentNullException.ThrowIfNull(remoteMessageIds);
        if (remoteMessageIds.Count > 0)
        {
            sorting.UserActed();
            // A run already going for this account wins.
            jobRegistry.TryStart(localMailAccountId, token => RunAsync(localMailAccountId, remoteMessageIds, automatic: false, token), out _);
        }

        return Task.CompletedTask;
    }

    private async Task RunAsync(Guid localMailAccountId, IReadOnlyCollection<string> remoteMessageIds, bool automatic, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifecycle.Token);
        cancellationToken = linked.Token;

        var run = new MailIntelligenceRun(localMailAccountId, remoteMessageIds.Count);
        Publish(run, force: true);

        try
        {
            var account = await accountService.GetAccountAsync(localMailAccountId).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The account no longer exists.");

            // Messages already processed at the current hash are not sent again.
            var alreadyProcessed = await store
                .GetProcessedMessageIdsAsync(localMailAccountId, remoteMessageIds, cancellationToken)
                .ConfigureAwait(false);
            var byId = await GetCandidatesByIdAsync(account.Id, cancellationToken).ConfigureAwait(false);
            var pending = remoteMessageIds
                .Where(id => !alreadyProcessed.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .Where(id => !automatic || (byId.TryGetValue(id, out var candidate) && sorting.IsNewMail(candidate.ReceivedAt.AsStoredUtc())))
                .ToArray();

            run.SetSelected(pending.Length);
            Publish(run, force: true);

            var language = CurrentLanguage;
            string? stopReason = null;
            var chunks = pending.Chunk(BatchSize).ToArray();
            for (var index = 0; index < chunks.Length; index++)
            {
                var chunk = chunks[index];
                if (SortingStops(automatic) is { } reason)
                {
                    stopReason = reason;
                    if (automatic)
                        NoteWaiting(chunks.Skip(index).SelectMany(static ids => ids), byId);
                    break;
                }

                var candidates = chunk
                    .Select(id => byId.GetValueOrDefault(id))
                    .OfType<IntelligenceMessageCandidate>()
                    .ToArray();
                var inputs = await _inputBuilder.PrepareAsync(account, candidates, cancellationToken).ConfigureAwait(false);

                // A message without a readable body is not sent and does not count toward the progress.
                run.Skip(chunk.Length - inputs.Count);
                if (inputs.Count == 0)
                {
                    continue;
                }

                var (stored, unsent) = await ClassifyAndStoreAsync(account.Id, inputs, language, cancellationToken).ConfigureAwait(false);
                run.BatchDone(stored, inputs.Count - stored.Count);
                FlushMetadata(run);
                Publish(run);

                if (unsent.Count > 0)
                {
                    stopReason = sorting.State.StatusText;
                    if (automatic)
                        NoteWaiting(unsent.Concat(chunks.Skip(index + 1).SelectMany(static ids => ids)), byId);
                    break;
                }
            }

            if (stopReason is null)
            {
                run.Finish(MailIntelligenceJobStatus.Completed, null);
            }
            else
            {
                run.Finish(MailIntelligenceJobStatus.Failed, stopReason);
            }

            Logger.Information(
                "Intelligence run ({Origin}): {Selected} selected, {Processed} classified, {Failed} failures, {Stopped}",
                automatic ? "automatic" : "requested", run.Selected, run.Processed, run.Failed, stopReason is null ? "finished" : "stopped by a pause");
        }
        catch (OperationCanceledException)
        {
            run.Finish(MailIntelligenceJobStatus.Cancelled, null);
        }
        catch (IntelligenceNotConfiguredException)
        {
            run.Finish(MailIntelligenceJobStatus.Failed, Translator.Intelligence_NotConfigured);
        }
        catch (Exception exception)
        {
            Logger.Warning("An intelligence run failed: {Error}", exception.GetType().Name);
            run.Finish(MailIntelligenceJobStatus.Failed, Translator.Intelligence_RequestFailed);
        }
        finally
        {
            FlushMetadata(run);
            Publish(run, force: true);
        }
    }

    /// <summary>
    /// Why the next batch must not be sent: an automatic run stops at any pause, a requested one at the monthly ceiling
    /// (other pauses were ended when the user started it; a pause the run itself causes stops it through its unsent mail).
    /// </summary>
    private string? SortingStops(bool automatic)
    {
        var state = sorting.State;
        if (!state.IsClassificationAvailable)
            return Translator.Intelligence_NotConfigured;

        return state.IsPaused && (automatic || state.PauseReason == MailSortingPauseReason.MonthlyLimit) ? state.StatusText : null;
    }

    /// <summary>
    /// Classifies one batch and stores the results whose content hash matches what was sent. Returns the remote ids
    /// that got a classification, and those that could not be sent now.
    /// </summary>
    private async Task<(IReadOnlyList<string> Stored, IReadOnlyList<string> Unsent)> ClassifyAndStoreAsync(
        Guid localAccountId,
        IReadOnlyList<MailClassificationInput> inputs,
        string language,
        CancellationToken cancellationToken)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            hashes.TryAdd(input.RemoteMessageId, input.ContentHash);
        }

        var outcome = await classifier.ClassifyAsync(inputs, language, cancellationToken).ConfigureAwait(false);
        var accepted = outcome.Results
            .Where(result => hashes.TryGetValue(result.Classification.Key.RemoteMessageId, out var hash) &&
                             string.Equals(hash, result.Classification.Key.ContentHash, StringComparison.Ordinal))
            .Select(static result => result.Enrichment is { } enrichment && enrichment.Key != result.Classification.Key
                ? result with { Enrichment = null }
                : result)
            .ToArray();

        await store.ImportAsync(localAccountId, accepted, cancellationToken).ConfigureAwait(false);
        return (accepted.Select(static result => result.Classification.Key.RemoteMessageId).ToList(), outcome.Unsent);
    }

    private async Task<Dictionary<string, IntelligenceMessageCandidate>> GetCandidatesByIdAsync(
        Guid localAccountId, CancellationToken cancellationToken)
    {
        var candidates = await messageResolver.GetCandidatesAsync(localAccountId, cancellationToken: cancellationToken).ConfigureAwait(false);
        var byId = new Dictionary<string, IntelligenceMessageCandidate>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            byId.TryAdd(candidate.RemoteMessageId, candidate);
        }

        return byId;
    }

    // ---- single message ------------------------------------------------------------

    public async Task ProcessMessageAsync(Guid localMailAccountId, string mailUniqueId, CancellationToken cancellationToken = default)
    {
        ThrowIfUnavailable();
        var key = $"{localMailAccountId:D}|{mailUniqueId}";

        // Repeated clicks join the run in flight instead of doing the work twice.
        var run = _singleMessageRuns.GetOrAdd(key, _ => ProcessSingleAsync(localMailAccountId, mailUniqueId, cancellationToken));
        try
        {
            await run.ConfigureAwait(false);
        }
        finally
        {
            _singleMessageRuns.TryRemove(key, out _);
        }
    }

    private async Task ProcessSingleAsync(Guid localMailAccountId, string mailUniqueId, CancellationToken cancellationToken)
    {
        var account = await accountService.GetAccountAsync(localMailAccountId).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The account no longer exists.");
        var candidate = await messageResolver.FindCandidateAsync(localMailAccountId, mailUniqueId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The message is not available for processing.");

        // The user asked for this one mail: it goes even while automatic sorting is paused, but it does not end the
        // pause, which would send everything that waits in the background. Only the ceiling stops it.
        if (sorting.State is { IsPaused: true, PauseReason: MailSortingPauseReason.MonthlyLimit } limited)
            throw new MailSortingPausedException(limited);

        var input = await _inputBuilder.PrepareOneAsync(account, candidate, cancellationToken).ConfigureAwait(false);
        var (stored, unsent) = await ClassifyAndStoreAsync(localMailAccountId, [input], CurrentLanguage, cancellationToken).ConfigureAwait(false);
        if (stored.Count > 0)
        {
            messenger.Send(new IntelligenceMetadataChanged(
                localMailAccountId, new HashSet<string>(stored, StringComparer.Ordinal), IntelligenceMetadataChangeScope.Messages));
            return;
        }

        if (unsent.Count > 0)
            throw new MailSortingPausedException(sorting.State);

        // Sent, but the answer for this mail could not be read (or the server refused it): say so instead of nothing.
        throw new MailSortingAnswerUnreadableException(string.Format(Translator.MailSorting_SingleUnreadableFormat, sorting.State.ProviderName));
    }

    // ---- run control and state -----------------------------------------------------

    public async Task CancelAsync(Guid localMailAccountId, CancellationToken cancellationToken = default)
    {
        var wasRunning = jobRegistry.IsRunning(localMailAccountId);
        await jobRegistry.CancelAndWaitAsync(localMailAccountId).ConfigureAwait(false);
        if (!wasRunning)
        {
            SetSnapshot(GetJobSnapshot(localMailAccountId) with { Status = MailIntelligenceJobStatus.Cancelled });
        }
    }

    public MailIntelligenceJobSnapshot GetJobSnapshot(Guid localMailAccountId)
        => _snapshots.TryGetValue(localMailAccountId, out var snapshot)
            ? snapshot
            : MailIntelligenceJobSnapshot.Idle(localMailAccountId);

    public async Task<MailIntelligenceAccountState> GetStateAsync(Guid localMailAccountId, CancellationToken cancellationToken = default)
    {
        var account = await accountService.GetAccountAsync(localMailAccountId).ConfigureAwait(false);
        if (account is null)
        {
            return MailIntelligenceAccountState.Empty;
        }

        var candidates = await messageResolver.GetCandidatesAsync(localMailAccountId, cancellationToken: cancellationToken).ConfigureAwait(false);
        var remoteIds = candidates.Select(static candidate => candidate.RemoteMessageId).ToArray();
        var processed = await store.GetProcessedMessageIdsAsync(localMailAccountId, remoteIds, cancellationToken).ConfigureAwait(false);

        return new MailIntelligenceAccountState(
            account.Preferences?.IsSemanticIndexingEnabled == true,
            processed.Count,
            Math.Max(0, remoteIds.Length - processed.Count),
            remoteIds.Length > 0,
            jobRegistry.IsRunning(localMailAccountId));
    }

    public async Task<MailMessageIntelligenceState> GetMessageStateAsync(
        Guid localMailAccountId, string mailUniqueId, CancellationToken cancellationToken = default)
    {
        var candidate = await messageResolver.FindCandidateAsync(localMailAccountId, mailUniqueId, cancellationToken).ConfigureAwait(false);
        if (candidate is null)
        {
            return MailMessageIntelligenceState.Unsupported;
        }

        var artifacts = await store
            .GetClassificationArtifactsAsync(localMailAccountId, [candidate.RemoteMessageId], cancellationToken)
            .ConfigureAwait(false);
        if (artifacts.TryGetValue(candidate.RemoteMessageId, out var artifact) && !artifact.IsLocalOnly)
        {
            return MailMessageIntelligenceState.Processed;
        }

        return _singleMessageRuns.ContainsKey($"{localMailAccountId:D}|{mailUniqueId}")
            ? MailMessageIntelligenceState.Processing
            : MailMessageIntelligenceState.NotProcessed;
    }

    public async Task DeleteLocalIntelligenceAsync(Guid localMailAccountId, CancellationToken cancellationToken = default)
    {
        await store.DeleteAccountAsync(localMailAccountId, cancellationToken).ConfigureAwait(false);
        messenger.Send(new IntelligenceMetadataChanged(
            localMailAccountId, new HashSet<string>(StringComparer.Ordinal), IntelligenceMetadataChangeScope.MailboxReset));
    }

    // ---- helpers -------------------------------------------------------------------

    private string CurrentLanguage => translationService.CurrentLanguageModel?.Code ?? "en-US";

    private void ThrowIfUnavailable()
    {
        if (_lifecycle.IsCancellationRequested || !access.IsAvailable(IntelligenceFeatures.Classification))
        {
            throw new IntelligenceNotConfiguredException();
        }
    }

    private void Publish(MailIntelligenceRun run, bool force = false)
    {
        if (run.TryTakeSnapshot(force, ProgressPublishInterval) is { } snapshot)
        {
            SetSnapshot(snapshot);
        }
    }

    private void SetSnapshot(MailIntelligenceJobSnapshot snapshot)
    {
        _snapshots[snapshot.LocalAccountId] = snapshot;
        messenger.Send(new MailIntelligenceJobChanged(snapshot.LocalAccountId, snapshot));
    }

    private void FlushMetadata(MailIntelligenceRun run)
    {
        var changed = run.TakeChangedMessages();
        if (changed.Count > 0)
        {
            messenger.Send(new IntelligenceMetadataChanged(run.AccountId, changed, IntelligenceMetadataChangeScope.Messages));
        }
    }

    public async ValueTask DisposeAsync()
    {
        messenger.UnregisterAll(this);
        await _lifecycle.CancelAsync().ConfigureAwait(false);

        try
        {
            await jobRegistry.CancelAllAndWaitAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _lifecycle.Dispose();
    }
}
