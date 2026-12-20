#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wino.Services.Intelligence.ChatGpt;

internal sealed class ChatGptDiscovery
{
    [JsonPropertyName("issuer")] public string? Issuer { get; set; }
    [JsonPropertyName("authorization_endpoint")] public string? AuthorizationEndpoint { get; set; }
    [JsonPropertyName("token_endpoint")] public string? TokenEndpoint { get; set; }
    [JsonPropertyName("jwks_uri")] public string? JwksUri { get; set; }
    [JsonPropertyName("revocation_endpoint")] public string? RevocationEndpoint { get; set; }
}

internal sealed class ChatGptJwks
{
    [JsonPropertyName("keys")] public List<ChatGptJwk>? Keys { get; set; }
}

internal sealed class ChatGptJwk
{
    [JsonPropertyName("kty")] public string? KeyType { get; set; }
    [JsonPropertyName("kid")] public string? KeyId { get; set; }
    [JsonPropertyName("use")] public string? Use { get; set; }
    [JsonPropertyName("alg")] public string? Algorithm { get; set; }
    [JsonPropertyName("n")] public string? Modulus { get; set; }
    [JsonPropertyName("e")] public string? Exponent { get; set; }
    [JsonPropertyName("key_ops")] public List<string>? KeyOperations { get; set; }
}

internal sealed class ChatGptJwtHeader
{
    [JsonPropertyName("alg")] public string? Algorithm { get; set; }
    [JsonPropertyName("kid")] public string? KeyId { get; set; }
}

internal sealed class ChatGptIdTokenClaims
{
    [JsonPropertyName("iss")] public string? Issuer { get; set; }
    [JsonPropertyName("sub")] public string? Subject { get; set; }
    [JsonPropertyName("aud")] public JsonElement Audience { get; set; }
    [JsonPropertyName("azp")] public JsonElement AuthorizedParty { get; set; }
    [JsonPropertyName("exp")] public JsonElement Expires { get; set; }
    [JsonPropertyName("iat")] public JsonElement IssuedAt { get; set; }
    [JsonPropertyName("nonce")] public JsonElement Nonce { get; set; }
    [JsonPropertyName("email")] public JsonElement Email { get; set; }
    [JsonPropertyName("email_verified")] public JsonElement EmailVerified { get; set; }
    [JsonPropertyName("name")] public JsonElement Name { get; set; }
    [JsonPropertyName("sid")] public JsonElement SessionId { get; set; }
}

internal sealed class ChatGptTokenResponse
{
    [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
    [JsonPropertyName("id_token")] public string? IdToken { get; set; }
    [JsonPropertyName("token_type")] public string? TokenType { get; set; }
    [JsonPropertyName("expires_in")] public JsonElement ExpiresIn { get; set; }
    [JsonPropertyName("scope")] public JsonElement Scope { get; set; }
    [JsonPropertyName("earliest_refresh_at")] public JsonElement EarliestRefreshAt { get; set; }
}

/// <summary>An OAuth error body: <c>{"error":"code"}</c>, or an object with a <c>code</c>.</summary>
internal sealed class ChatGptOAuthErrorBody
{
    [JsonPropertyName("error")] public JsonElement Error { get; set; }
}

/// <summary>
/// The ChatGPT account kept in the secure store, as one item so a refresh replaces tokens, expiry and scopes together.
/// After a sign-out it keeps the account and its issued client id without any token.
/// A class without a generated ToString: it holds tokens.
/// </summary>
internal sealed class ChatGptCredential
{
    [JsonPropertyName("issuer")] public string Issuer { get; set; } = string.Empty;
    [JsonPropertyName("client_id")] public string ClientId { get; set; } = string.Empty;
    [JsonPropertyName("ext_agent_host_id")] public string HostId { get; set; } = string.Empty;
    [JsonPropertyName("subject")] public string Subject { get; set; } = string.Empty;
    [JsonPropertyName("email")] public string? Email { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("id_token")] public string? IdToken { get; set; }
    [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
    [JsonPropertyName("token_type")] public string? TokenType { get; set; }
    [JsonPropertyName("expires_at")] public DateTimeOffset ExpiresAt { get; set; }
    [JsonPropertyName("earliest_refresh_at")] public DateTimeOffset? EarliestRefreshAt { get; set; }
    [JsonPropertyName("scopes")] public List<string> Scopes { get; set; } = [];
    [JsonPropertyName("saved_at")] public DateTimeOffset SavedAt { get; set; }

    /// <summary>Random, new at every sign-in; null once the tokens are gone. See <see cref="Core.Domain.Models.Ai.ChatGptAccountState.SignInId"/>.</summary>
    [JsonPropertyName("sign_in_id")] public string? SignInId { get; set; }

    /// <summary>The user signed out: the account and its client id are kept for the next sign-in, without tokens.</summary>
    [JsonPropertyName("signed_out")] public bool IsSignedOut { get; set; }

    public ChatGptCredential Copy()
    {
        var copy = (ChatGptCredential)MemberwiseClone();
        copy.Scopes = [.. Scopes];
        return copy;
    }

    public override string ToString() => "ChatGPT credential";
}

internal sealed record ChatGptResponsesRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("instructions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Instructions,
    [property: JsonPropertyName("input")] IReadOnlyList<ChatGptInputMessage> Input,
    [property: JsonPropertyName("store")] bool Store,
    [property: JsonPropertyName("stream")] bool Stream);

internal sealed record ChatGptInputMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

internal sealed class ChatGptStreamEvent
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("delta")] public string? Delta { get; set; }
    [JsonPropertyName("response")] public ChatGptResponseBody? Response { get; set; }
    [JsonPropertyName("code")] public JsonElement Code { get; set; }
    [JsonPropertyName("param")] public JsonElement Param { get; set; }
    [JsonPropertyName("error")] public JsonElement Error { get; set; }
}

