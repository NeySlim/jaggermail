#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Extensions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Settings;
using Wino.Core.Domain.Models.Synchronization;
using Wino.Core.Domain.Messaging.Server;
using Wino.Core.Domain.Messaging.UI;
using Wino.Services.Interfaces;

namespace Wino.Services.Synchronization;

/// <summary>
/// Owns the automatic synchronization schedule: the timer intervals, which accounts a live listener (IMAP IDLE,
/// Exchange notifications) covers so the mail timer may skip their inbox ticks, and the quota window. Coverage is
/// recomputed under a private lock whenever an input changes, and each decision is logged once, never per tick.
/// </summary>
public sealed class SyncCoordinator : ISyncCoordinator,
    IRecipient<AccountCreatedMessage>, IRecipient<AccountRemovedMessage>, IRecipient<AccountUpdatedMessage>,
    IRecipient<ImapIdleStateChanged>, IRecipient<ExchangeNotificationStateChanged>
{
    private static readonly (string Name, Func<IPreferencesService, object?> Read)[] WatchedPreferences =
    [
        (nameof(IPreferencesService.EmailSyncIntervalMinutes), p => p.EmailSyncIntervalMinutes),
        (nameof(IPreferencesService.CalendarSyncIntervalMinutes), p => p.CalendarSyncIntervalMinutes),
        (nameof(IPreferencesService.AreQuietHoursEnabled), p => p.AreQuietHoursEnabled),
        (nameof(IPreferencesService.QuietHoursStart), p => p.QuietHoursStart),
        (nameof(IPreferencesService.QuietHoursEnd), p => p.QuietHoursEnd),
        (nameof(IPreferencesService.QuietHoursDays), p => p.QuietHoursDays),
        (nameof(IPreferencesService.NotificationSnoozePreset), p => p.NotificationSnoozePreset),
        (nameof(IPreferencesService.NotificationSnoozeUntilUtcTicks), p => p.NotificationSnoozeUntilUtcTicks == 0 ? null : new DateTimeOffset(p.NotificationSnoozeUntilUtcTicks, TimeSpan.Zero)),
        (nameof(IPreferencesService.SnoozeWhilePresenting), p => p.SnoozeWhilePresenting),
        (nameof(IPreferencesService.AreNewMailNotificationsEnabled), p => p.AreNewMailNotificationsEnabled),
        (nameof(IPreferencesService.MailNotificationScope), p => p.MailNotificationScope),
        (nameof(IPreferencesService.MailNotificationIncludeSharedMailboxes), p => p.MailNotificationIncludeSharedMailboxes),
        (nameof(IPreferencesService.MailNotificationContent), p => p.MailNotificationContent),
        (nameof(IPreferencesService.AreCalendarRemindersEnabled), p => p.AreCalendarRemindersEnabled),
        (nameof(IPreferencesService.AreTaskRemindersEnabled), p => p.AreTaskRemindersEnabled),
    ];

    private readonly IPreferencesService _preferences;
    private readonly IPlatformCapabilities _capabilities;
    private readonly IAccountService _accountService;
    private readonly ISynchronizationManager _synchronizationManager;
    private readonly IMessenger _messenger;
    private readonly TaskQuotaGate _quota;
    private readonly IMailProviderRegistry _providers;
    private readonly ILogger _logger = Log.ForContext<SyncCoordinator>();

    private readonly object _gate = new();
    private readonly Dictionary<Guid, AccountFacts> _accounts = new();
    private readonly Dictionary<Guid, ImapIdleStatus> _idle = new();
    private readonly Dictionary<Guid, ExchangeNotificationStatus> _exchangeNotifications = new();
    private readonly Dictionary<Guid, Coverage> _coverage = new();
    private readonly Dictionary<string, string> _preferenceValues = new(StringComparer.Ordinal);
    private bool _initialized;
    private bool _disposed;

    public SyncCoordinator(
        IPreferencesService preferences,
        IPlatformCapabilities capabilities,
        IAccountService accountService,
        ISynchronizationManager synchronizationManager,
        IMessenger messenger,
        TaskQuotaGate quota,
        IMailProviderRegistry providers)
    {
        _preferences = preferences;
        _capabilities = capabilities;
        _accountService = accountService;
        _synchronizationManager = synchronizationManager;
        _messenger = messenger;
        _quota = quota;
        _providers = providers;
    }

    private bool HasIntervals => SettingAvailability.IsAvailable(PlatformSetting.SyncIntervals, _capabilities);

    public TimeSpan MailSyncInterval
        => TimeSpan.FromMinutes(Math.Max(1, HasIntervals ? _preferences.EmailSyncIntervalMinutes : Constants.DefaultEmailSyncIntervalMinutes));

    public TimeSpan CalendarSyncInterval
        => TimeSpan.FromMinutes(Math.Max(1, HasIntervals ? _preferences.CalendarSyncIntervalMinutes : Constants.DefaultCalendarSyncIntervalMinutes));

    public TimeSpan QuotaWindow => _quota.QuotaWindow;

    public bool IsQuotaBound(MailAccount account, WinoApplicationMode mode) => _quota.IsQuotaBound(account, mode);

    public Task<DateTimeOffset?> GetNextQuotaTaskPullUtcAsync(MailAccount account) => _quota.GetNextTaskPullUtcAsync(account);

    public Task<bool> TryBeginQuotaTaskPullAsync(MailAccount account) => _quota.TryBeginTaskPullAsync(account);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_initialized || _disposed)
                return;
            _initialized = true;
        }

        List<MailAccount> accounts;
        try { accounts = await _accountService.GetAccountsAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.Warning(ex, "The sync coordinator could not read the accounts at startup; coverage starts empty.");
            accounts = [];
        }

        lock (_gate)
        {
            _accounts.Clear();
            foreach (var account in accounts)
                _accounts[account.Id] = AccountFacts.From(account);

            foreach (var synchronizer in EnumerateSynchronizers())
            {
                if (synchronizer is IImapSynchronizer imap && synchronizer.Account is { } account)
                    _idle[account.Id] = imap.IdleStatus;
                else if (synchronizer is IExchangeSynchronizer exchange && synchronizer.Account is { } exchangeAccount)
                    _exchangeNotifications[exchangeAccount.Id] = exchange.NotificationStatus;
            }

            foreach (var (name, read) in WatchedPreferences)
                _preferenceValues[name] = Describe(read(_preferences));
        }

        _preferences.PreferenceChanged += PreferenceChanged;
        _messenger.Register<AccountCreatedMessage>(this);
        _messenger.Register<AccountRemovedMessage>(this);
        _messenger.Register<AccountUpdatedMessage>(this);
        _messenger.Register<ImapIdleStateChanged>(this);
        _messenger.Register<ExchangeNotificationStateChanged>(this);

        Recompute("startup", logChanges: false);
        LogStartupSnapshot(accounts);
    }

    /// <summary>
    /// True when the timer must synchronize the account: no live listener covers it and nothing blocks it. An account
    /// that needs attention is never synchronized by the timer until the user fixes it.
    /// </summary>
    public bool ShouldRunTimerSync(Guid accountId)
    {
        lock (_gate)
        {
            if (!_coverage.TryGetValue(accountId, out var coverage))
                return true;

            return !coverage.IsCovered && coverage.Gap != CoverageGap.AccountAttention;
        }
    }

    public bool IsLive(Guid accountId)
    {
        lock (_gate) return _coverage.TryGetValue(accountId, out var coverage) && coverage.IsCovered;
    }

    public bool ShouldCheckFolders(Guid accountId)
    {
        lock (_gate)
        {
            return _coverage.TryGetValue(accountId, out var coverage)
                && coverage is { IsCovered: true, Kind: LiveCoverageKind.ImapIdle }
                && !(_idle.TryGetValue(accountId, out var idle) && idle.WatchesFolders);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return ValueTask.CompletedTask;
            _disposed = true;
        }

        if (_initialized)
        {
            _preferences.PreferenceChanged -= PreferenceChanged;
            _messenger.UnregisterAll(this);
        }

        return ValueTask.CompletedTask;
    }

    #region Inputs

    public void Receive(AccountCreatedMessage message)
    {
        lock (_gate) _accounts[message.Account.Id] = AccountFacts.From(message.Account);
        Recompute($"account {message.Account.Name} added");
    }

    public void Receive(AccountRemovedMessage message)
    {
        lock (_gate)
        {
            _accounts.Remove(message.Account.Id);
            _idle.Remove(message.Account.Id);
            _exchangeNotifications.Remove(message.Account.Id);
        }

        _quota.Forget(message.Account.Id);

        Recompute($"account {message.Account.Name} removed");
    }

    public void Receive(AccountUpdatedMessage message)
    {
        var updated = AccountFacts.From(message.Account);
        AccountFacts? previous;
        lock (_gate)
        {
            _accounts.TryGetValue(message.Account.Id, out previous);
            _accounts[message.Account.Id] = updated;
        }

        if (previous is null)
        {
            Recompute($"account {message.Account.Name} updated");
            return;
        }

        var changes = previous.DescribeNotificationChanges(updated);
        if (changes.Count > 0)
            _logger.Information("Notification settings changed for account {AccountName} ({AccountId}): {Changes}.", message.Account.Name, message.Account.Id, string.Join(", ", changes));

        if (previous.IsNetworkBlocked != updated.IsNetworkBlocked || previous.IsMailAccessGranted != updated.IsMailAccessGranted)
            Recompute($"account {message.Account.Name} attention changed");
    }

    public void Receive(ImapIdleStateChanged message)
    {
        lock (_gate) _idle[message.AccountId] = message.Status;
        Recompute($"IMAP IDLE {message.Status.State} ({message.Status.Reason})");
    }

    public void Receive(ExchangeNotificationStateChanged message)
    {
        lock (_gate) _exchangeNotifications[message.AccountId] = message.Status;
        Recompute($"Exchange notifications {message.Status.State} ({message.Status.Reason})");
    }

    private void PreferenceChanged(object? sender, string propertyName)
    {
        var watched = Array.Find(WatchedPreferences, p => p.Name == propertyName);
        if (watched.Read is null)
            return;

        string current;
        string? previous;
        try { current = Describe(watched.Read(_preferences)); }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Preference {Preference} could not be read for logging.", propertyName);
            return;
        }

        lock (_gate)
        {
            _preferenceValues.TryGetValue(propertyName, out previous);
            if (previous == current)
                return;
            _preferenceValues[propertyName] = current;
        }

        _logger.Information("Preference {Preference} changed {Previous} -> {Current}.", propertyName, previous ?? "(unset)", current);
    }

    #endregion

    #region Decisions

    /// <summary>Rebuilds the per-account coverage from the inputs and logs what changed.</summary>
    private void Recompute(string cause, bool logChanges = true)
    {
        List<(string Name, Coverage Coverage)> changed = [];

        lock (_gate)
        {
            if (_disposed)
                return;

            foreach (var id in _coverage.Keys.Where(id => !_accounts.ContainsKey(id)).ToList())
                _coverage.Remove(id);

            foreach (var (id, facts) in _accounts)
            {
                var coverage = ComputeCoverage(id, facts);
                if (_coverage.TryGetValue(id, out var previous) && previous == coverage)
                    continue;

                _coverage[id] = coverage;
                changed.Add((facts.Name, coverage));
            }
        }

        if (!logChanges)
            return;

        foreach (var (name, coverage) in changed)
        {
            if (coverage.IsCovered)
                _logger.Information("Account {AccountName} is covered live by {CoverageKind}; inbox timer ticks are skipped ({Cause}).", name, coverage.Kind, cause);
            else if (coverage.Gap == CoverageGap.AccountAttention)
                _logger.Information("Account {AccountName} needs attention; automatic synchronization is paused until it is fixed ({Cause}).", name, cause);
            else
                _logger.Information("Account {AccountName} syncs on the timer: {CoverageGap} ({Cause}).", name, coverage.Gap, cause);
        }
    }

    /// <summary>Called under <see cref="_gate"/>.</summary>
    private Coverage ComputeCoverage(Guid accountId, AccountFacts facts)
    {
        // Attention comes first: such an account is neither covered live nor synchronized by the timer.
        if (facts.IsNetworkBlocked || !facts.IsMailAccessGranted)
            return new(LiveCoverageKind.None, CoverageGap.AccountAttention);

        switch (_providers.GetTraits(facts.Provider).LiveCoverage)
        {
            case LiveCoverageKind.ImapIdle:
                if (!_idle.TryGetValue(accountId, out var idle))
                    return new(LiveCoverageKind.None, CoverageGap.IdleNotRunning);
                if (idle.State == ImapIdleState.Listening)
                    return new(LiveCoverageKind.ImapIdle, CoverageGap.None);
                return new(LiveCoverageKind.None, IsIdleUnsupportedReason(idle.Reason) ? CoverageGap.IdleUnsupported : CoverageGap.IdleNotRunning);

            case LiveCoverageKind.ExchangeNotifications:
                if (_exchangeNotifications.TryGetValue(accountId, out var notifications) && notifications.State == ExchangeNotificationState.Listening)
                    return new(LiveCoverageKind.ExchangeNotifications, CoverageGap.None);
                return new(LiveCoverageKind.None, CoverageGap.ExchangeNotificationsNotRunning);

            default:
                return new(LiveCoverageKind.None, CoverageGap.ProviderUnsupported);
        }
    }

    private static bool IsIdleUnsupportedReason(string? reason)
        => reason is not null && reason.Contains("IDLE", StringComparison.OrdinalIgnoreCase)
           && (reason.Contains("capability", StringComparison.OrdinalIgnoreCase)
               || reason.Contains("rejected", StringComparison.OrdinalIgnoreCase)
               || reason.Contains("cannot", StringComparison.OrdinalIgnoreCase));

    private void LogStartupSnapshot(IReadOnlyList<MailAccount> accounts)
    {
        var quietHours = _preferences.AreQuietHoursEnabled
            ? $"{_preferences.QuietHoursStart:hh\\:mm}-{_preferences.QuietHoursEnd:hh\\:mm} on {_preferences.QuietHoursDays}"
            : "off";
        var snooze = _preferences.NotificationSnoozePreset == NotificationSnoozePreset.None
            ? "none"
            : $"{_preferences.NotificationSnoozePreset} until {Describe(WatchedPreferences.First(p => p.Name == nameof(IPreferencesService.NotificationSnoozeUntilUtcTicks)).Read(_preferences))}";

        _logger.Information("Sync coordinator ready: mail every {MailInterval} min, calendar every {CalendarInterval} min, quiet hours {QuietHours}, snooze {Snooze}, snooze while presenting={SnoozeWhilePresenting}, new mail notifications={NewMailNotifications} ({Scope}, {Content}), calendar reminders={CalendarReminders}, task reminders={TaskReminders}.",
            MailSyncInterval.TotalMinutes, CalendarSyncInterval.TotalMinutes, quietHours, snooze, _preferences.SnoozeWhilePresenting,
            _preferences.AreNewMailNotificationsEnabled, _preferences.MailNotificationScope, _preferences.MailNotificationContent,
            _preferences.AreCalendarRemindersEnabled, _preferences.AreTaskRemindersEnabled);

        foreach (var account in accounts)
        {
            Coverage? coverage;
            lock (_gate) coverage = _coverage.TryGetValue(account.Id, out var c) ? c : null;
            var preferences = account.Preferences;
            _logger.Information("Account {AccountName} ({AccountId}, {Provider}): coverage {CoverageKind}/{CoverageGap}, attention {Attention}, notifications={Notifications}, custom={Custom}, new mail={NewMail}, scope {Scope}, quiet hours {QuietHoursStance}, calendar reminders={CalendarReminders}.",
                account.Name, account.Id, account.ProviderType, coverage?.Kind, coverage?.Gap, account.AttentionReason,
                preferences?.IsNotificationsEnabled, preferences?.HasCustomNotificationSettings, preferences?.IsNewMailNotificationEnabled,
                preferences?.NotificationScope, preferences?.QuietHoursStance, preferences?.AreCalendarRemindersEnabled);
        }
    }

    #endregion

    #region Helpers

    private IEnumerable<IWinoSynchronizerBase> EnumerateSynchronizers()
    {
        try { return _synchronizationManager.GetAllSynchronizers().ToList(); }
        catch (InvalidOperationException)
        {
            // Not initialized yet; IDLE statuses arrive through messages as the loops start.
            return [];
        }
    }

    private static string Describe(object? value)
        => value switch
        {
            null => "(none)",
            DateTimeOffset d => d.ToString("O"),
            TimeSpan t => t.ToString("c"),
            _ => value.ToString() ?? "(none)"
        };

    /// <summary>Why an account is not covered live. <see cref="None"/> means the inbox timer tick may be skipped.</summary>
    private enum CoverageGap
    {
        None,
        ProviderUnsupported,
        IdleUnsupported,
        IdleNotRunning,
        AccountAttention,
        ExchangeNotificationsNotRunning
    }

    private readonly record struct Coverage(LiveCoverageKind Kind, CoverageGap Gap)
    {
        public bool IsCovered => Gap == CoverageGap.None;
    }

    private sealed record AccountFacts(
        string Name,
        MailProviderType Provider,
        bool IsNetworkBlocked,
        bool IsMailAccessGranted,
        bool? NotificationsEnabled,
        bool? HasCustomNotificationSettings,
        bool? NewMailNotificationEnabled,
        MailNotificationScope? NotificationScope,
        bool? ExcludeSharedMailboxNotifications,
        MailNotificationContent? NotificationContent,
        AccountQuietHoursStance? QuietHoursStance,
        bool? CalendarRemindersEnabled)
    {
        public static AccountFacts From(MailAccount account)
        {
            var preferences = account.Preferences;
            return new AccountFacts(
                account.Name,
                account.ProviderType,
                account.IsNetworkAccessBlocked(),
                account.IsMailAccessGranted,
                preferences?.IsNotificationsEnabled,
                preferences?.HasCustomNotificationSettings,
                preferences?.IsNewMailNotificationEnabled,
                preferences?.NotificationScope,
                preferences?.ExcludeSharedMailboxNotifications,
                preferences?.NotificationContent,
                preferences?.QuietHoursStance,
                preferences?.AreCalendarRemindersEnabled);
        }

        public List<string> DescribeNotificationChanges(AccountFacts updated)
        {
            var changes = new List<string>();
            Add(changes, "notifications", NotificationsEnabled, updated.NotificationsEnabled);
            Add(changes, "custom settings", HasCustomNotificationSettings, updated.HasCustomNotificationSettings);
            Add(changes, "new mail", NewMailNotificationEnabled, updated.NewMailNotificationEnabled);
            Add(changes, "scope", NotificationScope, updated.NotificationScope);
            Add(changes, "exclude shared mailboxes", ExcludeSharedMailboxNotifications, updated.ExcludeSharedMailboxNotifications);
            Add(changes, "content", NotificationContent, updated.NotificationContent);
            Add(changes, "quiet hours stance", QuietHoursStance, updated.QuietHoursStance);
            Add(changes, "calendar reminders", CalendarRemindersEnabled, updated.CalendarRemindersEnabled);
            return changes;
        }

        private static void Add<T>(List<string> changes, string label, T previous, T current)
        {
            if (!EqualityComparer<T>.Default.Equals(previous, current))
                changes.Add($"{label} {Describe(previous)} -> {Describe(current)}");
        }
    }

    #endregion
}
