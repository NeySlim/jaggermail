#nullable enable
using System;
using System.Collections.Generic;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Intelligence;

/// <summary>Where automatic sorting (smart labels, priority, daily briefing) stands.</summary>
public enum MailSortingStatus
{
    /// <summary>No provider is chosen for sorting (the default). Nothing is sent.</summary>
    Off,

    /// <summary>The provider chosen for sorting was removed. Nothing is sent and nothing else is used instead.</summary>
    ProviderMissing,

    /// <summary>The provider chosen for sorting lacks a model, an address, a key or, for ChatGPT, a ready account.</summary>
    ProviderIncomplete,

    /// <summary>The provider is complete, but the user has not agreed to automatic sorting with this provider.</summary>
    AgreementRequired,

    /// <summary>New mail is sorted automatically.</summary>
    Active,

    /// <summary>Sorting is set up, but automatic sorting waits: <see cref="MailSortingState.PauseReason"/> says why.</summary>
    Paused,
}

/// <summary>Why automatic sorting waits. Stored by name: never rename a value.</summary>
public enum MailSortingPauseReason
{
    None,

    /// <summary>This month's ceiling is reached. Resumes on the first day of next month, or when the user raises it.</summary>
    MonthlyLimit,

    /// <summary>The usage limit of the user's ChatGPT plan is reached. Resumes when the user resumes.</summary>
    UsageLimit,

    /// <summary>The service asked to slow down (429). Resumes by itself once the service answers again.</summary>
    RateLimited,

    /// <summary>The account at the service has no credit left. Resumes when the user resumes.</summary>
    OutOfCredit,

    /// <summary>The service refused the key. Resumes when the user resumes (after changing the key).</summary>
    KeyRefused,

    /// <summary>The ChatGPT account of this device is signed out. Resumes when the user signs in and resumes.</summary>
    SignedOut,

    /// <summary>Using the ChatGPT plan in this app is not available for this account right now.</summary>
    PlanUnavailable,

    /// <summary>The service does not know the chosen model.</summary>
    ModelNotFound,

    /// <summary>The server could not be reached. Resumes by itself once it answers again.</summary>
    Unreachable,

    /// <summary>The server answered with errors. Resumes by itself once it answers again, at most twice in a row.</summary>
    ServerFailing,

    /// <summary>The model's answers could not be read several times in a row. Resumes when the user resumes.</summary>
    UnreadableAnswers,
}

/// <summary>
/// Everything the settings show about automatic sorting. Holds no key and no mail content.
/// <paramref name="StatusText"/> is the plain-language line for the current status and pause reason, in the app's
/// language; <paramref name="NextAttemptUtc"/> is when sorting checks the server again by itself (null when it waits for
/// the user or for next month); <paramref name="WaitingSinceUtc"/> is the arrival time of the oldest new mail that
/// waits to be sorted (sorted when automatic sorting resumes, as long as it is still recent).
/// </summary>
public sealed record MailSortingState(
    MailSortingStatus Status,
    Guid? ProviderId,
    string ProviderName,
    string ProviderAddress,
    AiProviderKind? ProviderKind,
    DateTimeOffset? AgreedUtc,
    int? MonthlyLimit,
    int SentThisMonth,
    MailSortingPauseReason PauseReason,
    DateTimeOffset? NextAttemptUtc,
    DateTimeOffset? WaitingSinceUtc,
    string StatusText)
{
    /// <summary>Labels, priority and briefing can be produced: a complete provider is chosen and agreed to.</summary>
    public bool IsClassificationAvailable => Status is MailSortingStatus.Active or MailSortingStatus.Paused;

    /// <summary>New mail is being sent for sorting right now.</summary>
    public bool IsAutomaticSortingRunning => Status == MailSortingStatus.Active;

    public bool IsPaused => Status == MailSortingStatus.Paused;

    /// <summary>A Resume button helps: the pause waits for the user (not for next month).</summary>
    public bool CanResume => IsPaused && PauseReason != MailSortingPauseReason.MonthlyLimit;

    /// <summary>The pause ends on its own: next month, or when the server answers again.</summary>
    public bool ResumesByItself => IsPaused && (PauseReason == MailSortingPauseReason.MonthlyLimit || NextAttemptUtc is not null);

    public bool HasNoLimit => MonthlyLimit is null;

    /// <summary>Messages that may still be sent this month; null without a ceiling.</summary>
    public int? RemainingThisMonth => MonthlyLimit is { } limit ? Math.Max(0, limit - SentThisMonth) : null;

    public bool NeedsAgreement => Status == MailSortingStatus.AgreementRequired;
}

/// <summary>The agreement the user reads before automatic sorting starts with a provider.</summary>
/// <param name="Text">The whole text, in the app's language: accounts and folders concerned, who receives each new mail, that it happens in the background without a click, and how to stop.</param>
/// <param name="CoveredAccounts">One line per account that sorts new mail now ("address: Inbox, Invoices"); empty when none does yet.</param>
public sealed record MailSortingAgreementText(
    Guid ProviderId,
    string ProviderName,
    string ProviderAddress,
    string Title,
    string Text,
    IReadOnlyList<string> CoveredAccounts,
    string AgreeButtonText);

/// <summary>
/// What sorting the given older messages would send, known before anything is sent.
/// <paramref name="MessageCount"/> is the number of messages that would be sent (at most: a message whose body cannot be
/// read is skipped); <paramref name="AlreadySorted"/> were sorted before and are not sent again.
/// </summary>
public sealed record MailSortingEstimate(int MessageCount, int AlreadySorted, int? RemainingThisMonth)
{
    /// <summary>The run would stop at the monthly ceiling before sending everything.</summary>
    public bool ExceedsMonthlyLimit => RemainingThisMonth is { } remaining && MessageCount > remaining;
}

/// <summary>The monthly ceiling: messages sent for sorting during a calendar month (local time).</summary>
public static class MailSortingLimits
{
    /// <summary>
    /// About 30 new messages a day, a busy personal mailbox. Every time a message is sent counts: a retry counts again,
    /// and a message that also gets a briefing entry counts twice (the briefing request carries it again). With a
    /// ChatGPT plan, "No limit" means this default.
    /// </summary>
    public const int DefaultMonthlyLimit = 1_000;

    public const int MinimumMonthlyLimit = 1;

    public const int MaximumMonthlyLimit = 1_000_000;

    /// <summary>The choices the settings offer, besides "No limit" (null) and the current value.</summary>
    public static IReadOnlyList<int> Choices { get; } = (int[])[100, 250, 500, 1_000, 2_500, 5_000, 10_000];

    /// <summary>Mail that arrived longer ago than this is never sorted automatically, only when the user asks.</summary>
    public static TimeSpan NewMailWindow { get; } = TimeSpan.FromDays(14);
}
