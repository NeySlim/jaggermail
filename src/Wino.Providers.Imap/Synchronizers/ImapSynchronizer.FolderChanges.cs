using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Imap;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.Synchronization;
using Wino.Core.Domain.Messaging.Server;
using Wino.Providers.Imap.Integration;

namespace Wino.Providers.Imap.Synchronizers;

/// <summary>
/// Mail that a server rule files outside the Inbox: the folders IDLE does not watch are compared by their STATUS, and
/// watched live through NOTIFY (RFC 5465) where the server has it.
/// </summary>
public partial class ImapSynchronizer
{
    // From this many folders on, one LIST-STATUS (RFC 5819) round trip costs less than a STATUS for each.
    private const int ListStatusThreshold = 4;

    private const StatusItems ComparedStatusItems = StatusItems.UidValidity | StatusItems.UidNext | StatusItems.Count | StatusItems.Unread;

    // In memory only: the first check in a process synchronizes every folder once.
    private readonly ConcurrentDictionary<Guid, RemoteFolderState> _synchronizedFolderStates = new();

    private readonly HashSet<Guid> _idleChangedFolderIds = [];
    private bool _idleFolderCheckPending;

    // The folders the IDLE connection was last asked to watch, null while it watches none.
    private volatile IReadOnlySet<Guid> _watchedFolderIds;

    private readonly record struct RemoteFolderState(uint UidValidity, uint UidNext, int Count, int Unread, ulong HighestModSeq)
    {
        public static RemoteFolderState Read(IMailFolder folder)
            => new(folder.UidValidity, folder.UidNext?.Id ?? 0, folder.Count, folder.Unread, folder.HighestModSeq);
    }

    /// <summary>
    /// Adds the enabled folders whose state on the server differs from the one last synchronized. Returns the states read,
    /// which become the synchronized ones only once their folder is. A failed check adds nothing: the next one, or the
    /// next full pass, finds the change.
    /// </summary>
    private async Task<Dictionary<Guid, RemoteFolderState>> AddChangedFoldersAsync(List<MailItemFolder> folders, CancellationToken cancellationToken)
    {
        var states = new Dictionary<Guid, RemoteFolderState>();
        var included = folders.Select(folder => folder.Id).ToHashSet();
        var candidates = (await GetWatchableFoldersAsync().ConfigureAwait(false)).Where(folder => !included.Contains(folder.Id)).ToList();
        if (candidates.Count == 0) return states;

        IImapClient client = null;
        var isFaulted = true;
        try
        {
            client = await _clientPool.RentForReadAsync(cancellationToken, purpose: "FolderCheck").ConfigureAwait(false);

            var items = ComparedStatusItems;
            if (client.Capabilities.HasFlag(ImapCapabilities.CondStore)) items |= StatusItems.HighestModSeq;

            var listed = new Dictionary<string, IMailFolder>(StringComparer.Ordinal);
            if (candidates.Count >= ListStatusThreshold && client.Capabilities.HasFlag(ImapCapabilities.ListStatus))
            {
                foreach (var personalNamespace in client.PersonalNamespaces)
                    foreach (var remote in await client.GetFoldersAsync(personalNamespace, items, false, cancellationToken).ConfigureAwait(false))
                        listed[remote.FullName] = remote;
            }

            foreach (var candidate in candidates)
            {
                try
                {
                    if (!listed.TryGetValue(candidate.RemoteFolderId, out var remote))
                    {
                        remote = await client.GetFolderAsync(candidate.RemoteFolderId, cancellationToken).ConfigureAwait(false);
                        await remote.StatusAsync(items, cancellationToken).ConfigureAwait(false);
                    }

                    var state = RemoteFolderState.Read(remote);
                    if (_synchronizedFolderStates.TryGetValue(candidate.Id, out var known) && known == state) continue;

                    states[candidate.Id] = state;
                    folders.Add(candidate);
                }
                catch (Exception ex) when (ex is FolderNotFoundException or ImapCommandException)
                {
                    _logger.Debug(ex, "The state of folder {FolderId} could not be read.", candidate.Id);
                }
            }

            isFaulted = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && (ex is ImapCommandException || ImapClientPool.IsConnectionFailure(ex)))
        {
            _logger.Information("The folders of {AccountName} could not be checked for changes: {Message}", Account.Name, ex.Message);
        }
        finally
        {
            if (client != null) _clientPool.Release(client, destroyClient: isFaulted);
        }

        return states;
    }

    private async Task<List<MailItemFolder>> GetWatchableFoldersAsync()
    {
        var enabled = await _imapChangeProcessor.GetSynchronizationFoldersAsync(new MailSynchronizationOptions
        {
            AccountId = Account.Id,
            Type = MailSynchronizationType.FullFolders
        }).ConfigureAwait(false);

        return enabled.Where(folder => folder.SpecialFolderType != SpecialFolderType.Inbox && !string.IsNullOrEmpty(folder.RemoteFolderId)).ToList();
    }