internal sealed class ChatGptResponseBody
{
    [JsonPropertyName("status")] public string? Status { get; set; }
    [JsonPropertyName("error")] public JsonElement Error { get; set; }
    [JsonPropertyName("incomplete_details")] public ChatGptIncompleteDetails? IncompleteDetails { get; set; }
}

internal sealed class ChatGptIncompleteDetails
{
    [JsonPropertyName("reason")] public string? Reason { get; set; }
}

/// <summary>An API error body: <c>{"error":{"code":…,"param":…}}</c> or, before a stream opens, <c>{"detail":…}</c>.</summary>
internal sealed class ChatGptApiErrorBody
{
    [JsonPropertyName("error")] public JsonElement Error { get; set; }
}

internal sealed class ChatGptModelList
{
    [JsonPropertyName("models")] public List<ChatGptModelEntry>? Models { get; set; }
}

internal sealed class ChatGptModelEntry
{
    [JsonPropertyName("slug")] public string? Slug { get; set; }
    [JsonPropertyName("display_name")] public string? DisplayName { get; set; }
    [JsonPropertyName("visibility")] public string? Visibility { get; set; }
}

[JsonSerializable(typeof(ChatGptDiscovery))]
[JsonSerializable(typeof(ChatGptJwks))]
[JsonSerializable(typeof(ChatGptJwtHeader))]
[JsonSerializable(typeof(ChatGptIdTokenClaims))]
[JsonSerializable(typeof(ChatGptTokenResponse))]
[JsonSerializable(typeof(ChatGptOAuthErrorBody))]
[JsonSerializable(typeof(ChatGptCredential))]
[JsonSerializable(typeof(ChatGptResponsesRequest))]
[JsonSerializable(typeof(ChatGptStreamEvent))]
[JsonSerializable(typeof(ChatGptApiErrorBody))]
[JsonSerializable(typeof(ChatGptModelList))]
internal sealed partial class ChatGptJsonContext : JsonSerializerContext;

internal static class ChatGptJson
{
    /// <summary>A string value, or the <c>code</c> of an object value (error shapes differ between endpoints).</summary>
    public static string? Code(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Object when element.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String => code.GetString(),
        _ => null,
    };

    public static string? Param(JsonElement element)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty("param", out var param) && param.ValueKind == JsonValueKind.String ? param.GetString() : null;

    public static string? String(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    public static long? Number(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number when element.TryGetInt64(out var value) => value,
        JsonValueKind.Number when element.TryGetDouble(out var value) && double.IsFinite(value) => (long)value,
        JsonValueKind.String when long.TryParse(element.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) => value,
        _ => null,
    };
}
