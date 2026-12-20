#nullable enable
using System;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>
/// What a new provider of a kind starts with, and what it needs before it can be used. A kind that
/// <see cref="RequiresSignIn"/> takes no key: <see cref="AiProvider.HasApiKey"/> then says that its account is signed in on
/// this device, may be used for requests and the user agreed to what is sent.
/// </summary>
public sealed record AiProviderDefaults(string Name, string Endpoint, string Model, bool RequiresApiKey, bool HasEditableEndpoint, bool RequiresSignIn = false)
{
    public static AiProviderDefaults For(AiProviderKind kind) => kind switch
    {
        AiProviderKind.OpenAiCompatible => new("Ollama", "http://localhost:11434/v1", string.Empty, false, true),
        AiProviderKind.Claude => new("Claude", "https://api.anthropic.com", "claude-opus-5-5", true, false),
        AiProviderKind.ChatGpt => new("ChatGPT", "https://api.openai.com/v1", string.Empty, false, false, true),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>
    /// Whether the address is an absolute http or https URL without user info or query: the address is stored and
    /// shown in clear, so a credential belongs in the key field only.
    /// </summary>
    public static bool IsValidEndpoint(string? endpoint)
        => Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) &&
           (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
           !string.IsNullOrEmpty(uri.Host) &&
           !HasCredentials(uri);

    /// <summary>Whether the address carries a user name, a password or a query, which may hold a key.</summary>
    public static bool HasCredentials(string? endpoint)
        => Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) && HasCredentials(uri);

    /// <summary>Whether a key stored for <paramref name="storedEndpoint"/> may go to <paramref name="endpoint"/>: same scheme, host and port.</summary>
    public static bool IsSameOrigin(string? storedEndpoint, string? endpoint)
        => Uri.TryCreate(storedEndpoint?.Trim(), UriKind.Absolute, out var stored) &&
           Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var current) &&
           Uri.Compare(stored, current, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    private static bool HasCredentials(Uri uri)
        => uri.UserInfo.Length > 0 || uri.Query.Length > 0;

    /// <summary>Whether the provider has everything a request needs: a model, a valid address and a key when its kind requires one.</summary>
    public static bool IsComplete(AiProvider provider)
    {
        var defaults = For(provider.Kind);
        return !string.IsNullOrWhiteSpace(provider.Model) &&
               IsValidEndpoint(defaults.HasEditableEndpoint ? provider.Endpoint : defaults.Endpoint) &&
               (!(defaults.RequiresApiKey || defaults.RequiresSignIn) || provider.HasApiKey);
    }
}
