using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Synchronization;

/// <summary>The change listener state of one desktop Exchange account, with the reason for the last transition.</summary>
public sealed record ExchangeNotificationStatus(ExchangeNotificationState State, string? Reason, DateTimeOffset ChangedUtc)
{
    public static ExchangeNotificationStatus NeverStarted { get; } = new(ExchangeNotificationState.Stopped, "not started", DateTimeOffset.MinValue);
}
