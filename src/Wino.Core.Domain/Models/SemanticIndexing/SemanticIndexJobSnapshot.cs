using System;

namespace Wino.Core.Domain.Models.SemanticIndexing;

public enum MailIntelligenceJobStatus
{
    Idle,
    Running,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>
/// One account's current classification run. A run sends the selection in batches, so the counts move while it runs.
/// Nothing of a run outlives the process.
/// </summary>
/// <param name="SelectedMessageCount">Messages the run will send.</param>
/// <param name="ProcessedMessageCount">Messages that got a classification so far.</param>
/// <param name="FailedMessageCount">Messages the classifier returned no result for.</param>
/// <param name="ErrorMessage">Why a failed run stopped, ready to show.</param>
public sealed record MailIntelligenceJobSnapshot(
    Guid LocalAccountId,
    MailIntelligenceJobStatus Status,
    int SelectedMessageCount,
    int ProcessedMessageCount,
    int FailedMessageCount,
    string? ErrorMessage = null)
{
    public static MailIntelligenceJobSnapshot Idle(Guid localAccountId) => new(
        localAccountId,
        MailIntelligenceJobStatus.Idle,
        0,
        0,
        0);

    public bool IsActive => Status == MailIntelligenceJobStatus.Running;
}

public enum MailMessageIntelligenceState
{
    NotProcessed,
    Queued,
    Processing,
    Processed,
    Failed,
    Unsupported,
}

/// <summary>What the device's own intelligence database knows about one account.</summary>
public sealed record MailIntelligenceAccountState(
    bool IsEnabled,
    int ProcessedMessageCount,
    int WaitingMessageCount,
    bool HasEligibleMessages,
    bool IsRunning)
{
    public bool IsUpToDate => WaitingMessageCount == 0 && !IsRunning;

    public bool HasIntelligenceData => ProcessedMessageCount > 0;

    public static MailIntelligenceAccountState Empty { get; } = new(false, 0, 0, false, false);
}
