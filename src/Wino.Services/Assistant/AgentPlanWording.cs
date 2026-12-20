#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Wino.Agent.Runtime.Plan;
using Wino.Agent.Runtime.Ports;
using Wino.Agent.Runtime.Resolve;
using Wino.Core.Domain;
using Wino.Services.Interfaces;

namespace Wino.Services.Assistant;

/// <summary>
/// Writes the line the user confirms for each step from what the device resolved (folders, senders, recipients,
/// accounts, the drafts that would be sent), in the app's language, names in <c>**</c>. The reader's own words never
/// reach the plan: a model cannot make a step look like something else than what runs.
/// </summary>
public sealed class AgentPlanWording(IMailService mailService, IMimeFileService mimeFileService) : IAgentPlanWording
{
    private const int MaxNameCharacters = 80;
    private const string Separator = " · ";

    public async Task<string> DescribeAsync(ResolvedStep step, IReadOnlyList<ItemRef>? items, DomainIndex index, CancellationToken ct)
    {
        var details = new List<string>();
        switch (step.Target)
        {
            case StepTarget.Mails mails:
                DescribeQuery(mails, index, details);
                break;
            case StepTarget.MailItems or StepTarget.FromStep:
                details.Add(Translator.AssistantStep_TheseMails);
                break;
            case StepTarget.Folder folder:
                break;
        }

        // Some of the mails go to the trash and some are already there (or are drafts): the line says how many go for good.
        var partlyForGood = step.Action == AgentAction.Delete && step.PermanentCount is { } forGood && forGood < (items?.Count ?? step.EstimatedCount ?? 0);
        if (partlyForGood && step.PermanentCount is { } permanent and > 0)
            details.Add(string.Format(CultureInfo.CurrentCulture,
                Translator.IsSingular(permanent) ? Translator.AssistantStep_SomeForGoodOneFormat : Translator.AssistantStep_SomeForGoodFormat, permanent));

        if (step.Action == AgentAction.SendDrafts && items is { Count: > 0 })
            details.AddRange(await DraftsAsync(items, ct).ConfigureAwait(false));

        if (step.Args is StepArgs.DraftArgs draft)
            DescribeDraft(draft, index, details);
        if (step.Args is StepArgs.SystemArgs { AccountId: { } systemAccount } && index.AccountName(systemAccount) is { } systemName)
            details.Add(Format(Translator.AssistantStep_AccountFormat, systemName));

        var verb = Verb(partlyForGood ? step with { Permanent = false } : step, index);
        return details.Count == 0 ? verb : verb + Separator + string.Join(Separator, details);
    }

