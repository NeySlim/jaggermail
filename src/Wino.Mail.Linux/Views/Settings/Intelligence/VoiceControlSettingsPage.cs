using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Mail.Controls.Core.VoiceBubble;
using Wino.Mail.Controls.Linux.Common;
using Wino.Mail.Controls.Linux.Settings;
using Wino.Mail.Linux.Infrastructure;
using Wino.Mail.Linux.Infrastructure.Voice;
using Wino.Mail.ViewModels.Common;
using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Views.Settings.Intelligence;

/// <summary>
/// Wino Assistant (Windows VoiceControlSettingsPage, macOS VoiceControlSettingsPageViewController): which provider gets
/// the requests (or why the assistant is off) with the way to the Wino Intelligence page, the switch, then "How you
/// ask" (the typing shortcut; the voice shortcut and the microphone only with dictation) and "How Wino answers" (What
/// Wino remembers). The desktop owns the shortcut keys through the GlobalShortcuts portal, so each row shows its
/// trigger and a switch instead of a recorder. Wayland cannot place a window, so there is no bubble position.
/// </summary>
internal sealed class VoiceControlSettingsPage(VoiceControlSettingsPageViewModel viewModel, WinoViewServices services, LinuxVoiceHotKeyAccess hotKeys)
    : SettingsPageView<VoiceControlSettingsPageViewModel>(viewModel, services)
{
    // The in-app fallback keys of LinuxKeymap, used while the desktop has no GlobalShortcuts portal.

    private readonly LinuxVoiceHotKeyAccess _hotKeys = hotKeys;
    private readonly List<ShortcutRow> _shortcuts = [];
    private readonly List<WinoSettingsGroup> _available = [];
    private Adw.ActionRow? _provider;
    private WinoInfoBar? _refused;
    private Gtk.Label? _unavailable;

    protected override void BuildPage()
    {
        var vm = ViewModel;

        // Where the requests go, or why the assistant is off, with the way to the provider and agreement on the hub.
        // Shown first and also while the assistant is not available, so the page is never empty.
        var provider = _provider = Settings.Command(Translator.Assistant_ProviderTitle, vm.AssistantStatusText, WinoIconGlyph.Message, vm.OpenAssistantProviderCommand);
        Settings.Subtitle(provider, vm, nameof(vm.AssistantStatusText), static s => s.AssistantStatusText);
        AddGroup(null, provider);

        var enabled = Settings.Switch(vm, Translator.VoiceControlSettings_Enable_Title, Translator.Linux_VoiceControl_Enable_Description, WinoIconGlyph.None,
            nameof(vm.IsVoiceControlEnabled), static s => s.IsVoiceControlEnabled, static (s, v) => s.IsVoiceControlEnabled = v);
        enabled.AddPrefix(IntelligenceViews.BrandTile(32, 16));
        _available.Add(AddGroup(null, enabled));

        var howYouAsk = AddGroup(Translator.VoiceControlSettings_HowYouAsk_Header, BuildShortcuts());
        // Requests are typed in this version: the microphone exists only with dictation on this device.
        if (vm.IsVoiceInputVisible) howYouAsk.AddRange(BuildMicrophone());
        _available.Add(howYouAsk);

        var brain = Settings.Command(Translator.VoiceBrain_Title, Translator.VoiceBrain_Description, WinoIconGlyph.Lightbulb, vm.OpenVoiceBrainCommand);
        _available.Add(AddGroup(Translator.VoiceControlSettings_HowWinoAnswers_Header, brain));

        foreach (var group in _available) Settings.Visible(group.Root, vm, nameof(vm.IsAvailable), static s => s.IsAvailable);

        _hotKeys.Changed += RefreshShortcuts;
        Settings.Own(new ActionDisposable(() => _hotKeys.Changed -= RefreshShortcuts));
        Settings.Bind(vm, nameof(vm.IsVoiceControlEnabled), static s => s.IsVoiceControlEnabled, _ => RefreshShortcuts());
#if DEBUG
        Current = this;
#endif
    }

#if DEBUG
    internal static VoiceControlSettingsPage? Current { get; private set; }

    protected override Task DeactivateAsync()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        return base.DeactivateAsync();
    }

    /// <summary>What the page shows, for <c>debug-intelligence state</c>.</summary>
    internal string Describe()
    {
        var vm = ViewModel;
        return $"available={vm.IsAvailable} statusText='{vm.AssistantStatusText}' providerRow={_provider?.GetVisible()}/{_provider?.GetSensitive()} "
            + $"canOpenProvider={vm.OpenAssistantProviderCommand.CanExecute(null)} enabled={vm.IsVoiceControlEnabled} voiceInput={vm.IsVoiceInputVisible} "
            + $"groups=[{string.Join(",", _available.Select(static g => g.Root.GetVisible()))}] "
            + $"shortcuts=[{string.Join("; ", _shortcuts.Select(static s => s.Describe()))}] microphoneRow={ViewModel.IsVoiceInputVisible} "
            + $"unavailableCaption={_unavailable?.GetVisible()} refused={_refused?.IsOpen}";
    }

    /// <summary>Presses the provider link, as a click on its row does.</summary>
    internal void DebugOpenProvider()
    {
        if (ViewModel.OpenAssistantProviderCommand.CanExecute(null)) ViewModel.OpenAssistantProviderCommand.Execute(null);
    }