    /// <summary>
    /// The folders beside the Inbox that the IDLE connection watches with NOTIFY. Used by the IDLE loop only, between two
    /// IDLE commands.
    /// </summary>
    private sealed class FolderWatch(Action<Guid> changed)
    {
        private readonly Dictionary<IMailFolder, Guid> _folders = [];

        public bool IsActive => _folders.Count > 0;

        public void Add(IMailFolder remote, Guid folderId)
        {
            if (!_folders.TryAdd(remote, folderId)) return;
            remote.CountChanged += FolderChanged;
            remote.UnreadChanged += FolderChanged;
            remote.UidNextChanged += FolderChanged;
            remote.HighestModSeqChanged += FolderChanged;
        }

        public void Clear()
        {
            foreach (var remote in _folders.Keys)
            {
                remote.CountChanged -= FolderChanged;
                remote.UnreadChanged -= FolderChanged;
                remote.UidNextChanged -= FolderChanged;
                remote.HighestModSeqChanged -= FolderChanged;
            }
            _folders.Clear();
        }

        private void FolderChanged(object sender, EventArgs e)
        {
            if (sender is IMailFolder remote && _folders.TryGetValue(remote, out var folderId)) changed(folderId);
        }
    }

    /// <summary>
    /// Watches the enabled folders on the IDLE connection. False when the server cannot, and the timer checks them
    /// instead. The Inbox stays the selected folder with the events IDLE reports by itself, which NOTIFY replaces.
    /// </summary>
    private async Task<bool> WatchFoldersAsync(IImapClient client, FolderWatch watch, CancellationToken cancellationToken)
    {
        if (!client.Capabilities.HasFlag(ImapCapabilities.Notify)) return false;

        var folders = await GetWatchableFoldersAsync().ConfigureAwait(false);
        var folderIds = folders.Select(folder => folder.Id).ToHashSet();
        if (_watchedFolderIds?.SetEquals(folderIds) == true) return true;

        var wasActive = watch.IsActive;
        watch.Clear();
        _watchedFolderIds = null;

        try
        {
            var remotes = new List<IMailFolder>();
            foreach (var folder in folders)
            {
                try
                {
                    var remote = await client.GetFolderAsync(folder.RemoteFolderId, cancellationToken).ConfigureAwait(false);
                    remotes.Add(remote);
                    watch.Add(remote, folder.Id);
                }
                catch (FolderNotFoundException)
                {
                    // Deleted on the server; the next full pass removes it here.
                }
            }

            if (remotes.Count == 0)
            {
                if (wasActive) await client.DisableNotifyAsync(cancellationToken).ConfigureAwait(false);
                _watchedFolderIds = folderIds;
                return true;
            }

            ImapEvent[] events = [new ImapEvent.MessageNew(), ImapEvent.MessageExpunge, ImapEvent.FlagChange];
            await client.NotifyAsync(false,
            [
                new ImapEventGroup(ImapMailboxFilter.Selected, events),
                new ImapEventGroup(new ImapMailboxFilter.Mailboxes(remotes), events)
            ], cancellationToken).ConfigureAwait(false);

            _watchedFolderIds = folderIds;

            // What changed between the last pass and this command is not reported.
            RequestIdleFolderCheck();
            return true;
        }
        catch (Exception ex) when (ex is ImapCommandException or NotSupportedException)
        {
            watch.Clear();
            _logger.Information("IMAP NOTIFY was rejected for {AccountName}; its folders are checked on the timer. {Message}", Account.Name, ex.Message);
            return false;
        }
    }

    /// <summary>Ends the current IDLE command when the folders to watch changed, so that the loop watches the new ones.</summary>
    private async Task RefreshFolderWatchAsync()
    {
        if (_watchedFolderIds is not { } watched) return;

        var folders = await GetWatchableFoldersAsync().ConfigureAwait(false);
        if (watched.SetEquals(folders.Select(folder => folder.Id))) return;

        lock (_idleDoneLock) _idleDoneCancellationTokenSource?.Cancel();
    }

    private void RequestIdleFolderSynchronization(Guid folderId)
    {
        lock (_idleDebounceLock) _idleChangedFolderIds.Add(folderId);
        RequestIdleSynchronization();
    }

    private void RequestIdleFolderCheck()
    {
        lock (_idleDebounceLock) _idleFolderCheckPending = true;
        RequestIdleSynchronization();
    }

    /// <summary>The folder pass for what IDLE reported beside the Inbox, or null. Called under the debounce lock.</summary>
    private MailSynchronizationOptions TakeIdleFolderSynchronization()
    {
        if (_idleChangedFolderIds.Count == 0 && !_idleFolderCheckPending) return null;

        var options = new MailSynchronizationOptions
        {
            AccountId = Account.Id,
            Type = MailSynchronizationType.CustomFolders,
            SynchronizationFolderIds = [.. _idleChangedFolderIds],
            ExcludeMustHaveFolders = true,
            IncludeChangedFolders = _idleFolderCheckPending
        };
        _idleChangedFolderIds.Clear();
        _idleFolderCheckPending = false;
        return options;
    }
}
