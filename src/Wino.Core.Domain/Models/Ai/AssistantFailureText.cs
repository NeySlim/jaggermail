#nullable enable
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>The sentence that tells the user why an assistant request did nothing, and what to do about it.</summary>
public static class AssistantFailureText
{
    public static string Describe(AssistantRequestException exception) => exception.Failure switch
    {
        AssistantFailure.Provider when exception.Provider is { } provider => AiProviderErrorText.Describe(provider),
        AssistantFailure.AnswerUnreadable => string.Format(Translator.Assistant_Error_AnswerUnreadableFormat, exception.ProviderName),
        AssistantFailure.RequestTooLong => Translator.Assistant_Error_RequestTooLong,
        AssistantFailure.NotConfigured => Translator.Assistant_Error_NotConfigured,
        _ => Translator.AiProvider_Error_Failed,
    };
}
