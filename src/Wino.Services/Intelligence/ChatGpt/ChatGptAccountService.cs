#nullable enable
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Translations;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>
/// "Sign in with ChatGPT" for this device: the authorization code flow with PKCE through the system browser and a
/// 127.0.0.1 redirect, the tokens in <see cref="ISecureItemStore"/> only, refresh before expiry with the rotated
/// refresh token saved in the same write, and sign-out with revocation. Has no UI type: the screens read
/// <see cref="State"/> and call the methods. Logs outcomes and error codes only, never a token, a code, an address with
/// a hint, or the account's email.
/// </summary>
public sealed class ChatGptAccountService : IChatGptAccountService, IDisposable
{
    // Stored setting names: never change them. None of them holds a token or the account's identity.
    private const string ConsentKey = "ChatGptConsent";
    private const string WelcomeShownKey = "ChatGptWelcomeShown";
    private const string WelcomePendingKey = "ChatGptWelcomePending";
    private const string RevocationUnconfirmedKey = "ChatGptRevocationUnconfirmed";

    private const string PlanScope = "chatgpt.tokens.use.direct";
    private const string OfflineScope = "offline_access";
    private const string RequestedScopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";

    // OpenAI says to refresh "near access-token expiry" without a number; five minutes leaves room for a slow network.
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan[] RevocationRetryDelays = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1.5)];

    private static readonly HashSet<string> UnusableRefreshCodes = new(StringComparer.Ordinal)
    {
        "invalid_grant", "invalid_refresh_token", "token_expired", "refresh_token_expired", "refresh_token_invalidated", "refresh_token_reused",
    };

    private readonly ILogger _logger = Log.ForContext<ChatGptAccountService>();
    private readonly ChatGptCredentialStore _store;
    private readonly IConfigurationService _configuration;
    private readonly IExternalLauncher _launcher;
    private readonly IMessenger _messenger;
    private readonly HttpClient _authHttp;
    private readonly ChatGptOAuthClient _oauth;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private readonly object _stateLock = new();
    private ChatGptCredential? _credential;
    private ChatGptAccountState _state;
    private CancellationTokenSource _session = new();
    private CancellationTokenSource? _pendingSignIn;
    private int _signOutGeneration;

    public ChatGptAccountService(ISecureItemStore secureItems, IConfigurationService configuration, IExternalLauncher launcher, IMessenger messenger)
        : this(secureItems, configuration, launcher, messenger, ChatGptEnvironment.Production)
    {
    }

    internal ChatGptAccountService(ISecureItemStore secureItems, IConfigurationService configuration, IExternalLauncher launcher, IMessenger messenger, ChatGptEnvironment environment)
    {
        Environment = environment;
        _store = new ChatGptCredentialStore(secureItems);
        _configuration = configuration;
        _launcher = launcher;
        _messenger = messenger;
        _authHttp = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _oauth = new ChatGptOAuthClient(_authHttp, environment);
        ApiHttp = AiHttp.CreateClient();

        try
        {
            _credential = _store.ReadCredential();

            // A sign-in saved before sign-in ids existed gets one now, so agreements can name it.
            if (_credential is { AccessToken.Length: > 0, SignInId: null } legacy)
            {
                legacy.SignInId = RandomToken(16);
                _store.WriteCredential(legacy);
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "The ChatGPT sign-in of this device could not be read");
        }

        _state = ComputeState();
    }

    public ChatGptAccountState State
    {
        get
        {
            lock (_stateLock)
                return _state;
        }
    }

    internal ChatGptEnvironment Environment { get; }

    /// <summary>The client for the ChatGPT API: no redirect, no total timeout, shared by every request of this account.</summary>
    internal HttpClient ApiHttp { get; }

    public async Task<ChatGptSignInResult> SignInAsync(CancellationToken cancellationToken = default)
    {
        using var attempt = new CancellationTokenSource();
        if (Interlocked.Exchange(ref _pendingSignIn, attempt) is { } previous)
            TryCancel(previous);
        using var timeout = new CancellationTokenSource(Environment.SignInTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, attempt.Token, timeout.Token);

        ChatGptSignInStatus status;
        try
        {
            status = await RunSignInAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            status = timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !attempt.IsCancellationRequested
                ? ChatGptSignInStatus.TimedOut
                : ChatGptSignInStatus.Cancelled;
        }
        catch (ChatGptAuthException exception)
        {
            status = exception.Failure == ChatGptAuthFailure.Unreachable ? ChatGptSignInStatus.Unreachable : ChatGptSignInStatus.Failed;
            _logger.Warning("ChatGPT sign-in failed: {Failure} {Code}", exception.Failure, exception.Code);
        }
        catch (Exception exception)
        {
            status = ChatGptSignInStatus.Failed;
            _logger.Error("ChatGPT sign-in failed: {Type}", exception.GetType().Name);
        }
        finally
        {
            Interlocked.CompareExchange(ref _pendingSignIn, null, attempt);
        }

        _logger.Information("ChatGPT sign-in ended: {Status}", status);
        return new ChatGptSignInResult(status);
    }

    public Task<ChatGptSignOutResult> SignOutAsync(CancellationToken cancellationToken = default) => EndAsync(forget: false, cancellationToken);

    public Task<ChatGptSignOutResult> ForgetAccountAsync(CancellationToken cancellationToken = default) => EndAsync(forget: true, cancellationToken);

    private async Task<ChatGptSignOutResult> EndAsync(bool forget, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _pendingSignIn) is { } pending)
            TryCancel(pending);
        TryCancel(Interlocked.Exchange(ref _session, new CancellationTokenSource()));

        var confirmed = true;
        await _tokenGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref _signOutGeneration);
            var credential = _credential;
            if (credential?.RefreshToken is { Length: > 0 } refreshToken)
            {
                confirmed = await RevokeAsync(credential.ClientId, refreshToken, cancellationToken).ConfigureAwait(false);
                if (confirmed)
                    _configuration.Remove(RevocationUnconfirmedKey);
                else
                    _configuration.Set(RevocationUnconfirmedKey, true);
            }

            // Removed before the tokens: a sign-out cut short never leaves a consent behind for the next sign-in.
            _configuration.Remove(ConsentKey);
            _configuration.Remove(WelcomePendingKey);

            // The tokens leave this device even when OpenAI did not confirm: the user is told and can disconnect in
            // ChatGPT settings. OpenAI asks to keep the account with its issued client id so the next sign-in reuses
            // the registration; forgetting deletes them too.
            var kept = forget || credential is null ? null : WithoutTokens(credential, signedOut: true);
            await Task.Run(() =>
            {
                if (kept is null)
                    _store.DeleteCredential();
                else
                    _store.WriteCredential(kept);
                if (forget)
                    _store.DeleteRegistration();
            }, CancellationToken.None).ConfigureAwait(false);
            _credential = kept;
        }
        finally
        {
            _tokenGate.Release();
        }

        _logger.Information(forget ? "ChatGPT account forgotten on this device; revocation confirmed: {Confirmed}" : "Signed out of ChatGPT on this device; revocation confirmed: {Confirmed}", confirmed);
        Publish();
        return new ChatGptSignOutResult(confirmed);
    }

    public async Task<IReadOnlyList<AiModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var models = await new ChatGptChatClient(this, string.Empty).ListModelsAsync(cancellationToken).ConfigureAwait(false);
            if (models.Count == 0)
                throw new AiProviderException(AiProviderError.ModelNotFound) { Kind = AiProviderKind.ChatGpt, Detail = AiProviderErrorDetail.ChatGptNoModel };

            return models;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not AiProviderException)
        {
            var failure = exception is OperationCanceledException
                ? new AiProviderFailure(AiProviderError.Unreachable, false, AiProviderErrorDetail.TimedOut)
                : ChatGptConnector.ClassifyFailure(exception);
            _logger.Warning("Listing the ChatGPT models failed: {Error} {Detail}", failure.Error, failure.Detail);
            throw new AiProviderException(failure.Error, ChatGptEnvironment.Resource, null, exception) { Kind = AiProviderKind.ChatGpt, Detail = failure.Detail };
        }
    }

    public Task SetConsentAsync(bool agreed, CancellationToken cancellationToken = default)
    {
        if (agreed)
            _configuration.Set(ConsentKey, true);
        else
            _configuration.Remove(ConsentKey);

        Publish();
        return Task.CompletedTask;
    }

    public Task AcknowledgeWelcomeAsync(CancellationToken cancellationToken = default)
    {
        _configuration.Remove(WelcomePendingKey);
        Publish();
        return Task.CompletedTask;
    }

    public Task DismissRevocationNoticeAsync(CancellationToken cancellationToken = default)
    {
        _configuration.Remove(RevocationUnconfirmedKey);
        Publish();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        TryCancel(_session);
        _authHttp.Dispose();
        ApiHttp.Dispose();
    }

    /// <summary>Throws <see cref="AiProviderException"/> unless a request may carry mail to OpenAI now; nothing is sent then.</summary>
    internal void EnsureReady(string model)
    {
        var state = State;
        if (state.IsReady)
            return;

        var detail = state.Status switch
        {
            ChatGptAccountStatus.SignedIn => AiProviderErrorDetail.ChatGptConsentRequired,
            ChatGptAccountStatus.PlanUsageDisabled => AiProviderErrorDetail.ChatGptPlanUnavailable,
            _ => AiProviderErrorDetail.ChatGptSignedOut,
        };
        var error = detail == AiProviderErrorDetail.ChatGptPlanUnavailable ? AiProviderError.Failed : AiProviderError.Unauthorized;
        throw new AiProviderException(error, ChatGptEnvironment.Resource, model) { Kind = AiProviderKind.ChatGpt, Detail = detail };
    }

    /// <summary>
    /// A valid access token, refreshed first when it is near expiry. Callers that arrive while a refresh runs wait for it
    /// and take its result. <paramref name="rejectedToken"/> is a token the API refused: it is refreshed unless another
    /// caller already replaced it.
    /// </summary>
    internal async Task<ChatGptAccess> GetAccessAsync(string? rejectedToken, CancellationToken cancellationToken)
    {
        var observed = _credential;
        if (rejectedToken is null && observed is { AccessToken: { Length: > 0 } token } && !NeedsRefresh(observed))
            return new ChatGptAccess(token, Volatile.Read(ref _session).Token);

        await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var credential = _credential;
            if (credential is not { AccessToken: { Length: > 0 } accessToken })
                throw new ChatGptSignedOutException();

            // Replaced while this caller waited (another caller's refresh, or a new sign-in): take that result, do not refresh again.
            var joined = !ReferenceEquals(credential, observed) && credential.ExpiresAt > DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
            var replaced = rejectedToken is not null && !ChatGptOAuthClient.FixedTimeEquals(accessToken, rejectedToken);
            if (joined || replaced || (rejectedToken is null && !NeedsRefresh(credential)))
                return new ChatGptAccess(accessToken, Volatile.Read(ref _session).Token);

            if (credential.RefreshToken is not { Length: > 0 })
            {
                if (rejectedToken is null && credential.ExpiresAt > DateTimeOffset.UtcNow)
                    return new ChatGptAccess(accessToken, Volatile.Read(ref _session).Token);

                await ForgetTokensAsync(keepRegistration: true).ConfigureAwait(false);
                throw new ChatGptSignedOutException();
            }

            // Not cancellable: once OpenAI has rotated the refresh token, losing its answer would leave only a reused token.
            var refreshed = await RefreshAsync(credential, CancellationToken.None).ConfigureAwait(false);
            return new ChatGptAccess(refreshed.AccessToken ?? string.Empty, Volatile.Read(ref _session).Token);
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private async Task<ChatGptSignInStatus> RunSignInAsync(CancellationToken cancellationToken)
    {
        var generation = Volatile.Read(ref _signOutGeneration);
        var endpoints = await _oauth.GetEndpointsAsync(cancellationToken).ConfigureAwait(false);
        var hostId = await Task.Run(_store.GetOrCreateHostId, cancellationToken).ConfigureAwait(false);
        var known = _credential?.Copy();
        var savedClientId = known is not null && ChatGptClientId.IsIssued(known.ClientId)
            ? known.ClientId
            : await Task.Run(_store.ReadRegistration, cancellationToken).ConfigureAwait(false);
        var isNewRegistration = savedClientId is null;
        var askPlanAgain = State.Status == ChatGptAccountStatus.PlanUsageDisabled;

        var state = RandomToken(32);
        var nonce = RandomToken(32);
        var verifier = RandomToken(64);
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        using var listener = ChatGptLoopbackListener.Start(Environment.PreferredLoopbackPort);
        var query = new List<KeyValuePair<string, string>>
        {
            new("response_type", "code"),
            new("client_id", savedClientId ?? ChatGptClientId.Dynamic),
            new("redirect_uri", listener.RedirectUri.OriginalString),
            new("scope", RequestedScopes),
            new("resource", ChatGptEnvironment.Resource),
            new("state", state),
            new("nonce", nonce),
            new("code_challenge", challenge),
            new("code_challenge_method", "S256"),
            new("ext_agent_host_id", hostId),
        };
        if (isNewRegistration)
            query.Add(new("agent_name_hint", ForkBranding.Mail));
        if (known?.Email is { Length: > 0 } email)
            query.Add(new("login_hint", email));
        if (askPlanAgain)
            query.Add(new("prompt", "consent"));

        var authorizationUri = new Uri(endpoints.Authorization.GetLeftPart(UriPartial.Path) + "?" +
                                       string.Join("&", query.Select(static p => p.Key + "=" + Uri.EscapeDataString(p.Value))));

        _logger.Information("ChatGPT sign-in started ({Registration})", isNewRegistration ? "new registration" : "known registration");
        var launch = await _launcher.LaunchUriAsync(authorizationUri, cancellationToken).ConfigureAwait(false);
        if (launch.Status == PlatformOperationStatus.Cancelled)
            return ChatGptSignInStatus.Cancelled;
        if (!launch.IsSuccess)
            return ChatGptSignInStatus.BrowserUnavailable;

        await using var callback = await listener.WaitForCallbackAsync(state, cancellationToken).ConfigureAwait(false);
        var status = await CompleteSignInAsync(callback, endpoints, hostId, known, savedClientId, nonce, verifier, listener.RedirectUri, generation, cancellationToken).ConfigureAwait(false);
        await callback.RespondAsync(status is ChatGptSignInStatus.SignedIn or ChatGptSignInStatus.SignedInWithoutPlanUsage).ConfigureAwait(false);
        return status;
    }

    private async Task<ChatGptSignInStatus> CompleteSignInAsync(
        ChatGptCallback callback, ChatGptEndpoints endpoints, string hostId, ChatGptCredential? known, string? savedClientId,
        string nonce, string verifier, Uri redirectUri, int generation, CancellationToken cancellationToken)
    {
        if (callback["error"] is { } error)
        {
            _logger.Information("ChatGPT sign-in answered with error {Code}", ChatGptSafeText.Code(error));
            return error == "access_denied" ? ChatGptSignInStatus.Declined : ChatGptSignInStatus.Failed;
        }

        if (callback["iss"] is { } issuer && issuer != Environment.Issuer)
            return Reject("iss");

        string clientId;
        var returnedClientId = callback["client_id"];
        if (savedClientId is null)
        {
            if (returnedClientId is null || !ChatGptClientId.IsIssued(returnedClientId))
                return Reject("client_id missing");

            clientId = returnedClientId;
            // Kept before the exchange: a code can fail after the registration succeeded, and the next attempt must reuse it.
            await Task.Run(() => _store.WriteRegistration(clientId), CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            if (returnedClientId is not null && returnedClientId != savedClientId)
                return Reject("client_id differs");

            clientId = savedClientId;
        }

        if (callback["code"] is not { Length: > 0 } code)
            return Reject("code missing");

        ChatGptTokenResponse tokens;
        try
        {
            tokens = await _oauth.ExchangeCodeAsync(endpoints, clientId, code, verifier, redirectUri, cancellationToken).ConfigureAwait(false);
        }
        catch (ChatGptAuthException exception) when (exception.Failure == ChatGptAuthFailure.Rejected)
        {
            _logger.Warning("The ChatGPT code exchange was refused: {Code}", exception.Code);
            if (exception.Code == "invalid_client" && known is null)
                await Task.Run(_store.DeleteRegistration, CancellationToken.None).ConfigureAwait(false);
            return ChatGptSignInStatus.Failed;
        }

        // From here OpenAI holds a live session for this device: any way out that does not keep it revokes it.
        var kept = false;
        try
        {
            var status = await KeepSignInAsync(tokens, endpoints, hostId, known, clientId, nonce, generation, cancellationToken).ConfigureAwait(false);
            kept = status is ChatGptSignInStatus.SignedIn or ChatGptSignInStatus.SignedInWithoutPlanUsage;
            return status;
        }
        finally
        {
            if (!kept)
                await DiscardSessionAsync(endpoints, clientId, tokens.RefreshToken).ConfigureAwait(false);
        }
    }

    private async Task<ChatGptSignInStatus> KeepSignInAsync(
        ChatGptTokenResponse tokens, ChatGptEndpoints endpoints, string hostId, ChatGptCredential? known, string clientId,
        string nonce, int generation, CancellationToken cancellationToken)
    {
        if (!TryReadTokens(tokens, requireIdToken: true, out var accessToken, out var expiresAt, out var scopes) ||
            (scopes.Contains(OfflineScope) && string.IsNullOrEmpty(tokens.RefreshToken)))
            return Reject("token response");

        ChatGptIdentity identity;
        try
        {
            identity = await _oauth.ValidateIdTokenAsync(endpoints, tokens.IdToken, clientId, nonce, cancellationToken).ConfigureAwait(false);
        }
        catch (ChatGptAuthException exception) when (exception.Failure == ChatGptAuthFailure.Invalid && ChatGptOAuthClient.IsTimeClaimFailure(exception.Code))
        {
            _logger.Warning("ChatGPT sign-in answer refused: {Reason}; the device clock looks wrong", exception.Code);
            return ChatGptSignInStatus.ClockOutOfSync;
        }
        catch (ChatGptAuthException exception) when (exception.Failure == ChatGptAuthFailure.Invalid)
        {
            return Reject(exception.Code ?? "id_token");
        }

        if (known is { Subject.Length: > 0 } && known.Subject != identity.Subject)
        {
            _logger.Warning("ChatGPT sign-in returned another account than the one connected on this device; nothing was replaced");
            return ChatGptSignInStatus.AccountMismatch;
        }

        var credential = new ChatGptCredential
        {
            Issuer = Environment.Issuer,
            ClientId = clientId,
            HostId = hostId,
            Subject = identity.Subject,
            Email = identity.Email,
            Name = identity.Name,
            IdToken = tokens.IdToken,
            AccessToken = accessToken,
            RefreshToken = string.IsNullOrEmpty(tokens.RefreshToken) ? null : tokens.RefreshToken,
            TokenType = "Bearer",
            ExpiresAt = expiresAt,
            EarliestRefreshAt = ReadEarliestRefresh(tokens),
            Scopes = scopes,
            SavedAt = DateTimeOffset.UtcNow,
            SignInId = RandomToken(16),
        };

        var planUsage = scopes.Contains(PlanScope);
        await _tokenGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // A disconnect or a closed page that won the race: the user no longer wants this sign-in on the device.
            if (cancellationToken.IsCancellationRequested || Volatile.Read(ref _signOutGeneration) != generation)
            {
                _logger.Information("A ChatGPT sign-in finished after it was cancelled; it was not kept");
                return ChatGptSignInStatus.Cancelled;
            }

            // Only a sign-in of the account already saved here (the check above) keeps the consent: one given for an
            // account that is gone or could not be read does not cover this one.
            if (known is not { Subject.Length: > 0 })
                _configuration.Remove(ConsentKey);
            await Task.Run(() =>
            {
                _store.WriteCredential(credential);
                _store.DeleteRegistration();
            }, CancellationToken.None).ConfigureAwait(false);
            _credential = credential;
            _configuration.Remove(RevocationUnconfirmedKey);
            if (planUsage && !_configuration.Get(WelcomeShownKey, false))
            {
                _configuration.Set(WelcomeShownKey, true);
                _configuration.Set(WelcomePendingKey, true);
            }
        }
        finally
        {
            _tokenGate.Release();
        }

        Publish();
        return planUsage ? ChatGptSignInStatus.SignedIn : ChatGptSignInStatus.SignedInWithoutPlanUsage;
    }

    private ChatGptSignInStatus Reject(string reason)
    {
        _logger.Warning("ChatGPT sign-in answer refused: {Reason}", reason);
        return ChatGptSignInStatus.InvalidResponse;
    }

    /// <summary>Best effort, one try: a sign-in that is not kept must not leave a session open at OpenAI for 30 days.</summary>
    private async Task DiscardSessionAsync(ChatGptEndpoints endpoints, string clientId, string? refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken))
            return;

        try
        {
            var revoked = await _oauth.RevokeAsync(endpoints, clientId, refreshToken, CancellationToken.None).ConfigureAwait(false);
            _logger.Information("A ChatGPT sign-in that was not kept was revoked: {Confirmed}", revoked);
        }
        catch (Exception exception)
        {
            _logger.Warning("A ChatGPT sign-in that was not kept could not be revoked ({Type})", exception.GetType().Name);
        }
    }

    private async Task<ChatGptCredential> RefreshAsync(ChatGptCredential credential, CancellationToken cancellationToken)
    {
        ChatGptEndpoints endpoints;
        ChatGptTokenResponse tokens;
        try
        {
            endpoints = await _oauth.GetEndpointsAsync(cancellationToken).ConfigureAwait(false);
            tokens = await _oauth.RefreshAsync(endpoints, credential.ClientId, credential.RefreshToken ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }
        catch (ChatGptAuthException exception) when (exception.Failure == ChatGptAuthFailure.Rejected &&
                                                     (UnusableRefreshCodes.Contains(exception.Code ?? string.Empty) || exception.Code == "invalid_client"))
        {
            _logger.Warning("ChatGPT refused the refresh: {Code}; this device must sign in again", exception.Code);
            await ForgetTokensAsync(keepRegistration: exception.Code != "invalid_client").ConfigureAwait(false);
            throw new ChatGptSignedOutException();
        }
        catch (ChatGptAuthException exception)
        {
            // A network or server failure keeps the sign-in: it does not confirm a disconnection.
            _logger.Warning("ChatGPT refresh failed: {Failure} {Code}", exception.Failure, exception.Code);
            throw;
        }

        // OpenAI has spent the old refresh token once it answered: the rotated one is kept before anything else can fail.
        var rotatedRefreshToken = string.IsNullOrEmpty(tokens.RefreshToken) ? credential.RefreshToken : tokens.RefreshToken;
        if (!TryReadTokens(tokens, requireIdToken: false, out var accessToken, out var expiresAt, out var scopes))
        {
            _logger.Warning("ChatGPT refresh answer refused: token response");
            if (!string.IsNullOrEmpty(tokens.RefreshToken))
            {
                var pending = credential.Copy();
                pending.RefreshToken = rotatedRefreshToken;
                pending.ExpiresAt = DateTimeOffset.UtcNow;
                pending.SavedAt = DateTimeOffset.UtcNow;
                await KeepCredentialAsync(pending).ConfigureAwait(false);
            }

            throw new ChatGptAuthException(ChatGptAuthFailure.Invalid, "token_response");
        }

        var refreshed = credential.Copy();
        refreshed.AccessToken = accessToken;
        refreshed.RefreshToken = rotatedRefreshToken;
        refreshed.ExpiresAt = expiresAt;
        refreshed.EarliestRefreshAt = ReadEarliestRefresh(tokens);
        refreshed.Scopes = tokens.Scope.ValueKind == JsonValueKind.String ? scopes : credential.Scopes;
        refreshed.SavedAt = DateTimeOffset.UtcNow;
        await KeepCredentialAsync(refreshed).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(tokens.IdToken))
        {
            ChatGptIdentity? identity = null;
            try
            {
                identity = await _oauth.ValidateIdTokenAsync(endpoints, tokens.IdToken, credential.ClientId, null, cancellationToken).ConfigureAwait(false);
            }
            catch (ChatGptAuthException exception) when (exception.Failure == ChatGptAuthFailure.Invalid && !ChatGptOAuthClient.IsTimeClaimFailure(exception.Code))
            {
                _logger.Warning("The ID token of a ChatGPT refresh did not validate ({Code}); this device must sign in again", exception.Code);
                await ForgetTokensAsync(keepRegistration: true).ConfigureAwait(false);
                throw new ChatGptSignedOutException();
            }
            catch (ChatGptAuthException exception)
            {
                // Keys unreachable, or a clock that is off: the new tokens stay, the previous identity stays, and the next refresh checks again.
                _logger.Warning("The ID token of a ChatGPT refresh could not be checked now: {Failure} {Code}", exception.Failure, exception.Code);
            }

            if (identity is not null)
            {
                if (identity.Subject != credential.Subject)
                {
                    _logger.Warning("A ChatGPT refresh returned another account; this device must sign in again");
                    await ForgetTokensAsync(keepRegistration: true).ConfigureAwait(false);
                    throw new ChatGptSignedOutException();
                }

                var withIdentity = refreshed.Copy();
                withIdentity.IdToken = tokens.IdToken;
                withIdentity.Email = identity.Email ?? withIdentity.Email;
                withIdentity.Name = identity.Name ?? withIdentity.Name;
                await KeepCredentialAsync(withIdentity).ConfigureAwait(false);
                refreshed = withIdentity;
            }
        }

        _logger.Information("ChatGPT access refreshed");
        Publish();
        return refreshed;
    }

    /// <summary>
    /// Makes <paramref name="credential"/> the one in use, then saves it. A failed save (a locked keyring, a disk error)
    /// keeps it in memory: a rotated refresh token lost here could never be used again.
    /// </summary>
    private async Task KeepCredentialAsync(ChatGptCredential credential)
    {
        _credential = credential;
        try
        {
            await Task.Run(() => _store.WriteCredential(credential), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.Error("The refreshed ChatGPT sign-in could not be saved on this device; it is kept for this session ({Type})", exception.GetType().Name);
        }
    }

    /// <summary>Clears the tokens after a confirmed disconnection. The account and its registration stay for the next sign-in unless the registration itself is gone.</summary>
    private async Task ForgetTokensAsync(bool keepRegistration)
    {
        var credential = _credential;
        if (credential is null)
            return;

        if (keepRegistration)
        {
            var kept = WithoutTokens(credential, signedOut: false);
            await Task.Run(() => _store.WriteCredential(kept), CancellationToken.None).ConfigureAwait(false);
            _credential = kept;
        }
        else
        {
            await Task.Run(() =>
            {
                _store.DeleteCredential();
                _store.DeleteRegistration();
            }, CancellationToken.None).ConfigureAwait(false);
            _credential = null;
        }

        Publish();
    }

    /// <summary>The account and its issued client id, which OpenAI asks to keep for the next sign-in, without anything of the session.</summary>
    private static ChatGptCredential WithoutTokens(ChatGptCredential credential, bool signedOut)
    {
        var kept = credential.Copy();
        kept.AccessToken = null;
        kept.RefreshToken = null;
        kept.IdToken = null;
        kept.SignInId = null;
        kept.IsSignedOut = signedOut;
        if (signedOut)
            kept.Scopes = [];
        return kept;
    }

    private async Task<bool> RevokeAsync(string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var endpoints = await _oauth.GetEndpointsAsync(cancellationToken).ConfigureAwait(false);
                return await _oauth.RevokeAsync(endpoints, clientId, refreshToken, cancellationToken).ConfigureAwait(false);
            }
            catch (ChatGptAuthException exception) when (exception.Failure == ChatGptAuthFailure.Unreachable && attempt < RevocationRetryDelays.Length)
            {
                try
                {
                    await Task.Delay(RevocationRetryDelays[attempt], cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
            catch (Exception exception) when (exception is ChatGptAuthException or OperationCanceledException)
            {
                _logger.Warning("ChatGPT revocation was not confirmed ({Type})", exception.GetType().Name);
                return false;
            }
        }
    }

    private static bool TryReadTokens(ChatGptTokenResponse tokens, bool requireIdToken, out string accessToken, out DateTimeOffset expiresAt, out List<string> scopes)
    {
        accessToken = tokens.AccessToken ?? string.Empty;
        expiresAt = default;
        scopes = tokens.Scope.ValueKind == JsonValueKind.String
            ? (tokens.Scope.GetString() ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList()
            : [];

        if (accessToken.Length == 0 ||
            !string.Equals(tokens.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            ChatGptJson.Number(tokens.ExpiresIn) is not { } seconds || seconds <= 0 ||
            (requireIdToken && (string.IsNullOrEmpty(tokens.IdToken) || tokens.Scope.ValueKind != JsonValueKind.String)))
            return false;

        expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(seconds, 366L * 24 * 3600));
        return true;
    }

    /// <summary>
    /// OpenAI lists <c>earliest_refresh_at</c> without saying what it means. Read as the time before which a refresh is
    /// not expected, it only delays the early refresh; a token about to expire is always refreshed.
    /// </summary>
    private static DateTimeOffset? ReadEarliestRefresh(ChatGptTokenResponse tokens)
    {
        if (ChatGptJson.Number(tokens.EarliestRefreshAt) is { } number && number > 0)
            return number > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(number) : DateTimeOffset.FromUnixTimeSeconds(number);

        return ChatGptJson.String(tokens.EarliestRefreshAt) is { } text &&
               DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var value)
            ? value
            : null;
    }

    private static bool NeedsRefresh(ChatGptCredential credential)
    {
        var now = DateTimeOffset.UtcNow;
        if (now >= credential.ExpiresAt - TimeSpan.FromSeconds(30))
            return true;

        return now >= credential.ExpiresAt - RefreshMargin && (credential.EarliestRefreshAt is not { } earliest || now >= earliest);
    }

    private ChatGptAccountState ComputeState()
    {
        var credential = _credential;
        var status = credential switch
        {
            null or { IsSignedOut: true } => ChatGptAccountStatus.SignedOut,
            { AccessToken: not { Length: > 0 } } => ChatGptAccountStatus.NeedsSignIn,
            { RefreshToken: not { Length: > 0 } } when credential.ExpiresAt <= DateTimeOffset.UtcNow => ChatGptAccountStatus.NeedsSignIn,
            _ when credential.Scopes.Contains(PlanScope) => ChatGptAccountStatus.SignedIn,
            _ => ChatGptAccountStatus.PlanUsageDisabled,
        };

        return new ChatGptAccountState(
            status,
            credential is null ? null : credential.Email ?? credential.Name,
            status != ChatGptAccountStatus.SignedOut && _configuration.Get(ConsentKey, false),
            status == ChatGptAccountStatus.SignedIn && _configuration.Get(WelcomePendingKey, false),
            _configuration.Get(RevocationUnconfirmedKey, false),
            status is ChatGptAccountStatus.SignedIn or ChatGptAccountStatus.PlanUsageDisabled ? credential?.SignInId : null);
    }

    private void Publish()
    {
        ChatGptAccountState state;
        lock (_stateLock)
        {
            state = ComputeState();
            if (state == _state)
                return;

            _state = state;
        }

        _messenger.Send(new ChatGptAccountChanged(state));
    }

    private static string RandomToken(int bytes) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));

    private static void TryCancel(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

/// <summary>An access token and the session it belongs to; the session ends when the user signs out.</summary>
internal readonly record struct ChatGptAccess(string Token, CancellationToken Session)
{
    public override string ToString() => "ChatGPT access";
}
