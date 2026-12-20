#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.Navigation;
using Wino.Core.Domain.Models.Settings;
using Wino.Core.Domain.Models.Voice;
using Wino.Core.Domain.Messaging.Client.Navigation;
using Wino.Core.Domain.Messaging.Client.Shell;
using Wino.Core.Domain.Messaging.UI;
using Wino.Mail.ViewModels.Voice;

namespace Wino.Mail.ViewModels.Common;

/// <summary>A microphone choice. An empty <see cref="Id"/> follows the system default.</summary>
public sealed record MicrophoneOption(string Id, string DisplayName);

/// <summary>
/// Settings › Wino Assistant: whether the assistant is shown, the bubble position, the link to what it remembers, and
/// the sentence that says which provider gets the requests (the provider and the agreement are chosen on the Wino
/// Intelligence page). The shortcuts are set in each platform's page because they register system shortcuts there. The
/// microphone part exists only while <see cref="AssistantDictation.IsAvailable"/>.
/// </summary>
public partial class VoiceControlSettingsPageViewModel : CoreBaseViewModel,
    IRecipient<PreferenceChangedMessage>,
    IRecipient<IntelligenceAccessChanged>,
    IRecipient<AssistantProviderStateChanged>
{
    private readonly IMicrophoneService _microphoneService;
    private readonly IIntelligenceAccessService _intelligenceAccess;
    private readonly IMailDialogService _dialogService;
    private readonly IAssistantProviderService _assistantProvider;
    private readonly SemaphoreSlim _monitorGate = new(1, 1);
    private IDisposable? _levelMonitor;
    private CancellationTokenSource? _monitorCancellation;
    private bool _isActive;
    private bool _isWatchingMicrophones;
    private bool _isLoadingMicrophones;

    public VoiceControlSettingsPageViewModel(
        IMessenger messenger,
        IPreferencesService preferencesService,
        IMicrophoneService microphoneService,
        IIntelligenceAccessService intelligenceAccess,
        IMailDialogService dialogService,
        IAssistantProviderService assistantProvider) : base(messenger)
    {
        PreferencesService = preferencesService;
        _microphoneService = microphoneService;
        _intelligenceAccess = intelligenceAccess;
        _dialogService = dialogService;
        _assistantProvider = assistantProvider;
        IsAvailable = intelligenceAccess.IsAvailable(IntelligenceFeatures.Assistant);
        AssistantStatusText = assistantProvider.State.StatusText;
    }

    [RelayCommand]
    private void OpenVoiceBrain() => Navigate(WinoPage.VoiceBrainPage);

    /// <summary>Opens the Wino Intelligence page, where the assistant's provider and agreement are chosen or withdrawn.</summary>
    [RelayCommand]
    private void OpenAssistantProvider() => Messenger.Send(new SettingsRootNavigationRequested(WinoPage.WinoIntelligencePage));

    /// <summary>
    /// Where the assistant stands and which provider gets the requests ("Wino Assistant sends your requests to …"), or
    /// why it is off. Shown at the top of the page, also when <see cref="IsAvailable"/> is false instead of an empty page.
    /// </summary>
    [ObservableProperty]
    public partial string AssistantStatusText { get; set; } = string.Empty;

    /// <summary>
    /// The microphone card and the voice shortcut are shown only when this is true
    /// (<see cref="AssistantDictation.IsAvailable"/>): requests are typed in this version.
    /// </summary>
    public bool IsVoiceInputVisible => AssistantDictation.IsAvailable;

    public IPreferencesService PreferencesService { get; }

    public ObservableCollection<MicrophoneOption> Microphones { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMicrophoneProblem))]
    public partial bool IsAvailable { get; set; }

    [ObservableProperty]
    public partial MicrophoneOption? SelectedMicrophone { get; set; }

    /// <summary>The selected microphone's input level, 0 to 1, while <see cref="IsTestingMicrophone"/>.</summary>
    [ObservableProperty]
    public partial double MicrophoneLevel { get; set; }

    /// <summary>
    /// The microphone is opened only while the user tests it, so visiting the page never asks for microphone access
    /// or turns on the Windows microphone indicator.
    /// </summary>
    [ObservableProperty]
    public partial bool IsTestingMicrophone { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMicrophoneProblem), nameof(MicrophoneProblemMessage), nameof(IsMicrophoneAccessDenied))]
    public partial MicrophoneAccess MicrophoneAccess { get; set; } = MicrophoneAccess.Allowed;

    public bool HasMicrophoneProblem => IsVoiceInputVisible && IsAvailable && IsVoiceControlEnabled && MicrophoneAccess != MicrophoneAccess.Allowed;

    public bool IsMicrophoneAccessDenied => MicrophoneAccess == MicrophoneAccess.Denied;

    public string MicrophoneProblemMessage => MicrophoneAccess switch
    {
        MicrophoneAccess.Denied => Translator.VoiceControlSettings_Microphone_AccessDenied,
        MicrophoneAccess.NoDevice => Translator.VoiceControlSettings_Microphone_NoDevice,
        MicrophoneAccess.Unavailable => Translator.VoiceControlSettings_Microphone_Unavailable,
        _ => string.Empty
    };

    public bool IsVoiceControlEnabled
    {
        get => PreferencesService.IsVoiceControlEnabled;
        set
        {
            if (PreferencesService.IsVoiceControlEnabled == value) return;
            PreferencesService.IsVoiceControlEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasMicrophoneProblem));
            if (!value)
                IsTestingMicrophone = false;
        }
    }

    /// <summary>
    /// Retired: the bubble no longer reads it. A plan that only shows something always runs at once, and a plan that
    /// changes, sends or deletes always waits for Yes. Kept only until the views drop their switch; then delete it.
    /// </summary>
    public bool IsAutoConfirmEnabled
    {
        get => PreferencesService.IsVoiceAutoConfirmEnabled;
        set
        {
            if (PreferencesService.IsVoiceAutoConfirmEnabled == value) return;

            if (!value)
            {
                PreferencesService.IsVoiceAutoConfirmEnabled = false;
                OnPropertyChanged();
                return;
            }

            _ = ConfirmAutoConfirmAsync();
        }
    }

    private async Task ConfirmAutoConfirmAsync()
    {
        var accepted = false;
        try
        {
            accepted = await _dialogService.ShowConfirmationDialogAsync(
                Translator.VoiceControlSettings_AutoConfirm_DialogMessage,
                Translator.VoiceControlSettings_AutoConfirm_DialogTitle,
                Translator.VoiceControlSettings_AutoConfirm_DialogConfirm);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not ask to turn on voice auto-confirm.");
        }

        // The switch already shows "on"; raising the change puts it back when the user declined.
        await ExecuteUIThread(() =>
        {
            if (accepted)
                PreferencesService.IsVoiceAutoConfirmEnabled = true;
            OnPropertyChanged(nameof(IsAutoConfirmEnabled));
        });
    }
    public VoiceBubblePosition SelectedPosition
    {
        get => PreferencesService.VoiceBubblePosition;
        set
        {
            if (PreferencesService.VoiceBubblePosition == value) return;
            PreferencesService.VoiceBubblePosition = value;
            OnPropertyChanged();
        }
    }

    public override void OnNavigatedTo(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedTo(mode, parameters);

        _isActive = true;
        ApplyAccess(_intelligenceAccess.IsAvailable(IntelligenceFeatures.Assistant));
    }

    public override void OnNavigatedFrom(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedFrom(mode, parameters);

        _isActive = false;
        WatchMicrophones(false);
        IsTestingMicrophone = false;
        _ = StopLevelMonitorAsync();
    }

    protected override void RegisterRecipients()
    {
        base.RegisterRecipients();

        Messenger.Register<PreferenceChangedMessage>(this);
        Messenger.Register<IntelligenceAccessChanged>(this);
        Messenger.Register<AssistantProviderStateChanged>(this);
    }

    protected override void UnregisterRecipients()
    {
        base.UnregisterRecipients();

        Messenger.Unregister<PreferenceChangedMessage>(this);
        Messenger.Unregister<IntelligenceAccessChanged>(this);
        Messenger.Unregister<AssistantProviderStateChanged>(this);
    }

    public void Receive(AssistantProviderStateChanged message)
        => _ = ExecuteUIThread(() => AssistantStatusText = message.State.StatusText);

    public void Receive(PreferenceChangedMessage message)
    {
        switch (message.PropertyName)
        {
            case nameof(IPreferencesService.IsVoiceControlEnabled):
                _ = ExecuteUIThread(() =>
                {
                    OnPropertyChanged(nameof(IsVoiceControlEnabled));
                    OnPropertyChanged(nameof(HasMicrophoneProblem));
                });
                break;
            case nameof(IPreferencesService.VoiceBubblePosition):
                _ = ExecuteUIThread(() => OnPropertyChanged(nameof(SelectedPosition)));
                break;
        }
    }

    public void Receive(IntelligenceAccessChanged message)
        => _ = ExecuteUIThread(() => ApplyAccess(message.Available.HasFlag(IntelligenceFeatures.Assistant)));

    partial void OnSelectedMicrophoneChanged(MicrophoneOption? value)
    {
        if (_isLoadingMicrophones || value is null)
            return;

        if (!string.Equals(PreferencesService.VoiceMicrophoneDeviceId, value.Id, StringComparison.Ordinal))
            PreferencesService.VoiceMicrophoneDeviceId = value.Id;

        if (IsTestingMicrophone)
            _ = RestartLevelMonitorAsync();
    }

    partial void OnIsTestingMicrophoneChanged(bool value)
    {
        if (value)
            _ = RestartLevelMonitorAsync();
        else
            _ = StopLevelMonitorAsync();
    }

    private void Navigate(WinoPage page)
        => Messenger.Send(new BreadcrumbNavigationRequested(SettingsCatalog.Title(page), page));

    // Microphones are only read while dictation exists and the assistant is available.
    private void ApplyAccess(bool isAvailable)
    {
        IsAvailable = isAvailable;
        AssistantStatusText = _assistantProvider.State.StatusText;

        var isUsable = _isActive && IsAvailable && IsVoiceInputVisible;
        WatchMicrophones(isUsable);
        if (isUsable)
        {
            _ = LoadMicrophonesAsync();
        }
        else
        {
            IsTestingMicrophone = false;
        }
    }

    private void WatchMicrophones(bool watch)
    {
        if (watch == _isWatchingMicrophones)
            return;

        _isWatchingMicrophones = watch;
        if (watch)
            _microphoneService.DevicesChanged += MicrophoneDevicesChanged;
        else
            _microphoneService.DevicesChanged -= MicrophoneDevicesChanged;
    }

    private void MicrophoneDevicesChanged(object? sender, EventArgs e)
    {
        if (_isActive && IsAvailable)
            _ = ExecuteUIThread(() => _ = LoadMicrophonesAsync());
    }

    private async Task LoadMicrophonesAsync()
    {
        var devices = await _microphoneService.GetDevicesAsync().ConfigureAwait(false);

        await ExecuteUIThread(() =>
        {
            if (!_isActive)
                return;

            var defaultDevice = devices.FirstOrDefault(device => device.IsDefault);
            var defaultName = defaultDevice is null
                ? Translator.VoiceControlSettings_Microphone_SystemDefault
                : string.Format(Translator.VoiceControlSettings_Microphone_SystemDefaultNamed, defaultDevice.Name);

            _isLoadingMicrophones = true;
            try
            {
                Microphones.Clear();
                Microphones.Add(new MicrophoneOption(string.Empty, defaultName));
                foreach (var device in devices)
                    Microphones.Add(new MicrophoneOption(device.Id, device.Name));

                // A saved microphone that is unplugged stays saved, so it is used again when it returns.
                var savedId = PreferencesService.VoiceMicrophoneDeviceId;
                SelectedMicrophone = Microphones.FirstOrDefault(option => string.Equals(option.Id, savedId, StringComparison.OrdinalIgnoreCase))
                    ?? Microphones[0];
            }
            finally
            {
                _isLoadingMicrophones = false;
            }

            MicrophoneAccess = devices.Count == 0 ? MicrophoneAccess.NoDevice : _microphoneService.GetAccessStatus();
            if (MicrophoneAccess != MicrophoneAccess.Allowed)
                IsTestingMicrophone = false;
        });

        if (IsTestingMicrophone)
            await RestartLevelMonitorAsync().ConfigureAwait(false);
    }

    private async Task RestartLevelMonitorAsync()
    {
        await _monitorGate.WaitAsync().ConfigureAwait(false);
        try
        {
            StopLevelMonitorCore();

            if (!_isActive || !IsVoiceInputVisible || !IsAvailable || !IsVoiceControlEnabled || !IsTestingMicrophone)
            {
                await ExecuteUIThread(() => MicrophoneLevel = 0);
                return;
            }

            var cancellation = new CancellationTokenSource();
            _monitorCancellation = cancellation;

            var result = await _microphoneService
                .StartLevelMonitorAsync(PreferencesService.VoiceMicrophoneDeviceId, OnLevelChanged, cancellation.Token)
                .ConfigureAwait(false);

            if (cancellation.IsCancellationRequested || !_isActive || !IsTestingMicrophone)
            {
                result.Session?.Dispose();
                return;
            }

            _levelMonitor = result.Session;
            await ExecuteUIThread(() =>
            {
                MicrophoneAccess = result.Access;
                if (result.Access != MicrophoneAccess.Allowed)
                {
                    MicrophoneLevel = 0;
                    IsTestingMicrophone = false;
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not start the microphone level for voice control settings.");
            await ExecuteUIThread(() => MicrophoneAccess = MicrophoneAccess.Unavailable);
        }
        finally
        {
            _monitorGate.Release();
        }
    }

    private async Task StopLevelMonitorAsync()
    {
        _monitorCancellation?.Cancel();
        await _monitorGate.WaitAsync().ConfigureAwait(false);
        try
        {
            StopLevelMonitorCore();
        }
        finally
        {
            _monitorGate.Release();
        }

        await ExecuteUIThread(() => MicrophoneLevel = 0);
    }

    private void StopLevelMonitorCore()
    {
        _monitorCancellation?.Cancel();
        _monitorCancellation?.Dispose();
        _monitorCancellation = null;

        var monitor = _levelMonitor;
        _levelMonitor = null;

        try
        {
            monitor?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not stop the microphone level monitor.");
        }
    }

    private void OnLevelChanged(double level)
    {
        if (_isActive && IsTestingMicrophone)
            _ = ExecuteUIThread(() => MicrophoneLevel = level);
    }
}
