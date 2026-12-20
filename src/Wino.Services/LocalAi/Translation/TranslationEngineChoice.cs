#nullable enable
using System.Linq;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Services.LocalAi.Translation;

internal enum TranslationEngineKind
{
    /// <summary>The Firefox Translations models on this device (no provider chosen for translation).</summary>
    OnDevice,

    /// <summary>The provider chosen for translation, which is complete.</summary>
    Provider,

    /// <summary>A provider was chosen for translation but is gone or incomplete. Nothing else is used instead.</summary>
    ProviderMissing,
}

/// <summary>
/// The router's decision: which engine translates, from <see cref="IPreferencesService.AiTranslationProviderId"/> alone.
/// There is no fallback in either direction: a missing provider never sends mail to the device engine, and a missing
/// model never sends mail to a provider.
/// </summary>
internal readonly record struct TranslationEngineChoice(TranslationEngineKind Kind, AiProvider? Provider)
{
    public static TranslationEngineChoice Resolve(IPreferencesService preferences, IAiProviderService providers)
    {
        if (preferences.AiTranslationProviderId is not { } id)
            return new(TranslationEngineKind.OnDevice, null);

        return providers.Providers.FirstOrDefault(x => x.Id == id) is { } provider && AiProviderDefaults.IsComplete(provider)
            ? new(TranslationEngineKind.Provider, provider)
            : new(TranslationEngineKind.ProviderMissing, null);
    }
}
