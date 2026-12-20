#nullable enable
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>The endpoints discovery gave, each checked to be on the issuer's own origin.</summary>
internal sealed record ChatGptEndpoints(Uri Authorization, Uri Token, Uri Jwks, Uri? Revocation);

/// <summary>The account an ID token proves. <see cref="Email"/> is set only when the token marks it verified.</summary>
internal sealed record ChatGptIdentity(string Subject, string? Email, string? Name);

/// <summary>
/// The OpenAI authorization server: discovery, the token endpoint (code exchange and refresh), revocation and ID-token
/// validation against the published keys. Never follows a redirect, bounds every body and time, and never logs a token,
/// a code or a body.
/// </summary>
internal sealed class ChatGptOAuthClient(HttpClient http, ChatGptEnvironment environment)
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan KeysTimeout = TimeSpan.FromSeconds(10);
    // OpenAI's website sample allows 5 seconds. These tokens come straight from the token endpoint over TLS, so the time
    // claims add little; a PC clock a few seconds behind must not refuse every sign-in and sign out at each refresh.
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);
    private const int MaxBodyBytes = 1024 * 1024;
    private const int MaxIdTokenLength = 65_536;

    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private ChatGptEndpoints? _endpoints;
    private List<ChatGptJwk>? _keys;

    public async Task<ChatGptEndpoints> GetEndpointsAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _endpoints) is { } cached)
            return cached;

        await _cacheGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_endpoints is { } again)
                return again;

            using var request = new HttpRequestMessage(HttpMethod.Get, environment.DiscoveryUri);
            request.Headers.Accept.ParseAdd("application/json");
            var bytes = await SendAsync(request, RequestTimeout, cancellationToken).ConfigureAwait(false);
            var discovery = Deserialize(bytes, static b => JsonSerializer.Deserialize(b, ChatGptJsonContext.Default.ChatGptDiscovery));
            if (discovery.Issuer != environment.Issuer)
                throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "issuer_mismatch");

            var endpoints = new ChatGptEndpoints(
                OnIssuer(discovery.AuthorizationEndpoint) ?? throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "authorization_endpoint"),
                OnIssuer(discovery.TokenEndpoint) ?? throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "token_endpoint"),
                OnIssuer(discovery.JwksUri) ?? throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "jwks_uri"),
                OnIssuer(discovery.RevocationEndpoint));
            Volatile.Write(ref _endpoints, endpoints);
            return endpoints;
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    public Task<ChatGptTokenResponse> ExchangeCodeAsync(ChatGptEndpoints endpoints, string clientId, string code, string verifier, Uri redirectUri, CancellationToken cancellationToken)
        => PostTokenAsync(endpoints, [
            new("grant_type", "authorization_code"),
            new("client_id", clientId),
            new("code", code),
            new("code_verifier", verifier),
            new("redirect_uri", redirectUri.OriginalString),
            new("resource", ChatGptEnvironment.Resource),
        ], cancellationToken);

    /// <summary>Without <c>scope</c>, so the grant stays as it was.</summary>
    public Task<ChatGptTokenResponse> RefreshAsync(ChatGptEndpoints endpoints, string clientId, string refreshToken, CancellationToken cancellationToken)
        => PostTokenAsync(endpoints, [
            new("grant_type", "refresh_token"),
            new("client_id", clientId),
            new("refresh_token", refreshToken),
            new("resource", ChatGptEnvironment.Resource),
        ], cancellationToken);

    /// <summary>True on the documented empty 200, also for a token that was already invalid. Throws for a failure worth another try.</summary>
    public async Task<bool> RevokeAsync(ChatGptEndpoints endpoints, string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        if (endpoints.Revocation is not { } revocation)
            return false;

        using var request = new HttpRequestMessage(HttpMethod.Post, revocation)
        {
            Content = new FormUrlEncodedContent([
                new("token", refreshToken),
                new("token_type_hint", "refresh_token"),
                new("client_id", clientId),
            ]),
        };

        try
        {
            await SendAsync(request, RequestTimeout, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ChatGptAuthException exception) when (exception.Failure != ChatGptAuthFailure.Unreachable)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks the signature against OpenAI's published keys (RS256 only), the issuer, the audience (and <c>azp</c>), the
    /// expiry and issue time with 5 minutes of skew, and the nonce of the attempt when there is one.
    /// </summary>
    public async Task<ChatGptIdentity> ValidateIdTokenAsync(ChatGptEndpoints endpoints, string? idToken, string clientId, string? expectedNonce, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(idToken) || idToken.Length > MaxIdTokenLength)
            throw Invalid("id_token_missing");

        var parts = idToken.Split('.');
        if (parts.Length != 3)
            throw Invalid("id_token_format");

        var header = DecodeJson(parts[0], static b => JsonSerializer.Deserialize(b, ChatGptJsonContext.Default.ChatGptJwtHeader));
        if (header.Algorithm != "RS256" || string.IsNullOrEmpty(header.KeyId))
            throw Invalid("id_token_alg");

        var claims = DecodeJson(parts[1], static b => JsonSerializer.Deserialize(b, ChatGptJsonContext.Default.ChatGptIdTokenClaims));
        var signature = DecodeBase64Url(parts[2]);

        using (var key = await GetSigningKeyAsync(endpoints, header.KeyId, cancellationToken).ConfigureAwait(false))
        {
            var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            if (!key.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw Invalid("id_token_signature");
        }

        if (claims.Issuer != environment.Issuer)
            throw Invalid("id_token_issuer");

        var audiences = Audiences(claims.Audience);
        if (!audiences.Contains(clientId, StringComparer.Ordinal))
            throw Invalid("id_token_audience");
        var authorizedParty = ChatGptJson.String(claims.AuthorizedParty);
        if ((audiences.Count > 1 || claims.AuthorizedParty.ValueKind != JsonValueKind.Undefined) && authorizedParty != clientId)
            throw Invalid("id_token_azp");

        var now = DateTimeOffset.UtcNow;
        if (ChatGptJson.Number(claims.Expires) is not { } expires || DateTimeOffset.FromUnixTimeSeconds(expires) + ClockSkew <= now)
            throw Invalid("id_token_expired");
        if (ChatGptJson.Number(claims.IssuedAt) is not { } issuedAt || DateTimeOffset.FromUnixTimeSeconds(issuedAt) > now + ClockSkew)
            throw Invalid("id_token_iat");

        if (expectedNonce is not null && !FixedTimeEquals(ChatGptJson.String(claims.Nonce), expectedNonce))
            throw Invalid("id_token_nonce");

        if (string.IsNullOrEmpty(claims.Subject))
            throw Invalid("id_token_sub");
        if (claims.SessionId.ValueKind != JsonValueKind.Undefined && string.IsNullOrEmpty(ChatGptJson.String(claims.SessionId)))
            throw Invalid("id_token_sid");

        var email = ChatGptJson.String(claims.Email);
        var verified = claims.EmailVerified.ValueKind == JsonValueKind.True && !string.IsNullOrEmpty(email);
        return new ChatGptIdentity(claims.Subject, verified ? email : null, ChatGptJson.String(claims.Name) is { Length: > 0 } name ? name : null);
    }

    /// <summary>The ID token failed only on its expiry or issue time: the device clock is the likely cause.</summary>
    public static bool IsTimeClaimFailure(string? code) => code is "id_token_expired" or "id_token_iat";

    public static bool FixedTimeEquals(string? actual, string expected)
        => actual is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expected));

    private async Task<ChatGptTokenResponse> PostTokenAsync(ChatGptEndpoints endpoints, KeyValuePair<string, string>[] form, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoints.Token) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.ParseAdd("application/json");
        var bytes = await SendAsync(request, RequestTimeout, cancellationToken).ConfigureAwait(false);
        return Deserialize(bytes, static b => JsonSerializer.Deserialize(b, ChatGptJsonContext.Default.ChatGptTokenResponse));
    }

    private async Task<RSA> GetSigningKeyAsync(ChatGptEndpoints endpoints, string keyId, CancellationToken cancellationToken)
    {
        // An unknown kid means OpenAI rotated its keys: fetch the set again once.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var keys = Volatile.Read(ref _keys);
            if (keys is null || attempt == 1)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoints.Jwks);
                request.Headers.Accept.ParseAdd("application/json");
                var bytes = await SendAsync(request, KeysTimeout, cancellationToken).ConfigureAwait(false);
                keys = Deserialize(bytes, static b => JsonSerializer.Deserialize(b, ChatGptJsonContext.Default.ChatGptJwks)).Keys ?? [];
                Volatile.Write(ref _keys, keys);
            }

            var matches = keys.Where(k => k.KeyId == keyId).ToList();
            if (matches.Count > 1)
                throw Invalid("jwks_duplicate_kid");
            if (matches.Count == 1)
                return CreateKey(matches[0]);
        }

        throw Invalid("jwks_unknown_kid");
    }

    private static RSA CreateKey(ChatGptJwk key)
    {
        if (key.KeyType != "RSA" ||
            key.Use is { Length: > 0 } and not "sig" ||
            key.Algorithm is { Length: > 0 } and not "RS256" ||
            key.KeyOperations is { Count: > 0 } operations && !operations.Contains("verify") ||
            string.IsNullOrEmpty(key.Modulus) || string.IsNullOrEmpty(key.Exponent))
            throw Invalid("jwks_key");

        var modulus = DecodeBase64Url(key.Modulus);
        var significant = modulus.AsSpan().TrimStart((byte)0);
        if (significant.Length * 8 < 2048)
            throw Invalid("jwks_key_size");

        var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters { Modulus = significant.ToArray(), Exponent = DecodeBase64Url(key.Exponent) });
        return rsa;
    }

    private async Task<byte[]> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            await using var stream = await AiHttp.ReadBodyAsync(response, MaxBodyBytes, deadline.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, deadline.Token).ConfigureAwait(false);
            var bytes = buffer.ToArray();

            if (response.IsSuccessStatusCode)
                return bytes;
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new ChatGptAuthException(ChatGptAuthFailure.Unreachable, ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));

            string? code = null;
            try
            {
                code = JsonSerializer.Deserialize(bytes, ChatGptJsonContext.Default.ChatGptOAuthErrorBody) is { } body ? ChatGptJson.Code(body.Error) : null;
            }
            catch (JsonException)
            {
            }

            throw new ChatGptAuthException(ChatGptAuthFailure.Rejected, code ?? ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ChatGptAuthException(ChatGptAuthFailure.Unreachable, "timeout", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new ChatGptAuthException(ChatGptAuthFailure.Unreachable, "network", exception);
        }
        catch (IOException exception)
        {
            throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "body", exception);
        }
    }

    private Uri? OnIssuer(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query))
            return null;

        var issuer = new Uri(environment.Issuer);
        return Uri.Compare(uri, issuer, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0 ? uri : null;
    }

    private static List<string> Audiences(JsonElement audience) => audience.ValueKind switch
    {
        JsonValueKind.String => [audience.GetString() ?? string.Empty],
        JsonValueKind.Array => audience.EnumerateArray().Where(static x => x.ValueKind == JsonValueKind.String).Select(static x => x.GetString() ?? string.Empty).ToList(),
        _ => [],
    };

    private static T Deserialize<T>(byte[] bytes, Func<byte[], T?> read) where T : class
    {
        try
        {
            return read(bytes) ?? throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "empty");
        }
        catch (JsonException exception)
        {
            throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "json", exception);
        }
    }

    private static T DecodeJson<T>(string part, Func<byte[], T?> read) where T : class
        => Deserialize(DecodeBase64Url(part), read);

    private static byte[] DecodeBase64Url(string value)
    {
        try
        {
            return Base64Url.DecodeFromChars(value);
        }
        catch (FormatException exception)
        {
            throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "base64url", exception);
        }
    }

    private static ChatGptAuthException Invalid(string code) => new(ChatGptAuthFailure.Invalid, code);
}
