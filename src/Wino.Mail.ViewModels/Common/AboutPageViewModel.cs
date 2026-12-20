using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Navigation;
using Wino.Core.Domain.Messaging.Client.Shell;
using Wino.Core.Domain.Messaging.UI;

namespace Wino.Mail.ViewModels.Common;

public partial class AboutPageViewModel : CoreBaseViewModel,
    IRecipient<PreferenceChangedMessage>
{
    private readonly IMailDialogService _dialogService;
    private readonly IExternalLauncher _externalLauncher;
    private readonly IClipboardService _clipboardService;
    private readonly IAppMetadataService _appMetadataService;
    private readonly IApplicationConfiguration _appInitializerService;
    private readonly IFileService _fileService;
    private readonly IWinoLogger _logInitializer;

    public string VersionName => _appMetadataService.AppVersion;
    public string DiscordChannelUrl => AppUrls.Discord;
    public string GitHubUrl => AppUrls.GitHub;

    public IPreferencesService PreferencesService { get; }

    public AboutPageViewModel(IMessenger messenger,
                              IMailDialogService dialogService,
                              IExternalLauncher externalLauncher,
                              IClipboardService clipboardService,
                              IAppMetadataService appMetadataService,
                              IPreferencesService preferencesService,
                              IApplicationConfiguration appInitializerService,
                              IFileService fileService,
                              IWinoLogger logInitializer) : base(messenger)
    {
        _dialogService = dialogService;
        _externalLauncher = externalLauncher;
        _clipboardService = clipboardService;
        _appMetadataService = appMetadataService;
        _logInitializer = logInitializer;
        _appInitializerService = appInitializerService;
        _fileService = fileService;

        PreferencesService = preferencesService;
    }

    protected override void RegisterRecipients()
    {
        base.RegisterRecipients();

        Messenger.Register<PreferenceChangedMessage>(this);
    }

    protected override void UnregisterRecipients()
    {
        base.UnregisterRecipients();

        Messenger.Unregister<PreferenceChangedMessage>(this);
    }

    public void Receive(PreferenceChangedMessage message)
    {
        if (message.PropertyName == nameof(IPreferencesService.IsLoggingEnabled))
        {
            _logInitializer.RefreshLoggingLevel();
        }
    }

    [RelayCommand]
    private void OpenWhatsNew() => Messenger.Send(new WhatsNewOpenRequested());

    [RelayCommand]
    private async Task CopyDiagnosticId()
    {
        try
        {
            (await _clipboardService.CopyTextAsync(PreferencesService.DiagnosticId)).ThrowIfNotSucceeded();
        }
        catch (Exception ex)
        {
            _dialogService.InfoBarMessage(Translator.GeneralTitle_Error, string.Format(Translator.ClipboardTextCopyFailed_Message, "Id"), InfoBarMessageType.Error);
            Log.Error(ex, "Failed to copy diagnostic id to clipboard.");
        }
    }

    [RelayCommand]
    private async Task ShareWinoLogAsync()
    {
        var appDataFolder = _appInitializerService.ApplicationDataFolderPath;

        var selectedFolderPath = await _dialogService.PickFolderAsync();

        if (string.IsNullOrEmpty(selectedFolderPath)) return;

        var areLogsSaved = await _fileService.SaveLogsToFolderAsync(appDataFolder, selectedFolderPath);

        if (areLogsSaved)
        {
            _dialogService.InfoBarMessage(Translator.Info_LogsSavedTitle, string.Format(Translator.Info_LogsSavedMessage, Constants.LogArchiveFileName), InfoBarMessageType.Success);
        }
        else
        {
            _dialogService.InfoBarMessage(Translator.Info_LogsNotFoundTitle, Translator.Info_LogsNotFoundMessage, InfoBarMessageType.Error);
        }
    }

    [RelayCommand]
    private async Task Navigate(object url)
    {
        if (url is not string stringUrl)
            return;

        // Discord disclaimer message about server.
        if (stringUrl == DiscordChannelUrl)
            await _dialogService.ShowMessageAsync(Translator.DiscordChannelDisclaimerMessage,
                                                 Translator.DiscordChannelDisclaimerTitle,
                                                 WinoCustomMessageDialogIcon.Warning);

        (await _externalLauncher.LaunchUriAsync(new Uri(stringUrl))).ThrowIfNotSucceeded();
    }
}
