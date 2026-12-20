#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// Translation on this device with models downloaded on first use (Mozilla's Firefox Translations models). Language
/// codes are two-letter ISO 639-1 codes; a region suffix ("fr-FR") is accepted and ignored. No method sends anything
/// about a mail over the network: only <see cref="InstallAsync"/> downloads, and only model files.
/// Failures other than cancellation are <see cref="Exceptions.LocalTranslationException"/>; cancellation is
/// <see cref="OperationCanceledException"/>. Changes to the installed models go out as
/// <see cref="Messaging.UI.LocalTranslationModelsChanged"/>.
/// </summary>
public interface ILocalTranslationService
{
    /// <summary>True when this device can translate this way at all (the catalogue offers at least one direction). Never does I/O.</summary>
    bool IsSupported { get; }

    /// <summary>The directions the catalogue offers, installed or not. Never does I/O.</summary>
    IReadOnlyList<LocalTranslationPair> GetOfferedPairs();

    /// <summary>The models installed on this device, with their version and size on disk.</summary>
    Task<IReadOnlyList<LocalTranslationModelInfo>> GetInstalledModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// What translating <paramref name="sourceLanguage"/> into <paramref name="targetLanguage"/> needs: the models
    /// used and those to download with their total size. Not offered is a result, not an exception.
    /// </summary>
    Task<LocalTranslationRequirement> GetRequirementAsync(string sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default);

    /// <summary>The language of <paramref name="text"/>, found on this device, or null when unsure.</summary>
    string? DetectLanguage(string text);

    /// <summary>
    /// Downloads and installs the missing models of <paramref name="requirement"/>, one after the other. A file is
    /// checked before it is put in place; a model is installed whole or not at all. Call only after the user agreed.
    /// </summary>
    Task InstallAsync(LocalTranslationRequirement requirement, IProgress<LocalTranslationInstallProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Deletes an installed model. Removing a model that is not installed does nothing.</summary>
    Task RemoveAsync(LocalTranslationPair pair, CancellationToken cancellationToken = default);

    /// <summary>
    /// Translates each text into <paramref name="targetLanguage"/> with installed models only (never downloads). With
    /// no <paramref name="sourceLanguage"/>, the language is detected from all texts together.
    /// </summary>
    Task<LocalTranslationResult> TranslateAsync(IReadOnlyList<string> texts, string? sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default);
}
