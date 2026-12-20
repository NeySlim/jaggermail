#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Mail.ViewModels.Common.Data;

namespace Wino.Mail.ViewModels.Common;

/// <summary>
/// The hub's automatic sorting block: the provider chosen for sorting (none by default, separate from the writing
/// tools), the agreement for that provider, the monthly ceiling with this month's count, and the pause with what the
/// user can do about it. Everything comes from <see cref="Core.Domain.Interfaces.IMailSortingService"/>.
/// </summary>
public partial class IntelligenceSettingsPageViewModel
{
    private bool _isApplyingSorting;
    private int _agreementLoadVersion;

    /// <summary>The provider whose agreement text is on screen; Agree records the agreement for this one only.</summary>
    private Guid? _agreementProviderId;

    /// <summary>"None (sorting off)" first, then every complete provider, and the chosen one even when it is incomplete.</summary>
    public ObservableCollection<AiProviderChoice> SortingProviderChoices { get; } = [];

    /// <summary>Null when the chosen provider was removed: <see cref="SortingStatusText"/> then says so.</summary>
    [ObservableProperty]
    public partial AiProviderChoice? SelectedSortingProviderChoice { get; set; }

    /// <summary>The ceiling choices: <see cref="MailSortingLimits.Choices"/>, the current value when it is another one, then "No limit".</summary>
    public ObservableCollection<MailSortingLimitChoice> SortingLimitChoices { get; } = [];

    [ObservableProperty]
    public partial MailSortingLimitChoice? SelectedSortingLimitChoice { get; set; }

    [ObservableProperty]
    public partial MailSortingStatus SortingStatus { get; set; }

    /// <summary>The sentence for the current status or pause, with what the user can do about it.</summary>
    [ObservableProperty]
    public partial string SortingStatusText { get; set; } = string.Empty;

    /// <summary>Success while sorting runs, Warning while paused, Error for a removed or incomplete provider, Information otherwise.</summary>
    [ObservableProperty]
    public partial InfoBarMessageType SortingStatusType { get; set; } = InfoBarMessageType.Information;

    /// <summary>A provider is chosen for sorting: the ceiling and this month's count are shown.</summary>
    [ObservableProperty]
    public partial bool IsSortingProviderChosen { get; set; }

    /// <summary>"This month: 120 of 1,000 messages sent for sorting."</summary>
    [ObservableProperty]
    public partial string SortingUsageText { get; set; } = string.Empty;

    /// <summary>The chosen provider is complete and waits for the agreement: the agreement text and its button are shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AgreeToSortingCommand))]
    public partial bool IsSortingAgreementVisible { get; set; }

    [ObservableProperty]
    public partial string SortingAgreementTitle { get; set; } = string.Empty;

    /// <summary>The whole agreement, paragraphs separated by a blank line.</summary>
    [ObservableProperty]
    public partial string SortingAgreementText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SortingAgreementButtonText { get; set; } = string.Empty;

    /// <summary>The user agreed to the chosen provider: <see cref="SortingAgreedText"/> and Withdraw are shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(WithdrawSortingAgreementCommand))]
    public partial bool IsSortingAgreed { get; set; }

    [ObservableProperty]
    public partial string SortingAgreedText { get; set; } = string.Empty;

