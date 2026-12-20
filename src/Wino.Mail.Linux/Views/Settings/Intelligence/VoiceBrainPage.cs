using System.Collections.ObjectModel;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Mail.Controls.Linux.Common;
using Wino.Mail.Controls.Linux.Settings;
using Wino.Mail.Linux.Infrastructure;
using Wino.Mail.ViewModels.Common;
using Wino.Mail.ViewModels.Data;
using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Views.Settings.Intelligence;

/// <summary>
/// What Wino remembers (Windows VoiceBrainPage, macOS VoiceBrainPageViewController): the learned people, accounts,
/// folders and defaults with a forget button each, and the way to forget everything. Everything is kept on this device.
/// </summary>
internal sealed class VoiceBrainPage(VoiceBrainPageViewModel viewModel, WinoViewServices services)
    : SettingsPageView<VoiceBrainPageViewModel>(viewModel, services)
{
    protected override void BuildPage()
    {
        var vm = ViewModel;

        var status = Page.AddGroup();
        status.HidesWhenEmpty = false;
        var stack = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var spinner = Adw.Spinner.New();
        spinner.SetSizeRequest(16, 16);
        var loading = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        loading.Append(spinner);
        loading.Append(WinoSettingsRows.Caption(Translator.VoiceBrain_Loading));
        WinoA11y.Label(loading, Translator.VoiceBrain_Loading);
        stack.Append(Settings.Visible(loading, vm, nameof(vm.IsLoading), static s => s.IsLoading));

        var failed = new WinoInfoBar(WinoInfoBarSeverity.Error, null, Translator.VoiceBrain_ActionFailed) { IsClosable = false };
        Settings.Own(failed);
        Settings.Bind(vm, nameof(vm.IsActionFailed), static s => s.IsActionFailed, on => failed.IsOpen = on);
        stack.Append(failed.Root);
        status.Root.Add(stack);

        var empty = AddGroup(null, WinoSettingsRows.Action(Translator.VoiceBrain_Empty_Title, Translator.VoiceBrain_Empty_Description, WinoIconGlyph.Lightbulb));
        void UpdateEmpty() => empty.Root.SetVisible(vm.IsEmpty);
        Settings.Bind(vm, nameof(vm.IsEmpty), static s => s.IsEmpty, _ => UpdateEmpty());
        Settings.Bind(vm, nameof(vm.HasContent), static s => s.HasContent, _ => UpdateEmpty());

        AddFactGroup(Translator.VoiceBrain_Group_People, vm.People, UpdateEmpty);
        AddFactGroup(Translator.VoiceBrain_Group_Accounts, vm.Accounts, UpdateEmpty);
        AddFactGroup(Translator.VoiceBrain_Group_Folders, vm.Folders, UpdateEmpty);
        AddFactGroup(Translator.VoiceBrain_Group_Defaults, vm.Defaults, UpdateEmpty);

        var deleteAll = Settings.Button(Translator.VoiceBrain_DeleteAll_Button, vm.DeleteEverythingCommand, destructive: true);
        WinoA11y.Label(deleteAll, Translator.VoiceBrain_DeleteAll_Title);
        var deleteRow = WinoSettingsRows.Action(Translator.VoiceBrain_DeleteAll_Title, Translator.VoiceBrain_DeleteAll_Description, WinoIconGlyph.Delete);
        WinoSettingsRows.Suffix(deleteRow, deleteAll);
        Settings.Visible(AddGroup(Translator.VoiceBrain_Group_Forget, deleteRow).Root, vm, nameof(vm.HasLoaded), static s => s.HasLoaded);
    }

    /// <summary>One group of learned facts; each row forgets its fact.</summary>
    private void AddFactGroup(string title, ObservableCollection<VoiceBrainFactItem> items, Action changed)
    {
        var group = Page.AddGroup(title);
        SettingsBinder? rows = null;
        Settings.Collection(items, () =>
        {
            rows?.Scope.Dispose();
            var scope = rows = Settings.Child();
            group.Clear();
            foreach (var item in items.ToList())
            {
                var row = WinoSettingsRows.Action(item.Title, item.HasDetail ? item.Detail : null);
                var forget = WinoSettingsRows.GlyphButton(WinoIconGlyph.Delete, item.DeleteAutomationName);
                forget.SetTooltipText(item.DeleteAutomationName);
                scope.Own(GtkSignals.OnClicked(forget, () => Execute(item.DeleteCommand)));
                scope.Enabled(forget, item, nameof(item.IsDeleting), static i => !i.IsDeleting);
                WinoSettingsRows.Suffix(row, forget);
                group.Add(row);
            }
            changed();
        });
    }

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }
}
