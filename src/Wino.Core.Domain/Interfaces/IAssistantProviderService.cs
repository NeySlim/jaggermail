#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// The written assistant's own provider choice (none by default, separate from the writing tools and from sorting) and
/// the user's agreement bound to that provider and its address. Nothing is sent to a provider until one is chosen, is
/// complete and is agreed to. Changes go out as <see cref="Messaging.UI.AssistantProviderStateChanged"/>.
/// </summary>
public interface IAssistantProviderService
{
    /// <summary>The current state, with the sentence the screens show. Never does I/O.</summary>
    AssistantProviderState State { get; }

    /// <summary>
    /// Chooses the provider for the assistant, or none. Any other choice than the current one, None included, withdraws
    /// the agreement: choosing a provider again always asks again.
    /// </summary>
    Task SelectProviderAsync(Guid? providerId, CancellationToken cancellationToken = default);

    /// <summary>The text to agree to for the chosen provider. Throws <see cref="InvalidOperationException"/> without a chosen provider.</summary>
    AssistantAgreementText GetAgreementText();

    /// <summary>Records the agreement to <paramref name="providerId"/>, which must be the chosen and complete provider.</summary>
    Task AgreeAsync(Guid providerId, CancellationToken cancellationToken = default);

    /// <summary>Withdraws the agreement: the assistant is off until the user agrees again.</summary>
    Task WithdrawAgreementAsync(CancellationToken cancellationToken = default);
}
