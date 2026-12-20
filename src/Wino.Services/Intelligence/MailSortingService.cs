#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Services.Intelligence;

/// <summary>
/// Automatic sorting's settings and guard rails, stored on this device only (never exported, never in a backup): the
/// provider chosen for sorting, the agreement bound to that provider, the monthly ceiling with this month's count, and the
/// pause state with its reason. Every request for sorting reserves its messages here first, so several accounts sorting at
/// once share one count. A pause caused by the server is lifted by itself only after the server answers a model-list
/// request again (which carries no mail), and at most twice in a row; every other pause waits for the user.
/// </summary>
public sealed class MailSortingService : IMailSortingService, IRecipient<AiProvidersChanged>, IRecipient<ChatGptAccountChanged>, IDisposable
{
    // Stored setting names: never change them.
    private const string ProviderKey = "AiSortingProviderId";
    private const string AgreementKey = "AiSortingAgreement";
    private const string LimitKey = "AiSortingMonthlyLimit";
    private const string CountKey = "AiSortingMonthCount";
    private const string PauseKey = "AiSortingPause";
    private const string WaitingKey = "AiSortingWaitingSince";
    private const int NoLimit = -1;

    /// <summary>Delays before the server is checked again, per pause in a row; after the last one the pause waits for the user.</summary>
    private static readonly TimeSpan[] ResumeDelays = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30)];
    private static readonly TimeSpan MaximumProbeDelay = TimeSpan.FromHours(6);
    private const int UnreadableBatchesBeforePause = 3;
    private static readonly TimeSpan FutureDateTolerance = TimeSpan.FromDays(1);

    private readonly ILogger _logger = Log.ForContext<MailSortingService>();
    private readonly AiProviderService _providers;
    private readonly IChatGptAccountService _chatGpt;
    private readonly IConfigurationService _configuration;
    private readonly IAccountService _accounts;
    private readonly IFolderService _folders;
    private readonly IMessenger _messenger;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();

    private Guid? _providerId;
    private Agreement? _agreement;
    private int? _limit;
    private string _countMonth;
    private int _count;
    private PauseRecord _pause;
    private DateTimeOffset? _waitingSince;
    private int _unreadableBatches;
    private TimeSpan _probeDelay;
    private ITimer? _probeTimer;
    private ITimer? _monthTimer;
    private MailSortingState? _lastPublished;
    private int _probing;

    /// <summary>Whether an account sorts new mail now; null until known. Only the status sentence uses it.</summary>
    private bool? _hasCoveredAccount;
    private int _coverageVersion;

    /// <summary>
    /// 1 once the accounts were asked. The service can be created before the database is open, so the first reader of
    /// the state asks, and a read that failed is asked again by the next reader.
    /// </summary>
    private int _coverageAsked;

    public MailSortingService(AiProviderService providers, IChatGptAccountService chatGpt, IConfigurationService configuration, IAccountService accounts, IFolderService folders, IMessenger messenger)
        : this(providers, chatGpt, configuration, accounts, folders, messenger, TimeProvider.System)
    {
    }

    /// <summary>The clock is a seam for verification programs only; the app always uses the system clock.</summary>
    internal MailSortingService(AiProviderService providers, IChatGptAccountService chatGpt, IConfigurationService configuration, IAccountService accounts, IFolderService folders, IMessenger messenger, TimeProvider time)
    {
        _providers = providers;
        _chatGpt = chatGpt;
        _configuration = configuration;
        _accounts = accounts;
        _folders = folders;
        _messenger = messenger;
        Time = time;

        _providerId = Guid.TryParse(configuration.Get<string?>(ProviderKey, null), out var id) && id != Guid.Empty ? id : null;
        _agreement = Agreement.Parse(configuration.Get<string?>(AgreementKey, null));
        var limit = configuration.Get(LimitKey, MailSortingLimits.DefaultMonthlyLimit);
        _limit = limit == NoLimit ? null : Math.Clamp(limit, MailSortingLimits.MinimumMonthlyLimit, MailSortingLimits.MaximumMonthlyLimit);
        (_countMonth, _count) = ParseCount(configuration.Get<string?>(CountKey, null));
        _pause = PauseRecord.Parse(configuration.Get<string?>(PauseKey, null));
        _waitingSince = long.TryParse(configuration.Get<string?>(WaitingKey, null), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks > 0
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;
        _probeDelay = ResumeDelays[0];

        messenger.Register<AiProvidersChanged>(this);
        messenger.Register<ChatGptAccountChanged>(this);
        messenger.Register<AccountCreatedMessage>(this, static (recipient, _) => ((MailSortingService)recipient).RefreshCoverage());
        messenger.Register<AccountUpdatedMessage>(this, static (recipient, _) => ((MailSortingService)recipient).RefreshCoverage());
        messenger.Register<AccountRemovedMessage>(this, static (recipient, _) => ((MailSortingService)recipient).RefreshCoverage());
        messenger.Register<IntelligenceVisibilityChanged>(this, static (recipient, _) => ((MailSortingService)recipient).RefreshCoverage());
        ScheduleMonthTimer();
        if (_pause.NextAttemptUtc is { } next)
            ScheduleProbe(next);
        _lastPublished = Compute();
    }

    internal TimeProvider Time { get; }

    public MailSortingState State
    {
        get
        {
            if (Interlocked.Exchange(ref _coverageAsked, 1) == 0)
                RefreshCoverage();

            return Compute();
        }
    }

    /// <summary>The provider to sort with: chosen, complete and agreed to; null otherwise.</summary>
    internal Guid? SortingProviderId => Compute() is { IsClassificationAvailable: true } state ? state.ProviderId : null;

    /// <summary>New mail may be sent now (not paused, ceiling not reached).</summary>
    internal bool CanSortAutomatically => Compute().IsAutomaticSortingRunning;

    /// <summary>
    /// Whether a mail that arrived at <paramref name="receivedUtc"/> is new mail automatic sorting may send: it arrived
    /// after the user agreed, and recently, or it waits since a pause (a month at the ceiling can outlast the window).
    /// Anything older is sorted only when the user asks.
    /// </summary>
    internal bool IsNewMail(DateTime? receivedUtc)
    {
        Agreement? agreement;
        DateTimeOffset? waiting;
        lock (_gate)
            (agreement, waiting) = (_agreement, _waitingSince);

        if (receivedUtc is not { } received || agreement is null)
            return false;

        // A date in the future comes from a sender's clock, not from the arrival: such a mail is not taken as new.
        var arrived = new DateTimeOffset(DateTime.SpecifyKind(received, DateTimeKind.Utc));
        var now = Time.GetUtcNow();
        return arrived >= agreement.AgreedUtc && arrived <= now + FutureDateTolerance &&
               (arrived >= now - MailSortingLimits.NewMailWindow || (waiting is { } since && arrived >= since));
    }

    /// <summary>The oldest arrival time the catch-up after a pause looks at, or null when no new mail waits.</summary>
    internal DateTimeOffset? WaitingSinceUtc
    {
        get
        {
            lock (_gate)
                return _waitingSince;
        }
    }

    // ---- settings ------------------------------------------------------------------

    public Task SelectProviderAsync(Guid? providerId, CancellationToken cancellationToken = default)
    {
        if (providerId is { } id && _providers.Providers.All(x => x.Id != id))
            throw new ArgumentException("No AI provider has this id.", nameof(providerId));

        lock (_gate)
        {
            if (_providerId == providerId)
                return Task.CompletedTask;

            _providerId = providerId;
            if (providerId is { } value)
                _configuration.Set(ProviderKey, value.ToString("D"));
            else
                _configuration.Remove(ProviderKey);

            // Any other choice, None included, ends the agreement: choosing a provider again always asks again, and
            // mail that arrived in between is never new mail for it.
            WithdrawLocked();
        }

        _logger.Information("Sorting provider {Choice}", providerId is null ? "none" : "chosen");
        Publish();
        return Task.CompletedTask;
    }

    public async Task<MailSortingAgreementText> GetAgreementTextAsync(CancellationToken cancellationToken = default)
    {
        var state = Compute();
        if (state.ProviderId is not { } providerId || _providers.Providers.FirstOrDefault(x => x.Id == providerId) is not { } provider)
            throw new InvalidOperationException("No provider is chosen for sorting.");

        var covered = await DescribeCoveredAccountsAsync(cancellationToken).ConfigureAwait(false);
        var name = provider.Name;
        var address = DisplayAddress(provider);
        var parts = new List<string>
        {
            string.Format(Translator.MailSorting_AgreementSendFormat, name, address),
            covered.Count > 0
                ? string.Format(Translator.MailSorting_AgreementCoveredFormat, string.Join("; ", covered))
                : Translator.MailSorting_AgreementNoAccount,
            state.MonthlyLimit is { } limit
                ? string.Format(CultureInfo.CurrentCulture, Translator.IsSingular(limit) ? Translator.MailSorting_AgreementLimitOneFormat : Translator.MailSorting_AgreementLimitFormat, limit)
                : Translator.MailSorting_AgreementNoLimit,
            Translator.MailSorting_AgreementOlderMail,
        };

        if (provider.Kind == AiProviderKind.ChatGpt)
            parts.Add(Translator.MailSorting_AgreementChatGpt);

        parts.Add(Translator.MailSorting_AgreementStop);

        return new MailSortingAgreementText(
            providerId,
            name,
            address,
            string.Format(Translator.MailSorting_AgreementTitleFormat, name),
            string.Join("\n\n", parts),
            covered,
            Translator.MailSorting_AgreeButton);
    }

    public Task AgreeAsync(Guid providerId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_providerId != providerId || _providers.Providers.FirstOrDefault(x => x.Id == providerId) is not { } provider)
                throw new InvalidOperationException("Only the provider chosen for sorting can be agreed to.");
            if (!AiProviderDefaults.IsComplete(provider))
                throw new InvalidOperationException("The provider chosen for sorting is not complete.");

            _agreement = new Agreement(provider.Id, provider.Kind, provider.Endpoint, Time.GetUtcNow(), provider.Kind == AiProviderKind.ChatGpt ? _chatGpt.State.SignInId : null);
            _configuration.Set(AgreementKey, _agreement.Format());
            ClearPauseLocked();
            ClearWaitingLocked();
        }

        _logger.Information("Automatic sorting agreed to for a {Kind} provider", Compute().ProviderKind);
        Publish();
        return Task.CompletedTask;
    }

    public Task WithdrawAgreementAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_agreement is null)
                return Task.CompletedTask;

            WithdrawLocked();
        }

        _logger.Information("Automatic sorting agreement withdrawn");
        Publish();
        return Task.CompletedTask;
    }

    public Task SetMonthlyLimitAsync(int? limit, CancellationToken cancellationToken = default)
    {
        if (limit is { } value && value is < MailSortingLimits.MinimumMonthlyLimit or > MailSortingLimits.MaximumMonthlyLimit)
            throw new ArgumentOutOfRangeException(nameof(limit), limit, null);

        lock (_gate)
        {
            if (_limit == limit)
                return Task.CompletedTask;

            _limit = limit;
            _configuration.Set(LimitKey, limit ?? NoLimit);
        }

        _logger.Information("Sorting monthly ceiling set to {Limit}", limit?.ToString(CultureInfo.InvariantCulture) ?? "none");
        Publish();
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        UserActed();
        return Task.CompletedTask;
    }

    // ---- what the classifier and the coordinator report ------------------------------

    /// <summary>
    /// Reserves up to <paramref name="count"/> messages of this month's ceiling before a request is sent, and returns how
    /// many may be sent (0 at the ceiling). Shared by every account.
    /// </summary>
    internal int TryReserve(int count)
    {
        if (count <= 0)
            return 0;

        int granted;
        lock (_gate)
        {
            RollMonthLocked();
            var providerId = _providerId;
            var kind = _providers.Providers.FirstOrDefault(x => x.Id == providerId)?.Kind;
            granted = EffectiveLimit(_limit, kind) is { } limit ? Math.Clamp(limit - _count, 0, count) : count;
            if (granted > 0)
            {
                _count += granted;
                _configuration.Set(CountKey, FormatCount(_countMonth, _count));
            }
        }

        if (granted < count)
            _logger.Information("Sorting monthly ceiling reached: {Granted} of {Requested} messages may be sent", granted, count);

        Publish();
        return granted;
    }

    /// <summary>Gives back messages reserved for a request that was not sent after all (a retry the ceiling cut short).</summary>
    internal void Release(int count)
    {
        if (count <= 0)
            return;

        lock (_gate)
        {
            RollMonthLocked();
            _count = Math.Max(0, _count - count);
            _configuration.Set(CountKey, FormatCount(_countMonth, _count));
        }

        Publish();
    }

    /// <summary>
    /// A request was answered and at least one message could be read: the unreadable streak starts over. The pause
    /// streak starts over only once nothing waits from a pause: mail that keeps failing waits there, and other mail
    /// sorted well meanwhile must not let it be sent again and again.
    /// </summary>
    internal void ReportSuccess()
    {
        lock (_gate)
        {
            _unreadableBatches = 0;
            if (_pause.Streak == 0 || _pause.Reason != MailSortingPauseReason.None || _waitingSince is not null)
                return;

            _pause = PauseRecord.None;
            _configuration.Remove(PauseKey);
        }
    }

    /// <summary>A request was answered but no message of it could be read. Returns true when that paused sorting.</summary>
    internal bool ReportUnreadable()
    {
        lock (_gate)
        {
            if (++_unreadableBatches < UnreadableBatchesBeforePause)
                return false;
        }

        Pause(MailSortingPauseReason.UnreadableAnswers);
        return true;
    }

    /// <summary>
    /// Pauses automatic sorting. A server that cannot be reached, fails or asks to slow down is checked again later by
    /// itself (5 minutes, then 30); a third pause in a row, and every other reason, waits for the user.
    /// </summary>
    internal void Pause(MailSortingPauseReason reason)
    {
        if (reason is MailSortingPauseReason.None or MailSortingPauseReason.MonthlyLimit)
            return;

        DateTimeOffset? next = null;
        lock (_gate)
        {
            var streak = _pause.Streak + 1;
            if (IsServerReason(reason) && streak <= ResumeDelays.Length)
            {
                _probeDelay = ResumeDelays[streak - 1];
                next = Time.GetUtcNow() + _probeDelay;
            }

            _unreadableBatches = 0;
            _pause = new PauseRecord(reason, next, streak);
            _configuration.Set(PauseKey, _pause.Format());
        }

        _logger.Warning("Automatic sorting paused: {Reason}, {Streak} in a row, {Resume}", reason, _pause.Streak, next is null ? "waits for the user" : "checks the server later");
        if (next is { } at)
            ScheduleProbe(at);

        Publish();
    }

    /// <summary>The user started sorting or pressed Resume: a pause that waits for the user ends.</summary>
    internal void UserActed()
    {
        lock (_gate)
        {
            if (_pause.Reason == MailSortingPauseReason.None)
                return;

            ClearPauseLocked();
        }

        _logger.Information("Automatic sorting resumed by the user");
        Publish();
    }

    /// <summary>New mail that arrived at <paramref name="receivedUtc"/> could not be sent: it is sorted after the pause.</summary>
    internal void NoteWaiting(DateTime receivedUtc)
    {
        var arrived = new DateTimeOffset(DateTime.SpecifyKind(receivedUtc, DateTimeKind.Utc));
        lock (_gate)
        {
            if (_waitingSince is { } current && current <= arrived)
                return;

            _waitingSince = arrived;
            _configuration.Set(WaitingKey, arrived.UtcTicks.ToString(CultureInfo.InvariantCulture));
        }

        Publish();
    }

    /// <summary>The catch-up after a pause sent everything that waited.</summary>
    internal void ClearWaiting(DateTimeOffset? upTo)
    {
        lock (_gate)
        {
            if (_waitingSince is null || (upTo is { } limit && _waitingSince > limit))
                return;

            ClearWaitingLocked();

            // Everything that waited went through: the pauses in a row are over.
            if (_pause is { Reason: MailSortingPauseReason.None, Streak: > 0 })
            {
                _pause = PauseRecord.None;
                _configuration.Remove(PauseKey);
            }
        }

        Publish();
    }

    // ---- messages ------------------------------------------------------------------

    public void Receive(AiProvidersChanged message)
    {
        // A provider removed, or edited to another kind or address, loses the agreement for good: setting the old
        // address back later asks again.
        var withdrawn = false;
        lock (_gate)
        {
            if (_agreement is { } agreement &&
                _providers.Providers.FirstOrDefault(x => x.Id == agreement.ProviderId) is var provider &&
                (provider is null || !agreement.Matches(provider, _chatGpt.State)))
            {
                WithdrawLocked();
                withdrawn = true;
            }
        }

        if (withdrawn)
            _logger.Information("Automatic sorting agreement withdrawn: the provider was removed or its address changed");

        Publish();
    }

    /// <summary>Reads again whether an account sorts new mail, for the status sentence; runs in the background.</summary>
    private void RefreshCoverage() => _ = RefreshCoverageAsync(Interlocked.Increment(ref _coverageVersion));

    private async Task RefreshCoverageAsync(int version)
    {
        try
        {
            var covered = false;
            foreach (var account in await _accounts.GetAccountsAsync().ConfigureAwait(false) ?? [])
            {
                if (SortsNewMail(account))
                {
                    covered = true;
                    break;
                }
            }

            lock (_gate)
            {
                if (version != _coverageVersion || _hasCoveredAccount == covered)
                    return;

                _hasCoveredAccount = covered;
            }

            Publish();
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _coverageAsked, 0);
            _logger.Debug("Could not read which accounts sort new mail yet: {Error}", exception.GetType().Name);
        }
    }

    private static bool SortsNewMail(MailAccount account)
        => account is { IsMailAccessGranted: true, Preferences: { IsSemanticIndexingEnabled: true, AutomaticallyIndexNewMessages: true } } &&
           RemoteMessageIdentity.IsSupported(account.ProviderType);

    public void Receive(ChatGptAccountChanged message)
    {
        // The express consent to background use ends with the ChatGPT sign-in it was given during: signing out ends it,
        // and any other sign-in, to the same account or another, asks again.
        var withdrawn = false;
        lock (_gate)
        {
            if (_agreement is { Kind: AiProviderKind.ChatGpt } agreement && agreement.SignInId != message.State.SignInId)
            {
                WithdrawLocked();
                withdrawn = true;
            }
        }

        if (withdrawn)
            _logger.Information("Automatic sorting agreement withdrawn: the ChatGPT sign-in it was given during ended");

        Publish();
    }

    public void Dispose()
    {
        _messenger.UnregisterAll(this);
        _lifetime.Cancel();
        lock (_gate)
        {
            _probeTimer?.Dispose();
            _monthTimer?.Dispose();
            _probeTimer = null;
            _monthTimer = null;
        }

        _lifetime.Dispose();
    }

    // ---- state ---------------------------------------------------------------------

    private MailSortingState Compute()
    {
        Guid? providerId;
        Agreement? agreement;
        int? limit;
        int count;
        PauseRecord pause;
        DateTimeOffset? waiting;
        bool? hasCoveredAccount;
        lock (_gate)
        {
            providerId = _providerId;
            agreement = _agreement;
            limit = _limit;
            count = IsLaterMonth(CurrentMonth(), _countMonth) ? 0 : _count;
            pause = _pause;
            waiting = _waitingSince;
            hasCoveredAccount = _hasCoveredAccount;
        }

        var provider = providerId is { } id ? _providers.Providers.FirstOrDefault(x => x.Id == id) : null;
        limit = EffectiveLimit(limit, provider?.Kind);
        var name = provider?.Name ?? string.Empty;
        var address = provider is null ? string.Empty : DisplayAddress(provider);
        var agreedUtc = provider is not null && agreement is not null && agreement.Matches(provider, _chatGpt.State) ? agreement.AgreedUtc : (DateTimeOffset?)null;

        MailSortingStatus status;
        var reason = MailSortingPauseReason.None;
        if (providerId is null)
            status = MailSortingStatus.Off;
        else if (provider is null)
            status = MailSortingStatus.ProviderMissing;
        else if (!AiProviderDefaults.IsComplete(provider))
            status = MailSortingStatus.ProviderIncomplete;
        else if (agreedUtc is null)
            status = MailSortingStatus.AgreementRequired;
        else if (pause.Reason != MailSortingPauseReason.None)
            (status, reason) = (MailSortingStatus.Paused, pause.Reason);
        else if (limit is { } ceiling && count >= ceiling)
            (status, reason) = (MailSortingStatus.Paused, MailSortingPauseReason.MonthlyLimit);
        else
            status = MailSortingStatus.Active;

        var next = reason == pause.Reason ? pause.NextAttemptUtc : null;
        return new MailSortingState(
            status,
            providerId,
            name,
            address,
            provider?.Kind,
            agreedUtc,
            limit,
            count,
            reason,
            next,
            status is MailSortingStatus.Active or MailSortingStatus.Paused ? waiting : null,
            Describe(status, reason, name, provider?.Model ?? string.Empty, limit, next, hasCoveredAccount != false));
    }

    private string Describe(MailSortingStatus status, MailSortingPauseReason reason, string name, string model, int? limit, DateTimeOffset? next, bool hasCoveredAccount) => status switch
    {
        MailSortingStatus.Off => Translator.MailSorting_StatusOff,
        MailSortingStatus.ProviderMissing => Translator.MailSorting_StatusProviderMissing,
        MailSortingStatus.ProviderIncomplete => string.Format(Translator.MailSorting_StatusProviderIncompleteFormat, name),
        MailSortingStatus.AgreementRequired => string.Format(Translator.MailSorting_StatusAgreementRequiredFormat, name),
        MailSortingStatus.Active when !hasCoveredAccount => string.Format(Translator.MailSorting_StatusActiveNoAccountFormat, name),
        MailSortingStatus.Active => string.Format(Translator.MailSorting_StatusActiveFormat, name),
        _ => DescribePause(reason, name, model, limit, next),
    };

    private string DescribePause(MailSortingPauseReason reason, string name, string model, int? limit, DateTimeOffset? next)
    {
        if (reason == MailSortingPauseReason.MonthlyLimit)
        {
            var resumes = NextMonthStart().Date;
            return string.Format(CultureInfo.CurrentCulture, Translator.MailSorting_PausedMonthlyLimitFormat, limit ?? 0, resumes);
        }

        var sentence = reason switch
        {
            MailSortingPauseReason.UsageLimit => Translator.MailSorting_PausedUsageLimit,
            MailSortingPauseReason.RateLimited => string.Format(Translator.MailSorting_PausedRateLimitedFormat, name),
            MailSortingPauseReason.OutOfCredit => string.Format(Translator.MailSorting_PausedOutOfCreditFormat, name),
            MailSortingPauseReason.KeyRefused => string.Format(Translator.MailSorting_PausedKeyRefusedFormat, name),
            MailSortingPauseReason.SignedOut => Translator.MailSorting_PausedSignedOut,
            MailSortingPauseReason.PlanUnavailable => Translator.MailSorting_PausedPlanUnavailable,
            MailSortingPauseReason.ModelNotFound => string.Format(Translator.MailSorting_PausedModelNotFoundFormat, name, model),
            MailSortingPauseReason.Unreachable => string.Format(Translator.MailSorting_PausedUnreachableFormat, name),
            MailSortingPauseReason.ServerFailing => string.Format(Translator.MailSorting_PausedServerFailingFormat, name),
            MailSortingPauseReason.UnreadableAnswers => string.Format(Translator.MailSorting_PausedUnreadableFormat, name),
            _ => string.Empty,
        };

        var tail = next is { } at
            ? string.Format(CultureInfo.CurrentCulture, Translator.MailSorting_PausedRetryAtFormat, TimeZoneInfo.ConvertTime(at, Time.LocalTimeZone).DateTime)
            : IsServerReason(reason) ? Translator.MailSorting_PausedResumeToRetry : string.Empty;
        return tail.Length == 0 ? sentence : sentence + " " + tail;
    }

    private void Publish()
    {
        var state = Compute();
        lock (_gate)
        {
            if (state == _lastPublished)
                return;

            _lastPublished = state;
        }

        _messenger.Send(new MailSortingStateChanged(state));
    }

    private async Task<IReadOnlyList<string>> DescribeCoveredAccountsAsync(CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        foreach (var account in await _accounts.GetAccountsAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SortsNewMail(account) || account.Preferences is not { } preferences)
                continue;

            var folders = await _folders.GetFoldersAsync(account.Id).ConfigureAwait(false);
            var names = preferences.IsIntelligenceFolderSelectionInitialized
                ? folders.Where(folder => !string.IsNullOrEmpty(folder.RemoteFolderId) && preferences.SelectedIntelligenceFolderIds.Contains(folder.RemoteFolderId))
                         .Select(static folder => folder.FolderName)
                : folders.Where(static folder => folder.SpecialFolderType == SpecialFolderType.Inbox).Select(static folder => folder.FolderName);
            var list = names.Where(static folderName => !string.IsNullOrWhiteSpace(folderName)).Distinct(StringComparer.CurrentCulture).ToList();
            if (list.Count > 0)
                lines.Add(string.Format(Translator.MailSorting_AgreementCoveredLineFormat, account.Address, string.Join(", ", list)));
        }

        return lines;
    }

    private static string DisplayAddress(AiProvider provider)
    {
        var defaults = AiProviderDefaults.For(provider.Kind);
        return defaults.HasEditableEndpoint ? provider.Endpoint : defaults.Endpoint;
    }

    private static bool IsServerReason(MailSortingPauseReason reason)
        => reason is MailSortingPauseReason.Unreachable or MailSortingPauseReason.ServerFailing or MailSortingPauseReason.RateLimited;

    private void WithdrawLocked()
    {
        _agreement = null;
        _configuration.Remove(AgreementKey);
        ClearPauseLocked();
        ClearWaitingLocked();
    }

    private void ClearPauseLocked()
    {
        _pause = PauseRecord.None;
        _unreadableBatches = 0;
        _probeTimer?.Dispose();
        _probeTimer = null;
        _configuration.Remove(PauseKey);
    }

    private void ClearWaitingLocked()
    {
        _waitingSince = null;
        _configuration.Remove(WaitingKey);
    }

    // ---- server checks and the month -------------------------------------------------

    private void ScheduleProbe(DateTimeOffset at)
    {
        lock (_gate)
        {
            if (_lifetime.IsCancellationRequested)
                return;

            _probeTimer?.Dispose();
            // A stored time far ahead (the clock was set back) is checked now rather than waited for; a timer cannot wait
            // more than about 49 days anyway.
            var due = at - Time.GetUtcNow();
            if (due < TimeSpan.Zero || due > MaximumProbeDelay)
                due = TimeSpan.Zero;
            _probeTimer = Time.CreateTimer(static state => _ = ((MailSortingService)state!).ProbeAsync(), this, due, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task ProbeAsync()
    {
        if (Interlocked.Exchange(ref _probing, 1) == 1)
            return;

        try
        {
            Guid? providerId;
            lock (_gate)
            {
                if (_pause.NextAttemptUtc is null)
                    return;

                providerId = _providerId;
            }

            if (providerId is not { } id)
                return;

            try
            {
                await _providers.ProbeAsync(id, _lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                DateTimeOffset next;
                lock (_gate)
                {
                    if (_pause.NextAttemptUtc is null)
                        return;

                    _probeDelay = TimeSpan.FromTicks(Math.Min(_probeDelay.Ticks * 2, MaximumProbeDelay.Ticks));
                    next = Time.GetUtcNow() + _probeDelay;
                    _pause = _pause with { NextAttemptUtc = next };
                    _configuration.Set(PauseKey, _pause.Format());
                }

                _logger.Information("Sorting server check failed ({Error}); next check in {Minutes} min",
                    exception is AiProviderException provider ? provider.Error.ToString() : exception.GetType().Name, (int)_probeDelay.TotalMinutes);
                ScheduleProbe(next);
                Publish();
                return;
            }

            lock (_gate)
            {
                if (_pause.NextAttemptUtc is null)
                    return;

                // The streak stays: a server that answers the model list but keeps failing on mail stops after two rounds.
                _pause = PauseRecord.None with { Streak = _pause.Streak };
                _configuration.Set(PauseKey, _pause.Format());
            }

            _logger.Information("Sorting server answers again: automatic sorting resumes");
            Publish();
        }
        finally
        {
            Volatile.Write(ref _probing, 0);
        }
    }

    private void ScheduleMonthTimer()
    {
        lock (_gate)
        {
            if (_lifetime.IsCancellationRequested)
                return;

            _monthTimer?.Dispose();
            var due = NextMonthStart() - Time.GetLocalNow();
            _monthTimer = Time.CreateTimer(static state =>
            {
                var service = (MailSortingService)state!;
                service.ScheduleMonthTimer();
                service.Publish();
            }, this, due < TimeSpan.Zero ? TimeSpan.Zero : due + TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// The count starts over only when the calendar moves forward to a later month. A clock set back, or a time zone
    /// change across the first of the month, keeps the stored count: crossing back and forth gives no fresh ceiling.
    /// </summary>
    private void RollMonthLocked()
    {
        var month = CurrentMonth();
        if (!IsLaterMonth(month, _countMonth))
            return;

        _countMonth = month;
        _count = 0;
    }

    private static bool IsLaterMonth(string month, string than) => string.CompareOrdinal(month, than) > 0;

    /// <summary>A ChatGPT plan is never used without a ceiling: "No limit" means the default ceiling there.</summary>
    private static int? EffectiveLimit(int? limit, AiProviderKind? kind)
        => limit is null && kind == AiProviderKind.ChatGpt ? MailSortingLimits.DefaultMonthlyLimit : limit;

    private string CurrentMonth() => Time.GetLocalNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private DateTimeOffset NextMonthStart()
    {
        var now = Time.GetLocalNow();
        var first = new DateTime(now.Year, now.Month, 1).AddMonths(1);
        return new DateTimeOffset(first, Time.LocalTimeZone.GetUtcOffset(first));
    }

    private static string FormatCount(string month, int count) => month + "|" + count.ToString(CultureInfo.InvariantCulture);

    private static (string Month, int Count) ParseCount(string? stored)
    {
        var parts = stored?.Split('|');
        return parts is [{ Length: 7 } month, var text] && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? (month, count)
            : (string.Empty, 0);
    }

    /// <summary>The agreement: to which provider (id, kind and address as they were shown, and for ChatGPT the sign-in), and when.</summary>
    private sealed record Agreement(Guid ProviderId, AiProviderKind Kind, string Endpoint, DateTimeOffset AgreedUtc, string? SignInId)
    {
        /// <summary>Another provider, kind, address or ChatGPT sign-in than the one agreed to asks again.</summary>
        public bool Matches(AiProvider provider, ChatGptAccountState chatGpt)
            => provider.Id == ProviderId && provider.Kind == Kind &&
               string.Equals(provider.Endpoint.Trim().TrimEnd('/'), Endpoint.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase) &&
               (Kind != AiProviderKind.ChatGpt || (SignInId is not null && SignInId == chatGpt.SignInId));

        public string Format()
            => string.Join('|', ProviderId.ToString("D"), ((int)Kind).ToString(CultureInfo.InvariantCulture), AgreedUtc.UtcTicks.ToString(CultureInfo.InvariantCulture), SignInId ?? string.Empty, Endpoint);

        public static Agreement? Parse(string? stored)
        {
            var parts = stored?.Split('|', 5);
            // Saved before the ChatGPT sign-in was recorded: kept for other providers, asked again for ChatGPT.
            if (parts is [var oldId, var oldKind, var oldTicks, var oldEndpoint])
                parts = [oldId, oldKind, oldTicks, string.Empty, oldEndpoint];
            return parts is [var id, var kind, var ticks, var signInId, var endpoint] &&
                   Guid.TryParse(id, out var providerId) &&
                   int.TryParse(kind, NumberStyles.None, CultureInfo.InvariantCulture, out var kindValue) && Enum.IsDefined((AiProviderKind)kindValue) &&
                   long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var utcTicks) && utcTicks > 0
                ? new Agreement(providerId, (AiProviderKind)kindValue, endpoint, new DateTimeOffset(utcTicks, TimeSpan.Zero), signInId.Length > 0 ? signInId : null)
                : null;
        }
    }

    /// <summary>The stored pause: its reason, when the server is checked again (null: waits for the user) and how many pauses in a row.</summary>
    private sealed record PauseRecord(MailSortingPauseReason Reason, DateTimeOffset? NextAttemptUtc, int Streak)
    {
        public static PauseRecord None { get; } = new(MailSortingPauseReason.None, null, 0);

        public string Format()
            => string.Join('|', Reason.ToString(), (NextAttemptUtc?.UtcTicks ?? 0).ToString(CultureInfo.InvariantCulture), Streak.ToString(CultureInfo.InvariantCulture));

        public static PauseRecord Parse(string? stored)
        {
            var parts = stored?.Split('|');
            return parts is [var reason, var ticks, var streak] &&
                   Enum.TryParse<MailSortingPauseReason>(reason, out var value) && Enum.IsDefined(value) && value != MailSortingPauseReason.MonthlyLimit &&
                   long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var next) &&
                   int.TryParse(streak, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                ? new PauseRecord(value, next > 0 ? new DateTimeOffset(next, TimeSpan.Zero) : null, count)
                : None;
        }
    }
}
