#nullable enable
using CommunityToolkit.Mvvm.Messaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using Wino.Agent.Runtime.Brain;
using Wino.Agent.Runtime.Plan;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Navigation;
using Wino.Mail.ViewModels.Data;
using Wino.Services.Assistant;

namespace Wino.Mail.ViewModels.Common;

/// <summary>
/// Settings › Voice Control › What Wino remembers: the brain on this device (stated facts, answers to questions and
/// accepted proposals), grouped, each with a forget button, and a way to forget everything. The brain lives on
/// this device only.
/// </summary>
public partial class VoiceBrainPageViewModel : CoreBaseViewModel
{
    private readonly IAgentRuntimeHost _runtime;
    private readonly IAccountService _accountService;
    private readonly IMailDialogService _dialogService;
    private CancellationTokenSource? _loadCancellation;

    public VoiceBrainPageViewModel(IMessenger messenger, IAgentRuntimeHost runtime, IAccountService accountService, IMailDialogService dialogService) : base(messenger)
    {
        _runtime = runtime;
        _accountService = accountService;
        _dialogService = dialogService;
    }

    public ObservableCollection<VoiceBrainFactItem> People { get; } = [];
    public ObservableCollection<VoiceBrainFactItem> Accounts { get; } = [];
    public ObservableCollection<VoiceBrainFactItem> Folders { get; } = [];
    public ObservableCollection<VoiceBrainFactItem> Defaults { get; } = [];
    public ObservableCollection<VoiceBrainSectionItem> Sections { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasContent))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsActionFailed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasContent))]
    [NotifyCanExecuteChangedFor(nameof(DeleteEverythingCommand))]
    public partial bool HasLoaded { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteEverythingCommand))]
    public partial bool IsBusy { get; set; }

    public bool HasPeople => People.Count > 0;
    public bool HasAccounts => Accounts.Count > 0;
    public bool HasFolders => Folders.Count > 0;
    public bool HasDefaults => Defaults.Count > 0;
    public bool HasSections => Sections.Count > 0;
    public bool HasFacts => HasPeople || HasAccounts || HasFolders || HasDefaults;
    public bool HasContent => !IsLoading && HasLoaded && (HasFacts || HasSections);
    public bool IsEmpty => !IsLoading && HasLoaded && !HasFacts && !HasSections;

    public override void OnNavigatedTo(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedTo(mode, parameters);
        _runtime.Brain.Changed += BrainChanged;
        _ = LoadAsync();
    }

    public override void OnNavigatedFrom(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedFrom(mode, parameters);
        _runtime.Brain.Changed -= BrainChanged;
        _loadCancellation?.Cancel();
    }

    private void BrainChanged(object? sender, EventArgs e) => _ = LoadAsync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private bool CanChangeEverything() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanChangeEverything))]
    private async Task DeleteEverythingAsync()
    {
        var confirmed = await _dialogService.ShowConfirmationDialogAsync(
            Translator.VoiceBrain_DeleteAll_DialogMessage,
            Translator.VoiceBrain_DeleteAll_DialogTitle,
            Translator.VoiceBrain_DeleteAll_DialogConfirm);
        if (!confirmed)
            return;

        IsBusy = true;
        IsActionFailed = false;
        try
        {
            await _runtime.Brain.ForgetAllAsync(CancellationToken.None).ConfigureAwait(false);
            await ExecuteUIThread(() => Apply([], []));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not forget everything Wino remembers.");
            await ExecuteUIThread(() => IsActionFailed = true);
        }
        finally
        {
            await ExecuteUIThread(() => IsBusy = false);
        }
    }

    private async Task LoadAsync()
    {
        _loadCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;

        await ExecuteUIThread(() =>
        {
            IsLoading = true;
            IsActionFailed = false;
        });

        try
        {
            await _runtime.EnsureInitializedAsync(cancellation.Token).ConfigureAwait(false);
            var entries = _runtime.Brain.Entries.Where(static e => e.Kind != BrainEntryKind.Declined).ToList();
            List<MailAccount> accounts;
            try
            {
                accounts = await _accountService.GetAccountsAsync().ConfigureAwait(false) ?? [];
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not load the accounts for What Wino remembers.");
                accounts = [];
            }

            if (cancellation.IsCancellationRequested)
                return;

            await ExecuteUIThread(() =>
            {
                Apply(entries, accounts);
                HasLoaded = true;
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not load What Wino remembers.");
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, cancellation))
                await ExecuteUIThread(() => IsLoading = false);
        }
    }

    private void Apply(List<BrainEntry> entries, List<MailAccount> accounts)
    {
        People.Clear();
        Accounts.Clear();
        Folders.Clear();
        Defaults.Clear();
        Sections.Clear();

        foreach (var entry in entries.OrderBy(static e => e.Value, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = ToItem(entry, accounts);
            switch (entry.Kind)
            {
                case BrainEntryKind.PersonRelation or BrainEntryKind.PersonAlias or BrainEntryKind.SenderLabel or BrainEntryKind.Group:
                    People.Add(item);
                    break;
                case BrainEntryKind.AccountNickname:
                    Accounts.Add(item);
                    break;
                case BrainEntryKind.ContainerSynonym:
                    Folders.Add(item);
                    break;
                default:
                    Defaults.Add(item);
                    break;
            }
        }

        OnPropertyChanged(nameof(HasPeople));
        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(HasDefaults));
        OnPropertyChanged(nameof(HasSections));
        OnPropertyChanged(nameof(HasFacts));
        OnPropertyChanged(nameof(HasContent));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static string Capitalized(string value)
        => string.IsNullOrEmpty(value) ? value : char.ToUpper(value[0], CultureInfo.CurrentCulture) + value[1..];

    /// <summary>One line per entry: what the user said (or the concept) and what it points at on this device.</summary>
    private VoiceBrainFactItem ToItem(BrainEntry entry, List<MailAccount> accounts)
    {
        var subject = entry.Subject;
        // A default is stored about the user ("self"); what it points at is the device key in its value.
        var separator = entry.Kind == BrainEntryKind.Default ? entry.Value.IndexOf('=') : -1;
        var defaultTarget = separator > 0 ? ItemRef.Parse(entry.Value[(separator + 1)..]) : null;
        var accountId = subject.AccountId ?? defaultTarget?.AccountId;
        var account = accountId is { } id ? accounts.FirstOrDefault(a => a.Id == id) : null;
        var accountTitle = account is null ? null
            : !string.IsNullOrWhiteSpace(account.Name) ? account.Name
            : !string.IsNullOrWhiteSpace(account.SenderName) ? account.SenderName
            : account.Address;
        var target = subject.Name ?? subject.Address ?? subject.Text;
        // What the user called it ("my boss") helps; the whole sentence that stated the fact, which names the target, does not.
        var said = entry.SaidAs.FirstOrDefault() is { } words && !(target is not null && words.Contains(target, StringComparison.OrdinalIgnoreCase)) ? words : null;

        var (title, detail) = entry.Kind switch
        {
            BrainEntryKind.Default when entry.Value.StartsWith("calendar=", StringComparison.Ordinal) => (Translator.VoiceBrain_DefaultCalendar,
                defaultTarget?.Kind == ItemKind.Account ? accountTitle ?? target : Join(target ?? said, accountTitle)),
            BrainEntryKind.Default when entry.Value.StartsWith("task", StringComparison.Ordinal) => (Translator.VoiceBrain_DefaultTaskAccount,
                defaultTarget?.Kind == ItemKind.Account ? accountTitle ?? target : Join(target ?? said, accountTitle)),
            BrainEntryKind.Default => (Translator.VoiceBrain_DefaultMailAccount, accountTitle ?? target),
            BrainEntryKind.AccountNickname => (said ?? entry.Value, accountTitle ?? target),
            BrainEntryKind.Pick => (said ?? subject.Text ?? entry.Value, Join(target, accountTitle)),
            _ => (said is null || string.Equals(said, entry.Value, StringComparison.OrdinalIgnoreCase) ? Capitalized(entry.Value) : $"{Capitalized(entry.Value)} ({said})", Join(target, accountTitle)),
        };

        return new VoiceBrainFactItem(
            entry.Id,
            title,
            detail,
            string.Format(CultureInfo.CurrentCulture, Translator.VoiceBrain_DeleteFact, title),
            DeleteFactAsync);
    }

    private async Task DeleteFactAsync(VoiceBrainFactItem item)
    {
        item.IsDeleting = true;
        IsActionFailed = false;
        try
        {
            await _runtime.Brain.ForgetAsync(item.Id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not forget a brain entry.");
            await ExecuteUIThread(() =>
            {
                item.IsDeleting = false;
                IsActionFailed = true;
            });
            return;
        }

        await ExecuteUIThread(() =>
        {
            item.IsDeleting = false;
            People.Remove(item);
            Accounts.Remove(item);
            Folders.Remove(item);
            Defaults.Remove(item);
            OnPropertyChanged(nameof(HasPeople));
            OnPropertyChanged(nameof(HasAccounts));
            OnPropertyChanged(nameof(HasFolders));
            OnPropertyChanged(nameof(HasDefaults));
            OnPropertyChanged(nameof(HasFacts));
            OnPropertyChanged(nameof(HasContent));
            OnPropertyChanged(nameof(IsEmpty));
        });
    }

    private static string? Join(string? first, string? second)
    {
        var parts = new[] { first, second }.Where(static part => !string.IsNullOrWhiteSpace(part)).ToArray();
        return parts.Length == 0 ? null : string.Join(" · ", parts);
    }
}
