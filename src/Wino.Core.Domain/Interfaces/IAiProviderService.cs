#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Core.Domain.Interfaces;

/// <summary>The AI providers the user configured, and the one the writing tools use. Changes go out as <see cref="Messaging.UI.AiProvidersChanged"/>.</summary>
public interface IAiProviderService
{
    /// <summary>The stored providers. Never does I/O.</summary>
    IReadOnlyList<AiProvider> Providers { get; }

    /// <summary>The provider selected for summary, translation and rewrite, or null.</summary>
    AiProvider? WritingToolsProvider { get; }

    /// <summary>Adds or updates the provider. The first provider becomes the selected one.</summary>
    Task SaveAsync(AiProviderDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Deletes the provider and its key. When it was selected, the selection becomes null, never another provider.</summary>
    Task RemoveAsync(Guid id, CancellationToken cancellationToken = default);

    Task SelectForWritingToolsAsync(Guid? id, CancellationToken cancellationToken = default);

    /// <summary>The models the provider offers. Throws <see cref="Exceptions.AiProviderException"/>.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(AiProviderDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Sends one very short real request with no mail content. Throws <see cref="Exceptions.AiProviderException"/>.</summary>
    Task TestAsync(AiProviderDraft draft, CancellationToken cancellationToken = default);
}
