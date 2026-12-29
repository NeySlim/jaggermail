#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// The one owner of the automatic synchronization schedule: the intervals the timer loops use, which accounts a live
/// listener (IMAP IDLE, Exchange notifications) covers so their inbox ticks can be skipped, and the quota window of
/// Google Tasks and contacts. It logs every coverage decision once, on change, to the application log.
/// </summary>
public interface ISyncCoordinator : IAsyncDisposable
{
    /// <summary>Computes the initial coverage and subscribes to its inputs. Runs during runtime initialization after the database is ready.</summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// True when the timer tick must synchronize the account's mail: no live listener covers it and nothing blocks it.
    /// An account that needs attention is never synchronized by the timer until the user fixes it.
    /// </summary>
    bool ShouldRunTimerSync(Guid accountId);

    /// <summary>True while a live listener reports the account's new mail as it arrives.</summary>
    bool IsLive(Guid accountId);

    /// <summary>
    /// True when the timer tick must check the folders beside the Inbox of an account whose live listener watches the
    /// Inbox only (IMAP IDLE on a server without NOTIFY).
    /// </summary>
    bool ShouldCheckFolders(Guid accountId);

    /// <summary>The mail loop interval: the user's setting where it is configurable, the default elsewhere. Never shorter than one minute.</summary>
    TimeSpan MailSyncInterval { get; }

    /// <summary>The calendar, To Do and contacts loop interval: the user's setting where it is configurable, the default elsewhere. Never shorter than one minute.</summary>
    TimeSpan CalendarSyncInterval { get; }

    /// <summary>
    /// How often a quota-bound source may pull from its provider. Google Tasks shares one daily request quota across
    /// every Wino installation, and Google contacts keep the same schedule.
    /// </summary>
    TimeSpan QuotaWindow { get; }

    /// <summary>
    /// True when the account's mode reads from a provider with a quota shared by every installation: Google Tasks and
    /// Google contacts. Quota-bound sources synchronize automatically once per <see cref="QuotaWindow"/> and never at
    /// launch; every other remote source follows <see cref="CalendarSyncInterval"/>. A synchronization the user asks
    /// for is never gated.
    /// </summary>
    bool IsQuotaBound(MailAccount account, WinoApplicationMode mode);

    /// <summary>
    /// When the account's Google Tasks may pull again, or null when a pull is allowed now or its To Do is not
    /// quota-bound. The window runs from the later of the last successful pull and the last attempt in this session.
    /// </summary>
    Task<DateTimeOffset?> GetNextQuotaTaskPullUtcAsync(MailAccount account);

    /// <summary>
    /// The hard gate for every automatic Google Tasks pull. Returns false while the window is open; otherwise stamps the attempt
    /// (so a failing pull is not retried before the window closes) and returns true. Sources that are not quota-bound
    /// always pass.
    /// </summary>
    Task<bool> TryBeginQuotaTaskPullAsync(MailAccount account);
}
