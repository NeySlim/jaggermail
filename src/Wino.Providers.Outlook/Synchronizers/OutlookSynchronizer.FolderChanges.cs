using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Abstractions;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.Synchronization;

namespace Wino.Providers.Outlook.Synchronizers;

/// <summary>
/// Mail that a rule files outside the Inbox: the item counts of the account's own enabled folders are read in Graph
/// batches, and only the folders whose counts moved run their delta. Shared mailboxes keep their own polling rules.
/// </summary>
public partial class OutlookSynchronizer
{
    private const int FolderStateBatchSize = 20;

    // In memory only: the first check in a process synchronizes every folder once.
    private readonly ConcurrentDictionary<Guid, RemoteFolderState> _synchronizedFolderStates = new();

    private readonly record struct RemoteFolderState(int TotalItemCount, int UnreadItemCount);

    /// <summary>
    /// Adds the enabled folders whose counts on the server differ from the ones last synchronized. Returns the counts
    /// read, which become the synchronized ones only once their folder is. A folder whose request fails, throttled ones
    /// included, waits for the next check or the next full pass.
    /// </summary>
    private async Task<Dictionary<Guid, RemoteFolderState>> AddChangedFoldersAsync(List<MailItemFolder> folders, CancellationToken cancellationToken)
    {
        var states = new Dictionary<Guid, RemoteFolderState>();
        var included = folders.Select(folder => folder.Id).ToHashSet();
        var enabled = await _outlookChangeProcessor.GetSynchronizationFoldersAsync(new MailSynchronizationOptions
        {
            AccountId = Account.Id,
            Type = MailSynchronizationType.FullFolders
        }).ConfigureAwait(false);

        var candidates = enabled
            .Where(folder => !folder.IsInSharedMailbox && !included.Contains(folder.Id) && !string.IsNullOrEmpty(folder.RemoteFolderId))
            .ToList();

        foreach (var batch in candidates.Chunk(FolderStateBatchSize))
        {
            try
            {
                var content = new BatchRequestContentCollection(_graphClient);
                var foldersByRequestId = new Dictionary<string, MailItemFolder>();
                foreach (var folder in batch)
                    foldersByRequestId[await content.AddBatchRequestStepAsync(CreateFolderStateRequest(folder.RemoteFolderId)).ConfigureAwait(false)] = folder;

                var response = await _graphClient.Batch.PostAsync(content, cancellationToken).ConfigureAwait(false);

                foreach (var (requestId, folder) in foldersByRequestId)
                {
                    MailFolder remote;
                    try
                    {
                        remote = await response.GetResponseByIdAsync<MailFolder>(requestId).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is ApiException or ServiceException)
                    {
                        _logger.Debug(ex, "The state of Outlook folder {FolderId} could not be read.", folder.Id);
                        continue;
                    }

                    if (remote is not { TotalItemCount: { } total, UnreadItemCount: { } unread }) continue;

                    var state = new RemoteFolderState(total, unread);
                    if (_synchronizedFolderStates.TryGetValue(folder.Id, out var known) && known == state) continue;

                    states[folder.Id] = state;
                    folders.Add(folder);
                }
            }
            catch (Exception ex) when (ex is ApiException or ServiceException or System.Net.Http.HttpRequestException)
            {
                _logger.Information("The folders of {Name} could not be checked for changes: {Message}", Account.Name, ex.Message);
                break;
            }
        }

        return states;
    }

    internal RequestInformation CreateFolderStateRequest(string remoteFolderId)
        => _graphClient.Me.MailFolders[remoteFolderId].ToGetRequestInformation(config =>
            config.QueryParameters.Select = ["id", "totalItemCount", "unreadItemCount"]);
}
