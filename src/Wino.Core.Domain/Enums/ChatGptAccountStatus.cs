namespace Wino.Core.Domain.Enums;

/// <summary>Where the ChatGPT account of this device stands.</summary>
public enum ChatGptAccountStatus
{
    SignedOut,

    /// <summary>Signed in with permission to use the ChatGPT plan in this app.</summary>
    SignedIn,

    /// <summary>Signed in, but the sign-in did not grant use of the ChatGPT plan: no request is sent with it.</summary>
    PlanUsageDisabled,

    /// <summary>The account is known but its sign-in was revoked or expired: the user must sign in again.</summary>
    NeedsSignIn,
}
