#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.Client.Navigation;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Navigation;

namespace Wino.Mail.ViewModels.Common;

/// <summary>
/// Adds or edits one AI provider: its name, address, key and model, a test request, and its removal. The navigation
/// parameter is the provider's id, the <see cref="AiProviderKind"/> of a new one, or the <see cref="AiProviderPreset.Id"/> of a
/// well-known service, which opens a new OpenAI-compatible provider filled from that preset. The ChatGPT kind's own members
/// are in AiProviderPageViewModel.ChatGpt.cs.
/// </summary>
public partial class AiProviderPageViewModel : CoreBaseViewModel
{
    private static readonly Uri ClaudeConsoleUri = new("https://platform.claude.com/settings/keys");

    private readonly IAiProviderService _aiProviders;
    private readonly IMailDialogService _dialogService;
    private readonly IExternalLauncher _externalLauncher;
    private readonly IChatGptAccountService _chatGpt;

    private CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _operation;
    private Guid _providerId = Guid.NewGuid();
    private AiProviderDefaults _defaults = AiProviderDefaults.For(AiProviderKind.OpenAiCompatible);
    private AiProviderPreset? _preset;
    private bool _presetRequiresApiKey;
    private bool _hasStoredApiKey;
    private string _storedEndpoint = string.Empty;
    private bool _showsValidation;
    private bool _showsModelValidation;

    public AiProviderPageViewModel(IMessenger messenger,
                                   IAiProviderService aiProviders,
                                   IMailDialogService dialogService,
                                   IExternalLauncher externalLauncher,
                                   IChatGptAccountService chatGpt) : base(messenger)
    {
        _aiProviders = aiProviders;
        _dialogService = dialogService;
        _externalLauncher = externalLauncher;
        _chatGpt = chatGpt;
    }

