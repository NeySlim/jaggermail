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
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Mail.ViewModels.Common.Data;

namespace Wino.Mail.ViewModels.Common;

/// <summary>
/// The hub's Wino Assistant block: the provider chosen for the assistant (none by default, separate from the writing
/// tools and from sorting), the agreement for that provider with its name, address and what each request carries, the
/// sentence that says where the assistant stands, and Withdraw. Shown whether or not the assistant is available, since
/// it is the way to turn it on. Everything comes from <see cref="Core.Domain.Interfaces.IAssistantProviderService"/>.
/// </summary>
public partial class IntelligenceSettingsPageViewModel
{
    private bool _isApplyingAssistant;

    /// <summary>The provider whose agreement text is on screen; Agree records the agreement for this one only.</summary>
    private Guid? _assistantAgreementProviderId;

    /// <summary>"None (assistant off)" first, then every complete provider, and the chosen one even when it is incomplete.</summary>
    public ObservableCollection<AiProviderChoice> AssistantProviderChoices { get; } = [];

    /// <summary>Null when the chosen provider was removed: <see cref="AssistantStatusText"/> then says so.</summary>
    [ObservableProperty]
    public partial AiProviderChoice? SelectedAssistantProviderChoice { get; set; }

    [ObservableProperty]
    public partial AssistantProviderStatus AssistantStatus { get; set; }

    /// <summary>Where the assistant stands, with what the user can do about it (<see cref="AssistantProviderState.StatusText"/>).</summary>
    [ObservableProperty]
    public partial string AssistantStatusText { get; set; } = string.Empty;

    /// <summary>Success when ready, Error for a removed or incomplete provider, Warning while the agreement is missing, Information when off.</summary>
    [ObservableProperty]
    public partial InfoBarMessageType AssistantStatusType { get; set; } = InfoBarMessageType.Information;

    /// <summary>The assistant can be used: the link to its page (shortcut, bubble, what it remembers) is shown.</summary>
    [ObservableProperty]
    public partial bool IsAssistantReady { get; set; }

    /// <summary>The chosen provider is complete and waits for the agreement: the agreement text and its button are shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AgreeToAssistantCommand))]
    public partial bool IsAssistantAgreementVisible { get; set; }

    [ObservableProperty]
    public partial string AssistantAgreementTitle { get; set; } = string.Empty;

    /// <summary>The whole agreement, paragraphs separated by a blank line: provider and address, what a request carries and what it never carries, the plan rule, how to stop.</summary>
    [ObservableProperty]
    public partial string AssistantAgreementText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AssistantAgreementButtonText { get; set; } = string.Empty;

    /// <summary>The user agreed to the chosen provider: <see cref="AssistantAgreedText"/> and Withdraw are shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(WithdrawAssistantAgreementCommand))]
    public partial bool IsAssistantAgreed { get; set; }

