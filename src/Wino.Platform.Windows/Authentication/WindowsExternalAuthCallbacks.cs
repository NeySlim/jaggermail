#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Models.Authorization;

namespace Wino.Platform.Windows.Authentication;

/// <summary>
/// The redirect side of the OAuth browser sign-in on Windows. <see cref="WindowsOAuthBrowserBroker"/> registers a wait
/// before it opens the system browser; the <c>wino://auth-complete</c> protocol activation (redirected to the running
/// instance by single-instancing) hands the address to <see cref="Deliver"/>. One flow runs at a time, and only a
/// callback on the <see cref="OAuthRedirect.CallbackPath"/> path completes it.
/// </summary>
public sealed class WindowsExternalAuthCallbacks
{
    private readonly object _gate = new();
    private TaskCompletionSource<Uri>? _pendingOAuth;

    /// <summary>Completes the waiting sign-in with <paramref name="uri"/>; false when it is not an OAuth callback or nothing waits.</summary>
    public bool Deliver(Uri? uri)
    {
        if (uri is null || !OAuthRedirect.IsOAuthCallback(uri)) return false;

        TaskCompletionSource<Uri>? pending;
        lock (_gate) pending = _pendingOAuth;
        return pending?.TrySetResult(uri) == true;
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
}
