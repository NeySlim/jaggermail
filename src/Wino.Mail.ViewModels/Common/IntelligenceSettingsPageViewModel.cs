#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.Client.Navigation;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Messaging.Client.Shell;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.LocalAi;
using Wino.Core.Domain.Models.Navigation;
using Wino.Core.Domain.Models.Settings;
using Wino.Mail.ViewModels.Common.Data;
using Wino.Mail.ViewModels.Intelligence;

namespace Wino.Mail.ViewModels.Common;

/// <summary>
/// The Wino Intelligence settings hub and its mail classification page: the AI providers and the one the writing
/// tools use, the translation engine and the languages installed on this device, the key-sentences switch, the summary
/// and translation languages, the links to the sub-pages the available features allow, and the classification switch
/// of each mail account.
/// </summary>
public partial class IntelligenceSettingsPageViewModel : CoreBaseViewModel,
    IRecipient<IntelligenceAccessChanged>,
    IRecipient<AiProvidersChanged>,
    IRecipient<LocalTranslationModelsChanged>,
    IRecipient<PreferenceChangedMessage>,
    IRecipient<ChatGptAccountChanged>,
    IRecipient<MailSortingStateChanged>,
    IRecipient<AssistantProviderStateChanged>
{
    private readonly IAiProviderService _aiProviders;
    private readonly ILocalTranslationService _localTranslation;
    private readonly IIntelligenceAccessService _intelligenceAccess;
    private readonly ISettingsCatalog _settingsCatalog;
    private readonly IAccountService _accountService;
    private readonly IMailIntelligenceCoordinator _classificationCoordinator;
    private readonly IPreferencesService _preferencesService;
    private readonly IMailDialogService _dialogService;
    private readonly IChatGptAccountService _chatGpt;
    private readonly IMailSortingService _sorting;
    private readonly IAssistantProviderService _assistantProvider;
    private readonly bool _isAiLanguageInitialized;
    private bool _isApplyingProviders;

    public IntelligenceSettingsPageViewModel(IMessenger messenger,
                                             IAiProviderService aiProviders,
                                             IIntelligenceAccessService intelligenceAccess,
                                             ISettingsCatalog settingsCatalog,
                                             IAccountService accountService,
                                             IMailIntelligenceCoordinator classificationCoordinator,
                                             IPreferencesService preferencesService,
                                             IMailDialogService dialogService,
                                             ILocalTranslationService localTranslation,
                                             IChatGptAccountService chatGpt,
                                             IMailSortingService sorting,
                                             IAssistantProviderService assistantProvider) : base(messenger)
    {
        _aiProviders = aiProviders;
        _localTranslation = localTranslation;
        _intelligenceAccess = intelligenceAccess;
        _settingsCatalog = settingsCatalog;
        _accountService = accountService;
        _classificationCoordinator = classificationCoordinator;
        _preferencesService = preferencesService;
        _dialogService = dialogService;
        _chatGpt = chatGpt;
        _sorting = sorting;
        _assistantProvider = assistantProvider;

        AvailableAiLanguages.AddRange(AiActionCatalog.GetTranslateLanguageOptions());
        SelectedDefaultTranslationLanguage = FindAiLanguageOption(_preferencesService.AiDefaultTranslationLanguageCode);
        SelectedSummarizeLanguage = FindAiLanguageOption(_preferencesService.AiSummarizeLanguageCode);
        _isAiLanguageInitialized = true;
        IsLocalTranslationSupported = _localTranslation.IsSupported;
        IsKeySentencesEnabled = _preferencesService.IsKeySentencesEnabled;
        InstalledTranslationModelsTotalText = string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_TotalFormat, LocalTranslationText.Megabytes(0));

        ApplyAccess();
        ApplyProviders();
        ApplySorting(_sorting.State, loadAgreement: false);
        ApplyAssistant(_assistantProvider.State);
    }

    /// <summary>Target languages for the summary and translation actions.</summary>
    public List<AiTranslateLanguageOption> AvailableAiLanguages { get; } = [];

    public ObservableCollection<WinoIntelligenceMailboxItemViewModel> IntelligenceMailboxes { get; } = [];

    public ObservableCollection<AiProviderItemViewModel> Providers { get; } = [];

    /// <summary>The providers the writing tools can use, after a first "None" entry.</summary>
    public ObservableCollection<AiProviderChoice> WritingToolsChoices { get; } = [];

    [ObservableProperty]
    public partial bool HasProviders { get; set; }

    [ObservableProperty]
    public partial AiProviderChoice? SelectedWritingToolsChoice { get; set; }

    [ObservableProperty]
    public partial AiTranslateLanguageOption? SelectedDefaultTranslationLanguage { get; set; }

    [ObservableProperty]
    public partial AiTranslateLanguageOption? SelectedSummarizeLanguage { get; set; }

    /// <summary>No feature is available: the hub shows <see cref="Translator.Intelligence_NotConfigured"/>.</summary>
    [ObservableProperty]
    public partial bool IsNotConfigured { get; set; }

    [ObservableProperty]
    public partial bool IsMailClassificationVisible { get; set; }

    [ObservableProperty]
    public partial bool IsVoiceControlVisible { get; set; }

    [ObservableProperty]
    public partial bool IsVoiceBrainVisible { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIntelligenceDataError))]
    public partial string IntelligenceDataError { get; set; } = string.Empty;

    public bool HasIntelligenceDataError => !string.IsNullOrWhiteSpace(IntelligenceDataError);

    /// <summary>"On this device" (<see cref="AiProviderChoice.Id"/> null) when supported, then every configured provider.</summary>
    public ObservableCollection<AiProviderChoice> TranslationEngineChoices { get; } = [];

    /// <summary>The engine that translates. Null when the chosen provider was removed: then <see cref="TranslationEngineWarning"/> says so.</summary>
    [ObservableProperty]
    public partial AiProviderChoice? SelectedTranslationEngineChoice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTranslationEngineWarning))]
    public partial string TranslationEngineWarning { get; set; } = string.Empty;

    public bool HasTranslationEngineWarning => !string.IsNullOrWhiteSpace(TranslationEngineWarning);

    /// <summary>This device can translate on its own; the installed-languages section is shown only then.</summary>
    [ObservableProperty]
    public partial bool IsLocalTranslationSupported { get; set; }

    /// <summary>The directions downloaded for translation on this device, with their size and a Remove command.</summary>
    public ObservableCollection<LocalTranslationModelItemViewModel> InstalledTranslationModels { get; } = [];

    /// <summary>False: show <see cref="Translator.LocalTranslation_InstalledNone"/> instead of the list and the total.</summary>
    [ObservableProperty]
    public partial bool HasInstalledTranslationModels { get; set; }

    /// <summary>"Total: 74 MB".</summary>
    [ObservableProperty]
    public partial string InstalledTranslationModelsTotalText { get; set; } = string.Empty;

    /// <summary>The key-sentences card of the reader (on by default).</summary>
    [ObservableProperty]
    public partial bool IsKeySentencesEnabled { get; set; }

    public override async void OnNavigatedTo(NavigationMode mode, object? parameters)
        => await InitializeAsync(mode, parameters);

    public async Task InitializeAsync(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedTo(mode, parameters);
        await RefreshAsync();
    }

    public void Receive(IntelligenceAccessChanged message) => _ = RefreshAsync();

    public void Receive(AiProvidersChanged message) => _ = ExecuteUIThread(() =>
    {
        ApplyProviders();
        ApplySorting(_sorting.State);
        ApplyAssistant(_assistantProvider.State);
    });

    public void Receive(LocalTranslationModelsChanged message) => _ = LoadInstalledTranslationModelsAsync();

    /// <summary>The ChatGPT row shows the account state (not connected, agreement needed...), which can change without a provider change.</summary>
    public void Receive(ChatGptAccountChanged message) => _ = ExecuteUIThread(() =>
    {
        ApplyProviders();
        ApplySorting(_sorting.State);
        ApplyAssistant(_assistantProvider.State);
    });

    public void Receive(PreferenceChangedMessage message)
    {
        if (message.PropertyName == nameof(IPreferencesService.AiTranslationProviderId))
            _ = ExecuteUIThread(ApplyProviders);
        else if (message.PropertyName == nameof(IPreferencesService.IsKeySentencesEnabled))
            _ = ExecuteUIThread(() => IsKeySentencesEnabled = _preferencesService.IsKeySentencesEnabled);
    }

    private async Task RefreshAsync()
    {
        await ExecuteUIThread(() =>
        {
            ApplyAccess();
            ApplyProviders();
            ApplySorting(_sorting.State);
            ApplyAssistant(_assistantProvider.State);
        });
        await LoadInstalledTranslationModelsAsync();
        await LoadMailboxesAsync();
    }

    protected override void RegisterRecipients()
    {
        base.RegisterRecipients();
        Messenger.Register<IntelligenceAccessChanged>(this);
        Messenger.Register<AiProvidersChanged>(this);
        Messenger.Register<LocalTranslationModelsChanged>(this);
        Messenger.Register<PreferenceChangedMessage>(this);
        Messenger.Register<ChatGptAccountChanged>(this);
        Messenger.Register<MailSortingStateChanged>(this);
        Messenger.Register<AssistantProviderStateChanged>(this);
    }

    protected override void UnregisterRecipients()
    {
        base.UnregisterRecipients();
        Messenger.Unregister<IntelligenceAccessChanged>(this);
        Messenger.Unregister<AiProvidersChanged>(this);
        Messenger.Unregister<LocalTranslationModelsChanged>(this);
        Messenger.Unregister<PreferenceChangedMessage>(this);
        Messenger.Unregister<ChatGptAccountChanged>(this);
        Messenger.Unregister<MailSortingStateChanged>(this);
        Messenger.Unregister<AssistantProviderStateChanged>(this);
    }

    partial void OnSelectedTranslationEngineChoiceChanged(AiProviderChoice? value)
    {
        // A list rebuild clears the selection of a bound combo box; only a real choice is saved.
        if (_isApplyingProviders || value is null || value.Id == _preferencesService.AiTranslationProviderId)
            return;

        // The preference sends PreferenceChangedMessage; the access service recomputes Translation from it.
        _preferencesService.AiTranslationProviderId = value.Id;
        TranslationEngineWarning = string.Empty;
    }

    partial void OnIsKeySentencesEnabledChanged(bool value)
    {
        if (_preferencesService.IsKeySentencesEnabled != value)
            _preferencesService.IsKeySentencesEnabled = value;
    }

    [RelayCommand]
    private async Task RemoveTranslationModelAsync(LocalTranslationModelItemViewModel? model)
    {
        if (model is null || model.IsRemoving)
            return;

        await ExecuteUIThread(() => model.IsRemoving = true);
        try
        {
            // The service sends LocalTranslationModelsChanged, which reloads the list.
            await _localTranslation.RemoveAsync(model.Pair).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _dialogService.InfoBarMessage(Translator.GeneralTitle_Error, Translator.LocalTranslation_RemoveFailed, InfoBarMessageType.Error);
        }
        finally
        {
            await ExecuteUIThread(() => model.IsRemoving = false);
        }
    }

    private async Task LoadInstalledTranslationModelsAsync()
    {
        IReadOnlyList<LocalTranslationModelInfo> installed;
        try
        {
            installed = _localTranslation.IsSupported
                ? await _localTranslation.GetInstalledModelsAsync(CancellationToken.None).ConfigureAwait(false)
                : [];
        }
        catch (Exception)
        {
            installed = [];
        }

        var items = installed
            .Select(model => new LocalTranslationModelItemViewModel(
                model.Pair,
                LocalTranslationText.PairName(model.Pair),
                string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_ModelDetailFormat, LocalTranslationText.Megabytes(model.SizeInBytes), model.Version),
                model.SizeInBytes,
                RemoveTranslationModelCommand))
            .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var total = installed.Sum(static model => model.SizeInBytes);

        await ExecuteUIThread(() =>
        {
            IsLocalTranslationSupported = _localTranslation.IsSupported;
            if (items.Count != InstalledTranslationModels.Count ||
                !items.Zip(InstalledTranslationModels).All(pair => pair.First.HasSameContent(pair.Second)))
            {
                InstalledTranslationModels.Clear();
                foreach (var item in items)
                    InstalledTranslationModels.Add(item);
            }

            HasInstalledTranslationModels = InstalledTranslationModels.Count > 0;
            InstalledTranslationModelsTotalText = string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_TotalFormat, LocalTranslationText.Megabytes(total));
        });
    }

    [RelayCommand]
    private void AddOpenAiCompatibleProvider()
        => Messenger.Send(new BreadcrumbNavigationRequested(Translator.AiProvider_NewTitle, WinoPage.AiProviderPage, AiProviderKind.OpenAiCompatible));

    [RelayCommand]
    private void AddClaudeProvider()
        => Messenger.Send(new BreadcrumbNavigationRequested(Translator.AiProvider_NewTitle, WinoPage.AiProviderPage, AiProviderKind.Claude));

    /// <summary>
    /// "ChatGPT with my subscription". The device has one ChatGPT account, so a stored ChatGPT provider opens instead of
    /// a second one.
    /// </summary>
    [RelayCommand]
    private void AddChatGptProvider()
    {
        if (_aiProviders.Providers.FirstOrDefault(provider => provider.Kind == AiProviderKind.ChatGpt) is { } existing)
            Messenger.Send(new BreadcrumbNavigationRequested(existing.Name, WinoPage.AiProviderPage, existing.Id));
        else
            Messenger.Send(new BreadcrumbNavigationRequested(Translator.AiProvider_NewTitle, WinoPage.AiProviderPage, AiProviderKind.ChatGpt));
    }

    /// <summary>
    /// The well-known services the "Add a provider" list offers after the provider kinds, in display order. A view
    /// shows each with <see cref="AiProviderPreset.Name"/> and <see cref="AiProviderPreset.Description"/> and passes
    /// its <see cref="AiProviderPreset.Id"/> to <see cref="AddPresetProviderCommand"/>.
    /// </summary>
    public ImmutableArray<AiProviderPreset> ProviderPresets => AiProviderPresets.All;

    /// <summary>Opens a new OpenAI-compatible provider filled from the preset with this id. The page receives the id as its parameter.</summary>
    [RelayCommand]
    private void AddPresetProvider(string? presetId)
    {
        if (AiProviderPresets.Find(presetId) is { } preset)
            Messenger.Send(new BreadcrumbNavigationRequested(Translator.AiProvider_NewTitle, WinoPage.AiProviderPage, preset.Id));
    }

    [RelayCommand]
    private void OpenProvider(AiProviderItemViewModel? provider)
    {
        if (provider != null)
            Messenger.Send(new BreadcrumbNavigationRequested(provider.Name, WinoPage.AiProviderPage, provider.Id));
    }

    partial void OnSelectedWritingToolsChoiceChanged(AiProviderChoice? value)
    {
        // A list rebuild clears the selection of a bound combo box; only a real choice is saved.
        if (_isApplyingProviders || value is null || value.Id == _aiProviders.WritingToolsProvider?.Id)
            return;

        _ = SelectWritingToolsProviderAsync(value.Id);
    }

    private async Task SelectWritingToolsProviderAsync(Guid? id)
    {
        try
        {
            await _aiProviders.SelectForWritingToolsAsync(id).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _dialogService.InfoBarMessage(Translator.GeneralTitle_Error, Translator.AiProvider_SaveFailed, InfoBarMessageType.Error);
        }

        await ExecuteUIThread(ApplyProviders);
    }

    private void ApplyProviders()
    {
        var selectedId = _aiProviders.WritingToolsProvider?.Id;
        var providers = _aiProviders.Providers
            .OrderBy(provider => provider.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var items = providers.Select(provider => CreateProviderItem(provider, provider.Id == selectedId)).ToList();
        List<AiProviderChoice> choices =
        [
            new(null, Translator.AiProviders_WritingToolsNone),
            .. providers.Select(provider => new AiProviderChoice(provider.Id, provider.Name))
        ];

        var translationProviderId = _preferencesService.AiTranslationProviderId;
        List<AiProviderChoice> translationChoices = [];
        if (_localTranslation.IsSupported || translationProviderId is null)
            translationChoices.Add(new(null, Translator.LocalTranslation_EngineOnDevice));
        translationChoices.AddRange(providers.Select(provider => new AiProviderChoice(provider.Id, provider.Name)));

        _isApplyingProviders = true;
        try
        {
            if (!items.SequenceEqual(Providers))
            {
                Providers.Clear();
                foreach (var item in items)
                    Providers.Add(item);
            }

            if (!choices.SequenceEqual(WritingToolsChoices))
            {
                WritingToolsChoices.Clear();
                foreach (var choice in choices)
                    WritingToolsChoices.Add(choice);
            }

            HasProviders = Providers.Count > 0;
            SelectedWritingToolsChoice = WritingToolsChoices.FirstOrDefault(choice => choice.Id == selectedId) ?? WritingToolsChoices[0];

            if (!translationChoices.SequenceEqual(TranslationEngineChoices))
            {
                TranslationEngineChoices.Clear();
                foreach (var choice in translationChoices)
                    TranslationEngineChoices.Add(choice);
            }

            // No silent fallback: a removed provider leaves no selection and a warning, never "On this device".
            SelectedTranslationEngineChoice = TranslationEngineChoices.FirstOrDefault(choice => choice.Id == translationProviderId);
            TranslationEngineWarning = SelectedTranslationEngineChoice is null && translationProviderId is not null
                ? Translator.LocalTranslation_ProviderMissing
                : string.Empty;
        }
        finally
        {
            _isApplyingProviders = false;
        }
    }

    private AiProviderItemViewModel CreateProviderItem(AiProvider provider, bool isWritingToolsProvider)
    {
        var isIncomplete = !AiProviderDefaults.IsComplete(provider);
        var detail = provider.Kind switch
        {
            // The account state says what to do; "Incomplete" would not.
            AiProviderKind.ChatGpt when DescribeChatGptAccount(_chatGpt.State) is { Length: > 0 } accountState => accountState,
            AiProviderKind.ChatGpt when !isIncomplete => $"{provider.Model} · {Translator.ChatGpt_UsingPlan}",
            _ when isIncomplete => Translator.AiProviders_Incomplete,
            AiProviderKind.OpenAiCompatible => $"{provider.Model} · {provider.Endpoint}",
            _ => provider.Model,
        };

        return new(provider.Id,
                   provider.Kind,
                   provider.Name,
                   detail,
                   KindName(provider.Kind),
                   isWritingToolsProvider,
                   isIncomplete,
                   OpenProviderCommand);
    }

    private static string KindName(AiProviderKind kind) => kind switch
    {
        AiProviderKind.Claude => Translator.AiProviders_KindClaude,
        AiProviderKind.ChatGpt => Translator.AiProviders_KindChatGpt,
        _ => Translator.AiProviders_KindOpenAiCompatible,
    };

    /// <summary>What the ChatGPT account still needs, in a few words; empty when it is ready.</summary>
    private static string DescribeChatGptAccount(ChatGptAccountState state) => state.Status switch
    {
        ChatGptAccountStatus.SignedOut => Translator.ChatGpt_StatusNotConnected,
        ChatGptAccountStatus.NeedsSignIn => Translator.ChatGpt_StatusNeedsSignIn,
        ChatGptAccountStatus.PlanUsageDisabled => Translator.ChatGpt_StatusPlanDisabled,
        _ when state.NeedsConsent => Translator.ChatGpt_StatusNeedsConsent,
        _ => string.Empty,
    };

    [RelayCommand]
    private void OpenIntelligencePage()
        => Messenger.Send(new SettingsRootNavigationRequested(WinoPage.WinoIntelligencePage));

    [RelayCommand]
    private void OpenMailClassification() => OpenSubPage(WinoPage.MailClassificationPage);

    [RelayCommand]
    private void OpenVoiceControl() => OpenSubPage(WinoPage.VoiceControlSettingsPage);

    [RelayCommand]
    private void OpenVoiceBrain() => OpenSubPage(WinoPage.VoiceBrainPage);

    [RelayCommand]
    private void OpenDailyBriefing() => Messenger.Send(new DailyBriefingOpenRequested());

    [RelayCommand]
    private void OpenMailClassificationAccount(WinoIntelligenceMailboxItemViewModel? mailbox)
    {
        if (mailbox != null && IsMailClassificationVisible)
            Messenger.Send(new BreadcrumbNavigationRequested(mailbox.Address, WinoPage.WinoIntelligenceManagementPage, mailbox.LocalAccountId));
    }

    [RelayCommand]
    private async Task ToggleIntelligenceMailboxAsync(WinoIntelligenceMailboxItemViewModel? mailbox)
    {
        if (mailbox == null || mailbox.IsChangingEnabled)
            return;

        var requested = !mailbox.IsEnabled;
        if (requested && !_intelligenceAccess.IsAvailable(IntelligenceFeatures.Classification))
            return;

        await ExecuteUIThread(() => mailbox.IsChangingEnabled = true);
        try
        {
            var account = await _accountService.GetAccountAsync(mailbox.LocalAccountId).ConfigureAwait(false);
            if (account == null)
                return;

            // Turning sorting off keeps the results already on this device, as the account's own page does; deleting
            // them is a separate, confirmed action there.
            if (!requested)
                await _classificationCoordinator.CancelAsync(account.Id).ConfigureAwait(false);

            account.Preferences.IsSemanticIndexingEnabled = requested;
            await _accountService.UpdateAccountAsync(account).ConfigureAwait(false);
            await ExecuteUIThread(() => mailbox.IsEnabled = requested);
            Messenger.Send(new IntelligenceMetadataChanged(account.Id, new HashSet<string>(StringComparer.Ordinal), IntelligenceMetadataChangeScope.MailboxReset));
        }
        catch (Exception exception)
        {
            await ExecuteUIThread(() =>
            {
                // The switch is bound one way: pulse the value so the stored preference shows again.
                mailbox.IsEnabled = requested;
                mailbox.IsEnabled = !requested;
            });
            _dialogService.InfoBarMessage(Translator.GeneralTitle_Error, exception.Message, InfoBarMessageType.Error);
        }
        finally
        {
            await ExecuteUIThread(() => mailbox.IsChangingEnabled = false);
        }
    }

    partial void OnSelectedDefaultTranslationLanguageChanged(AiTranslateLanguageOption? value)
    {
        if (_isAiLanguageInitialized && value is not null)
            _preferencesService.AiDefaultTranslationLanguageCode = value.Code;
    }

    partial void OnSelectedSummarizeLanguageChanged(AiTranslateLanguageOption? value)
    {
        if (_isAiLanguageInitialized && value is not null)
            _preferencesService.AiSummarizeLanguageCode = value.Code;
    }

    private void ApplyAccess()
    {
        IsNotConfigured = _intelligenceAccess.Available == IntelligenceFeatures.None;
        IsMailClassificationVisible = _settingsCatalog.IsVisible(WinoPage.MailClassificationPage);
        IsVoiceControlVisible = _settingsCatalog.IsVisible(WinoPage.VoiceControlSettingsPage);
        IsVoiceBrainVisible = _settingsCatalog.IsVisible(WinoPage.VoiceBrainPage);
    }

    private void OpenSubPage(WinoPage page)
    {
        if (_settingsCatalog.IsVisible(page))
            Messenger.Send(new BreadcrumbNavigationRequested(SettingsCatalog.Title(page), page));
    }

    private AiTranslateLanguageOption? FindAiLanguageOption(string languageCode)
        => (string.IsNullOrWhiteSpace(languageCode) ? null : AvailableAiLanguages.Find(candidate => candidate.Code == languageCode))
           ?? AvailableAiLanguages.Find(candidate => candidate.Code == "en-US")
           ?? AvailableAiLanguages.FirstOrDefault();

    private async Task LoadMailboxesAsync()
    {
        var canEnable = _intelligenceAccess.IsAvailable(IntelligenceFeatures.Classification);
        var items = new List<WinoIntelligenceMailboxItemViewModel>();
        var error = string.Empty;
        try
        {
            foreach (var account in await _accountService.GetAccountsAsync().ConfigureAwait(false) ?? [])
            {
                var state = await _classificationCoordinator.GetStateAsync(account.Id).ConfigureAwait(false);
                items.Add(CreateMailboxItem(account, state?.ProcessedMessageCount ?? 0, canEnable));
            }
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }

        await ExecuteUIThread(() =>
        {
            ApplyMailboxes(items);
            IntelligenceDataError = error;
        });
    }

    private WinoIntelligenceMailboxItemViewModel CreateMailboxItem(MailAccount account, int processedMessageCount, bool canEnable)
    {
        var isEnabled = account.Preferences?.IsSemanticIndexingEnabled == true;
        var isSupported = RemoteMessageIdentity.IsSupported(account.ProviderType);
        return new()
        {
            LocalAccountId = account.Id,
            Address = account.Address,
            ProviderType = account.ProviderType,
            SpecialProvider = account.SpecialImapProvider,
            Account = account,
            IsEnabled = isEnabled,
            // An unsupported account can still be turned off, never on.
            CanToggle = isEnabled || (canEnable && isSupported),
            IsSortingSupported = isSupported,
            IntelligenceSummary = processedMessageCount > 0
                ? string.Format(Translator.IsSingular(processedMessageCount) ? Translator.SemanticIndex_IndexedCount_Singular : Translator.SemanticIndex_IndexedCount, processedMessageCount)
                : Translator.WinoIntelligence_Classification_NoneYet,
            ToggleEnabledCommand = ToggleIntelligenceMailboxCommand,
            OpenCommand = OpenMailClassificationAccountCommand,
            IsInDailyBriefing = account.Preferences?.IsDailyBriefingEnabled ?? true,
        };
    }

    /// <summary>Rebuilding an unchanged list recreates every row, which makes the page flash.</summary>
    private void ApplyMailboxes(IEnumerable<WinoIntelligenceMailboxItemViewModel> items)
    {
        var ordered = items.OrderBy(item => item.Address, StringComparer.OrdinalIgnoreCase).ToList();
        if (ordered.Count == IntelligenceMailboxes.Count &&
            ordered.Zip(IntelligenceMailboxes).All(pair => pair.First.HasSameContent(pair.Second)))
        {
            return;
        }

        IntelligenceMailboxes.Clear();
        foreach (var item in ordered)
            IntelligenceMailboxes.Add(item);
    }
}
