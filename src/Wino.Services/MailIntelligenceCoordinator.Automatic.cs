#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Extensions;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.SemanticIndexing;

namespace Wino.Services;

/// <summary>
/// "New mail: Automatic": mails the server delivered are queued and classified after each synchronization, as long as they
/// are new mail for sorting (<see cref="Intelligence.MailSortingService.IsNewMail"/>). While sorting is paused new mail is
/// noted as waiting; when it resumes, a catch-up sends what waited, also after a restart.
/// </summary>
public sealed partial class MailIntelligenceCoordinator
{
    /// <summary>
    /// Bound on a queue that cannot drain (automatic sorting paused). The oldest capture gives way; a manual run
    /// still finds those messages because they never got an artifact.
    /// </summary>
    private const int MaxQueuedCapturesPerAccount = 10_000;

    /// <summary>
    /// Mails the server delivered since the last drain, per account and keyed by remote message id and folder. Kept
    /// while automatic sorting is paused so the messages are not lost; dropped when the agreement ends.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, OrderedDictionary<string, SynchronizedMailCapture>> _synchronizedQueues = new();

    /// <summary>1 while automatic sorting may send (chosen, agreed, not paused, under the ceiling).</summary>
    private int _automaticSorting;

    private int _catchingUp;

    public async Task<IReadOnlySet<string>> GetAutomaticallyProcessedAsync(
        Guid localMailAccountId,
        IReadOnlyCollection<SynchronizedMailCapture> captures,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (captures.Count == 0 ||
                !CanSubmitAutomatically ||
                !await localIntelligenceService.ShouldAutomaticallyProcessAsync(localMailAccountId, cancellationToken).ConfigureAwait(false))
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }

            var account = await accountService.GetAccountAsync(localMailAccountId).ConfigureAwait(false);
            return account is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : AutomaticIndexingSelection.Select(account.Preferences, captures.Where(capture => sorting.IsNewMail(capture.ReceivedUtc))).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Warning(ex, "Could not decide which mails Intelligence processes automatically.");
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private bool CanSubmitAutomatically
        => !_lifecycle.IsCancellationRequested && access.IsAvailable(IntelligenceFeatures.Classification) && sorting.CanSortAutomatically;

    private void CaptureSynchronizedMails(IEnumerable<MailCopy> mails, EntityUpdateSource source)
    {
        // Nothing is held while sorting is not set up and agreed to: mail from that time is never new mail for it.
        if (source != EntityUpdateSource.Server || !access.IsAvailable(IntelligenceFeatures.Classification))
        {
            return;
        }

        foreach (var mail in mails)
        {
            var accountId = mail.AssignedAccount?.Id;
            var capture = AutomaticIndexingSelection.TryCapture(mail);
            if (accountId is null || capture is null)
            {
                continue;
            }

            var queue = _synchronizedQueues.GetOrAdd(accountId.Value, static _ => new OrderedDictionary<string, SynchronizedMailCapture>(StringComparer.Ordinal));
            lock (queue)
            {
                Enqueue(queue, capture);
            }

            // The queue lives in memory only: new mail that arrives during a pause is also noted on the device, so the
            // catch-up finds it after a restart.
            if (capture.ReceivedUtc is { } received && sorting.State.IsPaused && sorting.IsNewMail(received))
                sorting.NoteWaiting(received);
        }
    }

    /// <summary>
    /// Adds a capture under the queue's lock. Every folder copy of a message is kept, because which folders it sits in
    /// decides whether it is included; the selection dedupes by message. The oldest capture gives way at the bound.
    /// </summary>
    private static void Enqueue(OrderedDictionary<string, SynchronizedMailCapture> queue, SynchronizedMailCapture capture)
    {
        if (!queue.TryAdd($"{capture.RemoteMessageId}\u001f{capture.RemoteFolderId}", capture))
        {
            return;
        }

        while (queue.Count > MaxQueuedCapturesPerAccount)
        {
            queue.RemoveAt(0);
        }
    }

    private void DrainAllSynchronizedQueues()
    {
        foreach (var accountId in _synchronizedQueues.Keys)
        {
            _ = DrainSynchronizedQueueAsync(accountId);
        }
    }

