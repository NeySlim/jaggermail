using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Synchronization;

/// <summary>The IDLE loop state of one desktop IMAP account, with the reason for the last transition.</summary>
public sealed record ImapIdleStatus(ImapIdleState State, string? Reason, DateTimeOffset ChangedUtc)
{
    /// <summary>The connection also reports changes in the other enabled folders (NOTIFY), so nothing has to check them.</summary>
    public bool WatchesFolders { get; init; }

    public static ImapIdleStatus NeverStarted { get; } = new(ImapIdleState.Stopped, "not started", DateTimeOffset.MinValue);
}
