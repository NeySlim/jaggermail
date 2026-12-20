using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.AdvancedSearch;
using Wino.Mail.Linux.Views.Mail;
using Wino.Platform.Linux.Desktop;
using Wino.Services.Interfaces;

namespace Wino.Mail.Linux.Infrastructure;

/// <summary>
/// Mail for the desktop's own search (GNOME Shell's overview, KRunner): the hits of the local full-content index, without Junk,
/// Deleted and Drafts. It gives nothing while the app is locked, and opening a result waits for the unlock.
/// </summary>
internal sealed class LinuxDesktopSearch(IServiceProvider services, Action<string?> present) : IDesktopSearchSource
{
    private const int MaximumResults = 10;
    private const int MinimumQueryLength = 3;
    private static readonly TimeSpan MailListWait = TimeSpan.FromSeconds(5);

    private readonly AppLockCoordinator _lock = services.GetRequiredService<AppLockCoordinator>();

    public static LinuxDesktopSearch Start(IServiceProvider services, Action<string?> present)
    {
        var search = new LinuxDesktopSearch(services, present);
        services.GetRequiredService<GnomeShellSearchProvider>().Start(search);
        services.GetRequiredService<KRunnerSearchProvider>().Start(search);
        return search;
    }

    public void Stop()
    {
        services.GetRequiredService<GnomeShellSearchProvider>().Stop();
        services.GetRequiredService<KRunnerSearchProvider>().Stop();
    }

    public async Task<IReadOnlyList<string>> SearchAsync(IReadOnlyList<string> terms, CancellationToken cancellationToken)
    {
        var query = Query(terms);
        if (query.Length < MinimumQueryLength || _lock.IsLocked || services.GetService<IAdvancedSearchService>() is not { } index) return [];

        var result = await index.SearchAsync(new AdvancedSearchRequest(query, [], MaximumResults * 3), cancellationToken).ConfigureAwait(false);
        if (result.Status != AdvancedSearchResultStatus.Ok || result.Hits.Count == 0) return [];

        var copies = (await ReadAsync([.. result.Hits.SelectMany(static hit => hit.UniqueIds)]).ConfigureAwait(false)).ToDictionary(static mail => mail.UniqueId);
        var hidden = await HiddenFoldersAsync(copies.Values).ConfigureAwait(false);
        List<string> ids = [];
        foreach (var hit in result.Hits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shown = hit.UniqueIds.Select(id => copies.GetValueOrDefault(id)).FirstOrDefault(mail => mail is not null && !hidden.Contains(mail.FolderId));
            if (shown is null) continue;
            ids.Add(shown.UniqueId.ToString("N"));
            if (ids.Count == MaximumResults) break;
        }
        return ids;
    }

    public async Task<IReadOnlyList<DesktopSearchResult>> DescribeAsync(IReadOnlyList<string> ids)
    {
        if (_lock.IsLocked) return [];
        List<Guid> wanted = [];
        foreach (var id in ids)
            if (Guid.TryParseExact(id, "N", out var uniqueId)) wanted.Add(uniqueId);
        var mails = await ReadAsync(wanted).ConfigureAwait(false);
        return [.. mails.Select(Describe)];
    }

    public void Activate(string id, string? activationToken)
    {
        if (!Guid.TryParseExact(id, "N", out var uniqueId)) return;
        present(activationToken);
        _ = RunAsync(() => services.GetRequiredService<INotificationResponseService>().OpenMailAsync(uniqueId), "open a search result");
    }

    public void OpenSearch(IReadOnlyList<string> terms)
    {
        var query = Query(terms);
        present(null);
        if (query.Length > 0) _ = RunAsync(() => SearchInMailAsync(query), "show a search in the mail list");
    }

    private async Task RunAsync(Func<Task> work, string purpose)
    {
        try
        {
            await _lock.WaitForUnlockAsync();
            await work();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Serilog.Log.Error(exception, "The desktop search could not {Purpose}.", purpose);
        }
    }

    // A mode switch shows the mail list a moment after the shell reports ready, so the list is awaited.
    private async Task SearchInMailAsync(string query)
    {
        var navigation = services.GetRequiredService<GtkNavigationService>();
        if (!await navigation.EnsureShellAsync(WinoApplicationMode.Mail)) return;
        var dispatcher = services.GetRequiredService<IDispatcher>();
        var deadline = DateTime.UtcNow + MailListWait;
        while (true)
        {
            Task? search = null;
            await dispatcher.ExecuteOnUIThread(() => search = (navigation.Shell?.SearchTarget as MailListView)?.SearchEverywhereAsync(query));
            if (search is not null)
            {
                await search;
                return;
            }
            if (DateTime.UtcNow > deadline) break;
            await Task.Delay(200);
        }
        Serilog.Log.Warning("The desktop search found no mail list to show its search in.");
    }

    private Task<List<MailCopy>> ReadAsync(IReadOnlyList<Guid> uniqueIds)
        => services.GetRequiredService<IMailService>().GetMailCopiesByUniqueIdsAsync(uniqueIds);

    private async Task<HashSet<Guid>> HiddenFoldersAsync(IEnumerable<MailCopy> mails)
    {
        var folders = services.GetRequiredService<IFolderService>();
        HashSet<Guid> hidden = [];
        foreach (var folderId in mails.Select(static mail => mail.FolderId).Distinct())
        {
            var folder = await folders.GetFolderAsync(folderId).ConfigureAwait(false);
            if (folder is null || folder.SpecialFolderType is SpecialFolderType.Junk or SpecialFolderType.Deleted or SpecialFolderType.Draft) hidden.Add(folderId);
        }
        return hidden;
    }

    private static DesktopSearchResult Describe(MailCopy mail)
    {
        var sender = string.IsNullOrWhiteSpace(mail.FromName) ? mail.FromAddress ?? string.Empty : mail.FromName;
        var date = mail.CreationDate.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        return new DesktopSearchResult(
            mail.UniqueId.ToString("N"),
            string.IsNullOrWhiteSpace(mail.Subject) ? Translator.MailItemNoSubject : mail.Subject,
            sender.Length == 0 ? date : sender + " · " + date,
            mail.IsRead ? "mail-read-symbolic" : "mail-unread-symbolic");
    }

    private static string Query(IReadOnlyList<string> terms) => string.Join(' ', terms).Trim();
}