#endif

    #region Shortcuts

    private Adw.ExpanderRow BuildShortcuts()
    {
        var preferences = ViewModel.PreferencesService;
        var expander = WinoSettingsRows.Expander(Translator.VoiceControlSettings_Shortcuts_Title, Translator.VoiceControlSettings_Shortcuts_Description, WinoIconGlyph.Keyboard);
        expander.SetExpanded(true);

        var bars = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        _refused = new WinoInfoBar(WinoInfoBarSeverity.Error, null, Translator.Linux_VoiceControl_Shortcut_Refused) { IsClosable = false, IsOpen = false };
        Settings.Own(_refused);
        // {0} is the voice key, {1} the typing key; the text names only the keys that exist.
        _unavailable = WinoSettingsRows.Caption(string.Format(Translator.Linux_VoiceControl_Shortcut_Unavailable,
            WinoMenus.AcceleratorLabel(LinuxKeymap.AcceleratorFor(LinuxKeymap.AssistantVoice) ?? string.Empty), WinoMenus.AcceleratorLabel(LinuxKeymap.AcceleratorFor(LinuxKeymap.AssistantText) ?? string.Empty)));
        bars.Append(_unavailable);
        bars.Append(_refused.Root);

        if (ViewModel.IsVoiceInputVisible)
        {
            _shortcuts.Add(new ShortcutRow(this, VoiceBubbleInputMode.Voice, Translator.VoiceControlSettings_HotKey_Title, Translator.VoiceControlSettings_HotKey_Description,
                () => preferences.IsVoiceHotKeyEnabled, value => preferences.IsVoiceHotKeyEnabled = value));
        }
        _shortcuts.Add(new ShortcutRow(this, VoiceBubbleInputMode.Text, Translator.VoiceControlSettings_TextHotKey_Title, Translator.VoiceControlSettings_TextHotKey_Description,
            () => preferences.IsVoiceTextHotKeyEnabled, value => preferences.IsVoiceTextHotKeyEnabled = value));

        foreach (var shortcut in _shortcuts) expander.AddRow(shortcut.Row);
        expander.AddRow(WinoSettingsRows.Custom(bars));
        return expander;
    }

    private void RefreshShortcuts()
    {
        if (IsReleased) return;
        var voice = ViewModel.IsVoiceControlEnabled;
        var portal = _hotKeys.PortalAvailable;
        _unavailable?.SetVisible(!portal);
        foreach (var shortcut in _shortcuts) shortcut.Refresh(voice, portal, _hotKeys.CanOpenSystemSettings);
    }

    private sealed class ShortcutRow
    {
        private readonly VoiceControlSettingsPage _page;
        private readonly VoiceBubbleInputMode _mode;
        private readonly Func<bool> _getEnabled;
        private readonly Action<bool> _setEnabled;
        private readonly Gtk.Switch _switch;
        private readonly Gtk.Button _change;
        private bool _applying;

        public ShortcutRow(VoiceControlSettingsPage page, VoiceBubbleInputMode mode, string title, string description, Func<bool> getEnabled, Action<bool> setEnabled)
        {
            _page = page;
            _mode = mode;
            _getEnabled = getEnabled;
            _setEnabled = setEnabled;
            Row = WinoSettingsRows.Action(title, description);

            _change = page.Settings.Button(Translator.Linux_VoiceControl_Shortcut_Change, page._hotKeys.OpenSystemSettings);
            WinoA11y.Label(_change, $"{Translator.Linux_VoiceControl_Shortcut_Change}: {title}");
            WinoSettingsRows.Suffix(Row, _change);

            _switch = Gtk.Switch.New();
            WinoA11y.Label(_switch, title);
            _switch.SetActive(getEnabled());
            WinoSettingsRows.Suffix(Row, _switch);
            page.Settings.Own(GtkSignals.OnNotify(_switch, "active", Toggled));
        }

        public Adw.ActionRow Row { get; }

        public string Describe() => $"{_mode}|on={_switch.GetActive()}|sensitive={Row.GetSensitive()}|change={_change.GetVisible()}|'{Row.GetSubtitle()}'";

        public void Refresh(bool voiceControlEnabled, bool portal, bool canChange)
        {
            Row.SetSensitive(voiceControlEnabled);
            SetSwitch(_getEnabled());
            _change.SetVisible(portal && canChange);
            var trigger = portal ? _page._hotKeys.TriggerDescription(_mode) : null;
            Row.SetSubtitle(!portal
                ? string.Empty
                : string.IsNullOrWhiteSpace(trigger)
                    ? Translator.Linux_VoiceControl_Shortcut_NotSet
                    : string.Format(Translator.Linux_VoiceControl_Shortcut_Current, trigger));
        }

        private void Toggled()
        {
            if (_applying) return;
            var requested = _switch.GetActive();
            if (_page._refused is { } refused) refused.IsOpen = false;
            if (!_page._hotKeys.TryConfigure(_mode, requested))
            {
                if (_page._refused is { } bar) bar.IsOpen = true;
                SetSwitch(_getEnabled());
                return;
            }
            _setEnabled(requested);
        }

        private void SetSwitch(bool on)
        {
            _applying = true;
            try { _switch.SetActive(on); }
            finally { _applying = false; }
        }
    }

    #endregion

    /// <summary>The device, a Test toggle with the live level, and the access problem.</summary>
    private Gtk.Widget[] BuildMicrophone()
    {
        var vm = ViewModel;
        var row = WinoSettingsRows.Action(Translator.VoiceControlSettings_Microphone_Title, Translator.VoiceControlSettings_Microphone_Description, WinoIconGlyph.Microphone);

        var level = Gtk.LevelBar.New();
        level.SetMinValue(0);
        level.SetMaxValue(1);
        level.SetSizeRequest(100, -1);
        WinoA11y.Label(level, Translator.VoiceControlSettings_Microphone_Level);
        Settings.Bind(vm, nameof(vm.MicrophoneLevel), static s => s.MicrophoneLevel, value => level.SetValue(Math.Clamp(value, 0, 1)));
        WinoSettingsRows.Suffix(row, Settings.Visible(level, vm, nameof(vm.IsTestingMicrophone), static s => s.IsTestingMicrophone));

        var devices = Settings.ChoiceSuffix<VoiceControlSettingsPageViewModel, MicrophoneOption>(vm, Translator.VoiceControlSettings_Microphone_Title,
            static s => s.Microphones, static option => option.DisplayName,
            nameof(vm.SelectedMicrophone), static s => s.SelectedMicrophone, static (s, v) => s.SelectedMicrophone = v, itemsCollection: vm.Microphones);
        WinoSettingsRows.Suffix(row, devices);

        var test = Gtk.ToggleButton.NewWithLabel(Translator.VoiceControlSettings_Microphone_Test);
        WinoA11y.Label(test, Translator.VoiceControlSettings_Microphone_Test);
        var applying = false;
        Settings.Bind(vm, nameof(vm.IsTestingMicrophone), static s => s.IsTestingMicrophone, on =>
        {
            applying = true;
            try { test.SetActive(on); }
            finally { applying = false; }
        });
        Settings.Own(GtkSignals.OnToggled(test, () =>
        {
            if (!applying) vm.IsTestingMicrophone = test.GetActive();
        }));
        WinoSettingsRows.Suffix(row, test);
        Settings.Enabled(row, vm, nameof(vm.IsVoiceControlEnabled), static s => s.IsVoiceControlEnabled);

        var problem = new WinoInfoBar(WinoInfoBarSeverity.Warning) { IsClosable = false };
        Settings.Own(problem);
        Settings.Bind(vm, nameof(vm.MicrophoneProblemMessage), static s => s.MicrophoneProblemMessage, message => problem.Message = message);
        Settings.Bind(vm, nameof(vm.HasMicrophoneProblem), static s => s.HasMicrophoneProblem, on => problem.IsOpen = on);
        var problemRow = WinoSettingsRows.Custom(problem.Root);
        Settings.Visible(problemRow, vm, nameof(vm.HasMicrophoneProblem), static s => s.HasMicrophoneProblem);

        return [row, problemRow];
    }
}
