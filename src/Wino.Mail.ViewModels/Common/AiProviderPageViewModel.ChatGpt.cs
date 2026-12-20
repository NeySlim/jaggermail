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
using Wino.Core.Domain.Messaging.Client.Navigation;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Translations;

namespace Wino.Mail.ViewModels.Common;

/// <summary>
/// "ChatGPT with my subscription" on the provider page: the sign-in in the system browser, the consent to what is sent,
/// the connected account, plan usage and its "Manage usage" link, the account's models, the disconnection and forgetting
/// the saved account. The
/// account belongs to the device, not to the provider: every page follows <see cref="ChatGptAccountChanged"/>.
/// </summary>
public partial class AiProviderPageViewModel : IRecipient<ChatGptAccountChanged>
{
    private CancellationTokenSource? _chatGptSignIn;
    private bool _isWelcomeShowing;

    public bool IsChatGpt => Kind == AiProviderKind.ChatGpt;

    /// <summary>The API key section. A ChatGPT provider has no key: it uses the signed-in account.</summary>
    public bool IsApiKeyVisible => !IsChatGpt;

    /// <summary>The model list from the account, shown by <see cref="AiModelChoice.DisplayName"/>. Only for ChatGPT.</summary>
    public ObservableCollection<AiModelChoice> ChatGptModels { get; } = [];

    /// <summary>The chosen model; setting it sets <see cref="AiProviderPageViewModel.Model"/> to its id.</summary>
    [ObservableProperty]
    public partial AiModelChoice? SelectedChatGptModel { get; set; }

    /// <summary>"Continue with ChatGPT" is offered: signed out, sign-in expired, or plan usage not allowed (to ask again).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInChatGptCommand))]
    public partial bool IsChatGptSignInVisible { get; set; }

