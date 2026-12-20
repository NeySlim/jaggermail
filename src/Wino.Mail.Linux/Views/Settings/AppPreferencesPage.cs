using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Navigation;
using Wino.Core.Domain.Models.Translations;
using Wino.Mail.Controls.Linux.Settings;
using Wino.Mail.Linux.Infrastructure;
using Wino.Presentation.Linux;
using Wino.Mail.ViewModels;
using Wino.Platform.Linux.Desktop;

namespace Wino.Mail.Linux.Views.Settings;

/// <summary>
/// General: display language, launch at sign-in and close behaviour (Windows AppPreferencesPage), and AI Features: the
/// switch and its unsupported and failed notes.
/// </summary>
internal sealed class AppPreferencesPage(AppPreferencesPageViewModel viewModel, WinoViewServices services, LinuxStatusNotifierItem tray)
    : SettingsPageView<AppPreferencesPageViewModel>(viewModel, services)
{
    protected override void BuildPage()
    {
        var vm = ViewModel;

        AddGroup(null,
            Settings.Choice<AppPreferencesPageViewModel, AppLanguageModel>(vm, Translator.SettingsLanguage_Title, Translator.SettingsLanguage_Description, WinoIconGlyph.Translate,
                static s => s.AvailableLanguages, static item => item.DisplayName,
                nameof(vm.SelectedLanguage), static s => s.SelectedLanguage, static (s, v) => s.SelectedLanguage = v,
                itemsProperty: nameof(vm.AvailableLanguages)),
            vm.IsLaunchAtSignInAvailable
                ? Settings.CommandSwitch(vm, Translator.SettingsAppPreferences_LaunchAtSignIn_Title, Translator.SettingsAppPreferences_LaunchAtSignIn_Description, WinoIconGlyph.Power,
                    nameof(vm.IsStartupBehaviorEnabled), static s => s.IsStartupBehaviorEnabled, vm.ToggleStartupBehaviorCommand)
                : null,
            vm.IsCloseBehaviorAvailable
                ? Settings.Choice<AppPreferencesPageViewModel, string>(vm, Translator.SettingsAppPreferences_CloseBehavior_Title, Translator.SettingsAppPreferences_CloseBehavior_Description, WinoIconGlyph.Desktop,
                    static s => s.CloseBehaviorModes, static item => item,
                    nameof(vm.SelectedCloseBehaviorMode), static s => s.SelectedCloseBehaviorMode, static (s, v) => s.SelectedCloseBehaviorMode = v,
                    itemsProperty: nameof(vm.CloseBehaviorModes))
                : BackgroundRow(vm.PreferencesService));

        if (vm.IsLocalAiSettingAvailable) BuildAiFeatures(vm);
    }

    private void BuildAiFeatures(AppPreferencesPageViewModel vm)
    {
        var preferences = vm.PreferencesService;
        var enabled = Settings.Switch(preferences, Translator.SettingsAppPreferences_AiFeatures_Title, Translator.SettingsAppPreferences_AiFeatures_Description,
            WinoIconGlyph.Sparkle, nameof(IPreferencesService.IsLocalAiEnabled), static p => p.IsLocalAiEnabled, static (p, value) => p.IsLocalAiEnabled = value);
        Settings.Enabled(enabled, vm, nameof(vm.CanChangeLocalAi), static s => s.CanChangeLocalAi);

        var unsupported = WinoSettingsRows.Caption(Translator.SettingsAppPreferences_AiFeatures_Unsupported);
        unsupported.RemoveCssClass("dim-label");
        unsupported.AddCssClass("warning");
        var failed = WinoSettingsRows.Caption(Translator.SettingsAppPreferences_AiFeatures_Failed);
        failed.RemoveCssClass("dim-label");
        failed.AddCssClass("error");

        AddGroup(Translator.SettingsAppPreferences_AiFeatures_Title,
            enabled,
            Settings.Visible(WinoSettingsRows.Custom(unsupported), vm, nameof(vm.IsLocalAiUnsupported), static s => s.IsLocalAiUnsupported),
            Settings.Visible(WinoSettingsRows.Custom(failed), vm, nameof(vm.IsLocalAiFailed), static s => s.IsLocalAiFailed));
    }

    // The tray option is offered only when the desktop has a tray when the page opens (stock GNOME has none); without
    // one a stored tray choice reads as background. The row description mentions the tray, so the chosen option's
    // description is shown. A drop-down suffix keeps the whole value readable; a combo row ellipsized it beside the
    // long subtitle.
    private Adw.ActionRow BackgroundRow(IPreferencesService preferences)
    {
        tray.Start();
        var hasTray = tray.IsHostAvailable;
        string[] options = hasTray
            ? [Translator.SettingsAppPreferences_ServerBackgroundingMode_MinimizeTray_Title, Translator.SettingsAppPreferences_ServerBackgroundingMode_Invisible_Title,
                Translator.SettingsAppPreferences_ServerBackgroundingMode_Terminate_Title]
            : [Translator.SettingsAppPreferences_ServerBackgroundingMode_Invisible_Title, Translator.SettingsAppPreferences_ServerBackgroundingMode_Terminate_Title];
        var row = WinoSettingsRows.Action(Translator.SettingsAppPreferences_CloseBehavior_Title, null, WinoIconGlyph.Desktop);
        var choice = WinoSettingsRows.Suffix(row, Settings.ChoiceSuffix(preferences, Translator.SettingsAppPreferences_CloseBehavior_Title, options,
            nameof(IPreferencesService.AppCloseBehavior),
            p => hasTray ? (int)p.AppCloseBehavior : p.AppCloseBehavior == AppCloseBehavior.Terminate ? 1 : 0,
            (p, index) => p.AppCloseBehavior = hasTray ? (AppCloseBehavior)index
                : index == 1 ? AppCloseBehavior.Terminate : AppCloseBehavior.RunInBackgroundWithoutTrayIcon));
        row.SetActivatableWidget(choice);
        return Settings.Subtitle(row, preferences, nameof(IPreferencesService.AppCloseBehavior), p => p.AppCloseBehavior switch
        {
            AppCloseBehavior.Terminate => Translator.SettingsAppPreferences_ServerBackgroundingMode_Terminate_Description,
            AppCloseBehavior.RunInBackgroundWithTrayIcon when hasTray => Translator.SettingsAppPreferences_ServerBackgroundingMode_MinimizeTray_Description,
            _ => Translator.SettingsAppPreferences_ServerBackgroundingMode_Invisible_Description,
        });
    }

    protected override Task NavigateAsync(NavigationMode mode, object? parameter) => ViewModel.InitializeNavigationAsync(mode, parameter);
}
