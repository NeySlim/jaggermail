#nullable enable
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>
/// What the screens show about the ChatGPT account of this device. Holds no token. <see cref="AccountName"/> is the
/// verified email address, or the account's name when the email is not verified; it stays after a sign-out.
/// </summary>
/// <param name="IsWelcomePending">The first sign-in with plan usage happened and the "You're using your ChatGPT plan" notice was not acknowledged yet.</param>
/// <param name="IsRemoteRevocationUnconfirmed">The last sign-out deleted the tokens from this device but OpenAI did not confirm the end of the session.</param>
/// <param name="SignInId">
/// Opaque, new at every sign-in, null when not signed in. An agreement given for ChatGPT records it, so it never covers
/// another sign-in, another account included.
/// </param>
public sealed record ChatGptAccountState(ChatGptAccountStatus Status, string? AccountName, bool HasConsent, bool IsWelcomePending, bool IsRemoteRevocationUnconfirmed, string? SignInId)
{
    public static ChatGptAccountState SignedOut { get; } = new(ChatGptAccountStatus.SignedOut, null, false, false, false, null);

    /// <summary>Not signed in, but the account and this app's registration stay on this device for the next sign-in until the user forgets them.</summary>
    public bool HasSavedAccount => Status is ChatGptAccountStatus.SignedOut or ChatGptAccountStatus.NeedsSignIn && AccountName is not null;

    public bool IsSignedIn => Status is ChatGptAccountStatus.SignedIn or ChatGptAccountStatus.PlanUsageDisabled;

    public bool IsPlanUsageEnabled => Status == ChatGptAccountStatus.SignedIn;

    /// <summary>Signed in with plan usage, and the consent to what is sent must still be asked.</summary>
    public bool NeedsConsent => IsPlanUsageEnabled && !HasConsent;

    /// <summary>Requests may be sent: signed in, plan usage granted, and the user agreed to what is sent.</summary>
    public bool IsReady => IsPlanUsageEnabled && HasConsent;
}

public sealed record ChatGptSignInResult(ChatGptSignInStatus Status)
{
    public bool IsSignedIn => Status is ChatGptSignInStatus.SignedIn or ChatGptSignInStatus.SignedInWithoutPlanUsage;
}

/// <summary>The tokens are always gone from this device; <see cref="IsRemoteRevocationConfirmed"/> says whether OpenAI confirmed it.</summary>
public sealed record ChatGptSignOutResult(bool IsRemoteRevocationConfirmed);

/// <summary>A model to choose: <see cref="Id"/> is sent, <see cref="DisplayName"/> is shown.</summary>
public sealed record AiModelChoice(string Id, string DisplayName);
