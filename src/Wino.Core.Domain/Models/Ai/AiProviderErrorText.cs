#nullable enable
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>The text that tells the user what failed with an AI provider and what to do about it.</summary>
public static class AiProviderErrorText
{
    public static string Describe(AiProviderException exception) => exception.Detail switch
    {
        AiProviderErrorDetail.ChatGptSignedOut => Translator.AiProvider_Error_ChatGptSignedOut,
        AiProviderErrorDetail.ChatGptUsageLimit => Translator.AiProvider_Error_ChatGptUsageLimit,
        AiProviderErrorDetail.ChatGptPlanUnavailable => Translator.AiProvider_Error_ChatGptPlanUnavailable,
        AiProviderErrorDetail.ChatGptNoModel => Translator.AiProvider_Error_ChatGptNoModel,
        AiProviderErrorDetail.ChatGptConsentRequired => Translator.AiProvider_Error_ChatGptConsentRequired,
        AiProviderErrorDetail.ChatGptUnsupportedRequest => Translator.AiProvider_Error_ChatGptUnsupportedRequest,
        _ => DescribeError(exception),
    };

    private static string DescribeError(AiProviderException exception) => exception.Error switch
    {
        AiProviderError.Unreachable when exception.Detail == AiProviderErrorDetail.TimedOut => Translator.AiProvider_Error_TimedOut,
        AiProviderError.Unreachable when exception.Detail == AiProviderErrorDetail.Redirected => string.Format(Translator.AiProvider_Error_Redirected, exception.Endpoint ?? string.Empty),
        AiProviderError.Unreachable when exception.Kind == AiProviderKind.Claude => Translator.AiProvider_Error_UnreachableClaude,
        AiProviderError.Unreachable when exception.Kind == AiProviderKind.ChatGpt => Translator.AiProvider_Error_UnreachableChatGpt,
        AiProviderError.ModelNotFound when exception.Kind == AiProviderKind.ChatGpt && string.IsNullOrEmpty(exception.Model) => Translator.AiProvider_Error_ChatGptNoModel,
        AiProviderError.Unreachable => string.Format(Translator.AiProvider_Error_Unreachable, exception.Endpoint ?? string.Empty),
        AiProviderError.Unauthorized => Translator.AiProvider_Error_Unauthorized,
        AiProviderError.ModelNotFound => string.Format(Translator.AiProvider_Error_ModelNotFound, exception.Model ?? string.Empty),
        AiProviderError.RateLimited => Translator.AiProvider_Error_RateLimited,
        AiProviderError.OutOfCredit => Translator.AiProvider_Error_OutOfCredit,
        AiProviderError.Refused => Translator.AiProvider_Error_Refused,
        AiProviderError.TooLong when exception.Detail == AiProviderErrorDetail.ReasoningOnly => Translator.AiProvider_Error_ReasoningOnly,
        AiProviderError.TooLong when exception.Detail == AiProviderErrorDetail.DraftLimit => Translator.AiProvider_Error_DraftLimit,
        AiProviderError.TooLong => Translator.AiProvider_Error_TooLong,
        AiProviderError.InvalidResponse when exception.Detail == AiProviderErrorDetail.RewriteChangedLinks => Translator.AiProvider_Error_RewriteChangedLinks,
        AiProviderError.InvalidResponse when exception.Detail == AiProviderErrorDetail.RewriteIncomplete => Translator.AiProvider_Error_RewriteIncomplete,
        AiProviderError.InvalidResponse when exception.Detail == AiProviderErrorDetail.RewriteLanguageChanged => Translator.AiProvider_Error_RewriteLanguageChanged,
        AiProviderError.InvalidResponse when exception.Detail == AiProviderErrorDetail.TranslationFormat => Translator.AiProvider_Error_TranslationFormat,
        AiProviderError.InvalidResponse => Translator.AiProvider_Error_InvalidResponse,
        _ => Translator.AiProvider_Error_Failed
    };
}
