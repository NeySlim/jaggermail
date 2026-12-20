#nullable enable
using System;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>
/// An error status of the ChatGPT API, or a failure event inside the stream (<see cref="StatusCode"/> null). Carries the
/// documented code, parameter and request id only, never a message, which may quote the request.
/// </summary>
public sealed class ChatGptApiException(int? statusCode, string? code, string? param, string? requestId)
    : Exception(statusCode is { } status ? $"ChatGPT answered {status} ({code})." : $"ChatGPT reported {code} in the stream.")
{
    public int? StatusCode { get; } = statusCode;
    public string? Code { get; } = ChatGptSafeText.Code(code);
    public string? Param { get; } = ChatGptSafeText.Code(param);
    public string? RequestId { get; } = ChatGptSafeText.Code(requestId);
}

/// <summary>This device has no usable ChatGPT sign-in: signed out, or its sign-in was revoked or expired.</summary>
public sealed class ChatGptSignedOutException() : Exception("This device is not signed in to ChatGPT.");

internal enum ChatGptAuthFailure
{
    /// <summary>No answer, a timeout or a server error: credentials are kept.</summary>
    Unreachable,

    /// <summary>The authorization server refused the request with an OAuth error code.</summary>
    Rejected,

    /// <summary>The answer was not what the documentation describes, or an ID token did not validate.</summary>
    Invalid,
}

internal sealed class ChatGptAuthException(ChatGptAuthFailure failure, string? code = null, Exception? inner = null)
    : Exception($"ChatGPT sign-in request failed: {failure} ({ChatGptSafeText.Code(code)}).", inner)
{
    public ChatGptAuthFailure Failure { get; } = failure;
    public string? Code { get; } = ChatGptSafeText.Code(code);
}

/// <summary>Server-supplied codes go into logs and messages only when they look like codes.</summary>
internal static class ChatGptSafeText
{
    public static string? Code(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        if (value.Length > 120)
            return "(unreadable)";

        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':' or '[' or ']'))
                return "(unreadable)";
        }

        return value;
    }
}
