using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.Ai;
using Wino.Mail.Controls.Linux.Common;
using Wino.Mail.Controls.Linux.Settings;
using Wino.Mail.Linux.Infrastructure;
using Wino.Mail.ViewModels.Common;
using Wino.Platform.Linux.Security;
using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Views.Settings.Intelligence;

/// <summary>
/// One AI provider (Windows AiProviderPage): the Claude notice with the console link, the name, the server address with
/// the unencrypted-network warning, the API key (never shown, only whether one is stored, with Remove), the model with
/// the loaded suggestions, Test with its progress and result, and Save and Remove in the bottom bar. A ChatGPT provider
/// has no address and no key: "Use your ChatGPT plan", the account, the consent and the account's models instead.
/// </summary>
internal sealed class AiProviderPage(AiProviderPageViewModel viewModel, WinoViewServices services, LinuxProtectionKeySetup keySetup)
    : SettingsPageView<AiProviderPageViewModel>(viewModel, services), ISettingsPageTitleSource
{
    private SettingsBinder? _modelRows;

    public string? PageTitle => ViewModel.PageTitle;

    public event EventHandler? PageTitleChanged;

    protected override void BuildPage()
    {
        var vm = ViewModel;
        Settings.Bind(vm, nameof(vm.PageTitle), static s => s.PageTitle, _ => PageTitleChanged?.Invoke(this, EventArgs.Empty));

        var console = Settings.Command(Translator.AiProvider_ClaudeConsoleLink, null, WinoIconGlyph.Key, vm.OpenClaudeConsoleCommand, external: true);
        var claude = Page.AddGroup(null, Translator.AiProvider_ClaudeNotice, console);
        Settings.Visible(claude.Root, vm, nameof(vm.IsClaudeNoticeVisible), static s => s.IsClaudeNoticeVisible);

        // A well-known service: who receives the mail text and its terms (or that the server must run here), and its key page.
        // The row is built before a service is known, and its icon-only button cannot be created without a name.
        static string KeyLinkTitle(string? text) => string.IsNullOrEmpty(text) ? Translator.AiProvider_ApiKeyHeader : text;
        var keyPage = Settings.Command(KeyLinkTitle(vm.PresetKeyLinkText), null, WinoIconGlyph.Key, vm.OpenPresetKeyPageCommand, external: true);
        Settings.Bind(vm, nameof(vm.PresetKeyLinkText), static s => s.PresetKeyLinkText, text =>
        {
            var title = KeyLinkTitle(text);
            keyPage.SetTitle(title);
            if (keyPage.GetActivatableWidget() is { } open) WinoA11y.Rename(open, title);
        });
        Settings.Visible(keyPage, vm, nameof(vm.IsPresetKeyLinkVisible), static s => s.IsPresetKeyLinkVisible);
        var preset = Page.AddGroup(null, vm.PresetNotice, keyPage);
        preset.HidesWhenEmpty = false;
        Settings.Bind(vm, nameof(vm.PresetNotice), static s => s.PresetNotice, text => preset.Description = text);
        Settings.Visible(preset.Root, vm, nameof(vm.IsPresetNoticeVisible), static s => s.IsPresetNoticeVisible);

        var name = Settings.Invalid(Settings.Text(vm, Translator.AiProvider_NameHeader, nameof(vm.Name), static s => s.Name, static (s, v) => s.Name = v),
            vm, nameof(vm.HasNameError), static s => s.HasNameError);
        BuildChatGptPlan();

        var nameGroup = AddGroup(null, name);
        AddCaption(nameGroup, nameof(vm.NameError), static s => s.NameError, "error");

        BuildEndpoint();
        BuildApiKey();
        BuildChatGptAccount();
        BuildChatGptConsent();
        BuildChatGptModel();
        BuildModel();
        BuildTest();
        Page.SetBottomBar(BuildCommands());
#if DEBUG
        Current = this;
#endif
    }

    protected override Task DeactivateAsync()
    {
#if DEBUG
        if (ReferenceEquals(Current, this)) Current = null;
#endif
        return base.DeactivateAsync();
    }

    private void BuildEndpoint()
    {
        var vm = ViewModel;
        var endpoint = Settings.Invalid(Settings.Text(vm, Translator.AiProvider_EndpointHeader, nameof(vm.Endpoint), static s => s.Endpoint, static (s, v) => s.Endpoint = v),
            vm, nameof(vm.HasEndpointError), static s => s.HasEndpointError);
        WinoSettingsRows.SetGlyph(endpoint, WinoIconGlyph.GlobeDesktop);
        var group = Page.AddGroup(Translator.AiProvider_EndpointHeader, Translator.AiProvider_EndpointDescription, endpoint);
        AddCaption(group, nameof(vm.EndpointError), static s => s.EndpointError, "error");

        var warning = new WinoInfoBar(WinoInfoBarSeverity.Warning, null, Translator.AiProvider_UnencryptedWarning) { IsClosable = false };
        Settings.Own(warning);
        warning.Root.SetMarginTop(8);
        Settings.Bind(vm, nameof(vm.IsUnencryptedWarningVisible), static s => s.IsUnencryptedWarningVisible, visible => warning.IsOpen = visible);
        group.Root.Add(warning.Root);
        Settings.Visible(group.Root, vm, nameof(vm.IsEndpointVisible), static s => s.IsEndpointVisible);
    }

    private void BuildApiKey()
    {
        var vm = ViewModel;
        var key = WinoSettingsRows.Password(Translator.AiProvider_ApiKeyPlaceholder);
        WinoSettingsRows.SetGlyph(key, WinoIconGlyph.Key);
        Bind.BindText(key, nameof(vm.ApiKey), static s => s.ApiKey, static (s, v) => s.ApiKey = v, coalesceWrites: true);
        Bind.BindCssClass(key, "error", nameof(vm.HasApiKeyError), static s => s.HasApiKeyError);

        var status = WinoSettingsRows.Action(vm.ApiKeyStatus);
        Settings.Bind(vm, nameof(vm.ApiKeyStatus), static s => s.ApiKeyStatus, text => status.SetTitle(text ?? string.Empty));
        var remove = WinoSettingsRows.Suffix(status, Settings.Button(Translator.AiProvider_RemoveApiKey, vm.RemoveApiKeyCommand, icon: WinoIconGlyph.Delete));
        Settings.Visible(remove, vm, nameof(vm.CanRemoveApiKey), static s => s.CanRemoveApiKey);

        var group = Page.AddGroup(Translator.AiProvider_ApiKeyHeader, vm.ApiKeyDescription, key, status);
        Settings.Bind(vm, nameof(vm.ApiKeyDescription), static s => s.ApiKeyDescription, text => group.Description = text);
        AddCaption(group, nameof(vm.ApiKeyError), static s => s.ApiKeyError, "error");
        Settings.Visible(group.Root, vm, nameof(vm.IsApiKeyVisible), static s => s.IsApiKeyVisible);
    }

    /// <summary>"Use your ChatGPT plan" with Learn more, and the notice that the app is independent of OpenAI.</summary>
    private void BuildChatGptPlan()
    {
        var vm = ViewModel;
        var learnMore = Settings.Command(Translator.ChatGpt_LearnMore, null, WinoIconGlyph.Info, vm.OpenChatGptLearnMoreCommand, external: true);
        var group = Page.AddGroup(Translator.ChatGpt_UsePlanTitle, Translator.ChatGpt_UsePlanDescription, learnMore);
        var notice = WinoSettingsRows.Caption(vm.ChatGptIndependentNotice);
        notice.AddCssClass("caption");
        notice.SetMarginTop(6);
        group.Root.Add(notice);
        Settings.Visible(group.Root, vm, nameof(vm.IsChatGpt), static s => s.IsChatGpt);
    }

    /// <summary>
    /// The ChatGPT account: Continue with ChatGPT (text only: no ChatGPT logo until its use is authorized), the wait for the
    /// browser with Cancel, the connected account with Disconnect, the saved account with Forget, "Using ChatGPT plan" with
    /// Manage usage, how the last sign-in or disconnection ended, and the warning when OpenAI did not confirm the end of the session.
    /// </summary>
    private void BuildChatGptAccount()
    {
        var vm = ViewModel;

        var account = WinoSettingsRows.Action(vm.ChatGptAccountText, Translator.ChatGpt_DisconnectNotice, WinoIconGlyph.Person);
        Settings.Bind(vm, nameof(vm.ChatGptAccountText), static s => s.ChatGptAccountText, text => account.SetTitle(text ?? string.Empty));
        var disconnecting = WinoSettingsRows.Suffix(account, WinoA11y.Label(Adw.Spinner.New(), Translator.ChatGpt_Disconnect));
        Settings.Visible(disconnecting, vm, nameof(vm.IsChatGptDisconnecting), static s => s.IsChatGptDisconnecting);
        WinoSettingsRows.Suffix(account, Settings.Button(Translator.ChatGpt_Disconnect, vm.DisconnectChatGptCommand, destructive: true, icon: WinoIconGlyph.Dismiss));
        Settings.Visible(account, vm, nameof(vm.IsChatGptConnected), static s => s.IsChatGptConnected);

        var saved = WinoSettingsRows.Action(vm.ChatGptSavedAccountText, null, WinoIconGlyph.Person);
        Settings.Bind(vm, nameof(vm.ChatGptSavedAccountText), static s => s.ChatGptSavedAccountText, text => saved.SetTitle(text ?? string.Empty));
        WinoSettingsRows.Suffix(saved, Settings.Button(Translator.ChatGpt_Forget, vm.ForgetChatGptAccountCommand, destructive: true, icon: WinoIconGlyph.Delete));
        Settings.Visible(saved, vm, nameof(vm.IsChatGptSavedAccountVisible), static s => s.IsChatGptSavedAccountVisible);

        var plan = WinoSettingsRows.Action(Translator.ChatGpt_UsingPlan, null, WinoIconGlyph.CheckmarkCircle);
        WinoSettingsRows.Suffix(plan, Settings.Button(Translator.ChatGpt_ManageUsage, vm.OpenChatGptManageUsageCommand, icon: WinoIconGlyph.Open));
        Settings.Visible(plan, vm, nameof(vm.IsChatGptPlanInUse), static s => s.IsChatGptPlanInUse);

        var group = Page.AddGroup(Translator.ChatGpt_AccountHeader, null, account, saved, plan);
        group.HidesWhenEmpty = false;

        var status = AddCaption(group, nameof(vm.ChatGptStatusText), static s => s.ChatGptStatusText);
        Settings.Visible(status, vm, nameof(vm.HasChatGptStatusText), static s => s.HasChatGptStatusText);

        var signIn = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        signIn.SetMarginTop(8);
        signIn.Append(Settings.Button(Translator.ChatGpt_ContinueButton, new KeyringGatedCommand(vm.SignInChatGptCommand, keySetup), suggested: true));
        var apiKey = Settings.Button(Translator.ChatGpt_UseApiKeyInstead, vm.UseApiKeyInsteadCommand, icon: WinoIconGlyph.Key);
        signIn.Append(Settings.Visible(apiKey, vm, nameof(vm.IsChatGptPlanDeclined), static s => s.IsChatGptPlanDeclined));
        group.Root.Add(Settings.Visible(signIn, vm, nameof(vm.IsChatGptSignInVisible), static s => s.IsChatGptSignInVisible));

        var waiting = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        waiting.SetMarginTop(8);
        var spinner = WinoA11y.Label(Adw.Spinner.New(), Translator.ChatGpt_WaitingForBrowser);
        spinner.SetValign(Gtk.Align.Center);
        waiting.Append(spinner);
        var waitingText = WinoSettingsRows.Caption(Translator.ChatGpt_WaitingForBrowser);
        waitingText.SetHexpand(true);
        waiting.Append(waitingText);
        waiting.Append(Settings.Button(Translator.Buttons_Cancel, vm.CancelChatGptSignInCommand, icon: WinoIconGlyph.Dismiss));
        group.Root.Add(Settings.Visible(waiting, vm, nameof(vm.IsChatGptSigningIn), static s => s.IsChatGptSigningIn));

        var message = new WinoInfoBar(WinoInfoBarSeverity.Informational) { IsClosable = false };
        Settings.Own(message);
        message.Root.SetMarginTop(8);
        Settings.Bind(vm, nameof(vm.ChatGptMessage), static s => s.ChatGptMessage, text => message.Message = text);
        Settings.Bind(vm, nameof(vm.IsChatGptMessageError), static s => s.IsChatGptMessageError,
            error => message.Severity = error ? WinoInfoBarSeverity.Error : WinoInfoBarSeverity.Informational);
        Settings.Bind(vm, nameof(vm.HasChatGptMessage), static s => s.HasChatGptMessage, visible => message.IsOpen = visible);
        group.Root.Add(message.Root);

        var revocation = new WinoInfoBar(WinoInfoBarSeverity.Warning, null, Translator.ChatGpt_RevocationUnconfirmed)
        {
            IsClosable = true,
            ActionTitle = Translator.ChatGpt_ManageUsage,
        };
        Settings.Own(revocation);
        revocation.Root.SetMarginTop(8);
        revocation.ActionInvoked += _ => Run(vm.OpenChatGptManageUsageCommand);
        revocation.Closed += (_, _) => Run(vm.DismissChatGptRevocationNoticeCommand);
        Settings.Bind(vm, nameof(vm.IsChatGptRevocationNoticeVisible), static s => s.IsChatGptRevocationNoticeVisible, visible => revocation.IsOpen = visible);
        group.Root.Add(revocation.Root);

        Settings.Visible(group.Root, vm, nameof(vm.IsChatGpt), static s => s.IsChatGpt);
    }

    /// <summary>What is sent to OpenAI and to whom, with "I agree". Nothing is sent before.</summary>
    private void BuildChatGptConsent()
    {
        var vm = ViewModel;
        var group = Page.AddGroup(Translator.ChatGpt_ConsentTitle, Translator.ChatGpt_ConsentBody);
        group.HidesWhenEmpty = false;
        var agree = Settings.Button(Translator.ChatGpt_ConsentAgree, vm.AgreeChatGptConsentCommand, suggested: true, icon: WinoIconGlyph.Checkmark);
        agree.SetHalign(Gtk.Align.Start);
        agree.SetMarginTop(8);
        group.Root.Add(agree);
        Settings.Visible(group.Root, vm, nameof(vm.IsChatGptConsentVisible), static s => s.IsChatGptConsentVisible);
    }

    /// <summary>The account's models by their display name, Load models and its result: only while the account is ready.</summary>
    private void BuildChatGptModel()
    {
        var vm = ViewModel;
        var model = Settings.Choice<AiProviderPageViewModel, AiModelChoice>(vm, Translator.AiProvider_ModelHeader, Translator.ChatGpt_ModelDescription,
            WinoIconGlyph.Sparkle, static s => s.ChatGptModels, static m => m.DisplayName,
            nameof(vm.SelectedChatGptModel), static s => s.SelectedChatGptModel, static (s, v) => s.SelectedChatGptModel = v,
            itemsCollection: vm.ChatGptModels);
        Bind.BindCssClass(model, "error", nameof(vm.HasModelError), static s => s.HasModelError);

        var group = Page.AddGroup(Translator.AiProvider_ModelHeader, null, model);
        AddCaption(group, nameof(vm.ModelError), static s => s.ModelError, "error");

        var load = Settings.Button(Translator.AiProvider_LoadModels, vm.LoadModelsCommand, icon: WinoIconGlyph.ArrowDownload);
        group.Root.Add(ActionLine(load, Translator.AiProvider_LoadingModels, nameof(vm.IsLoadingModels), static s => s.IsLoadingModels));

        var message = AddCaption(group, nameof(vm.ModelsMessage), static s => s.ModelsMessage);
        Settings.Bind(vm, nameof(vm.IsModelsMessageError), static s => s.IsModelsMessageError, error => SetTone(message, error ? "error" : null));
        Settings.Visible(group.Root, vm, nameof(vm.IsChatGptReady), static s => s.IsChatGptReady);
    }

    private static void Run(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    private void BuildModel()
    {
        var vm = ViewModel;
        var model = Settings.Invalid(Settings.Text(vm, Translator.AiProvider_ModelHeader, nameof(vm.Model), static s => s.Model, static (s, v) => s.Model = v),
            vm, nameof(vm.HasModelError), static s => s.HasModelError);
        WinoSettingsRows.SetGlyph(model, WinoIconGlyph.Sparkle);

        // The loaded models are suggestions: picking one fills the editable model field.
        var list = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        var scroller = Gtk.ScrolledWindow.New();
        scroller.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroller.SetPropagateNaturalHeight(true);
        scroller.SetMaxContentHeight(320);
        scroller.SetChild(list);
        var popover = Gtk.Popover.New();
        popover.SetChild(scroller);
        var choose = Gtk.MenuButton.New();
        choose.SetIconName("pan-down-symbolic");
        choose.AddCssClass("flat");
        choose.SetValign(Gtk.Align.Center);
        choose.SetPopover(popover);
        WinoA11y.LabelWithTooltip(choose, Translator.AiProvider_ModelHeader);
        WinoA11y.HasPopup(choose);
        model.AddSuffix(choose);
        Settings.Collection(vm.AvailableModels, () =>
        {
            _modelRows?.Scope.Dispose();
            var rows = _modelRows = Settings.Child();
            while (list.GetFirstChild() is { } child) list.Remove(child);
            foreach (var name in vm.AvailableModels.ToList())
            {
                var item = Gtk.Button.NewWithLabel(name);
                item.AddCssClass("flat");
                if (item.GetChild() is Gtk.Label label) label.SetXalign(0);
                rows.Own(GtkSignals.OnClicked(item, () =>
                {
                    popover.Popdown();
                    ViewModel.Model = name;
                }));
                list.Append(item);
            }
            choose.SetVisible(vm.AvailableModels.Count > 0);
        });

        var group = Page.AddGroup(Translator.AiProvider_ModelHeader, Translator.AiProvider_ModelDescription, model);
        AddCaption(group, nameof(vm.ModelError), static s => s.ModelError, "error");

        var load = Settings.Button(Translator.AiProvider_LoadModels, vm.LoadModelsCommand, icon: WinoIconGlyph.ArrowDownload);
        group.Root.Add(ActionLine(load, Translator.AiProvider_LoadingModels, nameof(vm.IsLoadingModels), static s => s.IsLoadingModels));

        var message = AddCaption(group, nameof(vm.ModelsMessage), static s => s.ModelsMessage);
        Settings.Bind(vm, nameof(vm.IsModelsMessageError), static s => s.IsModelsMessageError, error => SetTone(message, error ? "error" : null));
        Settings.Visible(group.Root, vm, nameof(vm.IsChatGpt), static s => !s.IsChatGpt);
    }

    private void BuildTest()
    {
        var vm = ViewModel;
        var group = Page.AddGroup(Translator.AiProvider_Test, Translator.AiProvider_TestDescription);
        group.HidesWhenEmpty = false;
        var test = Settings.Button(Translator.AiProvider_Test, vm.TestCommand, icon: WinoIconGlyph.Play);
        group.Root.Add(ActionLine(test, Translator.AiProvider_Testing, nameof(vm.IsTesting), static s => s.IsTesting));

        var result = AddCaption(group, nameof(vm.TestMessage), static s => s.TestMessage);
        void Tone() => SetTone(result, vm.IsTestFailed ? "error" : vm.IsTestSucceeded ? "success" : null);
        Settings.Bind(vm, nameof(vm.IsTestFailed), static s => s.IsTestFailed, _ => Tone());
        Settings.Bind(vm, nameof(vm.IsTestSucceeded), static s => s.IsTestSucceeded, _ => Tone());
        // A ChatGPT account sends nothing before it is ready, so Test stays hidden until then.
        Bind.BindAny(static s => !s.IsChatGpt || s.IsChatGptReady, group.Root.SetVisible);
    }

    private Gtk.ActionBar BuildCommands()
    {
        var vm = ViewModel;
        var bar = Gtk.ActionBar.New();
        var spinner = WinoA11y.Label(Adw.Spinner.New(), Translator.Buttons_Save);
        Settings.Visible(spinner, vm, nameof(vm.IsSaving), static s => s.IsSaving);
        bar.PackStart(spinner);
        // An API key or a ChatGPT sign-in is the first protected item of an installation with no account yet: the keyring key
        // must exist before either is stored.
        var save = Settings.Button(Translator.Buttons_Save, new KeyringGatedCommand(vm.SaveCommand, keySetup), suggested: true, icon: WinoIconGlyph.Save);
        var remove = Settings.Button(Translator.AiProvider_Remove, vm.RemoveCommand, destructive: true, icon: WinoIconGlyph.Delete);
        Settings.Visible(remove, vm, nameof(vm.CanRemove), static s => s.CanRemove);
        bar.PackEnd(save);
        bar.PackEnd(remove);
        return bar;
    }

    /// <summary>An action button, the spinner and Stop while the action runs.</summary>
    private Gtk.Widget ActionLine(Gtk.Button action, string busyText, string busyProperty, Func<AiProviderPageViewModel, bool> busy)
    {
        var vm = ViewModel;
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        line.SetMarginTop(8);
        line.Append(action);
        var spinner = WinoA11y.Label(Adw.Spinner.New(), busyText);
        spinner.SetValign(Gtk.Align.Center);
        line.Append(Settings.Visible(spinner, vm, busyProperty, busy));
        var stop = Settings.Button(Translator.AiProvider_StopOperation, vm.StopOperationCommand, icon: WinoIconGlyph.Stop);
        line.Append(Settings.Visible(stop, vm, busyProperty, busy));
        return line;
    }

    /// <summary>A wrapping caption under the group's rows, hidden while its text is empty.</summary>
    private Gtk.Label AddCaption(WinoSettingsGroup group, string property, Func<AiProviderPageViewModel, string> read, string? tone = null)
    {
        var caption = WinoSettingsRows.Caption(string.Empty);
        caption.AddCssClass("caption");
        caption.SetMarginTop(6);
        SetTone(caption, tone);
        Settings.Bind(ViewModel, property, read, text =>
        {
            caption.SetText(text ?? string.Empty);
            caption.SetVisible(!string.IsNullOrEmpty(text));
        });
        group.Root.Add(caption);
        return caption;
    }

    private static void SetTone(Gtk.Label label, string? tone)
    {
        label.RemoveCssClass("error");
        label.RemoveCssClass("success");
        if (tone is null) label.AddCssClass("dim-label");
        else
        {
            label.RemoveCssClass("dim-label");
            label.AddCssClass(tone);
        }
    }

#if DEBUG
    internal static AiProviderPage? Current { get; private set; }

    internal string Describe()
    {
        var vm = ViewModel;
        return $"kind={vm.Kind} new={vm.IsNew} name='{vm.Name}' endpointVisible={vm.IsEndpointVisible} model='{vm.Model}' models={vm.AvailableModels.Count} "
            + $"key='{vm.ApiKeyStatus}' claudeNotice={vm.IsClaudeNoticeVisible} unencrypted={vm.IsUnencryptedWarningVisible} busy={vm.IsBusy} "
            + $"errors='{vm.NameError}|{vm.EndpointError}|{vm.ApiKeyError}|{vm.ModelError}' models='{vm.ModelsMessage}' test='{vm.TestMessage}' "
            + $"apiKeyGroup={vm.IsApiKeyVisible}"
            + (vm.IsChatGpt ? " " + DescribeChatGpt() : string.Empty);
    }

    /// <summary>The ChatGPT account state as the page shows it. The account name is left out: only whether one is shown.</summary>
    private string DescribeChatGpt()
    {
        var vm = ViewModel;
        var state = vm.IsChatGptPlanDeclined ? "planDisabled"
            : vm.IsChatGptSignInVisible ? (vm.HasChatGptStatusText ? "needsSignIn" : "signedOut")
            : vm.IsChatGptConsentVisible ? "needsConsent"
            : vm.IsChatGptReady ? "ready"
            : vm.IsChatGptConnected ? "signedIn" : "unknown";
        return $"chatgpt={state} signIn={vm.IsChatGptSignInVisible} signingIn={vm.IsChatGptSigningIn} disconnecting={vm.IsChatGptDisconnecting} "
            + $"connected={vm.IsChatGptConnected} accountShown={vm.ChatGptAccountText.Length > 0} savedAccount={vm.IsChatGptSavedAccountVisible} planInUse={vm.IsChatGptPlanInUse} "
            + $"consent={vm.IsChatGptConsentVisible} declined={vm.IsChatGptPlanDeclined} ready={vm.IsChatGptReady} "
            + $"useKeyInstead={vm.IsChatGptPlanDeclined && vm.IsChatGptSignInVisible} revocationNotice={vm.IsChatGptRevocationNoticeVisible} "
            + $"status='{vm.ChatGptStatusText}' message='{vm.ChatGptMessage}' messageError={vm.IsChatGptMessageError} "
            + $"chatGptModels={vm.ChatGptModels.Count} selected='{vm.SelectedChatGptModel?.DisplayName}' "
            + $"canSignIn={vm.SignInChatGptCommand.CanExecute(null)} canCancel={vm.CancelChatGptSignInCommand.CanExecute(null)} "
            + $"canDisconnect={vm.DisconnectChatGptCommand.CanExecute(null)} canForget={vm.ForgetChatGptAccountCommand.CanExecute(null)} canTest={vm.TestCommand.CanExecute(null)} canLoad={vm.LoadModelsCommand.CanExecute(null)}";
    }
#endif
}