    /// <summary>The pause waits for the user (not for next month): Resume is shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeSortingCommand))]
    public partial bool CanResumeSorting { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AgreeToSortingCommand))]
    [NotifyCanExecuteChangedFor(nameof(WithdrawSortingAgreementCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeSortingCommand))]
    public partial bool IsSortingBusy { get; set; }

    public string SortingWithdrawButtonText => Translator.MailSorting_WithdrawButton;

    public string SortingResumeButtonText => Translator.MailSorting_ResumeButton;

    public void Receive(MailSortingStateChanged message) => _ = ExecuteUIThread(() => ApplySorting(message.State));

    partial void OnSelectedSortingProviderChoiceChanged(AiProviderChoice? value)
    {
        // A list rebuild clears the selection of a bound combo box; only a real choice is saved.
        if (_isApplyingSorting || value is null || value.Id == _sorting.State.ProviderId)
            return;

        _ = RunSortingAsync(token => _sorting.SelectProviderAsync(value.Id, token));
    }

    partial void OnSelectedSortingLimitChoiceChanged(MailSortingLimitChoice? value)
    {
        if (_isApplyingSorting || value is null || value.Limit == _sorting.State.MonthlyLimit)
            return;

        _ = RunSortingAsync(token => _sorting.SetMonthlyLimitAsync(value.Limit, token));
    }

    private bool CanAgreeToSorting() => IsSortingAgreementVisible && !IsSortingBusy && _agreementProviderId is not null;

    /// <summary>Records the agreement for the provider whose text is on screen. A provider changed meanwhile is refused by the service.</summary>
    [RelayCommand(CanExecute = nameof(CanAgreeToSorting))]
    private Task AgreeToSortingAsync()
        => _agreementProviderId is { } providerId
            ? RunSortingAsync(token => _sorting.AgreeAsync(providerId, token))
            : Task.CompletedTask;

    private bool CanWithdrawSortingAgreement() => IsSortingAgreed && !IsSortingBusy;

    [RelayCommand(CanExecute = nameof(CanWithdrawSortingAgreement))]
    private Task WithdrawSortingAgreementAsync() => RunSortingAsync(_sorting.WithdrawAgreementAsync);

    private bool CanResumeSortingNow() => CanResumeSorting && !IsSortingBusy;

    [RelayCommand(CanExecute = nameof(CanResumeSortingNow))]
    private Task ResumeSortingAsync() => RunSortingAsync(_sorting.ResumeAsync);

    /// <summary>The service sends <see cref="MailSortingStateChanged"/> on success; a failure puts the stored state back on screen.</summary>
    private async Task RunSortingAsync(Func<CancellationToken, Task> operation)
    {
        await ExecuteUIThread(() => IsSortingBusy = true);
        try
        {
            await operation(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _dialogService.InfoBarMessage(Translator.GeneralTitle_Error, Translator.AiProvider_SaveFailed, InfoBarMessageType.Error);
        }
        finally
        {
            await ExecuteUIThread(() =>
            {
                IsSortingBusy = false;
                ApplySorting(_sorting.State);
            });
        }
    }

    /// <summary>Runs on the UI thread.</summary>
    private void ApplySorting(MailSortingState state, bool loadAgreement = true)
    {
        List<AiProviderChoice> providerChoices =
        [
            new(null, Translator.MailSorting_ProviderNone),
            .. _aiProviders.Providers
                .Where(provider => AiProviderDefaults.IsComplete(provider) || provider.Id == state.ProviderId)
                .OrderBy(provider => provider.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(provider => new AiProviderChoice(provider.Id, provider.Name)),
        ];

        var limits = MailSortingLimits.Choices.Select(static limit => (int?)limit).ToList();
        if (state.MonthlyLimit is { } current && !limits.Contains(current))
            limits.Add(current);
        List<MailSortingLimitChoice> limitChoices =
        [
            .. limits.Order().Select(limit => new MailSortingLimitChoice(limit, string.Format(CultureInfo.CurrentCulture, Translator.IsSingular(limit ?? 0) ? Translator.MailSorting_LimitChoiceOneFormat : Translator.MailSorting_LimitChoiceFormat, limit))),
        ];

        // A ChatGPT plan always keeps a ceiling (the service applies the default when none is set).
        if (state.ProviderKind != AiProviderKind.ChatGpt)
            limitChoices.Add(new(null, Translator.MailSorting_LimitNone));

        _isApplyingSorting = true;
        try
        {
            if (!providerChoices.SequenceEqual(SortingProviderChoices))
            {
                SortingProviderChoices.Clear();
                foreach (var choice in providerChoices)
                    SortingProviderChoices.Add(choice);
            }

            // No silent fallback: a removed provider leaves no selection, never "None".
            SelectedSortingProviderChoice = SortingProviderChoices.FirstOrDefault(choice => choice.Id == state.ProviderId);

            if (!limitChoices.SequenceEqual(SortingLimitChoices))
            {
                SortingLimitChoices.Clear();
                foreach (var choice in limitChoices)
                    SortingLimitChoices.Add(choice);
            }

            SelectedSortingLimitChoice = SortingLimitChoices.FirstOrDefault(choice => choice.Limit == state.MonthlyLimit);
        }
        finally
        {
            _isApplyingSorting = false;
        }

        SortingStatus = state.Status;
        SortingStatusText = state.StatusText;
        SortingStatusType = state.Status switch
        {
            MailSortingStatus.Active => InfoBarMessageType.Success,
            MailSortingStatus.Paused => InfoBarMessageType.Warning,
            MailSortingStatus.ProviderMissing or MailSortingStatus.ProviderIncomplete => InfoBarMessageType.Error,
            _ => InfoBarMessageType.Information,
        };
        IsSortingProviderChosen = state.ProviderId is not null;
        SortingUsageText = state.MonthlyLimit is { } limit
            ? string.Format(CultureInfo.CurrentCulture, Translator.MailSorting_UsageFormat, state.SentThisMonth, limit)
            : string.Format(CultureInfo.CurrentCulture, Translator.MailSorting_UsageNoLimitFormat, state.SentThisMonth);
        IsSortingAgreed = state.IsClassificationAvailable;
        SortingAgreedText = state is { IsClassificationAvailable: true, AgreedUtc: { } agreed }
            ? string.Format(CultureInfo.CurrentCulture, Translator.MailSorting_AgreedFormat, TimeZoneInfo.ConvertTime(agreed, TimeZoneInfo.Local).DateTime, state.ProviderName, state.ProviderAddress)
            : string.Empty;
        CanResumeSorting = state.CanResume;

        if (!state.NeedsAgreement)
        {
            Interlocked.Increment(ref _agreementLoadVersion);
            _agreementProviderId = null;
            IsSortingAgreementVisible = false;
            SortingAgreementTitle = string.Empty;
            SortingAgreementText = string.Empty;
            SortingAgreementButtonText = string.Empty;
            return;
        }

        // The text names the provider, its address, the covered accounts and folders and the ceiling: it is read again
        // whenever the state changes, and the button waits for the text of the chosen provider.
        _agreementProviderId = null;
        AgreeToSortingCommand.NotifyCanExecuteChanged();
        var version = Interlocked.Increment(ref _agreementLoadVersion);
        if (loadAgreement)
            _ = LoadSortingAgreementAsync(version);
    }

    private async Task LoadSortingAgreementAsync(int version)
    {
        MailSortingAgreementText? text;
        try
        {
            text = await _sorting.GetAgreementTextAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            text = null;
        }

        await ExecuteUIThread(() =>
        {
            if (version != Volatile.Read(ref _agreementLoadVersion))
                return;

            var state = _sorting.State;
            if (text is null || !state.NeedsAgreement || state.ProviderId != text.ProviderId)
            {
                _agreementProviderId = null;
                IsSortingAgreementVisible = false;
                AgreeToSortingCommand.NotifyCanExecuteChanged();
                return;
            }

            SortingAgreementTitle = text.Title;
            SortingAgreementText = text.Text;
            SortingAgreementButtonText = text.AgreeButtonText;
            _agreementProviderId = text.ProviderId;
            IsSortingAgreementVisible = true;
            AgreeToSortingCommand.NotifyCanExecuteChanged();
        });
    }
}