    /// <summary>"You agreed on 18/12/2026 to send your requests to Local server (http://…)."</summary>
    [ObservableProperty]
    public partial string AssistantAgreedText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AgreeToAssistantCommand))]
    [NotifyCanExecuteChangedFor(nameof(WithdrawAssistantAgreementCommand))]
    public partial bool IsAssistantBusy { get; set; }

    public string AssistantSectionTitle => Translator.Assistant_SectionTitle;

    public string AssistantSectionDescription => Translator.Assistant_SectionDescription;

    public string AssistantProviderTitle => Translator.Assistant_ProviderTitle;

    public string AssistantProviderDescription => Translator.Assistant_ProviderDescription;

    public string AssistantWithdrawButtonText => Translator.Assistant_WithdrawButton;

    public void Receive(AssistantProviderStateChanged message) => _ = ExecuteUIThread(() => ApplyAssistant(message.State));

    partial void OnSelectedAssistantProviderChoiceChanged(AiProviderChoice? value)
    {
        // A list rebuild clears the selection of a bound combo box; only a real choice is saved.
        if (_isApplyingAssistant || value is null || value.Id == _assistantProvider.State.ProviderId)
            return;

        _ = RunAssistantAsync(token => _assistantProvider.SelectProviderAsync(value.Id, token));
    }

    private bool CanAgreeToAssistant() => IsAssistantAgreementVisible && !IsAssistantBusy && _assistantAgreementProviderId is not null;

    /// <summary>Records the agreement for the provider whose text is on screen. A provider changed meanwhile is refused by the service.</summary>
    [RelayCommand(CanExecute = nameof(CanAgreeToAssistant))]
    private Task AgreeToAssistantAsync()
        => _assistantAgreementProviderId is { } providerId
            ? RunAssistantAsync(token => _assistantProvider.AgreeAsync(providerId, token))
            : Task.CompletedTask;

    private bool CanWithdrawAssistantAgreement() => IsAssistantAgreed && !IsAssistantBusy;

    /// <summary>Ends the agreement: the assistant turns off and its surfaces go away until the user agrees again.</summary>
    [RelayCommand(CanExecute = nameof(CanWithdrawAssistantAgreement))]
    private Task WithdrawAssistantAgreementAsync() => RunAssistantAsync(_assistantProvider.WithdrawAgreementAsync);

    /// <summary>The service sends <see cref="AssistantProviderStateChanged"/> on success; a failure puts the stored state back on screen.</summary>
    private async Task RunAssistantAsync(Func<CancellationToken, Task> operation)
    {
        await ExecuteUIThread(() => IsAssistantBusy = true);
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
                IsAssistantBusy = false;
                ApplyAssistant(_assistantProvider.State);
            });
        }
    }

    /// <summary>Runs on the UI thread.</summary>
    private void ApplyAssistant(AssistantProviderState state)
    {
        List<AiProviderChoice> choices =
        [
            new(null, Translator.Assistant_ProviderNone),
            .. _aiProviders.Providers
                .Where(provider => AiProviderDefaults.IsComplete(provider) || provider.Id == state.ProviderId)
                .OrderBy(provider => provider.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(provider => new AiProviderChoice(provider.Id, provider.Name)),
        ];

        _isApplyingAssistant = true;
        try
        {
            if (!choices.SequenceEqual(AssistantProviderChoices))
            {
                AssistantProviderChoices.Clear();
                foreach (var choice in choices)
                    AssistantProviderChoices.Add(choice);
            }

            // No silent fallback: a removed provider leaves no selection, never "None".
            SelectedAssistantProviderChoice = AssistantProviderChoices.FirstOrDefault(choice => choice.Id == state.ProviderId);
        }
        finally
        {
            _isApplyingAssistant = false;
        }

        AssistantStatus = state.Status;
        AssistantStatusText = state.StatusText;
        AssistantStatusType = state.Status switch
        {
            AssistantProviderStatus.Ready => InfoBarMessageType.Success,
            AssistantProviderStatus.AgreementRequired => InfoBarMessageType.Warning,
            AssistantProviderStatus.ProviderMissing or AssistantProviderStatus.ProviderIncomplete => InfoBarMessageType.Error,
            _ => InfoBarMessageType.Information,
        };
        IsAssistantReady = state.IsReady;
        IsAssistantAgreed = state.IsReady;
        AssistantAgreedText = state is { IsReady: true, AgreedUtc: { } agreed }
            ? string.Format(CultureInfo.CurrentCulture, Translator.Assistant_AgreedFormat, TimeZoneInfo.ConvertTime(agreed, TimeZoneInfo.Local).DateTime, state.ProviderName, state.ProviderAddress)
            : string.Empty;

        AssistantAgreementText? text = null;
        if (state.NeedsAgreement)
        {
            try
            {
                text = _assistantProvider.GetAgreementText();
            }
            catch (InvalidOperationException)
            {
                text = null;
            }
        }

        // The text names the provider and its address: it is read again whenever the state changes, and the button
        // agrees only to the provider whose text is on screen.
        if (text is null || text.ProviderId != state.ProviderId)
        {
            _assistantAgreementProviderId = null;
            IsAssistantAgreementVisible = false;
            AssistantAgreementTitle = string.Empty;
            AssistantAgreementText = string.Empty;
            AssistantAgreementButtonText = string.Empty;
            AgreeToAssistantCommand.NotifyCanExecuteChanged();
            return;
        }

        AssistantAgreementTitle = text.Title;
        AssistantAgreementText = text.Text;
        AssistantAgreementButtonText = text.AgreeButtonText;
        _assistantAgreementProviderId = text.ProviderId;
        IsAssistantAgreementVisible = true;
        AgreeToAssistantCommand.NotifyCanExecuteChanged();
    }
}
