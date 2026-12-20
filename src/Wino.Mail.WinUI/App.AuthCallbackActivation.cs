using System;
using Microsoft.Extensions.DependencyInjection;
using Wino.Platform.Windows.Authentication;

namespace Wino.Mail.WinUI;

public partial class App
{
    /// <summary>
    /// Hands the <c>wino://auth-complete/oauth</c> redirect to the OAuth sign-in that is waiting for it.
    /// False when nothing waits, which means a stale browser tab.
    /// </summary>
    private bool HandleAuthCallbackActivation(Uri? callback)
    {
        var delivered = Services.GetRequiredService<WindowsExternalAuthCallbacks>().Deliver(callback);
        if (!delivered)
            LogActivation("A sign-in redirect arrived while nothing was waiting for it.");

        return delivered;
    }
}
