#nullable enable
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>Fixed addresses and texts of "ChatGPT with my subscription".</summary>
public static class ChatGptPlan
{
    /// <summary>ChatGPT settings, Usage: where the user manages the plan usage of each connected app ("Manage usage").</summary>
    public const string ManageUsageUrl = "https://chatgpt.com/settings/usage";

    /// <summary>The "Learn more" link OpenAI's guidelines give next to "Use your ChatGPT plan".</summary>
    public const string LearnMoreUrl = "https://help.openai.com";

    public static string Describe(ChatGptSignInStatus status) => status switch
    {
        ChatGptSignInStatus.SignedIn => Translator.ChatGpt_SignIn_SignedIn,
        ChatGptSignInStatus.SignedInWithoutPlanUsage => Translator.ChatGpt_SignIn_WithoutPlanUsage,
        ChatGptSignInStatus.Declined => Translator.ChatGpt_SignIn_Declined,
        ChatGptSignInStatus.Cancelled => Translator.ChatGpt_SignIn_Cancelled,
        ChatGptSignInStatus.TimedOut => Translator.ChatGpt_SignIn_TimedOut,
        ChatGptSignInStatus.BrowserUnavailable => Translator.ChatGpt_SignIn_BrowserUnavailable,
        ChatGptSignInStatus.AccountMismatch => Translator.ChatGpt_SignIn_AccountMismatch,
        ChatGptSignInStatus.InvalidResponse => Translator.ChatGpt_SignIn_InvalidResponse,
        ChatGptSignInStatus.Unreachable => Translator.ChatGpt_SignIn_Unreachable,
        ChatGptSignInStatus.ClockOutOfSync => Translator.ChatGpt_SignIn_ClockOutOfSync,
        _ => Translator.ChatGpt_SignIn_Failed,
    };
}
