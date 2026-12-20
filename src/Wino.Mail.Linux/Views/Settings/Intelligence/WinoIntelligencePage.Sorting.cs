using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Mail.Controls.Linux.Common;
using Wino.Mail.Controls.Linux.Settings;
using Wino.Mail.ViewModels.Common;
using Wino.Mail.ViewModels.Common.Data;
using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Views.Settings.Intelligence;

/// <summary>
/// The hub's automatic sorting block (Windows WinoIntelligencePage, sorting section): the provider for sorting, the
/// status with Resume while a pause waits for the user, the monthly ceiling and this month's count, the agreement line
/// with Withdraw, and the agreement text with its button while the chosen provider waits for it.
/// </summary>
internal sealed partial class WinoIntelligencePage
{
    private WinoSettingsGroup? _sorting;
    private WinoSettingsGroup? _sortingAgreement;
    private WinoInfoBar? _sortingStatus;

    private void BuildSorting()
    {
        var vm = ViewModel;
        var group = _sorting = Page.AddGroup(Translator.MailSorting_SectionTitle, Translator.MailSorting_SectionDescription);
        group.HidesWhenEmpty = false;

        var provider = Settings.ChoiceRow<IntelligenceSettingsPageViewModel, AiProviderChoice>(vm, Translator.MailSorting_ProviderTitle,
            Translator.MailSorting_ProviderDescription, WinoIconGlyph.Tag,
            static s => s.SortingProviderChoices, static c => c.Name,
            nameof(vm.SelectedSortingProviderChoice), static s => s.SelectedSortingProviderChoice, static (s, v) => s.SelectedSortingProviderChoice = v,
            itemsCollection: vm.SortingProviderChoices);
        Settings.Enabled(provider, vm, nameof(vm.IsSortingBusy), static s => !s.IsSortingBusy);
        group.Add(provider);

        var status = _sortingStatus = new WinoInfoBar(WinoInfoBarSeverity.Informational) { IsClosable = false };
        Settings.Own(status);
        status.ActionInvoked += _ =>
        {
            if (vm.ResumeSortingCommand.CanExecute(null)) vm.ResumeSortingCommand.Execute(null);
        };
        var statusRow = WinoSettingsRows.Custom(status.Root, Translator.MailSorting_SectionTitle);
        Bind.BindAny(static s => (s.SortingStatusText, s.SortingStatusType, s.CanResumeSorting), state =>
        {
            status.Severity = IntelligenceViews.Severity(state.SortingStatusType);
            status.Message = state.SortingStatusText;
            status.ActionTitle = state.CanResumeSorting ? vm.SortingResumeButtonText : null;
            status.IsOpen = !string.IsNullOrWhiteSpace(state.SortingStatusText);
            statusRow.SetVisible(status.IsOpen);
        });
        group.Add(statusRow);

        var limit = Settings.ChoiceRow<IntelligenceSettingsPageViewModel, MailSortingLimitChoice>(vm, Translator.MailSorting_LimitTitle,
            Translator.MailSorting_LimitDescription, WinoIconGlyph.Calendar,
            static s => s.SortingLimitChoices, static c => c.Text,
            nameof(vm.SelectedSortingLimitChoice), static s => s.SelectedSortingLimitChoice, static (s, v) => s.SelectedSortingLimitChoice = v,
            itemsCollection: vm.SortingLimitChoices);
        Settings.Enabled(limit, vm, nameof(vm.IsSortingBusy), static s => !s.IsSortingBusy);
        Settings.Visible(limit, vm, nameof(vm.IsSortingProviderChosen), static s => s.IsSortingProviderChosen);
        group.Add(limit);

        var usage = WinoSettingsRows.Action(vm.SortingUsageText, null, WinoIconGlyph.Pulse);
        Settings.Bind(vm, nameof(vm.SortingUsageText), static s => s.SortingUsageText, text => usage.SetTitle(text ?? string.Empty));
        Settings.Visible(usage, vm, nameof(vm.IsSortingProviderChosen), static s => s.IsSortingProviderChosen);
        group.Add(usage);

        var withdraw = Settings.Button(vm.SortingWithdrawButtonText, vm.WithdrawSortingAgreementCommand);
        withdraw.SetValign(Gtk.Align.Center);
        var agreed = WinoSettingsRows.Action(vm.SortingAgreedText, Translator.MailSorting_AgreementStop, WinoIconGlyph.Shield);
        WinoSettingsRows.Suffix(agreed, withdraw);
        Settings.Bind(vm, nameof(vm.SortingAgreedText), static s => s.SortingAgreedText, text =>
        {
            agreed.SetTitle(text ?? string.Empty);
            WinoA11y.Label(withdraw, $"{vm.SortingWithdrawButtonText}. {text}");
        });
        Settings.Visible(agreed, vm, nameof(vm.IsSortingAgreed), static s => s.IsSortingAgreed);
        group.Add(agreed);

        BuildSortingAgreement();
    }