    /// <summary>
    /// Sends the captured mails of one account as a run. When a run for the account is already going, the captures are
    /// put back and sent once it ends. While classification is not available they stay queued. Only the user turning
    /// the setting off discards them.
    /// </summary>
    private async Task DrainSynchronizedQueueAsync(Guid accountId)
    {
        try
        {
            while (CanSubmitAutomatically)
            {
                if (!_synchronizedQueues.TryGetValue(accountId, out var queue))
                {
                    return;
                }

                if (!await localIntelligenceService.ShouldAutomaticallyProcessAsync(accountId, _lifecycle.Token).ConfigureAwait(false))
                {
                    _synchronizedQueues.TryRemove(accountId, out _);
                    return;
                }

                SynchronizedMailCapture[] captured;
                lock (queue)
                {
                    captured = [.. queue.Values];
                    queue.Clear();
                }

                if (captured.Length == 0)
                {
                    return;
                }

                var account = await accountService.GetAccountAsync(accountId).ConfigureAwait(false);
                if (account is null)
                {
                    _synchronizedQueues.TryRemove(accountId, out _);
                    return;
                }

                var remoteMessageIds = AutomaticIndexingSelection.Select(account.Preferences, captured.Where(capture => sorting.IsNewMail(capture.ReceivedUtc)));
                if (remoteMessageIds.Count == 0)
                {
                    // Nothing landed in an included folder. Loop once more in case captures arrived meanwhile; an
                    // empty queue ends it.
                    continue;
                }

                if (jobRegistry.TryStart(accountId, token => RunAsync(accountId, remoteMessageIds, automatic: true, token), out var running))
                {
                    return;
                }

                lock (queue)
                {
                    foreach (var capture in captured)
                    {
                        Enqueue(queue, capture);
                    }
                }

                await running.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Intelligence must never break mail synchronization. The captures that were taken are gone; the next
            // manual run still finds the messages without artifacts.
            Logger.Warning(ex, "Automatic intelligence processing failed.");
        }
    }

    // ---- pauses and catch-up -------------------------------------------------------

    private void SortingStateChanged(MailSortingState state)
    {
        var now = sorting.CanSortAutomatically ? 1 : 0;
        if (Interlocked.Exchange(ref _automaticSorting, now) == now || now == 0)
            return;

        // Sorting may send again (agreed, resumed, or a new month): what waited goes now.
        DrainAllSynchronizedQueues();
        _ = CatchUpAsync();
    }

    /// <summary>Notes the arrival time of mail an automatic run could not send, so the catch-up after the pause sends it.</summary>
    private void NoteWaiting(IEnumerable<string> remoteMessageIds, IReadOnlyDictionary<string, IntelligenceMessageCandidate> byId)
    {
        DateTime? oldest = null;
        foreach (var id in remoteMessageIds)
        {
            if (byId.TryGetValue(id, out var candidate))
            {
                var received = candidate.ReceivedAt.AsStoredUtc();
                if (oldest is null || received < oldest)
                    oldest = received;
            }
        }

        if (oldest is { } at)
            sorting.NoteWaiting(at);
    }

    /// <summary>
    /// Sends the new mail that waited during a pause, for every account that sorts new mail: mail stored since the oldest
    /// waiting arrival, in an included folder, still new for sorting and not sorted yet. Clears the waiting mark once
    /// every account was sent without a new pause.
    /// </summary>
    private async Task CatchUpAsync()
    {
        if (Interlocked.Exchange(ref _catchingUp, 1) == 1)
            return;

        try
        {
            if (sorting.WaitingSinceUtc is not { } since)
                return;

            var startedAt = sorting.Time.GetUtcNow();
            var sent = 0;
            foreach (var account in await accountService.GetAccountsAsync().ConfigureAwait(false))
            {
                if (!CanSubmitAutomatically)
                    return;
                if (!await localIntelligenceService.ShouldAutomaticallyProcessAsync(account.Id, _lifecycle.Token).ConfigureAwait(false))
                    continue;

                var candidates = await messageResolver.GetCandidatesAsync(account.Id, since, _lifecycle.Token).ConfigureAwait(false);
                var recent = candidates.Where(candidate => !candidate.IsOutgoing && sorting.IsNewMail(candidate.ReceivedAt.AsStoredUtc())).ToList();
                if (recent.Count == 0)
                    continue;

                var folders = (await folderService.GetFoldersAsync(account.Id).ConfigureAwait(false))
                    .Where(static folder => !string.IsNullOrEmpty(folder.RemoteFolderId))
                    .GroupBy(static folder => folder.RemoteFolderId, StringComparer.Ordinal)
                    .ToDictionary(static group => group.Key, static group => group.First().SpecialFolderType, StringComparer.Ordinal);
                var captures = recent
                    .SelectMany(candidate => candidate.RemoteFolderIds.Select(folderId =>
                        AutomaticIndexingSelection.TryCapture(candidate.RemoteMessageId, folderId,
                            folders.TryGetValue(folderId, out var type) ? type : SpecialFolderType.Other, candidate.ReceivedAt)))
                    .OfType<SynchronizedMailCapture>();
                var ids = AutomaticIndexingSelection.Select(account.Preferences, captures);
                if (ids.Count == 0)
                    continue;

                sent += ids.Count;
                if (!jobRegistry.TryStart(account.Id, token => RunAsync(account.Id, ids, automatic: true, token), out var running))
                {
                    // A run already going for the account: the catch-up waits for it and tries once more.
                    await running.ConfigureAwait(false);
                    jobRegistry.TryStart(account.Id, token => RunAsync(account.Id, ids, automatic: true, token), out running);
                }

                await running.ConfigureAwait(false);
            }

            if (CanSubmitAutomatically)
            {
                sorting.ClearWaiting(startedAt);
                Logger.Information("Sorting catch-up after a pause: {Count} waiting messages handed over", sent);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Logger.Warning("The sorting catch-up after a pause failed: {Error}", ex.GetType().Name);
        }
        finally
        {
            Volatile.Write(ref _catchingUp, 0);
        }
    }
}
