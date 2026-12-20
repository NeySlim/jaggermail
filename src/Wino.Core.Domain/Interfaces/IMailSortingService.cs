#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// Automatic sorting's own settings: the provider chosen for sorting (none by default, separate from the writing tools),
/// the user's agreement bound to that provider, the monthly ceiling with this month's count, and the pause state.
/// Changes go out as <see cref="Messaging.UI.MailSortingStateChanged"/>.
/// </summary>
public interface IMailSortingService
{
    /// <summary>The current state. Never does I/O.</summary>
    MailSortingState State { get; }

    /// <summary>
    /// Chooses the provider for sorting, or none. Choosing another provider than the agreed one asks for the agreement
    /// again; choosing none stops sorting at once.
    /// </summary>
    Task SelectProviderAsync(Guid? providerId, CancellationToken cancellationToken = default);

    /// <summary>The text to agree to for the chosen provider. Throws <see cref="InvalidOperationException"/> without a chosen provider.</summary>
    Task<MailSortingAgreementText> GetAgreementTextAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the user's agreement to <paramref name="providerId"/>, which must be the chosen provider. For a ChatGPT
    /// provider this is also the express consent to background use; signing out of ChatGPT withdraws it.
    /// </summary>
    Task AgreeAsync(Guid providerId, CancellationToken cancellationToken = default);

    /// <summary>Withdraws the agreement: sorting stops until the user agrees again.</summary>
    Task WithdrawAgreementAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the monthly ceiling (<see cref="MailSortingLimits.MinimumMonthlyLimit"/> to
    /// <see cref="MailSortingLimits.MaximumMonthlyLimit"/>), or null for no limit.
    /// </summary>
    Task SetMonthlyLimitAsync(int? limit, CancellationToken cancellationToken = default);

    /// <summary>Ends a pause that waits for the user (<see cref="MailSortingState.CanResume"/>); does nothing otherwise.</summary>
    Task ResumeAsync(CancellationToken cancellationToken = default);
}