    /// <summary>The agreement text of the chosen provider and its button; nothing is sent before the button is pressed.</summary>
    private void BuildSortingAgreement()
    {
        var vm = ViewModel;
        var group = _sortingAgreement = Page.AddGroup();
        group.HidesWhenEmpty = false;

        var text = IntelligenceViews.Text(vm.SortingAgreementText);
        text.SetSelectable(true);
        var agree = Settings.Button(vm.SortingAgreementButtonText, vm.AgreeToSortingCommand, suggested: true);
        agree.SetHalign(Gtk.Align.Start);
        var content = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        content.Append(text);
        content.Append(agree);
        var row = WinoSettingsRows.Custom(content);
        group.Add(row);

        Bind.BindAny(static s => (s.SortingAgreementTitle, s.SortingAgreementText, s.SortingAgreementButtonText), state =>
        {
            group.Title = state.SortingAgreementTitle;
            text.SetText(state.SortingAgreementText ?? string.Empty);
            agree.SetLabel(state.SortingAgreementButtonText ?? string.Empty);
            WinoA11y.Label(row, state.SortingAgreementTitle);
            WinoA11y.Rename(agree, state.SortingAgreementButtonText ?? string.Empty);
        });
        Settings.Visible(group.Root, vm, nameof(vm.IsSortingAgreementVisible), static s => s.IsSortingAgreementVisible);
    }

#if DEBUG
    /// <summary>Drives the sorting block through the same ViewModel members the rows write (<c>debug-intelligence sorting-*</c>).</summary>
    internal void DebugSorting(string operation, int index)
    {
        var vm = ViewModel;
        switch (operation)
        {
            case "provider" when index >= 0 && index < vm.SortingProviderChoices.Count:
                vm.SelectedSortingProviderChoice = vm.SortingProviderChoices[index];
                break;
            case "limit" when index >= 0 && index < vm.SortingLimitChoices.Count:
                vm.SelectedSortingLimitChoice = vm.SortingLimitChoices[index];
                break;
            case "agree":
                if (vm.AgreeToSortingCommand.CanExecute(null)) vm.AgreeToSortingCommand.Execute(null);
                break;
            case "withdraw":
                if (vm.WithdrawSortingAgreementCommand.CanExecute(null)) vm.WithdrawSortingAgreementCommand.Execute(null);
                break;
            case "resume":
                if (vm.ResumeSortingCommand.CanExecute(null)) vm.ResumeSortingCommand.Execute(null);
                break;
            default:
                throw new ArgumentException($"Unknown sorting operation '{operation}' or index {index}.");
        }
    }

    private string DescribeSorting()
    {
        var vm = ViewModel;
        return $"sorting={vm.SortingStatus} statusType={vm.SortingStatusType} status='{vm.SortingStatusText}' bar={_sortingStatus?.Describe()} "
            + $"sortingProvider='{vm.SelectedSortingProviderChoice?.Name}' sortingProviders=[{string.Join("; ", vm.SortingProviderChoices.Select(static c => c.Name))}] "
            + $"chosen={vm.IsSortingProviderChosen} limit='{vm.SelectedSortingLimitChoice?.Text}' limits={vm.SortingLimitChoices.Count} usage='{vm.SortingUsageText}' "
            + $"agreementVisible={vm.IsSortingAgreementVisible}/{_sortingAgreement?.Root.GetVisible()} agreementTitle='{vm.SortingAgreementTitle}' "
            + $"agreementChars={vm.SortingAgreementText.Length} agreeButton='{vm.SortingAgreementButtonText}' canAgree={vm.AgreeToSortingCommand.CanExecute(null)} "
            + $"agreed={vm.IsSortingAgreed} agreedText='{vm.SortingAgreedText}' canWithdraw={vm.WithdrawSortingAgreementCommand.CanExecute(null)} "
            + $"canResume={vm.CanResumeSorting} sortingBusy={vm.IsSortingBusy} sortingGroup={_sorting?.Root.GetVisible()}";
    }
#endif
}