    public ObservableCollection<string> AvailableModels { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClaude))]
    [NotifyPropertyChangedFor(nameof(IsChatGpt))]
    [NotifyPropertyChangedFor(nameof(IsApiKeyVisible))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(LoadModelsCommand))]
    [NotifyPropertyChangedFor(nameof(IsClaudeNoticeVisible))]
    [NotifyPropertyChangedFor(nameof(IsEndpointVisible))]
    [NotifyPropertyChangedFor(nameof(IsUnencryptedWarningVisible))]
    [NotifyPropertyChangedFor(nameof(IsApiKeyRequired))]
    [NotifyPropertyChangedFor(nameof(ApiKeyDescription))]
    public partial AiProviderKind Kind { get; set; }

    /// <summary>What the well-known service of this provider means for the user (who receives the mail text, its terms, or that the server must run here). Empty without a preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPresetNoticeVisible))]
    public partial string PresetNotice { get; set; } = string.Empty;

    /// <summary>The text of the link to the service's key page. Empty when the preset has no key page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPresetKeyLinkVisible))]
    [NotifyCanExecuteChangedFor(nameof(OpenPresetKeyPageCommand))]
    public partial string PresetKeyLinkText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    public partial bool IsNew { get; set; } = true;

    [ObservableProperty]
    public partial string PageTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnencryptedWarningVisible))]
    [NotifyPropertyChangedFor(nameof(ApiKeyStatus))]
    public partial string Endpoint { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Model { get; set; } = string.Empty;

    /// <summary>A key the user types. The stored key is never read back into it.</summary>
    [ObservableProperty]
    public partial string ApiKey { get; set; } = string.Empty;

    /// <summary>Remove the stored key when saving.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiKeyStatus))]
    [NotifyPropertyChangedFor(nameof(CanRemoveApiKey))]
    [NotifyCanExecuteChangedFor(nameof(RemoveApiKeyCommand))]
    public partial bool IsStoredApiKeyRemoved { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    public partial string NameError { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEndpointError))]
    public partial string EndpointError { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasApiKeyError))]
    public partial string ApiKeyError { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModelError))]
    public partial string ModelError { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RemoveCommand), nameof(TestCommand), nameof(LoadModelsCommand), nameof(StopOperationCommand))]
    public partial bool IsLoadingModels { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModelsMessage))]
    public partial string ModelsMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsModelsMessageError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RemoveCommand), nameof(TestCommand), nameof(LoadModelsCommand), nameof(StopOperationCommand))]
    public partial bool IsTesting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestMessage))]
    public partial string TestMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsTestSucceeded { get; set; }

    [ObservableProperty]
    public partial bool IsTestFailed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(RemoveCommand), nameof(TestCommand), nameof(LoadModelsCommand))]
    public partial bool IsSaving { get; set; }

    public bool IsClaude => Kind == AiProviderKind.Claude;
    public bool IsClaudeNoticeVisible => IsClaude;
    public bool IsEndpointVisible => _defaults.HasEditableEndpoint;
    public bool IsApiKeyRequired => _defaults.RequiresApiKey || _presetRequiresApiKey;
    public bool IsPresetNoticeVisible => PresetNotice.Length > 0;
    public bool IsPresetKeyLinkVisible => PresetKeyLinkText.Length > 0;
    public bool CanRemove => !IsNew;
    public bool IsBusy => IsLoadingModels || IsTesting || IsSaving;

    public bool HasNameError => NameError.Length > 0;
    public bool HasEndpointError => EndpointError.Length > 0;
    public bool HasApiKeyError => ApiKeyError.Length > 0;
    public bool HasModelError => ModelError.Length > 0;
    public bool HasModelsMessage => ModelsMessage.Length > 0;
    public bool HasTestMessage => TestMessage.Length > 0;

    public string ApiKeyDescription => IsApiKeyRequired
        ? Translator.AiProvider_ApiKeyRequiredDescription
        : Translator.AiProvider_ApiKeyOptionalDescription;

    public string ApiKeyStatus => !_hasStoredApiKey
        ? Translator.AiProvider_ApiKeyNone
        : IsStoredApiKeyRemoved ? Translator.AiProvider_ApiKeyWillBeRemoved
        : IsStoredApiKeyReused ? Translator.AiProvider_ApiKeyStored : Translator.AiProvider_ApiKeyNotReused;

    /// <summary>The service sends the stored key only to the address it was saved with (same scheme, host and port).</summary>
    private bool IsStoredApiKeyReused => !IsEndpointVisible || AiProviderDefaults.IsSameOrigin(_storedEndpoint, Endpoint);

    public bool CanRemoveApiKey => _hasStoredApiKey && !IsStoredApiKeyRemoved;

    /// <summary>Plain http to another machine: the mail text crosses the network unencrypted.</summary>
    public bool IsUnencryptedWarningVisible
        => IsEndpointVisible &&
           AiProviderDefaults.IsValidEndpoint(Endpoint) &&
           Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var uri) &&
           uri.Scheme == Uri.UriSchemeHttp &&
           !uri.IsLoopback;

    public override void OnNavigatedTo(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedTo(mode, parameters);

        _lifetime.Dispose();
        _lifetime = new CancellationTokenSource();

        var provider = parameters is Guid id ? _aiProviders.Providers.FirstOrDefault(candidate => candidate.Id == id) : null;
        if (provider != null)
        {
            Load(provider);
        }
        else if (parameters is AiProviderKind kind)
        {
            LoadNew(kind);
        }
        else if (parameters is string presetId && AiProviderPresets.Find(presetId) is { } preset)
        {
            LoadPreset(preset);
        }
        else
        {
            Messenger.Send(new BackBreadcrumNavigationRequested());
        }
    }

    public override void OnNavigatedFrom(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedFrom(mode, parameters);
        _lifetime.Cancel();
        SignOutUnusedChatGpt();
    }

    public override void OnPageLoaded()
    {
        base.OnPageLoaded();

        // An account that is ready when the page opens: its models load and a pending first-use notice shows.
        if (IsChatGpt && _chatGpt.State is { IsReady: true } state)
            _ = OnChatGptReadyAsync(state);
    }

    partial void OnNameChanged(string value) => UpdateValidation();

    partial void OnEndpointChanged(string value) => UpdateValidation();

    partial void OnModelChanged(string value) => UpdateValidation();

    partial void OnApiKeyChanged(string value)
    {
        // A typed key replaces the stored one, so it is no longer "removed".
        if (!string.IsNullOrWhiteSpace(value))
            IsStoredApiKeyRemoved = false;

        UpdateValidation();
    }

    partial void OnIsStoredApiKeyRemovedChanged(bool value) => UpdateValidation();

    private bool CanRunOperation() => !IsBusy && !IsChatGptSigningIn && !IsChatGptDisconnecting;

    /// <summary>Test and Load models: a ChatGPT account sends nothing before it is ready (signed in, plan usage, consent).</summary>
    private bool CanRunProviderRequest() => CanRunOperation() && (!IsChatGpt || IsChatGptReady);

    private bool CanStopOperation() => IsTesting || IsLoadingModels;

    private bool CanRemoveProvider() => !IsNew && CanRunOperation();

    [RelayCommand(CanExecute = nameof(CanRemoveApiKey))]
    private void RemoveApiKey()
    {
        ApiKey = string.Empty;
        IsStoredApiKeyRemoved = true;
    }

    [RelayCommand(CanExecute = nameof(CanRunProviderRequest))]
    private async Task LoadModelsAsync()
    {
        _showsValidation = true;
        if (!UpdateValidation(requiresModel: false))
            return;

        var draft = CreateDraft();
        IsLoadingModels = true;
        ModelsMessage = Translator.AiProvider_LoadingModels;
        IsModelsMessageError = false;

        if (IsChatGpt)
        {
            await LoadAccountModelsAsync().ConfigureAwait(false);
            return;
        }

        IReadOnlyList<string>? models = null;
        var message = string.Empty;
        try
        {
            models = await RunOperationAsync(token => _aiProviders.ListModelsAsync(draft, token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            message = DescribeError(exception);
        }

        await ExecuteUIThread(() =>
        {
            IsLoadingModels = false;
            IsModelsMessageError = message.Length > 0;
            ModelsMessage = models switch
            {
                null => message,
                { Count: 0 } => Translator.AiProvider_NoModels,
                { Count: 1 } => Translator.AiProvider_ModelLoaded,
                _ => string.Format(Translator.AiProvider_ModelsLoaded, models.Count)
            };

            if (models is not { Count: > 0 })
                return;

            AvailableModels.Clear();
            foreach (var model in models.Order(StringComparer.OrdinalIgnoreCase))
                AvailableModels.Add(model);

            if (string.IsNullOrWhiteSpace(Model))
                Model = AvailableModels[0];
        });
    }

    /// <summary>ChatGPT: the account's own list (<see cref="ChatGptModels"/>), shown by name and stored by id.</summary>
    private async Task LoadAccountModelsAsync()
    {
        int? count = null;
        var message = string.Empty;
        Exception? failure = null;
        try
        {
            count = await RunOperationAsync(LoadChatGptModelsAsync).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            failure = exception;
            message = DescribeError(exception);
        }

        await ExecuteUIThread(() =>
        {
            IsLoadingModels = false;
            IsModelsMessageError = message.Length > 0;
            ModelsMessage = count switch
            {
                null => message,
                0 => Translator.AiProvider_Error_ChatGptNoModel,
                1 => Translator.AiProvider_ModelLoaded,
                _ => string.Format(Translator.AiProvider_ModelsLoaded, count.Value)
            };
        });

        if (failure is not null && IsUsageLimit(failure))
            await ShowChatGptUsageLimitAsync(message).ConfigureAwait(false);
    }

    [RelayCommand(CanExecute = nameof(CanRunProviderRequest))]
    private async Task TestAsync()
    {
        _showsValidation = true;
        _showsModelValidation = true;
        if (!UpdateValidation())
            return;

        var draft = CreateDraft();
        IsTesting = true;
        IsTestSucceeded = false;
        IsTestFailed = false;
        TestMessage = Translator.AiProvider_Testing;

        var succeeded = false;
        var message = string.Empty;
        Exception? failure = null;
        try
        {
            await RunOperationAsync(async token =>
            {
                await _aiProviders.TestAsync(draft, token).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);

            succeeded = true;
            message = Translator.AiProvider_TestSucceeded;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            failure = exception;
            message = DescribeError(exception);
        }

        await ExecuteUIThread(() =>
        {
            IsTesting = false;
            IsTestSucceeded = succeeded;
            IsTestFailed = !succeeded && message.Length > 0;
            TestMessage = message;
        });

        if (failure is not null && IsUsageLimit(failure))
            await ShowChatGptUsageLimitAsync(message).ConfigureAwait(false);
    }

    [RelayCommand(CanExecute = nameof(CanStopOperation))]
    private void StopOperation()
    {
        try
        {
            _operation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The operation ended while the button was pressed.
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private async Task SaveAsync()
    {
        _showsValidation = true;
        _showsModelValidation = true;
        if (!UpdateValidation())
            return;

        var draft = CreateDraft();
        IsSaving = true;
        var failed = false;
        try
        {
            // Not tied to the page: a save that started completes even when the page closes.
            await _aiProviders.SaveAsync(draft).ConfigureAwait(false);
            await ExecuteUIThread(() =>
            {
                ApiKey = string.Empty;
                Messenger.Send(new BackBreadcrumNavigationRequested());
            });
        }
        catch (Exception)
        {
            failed = true;
            _dialogService.InfoBarMessage(Translator.GeneralTitle_Error, Translator.AiProvider_SaveFailed, InfoBarMessageType.Error);
        }
        finally
        {
            await ExecuteUIThread(() => IsSaving = false);
        }

        // The page was left while the save ran: leaving skipped the unused sign-in, which is now known to stay unused.
        if (failed && _lifetime.IsCancellationRequested)
            await ExecuteUIThread(SignOutUnusedChatGpt);
    }

    [RelayCommand(CanExecute = nameof(CanRemoveProvider))]
    private async Task RemoveAsync()
    {
        var name = string.IsNullOrWhiteSpace(Name) ? PageTitle : Name.Trim();
        var confirmed = await _dialogService.ShowConfirmationDialogAsync(IsChatGpt ? Translator.ChatGpt_RemoveConfirmMessage : Translator.AiProvider_RemoveConfirmMessage,
                                                                         string.Format(Translator.AiProvider_RemoveConfirmTitle, name),
                                                                         Translator.Buttons_Remove);
        if (!confirmed)
            return;

        IsSaving = true;
        try
        {
            await _aiProviders.RemoveAsync(_providerId).ConfigureAwait(false);
            await ExecuteUIThread(() => Messenger.Send(new BackBreadcrumNavigationRequested()));
        }
        catch (Exception)
        {
            _dialogService.InfoBarMessage(Translator.GeneralTitle_Error, Translator.AiProvider_RemoveFailed, InfoBarMessageType.Error);
        }
        finally
        {
            await ExecuteUIThread(() => IsSaving = false);
        }
    }

    [RelayCommand]
    private Task OpenClaudeConsoleAsync() => _externalLauncher.LaunchUriAsync(ClaudeConsoleUri, _lifetime.Token);

    private bool CanOpenPresetKeyPage() => _preset?.KeyPage is not null;

    /// <summary>Opens the page where the preset's service creates API keys, in the system browser.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenPresetKeyPage))]
    private Task OpenPresetKeyPageAsync()
        => _preset?.KeyPage is { } page ? _externalLauncher.LaunchUriAsync(new Uri(page), _lifetime.Token) : Task.CompletedTask;

    private void Load(AiProvider provider)
    {
        Reset(provider.Kind, provider.Id, isNew: false, provider.HasApiKey);
        _storedEndpoint = provider.Endpoint;
        PageTitle = provider.Name;
        Name = provider.Name;
        Endpoint = provider.Endpoint;
        Model = provider.Model;
        ResetChatGpt();

        // A saved provider keeps no preset; a cloud service is recognized by its address so its notice still shows.
        // The key stays optional here, as for any OpenAI-compatible provider.
        if (provider.Kind == AiProviderKind.OpenAiCompatible && AiProviderPresets.MatchCloud(provider.Endpoint) is { } preset)
            ShowPreset(preset);
    }

    private void LoadNew(AiProviderKind kind)
    {
        Reset(kind, Guid.NewGuid(), isNew: true, hasStoredApiKey: false);
        PageTitle = Translator.AiProvider_NewTitle;
        Name = _defaults.Name;
        Endpoint = _defaults.Endpoint;
        Model = _defaults.Model;
        ResetChatGpt();
    }

    private void LoadPreset(AiProviderPreset preset)
    {
        LoadNew(AiProviderKind.OpenAiCompatible);
        ShowPreset(preset);
        _presetRequiresApiKey = preset.RequiresApiKey;
        Name = preset.Name;
        Endpoint = preset.Endpoint;
        OnPropertyChanged(nameof(IsApiKeyRequired));
        OnPropertyChanged(nameof(ApiKeyDescription));
    }

    private void ShowPreset(AiProviderPreset preset)
    {
        _preset = preset;
        PresetNotice = preset.Notice;
        PresetKeyLinkText = preset.KeyPage is null ? string.Empty : preset.KeyPageLinkText;
    }

    private void Reset(AiProviderKind kind, Guid id, bool isNew, bool hasStoredApiKey)
    {
        _providerId = id;
        _defaults = AiProviderDefaults.For(kind);
        _hasStoredApiKey = hasStoredApiKey;
        _storedEndpoint = string.Empty;
        _showsValidation = false;
        _showsModelValidation = false;
        _preset = null;
        _presetRequiresApiKey = false;
        PresetNotice = string.Empty;
        PresetKeyLinkText = string.Empty;

        Kind = kind;
        IsNew = isNew;
        ApiKey = string.Empty;
        IsStoredApiKeyRemoved = false;
        AvailableModels.Clear();
        ModelsMessage = string.Empty;
        IsModelsMessageError = false;
        TestMessage = string.Empty;
        IsTestSucceeded = false;
        IsTestFailed = false;

        OnPropertyChanged(nameof(ApiKeyStatus));
        OnPropertyChanged(nameof(CanRemoveApiKey));
        OnPropertyChanged(nameof(IsApiKeyRequired));
        OnPropertyChanged(nameof(ApiKeyDescription));
        RemoveApiKeyCommand.NotifyCanExecuteChanged();
        OpenPresetKeyPageCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Shows the errors once the user tried an action, and tells whether the fields are valid. Loading the models needs no
    /// model: a model error shown by an earlier Test must not block the list that fixes it.
    /// </summary>
    private bool UpdateValidation(bool requiresModel = true)
    {
        var nameError = string.IsNullOrWhiteSpace(Name) ? Translator.AiProvider_NameRequired : string.Empty;
        var endpointError = !IsEndpointVisible || AiProviderDefaults.IsValidEndpoint(Endpoint)
            ? string.Empty
            : AiProviderDefaults.HasCredentials(Endpoint) ? Translator.AiProvider_EndpointHasCredentials : Translator.AiProvider_EndpointInvalid;
        var apiKeyError = IsApiKeyRequired && string.IsNullOrWhiteSpace(ApiKey) && (!_hasStoredApiKey || IsStoredApiKeyRemoved)
            ? Translator.AiProvider_ApiKeyRequired
            : string.Empty;
        var modelError = _showsModelValidation && string.IsNullOrWhiteSpace(Model) ? Translator.AiProvider_ModelRequired : string.Empty;

        NameError = _showsValidation ? nameError : string.Empty;
        EndpointError = _showsValidation ? endpointError : string.Empty;
        ApiKeyError = _showsValidation ? apiKeyError : string.Empty;
        ModelError = modelError;

        return nameError.Length == 0 && endpointError.Length == 0 && apiKeyError.Length == 0 && (!requiresModel || modelError.Length == 0);
    }

    private AiProviderDraft CreateDraft()
    {
        string? apiKey = !string.IsNullOrWhiteSpace(ApiKey)
            ? ApiKey.Trim()
            : IsStoredApiKeyRemoved ? string.Empty : null;

        return new AiProviderDraft(_providerId,
                                   Kind,
                                   Name.Trim(),
                                   IsEndpointVisible ? Endpoint.Trim() : _defaults.Endpoint,
                                   Model.Trim(),
                                   apiKey);
    }

    private async Task<T> RunOperationAsync<T>(Func<CancellationToken, Task<T>> operation)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = source;
        try
        {
            return await operation(source.Token).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.CompareExchange(ref _operation, null, source);
        }
    }

    private string DescribeError(Exception exception)
        => exception is AiProviderException providerException
            ? AiProviderErrorText.Describe(providerException)
            : Translator.AiProvider_Error_Failed;
}
