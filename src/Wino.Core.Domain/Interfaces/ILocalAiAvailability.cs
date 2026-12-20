#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// Whether the local AI features can run: the platform supports them, the runtime did not fail and the AI Features
/// switch is on. A feature that is not available returns empty results and shows nothing.
/// </summary>
public interface ILocalAiAvailability
{
    LocalAiState State { get; }

    bool IsAvailable { get; }

    event EventHandler? StateChanged;

    /// <summary>
    /// Starts the native runtime first when the platform supports it and it was not started yet, so an unsupported or
    /// failed runtime shows. Only Settings calls it; features start the runtime on use.
    /// </summary>
    ValueTask<LocalAiState> ProbeAsync(CancellationToken cancellationToken = default);
}
