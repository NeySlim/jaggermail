using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Synchronization;

/// <summary>The IDLE loop state of one desktop IMAP account, with the reason for the last transition.</summary>
public sealed record ImapIdleStatus(ImapIdleState State, string? Reason, DateTimeOffset ChangedUtc)
{
    public static ImapIdleStatus NeverStarted { get; } = new(ImapIdleState.Stopped, "not started", DateTimeOffset.MinValue);
}
