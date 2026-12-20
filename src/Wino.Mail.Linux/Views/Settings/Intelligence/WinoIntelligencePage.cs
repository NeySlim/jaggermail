using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Navigation;
using Wino.Mail.Controls.Linux.Settings;
using Wino.Mail.Linux.Infrastructure;
using Wino.Mail.ViewModels.Common;
using Wino.Mail.ViewModels.Common.Data;
using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Views.Settings.Intelligence;

/// <summary>
/// Wino Intelligence hub (Windows WinoIntelligencePage): whether an AI provider is set up, one row per provider, adding
/// a provider of each kind, the provider the writing tools use (or none), the translation engine (on this device or a
/// provider), the language files installed for translation on this device with their size, Remove and the total, the
/// key-sentences switch, automatic sorting (<c>WinoIntelligencePage.Sorting.cs</c>), the Wino Assistant provider and agreement
/// (<c>WinoIntelligencePage.Assistant.cs</c>), the links to the mail classification and Wino Assistant pages while their feature is available,
/// and the summary and translation languages.
/// </summary>
internal sealed partial class WinoIntelligencePage(IntelligenceSettingsPageViewModel viewModel, WinoViewServices services)
    : SettingsPageView<IntelligenceSettingsPageViewModel>(viewModel, services)
{
    private WinoSettingsGroup? _links;
    private WinoSettingsGroup? _providers;
    private SettingsBinder? _providerRows;
    private WinoSettingsGroup? _installed;
    private SettingsBinder? _installedRows;

    protected override void BuildPage()
    {
        var vm = ViewModel;

        var status = WinoSettingsRows.Action(Translator.Intelligence_NotConfigured, null);
        status.AddPrefix(IntelligenceViews.BrandTile(32, 16));
        Settings.Visible(AddGroup(null, status).Root, vm, nameof(vm.IsNotConfigured), static s => s.IsNotConfigured);

        BuildProviders();
        BuildSorting();
        BuildAssistant();
        BuildLocalFeatures();

        var classification = Settings.Command(Translator.WinoIntelligence_MailClassification_Title, Translator.WinoIntelligence_MailClassification_HomeDescription,
            WinoIconGlyph.Tag, vm.OpenMailClassificationCommand);
        var assistant = Settings.Command(Translator.VoiceControlSettings_Title, Translator.VoiceControlSettings_Description, WinoIconGlyph.Message,
            vm.OpenVoiceControlCommand);
        var links = _links = AddGroup(null,
            Settings.Visible(classification, vm, nameof(vm.IsMailClassificationVisible), static s => s.IsMailClassificationVisible),
            Settings.Visible(assistant, vm, nameof(vm.IsVoiceControlVisible), static s => s.IsVoiceControlVisible));
        Bind.BindAny(static s => s.IsMailClassificationVisible || s.IsVoiceControlVisible, links.Root.SetVisible);

        AddGroup(Translator.WinoIntelligence_Languages_Title,
            LanguageRow(Translator.SettingsAppPreferences_AiDefaultTranslationLanguage_Title, Translator.SettingsAppPreferences_AiDefaultTranslationLanguage_Description,
                Settings.ChoiceSuffix<IntelligenceSettingsPageViewModel, AiTranslateLanguageOption>(vm, Translator.SettingsAppPreferences_AiDefaultTranslationLanguage_Title,
                    static s => s.AvailableAiLanguages, static o => o.Label,
                    nameof(vm.SelectedDefaultTranslationLanguage), static s => s.SelectedDefaultTranslationLanguage, static (s, v) => s.SelectedDefaultTranslationLanguage = v)),
            LanguageRow(Translator.SettingsAppPreferences_AiSummarizeLanguage_Title, Translator.SettingsAppPreferences_AiSummarizeLanguage_Description,
                Settings.ChoiceSuffix<IntelligenceSettingsPageViewModel, AiTranslateLanguageOption>(vm, Translator.SettingsAppPreferences_AiSummarizeLanguage_Title,
                    static s => s.AvailableAiLanguages, static o => o.Label,
                    nameof(vm.SelectedSummarizeLanguage), static s => s.SelectedSummarizeLanguage, static (s, v) => s.SelectedSummarizeLanguage = v)));
#if DEBUG
        Current = this;
#endif
    }

    protected override Task NavigateAsync(NavigationMode mode, object? parameter) => ViewModel.InitializeAsync(mode, parameter);

    protected override Task DeactivateAsync()
    {
#if DEBUG
        if (ReferenceEquals(Current, this)) Current = null;
#endif
        return base.DeactivateAsync();
    }

    /// <summary>The provider rows (or the empty line), the kinds and services to add, and the writing tools choice.</summary>
    private void BuildProviders()
    {
        var vm = ViewModel;
        var providers = _providers = Page.AddGroup(Translator.AiProviders_GroupTitle, Translator.AiProviders_GroupDescription);
        providers.HidesWhenEmpty = false;
        Settings.Collection(vm.Providers, () =>
        {
            _providerRows?.Scope.Dispose();
            var rows = _providerRows = Settings.Child();
            providers.Clear();
            var items = vm.Providers.ToList();
            if (items.Count == 0) providers.Add(EmptyRow());
            foreach (var item in items) providers.Add(ProviderRow(rows, item));
        });

        // The provider kinds, then the well-known services by key and the servers on this computer (AiProviderPresets.All).
        List<Gtk.Widget?> add =
        [
            Settings.Command(Translator.AiProviders_KindOpenAiCompatible, Translator.AiProviders_KindOpenAiCompatibleDescription, WinoIconGlyph.Desktop,
                vm.AddOpenAiCompatibleProviderCommand),
            Settings.Command(Translator.AiProviders_KindClaude, Translator.AiProviders_KindClaudeDescription, WinoIconGlyph.Sparkle,
                vm.AddClaudeProviderCommand),
            Settings.Command(Translator.AiProviders_KindChatGpt, Translator.AiProviders_KindChatGptDescription, WinoIconGlyph.Person,
                vm.AddChatGptProviderCommand),
        ];
        foreach (var preset in vm.ProviderPresets)
        {
            var id = preset.Id;
            add.Add(Settings.Command(preset.Name, preset.Description, preset.IsLocal ? WinoIconGlyph.Desktop : WinoIconGlyph.Cloud,
                vm.AddPresetProviderCommand, () => id));
        }
        AddGroup(Translator.AiProviders_Add, [.. add]);

        var choice = Settings.ChoiceRow<IntelligenceSettingsPageViewModel, AiProviderChoice>(vm, Translator.AiProviders_WritingToolsTitle,
            Translator.AiProviders_WritingToolsDescription, WinoIconGlyph.WinoIntelligence,
            static s => s.WritingToolsChoices, static c => c.Name,
            nameof(vm.SelectedWritingToolsChoice), static s => s.SelectedWritingToolsChoice, static (s, v) => s.SelectedWritingToolsChoice = v,
            itemsCollection: vm.WritingToolsChoices);
        Settings.Visible(AddGroup(null, choice).Root, vm, nameof(vm.HasProviders), static s => s.HasProviders);
    }

    /// <summary>
    /// The translation engine choice and its warning, the installed language files (or the empty line) with their total,
    /// and the key-sentences switch.
    /// </summary>
    private void BuildLocalFeatures()
    {
        var vm = ViewModel;

        var engine = Settings.ChoiceRow<IntelligenceSettingsPageViewModel, AiProviderChoice>(vm, Translator.LocalTranslation_EngineTitle,
            Translator.LocalTranslation_EngineDescription, WinoIconGlyph.Translate,
            static s => s.TranslationEngineChoices, static c => c.Name,
            nameof(vm.SelectedTranslationEngineChoice), static s => s.SelectedTranslationEngineChoice, static (s, v) => s.SelectedTranslationEngineChoice = v,
            itemsCollection: vm.TranslationEngineChoices);
        var warning = WinoSettingsRows.Action(vm.TranslationEngineWarning, null, WinoIconGlyph.Warning);
        warning.AddCssClass("warning");
        Settings.Bind(vm, nameof(vm.TranslationEngineWarning), static s => s.TranslationEngineWarning, text => warning.SetTitle(text ?? string.Empty));
        Settings.Visible(warning, vm, nameof(vm.HasTranslationEngineWarning), static s => s.HasTranslationEngineWarning);
        // No engine at all (no on-device support and no provider): the choice would be an empty list.
        var engineGroup = AddGroup(null, engine, warning);
        void ApplyEngineGroup() => engineGroup.Root.SetVisible(vm.TranslationEngineChoices.Count > 0 || vm.HasTranslationEngineWarning);
        Bind.BindAny(static s => s.HasTranslationEngineWarning, _ => ApplyEngineGroup());
        Settings.Collection(vm.TranslationEngineChoices, ApplyEngineGroup);

        var installed = _installed = Page.AddGroup(Translator.LocalTranslation_InstalledTitle, Translator.LocalTranslation_InstalledDescription);
        installed.HidesWhenEmpty = false;
        Settings.Visible(installed.Root, vm, nameof(vm.IsLocalTranslationSupported), static s => s.IsLocalTranslationSupported);
        Settings.Collection(vm.InstalledTranslationModels, () =>
        {
            _installedRows?.Scope.Dispose();
            var rows = _installedRows = Settings.Child();
            installed.Clear();
            var items = vm.InstalledTranslationModels.ToList();
            if (items.Count == 0)
            {
                var none = WinoSettingsRows.Action(Translator.LocalTranslation_InstalledNone);
                none.AddCssClass("dim-label");
                installed.Add(none);
                return;
            }
            foreach (var item in items) installed.Add(InstalledModelRow(rows, item));
            var total = WinoSettingsRows.Action(vm.InstalledTranslationModelsTotalText);
            total.AddCssClass("dim-label");
            rows.Bind(vm, nameof(vm.InstalledTranslationModelsTotalText), static s => s.InstalledTranslationModelsTotalText, text => total.SetTitle(text ?? string.Empty));
            installed.Add(total);
        });

        AddGroup(null, Settings.Switch(vm, Translator.KeySentences_SettingTitle, Translator.KeySentences_SettingDescription, WinoIconGlyph.TextQuote,
            nameof(vm.IsKeySentencesEnabled), static s => s.IsKeySentencesEnabled, static (s, v) => s.IsKeySentencesEnabled = v));
    }

    /// <summary>"French to English", "35 MB, version 2.0" and Remove; the row dims while its files are being removed.</summary>
    private static Adw.ActionRow InstalledModelRow(SettingsBinder rows, LocalTranslationModelItemViewModel item)
    {
        var row = WinoSettingsRows.Action(item.Title, item.Detail, WinoIconGlyph.Translate);
        var remove = WinoSettingsRows.Suffix(row, rows.Button(item.RemoveText, item.RemoveCommand, () => item));
        WinoA11y.Label(remove, $"{item.RemoveText} {item.Title}");
        rows.Enabled(row, item, nameof(item.IsRemoving), static i => !i.IsRemoving);
        return row;
    }

    private static Adw.ActionRow ProviderRow(SettingsBinder rows, AiProviderItemViewModel item)
    {
        var row = WinoSettingsRows.Action(item.Name, $"{item.KindName} · {item.Detail}",
            item.IsIncomplete ? WinoIconGlyph.Warning : item.Kind switch
            {
                AiProviderKind.Claude => WinoIconGlyph.Sparkle,
                AiProviderKind.ChatGpt => WinoIconGlyph.Person,
                _ => WinoIconGlyph.Desktop,
            });
        if (item.IsWritingToolsProvider)
        {
            var inUse = WinoSettingsRows.Suffix(row, Gtk.Label.New(Translator.AiProviders_InUse));
            inUse.AddCssClass("dim-label");
            inUse.AddCssClass("caption");
        }
        var open = WinoSettingsRows.Suffix(row, WinoSettingsRows.ChevronButton(item.Name));
        WinoA11y.Description(open, item.IsWritingToolsProvider ? $"{item.Detail}. {Translator.AiProviders_InUse}" : item.Detail);
        row.SetActivatableWidget(open);
        rows.Own(GtkSignals.OnClicked(open, () =>
        {
            if (item.OpenCommand.CanExecute(item)) item.OpenCommand.Execute(item);
        }));
        return row;
    }

    private static Adw.ActionRow EmptyRow()
    {
        var row = WinoSettingsRows.Action(Translator.AiProviders_Empty);
        row.AddCssClass("dim-label");
        return row;
    }

    private static Adw.ActionRow LanguageRow(string title, string description, Gtk.Widget choice)
    {
        var row = WinoSettingsRows.Action(title, description);
        WinoSettingsRows.Suffix(row, choice);
        return row;
    }

#if DEBUG
    internal static WinoIntelligencePage? Current { get; private set; }

    internal string Describe()
    {
        var vm = ViewModel;
        return $"notConfigured={vm.IsNotConfigured} classification={vm.IsMailClassificationVisible} assistant={vm.IsVoiceControlVisible} "
            + $"links={_links?.Root.GetVisible()} translate={vm.SelectedDefaultTranslationLanguage?.Code} summarize={vm.SelectedSummarizeLanguage?.Code} "
            + $"providers={vm.Providers.Count}/{_providers?.Count} writingTools='{vm.SelectedWritingToolsChoice?.Name}' "
            + $"[{string.Join("; ", vm.Providers.Select(static p => $"{p.Name}|{p.Kind}|{p.KindName}|{p.Detail}|incomplete={p.IsIncomplete}|inUse={p.IsWritingToolsProvider}"))}] "
            + $"addChatGpt={vm.AddChatGptProviderCommand.CanExecute(null)} "
            + $"translationEngine='{vm.SelectedTranslationEngineChoice?.Name}' engines=[{string.Join("; ", vm.TranslationEngineChoices.Select(static c => c.Name))}] "
            + $"engineWarning='{vm.TranslationEngineWarning}' localSupported={vm.IsLocalTranslationSupported} installedGroup={_installed?.Root.GetVisible()} "
            + $"installed={vm.InstalledTranslationModels.Count}/{_installed?.Count} "
            + $"[{string.Join("; ", vm.InstalledTranslationModels.Select(static m => $"{m.Pair}|{m.Title}|{m.Detail}|removing={m.IsRemoving}"))}] "
            + $"total='{(vm.HasInstalledTranslationModels ? vm.InstalledTranslationModelsTotalText : string.Empty)}' keySentences={vm.IsKeySentencesEnabled} "
            + DescribeSorting() + " " + DescribeAssistant();
    }
#endif
}
