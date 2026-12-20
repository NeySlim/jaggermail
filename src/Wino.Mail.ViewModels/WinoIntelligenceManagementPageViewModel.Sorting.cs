using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Mail.ViewModels;

/// <summary>
/// What automatic sorting's state means for one account's page: why sorting waits, and that older mail is sent only
/// after the user saw how many messages go to which provider.
/// </summary>
public partial class WinoIntelligenceManagementPageViewModel
{
    /// <summary>Why sorting waits (a pause, the monthly ceiling), with what the user can do; empty while sorting runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSortingNoticeVisible))]
    public partial string SortingNoticeText { get; set; } = string.Empty;

    public bool IsSortingNoticeVisible => !string.IsNullOrWhiteSpace(SortingNoticeText);

    /// <summary>Sorting can send now: a provider is agreed to and the monthly ceiling is not reached.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartIndexingCommand))]
    public partial bool CanSortOlderMail { get; set; }

    public void Receive(MailSortingStateChanged message)
        => TrackAcceptedWork(() => ExecuteUIThread(() => ApplySortingState(message.State)));

    private void ApplySortingState(MailSortingState state)
    {
        SortingNoticeText = state.IsAutomaticSortingRunning ? string.Empty : state.StatusText;
        CanSortOlderMail = state.IsClassificationAvailable && state.PauseReason != MailSortingPauseReason.MonthlyLimit;
        RefreshHeroState();
    }

    /// <summary>
    /// Asks before older mail is sent: how many messages go to which provider, how many were sorted before, and whether
    /// the monthly ceiling stops the run first.
    /// </summary>
    private async Task<bool> ConfirmSortingOlderMailAsync(Guid accountId, IReadOnlyCollection<string> remoteMessageIds)
    {
        var estimate = await _coordinator.EstimateAsync(accountId, remoteMessageIds).ConfigureAwait(false);
        if (estimate.MessageCount == 0)
        {
            await ExecuteUIThread(() => PlanSummary = Translator.SemanticIndex_PlanEmpty);
            return false;
        }

        var state = _sorting.State;
        List<string> paragraphs =
        [
            string.Format(CultureInfo.CurrentCulture,
                Translator.IsSingular(estimate.MessageCount) ? Translator.MailSorting_StartOlderOneFormat : Translator.MailSorting_StartOlderFormat,
                estimate.MessageCount, state.ProviderName, state.ProviderAddress),
        ];
        if (estimate.AlreadySorted > 0)
            paragraphs.Add(string.Format(CultureInfo.CurrentCulture,
                Translator.IsSingular(estimate.AlreadySorted) ? Translator.MailSorting_StartOlderAlreadySortedOneFormat : Translator.MailSorting_StartOlderAlreadySortedFormat,
                estimate.AlreadySorted));
        if (estimate is { ExceedsMonthlyLimit: true, RemainingThisMonth: { } remaining })
            paragraphs.Add(string.Format(CultureInfo.CurrentCulture,
                Translator.IsSingular(remaining) ? Translator.MailSorting_StartOlderLimitOneFormat : Translator.MailSorting_StartOlderLimitFormat, remaining));
        else if (estimate.RemainingThisMonth is { } left)
            // A message that goes in the briefing is sent a second time for its entry, and that send counts too.
            paragraphs.Add(string.Format(CultureInfo.CurrentCulture,
                estimate.MessageCount * 2L > left ? Translator.MailSorting_StartOlderMayReachLimitFormat : Translator.MailSorting_StartOlderCountsFormat, left));

        return await _dialogService.ShowConfirmationDialogAsync(
            string.Join("\n\n", paragraphs),
            Translator.MailSorting_StartOlderTitle,
            Translator.MailSorting_StartOlderButton).ConfigureAwait(false);
    }
}
