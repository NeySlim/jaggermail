#nullable enable
using System;

namespace Wino.Core.Domain.Models.Synchronization;

/// <summary>How the mail passes of an account went since the app started, whoever asked for them.</summary>
public sealed record MailSyncHealth(DateTimeOffset? LastSuccessUtc = null, DateTimeOffset? FailingSinceUtc = null, int ConsecutiveFailures = 0, string? LastError = null)
{
    // One or two failures are a passing network problem that the next pass repairs.
    private const int FailureThreshold = 3;

    public static MailSyncHealth Unknown { get; } = new();

    public bool IsFailing => ConsecutiveFailures >= FailureThreshold;

    public MailSyncHealth Succeeded(DateTimeOffset now) => new(LastSuccessUtc: now);

    public MailSyncHealth Failed(DateTimeOffset now, string? error)
        => this with { FailingSinceUtc = FailingSinceUtc ?? now, ConsecutiveFailures = ConsecutiveFailures + 1, LastError = error };
}