    /// <summary>The system browser is open on OpenAI's page and the app waits for its answer; the page offers Cancel.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInChatGptCommand), nameof(CancelChatGptSignInCommand), nameof(DisconnectChatGptCommand), nameof(ForgetChatGptAccountCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(LoadModelsCommand), nameof(SaveCommand), nameof(RemoveCommand))]
    public partial bool IsChatGptSigningIn { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInChatGptCommand), nameof(DisconnectChatGptCommand), nameof(ForgetChatGptAccountCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(LoadModelsCommand), nameof(SaveCommand), nameof(RemoveCommand))]
    public partial bool IsChatGptDisconnecting { get; set; }

    /// <summary>An account is signed in on this device (with or without plan usage).</summary>
    [ObservableProperty]
    public partial bool IsChatGptConnected { get; set; }

    /// <summary>"Connected as {account}". Empty when no account is signed in.</summary>
    [ObservableProperty]
    public partial string ChatGptAccountText { get; set; } = string.Empty;

    /// <summary>Not signed in, with the account and this app's registration still saved here: the page offers to forget them.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForgetChatGptAccountCommand))]
    public partial bool IsChatGptSavedAccountVisible { get; set; }

    /// <summary>"Saved on this device: {account}." Empty otherwise.</summary>
    [ObservableProperty]
    public partial string ChatGptSavedAccountText { get; set; } = string.Empty;

    /// <summary>Plan usage is granted: show "Using ChatGPT plan" next to the model choice, with "Manage usage".</summary>
    [ObservableProperty]
    public partial bool IsChatGptPlanInUse { get; set; }

    /// <summary>Signed in with plan usage, consent not given yet: show what is sent and to whom, with "I agree".</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AgreeChatGptConsentCommand))]
    public partial bool IsChatGptConsentVisible { get; set; }

    /// <summary>Signed in, but the sign-in did not allow plan usage: the page offers Continue with ChatGPT again, or a key instead.</summary>
    [ObservableProperty]
    public partial bool IsChatGptPlanDeclined { get; set; }

    /// <summary>The account can be used now (signed in, plan usage, consent): the model choice and Test are shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(LoadModelsCommand))]
    public partial bool IsChatGptReady { get; set; }

    /// <summary>What the account state needs from the user (sign in again, plan usage not allowed). Empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChatGptStatusText))]
    public partial string ChatGptStatusText { get; set; } = string.Empty;

    /// <summary>The last disconnection deleted everything here but OpenAI did not confirm the end of the session.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DismissChatGptRevocationNoticeCommand))]
    public partial bool IsChatGptRevocationNoticeVisible { get; set; }

    /// <summary>How the last sign-in or disconnection ended, in plain words. <see cref="IsChatGptMessageError"/> tells failures apart.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChatGptMessage))]
    public partial string ChatGptMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsChatGptMessageError { get; set; }

    public bool HasChatGptStatusText => ChatGptStatusText.Length > 0;
    public bool HasChatGptMessage => ChatGptMessage.Length > 0;

    /// <summary>OpenAI's branding rules: the app says it is independent of OpenAI.</summary>
    public string ChatGptIndependentNotice { get; } = string.Format(Translator.ChatGpt_IndependentFormat, ForkBranding.Mail);

    public void Receive(ChatGptAccountChanged message)
        => _ = ExecuteUIThread(() =>
        {
            if (IsChatGpt)
                ApplyChatGptState(message.State);
        });

    protected override void RegisterRecipients()
    {
        base.RegisterRecipients();
        Messenger.Register<ChatGptAccountChanged>(this);
    }

    protected override void UnregisterRecipients()
    {
        base.UnregisterRecipients();
        Messenger.Unregister<ChatGptAccountChanged>(this);
    }

    partial void OnSelectedChatGptModelChanged(AiModelChoice? value)
    {
        if (value is not null && IsChatGpt && Model != value.Id)
            Model = value.Id;
    }

    private bool CanSignInChatGpt() => IsChatGptSignInVisible && !IsChatGptSigningIn && !IsChatGptDisconnecting;

    /// <summary>"Continue with ChatGPT": opens the system browser and waits for the answer (at most 10 minutes).</summary>
    [RelayCommand(CanExecute = nameof(CanSignInChatGpt))]
    private async Task SignInChatGptAsync()
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _chatGptSignIn = attempt;
        IsChatGptSigningIn = true;
        ChatGptMessage = string.Empty;
        IsChatGptMessageError = false;

        ChatGptSignInResult result;
        try
        {
            result = await _chatGpt.SignInAsync(attempt.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            result = new ChatGptSignInResult(ChatGptSignInStatus.Failed);
        }
        finally
        {
            Interlocked.CompareExchange(ref _chatGptSignIn, null, attempt);
        }

        // The page closed while the browser was open: the attempt was cancelled with it.
        if (_lifetime.IsCancellationRequested)
            return;

        var state = _chatGpt.State;
        await ExecuteUIThread(() =>
        {
            IsChatGptSigningIn = false;
            ApplyChatGptState(state);

            // A successful sign-in that still needs consent shows the consent text instead of a message.
            var quiet = result.Status == ChatGptSignInStatus.SignedIn && state.NeedsConsent;
            ChatGptMessage = quiet ? string.Empty : ChatGptPlan.Describe(result.Status);
            IsChatGptMessageError = !result.IsSignedIn && result.Status != ChatGptSignInStatus.Cancelled;
        });

        if (state.IsReady)
            await OnChatGptReadyAsync(state).ConfigureAwait(false);
    }

    private bool CanCancelChatGptSignIn() => IsChatGptSigningIn;

    /// <summary>Stops waiting for the browser. OpenAI's page may stay open; its answer is then refused.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelChatGptSignIn))]
    private void CancelChatGptSignIn()
    {
        try
        {
            _chatGptSignIn?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The attempt ended while the button was pressed.
        }
    }

    /// <summary>"I agree" under what is sent to OpenAI. Then the models load and the first-use notice shows once.</summary>
    [RelayCommand(CanExecute = nameof(IsChatGptConsentVisible))]
    private async Task AgreeChatGptConsentAsync()
    {
        await _chatGpt.SetConsentAsync(true).ConfigureAwait(false);
        var state = _chatGpt.State;
        await ExecuteUIThread(() => ApplyChatGptState(state));

        if (state.IsReady)
            await OnChatGptReadyAsync(state).ConfigureAwait(false);
    }

    private bool CanDisconnectChatGpt()
        => IsChatGpt && _chatGpt.State.Status != ChatGptAccountStatus.SignedOut && !IsChatGptSigningIn && !IsChatGptDisconnecting;

    /// <summary>Asks for confirmation, then ends the session at OpenAI and deletes the sign-in from this device. The provider stays.</summary>
    [RelayCommand(CanExecute = nameof(CanDisconnectChatGpt))]
    private async Task DisconnectChatGptAsync()
    {
        var confirmed = await _dialogService.ShowConfirmationDialogAsync(Translator.ChatGpt_DisconnectNotice,
                                                                         Translator.ChatGpt_DisconnectConfirmTitle,
                                                                         Translator.ChatGpt_Disconnect);
        if (!confirmed)
            return;

        IsChatGptDisconnecting = true;
        ChatGptMessage = string.Empty;
        IsChatGptMessageError = false;

        ChatGptSignOutResult? result = null;
        try
        {
            // Not tied to the page: a disconnection that started completes even when the page closes.
            result = await _chatGpt.SignOutAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }

        var state = _chatGpt.State;
        await ExecuteUIThread(() =>
        {
            IsChatGptDisconnecting = false;
            ApplyChatGptState(state);

            // An unconfirmed revocation shows its own notice (IsChatGptRevocationNoticeVisible).
            if (result is null)
            {
                ChatGptMessage = Translator.ChatGpt_DisconnectFailed;
                IsChatGptMessageError = true;
            }
            else if (result.IsRemoteRevocationConfirmed)
            {
                ChatGptMessage = Translator.ChatGpt_Disconnected;
            }
        });
    }

    private bool CanForgetChatGptAccount() => IsChatGptSavedAccountVisible && !IsChatGptSigningIn && !IsChatGptDisconnecting;

    /// <summary>Asks for confirmation, then deletes the saved account and this app's registration: the next sign-in registers again.</summary>
    [RelayCommand(CanExecute = nameof(CanForgetChatGptAccount))]
    private async Task ForgetChatGptAccountAsync()
    {
        var confirmed = await _dialogService.ShowConfirmationDialogAsync(Translator.ChatGpt_ForgetNotice,
                                                                         Translator.ChatGpt_ForgetConfirmTitle,
                                                                         Translator.ChatGpt_Forget);
        if (!confirmed)
            return;

        IsChatGptDisconnecting = true;
        ChatGptMessage = string.Empty;
        IsChatGptMessageError = false;

        var forgotten = false;
        try
        {
            await _chatGpt.ForgetAccountAsync(CancellationToken.None).ConfigureAwait(false);
            forgotten = true;
        }
        catch (Exception)
        {
        }

        var state = _chatGpt.State;
        await ExecuteUIThread(() =>
        {
            IsChatGptDisconnecting = false;
            ApplyChatGptState(state);
            ChatGptMessage = forgotten ? Translator.ChatGpt_Forgotten : Translator.ChatGpt_DisconnectFailed;
            IsChatGptMessageError = !forgotten;
        });
    }

    /// <summary>Opens ChatGPT settings, Usage, in the system browser.</summary>
    [RelayCommand]
    private Task OpenChatGptManageUsageAsync()
        => _externalLauncher.LaunchUriAsync(new Uri(ChatGptPlan.ManageUsageUrl), _lifetime.Token);

    /// <summary>The "Learn more" link next to "Use your ChatGPT plan".</summary>
    [RelayCommand]
    private Task OpenChatGptLearnMoreAsync()
        => _externalLauncher.LaunchUriAsync(new Uri(ChatGptPlan.LearnMoreUrl), _lifetime.Token);

    [RelayCommand(CanExecute = nameof(IsChatGptRevocationNoticeVisible))]
    private Task DismissChatGptRevocationNoticeAsync() => _chatGpt.DismissRevocationNoticeAsync();

    /// <summary>When plan usage was not allowed: opens a new OpenAI provider with an API key (the documented other billing path).</summary>
    [RelayCommand]
    private void UseApiKeyInstead()
        => Messenger.Send(new BreadcrumbNavigationRequested(Translator.AiProvider_NewTitle, WinoPage.AiProviderPage, AiProviderPresets.OpenAiId));

    private void ApplyChatGptState(ChatGptAccountState state)
    {
        IsChatGptConnected = state.IsSignedIn;
        ChatGptAccountText = state.IsSignedIn && !string.IsNullOrWhiteSpace(state.AccountName)
            ? string.Format(Translator.ChatGpt_ConnectedAccountFormat, state.AccountName)
            : string.Empty;
        IsChatGptPlanInUse = state.IsPlanUsageEnabled;
        IsChatGptSavedAccountVisible = state.HasSavedAccount;
        ChatGptSavedAccountText = state.HasSavedAccount ? string.Format(Translator.ChatGpt_SavedAccountFormat, state.AccountName) : string.Empty;
        IsChatGptConsentVisible = state.NeedsConsent;
        IsChatGptPlanDeclined = state.Status == ChatGptAccountStatus.PlanUsageDisabled;
        IsChatGptReady = state.IsReady;
        IsChatGptSignInVisible = state.Status is ChatGptAccountStatus.SignedOut or ChatGptAccountStatus.NeedsSignIn or ChatGptAccountStatus.PlanUsageDisabled;
        ChatGptStatusText = state.Status switch
        {
            ChatGptAccountStatus.NeedsSignIn => Translator.ChatGpt_NeedsSignIn,
            ChatGptAccountStatus.PlanUsageDisabled => Translator.ChatGpt_PlanUsageDisabled,
            _ => string.Empty,
        };
        IsChatGptRevocationNoticeVisible = state.IsRemoteRevocationUnconfirmed;

        if (!state.IsReady)
        {
            ChatGptModels.Clear();
            ShowStoredChatGptModel();
        }

        DisconnectChatGptCommand.NotifyCanExecuteChanged();
    }

    private void ResetChatGpt()
    {
        ChatGptModels.Clear();
        SelectedChatGptModel = null;
        ChatGptMessage = string.Empty;
        IsChatGptMessageError = false;
        IsChatGptSigningIn = false;
        IsChatGptDisconnecting = false;

        if (IsChatGpt)
        {
            ApplyChatGptState(_chatGpt.State);
        }
        else
        {
            IsChatGptConnected = false;
            ChatGptAccountText = string.Empty;
            IsChatGptSavedAccountVisible = false;
            ChatGptSavedAccountText = string.Empty;
            IsChatGptPlanInUse = false;
            IsChatGptConsentVisible = false;
            IsChatGptPlanDeclined = false;
            IsChatGptReady = false;
            IsChatGptSignInVisible = false;
            ChatGptStatusText = string.Empty;
            IsChatGptRevocationNoticeVisible = false;
        }

        DisconnectChatGptCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Before the list is loaded, the stored model shows as the only choice (its id: the name is not known yet).</summary>
    private void ShowStoredChatGptModel()
    {
        if (string.IsNullOrWhiteSpace(Model))
        {
            SelectedChatGptModel = null;
            return;
        }

        var stored = new AiModelChoice(Model, Model);
        ChatGptModels.Add(stored);
        SelectedChatGptModel = stored;
    }

    /// <summary>The page opened on a ready account, or it just became ready: load its models, then show the first-use notice once.</summary>
    private async Task OnChatGptReadyAsync(ChatGptAccountState state)
    {
        if (state.IsWelcomePending)
            await ShowChatGptWelcomeAsync().ConfigureAwait(false);

        await ExecuteUIThreadAsync(async () =>
        {
            if (LoadModelsCommand.CanExecute(null))
                await LoadModelsCommand.ExecuteAsync(null);
        }).ConfigureAwait(false);
    }

    /// <summary>"You're using your ChatGPT plan" with "Got it": once per device, the first time plan usage is on.</summary>
    private async Task ShowChatGptWelcomeAsync()
    {
        if (_isWelcomeShowing)
            return;

        _isWelcomeShowing = true;
        try
        {
            await ExecuteUIThreadAsync(() => _dialogService.ShowWinoCustomMessageDialogAsync(Translator.ChatGpt_WelcomeTitle,
                                                                                             Translator.ChatGpt_WelcomeBody,
                                                                                             Translator.ChatGpt_GotIt,
                                                                                             WinoCustomMessageDialogIcon.Information)).ConfigureAwait(false);
            await _chatGpt.AcknowledgeWelcomeAsync().ConfigureAwait(false);
        }
        finally
        {
            _isWelcomeShowing = false;
        }
    }

    /// <summary>The account's models for the model choice. Throws <see cref="AiProviderException"/>.</summary>
    private async Task<int> LoadChatGptModelsAsync(CancellationToken cancellationToken)
    {
        var models = await _chatGpt.ListModelsAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteUIThread(() =>
        {
            ChatGptModels.Clear();
            foreach (var model in models)
                ChatGptModels.Add(model);

            // OpenAI's order is kept; the stored model stays chosen when the account still offers it, otherwise the first.
            SelectedChatGptModel = ChatGptModels.FirstOrDefault(model => model.Id == Model) ?? ChatGptModels.FirstOrDefault();
        });
        return models.Count;
    }

    /// <summary>"Usage limit reached" with "Manage usage" as the primary action (OpenAI's guidelines).</summary>
    private async Task ShowChatGptUsageLimitAsync(string message)
    {
        var manage = await ExecuteUIThreadAsync(() => _dialogService.ShowWinoCustomMessageDialogAsync(Translator.ChatGpt_UsageLimitTitle,
                                                                                                         message,
                                                                                                         Translator.ChatGpt_ManageUsage,
                                                                                                         WinoCustomMessageDialogIcon.Warning,
                                                                                                         Translator.Buttons_Close)).ConfigureAwait(false);
        if (manage)
            await _externalLauncher.LaunchUriAsync(new Uri(ChatGptPlan.ManageUsageUrl), CancellationToken.None).ConfigureAwait(false);
    }

    private static bool IsUsageLimit(Exception exception)
        => exception is AiProviderException { Detail: AiProviderErrorDetail.ChatGptUsageLimit };

    /// <summary>
    /// A new ChatGPT page left without saving, while no ChatGPT provider is stored: the sign-in would stay on the device
    /// unused, so the user is signed out (the account stays saved, as after Disconnect) and told so. A save still running
    /// decides instead: its provider will use the sign-in, and a failed save calls this again.
    /// </summary>
    private void SignOutUnusedChatGpt()
    {
        if (!IsChatGpt || !IsNew || IsSaving || _chatGpt.State.Status == ChatGptAccountStatus.SignedOut)
            return;
        if (_aiProviders.Providers.Any(provider => provider.Kind == AiProviderKind.ChatGpt))
            return;

        _ = SignOutUnusedChatGptAsync();
    }

    private async Task SignOutUnusedChatGptAsync()
    {
        ChatGptSignOutResult result;
        try
        {
            result = await _chatGpt.SignOutAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _dialogService.InfoBarMessage(Translator.ChatGpt_AccountHeader, Translator.ChatGpt_DisconnectFailed, InfoBarMessageType.Error);
            return;
        }

        var message = result.IsRemoteRevocationConfirmed
            ? Translator.ChatGpt_SignedOutUnsaved
            : Translator.ChatGpt_SignedOutUnsaved + " " + Translator.ChatGpt_RevocationUnconfirmed;
        _dialogService.InfoBarMessage(Translator.ChatGpt_AccountHeader, message, result.IsRemoteRevocationConfirmed ? InfoBarMessageType.Information : InfoBarMessageType.Warning);
    }
}
