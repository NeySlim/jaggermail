#nullable enable
using System;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Enums;

namespace Wino.Mail.ViewModels.Common.Data;

/// <summary>One mail account on the classification page: its switch and the way to its management page.</summary>
public partial class WinoIntelligenceMailboxItemViewModel : ObservableObject
{
    public required Guid LocalAccountId { get; init; }
    public required string Address { get; init; }
    public required string IntelligenceSummary { get; init; }
    public required MailProviderType ProviderType { get; init; }
    public SpecialImapProvider SpecialProvider { get; init; }
    public MailAccount? Account { get; init; }
    public bool CanToggle { get; init; }

    /// <summary>False for POP3 and Exchange: their mail cannot be sorted, so the switch cannot be turned on.</summary>
    public bool IsSortingSupported { get; init; } = true;

    public string ManageAutomationId => $"MailClassificationManage_{LocalAccountId:N}";
    public string ToggleAutomationId => $"MailClassificationToggle_{LocalAccountId:N}";
    public bool CanChangeEnabled => CanToggle && !IsChangingEnabled;
    public string? ToggleUnavailableTooltip => CanToggle
        ? null
        : IsSortingSupported ? Translator.WinoIntelligence_MailboxToggleUnavailable : Translator.MailSorting_AccountNotSupported;
    public ICommand? ToggleEnabledCommand { get; init; }
    public ICommand? OpenCommand { get; init; }

    public string SmartLabelsDescription => !IsSortingSupported
        ? Translator.MailSorting_AccountNotSupported
        : IsEnabled
        ? $"{IntelligenceSummary} · {(IsInDailyBriefing ? Translator.WinoIntelligence_Briefing_InBriefing : Translator.WinoIntelligence_Briefing_NotInBriefing)}"
        : Translator.WinoIntelligence_Briefing_ClassificationOff;

    public bool HasSameContent(WinoIntelligenceMailboxItemViewModel other)
        => LocalAccountId == other.LocalAccountId &&
           Address == other.Address &&
           IntelligenceSummary == other.IntelligenceSummary &&
           ProviderType == other.ProviderType &&
           SpecialProvider == other.SpecialProvider &&
           CanToggle == other.CanToggle &&
           IsSortingSupported == other.IsSortingSupported &&
           IsEnabled == other.IsEnabled &&
           IsInDailyBriefing == other.IsInDailyBriefing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SmartLabelsDescription))]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SmartLabelsDescription))]
    public partial bool IsInDailyBriefing { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeEnabled))]
    public partial bool IsChangingEnabled { get; set; }
}
