#nullable enable
using System;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.Synchronization;
using Wino.Mail.ViewModels.Collections;

namespace Wino.Mail.ViewModels.Data;

/// <summary>The wording of an account's synchronization state in the folder list and on the account page.</summary>
public static class MailSyncHealthText
{
    /// <summary>"Not synchronizing since 14:02", or empty while the account synchronizes.</summary>
    public static string Failure(MailSyncHealth health, TimeFormatPreference timeFormat)
        => health is { IsFailing: true, FailingSinceUtc: { } since }
            ? string.Format(Translator.MailSync_FailingSinceFormat, Moment(since, timeFormat))
            : string.Empty;

    public static string LastSynchronized(DateTimeOffset moment, TimeFormatPreference timeFormat)
        => string.Format(Translator.MailSync_LastSynchronizedFormat, Moment(moment, timeFormat));

    /// <summary>The time today, the date and time otherwise.</summary>
    private static string Moment(DateTimeOffset moment, TimeFormatPreference timeFormat)
        => moment.LocalDateTime.Date == DateTime.Today
            ? MailRowPresentation.FormatListDate(moment.UtcDateTime, timeFormat)
            : MailRowPresentation.FormatReaderDate(moment.UtcDateTime, timeFormat);
}
