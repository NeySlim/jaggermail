using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Models.Authorization;

namespace Wino.Platform.Linux.Authentication;

/// <summary>
/// The redirect side of the OAuth browser sign-in on Linux. <see cref="LinuxOAuthBrowserBroker"/> registers a wait before
/// it opens the browser; GApplication hands a <c>wino://auth-complete</c> address that reached the running instance to
/// <see cref="Deliver"/>. Only a callback on the <see cref="OAuthRedirect.CallbackPath"/> path completes the wait.
/// </summary>
public sealed class LinuxExternalAuthCallbacks
{
    private readonly Lock _gate = new();
    private TaskCompletionSource<Uri>? _pendingOAuth;

    /// <summary>True while an OAuth browser sign-in is waiting for its redirect.</summary>
    public bool IsWaiting
    {
        get { lock (_gate) return _pendingOAuth is { Task.IsCompleted: false }; }
    }

    /// <summary>
    /// Waits for the next OAuth callback. Throws <see cref="OAuthSignInException"/> with
    /// <see cref="OAuthSignInFailureKind.AnotherSignInInProgress"/> while another browser sign-in is waiting.
    /// </summary>
    public async Task<Uri> WaitForOAuthAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_pendingOAuth is { Task.IsCompleted: false })
                throw new OAuthSignInException(OAuthSignInFailureKind.AnotherSignInInProgress, "Another sign-in is in progress.");
            _pendingOAuth = completion;
        }

        try
        {
            using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pendingOAuth, completion)) _pendingOAuth = null;
            }
        }
    }

    /// <summary>Completes the waiting sign-in with <paramref name="uri"/>; false when it is not an OAuth callback or nothing waits.</summary>
    public bool Deliver(Uri? uri)
    {
        if (uri is null || !OAuthRedirect.IsOAuthCallback(uri)) return false;

        TaskCompletionSource<Uri>? pending;
        lock (_gate) pending = _pendingOAuth;
        return pending?.TrySetResult(uri) == true;
    }
}
