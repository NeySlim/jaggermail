using System;
using Microsoft.UI.Dispatching;
using Serilog;
using Windows.Graphics;
using Wino.Core.Domain.Models;
using Wino.Mail.Controls.Core.VoiceBubble;
using Wino.Mail.ViewModels.Voice;
using Wino.Platform.Windows.Interfaces;

namespace Wino.Mail.WinUI.Services.Voice;

/// <summary>
/// Wino Assistant's bubble and shortcut, owned by the app for its whole life: they exist whenever the assistant is
/// usable, whatever the close behaviour, so they no longer depend on the tray icon. The tray icon, when there is one,
/// only anchors the bubble; without it the bubble opens by the taskbar of the screen the pointer is on.
/// </summary>
internal sealed partial class AssistantBubbleOwner : IDisposable
{
    private readonly VoiceAssistantActivation _activation;
    private VoiceBubbleService? _bubble;

    public AssistantBubbleOwner(IServiceProvider services, DispatcherQueue dispatcher, INativeAppService nativeAppService, Func<RectInt32?> getAnchor)
    {
        _activation = new VoiceAssistantActivation(
            services,
            action =>
            {
                if (dispatcher.HasThreadAccess)
                    action();
                else
                    dispatcher.TryEnqueue(() => action());
            },
            () => CreateBubble(services, dispatcher, nativeAppService, getAnchor),
            DisposeBubble);
        _activation.Start();
    }

    public bool TryConfigureHotKey(bool enabled, HotKeyGesture gesture, VoiceBubbleInputMode mode)
        => _bubble?.TryConfigureHotKey(mode, enabled, gesture) ?? VoiceBubbleHost.IsRegistrable(gesture.Normalize(), out _);

    public void Dispose() => _activation.Dispose();

    private void CreateBubble(IServiceProvider services, DispatcherQueue dispatcher, INativeAppService nativeAppService, Func<RectInt32?> getAnchor)
    {
        if (_bubble is not null)
            return;

        try
        {
            _bubble = new VoiceBubbleService(services, dispatcher, nativeAppService, getAnchor);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to create the assistant bubble. Continuing without it.");
        }
    }

    private void DisposeBubble()
    {
        var bubble = _bubble;
        _bubble = null;
        bubble?.Dispose();
    }
}
