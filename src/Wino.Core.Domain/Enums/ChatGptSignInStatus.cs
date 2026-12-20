namespace Wino.Core.Domain.Enums;

/// <summary>How a "Continue with ChatGPT" attempt ended.</summary>
public enum ChatGptSignInStatus
{
    SignedIn,

    /// <summary>The identity is verified but the ChatGPT plan may not be used: the user can enable it or choose another provider.</summary>
    SignedInWithoutPlanUsage,

    /// <summary>The user declined on OpenAI's page.</summary>
    Declined,

    Cancelled,

    /// <summary>The user did not come back from the browser in time.</summary>
    TimedOut,

    /// <summary>The system browser could not be opened.</summary>
    BrowserUnavailable,

    /// <summary>Another ChatGPT account signed in than the one this device is connected to; nothing was replaced.</summary>
    AccountMismatch,

    /// <summary>The answer was for another app registration, or did not identify the account correctly; nothing was kept.</summary>
    InvalidResponse,

    /// <summary>OpenAI could not be reached.</summary>
    Unreachable,

    /// <summary>OpenAI's answer was refused only on its times: the device clock is probably wrong.</summary>
    ClockOutOfSync,

    Failed,
}
