#nullable enable
using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Services.Assistant;
using Wino.Core.Domain.Messaging.UI;

namespace Wino.Mail.ViewModels.Voice;

/// <summary>
/// Keeps Wino Assistant out of the app while no AI provider serves <see cref="IntelligenceFeatures.Assistant"/>. The
/// platform's bubble (its window, global shortcuts and <see cref="VoiceBubbleController"/>) and the voice brain exist only
/// while the feature is available, and are torn down when it goes away.
/// </summary>
public sealed partial class VoiceAssistantActivation : IDisposable
{
    private readonly IIntelligenceAccessService _intelligenceAccess;
    private readonly IAgentRuntimeHost _runtime;
    private readonly IMessenger _messenger;
    private readonly Action<Action> _post;
    private readonly Action _activate;
    private readonly Action _deactivate;
    private bool _isActive;
    private bool _disposed;

    /// <param name="post">Runs an action on the UI thread; <paramref name="activate"/> and <paramref name="deactivate"/> run through it.</param>
    public VoiceAssistantActivation(IServiceProvider services, Action<Action> post, Action activate, Action deactivate)
    {
        _intelligenceAccess = services.GetRequiredService<IIntelligenceAccessService>();
        _runtime = services.GetRequiredService<IAgentRuntimeHost>();
        _messenger = services.GetRequiredService<IMessenger>();
        _post = post;
        _activate = activate;
        _deactivate = deactivate;
    }

    public void Start()
    {
        _messenger.Register<VoiceAssistantActivation, IntelligenceAccessChanged>(this, static (activation, _) => activation._post(activation.Apply));
        _post(Apply);
    }

    // Reads the current features instead of a message's, so a late message can't undo a newer state.
    private void Apply()
    {
        if (_disposed)
            return;

        var hasAccess = _intelligenceAccess.IsAvailable(IntelligenceFeatures.Assistant);
        if (hasAccess == _isActive)
            return;

        _isActive = hasAccess;
        if (hasAccess)
        {
            _activate();
            _ = StartBrainAsync();
        }
        else
        {
            _deactivate();
        }
    }

    private async Task StartBrainAsync()
    {
        try
        {
            await _runtime.EnsureInitializedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The assistant brain could not load.");
        }
    }

    /// <summary>UI thread. Tears the assistant down if it is running.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _messenger.UnregisterAll(this);
        if (!_isActive)
            return;

        _isActive = false;
        _deactivate();
    }
}
