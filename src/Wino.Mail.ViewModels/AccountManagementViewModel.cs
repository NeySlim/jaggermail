using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.Client.Navigation;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Navigation;
using Wino.Mail.ViewModels.Common;
using Wino.Mail.ViewModels.Common.Data;
using Wino.Mail.ViewModels.Data;

namespace Wino.Mail.ViewModels;

public partial class AccountManagementViewModel : CoreBaseViewModel,
    IRecipient<AccountLayoutChanged>,
    IRecipient<AccountCreatedMessage>,
    IRecipient<AccountRemovedMessage>
{
    private readonly SemaphoreSlim _accountsReloadGate = new(1, 1);
    private readonly IMailDialogService _dialogService;
    private readonly IAccountService _accountService;
    private readonly IKnownImapProviderCatalog _providerCatalog;
    private readonly IPreferencesService _preferencesService;
    private readonly IPlatformCapabilities _platformCapabilities;

    public AccountManagementViewModel(IMessenger messenger,
                                      IMailDialogService dialogService,
                                      IAccountService accountService,
                                      IKnownImapProviderCatalog providerCatalog,
                                      IPreferencesService preferencesService,
                                      IPlatformCapabilities platformCapabilities) : base(messenger)
    {
        _dialogService = dialogService;
        _accountService = accountService;
        _providerCatalog = providerCatalog;
        _preferencesService = preferencesService;
        _platformCapabilities = platformCapabilities;
    }

    public ObservableCollection<IAccountProviderDetailViewModel> Accounts { get; } = [];
    public ObservableCollection<IAccountProviderDetailViewModel> StartupAccounts { get; } = [];

    public bool HasAccountsDefined => Accounts.Any();
    public bool CanReorderAccounts => Accounts.Sum(a => a.HoldingAccountCount) > 1;

    [ObservableProperty]
    public partial IAccountProviderDetailViewModel StartupAccount { get; set; }

    partial void OnStartupAccountChanged(IAccountProviderDetailViewModel value)
    {
        if (value != null)
            _preferencesService.StartupEntityId = value.StartupEntityId;
    }

    [RelayCommand]
    private void CreateAccountGroup()
        => Messenger.Send(new BreadcrumbNavigationRequested(Translator.AccountGroupDetailsPage_NewTitle,
                                                           WinoPage.MergedAccountDetailsPage,
                                                           new AccountGroupDetailsNavigationContext(null)));

    public async void Receive(AccountLayoutChanged message) => await InitializeAccountsAsync();

    // Platforms that add accounts in their own window leave this page open, so it does not reload on navigation.
    public async void Receive(AccountCreatedMessage message) => await InitializeAccountsAsync();

    public async void Receive(AccountRemovedMessage message) => await InitializeAccountsAsync();

    protected override void RegisterRecipients()
    {
        base.RegisterRecipients();

        Messenger.Register<AccountLayoutChanged>(this);
        Messenger.Register<AccountCreatedMessage>(this);
        Messenger.Register<AccountRemovedMessage>(this);
    }

    protected override void UnregisterRecipients()
    {
        base.UnregisterRecipients();

        Messenger.Unregister<AccountLayoutChanged>(this);
        Messenger.Unregister<AccountCreatedMessage>(this);
        Messenger.Unregister<AccountRemovedMessage>(this);
    }

    [RelayCommand]
    private void AddNewAccount()
        => Messenger.Send(new BreadcrumbNavigationRequested(
            Translator.WelcomeWizard_Step2Title,
            AccountSetupNavigation.GetAddAccountPage(_platformCapabilities),
            ProviderSelectionNavigationContext.CreateForSettingsAddAccount()));

    /// <summary>
    /// Opens account setup once for each account the user picked from other mail clients. Nothing is added before the
    /// user finishes an account's setup.
    /// </summary>
    [RelayCommand]
    private async Task ImportFromOtherMailClientsAsync()
    {
        var selected = await _dialogService.ShowMailClientImportDialogAsync();
        if (selected is not { Count: > 0 })
            return;

        Messenger.Send(new BreadcrumbNavigationRequested(
            Translator.MailClientImport_Title,
            WinoPage.AccountSetupPage,
            ProviderSelectionNavigationContext.CreateForImport(ProviderSelectionHostMode.SettingsAddAccount, selected)));
    }

    [RelayCommand]
    private void NavigateAccountDetails(AccountProviderDetailViewModel accountDetails)
    {
        if (accountDetails?.Account == null)
            return;

        Messenger.Send(new BreadcrumbNavigationRequested(GetAccountDetailsTitle(accountDetails.Account),
                                                         WinoPage.AccountDetailsPage,
                                                         accountDetails.Account.Id));
    }

    [RelayCommand]
    private void EditMergedAccounts(MergedAccountProviderDetailViewModel mergedAccountProviderDetailViewModel)
    {
        Messenger.Send(new BreadcrumbNavigationRequested(mergedAccountProviderDetailViewModel.MergedInbox.Name,
                                             WinoPage.MergedAccountDetailsPage,
                                             mergedAccountProviderDetailViewModel));
    }

    [RelayCommand(CanExecute = nameof(CanReorderAccounts))]
    private Task ReorderAccountsAsync() => _dialogService.ShowAccountReorderDialogAsync(availableAccounts: Accounts);

    public override async void OnNavigatedTo(NavigationMode mode, object? parameters)
        => await InitializeAsync(mode, parameters);

    public async Task InitializeAsync(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedTo(mode, parameters);

        Accounts.CollectionChanged -= AccountsChanged;
        Accounts.CollectionChanged += AccountsChanged;

        await InitializeAccountsAsync();

        // Returning here from the account must not forward into it again.
        if (mode != NavigationMode.Back && parameters is AccountDetailsNavigationContext accountDetailsContext)
        {
            NavigateToRequestedAccountDetails(accountDetailsContext);
        }
    }

    public override void OnNavigatedFrom(NavigationMode mode, object? parameters)
    {
        base.OnNavigatedFrom(mode, parameters);

        Accounts.CollectionChanged -= AccountsChanged;
    }

    public async Task InitializeAccountsAsync()
    {
        // Reloads can overlap (navigation and account messages); each clears and refills the list.
        await _accountsReloadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await ReloadAccountsAsync().ConfigureAwait(false);
        }
        finally
        {
            _accountsReloadGate.Release();
        }
    }

    private async Task ReloadAccountsAsync()
    {
        await ExecuteUIThread(() =>
        {
            StartupAccount = null;
            Accounts.Clear();
        }).ConfigureAwait(false);

        var accounts = await _accountService.GetAccountsAsync().ConfigureAwait(false);

        // Group accounts and display merged ones at the top.
        var groupedAccounts = accounts.GroupBy(a => a.MergedInboxId);

        await ExecuteUIThread(() =>
        {
            foreach (var accountGroup in groupedAccounts)
            {
                var mergedInboxId = accountGroup.Key;

                if (mergedInboxId == null)
                {
                    foreach (var account in accountGroup)
                    {
                        Accounts.Add(GetAccountProviderDetails(account));
                    }
                }
                else
                {
                    var mergedInbox = accountGroup.First(a => a.MergedInboxId == mergedInboxId).MergedInbox;

                    var holdingAccountProviderDetails = accountGroup.Select(GetAccountProviderDetails).ToList();
                    Accounts.Add(new MergedAccountProviderDetailViewModel(mergedInbox, holdingAccountProviderDetails));
                }
            }
        });
    }

    private AccountProviderDetailViewModel GetAccountProviderDetails(MailAccount account)
        => new(_providerCatalog.GetProviderDetail(account.ProviderType), account);

    private void NavigateToRequestedAccountDetails(AccountDetailsNavigationContext navigationContext)
    {
        var accountDetails = FindAccountDetails(navigationContext.AccountId);
        if (accountDetails?.Account == null)
            return;

        Messenger.Send(new BreadcrumbNavigationRequested(GetAccountDetailsTitle(accountDetails.Account),
                                                         WinoPage.AccountDetailsPage,
                                                         navigationContext));
    }

    private void AccountsChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasAccountsDefined));
        ReorderAccountsCommand.NotifyCanExecuteChanged();
        RefreshStartupAccounts();
        RestoreStartupAccountSelection();
    }

    private void RefreshStartupAccounts()
    {
        StartupAccounts.Clear();

        foreach (var account in Accounts.Where(IsStartupEligible))
        {
            StartupAccounts.Add(account);
        }
    }

    private void RestoreStartupAccountSelection()
    {
        if (_preferencesService.StartupEntityId is not { } startupEntityId)
            return;

        var startupAccount = Accounts.FirstOrDefault(account =>
            account.StartupEntityId == startupEntityId && IsStartupEligible(account));

        if (startupAccount == null)
            return;

        // Reordering removes and reinserts items, which can clear ComboBox.SelectedItem before the item returns.
        if (!ReferenceEquals(StartupAccount, startupAccount))
        {
            StartupAccount = startupAccount;
            return;
        }

        OnPropertyChanged(nameof(StartupAccount));
    }

    private AccountProviderDetailViewModel FindAccountDetails(Guid accountId)
    {
        foreach (var account in Accounts)
        {
            if (account is AccountProviderDetailViewModel accountDetails && accountDetails.Account.Id == accountId)
                return accountDetails;

            if (account is MergedAccountProviderDetailViewModel mergedAccountDetails)
            {
                var holdingAccount = mergedAccountDetails.HoldingAccounts
                    .FirstOrDefault(item => item.Account.Id == accountId);
                if (holdingAccount != null)
                    return holdingAccount;
            }
        }

        return null;
    }

    private static string GetAccountDetailsTitle(MailAccount account)
        => !string.IsNullOrWhiteSpace(account?.Name)
            ? account.Name
            : !string.IsNullOrWhiteSpace(account?.Address) ? account.Address : Translator.AccountDetailsPage_Title;

    private static bool IsStartupEligible(IAccountProviderDetailViewModel account)
    {
        return account switch
        {
            AccountProviderDetailViewModel accountViewModel => accountViewModel.Account.IsMailAccessGranted,
            MergedAccountProviderDetailViewModel mergedAccountViewModel => mergedAccountViewModel.HoldingAccounts.Any(a => a.Account.IsMailAccessGranted),
            _ => true
        };
    }
}