    private static string Verb(ResolvedStep step, DomainIndex index) => step.Action switch
    {
        AgentAction.SearchMail => Translator.AssistantStep_SearchMail,
        AgentAction.MarkRead => Translator.AssistantStep_MarkRead,
        AgentAction.MarkUnread => Translator.AssistantStep_MarkUnread,
        AgentAction.Flag => Translator.AssistantStep_Flag,
        AgentAction.Unflag => Translator.AssistantStep_Unflag,
        AgentAction.Archive => Translator.AssistantStep_Archive,
        AgentAction.Delete when step.Permanent => Translator.AssistantStep_DeleteForGood,
        AgentAction.Delete => Translator.AssistantStep_Delete,
        AgentAction.MoveToFolder => step.Args is StepArgs.MailChangeArgs { DestinationFolderId: { } destination } && FolderName(index, destination) is { } name
            ? Format(Translator.AssistantStep_MoveToFolderFormat, name)
            : Translator.AssistantStep_MoveToFolder,
        AgentAction.MarkJunk => Translator.AssistantStep_MarkJunk,
        AgentAction.Unsubscribe => Translator.AssistantStep_Unsubscribe,
        AgentAction.SendDrafts => Translator.AssistantStep_SendDrafts,
        AgentAction.CreateDraft => Translator.AssistantStep_CreateDraft,
        AgentAction.EmptyFolder => Format(Translator.AssistantStep_EmptyFolderFormat, FolderOf(step, index)),
        AgentAction.MarkFolderRead => Format(Translator.AssistantStep_MarkFolderReadFormat, FolderOf(step, index)),
        AgentAction.SyncMail => Translator.AssistantStep_SyncMail,
        AgentAction.OpenView => step.Args is StepArgs.ViewArgs view ? string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_OpenViewFormat, ViewName(view.View)) : Translator.AssistantStep_Generic,
        _ => Translator.AssistantStep_Generic,
    };

    private static void DescribeQuery(StepTarget.Mails mails, DomainIndex index, List<string> details)
    {
        var query = mails.Query;
        if (query.Limit == 1)
            details.Add(query.Order == ResultOrder.Oldest ? Translator.AssistantStep_Oldest : Translator.AssistantStep_Latest);
        else if (query.Limit > 1)
            details.Add(string.Format(CultureInfo.CurrentCulture,
                query.Order == ResultOrder.Oldest ? Translator.AssistantStep_OldestCountFormat : Translator.AssistantStep_LatestCountFormat, query.Limit));

        if (query.Flags.HasFlag(MailStateFlags.Unread)) details.Add(Translator.AssistantStep_Unread);
        if (query.Flags.HasFlag(MailStateFlags.Read)) details.Add(Translator.AssistantStep_Read);
        if (query.Flags.HasFlag(MailStateFlags.Flagged)) details.Add(Translator.AssistantStep_Flagged);
        if (query.Flags.HasFlag(MailStateFlags.HasAttachments)) details.Add(Translator.AssistantStep_WithAttachments);

        var senders = query.SenderAddresses.Concat(query.SenderDomains).Append(query.SenderWords).Where(static s => !string.IsNullOrWhiteSpace(s)).Select(static s => s!).ToList();
        if (senders.Count > 0)
            details.Add(Format(query.Negated ? Translator.AssistantStep_NotFromFormat : Translator.AssistantStep_FromFormat, string.Join(", ", senders)));
        if (query.RecipientAddresses.Count > 0)
            details.Add(Format(Translator.AssistantStep_ToFormat, string.Join(", ", query.RecipientAddresses)));
        if (!string.IsNullOrWhiteSpace(query.Text))
            details.Add(string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_ContainingFormat, Clean(query.Text)));

        var folders = query.FolderIds.Select(id => FolderName(index, id)).OfType<string>().ToList();
        if (folders.Count > 0)
            details.Add(Format(Translator.AssistantStep_InFormat, string.Join(", ", folders)));

        if (query.From is { } from && query.To is { } to)
        {
            var last = to.AddDays(-1);
            details.Add(from.Date == last.Date
                ? string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_OnFormat, Day(from))
                : string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_BetweenFormat, Day(from), Day(last)));
        }
        else if (query.From is { } since)
        {
            details.Add(string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_SinceFormat, Day(since)));
        }
        else if (query.To is { } until)
        {
            details.Add(string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_UntilFormat, Day(until.AddDays(-1))));
        }

        var accounts = mails.AccountId is { } accountId ? index.AccountName(accountId) : index.Accounts.Count > 1 ? null : index.Accounts.FirstOrDefault()?.Name;
        if (mails.AccountId is not null && accounts is not null)
            details.Add(Format(Translator.AssistantStep_AccountFormat, accounts));
        else if (mails.AccountId is null && index.Accounts.Count > 1)
            details.Add(Translator.AssistantStep_AllAccounts);
    }

    private static void DescribeDraft(StepArgs.DraftArgs draft, DomainIndex index, List<string> details)
    {
        if (draft.To.Count > 0)
            details.Add(Format(Translator.AssistantStep_ToFormat, string.Join(", ", draft.To.Select(Person))));
        if (draft.Cc.Count > 0)
            details.Add(Format(Translator.AssistantStep_CcFormat, string.Join(", ", draft.Cc.Select(Person))));
        if (draft.Bcc.Count > 0)
            details.Add(Format(Translator.AssistantStep_BccFormat, string.Join(", ", draft.Bcc.Select(Person))));
        if (!string.IsNullOrWhiteSpace(draft.Subject))
            details.Add(string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_SubjectFormat, Clean(draft.Subject)));
        if (draft.AccountId is { } accountId && index.Accounts.Count > 1 && index.AccountName(accountId) is { } account)
            details.Add(Format(Translator.AssistantStep_AccountFormat, account));
    }

    /// <summary>
    /// Each draft that would be sent, with every recipient it would go to (To, Cc and Bcc), so the user sees exactly
    /// what is sent and to whom. A draft without recipients is named too: the send leaves it alone.
    /// </summary>
    private async Task<List<string>> DraftsAsync(IReadOnlyList<ItemRef> items, CancellationToken ct)
    {
        var lines = new List<string>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParse(item.Id, out var id))
                continue;

            string subject = Translator.AssistantStep_NoSubject;
            var recipients = new List<string>();
            try
            {
                var mail = await mailService.GetSingleMailItemAsync(id).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(mail?.Subject))
                    subject = Clean(mail.Subject);
                if (mail?.AssignedAccount is { } account)
                {
                    var message = (await mimeFileService.GetMimeMessageInformationAsync(mail.FileId, account.Id, ct).ConfigureAwait(false))?.MimeMessage;
                    if (message is not null)
                    {
                        recipients.AddRange(message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes)
                            .Select(static mailbox => mailbox.Address)
                            .Where(static address => !string.IsNullOrWhiteSpace(address))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Select(static address => "**" + Clean(address) + "**"));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Debug(ex, "Could not read a draft for an assistant step.");
            }

            var quoted = "“" + subject + "”";
            lines.Add(recipients.Count == 0
                ? string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_DraftNoRecipientsFormat, quoted)
                : string.Format(CultureInfo.CurrentCulture, Translator.AssistantStep_DraftToFormat, quoted, string.Join(", ", recipients)));
        }

        return lines;
    }

    private static string FolderOf(ResolvedStep step, DomainIndex index)
        => step.Target is StepTarget.Folder folder ? FolderName(index, folder.FolderId) ?? Translator.AssistantStep_Folder : Translator.AssistantStep_Folder;

    private static string? FolderName(DomainIndex index, Guid folderId)
    {
        var folder = index.Containers.FirstOrDefault(c => c.Kind == ItemKind.Folder && c.Id == folderId);
        if (folder is null)
            return null;

        var name = Clean(folder.Name);
        return index.Accounts.Count > 1 && index.AccountName(folder.AccountId) is { } account ? $"{name} ({Clean(account)})" : name;
    }

    private static string ViewName(AgentView view) => view switch
    {
        AgentView.Calendar => Translator.AssistantView_Calendar,
        AgentView.Tasks => Translator.AssistantView_Tasks,
        AgentView.Contacts => Translator.AssistantView_Contacts,
        AgentView.Settings => Translator.AssistantView_Settings,
        AgentView.MailRules => Translator.AssistantView_MailRules,
        _ => Translator.AssistantView_Mail,
    };

    private static string Person(Recipient recipient)
        => string.IsNullOrWhiteSpace(recipient.Name) || string.Equals(recipient.Name, recipient.Address, StringComparison.OrdinalIgnoreCase)
            ? Clean(recipient.Address)
            : $"{Clean(recipient.Name)} <{Clean(recipient.Address)}>";

    private static string Day(DateTime date) => date.ToString("d MMM yyyy", CultureInfo.CurrentCulture);

    /// <summary>A format whose argument is a name: the name is marked strong, after removing any marker it holds.</summary>
    private static string Format(string format, string value) => string.Format(CultureInfo.CurrentCulture, format, "**" + Clean(value) + "**");

    private static string Clean(string? value)
    {
        // Names come from strangers' mail: a bidirectional override or a zero-width mark could make a name or the address
        // after it read differently from what it is, so format characters go with the line breaks.
        var text = Wino.Services.Intelligence.AssistantReadingPrompts.WithoutFormatCharacters(value ?? string.Empty)
            .Replace("*", string.Empty, StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
        return text.Length <= MaxNameCharacters ? text : text[..SafeCut(text, MaxNameCharacters)] + "…";
    }

    private static int SafeCut(string text, int length) => char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
}
