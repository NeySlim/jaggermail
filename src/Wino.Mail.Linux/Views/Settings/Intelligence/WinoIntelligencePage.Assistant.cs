using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Mail.Controls.Linux.Common;
using Wino.Mail.Controls.Linux.Settings;
using Wino.Mail.ViewModels.Common;
using Wino.Mail.ViewModels.Common.Data;
using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Views.Settings.Intelligence;

/// <summary>
/// The hub's Wino Assistant block (Windows WinoIntelligencePage, assistant section), laid out like automatic sorting:
/// the provider for the assistant (None by default), the sentence that says where the assistant stands, the agreement
/// line with Withdraw, and the agreement text with its button while the chosen provider waits for it. Always shown,
/// because it is how the assistant is turned on; the link to the assistant's own page stays with the other links.
/// </summary>
internal sealed partial class WinoIntelligencePage
{
    private WinoSettingsGroup? _assistant;
    private WinoSettingsGroup? _assistantAgreement;
    private WinoInfoBar? _assistantStatus;

    private void BuildAssistant()
    {
        var vm = ViewModel;
        var group = _assistant = Page.AddGroup(vm.AssistantSectionTitle, vm.AssistantSectionDescription);
        group.HidesWhenEmpty = false;

        var provider = Settings.ChoiceRow<IntelligenceSettingsPageViewModel, AiProviderChoice>(vm, vm.AssistantProviderTitle,
            vm.AssistantProviderDescription, WinoIconGlyph.Message,
            static s => s.AssistantProviderChoices, static c => c.Name,
            nameof(vm.SelectedAssistantProviderChoice), static s => s.SelectedAssistantProviderChoice, static (s, v) => s.SelectedAssistantProviderChoice = v,
            itemsCollection: vm.AssistantProviderChoices);
        Settings.Enabled(provider, vm, nameof(vm.IsAssistantBusy), static s => !s.IsAssistantBusy);
        group.Add(provider);

        var status = _assistantStatus = new WinoInfoBar(WinoInfoBarSeverity.Informational) { IsClosable = false };
        Settings.Own(status);
        var statusRow = WinoSettingsRows.Custom(status.Root, vm.AssistantSectionTitle);
        Bind.BindAny(static s => (s.AssistantStatusText, s.AssistantStatusType), state =>
        {
            status.Severity = IntelligenceViews.Severity(state.AssistantStatusType);
            status.Message = state.AssistantStatusText;
            status.IsOpen = !string.IsNullOrWhiteSpace(state.AssistantStatusText);
            statusRow.SetVisible(status.IsOpen);
        });
        group.Add(statusRow);

        var withdraw = Settings.Button(vm.AssistantWithdrawButtonText, vm.WithdrawAssistantAgreementCommand);
        withdraw.SetValign(Gtk.Align.Center);
        var agreed = WinoSettingsRows.Action(vm.AssistantAgreedText, Translator.Assistant_AgreedNote, WinoIconGlyph.Shield);
        WinoSettingsRows.Suffix(agreed, withdraw);
        Settings.Bind(vm, nameof(vm.AssistantAgreedText), static s => s.AssistantAgreedText, text =>
        {
            agreed.SetTitle(text ?? string.Empty);
            WinoA11y.Label(withdraw, $"{vm.AssistantWithdrawButtonText}. {text}");
        });
        Settings.Visible(agreed, vm, nameof(vm.IsAssistantAgreed), static s => s.IsAssistantAgreed);
        group.Add(agreed);

        BuildAssistantAgreement();
    }

    /// <summary>The agreement text of the chosen provider and its button; no request is sent before the button is pressed.</summary>
    private void BuildAssistantAgreement()
    {
        var vm = ViewModel;
        var group = _assistantAgreement = Page.AddGroup();
        group.HidesWhenEmpty = false;

        var text = IntelligenceViews.Text(vm.AssistantAgreementText);
        text.SetSelectable(true);
        var agree = Settings.Button(vm.AssistantAgreementButtonText, vm.AgreeToAssistantCommand, suggested: true);
        agree.SetHalign(Gtk.Align.Start);
        var content = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        content.Append(text);
        content.Append(agree);
        var row = WinoSettingsRows.Custom(content);
        group.Add(row);

        Bind.BindAny(static s => (s.AssistantAgreementTitle, s.AssistantAgreementText, s.AssistantAgreementButtonText), state =>
        {
            group.Title = state.AssistantAgreementTitle;
            text.SetText(state.AssistantAgreementText ?? string.Empty);
            agree.SetLabel(state.AssistantAgreementButtonText ?? string.Empty);
            WinoA11y.Label(row, state.AssistantAgreementTitle);
            WinoA11y.Rename(agree, state.AssistantAgreementButtonText ?? string.Empty);
        });
        Settings.Visible(group.Root, vm, nameof(vm.IsAssistantAgreementVisible), static s => s.IsAssistantAgreementVisible);
    }

#if DEBUG
    /// <summary>Drives the assistant block through the same ViewModel members the rows write (<c>debug-intelligence assistant …</c>).</summary>
    internal void DebugAssistant(string operation, int index)
    {
        var vm = ViewModel;
        switch (operation)
        {
            case "provider" when index >= 0 && index < vm.AssistantProviderChoices.Count:
                vm.SelectedAssistantProviderChoice = vm.AssistantProviderChoices[index];
                break;
            case "agree":
                if (vm.AgreeToAssistantCommand.CanExecute(null)) vm.AgreeToAssistantCommand.Execute(null);
                else throw new InvalidOperationException("The agreement button cannot be pressed now.");
                break;
            case "withdraw":
                if (vm.WithdrawAssistantAgreementCommand.CanExecute(null)) vm.WithdrawAssistantAgreementCommand.Execute(null);
                else throw new InvalidOperationException("Withdraw cannot be pressed now.");
                break;
            default:
                throw new ArgumentException($"Unknown assistant operation '{operation}' or index {index}.");
        }
    }

    private string DescribeAssistant()
    {
        var vm = ViewModel;
        return $"assistantStatus={vm.AssistantStatus} assistantStatusType={vm.AssistantStatusType} assistantStatusText='{vm.AssistantStatusText}' "
            + $"assistantBar={_assistantStatus?.Describe()} assistantProvider='{vm.SelectedAssistantProviderChoice?.Name}' "
            + $"assistantProviders=[{string.Join("; ", vm.AssistantProviderChoices.Select(static c => c.Name))}] assistantReady={vm.IsAssistantReady} "
            + $"assistantAgreementVisible={vm.IsAssistantAgreementVisible}/{_assistantAgreement?.Root.GetVisible()} assistantAgreementTitle='{vm.AssistantAgreementTitle}' "
            + $"assistantAgreementChars={vm.AssistantAgreementText.Length} assistantAgreeButton='{vm.AssistantAgreementButtonText}' "
            + $"canAgreeAssistant={vm.AgreeToAssistantCommand.CanExecute(null)} assistantAgreed={vm.IsAssistantAgreed} assistantAgreedText='{vm.AssistantAgreedText}' "
            + $"canWithdrawAssistant={vm.WithdrawAssistantAgreementCommand.CanExecute(null)} assistantBusy={vm.IsAssistantBusy} assistantGroup={_assistant?.Root.GetVisible()}";
    }
#endif
}
