#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// The ChatGPT account of this device ("Sign in with ChatGPT"): one account, its tokens in <see cref="ISecureItemStore"/>
/// only. Every change of <see cref="State"/> sends <see cref="Messaging.UI.ChatGptAccountChanged"/>.
/// </summary>
public interface IChatGptAccountService
{
    /// <summary>Never does I/O.</summary>
    ChatGptAccountState State { get; }

    /// <summary>
    /// Opens the system browser on OpenAI's sign-in page and waits for its answer on 127.0.0.1, at most 10 minutes. A
    /// second call cancels the attempt in progress. When the account signed in without plan usage, a new call asks
    /// OpenAI for that permission again.
    /// </summary>
    Task<ChatGptSignInResult> SignInAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the requests in progress, ends the session at OpenAI when it can, and deletes the tokens and the consent from
    /// this device. The account and this app's registration stay, as OpenAI asks, so the next sign-in reuses them.
    /// </summary>
    Task<ChatGptSignOutResult> SignOutAsync(CancellationToken cancellationToken = default);

    /// <summary>Signs out, then deletes the account and this app's registration too: nothing of the account stays on this device.</summary>
    Task<ChatGptSignOutResult> ForgetAccountAsync(CancellationToken cancellationToken = default);

    /// <summary>The account's models, in OpenAI's order. Throws <see cref="Exceptions.AiProviderException"/>.</summary>
    Task<IReadOnlyList<AiModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>Records whether the user agreed to what is sent to OpenAI. Nothing is sent before they did; another account asks again.</summary>
    Task SetConsentAsync(bool agreed, CancellationToken cancellationToken = default);

    /// <summary>The user closed the "You're using your ChatGPT plan" notice; it is not shown again on this device.</summary>
    Task AcknowledgeWelcomeAsync(CancellationToken cancellationToken = default);

    /// <summary>The screens showed that remote revocation was not confirmed.</summary>
    Task DismissRevocationNoticeAsync(CancellationToken cancellationToken = default);
}
