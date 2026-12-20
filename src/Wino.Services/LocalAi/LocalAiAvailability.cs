#nullable enable
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Settings;

namespace Wino.Services.LocalAi;

/// <summary>Combines the platform capability, the runtime and the AI Features switch. <see cref="StateChanged"/> is raised on any thread.</summary>
public sealed class LocalAiAvailability : ILocalAiAvailability, IDisposable
{
    private readonly IPreferencesService _preferences;
    private readonly IPlatformCapabilities _capabilities;
    private readonly ILocalAiRuntimeState _runtime;
    private readonly Lock _gate = new();
    private LocalAiState? _reportedState;

    public LocalAiAvailability(IPreferencesService preferences, IPlatformCapabilities capabilities, ILocalAiRuntimeState runtime)
    {
        _preferences = preferences;
        _capabilities = capabilities;
        _runtime = runtime;

        _preferences.PropertyChanged += PreferencesChanged;
        _runtime.StatusChanged += RuntimeStatusChanged;
    }

    public event EventHandler? StateChanged;

    public LocalAiState State
    {
        get
        {
            if (!SettingAvailability.IsAvailable(PlatformSetting.LocalAi, _capabilities))
                return LocalAiState.Unsupported;

            return _runtime.Status switch
            {
                LocalAiRuntimeStatus.Unsupported => LocalAiState.Unsupported,
                LocalAiRuntimeStatus.Failed => LocalAiState.RuntimeFailed,
                _ => _preferences.IsLocalAiEnabled ? LocalAiState.Available : LocalAiState.TurnedOff,
            };
        }
    }

    public bool IsAvailable => State == LocalAiState.Available;

    public async ValueTask<LocalAiState> ProbeAsync(CancellationToken cancellationToken = default)
    {
        if (SettingAvailability.IsAvailable(PlatformSetting.LocalAi, _capabilities) && _runtime.Status == LocalAiRuntimeStatus.Unknown)
        {
            try
            {
                await _runtime.ProbeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Local AI runtime probe failed");
            }
        }

        return State;
    }

    public void Dispose()
    {
        _preferences.PropertyChanged -= PreferencesChanged;
        _runtime.StatusChanged -= RuntimeStatusChanged;
    }

    private void PreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IPreferencesService.IsLocalAiEnabled))
            return;

        if (!_preferences.IsLocalAiEnabled)
            _ = TrimAsync();

        NotifyIfChanged();
    }

    private void RuntimeStatusChanged(object? sender, EventArgs e) => NotifyIfChanged();

    private async Task TrimAsync()
    {
        try
        {
            await _runtime.TrimAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Local AI models could not be unloaded");
        }
    }

    private void NotifyIfChanged()
    {
        var state = State;
        lock (_gate)
        {
            if (_reportedState == state)
                return;

            _reportedState = state;
        }

        Log.Information("Local AI is {State}", state);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
